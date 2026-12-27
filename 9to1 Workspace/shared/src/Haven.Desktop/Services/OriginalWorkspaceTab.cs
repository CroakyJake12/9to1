#if !ANDROID
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Views.Shell;
using HavenOS.Apps.Browse;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>A page must retain its actual initialization and close receipts,
/// gate admission synchronously and join all published work before detaching.</summary>
internal interface IOriginalWorkspacePage : IDesktopOriginalRetirementParticipant
{
    Task? OriginalInitialization { get; }
    Task? OriginalClose { get; }
    Task InitializeAsync(CancellationToken caller);
    void PublishOriginalTab(Action callback);
    bool CanPrepareOriginalBrowseClose();
}

/// <summary>Shared lifetime of an original, local, first-party workspace.
/// The registering factory retains the exact page before it starts any work.</summary>
internal sealed class OriginalWorkspaceTab : IBrowseNativeAppContentSession, IBrowseAppContentClosePreparationParticipant
{
    private readonly BrowseAppContentRequest _request;
    private readonly IServiceProvider _provider;
    private readonly HomeNativeWindowsComposition _home;
    internal delegate IOriginalWorkspacePage CreatePage(CloudflareOriginalTaskLedger ledger,
        AuthenticatedResourceActor actor, Action<IOriginalWorkspacePage> retain);
    private readonly CreatePage _create;
    private readonly CancellationToken _appLifetime, _hostLifetime, _token;
    private readonly CancellationTokenSource _lifetime;
    private readonly object _gate = new();
    private Task? _initialization, _close, _pageInitialization;
    private Exception? _retirementFailure;
    private IOriginalWorkspacePage? _page;
    private AuthenticatedResourceActor? _actor;
    private CuiSceneAvailability? _observation;
    private volatile bool _published, _closing, _closed;
    private PreparedClose? _preparation;

    internal OriginalWorkspaceTab(BrowseAppContentRequest request, IServiceProvider provider, HomeNativeWindowsComposition home,
        CancellationToken appLifetime, CancellationToken hostLifetime, string title, string iconKey, CreatePage create)
    {
        _request = request; _provider = provider; _home = home; _create = create;
        Title = title; IconKey = iconKey;
        _appLifetime = appLifetime; _hostLifetime = hostLifetime;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(appLifetime, hostLifetime); _token = _lifetime.Token;
    }
    public AppContentAddress Address => _request.Address;
    public string Title { get; }
    public string IconKey { get; }
    public event EventHandler? StateChanged;
    public Task? OriginalInitialization { get { lock (_gate) return _initialization; } }
    public Task? OriginalClose { get { lock (_gate) return _close; } }
    public bool IsPublicationCurrent => _published && !_closing && !_closed && !_token.IsCancellationRequested
        && _actor?.ProfileId == _request.ProfileId && _observation is { State: CuiSceneAvailabilityState.Ready }
        && _home.OriginalStartTask is { IsCompletedSuccessfully: true } && _home.OriginalCloseTask is null
        && _home.OriginalProcessRetirementRequestTask is null && _page is not null
        && OriginalInitialization is { IsCompletedSuccessfully: true };
    public bool CanRetireOriginalView => _closed && OriginalClose is { IsCompletedSuccessfully: true };
    public Control OriginalNativeView
    {
        get
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsPublicationCurrent || _observation is not { } observed ||
                WindowsHomeSameProcessRuntimeObservation.RevalidateBeforePublication(_provider, _home, observed).State != CuiSceneAvailabilityState.Ready)
                throw new UnauthorizedAccessException("The original workspace tab is not current.");
            return (Control)_page!;
        }
    }
    private void DemandAlive()
    {
        ObjectDisposedException.ThrowIf(_closing || _closed, this);
        _token.ThrowIfCancellationRequested();
        if (_home.OriginalCloseTask is not null || _home.OriginalProcessRetirementRequestTask is not null)
            throw new ObjectDisposedException("The original Home runtime is retiring.");
    }
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_initialization is not null) return _initialization;
            DemandAlive();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _initialization = InitializeDriverAsync(start.Task, cancellationToken); start.SetResult(); return _initialization;
        }
    }
    private async Task InitializeDriverAsync(Task start, CancellationToken caller)
    {
        await start.ConfigureAwait(false);
        var actual = await Dispatcher.UIThread.InvokeAsync<Task>(() => InitializeOnUiAsync(caller)).GetTask().ConfigureAwait(false);
        await actual.ConfigureAwait(false);
    }
    private async Task InitializeOnUiAsync(CancellationToken caller)
    {
        Dispatcher.UIThread.VerifyAccess();
        using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        var token = linked.Token;
        var originals = new CloudflareOriginalTaskLedger(); originals.BindOriginalOwner(this);
        void Demand() { DemandAlive(); token.ThrowIfCancellationRequested(); }
        void Source(Action body) => originals.Invoke(() => { Demand(); body(); return true; });
        void Retain(Task actual) { _ = originals.Track(actual); }
        async Task<AuthenticatedResourceActor> ReadActor()
        {
            var actor = await originals.AwaitAsync(originals.Invoke(() =>
                _home.Profiles.GetCurrentAsync(Source, Retain, token).AsTask()))
                ?? throw new UnauthorizedAccessException("The actual local Home actor is unavailable.");
            Demand();
            if (actor.ProfileId != _request.ProfileId || actor.AccountId is not null || actor.OrganisationId is not null ||
                string.IsNullOrWhiteSpace(actor.ActorId) || string.IsNullOrWhiteSpace(actor.AuthenticationRevision))
                throw new UnauthorizedAccessException("This workspace requires the actual original local Home profile.");
            return actor;
        }
        try
        {
            await originals.RunToOriginalSettlementAsync(async () =>
            {
                Demand();
                var actor = await ReadActor();
                var observation = await originals.AwaitAsync(originals.Invoke(() =>
                    WindowsHomeSameProcessRuntimeObservation.CheckAsync(_provider, _home, _appLifetime, _hostLifetime,
                        Source, Demand, token)));
                if (await ReadActor() != actor) throw new UnauthorizedAccessException("The original Home actor changed.");
                observation = WindowsHomeSameProcessRuntimeObservation.RevalidateBeforePublication(_provider, _home, observation);
                if (observation.State != CuiSceneAvailabilityState.Ready) throw new InvalidOperationException(observation.Message);
                Demand();
                var page = _create(originals, actor, actual =>
                {
                    if (_page is not null) throw new InvalidOperationException("The page has already been acquired.");
                    _page = actual;
                });
                if (page is not Control || !ReferenceEquals(page, _page))
                    throw new InvalidOperationException("Retain the actual workspace control before publication.");
                var initialized = _pageInitialization = originals.Invoke(() => page.InitializeAsync(token));
                await originals.AwaitAsync(initialized);
                if (!ReferenceEquals(initialized, page.OriginalInitialization))
                    throw new InvalidOperationException("The actual workspace page initialization receipt changed.");
                if (await ReadActor() != actor) throw new UnauthorizedAccessException("The Home actor changed before workspace publication.");
                observation = WindowsHomeSameProcessRuntimeObservation.RevalidateBeforePublication(_provider, _home, observation);
                if (observation.State != CuiSceneAvailabilityState.Ready) throw new InvalidOperationException(observation.Message);
                Demand();
                _actor = actor; _observation = observation;
                originals.Invoke(() =>
                {
                    page.PublishOriginalTab(() =>
                    {
                        Demand(); _published = true;
                        try { StateChanged?.Invoke(this, EventArgs.Empty); }
                        catch { _published = false; throw; }
                    });
                    return true;
                });
            });
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            Console.Error.WriteLine($"[9to1 {Title} launch failure] {failure.GetType().Name}");
            throw;
        }
    }

    private bool CanPrepare()
    {
        Dispatcher.UIThread.VerifyAccess();
        return IsPublicationCurrent && _page is { } page && page.CanPrepareOriginalBrowseClose();
    }
    public bool SupportsReversibleClosePreparation => IsPublicationCurrent;
    public Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default)
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        cancellationToken.ThrowIfCancellationRequested();
        bool PrepareOrRetireUnpublished()
        {
            // A failed startup did not present an editable view. Let the registry
            // request real cleanup; any retained page fault still prevents detachment.
            return !_closing && !_published && OriginalInitialization is { IsCompleted: true } || CanPrepare();
        }
        return Task.FromResult(Dispatcher.UIThread.CheckAccess() ? PrepareOrRetireUnpublished() : Dispatcher.UIThread.Invoke(PrepareOrRetireUnpublished));
    }
    public Task<IBrowseAppContentClosePreparation?> PrepareCloseAsync(CancellationToken cancellationToken = default)
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        IBrowseAppContentClosePreparation? Prepare()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanPrepare()) return null;
            lock (_gate) return _preparation ??= new PreparedClose(this);
        }
        return Task.FromResult(Dispatcher.UIThread.CheckAccess() ? Prepare() : Dispatcher.UIThread.Invoke(Prepare));
    }
    private sealed class PreparedClose(OriginalWorkspaceTab owner) : IBrowseAppContentClosePreparation
    {
        private bool _aborted, _accepted;
        public IBrowseAppContentSession Session => owner;
        private bool Check()
        {
            lock (owner._gate) return !_aborted && !_accepted && ReferenceEquals(owner._preparation, this) && owner.CanPrepare();
        }
        public bool IsCurrent => Dispatcher.UIThread.CheckAccess() ? Check() : Dispatcher.UIThread.Invoke(Check);
        public Task AbortAsync()
        {
            CloudflareOriginalExecutionGuard.DemandExternalJoin(owner);
            lock (owner._gate)
            {
                if (_accepted) throw new InvalidOperationException("Accepted workspace retirement cannot be aborted.");
                _aborted = true; if (ReferenceEquals(owner._preparation, this)) owner._preparation = null;
                return Task.CompletedTask;
            }
        }
        public Task BeginClose()
        {
            CloudflareOriginalExecutionGuard.DemandExternalJoin(owner);
            Task Begin()
            {
                lock (owner._gate)
                {
                    if (_accepted) return owner._close!;
                    if (!Check()) throw new InvalidOperationException("Workspace work or an unsaved draft changed; prepare again.");
                    var close = owner.CloseAndDrainAsync();
                    _accepted = true; return close;
                }
            }
            return Dispatcher.UIThread.CheckAccess() ? Begin() : Dispatcher.UIThread.Invoke(Begin);
        }
    }

    public Task CloseAndDrainAsync()
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        if (!Dispatcher.UIThread.CheckAccess()) return Dispatcher.UIThread.Invoke<Task>(CloseAndDrainAsync);
        lock (_gate)
        {
            if (_close is not null) return _close;
            // A direct legacy close must not discard a newer unsaved draft. A retiring
            // app/window still owns cleanup of its admitted operations.
            if (_published && !_token.IsCancellationRequested && !CanPrepare())
                throw new InvalidOperationException("Finish or explicitly discard your workspace draft before closing.");
            _closing = true; _published = false;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseDriverAsync(start.Task);
            // Seal the page's actual action admission synchronously on the owner
            // thread before returning the irreversible close receipt. No late click
            // may enter the old page while the asynchronous join is queued.
            try { _page?.RequestRetirement(); }
            catch (Exception cause) { _retirementFailure = cause; }
            finally { start.SetResult(); }
            return _close;
        }
    }
    private async Task CloseDriverAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var actual = await Dispatcher.UIThread.InvokeAsync<Task>(CloseOnUiAsync).GetTask().ConfigureAwait(false);
        await actual.ConfigureAwait(false);
    }
    private async Task CloseOnUiAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        var failures = new List<Exception>();
        if (_retirementFailure is { } retirementFailure) failures.Add(retirementFailure);
        try { _lifetime.Cancel(); } catch (Exception cause) { failures.Add(cause); }
        Task? pageClose = null;
        if (_page is { } page)
        {
            // Retire only this page, not the shared repository, scheduler or Home.
            try { pageClose = page.CloseAndDrainAsync(); }
            catch (Exception cause) { failures.Add(cause); }
            if (pageClose is not null && !ReferenceEquals(pageClose, page.OriginalClose))
                failures.Add(new InvalidOperationException("The actual workspace page close receipt changed."));
        }
        var startupOnly = false;
        if (pageClose is not null)
        {
            try { await pageClose; }
            catch (Exception cause)
            {
                // The diagnosed open failure is already retained by the tab.
                // Only release a never-published page when its owner proves that
                // every other operation and the clean-up itself have settled.
                startupOnly = _initialization is { IsFaulted: true } && _page is LocalWorkspaceContent local &&
                    local.CanRetireFailedInitialization(_pageInitialization, pageClose);
                if (!startupOnly) failures.Add(pageClose.Exception ?? cause);
            }
        }
        if (_initialization is { } initialization)
            try { await initialization; }
            catch (Exception cause)
            {
                if (_page is not null && !startupOnly && pageClose?.IsCompletedSuccessfully != true)
                    failures.Add(initialization.Exception ?? cause);
            }
        if (failures.Count > 0) throw new AggregateException("Workspace tab retirement did not settle cleanly.", failures);
        _lifetime.Dispose(); _closed = true; StateChanged = null;
    }
}
#endif
