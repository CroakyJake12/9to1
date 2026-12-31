using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text;
#if !ANDROID
using Haven.Desktop.Views.Pages.Assistants;
using HavenOS.Apps.Assistants.NativeUI;
#endif
using HavenOS.Apps.Assistants.Contracts;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Overlay;
using Haven.Desktop.Prefabs;
using Haven.Desktop.Views.Shell.TopRail;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Spaces;
using HavenOS.Home.Core;
using HavenOS.Apps.Spaces.Home;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed class SpacesHistoryAuthorityRefusal : Exception
{
    internal SpacesHistoryAuthorityRefusal(string message) : base(message) { }
}


/// <summary>A Space UI action that was refused before it could change anything. The refusal is
/// reported in the surface that owns the action instead of being retained as a close obligation,
/// so one failed click can never make the tab permanently unclosable.</summary>
internal sealed class SpacesWorkspaceActionRefusal : InvalidOperationException
{
    public SpacesWorkspaceActionRefusal(string message) : base(message) { }
}

/// <summary>A distinct Spaces view owner per Haven tab, reusing the canonical
/// Spaces Home page and its services.</summary>
internal sealed partial class SpacesBrowseAppContentSession : IBrowseNativeAppContentSession, IBrowseAppContentClosePreparationParticipant
{
    private readonly BrowseAppContentRequest _request;
    private readonly IServiceProvider _services;
    // The host's existing typed navigation contract, reused so an extension-contributed sidebar
    // element opens its target through the same tab-ownership and origin checks the Home launcher uses.
    private readonly Func<BrowseNavigationIntent, Task, bool>? _hostQueueNavigation;
    private readonly Func<CancellationToken, Task<Haven.Application.Haven.HavenSharedOpenResult>>? _openModelPicker;
    private OriginalSpacesQuestionVisitSource? _questionVisitSource;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _token;
    private readonly CancellationToken _appLifetime;
    private readonly CancellationToken _windowLifetime;
#if !ANDROID
    private readonly App? _actualApp;
    private readonly Window? _actualWindow;
#endif
    private readonly object _gate = new();
    private readonly List<Task> _commands = [];
    private readonly SemaphoreSlim _commandSerial = new(1, 1);
    private AuthenticatedResourceActor? _historyOriginalActor;
    private readonly Dictionary<Guid, NewChatPage> _chatsBySpace = [];
    private readonly List<NewChatPage> _ownedChats = [];
#if !ANDROID
    private readonly Dictionary<NewChatPage, (EventHandler Catalogue, EventHandler<AddMenuSelection> Selection)> _chatAssistantHandlers = [];
    private NativeAssistantsDesktopPage? _assistantPage;
    private sealed record PublishedAssistantRoute(NativeAssistantsDesktopPage Page, AppContentAddress Address,
        NewChatPage? PriorChat, AssistantIdentity? Identity);
    private PublishedAssistantRoute? _publishedAssistantRoute;
#endif
    private sealed class CommandExecution(SpacesBrowseAppContentSession owner)
    {
        internal readonly SpacesBrowseAppContentSession Owner = owner;
        internal Task? Original;
        internal bool Active;
    }
    private static readonly AsyncLocal<CommandExecution?> ExecutingCommand = new();
    private Task? _initialization;
    private Task? _close;
    private Task<bool>? _preparation;
    private readonly ContentControl _root = new();
    private SpacesHomePage? _spacesPage;
    private Action<SpacesHomeViewState>? _stateChangedHandlerSpaces;
    private SpacesHomeSelection? _observedSidebarSelection;
    private SpacesHomeSelection? _previousSidebarSelection;
    private bool _sidebarSelectionObservationStarted;
    private NewChatPage? _chatPage;
    // Published only after the UI owner actually installs this exact Chat page.
    // Controller notifications may arrive on a pool thread; they consume this
    // immutable projection, never Avalonia properties or mutable Chat state.
    private sealed record PublishedChatRoute(NewChatPage Page, AppContentAddress Address);
    private PublishedChatRoute? _publishedChatRoute; // Guarded by _gate.
    internal sealed class OriginalModelTarget(NewChatPage page, Guid conversationId, long selectionRevision)
    {
        internal NewChatPage Page { get; } = page;
        internal Guid ConversationId { get; } = conversationId;
        internal long SelectionRevision { get; set; } = selectionRevision;
    }
    private CuiSceneHost? _retiredDiagnosticHost;
    private volatile Control? _page;
    private volatile AppContentAddress _address;
    private volatile bool _published;
    private volatile bool _closing;
    private readonly CuiThemePreferenceContext? _interfaceTheme;

    internal SpacesBrowseAppContentSession(BrowseAppContentRequest request, IServiceProvider services,
        CancellationToken hostLifetime, Func<BrowseNavigationIntent, Task, bool>? queueNavigation = null,
        Func<Haven.Desktop.Views.Pages.Tasks.SpaceTaskWidgetPage, NativeCanonicalTaskSceneReadiness>? bindTaskFrame = null,
        CancellationToken appLifetime = default, App? actualApp = null, Window? actualWindow = null,
        CuiThemePreferenceContext? interfaceTheme = null,
        Func<CancellationToken, Task<Haven.Application.Haven.HavenSharedOpenResult>>? openModelPicker = null)
    {
        _request = request;
        _services = services;
        _interfaceTheme = interfaceTheme;
        _hostQueueNavigation = queueNavigation;
        _openModelPicker = openModelPicker;
        _bindTaskFrame = bindTaskFrame;
        _appLifetime = appLifetime;
        _windowLifetime = hostLifetime;
#if !ANDROID
        if ((actualApp is null) != (actualWindow is null))
            throw new ArgumentException("Retain the actual App and native Window together.");
        _actualApp = actualApp;
        _actualWindow = actualWindow;
#endif
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(hostLifetime, appLifetime);
        _token = _lifetime.Token;
        _address = request.Address;
    }

    public AppContentAddress Address => _address;
    public string Title
    {
        get
        {
            lock (_gate)
            {
                if (_publishedTeamRoute is { } team)
                {
                    // A retained page can already be loading the next thread.
                    // Only expose the title after the host publishes its address.
                    var id = team.PublishedConversationId;
                    if (!IsPublicationCurrent || _historyOriginalActor != team.Authority.Actor ||
                        _spacesPage?.Controller.State.Selection?.Id != team.Space.Id ||
                        !team.Navigation.IsCurrent || _address != TeamConversationAddress(team.Space.Id, id))
                        return "Spaces";
                    var state = team.Page.Controller.State;
                    if (state.IsLoading || state.Conversation?.Id != id) return "Spaces";
                    return state.Conversation?.Title is { } title && !string.IsNullOrWhiteSpace(title)
                        ? title : "New chat";
                }
                var page = _publishedChatRoute?.Page;
                return page is { HasSavedConversationRoute: true } && !string.IsNullOrWhiteSpace(page.CurrentConversation.Title)
                    ? page.CurrentConversation.Title : "Spaces";
            }
        }
    }
    public bool CanSaveLocation
    {
        get { lock (_gate) return _publishedChatRoute is null || _publishedChatRoute.Page.HasSavedConversationRoute; }
    }
    public string IconKey => "spaces";
    public event EventHandler? StateChanged;
    public bool IsPublicationCurrent => _published && !_closing && !_token.IsCancellationRequested && _page is not null;
    public bool CanRetireOriginalView => _close is { IsCompletedSuccessfully: true };
    public Task? OriginalInitialization => _initialization;
    public Task? OriginalClose => _close;

    /// <summary>Exact local mount observation, read on the native UI thread. It is
    /// only one part of the original question witness, not a branch/actor grant.</summary>
    internal sealed class OriginalQuestionRoute(SpacesBrowseAppContentSession owner, NewChatPage page,
        SpacesHomePage home, SpacesHomeSelection selection, AuthenticatedResourceActor actor, Guid conversationId,
        long routeEpoch, AppContentAddress address)
    {
        internal SpacesBrowseAppContentSession Owner { get; } = owner;
        internal NewChatPage Page { get; } = page;
        internal SpacesHomePage Home { get; } = home;
        internal SpacesHomeSelection Selection { get; } = selection;
        internal AuthenticatedResourceActor Actor { get; } = actor;
        internal Guid ConversationId { get; } = conversationId;
        internal long RouteEpoch { get; } = routeEpoch;
        internal AppContentAddress Address { get; } = address;
    }

    /// <summary>Retains the actual inner route, current Home observation and the
    /// same selected outer native app visit. Not a permission or a live question.</summary>
    internal sealed class OriginalQuestionHostObservation(OriginalQuestionRoute route,
        OriginalSpacesQuestionVisitSource source, long homeRevision,
        BrowseNativeWorkspace.OriginalSelectedNativeAppVisit visit)
    {
        internal OriginalQuestionRoute Route { get; } = route;
        internal OriginalSpacesQuestionVisitSource Source { get; } = source;
        internal long HomeRevision { get; } = homeRevision;
        internal BrowseNativeWorkspace.OriginalSelectedNativeAppVisit Visit { get; } = visit;
    }

    internal void BindOriginalQuestionVisitSource(OriginalSpacesQuestionVisitSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Interlocked.CompareExchange(ref _questionVisitSource, source, null) is not null)
            throw new InvalidOperationException("The original question visit source cannot be replaced.");
    }

    private bool HasActualQuestionPageMount(NewChatPage page)
    {
#if ANDROID
        return false; // No original unified selected-visit composition on this host.
#else
        return _actualApp is not null && _actualWindow is not null && page.IsEffectivelyVisible &&
            page.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(page), _actualWindow);
#endif
    }

    private OriginalQuestionRoute? CaptureOriginalQuestionRoute(NewChatPage page)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (!IsPublicationCurrent || OriginalClose is not null || _request.Privacy != BrowserTabPrivacy.Standard ||
                _historyOriginalActor is not { AccountId: null, OrganisationId: null } actor ||
                !string.Equals(actor.ProfileId, _request.ProfileId, StringComparison.Ordinal) ||
                _publishedChatRoute is not { } route || !ReferenceEquals(route.Page, page) || !ReferenceEquals(_chatPage, page) ||
                !_ownedChats.Contains(page) || !page.CanRestoreWorkspace || !page.HasSavedConversationRoute ||
                _spacesPage is not { } home || home.Controller.State.Selection is not { } selection ||
                selection.Id != SpaceRegistry.ChatSpaceId || !selection.IsBuiltIn || !ReferenceEquals(home.SpaceWorkspaceContent, page) ||
                !ReferenceEquals(_root.Content, home) || !ReferenceEquals(_page, _root) || !HasActualQuestionPageMount(page)) return null;
            var conversation = page.CurrentConversation;
            if (conversation is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsArchived: false,
                    IsTemporary: false, ContainerId: null, LessonId: null } || conversation.Id == Guid.Empty ||
                conversation.SpaceId != SpaceRegistry.ChatSpaceId || conversation.Id != page.ConversationId ||
                route.Address != ConversationAddress(page) || route.Address != _address) return null;
            return new(this, page, home, selection, actor, conversation.Id, _routeEpoch, route.Address);
        }
    }

    private bool IsOriginalQuestionRouteCurrent(OriginalQuestionRoute route) => ReferenceEquals(route.Owner, this) &&
        CaptureOriginalQuestionRoute(route.Page) is { } current && ReferenceEquals(route.Home, current.Home) &&
        ReferenceEquals(route.Selection, current.Selection) && route.Actor == current.Actor &&
        route.ConversationId == current.ConversationId && route.RouteEpoch == current.RouteEpoch && route.Address == current.Address;

    /// <summary>Inactive host-observation prerequisite: future Chat original must
    /// acquire/join this actual read on the UI dispatcher. The Spaces gate is
    /// never held over an outer host/registered-owner callback or Home await.</summary>
    internal async Task<OriginalQuestionHostObservation?> CaptureOriginalQuestionHostAsync(NewChatPage page, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _questionVisitSource) is not { } source || CaptureOriginalQuestionRoute(page) is not { } route)
            return null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _token);
        try
        {
            var authority = await ReadHistoryHomeAuthorityAsync(linked.Token);
            Dispatcher.UIThread.VerifyAccess();
            if (authority.Actor != route.Actor || !IsOriginalQuestionRouteCurrent(route)) return null;
            // Outer registry owns its own gate and may enter the inner owner. Do
            // not acquire it while holding the Spaces gate (inverse lock order).
            var visit = source.Capture(this, _request, authority.Actor, authority.ServicesRevision);
            if (visit is null || visit.Address != route.Address || !IsOriginalQuestionRouteCurrent(route)) return null;
            var confirmed = await ReadHistoryHomeAuthorityAsync(linked.Token);
            Dispatcher.UIThread.VerifyAccess();
            if (confirmed != authority || !IsOriginalQuestionRouteCurrent(route) ||
                !source.IsCurrent(this, _request, authority.Actor, authority.ServicesRevision, visit) ||
                !IsOriginalQuestionRouteCurrent(route)) return null;
            linked.Token.ThrowIfCancellationRequested();
            return new(route, source, authority.ServicesRevision, visit);
        }
        catch (SpacesHistoryAuthorityRefusal) { return null; } // Actual expected authority change only.
        catch (OperationCanceledException cause) when (linked.IsCancellationRequested && cause.CancellationToken == linked.Token)
        { return null; } // Exact withdrawn original visit, no question admission.
    }

    // Synchronous projection-only check for the same actual selected visit;
    // answer admission still performs a fresh original Home authority read.
    internal bool IsOriginalQuestionHostProjectionCurrent(OriginalQuestionHostObservation observed)
    {
        Dispatcher.UIThread.VerifyAccess();
        var route = observed.Route;
        var source = observed.Source;
        return ReferenceEquals(source, Volatile.Read(ref _questionVisitSource)) && IsOriginalQuestionRouteCurrent(route)
            && source.IsCurrent(this, _request, route.Actor, observed.HomeRevision, observed.Visit)
            && IsOriginalQuestionRouteCurrent(route);
    }

    internal async Task<bool> IsOriginalQuestionHostCurrentAsync(OriginalQuestionHostObservation observed, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(observed);
        token.ThrowIfCancellationRequested();
        var route = observed.Route;
        var source = observed.Source;
        if (!ReferenceEquals(source, Volatile.Read(ref _questionVisitSource)) || !IsOriginalQuestionRouteCurrent(route) ||
            !source.IsCurrent(this, _request, route.Actor, observed.HomeRevision, observed.Visit) ||
            !IsOriginalQuestionRouteCurrent(route)) return false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _token);
        try
        {
            var authority = await ReadHistoryHomeAuthorityAsync(linked.Token);
            Dispatcher.UIThread.VerifyAccess();
            var current = authority.Actor == route.Actor && authority.ServicesRevision == observed.HomeRevision &&
                IsOriginalQuestionRouteCurrent(route) &&
                source.IsCurrent(this, _request, route.Actor, observed.HomeRevision, observed.Visit) &&
                IsOriginalQuestionRouteCurrent(route);
            linked.Token.ThrowIfCancellationRequested();
            return current;
        }
        catch (SpacesHistoryAuthorityRefusal) { return false; }
        catch (OperationCanceledException cause) when (linked.IsCancellationRequested && cause.CancellationToken == linked.Token)
        { return false; }
    }

    internal OriginalModelTarget? CaptureSelectedChatModelTarget()
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (!_published || _closing || _token.IsCancellationRequested || _publishedChatRoute is not { } route ||
                !ReferenceEquals(route.Page, _chatPage)) return null;
            return new(route.Page, route.Page.ConversationId, route.Page.ModelSelectionRevision);
        }
    }

    internal Haven.Application.Haven.HavenTopBarModelInfo? ReadSelectedChatModelPresentation(
        OriginalModelTarget target, AuthenticatedResourceActor actor,
        Haven.Application.Haven.HavenModelProjectionSnapshot? homeSnapshot)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (!_published || _closing || _token.IsCancellationRequested || actor != _historyOriginalActor ||
                !string.Equals(actor.ProfileId, _request.ProfileId, StringComparison.Ordinal) ||
                _publishedChatRoute is not { } route || !ReferenceEquals(route.Page, target.Page) ||
                !ReferenceEquals(_chatPage, target.Page) || target.Page.ConversationId != target.ConversationId ||
                target.Page.ModelSelectionRevision != target.SelectionRevision) return null;
            return target.Page.ReadModelPresentation(actor, target.SelectionRevision, homeSnapshot);
        }
    }

    internal void ApplySelectedChatModelTarget(OriginalModelTarget target,
        Haven.Application.Haven.HavenModelProjectionSnapshot? snapshot, AuthenticatedResourceActor actor)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (!_published || _closing || actor != _historyOriginalActor ||
                !string.Equals(actor.ProfileId, _request.ProfileId, StringComparison.Ordinal) ||
                _publishedChatRoute is not { } route || !ReferenceEquals(route.Page, target.Page) ||
                !ReferenceEquals(_chatPage, target.Page) || target.Page.ConversationId != target.ConversationId)
                return;
        }
        if (target.Page.ApplyCommittedHomeModelRoute(snapshot, actor, target.SelectionRevision))
            target.SelectionRevision = target.Page.ModelSelectionRevision;
    }

    /// <summary>The canonical CUI failure presentation retained after a failed retirement.
    /// It is owned by this session and stays live in the same tab; the disposed Chat/Spaces
    /// views are never republished in its place. Null until a retirement actually fails.</summary>
    internal CuiSceneHost? RetiredDiagnosticHost => _retiredDiagnosticHost;

    public bool OwnsContentColumn => true;
    public Control OriginalNativeView
    {
        get
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!_published || _closing || _page is null)
                throw new InvalidOperationException("The Spaces view has not completed admission.");
            return _page;
        }
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_initialization is not null) return _initialization;
            DemandAlive();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _initialization = InitializeDriverAsync(gate.Task, cancellationToken);
            gate.SetResult();
            return _initialization;
        }
    }

    private async Task InitializeDriverAsync(Task gate, CancellationToken caller)
    {
        await gate.ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        var token = linked.Token;
        await OnUiAsync(async () =>
        {
            token.ThrowIfCancellationRequested();
            DemandAlive();
            var home = _services.GetRequiredService<HomeNativeWindowsComposition>();
            if (home.OriginalStartTask is { } homeStart)
                await homeStart;
            // This continuation creates and activates the native page. Retain the
            // dispatcher context while genuine Home admission performs async I/O.
            var actor = await home.Profiles.GetCurrentAsync(token)
                ?? throw new UnauthorizedAccessException("The authenticated Home profile is unavailable.");
            if (!string.Equals(actor.ProfileId, _request.ProfileId, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("The Spaces tab does not belong to the current authenticated profile.");
            var runtime = home.Runtime.Current;
            foreach (var required in new[] { "home.core", "home.state", "permissions.trust" })
            {
                var service = runtime.Services.SingleOrDefault(item => item.ServiceId == required);
                if (service is null || !service.IsAvailable || service.State != HomeServiceLifecycleState.Ready)
                    throw new UnauthorizedAccessException("A required Home service is unavailable for Spaces.");
            }
            _historyOriginalActor = actor;
            if (_services.GetService<SpacesOriginalStoreSetupBackend>() is { } spacesStoreSetup)
                _ = await spacesStoreSetup.EnsureOriginalNewEmptyStoreAsync(token);
            var registry = _services.GetRequiredService<SpaceRegistry>();
            var navigationHost = new HavenSpacesActionHost(this);
            var page = new SpacesHomePage(registry, navigationHost, SpacesHomePage.ImmediateReadinessInstance,
                pickFileAsync: PickOwnedSpaceSourceAsync,
                queueNavigation: QueueSpaceAction,
                conversationsProvider: ReadSpaceConversationsAsync,
                sidebarItemsProvider: ReadSpaceSidebarItemsAsync,
                workspaceCommandHost: ExecuteWorkspaceCommandAsync,
                conversationSearchProvider: _services.GetRequiredService<IConversationRepository>() is ISpaceConversationSearch
                    ? FindSpaceConversationTitlesAsync : null,
                publishConversationRows: PublishOriginalConversationRowsAsync,
                interfaceTheme: _interfaceTheme,
                selectorPreferences: new SpacesSelectorPreferences(
                    _services.GetRequiredService<IVersionedSettingsStore>(), _request.ProfileId,
                    async token =>
                    {
                        token.ThrowIfCancellationRequested();
                        DemandAlive();
                        var current = await home.Profiles.GetCurrentAsync(token).ConfigureAwait(false);
                        if (current is null || !string.Equals(current.ProfileId, _request.ProfileId, StringComparison.Ordinal))
                            throw new UnauthorizedAccessException(
                                "The authenticated Home profile changed before the Spaces selector preference was saved.");
                    }));
            _spacesPage = page;
            page.AttachStories(_services.GetRequiredService<IVersionedSettingsStore>(), _request.ProfileId, async ct =>
            {
                ct.ThrowIfCancellationRequested();
                DemandAlive();
                var current = await home.Profiles.GetCurrentAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                DemandAlive();
                return current == actor && home.OriginalCloseTask is null && home.OriginalProcessRetirementRequestTask is null;
            }, async ct =>
            {
                DemandAlive();
                var setup = _services.GetRequiredService<SpacesOriginalStoreSetupBackend>();
                var snapshot = await setup.EnsureOriginalNewEmptyStoreAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                DemandAlive();
                return snapshot.IsOwned && snapshot.Actor == actor;
            });
            BindTaskSidebar(page);
            try
            {
                await page.ActivateAsync(token);
                token.ThrowIfCancellationRequested();
                if (_closing) throw new OperationCanceledException();
                _stateChangedHandlerSpaces = OnSpacesStateChanged;
                page.Controller.StateChanged += _stateChangedHandlerSpaces;
                // A bare explicit Space location must never be replaced by the previous
                // selection. Keep unavailable targets at their original address; actual
                // registry or selection persistence failures are not successful diagnostics.
                var requestedSegments = _request.Address.ResourceSegments;
                var teamChatTarget = requestedSegments.Count >= 3 && requestedSegments[0] == "selected" &&
                    requestedSegments[2] == "team-chat";
                // Refuse old wrong-scope links before changing the selected Space. Restore only
                // the admitted built-in Chat destination, never ordinary Chat under another Space.
                if (teamChatTarget && (requestedSegments.Count is not (3 or 4) ||
                    requestedSegments.Count == 4 && (!Guid.TryParseExact(requestedSegments[3], "D", out var teamConversation) || teamConversation == Guid.Empty) ||
                    !TryParseSelectedSpace(_request.Address, out var teamSpace) ||
                    !SpacesHomePage.SupportsTeamChatDestination(teamSpace)))
                    throw new SavedConversationUnavailable("Team chat is only available in the built-in Chat Space.", spaceTarget: true);
                var explicitSpace = teamChatTarget || requestedSegments.Count == 2 && requestedSegments[0] == "selected";
                if (TryParseSelectedSpace(_request.Address, out var selectedSpaceId))
                {
                    if (explicitSpace && await registry.ReadExistingAsync(selectedSpaceId, token) is not { IsArchived: false })
                        throw new SavedConversationUnavailable("The requested Space is missing or archived.", spaceTarget: true);
                    if (!await page.Controller.SelectSpaceAsync(selectedSpaceId, token) && explicitSpace)
                    {
                        if (await registry.ReadExistingAsync(selectedSpaceId, token) is not { IsArchived: false })
                            throw new SavedConversationUnavailable("The requested Space is missing or archived.", spaceTarget: true);
                        throw new InvalidOperationException("Could not restore the requested Space selection.");
                    }
                }
                else if (explicitSpace)
                    throw new SavedConversationUnavailable("The requested Space address is invalid.", spaceTarget: true);
                var openInitialWorkspace = false;
                // Saved Chat routes carry a canonical ConversationId, including the
                // existing legacy workspace migration. Restore it before publishing
                // a generic Spaces location over the saved target.
                var restoredAssistant = false;
#if !ANDROID
                restoredAssistant = await TryRestoreRequestedAssistantAsync(token);
#endif
                if (!restoredAssistant && !await TryRestoreRequestedAtlasSurfaceAsync(token) &&
                    !await TryRestoreRequestedBuilderAsync(token) &&
                    !await TryRestoreRequestedDetailsAsync(token) && !await TryRestoreRequestedTaskAsync(token) &&
                    !await TryRestoreRequestedConversationAsync(token))
                {
                    UpdateAddress(page.Controller.State.Selection?.Id);
                    SetRootContent(page);
                    _routeEpoch++;
                    openInitialWorkspace = true;
                    if (page.Controller.State.Selection?.Id == SpaceRegistry.StudySpaceId)
                        await OpenStudyWorkspaceAsync(Haven.Desktop.Views.Pages.Study.StudyWorkspaceRoute.Overview, null, token);
                }
                _page = _root;
                _published = true;
                RefreshInheritedTeamModel();
                await TryRestoreRequestedOrganisationAsync(token);
                // An ordinary Spaces location is a workspace entry, never its management form.
                // Do this after genuine Home/route admission, and only when no explicit saved,
                // Study, Assistant, builder, task or organisation route already owns the mount.
                // The existing factory creates an unsaved draft; no message or inference is sent.
                var segments = _request.Address.ResourceSegments;
                var ordinaryLocation = segments.Count == 0 ||
                    (segments.Count == 1 && segments[0] == "chat") ||
                    (segments.Count == 2 && segments[0] == "selected" && TryParseSelectedSpace(_request.Address, out _));
                if (openInitialWorkspace && ordinaryLocation && page.SpaceWorkspaceContent is null &&
                    page.Controller.State.Selection is { } initialSelection &&
                    (!TryParseSelectedSpace(_request.Address, out var requestedSpace) || requestedSpace == initialSelection.Id))
                {
#if !ANDROID
                    if (initialSelection.Id == SpaceRegistry.AgentSpaceId)
                        await OpenAssistantOnUiAsync(null, null, _routeEpoch, token);
                    else if (initialSelection.Id == SpaceRegistry.ResearchSpaceId)
                        await OpenResearchWorkspaceAsync("plan", null, null, token);
                    else if (initialSelection.Id == SpaceRegistry.ShoppingSpaceId)
                        await OpenShoppingWorkspaceAsync("candidates", token);
                    else
#endif
                    if (initialSelection.Id != SpaceRegistry.StudySpaceId)
                        await NewConversationOnUiAsync(initialSelection.Id, token, refreshHistory: false);
                }
                // The bootstrap publication guard is now set, so the selected Space's real recent
                // history can be read for the FINAL restored selection through the canonical provider
                // (ReadSpaceConversationsAsync). This is the genuine initial read: it runs at the
                // admitted startup boundary, it is part of this initialization task (original task /
                // cancellation / failure custody), and it never waits for a later presentation toggle,
                // a detached fire-and-forget read, a forced manager open or a second repository. It
                // reads the current controller selection, which after restore is the restored Space.
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    DemandAlive();
                    _observedSidebarSelection = page.Controller.State.Selection;
                    _sidebarSelectionObservationStarted = true;
                }
                await RefreshSpacesConversationsAsync(token);
                // Extension contributions belong to the same admitted initial selection. Join their
                // first read here so a later presentation toggle never has to initialize the sidebar.
                await page.RefreshSidebarItemsAsync(token);
            }
            catch (SavedConversationUnavailable unavailable)
            {
                // A deleted, moved or incompatible saved target is a settled route result.
                // Retire acquired controls before presenting it; actual cleanup failures
                // remain failures of this original initialization and must still block close.
                if (_stateChangedHandlerSpaces is not null)
                    page.Controller.StateChanged -= _stateChangedHandlerSpaces;
                try { await ((IAsyncDisposable)page).DisposeAsync(); }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException("The unavailable Spaces target's partial view did not retire cleanly.",
                        unavailable, cleanupFailure);
                }
                _spacesPage = null;
                await PresentUnavailableConversationAsync(unavailable.Message, token, unavailable.SpaceTarget);
            }
#if !ANDROID
            catch (Exception initializationFailure)
#else
            catch (Exception)
#endif
            {
#if !ANDROID
                if (_assistantPage is not null)
                {
                    try { await RetireAssistantPresentationOnUiAsync(restorePriorChat: false); }
                    catch (Exception assistantCleanupFailure)
                    {
                        if (page is IAsyncDisposable failedSpaces) await failedSpaces.DisposeAsync();
                        _spacesPage = null;
                        throw new AggregateException("The Spaces or Assistant route failed to initialize and the partial Assistant page did not retire cleanly.",
                            initializationFailure, assistantCleanupFailure);
                    }
                }
#endif
                if (page is IAsyncDisposable disposable)
                    await disposable.DisposeAsync();
                _spacesPage = null;
                throw;
            }
            PublishStateChanged();
        }).ConfigureAwait(false);
    }

    public Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default)
    {
        DemandExternalJoin();
        lock (_gate)
        {
            if (_close is not null) return _preparation ??= Task.FromResult(false);
            if (_preparation is not null && !_preparation.IsCompletedSuccessfully) return _preparation;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _preparation = PrepareDriverAsync(gate.Task, cancellationToken);
            gate.SetResult();
            return _preparation;
        }
    }

    private async Task<bool> PrepareDriverAsync(Task gate, CancellationToken caller)
    {
        await gate.ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        var preparation = await PrepareCloseAsync(linked.Token).ConfigureAwait(false);
        if (preparation is null) return false;
        await preparation.AbortAsync().ConfigureAwait(false);
        return true; // Compatibility observation never leaves a hidden mutation freeze.
    }

    public Task CloseAndDrainAsync()
    {
        DemandExternalJoin();
        lock (_gate)
        {
            if (_close is not null) return _close;
            _closing = true;
            _published = false;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseDriverAsync(gate.Task);
            gate.SetResult();
            return _close;
        }
    }

    private async Task CloseDriverAsync(Task gate)
    {
        await gate.ConfigureAwait(false);
        List<Exception> failures = [];
        try { _lifetime.Cancel(); } catch (Exception error) { failures.Add(error); }
        // Cancel/retire actual editor owners BEFORE joining a pending decision/save preparation.
        // A preparation may be waiting for the same page cancellation or real save source.
        BeginDetailsRetirement(failures);
        BeginBuilderRetirement(failures);
        BeginTaskViewRetirement(failures);
        await BeginOrganisationRetirementAsync(failures).ConfigureAwait(false);
        if (_initialization is { } initialization)
            try { await initialization.ConfigureAwait(false); }
            catch (OperationCanceledException) when (initialization.IsCanceled && _token.IsCancellationRequested) { }
            catch (Exception error) { failures.Add(error); }
        Task[] commands;
        lock (_gate) commands = _commands.ToArray();
        foreach (var command in commands)
        {
            try { await command.ConfigureAwait(false); }
            catch (OperationCanceledException) when (command.IsCanceled && _token.IsCancellationRequested) { }
            catch (Exception error) { failures.Add(error); }
        }
        Task[] preparations;
        lock (_gate) preparations = _detailsPreparations.ToArray();
        foreach (var preparation in preparations)
            try { await preparation.ConfigureAwait(false); }
            catch (OperationCanceledException) when (preparation.IsCanceled && _token.IsCancellationRequested) { }
            catch (Exception error) { AddActualCauses(failures, preparation, error); }
        // A command acquired before retirement may have produced an owner late.
        BeginDetailsRetirement(failures);
        BeginBuilderRetirement(failures);
        BeginTaskViewRetirement(failures);
        await BeginOrganisationRetirementAsync(failures).ConfigureAwait(false);
        await JoinDetailsRetirementAsync(failures).ConfigureAwait(false);
        await JoinBuilderRetirementAsync(failures).ConfigureAwait(false);
        await JoinTaskViewRetirementAsync(failures).ConfigureAwait(false);
        await OnUiAsync(async () =>
        {
            foreach (var organisation in _ownedOrganisations.ToArray())
                try { await organisation.CloseAndDrainAsync(); _ownedOrganisations.Remove(organisation); }
                catch (Exception error) { failures.Add(error); }
            if (_retainedTeamRoute is { } retainedTeam)
                retainedTeam.Navigation.Changed -= OnTeamNavigationChanged;
            foreach (var teamChat in _ownedTeamChats.ToArray())
                try { await teamChat.CloseAndDrainAsync(); _ownedTeamChats.Remove(teamChat); }
                catch (Exception error) { failures.Add(error); }
#if !ANDROID
            try { await RetireAssistantPresentationOnUiAsync(restorePriorChat: false); }
            catch (Exception error) { failures.Add(error); }
#endif
            foreach (var chat in _ownedChats.ToArray())
            {
                #if !ANDROID
                UnwireChatAssistants(chat);
                #endif
                UnobserveConversationRoute(chat);
                try
                {
                    await chat.DisposeAsync();
                    RememberRetiredDraft(chat);
                    _ownedChats.Remove(chat);
                }
                catch (Exception error) { failures.Add(error); }
            }
            if (_spacesPage is not null && _stateChangedHandlerSpaces is not null)
                _spacesPage.Controller.StateChanged -= _stateChangedHandlerSpaces;
            foreach (var builder in _ownedBuilders.ToArray())
                try { await builder.DisposeAsync(); if (failures.Count == 0) lock (_gate) { _ownedBuilders.Remove(builder); _builderCloses.Remove(builder); } }
                catch (Exception error) { failures.Add(error); }
            if (failures.Count == 0) lock (_gate) { _buildersBySpace.Clear(); }
            if (_studyPage is not null)
                try { await _studyPage.CloseAsync(); }
                catch (Exception error) { failures.Add(error); }
            if (_spacesPage is IAsyncDisposable spacesDisposable)
                try { await spacesDisposable.DisposeAsync(); }
                catch (Exception error) { failures.Add(error); }
            if (_unavailableConversationHost is { } unavailableHost)
                try { await unavailableHost.CloseOriginalAsync(); _unavailableConversationHost = null; }
                catch (Exception error) { failures.Add(error); }
            lock (_gate) { _chatPage = null; _publishedChatRoute = null; _publishedDetailsRoute = null; _publishedBuilderRoute = null; }
            _chatsBySpace.Clear();
            _spacesPage = null;
            // Only a clean retirement may drop the root to an empty tab. A failed retirement
            // presents the SAME canonical CUI failure surface the rest of the shell uses: the
            // disposed Chat/Spaces controls are never republished as live, the retirement never
            // becomes clean, and every retained cause stays in the thrown aggregate.
            if (RequiresFailedRetirementPresentation(failures))
                await PresentFailedRetirementAsync(failures);
            else
                SetRootContent(null);
            _page = null;
        }).ConfigureAwait(false);
        _commandSerial.Dispose();
        _lifetime.Dispose();
        if (failures.Count > 0)
            throw new AggregateException("The original Spaces work did not retire cleanly.", failures);
    }

    /// <summary>A clean retirement may drop to an empty tab; a failed retirement must keep a
    /// canonical, owned CUI failure presentation so the tab never silently becomes clean.
    /// Exposed for the bounded retirement-decision test.</summary>
    internal static bool RequiresFailedRetirementPresentation(IReadOnlyList<Exception> failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        return failures.Count > 0;
    }

    /// <summary>Presents the canonical CUI unavailable scene for a failed Spaces retirement.
    /// The host owns the scene loader/action/cleanup lifetime and the canonical presentation
    /// binds the accessible user-facing text. The exact <see cref="Exception"/> objects stay in
    /// the caller's aggregate; only their message text is surfaced here. If even that canonical
    /// presentation cannot settle, the exact cause is retained and the tab drops to empty —
    /// it never republishes the disposed views and never becomes a clean retirement.</summary>
    private async Task PresentFailedRetirementAsync(List<Exception> failures)
    {
        Dispatcher.UIThread.VerifyAccess();
        var host = new CuiSceneHost();
        _retiredDiagnosticHost = host;
        try
        {
            await host.ShowAsync(BuildFailedRetirementScene(failures)).ConfigureAwait(true);
        }
        catch (Exception error)
        {
            failures.Add(error);
            SetRootContent(null);
            return;
        }
        SetRootContent(host);
    }

    /// <summary>Builds the canonical CUI failure scene for a failed Spaces retirement. Exposed
    /// so the bounded test can assert the exact accessible text and the non-ready readiness
    /// handshake without constructing the heavy native page.</summary>
    internal static CuiNativeScene BuildFailedRetirementScene(IReadOnlyList<Exception> failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        if (failures.Count == 0)
            throw new ArgumentException("A failed retirement presentation requires at least one retained cause.", nameof(failures));
        var detail = string.Join(
            Environment.NewLine + Environment.NewLine,
            failures.Select(error => error.Message));
        var message = "This Spaces tab did not retire cleanly. The original view is no longer live; "
            + "the retained failure is kept here for diagnosis."
            + Environment.NewLine + Environment.NewLine + detail;
        return new CuiNativeScene("spaces.retirement", "Spaces", "Spaces",
            FailedRetirementDocument, UnavailableSceneBindings.Instance, UnavailableSceneBindings.Instance,
            new FailedRetirementReadiness(message));
    }

    private static readonly CuiDocument FailedRetirementDocument = new CuiRichParser().Parse(
        "<Cui><Container Type=\"Vertical Stack\"><Text id=\"spaces-retirement\" text=\"Spaces retirement\" /></Container></Cui>");

    /// <summary>The canonical host substitutes its own accessible availability text for any
    /// non-ready scene, so this supplies only the typed readiness handshake.</summary>
    private sealed class FailedRetirementReadiness(string message) : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) =>
            new(new CuiSceneAvailability(CuiSceneAvailabilityState.Unavailable, "spaces-retirement-failed", message));
    }

    /// <summary>Bindings/dispatch for an unavailable canonical scene. The canonical host never
    /// consults them for a non-ready scene, and this diagnostic admits no actions.</summary>
    private sealed class UnavailableSceneBindings : ICuiBindingContext, ICuiActionDispatcher
    {
        internal static UnavailableSceneBindings Instance { get; } = new();
        public bool TryGetValue(string path, out object? value) { value = null; return false; }
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new InvalidOperationException("An unavailable scene admits no actions."));
    }

    private void OnSpacesStateChanged(SpacesHomeViewState state)
    {
        // Controller reads may settle on a pool thread. UI subscribers inspect the retained
        // workspace, so retain the actual dispatcher operation with this session's commands.
        // Close joins it; a superseded projection cannot publish a stale selection afterwards.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            lock (_gate)
            {
                if (_closing || !_published) return;
                _commands.RemoveAll(task => task.IsCompletedSuccessfully);
                _commands.Add(Dispatcher.UIThread.InvokeAsync(() => OnSpacesStateChanged(state)).GetTask());
            }
            return;
        }
        bool selectionChanged;
        lock (_gate)
        {
            if (_closing || !_published || !ReferenceEquals(_spacesPage?.Controller.State, state)) return;
            UpdateAddress(state.Selection?.Id);
            // A new snapshot of the same Space still changes the history authority context.
            // Presentation-only states retain the exact selection and need no store reads.
            selectionChanged = _sidebarSelectionObservationStarted &&
                !ReferenceEquals(_observedSidebarSelection, state.Selection);
            if (selectionChanged)
            {
                _previousSidebarSelection = _observedSidebarSelection;
                _observedSidebarSelection = state.Selection;
            }
        }
        PublishStateChanged();
        if (selectionChanged) ObserveSpacesSelectionChange();
    }

    private void UpdateAddress(Guid? selectedSpaceId)
    {
        lock (_gate)
        {
            if (_publishedTeamRoute is { } team && ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, team.Page))
                _address = TeamConversationAddress(team.Space.Id, team.PublishedConversationId);
            else if (_publishedOrganisationRoute is { } organisation)
                _address = organisation.Address;
#if !ANDROID
            else if (_publishedAssistantRoute is { } assistant)
                _address = assistant.Address;
#endif
            else if (_publishedAtlasRoute is { } atlas && ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, atlas.Page))
                _address = atlas.Address;
            else if (_publishedDetailsRoute is { } details)
                _address = details.Address;
            // A published editor owns the tab address. Without this the address fell back to the
            // selected-Space form whenever a later state change re-projected it, so the address bar
            // no longer identified the Space surface actually presented.
            else if (_publishedBuilderRoute is { } builder)
                _address = builder.Address;
            else if (_publishedResearchRoute is { } research &&
                ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, research.Page))
                _address = research.Address;
            else if (_publishedShoppingRoute is { } shopping &&
                ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, shopping.Page))
                _address = shopping.Address;
            else if (_publishedChatRoute is { } chat)
                _address = chat.Address;
            else if (_publishedTaskRoute is { } task && ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, task.Page))
                _address = task.Address;
            else if (selectedSpaceId is { } id && id != Guid.Empty)
                _address = AppContentAddress.Parse($"9to1://spaces/selected/{id:D}");
            else
                _address = AppContentAddress.Parse("9to1://spaces");
        }
    }

    // All callers hold _gate and retain the actual UI dispatcher. The native
    // setter must succeed before its current page/address projection is published.
    private void PublishChatPage(NewChatPage chat)
    {
        Dispatcher.UIThread.VerifyAccess();
        // The conversation is mounted inside the authored Spaces workspace region so the
        // icon-only Spaces rail and the conversation's own chat/history sidebar remain visible
        // together. Only when no Spaces Home region exists does Chat take the whole tab.
        var home = _spacesPage;
        if (home is not null && home.TryMountSpaceWorkspace(chat))
            SetRootContent(home);
        else
        {
            // The authored workspace may still hold this same page from an earlier in-place
            // mount. Detach it before taking the whole tab, otherwise one control would have
            // two native parents and the actual publication would fail.
            home?.ClearSpaceWorkspace(chat);
            SetRootContent(chat);
        }
        _publishedDetailsRoute = null;
#if !ANDROID
        _publishedAssistantRoute = null;
#endif
        _publishedAtlasRoute = null;
        _publishedTaskRoute = null;
        _publishedResearchRoute = null;
        _publishedShoppingRoute = null;
        _routeEpoch++;
        chat.RetireSessionActionOverride();
        if (_historyOriginalActor is { } actor)
        {
            if (_services.GetService<HomeModelOutcomes>() is { } outcomes)
                chat.BindOutcomes(outcomes, actor, _request.TabId);
            chat.ProfileContexts = new DesktopCloudModels(_services, actor.ProfileId);
            chat.BindContentWidth(_services.GetService<ConversationLayoutService>()?.For(actor));
            if (_services.GetService<ConversationLayoutService>() is { } presentation)
            {
                chat.BindDiagnostics(presentation.DiagnosticsFor(actor));
                chat.BindAppSuggestions(app => presentation.CanSuggest(actor, app));
            }
        }
        _chatPage = chat;
        if (home?.Controller.State.Selection?.Id == SpaceRegistry.ChatSpaceId)
            chat.BindConversationModeSwitcher(ChatConversationMode.SingleModel,
                mode => SwitchModeFromOrdinaryChatAsync(chat, mode));
        else
            chat.ClearConversationModeSwitcher();
        _publishedChatRoute = new(chat, ConversationAddress(chat));
        _address = _publishedChatRoute.Address;
        // Close the presentation-only manager only after the successful setter AND
        // current chat/route projection. StateChanged observers must see that same tuple.
        // This synchronous callback has no await between the current mount and notification.
        if (home is not null && ReferenceEquals(_root.Content, home) &&
            ReferenceEquals(home.SpaceWorkspaceContent, chat))
            home.NotifyNavigationPublished();
    }

    /// <summary>Detaches a Space workspace that failed or was retired without replacement and
    /// restores the selected Space summary with its own address. Root still owns the detached
    /// page's actual close; this only removes it from the live presentation.</summary>
    private void ClearMountedWorkspaceLocked()
    {
        Dispatcher.UIThread.VerifyAccess();
        var home = _spacesPage;
        if (home is not null) home.ClearSpaceWorkspace();
        DeactivatePublishedOrganisation();
        DeactivatePublishedTeamNavigation();
        _publishedChatRoute = null;
        _publishedAtlasRoute = null;
        _publishedTaskRoute = null;
        _publishedResearchRoute = null;
        _publishedShoppingRoute = null;
        _routeEpoch++;
        UpdateAddress(home?.Controller.State.Selection?.Id);
    }

    private static bool TryParseSelectedSpace(AppContentAddress address, out Guid selectedSpaceId)
    {
        selectedSpaceId = Guid.Empty;
        if (address.ResourceSegments.Count < 2 || !string.Equals(address.ResourceSegments[0], "selected", StringComparison.Ordinal))
            return false;
        return Guid.TryParseExact(address.ResourceSegments[1], "D", out selectedSpaceId) && selectedSpaceId != Guid.Empty;
    }

    private void DemandAlive()
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        _token.ThrowIfCancellationRequested();
    }

    private void PublishStateChanged() => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
    {
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    });

    private void SetRootContent(Control? content)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_publishedOrganisationRoute is { } organisation &&
            (!ReferenceEquals(content, _spacesPage) || !ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, organisation.Page)))
            DeactivatePublishedOrganisation();
        // The close cohort can temporarily show an existing editor's decision surface
        // and then restore the original Team view. Do not retire that retained mount.
        if (_activeDetailsPreparation is null && _publishedTeamRoute is { } team &&
            (!ReferenceEquals(content, _spacesPage) || !ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, team.Page)))
            DeactivatePublishedTeamNavigation();
        CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
        {
            _root.Content = content;
            return true;
        });
    }

    private void DemandExternalJoin()
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        if (ExecutingCommand.Value is { } execution && ReferenceEquals(execution.Owner, this) &&
            Volatile.Read(ref execution.Active) && execution.Original is { IsCompleted: false })
            throw new InvalidOperationException("An active Spaces command cannot join its own retirement.");
        Haven.Desktop.Views.Pages.Tasks.SpaceTaskWidgetPage[] taskViews;
        lock (_gate) taskViews = _ownedTaskViews.ToArray();
        foreach (var page in taskViews) page.DemandExternalOriginalRetirementJoin();
    }

    private Task ExecuteCommandAsync(SpacesAction action, CancellationToken caller)
    {
        lock (_gate)
        {
            DemandAlive();
            caller.ThrowIfCancellationRequested();
            if (_activeDetailsPreparation is not null)
                throw new InvalidOperationException("Abort the exact Spaces close preparation before navigating.");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var execution = new CommandExecution(this);
            var actual = ExecuteCommandDriverAsync(start.Task, action, caller, execution);
            execution.Original = actual;
            _commands.Add(actual);
            start.SetResult();
            return actual;
        }
    }

    private async Task ExecuteCommandDriverAsync(Task start, SpacesAction action, CancellationToken caller, CommandExecution execution)
    {
        await start.ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        await _commandSerial.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await OnUiAsync(async () =>
            {
                var previous = ExecutingCommand.Value;
                ExecutingCommand.Value = execution; Volatile.Write(ref execution.Active, true);
                try
                {
#if !ANDROID
                    await RetireAssistantPresentationOnUiAsync();
#endif
                    if (_studyPage?.HasDraft == true) { ReportWorkspaceActionRefusal("Save or clear the Study draft before leaving this view."); return; }
                    try
                    {
                        await PrepareMountedTeamDepartureAsync(linked.Token);
                        await ExecuteActionOnUiAsync(action, linked.Token);
                    }
                    catch (SpacesWorkspaceActionRefusal refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
                    catch (ConversationDraftConflictException refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
                    catch (SpacesHistoryAuthorityRefusal refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
                }
                finally { ExecutingCommand.Value = previous; }
            }).ConfigureAwait(false);
        }
        finally { Volatile.Write(ref execution.Active, false); _commandSerial.Release(); }
    }

    private async Task ExecuteChatOnUiAsync(SpacesAction action, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        DemandAlive();
        // Every canonical Space type is a conversation Space: Study, Tasks, Translate, Research,
        // Shopping and Assistants are Space types, not separate apps. The Haven tab therefore
        // opens a conversation scoped to the selected Space for any registered destination.
        var spaceId = action.Context.Scope.RegisteredSpaceId;
        if (spaceId is not { } registeredSpaceId || registeredSpaceId == Guid.Empty)
            throw new InvalidOperationException("The Space action has no registered Space to scope its conversation.");
        var key = registeredSpaceId;
        // Rail navigation restores this session's last eligible workspace. Only the
        // separate New Chat command deliberately replaces it with another conversation.
        var actualSpace = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(registeredSpaceId, token)
            ?? throw new SpacesWorkspaceActionRefusal("The selected Space is unavailable.");
        if (actualSpace.IsArchived) throw new SpacesWorkspaceActionRefusal("The selected Space is archived.");
        if (registeredSpaceId == SpaceRegistry.StudySpaceId)
        {
            var currentChat = _chatPage;
            if (currentChat is not null) await currentChat.PrepareWorkspaceNavigationAsync();
            if (!ReferenceEquals(currentChat, _chatPage)) throw new SpacesWorkspaceActionRefusal("The current chat changed while saving its draft.");
            await OpenStudyWorkspaceAsync(Haven.Desktop.Views.Pages.Study.StudyWorkspaceRoute.Overview, null, token);
            return;
        }
        if (registeredSpaceId == SpaceRegistry.ResearchSpaceId)
        {
            await OpenResearchWorkspaceAsync("plan", null, null, token);
            return;
        }
        if (registeredSpaceId == SpaceRegistry.ShoppingSpaceId)
        {
            await OpenShoppingWorkspaceAsync("candidates", token);
            return;
        }
        if (await TryRestoreRetainedSpaceChatAsync(actualSpace, token)) return;
        var page = await CreateFreshSpaceChatAsync(actualSpace, token);
        _ownedChats.Add(page);
        var published = false;
        try
        {
            token.ThrowIfCancellationRequested();
            DemandAlive();
            if (actualSpace.Kind == SpaceKind.Tasks)
            {
                page.ConfigureTaskMode();
                await page.AssignSpaceAsync(registeredSpaceId);
            }
#if !ANDROID
            await RetireAssistantPresentationOnUiAsync();
#endif
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                DemandAlive();
                page.SetDraft(string.Empty);
                PublishChatPage(page);
                _chatsBySpace[key] = page;
                ObserveConversationRoute(page);
                published = true;
            }
            PublishStateChanged();
            await RefreshSpacesConversationsAsync(token);
        }
        finally
        {
            if (!published)
            {
#if !ANDROID
                UnwireChatAssistants(page);
#endif
                await page.DisposeAsync();
                _ownedChats.Remove(page);
            }
        }
    }

    private async Task<bool> TryRestoreRetainedSpaceChatAsync(SpaceDefinition space, CancellationToken token,
        NewChatPage? requested = null, Func<bool>? activityCurrent = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        var cacheKey = space.Id;
        var page = requested;
        if (page is null && !_chatsBySpace.TryGetValue(cacheKey, out page))
        {
            // Legacy saved general chats have no SpaceId, but remain the same Chat workspace.
            if (space.Id != SpaceRegistry.ChatSpaceId || !_chatsBySpace.TryGetValue(Guid.Empty, out page)) return false;
            cacheKey = Guid.Empty;
        }
        var conversation = page.CurrentConversation;
        bool BelongsToSpace(Conversation row) => !row.IsArchived &&
            (row.SpaceId == space.Id || space.Id == SpaceRegistry.ChatSpaceId && row.SpaceId is null) &&
            (row.Mode == HavenMode.Tasks && row.Kind == ConversationKind.Task && row.SpaceId == space.Id ||
                space.Kind != SpaceKind.Tasks && row.Mode == HavenMode.Chat && row.Kind == ConversationKind.Chat);
        bool IsRetainedPageCurrent() => conversation.Id != Guid.Empty && _ownedChats.Contains(page) && page.CanRestoreWorkspace &&
            (requested is not null ? ReferenceEquals(requested, page) && activityCurrent?.Invoke() == true :
                _chatsBySpace.TryGetValue(cacheKey, out var retained) && ReferenceEquals(retained, page)) &&
            page.ConversationId == conversation.Id && page.CurrentConversation.SpaceId == conversation.SpaceId &&
            page.CurrentConversation.IsTemporary == conversation.IsTemporary && BelongsToSpace(page.CurrentConversation);
        var homePage = _spacesPage;
        var selection = homePage?.Controller.State.Selection;
        var outgoing = _chatPage;
        var epoch = _routeEpoch;
        void DemandNavigationCurrent()
        {
            token.ThrowIfCancellationRequested(); DemandAlive();
            if (!IsPublicationCurrent || !ReferenceEquals(_spacesPage, homePage) || selection?.Id != space.Id ||
                !ReferenceEquals(homePage?.Controller.State.Selection, selection) || _routeEpoch != epoch ||
                !ReferenceEquals(_chatPage, outgoing))
                throw new SpacesWorkspaceActionRefusal("The selected workspace changed before it could be restored.");
        }
        var conversations = _services.GetRequiredService<IConversationRepository>();
        async Task<bool> IsStoredTargetEligibleAsync()
        {
            // Unsaved and Temporary work belongs to this retained page; no database row is
            // fabricated, and ordinary navigation must not turn it into a different draft.
            if (!page.HasSavedConversationRoute) return true;
            var row = await conversations.GetAsync(conversation.Id, token);
            DemandNavigationCurrent();
            return row is not null && row.Id == conversation.Id && !row.IsTemporary &&
                row.SpaceId == conversation.SpaceId && BelongsToSpace(row);
        }
        try
        {
            DemandNavigationCurrent();
            var authority = await ReadHistoryHomeAuthorityAsync(token);
            DemandNavigationCurrent();
            var eligible = IsRetainedPageCurrent() && await IsStoredTargetEligibleAsync();
            if (eligible && outgoing is not null && !ReferenceEquals(outgoing, page))
                await outgoing.PrepareWorkspaceNavigationAsync();
            DemandNavigationCurrent();
            var currentSpace = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(space.Id, token);
            DemandNavigationCurrent();
            if (currentSpace is null || currentSpace.IsArchived || currentSpace.Revision != space.Revision)
                throw new SpacesWorkspaceActionRefusal("The selected Space changed before its workspace could be restored.");
            eligible = eligible && IsRetainedPageCurrent() && await IsStoredTargetEligibleAsync();
            var finalAuthority = await ReadHistoryHomeAuthorityAsync(token);
            Dispatcher.UIThread.VerifyAccess();
            DemandNavigationCurrent();
            if (finalAuthority != authority)
                throw new SpacesHistoryAuthorityRefusal("Home authority changed before restoring the workspace.");
            if (!eligible || !IsRetainedPageCurrent()) return false;
            lock (_gate)
            {
                DemandNavigationCurrent();
                var home = _services.GetRequiredService<HomeNativeWindowsComposition>();
                DemandHistoryServicesCurrent(home);
                if (home.Runtime.Current.Revision != authority.ServicesRevision)
                    throw new SpacesHistoryAuthorityRefusal("Home services changed before restoring the workspace.");
                PublishChatPage(page);
                _chatsBySpace[space.Id] = page;
                ObserveConversationRoute(page);
            }
            PublishStateChanged();
            await RefreshSpacesConversationsAsync(token);
            return true;
        }
        catch (SpacesHistoryAuthorityRefusal denial)
        {
            _spacesPage?.RefuseConversationHistoryAccess();
            throw new SpacesWorkspaceActionRefusal(denial.Message);
        }
    }

    private sealed class HavenSpacesActionHost(SpacesBrowseAppContentSession owner) : ISpacesActionHost, ISpacesActionSupport
    {
        public bool SupportsAction(SpacesActionKind action) => action is SpacesActionKind.Open or SpacesActionKind.EditDetails;
        public Task ExecuteAsync(SpacesAction action, CancellationToken cancellationToken = default) =>
            owner.ExecuteCommandAsync(action, cancellationToken);
    }

    private sealed record HistoryHomeAuthority(AuthenticatedResourceActor Actor, long ServicesRevision);
    private sealed class OriginalHistoryRows(SpacesBrowseAppContentSession owner, HistoryHomeAuthority authority,
        SpacesHomeSelection selection, long routeEpoch, IReadOnlyList<SpacesHomeConversationRow> rows)
        : IReadOnlyList<SpacesHomeConversationRow>
    {
        internal SpacesBrowseAppContentSession Owner => owner;
        internal HistoryHomeAuthority Authority => authority;
        internal SpacesHomeSelection Selection => selection;
        internal long RouteEpoch => routeEpoch;
        public int Count => rows.Count;
        public SpacesHomeConversationRow this[int index] => rows[index];
        public IEnumerator<SpacesHomeConversationRow> GetEnumerator() => rows.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private void DemandHistoryServicesCurrent(HomeNativeWindowsComposition home)
    {
        if (_request.Privacy != BrowserTabPrivacy.Standard)
            throw new SpacesHistoryAuthorityRefusal("Space history requires the authenticated standard profile.");
        foreach (var required in new[] { "home.core", "home.state", "permissions.trust" })
        {
            var service = home.Runtime.Current.Services.SingleOrDefault(item => item.ServiceId == required);
            if (service is null || !service.IsAvailable || service.State != HomeServiceLifecycleState.Ready)
                throw new SpacesHistoryAuthorityRefusal("A required Home service is unavailable for Space history.");
        }
    }

    // The authenticated options owner rechecks the exact branch on both
    // Single and Team surfaces before handing this navigation to the host.
    private ChatOptionsLinks? OptionsLinks(Control owner) => _hostQueueNavigation is null ||
        _services.GetService<IChatCompactionPolicyReader>() is null ? null : new((destination, chat, settlement) =>
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsPublicationCurrent || _spacesPage?.Controller.State.Selection?.Id != SpaceRegistry.ChatSpaceId ||
                chat == Guid.Empty) return false;
            var address = destination switch
            {
                ChatOptionsDestination.Compaction => global::Haven.Desktop.Views.Pages.Home.HomeSettingsCatalog.CompactionAddress(chat),
                ChatOptionsDestination.Permissions => AppContentAddress.Parse("browse://home/settings/settings-permissions"),
                _ => throw new ArgumentOutOfRangeException(nameof(destination))
            };
            return _hostQueueNavigation(new BrowseNavigationIntent(_request.TabId, address, OpenInNewTab: true), settlement);
        }, (chat, token) => _services.GetRequiredService<ChatSessionService>()
            .ReadCompactionPolicyAsync(chat, _request.ProfileId, token),
            OperatingSystem.IsLinux() && _services.GetService<PlatformToolRuntime>() is not null
                ? InspectRegisterAsync : null,
        settlement =>
        {
            // Only queue the registered workspace in a new tab. No prompt,
            // conversation ID or capture permission crosses this boundary.
            Dispatcher.UIThread.VerifyAccess();
            if (!IsPublicationCurrent || OriginalClose is not null || _request.Privacy != BrowserTabPrivacy.Standard ||
                _historyOriginalActor?.ProfileId != _request.ProfileId ||
                _spacesPage?.Controller.State.Selection?.Id != SpaceRegistry.ChatSpaceId ||
                !ReferenceEquals(_spacesPage.SpaceWorkspaceContent, owner) ||
                !(ReferenceEquals(_publishedChatRoute?.Page, owner) || ReferenceEquals(_publishedTeamRoute?.Page, owner)))
                return false;
            return _hostQueueNavigation(new(_request.TabId, AppContentAddress.Parse("9to1://vision"),
                OpenInNewTab: true), settlement);
        });

    private async Task<ChatToolRegisterPreview> InspectRegisterAsync(Conversation chat, ModelDescriptor model,
        ChatActionMode mode, ConversationApprovalSnapshot policy, CancellationToken caller)
    {
        if (_historyOriginalActor is not { } actor || !IsPublicationCurrent ||
            actor.ProfileId != _request.ProfileId || _spacesPage?.Controller.State.Selection?.Id != chat.SpaceId)
            return ChatToolRegisterPreview.Unavailable("Reopen this chat with the active profile.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        void Acquire(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { body(); return true; });
        var source = _services.GetRequiredService<OriginalSpaceRequestPolicySource>();
        var result = await source.ReadToolRegisterAsync(chat, actor, model, mode, policy, Acquire, stop.Token);
        return IsPublicationCurrent && _historyOriginalActor == actor &&
            _spacesPage?.Controller.State.Selection?.Id == chat.SpaceId ? result :
            ChatToolRegisterPreview.Unavailable("The active Space changed. Reopen the register.");
    }

    private HavenOS.Apps.Spaces.Chat.ChatBranchOptionsOwner CreateOptionsOwner(
        Func<HavenOS.Apps.Spaces.Chat.ChatBranchOptions, bool> originalPage)
    {
        var actor = _historyOriginalActor ?? throw new SpacesHistoryAuthorityRefusal("Reopen the original Spaces profile.");
        return new(_services.GetRequiredService<IConversationRepository>(), actor, (target, token) => OnUiAsync(async () =>
        {
            bool Current() => CanUseModelControls(actor) && originalPage(target);
            if (!Current()) throw new ConversationComposerOptionsConflictException();
            var epoch = _routeEpoch;
            var authority = await ReadHistoryHomeAuthorityAsync(token);
            if (!Current() || epoch != _routeEpoch || authority.Actor != actor)
                throw new ConversationComposerOptionsConflictException();
            return authority.Actor;
        }));
    }

    private async Task<HistoryHomeAuthority> ReadHistoryHomeAuthorityAsync(CancellationToken token)
    {
        var actor = _historyOriginalActor
            ?? throw new SpacesHistoryAuthorityRefusal("The original admitted history actor is unavailable.");
        if (!string.Equals(actor.ProfileId, _request.ProfileId, StringComparison.Ordinal))
            throw new SpacesHistoryAuthorityRefusal("Space history belongs to a different authenticated profile.");
        var home = _services.GetRequiredService<HomeNativeWindowsComposition>();
        if (home.OriginalStartTask is { } started) await started;
        DemandHistoryServicesCurrent(home);
        // Read SAME canonical Home state and use the existing explicit actor predicate.
        // Do not catch Home/principal/store OS-access exceptions: only an actual FALSE
        // observation is an expected authority refusal. No recursive store lease is held.
        var read = await home.StateStore.ReadAsync(token);
        var state = read.State;
        if (!read.IsSuccess || state is null)
            throw new InvalidDataException("The canonical Home profile state is unavailable; preserve it for recovery.");
        if (!await home.Profiles.CheckAsync(state, actor, HomeStateCommitPhase.Publication, token))
            throw new SpacesHistoryAuthorityRefusal("The authenticated Home actor changed during history access.");
        DemandHistoryServicesCurrent(home);
        token.ThrowIfCancellationRequested(); DemandAlive();
        return new(actor, home.Runtime.Current.Revision);
    }

    private async Task PublishOriginalConversationRowsAsync(IReadOnlyList<SpacesHomeConversationRow> rows,
        Action<bool> commit, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (rows is not OriginalHistoryRows original || !ReferenceEquals(original.Owner, this))
            throw new InvalidOperationException("The SAME original history batch is required for publication.");
        HistoryHomeAuthority current;
        try { current = await ReadHistoryHomeAuthorityAsync(token); }
        catch (SpacesHistoryAuthorityRefusal) { commit(false); return; }
        Dispatcher.UIThread.VerifyAccess();
        // Comparison and the supplied original UI commit are synchronous in this continuation.
        // No dispatcher hop/await may be inserted between this decision and the cache publication.
        var allowed = current == original.Authority && IsPublicationCurrent &&
            ReferenceEquals(_spacesPage?.Controller.State.Selection, original.Selection) &&
            _routeEpoch == original.RouteEpoch;
        var home = _services.GetRequiredService<HomeNativeWindowsComposition>();
        try { DemandHistoryServicesCurrent(home); }
        catch (SpacesHistoryAuthorityRefusal) { allowed = false; }
        commit(allowed && home.Runtime.Current.Revision == original.Authority.ServicesRevision);
    }

    /// <summary>Reads the selected Space's real recent conversations for the contextual sidebar.
    /// A store without Space membership queries truthfully contributes no rows; any other failure
    /// is reported to the caller rather than being presented as an empty history.</summary>
    private async Task<IReadOnlyList<SpacesHomeConversationRow>> ReadSpaceConversationsAsync(Guid spaceId, CancellationToken token)
    {
        var selection = _spacesPage?.Controller.State.Selection;
        var epoch = _routeEpoch;
        var authority = await ReadHistoryHomeAuthorityAsync(token).ConfigureAwait(false);
        if (!IsPublicationCurrent || selection?.Id != spaceId ||
            !ReferenceEquals(_spacesPage?.Controller.State.Selection, selection) || _routeEpoch != epoch)
            throw new SpacesHistoryAuthorityRefusal("The selected history context changed before reading.");
        var team = ActiveTeamNavigation(spaceId);
        IReadOnlyList<Conversation> rows;
        try
        {
            rows = team is null
                ? await _services.GetRequiredService<IConversationRepository>()
                    .GetBySpaceAsync(spaceId, 20, token).ConfigureAwait(false)
                : await team.Navigation.ReadRecentAsync(token).ConfigureAwait(false);
        }
        catch (NotSupportedException) when (team is null) { rows = []; }
        if (team is not null && !ReferenceEquals(ActiveTeamNavigation(spaceId), team))
            throw new SpacesHistoryAuthorityRefusal("The Team history owner changed during the read.");
        Guid? current;
        lock (_gate) current = team?.Navigation.Observe().ConversationId ?? _publishedChatRoute?.Page.CurrentConversation.Id;
        var projection = ProjectHistory(rows.Where(row =>
            team is null ? row.SpaceId == spaceId && !row.IsArchived && !row.IsTemporary
                : IsTeamHistoryMember(row, spaceId)), current);
        return new OriginalHistoryRows(this, authority, selection!, epoch, projection);
    }

    // Duplicate titles are common for chat drafts. Disambiguate only those
    // already present in this authorised result, using existing timestamps.
    // Do not load, preview, rename or search any draft content to do so.
    private static SpacesHomeConversationRow[] ProjectHistory(IEnumerable<Conversation> source, Guid? current)
    {
        var rows = source.Select(row => (row.Id, Title: string.IsNullOrWhiteSpace(row.Title)
            ? "Untitled conversation" : row.Title, Time: row.UpdatedAt.LocalDateTime)).ToArray();
        var byTitle = rows.ToLookup(row => row.Title.Trim(), StringComparer.CurrentCultureIgnoreCase);
        var today = DateTime.Today;
        return rows.Select(row =>
        {
            var peers = byTitle[row.Title.Trim()];
            var detail = "";
            if (peers.Count() > 1)
            {
                var sameDay = peers.Where(peer => peer.Time.Date == row.Time.Date).ToArray();
                var format = row.Time.Date == today ? "HH:mm" : row.Time.Year != today.Year
                    ? "d MMM yy" : sameDay.Length > 1 ? "d MMM HH:mm" : "d MMM";
                if (row.Time.Date == today && sameDay.Any(peer => peer.Id != row.Id && peer.Time.Hour == row.Time.Hour &&
                    peer.Time.Minute == row.Time.Minute)) format += ":ss";
                detail = row.Time.ToString(format);
                var ties = sameDay.Where(peer => peer.Time.ToString(format) == detail).OrderBy(peer => peer.Time)
                    .ThenBy(peer => peer.Id).ToArray();
                if (ties.Length > 1) detail += $" · {Array.FindIndex(ties, peer => peer.Id == row.Id) + 1}";
            }
            return new SpacesHomeConversationRow(row.Id, row.Title, row.Time.ToString("d MMM yyyy HH:mm:ss"),
                row.Id == current) { Detail = detail };
        }).ToArray();
    }

    /// <summary>Searches the SAME current Space's canonical saved titles. No recent-list filtering,
    /// cross-Space search, conversation transition or provider invocation is performed.</summary>
    private async Task<IReadOnlyList<SpacesHomeConversationRow>> FindSpaceConversationTitlesAsync(
        Guid spaceId, string query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DemandAlive();
        var selection = _spacesPage?.Controller.State.Selection;
        if (!IsPublicationCurrent || selection?.Id != spaceId)
            throw new SpacesHistoryAuthorityRefusal("The selected Space changed before chat history search.");
        var epoch = _routeEpoch;
        var authority = await ReadHistoryHomeAuthorityAsync(token).ConfigureAwait(false);
        if (!ReferenceEquals(_spacesPage?.Controller.State.Selection, selection) || _routeEpoch != epoch)
            throw new SpacesHistoryAuthorityRefusal("The selected history context changed before search.");
        var registry = _services.GetRequiredService<SpaceRegistry>();
        var originalSpace = await registry.ReadExistingAsync(spaceId, token).ConfigureAwait(false);
        if (originalSpace is null || originalSpace.IsArchived)
            throw new SpacesHistoryAuthorityRefusal("The selected Space is unavailable.");
        var repository = _services.GetRequiredService<IConversationRepository>();
        if (repository is not ISpaceConversationSearch search)
            throw new NotSupportedException("This conversation store does not support saved-title search.");
        if (await ReadHistoryHomeAuthorityAsync(token).ConfigureAwait(false) != authority ||
            !ReferenceEquals(_spacesPage?.Controller.State.Selection, selection) || _routeEpoch != epoch)
            throw new SpacesHistoryAuthorityRefusal("Home or Space authority changed before the title query.");
        var team = ActiveTeamNavigation(spaceId);
        IReadOnlyList<Conversation> matches = await search.FindSavedTitlesBySpaceAsync(spaceId, query, 50, token).ConfigureAwait(false);
        if (team is not null)
        {
            // The old inner search filtered the backend's recent 24, including
            // compatible unassigned general chats. Preserve them alongside the
            // outer saved-title search, without changing their saved Space IDs.
            var recent = await team.Navigation.ReadRecentAsync(token).ConfigureAwait(false);
            matches = recent.Where(row => row.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Concat(matches).DistinctBy(row => row.Id).OrderByDescending(row => row.UpdatedAt).Take(50).ToArray();
        }
        if (await ReadHistoryHomeAuthorityAsync(token).ConfigureAwait(false) != authority ||
            team is not null && !ReferenceEquals(ActiveTeamNavigation(spaceId), team))
            throw new SpacesHistoryAuthorityRefusal("Home authority changed during chat history search.");
        var currentRows = new List<Conversation>();
        foreach (var match in matches.Take(50).DistinctBy(row => row.Id))
        {
            // Membership/title may have changed during the query. Read the maintained row again
            // before exposing its metadata; opening still uses the existing typed route validation.
            var current = await repository.GetAsync(match.Id, token).ConfigureAwait(false);
            if (current is { IsArchived: false, IsTemporary: false } &&
                (team is null ? current.SpaceId == spaceId : IsTeamHistoryMember(current, spaceId)) &&
                current.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                currentRows.Add(current);
        }
        var finalSpace = await registry.ReadExistingAsync(spaceId, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        DemandAlive();
        if (!IsPublicationCurrent || !ReferenceEquals(_spacesPage?.Controller.State.Selection, selection) ||
            finalSpace is null || finalSpace.IsArchived || finalSpace.Revision != originalSpace.Revision)
            throw new SpacesHistoryAuthorityRefusal("The selected Space changed during chat history search.");
        Guid? activeConversation;
        lock (_gate) activeConversation = team?.Navigation.Observe().ConversationId ?? _publishedChatRoute?.Page.CurrentConversation.Id;
        var projection = ProjectHistory(currentRows, activeConversation);
        return new OriginalHistoryRows(this, authority, selection!, epoch, projection);
    }

    /// <summary>Reads the custom sidebar elements declared by the extensions actually attached to the
    /// selected Space. It projects the selection the controller already resolved, so refreshing this
    /// surface never issues an extra Space-registry read and cannot disturb when a selection or route
    /// read settles. Attachment plus the Space's own enable/disable override is the per-Space
    /// visibility decision, so nothing is shown for a Space that has not attached the extension and
    /// disabling it does not drop the attachment. An element is only offered as actionable when the
    /// host can actually open its target.</summary>
    private async Task<IReadOnlyList<SpacesHomeSidebarRow>> ReadSpaceSidebarItemsAsync(SpacesHomeSelection selection,
        CancellationToken token)
    {
        var rows = selection.Id == SpaceRegistry.StudySpaceId
            ? new List<SpacesHomeSidebarRow>(await ReadStudySidebarAsync(selection, token).ConfigureAwait(false))
            : selection.Id == SpaceRegistry.ResearchSpaceId
                ? new List<SpacesHomeSidebarRow>(await ReadResearchSidebarAsync(selection, token).ConfigureAwait(false))
            : selection.Id == SpaceRegistry.ShoppingSpaceId
                ? new List<SpacesHomeSidebarRow>(await ReadShoppingSidebarAsync(selection, token).ConfigureAwait(false))
            : new List<SpacesHomeSidebarRow>();
        var attached = selection.Capabilities
            .Where(capability => string.Equals(capability.Kind, nameof(SpaceCapabilityKind.Plugin), StringComparison.Ordinal)
                                 && !capability.IsDisabled
                                 && !string.IsNullOrWhiteSpace(capability.Id))
            .Select(capability => capability.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (attached.Length == 0) return rows;
        var extensions = _services.GetRequiredService<ExtensionManager>();
        var canOpen = _hostQueueNavigation is not null;
        foreach (var packageId in attached)
        {
            var package = await extensions.GetPackageAsync(packageId, token).ConfigureAwait(false);
            if (package is null || !package.IsEnabled) continue;
            if (package.Manifest.SidebarContributions is not { Count: > 0 } contributions) continue;
            foreach (var contribution in contributions)
            {
                if (string.IsNullOrWhiteSpace(contribution.SidebarItemId) || string.IsNullOrWhiteSpace(contribution.TargetId))
                    continue;
                var unavailableReason = "";
                var actionable = canOpen && TryResolveSidebarTarget(contribution.TargetKind.ToString(),
                    contribution.TargetId, out _, out unavailableReason);
                rows.Add(new SpacesHomeSidebarRow(contribution.SidebarItemId, contribution.Label, contribution.IconKey,
                    contribution.TargetKind.ToString(), contribution.TargetId, actionable,
                    actionable ? "" : (canOpen ? unavailableReason : "This tab cannot open that target yet."))
                {
                    OwnerPackageId = package.Manifest.PackageId,
                    OwnerPackageVersion = package.Manifest.Version
                });
            }
        }
        return rows;
    }

    /// <summary>Republishes the contextual sidebar for the current selection. The sidebar is a
    /// projection, so a failed read never takes a live navigation down with it.</summary>
    private Task RefreshSpacesConversationsAsync(CancellationToken token)
    {
        try { return _spacesPage is { } home ? home.Controller.State.Selection?.Id == SpaceRegistry.TasksSpaceId
            ? home.RefreshTaskSidebarAsync(token) : home.RefreshConversationsAsync(token) : Task.CompletedTask; }
        catch (Exception failure)
        {
            System.Diagnostics.Trace.TraceError("Spaces sidebar refresh failed: {0}", failure);
            return Task.CompletedTask;
        }
    }

    private void ObserveSpacesConversationRefresh()
    {
        _ = Task.Run(async () =>
        {
            try { await RefreshSpacesConversationsAsync(_token).ConfigureAwait(false); }
            catch (Exception failure) when (failure is not OperationCanceledException)
            { System.Diagnostics.Trace.TraceError("Spaces sidebar conversation refresh failed: {0}", failure); }
        });
    }

    private void ObserveSpacesSelectionChange()
    {
        ObserveSpacesConversationRefresh();
        _ = Task.Run(async () =>
        {
            // The extension-contributed projection reads only the selection the controller already
            // resolved, so it issues no extra Space-registry read and cannot change when a selection or
            // held route read settles. That is what makes it safe to refresh here.
            try { await (_spacesPage?.RefreshSidebarItemsAsync(_token) ?? Task.CompletedTask).ConfigureAwait(false); }
            catch (Exception failure) when (failure is not OperationCanceledException)
            { System.Diagnostics.Trace.TraceError("Spaces sidebar item refresh failed: {0}", failure); }
        });
    }

    private OverlayChatSessionFactory NewChatSessionFactory()
    {
        var factory = new OverlayChatSessionFactory(_services,
            _services.GetRequiredService<IConversationRepository>(),
            _services.GetRequiredService<CapabilityRegistryService>(),
            _services.GetRequiredService<ICatalogRepository>(),
            _services.GetRequiredService<IModeRegistry>(), _interfaceTheme);
        WireChatRecovery(factory);
        return factory;
    }

    /// <summary>Routes the genuine local-model recovery request through the host's typed
    /// navigation seam. It opens the canonical Home Models surface in a separate tab so the current
    /// conversation, draft, selection and focus are preserved; when this host cannot navigate, or
    /// when this session is closing or no longer publishes its view, the request stays unrouted (no
    /// fabricated navigation or state change) and surfaces a structured refusal instead of being
    /// silently traced. The navigation settlement is the recovery surface's genuinely admitted
    /// original action settlement, captured on the real loader/UI thread and handed to the external
    /// navigation driver without awaiting its included action.</summary>
    private void WireChatRecovery(OverlayChatSessionFactory factory)
    {
        factory.WireHost = page =>
        {
            // Only the genuine registered unified Spaces host has the original
            // selected-visit witness. No Overlay, legacy or unbound host fallback.
            if (Volatile.Read(ref _questionVisitSource) is not null &&
                _services.GetService<OriginalSpaceRequestPolicySource>() is { } nativeQuestionSource)
                page.BindOriginalQuestionHost(nativeQuestionSource, this);
            page.StorageOwner = _services.GetService<SpacesOriginalStoreSetupBackend>();
            page.StorageReviewActor = _historyOriginalActor;
            page.BindHostedOptions(CreateOptionsOwner(target => ReferenceEquals(_publishedChatRoute?.Page, page) &&
                ReferenceEquals(_chatPage, page) && page.OwnsHostedOptions(target)), OptionsLinks(page));
            page.CanReviewStorage = () =>
            {
                lock (_gate) return IsPublicationCurrent && ReferenceEquals(_publishedChatRoute?.Page, page);
            };
            page.ManageLocalModelsRequested += (_, _) =>
            {
                if (_hostQueueNavigation is null)
                    throw new SpacesWorkspaceActionRefusal("No host navigation seam is available; local-model recovery cannot route.");
                // Retained history pages keep their drafts and close ownership, but only the exact
                // currently published Chat page may request host navigation. Session-wide readiness
                // alone would let an old page route recovery after a fresh chat or editor is shown.
                lock (_gate)
                    if (!IsPublicationCurrent || !ReferenceEquals(_publishedChatRoute?.Page, page))
                        throw new SpacesWorkspaceActionRefusal("The Spaces session no longer publishes this Chat page; local-model recovery is unrouted.");

                var address = AppContentAddress.Parse("browse://home/models");
                Task settlement;
                try
                {
                    settlement = page.RecoveryActionSettlement;
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    throw new SpacesWorkspaceActionRefusal("The recovery action settlement could not be captured: " + failure.Message);
                }

                var admitted = _hostQueueNavigation(
                    new BrowseNavigationIntent(_request.TabId, address, OpenInNewTab: true), settlement);
                if (!admitted)
                    throw new SpacesWorkspaceActionRefusal("The host navigation queue refused the local-model recovery route.");
            };
            page.ChangeModelRequested += (_, _) =>
            {
                if (_openModelPicker is not { } picker)
                {
                    ReportWorkspaceActionRefusal("The shared model picker is unavailable; reopen Spaces and try again.");
                    return;
                }
                bool current;
                lock (_gate)
                {
                    DemandAlive();
                    current = IsPublicationCurrent && ReferenceEquals(_publishedChatRoute?.Page, page);
                }
                if (!current)
                {
                    ReportWorkspaceActionRefusal("The Spaces session no longer publishes this Chat page; model change is unrouted.");
                    return;
                }
                var actual = OpenModelPickerFromChatAsync(picker);
                lock (_gate)
                {
                    _commands.RemoveAll(task => task.IsCompletedSuccessfully);
                    _commands.Add(actual);
                }
            };
#if !ANDROID
            WireChatAssistants(page);
#endif
        };
    }

    /// <summary>Opens the shared Home model picker through the host's typed gateway from the
    /// failed-response Change model action. The active conversation, route and draft remain
    /// owned by the same published Chat page; failures surface as a workspace refusal.</summary>
    private async Task OpenModelPickerFromChatAsync(
        Func<CancellationToken, Task<Haven.Application.Haven.HavenSharedOpenResult>> picker)
    {
        try
        {
            var result = await picker(_token).ConfigureAwait(false);
            if (!result.Opened && !string.IsNullOrWhiteSpace(result.Message))
                await Dispatcher.UIThread.InvokeAsync(() => ReportWorkspaceActionRefusal(result.Message));
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception failure)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                ReportWorkspaceActionRefusal("Could not open the model picker: " + failure.Message));
        }
    }

#if !ANDROID
    private void WireChatAssistants(NewChatPage page)
    {
        EventHandler catalogue = (_, _) => QueueAssistantMenuCommand(page,
            (token, epoch) => ReadAssistantCatalogueForChatAsync(page, epoch, token));
        EventHandler<AddMenuSelection> selection = (_, selected) =>
        {
            if (!TryGetAssistantMenuSelection(selected, out var identity)) return;
            QueueAssistantMenuCommand(page, (token, epoch) => OpenAssistantOnUiAsync(page, identity, epoch, token));
        };
        page.AssistantCatalogueRequested += catalogue;
        page.AddCatalogItemSelected += selection;
        _chatAssistantHandlers.Add(page, (catalogue, selection));
    }

    private void QueueAssistantMenuCommand(NewChatPage page, Func<CancellationToken, long, Task> command)
    {
        lock (_gate)
        {
            DemandAlive();
            if (!IsPublicationCurrent || !ReferenceEquals(_publishedChatRoute?.Page, page))
                throw new SpacesWorkspaceActionRefusal("The Spaces session no longer publishes this Chat page; Assistants is unrouted.");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var execution = new CommandExecution(this);
            var actual = ExecuteAssistantMenuCommandAsync(start.Task, execution, page, command, _routeEpoch);
            execution.Original = actual;
            _commands.RemoveAll(task => task.IsCompletedSuccessfully);
            _commands.Add(actual);
            start.SetResult();
        }
    }

    private async Task ExecuteAssistantMenuCommandAsync(Task start, CommandExecution execution, NewChatPage page,
        Func<CancellationToken, long, Task> command, long routeEpoch)
    {
        await start.ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_token, _appLifetime, _windowLifetime);
        await _commandSerial.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await OnUiAsync(async () =>
            {
                var previous = ExecutingCommand.Value;
                ExecutingCommand.Value = execution;
                Volatile.Write(ref execution.Active, true);
                try
                {
                    linked.Token.ThrowIfCancellationRequested();
                    DemandAlive();
                    if (!ReferenceEquals(_publishedChatRoute?.Page, page) || _routeEpoch != routeEpoch)
                        throw new OperationCanceledException("The source Chat route changed before the Assistant action ran.", linked.Token);
                    try { await command(linked.Token, routeEpoch); }
                    catch (OperationCanceledException) when (linked.IsCancellationRequested) { throw; }
                    catch (Exception failure)
                    {
                        ReportWorkspaceActionRefusal("Could not open configured Assistants: " + failure.Message);
                        throw;
                    }
                }
                finally { ExecutingCommand.Value = previous; }
            }).ConfigureAwait(false);
        }
        finally { Volatile.Write(ref execution.Active, false); _commandSerial.Release(); }
    }

    private bool CanPublishAssistantCatalogue(NewChatPage page, long routeEpoch, long generation, Guid conversationId) =>
        IsPublicationCurrent && ReferenceEquals(_publishedChatRoute?.Page, page) && _routeEpoch == routeEpoch &&
        page.ConversationId == conversationId && page.IsAssistantCatalogueOpen &&
        page.AssistantCatalogueRequestGeneration == generation;

    private async Task ReadAssistantCatalogueForChatAsync(NewChatPage page, long routeEpoch, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var actualApp = _actualApp;
        if (actualApp is null || _actualWindow is null) return;
        var generation = page.AssistantCatalogueRequestGeneration;
        var conversationId = page.ConversationId;
        if (!CanPublishAssistantCatalogue(page, routeEpoch, generation, conversationId)) return;
        var home = _services.GetRequiredService<HomeNativeWindowsComposition>();
        try
        {
            var expectedActor = _historyOriginalActor
                ?? throw new SpacesHistoryAuthorityRefusal("The original Home profile actor is unavailable.");
            if (await home.Profiles.GetCurrentAsync(token) != expectedActor)
                throw new SpacesHistoryAuthorityRefusal("The authenticated Home profile changed before Assistants could be read.");
            var acquisition = await actualApp.CreateOriginalAssistantsControllerAsync(_services, home, token);
            token.ThrowIfCancellationRequested();
            if (!CanPublishAssistantCatalogue(page, routeEpoch, generation, conversationId)) return;
            if (acquisition is null)
            {
                page.SetAssistantCatalogue(null, "Assistants is not ready in this Home profile. Retry after setup is complete.");
                return;
            }
            var snapshot = await acquisition.OriginalController.InitializeAsync(token);
            token.ThrowIfCancellationRequested();
            var currentActor = await home.Profiles.GetCurrentAsync(token);
            if (currentActor != expectedActor)
                throw new SpacesHistoryAuthorityRefusal("The authenticated Home profile changed while Assistants were loading.");
            if (CanPublishAssistantCatalogue(page, routeEpoch, generation, conversationId))
                page.SetAssistantCatalogue(snapshot.Assistants, snapshot.Assistants is null
                    ? "Assistants is not ready in this Home profile."
                    : null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception failure)
        {
            if (CanPublishAssistantCatalogue(page, routeEpoch, generation, conversationId))
                page.SetAssistantCatalogue(null, "Could not load the configured Assistants: " + failure.Message);
        }
    }

    private async Task OpenAssistantOnUiAsync(NewChatPage? chat, AssistantIdentity? identity,
        long routeEpoch, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var priorChat = chat ?? _chatPage;
        NativeAssistantsDesktopPage? page = _assistantPage;
        var pageWasAlreadyPublished = page is not null && ReferenceEquals(_publishedAssistantRoute?.Page, page);
        var pageCreatedThisOperation = false;
        var publishedThisOperation = false;
        try
        {
            var actualApp = _actualApp;
            var actualWindow = _actualWindow;
            if (actualApp is null || actualWindow is null)
            {
                chat?.SetAssistantCatalogue(null, "Assistants is unavailable in this host.");
                if (chat is null) await RestoreSpacesAfterAssistantRefusalAsync(token);
                ReportWorkspaceActionRefusal("Assistants needs the desktop workspace.");
                return;
            }
            if (chat is not null && (!IsPublicationCurrent || !ReferenceEquals(_publishedChatRoute?.Page, chat) || _routeEpoch != routeEpoch))
                throw new OperationCanceledException("The originating Chat route changed before Assistants could open.", token);
            var home = _services.GetRequiredService<HomeNativeWindowsComposition>();
            var expectedActor = _historyOriginalActor
                ?? throw new SpacesHistoryAuthorityRefusal("The original Home profile actor is unavailable.");
            if (await home.Profiles.GetCurrentAsync(token) != expectedActor)
                throw new SpacesHistoryAuthorityRefusal("The authenticated Home profile changed before Assistants could open.");
            var acquisition = await actualApp.CreateOriginalAssistantsControllerAsync(_services, home, token);
            token.ThrowIfCancellationRequested();
            if (acquisition is null)
            {
                const string notReady = "Couldn’t verify the installed Spaces app. Reopen 9to1 or repair the desktop installation.";
                chat?.SetAssistantCatalogue(null, notReady);
                if (chat is null) await RestoreSpacesAfterAssistantRefusalAsync(token);
                ReportWorkspaceActionRefusal(notReady);
                return;
            }
            var newPage = page is null || page.OriginalClose is not null;
            if (newPage)
            {
                if (!actualApp.CanAcquireOriginalAssistantsPresentation(acquisition.OriginalController))
                {
                    if (chat is null) await RestoreSpacesAfterAssistantRefusalAsync(token);
                    ReportWorkspaceActionRefusal("Assistants is already open in another tab.");
                    return;
                }
                NativeAssistantsDesktopPage? captured = null;
                void Capture(NativeAssistantsDesktopPage actual)
                {
                    if (captured is not null && !ReferenceEquals(captured, actual))
                        throw new InvalidOperationException("The actual Assistant page factory supplied multiple pages.");
                    captured = actual;
                    page = actual;
                    pageCreatedThisOperation = true;
                    _assistantPage = actual;
                    actualApp.RetainOriginalAssistantsPresentation(acquisition.OriginalController, actual);
                }
                page = NativeAssistantsDesktopPage.BindOriginal(_services, home, acquisition.OriginalDenHost,
                    acquisition.OriginalOpenedDen, acquisition.OriginalController, _appLifetime, _windowLifetime,
                    actualWindow, Capture, migration: acquisition.OriginalMigration,
                    migrationUnavailableReason: acquisition.OriginalMigration is null ? "The original saved Agent migration source is not configured." : null,
                    memoryManagement: acquisition.OriginalMemoryManagement,
                    memoryUnavailableReason: acquisition.OriginalMemoryManagement is null ? "The original local Assistant memory source is not configured." : null,
                    miniComputerManagement: acquisition.OriginalMiniComputerManagement,
                    miniComputerUnavailableReason: acquisition.OriginalMiniComputerManagement is null ? "The original protected Mini Computer catalogue and operation source is not configured." : null,
                    generatedUiHost: acquisition.OriginalGeneratedUiHost);
                if (!ReferenceEquals(page, captured)) throw new InvalidOperationException("The actual Assistant page was not captured before native publication.");
                _assistantPage = page;
                if (_services.GetService<HomeModelOutcomes>() is { } outcomes)
                    page.BindModelOutcomes(outcomes, _request.TabId);
                await page.InitializeAsync(token);
            }
            else if (!ReferenceEquals(page!.OriginalController, acquisition.OriginalController) ||
                     !page.IsOriginalComposition(_services, home) || !page.IsOriginalWindow(actualWindow, _appLifetime, _windowLifetime))
            {
                throw new UnauthorizedAccessException("Retain the SAME actual Assistants page, acquisition, Home and native Window.");
            }
            if (identity is { } selected)
            {
                // Resolve a fresh row in the actual mounted surface. The rail command
                // also switches from the library to Work and refreshes the chosen model.
                var bindings = page!.OriginalSurface?.Bindings;
                if (bindings != null && bindings.TryGetValue("Assistants", out var offered) &&
                    offered is AssistantsCuiBindings.AssistantRow[] rows &&
                    rows.SingleOrDefault(item => item.Identity == selected) is { CanOpen: true } row &&
                    bindings.IsActionAvailable("assistants.open") == true)
                    await bindings.DispatchAsync("assistants.open", row, token);
                if (bindings == null || bindings.Snapshot.SelectedAssistant?.Identity != selected ||
                    !bindings.TryGetValue("ShowWork", out var work) || work is not true)
                {
                    // An unavailable/deleted identity cannot be silently replaced with another one.
                    if (chat != null) throw new SpacesWorkspaceActionRefusal("This assistant is unavailable. Choose another assistant.");
                    identity = null;
                }
            }
            // Returning through the rail must not reopen the last conversation.
            // Use the same draft, busy and activity checks as All assistants.
            if (identity is null && !pageCreatedThisOperation && page?.OriginalSurface?.Bindings is { } overview)
            {
                if (overview.IsActionAvailable("assistants.home") == true)
                    await overview.DispatchAsync("assistants.home", null, token);
                if (!overview.TryGetValue("ShowHome", out var visible) || visible is not true)
                    throw new SpacesWorkspaceActionRefusal("Finish your current assistant changes before opening All assistants.");
            }
            // Home and Attach deep links bypass the rail's own selection
            // command. Resolve the installed Assistant space before mounting.
            if (_spacesPage is { } spaces && spaces.Controller.State.Selection?.Id != SpaceRegistry.AgentSpaceId)
            {
                if (chat != null && (_routeEpoch != routeEpoch || !ReferenceEquals(_publishedChatRoute?.Page, chat)))
                    throw new OperationCanceledException("The source chat was changed.", token);
                if (!await spaces.Controller.SelectSpaceAsync(SpaceRegistry.AgentSpaceId, token) ||
                    spaces.Controller.State.Selection?.Id != SpaceRegistry.AgentSpaceId)
                    throw new SpacesWorkspaceActionRefusal("Couldn’t select the Assistant space.");
            }
            token.ThrowIfCancellationRequested();
            if (await home.Profiles.GetCurrentAsync(token) != expectedActor)
                throw new SpacesHistoryAuthorityRefusal("The authenticated Home profile changed before the Assistant page could publish.");
            if (chat is not null && (!IsPublicationCurrent || !ReferenceEquals(_publishedChatRoute?.Page, chat) || _routeEpoch != routeEpoch))
                throw new OperationCanceledException("The originating Chat route changed before the Assistant page could publish.", token);
            var address = CreateAssistantRouteAddress(identity);
            var actualPage = page ?? throw new InvalidOperationException("The actual Assistant page was not acquired.");
            actualPage.PublishOriginalTab(() =>
            {
                if (_spacesPage is null || !_spacesPage.TryMountSpaceWorkspace(actualPage))
                    throw new InvalidOperationException("The retained Spaces workspace region is unavailable for Assistants.");
                SetRootContent(_spacesPage);
                lock (_gate)
                {
                    _publishedAssistantRoute = new(actualPage, address, chat ?? _chatPage, identity);
                    _publishedDetailsRoute = null;
                    _publishedBuilderRoute = null;
                    _publishedAtlasRoute = null;
                    _publishedTaskRoute = null;
                    _publishedResearchRoute = null;
                    _publishedShoppingRoute = null;
                    _publishedChatRoute = null;
                    _chatPage = null;
                    _address = address;
                    _routeEpoch++;
                }
                if (ReferenceEquals(_root.Content, _spacesPage) &&
                    ReferenceEquals(_spacesPage.SpaceWorkspaceContent, actualPage))
                    _spacesPage.NotifyNavigationPublished();
            });
            publishedThisOperation = true;
            PublishStateChanged();
        }
        catch (Exception openingFailure)
        {
            // A newly captured native page has acquired real App ownership, even if initialization,
            // cancellation, actor revalidation, selection, or publication later fails. Retire that
            // exact partial page before permitting a later menu action to construct a replacement.
            // A page that was already successfully published remains mounted and owned if changing
            // its selected Assistant fails.
            var partial = page ?? _assistantPage;
            if (pageCreatedThisOperation && partial is not null && !pageWasAlreadyPublished && !publishedThisOperation &&
                ReferenceEquals(_assistantPage, partial))
            {
                try { await RetireFailedAssistantOpenOnUiAsync(partial, priorChat); }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException("Opening the Assistant failed and its partial native page did not retire cleanly.",
                        openingFailure, cleanupFailure);
                }
            }
            throw;
        }
    }

    private async Task RetireFailedAssistantOpenOnUiAsync(NativeAssistantsDesktopPage page, NewChatPage? priorChat)
    {
        Dispatcher.UIThread.VerifyAccess();
        await page.CloseAndDrainAsync();
        if (ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, page))
            _spacesPage.ClearSpaceWorkspace(page);
        if (ReferenceEquals(_assistantPage, page)) _assistantPage = null;
        lock (_gate)
        {
            if (_publishedAssistantRoute is { } route && ReferenceEquals(route.Page, page))
                _publishedAssistantRoute = null;
            _publishedChatRoute = null;
            _chatPage = null;
        }
        if (!_closing && priorChat is not null && _ownedChats.Contains(priorChat) &&
            _spacesPage is { } home && home.TryMountSpaceWorkspace(priorChat))
        {
            SetRootContent(home);
            lock (_gate) PublishChatPage(priorChat);
            await RevertSelectionAfterAssistantRefusalAsync(_token);
            return;
        }
        if (_spacesPage is { } spaces)
        {
            SetRootContent(spaces);
            lock (_gate) UpdateAddress(spaces.Controller.State.Selection?.Id);
        }
    }

    private async Task RestoreSpacesAfterAssistantRefusalAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_spacesPage is null) return;
        await RevertSelectionAfterAssistantRefusalAsync(token);
        SetRootContent(_spacesPage);
        lock (_gate)
        {
            _publishedAssistantRoute = null;
            UpdateAddress(_spacesPage.Controller.State.Selection?.Id);
        }
    }

    /// <summary>A refused Assistant open must not leave the sidebar on the
    /// Assistant Space while another surface stays mounted: selection is
    /// reverted to the Space selected before the refused navigation. The
    /// refusal itself has already been reported on the status line.</summary>
    private async Task RevertSelectionAfterAssistantRefusalAsync(CancellationToken token)
    {
        var priorId = _previousSidebarSelection?.Id;
        if (priorId is not { } id || id == Guid.Empty) return;
        if (_spacesPage is not { } page) return;
        if (page.Controller.State.Selection?.Id == id) return;
        try { await page.Controller.SelectSpaceAsync(id, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception failure)
        {
            System.Diagnostics.Trace.TraceError("Spaces selection revert after Assistant refusal failed: {0}", failure);
        }
    }

    private async Task<bool> TryRestoreRequestedAssistantAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!TryReadAssistantRoute(_request.Address, out var identity)) return false;
        await OpenAssistantOnUiAsync(null, identity, _routeEpoch, token);
        return true;
    }

    internal static bool TryGetAssistantMenuSelection(AddMenuSelection selection, out AssistantIdentity? identity)
    {
        ArgumentNullException.ThrowIfNull(selection);
        identity = null;
        if (selection.Kind != AddMenu.AddMenuAction.Assistant) return false;
        if (selection.Item is AssistantDefinitionSnapshot assistant && assistant.Kind == ConfiguredIdentityKind.Assistant)
        {
            identity = assistant.Identity;
            return true;
        }
        return selection.Item is ChatAddMenuSurface.OpenAssistantsRequest;
    }
#endif

    internal static AppContentAddress CreateAssistantRouteAddress(AssistantIdentity? identity) => identity is { } assistant
        ? AppContentAddress.Parse($"9to1://spaces/assistant/{EncodeAssistantRoutePart(assistant.DenId)}/{EncodeAssistantRoutePart(assistant.NamespaceId)}/{EncodeAssistantRoutePart(assistant.DefinitionId)}")
        : AppContentAddress.Parse("9to1://spaces/assistant");

    internal static bool TryReadAssistantRoute(AppContentAddress address, out AssistantIdentity? identity)
    {
        identity = null;
        var segments = address.ResourceSegments;
        if (segments.Count == 1 && string.Equals(segments[0], "assistant", StringComparison.Ordinal)) return true;
        if (segments.Count == 0 || !string.Equals(segments[0], "assistant", StringComparison.Ordinal)) return false;
        if (segments.Count != 4)
            throw new FormatException("The saved Assistant route identity is incomplete.");
        var den = DecodeAssistantRoutePart(segments[1]);
        var ns = DecodeAssistantRoutePart(segments[2]);
        var definition = DecodeAssistantRoutePart(segments[3]);
        if (string.IsNullOrWhiteSpace(den) || string.IsNullOrWhiteSpace(ns) || string.IsNullOrWhiteSpace(definition))
            throw new FormatException("The saved Assistant route identity is incomplete.");
        identity = new AssistantIdentity(den, ns, definition);
        return true;
    }

    private static string EncodeAssistantRoutePart(string value) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string DecodeAssistantRoutePart(string value)
    {
        if (value.Length == 0 || value.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
            throw new FormatException("The saved Assistant route identity is invalid.");
        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 += new string('=', (4 - base64.Length % 4) % 4);
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(base64)); }
        catch (FormatException error) { throw new FormatException("The saved Assistant route identity is invalid.", error); }
    }

#if !ANDROID
    private void UnwireChatAssistants(NewChatPage page)
    {
        if (!_chatAssistantHandlers.Remove(page, out var handlers)) return;
        page.AssistantCatalogueRequested -= handlers.Catalogue;
        page.AddCatalogItemSelected -= handlers.Selection;
    }

    private async Task RetireAssistantPresentationOnUiAsync(bool restorePriorChat = true)
    {
        Dispatcher.UIThread.VerifyAccess();
        var page = _assistantPage;
        if (page is null) return;
        var priorChat = _publishedAssistantRoute is { } route && ReferenceEquals(route.Page, page)
            ? route.PriorChat : null;
        _spacesPage?.ClearSpaceWorkspace(page);
        lock (_gate)
        {
            if (_publishedAssistantRoute is { } current && ReferenceEquals(current.Page, page))
                _publishedAssistantRoute = null;
        }
        await page.CloseAndDrainAsync();
        if (ReferenceEquals(_assistantPage, page)) _assistantPage = null;
        if (restorePriorChat && priorChat is not null && _ownedChats.Contains(priorChat))
        {
            lock (_gate)
            {
                if (!_closing && _spacesPage is { } home && home.TryMountSpaceWorkspace(priorChat))
                {
                    SetRootContent(home);
                    PublishChatPage(priorChat);
                    return;
                }
            }
        }
        lock (_gate)
        {
            _publishedChatRoute = null;
            _chatPage = null;
            UpdateAddress(_spacesPage?.Controller.State.Selection?.Id);
        }
    }
#endif

    private async Task<NewChatPage> CreateFreshSpaceChatAsync(SpaceDefinition space, CancellationToken token)
    {
        // Replacing the current page is an ordinary departure: preserve its exact non-empty
        // draft through the existing owner, without ever persisting a Temporary draft.
        var outgoing = _chatPage;
        if (outgoing is not null) await outgoing.PrepareWorkspaceNavigationAsync();
        token.ThrowIfCancellationRequested();
        DemandAlive();
        if (!ReferenceEquals(outgoing, _chatPage))
            throw new SpacesWorkspaceActionRefusal("The current chat changed while saving its draft.");
        var factory = NewChatSessionFactory();
        return space.Kind == SpaceKind.Tasks
            ? await factory.CreateNewAsync(token)
            : await factory.CreateNewScopedChatAsync(space.Id, token);
    }

    /// <summary>Starts a new conversation inside the selected Space from the contextual sidebar.
    /// It never creates another Space and never reuses an existing conversation.</summary>
    private async Task NewConversationOnUiAsync(Guid spaceId, CancellationToken token, bool refreshHistory = true)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        DemandAlive();
        if (ActiveTeamNavigation(spaceId) is { } team)
        {
            // A new Team/Swarm can be cancelled before it has members. Keep
            // it out of Recent chats until it actually owns a saved roster or draft.
            await ClearTeamChatToEmptyOnUiAsync(team, token);
            return;
        }
        var space = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(spaceId, token)
            ?? throw new SpacesWorkspaceActionRefusal("The selected Space is unavailable.");
        if (space.IsArchived) throw new SpacesWorkspaceActionRefusal("The selected Space is archived.");
        if (spaceId == SpaceRegistry.StudySpaceId)
        {
            await WithStudyNavigationPreparationAsync(() => StartStudySessionAsync(null, null, token), token);
            return;
        }
        var page = await CreateFreshSpaceChatAsync(space, token);
        _ownedChats.Add(page);
        var published = false;
        try
        {
            token.ThrowIfCancellationRequested();
            DemandAlive();
            if (space.Kind == SpaceKind.Tasks)
            {
                page.ConfigureTaskMode();
                await page.AssignSpaceAsync(spaceId);
            }
#if !ANDROID
            await RetireAssistantPresentationOnUiAsync();
#endif
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                DemandAlive();
                page.SetDraft(string.Empty);
                PublishChatPage(page);
                _chatsBySpace[spaceId] = page;
                ObserveConversationRoute(page);
                published = true;
            }
            PublishStateChanged();
            if (refreshHistory) await RefreshSpacesConversationsAsync(token);
        }
        finally
        {
            if (!published)
            {
#if !ANDROID
                UnwireChatAssistants(page);
#endif
                await page.DisposeAsync(); _ownedChats.Remove(page);
            }
        }
    }

    /// <summary>Opens an existing conversation of the selected Space from the contextual sidebar.
    /// The real stored identity is restored; nothing is replaced or recreated on failure.</summary>
    private sealed record HistoryOpenTicket(SpacesHomePage Owner,
        SpacesHomePage.ConversationOpenIntent? Issued, long RouteEpoch);

    private void DemandCurrentHistoryOpen(HistoryOpenTicket ticket)
    {
        if (ticket.Issued is not { } issued || !IsPublicationCurrent ||
            !ReferenceEquals(_spacesPage, ticket.Owner) || _routeEpoch != ticket.RouteEpoch ||
            !ticket.Owner.IsCurrentConversationOpenIntent(issued))
            throw new SpacesWorkspaceActionRefusal("The selected conversation is no longer available in this history view.");
    }

    private async Task OpenConversationOnUiAsync(HistoryOpenTicket ticket, CancellationToken token)
    {
        try { await OpenOriginalHistoryConversationOnUiAsync(ticket, token); }
        catch (SpacesHistoryAuthorityRefusal denial)
        {
            _spacesPage?.RefuseConversationHistoryAccess();
            throw new SpacesWorkspaceActionRefusal(denial.Message);
        }
    }

    private async Task OpenOriginalHistoryConversationOnUiAsync(HistoryOpenTicket ticket, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested(); DemandAlive(); DemandCurrentHistoryOpen(ticket);
        var originalAuthority = await ReadHistoryHomeAuthorityAsync(token);
        DemandCurrentHistoryOpen(ticket);
        var conversationId = ticket.Issued!.ConversationId;
        var spaceId = ticket.Issued.SpaceId;
        var conversations = _services.GetRequiredService<IConversationRepository>();
        var row = await conversations.GetAsync(conversationId, token)
            ?? throw new SpacesWorkspaceActionRefusal("The selected conversation is no longer available.");
        DemandCurrentHistoryOpen(ticket);
        if (await ReadHistoryHomeAuthorityAsync(token) != originalAuthority)
            throw new SpacesHistoryAuthorityRefusal("Home authority changed before opening that conversation.");
        var team = ActiveTeamNavigation(spaceId);
        if (team is null ? row.IsArchived || row.IsTemporary || row.SpaceId != spaceId : !IsTeamHistoryMember(row, spaceId))
            throw new SpacesWorkspaceActionRefusal("That conversation is not available in this Space.");
        var registry = _services.GetRequiredService<SpaceRegistry>();
        var originalSpace = await registry.ReadExistingAsync(spaceId, token);
        DemandCurrentHistoryOpen(ticket);
        if (originalSpace is null || originalSpace.IsArchived)
            throw new SpacesWorkspaceActionRefusal("The selected Space is unavailable.");
        if (await ReadHistoryHomeAuthorityAsync(token) != originalAuthority)
            throw new SpacesHistoryAuthorityRefusal("Home authority changed before restoring that conversation.");
        DemandCurrentHistoryOpen(ticket);
        if (team is null && _retainedTeamRoute?.Navigation.HasConversationWork(conversationId) == true)
            throw new SpacesWorkspaceActionRefusal("Finish this conversation's Team response before opening it in ordinary Chat.");
        (IChatCoordinationStore Store, ChatCoordinationSnapshot Snapshot)? singleDestination = null;
        // A recent chat may have its own committed Team or Swarm. Use
        // the actual branch owner, never infer a mode from message text
        // or from the existence of a retained roster in Single Model.
        if (IsTeamHistoryMember(row, spaceId) &&
            conversations is IConversationCoordinationSource { Coordination: { } coordination } &&
            await _services.GetRequiredService<IConversationProductionRepository>()
                .GetCurrentBranchAsync(conversationId, token) is { } branch &&
            (await _services.GetRequiredService<IConversationSafetyService>()
                .GetSnapshotAsync(conversationId, token)).State == ConversationSafetyState.Active)
        {
            var saved = await coordination.ReadCoordinationAsync(row, branch.Id, token);
            if (await ReadHistoryHomeAuthorityAsync(token) != originalAuthority)
                throw new SpacesHistoryAuthorityRefusal("Home changed while checking the conversation mode.");
            DemandCurrentHistoryOpen(ticket);
            if (saved is { IsSingleModel: false, Roster: not null })
            {
                if (team is not null)
                    await NavigateTeamChatOnUiAsync(team, conversationId, ticket, token);
                else
                    await OpenTeamChatOnUiAsync(spaceId, token, conversationId, history: ticket);
                return;
            }
            if (saved.IsSingleModel && row.SpaceId == spaceId) singleDestination = (coordination, saved);
        }
        if (team is not null)
        {
            // Legacy unscoped or locked rows still require the existing
            // Team history owner. Only an observed ordinary target can
            // leave the current team, and only after saving its draft.
            if (singleDestination is null)
            {
                await NavigateTeamChatOnUiAsync(team, conversationId, ticket, token);
                return;
            }
            if (team.Navigation.HasConversationWork(conversationId) ||
                _ownedChats.Any(page => page.ConversationId == conversationId && page.IsSending))
                throw new SpacesWorkspaceActionRefusal("Wait for this chat to finish before reopening it.");
            await PrepareMountedTeamDepartureAsync(token);
            DemandCurrentHistoryOpen(ticket);
        }
        var departure = team?.Page.Controller.State;
        var chat = await NewChatSessionFactory().RestoreAsync(conversationId, token)
            ?? throw new SpacesWorkspaceActionRefusal("The selected conversation is no longer available.");
        _ownedChats.Add(chat);
        var published = false;
        try
        {
            token.ThrowIfCancellationRequested(); DemandAlive(); DemandCurrentHistoryOpen(ticket);
            if (singleDestination is { } target)
            {
                if (conversations is not IConversationCoordinationSource current ||
                    !ReferenceEquals(current.Coordination, target.Store))
                    throw new SpacesWorkspaceActionRefusal("Reopen this chat to check its current mode.");
                var confirmed = await target.Store.ReadCoordinationAsync(row, target.Snapshot.BranchId, token);
                try { target.Snapshot.DemandSameRevision(confirmed); }
                catch (InvalidOperationException)
                {
                    throw new SpacesWorkspaceActionRefusal("This chat changed while opening. Select it again in Recent chats.");
                }
            }
            var finalRow = await conversations.GetAsync(conversationId, token);
            var finalSpace = await registry.ReadExistingAsync(spaceId, token);
            var finalAuthority = await ReadHistoryHomeAuthorityAsync(token);
            // This continuation is on the UI dispatcher. The full actor/services comparison,
            // issued row/selection/projection/route checks and mount have no intervening await.
            Dispatcher.UIThread.VerifyAccess();
            if (finalAuthority != originalAuthority)
                throw new SpacesHistoryAuthorityRefusal("Home authority changed before opening that conversation.");
            if (finalRow is null || finalRow.IsArchived || finalRow.IsTemporary ||
                finalRow.SpaceId != spaceId || finalSpace is null || finalSpace.IsArchived ||
                finalSpace.Revision != originalSpace.Revision || chat.CurrentConversation.Id != conversationId ||
                chat.CurrentConversation.SpaceId != spaceId)
                throw new SpacesWorkspaceActionRefusal("The selected conversation or its Home authority changed before opening.");
#if !ANDROID
            await RetireAssistantPresentationOnUiAsync();
#endif
            lock (_gate)
            {
                token.ThrowIfCancellationRequested(); DemandAlive(); DemandCurrentHistoryOpen(ticket);
                var home = _services.GetRequiredService<HomeNativeWindowsComposition>();
                DemandHistoryServicesCurrent(home);
                if (home.Runtime.Current.Revision != originalAuthority.ServicesRevision)
                    throw new SpacesHistoryAuthorityRefusal("Home services changed before opening that conversation.");
                if (team is not null && (!ReferenceEquals(_publishedTeamRoute, team) ||
                    !ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, team.Page) ||
                    !team.Navigation.DepartureStillCurrent(departure) || team.Navigation.HasConversationWork(conversationId)))
                    throw new SpacesWorkspaceActionRefusal("The team or its draft changed. Review it before switching chats.");
                PublishChatPage(chat);
                _chatsBySpace[spaceId] = chat;
                ObserveConversationRoute(chat);
                published = true;
            }
            PublishStateChanged();
            await RefreshSpacesConversationsAsync(token);
        }
        finally
        {
            if (!published)
            {
#if !ANDROID
                UnwireChatAssistants(chat);
#endif
                await chat.DisposeAsync(); _ownedChats.Remove(chat);
            }
        }
    }

    /// <summary>Runs one contextual-sidebar workspace command under the same serial and UI owner as
    /// the queued Space navigation, so a sidebar click cannot race an in-flight route change.</summary>
    private Task ExecuteWorkspaceCommandAsync(string command, object? parameter, CancellationToken caller,
        Task? originatingSettlement = null)
    {
        lock (_gate)
        {
            DemandAlive();
            caller.ThrowIfCancellationRequested();
            if (_activeDetailsPreparation is not null)
                throw new InvalidOperationException("Abort the exact Spaces close preparation before navigating.");
            if (command == "spaces.open-sidebar-item")
            {
                if (parameter is not string { Length: > 0 } sidebarItemId)
                    throw new InvalidOperationException("The Spaces sidebar command has no item identity.");
                return AdmitWorkspaceDriver((start, execution) => ExecuteSidebarItemDriverAsync(start, execution, sidebarItemId, caller, originatingSettlement));
            }
            if (command == "spaces.tasks.open")
            {
                var owner = _spacesPage ?? throw new InvalidOperationException("The actual Tasks sidebar owner is unavailable.");
                if (parameter is not SpacesHomePage.TaskOpenIntent intent || !owner.IsCurrentTaskOpenIntent(intent))
                    throw new SpacesWorkspaceActionRefusal("The task tile changed before navigation.");
                var ticket = new TaskOpenTicket(owner, intent, _routeEpoch);
                return AdmitWorkspaceDriver((start, execution) => ExecuteWorkspaceCommandDriverAsync(start, execution, command, ticket, caller));
            }
            if (command == "spaces.open-conversation")
            {
                var owner = _spacesPage ?? throw new InvalidOperationException("The original Spaces history owner is unavailable.");
                var ticket = new HistoryOpenTicket(owner, parameter as SpacesHomePage.ConversationOpenIntent, _routeEpoch);
                return AdmitWorkspaceDriver((start, execution) => ExecuteWorkspaceCommandDriverAsync(start, execution, command, ticket, caller));
            }
            if (parameter is not Guid target || target == Guid.Empty)
                throw new InvalidOperationException("The Spaces workspace command has no valid target identity.");
            return AdmitWorkspaceDriver((start, execution) => ExecuteWorkspaceCommandDriverAsync(start, execution, command, target, caller));
        }
    }

    /// <summary>Admits one workspace action as original work with the same lease, retirement and
    /// failure bookkeeping regardless of which workspace command it is.</summary>
    private Task AdmitWorkspaceDriver(Func<Task, CommandExecution, Task> build)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new CommandExecution(this);
        var actual = build(start.Task, execution);
        execution.Original = actual;
        _commands.RemoveAll(task => task.IsCompletedSuccessfully);
        _commands.Add(actual);
        _lastQueuedNavigation = actual;
        start.SetResult();
        ObserveQueuedSpaceAction(actual);
        return actual;
    }

    private async Task ExecuteSidebarItemDriverAsync(Task start, CommandExecution execution, string sidebarItemId, CancellationToken caller,
        Task? originatingSettlement = null)
    {
        await start.ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        await _commandSerial.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await OnUiAsync(async () =>
            {
                var previous = ExecutingCommand.Value;
                ExecutingCommand.Value = execution;
                Volatile.Write(ref execution.Active, true);
                try
                {
                    linked.Token.ThrowIfCancellationRequested();
                    DemandAlive();
                    try
                    {
                        await PrepareMountedTeamDepartureAsync(linked.Token);
                        await OpenSidebarItemOnUiAsync(sidebarItemId, linked.Token, originatingSettlement);
                    }
                    catch (SpacesWorkspaceActionRefusal refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
                    catch (ConversationDraftConflictException refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
                    catch (SpacesHistoryAuthorityRefusal refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
                }
                finally
                {
                    ExecutingCommand.Value = previous;
                    Volatile.Write(ref execution.Active, false);
                }
            }).ConfigureAwait(false);
        }
        finally { _commandSerial.Release(); }
    }

    private async Task<AuthenticatedResourceActor> ReadSidebarHomeActorAsync(CancellationToken token)
    {
        try
        {
            await DemandDetailsHomeAdmissionAsync(token);
            return await _services.GetRequiredService<HomeNativeWindowsComposition>().Profiles.GetCurrentAsync(token)
                ?? throw new UnauthorizedAccessException("The authenticated Home profile is unavailable.");
        }
        catch (UnauthorizedAccessException denial)
        {
            // Admission has made no effect. Keep expected denials out of retained close faults;
            // I/O, corrupt-state and other genuine failures retain their original custody.
            throw new SpacesWorkspaceActionRefusal(denial.Message);
        }
    }

    /// <summary>Opens the target an extension-contributed sidebar element declares. It reuses the
    /// host's existing typed navigation intent, so tab ownership, origin checks and retirement stay
    /// host-owned and the current conversation and its draft are not disturbed by an unresolvable
    /// target: an element whose target cannot be resolved refuses before anything changes.</summary>
    private async Task OpenSidebarItemOnUiAsync(string sidebarItemId, CancellationToken token,
        Task? originatingSettlement = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        DemandAlive();
        if (sidebarItemId.StartsWith("study:", StringComparison.Ordinal) &&
            _spacesPage?.Controller.State.Selection?.Id == SpaceRegistry.StudySpaceId)
        {
            await OpenStudySidebarAsync(sidebarItemId, token);
            return;
        }
        if (sidebarItemId.StartsWith("research:", StringComparison.Ordinal) &&
            _spacesPage?.Controller.State.Selection?.Id == SpaceRegistry.ResearchSpaceId)
        {
            await OpenResearchSidebarAsync(sidebarItemId, token);
            return;
        }
        if (sidebarItemId.StartsWith("shopping:", StringComparison.Ordinal) &&
            _spacesPage?.Controller.State.Selection?.Id == SpaceRegistry.ShoppingSpaceId)
        {
            await OpenShoppingSidebarAsync(sidebarItemId, token);
            return;
        }
        if (_studyPage?.HasDraft == true) throw new SpacesWorkspaceActionRefusal("Save or clear the Study draft before leaving this view.");
        var initialActor = await ReadSidebarHomeActorAsync(token);
        if (_spacesPage?.Controller.State.Selection is not { } selection)
            throw new SpacesWorkspaceActionRefusal("Select a Space before opening one of its sidebar items.");
        var initialSelection = selection;
        var initialSpace = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(selection.Id, token);
        if (initialSpace is null || initialSpace.IsArchived)
            throw new SpacesWorkspaceActionRefusal("The selected Space is unavailable.");
        long initialRouteEpoch;
        lock (_gate) initialRouteEpoch = _routeEpoch;
        var rows = await ReadSpaceSidebarItemsAsync(selection, token).ConfigureAwait(true);
        var matchingRows = rows.Where(item => string.Equals(item.SidebarItemId, sidebarItemId, StringComparison.Ordinal)).ToArray();
        if (matchingRows.Length == 0)
            throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer attached to this Space.");
        if (matchingRows.Length > 1)
            throw new SpacesWorkspaceActionRefusal("That sidebar item is ambiguous.");
        var row = matchingRows[0];
        if (_hostQueueNavigation is null)
            throw new SpacesWorkspaceActionRefusal("This tab cannot open that sidebar target.");

        // Revalidate against the live controller projection and the authoritative Space/package
        // state. A delayed extension read must not admit a stale selection or attachment.
        token.ThrowIfCancellationRequested();
        DemandAlive();
        if (_spacesPage?.Controller.State.Selection is not { } currentSelection ||
            !ReferenceEquals(currentSelection, initialSelection) ||
            currentSelection.Id != selection.Id)
            throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer attached to this Space.");
        var actualSpace = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(selection.Id, token);
        if (actualSpace is null || actualSpace.IsArchived)
            throw new SpacesWorkspaceActionRefusal("The selected Space is unavailable.");
        if (actualSpace.Revision != initialSpace.Revision)
            throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer attached to this Space.");
        if (!SpaceCapabilityBindingsEqual(actualSpace.CapabilityBindings, initialSpace.CapabilityBindings))
            throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer attached to this Space.");
        var attachedPackageIds = (actualSpace.CapabilityBindings ?? Array.Empty<SpaceCapabilityBinding>())
            .Where(capability => capability.Kind == SpaceCapabilityKind.Plugin
                                 && capability.Override != SpaceCapabilityOverride.Disabled
                                 && !string.IsNullOrWhiteSpace(capability.CapabilityId))
            .Select(capability => capability.CapabilityId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var extensions = _services.GetRequiredService<ExtensionManager>();
        var stillAttached = false;
        var attachedCount = 0;
        foreach (var packageId in attachedPackageIds)
        {
            var package = await extensions.GetPackageAsync(packageId, token);
            if (package is null || !package.IsEnabled) continue;
            if (package.Manifest.SidebarContributions is { Count: > 0 } contributions)
            {
                foreach (var contribution in contributions)
                {
                    if (!string.Equals(contribution.SidebarItemId, sidebarItemId, StringComparison.Ordinal)) continue;
                    if (contribution.TargetKind.ToString() != row.TargetKind) continue;
                    if (!string.Equals(contribution.TargetId, row.TargetId, StringComparison.Ordinal)) continue;
                    if (row.OwnerPackageId is not null &&
                        !string.Equals(package.Manifest.PackageId, row.OwnerPackageId, StringComparison.Ordinal))
                        continue;
                    if (row.OwnerPackageVersion is not null &&
                        !string.Equals(package.Manifest.Version, row.OwnerPackageVersion, StringComparison.Ordinal))
                        continue;
                    stillAttached = true;
                    attachedCount++;
                }
            }
        }
        if (attachedCount > 1)
            throw new SpacesWorkspaceActionRefusal("That sidebar item is ambiguous.");
        if (!stillAttached)
            throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer attached to this Space.");

        // Final checks after ALL delayed reads.
        token.ThrowIfCancellationRequested();
        DemandAlive();
        if (_spacesPage?.Controller.State.Selection is not { } postSelection ||
            !ReferenceEquals(postSelection, initialSelection) ||
            postSelection.Id != initialSelection.Id)
            throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer attached to this Space.");
        var postSpace = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(selection.Id, token);
        if (postSpace is null || postSpace.IsArchived)
            throw new SpacesWorkspaceActionRefusal("The selected Space is unavailable.");
        if (postSpace.Revision != initialSpace.Revision)
            throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer attached to this Space.");
        if (!SpaceCapabilityBindingsEqual(postSpace.CapabilityBindings, initialSpace.CapabilityBindings))
            throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer attached to this Space.");
        var currentActor = await ReadSidebarHomeActorAsync(token);
        if (initialActor != currentActor)
            throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer available for this tab.");
        token.ThrowIfCancellationRequested();
        DemandAlive();
        lock (_gate)
        {
            if (_closing || !_published || _routeEpoch != initialRouteEpoch ||
                _activeDetailsPreparation is not null ||
                !ReferenceEquals(_spacesPage?.Controller.State.Selection, initialSelection))
                throw new SpacesWorkspaceActionRefusal("That sidebar item is no longer available for this tab.");
        }
        string unavailableReason = "";
        if (!TryResolveSidebarTarget(row.TargetKind, row.TargetId, out var address, out unavailableReason))
            throw new SpacesWorkspaceActionRefusal(string.IsNullOrWhiteSpace(unavailableReason)
                ? row.UnavailableReason : unavailableReason);

        // The host owns downstream navigation. The genuine originating settlement is
        // captured by the Spaces page action and handed through the typed callback.
        // Never synthesize a completed settlement here.
        if (originatingSettlement is null)
            throw new SpacesWorkspaceActionRefusal("This tab cannot open that sidebar target.");
        var execution = ExecutingCommand.Value;
        if (execution is null || !ReferenceEquals(execution.Owner, this) ||
            !Volatile.Read(ref execution.Active) || execution.Original is null)
            throw new SpacesWorkspaceActionRefusal("This tab cannot open that sidebar target.");
        Task settlement = Task.WhenAll(originatingSettlement, execution.Original);

        if (!_hostQueueNavigation(new BrowseNavigationIntent(_request.TabId, address, OpenInNewTab: false), settlement))
            throw new SpacesWorkspaceActionRefusal("The tab could not accept that sidebar destination.");
    }

    private async Task ExecuteWorkspaceCommandDriverAsync(Task start, CommandExecution execution, string command, object target,
        CancellationToken caller)
    {
        await start.ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        await _commandSerial.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await OnUiAsync(async () =>
            {
                var previous = ExecutingCommand.Value;
                ExecutingCommand.Value = execution; Volatile.Write(ref execution.Active, true);
                try
                {
                    linked.Token.ThrowIfCancellationRequested();
                    DemandAlive();
                    try
                    {
                        if (_studyPage?.HasDraft == true)
                            throw new SpacesWorkspaceActionRefusal("Save or clear the Study draft before leaving this view.");
                        if (command is not ("spaces.new-chat" or "spaces.open-conversation" or "spaces.open-team-chat"))
                            await PrepareMountedTeamDepartureAsync(linked.Token);
                        if (command == "spaces.new-chat") await NewConversationOnUiAsync((Guid)target, linked.Token);
                        else if (command == "spaces.return-to-activity" && target is ReturnToModelWork work)
                            await WithCurrentEditorPreparationAsync(() => OpenModelWorkAsync(work, linked.Token), linked.Token);
                        else if (command == "spaces.open-team-chat")
                            await WithCurrentEditorPreparationAsync(() => OpenTeamChatOnUiAsync((Guid)target, linked.Token), linked.Token);
                        else if (command is "spaces.open-groups" or "spaces.open-specialists")
                            await WithCurrentEditorPreparationAsync(() => OpenOrganisationOnUiAsync((Guid)target,
                                command == "spaces.open-groups" ? SpacesOrganisationKind.Groups : SpacesOrganisationKind.Specialists, linked.Token), linked.Token);
                        else if (command == "spaces.tasks.open") await OpenSidebarTaskOnUiAsync((TaskOpenTicket)target, linked.Token);
                        else if (command == "spaces.open-conversation") await OpenConversationOnUiAsync((HistoryOpenTicket)target, linked.Token);
                        else throw new InvalidOperationException($"The Spaces workspace command '{command}' is not owned by this host.");
                    }
                    catch (SpacesWorkspaceActionRefusal refusal)
                    {
                        // A refusal before any effect is reported in the surface that raised it. It is
                        // not retained as a close obligation, so a failed click cannot make the tab
                        // permanently unclosable.
                        ReportWorkspaceActionRefusal(refusal.Message);
                    }
                    catch (ConversationDraftConflictException refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
                    catch (SpacesHistoryAuthorityRefusal refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
                }
                finally
                {
                    ExecutingCommand.Value = previous;
                    Volatile.Write(ref execution.Active, false);
                }
            }).ConfigureAwait(false);
        }
        finally { _commandSerial.Release(); }
    }

    private void ReportWorkspaceActionRefusal(string message)
    {
        Dispatcher.UIThread.VerifyAccess();
        _spacesPage?.Controller.ReportWorkspaceActionRefusal(message);
    }

    private static bool SpaceCapabilityBindingsEqual(IReadOnlyList<SpaceCapabilityBinding>? left,
        IReadOnlyList<SpaceCapabilityBinding>? right)
    {
        var a = left ?? Array.Empty<SpaceCapabilityBinding>();
        var b = right ?? Array.Empty<SpaceCapabilityBinding>();
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].CapabilityId, b[i].CapabilityId, StringComparison.Ordinal)) return false;
            if (a[i].Kind != b[i].Kind) return false;
            if (a[i].Override != b[i].Override) return false;
            if (!string.Equals(a[i].VersionPin, b[i].VersionPin, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static bool TryResolveSidebarTarget(string targetKind, string targetId, out AppContentAddress address,
        out string unavailableReason)
    {
        address = default!;
        unavailableReason = "";
        if (!Enum.TryParse<ExtensionSidebarTargetKind>(targetKind, out var kind) ||
            kind is not (ExtensionSidebarTargetKind.Page or ExtensionSidebarTargetKind.AppSurface))
        {
            unavailableReason = "That sidebar target kind is not supported yet.";
            return false;
        }
        AppContentAddress parsed;
        try { parsed = AppContentAddress.Parse(targetId); }
        catch (Exception failure) when (failure is FormatException or UriFormatException or ArgumentException)
        {
            unavailableReason = $"That sidebar item's target is not an addressable destination: {targetKind}";
            return false;
        }
        if (kind == ExtensionSidebarTargetKind.Page && !IsWebAddress(parsed))
        {
            unavailableReason = "That Page sidebar target must use a permitted web address.";
            return false;
        }
        if (kind == ExtensionSidebarTargetKind.AppSurface && parsed.Namespace != AppContentNamespace.NativeApp)
        {
            unavailableReason = "That AppSurface sidebar target must use a registered app address.";
            return false;
        }
        address = parsed;
        return true;
    }

    private static bool IsWebAddress(AppContentAddress address) => address.IsWeb;

    private static async Task OnUiAsync(Func<Task> action)
    {
        if (Dispatcher.UIThread.CheckAccess()) { await action(); return; }
        var actual = await Dispatcher.UIThread.InvokeAsync<Task>(action).GetTask();
        await actual.ConfigureAwait(false);
    }

    private static async Task<T> OnUiAsync<T>(Func<Task<T>> action)
    {
        if (Dispatcher.UIThread.CheckAccess()) return await action();
        var actual = await Dispatcher.UIThread.InvokeAsync<Task<T>>(action).GetTask();
        return await actual.ConfigureAwait(false);
    }
}
