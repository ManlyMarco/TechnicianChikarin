using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Discord;
using Discord.Interactions;

namespace TechnicianChikarin.Features.ContentEnforcer
{
    [Group("enforce", "Remove messages without required content in this channel. Setting a count to 0 disables the rule.")]
    [CommandContextType(InteractionContextType.Guild), RequireContext(ContextType.Guild)]
    [DefaultMemberPermissions(GuildPermission.Administrator), RequireUserPermission(GuildPermission.Administrator)]
    public class ContentEnforcerCommands : InteractionModuleBase<SocketInteractionContext>
    {
        private ContentEnforcer Enforcer => ContentEnforcer.Instance;

        [SlashCommand("status", "List all active content rules in this channel.")]
        public async Task Status()
        {
            await RespondAsync(Enforcer.DescribeRules(Context.Channel.Id), ephemeral: true);
        }

        [SlashCommand("status-all", "List all active content rules in this guild.")]
        public async Task StatusAll()
        {
            await RespondAsync(Enforcer.DescribeAllRules(Context.Guild), ephemeral: true);
        }

        [SlashCommand("clear", "Clear all content rules in this channel.")]
        public async Task Clear()
        {
            Enforcer.SetImageRule(Context.Channel.Id, 0);
            Enforcer.SetAttachmentRule(Context.Channel.Id, 0, null);
            Enforcer.SetUrlRule(Context.Channel.Id, 0, null);

            await RespondAsync("Cleared all rules from this channel.", ephemeral: true);
        }

        [SlashCommand("images", "Remove messages with fewer than the given number of images.")]
        public async Task Images([Summary(description: "Minimum number of images. 0 disables.")] int minimumCount = 1)
        {
            if (minimumCount < 0)
            {
                await RespondAsync("Minimum count cannot be negative.", ephemeral: true);
                return;
            }

            Enforcer.SetImageRule(Context.Channel.Id, minimumCount);
            await RespondAsync(minimumCount > 0
                ? $"Messages here must include at least {minimumCount} image(s)."
                : "Image requirement disabled for this channel.", ephemeral: true);
        }

        [SlashCommand("attachments", "Remove messages with fewer than the given number of attachments.")]
        public async Task Attachments([Summary(description: "Minimum number of attachments. 0 disables.")] int minimumCount = 1,
                                      [Summary(description: "Accepted extensions, comma separated (e.g. zip,7z). Empty accepts all types.")] string extensions = null)
        {
            if (minimumCount < 0)
            {
                await RespondAsync("Minimum count cannot be negative.", ephemeral: true);
                return;
            }

            var allowed = ContentEnforcer.ParseExtensions(extensions);
            if (allowed is { Length: 0 }) allowed = null;

            Enforcer.SetAttachmentRule(Context.Channel.Id, minimumCount, allowed);
            await RespondAsync(minimumCount > 0
                ? $"Messages here must include at least {minimumCount} attachment(s){(allowed == null ? "" : " with extensions: " + string.Join(", ", allowed))}."
                : "Attachment requirement disabled for this channel.", ephemeral: true);
        }

        [SlashCommand("urls", "Remove messages with fewer than the given number of links.")]
        public async Task Urls([Summary(description: "Minimum number of links. 0 disables.")] int minimumCount = 1,
                               [Summary(description: "Regex that a link must match. Empty accepts any http(s) link.")] string regex = null)
        {
            if (minimumCount < 0)
            {
                await RespondAsync("Minimum count cannot be negative.", ephemeral: true);
                return;
            }

            if (!string.IsNullOrWhiteSpace(regex))
            {
                try
                {
                    _ = new Regex(regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                }
                catch (ArgumentException e)
                {
                    await RespondAsync($"Invalid regex: {e.Message}", ephemeral: true);
                    return;
                }
            }

            Enforcer.SetUrlRule(Context.Channel.Id, minimumCount, string.IsNullOrWhiteSpace(regex) ? null : regex);
            await RespondAsync(minimumCount > 0
                ? $"Messages here must include at least {minimumCount} matching link(s)."
                : "Link requirement disabled for this channel.", ephemeral: true);
        }
    }
}
