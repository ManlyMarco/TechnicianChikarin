using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Discord;
using Discord.WebSocket;

namespace TechnicianChikarin.Features.ContentEnforcer
{
    internal class ContentEnforcer : Component
    {
        private static readonly string DataPath = Path.GetFullPath("ContentEnforcerData.json");
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private static readonly Regex _defaultUrlRegex = new(@"https?://\S+", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly string[] _imageExtensions = { "png", "jpg", "jpeg", "gif", "webp", "bmp" };

        private readonly object _sync = new();
        private ContentEnforcerData _data = new();

        public static ContentEnforcer Instance { get; private set; }

        public ContentEnforcer(DiscordSocketClient client) : base(client) { }

        public override Task SetupAsync()
        {
            Instance = this;
            _data = Load();
            Client.MessageReceived += OnMessageReceivedAsync;
            return Task.CompletedTask;
        }

        public override void Dispose()
        {
            Client.MessageReceived -= OnMessageReceivedAsync;
            base.Dispose();
        }

        public void SetImageRule(ulong channelId, int minimumCount)
        {
            Update(channelId, r => r.MinImages = minimumCount > 0 ? minimumCount : null);
        }

        public void SetAttachmentRule(ulong channelId, int minimumCount, string[] extensions)
        {
            Update(channelId, r =>
            {
                r.MinAttachments = minimumCount > 0 ? minimumCount : null;
                r.AllowedExtensions = minimumCount > 0 ? extensions : null;
            });
        }

        public void SetUrlRule(ulong channelId, int minimumCount, string pattern)
        {
            Update(channelId, r =>
            {
                r.MinUrls = minimumCount > 0 ? minimumCount : null;
                r.UrlPattern = minimumCount > 0 ? pattern : null;
            });
        }

        public string DescribeRules(ulong channelId)
        {
            lock (_sync)
            {
                if (!_data.Channels.TryGetValue(channelId, out var rules) || rules.IsEmpty)
                    return "No rules are active in this channel.";

                return "Active rules in this channel:\n" + string.Join("\n", DescribeChannelRules(rules));
            }
        }

        public string DescribeAllRules(SocketGuild guild)
        {
            lock (_sync)
            {
                var sections = _data.Channels
                    .Where(kv => !kv.Value.IsEmpty && guild.GetChannel(kv.Key) != null)
                    .Select(kv => $"<#{kv.Key}>:\n" + string.Join("\n", DescribeChannelRules(kv.Value)))
                    .ToList();

                if (sections.Count == 0)
                    return "No rules are active in this guild.";

                return "Active rules in this guild:\n" + string.Join("\n", sections);
            }
        }

        private static List<string> DescribeChannelRules(ChannelRules rules)
        {
            var lines = new List<string>();
            if (rules.MinImages is { } minImages)
                lines.Add($"- Images: at least {minImages}");
            if (rules.MinAttachments is { } minAttachments)
            {
                var types = rules.AllowedExtensions == null
                    ? "any file type"
                    : string.Join(", ", rules.AllowedExtensions.Select(e => "." + e));
                lines.Add($"- Attachments: at least {minAttachments} ({types})");
            }
            if (rules.MinUrls is { } minUrls)
            {
                var pattern = rules.UrlPattern != null ? $", matching `{rules.UrlPattern}`" : "";
                lines.Add($"- Links: at least {minUrls}{pattern}");
            }
            return lines;
        }

        public static string[] ParseExtensions(string input)
        {
            return input?
                .Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Trim().TrimStart('.').ToLowerInvariant())
                .ToArray();
        }

        private void Update(ulong channelId, Action<ChannelRules> change)
        {
            lock (_sync)
            {
                if (!_data.Channels.TryGetValue(channelId, out var rules))
                {
                    rules = new ChannelRules();
                    _data.Channels[channelId] = rules;
                }

                change(rules);

                if (rules.IsEmpty)
                    _data.Channels.Remove(channelId);

                Save();
            }
        }

        private async Task OnMessageReceivedAsync(SocketMessage message)
        {
            if (message is not SocketUserMessage userMessage || userMessage.Author.IsBot) return;

            string violation;
            lock (_sync)
            {
                if (!_data.Channels.TryGetValue(message.Channel.Id, out var rules)) return;
                violation = GetViolation(rules, userMessage);
            }

            if (violation == null) return;

            try
            {
                await userMessage.DeleteAsync();
                Logger.Log($"[ContentEnforcer] Removed message {message.Id} by {userMessage.Author} in {message.Channel.Id}: {violation}");
            }
            catch (Exception e)
            {
                Logger.Log($"[ContentEnforcer] Failed to remove message {message.Id}: {e}");
                return;
            }

            try
            {
                await userMessage.Author.SendMessageAsync($"Your message in <#{message.Channel.Id}> was removed because it {violation}.");
            }
            catch (Exception e)
            {
                Logger.Log($"[ContentEnforcer] Failed to send removal reason to {userMessage.Author} for message {message.Id}: {e.Message}");
            }
        }

        private static string GetViolation(ChannelRules rules, SocketUserMessage message)
        {
            if (rules.MinImages is { } minImages)
            {
                var images = message.Attachments.Count(IsImage);
                if (images < minImages)
                    return $"needs at least {minImages} image(s), found {images}";
            }

            if (rules.MinAttachments is { } minAttachments)
            {
                var attachments = message.Attachments.Count(a => HasAllowedExtension(a.Filename, rules.AllowedExtensions));
                if (attachments < minAttachments)
                {
                    var accepted = rules.AllowedExtensions == null
                        ? "any file type"
                        : string.Join(", ", rules.AllowedExtensions.Select(e => "." + e));
                    return $"needs at least {minAttachments} attachment(s) with accepted types ({accepted}), found {attachments}";
                }
            }

            if (rules.MinUrls is { } minUrls)
            {
                var pattern = rules.UrlPattern != null
                    ? new Regex(rules.UrlPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
                    : _defaultUrlRegex;
                var urls = pattern.Matches(message.Content).Count;
                if (urls < minUrls)
                {
                    var accepted = rules.UrlPattern != null ? $" matching the pattern `{rules.UrlPattern}`" : "";
                    return $"needs at least {minUrls} link(s){accepted}, found {urls}";
                }
            }

            return null;
        }

        private static bool IsImage(IAttachment attachment)
        {
            return attachment.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true ||
                   _imageExtensions.Contains(GetExtension(attachment.Filename), StringComparer.OrdinalIgnoreCase);
        }

        private static bool HasAllowedExtension(string filename, string[] allowed)
        {
            return allowed == null || allowed.Contains(GetExtension(filename), StringComparer.OrdinalIgnoreCase);
        }

        private static string GetExtension(string filename)
        {
            return Path.GetExtension(filename ?? string.Empty).TrimStart('.');
        }

        private static ContentEnforcerData Load()
        {
            try
            {
                if (File.Exists(DataPath))
                    return JsonSerializer.Deserialize<ContentEnforcerData>(File.ReadAllText(DataPath)) ?? new ContentEnforcerData();
            }
            catch (Exception e)
            {
                Logger.Log($"[ContentEnforcer] Failed to load {DataPath}: {e}");
            }
            return new ContentEnforcerData();
        }

        private void Save()
        {
            File.WriteAllText(DataPath, JsonSerializer.Serialize(_data, JsonOptions));
        }
    }

    internal class ContentEnforcerData
    {
        public Dictionary<ulong, ChannelRules> Channels { get; set; } = new();
    }

    internal class ChannelRules
    {
        public int? MinImages { get; set; }

        public int? MinAttachments { get; set; }

        public string[] AllowedExtensions { get; set; }

        public int? MinUrls { get; set; }

        public string UrlPattern { get; set; }

        [JsonIgnore]
        public bool IsEmpty => MinImages == null && MinAttachments == null && MinUrls == null;
    }
}
