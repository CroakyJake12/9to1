using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>User direction over an agent task. The objective can be inspected, the
/// user can pause/resume/redirect/stop and must review significant effects before
/// the permission boundary is crossed. Clear instructions remain attached across
/// Control changes, and selecting a Control never creates an account grant.</summary>
public sealed class UserDirectionService : IUserDirectionService
{
    private static readonly string[] Controls = ["Interactive", "Autonomous", "Plan", "No Assumptions"];
    private static readonly string[] Actions = ["pause", "resume", "redirect", "stop"];

    private readonly JsonState<UserDirectionStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UserDirectionService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<UserDirectionStore>(rootDirectory, "intel.user-direction");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<UserDirectionState> StartAsync(UserDirectionStartRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ThreadId, nameof(request.ThreadId));
        V10Guard.Required(request.Objective, nameof(request.Objective));
        ValidateControl(request.Control);
        await RequireAsync("thread.create", request.ThreadId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = await _state.MutateAsync(persisted =>
            {
                var created = new UserDirectionState(
                    request.ThreadId,
                    ctx.Principal.PrincipalId,
                    request.Objective,
                    request.Instructions.Distinct(StringComparer.Ordinal).ToArray(),
                    request.Control,
                    "running",
                    [],
                    null,
                    CreatedAccountGrant: false,
                    DateTimeOffset.UtcNow);
                persisted.Directions[request.ThreadId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("direction.started", ctx, request.ThreadId, state.AgentState, ct).ConfigureAwait(false);
            return state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UserDirectionState> InspectAsync(string threadId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        return await _state.ReadAsync(persisted =>
        {
            if (!persisted.Directions.TryGetValue(threadId, out var state))
            {
                throw V10Guard.NotFound("direction.not_found", "F-INTEL", "The directed task does not exist.");
            }

            if (!string.Equals(state.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            {
                throw V10Guard.Denied("direction.permission_denied", "F-INTEL", "The directed task belongs to another principal.", ctx.TraceId);
            }

            return state;
        }, ct).ConfigureAwait(false);
    }

    public async Task<UserDirectionState> ChangeControlAsync(string threadId, string control, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        V10Guard.Required(control, nameof(control));
        ValidateControl(control);
        var existing = await InspectAsync(threadId, ctx, ct).ConfigureAwait(false);
        await RequireAsync("thread.manage", threadId, ctx, ct).ConfigureAwait(false);
        var updated = await UpdateAsync(threadId, state => state with
        {
            Control = control,
            CreatedAccountGrant = false,
            At = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        _ = existing;
        await AuditAsync("direction.control_changed", ctx, threadId, control, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<UserDirectionState> InterveneAsync(string threadId, UserInterventionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        V10Guard.NotNull(request, nameof(request));
        if (!Actions.Contains(request.Action, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("direction.action_invalid", "F-INTEL", "A user intervention must be pause, resume, redirect or stop.");
        }

        if (request.Action == "redirect" && string.IsNullOrWhiteSpace(request.Instruction))
        {
            throw V10Guard.Validation("direction.instruction_required", "F-INTEL", "A redirect intervention requires the clear instruction to attach.");
        }

        _ = await InspectAsync(threadId, ctx, ct).ConfigureAwait(false);
        await RequireAsync("thread.manage", threadId, ctx, ct).ConfigureAwait(false);
        var updated = await UpdateAsync(threadId, state =>
        {
            var agentState = request.Action switch
            {
                "pause" => "paused",
                "resume" => "running",
                "stop" => "stopped",
                _ => state.AgentState
            };
            var instructions = request.Action == "redirect"
                ? state.Instructions.Append(request.Instruction!.Trim()).Distinct(StringComparer.Ordinal).ToArray()
                : state.Instructions;
            return state with
            {
                AgentState = agentState,
                Instructions = instructions,
                At = DateTimeOffset.UtcNow
            };
        }, ct).ConfigureAwait(false);
        await AuditAsync("direction.intervened", ctx, threadId, request.Action, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<UserDirectionState> RequestReviewAsync(string threadId, SignificantEffectReviewRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.EffectId, nameof(request.EffectId));
        V10Guard.Required(request.Description, nameof(request.Description));
        V10Guard.Required(request.PermissionBoundary, nameof(request.PermissionBoundary));
        _ = await InspectAsync(threadId, ctx, ct).ConfigureAwait(false);
        await RequireAsync("thread.manage", threadId, ctx, ct).ConfigureAwait(false);
        var updated = await UpdateAsync(threadId, state =>
        {
            if (state.PendingReviews.Any(item => item.EffectId == request.EffectId))
            {
                return state;
            }

            var review = new SignificantEffectReview(request.EffectId, request.Description, request.PermissionBoundary,
                "pending-review", null, DateTimeOffset.UtcNow);
            return state with
            {
                AgentState = "waiting-approval",
                PendingReviews = [.. state.PendingReviews, review],
                At = DateTimeOffset.UtcNow
            };
        }, ct).ConfigureAwait(false);
        await AuditAsync("direction.effect_review_requested", ctx, threadId, "waiting-approval", ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<UserDirectionState> DecideReviewAsync(string threadId, string effectId, bool approve,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        V10Guard.Required(effectId, nameof(effectId));
        _ = await InspectAsync(threadId, ctx, ct).ConfigureAwait(false);
        await RequireAsync("thread.manage", threadId, ctx, ct).ConfigureAwait(false);
        var updated = await UpdateAsync(threadId, state =>
        {
            var review = state.PendingReviews.FirstOrDefault(item => item.EffectId == effectId);
            if (review is null)
            {
                throw V10Guard.NotFound("direction.review_not_found", "F-INTEL", "The pending significant-effect review does not exist.");
            }

            var decision = approve ? "approved" : "denied";
            var pending = state.PendingReviews.Where(item => item.EffectId != effectId).ToArray();
            var agentState = pending.Length > 0 ? "waiting-approval" : approve ? "running" : "paused";
            return state with
            {
                PendingReviews = pending,
                LastReviewDecision = decision,
                AgentState = agentState,
                At = DateTimeOffset.UtcNow
            };
        }, ct).ConfigureAwait(false);
        await AuditAsync("direction.effect_review_decided", ctx, threadId, updated.LastReviewDecision ?? "decided", ct).ConfigureAwait(false);
        return updated;
    }

    private async Task<UserDirectionState> UpdateAsync(string threadId, Func<UserDirectionState, UserDirectionState> update,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Directions.TryGetValue(threadId, out var state))
                {
                    throw V10Guard.NotFound("direction.not_found", "F-INTEL", "The directed task does not exist.");
                }

                var updated = update(state);
                persisted.Directions[threadId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void ValidateControl(string control)
    {
        if (!Controls.Contains(control, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("direction.control_invalid", "F-INTEL",
                "A user direction Control must be Interactive, Autonomous, Plan or No Assumptions.");
        }
    }

    private async Task RequireAsync(string capability, string threadId, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version,
                new ResourceRef(threadId, ctx.Principal.PrincipalId, "thread"), ctx.Scope, ["use"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INTEL", "The principal is not authorised for this user-direction operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string threadId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(threadId, ctx.Principal.PrincipalId, "thread"), ctx.Principal.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class UserDirectionStore
    {
        public Dictionary<string, UserDirectionState> Directions { get; set; } = new(StringComparer.Ordinal);
    }
}
