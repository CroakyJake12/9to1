using Haven.Application;

namespace HavenOS.Apps.MiniComputer;

/// <summary>Only the registered local owner may supply a placement. The owner
/// pins the packaged executable, prepared standalone disk and private socket
/// directory, grants exclusive custody and retains the compute reservation for
/// the process lifetime. A catalogue entry alone cannot create this lease.</summary>
internal interface IQemuRuntime
{
    bool IsAvailable { get; }
    Task<IQemuOperationLease> AcquireAsync(MiniComputerOriginalProviderTarget target, CancellationToken token);
}

internal interface IQemuOperationLease : IAsyncDisposable
{
    VirtualMachine Machine { get; }
    CanonicalMiniComputerAction Action { get; }
    CancellationToken Revoked { get; }
    // Null means the owner positively observed the guest stopped. Throw if unknown.
    Task<Stream?> OpenPrivateMonitorAsync(CancellationToken token);
    QemuPlacement Placement { get; }
    // Launch only the admitted package under its resource and sandbox supervisor.
    // The returned stream is a fresh QMP connection for this exact guest.
    Task<Stream> StartSupervisedAsync(IReadOnlyList<string> arguments, CancellationToken token);
}

public sealed record QemuPlacement(string StandaloneQcow2, string PrivateMonitorSocket,
    string PrivateDisplaySocket, int MemoryLimitMiB, int CpuLimit);

/// <summary>Separate Home-issued, single-purpose grants. Reset and snapshot
/// cannot be inferred from view or input authority.</summary>
public enum GuestConsoleAction { View, Control, Reset, Snapshot }
internal interface IGuestConsoleLease : IAsyncDisposable
{
    VirtualMachine Machine { get; }
    GuestConsoleAction Action { get; }
    CancellationToken Revoked { get; }
    // For View/Control only, a private RFB stream bound to this guest. For
    // Reset/Snapshot only, an exclusive fresh local QMP stream.
    Stream Transport { get; }
    void DemandCurrent();
}

/// <summary>Snapshot writes are acknowledged only by the canonical catalogue owner.</summary>
internal interface IGuestSnapshotLease : IGuestConsoleLease
{
    Task RecordAsync(Snapshot snapshot, CancellationToken token);
}
