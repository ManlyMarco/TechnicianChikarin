using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Discord;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;

namespace TechnicianChikarin.Features.ForumUpdater
{
    internal class ModForumUpdater : Component
    {
        private static readonly string DataPath = Path.GetFullPath("ForumUpdaterData.json");
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private static readonly Regex _releaseRegex = new(@"https://(github\.com|gitgoon\.dev)/(\w+)/([\w\-]+(?:\.[\w\-]+)*)(?:/releases(?:/tag/([\w\.\-,\d]+))?)?", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private readonly object _sync = new();
        private readonly SemaphoreSlim _scanGate = new(1, 1);
        private readonly SemaphoreSlim _updateGate = new(1, 1);
        private ForumUpdaterData _data = new();
        private Timer _timer;

        public static ModForumUpdater Instance { get; private set; }

        public ModForumUpdater(DiscordSocketClient client) : base(client) { }

        public override Task SetupAsync()
        {
            Instance = this;

            lock (_sync)
                _data = Load();

            Client.MessageReceived += OnMessageReceivedAsync;

            var interval = TimeSpan.FromHours(_data.UpdateIntervalHours);
            _timer = new Timer(_ => _ = CheckForUpdatesAsync(), null, interval, interval);

            return Task.CompletedTask;
        }

        public override void Dispose()
        {
            Client.MessageReceived -= OnMessageReceivedAsync;
            _timer?.Dispose();
            base.Dispose();
        }

        public bool StartWatching(ulong channelId)
        {
            lock (_sync)
            {
                if (_data.WatchedChannelIds.Contains(channelId)) return false;
                _data.WatchedChannelIds.Add(channelId);
                Save();
            }

            _ = ScanChannelsAsync(new[] { channelId });
            return true;
        }

        public bool StopWatching(ulong channelId)
        {
            lock (_sync)
            {
                if (!_data.WatchedChannelIds.Remove(channelId)) return false;

                foreach (var threadId in _data.Threads.Where(kv => kv.Value.ChannelId == channelId).Select(kv => kv.Key).ToList())
                    _data.Threads.Remove(threadId);
                Save();
            }
            return true;
        }

        public string WatchThread(ulong threadId, string url)
        {
            var trimmedUrl = url?.Trim() ?? string.Empty;
            var match = _releaseRegex.Match(trimmedUrl);
            if (!match.Success || match.Index != 0 || match.Length != trimmedUrl.Length)
                return "Invalid link. Expected a github.com or gitgoon.dev repository or releases URL.";

            if (Client.GetChannel(threadId) is not SocketThreadChannel thread)
                return "Could not find the thread. It may be archived or not cached.";

            lock (_sync)
            {
                _data.ExcludedThreadIds.Remove(threadId);
            }

            UpsertThread(threadId, thread.ParentChannel?.Id ?? 0, match);
            SetLatestVersion(threadId, null);
            _ = CheckForUpdatesAsync(threadId);
            return null;
        }

        public void UnwatchThread(ulong threadId)
        {
            lock (_sync)
            {
                _data.Threads.Remove(threadId);
                _data.ExcludedThreadIds.Add(threadId);
                Save();
            }
        }

        public List<(string Thread, string ReleasePage, string Version)> DescribeLookup(SocketGuild guild, ulong? channelId)
        {
            List<KeyValuePair<ulong, ForumThreadEntry>> entries;
            lock (_sync)
                entries = _data.Threads.Where(kv => channelId == null || kv.Value.ChannelId == channelId.Value).ToList();

            return entries
                .Where(kv => Client.GetChannel(kv.Value.ChannelId) is SocketGuildChannel forum && forum.Guild.Id == guild.Id)
                .Select(kv => (
                    Thread: kv.Key.ToString(),
                    ReleasePage: kv.Value.ReleasePage.Replace("https://", string.Empty).Replace("/releases", string.Empty),
                    Version: kv.Value.LatestVersion ?? "none"))
                .ToList();
        }

        public Task ForceFullScan()
        {
            IEnumerable<ulong> channelIds;
            lock (_sync) channelIds = _data.WatchedChannelIds.ToList();
            return ScanChannelsAsync(channelIds);
        }

        public Task CheckForUpdatesNow()
        {
            return CheckForUpdatesAsync();
        }

        public void SetUpdateInterval(double hours)
        {
            lock (_sync)
            {
                _data.UpdateIntervalHours = hours;
                Save();
            }

            var interval = TimeSpan.FromHours(hours);
            _timer.Change(interval, interval);
        }

        private Task OnMessageReceivedAsync(SocketMessage message)
        {
            try
            {
                if (message.Channel is not SocketThreadChannel thread || message.Author.IsBot) return Task.CompletedTask;

                var forumId = thread.ParentChannel.Id;
                lock (_sync)
                {
                    if (!_data.WatchedChannelIds.Contains(forumId)) return Task.CompletedTask;
                }

                if (Client.GetChannel(forumId) is not SocketForumChannel forum) return Task.CompletedTask;
                if (!GetWatchedTagIds(forum).Intersect(thread.AppliedTags).Any()) return Task.CompletedTask;

                var match = _releaseRegex.Match(message.Content);
                if (match.Success && UpsertThread(thread.Id, forumId, match))
                    _ = CheckForUpdatesAsync(thread.Id);
            }
            catch (Exception e)
            {
                Logger.Log("[ForumUpdater] ERROR while handling message: " + e);
            }

            return Task.CompletedTask;
        }

        private async Task ScanChannelsAsync(IEnumerable<ulong> channelIds)
        {
            await _scanGate.WaitAsync();
            try
            {
                foreach (var channelId in channelIds)
                {
                    if (Client.GetChannel(channelId) is not SocketForumChannel forum)
                    {
                        Logger.Log($"[ForumUpdater] WARN: Watched channel {channelId} was not found, skipping");
                        continue;
                    }

                    var watchedTagIds = GetWatchedTagIds(forum);
                    var threads = (await GetAllThreads(forum))
                        // For some reason all threads on the server get returned, not only threads in this channel, so they need to be filtered
                        .Where(t => !t.IsLocked && t.ParentChannelId == forum.Id)
                        .Where(t => watchedTagIds.Intersect(t.AppliedTags).Any())
                        .ToList();

                    Logger.Log($"[ForumUpdater] Scanning channel [{forum.Name}], {threads.Count} forum threads to process");

                    foreach (var thread in threads)
                    {
                        // Avoid spamming endpoints
                        await Task.Delay(100);
                        if (IsExcluded(thread.Id)) continue;
                        var match = (await thread.GetMessagesAsync(5).FlattenAsync())
                            .Select(m => _releaseRegex.Match(m.Content))
                            .FirstOrDefault(m => m.Success);

                        if (match != null)
                            UpsertThread(thread.Id, forum.Id, match);
                    }
                }

                Logger.Log("[ForumUpdater] Scan finished");
            }
            catch (Exception e)
            {
                Logger.Log("[ForumUpdater] ERROR: " + e);
            }
            finally
            {
                _scanGate.Release();
            }
        }

        private async Task CheckForUpdatesAsync(ulong? onlyThreadId = null)
        {
            if (onlyThreadId == null)
            {
                if (!await _updateGate.WaitAsync(0))
                {
                    Logger.Log("[ForumUpdater] WARN: Tried to run update before previous update finished");
                    return;
                }
            }
            else
            {
                await _updateGate.WaitAsync();
            }

            try
            {
                List<KeyValuePair<ulong, ForumThreadEntry>> snapshot;
                lock (_sync) snapshot = _data.Threads.Where(kv => onlyThreadId == null || kv.Key == onlyThreadId.Value).ToList();

                var latestByPage = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var page in snapshot.Select(kv => kv.Value.ReleasePage).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    // Avoid spamming endpoints
                    await Task.Delay(100);
                    var tag = await GetLatestTagAsync(page);
                    if (tag != null)
                        latestByPage[page] = tag;
                    else
                        Logger.Log($"[ForumUpdater] Failed to get latest release for <{page}>");
                }

                foreach (var (threadId, entry) in snapshot)
                {
                    if (IsExcluded(threadId)) continue;
                    if (!latestByPage.TryGetValue(entry.ReleasePage, out var discoveredTag)) continue;
                    if (entry.LatestVersion == discoveredTag) continue;
                    if (entry.LatestVersion != null && !IsNewerVersion(discoveredTag, entry.LatestVersion)) continue;

                    var channel = await TryGetMessageChannelAsync(threadId);
                    if (channel == null)
                    {
                        PurgeThread(threadId);
                        continue;
                    }

                    var link = $"{entry.ReleasePage}/tag/{discoveredTag}";
                    try
                    {
                        if (!await IsLinkPostedAsync(channel, link))
                        {
                            Logger.Log($"[ForumUpdater] Posting latest release link in thread [{threadId}] -> <{link}>");
                            await channel.SendMessageAsync(link);
                        }
                    }
                    catch (HttpException e) when (e.HttpCode == HttpStatusCode.NotFound)
                    {
                        PurgeThread(threadId);
                        continue;
                    }

                    SetLatestVersion(threadId, discoveredTag);
                }

                Logger.Log("[ForumUpdater] Update check finished");
            }
            catch (Exception e)
            {
                Logger.Log("[ForumUpdater] ERROR: " + e);
            }
            finally
            {
                _updateGate.Release();
            }
        }

        private static async Task<bool> IsLinkPostedAsync(IMessageChannel channel, string link)
        {
            var recent = await channel.GetMessagesAsync(20).FlattenAsync();
            return recent.Any(m => m.Content.Contains(link, StringComparison.OrdinalIgnoreCase));
        }

        private bool IsExcluded(ulong threadId)
        {
            lock (_sync) return _data.ExcludedThreadIds.Contains(threadId);
        }

        private bool UpsertThread(ulong threadId, ulong channelId, Match match)
        {
            if (match.Value.Contains("KoikatuGameplayMods")) return false;

            var releasePage = $"https://{match.Groups[1].Value}/{match.Groups[2].Value}/{match.Groups[3].Value}/releases";
            lock (_sync)
            {
                if (_data.ExcludedThreadIds.Contains(threadId)) return false;

                var hasExisting = _data.Threads.TryGetValue(threadId, out var existing);
                var version = match.Groups[4].Success
                    ? match.Groups[4].Value
                    : hasExisting && existing.ReleasePage == releasePage ? existing.LatestVersion : null;

                if (hasExisting &&
                    existing.ChannelId == channelId &&
                    existing.ReleasePage == releasePage &&
                    existing.LatestVersion == version)
                    return false;

                _data.Threads[threadId] = new ForumThreadEntry
                {
                    ChannelId = channelId,
                    ReleasePage = releasePage,
                    LatestVersion = version
                };
                Save();
                return true;
            }
        }

        private void SetLatestVersion(ulong threadId, string version)
        {
            lock (_sync)
            {
                if (!_data.Threads.TryGetValue(threadId, out var entry) || entry.LatestVersion == version) return;
                entry.LatestVersion = version;
                Save();
            }
        }

        private void PurgeThread(ulong threadId)
        {
            lock (_sync)
            {
                if (!_data.Threads.Remove(threadId)) return;
                Save();
            }
            Logger.Log($"[ForumUpdater] Thread {threadId} no longer exists, removed it from the lookup");
        }

        private async Task<IMessageChannel> TryGetMessageChannelAsync(ulong threadId)
        {
            try
            {
                return await Client.GetChannelAsync(threadId) as IMessageChannel;
            }
            catch (HttpException e) when (e.HttpCode == HttpStatusCode.NotFound)
            {
                return null;
            }
        }

        private static IEnumerable<ulong> GetWatchedTagIds(SocketForumChannel forum)
        {
            return forum.Tags
                .Where(tag => tag.Name.Contains("plugin", StringComparison.OrdinalIgnoreCase) || tag.Name.Contains("tool", StringComparison.OrdinalIgnoreCase))
                .Select(tag => tag.Id);
        }

        private static async Task<string> GetLatestTagAsync(string releasePage)
        {
            var actualLatestLink = await GetFinalRedirect(releasePage + "/latest");
            if (!LinkPointsToReleaseTag(actualLatestLink)) return null;

            var match = Regex.Match(actualLatestLink, @"/releases/tag/([\w\.\-,\d]+)$", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : null;
        }

        private static bool IsNewerVersion(string candidate, string current)
        {
            // Attempt a proper version comparison first, but fall back to string comparison if the tags aren't in a standard format (e.g., date-based tags)
            if (Version.TryParse(NormalizeVersion(candidate), out var candidateVersion) &&
                Version.TryParse(NormalizeVersion(current), out var currentVersion))
                return candidateVersion > currentVersion;

            return string.Compare(candidate, current, StringComparison.OrdinalIgnoreCase) > 0;
        }

        private static string NormalizeVersion(string tag)
        {
            var trimmed = tag.Trim(' ', '\'', '"', '\r', '\n').TrimStart('v', 'r');
            // Append .0 to single number tags to make them parseable as versions
            return trimmed.Contains('.') ? trimmed : trimmed + ".0";
        }

        private static ForumUpdaterData Load()
        {
            try
            {
                if (File.Exists(DataPath))
                    return JsonSerializer.Deserialize<ForumUpdaterData>(File.ReadAllText(DataPath)) ?? new ForumUpdaterData();
            }
            catch (Exception e)
            {
                Logger.Log($"[ForumUpdater] Failed to load {DataPath}: {e}");
            }
            return new ForumUpdaterData();
        }

        private void Save()
        {
            File.WriteAllText(DataPath, JsonSerializer.Serialize(_data, JsonOptions));
        }

        private static bool LinkPointsToReleaseTag(string actualLatestGoonLink)
        {
            return !string.IsNullOrWhiteSpace(actualLatestGoonLink) && !actualLatestGoonLink.EndsWith("/latest");
        }

        private static async Task<List<RestThreadChannel>> GetAllThreads(SocketForumChannel channel)
        {
            var threads = (await channel.GetActiveThreadsAsync()).ToList();
            // get the last 100 archived threads
            var inactiveBatch = await channel
                .GetPublicArchivedThreadsAsync(limit: 100, before: DateTimeOffset.UtcNow);
            while (inactiveBatch.Count > 0)
            {
                threads.AddRange(inactiveBatch);
                // get the last 100 threads archived before the oldest one in the previous batch
                var lastArchiveTime = inactiveBatch.Min(thread => thread.ArchiveTimestamp);
                inactiveBatch = await channel
                    .GetPublicArchivedThreadsAsync(limit: 100, before: lastArchiveTime);
            }
            return threads;
        }

        // https://stackoverflow.com/a/28424940
        private static async Task<string> GetFinalRedirect(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return url;

            int maxRedirCount = 8; // prevent infinite loops
            string newUrl = url;
            do
            {
                WebResponse resp = null;
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "HEAD";
                    req.AllowAutoRedirect = false;
                    try
                    {
                        var httpresp = (HttpWebResponse)await req.GetResponseAsync();

                        switch (httpresp.StatusCode)
                        {
                            case HttpStatusCode.OK:
                                return newUrl;
                            case HttpStatusCode.Redirect:
                            case HttpStatusCode.MovedPermanently:
                            case HttpStatusCode.RedirectKeepVerb:
                            case HttpStatusCode.RedirectMethod:
                                // Handle redirects below
                                break;
                            default:
                                return newUrl;
                        }

                        resp = httpresp;
                    }
                    catch (WebException ex)
                    {
                        // Handle redirects below. Needed for .NET Core because for some reason it throws on success
                        if (ex.Message.Contains("301") || ex.Message.Contains("302"))
                            resp = ex.Response;
                        else throw;
                    }

                    newUrl = resp.Headers["Location"];
                    if (newUrl == null)
                        return url;

                    if (newUrl.IndexOf("://", StringComparison.Ordinal) == -1)
                    {
                        // Doesn't have a URL Schema, meaning it's a relative or absolute URL
                        Uri u = new Uri(new Uri(url), newUrl);
                        newUrl = u.ToString();
                    }

                    url = newUrl;
                }
                catch (WebException)
                {
                    // Return the last known good URL
                    return newUrl;
                }
                catch (Exception)
                {
                    return null;
                }
                finally
                {
                    if (resp != null)
                        resp.Close();
                }
            } while (maxRedirCount-- > 0);

            return newUrl;
        }
    }
}
