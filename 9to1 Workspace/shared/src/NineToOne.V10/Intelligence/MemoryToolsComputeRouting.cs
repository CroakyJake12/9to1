using System.Text.Json;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>GMP typed memory with Public/Private/Secret compartments, governed writes and permission-first retrieval.</summary>
public sealed class MemoryService : IMemoryService
{
    private readonly JsonState<MemoryState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MemoryService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<MemoryState>(rootDirectory, "intel.memory");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<MemoryTypeDescriptor> RegisterTypeAsync(MemoryTypeDescriptor descriptor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(descriptor, nameof(descriptor));
        V10Guard.Required(descriptor.TypeName, nameof(descriptor.TypeName));
        V10Guard.Required(descriptor.SchemaVersion, nameof(descriptor.SchemaVersion));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                state.Types[descriptor.TypeName] = descriptor;
                return descriptor;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemoryRecord> WriteAsync(MemoryRecordInput input, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.Required(input.TypeName, nameof(input.TypeName));
        V10Guard.Required(input.Content, nameof(input.Content));
        await RequireAsync("memory.write", new ResourceRef("new", "F-INTEL", "memory.record"), ["write"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Types.TryGetValue(input.TypeName, out var type))
                {
                    throw V10Guard.Validation("intel.memory.type_unregistered", "F-INTEL", "The typed memory dictionary entry is not governed/registered.");
                }

                var classification = Classify(input.Compartment);
                var parents = input.DerivedFrom ?? [];
                foreach (var parentId in parents)
                {
                    if (!state.Records.TryGetValue(parentId, out var parent) || parent.Deleted)
                    {
                        throw V10Guard.Validation("intel.memory.parent_missing", "F-INTEL", "A derived memory record references an unavailable parent.");
                    }

                    classification = Strictest(classification, parent.Classification);
                }

                var compartment = classification switch { Classification.Secret => MemoryCompartment.Secret, Classification.OrganisationConfidential => MemoryCompartment.Private, Classification.Public => MemoryCompartment.Public, _ => MemoryCompartment.Private };
                var now = DateTimeOffset.UtcNow;
                var record = new MemoryRecord(
                    $"memory-{Guid.NewGuid():N}",
                    input.TypeName,
                    type.SchemaVersion,
                    compartment,
                    classification,
                    input.Content,
                    parents.ToArray(),
                    input.ScopeKey ?? ctx.Scope.WorkspaceId,
                    input.Retention ?? type.RetentionPolicy,
                    input.Provenance ?? ctx.TraceId,
                    input.OwnerPrincipalId ?? ctx.Principal.PrincipalId,
                    now,
                    now,
                    "1",
                    false,
                    1);
                state.Records[record.RecordId] = record;
                state.History[record.RecordId] = [new MemoryHistoryEntry("1", record.Content, now, ctx.Principal.PrincipalId)];
                return record;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemoryProjection> ReadAsync(string recordId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recordId, nameof(recordId));
        var record = await _state.ReadAsync(state => state.Records.TryGetValue(recordId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (record is null || record.Deleted)
        {
            throw V10Guard.NotFound("intel.memory_denied", "F-INTEL", "The memory record is not available.");
        }

        var allowed = await RecordAllowedAsync(record, ctx, "read", ct).ConfigureAwait(false);
        if (!allowed)
        {
            throw V10Guard.Denied("intel.memory_denied", "F-INTEL", "The memory record is not available to this principal.", ctx.TraceId);
        }

        return new MemoryProjection(record.RecordId, record.TypeName, record.Classification, record.Content, record.Provenance, record.Revision, record.UpdatedAt);
    }

    public async Task<MemorySearchReceipt> SearchAsync(MemorySearchRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var records = await _state.ReadAsync(state => state.Records.Values.Where(record => !record.Deleted && (request.TypeName is null || record.TypeName == request.TypeName)).ToArray(), ct).ConfigureAwait(false);
        var allowedCompartments = request.Compartments ?? (request.IncludeSecret ? [MemoryCompartment.Public, MemoryCompartment.Private, MemoryCompartment.Secret] : [MemoryCompartment.Public, MemoryCompartment.Private]);
        var terms = string.IsNullOrWhiteSpace(request.Query)
            ? []
            : request.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(term => term.ToLowerInvariant()).ToArray();
        var admitted = 0;
        var scored = new List<(MemoryRecord Record, double Score)>();
        foreach (var record in records)
        {
            if (!allowedCompartments.Contains(record.Compartment))
            {
                continue;
            }

            if (!await RecordAllowedAsync(record, ctx, "search", ct, request.Purpose).ConfigureAwait(false))
            {
                continue;
            }

            admitted++;
            var content = record.Content.ToLowerInvariant();
            if (terms.Length == 0)
            {
                scored.Add((record, 0));
                continue;
            }

            var score = terms.Sum(term => content.Contains(term, StringComparison.Ordinal) ? 1 : 0);
            if (score > 0)
            {
                scored.Add((record, score));
            }
        }

        var limit = Math.Clamp(request.Limit, 1, 200);
        var projections = scored
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Record.RecordId, StringComparer.Ordinal)
            .Take(limit)
            .Select(item => new MemoryProjection(item.Record.RecordId, item.Record.TypeName, item.Record.Classification, item.Record.Content, item.Record.Provenance, item.Record.Revision, item.Record.UpdatedAt))
            .ToArray();
        return new MemorySearchReceipt(projections, admitted, DateTimeOffset.UtcNow);
    }

    public async Task<MemoryRecord> CorrectAsync(string recordId, string expectedRevision, string content, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recordId, nameof(recordId));
        V10Guard.Required(expectedRevision, nameof(expectedRevision));
        V10Guard.Required(content, nameof(content));
        await RequireAsync("memory.write", new ResourceRef(recordId, "F-INTEL", "memory.record"), ["write"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Records.TryGetValue(recordId, out var record) || record.Deleted)
                {
                    throw V10Guard.NotFound("intel.memory_denied", "F-INTEL", "The memory record is not available.");
                }

                if (record.Revision != expectedRevision)
                {
                    throw V10Guard.Conflict("intel.memory_conflict", "F-INTEL", "The memory record changed before correction.", ctx.TraceId);
                }

                var revision = (int.Parse(record.Revision, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var now = DateTimeOffset.UtcNow;
                var updated = record with { Content = content, Revision = revision, UpdatedAt = now, RevisionCount = record.RevisionCount + 1 };
                state.Records[recordId] = updated;
                if (!state.History.TryGetValue(recordId, out var history))
                {
                    history = [];
                    state.History[recordId] = history;
                }

                history.Add(new MemoryHistoryEntry(revision, content, now, ctx.Principal.PrincipalId));
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemoryRecord> DeleteAsync(string recordId, string expectedRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recordId, nameof(recordId));
        V10Guard.Required(expectedRevision, nameof(expectedRevision));
        await RequireAsync("memory.delete", new ResourceRef(recordId, "F-INTEL", "memory.record"), ["delete"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Records.TryGetValue(recordId, out var record))
                {
                    throw V10Guard.NotFound("intel.memory_denied", "F-INTEL", "The memory record is not available.");
                }

                if (record.Revision != expectedRevision)
                {
                    throw V10Guard.Conflict("intel.memory_conflict", "F-INTEL", "The memory record changed before deletion.", ctx.TraceId);
                }

                var deleted = record with { Deleted = true, Revision = (int.Parse(record.Revision, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), UpdatedAt = DateTimeOffset.UtcNow };
                state.Records[recordId] = deleted;
                return deleted;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RevocationReceipt> RevokeAccessAsync(string subjectPrincipalId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(subjectPrincipalId, nameof(subjectPrincipalId));
        V10Guard.Required(reason, nameof(reason));
        var receipt = await _permissions.RevokeAccessAsync(subjectPrincipalId, new ResourceRef("*", "F-INTEL", "memory.record"), reason, ctx, ct).ConfigureAwait(false);
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, "memory.revoked", new ResourceRef(subjectPrincipalId, "F-INTEL", "memory.access"), "F-INTEL", ctx.Scope, "revoked", null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
        return receipt;
    }

    public Task<IReadOnlyList<MemoryProjection>> ListAsync(RequestContext ctx, CancellationToken ct = default) =>
        ListCoreAsync(ctx, null, null, ct);

    public Task<IReadOnlyList<MemoryProjection>> ListOwnedAsync(string typeName, string scopeKey, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.Required(typeName, nameof(typeName));
        V10Guard.Required(scopeKey, nameof(scopeKey));
        return ListCoreAsync(ctx, typeName, scopeKey, ct);
    }

    private async Task<IReadOnlyList<MemoryProjection>> ListCoreAsync(RequestContext ctx, string? typeName, string? scopeKey, CancellationToken ct)
    {
        V10Guard.EnsureContext(ctx, ct);
        var records = await _state.ReadAsync(state => state.Records.Values.Where(record =>
            !record.Deleted && record.Compartment != MemoryCompartment.Secret &&
            (typeName is null || record.TypeName == typeName && record.ScopeKey == scopeKey &&
                record.OwnerPrincipalId == ctx.Principal.PrincipalId)).ToArray(), ct).ConfigureAwait(false);
        var result = new List<MemoryProjection>();
        foreach (var record in records)
        {
            if (await RecordAllowedAsync(record, ctx, "search", ct).ConfigureAwait(false))
            {
                result.Add(new MemoryProjection(record.RecordId, record.TypeName, record.Classification, record.Content, record.Provenance, record.Revision, record.UpdatedAt));
            }
        }

        return result;
    }

    private async Task<bool> RecordAllowedAsync(MemoryRecord record, RequestContext ctx, string scope, CancellationToken ct, string? purpose = null)
    {
        var target = new ResourceRef(record.RecordId, "F-INTEL", "memory.record").WithRevision(record.Revision);
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "memory.read", V10Contract.Version, target, ctx.Scope, [scope], EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            return false;
        }

        if (record.Compartment == MemoryCompartment.Secret)
        {
            if (string.IsNullOrWhiteSpace(purpose ?? ctx.Scope.Purpose))
            {
                return false;
            }

            var secretDecision = await _permissions.EvaluateAsync(
                new AuthorizationRequest(ctx.Principal, ctx.SessionId, "memory.secret.read", V10Contract.Version, target, ctx.Scope, ["secret"], EffectClass.LocalRead),
                ctx,
                ct).ConfigureAwait(false);
            return secretDecision.Kind == PolicyDecisionKind.Allow;
        }

        return true;
    }

    private async Task RequireAsync(string capability, ResourceRef target, IReadOnlyList<string> scopes, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, scopes, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("intel.memory_denied", "F-INTEL", "The principal is not authorised for this memory operation.", ctx.TraceId);
        }
    }

    private static Classification Classify(MemoryCompartment compartment) => compartment switch
    {
        MemoryCompartment.Secret => Classification.Secret,
        MemoryCompartment.Public => Classification.Public,
        _ => Classification.Private
    };

    private static Classification Strictest(Classification left, Classification right)
    {
        static int Rank(Classification classification) => classification switch
        {
            Classification.Public => 0,
            Classification.Private => 1,
            Classification.OrganisationConfidential => 2,
            Classification.Secret => 3,
            _ => 3
        };
        return Rank(right) > Rank(left) ? right : left;
    }

    private sealed class MemoryState
    {
        public Dictionary<string, MemoryTypeDescriptor> Types { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, MemoryRecord> Records { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<MemoryHistoryEntry>> History { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed record MemoryHistoryEntry(string Revision, string Content, DateTimeOffset At, string Actor);
}

/// <summary>MIP capability registry: one handler per operation identity, discovery is authorised and invocation is fenced.</summary>
public sealed class ToolRegistry : IToolRegistry
{
    private readonly JsonState<ToolState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IOperationRuntime _operations;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, IToolHandler> _handlers = new(StringComparer.Ordinal);

    public ToolRegistry(string rootDirectory, IPermissionAuthority permissions, IOperationRuntime operations)
    {
        _state = new JsonState<ToolState>(rootDirectory, "intel.tools");
        _permissions = permissions;
        _operations = operations;
    }

    public async Task<CapabilityDescriptor> RegisterToolAsync(CapabilityDescriptor descriptor, IToolHandler handler, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(descriptor, nameof(descriptor));
        V10Guard.NotNull(handler, nameof(handler));
        V10Guard.Required(descriptor.CapabilityId, nameof(descriptor.CapabilityId));
        V10Guard.Required(descriptor.Version, nameof(descriptor.Version));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stored = await _state.MutateAsync(state =>
            {
                if (state.Tools.ContainsKey(descriptor.CapabilityId))
                {
                    throw V10Guard.Conflict("intel.tool_duplicate", "F-INTEL", "A tool capability with this identity is already registered with an owning handler.", ctx.TraceId);
                }

                if (descriptor.Effects.Count == 0 || descriptor.RequiredScopes.Count == 0)
                {
                    throw V10Guard.Validation("intel.tool_contract_incomplete", "F-INTEL", "A tool capability must declare effects and required scopes.");
                }

                state.Tools[descriptor.CapabilityId] = descriptor;
                return descriptor;
            }, ct).ConfigureAwait(false);
            _handlers[descriptor.CapabilityId] = handler;
            return stored;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CapabilityDescriptor>> DiscoverAsync(string query, ResourceRef? target, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var tools = await _state.ReadAsync(state => state.Tools.Values.ToArray(), ct).ConfigureAwait(false);
        var result = new List<CapabilityDescriptor>();
        foreach (var tool in tools)
        {
            if (!string.IsNullOrWhiteSpace(query) &&
                !tool.CapabilityId.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !tool.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var decision = await _permissions.EvaluateAsync(
                new AuthorizationRequest(ctx.Principal, ctx.SessionId, "tool.discover", V10Contract.Version, target ?? new ResourceRef(tool.CapabilityId, "MIP", "capability"), ctx.Scope, ["use"], EffectClass.LocalRead),
                ctx,
                ct).ConfigureAwait(false);
            if (decision.Kind == PolicyDecisionKind.Allow)
            {
                result.Add(tool);
            }
        }

        return result;
    }

    public async Task<OperationDispatchResult> InvokeAsync(OperationEnvelope operation, string argsJson, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(operation, nameof(operation));
        V10Guard.Required(argsJson, nameof(argsJson));
        var tools = await _state.ReadAsync(state => state.Tools.Values.ToArray(), ct).ConfigureAwait(false);
        var tool = tools.FirstOrDefault(item => string.Equals(item.CapabilityId, operation.CapabilityId, StringComparison.Ordinal));
        if (tool is null)
        {
            throw V10Guard.NotFound("intel.capability_unsupported", "F-INTEL", "The requested tool capability is not registered.");
        }

        if (!string.Equals(tool.Version, operation.CapabilityVersion, StringComparison.Ordinal))
        {
            throw V10Guard.Unsupported("intel.capability_unsupported", "F-INTEL", "The requested capability version is not registered.");
        }

        try
        {
            using var _ = JsonDocument.Parse(argsJson);
        }
        catch (JsonException)
        {
            throw V10Guard.Validation("intel.tool_arguments_invalid", "F-INTEL", "Tool arguments must be valid JSON; no call was dispatched.");
        }

        if (!_handlers.TryGetValue(tool.CapabilityId, out var handler))
        {
            throw V10Guard.Unavailable("intel.tool_unavailable", "F-INTEL", "The owning tool handler is not available in this runtime.", ctx.TraceId);
        }

        return await _operations.ExecuteAsync(operation, argsJson, new ToolOperationHandler(handler), ctx, ct).ConfigureAwait(false);
    }

    private sealed class ToolOperationHandler : IOperationHandler
    {
        private readonly IToolHandler _handler;

        public ToolOperationHandler(IToolHandler handler) => _handler = handler;

        public async Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input, RequestContext ctx, CancellationToken ct)
        {
            var result = await _handler.InvokeAsync(input ?? "{}", operation, ctx, ct).ConfigureAwait(false);
            return new OperationDispatchResult(new OperationReceipt("pending", operation.OperationId, OperationState.Committed, operation.Target.Owner, operation.EffectClass, operation.IdempotencyKey, DateTimeOffset.UtcNow), false, null, result);
        }
    }

    private sealed class ToolState
    {
        public Dictionary<string, CapabilityDescriptor> Tools { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Shared Compute capacity admission with foreground fencing and owner accounting.</summary>
public sealed class ComputeService : IComputeService
{
    private readonly JsonState<ComputeState> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ComputeService(string rootDirectory)
    {
        _state = new JsonState<ComputeState>(rootDirectory, "intel.compute");
    }

    public async Task SetCapacityAsync(long totalUnits, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (totalUnits <= 0)
        {
            throw V10Guard.Validation("intel.compute_capacity_invalid", "F-INTEL", "Shared Compute capacity must be positive.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state => { state.TotalUnits = totalUnits; return true; }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetForegroundDemandAsync(bool active, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state => { state.ForegroundDemand = active; return true; }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ComputeAdmissionDecision> SubmitAsync(ManagedWorkloadRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.OwnerPrincipalId, nameof(request.OwnerPrincipalId));
        V10Guard.Required(request.WorkloadClass, nameof(request.WorkloadClass));
        if (request.Units <= 0)
        {
            throw V10Guard.Validation("intel.compute_units_invalid", "F-INTEL", "A managed workload request must ask for positive units.");
        }

        if (request.Kind is not ("cpu" or "gpu" or "memory" or "accelerator"))
        {
            throw V10Guard.Validation("intel.compute_kind_invalid", "F-INTEL", "The managed workload kind is not eligible for Shared Compute admission.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var active = state.Leases.Values.Where(lease => lease.State == "active").Sum(lease => lease.Kind == request.Kind ? lease.Units : 0);
                if (request.Background && state.ForegroundDemand)
                {
                    return new ComputeAdmissionDecision(false, "fenced_for_foreground", null, 0, "Foreground demand fences background capacity.", "intel.foreground_fence");
                }

                if (active + request.Units > state.TotalUnits)
                {
                    return new ComputeAdmissionDecision(false, "queued", null, 1, "The admitted capacity is currently leased.", "intel.capacity_unavailable");
                }

                var lease = new ComputeLease(
                    $"compute-lease-{Guid.NewGuid():N}",
                    request.OwnerPrincipalId,
                    request.WorkloadClass,
                    request.Kind,
                    request.Units,
                    "active",
                    DateTimeOffset.UtcNow);
                state.Leases[lease.LeaseId] = lease;
                return new ComputeAdmissionDecision(true, "admitted", lease.LeaseId, 0, "Capacity admitted and leased.");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ComputeLease> LeaseStatusAsync(string leaseId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Leases.TryGetValue(leaseId, out var lease) ? lease : throw V10Guard.NotFound("intel.compute_lease_not_found", "F-INTEL", "The compute lease does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ComputeLease> ReleaseAsync(string leaseId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Leases.TryGetValue(leaseId, out var lease))
                {
                    throw V10Guard.NotFound("intel.compute_lease_not_found", "F-INTEL", "The compute lease does not exist.");
                }

                var released = lease with { State = "released", ReleasedAt = DateTimeOffset.UtcNow, ReleaseReason = reason };
                state.Leases[leaseId] = released;
                return released;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ComputeCapacitySnapshot> ObserveAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var leased = state.Leases.Values.Where(lease => lease.State == "active").Sum(lease => lease.Units);
                return new ComputeCapacitySnapshot(state.TotalUnits, leased, Math.Max(0, state.TotalUnits - leased), state.ForegroundDemand, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ComputeLease>> ListLeasesAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Leases.Values.OrderBy(lease => lease.AdmittedAt).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class ComputeState
    {
        public long TotalUnits { get; set; } = 100;
        public bool ForegroundDemand { get; set; }
        public Dictionary<string, ComputeLease> Leases { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Versioned, evidence-backed Fluid optimisation profiles. Advisory only; identity changes invalidate.</summary>
public sealed class FluidProfileService : IFluidProfileService
{
    private readonly JsonState<FluidStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FluidProfileService(string rootDirectory)
    {
        _state = new JsonState<FluidStore>(rootDirectory, "intel.fluid");
    }

    public async Task<FluidProfile> DefineAsync(string modelKey, string adapterKey, string tokenizerKey, string engineId, string operatorSet, string driverKey, string hardwareKey, string resourcePolicyKey, string measurementsJson, string advisorySummary, string evidenceKind, string evidenceRef, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(modelKey, nameof(modelKey));
        V10Guard.Required(engineId, nameof(engineId));
        V10Guard.Required(measurementsJson, nameof(measurementsJson));
        V10Guard.Required(evidenceRef, nameof(evidenceRef));
        if (evidenceKind is not ("measured" or "estimate" or "experimental"))
        {
            throw V10Guard.Validation("intel.fluid_evidence_kind", "F-INTEL", "Fluid evidence must be labelled measured, estimate or experimental.");
        }

        var identity = new FluidIdentity(modelKey, adapterKey, tokenizerKey, engineId, operatorSet, driverKey, hardwareKey, resourcePolicyKey);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var version = state.Profiles.Values.Where(profile => profile.Identity == identity && !profile.Invalidated).Select(profile => profile.Version).DefaultIfEmpty(0).Max() + 1;
                var profile = new FluidProfile($"fluid-{Guid.NewGuid():N}", version, identity, evidenceRef, evidenceKind, measurementsJson, advisorySummary, DateTimeOffset.UtcNow, false);
                state.Profiles[profile.ProfileId] = profile;
                return profile;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<FluidProfile> InvalidateAsync(string profileId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(profileId, nameof(profileId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Profiles.TryGetValue(profileId, out var profile))
                {
                    throw V10Guard.NotFound("intel.fluid_profile_not_found", "F-INTEL", "The Fluid profile does not exist.");
                }

                var invalidated = profile with { Invalidated = true, AdvisorySummary = $"{profile.AdvisorySummary} [invalidated: {reason}]" };
                state.Profiles[profileId] = invalidated;
                return invalidated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<FluidProfile?> ResolveAsync(FluidIdentity identity, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(identity, nameof(identity));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Profiles.Values
                    .Where(profile => !profile.Invalidated && profile.Identity == identity)
                    .OrderByDescending(profile => profile.Version)
                    .FirstOrDefault(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<FluidProfile>> ListAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Profiles.Values.OrderBy(profile => profile.ProfileId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class FluidStore
    {
        public Dictionary<string, FluidProfile> Profiles { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Deterministic route planning: qualified specialist (Basalt/Colossus), compatible Strata fallback, then dense Lightning.</summary>
public sealed class InferenceRoutePlanner : IInferenceRoutePlanner
{
    private readonly JsonState<RouteStore> _state;
    private readonly IFluidProfileService _fluid;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public InferenceRoutePlanner(string rootDirectory, IFluidProfileService fluid)
    {
        _state = new JsonState<RouteStore>(rootDirectory, "intel.routes");
        _fluid = fluid;
    }

    public async Task<RoutePlan> PlanAsync(RouteRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ThreadId, nameof(request.ThreadId));
        V10Guard.Required(request.WorkloadClass, nameof(request.WorkloadClass));
        if (request.RequiredCapabilities.Count == 0)
        {
            throw V10Guard.Validation("intel.route_capabilities_required", "F-INTEL", "A route request must declare the workload capabilities.");
        }

        var exclusions = new List<RouteExclusion>();
        var eligible = new List<EngineQualification>();
        foreach (var candidate in request.EngineCandidates)
        {
            if (!candidate.Qualified)
            {
                exclusions.Add(new RouteExclusion(candidate.EngineId, "no qualification evidence for the exact model, adapter and runtime"));
                continue;
            }

            if (!string.Equals(candidate.WorkloadClass, request.WorkloadClass, StringComparison.Ordinal))
            {
                exclusions.Add(new RouteExclusion(candidate.EngineId, "workload class mismatch"));
                continue;
            }

            if (request.RequiredCapabilities.Any(capability => !candidate.Capabilities.Contains(capability, StringComparer.Ordinal)))
            {
                exclusions.Add(new RouteExclusion(candidate.EngineId, "required capability not qualified"));
                continue;
            }

            if (request.PreferredEngineId is not null && candidate.EngineId != request.PreferredEngineId && candidate.Kind is not InferenceRouteKind.Lightning)
            {
                exclusions.Add(new RouteExclusion(candidate.EngineId, "explicit preferred engine selected"));
                continue;
            }

            eligible.Add(candidate);
        }

        var specialists = eligible
            .Where(candidate => candidate.Kind is InferenceRouteKind.Basalt or InferenceRouteKind.Colossus)
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.EngineId, StringComparer.Ordinal)
            .ToList();
        EngineQualification? selected = null;
        var fallbackEngaged = false;
        string? fallbackReason = null;
        if (specialists.Count > 0)
        {
            selected = specialists[0];
            foreach (var other in specialists.Skip(1))
            {
                exclusions.Add(new RouteExclusion(other.EngineId, "lower qualification score than the selected specialist"));
            }
        }
        else if (request.ExplicitNoFallback)
        {
            throw V10Guard.Unsupported("intel.no_fallback", "F-INTEL", "No qualified specialist is available and explicit no-fallback forbids changing route.", ctx.TraceId);
        }
        else if (request.AllowFallback)
        {
            selected = eligible
                .Where(candidate => candidate.Kind == InferenceRouteKind.Strata)
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.EngineId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (selected is not null)
            {
                fallbackEngaged = true;
                fallbackReason = "no qualified Basalt or Colossus peer is available; compatible Strata fallback selected";
            }
        }

        if (selected is null && request.AllowDense)
        {
            selected = eligible
                .Where(candidate => candidate.Kind == InferenceRouteKind.Lightning)
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.EngineId, StringComparer.Ordinal)
                .FirstOrDefault();
        }

        if (selected is null)
        {
            throw V10Guard.Unsupported("intel.capability_unsupported", "F-INTEL", "No qualified engine route satisfies the request under the declared fallback policy.", ctx.TraceId);
        }

        var fluidSummary = "Fluid advice is advisory and did not select capacity or change the route.";
        if (request.FluidAdviceProfileId is not null)
        {
            var profiles = await _fluid.ListAsync(ctx, ct).ConfigureAwait(false);
            var profile = profiles.FirstOrDefault(item => item.ProfileId == request.FluidAdviceProfileId);
            fluidSummary = profile is null
                ? "Referenced Fluid profile is unavailable; no advice was applied."
                : profile.Invalidated
                    ? "Referenced Fluid profile is invalidated; no advice was applied."
                    : $"{profile.EvidenceKind}: {profile.AdvisorySummary}";
        }

        var key = V10Hashing.Digest(new { request.ThreadId, request.WorkloadClass, selected.EngineId, selected.Kind, selected.ModelKey, fallbackEngaged, request.RequiredCapabilities });
        var plan = new RoutePlan(
            $"route-{Guid.NewGuid():N}",
            request.ThreadId,
            request.WorkloadClass,
            selected.EngineId,
            selected.Kind,
            selected.ModelKey,
            selected.AdapterKey,
            fallbackEngaged,
            fallbackReason,
            exclusions,
            selected.EvidenceRef,
            request.FluidAdviceProfileId,
            fluidSummary,
            DateTimeOffset.UtcNow,
            key);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state => { state.Plans[plan.PlanId] = plan; return true; }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return plan;
    }

    public async Task<RoutePlan> GetAsync(string planId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(planId, nameof(planId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Plans.TryGetValue(planId, out var plan) ? plan : throw V10Guard.NotFound("intel.route_not_found", "F-INTEL", "The route plan does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class RouteStore
    {
        public Dictionary<string, RoutePlan> Plans { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Observed model residency kept separate from durable Assistant logical availability.</summary>
public sealed class ModelResidencyService : IModelResidencyService
{
    private readonly JsonState<ResidencyStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ModelResidencyService(string rootDirectory)
    {
        _state = new JsonState<ResidencyStore>(rootDirectory, "intel.residency");
    }

    public async Task<ModelResidencyRecord> ReportAsync(ModelResidencyObservation observation, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(observation, nameof(observation));
        V10Guard.Required(observation.ModelKey, nameof(observation.ModelKey));
        V10Guard.Required(observation.EngineId, nameof(observation.EngineId));
        V10Guard.Required(observation.Workload, nameof(observation.Workload));
        if (observation.Source is not ("engine" or "shared-compute"))
        {
            throw V10Guard.Validation("intel.residency_observation_source", "F-INTEL", "Residency must be observed from the engine or Shared Compute, never inferred from selection.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var record = new ModelResidencyRecord(observation.ModelKey, observation.EngineId, observation.Workload, observation.State, observation.Source, observation.ObservedAt);
                state.Records[$"{observation.ModelKey}|{observation.Workload}"] = record;
                return record;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ModelResidencyRecord> GetAsync(string modelKey, string workload, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(modelKey, nameof(modelKey));
        V10Guard.Required(workload, nameof(workload));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Records.TryGetValue($"{modelKey}|{workload}", out var record) ? record : throw V10Guard.NotFound("intel.model_not_ready", "F-INTEL", "No residency observation exists for this model and workload."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> IsReadyAsync(string modelKey, string workload, RequestContext ctx, CancellationToken ct = default)
    {
        var record = await GetAsync(modelKey, workload, ctx, ct).ConfigureAwait(false);
        return record.State is ResidencyState.Loaded or ResidencyState.Serving;
    }

    public async Task<IReadOnlyList<ModelResidencyRecord>> ListAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Records.Values.OrderBy(record => record.ModelKey, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class ResidencyStore
    {
        public Dictionary<string, ModelResidencyRecord> Records { get; set; } = new(StringComparer.Ordinal);
    }
}

public sealed class AssistantAvailabilityService : IAssistantAvailabilityService
{
    private readonly JsonState<AvailabilityStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AssistantAvailabilityService(string rootDirectory)
    {
        _state = new JsonState<AvailabilityStore>(rootDirectory, "intel.assistants");
    }

    public async Task<AssistantAvailabilityRecord> SetAsync(string assistantId, bool durableAvailable, string? reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assistantId, nameof(assistantId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var record = new AssistantAvailabilityRecord(assistantId, durableAvailable, reason, DateTimeOffset.UtcNow);
                state.Availability[assistantId] = record;
                return record;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AssistantAvailabilityRecord> GetAsync(string assistantId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assistantId, nameof(assistantId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Availability.TryGetValue(assistantId, out var record) ? record : throw V10Guard.NotFound("intel.assistant_not_found", "F-INTEL", "The Assistant has no logical availability record."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class AvailabilityStore
    {
        public Dictionary<string, AssistantAvailabilityRecord> Availability { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Registered external model providers with explicit privacy/local-only eligibility filtering.</summary>
public sealed class ProviderRegistry : IProviderRegistry
{
    private readonly JsonState<ProviderStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProviderRegistry(string rootDirectory)
    {
        _state = new JsonState<ProviderStore>(rootDirectory, "intel.providers");
    }

    public async Task<ProviderDescriptor> RegisterAsync(ProviderDescriptor descriptor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(descriptor, nameof(descriptor));
        V10Guard.Required(descriptor.ProviderId, nameof(descriptor.ProviderId));
        V10Guard.Required(descriptor.Endpoint, nameof(descriptor.Endpoint));
        V10Guard.Required(descriptor.RetentionTerms, nameof(descriptor.RetentionTerms));
        V10Guard.Required(descriptor.DataUseTerms, nameof(descriptor.DataUseTerms));
        if (descriptor.AuthMode.Contains("key", StringComparison.OrdinalIgnoreCase) && descriptor.Endpoint.Contains("secret", StringComparison.OrdinalIgnoreCase))
        {
            throw V10Guard.Validation("intel.provider_credential_in_descriptor", "F-INTEL", "Provider credentials belong only in the Trust vault, never in the provider descriptor.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                state.Providers[descriptor.ProviderId] = descriptor;
                return descriptor;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ProviderDescriptor>> ListAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Providers.Values.OrderBy(provider => provider.ProviderId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ProviderDescriptor?> GetAsync(string providerId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(providerId, nameof(providerId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Providers.TryGetValue(providerId, out var provider) ? provider : null, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ProviderDescriptor>> EligibleForAsync(bool localOnlyRequired, bool noRetentionRequired, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Providers.Values
                    .Where(provider => (!localOnlyRequired || provider.LocalOnly) && (!noRetentionRequired || provider.NoRetention))
                    .OrderBy(provider => provider.ProviderId, StringComparer.Ordinal)
                    .ToArray(),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class ProviderStore
    {
        public Dictionary<string, ProviderDescriptor> Providers { get; set; } = new(StringComparer.Ordinal);
    }
}
