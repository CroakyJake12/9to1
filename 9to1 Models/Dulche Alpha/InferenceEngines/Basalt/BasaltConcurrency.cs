namespace Dulche.Runtime;

/// <summary>Request priority for Basalt admission. Interactive work is the foreground chat/tool
/// path; background work must never starve it when more than one slot exists.</summary>
public enum BasaltRequestPriority { Interactive = 0, Background = 1 }

/// <summary>Measured admission plan for one owned Basalt server. Every number in the reason
/// is an input or a computed bound; nothing here claims a speed measurement. When
/// <see cref="Admitted"/> is false, <see cref="Slots"/> is 0: the measured budget could not
/// guarantee even one worker at the required context, and callers must refuse/queue instead
/// of launching a server that claims an unsupported allocation.</summary>
public sealed record BasaltConcurrencyPlan(int Slots, long MaxContextTokensInFlight,
    string Reason, long? KvBytesPerToken = null)
{
    /// <summary>Whether this plan was actually admitted. False plans have zero slots.</summary>
    public bool Admitted { get; init; } = true;
    /// <summary>True only when a measured KV budget guaranteed the per-worker context floor.</summary>
    public bool GuaranteedFloorVerified { get; init; }
    /// <summary>Slots the owner/request asked for, before measured-budget caps.</summary>
    public int RequestedSlots { get; init; }
    /// <summary>The backend-independent confirmed plan, when one was computed.</summary>
    public AgentConcurrencyPlan? AgentPlan { get; init; }
}

public static class BasaltConcurrencyPolicy
{
    private const long ReserveBytes = 512L * 1024 * 1024;

    /// <summary>
    /// Computes how many server slots (<c>--max-running</c>) the owned Basalt process may
    /// open. The KV cost per token must come from the profile or the held pack producer;
    /// without it, without observed hardware, or without a planner input the plan stays at
    /// the conservative single slot. The single-slot donor models (GLM-5.3-Flash,
    /// ERNIE-5.5-Flash) never exceed one slot however much memory is free.
    /// </summary>
    public static BasaltConcurrencyPlan Compute(InferenceModelRequirements requirements,
        InferenceHardware? hardware, long? kvBytesPerToken, int desiredMaxRunning,
        string? topology = null, AgentConcurrencyPolicy? policy = null,
        int? requestsPerEndpointCap = null)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        var desired = Math.Clamp(desiredMaxRunning, 1, 64);
        var context = Math.Max(1, requirements.ContextTokens);
        // Legacy conservative single slot: used only when no explicit guaranteed policy was
        // supplied and no measured KV budget exists to contradict it. GuaranteedFloorVerified
        // stays false — this claims one backend-validated request slot, not a KV guarantee.
        BasaltConcurrencyPlan Single(string reason, bool admitted = true)
            => new(admitted ? 1 : 0, admitted ? context : 0, reason, kvBytesPerToken)
                { RequestedSlots = desired };
        BasaltConcurrencyPlan Refused(string reason)
            => new(0, 0, reason, kvBytesPerToken) { Admitted = false, RequestedSlots = desired };

        var catalogSlots = BasaltDonorCatalog.TryGet(requirements.Architecture, requirements.Family, out var profile)
            ? (profile.Id is "ERNIE-5.5-Flash" or "GLM-5.3-Flash" ? 1 : 64)
            : 64;
        desired = Math.Min(desired, catalogSlots);

        // Strict guaranteed path: an explicit owner policy is planned through the shared
        // backend-independent planner against the best single admitted Blackwell device
        // (centralized topology — devices are never summed). Any refusal is a zero-slot plan.
        if (policy is not null)
        {
            var effective = policy with
            {
                MaximumWorkers = Math.Min(policy.MaximumWorkers, catalogSlots),
                RequestedContextTokensPerWorker = policy.RequestedContextTokensPerWorker ?? context,
            };
            var blackwellDevices = hardware?.Gpus
                .Where(gpu => BasaltDonorCatalog.IsMainCompute(gpu.ComputeMajor, gpu.ComputeMinor))
                .Select(gpu => new AgentDeviceBudget(gpu.Identity, Math.Max(0, gpu.AvailableVramBytes),
                    Math.Max(0, requirements.MinimumVramBytes)))
                .ToArray() ?? [];
            var agentPlan = AgentConcurrencyPlanner.Plan(effective, blackwellDevices, kvBytesPerToken,
                requestsPerEndpointCap, backendSlotCap: catalogSlots);
            return new(agentPlan.ConfirmedSlots, agentPlan.MaxContextTokensInFlight,
                agentPlan.Reason + (topology is null ? "" : $" topology={topology}"), kvBytesPerToken)
            {
                Admitted = agentPlan.Admitted,
                GuaranteedFloorVerified = agentPlan.Admitted,
                RequestedSlots = desired,
                AgentPlan = agentPlan,
            };
        }

        if (desired == 1)
            // Even a catalog/desired single slot must fit a measured KV budget when one exists.
            return Single($"desired/catalog slot cap is 1 (catalog cap {catalogSlots}).");
        if (hardware is null)
            return Single("No observed hardware binding; conservative single slot until a measured profile exists.");
        var blackwell = hardware.Gpus.Where(gpu => BasaltDonorCatalog.IsMainCompute(gpu.ComputeMajor, gpu.ComputeMinor)).ToArray();
        if (blackwell.Length == 0)
            return Single("No observed Blackwell sm_120/sm_121 device; conservative single slot.");
        if (kvBytesPerToken is null or <= 0)
            return Single("No producer-measured KV bytes/token; conservative single slot (no invented KV cost).");
        // Centralized topology: budget from the single best admitted Blackwell device only.
        // Summing unrelated devices' VRAM would claim memory no one slot can use.
        var freeVram = blackwell.Max(gpu => Math.Max(0, gpu.AvailableVramBytes));
        var kvBudget = Math.Max(0, freeVram - Math.Max(0, requirements.MinimumVramBytes) - ReserveBytes);
        decimal perSlot;
        try { perSlot = (decimal)kvBytesPerToken.Value * context; }
        catch (OverflowException) { return Single("KV budget arithmetic overflowed; conservative single slot."); }
        var slotsByKv = perSlot == 0 ? desired : (int)Math.Min(desired, Math.Max(0, (decimal)kvBudget / perSlot));
        if (slotsByKv < 1)
            return Refused(
                $"Measured KV budget {kvBudget} bytes on the best admitted Blackwell device cannot guarantee "
                + $"even one worker at {context} context tokens (needs ~{perSlot} bytes at {kvBytesPerToken} bytes/token). "
                + "Refusing instead of claiming an unsupported slot or shrinking context below the floor; queue the work or free memory.");
        return new(slotsByKv, (long)slotsByKv * context,
            $"slots={slotsByKv} (desired {desired}, catalog cap {catalogSlots}, "
            + $"KV budget {kvBudget} bytes after weights+512MiB reserve on one admitted device, "
            + $"per-slot KV ~{perSlot} bytes at {context} context tokens, kvBytes/token={kvBytesPerToken})."
            + (topology is null ? "" : $" topology={topology}"),
            kvBytesPerToken)
        { GuaranteedFloorVerified = true, RequestedSlots = desired };
    }
}

/// <summary>Live admission counters: active and queued agents are distinct from inference slots.</summary>
public sealed record BasaltAdmissionSnapshot(int ActiveAgents, int QueuedAgents, int ActiveInteractive,
    int ActiveBackground, int InferenceSlots, long GuaranteedContextTokensPerWorker, bool Draining);

/// <summary>
/// Bounded, fair admission in front of the owned Basalt server's slots. It enforces the
/// computed plan in the managed layer (the server also enforces its own <c>--max-running</c>):
/// interactive requests may use every slot, background requests keep one slot free for
/// interactive work whenever at least two slots exist, waiters are granted FIFO within their
/// priority class, and a single request whose context estimate exceeds the whole in-flight
/// budget is refused immediately instead of queueing forever.
/// </summary>
public sealed class BasaltAdmissionController : IAsyncDisposable
{
    private sealed class Waiter(BasaltRequestPriority priority, long sequence, int contextTokens)
    {
        public BasaltRequestPriority Priority { get; } = priority;
        public long Sequence { get; } = sequence;
        public int ContextTokens { get; } = contextTokens;
        public TaskCompletionSource<BasaltAdmissionLease> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenRegistration Registration;
        public bool Granted;
    }

    public sealed class BasaltAdmissionLease(BasaltAdmissionController owner, BasaltRequestPriority priority,
        int contextTokens) : IAsyncDisposable
    {
        private int _released;
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release(priority, contextTokens);
            return ValueTask.CompletedTask;
        }
    }

    private readonly object _gate = new();
    private readonly List<Waiter> _waiters = [];
    private BasaltConcurrencyPlan _plan;
    private long _sequence;
    private int _activeInteractive;
    private int _activeBackground;
    private long _activeContextTokens;
    private bool _sealed;
    private Task? _close;
    private BasaltConcurrencyPlan? _pendingPlan;
    private TaskCompletionSource? _drainSignal;
    private bool _resizing;

    public BasaltAdmissionController(BasaltConcurrencyPlan plan)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        if (!plan.Admitted || plan.Slots < 1)
            throw new ArgumentOutOfRangeException(nameof(plan),
                "An admitted plan with at least one slot is required; refusing to claim an unsupported allocation.");
    }

    public BasaltConcurrencyPlan Plan { get { lock (_gate) return _plan; } }

    /// <summary>Live counters with queued agents distinct from active agents and slots (INF-002).</summary>
    public BasaltAdmissionSnapshot Snapshot()
    {
        lock (_gate)
        {
            var guaranteed = _plan.Slots > 0 ? _plan.MaxContextTokensInFlight / _plan.Slots : 0;
            return new(_activeInteractive + _activeBackground, _waiters.Count, _activeInteractive,
                _activeBackground, _plan.Slots, guaranteed, _resizing);
        }
    }

    /// <summary>Safely resizes to a new admitted plan by draining: new grants pause while active
    /// leases finish naturally (no conversation/session is destroyed), then the pending plan is
    /// swapped atomically and queued waiters are reconsidered. Cancelling the resize restores the
    /// current plan and resumes grants. Queued work is preserved across the resize.</summary>
    public async Task ResizeAsync(BasaltConcurrencyPlan newPlan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(newPlan);
        if (!newPlan.Admitted || newPlan.Slots < 1)
            throw new ArgumentOutOfRangeException(nameof(newPlan), "Resize requires an admitted plan with at least one slot.");
        TaskCompletionSource signal;
        lock (_gate)
        {
            if (_sealed) throw new InvalidOperationException("Basalt admission is sealed.");
            if (_resizing) throw new InvalidOperationException("A Basalt admission resize is already in progress.");
            _resizing = true;
            _pendingPlan = newPlan;
            signal = _drainSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_activeInteractive + _activeBackground == 0)
            {
                SwapPendingLocked();
                return;
            }
        }
        try
        {
            await signal.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (_resizing && _pendingPlan is not null)
                {
                    _resizing = false;
                    _pendingPlan = null;
                    _drainSignal = null;
                    GrantLocked();
                }
            }
            throw;
        }
    }

    private void SwapPendingLocked()
    {
        if (_pendingPlan is { } pending) _plan = pending;
        _pendingPlan = null;
        _resizing = false;
        var signal = _drainSignal;
        _drainSignal = null;
        signal?.TrySetResult();
        GrantLocked();
    }

    public Task<BasaltAdmissionLease> AcquireAsync(BasaltRequestPriority priority,
        int estimatedContextTokens, CancellationToken cancellationToken)
    {
        if (estimatedContextTokens <= 0)
            throw new ArgumentOutOfRangeException(nameof(estimatedContextTokens), "A positive context estimate is required.");
        if (estimatedContextTokens > _plan.MaxContextTokensInFlight)
            return Task.FromException<BasaltAdmissionLease>(new InferenceEngineException(
                new(DulcheErrorCode.ContextExceeded,
                    $"Estimated context {estimatedContextTokens} exceeds the admitted in-flight budget {_plan.MaxContextTokensInFlight} tokens.",
                    "basalt", false)));
        lock (_gate)
        {
            if (_sealed)
                return Task.FromException<BasaltAdmissionLease>(new InvalidOperationException("Basalt admission is sealed."));
            cancellationToken.ThrowIfCancellationRequested();
            var waiter = new Waiter(priority, ++_sequence, estimatedContextTokens);
            _waiters.Add(waiter);
            if (cancellationToken.CanBeCanceled)
            {
                waiter.Registration = cancellationToken.Register(() =>
                {
                    lock (_gate)
                    {
                        if (waiter.Granted) return;
                        _waiters.Remove(waiter);
                    }
                    waiter.Completion.TrySetCanceled(cancellationToken);
                });
            }
            GrantLocked();
            return waiter.Completion.Task;
        }
    }

    private void Release(BasaltRequestPriority priority, int contextTokens)
    {
        lock (_gate)
        {
            if (priority == BasaltRequestPriority.Interactive) _activeInteractive--;
            else _activeBackground--;
            _activeContextTokens -= contextTokens;
            if (_resizing && _activeInteractive + _activeBackground == 0)
            {
                SwapPendingLocked();
                return;
            }
            GrantLocked();
        }
    }

    private void GrantLocked()
    {
        if (_sealed || _resizing) return;
        // Interactive waiters first (FIFO within class), then background (FIFO). A background
        // grant must leave one free slot for interactive work while a multi-slot plan has an
        // interactive waiter or an interactive request active.
        foreach (var waiter in _waiters
                     .OrderBy(waiter => waiter.Priority == BasaltRequestPriority.Interactive ? 0 : 1)
                     .ThenBy(waiter => waiter.Sequence).ToArray())
        {
            if (!_waiters.Contains(waiter)) continue;
            var active = _activeInteractive + _activeBackground;
            if (active >= _plan.Slots) continue;
            // Reserve headroom by BACKGROUND count, not by cumulative active work: while
            // interactive work is present, background may hold at most Slots-1 slots, so it
            // can never take the last slot interactive work could use next. Interactive
            // requests already running do not consume the background allowance.
            if (waiter.Priority == BasaltRequestPriority.Background && _plan.Slots > 1
                && (_activeInteractive > 0 || _waiters.Any(other => other.Priority == BasaltRequestPriority.Interactive))
                && _activeBackground >= _plan.Slots - 1) continue;
            if (_activeContextTokens + waiter.ContextTokens > _plan.MaxContextTokensInFlight) continue;
            _waiters.Remove(waiter);
            waiter.Granted = true;
            waiter.Registration.Dispose();
            if (waiter.Priority == BasaltRequestPriority.Interactive) _activeInteractive++;
            else _activeBackground++;
            _activeContextTokens += waiter.ContextTokens;
            waiter.Completion.TrySetResult(new BasaltAdmissionLease(this, waiter.Priority, waiter.ContextTokens));
        }
    }

    public ValueTask DisposeAsync()
    {
        List<Waiter> stranded;
        lock (_gate)
        {
            if (_close is not null) return new(_close);
            _sealed = true;
            _resizing = false;
            _pendingPlan = null;
            _drainSignal?.TrySetException(new InvalidOperationException("Basalt admission was sealed during resize."));
            _drainSignal = null;
            stranded = _waiters.ToList();
            _waiters.Clear();
            foreach (var waiter in stranded) waiter.Granted = true;
            _close = Task.CompletedTask;
        }
        foreach (var waiter in stranded)
        {
            waiter.Registration.Dispose();
            waiter.Completion.TrySetException(new InvalidOperationException("Basalt admission was sealed."));
        }
        return new(_close);
    }
}
