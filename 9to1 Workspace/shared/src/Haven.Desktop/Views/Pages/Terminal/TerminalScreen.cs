using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Avalonia.Input;
using Avalonia.Threading;
using Haven.Application;

namespace Haven.Desktop.Views.Pages.Terminal;

/// <summary>One UI-thread libvterm screen per live or disconnected session. Neither
/// scrollback nor raw terminal input is published to the shell or activity hub.</summary>
internal sealed class TerminalScreen : IAsyncDisposable
{
    private readonly ITerminalInteractiveSession _session;
    private readonly Func<bool> _allowed;
    private readonly Action _changed;
    private readonly Action _sessionChanged;
    private readonly Action<string> _report;
    private readonly CancellationTokenSource _stop;
    private readonly Channel<byte[]> _input = Channel.CreateBounded<byte[]>(256);
    private readonly Task _writer;
    private readonly History _retain;
    private readonly Queue<string> _lines = new();
    private readonly byte[] _response = new byte[4096];
    private IntPtr _handle;
    private int _pending;
    private int _offset;
    private bool _closed;
    private bool _failed;

    public TerminalSessionMetadata Metadata => _session.Metadata;
    public bool Readable => !_closed && _allowed();
    public bool Live => !_closed && !_failed && !_stop.IsCancellationRequested &&
        _session.Mode == TerminalSessionMode.Command && _allowed() &&
        Metadata.State == TerminalSessionLifecycleState.Ready;
    public int Columns { get; private set; } = 80;
    public int Rows { get; private set; } = 25;
    public uint[] Frame { get; private set; } = new uint[80 * 25 * 9];
    public int Cursor { get; private set; }
    public int Offset => _offset;
    public string[] HistoryLines => _lines.Skip(Math.Max(0, _lines.Count - _offset)).Take(Rows).ToArray();

    public TerminalScreen(ITerminalInteractiveSession session, CancellationToken revocation, Func<bool> allowed,
        Action changed, Action sessionChanged, Action<string> report)
    {
        _session = session;
        _allowed = allowed;
        _changed = changed;
        _sessionChanged = sessionChanged;
        _report = report;
        _retain = Retain;
        _handle = nine_open(_retain);
        if (_handle == IntPtr.Zero) throw new InvalidOperationException();
        _stop = CancellationTokenSource.CreateLinkedTokenSource(revocation);
        _writer = WriteAsync();
        session.OutputReceived += Receive;
        session.MetadataChanged += StateChanged;
    }

    private void Retain(IntPtr data, int count)
    {
        if (count is < 0 or > 3072) return;
        var line = new StringBuilder(count);
        for (var i = 0; i < count; i++)
            if (Rune.TryCreate(Marshal.ReadInt32(data, i * 4), out var rune)) line.Append(rune.ToString());
        if (_lines.Count >= 2048) _lines.Dequeue();
        _lines.Enqueue(line.ToString().TrimEnd());
        if (_offset > 0) _offset = Math.Min(_offset + 1, _lines.Count);
    }

    private void StateChanged(object? sender, TerminalSessionMetadata metadata) =>
        Dispatcher.UIThread.Post(() => { if (!_closed) _sessionChanged(); });

    private void Receive(object? sender, TerminalSessionOutput output)
    {
        if (output.SessionId != Metadata.SessionId || output.RawBytes is not { } bytes || bytes.IsEmpty) return;
        if (Interlocked.Add(ref _pending, bytes.Length) > 4 * 1024 * 1024)
        {
            Interlocked.Add(ref _pending, -bytes.Length);
            if (!_stop.IsCancellationRequested)
            {
                _stop.Cancel();
                Dispatcher.UIThread.Post(() => Fail("Output exceeded the display limit. Open a new session."));
            }
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Add(ref _pending, -bytes.Length);
            if (_closed || _stop.IsCancellationRequested || !_allowed()) return;
            nine_feed(_handle, bytes.ToArray(), bytes.Length);
            DrainResponses();
            _changed();
        }, DispatcherPriority.Background);
    }

    public void Snapshot()
    {
        if (!_closed) Cursor = nine_frame(_handle, Frame, Frame.Length);
    }

    public async Task ResizeAsync(int columns, int rows)
    {
        if (!Live || (Columns == columns && Rows == rows)) return;
        Columns = columns;
        Rows = rows;
        Frame = new uint[columns * rows * 9];
        nine_resize(_handle, rows, columns);
        try { await _session.ResizeAsync((ushort)columns, (ushort)rows, _stop.Token); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception) { Fail("The shell disconnected while resizing."); }
    }

    public void Scroll(int delta)
    {
        _offset = Math.Clamp(_offset + delta, 0, _lines.Count);
        _changed();
        _report(ScrollStatus);
    }

    public string ScrollStatus => _offset > 0
        ? _offset == 1 ? "1 line back" : $"{_offset} lines back"
        : Live ? "Latest output · Ctrl+C interrupts the foreground process." : "Shell closed · Scrollback is still available.";

    public void Clear()
    {
        _lines.Clear();
        Scroll(0);
    }

    public void Find(string query)
    {
        if (query.Length == 0) { _report("Enter text to search earlier lines."); return; }
        var lines = _lines.ToArray();
        for (var i = 1; i <= lines.Length; i++)
        {
            var offset = (_offset + i - 1) % lines.Length + 1;
            if (!lines[^offset].Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            _offset = offset;
            _changed();
            _report($"Match on the first visible line · {ScrollStatus}");
            return;
        }
        _report("No match in retained scrollback.");
    }

    public string[] VisibleLines()
    {
        Snapshot();
        var lines = new string[Rows];
        var history = HistoryLines;
        history.CopyTo(lines, 0);
        for (var row = history.Length; row < Rows; row++)
        {
            var line = new StringBuilder();
            for (var column = 0; column < Columns; column++)
            {
                var index = ((row - history.Length) * Columns + column) * 9;
                if (Frame[index] == uint.MaxValue) continue;
                if (Frame[index] == 0) line.Append(' ');
                for (var i = 0; i < 6 && Frame[index + i] != 0; i++)
                    if (Rune.TryCreate((int)Frame[index + i], out var rune)) line.Append(rune.ToString());
            }
            lines[row] = line.ToString().TrimEnd();
        }
        return lines;
    }

    public void Paste(string text)
    {
        if (!Live || text.Length == 0) return;
        if (text.Length > 16384 || text.Any(char.IsControl) || text.Contains('\u2028') || text.Contains('\u2029'))
        {
            _report("Paste one line of plain text at a time.");
            return;
        }
        nine_paste(_handle, 1);
        var prefix = _response[..nine_read(_handle, _response, _response.Length)];
        nine_paste(_handle, 0);
        var suffix = _response[..nine_read(_handle, _response, _response.Length)];
        Send([.. prefix, .. Encoding.UTF8.GetBytes(text), .. suffix]);
    }

    public bool KeyDown(Key key, KeyModifiers mods)
    {
        if (mods == KeyModifiers.Shift && key is Key.PageUp or Key.PageDown)
        {
            Scroll((key == Key.PageUp ? 1 : -1) * (Rows - 1));
            return true;
        }
        if (!Live) return false;
        if (mods.HasFlag(KeyModifiers.Control) && (int)key >= (int)Key.A && (int)key <= (int)Key.Z)
        {
            Send([(byte)((int)key - (int)Key.A + 1)]);
            return true;
        }
        int code = key switch
        {
            Key.Enter => 1, Key.Tab => 2, Key.Back => 3, Key.Escape => 4,
            Key.Up => 5, Key.Down => 6, Key.Left => 7, Key.Right => 8,
            Key.Insert => 9, Key.Delete => 10, Key.Home => 11, Key.End => 12,
            Key.PageUp => 13, Key.PageDown => 14,
            _ when (int)key >= (int)Key.F1 && (int)key <= (int)Key.F12 => 257 + (int)key - (int)Key.F1,
            _ => 0
        };
        if (code == 0) return false;
        var flags = (mods.HasFlag(KeyModifiers.Shift) ? 1 : 0) |
                    (mods.HasFlag(KeyModifiers.Alt) ? 2 : 0) |
                    (mods.HasFlag(KeyModifiers.Control) ? 4 : 0);
        nine_key(_handle, code, flags);
        DrainResponses();
        return true;
    }

    private void DrainResponses()
    {
        int length;
        while ((length = nine_read(_handle, _response, _response.Length)) > 0)
            Send(_response[..length]);
    }

    public void Send(byte[] input)
    {
        if (!Live || input.Length == 0) return;
        if (_offset != 0) Scroll(-_offset);
        if (!_input.Writer.TryWrite(input)) Fail("Input stalled. Open a new session.");
    }

    private async Task WriteAsync()
    {
        try
        {
            await foreach (var bytes in _input.Reader.ReadAllAsync(_stop.Token))
            {
                if (!Live) break;
                await _session.SendInputAsync(bytes, _stop.Token);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception) { Fail("The shell stopped accepting input."); }
    }

    private void Fail(string message)
    {
        if (_closed || _failed) return;
        _failed = true;
        _stop.Cancel();
        _report(message);
        _changed();
        _ = RetireAsync();
    }

    private Task? _retiring;
    private Task RetireAsync() => _retiring ??= StopAsync();
    private async Task StopAsync()
    {
        try { await _session.DisposeAsync(); }
        catch (Exception) { _report("Could not confirm that the shell closed."); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _session.OutputReceived -= Receive;
        _session.MetadataChanged -= StateChanged;
        _stop.Cancel();
        _input.Writer.TryComplete();
        nine_close(_handle);
        GC.KeepAlive(_retain);
        _lines.Clear();
        Array.Clear(Frame);
        try { await Task.WhenAll(RetireAsync(), _writer); }
        finally { _stop.Dispose(); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void History(IntPtr text, int count);
    private const string Library = "nine_terminal";
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    [DllImport(Library)] private static extern IntPtr nine_open(History callback);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    [DllImport(Library)] private static extern void nine_close(IntPtr display);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    [DllImport(Library)] private static extern void nine_resize(IntPtr display, int rows, int cols);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    [DllImport(Library)] private static extern void nine_feed(IntPtr display, byte[] bytes, int count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    [DllImport(Library)] private static extern int nine_read(IntPtr display, [Out] byte[] bytes, int size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    [DllImport(Library)] private static extern void nine_paste(IntPtr display, int begin);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    [DllImport(Library)] private static extern void nine_key(IntPtr display, int key, int modifiers);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    [DllImport(Library)] private static extern int nine_frame(IntPtr display, [Out] uint[] cells, int capacity);
}
