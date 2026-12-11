using System.Threading.Tasks;
using Discord;
using Discord.Interactions;

namespace TechnicianChikarin.Features.ForumUpdater
{
    [Group("forumupdater", "Manage the mod forum release updater.")]
    [CommandContextType(InteractionContextType.Guild), RequireContext(ContextType.Guild)]
    [DefaultMemberPermissions(GuildPermission.Administrator), RequireUserPermission(GuildPermission.Administrator)]
    public class ForumUpdaterCommands : InteractionModuleBase<SocketInteractionContext>
    {
        private ModForumUpdater Updater => ModForumUpdater.Instance;

        [SlashCommand("start-watching", "Start watching a forum channel for release links. Runs a full scan of the channel.")]
        public async Task StartWatching([Summary(description: "Forum channel to watch.")] IForumChannel channel)
        {
            if (Updater.StartWatching(channel.Id))
                await RespondAsync($"Now watching <#{channel.Id}>. A full scan has been started.", ephemeral: true);
            else
                await RespondAsync($"<#{channel.Id}> is already being watched.", ephemeral: true);
        }

        [SlashCommand("stop-watching", "Stop watching a forum channel for release links.")]
        public async Task StopWatching([Summary(description: "Forum channel to stop watching.")] IForumChannel channel)
        {
            if (Updater.StopWatching(channel.Id))
                await RespondAsync($"Stopped watching <#{channel.Id}>.", ephemeral: true);
            else
                await RespondAsync($"<#{channel.Id}> is not being watched.", ephemeral: true);
        }

        [SlashCommand("force-full-scan", "Read all threads in the watched forums and update the lookup.")]
        public async Task ForceFullScan()
        {
            Updater.ForceFullScan();
            await RespondAsync("Full scan started.", ephemeral: true);
        }

        [SlashCommand("check-for-updates-now", "Check all tracked release pages for new versions and post them right now.")]
        public async Task CheckForUpdatesNow()
        {
            Updater.CheckForUpdatesNow();
            await RespondAsync("Update check started.", ephemeral: true);
        }

        [SlashCommand("watch", "Manually add a thread to the lookup from a release link.")]
        public async Task Watch([Summary(description: "Release link (github.com or gitgoon.dev releases page).")] string url,
                                [Summary(description: "Thread to watch. Defaults to the current thread.")] IThreadChannel thread = null)
        {
            var target = thread ?? Context.Channel as IThreadChannel;
            if (target == null)
            {
                await RespondAsync("No thread specified and this command was not used inside a thread.", ephemeral: true);
                return;
            }

            var error = Updater.WatchThread(target.Id, url);
            if (error != null)
                await RespondAsync(error, ephemeral: true);
            else
                await RespondAsync($"Now watching <#{target.Id}> for <{url.Trim()}>.", ephemeral: true);
        }

        [SlashCommand("unwatch", "Exclude a thread from all future scans and update checks.")]
        public async Task Unwatch([Summary(description: "Thread to unwatch. Defaults to the current thread.")] IThreadChannel thread = null)
        {
            var target = thread ?? Context.Channel as IThreadChannel;
            if (target == null)
            {
                await RespondAsync("No thread specified and this command was not used inside a thread.", ephemeral: true);
                return;
            }

            Updater.UnwatchThread(target.Id);
            await RespondAsync($"Unwatched <#{target.Id}>. It will be excluded from future scans and update checks.", ephemeral: true);
        }

        [SlashCommand("set-update-interval", "Set how often the update check runs, in hours (default 2).")]
        public async Task SetUpdateInterval([Summary(description: "Interval in hours.")] double hours)
        {
            if (hours <= 0)
            {
                await RespondAsync("Interval must be greater than 0.", ephemeral: true);
                return;
            }

            Updater.SetUpdateInterval(hours);
            await RespondAsync($"Update interval set to {hours} hour(s).", ephemeral: true);
        }
    }
}
