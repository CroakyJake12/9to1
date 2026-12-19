using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Separate permission controls over Guardian authority. Document View/Edit/Suggest,
/// AI Read-only/Take actions, conversation preference, sandbox level and service-account
/// scope stay distinct. The compact permission surface reports the effective decision and
/// direct sandbox choices; a denied policy remains visible even when a preferred local
/// setting is more permissive.</summary>
public sealed class PermissionControlService : IPermissionControlService
{
    private static readonly string[] DocumentModes = ["View", "Edit", "Suggest"];
    private static readonly string[] AiModes = ["Read-only", "Take actions"];
    private static readonly string[] ConversationPreferences = ["Ask", "Allow"];
    private static readonly string[] SandboxLevels = ["isolated", "local-write", "network"];
    private static readonly string[] ServiceAccountScopes = ["personal", "organisation"];

    private readonly JsonState<PermissionControlStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PermissionControlService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<PermissionControlStore>(rootDirectory, "trust.permission-controls");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<PermissionControlState> EvaluateAsync(PermissionControlRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        Validate(request.DocumentMode, DocumentModes);
        Validate(request.AiMode, AiModes);
        Validate(request.ConversationPreference, ConversationPreferences);
        Validate(request.SandboxLevel, SandboxLevels);
        Validate(request.ServiceAccountScope, ServiceAccountScopes);
        var target = request.Target.WithoutRevision();
        var editing = string.Equals(request.DocumentMode, "Edit", StringComparison.Ordinal);
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, editing ? "resource.write" : "resource.read",
                V10Contract.Version, target, ctx.Scope, editing ? ["write"] : ["read"],
                editing ? EffectClass.LocalWrite : EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        var effective = decision.Kind switch
        {
            PolicyDecisionKind.Allow => "Allow",
            PolicyDecisionKind.Deny => "Deny",
            PolicyDecisionKind.ReviewRequired => "ReviewRequired",
            _ => "Unknown"
        };
        var preferredMorePermissive = !string.Equals(request.AiMode, "Read-only", StringComparison.Ordinal) ||
            string.Equals(request.ConversationPreference, "Allow", StringComparison.Ordinal) ||
            string.Equals(request.SandboxLevel, "network", StringComparison.Ordinal);
        var state = new PermissionControlState(
            target,
            request.DocumentMode,
            request.AiMode,
            request.ConversationPreference,
            request.SandboxLevel,
            request.ServiceAccountScope,
            effective,
            decision.ReasonCode,
            DeniedPolicyVisible: decision.Kind != PolicyDecisionKind.Allow,
            PreferredLocalSettingMorePermissive: preferredMorePermissive,
            SandboxChoices: SandboxLevels,
            DistinctControls:
            [
                $"Document:{request.DocumentMode}",
                $"AI:{request.AiMode}",
                $"Conversation:{request.ConversationPreference}",
                $"Sandbox:{request.SandboxLevel}",
                $"ServiceAccount:{request.ServiceAccountScope}"
            ],
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                persisted.Evaluations[Key(ctx.Principal.PrincipalId, target)] = state;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId,
                "permission.controls_evaluated", target, target.Owner, ctx.Scope, effective, null, null,
                new Dictionary<string, string>
                {
                    ["document_mode"] = request.DocumentMode,
                    ["ai_mode"] = request.AiMode,
                    ["conversation_preference"] = request.ConversationPreference,
                    ["sandbox_level"] = request.SandboxLevel,
                    ["service_account_scope"] = request.ServiceAccountScope
                }),
            ctx,
            ct).ConfigureAwait(false);
        return state;
    }

    public async Task<PermissionControlState?> InspectAsync(ResourceRef target, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(target, nameof(target));
        var canonical = target.WithoutRevision();
        return await _state.ReadAsync(state => state.Evaluations.TryGetValue(Key(ctx.Principal.PrincipalId, canonical), out var found)
            ? found : null, ct).ConfigureAwait(false);
    }

    private static void Validate(string value, IReadOnlyList<string> allowed)
    {
        if (!allowed.Contains(value, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("permission.control_invalid", "F-TRUST",
                "The permission control must be one of: " + string.Join(", ", allowed) + ".");
        }
    }

    private static string Key(string principalId, ResourceRef target) => principalId + "|" + target.IdentityKey;

    private sealed class PermissionControlStore
    {
        public Dictionary<string, PermissionControlState> Evaluations { get; set; } = new(StringComparer.Ordinal);
    }
}
