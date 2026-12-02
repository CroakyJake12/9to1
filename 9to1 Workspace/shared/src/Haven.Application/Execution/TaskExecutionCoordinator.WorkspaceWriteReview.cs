using System.Runtime.CompilerServices;
using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    private readonly ConditionalWeakTable<TaskRunWorkspaceWriteReview, object> _issuedWorkspaceWriteReviews = new();
    private event Action<TaskRunWorkspaceWriteReviewInvalidation>? OriginalWorkspaceWriteReviewChanged;

    public IDisposable WatchOriginalTaskWorkspaceWriteChanges(Action<TaskRunWorkspaceWriteReviewInvalidation> invalidated)
    {
        ArgumentNullException.ThrowIfNull(invalidated);
        if (HasSealedOriginalProcessProducerAdmission)
            throw new InvalidOperationException("The original Task observation owner is retiring.");
        return new WorkspaceWriteReviewSubscription(this, invalidated);
    }

    private sealed class WorkspaceWriteReviewSubscription : IDisposable
    {
        private readonly TaskExecutionCoordinator _owner;
        private readonly Action<TaskRunWorkspaceWriteReviewInvalidation> _handler;
        private int _disposed;
        internal WorkspaceWriteReviewSubscription(TaskExecutionCoordinator owner,
            Action<TaskRunWorkspaceWriteReviewInvalidation> handler)
        {
            _owner = owner;
            _handler = value => { if (Volatile.Read(ref _disposed) == 0) handler(value); };
            owner.OriginalWorkspaceWriteReviewChanged += _handler;
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                _owner.OriginalWorkspaceWriteReviewChanged -= _handler;
        }
    }

    internal void InvalidateOriginalWorkspaceWriteReview(TaskExecutionSnapshot task, Guid requestId)
    {
        var hint = new TaskRunWorkspaceWriteReviewInvalidation(task.TaskId, task.ExecutionId, requestId);
        if (OriginalWorkspaceWriteReviewChanged is not { } handlers) return;
        foreach (Action<TaskRunWorkspaceWriteReviewInvalidation> handler in handlers.GetInvocationList())
            try { handler(hint); }
            catch (Exception failure)
            {
                _observationFailures.Enqueue(new(task.TaskId, task.ExecutionId, task.PersistenceRevision,
                    "workspace-write-review-observer", failure));
            }
    }

    public Task<TaskRunWorkspaceWriteReview?> ReadOriginalTaskWorkspaceWriteReviewAsync(Guid taskId,
        Guid expectedExecutionId, CancellationToken cancellationToken) =>
        StartOriginalProcessStage("review-original-workspace-write", cancellationToken, async token =>
        {
            var stage = RequireOriginalProcessStage();
            var before = await stage.Await(() => ReadAuthorizedTaskObservationAsync(taskId, token)).ConfigureAwait(false);
            if (before.Disposition == TaskObservationDisposition.Denied)
                throw new UnauthorizedAccessException("The current principal cannot review this task's file change.");
            if (before.Snapshot is not { } task || !before.HasCurrentCommandIdentity) return null;
            RequireRun(task, expectedExecutionId);
            if (task.State is TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed ||
                _toolActionOwner is not ITaskRunWorkspaceWriteReviewSource source) return null;
            var reviewed = await stage.Await(() => source.ReadOriginalWorkspaceWriteReviewAsync(task, token)).ConfigureAwait(false);
            if (reviewed is null) return null;
            if (!source.IsIssuedOriginalWorkspaceWriteReview(reviewed) || reviewed.Owner != task.OwnerBinding ||
                reviewed.CanonicalTaskContext.TaskId != task.TaskId || reviewed.CanonicalTaskContext.ExecutionId != task.ExecutionId ||
                reviewed.CanonicalTaskContext.ContextId != task.ContextId ||
                reviewed.CanonicalTaskContext.PersistenceRevision != task.PersistenceRevision)
                throw new UnauthorizedAccessException("The current workspace owner did not issue this exact file review.");
            var after = await stage.Await(() => ReadAuthorizedTaskObservationAsync(taskId, token)).ConfigureAwait(false);
            if (after.Disposition != TaskObservationDisposition.Authorized || !after.HasCurrentCommandIdentity ||
                after.Snapshot is not { } fresh || fresh.OwnerBinding != task.OwnerBinding)
                throw new UnauthorizedAccessException("The task actor changed during file review.");
            if (fresh.ExecutionId != task.ExecutionId || fresh.ContextId != task.ContextId ||
                fresh.PersistenceRevision != task.PersistenceRevision ||
                fresh.State is TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed)
                return null;
            _issuedWorkspaceWriteReviews.Add(reviewed, new object());
            return reviewed;
        });

    public Task<TaskRunWorkspaceWriteDecision> RespondOriginalTaskWorkspaceWriteReviewAsync(
        TaskRunWorkspaceWriteReview reviewed, bool approve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        if (!_issuedWorkspaceWriteReviews.TryGetValue(reviewed, out _) ||
            _toolActionOwner is not ITaskRunWorkspaceWriteReviewSource source ||
            !source.IsIssuedOriginalWorkspaceWriteReview(reviewed))
            throw new UnauthorizedAccessException("The actual Task owner did not issue this file review.");
        return StartOriginalProcessStage("respond-original-workspace-write", cancellationToken, async token =>
        {
            var stage = RequireOriginalProcessStage();
            var expected = reviewed.CanonicalTaskContext;
            var current = await stage.Await(() => ReadAuthorizedTaskObservationAsync(expected.TaskId, token)).ConfigureAwait(false);
            if (current.Disposition != TaskObservationDisposition.Authorized || !current.HasCurrentCommandIdentity ||
                current.Snapshot is not { } task || task.OwnerBinding != reviewed.Owner ||
                task.ExecutionId != expected.ExecutionId || task.ContextId != expected.ContextId ||
                task.PersistenceRevision != expected.PersistenceRevision ||
                task.State is TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed)
                throw new InvalidOperationException("The original task or actor changed; review the current file request before responding.");
            // The actual owner revalidates its pending instance, action, actor and native
            // preimages. Once acquired, join its actual reply even if this view closes.
            return await stage.Await(() => source.RespondOriginalWorkspaceWriteReviewAsync(reviewed, approve, token),
                owningCleanup: true).ConfigureAwait(false);
        });
    }
}
