using System.ComponentModel;
using System.Threading;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;
#if !ANDROID
using Haven.Desktop.Views.Pages.Assistants;
#endif
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Home;

namespace Haven.Desktop.Views.Pages.Spaces;

/// <summary>
/// Reusable native CUI content page for Spaces Home. It borrows the canonical
/// <see cref="SpaceRegistry"/> and hosts the authored <c>SpacesHome.cui</c> surface through
/// <see cref="SpacesHomeController"/> and <see cref="SpacesHomeCuiBindings"/>.
///
/// The page is a content surface, not a window or full shell. Root owns tab/routing lifetime.
/// Navigation actions are admitted under the page's original-work lifetime. When Root supplies a
/// queue callback, the page hands it the immutable Spaces action plus the combined settlement of
/// the originating page original and the actual CUI loader pipeline; Root owns downstream
/// navigation independently. Without the callback, the supplied host is invoked directly.
/// </summary>
public sealed partial class SpacesHomePage : UserControl, IActivatablePage,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext,
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard,
    INotifyPropertyChanged, IDisposable, IAsyncDisposable
{
    // Team chat's current collaboration surface is admitted only for the canonical Chat Space.
    // Do not reuse the broader organisation-destination predicate: that admits custom Spaces.
    internal static bool SupportsTeamChatDestination(Guid spaceId) => spaceId == SpaceRegistry.ChatSpaceId;

    internal static bool SupportsOrganisationDestinations(Guid spaceId) => spaceId != Guid.Empty &&
        spaceId != SpaceRegistry.TasksSpaceId && spaceId != SpaceRegistry.StudySpaceId &&
        spaceId != SpaceRegistry.TranslateSpaceId && spaceId != SpaceRegistry.AgentSpaceId;

    private readonly SpaceRegistry _registry;
    private readonly SpacesHomeController _controller;
    private Guid? _settingsAfterOpen;
    private readonly SpacesHomeCuiBindings _bindings;
    private readonly ICuiSceneReadiness _readiness;
    private readonly CuiThemePreferenceContext? _interfaceTheme;
    private readonly SpacesSelectorPreferences? _selectorPreferences;
    private readonly CuiSceneHost _host;
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly object _gate = new();
    [ThreadStatic] private static List<SpacesHomePage>? _sourceCallbacks;
    private bool _active;
    private long _generation;
    private HomeBindingRefresh? _bindingRefreshOwner;
    private sealed class HomeBindingRefresh(long generation)
    {
        internal readonly long Generation = generation;
        internal bool Pending = true;
    }
    private long _sidebarItemsReadSequence;
    private Task? _hostClose;
    private Task<CuiSceneAvailability>? _exactOriginalShow;
    private int _editorOperationCount;
    // The authored `space-app-content` region inside the Spaces rail layout. Root owns whatever
    // workspace is mounted here; this page only hosts the control and reports its presence.
    private ContentControl? _spaceWorkspace;
    // The contextual sidebar's recent conversations for the selected Space. The owning surface
    // supplies them from the real conversation store; this page caches the latest projection.
    private readonly Func<Guid, CancellationToken, Task<IReadOnlyList<SpacesHomeConversationRow>>>? _conversationsProvider;
    // The selected Space's custom sidebar elements come from the extensions actually attached to it,
    // which only the owning native surface can read.
    private readonly Func<SpacesHomeSelection, CancellationToken, Task<IReadOnlyList<SpacesHomeSidebarRow>>>? _sidebarItemsProvider;
    private IReadOnlyList<SpacesHomeSidebarRow> _sidebarItems = [];
    private readonly Func<string, object?, CancellationToken, Task?, Task>? _workspaceCommandHost;
    private IReadOnlyList<SpacesHomeConversationRow> _conversations = [];
    private readonly Func<Guid, string, CancellationToken, Task<IReadOnlyList<SpacesHomeConversationRow>>>? _conversationSearchProvider;
    private Guid? _conversationScopeId;
    private string _conversationQuery = string.Empty;
    private string _appliedConversationQuery = string.Empty;
    private bool _conversationQueryPending;
    private string _conversationHistoryNotice = string.Empty;
    private string _conversationHistoryEmpty = "No chats yet";
    private long _conversationQueryRevision;
    private long _conversationReadSequence;
    private readonly Dictionary<Guid, ConversationOpenIntent> _conversationOpenIntents = [];
    private readonly Func<IReadOnlyList<SpacesHomeConversationRow>, Action<bool>, CancellationToken, Task>? _publishConversationRows;

    /// <summary>Opaque issued history target. Equality of IDs or copied row values is not issuance.</summary>
    public sealed class ConversationOpenIntent
    {
        internal ConversationOpenIntent(SpacesHomePage owner, SpacesHomeSelection selection,
            SpacesHomeConversationRow row, long generation, long queryRevision, long sequence)
        { Owner = owner; Selection = selection; Row = row; Generation = generation; QueryRevision = queryRevision; Sequence = sequence; }
        internal SpacesHomePage Owner { get; }
        internal SpacesHomeSelection Selection { get; }
        internal SpacesHomeConversationRow Row { get; }
        internal long Generation { get; }
        internal long QueryRevision { get; }
        internal long Sequence { get; }
        public Guid ConversationId => Row.Id;
        public Guid SpaceId => Selection.Id;
    }

    /// <summary>Issued presentation target, never a conversation or store authority.</summary>
    public sealed record ConversationSearchIntent(Guid SpaceId, string Query, long Revision);

    public SpacesHomePage(
        SpaceRegistry registry,
        ISpacesActionHost navigationHost,
        ICuiSceneReadiness readiness,
        ISpacesExtensionEditorHost? extensionEditorHost = null,
        Func<string, CancellationToken, Task<string>>? pickFileAsync = null,
        Func<SpacesAction, Task, bool>? queueNavigation = null,
        Func<Guid, CancellationToken, Task<IReadOnlyList<SpacesHomeConversationRow>>>? conversationsProvider = null,
        Func<string, object?, CancellationToken, Task?, Task>? workspaceCommandHost = null,
        Func<SpacesHomeSelection, CancellationToken, Task<IReadOnlyList<SpacesHomeSidebarRow>>>? sidebarItemsProvider = null,
        Func<Guid, string, CancellationToken, Task<IReadOnlyList<SpacesHomeConversationRow>>>? conversationSearchProvider = null,
        Func<IReadOnlyList<SpacesHomeConversationRow>, Action<bool>, CancellationToken, Task>? publishConversationRows = null,
        CuiThemePreferenceContext? interfaceTheme = null,
        SpacesSelectorPreferences? selectorPreferences = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        if (navigationHost is null) throw new ArgumentNullException(nameof(navigationHost));
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _interfaceTheme = interfaceTheme;
        _selectorPreferences = selectorPreferences;
        _conversationsProvider = conversationsProvider;
        _conversationSearchProvider = conversationSearchProvider;
        _publishConversationRows = publishConversationRows;
        _sidebarItemsProvider = sidebarItemsProvider;
        _workspaceCommandHost = workspaceCommandHost;

        Document = SpacesHomeCuiDocument.Load();
        // The desktop host registers its own control registry so the authored Spaces rail resolves
        // its filled, rounded packaged-SVG icon family ahead of the shared canonical catalog. The
        // Spaces project never references Haven.Desktop; this registration stays in this adapter.
        var controlRegistry = new CuiControlRegistry();
        SpacesRailPackagedIcons.Register(controlRegistry);
        // The authored workspace region is a stable host-owned mount, so a re-published scene
        // keeps the same control and the mounted workspace is never silently rebuilt empty.
        // A fresh publication builds a new tree, so the previous parent must release the mount
        // first; Avalonia controls admit only one parent.
        controlRegistry.BindAuthoredControl("space-app-content", _ =>
        {
            if (_spaceWorkspace is { } existing) DetachFromParent(existing);
            return _spaceWorkspace ??= new ContentControl();
        });
        _host = new CuiSceneHost(controlRegistry);
        _work = new(StopOriginalPresentationAsync, DetachOriginalPresentationAsync);
        _sidebarMotion = new(this, _interfaceTheme, RepaintSidebar);

        var queuedNavigationHost = new QueuedSpacesActionHost(this, navigationHost, _work, queueNavigation);
        _controller = new SpacesHomeController(
            registry,
            queuedNavigationHost,
            extensionEditorHost,
            WrapPicker(pickFileAsync));
        _bindings = new SpacesHomeCuiBindings(
            () => _controller.State,
            DispatchAsync,
            (expected, actual) => ReferenceEquals(expected, actual));
        _controller.StateChanged += OnControllerStateChanged;
        _bindings.PropertyChanged += OnBindingsPropertyChanged;

        AutomationProperties.SetAutomationId(this, "SpacesHomePage");
        AutomationProperties.SetName(this, "Spaces Home");
        Content = _host;
        if (_selectorPreferences != null) _selectorPreferences.Changed += OnSavedSelectorChanged;
    }

    private void OnSavedSelectorChanged(SpacesSelectorPreferences owner)
    {
        if (_selectorPreferences?.IsSameProfile(owner) != true) return;
        Dispatcher.UIThread.Post(() =>
        {
            lock (_gate)
            {
                if (!_active || _work.IsRetiring || _homeCloseLease != null) return;
                var generation = _generation;
                _ = RunHomeOriginal(async original =>
                {
                    original.BindPublicationGuard(() => IsCurrent(generation));
                    using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
                    await original.AwaitAsync(LoadSelectorPreferenceAsync(original.Token)).ConfigureAwait(false);
                });
            }
        });
    }

    public CuiDocument Document { get; }
    public SpacesHomeController Controller => _controller;
    internal CuiSceneHost OriginalHost => _host;
    public Task? OriginalClose => _work.OriginalClose;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        long generation;
        lock (_gate)
        {
            _work.DemandAdmission();
            if (_homeCloseLease is not null) throw new InvalidOperationException("Abort the Home preparation before activation.");
            _active = true; generation = ++_generation;
            SubscribeTaskSidebar();
            return RunHomeOriginal(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
                using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
                original.DemandPublication();
                await RefreshOriginalAsync(original, generation, scope.Token).ConfigureAwait(false);

                Task? showJoin = null;
                var dispatcher = Dispatcher.UIThread.InvokeAsync(() =>
                {
                    original.DemandPublication();
                    ApplyResponsiveSidebarWidth(Bounds.Width);
                    _sidebarMotion.Set(!_controller.State.IsManaging && !WorkspaceOwnsContextualNavigation &&
                        !_controller.State.SidebarCollapsed, animate: false);
                    var show = InvokeOriginalSource(() => _host.ShowAsync(new("spaces.home", "Spaces", "Spaces",
                        Document, this, this, _readiness) { ThemePreference = _interfaceTheme, IsPublicationCurrent = () => IsCurrent(generation) }, scope.Token));
                    _exactOriginalShow = show;
                    showJoin = original.AwaitAsync(show);
                }).GetTask();
                try { await original.AwaitAsync(dispatcher).ConfigureAwait(false); }
                catch (Exception error) { original.Capture(dispatcher, error); }
                if (showJoin is not null)
                    try { await original.AwaitAsync(showJoin).ConfigureAwait(false); }
                    catch (Exception error) { original.Capture(showJoin, error); }
                else original.Retain(new InvalidOperationException("No Spaces Home Show was acquired."));
                original.ThrowRetained();
            });
        }
    }

    public void Deactivate()
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (_active && _exactOriginalShow is { } shown)
                _homeLastPipeline = _host.CaptureOriginalActionSettlement(shown);
            _active = false; _generation++;
        }
    }

    private async Task RefreshOriginalAsync(DesktopOriginalWorkLifetime.Original original, long generation, CancellationToken token)
    {
        original.DemandPublication();
        var init = InvokeOriginalSource(() => _controller.LoadAsync(token));
        await original.AwaitAsync(init).ConfigureAwait(false);
        await original.AwaitAsync(LoadSelectorPreferenceAsync(token)).ConfigureAwait(false);
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
        {
            original.DemandPublication();
            _bindings.Refresh();
        }).GetTask()).ConfigureAwait(false);
    }

    /// <summary>Applies the saved V7 exclusive selector presentation. A missing store defaults to the
    /// Sidebar presentation; a read failure is reported in the status line and never invent a saved
    /// choice.</summary>
    private async Task LoadSelectorPreferenceAsync(CancellationToken token)
    {
        if (_selectorPreferences is null) return;
        try
        {
            var snapshot = await _selectorPreferences.ReadAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            _controller.SetSelectorPresentation(snapshot.Preference.Presentation);
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            _controller.SetSelectorPresentation(SpacesSelectorPresentation.Sidebar,
                "The saved Space selector preference could not be read; the rail is shown.");
        }
        catch (UnauthorizedAccessException)
        {
            _controller.SetSelectorPresentation(SpacesSelectorPresentation.Sidebar,
                "The Space selector preference is unavailable for this profile; the rail is shown.");
        }
        catch (InvalidOperationException)
        {
            _controller.SetSelectorPresentation(SpacesSelectorPresentation.Sidebar,
                "The Space selector preference could not be loaded; the rail is shown.");
        }
    }

    /// <summary>Toggles the exclusive Space selector presentation and persists it through the
    /// profile-scoped settings owner. A refused save keeps the saved presentation and reports why, so
    /// the rendered selector never silently disagrees with the retained choice.</summary>
    private async Task ToggleSelectorPresentationAsync(CancellationToken token)
    {
        var next = _controller.State.SelectorPresentation == SpacesSelectorPresentation.Sidebar
            ? SpacesSelectorPresentation.Dropdown
            : SpacesSelectorPresentation.Sidebar;
        if (_selectorPreferences is null || !_selectorPreferences.CanEdit)
        {
            _controller.SetSelectorPresentation(next,
                "The Space selector changed for this session; this host cannot save the preference.");
            return;
        }
        try
        {
            var snapshot = await _selectorPreferences.ReadAsync(token).ConfigureAwait(false);
            var saved = await _selectorPreferences.SaveAsync(snapshot,
                snapshot.Preference with { Presentation = next }, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            _controller.SetSelectorPresentation(saved.Saved
                ? next
                : saved.Current.Preference.Presentation,
                saved.Saved
                    ? next == SpacesSelectorPresentation.Sidebar ? "Space rail shown." : "Space selector shown."
                    : "The saved Space selector changed on another device; its saved presentation is shown.");
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            _controller.SetSelectorPresentation(_controller.State.SelectorPresentation,
                "The saved Space selector preference is invalid; the current presentation is retained.");
        }
        catch (UnauthorizedAccessException)
        {
            _controller.SetSelectorPresentation(_controller.State.SelectorPresentation,
                "The authenticated profile changed; the current Space selector presentation is retained.");
        }
        catch (InvalidOperationException)
        {
            _controller.SetSelectorPresentation(_controller.State.SelectorPresentation,
                "The Space selector preference could not be saved; the current presentation is retained.");
        }
        catch (NotSupportedException)
        {
            _controller.SetSelectorPresentation(_controller.State.SelectorPresentation,
                "This host cannot persist the Space selector preference; the current presentation is retained.");
        }
    }

    private void OnControllerStateChanged(SpacesHomeViewState state)
    {
        lock (_gate)
        {
            if (!_active || _work.IsRetiring) return;
            // These are per-event state transitions, not redundant presentation.
            if (!state.SidebarCollapsed) _sidebarAutoCollapsed = false;
            SynchronizeConversationScope();
            if (_bindingRefreshOwner is { } retained && retained.Generation == _generation)
            { retained.Pending = true; return; }
            // A slow UI dispatcher must not turn each controller notification
            // into another retained original and exhaust the page's capacity.
            var owner = _bindingRefreshOwner = new HomeBindingRefresh(_generation);
            try
            {
                _ = RunHomeOriginal(original => DrainBindingRefreshesAsync(original, owner));
            }
            catch
            {
                if (ReferenceEquals(_bindingRefreshOwner, owner)) _bindingRefreshOwner = null;
                throw;
            }
        }
    }

    private async Task DrainBindingRefreshesAsync(DesktopOriginalWorkLifetime.Original original, HomeBindingRefresh owner)
    {
        try
        {
            original.BindPublicationGuard(() => IsCurrent(owner.Generation));
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            while (true)
            {
                lock (_gate)
                {
                    if (!ReferenceEquals(_bindingRefreshOwner, owner)) break;
                    if (!owner.Pending || !IsCurrent(owner.Generation))
                    {
                        _bindingRefreshOwner = null;
                        break;
                    }
                    // Reserve this publication even if dispatcher admission fails;
                    // an ordinary failure must not create an unbounded retry loop.
                    owner.Pending = false;
                }
                Task? publication = null;
                try
                {
                    publication = Dispatcher.UIThread.InvokeAsync(() =>
                        original.RunAcceptedPublicationCallback(() =>
                        {
                            lock (_gate)
                            {
                                if (!ReferenceEquals(_bindingRefreshOwner, owner) || !IsCurrent(owner.Generation)) return;
                                // This callback reads the latest controller state,
                                // so it also covers every hint received while queued.
                                // A hint raised by Refresh itself schedules one follow-up.
                                owner.Pending = false;
                                _bindings.Refresh();
                            }
                        })).GetTask();
                    await original.AwaitAsync(publication).ConfigureAwait(false);
                }
                catch (Exception error) { original.Capture(publication, error); }
            }
            original.ThrowRetained();
        }
        finally
        {
            lock (_gate)
                if (ReferenceEquals(_bindingRefreshOwner, owner)) _bindingRefreshOwner = null;
        }
    }

    private void OnBindingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        ReconcilePendingSidebarResize();
        if (Dispatcher.UIThread.CheckAccess())
        {
            var showSidebar = !_controller.State.IsManaging && !WorkspaceOwnsContextualNavigation;
            _sidebarMotion.Set(showSidebar && !_controller.State.SidebarCollapsed,
                animate: showSidebar && _active && !_work.IsRetiring && _exactOriginalShow?.IsCompletedSuccessfully == true);
        }
        PropertyChanged?.Invoke(this, args);
    }

    private bool IsCurrent(long generation)
    { lock (_gate) return !_work.IsRetiring && _active && _generation == generation; }

    public bool TryGetValue(string path, out object? value)
    {
        if (path.StartsWith("story.", StringComparison.Ordinal))
        { lock (_gate) return StoryValue(path, out value); }
        if (path is "spaces.sidebarExpanded" or "spaces.sidebarCollapsed")
        {
            lock (_gate)
            {
                if (_controller.State.IsManaging || WorkspaceOwnsContextualNavigation) { value = false; return true; }
                if (path == "spaces.sidebarExpanded" && _sidebarMotion.IsMoving)
                { value = _sidebarMotion.IsShowing; return true; }
            }
        }
        if (path == "spaces.sidebarOpacity")
        {
            value = _sidebarMotion.IsMoving ? _sidebarMotion.Fraction : 1d;
            return true;
        }
        if (path == "spaces.sidebarInteractive")
        {
            value = !_controller.State.SidebarCollapsed && !WorkspaceOwnsContextualNavigation && !_controller.State.IsManaging;
            return true;
        }
        if (path == "spaces.layoutColumns")
        { lock (_gate) value = ResponsiveSidebarColumns; return true; }
        if (path == "spaces.sidebarInnerColumns")
        { lock (_gate) value = ResponsiveSidebarInnerColumns; return true; }
        if (path == "spaces.sidebarPanelVisible")
        { lock (_gate) value = ResponsiveSidebarPanelVisible; return true; }
        if (path is "spaces.railPadding" or "spaces.railGap" or "spaces.railButtonSize"
            or "spaces.railCornerRadius" or "spaces.navRowHeight" or "spaces.catalogueCardWidth")
        {
            lock (_gate)
            {
                var compact = _sidebarViewportWidth < 760;
                var catalogueWidth = WorkspaceOwnsContextualNavigation || _controller.State.SidebarCollapsed
                    ? (compact ? 220 : 300)
                    : (compact ? 120 : _sidebarViewportWidth < 1000 ? 220 : 300);
                value = path switch
                {
                    // The 60 DIP rail keeps a 44 DIP touch target inside its scroll viewport;
                    // only vertical padding remains so the rail itself is not clipped.
                    "spaces.railPadding" => compact ? "0 12" : "0 15",
                    "spaces.railGap" => compact ? 10 : 13,
                    "spaces.railButtonSize" => 44,
                    "spaces.railCornerRadius" => compact ? 11 : 14,
                    "spaces.navRowHeight" => compact ? 44 : 40,
                    _ => catalogueWidth
                };
                return true;
            }
        }
        if (TryGetTaskSidebarValue(path, out value)) return true;
        if (path == "spaces.hasOrganisationDestinations")
        { value = _workspaceCommandHost is not null && _controller.State.Selection is { } selection && SupportsOrganisationDestinations(selection.Id); return true; }
        // Team and Swarm are entered directly from New chat / the top-middle mode switcher;
        // keep the compatibility route parser, action command, and deep link handler intact.
        if (path == "spaces.hasTeamChatDestination")
        { value = false; return true; }
        if (path == "spaces.teamChatSelected")
        { value = _spaceWorkspace?.Content is Haven.Desktop.Views.Pages.Chat.ChatSpacePage; return true; }
        if (path is "spaces.groupsSelected" or "spaces.specialistsSelected")
        { value = _spaceWorkspace?.Content is SpacesOrganisationPage organisation && organisation.Kind ==
            (path == "spaces.groupsSelected" ? SpacesOrganisationKind.Groups : SpacesOrganisationKind.Specialists); return true; }
        if (path == "spaces.canMutate") { lock (_gate) value = CanAdmitHomeMutation(); return true; }
        if (path == "spaces.hasAppContent") { lock (_gate) value = _spaceWorkspace?.Content is not null; return true; }
        if (path == "spaces.hasSpaceSummary") { lock (_gate) value = _spaceWorkspace?.Content is null; return true; }
        // The authored manager surface shows over a mounted Space workspace without detaching it:
        // showSummary is true when there is no mounted content (normal view) OR the manager is open;
        // showWorkspace is true only when a workspace is mounted AND the manager is closed. This is
        // pure CUI presentation; the mounted chat/draft/selection/queue are never touched.
        if (path == "spaces.showWorkspace")
        { lock (_gate) value = _spaceWorkspace?.Content is not null && !_controller.State.IsManaging && !StoryVisible; return true; }
        if (path == "spaces.showSummary")
        { lock (_gate) value = !StoryVisible && (_spaceWorkspace?.Content is null || _controller.State.IsManaging); return true; }
        if (path.StartsWith("spaces.conversation", StringComparison.Ordinal) || path is "spaces.hasConversations" or "spaces.canSearchConversations")
        {
            lock (_gate)
            {
                SynchronizeConversationScope();
                value = path switch
                {
                    "spaces.conversations" => _conversations,
                    "spaces.hasConversations" => _conversations.Count > 0,
                    "spaces.canSearchConversations" => _conversationSearchProvider is not null && _conversationScopeId.HasValue,
                    "spaces.conversationQuery" => _conversationQuery,
                    "spaces.conversationSearchIntent" => _conversationScopeId is { } selected
                        ? new ConversationSearchIntent(selected, _conversationQuery, _conversationQueryRevision) : null,
                    "spaces.conversationHistoryHeading" => _appliedConversationQuery.Length == 0 ? "Recent chats" : "Title matches",
                    "spaces.conversationHistoryNotice" => _conversationSearchProvider is null
                        ? "Chat title search is unavailable in this host." : _conversationHistoryNotice,
                    "spaces.conversationHistoryEmpty" => _conversationHistoryEmpty,
                    // UI-04 compact recent-chat navigation: the search row and its status text
                    // only claim space when they carry an actual state.
                    "spaces.conversationQueryActive" => _conversationQuery.Length > 0 || _appliedConversationQuery.Length > 0,
                    "spaces.conversationNoticeVisible" => !string.IsNullOrWhiteSpace(
                        _conversationSearchProvider is null ? "Chat title search is unavailable in this host." : _conversationHistoryNotice),
                    _ => null
                };
                if (value is not null || path == "spaces.conversationSearchIntent") return true;
            }
        }
        if (path == "spaces.sidebarItems") { lock (_gate) value = _sidebarItems; return true; }
        if (path == "spaces.hasSidebarItems") { lock (_gate) value = _sidebarItems.Count > 0; return true; }
        return _bindings.TryGetValue(path, out value);
    }
    public bool TrySetValue(string path, object? value)
    { lock (_gate) return CanAdmitHomeMutation() && (path.StartsWith("story.", StringComparison.Ordinal)
        ? SetStoryValue(path, value) : _bindings.TrySetValue(path, value)); }
    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is StoryRow entry)
        {
            value = path switch { "key" => entry.Key, "label" => entry.Label, "selected" => entry.Selected,
                "intent" => entry, _ => null };
            return value != null;
        }
        if (TryGetTaskSidebarItem(item, path, out value)) return true;
        if (item is SpacesHomeConversationRow row)
        {
            lock (_gate)
            {
                SynchronizeConversationScope();
                if (_controller.State.Selection is not { } selection || !_active || _work.IsRetiring ||
                    !_conversations.Any(current => ReferenceEquals(current, row)))
                { value = null; return false; }
                if (path.Equals("openIntent", StringComparison.OrdinalIgnoreCase))
                {
                    if (!_conversationOpenIntents.TryGetValue(row.Id, out var issued) || !ReferenceEquals(issued.Row, row) ||
                        !ReferenceEquals(issued.Selection, selection) || issued.Generation != _generation ||
                        issued.QueryRevision != _conversationQueryRevision || issued.Sequence != _conversationReadSequence)
                        _conversationOpenIntents[row.Id] = issued = new(this, selection, row, _generation,
                            _conversationQueryRevision, _conversationReadSequence);
                    value = issued; return true;
                }
            }
        }
        return _bindings.TryGetItemValue(item, path, out value);
    }

    internal bool IsCurrentConversationOpenIntent(ConversationOpenIntent intent)
    {
        lock (_gate)
            return CanAdmitHomeMutation() && ReferenceEquals(intent.Owner, this) &&
                ReferenceEquals(_controller.State.Selection, intent.Selection) && intent.SpaceId == _conversationScopeId &&
                intent.Generation == _generation && intent.QueryRevision == _conversationQueryRevision &&
                intent.Sequence == _conversationReadSequence &&
                _conversationOpenIntents.TryGetValue(intent.ConversationId, out var issued) && ReferenceEquals(issued, intent) &&
                _conversations.Any(row => ReferenceEquals(row, intent.Row));
    }

    internal void RefuseConversationHistoryAccess()
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            _conversationReadSequence++;
            ClearConversationProjection();
            _conversationHistoryNotice = "History access or context changed. Reload this Spaces tab.";
            _conversationHistoryEmpty = "History access is unavailable.";
            _bindings.Refresh();
        }
    }
    public bool TrySetItemValue(object item, string path, object? value)
    { lock (_gate) return CanAdmitHomeMutation() && _bindings.TrySetItemValue(item, path, value); }

    public bool? IsActionAvailable(string command)
    {
        lock (_gate)
            return command.StartsWith("story.", StringComparison.Ordinal) ? CanAdmitHomeMutation() && StorySelected &&
                    !_storyBusy && (command == "story.show" || StoryVisible) :
                command.StartsWith("spaces.tasks.", StringComparison.Ordinal) ? IsTaskSidebarActionAvailable(command) :
                CanAdmitHomeMutation() && _bindings.IsActionAvailable(command) == true &&
                (command != "spaces.open-team-chat" ||
                 _workspaceCommandHost is not null && _controller.State.Selection is { } teamSpace && SupportsTeamChatDestination(teamSpace.Id)) &&
                (command is not ("spaces.open-groups" or "spaces.open-specialists") ||
                 _workspaceCommandHost is not null && _controller.State.Selection is { } selected && SupportsOrganisationDestinations(selected.Id)) &&
                (command is not ("spaces.search-conversations" or "spaces.clear-conversation-search") ||
                 (_conversationSearchProvider is not null && _controller.State.Selection is not null));
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            // A loader action queued before the reversible boundary may arrive later.
            // It acquires no mutation original while paused, and does not poison that loader.
            if (_homeCloseLease is not null) return ValueTask.CompletedTask;
            if (IsActionAvailable(command) != true)
            {
                // A source button may have queued its real event just before the
                // saved-draft publication disabled it. This exact, known no-effect
                // refusal is already explained by the authored Context notice.
                // It admits no original and must not fault the loader's settlement.
                if (IsSavedDraftSourceRefusal(command, parameter)) return ValueTask.CompletedTask;
                if (command.StartsWith("story.", StringComparison.Ordinal) &&
                    (_storyBusy || !StorySelected || !StoryVisible)) return ValueTask.CompletedTask;
                throw new InvalidOperationException($"Spaces Home command '{command}' is unavailable.");
            }
            if (StoryVisible && (StoryDirty || _storyBusy) && command is ("spaces.open" or "spaces.select" or "spaces.new-chat" or
                "spaces.open-conversation" or "spaces.open-manager" or "spaces.manage" or "spaces.settings" or
                "spaces.open-sidebar-item" or "spaces.open-groups" or "spaces.open-specialists"))
            {
                StoryNotice(_storyBusy ? "Wait for this change to finish." :
                    _storyName.Length != 0 ? "Create the story or clear its title first." :
                    "Save or discard the current edits before leaving the story.");
                return ValueTask.CompletedTask;
            }
            if (command.StartsWith("story.", StringComparison.Ordinal))
                parameter = new StoryInvocation(_storyGeneration, _controller.State.Selection, parameter);
            var generation = _generation;
            var actual = RunHomeOriginal(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
                using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
                original.DemandPublication();
                await DispatchOriginalAsync(original, generation, command, parameter, scope.Token).ConfigureAwait(false);
            });
            _latestOriginalMutation = actual;
            return new(actual);
        }
    }

    private bool IsSavedDraftSourceRefusal(string command, object? parameter)
    {
        if (!CanAdmitHomeMutation() ||
            _controller.State.Selection is not { CanEdit: true, HasSavedDraft: true } selected)
            return false;

        // Only recognise the actual action and a target still identified by the
        // selected Space. Never turn other unavailable/malformed commands into success.
        return command switch
        {
            "spaces.add-context" => parameter is Guid id && id == selected.Id,
            "spaces.remove-file-source" => parameter is SpacesHomeFileSource source &&
                selected.FileSources.Any(item => string.Equals(item.Path, source.Path, StringComparison.Ordinal)),
            "spaces.remove-context-reference" => parameter is SpacesHomeContextReference reference &&
                selected.ContextReferences.Any(item => item.ContextId == reference.ContextId),
            _ => false
        };
    }

    private async Task DispatchOriginalAsync(DesktopOriginalWorkLifetime.Original original, long generation,
        string command, object? parameter, CancellationToken token)
    {
        original.DemandPublication();
        if (command.StartsWith("story.", StringComparison.Ordinal))
        {
            var dispatch = Dispatcher.UIThread.InvokeAsync<Task>(() => DispatchStoryAsync(original, command[6..], parameter, token));
            await original.AwaitAsync(dispatch.GetTask().Unwrap()).ConfigureAwait(false);
            return;
        }
        if (command is "spaces.new-chat" or "spaces.open-conversation")
        {
            lock (_gate)
            {
                if (_storyOpen) { _storyOpen = false; _storyGeneration++; }
            }
        }
        var id = parameter is Guid g ? g : _controller.State.Selection?.Id ?? Guid.Empty;
        if (command.StartsWith("spaces.tasks.", StringComparison.Ordinal))
        { await DispatchTaskSidebarAsync(original, generation, command, parameter, token).ConfigureAwait(false); return; }
        switch (command)
        {
            case "spaces.create":
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.CreateCustomSpaceAsync(token))).ConfigureAwait(false);
                break;
            case "spaces.open":
                if (_controller.State.Selection?.Id != id)
                {
                    // Explicit Open carries its own Space identity, just like the rail's Select.
                    // Validate before selecting: a missing/archived target must not fall back to
                    // another Space or disturb its mounted chat, draft or persisted selection.
                    var expectedState = _controller.State;
                    var target = await original.AwaitAsync(InvokeOriginalSource(() => _registry.ReadExistingAsync(id, token))).ConfigureAwait(false);
                    original.DemandPublication();
                    if (!ReferenceEquals(_controller.State, expectedState))
                        throw new InvalidOperationException("The Space selection changed before opening.");
                    if (target is null || target.IsArchived)
                    {
                        InvokeOriginalSource(() => _controller.ReportWorkspaceActionRefusal("The requested Space is unavailable."));
                        break;
                    }
                    if (!await original.AwaitAsync(InvokeOriginalSource(() => _controller.SelectSpaceAsync(id, token))).ConfigureAwait(false)) break;
                }
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.OpenSpaceAsync(id, token))).ConfigureAwait(false);
                break;
            case "spaces.edit-details":
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.EditDetailsAsync(id, token))).ConfigureAwait(false);
                break;
            case "spaces.rename":
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.StartRenameAsync(id, token))).ConfigureAwait(false);
                break;
            case "spaces.move":
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.MoveSpaceAsync(id, token))).ConfigureAwait(false);
                break;
            case "spaces.fork":
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.ForkSpaceAsync(id, token))).ConfigureAwait(false);
                break;
            case "spaces.archive":
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.ArchiveSpaceAsync(id, token))).ConfigureAwait(false);
                break;
            case "spaces.restore":
                if (parameter is not SpacesHomeItem archived)
                    throw new InvalidOperationException("Choose an archived Space to restore.");
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.RestoreSpaceAsync(archived, token))).ConfigureAwait(false);
                break;
            case "spaces.remove-context-reference":
                if (parameter is not SpacesHomeContextReference contextReference)
                    throw new InvalidOperationException("Choose a source to remove from this Space.");
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.RemoveContextReferenceAsync(contextReference, token))).ConfigureAwait(false);
                break;
            case "spaces.remove-file-source":
                if (parameter is not SpacesHomeFileSource fileSource)
                    throw new InvalidOperationException("Choose a source to remove from this Space.");
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.RemoveFileSourceAsync(fileSource, token))).ConfigureAwait(false);
                break;
            case "spaces.add-context":
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.AddContextAsync(id, null, token))).ConfigureAwait(false);
                break;
            case "spaces.clear-search":
                InvokeOriginalSource(() => _controller.SetQuery(string.Empty));
                break;
            case "spaces.settings" when parameter is Guid target && target == _controller.State.Selection?.Id:
                InvokeOriginalSource(() => _controller.OpenSpaceSettings(target));
                break;
            case "spaces.settings" when parameter is Guid:
            case "spaces.select":
                lock (_gate) _settingsAfterOpen = null;
                if (!await original.AwaitAsync(InvokeOriginalSource(() => _controller.SelectSpaceAsync(id, token))).ConfigureAwait(false)) break;
                original.DemandPublication();
                if (command == "spaces.settings") lock (_gate) _settingsAfterOpen = id;
                // The owner's Spaces entry journey is direct: selecting a Space in the icon-only
                // rail opens that Space's conversation in the same gesture. The Space summary is
                // a management view, never a mandatory interstitial in front of a chat.
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.OpenSpaceAsync(id, token))).ConfigureAwait(false);
                break;
            case "spaces.new-chat":
                if (_workspaceCommandHost is not { } newChatHost)
                    throw new InvalidOperationException("No Spaces workspace host is available to start a conversation.");
                await original.AwaitAsync(InvokeOriginalSource(() => newChatHost("spaces.new-chat", id, token, null))).ConfigureAwait(false);
                break;
            case "spaces.open-team-chat":
            case "spaces.open-groups":
            case "spaces.open-specialists":
                if (_workspaceCommandHost is not { } organisationHost)
                    throw new InvalidOperationException("The original Spaces organisation host is unavailable.");
                await original.AwaitAsync(InvokeOriginalSource(() => organisationHost(command, id, token, null))).ConfigureAwait(false);
                break;
            case "spaces.open-conversation":
                if (_workspaceCommandHost is not { } conversationHost)
                    throw new InvalidOperationException("No Spaces workspace host is available to open a conversation.");
                if (parameter is not ConversationOpenIntent issuedConversation || !IsCurrentConversationOpenIntent(issuedConversation))
                {
                    InvokeOriginalSource(() => _controller.ReportWorkspaceActionRefusal("The selected conversation is no longer available in this history view."));
                    break;
                }
                await original.AwaitAsync(InvokeOriginalSource(() => conversationHost("spaces.open-conversation", parameter, token, null))).ConfigureAwait(false);
                break;
            case "spaces.open-sidebar-item":
                if (_workspaceCommandHost is not { } sidebarHost)
                    throw new InvalidOperationException("No Spaces workspace host is available to open a sidebar item.");
                Task? sidebarSettlement = null;
                var sidebarExactShow = _exactOriginalShow;
                var sidebarOriginating = _work.Executing;
                if (sidebarExactShow is null || sidebarOriginating is null)
                    throw new InvalidOperationException("No genuine originating settlement is available for the Spaces sidebar item.");
                var sidebarPipeline = await Dispatcher.UIThread.InvokeAsync<Task>(
                    () => InvokeOriginalSource(() => _host.CaptureOriginalActionSettlement(sidebarExactShow))).GetTask();
                sidebarSettlement = Task.WhenAll(sidebarPipeline, sidebarOriginating.Task);
                await original.AwaitAsync(InvokeOriginalSource(() => sidebarHost("spaces.open-sidebar-item", parameter, token, sidebarSettlement))).ConfigureAwait(false);
                break;
            case "spaces.toggle-sidebar":
                lock (_gate) _sidebarAutoCollapsed = false;
                InvokeOriginalSource(_controller.ToggleSidebar);
                break;
            case "spaces.toggle-space-switcher":
                InvokeOriginalSource(_controller.ToggleSpaceSwitcher);
                break;
            case "spaces.toggle-selector-presentation":
                await original.AwaitAsync(InvokeOriginalSource(() => ToggleSelectorPresentationAsync(token))).ConfigureAwait(false);
                break;
            case "spaces.close-space-switcher":
                InvokeOriginalSource(_controller.CloseSpaceSwitcher);
                break;
            case "spaces.toggle-space-overflow":
            case "spaces.close-space-overflow":
            {
                var restore = false;
                lock (_gate)
                {
                    SynchronizeConversationScope();
                    if (_controller.State.SpaceOverflowOpen && _conversationQueryPending)
                    {
                        // Unsubmitted edits hid the previous rows. Re-read the
                        // applied query through the same authority checks. Never
                        // revive cached rows or issue the partially typed search.
                        _conversationQuery = _appliedConversationQuery;
                        _conversationQueryPending = false;
                        _conversationQueryRevision++;
                        _conversationReadSequence++;
                        restore = true;
                    }
                }
                if (command == "spaces.close-space-overflow") InvokeOriginalSource(_controller.CloseSpaceOverflow);
                else InvokeOriginalSource(_controller.ToggleSpaceOverflow);
                if (restore)
                    await original.AwaitAsync(InvokeOriginalSource(() => RefreshConversationsAsync(token))).ConfigureAwait(false);
                break;
            }
            case "spaces.open-manager":
                InvokeOriginalSource(_controller.OpenManage);
                break;
            case "spaces.manage":
                // Presentation-only manager open/return. It never mutates the registry, never
                // selects a Space and never detaches the mounted workspace/chat or its draft.
                InvokeOriginalSource(_controller.ToggleManage);
                break;
            case "spaces.set-rename-draft":
                InvokeOriginalSource(() => _controller.SetRenameDraft(parameter?.ToString()));
                break;
            case "spaces.set-query":
                InvokeOriginalSource(() => _controller.SetQuery(parameter?.ToString()));
                break;
            case "spaces.set-conversation-query":
                lock (_gate)
                {
                    SynchronizeConversationScope();
                    var nextQuery = parameter?.ToString() ?? string.Empty;
                    if (string.Equals(nextQuery, _conversationQuery, StringComparison.Ordinal)) break;
                    _conversationQuery = nextQuery;
                    _conversationQueryPending = true;
                    _conversationQueryRevision++;
                    _conversationReadSequence++; // A late read for earlier text cannot publish.
                    ClearConversationProjection();
                    // Typing alone never performs a history read.
                    _conversationHistoryNotice = string.Empty;
                    _conversationHistoryEmpty = "Press Enter or choose Search.";
                }
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                    original.RunAcceptedPublicationCallback(_bindings.Refresh)).GetTask()).ConfigureAwait(false);
                break;
            case "spaces.search-conversations":
            case "spaces.clear-conversation-search":
                bool submit;
                lock (_gate)
                {
                    SynchronizeConversationScope();
                    // UI-04: Enter in the compact search input dispatches the CUI submit event
                    // rather than a pre-built intent. The two-way text binding has already
                    // published the typed query, so fence against the live revision here.
                    if (parameter is CuiInputSubmitRequest && _conversationScopeId is { } submitScope)
                        parameter = new ConversationSearchIntent(submitScope, _conversationQuery, _conversationQueryRevision);
                    if (parameter is not ConversationSearchIntent intent || intent.SpaceId != _conversationScopeId ||
                        intent.Revision != _conversationQueryRevision ||
                        !string.Equals(intent.Query, _conversationQuery, StringComparison.Ordinal))
                        throw new InvalidOperationException("The Space or chat search text changed before this action was admitted.");
                    if (command == "spaces.clear-conversation-search")
                    {
                        _conversationQuery = string.Empty;
                        _conversationQueryRevision++;
                    }
                    var query = _conversationQuery.Trim();
                    _conversationReadSequence++;
                    submit = query.Length <= 256;
                    _conversationQueryPending = !submit;
                    if (submit) _appliedConversationQuery = query;
                    else
                    {
                        ClearConversationProjection();
                        _conversationHistoryNotice = "Use at most 256 characters to search chat titles.";
                        _conversationHistoryEmpty = "Shorten the search text and try again.";
                    }
                }
                if (submit)
                    await original.AwaitAsync(InvokeOriginalSource(() => RefreshConversationsAsync(token))).ConfigureAwait(false);
                else
                    await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                        original.RunAcceptedPublicationCallback(_bindings.Refresh)).GetTask()).ConfigureAwait(false);
                break;
            case "spaces.confirm-rename":
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.ConfirmRenameAsync(token))).ConfigureAwait(false);
                break;
            case "spaces.cancel-rename":
                InvokeOriginalSource(_controller.CancelRename);
                break;
            case "spaces.select-move-parent":
                InvokeOriginalSource(() => _controller.SelectMoveParentIndex((int)parameter!));
                break;
            case "spaces.edit-extensions":
                Interlocked.Increment(ref _editorOperationCount);
                try { await original.AwaitAsync(InvokeOriginalSource(() => _controller.EditExtensionsAsync(id, token))).ConfigureAwait(false); }
                finally { Interlocked.Decrement(ref _editorOperationCount); }
                break;
            case "spaces.edit-graph":
                Interlocked.Increment(ref _editorOperationCount);
                try { await original.AwaitAsync(InvokeOriginalSource(() => _controller.EditGraphAsync(id, token))).ConfigureAwait(false); }
                finally { Interlocked.Decrement(ref _editorOperationCount); }
                break;
            default:
                throw new InvalidOperationException($"Spaces Home command '{command}' is not owned by this host.");
        }
    }

    /// <summary>The authored <c>space-app-content</c> region inside the retained Spaces rail
    /// layout, or null before the scene has published it. Root owns whatever is mounted there.</summary>
    internal Control? SpaceWorkspaceMount
    {
        get { lock (_gate) return _spaceWorkspace; }
    }

    /// <summary>The workspace Root currently mounts in that region, or null. Reading this never
    /// transfers ownership of the mounted control.</summary>
    internal Control? SpaceWorkspaceContent
    {
        get { lock (_gate) return _spaceWorkspace?.Content as Control; }
    }

    // The actual Assistant workspace owns its own conversation navigation even when
    // opened from Chat/Tasks. Management temporarily reveals the unchanged Space preference.
    private bool WorkspaceOwnsContextualNavigation
    {
        get
        {
#if !ANDROID
            return !_controller.State.IsManaging && _spaceWorkspace?.Content is NativeAssistantsDesktopPage;
#else
            return false;
#endif
        }
    }

    /// <summary>
    /// Mounts Root's workspace (a Space chat, builder or details surface) into the authored
    /// workspace region so the icon-only Spaces rail and the workspace, including its own
    /// chat/history sidebar, stay visible together. This page never owns the mounted control:
    /// Root retains its lifetime, close preparation and actual retirement.
    /// </summary>
    internal bool TryMountSpaceWorkspace(Control workspace)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(workspace);
        ContentControl? mount;
        lock (_gate)
        {
            if (_work.IsRetiring || !_active) return false;
            mount = _spaceWorkspace;
        }
        if (mount is null) return false;
        return InvokeOriginalSource(() =>
        {
            mount.Content = workspace;
            // The Assistant owns a second rail and its own authored columns.
            _bindings.Refresh();
            return true;
        });
    }

    /// <summary>Called by the native Spaces owner right after a REAL chat/workspace publication has
    /// succeeded and become current (mounted into this region, set as root content, and projected).
    /// It dismisses the manager and transient navigation surfaces idempotently so the freshly published workspace is
    /// revealed instead of remaining behind the management surface. A refused, canceled or merely
    /// queue-admitted navigation never reaches this point, so the manager and the previous view stay
    /// intact. It never touches the mounted content, the draft, the selection or the registry.</summary>
    internal void NotifyNavigationPublished()
    {
        Guid? target;
        lock (_gate) { target = _settingsAfterOpen; _settingsAfterOpen = null; }
        _controller.CompleteNavigationPresentation();
        if (target is { } id && id == _controller.State.Selection?.Id)
            _controller.OpenSpaceSettings(id);
    }

    /// <summary>Detaches the workspace Root has retired from the authored region and restores the
    /// selected Space summary. A non-matching <paramref name="expected"/> leaves the live
    /// workspace untouched rather than clearing a newer navigation.</summary>
    internal bool ClearSpaceWorkspace(Control? expected = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (_work.IsRetiring || _spaceWorkspace is not { } mount) return false;
            if (expected is not null && !ReferenceEquals(mount.Content, expected)) return false;
            if (mount.Content is null) return false;
            mount.Content = null;
        }
        InvokeOriginalSource(() => { _bindings.Refresh(); return true; });
        return true;
    }

    private void ClearConversationProjection()
    {
        _conversations = [];
        _conversationOpenIntents.Clear();
    }

    // Only this view's read projection and search text are reset. The mounted conversation,
    // composer draft, provider original and repository are never changed by history search.
    private void SynchronizeConversationScope()
    {
        var selectedId = _controller.State.Selection?.Id;
        if (selectedId == _conversationScopeId) return;
        _conversationScopeId = selectedId;
        ResetSidebarTasks();
        _conversationQuery = _appliedConversationQuery = string.Empty;
        _conversationQueryPending = false;
        _conversationQueryRevision++;
        _conversationReadSequence++;
        ClearConversationProjection();
        _conversationHistoryNotice = string.Empty;
        _conversationHistoryEmpty = "No chats yet";
    }

    private bool IsConversationReadCurrent(long generation, long sequence,
        SpacesHomeSelection selection, long queryRevision, string query) =>
        !_work.IsRetiring && _active && _generation == generation &&
        sequence == _conversationReadSequence && queryRevision == _conversationQueryRevision &&
        ReferenceEquals(_controller.State.Selection, selection) &&
        selection.Id == _conversationScopeId &&
        string.Equals(query, _appliedConversationQuery, StringComparison.Ordinal) &&
        string.Equals(query, _conversationQuery.Trim(), StringComparison.Ordinal);

    /// <summary>Reads recent chats or explicitly requested saved-title matches from the same
    /// owning store. Selection, query and read-sequence checks precede both cache and UI publication.</summary>
    public async Task RefreshConversationsAsync(CancellationToken cancellationToken = default)
    {
        long generation, sequence, queryRevision;
        string query;
        SpacesHomeSelection selection;
        Func<Guid, CancellationToken, Task<IReadOnlyList<SpacesHomeConversationRow>>>? recent;
        Func<Guid, string, CancellationToken, Task<IReadOnlyList<SpacesHomeConversationRow>>>? search;
        lock (_gate)
        {
            if (_work.IsRetiring || !_active) return;
            SynchronizeConversationScope();
            if (_controller.State.Selection is not { } selected) return;
            if (_conversationQueryPending || !string.Equals(_conversationQuery.Trim(), _appliedConversationQuery, StringComparison.Ordinal)) return;
            selection = selected;
            generation = _generation;
            sequence = ++_conversationReadSequence;
            queryRevision = _conversationQueryRevision;
            query = _appliedConversationQuery;
            recent = _conversationsProvider;
            search = _conversationSearchProvider;
            if (query.Length == 0 && recent is null) return;
            ClearConversationProjection();
            _conversationHistoryNotice = query.Length == 0 ? "Loading recent chats…" : "Searching saved chat titles…";
            _conversationHistoryEmpty = "Loading chat history…";
        }
        async Task PublishAsync()
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                lock (_gate)
                {
                    if (!IsConversationReadCurrent(generation, sequence, selection, queryRevision, query)) return;
                    _bindings.Refresh();
                }
            }).GetTask().ConfigureAwait(false);
        }
        await PublishAsync().ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = query.Length == 0
                ? await recent!(selection.Id, cancellationToken).ConfigureAwait(false)
                : await (search ?? throw new NotSupportedException("This conversation store does not support saved-title search."))
                    (selection.Id, query, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            // The SAME batch's owning service validates current authority in the actual UI
            // settlement and calls Commit directly. There is no scheduling hop after that check.
            var publication = await Dispatcher.UIThread.InvokeAsync<Task>(async () =>
            {
                lock (_gate)
                    if (!IsConversationReadCurrent(generation, sequence, selection, queryRevision, query)) return;
                var settled = false;
                void Commit(bool admitted)
                {
                    Dispatcher.UIThread.VerifyAccess();
                    if (settled) throw new InvalidOperationException("The original history publication was settled twice.");
                    settled = true;
                    cancellationToken.ThrowIfCancellationRequested();
                    lock (_gate)
                    {
                        if (!IsConversationReadCurrent(generation, sequence, selection, queryRevision, query)) return;
                        ClearConversationProjection();
                        if (admitted)
                        {
                            _conversations = rows;
                            // UI-04: the heading ("Recent chats"/"Title matches") and the row list
                            // already describe what is shown; a standing count line is not kept.
                            _conversationHistoryNotice = string.Empty;
                            _conversationHistoryEmpty = query.Length == 0 ? "No chats yet" : "No matching chat titles.";
                        }
                        else
                        {
                            _conversationHistoryNotice = "History access or context changed. Reload this Spaces tab.";
                            _conversationHistoryEmpty = "History access is unavailable.";
                        }
                        _bindings.Refresh();
                    }
                }
                if (_publishConversationRows is { } publish) await publish(rows, Commit, cancellationToken);
                else Commit(true); // Controlled/domain hosts supply no Home authority or canonical store.
                if (!settled) throw new InvalidOperationException("The owning history source did not settle its original publication.");
            }).GetTask().ConfigureAwait(false);
            await publication.ConfigureAwait(false);
        }
        catch (SpacesHistoryAuthorityRefusal)
        {
            // An expected authority/context refusal is neither no-match success nor a retained
            // I/O failure that poisons ordinary close. No canonical metadata is published.
            lock (_gate)
            {
                if (IsConversationReadCurrent(generation, sequence, selection, queryRevision, query))
                {
                    ClearConversationProjection();
                    _conversationHistoryNotice = "History access or context changed. Reload this Spaces tab.";
                    _conversationHistoryEmpty = "History access is unavailable.";
                }
            }
            await PublishAsync().ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            lock (_gate)
            {
                if (IsConversationReadCurrent(generation, sequence, selection, queryRevision, query))
                {
                    ClearConversationProjection();
                    _conversationHistoryNotice = failure is OperationCanceledException
                        ? "Chat history read was canceled."
                        : "Chat history could not be read. Try again.";
                    _conversationHistoryEmpty = "History results are unavailable for this read.";
                }
            }
            await PublishAsync().ConfigureAwait(false);
            throw; // Preserve the actual read/cancellation cause in its original caller.
        }
    }

    /// <summary>Re-reads the custom sidebar elements the extensions attached to the selected Space
    /// declare and republishes the contextual sidebar. A stale or retiring presentation discards the
    /// result instead of overwriting a newer selection.</summary>
    public async Task RefreshSidebarItemsAsync(CancellationToken cancellationToken = default)
    {
        long generation;
        long readSequence;
        SpacesHomeSelection? selected;
        Func<SpacesHomeSelection, CancellationToken, Task<IReadOnlyList<SpacesHomeSidebarRow>>>? provider;
        lock (_gate)
        {
            if (_work.IsRetiring || !_active) return;
            provider = _sidebarItemsProvider;
            if (provider is null) return;
            generation = _generation;
            selected = _controller.State.Selection;
            readSequence = ++_sidebarItemsReadSequence;
        }
        if (selected is null)
        {
            lock (_gate)
            {
                if (!_work.IsRetiring && _active && _generation == generation &&
                    readSequence == _sidebarItemsReadSequence)
                    _sidebarItems = [];
            }
            return;
        }
        IReadOnlyList<SpacesHomeSidebarRow> rows;
        try { rows = await provider(selected, cancellationToken).ConfigureAwait(false); }
        catch (Exception) { return; }
        lock (_gate)
        {
            if (_work.IsRetiring || !_active || _generation != generation ||
                readSequence != _sidebarItemsReadSequence ||
                !ReferenceEquals(_controller.State.Selection, selected)) return;
            _sidebarItems = rows;
        }
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            lock (_gate)
            {
                if (_work.IsRetiring || !_active || _generation != generation ||
                    readSequence != _sidebarItemsReadSequence ||
                    !ReferenceEquals(_controller.State.Selection, selected)) return;
            }
            _bindings.Refresh();
        }).GetTask().ConfigureAwait(false);
    }

    /// <summary>Releases a control from its current native parent. A fresh CUI publication
    /// builds a new tree, and Avalonia admits only one parent per control.</summary>
    private static void DetachFromParent(Control control)
    {
        switch (control.Parent)
        {
            case Panel panel:
                panel.Children.Remove(control);
                break;
            case ContentControl host when ReferenceEquals(host.Content, control):
                host.Content = null;
                break;
            // A CUI Container cell wraps each child in its own decorator border.
            case Decorator decorator when ReferenceEquals(decorator.Child, control):
                decorator.Child = null;
                break;
        }
    }

    /// <summary>
    /// Pre-flight close safety. Returns <c>false</c> while a rename draft or editor operation is
    /// pending so the live UI is preserved; the caller should keep the page open.
    /// </summary>
    public Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_controller.State.PendingRenameSpaceId.HasValue || Interlocked.CompareExchange(ref _editorOperationCount, 0, 0) > 0)
                return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }

    public void DemandExternalOriginalRetirementJoin()
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        if (_sourceCallbacks?.Any(owner => ReferenceEquals(owner, this)) == true)
            throw new InvalidOperationException("An actual Spaces Home source callback cannot join its encompassing close.");
        _work.DemandExternalClose();
    }

    public void RequestRetirement() { lock (_gate) _work.RequestRetirement(); }

    public Task CloseAndDrainAsync()
    {
        DemandExternalOriginalRetirementJoin();
        lock (_gate) return _work.CloseAndDrainAsync();
    }

    private Task StopOriginalPresentationAsync()
    {
        lock (_gate) { _active = false; _generation++; }
        _sidebarMotion.Dispose();
        RetireTaskSidebar();
        if (_selectorPreferences != null) _selectorPreferences.Changed -= OnSavedSelectorChanged;
        _controller.StateChanged -= OnControllerStateChanged;
        _bindings.PropertyChanged -= OnBindingsPropertyChanged;
        try { return _hostClose ??= _host.CloseOriginalAsync(); }
        catch (Exception cause) { return _hostClose ??= Task.FromException(cause); }
    }

    private async Task DetachOriginalPresentationAsync()
    {
        Task? hostClose;
        lock (_gate) hostClose = _hostClose;
        if (hostClose is null)
            throw new InvalidOperationException("No actual Spaces Home host close was acquired before cleanup.");
        await hostClose.ConfigureAwait(false);
        if (!hostClose.IsCompletedSuccessfully)
        {
            // Preserve the actual close cause instead of replacing it with a generic message;
            // the live view stays inspectable because we do not detach Content on failure.
            hostClose.GetAwaiter().GetResult();
        }
        var actual = InvokeOriginalSource(() => Dispatcher.UIThread.InvokeAsync(() =>
            OwnNestedOriginalSource(() => { if (ReferenceEquals(Content, _host)) Content = null; })).GetTask());
        await actual.ConfigureAwait(false);
    }

    public void Dispose() => RequestRetirement();
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());

    private void OwnNestedOriginalSource(Action callback) =>
        InvokeOriginalSource(() => { callback(); return true; });

    private void InvokeOriginalSource(Action callback)
    {
        var stack = _sourceCallbacks ??= []; stack.Add(this);
        try { callback(); }
        finally { stack.RemoveAt(stack.Count - 1); }
    }

    private T InvokeOriginalSource<T>(Func<T> callback)
    {
        var stack = _sourceCallbacks ??= []; stack.Add(this);
        try { return CloudflareOriginalExecutionGuard.InvokeOriginal(this, callback); }
        finally { stack.RemoveAt(stack.Count - 1); }
    }

    private Func<string, CancellationToken, Task<string>>? WrapPicker(Func<string, CancellationToken, Task<string>>? picker) =>
        picker is null ? null : async (title, token) =>
        {
            var original = _work.Executing ??
                throw new InvalidOperationException("A Space source picker requires its admitted Home original.");
            if (!original.IsPublicationCurrent) return string.Empty;
            // Retain the actual picker callback through platform selection, disposal
            // and the host's final authority checks. A real picker failure is still
            // retained even if the controller converts it into a visible status.
            var actual = CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
                Dispatcher.UIThread.InvokeAsync<Task<string>>(() => picker(title, token)).GetTask().Unwrap());
            return await original.AwaitAsync(actual).ConfigureAwait(false);
        };

    private sealed class ImmediateReadiness : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) =>
            new(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "ready", "Spaces Home is ready."));
    }

    /// <summary>Shared readiness instance for callers that do not supply their own.</summary>
    public static ICuiSceneReadiness ImmediateReadinessInstance { get; } = new ImmediateReadiness();

    /// <summary>
    /// Wraps the real navigation host. When Root supplies a <c>queueNavigation</c>
    /// callback, open actions are admitted synchronously under the SAME originating page original
    /// and the actual CUI loader settlement is handed to Root's queue. The page never awaits
    /// downstream navigation. Without the callback, the inner host is called directly so direct
    /// standalone/domain callers keep their normal completion semantics.
    /// </summary>
    private sealed class QueuedSpacesActionHost : ISpacesActionHost, ISpacesActionAdmissionHost, ISpacesActionSupport
    {
        private readonly SpacesHomePage _page;
        private readonly ISpacesActionHost _inner;
        private readonly DesktopOriginalWorkLifetime _work;
        private readonly Func<SpacesAction, Task, bool>? _queueNavigation;

        public QueuedSpacesActionHost(SpacesHomePage page, ISpacesActionHost inner, DesktopOriginalWorkLifetime work, Func<SpacesAction, Task, bool>? queueNavigation)
        {
            _page = page;
            _inner = inner;
            _work = work;
            _queueNavigation = queueNavigation;
        }

        public bool IsQueueAdmission => _queueNavigation is not null;

        public bool SupportsAction(SpacesActionKind action) =>
            _inner is ISpacesActionSupport support && support.SupportsAction(action);

        public Task ExecuteAsync(SpacesAction action, CancellationToken cancellationToken)
        {
            if (action.Kind == SpacesActionKind.EditDetails && !SupportsAction(action.Kind))
                throw new NotSupportedException("The actual Spaces host does not support editing details.");

            if (_queueNavigation is null)
                return _inner.ExecuteAsync(action, cancellationToken);

            var originating = _work.Executing;
            if (originating is null)
                return _inner.ExecuteAsync(action, cancellationToken);

            originating.DemandPublication();

            var exactShow = _page._exactOriginalShow;
            if (exactShow is null)
                throw new InvalidOperationException("No exact original Spaces Home Show is available for action settlement.");

            return ExecuteQueuedAsync(action, originating, exactShow, _page._controller.State, cancellationToken);
        }

        private async Task ExecuteQueuedAsync(SpacesAction action, DesktopOriginalWorkLifetime.Original originating,
            Task<CuiSceneAvailability> exactShow, SpacesHomeViewState selection, CancellationToken cancellationToken)
        {
            // Capture the actual loader action settlement on the UI dispatcher, then combine it
            // with the SAME originating page original so the queue cannot navigate until both the
            // CUI pipeline and the page action have settled.
            var pipeline = await _page.InvokeOriginalSource(() =>
                Dispatcher.UIThread.InvokeAsync<Task>(() => _page._host.CaptureOriginalActionSettlement(exactShow)).GetTask()).ConfigureAwait(false);
            var combined = Task.WhenAll(pipeline, originating.Task);

            var admitted = false;
            try
            {
                originating.RunAcceptedPublicationCallback(() =>
                {
                    if (action.Kind == SpacesActionKind.EditDetails)
                        cancellationToken.ThrowIfCancellationRequested();
                    if (action.Kind == SpacesActionKind.EditDetails &&
                        (!ReferenceEquals(_page._controller.State, selection) ||
                         selection.Selection is not { CanEditDetails: true, IsBuiltIn: false } current ||
                         current.Id != action.Context.Scope.RegisteredSpaceId || !SupportsAction(action.Kind)))
                        throw new InvalidOperationException("The Space selection changed before details queue admission.");
                    admitted = _queueNavigation!(action, combined);
                });
            }
            catch (Exception cause)
            {
                throw new InvalidOperationException("The Spaces action could not be admitted for navigation.", cause);
            }

            if (!admitted)
                throw new InvalidOperationException("The navigation queue refused the Spaces action.");
        }
    }
}
