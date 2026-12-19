using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Composes the effective permission from the Guardian decision and every
/// authoritative constraint layer. Layers may only narrow the granted scopes; model
/// instructions, attachments, Skills, Controls and tool results are recorded as advisory
/// and can never widen the effective decision.</summary>
public sealed class EffectivePermissionService : IEffectivePermissionService
{
    private static readonly string[] LayerKinds =
    [
        "platform", "device", "account-policy", "app-grant", "source-access",
        "conversation-scope", "resource-scope", "delegated-scope", "provider-capability"
    ];

    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;

    public EffectivePermissionService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _ = rootDirectory;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<EffectivePermissionDecision> EvaluateAsync(EffectivePermissionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.CapabilityId, nameof(request.CapabilityId));
        if (request.RequiredScopes.Count == 0)
        {
            throw V10Guard.Validation("permission.required_scopes_required", "F-TRUST", "An effective permission request must identify its required scopes.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in request.Constraints)
        {
            if (!LayerKinds.Contains(layer.Kind, StringComparer.Ordinal))
            {
                throw V10Guard.Validation("permission.layer_invalid", "F-TRUST", $"Unknown permission constraint layer '{layer.Kind}'.");
            }

            if (!seen.Add(layer.Kind))
            {
                throw V10Guard.Validation("permission.layer_duplicate", "F-TRUST", $"Permission constraint layer '{layer.Kind}' appears more than once.");
            }

            if (layer.AllowedScopes.Count == 0)
            {
                throw V10Guard.Validation("permission.layer_scopes_required", "F-TRUST", $"Permission constraint layer '{layer.Kind}' must declare its allowed scopes.");
            }
        }

        var missing = LayerKinds.Where(kind => !seen.Contains(kind)).ToArray();
        if (missing.Length > 0)
        {
            throw V10Guard.Validation("permission.layer_missing", "F-TRUST",
                "The effective permission request is missing constraint layers: " + string.Join(", ", missing) + ".");
        }

        var target = request.Target.WithoutRevision();
        var required = request.RequiredScopes.Distinct(StringComparer.Ordinal).ToArray();
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, request.CapabilityId, V10Contract.Version,
                target, ctx.Scope, required, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        var snapshot = await _permissions.DescribeEffectiveAsync(
            ctx.Principal, request.CapabilityId, target, ctx, ct).ConfigureAwait(false);
        var scopes = snapshot.EffectiveScopes.Distinct(StringComparer.Ordinal).ToList();
        var allowedBy = new List<string>();
        var deniedBy = new List<string>();
        foreach (var layer in request.Constraints)
        {
            var allowedScopes = layer.AllowedScopes.ToHashSet(StringComparer.Ordinal);
            scopes = scopes.Where(allowedScopes.Contains).ToList();
            if (required.All(layer.AllowedScopes.Contains))
            {
                allowedBy.Add(layer.Kind);
            }
            else
            {
                deniedBy.Add(layer.Kind);
            }
        }

        var allowed = decision.Kind == PolicyDecisionKind.Allow && deniedBy.Count == 0;
        var reasonCode = decision.Kind != PolicyDecisionKind.Allow
            ? decision.ReasonCode
            : deniedBy.Count > 0
                ? "layer_denied:" + deniedBy[0]
                : "allowed";
        var message = decision.Kind != PolicyDecisionKind.Allow
            ? "The Guardian decision denies the action; advisory inputs and permissive layers cannot widen it."
            : deniedBy.Count > 0
                ? $"The {deniedBy[0]} constraint layer restricts the required scope; advisory inputs cannot widen it."
                : "All authoritative constraint layers allow the required scope within the Guardian decision.";
        var result = new EffectivePermissionDecision(
            allowed,
            allowed ? "Allow" : "Deny",
            reasonCode,
            target,
            request.CapabilityId,
            required,
            scopes,
            allowedBy,
            deniedBy,
            (request.AdvisoryClaims ?? []).Distinct(StringComparer.Ordinal).ToArray(),
            message,
            DateTimeOffset.UtcNow);
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId,
                "permission.effective_evaluated", target, target.Owner, ctx.Scope, result.Decision, null, null,
                new Dictionary<string, string>
                {
                    ["capability_id"] = request.CapabilityId,
                    ["reason_code"] = result.ReasonCode,
                    ["required_scopes"] = string.Join(",", required)
                }),
            ctx,
            ct).ConfigureAwait(false);
        return result;
    }
}
