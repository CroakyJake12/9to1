using Haven.Core;

namespace Haven.Application;

/// <summary>Actual source-owned request metadata. This observation neither decides the
/// request nor grants route, egress, spend, provider execution or continuation authority.</summary>
public sealed record TaskRunOriginalPermissionReview(RemediationRequest Request,
    TaskExecutionOwnerBinding Owner, bool CanRespond, PermissionDecision? AcknowledgedDecision);

public sealed partial class TaskRunCloudPermissionRemediationOwner
{
    private sealed class OriginalReview(Binding binding, ProviderExecutionContext? expected)
    {
        internal readonly Binding Binding = binding;
        internal readonly ProviderExecutionContext? Expected = expected;
        internal Task<TaskRunOriginalPermissionReview?> Driver = null!;
        internal readonly List<Task> Sources = [];
        internal bool Healthy => Driver.IsCompletedSuccessfully && Sources.All(task => task.IsCompletedSuccessfully);
    }
    private readonly List<OriginalReview> _originalReviews = [];

    /// <summary>Returns no current review when a successful source read proves the
    /// captured owner/revision is stale or terminal. Actual source faults are retained.</summary>
    public Task<TaskRunOriginalPermissionReview?> ReviewOriginalAsync(Guid id, CancellationToken token,
        ProviderExecutionContext? expectedContext = null)
    {
        token.ThrowIfCancellationRequested();
        OriginalReview work; TaskCompletionSource start;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            var binding = RequireRecord(id);
            _originalReviews.RemoveAll(static work => work.Healthy);
            if (_originalReviews.Count >= 128)
                throw new InvalidOperationException("Unresolved original permission reviews require inspection.");
            work = new(binding, expectedContext); start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            work.Driver = ReviewPublishedOriginalAsync(work, start.Task);
            _originalReviews.Add(work); // SAME real driver published before any source callback.
        }
        start.SetResult(); return work.Driver;
    }
    // A view may begin reading just before Stop or another canonical revision.
    // Compare successful actual snapshots before acquiring live resolution validation;
    // a null observation grants no visibility, response or continuation authority.
    // Command/approval DemandCurrentAsync stays strict and is never caught here.
    private async Task<TaskExecutionSnapshot?> ReadCurrentForReviewAsync(Binding record, ProviderExecutionContext? expected)
    {
        if (!_source.IsIssuedOriginalRequest(record.Original))
            throw new UnauthorizedAccessException("The original Ask issuer retired.");
        var original = record.Original;
        var current = await ObserveAsync(CallOriginal(() => _tasks().GetAsync(original.OriginalOwner.TaskId, _ownerToken))).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The original canonical Task is unavailable.");
        _ownerToken.ThrowIfCancellationRequested();
        if (current.TaskId != original.OriginalOwner.TaskId)
            throw new InvalidDataException("The original task read returned a different Task.");
        if (current.OwnerBinding != original.OriginalOwner || current.ContextId != original.OriginalOwner.ContextId ||
            current.ExecutionId != original.OriginalOwner.ExecutionId || IsTerminalReview(current) ||
            expected is not null && (current.TaskId != expected.TaskId || current.ContextId != expected.ContextId ||
                current.ExecutionId != expected.ExecutionId || current.PersistenceRevision != expected.PersistenceRevision))
            return null;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            if (!record.Captured) throw new UnauthorizedAccessException("The original permission request was never captured.");
            if (record.ExpectedAttempt != current.Attempts.LastOrDefault()?.Id) return null;
        }

        // Once acquired, a real validation failure remains a retained failure. Only a
        // successful validation followed by a proven changed snapshot is withdrawn.
        await ObserveAsync(CallOriginal(() => _authority.ValidateOriginalCloudPermissionAsync(current,
            original.OriginalOwner, original.OriginalCandidate, _ownerToken))).ConfigureAwait(false);
        var latest = await ObserveAsync(CallOriginal(() => _tasks().GetAsync(current.TaskId, _ownerToken))).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The canonical Task disappeared during permission review.");
        _ownerToken.ThrowIfCancellationRequested();
        if (latest.TaskId != current.TaskId)
            throw new InvalidDataException("The permission review returned a different Task.");
        if (latest.OwnerBinding != current.OwnerBinding || latest.ContextId != current.ContextId ||
            latest.ExecutionId != current.ExecutionId || latest.PersistenceRevision != current.PersistenceRevision || IsTerminalReview(latest))
            return null;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            if (record.ExpectedAttempt != latest.Attempts.LastOrDefault()?.Id) return null;
        }
        return latest;
    }

    private static bool IsTerminalReview(TaskExecutionSnapshot snapshot) =>
        snapshot.State is TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed;

    private async Task<TaskRunOriginalPermissionReview?> ReviewPublishedOriginalAsync(OriginalReview work, Task start)
    {
        await start.ConfigureAwait(false);
        // Caller cancellation withdraws admission only. Once acquired, this finite
        // owner read is joined through its actual outcome; a closed borrowing view
        // cannot poison the shared permission owner with presentation cancellation.
        var currentToken = _ownerToken;
        var phase = EnterOriginal(work.Driver);
        try
        {
            async Task<T> Read<T>(Func<Task<T>> source)
            {
                Task<T> actual;
                try { actual = CallOriginal(source); }
                catch (OperationCanceledException fault) { throw new AggregateException("The actual permission-review source faulted synchronously.", fault); }
                lock (_sync) work.Sources.Add(actual);
                return await ObserveAsync(actual).ConfigureAwait(false);
            }
            var record = work.Binding;
            _ = await Read(() => record.Publication).ConfigureAwait(false);
            currentToken.ThrowIfCancellationRequested();
            var current = await Read(() => ReadCurrentForReviewAsync(record, work.Expected)).ConfigureAwait(false);
            if (current is null) return null;
            var observed = new ProviderExecutionContext(current.TaskId, current.ContextId, current.ExecutionId,
                current.Attempts.LastOrDefault()?.Id, current.PersistenceRevision);
            var persisted = await Read(() => _repository.GetAsync(record.Id, currentToken)).ConfigureAwait(false);
            var expected = record.Published ?? throw new UnauthorizedAccessException("The original request was not published.");
            if (persisted is null || persisted.Id != expected.Id || persisted.ExecutionId != expected.ExecutionId ||
                persisted.ActionId != expected.ActionId || persisted.Type != RemediationType.PermissionRequest ||
                persisted.RequestingComponentId != ComponentId || persisted.RequestingComponentName != expected.RequestingComponentName ||
                persisted.Title != expected.Title || persisted.Explanation != expected.Explanation ||
                persisted.ProviderName != expected.ProviderName || persisted.RequiredInputs.Count != 0 ||
                persisted.CanResume != expected.CanResume || persisted.Sensitivity != expected.Sensitivity ||
                !persisted.AllowedActions.SequenceEqual(expected.AllowedActions))
                throw new UnauthorizedAccessException("The stored permission request differs from the original source-issued Ask.");
            if (await Read(() => ReadCurrentForReviewAsync(record, observed)).ConfigureAwait(false) is null) return null;
            currentToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_closing, this);
                if (!ReferenceEquals(_ids.GetValueOrDefault(record.Id), record))
                    throw new UnauthorizedAccessException("The original permission request retired during review.");
                var acknowledged = GetAcknowledgedOriginalDecision(record.Id);
                var canRespond = CanRespond(record.Id) && persisted.State is
                    RemediationState.Waiting or RemediationState.InProgress or RemediationState.Suspended;
                var detached = persisted with { AllowedActions = Array.AsReadOnly(persisted.AllowedActions.ToArray()),
                    RequiredInputs = Array.AsReadOnly(persisted.RequiredInputs.ToArray()) };
                return new(detached, record.Original.OriginalOwner, canRespond, acknowledged);
            }
        }
        finally { ExitOriginal(phase); }
    }
}
