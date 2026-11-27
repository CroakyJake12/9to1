using System.Runtime.CompilerServices;
using Haven.Core;

namespace Haven.Application;

/// <summary>Exact source-issued review of a privately retained Ask. Display data grants no
/// permission, execution or replay; every response rechecks this original owner and scope.</summary>
public sealed class TaskRunOriginalTaskPermissionReview
{
    internal TaskExecutionCoordinator Issuer { get; }
    internal TaskRunInvocationCustody Original { get; }
    internal TaskRunCloudPermissionRemediationOwner Source { get; }
    internal TaskExecutionOwnerBinding Owner { get; }
    public ProviderExecutionContext CanonicalTaskContext { get; }
    public RemediationRequest Request { get; }
    public bool CanRespond { get; }
    public PermissionDecision? AcknowledgedDecision { get; }
    internal TaskRunOriginalTaskPermissionReview(TaskExecutionCoordinator issuer, TaskRunInvocationCustody original,
        TaskRunCloudPermissionRemediationOwner source, TaskExecutionSnapshot task, TaskRunOriginalPermissionReview review)
    {
        Issuer = issuer; Original = original; Source = source; Owner = review.Owner;
        CanonicalTaskContext = new(task.TaskId, task.ContextId, task.ExecutionId, task.Attempts.LastOrDefault()?.Id, task.PersistenceRevision);
        Request = review.Request; CanRespond = review.CanRespond; AcknowledgedDecision = review.AcknowledgedDecision;
    }
}
public sealed record TaskRunOriginalTaskPermissionResponse(Guid TaskId, Guid ExecutionId, Guid ContextId,
    Guid RequestId, PermissionDecision Decision);

/// <summary>A publication invalidation only. Fresh original-owner reads supply the actual
/// current request/decision; this hint cannot grant visibility or a permission response.</summary>
public sealed record TaskPermissionReviewInvalidation(Guid TaskId, Guid ExecutionId, Guid RequestId);

public sealed partial class TaskExecutionCoordinator
{
    public IDisposable? WatchOriginalTaskPermissionChanges(Action<TaskPermissionReviewInvalidation> invalidated)
    {
        ArgumentNullException.ThrowIfNull(invalidated);
        if (HasSealedOriginalProcessProducerAdmission) throw new InvalidOperationException("The original Task observation owner is retiring.");
        // Production uses this SAME maintained published event hub for the coordinator
        // and the permission owner. Other sinks do not silently acquire a watcher API.
        return events is ExecutionEventHub hub ? new OriginalPermissionChanges(hub, invalidated) : null;
    }
    private sealed class OriginalPermissionChanges : IDisposable
    {
        private readonly ExecutionEventHub _hub;
        private readonly EventHandler<ExecutionEvent> _handler;
        private int _disposed;
        internal OriginalPermissionChanges(ExecutionEventHub hub, Action<TaskPermissionReviewInvalidation> invalidated)
        {
            _hub = hub;
            _handler = (_, entry) =>
            {
                if (Volatile.Read(ref _disposed) != 0 || entry.ComponentId != TaskRunCloudPermissionRemediationOwner.ComponentId ||
                    entry.TaskId is not { } taskId || taskId == Guid.Empty || entry.ExecutionId == Guid.Empty ||
                    entry.RemediationId is not { } requestId || requestId == Guid.Empty ||
                    entry.SafeMetadata?.GetValueOrDefault("eventKind") != "task-cloud-permission") return;
                invalidated(new(taskId, entry.ExecutionId, requestId));
            };
            hub.Published += _handler;
        }
        public void Dispose()
        { if (Interlocked.Exchange(ref _disposed, 1) == 0) _hub.Published -= _handler; }
    }

    private readonly ConditionalWeakTable<TaskRunOriginalTaskPermissionReview, object> _issuedPermissionReviews = new();

    public Task<TaskRunOriginalTaskPermissionReview?> ReadOriginalTaskPermissionReviewAsync(Guid taskId,
        Guid expectedExecutionId, CancellationToken cancellationToken) =>
        StartOriginalProcessStage("review-original-task-permission", cancellationToken, async token =>
        {
            var stage = RequireOriginalProcessStage();
            var before = await stage.Await(() => ReadAuthorizedTaskObservationAsync(taskId, token)).ConfigureAwait(false);
            if (before.Disposition == TaskObservationDisposition.Denied)
                throw new UnauthorizedAccessException("The current principal cannot review this task.");
            if (before.Snapshot is not { } task || !before.HasCurrentCommandIdentity) return null;
            RequireRun(task, expectedExecutionId);
            // A terminal task retains its request history but has no current decision to
            // resolve. Do not acquire a live Ask review which its owner must reject.
            if (task.State is TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed)
                return null;
            var original = TryGetOriginalRunControlSource(task);
            if (original is null || original.TryReadOriginalPublishedPermission() is not { } published) return null;
            var publication = await stage.Await(() => published.Publication).ConfigureAwait(false);
            var expected = new ProviderExecutionContext(task.TaskId, task.ContextId, task.ExecutionId,
                task.Attempts.LastOrDefault()?.Id, task.PersistenceRevision);
            var review = await stage.Await(() => published.Owner.ReviewOriginalAsync(publication.Id, token, expected)).ConfigureAwait(false);
            if (review is null) return null; // The successful read observed an obsolete revision; no live review was issued.
            if (review.Request.Id != publication.Id || review.Request.ExecutionId != task.ExecutionId || review.Owner != task.OwnerBinding)
                throw new UnauthorizedAccessException("The actual permission review belongs to a different original Task/Run.");
            var current = await stage.Await(() => ReadAuthorizedTaskObservationAsync(taskId, token)).ConfigureAwait(false);
            if (current.Disposition != TaskObservationDisposition.Authorized || current.Snapshot is not { } fresh)
                throw new UnauthorizedAccessException("The current principal can no longer review this original task.");
            if (fresh.TaskId != task.TaskId)
                throw new InvalidDataException("The permission observation returned a different task.");
            if (fresh.OwnerBinding != task.OwnerBinding || fresh.ContextId != task.ContextId ||
                fresh.ExecutionId != task.ExecutionId || fresh.PersistenceRevision != task.PersistenceRevision ||
                fresh.State is TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed ||
                !ReferenceEquals(TryGetOriginalRunControlSource(fresh), original))
                return null; // A concrete owner/revision withdrawal is a read outcome, never a permission grant.
            if (!current.HasCurrentCommandIdentity)
                throw new UnauthorizedAccessException("The original task command identity changed during permission review.");
            var issued = new TaskRunOriginalTaskPermissionReview(this, original, published.Owner, fresh, review);
            _issuedPermissionReviews.Add(issued, new object());
            return issued;
        });

    public Task<TaskRunOriginalTaskPermissionResponse> RespondOriginalTaskPermissionAsync(
        TaskRunOriginalTaskPermissionReview reviewed, bool approve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        if (!ReferenceEquals(reviewed.Issuer, this) || !_issuedPermissionReviews.TryGetValue(reviewed, out _))
            throw new UnauthorizedAccessException("This Task owner did not issue the exact permission review.");
        return StartOriginalProcessStage<TaskRunOriginalTaskPermissionResponse>("respond-original-task-permission", cancellationToken, async token =>
        {
            var stage = RequireOriginalProcessStage();
            var expected = reviewed.CanonicalTaskContext;
            var fresh = await stage.Await(() => ReadOriginalTaskPermissionReviewAsync(expected.TaskId, expected.ExecutionId, token)).ConfigureAwait(false);
            if (fresh is null || !fresh.CanRespond || fresh.Request.Id != reviewed.Request.Id || fresh.Owner != reviewed.Owner ||
                !ReferenceEquals(fresh.Original, reviewed.Original) || !ReferenceEquals(fresh.Source, reviewed.Source) ||
                fresh.CanonicalTaskContext.ContextId != expected.ContextId || fresh.CanonicalTaskContext.PersistenceRevision != expected.PersistenceRevision)
                throw new InvalidOperationException("The actual task or permission scope changed; review the current request before responding.");
            PermissionDecision decision;
            if (approve)
            {
                // The existing owner alone obtains the actual permission response. After
                // this explicit admission its original task is independently joined even
                // when the borrowing view withdraws. Approval NEVER resumes the provider.
                _ = await stage.Await(() => fresh.Source.ApproveOriginalAsync(fresh.Request.Id, token)).ConfigureAwait(false);
                var actual = stage.Invoke(() => fresh.Source.GetOriginalDecision(fresh.Request.Id))
                    ?? throw new InvalidDataException("The permission owner returned no actual decision task.");
                decision = await stage.Await(() => actual, owningCleanup: true).ConfigureAwait(false);
            }
            else decision = await stage.Await(() => fresh.Source.DenyOriginalAsync(fresh.Request.Id, token)).ConfigureAwait(false);
            return new(expected.TaskId, expected.ExecutionId, expected.ContextId, fresh.Request.Id, decision);
        });
    }
}
