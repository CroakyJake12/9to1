using Haven.Core;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private static bool WebsiteRestricted(BrowseTabSnapshot tab) =>
        tab.Address.IsWeb && Haven.Browser.BrowserWebsiteDecision.IsRefusal(tab.Status);

    internal static bool NeedsEngineCard(BrowseTabSnapshot tab) =>
        WebsiteRestricted(tab) || tab.Address.IsWeb &&
        tab.EngineState is BrowseEngineState.AwaitingChoice or BrowseEngineState.Unsupported;

    private bool ChoosingDefault(BrowseTabSnapshot tab) =>
        tab.EngineState == BrowseEngineState.AwaitingChoice && tab.Privacy == BrowserTabPrivacy.Standard &&
        _chrome.ChosenDefault is null;

    private string EngineCardTitle(BrowseTabSnapshot tab)
    {
        if (WebsiteRestricted(tab)) return "Website unavailable";
        if (ChoosingDefault(tab)) return "Choose your default browser engine";
        if (tab.EngineState == BrowseEngineState.AwaitingChoice)
            return tab.Privacy == BrowserTabPrivacy.Private ? "Choose an engine for this private tab" : "Open this page";
        return tab.Engine == BrowseEngineKind.Gecko ? "Firefox is unavailable" : "Chromium is unavailable";
    }

    private string EngineCardMessage(BrowseTabSnapshot tab)
    {
        if (!NeedsEngineCard(tab)) return string.Empty;
        if (WebsiteRestricted(tab)) return tab.Status + " Review website rules in Browser settings or open a different address.";
        if (tab.EngineState == BrowseEngineState.Unsupported && !string.IsNullOrWhiteSpace(tab.Status))
            return tab.Status;
        if (!_chrome.QueryEngineCapability(BrowseEngineKind.Gecko) && !_chrome.QueryEngineCapability(BrowseEngineKind.Chromium))
            return "No supported engine is available. Your address is still in this tab. Open Browser settings to review your options.";
        if (ChoosingDefault(tab)) return "Your choice opens this page and future web tabs. Change it any time in Browser settings.";
        if (tab.EngineState == BrowseEngineState.AwaitingChoice && tab.Privacy == BrowserTabPrivacy.Private)
            return "Your choice applies only to this private tab.";
        return "Open the same address in this tab without changing your default.";
    }

    private string EngineCardButton(BrowseTabSnapshot tab, BrowseEngineKind engine)
    {
        var label = engine == BrowseEngineKind.Gecko ? "Firefox" : "Chromium";
        if (!NeedsEngineCard(tab)) return label;
        if (!_chrome.QueryEngineCapability(engine)) return label + " unavailable";
        if (ChoosingDefault(tab)) return "Use " + label;
        if (tab.EngineState == BrowseEngineState.Unsupported && tab.Engine == engine) return "Retry " + label;
        return "Open with " + label;
    }

    private async Task ChooseEngineAsync(BrowseEngineKind engine, CancellationToken token)
    {
        var tab = _snapshot.SelectedTab;
        if (WebsiteRestricted(tab) || !NeedsEngineCard(tab) || !_chrome.QueryEngineCapability(engine)) return;
        if (ChoosingDefault(tab))
        {
            await Operation(() => _chrome.SetDefaultEngineAsync(engine, token));
            if (!IsOriginalPublicationCurrent || _chrome.State.SelectedTabId != tab.Id ||
                _chrome.State.SelectedTab.Address != tab.Address) return;
            await Operation(() => _chrome.OpenContentAsync(tab.Address, false, tab.Id, token));
        }
        else if (tab.EngineState == BrowseEngineState.Unsupported && tab.Engine == engine)
            await Operation(() => _chrome.OpenContentAsync(tab.Address, false, tab.Id, token));
        else
            await Operation(() => _chrome.SetSelectedTabEngineAsync(engine, token));
    }
}
