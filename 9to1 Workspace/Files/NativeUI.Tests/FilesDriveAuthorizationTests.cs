using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Haven.Application;
using HavenOS.Files.NativeUI;

namespace HavenOS.Files.NativeUI.Tests;

public sealed class FilesDriveAuthorizationTests
{
    [Fact]
    public async Task Desktop_consent_binds_the_loopback_response_to_its_PKCE_challenge_without_claiming_success()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var browser = new LoopbackBrowser();
        using var form = await FilesDriveAuthorization.RequestCodeAsync(browser, "fixture-desktop-client", timeout.Token);
        var exchange = ParseForm(await form.ReadAsStringAsync(timeout.Token));
        var request = ParseForm(browser.Authorization!.Query.TrimStart('?'));
        Assert.Equal("accounts.google.com", browser.Authorization.IdnHost);
        Assert.Equal("https", browser.Authorization.Scheme);
        Assert.Equal("S256", request["code_challenge_method"]);
        Assert.Equal(FilesDriveAccess.Scope, request["scope"]);
        Assert.Equal("offline", request["access_type"]);
        Assert.Equal("authorization_code", exchange["grant_type"]);
        Assert.Equal(request["client_id"], exchange["client_id"]);
        Assert.Equal(request["redirect_uri"], exchange["redirect_uri"]);
        Assert.Equal("fixture+permission", exchange["code"]);
        Assert.DoesNotContain("client_secret", exchange.Keys);
        Assert.DoesNotContain("code_verifier", request.Keys);
        Assert.Equal(request["code_challenge"], Convert.ToBase64String(
            SHA256.HashData(Encoding.ASCII.GetBytes(exchange["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        var reply = await browser.ReadResponseAsync(timeout.Token);
        Assert.Contains("Cache-Control: no-store", reply);
        Assert.Contains("Return to Files to check sign-in", reply);
        Assert.DoesNotContain("Connected", reply);
        Assert.DoesNotContain(request["state"], reply);
        Assert.DoesNotContain(exchange["code"], reply);
    }

    [Theory]
    [InlineData("GET", "/?state=wrong&code=ok", "127.0.0.1:4433", false)]
    [InlineData("GET", "/?state=expected&code=ok&state=other", "127.0.0.1:4433", false)]
    [InlineData("GET", "/?state=expected&code=ok&%63ode=other", "127.0.0.1:4433", false)]
    [InlineData("POST", "/?state=expected&code=ok", "127.0.0.1:4433", false)]
    [InlineData("GET", "/other?state=expected&code=ok", "127.0.0.1:4433", false)]
    [InlineData("GET", "/?state=expected&code=ok", "127.0.0.1:4434", false)]
    [InlineData("GET", "/?state=expected&code=ok&error=access_denied", "127.0.0.1:4433", false)]
    [InlineData("GET", "/?state=expected&error=access_denied", "127.0.0.1:4433", true)]
    public void Invalid_or_declined_browser_responses_never_admit_a_code(string method, string target, string host, bool expectedDenial)
    {
        var callback = $"{method} {target} HTTP/1.1\r\nHost: {host}\r\n\r\n";
        Assert.Null(FilesDriveAuthorization.ParseCallback(callback, "expected", new(IPAddress.Loopback, 4433), out var declined));
        Assert.Equal(expectedDenial, declined);
    }

    [Fact]
    public async Task Token_exchange_requires_the_granted_scope_and_lasting_permission()
    {
        var token = TestContext.Current.CancellationToken;
        using var partial = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"access_token":"fixture","refresh_token":"fixture","token_type":"Bearer","expires_in":3600,"scope":"email"}""")
        };
        var failure = await Assert.ThrowsAsync<DriveFailure>(() => FilesDriveAuthorization.ReadTokenAsync(partial, true, token));
        Assert.DoesNotContain("fixture", failure.Message);
        using var incomplete = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"access_token":"fixture","token_type":"Bearer","expires_in":"30","scope":"https://www.googleapis.com/auth/drive"}""")
        };
        await Assert.ThrowsAsync<DriveFailure>(() => FilesDriveAuthorization.ReadTokenAsync(incomplete, true, token));
        using var refused = new HttpResponseMessage(HttpStatusCode.BadRequest)
        { Content = new StringContent("""{"error":"invalid_grant","error_description":"opaque provider detail"}""") };
        var revoked = await Assert.ThrowsAsync<DriveFailure>(() => FilesDriveAuthorization.ReadTokenAsync(refused, false, token));
        Assert.True(revoked.Reconnect);
        Assert.DoesNotContain("opaque provider detail", revoked.Message);
    }

    private static Dictionary<string,string> ParseForm(string text) => text.Split('&').Select(pair => pair.Split('=', 2))
        .ToDictionary(pair => WebUtility.UrlDecode(pair[0]), pair => WebUtility.UrlDecode(pair[1]));

    internal sealed class LoopbackBrowser : IOAuthBrowserLauncher, IDisposable
    {
        private readonly TcpClient _client = new();
        public Uri? Authorization { get; private set; }
        public async Task LaunchAsync(Uri uri, CancellationToken token)
        {
            Authorization = uri;
            var args = ParseForm(uri.Query.TrimStart('?'));
            var redirect = new Uri(args["redirect_uri"]);
            if (redirect.Host != "127.0.0.1" || redirect.AbsolutePath != "/") throw new InvalidOperationException();
            await _client.ConnectAsync(IPAddress.Loopback, redirect.Port, token);
            var request = $"GET /?state={args["state"]}&code=fixture%2Bpermission HTTP/1.1\r\nHost: {redirect.Authority}\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(request);
            await _client.GetStream().WriteAsync(bytes.AsMemory(..12), token);
            await _client.GetStream().WriteAsync(bytes.AsMemory(12), token);
        }
        public async Task<string> ReadResponseAsync(CancellationToken token)
        {
            using var reader = new StreamReader(_client.GetStream(), Encoding.ASCII);
            return await reader.ReadToEndAsync(token);
        }
        public void Dispose() => _client.Dispose();
    }
}
