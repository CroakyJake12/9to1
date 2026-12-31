using System.Text.Json;
using Haven.Application;
using Haven.Browser;
using Haven.Core;

namespace HavenOS.Apps.Browse;

public enum BrowseEngineState { Ready, Unsupported, Crashed, NativePage, NativeApp, AwaitingChoice }
public enum BrowseTransportSecurity { NoPage, SecureTransport, InsecureTransport }

public sealed partial record BrowseEngineTabRequest(
    Guid TabId,
    BrowserTabPrivacy Privacy,
    string ProfileDirectory,
    Uri InitialAddress,
    BrowseEngineKind Engine = BrowseEngineKind.Gecko);

public sealed record BrowsePopupRequest(Uri Address);
public sealed record BrowseEngineCrash(string Reason);

/// <summary>
/// Platform composition seam for a native browser engine. Browse owns the chrome and state;
/// a platform adapter owns only the native web renderer for one isolated tab/profile.
/// </summary>
public interface IBrowseEngineTab : IEmbeddedBrowserHost, IAsyncDisposable
{
    event EventHandler<BrowsePopupRequest>? PopupRequested;
    event EventHandler<BrowseEngineCrash>? Crashed;
}

public interface IBrowseEngineHostFactory
{
    bool IsSupported { get; }
    string UnsupportedReason { get; }
    Task<IBrowseEngineTab> CreateAsync(BrowseEngineTabRequest request, CancellationToken cancellationToken);
}

public sealed record BrowseTabSnapshot(
    Guid Id,
    string Title,
    AppContentAddress Address,
    BrowserTabPrivacy Privacy,
    BrowseEngineState EngineState,
    bool CanGoBack,
    bool CanGoForward,
    bool IsLoading,
    string Status)
{
    public BrowseEngineKind Engine { get; init; } = BrowseEngineKind.Gecko;
    public BrowseEngineKind? TabEnginePreference { get; init; }
    public BrowseEngineKind? SiteEnginePreference { get; init; }
    public BrowserNativePage NativePage { get; init; }
    public string? RestoreGuidance { get; init; }
    public bool IsPausedPreview { get; init; }
    public bool NeedsPreviewOptIn { get; init; }
    public string ProfileId { get; init; } = string.Empty;
    public string IconKey { get; init; } = "web";
    public bool IsHome { get; init; }
    public bool CanSaveLocation { get; init; }
    public bool IsPinned { get; init; }
    public bool IsCloseable { get; init; } = true;
    public Guid? GroupId { get; init; }
    public string GroupName { get; init; } = string.Empty;
    public bool IsGroupCollapsed { get; init; }
}

public sealed record BrowseSecuritySnapshot(
    BrowseTransportSecurity Transport,
    string Label,
    string Explanation);

public sealed record BrowseDownloadSnapshot(
    bool IsSupported,
    string Status,
    IReadOnlyList<BrowserDownloadRecord> Items)
{
    public IReadOnlyList<BrowsePendingDownloadObservation> Pending { get; init; } = [];
    public string ReviewStatus { get; init; } = string.Empty;
}

public sealed record BrowseChromeSnapshot(
    IReadOnlyList<BrowseTabSnapshot> Tabs,
    Guid SelectedTabId,
    IReadOnlyList<BrowserBookmark> Bookmarks,
    IReadOnlyList<BrowserHistoryEntry> History,
    IReadOnlyList<BrowserSitePermission> Permissions,
    BrowseDownloadSnapshot Downloads,
    BrowseSecuritySnapshot Security,
    string FindQuery,
    int ZoomPercent,
    string PopupStatus,
    string Status)
{
    public IReadOnlyList<Guid> PaneTabIds { get; init; } = [];
    public Haven.Core.SplitOrientation SplitOrientation { get; init; } = Haven.Core.SplitOrientation.Vertical;
    public double PrimaryPaneRatio { get; init; } = 0.5;
    public IReadOnlyList<BrowseTabGroupProjection> Groups { get; init; } = [];
    public IReadOnlyList<BrowseSplitViewProjection> SplitViews { get; init; } = [];
    public Guid? ActiveSplitViewId { get; init; }
    public IReadOnlyList<BrowseChrome.PausedTab> PausedTabs { get; init; } = [];
    public BrowseTabSnapshot SelectedTab => Tabs.Single(tab => tab.Id == SelectedTabId);
}

/// <summary>
/// Browse-owned application state. It composes the existing browser session, persistence,
/// permission, popup, private-profile, download, and recovery contracts without implementing
/// a web engine or platform WebView.
/// </summary>
public sealed partial class BrowseChrome : IAsyncDisposable
{
    private readonly BrowserDataService _data;
    private readonly IAppPaths _profilePaths;
    private readonly IBrowseTabSessionPersistence? _tabSessionPersistence;
    private readonly Haven.Application.IRuntimeRecoveryLedger? _recoveryLedger;
    private readonly object _permissionStoreGate = new();
    private readonly Dictionary<string, BrowserSitePermissionStore> _permissionStores = new(StringComparer.Ordinal);
    private readonly BrowserPrivateProfileManager _privateProfiles;
    private readonly BrowseEnginePreferencesStore _enginePreferences;
    private BrowseEngineSelectionPolicy _enginePolicy;
    private readonly IBrowseEngineHostFactory? _engineFactory;
    private readonly IBrowserAutomationService? _automation;
    private readonly BrowserRecoveryLimiter _recovery = new(3, TimeSpan.FromMinutes(1));
    private readonly List<TabRuntime> _tabs = [];
    private readonly List<Guid> _paneTabIds = [];
    private readonly List<BrowseTabGroupProjection> _tabGroups = [];
    private Haven.Core.SplitOrientation _splitOrientation = Haven.Core.SplitOrientation.Vertical;
    private double _primaryPaneRatio = 0.5;
    private IReadOnlyList<BrowserDownloadRecord> _downloads = [];
    private Guid _selectedTabId;
    private long _selectionRequestVersion;
    private string _popupStatus = "No popup request.";
    private string _status = "Browse is starting.";
    private bool _disposed;

    private BrowseChrome(
        IAppPaths paths,
        IBrowseEngineHostFactory? engineFactory,
        IBrowserAutomationService? automation,
        BrowseEnginePreferences preferences,
        IBrowseAppContentFactory? appContentFactory,
        IBrowseInternalContentFactory? internalContentFactory,
        string homeProfileId,
        IBrowseTabSessionPersistence? tabSessionPersistence,
        Haven.Application.IRuntimeRecoveryLedger? recoveryLedger = null)
    {
        _profilePaths = paths;
        _data = new BrowserDataService(paths);
        _tabSessionPersistence = tabSessionPersistence;
        _recoveryLedger = recoveryLedger;
        _permissionStores[homeProfileId] = new BrowserSitePermissionStore(paths, homeProfileId, homeProfileId);
        _privateProfiles = new BrowserPrivateProfileManager(paths.BrowserProfileDirectory);
        _enginePreferences = new BrowseEnginePreferencesStore(paths);
        _enginePolicy = BrowseEngineSelectionPolicy.Restore(preferences);
        _engineFactory = engineFactory;
        _automation = automation;
        _appContentFactory = appContentFactory;
        _internalContentFactory = internalContentFactory;
        _homeProfileId = homeProfileId;
        StandardProfileDirectory = paths.BrowserProfileDirectory;
    }

    public string StandardProfileDirectory { get; }
    public bool HasUnassignedLegacyProfileData => Haven.Browser.BrowserProfileStorage.HasUnassignedLegacyData(_profilePaths);
    public event EventHandler<BrowseChromeSnapshot>? StateChanged;

    /// <summary>Reads the visible page text from one open browser tab through its
    /// existing native engine session. Used only for explicit contextual-agent
    /// source capture for that real tab; missing/retired tabs are refused.</summary>
    public async Task<string> ReadTabTextAsync(Guid tabId, CancellationToken cancellationToken)
    {
        var tab = _tabs.FirstOrDefault(item => item.Id == tabId)
            ?? throw new InvalidOperationException("The browser tab is no longer open.");
        return await tab.Session.ExtractVisibleTextAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Raised only after ordinary unsaved-work preflight accepted retirement.
    /// Observers cannot prevent the original resources from being drained.</summary>
    public event EventHandler? RetirementStarted;
    private static readonly AsyncLocal<RetirementNotification?> LogicalRetirementNotification = new();
    private sealed class RetirementNotification(BrowseChrome owner, RetirementNotification? parent)
    {
        public BrowseChrome Owner { get; } = owner;
        public RetirementNotification? Parent { get; } = parent;
        public volatile bool Active = true;
    }

    public static async Task<BrowseChrome> CreateAsync(
        IAppPaths paths,
        IBrowseEngineHostFactory? engineFactory = null,
        IBrowserAutomationService? automation = null,
        CancellationToken cancellationToken = default,
        IBrowseAppContentFactory? appContentFactory = null,
        IBrowseInternalContentFactory? internalContentFactory = null,
        string homeProfileId = "",
        IBrowseTabSessionPersistence? tabSessionPersistence = null,
        bool deferBackgroundRestoration = false,
        Haven.Application.IRuntimeRecoveryLedger? recoveryLedger = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var preferenceStore = new BrowseEnginePreferencesStore(paths);
        var preferences = await preferenceStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var chrome = new BrowseChrome(paths, engineFactory, automation, preferences,
            appContentFactory, internalContentFactory, homeProfileId, tabSessionPersistence, recoveryLedger);
        try
        {
            BrowseTabSessionProjection? projected = null;
            if (tabSessionPersistence is not null)
            {
                var originalLoad = tabSessionPersistence.LoadAsync(cancellationToken)
                    ?? throw new InvalidOperationException("The workspace owner supplied no original session load task.");
                chrome.RetainAppSource(originalLoad); projected = await originalLoad.ConfigureAwait(false);
            }
            // The same preference applies to the genuine owner-backed projection and
            // the local store. The owner's original load above is still retained/awaited.
            var stored = chrome._data.Settings.RestoreTabs
                ? (tabSessionPersistence is not null ? projected?.Tabs ?? [] : chrome._data.Tabs)
                : [];
            foreach (var tab in stored)
            {
                // Older versions may have left private tabs in the session file; never restore them.
                if (tab.Privacy == BrowserTabPrivacy.Private) continue;
                if (!TryStoredAddress(tab.Address, out var address)) continue;
                var effectiveProfileId = string.IsNullOrEmpty(tab.ProfileId) ? homeProfileId : tab.ProfileId;
                if (chrome._tabs.Any(existing => existing.Id == tab.Id || (IsHomeAddress(address!) && existing.IsHome && existing.ProfileId == effectiveProfileId))) continue;
                // Retain the original record and document metadata in its owning
                // window. Loading is not authority to discard an unmounted tab.
                // Safe mode and crash-quarantined targets also pause automatically
                // so one broken tab can never trap the app in a startup crash loop.
                var pausedForSafety = Haven.Application.RuntimeSafetyState.IsSafeMode ||
                    recoveryLedger?.IsQuarantined(address!.Value) == true;
                if (tabSessionPersistence is not null && !IsHomeAddress(address!) &&
                    (tab.RestoreOnRequest || pausedForSafety))
                {
                    if (effectiveProfileId == homeProfileId)
                        chrome._pausedTabs.TryAdd(tab.Id, tab with { ProfileId = effectiveProfileId });
                    continue;
                }
                await chrome.AddRuntimeAsync(tab.Id, tab.Title, address!, tab.Privacy, tab.Group, cancellationToken,
                    string.IsNullOrEmpty(tab.ProfileId) ? homeProfileId : tab.ProfileId, restoring: true,
                    isPinned: tab.IsPinned == true, titleOverride: tab.TitleOverride,
                    deferInitialization: deferBackgroundRestoration,
                    boardPageRestoreHint: tabSessionPersistence is not null ? tab.BoardPageRestoreHint : null).ConfigureAwait(false);
            }

            if (internalContentFactory is not null && !chrome._tabs.Any(tab => tab.IsHome))
                await chrome.AddRuntimeAsync(Guid.NewGuid(), "Explore", HomeAddress, BrowserTabPrivacy.Standard,
                    string.Empty, cancellationToken, homeProfileId, restoring: true).ConfigureAwait(false);

            if (chrome._tabs.Count == 0)
            {
                var home = AppContentAddress.Parse(chrome._data.Settings.HomePage);
                await chrome.AddRuntimeAsync(Guid.NewGuid(), "New tab", home, BrowserTabPrivacy.Standard, string.Empty, cancellationToken).ConfigureAwait(false);
            }

            // Startup restoration controls opening tabs, not the user's recovery history.
            // Keep closed-tab ownership before the first save, including closed-only groups.
            if (tabSessionPersistence is not null) chrome.RestoreClosedTabs(projected?.ClosedTabs ?? []);
            else chrome.RestoreStandaloneClosedTabs();
            var groups = projected?.Groups;
            if (!chrome._data.Settings.RestoreTabs)
            {
                var recoveryGroupIds = chrome.CaptureClosedTabs().Select(item =>
                    TryGetGroupId(item.Tab.Group, out var id) ? id : Guid.Empty).ToHashSet();
                // Open members remain in the canonical owner; none were opened in this chrome.
                groups = groups?.Where(group => recoveryGroupIds.Contains(group.Id))
                    .Select(group => group with { OrderedTabIds = Array.Empty<Guid>() }).ToArray();
            }
            if (chrome._pausedTabs.Count > 0)
                groups = groups?.Select(group => group with
                {
                    OrderedTabIds = group.OrderedTabIds.Where(id => !chrome._pausedTabs.ContainsKey(id)).ToArray()
                }).ToArray();
            chrome.RestoreTabGroups(groups);

            chrome.NormalizeTabPlacement();
            chrome._selectedTabId = projected?.SelectedTabId is { } restoredSelection && chrome._tabs.Any(tab => tab.Id == restoredSelection)
                ? restoredSelection : chrome._tabs.FirstOrDefault(tab => tab.IsHome)?.Id ?? chrome._tabs[0].Id;
            if (chrome._data.Settings.RestoreTabs)
            {
                chrome.RestoreSplitViews(projected);
            }
            foreach (var id in chrome._paneTabIds.Count == 2 ? chrome._paneTabIds.ToArray() : [chrome._selectedTabId])
            {
                var restoringTab = chrome.RequireTab(id);
                Haven.Application.RuntimeOperationToken? op = null;
                if (recoveryLedger is not null && !restoringTab.IsHome)
                    op = await recoveryLedger.BeginOperationAsync("tab-restore", restoringTab.Address.Value, restoringTab.Title, cancellationToken).ConfigureAwait(false);
                try
                {
                    await chrome.EnsureRestoredTabInitializedAsync(restoringTab, cancellationToken).ConfigureAwait(false);
                    if (op is not null && recoveryLedger is not null)
                        await recoveryLedger.CompleteOperationAsync(op, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (recoveryLedger is not null && !restoringTab.IsHome)
                        await recoveryLedger.RecordFailureAsync("tab-restore", restoringTab.Address.Value, restoringTab.Title, ex.Message, CancellationToken.None).ConfigureAwait(false);
                    if (op is not null && recoveryLedger is not null)
                        await recoveryLedger.CompleteOperationAsync(op, CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
            }
            chrome._status = chrome.SelectedRuntime().EngineState == BrowseEngineState.Ready
                ? "Browse is ready."
                : chrome.SelectedRuntime().Status;
            await chrome._privateProfiles.CleanupOrphansAsync(
                chrome._tabs.Where(tab => tab.Privacy == BrowserTabPrivacy.Private).Select(tab => tab.Id).ToHashSet(),
                cancellationToken).ConfigureAwait(false);
            if (internalContentFactory is not null || tabSessionPersistence is not null) await chrome.SaveTabsAsync(cancellationToken).ConfigureAwait(false);
            return chrome;
        }
        catch (Exception startupFailure)
        {
            try { await chrome.RetireFailedStartupAsync().ConfigureAwait(false); }
            catch (Exception cleanupFailure) { throw new AggregateException("Browse startup and original retirement failed.", startupFailure, cleanupFailure); }
            throw;
        }
    }

    public BrowseEngineKind? ChosenDefault => _enginePolicy.DefaultChosen ? _enginePolicy.DefaultEngine : null;

    // A retained URL is an intent, not consent to launch a particular engine.
    // Existing site and tab rules take precedence, including after restoration.
    private bool NeedsEngineChoice(Uri address, Guid id) =>
        _enginePolicy.NeedsDefault(address, id);

    private static void AwaitEngineChoice(TabRuntime tab)
    {
        tab.EngineState = BrowseEngineState.AwaitingChoice;
        tab.Status = tab.Privacy == BrowserTabPrivacy.Private
            ? "Choose an engine for this private tab." : "Choose your default browser engine.";
    }

    public bool EngineAvailable => _engineFactory?.IsSupported == true;
    public string EngineUnsupportedReason => _engineFactory is null
        ? "Interactive browsing is unavailable because no native browser engine is registered."
        : _engineFactory.UnsupportedReason;
    public BrowseChromeSnapshot State => CaptureState();

    public async Task<BrowseChromeSnapshot> SetDefaultEngineAsync(BrowseEngineKind engine, CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        var before = _enginePolicy.Capture();
        _enginePolicy.SetDefault(engine);
        try { await SaveEnginePreferencesAsync(cancellationToken).ConfigureAwait(false); }
        catch
        {
            _enginePolicy = BrowseEngineSelectionPolicy.Restore(before);
            throw;
        }
        _status = $"Default browser engine set to {engine}. New tabs use this choice unless a site has its own preference.";
        return Publish();
    }

    public Task<BrowseChromeSnapshot> SetSiteEngineAsync(BrowseEngineKind engine, CancellationToken cancellationToken = default) =>
        RetainContentTransition(() => SetSiteEngineCoreAsync(engine, cancellationToken), cancellationToken);

    private async Task<BrowseChromeSnapshot> SetSiteEngineCoreAsync(BrowseEngineKind engine, CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        var tab = SelectedRuntime();
        if (!tab.Address.IsWeb)
        {
            _status = "A site-specific engine preference is available after opening an HTTP or HTTPS page.";
            return Publish();
        }
        _enginePolicy.SetSiteOverride(tab.Address.WebUri!, engine);
        await SaveEnginePreferencesAsync(cancellationToken).ConfigureAwait(false);
        await SetTabEngineAsync(tab, _enginePolicy.Resolve(tab.Address.WebUri!, tab.Id), cancellationToken, persistTabOverride: false).ConfigureAwait(false);
        _status = _enginePolicy.TabOverrides.ContainsKey(tab.Id)
            ? $"Site preference set to {engine}. This tab keeps its explicit engine choice."
            : $"Site preference set to {engine}. " + tab.Status;
        return Publish();
    }

    public Task<BrowseChromeSnapshot> SetSelectedTabEngineAsync(BrowseEngineKind engine, CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept(); cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(engine)) throw new ArgumentOutOfRangeException(nameof(engine));
        var tab = SelectedRuntime();
        if (!tab.Address.IsWeb) throw new InvalidOperationException("Native Browse pages do not use a web engine.");
        // An explicit Chromium switch acquires or retires real renderer ownership.
        // Its unresolved original must still be joined after a completed failure.
        // Both genuine engines acquire or retire real renderer ownership. Their
        // unresolved original must still be joined after a completed failure.
        return RetainContentTransition(() => SetTabEngineAsync(tab, engine, cancellationToken), cancellationToken,
            blocksRetirement: true);
    }

    private async Task<BrowseChromeSnapshot> SetTabEngineAsync(TabRuntime tab, BrowseEngineKind engine, CancellationToken cancellationToken, bool persistTabOverride = true, Uri? initialAddress = null)
    {
        using var transition = AdmitContentTransition();
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(engine)) throw new ArgumentOutOfRangeException(nameof(engine));
        if (!tab.Address.IsWeb)
            throw new InvalidOperationException("Native Browse pages do not use a web engine.");
        var hadOverride = _enginePolicy.TabOverrides.TryGetValue(tab.Id, out var previousOverride);
        if (tab.Engine == engine && tab.EngineState != BrowseEngineState.AwaitingChoice)
        {
            if (persistTabOverride)
            {
                _enginePolicy.SetTabOverride(tab.Id, engine);
                await SaveEnginePreferencesAsync(cancellationToken).ConfigureAwait(false);
            }
            return Publish();
        }
        var previous = tab.Engine;
        var awaitingChoice = tab.EngineState == BrowseEngineState.AwaitingChoice;
        var previousAddress = tab.Address;
        var explicitSwitch = persistTabOverride && initialAddress is null;
        await ReleaseHostAsync(tab).ConfigureAwait(false);
        tab.Engine = engine;
        if (initialAddress is not null) tab.Address = AppContentAddress.Parse(initialAddress.AbsoluteUri);
        var startup = new EngineStartupAttempt();
        try
        {
            if (IsEngineAvailable(tab.Engine)) await AttachHostAsync(tab, cancellationToken, startup).ConfigureAwait(false);
            else
            {
                tab.EngineState = BrowseEngineState.Unsupported;
                tab.Status = EngineUnavailableReason(tab.Engine);
            }
            if (persistTabOverride)
            {
                _enginePolicy.SetTabOverride(tab.Id, engine);
                await SaveEnginePreferencesAsync(cancellationToken).ConfigureAwait(false);
            }
            _status = tab.EngineState == BrowseEngineState.Ready ? $"This tab now uses {engine}." : EngineUnavailableReason(engine);
        }
        catch (Exception switchFailure) when (switchFailure is not OutOfMemoryException)
        {
            if (persistTabOverride) _enginePolicy.SetTabOverride(tab.Id, hadOverride ? previousOverride : null);
            try
            {
                // A preference write can fail after the new renderer was created.
                // Retire that exact renderer before restoring the previous backend.
                await ReleaseHostAsync(tab).ConfigureAwait(false);
                tab.Engine = previous;
                tab.Address = previousAddress;
                if (awaitingChoice) AwaitEngineChoice(tab);
                else if (IsEngineAvailable(previous)) await AttachHostAsync(tab, CancellationToken.None).ConfigureAwait(false);
                else
                {
                    tab.EngineState = BrowseEngineState.Unsupported;
                    tab.Status = EngineUnavailableReason(previous);
                }
            }
            catch (Exception recoveryFailure) when (recoveryFailure is not OutOfMemoryException)
            {
                tab.EngineState = BrowseEngineState.Crashed;
                tab.Status = "Engine switch failed and the previous renderer could not be restored.";
                throw new AggregateException(tab.Status, switchFailure, recoveryFailure);
            }
            if (switchFailure is IEnginePreHandshakeUnavailable drained)
            {
                var settled = TrySettleDrainedEngineStartup(startup, switchFailure);
                if (explicitSwitch && settled)
                {
                    _status = switchFailure is ChromiumPreHandshakeUnavailable
                        ? "Chromium could not start. This tab kept its previous engine and address."
                        : "Firefox could not start. This tab kept its previous engine and address.";
                    tab.Status = _status;
                    return Publish();
                }
            }
            else TrySettleRestoredEngineStartup(startup, switchFailure);
            throw;
        }
        return Publish();
    }

    private Task SaveEnginePreferencesAsync(CancellationToken cancellationToken)
    {
        var captured = _enginePolicy.Capture();
        var standardTabIds = _tabs.Where(tab => tab.Privacy == BrowserTabPrivacy.Standard).Select(tab => tab.Id).ToHashSet();
        var original = _enginePreferences.SaveAsync(captured with
        {
            TabOverrides = (captured.TabOverrides ?? new Dictionary<Guid, BrowseEngineKind>())
                .Where(entry => standardTabIds.Contains(entry.Key))
                .ToDictionary(entry => entry.Key, entry => entry.Value)
        }, cancellationToken);
        lock (_nativeSourceGate) _originalNativeSources.Add(original);
        return original;
    }

    public Task<BrowseChromeSnapshot> NewTabAsync(bool isPrivate, CancellationToken cancellationToken = default) =>
        RetainContentTransition(() => NewTabCoreAsync(isPrivate, cancellationToken), cancellationToken, _internalContentFactory is not null);

    private async Task<BrowseChromeSnapshot> NewTabCoreAsync(bool isPrivate, CancellationToken cancellationToken)
    {
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        var privacy = isPrivate ? BrowserTabPrivacy.Private : BrowserTabPrivacy.Standard;
        // A private tab must never enter the personal Home canvas (its factory refuses
        // private privacy); it opens the dedicated private new-tab native page instead.
        var home = isPrivate && _internalContentFactory is not null
            ? AppContentAddress.Parse(BrowserNativePages.Address(BrowserNativePage.PrivateNewTab).AbsoluteUri)
            : _internalContentFactory is not null ? NewTabAddress : AppContentAddress.Parse(_data.Settings.HomePage);
        var tab = await AddRuntimeAsync(Guid.NewGuid(), isPrivate ? "Private tab" : "New tab", home, privacy, string.Empty, cancellationToken).ConfigureAwait(false);
        SelectTabPresentation(tab.Id);
        _status = isPrivate
            ? "Private tab opened. History, permissions, downloads, and tab state are not persisted by Browse."
            : "New tab opened.";
        await SaveTabsAsync(cancellationToken).ConfigureAwait(false);
        return Publish();
    }

    public async Task<BrowseChromeSnapshot> SelectTabAsync(Guid tabId, CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        long request;
        lock (_nativeSourceGate) request = Interlocked.Increment(ref _selectionRequestVersion);
        var tab = RequireTab(tabId);
        var restoredSplit = _splitViews.SingleOrDefault(split => split.PaneTabIds.Contains(tabId));
        foreach (var id in restoredSplit?.PaneTabIds ?? [tabId])
            await EnsureRestoredTabInitializedAsync(RequireTab(id), cancellationToken).ConfigureAwait(false);
        // Loading a previously dormant editor must not select it after a later user click.
        // Its actual initialization remains retained and completes normally.
        if (request != Volatile.Read(ref _selectionRequestVersion)) return State;
        if (tab.EngineState == BrowseEngineState.AwaitingChoice && tab.Address.WebUri is { } web &&
            !NeedsEngineChoice(web, tab.Id))
        {
            await RunNavigationAsync(tab, (current, token) => InitializeRuntimeContentAsync(current, false, token),
                cancellationToken).ConfigureAwait(false);
            if (request != Volatile.Read(ref _selectionRequestVersion)) return State;
        }
        bool selectionChanged;
        lock (_nativeSourceGate)
        {
            // Reservation and final selection use the same short owner gate
            // as an explicit saved-location adoption; never wait or publish here.
            selectionChanged = request == Volatile.Read(ref _selectionRequestVersion) && _selectedTabId != tab.Id;
            if (selectionChanged)
            {
                SelectTabPresentation(tab.Id);
                _status = tab.EngineState == BrowseEngineState.Crashed
                    ? "This tab's web renderer crashed. Recovery is available." : tab.Status;
            }
        }
        // Clicking the active tab is a no-op, including its durable split object.
        // Do not write the whole workspace or invalidate every editor for it.
        if (!selectionChanged) return State;
        if (_tabSessionPersistence is not null)
        {
            // The selected runtime already exists. If its session write must
            // await a prior page commit or storage, acknowledge the actual
            // in-memory selection without waiting for that write to settle.
            // Do not acknowledge durability: the original command still joins
            // the exact save, and its failure remains observable.
            var save = SaveTabsAsync(cancellationToken);
            Exception? publicationFailure = null;
            if (selectionChanged && !save.IsCompleted)
            {
                try { Publish(); }
                catch (Exception failure) { publicationFailure = failure; }
            }
            try { await save.ConfigureAwait(false); }
            catch (Exception failure) when (publicationFailure is not null)
            {
                throw new AggregateException("Browse retained selection notification and session save failures.",
                    publicationFailure, failure);
            }
            if (publicationFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(publicationFailure).Throw();
        }
        // Re-read current state rather than replaying an earlier snapshot.
        return Publish();
    }

    public Task<BrowseChromeSnapshot> CloseTabAsync(Guid tabId, CancellationToken cancellationToken = default) =>
        RetainContentTransition(() => CloseTabCoreAsync(tabId, cancellationToken), cancellationToken);

    private async Task<BrowseChromeSnapshot> CloseTabCoreAsync(Guid tabId, CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        var tab = RequireTab(tabId);
        if (tab.IsHome) { _status = "Explore stays available in this window."; return Publish(); }
        // Owner report 21 Nov, second shape: content (measured live: the Write document) can
        // re-create its preparation lease BETWEEN acquisition and begin, and the begin-side
        // churn vetoed the tab with no retry at all - surfacing only the shell's generic
        // action-failure banner. Acquire and begin are therefore re-asked together, bounded.
        ContentCloseAttempt preparation;
        for (var settle = 3; ; settle--)
        {
            var acquired = await AcquireContentCloseSettledAsync(tab, cancellationToken).ConfigureAwait(false);
            if (acquired is null)
            { _status = "Finish or save the app's pending work before closing this tab."; return Publish(); }
            preparation = acquired;
            try { BeginContentClose(preparation); break; }
            catch (BrowseCloseVetoException veto) when (veto.StaleAcquisition && settle > 1)
            {
                ReportCloseRefusal("begin-settle", "tab " + tab.Address +
                    " went stale before its close began; re-asking (" + (settle - 1) + " re-ask(s) remain)");
                // Nothing began, so this is the plain release path - the same Finish the
                // refusal and abort flows use (abort + no-op join + cause aggregation).
                await FinishContentAttemptAsync(preparation).ConfigureAwait(false);
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                // Any other begin outcome unwinds EXACTLY as the pre-fix inline begin did:
                // FinishContentAttemptAsync aborts what never began AND joins the accepted/
                // reported originals (pinned by Strong_throwing_begin_unsubscribe_still_
                // observes_and_joins_reported_original_close), then raises the exact cause.
                await FinishContentAttemptAsync(preparation, error).ConfigureAwait(false);
                throw;
            }
        }
        Exception? preparationFailure = null;
        try
        {
        cancellationToken.ThrowIfCancellationRequested();
        var index = _tabs.IndexOf(tab);
        var wasSelected = tab.Id == _selectedTabId;
        BrowseEngineKind? engineOverride = _enginePolicy.TabOverrides.TryGetValue(tab.Id, out var explicitEngine) ? explicitEngine : null;
        await ReleaseContentAsync(tab).ConfigureAwait(false);
        lock (_nativeSourceGate) _tabs.Remove(tab);
        RemoveSplitViewForClosedTab(tab.Id);
        _enginePolicy.SetTabOverride(tab.Id, null);
        if (_tabs.Count == 0)
        {
            try
            {
                var home = _internalContentFactory is not null ? HomeAddress : AppContentAddress.Parse(_data.Settings.HomePage);
                var replacementId = Guid.NewGuid();
                _selectedTabId = replacementId;
                await AddRuntimeAsync(replacementId, "New tab", home, BrowserTabPrivacy.Standard, string.Empty, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Keep a valid canonical owner if the replacement engine cannot
                // start. The retired original renderer is explicitly recoverable.
                lock (_nativeSourceGate) { _tabs.Add(tab); _selectedTabId = tab.Id; }
                _enginePolicy.SetTabOverride(tab.Id, engineOverride);
                tab.EngineState = BrowseEngineState.Crashed;
                tab.Status = "The replacement tab could not start. Recover this tab or retry closing it.";
                _status = tab.Status;
                throw;
            }
        }
        else if (wasSelected)
        {
            SelectTabPresentation(_tabs[Math.Clamp(index, 0, _tabs.Count - 1)].Id);
        }
        // Selection must already identify a surviving tab before any later I/O
        // can fail; callers must still be able to inspect the real remaining state.
        tab.Session.Dispose();
        if (tab.Privacy == BrowserTabPrivacy.Private)
            await _privateProfiles.CleanupAsync(tab.Id, cancellationToken).ConfigureAwait(false);
        RememberClosedTab(tab, index, engineOverride);
        await SaveEnginePreferencesAsync(cancellationToken).ConfigureAwait(false);
        // The next tab may only be a deferred session record. Selecting its
        // presentation alone leaves the user looking at an empty app surface.
        if (wasSelected)
        {
            var next = _selectedTabId;
            foreach (var id in _paneTabIds.Count == 2 ? _paneTabIds.ToArray() : new[] { next })
                await EnsureRestoredTabInitializedAsync(RequireTab(id), cancellationToken).ConfigureAwait(false);
        }
        _status = "Tab closed.";
        await SaveTabsAsync(cancellationToken).ConfigureAwait(false);
        return Publish();
        }
        catch (Exception error) { preparationFailure = error; throw; }
        finally { await FinishContentAttemptAsync(preparation, preparationFailure).ConfigureAwait(false); }
    }

    public Task<BrowseChromeSnapshot> NavigateAsync(string value, CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept(); cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (AppContentAddress.IsReserved(value))
        {
            if (!AppContentAddress.TryParse(value, out var reserved) || reserved!.Namespace == AppContentNamespace.Cui ||
                reserved.Namespace == AppContentNamespace.Browse && !IsOwnedCanvas(reserved) && !BrowserNativePages.TryResolve(reserved.Value, out _))
            { _status = BrowseInternalNavigation.UnavailableMessage; return Task.FromResult(Publish()); }
            return OpenContentAsync(reserved, openInNewTab: false, cancellationToken: cancellationToken);
        }
        var web = BrowserSessionService.NormaliseAddress(value);
        var assessment = BrowserNativeRequestPolicy.AssessTopLevel(web);
        if (!assessment.IsAllowed) throw new InvalidOperationException(assessment.Reason);
        return OpenContentAsync(AppContentAddress.Parse(web.AbsoluteUri), openInNewTab: false, cancellationToken: cancellationToken);
    }

    public const string PreviewAppMessage = "Turn on Preview apps in Home → Apps to open this app.";

    /// <summary>Do not admit a typed, unbound native name to the transition
    /// ledger. Internal handoffs still have their own original admission.</summary>
    public bool RecognizesTypedLocation(AppContentAddress address) => RecognizesTypedLocation(address, out _);

    public bool RecognizesTypedLocation(AppContentAddress address, out bool needsPreview)
    {
        needsPreview = false;
        var target = AppContentRouteMigration.Canonicalize(address);
        if (target.Namespace == AppContentNamespace.NativeApp)
        {
            if (_appContentFactory?.HasNativeBinding(target.Authority) == true) return true;
            needsPreview = RequiresPreview(target) && RequireTab(_selectedTabId).Privacy == BrowserTabPrivacy.Standard;
            return false;
        }
        if (target.Namespace == AppContentNamespace.Browse && IsOwnedCanvas(target) &&
            RequireTab(_selectedTabId).Privacy != BrowserTabPrivacy.Standard) return false;
        return RecognizesLocation(target);
    }

    /// <summary>Pure destination check, before creating a navigation or any
    /// app owner. Native app factories still perform their own admission.</summary>
    public bool RecognizesLocation(AppContentAddress address)
    {
        var target = AppContentRouteMigration.Canonicalize(address);
        return target.Namespace != AppContentNamespace.Cui &&
            (target.Namespace != AppContentNamespace.Browse || IsOwnedCanvas(target) ||
             BrowserNativePages.TryResolve(target.Value, out _));
    }

    /// <summary>Opens an exact typed route in a canonical tab. Queued app actions
    /// supply their original source identity so a later selection cannot redirect them.</summary>
    public Task<BrowseChromeSnapshot> OpenContentAsync(AppContentAddress address, bool openInNewTab = true,
        Guid? sourceTabId = null, CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept(); cancellationToken.ThrowIfCancellationRequested(); ArgumentNullException.ThrowIfNull(address);
        address = AppContentRouteMigration.Canonicalize(address);
        if (!RecognizesLocation(address))
            throw new NotSupportedException("The content route is not registered in this host.");
        return RetainContentTransition(() => OpenContentCoreAsync(address, openInNewTab, sourceTabId, cancellationToken), cancellationToken, !address.IsWeb);
    }
    public Task<BrowseChromeSnapshot> OpenOriginalContentAsync(BrowseNavigationIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (intent.HasPendingOriginalStacksRead is null)
            return OpenContentAsync(intent.Address, intent.OpenInNewTab, intent.SourceTabId);
        ThrowIfCannotAccept();
        return RetainContentTransition(() => OpenContentCoreAsync(intent.Address, intent.OpenInNewTab, intent.SourceTabId,
            CancellationToken.None, intent.HasPendingOriginalStacksRead), CancellationToken.None, blocksRetirement: true);
    }

    private async Task<BrowseChromeSnapshot> OpenContentCoreAsync(AppContentAddress address, bool openInNewTab,
        Guid? sourceTabId, CancellationToken cancellationToken, Func<bool>? hasPendingOriginalStacksRead = null,
        SavedLocationOpening? savedLocation = null)
    {
        ThrowIfCannotAccept(); cancellationToken.ThrowIfCancellationRequested(); ArgumentNullException.ThrowIfNull(address);
        address = AppContentRouteMigration.Canonicalize(address);
        if (!RecognizesLocation(address))
            throw new NotSupportedException("The content route is not registered in this host.");
        // A disabled preview cannot replace an open document, even from
        // a saved link or a shortcut created while previews were enabled.
        if (RequiresPreview(address))
        {
            _status = PreviewAppMessage;
            return Publish();
        }
        if (savedLocation is not null && (!openInNewTab || !IsSavedLocationCurrent(savedLocation)))
            return SavedLocationChanged();
        var source = savedLocation is null ? RequireTab(sourceTabId ?? _selectedTabId) : (TabRuntime)savedLocation.Source.Runtime;
        await EnsureRestoredTabInitializedAsync(source, cancellationToken).ConfigureAwait(false);
        if (savedLocation is not null && !IsSavedLocationCurrent(savedLocation)) return SavedLocationChanged();
        var activate = source.Id == _selectedTabId;
        if (IsHomeAddress(address) && _tabs.FirstOrDefault(tab => tab.IsHome) is { } home)
        {
            if (activate) SelectTabPresentation(home.Id);
            if (_tabSessionPersistence is not null) await SaveTabsAsync(cancellationToken).ConfigureAwait(false);
            return Publish();
        }
        // Opening the same project-bound document again focuses its existing tab
        // instead of creating a duplicate with separate unsaved state. Web pages
        // may still open in several tabs, as a browser ordinarily allows.
        TabRuntime? same;
        if (savedLocation is not null)
        {
            if (!TryFindExistingSavedLocation(savedLocation, out same)) return SavedLocationChanged();
        }
        else same = openInNewTab && !address.IsWeb
            ? _tabs.FirstOrDefault(tab => tab.Id != source.Id && tab.Address.Equals(address)
                && tab.Privacy == source.Privacy && tab.ProfileId == source.ProfileId) : null;
        if (same is not null)
        {
            if (savedLocation is not null)
            {
                if (!TrySelectSavedLocationDestination(savedLocation, same, existing: true, out var needsManualSelection))
                    return needsManualSelection ? SavedLocationNeedsManualSelection() : SavedLocationChanged();
            }
            else
            {
                // A saved tab may still be deferred until selected. Focusing the same
                // project-bound document must open it; merely selecting its presentation
                // would leave the saved-tab placeholder showing as though it were open.
                await EnsureRestoredTabInitializedAsync(same, cancellationToken).ConfigureAwait(false);
                if (hasPendingOriginalStacksRead is not null && address.Authority == "dev" &&
                    address.ResourceSegments is ["stacks-source", ..] && source.Address.Authority == "dev" &&
                    source.Address.ResourceSegments is ["stacks", ..] && source.AppOwner is { Published: true } origin &&
                    origin.Session.IsPublicationCurrent && same.EngineState == BrowseEngineState.Unsupported &&
                    (same.ExpiredRestoredStacksFile && same.AppOwner is null && same.AppOwners.Count == 0 ||
                        same.AppOwner?.Session is IBrowseOriginalStacksFilePublication { IsOriginalStacksReadRevoked: true }) &&
                    hasPendingOriginalStacksRead())
                    await ReplaceAppContentAsync(same, address, cancellationToken).ConfigureAwait(false);
                if (activate) SelectTabPresentation(same.Id);
            }
            if (_tabSessionPersistence is not null) await SaveTabsAsync(cancellationToken).ConfigureAwait(false);
            _status = same.Status;
            return Publish();
        }
        if (openInNewTab || source.IsHome)
        {
            var created = await AddRuntimeAsync(Guid.NewGuid(), FormatAuthorityTitle(address.Authority), address, source.Privacy,
                source.Group, cancellationToken, source.ProfileId, savedLocation: savedLocation).ConfigureAwait(false);
            var selectedRecovery = savedLocation is null || TrySelectSavedLocationDestination(savedLocation, created, existing: false, out _);
            if (savedLocation is null && activate) SelectTabPresentation(created.Id);
            await SaveTabsAsync(cancellationToken).ConfigureAwait(false);
            // If the originating card changed after valid insertion, keep the
            // genuinely admitted tab, but never displace the later selection.
            _status = selectedRecovery ? created.Status :
                "The original saved Board changed before the Files location could be selected.";
            return Publish();
        }
        return await RunNavigationAsync(source, async (tab, token) =>
        {
            if (!tab.Address.IsWeb || !address.IsWeb)
            {
                await ReplaceAppContentAsync(tab, address, token).ConfigureAwait(false);
                return;
            }
            var web = address.WebUri!;
            var assessment = BrowserNativeRequestPolicy.AssessTopLevel(web);
            if (!assessment.IsAllowed) throw new InvalidOperationException(assessment.Reason);
            var engine = _enginePolicy.Resolve(web, tab.Id);
            if (NeedsEngineChoice(web, tab.Id))
            {
                if (tab.Host is not null) await ReleaseHostAsync(tab).ConfigureAwait(false);
                tab.Address = address;
                tab.Title = FormatAuthorityTitle(address.Authority);
                AwaitEngineChoice(tab);
                await SaveTabsAsync(token).ConfigureAwait(false);
                return;
            }
            if (tab.EngineState == BrowseEngineState.AwaitingChoice)
            {
                tab.Address = address;
                tab.Title = FormatAuthorityTitle(address.Authority);
                tab.Engine = engine;
                await InitializeRuntimeContentAsync(tab, false, token).ConfigureAwait(false);
                await SaveTabsAsync(token).ConfigureAwait(false);
                return;
            }
            if (engine != tab.Engine)
            {
                await SetTabEngineAsync(tab, engine, token, persistTabOverride: false, initialAddress: web).ConfigureAwait(false);
                await SaveTabsAsync(token).ConfigureAwait(false); return;
            }
            if (tab.Host is null)
            {
                tab.Address = address; tab.Title = FormatAuthorityTitle(address.Authority);
                if (tab.EngineState == BrowseEngineState.Unsupported && IsEngineAvailable(engine))
                {
                    // V8 s3.B.a.iii.8 retry route: resubmitting the retained
                    // address re-attempts the selected engine instead of
                    // repeating the unavailable status forever.
                    var startup = new EngineStartupAttempt();
                    try { await AttachHostAsync(tab, token, startup).ConfigureAwait(false); }
                    catch (Exception failure) when (failure is not OutOfMemoryException)
                    {
                        if (failure is IEnginePreHandshakeUnavailable drained)
                        {
                            if (!TrySettleDrainedEngineStartup(startup, failure)) throw;
                            tab.EngineState = BrowseEngineState.Unsupported;
                            tab.Status = drained.Guidance;
                        }
                        else
                        {
                            throw;
                        }
                    }
                }
                else tab.Status = EngineUnavailableReason(engine);
                await SaveTabsAsync(token).ConfigureAwait(false); return;
            }
            tab.Status = await tab.Session.NavigateAsync(address.Value, token).ConfigureAwait(false);
            ApplyHostState(tab, tab.Session.State);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<BrowseChromeSnapshot> BackAsync(CancellationToken cancellationToken = default) =>
        RunWebNavigationAsync(async (tab, token) =>
        {
            tab.Status = await tab.Session.BackAsync(token).ConfigureAwait(false);
            ApplyHostState(tab, tab.Session.State);
        }, cancellationToken);

    public Task<BrowseChromeSnapshot> ForwardAsync(CancellationToken cancellationToken = default) =>
        RunWebNavigationAsync(async (tab, token) =>
        {
            tab.Status = await tab.Session.ForwardAsync(token).ConfigureAwait(false);
            ApplyHostState(tab, tab.Session.State);
        }, cancellationToken);

    public Task<BrowseChromeSnapshot> ReloadAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept(); cancellationToken.ThrowIfCancellationRequested();
        return RunWebNavigationAsync(async (tab, token) =>
        {
            if (!EngineAvailable || tab.Host is null)
                throw new PlatformNotSupportedException(EngineUnsupportedReason);
            await tab.Session.ReloadAsync(token).ConfigureAwait(false);
            ApplyHostState(tab, tab.Session.State);
            tab.Status = "Page reloaded.";
        }, cancellationToken);
    }

    public async Task<BrowseChromeSnapshot> StopAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        var tab = SelectedRuntime();
        EnsureWebAddress(tab.Address);
        if (tab.Host is null) throw new PlatformNotSupportedException(EngineUnsupportedReason);
        await tab.Session.StopAsync(cancellationToken).ConfigureAwait(false);
        ApplyHostState(tab, tab.Session.State);
        _status = tab.Status = "Loading stopped.";
        return Publish();
    }

    private IReadOnlyList<BrowserBookmark> BookmarksFor(TabRuntime tab) =>
        _data.BookmarksForProfile(tab.Privacy == BrowserTabPrivacy.Standard && tab.ProfileId == _homeProfileId
            ? tab.ProfileId : null);

    private bool CanBookmarkApp(TabRuntime tab) =>
        tab.Privacy == BrowserTabPrivacy.Standard && !string.IsNullOrWhiteSpace(tab.ProfileId) &&
        tab.ProfileId == _homeProfileId && tab.Address.Namespace is AppContentNamespace.NativeApp or AppContentNamespace.Browse &&
        tab.Address.Authority != "newtab" &&
        (tab.NativePage != BrowserNativePage.None ||
         tab.AppOwner is { Published: true, Session: { IsPublicationCurrent: true, CanSaveLocation: true } session } &&
         session.Address == tab.Address);

    public async Task<BrowseChromeSnapshot> ToggleBookmarkAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        var tab = SelectedRuntime();
        bool added;
        if (tab.Address.IsWeb)
            added = await _data.ToggleBookmarkAsync(tab.Title, tab.Address.Value, "Bookmarks", cancellationToken).ConfigureAwait(false);
        else
        {
            if (!CanBookmarkApp(tab)) throw new InvalidOperationException("Wait for the app to finish opening before saving this location.");
            added = await _data.ToggleAppBookmarkAsync(tab.Title, tab.Address, tab.ProfileId, cancellationToken).ConfigureAwait(false);
        }
        _status = added ? "Added to favourites." : "Removed from favourites.";
        return Publish();
    }

    public async Task<BrowseChromeSnapshot> ClearHistoryAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        await _data.ClearHistoryAsync(cancellationToken).ConfigureAwait(false);
        _status = "Browser history cleared.";
        return Publish();
    }

    public async Task<BrowseChromeSnapshot> SetPermissionAsync(
        BrowserSitePermissionKind kind,
        BrowserSitePermissionDecision decision,
        CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (!Enum.IsDefined(decision)) throw new ArgumentOutOfRangeException(nameof(decision));
        var tab = SelectedRuntime();
        EnsureWebAddress(tab.Address);
        if (tab.Privacy == BrowserTabPrivacy.Private)
        {
            var key = PrivatePermissionKey(tab.Address.WebUri!, kind);
            lock (tab.PrivatePermissions)
            {
                if (decision == BrowserSitePermissionDecision.Ask) tab.PrivatePermissions.Remove(key);
                else tab.PrivatePermissions[key] = decision;
            }
            _status = $"Private {kind} permission set to {decision} for {tab.Address.Authority} in this tab only.";
        }
        else
        {
            await PermissionStoreFor(tab.ProfileId).SetDecisionAsync(tab.Address.WebUri!, kind, decision, cancellationToken).ConfigureAwait(false);
            _status = $"{kind} permission set to {decision} for {tab.Address.Authority}.";
        }
        return Publish();
    }

    public Task<BrowserPopupAssessment> HandlePopupAsync(Uri requestedAddress, CancellationToken cancellationToken = default) =>
        RetainContentTransition(() => HandlePopupCoreAsync(requestedAddress, cancellationToken), cancellationToken);

    private async Task<BrowserPopupAssessment> HandlePopupCoreAsync(Uri requestedAddress, CancellationToken cancellationToken = default,
        OriginalPopupAdmission? original = null)
    {
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(requestedAddress);
        // Preserve the direct compatibility entry point. A native callback must
        // never select its opener and then query whichever tab happens to be
        // selected when the asynchronous admission resumes.
        var opener = original?.Opener ?? SelectedRuntime();
        var assessment = original is not null ? AssessOriginalPopup(original) :
            BrowserNativeRequestPolicy.AssessPopup(opener.Address.WebUri, requestedAddress,
                GetPermission(opener, BrowserSitePermissionKind.WindowManagement));
        // Keep the direct compatibility method's original publication behavior;
        // a native notice is not yet a successful managed adoption receipt.
        if (original is null)
        {
            _popupStatus = assessment.Reason;
            _status = assessment.Reason;
        }
        if (assessment.IsAllowed)
        {
            try
            {
                var tab = await AddRuntimeAsync(Guid.NewGuid(), requestedAddress.Host, AppContentAddress.Parse(requestedAddress.AbsoluteUri),
                    original?.Privacy ?? opener.Privacy, original?.Group ?? opener.Group, cancellationToken,
                    original?.ProfileId ?? opener.ProfileId, originalPopup: original).ConfigureAwait(false);
                SelectTabPresentation(tab.Id);
                await SaveTabsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OriginalPopupAdoptionRefused refusal) when (ReferenceEquals(refusal.Admission, original))
            {
                // The exact managed-add boundary declined before any tab/renderer
                // was acquired. Expected refusal is not a retained close fault.
                assessment = refusal.Assessment;
            }
        }
        if (original is not null)
        {
            _popupStatus = assessment.Reason;
            _status = assessment.Reason;
        }
        Publish();
        return assessment;
    }

    public async Task<BrowseChromeSnapshot> FindAsync(string query, bool backwards, CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        var tab = RequireInteractiveTab();
        var findQuery = query?.Trim() ?? string.Empty;
        var script = string.IsNullOrEmpty(findQuery)
            ? "getSelection()?.removeAllRanges(); 'find-cleared'"
            : $"window.find({JsonSerializer.Serialize(findQuery)}, false, {(backwards ? "true" : "false")}, true, false, false, false) ? 'found' : 'not-found'";
        var result = await tab.Session.ExecuteUiScriptAsync(script, cancellationToken).ConfigureAwait(false);
        tab.FindQuery = findQuery;
        _status = string.IsNullOrEmpty(findQuery) ? "Find cleared." : result == "found" ? $"Found “{findQuery}”." : $"No match for “{findQuery}”.";
        return Publish();
    }

    public async Task<BrowseChromeSnapshot> SetZoomAsync(int percent, CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        var tab = RequireInteractiveTab();
        var zoomPercent = Math.Clamp(percent, 50, 200);
        var result = await tab.Session.ExecuteUiScriptAsync(
            $"document.documentElement.style.zoom={JsonSerializer.Serialize(zoomPercent + "%")}; 'zoomed'",
            cancellationToken).ConfigureAwait(false);
        if (result != "zoomed") throw new InvalidOperationException("The page did not confirm the requested zoom.");
        tab.ZoomPercent = zoomPercent;
        _status = $"Page content zoom: {zoomPercent}%. This DOM zoom resets on navigation.";
        return Publish();
    }

    public Task<BrowseChromeSnapshot> RefreshDownloadsAsync(CancellationToken cancellationToken = default) =>
        RetainContentTransition(() => RefreshDownloadsCoreAsync(cancellationToken), cancellationToken);

    public Task<BrowseChromeSnapshot> ReportCrashAsync(Guid tabId, string reason) =>
        RetainContentTransition(() => ReportCrashCoreAsync(tabId, reason), default);

    private async Task<BrowseChromeSnapshot> ReportCrashCoreAsync(Guid tabId, string reason)
    {
        ThrowIfCannotAccept();
        var tab = RequireTab(tabId);
        await ReleaseHostAsync(tab).ConfigureAwait(false);
        tab.EngineState = BrowseEngineState.Crashed;
        tab.Status = string.IsNullOrWhiteSpace(reason) ? "The native web renderer crashed." : reason.Trim();
        _status = tab.Status + " Recovery is available.";
        return Publish();
    }

    public Task<BrowseChromeSnapshot> RecoverSelectedTabAsync(CancellationToken cancellationToken = default) =>
        RetainContentTransition(() => RecoverSelectedTabCoreAsync(cancellationToken), cancellationToken);

    private async Task<BrowseChromeSnapshot> RecoverSelectedTabCoreAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfCannotAccept();
        var tab = SelectedRuntime();
        if (tab.EngineState != BrowseEngineState.Crashed)
        {
            _status = "The selected tab does not need recovery.";
            return Publish();
        }
        if (!IsEngineAvailable(tab.Engine) || _engineFactory is null)
            throw new PlatformNotSupportedException(EngineUnavailableReason(tab.Engine));
        if (!_recovery.TryAcquire(DateTimeOffset.UtcNow))
        {
            _status = "Automatic recovery paused after three crashes in one minute.";
            return Publish();
        }

        var startup = new EngineStartupAttempt();
        try { await AttachHostAsync(tab, cancellationToken, startup).ConfigureAwait(false); }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            if (failure is IEnginePreHandshakeUnavailable drained)
            {
                if (!TrySettleDrainedEngineStartup(startup, failure)) throw;
                tab.EngineState = BrowseEngineState.Unsupported;
                tab.Status = drained.Guidance;
                _status = tab.Status;
                return Publish();
            }
            throw;
        }
        tab.EngineState = BrowseEngineState.Ready;
        tab.Status = "Web renderer recovered. The current address is ready to reload.";
        _status = tab.Status;
        return Publish();
    }

    private async Task<BrowseChromeSnapshot> RunWebNavigationAsync(
        Func<TabRuntime, CancellationToken, Task> operation,
        CancellationToken cancellationToken)
    {
        ThrowIfCannotAccept(); cancellationToken.ThrowIfCancellationRequested();
        var tab = SelectedRuntime();
        // Refuse before retaining a navigation source or cancelling any original
        // app work. A web-only command must not poison native owner retirement.
        EnsureWebAddress(tab.Address);
        return await RunNavigationAsync(tab, operation, cancellationToken).ConfigureAwait(false);
    }

    private Task<BrowseChromeSnapshot> RunNavigationAsync(TabRuntime tab,
        Func<TabRuntime, CancellationToken, Task> operation, CancellationToken cancellationToken) =>
        RetainContentTransition(() => RunNavigationCoreAsync(Task.CompletedTask, tab, operation, cancellationToken), cancellationToken, blocksRetirement: true);

    private async Task<BrowseChromeSnapshot> RunNavigationCoreAsync(Task start, TabRuntime tab,
        Func<TabRuntime, CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        await start.ConfigureAwait(false);
        ThrowIfCannotAccept();
        cancellationToken.ThrowIfCancellationRequested();
        if (tab.EngineState == BrowseEngineState.Crashed)
            throw new InvalidOperationException("Recover the crashed tab before navigating.");
        tab.NavigationCancellation?.Cancel();
        tab.NavigationCancellation?.Dispose();
        tab.NavigationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var generation = ++tab.NavigationGeneration;
        var navigationToken = tab.NavigationCancellation.Token;
        try
        {
            await operation(tab, navigationToken).ConfigureAwait(false);
            if (generation != tab.NavigationGeneration) return State;
            await ObserveCompletedNavigationAsync(tab, cancellationToken).ConfigureAwait(false);
            _status = tab.Status;
            return Publish();
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested &&
            navigationToken.IsCancellationRequested && error.CancellationToken == navigationToken &&
            (generation != tab.NavigationGeneration || _nativeRetiring))
        {
            return State;
        }
    }

    private async Task ObserveCompletedNavigationAsync(TabRuntime tab, CancellationToken cancellationToken)
    {
        if (tab.Host is null) return;
        var state = tab.Session.State;
        ApplyHostState(tab, state);
        if (tab.Host is IBrowseOriginalPageCommitSource) return;
        if (state.Address is null || state.IsLoading || state.Address.Scheme is not ("http" or "https")) return;
        tab.ZoomPercent = 100;
        await _data.RecordVisitAsync(tab.Title, tab.Address.ToString(), tab.Privacy == BrowserTabPrivacy.Private, cancellationToken).ConfigureAwait(false);
        await SaveTabsAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<TabRuntime> AddRuntimeAsync(
        Guid id,
        string title,
        AppContentAddress address,
        BrowserTabPrivacy privacy,
        string group,
        CancellationToken cancellationToken,
        string? profileId = null,
        bool restoring = false,
        bool isPinned = false,
        string? titleOverride = null,
        bool deferInitialization = false,
        OriginalPopupAdmission? originalPopup = null,
        BoardPageRestoreHint? boardPageRestoreHint = null,
        SavedLocationOpening? savedLocation = null)
    {
        using var transition = AdmitContentTransition();
        address = AppContentRouteMigration.Canonicalize(address);
        var popupHostState = originalPopup is null ? null : ObserveOriginalPopupHostState(originalPopup);
        var savedLocationResolved = savedLocation is null || ResolvesOriginalFolder(savedLocation);
        var session = new BrowserSessionService(new TabPaths(StandardProfileDirectory));
        var tab = new TabRuntime(id, title, address, privacy, group, session,
            address.WebUri is { } web ? _enginePolicy.Resolve(web, id) : _enginePolicy.DefaultEngine, profileId ?? _homeProfileId)
            { IsPinned = isPinned, TitleOverride = NormalizeTabTitleOverride(titleOverride) };
        if (_tabSessionPersistence is not null && privacy == BrowserTabPrivacy.Standard &&
            boardPageRestoreHint is { } hint && hint.Matches(tab.Id, tab.ProfileId, address))
            tab.BoardPageRestoreHint = hint;
        lock (_nativeSourceGate)
        {
            if (savedLocation is not null)
            {
                try
                {
                    if (!savedLocationResolved || !address.Equals(savedLocation.Destination) ||
                        privacy != savedLocation.Source.Request.Privacy ||
                        tab.ProfileId != savedLocation.Source.Request.ProfileId || group != savedLocation.Source.Group ||
                        !IsSavedLocationCurrentLocked(savedLocation) ||
                        _tabs.Any(existing => IsExactSavedLocationDestination(savedLocation, existing)))
                        throw new SavedLocationRefused(savedLocation);
                }
                catch { session.Dispose(); throw; }
            }
            if (originalPopup is not null)
            {
                // The canonical tab insertion is the exact managed adoption
                // boundary, before engine initialization/navigation or any tab
                // publication. No selected-tab or target-origin substitution.
                try
                {
                    var reviewed = address.WebUri?.AbsoluteUri != originalPopup.RequestedAddress.AbsoluteUri ||
                        tab.ProfileId != originalPopup.ProfileId || tab.Privacy != originalPopup.Privacy || tab.Group != originalPopup.Group
                        ? RefuseStaleOriginalPopup() : AssessOriginalPopupLocked(originalPopup, popupHostState);
                    if (!reviewed.IsAllowed) throw new OriginalPopupAdoptionRefused(originalPopup, reviewed);
                }
                catch
                {
                    // Only the never-attached speculative in-memory session exists.
                    // Preserve every unexpected exception as an actual fault.
                    session.Dispose();
                    throw;
                }
            }
            _tabs.Add(tab);
            if (!_tabs.Any(item => item.Id == _selectedTabId)) _selectedTabId = tab.Id;
        }
        try
        {
            if (deferInitialization && !tab.IsHome && !BrowserNativePages.TryResolve(address.Value, out _))
            {
                tab.IsDeferredRestore = true;
                tab.EngineState = BrowseEngineState.Unsupported;
                tab.Status = "This saved tab opens when selected.";
            }
            else await InitializeRuntimeContentAsync(tab, restoring, cancellationToken).ConfigureAwait(false);
            return tab;
        }
        catch (Exception failure)
        {
            // A refused factory has produced no renderer to retire. Remove the
            // speculative tab while retaining any actually acquired host on failure.
            if (tab.Host is null && tab.AppOwners.Count == 0) { lock (_nativeSourceGate) _tabs.Remove(tab); session.Dispose(); }
            else
            {
                tab.EngineState = tab.Address.IsWeb ? BrowseEngineState.Crashed : BrowseEngineState.Unsupported;
                tab.Status = tab.Address.IsWeb ? "The web page couldn’t start." : DescribeAppFailure(failure);
                if (!tab.Address.IsWeb)
                    tab.RestoreGuidance = "Try reopening this app from Apps. Details are available in Browser tools under Diagnostics.";
            }
            throw;
        }
    }

    private async Task InitializeRuntimeContentAsync(TabRuntime tab, bool restoring, CancellationToken cancellationToken)
    {
        var address = tab.Address;
        if (BrowserNativePages.TryResolve(address.Value, out var nativePage))
            ApplyNativePage(tab, nativePage);
        else if (!address.IsWeb)
        {
            try { await AttachAppContentAsync(tab, address, cancellationToken).ConfigureAwait(false); }
            catch (Exception failure) when (restoring && !cancellationToken.IsCancellationRequested)
            {
                // A saved route remains recoverable, but a completed failed start is
                // not a reason to keep an empty tab's resources alive. Release only
                // through the actual owner; any cleanup failure stays retained.
                tab.EngineState = BrowseEngineState.Unsupported;
                tab.ExpiredRestoredStacksFile = failure is BrowseStacksRouteReopenRequired { IsSourceFile: true }
                    && address.Authority == "dev" && address.ResourceSegments is ["stacks-source", ..];
                tab.Status = failure switch
                {
                    BrowseStacksRouteReopenRequired { IsSourceFile: true }
                        when address.Authority == "dev" && address.ResourceSegments is ["stacks-source", ..] =>
                        "Reopen this file from Stacks.",
                    BrowseStacksRouteReopenRequired { IsSourceFile: false }
                        when address.Authority == "dev" && address.ResourceSegments is ["stacks", ..] =>
                        "Reopen this Stacks project from Files.",
                    _ => BuildRestoreFailureStatus(failure)
                };
                // Keep the actual fault for Diagnostics and the close ledger. Do
                // not expose parser messages, file paths or provider errors here.
                tab.RestoreGuidance = failure switch
                {
                    BrowseStacksRouteReopenRequired { IsSourceFile: true } when address.Authority == "dev" => "Reopen this file from Stacks.",
                    BrowseStacksRouteReopenRequired when address.Authority == "dev" => "Reopen this Stacks project from Files.",
                    UnauthorizedAccessException => "Access is no longer available. Check your profile and reopen the app from Apps.",
                    FileNotFoundException => "The saved item couldn’t be found. Check its location in Files.",
                    _ => "The saved location is still here. Try reopening it from Apps. You can find details in Browser tools under Diagnostics."
                };
                var drained = false;
                try
                {
                    await ReleaseContentAsync(tab, preservePendingHosts: true).ConfigureAwait(false);
                    drained = true;
                }
                catch (Exception cleanup)
                {
                    tab.Status = AppendCleanupFailure(tab.Status, failure, cleanup);
                }
                if (drained && failure is BrowseSavedBoardLinkUnavailable unavailable)
                    ApplyVerifiedSavedBoardLinkGuidance(tab, address, unavailable);
                RetainAppSource(SaveTabsAsync(CancellationToken.None));
            }
        }
        else
        {
            tab.Engine = _enginePolicy.Resolve(address.WebUri!, tab.Id);
            if (NeedsEngineChoice(address.WebUri!, tab.Id))
            {
                AwaitEngineChoice(tab);
                return;
            }
            if (!IsEngineAvailable(tab.Engine))
            {
                tab.EngineState = BrowseEngineState.Unsupported;
                tab.Status = EngineUnavailableReason(tab.Engine);
                return;
            }
            var startup = new EngineStartupAttempt();
            try { await AttachHostAsync(tab, cancellationToken, startup).ConfigureAwait(false); }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                if (failure is IEnginePreHandshakeUnavailable drained)
                {
                    if (!TrySettleDrainedEngineStartup(startup, failure)) throw;
                    // V8 s3.B.a.iii.8: a drained start failure retains the tab's
                    // destination and identity as unavailable (retry by resubmission)
                    // instead of removing the speculative tab and losing the address.
                    tab.EngineState = BrowseEngineState.Unsupported;
                    tab.Status = drained.Guidance;
                }
                else
                {
                    throw;
                }
            }
        }
    }

    // Plain guidance only after the original admitted source has actually drained.
    // Never publish resolved metadata or create an opening action from this failure.
    private void ApplyVerifiedSavedBoardLinkGuidance(TabRuntime tab, AppContentAddress address,
        BrowseSavedBoardLinkUnavailable unavailable)
    {
        var request = unavailable.Request;
        lock (_nativeSourceGate)
        {
            if (_disposed || _nativeRetiring || _windowPreparation is not null ||
                !_tabs.Contains(tab) || tab.NavigationGeneration != 0 || !tab.Address.Equals(address) ||
                !request.Address.Equals(address) || request.TabId != tab.Id || request.ProfileId != tab.ProfileId ||
                request.Privacy != BrowserTabPrivacy.Standard || tab.Privacy != BrowserTabPrivacy.Standard ||
                address.Namespace != AppContentNamespace.NativeApp || address.Authority != "boards" ||
                address.ResourceSegments is not (["files-open", ..] or ["files-edit", ..]) ||
                tab.EngineState != BrowseEngineState.Unsupported || tab.NativePage != BrowserNativePage.None ||
                tab.AppOwner is not null || tab.AppOwners.Count != 0 || tab.Host is not null || tab.PendingHosts.Count != 0)
                return;
            var record = _drainedStartupFailures.LastOrDefault(item => ReferenceEquals(item.Record.Request, request)).Record;
            if (record?.OriginalInitialization.Exception is not { } graph) return;
            var leaves = StartupFailureLeaves(graph);
            if (leaves.Count != 1 || !ReferenceEquals(leaves.Single(), unavailable)) return;

            tab.Status = "This saved Board link cannot be opened.";
            tab.RestoreGuidance = "This saved Board link cannot be opened. Find the Board in Home Library and choose it there.";
        }
    }

    private Task EnsureRestoredTabInitializedAsync(TabRuntime tab, CancellationToken token)
    {
        if (!tab.IsDeferredRestore) return Task.CompletedTask;
        lock (_nativeSourceGate)
        {
            if (tab.OriginalDeferredInitialization is { } existing) return existing;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Reserve the exact original task before a factory or initialization callback
            // can re-enter selection. Every caller joins this same retained initialization.
            var original = RetainContentTransition(async () =>
            {
                await start.Task.ConfigureAwait(false);
                // Record this specific attempted tab before entering the app.
                // If the process stops mid-restore, only this tab needs a retry.
                if (_tabSessionPersistence is not null && tab.Privacy == BrowserTabPrivacy.Standard && !tab.IsHome)
                {
                    tab.RestoreInProgress = true;
                    await SaveTabsAsync(token).ConfigureAwait(false);
                }
                await InitializeRuntimeContentAsync(tab, restoring: true, token).ConfigureAwait(false);
                tab.RestoreInProgress = false;
                tab.IsDeferredRestore = false;
                await SaveTabsAsync(token).ConfigureAwait(false);
                return Publish();
            }, token, blocksRetirement: true);
            tab.OriginalDeferredInitialization = original;
            start.SetResult();
            return original;
        }
    }

    private async Task AttachHostAsync(TabRuntime tab, CancellationToken cancellationToken, EngineStartupAttempt? startup = null)
    {
        using var transition = AdmitContentTransition();
        var host = await CreateEngineHostAsync(tab, tab.Address.WebUri ?? throw new InvalidOperationException("A web renderer requires a real web address."), tab.Engine, cancellationToken, startup).ConfigureAwait(false);
        AttachAcquiredHost(tab, host);
    }

    private async Task<IBrowseEngineTab> CreateEngineHostAsync(TabRuntime tab, Uri address, BrowseEngineKind engine, CancellationToken cancellationToken, EngineStartupAttempt? startup = null)
    {
        if (_engineFactory is null || !IsEngineAvailable(engine)) throw new PlatformNotSupportedException(EngineUnavailableReason(engine));
        var profileRoot = tab.Privacy == BrowserTabPrivacy.Private
            ? await _privateProfiles.CreateAsync(tab.Id, cancellationToken).ConfigureAwait(false)
            : StandardProfileDirectoryFor(tab.ProfileId);
        var profile = Path.Combine(profileRoot, "engines", engine.ToString().ToLowerInvariant());
        Directory.CreateDirectory(profile);
        Task<IBrowseEngineTab> actual;
        try
        {
            actual = _engineFactory.CreateAsync(
                new BrowseEngineTabRequest(tab.Id, tab.Privacy, profile, address, engine), cancellationToken);
        }
        catch (Exception syncFailure)
        {
            // A factory that throws synchronously must still produce the exact retained
            // source task, so startup settlement and retirement observe the same failure.
            actual = Task.FromException<IBrowseEngineTab>(syncFailure);
        }
        if (startup is not null) startup.Factory = actual;
        RetainContentSource(actual);
        return await actual.ConfigureAwait(false);
    }

    private void AttachAcquiredHost(TabRuntime tab, IBrowseEngineTab host)
    {
        lock (_nativeSourceGate)
        {
            tab.Host = host;
            tab.ZoomPercent = 100;
            tab.HasOriginalCommittedPage = false;
            tab.OriginalHostClose = null;
            InvalidateOriginalPopupDocumentLocked(tab);
        }
        tab.Session.Attach(host);
        host.PopupRequested += tab.PopupHandler = (_, request) => CaptureOriginalPopupCallback(tab, host, request.Address);
        host.Crashed += tab.CrashHandler = (_, crash) => CaptureOriginalNativeCallback(tab, host, async () => { await ReportCrashAsync(tab.Id, crash.Reason).ConfigureAwait(false); });
        host.StateChanged += tab.NativeStateHandler = (_, snapshot) => ObserveOriginalNativeState(tab, host, snapshot);
        if (host is IBrowseOriginalPageCommitSource committed)
            committed.PageCommitted += tab.NativeCommitHandler = (_, snapshot) => CaptureOriginalPageCommit(tab, host, snapshot);
        long beforeInitialState;
        lock (_nativeSourceGate) beforeInitialState = tab.OriginalPopupDocumentEpoch;
        var state = host.State;
        var finished = (host as IBrowseOriginalPageCommitSource)?.CompletedMainFrame;
        lock (_nativeSourceGate)
        {
            ApplyHostState(tab, state);
            tab.EngineState = BrowseEngineState.Ready;
            if (finished is { IsAbsoluteUri: true } && !tab.IsLoading &&
                finished.AbsoluteUri == tab.Address.WebUri?.AbsoluteUri)
            {
                tab.HasOriginalCommittedPage = true;
                // Some engines completed before event attachment. Mint the initial
                // commit receipt only from their actual CompletedMainFrame and if
                // no later observed document boundary superseded this capture.
                if (ReferenceEquals(tab.Host, host) && tab.OriginalHostClose is null &&
                    beforeInitialState == tab.OriginalPopupDocumentEpoch)
                    RecordOriginalPopupDocumentLocked(tab, finished);
            }
        }
    }

    private Task HandlePopupFromAsync(OriginalPopupAdmission original) =>
        RetainContentTransition(() => HandlePopupCoreAsync(original.RequestedAddress, original: original));

    private Task ReleaseHostAsync(TabRuntime tab)
    {
        lock (_nativeSourceGate)
        {
            if (tab.OriginalHostClose is not null) return tab.OriginalHostClose;
            if (tab.Host is not { } originalHost) return Task.CompletedTask;
            InvalidateOriginalPopupDocumentLocked(tab);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            tab.OriginalHostClose = ReleaseOriginalHostAsync(start.Task, tab, originalHost);
            _originalNativeSources.Add(tab.OriginalHostClose);
            start.SetResult(); return tab.OriginalHostClose;
        }
    }
    private async Task ReleaseOriginalHostAsync(Task start, TabRuntime tab, IBrowseEngineTab originalHost)
    {
        await start.ConfigureAwait(false);
        if (tab.PopupHandler is not null) originalHost.PopupRequested -= tab.PopupHandler;
        if (tab.CrashHandler is not null) originalHost.Crashed -= tab.CrashHandler;
        if (tab.NativeStateHandler is not null) originalHost.StateChanged -= tab.NativeStateHandler;
        if (originalHost is IBrowseOriginalPageCommitSource committed && tab.NativeCommitHandler is not null)
            committed.PageCommitted -= tab.NativeCommitHandler;
        tab.Session.Detach(originalHost);
        var originalClose = originalHost.DisposeAsync().AsTask();
        lock (_nativeSourceGate) _originalNativeSources.Add(originalClose);
        await originalClose.ConfigureAwait(false);
        if (!ReferenceEquals(tab.Host, originalHost)) throw new InvalidOperationException("The original tab renderer changed during retirement.");
        tab.Host = null;
    }

    private void ApplyHostState(TabRuntime tab, BrowserSnapshot state)
    {
        // Engine-private addresses (including about:blank) cannot reclassify the
        // canonical tab as a privileged native surface.
        if (state.Address is { Scheme: "http" or "https" } web && AppContentAddress.TryParse(web.AbsoluteUri, out var parsed)) tab.Address = parsed!;
        tab.Title = string.IsNullOrWhiteSpace(state.Title) ? tab.Address.Authority : state.Title.Trim();
        tab.CanGoBack = state.CanGoBack;
        tab.CanGoForward = state.CanGoForward;
        tab.IsLoading = state.IsLoading;
        tab.Status = state.Status;
    }

    private static (string Origin, BrowserSitePermissionKind Kind) PrivatePermissionKey(Uri address, BrowserSitePermissionKind kind) =>
        (BrowserSitePermissionStore.CanonicalOrigin(address).ToUpperInvariant(), kind);

    private static BrowserSitePermissionDecision ReadPrivatePermission(TabRuntime tab, Uri address, BrowserSitePermissionKind kind)
    {
        lock (tab.PrivatePermissions)
            return tab.PrivatePermissions.GetValueOrDefault(PrivatePermissionKey(address, kind), BrowserSitePermissionDecision.Ask);
    }

    private BrowserSitePermissionDecision GetPermission(TabRuntime tab, BrowserSitePermissionKind kind) =>
        !tab.Address.IsWeb ? BrowserSitePermissionDecision.Ask :
        tab.Privacy == BrowserTabPrivacy.Private
            ? ReadPrivatePermission(tab, tab.Address.WebUri!, kind)
            : PermissionStoreFor(tab.ProfileId).GetDecision(tab.Address.WebUri!, kind);

    private string PermissionProfileIdentity(string profileId) => profileId.Length == 0 ? _homeProfileId : profileId;

    private BrowserSitePermissionStore? AlreadyResolvedPermissionStore(string profileId)
    {
        lock (_permissionStoreGate) return _permissionStores.GetValueOrDefault(PermissionProfileIdentity(profileId));
    }

    private BrowserSitePermissionStore PermissionStoreFor(string profileId)
    {
        var identity = PermissionProfileIdentity(profileId);
        lock (_permissionStoreGate)
        {
            if (_permissionStores.TryGetValue(identity, out var existing)) return existing;
            var created = new BrowserSitePermissionStore(_profilePaths, identity, _homeProfileId);
            _permissionStores.Add(identity, created);
            return created;
        }
    }

    private BrowserTabState[] CaptureStandardTabs()
    {
        // The shared store sorts by UpdatedAt. One session snapshot must use
        // one timestamp so its stable order survives that sort and restoration.
        var capturedAt = DateTimeOffset.UtcNow;
        return _tabs.Where(tab => tab.Privacy == BrowserTabPrivacy.Standard)
            .Select(tab => new BrowserTabState(tab.Id, tab.IsHome ? "Explore" : tab.Title,
                tab.IsHome ? HomeAddress.Value : tab.Address.Value, tab.Privacy, tab.Group, capturedAt)
            {
                ProfileId = tab.ProfileId, IsPinned = tab.IsPinned, TitleOverride = tab.TitleOverride,
                BoardPageRestoreHint = _tabSessionPersistence is not null && tab.BoardPageRestoreHint is { } hint &&
                    hint.Matches(tab.Id, tab.ProfileId, tab.Address) ? hint : null,
                RestoreOnRequest = !tab.IsHome && (tab.RestoreInProgress ||
                    (!tab.IsDeferredRestore && tab.EngineState is BrowseEngineState.Crashed or BrowseEngineState.Unsupported))
            }).ToArray();
    }

    private async Task SaveTabsAsync(CancellationToken cancellationToken)
    {
        // An already accepted native commit must finish before a later tab edit
        // persists its current snapshot, otherwise that old commit can restore
        // a closed or replaced tab after the user action succeeds.
        if (_lastOriginalPageCommit is { } originalCommit) await originalCommit.ConfigureAwait(false);
        CaptureActiveSplitView();
        var tabs = CaptureStandardTabs();
        var openIds = tabs.Select(tab => tab.Id).ToHashSet();
        await SaveTabProjectionAsync(tabs, PersistedSelectedTabId(), CaptureClosedTabs(openIds), cancellationToken).ConfigureAwait(false);
    }
    private Guid? PersistedSelectedTabId() => _tabs.Any(tab => tab.Id == _selectedTabId && tab.Privacy == BrowserTabPrivacy.Standard)
        ? _selectedTabId : null;
    private Task SaveTabProjectionAsync(IReadOnlyList<BrowserTabState> tabs, Guid? selectedTabId,
        IReadOnlyList<BrowseClosedTabProjection> closedTabs, CancellationToken token)
    {
        var original = _tabSessionPersistence is null
            ? _data.SaveSessionTabsAsync(tabs, closedTabs.Select(item =>
                new BrowserClosedTabState(item.Tab, item.Index, item.EngineOverride?.ToString())), token)
            : _tabSessionPersistence.SaveAsync(new BrowseTabSessionProjection(tabs, selectedTabId)
                { ClosedTabs = closedTabs, PaneTabIds = Array.AsReadOnly(_paneTabIds.ToArray()),
                    SplitOrientation = _splitOrientation, PrimaryPaneRatio = _primaryPaneRatio,
                    Groups = Array.AsReadOnly(CaptureTabGroups().ToArray()),
                    SplitViews = CaptureSplitViews() }, token);
        if (original is null) throw new InvalidOperationException("The workspace owner supplied no original session save task.");
        RetainAppSource(original); return original;
    }

    /// <summary>Captures a point-in-time snapshot without throwing when the chrome is retiring,
    /// disposed, or temporarily between tab replacement steps.</summary>
    public bool TryCaptureState(out BrowseChromeSnapshot? snapshot)
    {
        TabRuntime[] currentTabs;
        Guid selectedId;
        lock (_nativeSourceGate)
        {
            if (_disposed || _nativeRetiring || _tabs.Count == 0)
            {
                snapshot = null;
                return false;
            }
            currentTabs = _tabs.ToArray();
            selectedId = _selectedTabId;
        }
        var selected = currentTabs.FirstOrDefault(tab => tab.Id == selectedId);
        if (selected is null)
        {
            snapshot = null;
            return false;
        }
        snapshot = CaptureStateCore(currentTabs, selected);
        return true;
    }

    private BrowseChromeSnapshot CaptureState()
    {
        TabRuntime[] currentTabs;
        Guid selectedId;
        lock (_nativeSourceGate)
        {
            ThrowIfDisposed();
            currentTabs = _tabs.ToArray();
            selectedId = _selectedTabId;
        }
        var selected = currentTabs.FirstOrDefault(tab => tab.Id == selectedId)
            ?? throw new ArgumentException("The browser tab does not exist.", nameof(selectedId));
        return CaptureStateCore(currentTabs, selected);
    }

    private BrowseChromeSnapshot CaptureStateCore(TabRuntime[] currentTabs, TabRuntime selected)
    {
        var tabs = currentTabs.Select(tab => new BrowseTabSnapshot(
            tab.Id, tab.Title, tab.Address, tab.Privacy, tab.EngineState,
            tab.CanGoBack, tab.CanGoForward, tab.IsLoading, tab.Status)
            { Engine = tab.Engine, NativePage = tab.NativePage, ProfileId = tab.ProfileId, IconKey = tab.IconKey,
                TabEnginePreference = _enginePolicy.ExplicitTabEngine(tab.Id),
                SiteEnginePreference = tab.Privacy == BrowserTabPrivacy.Standard
                    ? _enginePolicy.ExplicitSiteEngine(tab.Address.WebUri) : null,
                RestoreGuidance = tab.EngineState == BrowseEngineState.Unsupported && !tab.Address.IsWeb ? tab.RestoreGuidance : null,
                IsPausedPreview = tab.EngineState == BrowseEngineState.Unsupported && tab.PausedPreview == tab.Address,
                NeedsPreviewOptIn = RequiresPreview(tab.Address),
                IsHome = tab.IsHome, CanSaveLocation = tab.Address.IsWeb || CanBookmarkApp(tab), IsPinned = tab.IsPinned, IsCloseable = !tab.IsHome,
                GroupId = TryGetGroupId(tab.Group, out var groupId) ? groupId : null,
                GroupName = GroupFor(tab.Group)?.Name ?? string.Empty,
                IsGroupCollapsed = GroupFor(tab.Group)?.IsCollapsed ?? false }).ToArray();
        var security = SecurityFor(selected);
        return new BrowseChromeSnapshot(
            tabs,
            selected.Id,
            BookmarksFor(selected),
            _data.History,
            PermissionStoreFor(selected.ProfileId).Permissions,
            new BrowseDownloadSnapshot(
                _automation is not null,
                _automation is null ? "No approved download ledger is registered." : "Only completed, policy-approved downloads are listed.",
                _downloads)
            {
                Pending = ObserveCurrentPendingDownloads(),
                ReviewStatus = CurrentDownloadReviewStatus()
            },
            security,
            selected.FindQuery,
            selected.ZoomPercent,
            _popupStatus,
            _status)
        {
            PaneTabIds = Array.AsReadOnly(_paneTabIds.ToArray()),
            SplitOrientation = _splitOrientation,
            PrimaryPaneRatio = _primaryPaneRatio,
            Groups = Array.AsReadOnly(CaptureTabGroups().ToArray()),
            PausedTabs = CapturePausedTabs(selected),
            SplitViews = CaptureSplitViews(), ActiveSplitViewId = _activeSplitViewId
        };
    }

    private static BrowseSecuritySnapshot SecurityFor(TabRuntime tab) =>
        !tab.Address.IsWeb
        ? new(BrowseTransportSecurity.NoPage, tab.Address.Namespace == AppContentNamespace.NativeApp ? "Native 9to1 app" : "Native Browse page",
            "This native surface uses its owning app's permissions. It is not a web origin and grants no authority to a referring site.")
        : tab.EngineState != BrowseEngineState.Ready || tab.Host is null ||
        (tab.Host is IBrowseOriginalPageCommitSource && (!tab.HasOriginalCommittedPage || tab.IsLoading))
        ? new(BrowseTransportSecurity.NoPage, "No committed web page", "Transport security is available after the actual native page commits.")
        : tab.Address.WebUri?.Scheme switch
    {
        "https" => new(BrowseTransportSecurity.SecureTransport, "HTTPS", "The connection to this site is encrypted. HTTPS alone cannot confirm that the site is trustworthy."),
        "http" => new(BrowseTransportSecurity.InsecureTransport, "Not secure", "This page uses unencrypted HTTP transport."),
        _ => new(BrowseTransportSecurity.NoPage, "No web page", "No HTTP or HTTPS page is active.")
    };

    private BrowseChromeSnapshot Publish()
    {
        var snapshot = CaptureState();
        StateChanged?.Invoke(this, snapshot);
        return snapshot;
    }

    private TabRuntime SelectedRuntime() => RequireTab(_selectedTabId);
    private TabRuntime RequireInteractiveTab()
    {
        var tab = SelectedRuntime();
        if (tab.Host is null || tab.EngineState != BrowseEngineState.Ready)
            throw new PlatformNotSupportedException(tab.EngineState == BrowseEngineState.Crashed
                ? "The tab's native web renderer crashed. Recover it before using page tools."
                : EngineUnsupportedReason);
        return tab;
    }
    private TabRuntime RequireTab(Guid id)
    {
        lock (_nativeSourceGate)
            return _tabs.FirstOrDefault(tab => tab.Id == id)
                ?? throw new ArgumentException("The browser tab does not exist.", nameof(id));
    }
    private static void EnsureWebAddress(AppContentAddress address)
    {
        if (!address.IsWeb)
            throw new InvalidOperationException("This action requires an HTTP or HTTPS page.");
    }
    private static bool IsValidPaneRatio(double ratio) => double.IsFinite(ratio) &&
        ratio >= Haven.Core.WorkspaceLayoutSnapshot.MinimumPaneRatio &&
        ratio <= Haven.Core.WorkspaceLayoutSnapshot.MaximumPaneRatio;
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
    private void ThrowIfCannotAccept() => ObjectDisposedException.ThrowIf(_nativeRetiring || _disposed, this);

    /// <summary>Rejects an original callback joining its own retirement without starting close.</summary>
    public void DemandExternalOriginalRetirementJoin()
    {
        lock (_nativeSourceGate)
        {
            if (_executingContentTransition.Value is { } content && _contentTransitions.Contains(content) ||
                _executingWindowPreparation.Value is { } preparation && ReferenceEquals(_windowPreparation, preparation) ||
                _executingWindowCommit.Value is { } commit && ReferenceEquals(_windowPreparation, commit))
                throw new InvalidOperationException("An admitted content/preparation callback must return before its external owner joins Browse retirement.");
        }
        for (var notification = LogicalRetirementNotification.Value; notification is not null; notification = notification.Parent)
            if (notification.Active && ReferenceEquals(notification.Owner, this))
                throw new InvalidOperationException("A retirement observer cannot join its own original close.");
        if (ReferenceEquals(LogicalNativeSource.Value, this)) throw new InvalidOperationException("The original native callback cannot join its own Browse retirement.");
        foreach (var tab in _tabs) if (tab.Host is IBrowseEngineRetirementGuard guard) guard.DemandExternalJoin();
    }

    public ValueTask DisposeAsync()
    {
        DemandExternalOriginalRetirementJoin();
        lock (_nativeSourceGate)
        {
            if (_originalChromeClose is not null) return new(_originalChromeClose);
            if (_pendingExternalClose is not null) return new(_pendingExternalClose);
            if (HasAppContent && _tabs.Any(tab => tab.AppOwner?.Session is
                IBrowseAppContentClosePreparationParticipant { SupportsReversibleClosePreparation: true }))
            {
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _pendingExternalClose = PrepareStrongExternalCloseAsync(gate.Task);
                gate.SetResult(); return new(_pendingExternalClose);
            }
            if (HasAppContent)
            {
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _pendingExternalClose = PrepareExternalCloseAsync(gate.Task);
                gate.SetResult(); return new(_pendingExternalClose);
            }
            return new(BeginAcceptedClose());
        }
    }
    private Task? _pendingExternalClose;
    private async Task PrepareExternalCloseAsync(Task start)
    {
        await start.ConfigureAwait(false);
        try
        {
            if (!await TryPrepareToCloseAsync().ConfigureAwait(false))
                throw new BrowseCloseVetoException();
            Task actual;
            lock (_nativeSourceGate)
            {
                _nativeRetiring = true;
                _originalChromeClose = _pendingExternalClose;
                actual = CloseOriginalChromeAsync(Task.CompletedTask);
            }
            await actual.ConfigureAwait(false);
        }
        finally { lock (_nativeSourceGate) if (_originalChromeClose is null) _pendingExternalClose = null; }
    }
    private Task RetireFailedStartupAsync()
    { lock (_nativeSourceGate) return _originalChromeClose ?? BeginAcceptedClose(); }
    private Task BeginAcceptedClose()
    {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _nativeRetiring = true;
            _originalChromeClose = CloseOriginalChromeAsync(start.Task);
            start.SetResult(); return _originalChromeClose;
    }
    private async Task CloseOriginalChromeAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var failures = new List<Exception>();
        Task[] activeTransitions;
        lock (_nativeSourceGate) activeTransitions = _originalContentTransitions.Where(actual => !actual.IsCompleted).ToArray();
        var priorNotification = LogicalRetirementNotification.Value;
        var notification = new RetirementNotification(this, priorNotification);
        LogicalRetirementNotification.Value = notification;
        try
        {
            foreach (var observer in RetirementStarted?.GetInvocationList().Cast<EventHandler>() ?? [])
                try { observer(this, EventArgs.Empty); } catch (Exception failure) { failures.Add(failure); }
        }
        finally { notification.Active = false; LogicalRetirementNotification.Value = priorNotification; }
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        async Task DrainOriginalSourcesAsync()
        {
            while (true)
            {
                Task[] originals; lock (_nativeSourceGate) originals = _originalNativeSources.Where(source => !joined.Contains(source)).Distinct().ToArray();
                if (originals.Length == 0) return;
                foreach (var source in originals)
                { joined.Add(source); try { await source.ConfigureAwait(false); } catch (Exception failure) { if (!TryRetireAdmissionSourceLocked(source, failure)) AddCloseCauses(failures, source, failure); } }
            }
        }
        var releases = new List<Task>();
        foreach (var tab in _tabs.ToArray())
        {
            try { tab.NavigationCancellation?.Cancel(); } catch (Exception failure) { failures.Add(failure); }
            try { releases.Add(ReleaseContentAsync(tab)); } catch (Exception failure) { failures.Add(failure); }
        }
        foreach (var release in releases)
            try { await release.ConfigureAwait(false); } catch (Exception failure) { AddCloseCauses(failures, release, failure); }
        foreach (var active in activeTransitions)
            try { await active.ConfigureAwait(false); }
            catch (Exception failure) { if (!TryRetireAdmissionSource(active)) AddCloseCauses(failures, active, failure); }
        await DrainOriginalSourcesAsync().ConfigureAwait(false);
        // An admitted source may acquire its final native owner while cancellation
        // settles. Close those exact late acquisitions before the terminal drain.
        foreach (var tab in _tabs.ToArray())
            try { await ReleaseContentAsync(tab).ConfigureAwait(false); } catch (Exception failure) { failures.Add(failure); }
        await DrainOriginalSourcesAsync().ConfigureAwait(false);
        // A no-effect admission may be retained only in the transition set. Withdraw it
        // from both sets here so the inspectable accounting matches the ledger; genuine
        // causes were already added to 'failures' above and stay blocking.
        lock (_nativeSourceGate)
        {
            PruneAdmissionRefusalsLocked(_originalContentTransitions);
            PruneAdmissionRefusalsLocked(_originalNativeSources);
        }
        // Keep the same tabs, stores and failed sources available to their owner
        // when any effect/retirement remains unsuccessful.
        if (failures.Count != 0) throw new AggregateException("Browse retained its original native source/resource failures.", failures);
        foreach (var tab in _tabs.ToArray())
        {
            tab.NavigationCancellation?.Dispose(); tab.Session.Dispose();
            if (tab.Privacy == BrowserTabPrivacy.Private)
            {
                var originalCleanup = _privateProfiles.CleanupAsync(tab.Id, CancellationToken.None);
                lock (_nativeSourceGate) _originalNativeSources.Add(originalCleanup);
                try { await originalCleanup.ConfigureAwait(false); } catch (Exception failure) { failures.Add(failure); }
            }
        }
        if (failures.Count != 0) throw new AggregateException("Browse retained its original profile retirement failures.", failures);
        BrowserSitePermissionStore[] permissionStores;
        lock (_permissionStoreGate) permissionStores = _permissionStores.Values.ToArray();
        foreach (var permissions in permissionStores) permissions.Dispose();
        _data.Dispose();
        lock (_nativeSourceGate)
        {
            _disposed = true;
            _tabs.Clear();
        }
        GC.SuppressFinalize(this);
    }

    private sealed class TabRuntime(
        Guid id,
        string title,
        AppContentAddress address,
        BrowserTabPrivacy privacy,
        string group,
        BrowserSessionService session,
        BrowseEngineKind engine,
        string profileId)
    {
        public Guid Id { get; } = id;
        private string _pageTitle = title;
        public string? TitleOverride { get; set; }
        public BoardPageRestoreHint? BoardPageRestoreHint { get; set; }
        public string Title { get => TitleOverride ?? _pageTitle; set => _pageTitle = value; }
        public AppContentAddress Address { get; set; } = address;
        public string ProfileId { get; } = profileId;
        // Permanence belongs to the original Home slot, not to whichever
        // subpage the user has opened in its navigation rail.
        public bool IsHome { get; } = IsHomeAddress(address);
        public bool IsPinned { get; set; }
        public bool IsDeferredRestore { get; set; }
        public bool RestoreInProgress { get; set; }
        public bool ExpiredRestoredStacksFile { get; set; }
        public string? RestoreGuidance { get; set; }
        public AppContentAddress? PausedPreview { get; set; }
        public Task? OriginalDeferredInitialization { get; set; }
        public string IconKey { get; set; } = "web";
        public AppContentOwner? AppOwner { get; set; }
        public List<AppContentOwner> AppOwners { get; } = [];
        public List<IBrowseEngineTab> PendingHosts { get; } = [];
        public Dictionary<IBrowseEngineTab, Task> PendingHostCloses { get; } = new(ReferenceEqualityComparer.Instance);
        public BrowserTabPrivacy Privacy { get; } = privacy;
        public string Group { get; set; } = group;
        public BrowserSessionService Session { get; } = session;
        public BrowseEngineKind Engine { get; set; } = engine;
        public BrowserNativePage NativePage { get; set; }
        public IBrowseEngineTab? Host { get; set; }
        public Task? OriginalHostClose { get; set; }
        public EventHandler<BrowsePopupRequest>? PopupHandler { get; set; }
        public EventHandler<BrowseEngineCrash>? CrashHandler { get; set; }
        public EventHandler<BrowserSnapshot>? NativeStateHandler { get; set; }
        public EventHandler<BrowserSnapshot>? NativeCommitHandler { get; set; }
        public BrowseEngineState EngineState { get; set; }
        public bool CanGoBack { get; set; }
        public bool CanGoForward { get; set; }
        public bool IsLoading { get; set; }
        public bool HasOriginalCommittedPage { get; set; }
        public long OriginalPopupDocumentEpoch { get; set; }
        public OriginalPopupDocument? OriginalPopupPage { get; set; }
        public string Status { get; set; } = "Idle";
        public string FindQuery { get; set; } = string.Empty;
        public int ZoomPercent { get; set; } = 100;
        public Dictionary<(string Origin, BrowserSitePermissionKind Kind), BrowserSitePermissionDecision> PrivatePermissions { get; } = [];
        public CancellationTokenSource? NavigationCancellation { get; set; }
        public long NavigationGeneration { get; set; }
    }

    private sealed class TabPaths(string profileDirectory) : IAppPaths
    {
        private readonly string _root = Path.GetDirectoryName(profileDirectory) ?? profileDirectory;
        public string DataDirectory => _root;
        public string DatabasePath => Path.Combine(_root, "haven.db");
        public string BrowserProfileDirectory => profileDirectory;
        public string AttachmentsDirectory => Path.Combine(_root, "attachments");
        public string LogsDirectory => Path.Combine(_root, "logs");
        public string LegacyStatePath => Path.Combine(_root, "state.json");
    }
}
