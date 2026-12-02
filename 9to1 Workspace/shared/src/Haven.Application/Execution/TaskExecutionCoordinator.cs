using System.Collections.Concurrent;
using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Coordinates live steering and durable follow-up work for any Haven execution surface.
/// Persisted state is authoritative; cancellation delegates are intentionally process-local.
/// </summary>
public sealed partial class TaskExecutionCoordinator(
    ITaskExecutionRepository repository,
    IExecutionEventSink events,
    TimeProvider? timeProvider = null,
    ITaskRunAdmissionAuthority? admissionAuthority = null,
    ITaskRunRuntimeSettlement? runtimeSettlement = null,
    ICheckpointRepository? checkpointRepository = null,
    ITaskRunToolActionOwner? toolActionOwner = null,
    ICheckpointExecutionObservationSource? checkpointObservationSource = null,
    TaskRunCloudPermissionRemediationOwner? unstartedPermissionSource = null)
{
    // Retain the exact selected eight-parameter CLR constructor and captured-owner semantics.
    public TaskExecutionCoordinator(ITaskExecutionRepository repository, IExecutionEventSink events,
        TimeProvider? timeProvider, ITaskRunAdmissionAuthority? admissionAuthority,
        ITaskRunRuntimeSettlement? runtimeSettlement, ICheckpointRepository? checkpointRepository,
        ITaskRunToolActionOwner? toolActionOwner, ICheckpointExecutionObservationSource? checkpointObservationSource)
        : this(repository, events, timeProvider, admissionAuthority, runtimeSettlement,
            checkpointRepository, toolActionOwner, checkpointObservationSource, unstartedPermissionSource: null)
    { }

    // Preserve the original three-parameter CLR constructor without claiming attempt authority.
    public TaskExecutionCoordinator(ITaskExecutionRepository repository, IExecutionEventSink events, TimeProvider? timeProvider)
        : this(repository, events, timeProvider, admissionAuthority: null, runtimeSettlement: null,
            checkpointRepository: null, toolActionOwner: null, checkpointObservationSource: null)
    {
    }

    private readonly TaskRunCloudPermissionRemediationOwner? _unstartedPermissionSource = unstartedPermissionSource;
    private readonly ITaskRunAdmissionAuthority? _admissionAuthority = admissionAuthority;
    private readonly ITaskRunRuntimeSettlement? _runtimeSettlement = runtimeSettlement;
    private readonly ICheckpointRepository? _checkpointRepository = checkpointRepository;
    private readonly ITaskRunToolActionOwner? _toolActionOwner = toolActionOwner;
    private readonly ICheckpointExecutionObservationSource? _checkpointObservationSource = checkpointObservationSource;

    public const int MaximumQueuedTextLength = 32_768;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<(Guid TaskId, Guid ActionId), CancellationTokenSource> _cancellableActions = new();

    public TaskFollowUpMode InferMode(string instruction)
    {
        var value = instruction.Trim().ToLowerInvariant();
        if (value.StartsWith("after that", StringComparison.Ordinal) ||
            value.StartsWith("afterwards", StringComparison.Ordinal) ||
            value.StartsWith("when you're done", StringComparison.Ordinal) ||
            value.StartsWith("when you are done", StringComparison.Ordinal) ||
            value.StartsWith("once you're done", StringComparison.Ordinal) ||
            value.StartsWith("then ", StringComparison.Ordinal)) return TaskFollowUpMode.Queue;

        if (value.StartsWith("actually", StringComparison.Ordinal) ||
            value.StartsWith("instead", StringComparison.Ordinal) ||
            value.StartsWith("don't ", StringComparison.Ordinal) ||
            value.StartsWith("do not ", StringComparison.Ordinal) ||
            value.StartsWith("skip ", StringComparison.Ordinal) ||
            value.StartsWith("stop doing", StringComparison.Ordinal) ||
            value.StartsWith("use the existing", StringComparison.Ordinal) ||
            value.StartsWith("make it ", StringComparison.Ordinal) ||
            value.StartsWith("change ", StringComparison.Ordinal) ||
            value.StartsWith("replace ", StringComparison.Ordinal)) return TaskFollowUpMode.Steer;

        // Queue is the conservative default: ambiguous text must not mutate an active action.
        return TaskFollowUpMode.Queue;
    }

    public async Task<TaskExecutionSnapshot> BeginAsync(
        Guid contextId, Guid executionId, string promptSummary, TaskExecutionDurability durability,
        IReadOnlyCollection<string>? approvedPermissionScopes, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var snapshot = new TaskExecutionSnapshot(
            Guid.NewGuid(), contextId, executionId, SensitiveTextRedactor.Redact(promptSummary, 240),
            TaskExecutionLifecycle.Running, durability, 1, [], [], [], NormalizeScopes(approvedPermissionScopes),
            null, now, now);
        snapshot = await PersistAsync(snapshot, cancellationToken).ConfigureAwait(false);
        return snapshot;
    }

    public Task<TaskExecutionSnapshot?> GetAsync(Guid taskId, CancellationToken cancellationToken) =>
        repository.GetAsync(taskId, cancellationToken);

    public Task<TaskExecutionSnapshot?> GetByContextAsync(Guid contextId, CancellationToken cancellationToken) =>
        repository.GetByContextAsync(contextId, cancellationToken);

    // Preserve the original ordinary/telemetry CLR entry; it conveys no canonical attempt authority.
    public Task<TaskExecutionSnapshot> RegisterActionAsync(
        Guid taskId, Guid actionId, Guid? parentActionId, string summary,
        TaskActionInterruptionPolicy interruptionPolicy, CancellationTokenSource? cancellationSource,
        IReadOnlyCollection<string>? requiredPermissionScopes, CancellationToken cancellationToken) =>
        RegisterActionAsync(taskId, actionId, parentActionId, summary, interruptionPolicy, cancellationSource,
            requiredPermissionScopes, cancellationToken, expectedAttemptId: null, originalToolIntent: null);

    public async Task<TaskExecutionSnapshot> RegisterActionAsync(
        Guid taskId, Guid actionId, Guid? parentActionId, string summary,
        TaskActionInterruptionPolicy interruptionPolicy, CancellationTokenSource? cancellationSource,
        IReadOnlyCollection<string>? requiredPermissionScopes, CancellationToken cancellationToken,
        Guid? expectedAttemptId = null, TaskOriginalToolIntent? originalToolIntent = null)
    {
        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        if (snapshot.OwnerBinding is not null) RequireCurrentAttempt(snapshot, expectedAttemptId);
        var nodes = snapshot.Plan.ToList();
        var node = new TaskPlanNode(actionId, parentActionId, SensitiveTextRedactor.Redact(summary, 256),
            TaskPlanNodeState.Running, interruptionPolicy, snapshot.PlanVersion,
            RequiredPermissionScopes: NormalizeScopes(requiredPermissionScopes)) { OriginalToolIntent = originalToolIntent };
        var index = nodes.FindIndex(item => item.ActionId == actionId);
        if (index >= 0 && nodes[index].State == TaskPlanNodeState.Completed)
        {
            // An admitted retry must not redispatch work whose owning service already accepted it.
            if (nodes[index].ParentActionId != parentActionId || nodes[index].InterruptionPolicy != interruptionPolicy
                || nodes[index].OriginalToolIntent != originalToolIntent)
                throw new InvalidOperationException("An accepted action identity cannot be reused for different work.");
            return snapshot;
        }
        if (snapshot.OwnerBinding is not null && index >= 0
            && (nodes[index].OriginalToolIntent is not null || originalToolIntent is not null)
            && nodes[index].State != TaskPlanNodeState.Pending)
            throw new InvalidOperationException("An admitted or uncertain original tool action cannot be reacquired by ActionId.");
        if (index >= 0) nodes[index] = node; else nodes.Add(node);
        var updated = snapshot with { Plan = nodes, State = TaskExecutionLifecycle.Running, UpdatedAt = _time.GetUtcNow() };
        updated = await PersistAsync(updated, cancellationToken).ConfigureAwait(false);
        if (cancellationSource is not null && interruptionPolicy == TaskActionInterruptionPolicy.ReadOnlyCancellable)
            _cancellableActions[(taskId, actionId)] = cancellationSource;
        return updated;
    }

    public async Task<TaskExecutionSnapshot> CompleteActionAsync(Guid taskId, Guid actionId, bool succeeded, CancellationToken cancellationToken)
    {
        _cancellableActions.TryRemove((taskId, actionId), out _);
        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        if (snapshot.OwnerBinding is not null)
            throw new InvalidOperationException("An authorized task requires current-attempt owner acceptance; use AcceptActionAsync.");
        var action = snapshot.Plan.FirstOrDefault(item => item.ActionId == actionId)
            ?? throw new KeyNotFoundException("The action was not admitted to this task.");
        if (action.State == TaskPlanNodeState.Superseded) return snapshot;
        if (action.State == TaskPlanNodeState.Completed)
        {
            if (!succeeded) throw new InvalidOperationException("A completed owner action cannot be downgraded by a late failure.");
            return snapshot;
        }
        var nodes = snapshot.Plan.Select(item => item.ActionId == actionId
            ? item with { State = succeeded ? TaskPlanNodeState.Completed : TaskPlanNodeState.Failed } : item).ToArray();
        var updated = snapshot with
        {
            Plan = nodes,
            LastCheckpointActionId = succeeded ? actionId : snapshot.LastCheckpointActionId,
            UpdatedAt = _time.GetUtcNow()
        };
        updated = await PersistAsync(updated, cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public Task<FollowUpDecision> SubmitFollowUpAsync(
        Guid taskId, string instruction, TaskFollowUpMode? explicitMode, IReadOnlyCollection<Guid>? affectedActionIds,
        IReadOnlyCollection<string>? requiredPermissionScopes, CancellationToken cancellationToken) =>
        StartOriginalFollowUpInput(original => SubmitFollowUpCoreAsync(taskId, instruction, explicitMode, affectedActionIds,
            requiredPermissionScopes, cancellationToken, original));

    private async Task<FollowUpDecision> SubmitFollowUpCoreAsync(
        Guid taskId, string instruction, TaskFollowUpMode? explicitMode, IReadOnlyCollection<Guid>? affectedActionIds,
        IReadOnlyCollection<string>? requiredPermissionScopes, CancellationToken cancellationToken, OriginalFollowUpInputCall originalInput)
    {
        if (string.IsNullOrWhiteSpace(instruction)) throw RefuseOriginalFollowUpInput(new ArgumentException("A follow-up instruction is required.", nameof(instruction)), originalInput);
        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:follow-up", cancellationToken).ConfigureAwait(false);
        var mode = explicitMode ?? InferMode(instruction);
        var inference = explicitMode is null ? TaskFollowUpInference.Inferred : TaskFollowUpInference.Explicit;
        return mode == TaskFollowUpMode.Queue
            ? await QueueAsync(taskId, instruction, inference, cancellationToken, originalInput).ConfigureAwait(false)
            : await SteerAsync(taskId, instruction, inference, affectedActionIds, requiredPermissionScopes, cancellationToken, originalInput: originalInput).ConfigureAwait(false);
    }

    public async Task<QueuedFollowUpTask> EditQueuedAsync(Guid ownerTaskId, Guid queuedTaskId, string summary,
        Guid? dependencyTaskId, CancellationToken cancellationToken)
    {
        var snapshot = await RequireAsync(ownerTaskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:queue:edit", cancellationToken).ConfigureAwait(false);
        DemandDurableQueuedInputOwner(snapshot);
        var queue = snapshot.Queue.ToList();
        var index = queue.FindIndex(item => item.TaskId == queuedTaskId);
        if (index < 0) throw new KeyNotFoundException("Queued task was not found.");
        if (queue[index].Execution is not null || queue[index].State is not (QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Blocked))
            throw new InvalidOperationException("Only pending queued work can be edited.");
        ValidateQueuedTextLength(summary);
        EnsureDependency(queuedTaskId, dependencyTaskId, queue);
        var input = queue[index].Input is null ? null : RequireExactQueuedText(snapshot, queue[index]);
        queue[index] = queue[index] with
        {
            Summary = SensitiveTextRedactor.Redact(summary, 500), DependencyTaskId = dependencyTaskId, UpdatedAt = _time.GetUtcNow(),
            Input = input is null ? null : input with { Instruction = summary, Revision = checked(input.Revision + 1) }
        };
        await PersistQueueAsync(snapshot, queue, cancellationToken).ConfigureAwait(false);
        return queue[index];
    }

    public async Task RemoveQueuedAsync(Guid ownerTaskId, Guid queuedTaskId, CancellationToken cancellationToken)
    {
        var snapshot = await RequireAsync(ownerTaskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:queue:remove", cancellationToken).ConfigureAwait(false);
        var queue = snapshot.Queue.ToList();
        var item = queue.FirstOrDefault(entry => entry.TaskId == queuedTaskId);
        if (item is null) return;
        if (item.Execution is not null || item.State is QueuedFollowUpState.Running or QueuedFollowUpState.Completed)
            throw new InvalidOperationException("Running or completed queued work cannot be removed.");
        queue.Remove(item);
        Reposition(queue);
        await PersistQueueAsync(snapshot, queue, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<QueuedFollowUpTask>> ReorderQueueAsync(Guid ownerTaskId, IReadOnlyList<Guid> orderedTaskIds, CancellationToken cancellationToken)
    {
        var snapshot = await RequireAsync(ownerTaskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:queue:reorder", cancellationToken).ConfigureAwait(false);
        if (orderedTaskIds.Count != snapshot.Queue.Count || orderedTaskIds.Distinct().Count() != snapshot.Queue.Count ||
            snapshot.Queue.Any(item => !orderedTaskIds.Contains(item.TaskId)))
            throw new ArgumentException("Reorder must contain every queued task exactly once.", nameof(orderedTaskIds));
        var byId = snapshot.Queue.ToDictionary(item => item.TaskId);
        var queue = orderedTaskIds.Select((id, position) => byId[id] with { Position = position, UpdatedAt = _time.GetUtcNow() }).ToList();
        await PersistQueueAsync(snapshot, queue, cancellationToken).ConfigureAwait(false);
        return queue;
    }

    public async Task<FollowUpDecision> PromoteQueuedToSteerAsync(Guid ownerTaskId, Guid queuedTaskId,
        IReadOnlyCollection<Guid>? affectedActionIds, CancellationToken cancellationToken)
    {
        var snapshot = await RequireAsync(ownerTaskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:queue:promote-to-steer", cancellationToken).ConfigureAwait(false);
        DemandOriginalPassMayReceiveSteer(snapshot); // Refuse before changing any queued row.
        var queue = snapshot.Queue.ToList();
        var index = queue.FindIndex(item => item.TaskId == queuedTaskId);
        if (index < 0) throw new KeyNotFoundException("Queued task was not found.");
        if (queue[index].Execution is not null || queue[index].State is not (QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Blocked))
            throw new InvalidOperationException("Only pending queued work can be promoted.");
        DemandDurableQueuedInputOwner(snapshot);
        var input = RequireExactQueuedText(snapshot, queue[index]);
        // The exact accepted queued input and its resulting steer change in ONE owner CAS.
        // A legacy summary cannot supply missing input; a refused write leaves the queue intact.
        return await SteerAsync(ownerTaskId, input.Instruction, TaskFollowUpInference.Explicit,
            affectedActionIds, null, cancellationToken, queue[index]).ConfigureAwait(false);
    }

    public async Task<QueueCheckpointResult> ReachCheckpointAsync(Guid ownerTaskId, Guid? completedActionId, bool ownerCompleted, CancellationToken cancellationToken)
    {
        var snapshot = await RequireAsync(ownerTaskId, cancellationToken).ConfigureAwait(false);
        if (snapshot.OwnerBinding is not null && ownerCompleted)
            throw new InvalidOperationException("An authority-bound task requires exact attempt settlement; use CompleteAttemptAsync.");
        if (completedActionId is { } completed) snapshot = await CompleteActionAsync(ownerTaskId, completed, true, cancellationToken).ConfigureAwait(false);
        if (ownerCompleted) snapshot = snapshot with { State = TaskExecutionLifecycle.Completed, UpdatedAt = _time.GetUtcNow() };
        var queue = snapshot.Queue.ToList();
        var completedIds = queue.Where(item => item.State == QueuedFollowUpState.Completed).Select(item => item.TaskId).ToHashSet();
        QueuedFollowUpTask? ready = null;
        foreach (var candidate in queue.OrderBy(item => item.Position))
        {
            if (candidate.State != QueuedFollowUpState.Queued) continue;
            if (candidate.DependencyTaskId is { } dependency && !completedIds.Contains(dependency)) continue;
            if (!ownerCompleted && snapshot.State != TaskExecutionLifecycle.Completed && snapshot.LastCheckpointActionId is null) continue;
            ready = candidate with { State = QueuedFollowUpState.Ready, UpdatedAt = _time.GetUtcNow() };
            queue[queue.FindIndex(item => item.TaskId == candidate.TaskId)] = ready;
            break;
        }
        snapshot = snapshot with { Queue = queue, UpdatedAt = _time.GetUtcNow() };
        snapshot = await PersistAsync(snapshot, cancellationToken).ConfigureAwait(false);
        if (ready is not null) PublishQueue(snapshot, ready, ExecutionActionStatus.Queued, "Queued follow-up ready");
        return new QueueCheckpointResult(snapshot, ready);
    }

    public async Task<QueueCheckpointResult> ReachSafeBoundaryAsync(Guid taskId, Guid actionId, CancellationToken cancellationToken)
    {
        _cancellableActions.TryRemove((taskId, actionId), out _);
        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        var boundaryAction = snapshot.Plan.FirstOrDefault(item => item.ActionId == actionId)
            ?? throw new KeyNotFoundException("The safe-boundary action was not admitted to this task.");
        if (boundaryAction.State != TaskPlanNodeState.Completed)
            throw new InvalidOperationException("A safe boundary requires the owning service's accepted action.");
        var pending = snapshot.Steers.Where(item => item.State == SteerInstructionState.WaitingSafeBoundary && item.AffectedActionIds.Contains(actionId))
            .OrderBy(item => item.Sequence).LastOrDefault();
        if (pending is null)
        {
            snapshot = snapshot with { LastCheckpointActionId = actionId, UpdatedAt = _time.GetUtcNow() };
            snapshot = await PersistAsync(snapshot, cancellationToken).ConfigureAwait(false);
            return await ReachCheckpointAsync(taskId, null, false, cancellationToken).ConfigureAwait(false);
        }

        // The action has already crossed its commit boundary. Preserve its terminal state rather than
        // pretending it was undone or scheduling a duplicate replacement. The next pending work is
        // what the steer replans.
        var version = snapshot.PlanVersion + 1;
        var steers = snapshot.Steers.Select(item => item.Id == pending.Id ? item with { State = SteerInstructionState.Received } : item).ToArray();
        snapshot = snapshot with { Steers = steers, PlanVersion = version, State = TaskExecutionLifecycle.Running, LastCheckpointActionId = actionId, UpdatedAt = _time.GetUtcNow() };
        snapshot = await PersistAsync(snapshot, cancellationToken).ConfigureAwait(false);
        PublishSteer(snapshot, pending with { State = SteerInstructionState.Received }, ExecutionActionStatus.Queued, "Steer received for the next model request", actionId);
        return await ReachCheckpointAsync(taskId, null, false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TaskExecutionSnapshot> MarkQueuedTaskStateAsync(Guid ownerTaskId, Guid queuedTaskId, QueuedFollowUpState state,
        string? idempotencyKey, CancellationToken cancellationToken)
    {
        var snapshot = await RequireAsync(ownerTaskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:queue:state", cancellationToken).ConfigureAwait(false);
        var queue = snapshot.Queue.ToList();
        var index = queue.FindIndex(item => item.TaskId == queuedTaskId);
        if (index < 0) throw new KeyNotFoundException("Queued task was not found.");
        var current = queue[index];
        if (snapshot.OwnerBinding is not null)
            throw new InvalidOperationException("Only the actual queued child owner may publish execution outcomes; a command or saved status is not completion evidence.");
        if (current.State == QueuedFollowUpState.Completed)
        {
            if (state == QueuedFollowUpState.Completed && !string.IsNullOrWhiteSpace(idempotencyKey) && current.IdempotencyKey == idempotencyKey) return snapshot;
            throw new InvalidOperationException("Completed queued work cannot execute twice.");
        }
        queue[index] = current with { State = state, IdempotencyKey = idempotencyKey ?? current.IdempotencyKey, UpdatedAt = _time.GetUtcNow() };
        snapshot = snapshot with { Queue = queue, UpdatedAt = _time.GetUtcNow() };
        snapshot = await PersistAsync(snapshot, cancellationToken).ConfigureAwait(false);
        PublishQueue(snapshot, queue[index], MapQueueStatus(state), "Queued follow-up state changed");
        return snapshot;
    }

    public async Task<TaskExecutionSnapshot> RestoreAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:restore", cancellationToken).ConfigureAwait(false);
        if (snapshot.Durability != TaskExecutionDurability.InMemoryContinuation ||
            snapshot.State is not (TaskExecutionLifecycle.Running or TaskExecutionLifecycle.WaitingSafeBoundary)) return snapshot;
        var restored = snapshot with
        {
            State = TaskExecutionLifecycle.Suspended,
            Plan = snapshot.Plan.Select(item => item.State is TaskPlanNodeState.Running or TaskPlanNodeState.WaitingSafeBoundary
                ? item with { State = TaskPlanNodeState.RequiresReexecution } : item).ToArray(),
            Queue = snapshot.Queue.Select(item => item.State == QueuedFollowUpState.Running
                ? item with { State = QueuedFollowUpState.Ready, UpdatedAt = _time.GetUtcNow() } : item).ToArray(),
            UpdatedAt = _time.GetUtcNow()
        };
        restored = await PersistAsync(restored, cancellationToken).ConfigureAwait(false);
        ObserveEvent(restored, new ExecutionEvent(Guid.NewGuid(), restored.ExecutionId, Guid.NewGuid(), restored.LastCheckpointActionId,
            ExecutionOrigin.Haven, ExecutionActionType.Warning, ExecutionActionStatus.Suspended, "Execution continuation requires re-run", null,
            "Persisted plan and queue state were restored, but the prior in-memory continuation was not. The unfinished action is marked for re-execution.",
            "task-coordination", _time.GetUtcNow(), TaskId: restored.TaskId));
        return restored;
    }

    private async Task<FollowUpDecision> QueueAsync(Guid taskId, string instruction, TaskFollowUpInference inference,
        CancellationToken cancellationToken, OriginalFollowUpInputCall originalInput)
    {
        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:queue", cancellationToken).ConfigureAwait(false);
        DemandDurableQueuedInputOwner(snapshot, originalInput);
        if (snapshot.OwnerBinding is not null && snapshot.State is
            TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed)
            throw RefuseOriginalFollowUpInput(new InvalidOperationException(
                "The original task pass has settled; this follow-up was not queued and its draft is retained."), originalInput);
        ValidateQueuedTextLength(instruction, originalInput);
        if (snapshot.Queue.Count >= 32)
            throw RefuseOriginalFollowUpInput(new InvalidOperationException("This queue already contains 32 retained inputs; the draft has not been submitted."), originalInput);
        var now = _time.GetUtcNow();
        var queue = snapshot.Queue.OrderBy(item => item.Position).ToList();
        var queued = new QueuedFollowUpTask(Guid.NewGuid(), taskId, snapshot.ExecutionId, SensitiveTextRedactor.Redact(instruction, 500),
            queue.Count == 0 ? 1 : queue.Max(item => item.CreationOrder) + 1, queue.Count, QueuedFollowUpState.Queued, null, now, now)
        { Input = new QueuedFollowUpTextInput(1, snapshot.ContextId, null, 1, instruction) };
        queue.Add(queued);
        var updated = snapshot with { Queue = queue, UpdatedAt = now };
        updated = await PersistAsync(updated, cancellationToken).ConfigureAwait(false);
        PublishQueue(updated, queued, ExecutionActionStatus.Queued, "Follow-up queued");
        StartOriginalQueueDrain(updated);
        return new FollowUpDecision(TaskFollowUpMode.Queue, inference, updated, QueuedTask: queued);
    }

    private async Task<FollowUpDecision> SteerAsync(Guid taskId, string instruction, TaskFollowUpInference inference,
        IReadOnlyCollection<Guid>? affectedActionIds, IReadOnlyCollection<string>? requiredPermissionScopes, CancellationToken cancellationToken,
        QueuedFollowUpTask? queuedPromotion = null, OriginalFollowUpInputCall? originalInput = null)
    {
        if (instruction.Length > MaximumSteerInstructionLength)
            throw RefuseOriginalFollowUpInput(new ArgumentException($"A steering instruction must contain at most {MaximumSteerInstructionLength:N0} characters; the draft has not been submitted.", nameof(instruction)), originalInput);
        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:steer", cancellationToken).ConfigureAwait(false);
        DemandOriginalPassMayReceiveSteer(snapshot);
        if (queuedPromotion is not null && (!snapshot.Queue.Contains(queuedPromotion)
            || queuedPromotion.OwnerTaskId != snapshot.TaskId || queuedPromotion.Input?.Instruction != instruction
            || queuedPromotion.State is not (QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Blocked)))
            throw new InvalidOperationException("The selected queued input changed before promotion; its saved state is unchanged.");
        if (queuedPromotion is not null) DemandDurableQueuedInputOwner(snapshot, originalInput);
        var scopes = NormalizeScopes(requiredPermissionScopes);
        var requiresApproval = scopes.Any(scope => !snapshot.ApprovedPermissionScopes.Contains(scope, StringComparer.OrdinalIgnoreCase));
        var affected = (affectedActionIds is { Count: > 0 } ? affectedActionIds : snapshot.Plan
            .Where(item => item.State is TaskPlanNodeState.Running or TaskPlanNodeState.Pending).Select(item => item.ActionId).TakeLast(1)).Distinct().ToArray();
        var now = _time.GetUtcNow();
        var sequence = snapshot.Steers.Count == 0 ? 1 : snapshot.Steers.Max(item => item.Sequence) + 1;
        var steerId = Guid.NewGuid();
        // Reserve exact Temporary input in its actual live owner before any node cancellation
        // or durable write. If the owner is unavailable/full, the submitted draft remains intact.
        var originalInputOnly = RetainOriginalSteeringInputIfRequired(snapshot, steerId, instruction, originalInput);
        var summary = originalInputOnly ? "Temporary steering instruction" : SensitiveTextRedactor.Redact(instruction, 500);
        var queue = queuedPromotion is null ? snapshot.Queue : Array.AsReadOnly(snapshot.Queue.Select(item =>
            item.TaskId == queuedPromotion.TaskId ? item with { State = QueuedFollowUpState.PromotedToSteer, UpdatedAt = now } : item).ToArray());
        var steers = snapshot.Steers.ToList();
        var supersededSteers = new List<SteerInstruction>();
        for (var i = 0; i < steers.Count; i++)
        {
            var older = steers[i];
            if (older.State is SteerInstructionState.Pending or SteerInstructionState.WaitingSafeBoundary or SteerInstructionState.Received or SteerInstructionState.Applied && older.AffectedActionIds.Intersect(affected).Any())
            {
                steers[i] = older with { State = SteerInstructionState.Superseded, SupersededById = steerId };
                supersededSteers.Add(steers[i]);
            }
        }
        if (requiresApproval)
        {
            var blocked = new SteerInstruction(steerId, taskId, snapshot.ExecutionId, sequence, summary,
                inference, SteerInstructionState.Blocked, affected, now, RequiredPermissionScopes: scopes)
            { Instruction = originalInputOnly ? null : instruction, OriginalInputOnly = originalInputOnly ? true : null,
                ContextId = snapshot.ContextId, ReceivedRevision = checked(snapshot.PersistenceRevision + 1) };
            steers.Add(blocked);
            var blockedSnapshot = snapshot with { Steers = steers, Queue = queue, State = TaskExecutionLifecycle.Blocked, UpdatedAt = now };
            blockedSnapshot = await PersistAsync(blockedSnapshot, cancellationToken).ConfigureAwait(false);
            foreach (var older in supersededSteers)
                PublishSteer(blockedSnapshot, older, ExecutionActionStatus.Superseded, "Earlier steer superseded");
            PublishSteer(blockedSnapshot, blocked, ExecutionActionStatus.UserActionRequired, "Steer needs existing approval flow");
            return new FollowUpDecision(TaskFollowUpMode.Steer, inference, blockedSnapshot, blocked, RequiresApproval: true);
        }

        var nodes = snapshot.Plan.ToList();
        var cancellationRequested = false;
        var waiting = false;
        var version = snapshot.PlanVersion;
        // Composer steering changes future work. A default selection must not rewrite the
        // actual in-flight model/tool node or invalidate its owning terminal acknowledgment.
        // Explicit action steering retains its existing pre-effect invalidation boundary.
        foreach (var actionId in affectedActionIds is { Count: > 0 } ? affected : [])
        {
            var index = nodes.FindIndex(item => item.ActionId == actionId);
            if (index < 0 || nodes[index].State == TaskPlanNodeState.Completed) continue;
            var node = nodes[index];
            if (node.State == TaskPlanNodeState.Running && node.InterruptionPolicy is TaskActionInterruptionPolicy.SafeBoundary or TaskActionInterruptionPolicy.AtomicCommit)
            {
                waiting = true;
                nodes[index] = node with { State = TaskPlanNodeState.WaitingSafeBoundary };
                continue;
            }
            if (node.State == TaskPlanNodeState.Running && node.InterruptionPolicy == TaskActionInterruptionPolicy.ReadOnlyCancellable &&
                _cancellableActions.TryGetValue((taskId, actionId), out var source))
            {
                cancellationRequested = true;
                try { source.Cancel(); } catch (ObjectDisposedException) { }
            }
            nodes[index] = node with { State = TaskPlanNodeState.Superseded };
            version++;
            nodes.Add(node with { ActionId = Guid.NewGuid(), State = TaskPlanNodeState.Pending, PlanVersion = version, SupersedesActionId = actionId });
        }
        var steerState = waiting ? SteerInstructionState.WaitingSafeBoundary : SteerInstructionState.Received;
        var steer = new SteerInstruction(steerId, taskId, snapshot.ExecutionId, sequence, summary,
            inference, steerState, affected, now, RequiredPermissionScopes: scopes)
        { Instruction = originalInputOnly ? null : instruction, OriginalInputOnly = originalInputOnly ? true : null,
                ContextId = snapshot.ContextId, ReceivedRevision = checked(snapshot.PersistenceRevision + 1) };
        steers.Add(steer);
        var updated = snapshot with { Steers = steers, Queue = queue, Plan = nodes, PlanVersion = version,
            State = waiting ? TaskExecutionLifecycle.WaitingSafeBoundary : snapshot.State, UpdatedAt = now };
        DemandOriginalPassMayReceiveSteer(snapshot);
        updated = await PersistAsync(updated, cancellationToken).ConfigureAwait(false);
        foreach (var older in supersededSteers)
            PublishSteer(updated, older, ExecutionActionStatus.Superseded, "Earlier steer superseded");
        PublishSteer(updated, steer, waiting ? ExecutionActionStatus.PendingSafeBoundary : ExecutionActionStatus.Queued,
            waiting ? "Steer waiting for safe boundary" : "Steer received for the next model request");
        return new FollowUpDecision(TaskFollowUpMode.Steer, inference, updated, steer, CancellationRequested: cancellationRequested, WaitingForSafeBoundary: waiting);
    }

    private async Task<TaskExecutionSnapshot> RequireAsync(Guid taskId, CancellationToken cancellationToken) =>
        await repository.GetAsync(taskId, cancellationToken).ConfigureAwait(false) ?? throw new KeyNotFoundException("Task execution was not found.");

    private async Task PersistQueueAsync(TaskExecutionSnapshot snapshot, List<QueuedFollowUpTask> queue, CancellationToken cancellationToken)
    {
        var updated = snapshot with { Queue = queue, UpdatedAt = _time.GetUtcNow() };
        updated = await PersistAsync(updated, cancellationToken).ConfigureAwait(false);
    }

    private void PublishSteer(TaskExecutionSnapshot snapshot, SteerInstruction steer, ExecutionActionStatus status, string name, Guid? oldAction = null, Guid? newAction = null)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["steerId"] = steer.Id.ToString(), ["sequence"] = steer.Sequence.ToString(),
            ["affectedActionIds"] = string.Join(",", steer.AffectedActionIds), ["planVersion"] = snapshot.PlanVersion.ToString()
        };
        if (steer.SupersededById is { } supersededBy) metadata["supersededBySteerId"] = supersededBy.ToString();
        if (oldAction is { } oldId) metadata["supersededActionId"] = oldId.ToString();
        if (newAction is { } newId) metadata["replacementActionId"] = newId.ToString();
        ObserveEvent(snapshot, new ExecutionEvent(Guid.NewGuid(), snapshot.ExecutionId, steer.Id, oldAction, ExecutionOrigin.Haven, ExecutionActionType.Steer, status, name,
            steer.State == SteerInstructionState.Applied ? "The exact instruction is bound to an admitted future model request."
                : "The steering instruction is retained; receipt alone does not change future model input.", steer.Summary, "task-coordination", _time.GetUtcNow(),
            TaskId: snapshot.TaskId, SafeMetadata: metadata));
    }

    private void PublishQueue(TaskExecutionSnapshot snapshot, QueuedFollowUpTask queued, ExecutionActionStatus status, string name)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["queuedTaskId"] = queued.TaskId.ToString(), ["queuePosition"] = queued.Position.ToString(), ["creationOrder"] = queued.CreationOrder.ToString()
        };
        if (queued.DependencyTaskId is { } dependency) metadata["dependencyTaskId"] = dependency.ToString();
        ObserveEvent(snapshot, new ExecutionEvent(Guid.NewGuid(), snapshot.ExecutionId, queued.TaskId, null, ExecutionOrigin.Haven, ExecutionActionType.Queue, status, name,
            null, queued.Summary, "task-coordination", _time.GetUtcNow(), TaskId: snapshot.TaskId, SafeMetadata: metadata));
    }

    private static ExecutionActionStatus MapQueueStatus(QueuedFollowUpState state) => state switch
    {
        QueuedFollowUpState.Queued or QueuedFollowUpState.Ready or QueuedFollowUpState.Admitting => ExecutionActionStatus.Queued,
        QueuedFollowUpState.Running => ExecutionActionStatus.Running,
        QueuedFollowUpState.Blocked => ExecutionActionStatus.Blocked,
        QueuedFollowUpState.Completed => ExecutionActionStatus.Completed,
        QueuedFollowUpState.Failed => ExecutionActionStatus.Failed,
        QueuedFollowUpState.Cancelled or QueuedFollowUpState.PromotedToSteer => ExecutionActionStatus.Cancelled,
        _ => ExecutionActionStatus.Warning
    };

    private static void ValidateQueuedTextLength(string instruction, OriginalFollowUpInputCall? originalInput = null)
    {
        if (string.IsNullOrWhiteSpace(instruction) || instruction.Length > MaximumQueuedTextLength)
            throw RefuseOriginalFollowUpInput(new ArgumentException(
                $"A queued message must contain between 1 and {MaximumQueuedTextLength:N0} characters; the draft has not been submitted.",
                nameof(instruction)), originalInput);
    }

    private static QueuedFollowUpTextInput RequireExactQueuedText(TaskExecutionSnapshot owner, QueuedFollowUpTask queued)
    {
        var input = queued.Input ?? throw new InvalidOperationException(
            "This legacy queue row has no complete original input. Its summary cannot become an instruction.");
        if (input.Schema != 1 || input.ContextId != owner.ContextId || input.Revision < 1 ||
            input.BranchId is not null || queued.OwnerTaskId != owner.TaskId || queued.OriginatingExecutionId != owner.ExecutionId)
            throw new InvalidOperationException("The exact queued input owner or supported text scope is unavailable.");
        ValidateQueuedTextLength(input.Instruction);
        return input;
    }

    private static IReadOnlyList<string> NormalizeScopes(IReadOnlyCollection<string>? scopes) => scopes is null ? [] : scopes
        .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();

    private static void Reposition(List<QueuedFollowUpTask> queue)
    {
        for (var i = 0; i < queue.Count; i++) queue[i] = queue[i] with { Position = i };
    }

    private static void EnsureDependency(Guid taskId, Guid? dependencyTaskId, IReadOnlyCollection<QueuedFollowUpTask> queue)
    {
        if (dependencyTaskId is null) return;
        if (dependencyTaskId == taskId) throw new InvalidOperationException("A queued task cannot depend on itself.");
        if (queue.All(item => item.TaskId != dependencyTaskId)) throw new InvalidOperationException("Queue dependencies must reference an explicit queued task.");
    }
}
