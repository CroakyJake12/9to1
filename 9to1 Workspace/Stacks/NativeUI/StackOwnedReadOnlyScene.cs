using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace HavenOS.Apps.Stacks.NativeUI;

/// <summary>
/// One dedicated native mount for an already authorised original project. The caller retains
/// ownership of the project/store and must join CloseOriginalAsync before releasing them.
/// This adapter neither finds projects nor grants authority.
/// </summary>
public sealed class StackOwnedReadOnlyScene
{
    private readonly StackCuiWorkspace _workspace;
    private readonly CuiSceneHost _host;
    private readonly CuiMaterialBorder _root;
    private readonly CancellationTokenSource _authority;
    private readonly CancellationTokenRegistration _revocation;
    private readonly TaskCompletionSource _constructed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();
    private Task? _close;

    public Control View => _root;
    public Task<CuiSceneAvailability> OriginalShow { get; }

    // Called by the same original Home presentation owner on explicit file handoff.
    // This supplies Stacks custody only; the consuming app must admit its own read.
    public Task<StackBorrowedSourceSelection> CaptureSelectedSourceAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!OriginalShow.IsCompletedSuccessfully || OriginalShow.Result.State != CuiSceneAvailabilityState.Ready ||
            !_root.IsEffectivelyVisible || !ReferenceEquals(_root.Child, _host))
            throw new UnauthorizedAccessException("Open the original Stacks view and select a source file.");
        return _workspace.CaptureSelectedBorrowedSourceAsync(token);
    }

    public StackOwnedReadOnlyScene(StackNativeProject original, Guid registeredProjectId,
        ICuiSceneReadiness originalHomeReadiness, CancellationToken ownerRevocation,
        Func<CancellationToken, Task>? demandBorrowedAuthority = null, CuiThemePreferenceContext? interfaceTheme = null,
        Func<StackBorrowedSourceSelection, Task, CancellationToken, Task<string>>? openSelectedInBuild = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(originalHomeReadiness);
        if (!ownerRevocation.CanBeCanceled)
            throw new ArgumentException("An owner revocation lifetime is required.", nameof(ownerRevocation));
        ownerRevocation.ThrowIfCancellationRequested();
        var document = StackCuiWorkspace.LoadDocument();
        _authority = CancellationTokenSource.CreateLinkedTokenSource(ownerRevocation);
        try { _workspace = StackCuiWorkspace.FromBorrowedReadOnly(original, registeredProjectId, _authority.Token, demandBorrowedAuthority); }
        catch { _authority.Dispose(); throw; }

        var registry = StackNativeIcons.CreateRegistry();
        _host = new CuiSceneHost(registry);
        _root = new CuiMaterialBorder { Child = _host };
        var readiness = new StackReadiness(_workspace.OriginalInitialization, originalHomeReadiness);
        var scene = StackNativeSurface.CreateScene(_workspace, readiness, document) with
        { ThemePreference = interfaceTheme, ControlRegistry = registry };
        OriginalShow = _host.ShowAsync(scene, _authority.Token);
        if (openSelectedInBuild is not null)
            _workspace.BindOriginalBuildHandoff((selection, token) => openSelectedInBuild(selection,
                _host.CaptureOriginalActionSettlement(OriginalShow), token));
        _revocation = _authority.Token.UnsafeRegister(static state =>
        {
            _ = ((StackOwnedReadOnlyScene)state!).CloseOriginalAsync();
        }, this);
        _constructed.SetResult();
    }

    public Task CloseOriginalAsync()
    {
        TaskCompletionSource withdrawn;
        Task close;
        lock (_gate)
        {
            if (_close is not null) return _close;
            withdrawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
            // IsCancellationRequested changes synchronously; external token callbacks
            // do not run on this owner/UI thread or inside the admission lock.
            var cancellation = _authority.CancelAsync();
            close = _close = StartExternalDrain(withdrawn.Task, cancellation);
        }

        // The returned close task is already retained before any visual transition or callback.
        // On the UI thread the old pixels are withdrawn synchronously, not after the read drains.
        void Withdraw()
        {
            try
            {
                _root.IsVisible = false;
                if (ReferenceEquals(_root.Child, _host)) _root.Child = null;
                withdrawn.SetResult();
            }
            catch (Exception error) { withdrawn.SetException(error); }
        }
        try
        {
            if (Dispatcher.UIThread.CheckAccess()) Withdraw();
            else Dispatcher.UIThread.Post(Withdraw, DispatcherPriority.Send);
        }
        catch (Exception error) { withdrawn.TrySetException(error); }
        return close;
    }

    private Task StartExternalDrain(Task withdrawn, Task cancellation)
    {
        // The owner can revoke inside an original source or binding callback.
        // The worker must not inherit that callback's self-join scope.
        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(() => DrainOriginalsAsync(withdrawn, cancellation));
        using (ExecutionContext.SuppressFlow())
            return Task.Run(() => DrainOriginalsAsync(withdrawn, cancellation));
    }

    private async Task DrainOriginalsAsync(Task withdrawn, Task cancellation)
    {
        var errors = new List<Exception>();
        await ObserveAsync(withdrawn, errors).ConfigureAwait(false);
        await _constructed.Task.ConfigureAwait(false);
        // Start both original retirements before joining either; the scene host may be
        // waiting for an already admitted workspace action and the source may ignore cancellation.
        var host = Start(_host.CloseOriginalAsync, errors);
        var workspace = Start(_workspace.CloseOriginalAsync, errors);
        if (host is not null) await ObserveAsync(host, errors).ConfigureAwait(false);
        if (workspace is not null) await ObserveAsync(workspace, errors).ConfigureAwait(false);
        await ObserveAsync(cancellation, errors).ConfigureAwait(false);
        Try(_revocation.Dispose, errors);
        Try(_authority.Dispose, errors);
        if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count > 1) throw new AggregateException("Stacks retains original withdrawal and close failures.", errors);
    }

    private static Task? Start(Func<Task> close, List<Exception> errors)
    {
        try { return close(); }
        catch (Exception error) { errors.Add(error); return null; }
    }

    private static void Try(Action action, List<Exception> errors)
    {
        try { action(); }
        catch (Exception error) { errors.Add(error); }
    }

    private static async Task ObserveAsync(Task task, List<Exception> errors)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception error) { errors.Add(task.Exception ?? error); }
    }

    private sealed class StackReadiness(Task originalInitialization, ICuiSceneReadiness originalHome) : ICuiSceneReadiness
    {
        public async ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
        {
            await originalInitialization.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await originalHome.CheckAsync(token).ConfigureAwait(false);
        }
    }
}
