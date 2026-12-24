using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>
/// One canonical operation identity, permission/approval gate, idempotency boundary and receipt for
/// UI commands, AI actions, automation calls and MIP/MCP tool invocations.
/// </summary>
public sealed class OperationRuntime : IOperationRuntime
{
    private readonly JsonState<OperationRuntimeState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IActionAuthorisationService? _actionAuthorisation;
    private ActionAuthorisationPolicy? _actionAuthorisationPolicy;

    public void ConfigureActionAuthorisation(IActionAuthorisationService service,
        ActionAuthorisationPolicy policy)
    {
        V10Guard.NotNull(service, nameof(service));
        V10Guard.NotNull(policy, nameof(policy));
        _actionAuthorisation = service;
        _actionAuthorisationPolicy = policy;
    }

    public OperationRuntime(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<OperationRuntimeState>(rootDirectory, "trust.operations");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<OperationDispatchResult> ExecuteAsync(
        OperationEnvelope operation,
        string? input,
        IOperationHandler handler,
        RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(operation, nameof(operation));
        V10Guard.NotNull(handler, nameof(handler));
        V10Guard.Required(operation.OperationId, nameof(operation.OperationId));
        V10Guard.Required(operation.CapabilityId, nameof(operation.CapabilityId));
        V10Guard.Required(operation.IdempotencyKey, nameof(operation.IdempotencyKey));
        V10Guard.NotNull(operation.Target, nameof(operation.Target));
        if (!string.Equals(operation.Actor.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            return await DeniedResult(operation, ctx, "trust.permission_denied", "The operation actor does not match the authenticated caller.", ct);
        }

        var replay = await _state.ReadAsync(
            state => state.ByKey.TryGetValue(operation.IdempotencyKey, out var existing) ? existing : null,
            ct).ConfigureAwait(false);
        if (replay is not null)
        {
            return new OperationDispatchResult(replay, true, null, null);
        }

        if (operation.EffectClass == EffectClass.Prohibited)
        {
            return await DeniedResult(operation, ctx, "trust.permission_denied", "The request declares a prohibited effect class.", ct);
        }

        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(
                operation.Actor,
                ctx.SessionId,
                operation.CapabilityId,
                operation.CapabilityVersion,
                operation.Target,
                operation.Scope,
                ["use"],
                operation.EffectClass,
                operation.ParametersHash,
                operation.ApprovalRef,
                operation.Purpose,
                operation.Risk,
                operation.ExpectedRevision),
            ctx,
            ct).ConfigureAwait(false);

        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            var code = decision.Kind == PolicyDecisionKind.ReviewRequired ? "trust.approval_required" : "trust.permission_denied";
            return await DeniedResult(operation, ctx, code, $"Guardian did not allow the operation ({decision.ReasonCode}).", ct);
        }

        // Every canonical operation dispatch passes the independent action authorisation
        // boundary before approval consumption or handler execution. Missing reviewer/policy
        // fails closed for consequential operations.
        if (_actionAuthorisation is null || _actionAuthorisationPolicy is null)
        {
            return await DeniedResult(operation, ctx, "action_authorisation.unavailable",
                "The independent action authorisation boundary is unavailable; failing closed.", ct);
        }

        var proposed = BuildReviewedAction(operation);
        var actionReview = await _actionAuthorisation.ReviewAsync(
            new ActionReviewRequest(proposed, _actionAuthorisationPolicy), ctx, ct).ConfigureAwait(false);
        if (actionReview.Decision != "ALLOW")
        {
            var code = actionReview.Decision == "ASK"
                ? "action_authorisation.approval_required" : "action_authorisation.denied";
            return await DeniedResult(operation, ctx, code,
                $"Independent action review refused the operation ({actionReview.Policy}): {actionReview.Justification}", ct);
        }

        AuditReceipt? consumedAudit = null;
        if (operation.ApprovalRef is not null)
        {
            var validation = await _permissions.ValidateApprovalAsync(operation.ApprovalRef, operation, ctx, ct).ConfigureAwait(false);
            if (!validation.Valid)
            {
                return await DeniedResult(operation, ctx, "trust.approval_invalid_or_stale", $"The exact approval is not valid ({validation.Reason}).", ct);
            }

            await _permissions.ConsumeApprovalAsync(operation.ApprovalRef, operation.OperationId, ctx, ct).ConfigureAwait(false);
        }

        OperationReceipt receipt;
        string? resultReference = null;
        string? data = null;
        try
        {
            var handlerResult = await handler.ExecuteAsync(operation, input, ctx, ct).ConfigureAwait(false);
            resultReference = handlerResult.ResultReference;
            data = handlerResult.Data;
            receipt = await CompleteAsync(operation, OperationState.Committed, null, resultReference, data, ctx, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            receipt = await CompleteAsync(operation, OperationState.Cancelled, ErrorFor("trust.cancelled", ErrorCategory.Cancelled, "The operation was cancelled before confirmation.", ctx), null, null, ctx, ct).ConfigureAwait(false);
        }
        catch (V10Exception exception)
        {
            var state = IsExternal(operation.EffectClass) ? OperationState.Unknown : OperationState.Failed;
            receipt = await CompleteAsync(operation, state, ErrorEnvelope.From(exception, ctx.TraceId ?? "local"), null, null, ctx, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            var state = IsExternal(operation.EffectClass) ? OperationState.Unknown : OperationState.Failed;
            receipt = await CompleteAsync(operation, state, ErrorFor("operation.internal_failure", ErrorCategory.Internal, "The operation failed before a confirmed result was available.", ctx), null, null, ctx, ct).ConfigureAwait(false);
        }

        _ = consumedAudit;
        return new OperationDispatchResult(receipt, false, resultReference, data);
    }

    public async Task<OperationReceipt?> GetReceiptAsync(string operationIdOrIdempotencyKey, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationIdOrIdempotencyKey, nameof(operationIdOrIdempotencyKey));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (state.ByKey.TryGetValue(operationIdOrIdempotencyKey, out var byKey))
                {
                    return byKey;
                }

                return state.Receipts.LastOrDefault(receipt => string.Equals(receipt.OperationId, operationIdOrIdempotencyKey, StringComparison.Ordinal));
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<OperationReceipt>> ListReceiptsAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Receipts.ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<OperationReceipt> CompleteAsync(
        OperationEnvelope operation,
        OperationState state,
        ErrorEnvelope? error,
        string? resultReference,
        string? data,
        RequestContext ctx,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var draft = await _state.MutateAsync(persisted =>
            {
                var receipt = new OperationReceipt(
                    $"operation-{Guid.NewGuid():N}",
                    operation.OperationId,
                    state,
                    operation.Target.Owner,
                    operation.EffectClass,
                    operation.IdempotencyKey,
                    DateTimeOffset.UtcNow,
                    null,
                    null,
                    error,
                    IsExternal(operation.EffectClass) && state == OperationState.Unknown ? "unknown" : null,
                    operation.ApprovalRef);
                persisted.Receipts.Add(receipt);
                persisted.ByKey[operation.IdempotencyKey] = receipt;
                return receipt;
            }, ct).ConfigureAwait(false);

            var audit = await _audit.AppendAsync(
                new AuditEvent(
                    $"aud-{Guid.NewGuid():N}",
                    DateTimeOffset.UtcNow,
                    operation.Actor,
                    ctx.SessionId,
                    $"operation.{state.ToString().ToLowerInvariant()}",
                    operation.Target,
                    operation.Target.Owner,
                    operation.Scope,
                    state.ToString().ToLowerInvariant(),
                    null,
                    draft.ReceiptId,
                    new Dictionary<string, string>
                    {
                        ["operation_id"] = operation.OperationId,
                        ["capability_id"] = operation.CapabilityId,
                        ["effect_class"] = operation.EffectClass.ToString(),
                        ["approval_ref"] = operation.ApprovalRef ?? ""
                    }),
                ctx,
                ct).ConfigureAwait(false);

            var final = draft with { Audit = audit };
            await _state.MutateAsync(persisted =>
            {
                var index = persisted.Receipts.FindIndex(item => item.ReceiptId == final.ReceiptId);
                if (index >= 0)
                {
                    persisted.Receipts[index] = final;
                }

                persisted.ByKey[operation.IdempotencyKey] = final;
                return true;
            }, ct).ConfigureAwait(false);
            return final;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ProposedAgentAction BuildReviewedAction(OperationEnvelope operation)
    {
        var capability = operation.CapabilityId.ToLowerInvariant();
        var purpose = (operation.Purpose ?? string.Empty).ToLowerInvariant();
        var targetType = operation.Target.Type.ToLowerInvariant();
        var combined = $"{capability} {purpose} {targetType}";
        var category = combined.Contains("blitz") || combined.Contains("freefall")
            ? "application.automation"
            : combined.Contains("dulche")
                ? "ai.tool"
                : combined.Contains("automation")
                    ? "automation.background"
                    : combined.Contains("terminal") || combined.Contains("shell")
                        ? "shell.command"
                        : combined.Contains("mcp")
                            ? "mcp.tool"
                            : combined.Contains("subagent")
                                ? "subagent.delegation"
                                : combined.Contains("browser")
                                    ? "browser"
                                    : $"operation.{operation.EffectClass.ToString().ToLowerInvariant()}";
        var resource = $"resource:{operation.Target.Owner}:{operation.Target.Type}:{operation.Target.ResourceId}";
        return new ProposedAgentAction(
            $"{operation.OperationId}:runtime-review",
            operation.Actor.PrincipalId,
            operation.Purpose ?? operation.CapabilityId,
            category,
            $"{operation.CapabilityId} {operation.Purpose ?? string.Empty}".Trim(),
            CommandText: null,
            WorkingDirectory: null,
            AffectedResources: [resource],
            Effect: operation.EffectClass.ToString(),
            Reversible: operation.EffectClass is not (EffectClass.ExternalIrreversible or EffectClass.Prohibited),
            RequiresPrivilege: false,
            TreatsSecurityBoundaryAsObstacle: false,
            ToolName: operation.CapabilityId,
            ContentHash: operation.ParametersHash,
            ContentSnippet: null,
            ParentActionId: null,
            DelegatedFromAgentId: null,
            ApprovalRef: null,
            Description: null,
            Pathway: null);
    }

    private async Task<OperationDispatchResult> DeniedResult(OperationEnvelope operation, RequestContext ctx, string code, string message, CancellationToken ct)
    {
        var receipt = await CompleteAsync(operation, OperationState.Denied, ErrorFor(code, ErrorCategory.Permission, message, ctx), null, null, ctx, ct).ConfigureAwait(false);
        return new OperationDispatchResult(receipt, false, null, null);
    }

    private static bool IsExternal(EffectClass effectClass) =>
        effectClass is EffectClass.ExternalReversible or EffectClass.ExternalIrreversible;

    private static ErrorEnvelope ErrorFor(string code, ErrorCategory category, string message, RequestContext ctx) =>
        new(code, category, message, false, "F-TRUST", [new Remedy("retry", "Review permission or approval and retry the operation.")], ctx.TraceId ?? "local");

    private sealed class OperationRuntimeState
    {
        public List<OperationReceipt> Receipts { get; set; } = [];
        public Dictionary<string, OperationReceipt> ByKey { get; set; } = new(StringComparer.Ordinal);
    }
}
