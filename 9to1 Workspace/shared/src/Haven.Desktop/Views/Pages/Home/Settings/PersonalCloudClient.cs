using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed class PersonalCloudError(string message, bool expired = false) : Exception(message)
{
    internal bool Expired => expired;
}

internal sealed record PersonalInvitation(string Format, bool LocalOnly, string Claim, string Authenticator,
    DateTimeOffset ExpiresAt, byte[] QrPng);
internal sealed record PersonalSession(string Token, Guid SessionId, string DisplayName, DateTimeOffset ExpiresAt, bool EmailVerified);
internal sealed record PersonalDevice(Guid SessionId, string DeviceName, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);
internal sealed record PersonalFile(Guid Id, string Name, long Bytes, DateTimeOffset SavedAt);

// Private account sessions stay with this Settings instance. No bearer is
// attached to the normal account provider, browser, mesh, or model services.
internal sealed class PersonalCloudClient : IDisposable
{
#if PERSONAL_ACCOUNT_LOCAL_PREVIEW
    internal const bool IsPreview = true;
    internal const bool EmailAvailable = false;
    internal static bool Enabled => true;
    private const string Origin = "http://127.0.0.1:19462/v1/";
#elif PERSONAL_ACCOUNT_PUBLIC_PILOT
    internal const bool IsPreview = false;
    internal const bool EmailAvailable = true;
    internal static bool Enabled => true;
    private const string Origin = "https://pilot.9to1.uk/v1/";
#else
    internal const bool IsPreview = false;
    internal const bool EmailAvailable = false;
    internal static bool Enabled => PrivateSocket() != null;
    private const string Origin = "http://127.0.0.1/v1/";

    // Only a deliberately configured, owner-only Unix socket is eligible.
    // This handler has no TCP or public fallback. The user's SSH client owns
    // the authenticated transport from this endpoint to the private server.
    private static string? PrivateSocket()
    {
        if (!OperatingSystem.IsLinux() || OperatingSystem.IsAndroid()) return null;
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (runtime == null || !Path.IsPathFullyQualified(runtime)) return null;
        var directory = Path.Combine(runtime, "9to1-personal-channel");
        var endpoint = Path.Combine(directory, "account.sock");
        const UnixFileMode user = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            return Directory.Exists(directory) && File.Exists(endpoint) &&
                new DirectoryInfo(directory).LinkTarget == null && new FileInfo(endpoint).LinkTarget == null &&
                File.GetUnixFileMode(directory) == (user | UnixFileMode.UserExecute) &&
                File.GetUnixFileMode(endpoint) == user ? endpoint : null;
        }
        catch (Exception fault) when (fault is IOException or UnauthorizedAccessException) { return null; }
    }
#endif

    private static HttpMessageHandler Transport()
    {
#if PERSONAL_ACCOUNT_LOCAL_PREVIEW || PERSONAL_ACCOUNT_PUBLIC_PILOT
        return new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };
#else
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            ConnectCallback = async (_, token) =>
            {
                var endpoint = PrivateSocket() ?? throw new IOException("Private account link unavailable.");
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
#endif
    }

    internal const int MaxFileBytes = 64 * 1024 * 1024;
    private readonly HttpClient _http = new(Transport())
    {
        BaseAddress = new Uri(Origin),
        Timeout = TimeSpan.FromMinutes(2),
        MaxResponseContentBufferSize = 2 * 1024 * 1024
    };

    private static string UrlValue(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string route, HttpContent? content,
        PersonalSession? session, CancellationToken token, bool streaming = false)
    {
        using var call = new HttpRequestMessage(method, route) { Content = content };
        call.Headers.Add("X-9to1-Client", "personal-v1");
#if !PERSONAL_ACCOUNT_LOCAL_PREVIEW && !PERSONAL_ACCOUNT_PUBLIC_PILOT
        call.Headers.Host = "127.0.0.1:19461";
#endif
        if (session != null)
        {
            if (session.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new PersonalCloudError("Your session expired. Sign in again.", true);
            call.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        }
        var response = await _http.SendAsync(call, streaming ? HttpCompletionOption.ResponseHeadersRead :
            HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw status switch
        {
            HttpStatusCode.Unauthorized when session != null => new PersonalCloudError("Sign in again to continue.", true),
            HttpStatusCode.Unauthorized when route == "claim" => new PersonalCloudError("Check your invitation and use a fresh authenticator code."),
            HttpStatusCode.Unauthorized => new PersonalCloudError("Check your details and use a fresh code."),
            HttpStatusCode.TooManyRequests => new PersonalCloudError("Please wait a moment before trying again."),
            HttpStatusCode.RequestEntityTooLarge => new PersonalCloudError("Choose a file under 64 MB."),
            HttpStatusCode.BadRequest => new PersonalCloudError("Check the details and try again."),
            HttpStatusCode.InsufficientStorage => new PersonalCloudError("Your cloud drive is low on space."),
            _ when route is "email" or "verify-address" => new PersonalCloudError("Email delivery is unavailable. Use your authenticator."),
            _ when route.StartsWith("files", StringComparison.Ordinal) => new PersonalCloudError("Your cloud drive is unavailable. Check that it is connected."),
            _ => new PersonalCloudError("Your account service is unavailable. Try again later.")
        };
    }

    private async Task<T> JsonAsync<T>(string route, object? body, PersonalSession? session, CancellationToken token)
    {
        // Set an explicit length so the origin can reject oversized requests before parsing.
        using var message = body == null ? null : new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
        if (message != null) message.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await SendAsync(message == null ? HttpMethod.Get : HttpMethod.Post,
            route, message, session, token).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(token).ConfigureAwait(false) ??
            throw new PersonalCloudError("Your account service returned an incomplete reply.");
    }

    private sealed record Authorization(string Code);
    internal async Task<PersonalSession> SignInAsync(string email, string password, string code, bool byEmail,
        string displayName, PersonalInvitation? invite, CancellationToken token)
    {
        if (invite != null && invite.LocalOnly != IsPreview) throw new PersonalCloudError("Use the invitation for this account service.");
        var verifier = UrlValue(RandomNumberGenerator.GetBytes(32));
        var challenge = UrlValue(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var grant = await JsonAsync<Authorization>(invite == null ? "authorize" : "claim", new
        {
            Email = email, Password = password, Code = code, Challenge = challenge,
            Claim = invite?.Claim, DisplayName = displayName, UseEmail = byEmail
        }, null, token).ConfigureAwait(false);
        var device = OperatingSystem.IsAndroid() ? "9to1 on Android" : OperatingSystem.IsLinux()
            ? "9to1 on Linux" : OperatingSystem.IsWindows() ? "9to1 on Windows" : "9to1";
        return await JsonAsync<PersonalSession>("exchange", new { grant.Code, Verifier = verifier, Device = device },
            null, token).ConfigureAwait(false);
    }

    private async Task ActionAsync(string route, object body, PersonalSession? session, CancellationToken token)
    {
        using var payload = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
        payload.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await SendAsync(HttpMethod.Post, route, payload, session, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NoContent)
            throw new PersonalCloudError("Your account service could not confirm that change.");
    }

    internal Task RequestMailAsync(string email, string password, CancellationToken token) =>
        ActionAsync("email", new { Email = email, Password = password }, null, token);
    internal Task VerifyAsync(PersonalSession session, CancellationToken token) =>
        ActionAsync("verify-address", new { }, session, token);
    internal Task ConfirmAsync(PersonalSession session, string code, CancellationToken token) =>
        ActionAsync("confirm-address", new { Code = code }, session, token);
    internal Task SignOutAsync(PersonalSession session, CancellationToken token) =>
        ActionAsync("sign-out", new { }, session, token);
    internal Task<PersonalDevice[]> DevicesAsync(PersonalSession session, CancellationToken token) =>
        JsonAsync<PersonalDevice[]>("devices", null, session, token);
    internal Task<PersonalFile[]> FilesAsync(PersonalSession session, CancellationToken token) =>
        JsonAsync<PersonalFile[]>("files", null, session, token);

    internal async Task RevokeAsync(PersonalSession session, Guid device, CancellationToken token)
    {
        using var response = await SendAsync(HttpMethod.Delete, "devices/" + device.ToString("D"),
            null, session, token).ConfigureAwait(false);
    }

    internal async Task<PersonalFile> UploadAsync(PersonalSession session, string name, Stream source, CancellationToken token)
    {
        if (!source.CanSeek || source.Length > MaxFileBytes) throw new PersonalCloudError("Choose a local file up to 64 MB.");
        using var data = new StreamContent(source);
        data.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        data.Headers.ContentLength = source.Length - source.Position;
        data.Headers.Add("X-9to1-Name", Convert.ToBase64String(Encoding.UTF8.GetBytes(name)));
        using var response = await SendAsync(HttpMethod.Post, "files", data, session, token).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<PersonalFile>(token).ConfigureAwait(false) ??
            throw new PersonalCloudError("Refresh cloud files to check the upload.");
    }

    internal async Task<byte[]> DownloadAsync(PersonalSession session, PersonalFile file, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var reply = await SendAsync(HttpMethod.Get, "files/" + file.Id.ToString("D"),
            null, session, timeout.Token, true).ConfigureAwait(false);
        if (file.Bytes is < 0 or > MaxFileBytes || reply.Content.Headers.ContentLength != file.Bytes ||
            reply.Content.Headers.ContentType?.MediaType != "application/octet-stream")
            throw new PersonalCloudError("This file could not be verified. Refresh cloud files.");
        await using var input = await reply.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var bytes = new byte[checked((int)file.Bytes)];
        await input.ReadExactlyAsync(bytes, timeout.Token).ConfigureAwait(false);
        return bytes;
    }

    public void Dispose() => _http.Dispose();
}
