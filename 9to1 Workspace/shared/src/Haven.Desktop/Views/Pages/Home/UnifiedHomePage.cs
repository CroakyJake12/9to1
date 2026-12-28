using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Shell;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>The same Home views serve Home and New Tab. This is a content page,
/// not another shell or tab/session authority. Services remain owned by composition.</summary>
internal sealed partial class UnifiedHomePage : UserControl, ICuiActionDispatcher, ICuiActionAvailability
{
    private static readonly AppContentAddress DashboardAddress = AppContentAddress.Parse("browse://home/dashboard");
    private static readonly AppContentAddress AccountSettingsAddress = AppContentAddress.Parse("browse://home/settings/settings-account");
    private static readonly AppContentAddress AssistantsAddress = SpacesBrowseAppContentSession.CreateAssistantRouteAddress(null);

    private readonly BrowseAppContentRequest _request;
    private readonly IModeRegistry _modes;
    private readonly Func<NewDashboardPage> _createDashboard;
    private readonly Func<HomeDiscoverPage> _createDiscover;
    private readonly Func<HomeEventsDestinationPage>? _createEvents;
    private readonly Func<HomeSettingsDestinationPage>? _createSettings;
    private readonly Func<HomeLibraryDestinationPage>? _createLibrary;
    private readonly Func<HomeExploreDestinationPage>? _createExplore;
    private readonly Func<HomeSpecialistsDestinationPage>? _createSpecialists;
    private readonly HomeSavedModelPreferences? _savedModels;
    private readonly Func<BrowseNavigationIntent, Task, bool> _queue;
    private readonly Func<string, CancellationToken, Task<AppContentAddress>> _prepareAiDraft;
    private readonly bool _aiAvailable;
    private readonly bool _assistantsAvailable;
    private readonly DesktopOriginalWorkLifetime _work;
    private IDisposable? _interfaceScaleObservation;
    private double _interfaceScale = 1;
    private readonly CuiThemePreferenceContext? _interfaceTheme;
    private readonly CuiControlLoader _loader, _appsLoader;
    private readonly Border _viewport = new();
    private readonly TextBlock _heading = new(), _status = new();
    private readonly TextBlock _newTabTime = new(), _newTabDate = new();
    private readonly TextBlock _newTabAiUnavailable = new();
    private readonly TextBox _search = new();
    private readonly Button _newTabGo = new();
    private readonly DispatcherTimer? _newTabClock;
    private readonly HomeAppsCuiBindings _appsBindings;
    private readonly HomeRailCuiBindings _railBindings;
    private readonly bool _filesAvailable;
    private readonly CuiKeyboardTooltipHost _keyboardTooltips;
    private HomeAppsViewState _appsState = HomeAppsViewState.Empty;
    private IReadOnlyList<HomeAppItem> _appsCatalogue = [];
    private CuiContainerControl? _searchRow;
    private CuiContainerControl? _newTabShortcuts;
    private (string Query, AppContentAddress Address)? _preparedAiDraft;
    private bool _preparingAiDraft;
    private NewDashboardPage? _dashboard;
    private HomeDiscoverPage? _discover;
    private HomeEventsDestinationPage? _events;
    private HomeSettingsDestinationPage? _settings;
    private HomeLibraryDestinationPage? _library;
    private HomeExploreDestinationPage? _explore;
    private HomeSpecialistsDestinationPage? _specialists;
    private Control? _appsView;
    private string _section;
    private string _settingsReturnSection = "apps";
    private long _selection;
    private Task? _initialization;
    private Task<bool>? _preparation;
    private readonly List<Task> _stopSources = [];
    private bool _stopped;
    private bool _stopping;

    internal UnifiedHomePage(BrowseAppContentRequest request, IModeRegistry modes,
        Func<NewDashboardPage> createDashboard, Func<HomeDiscoverPage> createDiscover,
        Func<BrowseNavigationIntent, Task, bool> queue,
        Func<string, CancellationToken, Task<AppContentAddress>> prepareAiDraft, bool aiAvailable = true,
        Func<HomeEventsDestinationPage>? createEvents = null,
        Func<HomeSettingsDestinationPage>? createSettings = null,
        Func<HomeLibraryDestinationPage>? createLibrary = null,
        NewTabLayoutPreferences? newTabLayout = null, NewTabWidgetSources? newTabWidgets = null,
        bool assistantsAvailable = false, Func<ModeDefinition, bool>? shortcutAppAvailable = null,
        CuiThemePreferenceContext? interfaceTheme = null, IPinRepository? appPins = null,
        HomeAppHubPreferences? appHubs = null, Func<CancellationToken, Task>? admitAppChange = null,
        Func<HomeExploreDestinationPage>? createExplore = null, Func<HomeSpecialistsDestinationPage>? createSpecialists = null,
        HomeSavedModelPreferences? savedModels = null, bool filesAvailable = false,
        HavenLayoutPreferences<HomeSidebarLayout>? sidebarPreferences = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        _request = request; _modes = modes; _createDashboard = createDashboard;
        _createDiscover = createDiscover; _queue = queue; _createEvents = createEvents; _createSettings = createSettings; _createLibrary = createLibrary; _prepareAiDraft = prepareAiDraft; _aiAvailable = aiAvailable;
        _createExplore = createExplore; _createSpecialists = createSpecialists;
        _savedModels = savedModels;
        _filesAvailable = filesAvailable;
        _section = request.Address.Authority switch
        {
            _ when UnifiedHomeContentFactory.IsExploreLocation(request.Address) => "newtab",
            "home" when HomeSettingsCatalog.IsSettingsAddress(request.Address) => "settings",
            "home" when request.Address.ResourceSegments.SequenceEqual(new[] { "hubs", "customise" }) => "hubs-customise",
            _ when request.Address.ResourceSegments.Count == 1 &&
                request.Address.ResourceSegments[0] is "briefing" or "dashboard" or "models" or "events" or "library" or "hubs" or "explore" or "specialists" => request.Address.ResourceSegments[0],
            _ => "apps"
        };
        if (_section == "newtab")
        {
            _settingsReturnSection = "newtab";
            _newTabClock = new DispatcherTimer(DispatcherPriority.Background);
            _newTabClock.Tick += OnNewTabClockTick;
        }
        _work = new(StopAsync, CleanupAsync);
        _interfaceTheme = interfaceTheme;
        _interfaceScale = interfaceTheme?.Current.Accessibility.DisplayScale ?? 1;
        _loader = CreateHomeInterfaceLoader();
        _appsBindings = new(() => _appsState, DispatchAppsCommandAsync);
        // The apps surface uses a per-page captured registry: its image resolver reconciles each actual
        // rendered brand target against THIS page's bindings, so multiple Home/New Tab pages never
        // register each other's targets. The loader is ( after the bindings exist so the coordinator
        // can be captured. All brand observations are retired before loader teardown (see StopAsync).
        _appsLoader = CreateHomeInterfaceLoader(_appsBindings);
        RegisterHomeApps(appPins, appHubs, admitAppChange);
        _assistantsAvailable = assistantsAvailable;
        _shortcutAppAvailable = shortcutAppAvailable;
        _railBindings = new(() => _section, _createSettings is not null, _filesAvailable, _assistantsAvailable,
            _createExplore is not null, _createSpecialists is not null, _createLibrary is not null,
            _createEvents is not null, sidebarPreferences is not null);
        _sidebarPreferences = sidebarPreferences;
        if (sidebarPreferences?.Current is { } sidebar) _railBindings.Apply(sidebar.Value);
        using var stream = typeof(UnifiedHomePage).Assembly.GetManifestResourceStream("Haven.Desktop.Home.Unified.cui")
            ?? throw new InvalidDataException("The shared Home document is missing.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "UnifiedHome.cui");
        if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The shared Home document is invalid. " + string.Join(" ", parser.Diagnostics.Diagnostics));
        _loader.SetActionDispatcher(this);
        _loader.SetBindingContext(_railBindings);
        _loader.BindAuthoredControl("home-search-row", _ => _searchRow = new("Vertical Stack"));
        _loader.BindAuthoredControl("home-content", _ => _viewport);
        _loader.BindAuthoredControl("home-heading", _ => _heading);
        _loader.BindAuthoredControl("home-status", _ => _status);
        _loader.BindAuthoredControl("home-search", _ => _search);
        _loader.BindAuthoredControl("home-submit", _ => _newTabGo);
        RegisterExplorePreview();
        _loader.BindAuthoredControl("home-explore-greeting", _ => _greeting);
        _loader.BindAuthoredControl("home-newtab-ai-unavailable", _ => _newTabAiUnavailable);
        _loader.BindAuthoredControl("home-newtab-time", _ => _newTabTime);
        _loader.BindAuthoredControl("home-newtab-date", _ => _newTabDate);
        _loader.BindAuthoredControl("home-newtab-shortcuts", _ => _newTabShortcuts = new("Grid"));
        RegisterNewTabCustomisation(newTabLayout);
        RegisterNewTabShortcuts();
        var loaded = _loader.TryLoad(document);
        if (loaded.Root is null || loaded.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The shared Home document could not be rendered. " + string.Join(" ", loaded.Diagnostics));
        _loader.WireBindings(loaded.Root);
        // Bounded canonical CUI keyboard-focus tooltip capability: authored rail tooltips gain real
        // keyboard-focus visibility (same retained popup/transparency seam) for this Home surface.
        _keyboardTooltips = CuiKeyboardTooltipHost.Attach(loaded.Root);
        SelectSearchMode(ExploreMode.Web, focus: false);
        RefreshNewTabSearchActions();
        Content = loaded.Root;
        SizeChanged += (_, args) => RefreshInterfaceViewport(args.NewSize.Width);
        if (_newTabClock is not null && _newTabShortcuts is not null)
            _newTabShortcuts.SizeChanged += OnNewTabShortcutsSizeChanged;
        _search.TextChanged += OnSearchTextChanged;
        _search.KeyDown += OnSearchKey;
        AddHandler(KeyDownEvent, OnHomeNavigationKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _status.PropertyChanged += OnHomeStatusChanged;
        RefreshInterfaceViewport(Bounds.Width);
        if (_sidebarPreferences is not null) _sidebarPreferences.Committed += SidebarChanged;
    }

    private CuiControlLoader CreateHomeInterfaceLoader(IHomeBrandObservationCoordinator? branding = null)
    {
        var loader = new CuiControlLoader(HomeAppsCuiDocument.CreateControlRegistry(branding));
        if (_interfaceTheme is { } theme) loader.SetThemePreferenceContext(theme);
        return loader;
    }

    internal Task? OriginalInitialization => _initialization;
    internal Task? OriginalClose => _work.OriginalClose;
    internal bool IsAlive => !_work.IsRetiring && !_stopping;
    // The host tab describes the admitted visible destination, not a second navigation owner.
    internal string TabTitle => _section switch
    {
        "models" => _discover?.PageTitle ?? "Discover",
        "settings" => _settings?.CategoryTitle ?? "Settings",
        "newtab" when _request.Address.Authority == "home" => "Explore",
        _ => HeadingFor(_section)
    };
    internal AppContentAddress CurrentLocation
    {
        get
        {
            if (_request.Address.Authority != "home") return _request.Address;
            return _section switch
            {
                "settings" when _settings is not null => _settings.Location,
                "library" when _library is not null => _library.Location,
                "apps" => AppContentAddress.Parse("browse://home/apps"),
                "newtab" => _request.Address,
                "hubs-customise" => AppContentAddress.Parse("browse://home/hubs/customise"),
                "explore" => AppContentAddress.Parse("browse://home/explore"),
                "models" or "specialists" or "hubs" or "events" or "library" or "dashboard" or "briefing"
                    => AppContentAddress.Parse("browse://home/" + _section),
                _ => _request.Address
            };
        }
    }

    internal event EventHandler? TabTitleChanged;
    internal Task WhenActionsIdleAsync() => Task.WhenAll(
        _loader.WhenActionsIdleAsync(), _appsLoader.WhenActionsIdleAsync(),
        WhenNewTabCustomisationActionsIdleAsync(), WhenWidgetActionsIdleAsync(), WhenShortcutPickerActionsIdleAsync(),
        WhenHubActionsIdleAsync(), _shortcutReorderAction, _shortcutContextAction, _appPinAction);

    internal Task InitializeAsync(CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        return _initialization ?? _work.RunAsync(async original =>
        {
            await SelectAsync(_section, original, cancellationToken);
            if (original.IsAcceptedPublicationCurrent && HomeSettingsCatalog.IsNewTabCustomisationAddress(_request.Address) &&
                NewTabCustomisationActionAvailable(NewTabCustomisationPrefix + "open"))
                OpenNewTabCustomisation();
        }, task => _initialization = task);
    }

    public bool? IsActionAvailable(string command) => IsAlive && (
        command.StartsWith(NewTabCustomisationPrefix, StringComparison.Ordinal) ? NewTabCustomisationActionAvailable(command) :
        command.StartsWith(NewTabShortcutPrefix, StringComparison.Ordinal) ? NewTabShortcutActionAvailable(command) :
        command.StartsWith(widgetActionPrefix, StringComparison.Ordinal) ? IsNewTabWidgetActionAvailable(command) :
        command == "home.manage-apps" ? _createSettings is not null && (_section is "apps" or "hubs" or "hubs-customise") :
        _appsBindings.IsActionAvailable(command) is { } appAction
            ? (_section is "apps" or "hubs" or "hubs-customise") && appAction :
        command == "home.events"
        ? _createEvents is not null : command is "home.settings" or "home.account" ? _createSettings is not null :
        command == "home.edit-sidebar" ? _sidebarPreferences is not null && _createSettings is not null :
        command == "home.open-sidebar-link" ? _sidebarPreferences is not null :
        command == "home.files" ? _filesAvailable :
        command == "home.library" ? _createLibrary is not null :
        command is "home.navigate" or "home.briefing" or "home.open-navigation" or "home.dismiss-navigation" or "home.explore" ? true :
        command is "home.briefing-open" or "home.refresh-briefing" ? _section == "briefing" && !_readingBriefing :
        command == "home.guide" ? _createExplore is not null :
        command == "home.specialists" ? _createSpecialists is not null :
        command == "home.assistants" ? _assistantsAvailable :
        command is "home.ask-ai" or "home.search-web" or "home.search-content" or "home.suggestion" or "home.recent" or "home.dismiss-suggestions"
            ? _section == "newtab" && !_preparingAiDraft : command is
        "home.apps" or "home.dashboard" or "home.models" or "home.newtab" or "home.submit" or
        "home.mesh" or
        "home.open-app" or "home.set-app-query" or "home.clear-app-query");

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsNewTabCustomising && command is "home.edit-sidebar" or "home.open-sidebar-link" or "home.navigate" or "home.settings" or "home.account" or "home.submit" or "home.guide")
            return ValueTask.CompletedTask;
        if (command == "home.navigate")
        {
            if (parameter is not string key || _railBindings.Find(key) is not { } item) return ValueTask.CompletedTask;
            if (item.BuiltIn) command = "home." + item.Key;
            else { command = "home.open-sidebar-link"; parameter = item; }
        }
        if (IsActionAvailable(command) != true) throw new InvalidOperationException("This Home action is unavailable.");
        if (command is "home.open-navigation" or "home.dismiss-navigation")
        {
            ShowHomeNavigation(command == "home.open-navigation");
            return ValueTask.CompletedTask;
        }
        if (_railBindings.DrawerOpen) _railBindings.SetDrawer(false);
        return new(_work.RunAsync(async original =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
            switch (command)
            {
                case var _ when command.StartsWith(NewTabCustomisationPrefix, StringComparison.Ordinal):
                    await DispatchNewTabCustomisationAsync(command, parameter, original, linked.Token); break;
                case var _ when command.StartsWith(NewTabShortcutPrefix, StringComparison.Ordinal):
                    await DispatchNewTabShortcutAsync(command, parameter, original, linked.Token); break;
                case var _ when command.StartsWith(widgetActionPrefix, StringComparison.Ordinal):
                    await DispatchNewTabWidgetAsync(command, parameter, original, linked.Token); break;
                case "home.edit-sidebar":
                    Queue(AppContentAddress.Parse("browse://home/settings/settings-sidebar"), original, newTab: true);
                    break;
                case "home.open-sidebar-link":
                    if (parameter is HomeSidebarItem item)
                        await OpenSidebarLinkAsync(item, original, linked.Token);
                    break;
                case "home.refresh-briefing":
                    var generation = _selection;
                    original.BindPublicationGuard(() => IsAlive && generation == _selection && _section == "briefing");
                    await RefreshBriefingAsync(original, linked.Token);
                    break;
                case "home.briefing-open":
                    if (parameter is AppContentAddress target && _briefingLinks.Any(link => ReferenceEquals(link, target)))
                        Queue(target, original, newTab: true);
                    break;
                case "home.dashboard":
                    await OpenDashboardAsync(original, linked.Token);
                    break;
                case "home.apps": case "home.models": case "home.specialists": case "home.briefing":
                    if (_request.Address.Authority == "newtab")
                        Queue(AppContentAddress.Parse("browse://home/" + command[5..]), original, newTab: false);
                    else await SelectAsync(command[5..], original, linked.Token);
                    break;
                case "home.guide": await SelectAsync("explore", original, linked.Token); break;
                case "home.explore":
                case "home.newtab":
                    if (_newTabClock is not null)
                    {
                        if (_section != "newtab") await SelectAsync("newtab", original, linked.Token);
                        FocusAfterSelection(() => _search.Focus(NavigationMethod.Tab));
                    }
                    else Queue(AppContentAddress.Parse("browse://newtab"), original, newTab: false);
                    break;
                case "home.events":
                    if (_createEvents is null) throw new InvalidOperationException("The Home Events source is unavailable.");
                    await SelectAsync("events", original, linked.Token); break;
                case "home.settings":
                    if (_createSettings is null) throw new InvalidOperationException("The Home Settings owner is unavailable.");
                    if (_request.Address.Authority == "newtab") Queue(AppContentAddress.Parse("browse://home/settings"), original, false);
                    else
                    {
                        if (_section != "settings") _settingsReturnSection = _section;
                        await SelectAsync("settings", original, linked.Token);
                        if (original.IsAcceptedPublicationCurrent)
                            FocusAfterSelection(() => _settings?.FocusCategory());
                    }
                    break;
                case "home.files":
                    Queue(AppContentAddress.Parse("9to1://files"), original, newTab: true);
                    break;
                case "home.library":
                    if (_createLibrary is null) throw new InvalidOperationException("The Home Library owner is unavailable.");
                    if (_request.Address.Authority == "newtab") Queue(AppContentAddress.Parse("browse://home/library"), original, false);
                    else await SelectAsync("library", original, linked.Token);
                    break;
                case "home.account": Queue(AccountSettingsAddress, original, newTab: true); break;
                case "home.assistants": Queue(AssistantsAddress, original, newTab: true); break;
                case "home.submit": await SubmitExploreAsync(original, linked.Token); break;
                case "home.search-web": SelectSearchMode(ExploreMode.Web); break;
                case "home.ask-ai": SelectSearchMode(ExploreMode.Ask); break;
                case "home.search-content": SelectSearchMode(ExploreMode.Content); break;
                case "home.suggestion": ApplySuggestion(parameter); break;
                case "home.recent": OpenExploreSuggestion(original, parameter); break;
                case "home.dismiss-suggestions":
                    _dismissedSuggestions.Add(_exploreMode);
                    RefreshNewTabSearchActions();
                    break;
                case "home.open-app":
                    if (TryResolveAppRoute(parameter as string, out var appAddress)) Queue(appAddress, original);
                    else UpdateAppsState("That exact app cannot be opened in this profile. Choose an available app from the current list.");
                    break;
                case "home.set-app-query": SetAppsQuery(parameter as string); break;
                case "home.clear-app-query": SetAppsQuery(string.Empty); break;
                case "home.app-filters": OpenAppFilters(); break;
                case "home.app-filter": await SetAppFilterAsync(parameter as string, original, linked.Token); break;
                case "home.app-pin": await ChangeAppPinAsync(parameter as string, null, original, linked.Token); break;
                case "home.app-move-earlier": await ChangeAppPinAsync(parameter as string, -1, original, linked.Token); break;
                case "home.app-move-later": await ChangeAppPinAsync(parameter as string, 1, original, linked.Token); break;
                case "home.manage-apps": Queue(AppContentAddress.Parse("browse://home/settings/settings-apps"), original); break;
                case "home.explore-hubs": await ShowHomeHubsAsync(original, linked.Token); break;
                case var _ when HomeAppsCuiBindings.IsHubCommand(command):
                    await DispatchHomeHubCommandAsync(command, parameter, original, linked.Token); break;
                case "home.mesh": Queue(AppContentAddress.Parse("9to1://mesh"), original); break;
                default: Queue(AppContentAddress.Parse("9to1://home/" + command[5..]), original); break;
            }
        }));
    }

    private static string HeadingFor(string section) => section switch
    {
        "newtab" => "Explore", "models" => "Models", "dashboard" => "Dashboard", "briefing" => "Briefing",
        "hubs" => "Hubs", "hubs-customise" => "Your arrangement",
        "explore" => "Explore", "specialists" => "Specialists",
        "events" => "Events", "settings" => "Settings", "library" => "Library", _ => "Apps"
    };

    private async Task SelectAsync(string section, DesktopOriginalWorkLifetime.Original original, CancellationToken token,
        string? focusRailButton = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        var generation = ++_selection;
        original.BindPublicationGuard(() => IsAlive && generation == _selection);
        original.DemandPublication();
        // The authored launcher is prepared BEFORE any previous surface is touched. A failed
        // publication must not leave the prior section deactivated, its search row hidden or its
        // heading relabelled: the page stays exactly as it was, with the real diagnostic reported.
        Control? prepared = null;
        if (section is "apps" or "hubs" or "hubs-customise")
        {
            try { prepared = _appsView ??= BuildAppsView(section); }
            catch (Exception failure)
            {
                Set(_status, "Text", "The Apps launcher could not be published: " + failure.Message);
                original.Retain(failure);
                return;
            }
        }
        if (section == "events")
        {
            if (_events is null)
                original.RunAcceptedPublicationCallback(() => _events = (_createEvents
                    ?? throw new InvalidOperationException("The Home Events source is unavailable."))());
            if (!original.IsAcceptedPublicationCurrent) return;
            var events = _events ?? throw new InvalidOperationException("The Home Events owner was not acquired.");
            await original.AwaitAsync(events.ActivateAsync(token));
            if (!original.IsAcceptedPublicationCurrent) return;
            prepared = events;
        }
        if (section == "settings")
        {
            if (_settings is null)
                original.RunAcceptedPublicationCallback(() =>
                {
                    _settings = (_createSettings ?? throw new InvalidOperationException("The Home Settings owner is unavailable."))();
                    _settings.SetInitialRoute(_request.Address);
                    _settings.NavigateHomeAsync = NavigateFromSettingsAsync;
                    _settings.NavigateContentAsync = NavigateContentFromSettingsAsync;
                    _settings.ContentAvailable = address => address.Authority != "home" ||
                        (address.ResourceSegments.FirstOrDefault() switch
                        {
                            "events" => _createEvents is not null,
                            "library" => _createLibrary is not null,
                            _ => true
                        });
                    _settings.CategoryChanged += OnSettingsCategoryChanged;
                });
            if (!original.IsAcceptedPublicationCurrent) return;
            var settings = _settings ?? throw new InvalidOperationException("The Home Settings owner was not acquired.");
            await original.AwaitAsync(settings.ActivateAsync(token));
            if (!original.IsAcceptedPublicationCurrent) return;
            if (settings.NativeAppAvailable is not null)
            {
                var modes = await original.AwaitAsync(_modes.GetModesAsync(token));
                if (!original.IsAcceptedPublicationCurrent) return;
                original.RunAcceptedPublicationCallback(() => settings.SetNativeApps(modes));
            }
            prepared = settings;
        }
        if (section == "library")
        {
            if (_library is null)
                original.RunAcceptedPublicationCallback(() =>
                {
                    _library = (_createLibrary ?? throw new InvalidOperationException("The Home Library owner is unavailable."))();
                    _library.LocationChanged += OnLibraryLocationChanged;
                });
            if (!original.IsAcceptedPublicationCurrent) return;
            var library = _library ?? throw new InvalidOperationException("The Home Library owner was not acquired.");
            await original.AwaitAsync(library.ActivateWorkspaceAsync(token));
            if (!original.IsAcceptedPublicationCurrent) return;
            prepared = library;
        }
        if (section == "explore")
        {
            if (_explore is null)
                original.RunAcceptedPublicationCallback(() => _explore = (_createExplore
                    ?? throw new InvalidOperationException("The Home Explore owner is unavailable."))());
            if (!original.IsAcceptedPublicationCurrent) return;
            await original.AwaitAsync(_explore!.ActivateAsync(token));
            if (!original.IsAcceptedPublicationCurrent) return;
            prepared = _explore;
        }
        if (section == "specialists")
        {
            if (_specialists is null)
                original.RunAcceptedPublicationCallback(() => _specialists = (_createSpecialists
                    ?? throw new InvalidOperationException("The Home Specialists owner is unavailable."))());
            if (!original.IsAcceptedPublicationCurrent) return;
            await original.AwaitAsync(_specialists!.ActivateAsync(token));
            if (!original.IsAcceptedPublicationCurrent) return;
            prepared = _specialists;
        }
        _dashboard?.Deactivate(); _discover?.Deactivate();
        if (section != "events") _events?.Deactivate();
        if (section != "settings") _settings?.Deactivate();
        if (section != "library") _library?.Deactivate();
        if (section != "explore") _explore?.Deactivate();
        if (section != "specialists") _specialists?.Deactivate();
        if (section != "briefing") ClearBriefing();
        _section = section;
        if (section != "newtab")
        {
            EndNewTabShortcutDrag();
            _shortcutContextMenu?.Close();
        }
        ApplyNewTabBackground();
        _railBindings.Refresh();
        if (focusRailButton is not null)
            FocusAfterSelection(() => this.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Name == focusRailButton ||
                    Avalonia.Automation.AutomationProperties.GetAutomationId(button) == focusRailButton)?.Focus(NavigationMethod.Tab));
        Set(_searchRow!, "IsVisible", section == "newtab");
        RefreshNewTabClock();
        _viewport.IsVisible = section is not ("newtab" or "briefing");
        Set(_newTabCustomise, "IsVisible", section == "newtab" && CanCustomiseNewTab && !IsNewTabCustomising);
        Set(_heading, "Text", HeadingFor(section));
        UpdateSectionHeading();
        Set(_status, "IsVisible", false);
        Set(_status, "Text", string.Empty);
        if (section is "apps" or "hubs" or "hubs-customise")
        {
            _viewport.Child = prepared!;
            var modes = await original.AwaitAsync(_modes.GetModesAsync(token));
            if (!IsAlive || generation != _selection) return;
            original.DemandPublication();
            // The installed catalogue and actual native route availability are separate facts.
            // Disabled/unsupported entries stay visible with their exact identity and reason.
            _appsCatalogue = modes.Where(HomeAppHubCatalogue.IsAppRecord)
                .OrderBy(mode => mode.Name, StringComparer.OrdinalIgnoreCase)
                .Select(mode =>
                {
                    var nativeAvailable = _shortcutAppAvailable?.Invoke(mode) ?? true;
                    return new HomeAppItem(mode.Key, mode.Name, mode.Description, mode.IconKey,
                        CanonicalId: mode.Id, Source: mode.Source,
                        IsAvailable: mode.IsEnabled && nativeAvailable,
                        IsInstalled: nativeAvailable,
                        AvailabilityNote: !mode.IsEnabled ? "Disabled in this profile." :
                            !nativeAvailable ? "This app has no available native workspace." : string.Empty,
                        InstallState: mode.InstallState,
                        UnavailableReason: !mode.IsEnabled ? HomeAppUnavailableReason.DisabledInProfile :
                            !nativeAvailable ? HomeAppUnavailableReason.NotYetImplemented : null);
                })
                .ToArray();
            await ReadAppPresentationAsync(original, token);
            if (!original.IsAcceptedPublicationCurrent) return;
            UpdateAppsState();
        }
        else if (section is "events" or "settings" or "library" or "explore" or "specialists")
        {
            _viewport.Child = prepared!;
        }
        else if (section == "newtab")
        {
            // New Tab owns its search surface and never creates or activates Dashboard.
            _viewport.Child = null;
            await RefreshNewTabLayoutAsync(original, token);
            if (original.IsAcceptedPublicationCurrent && SavedShortcuts.Any(shortcut => shortcut.AppId.HasValue))
                await RefreshShortcutAppsAsync(original, token);
        }
        else if (section == "briefing")
        {
            _viewport.Child = null;
            await RefreshBriefingAsync(original, token);
        }
        else if (section == "models")
        {
            if (_discover is null)
            {
                original.RunAcceptedPublicationCallback(() =>
                {
                    _discover = _createDiscover();
                    _discover.BindOriginalAdmission(_admitAppChange);
                    _discover.BindSavedModels(_savedModels);
                    _discover.ManageProvidersRequested += OnManageProviders;
                    _discover.PageTitleChanged += OnDiscoverTitleChanged;
                });
            }
            if (!original.IsAcceptedPublicationCurrent) return;
            var discover = _discover ?? throw new InvalidOperationException("The model catalogue owner was not acquired.");
            _viewport.Child = discover;
            await original.AwaitAsync(discover.ActivateAsync(token));
        }
        else
        {
            if (_dashboard is null)
            {
                original.RunAcceptedPublicationCallback(() =>
                {
                    _dashboard = _createDashboard();
                    _dashboard.ModeRequested += OnDashboardApp;
                    _dashboard.DashboardActionRequested += OnDashboardWidget;
                    _dashboard.ManageAppsRequested += OnManageApps;
                    _dashboard.DiscoverRequested += OnDiscover;
                    _dashboard.ConversationRequested += OnConversation;
                    _dashboard.ConfigureHomeBriefingLibrary(_createLibrary);
                    _dashboard.BriefingDestinationRequested += OnDashboardBriefingDestination;
                    _dashboard.BriefingPlannerTaskRequested += OnDashboardBriefingPlannerTask;
                });
            }
            if (!original.IsAcceptedPublicationCurrent) return;
            var dashboard = _dashboard ?? throw new InvalidOperationException("The dashboard owner was not acquired.");
            _viewport.Child = dashboard;
            await original.AwaitAsync(dashboard.ActivateAsync(token));
        }
        if (!IsAlive || generation != _selection) return;
        original.DemandPublication();
        // Publish only after the selected destination has settled under its current generation.
        TabTitleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLibraryLocationChanged(object? sender, EventArgs args)
    {
        if (IsAlive && _section == "library" && ReferenceEquals(sender, _library))
            TabTitleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSettingsCategoryChanged(object? sender, EventArgs args)
    {
        if (IsAlive && _section == "settings") TabTitleChanged?.Invoke(this, EventArgs.Empty);
    }

    private Task OpenDashboardAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token,
        string? focusRailButton = null)
    {
        token.ThrowIfCancellationRequested();
        if (_request.Address.Authority == "home")
            return _section == "dashboard" ? Task.CompletedTask : SelectAsync("dashboard", original, token, focusRailButton);

        Queue(DashboardAddress, original, newTab: false);
        return Task.CompletedTask;
    }

    private Task NavigateFromSettingsAsync(bool openDashboard, CancellationToken token)
    {
        if (!IsAlive || _section != "settings") return Task.CompletedTask;
        return _work.RunAsync(async original =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, token);
            if (openDashboard) await OpenDashboardAsync(original, linked.Token, focusRailButton: "home-dashboard");
            else await SelectAsync(_settingsReturnSection, original, linked.Token, focusRailButton: "home-settings");
        });
    }

    private Task<bool> NavigateContentFromSettingsAsync(AppContentAddress address, CancellationToken token)
    {
        if (!IsAlive || _section != "settings" || _settings is not { } settings) return Task.FromResult(false);
        var selection = _selection;
        return _work.RunAsync(original =>
        {
            original.BindPublicationGuard(() => IsAlive && _section == "settings" && selection == _selection);
            token.ThrowIfCancellationRequested();
            // The Browse driver, outside this callback, joins the click's owning Settings loader
            // before making a new tab visible. Settings remains the existing source tab.
            return Task.FromResult(Queue(address, original, newTab: true, additionalSettlement: settings.WhenActionsIdleAsync()));
        });
    }

    private void OnHomeStatusChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == TextBlock.TextProperty)
            Set(_status, "IsVisible", _section != "settings" && !string.IsNullOrWhiteSpace(_status.Text));
    }

    private void ShowHomeNavigation(bool open)
    {
        _railBindings.SetDrawer(open);
        FocusAfterSelection(() => this.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.Name == (open ? "home-drawer-close" : "home-navigation-open"))
            ?.Focus(NavigationMethod.Tab));
    }

    private void OnHomeNavigationKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || !IsAlive) return;
        if (args.Key == Key.Escape && _railBindings.DrawerOpen)
        {
            ShowHomeNavigation(false);
            args.Handled = true;
            return;
        }
        if (args.Key is not (Key.Down or Key.Up or Key.Home or Key.End) || args.KeyModifiers != KeyModifiers.None ||
            args.Source is not Button active || !active.GetVisualAncestors().OfType<Control>().Any(item => item.Name == "home-sidebar"))
            return;
        var buttons = this.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                button.Name is "home-sidebar-edit" or "home-navigate" or "home-account" or "home-settings")
            .ToArray();
        if (buttons.Length == 0) return;
        var current = Array.IndexOf(buttons, active);
        var next = args.Key switch
        {
            Key.Home => 0, Key.End => buttons.Length - 1,
            Key.Up => current <= 0 ? buttons.Length - 1 : current - 1,
            _ => (current + 1) % buttons.Length
        };
        buttons[next].Focus(NavigationMethod.Directional);
        buttons[next].BringIntoView();
        args.Handled = true;
    }

    private void FocusAfterSelection(Action focus)
    {
        var selection = _selection;
        // The ContentPresenter attaches Home destinations during layout. Only transfer focus
        // once the destination is attached and this is still the latest section change.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsAlive && _selection == selection && IsEffectivelyVisible && this.IsAttachedToVisualTree()) focus();
        }, DispatcherPriority.Loaded);
    }

    private Control BuildAppsView(string section)
    {
        var document = HomeAppsCuiDocument.Parse(section);
        // The authored launcher is rendered from the document itself. The search field, the wrapped
        // icon tiles and the empty states are CUI elements bound through HomeAppsCuiBindings, so no
        // legacy list control is substituted for the authored surface. The loader owns a bounded
        // registry, so its Image sources resolve only through the canonical symbolic icon catalog.
        _appsLoader.SetBindingContext(_appsBindings);
        _appsLoader.SetActionDispatcher(_appsBindings);
        var loaded = _appsLoader.TryLoad(document);
        if (loaded.Root is null || loaded.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The Home apps document could not be rendered: " + string.Join("; ",
                loaded.Diagnostics.Where(item => item.Severity == CuiDiagnosticSeverity.Error)
                    .Select(item => item.Code + " " + item.Message)));
        _appsLoader.WireBindings(loaded.Root);
        ObserveAppsSurface(loaded.Root);
        return loaded.Root;
    }

    private ValueTask DispatchAppsCommandAsync(string command, object? parameter, CancellationToken token) =>
        IsAlive ? DispatchAsync(command, parameter, token) : ValueTask.CompletedTask;

    private void UpdateAppsState(string? status = null)
    {
        var query = _appsState.Query;
        var launcher = HomeCreateGroup.BuildLauncher(_appsCatalogue);
        var group = HomeCreateGroup.Build(_appsCatalogue);
        var groupVisible = HomeCreateGroup.ResolveGroupVisible(group, query);
        _appsState = new HomeAppsViewState(
            _appsCatalogue,
            HomeCreateGroup.FilterLauncher(launcher, group, query),
            query,
            status ?? (_appsCatalogue.Count == 0
                ? "No apps are available in this profile."
                : string.Empty),
            launcher,
            group,
            groupVisible);
        ApplyAppPresentation();
        _appsBindings.Refresh();
    }

    private void SetAppsQuery(string? query)
    {
        var text = (query ?? string.Empty).Trim();
        var launcher = HomeCreateGroup.BuildLauncher(_appsCatalogue);
        var group = HomeCreateGroup.Build(_appsCatalogue);
        _appsState = _appsState with
        {
            Query = text,
            Visible = HomeCreateGroup.FilterLauncher(launcher, group, text),
            Launcher = launcher,
            Group = group,
            GroupVisible = HomeCreateGroup.ResolveGroupVisible(group, text)
        };
        _appsBindings.Refresh();
    }

    private bool TryResolveAppRoute(string? key, out AppContentAddress address)
    {
        address = AppContentAddress.Parse("9to1://home/apps");
        if (string.IsNullOrWhiteSpace(key)) return false;
        var identified = key.StartsWith("mode:", StringComparison.Ordinal) || key.StartsWith("catalogue:", StringComparison.Ordinal);
        var matches = _appsCatalogue.Where(entry => identified
            ? entry.StableIdentity == key : entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches is not [{ IsAvailable: true, IsInstalled: true } app] ||
            _appsCatalogue.Any(entry => entry.Key.Equals(app.Key, StringComparison.OrdinalIgnoreCase) &&
                entry.StableIdentity != app.StableIdentity)) return false;
        // Real Chat is owned by the canonical Spaces Chat space; canonicalize before strict native
        // admission so the registered Spaces owner receives the resource. Other apps keep their plain route.
        address = HomeLaunchRouteResolver.Resolve(app.Key);
        return true;
    }
    private void UpdateSectionHeading() =>
        Set(_heading, "IsVisible", _section is not ("dashboard" or "briefing" or "settings" or "newtab" or "events" or
            "library" or "apps" or "hubs" or "hubs-customise" or "explore" or "specialists" or "models"));

    private void OnDashboardBriefingDestination(object? sender, DashboardBriefingDestination destination)
    {
        if (!ReferenceEquals(sender, _dashboard) || _section != "dashboard") return;
        var address = destination switch
        {
            DashboardBriefingDestination.Library when _createLibrary is not null => AppContentAddress.Parse("browse://home/library"),
            DashboardBriefingDestination.Tasks => AppContentAddress.Parse($"9to1://spaces/selected/{SpaceRegistry.TasksSpaceId:D}"),
            DashboardBriefingDestination.Study => AppContentAddress.Parse($"9to1://spaces/selected/{SpaceRegistry.StudySpaceId:D}"),
            _ => null
        };
        if (address is not null) StartNavigation(address);
    }

    private void OnDashboardBriefingPlannerTask(object? sender, DashboardPlannerTaskDestination destination)
    {
        if (!IsAlive || _section != "dashboard" || !ReferenceEquals(sender, _dashboard) ||
            destination.TaskId == Guid.Empty) return;
        var selection = _selection;
        _ = _work.RunAsync(original =>
        {
            original.BindPublicationGuard(() => IsAlive && _section == "dashboard" &&
                _selection == selection && ReferenceEquals(sender, _dashboard));
            if (original.IsAcceptedPublicationCurrent)
                Queue(PlannerTaskAddress.ForTask(destination.TaskId), original, newTab: true,
                    additionalSettlement: destination.Settlement);
            return Task.CompletedTask;
        });
    }

    private void OnDashboardWidget(object? sender, string key)
    {
        if (!IsAlive || _section != "dashboard" || !ReferenceEquals(sender, _dashboard)) return;
        // Only the established widget actions are destinations. A provider's
        // label, arbitrary string, or saved note cannot become a URL or command.
        var destination = key switch
        {
            "new-chat" => $"9to1://spaces/selected/{SpaceRegistry.ChatSpaceId:D}",
            "chat" => $"9to1://spaces/selected/{SpaceRegistry.ChatSpaceId:D}/groups",
            "plan" => $"9to1://spaces/selected/{SpaceRegistry.TasksSpaceId:D}",
            "study" => $"9to1://spaces/selected/{SpaceRegistry.StudySpaceId:D}",
            "studio" => "9to1://dev",
            "automations" => "9to1://automations",
            _ => null
        };
        if (destination is not null) StartNavigation(AppContentAddress.Parse(destination));
    }

    private void OnDashboardApp(object? sender, ModeDefinition mode)
    {
        var address = mode.Key.Trim().Equals("assistants", StringComparison.OrdinalIgnoreCase)
            ? AssistantsAddress : AppContentAddress.Parse("9to1://" + mode.Key);
        StartNavigation(address);
    }
    private void OnConversation(object? sender, Conversation conversation) =>
        StartNavigation(AppContentAddress.Parse($"9to1://spaces/chat/{conversation.Id:D}"));
    private void OnManageProviders(object? sender, EventArgs args) => StartNavigation(AppContentAddress.Parse("browse://home/settings/settings-providers"));
    private void OnDiscoverTitleChanged(object? sender, EventArgs args)
    { if (_section == "models" && IsAlive) TabTitleChanged?.Invoke(this, EventArgs.Empty); }
    private void OnManageApps(object? sender, EventArgs args) =>
        StartNavigation(AppContentAddress.Parse("browse://home/settings/settings-apps"));
    private void OnDiscover(object? sender, EventArgs args) =>
        StartNavigation(AppContentAddress.Parse("browse://home/models"));
    private void StartNavigation(AppContentAddress address)
    {
        if (IsAlive) _ = _work.RunAsync(original => { Queue(address, original); return Task.CompletedTask; });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        _interfaceScaleObservation = this.GetResourceObservable(CuiInterfaceScale.ResourceKey)
            .Subscribe(new NewTabResourceObserver(OnInterfaceScaleChanged));
        RefreshNewTabClock();
        if (_section == "newtab") RefreshNewTabSearchActions();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        _newTabClock?.Stop();
        _interfaceScaleObservation?.Dispose();
        _interfaceScaleObservation = null;
        base.OnDetachedFromVisualTree(args);
    }

    private void OnInterfaceScaleChanged()
    {
        if (!IsAlive) return;
        var scale = CuiInterfaceScale.For(this);
        if (_interfaceScale == scale) return;
        _interfaceScale = scale;
        RefreshInterfaceViewport(Bounds.Width);
        if (_observedAppsSurface is { } appsSurface) RefreshAppsViewport(appsSurface.Bounds.Width);
        if (_newTabShortcuts is { } shortcuts) RefreshNewTabShortcutViewport(shortcuts.Bounds.Width);
        if (_widgetPickerOpen) ApplyPickerSize();
        if (_newTabWidgetSources is not null) PublishNewTabWidgets();
        if (_shortcutPickerOpen)
        {
            ApplyShortcutPickerSize();
            PublishShortcutPicker();
        }
    }

    private double InterfaceWidth(double width) => CuiInterfaceScale.LogicalWidth(width, _interfaceScale);

    private void RefreshInterfaceViewport(double width)
    {
        _railBindings.SetViewportWidth(InterfaceWidth(width));
        RefreshExploreGeometry();
        if (_appsView is { } apps) RefreshAppsViewport(apps.Bounds.Width);
    }

    private void OnNewTabClockTick(object? sender, EventArgs args) => RefreshNewTabClock();

    private void OnNewTabShortcutsSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (args.WidthChanged) RefreshNewTabShortcutViewport(args.NewSize.Width);
    }

    private void RefreshNewTabShortcutViewport(double width)
    {
        if (width <= 0) return;
        var logicalWidth = InterfaceWidth(width);
        UpdateNewTabShortcutWidth(logicalWidth);
        UpdateModeMetrics(logicalWidth);
        PaintExploreClock(DateTimeOffset.Now);
    }

    private void RefreshNewTabClock()
    {
        if (_newTabClock is null) return;
        if (!IsAlive || _section != "newtab" || !this.IsAttachedToVisualTree())
        {
            _newTabClock.Stop();
            return;
        }

        var now = DateTimeOffset.Now;
        var culture = CultureInfo.CurrentCulture;
        PaintExploreClock(now);
        Set(_newTabDate, "Text", now.ToString("dddd, d MMMM", culture));
        if (_welcome < 0) _welcome = ChooseWelcome();
        Set(_greeting, "Text", _welcome == 0 ? TimeGreeting(now.Hour) : WelcomeMessages[_welcome]);
        // Avalonia schedules in whole milliseconds. Round past the minute boundary.
        var ticksUntilNextMinute = TimeSpan.TicksPerMinute - now.Ticks % TimeSpan.TicksPerMinute;
        _newTabClock.Interval = TimeSpan.FromTicks(ticksUntilNextMinute + TimeSpan.TicksPerMillisecond);
        _newTabClock.Start();
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs args) => RefreshNewTabSearchActions();

    private void RefreshNewTabSearchActions()
    {
        var hasQuery = !string.IsNullOrWhiteSpace(_search.Text);
        Set(_newTabGo, "IsEnabled", !IsNewTabCustomising && hasQuery && !_preparingAiDraft && (_exploreMode != ExploreMode.Ask || _aiAvailable));
        UpdateSuggestions(hasQuery);
    }

    private void OnSearchKey(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || !IsAlive || _section != "newtab" || IsNewTabCustomising || args.Handled) return;
        args.Handled = true;
        _ = _work.RunAsync(original => SubmitExploreAsync(original, original.Token));
    }

    private void SubmitSearch(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var text = _search.Text?.Trim();
        if (_section != "newtab" || string.IsNullOrWhiteSpace(text)) return;
        AppContentAddress address;
        if (AppContentAddress.IsReserved(text))
        {
            if (!AppContentAddress.TryParse(text, out var parsed) || parsed!.Namespace == AppContentNamespace.Cui)
            {
                Set(_status, "Text", "This app address is invalid or unavailable in this host.");
                return; // A rejected local route never becomes an external search.
            }
            address = AppContentRouteMigration.Canonicalize(parsed);
        }
        else
        {
            try { address = AppContentAddress.Parse(BrowserSessionService.NormaliseAddress(text).AbsoluteUri); }
            catch (Exception error) when (error is UriFormatException or ArgumentException)
            {
                Set(_status, "Text", "Enter a valid address or a search phrase.");
                return;
            }
        }
        Queue(address, original);
    }

    private async Task AskAiAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        var query = _search.Text;
        if (_section != "newtab" || _preparingAiDraft || string.IsNullOrWhiteSpace(query)) return;

        var generation = _selection;
        original.BindPublicationGuard(() => IsAlive && _selection == generation &&
            string.Equals(_search.Text, query, StringComparison.Ordinal));
        _preparingAiDraft = true;
        RefreshNewTabSearchActions();
        try
        {
            if (SubmitQuestion is { } send)
            {
                var notice = await original.AwaitAsync(send(_request, query.Trim(), token));
                if (original.IsAcceptedPublicationCurrent)
                {
                    if (notice is null) _search.Text = string.Empty;
                    Set(_status, "Text", notice ?? string.Empty);
                }
                return;
            }
            if (_preparedAiDraft is not { } draft || draft.Query != query)
            {
                // The Spaces owner prepares an unsent draft and returns its own exact route.
                var result = await original.AwaitAsync(PrepareDraftAsync(query, token));
                if (result.Address is not { } address)
                {
                    if (original.IsAcceptedPublicationCurrent) Set(_status, "Text", result.Message);
                    return;
                }
                if (address.Namespace != AppContentNamespace.NativeApp || address.Authority != "spaces" || !HasConversationIdentity(address))
                    throw new InvalidOperationException("The canonical AI draft must identify its conversation in Spaces.");
                draft = (query, address);
                _preparedAiDraft = draft;
            }
            // Browse admission precedes mounting, which can fail while this source tab is retained.
            // Retrying the same query must open the already prepared draft.
            token.ThrowIfCancellationRequested();
            if (original.IsAcceptedPublicationCurrent) Queue(draft.Address, original, newTab: true);
        }
        finally
        {
            _preparingAiDraft = false;
            if (IsAlive) RefreshNewTabSearchActions();
        }
    }

    private async Task<(AppContentAddress? Address, string? Message)> PrepareDraftAsync(string query, CancellationToken token)
    {
        try
        {
            return (await _prepareAiDraft(query, token), null);
        }
        catch (UnauthorizedAccessException)
        {
            return (null, "This tab can no longer prepare a draft in the current Chat Space. Your text is still here.");
        }
        catch (NotSupportedException)
        {
            return (null, "This host cannot save an unsent Spaces draft. Your text is still here.");
        }
        catch (Exception cause) when (cause is IOException or System.Data.Common.DbException)
        {
            System.Diagnostics.Trace.TraceError("New Tab could not save its Chat draft: {0}", cause);
            return (null, "The draft could not be saved. Your text is still here. Try Ask AI again.");
        }
    }

    private static bool HasConversationIdentity(AppContentAddress address)
    {
        return address.ResourceSegments switch
        {
            ["chat", var conversation] => IsNonemptyId(conversation),
            ["selected", var space, "chat", var conversation] => IsNonemptyId(space) && IsNonemptyId(conversation),
            _ => false
        };

        static bool IsNonemptyId(string value) => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty;
    }

    private bool Queue(AppContentAddress address, DesktopOriginalWorkLifetime.Original original, bool? newTab = null,
        Task? additionalSettlement = null)
    {
        original.Token.ThrowIfCancellationRequested();
        // App tiles belong to the nested Apps loader, while rail/search actions
        // belong to the outer loader. Retire neither until the actual sender has settled.
        var settlement = Task.WhenAll(original.Task, WhenActionsIdleAsync(), additionalSettlement ?? Task.CompletedTask);
        var accepted = false;
        original.RunAcceptedPublicationCallback(() => accepted = _queue(
            new(_request.TabId, address, newTab ?? _request.Address.Authority == "home"), settlement));
        if (accepted)
        {
            // Navigation genuinely proceeded: an earlier refusal text is now stale feedback.
            ClearNavigationRetryFeedback();
            return true;
        }
        if (original.IsAcceptedPublicationCurrent)
        {
            // A false receipt acquired no navigation work (for example a second
            // click while Browse is busy). Keep this page usable for retry; real
            // callback exceptions still propagate through the retained work owner.
            ShowNavigationRetryFeedback();
        }
        return accepted;
    }

    private const string NavigationRetryFeedback =
        "The browser cannot open this destination right now. Finish the current browser action, then try again.";

    /// <summary>Rises with each refusal/acceptance so an idle re-probe from a retired refusal
    /// can never clear newer feedback.</summary>
    private long _navigationFeedbackGeneration;

    private void ShowNavigationRetryFeedback()
    {
        var stamp = ++_navigationFeedbackGeneration;
        Set(_status, "Text", NavigationRetryFeedback);
        if (_section == "apps") UpdateAppsState(NavigationRetryFeedback);
        // The refusal belongs to the browser action that was running at press time, not to
        // this page forever. Once this page's own actions are quiet again, replace the text
        // if nothing newer owns it, so a settled condition leaves no orphaned blocker. A
        // still-blocked retry simply shows the refusal again with a fresh probe.
        _ = ClearNavigationRetryWhenIdleAsync(stamp);
        async Task ClearNavigationRetryWhenIdleAsync(long owned)
        {
            try { await WhenActionsIdleAsync().ConfigureAwait(false); }
            catch { return; } // Owner retirement already took the surface down.
            if (owned != Volatile.Read(ref _navigationFeedbackGeneration) || !IsAlive) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (owned != Volatile.Read(ref _navigationFeedbackGeneration) || !IsAlive) return;
                if (string.Equals(_status.Text, NavigationRetryFeedback, StringComparison.Ordinal))
                    Set(_status, "Text", string.Empty);
                if (_section == "apps" && string.Equals(_appsState.Status, NavigationRetryFeedback, StringComparison.Ordinal))
                    UpdateAppsState();
            });
        }
    }

    private void ClearNavigationRetryFeedback()
    {
        ++_navigationFeedbackGeneration;
        if (string.Equals(_status.Text, NavigationRetryFeedback, StringComparison.Ordinal))
            Set(_status, "Text", string.Empty);
        if (_section == "apps" && string.Equals(_appsState.Status, NavigationRetryFeedback, StringComparison.Ordinal))
            UpdateAppsState();
    }

    internal Task<bool> TryPrepareToCloseAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess(); _work.DemandExternalClose();
        if (_preparation is not null && !_preparation.IsCompletedSuccessfully) return _preparation;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _preparation = _work.RunAsync(async original =>
        {
            await start.Task;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, original.Token);
            if (_dashboard is not null && !await original.AwaitAsync(_dashboard.TryPrepareToCloseAsync(linked.Token))) return false;
            if (_discover is not null && !await original.AwaitAsync(_discover.TryPrepareToCloseAsync(linked.Token))) return false;
            if (_events is not null && !await original.AwaitAsync(_events.TryPrepareToCloseAsync(linked.Token))) return false;
            if (_settings is not null && !await original.AwaitAsync(_settings.TryPrepareToCloseAsync(linked.Token))) return false;
            if (_explore is not null && !await original.AwaitAsync(_explore.TryPrepareToCloseAsync(linked.Token))) return false;
            if (_specialists is not null && !await original.AwaitAsync(_specialists.TryPrepareToCloseAsync(linked.Token))) return false;
            return _library is null || await original.AwaitAsync(_library.TryPrepareToCloseAsync(linked.Token));
        });
        start.SetResult(); return _preparation;
    }
    internal Task CloseAndDrainAsync() => _work.CloseAndDrainAsync();

    private async Task StopAsync()
    {
        Dispatcher.UIThread.VerifyAccess(); _stopping = true; ++_selection;
        if (_sidebarPreferences is not null) _sidebarPreferences.Committed -= SidebarChanged;
        RemoveHandler(KeyDownEvent, OnHomeNavigationKey);
        _status.PropertyChanged -= OnHomeStatusChanged;
        if (_newTabClock is not null)
        {
            _newTabClock.Stop();
            _newTabClock.Tick -= OnNewTabClockTick;
            if (_newTabShortcuts is not null) _newTabShortcuts.SizeChanged -= OnNewTabShortcutsSizeChanged;
            RemoveHandler(KeyDownEvent, OnNewTabShortcutKey);
            DetachExplorePreview();
        }
        List<Exception> failures = [];
        void Attempt(Action action) { try { action(); } catch (Exception error) { failures.Add(error); } }
        void Acquire(Func<Task> action) => Attempt(() => _stopSources.Add(action()));
        // Retire the keyboard-focus tooltip host and the scoped-appearance observation FIRST, before
        // any loader teardown, so no tooltip subscription, popup or appearance callback outlives the
        // children they describe. Both are retired through the same retained-failure collection as the
        // loaders, so a later close failure cannot resurrect them.
        Attempt(_keyboardTooltips.Dispose);
        Attempt(() => _interfaceScaleObservation?.Dispose());
        Attempt(_appsBindings.RetireAppearanceObservation);
        Attempt(StopHomeApps);
        Attempt(StopNewTabCustomisation);
        Attempt(StopNewTabShortcutPicker);
        Attempt(StopNewTabShortcutContextMenu);
        Attempt(StopNewTabWidgets);
        Attempt(StopNewTabShortcutDrag);
        Attempt(_loader.Dispose); Attempt(_appsLoader.Dispose);
        // Start child retirement before joining admitted page actions.
        if (_dashboard is not null) Acquire(_dashboard.CloseAndDrainAsync);
        if (_discover is not null) Acquire(_discover.CloseAndDrainAsync);
        if (_events is not null) Acquire(_events.CloseAndDrainAsync);
        if (_settings is not null)
        {
            _settings.CategoryChanged -= OnSettingsCategoryChanged;
            Acquire(_settings.CloseAndDrainAsync);
        }
        if (_library is not null)
        {
            _library.LocationChanged -= OnLibraryLocationChanged;
            Acquire(_library.CloseAndDrainAsync);
        }
        if (_explore is not null) Acquire(_explore.CloseAndDrainAsync);
        if (_specialists is not null) Acquire(_specialists.CloseAndDrainAsync);
        Acquire(_loader.WhenActionsIdleAsync); Acquire(_appsLoader.WhenActionsIdleAsync);
        Acquire(WhenNewTabCustomisationActionsIdleAsync); Acquire(WhenWidgetActionsIdleAsync);
        Acquire(WhenShortcutPickerActionsIdleAsync);
        foreach (var actual in _stopSources)
            try { await actual; }
            catch (Exception error)
            {
                if (actual.Exception is { } aggregate) failures.AddRange(aggregate.InnerExceptions);
                else failures.Add(error);
            }
        if (failures.Count > 0) throw new AggregateException("Home content did not close cleanly.", failures);
        _stopped = true;
    }
    private Task CleanupAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_stopped) throw new InvalidOperationException("The original Home children must finish closing before detachment.");
        // The scoped-appearance observation was retired in StopAsync before the loaders tore down.
        _search.KeyDown -= OnSearchKey;
        _search.TextChanged -= OnSearchTextChanged;
        CleanUpNewTabCustomisation();
        if (_dashboard is not null)
        {
            _dashboard.ModeRequested -= OnDashboardApp; _dashboard.ManageAppsRequested -= OnManageApps;
            _dashboard.DashboardActionRequested -= OnDashboardWidget;
            _dashboard.DiscoverRequested -= OnDiscover; _dashboard.ConversationRequested -= OnConversation;
            _dashboard.BriefingDestinationRequested -= OnDashboardBriefingDestination;
            _dashboard.BriefingPlannerTaskRequested -= OnDashboardBriefingPlannerTask;
        }
        if (_discover is not null)
        {
            _discover.ManageProvidersRequested -= OnManageProviders;
            _discover.PageTitleChanged -= OnDiscoverTitleChanged;
        }
        _viewport.Child = null; Content = null;
        return Task.CompletedTask;
    }
    private static void Set(Control control, string property, object? value) =>
        CuiPropertyPresentation.Set(control, property, value, CuiPropertyLevel.Instance, "Shared Home state", order: 2);
}
