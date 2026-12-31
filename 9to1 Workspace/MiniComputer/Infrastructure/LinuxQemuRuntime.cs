using System.Diagnostics;
using System.Net.Sockets;
using Haven.Application;

namespace HavenOS.Apps.MiniComputer;

/// <summary>Shared Compute owns the sandbox, process and capacity beyond the
/// operation. The supervisor must authenticate the private endpoints, reject
/// symlinks, backing chains, external data files and reused paths, and keep
/// the admitted image, executable and directory pinned through process exit.</summary>
public interface IQemuSupervisor
{
    bool HasAdmittedRuntime { get; }
    Task<IQemuReservation> ReserveAsync(MiniComputerOriginalProviderTarget target, CancellationToken token);
}

public interface IQemuReservation : IAsyncDisposable
{
    VirtualMachine Machine { get; }
    CanonicalMiniComputerAction Action { get; }
    CancellationToken Revoked { get; }
    string VerifiedExecutable { get; }
    QemuPlacement Placement { get; }
    bool IsConfirmedOff { get; }
    void DemandCurrent();
    Task LaunchAndWaitForMonitorAsync(ProcessStartInfo launch, CancellationToken token);
    void VerifyMonitorPeer(Socket connectedSocket);
}

internal sealed class LinuxQemuRuntime(IQemuSupervisor supervisor) : IQemuRuntime
{
    public bool IsAvailable => OperatingSystem.IsLinux() &&
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64 &&
        supervisor.HasAdmittedRuntime;

    public async Task<IQemuOperationLease> AcquireAsync(MiniComputerOriginalProviderTarget target, CancellationToken token)
    {
        if (!IsAvailable) throw new PlatformNotSupportedException();
        var reservation = await supervisor.ReserveAsync(target, token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            reservation.DemandCurrent();
            if (reservation.Machine != target.Original || reservation.Action != target.Action ||
                !reservation.Revoked.CanBeCanceled || !Path.IsPathFullyQualified(reservation.VerifiedExecutable))
                throw new UnauthorizedAccessException();
            return new Lease(reservation);
        }
        catch
        {
            await reservation.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class Lease(IQemuReservation reservation) : IQemuOperationLease
    {
        private int _used;
        public VirtualMachine Machine => reservation.Machine;
        public CanonicalMiniComputerAction Action => reservation.Action;
        public CancellationToken Revoked => reservation.Revoked;
        public QemuPlacement Placement { get; } = reservation.Placement;

        public async Task<Stream?> OpenPrivateMonitorAsync(CancellationToken token)
        {
            reservation.DemandCurrent();
            if (reservation.IsConfirmedOff) return null;
            return await ConnectAsync(token).ConfigureAwait(false);
        }

        public async Task<Stream> StartSupervisedAsync(IReadOnlyList<string> arguments, CancellationToken token)
        {
            reservation.DemandCurrent();
            if (Action != CanonicalMiniComputerAction.Start || !reservation.IsConfirmedOff ||
                Interlocked.Exchange(ref _used, 1) != 0 || Placement != reservation.Placement)
                throw new UnauthorizedAccessException();
            var launch = new ProcessStartInfo(reservation.VerifiedExecutable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(Placement.PrivateMonitorSocket)!
            };
            launch.Environment.Clear();
            launch.Environment["LANG"] = "C";
            foreach (var argument in arguments) launch.ArgumentList.Add(argument);
            token.ThrowIfCancellationRequested();
            reservation.DemandCurrent();
            await reservation.LaunchAndWaitForMonitorAsync(launch, token).ConfigureAwait(false);
            return await ConnectAsync(token).ConfigureAwait(false);
        }

        private async Task<Stream> ConnectAsync(CancellationToken token)
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                reservation.DemandCurrent();
                if (Placement != reservation.Placement || !Path.IsPathFullyQualified(Placement.PrivateMonitorSocket))
                    throw new UnauthorizedAccessException();
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(Placement.PrivateMonitorSocket), token).ConfigureAwait(false);
                reservation.VerifyMonitorPeer(socket);
                reservation.DemandCurrent();
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }

        public ValueTask DisposeAsync() => reservation.DisposeAsync();
    }
}
