#if !ANDROID
using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Stacks.NativeUI;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Files.NativeUI;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>Window-owned one-shot bridge under the existing Build app identity.
/// A content address is not an authority and cannot open an unselected source.</summary>
internal sealed partial class StacksBuildContentBinding(AuthenticatedResourceActor actor,
    ICuiSceneReadiness readiness, CuiThemePreferenceContext theme, CancellationToken windowLifetime,
    Func<bool> hostCurrent, Func<BrowseNavigationIntent, Task, Task?> queueOriginal, Action<Task> retainOriginal,
    BuildStackVirtualReadAdmission buildReads, Func<string, Task, CancellationToken, Task> presentBuildReview,
    HomeResourceOperationBroker? branchWrites = null, Func<string, CancellationToken, Task>? presentBranchWriteReview = null)
{
    private readonly AuthenticatedResourceActor _actor = actor;
    private readonly ICuiSceneReadiness _readiness = readiness;
    private readonly CuiThemePreferenceContext _theme = theme;
    private readonly CancellationToken _windowLifetime = windowLifetime;
    private readonly Func<BrowseNavigationIntent, Task, Task?> _queueOriginal = queueOriginal;
    private readonly Action<Task> _retainOriginal = retainOriginal;
    private readonly BuildStackVirtualReadAdmission _buildReads = buildReads;
    private readonly Func<string, Task, CancellationToken, Task> _presentBuildReview = presentBuildReview;
    private readonly HomeResourceOperationBroker? _branchWrites = branchWrites;
    private readonly Func<string, CancellationToken, Task>? _presentBranchWriteReview = presentBranchWriteReview;
    private sealed record AuthoringOrigin(NativeHomeRegisteredStackIdentitySource Issuer,
        FilesNativeBrowserPage Page, HostedItemMetadata Folder);
    private readonly ConcurrentDictionary<Guid, (AppContentAddress Address, NativeHomeFilesStackReadSource.ReadLease Lease,
        AuthoringOrigin? Authoring)> _pending = new();

    internal IFilesNativeStackOpenHost ForFilesTab(BrowseAppContentRequest request,
        FilesNativeBrowserService browser, AuthenticatedResourceActor current)
    {
        Demand(request);
        if (current != _actor)
            throw new UnauthorizedAccessException("The original Files actor changed.");
        return new SelectHost(this, request, browser, new(browser, _actor));
    }

    internal IBrowseAppContentFactory Alongside(IBrowseAppContentFactory build) => new BuildBinding(this, build);
    internal Task CaptureOriginalStacksActions(IBrowseNativeAppContentSession session) =>
        session is Session original && original.HasOwner(this)
            ? original.CaptureActions()
            : throw new UnauthorizedAccessException("The original Stacks session changed.");

    private bool Alive => !_windowLifetime.IsCancellationRequested && hostCurrent();

    private void Demand(BrowseAppContentRequest request)
    {
        if (!Alive || request.ProfileId != _actor.ProfileId ||
            request.Privacy != BrowserTabPrivacy.Standard || request.TabId == Guid.Empty)
            throw new UnauthorizedAccessException("The original Home tab or Stacks owner retired.");
    }

    private sealed class SelectHost(StacksBuildContentBinding owner, BrowseAppContentRequest origin,
        FilesNativeBrowserService browser, NativeHomeFilesStackReadSource original) : IFilesNativeStackOpenHost
    {
        public bool IsAvailable => owner.Alive;

        public async Task<bool> OpenOriginalAsync(FilesNativeBrowserPage page, HostedItemMetadata originalFolder,
            AuthenticatedResourceActor originalActor, Func<bool> selectionCurrent, Task originalSettlement,
            CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            owner.Demand(origin);
            if (originalActor != owner._actor || !selectionCurrent())
                throw new UnauthorizedAccessException("The selected Files folder changed.");
            // Selection checks stay on this UI dispatcher before/after admission.
            // The issuer separately retains the exact privately issued page/folder;
            // provider callbacks may run on a worker, so their live scope is the Home window.
            var read = await original.ReadSelectedAsync(page, originalFolder, expectedStackProjectId: null,
                () => owner.Alive, owner._windowLifetime, token);
            var forwarded = false;
            var registered = false;
            var claim = Guid.NewGuid();
            try
            {
                owner.Demand(origin);
                if (!selectionCurrent() || !read.IsCurrent) return false;
                if (!AppContentAddress.TryParse(
                    $"9to1://dev/stacks/{read.StoreId:D}/{read.Reference.BackingFolderId.Value:D}/{read.ProjectId:D}/{claim:D}", out var address) ||
                    address is null)
                    throw new InvalidOperationException("Could not name the selected Stacks source.");
                var authoring = CaptureBranchAuthoring(page, originalFolder);
                if (owner._pending.Count >= 16 || !owner._pending.TryAdd(claim, (address, read, authoring)))
                    throw new InvalidOperationException("Finish the existing Stacks openings before trying again.");
                registered = true;
                var navigation = owner._queueOriginal(new(origin.TabId, address, OpenInNewTab: true), originalSettlement);
                if (navigation is null) return false;
                forwarded = true;
                owner._retainOriginal(owner.ReleaseUnclaimedAfterAsync(navigation, claim));
                return true;
            }
            finally
            {
                if (!forwarded && (!registered || owner._pending.TryRemove(claim, out _)))
                    await read.DisposeAsync();
            }
        }

        private AuthoringOrigin? CaptureBranchAuthoring(FilesNativeBrowserPage page, HostedItemMetadata folder) =>
            owner.HasBranchWriter && browser.HasOriginalStacksSelection(page, folder, owner._actor, directChildOnly: true)
                ? new(new NativeHomeRegisteredStackIdentitySource(browser), page, folder) : null;
    }

    private bool HasBranchWriter => _branchWrites is not null && _presentBranchWriteReview is not null;

    private async Task ReleaseUnclaimedAfterAsync(Task navigation, Guid claim)
    {
        try { await navigation.ConfigureAwait(false); }
        finally
        {
            if (_pending.TryRemove(claim, out var unopened))
                await unopened.Lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class BuildBinding(StacksBuildContentBinding owner, IBrowseAppContentFactory build) : IBrowseAppContentFactory
    {
        public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request)
        {
            var segments = request.Address.ResourceSegments;
            if (request.Address.Authority == "dev" && segments.Count > 0 && segments[0] == "stacks-source")
                return owner.TakeBuildSource(request);
            if (request.Address.Authority != "dev" || segments.Count == 0 || segments[0] != "stacks")
                return build.CreateSession(request);
            owner.Demand(request);
            if (segments.Count != 5 || !Guid.TryParseExact(segments[4], "D", out var claim) ||
                !owner._pending.TryGetValue(claim, out var pending) || !StringComparer.Ordinal.Equals(pending.Address.Value, request.Address.Value) ||
                !owner._pending.TryRemove(claim, out var admitted))
                throw new UnauthorizedAccessException("Open the registered Stacks project from Files.");
            return new Session(owner, request, admitted.Lease, admitted.Authoring);
        }
    }

    private sealed class Session(StacksBuildContentBinding owner, BrowseAppContentRequest request,
        NativeHomeFilesStackReadSource.ReadLease lease, AuthoringOrigin? authoring) : IBrowseNativeAppContentSession
    {
        private readonly object _gate = new();
        private Task? _initialization, _close;
        private StackOwnedReadOnlyScene? _mounted;
        public AppContentAddress Address => request.Address;
        public string Title => "Stacks";
        public string IconKey => "layers";
        public event EventHandler? StateChanged;
        public Task? OriginalInitialization { get { lock (_gate) return _initialization; } }
        public Task? OriginalClose { get { lock (_gate) return _close; } }
        public bool IsPublicationCurrent => OriginalClose is null && OriginalInitialization?.IsCompletedSuccessfully == true &&
            owner.Alive && lease.IsCurrent && _mounted is not null;
        public bool CanRetireOriginalView => OriginalClose?.IsCompletedSuccessfully == true;
        public Control OriginalNativeView
        {
            get
            {
                Dispatcher.UIThread.VerifyAccess();
                if (!IsPublicationCurrent) throw new UnauthorizedAccessException("The original Stacks view retired.");
                return _mounted!.View;
            }
        }

        internal bool HasOwner(StacksBuildContentBinding expected) => ReferenceEquals(owner, expected);

        internal Task CaptureActions()
        {
            var nativeView = OriginalNativeView as Border;
            if (nativeView?.Child is not CuiSceneHost originalHost)
                throw new InvalidOperationException("The original Stacks scene is not mounted.");
            return originalHost.CaptureOriginalActionSettlement(_mounted!.OriginalShow);
        }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task initialization;
            lock (_gate)
            {
                if (_initialization is not null) return _initialization;
                if (_close is not null) return Task.FromException(new ObjectDisposedException(nameof(Session)));
                initialization = _initialization = InitializeCoreAsync(start.Task, cancellationToken);
            }
            start.SetResult();
            return initialization;
        }

        private async Task InitializeCoreAsync(Task start, CancellationToken token)
        {
            await start.ConfigureAwait(false);
            await lease.DemandCurrentAsync(token).ConfigureAwait(false);
            var actual = await Dispatcher.UIThread.InvokeAsync<Task>(async () =>
            {
                owner.Demand(request); token.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (_close is not null) throw new ObjectDisposedException(nameof(Session));
                    _mounted = lease.MountOriginal(owner._readiness, owner._theme,
                        (original, settlement, token) => owner.OpenSelectedInBuildAsync(request, original, authoring, settlement, token));
                }
                if ((await _mounted.OriginalShow).State != CuiSceneAvailabilityState.Ready)
                    throw new UnauthorizedAccessException("The original Home Stacks source is not available.");
                await lease.DemandCurrentAsync(token);
                owner.Demand(request);
                StateChanged?.Invoke(this, EventArgs.Empty);
            });
            await actual.ConfigureAwait(false);
        }

        public Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(OriginalClose is null); // This exact owner cannot have authored changes.
        }

        public Task CloseAndDrainAsync()
        {
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task close;
            lock (_gate)
            {
                if (_close is not null) return _close;
                close = _close = CloseCoreAsync(start.Task, _initialization);
            }
            start.SetResult();
            return close;
        }

        private async Task CloseCoreAsync(Task start, Task? initialization)
        {
            await start.ConfigureAwait(false);
            var originalRelease = lease.DisposeAsync().AsTask();
            var tasks = initialization is null ? new[] { originalRelease } : new[] { initialization, originalRelease };
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
    }
}
#endif
