using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Owner-accounted OS resource leases with bounded per-owner limits.</summary>
public sealed class ResourceLeaseService : IResourceLeaseService
{
    private readonly JsonState<LeaseState> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ResourceLeaseService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<LeaseState>(rootDirectory, "platform.leases");
        _audit = audit;
    }

    public async Task<ResourceLease> AcquireAsync(ResourceLeaseRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.OwnerId, nameof(request.OwnerId));
        V10Guard.Required(request.Kind, nameof(request.Kind));
        if (request.Quantity <= 0)
        {
            throw V10Guard.Validation("platform.lease_quantity_invalid", "F-PLAT", "A resource lease quantity must be positive.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var lease = await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var limit = LimitFor(state.Limits, request.Kind);
                var used = state.Leases.Values
                    .Where(item => item.OwnerId == request.OwnerId && item.Kind == request.Kind && item.State == "active" && (item.ExpiresAt is null || item.ExpiresAt > now))
                    .Sum(item => item.Quantity);
                if (used + request.Quantity > limit)
                {
                    throw V10Guard.Unavailable("platform.resource_exhausted", "F-PLAT", $"The {request.Kind} lease would exceed the owner limit of {limit} {request.Unit}.", ctx.TraceId, true);
                }

                var created = new ResourceLease(
                    $"lease-{Guid.NewGuid():N}",
                    request.OwnerId,
                    request.Kind,
                    request.Quantity,
                    request.Unit,
                    now,
                    now.AddSeconds(request.TtlSeconds is { } ttl && ttl > 0 ? ttl : 300),
                    "active");
                state.Leases[created.LeaseId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("resource.lease_acquired", ctx, new ResourceRef(lease.LeaseId, lease.OwnerId, "lease"), "allowed", ct).ConfigureAwait(false);
            return lease;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ResourceLease> ReleaseAsync(string leaseId, RequestContext ctx, CancellationToken ct = default)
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
                    throw V10Guard.NotFound("platform.lease_not_found", "F-PLAT", "The resource lease does not exist.");
                }

                var released = lease with { State = "released", ReleasedAt = DateTimeOffset.UtcNow };
                state.Leases[leaseId] = released;
                return released;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ResourceUsage> InspectAsync(string ownerId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(ownerId, nameof(ownerId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var totals = state.Leases.Values
                    .Where(item => item.OwnerId == ownerId && item.State == "active" && (item.ExpiresAt is null || item.ExpiresAt > now))
                    .GroupBy(item => item.Kind, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.Sum(item => item.Quantity), StringComparer.Ordinal);
                return new ResourceUsage(ownerId, totals, now);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetLimitsAsync(ResourceLimits limits, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (limits.MemoryMb <= 0 || limits.Threads <= 0 || limits.Handles <= 0 || limits.Ports <= 0 || limits.Timers <= 0 || limits.GpuContexts <= 0)
        {
            throw V10Guard.Validation("platform.limits_invalid", "F-PLAT", "Every bounded resource limit must be positive.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Limits = limits;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static long LimitFor(ResourceLimits limits, string kind) => kind switch
    {
        "memory" => limits.MemoryMb,
        "thread" => limits.Threads,
        "handle" => limits.Handles,
        "port" => limits.Ports,
        "timer" => limits.Timers,
        "gpu-context" => limits.GpuContexts,
        _ => throw V10Guard.Validation("platform.lease_kind_invalid", "F-PLAT", $"The resource lease kind '{kind}' is not an accounted OS resource kind.")
    };

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class LeaseState
    {
        public Dictionary<string, ResourceLease> Leases { get; set; } = new(StringComparer.Ordinal);
        public ResourceLimits Limits { get; set; } = new(4096, 64, 256, 64, 64, 4);
    }
}

/// <summary>Durable work register independent of host views, with verified checkpoints and effect reconciliation.</summary>
public sealed class DurableJobService : IDurableJobService
{
    private readonly JsonState<JobStore> _state;
    private readonly IAuditService _audit;
    private readonly IOperationRuntime? _operations;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DurableJobService(string rootDirectory, IAuditService audit, IOperationRuntime? operations = null)
    {
        _state = new JsonState<JobStore>(rootDirectory, "platform.jobs");
        _audit = audit;
        _operations = operations;
    }

    public async Task<DurableJob> SubmitAsync(DurableJobRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Objective, nameof(request.Objective));
        V10Guard.Required(request.OwnerPrincipalId, nameof(request.OwnerPrincipalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var job = await _state.MutateAsync(state =>
            {
                var created = new DurableJob(
                    $"job-{Guid.NewGuid():N}",
                    request.Objective,
                    request.OwnerPrincipalId,
                    request.Scope,
                    request.Priority,
                    request.RequiredCapabilities.ToArray(),
                    JobState.Queued,
                    DateTimeOffset.UtcNow,
                    null,
                    null,
                    1,
                    PendingEffects: request.PendingEffects?.ToArray() ?? [],
                    ConfirmedEffects: []);
                state.Jobs[created.JobId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("job.submitted", ctx, job.JobId, "queued", ct).ConfigureAwait(false);
            return job;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DurableJob> StartAsync(string jobId, RequestContext ctx, CancellationToken ct = default)
    {
        return await TransitionAsync(jobId, ctx, ct, "start", job => job.State == JobState.Queued, job => job with { State = JobState.Running, StartedAt = DateTimeOffset.UtcNow }).ConfigureAwait(false);
    }

    public async Task<DurableJob> PauseAsync(string jobId, RequestContext ctx, CancellationToken ct = default)
    {
        return await TransitionAsync(jobId, ctx, ct, "pause", job => job.State == JobState.Running, job => job with { State = JobState.Paused }).ConfigureAwait(false);
    }

    public async Task<DurableJob> ResumeAsync(string jobId, RequestContext ctx, CancellationToken ct = default)
    {
        return await TransitionAsync(jobId, ctx, ct, "resume", job => job.State == JobState.Paused, job => job with { State = JobState.Running }).ConfigureAwait(false);
    }

    public async Task<DurableJob> StopAsync(string jobId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        return await TransitionAsync(
            jobId,
            ctx,
            ct,
            "stop",
            job => IsActive(job.State),
            job => job with { State = JobState.Stopped, EndedAt = DateTimeOffset.UtcNow, StopReason = reason }).ConfigureAwait(false);
    }

    public async Task<DurableJob> CancelAsync(string jobId, string mode, RequestContext ctx, CancellationToken ct = default)
    {
        if (mode != "queued_only")
        {
            throw V10Guard.Validation("job.cancel_mode_invalid", "F-PLAT", "Only queued_only cancellation is allowed; use Stop for an admitted job.");
        }

        return await TransitionAsync(
            jobId,
            ctx,
            ct,
            "cancel",
            job => job.State is JobState.Queued or JobState.Admitted,
            job => job with { State = JobState.Cancelled, EndedAt = DateTimeOffset.UtcNow }).ConfigureAwait(false);
    }

    public async Task<DurableJob> DeleteAsync(string jobId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(jobId, nameof(jobId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Jobs.TryGetValue(jobId, out var job))
                {
                    throw V10Guard.NotFound("job.not_found", "F-PLAT", "The durable job does not exist.");
                }

                if (IsActive(job.State))
                {
                    throw V10Guard.Conflict("job.active", "F-PLAT", "An active job must be stopped or completed before deletion.", ctx.TraceId);
                }

                state.Jobs.Remove(jobId);
                return job;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CheckpointReceipt> CheckpointAsync(string jobId, CheckpointBlob blob, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(jobId, nameof(jobId));
        V10Guard.NotNull(blob, nameof(blob));
        V10Guard.Required(blob.Payload, nameof(blob.Payload));
        V10Guard.Required(blob.Provenance, nameof(blob.Provenance));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (!state.Jobs.TryGetValue(jobId, out var job))
                {
                    throw V10Guard.NotFound("job.not_found", "F-PLAT", "The durable job does not exist.");
                }

                if (job.State is not (JobState.Running or JobState.Paused))
                {
                    throw V10Guard.Conflict("job.checkpoint_state", "F-PLAT", "A checkpoint requires a running or paused job.", ctx.TraceId);
                }

                var hash = V10Hashing.Sha256($"{blob.Payload}|{blob.Provenance}|{V10Json.Serialize(blob.State ?? new Dictionary<string, string>())}");
                var sequence = (state.CheckpointSequence.TryGetValue(jobId, out var current) ? current : 0) + 1;
                state.CheckpointSequence[jobId] = sequence;
                var captured = new CheckpointReceipt($"checkpoint-{Guid.NewGuid():N}", jobId, sequence, hash, DateTimeOffset.UtcNow);
                state.Blobs[captured.ReceiptId] = blob;
                if (!state.Checkpoints.TryGetValue(jobId, out var list))
                {
                    list = [];
                    state.Checkpoints[jobId] = list;
                }

                list.Add(captured);
                state.Jobs[jobId] = job with { LastCheckpoint = captured };
                return captured;
            }, ct).ConfigureAwait(false);
            await AuditAsync("job.checkpointed", ctx, jobId, "captured", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DurableJobStatus> StatusAsync(string jobId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(jobId, nameof(jobId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => StatusCore(state, jobId), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DurableJob>> ListAsync(string? ownerPrincipalId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Jobs.Values.Where(job => ownerPrincipalId is null || job.OwnerPrincipalId == ownerPrincipalId).OrderBy(job => job.SubmittedAt).ToArray(),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DurableJobStatus> RecoverAsync(string jobId, string strategy, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(jobId, nameof(jobId));
        V10Guard.Required(strategy, nameof(strategy));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var checkpoint = await _state.ReadAsync(state => state.Jobs.TryGetValue(jobId, out var job) && job.LastCheckpoint is not null && state.Blobs.TryGetValue(job.LastCheckpoint.ReceiptId, out var blob) ? (job, job.LastCheckpoint, blob) : (null, null, null), ct).ConfigureAwait(false);
            if (checkpoint.Item1 is null || checkpoint.Item2 is null || checkpoint.Item3 is null)
            {
                throw V10Guard.Conflict("job.no_checkpoint", "F-PLAT", "No verified checkpoint is available for recovery.", ctx.TraceId);
            }

            var blob = checkpoint.Item3;
            var expected = V10Hashing.Sha256($"{blob.Payload}|{blob.Provenance}|{V10Json.Serialize(blob.State ?? new Dictionary<string, string>())}");
            if (!string.Equals(expected, checkpoint.Item2.Hash, StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("job.checkpoint_corrupt", "F-PLAT", "The checkpoint integrity check failed; recovery stopped safely.", ctx.TraceId);
            }

            var confirmed = new List<string>();
            var pending = new List<string>();
            foreach (var effect in checkpoint.Item1.PendingEffects ?? [])
            {
                if (_operations is not null)
                {
                    var receipt = await _operations.GetReceiptAsync(effect, ctx, ct).ConfigureAwait(false);
                    if (receipt is not null && receipt.State == OperationState.Committed)
                    {
                        confirmed.Add(effect);
                        continue;
                    }
                }

                pending.Add(effect);
            }

            return await _state.MutateAsync(state =>
            {
                if (!state.Jobs.TryGetValue(jobId, out var job))
                {
                    throw V10Guard.NotFound("job.not_found", "F-PLAT", "The durable job does not exist.");
                }

                var recovered = job with
                {
                    State = JobState.Running,
                    Attempt = job.Attempt + 1,
                    LastError = null,
                    ConfirmedEffects = [.. (job.ConfirmedEffects ?? []), .. confirmed],
                    PendingEffects = pending.ToArray()
                };
                state.Jobs[jobId] = recovered;
                return StatusCore(state, jobId);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<DurableJob> TransitionAsync(
        string jobId,
        RequestContext ctx,
        CancellationToken ct,
        string action,
        Func<DurableJob, bool> allowed,
        Func<DurableJob, DurableJob> apply)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(jobId, nameof(jobId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var updated = await _state.MutateAsync(state =>
            {
                if (!state.Jobs.TryGetValue(jobId, out var job))
                {
                    throw V10Guard.NotFound("job.not_found", "F-PLAT", "The durable job does not exist.");
                }

                if (!allowed(job))
                {
                    throw V10Guard.Conflict("job.state", "F-PLAT", $"The job state '{job.State}' does not permit {action}.", ctx.TraceId);
                }

                var next = apply(job);
                state.Jobs[jobId] = next;
                return next;
            }, ct).ConfigureAwait(false);
            await AuditAsync($"job.{action}", ctx, jobId, updated.State.ToString().ToLowerInvariant(), ct).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static DurableJobStatus StatusCore(JobStore state, string jobId)
    {
        if (!state.Jobs.TryGetValue(jobId, out var job))
        {
            throw V10Guard.NotFound("job.not_found", "F-PLAT", "The durable job does not exist.");
        }

        var checkpoints = state.Checkpoints.TryGetValue(jobId, out var list) ? list.ToArray() : [];
        return new DurableJobStatus(job, checkpoints, job.ConfirmedEffects ?? [], job.PendingEffects ?? []);
    }

    private static bool IsActive(JobState state) => state is JobState.Queued or JobState.Admitted or JobState.Running or JobState.Paused or JobState.Stopping;

    private async Task AuditAsync(string action, RequestContext ctx, string jobId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(jobId, "F-PLAT", "job"), "F-PLAT", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class JobStore
    {
        public Dictionary<string, DurableJob> Jobs { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<CheckpointReceipt>> Checkpoints { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> CheckpointSequence { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, CheckpointBlob> Blobs { get; set; } = new(StringComparer.Ordinal);
    }
}
