namespace HavenOS.Files;

public sealed partial class DurableDriveProvider
{
    /// <summary>Retain the actual already-existing Drive metadata gates for the exact
    /// originally committed folder. Acquire only after Home authorization is held;
    /// no provider or Home authorization reacquisition is allowed beneath this lease.
    /// It confers no binding or removal authority and cannot reconstitute an old Task.</summary>
    public async Task<OriginalFolderBindingPin> AcquireOriginalFolderBindingPinAsync(
        Task<FilesResult<FilesOperation>> originalTask, FilesResult<FilesOperation> originalResult,
        Action<Action> originalScope, Action<Task> retainOriginalTask, CancellationToken token)
    {
        var (planned, expected) = RequireOriginalDeveloperFolderCommit(originalTask, originalResult, originalScope, token);
        VersionedJsonStateStore<State>.ExistingReadLease? raw = null;
        try
        {
            // Capture the actual lease even if caller task enrollment fails after the
            // raw acquisition was created. Borrowers must close it independently.
            Task<VersionedJsonStateStore<State>.ExistingReadLease>? sourceTask = null;
            try
            {
                raw = await FilesOriginalDeveloperTaskSource.ObserveAsync(() =>
                    sourceTask = _store.AcquireExistingReadLeaseAsync(token), originalScope, retainOriginalTask).ConfigureAwait(false);
            }
            catch
            {
                if (sourceTask?.IsCompletedSuccessfully == true) raw = sourceTask.Result;
                throw;
            }
            var held = raw ?? throw new InvalidOperationException("The original folder pin has no actual Drive lease.");
            FilesOriginalDeveloperTaskSource.Invoke(() =>
            {
                token.ThrowIfCancellationRequested();
                DemandExactOriginalDeveloperFolder(held.Snapshot, planned, expected);
            }, originalScope);
            var product = new OriginalFolderBindingPin(this, held, planned.StoreId, originalTask, originalResult, expected.ItemId,
                expected.ResultRevisionId!.Value, originalScope, retainOriginalTask);
            raw = null;
            return product;
        }
        catch (Exception cause)
        {
            if (raw is not null)
            {
                try { await CloseOriginalFolderBindingRawAsync(raw, originalScope, retainOriginalTask).ConfigureAwait(false); }
                catch (Exception close) { throw new AggregateException("Original folder pin validation and raw lease close failed.", cause, close); }
            }
            throw;
        }
    }

    public sealed class OriginalFolderBindingPin : IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly DurableDriveProvider _owner;
        private readonly VersionedJsonStateStore<State>.ExistingReadLease _raw;
        private readonly Task<FilesResult<FilesOperation>> _task;
        private readonly FilesResult<FilesOperation> _outcome;
        private readonly Guid _storeId;
        private readonly HostedItemId _folder;
        private readonly FilesRevisionId _revision;
        private readonly Action<Action> _scope;
        private readonly Action<Task> _retain;
        private Task? _close;

        internal OriginalFolderBindingPin(DurableDriveProvider owner, VersionedJsonStateStore<State>.ExistingReadLease raw, Guid storeId,
            Task<FilesResult<FilesOperation>> task, FilesResult<FilesOperation> outcome, HostedItemId folder,
            FilesRevisionId revision, Action<Action> scope, Action<Task> retain)
            => (_owner, _raw, _storeId, _task, _outcome, _folder, _revision, _scope, _retain)
                = (owner, raw, storeId, task, outcome, folder, revision, scope, retain);

        public bool IsHeldFor(DurableDriveProvider originalOwner, Task<FilesResult<FilesOperation>> originalTask,
            FilesResult<FilesOperation> originalOutcome, HostedItemId originalFolder, FilesRevisionId originalRevision)
        {
            lock (_gate) return _close is null && ReferenceEquals(_owner, originalOwner) &&
                ReferenceEquals(_task, originalTask) && ReferenceEquals(_outcome, originalOutcome) &&
                _folder == originalFolder && _revision == originalRevision;
        }

        internal bool IsHeldForStore(DurableDriveProvider owner, Guid storeId, FilesOperationId folderOperation,
            HostedItemId folder, FilesRevisionId revision) =>
            storeId == _storeId && _outcome.Value?.Id == folderOperation &&
            IsHeldFor(owner, _task, _outcome, folder, revision);

        public ValueTask DisposeAsync()
        {
            TaskCompletionSource start;
            Task close;
            lock (_gate)
            {
                if (_close is not null) return new(_close);
                start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _close = close = ClosePublishedAsync(start.Task);
            }
            start.SetResult();
            return new(close);
        }

        private async Task ClosePublishedAsync(Task start)
        {
            // Revoke held identity before issuing any traceable close callback.
            await start.ConfigureAwait(false);
            await CloseOriginalFolderBindingRawAsync(_raw, _scope, _retain).ConfigureAwait(false);
        }
    }

    private static async Task CloseOriginalFolderBindingRawAsync(VersionedJsonStateStore<State>.ExistingReadLease raw,
        Action<Action> scope, Action<Task> retain)
    {
        Task? actual = null;
        try
        {
            await FilesOriginalDeveloperTaskSource.ObserveAsync(() => actual = raw.DisposeAsync().AsTask(),
                scope, retain).ConfigureAwait(false);
        }
        catch (Exception cause)
        {
            // If the originating scope refused before raw close began, still release
            // the existing physical gate. Preserve the original scope fault.
            if (actual is null)
            {
                try { await raw.DisposeAsync().ConfigureAwait(false); }
                catch (Exception cleanup) { throw new AggregateException("Original folder pin scope and independent raw close failed.", cause, cleanup); }
            }
            throw;
        }
    }
}
