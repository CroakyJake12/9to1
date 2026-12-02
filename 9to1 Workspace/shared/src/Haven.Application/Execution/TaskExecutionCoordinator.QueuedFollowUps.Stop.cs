using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    private bool HasPendingOriginalQueuedWork(TaskExecutionSnapshot parent) =>
        OriginalQueueOwner(parent) is { } owner &&
        (owner.Driver is { IsCompleted: false } || parent.Queue.Any(item =>
            item.State is QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Admitting or QueuedFollowUpState.Running or QueuedFollowUpState.Blocked));

    private async Task<TaskExecutionSnapshot> FenceOriginalQueuedStopAsync(TaskExecutionSnapshot observed,
        CancellationToken token)
    {
        var owner = OriginalQueueOwner(observed);
        if (owner is null || observed.Queue.Count == 0) return observed;
        CanonicalChatProcessProducer? activeSource;
        lock (owner.Gate)
        {
            owner.Stopped = true;
            activeSource = owner.Active?.Source;
        }
        // Publish the real producer withdrawal before canceling its linked token.
        // Otherwise a normal user Stop could be mistaken for an unexplained raw fault.
        activeSource?.RequestOriginalRunWithdrawal();
        Task stopCallbacks;
        lock (owner.Gate) stopCallbacks = owner.StopCallbacks ??= owner.Stop.CancelAsync();
        var stage = RequireOriginalProcessStage();
        stage.RetainSource(stopCallbacks);
        try
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var current = await RequireOriginalProcessSnapshotAsync(observed.TaskId, token).ConfigureAwait(false);
                RequireRun(current, observed.ExecutionId);
                if (current.OwnerBinding != observed.OwnerBinding || current.ContextId != observed.ContextId)
                    throw new InvalidOperationException("The queued Stop owner changed.");
                await ValidateOriginalProcessCommandAsync(current, "task:queue:stop", token).ConfigureAwait(false);
                if (current.QueueStopRequestedAt is not null) return current;
                var acknowledged = await TryPersistOriginalQueuedSnapshotAsync(current with
                {
                    QueueStopRequestedAt = _time.GetUtcNow(),
                    Queue = current.Queue.Select(item => item.Execution is null &&
                        item.State is QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Blocked
                        ? item with { State = QueuedFollowUpState.Cancelled,
                            Blocker = "Stopped by the user before queued child admission.", UpdatedAt = _time.GetUtcNow() } : item).ToArray(),
                    UpdatedAt = _time.GetUtcNow()
                }, token).ConfigureAwait(false);
                if (acknowledged is not null) return acknowledged;
                // Only a confirmed zero-row CAS is retried, after a fresh identity and
                // permission read. No source action, cancellation or child is replayed.
            }
            throw new InvalidOperationException("The queued Stop checkpoint remains contested after eight confirmed no-write conflicts; the original local Stop fence remains active.");
        }
        finally
        {
            // An I/O failure cannot detach an already requested cancellation callback.
            await stage.Await(() => stopCallbacks, owningCleanup: true).ConfigureAwait(false);
        }
    }

    private async Task<TaskRunOriginalRunControlResult> StopCompletedOriginalQueueAsync(
        TaskExecutionSnapshot parent, CancellationToken token)
    {
        var owner = OriginalQueueOwner(parent)
            ?? throw new InvalidOperationException("The original queued execution owner is unavailable.");
        parent = await FenceOriginalQueuedStopAsync(parent, token).ConfigureAwait(false);
        OriginalQueuedTaskInput? active;
        Task<TaskExecutionSnapshot>? driver;
        lock (owner.Gate) { active = owner.Active; driver = owner.Driver; }
        TaskRunOriginalRunControlResult? childStop = null;
        if (active?.Source is { } source)
        {
            // This internal child command is admitted only through the retained exact
            // queue/source/child link. Public saved IDs cannot manufacture this custody.
            source.DemandExternalOriginalJoin();
            if (active.Invocation?.OriginalBinding is { } childBinding)
            {
                var child = await RequireAsync(childBinding.TaskId, CancellationToken.None).ConfigureAwait(false);
                RequireRun(child, active.Intent.ExecutionId);
                if (child.ParentQueuedFollowUp?.OwnerTaskId != parent.TaskId ||
                    child.ParentQueuedFollowUp.OwnerExecutionId != parent.ExecutionId ||
                    child.TaskId != active.Queued.TaskId ||
                    !ReferenceEquals(active.Invocation.OriginalProcessProducer, source))
                    throw new InvalidOperationException("The active queued child no longer has its original parent/source binding.");
                if (child.State != TaskExecutionLifecycle.Completed)
                    childStop = await StartOriginalProcessStage("stop-original-queued-child", CancellationToken.None,
                        childToken => ControlOriginalRunBodyAsync(child.TaskId, child.ExecutionId,
                            TaskRunOriginalRunControlKind.Stop, childToken)).ConfigureAwait(false);
                else
                    await source.CloseAndSuspendOriginalRunProducerAsync().ConfigureAwait(false);
            }
            else
                await source.CloseAndSuspendOriginalRunProducerAsync().ConfigureAwait(false);
        }
        var inspectionRequired = false;
        if (driver is not null)
        {
            try { await driver.ConfigureAwait(false); }
            catch { inspectionRequired = true; } // Raw failure remains in the original process-stage registry.
        }
        if (childStop is { Disposition: TaskRunOriginalRunControlDisposition.CancelledAfterOriginalClose } &&
            active is not null && childStop.CanonicalTaskContext.TaskId == active.Queued.TaskId &&
            childStop.CanonicalTaskContext.ExecutionId == active.Intent.ExecutionId)
        {
            await SetOriginalQueuedOutcomeAsync(owner, parent.TaskId, parent.ExecutionId, active.Queued.TaskId,
                active.Intent, QueuedFollowUpState.Cancelled, "Stopped by the user after the original child acknowledged cancellation.").ConfigureAwait(false);
            inspectionRequired = false;
            lock (owner.Gate) { if (ReferenceEquals(owner.Active, active)) owner.Active = null; }
        }
        var current = await RequireAsync(parent.TaskId, CancellationToken.None).ConfigureAwait(false);
        RequireRun(current, parent.ExecutionId);
        if (current.QueueStopRequestedAt is null || !owner.Stopped)
            throw new InvalidOperationException("The exact queued Stop fence was not acknowledged.");
        inspectionRequired |= current.Queue.Any(item => item.Execution is not null &&
            item.State != QueuedFollowUpState.Completed && item.State != QueuedFollowUpState.Cancelled);
        return new(TaskRunOriginalRunControlKind.Stop,
            TaskRunOriginalRunControlDisposition.QueuedFollowUpsStopped,
            OriginalRunControlContext(current), current.State, inspectionRequired, false);
    }
}
