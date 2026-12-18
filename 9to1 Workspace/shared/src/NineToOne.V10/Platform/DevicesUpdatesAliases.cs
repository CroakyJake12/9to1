using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Permission-scoped device discovery and explicit binding. Observation never grants binding.</summary>
public sealed class DeviceRegistry : IDeviceRegistry
{
    private readonly JsonState<DeviceStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DeviceRegistry(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<DeviceStore>(rootDirectory, "platform.devices");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<IReadOnlyList<DeviceDescriptor>> DiscoverAsync(IReadOnlyList<DeviceObservation> observations, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(observations, nameof(observations));
        await RequireAsync("device.discover", new ResourceRef("discovery", "platform", "device"), ["use"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var result = new List<DeviceDescriptor>();
                foreach (var observation in observations)
                {
                    V10Guard.Required(observation.DeviceId, nameof(observation.DeviceId));
                    V10Guard.Required(observation.Kind, nameof(observation.Kind));
                    if (state.Devices.TryGetValue(observation.DeviceId, out var existing))
                    {
                        var updated = existing with
                        {
                            Kind = observation.Kind,
                            Capabilities = observation.Capabilities.ToArray(),
                            DriverBinding = observation.DriverBinding,
                            Health = observation.Health,
                            DiscoverySource = observation.DiscoverySource,
                            IdentityBinding = observation.IdentityBinding,
                            ObservedAt = now,
                            State = existing.BoundPrincipalId is not null ? DeviceState.Bound : DeviceState.Discovered
                        };
                        state.Devices[observation.DeviceId] = updated;
                        result.Add(updated);
                    }
                    else
                    {
                        var created = new DeviceDescriptor(
                            observation.DeviceId,
                            observation.Kind,
                            observation.Capabilities.ToArray(),
                            observation.DriverBinding,
                            observation.Health,
                            observation.DiscoverySource,
                            observation.IdentityBinding,
                            now,
                            DeviceState.Discovered);
                        state.Devices[created.DeviceId] = created;
                        result.Add(created);
                    }
                }

                return result;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DeviceDescriptor>> ListAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Devices.Values.OrderBy(item => item.DeviceId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DeviceDescriptor> BindAsync(string deviceId, string principalId, string purpose, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deviceId, nameof(deviceId));
        V10Guard.Required(principalId, nameof(principalId));
        V10Guard.Required(purpose, nameof(purpose));
        await RequireAsync("device.bind", new ResourceRef(deviceId, "platform", "device"), ["use"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var bound = await _state.MutateAsync(state =>
            {
                if (!state.Devices.TryGetValue(deviceId, out var device))
                {
                    throw V10Guard.NotFound("platform.device_not_found", "F-PLAT", "The device has not been discovered.");
                }

                if (device.State == DeviceState.Revoked)
                {
                    throw V10Guard.Denied("platform.device_revoked", "F-PLAT", "The device binding was revoked and must be explicitly re-authorised.", ctx.TraceId);
                }

                if (device.BoundPrincipalId is not null && device.BoundPrincipalId != principalId)
                {
                    throw V10Guard.Conflict("platform.device_bound_elsewhere", "F-PLAT", "The device is already bound to another principal.", ctx.TraceId);
                }

                var updated = device with { State = DeviceState.Bound, BoundPrincipalId = principalId, Purpose = purpose };
                state.Devices[deviceId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("device.bound", ctx, bound.DeviceId, "allowed", ct).ConfigureAwait(false);
            return bound;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DeviceDescriptor> RevokeBindingAsync(string deviceId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deviceId, nameof(deviceId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var revoked = await _state.MutateAsync(state =>
            {
                if (!state.Devices.TryGetValue(deviceId, out var device))
                {
                    throw V10Guard.NotFound("platform.device_not_found", "F-PLAT", "The device has not been discovered.");
                }

                var updated = device with { State = DeviceState.Revoked, BoundPrincipalId = null, Purpose = null };
                state.Devices[deviceId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("device.bound_revoked", ctx, deviceId, "revoked", ct).ConfigureAwait(false);
            return revoked;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DeviceDescriptor> ReportHealthAsync(string deviceId, string health, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deviceId, nameof(deviceId));
        V10Guard.Required(health, nameof(health));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Devices.TryGetValue(deviceId, out var device))
                {
                    throw V10Guard.NotFound("platform.device_not_found", "F-PLAT", "The device has not been discovered.");
                }

                var nextState = health == "offline"
                    ? DeviceState.Offline
                    : device.BoundPrincipalId is not null
                        ? DeviceState.Online
                        : device.State;
                var updated = device with { Health = health, State = nextState, ObservedAt = DateTimeOffset.UtcNow };
                state.Devices[deviceId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RequireAsync(string capability, ResourceRef target, IReadOnlyList<string> scopes, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, scopes, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("platform.permission_denied", "F-PLAT", "The principal is not authorised for this device operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string deviceId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(deviceId, "platform", "device"), "platform", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class DeviceStore
    {
        public Dictionary<string, DeviceDescriptor> Devices { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Signed, integrity-verified update staging with explicit applying and rollback state.</summary>
public sealed class UpdateService : IUpdateService
{
    private readonly JsonState<UpdateStore> _state;
    private readonly ISignatureVerifier _signatures;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UpdateService(string rootDirectory, ISignatureVerifier signatures, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<UpdateStore>(rootDirectory, "platform.updates");
        _signatures = signatures;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<UpdateRecord> StageAsync(UpdatePackage package, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(package, nameof(package));
        V10Guard.Required(package.PackageId, nameof(package.PackageId));
        V10Guard.Required(package.Version, nameof(package.Version));
        V10Guard.Required(package.Content, nameof(package.Content));
        await RequireAsync("platform.update.stage", package.PackageId, ctx, ct).ConfigureAwait(false);
        var actualHash = V10Hashing.Sha256(package.Content);
        if (!string.Equals(actualHash, package.IntegrityHash, StringComparison.OrdinalIgnoreCase))
        {
            throw V10Guard.Validation("platform.update_integrity_invalid", "F-PLAT", "The update package integrity hash does not match its content.");
        }

        var payload = $"{package.PackageId}|{package.Version}|{package.IntegrityHash}|{package.Content}";
        if (!await _signatures.VerifyAsync(payload, package.Signature, package.Source, ct).ConfigureAwait(false))
        {
            throw V10Guard.Validation("platform.update_signature_invalid", "F-PLAT", "The update package signature was not verified.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                var previous = state.Records.TryGetValue(package.PackageId, out var existing)
                    ? existing.State == "applied" ? existing.Version : existing.PreviousVersion ?? package.PreviousVersion
                    : package.PreviousVersion;
                var staged = new UpdateRecord(package.PackageId, package.Version, "staged", DateTimeOffset.UtcNow, previous, previous ?? "previous-installed");
                state.Packages[package.PackageId] = package;
                state.Records[package.PackageId] = staged;
                return staged;
            }, ct).ConfigureAwait(false);
            await AuditAsync("update.staged", ctx, package.PackageId, "staged", ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UpdateRecord> ApplyAsync(string packageId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        await RequireAsync("platform.update.apply", packageId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                if (!state.Records.TryGetValue(packageId, out var current))
                {
                    throw V10Guard.NotFound("platform.update_not_staged", "F-PLAT", "No staged update exists for this package.");
                }

                if (current.State is "applied" or "rolled_back")
                {
                    throw V10Guard.Conflict("platform.update_already_applied", "F-PLAT", "The update has already reached a final state.", ctx.TraceId);
                }

                if (current.State is not ("staged" or "verified" or "applying"))
                {
                    throw V10Guard.Conflict("platform.update_incompatible", "F-PLAT", $"The update state '{current.State}' cannot be applied.", ctx.TraceId);
                }

                var applied = current with { State = "applied", UpdatedAt = DateTimeOffset.UtcNow, Error = null };
                state.Records[packageId] = applied;
                return applied;
            }, ct).ConfigureAwait(false);
            await AuditAsync("update.applied", ctx, packageId, "applied", ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UpdateRecord> RollbackAsync(string packageId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        await RequireAsync("platform.update.rollback", packageId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                if (!state.Records.TryGetValue(packageId, out var current))
                {
                    throw V10Guard.NotFound("platform.update_not_staged", "F-PLAT", "No update record exists for this package.");
                }

                if (current.State is not ("applied" or "failed"))
                {
                    throw V10Guard.Conflict("platform.update_not_applied", "F-PLAT", "Only an applied or failed update can be rolled back.", ctx.TraceId);
                }

                if (current.PreviousVersion is null)
                {
                    throw V10Guard.Conflict("platform.rollback_unavailable", "F-PLAT", "No previous version was preserved for rollback.", ctx.TraceId);
                }

                var rolled = current with { State = "rolled_back", UpdatedAt = DateTimeOffset.UtcNow };
                state.Records[packageId] = rolled;
                return rolled;
            }, ct).ConfigureAwait(false);
            await AuditAsync("update.rolled_back", ctx, packageId, "rolled_back", ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UpdateRecord?> StateAsync(string packageId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Records.TryGetValue(packageId, out var found) ? found : null, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RequireAsync(string capability, string packageId, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, new ResourceRef(packageId, "platform", "update"), ctx.Scope, ["use"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("platform.permission_denied", "F-PLAT", "The principal is not authorised for this update operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string packageId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(packageId, "platform", "update"), "platform", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class UpdateStore
    {
        public Dictionary<string, UpdateRecord> Records { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, UpdatePackage> Packages { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Legacy names are registered as canonical aliases with stable IDs, never as extra product categories.</summary>
public sealed class MigrationAliasRegistry : IMigrationAliasRegistry
{
    private readonly JsonState<AliasStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MigrationAliasRegistry(string rootDirectory)
    {
        _state = new JsonState<AliasStore>(rootDirectory, "platform.aliases");
    }

    public async Task<MigrationAlias> RegisterAsync(string legacyIdentifier, string canonicalIdentifier, string category, bool compatibilityReader, string mappingNotes, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(legacyIdentifier, nameof(legacyIdentifier));
        V10Guard.Required(canonicalIdentifier, nameof(canonicalIdentifier));
        V10Guard.Required(category, nameof(category));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (state.Aliases.TryGetValue(legacyIdentifier, out var existing))
                {
                    if (!string.Equals(existing.CanonicalIdentifier, canonicalIdentifier, StringComparison.Ordinal))
                    {
                        throw V10Guard.Conflict("platform.alias_conflict", "F-PLAT", "The legacy identifier already maps to a different canonical identifier.", ctx.TraceId);
                    }

                    return existing;
                }

                var alias = new MigrationAlias($"alias-{Guid.NewGuid():N}", legacyIdentifier, canonicalIdentifier, category, compatibilityReader, mappingNotes, DateTimeOffset.UtcNow);
                state.Aliases[legacyIdentifier] = alias;
                return alias;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MigrationAlias?> ResolveAsync(string legacyIdentifier, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(legacyIdentifier, nameof(legacyIdentifier));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Aliases.TryGetValue(legacyIdentifier, out var found) ? found : null, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<MigrationAlias>> ListAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Aliases.Values.OrderBy(item => item.LegacyIdentifier, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class AliasStore
    {
        public Dictionary<string, MigrationAlias> Aliases { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Bound distributed execution provenance with explicit unknown-outcome reconciliation.</summary>
public sealed class DistributedExecutionService : IDistributedExecutionService
{
    private readonly JsonState<DistributedStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DistributedExecutionService(string rootDirectory)
    {
        _state = new JsonState<DistributedStore>(rootDirectory, "platform.distributed");
    }

    public async Task<DistributedExecutionRecord> DispatchAsync(string operationId, string workerIdentity, string actualLocation, string capabilityVersion, string transport, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        V10Guard.Required(workerIdentity, nameof(workerIdentity));
        V10Guard.Required(actualLocation, nameof(actualLocation));
        V10Guard.Required(capabilityVersion, nameof(capabilityVersion));
        V10Guard.Required(transport, nameof(transport));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var record = new DistributedExecutionRecord(
                    $"exec-{Guid.NewGuid():N}",
                    operationId,
                    workerIdentity,
                    actualLocation,
                    capabilityVersion,
                    transport,
                    DateTimeOffset.UtcNow,
                    "dispatched");
                state.Records[record.ExecutionId] = record;
                return record;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DistributedExecutionRecord> ReportOutcomeAsync(string executionId, string outcome, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(executionId, nameof(executionId));
        V10Guard.Required(outcome, nameof(outcome));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Records.TryGetValue(executionId, out var record))
                {
                    throw V10Guard.NotFound("platform.execution_not_found", "F-PLAT", "The distributed execution record does not exist.");
                }

                var updated = record with
                {
                    State = outcome is "confirmed" or "failed" ? outcome : "unknown",
                    Outcome = outcome,
                    ReconciledAt = outcome is "confirmed" or "failed" ? DateTimeOffset.UtcNow : null
                };
                state.Records[executionId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DistributedExecutionRecord> ReconcileAsync(string executionId, bool confirmed, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(executionId, nameof(executionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Records.TryGetValue(executionId, out var record))
                {
                    throw V10Guard.NotFound("platform.execution_not_found", "F-PLAT", "The distributed execution record does not exist.");
                }

                if (record.State is "confirmed" or "failed")
                {
                    return record;
                }

                var updated = record with
                {
                    State = confirmed ? "confirmed" : "failed",
                    Outcome = confirmed ? "confirmed" : "failed",
                    ReconciledAt = DateTimeOffset.UtcNow
                };
                state.Records[executionId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DistributedExecutionRecord>> ListAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Records.Values.OrderBy(item => item.DispatchedAt).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class DistributedStore
    {
        public Dictionary<string, DistributedExecutionRecord> Records { get; set; } = new(StringComparer.Ordinal);
    }
}
