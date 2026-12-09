namespace Dulche.Runtime;

/// <summary>Request priority for Basalt admission. Interactive work is the foreground chat/tool
/// path; background work must never starve it when more than one slot exists.</summary>
public enum BasaltRequestPriority { Interactive = 0, Background = 1 }

/// <summary>Measured admission plan for one owned Basalt server. Every number in the reason
/// is an input or a computed bound; nothing here claims a speed measurement.</summary>
public sealed record BasaltConcurrencyPlan(int Slots, long MaxContextTokensInFlight,
    string Reason, long? KvBytesPerToken = null);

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
        string? topology = null)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        var desired = Math.Clamp(desiredMaxRunning, 1, 64);
        var context = Math.Max(1, requirements.ContextTokens);
        BasaltConcurrencyPlan Single(string reason)
            => new(1, context, reason, kvBytesPerToken);

        var catalogSlots = BasaltDonorCatalog.TryGet(requirements.Architecture, requirements.Family, out var profile)
            ? (profile.Id is "ERNIE-5.5-Flash" or "GLM-5.3-Flash" ? 1 : 64)
            : 64;
        desired = Math.Min(desired, catalogSlots);
        if (desired == 1)
            return Single($"desired/catalog slot cap is 1 (catalog cap {catalogSlots}).");
        if (hardware is null)
            return Single("No observed hardware binding; conservative single slot until a measured profile exists.");
        var blackwell = hardware.Gpus.Where(gpu => BasaltDonorCatalog.IsMainCompute(gpu.ComputeMajor, gpu.ComputeMinor)).ToArray();
        if (blackwell.Length == 0)
            return Single("No observed Blackwell sm_120/sm_121 device; conservative single slot.");
        if (kvBytesPerToken is null or <= 0)
            return Single("No producer-measured KV bytes/token; conservative single slot (no invented KV cost).");
        var freeVram = blackwell.Aggregate(0L, (total, gpu) =>
            gpu.AvailableVramBytes > 0 && total > long.MaxValue - gpu.AvailableVramBytes
                ? long.MaxValue : total + Math.Max(0, gpu.AvailableVramBytes));
        var kvBudget = Math.Max(0, freeVram - Math.Max(0, requirements.MinimumVramBytes) - ReserveBytes);
        decimal perSlot;
        try { perSlot = (decimal)kvBytesPerToken.Value * context; }
        catch (OverflowException) { return Single("KV budget arithmetic overflowed; conservative single slot."); }
        var slotsByKv = perSlot == 0 ? desired : (int)Math.Min(desired, Math.Max(0, (decimal)kvBudget / perSlot));
        var slots = Math.Max(1, slotsByKv);
        return new(slots, (long)slots * context,
            $"slots={slots} (desired {desired}, catalog cap {catalogSlots}, "
            + $"KV budget {kvBudget} bytes after weights+512MiB reserve, "
            + $"per-slot KV ~{perSlot} bytes at {context} context tokens, kvBytes/token={kvBytesPerToken})."
            + (topology is null ? "" : $" topology={topology}"),
            kvBytesPerToken);
    }
}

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
    private readonly BasaltConcurrencyPlan _plan;
    private long _sequence;
    private int _activeInteractive;
    private int _activeBackground;
    private long _activeContextTokens;
    private bool _sealed;
    private Task? _close;

    public BasaltAdmissionController(BasaltConcurrencyPlan plan)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        if (plan.Slots < 1) throw new ArgumentOutOfRangeException(nameof(plan), "At least one slot is required.");
    }

    public BasaltConcurrencyPlan Plan => _plan;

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
            GrantLocked();
        }
    }

    private void GrantLocked()
    {
        if (_sealed) return;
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
