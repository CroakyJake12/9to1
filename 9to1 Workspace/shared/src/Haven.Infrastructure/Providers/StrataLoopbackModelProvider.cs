using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

// The local Strata router reads POST bodies by Content-Length. Buffer the
// original JSON once so HttpClient knows its UTF-8 byte count before sending.
// This applies equally to the capability check and to chat/tool requests.
// Only outgoing JSON is buffered. Streamed responses stay incremental.
internal sealed class StrataRequestLengthHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post && request.Content is JsonContent body)
        {
            await body.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
            if (body.Headers.ContentLength is not > 0)
                throw new InvalidDataException("Strata needs a non-empty JSON request with a known byte length.");
        }
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Explicit connection to an existing Strata server on this device. Owns no
/// server, weights or private-context authority. Passive discovery never loads a model.</summary>
public sealed class StrataLoopbackModelProvider(
    IHttpClientFactory clients, IProviderConfigurationStore configurations,
    IProviderSecretStore secrets, ProviderUsageCaptureBuffer usageCapture, DulcheCapabilityResolver? resolver = null)
    : OpenAiCompatibleModelProviderBase(clients, configurations, secrets, usageCapture, resolver)
{
    public const string ProviderId = "strata-local";
    public const string DefaultUrl = "http://127.0.0.1:8081/v1/";
    private string? _toolsFingerprint;
    public override string Id => ProviderId;
    public override string DisplayName => "Strata on this device";
    public override ModelProviderKind Kind => ModelProviderKind.OpenAICompatible;
    public override bool IsLocal => true;
    protected override string DefaultEndpoint => DefaultUrl;
    protected override bool RequiresApiKey => false;

    public static bool IsAllowedEndpoint(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        IPAddress.TryParse(uri.DnsSafeHost, out var ip) && (ip.Equals(IPAddress.Loopback) || ip.Equals(IPAddress.IPv6Loopback)) &&
        uri.AbsolutePath.TrimEnd('/') == "/v1";

    protected override void ValidateConfiguration(ProviderConfiguration configuration)
    {
        if (configuration.Id != ProviderId || !configuration.IsLocal || configuration.AllowCloudFallback ||
            !IsAllowedEndpoint(configuration.Endpoint))
            throw new InvalidOperationException("Strata requires an explicitly local literal-loopback /v1 endpoint with cloud fallback disabled.");
    }

    public static SocketsHttpHandler CreateTransportHandler() => new()
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false, MaxConnectionsPerServer = 64,
        ConnectCallback = async (context, token) =>
        {
            if (!IPAddress.TryParse(context.DnsEndPoint.Host, out var address) || !IPAddress.IsLoopback(address))
                throw new HttpRequestException("Strata transport refused a non-loopback destination.");
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
    };

    public override async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
            var status = await ReadStatusAsync(client, cancellationToken).ConfigureAwait(false);
            if (!status.Loaded) Volatile.Write(ref _toolsFingerprint, null);
            return new(Id, true, status.Loaded
                ? $"Strata is connected; configured model {status.Model} is loaded. Generation and tools require their own checks."
                : $"Strata is connected; configured model {status.Model} is unloaded. No ready model is offered; passive discovery does not load weights.",
                Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            Volatile.Write(ref _toolsFingerprint, null);
            return new(Id, false, error.Message, Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
        }
    }

    public override async Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken)
    {
        var configuration = await ReadConfigurationAsync(cancellationToken).ConfigureAwait(false);
        if (configuration is null || !configuration.IsEnabled) return [];
        using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
        var status = await ReadStatusAsync(client, cancellationToken).ConfigureAwait(false);
        if (!status.Loaded) { Volatile.Write(ref _toolsFingerprint, null); return []; }
        using var response = await client.GetAsync("models", cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
        // The service reports one primary context and the explicit probe
        // exercises only that model. Discovery may also list independent
        // models and aliases. A duplicate routing name cannot inherit proof.
        var properties = await RuntimeDocumentAsync(client, "/props", cancellationToken).ConfigureAwait(false);
        // Some runtimes wake a sleeping model when queried for slots.
        var sleeping = properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty("is_sleeping", out var sleep)
            && sleep.ValueKind != JsonValueKind.False;
        var slots = sleeping ? default : await RuntimeDocumentAsync(client, "/slots", cancellationToken).ConfigureAwait(false);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in data.EnumerateArray())
        {
            if (Text(row, "id") is not { Length: > 0 and <= 1024 } key) continue;
            if (!seen.Add(key) || row.EnumerateObject().Count(p => p.NameEquals("id")) != 1 ||
                row.EnumerateObject().Count(p => p.NameEquals("alias_of")) > 1)
                ambiguous.Add(key);
            if (key.Equals(status.Model, StringComparison.OrdinalIgnoreCase) &&
                (key != status.Model || row.TryGetProperty("alias_of", out var target) && target.ValueKind != JsonValueKind.Null))
                ambiguous.Add(key);
        }
        var primaryUnambiguous = !ambiguous.Contains(status.Model) &&
            status.Models.Count(name => name.Equals(status.Model, StringComparison.OrdinalIgnoreCase)) == 1;
        var choices = await CapabilityResolver.ReadPreferencesAsync(cancellationToken).ConfigureAwait(false);
        var models = new List<ProviderModelDescriptor>();
        foreach (var item in data.EnumerateArray())
        {
            var id = Text(item, "id");
            var aliasOf = Text(item, "alias_of");
            if (string.IsNullOrWhiteSpace(id) || id.Length > 1024 ||
                (!status.AllowsModel(id) && (aliasOf is null || !status.AllowsModel(aliasOf)))) continue;
            if (item.TryGetProperty("status", out var state) && Text(state, "value") is { } value && value != "loaded") continue;
            if (ambiguous.Contains(id)) continue;
            var primary = primaryUnambiguous && id == status.Model;
            // A listed alias is selectable, but never inherits context, a probe
            // or modalities from a different model on a multi-model router.
            var report = ReadReport(item);
            var runtime = DulcheCapabilityResolver.RuntimeReport(properties, slots, id,
                primary && status.Models.Count == 1 && seen.Count == 1);
            var caps = new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Streaming };
            var proven = primary && status.Fingerprint is { } fingerprint &&
                (Volatile.Read(ref _toolsFingerprint) == fingerprint ||
                    ProviderConfigurationStore.HasToolCheck(configuration, id, fingerprint));
            var facts = new DulcheCapabilityResolver.Report(runtime.Context ?? report.Capacity ?? (primary ? status.Context : null),
                report.Tools == false ? false : runtime.Tools ?? report.Tools, runtime.Vision ?? report.Vision, runtime.Loaded);
            var descriptor = await CapabilityResolver.ResolveAsync(Id, client.BaseAddress!.AbsoluteUri,
                new(id, 0, "Strata", "", "", caps, DateTimeOffset.UtcNow), facts, true,
                primary && !sleeping && status.InFlight == 0 ? ct => CapabilityResolver.ProbeAsync(client, Id, id, ct) : null,
                cancellationToken, proven, choices).ConfigureAwait(false);
            models.Add(new(Id, true, descriptor, descriptor.ReportedContextWindow, id));
        }
        return models;
    }

    /// <summary>Explicit, bounded read-only generation probe. It executes no returned tool.
    /// Never called from passive connection/catalogue refresh. Busy/unloaded models are preserved.</summary>
    public async Task<ProviderHealthStatus> ProbeCapabilitiesAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
        var store = ConfigurationStore as ProviderConfigurationStore;
        var snapshot = store is null ? null : await store.ReadSnapshotAsync(Id, cancellationToken).ConfigureAwait(false);
        var before = await ReadStatusAsync(client, cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref _toolsFingerprint, null);
        if (!before.Loaded || before.Fingerprint is null || before.InFlight != 0)
            return new(Id, false, "Strata must be loaded, idle and report a stable service identity before an explicit capability test.", Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
        var nonce = Guid.NewGuid().ToString("N");
        var request = new
        {
            model = before.Model,
            messages = new[] { new { role = "user", content = "Call echo_probe exactly once with marker equal to " + nonce + ". Do not invent a result." } },
            tools = new[] { new { type = "function", function = new { name = "echo_probe", description = "Read-only protocol probe; no effects are executed.",
                parameters = new { type = "object", properties = new { marker = new { type = "string" } }, required = new[] { "marker" } } } } },
            tool_choice = "auto", max_tokens = 128, temperature = 0, reasoning_effort = "none", reasoning_budget_tokens = 0, stream = false
        };
        using var response = await client.PostAsJsonAsync("chat/completions", request, ProviderHttp.Json, cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var valid = ProviderHttp.MatchesProbe(document.RootElement, nonce);
        var after = await ReadStatusAsync(client, cancellationToken).ConfigureAwait(false);
        valid = valid && after.Loaded && after.Fingerprint == before.Fingerprint;
        if (store is not null && snapshot?.Configuration is { IsEnabled: true } current &&
            current.Endpoint.TrimEnd('/') == before.Endpoint.TrimEnd('/') &&
            ProviderConfigurationStore.HasToolCheck(current, before.Model, before.Fingerprint) != valid)
            await store.RecordToolCheckAsync(snapshot, before.Model, before.Fingerprint, valid, cancellationToken).ConfigureAwait(false);
        if (valid) Volatile.Write(ref _toolsFingerprint, before.Fingerprint);
        return new(Id, valid, valid ? "Strata returned the exact correlated tool-call probe. No tool effect was executed; project permissions and development checks remain separate."
            : "Strata did not return the exact tool-call probe, or its service/model changed. Tools remain unavailable.", Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
    }

    protected override object BuildChatPayload(OllamaChatRequest request, bool stream) => Bounded(base.BuildChatPayload(request, stream));
    protected override object BuildToolPayload(OllamaToolRequest request) => Bounded(base.BuildToolPayload(request));
    private static object Bounded(object payload)
    {
        var value = JsonSerializer.SerializeToElement(payload, ProviderHttp.Json).EnumerateObject().ToDictionary(x => x.Name, x => (object?)x.Value.Clone());
        if (!value.TryGetValue("max_tokens", out var existing) || existing is not JsonElement el || el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var n) || n <= 0)
            value["max_tokens"] = 8192;
        if (!value.ContainsKey("reasoning_effort"))
            value["reasoning_effort"] = "none";
        return value;
    }

    private static async Task<JsonElement> RuntimeDocumentAsync(HttpClient client, string path, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await client.GetAsync(path, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return default;
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false), cancellationToken: timeout.Token).ConfigureAwait(false);
            return document.RootElement.Clone();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return default; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException) { return default; }
    }

    private sealed record Status(string Endpoint, string Model, bool Loaded, long Started, int? Context, int? InFlight, IReadOnlySet<string> Models)
    {
        public string? Fingerprint => Started > 0 ? Endpoint + "|" + Started + ":" + Model : null;
        public bool AllowsModel(string id) => id == Model || Models.Contains(id);
    }
    private static async Task<Status> ReadStatusAsync(HttpClient client, CancellationToken token)
    {
        using var response = await client.GetAsync("status", token).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, "Strata", token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)); var root = doc.RootElement;
        if (Text(root, "service") != "strata" || Text(root, "model") is not { Length: > 0 and <= 1024 } model ||
            !root.TryGetProperty("loaded", out var loaded) || loaded.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidOperationException("The endpoint did not return a genuine Strata status shape.");
        long started = root.TryGetProperty("started", out var start) && start.ValueKind == JsonValueKind.Number && start.TryGetInt64(out var time) ? time : 0;
        int? context = null;
        if (root.TryGetProperty("context", out var ctx))
            context = ctx.ValueKind == JsonValueKind.Object && ctx.TryGetProperty("native", out var native)
                ? DulcheCapabilityResolver.Positive(native) : DulcheCapabilityResolver.Positive(ctx);
        int? inFlight = root.TryGetProperty("activity", out var activity) && activity.ValueKind == JsonValueKind.Object &&
            activity.TryGetProperty("in_flight", out var flight) && flight.ValueKind == JsonValueKind.Number &&
            flight.TryGetInt32(out var requests) && requests >= 0 ? requests : null;
        var extraModels = new HashSet<string>(StringComparer.Ordinal) { model };
        if (root.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in modelsEl.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 and <= 1024 } extra)
                    extraModels.Add(extra);
            }
        }
        return new(client.BaseAddress!.AbsoluteUri, model, loaded.GetBoolean(), started, context, inFlight, extraModels);
    }
    private static string? Text(JsonElement element, string property) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
