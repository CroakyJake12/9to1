using System.Collections.Immutable;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Apps.MiniComputer;

/// <summary>Only source-issued operations can inspect or change a guest. Legacy
/// ID-only provider calls do not carry the required actor and catalogue proof.</summary>
public sealed class QemuKvmProvider(IQemuSupervisor supervisor) : IVirtualisationProvider, IOriginalScopedVirtualisationProvider
{
    private readonly IQemuRuntime runtime = new LinuxQemuRuntime(supervisor);
    public static ProviderId Identity { get; } = new(new Guid("028b7f26-e1ce-40d4-a1d5-ff07dc624f8e"));
    public ProviderId ProviderID => Identity;
    private readonly object _gate = new();
    private readonly List<Task> _operations = [];
    private bool _retiring;
    private Task? _close;
    private bool Available => OperatingSystem.IsLinux() && runtime.IsAvailable;

    public Task<MiniComputerOriginalProviderObservation> InvokeOriginalTargetWithinSourceAsync(
        MiniComputerOriginalProviderTarget sameTarget, Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<MiniComputerOriginalProviderObservation> result;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_retiring, this);
            _operations.RemoveAll(t => t.IsCompletedSuccessfully);
            if (_operations.Count >= 64) throw new InvalidOperationException("Guest operation custody requires review.");
            result = ExecuteAsync(start.Task, new(this, scope, retain), sameTarget, token);
            _operations.Add(result);
        }
        start.SetResult();
        return result;
    }

    private async Task<MiniComputerOriginalProviderObservation> ExecuteAsync(Task start, MiniComputerOriginalInvocation source,
        MiniComputerOriginalProviderTarget target, CancellationToken token)
    {
        await start.ConfigureAwait(false);
        using var logical = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        MiniComputerOriginalProviderObservation? result = null;
        try
        {
            source.Run(() => { token.ThrowIfCancellationRequested(); target.Demand(this); });
            if (!Available || target.Action == CanonicalMiniComputerAction.SaveState)
                throw new NotSupportedException("This guest operation is unavailable.");
            var lease = await source.Read(() => runtime.AcquireAsync(target, token),
                actual => source.OwnAsync(actual)).ConfigureAwait(false);
            if (lease.Machine != target.Original || lease.Action != target.Action || !lease.Revoked.CanBeCanceled)
                throw new UnauthorizedAccessException();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, lease.Revoked);
            stop.CancelAfter(TimeSpan.FromSeconds(45));
            result = await TransitionAsync(source, target, lease, stop.Token).ConfigureAwait(false);
        }
        catch (Exception cause) { source.Remember(cause); }
        await source.CloseAsync().ConfigureAwait(false);
        return result ?? throw new InvalidOperationException("Guest state unconfirmed.");
    }

    private async Task<MiniComputerOriginalProviderObservation> TransitionAsync(MiniComputerOriginalInvocation source,
        MiniComputerOriginalProviderTarget target, IQemuOperationLease lease, CancellationToken token)
    {
        void Demand()
        {
            token.ThrowIfCancellationRequested();
            target.Demand(this);
            lease.Revoked.ThrowIfCancellationRequested();
        }

        var connection = await source.Read(() =>
        {
            Demand();
            return lease.OpenPrivateMonitorAsync(token);
        }, stream => { if (stream is not null) source.OwnAsync(stream); }).ConfigureAwait(false);
        var starting = connection is null && target.Action == CanonicalMiniComputerAction.Start;
        if (connection is null && !starting)
            return new(new(VirtualMachineLifecycleState.PoweredOff, DateTimeOffset.UtcNow, null, null),
                false, false, "The virtual computer is off.");
        connection ??= await source.Read(() =>
        {
            Demand();
            return lease.StartSupervisedAsync(LaunchArguments(target.Original, lease.Placement), token);
        }, stream => source.OwnAsync(stream)).ConfigureAwait(false);
        var monitor = new QemuMonitor(connection, Demand, source);
        await monitor.ConnectAsync(target.Original, token).ConfigureAwait(false);
        var before = await monitor.ObserveAsync(token).ConfigureAwait(false);
        var (command, expected) = (target.Action, before.State) switch
        {
            (CanonicalMiniComputerAction.Pause, VirtualMachineLifecycleState.Running) => ("stop", VirtualMachineLifecycleState.Paused),
            (CanonicalMiniComputerAction.Resume, VirtualMachineLifecycleState.Paused) => ("cont", VirtualMachineLifecycleState.Running),
            (CanonicalMiniComputerAction.Shutdown, VirtualMachineLifecycleState.Running) => ("system_powerdown", VirtualMachineLifecycleState.PoweredOff),
            _ => (null, before.State)
        };
        if (command is null)
            return new(before, starting, starting && before.State != VirtualMachineLifecycleState.Running,
                starting ? "Start requested." : "Current guest state observed.");
        await monitor.CommandAsync(command, token).ConfigureAwait(false);
        var after = await monitor.ObserveAsync(token).ConfigureAwait(false);
        return new(after, true, after.State != expected,
            after.State == expected ? "Guest state confirmed." : "Refresh to check the requested change.");
    }

    private static IReadOnlyList<string> LaunchArguments(VirtualMachine machine, QemuPlacement placement)
    {
        static bool PrivateSocket(string path) => Path.IsPathFullyQualified(path) && path.Length <= 100 &&
            path.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '.') &&
            !path.Split('/').Contains("..");
        if (machine.ProviderID != Identity || machine.VMID.Value == Guid.Empty ||
            machine.Architecture != "x86_64" || machine.DiskIDs.Length != 1 || !machine.NetworkAdapterIDs.IsEmpty ||
            !string.Equals(machine.Firmware, "bios", StringComparison.OrdinalIgnoreCase) ||
            machine.CpuCount < 1 || machine.CpuCount > placement.CpuLimit ||
            machine.MemoryMiB < 128 || machine.MemoryMiB > placement.MemoryLimitMiB ||
            !PrivateSocket(placement.PrivateMonitorSocket) || !PrivateSocket(placement.PrivateDisplaySocket) ||
            placement.PrivateDisplaySocket == placement.PrivateMonitorSocket ||
            !Path.IsPathFullyQualified(placement.StandaloneQcow2))
            throw new UnauthorizedAccessException("Guest configuration exceeds its approved placement.");
        var disk = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["driver"] = "qcow2", ["node-name"] = "guestdisk", ["backing"] = null,
            ["file"] = new { driver = "file", filename = placement.StandaloneQcow2 }
        });
        return Array.AsReadOnly<string>([
            "-no-user-config", "-nodefaults", "-machine", "q35,accel=kvm", "-cpu", "host",
            "-uuid", machine.VMID.ToString(), "-smp", machine.CpuCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-m", machine.MemoryMiB.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-nic", "none", "-display", "none", "-device", "VGA", "-device", "qemu-xhci",
            "-device", "usb-tablet", "-blockdev", disk, "-device", "virtio-blk-pci,drive=guestdisk",
            "-sandbox", "on,obsolete=deny,elevateprivileges=deny,spawn=deny,resourcecontrol=deny",
            "-qmp", $"unix:{placement.PrivateMonitorSocket},server=on,wait=off",
            "-vnc", $"unix:{placement.PrivateDisplaySocket}"
        ]);
    }

    public Task? OriginalClose { get { lock (_gate) return _close; } }
    public void DemandExternalOriginalRetirementJoin() => CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
    public void RequestOriginalRetirement() { lock (_gate) _retiring = true; }
    public Task CloseAndDrainOriginalAsync()
    {
        DemandExternalOriginalRetirementJoin();
        lock (_gate)
        {
            _retiring = true;
            return _close ??= Task.WhenAll(_operations);
        }
    }

    public static async Task ResetAsync(IGuestConsoleReservation approval, CancellationToken token)
    {
        await using var lease = await PrivateGuestConsole.OpenAsync(approval, token).ConfigureAwait(false);
        await QemuMonitor.ResetAsync(lease, token).ConfigureAwait(false);
    }

    public static async Task SnapshotAsync(IGuestConsoleReservation approval, CancellationToken token)
    {
        await using var lease = await PrivateGuestConsole.OpenAsync(approval, token).ConfigureAwait(false);
        if (lease is not IGuestSnapshotLease snapshot) throw new UnauthorizedAccessException();
        await QemuMonitor.SnapshotAsync(snapshot, token).ConfigureAwait(false);
    }

    public ValueTask<ProviderCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new ProviderCapabilities(ImmutableDictionary<VirtualisationFeature, CapabilityStatus>.Empty,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(), ["x86_64"], Available,
            Available ? null : "Local virtualisation is unavailable."));
    }

    public async ValueTask<ProviderDescriptor> GetDescriptorAsync(CancellationToken cancellationToken) =>
        new(Identity, "Virtual Computer", "qemu-kvm", null, true, false, Available,
            Available ? null : "Local virtualisation is unavailable.", await GetCapabilitiesAsync(cancellationToken));

    // The legacy inventory refresh merges observations into the catalogue. This
    // provider never discovers or registers machines from names or disk paths.
    public ValueTask<VirtualMachinePage> ListVirtualMachinesAsync(string? continuationToken, int pageSize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new VirtualMachinePage([], null));
    }

    private static ValueTask<ProviderOperation<T>> Scoped<T>(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult(ProviderOperation<T>.Failed("ScopeRequired", "Use the approved virtual computer workflow."));
    }

    public ValueTask<ProviderStateObservation> GetStateAsync(VirtualMachineId vmID, CancellationToken cancellationToken) =>
        ValueTask.FromException<ProviderStateObservation>(new UnauthorizedAccessException());
    public ValueTask<ProviderOperation<VirtualMachine>> CreateVirtualMachineAsync(VirtualMachineId vmID, VirtualMachineConfiguration configuration, CancellationToken cancellationToken) => Scoped<VirtualMachine>(cancellationToken);
    public ValueTask<ProviderOperation<VirtualMachine>> ImportVirtualMachineAsync(string source, VirtualMachineConfiguration? configuration, CancellationToken cancellationToken) => Scoped<VirtualMachine>(cancellationToken);
    public ValueTask<ProviderOperation<VirtualMachine>> CloneVirtualMachineAsync(VirtualMachineId sourceVMID, SnapshotId? snapshotID, string name, bool linked, CancellationToken cancellationToken) => Scoped<VirtualMachine>(cancellationToken);
    public ValueTask<ProviderOperation<ProviderStateObservation>> StartAsync(VirtualMachineId vmID, CancellationToken cancellationToken) => Scoped<ProviderStateObservation>(cancellationToken);
    public ValueTask<ProviderOperation<ProviderStateObservation>> PauseAsync(VirtualMachineId vmID, CancellationToken cancellationToken) => Scoped<ProviderStateObservation>(cancellationToken);
    public ValueTask<ProviderOperation<ProviderStateObservation>> ResumeAsync(VirtualMachineId vmID, CancellationToken cancellationToken) => Scoped<ProviderStateObservation>(cancellationToken);
    public ValueTask<ProviderOperation<ProviderStateObservation>> SaveStateAsync(VirtualMachineId vmID, CancellationToken cancellationToken) => Scoped<ProviderStateObservation>(cancellationToken);
    public ValueTask<ProviderOperation<ProviderStateObservation>> ShutdownAsync(VirtualMachineId vmID, GracefulShutdownMode mode, CancellationToken cancellationToken) => Scoped<ProviderStateObservation>(cancellationToken);
    public ValueTask<ProviderOperation<ProviderStateObservation>> PowerOffAsync(VirtualMachineId vmID, CancellationToken cancellationToken) => Scoped<ProviderStateObservation>(cancellationToken);
    public ValueTask<ProviderOperation<Snapshot>> CreateSnapshotAsync(VirtualMachineId vmID, string name, string? description, CancellationToken cancellationToken) => Scoped<Snapshot>(cancellationToken);
    public ValueTask<ProviderOperation<Snapshot>> RestoreSnapshotAsync(SnapshotId snapshotID, CancellationToken cancellationToken) => Scoped<Snapshot>(cancellationToken);
    public ValueTask<ProviderOperation<bool>> DeleteSnapshotAsync(SnapshotId snapshotID, CancellationToken cancellationToken) => Scoped<bool>(cancellationToken);
    public ValueTask<ProviderOperation<VirtualDisk>> CreateDiskAsync(VirtualDiskId diskID, string path, long sizeBytes, VirtualDiskFormat format, CancellationToken cancellationToken) => Scoped<VirtualDisk>(cancellationToken);
    public ValueTask<ProviderOperation<VirtualDisk>> ResizeDiskAsync(VirtualDiskId diskID, long newSizeBytes, CancellationToken cancellationToken) => Scoped<VirtualDisk>(cancellationToken);
    public ValueTask<ProviderOperation<bool>> DeleteVirtualMachineAsync(VirtualMachineId vmID, bool deleteDisks, CancellationToken cancellationToken) => Scoped<bool>(cancellationToken);
}
