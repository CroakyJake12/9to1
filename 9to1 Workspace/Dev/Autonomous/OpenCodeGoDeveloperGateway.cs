using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HavenOS.Apps.Dev.Autonomous;

/// <summary>
/// Managed native admission for the authorised OpenCode Go route through the
/// canonical developer mission engine (<see cref="IDeveloperModelGateway"/>).
/// This is the autonomous-host counterpart of the desktop Dulche provider
/// <c>OpenCodeGoModelProvider</c>: same official endpoint
/// (<c>https://opencode.ai/zen/go/v1/</c>, OpenAI-compatible chat completions),
/// same refusal of the pay-per-use Zen base, and the same rule that the API key
/// comes only from the canonical protected credential store supplied by the
/// composition root through <c>resolveApiKey</c>. No key is ever read from
/// environment variables, OpenCode CLI configuration or any client database,
/// and a missing key surfaces the exact setup blocker with no network call and
/// no silent fallback to another provider or route.
/// </summary>
public sealed class OpenCodeGoDeveloperGateway : IDeveloperModelGateway, IDisposable
{
    /// <summary>Canonical provider id used by Dulche routes and the secret store.</summary>
    public const string ProviderId = "opencode-go";

    /// <summary>Canonical secret name inside the protected credential store.</summary>
    public const string SecretName = "api-key";

    /// <summary>The only authorised Go endpoint admitted by this gateway.</summary>
    public const string DefaultEndpoint = "https://opencode.ai/zen/go/v1/";

    /// <summary>Bounded concurrent runs admitted by one gateway instance.</summary>
    public const int MaxConcurrentRuns = 8;

    /// <summary>
    /// Precise operator setup blocker shown when no entitled key is configured.
    /// Kept byte-identical to the desktop provider's blocker (asserted by tests
    /// on both compositions) so every surface gives the same instruction.
    /// </summary>
    public const string SetupBlockerMessage =
        "OpenCode Go is not configured: no API key is stored for 'opencode-go' in the canonical credential store. " +
        "Subscribe to OpenCode Go in the OpenCode Zen console (https://opencode.ai/auth), copy the API key, " +
        "then store it via IProviderSecretStore.SetAsync(\"opencode-go\", \"api-key\", key) and enable the provider. " +
        "No fallback provider or paid route will be used silently.";

    private readonly Func<CancellationToken, Task<string?>> _resolveApiKey;
    private readonly HttpClient _http;
    private readonly string _sessionId;
    private readonly SemaphoreSlim _runs = new(MaxConcurrentRuns, MaxConcurrentRuns);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeRuns = new(StringComparer.Ordinal);
    private volatile IReadOnlySet<string> _advertised = new HashSet<string>(StringComparer.Ordinal);
    private bool _disposed;

    /// <param name="resolveApiKey">
    /// Canonical secret resolver supplied by the composition root. It must read
    /// only the protected credential store (<c>opencode-go</c>/<c>api-key</c>);
    /// this gateway never reads environment variables or external client files.
    /// </param>
    /// <param name="handler">Optional transport for tests; production uses a plain HTTP handler.</param>
    /// <param name="endpoint">Optional endpoint override; must stay inside the authorised Go namespace.</param>
    /// <param name="sessionId">Stable opaque <c>x-opencode-session</c> routing id (relay-required).</param>
    public OpenCodeGoDeveloperGateway(
        Func<CancellationToken, Task<string?>> resolveApiKey,
        HttpMessageHandler? handler = null,
        string? endpoint = null,
        string? sessionId = null)
    {
        ArgumentNullException.ThrowIfNull(resolveApiKey);
        Endpoint = ValidateEndpoint(endpoint ?? DefaultEndpoint);
        _resolveApiKey = resolveApiKey;
        _sessionId = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId;
        _http = new HttpClient(handler ?? new HttpClientHandler(), disposeHandler: true)
        {
            BaseAddress = new Uri(Endpoint, UriKind.Absolute),
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>The validated endpoint actually used (never the pay-per-use Zen base).</summary>
    public string Endpoint { get; }

    /// <summary>Stable opaque session id sent as <c>x-opencode-session</c> on every request.</summary>
    public string SessionId => _sessionId;

    /// <summary>Model ids most recently advertised by the entitled catalogue (routing cache).</summary>
    public IReadOnlySet<string> AdvertisedModelIds => _advertised;

    private static string ValidateEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, "opencode.ai", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !(uri.AbsolutePath.StartsWith("/zen/go/v1", StringComparison.Ordinal)
                || uri.AbsolutePath.StartsWith("/inference/go/v1", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "OpenCode Go requires the authorised Go endpoint (https://opencode.ai/zen/go/v1/). " +
                "Refusing other endpoints, including the pay-per-use Zen base, so no paid fallback can occur silently.");
        }
        return uri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) ? uri.AbsoluteUri : uri.AbsoluteUri + "/";
    }

    private async Task<string> RequireApiKeyAsync(CancellationToken cancellationToken)
    {
        var key = await _resolveApiKey(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException(SetupBlockerMessage);
        return key;
    }

    private HttpRequestMessage Authorised(HttpMethod method, string relative, string key, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, relative) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.TryAddWithoutValidation("x-opencode-session", _sessionId);
        return request;
    }

    public async Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string? key;
        try { key = await _resolveApiKey(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        if (string.IsNullOrWhiteSpace(key))
        {
            _advertised = new HashSet<string>(StringComparer.Ordinal);
            // Exact blocker, not a generic phase: admission must tell the operator
            // precisely how to configure the entitled route (and make no network call).
            // IOException mirrors the socket gateway's unavailable-daemon failure
            // type, so mission creation keeps its preferred-model fallback while
            // the run loop surfaces this exact message instead of a phase label.
            throw new IOException(SetupBlockerMessage);
        }

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = Authorised(HttpMethod.Get, "models", key);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, bounded.Token).ConfigureAwait(false);
        await DemandSuccessAsync(response, bounded.Token).ConfigureAwait(false);
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false)) as JsonObject
            ?? new JsonObject();
        var models = new List<DeveloperModelInfo>();
        if (root["data"] is JsonArray rows)
        {
            foreach (var row in rows.OfType<JsonObject>())
            {
                var id = row["id"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(id)) continue;
                var context = ReadInt(row["limit"]?["context"])
                    ?? ReadInt(row["context_length"]) ?? ReadInt(row["context_window"])
                    ?? ReadInt(row["max_context_length"]) ?? 0;
                models.Add(new DeveloperModelInfo(
                    id,
                    string.IsNullOrWhiteSpace(row["name"]?.ToString()) ? id : row["name"]!.ToString(),
                    "ready",
                    null,
                    context,
                    MaxConcurrentRuns,
                    "OpenCode Go (cloud)",
                    ProviderId,
                    CanStart: false));
            }
        }
        _advertised = models.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        return new DeveloperDulcheStatus("ready", false, models, HostResources(), _activeRuns.Count);
    }

    /// <summary>
    /// The Go relay exposes no count-tokens endpoint, so prompt sizing is a
    /// conservative local estimate (UTF-8 bytes/3 plus per-message overhead;
    /// overestimates rather than underestimates). Provider-confirmed token
    /// counts still return in the completion stream's usage object.
    /// </summary>
    public Task<int> CountTokensAsync(
        string modelId,
        IReadOnlyList<DeveloperChatMessage> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        ArgumentNullException.ThrowIfNull(messages);
        cancellationToken.ThrowIfCancellationRequested();
        long estimate = 0;
        foreach (var message in messages)
        {
            estimate += 4 + (Encoding.UTF8.GetByteCount(message.Content ?? "") + 2) / 3;
        }
        return Task.FromResult((int)Math.Min(estimate, int.MaxValue));
    }

    public async Task<DeveloperCompletionResult> StreamCompletionAsync(
        DeveloperCompletionRequest request,
        Action<DeveloperStreamChunk>? onChunk = null,
        Action<string>? onRunStarted = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ModelId);
        if (request.Messages.Count == 0)
            throw new ArgumentException("At least one message is required.", nameof(request));
        ObjectDisposedException.ThrowIf(_disposed, this);

        var key = await RequireApiKeyAsync(cancellationToken).ConfigureAwait(false);
        await _runs.WaitAsync(cancellationToken).ConfigureAwait(false);
        var runId = "opencode-go-" + Guid.NewGuid().ToString("N");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!_activeRuns.TryAdd(runId, linked))
            throw new InvalidOperationException("The OpenCode Go run identity was already issued.");
        try
        {
            // Only server-issued identities confer custody on the socket route;
            // here the gateway itself owns the HTTP run, so its identity is
            // issued before admission and StopRunAsync cancels it exactly.
            onRunStarted?.Invoke(runId);
            var started = Stopwatch.StartNew();
            var payload = BuildPayload(request);
            using var httpRequest = Authorised(HttpMethod.Post, "chat/completions", key,
                new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"));
            using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            await DemandSuccessAsync(response, linked.Token).ConfigureAwait(false);

            var content = new StringBuilder();
            var reasoning = new StringBuilder();
            string? finishReason = null;
            var promptTokens = 0;
            var completionTokens = 0;
            var completed = false;
            await using var stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (await reader.ReadLineAsync(linked.Token).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var raw = line[5..].Trim();
                if (raw.Length == 0) continue;
                if (raw == "[DONE]") { completed = true; break; }
                var parsed = DulcheUnixSocketGateway.ParseSseChunk(raw, runId);
                if (parsed.ErrorMessage is not null)
                    throw new IOException(parsed.ErrorMessage);
                if (!string.IsNullOrEmpty(parsed.Chunk.ContentDelta)) content.Append(parsed.Chunk.ContentDelta);
                if (!string.IsNullOrEmpty(parsed.Chunk.ReasoningDelta)) reasoning.Append(parsed.Chunk.ReasoningDelta);
                if (!string.IsNullOrEmpty(parsed.Chunk.FinishReason)) finishReason = parsed.Chunk.FinishReason;
                if (parsed.Chunk.PromptTokens is > 0) promptTokens = parsed.Chunk.PromptTokens.Value;
                if (parsed.Chunk.CompletionTokens is > 0) completionTokens = parsed.Chunk.CompletionTokens.Value;
                if (!string.IsNullOrEmpty(parsed.Chunk.ContentDelta)
                    || !string.IsNullOrEmpty(parsed.Chunk.ReasoningDelta)
                    || parsed.Chunk.FinishReason is not null
                    || parsed.Chunk.PromptTokens is not null
                    || parsed.Chunk.CompletionTokens is not null)
                {
                    onChunk?.Invoke(parsed.Chunk);
                }
            }
            if (!completed || string.IsNullOrWhiteSpace(finishReason))
                throw new EndOfStreamException("OpenCode Go stream ended without a terminal choice and [DONE]. Inspect the saved run for its outcome.");
            started.Stop();
            return new DeveloperCompletionResult(
                runId, request.ModelId, content.ToString(), reasoning.ToString(),
                finishReason, promptTokens, completionTokens, null, started.Elapsed);
        }
        finally
        {
            _activeRuns.TryRemove(runId, out _);
            _runs.Release();
        }
    }

    public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dulcheRunId);
        cancellationToken.ThrowIfCancellationRequested();
        if (_activeRuns.TryGetValue(dulcheRunId, out var linked))
        {
            linked.Cancel();
            return Task.CompletedTask;
        }
        throw new IOException($"OpenCode Go run '{dulcheRunId}' is not an active run owned by this gateway; cancellation remains unconfirmed.");
    }

    internal static JsonObject BuildPayload(DeveloperCompletionRequest request)
    {
        var messages = new JsonArray();
        foreach (var message in request.Messages)
        {
            messages.Add(new JsonObject { ["role"] = message.Role, ["content"] = message.Content });
        }
        var payload = new JsonObject
        {
            ["model"] = request.ModelId,
            ["messages"] = messages,
            ["max_tokens"] = Math.Clamp(request.MaxTokens, 64, 32768),
            ["temperature"] = request.Temperature,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true }
        };
        if (request.RequireJsonObject)
            payload["response_format"] = new JsonObject { ["type"] = "json_object" };
        return payload;
    }

    private static DeveloperResourceSnapshot HostResources()
    {
        long availableMiB = 0, totalMiB = 0;
        try
        {
            var info = GC.GetGCMemoryInfo();
            totalMiB = info.TotalAvailableMemoryBytes / (1024L * 1024L);
            availableMiB = Math.Max(0, (info.TotalAvailableMemoryBytes - info.MemoryLoadBytes) / (1024L * 1024L));
        }
        catch (InvalidOperationException) { }
        if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                    totalMiB = ParseKiB(line);
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    availableMiB = ParseKiB(line);
                if (totalMiB > 0 && availableMiB > 0) break;
            }
        }
        long diskFree = 0;
        try
        {
            var root = Path.GetPathRoot(Environment.CurrentDirectory);
            if (!string.IsNullOrEmpty(root))
                diskFree = new DriveInfo(root).AvailableFreeSpace;
        }
        catch (IOException) { }
        return new DeveloperResourceSnapshot(availableMiB, totalMiB, diskFree, null, []);
    }

    private static long ParseKiB(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out var kiB) ? kiB / 1024 : 0;
    }

    private static int? ReadInt(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<int>(out var number) ? number
        : int.TryParse(node?.ToString(), out var parsed) ? parsed : null;

    private static async Task DemandSuccessAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode) return;
        var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        try
        {
            if (JsonNode.Parse(text) is { } doc)
                text = (doc["error"]?["message"] ?? doc["error"] ?? doc["message"])?.ToString() ?? text;
        }
        catch (JsonException) { }
        throw new HttpRequestException(
            $"OpenCode Go returned {(int)response.StatusCode}: {text[..Math.Min(text.Length, 400)]}",
            null, response.StatusCode);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var run in _activeRuns.Values)
        {
            try { run.Cancel(); } catch (ObjectDisposedException) { }
        }
        _activeRuns.Clear();
        _http.Dispose();
        _runs.Dispose();
    }
}

/// <summary>
/// Explicit per-model routing between the resident local Dulche gateway and
/// managed OpenCode Go admission. A model is routed to OpenCode Go only when
/// the Go gateway's entitled catalogue advertised it (or it is the documented
/// free-route model before the first status refresh); every other model stays
/// on the local route. There is no fallback in either direction: a Go model
/// without a configured key surfaces the exact setup blocker from the Go
/// gateway, and a local model is never sent to the cloud route.
/// </summary>
public sealed class CompositeDeveloperGateway(
    IDeveloperModelGateway local,
    OpenCodeGoDeveloperGateway cloud) : IDeveloperModelGateway
{
    /// <summary>Documented free-route model admitted before the first catalogue refresh.</summary>
    public const string FreeRouteModelId = "muse-ember-1.1-free";

    private readonly IDeveloperModelGateway _local = local ?? throw new ArgumentNullException(nameof(local));
    private readonly OpenCodeGoDeveloperGateway _cloud = cloud ?? throw new ArgumentNullException(nameof(cloud));

    /// <summary>True when this request's explicit model selection belongs to the Go route.</summary>
    public bool IsCloudModel(string modelId) =>
        !string.IsNullOrWhiteSpace(modelId)
        && (string.Equals(modelId.Trim(), FreeRouteModelId, StringComparison.OrdinalIgnoreCase)
            || _cloud.AdvertisedModelIds.Contains(modelId.Trim()));

    private IDeveloperModelGateway Route(string modelId) => IsCloudModel(modelId) ? _cloud : _local;

    public async Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        DeveloperDulcheStatus? localStatus = null;
        DeveloperDulcheStatus? cloudStatus = null;
        try { localStatus = await _local.GetStatusAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException) { }
        try { cloudStatus = await _cloud.GetStatusAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException) { }

        if (localStatus is null && cloudStatus is null)
            throw new IOException("Neither the local Dulche gateway nor OpenCode Go reported status.");
        var models = new List<DeveloperModelInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in (localStatus?.Models ?? []).Concat(cloudStatus?.Models ?? []))
        {
            if (seen.Add(model.Id)) models.Add(model);
        }
        var ready = string.Equals(localStatus?.Phase, "ready", StringComparison.OrdinalIgnoreCase)
            || string.Equals(cloudStatus?.Phase, "ready", StringComparison.OrdinalIgnoreCase);
        var phase = ready ? "ready" : localStatus?.Phase ?? cloudStatus?.Phase ?? "unknown";
        return new DeveloperDulcheStatus(
            phase,
            localStatus?.StopAll == true,
            models,
            localStatus?.Resources ?? cloudStatus!.Resources,
            (localStatus?.ActiveAgentsCount ?? 0) + (cloudStatus?.ActiveAgentsCount ?? 0));
    }

    public Task<int> CountTokensAsync(string modelId, IReadOnlyList<DeveloperChatMessage> messages, CancellationToken cancellationToken = default) =>
        Route(modelId).CountTokensAsync(modelId, messages, cancellationToken);

    public Task<DeveloperCompletionResult> StreamCompletionAsync(
        DeveloperCompletionRequest request,
        Action<DeveloperStreamChunk>? onChunk = null,
        Action<string>? onRunStarted = null,
        CancellationToken cancellationToken = default) =>
        Route(request.ModelId).StreamCompletionAsync(request, onChunk, onRunStarted, cancellationToken);

    public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default) =>
        dulcheRunId.StartsWith(OpenCodeGoDeveloperGateway.ProviderId + "-", StringComparison.Ordinal)
            ? _cloud.StopRunAsync(dulcheRunId, cancellationToken)
            : _local.StopRunAsync(dulcheRunId, cancellationToken);
}
