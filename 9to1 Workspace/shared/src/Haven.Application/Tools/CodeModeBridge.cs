using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Haven.Application;

/// <summary>Per-run capability socket. A private loopback endpoint lives inside the
/// sandbox's network namespace. Only the job's SDK directory is bound into it.</summary>
internal sealed class CodeModeBridge : IAsyncDisposable
{
    private readonly PlatformToolInvocation _invocation;
    private readonly ChatActionDeadline _cutoff;
    private readonly CancellationTokenSource _stop;
    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private Task _loop = Task.CompletedTask;
    internal string DirectoryPath { get; } = Path.Combine("/tmp", "9to1-mcp-" + Guid.NewGuid().ToString("N"));

    private CodeModeBridge(PlatformToolInvocation invocation, TimeSpan timeout, CancellationToken cancellation)
    {
        _invocation = invocation;
        _cutoff = new(timeout, invocation.Deadline);
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
    }

    internal static async Task<CodeModeBridge> OpenAsync(PlatformToolInvocation invocation, string script,
        TimeSpan timeout, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Code Mode requires an isolated Linux runtime.");
        var bridge = new CodeModeBridge(invocation, timeout, token);
        try
        {
            var root = bridge.DirectoryPath;
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await File.WriteAllTextAsync(Path.Combine(root, "ninetoone_mcp.py"), PythonModule, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(root, "task.py"), script, token).ConfigureAwait(false);
            bridge._listener.Bind(new UnixDomainSocketEndPoint(Path.Combine(root, "bridge.sock")));
            bridge._listener.Listen(8);
            bridge._loop = bridge.ServeAsync(bridge._stop.Token);
            return bridge;
        }
        catch
        {
            await bridge.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task ServeAsync(CancellationToken token)
    {
        // Admit a bounded number of clients. Read each complete request in
        // arrival order and serialize effects. The same independent observations
        // as ordinary Chat may overtake a pending approval.
        var pending = new List<Task>();
        var previous = Task.CompletedTask;
        try
        {
            for (var count = 0; count < 64; count++)
            {
                if (pending.Count >= 6)
                {
                    var finished = await Task.WhenAny(pending).ConfigureAwait(false);
                    pending.Remove(finished);
                    await finished.ConfigureAwait(false);
                }
                var client = await _listener.AcceptAsync(token).ConfigureAwait(false);
                NetworkStream stream;
                try { stream = new NetworkStream(client, ownsSocket: true); }
                catch { client.Dispose(); throw; }
                JsonElement frame;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    frame = await ReadFrameAsync(stream, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    error is InvalidDataException or JsonException or IOException or OperationCanceledException)
                {
                    await using (stream)
                        await ReportFailureAsync(stream, "Invalid or incomplete Code Mode request.", token).ConfigureAwait(false);
                    continue;
                }
                catch { await stream.DisposeAsync().ConfigureAwait(false); throw; }
                var independent = frame.TryGetProperty("kind", out var mode) && mode.ValueKind == JsonValueKind.String &&
                    (mode.GetString() is "discover" or "schema" ||
                        mode.ValueEquals("call") && frame.TryGetProperty("tool", out var tool) &&
                        tool.ValueKind == JsonValueKind.String && ChatToolRound.IsIndependent(tool.GetString()!));
                var work = RespondAsync(stream, frame, independent ? Task.CompletedTask : previous, token);
                pending.Add(work);
                if (!independent) previous = work;
            }
        }
        finally
        {
            _listener.Dispose();
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    private static async Task<JsonElement> ReadFrameAsync(NetworkStream stream, CancellationToken token)
    {
        using var data = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var n = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (n == 0) break;
            if (data.Length + n > 65536) throw new InvalidDataException("Code Mode request too large.");
            data.Write(buffer, 0, n);
        }
        using var document = JsonDocument.Parse(data.ToArray(),
            new JsonDocumentOptions { MaxDepth = 24, AllowDuplicateProperties = false });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Code Mode needs an object.");
        return document.RootElement.Clone();
    }

    private async Task RespondAsync(NetworkStream stream, JsonElement frame, Task prerequisite, CancellationToken token)
    {
        await using (stream)
        {
            await prerequisite.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            try
            {
                var response = await HandleAsync(frame, token).ConfigureAwait(false);
                await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(response), token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                await ReportFailureAsync(stream, SensitiveTextRedactor.Redact(error.Message, 400), token).ConfigureAwait(false);
            }
        }
    }

    private static async Task ReportFailureAsync(NetworkStream stream, string error, CancellationToken token)
    {
        try { await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new { ok = false, error }), token).ConfigureAwait(false); }
        catch (IOException) { /* The script has closed its end. Never repeat an effect. */ }
    }

    private async Task<object> HandleAsync(JsonElement request, CancellationToken token)
    {
        var kind = request.GetProperty("kind").GetString();
        var register = _invocation.Register;
        if (kind == "discover") return new { ok = true, overview = register.Overview() };
        var name = request.GetProperty("tool").GetString() ?? "";
        if (!register.Contains(name)) return new { ok = false, error = "Unavailable in this turn." };
        if (kind == "schema") return new { ok = true, schema = register.Schema(name) };
        if (kind != "call" || PlatformToolRuntime.CapabilityFor(name) == "dulche-sandbox" || name is "assign_task" or OriginalQuestionToolCandidate.ToolName)
            return new { ok = false, error = "Nested sandbox, question and delegation calls are unavailable." };
        var args = request.GetProperty("arguments").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        var call = new OllamaToolCall(name, args, "nested-" + Guid.NewGuid().ToString("N"));
        if (!register.AcceptsNested(call)) return new { ok = false, error = "Check the tool schema and argument types." };
        if (_cutoff.Remaining(TimeSpan.MaxValue) <= TimeSpan.Zero)
            return new { ok = false, error = "This Code Mode command has no remaining time." };
        var result = await _invocation.Nested(call, token, _cutoff).ConfigureAwait(false);
        return new { ok = result.Activity.Succeeded,
            summary = SensitiveTextRedactor.Redact(result.Activity.Detail, 1200),
            output = SensitiveTextRedactor.Redact(result.Output, 65_536) };
    }

    public async ValueTask DisposeAsync()
    {
        var cancellation = _stop.CancelAsync();
        var failures = new List<Exception>();
        try { _listener.Dispose(); } catch (Exception failure) { failures.Add(failure); }
        try { await cancellation.ConfigureAwait(false); }
        catch (Exception failure) { failures.Add(cancellation.Exception ?? failure); }
        try { await _loop.ConfigureAwait(false); }
        catch (Exception stopped) when (_stop.IsCancellationRequested &&
            (stopped is ObjectDisposedException || stopped is OperationCanceledException && _loop.IsCanceled ||
                stopped is SocketException { SocketErrorCode: SocketError.OperationAborted or SocketError.Interrupted })) { }
        catch (Exception failure) { failures.Add(_loop.Exception ?? failure); }
        _stop.Dispose();
        try { if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true); }
        catch (Exception failure) { failures.Add(failure); }
        if (failures.Count != 0) throw new AggregateException("Code Mode could not finish closing.", failures);
    }

    private const string PythonModule = """
        import http.client, http.server, json, socket, threading
        from concurrent.futures import ThreadPoolExecutor

        class _Relay(http.server.BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass
            def do_POST(self):
                size = int(self.headers.get('Content-Length', '0'))
                if self.path != '/tools' or not 0 < size <= 65536:
                    self.send_error(400)
                    return
                with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as upstream:
                    upstream.settimeout(310)
                    upstream.connect('/run/9to1/bridge.sock')
                    upstream.sendall(self.rfile.read(size))
                    upstream.shutdown(socket.SHUT_WR)
                    data = upstream.makefile('rb').read()
                self.send_response(200)
                self.send_header('Content-Type', 'application/json')
                self.send_header('Content-Length', str(len(data)))
                self.end_headers()
                self.wfile.write(data)

        _server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), _Relay)
        threading.Thread(target=_server.serve_forever, daemon=True).start()

        def _post(kind, **fields):
            client = http.client.HTTPConnection(*_server.server_address, timeout=310)
            try:
                client.request('POST', '/tools', json.dumps(dict(kind=kind, **fields)).encode())
                return json.loads(client.getresponse().read())
            finally:
                client.close()

        def discover():
            return _post('discover')

        def schema(tool):
            return _post('schema', tool=tool)

        def call(tool, **arguments):
            return _post('call', tool=tool, arguments=arguments)

        def call_parallel(invocations, max_workers=6):
            with ThreadPoolExecutor(max_workers=max(1, min(6, max_workers))) as pool:
                jobs = [pool.submit(call, name, **(args or {})) for name, args in invocations]
                return [job.result() for job in jobs]
        """;
}
