using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Services;

internal sealed partial class NativeAppContentRegistry
{
    internal static Task DeliverAskAsync(IBrowseAppContentSession session, BrowseTabSnapshot tab, AuthenticatedResourceActor actor,
        Guid conversationId, string prompt, IReadOnlyList<ChatAppReference> references, IReadOnlyList<string> files,
        IReadOnlyList<CapabilityDefinition> capabilities, Func<bool> selected, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (session is not RegisteredSession owner)
            throw new InvalidOperationException("Open the saved question in Spaces.");
        return owner.DeliverAskAsync(tab, actor, conversationId, prompt, references, files, capabilities, selected, token);
    }

    private sealed partial class RegisteredSession
    {
        internal Task DeliverAskAsync(BrowseTabSnapshot tab, AuthenticatedResourceActor actor, Guid conversationId,
            string prompt, IReadOnlyList<ChatAppReference> references, IReadOnlyList<string> files,
            IReadOnlyList<CapabilityDefinition> capabilities, Func<bool> selected, CancellationToken token)
        {
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (!MatchesOriginalProfile(tab.Id, actor.ProfileId) || _inner is not SpacesBrowseAppContentSession spaces ||
                    !IsExactOwnerCurrent(spaces, tab.Address) ||
                    WithinOriginal(spaces.CaptureSelectedChatModelTarget) is not { } target ||
                    target.ConversationId != conversationId)
                    throw new InvalidOperationException("The saved conversation is no longer selected.");
                bool Current()
                {
                    Dispatcher.UIThread.VerifyAccess();
                    return selected() && IsExactOwnerCurrent(spaces, tab.Address) &&
                        spaces.IsConversationPickerTargetCurrent(target, actor);
                }
                if (!Current()) throw new UnauthorizedAccessException("Reopen the question with its original profile.");
                return Retain(WithinOriginal(() => target.Page.ReceiveAskAsync(conversationId, prompt, references, files,
                    capabilities, Current, token)));
            }
        }
    }
}
