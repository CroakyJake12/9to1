using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Files.NativeUI;

internal static class FilesDriveAuthorization
{
    private const string InvalidCallback = "The browser did not return a valid Drive permission. Try connecting again.";
    private const string IncompleteGrant = "Google did not return the requested Drive permission. Try connecting again.";
    internal const string Reconnect = "Google Drive permission expired or was revoked. Disconnect it in Customise Drives, then connect again.";
    private const int HeaderLimit = 16 * 1024;

    internal static string GetClientId()
    {
        var configured = Environment.GetEnvironmentVariable("HAVEN_GOOGLE_DRIVE_CLIENT_ID")?.Trim();
        if (string.IsNullOrEmpty(configured))
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "9to1", "google-drive-client-id.txt");
            if (File.Exists(path)) configured = File.ReadAllText(path).Trim();
        }
        if (configured is not { Length: > 10 and <= 256 } ||
            configured.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_')))
            throw new DriveFailure("Google Drive sign-in is not configured. Ask the person managing this installation to configure a Google desktop client.");
        return configured;
    }

    internal sealed record Token(string AccessToken, DateTimeOffset ExpiresAt, string? RefreshToken)
    {
        public override string ToString() => "Google Drive session";
    }

    internal static async Task<FormUrlEncodedContent> RequestCodeAsync(IOAuthBrowserLauncher launcher,
        string clientId, CancellationToken token, bool forThisTab = false)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var redirect = $"http://127.0.0.1:{endpoint.Port}/";
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        using var query = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["redirect_uri"] = redirect, ["response_type"] = "code",
            ["scope"] = FilesDriveAccess.Scope, ["access_type"] = forThisTab ? "online" : "offline",
            ["prompt"] = forThisTab ? "select_account" : "consent",
            ["state"] = state, ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        });
        var authorize = new Uri("https://accounts.google.com/o/oauth2/v2/auth?" + await query.ReadAsStringAsync(token));
        try { await launcher.LaunchAsync(authorize, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new DriveFailure("Could not open the browser. Check your default browser and try again."); }
        var code = await ReceiveCodeAsync(listener, state, endpoint, token);
        return new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["grant_type"] = "authorization_code", ["code"] = code,
            ["redirect_uri"] = redirect, ["code_verifier"] = verifier
        });
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static async Task<string> ReceiveCodeAsync(TcpListener listener, string state,
        IPEndPoint endpoint, CancellationToken token)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var stream = client.GetStream();
        var buffer = new byte[HeaderLimit];
        var length = 0;
        while (length < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(length), deadline.Token);
            if (count == 0) break;
            length += count;
            if (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        var code = ParseCallback(Encoding.ASCII.GetString(buffer, 0, length), state, endpoint, out var declined);
        var message = code is null ? "Sign-in did not complete. Return to Files." :
            "Response received. Return to Files to check sign-in.";
        var body = "<!doctype html><meta charset=utf-8><title>9to1 Files</title><p>" + message + "</p>";
        var reply = Encoding.ASCII.GetBytes($"HTTP/1.1 {(code is null ? "400 Bad Request" : "200 OK")}\r\n" +
            $"Content-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'\r\nConnection: close\r\n\r\n" + body);
        await stream.WriteAsync(reply, deadline.Token);
        if (declined) throw new DriveFailure("Google Drive access was declined. You can try again or continue with local files.");
        return code ?? throw new DriveFailure(InvalidCallback);
    }

    internal static string? ParseCallback(string request, string state, IPEndPoint endpoint, out bool declined)
    {
        declined = false;
        var boundary = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (boundary < 0 || boundary > HeaderLimit - 4) return null;
        var lines = request[..boundary].Split("\r\n");
        if (lines[0].Split(' ') is not ["GET", var target, "HTTP/1.1"] ||
            !target.StartsWith("/?", StringComparison.Ordinal) || target.Contains('#')) return null;
        var hosts = lines.Skip(1).Where(line => line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (hosts.Length != 1 || hosts[0][5..].Trim() != endpoint.ToString()) return null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in target[2..].Split('&'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || !values.TryAdd(WebUtility.UrlDecode(pair[0]), WebUtility.UrlDecode(pair[1]))) return null;
        }
        if (!values.TryGetValue("state", out var shown) || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(shown), Encoding.UTF8.GetBytes(state))) return null;
        if (values.TryGetValue("error", out var error))
        {
            declined = error == "access_denied" && !values.ContainsKey("code");
            return null;
        }
        return values.TryGetValue("code", out var code) && FilesDriveAccess.ValidToken(code) ? code : null;
    }

    internal static async Task<Token> ReadTokenAsync(HttpResponseMessage response, bool connecting, CancellationToken token, bool forThisTab = false)
    {
        if (!response.IsSuccessStatusCode)
        {
            if (!connecting && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                throw new DriveFailure(Reconnect, reconnect: true);
            throw new DriveFailure(DescribeFailure(response.StatusCode));
        }
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token),
            new() { AllowDuplicateProperties = false }, token);
        var json = document.RootElement;
        if (json.ValueKind != JsonValueKind.Object ||
            !json.TryGetProperty("access_token", out var access) || !FilesDriveAccess.ValidToken(access.GetString()) ||
            !json.TryGetProperty("token_type", out var type) || !string.Equals(type.GetString(), "Bearer", StringComparison.OrdinalIgnoreCase) ||
            !json.TryGetProperty("expires_in", out var expires) || !int.TryParse(expires.ToString(), out var seconds) || seconds <= 0)
            throw new DriveFailure(IncompleteGrant);
        // OAuth may omit scope on a refresh when the grant has not changed.
        if (json.TryGetProperty("scope", out var scope)
            ? scope.GetString()?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(FilesDriveAccess.Scope) != true
            : connecting)
            throw new DriveFailure(IncompleteGrant, reconnect: !connecting);
        var refresh = !forThisTab && json.TryGetProperty("refresh_token", out var value) ? value.GetString() : null;
        if (connecting && !forThisTab && !FilesDriveAccess.ValidToken(refresh)) throw new DriveFailure(IncompleteGrant);
        return new(access.GetString()!, DateTimeOffset.UtcNow.AddSeconds(Math.Max(0, seconds - 120)), refresh);
    }

    internal static string DescribeFailure(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => Reconnect,
        HttpStatusCode.Forbidden => "Access denied. Check your Google Drive permissions or open a different folder.",
        HttpStatusCode.NotFound => "This item may have moved or been removed. Refresh Google Drive.",
        HttpStatusCode.TooManyRequests => "Google Drive is busy. Wait a moment, then refresh.",
        HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed => "The item changed. Refresh the folder and review it.",
        _ when (int)status >= 500 => "Google Drive is temporarily unavailable. Try again later.",
        _ => "Google Drive refused this request. Check your access and try again."
    };
}
