using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Append-only provenance records for imported, generated, converted and derived resources.</summary>
public sealed class ProvenanceService : IProvenanceService
{
    private readonly JsonState<ProvenanceState> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProvenanceService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<ProvenanceState>(rootDirectory, "trust.provenance");
        _audit = audit;
    }

    public async Task<ProvenanceReceipt> RecordAsync(ProvenanceInput input, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.NotNull(input.Entity, nameof(input.Entity));
        V10Guard.Required(input.OriginKind, nameof(input.OriginKind));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (input.ParentRecordId is not null && state.Records.All(record => record.RecordId != input.ParentRecordId))
                {
                    throw V10Guard.Validation("trust.provenance_parent_missing", "F-TRUST", "The parent provenance record does not exist.");
                }

                var record = new ProvenanceRecord(
                    $"prov-{Guid.NewGuid():N}",
                    input.Entity,
                    input.OriginKind,
                    input.SourceRef,
                    input.Actor ?? ctx.Principal,
                    input.ToolRef,
                    input.ModelRef,
                    input.RunRef,
                    input.Licence,
                    input.Attribution,
                    input.ParentRecordId,
                    DateTimeOffset.UtcNow);
                state.Records.Add(record);
                return new ProvenanceReceipt($"provenance-{Guid.NewGuid():N}", record, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await _audit.AppendAsync(
                new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, "provenance.recorded", input.Entity, input.Entity.Owner, ctx.Scope, "allowed", null, receipt.ReceiptId, new Dictionary<string, string>()),
                ctx,
                ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ProvenanceRecord>> QueryAsync(ResourceRef entity, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(entity, nameof(entity));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Records.Where(record => record.Entity.IdentityKey == entity.IdentityKey).OrderBy(record => record.RecordedAt).ToArray(),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class ProvenanceState
    {
        public List<ProvenanceRecord> Records { get; set; } = [];
    }
}

/// <summary>Privacy classification, retention, legal hold, deletion outcomes and revocation delegation.</summary>
public sealed class PrivacyService : IPrivacyService, IRetentionGuard
{
    private readonly JsonState<PrivacyState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly IDataExporter? _exporter;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PrivacyService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit, IDataExporter? exporter = null)
    {
        _state = new JsonState<PrivacyState>(rootDirectory, "trust.privacy");
        _permissions = permissions;
        _audit = audit;
        _exporter = exporter;
    }

    public async Task<ClassificationReceipt> ClassifyAsync(ResourceRef resource, Classification classification, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                state.Classifications[resource.IdentityKey] = classification;
                return new ClassificationReceipt($"classification-{Guid.NewGuid():N}", resource, classification, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await AuditAsync("privacy.classified", ctx, resource, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RetentionReceipt> SetRetentionAsync(ResourceRef resource, RetentionPolicy policy, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.NotNull(policy, nameof(policy));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                state.Retention[resource.IdentityKey] = policy;
                return new RetentionReceipt($"retention-{Guid.NewGuid():N}", resource, policy.PolicyId, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await AuditAsync("privacy.retention_changed", ctx, resource, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DeletionReceipt> RequestDeletionAsync(ResourceRef resource, string owner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.Required(owner, nameof(owner));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (state.Retention.TryGetValue(resource.IdentityKey, out var policy) && policy.LegalHold)
                {
                    return new DeletionReceipt(
                        $"delete-{Guid.NewGuid():N}",
                        resource.IdentityKey,
                        owner,
                        DateTimeOffset.UtcNow,
                        false,
                        [new OwnerOutcome(owner, "blocked", "legal_hold")],
                        ["legal_hold"]);
                }

                state.Deletions.Add(new DeletionRecord(resource.IdentityKey, owner, DateTimeOffset.UtcNow));
                var outcomes = new[]
                {
                    new OwnerOutcome(owner, "deleted"),
                    new OwnerOutcome("index", "deleted"),
                    new OwnerOutcome("cache", "deleted")
                };
                var blocked = new List<string> { "backups follow the declared retention policy" };
                if (state.Retention.TryGetValue(resource.IdentityKey, out var retention) && retention.RetainDays is > 0)
                {
                    blocked.Add($"retention window {retention.RetainDays} days");
                }

                return new DeletionReceipt($"delete-{Guid.NewGuid():N}", resource.IdentityKey, owner, DateTimeOffset.UtcNow, true, outcomes, blocked);
            }, ct).ConfigureAwait(false);
            await AuditAsync("privacy.deletion_requested", ctx, resource, receipt.Completed ? "allowed" : "blocked", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RevocationReceipt> RevokeAccessAsync(string subjectPrincipalId, ResourceRef resource, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var receipt = await _permissions.RevokeAccessAsync(subjectPrincipalId, resource, reason, ctx, ct).ConfigureAwait(false);
        await AuditAsync("privacy.access_revoked", ctx, resource, "revoked", ct).ConfigureAwait(false);
        return receipt;
    }

    public async Task<DeletionReceipt> ExportDataAsync(string subjectId, string destinationOwner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(subjectId, nameof(subjectId));
        V10Guard.Required(destinationOwner, nameof(destinationOwner));
        if (_exporter is null)
        {
            return new DeletionReceipt(
                $"export-{Guid.NewGuid():N}",
                subjectId,
                "privacy",
                DateTimeOffset.UtcNow,
                false,
                [new OwnerOutcome(subjectId, "blocked", "no registered data exporter")],
                ["no_data_exporter_registered"]);
        }

        var outcome = await _exporter.ExportAsync(subjectId, destinationOwner, ctx, ct).ConfigureAwait(false);
        await AuditAsync("privacy.exported", ctx, new ResourceRef(subjectId, "privacy", "export"), "allowed", ct).ConfigureAwait(false);
        return new DeletionReceipt(
            $"export-{Guid.NewGuid():N}",
            subjectId,
            destinationOwner,
            DateTimeOffset.UtcNow,
            outcome.Outcome == "exported",
            [outcome, new OwnerOutcome("destination", outcome.Outcome == "exported" ? "written" : "not_written")],
            outcome.Outcome == "exported" ? ["external copies are governed by the destination owner"] : [outcome.Detail ?? "export not completed"]);
    }

    public async Task<RetentionCheck> CheckDeleteAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (state.Retention.TryGetValue(resource.IdentityKey, out var policy))
                {
                    return policy.LegalHold
                        ? new RetentionCheck(false, "legal_hold", true)
                        : new RetentionCheck(true);
                }

                return new RetentionCheck(true);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Classification> GetClassificationAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Classifications.TryGetValue(resource.IdentityKey, out var classification) ? classification : Classification.Private,
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class PrivacyState
    {
        public Dictionary<string, Classification> Classifications { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, RetentionPolicy> Retention { get; set; } = new(StringComparer.Ordinal);
        public List<DeletionRecord> Deletions { get; set; } = [];
    }

    private sealed record DeletionRecord(string Subject, string Owner, DateTimeOffset At);
}

/// <summary>Sandbox policy lease authority. Widening always requires a new Guardian decision.</summary>
public sealed class SandboxService : ISandboxService
{
    private readonly JsonState<SandboxState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SandboxService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<SandboxState>(rootDirectory, "trust.sandbox");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<SandboxLease> CreateLeaseAsync(SandboxPolicy policy, PrincipalRef subject, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(policy, nameof(policy));
        V10Guard.NotNull(subject, nameof(subject));
        if (policy.ResourceLimits.MemoryMb <= 0 || policy.ResourceLimits.TimeSeconds <= 0 || policy.ResourceLimits.CpuMillis <= 0)
        {
            throw V10Guard.Validation("trust.sandbox.limits_required", "F-TRUST", "Sandbox resource limits must be positive.");
        }

        await RequireAsync("sandbox.create", policy.PolicyId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var lease = await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var created = new SandboxLease(
                    $"sandbox-{Guid.NewGuid():N}",
                    subject,
                    policy.PolicyId,
                    policy.AllowedCapabilities.Distinct(StringComparer.Ordinal).ToArray(),
                    policy.FilesystemScope.Distinct(StringComparer.Ordinal).ToArray(),
                    policy.NetworkPolicy,
                    policy.ProcessScope.Distinct(StringComparer.Ordinal).ToArray(),
                    policy.ResourceLimits,
                    now,
                    now.AddSeconds(policy.ResourceLimits.TimeSeconds),
                    "active",
                    []);
                state.Leases[created.LeaseId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("sandbox.created", ctx, lease.LeaseId, "allowed", ct).ConfigureAwait(false);
            return lease;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxLease> ExtendAsync(string leaseId, SandboxExtension changes, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        V10Guard.NotNull(changes, nameof(changes));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var widened = await _state.ReadAsync(state =>
            {
                if (!state.Leases.TryGetValue(leaseId, out var current))
                {
                    throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist.");
                }

                if (current.State != "active" || current.ExpiresAt <= DateTimeOffset.UtcNow)
                {
                    throw V10Guard.Denied("trust.sandbox_required", "F-TRUST", "The sandbox lease is not active.", ctx.TraceId);
                }

                var addsCapabilities = changes.AddCapabilities?.Any(capability => !current.AllowedCapabilities.Contains(capability, StringComparer.Ordinal)) == true;
                var addsFilesystem = changes.AddFilesystemScope?.Any(scope => !current.FilesystemScope.Contains(scope, StringComparer.Ordinal)) == true;
                var addsProcess = changes.AddProcessScope?.Any(scope => !current.ProcessScope.Contains(scope, StringComparer.Ordinal)) == true;
                var changesNetwork = changes.NetworkPolicy is not null && !string.Equals(changes.NetworkPolicy, current.NetworkPolicy, StringComparison.Ordinal);
                var raisesLimits = changes.NewLimits is { } limits &&
                    (limits.CpuMillis > current.Limits.CpuMillis || limits.MemoryMb > current.Limits.MemoryMb ||
                     (limits.GpuMb ?? 0) > (current.Limits.GpuMb ?? 0) || limits.TimeSeconds > current.Limits.TimeSeconds);
                return addsCapabilities || addsFilesystem || addsProcess || changesNetwork || raisesLimits;
            }, ct).ConfigureAwait(false);

            if (widened)
            {
                await RequireAsync("sandbox.widen", leaseId, ctx, ct).ConfigureAwait(false);
            }

            return await _state.MutateAsync(state =>
            {
                var current = state.Leases[leaseId];
                var limits = changes.NewLimits ?? current.Limits;
                var extended = current with
                {
                    AllowedCapabilities = [.. current.AllowedCapabilities, .. (changes.AddCapabilities ?? [])],
                    FilesystemScope = [.. current.FilesystemScope, .. (changes.AddFilesystemScope ?? [])],
                    NetworkPolicy = changes.NetworkPolicy ?? current.NetworkPolicy,
                    ProcessScope = [.. current.ProcessScope, .. (changes.AddProcessScope ?? [])],
                    Limits = limits,
                    ExpiresAt = current.ExpiresAt.AddSeconds(Math.Max(1, changes.ExtendSeconds ?? 15))
                };
                state.Leases[leaseId] = extended;
                return extended;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxLease> RevokeAsync(string leaseId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var lease = await _state.MutateAsync(state =>
            {
                if (!state.Leases.TryGetValue(leaseId, out var current))
                {
                    throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist.");
                }

                var revoked = current with { State = "revoked", RevocationReason = reason };
                state.Leases[leaseId] = revoked;
                return revoked;
            }, ct).ConfigureAwait(false);
            await AuditAsync("sandbox.revoked", ctx, leaseId, "revoked", ct).ConfigureAwait(false);
            return lease;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxAttestation> AttestAsync(string leaseId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (!state.Leases.TryGetValue(leaseId, out var lease))
                {
                    throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist.");
                }

                var valid = lease.State == "active" && lease.ExpiresAt > DateTimeOffset.UtcNow;
                return new SandboxAttestation($"attest-{Guid.NewGuid():N}", leaseId, valid, DateTimeOffset.UtcNow, valid ? "active lease within declared bounds" : $"lease {lease.State}");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxViolation> RecordViolationAsync(string leaseId, string kind, string detail, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        V10Guard.Required(kind, nameof(kind));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var violation = await _state.MutateAsync(state =>
            {
                if (!state.Leases.TryGetValue(leaseId, out var lease))
                {
                    throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist.");
                }

                var evidenceId = $"violation-{Guid.NewGuid():N}";
                state.Leases[leaseId] = lease with { State = "terminated", RevocationReason = kind, EvidenceRefs = [.. lease.EvidenceRefs ?? [], evidenceId] };
                var record = new SandboxViolation(evidenceId, leaseId, kind, detail, DateTimeOffset.UtcNow, "terminated");
                state.Violations.Add(record);
                return record;
            }, ct).ConfigureAwait(false);
            await AuditAsync("sandbox.violation", ctx, leaseId, "terminated", ct).ConfigureAwait(false);
            return violation;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxLease> InspectAsync(string leaseId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
                state.Leases.TryGetValue(leaseId, out var lease)
                    ? lease
                    : throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RequireAsync(string capability, string targetId, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(
                ctx.Principal,
                ctx.SessionId,
                capability,
                V10Contract.Version,
                new ResourceRef(targetId, "F-TRUST", "sandbox.policy"),
                ctx.Scope,
                ["use"],
                EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("trust.permission_denied", "F-TRUST", $"Guardian did not allow sandbox capability '{capability}'.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string targetId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(targetId, "sandbox", "lease"), "sandbox", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class SandboxState
    {
        public Dictionary<string, SandboxLease> Leases { get; set; } = new(StringComparer.Ordinal);
        public List<SandboxViolation> Violations { get; set; } = [];
    }
}
