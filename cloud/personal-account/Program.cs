using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using NineToOne.PersonalAccount;

[assembly: SupportedOSPlatform("linux")]

if (args is not (["prepare", _, _, _] or ["preview", _] or ["serve", _]))
{
    Console.Error.WriteLine("Expected prepare STATE SSD_MOUNT UUID, preview STATE or serve STATE.");
    return 64;
}

var store = new AccountStore(args[1], args[0] != "serve");
using var processLock = new FileStream(Path.Combine(store.Root, "service.lock"),
    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
if (args[0] != "serve")
{
    store.Provision(args.Length == 4 ? args[2] : null, args.Length == 4 ? args[3] : null);
    Console.WriteLine("One private profile prepared. Sign-ups are closed.");
    return 0;
}

var builder = WebApplication.CreateSlimBuilder();
builder.Configuration.Sources.Clear();
builder.Logging.ClearProviders();
var port = store.Data.LocalOnly ? 19462 : 19461;
var allowed = store.Data.LocalOnly ? "127.0.0.1:19462" : "pilot.9to1.uk";
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Listen(IPAddress.Loopback, port);
    options.Limits.MaxRequestBodySize = PrivateVault.Limit;
    options.Limits.MaxRequestHeadersTotalSize = 16384;
    options.Limits.MaxConcurrentConnections = 16;
    options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
    options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(45);
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddFixedWindowLimiter("account", l =>
    {
        l.PermitLimit = 30;
        l.Window = TimeSpan.FromMinutes(1);
        l.QueueLimit = 0;
        l.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
    });
});
using var login = new PersonalLogin(store);
var files = new PrivateVault(store);
using var principal = new SemaphoreSlim(1, 1);
using var transfer = new SemaphoreSlim(1, 1);
var app = builder.Build();
app.Use(async (ctx, next) =>
{
    var request = ctx.Request;
    ctx.Response.Headers.CacheControl = "private, no-store";
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    try
    {
        // Only the named tunnel can reach the public host at this local
        // listener. Its edge replaces X-Forwarded-Proto with the actual scheme.
        // Reject insecure traffic before reading credentials or file contents.
        var local = !request.Headers.ContainsKey("X-Forwarded-Proto") && !request.Headers.ContainsKey("CF-Ray") &&
            request.Host.Value == "127.0.0.1:" + port;
        if (!local && (store.Data.LocalOnly || !string.Equals(request.Host.Value, allowed, StringComparison.OrdinalIgnoreCase) ||
            request.Path == "/health" || request.Headers["X-Forwarded-Proto"] != "https"))
            throw new Rejection(404);
        if (!local)
            ctx.Response.Headers.StrictTransportSecurity = "max-age=86400";
        if (request.QueryString.HasValue || request.Headers.ContainsKey("Origin") ||
            request.Headers.ContainsKey("Sec-Fetch-Site") || request.Headers.ContainsKey("Cookie"))
            throw new Rejection(403);
        if (request.Path != "/health" && request.Headers["X-9to1-Client"] != "personal-v1")
            throw new Rejection(403);
        if (request.Method == "POST" && request.Path != "/v1/files" &&
            request.ContentLength is not (>= 0 and <= 8192)) throw new Rejection(413);
        await next(ctx);
    }
    catch (Exception error)
    {
        if (ctx.Response.HasStarted || ctx.RequestAborted.IsCancellationRequested) { ctx.Abort(); return; }
        ctx.Response.ContentLength = 0;
        ctx.Response.StatusCode = error switch
        {
            Rejection refusal => refusal.Status,
            UnauthorizedAccessException => 401,
            BadHttpRequestException bad => bad.StatusCode,
            ArgumentException or JsonException or FormatException => 400,
            CryptographicException or IOException or HttpRequestException or OperationCanceledException => 503,
            _ => 500
        };
        if (ctx.Response.StatusCode >= 500) Console.Error.WriteLine("Account operation unavailable (" + error.GetType().Name + ").");
    }
});
app.UseRateLimiter();
app.MapGet("/health", () => Results.Json(new { version = 1, registration = false }));
app.MapPost("/v1/{operation}", async (HttpContext ctx, string operation, CancellationToken token) =>
{
    var request = ctx.Request;
    if (operation == "files")
    {
        var session = login.Authenticate(Bearer(request));
        if (request.ContentType != "application/octet-stream" || request.ContentLength is not { } size ||
            request.Headers["X-9to1-Name"].ToString() is not { Length: > 0 and <= 1024 } encoded)
            throw new Rejection(400);
        var name = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded));
        if (!await transfer.WaitAsync(0, token)) throw new Rejection(429);
        try
        {
            var item = await files.UploadAsync(request.Body, name, size, () =>
            {
                if (login.Authenticate(Bearer(request)).SessionID != session.SessionID) throw new Rejection();
            }, token);
            return Results.Json(item);
        }
        finally { transfer.Release(); }
    }
    if (!await principal.WaitAsync(TimeSpan.FromSeconds(1), token)) throw new Rejection(429);
    try
    {
        switch (operation)
        {
            case "claim":
            case "authorize":
                return Results.Json(new { code = login.Authorize(await Read<Credentials>(request, token), operation == "claim") });
            case "exchange":
                return Results.Json(login.Exchange(await Read<Redeem>(request, token)));
            case "email":
                await login.SendMailAsync(await Read<Credentials>(request, token), null, token);
                return Results.NoContent();
            case "verify-address":
                await login.SendMailAsync(null, login.Authenticate(Bearer(request)).SessionID, token);
                return Results.NoContent();
            case "confirm-address":
                var verification = await Read<Verification>(request, token);
                login.EnrolEmail(login.Authenticate(Bearer(request)).SessionID, verification);
                return Results.NoContent();
            case "sign-out":
                login.SignOut(Bearer(request), null);
                return Results.NoContent();
            default:
                throw new Rejection(404);
        }
    }
    finally { principal.Release(); }
}).RequireRateLimiting("account");
app.MapGet("/v1/devices", (HttpRequest request) => Results.Json(login.Devices(Bearer(request))));
app.MapDelete("/v1/devices/{id:guid}", (HttpRequest request, Guid id) =>
{
    login.SignOut(Bearer(request), id);
    return Results.NoContent();
});
app.MapGet("/v1/files", (HttpRequest request) =>
{
    login.Authenticate(Bearer(request));
    return Results.Json(files.List());
});
app.MapGet("/v1/files/{id:guid}", async (HttpContext context, Guid id, CancellationToken token) =>
{
    login.Authenticate(Bearer(context.Request));
    if (!await transfer.WaitAsync(0, token)) throw new Rejection(429);
    try { await files.DownloadAsync(context.Response, id, token); }
    finally { transfer.Release(); }
});
Console.WriteLine("Personal account service ready on loopback. Registration disabled.");
await app.RunAsync();
return 0;

static string Bearer(HttpRequest request)
{
    var auth = request.Headers.Authorization.ToString();
    return auth.StartsWith("Bearer ", StringComparison.Ordinal) && auth.Length == 50
        ? auth[7..] : throw new Rejection();
}

static async Task<T> Read<T>(HttpRequest request, CancellationToken token) where T : class
{
    if (!request.HasJsonContentType()) throw new Rejection(415);
    return await request.ReadFromJsonAsync<T>(token) ?? throw new Rejection(400);
}
