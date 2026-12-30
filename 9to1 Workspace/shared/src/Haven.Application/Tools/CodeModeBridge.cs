using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Haven.Application;

/// <summary>Per-run capability socket. A private loopback endpoint lives inside the
/// sandbox's network namespace. Only the job's SDK directory is bound into it.</summary>
internal sealed class CodeModeBridge : IAsyncDisposable
{
    private readonly PlatformToolInvocation _invocation;
    private readonly CancellationTokenSource _stop;
    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private Task _loop = Task.CompletedTask;
    internal string DirectoryPath { get; } = Path.Combine("/tmp", "9to1-mcp-" + Guid.NewGuid().ToString("N"));

    private CodeModeBridge(PlatformToolInvocation invocation, CancellationToken cancellation)
    {
        _invocation = invocation;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
    }

    internal static async Task<CodeModeBridge> OpenAsync(PlatformToolInvocation invocation, string script, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Code Mode requires an isolated Linux runtime.");
        var bridge = new CodeModeBridge(invocation, token);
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
        // Serialize nested effects, including permission publication. Bound both
        // the number of requests and the size of each frame.
        for (var count = 0; count < 64; count++)
        {
            using var client = await _listener.AcceptAsync(token).ConfigureAwait(false);
            await using var stream = new NetworkStream(client);
            try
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
                var response = await HandleAsync(document.RootElement, token).ConfigureAwait(false);
                await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(response), token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                try
                {
                    await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        ok = false, error = SensitiveTextRedactor.Redact(ex.Message, 400)
                    }), token).ConfigureAwait(false);
                }
                catch (IOException) { }
            }
        }
        _listener.Dispose();
    }

    private async Task<object> HandleAsync(JsonElement request, CancellationToken token)
    {
        var kind = request.GetProperty("kind").GetString();
        var register = _invocation.Register;
        if (kind == "discover") return new { ok = true, overview = register.Overview() };
        var name = request.GetProperty("tool").GetString() ?? "";
        if (!register.Contains(name)) return new { ok = false, error = "Unavailable in this turn." };
        if (kind == "schema") return new { ok = true, schema = register.Schema(name) };
        if (kind != "call" || PlatformToolRuntime.CapabilityFor(name) == "dulche-sandbox" || name is "assign_task" or "ask_user")
            return new { ok = false, error = "Nested sandbox, question and delegation calls are unavailable." };
        var args = request.GetProperty("arguments").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        var call = new OllamaToolCall(name, args, "nested-" + Guid.NewGuid().ToString("N"));
        var result = await _invocation.InvokeNestedAsync(call, token).ConfigureAwait(false);
        return new { ok = result.Activity.Succeeded, summary = result.Activity.Detail, output = result.Output };
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Dispose();
        try { await _loop.ConfigureAwait(false); }
        catch (Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
        finally
        {
            _stop.Dispose();
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
        }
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
