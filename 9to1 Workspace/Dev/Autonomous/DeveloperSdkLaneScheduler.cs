using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HavenOS.Apps.Dev.Autonomous;

/// <summary>Admission priority for SDK lane scheduling. Higher wins; aging promotes waiters over time.</summary>
public enum DeveloperSdkLanePriority
{
    Normal = 0,
    High = 1,
    Priority = 2,
}

/// <summary>
/// Raised when SDK lane admission cannot complete within the wait budget. This is a
/// deferral, not a build/test failure: no process was started and the caller may retry.
/// </summary>
public sealed class DeveloperSdkLaneDeferredException(string reason) : TimeoutException(reason)
{
    public string Reason { get; } = reason;
}

/// <summary>Configuration for <see cref="DeveloperSdkLaneScheduler"/>.</summary>
public sealed record DeveloperSdkLaneSchedulerOptions
{
    /// <summary>Hard bound on concurrent SDK lanes (owner order: at most 8).</summary>
    public int MaxSlots { get; init; } = 8;

    /// <summary>Memory (MiB) that must always remain available for the resident host/desktop.</summary>
    public long GuardMiB { get; init; } = 8192;

    /// <summary>Additional MemAvailable (MiB) required per admitted lane, measured live.</summary>
    public long ReservePerSlotMiB { get; init; } = 4096;

    /// <summary>Shared cross-process state directory. Null resolves the canonical lanes directory.</summary>
    public string? StateDirectory { get; init; }

    /// <summary>
    /// Legacy global lock path honoured during transition only when the holder's worktree
    /// is this request's tree. Null disables legacy probing (custom-lock/test mode).
    /// </summary>
    public string? LegacyLockPath { get; init; }

    /// <summary>Per-tree lock file override. When set, this exact file is the tree lock.</summary>
    public string? TreeLockPathOverride { get; init; }

    /// <summary>Test hook: measured MemAvailable source. Null uses /proc/meminfo on Linux.</summary>
    internal Func<long?>? MemAvailableMiBProvider { get; init; }
}

/// <summary>
/// Shared cross-process SDK lane broker used by the native agent host/build runner.
/// Admission is coordinated through ticket files under a short-lived broker flock in one
/// state directory shared with <c>eng/development/sdk_lane_broker.py</c>:
/// bounded slots (default 8), one admitted build per worktree, live MemAvailable headroom
/// (guard + per-slot reserve), fair FIFO ordering within priority bands with aging, and
/// explicit priority lanes that may jump the queue. The broker lock is never held while a
/// build runs; holders instead keep per-tree and per-slot flock descriptors (close-on-exec)
/// for the operation only. Deferral is signalled by <see cref="DeveloperSdkLaneDeferredException"/>,
/// never by starting work without admission.
/// </summary>
public sealed class DeveloperSdkLaneScheduler
{
    private readonly DeveloperSdkLaneSchedulerOptions _options;
    private readonly string _stateDir;
    private readonly string _ticketDir;
    private readonly string _brokerLockPath;
    private readonly string? _legacyLockPath;

    public DeveloperSdkLaneScheduler() : this(new DeveloperSdkLaneSchedulerOptions()) { }

    public DeveloperSdkLaneScheduler(DeveloperSdkLaneSchedulerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxSlots is < 1 or > 8)
            throw new ArgumentOutOfRangeException(nameof(options), "SDK lane slots must be between 1 and 8.");
        if (options.GuardMiB < 0 || options.ReservePerSlotMiB < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "SDK lane memory guard/reserve must not be negative.");
        _options = options;
        _stateDir = ResolveStateDirectory(options);
        _ticketDir = Path.Combine(_stateDir, "tickets");
        _brokerLockPath = Path.Combine(_stateDir, "broker.lock");
        _legacyLockPath = options.TreeLockPathOverride is null
            ? (options.LegacyLockPath ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "state", "9to1-sdk.lock"))
            : null;
    }

    internal string StateDirectory => _stateDir;

    private static string ResolveStateDirectory(DeveloperSdkLaneSchedulerOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.StateDirectory))
            return Path.GetFullPath(options.StateDirectory);
        var env = Environment.GetEnvironmentVariable("NINETOONE_SDK_LANE_STATE_DIR");
        if (!string.IsNullOrWhiteSpace(env))
            return Path.GetFullPath(env);
        if (!string.IsNullOrWhiteSpace(options.TreeLockPathOverride))
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(options.TreeLockPathOverride))
                ?? throw new InvalidOperationException("Tree lock override has no parent directory.");
            return Path.Combine(parent, "sdk-lanes");
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".local", "state", "9to1-sdk-lanes");
    }

    internal static string ComputeTreeKey(string worktreeRoot)
    {
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(worktreeRoot));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    internal string TreeLockPathFor(string worktreeRoot) =>
        _options.TreeLockPathOverride is not null
            ? Path.GetFullPath(_options.TreeLockPathOverride)
            : Path.Combine(_stateDir, $"tree-{ComputeTreeKey(worktreeRoot)}.lock");

    private string SlotLockPath(int slot) => Path.Combine(_stateDir, $"lane-{slot}.lock");

    /// <summary>
    /// Acquires one SDK lane for <paramref name="worktreeRoot"/> or throws
    /// <see cref="DeveloperSdkLaneDeferredException"/> when the wait budget expires.
    /// The returned lease must be disposed when the build/test operation finishes.
    /// </summary>
    public async Task<IAsyncDisposable> AcquireAsync(
        string worktreeRoot,
        DeveloperSdkLanePriority priority,
        TimeSpan waitTimeout,
        Action<string>? emit = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worktreeRoot);
        if (waitTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(waitTimeout), "Wait timeout must be positive.");

        var treeRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(worktreeRoot));
        var treeKey = ComputeTreeKey(treeRoot);
        if (_options.TreeLockPathOverride is not null)
        {
            // Preserve the legacy contract: an uncreatable lock parent surfaces as a
            // plain IOException here, never as transient deferral contention.
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_options.TreeLockPathOverride))!);
        }
        Directory.CreateDirectory(_ticketDir);

        var ticket = new LaneTicket(
            Id: Guid.NewGuid().ToString("N"),
            TreeKey: treeKey,
            TreeRoot: treeRoot,
            Pid: Environment.ProcessId,
            Priority: (int)priority,
            EnqueuedUnixMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Slot: 0);
        WriteTicket(ticket);

        var deadline = Stopwatch.GetTimestamp() + (long)(waitTimeout.TotalSeconds * Stopwatch.Frequency);
        var announced = false;
        string? lastReason = "no admission decision yet";
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Stopwatch.GetTimestamp() >= deadline)
                    throw new DeveloperSdkLaneDeferredException(
                        $"Timed out waiting for SDK lane admission after {waitTimeout.TotalSeconds:0.###}s. {lastReason}");

                var admission = TryAdmit(ticket);
                if (admission is not null)
                {
                    emit?.Invoke($"[SDK SCHEDULER] Admitted to SDK lane {admission.Slot} for {treeRoot} (priority {priority}).");
                    return admission;
                }

                if (ReadMyTicket(ticket.Id) is { } fresh)
                {
                    ticket = fresh;
                    lastReason = fresh.Detail ?? lastReason;
                }
                if (!announced)
                {
                    emit?.Invoke($"[SDK LOCK] Waiting for SDK lane admission in {_stateDir} (bounded to {waitTimeout.TotalSeconds:0.###}s)...");
                    announced = true;
                }
                var remaining = TimeSpan.FromSeconds((deadline - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency);
                if (remaining <= TimeSpan.Zero)
                    throw new DeveloperSdkLaneDeferredException(
                        $"Timed out waiting for SDK lane admission after {waitTimeout.TotalSeconds:0.###}s. {lastReason}");
                await Task.Delay(
                    remaining < TimeSpan.FromMilliseconds(250) ? remaining : TimeSpan.FromMilliseconds(250),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // If we never admitted, remove our ticket. Admitted leases own removal on dispose;
            // the ticket file then shows our slot, so only delete while still waiting/stale.
            if (ReadMyTicket(ticket.Id) is { Slot: 0 })
                DeleteTicket(ticket.Id);
        }
    }

    private LaneLease? TryAdmit(LaneTicket mine)
    {
        using var broker = AcquireBrokerLock();
        var tickets = ReadAllTickets();
        PruneStaleTickets(tickets);
        tickets = ReadAllTickets();

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var admitted = tickets.Where(t => t.Slot > 0).ToList();
        var waiting = tickets.Where(t => t.Slot == 0).ToList();

        string? LegacySameTreeHolder()
        {
            if (!OperatingSystem.IsLinux() || _legacyLockPath is null)
                return null;
            return FindLegacySameTreeHolder(Path.GetFullPath(_legacyLockPath), mine.TreeRoot);
        }

        // Order: effective priority (base + aging, capped) desc, enqueue asc.
        var ordered = waiting
            .Select(t => (Ticket: t, Effective: EffectivePriority(t, nowMs)))
            .OrderByDescending(x => x.Effective)
            .ThenBy(x => x.Ticket.EnqueuedUnixMs)
            .ThenBy(x => x.Ticket.Id, StringComparer.Ordinal)
            .ToList();

        var mineAdmitted = false;
        LaneLease? lease = null;
        var tentativeSlots = new HashSet<int>(admitted.Select(t => t.Slot));
        var tentativeTrees = new HashSet<string>(admitted.Select(t => t.TreeKey), StringComparer.Ordinal);
        // Transitional shell builds hold slot flocks without native tickets. Count them
        // and skip their slots, rather than repeatedly trying the first occupied slot.
        foreach (var slot in Enumerable.Range(1, _options.MaxSlots))
        {
            if (tentativeSlots.Contains(slot)) continue;
            using var probe = TryOpenFlockFile(SlotLockPath(slot));
            if (probe is null || !TryFlock(probe)) tentativeSlots.Add(slot);
        }
        var activeCount = tentativeSlots.Count;
        if (_legacyLockPath is not null && File.Exists(_legacyLockPath))
        {
            using var probe = TryOpenFlockFile(_legacyLockPath);
            if (probe is null || !TryFlock(probe)) activeCount++;
        }

        foreach (var (candidate, _) in ordered)
        {
            string? blockReason = null;
            if (tentativeTrees.Contains(candidate.TreeKey))
                blockReason = "another SDK operation is admitted for this worktree";
            else if (candidate.Id == mine.Id && LegacySameTreeHolder() is { } legacy)
                blockReason = legacy;
            else if (activeCount >= _options.MaxSlots)
                blockReason = $"all {_options.MaxSlots} SDK lanes are occupied";
            else if (!MemoryAdmits(activeCount))
                blockReason = MemoryBlockReason(activeCount);

            if (blockReason is not null)
            {
                if (candidate.Id == mine.Id)
                    UpdateMyDetail(mine.Id, blockReason);
                continue;
            }

            var slot = Enumerable.Range(1, _options.MaxSlots).First(s => !tentativeSlots.Contains(s));
            if (candidate.Id == mine.Id)
            {
                lease = TryCreateLease(candidate, slot);
                if (lease is null)
                {
                    UpdateMyDetail(mine.Id, "lane/tree flock is held by another process");
                    continue;
                }
                mineAdmitted = true;
            }
            else
            {
                // Reserve the slot/tree in-memory only for this admission round, so this
                // caller cannot jump ahead of an admissible earlier ticket. The owner's own
                // admission pass persists its slot and flocks when its turn comes.
            }
            tentativeSlots.Add(slot);
            tentativeTrees.Add(candidate.TreeKey);
            activeCount++;
            if (candidate.Id == mine.Id)
                break;
        }
        return mineAdmitted ? lease : null;
    }

    private LaneLease? TryCreateLease(LaneTicket ticket, int slot)
    {
        FileStream? treeStream = null;
        FileStream? slotStream = null;
        try
        {
            treeStream = TryOpenFlockFile(TreeLockPathFor(ticket.TreeRoot));
            if (treeStream is null || !TryFlock(treeStream))
            {
                treeStream?.Dispose();
                return null;
            }
            slotStream = TryOpenFlockFile(SlotLockPath(slot));
            if (slotStream is null || !TryFlock(slotStream))
            {
                treeStream.Dispose();
                slotStream?.Dispose();
                return null;
            }
            SetCloseOnExec(treeStream);
            SetCloseOnExec(slotStream);
            WriteTicket(ticket with { Slot = slot, Detail = null });
            return new LaneLease(this, ticket with { Slot = slot }, treeStream, slotStream);
        }
        catch
        {
            treeStream?.Dispose();
            slotStream?.Dispose();
            throw;
        }
    }

    private bool MemoryAdmits(int activeCount)
    {
        var available = ReadMemAvailableMiB();
        if (available is null)
            return !OperatingSystem.IsLinux(); // No measurable headroom source off-Linux: do not invent one.
        var required = _options.GuardMiB + checked(_options.ReservePerSlotMiB * (activeCount + 1));
        return available.Value >= required;
    }

    private string MemoryBlockReason(int activeCount)
    {
        var available = ReadMemAvailableMiB();
        var required = _options.GuardMiB + checked(_options.ReservePerSlotMiB * (activeCount + 1));
        return $"insufficient measured memory headroom (MemAvailable {available?.ToString() ?? "unknown"} MiB < required {required} MiB)";
    }

    private long? ReadMemAvailableMiB()
    {
        if (_options.MemAvailableMiBProvider is { } provider)
            return provider();
        if (!OperatingSystem.IsLinux())
            return null;
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal)) continue;
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && long.TryParse(parts[1], out var kib))
                    return kib / 1024;
            }
        }
        catch { }
        return null;
    }

    internal static int EffectivePriority(LaneTicket ticket, long nowUnixMs)
    {
        var waitedSeconds = Math.Max(0, (nowUnixMs - ticket.EnqueuedUnixMs) / 1000);
        var aging = (int)Math.Min(3, waitedSeconds / 60);
        return ticket.Priority + aging;
    }

    private string? FindLegacySameTreeHolder(string legacyLockFullPath, string treeRoot)
    {
        try
        {
            // Cheap gate: only scan when some flock is held at all.
            var anyFlock = false;
            foreach (var line in File.ReadLines("/proc/locks"))
            {
                if (line.Contains("FLOCK", StringComparison.Ordinal)) { anyFlock = true; break; }
            }
            if (!anyFlock || !File.Exists(legacyLockFullPath))
                return null;

            foreach (var pidDir in Directory.EnumerateDirectories("/proc"))
            {
                var name = Path.GetFileName(pidDir);
                if (!int.TryParse(name, out var pid) || pid <= 0 || pid == Environment.ProcessId)
                    continue;
                var fdDir = Path.Combine(pidDir, "fd");
                if (!Directory.Exists(fdDir)) continue;
                var holdsLegacy = false;
                try
                {
                    foreach (var fd in Directory.EnumerateFileSystemEntries(fdDir))
                    {
                        try
                        {
                            var target = new FileInfo(fd).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                            if (string.Equals(target, legacyLockFullPath, StringComparison.Ordinal))
                            {
                                holdsLegacy = true;
                                break;
                            }
                        }
                        catch { }
                    }
                }
                catch { }
                if (!holdsLegacy) continue;
                var cwd = TryReadCwd(pid);
                if (cwd is not null && (string.Equals(cwd, treeRoot, StringComparison.Ordinal)
                    || cwd.StartsWith(treeRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                    return $"legacy global SDK lock is held for this worktree (PID {pid}); draining/migration required";
            }
        }
        catch { }
        return null;
    }

    private static string? TryReadCwd(int pid)
    {
        try { return Path.GetFullPath(new FileInfo($"/proc/{pid}/cwd").ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? ""); }
        catch { return null; }
    }

    // ---- ticket store (shared on-disk protocol with sdk_lane_broker.py) ----

    internal sealed record LaneTicket(
        string Id, string TreeKey, string TreeRoot, int Pid, int Priority,
        long EnqueuedUnixMs, int Slot, string? Detail = null);

    private string TicketPath(string id) => Path.Combine(_ticketDir, id + ".json");

    private void WriteTicket(LaneTicket ticket)
    {
        var tmp = TicketPath(ticket.Id) + ".tmp-" + Environment.ProcessId;
        var json = JsonSerializer.Serialize(new
        {
            id = ticket.Id,
            tree_key = ticket.TreeKey,
            tree_root = ticket.TreeRoot,
            pid = ticket.Pid,
            priority = ticket.Priority,
            enqueued_unix_ms = ticket.EnqueuedUnixMs,
            slot = ticket.Slot,
            detail = ticket.Detail,
        });
        File.WriteAllText(tmp, json);
        File.Move(tmp, TicketPath(ticket.Id), overwrite: true);
    }

    private LaneTicket? ReadMyTicket(string id)
    {
        try
        {
            var path = TicketPath(id);
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return ParseTicket(doc.RootElement);
        }
        catch { return null; }
    }

    private IReadOnlyList<LaneTicket> ReadAllTickets()
    {
        var result = new List<LaneTicket>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(_ticketDir, "*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    if (ParseTicket(doc.RootElement) is { } ticket)
                        result.Add(ticket);
                }
                catch { /* torn write: ignore; writer rewrites atomically */ }
            }
        }
        catch (DirectoryNotFoundException) { }
        return result;
    }

    private static LaneTicket? ParseTicket(JsonElement root)
    {
        try
        {
            return new LaneTicket(
                Id: root.GetProperty("id").GetString()!,
                TreeKey: root.GetProperty("tree_key").GetString()!,
                TreeRoot: root.GetProperty("tree_root").GetString()!,
                Pid: root.GetProperty("pid").GetInt32(),
                Priority: root.GetProperty("priority").GetInt32(),
                EnqueuedUnixMs: root.GetProperty("enqueued_unix_ms").GetInt64(),
                Slot: root.GetProperty("slot").GetInt32(),
                Detail: root.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null);
        }
        catch { return null; }
    }

    private void PruneStaleTickets(IReadOnlyList<LaneTicket> tickets)
    {
        foreach (var ticket in tickets)
        {
            if (ticket.Pid == Environment.ProcessId) continue;
            if (!IsProcessAlive(ticket.Pid))
            {
                try { File.Delete(TicketPath(ticket.Id)); } catch { }
            }
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    private void UpdateMyDetail(string id, string detail)
    {
        if (ReadMyTicket(id) is { } current && current.Detail != detail)
            WriteTicket(current with { Detail = detail });
    }

    private void DeleteTicket(string id)
    {
        try { File.Delete(TicketPath(id)); } catch { }
    }

    // ---- flock helpers ----

    private FileStream AcquireBrokerLock()
    {
        Directory.CreateDirectory(_stateDir);
        var deadline = Stopwatch.GetTimestamp() + (long)(10 * Stopwatch.Frequency);
        while (true)
        {
            var stream = TryOpenFlockFile(_brokerLockPath);
            if (stream is not null && TryFlock(stream))
            {
                SetCloseOnExec(stream);
                return stream;
            }
            stream?.Dispose();
            if (Stopwatch.GetTimestamp() >= deadline)
                throw new TimeoutException("Timed out acquiring the SDK lane broker lock.");
            Thread.Sleep(5);
        }
    }

    /// <summary>
    /// Opens a flock file, returning null on sharing contention. An external holder
    /// (e.g. a transitional shell lane process) can make the managed open itself fail
    /// with a sharing IOException before the explicit flock; that is admission
    /// contention to retry, never a hard IO error.
    /// </summary>
    private static FileStream? TryOpenFlockFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                OperatingSystem.IsLinux() ? FileShare.ReadWrite : FileShare.None);
        }
        catch (IOException ex) when (IsLockContention(ex))
        {
            return null;
        }
    }

    private static bool IsLockContention(IOException exception)
    {
        if (OperatingSystem.IsLinux())
        {
            // .NET Unix sharing failures surface as IOException carrying EACCES/EAGAIN
            // style native errors (and the open may fail while another process flocks).
            var nativeError = exception.HResult & 0xffff;
            return nativeError is 11 or 13 or 35 or 4
                || exception.Message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase)
                || exception.Message.Contains("locked", StringComparison.OrdinalIgnoreCase);
        }
        return unchecked((uint)exception.HResult) is 0x80070020u or 0x80070021u;
    }

    private static bool TryFlock(FileStream stream)
    {
        if (!OperatingSystem.IsLinux())
            return true; // FileShare.None above is the non-Linux guard.
        var fd = checked((int)stream.SafeFileHandle.DangerousGetHandle());
        if (Flock(fd, LockExclusive | LockNonBlocking) == 0)
            return true;
        var errno = Marshal.GetLastPInvokeError();
        if (errno is 11 or 35 or 4)
            return false;
        throw new InvalidOperationException($"Could not flock SDK lane file (errno {errno}).");
    }

    private static void SetCloseOnExec(FileStream stream)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            var fd = checked((int)stream.SafeFileHandle.DangerousGetHandle());
            _ = Fcntl(fd, FdSetFd, FdCloexec);
        }
        catch { }
    }

    private void ReleaseLease(LaneTicket ticket, FileStream treeStream, FileStream slotStream)
    {
        try
        {
            using var broker = AcquireBrokerLock();
            if (ReadMyTicket(ticket.Id) is { } current && current.Slot == ticket.Slot)
                DeleteTicket(ticket.Id);
        }
        catch { try { DeleteTicket(ticket.Id); } catch { } }
        try { Flock(checked((int)treeStream.SafeFileHandle.DangerousGetHandle()), LockUnlock); } catch { }
        try { Flock(checked((int)slotStream.SafeFileHandle.DangerousGetHandle()), LockUnlock); } catch { }
        treeStream.Dispose();
        slotStream.Dispose();
    }

    private const int LockExclusive = 2;
    private const int LockNonBlocking = 4;
    private const int LockUnlock = 8;
    private const int FdSetFd = 2;
    private const int FdCloexec = 1;

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(int fileDescriptor, int operation);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int Fcntl(int fileDescriptor, int command, int argument);

    private sealed class LaneLease(
        DeveloperSdkLaneScheduler owner, LaneTicket ticket, FileStream treeStream, FileStream slotStream)
        : IAsyncDisposable
    {
        internal int Slot => ticket.Slot;
        private int _disposed;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.ReleaseLease(ticket, treeStream, slotStream);
            return ValueTask.CompletedTask;
        }
    }
}
