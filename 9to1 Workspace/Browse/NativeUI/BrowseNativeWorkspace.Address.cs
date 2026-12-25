using Haven.Core;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private enum OmniboxMode { Home, Files, Web }
    private bool _offerWeb;
    private string? _addressError;
    private Guid _addressTab;
    private AppContentAddress? _lastLocation;
    internal event Action? AddressEditRequested;
    internal bool OffersWeb => _offerWeb && _addressDraft && _omniboxMode != OmniboxMode.Web && IsReady && !_busy;

    internal bool DismissAddressSuggestion()
    {
        if (!OffersWeb) return false;
        _offerWeb = false;
        Changed();
        return true;
    }

    private void EditAddress(string value)
    {
        if (value == _address) return;
        var hadPrefix = _addressDraft && BrowserAddressIntent.HasWebPrefix(_address);
        _address = value;
        _addressError = null;
        _addressDraft = value != CommittedAddress(_snapshot.SelectedTab);
        // An explicit manual choice made after entering the prefix wins.
        if (!hadPrefix && BrowserAddressIntent.HasWebPrefix(value))
            _omniboxMode = OmniboxMode.Web;
        _offerWeb = _addressDraft && _omniboxMode != OmniboxMode.Web && BrowserAddressIntent.LooksLikeSite(value);
    }

    private void SetAddressMode(OmniboxMode mode)
    {
        _omniboxMode = mode;
        _offerWeb = false;
        _addressError = null;
        Changed();
        AddressEditRequested?.Invoke();
    }

    private static string CommittedAddress(BrowseTabSnapshot tab) =>
        BrowseOmniboxSearchRoute.TryParse(tab.Address, out var text, out _) ? text : tab.Address.ToString();

    private string? ValidateAddress(string text)
    {
        if (text.Length == 0) return "Enter a location or search first.";
        if (text.Any(char.IsControl)) return "Use a single line without control characters.";
        if (AppContentAddress.IsReserved(text))
            return AppContentAddress.TryParse(text, out var route) && route!.Namespace != AppContentNamespace.Cui
                ? null : "This 9to1 address is invalid or cannot be opened here.";
        if (BrowserAddressIntent.HasWebPrefix(text))
            return AppContentAddress.TryParse(text, out var web) && web!.IsWeb
                ? null : "Check the web address. Use a valid host and leave out sign-in details.";
        if (_omniboxMode == OmniboxMode.Web)
        {
            if (text.Contains("://", StringComparison.Ordinal)) return "Use an HTTP or HTTPS web address.";
            try
            {
                var result = BrowserNativeRequestPolicy.AssessTopLevel(BrowserSessionService.NormaliseAddress(text));
                return result.IsAllowed ? null : result.Reason;
            }
            catch (UriFormatException) { return "Check the web address and try again."; }
        }
        return text.Length > 256 ? "Shorten the search to 256 characters or fewer." : null;
    }

    private OmniboxMode _omniboxMode = OmniboxMode.Web;
    private bool CanSearchLocal => _hostContext?.IsEmbedded == true && _snapshot.SelectedTab.Privacy == BrowserTabPrivacy.Standard;
    private string OmniboxModeLabel => _omniboxMode switch { OmniboxMode.Home => "Explore", OmniboxMode.Files => "Files", _ => "Web" };
    private string OmniboxModeIcon => _omniboxMode switch
    {
        OmniboxMode.Home => "avares://HavenOS.Apps.Browse.NativeUI/Assets/mode-explore.svg",
        OmniboxMode.Files => "avares://HavenOS.Apps.Browse.NativeUI/Assets/mode-files.svg",
        _ => "avares://HavenOS.Apps.Browse.NativeUI/Assets/mode-web.svg"
    };

    private Task<BrowseChromeSnapshot> NavigateOmniboxAsync(CancellationToken token)
    {
        var text = _address.Trim();
        // Explicit routes retain their existing exact admission policy, including
        // refusing malformed privileged routes rather than sending them to search.
        if (_omniboxMode == OmniboxMode.Web || AppContentAddress.IsReserved(text) ||
            _omniboxMode == OmniboxMode.Home && (BrowserAddressIntent.HasWebPrefix(text) || BrowserAddressIntent.LooksLikeSite(text)))
            return _chrome.NavigateAsync(text, token);
        if (!CanSearchLocal) throw new InvalidOperationException("9to1 and Files search require the current standard Home profile. Select Web for this tab.");
        return _chrome.OpenContentAsync(BrowseOmniboxSearchRoute.Create(text, _omniboxMode == OmniboxMode.Files),
            openInNewTab: false, cancellationToken: token);
    }

    private void ApplyOmniboxLocation(BrowseTabSnapshot tab)
    {
        var changedTab = _addressTab != tab.Id;
        var changedLocation = changedTab || _lastLocation != tab.Address;
        _addressTab = tab.Id;
        _lastLocation = tab.Address;
        _offerWeb = false;
        _addressError = null;
        _address = CommittedAddress(tab);
        if (!changedLocation && CanSearchLocal) return;
        if (!CanSearchLocal || tab.Address.IsWeb)
            _omniboxMode = OmniboxMode.Web;
        else if (BrowseOmniboxSearchRoute.TryParse(tab.Address, out _, out var filesOnly))
            _omniboxMode = filesOnly ? OmniboxMode.Files : OmniboxMode.Home;
        else if (changedTab)
            _omniboxMode = OmniboxMode.Home;
    }
}
