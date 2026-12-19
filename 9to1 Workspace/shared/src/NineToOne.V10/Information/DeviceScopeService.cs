using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Device pairing and explicit account scope. Pairing retains an authenticated device
/// identity, trust record and declared capabilities only; personal and organisation scopes stay
/// separate; a paired or reachable device never automatically exposes files, memory, models or
/// desktop controls without an explicit matching scope grant.</summary>
public sealed class DeviceScopeService : IDeviceScopeService
{
    private static readonly string[] Domains = ["files", "memory", "models", "desktop"];
    private static readonly string[] ScopeKinds = ["personal", "organisation"];

    private readonly JsonState<DeviceScopeStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DeviceScopeService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<DeviceScopeStore>(rootDirectory, "info.device-scopes");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<DeviceTrustRecord> PairAsync(DevicePairingRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.DeviceId, nameof(request.DeviceId));
        V10Guard.Required(request.Kind, nameof(request.Kind));
        V10Guard.Required(request.DisplayName, nameof(request.DisplayName));
        V10Guard.NotNull(request.Capabilities, nameof(request.Capabilities));
        await RequireAsync("device.bind", new ResourceRef(request.DeviceId, "platform", "device"), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var paired = await _state.MutateAsync(state =>
            {
                if (state.Devices.TryGetValue(request.DeviceId, out var existing))
                {
                    if (existing.BoundPrincipalId is not null &&
                        !string.Equals(existing.BoundPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                    {
                        throw V10Guard.Conflict("device.bound_elsewhere", "F-INFO", "The device is already paired to another principal.", ctx.TraceId);
                    }

                    if (existing.TrustState == "revoked")
                    {
                        throw V10Guard.Conflict("device.revoked", "F-INFO", "The device trust record was revoked and must be explicitly re-authorised.", ctx.TraceId);
                    }

                    var refreshed = existing with
                    {
                        Kind = request.Kind,
                        DisplayName = request.DisplayName,
                        DeclaredCapabilities = request.Capabilities.Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                        BoundPrincipalId = ctx.Principal.PrincipalId
                    };
                    state.Devices[request.DeviceId] = refreshed;
                    return refreshed;
                }

                var now = DateTimeOffset.UtcNow;
                var created = new DeviceTrustRecord(
                    request.DeviceId,
                    request.Kind,
                    request.DisplayName,
                    "trusted",
                    ctx.Principal.PrincipalId,
                    request.Capabilities.Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                    [],
                    now);
                state.Devices[request.DeviceId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("device.paired", ctx, new ResourceRef(paired.DeviceId, "platform", "device"), paired.TrustState, ct).ConfigureAwait(false);
            return paired;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DeviceTrustRecord> InspectAsync(string deviceId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deviceId, nameof(deviceId));
        var device = await _state.ReadAsync(state => state.Devices.TryGetValue(deviceId, out var found)
            ? found
            : throw V10Guard.NotFound("device.not_found", "F-INFO", "The device trust record does not exist."), ct).ConfigureAwait(false);
        if (device.BoundPrincipalId is not null &&
            !string.Equals(device.BoundPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("device.permission_denied", "F-INFO", "The device belongs to another principal.", ctx.TraceId);
        }

        return device;
    }

    public async Task<DeviceScopeGrant> GrantScopeAsync(DeviceScopeGrantRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.DeviceId, nameof(request.DeviceId));
        V10Guard.Required(request.ResourceOwner, nameof(request.ResourceOwner));
        if (!Domains.Contains(request.Domain, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("device.domain_invalid", "F-INFO", "The device scope domain must be files, memory, models or desktop.");
        }

        if (!ScopeKinds.Contains(request.ScopeKind, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("device.scope_kind_invalid", "F-INFO", "The device scope kind must be personal or organisation.");
        }

        if (request.Capabilities.Count == 0)
        {
            throw V10Guard.Validation("device.capabilities_required", "F-INFO", "A device scope grant requires at least one explicit capability.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var grant = await _state.MutateAsync(state =>
            {
                if (!state.Devices.TryGetValue(request.DeviceId, out var device))
                {
                    throw V10Guard.NotFound("device.not_found", "F-INFO", "The device trust record does not exist.");
                }

                if (device.TrustState != "trusted" ||
                    !string.Equals(device.BoundPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("device.permission_denied", "F-INFO", "Only the paired principal can grant device scope on a trusted device.", ctx.TraceId);
                }

                if (string.Equals(request.ScopeKind, "personal", StringComparison.Ordinal))
                {
                    if (!string.Equals(request.ResourceOwner, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                    {
                        throw V10Guard.Validation("device.personal_owner_mismatch", "F-INFO", "Personal device scope must point at the paired principal's personal resources.");
                    }
                }
                else if (string.Equals(request.ResourceOwner, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Validation("device.organisation_owner_mismatch", "F-INFO", "Organisation device scope must point at an organisation resource owner, not the personal principal.");
                }

                var capabilities = request.Capabilities.Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray();
                foreach (var capability in capabilities)
                {
                    if (!capability.StartsWith(request.Domain + ".", StringComparison.Ordinal) ||
                        !device.DeclaredCapabilities.Contains(capability, StringComparer.Ordinal))
                    {
                        throw V10Guard.Validation("device.capability_not_declared", "F-INFO", "The device scope capability is not declared for this domain.");
                    }
                }

                var existing = device.Grants.FirstOrDefault(item =>
                    item.Domain == request.Domain &&
                    item.ScopeKind == request.ScopeKind &&
                    item.ResourceOwner == request.ResourceOwner &&
                    item.State == "active");
                var now = DateTimeOffset.UtcNow;
                DeviceScopeGrant updated;
                if (existing is not null)
                {
                    updated = existing with
                    {
                        Capabilities = existing.Capabilities.Union(capabilities, StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray()
                    };
                }
                else
                {
                    updated = new DeviceScopeGrant(
                        $"device-scope-{Guid.NewGuid():N}",
                        request.DeviceId,
                        request.Domain,
                        request.ScopeKind,
                        request.ResourceOwner,
                        capabilities,
                        "active",
                        now);
                }

                var grants = device.Grants.Where(item => item.ScopeId != updated.ScopeId).Append(updated).OrderBy(item => item.ScopeId, StringComparer.Ordinal).ToArray();
                state.Devices[device.DeviceId] = device with { Grants = grants };
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("device.scope_granted", ctx, new ResourceRef(grant.ScopeId, "info", "device_scope"), "active", ct).ConfigureAwait(false);
            return grant;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DeviceAccessDecision> AuthorizeAsync(DeviceAccessRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.DeviceId, nameof(request.DeviceId));
        V10Guard.Required(request.Domain, nameof(request.Domain));
        V10Guard.Required(request.ScopeKind, nameof(request.ScopeKind));
        V10Guard.Required(request.ResourceOwner, nameof(request.ResourceOwner));
        V10Guard.Required(request.Capability, nameof(request.Capability));
        var device = await _state.ReadAsync(state => state.Devices.TryGetValue(request.DeviceId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (device is null)
        {
            return new DeviceAccessDecision(false, "device_unknown", Message: "The device is not available.");
        }

        if (device.TrustState != "trusted" ||
            !string.Equals(device.BoundPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            return new DeviceAccessDecision(false, "device_untrusted", Message: "The device is not authorised for this principal.");
        }

        if (request.ScopeKind == "personal" &&
            !string.Equals(request.ResourceOwner, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            return new DeviceAccessDecision(false, "scope_separated", Message: "Personal device access cannot reach organisation or other-owner resources.");
        }

        if (request.ScopeKind == "organisation" &&
            string.Equals(request.ResourceOwner, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            return new DeviceAccessDecision(false, "scope_separated", Message: "Organisation device access cannot reach personal resources.");
        }

        var grant = device.Grants.FirstOrDefault(item =>
            item.State == "active" &&
            item.Domain == request.Domain &&
            item.ScopeKind == request.ScopeKind &&
            item.ResourceOwner == request.ResourceOwner &&
            item.Capabilities.Contains(request.Capability, StringComparer.Ordinal));
        if (grant is null)
        {
            return new DeviceAccessDecision(false, "not_exposed", Message: "The device has not been granted access to this capability.");
        }

        if (!device.DeclaredCapabilities.Contains(request.Capability, StringComparer.Ordinal))
        {
            return new DeviceAccessDecision(false, "capability_not_declared", Message: "The device did not declare this capability.");
        }

        return new DeviceAccessDecision(true, "explicit_scope_grant", grant.ScopeId);
    }

    public async Task<DeviceTrustRecord> RevokeAsync(string deviceId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deviceId, nameof(deviceId));
        V10Guard.Required(reason, nameof(reason));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var revoked = await _state.MutateAsync(state =>
            {
                if (!state.Devices.TryGetValue(deviceId, out var device))
                {
                    throw V10Guard.NotFound("device.not_found", "F-INFO", "The device trust record does not exist.");
                }

                if (device.BoundPrincipalId is not null &&
                    !string.Equals(device.BoundPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("device.permission_denied", "F-INFO", "The device belongs to another principal.", ctx.TraceId);
                }

                var updated = device with
                {
                    TrustState = "revoked",
                    RevokedAt = DateTimeOffset.UtcNow,
                    RevocationReason = reason,
                    Grants = device.Grants.Select(item => item with { State = "revoked" }).ToArray()
                };
                state.Devices[deviceId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("device.trust_revoked", ctx, new ResourceRef(deviceId, "platform", "device"), "revoked", ct).ConfigureAwait(false);
            return revoked;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RequireAsync(string capability, ResourceRef resource, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, resource, ctx.Scope, ["use"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this device operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class DeviceScopeStore
    {
        public Dictionary<string, DeviceTrustRecord> Devices { get; set; } = new(StringComparer.Ordinal);
    }
}
