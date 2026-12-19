using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>External effect ledger: send, purchase, publish, execute, grant and delete keep
/// their action identity and confirmed receipt. Uncertain acknowledgements remain uncertain
/// with a reconciliation path. Retrying, reopening, branching or editing a message never
/// repeats a confirmed effect solely because the interface was reconstructed.</summary>
public sealed class ExternalEffectService : IExternalEffectService
{
    private static readonly string[] EffectKinds = ["send", "purchase", "publish", "execute", "grant", "delete"];
    private static readonly string[] ReenterReasons = ["reconstructed-interface", "retry", "reopened", "branch", "edited-message"];

    private readonly JsonState<ExternalEffectStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ExternalEffectService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<ExternalEffectStore>(rootDirectory, "info.external-effects");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<ExternalEffect> BeginAsync(ExternalEffectRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.OperationId, nameof(request.OperationId));
        V10Guard.Required(request.ActionId, nameof(request.ActionId));
        V10Guard.Required(request.ActionVersion, nameof(request.ActionVersion));
        V10Guard.Required(request.ArgumentsDigest, nameof(request.ArgumentsDigest));
        if (!EffectKinds.Contains(request.EffectKind, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("effect.kind_invalid", "F-INFO", "An external effect kind must be send, purchase, publish, execute, grant or delete.");
        }

        var target = request.Target.WithoutRevision();
        await RequireAsync("resource.write", target, ["write"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var effect = await _state.MutateAsync(state =>
            {
                if (state.Effects.TryGetValue(request.OperationId, out var existing))
                {
                    return existing;
                }

                var created = new ExternalEffect(
                    request.OperationId,
                    request.ActionId,
                    request.ActionVersion,
                    target,
                    request.ArgumentsDigest,
                    request.EffectKind,
                    "pending",
                    null,
                    null,
                    [],
                    DateTimeOffset.UtcNow);
                state.Effects[created.OperationId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("external.effect_begun", ctx, effect.Target, effect.State, ct).ConfigureAwait(false);
            return effect;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExternalEffect> ConfirmAsync(string operationId, string receiptId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        V10Guard.Required(receiptId, nameof(receiptId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var confirmed = await _state.MutateAsync(state =>
            {
                if (!state.Effects.TryGetValue(operationId, out var effect))
                {
                    throw V10Guard.NotFound("effect.not_found", "F-INFO", "The external effect does not exist.");
                }

                if (effect.State == "confirmed")
                {
                    return effect;
                }

                if (effect.State == "uncertain" && !string.Equals(effect.ConfirmedReceiptId, receiptId, StringComparison.Ordinal))
                {
                    throw V10Guard.Conflict("effect.confirmation_mismatch", "F-INFO",
                        "An uncertain external effect must be reconciled against the owner's confirmed receipt before confirmation.", ctx.TraceId);
                }

                var next = effect with
                {
                    State = "confirmed",
                    ConfirmedReceiptId = receiptId,
                    ConfirmedAt = DateTimeOffset.UtcNow
                };
                state.Effects[operationId] = next;
                return next;
            }, ct).ConfigureAwait(false);
            await AuditAsync("external.effect_confirmed", ctx, confirmed.Target, confirmed.State, ct).ConfigureAwait(false);
            return confirmed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExternalEffectOutcome> RecordUncertainAsync(string operationId, string detail,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        V10Guard.Required(detail, nameof(detail));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var effect = await _state.MutateAsync(state =>
            {
                if (!state.Effects.TryGetValue(operationId, out var found))
                {
                    throw V10Guard.NotFound("effect.not_found", "F-INFO", "The external effect does not exist.");
                }

                if (found.State == "confirmed")
                {
                    return found;
                }

                var next = found with
                {
                    State = "uncertain",
                    UncertaintyDetail = detail,
                    ReconciliationSteps =
                    [
                        "Check the owner's confirmed receipt before any retry.",
                        "Reconcile the operation identity with the external service.",
                        "Do not repeat a confirmed effect solely because the interface was reconstructed."
                    ]
                };
                state.Effects[operationId] = next;
                return next;
            }, ct).ConfigureAwait(false);
            await AuditAsync("external.effect_uncertain", ctx, effect.Target, effect.State, ct).ConfigureAwait(false);
            var outcome = effect.State == "confirmed" ? "confirmed" : "uncertain";
            return new ExternalEffectOutcome(outcome, effect, Repeated: false,
                ReconciliationSteps: effect.ReconciliationSteps);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExternalEffectOutcome> ReenterAsync(string operationId, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        if (!ReenterReasons.Contains(reason, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("effect.reenter_reason_invalid", "F-INFO",
                "Re-entering an effect must be for a reconstructed interface, retry, reopened, branch or edited message.");
        }

        var effect = await InspectAsync(operationId, ctx, ct).ConfigureAwait(false);
        var outcome = effect.State switch
        {
            "confirmed" => "confirmed",
            "uncertain" => "uncertain",
            _ => "pending"
        };
        if (effect.State != "confirmed")
        {
            await AuditAsync("external.effect_reentered", ctx, effect.Target, outcome, ct).ConfigureAwait(false);
        }

        return new ExternalEffectOutcome(outcome, effect, Repeated: false,
            ReconciliationSteps: effect.State == "uncertain" ? effect.ReconciliationSteps : null);
    }

    public async Task<ExternalEffect> ReconcileAsync(string operationId, bool confirmed, string? receiptId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        if (confirmed && string.IsNullOrWhiteSpace(receiptId))
        {
            throw V10Guard.Validation("effect.reconcile_receipt_required", "F-INFO",
                "Reconciling an external effect as confirmed requires the owner's confirmed receipt identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var effect = await _state.MutateAsync(state =>
            {
                if (!state.Effects.TryGetValue(operationId, out var found))
                {
                    throw V10Guard.NotFound("effect.not_found", "F-INFO", "The external effect does not exist.");
                }

                if (found.State == "confirmed")
                {
                    return found;
                }

                var next = confirmed
                    ? found with
                    {
                        State = "confirmed",
                        ConfirmedReceiptId = receiptId,
                        ConfirmedAt = DateTimeOffset.UtcNow,
                        ReconciliationSteps = []
                    }
                    : found with
                    {
                        State = "pending",
                        UncertaintyDetail = null,
                        ReconciliationSteps = []
                    };
                state.Effects[operationId] = next;
                return next;
            }, ct).ConfigureAwait(false);
            await AuditAsync("external.effect_reconciled", ctx, effect.Target, effect.State, ct).ConfigureAwait(false);
            return effect;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExternalEffect> InspectAsync(string operationId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        return await _state.ReadAsync(state => state.Effects.TryGetValue(operationId, out var effect)
            ? effect
            : throw V10Guard.NotFound("effect.not_found", "F-INFO", "The external effect does not exist."), ct).ConfigureAwait(false);
    }

    private async Task RequireAsync(string capability, ResourceRef target, IReadOnlyList<string> scopes,
        RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, scopes, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this external effect.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ExternalEffectStore
    {
        public Dictionary<string, ExternalEffect> Effects { get; set; } = new(StringComparer.Ordinal);
    }
}
