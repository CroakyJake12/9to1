using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace HavenOS.Apps.Browse;

/// <summary>
/// Minimal serialized transport over one DevTools WebSocket. It is abstracted so
/// the connection mux (see <see cref="ChromiumClient"/>) can be exercised with a
/// fake transport without launching a Chromium process. The production transport
/// wraps a <see cref="ClientWebSocket"/> and carries whole text messages.
/// </summary>
internal interface IChromiumTransport : IAsyncDisposable
{
    /// <summary>Opens the WebSocket to the validated DevTools endpoint.</summary>
    Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken);

    /// <summary>Sends one whole text message.</summary>
    Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken);

    /// <summary>Receives the next message fragment; null when the peer closed or
    /// the socket failed.</summary>
    Task<WebSocketReceiveResult?> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IChromiumTransport"/> over ClientWebSocket.</summary>
internal sealed class ClientWebSocketTransport : IChromiumTransport
{
    private readonly ClientWebSocket _socket = new();

    public Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken) =>
        _socket.ConnectAsync(endpoint, cancellationToken);

    public async Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        await _socket.SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WebSocketReceiveResult?> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            // ClientWebSocket.ReceiveAsync(Memory<byte>, …) yields a
            // ValueWebSocketReceiveResult; adapt it to WebSocketReceiveResult so the
            // transport contract stays a stable class type (avoids a literal type
            // mismatch that would otherwise fail compilation).
            var result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            return new WebSocketReceiveResult(result.Count, result.MessageType, result.EndOfMessage);
        }
        catch (WebSocketException) { return null; }
    }

    public ValueTask DisposeAsync()
    {
        _socket.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Validates a stderr-discovered DevTools endpoint before any connection is made.
/// Only a loopback, random-port, owned browser endpoint (ws://127.0.0.1:PORT/devtools/browser/…)
/// is accepted; a hostile or misconfigured child cannot redirect us elsewhere.
/// </summary>
internal static class ChromiumEndpointPolicy
{
    public static Uri RequireValid(string endpointUri)
    {
        if (string.IsNullOrWhiteSpace(endpointUri) ||
            !Uri.TryCreate(endpointUri, UriKind.Absolute, out var uri) ||
            uri.Scheme != "ws")
            throw new InvalidOperationException("The DevTools endpoint is not a web-socket URL.");

        var host = uri.Host;
        if (!(host == "127.0.0.1" || host == "::1" || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The DevTools endpoint is not loopback.");

        if (uri.Port is < 1 or > 65535)
            throw new InvalidOperationException("The DevTools endpoint port is not valid.");

        if (!uri.AbsolutePath.StartsWith("/devtools/browser/", StringComparison.Ordinal))
            throw new InvalidOperationException("The DevTools endpoint is not an owned browser endpoint.");

        return uri;
    }
}

/// <summary>
/// The multiplexed DevTools client for one owned browser endpoint: it correlates
/// request ids, forwards real CDP events to <see cref="Recv"/>, serializes every
/// shared send, and settles every pending command when the socket closes, fails,
/// or the lifetime is cancelled.
/// </summary>
internal sealed class ChromiumClient : IChromiumEndpoint
{
    // Bounded CDP frame budget. Settled native-resolution PNG screenshots are larger
    // than the old motion-only JPEG stream, so keep a generous capped ceiling for them.
    private const int MaxFrameBytes = 64 * 1024 * 1024;

    private readonly IChromiumTransport _transport;
    private readonly ChromiumCdpRouter _router = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private Task? _receiveLoop, _closeTask;
    private volatile Exception? _receiveTerminalFault;

    /// <summary>Option per-instance diagnostic sink (default: guarded Console.Error).
    /// Emits bounded, payload-free receive-loop terminal facts (exception type/stage only)
    /// so a stalled/failed transport is observable without leaking any CDP payload.</summary>
    internal Action<string>? DiagnosticSink;

    /// <summary>The last terminal receive-loop exception (preserved, never synthesized);
    /// null when the loop ended normally or was cancelled.</summary>
    internal Exception? ReceiveTerminalFault => _receiveTerminalFault;

    private void EmitDiagnostic(string line)
    {
        try { if (DiagnosticSink is not null) DiagnosticSink(line); else Console.Error.WriteLine(line); }
        catch { /* diagnostics are best-effort and never fatal */ }
    }

    public ChromiumClient(IChromiumTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _router.Raised += OnRouterRaised;
    }

    public event EventHandler<CdpEvent>? Recv;

    private void OnRouterRaised(object? sender, CdpEvent e) => Recv?.Invoke(this, e);

    /// <summary>Connects to a validated endpoint and starts the receive loop.</summary>
    public async Task StartAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        await _transport.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
        _receiveLoop = ReceiveLoopAsync(_lifetime.Token);
    }

    public async Task<JsonElement> SendAsync(string? sessionId, string method, object? parameters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = _router.NextId();
        var pending = _router.WaitAsync(id, cancellationToken);
        try
        {
            var requestBytes = Encoding.UTF8.GetBytes(ChromiumCdpWire.CreateRequest(id, method, parameters, sessionId));
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _transport.SendAsync(requestBytes, cancellationToken).ConfigureAwait(false);
            }
            finally { _sendLock.Release(); }
        }
        catch
        {
            // A failed/cancelled send must not leave its pending id behind.
            _router.Cancel(id);
            throw;
        }
        return await pending.ConfigureAwait(false);
    }

    public async Task<string> CreateTargetAsync(string url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        // The target is a normal (non-new-window) foreground tab owned by this Haven
        // browser; installed Chromium rejects window bounds on such targets with
        // "Target position can only be set for new windows". Bounds are also
        // unnecessary here: the surface viewport is sized by the engine's
        // Page.startScreencast maxWidth/maxHeight, not by Target.createTarget. Send
        // only the url so the payload is accepted by real Chromium.
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["url"] = url
        };
        var result = await SendAsync(null, "Target.createTarget", parameters, cancellationToken).ConfigureAwait(false);
        return result.GetProperty("targetId").GetString()!;
    }

    public async Task<string> AttachAsync(string targetId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["targetId"] = targetId,
            ["flatten"] = true
        };
        var result = await SendAsync(null, "Target.attachToTarget", parameters, cancellationToken).ConfigureAwait(false);
        return result.GetProperty("sessionId").GetString()!;
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var stream = new MemoryStream();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                stream.SetLength(0);
                WebSocketReceiveResult? result;
                do
                {
                    result = await _transport.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (result is null) return;
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    if (stream.Length + result.Count > MaxFrameBytes)
                        throw new InvalidOperationException("A CDP frame exceeded the 16 MB bound.");
                    stream.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                try
                {
                    // Parse the incoming UTF-8 frame in place. The router copies
                    // only the values it hands off beyond this receive iteration.
                    using var document = JsonDocument.Parse(stream.GetBuffer().AsMemory(0, checked((int)stream.Length)));
                    _router.Route(document);
                }
                catch (JsonException) { /* malformed child frame is bounded and ignored */ }
            }
        }
        catch (OperationCanceledException)
        {
            // Lifetime cancellation is a normal stop, not a fault.
        }
        catch (WebSocketException fault)
        {
            // A genuine transport fault: record its type for the bounded diagnostic and
            // preserve the original exception reference (never synthesize/replace). The
            // loop stops; custody/close behavior is unchanged.
            _receiveTerminalFault = fault;
            EmitDiagnostic("receive terminal exception=WebSocketException stage=loop");
        }
        catch (Exception fault)
        {
            // A generic receive-handler fault (e.g. a routed tab callback throwing).
            // Log the safe exception type only, preserve the reference, then rethrow
            // the original unchanged so the receive task faults as before. CancelAll
            // still runs in finally; no fault is masked or replaced as success.
            _receiveTerminalFault = fault;
            EmitDiagnostic($"receive terminal exception={fault.GetType().Name} stage=loop");
            throw;
        }
        finally
        {
            _router.CancelAll();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_closeTask is not null) return new(_closeTask);
            _closeTask = CloseCoreAsync();
        }
        return new(_closeTask);
    }

    private async Task CloseCoreAsync()
    {
        _lifetime.Cancel();
        _router.CancelAll();
        var failures = new List<Exception>();
        async Task Join(Task? task) { if (task is null) return; try { await task.ConfigureAwait(false); } catch (Exception failure) { failures.Add(failure); } }
        try { await Join(_receiveLoop); }
        finally { try { await _transport.DisposeAsync().ConfigureAwait(false); } catch (Exception failure) { failures.Add(failure); } }
        _sendLock.Dispose();
        _lifetime.Dispose();
        if (failures.Count != 0) throw new AggregateException("Chromium retained its transport source failures.", failures);
    }
}
