using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Core;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>Canonical CUI bindings consume the same Browse-owned tab/session
/// services. The supplied availability observer does not grant permissions.</summary>
public sealed partial class BrowseNativeWorkspace : ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IAsyncDisposable
{
    internal bool CanDoubleClickClose(TabRow row) => _toolbarLayout.DoubleClickClosesTab &&
        row.CanClose && IsCurrentTabTarget(row.Target) && row.Target is TabSelection { IsPinned: false };
    private double TabControlHeight => _toolbarLayout.TabHeight switch { "Compact" => 30, "Tall" => 40, _ => 34 };
    internal bool SnapSplitDivider => _toolbarLayout.SnapSplitDivider;

    public enum TabDropZone { None, SwapBefore, SplitBefore, Group, SplitAfter, SwapAfter, Invalid }
    private static readonly AsyncLocal<CommandInvocation?> LogicalDriver = new();
    internal bool ShowPreviewCard => IsEmbeddedHost && _snapshot.SelectedTab.IsPausedPreview &&
        _snapshot.PaneTabIds.Count < 2;

    private sealed class CommandInvocation(BrowseNativeWorkspace owner, CommandInvocation? parent)
    {
        public BrowseNativeWorkspace Owner { get; } = owner;
        public CommandInvocation? Parent { get; } = parent;
        public volatile bool Active = true;

        /// <summary>The exact outer action task this invocation is. The creator binds it as
        /// soon as the driver task exists, before the driver can reach any operation. Every
        /// operation the driver directly awaits records a causal edge from this task, which is
        /// how the chrome proves an admission's own propagation chain instead of treating any
        /// task that happened to be pending at the witness as part of it.</summary>
        public Task? Self;
    }
    private bool IsInsideOriginalCommand()
    {
        for (var invocation = LogicalDriver.Value; invocation is not null; invocation = invocation.Parent)
            if (invocation.Active && ReferenceEquals(invocation.Owner, this)) return true;
        return false;
    }
    private readonly BrowseChrome _chrome;
    private readonly Func<string, bool> _originalActionAvailability;
    private readonly IHavenHostContext? _hostContext;
    private readonly IBrowseContextualAgentHost? _contextualAgent;
    private readonly Func<AppContentAddress, string?>? _tabIconSource;
    private readonly object _sourceGate = new();
    private readonly List<Task> _originalCommands = [], _originalOperations = [], _originalNotifications = [], _originalUiOperations = [];
    private BrowseChromeSnapshot _snapshot;
    private TabRow[] _tabRows = [];
    private TabGroupRow[] _tabGroupRows = [];
    private Guid? _reviewHistoryTab;
    private bool ReviewingHistory => _snapshot.SelectedTab is { NativePage: BrowserNativePage.History } tab &&
        tab.Id == _reviewHistoryTab && _snapshot.History.Count > 0;
    private SavedEntryRow[] _bookmarkRows = [], _historyRows = [], _downloadRows = [];
    private long _savedEpoch;
    private long _rowEpoch;
    private long _groupRowEpoch;
    private int _pendingTabSelections;
    private string _groupName = "Research";
    private string _address, _find = string.Empty, _historyQuery = string.Empty, _bookmarkQuery = string.Empty, _status;
    private bool _addressDraft, _busy, _ready, _disposed, _toolsOpen, _managePageOpen, _storagePanelOpen, _workspaceToolsOpen, _engineOptionsOpen, _diagnosticsOpen, _findPageOpen, _tabLayoutOpen, _splitOptionsOpen, _tabActionsOpen, _profileMenuOpen, _manageUsersOpen;
    private HavenHostMenusProjection? _hostMenus;
    private string _hostMenusOutcome = "Open the profile menu to load the canonical V10 host-menus state.";
    private bool _wideHostChrome, _headerExtrasVisible;
    private (Color Text, Color SecondaryText, Color SelectedSurface, Color SelectedText, Color InactiveSurface)? _hostTabColours;
    private volatile bool _retiring;
    private Task? _originalCommand, _originalClose, _originalChromeClose, _pendingCloseAttempt;
    private readonly List<Task> _closeAttempts = [];
    internal Func<Guid?, Action<Guid?>?>? CaptureTabTransitionFocus { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public BrowseChromeSnapshot State => _snapshot;
    public event Action<Guid>? TabCloseDeclined;
    public bool IsOriginalPublicationCurrent => !_retiring && !_disposed && _chrome.OriginalClose is null;
    public bool IsReady => _ready && IsOriginalPublicationCurrent && _pendingCloseAttempt is null;
    public BrowseChrome OriginalChrome => _chrome;
    public Task? OriginalCommand => _originalCommand;
    public Task? OriginalClose => _originalClose ?? (_chrome.OriginalClose is not null ? _pendingCloseAttempt : null);
    public IReadOnlyList<Task> OriginalCloseAttempts => _closeAttempts.ToArray();
    public Task? OriginalChromeClose => _originalChromeClose;
    public IReadOnlyList<Task> OriginalCommands { get { lock (_sourceGate) return _originalCommands.ToArray(); } }
    public IReadOnlyList<Task> OriginalOperations { get { lock (_sourceGate) return _originalOperations.ToArray(); } }
    public IReadOnlyList<Task> OriginalNotifications { get { lock (_sourceGate) return _originalNotifications.Concat(_originalUiOperations).ToArray(); } }

    public BrowseNativeWorkspace(BrowseChrome originalChrome, Func<string, bool> originalActionAvailability,
        IBrowserOriginalDownloadFilesService? originalDownloadFilesService = null, IHavenHostContext? sharedContext = null)
        : this(originalChrome, originalActionAvailability, originalDownloadFilesService, sharedContext, null) { }

    public BrowseNativeWorkspace(BrowseChrome originalChrome, Func<string, bool> originalActionAvailability,
        IBrowserOriginalDownloadFilesService? originalDownloadFilesService, IHavenHostContext? sharedContext,
        Func<AppContentAddress, string?>? tabIconSource, IBrowseNativeWindowControls? windowControls = null,
        Func<string>? tabSearchShortcut = null, IBrowseContextualAgentHost? contextualAgent = null,
        Control? organiseConversationView = null, Control? taskEffectsView = null, Control? blitzView = null, Control? createView = null, Control? workView = null, Control? outputsView = null, Control? experimentsView = null, Control? manageView = null, Control? devAgentView = null, Control? actionsView = null, Control? integrationsView = null)
    {
        _tabIconSource = tabIconSource;
        _windowControls = windowControls;
        _tabSearchShortcut = tabSearchShortcut;
        _originalDownloadFilesService = originalDownloadFilesService;
        _hostContext = sharedContext;
        _contextualAgent = contextualAgent;
        _organiseConversationView = organiseConversationView;
        _taskEffectsView = taskEffectsView;
        _blitzView = blitzView;
        _createView = createView;
        _workView = workView;
        _outputsView = outputsView;
        _experimentsView = experimentsView;
        _manageView = manageView;
        _devAgentView = devAgentView;
        _actionsView = actionsView;
        _integrationsView = integrationsView;
        _chrome = originalChrome ?? throw new ArgumentNullException(nameof(originalChrome));
        _originalActionAvailability = originalActionAvailability ?? throw new ArgumentNullException(nameof(originalActionAvailability));
        _snapshot = _chrome.State; _observedPageTab = _snapshot.SelectedTabId; _address = CommittedAddress(_snapshot.SelectedTab); _status = _snapshot.Status;
        _omniboxMode = sharedContext?.IsEmbedded == true ? OmniboxMode.Home : OmniboxMode.Web;
        ApplyOmniboxLocation(_snapshot.SelectedTab);
        IssueCurrentRows(); IssueGroupRows(); IssueSavedEntryRows(); IssuePendingDownloadRows(); _chrome.StateChanged += OnChromeStateChanged;
        _chrome.RetirementStarted += OnChromeRetirementStarted;
        if (_windowControls is not null) _windowControls.StateChanged += OnWindowControlsChanged;
        if (_contextualAgent is not null) _contextualAgent.Changed += OnContextualAgentChanged;
        AttachCompanionDrawer(_organiseConversationView, () => _organiseConversationOpen = false);
        AttachCompanionDrawer(_taskEffectsView, () => _taskEffectsOpen = false);
        AttachCompanionDrawer(_blitzView, () => _blitzOpen = false);
        AttachCompanionDrawer(_createView, () => _createOpen = false);
        AttachCompanionDrawer(_workView, () => _workOpen = false);
        AttachCompanionDrawer(_outputsView, () => _outputsOpen = false);
        AttachCompanionDrawer(_experimentsView, () => _experimentsOpen = false);
        AttachCompanionDrawer(_manageView, () => _manageOpen = false);
        AttachCompanionDrawer(_devAgentView, () => _devAgentOpen = false);
        AttachCompanionDrawer(_actionsView, () => _actionsOpen = false);
        AttachCompanionDrawer(_integrationsView, () => _integrationsOpen = false);
    }

    private readonly List<Action> _companionDetachments = [];

    private void AttachCompanionDrawer(Control? view, Action closeState)
    {
        if (view is not IBrowseCompanionDrawer drawer) return;
        EventHandler handler = (_, _) =>
        {
            if (_retiring || _disposed) return;
            closeState();
            Changed();
        };
        drawer.CloseRequested += handler;
        _companionDetachments.Add(() => drawer.CloseRequested -= handler);
    }

    private bool CloseAllCompanionDrawers()
    {
        var changed = _organiseConversationOpen || _taskEffectsOpen || _blitzOpen || _createOpen ||
            _workOpen || _outputsOpen || _experimentsOpen || _manageOpen || _devAgentOpen ||
            _actionsOpen || _integrationsOpen;
        _organiseConversationOpen = false;
        _taskEffectsOpen = false;
        _blitzOpen = false;
        _createOpen = false;
        _workOpen = false;
        _outputsOpen = false;
        _experimentsOpen = false;
        _manageOpen = false;
        _devAgentOpen = false;
        _actionsOpen = false;
        _integrationsOpen = false;
        return changed;
    }

    private void ToggleCompanionDrawer(ref bool isOpen, Control? view)
    {
        var opening = !isOpen;
        DismissTransientMenus();
        CloseAllCompanionDrawers();
        if (opening && _contextualAgent?.IsOpen == true)
            _ = _contextualAgent.CloseAsync();
        isOpen = opening;
        if (opening && view is IBrowseCompanionDrawer drawer)
            drawer.OnDrawerOpened();
        Changed();
    }

    private void NotifyOpenCompanionDrawerContextChanged()
    {
        if (_organiseConversationOpen && _organiseConversationView is IBrowseCompanionDrawer o) o.OnActiveContextChanged();
        if (_taskEffectsOpen && _taskEffectsView is IBrowseCompanionDrawer t) t.OnActiveContextChanged();
        if (_blitzOpen && _blitzView is IBrowseCompanionDrawer b) b.OnActiveContextChanged();
        if (_createOpen && _createView is IBrowseCompanionDrawer c) c.OnActiveContextChanged();
        if (_workOpen && _workView is IBrowseCompanionDrawer w) w.OnActiveContextChanged();
        if (_outputsOpen && _outputsView is IBrowseCompanionDrawer p) p.OnActiveContextChanged();
        if (_experimentsOpen && _experimentsView is IBrowseCompanionDrawer e) e.OnActiveContextChanged();
        if (_manageOpen && _manageView is IBrowseCompanionDrawer m) m.OnActiveContextChanged();
        if (_devAgentOpen && _devAgentView is IBrowseCompanionDrawer d) d.OnActiveContextChanged();
        if (_actionsOpen && _actionsView is IBrowseCompanionDrawer a) a.OnActiveContextChanged();
        if (_integrationsOpen && _integrationsView is IBrowseCompanionDrawer i) i.OnActiveContextChanged();
    }

    public Control ContextualAgentView => _contextualAgent is { } agent ? agent.View : new CuiMaterialBorder();
    private readonly Control? _organiseConversationView;
    private bool _organiseConversationOpen;
    private readonly Control? _taskEffectsView;
    private bool _taskEffectsOpen;
    public Control TaskEffectsView => _taskEffectsView ?? new CuiMaterialBorder();
    private readonly Control? _blitzView;
    private bool _blitzOpen;
    public Control BlitzView => _blitzView ?? new CuiMaterialBorder();
    private readonly Control? _createView;
    private bool _createOpen;
    public Control CreateView => _createView ?? new CuiMaterialBorder();
    private readonly Control? _workView;
    private bool _workOpen;
    public Control WorkView => _workView ?? new CuiMaterialBorder();
    private readonly Control? _outputsView;
    private bool _outputsOpen;
    public Control OutputsView => _outputsView ?? new CuiMaterialBorder();
    private readonly Control? _experimentsView;
    private bool _experimentsOpen;
    public Control ExperimentsView => _experimentsView ?? new CuiMaterialBorder();
    private readonly Control? _manageView;
    private bool _manageOpen;
    public Control ManageView => _manageView ?? new CuiMaterialBorder();
    private readonly Control? _devAgentView;
    private bool _devAgentOpen;
    public Control DevAgentView => _devAgentView ?? new CuiMaterialBorder();
    private readonly Control? _actionsView;
    private bool _actionsOpen;
    public Control ActionsView => _actionsView ?? new CuiMaterialBorder();
    private readonly Control? _integrationsView;
    private bool _integrationsOpen;
    public Control IntegrationsView => _integrationsView ?? new CuiMaterialBorder();
    public Control OrganiseConversationView => _organiseConversationView ?? new CuiMaterialBorder();

    private void OnContextualAgentChanged()
    {
        if (_retiring || _disposed) return;
        Changed();
    }
    public static CuiDocument LoadDocument()
    {
        using var stream = typeof(BrowseNativeWorkspace).Assembly.GetManifestResourceStream("HavenOS.Apps.Browse.NativeUI.UI.BrowseWorkspace.cui")
            ?? throw new InvalidOperationException("The authored Browse CUI document is missing.");
        using var reader = new StreamReader(stream);
        return new CuiRichParser().Parse(reader.ReadToEnd(), "BrowseWorkspace.cui");
    }
    public void ObserveReadiness(CuiSceneAvailability actualAvailability)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_retiring || _disposed) return;
        _ready = actualAvailability.State == CuiSceneAvailabilityState.Ready;
        if (!_ready) _status = actualAvailability.Message;
        _windowControls?.SetCaptionReady(_ready);
        Changed();
    }
    public bool TryGetValue(string path, out object? value)
    {
        if (path.StartsWith("Can.", StringComparison.Ordinal))
        { value = IsActionAvailable("9to1.Browse." + path[4..]) == true; return true; }
        if (PageMenuValue(path, out value)) return true;
        if (TryGetToolbarValue(path, out value)) return true;
        if (TryGetCaptionSearchBinding(path, out value)) return true;
        if (TryGetAskBinding(path, out value) || TryGetLocationBinding(path, out value)) return true;
        if (TryGetNavigationBriefBinding(path, out value)) return true;
        if (TryGetDownloadFilesBinding(path, out value)) return true;
        if (TryGetPendingDownloadBinding(path, out value)) return true;
        var profileData = _hostContext as IHavenProfileDataContext;
        var selected = _snapshot.SelectedTab;
        // Capture the host's current typed model snapshot once per query; the bindings read it
        // live (never caching invented parallel state), so the host's own projection refresh is
        // what repaints this seam.
        var model = _hostContext?.ModelInfo;
        value = path switch
        {
            "PageCommandTarget" => _pageCommand,
            "PageCommandLabel" => _pageCommand?.Command.Label ?? string.Empty,
            "PageCommandIcon" => _pageCommand?.Command.IconSource,
            "PageCommandHasIcon" => _pageCommand?.Command.IconSource is not null,
            "PageCommandInBar" => _pageCommand is not null && _pageCommandFits,
            "PageCommandInOverflow" => _pageCommand is not null && !_pageCommandFits,
            "Tabs" => _tabRows,
            "TabStripGroups" => _tabStripGroups,
            "TabNameOpen" => TabNameOpen,
            "TabGroupMoveOpen" => TabGroupMoveOpen,
            "TabNameText" => _tabNameText,
            "TabNameTitle" => _tabNameEdit?.Operation switch
            {
                "9to1.Browse.TabContextCreateGroup" => "Create tab group",
                "9to1.Browse.TabContextRenameGroup" => "Rename tab group",
                _ => "Rename tab"
            },
            "Browse.TabStripMinimumHeight" => TabControlHeight + 8,
            "Browse.TabControlHeight" => TabControlHeight,
            "Browse.CaptionHeight" => _toolbarLayout.TabHeight == "Compact" ? 30d : 36d,
            "Browse.PopupMargin" => new Thickness(12, TabControlHeight + 55, 12, 0),
            "Browse.NavigationMinimumHeight" => 47d,
            "Browse.TabStripPadding" => CompactStrip ? "6 4" : _wideHostChrome ? "12 4" : "8 4",
            "Browse.NavigationPadding" => _wideHostChrome ? "12 5 12 6" : "8 5 8 6",
            "Browse.NavigationGap" => _wideHostChrome ? 6d : 4d,
            "Browse.TabMargin" => CompactStrip ? "0 0 3 0" : _wideHostChrome ? "0 0 6 0" : "0 0 5 0",
            "Browse.TabButtonPadding" => CompactStrip ? "7 0 1 0" : "11 0 6 0",
            "Browse.TabMinimumWidth" => CompactStrip ? 80d : _wideHostChrome ? 96d : 82d,
            "Browse.TabMaximumWidth" => Math.Clamp(StripSlot - (CompactStrip ? 5 : 6), 80d, 244d),
            "Browse.HistoryControlsVisible" => _wideHostChrome,
            "Browse.ReloadVisible" => !selected.IsLoading,
            "Browse.StopVisible" => selected.IsLoading,
            "Browse.HeaderExtrasVisible" => _headerExtrasVisible,
            "Browse.ModelPadding" => _searchViewportWidth >= 940 ? "12 0" : "8 0",
            "Browse.ModelMaximumWidth" => _searchViewportWidth >= 940 ? 265d : 35d,
            "TabGroups" => _tabGroupRows,
            "GroupName" => _groupName,
            "CanManageTabGroups" => _chrome.CanManageTabGroups,
            "CanCreateTabGroup" => _chrome.CanCreateTabGroup && !string.IsNullOrWhiteSpace(_groupName),
            "CanUngroupSelectedTab" => _chrome.CanUngroupSelectedTab,
            "SelectedTabTarget" => _tabRows.FirstOrDefault(row => row.Selected)?.Target,
            "PinTabLabel" => selected.IsPinned ? "Unpin selected tab" : "Pin selected tab",
            "TabPinned" => selected.IsPinned,
            "HasUnsavedTabPlacement" => _chrome.HasUnsavedTabPlacement,
            "HasUnsavedSplitViewLayout" => _chrome.HasUnsavedSplitViewLayout,
            "HasSplitView" => _chrome.HasSplitView,
            "SplitOrientationLabel" => _snapshot.SplitOrientation == SplitOrientation.Vertical ? "Side by side" : "Stacked",
            "SplitRatioLabel" => "Primary pane " + (_snapshot.PrimaryPaneRatio * 100).ToString("N0", CultureInfo.CurrentCulture) + "%",
            "ToggleSplitLabel" => _chrome.HasSplitView ? "Close split view" : "Split selected tab with another tab",
            "SplitPrimaryLabel" => (_snapshot.SplitOrientation == SplitOrientation.Vertical ? "Focus left pane" : "Focus top pane") +
                (_snapshot.PaneTabIds.Count == 2 ? ": " + (_snapshot.Tabs.FirstOrDefault(tab => tab.Id == _snapshot.PaneTabIds[0])?.Title ?? "Tab") : string.Empty),
            "SplitSecondaryLabel" => (_snapshot.SplitOrientation == SplitOrientation.Vertical ? "Focus right pane" : "Focus bottom pane") +
                (_snapshot.PaneTabIds.Count == 2 ? ": " + (_snapshot.Tabs.FirstOrDefault(tab => tab.Id == _snapshot.PaneTabIds[1])?.Title ?? "Tab") : string.Empty),
            "ToolsOpen" => _toolsOpen,
            "ManagePageOpen" => _managePageOpen,
            "StoragePanelOpen" => _storagePanelOpen,
            "WorkspaceToolsOpen" => _workspaceToolsOpen,
            "EngineOptionsOpen" => _engineOptionsOpen && selected.Address.IsWeb,
            "TabEngineTitle" => selected.EngineState == BrowseEngineState.Ready
                ? selected.Engine == BrowseEngineKind.Gecko ? "This tab · Firefox" : "This tab · Chromium"
                : "This tab",
            "ShowSiteChoice" => selected.Address.IsWeb && selected.Privacy == BrowserTabPrivacy.Standard,
            "TabUsesFirefox" => selected.TabEnginePreference == BrowseEngineKind.Gecko,
            "TabUsesChromium" => selected.TabEnginePreference == BrowseEngineKind.Chromium,
            "TabUsesAuto" => selected.TabEnginePreference == null,
            "SiteUsesFirefox" => selected.SiteEnginePreference == BrowseEngineKind.Gecko,
            "SiteUsesChromium" => selected.SiteEnginePreference == BrowseEngineKind.Chromium,
            "SiteUsesDefault" => selected.SiteEnginePreference == null,
            "DiagnosticsAvailable" => MonitorDebug,
            "DiagnosticsOpen" => MonitorDebug && _diagnosticsOpen,
            "SiteRules" => SiteRules(),
            "FindPageOpen" => _findPageOpen,
            "FindTabs" => _findPageOpen && SearchDraft() is { IsReadOnly: false },
            "FindMode" => !_replaceMode,
            "ReplaceMode" => _replaceMode && SearchDraft() is { IsReadOnly: false },
            "ReplaceText" => _replacement,
            "FindFeedback" => _findFeedback,
            "ShowFindFeedback" => _findFeedback.Length > 0,
            "TabLayoutOpen" => _tabLayoutOpen,
            "SplitOptionsOpen" => _splitOptionsOpen,
            "TabActionsOpen" => _tabActionsOpen,
            "HasAnyWorkspaceTool" => _workView is not null || _taskEffectsView is not null || _manageView is not null ||
                _organiseConversationView is not null || _outputsView is not null || _actionsView is not null ||
                _createView is not null || _devAgentView is not null || _experimentsView is not null ||
                _blitzView is not null || _integrationsView is not null,
            "IsLoading" => selected.IsLoading,
            "IsNotLoading" => !selected.IsLoading,
            "IsWebPage" => selected.Address.IsWeb,
            "GoogleAccountPage" => IsGoogleAccountPage(selected),
            "GoogleAccountHandoff" => selected.Privacy == BrowserTabPrivacy.Standard && IsGoogleAccountPage(selected),
            "GoogleAccountHint" => selected.Privacy == BrowserTabPrivacy.Private
                ? "Google may block embedded sign-in. Open accounts.google.com in a private browser window."
                : _googleLaunchTab == selected.Id ? _googleLaunchStatus :
                    "Google may block embedded sign-in. Sign in and use Google in your system browser. The session stays there.",
            "IsNativePage" => selected.NativePage != BrowserNativePage.None,
            "UtilityNavigation" => IsUtility,
            "UtilityColumns" => !IsUtility ? "0 1fr" : _searchViewportWidth < 790 ? "60 1fr" : _searchViewportWidth < 1120 ? "226 1fr" : "260 1fr",
            "UtilityLabels" => _searchViewportWidth >= 790,
            "UtilityBookmarksTip" => _searchViewportWidth >= 790 ? string.Empty : "Bookmarks",
            "UtilityHistoryTip" => _searchViewportWidth >= 790 ? string.Empty : "History",
            "UtilityDownloadsTip" => _searchViewportWidth >= 790 ? string.Empty : "Downloads",
            "UtilitySettingsTip" => _searchViewportWidth >= 790 ? string.Empty : "Browser settings",
            "UtilityPadding" => _searchViewportWidth < 790 ? "16 18 16 24" : "28 28 36 48",
            "HasBookmarkQuery" => _bookmarkQuery.Length > 0,
            "BookmarkQuery" => _bookmarkQuery,
            "HasBookmarks" => _snapshot.Bookmarks.Count > 0,
            "HasHistory" => _snapshot.History.Count > 0,
            "HistoryClearReview" => ReviewingHistory,
            "HistoryClearIdle" => !ReviewingHistory,
            "ShowDownloadReview" => !string.IsNullOrWhiteSpace(_snapshot.Downloads.ReviewStatus),
            "ShowDownloadPrompt" => _selectedDownloadId is not null && _downloadDestinations.Length > 0,
            "ShowDownloadOpenStatus" => _downloadRows.Length > 0 && !string.IsNullOrWhiteSpace(_downloadFilesStatus),
            "ShowRegistrationRetry" => CanRetryOriginalDownloadRegistration,
            "IsHistory" => selected.NativePage == BrowserNativePage.History,
            "IsBookmarks" => selected.NativePage == BrowserNativePage.Bookmarks,
            "IsDownloads" => selected.NativePage == BrowserNativePage.Downloads,
            "IsSettings" => selected.NativePage == BrowserNativePage.Settings,
            "PausedTabs" => _snapshot.PausedTabs,
            "HasPausedTabs" => _snapshot.PausedTabs.Count > 0,
            "IsPrivateNewTab" => selected.NativePage == BrowserNativePage.PrivateNewTab,
            "RecordHistory" => _chrome.HistoryRecordingEnabled,
            "RestoreTabs" => _chrome.TabRestoreEnabled,
            "HasUnassignedLegacyProfileData" => _chrome.HasUnassignedLegacyProfileData,
            "LegacyProfileDataStatus" => _chrome.HasUnassignedLegacyProfileData
                ? "Older browser storage has no verified profile owner. It is preserved and isolated until reviewed; no account data was imported."
                : string.Empty,
            "NativeTitle" => selected.Title,
            "EmptyBookmarks" => _snapshot.Bookmarks.Count == 0,
            "EmptyBookmarkResults" => _snapshot.Bookmarks.Count > 0 && _bookmarkRows.Length == 0,
            "BookmarkResultSummary" => CountLabel(_bookmarkRows.Length, _snapshot.Bookmarks.Count, "bookmark"),
            "EmptyHistory" => _snapshot.History.Count == 0,
            "EmptyHistoryResults" => _snapshot.History.Count > 0 && _historyRows.Length == 0,
            "EmptyDownloads" => _downloadRows.Length == 0,
            "Address" or "AddressDisplay" => _addressDraft ? _address : AtNewTab ? string.Empty : ResolveAddressDisplay(selected), "FindQuery" => _find, "Status" => _status,
            "OfferWeb" => OffersWeb,
            "WebHint" => _searchViewportWidth >= 890 ? "Tab to switch to Web" : "Tab → Web",
            "ShowAddressError" => !IsAsking && _addressError is not null,
            "AddressError" => _addressError ?? string.Empty,
            "SearchModeLabel" => "Search " + OmniboxModeLabel + " · choose Explore, Web, Files or Ask",
            "SearchModeShortLabel" => OmniboxModeLabel,
            "SearchModeIcon" => OmniboxModeIcon,
            "IsSearchHomeMode" => _omniboxMode == OmniboxMode.Home,
            "IsSearchWebMode" => _omniboxMode == OmniboxMode.Web,
            "IsSearchFilesMode" => _omniboxMode == OmniboxMode.Files,
            "AddressHint" => _omniboxMode switch
            {
                OmniboxMode.Ask => "Use @ to open the attach menu.",
                OmniboxMode.Home => "Search 9to1 or enter a web address",
                OmniboxMode.Files => "Search files",
                _ => "Search the web or enter an address"
            },
            "Security" => _snapshot.Security.Label + " · " + _snapshot.Security.Explanation,
            "Profile" => selected.Privacy == BrowserTabPrivacy.Private ? "Private tab · isolated temporary profile" : "Standard profile",
            "Engine" => selected.Engine == BrowseEngineKind.Gecko ? "Firefox" : "Chromium",
            "Zoom" => _snapshot.ZoomPercent.ToString(CultureInfo.CurrentCulture) + "%",
            "ShowPopupInfo" => selected.Address.IsWeb && !string.IsNullOrWhiteSpace(_snapshot.PopupStatus),
            "ShowEngineStatus" => selected.EngineState == BrowseEngineState.Crashed || selected.IsLoading ||
                !string.IsNullOrWhiteSpace(selected.Status) && !string.Equals(_status, selected.Status, StringComparison.Ordinal),
            "PopupStatus" => _snapshot.PopupStatus,
            "EngineStatus" => selected.EngineState switch
            {
                BrowseEngineState.Crashed => "The tab's renderer crashed. Recover the same tab to continue.",
                BrowseEngineState.Unsupported => selected.Status,
                _ => selected.IsLoading ? "Loading…" : selected.Status
            },
            "ShowEngineChoice" => NeedsEngineCard(selected),
            "ShowEngineOptions" => !WebsiteRestricted(selected),
            "ShowPreviewCard" => ShowPreviewCard,
            "Preview.Title" => selected.NeedsPreviewOptIn ? "Preview apps are off" : "Ready to reopen",
            "Preview.Detail" => selected.NeedsPreviewOptIn
                ? "Turn on Preview apps in Apps, then return here to reopen this tab."
                : "Preview apps are on. You can reopen this tab from its original location.",
            "Preview.Action" => selected.NeedsPreviewOptIn ? "Open Apps" : "Reopen tab",
            "EngineCardTitle" => EngineCardTitle(selected),
            "EngineCardMessage" => EngineCardMessage(selected),
            "EngineCardFirefox" => EngineCardButton(selected, BrowseEngineKind.Gecko),
            "EngineCardChromium" => EngineCardButton(selected, BrowseEngineKind.Chromium),
            "DefaultEngineLabel" => _chrome.ChosenDefault switch
            {
                BrowseEngineKind.Gecko => "Firefox is the default",
                BrowseEngineKind.Chromium => "Chromium is the default",
                _ => "Choose a default for web tabs"
            },
            "DefaultIsFirefox" => _chrome.ChosenDefault == BrowseEngineKind.Gecko,
            "DefaultIsChromium" => _chrome.ChosenDefault == BrowseEngineKind.Chromium,
            "Bookmarks" => _bookmarkRows,
            "IsBookmarked" => SelectedPageIsBookmarked(_snapshot),
            "BookmarkIcon" => ChromeIcon(SelectedPageIsBookmarked(_snapshot) ? "favourite" : "heart"),
            "BookmarkLabel" => !CanShareLocation(selected) ? "Choose a page that can be bookmarked" :
                SelectedPageIsBookmarked(_snapshot) ? "Edit bookmark" : "Add bookmark",
            "History" => _historyRows,
            "HistoryQuery" => _historyQuery,
            "HasHistoryQuery" => _historyQuery.Length > 0,
            "HistoryResultSummary" => CountLabel(_historyRows.Length, _snapshot.History.Count, "visit"),
            "Downloads" => _downloadRows,
            "Haven.Embedded" => IsEmbeddedHost,
            "Haven.ModelDetailsVisible" => _searchViewportWidth >= 940,
            "Haven.HostMarkVisible" => IsEmbeddedHost,
            "Haven.ModelAvailable" => _hostContext?.ModelSupported == true,
            "Haven.NotificationsAvailable" => _hostContext?.NotificationsSupported == true,
            "Haven.NotificationsUnreadVisible" => (_hostContext?.NotificationsUnreadCount ?? 0) > 0,
            "Haven.NotificationBadge" => _hostContext?.NotificationsUnreadCount is { } unread
                ? unread > 99 ? "99+" : unread.ToString(System.Globalization.CultureInfo.InvariantCulture) : "",
            "Haven.NotificationsAccessibleName" => _hostContext?.NotificationsUnreadCount is { } unreadCount && unreadCount > 0
                ? $"Notifications, {unreadCount} unread" : "Notifications",
            "Haven.ContextAgentAvailable" => _contextualAgent is not null && CanSearchLocal,
            "Haven.ContextAgentOpen" => _contextualAgent?.IsOpen == true,
            "Haven.ContextAgentStatus" => _contextualAgent?.Status ?? string.Empty,
            "Haven.ContextAgentToggleLabel" => "Ask",
            "Haven.OrganiseConversationAvailable" => _organiseConversationView is not null,
            "Haven.OrganiseConversationOpen" => _organiseConversationOpen,
            "Haven.TaskEffectsAvailable" => _taskEffectsView is not null,
            "Haven.TaskEffectsOpen" => _taskEffectsOpen,
            "Haven.BlitzAvailable" => _blitzView is not null,
            "Haven.BlitzOpen" => _blitzOpen,
            "Haven.CreateAvailable" => _createView is not null,
            "Haven.CreateOpen" => _createOpen,
            "Haven.WorkAvailable" => _workView is not null,
            "Haven.WorkOpen" => _workOpen,
            "Haven.OutputsAvailable" => _outputsView is not null,
            "Haven.OutputsOpen" => _outputsOpen,
            "Haven.ExperimentsAvailable" => _experimentsView is not null,
            "Haven.ExperimentsOpen" => _experimentsOpen,
            "Haven.ManageAvailable" => _manageView is not null,
            "Haven.ManageOpen" => _manageOpen,
            "Haven.DevAgentAvailable" => _devAgentView is not null,
            "Haven.DevAgentOpen" => _devAgentOpen,
            "Haven.ActionsAvailable" => _actionsView is not null,
            "Haven.ActionsOpen" => _actionsOpen,
            "Haven.IntegrationsAvailable" => _integrationsView is not null,
            "Haven.IntegrationsOpen" => _integrationsOpen,
            "Haven.ProfileAvailable" => _hostContext?.ProfileSupported == true && CanSearchLocal,
            "ProfileSettingsAvailable" => CanSearchLocal,
            "Haven.ModelName" => model?.Name ?? string.Empty,
            "Haven.ModelDisplayName" => string.IsNullOrWhiteSpace(model?.Name) ? "Choose model" :
                model.IsTeamDefault ? $"Default · {model.Name}" : model.Name,
            "Haven.EffortLabel" => ModelDisplayPercent(model),
            "Haven.EffortPercent" => ModelDisplayPercent(model),
            "Haven.EffortKnown" => !string.IsNullOrEmpty(ModelDisplayPercent(model)),
            "Haven.EffortConfigurable" => model?.EffortConfigurable == true,
            "Haven.UsageVisible" => model?.UsageVisible == true,
            "Haven.ContextVisible" => model?.ContextVisible == true,
            "Haven.MeterMarker" => model?.MeterMarker == true,
            "Haven.ModelAccessibleName" => ModelAccessibleName(model),
            "Haven.ModelTooltip" => ModelTooltip(model),
            "ProfileMenuOpen" => _profileMenuOpen,
            "ProfileMenuWidth" => Math.Clamp(_searchViewportWidth - 24, 0, 328),
            "ProfileMenuMaxHeight" => Math.Clamp(_searchViewportHeight - 112, 0, 720),
            "MonitorAvailable" => _toolbarLayout.ShowResourceMonitor && _hostContext is IHavenResourceMonitorContext,
            "MonitorOpen" => _monitorOpen,
            "MonitorChevron" => _monitorOpen ? "icon:chevron-down" : "icon:chevron-right",
            "MonitorModel" => MonitorModel(),
            "MonitorHasLoaded" => _monitor is { LoadedModels.Count: > 0 } details && (MonitorDebug ||
                details.LoadedModels.Count > 1 || !string.Equals(details.SelectedModel, details.LoadedModels[0], StringComparison.Ordinal)),
            "MonitorLoaded" => _monitor is { LoadedModels.Count: > 0 } loaded
                ? "Loaded · " + string.Join(", ", loaded.LoadedModels) : string.Empty,
            "MonitorRate" => MonitorRate(),
            "MonitorShowRate" => _monitor is { } snapshot && (MonitorDebug ||
                snapshot.TokensPerSecond is not null || snapshot.ActiveRequests > 1),
            "MonitorActivity" => MonitorActivity(),
            "MonitorHasActivity" => MonitorActivity().Length != 0,
            "MonitorMemory" => MonitorMemory(),
            "MonitorNoMemory" => _monitor is not null && MonitorMemory().Length == 0,
            "MonitorShowStatus" => _monitorError is not null || (MonitorDebug && _monitor is not null),
            "MonitorStatus" => _monitorError ?? (_monitor is null ? "" : $"Updated {_monitor.UpdatedAt.ToLocalTime():T}"),
            "MonitorHasData" => _monitor is not null,
            "MonitorCanRetry" => _monitorError is not null,
            "ProfilePrincipalLabel" => profileData?.Profile is { } principal && !string.IsNullOrWhiteSpace(principal.DisplayName)
                ? principal.DisplayName
                : "Local profile",
            "ProfileInitial" => profileData?.Profile is { } initialPrincipal && !string.IsNullOrWhiteSpace(initialPrincipal.DisplayName)
                ? StringInfo.GetNextTextElement(initialPrincipal.DisplayName.Trim()).ToUpperInvariant()
                : "L",
            "ProfileAccountHint" => _hostContext?.ProfileSupported == true
                ? "Open your account and sessions"
                : "Local profile",
            "ManageUsersOpen" => _manageUsersOpen,
            "ShowStorage" => profileData?.Storage is { } storage && storage.IsRenderable,
            "StorageLabel" => profileData?.Storage is { } storage && storage.IsRenderable
                ? $"{storage.Label}: {FormatBytes(storage.UsedBytes)} of {FormatBytes(storage.QuotaBytes)}"
                : string.Empty,
            "StorageUnitsLabel" => profileData?.Storage is { } storage && storage.IsRenderable
                ? $"{storage.Label}: {FormatBytes(storage.UsedBytes)} of {FormatBytes(storage.QuotaBytes)}"
                : string.Empty,
            "StorageUsedBytes" => profileData?.Storage is { } storage && storage.IsRenderable ? (double)storage.UsedBytes : 0d,
            "StorageQuotaBytes" => profileData?.Storage is { } storage && storage.IsRenderable ? (double)storage.QuotaBytes : 100d,
            "ShowUsage" => profileData?.UsageWindows.FirstOrDefault(window => window.IsRenderable) is not null,
            "UsageLabel" => ProfileUsageLabel(profileData),
            "UsageWindowRows" => profileData?.UsageWindows.Where(window => window.IsRenderable)
                .Select(window => new UsageWindowRow(window.Name,
                    $"{window.Name}: {window.UsedUnits.ToString("N0", CultureInfo.CurrentCulture)} of {window.LimitUnits.ToString("N0", CultureInfo.CurrentCulture)} {window.Unit}",
                    window.UsedUnits, window.LimitUnits)).ToArray() ?? [],
            "AutomationNote" => "Web automations are unavailable in this session.",
            "ShowAutomationNote" => profileData?.Automations is null,
            "V10HostMenusAvailable" => _hostContext is IHavenHostMenusContext,
            "V10HostMenusStatus" => _hostMenus?.Status ?? "Canonical V10 host-menus state has not loaded yet.",
            "V10HostMenusAnchoredPanels" => _hostMenus?.AnchoredPanels ?? string.Empty,
            "V10HostMenusProfileResources" => _hostMenus?.ProfileResources ?? string.Empty,
            "V10HostMenusModelControl" => _hostMenus?.ModelControl ?? string.Empty,
            "V10HostMenusNotifications" => _hostMenus?.Notifications ?? string.Empty,
            "V10HostMenusSettings" => _hostMenus?.Settings ?? string.Empty,
            "V10HostMenusKeyboardFocus" => _hostMenus?.KeyboardFocus ?? string.Empty,
            "V10HostMenusResponsive" => _hostMenus?.Responsive ?? string.Empty,
            "V10HostMenusCustomisation" => _hostMenus?.Customisation ?? string.Empty,
            "V10HostMenusSharedWorkflow" => _hostMenus?.SharedWorkflow ?? string.Empty,
            "V10HostMenusOutcome" => _hostMenusOutcome,
            "V10HostMenusRefreshAvailable" => _hostContext is IHavenHostMenusContext && IsReady && !_busy,
            "AllowPopups" => SelectedWebPopupsAllowed(_snapshot),
            "WebToolsChevron" => _toolsOpen ? "icon:chevron-down" : "icon:chevron-right",
            "ManagePageChevron" => _managePageOpen ? "icon:chevron-down" : "icon:chevron-right",
            "StorageChevron" => _storagePanelOpen ? "icon:chevron-down" : "icon:chevron-right",
            "WorkspaceToolsChevron" => _workspaceToolsOpen ? "icon:chevron-down" : "icon:chevron-right",
            "EngineOptionsChevron" => _engineOptionsOpen ? "icon:chevron-down" : "icon:chevron-right",
            "DiagnosticsChevron" => _diagnosticsOpen ? "icon:chevron-down" : "icon:chevron-right",
            "FindPageChevron" => _findPageOpen ? "icon:chevron-down" : "icon:chevron-right",
            "TabLayoutChevron" => _tabLayoutOpen ? "icon:chevron-down" : "icon:chevron-right",
            "SplitOptionsChevron" => _splitOptionsOpen ? "icon:chevron-down" : "icon:chevron-right",
            "TabActionsChevron" => _tabActionsOpen ? "icon:chevron-down" : "icon:chevron-right",
            "DownloadOpenStatus" => _downloadFilesStatus,
            "DownloadStatus" => _snapshot.Downloads.IsSupported
                ? "Review requests and open completed downloads in Files."
                : "Downloads aren’t available for this profile.",
            "CanBack" => IsActionAvailable("9to1.Browse.Back") == true,
            "CanForward" => IsActionAvailable("9to1.Browse.Forward") == true,
            "CanEdit" => _ready && !_busy && !_retiring && !_disposed,
            "HasAddressDraft" => _addressDraft,
            _ => null
        };
        return value is not null;
    }
    public bool TrySetValue(string path, object? value)
    {
        if (_busy || _retiring || _disposed || !_ready) return false;
        switch (path)
        {
            case "Address":
                if (value is not string addressText || addressText.Length > 8192) return false;
                EditAddress(addressText);
                break;
            case "FindQuery":
                if (value is not string findText || findText.Length > 8192) return false;
                _find = findText;
                _findFeedback = "";
                break;
            case "ReplaceText":
                if (!_replaceMode || value is not string replacement || replacement.Length > 8192) return false;
                _replacement = replacement;
                _findFeedback = "";
                break;
            case "TabSearchQuery":
                if (value is not string searchText || searchText.Length > 2048) return false;
                _tabSearchQuery = searchText;
                IssueTabSearchRows();
                break;
            case "BookmarkName":
            case "BookmarkFolder":
                if (_bookmarkEdit == null || value is not string field || field.Any(char.IsControl)) return false;
                if (path == "BookmarkName") _bookmarkName = field;
                else _bookmarkFolder = field;
                _bookmarkProblem = "";
                break;
            case "BookmarkQuery":
                if (value is not string bookmarkText || bookmarkText.Length > 2048) return false;
                _bookmarkQuery = bookmarkText;
                IssueSavedEntryRows();
                break;
            case "HistoryQuery":
                if (value is not string historyText || historyText.Length > 2048) return false;
                _reviewHistoryTab = null;
                _historyQuery = historyText;
                IssueSavedEntryRows();
                break;
            case "TabNameText":
                if (value is not string tabName || tabName.Length > 120 || tabName.Any(char.IsControl)) return false;
                _tabNameText = tabName;
                break;
            case "GroupName":
                if (value is not string groupName || groupName.Length > 64 || groupName.Any(char.IsControl)) return false;
                _groupName = groupName;
                break;
            case "RecordHistory":
            case "RestoreTabs":
                if (value is not bool enabled) return false;
                var settingCommand = path == "RecordHistory"
                    ? (enabled ? "9to1.Browse.EnableHistory" : "9to1.Browse.DisableHistory")
                    : (enabled ? "9to1.Browse.EnableTabRestore" : "9to1.Browse.DisableTabRestore");
                if (IsActionAvailable(settingCommand) != true) return false;
                _ = DispatchAsync(settingCommand, null);
                return true;
            case "TabPinned":
                if (value is not bool pinned) return false;
                // Capture the real issued row BEFORE any borrowed action-policy callback.
                // Revalidate the original tab, row epoch and complete placement stamp after it;
                // DispatchAsync checks the SAME target again before the real persistence action.
                var pinTarget = _tabRows.FirstOrDefault(row => row.Selected)?.Target;
                if (IsActionAvailable("9to1.Browse.ToggleTabPinned") != true) return false;
                if (!IsCurrentSelectedTabTarget(pinTarget)) { Changed(); return false; }
                if (((TabSelection)pinTarget!).IsPinned == pinned) return true;
                _ = DispatchAsync("9to1.Browse.ToggleTabPinned", pinTarget);
                return true;
            case "AllowPopups":
                // The site-popups control is a genuine boolean bound to the real effective
                // WindowManagement permission. Toggling dispatches the real Allow/Deny command
                // (a retained operation); the snapshot drives the visible state, so a failed or
                // refused permission change reverts the switch to the actual effective decision.
                if (value is not bool allowed) return false;
                var command = allowed ? "9to1.Browse.AllowPopups" : "9to1.Browse.DenyPopups";
                if (IsActionAvailable(command) != true) return false;
                _ = DispatchAsync(command, null);
                return true;
            default:
                return false;
        }
        Changed(); return true;
    }
    private Guid? _googleLaunchTab;
    private string _googleLaunchStatus = "";
    private static bool IsGoogleAccountPage(BrowseTabSnapshot tab) =>
        tab.EngineState == BrowseEngineState.Ready && tab.Address.WebUri is
            { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, IdnHost: "accounts.google.com" };

    // Start a fresh sign-in on the fixed Google origin. No redirect URI, OAuth
    // query, cookies or private tab state are handed to the external browser.
    private async Task OpenGoogleAccountAsync(object? parameter, CancellationToken token)
    {
        var tab = _snapshot.SelectedTab;
        if (tab.Privacy != BrowserTabPrivacy.Standard || tab.IsLoading || !IsGoogleAccountPage(tab) ||
            !IsCurrentSelectedTabTarget(parameter) ||
            _chrome.ObserveOriginalEngine(tab.Id) is not IBrowseNativeEngineTab engine ||
            engine is not IBrowseOriginalPageCommitSource { CompletedMainFrame: { } completed } ||
            completed.AbsoluteUri != tab.Address.WebUri!.AbsoluteUri ||
            !engine.OriginalNativeView.IsEffectivelyVisible ||
            TopLevel.GetTopLevel(engine.OriginalNativeView) is not Window { IsActive: true } owner) return;
        token.ThrowIfCancellationRequested();
        const string fallback = "Open accounts.google.com in your system browser to sign in. The session stays there.";
        _googleLaunchTab = tab.Id;
        try
        {
            _googleLaunchStatus = await owner.Launcher.LaunchUriAsync(new Uri("https://accounts.google.com/"))
                ? "Continue in your system browser. If it didn’t open, go to accounts.google.com there." : fallback;
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { _googleLaunchStatus = fallback; }
    }

    private static bool IsMeshAppTab(BrowseTabSnapshot tab) =>
        tab.EngineState == BrowseEngineState.NativeApp &&
        tab.Address.Namespace == AppContentNamespace.NativeApp &&
        string.Equals(tab.Address.Authority, "mesh", StringComparison.OrdinalIgnoreCase);

    public bool? IsActionAvailable(string command)
    {
        if (command == OpenSavedBoardLocationCommand)
            return CaptureSavedBoardLocationAction(_snapshot.SelectedTab) is { } action &&
                CanOpenSavedBoardLocationAction(action);
        // Persist each admitted selection through its original task, but let another tab
        // become visible while an earlier selection is waiting on the session store.
        // Other commands and close admission remain blocked until those saves settle.
        if (!_ready || (_busy && (command != "9to1.Browse.SelectTab" || _pendingTabSelections == 0)) ||
            _retiring || _disposed || !_originalActionAvailability(command)) return false;
        if (IsTabContextCommand(command)) return true;
        if (command == "9to1.Browse.ApplyTabName") return CanApplyTabName();
        if (command == "9to1.Browse.CancelTabName") return TabNameOpen || TabGroupMoveOpen;
        if (command == "9to1.Browse.JoinContextGroup") return _tabGroupRows.Any(row => CanJoinContextGroup(row.Target));
        if (command == "9to1.Browse.ToggleContextAgent") return _contextualAgent is not null && CanSearchLocal;
        if (command == "9to1.Browse.CloseContextAgent") return _contextualAgent?.IsOpen == true;
        if (command == "9to1.Browse.ToggleOrganiseConversation") return _organiseConversationView is not null;
        if (command == "9to1.Browse.ToggleTaskEffects") return _taskEffectsView is not null;
        if (command == "9to1.Browse.ToggleBlitz") return _blitzView is not null;
        if (command == "9to1.Browse.ToggleCreate") return _createView is not null;
        if (command == "9to1.Browse.ToggleWork") return _workView is not null;
        if (command == "9to1.Browse.ToggleOutputs") return _outputsView is not null;
        if (command == "9to1.Browse.ToggleExperiments") return _experimentsView is not null;
        if (command == "9to1.Browse.ToggleManage") return _manageView is not null;
        if (command == "9to1.Browse.ToggleDevAgent") return _devAgentView is not null;
        if (command == "9to1.Browse.ToggleActions") return _actionsView is not null;
        if (command == "9to1.Browse.ToggleIntegrations") return _integrationsView is not null;
        var shared = HavenSharedActionAvailable(command);
        if (shared.HasValue) return shared;
        var tab = _snapshot.SelectedTab; var interactive = tab.EngineState == BrowseEngineState.Ready && _chrome.ObserveOriginalEngine(tab.Id) is not null;
        return command switch
        {
            "9to1.Browse.Back" => (interactive && tab.CanGoBack) || IsMeshAppTab(tab),
            "9to1.Browse.Forward" => interactive && tab.CanGoForward,
            "9to1.Browse.SearchHome" or "9to1.Browse.SearchFiles" => CanSearchLocal,
            "9to1.Browse.SearchWeb" => true,
            "9to1.Browse.SearchAsk" => CanAsk && !_askChoosingFile,
            "9to1.Browse.AskPickFiles" or "9to1.Browse.AskReferences" or
                "9to1.Browse.AskAdd" or "9to1.Browse.AskRemove" => IsAsking && !_askChoosingFile,
            "9to1.Browse.Navigate" when IsAsking => CanAsk && !_askChoosingFile && !_submittingQuestion,
            "9to1.Browse.Navigate" or "9to1.Browse.OpenBookmark" or "9to1.Browse.OpenHistory" => tab.EngineState != BrowseEngineState.Crashed,
            "9to1.Browse.Reload" => !tab.Address.IsWeb || interactive,
            "9to1.Browse.OpenFind" => interactive || SearchDraft() != null,
            "9to1.Browse.OpenReplace" => SearchDraft() is { IsReadOnly: false },
            "9to1.Browse.ReplaceMatch" => _findPageOpen && _replaceMode && _find.Length > 0 &&
                SearchDraft() is { IsReadOnly: false },
            "9to1.Browse.FindNext" or "9to1.Browse.FindPrevious" =>
                interactive || _findPageOpen && _find.Length > 0 && SearchDraft() != null,
                "9to1.Browse.ZoomIn" or "9to1.Browse.ZoomOut" or "9to1.Browse.ZoomReset" => interactive,
            "9to1.Browse.DevTools" => _mayInspect?.Invoke(tab) ?? interactive,
            "9to1.Browse.Stop" => interactive && tab.IsLoading,
            "9to1.Browse.BackHistory" => _toolbarLayout.ShowNavigationHistory && interactive && tab.CanGoBack,
            "9to1.Browse.ForwardHistory" => _toolbarLayout.ShowNavigationHistory && interactive && tab.CanGoForward,
            "9to1.Browse.JumpHistory" => _navigationMenu != null && _navigationSteps.Count > 0,
            "9to1.Browse.HardReload" => interactive && _chrome.CanHardReload(tab.Id),
            "9to1.Browse.SaveBookmark" => _bookmarkEdit != null && !string.IsNullOrWhiteSpace(_bookmarkName) &&
                !string.IsNullOrWhiteSpace(_bookmarkFolder) && !_bookmarkName.Any(char.IsControl) && !_bookmarkFolder.Any(char.IsControl),
            "9to1.Browse.DeleteBookmark" => _bookmarkEdit?.Saved != null,
            "9to1.Browse.CloseBesideSelected" => HasClosableBeside(tab.Id, 0),
            "9to1.Browse.Bookmark" => CanShareLocation(tab),
            "9to1.Browse.AllowPopups" or "9to1.Browse.DenyPopups" => tab.Address.IsWeb,
            "9to1.Browse.FirefoxSite" => tab.Address.IsWeb && tab.Privacy == BrowserTabPrivacy.Standard && _chrome.QueryEngineCapability(BrowseEngineKind.Gecko),
            "9to1.Browse.ChromiumSite" => tab.Address.IsWeb && tab.Privacy == BrowserTabPrivacy.Standard && _chrome.QueryEngineCapability(BrowseEngineKind.Chromium),
            "9to1.Browse.ResetSiteEngine" => tab.Address.IsWeb && tab.Privacy == BrowserTabPrivacy.Standard,
            "9to1.Browse.Recover" => tab.EngineState == BrowseEngineState.Crashed,
            "9to1.Browse.OpenGoogleAccount" => interactive && !tab.IsLoading && tab.Privacy == BrowserTabPrivacy.Standard &&
                IsGoogleAccountPage(tab) && _chrome.ObserveOriginalEngine(tab.Id) is IBrowseOriginalPageCommitSource
                    { CompletedMainFrame: { } committed } && committed.AbsoluteUri == tab.Address.WebUri!.AbsoluteUri,
            "9to1.Browse.FirefoxTab" => tab.Address.IsWeb && _chrome.QueryEngineCapability(BrowseEngineKind.Gecko),
            "9to1.Browse.ChromiumTab" => tab.Address.IsWeb && _chrome.QueryEngineCapability(BrowseEngineKind.Chromium),
            "9to1.Browse.ResetTabEngine" => tab.Address.IsWeb && tab.EngineState != BrowseEngineState.AwaitingChoice,
            "9to1.Browse.ChooseFirefox" => NeedsEngineCard(tab) && _chrome.QueryEngineCapability(BrowseEngineKind.Gecko),
            "9to1.Browse.ChooseChromium" => NeedsEngineCard(tab) && _chrome.QueryEngineCapability(BrowseEngineKind.Chromium),
            "9to1.Browse.DefaultFirefox" => tab.NativePage == BrowserNativePage.Settings && _chrome.QueryEngineCapability(BrowseEngineKind.Gecko),
            "9to1.Browse.DefaultChromium" => tab.NativePage == BrowserNativePage.Settings && _chrome.QueryEngineCapability(BrowseEngineKind.Chromium),
            "9to1.Browse.ReopenClosedTab" => _chrome.CanReopenClosedTab,
            "9to1.Browse.RetryPausedTab" => _snapshot.PausedTabs.Count > 0 && _originalActionAvailability("9to1.Browse.ReopenClosedTab"),
            "9to1.Browse.NextTab" or "9to1.Browse.PreviousTab" => _snapshot.Tabs.Count > 1,
            "9to1.Browse.RemoveBookmark" => _snapshot.Bookmarks.Count > 0,
            "9to1.Browse.RemoveHistoryEntry" => _snapshot.History.Count > 0,
            "9to1.Browse.SwitchBookmarks" => IsUtility && _originalActionAvailability("9to1.Browse.OpenBookmarksPage"),
            "9to1.Browse.SwitchHistory" => IsUtility && _originalActionAvailability("9to1.Browse.OpenHistoryPage"),
            "9to1.Browse.SwitchDownloads" => IsUtility && _originalActionAvailability("9to1.Browse.OpenDownloadsPage"),
            "9to1.Browse.SwitchSettings" => IsUtility && _originalActionAvailability("9to1.Browse.OpenSettingsPage"),
            "9to1.Browse.ClearHistory" => tab.NativePage == BrowserNativePage.History && _snapshot.History.Count > 0 && !ReviewingHistory,
            "9to1.Browse.ConfirmClearHistory" or "9to1.Browse.CancelClearHistory" => ReviewingHistory,
            "9to1.Browse.ResetHistoryQuery" => _historyQuery.Length > 0,
            "9to1.Browse.ResetBookmarkQuery" => _bookmarkQuery.Length > 0,
            "9to1.Browse.ToggleTabPinned" => !tab.IsHome,
            "9to1.Browse.MoveTabLeft" => _chrome.CanMoveTab(tab.Id, -1),
            "9to1.Browse.MoveTabRight" => _chrome.CanMoveTab(tab.Id, 1),
            "9to1.Browse.SaveTabPlacement" => _chrome.HasUnsavedTabPlacement,
            "9to1.Browse.ReorderTab" or "9to1.Browse.DropTab" => _ready && !_busy && !_retiring && !_disposed,
            "9to1.Browse.CreateTabGroup" => _chrome.CanCreateTabGroup && !string.IsNullOrWhiteSpace(_groupName),
            "9to1.Browse.UngroupSelectedTab" => _chrome.CanUngroupSelectedTab,
            "9to1.Browse.JoinSelectedTabToGroup" => _chrome.CanManageTabGroups,
            "9to1.Browse.RenameTabGroup" or "9to1.Browse.ToggleTabGroupCollapsed" or "9to1.Browse.DissolveTabGroup" =>
                _chrome.CanManageTabGroups && _tabGroupRows.Length > 0,
            "9to1.Browse.ToggleSplitView" => _chrome.HasSplitView || _toolbarLayout.AllowSplitTabs && _chrome.CanSplitSelectedTab,
            "9to1.Browse.ResizeSplit" or "9to1.Browse.ToggleSplitOrientation" => _chrome.HasSplitView,
            "9to1.Browse.WidenPrimaryPane" => _chrome.CanWidenPrimaryPane,
            "9to1.Browse.NarrowPrimaryPane" => _chrome.CanNarrowPrimaryPane,
            "9to1.Browse.SaveSplitViewLayout" => _chrome.HasUnsavedSplitViewLayout,
            "9to1.Browse.FocusSplitPrimary" or "9to1.Browse.FocusSplitSecondary" or
                "9to1.Browse.SwapSplitPanes" or "9to1.Browse.CloseSplitView" => _chrome.HasSplitView,
            "9to1.Browse.CloseTab" => tab.IsCloseable,
            "9to1.Browse.CloseTabRow" => _snapshot.Tabs.Any(item => item.IsCloseable),
            "9to1.Browse.ShowDownloadInFiles" => _originalDownloadFilesService is not null,
            "9to1.Browse.RegisterDownloadDestination" => _originalDownloadFilesService is not null && _downloadDestinations.Length > 0,
            "9to1.Browse.RetryDownloadRegistration" => CanRetryOriginalDownloadRegistration,
            "9to1.Browse.Downloads" => _snapshot.Downloads.IsSupported,
            "9to1.Browse.ApprovePendingDownload" => _pendingDownloadRows.Any(row => IsCurrentPendingDownloadTarget(row.Target, approving: true)),
            "9to1.Browse.RejectPendingDownload" => _pendingDownloadRows.Any(row => IsCurrentPendingDownloadTarget(row.Target, approving: false)),
            "9to1.Browse.NewTab" or "9to1.Browse.NewPrivateTab" or "9to1.Browse.SelectTab" or
                "9to1.Browse.OpenHistoryPage" or "9to1.Browse.OpenBookmarksPage" or
                "9to1.Browse.OpenDownloadsPage" or "9to1.Browse.OpenSettingsPage" or
                "9to1.Browse.EnableHistory" or "9to1.Browse.DisableHistory" or
                "9to1.Browse.EnableTabRestore" or "9to1.Browse.DisableTabRestore" => true,
            "9to1.Browse.DiscardAddress" => _addressDraft || _addressEditing,
            "9to1.Browse.SiteInformation" => (tab.Address.IsWeb || IsUtility) && !ShowModeSwitcher,
            "9to1.Browse.Home" => IsEmbeddedHost,
            "9to1.Browse.PreviewAction" => ShowPreviewCard,
            "9to1.Browse.OpenLayout" => CanSearchLocal,
            "9to1.Browse.ToggleTools" or "9to1.Browse.ToggleManagePage" or "9to1.Browse.ToggleStoragePanel" or "9to1.Browse.ToggleWorkspaceTools" or "9to1.Browse.ToggleEngineOptions" or "9to1.Browse.ToggleTabLayout" or "9to1.Browse.ToggleSplitOptions" or "9to1.Browse.ToggleTabActions" or "9to1.Browse.ToggleTabSearch" => true,
            "9to1.Browse.CloseTabSearch" => _tabSearchOpen,
            "9to1.Browse.RunPageCommand" => CanRunPageCommand(_pageCommand),
            "9to1.Browse.CloseTools" => _toolsOpen,
            "9to1.Browse.DismissExploreBrief" => CurrentNavigationBrief is not null,
            "9to1.Browse.BackToExplore" => CurrentNavigationBrief is { } brief && CanReturnToBrief(brief),
            "9to1.Browse.ToolbarItem" or "9to1.Browse.ToggleToolbarOverflow" => true,
            "9to1.Browse.ToggleProfileMenu" => true,
            "9to1.Browse.ToggleResourceMonitor" => _profileMenuOpen && _hostContext is IHavenResourceMonitorContext,
            "9to1.Browse.RefreshResourceMonitor" => _monitorOpen && _monitorError is not null,
            "9to1.Browse.ToggleDiagnostics" => MonitorDebug,
            "9to1.Browse.SiteAsk" or "9to1.Browse.SiteAllow" or "9to1.Browse.SiteBlock" =>
                _profileMenuOpen && _toolsOpen && _engineOptionsOpen && tab.Address.IsWeb,
            "9to1.Browse.OpenModels" or "9to1.Browse.OpenSecurity" or
            "9to1.Browse.OpenAppearance" or "9to1.Browse.OpenAllSettings" => CanSearchLocal,
            "9to1.Browse.CloseProfileMenu" => HasOpenTransientMenu,
            "9to1.Browse.OpenManageUsers" or "9to1.Browse.OpenAccountDetails" or "9to1.Browse.OpenMeshSettings" => CanSearchLocal,
            "9to1.Browse.CloseManageUsers" => _manageUsersOpen,
            "9to1.Browse.OpenWebAutomations" => (_hostContext as IHavenProfileDataContext)?.Automations is not null,
            "9to1.Haven.RefreshHostMenus" => _hostContext is IHavenHostMenusContext,
            "9to1.Browse.SignOut" => false,
            _ => false
        };
    }
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess(); token.ThrowIfCancellationRequested();
        if (IsActionAvailable(command) != true) return ValueTask.CompletedTask;
        if (command == OpenSavedBoardLocationCommand &&
            (parameter is not SavedBoardLocationAction savedLocation || !CanOpenSavedBoardLocationAction(savedLocation)))
            return ValueTask.CompletedTask;
        if (_windowMenuOpen) DismissTransientMenus();
        if (HandleDraftFind(command)) return ValueTask.CompletedTask;
        if (command == "9to1.Browse.Bookmark")
        {
            EditBookmark(_snapshot.SelectedTab);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToolbarItem") return RunToolbarItem(parameter, token);
        if (command == "9to1.Browse.ToggleToolbarOverflow")
        {
            ArrangeToolbar();
            var open = (!_toolbarOpen || _activeMenu != null) && _toolbarOverflow.Length > 0;
            DismissTransientMenus();
            _activeMenu = null;
            _toolbarOpen = open;
            Changed();
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.SiteInformation")
        {
            _siteInformation = !_siteInformation;
            Changed();
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.Navigate" && !_addressDraft && !IsAsking &&
            !_snapshot.SelectedTab.Address.IsWeb && !BrowseOmniboxSearchRoute.TryParse(_snapshot.SelectedTab.Address, out _, out _))
        {
            AddressEditRequested?.Invoke();
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.Navigate" && HasAskPicker)
        {
            HandleAskPickerKey(Avalonia.Input.Key.Enter);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.Navigate" && ValidateAddress(_address.Trim()) is { } error)
        {
            _addressError = error;
            Changed();
            AddressEditRequested?.Invoke();
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.CancelTabName") { _tabNameEdit = null; _tabGroupMoveTabId = null; Changed(); return ValueTask.CompletedTask; }
        if (command == "9to1.Browse.JoinContextGroup" && !CanJoinContextGroup(parameter)) return ValueTask.CompletedTask;
        if (IsTabContextCommand(command))
        {
            if (!CanRunTabContext(command, parameter)) return ValueTask.CompletedTask;
            if (command == "9to1.Browse.TabContextBookmark" && parameter is TabSelection target)
            {
                EditBookmark(_snapshot.Tabs.Single(item => item.Id == target.TabId));
                return ValueTask.CompletedTask;
            }
            if (command == "9to1.Browse.TabContextMoveGroup")
            {
                DismissTransientMenus(); _tabGroupMoveTabId = ((TabSelection)parameter!).TabId;
                Changed(); return ValueTask.CompletedTask;
            }
            if (command is "9to1.Browse.TabContextRename" or "9to1.Browse.TabContextCreateGroup" or "9to1.Browse.TabContextRenameGroup")
            { OpenTabNameEditor(command, (TabSelection)parameter!); return ValueTask.CompletedTask; }
        }
        if (command == "9to1.Browse.RunPageCommand" && !CanRunPageCommand(parameter)) return ValueTask.CompletedTask;
        if ((command is "9to1.Browse.BackToExplore" or "9to1.Browse.DismissExploreBrief") &&
            !ReferenceEquals(CurrentNavigationBrief, parameter))
        { _status = "The displayed brief changed. Use its current controls."; Changed(); return ValueTask.CompletedTask; }
        if (command is "9to1.Browse.ToggleResourceMonitor" or "9to1.Browse.RefreshResourceMonitor")
        {
            if (_monitorOpen && command == "9to1.Browse.ToggleResourceMonitor")
            {
                CloseResourceMonitor();
                Changed();
            }
            else OpenResourceMonitor();
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleTabSearch") { ToggleTabSearch(); return ValueTask.CompletedTask; }
        if (command == "9to1.Browse.CloseTabSearch") { CloseTabSearch(restoreFocus: true); return ValueTask.CompletedTask; }
        if (IsAsking && _hostContext is IBrowseAskHost askHost)
        {
            switch (command)
            {
                case "9to1.Browse.AskReferences":
                    if (_showAskChoices) EndReferencePicker();
                    else
                    {
                        _askNotice = null;
                        _mention = askHost.MentionQuery(_address);
                        OfferAskReferences(askHost);
                    }
                    Changed();
                    AddressEditRequested?.Invoke();
                    return ValueTask.CompletedTask;
                case "9to1.Browse.AskPickFiles":
                    lock (_sourceGate) CheckAdmission(_originalOperations);
                    var originalPick = PickAskFilesAsync(askHost, token);
                    lock (_sourceGate) Retain(_originalOperations, originalPick);
                    return new(originalPick);
                case "9to1.Browse.AskAdd":
                    if (parameter is BrowseAskReference candidate) SelectAskReference(candidate);
                    return ValueTask.CompletedTask;
                case "9to1.Browse.AskRemove":
                    if (_askReferences.RemoveAll(entry => ReferenceEquals(entry, parameter)) != 0)
                    {
                        RememberAskDraft();
                        EndReferencePicker();
                        Changed();
                        AddressEditRequested?.Invoke();
                    }
                    return ValueTask.CompletedTask;
            }
        }
        if (command is "9to1.Browse.SearchHome" or "9to1.Browse.SearchFiles" or "9to1.Browse.SearchWeb" or "9to1.Browse.SearchAsk")
        {
            SetAddressMode(command == "9to1.Browse.SearchHome" ? OmniboxMode.Home :
                command == "9to1.Browse.SearchFiles" ? OmniboxMode.Files :
                command == "9to1.Browse.SearchAsk" ? OmniboxMode.Ask : OmniboxMode.Web);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleOrganiseConversation")
        {
            ToggleCompanionDrawer(ref _organiseConversationOpen, _organiseConversationView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleTaskEffects")
        {
            ToggleCompanionDrawer(ref _taskEffectsOpen, _taskEffectsView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleBlitz")
        {
            ToggleCompanionDrawer(ref _blitzOpen, _blitzView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleCreate")
        {
            ToggleCompanionDrawer(ref _createOpen, _createView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleWork")
        {
            ToggleCompanionDrawer(ref _workOpen, _workView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleOutputs")
        {
            ToggleCompanionDrawer(ref _outputsOpen, _outputsView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleExperiments")
        {
            ToggleCompanionDrawer(ref _experimentsOpen, _experimentsView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleManage")
        {
            ToggleCompanionDrawer(ref _manageOpen, _manageView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleDevAgent")
        {
            ToggleCompanionDrawer(ref _devAgentOpen, _devAgentView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleActions")
        {
            ToggleCompanionDrawer(ref _actionsOpen, _actionsView);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Browse.ToggleIntegrations")
        {
            ToggleCompanionDrawer(ref _integrationsOpen, _integrationsView);
            return ValueTask.CompletedTask;
        }
        if (command is "9to1.Browse.ToggleContextAgent" or "9to1.Browse.CloseContextAgent")
        {
            DismissTransientMenus();
            if (command == "9to1.Browse.ToggleContextAgent" && _contextualAgent?.IsOpen != true)
                CloseAllCompanionDrawers();
            lock (_sourceGate) CheckAdmission(_originalOperations);
            var agentStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var agentPrior = LogicalDriver.Value;
            var agentInvocation = new CommandInvocation(this, agentPrior);
            var agentOriginal = RunContextualAgentCommandAsync(agentStart.Task, command, token, agentInvocation);
            agentInvocation.Self = agentOriginal;
            lock (_sourceGate) Retain(_originalOperations, agentOriginal);
            agentStart.SetResult();
            return new(agentOriginal);
        }
        if (IsHavenSharedCommand(command) || command == "9to1.Browse.RunPageCommand")
        {
            DismissTransientMenus();
            // Shared rail opens are genuine retained operations: reserve admission before
            // invoking the gateway and return the real settlement so the workspace's close
            // joins actual show/init/account faults and refusals. The open runs inside the
            // same CommandInvocation/logical-driver guard as ordinary commands, so a
            // reentrant provider callback that asks to close cannot join its own in-flight
            // action.
            lock (_sourceGate) CheckAdmission(_originalOperations);
            var sharedStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sharedPrior = LogicalDriver.Value;
            var sharedInvocation = new CommandInvocation(this, sharedPrior);
            var sharedOriginal = RunSharedOpenAsync(sharedStart.Task, command, parameter, token, sharedInvocation);
            sharedInvocation.Self = sharedOriginal;
            lock (_sourceGate) Retain(_originalOperations, sharedOriginal);
            sharedStart.SetResult();
            return new(sharedOriginal);
        }
        if ((command is "9to1.Browse.SelectTab" or "9to1.Browse.CloseTabRow") && !IsCurrentTabTarget(parameter))
        { _status = "The tab row changed. Select its current row again."; Changed(); return ValueTask.CompletedTask; }
        if (IsTabPlacementCommand(command) && !IsCurrentSelectedTabTarget(parameter))
        { _status = "The selected tab changed. Use its current tab controls."; Changed(); return ValueTask.CompletedTask; }
        if (command == "9to1.Browse.ReorderTab" &&
            (parameter is not TabReorderSelection reorder || !ReferenceEquals(reorder.Owner, this) ||
             !IsCurrentTabTarget(reorder.Source) || !IsCurrentTabTarget(reorder.Target)))
        { _status = "The tab rows changed. Drag their current rows again."; Changed(); return ValueTask.CompletedTask; }
        if (command == "9to1.Browse.DropTab" &&
            (parameter is not TabDropSelection drop || !ReferenceEquals(drop.Owner, this) ||
             !IsCurrentTabTarget(drop.Source) || !IsCurrentTabTarget(drop.Target)))
        { _status = "The tab rows changed. Drag their current rows again."; Changed(); return ValueTask.CompletedTask; }
        if ((command is "9to1.Browse.JoinSelectedTabToGroup" or "9to1.Browse.RenameTabGroup" or
            "9to1.Browse.ToggleTabGroupCollapsed" or "9to1.Browse.DissolveTabGroup") && !IsCurrentGroupTarget(parameter))
        { _status = "The tab group changed. Use its current row controls."; Changed(); return ValueTask.CompletedTask; }
        if (command == "9to1.Browse.CloseTabRow" &&
            !_chrome.State.Tabs.Any(tab => tab.Id == ((TabSelection)parameter!).TabId && tab.IsCloseable))
            return ValueTask.CompletedTask;
        if ((command == "9to1.Browse.OpenBookmark" && !IsCurrentSavedTarget(parameter, SavedEntryKind.Bookmark)) ||
            (command == "9to1.Browse.OpenHistory" && !IsCurrentSavedTarget(parameter, SavedEntryKind.History)))
        { _status = "The saved entry changed. Open its current row again."; Changed(); return ValueTask.CompletedTask; }
        if (command == "9to1.Browse.RemoveBookmark" && !IsCurrentSavedTarget(parameter, SavedEntryKind.Bookmark))
        { _status = "The bookmark changed. Use its current row again."; Changed(); return ValueTask.CompletedTask; }
        if (command == "9to1.Browse.RemoveHistoryEntry" && !IsCurrentSavedTarget(parameter, SavedEntryKind.History))
        { _status = "The history visit changed. Use its current row again."; Changed(); return ValueTask.CompletedTask; }
        if ((command is "9to1.Browse.ApprovePendingDownload" or "9to1.Browse.RejectPendingDownload") &&
            !IsCurrentPendingDownloadTarget(parameter, command == "9to1.Browse.ApprovePendingDownload"))
        { _status = "This pending download changed or expired. Refresh Downloads and review its current row."; Changed(); return ValueTask.CompletedTask; }
        if (!ValidateOriginalDownloadAdmission(command, parameter))
        { _status = "The download or Files folder changed. Select its current row again."; Changed(); return ValueTask.CompletedTask; }
        lock (_sourceGate) CheckAdmission(_originalCommands);
        var closingTab = command switch
        {
            "9to1.Browse.CloseTab" => _snapshot.SelectedTabId,
            "9to1.Browse.CloseTabRow" => ((TabSelection)parameter!).TabId,
            _ => (Guid?)null
        };
        // Capture focus before the command disables controls or retires the originating row.
        var restoreTabFocus = closingTab.HasValue || command == "9to1.Browse.ReopenClosedTab"
            ? CaptureTabTransitionFocus?.Invoke(closingTab) : null;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _busy = true;
        if (command == "9to1.Browse.SelectTab") _pendingTabSelections++;
        var prior = LogicalDriver.Value;
        var invocation = new CommandInvocation(this, prior);
        var original = RunAsync(start.Task, command, parameter, token, invocation, closingTab, restoreTabFocus);
        invocation.Self = original;
        _originalCommand = original;
        lock (_sourceGate) Retain(_originalCommands, original);
        Exception? notificationFailure = null;
        try { Changed(); } catch (Exception failure) { notificationFailure = failure; }
        finally { if (notificationFailure is null) start.SetResult(); else start.SetException(notificationFailure); }
        return new(original);
    }
    private async Task RunAsync(Task start, string command, object? parameter, CancellationToken token,
        CommandInvocation invocation, Guid? closingTab, Action<Guid?>? restoreTabFocus)
    {
        var prior = LogicalDriver.Value; LogicalDriver.Value = invocation;
        var failures = new List<Exception>();
        Guid? tabFocusTarget = null;
        try
        {
            await start; token.ThrowIfCancellationRequested();
            var tabId = _snapshot.SelectedTabId;
            BrowseChromeSnapshot? tabTransition = null;
            string? presentationStatus = null;
            if (command is "9to1.Browse.OpenHistoryPage" or "9to1.Browse.OpenBookmarksPage" or
                "9to1.Browse.OpenDownloadsPage" or "9to1.Browse.OpenSettingsPage" or
                "9to1.Browse.SelectTab" or "9to1.Browse.NewTab" or "9to1.Browse.NewPrivateTab" or
                "9to1.Browse.ReopenClosedTab") _toolsOpen = false;
            switch (command)
            {
                case "9to1.Browse.DismissExploreBrief": DismissNavigationBrief(parameter); break;
                case "9to1.Browse.BackToExplore": presentationStatus = await ReturnToNavigationBriefAsync(parameter, token); break;
                case "9to1.Browse.SwitchBookmarks":
                case "9to1.Browse.SwitchHistory":
                case "9to1.Browse.SwitchDownloads":
                case "9to1.Browse.SwitchSettings":
                    var targetPage = command switch
                    {
                        "9to1.Browse.SwitchBookmarks" => BrowserNativePage.Bookmarks,
                        "9to1.Browse.SwitchHistory" => BrowserNativePage.History,
                        "9to1.Browse.SwitchDownloads" => BrowserNativePage.Downloads,
                        _ => BrowserNativePage.Settings
                    };
                    if (!IsUtility || _chrome.State.SelectedTabId != tabId || targetPage == _snapshot.SelectedTab.NativePage) break;
                    var utility = AppContentAddress.Parse(BrowserNativePages.Address(targetPage).AbsoluteUri);
                    await Operation(() => _chrome.OpenContentAsync(utility, false, tabId, token));
                    _addressDraft = false;
                    if (targetPage == BrowserNativePage.Downloads && _snapshot.Downloads.IsSupported)
                        await Operation(() => _chrome.RefreshDownloadsAsync(token));
                    break;
                case "9to1.Browse.OpenHistoryPage": await Operation(() => _chrome.OpenNativePageAsync(BrowserNativePage.History, token)); _addressDraft = false; break;
                case "9to1.Browse.OpenBookmarksPage": await Operation(() => _chrome.OpenNativePageAsync(BrowserNativePage.Bookmarks, token)); _addressDraft = false; break;
                case "9to1.Browse.OpenDownloadsPage":
                    await Operation(() => _chrome.OpenNativePageAsync(BrowserNativePage.Downloads, token)); _addressDraft = false;
                    if (_snapshot.Downloads.IsSupported) await Operation(() => _chrome.RefreshDownloadsAsync(token)); break;
                case "9to1.Browse.PreviewAction":
                    if (!ShowPreviewCard || _chrome.State.SelectedTabId != tabId) break;
                    if (_snapshot.SelectedTab.NeedsPreviewOptIn)
                        await Operation(() => _chrome.OpenContentAsync(AppContentAddress.Parse("browse://home/apps"), true, tabId, token));
                    else
                        await Operation(() => _chrome.ReloadSelectedAppContentAsync(token));
                    _addressDraft = false;
                    break;
                case "9to1.Browse.Home":
                {
                    var active = _snapshot.SelectedTab;
                    var privateTab = active.Privacy == BrowserTabPrivacy.Private;
                    if (AtNewTab)
                    {
                        _addressDraft = false;
                        _omniboxMode = DefaultAddressMode;
                        EndReferencePicker();
                        if (IsAsking) BeginAsk();
                        AddressEditRequested?.Invoke();
                        break;
                    }
                    if (active.Address.IsWeb)
                    {
                        var startPage = privateTab ? BrowserNativePages.Address(BrowserNativePage.PrivateNewTab).AbsoluteUri
                            : "browse://newtab";
                        await Operation(() => _chrome.OpenContentAsync(AppContentAddress.Parse(startPage), false, tabId, token));
                    }
                    else await Operation(() => _chrome.NewTabAsync(privateTab, token));
                    _addressDraft = false;
                    break;
                }
                case "9to1.Browse.OpenLayout":
                case "9to1.Browse.OpenAccountDetails":
                case "9to1.Browse.OpenMeshSettings":
                case "9to1.Browse.OpenSettingsPage" when CanSearchLocal:
                case "9to1.Browse.OpenModels":
                case "9to1.Browse.OpenSecurity":
                case "9to1.Browse.OpenAppearance":
                case "9to1.Browse.OpenAllSettings":
                    DismissTransientMenus();
                    var settings = command switch
                    {
                        "9to1.Browse.OpenLayout" => "browse://home/settings/settings-layout",
                        "9to1.Browse.OpenAccountDetails" => "browse://home/settings/settings-profile",
                        "9to1.Browse.OpenMeshSettings" => "browse://home/settings/settings-mesh",
                        "9to1.Browse.OpenSettingsPage" => "browse://home/settings/settings-haven-general",
                        "9to1.Browse.OpenModels" => "browse://home/settings/settings-ai",
                        "9to1.Browse.OpenSecurity" => "browse://home/settings/settings-security",
                        "9to1.Browse.OpenAppearance" => "browse://home/settings/appearance",
                        _ => "browse://home/settings/settings-general"
                    };
                    // Refuse missing links before an operation is admitted.
                    // A genuine failure after admission stays on the close ledger.
                    var destination = AppContentAddress.Parse(settings);
                    if (!_chrome.RecognizesLocation(destination))
                    {
                        _addressDraft = true;
                        _addressError = "This Settings page is unavailable. Open Settings from Apps to continue.";
                        break;
                    }
                    await Operation(() => _chrome.OpenContentAsync(destination,
                        openInNewTab: true, cancellationToken: token));
                    _addressDraft = false;
                    break;
                case "9to1.Browse.OpenSettingsPage": await Operation(() => _chrome.OpenNativePageAsync(BrowserNativePage.Settings, token)); _addressDraft = false; break;
                case "9to1.Browse.Navigate" when IsAsking:
                    await SendQuestionAsync(token);
                    break;
                case "9to1.Browse.Navigate": await Operation(() => NavigateOmniboxAsync(token)); _addressDraft = false; break;
                case OpenSavedBoardLocationCommand:
                    presentationStatus = await RunSavedBoardLocationAsync(parameter, token);
                    break;
                case "9to1.Browse.Back":
                    if (IsMeshAppTab(_snapshot.SelectedTab))
                    {
                        var tabs = _snapshot.Tabs;
                        var index = -1;
                        for (var i = 0; i < tabs.Count; i++)
                            if (tabs[i].Id == _snapshot.SelectedTabId) { index = i; break; }
                        var previous = tabs.Count > 1 && index >= 0
                            ? tabs[index > 0 ? index - 1 : index + 1]
                            : null;
                        if (previous is not null)
                            await Operation(() => _chrome.SelectTabAsync(previous.Id, token));
                        else
                            await Operation(() => _chrome.OpenContentAsync(AppContentAddress.Parse("browse://home"), false, tabId, token));
                    }
                    else await Operation(() => _chrome.BackAsync(token));
                    break;
                case "9to1.Browse.Forward": await Operation(() => _chrome.ForwardAsync(token)); break;
                case "9to1.Browse.Reload":
                    await Operation(() => _snapshot.SelectedTab.Address.IsWeb
                        ? _chrome.ReloadAsync(token) : _chrome.ReloadSelectedAppContentAsync(token));
                    break;
                case "9to1.Browse.Stop": await Operation(() => _chrome.StopAsync(token)); break;
                case "9to1.Browse.NewTab": await Operation(() => _chrome.NewTabAsync(false, token)); _addressDraft = false; CloseTabSearch(restoreFocus: false); break;
                case "9to1.Browse.NewPrivateTab": await Operation(() => _chrome.NewTabAsync(true, token)); _addressDraft = false; CloseTabSearch(restoreFocus: false); break;
                case "9to1.Browse.CloseTab":
                    tabTransition = await Operation(() => _chrome.CloseTabAsync(tabId, token));
                    _addressDraft = false; break;
                case "9to1.Browse.CloseTabRow":
                    if (!IsCurrentTabTarget(parameter)) { _status = "The tab row changed before closing; use its current close control."; break; }
                    var closingTarget = (TabSelection)parameter!;
                    if (!_chrome.State.Tabs.Any(tab => tab.Id == closingTarget.TabId && tab.IsCloseable)) break;
                    tabTransition = await Operation(() => _chrome.CloseTabAsync(closingTarget.TabId, token));
                    if (closingTarget.TabId == tabId) _addressDraft = false;
                    break;
                case "9to1.Browse.ReopenClosedTab":
                    tabTransition = await Operation(() => _chrome.ReopenClosedTabAsync(token));
                    _addressDraft = false; break;
                case "9to1.Browse.NextTab":
                case "9to1.Browse.PreviousTab":
                    {
                        var cycleTabs = _chrome.State.Tabs;
                        var currentIndex = -1;
                        for (var tabIndex = 0; tabIndex < cycleTabs.Count; tabIndex++)
                            if (cycleTabs[tabIndex].Id == _chrome.State.SelectedTabId) { currentIndex = tabIndex; break; }
                        if (currentIndex >= 0 && cycleTabs.Count > 1)
                        {
                            var nextIndex = (currentIndex + (command == "9to1.Browse.NextTab" ? 1 : -1) + cycleTabs.Count) % cycleTabs.Count;
                            await Operation(() => _chrome.SelectTabAsync(cycleTabs[nextIndex].Id, token));
                            _addressDraft = false;
                        }
                    }
                    break;
                case "9to1.Browse.ToggleSplitView": await Operation(() => _chrome.ToggleSplitViewAsync(token)); break;
                case "9to1.Browse.ToggleSplitOrientation": await Operation(() => _chrome.ToggleSplitOrientationAsync(token)); break;
                case "9to1.Browse.WidenPrimaryPane": await Operation(() => _chrome.AdjustPrimaryPaneAsync(1, token)); break;
                case "9to1.Browse.ResizeSplit":
                    if (parameter is double ratio && double.IsFinite(ratio) &&
                        ratio is >= WorkspaceLayoutSnapshot.MinimumPaneRatio and <= WorkspaceLayoutSnapshot.MaximumPaneRatio)
                        await Operation(() => _chrome.SetPrimaryPaneRatioAsync(ratio, token));
                    break;
                case "9to1.Browse.NarrowPrimaryPane": await Operation(() => _chrome.AdjustPrimaryPaneAsync(-1, token)); break;
                case "9to1.Browse.SaveSplitViewLayout": await Operation(() => _chrome.SaveSplitViewLayoutAsync(token)); break;
                case "9to1.Browse.FocusSplitPrimary":
                    if (_snapshot.PaneTabIds.Count == 2) await Operation(() => _chrome.FocusSplitPaneAsync(_snapshot.PaneTabIds[0], token));
                    break;
                case "9to1.Browse.FocusSplitSecondary":
                    if (_snapshot.PaneTabIds.Count == 2) await Operation(() => _chrome.FocusSplitPaneAsync(_snapshot.PaneTabIds[1], token));
                    break;
                case "9to1.Browse.SwapSplitPanes": await Operation(() => _chrome.SwapSplitPanesAsync(token)); break;
                case "9to1.Browse.CloseSplitView": await Operation(() => _chrome.CloseSplitViewAsync(token)); break;
                case "9to1.Browse.ToggleTabPinned":
                case "9to1.Browse.MoveTabLeft":
                case "9to1.Browse.MoveTabRight":
                    if (!IsCurrentSelectedTabTarget(parameter)) { _status = "The selected tab changed before arranging it; use its current controls."; break; }
                    var placementTarget = (TabSelection)parameter!;
                    if (command == "9to1.Browse.ToggleTabPinned")
                        await Operation(() => _chrome.SetTabPinnedAsync(placementTarget.TabId, !placementTarget.IsPinned, token));
                    else
                        await Operation(() => _chrome.MoveTabAsync(placementTarget.TabId, command == "9to1.Browse.MoveTabLeft" ? -1 : 1, token));
                    break;
                case "9to1.Browse.SaveTabPlacement": await Operation(() => _chrome.SaveTabPlacementAsync(token)); break;
                case "9to1.Browse.ReorderTab":
                    var reorderTarget = (TabReorderSelection)parameter!;
                    await Operation(() => _chrome.MoveTabRelativeAsync(reorderTarget.Source.TabId, reorderTarget.Target.TabId,
                        reorderTarget.BeforeTarget, token));
                    break;
                case "9to1.Browse.DropTab":
                    if (parameter is not TabDropSelection drop || !ReferenceEquals(drop.Owner, this) ||
                        !IsCurrentTabTarget(drop.Source) || !IsCurrentTabTarget(drop.Target))
                    { _status = "The tab rows changed before the drop completed; use their current rows."; break; }
                    switch (drop.Zone)
                    {
                        case TabDropZone.SwapBefore:
                        case TabDropZone.SwapAfter:
                            await Operation(() => _chrome.SwapTabsAsync(drop.Source.TabId, drop.Target.TabId, token)); break;
                        case TabDropZone.SplitBefore:
                            await Operation(() => _chrome.OpenSplitViewForTabsAsync(drop.Source.TabId, drop.Target.TabId, token)); break;
                        case TabDropZone.SplitAfter:
                            await Operation(() => _chrome.OpenSplitViewForTabsAsync(drop.Target.TabId, drop.Source.TabId, token)); break;
                        case TabDropZone.Group:
                            await Operation(() => _chrome.GroupTabsAsync(drop.Source.TabId, drop.Target.TabId, token: token)); break;
                    }
                    break;
                case "9to1.Browse.CreateTabGroup":
                    await Operation(() => _chrome.CreateTabGroupAsync(_groupName, token)); break;
                case "9to1.Browse.JoinSelectedTabToGroup":
                    await Operation(() => _chrome.MoveSelectedTabToGroupAsync(((TabGroupSelection)parameter!).GroupId, token)); break;
                case "9to1.Browse.RenameTabGroup":
                    await Operation(() => _chrome.RenameTabGroupAsync(((TabGroupSelection)parameter!).GroupId, _groupName, token)); break;
                case "9to1.Browse.ToggleTabGroupCollapsed":
                    var groupTarget = (TabGroupSelection)parameter!;
                    var groupState = _snapshot.Groups.First(group => group.Id == groupTarget.GroupId);
                    await Operation(() => _chrome.SetTabGroupCollapsedAsync(groupTarget.GroupId, !groupState.IsCollapsed, token)); break;
                case "9to1.Browse.DissolveTabGroup":
                    await Operation(() => _chrome.DissolveTabGroupAsync(((TabGroupSelection)parameter!).GroupId, token)); break;
                case "9to1.Browse.UngroupSelectedTab":
                    await Operation(() => _chrome.UngroupSelectedTabAsync(token)); break;
                case "9to1.Browse.SelectTab":
                    if (!IsCurrentTabTarget(parameter)) { _status = "The tab row changed before selection; select its current row again."; break; }
                    var selectedTarget = (TabSelection)parameter!;
                    await Operation(() => _chrome.SelectTabAsync(selectedTarget.TabId, token)); _addressDraft = false;
                    if (_chrome.State.SelectedTabId == selectedTarget.TabId) CloseTabSearch(restoreFocus: false);
                    break;
                case "9to1.Browse.OpenBookmark":
                case "9to1.Browse.OpenHistory":
                    var entryKind = command == "9to1.Browse.OpenBookmark" ? SavedEntryKind.Bookmark : SavedEntryKind.History;
                    if (!IsCurrentSavedTarget(parameter, entryKind)) { _status = "The saved entry changed before navigation; open its current row again."; break; }
                    var entry = (SavedEntrySelection)parameter!;
                    await Operation(() => entryKind == SavedEntryKind.Bookmark ? _chrome.OpenBookmarkAsync(entry.Id, token) : _chrome.OpenHistoryEntryAsync(entry.Id, token));
                    _addressDraft = false; break;
                case "9to1.Browse.ResetTabEngine": await Operation(() => _chrome.ResetSelectedTabEngineAsync(token)); break;
                case "9to1.Browse.RemoveBookmark":
                    if (!IsCurrentSavedTarget(parameter, SavedEntryKind.Bookmark)) { _status = "The bookmark changed before removal; use its current row again."; break; }
                    var removedBookmark = (SavedEntrySelection)parameter!;
                    await Operation(() => _chrome.RemoveBookmarkAsync(removedBookmark.Id, token));
                    break;
                case "9to1.Browse.RemoveHistoryEntry":
                    if (!IsCurrentSavedTarget(parameter, SavedEntryKind.History)) { _status = "The history visit changed before removal; use its current row again."; break; }
                    var removedVisit = (SavedEntrySelection)parameter!;
                    await Operation(() => _chrome.RemoveHistoryEntryAsync(removedVisit.Id, token));
                    break;
                case "9to1.Browse.RetryPausedTab":
                    if (parameter is BrowseChrome.PausedTab pending && _snapshot.PausedTabs.Any(row => ReferenceEquals(row, pending)))
                    {
                        await Operation(() => _chrome.RetryPausedTabAsync(pending.Id, token));
                        _addressDraft = false;
                    }
                    break;
                case "9to1.Browse.ResetHistoryQuery": _reviewHistoryTab = null; _historyQuery = string.Empty; break;
                case "9to1.Browse.ResetBookmarkQuery": _bookmarkQuery = string.Empty; break;
                case "9to1.Browse.ResetSiteEngine": await Operation(() => _chrome.ResetSiteEngineAsync(token)); break;
                case "9to1.Browse.CloseBesideSelected":
                    await Operation(() => _chrome.CloseOtherTabsAsync(tabId, 0, token));
                    break;
                case "9to1.Browse.SaveBookmark":
                case "9to1.Browse.DeleteBookmark":
                    await CommitBookmarkAsync(command == "9to1.Browse.DeleteBookmark", token);
                    break;
                case "9to1.Browse.HardReload": await Operation(() => _chrome.HardReloadAsync(tabId, token)); break;
                case "9to1.Browse.BackHistory":
                case "9to1.Browse.ForwardHistory":
                    await ShowNavigationMenuAsync(command == "9to1.Browse.ForwardHistory", token);
                    break;
                case "9to1.Browse.JumpHistory":
                    if (_navigationMenu is { } menu && menu.TabId == tabId && menu.Address == _snapshot.SelectedTab.Address.Value &&
                        parameter is BrowseHistoryStep step && _navigationSteps.Any(item => ReferenceEquals(item, step)))
                    {
                        DismissTransientMenus();
                        await Operation(() => _chrome.JumpToHistoryAsync(tabId, step, token));
                        _addressDraft = false;
                    }
                    break;
                case "9to1.Browse.ClearHistory": _reviewHistoryTab = tabId; break;
                case "9to1.Browse.CancelClearHistory": _reviewHistoryTab = null; break;
                case "9to1.Browse.ConfirmClearHistory":
                    if (!ReviewingHistory || _chrome.State.SelectedTabId != _reviewHistoryTab) break;
                    _reviewHistoryTab = null;
                    await Operation(() => _chrome.ClearHistoryAsync(token));
                    _historyQuery = string.Empty;
                    break;
                case "9to1.Browse.ShowDownloadInFiles": await ShowOriginalDownloadInFilesAsync(parameter!, token); break;
                case "9to1.Browse.RegisterDownloadDestination": await RegisterOriginalDownloadDestinationAsync(parameter!, token); break;
                case "9to1.Browse.RetryDownloadRegistration": await RetryOriginalDownloadRegistrationAsync(token); break;
                case "9to1.Browse.Downloads": await Operation(() => _chrome.RefreshDownloadsAsync(token)); break;
                case "9to1.Browse.ApprovePendingDownload":
                case "9to1.Browse.RejectPendingDownload":
                    await DecideOriginalPendingDownloadAsync(parameter!, command == "9to1.Browse.ApprovePendingDownload", token); break;
                case "9to1.Browse.OpenFind":
                    DismissTransientMenus();
                    _findPageOpen = true;
                    break;
                case "9to1.Browse.FindNext": await Operation(() => _chrome.FindAsync(_find, false, token)); break;
                case "9to1.Browse.FindPrevious": await Operation(() => _chrome.FindAsync(_find, true, token)); break;
                case "9to1.Browse.ZoomIn": await Operation(() => _chrome.SetZoomAsync(_snapshot.ZoomPercent + 10, token)); break;
                case "9to1.Browse.ZoomOut": await Operation(() => _chrome.SetZoomAsync(_snapshot.ZoomPercent - 10, token)); break;
                case "9to1.Browse.ZoomReset": await Operation(() => _chrome.SetZoomAsync(100, token)); break;
                case "9to1.Browse.AllowPopups": await Operation(() => _chrome.SetPermissionAsync(BrowserSitePermissionKind.WindowManagement, BrowserSitePermissionDecision.Allow, token)); break;
                case "9to1.Browse.DenyPopups": await Operation(() => _chrome.SetPermissionAsync(BrowserSitePermissionKind.WindowManagement, BrowserSitePermissionDecision.Deny, token)); break;
                case "9to1.Browse.Recover": await Operation(() => _chrome.RecoverSelectedTabAsync(token)); break;
                case "9to1.Browse.OpenGoogleAccount": await OpenGoogleAccountAsync(parameter, token); break;
                case "9to1.Browse.FirefoxTab": await Operation(() => _chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Gecko, token)); break;
                case "9to1.Browse.ChromiumTab": await Operation(() => _chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium, token)); break;
                case "9to1.Browse.FirefoxSite": await Operation(() => _chrome.SetSiteEngineAsync(BrowseEngineKind.Gecko, token)); break;
                case "9to1.Browse.ChromiumSite": await Operation(() => _chrome.SetSiteEngineAsync(BrowseEngineKind.Chromium, token)); break;
                case "9to1.Browse.EnableHistory": await Operation(() => _chrome.SetHistoryRecordingAsync(true, token)); break;
                case "9to1.Browse.DisableHistory": await Operation(() => _chrome.SetHistoryRecordingAsync(false, token)); break;
                case "9to1.Browse.EnableTabRestore": await Operation(() => _chrome.SetTabRestoreAsync(true, token)); break;
                case "9to1.Browse.DisableTabRestore": await Operation(() => _chrome.SetTabRestoreAsync(false, token)); break;
                case "9to1.Browse.ChooseFirefox":
                case "9to1.Browse.ChooseChromium":
                    await ChooseEngineAsync(command == "9to1.Browse.ChooseFirefox" ? BrowseEngineKind.Gecko : BrowseEngineKind.Chromium, token);
                    break;
                case "9to1.Browse.DefaultFirefox": await Operation(() => _chrome.SetDefaultEngineAsync(BrowseEngineKind.Gecko, token)); break;
                case "9to1.Browse.DefaultChromium": await Operation(() => _chrome.SetDefaultEngineAsync(BrowseEngineKind.Chromium, token)); break;
                case "9to1.Browse.DevTools":
                    DismissTransientMenus();
                    var originalTools = _inspectDocument is { } inspect
                        ? inspect(tabId, token)
                        : _chrome.ObserveOriginalEngine(tabId)?.OpenDeveloperToolsAsync(token)
                            ?? throw new PlatformNotSupportedException("The original tab engine is unavailable.");
                    lock (_sourceGate) Retain(_originalOperations, originalTools);
                    await originalTools; break;
                case "9to1.Browse.DiscardAddress":
                    _addressEditing = false;
                    if (IsAsking)
                    {
                        _askDrafts.Remove(tabId);
                        _askReferences.Clear();
                        EndReferencePicker();
                        _lastLocation = null;
                        _omniboxMode = OmniboxMode.Home;
                    }
                    _addressDraft = false;
                    break;
                case "9to1.Browse.ToggleTools":
                    CloseResourceMonitor();
                    _workspaceToolsOpen = false;
                    _toolsOpen = !_toolsOpen;
                    if (_toolsOpen) { _managePageOpen = false; _storagePanelOpen = false; }
                    break;
                case "9to1.Browse.ToggleManagePage":
                    CloseResourceMonitor();
                    _workspaceToolsOpen = false;
                    _managePageOpen = !_managePageOpen;
                    if (_managePageOpen) { _toolsOpen = false; _storagePanelOpen = false; }
                    break;
                case "9to1.Browse.ToggleStoragePanel":
                    CloseResourceMonitor();
                    _workspaceToolsOpen = false;
                    _storagePanelOpen = !_storagePanelOpen;
                    if (_storagePanelOpen) { _toolsOpen = false; _managePageOpen = false; }
                    break;
                case "9to1.Browse.ToggleWorkspaceTools":
                    CloseResourceMonitor();
                    _workspaceToolsOpen = !_workspaceToolsOpen;
                    _toolsOpen = _managePageOpen = _storagePanelOpen = false;
                    break;
                case "9to1.Browse.ToggleEngineOptions": _engineOptionsOpen = !_engineOptionsOpen; break;
                case "9to1.Browse.ToggleDiagnostics": _diagnosticsOpen = !_diagnosticsOpen; break;
                case "9to1.Browse.SiteAsk":
                case "9to1.Browse.SiteAllow":
                case "9to1.Browse.SiteBlock":
                    if (parameter is SiteRule rule && _chrome.State.SelectedTabId == rule.Tab &&
                        _chrome.State.SelectedTab.Address.Value == rule.Address &&
                        _chrome.CanSetSitePermission(rule.Kind, _chrome.State.SelectedTab.Engine) &&
                        _chrome.SelectedPermission(rule.Kind) == rule.Decision)
                    {
                        var decision = command switch
                        {
                            "9to1.Browse.SiteAllow" => BrowserSitePermissionDecision.Allow,
                            "9to1.Browse.SiteBlock" => BrowserSitePermissionDecision.Deny,
                            _ => BrowserSitePermissionDecision.Ask
                        };
                        await Operation(() => _chrome.SetPermissionAsync(rule.Kind, decision, token));
                    }
                    break;
                case "9to1.Browse.ToggleTabLayout": _tabLayoutOpen = !_tabLayoutOpen; break;
                case "9to1.Browse.ToggleSplitOptions": _splitOptionsOpen = !_splitOptionsOpen; break;
                case "9to1.Browse.ToggleTabActions": _tabActionsOpen = !_tabActionsOpen; break;
                case "9to1.Browse.CloseTools": _toolsOpen = false; break;
                case "9to1.Browse.ToggleProfileMenu":
                    if (_profileMenuOpen || _manageUsersOpen) DismissTransientMenus();
                    else
                    {
                        DismissTransientMenus();
                        CloseTabSearch(restoreFocus: false);
                        _windowMenuOpen = false;
                        _profileMenuOpen = true;
                    }
                    break;
                case "9to1.Browse.CloseProfileMenu": DismissTransientMenus(); break;
                case "9to1.Browse.OpenManageUsers": CloseTabSearch(restoreFocus: false); _windowMenuOpen = false;
                    CloseResourceMonitor();
                    _manageUsersOpen = true; _profileMenuOpen = false; break;
                case "9to1.Browse.CloseManageUsers": DismissTransientMenus(returnFromSubmenu: true); break;
                case "9to1.Browse.SignOut":
                    _status = "Sign out is managed from Account & user settings.";
                    break;
                default:
                    if (IsTabContextCommand(command) || command is "9to1.Browse.ApplyTabName" or "9to1.Browse.JoinContextGroup")
                        await RunTabContextAsync(command, parameter, token);
                    else throw new ArgumentOutOfRangeException(nameof(command));
                    break;
            }
            if (IsOriginalPublicationCurrent && _chrome.TryCaptureState(out var completed) && completed is not null)
            { ApplySnapshot(completed); _status = presentationStatus ?? _snapshot.Status; }
            if (IsOriginalPublicationCurrent && closingTab is { } kept &&
                tabTransition is { } closed && closed.Tabs.Any(tab => tab.Id == kept && tab.IsCloseable))
                TabCloseDeclined?.Invoke(kept);
            if (restoreTabFocus is not null && tabTransition is { } transition &&
                (closingTab is { } closedId ? transition.Tabs.All(tab => tab.Id != closedId) : transition.SelectedTabId != tabId))
                tabFocusTarget = transition.SelectedTabId;
        }
        catch (Exception failure)
        {
            failures.Add(failure);
            try { if (IsOriginalPublicationCurrent && _chrome.TryCaptureState(out var observed) && observed is not null) ApplySnapshot(observed); } catch (Exception observationFailure) { failures.Add(observationFailure); }
            _status = "Browse retained the original failed operation: " + failure.Message;
        }
        finally
        {
            if (command == "9to1.Browse.SelectTab") _pendingTabSelections--;
            _busy = _pendingTabSelections > 0;
            try
            {
                Changed();
                if (command == "9to1.Browse.Navigate" && failures.Count == 0 && !_addressDraft && IsReady)
                {
                    ObserveAddressFocus(false);
                    AddressCommitted?.Invoke();
                }
            }
            catch (Exception failure) { failures.Add(failure); }
            try
            {
                restoreTabFocus?.Invoke(failures.Count == 0 && IsReady && _snapshot.SelectedTabId == tabFocusTarget
                    ? tabFocusTarget : null);
            }
            catch (Exception failure) { failures.Add(failure); }
            invocation.Active = false; LogicalDriver.Value = prior;
        }
        if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Browse retained operation and observer failures.", failures);
    }
    private async Task<BrowseChromeSnapshot> Operation(Func<Task<BrowseChromeSnapshot>> start)
    {
        lock (_sourceGate) CheckAdmission(_originalOperations);
        var original = start() ?? throw new InvalidOperationException("Browse did not produce its original operation task.");
        lock (_sourceGate) Retain(_originalOperations, original);
        // This is the exact await the current driver performs, so the driver's action task is
        // a genuine propagation source of this operation. Only such a declared edge can join
        // an admission's propagation chain; a source that merely overlapped in time cannot.
        if (LogicalDriver.Value is { } invocation && invocation.Self is { } action)
            _chrome.LinkAdmissionPropagation(action, original);
        return await original;
    }
    private void OnChromeRetirementStarted(object? sender, EventArgs args)
    {
        // Core has accepted the ordinary preflight. Keep publication current
        // until this exact boundary; a rejected attempt never reaches it.
        _retiring = true;
        _originalClose ??= _pendingCloseAttempt;
        _originalChromeClose = _chrome.OriginalClose;
        var original = Dispatcher.UIThread.InvokeAsync(() =>
        {
            _windowControls?.SetCaptionReady(false);
            CloseResourceMonitor();
            EndReferencePicker();
            _askDrafts.Clear();
            _askReferences.Clear();
            _navigationBriefs.Clear();
            ObservePageCommand(); Changed();
        }).GetTask();
        lock (_sourceGate) Retain(_originalUiOperations, original);
    }
    private void OnChromeStateChanged(object? sender, BrowseChromeSnapshot snapshot)
    {
        if (!IsOriginalPublicationCurrent) return;
        ObservePageVisit(snapshot.SelectedTabId);
        lock (_sourceGate) CheckAdmission(_originalNotifications);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = NotifyAsync(start.Task, snapshot);
        lock (_sourceGate) Retain(_originalNotifications, original);
        start.SetResult();
    }
    private async Task NotifyAsync(Task start, BrowseChromeSnapshot snapshot)
    {
        await start.ConfigureAwait(false);
        var originalUi = Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (IsOriginalPublicationCurrent && _chrome.TryCaptureState(out var current) && current is not null) ApplySnapshot(current);
        }).GetTask();
        lock (_sourceGate) Retain(_originalUiOperations, originalUi);
        await originalUi.ConfigureAwait(false);
    }
    private void ApplySnapshot(BrowseChromeSnapshot snapshot)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_retiring || _disposed) return;
        if (_googleLaunchTab != snapshot.SelectedTabId || !IsGoogleAccountPage(snapshot.SelectedTab) ||
            snapshot.SelectedTab.Address != _snapshot.SelectedTab.Address) _googleLaunchTab = null;
        if (_snapshot.SelectedTabId != snapshot.SelectedTabId || _snapshot.SelectedTab.NativePage != snapshot.SelectedTab.NativePage) _find = snapshot.FindQuery;
        var contextChanged = _snapshot.SelectedTabId != snapshot.SelectedTabId ||
            _snapshot.SelectedTab.Address != snapshot.SelectedTab.Address ||
            !string.Equals(_snapshot.SelectedTab.Title, snapshot.SelectedTab.Title, StringComparison.Ordinal);
        if (_snapshot.SelectedTabId != snapshot.SelectedTabId ||
            _snapshot.SelectedTab.Address != snapshot.SelectedTab.Address ||
            _snapshot.SelectedTab.NativePage != snapshot.SelectedTab.NativePage)
        {
            ResetDraftFind();
            if (_findPageOpen || _profileMenuOpen || _manageUsersOpen || _toolbarOpen || _bookmarkEdit != null || _navigationMenu != null) DismissTransientMenus();
        }
        if (snapshot.SelectedTabId != _reviewHistoryTab || snapshot.SelectedTab.NativePage != BrowserNativePage.History ||
            snapshot.History.Count == 0) _reviewHistoryTab = null;
        OnAskTabChanged(snapshot);
        _snapshot = snapshot; RefreshNavigationBriefs(); ObservePageCommand(); IssueCurrentRows(); IssueGroupRows(); IssueSavedEntryRows(); IssuePendingDownloadRows();
        if (!_addressDraft) ApplyOmniboxLocation(snapshot.SelectedTab);
        _status = snapshot.Status; Changed();
        if (contextChanged) NotifyOpenCompanionDrawerContextChanged();
    }
    /// <summary>Resolves the unfocused, readable location for the selected tab. Web addresses keep
    /// their exact canonical text. First-party app/Space/conversation locations show the genuinely
    /// admitted content-session title when one is published; otherwise the canonical address is
    /// retained rather than an invented friendly name or a GUID route leak. The raw writable
    /// Address port is never replaced by this presentation value.</summary>
    private static string ChromeIcon(string name) => $"avares://HavenOS.Apps.Browse.NativeUI/Assets/chrome-{name}.svg";

    private string ResolveAddressDisplay(BrowseTabSnapshot tab)
    {
        if (BrowseOmniboxSearchRoute.TryParse(tab.Address, out var searchText, out _)) return searchText;
        // Web locations keep their exact canonical address text.
        if (tab.Address.IsWeb) return tab.Address.ToString();
        // First-party surface: show the genuinely admitted content-session title when one is
        // published (including a real Spaces session titled "Spaces"). Only when no genuine title
        // exists surface the top-level surface address (scheme://authority) — never the raw route,
        // which can carry opaque GUID segments.
        var title = tab.Title;
        if (!string.IsNullOrWhiteSpace(title) && !AppContentAddress.IsReserved(title)) return title;
        return System.Globalization.CultureInfo.CurrentUICulture.TextInfo.ToTitleCase(tab.Address.Authority);
    }

    /// <summary>Retains the real deferred focus operation with the scene's other UI sources.</summary>
    internal Task FocusFindControlAsync(Action focus)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_sourceGate) CheckAdmission(_originalUiOperations);
        var original = Dispatcher.UIThread.InvokeAsync(() => { if (IsReady) focus(); }).GetTask();
        lock (_sourceGate) Retain(_originalUiOperations, original);
        return original;
    }

    internal bool HasOpenTransientMenu => _findPageOpen || _bookmarkEdit != null || _navigationMenu != null || _toolbarOpen || _siteInformation || _profileMenuOpen || _manageUsersOpen || _tabSearchOpen || _windowMenuOpen || TabNameOpen || TabGroupMoveOpen;

    // Presentation-only dismissal is also available while an original command is busy.
    // It neither cancels that command nor acquires/discards document or account authority.
    internal void DismissTransientMenus(bool returnFromSubmenu = false)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!HasOpenTransientMenu) return;
        _replaceMode = false;
        _replacement = _findFeedback = "";
        _bookmarkEdit = null;
        _navigationMenu = null;
        _navigationSteps = [];
        _toolbarOpen = false;
        _activeMenu = null;
        _groupActions = [];
        _siteInformation = false;
        var backToProfile = returnFromSubmenu && _manageUsersOpen;
        _manageUsersOpen = false; _profileMenuOpen = backToProfile; _windowMenuOpen = false; _tabNameEdit = null; _tabGroupMoveTabId = null;
        CloseResourceMonitor();
        if (!backToProfile) { _toolsOpen = false; _managePageOpen = false; _storagePanelOpen = false; _workspaceToolsOpen = false; _engineOptionsOpen = false; _diagnosticsOpen = false; _findPageOpen = false; _tabLayoutOpen = false; _splitOptionsOpen = false; _tabActionsOpen = false; }
        RestoreFocusAfterTabSearch = returnFromSubmenu && _tabSearchOpen;
        _tabSearchOpen = false;
        Changed();
    }

    private void Changed() => PropertyChanged?.Invoke(this, new(string.Empty));
    private void CheckAdmission(List<Task> sources)
    {
        PruneAdmissionRefusals(sources);
        if (sources.Count >= 128) throw new InvalidOperationException("Browse retains unresolved source failures. Retire this same workspace before continuing.");
    }
    private void Retain(List<Task> sources, Task original)
    {
        // Admission is checked before producing a new source. Always retain a
        // source that already exists, including a source produced reentrantly.
        PruneAdmissionRefusals(sources);
        sources.Add(original);
    }
    /// <summary>A native admission this chrome's own composition owner proved it had not
    /// registered created no session, owner or view here, so it must not permanently
    /// retain a workspace source or consume unresolved-source capacity. The exact refusal
    /// stays failed and inspectable in the chrome's admission ledger; the chrome withdraws
    /// only that retirement obligation, so a mixed or unwitnessed graph is retained. This
    /// only ever applies to a source whose own await lineage reaches the refused
    /// admission, never to a source that merely happened to be pending at the witness.</summary>
    private void PruneAdmissionRefusals(List<Task> sources)
    {
        for (var index = sources.Count - 1; index >= 0; index--)
            if (sources[index].IsCompletedSuccessfully || _chrome.TryRetireAdmissionSource(sources[index]))
            {
                var retired = sources[index];
                sources.RemoveAt(index);
                // This action source is no longer retained, so its declared await
                // lineage is withdrawn with it.
                _chrome.UnlinkAdmissionPropagation(retired);
            }
    }
    public bool CanAdmitClose()
    {
        Dispatcher.UIThread.VerifyAccess(); DemandOriginalFilesExternalJoin();
        // Accepted retirement owns the original close graph already. A later
        // host-window close must rejoin it without observing disposed engines.
        if (_disposed || _chrome.OriginalClose is not null) return true;
        if (_busy) { _status = "Wait for the current original browser action before closing."; Changed(); return false; }
        foreach (var tab in _snapshot.Tabs)
            if (_chrome.ObserveOriginalEngine(tab.Id) is IBrowseNativeEngineTab native && !native.CanRetireOriginalView)
            { _status = "Complete or cancel the current page download through Browser approval before closing its engine."; Changed(); return false; }
        return true;
    }
    /// <summary>Checks original callback ownership without changing publication, status or close admission.</summary>
    public void DemandExternalOriginalRetirementJoin()
    {
        Dispatcher.UIThread.VerifyAccess();
        DemandOriginalFilesExternalJoin();
        _chrome.DemandExternalOriginalRetirementJoin();
    }

    public ValueTask DisposeAsync()
    {
        DemandExternalOriginalRetirementJoin();
        if (OriginalClose is { } accepted) return new(accepted);
        if (_pendingCloseAttempt is not null) return new(_pendingCloseAttempt);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingCloseAttempt = CloseAsync(start.Task); _closeAttempts.Add(_pendingCloseAttempt);
        start.SetResult(); return new(_pendingCloseAttempt);
    }
    private async Task CloseAsync(Task start)
    {
        await start; var failures = new List<Exception>();
        async Task Join(Task original)
        {
            try { await original; }
            catch (Exception failure)
            {
                // The chrome classifies the source's COMPLETE original graph, never only
                // the first fault this await happened to expose.
                if (_chrome.TryRetireAdmissionSource(original)) return;
                // Retain every sibling cause, not just the exposed one.
                foreach (var cause in original.Exception is { } group
                    ? (IEnumerable<Exception>)group.InnerExceptions : new[] { failure })
                    if (!failures.Any(existing => ReferenceEquals(existing, cause))) failures.Add(cause);
            }
        }
        try
        {
            // Core first resolves unsaved work while this host is still current,
            // then cancels/closes actual owners before joining their initialization.
            var attempt = _chrome.DisposeAsync().AsTask();
            try { await attempt; }
            catch (Exception failure)
            {
                if (_chrome.OriginalClose is null) throw; // Veto: keep commands and publication alive.
                failures.Add(failure);
            }
        }
        finally
        {
            if (_chrome.OriginalClose is null) _pendingCloseAttempt = null;
            else
            {
                _originalClose ??= _pendingCloseAttempt; _retiring = true;
                _originalChromeClose = _chrome.OriginalClose;
            }
        }
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        while (true)
        {
            Task[] admitted;
            lock (_sourceGate) admitted = _originalCommands.Concat(_originalOperations).Concat(_originalNotifications)
                .Concat(_originalUiOperations).Where(source => !joined.Contains(source)).Distinct().ToArray();
            if (admitted.Length == 0) break;
            foreach (var source in admitted) { joined.Add(source); await Join(source); }
        }
        if (failures.Count != 0) throw new AggregateException("Browse retained its same source or engine retirement failure.", failures);
        _chrome.StateChanged -= OnChromeStateChanged;
        _chrome.RetirementStarted -= OnChromeRetirementStarted;
        if (_contextualAgent is not null) _contextualAgent.Changed -= OnContextualAgentChanged;
        foreach (var detach in _companionDetachments) detach();
        _companionDetachments.Clear();
        if (_windowControls is not null)
        {
            _windowControls.StateChanged -= OnWindowControlsChanged;
            _windowControls.SetCaptionReady(false);
        }
        _disposed = true;
    }
    private sealed record TabSelection(BrowseNativeWorkspace Owner, Guid TabId, long Epoch, bool IsPinned, string PlacementStamp);
    private sealed record TabReorderSelection(BrowseNativeWorkspace Owner, TabSelection Source, TabSelection Target, bool BeforeTarget);
    private sealed record TabDropSelection(BrowseNativeWorkspace Owner, TabSelection Source, TabSelection Target, TabDropZone Zone);
    private sealed record TabGroupSelection(BrowseNativeWorkspace Owner, Guid GroupId, long Epoch);
    public sealed record TabGroupRow(object Target, string Key, string Name, string Summary, bool IsCollapsed, bool CanJoinSelected);
    private void IssueCurrentRows()
    {
        var actualRows = _snapshot.Tabs.Select(tab =>
            {
                var selected = tab.Id == _snapshot.SelectedTabId;
                var appearance = TabAppearance(selected);
                // Group/pin membership belongs to the tooltip and the group manager, not the
                // pill label: owner-corrected tabs show one clean "New group · Home"-free title.
                var membership = new List<string>(2);
                if (tab.GroupName.Length > 0) membership.Add(tab.GroupName);
                if (tab.IsPinned) membership.Add("Pinned");
                return (Id: tab.Id, Key: tab.Id.ToString("D"),
                    Label: tab.Title + (tab.Privacy == BrowserTabPrivacy.Private ? " · Private" : string.Empty),
                    Description: string.Join(" · ", new[] { tab.Title, tab.Address.IsWeb
                        ? (tab.Engine == BrowseEngineKind.Chromium ? "Chromium" : "Firefox")
                        : AppLocationLabel(tab.Address) }.Concat(membership).Distinct(StringComparer.OrdinalIgnoreCase)),
                    IconSource: _tabIconSource?.Invoke(tab.Address),
                    SearchDestination: ResolveAddressDisplay(tab),
                    SearchDetail: "This window" + (membership.Count > 0 ? " · " + string.Join(" · ", membership) : string.Empty) +
                        (tab.IsGroupCollapsed ? " · Collapsed group" : string.Empty) +
                        (tab.IsLoading ? " · Loading" : tab.EngineState == BrowseEngineState.Crashed ? " · Renderer stopped" : string.Empty),
                    Visible: !tab.IsGroupCollapsed || selected || _snapshot.PaneTabIds.Contains(tab.Id),
                    Address: tab.Address.ToString(), Selected: selected, CanClose: tab.IsCloseable && !tab.IsPinned, Pinned: tab.IsPinned,
                    Background: appearance.Background, Foreground: appearance.Foreground,
                    CloseForeground: appearance.CloseForeground);
            }).ToArray();
        if (_allTabRows.Length == actualRows.Length && _allTabRows.Zip(actualRows).All(pair =>
            pair.First.Key == pair.Second.Key && pair.First.Label == pair.Second.Label &&
            pair.First.Description == pair.Second.Description && pair.First.Address == pair.Second.Address && pair.First.Selected == pair.Second.Selected &&
            pair.First.CanClose == pair.Second.CanClose && pair.First.IconSource == pair.Second.IconSource &&
            pair.First.SearchDestination == pair.Second.SearchDestination && pair.First.SearchDetail == pair.Second.SearchDetail &&
            pair.First.VisibleInStrip == pair.Second.Visible && pair.First.BackgroundColor == pair.Second.Background &&
            pair.First.ForegroundColor == pair.Second.Foreground && pair.First.CloseForegroundColor == pair.Second.CloseForeground))
        { IssueTabStripGroups(); return; }
        var epoch = checked(++_rowEpoch);
        var placementStamp = TabPlacementStamp(_snapshot);
        _allTabRows = actualRows.Select(row => new TabRow(
            new TabSelection(this, row.Id, epoch, row.Pinned, placementStamp), row.Key, row.Label, row.Selected)
        {
            Description = row.Description, Address = row.Address, CanClose = row.CanClose, IconSource = row.IconSource,
            SearchDestination = row.SearchDestination, SearchDetail = row.SearchDetail, VisibleInStrip = row.Visible,
            BackgroundColor = row.Background, ForegroundColor = row.Foreground,
            CloseForegroundColor = row.CloseForeground
        }).ToArray();
        _tabRows = _allTabRows.Where(row => row.VisibleInStrip).ToArray();
        IssueTabStripGroups();
        IssueTabSearchRows();
    }
    private void IssueGroupRows()
    {
        var actual = _snapshot.Groups.Where(group => group.OrderedTabIds.Count > 0)
            .Select(group => (group.Id, group.Name, group.IsCollapsed, Count: group.OrderedTabIds.Count)).ToArray();
        var epoch = checked(++_groupRowEpoch);
        _tabGroupRows = actual.Select(group => new TabGroupRow(
            new TabGroupSelection(this, group.Id, epoch), group.Id.ToString("D"), group.Name,
            group.Count + (group.Count == 1 ? " tab" : " tabs") + (group.IsCollapsed ? " · collapsed" : string.Empty),
            group.IsCollapsed, _chrome.CanMoveSelectedTabToGroup(group.Id))).ToArray();
    }
    private bool IsCurrentTabTarget(object? parameter) => parameter is TabSelection target &&
        ReferenceEquals(target.Owner, this) && target.Epoch == _rowEpoch &&
        _allTabRows.Any(row => ReferenceEquals(row.Target, target)) && _chrome.State.Tabs.Any(tab => tab.Id == target.TabId);
    private bool IsCurrentGroupTarget(object? parameter) => parameter is TabGroupSelection target &&
        ReferenceEquals(target.Owner, this) && target.Epoch == _groupRowEpoch &&
        _tabGroupRows.Any(row => ReferenceEquals(row.Target, target)) && _chrome.State.Groups.Any(group => group.Id == target.GroupId);
    public bool TryGetCurrentTabRow(int index, out TabRow? row)
    {
        Dispatcher.UIThread.VerifyAccess();
        row = (uint)index < (uint)_tabRows.Length ? _tabRows[index] : null;
        return row is not null && IsCurrentTabTarget(row.Target);
    }
    public bool TryGetCurrentTabRow(string stableKey, out TabRow? row)
    {
        Dispatcher.UIThread.VerifyAccess();
        row = _tabRows.FirstOrDefault(item => StringComparer.Ordinal.Equals(item.Key, stableKey));
        return row is not null && IsCurrentTabTarget(row.Target);
    }
    public bool IsCurrentTabRow(TabRow row)
    {
        Dispatcher.UIThread.VerifyAccess();
        return _tabRows.Any(item => ReferenceEquals(item, row)) && IsCurrentTabTarget(row.Target);
    }
    public ValueTask ReorderTabRowsAsync(TabRow source, TabRow target, bool beforeTarget, CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (ReferenceEquals(source, target) || !_tabRows.Any(row => ReferenceEquals(row, source)) ||
            !_tabRows.Any(row => ReferenceEquals(row, target))) return ValueTask.CompletedTask;
        var sourceId = ((TabSelection)source.Target).TabId;
        var targetId = ((TabSelection)target.Target).TabId;
        if (!_chrome.CanMoveTabRelative(sourceId, targetId))
        { _status = "Tabs can be reordered only within the same privacy, profile, and pinned section."; Changed(); return ValueTask.CompletedTask; }
        return DispatchAsync("9to1.Browse.ReorderTab",
            new TabReorderSelection(this, (TabSelection)source.Target, (TabSelection)target.Target, beforeTarget), token);
    }
    public bool CanDropTabRows(TabRow source, TabRow target, TabDropZone zone)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (ReferenceEquals(source, target) || !_tabRows.Any(row => ReferenceEquals(row, source)) ||
            !_tabRows.Any(row => ReferenceEquals(row, target)) || source.Target is not TabSelection sourceTarget ||
            target.Target is not TabSelection targetTarget || !IsCurrentTabTarget(sourceTarget) || !IsCurrentTabTarget(targetTarget)) return false;
        return zone switch
        {
            TabDropZone.SwapBefore or TabDropZone.SwapAfter => _chrome.CanSwapTabs(sourceTarget.TabId, targetTarget.TabId),
            TabDropZone.SplitBefore => _toolbarLayout.AllowSplitTabs && _chrome.CanOpenSplitViewForTabs(sourceTarget.TabId, targetTarget.TabId),
            TabDropZone.SplitAfter => _toolbarLayout.AllowSplitTabs && _chrome.CanOpenSplitViewForTabs(targetTarget.TabId, sourceTarget.TabId),
            TabDropZone.Group => _chrome.CanGroupTabs(sourceTarget.TabId, targetTarget.TabId),
            _ => false
        };
    }
    public void SetTabDropIndicator(TabRow? target, TabDropZone zone)
    {
        Dispatcher.UIThread.VerifyAccess();
        var current = target is not null && _tabRows.Any(row => ReferenceEquals(row, target)) && IsCurrentTabTarget(target.Target)
            ? target : null;
        // Each issued row publishes its own drop bindings. A workspace-wide
        // refresh would replay every tab and remount pane layout on pointer moves.
        foreach (var row in _tabRows)
            row.SetDropZone(ReferenceEquals(row, current) ? zone : TabDropZone.None);
    }
    public ValueTask ApplyTabDropAsync(TabRow source, TabRow target, TabDropZone zone, CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess(); token.ThrowIfCancellationRequested();
        if (!CanDropTabRows(source, target, zone) || source.Target is not TabSelection sourceTarget ||
            target.Target is not TabSelection targetTarget)
        { _status = "That drop is unavailable for these current tabs."; Changed(); return ValueTask.CompletedTask; }
        return DispatchAsync("9to1.Browse.DropTab", new TabDropSelection(this, sourceTarget, targetTarget, zone), token);
    }
    private static bool IsTabPlacementCommand(string command) => command is
        "9to1.Browse.ToggleTabPinned" or "9to1.Browse.MoveTabLeft" or "9to1.Browse.MoveTabRight";
    private static string TabPlacementStamp(BrowseChromeSnapshot snapshot) => string.Join(";", snapshot.Tabs.Select(tab =>
        tab.Id.ToString("N") + (tab.IsPinned ? ":p" : ":u") + (tab.IsHome ? ":h" : string.Empty)));
    private bool IsCurrentSelectedTabTarget(object? parameter)
    {
        if (!IsCurrentTabTarget(parameter) || parameter is not TabSelection target) return false;
        var actual = _chrome.State;
        return actual.SelectedTabId == target.TabId && string.Equals(target.PlacementStamp, TabPlacementStamp(actual), StringComparison.Ordinal);
    }
    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (TryGetToolbarItem(item, path, out value)) return true;
        if (AskItemValue(item, path, out value)) return true;
        if (TryGetDownloadDestinationItem(item, path, out value)) return true;
        if (TryGetPendingDownloadItem(item, path, out value)) return true;
        value = null;
        if (item is SiteRule rule)
            value = path switch
            {
                "Key" => rule.Kind.ToString(), "Target" => rule, "Name" => rule.Name,
                "Ask" => rule.Decision == BrowserSitePermissionDecision.Ask,
                "Allow" => rule.Decision == BrowserSitePermissionDecision.Allow,
                "Block" => rule.Decision == BrowserSitePermissionDecision.Deny,
                _ => null
            };
        else if (item is BrowseHistoryStep step)
            value = path switch
            {
                "Key" => step.EntryId.ToString(CultureInfo.InvariantCulture),
                "Title" => string.IsNullOrWhiteSpace(step.Title) ? step.Address : step.Title,
                "Address" => step.Address, "Target" => step, _ => null
            };
        else if (item is MemoryRow memory)
            value = path switch
            {
                "Key" => memory.Key, "Name" => memory.Name, "Label" => memory.Label,
                "Used" => memory.Used, "Total" => memory.Total, "Description" => memory.Description,
                _ => null
            };
        else if (item is BrowseChrome.PausedTab paused && _snapshot.PausedTabs.Any(row => ReferenceEquals(row, paused)))
            value = path switch { "Key" => paused.Id.ToString("D"), "Target" => paused, "Title" => paused.Title,
                "Label" => "Retry " + paused.Title, _ => null };
        else if (item is TabStripGroup strip && _tabStripGroups.Any(current => ReferenceEquals(current, strip)))
            value = path switch { "Key" => strip.Key, "Tabs" => strip.Tabs, "Background" => strip.Background,
                "Description" => strip.Description, "Padding" => strip.IsSplit ? "2 0" : "0", _ => null };
        else if (item is TabGroupRow group && _tabGroupRows.Any(current => ReferenceEquals(current, group)))
            value = path switch { "Key" => group.Key, "Name" => group.Name, "Summary" => group.Summary,
                "Target" => group.Target, "IsCollapsed" => group.IsCollapsed, "CanJoinSelected" => group.CanJoinSelected,
                "CanJoinContext" => !_busy && CanJoinContextGroup(group.Target),
                "CollapseLabel" => group.IsCollapsed ? "Expand " + group.Name : "Collapse " + group.Name, _ => null };
        else if (item is TabRow row && _allTabRows.Any(current => ReferenceEquals(current, row)))
            value = path switch { "Key" => row.Key, "Label" => row.Label, "Target" => row.Target, "Selected" => row.Selected,
                "IconSource" => row.IconSource, "HasIcon" => row.IconSource is not null,
                "HasStripIcon" => row.IconSource is not null && !CompactStrip,
                "TitleRole" => row.Selected ? "SelectedNavigation" : "Navigation",
                "Description" => row.Description, "SearchDestination" => row.SearchDestination, "SearchDetail" => row.SearchDetail,
                "CanClose" => row.CanClose, "CloseLabel" => "Close " + row.Label,
                "Background" => row.Background, "Foreground" => row.Foreground,
                "CloseForeground" => row.CloseForeground, "DropSwapBefore" => row.DropSwapBefore,
                "DropSwapAfter" => row.DropSwapAfter, "DropInvalid" => row.DropInvalid,
                "DropSplitBefore" => row.DropSplitBefore, "DropGroup" => row.DropGroup,
                "DropSplitAfter" => row.DropSplitAfter, "DropBrush" => row.DropBrush,
                "DropEdgeBrush" => row.DropEdgeBrush, "DropInvalidBrush" => row.DropInvalidBrush, _ => TabContextValue(row, path) };
        else if (item is SavedEntryRow saved && _bookmarkRows.Concat(_historyRows).Concat(_downloadRows).Any(current => ReferenceEquals(current, saved)))
            value = path switch { "Key" => saved.Key, "Label" => saved.Label, "Detail" => saved.Detail, "Target" => saved.Target,
                "Icon" => saved.Icon,
                "OpenLabel" => saved.Label + " · " + saved.Detail,
                "RemoveLabel" => saved.Target is SavedEntrySelection { Kind: SavedEntryKind.History }
                    ? "Remove history visit " + saved.Label + " · " + saved.Detail
                    : "Remove bookmark " + saved.Label, _ => null };
        return value is not null;
    }
    private enum SavedEntryKind { Bookmark, History, Download }
    private sealed record SavedEntrySelection(BrowseNativeWorkspace Owner, SavedEntryKind Kind, Guid Id, long Epoch);
    private static string CountLabel(int shown, int total, string singular) =>
        (shown == total ? $"{total:N0}" : $"{shown:N0} of {total:N0}") + $" {singular}{(total == 1 ? "" : "s")}";

    private void IssueSavedEntryRows()
    {
        var filter = _bookmarkQuery.Trim();
        var bookmarks = _snapshot.Bookmarks.Select(entry =>
        {
            var app = entry.AppProfileId is null ? null : AppContentAddress.Parse(entry.Address);
            var detail = app is null ? entry.Address : AppLocationLabel(app);
            var icon = app is null ? ChromeIcon("web") : _tabIconSource?.Invoke(app) ?? ChromeIcon("apps");
            return (entry.Id, Label: entry.Title, Detail: detail, Icon: icon);
        }).Where(entry => filter.Length == 0 || entry.Label.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            entry.Detail.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        var query = _historyQuery.Trim();
        var history = _snapshot.History.Where(entry => query.Length == 0 ||
                entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Address.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(entry => (entry.Id, Label: entry.Title,
                Detail: entry.VisitedAt.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture) + " · " + entry.Address, Icon: ChromeIcon("web"))).ToArray();
        var downloads = _snapshot.Downloads.Items.Select(entry => (entry.Id, Label: entry.FileName,
            Detail: entry.SizeBytes.ToString("N0", CultureInfo.CurrentCulture) + " bytes · " + entry.Address, Icon: ChromeIcon("download"))).ToArray();
        static bool Same(SavedEntryRow[] rows, (Guid Id, string Label, string Detail, string Icon)[] actual) =>
            rows.Length == actual.Length && rows.Zip(actual).All(pair => pair.First.Key == pair.Second.Id.ToString("D") &&
                pair.First.Label == pair.Second.Label && pair.First.Detail == pair.Second.Detail && pair.First.Icon == pair.Second.Icon);
        if (Same(_bookmarkRows, bookmarks) && Same(_historyRows, history) && Same(_downloadRows, downloads)) return;
        var epoch = checked(++_savedEpoch);
        SavedEntryRow[] Issue((Guid Id, string Label, string Detail, string Icon)[] actual, SavedEntryKind kind) => actual
            .Select(entry => new SavedEntryRow(new SavedEntrySelection(this, kind, entry.Id, epoch), entry.Id.ToString("D"), entry.Label, entry.Detail)
                { Icon = entry.Icon }).ToArray();
        _bookmarkRows = Issue(bookmarks, SavedEntryKind.Bookmark); _historyRows = Issue(history, SavedEntryKind.History);
        _downloadRows = Issue(downloads, SavedEntryKind.Download);
    }
    private bool IsCurrentSavedTarget(object? parameter, SavedEntryKind expectedKind)
    {
        if (parameter is not SavedEntrySelection target || !ReferenceEquals(target.Owner, this) || target.Kind != expectedKind || target.Epoch != _savedEpoch) return false;
        var rows = expectedKind == SavedEntryKind.Bookmark ? _bookmarkRows : expectedKind == SavedEntryKind.History ? _historyRows : _downloadRows;
        if (!rows.Any(row => ReferenceEquals(row.Target, target))) return false;
        var actual = _chrome.State;
        return expectedKind switch
        {
            SavedEntryKind.Bookmark => actual.Bookmarks.Count(entry => entry.Id == target.Id) == 1,
            SavedEntryKind.History => actual.History.Count(entry => entry.Id == target.Id) == 1,
            SavedEntryKind.Download => actual.Downloads.Items.Count(entry => entry.Id == target.Id) == 1,
            _ => false
        };
    }
    public sealed record SavedEntryRow(object Target, string Key, string Label, string Detail)
    {
        public string Icon { get; init; } = ChromeIcon("page");
    }

    public sealed record UsageWindowRow(string Key, string Label, double UsedUnits, double LimitUnits);
    public bool TrySetItemValue(object item, string path, object? value) => false;
    internal bool IsEmbeddedHost => _hostContext?.IsEmbedded == true;

    // Fit one more full title before engaging the shared overflow gutters.
    // Reserve caption, logo and new-tab space, then leave the close target intact.
    private double StripSlot => Math.Floor((_searchViewportWidth - 300) / Math.Max(1, _tabRows.Length));
    private bool CompactStrip => StripSlot < 120;

    internal void SetHostChromeWidth(double width)
    {
        var wide = width > 650;
        var extras = width > 420;
        var mounted = width > 0;
        var pageCommandFits = width >= 800;
        if (_wideHostChrome == wide && _headerExtrasVisible == extras && _toolbarMounted == mounted && _pageCommandFits == pageCommandFits) return;
        _wideHostChrome = wide;
        _headerExtrasVisible = extras;
        _toolbarMounted = mounted;
        _pageCommandFits = pageCommandFits;
        ObservePageCommand();
        Changed();
    }

    internal void SetHostTabColours(Color chrome, Color text, Color secondary, bool highContrast, Color? selected = null, Color? shade = null, Color? selectedInk = null)
    {
        var channel = (byte)Math.Max(230, (text.R + text.G + text.B) / 3);
        var neutral = Color.FromRgb(channel, channel, channel);
        var surface = highContrast ? CuiContrast.EnsureForegroundContrast(neutral, chrome, 3) : Color.Parse("#F2F3F5");
        var ink = highContrast
            ? (CuiContrast.Ratio(Colors.Black, surface) >= 7 ? Colors.Black : Colors.White)
            : Color.Parse("#18202D");
        if (highContrast) surface = CuiContrast.EnsureForegroundContrast(surface, ink, 7);
        if (!highContrast && selected is { } active)
        {
            surface = active;
            ink = CuiContrast.EnsureForegroundContrast(selectedInk ?? text, surface, 4.5);
        }
        var colours = (text, secondary, surface, ink, highContrast ? Colors.Transparent : shade ?? Colors.Transparent);
        if (_hostTabColours == colours) return;
        _hostTabColours = colours;
        IssueCurrentRows();
        Changed();
    }

    private (Color Background, Color Foreground, Color CloseForeground) TabAppearance(bool selected)
    {
        if (_hostTabColours is { } host)
            return selected ? (host.SelectedSurface, host.SelectedText, host.SelectedText) :
                (host.InactiveSurface, host.Text, host.SecondaryText);
        var appearance = Application.Current?.ActualThemeVariant == ThemeVariant.Dark ||
            Application.Current?.RequestedThemeVariant == ThemeVariant.Dark ? CuiAppearance.SuperDark : CuiAppearance.SuperBright;
        var palette = CuiSurfacePaletteCatalog.For("Browse", appearance, CuiSurfacePaletteCatalog.ActiveTheme);
        if (!selected) return (Colors.Transparent, palette.Text, palette.TextSoft);
        if (!CuiSurfacePaletteCatalog.OverrideAccent || CuiSurfacePaletteCatalog.AccentOverride is null)
            return (Color.Parse("#FFF2F2F2"), Colors.Black, Colors.Black);
        return (palette.Accent, palette.AccentInk, palette.AccentInk);
    }
    private static Color TabDropAccentColor()
    {
        var appearance = Application.Current?.ActualThemeVariant == ThemeVariant.Dark ||
            Application.Current?.RequestedThemeVariant == ThemeVariant.Dark ? CuiAppearance.SuperDark : CuiAppearance.SuperBright;
        return CuiSurfacePaletteCatalog.For("Browse", appearance, CuiSurfacePaletteCatalog.ActiveTheme).Accent;
    }

    public sealed record TabRow(object Target, string Key, string Label, bool Selected) : INotifyPropertyChanged
    {
        private TabDropZone _dropZone;
        public event PropertyChangedEventHandler? PropertyChanged;
        public TabDropZone DropZone => _dropZone;
        public bool DropSwapBefore => _dropZone == TabDropZone.SwapBefore;
        public bool DropSwapAfter => _dropZone == TabDropZone.SwapAfter;
        public bool DropInvalid => _dropZone == TabDropZone.Invalid;
        public bool DropSplitBefore => _dropZone == TabDropZone.SplitBefore;
        public bool DropGroup => _dropZone == TabDropZone.Group;
        public bool DropSplitAfter => _dropZone == TabDropZone.SplitAfter;
        public IBrush DropBrush
        {
            get
            {
                var accent = _dropZone == TabDropZone.Invalid ? Color.Parse("#FFDC2626") : TabDropAccentColor();
                return new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops = new GradientStops
                    {
                        new(Color.FromArgb(36, accent.R, accent.G, accent.B), 0),
                        new(Color.FromArgb(150, accent.R, accent.G, accent.B), .5),
                        new(Color.FromArgb(36, accent.R, accent.G, accent.B), 1)
                    }
                };
            }
        }
        public IBrush DropEdgeBrush => new SolidColorBrush(TabDropAccentColor());
        public IBrush DropInvalidBrush => new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new(Color.Parse("#22DC2626"), 0), new(Color.Parse("#77DC2626"), .5), new(Color.Parse("#22DC2626"), 1)
            }
        };
        internal bool SetDropZone(TabDropZone zone)
        {
            if (_dropZone == zone) return false;
            _dropZone = zone;
            PropertyChanged?.Invoke(this, new(nameof(DropZone)));
            PropertyChanged?.Invoke(this, new(nameof(DropSwapBefore)));
            PropertyChanged?.Invoke(this, new(nameof(DropSwapAfter)));
            PropertyChanged?.Invoke(this, new(nameof(DropInvalid)));
            PropertyChanged?.Invoke(this, new(nameof(DropSplitBefore)));
            PropertyChanged?.Invoke(this, new(nameof(DropGroup)));
            PropertyChanged?.Invoke(this, new(nameof(DropSplitAfter)));
            PropertyChanged?.Invoke(this, new(nameof(DropBrush)));
            PropertyChanged?.Invoke(this, new(nameof(DropInvalidBrush)));
            PropertyChanged?.Invoke(this, new(nameof(DropEdgeBrush)));
            return true;
        }
        public string? IconSource { get; init; }
        public string Description { get; init; } = Label;
        public string Address { get; init; } = string.Empty;
        public string SearchDestination { get; init; } = string.Empty;
        public string SearchDetail { get; init; } = string.Empty;
        internal bool VisibleInStrip { get; init; } = true;
        public bool CanClose { get; init; }
        public Color BackgroundColor { get; init; } = Colors.Transparent;
        public Color ForegroundColor { get; init; } = Colors.White;
        public Color CloseForegroundColor { get; init; } = Colors.Gray;
        public Color CloseForeground => CloseForegroundColor;
        public IBrush Background => new SolidColorBrush(BackgroundColor);
        public IBrush Foreground => new SolidColorBrush(ForegroundColor);
    }

    /// <summary>Formats a genuine byte count for the real storage quota label.</summary>
    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.CurrentCulture) + " B",
        < 1024L * 1024 => (bytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB",
        < 1024L * 1024 * 1024 => (bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB",
        _ => (bytes / (1024.0 * 1024 * 1024)).ToString("0.##", CultureInfo.CurrentCulture) + " GB"
    };

    /// <summary>Builds the genuine usage-window label only from renderable (real) windows;
    /// unknown/absent windows are never invented.</summary>
    private async Task RefreshV10HostMenusAsync(IHavenHostMenusContext menus, string action, CancellationToken token)
    {
        try
        {
            var projection = await menus.RefreshHostMenusAsync(action, token);
            if (projection is { Available: true })
            {
                _hostMenus = projection;
                _hostMenusOutcome = projection.LastOutcome;
            }
            else
            {
                _hostMenusOutcome = "V10 host menus owner is unavailable in this session.";
            }
        }
        catch (OperationCanceledException)
        {
            _hostMenusOutcome = "Host-menus refresh was cancelled; previous host controls remain available.";
        }
        catch (Exception failure)
        {
            _hostMenusOutcome = "Host-menus refresh failed: " + failure.Message;
        }
    }

    private static string ProfileUsageLabel(IHavenProfileDataContext? profileData)
    {
        if (profileData is null) return string.Empty;
        var windows = profileData.UsageWindows.Where(window => window.IsRenderable).ToArray();
        if (windows.Length == 0) return string.Empty;
        return string.Join(" · ", windows.Select(window =>
            $"{window.Name}: {window.UsedUnits.ToString("N0", CultureInfo.CurrentCulture)} of {window.LimitUnits.ToString("N0", CultureInfo.CurrentCulture)} {window.Unit}"));
    }

    /// <summary>Resolves the real effective WindowManagement site-permission decision for the
    /// selected tab's canonical origin. Non-web surfaces have no site permission and report
    /// false; absent permissions mean the default Ask decision (not allowed).</summary>
    private static bool SelectedWebPopupsAllowed(BrowseChromeSnapshot snapshot)
    {
        var address = snapshot.SelectedTab.Address;
        if (!address.IsWeb || address.WebUri is not { } uri) return false;
        var canonical = BrowserSitePermissionStore.CanonicalOrigin(uri);
        return snapshot.Permissions.Any(permission =>
            permission.Kind == BrowserSitePermissionKind.WindowManagement &&
            string.Equals(permission.Origin, canonical, StringComparison.OrdinalIgnoreCase) &&
            permission.Decision == BrowserSitePermissionDecision.Allow);
    }

    /// <summary>Uses the same canonical URL comparison as the owning bookmark store.</summary>
    private static bool SelectedPageIsBookmarked(BrowseChromeSnapshot snapshot) =>
        SavedBookmark(snapshot.SelectedTab, snapshot) != null;

    /// <summary>The only percentage shown on the top-bar model control is the real selected
    /// reasoning-effort tier (<see cref="HavenTopBarModelInfo.EffortPercent"/>), never usage,
    /// quota, context fill or hardware load. It is shown only when the model actually advertises
    /// a configurable effort scale AND the canonical tier percentage is non-empty. A stale known
    /// scale with <see cref="HavenTopBarModelInfo.EffortConfigurable"/> false, or a missing tier,
    /// stays empty (truthfully hidden) — never an invented 100%.</summary>
    private static string ModelDisplayPercent(HavenTopBarModelInfo? model) =>
        model is { EffortConfigurable: true } && !string.IsNullOrEmpty(model.EffortPercent)
            ? model.EffortPercent
            : string.Empty;

    /// <summary>Accessible name for the model control exposes the actual canonical model name
    /// (and the genuine reasoning tier when one is known), never a pretend configured model.</summary>
    private static string ModelAccessibleName(HavenTopBarModelInfo? model)
    {
        if (model is null || string.IsNullOrWhiteSpace(model.Name)) return "Choose AI model";
        var percent = ModelDisplayPercent(model);
        var label = model.IsTeamDefault ? $"Choose the chat default model, currently {model.Name}" : $"Choose {model.Name}";
        return string.IsNullOrEmpty(percent) ? label : $"{label}, reasoning effort {percent}";
    }

    /// <summary>Tooltip for the model control mirrors the accessible name so the actual model
    /// identity and any real reasoning tier are exposed on hover/focus without inventing state.</summary>
    private static string ModelTooltip(HavenTopBarModelInfo? model)
    {
        if (model is null || string.IsNullOrWhiteSpace(model.Name)) return "Choose the active AI model";
        if (model.IsTeamDefault)
            return ModelAccessibleName(model) + ". Open Members to change individual models.";
        var percent = ModelDisplayPercent(model);
        return string.IsNullOrEmpty(percent)
            ? $"Choose the active AI model: {model.Name}"
            : $"Choose the active AI model: {model.Name}, reasoning effort {percent}";
    }
}
