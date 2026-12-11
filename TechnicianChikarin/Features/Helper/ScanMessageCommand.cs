using System;
using System.Threading.Tasks;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;

namespace TechnicianChikarin.Features.Helper;

public class ScanMessageCommand : InteractionModuleBase<SocketInteractionContext>
{
    [MessageCommand("Scan message")]
    [CommandContextType(InteractionContextType.Guild), RequireContext(ContextType.Guild)]
    [DefaultMemberPermissions(GuildPermission.ManageMessages)]
    public async Task ScanMessage(IMessage message)
    {
        try
        {
            if (message is not SocketUserMessage userMessage)
            {
                await RespondAsync(":x: This message can't be scanned", ephemeral: true);
                return;
            }

            await DeferAsync(true);
            await Watcher.ScanMessageAsync(userMessage, false);
            await FollowupAsync(":white_check_mark: Message scanned", ephemeral: true);
        }
        catch (Exception e)
        {
            await FollowupAsync(":x: Failed to scan message: " + e.Message, ephemeral: true);
        }
    }
}
