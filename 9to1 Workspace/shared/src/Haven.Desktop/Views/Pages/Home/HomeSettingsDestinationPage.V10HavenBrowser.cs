using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Settings → Tabs &amp; address. Projects the canonical V10 Haven
/// address-row, browser-content, tools, inspector and New Tab sidebar services
/// into a real interactive desktop surface. All validation, destination
/// resolution, bookmark record and sidebar selection rules stay in the shared
/// foundation runtime; this page owns only its editable draft and presentation.</summary>
internal sealed partial class HomeSettingsDestinationPage
{
    internal V10HavenBrowserService? V10HavenBrowser { get; init; }
    internal V10AssistantService? V10Assistant { get; init; }
    internal V10TeamVisibilityService? V10TeamVisibility { get; init; }
    private readonly TextBox _v10HavenAddress = new() { Name = "home-settings-v10-haven-address" };
    private string _v10HavenMode = "Explore";
    private string _v10HavenText = "I want to build a game";
    private bool _v10HavenBookmarked = true;
    private bool _v10HavenBusy;
    private bool _v10HavenLoaded;
    private bool _v10HavenScheduled;
    private string? _v10HavenMessage;
    private HavenAddressRowView? _v10HavenRow;
    private HavenBrowserView? _v10HavenBrowserView;
    private HavenBrowserToolsView? _v10HavenTools;
    private HavenInspectorView? _v10HavenInspector;
    private HavenNewTabSidebarView? _v10HavenSidebar;
    private readonly List<string> _v10HavenSidebarRemoved = [];
    private string _v10HavenDisplayedUrl = "https://example.org/article";
    private readonly TextBox _v10ExploreDraft = new() { Name = "home-settings-v10-explore-search" };
    private string _v10ExploreSearchMode = "Web Search";
    private string _v10ExploreDraftText = "water cycle";
    private string _v10ExploreBackground = "Gradient: Ocean dawn";
    private bool _v10ExploreEditShortcuts;
    private string? _v10ExploreMessage;
    private HavenExploreNewTabView? _v10Explore;
    private bool _v10DashboardStatisticsVisible = true;
    private string? _v10DashboardMessage;
    private HavenDashboardView? _v10Dashboard;
    private bool _v10DashGeneratedContent = true;
    private bool _v10DashGeneratedLayout;
    private bool _v10DashPreviewActive;
    private string? _v10DashCustomMessage;
    private HavenDashboardCustomisationView? _v10DashCustom;
    private string? _v10BriefingMessage;
    private HavenBriefingView? _v10Briefing;
    private readonly TextBox _v10AppsSearch = new() { Name = "home-settings-v10-apps-search" };
    private string _v10AppsSearchText = "flow";
    private string _v10AppsFilter = "All apps";
    private bool _v10AppsCustomHubs = true;
    private string? _v10AppsMessage;
    private HavenAppsHubsView? _v10AppsHubs;
    private SpacesAssistantView? _v10Assistant;
    private string? _v10AssistantMessage;
    private SpacesTeamVisibilityView? _v10TeamVisibility;
    private string? _v10TeamVisibilityMessage;
    private string _v10TeamVisibilitySelected = "Relevant";

    private static bool IsV10HavenBrowserCommand(string command) => command is
        "SettingsV10HavenRefresh" or "SettingsV10HavenMode" or "SettingsV10HavenSubmit" or
        "SettingsV10HavenBack" or "SettingsV10HavenForward" or "SettingsV10HavenReload" or
        "SettingsV10HavenBookmark" or "SettingsV10HavenTools" or "SettingsV10HavenInspect" or
        "SettingsV10HavenSidebar" or "SettingsV10HavenSidebarRemove" or "SettingsV10HavenSidebarRestore" or
        "SettingsV10ExploreSearchMode" or "SettingsV10ExploreSubmit" or "SettingsV10ExploreBackground" or
        "SettingsV10ExploreUnavailableImage" or "SettingsV10ExploreEditShortcuts" or
        "SettingsV10ExploreUseSuggestedPrompt" or "SettingsV10DashboardCustomise" or
        "SettingsV10DashboardReviewAttention" or "SettingsV10DashboardDismissAttention" or
        "SettingsV10DashboardRepairMissing" or "SettingsV10DashboardRequestAccess" or
        "SettingsV10DashboardOpenPlanner" or "SettingsV10DashboardOpenStudy" or
        "SettingsV10DashboardOpenTask" or "SettingsV10DashCustomiseWidgets" or
        "SettingsV10DashToggleGeneratedContent" or "SettingsV10DashToggleGeneratedLayout" or
        "SettingsV10DashRefreshTiles" or "SettingsV10DashRetryStale" or
        "SettingsV10DashPreviewLayout" or "SettingsV10DashRevertLayout" or
        "SettingsV10DashAttemptMoveLocked" or "SettingsV10BriefingVisit" or
        "SettingsV10BriefingOpenEmail" or "SettingsV10BriefingOpenAi" or
        "SettingsV10BriefingReconnectConnect" or "SettingsV10BriefingConnectPlanner" or
        "SettingsV10AppsSearch" or "SettingsV10AppsFilter" or "SettingsV10AppsMoveEarlier" or
        "SettingsV10AppsMoveLater" or "SettingsV10AppsUnpin" or "SettingsV10AppsLauncherOpen" or
        "SettingsV10AppsLauncherDismiss" or "SettingsV10AppsHubSwitch" or
        "SettingsV10AppsCustomHubsToggle" or "SettingsV10AppsCustomiseHubs" or
        "SettingsV10AppsManage" or "SettingsV10AppsInstall" or "SettingsV10AppsInstallRetry" or
        "SettingsV10AppsUninstall" or "SettingsV10AssistantRefresh" or
        "SettingsV10TeamVisibilityAll" or "SettingsV10TeamVisibilityRelevant" or "SettingsV10TeamVisibilityNone";

    private void RegisterV10HavenBrowserControls()
    {
        AutomationProperties.SetName(_v10HavenAddress, "Haven address draft");
        _v10HavenAddress.Text = _v10HavenText;
        _v10HavenAddress.TextChanged += (_, _) => _v10HavenText = _v10HavenAddress.Text ?? string.Empty;
        _loader.BindAuthoredControl("home-settings-v10-haven-address", _ => _v10HavenAddress);
        AutomationProperties.SetName(_v10ExploreDraft, "Explore search draft");
        _v10ExploreDraft.Text = _v10ExploreDraftText;
        _v10ExploreDraft.TextChanged += (_, _) => _v10ExploreDraftText = _v10ExploreDraft.Text ?? string.Empty;
        _loader.BindAuthoredControl("home-settings-v10-explore-search", _ => _v10ExploreDraft);
        AutomationProperties.SetName(_v10AppsSearch, "Search apps");
        _v10AppsSearch.Text = _v10AppsSearchText;
        _v10AppsSearch.TextChanged += (_, _) => _v10AppsSearchText = _v10AppsSearch.Text ?? string.Empty;
        _loader.BindAuthoredControl("home-settings-v10-apps-search", _ => _v10AppsSearch);
    }

    private bool V10HavenBrowserActionAvailable(string command)
    {
        if (_category != "haven-tabs-address" || V10HavenBrowser is null || !_active ||
            _work.IsRetiring || _unavailable || IsBusy || _v10HavenBusy) return false;
        return command is
            "SettingsV10HavenRefresh" or "SettingsV10HavenMode" or "SettingsV10HavenSubmit" or
            "SettingsV10HavenBack" or "SettingsV10HavenForward" or "SettingsV10HavenReload" or
            "SettingsV10HavenBookmark" or "SettingsV10HavenTools" or "SettingsV10HavenInspect" or
            "SettingsV10HavenSidebar" or "SettingsV10HavenSidebarRemove" or "SettingsV10HavenSidebarRestore" or
            "SettingsV10ExploreSearchMode" or "SettingsV10ExploreSubmit" or "SettingsV10ExploreBackground" or
            "SettingsV10ExploreUnavailableImage" or "SettingsV10ExploreEditShortcuts" or
            "SettingsV10ExploreUseSuggestedPrompt" or "SettingsV10DashboardCustomise" or
            "SettingsV10DashboardReviewAttention" or "SettingsV10DashboardDismissAttention" or
            "SettingsV10DashboardRepairMissing" or "SettingsV10DashboardRequestAccess" or
            "SettingsV10DashboardOpenPlanner" or "SettingsV10DashboardOpenStudy" or
            "SettingsV10DashboardOpenTask" or "SettingsV10DashCustomiseWidgets" or
            "SettingsV10DashToggleGeneratedContent" or "SettingsV10DashToggleGeneratedLayout" or
            "SettingsV10DashRefreshTiles" or "SettingsV10DashRetryStale" or
            "SettingsV10DashPreviewLayout" or "SettingsV10DashRevertLayout" or
            "SettingsV10DashAttemptMoveLocked" or "SettingsV10BriefingVisit" or
            "SettingsV10BriefingOpenEmail" or "SettingsV10BriefingOpenAi" or
            "SettingsV10BriefingReconnectConnect" or "SettingsV10BriefingConnectPlanner" or
            "SettingsV10AppsSearch" or "SettingsV10AppsFilter" or "SettingsV10AppsMoveEarlier" or
            "SettingsV10AppsMoveLater" or "SettingsV10AppsUnpin" or "SettingsV10AppsLauncherOpen" or
            "SettingsV10AppsLauncherDismiss" or "SettingsV10AppsHubSwitch" or
            "SettingsV10AppsCustomHubsToggle" or "SettingsV10AppsCustomiseHubs" or
            "SettingsV10AppsManage" or "SettingsV10AppsInstall" or "SettingsV10AppsInstallRetry" or
            "SettingsV10AppsUninstall" or "SettingsV10AssistantRefresh" or
            "SettingsV10TeamVisibilityAll" or "SettingsV10TeamVisibilityRelevant" or "SettingsV10TeamVisibilityNone";
    }

    private HavenAddressRequest BuildV10AddressRequest(string action, bool? bookmarked = null)
    {
        var text = _v10HavenText;
        var missing = text.Contains("missing", StringComparison.OrdinalIgnoreCase);
        var exploreDestination = text.Contains("youtube", StringComparison.OrdinalIgnoreCase)
            ? "https://youtube.com" : "app://Games";
        var webAddress = text.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? text : "https://example.org/article";
        return new HavenAddressRequest(
            Action: action,
            TabId: "tab-2",
            CurrentMode: _v10HavenMode,
            TypedText: text,
            ExploreResolvedDestination: exploreDestination,
            WebAddress: webAddress,
            DefaultMode: "Explore",
            ModePreference: "Last used mode remembered",
            LocationCommitted: "app://Write/water-cycle?rev=4",
            LocationDraft: text.Length == 0 ? " " : text,
            BackgroundViewUpdate: "Background revision update 6",
            FailedResolution: missing
                ? $"Missing destination: {text}; attempted text remains editable"
                : "Missing destination: app://Write/missing; attempted text remains editable",
            BookmarkSaved: bookmarked ?? _v10HavenBookmarked,
            BookmarkDestination: _v10HavenDisplayedUrl);
    }

    private HavenBrowserRequest BuildV10BrowserRequest(string action = "OpenBrowserContent") =>
        new(action, TabId: "tab-2", DisplayedUrl: _v10HavenDisplayedUrl);

    private HavenBrowserToolsRequest BuildV10ToolsRequest(string action = "OpenBrowserTools") =>
        new(action, TabId: "tab-2",
            SubmenuOriginalTabContext: "Retains original active tab context tab-2 https://example.org/article");

    private HavenInspectorRequest BuildV10InspectorRequest(string action = "OpenInspector") =>
        new(action, TabId: "tab-2", ActiveTarget: _v10HavenDisplayedUrl,
            HeaderTargetAddress: _v10HavenDisplayedUrl);

    private HavenNewTabSidebarRequest BuildV10SidebarRequest(
        IReadOnlyList<string>? removed = null, string action = "OpenNewTabSidebar") =>
        new(action, TabId: "tab-new", RemovedEntries: removed ?? _v10HavenSidebarRemoved);

    private HavenExploreNewTabRequest BuildV10ExploreRequest(string searchMode, string action = "ExploreNewTab")
    {
        var now = DateTime.Now;
        var period = now.Hour < 12 ? "Morning" : now.Hour < 18 ? "Afternoon" : "Evening";
        var greeting = "Good " + period.ToLowerInvariant();
        var draft = _v10ExploreDraftText;
        return new HavenExploreNewTabRequest(
            Action: action,
            TabId: "tab-new",
            LocalTime: now.ToString("HH:mm"),
            LocalDate: now.ToString("dddd d MMMM yyyy"),
            LocalTimePeriod: period,
            Greeting: greeting,
            SelectedWelcome: "What should we work on?",
            PreviousWelcome: "Ready when you are",
            CurrentSearchMode: searchMode,
            SearchDraft: draft.Length == 0 ? " " : draft,
            SelectedBackground: _v10ExploreBackground,
            BackgroundPreview: $"Preview: {_v10ExploreBackground}",
            UnavailableImageFallback: "Recoverable fallback: keep previous background with Change background and Retry");
    }

    private HavenDashboardRequest BuildV10DashboardRequest() =>
        new(Action: "OpenDashboard", TabId: "tab-dashboard",
            SupplementaryStatisticsVisible: _v10DashboardStatisticsVisible);

    private HavenDashboardCustomisationRequest BuildV10DashboardCustomRequest(string action = "OpenDashboardCustomisation") =>
        new(Action: action, TabId: "tab-dashboard",
            GeneratedContentEnabled: _v10DashGeneratedContent,
            GeneratedLayoutEnabled: _v10DashGeneratedLayout);

    private HavenBriefingRequest BuildV10BriefingRequest(string action = "OpenBriefing") =>
        new(Action: action, TabId: "tab-briefing");

    private HavenAppsHubsRequest BuildV10AppsRequest(string action = "OpenApps")
    {
        var query = _v10AppsSearchText;
        var matchesFlow = query.Contains("flow", StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<string> results = matchesFlow
            ? ["Flow | icon:flow | Build flows and automations | Open | route app://Flow"]
            : [];
        return new HavenAppsHubsRequest(
            Action: action,
            TabId: "tab-apps",
            CurrentFilter: _v10AppsFilter,
            SearchQuery: query.Length == 0 ? "zzz" : query,
            SearchResults: results,
            SearchHasNoMatches: !matchesFlow,
            CustomArrangementEnabled: _v10AppsCustomHubs);
    }

    private Task RunV10HavenBrowserActionAsync(string command, object? parameter, CancellationToken caller)
    {
        // Snapshot UI-owned draft values on the dispatcher thread before any await;
        // continuations may run on a worker thread and must never touch Avalonia controls.
        _v10HavenText = _v10HavenAddress.Text ?? _v10HavenText;
        _v10ExploreDraftText = _v10ExploreDraft.Text ?? _v10ExploreDraftText;
        _v10AppsSearchText = _v10AppsSearch.Text ?? _v10AppsSearchText;
        var suggestedPromptDraft = command == "SettingsV10ExploreUseSuggestedPrompt"
            ? (_v10Explore?.AskModeSuggestions.FirstOrDefault() ?? "Summarise this project")
            : _v10ExploreDraftText;
        if (command == "SettingsV10ExploreUseSuggestedPrompt")
        {
            _v10ExploreDraftText = suggestedPromptDraft;
            _v10ExploreDraft.Text = suggestedPromptDraft;
        }
        return _work.RunAsync(async original =>
        {
            var service = V10HavenBrowser ?? throw new InvalidOperationException("The V10 Haven browser owner is unavailable.");
            var generation = _generation;
            var category = _category;
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            var token = linked.Token;
            _v10HavenBusy = true;
            _v10HavenMessage = null;
            RefreshV10HavenBrowserPresentation();
            try
            {
                if (!await original.AwaitAsync(IsAdmittedAsync(token)))
                {
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(RefreshV10HavenBrowserPresentation);
                    return;
                }
                if (!original.IsAcceptedPublicationCurrent) return;
                token.ThrowIfCancellationRequested();

                if (command == "SettingsV10HavenMode")
                {
                    var mode = parameter as string is "Explore" or "Web" or "Files" or "Ask"
                        ? (string)parameter! : "Explore";
                    _v10HavenMode = mode;
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest("SwitchMode"), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        _v10HavenMessage = row.ModeChangePreservesTypedTextNoImmediateNavigationOrSubmit
                            ? $"{row.CurrentMode} mode selected; typed text \"{row.TypedText}\" preserved without navigating or submitting."
                            : $"{row.CurrentMode} mode could not be applied.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenRefresh")
                {
                    if (V10Assistant is not null)
                    {
                        var assistantView = await original.AwaitAsync(V10Assistant.ApplyAsync(
                            new SpacesAssistantRequest(Action: "OpenAssistants"), token));
                        if (!original.IsAcceptedPublicationCurrent) return;
                        original.RunAcceptedPublicationCallback(() =>
                        {
                            _v10Assistant = assistantView;
                            _v10AssistantMessage = "Assistant contract loaded from the shared V10 runtime.";
                        });
                    }
                    if (V10TeamVisibility is not null)
                    {
                        var teamView = await original.AwaitAsync(V10TeamVisibility.ApplyAsync(
                            new SpacesTeamVisibilityRequest("OpenTeamVisibility", _v10TeamVisibilitySelected), token));
                        if (!original.IsAcceptedPublicationCurrent) return;
                        original.RunAcceptedPublicationCallback(() =>
                        {
                            _v10TeamVisibility = teamView;
                            _v10TeamVisibilityMessage = $"Team message visibility loaded: {teamView.SelectedVisibility}.";
                        });
                    }
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest("RefreshAddressRow"), token));
                    var content = await original.AwaitAsync(service.ApplyBrowserContentAsync(
                        BuildV10BrowserRequest(), token));
                    var tools = await original.AwaitAsync(service.ApplyBrowserToolsAsync(
                        BuildV10ToolsRequest(), token));
                    var inspector = await original.AwaitAsync(service.ApplyInspectorAsync(
                        BuildV10InspectorRequest(), token));
                    var sidebar = await original.AwaitAsync(service.ApplyNewTabSidebarAsync(
                        BuildV10SidebarRequest(), token));
                    var explorePreferences = await original.AwaitAsync(service.ReadExplorePreferencesAsync(token));
                    _v10ExploreBackground = explorePreferences.Background;
                    _v10ExploreSearchMode = explorePreferences.SearchMode;
                    var explore = await original.AwaitAsync(service.ApplyExploreNewTabAsync(
                        BuildV10ExploreRequest(_v10ExploreSearchMode), token));
                    _v10DashboardStatisticsVisible = await original.AwaitAsync(
                        service.ReadDashboardStatisticsVisibleAsync(token));
                    var dashboard = await original.AwaitAsync(service.ApplyDashboardAsync(
                        BuildV10DashboardRequest(), token));
                    var dashCustomPrefs = await original.AwaitAsync(service.ReadDashboardCustomisationAsync(token));
                    _v10DashGeneratedContent = dashCustomPrefs.GeneratedContent;
                    _v10DashGeneratedLayout = dashCustomPrefs.GeneratedLayout;
                    var dashCustom = await original.AwaitAsync(service.ApplyDashboardCustomisationAsync(
                        BuildV10DashboardCustomRequest(), token));
                    var briefing = await original.AwaitAsync(service.ApplyBriefingAsync(
                        BuildV10BriefingRequest(), token));
                    var appsPrefs = await original.AwaitAsync(service.ReadAppsPreferencesAsync(token));
                    _v10AppsFilter = appsPrefs.FilterMode;
                    _v10AppsCustomHubs = appsPrefs.CustomHubsEnabled;
                    var appsView = await original.AwaitAsync(service.ApplyAppsHubsAsync(
                        BuildV10AppsRequest(), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        _v10HavenBrowserView = content;
                        _v10HavenTools = tools;
                        _v10HavenInspector = inspector;
                        _v10HavenSidebar = sidebar;
                        _v10Explore = explore;
                        _v10Dashboard = dashboard;
                        _v10DashCustom = dashCustom;
                        _v10Briefing = briefing;
                        _v10AppsHubs = appsView;
                        _v10HavenBookmarked = row.BookmarkSaved;
                        _v10HavenMessage = "Haven browser controls loaded from the shared V10 runtime: address row, browser content, tools, inspector and New Tab sidebar.";
                        _v10ExploreMessage = $"Explore loaded with persisted background {_v10ExploreBackground} and search mode {_v10ExploreSearchMode}.";
                        _v10DashboardMessage = $"Dashboard loaded from the shared V10 runtime; supplementary statistics visible={dashboard.SupplementaryStatisticsVisible}.";
                        _v10DashCustomMessage = $"Dashboard customisation loaded: generated content={dashCustom.GeneratedContentEnabled}, generated layout={dashCustom.GeneratedLayoutEnabled}.";
                        _v10BriefingMessage = "Briefing loaded from the shared V10 runtime with canonical owner references, actual unread state and source availability.";
                        _v10AppsMessage = $"Apps and hubs loaded: filter {_v10AppsFilter}, custom hubs {_v10AppsCustomHubs}, search '{_v10AppsSearchText}'.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenSubmit")
                {
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest("SubmitAddress"), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        var text = row.TypedText;
                        if (text.Contains("missing", StringComparison.OrdinalIgnoreCase))
                        {
                            _v10HavenMessage = $"Address not submitted. {row.FailedResolution}";
                        }
                        else if (row.CurrentMode == "Explore")
                        {
                            _v10HavenDisplayedUrl = row.ExploreResolvedDestination;
                            _v10HavenMessage = $"Explore resolved \"{text}\" to {row.ExploreResolvedDestination} and submitted.";
                        }
                        else
                        {
                            _v10HavenDisplayedUrl = text;
                            _v10HavenMessage = $"{row.CurrentMode} submitted \"{text}\".";
                        }
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenBookmark")
                {
                    var nextSaved = !_v10HavenBookmarked;
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest("ToggleBookmark", nextSaved), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        _v10HavenBookmarked = row.BookmarkSaved;
                        _v10HavenMessage = row.BookmarkSaved
                            ? $"Bookmark saved for {row.BookmarkDestination} in the shared Browser tools/Bookmarks record."
                            : $"Bookmark removed for {row.BookmarkDestination}; target content remains unchanged.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10HavenBack" or "SettingsV10HavenForward" or "SettingsV10HavenReload")
                {
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest(command), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        _v10HavenMessage = command switch
                        {
                            "SettingsV10HavenBack" => $"Back: {row.HistoryMovementResult}",
                            "SettingsV10HavenForward" => $"Forward: {row.HistoryMovementResult}",
                            _ => $"Reload: {row.ReloadState}. Cancel: {row.CancelLoadResult}"
                        };
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenTools")
                {
                    var tools = await original.AwaitAsync(service.ApplyBrowserToolsAsync(
                        BuildV10ToolsRequest(), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenTools = tools;
                        _v10HavenMessage = $"Browser tools loaded: {string.Join(", ", tools.MenuItems)}.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenInspect")
                {
                    var inspector = await original.AwaitAsync(service.ApplyInspectorAsync(
                        BuildV10InspectorRequest(), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenInspector = inspector;
                        _v10HavenMessage = $"Inspector loaded: {inspector.HeaderTargetAddress} with {inspector.TreeNodes.Count} tree nodes and {inspector.QueryLog.Count} read-only query results.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10HavenSidebar" or "SettingsV10HavenSidebarRemove" or "SettingsV10HavenSidebarRestore")
                {
                    var nextRemoved = _v10HavenSidebarRemoved.ToList();
                    if (command == "SettingsV10HavenSidebarRemove" &&
                        !nextRemoved.Contains("Dashboard", StringComparer.Ordinal))
                        nextRemoved.Add("Dashboard");
                    if (command == "SettingsV10HavenSidebarRestore") nextRemoved.Clear();
                    var action = command == "SettingsV10HavenSidebarRestore" ? "RestoreDefaultNavigation" : "OpenNewTabSidebar";
                    var sidebar = await original.AwaitAsync(service.ApplyNewTabSidebarAsync(
                        BuildV10SidebarRequest(nextRemoved, action), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenSidebar = sidebar;
                        _v10HavenSidebarRemoved.Clear();
                        _v10HavenSidebarRemoved.AddRange(sidebar.RemovedEntries);
                        _v10HavenMessage = command switch
                        {
                            "SettingsV10HavenSidebarRemove" => $"Dashboard removed from sidebar placement only; underlying data preserved. Effective entries: {string.Join(", ", sidebar.EffectiveEntries)}.",
                            "SettingsV10HavenSidebarRestore" => $"Default New Tab sidebar restored: {string.Join(", ", sidebar.EffectiveEntries)}.",
                            _ => $"New Tab sidebar loaded: {string.Join(", ", sidebar.EffectiveEntries)}."
                        };
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10ExploreSearchMode" or "SettingsV10ExploreSubmit" or
                    "SettingsV10ExploreBackground" or "SettingsV10ExploreUnavailableImage" or
                    "SettingsV10ExploreEditShortcuts" or "SettingsV10ExploreUseSuggestedPrompt")
                {
                    if (command == "SettingsV10ExploreUseSuggestedPrompt")
                    {
                        _v10ExploreSearchMode = "Ask AI";
                        _v10ExploreDraftText = suggestedPromptDraft;
                    }
                    if (command == "SettingsV10ExploreSearchMode")
                    {
                        _v10ExploreSearchMode = parameter as string is "Web Search" or "Ask AI" or "Search Your Content"
                            ? (string)parameter! : "Web Search";
                    }
                    if (command == "SettingsV10ExploreBackground")
                    {
                        _v10ExploreBackground = _v10ExploreBackground switch
                        {
                            "Gradient: Ocean dawn" => "Solid: Midnight",
                            "Solid: Midnight" => "Abstract: Aurora",
                            _ => "Gradient: Ocean dawn"
                        };
                    }
                    if (command == "SettingsV10ExploreEditShortcuts") _v10ExploreEditShortcuts = !_v10ExploreEditShortcuts;
                    if (command is "SettingsV10ExploreSearchMode" or "SettingsV10ExploreSubmit" or
                        "SettingsV10ExploreBackground" or "SettingsV10ExploreUseSuggestedPrompt")
                    {
                        await original.AwaitAsync(service.SaveExplorePreferencesAsync(
                            _v10ExploreBackground, _v10ExploreSearchMode, token));
                    }
                    var explore = await original.AwaitAsync(service.ApplyExploreNewTabAsync(
                        BuildV10ExploreRequest(_v10ExploreSearchMode, command), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10Explore = explore;
                        var draft = explore.SearchDraft;
                        var suggestions = explore.CurrentSearchMode switch
                        {
                            "Web Search" => explore.WebModeSuggestions,
                            "Ask AI" => explore.AskModeSuggestions,
                            _ => explore.ContentModeSuggestions
                        };
                        _v10ExploreMessage = command switch
                        {
                            "SettingsV10ExploreSearchMode" =>
                                $"{explore.CurrentSearchMode} selected; typed text \"{draft}\" preserved without auto-submit. Suggestions: {string.Join(", ", suggestions)}.",
                            "SettingsV10ExploreSubmit" => explore.CurrentSearchMode switch
                            {
                                "Web Search" when draft.StartsWith("http", StringComparison.OrdinalIgnoreCase) =>
                                    $"Web Search opened valid URL {draft}.",
                                "Web Search" => $"Web Search used the selected search engine for \"{draft}\".",
                                "Ask AI" => $"Ask AI submitted \"{draft}\" to the appropriate AI entry point.",
                                _ => $"Search Your Content searched permitted files, projects, conversations and resources for \"{draft}\"."
                            },
                            "SettingsV10ExploreBackground" =>
                                $"Background changed to {explore.SelectedBackground} and persisted across New Tabs and restarts. Preview: {explore.BackgroundPreview}.",
                            "SettingsV10ExploreUnavailableImage" =>
                                $"Image unavailable; kept {explore.SelectedBackground}. Recoverable fallback: Change background or Retry. Preview: {explore.BackgroundPreview}.",
                            "SettingsV10ExploreUseSuggestedPrompt" => SetExploreSuggestedPrompt(explore.SearchDraft),
                            _ when _v10ExploreEditShortcuts =>
                                "Shortcut edit mode enabled: trailing menu and movement controls shown without covering labels; Remove shortcut removes placement only.",
                            _ => "Shortcut edit mode closed; shortcut cards return to opening their targets."
                        };
                        _v10HavenMessage = _v10ExploreMessage;
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10DashboardCustomise" or "SettingsV10DashboardReviewAttention" or
                    "SettingsV10DashboardDismissAttention" or "SettingsV10DashboardRepairMissing" or
                    "SettingsV10DashboardRequestAccess" or "SettingsV10DashboardOpenPlanner" or
                    "SettingsV10DashboardOpenStudy" or "SettingsV10DashboardOpenTask")
                {
                    if (command == "SettingsV10DashboardCustomise")
                    {
                        _v10DashboardStatisticsVisible = !_v10DashboardStatisticsVisible;
                        await original.AwaitAsync(service.SaveDashboardStatisticsVisibleAsync(
                            _v10DashboardStatisticsVisible, token));
                    }
                    var dashboard = await original.AwaitAsync(service.ApplyDashboardAsync(
                        BuildV10DashboardRequest(), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10Dashboard = dashboard;
                        _v10DashboardMessage = command switch
                        {
                            "SettingsV10DashboardCustomise" =>
                                $"Dashboard customised: supplementary statistics {(_v10DashboardStatisticsVisible ? "shown" : "hidden")}; preference persisted across restarts. Default pending-before-statistics layout remains {dashboard.DefaultArrangementPendingBeforeStatistics}.",
                            "SettingsV10DashboardReviewAttention" =>
                                $"Review task resolved to the actual owning approval {dashboard.AttentionTarget}.",
                            "SettingsV10DashboardDismissAttention" =>
                                "Notification dismissed. The task question remains unanswered, no permission was granted and the work was not marked complete.",
                            "SettingsV10DashboardRepairMissing" =>
                                "Missing source Present · app://Present/missing: Repair or Remove. No empty replacement artifact was created.",
                            "SettingsV10DashboardRequestAccess" =>
                                "Denied source Write · app://Write/restricted: Request access through its owning app. No empty replacement artifact was created.",
                            "SettingsV10DashboardOpenPlanner" =>
                                $"Planner owner view opened using the same records and {dashboard.PlannerTimezone} timezone: {string.Join(" | ", dashboard.PlannerRecords)}.",
                            "SettingsV10DashboardOpenStudy" =>
                                $"Study progress source view opened (This week): {dashboard.ProgressTiles.FirstOrDefault()}.",
                            _ => $"Task progress source view opened (Today): {dashboard.ProgressTiles.LastOrDefault()}."
                        };
                        _v10HavenMessage = _v10DashboardMessage;
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10DashCustomiseWidgets" or "SettingsV10DashToggleGeneratedContent" or
                    "SettingsV10DashToggleGeneratedLayout" or "SettingsV10DashRefreshTiles" or
                    "SettingsV10DashRetryStale" or "SettingsV10DashPreviewLayout" or
                    "SettingsV10DashRevertLayout" or "SettingsV10DashAttemptMoveLocked")
                {
                    if (command == "SettingsV10DashToggleGeneratedContent")
                    {
                        _v10DashGeneratedContent = !_v10DashGeneratedContent;
                        await original.AwaitAsync(service.SaveDashboardCustomisationAsync(
                            _v10DashGeneratedContent, _v10DashGeneratedLayout, token));
                    }
                    if (command == "SettingsV10DashToggleGeneratedLayout")
                    {
                        _v10DashGeneratedLayout = !_v10DashGeneratedLayout;
                        await original.AwaitAsync(service.SaveDashboardCustomisationAsync(
                            _v10DashGeneratedContent, _v10DashGeneratedLayout, token));
                    }
                    var dashCustom = await original.AwaitAsync(service.ApplyDashboardCustomisationAsync(
                        BuildV10DashboardCustomRequest(command), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10DashCustom = dashCustom;
                        _v10DashCustomMessage = command switch
                        {
                            "SettingsV10DashCustomiseWidgets" =>
                                $"Customise exposes widget picker ({dashCustom.AvailableWidgets.Count} widgets including Up next and Calendar former New Tab types), visibility, order, size, pin and lock. Locked {dashCustom.LockedWidget} remains selectable while resisting movement. Dashboard layout saves independently of Explore background and shortcut preferences.",
                            "SettingsV10DashToggleGeneratedContent" =>
                                $"Generated content {(_v10DashGeneratedContent ? "enabled" : "disabled")} independently; generated layout remains {(_v10DashGeneratedLayout ? "enabled" : "disabled")}. Enabling an AI briefing does not authorise dashboard rearrangement.",
                            "SettingsV10DashToggleGeneratedLayout" =>
                                $"Generated layout {(_v10DashGeneratedLayout ? "enabled" : "disabled")} independently; generated content remains {(_v10DashGeneratedContent ? "enabled" : "disabled")}. Layout suggestions grant no new source access; proposed arrangement remains previewable and reversible.",
                            "SettingsV10DashRefreshTiles" =>
                                $"{dashCustom.RefreshResult}. Last known values remain visibly stale with scoped Retry.",
                            "SettingsV10DashRetryStale" =>
                                "Scoped Retry requested read-only for Continue working/Briefing sources; last known values remain visibly stale; no consequential action repeated and absent source not marked updated.",
                            "SettingsV10DashPreviewLayout" =>
                                $"{dashCustom.LayoutProposalPreview}. {dashCustom.LayoutProposalRevert}.",
                            "SettingsV10DashRevertLayout" =>
                                $"{dashCustom.LayoutProposalRevert}; preview acknowledged and no proposal applied.",
                            _ => $"Locked widget {dashCustom.LockedWidget} remains selectable but resists movement."
                        };
                        _v10DashPreviewActive = command switch
                        {
                            "SettingsV10DashPreviewLayout" => true,
                            "SettingsV10DashRevertLayout" => false,
                            _ => _v10DashPreviewActive
                        };
                        _v10HavenMessage = _v10DashCustomMessage;
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10BriefingVisit" or "SettingsV10BriefingOpenEmail" or
                    "SettingsV10BriefingOpenAi" or "SettingsV10BriefingReconnectConnect" or
                    "SettingsV10BriefingConnectPlanner")
                {
                    var briefing = await original.AwaitAsync(service.ApplyBriefingAsync(
                        BuildV10BriefingRequest(command), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10Briefing = briefing;
                        _v10BriefingMessage = command switch
                        {
                            "SettingsV10BriefingVisit" =>
                                $"Briefing visited: {briefing.VisitUnreadResult}. Actual unread state shown where supported; unsupported calendar read state explicit.",
                            "SettingsV10BriefingOpenEmail" =>
                                "Opened canonical message mail:inbox/msg-1042 in owning app Connect Mail; no duplicate inbox record created.",
                            "SettingsV10BriefingOpenAi" =>
                                "Opened canonical conversation conversation:space-7/msg-88 in owning app Spaces/Assistants; no duplicate record created.",
                            "SettingsV10BriefingReconnectConnect" =>
                                "Connect updates source is Disconnected: Reconnect Connect. It is not represented as having no updates; canonical update connect:update/upd-31 stays owner-owned.",
                            _ => "Calendar events source is Missing: Connect Planner calendar source. It is not represented as having no updates; canonical event planner:event/evt-2026-12-29-0930 stays owner-owned."
                        };
                        _v10HavenMessage = _v10BriefingMessage;
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10AppsSearch" or "SettingsV10AppsFilter" or
                    "SettingsV10AppsMoveEarlier" or "SettingsV10AppsMoveLater" or "SettingsV10AppsUnpin" or
                    "SettingsV10AppsLauncherOpen" or "SettingsV10AppsLauncherDismiss" or
                    "SettingsV10AppsHubSwitch" or "SettingsV10AppsCustomHubsToggle" or
                    "SettingsV10AppsCustomiseHubs" or "SettingsV10AppsManage" or
                    "SettingsV10AppsInstall" or "SettingsV10AppsInstallRetry" or "SettingsV10AppsUninstall")
                {
                    if (command == "SettingsV10AppsFilter")
                    {
                        _v10AppsFilter = parameter as string is "Installed" or "All apps" or "Pinned"
                            ? (string)parameter! : "All apps";
                        await original.AwaitAsync(service.SaveAppsPreferencesAsync(
                            _v10AppsFilter, _v10AppsCustomHubs, token));
                    }
                    if (command == "SettingsV10AppsCustomHubsToggle")
                    {
                        _v10AppsCustomHubs = !_v10AppsCustomHubs;
                        await original.AwaitAsync(service.SaveAppsPreferencesAsync(
                            _v10AppsFilter, _v10AppsCustomHubs, token));
                    }
                    var appsView = await original.AwaitAsync(service.ApplyAppsHubsAsync(
                        BuildV10AppsRequest(command), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10AppsHubs = appsView;
                        _v10AppsMessage = command switch
                        {
                            "SettingsV10AppsSearch" when appsView.SearchHasNoMatches =>
                                $"No matches for \"{_v10AppsSearchText}\": Clear search or Reset filters. Filtering did not change installation, pinning or hub membership.",
                            "SettingsV10AppsSearch" =>
                                "Search apps matched Flow in the canonical catalogue by name/description. Filtering did not change installation, pinning or hub membership.",
                            "SettingsV10AppsFilter" =>
                                $"Filter {_v10AppsFilter} selected explicitly; filtered catalogue shown without changing installation, pinning or hub membership. Preference persisted across restarts.",
                            "SettingsV10AppsMoveEarlier" =>
                                "Pinned tile Move earlier reordered within the separate pinned group; unavailable boundary moves disabled and visible arrow-button groups do not return.",
                            "SettingsV10AppsMoveLater" =>
                                "Pinned tile Move later reordered within the separate pinned group; unavailable boundary moves disabled and visible arrow-button groups do not return.",
                            "SettingsV10AppsUnpin" =>
                                "Unpinned Frame from pinned placement only; Flow remains installed and saved documents are retained. Visible arrow-button groups do not return.",
                            "SettingsV10AppsLauncherOpen" =>
                                "Shared compact floating 9to1 Apps launcher opened from profile menu 9to1 Apps: selecting Flow opens a new Haven tab directly at app://Flow without replacing the current tab or creating Explore first.",
                            "SettingsV10AppsLauncherDismiss" =>
                                "Launcher dismissed: no tab created and focus restored to the trigger; ordinary plus still opens Explore.",
                            "SettingsV10AppsHubSwitch" =>
                                "Develop hub selected: hub app count and member apps are shown; current search and selected arrangement are preserved.",
                            "SettingsV10AppsCustomHubsToggle" =>
                                $"Custom hub arrangement {(_v10AppsCustomHubs ? "enabled" : "disabled")}; turning off shows standard hubs while preserving saved custom arrangement. Preference persisted across restarts.",
                            "SettingsV10AppsCustomiseHubs" =>
                                "Customise hubs exposes enable switch, ordered hub names, Add hub, Remove and Apps membership editor; apps may appear in multiple hubs and removing membership or a hub never uninstalls apps.",
                            "SettingsV10AppsManage" =>
                                "Manage apps opened the canonical installed-app management surface with distinct Open, Install, Update, Repair and Uninstall states.",
                            "SettingsV10AppsInstall" => appsView.InstallFailureRecovery,
                            "SettingsV10AppsInstallRetry" =>
                                "Retry install requested from the verified package; package state refreshed from failed to installed and the recovery route cleared.",
                            _ => $"{appsView.UninstallScope}. Package removed for this profile; no user document deletion implied."
                        };
                        _v10HavenMessage = _v10AppsMessage;
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10TeamVisibilityAll" or "SettingsV10TeamVisibilityRelevant" or "SettingsV10TeamVisibilityNone")
                {
                    _v10TeamVisibilitySelected = command switch
                    {
                        "SettingsV10TeamVisibilityAll" => "All",
                        "SettingsV10TeamVisibilityNone" => "None",
                        _ => "Relevant"
                    };
                    var teamService = V10TeamVisibility ?? throw new InvalidOperationException("The V10 Team visibility owner is unavailable.");
                    var teamView = await original.AwaitAsync(teamService.ApplyAsync(
                        new SpacesTeamVisibilityRequest("SelectTeamVisibility" + _v10TeamVisibilitySelected,
                            _v10TeamVisibilitySelected), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10TeamVisibility = teamView;
                        _v10TeamVisibilityMessage = $"Team message visibility set to {teamView.SelectedVisibility}: filters team message presentation only; consequential activity records, team membership and other Assistant private memory are unchanged, and identity configuration/conversation permissions remain independently available.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10AssistantRefresh")
                {
                    var assistantService = V10Assistant ?? throw new InvalidOperationException("The V10 Assistant owner is unavailable.");
                    var assistantView = await original.AwaitAsync(assistantService.ApplyAsync(
                        new SpacesAssistantRequest(Action: "RefreshAssistantContract"), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10Assistant = assistantView;
                        _v10AssistantMessage = $"Assistant contract refreshed for {assistantView.AssistantName} ({assistantView.DefinitionRevision}) from the canonical V10 runtime.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                throw new InvalidOperationException("Unknown Haven browser action.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception failure)
            {
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenMessage = "Haven browser controls did not complete the request: " + failure.Message;
                        RefreshV10HavenBrowserPresentation();
                    });
                else original.Retain(failure);
            }
            finally
            {
                _v10HavenBusy = false;
                if (_active && IsAlive)
                {
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(RefreshV10HavenBrowserPresentation);
                    else _work.RunSynchronous(current =>
                    {
                        current.BindPublicationGuard(() => _active && IsAlive);
                        current.RunAcceptedPublicationCallback(RefreshV10HavenBrowserPresentation);
                    });
                }
            }
        });
    }

    private string SetExploreSuggestedPrompt(string draft)
    {
        _v10ExploreDraftText = draft;
        return $"Suggested prompt \"{draft}\" placed in the editable Ask AI draft; not executed.";
    }

    private void RefreshV10HavenBrowserPresentation()
    {
        RefreshV10HavenBrowserBindings();
        RefreshV10AssistantBindings();
        RefreshV10TeamVisibilityBindings();
        _loader.RefreshBindings();
    }

    private void RefreshV10HavenBrowserBindings()
    {
        var visible = _category == "haven-tabs-address" && V10HavenBrowser is not null;
        _bindings.Set("SettingsV10HavenBrowserVisible", visible);
        if (!visible)
        {
            _bindings.Set("SettingsV10HavenStatus", string.Empty);
            _bindings.Set("SettingsV10HavenDraftStatus", string.Empty);
            _bindings.Set("SettingsV10HavenLocation", string.Empty);
            _bindings.Set("SettingsV10HavenDocument", string.Empty);
            _bindings.Set("SettingsV10HavenBookmarkLabel", "☆ Bookmark");
            _bindings.Set("SettingsV10HavenBrowserSummary", string.Empty);
            _bindings.Set("SettingsV10HavenToolsSummary", string.Empty);
            _bindings.Set("SettingsV10HavenInspectorSummary", string.Empty);
            _bindings.Set("SettingsV10HavenSidebarSummary", string.Empty);
            _bindings.Set("SettingsV10HavenModeExploreSelected", false);
            _bindings.Set("SettingsV10HavenModeWebSelected", false);
            _bindings.Set("SettingsV10HavenModeFilesSelected", false);
            _bindings.Set("SettingsV10HavenModeAskSelected", false);
            _bindings.Set("SettingsV10ExploreStatus", string.Empty);
            _bindings.Set("SettingsV10ExploreClock", string.Empty);
            _bindings.Set("SettingsV10ExploreGreeting", string.Empty);
            _bindings.Set("SettingsV10ExploreSuggestions", string.Empty);
            _bindings.Set("SettingsV10ExploreShortcuts", string.Empty);
            _bindings.Set("SettingsV10ExploreBackgroundSummary", string.Empty);
            _bindings.Set("SettingsV10ExploreCustomisation", string.Empty);
            _bindings.Set("SettingsV10ExploreMigration", string.Empty);
            _bindings.Set("SettingsV10ExploreWebSelected", false);
            _bindings.Set("SettingsV10ExploreAskSelected", false);
            _bindings.Set("SettingsV10ExploreContentSelected", false);
            _bindings.Set("SettingsV10ExploreEditShortcutLabel", "Edit shortcuts");
            _bindings.Set("SettingsV10DashboardStatus", string.Empty);
            _bindings.Set("SettingsV10DashboardHeading", string.Empty);
            _bindings.Set("SettingsV10DashboardSections", string.Empty);
            _bindings.Set("SettingsV10DashboardAttention", string.Empty);
            _bindings.Set("SettingsV10DashboardContinue", string.Empty);
            _bindings.Set("SettingsV10DashboardPlanner", string.Empty);
            _bindings.Set("SettingsV10DashboardProgress", string.Empty);
            _bindings.Set("SettingsV10DashboardCustomiseLabel", "Customise");
            _bindings.Set("SettingsV10DashCustomStatus", string.Empty);
            _bindings.Set("SettingsV10DashCustomControls", string.Empty);
            _bindings.Set("SettingsV10DashCustomTiles", string.Empty);
            _bindings.Set("SettingsV10DashCustomGenerative", string.Empty);
            _bindings.Set("SettingsV10DashCustomPreview", string.Empty);
            _bindings.Set("SettingsV10DashGenContentLabel", "Enable generated content");
            _bindings.Set("SettingsV10DashGenLayoutLabel", "Enable generated layout");
            _bindings.Set("SettingsV10BriefingStatus", string.Empty);
            _bindings.Set("SettingsV10BriefingDestination", string.Empty);
            _bindings.Set("SettingsV10BriefingSections", string.Empty);
            _bindings.Set("SettingsV10BriefingSources", string.Empty);
            _bindings.Set("SettingsV10BriefingUnread", string.Empty);
            _bindings.Set("SettingsV10BriefingAvailability", string.Empty);
            _bindings.Set("SettingsV10BriefingScope", string.Empty);
            _bindings.Set("SettingsV10AppsStatus", string.Empty);
            _bindings.Set("SettingsV10AppsHeader", string.Empty);
            _bindings.Set("SettingsV10AppsCatalogue", string.Empty);
            _bindings.Set("SettingsV10AppsSearchSummary", string.Empty);
            _bindings.Set("SettingsV10AppsPinned", string.Empty);
            _bindings.Set("SettingsV10AppsLauncher", string.Empty);
            _bindings.Set("SettingsV10AppsHubs", string.Empty);
            _bindings.Set("SettingsV10AppsCustomHubs", string.Empty);
            _bindings.Set("SettingsV10AppsPackages", string.Empty);
            _bindings.Set("SettingsV10AppsFilterInstalledSelected", false);
            _bindings.Set("SettingsV10AppsFilterAllSelected", false);
            _bindings.Set("SettingsV10AppsFilterPinnedSelected", false);
            _bindings.Set("SettingsV10AppsCustomHubsLabel", "Disable custom hubs");
            _bindings.Set("SettingsV10AssistantStatus", string.Empty);
            _bindings.Set("SettingsV10AssistantCatalogue", string.Empty);
            _bindings.Set("SettingsV10AssistantConversation", string.Empty);
            _bindings.Set("SettingsV10AssistantConfiguration", string.Empty);
            _bindings.Set("SettingsV10AssistantProactivity", string.Empty);
            _bindings.Set("SettingsV10AssistantLifecycle", string.Empty);
            _bindings.Set("SettingsV10AssistantSecondary", string.Empty);
            _bindings.Set("SettingsV10AssistantOutcome", string.Empty);
            _bindings.Set("SettingsV10TeamVisibilityStatus", string.Empty);
            _bindings.Set("SettingsV10TeamVisibilityOptions", string.Empty);
            _bindings.Set("SettingsV10TeamVisibilitySentence", string.Empty);
            _bindings.Set("SettingsV10TeamVisibilitySemantics", string.Empty);
            _bindings.Set("SettingsV10TeamVisibilityAllSelected", false);
            _bindings.Set("SettingsV10TeamVisibilityRelevantSelected", false);
            _bindings.Set("SettingsV10TeamVisibilityNoneSelected", false);
            return;
        }

        _bindings.Set("SettingsV10HavenStatus", _v10HavenBusy
            ? "Reading Haven browser runtime…"
            : _v10HavenMessage ?? "Address-row, browser-content, tools, inspector and New Tab sidebar state come from the shared V10 Haven runtime.");
        _bindings.Set("SettingsV10HavenModeExploreSelected", _v10HavenMode == "Explore");
        _bindings.Set("SettingsV10HavenModeWebSelected", _v10HavenMode == "Web");
        _bindings.Set("SettingsV10HavenModeFilesSelected", _v10HavenMode == "Files");
        _bindings.Set("SettingsV10HavenModeAskSelected", _v10HavenMode == "Ask");
        _bindings.Set("SettingsV10HavenDraftStatus", _v10HavenMessage ??
            "Choose a mode, edit the address draft, then submit. Mode changes preserve typed text without navigating or submitting.");
        _bindings.Set("SettingsV10HavenBookmarkLabel", _v10HavenBookmarked ? "★ Saved" : "☆ Bookmark");
        var row = _v10HavenRow;
        _bindings.Set("SettingsV10HavenLocation", row is null
            ? "Location has not been loaded yet."
            : $"Location: {row.CurrentMode} · draft \"{row.TypedText}\" · committed {row.LocationCommitted}");
        _bindings.Set("SettingsV10HavenDocument", row is null
            ? "Document identity has not been loaded yet."
            : $"Document: {row.DocumentTabTitle} · {row.SaveState} · primary action {row.PrimaryDocumentAction} · {row.SecondaryToolsDisclosure}");
        _bindings.Set("SettingsV10HavenBrowserSummary", _v10HavenBrowserView is null
            ? "Browser content state has not been loaded yet."
            : $"Content: {_v10HavenBrowserView.WebContentArea} · URL {_v10HavenBrowserView.DisplayedUrl} · profile {_v10HavenBrowserView.ActiveProfile} · backend {_v10HavenBrowserView.RenderingBackend} · {_v10HavenBrowserView.EffectiveEngineSelection} · split [{string.Join(" | ", _v10HavenBrowserView.SplitViewPair)}]");
        _bindings.Set("SettingsV10HavenToolsSummary", _v10HavenTools is null
            ? "Browser tools have not been loaded yet."
            : $"Tools: {string.Join(", ", _v10HavenTools.MenuItems)} · History: {string.Join(", ", _v10HavenTools.HistoryPreviewEntries)} · Bookmarks: {string.Join(" | ", _v10HavenTools.BookmarkedEntries)}");
        _bindings.Set("SettingsV10HavenInspectorSummary", _v10HavenInspector is null
            ? "Inspector has not been loaded yet."
            : $"{_v10HavenInspector.SelectedInspectorKind} · {_v10HavenInspector.HeaderTargetAddress} · tree [{string.Join(", ", _v10HavenInspector.TreeNodes)}] · query log [{string.Join(" | ", _v10HavenInspector.QueryLog)}]");
        _bindings.Set("SettingsV10HavenSidebarSummary", _v10HavenSidebar is null
            ? "New Tab sidebar state has not been loaded yet."
            : $"Sidebar groups [{string.Join(" | ", _v10HavenSidebar.GroupSeparators)}] · effective [{string.Join(", ", _v10HavenSidebar.EffectiveEntries)}] · removed [{string.Join(", ", _v10HavenSidebar.RemovedEntries)}] · removal preserves data={_v10HavenSidebar.RemovalDoesNotDeleteDestinationOrData}");
        var explore = _v10Explore;
        _bindings.Set("SettingsV10ExploreStatus", _v10ExploreMessage ??
            "Unified Explore greeting, search modes, shortcuts, background and migration state come from the shared V10 runtime.");
        _bindings.Set("SettingsV10ExploreWebSelected", _v10ExploreSearchMode == "Web Search");
        _bindings.Set("SettingsV10ExploreAskSelected", _v10ExploreSearchMode == "Ask AI");
        _bindings.Set("SettingsV10ExploreContentSelected", _v10ExploreSearchMode == "Search Your Content");
        _bindings.Set("SettingsV10ExploreEditShortcutLabel", _v10ExploreEditShortcuts ? "Done editing shortcuts" : "Edit shortcuts");
        _bindings.Set("SettingsV10ExploreClock", explore is null
            ? "Explore clock has not been loaded yet."
            : $"{explore.LocalTime} · {explore.LocalDate}");
        _bindings.Set("SettingsV10ExploreGreeting", explore is null
            ? string.Empty
            : $"{explore.Greeting} — {explore.SelectedWelcome}");
        _bindings.Set("SettingsV10ExploreSuggestions", explore is null
            ? "Suggestions have not been loaded yet."
            : $"Suggestions for {explore.CurrentSearchMode}: {string.Join(" · ", explore.CurrentSearchMode switch { "Web Search" => explore.WebModeSuggestions, "Ask AI" => explore.AskModeSuggestions, _ => explore.ContentModeSuggestions })}");
        _bindings.Set("SettingsV10ExploreShortcuts", explore is null
            ? "Shortcut cards have not been loaded yet."
            : $"Shortcuts: {string.Join(" | ", explore.ShortcutCards)} · {(_v10ExploreEditShortcuts ? "Edit mode: trailing menu and movement controls appear without covering labels." : "Activate a shortcut main area to open its target.")}");
        _bindings.Set("SettingsV10ExploreBackgroundSummary", explore is null
            ? "Background has not been loaded yet."
            : $"Background: {explore.SelectedBackground} · {explore.BackgroundPreview} · persists across New Tabs and restarts={explore.BackgroundPersistsAcrossNewTabAndRestarts} · independent Dashboard layout={explore.IndependentDashboardWidgetLayoutRetained}");
        _bindings.Set("SettingsV10ExploreCustomisation", explore is null
            ? string.Empty
            : "Customisation: no New Tab widget pickers, layout presets or widget configuration; shortcut and appearance controls retained; Dashboard exclusively owns configurable widgets; clock and greeting are fixed Explore identity; shortcut add/remove/edit/reorder keeps drag and keyboard alternatives and Dashboard-only widget resizing/placement.");
        _bindings.Set("SettingsV10ExploreMigration", explore is null
            ? string.Empty
            : $"Migration: {string.Join(" | ", explore.LegacyRouteResolutions)} · existing shortcut/background preferences retained; underlying records preserved when retiring New Tab widgets; Dashboard settings and supported widgets remain; suggestions never fabricate unavailable sources.");
        var dashboard = _v10Dashboard;
        _bindings.Set("SettingsV10DashboardStatus", _v10DashboardMessage ??
            "Dashboard layout, attention, Continue working and Planner/progress state come from the shared V10 runtime.");
        _bindings.Set("SettingsV10DashboardCustomiseLabel", _v10DashboardStatisticsVisible ? "Hide statistics" : "Show statistics");
        _bindings.Set("SettingsV10DashboardHeading", dashboard is null
            ? "Dashboard has not been loaded yet."
            : $"{dashboard.Heading} — {dashboard.Introduction} · Customise action: {dashboard.CustomiseAction}");
        _bindings.Set("SettingsV10DashboardSections", dashboard is null
            ? string.Empty
            : $"Default layout [{string.Join(" → ", dashboard.LayoutSections)}] · pending before statistics={dashboard.DefaultArrangementPendingBeforeStatistics} · supplementary statistics visible={dashboard.SupplementaryStatisticsVisible} · compact title/source/action tiles={dashboard.EachTileKeepsTitleSourceActionInCompactRegion}");
        _bindings.Set("SettingsV10DashboardAttention", dashboard is null
            ? string.Empty
            : $"Attention: {dashboard.AttentionTitle} — {dashboard.AttentionExplanation} · primary action '{dashboard.AttentionPrimaryAction}' resolves to {dashboard.AttentionTarget} · {dashboard.AttentionDismissAction} does not answer, grant permission or complete work.");
        _bindings.Set("SettingsV10DashboardContinue", dashboard is null
            ? string.Empty
            : $"Continue working: {string.Join(" | ", dashboard.ContinueWorkingEntries)} · {dashboard.MissingOrDeniedOutcome} · no empty replacement artifact={dashboard.NoEmptyReplacementArtifactForMissingOrDenied}");
        _bindings.Set("SettingsV10DashboardPlanner", dashboard is null
            ? string.Empty
            : $"Planner ({dashboard.PlannerTimezone} · {dashboard.PlannerSource}): {string.Join(" | ", dashboard.PlannerRecords)}");
        _bindings.Set("SettingsV10DashboardProgress", dashboard is null
            ? string.Empty
            : $"Progress: {string.Join(" | ", dashboard.ProgressTiles)} · open destinations: {string.Join(" | ", dashboard.StatisticOpenDestinations)}");
        var dashCustom = _v10DashCustom;
        _bindings.Set("SettingsV10DashCustomStatus", _v10DashCustomMessage ??
            "Dashboard customisation, live-tile freshness/retry and generative controls come from the shared V10 runtime.");
        _bindings.Set("SettingsV10DashGenContentLabel", _v10DashGeneratedContent ? "Disable generated content" : "Enable generated content");
        _bindings.Set("SettingsV10DashGenLayoutLabel", _v10DashGeneratedLayout ? "Disable generated layout" : "Enable generated layout");
        _bindings.Set("SettingsV10DashCustomControls", dashCustom is null
            ? "Dashboard customisation has not been loaded yet."
            : $"Sole Home widget surface={dashCustom.DashboardSoleHomeWidgetSurface} · Customise controls [{string.Join(", ", dashCustom.CustomiseControls)}] · widgets [{string.Join(", ", dashCustom.AvailableWidgets)}] · former New Tab types={dashCustom.WidgetPickerIncludesSupportedFormerNewTabTypes} · locked {dashCustom.LockedWidget} selectable/resists movement={dashCustom.LockedWidgetRemainsSelectableWhileResistingMovement} · {dashCustom.DashboardLayoutSave}");
        _bindings.Set("SettingsV10DashCustomTiles", dashCustom is null
            ? string.Empty
            : $"Live tiles: {string.Join(" | ", dashCustom.LiveTiles)} · scoped error/retry={dashCustom.EachLiveTileRetainsSourceFreshnessAndScopedErrorOrRetry} · last known visibly stale={dashCustom.LastKnownValueRemainsVisiblyStale} · refresh no repeat/false update={dashCustom.RefreshDoesNotRepeatConsequentialActions}/{dashCustom.RefreshDoesNotClaimAbsentSourceCompletedNewUpdate}");
        _bindings.Set("SettingsV10DashCustomGenerative", dashCustom is null
            ? string.Empty
            : $"Generative: content={dashCustom.GeneratedContentEnabled} · layout={dashCustom.GeneratedLayoutEnabled} · independent={dashCustom.GeneratedContentAndGeneratedLayoutIndependent} · briefing no rearrange={dashCustom.EnablingBriefingDoesNotAuthoriseRearrange} · layout no source access={dashCustom.EnablingLayoutSuggestionsDoesNotGrantNewSourceAccess} · tile '{dashCustom.GeneratedTile}' · sources/time={dashCustom.GeneratedTileIdentifiesSourcesAndUpdateTime}");
        _bindings.Set("SettingsV10DashCustomPreview", dashCustom is null
            ? string.Empty
            : $"Proposal: {dashCustom.LayoutProposalPreview} · {dashCustom.LayoutProposalRevert} · previewable/reversible={dashCustom.ProposedArrangementPreviewableAndReversible} · preview active={_v10DashPreviewActive}");
        var briefing = _v10Briefing;
        _bindings.Set("SettingsV10BriefingStatus", _v10BriefingMessage ??
            "Briefing destination, owner references, unread state, availability and scope come from the shared V10 runtime.");
        _bindings.Set("SettingsV10BriefingDestination", briefing is null
            ? "Briefing has not been loaded yet."
            : $"{briefing.DestinationName} · {briefing.DedicatedNewTabPlacement} · separate from Dashboard widgets and Explore suggestions={briefing.DedicatedDestinationSeparateFromDashboardWidgetsAndExploreSuggestions}");
        _bindings.Set("SettingsV10BriefingSections", briefing is null
            ? string.Empty
            : $"Sections: {string.Join(" | ", briefing.SourceSections)}");
        _bindings.Set("SettingsV10BriefingSources", briefing is null
            ? string.Empty
            : $"Owner references: {string.Join(" | ", briefing.OwnerSourceReferences)} · actual permitted={briefing.ReferencesActualPermittedOwnerRecords} · opens canonical={briefing.SelectingItemOpensCanonicalItem} · no duplicate inbox/calendar={briefing.CreatesNoDuplicateInboxesOrCalendarRecords} · {briefing.DuplicateStoreStatus}");
        _bindings.Set("SettingsV10BriefingUnread", briefing is null
            ? string.Empty
            : $"Unread: {string.Join(" | ", briefing.UnreadStates)} · actual where supported={briefing.ShowsActualUnreadWhereSourceSupports} · unsupported explicit={briefing.UnsupportedUnreadShownAsNotSupported} · visit does not mark all read={briefing.VisitingBriefingDoesNotMarkAllRead} · {briefing.VisitUnreadResult}");
        _bindings.Set("SettingsV10BriefingAvailability", briefing is null
            ? string.Empty
            : $"Availability: {string.Join(" | ", briefing.SourceAvailability)} · clearly identified={briefing.MissingDisconnectedUnavailableClearlyIdentified} · never no updates={briefing.UnavailableNeverShownAsNoUpdates} · routes [{string.Join(" | ", briefing.AvailabilityRoutes)}]");
        _bindings.Set("SettingsV10BriefingScope", briefing is null
            ? string.Empty
            : $"Scope: {briefing.ScopeStatement}");
        var apps = _v10AppsHubs;
        _bindings.Set("SettingsV10AppsStatus", _v10AppsMessage ??
            "Apps catalogue, pinned, launcher, standard/custom hubs and package management come from the shared V10 runtime.");
        _bindings.Set("SettingsV10AppsFilterInstalledSelected", _v10AppsFilter == "Installed");
        _bindings.Set("SettingsV10AppsFilterAllSelected", _v10AppsFilter == "All apps");
        _bindings.Set("SettingsV10AppsFilterPinnedSelected", _v10AppsFilter == "Pinned");
        _bindings.Set("SettingsV10AppsCustomHubsLabel", _v10AppsCustomHubs ? "Disable custom hubs" : "Enable custom hubs");
        _bindings.Set("SettingsV10AppsHeader", apps is null
            ? string.Empty
            : $"{apps.Heading} · {apps.SearchAction} · {apps.FiltersAction} · {apps.ManageAction} · compact header={apps.HeaderControlsCompactNoShortcutStrip} · no legacy hubs band={apps.NoLegacyYourHubsExploreHubsBandOrBuildProjectsChild} · Pinned then All apps={apps.ContentStartsPinnedThenAllApps}");
        _bindings.Set("SettingsV10AppsCatalogue", apps is null
            ? string.Empty
            : $"Catalogue: {string.Join(" | ", apps.CatalogueRows)} · icon/current name/purpose/state={apps.CatalogueShowsIconCurrentNamePurposeState} · no lower arrow strip={apps.PinnedTilesNoLowerArrowStrip} · no category pills={apps.NoIncidentalCategoryTotalPills} · unavailable named={apps.MissingImplementationUnavailableNamedUnavailable} · current names and older aliases={apps.CurrentNamesAndOlderRoutesPreserveIdentity}");
        _bindings.Set("SettingsV10AppsSearchSummary", apps is null
            ? string.Empty
            : $"Search: query '{apps.SearchQuery}' results [{(apps.SearchHasNoMatches ? "No matches: Clear search or Reset filters" : string.Join(" | ", apps.SearchResults))}] · filter {apps.CurrentFilter} · modes [{string.Join(", ", apps.FilterModes)}] · actual catalogue search={apps.SearchFiltersActualCatalogueByNameAndDescription} · filtering no mutation={apps.FilteringDoesNotChangeInstallPinOrHubMembership}");
        _bindings.Set("SettingsV10AppsPinned", apps is null
            ? string.Empty
            : $"Pinned: {string.Join(", ", apps.PinnedApps)} · separate ordered group={apps.PinnedAppsSeparateOrderedRowOrWrappingGroup} · pin updates same collection={apps.PinActionUpdatesSameCollection} · drag={apps.DraggingReordersTiles} · moves [{string.Join(", ", apps.AccessibleMoveCommands)}] · boundaries disabled={apps.UnavailableBoundaryMovesDisabled} · unpin placement only={apps.UnpinRemovesPlacementWithoutUninstallOrDocumentDeletion} · no arrow groups={apps.RemovedVisibleArrowButtonGroupsDoNotReturn}");
        _bindings.Set("SettingsV10AppsLauncher", apps is null
            ? string.Empty
            : $"Launcher: {apps.Launcher} · entries [{string.Join(", ", apps.LauncherEntryPoints)}] · direct new Haven tab={apps.SelectingAppOpensNewHavenTabDirectlyAtCanonicalStart} · no replace/Explore first={apps.DoesNotReplaceExistingTabOrCreateExploreTabFirst} · ordinary plus Explore={apps.OrdinaryPlusOpensExplore} · dismiss no tab/focus={apps.DismissalCreatesNoTabRestoresAppropriateFocus} · anchored/viewport/keyboard/accessibility={apps.AnchoredViewportKeyboardAccessibilityContracts} · unavailable not launchable={apps.UnavailableAppsNotRepresentedLaunchable} · drag edit/keyboard/insertion={apps.LauncherDragLayoutEditingModeWithKeyboardMoveAndInsertionFeedback} · same saved arrangement={apps.BothLauncherEntryPointsUseSameSavedArrangement} · reorder no ownership/hub={apps.ReorderingDoesNotAlterInstallOwnershipOrHubMembership} · refinement '{apps.LauncherRefinementNote}'");
        _bindings.Set("SettingsV10AppsHubs", apps is null
            ? string.Empty
            : $"Standard hubs: {string.Join(", ", apps.StandardHubs)} · chapter mappings [{string.Join(" | ", apps.HubChapterMappings)}] · app count/member apps={apps.HubViewShowsAppCountAndMemberApps} · hub change preserves search/arrangement={apps.ChangingHubPreservesSearchAndSelectedArrangement}");
        _bindings.Set("SettingsV10AppsCustomHubs", apps is null
            ? string.Empty
            : $"Custom hubs enabled={apps.CustomArrangementEnabled} · names [{string.Join(", ", apps.CustomHubNames)}] · controls [{string.Join(", ", apps.CustomiseHubsControls)}] · multi-hub={apps.AppMayAppearInMultipleHubs} · removal no uninstall={apps.RemovingMembershipOrHubDoesNotUninstallApps} · off shows standard/preserves custom={apps.TurningOffShowsStandardPreservesSavedCustomArrangement}");
        _bindings.Set("SettingsV10AppsPackages", apps is null
            ? string.Empty
            : $"Packages: states [{string.Join(", ", apps.PackageStates)}] · canonical installed-app surface={apps.ManageAppsOpensCanonicalInstalledAppManagementSurface} · distinct states={apps.PackageActionsReflectDistinctRealStates} · install failure '{apps.InstallFailureRecovery}' · uninstall '{apps.UninstallScope}'");
    }

    private void RefreshV10AssistantBindings()
    {
        var assistant = _v10Assistant;
        _bindings.Set("SettingsV10AssistantStatus", _v10AssistantMessage ??
            "Assistant catalogue, conversation, configuration boundaries, proactivity, lifecycle and secondary conversations come from the shared V10 runtime.");
        _bindings.Set("SettingsV10AssistantCatalogue", assistant is null
            ? "Assistant contract has not been loaded yet."
            : $"Catalogue: cards three across wide={assistant.CatalogueRoundedCardsThreeAcrossWide} · portrait/name/role/state/context={assistant.CardPortraitOrMarkerBesideBoldNameSmallerRoleStateAndContext} · separate Main row Open up-right arrow={assistant.VisuallySeparatedMainRowMarkerAndMainLabelLeftOpenUpRightArrowRight} · Configure sliders/Conversations speech bubbles={assistant.ConfigureSlidersAndConversationsSpeechBubblesLowerActionRow} · Create Assistant plus header={assistant.CreateAssistantLabelledPlusUpperRightHeader} · Manage dropdown/Lifecycle & proactivity={assistant.ManageIdentitySelectedAssistantDropdownBesideLifecycleProactivity} · archived own group={assistant.ArchivedIdentitiesOwnManagementGroup} · distinct from task/delegated run={assistant.AssistantDistinctFromTaskOrDelegatedRun}");
        _bindings.Set("SettingsV10AssistantConversation", assistant is null
            ? string.Empty
            : $"Conversation layout: compact identity row [{string.Join(" | ", assistant.ConversationIdentityRow)}] · visible Workspace then icon ellipsis menu={assistant.VisibleWorkspaceTextButtonRightPaneIconThenIconOnlyEllipsisConversationOptions} · right-aligned Configure/permissions menu={assistant.EllipsisMenuVerticalBelowRightAlignedConfigureAndConversationPermissionsRows} · soft hover/open={assistant.EllipsisSoftBackgroundOnHoverOrOpen} · Workspace pane [{string.Join(", ", assistant.WorkspacePaneContents)}] closed default/remembers per Assistant/highlights while open={assistant.WorkspacePaneHasXBesideHeadingStartsClosedRemembersPerAssistantHighlightsWhileOpen} · narrow dismissible overlay={assistant.NarrowWorkspacePaneDismissibleOverlay} · closing preserves draft/active work={assistant.ClosingPanePreservesDraftActiveConversationOngoingWork} · Escape focus restore={assistant.EscapeClosesRelevantMenuOrOverlayReturnsFocusToControl}");
        _bindings.Set("SettingsV10AssistantConfiguration", assistant is null
            ? string.Empty
            : $"Configuration: header [{string.Join(" | ", assistant.ConfigurationHeader)}] · tabs [{string.Join(", ", assistant.ConfigurationTabs)}] accent-tinted={assistant.ActiveTabRoundedAccentTintedFill} · Identity [{string.Join(", ", assistant.IdentityPanelFields)}] · Resources [{string.Join(", ", assistant.ResourcesPanelFields)}] · Memory & model [{string.Join(", ", assistant.MemoryModelPanelFields)}] · labels above soft inputs/focus outline={assistant.LabelsAboveSoftFilledInputsDropdownsFocusAccentOutline} · save validation/new revision/same identity/previous attributable={assistant.SaveValidatesAndSavesNewDefinitionRevisionSameIdentityPreviousAttributable} · discard only patch={assistant.DiscardAbandonsOnlyUnsavedPatch} · shared owners [{string.Join("; ", assistant.SharedConfigurationOwners)}] reuse distinct owner/revision/activation/scope={assistant.SharedConfigReusesCommonComponentsRetainsDistinctOwnerRevisionActivationScope} · inherited vs overridden/effective restrictions={assistant.DisplaysInheritedVersusOverriddenValuesAndEffectiveRestrictions} · Basic/Advanced/Expert/specialist/model-role={assistant.PreservesSpaceBuilderBasicAdvancedExpertAssistantSpecialistCapabilitiesAndModelRoleSemantics}");
        _bindings.Set("SettingsV10AssistantProactivity", assistant is null
            ? string.Empty
            : $"Proactivity: {assistant.ProactivityPanel} panel · fields [{string.Join(" | ", assistant.ProactivityFields)}] · first row rule + scheduler help left/checkbox right={assistant.ProactivityFirstRowEnableRuleSchedulerHelpLeftCheckboxRight} · Trigger/Scheduled time+Timezone/Scope+Destination/Quiet hours layout={assistant.ProactivityTriggerFullWidthThenScheduledTimeTimezoneThenScopeDestinationThenQuietHours} · narrow stack={assistant.ProactivityControlsStackOnNarrowScreens} · persistent missing-scheduler warning/inactive={assistant.PersistentWarningStatusPanelIdentifiesMissingSchedulerLeavesAutomaticExecutionInactive} · header Save saves rule={assistant.SaveDefinitionRemainsHeaderAndSavingSavesRuleConfiguration} · no unrelated access/no missed event replay={assistant.EnablingRuleDoesNotGrantUnrelatedAccessOrReplayEveryMissedEvent} · eligible pending deliberate continuation={assistant.EligiblePendingWorkRemainsAvailableForDeliberateContinuation}");
        _bindings.Set("SettingsV10AssistantLifecycle", assistant is null
            ? string.Empty
            : $"Lifecycle: header identity/Current state panel={assistant.LifecycleNamesIdentityInPageHeaderCurrentStatePanelBelow} · rounded badge then Action [{string.Join(", ", assistant.LifecycleActionOptions)}] · explanation changes with selection={assistant.ExplanationBoxImmediatelyUnderDropdownChangesWithSelection} · filled Review/Make available={assistant.FilledReviewActionButtonFollowsExplanationAndPausedOrDisabledShowsMakeAvailableBeside} · centred confirmation identity/scope={assistant.ReviewOpensCentredConfirmationNamingIdentityAndAffectedConversationScope} · X upper right/Cancel before Confirm footer={assistant.ConfirmationHasXUpperRightAndCancelBeforeConfirmBottomRightFooter} · Pause retains work/Disable prevents auto/Archive discovery/Delete identity-private preserving shared={assistant.PauseRetainsWorkRecordsDisablePreventsNewAutomaticInitiationsArchiveChangesDiscoveryDeleteAppliesIdentityPrivateDataScopePreservingSharedArtifacts} · available again no replay={assistant.MakingAvailableAgainDoesNotReplayPastEffects}");
        _bindings.Set("SettingsV10AssistantSecondary", assistant is null
            ? string.Empty
            : $"Secondary conversations: {assistant.ConversationManagerPanel} · rows [{string.Join(" | ", assistant.ConversationManagerRows)}] · row Open up-right arrow={assistant.MainAndActiveSecondaryRowsBoldTitleSmallerContextLeftOpenUpRightArrowRight} · Main permanent badge/no Archive={assistant.MainPermanentWithDistinctBadgeNoOrdinaryArchive} · secondary Rename/Archive after Open={assistant.SecondaryRowsKeepRenameAndArchiveVisibleAfterOpen} · New conversation title + Create conversation plus under same Assistant={assistant.NewConversationTitleFieldBesideFilledCreateConversationPlusButtonCreatesSecondaryUnderSameAssistant} · Archived panel Restore right edge={assistant.SeparateArchivedConversationsPanelBelowWithRestoreAtRightEdge} · opening restores own messages/draft={assistant.OpeningConversationRestoresThatThreadsMessagesAndOwnUnsentDraftNotTransferringAnotherDraft}");
        _bindings.Set("SettingsV10AssistantOutcome", assistant is null
            ? string.Empty
            : $"Assistant identity {assistant.AssistantId} · logical state {assistant.LogicalState} (logical readiness does not imply physical model residency={assistant.LogicalReadinessDoesNotImplyPhysicalModelResidency}) · persistent identities/ongoing goals under THR-04={assistant.PersistentIdentitiesAndOngoingGoalsUnderThr04} · all contract sections satisfied={assistant.AssistantIdentityCatalogueCardsManageCreateDistinctFromTaskSatisfied && assistant.AssistantConversationCompactRowWorkspacePaneOptionsMenuResponsiveFocusSatisfied && assistant.AssistantConfigurationHeaderTabsPanelsValidationRevisionDiscardSharedBoundariesSatisfied && assistant.AssistantProactivityLayoutSchedulerInactiveNoAccessGrantNoReplayPendingContinuationSatisfied && assistant.AssistantLifecycleStatesReviewConfirmSemanticsPreserveSharedNoReplaySatisfied && assistant.AssistantSecondaryConversationsMainBadgeCreateArchiveRestorePerThreadDraftSatisfied}.");
    }

    private void RefreshV10TeamVisibilityBindings()
    {
        var team = _v10TeamVisibility;
        _bindings.Set("SettingsV10TeamVisibilityStatus", _v10TeamVisibilityMessage ??
            "Team message visibility choices come from the canonical V10 Assistant catalogue contract.");
        _bindings.Set("SettingsV10TeamVisibilityOptions", team is null
            ? "Team message visibility has not loaded yet."
            : $"Team message visibility group [{string.Join(", ", team.VisibilityOptions)}] · selected '{team.SelectedVisibility}' filled primary others softer secondary={team.SelectedChoiceFilledPrimaryOthersSofterSecondary} · buttons visible not hover-only={team.ButtonsRemainVisibleNotHoverOnly} · persists across close/reopen={team.PersistsAcrossCloseReopen}");
        _bindings.Set("SettingsV10TeamVisibilitySentence", team is null
            ? string.Empty
            : $"Current selection sentence: Team message visibility is {team.SelectedVisibility}. This filters team message presentation only; consequential activity records unchanged={team.DoesNotRemoveConsequentialActivityRecords}; team membership unchanged={team.DoesNotChangeTeamMembership}; another Assistant private memory not shared={team.DoesNotShareAnotherAssistantPrivateMemory}; identity configuration and conversation permissions available independently={team.IdentityConfigurationAndConversationPermissionsAvailableIndependently}.");
        _bindings.Set("SettingsV10TeamVisibilitySemantics", team is null
            ? string.Empty
            : $"Team visibility contract satisfied={team.TeamVisibilityHorizontalLabelledAllRelevantNoneSelectedPrimarySentenceVisibleNotHoverSatisfied && team.FiltersPresentationPreservesActivityMembershipPrivateMemoryIdentityAndPermissionsIndependentSatisfied}.");
        _bindings.Set("SettingsV10TeamVisibilityAllSelected", _v10TeamVisibilitySelected == "All");
        _bindings.Set("SettingsV10TeamVisibilityRelevantSelected", _v10TeamVisibilitySelected == "Relevant");
        _bindings.Set("SettingsV10TeamVisibilityNoneSelected", _v10TeamVisibilitySelected == "None");
    }

    private void MaybeScheduleV10HavenBrowserLoad()
    {
        if (_category != "haven-tabs-address" || V10HavenBrowser is null || !_active || _work.IsRetiring)
        {
            _v10HavenLoaded = false;
            return;
        }
        if (_v10HavenLoaded || _v10HavenScheduled) return;
        _v10HavenScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _v10HavenScheduled = false;
            if (!_active || _work.IsRetiring || _category != "haven-tabs-address" ||
                V10HavenBrowser is null || _v10HavenLoaded) return;
            _v10HavenLoaded = true;
            _ = RunV10HavenBrowserActionAsync("SettingsV10HavenRefresh", null, CancellationToken.None);
        }, DispatcherPriority.Background);
    }
}
