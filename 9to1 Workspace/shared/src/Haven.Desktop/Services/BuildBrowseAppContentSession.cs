using HavenOS.Home.Core;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Development;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Dev;
using HavenOS.Apps.Spaces.Development;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Services;

/// <summary>
/// A distinct Build (Dev) source-workspace presentation per tab. The normal Build landing
/// (<c>9to1://dev</c>) presents the real <see cref="DeveloperSavedProjectsPage"/> saved-project
/// picker; selecting a project opens the REAL <see cref="DeveloperProjectWorkbenchPage"/> for the
/// exact resolved canonical project, with the existing Task/Run/context only for an agent entry.
/// A manual project-open address restores the same saved project through its original manual
/// resolution/read owners. It creates no project, task, grant or readiness, and borrows the shared canonical
/// Dev/coordinator/Files owners. It admits the genuine same-process Home/Files shell (no Files UI),
/// retains/joins its ORIGINAL task, and revalidates the ACTUAL authenticated profile before/after
/// acquisitions and on live access. Missing or foreign identity refuses publication before any effect.
///
/// Every acquired workbench (published or a failed candidate) is retained as an owner and drained at
/// close with a final acquisition fence; only the successfully published page is the live view. The
/// borrowed native route is attached last through a non-throwing <see cref="AttachBorrowed"/> so the
/// session is its retained external owner and settles its cleanup asynchronously.
/// </summary>
internal sealed partial class BuildBrowseAppContentSession : IBrowseNativeAppContentSession
{
    private readonly BrowseAppContentRequest _request;
    private readonly BuildBrowseAppContentAddress _location;
    private readonly IDeveloperWorkspaceStore _workspaces;
    private readonly DeveloperTaskWorkspaceService _development;
    private readonly TaskExecutionCoordinator _canonical;
    private readonly DeveloperProjectWorkbenchPageFactory _factory;
    private readonly SpaceRegistry _spaces;
    private readonly SpaceDevelopmentReferenceCatalog _catalog;
    private readonly Func<BrowseNavigationIntent, Task, bool>? _queueNavigation;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _token;
    private Func<string, CancellationToken, Task<DeveloperProjectReference>>? _manualEntryAgent;
    private Func<string, CancellationToken, Task>? _presentSourceReview;
    private (HomeDeveloperGitEnrollmentReview Owner, Func<string, CancellationToken, Task<bool>> Present)? _gitEnrollment;
    private Func<string, DeveloperProjectTemplateMaterialization, CancellationToken, Task<DeveloperProjectReference>>? _templateEntryAgent;
    private Func<DeveloperProjectReference, DeveloperProjectTemplateMaterialization, Task>? _templateOpenAgent;
    private Func<Control, string, bool, CancellationToken, Task<string?>>? _prepareProjectDestination;
    private IAppAiCoordinatorFactory? _aiBarFactory;
    private Func<CancellationToken, Task<IAppAiCoordinatorFactory?>>? _aiBarFactoryProvider;
    private Task<IAppAiCoordinatorFactory?>? _aiBarFactoryResolution;
    private readonly List<FloatingAiBarState> _aiBarStates = [];
    private Func<CancellationToken, Task<string?>>? _defaultDestinationParent;
    private Func<DeveloperProjectReference, CancellationToken, Task>? _stacksPublisher;
    private readonly HashSet<Guid> _unsupportedStacks = [];

    internal void SetStacksUnavailable(Guid project, bool unavailable)
    {
        lock (_gate)
        {
            if (unavailable) _unsupportedStacks.Add(project);
            else _unsupportedStacks.Remove(project);
        }
    }
    private Func<DeveloperProjectReference, string, CancellationToken, Task<string>>? _stacksNavigator;
    internal HomeNativeWindowsComposition? StarterOwner { get; set; }
    private DeveloperProjectCatalog? _templateCatalog;
    private DeveloperProjectTemplateMaterializer? _templateMaterializer;
    private readonly object _gate = new();
    private readonly Border _view = new();
    private readonly List<DeveloperProjectWorkbenchPage> _workbenches = [];
    private IBuildBorrowedResources? _borrowed;
    private Task? _initialization, _close, _admission;
    private DeveloperProjectWorkbenchPage? _page;
    private DeveloperSavedProjectsPage? _landing;
    private AppContentAddress _address;
    private long _projectOpenGeneration;
    private readonly string _routeTimingId = Guid.NewGuid().ToString("N");
    private volatile bool _published, _closing, _workbenchMode;

    private readonly CuiThemePreferenceContext? _interfaceTheme;
    private readonly BuildProjectStartPreferences? _startPreferences;

    internal BuildBrowseAppContentSession(BrowseAppContentRequest request, BuildBrowseAppContentAddress location,
        IDeveloperWorkspaceStore workspaces, DeveloperTaskWorkspaceService development,
        TaskExecutionCoordinator canonical, DeveloperProjectWorkbenchPageFactory factory,
        SpaceRegistry spaces, SpaceDevelopmentReferenceCatalog catalog,
        CancellationTokenSource lifetime, Func<BrowseNavigationIntent, Task, bool>? queueNavigation,
        CuiThemePreferenceContext? interfaceTheme = null, IVersionedSettingsStore? startSettings = null)
    {
        // The catalogue and canonical resolver must observe the same metadata producer.
        // Equal project IDs from different stores are not a valid composition.
        if (!development.IsBoundToOriginalWorkspaceStore(workspaces))
            throw new ArgumentException("Build requires the original canonical development workspace store.", nameof(workspaces));
        _request = request; _location = location; _address = request.Address;
        _workspaces = workspaces; _development = development; _canonical = canonical; _factory = factory;
        _spaces = spaces ?? throw new ArgumentNullException(nameof(spaces));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _queueNavigation = queueNavigation;
        _interfaceTheme = interfaceTheme;
        _lifetime = lifetime; _token = lifetime.Token;
        _startPreferences = startSettings is null ? null : new BuildProjectStartPreferences(
            startSettings, request.ProfileId, RevalidateHomeProfileAsync);
    }

    // Settings, context reads and final guarded commits may resume off the UI thread. The SAME
    // borrowed route still owns every actual profile/readiness check and its settlement.
    private Task RevalidateHomeProfileAsync(CancellationToken token)
    {
        async Task RevalidateOnUiAsync()
        {
            DemandAlive(); token.ThrowIfCancellationRequested();
            await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);
            DemandAlive(); token.ThrowIfCancellationRequested();
        }
        return Dispatcher.UIThread.CheckAccess() ? RevalidateOnUiAsync()
            : Dispatcher.UIThread.InvokeAsync<Task>(RevalidateOnUiAsync).GetTask().Unwrap();
    }

    /// <summary>Attaches the borrowed native route resources LAST, after session construction. This
    /// is non-throwing so a route acquired after the session is always retained by this session, the
    /// external owner that drains its cleanup on close (no leak, no block/detach).</summary>
    internal void AttachBorrowed(IBuildBorrowedResources borrowed)
    {
        ArgumentNullException.ThrowIfNull(borrowed);
        lock (_gate) { if (_borrowed is not null && !ReferenceEquals(_borrowed, borrowed)) throw new InvalidOperationException("Build borrowed resources were already attached."); _borrowed = borrowed; }
    }

    /// <summary>Attaches the genuine manual (no-AI) project creation agent. It registers a fresh
    /// canonical workspace/project from a selected existing Files folder through the real setup
    /// owners and returns the saved reference for the SAME manual-open path. The landing exposes a
    /// typed create action only when this agent is present.</summary>
    internal void AttachManualEntryAgent(Func<string, CancellationToken, Task<DeveloperProjectReference>> agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        lock (_gate) _manualEntryAgent = agent;
    }

    /// <summary>Attaches the template route to the same manual registration and workbench owners.
    /// The template payload supplies source text only; registration uses the existing Home/Files
    /// setup journal and every file is later created by the workbench's distinct reviewed CREATE.</summary>
    internal void AttachTemplateProjectAgents(DeveloperProjectCatalog catalog,
        DeveloperProjectTemplateMaterializer materializer,
        Func<string, DeveloperProjectTemplateMaterialization, CancellationToken, Task<DeveloperProjectReference>> register,
        Func<DeveloperProjectReference, DeveloperProjectTemplateMaterialization, Task> open,
        Func<Control, string, bool, CancellationToken, Task<string?>>? prepareProjectDestination = null,
        Func<CancellationToken, Task<string?>>? defaultDestinationParent = null)
    {
        ArgumentNullException.ThrowIfNull(catalog); ArgumentNullException.ThrowIfNull(materializer);
        ArgumentNullException.ThrowIfNull(register); ArgumentNullException.ThrowIfNull(open);
        lock (_gate)
        {
            _templateCatalog = catalog; _templateMaterializer = materializer;
            _templateEntryAgent = register; _templateOpenAgent = open;
            _prepareProjectDestination = prepareProjectDestination;
            _defaultDestinationParent = defaultDestinationParent;
        }
    }

    /// <summary>Attaches the shared Home/Dulche AI-bar factory when the composition
    /// provides one. Absent factory means no bar is bound (the workbench's autonomous
    /// mission panel remains the agent path); the bar is never faked locally.</summary>
    internal void AttachSharedAiBarFactory(IAppAiCoordinatorFactory? factory)
    {
        lock (_gate) _aiBarFactory = factory;
    }

    internal DesktopCloudModels? CloudModels { get; set; }
    internal Func<string, bool>? DestinationAvailable { get; set; }
    internal IDeveloperToolOwner? ToolOwner { get; set; }
    internal DeveloperWorkforceSession.Worktree? LinkedTeam { get; set; }

    internal void AttachSharedAiBarFactoryProvider(Func<CancellationToken, Task<IAppAiCoordinatorFactory?>>? provider)
    {
        lock (_gate) _aiBarFactoryProvider = provider;
    }

    internal async Task<IAppAiCoordinatorFactory?> ResolveAiFactoryAsync(CancellationToken token)
    {
        IAppAiCoordinatorFactory? factory;
        lock (_gate) factory = _aiBarFactory;
        if (factory is null)
        {
            lock (_gate) _aiBarFactoryResolution ??= _aiBarFactoryProvider?.Invoke(token);
            Task<IAppAiCoordinatorFactory?>? resolution;
            lock (_gate) resolution = _aiBarFactoryResolution;
            if (resolution is not null)
            {
                try { factory = await resolution.ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch { factory = null; } // Composition piece unavailable: bar stays honestly absent.
            }
            if (factory is not null) lock (_gate) _aiBarFactory = factory;
        }
        return factory;
    }

    private async Task BindSharedAiBarIfAvailableAsync(DeveloperProjectWorkbenchPage page, CancellationToken token)
    {
        var factory = await ResolveAiFactoryAsync(token).ConfigureAwait(false);
        if (factory is null) return;
        try
        {
            if (ContextFor(page) is not { } context) return;
            var state = factory.Create(context,
                new DeveloperAppAiActions(
                    page.ExecuteSharedAiOpenFileAsync,
                    page.SharedAiInspectJson,
                    page.ExecuteSharedAiRefreshPreviewAsync));
            lock (_gate) _aiBarStates.Add(state);
            // BindSharedAiBar verifies UI-thread access; the factory resolution above
            // may continue off-thread, so marshal the bind itself. Any fault here
            // leaves the bar honestly absent rather than failing project open.
            await Dispatcher.UIThread.InvokeAsync(() => page.BindSharedAiBar(state, factory, context, CloudModels)).GetTask().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { /* Shared bar unavailable in this session; workbench remains fully usable. */ }
    }

    internal void AttachGitEnrollment(HomeDeveloperGitEnrollmentReview owner, Func<string, CancellationToken, Task<bool>> present)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(present);
        lock (_gate) _gitEnrollment = (owner, present);
    }

    internal void AttachSourceReviewPresenter(Func<string, CancellationToken, Task> presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        lock (_gate) _presentSourceReview = presenter;
    }

    /// <summary>Attaches the Files-to-Stacks publisher callback. It runs only after a
    /// template project's reviewed files were actually created, so the published
    /// Stack captures the created source exactly. It grants nothing by itself.</summary>
    internal void AttachStacksPublisher(Func<DeveloperProjectReference, CancellationToken, Task> publisher)
    {
        ArgumentNullException.ThrowIfNull(publisher);
        lock (_gate) _stacksPublisher = publisher;
    }

    /// <summary>Canonical Build-to-Stacks opener supplied by the same host that owns the
    /// Files/Stacks registrations. It opens only this already-registered project's Stacks
    /// folder, rechecks the current actor/revision before and after, and never grants reads.</summary>
    internal void AttachStacksNavigator(Func<DeveloperProjectReference, string, CancellationToken, Task<string>> navigator)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        lock (_gate) _stacksNavigator = navigator;
    }

    private Func<DeveloperProjectReference, CancellationToken, Task<string>> StacksOpener()
    {
        return async (reference, caller) =>
        {
            DemandAlive();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
            var token = linked.Token;
            await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token).ConfigureAwait(false);
            DemandAlive(); token.ThrowIfCancellationRequested();
            var resolved = await _development.ResolveAsync(reference, token).ConfigureAwait(false);
            if (!resolved.Succeeded || resolved.Value is not { } project || project.Reference != reference)
                return "This saved project changed and could not be resolved for Stacks. No project was opened.";
            Func<DeveloperProjectReference, string, CancellationToken, Task<string>>? navigator;
            lock (_gate) navigator = _stacksNavigator;
            if (navigator is null)
                return "Stacks navigation is unavailable in this window. Open Files, select the registered project folder and choose Open in Stacks.";
            var message = await navigator(project.Reference, project.Project.Name, token).ConfigureAwait(false);
            DemandAlive();
            return message;
        };
    }

    private IBuildBorrowedResources Borrowed
    {
        get { lock (_gate) return _borrowed ?? throw new InvalidOperationException("The Build borrowed native resources are not attached."); }
    }

    private Func<string, CancellationToken, Task<DeveloperProjectReference>>? ManualEntryAgent
    {
        get { lock (_gate) return _manualEntryAgent; }
    }

    public AppContentAddress Address { get { lock (_gate) return _address; } }
    public string Title => _location.DocumentPath is { } source ? "Build · " + source : "Build";
    public string IconKey => "code";
    public event EventHandler? StateChanged;

    public bool IsPublicationCurrent
    {
        get
        {
            lock (_gate)
            {
                return _published && !_closing && !_token.IsCancellationRequested
                    && OriginalInitialization is { IsCompletedSuccessfully: true }
                    && (_workbenchMode
                        ? _page is { } page && page.OriginalHost is not null
                        : _landing is not null);
            }
        }
    }
    public bool CanRetireOriginalView => OriginalClose is { IsCompletedSuccessfully: true };

    public Task? OriginalInitialization { get { lock (_gate) return _initialization; } }
    public Task? OriginalClose { get { lock (_gate) return _close; } }

    public bool OwnsContentColumn => true;
    public Control OriginalNativeView
    {
        get
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsPublicationCurrent) throw new InvalidOperationException("The original Build workbench has not completed admission.");
            // Fast shallow live-view guard gated by current publication. The genuine retained async
            // revalidation contract is used around awaited acquisition/publication (not here, where
            // a synchronous accessor cannot await).
            Borrowed.CheckOriginalAppContentProfile(_request.ProfileId);
            return _view;
        }
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_initialization is not null) return _initialization;
            DemandAlive();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _initialization = InitializeDriverAsync(gate.Task, cancellationToken, Stopwatch.GetTimestamp());
            gate.SetResult(); return _initialization;
        }
    }

    private async Task InitializeDriverAsync(Task gate, CancellationToken caller, long started)
    {
        await gate.ConfigureAwait(false);
        try
        {
            var dispatch = Dispatcher.UIThread.InvokeAsync<Task>(() =>
            {
                BuildRouteTiming.Log.Mark(_routeTimingId, "initialization-ui-dispatched", started);
                return InitializeOnUiAsync(caller);
            }).GetTask();
            var work = await dispatch.ConfigureAwait(false);
            await work.ConfigureAwait(false);
            BuildRouteTiming.Log.Mark(_routeTimingId, "initialization-completed", started);
        }
        catch (OperationCanceledException)
        {
            BuildRouteTiming.Log.Mark(_routeTimingId, "initialization-cancelled", started);
            throw;
        }
        catch
        {
            BuildRouteTiming.Log.Mark(_routeTimingId, "initialization-failed", started);
            throw;
        }
    }

    private async Task InitializeOnUiAsync(CancellationToken caller)
    {
        Dispatcher.UIThread.VerifyAccess();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        var token = linked.Token;
        DemandAlive(); token.ThrowIfCancellationRequested();

        // Admit the genuine same-process Home/Files shell (no Files UI) and retain/join its
        // ORIGINAL task. A non-blank profile label is never authorization by itself.
        var phase = Stopwatch.GetTimestamp();
        _admission = Borrowed.AdmitOriginalShellInitializationAsync(token);
        await _admission;
        phase = BuildRouteTiming.Log.Mark(_routeTimingId, "shell-admission", phase);
        await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);
        phase = BuildRouteTiming.Log.Mark(_routeTimingId, "shell-revalidation", phase);
        DemandAlive(); token.ThrowIfCancellationRequested();

        // Normal Build landing: present the real saved-project picker. Selecting a saved project
        // transitions this session to the real compiled-CUI workbench via OpenExistingProjectAsync.
        if (_location.ProjectReference is null)
        {
            var readiness = Borrowed.BorrowOriginalHomeReadiness();
            var demandJoin = () => Borrowed.DemandOriginalHomeJoin();
            DeveloperSavedProjectsPage? retained = null;
            var landing = new DeveloperSavedProjectsPage(_catalog, _spaces, readiness, demandJoin,
                OpenExistingProjectAsync,
                OpenExistingSpaceAsync,
                _workspaces,
                OpenExistingManualProjectAsync,
                _token, _token,
                actual => { if (retained is not null && !ReferenceEquals(retained, actual)) throw new InvalidOperationException("The Build landing factory acquired multiple different partial pages."); retained = actual; _landing = actual; },
                ManualEntryAgent, _templateCatalog, _templateMaterializer,
                _templateEntryAgent, _templateOpenAgent, _prepareProjectDestination,
                _defaultDestinationParent);
            if (!ReferenceEquals(retained, landing))
                throw new InvalidOperationException("The SAME Build landing page was not retained before publication.");
            landing.StarterOwner = StarterOwner;
            landing.StarterProfile = _request.ProfileId;
            landing.RouteTimingId = _routeTimingId;
            phase = BuildRouteTiming.Log.Mark(_routeTimingId, "landing-construction", phase);
            await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);
            phase = BuildRouteTiming.Log.Mark(_routeTimingId, "landing-prepublication-revalidation", phase);
            _view.Child = landing;
            landing.BindInterfaceTheme(_interfaceTheme);
            landing.BindStacksNavigator(StacksOpener());
#if !ANDROID
            if (_queueNavigation != null && DestinationAvailable is { } available)
            {
                if (available("dev")) landing.OpenSites = settlement => OpenDestinationAsync("9to1://dev/sites", settlement);
                if (available("games")) landing.OpenGames = settlement => OpenDestinationAsync("9to1://games", settlement);

                async Task OpenDestinationAsync(string route, Task settlement)
                {
                    Dispatcher.UIThread.VerifyAccess();
                    DemandAlive();
                    var address = AppContentAddress.Parse(route);
                    await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, _token);
                    DemandAlive();
                    if (!ReferenceEquals(_landing, landing) || _workbenchMode || !IsPublicationCurrent ||
                        !available(address.Authority) || !_queueNavigation(
                            new BrowseNavigationIntent(_request.TabId, address, OpenInNewTab: true), settlement))
                        throw new InvalidOperationException("This destination is no longer available in the current workspace.");
                }
            }
#endif
            landing.WorktreeTeam = LinkedTeam;
            if (_startPreferences is { } preferences) landing.ConfigureStartPreferences(preferences);
            await landing.ActivateAsync(token);
            phase = BuildRouteTiming.Log.Mark(_routeTimingId, "landing-activation", phase);
            await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);
            DemandAlive(); token.ThrowIfCancellationRequested();
            _published = true;
            BuildRouteTiming.Log.Mark(_routeTimingId, "landing-final-revalidation", phase);
            CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { StateChanged?.Invoke(this, EventArgs.Empty); return true; });
            return;
        }

        if (_location.IsManualProject)
        {
            // Restore through exactly the same no-AI path as selecting this saved project.
            // The address supplies identity only; it does not replay template imports or commands.
            try
            {
                await OpenExistingManualProjectCoreAsync(_location.ProjectReference, token, documentPath: _location.DocumentPath,
                    restoredExplorer: _location.DocumentPath is null);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || _closing)
            {
                // Expected close/startup retirement canceled a pending restore or approval
                // wait. The actual presentation owner is drained by the enclosing close.
                return;
            }
            return;
        }

        if (_location.TaskId == Guid.Empty || _location.ExecutionId == Guid.Empty || _location.ContextId == Guid.Empty)
            throw new UnauthorizedAccessException("Build project-open requires the exact canonical Task/Run/context.");

        var openGeneration = BeginProjectOpen(token);
        var reference = _location.ProjectReference;
        var resolved = await ResolveAsync(reference, token);
        DemandCurrentProjectOpen(openGeneration, token);
        await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);

        var snapshot = await _canonical.GetAsync(_location.TaskId, token);
        DemandCurrentProjectOpen(openGeneration, token);
        if (snapshot is null)
            throw new UnauthorizedAccessException("The canonical Task for this Build project is unavailable.");
        if (snapshot.ExecutionId != _location.ExecutionId || snapshot.ContextId != _location.ContextId)
            throw new UnauthorizedAccessException("The requested Task/Run/context does not match the current canonical Task.");
        await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);

        await AcquireWorkbenchAsync(resolved, snapshot, openGeneration, token, _location.DocumentPath);
    }

    /// <summary>Acquires the real compiled-CUI workbench for the exact resolved canonical project and
    /// Task/Run/context. EVERY acquired candidate (including one that fails activation) is retained
    /// as an owner and drained at close; the published live page is set only after successful
    /// activation and the visible swap, so a failed activation keeps the prior usable landing.</summary>
    private async Task<DeveloperProjectWorkbenchPage> AcquireWorkbenchAsync(DeveloperResolvedProject resolved,
        TaskExecutionSnapshot snapshot, long openGeneration, CancellationToken token, string? documentPath = null)
    {
        var address = documentPath is null
            ? BuildBrowseAppContentAddress.For(resolved.Reference, snapshot.TaskId, snapshot.ExecutionId, snapshot.ContextId)
            : BuildBrowseAppContentAddress.ForTaskDocument(resolved.Reference, snapshot.TaskId, snapshot.ExecutionId, snapshot.ContextId, documentPath);
        DemandCurrentProjectOpen(openGeneration, token);
        var readiness = Borrowed.BorrowOriginalHomeReadiness();
        DeveloperProjectWorkbenchPage? retained = null;
        var page = _factory.CreateOriginal(resolved, snapshot,
            p => new BuildWorkbenchReadiness(p, readiness),
            actual =>
            {
                if (retained is not null && !ReferenceEquals(retained, actual))
                    throw new InvalidOperationException("The Build workbench factory acquired multiple different partial pages.");
                retained = actual; RetainWorkbench(actual); // Retained at constructor capture, before later publication can throw.
            },
            token);
        if (!ReferenceEquals(retained, page))
            throw new InvalidOperationException("The SAME Build workbench page was not retained before publication.");
        page.BindInterfaceTheme(_interfaceTheme);
#if HAVEN_OPERATION_LIVE
        page.BindOperationLiveOutcome();
#endif
        // BUI-01: Haven owns the only document tab strip on this route too. Opening
        // another source queues a new Haven tab for the exact Task document; this
        // page instance opens only its bound document in place.
        if (_queueNavigation is not null)
        {
            page.BindHavenSourceDocuments(documentPath, (project, relativePath, settlement) =>
            {
                Dispatcher.UIThread.VerifyAccess();
                DemandAlive();
                if (!ReferenceEquals(_page, page) || !IsPublicationCurrent) return false;
                Borrowed.CheckOriginalAppContentProfile(_request.ProfileId);
                return _queueNavigation(new BrowseNavigationIntent(_request.TabId,
                    BuildBrowseAppContentAddress.ForTaskDocument(project, snapshot.TaskId, snapshot.ExecutionId, snapshot.ContextId, relativePath), OpenInNewTab: true), settlement);
            }, null);
        }
        else if (documentPath is not null)
            throw new InvalidOperationException("This Build host cannot open a Haven source tab.");
        page.BindStacksNavigator(StacksOpener());
        if (ToolOwner is { } tools) page.BindDeveloperTools(tools);
        page.BindAnnotationProfile(_request.ProfileId);
        await page.BindProjectLayoutAsync(_startPreferences, token);
        await BindSharedAiBarIfAvailableAsync(page, token);
        await page.ActivateAsync(token);
        if (documentPath is not null)
        {
            if (!page.TrySetValue("SourcePath", documentPath))
                throw new InvalidOperationException("The source tab could not prepare its exact file.");
            await page.DispatchAsync("dev.open-source", null, token);
            if (_closing) return page;
            DemandCurrentProjectOpen(openGeneration, token);
        }
        await RevalidateProjectOpenAsync(resolved.Reference, openGeneration, token);
        PublishWorkbench(page, address, openGeneration, token);
        return page;
    }

    private long BeginProjectOpen(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        DemandAlive(); token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_page is { HasUnsavedWork: true })
                throw new InvalidOperationException("Keep the current project open until its unsaved or pending work is settled.");
            return ++_projectOpenGeneration;
        }
    }

    private void DemandCurrentProjectOpen(long generation, CancellationToken token)
    {
        DemandAlive(); token.ThrowIfCancellationRequested();
        lock (_gate)
            if (_projectOpenGeneration != generation)
                throw new InvalidOperationException("A different project open was selected; the earlier project was not published.");
    }

    private async Task RevalidateProjectOpenAsync(DeveloperProjectReference reference, long generation, CancellationToken token)
    {
        DemandCurrentProjectOpen(generation, token);
        // Activation/readiness can await. Refuse saved project/root/repository metadata that became
        // stale during that wait, then revalidate the genuine borrowed actor before the visible swap.
        await ResolveAsync(reference, token);
        DemandCurrentProjectOpen(generation, token);
        await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);
        DemandCurrentProjectOpen(generation, token);
    }

    private void PublishWorkbench(DeveloperProjectWorkbenchPage page, AppContentAddress address,
        long generation, CancellationToken token, bool restoredExplorer = false)
    {
        Dispatcher.UIThread.VerifyAccess();
        DemandCurrentProjectOpen(generation, token);
        var previousPage = _page;
        if (previousPage is { HasUnsavedWork: true })
            throw new InvalidOperationException("The current project acquired unsaved or pending work; its view has been retained.");
        var previousView = _view.Child;
        try
        {
            _view.Child = page;
            DemandCurrentProjectOpen(generation, token);
            lock (_gate)
            {
                DemandCurrentProjectOpen(generation, token);
                _page = page;
                _address = address;
                _workbenchMode = true;
                _published = true;
            }
        }
        catch
        {
            if (ReferenceEquals(_view.Child, page)) _view.Child = previousView;
            throw;
        }
        previousPage?.Deactivate();
#if HAVEN_OPERATION_LIVE
        if (previousPage is not null && _operationLiveTargets.TryGetValue(previousPage, out var previousTarget))
            previousTarget.Deactivate();
#endif
        // The host persists the address observed from this same successful publication.
        CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { StateChanged?.Invoke(this, EventArgs.Empty); return true; });
        if (_presentSourceReview is { } presenter && _location.DocumentPath is null)
            page.ArmOriginalExplorerAfterPublication(presenter, restoredExplorer);
    }

    private void RetainWorkbench(DeveloperProjectWorkbenchPage page)
    {
        lock (_gate) { if (!_workbenches.Contains(page)) _workbenches.Add(page); }
    }

    private Task OpenExistingProjectAsync(SpaceDeveloperView view)
    {
        DemandAlive();
        ArgumentNullException.ThrowIfNull(view);
        return Dispatcher.UIThread.InvokeAsync<Task>(() => OpenExistingProjectCoreAsync(view, _token)).GetTask().Unwrap();
    }

    private async Task OpenExistingProjectCoreAsync(SpaceDeveloperView view, CancellationToken caller)
    {
        Dispatcher.UIThread.VerifyAccess();
        DemandAlive();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        var token = linked.Token;
        var snapshot = view.Task.Snapshot ?? throw new InvalidOperationException("The saved task snapshot is required.");
        if (snapshot.TaskId != view.Link.TaskId || snapshot.ExecutionId != view.Link.ExecutionId ||
            snapshot.ContextId != view.ContextReferenceId)
            throw new InvalidDataException("The saved task context does not match its recorded reference.");
        var openGeneration = BeginProjectOpen(token);
        // Revalidate the real coordinator still agrees before opening the workbench.
        var current = await _canonical.GetAsync(view.Link.TaskId, token);
        DemandCurrentProjectOpen(openGeneration, token);
        if (current is null || current.ExecutionId != view.Link.ExecutionId || current.ContextId != view.ContextReferenceId)
            throw new UnauthorizedAccessException("The canonical Task for this saved project changed; refresh the saved entry.");
        await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);

        // Swap to the real workbench only after successful activation. Deactivate the picker here;
        // its full retirement happens at session close (never from inside its own callback).
        var openedPage = await AcquireWorkbenchAsync(view.Project, snapshot, openGeneration, token);
        try
        {
            await RecordSuccessfulOpenAsync(BuildProjectStartIdentity.ForTask(
                view.Space.Id, view.ContextReferenceId, view.Link.Project), openedPage, token);
        }
        finally { if (_landing is { } landing) landing.Deactivate(); }
    }

    /// <summary>Manual (no-AI) open of a normally saved project. It resolves the REAL workspace-
    /// store identity (no Task/Run/context/model, no generation, no fabricated context) and opens the
    /// SAME compiled-CUI workbench in manual mode. Read/tree/search operate on the actual saved root;
    /// edits and process execution retain their separate original Home/Files approval owners.</summary>
    private Task OpenExistingManualProjectAsync(DeveloperProjectReference reference)
    {
        DemandAlive();
        ArgumentNullException.ThrowIfNull(reference);
        return Dispatcher.UIThread.InvokeAsync<Task>(() => OpenExistingManualProjectCoreAsync(reference, _token)).GetTask().Unwrap();
    }

    private async Task OpenExistingManualProjectCoreAsync(DeveloperProjectReference reference, CancellationToken caller,
        DeveloperProjectTemplateMaterialization? template = null, string? documentPath = null, bool restoredExplorer = false)
    {
        Dispatcher.UIThread.VerifyAccess();
        DemandAlive();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        var token = linked.Token;
        var address = documentPath is null ? BuildBrowseAppContentAddress.ForManual(reference) : BuildBrowseAppContentAddress.ForManualDocument(reference, documentPath);
        var openGeneration = BeginProjectOpen(token);
        await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);
        DemandCurrentProjectOpen(openGeneration, token);
        var resolved = await ResolveAsync(reference, token);
        DemandCurrentProjectOpen(openGeneration, token);
        await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);
        var openedPage = await AcquireManualWorkbenchAsync(resolved, address, openGeneration, token, template, documentPath, restoredExplorer);
        if (_closing) return;
        try { await RecordSuccessfulOpenAsync(BuildProjectStartIdentity.ForManual(reference), openedPage, token); }
        finally { if (_landing is { } landing) landing.Deactivate(); }
    }

    private async Task RecordSuccessfulOpenAsync(BuildProjectStartIdentity identity,
        DeveloperProjectWorkbenchPage openedPage, CancellationToken token)
    {
        if (_startPreferences is null) return;
        try { await _startPreferences.RecordOpenedAsync(identity, token); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            // Acquisition already succeeded. Keep the published workbench and retain the
            // metadata failure in the originating action; never repeat an open or CREATE.
            const string message = "The project opened, but its Recent entry could not be saved.";
            if (ReferenceEquals(_page, openedPage) && IsPublicationCurrent)
            {
                try { await openedPage.ReportOpenedMetadataFailureAsync(message + " " + error.Message); }
                catch (Exception publicationError)
                { throw new AggregateException(message, error, publicationError); }
            }
            throw new InvalidOperationException(message, error);
        }
    }

    /// <summary>Acquires the SAME compiled-CUI workbench in manual mode for the exact resolved saved
    /// project. Every acquired candidate (including a failed activation) is retained and drained at
    /// close; the published live page is set only after successful activation and swap.</summary>
    private async Task<DeveloperProjectWorkbenchPage> AcquireManualWorkbenchAsync(DeveloperResolvedProject resolved,
        AppContentAddress address, long openGeneration, CancellationToken token,
        DeveloperProjectTemplateMaterialization? template = null, string? documentPath = null, bool restoredExplorer = false)
    {
        DemandCurrentProjectOpen(openGeneration, token);
        var readiness = Borrowed.BorrowOriginalHomeReadiness();
        DeveloperProjectWorkbenchPage? retained = null;
        var page = _factory.CreateManual(resolved,
            p => new BuildWorkbenchReadiness(p, readiness),
            actual =>
            {
                if (retained is not null && !ReferenceEquals(retained, actual))
                    throw new InvalidOperationException("The Build manual workbench factory acquired multiple different partial pages.");
                retained = actual; RetainWorkbench(actual);
            },
            token);
        if (!ReferenceEquals(retained, page))
            throw new InvalidOperationException("The SAME Build manual workbench page was not retained before publication.");
        page.BindInterfaceTheme(_interfaceTheme);
#if HAVEN_OPERATION_LIVE
        page.BindOperationLiveOutcome();
#endif
        if (_queueNavigation is not null)
        {
            page.BindHavenSourceDocuments(documentPath, (project, relativePath, settlement) =>
            {
                Dispatcher.UIThread.VerifyAccess();
                DemandAlive();
                if (!ReferenceEquals(_page, page) || !IsPublicationCurrent) return false;
                Borrowed.CheckOriginalAppContentProfile(_request.ProfileId);
                return _queueNavigation(new BrowseNavigationIntent(_request.TabId,
                    BuildBrowseAppContentAddress.ForManualDocument(project, relativePath), OpenInNewTab: true), settlement);
            }, documentPath is null ? null : _presentSourceReview);
        }
        else if (documentPath is not null)
            throw new InvalidOperationException("This Build host cannot open a Haven source tab.");
        page.BindStacksNavigator(StacksOpener());
        if (ToolOwner is { } tools) page.BindDeveloperTools(tools);
        page.BindAnnotationProfile(_request.ProfileId);
        await page.BindProjectLayoutAsync(_startPreferences, token);
        if (documentPath is null && _gitEnrollment is { } enrollment)
            await page.BindOriginalGitEnrollmentAsync(enrollment.Owner, enrollment.Present,
                next => PublishOriginalGitEnrollmentAddress(page, resolved.Reference, next), token);
        await BindSharedAiBarIfAvailableAsync(page, token);
        await page.ActivateAsync(token);
        DemandCurrentProjectOpen(openGeneration, token);
        if (documentPath is not null)
        {
            if (!page.TrySetValue("SourcePath", documentPath))
                throw new InvalidOperationException("The source tab could not prepare its exact file.");
            await page.DispatchAsync("dev.open-source", null, token);
            if (_closing) return page;
            DemandCurrentProjectOpen(openGeneration, token);
        }
        if (template is not null)
        {
            try { await page.CreateTemplateProjectFilesAsync(template, token, _presentSourceReview); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) when (page.HasRetainedTemplateImportFailure)
            {
                // Keep the UI open on the same saved project so its exact partial CREATE result
                // is visible. The page's retained original import task owns and surfaces this
                // exception again during close/drain; unretained startup errors propagate.
            }
        }
        if (template is not null && !page.HasRetainedTemplateImportFailure)
        {
            Func<DeveloperProjectReference, CancellationToken, Task>? publisher;
            lock (_gate) publisher = _stacksPublisher;
            if (publisher is not null)
                await publisher(resolved.Reference, token);
        }
        bool unavailable;
        lock (_gate) unavailable = _unsupportedStacks.Contains(resolved.Reference.ProjectId);
        if (unavailable)
            await page.ReportStacksUnavailableAsync();
        if (template is { ProviderId: "9to1.starters", TemplateId: "start-ai" } && !page.HasRetainedTemplateImportFailure)
        {
            var brief = template.Files.Single(file => file.RelativePath == "PROJECT-BRIEF.md").Text;
            if (!page.TrySetValue("MissionObjective", brief)) throw new InvalidOperationException("Could not populate the AI project objective.");
            await page.DispatchAsync("dev.layout.mission", null, token);
        }
        await RevalidateProjectOpenAsync(resolved.Reference, openGeneration, token);
#if HAVEN_OPERATION_LIVE
        await BindOperationLiveTestAsync(page, resolved, openGeneration, token);
#endif
        PublishWorkbench(page, address, openGeneration, token, restoredExplorer);
        return page;
    }

    private void PublishOriginalGitEnrollmentAddress(DeveloperProjectWorkbenchPage page, DeveloperProjectReference before,
        DeveloperProjectReference after)
    {
        Dispatcher.UIThread.VerifyAccess();
        DemandAlive();
        Borrowed.CheckOriginalAppContentProfile(_request.ProfileId);
        if (!ReferenceEquals(_page, page) || !IsPublicationCurrent || after.WorkspaceId != before.WorkspaceId ||
            after.ProjectId != before.ProjectId || after.RootId != before.RootId ||
            before.RepositoryBindingId is not null || after.RepositoryBindingId is null)
            throw new UnauthorizedAccessException("The original Build project tab retired before its Git link appeared.");
        var next = BuildBrowseAppContentAddress.ForManual(after);
        lock (_gate) _address = next;
        CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { StateChanged?.Invoke(this, EventArgs.Empty); return true; });
    }

    internal Task OpenExistingManualTemplateProjectAsync(DeveloperProjectReference reference,
        DeveloperProjectTemplateMaterialization materialization)
    {
        DemandAlive(); ArgumentNullException.ThrowIfNull(reference); ArgumentNullException.ThrowIfNull(materialization);
        return Dispatcher.UIThread.InvokeAsync<Task>(() =>
            OpenExistingManualProjectCoreAsync(reference, _token, materialization)).GetTask().Unwrap();
    }

    /// <summary>Genuine host Spaces navigation for the saved-reference picker's Open Space action.
    /// The <paramref name="settlement"/> is the picker's ACTUAL admitted original action settlement
    /// (completed only when the real open action resolves), passed UNCHANGED to the host driver,
    /// which awaits it. This action returns immediately after the host accepts and never awaits its
    /// own encompassing navigation settlement.</summary>
    private Task OpenExistingSpaceAsync(Guid spaceId, Task settlement)
    {
        DemandAlive();
        if (spaceId == Guid.Empty) throw new ArgumentException("A real Space id is required.");
        ArgumentNullException.ThrowIfNull(settlement);
        return Dispatcher.UIThread.InvokeAsync<Task>(() => OpenExistingSpaceCoreAsync(spaceId, settlement, _token)).GetTask().Unwrap();
    }

    private async Task OpenExistingSpaceCoreAsync(Guid spaceId, Task settlement, CancellationToken caller)
    {
        Dispatcher.UIThread.VerifyAccess();
        DemandAlive();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        var token = linked.Token;
        await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);
        token.ThrowIfCancellationRequested();
        if (_queueNavigation is null)
            throw new InvalidOperationException("The current host cannot open a Space from the Build landing.");
        var address = AppContentAddress.Parse("9to1://spaces/selected/" + spaceId.ToString("D"));
        // The settlement is the genuine originating open action's resolution, never a synthesized
        // completed task. The host driver retains and awaits it; we only forward it unchanged.
        bool accepted;
        try { accepted = _queueNavigation(new BrowseNavigationIntent(_request.TabId, address, OpenInNewTab: true), settlement); }
        catch { throw; }
        if (!accepted)
            throw new InvalidOperationException("The host could not accept navigation to that Space.");
        DemandAlive();
    }

    private async Task<DeveloperResolvedProject> ResolveAsync(DeveloperProjectReference reference, CancellationToken token)
    {
        // One original canonical resolution already validates the workspace shape, revision,
        // project membership/revision, root and repository against a single observed store value.
        // Reading the same workspace again in the UI route only duplicates IO and can compare
        // two different observations. The prepublication call still performs a fresh resolution.
        var phase = Stopwatch.GetTimestamp();
        var resolvedResult = await _development.ResolveAsync(reference, token);
        BuildRouteTiming.Log.Mark(_routeTimingId, "project-canonical-resolution", phase);
        if (!resolvedResult.Succeeded || resolvedResult.Value is null)
        {
            var message = resolvedResult.Error?.Message ?? "The canonical Build project could not be resolved.";
            if (resolvedResult.Error?.Code == DeveloperOperationErrorCode.RevisionConflict)
                throw new InvalidDataException(message);
            throw new UnauthorizedAccessException(message);
        }
        if (resolvedResult.Value.Reference != reference)
            throw new InvalidDataException("A different canonical Build project reference was returned.");
        return resolvedResult.Value;
    }

    public Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default)
    {
        DemandExternalJoin();
        lock (_gate)
        {
            if (_close is not null) return Task.FromResult(false);
            // Real workbench unsaved-work contract: veto only when there is unsaved/pending work.
            // Otherwise report a clean close, leaving the live view in place for the tab owner.
            if (_workbenchMode && _page is { } page && page.HasUnsavedWork) return Task.FromResult(false);
            return Task.FromResult(true);
        }
    }

    public Task CloseAndDrainAsync()
    {
        DemandExternalJoin();
        lock (_gate)
        {
            if (_close is not null) return _close;
            _closing = true; _published = false;
            // A late Recent-store result may settle before the picker has drained. The live
            // workbench must no longer expose bindings from the instant the route withdraws.
            _page?.WithdrawPublication();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseDriverAsync(gate.Task); gate.SetResult(); return _close;
        }
    }

    private async Task CloseDriverAsync(Task gate)
    {
        await gate.ConfigureAwait(false);
        var dispatch = Dispatcher.UIThread.InvokeAsync<Task>(CloseOnUiAsync).GetTask();
        var work = await dispatch.ConfigureAwait(false);
        await work.ConfigureAwait(false);
    }

    private async Task CloseOnUiAsync()
    {
        List<Exception> failures = [];
        async Task Join(Task? original) { if (original is null) return; try { await original; } catch (Exception error) { if (!failures.Any(cause => ReferenceEquals(cause, error))) failures.Add(error); } }

        // Begin retiring the actual presentation owners BEFORE canceling the session token.
        // A pending Home approval wait belongs to those owners; marking them retiring first
        // keeps expected approval cancellation attributable to the presentation close.
        if (_landing is { } retiringLanding)
            try { retiringLanding.RequestRetirement(); } catch (Exception error) { failures.Add(error); }
        DeveloperProjectWorkbenchPage[] retiringWorkbenches;
        lock (_gate) retiringWorkbenches = _workbenches.ToArray();
        foreach (var retiringWorkbench in retiringWorkbenches)
            try { retiringWorkbench.RequestRetirement(); } catch (Exception error) { failures.Add(error); }

        try { CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { _lifetime.Cancel(); return true; }); }
        catch (Exception error) { failures.Add(error); }

        // Settle the genuine admission ORIGINAL and the landing's original actions first, then drain
        // EVERY acquired workbench owner (published plus failed candidates) and re-scan after joining
        // initialization for late acquisitions. Borrowed global services stay alive.
        await Join(_admission);
        if (_landing is { } landing)
        {
            Task close; try { close = landing.CloseAndDrainAsync(); } catch (Exception error) { failures.Add(error); close = Task.CompletedTask; }
            await Join(close);
        }
        await DrainWorkbenchesAsync(failures);
        // Independently settle a faulted/canceled initialization, preserving its original errors, and
        // re-scan for workbenches acquired during settlement (final acquisition fence).
        await Join(OriginalInitialization);
        await DrainWorkbenchesAsync(failures);
        // Shared-bar states are session-owned and disposed only after every workbench
        // host that used them has drained.
        FloatingAiBarState[] aiBarStates;
        lock (_gate) aiBarStates = _aiBarStates.ToArray();
        foreach (var aiState in aiBarStates)
            try { aiState.Dispose(); } catch (Exception error) { if (!failures.Any(cause => ReferenceEquals(cause, error))) failures.Add(error); }
        try { var close = Borrowed.CloseAndDrainAsync(); await Join(close); }
        catch (Exception error) { failures.Add(error); }
        try { _lifetime.Dispose(); } catch (Exception error) { failures.Add(error); }
        if (failures.Count > 0) throw new AggregateException("The Build presentation did not retire cleanly.", failures);
    }

    /// <summary>Drains every acquired workbench (published live page plus retained candidates) exactly
    /// once. Idempotent per page: each page's close task is joined on first encounter and the page is
    /// marked drained so a re-scan never double-joins it.</summary>
    private async Task DrainWorkbenchesAsync(List<Exception> failures)
    {
        List<DeveloperProjectWorkbenchPage> drained = [];
        while (true)
        {
            DeveloperProjectWorkbenchPage[] batch;
            lock (_gate) batch = _workbenches.Where(page => !drained.Any(done => ReferenceEquals(done, page))).ToArray();
            if (batch.Length == 0) break;
            foreach (var page in batch)
            {
                Task close; try { close = page.CloseAndDrainAsync(); } catch (Exception error) { failures.Add(error); close = Task.CompletedTask; }
                await JoinClose(failures, close);
#if HAVEN_OPERATION_LIVE
                if (_operationLiveTargets.Remove(page, out var target))
                {
                    try { await JoinClose(failures, target.CloseAndDrainAsync()); }
                    catch (Exception error) { failures.Add(error); }
                }
#endif
                drained.Add(page);
            }
        }
    }

    private static async Task JoinClose(List<Exception> failures, Task close)
    {
        try { await close; }
        catch (Exception error) { if (!failures.Any(cause => ReferenceEquals(cause, error))) failures.Add(error); }
    }

    /// <summary>Genuine readiness for the exact acquired workbench page. It observes the borrowed
    /// native Home readiness and the page's real presentation/generation currency, and owns a finite
    /// retirement port independent of the page/session (no delegation back, no self-join).</summary>
    private sealed class BuildWorkbenchReadiness : ICuiSceneReadiness,
        IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard
    {
        private readonly DeveloperProjectWorkbenchPage _page;
        private readonly CuiSceneHost _host;
        private readonly ICuiSceneReadiness _borrowedHome;
        private readonly DesktopOriginalWorkLifetime _work = new(
            static () => Task.CompletedTask, static () => Task.CompletedTask);
        [ThreadStatic] private static List<BuildWorkbenchReadiness>? _sourceCallbacks;

        internal BuildWorkbenchReadiness(DeveloperProjectWorkbenchPage page, ICuiSceneReadiness borrowedHome)
        {
            ArgumentNullException.ThrowIfNull(page); ArgumentNullException.ThrowIfNull(borrowedHome);
            _page = page; _host = page.OriginalHost; _borrowedHome = borrowedHome;
        }

        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) =>
            new(_work.RunAsync(original => CheckOriginalAsync(original, cancellationToken)));

        private async Task<CuiSceneAvailability> CheckOriginalAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken caller)
        {
            var generation = _page.OriginalReadinessGeneration;
            original.BindPublicationGuard(() => _page.IsOriginalReadinessPresentationCurrent(_host, generation));
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            var token = scope.Token;
            DemandOriginal(original, token);
            // Genuine borrowed Home readiness first; never a fabricated receipt.
            var home = await original.AwaitAsync(InvokeOriginalSource(() => _borrowedHome.CheckAsync(token).AsTask()));
            DemandOriginal(original, token);
            if (!Enum.IsDefined(home.State) || string.IsNullOrWhiteSpace(home.Code) || string.IsNullOrWhiteSpace(home.Message))
                throw new InvalidDataException("The borrowed Home readiness returned invalid observation metadata.");
            if (home.State != CuiSceneAvailabilityState.Ready)
                return home;
            // Real page presentation/generation currency is also required.
            if (!_page.IsOriginalReadinessPresentationCurrent(_host, generation))
                return new(CuiSceneAvailabilityState.Unavailable, "BuildWorkbenchNotCurrent", "The Build workbench presentation is not current.");
            return new(CuiSceneAvailabilityState.Ready, "BuildWorkbenchReady", "The Build workbench source presentation is current.");
        }

        private void DemandOriginal(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); original.DemandPublication();
            if (!ReferenceEquals(_host, _page.OriginalHost)) throw new InvalidOperationException("The Build workbench host was replaced.");
            token.ThrowIfCancellationRequested(); original.DemandPublication();
        }

        private T InvokeOriginalSource<T>(Func<T> callback)
        {
            var stack = _sourceCallbacks ??= []; stack.Add(this);
            try { return callback(); }
            catch (Exception error)
            {
                if (error is OperationCanceledException) throw new AggregateException("An actual Build readiness callback faulted.", error);
                throw;
            }
            finally { stack.RemoveAt(stack.Count - 1); }
        }

        public void DemandExternalOriginalRetirementJoin()
        {
            if (_sourceCallbacks?.Any(owner => ReferenceEquals(owner, this)) == true)
                throw new InvalidOperationException("An actual Build readiness callback cannot join its encompassing retirement.");
            _work.DemandExternalClose();
        }
        public void RequestRetirement() => _work.RequestRetirement();
        public Task CloseAndDrainAsync() { DemandExternalOriginalRetirementJoin(); return _work.CloseAndDrainAsync(); }
    }

    internal void RequestRetirement() => DemandExternalJoin();
    private void DemandAlive() { ObjectDisposedException.ThrowIf(_closing, this); _token.ThrowIfCancellationRequested(); }
    private void DemandExternalJoin() => CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
}

/// <summary>Opt-in EventPipe/ETW timings for the original Build route. Durations describe
/// real phase completions, not readiness grants or click-to-render measurements. Correlation
/// IDs are ephemeral; no profile, project, source, path or exception message is emitted.</summary>
[EventSource(Name = "9to1-Build-Route")]
internal sealed class BuildRouteTiming : EventSource
{
    internal static readonly BuildRouteTiming Log = new();

    [NonEvent]
    internal long Mark(string attempt, string phase, long started)
    {
        var now = Stopwatch.GetTimestamp();
        if (IsEnabled())
            Phase(attempt, phase, (long)Stopwatch.GetElapsedTime(started, now).TotalMicroseconds,
                Dispatcher.UIThread.CheckAccess());
        return now;
    }

    [Event(1, Level = EventLevel.Informational)]
    public void Phase(string attempt, string phase, long elapsedMicroseconds, bool completedOnUiThread) =>
        WriteEvent(1, attempt, phase, elapsedMicroseconds, completedOnUiThread);
}
