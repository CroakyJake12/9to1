using System.Buffers.Binary;
using System.Text;

namespace HavenOS.Apps.MiniComputer;

/// <summary>RFB 3.8 on an authenticated, owner-supplied private guest stream only.
/// The caller never supplies a host, socket path, password or monitor command.
/// The single reader consumes the framebuffer before requesting another update.</summary>
public sealed class GuestFramebuffer : IAsyncDisposable
{
    private readonly IGuestConsoleLease _lease;
    private readonly CancellationTokenSource _stop;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly SemaphoreSlim _read = new(1, 1);
    private readonly Stream _stream;
    private byte[] _pixels = [];
    private int _width, _height, _closed;
    private bool _full = true;
    public bool CanControl => _lease.Action == GuestConsoleAction.Control && !_stop.IsCancellationRequested;
    public VirtualMachineId MachineId => _lease.Machine.VMID;

    private GuestFramebuffer(IGuestConsoleLease lease)
    {
        _lease = lease;
        _stream = lease.Transport;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(lease.Revoked);
    }

    /// <summary>Takes custody of the reservation and its private viewer lease.</summary>
    public static async Task<GuestFramebuffer> ConnectAsync(IGuestConsoleReservation reservation, CancellationToken token)
    {
        var lease = await PrivateGuestConsole.OpenAsync(reservation, token).ConfigureAwait(false);
        var display = new GuestFramebuffer(lease);
        try
        {
            if (lease.Action is not (GuestConsoleAction.View or GuestConsoleAction.Control)) throw new UnauthorizedAccessException();
            lease.DemandCurrent();
            using var start = CancellationTokenSource.CreateLinkedTokenSource(token, lease.Revoked);
            start.CancelAfter(TimeSpan.FromSeconds(10));
            await display.NegotiateAsync(start.Token).ConfigureAwait(false);
            return display;
        }
        catch
        {
            await display.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task NegotiateAsync(CancellationToken token)
    {
        var version = await ReadAsync(12, token).ConfigureAwait(false);
        if (Encoding.ASCII.GetString(version) != "RFB 003.008\n") throw new InvalidDataException();
        await WriteAsync(version, token).ConfigureAwait(false);
        var count = (await ReadAsync(1, token).ConfigureAwait(false))[0];
        // No password negotiation: accept only the single private transport
        // mode provisioned by this provider, never downgrade another endpoint.
        if (count != 1 || (await ReadAsync(1, token).ConfigureAwait(false))[0] != 1)
            throw new UnauthorizedAccessException();
        await WriteAsync([1], token).ConfigureAwait(false);
        if (U32(await ReadAsync(4, token).ConfigureAwait(false), 0) != 0) throw new UnauthorizedAccessException();
        await WriteAsync([1], token).ConfigureAwait(false); // Shared viewer. Never evict another controller.
        var init = await ReadAsync(24, token).ConfigureAwait(false);
        Resize(U16(init, 0), U16(init, 2));
        await DiscardAsync(U32(init, 20), token).ConfigureAwait(false);
        await WriteAsync([0,0,0,0, 32,24,0,1, 0,255,0,255,0,255,16,8,0,0,0,0], token).ConfigureAwait(false);
        await WriteAsync([2,0,0,2, 0,0,0,0, 255,255,255,33], token).ConfigureAwait(false); // Raw, DesktopSize
    }

    private void Resize(int width, int height)
    {
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || width * height > 9_000_000)
            throw new InvalidDataException("Unsupported guest display size.");
        Array.Clear(_pixels);
        _pixels = new byte[width * height * 4];
        _width = width;
        _height = height;
        _full = true;
    }

    public async Task ReadFrameAsync(Action<int, int, ReadOnlyMemory<byte>> consume, CancellationToken token, bool incremental = true)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        token = linked.Token;
        await _read.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var request = new byte[10];
            request[0] = 3;
            request[1] = _full || !incremental ? (byte)0 : (byte)1;
            Put16(request, 6, _width);
            Put16(request, 8, _height);
            await WriteAsync(request, token).ConfigureAwait(false);
            _full = false;
            for (var n = 0; n < 128; n++)
            {
                var message = (await ReadAsync(1, token).ConfigureAwait(false))[0];
                if (message == 2) continue; // Bell
                if (message == 3)
                {
                    var header = await ReadAsync(7, token).ConfigureAwait(false);
                    await DiscardAsync(U32(header, 3), token).ConfigureAwait(false);
                    continue; // Never bridge the guest clipboard to the host.
                }
                if (message != 0) throw new InvalidDataException();
                var count = U16(await ReadAsync(3, token).ConfigureAwait(false), 1);
                if (count > 4096) throw new InvalidDataException();
                var budget = 2 * _width * _height;
                for (var i = 0; i < count; i++)
                {
                    var rect = await ReadAsync(12, token).ConfigureAwait(false);
                    int x = U16(rect, 0), y = U16(rect, 2), w = U16(rect, 4), h = U16(rect, 6);
                    var encoding = U32(rect, 8);
                    if (encoding == unchecked((uint)-223) && i == count - 1) { Resize(w, h); break; }
                    if (encoding != 0 || x + w > _width || y + h > _height || w == 0 || h == 0 ||
                        (budget -= w * h) < 0) throw new InvalidDataException();
                    for (var row = y; row < y + h; row++)
                        await _stream.ReadExactlyAsync(_pixels.AsMemory((row * _width + x) * 4, w * 4), token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                _lease.DemandCurrent();
                if (!_full) consume(_width, _height, _pixels);
                return;
            }
            throw new InvalidDataException();
        }
        catch { _stop.Cancel(); throw; }
        finally { _read.Release(); }
    }

    public Task KeyAsync(uint keysym, bool down, CancellationToken token)
    {
        if (!CanControl || keysym == 0) throw new UnauthorizedAccessException();
        var bytes = new byte[8];
        bytes[0] = 4;
        bytes[1] = down ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), keysym);
        return WriteAsync(bytes, token);
    }

    public Task PointerAsync(int x, int y, byte buttons, CancellationToken token)
    {
        if (!CanControl || x < 0 || y < 0 || x >= _width || y >= _height || buttons > 31)
            throw new UnauthorizedAccessException();
        var bytes = new byte[6];
        bytes[0] = 5;
        bytes[1] = buttons;
        Put16(bytes, 2, x);
        Put16(bytes, 4, y);
        return WriteAsync(bytes, token);
    }

    private async Task WriteAsync(byte[] bytes, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, token);
        linked.CancelAfter(TimeSpan.FromSeconds(5));
        await _write.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            _lease.DemandCurrent();
            linked.Token.ThrowIfCancellationRequested();
            await _stream.WriteAsync(bytes, linked.Token).ConfigureAwait(false);
            await _stream.FlushAsync(linked.Token).ConfigureAwait(false);
        }
        catch { _stop.Cancel(); throw; }
        finally { _write.Release(); }
    }

    private async Task<byte[]> ReadAsync(int count, CancellationToken token)
    {
        var bytes = new byte[count];
        await _stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes;
    }

    private async Task DiscardAsync(uint count, CancellationToken token)
    {
        if (count > 1048576) throw new InvalidDataException();
        var bytes = await ReadAsync((int)count, token).ConfigureAwait(false);
        Array.Clear(bytes);
    }

    private static ushort U16(byte[] bytes, int index) => BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(index));
    private static uint U32(byte[] bytes, int index) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(index));
    private static void Put16(byte[] bytes, int index, int value) =>
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(index), checked((ushort)value));

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _stop.Cancel();
        await _read.WaitAsync().ConfigureAwait(false);
        await _write.WaitAsync().ConfigureAwait(false);
        Array.Clear(_pixels);
        _pixels = [];
        _stop.Dispose();
        await _lease.DisposeAsync().ConfigureAwait(false);
    }
}
