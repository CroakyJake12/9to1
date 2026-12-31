using System.Text.Json;

namespace HavenOS.Apps.MiniComputer;

internal sealed class QemuMonitor(Stream transport, Action demand, MiniComputerOriginalInvocation? source = null)
{
    private int _sequence;
    private readonly byte[] _input = new byte[8192];
    private int _start, _end;

    public async Task ConnectAsync(VirtualMachine machine, CancellationToken token)
    {
        if (!(await ReadAsync(token).ConfigureAwait(false)).TryGetProperty("QMP", out _))
            throw new InvalidDataException("Guest monitor unavailable.");
        await CommandAsync("qmp_capabilities", token).ConfigureAwait(false);
        var uuid = await CommandAsync("query-uuid", token).ConfigureAwait(false);
        if (!Guid.TryParse(uuid.GetProperty("UUID").GetString(), out var observed) || observed != machine.VMID.Value)
            throw new UnauthorizedAccessException();
    }

    public async Task<ProviderStateObservation> ObserveAsync(CancellationToken token)
    {
        var status = (await CommandAsync("query-status", token).ConfigureAwait(false)).GetProperty("status").GetString();
        var state = status switch
        {
            "running" => VirtualMachineLifecycleState.Running,
            "paused" => VirtualMachineLifecycleState.Paused,
            "prelaunch" => VirtualMachineLifecycleState.Starting,
            "shutdown" => VirtualMachineLifecycleState.ShuttingDown,
            "guest-panicked" or "internal-error" => VirtualMachineLifecycleState.Crashed,
            _ => VirtualMachineLifecycleState.Unknown
        };
        return new(state, DateTimeOffset.UtcNow, status, null);
    }

    public async Task<JsonElement> CommandAsync(string name, CancellationToken token, object? arguments = null)
    {
        var id = ++_sequence;
        var request = JsonSerializer.SerializeToUtf8Bytes(new { execute = name, id, arguments = arguments ?? new { } });
        Array.Resize(ref request, request.Length + 2);
        request[^2] = 13;
        request[^1] = 10;
        Task Write()
        {
            demand();
            return transport.WriteAsync(request, token).AsTask();
        }
        if (source is null) await Write().ConfigureAwait(false);
        else await source.Read(Write).ConfigureAwait(false);
        await transport.FlushAsync(token).ConfigureAwait(false);
        for (var count = 0; count < 128; count++)
        {
            var row = await ReadAsync(token).ConfigureAwait(false);
            if (row.TryGetProperty("event", out _)) continue;
            if (row.GetProperty("id").GetInt32() != id || !row.TryGetProperty("return", out var value))
                throw new InvalidDataException("The guest did not confirm the operation.");
            if (source is null) demand();
            else source.Run(demand);
            return value;
        }
        throw new InvalidDataException("Guest monitor overflow.");
    }

    private async Task<JsonElement> ReadAsync(CancellationToken token)
    {
        using var line = new MemoryStream();
        while (line.Length <= 65536)
        {
            token.ThrowIfCancellationRequested();
            if (_start == _end)
            {
                _end = await transport.ReadAsync(_input, token).ConfigureAwait(false);
                if (_end == 0) throw new EndOfStreamException();
                _start = 0;
            }
            var newline = Array.IndexOf(_input, (byte)'\n', _start, _end - _start);
            var limit = newline < 0 ? _end : newline;
            line.Write(_input, _start, limit - _start);
            _start = limit;
            if (newline < 0) continue;
            _start++;
            using var document = JsonDocument.Parse(line.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
            return document.RootElement.Clone();
        }
        throw new InvalidDataException("Guest monitor reply was too large.");
    }

    public static async Task ResetAsync(IGuestConsoleLease lease, CancellationToken token)
    {
        var monitor = await ForActionAsync(lease, GuestConsoleAction.Reset, token).ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lease.Revoked);
        linked.CancelAfter(TimeSpan.FromSeconds(10));
        await monitor.CommandAsync("system_reset", linked.Token).ConfigureAwait(false);
    }

    public static async Task SnapshotAsync(IGuestSnapshotLease lease, CancellationToken token)
    {
        var monitor = await ForActionAsync(lease, GuestConsoleAction.Snapshot, token).ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lease.Revoked);
        linked.CancelAfter(TimeSpan.FromMinutes(2));
        var id = SnapshotId.New();
        var key = "nine_" + id.Value.ToString("N");
        var now = DateTimeOffset.UtcNow;
        var response = await monitor.CommandAsync("human-monitor-command", linked.Token,
            new Dictionary<string, string> { ["command-line"] = "savevm " + key }).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(response.GetString())) throw new IOException("Snapshot outcome unconfirmed.");
        var disks = await monitor.CommandAsync("query-block", linked.Token).ConfigureAwait(false);
        var confirmed = disks.EnumerateArray().Any(d =>
            d.TryGetProperty("inserted", out var inserted) && inserted.TryGetProperty("image", out var image) &&
            image.TryGetProperty("snapshots", out var entries) &&
            entries.EnumerateArray().Any(row => row.GetProperty("name").GetString() == key &&
                row.GetProperty("vm-state-size").GetInt64() > 0));
        if (!confirmed) throw new IOException("Snapshot outcome unconfirmed.");
        lease.DemandCurrent();
        await lease.RecordAsync(new(id, lease.Machine.VMID, null, key, $"Checkpoint {now:u}",
            null, now, true, lease.Machine.DiskIDs, []), linked.Token).ConfigureAwait(false);
    }

    private static async Task<QemuMonitor> ForActionAsync(IGuestConsoleLease lease, GuestConsoleAction action, CancellationToken token)
    {
        if (lease.Action != action || !lease.Revoked.CanBeCanceled || lease.Machine.ProviderID != QemuKvmProvider.Identity)
            throw new UnauthorizedAccessException();
        lease.DemandCurrent();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lease.Revoked);
        linked.CancelAfter(TimeSpan.FromSeconds(10));
        var monitor = new QemuMonitor(lease.Transport, lease.DemandCurrent);
        await monitor.ConnectAsync(lease.Machine, linked.Token).ConfigureAwait(false);
        return monitor;
    }
}
