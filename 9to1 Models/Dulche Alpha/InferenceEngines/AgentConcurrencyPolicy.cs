namespace Dulche.Runtime;

/// <summary>How many independent agent workers one resident model may serve at once (s4.C.b.i.12).
/// Single is the legacy one-request-at-a-time endpoint, Fixed is an exact owner-set worker count,
/// Dynamic admits as many workers as the measured budget allows up to the owner-set maximum.</summary>
public enum AgentConcurrencyMode { Single = 0, Fixed = 1, Dynamic = 2 }

/// <summary>
/// Owner/profile concurrency policy, backend-independent (Basalt, Strata, llama.cpp and remote
/// endpoints are planned through the same rules). This is a <i>requested</i> policy only: the
/// confirmed allocation is produced by <see cref="AgentConcurrencyPlanner"/> from actual admitted
/// device observations and a producer-measured KV cost, and the two are always reported separately.
/// <see cref="MinimumWorkerContextTokens"/> is a hard guaranteed floor per worker, not the size of
/// the current prompt and never a value the planner may round or shrink below: if even one worker
/// cannot be guaranteed the floor, admission is refused (the caller queues or rejects the work).
/// </summary>
public sealed record AgentConcurrencyPolicy(
    AgentConcurrencyMode Mode,
    int MaximumWorkers,
    int MinimumWorkerContextTokens,
    int? MinimumWorkers = null,
    int? RequestedContextTokensPerWorker = null)
{
    /// <summary>Legacy single-worker endpoint at an exact per-request context.</summary>
    public static AgentConcurrencyPolicy Single(int contextTokensPerWorker)
        => new(AgentConcurrencyMode.Single, 1, Math.Max(1, contextTokensPerWorker),
            RequestedContextTokensPerWorker: Math.Max(1, contextTokensPerWorker));

    /// <summary>Exactly <paramref name="workers"/> workers, each guaranteed at least the floor.</summary>
    public static AgentConcurrencyPolicy Fixed(int workers, int minimumWorkerContextTokens,
        int? requestedContextTokensPerWorker = null)
        => new(AgentConcurrencyMode.Fixed, Math.Max(1, workers), Math.Max(1, minimumWorkerContextTokens),
            requestedContextTokensPerWorker is { } requested ? Math.Max(1, requested) : null);

    /// <summary>Up to <paramref name="maximumWorkers"/> workers within the measured budget. When
    /// <paramref name="minimumWorkers"/> is set, admission requires at least that many workers at
    /// the guaranteed floor; it is never satisfied by silently shrinking context.</summary>
    public static AgentConcurrencyPolicy Dynamic(int maximumWorkers, int minimumWorkerContextTokens,
        int? minimumWorkers = null, int? requestedContextTokensPerWorker = null)
        => new(AgentConcurrencyMode.Dynamic, Math.Max(1, maximumWorkers), Math.Max(1, minimumWorkerContextTokens),
            minimumWorkers is { } minimum ? Math.Max(1, minimum) : null,
            requestedContextTokensPerWorker is { } requested ? Math.Max(1, requested) : null);

    /// <summary>The context actually planned per worker before any measured-budget check.</summary>
    public int EffectiveContextTokensPerWorker => RequestedContextTokensPerWorker ?? MinimumWorkerContextTokens;

    /// <summary>Returns an actionable validation error, or null when the policy is well formed.</summary>
    public string? Validate()
    {
        if (!Enum.IsDefined(Mode)) return "Unknown agent concurrency mode.";
        if (MaximumWorkers is < 1 or > 4096) return "Maximum workers must be between 1 and 4096.";
        if (MinimumWorkerContextTokens < 1) return "Minimum worker context must be a positive whole-token value.";
        if (Mode == AgentConcurrencyMode.Single && MaximumWorkers != 1)
            return "Single mode admits exactly one worker; use Fixed or Dynamic for more.";
        if (MinimumWorkers is { } minimum && (minimum < 1 || minimum > MaximumWorkers))
            return "Minimum workers must be between 1 and the maximum worker count.";
        if (Mode == AgentConcurrencyMode.Single && MinimumWorkers is not null and > 1)
            return "Single mode cannot require more than one worker.";
        if (RequestedContextTokensPerWorker is { } requested && requested < MinimumWorkerContextTokens)
            return $"Requested per-worker context {requested} is below the guaranteed floor {MinimumWorkerContextTokens}; the floor is never silently raised or lowered.";
        return null;
    }
}

/// <summary>One actually admitted device's measured budget. Devices are never pooled unless the
/// caller names the admitted set (<paramref name="PooledDeviceIds"/> on the planner call) for a
/// backend that demonstrably supports that placement; unrelated devices' memory is not summed.</summary>
public sealed record AgentDeviceBudget(string DeviceId, long AvailableBytes,
    long ResidentWeightBytes = 0, long HeadroomBytes = 0)
{
    /// <summary>Bytes left for KV after resident weights and the owner's headroom, before reserve.</summary>
    public long KvUsableBytes => Math.Max(0, AvailableBytes - Math.Max(0, ResidentWeightBytes) - Math.Max(0, HeadroomBytes));
}

/// <summary>
/// Confirmed allocation. <see cref="Requested"/> echoes the owner policy verbatim;
/// <see cref="ConfirmedSlots"/>/<see cref="GuaranteedContextTokensPerWorker"/> are what the measured
/// budget actually admitted (both zero when <see cref="Admitted"/> is false — admission refused, no
/// silent shrink). Active agent count, queued agents, inference slots and model replicas are
/// distinct quantities and are never conflated (s4.C.b.i.12, INF-002).
/// </summary>
public sealed record AgentConcurrencyPlan(
    AgentConcurrencyPolicy Requested,
    bool Admitted,
    int ConfirmedSlots,
    int GuaranteedContextTokensPerWorker,
    string Reason,
    string LimitingFactor,
    IReadOnlyList<string> AdmittedDeviceIds,
    long KvBudgetBytes,
    int? RequestsPerEndpointCap = null)
{
    /// <summary>Maximum simultaneously active agents this plan admits (== confirmed slots).</summary>
    public int ActiveCapacity => ConfirmedSlots;
    /// <summary>Confirmed context tokens in flight across all slots when every worker uses its guarantee.</summary>
    public long MaxContextTokensInFlight => Admitted ? (long)ConfirmedSlots * GuaranteedContextTokensPerWorker : 0;
}

/// <summary>Live scheduler counters. Queued agents are waiting work, not slots; replicas are whole
/// resident model copies on separate endpoints, not workers sharing one residency.</summary>
public sealed record AgentConcurrencySnapshot(int ActiveAgents, int QueuedAgents, int InferenceSlots,
    int ModelReplicas, int GuaranteedContextTokensPerWorker)
{
    public static AgentConcurrencySnapshot Empty { get; } = new(0, 0, 0, 0, 0);
}

/// <summary>
/// The one backend-independent planner. Inputs must be actual observations: an admitted device's
/// available memory, its resident weight bytes and headroom, and a producer-measured KV cost in
/// bytes/token. Without a measured KV cost nothing is KV-guaranteed (the planner refuses rather
/// than inventing a cost from a model name). The budget is taken from the single best admitted
/// device, or only from an explicitly named pooled set the backend demonstrably supports.
/// </summary>
public static class AgentConcurrencyPlanner
{
    /// <summary>Safety reserve kept back from every admitted device (&gt;0 prevents resize races
    /// with unrelated allocations from immediately over-committing the KV budget).</summary>
    public const long ReserveBytes = 512L * 1024 * 1024;

    public static AgentConcurrencyPlan Plan(AgentConcurrencyPolicy policy,
        IReadOnlyList<AgentDeviceBudget> devices, long? kvBytesPerToken,
        int? requestsPerEndpointCap = null, IReadOnlyList<string>? pooledDeviceIds = null,
        int? backendSlotCap = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(devices);
        AgentConcurrencyPlan Refused(string reason, string limiting, long budget = 0,
            IReadOnlyList<string>? admitted = null)
            => new(policy, false, 0, 0, reason, limiting, admitted ?? [], budget, requestsPerEndpointCap);

        if (policy.Validate() is { } error)
            return Refused($"Requested policy is invalid: {error}", "policy-validation");
        if (requestsPerEndpointCap is { } cap && cap < 1)
            return Refused("Requests-per-endpoint cap must be positive when set.", "requests-per-endpoint");
        if (devices.Count == 0)
            return Refused("No admitted device observation is available; refusing to claim a worker allocation.", "device-observation");
        if (kvBytesPerToken is null or <= 0)
            return Refused("No producer-measured KV bytes/token is available; refusing to invent a KV cost or guarantee context.", "kv-cost");

        // Device selection: named pooled set only, otherwise the single device with the
        // largest KV-usable budget. Unrelated devices are never summed.
        IReadOnlyList<AgentDeviceBudget> selected;
        if (pooledDeviceIds is { Count: > 0 })
        {
            var named = new HashSet<string>(pooledDeviceIds, StringComparer.Ordinal);
            selected = devices.Where(device => named.Contains(device.DeviceId)).ToArray();
            if (selected.Count == 0)
                return Refused("None of the named pooled devices has an actual observation.", "device-observation");
        }
        else
        {
            selected = [devices.OrderByDescending(device => device.KvUsableBytes).First()];
        }
        var admittedIds = selected.Select(device => device.DeviceId).ToArray();
        long usable = 0;
        foreach (var device in selected)
        {
            var bytes = device.KvUsableBytes;
            usable = bytes > 0 && usable > long.MaxValue - bytes ? long.MaxValue : Math.Max(0, usable + bytes);
        }
        var kvBudget = Math.Max(0, usable - ReserveBytes);
        var perWorker = policy.EffectiveContextTokensPerWorker;
        decimal perSlot;
        try { perSlot = (decimal)kvBytesPerToken.Value * perWorker; }
        catch (OverflowException) { return Refused("KV budget arithmetic overflowed.", "kv-cost", kvBudget, admittedIds); }
        var slotsByKv = perSlot == 0 ? int.MaxValue : (int)Math.Min(int.MaxValue, kvBudget / perSlot);
        var hardCap = policy.MaximumWorkers;
        if (requestsPerEndpointCap is { } endpointCap) hardCap = Math.Min(hardCap, endpointCap);
        if (backendSlotCap is { } slotCap) hardCap = Math.Min(hardCap, Math.Max(0, slotCap));

        int wanted;
        switch (policy.Mode)
        {
            case AgentConcurrencyMode.Single:
                wanted = 1;
                break;
            case AgentConcurrencyMode.Fixed:
                wanted = policy.MaximumWorkers;
                break;
            default:
                wanted = hardCap;
                break;
        }
        if (wanted < 1)
            return Refused("Backend/requests-per-endpoint caps admit no worker.", "backend-cap", kvBudget, admittedIds);
        var confirmed = Math.Min(wanted, slotsByKv);
        if (confirmed < 1)
            return Refused(
                $"Insufficient measured KV budget on admitted device(s) [{string.Join(",", admittedIds)}]: "
                + $"{kvBudget} bytes cannot guarantee even one worker at the {perWorker}-token floor "
                + $"(needs ~{perSlot} bytes at {kvBytesPerToken} bytes/token). Refusing rather than shrinking context below the floor or claiming an unsupported slot; queue the work or free memory.",
                "kv-budget", kvBudget, admittedIds);
        if (policy.Mode == AgentConcurrencyMode.Fixed && confirmed < wanted)
            return Refused(
                $"Fixed mode requested exactly {wanted} workers but the measured KV budget admits {confirmed} at the {perWorker}-token floor; refusing instead of silently admitting fewer workers.",
                "kv-budget", kvBudget, admittedIds);
        if (policy.MinimumWorkers is { } minimum && confirmed < minimum)
            return Refused(
                $"Dynamic mode requires at least {minimum} workers but the measured KV budget admits {confirmed} at the {perWorker}-token floor; refusing instead of shrinking context to manufacture workers.",
                "minimum-workers", kvBudget, admittedIds);

        // The limiting factor names what bound confirmation below the owner's maximum (the
        // measured KV budget, a requests-per-endpoint/backend cap), or "requested" when the
        // owner's own maximum is what bound it.
        var limiting = confirmed >= policy.MaximumWorkers ? "requested"
            : slotsByKv < hardCap ? "kv-budget"
            : requestsPerEndpointCap is { } endpointCapLimit && endpointCapLimit <= (backendSlotCap ?? int.MaxValue) ? "requests-per-endpoint"
            : backendSlotCap is not null ? "backend-cap" : "requested";
        return new(policy, true, confirmed, perWorker,
            $"Confirmed {confirmed} worker slot(s) (requested mode {policy.Mode}, maximum {policy.MaximumWorkers}) "
            + $"on device(s) [{string.Join(",", admittedIds)}] with KV budget {kvBudget} bytes, "
            + $"guaranteeing {perWorker} context tokens per worker (floor {policy.MinimumWorkerContextTokens}, "
            + $"{kvBytesPerToken} measured KV bytes/token).",
            limiting, admittedIds, kvBudget, requestsPerEndpointCap);
    }
}
