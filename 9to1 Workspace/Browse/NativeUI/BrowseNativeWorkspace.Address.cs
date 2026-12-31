using Haven.Core;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private enum OmniboxMode { Home, Files, Web, Ask }
    private bool _offerWeb;
    private bool _addressEditing, _siteInformation;
    private bool AtNewTab => _snapshot.SelectedTab.NativePage == BrowserNativePage.PrivateNewTab ||
        _snapshot.SelectedTab.Address is { Namespace: AppContentNamespace.Browse, Authority: "newtab" or "home", ResourceSegments.Count: 0 }
            or { Namespace: AppContentNamespace.Browse, Authority: "home", ResourceSegments: ["explore"] };
    private bool IsUtility => _snapshot.SelectedTab.NativePage is BrowserNativePage.History
        or BrowserNativePage.Bookmarks or BrowserNativePage.Downloads or BrowserNativePage.Settings;
    private bool ShowModeSwitcher => AtNewTab || _addressEditing || _addressDraft || IsAsking;

    internal void ObserveAddressFocus(bool editing)
    {
        if (_addressEditing == editing || _retiring || _disposed) return;
        _addressEditing = editing;
        if (editing) _siteInformation = false;
        Changed();
    }

    private string AppLocationLabel(AppContentAddress address)
    {
        if (_chrome.RegisteredAppTitle(address) is { Length: > 0 } name) return name;
        if (address.Namespace == AppContentNamespace.Browse && address.Authority == "newtab") return "New Tab";
        if (address.Namespace == AppContentNamespace.Browse && address.Authority == "home")
            return address.ResourceSegments.FirstOrDefault() switch
            {
                null or "explore" => "Explore", "apps" => "Apps", "briefing" => "Briefing",
                "settings" => "Settings", "library" => "Library", "models" => "Models",
                "dashboard" => "Dashboard", "events" => "Events", _ => "Home"
            };
        return System.Globalization.CultureInfo.CurrentUICulture.TextInfo.ToTitleCase(address.Authority);
    }

    private string LocationIcon(BrowseTabSnapshot tab)
    {
        if (tab.Address.IsWeb)
            return ChromeIcon(_snapshot.Security.Transport switch
            {
                BrowseTransportSecurity.SecureTransport => "https",
                BrowseTransportSecurity.InsecureTransport => "http",
                _ => "site"
            });
        return tab.NativePage switch
        {
            BrowserNativePage.Bookmarks => ChromeIcon("bookmark"),
            BrowserNativePage.History => ChromeIcon("clock"),
            BrowserNativePage.Downloads => ChromeIcon("download"),
            BrowserNativePage.Settings => ChromeIcon("settings"),
            _ => _tabIconSource?.Invoke(tab.Address) ?? ChromeIcon("apps")
        };
    }

    private bool TryGetLocationBinding(string path, out object? value)
    {
        var tab = _snapshot.SelectedTab;
        value = path switch
        {
            "ShowModeSwitcher" => ShowModeSwitcher,
            "ShowPageLocation" => !ShowModeSwitcher && _toolbarLayout.ShowBookmarkButton && CanShareLocation(tab),
            "ShowSiteControl" => !ShowModeSwitcher && (tab.Address.IsWeb || IsUtility),
            "ShowAppMark" => !ShowModeSwitcher && !tab.Address.IsWeb && !IsUtility,
            "LocationIcon" => LocationIcon(tab),
            "LocationName" => AppLocationLabel(tab.Address),
            "SiteHeading" => IsUtility ? "Haven Utility" : tab.Address.WebUri?.IdnHost ?? string.Empty,
            "SiteDetailsOpen" => _siteInformation && (tab.Address.IsWeb || IsUtility) && !ShowModeSwitcher,
            "SiteControlHint" => IsUtility ? "Haven Utility" : _snapshot.Security.Label + " · Site information",
            "SiteProtocol" => _snapshot.Security.Transport switch
            {
                BrowseTransportSecurity.SecureTransport => "HTTPS",
                BrowseTransportSecurity.InsecureTransport => "HTTP",
                _ => string.Empty
            },
            "ShowProtocol" => _searchViewportWidth >= 860 && _snapshot.Security.Transport != BrowseTransportSecurity.NoPage,
            "SiteDescription" => IsUtility ? $"{tab.Title} is part of Haven and runs on this device." :
                _snapshot.Security.Transport == BrowseTransportSecurity.NoPage
                ? "Connection details will appear when this page finishes loading." : _snapshot.Security.Explanation,
            _ => null
        };
        return value is not null;
    }
    private string? _addressError;
    private Guid _addressTab;
    private AppContentAddress? _lastLocation;
    internal event Action? AddressEditRequested;
    internal event Action? AddressCommitted;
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
        // An input presentation refresh may echo its friendly title. It is
        // never a typed query and never replaces the canonical location.
        if (value == _address || !_addressDraft && (value == ResolveAddressDisplay(_snapshot.SelectedTab) ||
            AtNewTab && value.Length == 0)) return;
        var hadPrefix = _addressDraft && BrowserAddressIntent.HasWebPrefix(_address);
        _address = value;
        _addressError = null;
        // A typed native address may pass through the current route on
        // the way to another one (plan → planner). Do not put the friendly
        // title under the caret on the next keypress.
        _addressDraft = value != CommittedAddress(_snapshot.SelectedTab) ||
            _addressDraft && _snapshot.SelectedTab.Address.Namespace == AppContentNamespace.NativeApp;
        // An explicit manual choice made after entering the prefix wins.
        if (!hadPrefix && BrowserAddressIntent.HasWebPrefix(value))
        {
            EndReferencePicker();
            _omniboxMode = OmniboxMode.Web;
        }
        if (IsAsking)
        {
            _addressDraft = true;
            UpdateMention();
            RememberAskDraft();
        }
        _offerWeb = _addressDraft && _omniboxMode != OmniboxMode.Web && BrowserAddressIntent.LooksLikeSite(value);
    }

    private void SetAddressMode(OmniboxMode mode)
    {
        if (IsAsking && mode != OmniboxMode.Ask) EndReferencePicker();
        _omniboxMode = mode;
        if (mode == OmniboxMode.Ask) BeginAsk();
        _offerWeb = false;
        _addressError = null;
        Changed();
        AddressEditRequested?.Invoke();
    }

    private static string CommittedAddress(BrowseTabSnapshot tab) =>
        BrowseOmniboxSearchRoute.TryParse(tab.Address, out var text, out _) ? text : tab.Address.ToString();

    private string? ValidateAddress(string text)
    {
        if (text.Length == 0) return IsAsking ? "Enter a question first." : "Enter a location or search first.";
        if (text.Any(char.IsControl)) return "Use a single line without control characters.";
        if (IsAsking) return null;
        if (AppContentAddress.IsReserved(text))
        {
            if (AppContentAddress.TryParse(text, out var route))
            {
                if (_chrome.RecognizesTypedLocation(route!, out var needsPreview)) return null;
                if (needsPreview) return BrowseChrome.PreviewAppMessage;
                if (route!.Namespace == AppContentNamespace.NativeApp && _snapshot.SelectedTab.Privacy != BrowserTabPrivacy.Standard)
                    return "Open 9to1 apps in a standard tab.";
            }
            return "This 9to1 address is invalid or cannot be opened here.";
        }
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
    private string OmniboxModeLabel => _omniboxMode switch { OmniboxMode.Home => "Explore", OmniboxMode.Files => "Files", OmniboxMode.Ask => "Ask", _ => "Web" };
    private string OmniboxModeIcon => _omniboxMode switch
    {
        OmniboxMode.Home => "avares://HavenOS.Apps.Browse.NativeUI/Assets/mode-explore.svg",
        OmniboxMode.Files => "avares://HavenOS.Apps.Browse.NativeUI/Assets/mode-files.svg",
        OmniboxMode.Ask => "avares://HavenOS.Apps.Browse.NativeUI/Assets/mode-ask.svg",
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

    private OmniboxMode DefaultAddressMode => !CanSearchLocal ? OmniboxMode.Web : _toolbarLayout.AddressMode switch
    {
        "Web" => OmniboxMode.Web,
        "Files" => OmniboxMode.Files,
        "Ask" when CanAsk => OmniboxMode.Ask,
        _ => OmniboxMode.Home
    };

    private void ApplyOmniboxLocation(BrowseTabSnapshot tab)
    {
        var changedTab = _addressTab != tab.Id;
        var changedLocation = changedTab || _lastLocation != tab.Address;
        if (changedLocation)
        {
            _siteInformation = false;
            _addressEditing = false;
        }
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
        else if (AtNewTab)
        {
            _omniboxMode = DefaultAddressMode;
            if (IsAsking) BeginAsk();
        }
        else if (changedTab)
            _omniboxMode = OmniboxMode.Home;
    }
}
