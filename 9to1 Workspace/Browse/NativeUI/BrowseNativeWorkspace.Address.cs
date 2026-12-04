using Haven.Core;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private enum OmniboxMode { Explore, Web, Files }
    private OmniboxMode _omniboxMode = OmniboxMode.Web;
    private bool CanSearchLocal => _hostContext?.IsEmbedded == true && _snapshot.SelectedTab.Privacy == BrowserTabPrivacy.Standard;
    private string OmniboxModeLabel => _omniboxMode switch { OmniboxMode.Explore => "Explore", OmniboxMode.Files => "Files", _ => "Web" };

    private string OmniboxOption(OmniboxMode mode) =>
        (mode == _omniboxMode ? "✓ " : "") + mode;

    private static AppContentAddress? ResolveKnownExploreDestination(string text)
    {
        // Whole phrases only. An unrecognized or mixed-intent query stays local;
        // do not match on keywords or forward private text to a search engine.
        var route = text.ToLowerInvariant() switch
        {
            "games" or "open games" or "i want to build a game" => "9to1://games",
            "build" or "open build" => "9to1://dev",
            "youtube" or "open youtube" => "https://www.youtube.com/",
            _ => null
        };
        return route is null ? null : AppContentAddress.Parse(route);
    }

    private Task<BrowseChromeSnapshot> NavigateOmniboxAsync(CancellationToken token)
    {
        var text = _address.Trim();
        // Explicit routes retain their existing exact admission policy, including
        // refusing malformed privileged routes rather than sending them to search.
        if (_omniboxMode == OmniboxMode.Web || AppContentAddress.IsReserved(text) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            return _chrome.NavigateAsync(text, token);
        if (!CanSearchLocal) throw new InvalidOperationException("Explore and Files search require the current standard Home profile. Select Web for this tab.");
        if (_omniboxMode == OmniboxMode.Explore && ResolveKnownExploreDestination(text) is { } destination)
            return _chrome.OpenContentAsync(destination, openInNewTab: false,
                sourceTabId: _snapshot.SelectedTab.Id, cancellationToken: token);
        return _chrome.OpenContentAsync(BrowseOmniboxSearchRoute.Create(text, _omniboxMode == OmniboxMode.Files),
            openInNewTab: false, cancellationToken: token);
    }

    private void ApplyOmniboxLocation(BrowseTabSnapshot tab)
    {
        if (tab.Privacy == BrowserTabPrivacy.Standard && _hostContext?.IsEmbedded == true &&
            BrowseOmniboxSearchRoute.TryParse(tab.Address, out var text, out var filesOnly))
        { _address = text; _omniboxMode = filesOnly ? OmniboxMode.Files : OmniboxMode.Explore; }
        else
        {
            _address = tab.Address.ToString();
            if (tab.Privacy != BrowserTabPrivacy.Standard || _hostContext?.IsEmbedded != true)
                _omniboxMode = OmniboxMode.Web;
        }
    }
}
