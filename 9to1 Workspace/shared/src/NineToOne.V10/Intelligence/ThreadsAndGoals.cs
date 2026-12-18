using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Stable Thread identity across mode/model/provider changes, with Runs as attempts and scoped delegation.</summary>
public sealed class ThreadService : IThreadService
{
    private readonly JsonState<ThreadStateStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ThreadService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<ThreadStateStore>(rootDirectory, "intel.threads");
        _audit = audit;
    }

    public async Task<ThreadRecord> CreateThreadAsync(CreateThreadRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Title, nameof(request.Title));
        if (request.Storage is not ("local" or "mesh" or "cloud"))
        {
            throw V10Guard.Validation("intel.thread_storage_invalid", "F-INTEL", "Thread storage must be local, mesh or cloud.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var thread = await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var id = $"thread-{Guid.NewGuid():N}";
                var participant = new ThreadParticipant($"{id}-owner", "user", ctx.Principal, "user", ctx.Scope, id);
                var created = new ThreadRecord(
                    id,
                    ctx.Principal.PrincipalId,
                    ctx.Scope,
                    request.Title,
                    request.Mode,
                    [participant],
                    [],
                    [],
                    null,
                    now.ToString("O"),
                    now.ToString("O"),
                    "active",
                    request.ModelProfileId,
                    request.EngineId,
                    request.ProviderId,
                    request.Storage,
                    request.RetentionPolicyRef);
                state.Threads[id] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("thread.created", ctx, thread.ThreadId, "allowed", ct).ConfigureAwait(false);
            return thread;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ThreadRecord> GetThreadAsync(string threadId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => ReadThread(state, threadId, ctx), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ThreadRecord> UpdateParticipantAsync(string threadId, ParticipantUpdate update, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        V10Guard.NotNull(update, nameof(update));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var thread = await _state.MutateAsync(state =>
            {
                var current = ReadThread(state, threadId, ctx);
                if (update.Participant is not null && update.Participant.ThreadId != threadId)
                {
                    throw V10Guard.Validation("intel.participant_thread_mismatch", "F-INTEL", "The participant must belong to the same ThreadID.");
                }

                var participants = current.Participants.ToList();
                if (update.Participant is not null)
                {
                    var child = update.Participant;
                    if (child.Kind is "delegated_agent" or "assistant" or "specialist")
                    {
                        var scope = child.Scope;
                        var intersection = scope.TenantId == current.Scope.TenantId && scope.WorkspaceId == current.Scope.WorkspaceId;
                        if (!intersection || (scope.PrincipalId != current.OwnerPrincipalId && scope.PrincipalId != child.Principal.PrincipalId && child.Principal.Kind != PrincipalKind.User))
                        {
                            throw V10Guard.Denied("intel.permission_required", "F-INTEL", "Delegated participants receive only a narrowed scope of the Thread owner.", ctx.TraceId);
                        }
                    }

                    var index = participants.FindIndex(item => item.ParticipantId == child.ParticipantId);
                    if (index >= 0) participants[index] = child; else participants.Add(child);
                }

                var updated = current with
                {
                    Mode = update.Mode ?? current.Mode,
                    ModelProfileId = update.ModelProfileId ?? current.ModelProfileId,
                    EngineId = update.EngineId ?? current.EngineId,
                    ProviderId = update.ProviderId ?? current.ProviderId,
                    Participants = participants.ToArray(),
                    UpdatedAt = DateTimeOffset.UtcNow.ToString("O")
                };
                state.Threads[threadId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("thread.participant_changed", ctx, threadId, "allowed", ct).ConfigureAwait(false);
            return thread;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ThreadRecord> CloseViewAsync(string threadId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var current = ReadThread(state, threadId, ctx);
                var updated = current with { State = "closed_view", UpdatedAt = DateTimeOffset.UtcNow.ToString("O") };
                state.Threads[threadId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ThreadRecord> ResumeThreadAsync(string threadId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var current = ReadThread(state, threadId, ctx);
                var updated = current with { State = "active", UpdatedAt = DateTimeOffset.UtcNow.ToString("O") };
                state.Threads[threadId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RunRecord> SubmitTurnAsync(string threadId, string input, string modelProfileId, string engineId, string providerId, string? routePlanId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        V10Guard.Required(input, nameof(input));
        V10Guard.Required(modelProfileId, nameof(modelProfileId));
        V10Guard.Required(engineId, nameof(engineId));
        V10Guard.Required(providerId, nameof(providerId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var run = await _state.MutateAsync(state =>
            {
                var thread = ReadThread(state, threadId, ctx);
                if (thread.State == "archived")
                {
                    throw V10Guard.Conflict("intel.thread_archived", "F-INTEL", "An archived Thread cannot accept a new turn.", ctx.TraceId);
                }

                if (thread.ModelProfileId != modelProfileId || thread.EngineId != engineId || thread.ProviderId != providerId || thread.LastRoutePlanId != routePlanId)
                {
                    thread = thread with { ModelProfileId = modelProfileId, EngineId = engineId, ProviderId = providerId, LastRoutePlanId = routePlanId, UpdatedAt = DateTimeOffset.UtcNow.ToString("O") };
                }

                var now = DateTimeOffset.UtcNow;
                var created = new RunRecord(
                    $"run-{Guid.NewGuid():N}",
                    threadId,
                    null,
                    null,
                    1,
                    RunState.Running,
                    routePlanId,
                    modelProfileId,
                    engineId,
                    providerId,
                    now,
                    null,
                    [],
                    [],
                    [],
                    input);
                state.Threads[threadId] = thread with { ActiveRunIds = [.. thread.ActiveRunIds, created.RunId], UpdatedAt = now.ToString("O") };
                state.Runs[created.RunId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("run.started", ctx, run.RunId, "running", ct).ConfigureAwait(false);
            return run;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RunRecord> TransitionRunAsync(string runId, RunState state, string? detail, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var run = await _state.MutateAsync(persisted =>
            {
                if (!persisted.Runs.TryGetValue(runId, out var current))
                {
                    throw V10Guard.NotFound("intel.run_not_found", "F-INTEL", "The Run does not exist.");
                }

                if (!Allowed(current.State, state))
                {
                    throw V10Guard.Conflict("intel.run_state", "F-INTEL", $"The Run cannot transition from {current.State} to {state}.", ctx.TraceId);
                }

                var terminal = state is RunState.Completed or RunState.Failed or RunState.Cancelled or RunState.Stopped;
                var updated = current with { State = state, EndedAt = terminal ? DateTimeOffset.UtcNow : null, Detail = detail ?? current.Detail };
                persisted.Runs[runId] = updated;
                if (persisted.Threads.TryGetValue(current.ThreadId, out var thread) && terminal)
                {
                    persisted.Threads[current.ThreadId] = thread with { ActiveRunIds = thread.ActiveRunIds.Where(id => id != runId).ToArray() };
                }

                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("run.state_changed", ctx, runId, state.ToString().ToLowerInvariant(), ct).ConfigureAwait(false);
            return run;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RunRecord> DelegateAsync(string parentRunId, DelegationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(parentRunId, nameof(parentRunId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.NotNull(request.ChildParticipant, nameof(request.ChildParticipant));
        V10Guard.Required(request.Objective, nameof(request.Objective));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var child = await _state.MutateAsync(persisted =>
            {
                if (!persisted.Runs.TryGetValue(parentRunId, out var parent))
                {
                    throw V10Guard.NotFound("intel.run_not_found", "F-INTEL", "The parent Run does not exist.");
                }

                if (parent.State is not (RunState.Running or RunState.ToolRunning or RunState.WaitingInput))
                {
                    throw V10Guard.Conflict("intel.run_state", "F-INTEL", "Only an active parent Run can delegate.", ctx.TraceId);
                }

                var thread = ReadThread(persisted, parent.ThreadId, ctx);
                var participant = request.ChildParticipant;
                if (participant.ThreadId != parent.ThreadId)
                {
                    throw V10Guard.Validation("intel.participant_thread_mismatch", "F-INTEL", "A delegated child executes in the same ThreadID.");
                }

                if (persisted.Participants.ContainsKey(participant.ParticipantId))
                {
                    throw V10Guard.Validation("intel.participant_duplicate", "F-INTEL", "A delegated execution identity must be unique.");
                }

                var now = DateTimeOffset.UtcNow;
                var created = new RunRecord(
                    $"run-{Guid.NewGuid():N}",
                    parent.ThreadId,
                    null,
                    parentRunId,
                    1,
                    RunState.Running,
                    parent.RoutePlanId,
                    parent.ModelProfileId,
                    parent.EngineId,
                    parent.ProviderId,
                    now,
                    null,
                    [],
                    [],
                    [],
                    request.Objective);
                persisted.Participants[participant.ParticipantId] = true;
                persisted.Runs[created.RunId] = created;
                persisted.Threads[parent.ThreadId] = thread with
                {
                    Participants = [.. thread.Participants, participant],
                    ActiveRunIds = [.. thread.ActiveRunIds, created.RunId]
                };
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("run.delegated", ctx, child.RunId, "running", ct).ConfigureAwait(false);
            return child;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RunRecord> CorrectRunAsync(string runId, string correction, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        V10Guard.Required(correction, nameof(correction));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Runs.TryGetValue(runId, out var current))
                {
                    throw V10Guard.NotFound("intel.run_not_found", "F-INTEL", "The Run does not exist.");
                }

                var updated = current with { Corrections = [.. current.Corrections ?? [], correction] };
                persisted.Runs[runId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RunRecord> GetRunAsync(string runId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Runs.TryGetValue(runId, out var run) ? run : throw V10Guard.NotFound("intel.run_not_found", "F-INTEL", "The Run does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ThreadRecord ReadThread(ThreadStateStore state, string threadId, RequestContext ctx)
    {
        if (!state.Threads.TryGetValue(threadId, out var thread))
        {
            throw V10Guard.NotFound("intel.thread_not_found", "F-INTEL", "The Thread does not exist.");
        }

        if (ctx.Principal.Kind != PrincipalKind.Organisation &&
            !string.Equals(thread.OwnerPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) &&
            thread.Participants.All(participant => participant.Principal.PrincipalId != ctx.Principal.PrincipalId))
        {
            throw V10Guard.Denied("intel.permission_required", "F-INTEL", "This Thread is not in the principal's admitted scope.", ctx.TraceId);
        }

        return thread;
    }

    private static bool Allowed(RunState from, RunState to)
    {
        if (to == from) return true;
        return from switch
        {
            RunState.Queued => to is RunState.Starting or RunState.Cancelled or RunState.Stopped,
            RunState.Starting => to is RunState.Running or RunState.Failed or RunState.Cancelled,
            RunState.Running => to is RunState.WaitingInput or RunState.WaitingApproval or RunState.Paused or RunState.ToolRunning or RunState.Compacting or RunState.Completed or RunState.Failed or RunState.Cancelled or RunState.Stopped,
            RunState.WaitingInput or RunState.WaitingApproval or RunState.ToolRunning or RunState.Compacting => to is RunState.Running or RunState.Failed or RunState.Cancelled or RunState.Stopped,
            RunState.Paused => to is RunState.Running or RunState.Stopped or RunState.Cancelled,
            _ => false
        };
    }

    private async Task AuditAsync(string action, RequestContext ctx, string target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(target, "F-INTEL", "thread"), "F-INTEL", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ThreadStateStore
    {
        public Dictionary<string, ThreadRecord> Threads { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, RunRecord> Runs { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, bool> Participants { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Durable goals whose completion requires verified evidence against completion conditions.</summary>
public sealed class GoalService : IGoalService
{
    private readonly JsonState<GoalStore> _state;
    private readonly IThreadService _threads;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public GoalService(string rootDirectory, IThreadService threads)
    {
        _state = new JsonState<GoalStore>(rootDirectory, "intel.goals");
        _threads = threads;
    }

    public async Task<GoalRecord> CreateAsync(string threadId, string objective, IReadOnlyList<string> completionConditions, string? parentGoalId, int priority, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        V10Guard.Required(objective, nameof(objective));
        if (completionConditions.Count == 0)
        {
            throw V10Guard.Validation("intel.goal_conditions_required", "F-INTEL", "A Goal requires at least one completion condition.");
        }

        _ = await _threads.GetThreadAsync(threadId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var goal = new GoalRecord(
                    $"goal-{Guid.NewGuid():N}",
                    threadId,
                    parentGoalId,
                    objective,
                    completionConditions.ToArray(),
                    GoalState.Active,
                    priority,
                    ctx.Principal.PrincipalId,
                    DateTimeOffset.UtcNow,
                    [],
                    1);
                state.Goals[goal.GoalId] = goal;
                return goal;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GoalRecord> UpdateAsync(string goalId, int expectedVersion, string? objective, IReadOnlyList<string>? completionConditions, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(goalId, nameof(goalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var current = Read(state, goalId);
                if (current.Version != expectedVersion)
                {
                    throw V10Guard.Conflict("intel.goal_version", "F-INTEL", "The Goal changed since it was loaded.", ctx.TraceId);
                }

                if (current.State is GoalState.Completed or GoalState.Cancelled or GoalState.Failed)
                {
                    throw V10Guard.Conflict("intel.goal_terminal", "F-INTEL", "A finalised Goal cannot be edited.", ctx.TraceId);
                }

                var updated = current with
                {
                    Objective = objective ?? current.Objective,
                    CompletionConditions = completionConditions?.ToArray() ?? current.CompletionConditions,
                    Version = current.Version + 1
                };
                state.Goals[goalId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<GoalRecord> PauseAsync(string goalId, RequestContext ctx, CancellationToken ct = default) => SetStateAsync(goalId, GoalState.Paused, ctx, ct);
    public Task<GoalRecord> ResumeAsync(string goalId, RequestContext ctx, CancellationToken ct = default) => SetStateAsync(goalId, GoalState.Active, ctx, ct);
    public Task<GoalRecord> CancelAsync(string goalId, RequestContext ctx, CancellationToken ct = default) => SetStateAsync(goalId, GoalState.Cancelled, ctx, ct);

    public async Task<ProgressEvaluation> EvaluateProgressAsync(string goalId, IReadOnlyList<string> evidenceRefs, IReadOnlyList<string> satisfiedConditions, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(goalId, nameof(goalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var goal = Read(state, goalId);
                var unmet = goal.CompletionConditions.Where(condition => !satisfiedConditions.Contains(condition, StringComparer.Ordinal)).ToArray();
                return new ProgressEvaluation(unmet.Length == 0 && evidenceRefs.Count > 0, unmet, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GoalRecord> CompleteAsync(string goalId, IReadOnlyList<string> evidenceRefs, IReadOnlyList<string> satisfiedConditions, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(goalId, nameof(goalId));
        if (evidenceRefs.Count == 0)
        {
            throw V10Guard.Validation("intel.goal_evidence_required", "F-INTEL", "Goal completion requires verified evidence.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var goal = Read(state, goalId);
                var unmet = goal.CompletionConditions.Where(condition => !satisfiedConditions.Contains(condition, StringComparer.Ordinal)).ToArray();
                if (unmet.Length > 0)
                {
                    throw V10Guard.Conflict("intel.goal_incomplete", "F-INTEL", $"The Goal cannot complete; unmet conditions: {string.Join(", ", unmet)}.", ctx.TraceId);
                }

                var completed = goal with { State = GoalState.Completed, EvidenceRefs = [.. goal.EvidenceRefs, .. evidenceRefs], Version = goal.Version + 1 };
                state.Goals[goalId] = completed;
                return completed;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GoalRecord> GetAsync(string goalId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(goalId, nameof(goalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => Read(state, goalId), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<GoalRecord> SetStateAsync(string goalId, GoalState target, RequestContext ctx, CancellationToken ct)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(goalId, nameof(goalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var goal = Read(state, goalId);
                if (target == GoalState.Paused && goal.State != GoalState.Active || target == GoalState.Active && goal.State != GoalState.Paused && goal.State != GoalState.Blocked || target == GoalState.Cancelled && goal.State is GoalState.Completed or GoalState.Cancelled or GoalState.Failed)
                {
                    throw V10Guard.Conflict("intel.goal_state", "F-INTEL", $"The Goal cannot transition from {goal.State} to {target}.", ctx.TraceId);
                }

                var updated = goal with { State = target, Version = goal.Version + 1 };
                state.Goals[goalId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static GoalRecord Read(GoalStore state, string goalId) =>
        state.Goals.TryGetValue(goalId, out var goal)
            ? goal
            : throw V10Guard.NotFound("intel.goal_not_found", "F-INTEL", "The Goal does not exist.");

    private sealed class GoalStore
    {
        public Dictionary<string, GoalRecord> Goals { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Verified checkpoint capture/restore that invalidates stale approvals and reconciles effects by operation ID.</summary>
public sealed class DurableTaskRegister : IDurableTaskRegister
{
    private readonly JsonState<CheckpointStore> _state;
    private readonly IThreadService _threads;
    private readonly IPermissionAuthority _permissions;
    private readonly IOperationRuntime _operations;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DurableTaskRegister(string rootDirectory, IThreadService threads, IPermissionAuthority permissions, IOperationRuntime operations, IAuditService audit)
    {
        _state = new JsonState<CheckpointStore>(rootDirectory, "intel.taskregister");
        _threads = threads;
        _permissions = permissions;
        _operations = operations;
        _audit = audit;
    }

    public async Task<TaskCheckpoint> CaptureAsync(TaskCheckpointInput input, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.Required(input.ThreadId, nameof(input.ThreadId));
        V10Guard.Required(input.Objective, nameof(input.Objective));
        _ = await _threads.GetThreadAsync(input.ThreadId, ctx, ct).ConfigureAwait(false);
        if (input.RunId is not null)
        {
            var run = await _threads.GetRunAsync(input.RunId, ctx, ct).ConfigureAwait(false);
            if (run.ThreadId != input.ThreadId)
            {
                throw V10Guard.Validation("intel.checkpoint_binding", "F-INTEL", "The checkpoint Run is not bound to the stated ThreadID.");
            }
        }

        var hash = Hash(input);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var checkpoint = await _state.MutateAsync(state =>
            {
                var sequence = state.Sequence.TryGetValue(input.ThreadId, out var current) ? current + 1 : 1;
                state.Sequence[input.ThreadId] = sequence;
                var created = new TaskCheckpoint(
                    $"checkpoint-{Guid.NewGuid():N}",
                    input.ThreadId,
                    input.GoalId,
                    input.RunId,
                    input.Attempt,
                    sequence,
                    input.Objective,
                    input.AcceptedDecisions.ToArray(),
                    input.Constraints.ToArray(),
                    input.OpenQuestions.ToArray(),
                    input.SourceRefs.ToArray(),
                    input.Approvals.ToArray(),
                    input.ConfirmedEffects.ToArray(),
                    input.PendingEffects.ToArray(),
                    input.UnknownEffects.ToArray(),
                    input.MemoryProjectionIds.ToArray(),
                    input.RouteSnapshotId,
                    input.Provenance,
                    hash,
                    "captured",
                    DateTimeOffset.UtcNow);
                state.Checkpoints[created.CheckpointId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("checkpoint.captured", ctx, checkpoint.CheckpointId, "allowed", ct).ConfigureAwait(false);
            return checkpoint;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CheckpointVerification> VerifyAsync(string checkpointId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(checkpointId, nameof(checkpointId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var checkpoint = await _state.ReadAsync(state => Read(state, checkpointId), ct).ConfigureAwait(false);
            return await VerifyCoreAsync(checkpoint, ctx, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TaskCheckpoint> RestoreAsync(string checkpointId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(checkpointId, nameof(checkpointId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var checkpoint = await _state.ReadAsync(state => Read(state, checkpointId), ct).ConfigureAwait(false);
            var verification = await VerifyCoreAsync(checkpoint, ctx, ct).ConfigureAwait(false);
            if (!verification.Valid)
            {
                throw V10Guard.Conflict("intel.checkpoint_incompatible", "F-INTEL", $"Checkpoint restore refused: {verification.Reason}.", ctx.TraceId);
            }

            foreach (var approvalId in checkpoint.Approvals)
            {
                try
                {
                    _ = await _permissions.InvalidateApprovalAsync(approvalId, "checkpoint restored; approval is stale", ctx, ct).ConfigureAwait(false);
                }
                catch (V10Exception exception) when (exception.Error.Category == ErrorCategory.NotFound)
                {
                    // An unknown approval is already invalid; the restore does not invent one.
                }
            }

            var confirmed = checkpoint.ConfirmedEffects.ToList();
            var pending = checkpoint.PendingEffects.ToList();
            foreach (var effect in checkpoint.PendingEffects.ToList())
            {
                var receipt = await _operations.GetReceiptAsync(effect, ctx, ct).ConfigureAwait(false);
                if (receipt is not null && receipt.State == OperationState.Committed)
                {
                    confirmed.Add(effect);
                    pending.Remove(effect);
                }
            }

            return await _state.MutateAsync(state =>
            {
                var restored = checkpoint with
                {
                    State = "restored",
                    ConfirmedEffects = [.. checkpoint.ConfirmedEffects, .. confirmed.Except(checkpoint.ConfirmedEffects, StringComparer.Ordinal)],
                    PendingEffects = pending.ToArray()
                };
                state.Checkpoints[checkpointId] = restored;
                return restored;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<TaskCheckpoint>> ListAsync(string threadId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Checkpoints.Values.Where(item => item.ThreadId == threadId).OrderBy(item => item.Sequence).ToArray(),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CheckpointVerification> VerifyCoreAsync(TaskCheckpoint checkpoint, RequestContext ctx, CancellationToken ct)
    {
        var expected = Hash(checkpoint);
        if (!string.Equals(expected, checkpoint.IntegrityHash, StringComparison.Ordinal))
        {
            return new CheckpointVerification(false, "unavailable", "checkpoint integrity mismatch", [], checkpoint.PendingEffects.ToArray());
        }

        try
        {
            _ = await _threads.GetThreadAsync(checkpoint.ThreadId, ctx, ct).ConfigureAwait(false);
            if (checkpoint.RunId is not null)
            {
                var run = await _threads.GetRunAsync(checkpoint.RunId, ctx, ct).ConfigureAwait(false);
                if (run.ThreadId != checkpoint.ThreadId || run.Attempt != checkpoint.Attempt)
                {
                    return new CheckpointVerification(false, "unavailable", "run/attempt binding mismatch", [], checkpoint.PendingEffects.ToArray());
                }
            }
        }
        catch (V10Exception exception)
        {
            return new CheckpointVerification(false, "unavailable", exception.Error.Message, [], checkpoint.PendingEffects.ToArray());
        }

        var pending = new List<string>();
        foreach (var effect in checkpoint.PendingEffects)
        {
            var receipt = await _operations.GetReceiptAsync(effect, ctx, ct).ConfigureAwait(false);
            if (receipt is null || receipt.State != OperationState.Committed)
            {
                pending.Add(effect);
            }
        }

        return new CheckpointVerification(true, "verified", "binding and integrity verified", [], pending.ToArray());
    }

    private static string Hash(TaskCheckpointInput input) => HashCore(
        input.ThreadId, input.GoalId, input.RunId, input.Attempt, input.Objective,
        input.AcceptedDecisions, input.Constraints, input.OpenQuestions, input.SourceRefs,
        input.Approvals, input.UnknownEffects, input.MemoryProjectionIds, input.RouteSnapshotId, input.Provenance);

    private static string Hash(TaskCheckpoint checkpoint) => HashCore(
        checkpoint.ThreadId, checkpoint.GoalId, checkpoint.RunId, checkpoint.Attempt, checkpoint.Objective,
        checkpoint.AcceptedDecisions, checkpoint.Constraints, checkpoint.OpenQuestions, checkpoint.SourceRefs,
        checkpoint.Approvals, checkpoint.UnknownEffects, checkpoint.MemoryProjectionIds, checkpoint.RouteSnapshotId, checkpoint.Provenance);

    private static string HashCore(
        string threadId, string? goalId, string? runId, int attempt, string objective,
        IReadOnlyList<string> acceptedDecisions, IReadOnlyList<string> constraints, IReadOnlyList<string> openQuestions,
        IReadOnlyList<string> sourceRefs, IReadOnlyList<string> approvals, IReadOnlyList<string> unknownEffects,
        IReadOnlyList<string> memoryProjectionIds, string? routeSnapshotId, string provenance) =>
        V10Hashing.Digest(new { threadId, goalId, runId, attempt, objective, acceptedDecisions, constraints, openQuestions, sourceRefs, approvals, unknownEffects, memoryProjectionIds, routeSnapshotId, provenance });

    private async Task AuditAsync(string action, RequestContext ctx, string checkpointId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(checkpointId, "F-INTEL", "checkpoint"), "F-INTEL", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private static TaskCheckpoint Read(CheckpointStore state, string checkpointId) =>
        state.Checkpoints.TryGetValue(checkpointId, out var checkpoint)
            ? checkpoint
            : throw V10Guard.NotFound("intel.checkpoint_not_found", "F-INTEL", "The checkpoint does not exist.");

    private sealed class CheckpointStore
    {
        public Dictionary<string, TaskCheckpoint> Checkpoints { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> Sequence { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Context snapshots, loss-aware compression and checkpoint restore verification.</summary>
public sealed class ContextService : IContextService
{
    private readonly JsonState<ContextStore> _state;
    private readonly IDurableTaskRegister _checkpoints;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ContextService(string rootDirectory, IDurableTaskRegister checkpoints)
    {
        _state = new JsonState<ContextStore>(rootDirectory, "intel.context");
        _checkpoints = checkpoints;
    }

    public async Task<ContextSnapshotRecord> AssembleAsync(string threadId, string runId, IReadOnlyList<string> messages, IReadOnlyList<string> memoryProjectionIds, IReadOnlyList<string> sourceRefs, int tokenBudget, long policyRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        V10Guard.Required(runId, nameof(runId));
        if (tokenBudget <= 0)
        {
            throw V10Guard.Validation("intel.context_budget_invalid", "F-INTEL", "The context token budget must be positive.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var sequence = state.Sequence.TryGetValue(threadId, out var current) ? current + 1 : 1;
                state.Sequence[threadId] = sequence;
                var snapshot = new ContextSnapshotRecord(
                    $"context-{Guid.NewGuid():N}",
                    threadId,
                    runId,
                    sequence,
                    policyRevision,
                    memoryProjectionIds.ToArray(),
                    sourceRefs.ToArray(),
                    messages.ToArray(),
                    tokenBudget,
                    "assembled",
                    DateTimeOffset.UtcNow);
                state.Snapshots[snapshot.SnapshotId] = snapshot;
                return snapshot;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ContextSnapshotRecord> CompressAsync(string snapshotId, IReadOnlyList<string> messages, bool failForTest, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(snapshotId, nameof(snapshotId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var prior = await _state.ReadAsync(state => Read(state, snapshotId), ct).ConfigureAwait(false);
            if (failForTest)
            {
                throw V10Guard.Unavailable("intel.context_compression_failed", "F-INTEL", "Context compression failed; the prior snapshot remains authoritative.", ctx.TraceId, true);
            }

            return await _state.MutateAsync(state =>
            {
                var compressed = prior with
                {
                    SnapshotId = $"context-{Guid.NewGuid():N}",
                    Sequence = prior.Sequence + 1,
                    Messages = messages.ToArray(),
                    CompressionState = $"compressed:derived_from:{prior.SnapshotId}",
                    CreatedAt = DateTimeOffset.UtcNow
                };
                state.Snapshots[compressed.SnapshotId] = compressed;
                return compressed;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ContextRestoreReceipt> RestoreAsync(string checkpointId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(checkpointId, nameof(checkpointId));
        var verification = await _checkpoints.VerifyAsync(checkpointId, ctx, ct).ConfigureAwait(false);
        return verification.Valid
            ? new ContextRestoreReceipt($"context-restore-{Guid.NewGuid():N}", checkpointId, true, "verified", DateTimeOffset.UtcNow)
            : new ContextRestoreReceipt($"context-restore-{Guid.NewGuid():N}", checkpointId, false, verification.State, DateTimeOffset.UtcNow, verification.Reason);
    }

    public async Task<ContextSnapshotRecord> InspectAsync(string snapshotId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(snapshotId, nameof(snapshotId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => Read(state, snapshotId), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ContextSnapshotRecord Read(ContextStore state, string snapshotId) =>
        state.Snapshots.TryGetValue(snapshotId, out var snapshot)
            ? snapshot
            : throw V10Guard.NotFound("intel.context_not_found", "F-INTEL", "The context snapshot does not exist.");

    private sealed class ContextStore
    {
        public Dictionary<string, ContextSnapshotRecord> Snapshots { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> Sequence { get; set; } = new(StringComparer.Ordinal);
    }
}
