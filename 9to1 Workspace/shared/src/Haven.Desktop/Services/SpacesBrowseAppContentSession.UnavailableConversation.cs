using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    // Only explicit saved-target lookup/validation refusals use this result. I/O,
    // Home admission, cancellation and partial-owner cleanup retain their failures.
    private sealed class SavedConversationUnavailable(string message, bool spaceTarget = false) : InvalidOperationException(message)
    {
        public bool SpaceTarget { get; } = spaceTarget;
    }

    private CuiSceneHost? _unavailableConversationHost;
    internal CuiSceneHost? UnavailableConversationHost => _unavailableConversationHost;

    private async Task PresentUnavailableConversationAsync(string reason, CancellationToken token, bool spaceTarget = false)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        DemandAlive();
        var host = new CuiSceneHost();
        // Keep custody before asynchronous publication, including a failed publication.
        _unavailableConversationHost = host;
        await host.ShowAsync(BuildUnavailableConversationScene(reason, spaceTarget) with
        {
            ThemePreference = _interfaceTheme,
            IsPublicationCurrent = () => !_closing && !_token.IsCancellationRequested
        }, token);
        token.ThrowIfCancellationRequested();
        DemandAlive();
        // Retain the exact requested address. No replacement Chat, history read,
        // provider request or write is implied by the unavailable presentation.
        SetRootContent(host);
        _page = _root;
        _published = true;
    }

    internal static CuiNativeScene BuildUnavailableConversationScene(string reason, bool spaceTarget = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (spaceTarget)
            return new CuiNativeScene("spaces.selection.unavailable", "Spaces", "Spaces",
                UnavailableSpaceDocument, UnavailableSceneBindings.Instance, UnavailableSceneBindings.Instance,
                new UnavailableConversationReadiness("This Space is unavailable. " + reason
                    + " You can close this tab and open another Space.", "spaces-selected-space-unavailable"));
        return new CuiNativeScene("spaces.conversation.unavailable", "Spaces", "Spaces",
            UnavailableConversationDocument, UnavailableSceneBindings.Instance, UnavailableSceneBindings.Instance,
            new UnavailableConversationReadiness("This saved chat is unavailable. " + reason
                + " You can close this tab and open another chat from Spaces."));
    }

    private static readonly CuiDocument UnavailableConversationDocument = new CuiRichParser().Parse(
        "<Cui><Container Type=\"Vertical Stack\"><Text id=\"saved-chat-unavailable\" text=\"Saved chat unavailable\" /></Container></Cui>");

    private static readonly CuiDocument UnavailableSpaceDocument = new CuiRichParser().Parse(
        """<Cui><Container Type="Vertical Stack"><Text id="selected-space-unavailable" text="Space unavailable" /></Container></Cui>""");

    private sealed class UnavailableConversationReadiness(string message, string code = "spaces-saved-chat-unavailable") : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(new CuiSceneAvailability(CuiSceneAvailabilityState.Unavailable,
                code, message));
        }
    }
}
