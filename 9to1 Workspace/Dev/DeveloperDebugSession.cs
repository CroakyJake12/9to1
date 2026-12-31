using System.Globalization;
using Haven.Application;
using HavenOS.Apps.Dev.Autonomous;
using System.Text;
using System.Text.Json;

namespace HavenOS.Apps.Dev;

public sealed record DeveloperDebugVariable(string Scope, string Name, string Value, string? Type);
public sealed record DeveloperDebugPause(int Thread, string Frame, int? Line, IReadOnlyList<DeveloperDebugVariable> Variables);
public sealed record DeveloperDebugBreakpoint(int RequestedLine, bool Verified, int? BoundLine);

/// <summary>
/// Single-consumer DAP client on the host's already admitted transport. No attach, launch,
/// expression evaluation, terminal, filesystem, reverse request or arbitrary command surface.
/// Watches are projections of actual scope variables. All source lines here are one-based.
/// </summary>
public sealed class DeveloperDebugSession : IAsyncDisposable
{
    private readonly IDeveloperDebugLease lease;
    private readonly CancellationTokenSource _stop;
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly Task _reader;
    private readonly object _closeGate = new();
    private Task? _close;
    private sealed record Pending(int Sequence, string Command, TaskCompletionSource<JsonElement> Reply);
    private Pending? _pending;
    public event EventHandler? Stopped;
    public event EventHandler? Ended;
    public bool Connected => !_stop.IsCancellationRequested && !_closed;

    public DeveloperDebugSession(IDeveloperDebugLease admitted)
    {
        lease = admitted;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(admitted.Revocation);
        _reader = Task.Run(ReceiveAsync);
    }

    private const int MaxBody = 4 * 1024 * 1024;
    private int _sequence;
    private volatile bool _closed;
    private volatile int _stoppedThread = -1;
    private readonly byte[] _buffer = new byte[8192];
    private int _start, _end;
    public DeveloperToolTarget Target => lease.Target;
    public CancellationToken Revocation => lease.Revocation;
    public DeveloperDebugPause? Pause { get; private set; }
    public IReadOnlyList<DeveloperDebugBreakpoint> Breakpoints { get; private set; } = [];

    public async Task ToggleBreakpointAsync(int line, CancellationToken token)
    {
        if (line <= 0) throw new ArgumentOutOfRangeException(nameof(line));
        var lines = Breakpoints.Select(item => item.RequestedLine).ToHashSet();
        if (!lines.Remove(line)) lines.Add(line);
        var sorted = lines.Order().ToArray();
        var response = await RequestAsync("setBreakpoints", new
        {
            source = new { path = lease.SourcePath },
            breakpoints = sorted.Select(number => new { line = number }).ToArray(),
            sourceModified = false
        }, token);
        var bound = response.GetProperty("breakpoints").EnumerateArray().ToArray();
        if (bound.Length != sorted.Length) throw new InvalidDataException("The debugger did not confirm the requested breakpoints.");
        Breakpoints = bound.Select((item, i) => new DeveloperDebugBreakpoint(sorted[i],
            item.GetProperty("verified").GetBoolean(), Number(item, "line"))).ToArray();
    }

    public async Task RefreshAsync(CancellationToken token)
    {
        Pause = null;
        var threads = await RequestAsync("threads", new { }, token);
        var ids = threads.GetProperty("threads").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToArray();
        if (ids.Length == 0) return;
        var stopped = _stoppedThread;
        var threadId = ids.Contains(stopped) ? stopped : ids[0];
        var trace = await RequestAsync("stackTrace", new { threadId, startFrame = 0, levels = 1 }, token);
        var frames = trace.GetProperty("stackFrames");
        if (frames.GetArrayLength() == 0) return;
        var frame = frames[0];
        var scopes = await RequestAsync("scopes", new { frameId = frame.GetProperty("id").GetInt32() }, token);
        var variables = new List<DeveloperDebugVariable>();
        foreach (var scope in scopes.GetProperty("scopes").EnumerateArray().Take(12))
        {
            if (scope.TryGetProperty("expensive", out var expensive) && expensive.ValueKind == JsonValueKind.True) continue;
            if (Number(scope, "variablesReference") is not int reference || reference <= 0) continue;
            var data = await RequestAsync("variables", new { variablesReference = reference, start = 0, count = 100 }, token);
            foreach (var item in data.GetProperty("variables").EnumerateArray().Take(100))
            {
                var name = Text(item, "name");
                var raw = Text(item, "value");
                var value = DeveloperWorkforceRedaction.ContainsSecret(name + "=" + raw)
                    ? "Hidden" : SensitiveTextRedactor.Redact(raw, 1024);
                variables.Add(new(Text(scope, "name"), name, value, Text(item, "type")));
            }
        }
        var here = frame.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object &&
            string.Equals(Text(source, "path"), lease.SourcePath, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        Pause = new(threadId, Text(frame, "name"), here ? Number(frame, "line") : null, variables);
    }

    public async Task ResumeAsync(bool step, CancellationToken token)
    {
        if (Pause is not { } pause) throw new InvalidOperationException("Refresh the stopped thread first.");
        Pause = null;
        _stoppedThread = -1;
        await RequestAsync(step ? "next" : "continue", new { threadId = pause.Thread }, token);
    }

    private static string Text(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static int? Number(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var result) ? result : null;

    private async Task<JsonElement> RequestAsync(string command, object arguments, CancellationToken caller)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _stop.Token);
        linked.CancelAfter(TimeSpan.FromSeconds(12));
        var token = linked.Token;
        var seq = Interlocked.Increment(ref _sequence);
        var pending = new Pending(seq, command, new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (Interlocked.CompareExchange(ref _pending, pending, null) is not null)
            throw new InvalidOperationException("The debugger is processing another request.");
        try
        {
            await SendAsync(new { seq, type = "request", command, arguments }, token).ConfigureAwait(false);
            return await pending.Reply.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally { Interlocked.CompareExchange(ref _pending, null, pending); }
    }

    private async Task ReceiveAsync()
    {
        var token = _stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await ReadMessageAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Volatile.Read(ref _pending)?.Reply.TrySetException(error);
            if (error is not (IOException or JsonException or InvalidDataException) && !_closed) throw;
        }
        finally
        {
            _stop.Cancel();
            if (!_closed) Ended?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task ReadMessageAsync(CancellationToken token)
    {
        using var document = await ReadAsync(token);
        var message = document.RootElement;
        switch (Text(message, "type"))
        {
            case "event":
                switch (Text(message, "event"))
                {
                    case "stopped":
                        if (message.TryGetProperty("body", out var body)) _stoppedThread = Number(body, "threadId") ?? -1;
                        Stopped?.Invoke(this, EventArgs.Empty);
                        break;
                    case "continued": _stoppedThread = -1; Pause = null; break;
                    case "terminated" or "exited": throw new EndOfStreamException("The debug session ended.");
                }
                break;
            case "request":
                await SendAsync(new { seq = Interlocked.Increment(ref _sequence), type = "response",
                    request_seq = message.GetProperty("seq").GetInt32(), command = Text(message, "command"),
                    success = false, message = "Reverse requests are unavailable." }, token);
                break;
            case "response":
                var pending = Volatile.Read(ref _pending);
                if (pending is null || Number(message, "request_seq") != pending.Sequence || Text(message, "command") != pending.Command)
                    throw new InvalidDataException("Unexpected debugger reply.");
                if (!message.GetProperty("success").GetBoolean())
                    pending.Reply.TrySetException(new InvalidOperationException("The debugger refused the operation. Check whether the target is paused."));
                else pending.Reply.TrySetResult(message.TryGetProperty("body", out var result) ? result.Clone() : default);
                break;
            default: throw new InvalidDataException("Unexpected debugger message.");
        }
    }

    private async Task SendAsync(object message, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        if (body.Length > MaxBody) throw new InvalidDataException("Debugger request too large.");
        var header = Encoding.ASCII.GetBytes(FormattableString.Invariant($"Content-Length: {body.Length}\r\n\r\n"));
        await _writes.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await lease.Requests.WriteAsync(header, token).ConfigureAwait(false);
            await lease.Requests.WriteAsync(body, token).ConfigureAwait(false);
            await lease.Requests.FlushAsync(token).ConfigureAwait(false);
        }
        finally { _writes.Release(); }
    }

    private async Task<JsonDocument> ReadAsync(CancellationToken token)
    {
        var header = new StringBuilder();
        var length = -1;
        var count = 0;
        while (true)
        {
            if (++count > 8192) throw new InvalidDataException("Debugger header too large.");
            if (_start == _end)
            {
                _start = 0;
                _end = await lease.Responses.ReadAsync(_buffer, token);
                if (_end == 0) throw new EndOfStreamException();
            }
            var ch = (char)_buffer[_start++];
            if (ch != '\n') { header.Append(ch); continue; }
            var field = header.ToString().Trim();
            header.Clear();
            if (field.Length == 0) break;
            const string name = "Content-Length:";
            if (field.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                (length >= 0 || !int.TryParse(field.AsSpan(name.Length).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out length)))
                throw new InvalidDataException("Invalid debugger content length.");
        }
        if (length is <= 0 or > MaxBody) throw new InvalidDataException("Invalid debugger payload size.");
        var bytes = new byte[length];
        var buffered = Math.Min(length, _end - _start);
        _buffer.AsMemory(_start, buffered).CopyTo(bytes);
        _start += buffered;
        await lease.Responses.ReadExactlyAsync(bytes.AsMemory(buffered), token);
        return JsonDocument.Parse(bytes);
    }

    public ValueTask DisposeAsync()
    {
        lock (_closeGate) return new(_close ??= CloseAsync());
    }

    private async Task CloseAsync()
    {
        _closed = true;
        Pause = null;
        Breakpoints = [];
        _stop.Cancel();
        try { await lease.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            try { await _reader.ConfigureAwait(false); }
            finally { _writes.Dispose(); _stop.Dispose(); }
        }
    }
}
