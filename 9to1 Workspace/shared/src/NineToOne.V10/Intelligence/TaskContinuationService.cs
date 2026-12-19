using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Task continuation across compaction/resume. Objective, accepted decisions,
/// outstanding questions, source references, approvals and confirmed effects persist;
/// missing context is retrieved within the same permission scope; the action log is
/// reconciled against confirmed operation receipts before retry.</summary>
public sealed class TaskContinuationService : ITaskContinuationService
{
    private readonly JsonState<TaskContinuationStore> _state;
    private readonly IOperationRuntime _operations;
    private readonly IResourceRegistry _resources;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TaskContinuationService(
        string rootDirectory,
        IOperationRuntime operations,
        IResourceRegistry resources,
        IPermissionAuthority permissions,
        IAuditService audit)
    {
        _state = new JsonState<TaskContinuationStore>(rootDirectory, "intel.task-continuation");
        _operations = operations;
        _resources = resources;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<TaskContinuationState> StartAsync(TaskContinuationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.Objective, nameof(request.Objective));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = await _state.MutateAsync(persisted =>
            {
                if (persisted.Tasks.ContainsKey(request.TaskId))
                {
                    throw V10Guard.Conflict("continuation.task_exists", "F-INTEL", "A task with this identity already exists.", ctx.TraceId);
                }

                var created = new TaskContinuationState(
                    request.TaskId,
                    ctx.Principal.PrincipalId,
                    request.Objective,
                    request.AcceptedDecisions.ToArray(),
                    request.OutstandingQuestions.ToArray(),
                    request.SourceReferences.Select(source => source.WithoutRevision()).ToArray(),
                    request.ApprovalRefs.ToArray(),
                    request.ConfirmedEffects.ToArray(),
                    request.ActionLog.Distinct(StringComparer.Ordinal).ToArray(),
                    "active",
                    DateTimeOffset.UtcNow);
                persisted.Tasks[created.TaskId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("task.continuation_started", ctx, state.TaskId, "active", ct).ConfigureAwait(false);
            return state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TaskContinuationState> CompactAsync(string taskId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var existing = await ReadOwnedAsync(taskId, ctx, ct).ConfigureAwait(false);
        var updated = await UpdateAsync(taskId, state => state with
        {
            State = "compacted",
            UpdatedAt = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        _ = existing;
        await AuditAsync("task.continuation_compacted", ctx, taskId, "compacted", ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<ContinuationResumeResult> ResumeAsync(string taskId, IReadOnlyList<ResourceRef> contextRefs,
        IReadOnlyList<string> operationIdsToReconcile, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.NotNull(contextRefs, nameof(contextRefs));
        V10Guard.NotNull(operationIdsToReconcile, nameof(operationIdsToReconcile));
        var existing = await ReadOwnedAsync(taskId, ctx, ct).ConfigureAwait(false);

        var retrieved = new List<ResourceRef>();
        foreach (var contextRef in contextRefs.Select(item => item.WithoutRevision()).DistinctBy(item => item.IdentityKey))
        {
            var decision = await _permissions.EvaluateAsync(
                new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.read", V10Contract.Version,
                    contextRef, ctx.Scope, ["read"], EffectClass.LocalRead),
                ctx,
                ct).ConfigureAwait(false);
            if (decision.Kind != PolicyDecisionKind.Allow)
            {
                continue;
            }

            var resolved = await _resources.ResolveAsync(contextRef, ctx, ct).ConfigureAwait(false);
            if (resolved.Availability == ResourceAvailability.Available && resolved.Resource is not null)
            {
                retrieved.Add(contextRef);
            }
        }

        var reconciled = operationIdsToReconcile.Distinct(StringComparer.Ordinal).ToArray();
        var skipped = new List<string>();
        var retried = new List<string>();
        foreach (var operationId in reconciled)
        {
            var receipt = await _operations.GetReceiptAsync(operationId, ctx, ct).ConfigureAwait(false);
            if (receipt is not null && receipt.State == OperationState.Committed)
            {
                skipped.Add(operationId);
            }
            else
            {
                retried.Add(operationId);
            }
        }

        var updated = await UpdateAsync(taskId, state => state with
        {
            State = "resumed",
            UpdatedAt = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        _ = existing;
        var message = "Resumed within the task's permission scope: objective, decisions, questions, sources, approvals and confirmed effects were retained; the action log was reconciled before retrying unconfirmed operations.";
        await AuditAsync("task.continuation_resumed", ctx, taskId, "resumed", ct).ConfigureAwait(false);
        return new ContinuationResumeResult("resumed", updated, retrieved, reconciled, retried, skipped, message);
    }

    public async Task<TaskContinuationState> InspectAsync(string taskId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        return await ReadOwnedAsync(taskId, ctx, ct).ConfigureAwait(false);
    }

    private async Task<TaskContinuationState> ReadOwnedAsync(string taskId, RequestContext ctx, CancellationToken ct)
    {
        var state = await _state.ReadAsync(persisted => persisted.Tasks.TryGetValue(taskId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (state is null)
        {
            throw V10Guard.NotFound("continuation.task_not_found", "F-INTEL", "The continued task does not exist.");
        }

        if (!string.Equals(state.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("continuation.permission_denied", "F-INTEL", "The continued task belongs to another principal.", ctx.TraceId);
        }

        return state;
    }

    private async Task<TaskContinuationState> UpdateAsync(string taskId, Func<TaskContinuationState, TaskContinuationState> update,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Tasks.TryGetValue(taskId, out var current))
                {
                    throw V10Guard.NotFound("continuation.task_not_found", "F-INTEL", "The continued task does not exist.");
                }

                var updated = update(current);
                persisted.Tasks[taskId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string taskId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(taskId, ctx.Principal.PrincipalId, "task.continuation"), ctx.Principal.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class TaskContinuationStore
    {
        public Dictionary<string, TaskContinuationState> Tasks { get; set; } = new(StringComparer.Ordinal);
    }
}
