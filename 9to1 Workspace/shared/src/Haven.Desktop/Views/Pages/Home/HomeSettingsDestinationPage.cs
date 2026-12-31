using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application.Haven;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Only an explicit false current-owner predicate produces this expected denial.
/// Actual Home, storage and caller faults keep their original cause and Task status.</summary>
internal sealed class HomeSettingsAuthorityRefusal(string message) : Exception(message);

/// <summary>The same canonical Home Appearance fragment and native preference owner used by
/// standalone Home. This tab borrows the source/context; it never disposes either or owns a file.</summary>
internal sealed partial class HomeSettingsDestinationPage : UserControl, ICuiActionDispatcher, ICuiActionAvailability
{
    private readonly NativeHomeThemePreferences _source;
    private readonly NativeHomeThemeCreator _creator;
    private BrowsePageCommandSlot? _pageCommands;
    private BrowsePageCommand? _saveTheme;
    private readonly NativeHomeAccentEditor _accentEditor;
    private readonly Func<CancellationToken, Task> _admit;
    private readonly DulcheLocalClient? _dulche;
    private readonly HomeDulcheExternalSettings? _external;
    private readonly HomeModelConnections? _connectionsEditor;
    private readonly CuiContainerControl _connectionsHost;
    private bool _connectionOverviewReady;
    private readonly CuiContainerControl _externalHost;
    private bool _externalActive;
    private string? _additionalCategory;
    private string? _dulcheStatus;
    private readonly CuiControlLoader _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
    private readonly CuiViewModel _bindings = new();
    private readonly DesktopOriginalWorkLifetime _work;
    private sealed record CategoryRow(string Key, string? Parent, string Label, string Subtitle,
        string? Icon, bool Expanded, bool Selected, bool Branch = false);
    private CategoryRow[] _categoryRows = [];
    private readonly Dictionary<string, bool> _expanded = new();
    private readonly Dictionary<string, bool> _searchExpanded = new();
    private readonly HashSet<string> _foldedSections = new(StringComparer.Ordinal);
    private string _typeahead = string.Empty;
    private long _lastType;
    private IReadOnlyList<HomeSettingsCatalog.Link> _links = [];
    private IReadOnlyDictionary<string, HomeAppItem> _nativeApps = new Dictionary<string, HomeAppItem>();
    private readonly TextBox _search;
    private string _category = "theme";
    private string _initialCategory = "theme";
    // Explicit Back to appearance can show the gallery while keeping a previous editor draft.
    private enum ThemePage { Current, Palette, Gallery }
    private ThemePage _themePage, _initialThemePage;
    private bool _openInitialCreator;
    private bool _initialDirectoryReveal;
    private bool? _narrowLayout;
    private bool _narrowNavOpen;
    private readonly CuiDisclosureMotion _drawerMotion;

    private void SetDrawerVisible(bool open)
    {
        _drawerMotion.Set(open, animate: _active && IsAlive && _narrowLayout == true);
        PaintDrawer();
        UpdateSettingsAssistant();
    }

    private void PaintDrawer()
    {
        if (!IsAlive) return;
        _bindings.Set("SettingsDrawerInteractive", _narrowLayout == true && _narrowNavOpen);
        _bindings.Set("SettingsDrawerOpacity", _drawerMotion.Fraction);
        _bindings.Set("SettingsDrawerOffset", -36d * (1 - _drawerMotion.Fraction));
        _bindings.Set("SettingsNarrowDrawerOpen", _drawerMotion.IsShowing);
    }
    private long _directoryRevealVersion;
    private string _query = string.Empty;
    private Avalonia.Vector _offsetBeforeSearch;
    private Task? _initialization;
    private Task<bool>? _preparation;
    private bool _active, _unavailable, _stopped;
    private string? _creatorReturnCategory;
    private int _busyCount;
    private bool IsBusy => _busyCount != 0;
    private long _generation;
    private string? _status;
    internal sealed record AdmissionObservation(Task? Source, Exception Cause, CancellationToken RequestedToken);
    private readonly List<AdmissionObservation> _admissionObservations = [];
    internal IReadOnlyList<AdmissionObservation> AdmissionObservations => _admissionObservations.ToArray();

    internal HomeSettingsDestinationPage(NativeHomeThemePreferences source, Func<CancellationToken, Task> admit)
        : this(source, admit, null) { }

    internal HomeSettingsDestinationPage(NativeHomeThemePreferences source, Func<CancellationToken, Task> admit, DulcheLocalClient? dulche)
        : this(source,admit,dulche,null) { }

    internal HomeSettingsDestinationPage(NativeHomeThemePreferences source, Func<CancellationToken, Task> admit,
        DulcheLocalClient? dulche, DesktopCloudModels? connectionOwner = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _admit = admit ?? throw new ArgumentNullException(nameof(admit));
        _dulche = dulche;
        _work = new(StopAsync, CleanupAsync);
        _drawerMotion = new(this, _source.Context, PaintDrawer);
        _directoryMotion = new(this, _source.Context, PaintDirectory);
        _directoryMotion.Set(true, animate: false);
        if (_dulche is not null)
        {
            _external = new(_dulche, RunAuthorizedAsync);
        }
        if (connectionOwner is not null)
        {
            _connectionsEditor = new HomeModelConnections(connectionOwner, RunAuthorizedAsync,
                IsAdmittedAsync, source.Context, _dulche);
            _connectionsEditor.BusyChanged += OnConnectionEditorBusyChanged;
        }
        BindNativeSectionControls();
        _loader.SetThemePreferenceContext(source.Context);
        _loader.SetBindingContext(_bindings); _loader.SetActionDispatcher(this);
        RegisterModelRules();
        RegisterBrowserPreferences();
        RegisterMemorySearch();
        RegisterShortcuts();
        RegisterToolbarEditor();
        RegisterSidebarEditor();
        RegisterSettingsInputs();
        _creator = new(source, _bindings, () => IsActionAvailable("ApplyHomeAppearance") == true,
            (change, token) => DispatchAsync("ApplyHomeAppearance", change, token).AsTask());
        _creator.Register(_loader);
        _accentEditor = new(source, _bindings,
            (change, token) => DispatchAsync("ApplyHomeAppearance", change, token).AsTask());
        _accentEditor.Register(_loader);
        ResetExpansion();
        SetBrowseStatus(string.Empty);
        PublishCategory();
        ApplyResponsiveLayout(double.PositiveInfinity);
        var loaded = _loader.TryLoad(LoadSettingsDocument());
        if (loaded.Root is null || loaded.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("Home Settings could not be rendered: " + string.Join("; ",
                loaded.Diagnostics.Select(item => item.Code + " " + item.Message)));
        var controls = new SettingsControlIndex(loaded.Root);
        _cloudCode = controls.Get<TextBox>("personal-code");
        _cloudEmail = controls.Get<TextBox>("personal-email");
        _cloudEnrol = controls.Get<TextBox>("personal-enrol-code");
        _cloudName = controls.Get<TextBox>("personal-name");
        _cloudPassword = controls.Get<TextBox>("personal-password");
        _cloudQr = controls.Get<Image>("personal-code-image");
        _customMcpName = controls.Get<TextBox>("home-settings-custom-mcp-name");
        _customMcpUrl = controls.Get<TextBox>("home-settings-custom-mcp-url");
        _extConnectedAccount = controls.Get<TextBox>("home-settings-ext-connected-account");
        _extSearch = controls.Get<TextBox>("home-settings-ext-search");
        _extSourceName = controls.Get<TextBox>("home-settings-ext-source-name");
        _extSourceUri = controls.Get<TextBox>("home-settings-ext-source-uri");
        _fontQuery = controls.Get<TextBox>("font-search");
        _highContrastSwitch = controls.Get<ToggleSwitch>("home-settings-high-contrast");
        _interfaceScale = controls.Get<ComboBox>("home-settings-interface-scale");
        _learnMeCorrection = controls.Get<TextBox>("home-settings-learnme-correction");
        _memoryEditor = controls.Get<TextBox>("memory-correction");
        _modelRuleMatch = controls.Get<TextBox>("model-rule-match");
        _reducedMotionSwitch = controls.Get<ToggleSwitch>("home-settings-reduced-motion");
        _search = controls.Get<TextBox>("home-settings-search");
        _sideFilter = controls.Get<TextBox>("side-filter");
        _sideName = controls.Get<TextBox>("side-name");
        _sideUrl = controls.Get<TextBox>("side-url");
        _v10NarrowActions = controls.Get<TextBox>("home-settings-v10-narrow-actions");
        _v10NarrowResources = controls.Get<TextBox>("home-settings-v10-narrow-resources");
        _v10RepeatAction = controls.Get<TextBox>("home-settings-v10-repeat-action");
        _v10RepeatInterval = controls.Get<TextBox>("home-settings-v10-repeat-interval");
        _v10RepeatObserved = controls.Get<TextBox>("home-settings-v10-repeat-observed");
        _v10RepeatTarget = controls.Get<TextBox>("home-settings-v10-repeat-target");
        _v10RepeatWork = controls.Get<TextBox>("home-settings-v10-repeat-work");
        _v10ScheduleLocation = controls.Get<TextBox>("home-settings-v10-scheduled-location");
        _v10ScheduleNextCheck = controls.Get<TextBox>("home-settings-v10-scheduled-next-check");
        _v10ScheduleObjective = controls.Get<TextBox>("home-settings-v10-scheduled-objective");
        _v10ScheduleTimezone = controls.Get<TextBox>("home-settings-v10-scheduled-timezone");
        _v10ScheduleTrigger = controls.Get<TextBox>("home-settings-v10-scheduled-trigger");
        _v10ScheduleTriggerKind = controls.Get<TextBox>("home-settings-v10-scheduled-trigger-kind");
        _v10ScheduleWorkId = controls.Get<TextBox>("home-settings-v10-scheduled-work-id");
        _connectionsHost = controls.Get<CuiContainerControl>("home-settings-model-connections-host");
        _externalHost = controls.Get<CuiContainerControl>("home-settings-dulche-provider-host");
        _assistantDock = controls.Get<CuiContainerControl>("home-settings-assistant-dock");
        _memoryEditor.IsUndoEnabled = false;
        _memoryEditor.MaxLength = 160;
        MountPersonalFields();
        _loader.WireBindings(loaded.Root);
        if (_connectionsEditor != null) _connectionsHost.AddChild(_connectionsEditor);
        if (_external != null) _externalHost.AddChild(_external);
        _extSearch.TextChanged += (_, _) => { ClearInstallReview(); PublishVisualConnectors(); };
        RegisterV10GuardianControls();
        RegisterV10ScheduledWorkControls();
        RegisterInterfaceScale();
        RegisterAccessibilitySwitches();
        RegisterFontSettings();
        ObserveSidebarInputs();
        BindDirectory(controls);
        // Keep the live coordinator and its focus in the page's own host as
        // Settings replaces the active navigation/content subtree.
        _assistantSlot.Margin = new Avalonia.Thickness(12, 8, 18, 16);
        Content = new CuiMaterialPanel { Children = { loaded.Root, _assistantSlot } };
        PublishCategory();
        SizeChanged += (_, args) => ApplyResponsiveLayout(args.NewSize.Width);
        AddHandler(KeyDownEvent, OnCategoryKeyDown, RoutingStrategies.Tunnel);
        _search.TextChanged += (_, _) => FilterCategories();
        _bindings.PropertyChanged += NativeHomeThemePreferences.UpdateDisplayReadout;
        _bindings.PropertyChanged += OnCreatorOpenChanged;
        AttachLiveDisplay();
        _source.Changed += OnSourceChanged;
        RefreshBindings();
    }

    internal bool IsAlive => !_work.IsRetiring;
    internal Task? OriginalInitialization => _initialization;
    internal Task? OriginalClose => _work.OriginalClose;
    internal Task WhenActionsIdleAsync() => Task.WhenAll(_loader.WhenActionsIdleAsync(), _creator.WhenIdleAsync(),
        _accentEditor.WhenIdleAsync(), _interfaceScalePreview, _accessibilitySwitchWrite, _displaySave, _settingsInputWrite);
    internal NativeHomeThemePreferences.SettingsWriteOutcome? LastWrite { get; private set; }
    internal Func<bool, CancellationToken, Task>? NavigateHomeAsync { get; set; }
    internal Func<AppContentAddress, CancellationToken, Task<bool>>? NavigateContentAsync { get; set; }
    internal Func<AppContentAddress, bool>? ContentAvailable { get; set; }
    internal bool NewTabCustomisationAvailable { get; set; }
    internal Func<ModeDefinition, bool>? NativeAppAvailable { get; set; }
    internal Func<HomeSettingsOwner, CancellationToken, Task<HavenSharedOpenResult>>? OpenOwnerAsync { get; set; }
    internal Func<CancellationToken, Task>? OpenPermissionReviewAsync { get; set; }
    private bool CreatorOpen => _bindings.Get("HomeThemeCreatorOpen") is true;
    internal AppContentAddress Location =>
        _category == "context-compaction" && _compactionConversation is { } chat
            ? HomeSettingsCatalog.CompactionAddress(chat)
            : AppContentAddress.Parse("browse://home/settings/" +
        (_category == "layout" && _editingSidebar ? "settings-sidebar" :
            _category == "theme" && _themePage == ThemePage.Palette
                ? "appearance-palette" : HomeSettingsCatalog.CanonicalRoute(HomeSettingsCatalog.Get(_category))));
    internal string CategoryTitle => _category switch
    {
        "theme" when _themePage == ThemePage.Palette => "Accent palette",
        "theme" when _themePage == ThemePage.Current && CreatorOpen => "Create theme",
        "theme" => "Theme",
        _ => HomeSettingsCatalog.Get(_category).Label
    };

    private void OnCreatorOpenChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != "HomeThemeCreatorOpen") return;
        if (!CreatorOpen && _creatorReturnCategory is { } origin)
        {
            _creatorReturnCategory = null;
            if (_active && IsAlive && _category == "theme")
            {
                SelectCategory(origin, scroll: origin != "theme-options");
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_active || !IsAlive || _category != origin || _pageCommands is { IsHosted: true, IsSelected: false }) return;
                    if (origin == "theme-options")
                        this.GetVisualDescendants().OfType<Button>()
                            .SingleOrDefault(item => item.Name == "home-theme-options-create")?.Focus(NavigationMethod.Tab);
                    else FocusDirectoryItem(origin);
                }, DispatcherPriority.Loaded);
                return;
            }
        }
        if (_active && IsAlive && _category == "theme") CategoryChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void SetInitialRoute(AppContentAddress address)
    {
        if (HomeSettingsCatalog.CompactionTarget(address) is { } chat)
        {
            _initialCategory = "context-compaction";
            _compactionConversation = chat;
            return;
        }
        if (address.ResourceSegments is not ["settings", var route]) return;
        _initialCategory = HomeSettingsCatalog.ResolveRoute(route)
            ?? throw new InvalidOperationException("The requested Settings destination was not admitted.");
        _initialThemePage = route == "appearance-palette" ? ThemePage.Palette : ThemePage.Current;
        _openInitialCreator = route == "custom-theme";
        _editingSidebar = route == "settings-sidebar" && SidebarPreferences is not null;
    }

    internal void SetNativeApps(IEnumerable<ModeDefinition> modes)
    {
        _nativeApps = modes.Where(mode => NativeAppAvailable?.Invoke(mode) == true)
            .ToDictionary(mode => mode.Key, mode => new HomeAppItem(mode.Key, mode.Name, mode.Description, mode.IconKey,
                CanonicalId: mode.Id, Source: mode.Source), StringComparer.OrdinalIgnoreCase);
        // Saved links can predate an app being removed or moved behind Preview.
        var page = HomeSettingsCatalog.Get(_category);
        if (page.App != null && !ShowDestination(page))
        {
            SelectCategory("global-general", scroll: false, notify: false);
            return;
        }
        PublishCategory();
    }
    internal event EventHandler? CategoryChanged;

    internal void AttachPageCommands(BrowsePageCommandSlot slot)
    {
        _pageCommands = slot;
        slot.HostChanged += OnCommandHostChanged;
        _creator.DraftChanged += OnDraftChanged;
        _creator.SetShellHosted(slot.IsHosted, slot.IsSelected);
        RefreshBrowserHost();
        RefreshInterfaceScaleHost();
        UpdatePageCommand();
    }

    private bool SettingsTabSelected => _pageCommands is null || _pageCommands is { IsHosted: true, IsSelected: true };

    private void OnCommandHostChanged(object? sender, EventArgs args)
    {
        _creator.SetShellHosted(_pageCommands!.IsHosted, _pageCommands.IsSelected);
        RefreshBrowserHost();
        // Browse keeps an inactive tab alive, so Deactivate alone cannot
        // invalidate a pending confirmation or refresh the displayed policy.
        if (_category == "context-compaction")
        {
            InvalidateCompactionView();
            if (SettingsTabSelected) MaybeScheduleV10CompactionLoad();
        }
#if !ANDROID
        if (_category == "security-permissions" && ToolLibrary is not null)
        {
            if (!SettingsTabSelected) InvalidateLibraryReview();
            PresentToolLibrary();
        }
#endif
        if (ShowingModelRules && _category == "security-permissions")
        {
            ++_modelRuleVisit;
            _modelRemoval = null;
            _modelPolicy = null;
            _modelRuleNotice = "";
            _v10GuardianLoaded = false;
            if (_pageCommands.IsHosted && _pageCommands.IsSelected) MaybeScheduleV10GuardianLoad();
        }
        RefreshInterfaceScaleHost();
        UpdateSettingsAssistant();
    }
    private void OnDraftChanged(object? sender, EventArgs args) => UpdatePageCommand();
    private void UpdatePageCommand()
    {
        if (_pageCommands is null) return;
        if (_active && IsAlive && _category == "theme" && _themePage == ThemePage.Current && CreatorOpen)
            _saveTheme ??= new("Save theme", _creator.SaveFromShellAsync, "avares://HavenOS.Apps.Browse.NativeUI/Assets/check.svg");
        else _saveTheme = null;
        _pageCommands.Update(_saveTheme, _saveTheme is not null && _creator.CanSave);
    }

    internal Task ActivateAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_active)
        {
            _connectionOverviewReady = false;
            _query = string.Empty;
            _search.Text = string.Empty;
            ResetExpansion();
            SetBrowseStatus(string.Empty);
            _initialDirectoryReveal = true;
            SelectCategory(_initialCategory, _initialThemePage, scroll: false);
        }
        _active = true;
        if (BlitzPreferencesStore is { } blitz)
        {
            blitz.Committed -= OnBlitzChange;
            blitz.Committed += OnBlitzChange;
            RefreshBlitz();
        }
        if (DebugPreferences is { } diagnostics)
        {
            diagnostics.Committed -= OnDebugChange;
            diagnostics.Committed += OnDebugChange;
        }
        if (_category == "layout") RefreshLayoutEditors();
        UpdateAdditionalOwners();
        return _work.RunAsync(async original =>
        {
            await RefreshAsync(original, token);
            if (original.IsAcceptedPublicationCurrent && !_unavailable)
            {
                // Initial Settings refresh takes a new publication generation.
                // Admit the native overview only after that exact initial read,
                // not an immediately obsolete earlier generation.
                _connectionOverviewReady = true;
                if (_category == "ai-providers")
                    _connectionsEditor?.SetActive(true);
                PublishConnectionHosts();
            }
            if (original.IsAcceptedPublicationCurrent && !_unavailable && LocalAssistant is { } assistant)
                await (_assistantStart ??= MountSettingsAssistantAsync(assistant));
            UpdateSettingsAssistant();
        }, actual => _initialization ??= actual);
    }
    internal void Deactivate()
    {
        Dispatcher.UIThread.VerifyAccess(); _active = false; ++_generation;
        ResetBrowserReview();
        if (DebugPreferences is { } diagnostics) diagnostics.Committed -= OnDebugChange;
        if (BlitzPreferencesStore is { } blitz) blitz.Committed -= OnBlitzChange;
        _connectionOverviewReady = false;
        _v10GuardianLoaded = false;
#if !ANDROID
        InvalidateLibraryReview();
#endif
        InvalidateCompactionView();
        _modelRemoval = null;
        _modelPolicy = null;
        _assistantState?.Cancel();
        UpdateSettingsAssistant();
        EndLayoutDrag(); _source.EndDisplayPreview(this); DeactivateAdditionalOwners(); RefreshInterfaceScale(); UpdatePageCommand();
    }

    private Task RunAuthorizedAsync(Func<CancellationToken, Task> body, CancellationToken token) => _work.RunAsync(async original =>
    {
        var generation = _generation;
        var category = _category;
        original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, token);
        if (!_active || _work.IsRetiring || !await original.AwaitAsync(IsAdmittedAsync(linked.Token)) ||
            !original.IsAcceptedPublicationCurrent) return;
        linked.Token.ThrowIfCancellationRequested();
        await original.AwaitAsync(body(linked.Token));
    });

    private static string? PolicyFor(string command) => command switch
    {
        "DulchePolicyAlways" => "always", "DulchePolicyResources" => "resources",
        "DulchePolicyActive" => "active", "DulchePolicyNever" => "never", _ => null
    };

    private bool IsDulcheLifecyclePage => _category is "local-models" or "local-general" or "haven-services" or "haven-model-memory";

    private Task _settingsInputWrite = Task.CompletedTask;

    private void RegisterSettingsInputs()
    {
        void ApplyAppearance(object target)
        {
            if (_category is "theme" or "theme-options") Apply("ApplyHomeAppearance", target);
        }
        NativeHomeThemePreferences.BindAppearanceLayout(_loader, _bindings, ApplyAppearance);
        HomeSettingsInputs.BindSwitch(_bindings, "MemoryEnabled", () => Apply("Memory.Toggle"));
        HomeSettingsInputs.BindSelect(_bindings, "MemoryFrequencies", frequency => Apply("Memory.Frequency", frequency), "Name");
        HomeSettingsInputs.BindSelect(_bindings, "BlitzModes", mode => Apply("Settings.BlitzMode", mode));
        HomeSettingsInputs.BindSelect(_bindings, "BlitzAnnotations", choice => Apply("Settings.BlitzAnnotations", choice));
        HomeSettingsInputs.BindSwitch(_bindings, "BlitzKeyboardEnabled", () => Apply("Settings.BlitzKeyboard"));
        HomeSettingsInputs.BindSwitch(_bindings, "SettingsDebugEnabled", () => Apply("Settings.ToggleDebug"));
        HomeSettingsInputs.BindSwitch(_bindings, "ProjectTasksEnabled", () => Apply("SettingsProjectTasks"));
        HomeSettingsInputs.BindSelect(_bindings, "DulchePolicyChoices", command => Apply((string)command));
        HomeSettingsInputs.BindSelect(_bindings, "FontSources", command => Apply((string)command));
        HomeSettingsInputs.BindSelect(_bindings, "SettingsV10ReviewRangeRows",
            range => Apply("SettingsV10GuardianReviewRange", range), "Key");
        HomeSettingsInputs.BindSelect(_bindings, "SettingsV10ReviewScopeRows",
            scope => Apply("SettingsV10GuardianReviewScope", scope), "Key");

        void Apply(string command, object? target = null)
        {
            if (!this.IsAttachedToVisualTree() || !IsEffectivelyVisible || !IsEffectivelyEnabled ||
                _pageCommands is { IsHosted: true, IsSelected: false } || IsActionAvailable(command) != true) return;
            var action = DispatchAsync(command, target).AsTask();
            _settingsInputWrite = _settingsInputWrite.IsCompleted ? action : Task.WhenAll(_settingsInputWrite, action);
            ObserveNotification(action);
        }
    }

    private void PublishDulchePolicy()
    {
        _bindings.Set("SettingsDulcheLifecycleVisible", _dulche is not null && IsDulcheLifecyclePage);
        _bindings.Set("HomeDulcheCanEdit", IsActionAvailable("DulchePolicyAlways") == true);
        if (_dulche is null || !IsDulcheLifecyclePage) return;
        var saved = _dulche.SavedPolicy;
        HomeSettingsInputs.SetChoices(_bindings, "DulchePolicyChoices", DulcheLocalClient.Policies.Select((policy, index) =>
            new Dictionary<string, object?>
            {
                ["Name"] = DulcheLocalClient.PolicyNames[index],
                ["Target"] = "DulchePolicy" + char.ToUpperInvariant(policy[0]) + policy[1..],
                ["IsSelected"] = saved == policy
            }).ToArray());
        var status = !DulcheLocalClient.Policies.Contains(saved) ? "Saved policy unavailable." : _dulcheStatus;
        _bindings.Set("DulchePolicyStatus", status ?? string.Empty);
        _bindings.Set("HasDulchePolicyStatus", !string.IsNullOrEmpty(status));
    }

    private static bool HasNativeSection(string category) => category is
        "ai-providers" or "security-privacy" or "ai-plugins" or "ai-skills"
        or "security-general" or "security-permissions" or "security-sandbox" or "apps-shared";

    private void DeactivateAdditionalOwners()
    {
        if (_installReview is not null) ClearInstallReview();
        LeaveChatMemory();
        LeavePersonalPage();
        if (_externalActive) _external?.Deactivate();
        _externalActive = false;
        _connectionsEditor?.SetActive(false);
        _additionalCategory = null;
    }

    private void UpdateAdditionalOwners()
    {
        if (!_active || !IsAlive || _additionalCategory == _category) return;
        DeactivateAdditionalOwners();
        _additionalCategory = _category;
        if (PersonalPage) PublishPersonal();
        if (MemoryPage) PublishChatMemory();
        if (_category == "ai-providers")
        {
            if (_connectionOverviewReady) _connectionsEditor?.SetActive(true);
            if (_external is not null)
            {
                _externalActive = true;
                _external.Activate();
            }
        }
        RefreshNativeSections();
        PublishConnectionHosts();
    }

    private void PublishConnectionHosts()
    {
        var connections = _category == "ai-providers";
        _bindings.Set("SettingsModelConnectionsVisible", connections && _connectionsEditor is not null);
        _bindings.Set("SettingsModelConnectionsUnavailable", connections && _connectionsEditor is null && DebugPreferences?.Current?.Value.Enabled == true);
    }

    private void OnConnectionEditorBusyChanged(object? sender, EventArgs args)
    { if (IsAlive) PublishConnectionHosts(); }


    private void OpenThemeCreator()
    {
        if (_category != "theme" || _themePage != ThemePage.Current)
        {
            if (_category != "theme") _creatorReturnCategory = _category;
            _search.Text = string.Empty;
            SelectCategory("theme", scroll: false, notify: CreatorOpen);
        }
        _creator.Open();
    }

    internal void FocusCategory() => FocusDirectoryItem(_category);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        if (_openInitialCreator && _active && _category == _initialCategory)
        {
            _openInitialCreator = false;
            if (IsActionAvailable("SettingsOptionsCreateTheme") == true) OpenThemeCreator();
        }
        if (_active && _initialDirectoryReveal)
        {
            _initialDirectoryReveal = false;
            RevealSelectedDirectoryItem();
        }
    }

    public bool? IsActionAvailable(string command) => IsAlive && _active && (command switch
    {
        "SettingsBack" or "SettingsOpenDashboard" => NavigateHomeAsync is not null,
        "SettingsToggleSection" or "SettingsDirectory" or "SettingsDirectoryLink" or "SettingsTheme" or "SettingsThemeOptions" or "SettingsLayout" or "SettingsAccessibility" => true,
        "SettingsFonts" => true,
        _ when command.StartsWith("Browser.", StringComparison.Ordinal) => CanEditBrowser(command),
        _ when command.StartsWith("Fonts.", StringComparison.Ordinal) => FontActionAvailable(command),
        "SettingsClearSearch" => _query.Length != 0,
        "SettingsOptionsAccent" or "SettingsOptionsAccessibility" => _category == "theme-options",
        "SettingsPaletteBack" => _category == "theme" && _themePage == ThemePage.Palette,
        "SettingsOptionsCreateTheme" => _category == "theme-options" && !IsBusy && !_unavailable,
        "Shortcut.Choose" or "Shortcut.ResetAll" or "Shortcut.Import" or "Shortcut.Export" or "Shortcut.Accept" or
        "Shortcut.Cancel" or "Shortcut.Save" or "Shortcut.Reset" or "Shortcut.Automations" or "Shortcut.Reload" => CanEditShortcuts,
        _ when command.StartsWith("Sidebar.", StringComparison.Ordinal) => SidebarAvailable(command),
        _ when command.StartsWith("Toolbar.", StringComparison.Ordinal) => ToolbarAvailable(command),
        "SettingsLayoutOpenNewTab" => _category == "layout" && LinkIsAvailable(LayoutNewTabLink),
        "SettingsLayoutAccessibility" => _category == "layout",
        "Settings.BlitzMode" => CanEditBlitz,
        "Settings.BlitzAnnotations" or "Settings.BlitzKeyboard" => CanEditBlitz && _blitzDisplayed?.Value.Mode == "On",
        "Settings.ToggleDebug" => CanSetDebugMode,
        "SettingsAccessibilityShortcuts" => _category == "accessibility",
        "SettingsInterfaceScaleApply" => CanApplyInterfaceScale,
        "SettingsInterfaceScaleRevert" => CanRevertInterfaceScale,
        "SettingsToggleNavigation" => _narrowLayout == false,
        "SettingsNarrowNavigation" => _active && IsAlive && _narrowLayout == true,
        "SettingsNarrowClose" => _active && IsAlive && _narrowNavOpen,
        _ when command.StartsWith("Memory.", StringComparison.Ordinal) => MemoryAvailable(command),
        _ when command.StartsWith("Personal.", StringComparison.Ordinal) => PersonalAvailable(command),
        _ when IsLocalGeneralCommand(command) => LocalGeneralActionAvailable(command),
        _ when IsV10SandboxCommand(command) => V10SandboxActionAvailable(command),
        "SettingsReviewPermissions" => _category == "security-permissions" && OpenPermissionReviewAsync is not null,
        _ when IsNativeSectionCommand(command) => NativeSectionActionAvailable(command),
#if !ANDROID
        "ToolLibrary.Check" => CanInspectLibrary,
        "ToolLibrary.Advance" => CanInspectLibrary && _libraryKey is not null,
#endif
        _ when IsSpacesStoreCommand(command) => SpacesStoreActionAvailable(command),
        _ when IsV10GuardianCommand(command) => V10GuardianActionAvailable(command),
        _ when IsV10CompactionCommand(command) => V10CompactionActionAvailable(command),
        _ when IsV10ActiveWorkCommand(command) => V10ActiveWorkActionAvailable(command),
        _ when IsV10ScheduledWorkCommand(command) => V10ScheduledWorkActionAvailable(command),
        _ when IsV10AgentCommand(command) => V10AgentActionAvailable(command),
        "RefreshHomeAppearance" => !IsBusy && !_unavailable,
        "ApplyHomeAppearance" or "HomeCreateTheme" => !IsBusy && !_unavailable && _source.CanEdit,
        _ when PolicyFor(command) is not null => _dulche is not null && IsDulcheLifecyclePage && !IsBusy && !_unavailable,
        _ => false
    });

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_work.IsRetiring) return ValueTask.CompletedTask; // Already queued presentation acquires no new business work.
        // Reject a second gesture captured before the first one refreshed
        // its disabled state without turning it into a failure at shutdown.
        if (command.StartsWith("Memory.", StringComparison.Ordinal) && !MemoryAvailable(command))
            return ValueTask.CompletedTask;
        if (command.StartsWith("Browser.", StringComparison.Ordinal))
            return IsActionAvailable(command) == true ? new(ChangeBrowserAsync(command, parameter, cancellationToken)) : ValueTask.CompletedTask;
        if (command == "Shortcut.Choose")
        {
            if (CanEditShortcuts && _keymapReview == null) ChooseShortcut(parameter);
            return ValueTask.CompletedTask;
        }
        if (command == "Shortcut.Cancel" && CanEditShortcuts)
        {
            CancelKeymapReview();
            ShortcutFeedback("");
            return ValueTask.CompletedTask;
        }
        if (command.StartsWith("Shortcut.", StringComparison.Ordinal))
            return IsActionAvailable(command) == true ? new(HandleShortcutAsync(command, cancellationToken)) : ValueTask.CompletedTask;
#if !ANDROID
        if (command is "ToolLibrary.Check" or "ToolLibrary.Advance")
            return new(ReviewToolLibraryAsync(command == "ToolLibrary.Advance", parameter, cancellationToken));
#endif
        if (IsActionAvailable(command) != true) throw new InvalidOperationException("This Home Settings action is unavailable.");
        if (command.StartsWith("Fonts.", StringComparison.Ordinal)) return DispatchFonts(command, parameter, cancellationToken);
        if (command.StartsWith("Sidebar.", StringComparison.Ordinal)) return DispatchSidebar(command, parameter, cancellationToken);
        if (command.StartsWith("Toolbar.", StringComparison.Ordinal)) return DispatchToolbar(command, parameter, cancellationToken);
        if (IsSpacesStoreCommand(command)) return new(RunSpacesStoreActionAsync(command, cancellationToken));
        if (IsV10GuardianCommand(command)) return new(RunV10GuardianActionAsync(command, parameter, cancellationToken));
        if (IsV10CompactionCommand(command)) return new(RunV10CompactionActionAsync(command, parameter, cancellationToken));
        if (IsV10ActiveWorkCommand(command)) return new(RunV10ActiveWorkActionAsync(command, parameter, cancellationToken));
        if (IsV10ScheduledWorkCommand(command)) return new(RunV10ScheduledWorkActionAsync(command, parameter, cancellationToken));
        if (IsV10AgentCommand(command)) return new(RunV10AgentActionAsync(command, parameter, cancellationToken));
        if (command.StartsWith("Memory.", StringComparison.Ordinal)) return new(ChangeMemoryAsync(command, parameter, cancellationToken));
        if (command.StartsWith("Personal.", StringComparison.Ordinal)) return new(RunPersonalAsync(command, parameter, cancellationToken));
        if (IsLocalGeneralCommand(command)) return new(RunLocalGeneralActionAsync(command, cancellationToken));
        if (IsV10SandboxCommand(command)) return new(RunV10SandboxActionAsync(command, parameter, cancellationToken));
        if (command == "SettingsReviewPermissions")
            return new(RunAuthorizedAsync(OpenPermissionReviewAsync!, cancellationToken));
        if (IsNativeSectionCommand(command))
            return new(RunNativeSectionCommandAsync(command, parameter, cancellationToken));
        if (_dulche is not null && PolicyFor(command) is { } selected)
        {
            return new(_work.RunAsync(async original =>
            {
                var generation = _generation;
                original.BindPublicationGuard(() => _active && IsAlive && generation == _generation);
                _busyCount++;
                try
                {
                    RefreshBindings();
                    if (!await original.AwaitAsync(IsAdmittedAsync(original.Token))) { Deny(original, false); return; }
                    if (!original.IsAcceptedPublicationCurrent) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    await original.AwaitAsync(_dulche.SelectPolicyAsync(selected, original.Token));
                    _dulcheStatus = "Saved.";
                }
                catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException)
                { _dulcheStatus = "Dulche could not confirm the change: " + error.Message; }
                finally { _busyCount--; if (original.IsAcceptedPublicationCurrent) RefreshBindings(); }
            }));
        }
        var scale = command == "SettingsInterfaceScaleApply" ? InterfaceScaleWrite : null;
        var scaleRequest = _interfaceScaleRequest;
        var accessibilitySwitch = command == "ApplyHomeAppearance" && IsAccessibilitySwitchIntent(parameter);
        var displayChange = command == "ApplyHomeAppearance" && ReferenceEquals(parameter, _bindings.Get("HomeDisplayTarget"));
        switch (command)
        {
            case "SettingsInterfaceScaleRevert":
                RevertInterfaceScale();
                return ValueTask.CompletedTask;
            case "SettingsBack":
            case "SettingsOpenDashboard":
                var dashboard = command == "SettingsOpenDashboard";
                return ReviewSidebarBeforeLeaving(dashboard) ? ValueTask.CompletedTask :
                    new(NavigateHomeAsync!(dashboard, cancellationToken));
            case "SettingsClearSearch":
                ClearSearch();
                return ValueTask.CompletedTask;
            case "SettingsToggleNavigation":
                _directoryCollapsed = !_directoryCollapsed;
                _peekDirectory = false;
                AnimateDirectory();
                return ValueTask.CompletedTask;
            case "SettingsNarrowNavigation":
                _narrowNavOpen = true;
                RefreshBindings();
                _loader.RefreshBindings();
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_active || !IsAlive || !_narrowNavOpen || _pageCommands is { IsHosted: true, IsSelected: false }) return;
                    UpdateDirectoryAutomation();
                    FocusDirectoryItem(_category);
                }, DispatcherPriority.Loaded);
                return ValueTask.CompletedTask;
            case "SettingsNarrowClose":
                CloseNavigationDrawer();
                return ValueTask.CompletedTask;
            case "SettingsToggleSection":
                if (parameter is string section && _categoryRows.FirstOrDefault(item => item.Key == section) is { Branch: true } branch)
                    SetGroupExpanded(section, !branch.Expanded);
                return ValueTask.CompletedTask;
            case "SettingsDirectory":
                if (parameter is string selectedCategory && _categoryRows.FirstOrDefault(row => row.Key == selectedCategory) is { } row)
                {
                    if (row.Parent is null) SetGroupExpanded(row.Key, !row.Expanded);
                    else SelectCategory(row.Key);
                }
                return ValueTask.CompletedTask;
            case "SettingsDirectoryLink":
                return parameter is HomeSettingsCatalog.Link link && _links.Any(current => ReferenceEquals(current, link)) && LinkIsAvailable(link)
                    ? OpenDirectoryLinkAsync(link, cancellationToken) : ValueTask.CompletedTask;
            case "SettingsTheme":
            case "SettingsLayout":
            case "SettingsAccessibility":
                SelectCategory(command["Settings".Length..].ToLowerInvariant());
                return ValueTask.CompletedTask;
            case "SettingsFonts":
                OpenRelatedCategory("fonts");
                return ValueTask.CompletedTask;
            case "SettingsThemeOptions":
                SelectCategory("theme-options");
                return ValueTask.CompletedTask;
            case "SettingsOptionsAccent":
                OpenRelatedCategory("theme", ThemePage.Palette);
                return ValueTask.CompletedTask;
            case "SettingsPaletteBack":
                OpenRelatedCategory("theme", ThemePage.Gallery);
                return ValueTask.CompletedTask;
            case "SettingsOptionsAccessibility":
                OpenRelatedCategory("accessibility");
                return ValueTask.CompletedTask;
            case "Settings.BlitzMode":
            case "Settings.BlitzAnnotations":
            case "Settings.BlitzKeyboard":
                return SaveBlitzAsync(command, parameter, cancellationToken);
            case "Settings.ToggleDebug":
                return SetDebugModeAsync(cancellationToken);
            case "SettingsLayoutOpenNewTab":
                return OpenDirectoryLinkAsync(LayoutNewTabLink, cancellationToken);
            case "SettingsAccessibilityShortcuts":
                OpenRelatedCategory("haven-shortcuts");
                return ValueTask.CompletedTask;
            case "SettingsLayoutAccessibility":
                OpenRelatedCategory("accessibility", focusInterfaceScale: true);
                return ValueTask.CompletedTask;
            case "SettingsOptionsCreateTheme":
            case "HomeCreateTheme":
                OpenThemeCreator();
                return ValueTask.CompletedTask;
        }
        parameter = NativeHomeThemePreferences.CaptureDisplayDraft(parameter, _bindings);
        return new(_work.RunAsync(async original =>
        {
            if (command == "RefreshHomeAppearance")
            {
                NativeHomeThemePreferences.ReloadDisplayDraft(_bindings);
                await RefreshAsync(original, cancellationToken);
                return;
            }
            var generation = _generation;
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation);
            cancellationToken.ThrowIfCancellationRequested();
            NativeHomeThemePreferences.SettingsWriteOutcome? write = null;
            _busyCount++;
            try
            {
                RefreshBindings();

                if (!await original.AwaitAsync(IsAdmittedAsync(original.Token)))
                { Deny(original, false); return; }
                if (!original.IsAcceptedPublicationCurrent) return;
                if (scale is not null && (!IsInterfaceScalePage || scaleRequest != _interfaceScaleRequest)) return;
                cancellationToken.ThrowIfCancellationRequested();
                if (scale is not null)
                {
                    parameter = CaptureInterfaceScaleWrite(scale);
                    if (parameter is null)
                    {
                        original.RunAcceptedPublicationCallback(() => RejectInterfaceScaleWrite(scale));
                        return;
                    }
                }
                write = LastWrite = _source.CreateSettingsWriteOutcome();
                // The preference owner retains its actual business lifetime. A tab's private
                // retirement token is not permission to cancel a global atomic preference write.
                var receipt = await original.AwaitAsync(write.ApplyAsync(parameter));
                if (!original.IsAcceptedPublicationCurrent) return;
                if (!await original.AwaitAsync(IsAdmittedAsync(original.Token)))
                { Deny(original, receipt.Succeeded); return; }
                original.RunAcceptedPublicationCallback(() =>
                {
                    _status = receipt.Succeeded ? "Appearance saved." : receipt.Diagnostic ??
                        "Appearance changed. Refresh before choosing again.";
                    if (accessibilitySwitch && receipt.Code == "PermissionDenied") _unavailable = true;
                    if (scale is not null) CompleteInterfaceScaleWrite(scale, receipt);
                    if (displayChange)
                    {
                        _bindings.Set("HomeDisplaySaveFailed", !receipt.Succeeded);
                        _bindings.Set("HomeDisplayStatus", receipt.Succeeded ? "Display settings saved" : "Display settings could not be saved. Retry or reload saved levels.");
                    }
                    RefreshBindings();
                });
            }
            catch (Exception cause)
            {
                if (write?.RetainPostCommitFailure(null, cause) == true)
                {
                    // AwaitAsync already retains an actual failed source. Preserve the confirmed
                    // save outcome independently; no UI observer can replay Set or invent failure.
                    original.Retain(cause);
                    Deny(original, true);
                    return;
                }
                if (original.IsAcceptedPublicationCurrent) Deny(original, false);
                throw;
            }
            finally
            {
                _busyCount--;
                if (original.IsAcceptedPublicationCurrent)
                    try { original.RunAcceptedPublicationCallback(RefreshBindings); }
                    catch (Exception cause)
                    {
                        if (write?.RetainPostCommitFailure(null, cause) != true) throw;
                        original.Retain(cause); _unavailable = true;
                        _status = NativeHomeThemePreferences.SettingsWriteOutcome.SavedObservationDiagnostic;
                    }
            }
        }));
    }

    private static readonly HomeSettingsCatalog.Link LayoutNewTabLink = new("New Tab", string.Empty, "Customise",
        Address: AppContentAddress.Parse("browse://newtab/customise"));

    private bool LinkIsAvailable(HomeSettingsCatalog.Link link) =>
        link.Category is not null
        || link.Owner.HasValue && OpenOwnerAsync is not null
        || link.Address is { } address && NavigateContentAsync is not null && ContentAvailable?.Invoke(address) != false
           && (!HomeSettingsCatalog.IsNewTabCustomisationAddress(address) || NewTabCustomisationAvailable)
        || link.App is { } app && NavigateContentAsync is not null && _nativeApps.ContainsKey(app);

    private ValueTask OpenDirectoryLinkAsync(HomeSettingsCatalog.Link link, CancellationToken token)
    {
        if (link.Category is { } related)
        {
            OpenRelatedCategory(related);
            return ValueTask.CompletedTask;
        }

        var generation = _generation;
        var category = _category;
        return new(_work.RunAsync(async original =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, token);
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category);
            linked.Token.ThrowIfCancellationRequested();
            var admitted = await original.AwaitAsync(IsAdmittedAsync(linked.Token));
            if (!original.IsAcceptedPublicationCurrent) return;
            if (!admitted)
            {
                original.RunAcceptedPublicationCallback(() => SetBrowseStatus("Reopen Settings for the current profile."));
                return;
            }
            linked.Token.ThrowIfCancellationRequested();
            var status = string.Empty;
            if (link.Owner is { } owner && OpenOwnerAsync is { } open)
            {
                var receipt = await original.AwaitAsync(open(owner, linked.Token));
                if (!receipt.Opened) status = receipt.Message ?? "This setting is currently unavailable.";
            }
            else
            {
                var address = link.Address;
                if (link.App is { } app && _nativeApps.ContainsKey(app)) address = HomeLaunchRouteResolver.Resolve(app);
                if (address is null || NavigateContentAsync is not { } navigate ||
                    !await original.AwaitAsync(navigate(address, linked.Token)))
                    status = "Haven could not open this destination. Try again.";
            }
            original.RunAcceptedPublicationCallback(() => SetBrowseStatus(status));
        }));
    }

    private void SetBrowseStatus(string status)
    {
        _bindings.Set("SettingsBrowseStatus", status);
        _bindings.Set("SettingsHasBrowseStatus", status.Length != 0);
    }

    private static CuiDocument LoadSettingsDocument()
    {
        using var stream = typeof(HomeSettingsDestinationPage).Assembly.GetManifestResourceStream("Haven.Desktop.Home.Settings.cui")
            ?? throw new InvalidDataException("The Home Settings document is missing.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "HomeSettings.cui");
        if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The Home Settings document is invalid: " + string.Join("; ",
                parser.Diagnostics.Diagnostics.Select(item => item.ToString())));
        var home = HavenOS.Home.HomeCuiSurface.LoadDefault().Document;
        var appearance = home.Components
            .SelectMany(component => component.DescendantsAndSelf())
            .Single(component => component.AuthoredId == "home-appearance-settings");
        var keyboard = LoadKeyboardReference();
        return document with
        {
            Actions = home.Actions.Concat(document.Actions).ToDictionary(action => action.Key, action => action.Value, StringComparer.Ordinal),
            Components = document.Components.Select(IncludeSettingsFragments).ToArray()
        };

        CuiComponent IncludeSettingsFragments(CuiComponent component) => new(component.Type, component.Name,
            component.Classes, component.Properties, component.Actions,
            component.AuthoredId switch
            {
                "home-settings-appearance-host" => [appearance],
                "home-settings-keyboard-host" => [keyboard],
                _ => component.Children.Select(IncludeSettingsFragments).ToArray()
            },
            component.Condition, component.List, component.Span, component.DefaultTheme, component.Repeat,
            component.ElseChildren, component.Groups, component.IsDefinition, component.PropertyRegion)
        { Text = component.Text, TextParts = component.TextParts };
    }

    private void ApplyResponsiveLayout(double width)
    {
        var scale = _source.Context.Current.Accessibility.DisplayScale;
        width = CuiInterfaceScale.LogicalWidth(width, scale);
        var logicalHeight = CuiInterfaceScale.LogicalWidth(Bounds.Height, scale);
        var narrow = width < 790;
        var shallow = narrow && scale > 1 && logicalHeight is > 0 and < 300;
        var orientationChanged = _narrowLayout.HasValue && _narrowLayout.Value != narrow;
        _narrowLayout = narrow;
        if (!narrow) _narrowNavOpen = false;
        _bindings.Set("SettingsNarrowLayout", narrow);
        SetDrawerVisible(narrow && _narrowNavOpen);
        _bindings.Set("SettingsCategoriesVisible", !narrow);
        _directoryWidthLimit = Math.Clamp(width * .42, 240, 460);
        _directoryDefaultWidth = width >= 1120 ? 278 : 240;
        _directoryMotion.Set(narrow || !_directoryCollapsed || _peekDirectory, animate: false);
        PaintDirectory();
        _bindings.Set("SettingsRows", narrow ? "Auto 1fr" : "1fr");
        _bindings.Set("SettingsContentRow", narrow ? 1 : 0);
        _bindings.Set("SettingsContentColumn", narrow ? 0 : 1);
        _bindings.Set("SettingsNavHeight", shallow ? Math.Min(116d, logicalHeight * .46) : narrow ? double.PositiveInfinity : double.PositiveInfinity);
        _bindings.Set("SettingsNavPadding", shallow ? "8 5" : narrow ? "12 6" : "12 4 12 12");
        _bindings.Set("SettingsNavGap", shallow ? 5d : 10d);
        _bindings.Set("SettingsNavTitleHeight", shallow ? 30d : narrow ? 36d : 46d);
        _bindings.Set("SettingsNavHeaderColumns", shallow ? "Auto 1fr" : "1fr");
        _bindings.Set("SettingsNavHeaderRows", shallow ? "Auto" : "Auto Auto");
        _bindings.Set("SettingsNavShowTitle", !shallow || width >= 300);
        _bindings.Set("SettingsNavSearchRow", shallow ? 0 : 1);
        _bindings.Set("SettingsNavSearchColumn", shallow ? 1 : 0);
        _bindings.Set("SettingsDrawerWidth", Math.Clamp(width - 16, 120, 320));
        _bindings.Set("SettingsSelectWidth", Math.Clamp(width - 44, 64, 300));
        _bindings.Set("SettingsTilePadding", narrow ? "14 12" : "18 12");
        _bindings.Set("SettingsTileGap", narrow ? 10d : 12d);
        // The desktop rail also consumes width before the list and detail panes are measured.
        var stackDetails = width < 1060;
        _bindings.Set("SettingsDetailColumns", stackDetails ? "1fr" : "1fr 1fr");
        _bindings.Set("SettingsGrantColumns", stackDetails ? "1fr" : "1.35fr 1fr");
        _bindings.Set("SettingsDetailRows", stackDetails ? "Auto Auto" : "Auto");
        _bindings.Set("SettingsDetailRow", stackDetails ? 1 : 0);
        _bindings.Set("SettingsDetailColumn", stackDetails ? 0 : 1);
        _bindings.Set("SettingsAccessibilityPadding", shallow ? "12 6 12 8" : narrow ? "14 12 14 16" : "16 18 20 44");
        _bindings.Set("SettingsOptionsPadding", shallow ? "12 8 12 68" : narrow ? "14 14 14 68" : "16 18 20 64");
        _bindings.Set("SideColumns", width < 620 ? "1fr" : "246 1fr");
        _bindings.Set("SideRows", width < 620 ? "Auto Auto" : "Auto");
        _bindings.Set("SideToolsColumn", width < 620 ? 0 : 1);
        _bindings.Set("SideToolsRow", width < 620 ? 1 : 0);
        _bindings.Set("SidePreviewHeight", width < 620 ? 290d : Math.Clamp(logicalHeight - 310, 320d, 580d));
        _bindings.Set("SettingsLayoutPadding", shallow ? "12 8 12 10" : narrow ? "14 12 14 24" : "16 18 20 44");
        _bindings.Set("FontsShowPreview", width >= 856 || narrow && width >= 590);
        _bindings.Set("FontsRoleColumns", width >= 856 || narrow && width >= 590 ? "120 1fr 196" : "86 0 1fr");
        _bindings.Set("FontsWide", width >= 516);
        _bindings.Set("SettingsOptionsRows", narrow ? "Auto Auto" : "Auto");
        _bindings.Set("SettingsOptionsColumns", narrow ? "1fr" : "1fr Auto");
        _bindings.Set("SettingsOptionsControlRow", narrow ? 1 : 0);
        _bindings.Set("SettingsOptionsControlColumn", narrow ? 0 : 1);
        if (orientationChanged) RevealSelectedDirectoryItem();
    }

    private bool Matches(string terms) => terms.Contains(_query, StringComparison.OrdinalIgnoreCase);

    private ScrollViewer? CategoryScroll() => this.GetVisualDescendants().OfType<CuiContainerControl>()
        .FirstOrDefault(control => control.Name == (_narrowLayout == true
            ? "home-settings-narrow-drawer-panel" : "home-settings-categories"))?.Child as ScrollViewer;

    private void ClearSearch()
    {
        _search.Text = string.Empty;
        _search.Focus(NavigationMethod.Tab);
    }

    private void CloseNavigationDrawer()
    {
        _narrowNavOpen = false;
        SetDrawerVisible(false);
        this.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.Name == "home-settings-narrow-navigation")?.Focus(NavigationMethod.Tab);
    }

    private void FilterCategories()
    {
        var query = _search.Text?.Trim() ?? string.Empty;
        if (_query == query) return;
        if (_query.Length == 0) _offsetBeforeSearch = CategoryScroll()?.Offset ?? default;
        _query = query;
        _searchExpanded.Clear();
        if (_narrowLayout == true && query.Length > 0) _narrowNavOpen = true;
        PublishDirectory();
        Dispatcher.UIThread.Post(() =>
        {
            if (query == _query && CategoryScroll() is { } scroll)
                scroll.Offset = query.Length == 0 ? _offsetBeforeSearch : default;
        }, DispatcherPriority.Loaded);
    }

    private string[] SearchTerms() =>
        _query.Split([' ', '&', '/', '-', ',', '.'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IncludesTerms(string text, string[] terms) =>
        terms.All(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static string SearchText(HomeSettingsCatalog.Destination item) => $"{item.Label} {item.Keywords} {item.Description}";

    private bool ShowDestination(HomeSettingsCatalog.Destination item)
    {
        if (item.App is { } app) return _nativeApps.ContainsKey(app);
        return item.Key switch
        {
            "global-general" => false,
            "apps-shared" or "security-general" => LocalPreferences != null,
            "local-general" => AppPaths != null,
            "account-storage" => PersonalCloudClient.Enabled || _cloudSession != null,
            "account-subscriptions" => DebugPreferences?.Current?.Value.Enabled == true,
            "account-mesh" or "sync" => _nativeApps.ContainsKey("mesh"),
            "ai-personalisation" => MemoryOwner != null,
            "extensions" => BrowserOwner?.Invoke()?.CanManageBrowserExtensions == true,
            "site-permissions" or "window-startup" => BrowserOwner?.Invoke() != null,
            "developer-tools" => BrowserOwner?.Invoke()?.EngineAvailable == true,
            "contextual-agents" => V10ContextualAgents != null,
            "active-work" => V10ActiveWork != null,
            "scheduled-work" => V10ScheduledWork != null,
            "context-compaction" => V10Compaction != null && _compactionConversation.HasValue,
            "ai-voice" => LocalPreferences?.CustomVoiceProfiles != null || _nativeApps.ContainsKey("voice-vision"),
            "work" or "create" or "develop" or "organise" or "coordinate" => HomeSettingsCatalog.Children(item.Key).Any(ShowDestination),
            "haven-services" or "haven-model-memory" => _dulche != null,
            "advanced" => DebugPreferences != null,
            _ => true
        };
    }

    // Searching and folding the tree must not rebuild active editors,
    // rebind an in-progress draft or schedule unrelated service reads.
    private void PublishDirectory()
    {
        var rows = new List<CategoryRow>();
        var terms = SearchTerms();
        bool Includes(string text) => IncludesTerms(text, terms);

        foreach (var group in HomeSettingsCatalog.Groups)
        {
            var sections = new List<CategoryRow>();
            var groupMatches = Includes(group.Label);
            foreach (var section in HomeSettingsCatalog.Children(group.Key).Where(ShowDestination))
            {
                var includeSectionChildren = groupMatches || Includes(section.Label);
                var sectionMatches = includeSectionChildren || Includes(SearchText(section));
                var children = HomeSettingsCatalog.Children(section.Key).Where(ShowDestination)
                    .Where(child => includeSectionChildren || Includes($"{section.Label} {SearchText(child)}")).ToArray();
                if (!sectionMatches && children.Length == 0) continue;
                var open = terms.Length == 0 ? !_foldedSections.Contains(section.Key) :
                    _searchExpanded.GetValueOrDefault(section.Key, true);
                sections.Add(DestinationRow(section) with { Branch = children.Length != 0, Expanded = open });
                if (open) sections.AddRange(children.Select(DestinationRow));
            }
            if (sections.Count == 0) continue;
            var expanded = IsGroupExpanded(group.Key);
            var icon = group.Key switch { "apps" => "icon:apps", "local" => "icon:window", _ => "icon:settings" };
            rows.Add(new(group.Key, null, group.Label, group.Subtitle, icon, expanded, false));
            if (expanded) rows.AddRange(sections);
        }
        _categoryRows = rows.ToArray();
        _bindings.Set("SettingsDirectoryRows", _categoryRows.Select((row, index) =>
        {
            var isTreeChild = row.Parent is not null && row.Icon is null;
            var nextIsSameParent = isTreeChild && index + 1 < _categoryRows.Length &&
                _categoryRows[index + 1].Parent == row.Parent && _categoryRows[index + 1].Icon is null;
            return new Dictionary<string, object?>
            {
                ["Key"] = row.Key, ["Label"] = row.Label, ["Subtitle"] = row.Subtitle, ["Icon"] = row.Icon,
                ["HasIcon"] = row.Icon is not null, ["IsGroup"] = row.Parent is null, ["Selected"] = row.Selected,
                ["IsTreeChild"] = isTreeChild,
                ["Branch"] = row.Branch,
                ["BranchName"] = (row.Expanded ? "Collapse " : "Expand ") + row.Label,
                ["HasTreeContinue"] = isTreeChild && nextIsSameParent,
                ["IsTreeLast"] = isTreeChild && !nextIsSameParent,
                ["TreeOpacity"] = row.Selected ? 0.16d : 0.42d,
                ["AccessibleName"] = row.Parent is null ? $"{row.Label}, {row.Subtitle}" : row.Label,
                ["Height"] = row.Parent is null ? 44d : 38d,
                ["FontSize"] = row.Parent is null ? 14d : row.Icon is null ? 13d : 13.5d,
                ["Padding"] = row.Parent is null ? "10 7" : row.Icon is null ? "34 5 10 5" : row.Branch ? "10 5 38 5" : "10 5",
                ["Radius"] = 9d,
                ["Weight"] = row.Parent is null ? 750 : row.Selected ? 700 : 600,
                ["Chevron"] = row.Expanded ? "icon:chevron-down" : "icon:chevron-right"
            };
        }).ToArray());
        _bindings.Set("SettingsHasQuery", _query.Length != 0);
        _bindings.Set("SettingsNoMatches", rows.Count == 0);
        _bindings.Set("SettingsNarrowLayout", _narrowLayout == true);
        SetDrawerVisible(_narrowLayout == true && _narrowNavOpen);
        PaintDirectory();
        Dispatcher.UIThread.Post(UpdateDirectoryAutomation, DispatcherPriority.Loaded);

        CategoryRow DestinationRow(HomeSettingsCatalog.Destination entry)
        {
            var isSection = !HomeSettingsCatalog.TryGet(entry.Parent, out _);
            var icon = entry.App is { } app && _nativeApps.TryGetValue(app, out var registered)
                ? HomeAppBrandingIcons.SourceFor(registered.IconKey, registered.CanonicalId, registered.Source)
                : "icon:" + entry.Icon;
            return new(entry.Key, entry.Parent, entry.Label, string.Empty, isSection ? icon : null, false, entry.Key == _category);
        }
    }

    private void PublishCategory()
    {
        PublishDirectory();
        _bindings.Set("SettingsShowsAppearance", _category == "theme");
        _bindings.Set("SettingsAccessibilitySelected", _category == "accessibility");
        _bindings.Set("SettingsLayoutSelected", _category == "layout");
        RefreshContentWidth();
        if (_category == "layout") RefreshLayoutEditors();
        else EndLayoutDrag();
        _bindings.Set("SettingsLayoutCustomiseAvailable", LinkIsAvailable(LayoutNewTabLink));
        _bindings.Set("SettingsAppearanceSelected", _category == "appearance");
        _bindings.Set("SettingsThemeOptionsSelected", _category == "theme-options");
        _bindings.Set("SettingsCatalogSelected", _category is not ("appearance" or "theme" or "theme-options" or "fonts" or "layout" or "accessibility"));
        _bindings.Set("HomeFontShortcut", true);
        _bindings.Set("SettingsFontsSelected", _category == "fonts");
        RefreshFontSettings();

        var item = HomeSettingsCatalog.Get(_category);
        var scope = HomeSettingsCatalog.GroupFor(item).Scope;
        AutomationProperties.SetName(this, $"{scope} settings, {(_themePage == ThemePage.Palette ? CategoryTitle : item.Label)}");
        _bindings.Set("SettingsCatalogScope", scope);
        _bindings.Set("SettingsCatalogTitle", item.Label);
        PublishPersonal();
        _bindings.Set("SettingsCatalogDescription", item.Description);
        PublishBrowserPreferences();
        PublishKeyboardReference();
        _bindings.Set("SettingsShowScope", scope != "Global");
        _bindings.Set("SettingsShowCatalogDescription", true);
        _bindings.Set("SettingsCatalogAvailability", item.Availability);
        PublishDulchePolicy();
        RefreshBlitz();
        _bindings.Set("SettingsDulcheProviderVisible", _external is not null && _category == "ai-providers");
        PublishConnectionHosts();
        var voiceProfiles = _category == "ai-voice" ? LocalPreferences?.CustomVoiceProfiles : null;
        _bindings.Set("SettingsVoiceProfilesVisible", voiceProfiles is not null);
        _bindings.Set("SettingsVoiceProfilesStatus", voiceProfiles is null ? "" : voiceProfiles.Count == 0
            ? "No custom voice profiles are stored. Built-in profiles remain available to 9to1 Voice."
            : $"{voiceProfiles.Count} custom voice profile{(voiceProfiles.Count == 1 ? string.Empty : "s")} stored locally.");
        _bindings.Set("SettingsPermissionActionsVisible", _category == "security-permissions" && OpenPermissionReviewAsync != null);
        _bindings.Set("SettingsPermissionReviewAvailable", _category == "security-permissions" && OpenPermissionReviewAsync is not null);
        RefreshSpacesStoreBindings();
#if !ANDROID
        PresentToolLibrary();
#endif
        RefreshLocalGeneralBindings();
        MaybeScheduleLocalGeneralLoad();
        RefreshV10SandboxBindings();
        MaybeScheduleV10SandboxLoad();
        RefreshV10GuardianBindings();
        MaybeScheduleV10GuardianLoad();
        PublishChatMemory();
        RefreshV10CompactionBindings();
        MaybeScheduleV10CompactionLoad();
        RefreshV10ActiveWorkBindings();
        MaybeScheduleV10ActiveWorkLoad();
        RefreshV10ScheduledWorkBindings();
        MaybeScheduleV10ScheduledWorkLoad();
        RefreshV10AgentBindings();
        MaybeScheduleV10AgentLoad();
        var debugging = DebugPreferences?.Current?.Value.Enabled == true;
        _bindings.Set("SettingsHasCatalogAvailability", debugging && item.Availability is not null && !PersonalPage && !MemoryPage &&
            !(_dulche is not null && IsDulcheLifecyclePage) &&
            !HasNativeSection(_category) &&
            !(V10Compaction is not null && _category == "context-compaction") &&
            !(V10ActiveWork is not null && _category == "active-work") &&
            !(V10ScheduledWork is not null && _category == "scheduled-work") &&
            !(V10ContextualAgents is not null && _category == "contextual-agents"));
        _links = BrowserDestinations(item.Key)
            .Concat(HomeSettingsCatalog.Children(item.Key).Where(ShowDestination).Select(child => HomeSettingsCatalog.Related(child.Key)))
            .Concat(item.Actions ?? [])
            .Where(link => link.Category == null || ShowDestination(HomeSettingsCatalog.Get(link.Category)))
            .Where(link => debugging || LinkIsAvailable(link))
            .DistinctBy(link => (link.Category, link.Label, link.Address, link.Owner, link.App)).ToArray();
        _bindings.Set("SettingsHasCatalogLinks", _links.Count > 0);
        _bindings.Set("SettingsCatalogLinks", _links.Select((link, index) =>
        {
            var related = link.Category is { } key ? HomeSettingsCatalog.Get(key) : null;
            var label = related?.Label ?? link.Label;
            var available = LinkIsAvailable(link);
            return new Dictionary<string, object?>
            {
                ["Key"] = $"{_category}-{index}", ["Target"] = link, ["Label"] = label, ["Action"] = link.Action,
                ["Description"] = link.Description.Length > 0 ? link.Description : related?.Description,
                ["Icon"] = "icon:" + (related?.Icon ?? LinkIcon(link)),
                ["Arrow"] = related is null ? "icon:arrow-up-right" : "icon:chevron-right",
                ["AccessibleName"] = $"{link.Action} {label}", ["Available"] = available, ["Unavailable"] = !available
            };
        }).ToArray());
    }

    internal static string DirectoryItemId(string key) => $"id:home-settings-directory|key:{key.Length}:{key}/id:home-settings-directory-item";

    private string VisibleDirectoryId(string key) => _narrowLayout == true
        ? $"id:home-settings-narrow-directory|key:{key.Length}:{key}/id:home-settings-narrow-directory-item"
        : DirectoryItemId(key);

    private Dictionary<string, Button> DirectoryButtons()
    {
        var name = _narrowLayout == true ? "home-settings-narrow-directory-item" : "home-settings-directory-item";
        var available = this.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Name == name)
            .ToDictionary(button => CuiRuntimeIdentity.GetStableId(button)!);
        return _categoryRows.Where(row => available.ContainsKey(VisibleDirectoryId(row.Key)))
            .ToDictionary(row => row.Key, row => available[VisibleDirectoryId(row.Key)]);
    }

    private void UpdateDirectoryAutomation()
    {
        if (!IsAlive) return;
        var controls = DirectoryButtons();
        foreach (var row in _categoryRows)
            if (controls.TryGetValue(row.Key, out var button))
                SetDirectoryAutomation(button, row);
    }

    private static void SetDirectoryAutomation(Button button, CategoryRow row)
    {
        AutomationProperties.SetAutomationId(button, "home-settings-" + row.Key);
        AutomationProperties.SetItemStatus(button, row.Parent is null
            ? row.Expanded ? "Expanded" : "Collapsed"
            : row.Selected ? "Current page" : null);
    }

    private void RevealSelectedDirectoryItem()
    {
        var version = ++_directoryRevealVersion;
        var category = _category;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_active || !IsAlive || !this.IsAttachedToVisualTree() || version != _directoryRevealVersion ||
                _category != category) return;
            if (DirectoryButtons().TryGetValue(category, out var button)) button.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void FocusDirectoryItem(string key)
    {
        if (!DirectoryButtons().TryGetValue(key, out var button)) return;
        button.Focus(NavigationMethod.Directional);
        button.BringIntoView();
    }

    private void OpenRelatedCategory(string category, ThemePage page = ThemePage.Current, bool focusInterfaceScale = false)
    {
        _search.Text = string.Empty;
        SelectCategory(category, page);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_active || !IsAlive || _category != category || _themePage != page ||
                _pageCommands is { IsHosted: true, IsSelected: false }) return;
            if (focusInterfaceScale && _interfaceScale.IsEffectivelyVisible && _interfaceScale.Focus(NavigationMethod.Tab))
                _interfaceScale.BringIntoView();
            else if (page == ThemePage.Palette)
                this.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.Name == "home-palette-back")?.Focus(NavigationMethod.Tab);
            else FocusDirectoryItem(category);
        }, DispatcherPriority.Loaded);
    }

    private void SelectCategory(string category, ThemePage page = ThemePage.Current, bool scroll = true, bool notify = true)
    {
        var changed = _category != category || _themePage != page;
#if !ANDROID
        if (changed) InvalidateLibraryReview();
#endif
        if (changed)
        {
            ResetBrowserReview();
            CancelKeymapReview();
            if (DevicePage)
            {
                ClearDeviceReadings();
                _loadedDeviceCategory = null;
                _localGeneralStatus = "";
            }
        }
        _category = category;
        _themePage = page;
        _narrowNavOpen = false;
        _creator.SetCategoryPresentation(category == "theme" && page == ThemePage.Current, page == ThemePage.Palette);
        UpdatePageCommand();
        var item = HomeSettingsCatalog.Get(category);
        _expanded[HomeSettingsCatalog.GroupFor(item).Key] = true;
        _foldedSections.Remove(item.Parent);
        _foldedSections.Remove(item.Key);
        if (changed)
        {
            _assistantState?.Cancel();
            _assistantState?.Minimise();
            SetBrowseStatus(string.Empty);
        }
        PublishCategory();
        RefreshLocalGeneralBindings();
        MaybeScheduleLocalGeneralLoad();
        RefreshV10SandboxBindings();
        MaybeScheduleV10SandboxLoad();
        UpdateAdditionalOwners();
        RefreshInterfaceScale();
        if (changed && notify) CategoryChanged?.Invoke(this, EventArgs.Empty);
        if (!scroll) return;
        // Most destinations share one viewport. Keep its position during edits, but open a new page at its heading.
        if (changed && _bindings.Get("SettingsCatalogSelected") is true)
        {
            var catalog = this.GetVisualDescendants().OfType<CuiContainerControl>()
                .FirstOrDefault(control => control.Name == "home-settings-catalog-page");
            (catalog?.Child as ScrollViewer)?.ScrollToHome();
        }
        if (category != "theme") return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_active || !IsAlive || _category != category || _themePage != page || !this.IsAttachedToVisualTree()) return;
            var appearance = this.GetVisualDescendants().OfType<CuiContainerControl>()
                .SingleOrDefault(control => control.Name == "home-appearance-settings");
            if (appearance is null) return;
            var anchor = _query.Length == 0 || page != ThemePage.Current ? null
                : Matches("Accent palette") || Matches("Override app accents") ? "home-accent-settings"
                : Matches("Brightness") || Matches("Colour contrast") ? "home-display-settings" : null;
            if (anchor is null)
                appearance.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToHome();
            else
                appearance.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == anchor)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void OnCategoryKeyDown(object? sender, KeyEventArgs args)
    {
        if (!_active || args.KeyModifiers != KeyModifiers.None) return;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var controls = DirectoryButtons();
        var visible = _categoryRows.Where(row => controls.ContainsKey(row.Key)).ToArray();
        var index = Array.FindIndex(visible, row => ReferenceEquals(controls[row.Key], focused));
        if (_query.Length > 0 && args.Key == Key.Escape && (focused == _search || index >= 0))
        {
            ClearSearch();
            args.Handled = true;
            return;
        }
        if (_narrowNavOpen && args.Key == Key.Escape &&
            (focused == _search || index >= 0 || focused is Button { Name: "home-settings-narrow-close" }))
        {
            CloseNavigationDrawer();
            args.Handled = true;
            return;
        }
        if (focused == _search && args.Key is Key.Down or Key.Enter)
        {
            var results = visible.Where(row => row.Parent is not null).ToArray();
            var exact = results.Where(row => _query.Equals(row.Label, StringComparison.OrdinalIgnoreCase)).ToArray();
            var currentGroup = HomeSettingsCatalog.GroupFor(HomeSettingsCatalog.Get(_category)).Key;
            var terms = SearchTerms();
            var result = exact.FirstOrDefault(row => HomeSettingsCatalog.GroupFor(HomeSettingsCatalog.Get(row.Key)).Key == currentGroup)
                ?? exact.FirstOrDefault()
                ?? results.FirstOrDefault(row => IncludesTerms(SearchText(HomeSettingsCatalog.Get(row.Key)), terms))
                ?? results.FirstOrDefault(row => HomeSettingsCatalog.TryGet(row.Parent!, out _))
                ?? results.FirstOrDefault();
            if (result is null) return;
            args.Handled = true;
            FocusDirectoryItem(result.Key);
            if (args.Key == Key.Enter) controls[result.Key].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return;
        }
        if (index < 0) return;
        var current = visible[index];
        if ((current.Parent is null || current.Branch) &&
            (args.Key == Key.Left && current.Expanded || args.Key == Key.Right && !current.Expanded))
        {
            SetGroupExpanded(current.Key, args.Key == Key.Right);
            args.Handled = true;
            return;
        }
        var next = args.Key switch
        {
            Key.Up => visible[Math.Max(0, index - 1)],
            Key.Down => visible[Math.Min(visible.Length - 1, index + 1)],
            Key.Home => visible[0],
            Key.End => visible[^1],
            Key.Left => visible.FirstOrDefault(row => row.Key == current.Parent),
            Key.Right => visible.FirstOrDefault(row => row.Parent == current.Key),
            _ => FindTypeahead(visible, index, args.KeySymbol)
        };
        if (next is null) return;
        args.Handled = true;
        FocusDirectoryItem(next.Key);
    }

    private CategoryRow? FindTypeahead(CategoryRow[] visible, int index, string? symbol)
    {
        if (symbol is not { Length: 1 } || !char.IsLetterOrDigit(symbol[0])) return null;
        var now = Environment.TickCount64;
        _typeahead = now - _lastType <= 700 ? _typeahead + symbol : symbol;
        _lastType = now;
        var ordered = visible.Skip(index + 1).Concat(visible.Take(index + 1)).ToArray();
        var match = ordered.FirstOrDefault(row => row.Label.StartsWith(_typeahead, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match;
        _typeahead = symbol;
        return ordered.FirstOrDefault(row => row.Label.StartsWith(symbol, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsGroupExpanded(string group) =>
        _query.Length == 0 ? _expanded[group] : _searchExpanded.GetValueOrDefault(group, true);

    private void SetGroupExpanded(string group, bool expanded)
    {
        if (_query.Length != 0) _searchExpanded[group] = expanded;
        else if (_expanded.ContainsKey(group)) _expanded[group] = expanded;
        else if (expanded) _foldedSections.Remove(group);
        else _foldedSections.Add(group);
        PublishDirectory();
    }

    private void ResetExpansion()
    {
        _foldedSections.Clear();
        foreach (var group in HomeSettingsCatalog.Groups)
        {
            _expanded[group.Key] = group.InitiallyExpanded;
            foreach (var section in HomeSettingsCatalog.Children(group.Key)) _foldedSections.Add(section.Key);
        }
        _searchExpanded.Clear();
    }

    private async Task<bool> IsAdmittedAsync(CancellationToken token)
    {
        // Only the owning producer's explicit denial is a normal unavailable result. Real
        // source/caller cancellation and IO exceptions keep the SAME original failed task.
        Task actual;
        try { actual = _admit(token) ?? throw new InvalidOperationException("The original Home Settings admission returned no Task."); }
        catch (OperationCanceledException cause)
        {
            _admissionObservations.Add(new(null, cause, token));
            throw new AggregateException("The Home Settings authority callback faulted before returning its source.", cause);
        }
        try { await actual; return true; }
        catch (Exception cause)
        {
            // Capture the raw terminal payload once: Task.Exception need not return the same
            // wrapper on repeated reads. Only a sole actual owner refusal is a quiet denial.
            var terminal = actual.IsFaulted ? actual.Exception : null;
            var failures = terminal?.InnerExceptions;
            if (cause is HomeSettingsAuthorityRefusal && failures is { Count: 1 } &&
                failures[0] is HomeSettingsAuthorityRefusal) return false;
            // Await exposes only one cause. A refusal sharing its raw Task with an I/O or
            // cancellation failure must preserve the entire terminal payload.
            var observed = failures is { Count: > 1 } ? terminal! : cause;
            _admissionObservations.Add(new(actual, observed, token));
            if (actual.IsFaulted && (cause is OperationCanceledException || failures is { Count: > 1 }))
                throw new AggregateException("The original Home Settings authority source faulted.", failures!);
            throw;
        }
    }

    private async Task RefreshAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken caller)
    {
        var generation = ++_generation;
        original.BindPublicationGuard(() => _active && IsAlive && generation == _generation);
        caller.ThrowIfCancellationRequested();
        _busyCount++;
        try
        {
            RefreshBindings();

            if (!await original.AwaitAsync(IsAdmittedAsync(original.Token))) { Deny(original, false); return; }
            if (!original.IsAcceptedPublicationCurrent) return;
            // Borrow, do not repoint or dispose, the SAME live source/context used by Home chrome.
            await original.AwaitAsync(_source.RefreshAsync());
            if (!original.IsAcceptedPublicationCurrent) return;
            caller.ThrowIfCancellationRequested();
            if (!await original.AwaitAsync(IsAdmittedAsync(original.Token))) { Deny(original, false); return; }
            original.RunAcceptedPublicationCallback(() => { _unavailable = false; _status = _source.Diagnostic; });
        }
        catch
        {
            if (original.IsAcceptedPublicationCurrent) Deny(original, false);
            throw;
        }
        finally
        {
            _busyCount--;
            if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshBindings);
        }
    }

    private void Deny(DesktopOriginalWorkLifetime.Original original, bool saved)
    {
        if (!original.IsAcceptedPublicationCurrent) return;
        try
        {
            original.RunAcceptedPublicationCallback(() =>
            {
                _unavailable = true;
                _status = saved ? NativeHomeThemePreferences.SettingsWriteOutcome.SavedObservationDiagnostic
                    : "Appearance is unavailable. Reopen Home for the current profile.";
                RefreshBindings();
            });
        }
        catch (Exception cause) when (saved)
        {
            LastWrite?.RetainPostCommitFailure(null, cause);
            original.Retain(cause); // The confirmed save remains distinguishable from its broken observer.
        }
    }
    private void RefreshBindings()
    {
        UpdatePageCommand();
        Dispatcher.UIThread.VerifyAccess();
        if (_active && !_unavailable)
        {
            _applyingDisplayBindings = true;
            try { _source.ApplyEditorBindings(_bindings); }
            finally { _applyingDisplayBindings = false; }
        }
        else
        {
            _bindings.Set("HomeAppearanceScope", "Applies to this device profile.");
            _bindings.Set("HomeThemeChoices", Array.Empty<object>());
            _bindings.Set("HomeAppearanceChoices", Array.Empty<object>());
            HomeSettingsInputs.SetChoices(_bindings, "HomeModeChoices", []);
            _bindings.Set("HomeDisplayTarget", null);
            _bindings.Set("HomeAccessibilityChoices", Array.Empty<object>());
            _bindings.Set("HomeHighContrastTarget", null);
            _bindings.Set("HomeReduceMotionTarget", null);
            _bindings.Set("HomeInterfaceScaleChoices", Array.Empty<object>());
            _bindings.Set("HomeInterfaceScaleText", null);
            HomeSettingsInputs.SetChoices(_bindings, "HomeAccentModeChoices", []);
            _bindings.Set("HomeGlobalAccentChoices", Array.Empty<object>());
            _bindings.Set("HomeAccentPerApp", false);
            _bindings.Set("HomeAccentEditorTarget", null);
            _bindings.Set("HomeAccentResetTarget", null);
            _bindings.Set("HomeAccentCanReset", false);
        }
        var canRefresh = _active && IsAlive && !IsBusy && !_unavailable;
        var available = canRefresh && _source.CanEdit;
        _bindings.Set("HomeAppearanceAvailable", available);
        PublishShortcutEditor();
        RefreshFontSettings();
        _bindings.Set("HomeDisplayLevelsAvailable", available && _bindings.Get("HomeHighContrastActive") is not true);
        _bindings.Set("HomeAppearanceCanRefresh", canRefresh);
        // The original standalone fragment remains available to its own owner. The
        // hosted Settings route displays the lifecycle controls only on the device pages.
        _bindings.Set("HomeDulchePresent", false);
        PublishDulchePolicy();
        _bindings.Set("SettingsHasAppearanceStatus", !string.IsNullOrWhiteSpace(_status));
        if (_status is not null) _bindings.Set("HomeAppearanceStatus", _status);
        RefreshInterfaceScale();
        RefreshAccessibilitySwitches();
        RefreshSpacesStoreBindings();
#if !ANDROID
        PresentToolLibrary();
#endif
        _bindings.Set("SettingsNarrowLayout", _narrowLayout == true);
        SetDrawerVisible(_narrowLayout == true && _narrowNavOpen);
        PaintDirectory();
        RefreshLocalGeneralBindings();
        MaybeScheduleLocalGeneralLoad();
        RefreshV10SandboxBindings();
        MaybeScheduleV10SandboxLoad();
        RefreshV10GuardianBindings();
        MaybeScheduleV10GuardianLoad();
        PublishChatMemory();
        RefreshV10CompactionBindings();
        MaybeScheduleV10CompactionLoad();
        RefreshV10ActiveWorkBindings();
        MaybeScheduleV10ActiveWorkLoad();
        RefreshV10ScheduledWorkBindings();
        MaybeScheduleV10ScheduledWorkLoad();
        RefreshV10AgentBindings();
        MaybeScheduleV10AgentLoad();
        _loader.RefreshBindings();
    }

    private void OnSourceChanged(object? sender, EventArgs args)
    {
        if (_work.IsRetiring) return;
        Task actual;
        try
        {
            actual = _work.RunAsync(async original =>
            {
                var dispatch = Dispatcher.UIThread.InvokeAsync<Task>(async () =>
                {
                    if (!_active || IsBusy || _unavailable) return;
                    var generation = _generation;
                    original.BindPublicationGuard(() => _active && IsAlive && generation == _generation);
                    if (!await original.AwaitAsync(IsAdmittedAsync(original.Token))) { Deny(original, false); return; }
                    if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshBindings);
                }).GetTask();
                var callback = await original.AwaitAsync(dispatch).ConfigureAwait(false);
                await original.AwaitAsync(callback).ConfigureAwait(false);
            });
        }
        catch (ObjectDisposedException) when (_work.IsRetiring) { return; }
        ObserveNotification(actual);
    }
    private static async void ObserveNotification(Task actual)
    {
        try { await actual; }
        catch (Exception cause) { System.Diagnostics.Trace.TraceError("Retained Home Settings operation failed: {0}", cause); }
    }
    internal Task<bool> TryPrepareToCloseAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess(); _work.DemandExternalClose(); token.ThrowIfCancellationRequested();
        if (_preparation is not null && !_preparation.IsCompletedSuccessfully) return _preparation;
        return _preparation = _work.RunAsync(_ => Task.FromResult(!ReviewSidebarBeforeLeaving(null)));
    }
    internal Task CloseAndDrainAsync() => _work.CloseAndDrainAsync();
    private async Task StopAsync()
    {
        Dispatcher.UIThread.VerifyAccess(); _active = false; ++_generation;
        ResetBrowserReview();
        if (DebugPreferences is { } diagnostics) diagnostics.Committed -= OnDebugChange;
        if (BlitzPreferencesStore is { } blitz) blitz.Committed -= OnBlitzChange;
        EndLayoutDrag();
        DeactivateAdditionalOwners();
        RetireInterfaceScale();
        _drawerMotion.Dispose();
        _directoryMotion.Dispose();
        RetireLiveDisplay();
        RetireAccessibilitySwitches();
        _source.Changed -= OnSourceChanged;
        _bindings.PropertyChanged -= OnCreatorOpenChanged;
        if (_pageCommands is { } slot)
        {
            _creator.DraftChanged -= OnDraftChanged;
            slot.HostChanged -= OnCommandHostChanged;
            slot.Update(null, false);
        }
        // Seal page admission first. Let admitted CUI actions acknowledge their same global
        // writes before disposing this loader's caller token. The shared source remains live.
        var failures = new List<Exception>();
        async Task Join(Task actual)
        {
            try { await actual; }
            catch (Exception cause)
            {
                foreach (var error in actual.Exception?.InnerExceptions ?? new[] { cause }.AsEnumerable())
                    if (!failures.Any(known => ReferenceEquals(known, error))) failures.Add(error);
            }
        }
        // A failed action is still a terminal acknowledgement. Join it, retain its causes,
        // then join the loader's actual disposal/late-dispatch receipts as the production host does.
        await Join(CloseSettingsAssistantAsync());
        await Join(_creator.CloseAndDrainAsync());
        await Join(_accentEditor.CloseAndDrainAsync());
        await Join(_loader.WhenActionsIdleAsync());
        if (_connectionsEditor is { } connections)
        {
            connections.BusyChanged -= OnConnectionEditorBusyChanged;
            await Join(connections.CloseAndDrainAsync());
        }
        try { _external?.Dispose(); }
        catch (Exception cause) { failures.Add(cause); }
        if (_connectionsEditor != null) _connectionsHost.RemoveChild(_connectionsEditor);
        ForgetSession();
        _cloud.Dispose();
        if (_external != null) _externalHost.RemoveChild(_external);
        var disposed = false;
        try { _loader.Dispose(); disposed = true; } catch (Exception cause) { failures.Add(cause); }
        await Join(_loader.WhenActionsIdleAsync());
        _stopped = disposed;
        if (failures.Count != 0) throw new AggregateException("Original Home Settings actions or loader disposal failed.", failures);
    }
    private Task CleanupAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_stopped) throw new InvalidOperationException("The original Settings actions must settle before detachment.");
        NavigateHomeAsync = null;
        NavigateContentAsync = null;
        ContentAvailable = null;
        NativeAppAvailable = null;
        OpenOwnerAsync = null;
        OpenPermissionReviewAsync = null;
        Content = null; return Task.CompletedTask;
    }
}
