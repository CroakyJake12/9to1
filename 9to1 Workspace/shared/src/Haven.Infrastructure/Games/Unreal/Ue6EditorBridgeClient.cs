using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Haven.Infrastructure.Games.Unreal;

/// <summary>The editor-start handshake file written by the UE6 plugin for one
/// launch. The token is per-launch and the port is an ephemeral loopback port;
/// the file is never a fixed service discovery record.</summary>
public sealed record Ue6EditorHandshake(
    int Protocol,
    int Port,
    string Token,
    int Pid,
    string Engine,
    string EngineVersion,
    string Project,
    string[] Capabilities);

public sealed record Ue6EditorWelcome(
    int Protocol,
    string Engine,
    string EngineVersion,
    int Pid,
    string Project,
    string[] Capabilities,
    string? Type = null);

/// <summary>An editor bridge refusal or transport failure. It is never a
/// successful engine action: the caller must not interpret it as Play or save.</summary>
public sealed class Ue6EditorBridgeException : Exception
{
    public Ue6EditorBridgeException(string code, string message) : base(message) { Code = code; }
    public Ue6EditorBridgeException(string code, string message, Exception inner) : base(message, inner) { Code = code; }
    public string Code { get; }
}

/// <summary>The 9to1 client for the authenticated local JSON-lines bridge that
/// the 9to1 Games Editor Bridge plugin runs inside the Unreal Engine 6 editor.
/// It reads only the per-launch handshake file (bounded metadata), then speaks
/// to 127.0.0.1 at the recorded ephemeral port. It never starts an editor, and
/// a connection or protocol success is not engine-level verification on its own.</summary>
public sealed class Ue6EditorBridgeClient : IAsyncDisposable
{
    public const int Protocol = 1;
    public const int MaximumLineBytes = 1_048_576;
    public const int MaximumHandshakeBytes = 16 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 16
    };
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly List<byte> _pending = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private int _nextId;

    public Ue6EditorWelcome? Welcome { get; private set; }
    public bool IsConnected => _stream is not null;

    /// <summary>Reads and validates the handshake metadata. It does not connect.</summary>
    public static Ue6EditorHandshake ReadHandshake(string handshakePath)
    {
        if (string.IsNullOrWhiteSpace(handshakePath))
            throw new Ue6EditorBridgeException("handshake_missing", "The editor bridge handshake path is empty.");
        string full;
        try { full = Path.GetFullPath(handshakePath); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new Ue6EditorBridgeException("handshake_invalid", "The editor bridge handshake path is not valid: " + error.Message, error); }
        if (!File.Exists(full))
            throw new Ue6EditorBridgeException("handshake_missing", "The UE6 editor bridge handshake file does not exist. Start the editor with the 9to1 Games Editor Bridge plugin enabled.");
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake file is a link. Games does not read a linked handshake.");
        if (new FileInfo(full).Length > MaximumHandshakeBytes)
            throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake file exceeds its 16 KiB limit.");

        string text;
        try { text = File.ReadAllText(full, Utf8); }
        catch (DecoderFallbackException error)
        { throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake is not valid UTF-8.", error); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new Ue6EditorBridgeException("handshake_unreadable", "The UE6 editor bridge handshake could not be read: " + error.Message, error); }

        Ue6EditorHandshake? handshake;
        try { handshake = JsonSerializer.Deserialize<Ue6EditorHandshake>(text, JsonOptions); }
        catch (JsonException error)
        { throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake is not valid: " + error.Message, error); }
        catch (NotSupportedException error)
        { throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake has an unsupported value: " + error.Message, error); }
        if (handshake is null)
            throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake is empty.");
        if (handshake.Protocol != Protocol)
            throw new Ue6EditorBridgeException("protocol_mismatch", "The UE6 editor bridge speaks protocol " + handshake.Protocol + "; this build speaks protocol " + Protocol + ".");
        if (handshake.Port is < 1 or > 65535)
            throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake has an invalid port.");
        if (string.IsNullOrEmpty(handshake.Token) || handshake.Token.Length is < 32 or > 256
            || !handshake.Token.All(Uri.IsHexDigit))
            throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake has an invalid token.");
        if (handshake.Pid <= 0)
            throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake has an invalid process id.");
        if (string.IsNullOrWhiteSpace(handshake.Engine) || !handshake.Engine.StartsWith("Unreal Engine", StringComparison.Ordinal))
            throw new Ue6EditorBridgeException("handshake_invalid", "The handshake is not from an Unreal Engine editor.");
        if (string.IsNullOrWhiteSpace(handshake.EngineVersion) || string.IsNullOrWhiteSpace(handshake.Project))
            throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake is missing its engine version or project name.");
        if (handshake.Capabilities is null)
            throw new Ue6EditorBridgeException("handshake_invalid", "The UE6 editor bridge handshake is missing its capability list.");
        return handshake;
    }

    /// <summary>Connects to the loopback editor bridge and completes the token
    /// handshake. The editor observes its real state; this method does not start Play.</summary>
    public async Task ConnectAsync(string handshakePath, CancellationToken token)
    {
        if (_stream is not null) throw new Ue6EditorBridgeException("already_connected", "The editor bridge client is already connected.");
        var handshake = ReadHandshake(handshakePath);
        var client = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            await client.ConnectAsync(IPAddress.Loopback, handshake.Port, timeout.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            _client = client;
            _stream = stream;
            _pending.Clear();
            var hello = new Dictionary<string, object?>
            {
                ["type"] = "hello",
                ["protocol"] = Protocol,
                ["token"] = handshake.Token,
                ["client"] = "9to1 Games"
            };
            await SendObjectAsync(hello, token).ConfigureAwait(false);
            using var replyTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            replyTimeout.CancelAfter(TimeSpan.FromSeconds(8));
            var reply = await ReadObjectAsync(replyTimeout.Token).ConfigureAwait(false);
            var type = reply.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
                ? typeElement.GetString() : null;
            if (type == "error")
                throw ErrorFrom(reply);
            if (type != "welcome")
                throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge did not send welcome after hello.");
            var welcome = reply.Deserialize<Ue6EditorWelcome>(JsonOptions)
                ?? throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge welcome was empty.");
            if (welcome.Protocol != Protocol)
                throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge welcome uses protocol " + welcome.Protocol + ".");
            if (welcome.Pid != handshake.Pid)
                throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge process changed after the handshake file was written.");
            if (!welcome.Engine.StartsWith("Unreal Engine", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(welcome.EngineVersion))
                throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge welcome is not from an Unreal Engine editor.");
            if (welcome.Capabilities is null)
                throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge welcome is missing its capability list.");
            Welcome = welcome;
        }
        catch (Ue6EditorBridgeException)
        {
            Cleanup(client);
            throw;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Cleanup(client);
            throw;
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or IOException or JsonException)
        {
            Cleanup(client);
            throw new Ue6EditorBridgeException("connection_failed",
                "Could not complete the local UE6 editor bridge handshake on 127.0.0.1:" + handshake.Port + ". " + error.Message, error);
        }
    }

    /// <summary>Sends one correlated command and returns the editor's JSON result.
    /// A protocol error, an editor refusal or a lost connection throws; none of
    /// them is ever returned as a successful result.</summary>
    public async Task<JsonElement> SendAsync(string command, IReadOnlyDictionary<string, JsonElement>? args,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Length > 64)
            throw new Ue6EditorBridgeException("invalid_command", "The editor bridge command must be a non-empty name of at most 64 characters.");
        if (_stream is null) throw new Ue6EditorBridgeException("not_connected", "Connect to the UE6 editor bridge before sending a command.");
        var id = Interlocked.Increment(ref _nextId);
        var request = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["command"] = command,
            ["args"] = args is null ? new Dictionary<string, JsonElement>() : new Dictionary<string, JsonElement>(args)
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await SendObjectAsync(request, timeout.Token).ConfigureAwait(false);
            while (true)
            {
                var reply = await ReadObjectAsync(timeout.Token).ConfigureAwait(false);
                var type = reply.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
                    ? typeElement.GetString() : null;
                if (type == "error") throw ErrorFrom(reply);
                if (!reply.TryGetProperty("id", out var idElement) || !idElement.TryGetInt32(out var replyId))
                    throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge reply is missing its request id.");
                if (replyId != id)
                {
                    if (replyId > id) throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge replied to a later request.");
                    continue;
                }
                if (!reply.TryGetProperty("ok", out var okElement)
                    || okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge reply is missing its outcome.");
                if (!okElement.GetBoolean())
                    throw ErrorFrom(reply);
                if (!reply.TryGetProperty("result", out var result))
                    throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge reported success without a result.");
                return result.Clone();
            }
        }
        catch (Ue6EditorBridgeException) { throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is OperationCanceledException or SocketException or IOException or JsonException)
        {
            throw new Ue6EditorBridgeException("connection_lost",
                "The UE6 editor bridge connection failed during '" + command + "'. " + error.Message, error);
        }
    }

    private async Task SendObjectAsync(Dictionary<string, object?> message, CancellationToken token)
    {
        if (_stream is null) throw new Ue6EditorBridgeException("not_connected", "The editor bridge is not connected.");
        byte[] payload;
        try { payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions); }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        { throw new Ue6EditorBridgeException("invalid_message", "The bridge message cannot be encoded: " + error.Message, error); }
        if (payload.Length > MaximumLineBytes)
            throw new Ue6EditorBridgeException("message_too_large", "The bridge message exceeds the 1 MiB limit.");
        var line = new byte[payload.Length + 1];
        Buffer.BlockCopy(payload, 0, line, 0, payload.Length);
        line[^1] = (byte)'\n';
        await _stream.WriteAsync(line, token).ConfigureAwait(false);
        await _stream.FlushAsync(token).ConfigureAwait(false);
    }

    private async Task<JsonElement> ReadObjectAsync(CancellationToken token)
    {
        if (_stream is null) throw new Ue6EditorBridgeException("not_connected", "The editor bridge is not connected.");
        var readBuffer = new byte[65_536];
        while (true)
        {
            var newline = _pending.IndexOf((byte)'\n');
            if (newline >= 0)
            {
                var line = _pending.GetRange(0, newline).ToArray();
                _pending.RemoveRange(0, newline + 1);
                if (line.Length > MaximumLineBytes)
                    throw new Ue6EditorBridgeException("message_too_large", "The editor bridge reply exceeds the 1 MiB limit.");
                try
                {
                    using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 16 });
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                        throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge reply is not a JSON object.");
                    return document.RootElement.Clone();
                }
                catch (JsonException error)
                {
                    throw new Ue6EditorBridgeException("protocol_mismatch", "The editor bridge reply is not valid JSON: " + error.Message, error);
                }
            }
            if (_pending.Count > MaximumLineBytes)
                throw new Ue6EditorBridgeException("message_too_large", "The editor bridge reply exceeds the 1 MiB limit.");
            var read = await _stream.ReadAsync(readBuffer, token).ConfigureAwait(false);
            if (read == 0)
                throw new Ue6EditorBridgeException("editor_closed", "The UE6 editor bridge closed the connection. The editor may have closed or the bridge plugin stopped.");
            for (var index = 0; index < read; index++) _pending.Add(readBuffer[index]);
        }
    }

    private static Ue6EditorBridgeException ErrorFrom(JsonElement reply)
    {
        string code = "error", message = "The editor bridge reported an error.";
        if (reply.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            if (error.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String)
                code = codeElement.GetString() ?? code;
            if (error.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
                message = messageElement.GetString() ?? message;
        }
        else
        {
            if (reply.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String)
                code = codeElement.GetString() ?? code;
            if (reply.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
                message = messageElement.GetString() ?? message;
        }
        return new Ue6EditorBridgeException(code, message);
    }

    private static void Cleanup(TcpClient client)
    {
        try { client.Dispose(); } catch { }
    }

    private void Cleanup()
    {
        var client = _client;
        _client = null;
        _stream = null;
        _pending.Clear();
        Welcome = null;
        if (client is not null) Cleanup(client);
    }

    public ValueTask DisposeAsync()
    {
        Cleanup();
        return ValueTask.CompletedTask;
    }
}
