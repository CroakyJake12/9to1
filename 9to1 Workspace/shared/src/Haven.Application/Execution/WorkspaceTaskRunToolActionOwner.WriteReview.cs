using System.Runtime.CompilerServices;
using Haven.Core;

namespace Haven.Application;

public sealed partial class WorkspaceTaskRunToolActionOwner : ITaskRunWorkspaceWriteReviewSource
{
    private sealed class PendingWriteReview(Preparation preparation, TaskExecutionSnapshot snapshot,
        IWorkspaceOriginalWriteReviewSource source, WorkspaceOriginalWriteReviewCapture capture, CancellationToken token)
    {
        internal readonly Preparation Preparation = preparation;
        internal readonly TaskExecutionSnapshot PublishedTask = snapshot;
        internal readonly IWorkspaceOriginalWriteReviewSource Source = source;
        internal readonly WorkspaceOriginalWriteReviewCapture Capture = capture;
        internal readonly CancellationToken OriginalToken = token;
        internal readonly Guid RequestId = Guid.NewGuid();
        internal TaskRunWorkspaceWriteReviewState State = TaskRunWorkspaceWriteReviewState.Pending;
        internal readonly TaskCompletionSource<TaskRunWorkspaceWriteReviewState> Decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<TaskRunWorkspaceWriteDecision>? Response;
        internal readonly List<Exception> Errors = [];
    }
    private readonly Dictionary<Preparation, PendingWriteReview> _writeReviews = new(ReferenceEqualityComparer.Instance);
    private readonly ConditionalWeakTable<TaskRunWorkspaceWriteReview, PendingWriteReview> _issuedWriteReviewViews = new();
    private readonly ConditionalWeakTable<Preparation, WorkspaceToolResult> _issuedWriteRefusals = new();

    private async Task<WorkspaceToolResult?> ReviewWriteBeforeRuntimeAsync(Preparation preparation, CancellationToken token)
    {
        if (preparation.Fence?.RequiresOriginalWriteReview != true) return null;
        if (preparation.OriginalInvocation is not IWorkspaceOriginalWriteReviewSource source)
            throw new InvalidOperationException("The actual native writer cannot capture this file-change review.");
        var capture = await source.CaptureOriginalWriteReviewAsync(token).ConfigureAwait(false);
        if (!source.IsIssuedOriginalWriteReview(capture))
            throw new UnauthorizedAccessException("The native writer did not issue the returned source capture.");
        await preparation.Fence.ValidateOriginalActionAsync(token).ConfigureAwait(false);
        var current = await _coordinator().GetAsync(preparation.OriginalAttempt.Snapshot.TaskId, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The original task is unavailable before file review.");
        DemandReviewTask(preparation, current);
        token.ThrowIfCancellationRequested();
        var pending = new PendingWriteReview(preparation, current, source, capture, token);
        lock (_sync) _writeReviews.Add(preparation, pending);
        using var cancellation = token.UnsafeRegister(_ => RetirePendingWriteReview(pending), null);
        _coordinator().InvalidateOriginalWorkspaceWriteReview(current, pending.RequestId);
        var decision = await pending.Decision.Task.ConfigureAwait(false);
        Task<TaskRunWorkspaceWriteDecision>? response;
        lock (_sync) response = pending.Response;
        if (response is not null)
        {
            try { await response.ConfigureAwait(false); }
            catch (Exception failure) { lock (_sync) Add(pending.Errors, (Exception?)response.Exception ?? failure); }
        }
        lock (_sync)
        {
            if (pending.Errors.Count != 0)
                throw new AggregateException("The original file-review decision source failed.", pending.Errors);
        }
        if (decision == TaskRunWorkspaceWriteReviewState.Approved && !token.IsCancellationRequested)
        {
            // The SAME accepted response and native source remain bound. Opening a
            // runtime body is a separate step; its final fence rechecks every effect.
            return null;
        }
        var retired = decision == TaskRunWorkspaceWriteReviewState.Retired || token.IsCancellationRequested;
        lock (_sync) if (retired) pending.State = TaskRunWorkspaceWriteReviewState.Retired;
        var detail = retired ? "The original file-change review was withdrawn before the writer ran."
            : "The reviewed file change was declined; no write was dispatched.";
        var code = retired ? "WORKSPACE_WRITE_REVIEW_RETIRED" : "WORKSPACE_WRITE_REVIEW_DENIED";
        var result = new WorkspaceToolResult(new(Guid.NewGuid(), "Review workspace file change", detail,
                false, TimeSpan.Zero, DateTimeOffset.UtcNow), detail,
            new(code, ToolFailureKind.PermissionRequired, detail, "workspace-write-review", "File-change review",
                new RecoveryRiskAssessment(false, false, false, false, true, false, false, 1.0), Retryable: false));
        _issuedWriteRefusals.Add(preparation, result);
        _coordinator().InvalidateOriginalWorkspaceWriteReview(current, pending.RequestId);
        return result;
    }

    private void RetirePendingWriteReview(PendingWriteReview pending)
    {
        var changed = false;
        lock (_sync)
        {
            if (pending.State == TaskRunWorkspaceWriteReviewState.Pending)
            {
                pending.State = TaskRunWorkspaceWriteReviewState.Retired;
                pending.Decision.TrySetResult(pending.State); changed = true;
            }
        }
        if (changed) _coordinator().InvalidateOriginalWorkspaceWriteReview(pending.PublishedTask, pending.RequestId);
    }

    public async Task<TaskRunWorkspaceWriteReview?> ReadOriginalWorkspaceWriteReviewAsync(
        TaskExecutionSnapshot current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PendingWriteReview? pending;
        lock (_sync) pending = _writeReviews.Values.FirstOrDefault(value =>
            value.State == TaskRunWorkspaceWriteReviewState.Pending && !value.OriginalToken.IsCancellationRequested &&
            value.PublishedTask.TaskId == current.TaskId && value.PublishedTask.ExecutionId == current.ExecutionId);
        if (pending is null) return null;
        DemandReviewTask(pending.Preparation, current);
        await _effects.ValidateOriginalToolAsync(pending.Preparation.OriginalAttempt, pending.Preparation.OriginalCall.Name, token).ConfigureAwait(false);
        lock (_sync)
        {
            if (pending.State != TaskRunWorkspaceWriteReviewState.Pending || pending.OriginalToken.IsCancellationRequested) return null;
            var view = new TaskRunWorkspaceWriteReview(this, pending, pending.RequestId, current,
                pending.Preparation.OriginalAttempt.AttemptId, pending.Preparation.ActionId,
                pending.Preparation.OriginalCall.Name, pending.Preparation.CanonicalWorkspaceRoot,
                WorkspaceToolOriginalDigest.Call(pending.Preparation.OriginalCall), pending.Capture, pending.State);
            _issuedWriteReviewViews.Add(view, pending);
            return view;
        }
    }

    public bool IsIssuedOriginalWorkspaceWriteReview(TaskRunWorkspaceWriteReview reviewed) =>
        ReferenceEquals(reviewed.Issuer, this) && _issuedWriteReviewViews.TryGetValue(reviewed, out var pending) &&
        ReferenceEquals(reviewed.Original, pending);

    public Task<TaskRunWorkspaceWriteDecision> RespondOriginalWorkspaceWriteReviewAsync(
        TaskRunWorkspaceWriteReview reviewed, bool approve, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsIssuedOriginalWorkspaceWriteReview(reviewed) || !_issuedWriteReviewViews.TryGetValue(reviewed, out var pending))
            throw new UnauthorizedAccessException("This workspace owner did not issue the exact review instance.");
        TaskCompletionSource start;
        Task<TaskRunWorkspaceWriteDecision> actual;
        lock (_sync)
        {
            if (pending.State != TaskRunWorkspaceWriteReviewState.Pending || pending.Response is not null ||
                pending.OriginalToken.IsCancellationRequested)
                throw new InvalidOperationException("The original file review has already been answered or retired.");
            start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            actual = pending.Response = RespondWriteBodyAsync(start.Task, pending, reviewed, approve);
        }
        start.SetResult();
        return actual;
    }

    private async Task<TaskRunWorkspaceWriteDecision> RespondWriteBodyAsync(Task start, PendingWriteReview pending,
        TaskRunWorkspaceWriteReview reviewed, bool approve)
    {
        await start.ConfigureAwait(false);
        var token = pending.OriginalToken; // An accepted explicit response belongs to the action, not the borrowing view.
        // After explicit response admission, join each actual source read. Stop retires
        // the pending decision immediately, but does not abandon or relabel an in-flight
        // actor/native read as successful cancellation. No write is admitted by these reads.
        var sourceToken = CancellationToken.None;
        Task? actual = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var preparation = pending.Preparation;
            actual = preparation.Fence!.ValidateOriginalActionAsync(sourceToken); await actual.ConfigureAwait(false); actual = null; token.ThrowIfCancellationRequested();
            var currentRead = _coordinator().GetAsync(reviewed.CanonicalTaskContext.TaskId, sourceToken); actual = currentRead;
            var current = await currentRead.ConfigureAwait(false); actual = null; token.ThrowIfCancellationRequested();
            if (current is null) throw new InvalidOperationException("The original review task is unavailable.");
            DemandReviewTask(preparation, current);
            if (current.PersistenceRevision != reviewed.CanonicalTaskContext.PersistenceRevision || current.OwnerBinding != reviewed.Owner)
                throw new InvalidOperationException("The original task changed; this reviewed instance cannot authorize it.");
            if (approve)
            {
                actual = pending.Source.RevalidateOriginalWriteReviewAsync(pending.Capture, sourceToken); await actual.ConfigureAwait(false); actual = null; token.ThrowIfCancellationRequested();
                actual = preparation.Fence.ValidateOriginalActionAsync(sourceToken); await actual.ConfigureAwait(false); actual = null; token.ThrowIfCancellationRequested();
            }
            var finalRead = _coordinator().GetAsync(current.TaskId, sourceToken); actual = finalRead;
            var final = await finalRead.ConfigureAwait(false); actual = null; token.ThrowIfCancellationRequested();
            if (final is null) throw new InvalidOperationException("The original review task disappeared.");
            DemandReviewTask(preparation, final);
            if (final.PersistenceRevision != current.PersistenceRevision)
                throw new InvalidOperationException("The original task changed during its file-review response.");
            actual = _effects.ValidateOriginalToolAsync(preparation.OriginalAttempt, preparation.OriginalCall.Name, sourceToken);
            await actual.ConfigureAwait(false); actual = null; token.ThrowIfCancellationRequested();
            TaskRunWorkspaceWriteDecision reply;
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (pending.State != TaskRunWorkspaceWriteReviewState.Pending)
                    throw new InvalidOperationException("The original file review retired during its response.");
                if (approve) preparation.Fence.ApproveOriginalWrite(pending.Capture);
                pending.State = approve ? TaskRunWorkspaceWriteReviewState.Approved : TaskRunWorkspaceWriteReviewState.Denied;
                reply = new(pending.RequestId, reviewed.CanonicalTaskContext, preparation.ActionId, pending.State);
                pending.Decision.TrySetResult(pending.State);
            }
            _coordinator().InvalidateOriginalWorkspaceWriteReview(final, pending.RequestId);
            return reply;
        }
        catch (Exception error)
        {
            // Only this owner's explicit exact-token guard is cooperative withdrawal.
            // Every acquired raw source is joined without cancellation substitution;
            // canceled/faulted sources and auth/I/O errors remain genuine failures.
            var cooperative = token.IsCancellationRequested && actual is null &&
                error is OperationCanceledException canceled && canceled.CancellationToken == token;
            lock (_sync)
            {
                if (!cooperative) Add(pending.Errors, (Exception?)actual?.Exception ?? error);
                if (pending.State == TaskRunWorkspaceWriteReviewState.Pending)
                    pending.State = TaskRunWorkspaceWriteReviewState.Retired;
                pending.Decision.TrySetResult(pending.State);
            }
            _coordinator().InvalidateOriginalWorkspaceWriteReview(pending.PublishedTask, pending.RequestId);
            if (cooperative)
                return new(pending.RequestId, reviewed.CanonicalTaskContext, pending.Preparation.ActionId, TaskRunWorkspaceWriteReviewState.Retired);
            throw;
        }
    }

    private static void DemandReviewTask(Preparation preparation, TaskExecutionSnapshot current)
    {
        var attempt = preparation.OriginalAttempt;
        var node = current.Plan.SingleOrDefault(value => value.ActionId == preparation.ActionId);
        if (current.TaskId != attempt.Snapshot.TaskId || current.ExecutionId != attempt.Snapshot.ExecutionId ||
            current.ContextId != attempt.Snapshot.ContextId || current.OwnerBinding != attempt.Lease.Owner ||
            current.State is not (TaskExecutionLifecycle.Running or TaskExecutionLifecycle.WaitingSafeBoundary) ||
            current.Attempts.LastOrDefault() is not { } latest || latest.Id != attempt.AttemptId ||
            latest.State is not (TaskRunAttemptState.Admitted or TaskRunAttemptState.Running) || node is null ||
            node.State is not (TaskPlanNodeState.Running or TaskPlanNodeState.WaitingSafeBoundary) || node.Acceptance is not null ||
            node.OriginalToolIntent != preparation.OriginalToolIntent || node.InterruptionPolicy != preparation.InterruptionPolicy)
            throw new UnauthorizedAccessException("The exact task, attempt or registered file action changed.");
    }

    private bool IsOriginalWriteRefusal(Preparation preparation, WorkspaceToolResult result) =>
        _issuedWriteRefusals.TryGetValue(preparation, out var issued) && ReferenceEquals(issued, result);

    internal bool IsOriginalWorkspaceReviewNoEffect(ITaskRunToolActionPreparation preparation, TaskRunToolActionResult result, bool requireClosedExecution = false)
    {
        lock (_sync)
        {
            return preparation is Preparation original && IsIssued(original) && ReferenceEquals(original.Result, result) &&
                IsOriginalWriteRefusal(original, result.OriginalResult) &&
                (!requireClosedExecution || original.OriginalExecution is { IsCompletedSuccessfully: true } &&
                    original.OriginalToolFrame is { IsCompletedSuccessfully: true }) && original.OriginalRuntime is null &&
                original.OriginalRuntimeBody is null && !original.RuntimeAdmissionOpen && original.Errors.Count == 0 &&
                result.OwnerReceiptReference is null && !result.ReadOnlyObservationComplete && result.KnownNoEffect &&
                original.OriginalPhysicalClose is { IsCompletedSuccessfully: true } &&
                original.Outcome is { KnownNoEffect: true, OutcomeUnknown: false, Effects.Count: 0, OriginalErrors.Count: 0 } outcome &&
                original.OriginalInvocation is { } physical && _service is IWorkspaceOriginalInvocationSource source &&
                source.IsIssuedOriginal(physical) && source.ValidateOriginalOutcome(physical, outcome) &&
                _writeReviews.TryGetValue(original, out var review) && review.Errors.Count == 0 &&
                review.State is TaskRunWorkspaceWriteReviewState.Denied or TaskRunWorkspaceWriteReviewState.Retired;
        }
    }

    internal void RetireClosedOriginalWorkspaceReview(ITaskRunToolActionPreparation preparation, TaskRunToolActionResult result)
    {
        lock (_sync)
        {
            if (!IsOriginalWorkspaceReviewNoEffect(preparation, result, requireClosedExecution: true) || preparation is not Preparation original)
                throw new UnauthorizedAccessException("Only the actual fully closed zero-effect review can release its retained source capture.");
            _writeReviews.Remove(original);
            _prepared.Remove(original);
        }
    }
}
