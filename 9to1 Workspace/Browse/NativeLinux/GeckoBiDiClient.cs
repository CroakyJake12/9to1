using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace HavenOS.Apps.Browse;

/// <summary>A decoded Firefox WebDriver BiDi event.</summary>
public sealed record GeckoBiDiEvent(string Method, JsonElement Params);

/// <summary>A Firefox WebDriver BiDi command failed; the message is bounded protocol
/// context and never includes page content or credentials.</summary>
public sealed class GeckoBiDiException : Exception
{
    public GeckoBiDiException(string message, string? method = null) : base(message) { Method = method; }
    public string? Method { get; }
}

/// <summary>Loopback validation for the Firefox Remote Agent endpoint printed by the
/// owned child. Only a local random port is accepted; the BiDi WebSocket path is /session.</summary>
internal static class GeckoEndpointPolicy
{
    internal static Uri RequireValid(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != "ws") throw new InvalidOperationException("Firefox did not announce a local WebDriver BiDi endpoint.");
        var host = uri.Host;
        if (!(host == "127.0.0.1" || host == "::1" || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The Firefox WebDriver BiDi endpoint is not loopback.");
        if (uri.Port is < 1 or > 65535)
            throw new InvalidOperationException("The Firefox WebDriver BiDi endpoint port is not valid.");
        var builder = new UriBuilder(uri) { Path = "/session", Query = string.Empty, Fragment = string.Empty };
        return builder.Uri;
    }
}

/// <summary>Owned one-connection WebDriver BiDi client for a Firefox child. BiDi
/// commands are correlated by id over the single WebSocket; events are raised for
/// the owning tabs to filter by browsing-context id.</summary>
internal sealed class GeckoBiDiClient : IAsyncDisposable
{
    private const int MaxFrameBytes = 64 * 1024 * 1024;
    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _receiveLoop, _closeTask;
    private int _nextId;
    private volatile bool _closed;

    public event EventHandler<GeckoBiDiEvent>? Event;

    public async Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        await _socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
        _receiveLoop = ReceiveLoopAsync(_lifetime.Token);
    }

    public async Task<JsonElement> SendAsync(string method, object? parameters, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        cancellationToken.ThrowIfCancellationRequested();
        if (_closed) throw new GeckoBiDiException("Firefox WebDriver BiDi connection is closed.", method);
        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_pending.Count >= 256) throw new GeckoBiDiException("Firefox retains too many unresolved WebDriver BiDi requests.", method);
            _pending.Add(id, completion);
        }
        using var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(() =>
            {
                lock (_gate) _pending.Remove(id);
                completion.TrySetCanceled(cancellationToken);
            })
            : default;
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = id, ["method"] = method };
        if (parameters is not null) payload["params"] = parameters;
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        try
        {
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
            }
            finally { _sendLock.Release(); }
        }
        catch
        {
            lock (_gate) _pending.Remove(id);
            throw;
        }
        return await completion.Task.ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var stream = new MemoryStream();
        try
        {
            while (!cancellationToken.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                stream.SetLength(0);
                bool endOfMessage;
                do
                {
                    var received = await _socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close) return;
                    if (stream.Length + received.Count > MaxFrameBytes)
                        throw new InvalidOperationException("A Firefox WebDriver BiDi frame exceeded the 64 MB bound.");
                    stream.Write(buffer, 0, received.Count);
                    endOfMessage = received.EndOfMessage;
                }
                while (!endOfMessage);

                using var document = JsonDocument.Parse(Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number &&
                    idEl.TryGetInt32(out var id))
                {
                    TaskCompletionSource<JsonElement>? pending;
                    lock (_gate) { if (_pending.TryGetValue(id, out pending)) _pending.Remove(id); }
                    if (pending is null) continue;
                    if (root.TryGetProperty("result", out var resultEl))
                        pending.TrySetResult(resultEl.Clone());
                    else if (root.TryGetProperty("error", out var errorEl))
                    {
                        var message = root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                            ? msgEl.GetString() ?? "" : errorEl.ToString();
                        if (message.Length > 400) message = message[..400];
                        var code = errorEl.ValueKind == JsonValueKind.String ? errorEl.GetString() : null;
                        pending.TrySetException(new GeckoBiDiException(
                            (string.IsNullOrWhiteSpace(code) ? "Firefox BiDi error" : "Firefox BiDi error: " + code) +
                            (string.IsNullOrWhiteSpace(message) ? "" : ": " + message)));
                    }
                    else pending.TrySetException(new GeckoBiDiException("Firefox BiDi response had neither result nor error."));
                    continue;
                }
                if (root.TryGetProperty("method", out var methodEl) && methodEl.ValueKind == JsonValueKind.String)
                {
                    var method = methodEl.GetString()!;
                    var parameters = root.TryGetProperty("params", out var paramsEl) ? paramsEl.Clone() : default;
                    try { Event?.Invoke(this, new GeckoBiDiEvent(method, parameters)); }
                    catch (Exception) { /* a tab listener cannot terminate the shared receive loop */ }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (Exception) { _socket.Abort(); }
        finally
        {
            _closed = true;
            TaskCompletionSource<JsonElement>[] pending;
            lock (_gate)
            {
                pending = _pending.Values.ToArray();
                _pending.Clear();
            }
            foreach (var item in pending) item.TrySetException(new GeckoBiDiException("Firefox WebDriver BiDi connection closed."));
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
        _closed = true;
        _lifetime.Cancel();
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "session ended", timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception) { try { _socket.Abort(); } catch { } }
        if (_receiveLoop is not null)
        {
            try { await _receiveLoop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
        }
        _socket.Dispose();
        _sendLock.Dispose();
        _lifetime.Dispose();
    }
}
