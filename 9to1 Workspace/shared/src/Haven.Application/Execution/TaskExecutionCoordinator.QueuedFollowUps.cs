using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Haven.Core;

namespace Haven.Application;

internal sealed class OriginalQueuedTaskOwner(TaskExecutionCoordinator issuer, TaskRunInvocationCustody predecessor,
    Func<OriginalQueuedTaskInput, CancellationToken, Task<CanonicalChatProcessProducer>> factory)
{
    internal readonly object Gate = new();
    internal readonly TaskExecutionCoordinator Issuer = issuer;
    internal readonly TaskRunInvocationCustody Predecessor = predecessor;
    internal readonly Func<OriginalQueuedTaskInput, CancellationToken, Task<CanonicalChatProcessProducer>> Factory = factory;
    internal readonly CancellationTokenSource Stop = new();
    internal Task? StopCallbacks;
    internal Task<TaskExecutionSnapshot>? Driver;
    internal TaskRunProcessStageCustody? Stage;
    internal OriginalQueuedTaskInput? Active;
    internal volatile bool Stopped;
}

internal sealed class OriginalQueuedTaskInput(OriginalQueuedTaskOwner owner, TaskExecutionSnapshot parent,
    QueuedFollowUpTask queued, QueuedFollowUpExecution intent)
{
    internal readonly OriginalQueuedTaskOwner Owner = owner;
    internal readonly TaskExecutionSnapshot Parent = parent;
    internal readonly QueuedFollowUpTask Queued = queued;
    internal readonly QueuedFollowUpExecution Intent = intent;
    internal readonly AgentRuntimeOriginalCustody Operation = new();
    internal TaskRunInvocationCustody? Invocation;
    internal CanonicalChatProcessProducer? Source;
    internal TaskRunProcessStageCustody? Stage;
    internal Task<TaskExecutionSnapshot>? Driver;
}

/// <summary>Detached observations only. A saved claim is not a process, permission or replay grant.</summary>
public sealed record QueuedFollowUpInspection(QueuedFollowUpTask Entry, TaskExecutionSnapshot? Child, string? Blocker);

public sealed partial class TaskExecutionCoordinator
{
    private readonly ConcurrentDictionary<TaskRunInvocationCustody, OriginalQueuedTaskOwner> _queuedInputOwners = new();
    private readonly ConcurrentDictionary<Guid, OriginalQueuedTaskOwner> _queuedTaskOwners = new();

    internal void RegisterOriginalQueuedTaskFactory(TaskRunInvocationCustody original,
        Func<OriginalQueuedTaskInput, CancellationToken, Task<CanonicalChatProcessProducer>> factory)
    {
        RequireOriginalInvocation(original, boundRequired: false);
        if (original.OriginalProcessProducer is null || original.OriginalConversation is not { IsTemporary: false })
            throw new InvalidOperationException("A queued input owner requires the actual durable canonical Tasks producer.");
        foreach (var prior in _queuedInputOwners)
        {
            if (prior.Key.OriginalProcessProducer is not { HasHealthyClosedOriginal: true } ||
                prior.Key.OriginalTerminalObservation is not { State: TaskExecutionLifecycle.Completed } ||
                prior.Value.Active is not null || prior.Value.Driver is not null && !prior.Value.Driver.IsCompletedSuccessfully) continue;
            if (_queuedInputOwners.TryRemove(prior.Key, out var retired) && retired.Predecessor.OriginalBinding is { } old)
                _queuedTaskOwners.TryRemove(new KeyValuePair<Guid, OriginalQueuedTaskOwner>(old.TaskId, retired));
        }
        if (_queuedInputOwners.Count >= 128)
            throw new InvalidOperationException("Original queue ownership capacity is full; inspect retained work before new Tasks.");
        if (!_queuedInputOwners.TryAdd(original, new(this, original, factory)))
            throw new InvalidOperationException("This exact producer already has a queued input owner.");
    }

    internal void TransferOriginalQueuedTaskFactory(TaskRunInvocationCustody prior, TaskRunInvocationCustody next)
    {
        if (_queuedInputOwners.TryGetValue(prior, out var owner) &&
            ReferenceEquals(prior.Issuer, this) && ReferenceEquals(next.Issuer, this) &&
            prior.OriginalBinding is { } previous && next.OriginalBinding is { } current &&
            previous.TaskId == current.TaskId && previous.ExecutionId == current.ExecutionId &&
            previous.ContextId == current.ContextId && previous.OwnerBinding == current.OwnerBinding)
            _queuedInputOwners.TryAdd(next, new(this, next, owner.Factory));
    }

    internal void ContinueOriginalQueueAfterOwnerTransfer(TaskRunInvocationCustody original)
    {
        if (original.OriginalUnstartedContinuation is not { Claimed: true, Bound: true } transfer ||
            !ReferenceEquals(transfer.Next, original) || original.OriginalBinding is not { } acknowledged ||
            original.OriginalProcessProducer is null || original.OriginalQueueEnclosingProducer is null ||
            !_queuedInputOwners.ContainsKey(original)) return;
        // The actual same-run transfer now owns its factory. Do not retain an obsolete
        // Suspended predecessor forever merely because its replacement later completes.
        // A claimed child or an unresolved raw driver remains retained for inspection.
        if (_queuedInputOwners.TryGetValue(transfer.Original, out var previous) &&
            previous.Active is null && (previous.Driver is null || previous.Driver.IsCompletedSuccessfully))
        {
            _queuedInputOwners.TryRemove(new KeyValuePair<TaskRunInvocationCustody, OriginalQueuedTaskOwner>(
                transfer.Original, previous));
            _queuedTaskOwners.TryRemove(new KeyValuePair<Guid, OriginalQueuedTaskOwner>(acknowledged.TaskId, previous));
        }
        if (acknowledged.QueueStopRequestedAt is not null ||
            !acknowledged.Queue.Any(item => item.Execution is null &&
                item.State is QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Blocked)) return;
        StartOriginalQueueDrain(acknowledged);
    }

    private OriginalQueuedTaskOwner? OriginalQueueOwner(TaskExecutionSnapshot parent)
    {
        var original = TryGetOriginalRunControlSource(parent);
        if (original is not null && _queuedInputOwners.TryGetValue(original, out var current)) return current;
        if (_queuedTaskOwners.TryGetValue(parent.TaskId, out var retained) &&
            retained.Predecessor.OriginalBinding is { } binding &&
            binding.ExecutionId == parent.ExecutionId && binding.ContextId == parent.ContextId &&
            binding.OwnerBinding == parent.OwnerBinding) return retained;
        return null;
    }

    private bool HasOriginalQueueOwner(TaskExecutionSnapshot parent) =>
        OriginalQueueOwner(parent) is { Stopped: false } && parent.QueueStopRequestedAt is null;

    private void StartOriginalQueueDrain(TaskExecutionSnapshot acknowledged)
    {
        if (acknowledged.OwnerBinding is null) return; // Metadata-only coordinator tests never acquire a runtime.
        var owner = OriginalQueueOwner(acknowledged)
            ?? throw new InvalidOperationException("The saved queue has no actual original input owner; its input is retained.");
        lock (owner.Gate)
        {
            if (owner.Stopped || acknowledged.QueueStopRequestedAt is not null || owner.Driver is not null) return;
            if (!_queuedTaskOwners.TryAdd(acknowledged.TaskId, owner) &&
                _queuedTaskOwners.TryGetValue(acknowledged.TaskId, out var same) && !ReferenceEquals(same, owner))
            {
                if (same.Driver is not { IsCompleted: true } || same.Active is not null ||
                    acknowledged.Queue.Any(item => item.Execution is not null &&
                        item.State != QueuedFollowUpState.Completed && item.State != QueuedFollowUpState.Cancelled) ||
                    !_queuedTaskOwners.TryUpdate(acknowledged.TaskId, owner, same))
                    throw new InvalidOperationException("Another original queue owner retains an unresolved child; explicit inspection is required.");
            }
            owner.Driver = StartOriginalProcessStage("drain-original-task-queue", CancellationToken.None,
                token => DrainOriginalQueueAsync(owner, acknowledged.TaskId, acknowledged.ExecutionId, token),
                stage => owner.Stage = stage);
        }
    }

    private async Task<TaskExecutionSnapshot> DrainOriginalQueueAsync(OriginalQueuedTaskOwner owner,
        Guid taskId, Guid executionId, CancellationToken token)
    {
        var stage = RequireOriginalProcessStage();
        var innerSource = owner.Predecessor.OriginalProcessProducer
            ?? throw new InvalidOperationException("The original predecessor source is unavailable.");
        var source = owner.Predecessor.OriginalQueueEnclosingProducer ?? innerSource;
        OriginalQueuedTaskInput? active = null;
        try
        {
            // The genuine published Dispose Task is joined. A Completed row or a streamed
            // completion event cannot stand in for iterator/provider/resource settlement.
            var dispose = await stage.Await(() => source.WaitForOriginalDisposePublicationAsync(token)).ConfigureAwait(false);
            await stage.Await(() => dispose).ConfigureAwait(false);
            if (!source.HasHealthyClosedOriginal || !innerSource.HasHealthyClosedOriginal || !owner.Predecessor.OwnedCleanupTerminal)
                throw new InvalidOperationException("The original predecessor has not completed its actual cleanup.");
            var parent = await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
            RequireRun(parent, executionId);
            if (parent.QueueStopRequestedAt is not null || owner.Stopped) return parent;
            if (parent.State != TaskExecutionLifecycle.Completed ||
                owner.Predecessor.OriginalTerminalObservation is not { State: TaskExecutionLifecycle.Completed })
            {
                await PreserveUnstartedQueueBlockerAsync(taskId, executionId,
                    "The predecessor is " + parent.State + "; queued inputs are retained until its original owner is explicitly recovered.").ConfigureAwait(false);
                return await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
            }
            for (var count = 0; count < 32; count++)
            {
                parent = await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
                RequireRun(parent, executionId);
                if (owner.Stopped || parent.QueueStopRequestedAt is not null) return parent;
                var queued = parent.Queue.OrderBy(item => item.Position).FirstOrDefault(item =>
                    item.State is QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Blocked);
                if (queued is null) return parent;
                if (queued.Execution is not null)
                    throw new InvalidOperationException("A previously claimed queued child requires inspection of that exact Task/run; automatic replay is refused.");
                if (queued.DependencyTaskId is { } dependency &&
                    !parent.Queue.Any(item => item.TaskId == dependency && item.State == QueuedFollowUpState.Completed))
                    throw new InvalidOperationException("The next queued input is waiting for its declared dependency.");
                var input = RequireExactQueuedText(parent, queued);
                await ValidateOriginalProcessCommandAsync(parent, "task:queue:consume", token).ConfigureAwait(false);
                var intent = new QueuedFollowUpExecution(1, Guid.NewGuid(), Guid.NewGuid(), input.Revision,
                    QueueInputDigest(input), _time.GetUtcNow());
                var claimed = queued with { State = QueuedFollowUpState.Admitting, Execution = intent,
                    Blocker = null, UpdatedAt = _time.GetUtcNow() };
                lock (owner.Gate)
                {
                    if (owner.Stopped) return parent;
                    active = new(owner, parent, claimed, intent);
                    owner.Active = active;
                }
                // Fixed TaskId (the queue entry) + Run + message + exact input revision are
                // durable BEFORE the source factory, child Begin or provider is invoked.
                parent = await ClaimOriginalQueuedChildAsync(active, token).ConfigureAwait(false);
                if (owner.Stopped || parent.QueueStopRequestedAt is not null)
                {
                    lock (owner.Gate) { if (ReferenceEquals(owner.Active, active)) owner.Active = null; }
                    return parent;
                }
                using var childLifetime = CancellationTokenSource.CreateLinkedTokenSource(token, owner.Stop.Token);
                await ValidateOriginalQueuedAdmissionAsync(active, childLifetime.Token).ConfigureAwait(false);
                var sameInput = active;
                // Each child gets its own existing bounded source stage. The parent
                // retains and joins it sequentially; no callbacks are detached and a
                // full queue does not spend one child's budget on unrelated siblings.
                active.Driver = StartOriginalProcessStage("run-original-queued-child", childLifetime.Token,
                    childToken => sameInput.Operation.Start(operation => RunOriginalQueuedChildAsync(sameInput, operation, childToken)),
                    childStage => sameInput.Stage = childStage);
                var child = await stage.Await(() => active.Driver).ConfigureAwait(false);
                if (child.TaskId != queued.TaskId || child.ExecutionId != intent.ExecutionId || child.ContextId != parent.ContextId)
                    throw new InvalidOperationException("The queued child returned another Task/run/context.");
                if (child.State != TaskExecutionLifecycle.Completed)
                {
                    // A settled permission or supported recovery boundary is an ordinary
                    // blocked objective, not a fabricated producer failure. Retain this
                    // exact child and all remaining inputs for its real owner controls.
                    return await SetOriginalQueuedOutcomeAsync(owner, taskId, executionId, queued.TaskId,
                        intent, QueuedFollowUpState.Blocked, owner.Stopped
                            ? "User Stop requested; waiting for the original child's cancellation acknowledgement."
                            : "The exact child is " + child.State + ". Review its current permission/recovery request; later follow-ups remain queued.").ConfigureAwait(false);
                }
                parent = await SetOriginalQueuedOutcomeAsync(owner, taskId, executionId, queued.TaskId,
                    intent, QueuedFollowUpState.Completed, null).ConfigureAwait(false);
                lock (owner.Gate) { if (ReferenceEquals(owner.Active, active)) owner.Active = null; }
                active = null;
            }
            var final = await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
            RequireRun(final, executionId);
            if (!final.Queue.Any(item => item.State is QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or
                QueuedFollowUpState.Admitting or QueuedFollowUpState.Running or QueuedFollowUpState.Blocked)) return final;
            throw new InvalidOperationException("The finite queue pass limit was reached; remaining inputs are preserved for explicit review.");
        }
        catch (Exception failure)
        {
            // A failed or lost acknowledgement is never retried as new work. Keep the exact
            // claim and raw source failure; a later process can inspect the same child.
            try
            {
                if (active is not null)
                    await SetOriginalQueuedOutcomeAsync(owner, taskId, executionId, active.Queued.TaskId,
                        active.Intent, QueuedFollowUpState.Blocked,
                        "Queued execution needs owning-service inspection: " + SensitiveTextRedactor.Redact(failure.Message, 400)).ConfigureAwait(false);
                else
                    await PreserveUnstartedQueueBlockerAsync(taskId, executionId,
                        "Queued input retained: " + SensitiveTextRedactor.Redact(failure.Message, 400)).ConfigureAwait(false);
            }
            catch (Exception publicationFailure) { throw new AggregateException(failure, publicationFailure); }
            throw;
        }
    }

    private async Task<TaskExecutionSnapshot> RunOriginalQueuedChildAsync(OriginalQueuedTaskInput input,
        AgentRuntimeOriginalCustody operation, CancellationToken token)
    {
        IAsyncEnumerator<ChatStreamEvent>? iterator = null;
        try
        {
            await operation.AwaitAsync(() => ValidateOriginalQueuedAdmissionAsync(input, token)).ConfigureAwait(false);
            var source = await operation.AwaitAsync(() => input.Owner.Factory(input, token)).ConfigureAwait(false);
            lock (input.Owner.Gate)
            {
                if (!ReferenceEquals(input.Source, source) || input.Owner.Stopped)
                    throw new InvalidOperationException("The exact queued source changed or Stop intervened before dispatch.");
            }
            iterator = operation.Invoke(() => source.GetAsyncEnumerator(token));
            while (await operation.AwaitAsync(() => iterator.MoveNextAsync().AsTask()).ConfigureAwait(false))
            {
                // The actual Chat body persists its messages and task events. This driver
                // consumes the original stream; a borrowed view is never its lifetime owner.
                _ = operation.Invoke(() => iterator.Current);
            }
        }
        finally
        {
            if (iterator is not null)
                await operation.AwaitAsync(() => iterator.DisposeAsync().AsTask(), owningCleanup: true).ConfigureAwait(false);
            else if (input.Source is { } unstarted)
                await operation.AwaitAsync(() => unstarted.DisposeAsync().AsTask(), owningCleanup: true).ConfigureAwait(false);
        }
        if (input.Invocation is not { OwnedCleanupTerminal: true } actual ||
            input.Source is not { HasHealthyClosedOriginal: true } ||
            actual.OriginalTerminalObservation is not { } terminal ||
            terminal.TaskId != input.Queued.TaskId || terminal.ExecutionId != input.Intent.ExecutionId)
            throw new InvalidOperationException("The actual queued body, Move, Dispose and terminal acknowledgement are not all settled.");
        return terminal;
    }

    internal async Task ValidateOriginalQueuedAdmissionAsync(OriginalQueuedTaskInput input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(input.Owner.Issuer, this) || !ReferenceEquals(input.Owner.Active, input) ||
            input.Owner.Stopped || !ReferenceEquals(input.Owner.Stage, RequireOriginalProcessStage()) &&
                !ReferenceEquals(input.Stage, RequireOriginalProcessStage()) &&
                input.Invocation?.OriginalQueuedInput != input)
            throw new InvalidOperationException("The privately issued queued input owner is unavailable or stopped.");
        var parent = await RequireOriginalProcessSnapshotAsync(input.Parent.TaskId, token).ConfigureAwait(false);
        RequireRun(parent, input.Parent.ExecutionId);
        var row = parent.Queue.SingleOrDefault(item => item.TaskId == input.Queued.TaskId);
        if (parent.ContextId != input.Parent.ContextId || parent.OwnerBinding != input.Parent.OwnerBinding ||
            parent.State != TaskExecutionLifecycle.Completed || parent.QueueStopRequestedAt is not null ||
            row is null || row.State is not (QueuedFollowUpState.Admitting or QueuedFollowUpState.Running) || row.Execution != input.Intent ||
            row.Input is not { } saved || saved != input.Queued.Input || QueueInputDigest(saved) != input.Intent.InputSha256)
            throw new InvalidOperationException("The saved queue claim, input revision, parent or Stop fence changed.");
        await ValidateOriginalProcessCommandAsync(parent, "task:queue:consume", token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (input.Owner.Stopped) throw new OperationCanceledException("The queued owner was stopped.", token);
    }

    private async Task<TaskExecutionSnapshot> ClaimOriginalQueuedChildAsync(OriginalQueuedTaskInput input,
        CancellationToken token)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var parent = await RequireOriginalProcessSnapshotAsync(input.Parent.TaskId, token).ConfigureAwait(false);
            RequireRun(parent, input.Parent.ExecutionId);
            if (parent.ContextId != input.Parent.ContextId || parent.OwnerBinding != input.Parent.OwnerBinding ||
                !ReferenceEquals(input.Owner.Active, input))
                throw new InvalidOperationException("The queued claim lost its exact parent or original owner.");
            if (input.Owner.Stopped || parent.QueueStopRequestedAt is not null) return parent;
            var row = parent.Queue.OrderBy(item => item.Position).FirstOrDefault(item =>
                item.State is QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Blocked);
            if (parent.State != TaskExecutionLifecycle.Completed || row is null || row.TaskId != input.Queued.TaskId ||
                row.Execution is not null || row.Input != input.Queued.Input || row.Input is not { } saved ||
                QueueInputDigest(saved) != input.Intent.InputSha256 || row.DependencyTaskId != input.Queued.DependencyTaskId ||
                row.DependencyTaskId is { } dependency && !parent.Queue.Any(item =>
                    item.TaskId == dependency && item.State == QueuedFollowUpState.Completed))
                throw new InvalidOperationException("The queued input, FIFO order or dependency changed before its claim; no child was started.");
            await ValidateOriginalProcessCommandAsync(parent, "task:queue:consume", token).ConfigureAwait(false);
            if (input.Owner.Stopped) return parent;
            var acknowledged = await TryPersistOriginalQueuedSnapshotAsync(parent with
            {
                Queue = parent.Queue.Select(item => item.TaskId == row.TaskId
                    ? item with { State = QueuedFollowUpState.Admitting, Execution = input.Intent,
                        Blocker = null, UpdatedAt = _time.GetUtcNow() } : item).ToArray(),
                UpdatedAt = _time.GetUtcNow()
            }, token).ConfigureAwait(false);
            if (acknowledged is not null) return acknowledged;
            // The fixed intent is retried only after an actual zero-row write. No
            // source factory, Begin call or provider effect has run at this point.
        }
        throw new InvalidOperationException("The queued claim remains contested after eight confirmed no-write conflicts; its input is retained.");
    }

    private async Task RecordOriginalQueuedChildBeginAsync(OriginalQueuedTaskInput input,
        TaskExecutionSnapshot child, CancellationToken token)
    {
        if (input.Invocation?.OriginalBinding != child || child.TaskId != input.Queued.TaskId ||
            child.ExecutionId != input.Intent.ExecutionId || child.ContextId != input.Parent.ContextId ||
            child.ParentQueuedFollowUp?.OwnerTaskId != input.Parent.TaskId ||
            child.ParentQueuedFollowUp.OwnerExecutionId != input.Parent.ExecutionId)
            throw new InvalidOperationException("Only the same actual child Begin acknowledgement can publish queued Running.");
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await ValidateOriginalQueuedAdmissionAsync(input, token).ConfigureAwait(false);
            var parent = await RequireOriginalProcessSnapshotAsync(input.Parent.TaskId, token).ConfigureAwait(false);
            var row = parent.Queue.SingleOrDefault(item => item.TaskId == child.TaskId);
            if (parent.ExecutionId != input.Parent.ExecutionId || parent.ContextId != input.Parent.ContextId ||
                parent.OwnerBinding != input.Parent.OwnerBinding || parent.State != TaskExecutionLifecycle.Completed ||
                row is not { State: QueuedFollowUpState.Admitting } || row.Execution != input.Intent ||
                row.Input != input.Queued.Input || parent.QueueStopRequestedAt is not null || input.Owner.Stopped)
                throw new InvalidOperationException("The queued admission or Stop fence changed before the child acknowledgement.");
            var acknowledged = await TryPersistOriginalQueuedSnapshotAsync(parent with
            {
                Queue = parent.Queue.Select(item => item.TaskId == child.TaskId
                    ? item with { State = QueuedFollowUpState.Running, UpdatedAt = _time.GetUtcNow() } : item).ToArray(),
                UpdatedAt = _time.GetUtcNow()
            }, token).ConfigureAwait(false);
            if (acknowledged is not null) return;
        }
        throw new InvalidOperationException("The queued Running acknowledgement remains contested after eight confirmed no-write conflicts; the same child claim is retained.");
    }

    internal void BindOriginalQueuedSource(OriginalQueuedTaskInput input, TaskRunInvocationCustody invocation,
        CanonicalChatProcessProducer source)
    {
        lock (input.Owner.Gate)
        {
            if (!ReferenceEquals(input.Owner.Issuer, this) || !ReferenceEquals(input.Owner.Active, input) ||
                input.Source is not null || input.Invocation is not null ||
                !ReferenceEquals(invocation.OriginalQueuedInput, input) ||
                !ReferenceEquals(invocation.OriginalProcessProducer, source))
                throw new InvalidOperationException("Only the exact unclaimed queued input may bind its original source.");
            input.Invocation = invocation;
            input.Source = source;
            if (input.Owner.Stopped)
                throw new OperationCanceledException("Stop intervened before queued source dispatch.", input.Owner.Stop.Token);
        }
    }

    private async Task<TaskExecutionSnapshot?> TryPersistOriginalQueuedSnapshotAsync(
        TaskExecutionSnapshot snapshot, CancellationToken token, bool owningCleanup = false)
    {
        if (repository is not ITaskExecutionCompareExchangeRepository atomic)
            return await PersistAsync(snapshot, token, owningProcessCleanup: owningCleanup).ConfigureAwait(false);
        var proposed = PrepareOriginalCheckpoint(snapshot);
        var stage = RequireOriginalProcessStage();
        var actual = stage.Invoke(() => atomic.TryUpsertAsync(proposed, token), owningCleanup)
            ?? throw new InvalidOperationException("The atomic queue repository returned no actual write Task.");
        stage.RetainSource(actual);
        bool committed;
        try { committed = await actual.ConfigureAwait(false); }
        catch (Exception) when (actual.IsFaulted && actual.Exception is { })
        {
            // A fault (including a post-commit lost acknowledgement) remains the original
            // raw failure. Only the repository's successful false result permits retry.
            throw actual.Exception;
        }
        if (!committed) return null;
        ObserveOriginalActionAcknowledgedSnapshot(proposed);
        TaskRunProcessProducerContext.Invoke(this, () => { PublishAcknowledgedSnapshot(proposed); return true; });
        return proposed;
    }

    private async Task<TaskExecutionSnapshot> SetOriginalQueuedOutcomeAsync(OriginalQueuedTaskOwner owner,
        Guid taskId, Guid executionId, Guid queuedId, QueuedFollowUpExecution intent, QueuedFollowUpState state, string? blocker)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var current = await RequireOriginalProcessStage().Await(
                () => repository.GetAsync(taskId, CancellationToken.None), owningCleanup: true).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The original queue owner record is unavailable.");
            RequireRun(current, executionId);
            var row = current.Queue.SingleOrDefault(item => item.TaskId == queuedId);
            if (row?.Execution != intent || current.OwnerBinding != owner.Predecessor.OriginalBinding?.OwnerBinding ||
                row.Input is not { } input || QueueInputDigest(input) != intent.InputSha256)
                throw new InvalidOperationException("The original queued claim changed before result publication.");
            if (row.State == QueuedFollowUpState.Cancelled && owner.Stopped && current.QueueStopRequestedAt is not null)
                return current;
            var acknowledged = await TryPersistOriginalQueuedSnapshotAsync(current with
            {
                Queue = current.Queue.Select(item => item.TaskId == queuedId
                    ? item with { State = state, Blocker = blocker, UpdatedAt = _time.GetUtcNow() } : item).ToArray(),
                UpdatedAt = _time.GetUtcNow()
            }, CancellationToken.None, owningCleanup: true).ConfigureAwait(false);
            if (acknowledged is not null) return acknowledged;
        }
        throw new InvalidOperationException("The queued child outcome remains contested after eight confirmed no-write conflicts; its exact claim is retained.");
    }

    private async Task PreserveUnstartedQueueBlockerAsync(Guid taskId, Guid executionId, string reason)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var current = await RequireOriginalProcessStage().Await(
                () => repository.GetAsync(taskId, CancellationToken.None), owningCleanup: true).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The saved queue record is unavailable.");
            RequireRun(current, executionId);
            if (current.QueueStopRequestedAt is not null || !current.Queue.Any(item => item.Execution is null &&
                item.State is QueuedFollowUpState.Queued or QueuedFollowUpState.Ready)) return;
            var acknowledged = await TryPersistOriginalQueuedSnapshotAsync(current with
            {
                Queue = current.Queue.Select(item => item.Execution is null &&
                    item.State is QueuedFollowUpState.Queued or QueuedFollowUpState.Ready
                    ? item with { State = QueuedFollowUpState.Blocked, Blocker = reason, UpdatedAt = _time.GetUtcNow() } : item).ToArray(),
                UpdatedAt = _time.GetUtcNow()
            }, CancellationToken.None, owningCleanup: true).ConfigureAwait(false);
            if (acknowledged is not null) return;
        }
        throw new InvalidOperationException("The queued blocker checkpoint remains contested after eight confirmed no-write conflicts; inputs remain retained.");
    }

    public async Task<IReadOnlyList<QueuedFollowUpInspection>> InspectQueuedFollowUpsAsync(Guid taskId,
        Guid expectedExecutionId, CancellationToken token)
    {
        var current = await RequireAsync(taskId, token).ConfigureAwait(false);
        RequireRun(current, expectedExecutionId);
        await ValidateTaskCommandAsync(current, "task:queue:inspect", token).ConfigureAwait(false);
        var owner = OriginalQueueOwner(current);
        var result = new List<QueuedFollowUpInspection>();
        foreach (var item in current.Queue.OrderBy(item => item.Position))
        {
            var child = item.Execution is null ? null : await repository.GetAsync(item.TaskId, token).ConfigureAwait(false);
            if (child is not null && (child.ExecutionId != item.Execution!.ExecutionId ||
                child.ContextId != current.ContextId || child.ParentQueuedFollowUp?.OwnerTaskId != taskId ||
                child.ParentQueuedFollowUp.OwnerExecutionId != expectedExecutionId))
                throw new InvalidDataException("The queued child identity or parent lineage differs from its saved claim.");
            var blocker = item.Blocker;
            if (item.State is QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Admitting or QueuedFollowUpState.Running or QueuedFollowUpState.Blocked)
                blocker = owner is null
                    ? (blocker is null ? "" : blocker + " ") + "The original Chat input owner is unavailable after restart. This saved input needs fresh source/permission admission before it can run; no child has been automatically replayed."
                    : blocker ?? (owner.Driver is { IsFaulted: true } ? "The original queue driver failed; inspect its retained child and failure before any retry." : null);
            result.Add(new(item, child is null ? null : TaskExecutionProjection.ForDisplay(child), blocker));
        }
        return result.AsReadOnly();
    }

    private static string QueueInputDigest(QueuedFollowUpTextInput input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            input.Schema.ToString(CultureInfo.InvariantCulture) + "\n" + input.ContextId.ToString("D") + "\n" + input.Revision.ToString(CultureInfo.InvariantCulture) + "\n" + input.Instruction))).ToLowerInvariant();
}
