#if !ANDROID
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using HavenOS.Apps.Stacks;
using HavenOS.Apps.Stacks.NativeUI;
using HavenOS.Files;
using HavenOS.Files.NativeHost;

namespace Haven.Desktop.Services;

/// <summary>A selected registered Files folder, paired to its existing canonical Stacks source.
/// Opens no path supplied by caller, creates no project and holds no write authority.</summary>
internal sealed class NativeHomeFilesStackReadSource(FilesNativeBrowserService browser,
    AuthenticatedResourceActor originalActor)
{
    internal async Task<ReadLease> ReadSelectedAsync(FilesNativeBrowserPage page, HostedItemMetadata row,
        Guid? expectedStackProjectId, Func<bool> originalLifetime, CancellationToken ownerRevocation,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(originalLifetime);
        if (!ownerRevocation.CanBeCanceled || expectedStackProjectId == Guid.Empty ||
            string.IsNullOrWhiteSpace(originalActor.ActorId))
            throw new UnauthorizedAccessException("The original Stacks owner lifetime or project identity is unavailable.");
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(token, ownerRevocation);
        bool Current() => !ownerRevocation.IsCancellationRequested && originalLifetime();
        var folder = await browser.ReadOriginalStacksSelectionAsync(page, row, originalActor, Current, opening.Token).ConfigureAwait(false);
        try
        {
            var source = folder.Source;
            if (source.OwningAppID != "stacks" || source.StoreID != page.StoreID || source.FolderID != row.Id.Value ||
                source.ObservedActor != originalActor || source.RootFolderID is null ||
                source.FolderRevision != row.CurrentRevisionId?.ToString() || !Current())
                throw new UnauthorizedAccessException("The original Stacks folder or actor changed.");
            var actual = new JsonFileStackProjectStore(folder.DirectoryPath);
            await folder.RevalidateAsync(opening.Token).ConfigureAwait(false);
            var observed = await actual.LoadBorrowedOriginalAsync(opening.Token).ConfigureAwait(false);
            var id = observed.Manifest.ProjectId;
            if (id == Guid.Empty || (expectedStackProjectId is { } expected && expected != id))
                throw new UnauthorizedAccessException("The selected Files folder contains a different Stacks project.");
            var read = new ReadLease(folder, actual, observed.Revision,
                new(id.ToString("D"), row.Id, RegisteredExistingFolder: true), id, originalActor, ownerRevocation);
            try
            {
                await read.DemandCurrentAsync(opening.Token).ConfigureAwait(false);
                return read;
            }
            catch { await read.DisposeAsync().ConfigureAwait(false); throw; }
        }
        catch { folder.Dispose(); throw; }
    }

    // Its fields name the original Files-owned Stack source. A consumer must acquire a
    // separate exact Build admission before reading or displaying any bytes.
    internal sealed class SelectedVirtualSource(ReadLease issuer, Guid filesStoreId, HostedItemId backingFolderId,
        AuthenticatedResourceActor actor, StackBorrowedSourceSelection stackSelection)
    {
        internal Guid FilesStoreId { get; } = filesStoreId;
        internal HostedItemId BackingFolderId { get; } = backingFolderId;
        internal AuthenticatedResourceActor Actor { get; } = actor;
        internal StackBorrowedSourceSelection StackSelection { get; } = stackSelection;
        internal bool IsOriginalCurrent => issuer.IsIssuedCurrent(this);
    }

    internal sealed class ReadLease : IAsyncDisposable
    {
        private readonly FilesNativeFolderReadLease _folder;
        private readonly JsonFileStackProjectStore _original;
        private readonly IStackOriginalSourceRevision _retainedPair;
        private readonly Guid _projectId;
        private readonly StackNativeProject _project;
        private readonly CancellationTokenSource _revocation;
        private readonly object _lifetimeGate = new();
        private readonly ConditionalWeakTable<SelectedVirtualSource, object> _issued = new();
        private StackOwnedReadOnlyScene? _mount;
        private Task? _release;
        internal FilesStackProjectReference Reference { get; }
        internal Guid ProjectId => _projectId;
        internal Guid StoreId => _folder.Source.StoreID;
        internal bool IsCurrent => !_revocation.IsCancellationRequested;

        internal ReadLease(FilesNativeFolderReadLease folder, JsonFileStackProjectStore original,
            IStackOriginalSourceRevision retainedPair, FilesStackProjectReference reference, Guid projectId,
            AuthenticatedResourceActor originalActor, CancellationToken ownerRevocation)
        {
            _folder = folder; _original = original; _retainedPair = retainedPair; _projectId = projectId;
            Reference = reference;
            _revocation = CancellationTokenSource.CreateLinkedTokenSource(ownerRevocation);
            _project = new(new StackEngine(new LeaseStore(this)),
                new StackActor(originalActor.ActorId, new HashSet<StackCapability> { StackCapability.ViewSource }));
        }

        internal StackOwnedReadOnlyScene MountOriginal(ICuiSceneReadiness originalHomeReadiness, CuiThemePreferenceContext? interfaceTheme,
            Func<SelectedVirtualSource, Task, CancellationToken, Task<string>>? openSelectedInBuild = null)
        {
            Dispatcher.UIThread.VerifyAccess();
            lock (_lifetimeGate)
            {
                _revocation.Token.ThrowIfCancellationRequested();
                if (_release is not null || _mount is not null)
                    throw new InvalidOperationException("A Stacks read lease can only supply one original view.");
                return _mount = new(_project, _projectId, originalHomeReadiness, _revocation.Token, DemandCurrentAsync, interfaceTheme,
                    openSelectedInBuild is null ? null : (selected, settlement, token) =>
                        openSelectedInBuild(IssueSelected(_mount!, selected), settlement, token));
            }
        }

        internal async Task<SelectedVirtualSource> CaptureSelectedVirtualSourceAsync(CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            StackOwnedReadOnlyScene mount;
            lock (_lifetimeGate)
            {
                if (_release is not null || _mount is null)
                    throw new UnauthorizedAccessException("The original Stacks view is no longer available.");
                mount = _mount;
            }
            return IssueSelected(mount, await mount.CaptureSelectedSourceAsync(token));
        }

        private SelectedVirtualSource IssueSelected(StackOwnedReadOnlyScene mount, StackBorrowedSourceSelection selected)
        {
            lock (_lifetimeGate)
            {
                if (_release is not null || !IsCurrent || !ReferenceEquals(_mount, mount) ||
                    selected.Identity.ProjectId != _projectId || selected.OriginalRevocation.IsCancellationRequested)
                    throw new UnauthorizedAccessException("The original Stacks file was retired.");
                var issued = new SelectedVirtualSource(this, StoreId, Reference.BackingFolderId, _folder.Source.ObservedActor, selected);
                _issued.Add(issued, new object());
                return issued;
            }
        }

        internal bool IsIssuedCurrent(SelectedVirtualSource selection)
        {
            lock (_lifetimeGate)
                return _release is null && IsCurrent && _issued.TryGetValue(selection, out _) &&
                    !selection.StackSelection.OriginalRevocation.IsCancellationRequested;
        }

        internal async Task DemandCurrentAsync(CancellationToken token)
        {
            using var current = CancellationTokenSource.CreateLinkedTokenSource(token, _revocation.Token);
            try
            {
                await _folder.RevalidateAsync(current.Token).ConfigureAwait(false);
                await _original.ValidateOriginalRevisionAsync(_retainedPair, current.Token).ConfigureAwait(false);
                await _folder.RevalidateAsync(current.Token).ConfigureAwait(false);
                current.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch
            {
                // The exact original actor, configured mapping or stored source pair retired.
                // Token cancellation makes the dedicated UI mount withdraw before drain.
                _ = _revocation.CancelAsync();
                throw;
            }
        }

        public ValueTask DisposeAsync()
        {
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task original;
            lock (_lifetimeGate)
            {
                if (_release is not null) return new(_release);
                original = _release = ReleaseOriginalAsync(start.Task, _mount);
            }
            start.SetResult();
            return new(original);
        }

        private async Task ReleaseOriginalAsync(Task start, StackOwnedReadOnlyScene? mount)
        {
            await start.ConfigureAwait(false);
            var cancelling = _revocation.CancelAsync();
            try { if (mount is not null) await mount.CloseOriginalAsync().ConfigureAwait(false); }
            finally
            {
                try { await cancelling.ConfigureAwait(false); }
                finally { _folder.Dispose(); _revocation.Dispose(); }
            }
        }

        private sealed class LeaseStore(ReadLease lease) : IStackOriginalSourceProjectStore
        {
            public string ProjectDirectory => lease._original.ProjectDirectory;

            public async Task<StackOriginalSourceLoad> LoadOriginalAsync(CancellationToken token = default)
            {
                await lease.DemandCurrentAsync(token).ConfigureAwait(false);
                var original = await lease._original.LoadBorrowedOriginalAsync(token).ConfigureAwait(false);
                await lease.DemandCurrentAsync(token).ConfigureAwait(false);
                if (original.Manifest.ProjectId != lease._projectId)
                    throw new UnauthorizedAccessException("The original stored Stacks project changed.");
                return original;
            }

            public async Task<StackManifest> LoadAsync(CancellationToken token = default) =>
                (await LoadOriginalAsync(token).ConfigureAwait(false)).Manifest;

            public async Task ValidateOriginalRevisionAsync(IStackOriginalSourceRevision original, CancellationToken token = default)
            {
                await lease.DemandCurrentAsync(token).ConfigureAwait(false);
                await lease._original.ValidateOriginalRevisionAsync(original, token).ConfigureAwait(false);
                await lease.DemandCurrentAsync(token).ConfigureAwait(false);
            }

            public Task CreateAsync(StackManifest manifest, CancellationToken token = default) => Task.FromException(Refuse());
            public Task SaveAsync(StackManifest manifest, CancellationToken token = default) => Task.FromException(Refuse());
            public Task<IStackOriginalSourceRevision> SaveOriginalAsync(StackManifest manifest,
                IStackOriginalSourceRevision original, CancellationToken token = default) =>
                Task.FromException<IStackOriginalSourceRevision>(Refuse());
            private static UnauthorizedAccessException Refuse() => new("The original Stacks project lease is read-only.");
        }
    }
}
#endif
