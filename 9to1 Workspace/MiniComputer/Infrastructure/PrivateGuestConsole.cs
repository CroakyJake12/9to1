using System.Net.Sockets;

namespace HavenOS.Apps.MiniComputer;

/// <summary>A single-use grant issued against the selected guest and current
/// actor, never a host desktop or guest filesystem grant. The issuer checks
/// revocation, the exact operation, ownership and the private socket peer.</summary>
public interface IGuestConsoleReservation : IAsyncDisposable
{
    VirtualMachine Machine { get; }
    GuestConsoleAction Action { get; }
    CancellationToken Revoked { get; }
    string PrivateEndpoint { get; }
    void Consume();
    void DemandCurrent();
    void VerifyGuestPeer(Socket socket);
    Task RecordSnapshotAsync(Snapshot snapshot, CancellationToken token);
}

internal static class PrivateGuestConsole
{
    /// <summary>Takes custody of the reservation, including failed connections.</summary>
    public static async Task<IGuestConsoleLease> OpenAsync(IGuestConsoleReservation reservation, CancellationToken token)
    {
        Socket? socket = null;
        try
        {
            if (!OperatingSystem.IsLinux() || !reservation.Revoked.CanBeCanceled ||
                reservation.Machine.ProviderID != QemuKvmProvider.Identity ||
                !Path.IsPathFullyQualified(reservation.PrivateEndpoint))
                throw new UnauthorizedAccessException();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, reservation.Revoked);
            linked.CancelAfter(TimeSpan.FromSeconds(10));
            linked.Token.ThrowIfCancellationRequested();
            reservation.Consume();
            socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(reservation.PrivateEndpoint), linked.Token).ConfigureAwait(false);
            reservation.VerifyGuestPeer(socket);
            reservation.DemandCurrent();
            return new Lease(reservation, new NetworkStream(socket, ownsSocket: true));
        }
        catch
        {
            socket?.Dispose();
            await reservation.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class Lease(IGuestConsoleReservation reservation, Stream stream) : IGuestSnapshotLease
    {
        public VirtualMachine Machine { get; } = reservation.Machine;
        public GuestConsoleAction Action { get; } = reservation.Action;
        public CancellationToken Revoked { get; } = reservation.Revoked;
        public Stream Transport => stream;
        private int _closed;

        public void DemandCurrent()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
            Revoked.ThrowIfCancellationRequested();
            if (reservation.Machine != Machine || reservation.Action != Action || reservation.Revoked != Revoked)
                throw new UnauthorizedAccessException();
            reservation.DemandCurrent();
        }

        public Task RecordAsync(Snapshot snapshot, CancellationToken token)
        {
            DemandCurrent();
            if (Action != GuestConsoleAction.Snapshot || snapshot.VMID != Machine.VMID)
                throw new UnauthorizedAccessException();
            return reservation.RecordSnapshotAsync(snapshot, token);
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { await stream.DisposeAsync().ConfigureAwait(false); }
            finally { await reservation.DisposeAsync().ConfigureAwait(false); }
        }
    }
}
