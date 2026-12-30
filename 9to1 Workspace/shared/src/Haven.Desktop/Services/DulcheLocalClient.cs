using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>Device-local IPC to the independently supervised Dulche process.</summary>
public sealed partial class DulcheLocalClient
{
    private readonly HttpClient _http;
    private readonly bool _useInstalledService;
    internal string SocketIdentity { get; }
    private readonly Guid _session = Guid.NewGuid();
    private readonly SemaphoreSlim _connection = new(1);
    private readonly SemaphoreSlim _policyWrites = new(1);
    private readonly UserPreferencesService _preferences;
    private volatile bool _registered;

    // Keep each stream's own measurement. A request waiting for its first token
    // must never inherit the throughput of a previous or concurrent request.
    private readonly object _activityGate = new();
    private readonly Dictionary<GenerationActivity, double?> _generations = [];
    private double? _lastTokensPerSecond;

    private sealed class GenerationActivity : IDisposable
    {
        private readonly DulcheLocalClient _client;

        internal GenerationActivity(DulcheLocalClient client)
        {
            _client = client;
            lock (client._activityGate) client._generations.Add(this, null);
        }

        internal void Report(double rate)
        {
            if (!double.IsFinite(rate) || rate <= 0) return;
            lock (_client._activityGate) _client._generations[this] = rate;
        }

        public void Dispose()
        {
            lock (_client._activityGate)
                if (_client._generations.Remove(this, out var rate))
                    _client._lastTokensPerSecond = rate;
        }
    }

    internal (int ActiveRequests, double? TokensPerSecond) ReadActivitySnapshot()
    {
        lock (_activityGate)
        {
            return (_generations.Count, _generations.Count switch
            {
                0 => _lastTokensPerSecond,
                1 => _generations.Values.Single(),
                _ => null // Several independent streams have no single current rate.
            });
        }
    }

    public DulcheLocalClient(UserPreferencesService preferences) : this(preferences, (string?)null) { }

    internal DulcheLocalClient(UserPreferencesService preferences, string? socketPath)
    {
        _preferences = preferences;
        _useInstalledService = socketPath is null && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DULCHE_SOCKET"));
        var configured = socketPath ?? Environment.GetEnvironmentVariable("DULCHE_SOCKET");
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        SocketIdentity = !string.IsNullOrWhiteSpace(configured) ? configured :
            !string.IsNullOrWhiteSpace(runtime) ? Path.Combine(runtime, "9to1-dulche", "api.sock") : string.Empty;
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            ConnectCallback = async (_, token) =>
            {
                if (!OperatingSystem.IsLinux())
                    throw new PlatformNotSupportedException("Dulche requires its local Linux service.");
                var path = SocketIdentity;
                if (!Path.IsPathFullyQualified(path))
                    throw new IOException("Dulche requires an absolute Unix socket path.");
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost/"), Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = Haven.Infrastructure.ProviderStreamDeadline.MaximumBufferedBytes
        };
    }

    internal DulcheLocalClient(UserPreferencesService preferences, HttpMessageHandler handler)
    {
        _preferences = preferences;
        // An externally supplied handler has no verified socket identity.
        // It must never inherit the installed daemon's profile overrides.
        SocketIdentity = $"dulche://session/{_session:N}";
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost/"), Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = Haven.Infrastructure.ProviderStreamDeadline.MaximumBufferedBytes
        };
    }

    public static readonly string[] Policies = ["always", "resources", "active", "never"];
    public static readonly string[] PolicyNames = ["Always", "While Resources are Free", "While Active", "Never"];

    public async Task ObserveInitialConnectionAsync()
    {
        try
        {
            await ConnectAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException or PlatformNotSupportedException)
        {
            System.Diagnostics.Trace.TraceInformation("Dulche connection unavailable: {0}", e.Message);
        }
    }

    public string SavedPolicy => _preferences.DulchePolicy;

    public async Task ConnectAsync(CancellationToken token)
    {
        await _connection.WaitAsync(token);
        try
        {
            await PostAsync("frontend/connect", new
            {
                session_id = _session,
                pid = Environment.ProcessId
            }, token);
            _registered = true;
        }
        finally { _connection.Release(); }
    }

    public async Task RecordAcceptedUserExitAsync()
    {
        if (!_registered)
            return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await ConnectAsync(timeout.Token);
            await PostAsync("frontend/close", new
            {
                session_id = _session,
                reason = "user"
            }, timeout.Token);
        }
        catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException or PlatformNotSupportedException)
        {
            System.Diagnostics.Trace.TraceWarning("Dulche close receipt unavailable: {0}", e.Message);
        }
    }

    public async Task SelectPolicyAsync(string policy, CancellationToken token)
    {
        if (!Policies.Contains(policy))
            throw new ArgumentOutOfRangeException(nameof(policy));
        await _policyWrites.WaitAsync(token);
        try
        {
            if (!_registered) await ConnectAsync(token);
            await PostAsync("settings", new { policy }, token);
            _preferences.SetDulchePolicy(policy);
        }
        finally { _policyWrites.Release(); }
    }

    public async Task<JsonNode> GetAsync(string route, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "v1/" + route);
        return await ReadAsync(request, token);
    }

    public Task<JsonNode> PostAsync(string route, object body, CancellationToken token) =>
        PostAsync(route, body, token, null);

    public async Task<JsonNode> PostAsync(string route, object body, CancellationToken token, string? idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/" + route)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json")
        };
        if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await ReadAsync(request, token);
    }

    private async Task<JsonNode> ReadAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
        var modelTransition = request.Method == HttpMethod.Post &&
            request.RequestUri?.OriginalString.StartsWith("v1/models/", StringComparison.Ordinal) == true;
        bounded.CancelAfter(modelTransition ? TimeSpan.FromMinutes(8) : TimeSpan.FromSeconds(15));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, bounded.Token);
        await DemandSuccess(response, bounded.Token);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(bounded.Token)) ?? new JsonObject();
    }

    public IAsyncEnumerable<string> StreamAsync(string model, IReadOnlyList<Dictionary<string, string>> messages,
        Action<string> runStarted, CancellationToken token) =>
        StreamDirectChatAsync(new { model, messages, stream = true }, runStarted, token);

    internal IAsyncEnumerable<string> StreamLocalModelAsync(object payload, CancellationToken token,
        Func<CancellationToken, Task>? guard = null, Haven.Application.ChatGenerationRate? rate = null,
        Action<string>? observeLimit = null) =>
        StreamChatAsync(payload, null, ownsIncompleteRun: true, token, validatePrivate: guard, generation: rate, observeLimit: observeLimit);

    internal IAsyncEnumerable<string> StreamLocalToolModelAsync(object payload, Action<JsonNode> observe, CancellationToken token,
        Func<CancellationToken, Task>? guard = null, Haven.Application.ChatGenerationRate? rate = null,
        Action<string>? observeLimit = null) =>
        StreamChatAsync(payload, null, ownsIncompleteRun: true, token, observe, allowToolCalls: true, validatePrivate: guard, generation: rate, observeLimit: observeLimit);

    private async Task<HttpClient> OpenPrivateTransportAsync(Func<CancellationToken, Task> validate, CancellationToken token)
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!_useInstalledService || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DULCHE_SOCKET")) ||
            string.IsNullOrWhiteSpace(runtime))
            throw new UnauthorizedAccessException("Private references require the installed local Dulche service.");
        // No pooled connection, injected transport, redirects, proxy, or fallback
        // can replace the concrete endpoint after the last provenance check.
        var stream = await HomeDulcheLinuxBrokerAdapter.ConnectVerifiedLocalModelAsync(
            Path.Combine(runtime, "9to1-dulche", "api.sock"), token).ConfigureAwait(false);
        try
        {
            await validate(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new PrivateHttpClient(stream);
        }
        catch { stream.Dispose(); throw; }
    }

    private sealed class PrivateHttpClient : HttpClient
    {
        private readonly Stream _stream;
        internal PrivateHttpClient(Stream stream) : base(CreateHandler(stream))
        {
            _stream = stream;
            BaseAddress = new Uri("http://localhost/");
            Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        }

        private static SocketsHttpHandler CreateHandler(Stream stream)
        {
            var handedOff = 0;
            return new SocketsHttpHandler
            {
                UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
                ConnectCallback = (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (Interlocked.Exchange(ref handedOff, 1) != 0)
                        throw new IOException("The verified model connection was lost.");
                    return ValueTask.FromResult(stream);
                }
            };
        }

        protected override void Dispose(bool disposing)
        {
            try { base.Dispose(disposing); }
            finally { if (disposing) _stream.Dispose(); }
        }
    }

    private async IAsyncEnumerable<string> StreamChatAsync(object payload, Action<string>? runStarted,
        bool ownsIncompleteRun, [EnumeratorCancellation] CancellationToken token,
        Action<JsonNode>? observe = null, bool allowToolCalls = false, Func<CancellationToken, Task>? validatePrivate = null,
        Haven.Application.ChatGenerationRate? generation = null, Action<string>? observeLimit = null)
    {
        generation?.Start();
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
        {
            Content = JsonContent.Create(payload),
        };
        // A cancellation already present cannot have dispatched this request. After the
        // attempt begins, transport failure alone cannot disprove daemon job admission.
        token.ThrowIfCancellationRequested();
        using var guarded = validatePrivate is null ? null :
            await OpenPrivateTransportAsync(validatePrivate, token).ConfigureAwait(false);
        using var activity = new GenerationActivity(this);
        HttpResponseMessage response;
        using var headers = CancellationTokenSource.CreateLinkedTokenSource(token);
        headers.CancelAfter(Haven.Infrastructure.ProviderStreamDeadline.Response);
        try { response = await (guarded ?? _http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headers.Token).ConfigureAwait(false); }
        catch (Exception failure) when (ownsIncompleteRun && (failure is HttpRequestException or IOException or OperationCanceledException))
        {
            throw new DulcheRunStopUnconfirmedException(null,
                "Dulche did not return a run identity after the completion request was attempted; its remote stop is unconfirmed.", failure);
        }
        StreamReader? reader = null;
        string? runId = null;
        var accepted = false;
        var completed = false;
        var channel = new Haven.Infrastructure.PublicAssistantChannel();
        var progress = new Haven.Infrastructure.ProviderStreamDeadline.Progress();
        string? finishReason = null;
        Exception? streamFailure = null;
        try
        {
            try
            {
                await DemandSuccess(response, token, observeLimit).ConfigureAwait(false);
                accepted = true;
                runId = ReadIssuedRunId(response);
                if (runId is not null) runStarted?.Invoke(runId);
                reader = new StreamReader(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false),
                    System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);
            }
            catch (Exception failure) { streamFailure = failure; }
            while (streamFailure is null && !completed)
            {
                string? content = null;
                try
                {
                    var line = await Haven.Infrastructure.ProviderStreamDeadline.ReadDataLineAsync(reader!, token, progress).ConfigureAwait(false);
                    if (line is null)
                        throw new EndOfStreamException("Dulche disconnected before the response completed. Open the saved run for its outcome.");
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    var data = line[5..].Trim();
                    if (data == "[DONE]")
                    {
                        if (ownsIncompleteRun && (allowToolCalls
                            ? finishReason is not ("stop" or "tool_calls")
                            : finishReason is not ("stop" or "length")))
                            throw new InvalidDataException("Dulche finished without confirming a text response.");
                        if (allowToolCalls && finishReason == "tool_calls") channel.DemandToolBoundary();
                        else channel.ObserveFinish(generation, finishReason == "stop");
                        // daemon.py emits [DONE] after the job reaches a terminal state.
                        // A finish_reason chunk alone can precede that state transition.
                        completed = true;
                        break;
                    }
                    if (data.Length == 0) continue;
                    var chunk = JsonNode.Parse(data);
                    if (chunk?["error"] is { } error)
                    {
                        observeLimit?.Invoke(Explain(error));
                        throw new IOException("Dulche could not complete this model request. Check the selected model and context limit.");
                    }
                    if (chunk?["timings"] is JsonObject timings &&
                        timings["predicted_per_second"] is JsonValue speed && speed.TryGetValue<double>(out var rate))
                    {
                        activity.Report(rate);
                        generation?.Observe(rate, null);
                    }
                    if (generation != null && chunk?["usage"] is JsonObject usage &&
                        usage["completion_tokens"] is JsonValue count && count.TryGetValue<long>(out var tokens))
                        generation.Observe(null, tokens);
                    if (generation != null && chunk?["usage"] is JsonObject stats &&
                        stats["prompt_tokens"] is JsonValue supplied && supplied.TryGetValue<long>(out var inputCount))
                        generation.ObserveUsage(inputCount, stats["completion_tokens"] is JsonValue generated &&
                            generated.TryGetValue<long>(out var outputCount) ? outputCount : null);
                    var choices = chunk?["choices"]?.AsArray();
                    if (choices is { Count: > 1 }) throw new InvalidDataException("Dulche returned competing responses.");
                    var choice = choices?.FirstOrDefault();
                    if (choice?["finish_reason"]?.GetValue<string>() is { } reason)
                    {
                        if (finishReason is not null && finishReason != reason)
                            throw new InvalidDataException("Dulche returned conflicting completion reasons.");
                        finishReason = reason;
                    }
                    using var document = JsonDocument.Parse(data, new JsonDocumentOptions { AllowDuplicateProperties = false });
                    progress.ObserveOpenAi(document.RootElement);
                    content = channel.ReadDelta(document.RootElement);
                    if (allowToolCalls && choice?["delta"]?["tool_calls"] is not null &&
                        !channel.AllowsToolFrame(document.RootElement))
                        throw new InvalidDataException("Dulche returned a private or ambiguous function call.");
                    if (chunk is not null) observe?.Invoke(chunk);
                }
                catch (Exception failure) { streamFailure = failure; break; }
                if (!allowToolCalls && runStarted is null && progress.TakeFirstGeneration() || !string.IsNullOrEmpty(content))
                    yield return content ?? string.Empty;
            }
        }
        finally
        {
            var failures = new List<Exception>();
            if (streamFailure is not null) failures.Add(streamFailure);
            try { reader?.Dispose(); } catch (Exception failure) { failures.Add(failure); }
            // The response owns its stream. Close it exactly once before any stop
            // request; its failure never prevents the independent stop attempt.
            try { response.Dispose(); } catch (Exception failure) { failures.Add(failure); }
            if (ownsIncompleteRun && accepted && !completed)
            {
                try
                {
                    if (runId is null)
                        throw new DulcheRunStopUnconfirmedException(null,
                            "Dulche did not issue one unambiguous run identity; the incomplete response's remote stop is unconfirmed.");
                    await StopIncompleteRunAsync(runId).ConfigureAwait(false);
                }
                catch (Exception failure) { failures.Add(failure); }
            }
            if (failures.Count == 1)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count > 1)
                throw new AggregateException("The Dulche response and its owned cleanup did not settle cleanly.", failures);
        }
    }

    private static string? ReadIssuedRunId(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("X-Dulche-Run-Id", out var values)) return null;
        var ids = values.ToArray();
        return ids.Length == 1 && !string.IsNullOrWhiteSpace(ids[0]) ? ids[0] : null;
    }

    private async Task StopIncompleteRunAsync(string runId)
    {
        // The caller's canceled generation token must not cancel this distinct,
        // bounded stop request. Failure remains observable after the stream closes.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await StopRunAsync(runId, timeout.Token).ConfigureAwait(false); }
        catch (DulcheRunStopUnconfirmedException) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            throw new DulcheRunStopUnconfirmedException(runId,
                "Dulche could not confirm the incomplete response's remote stop. Inspect its saved run before continuing.", error);
        }
    }

    private static async Task DemandSuccess(HttpResponseMessage response, CancellationToken token,
        Action<string>? observeLimit = null)
    {
        if (response.IsSuccessStatusCode)
            return;
        var text = await Haven.Infrastructure.ProviderStreamDeadline.ReadErrorAsync(response.Content, token);
        if (response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.RequestEntityTooLarge or System.Net.HttpStatusCode.UnprocessableEntity)
            observeLimit?.Invoke(text);
        try
        {
            if (JsonNode.Parse(text) is JsonObject document)
                text = Explain(document["error"] ?? document);
        }
        catch (JsonException) { }
        // Keep model-side payloads out of any UI and process diagnostic.
        var detail = observeLimit is not null ? "Dulche declined this model request." :
            Haven.Application.SensitiveTextRedactor.Redact(text, 350);
        throw new HttpRequestException($"{(int)response.StatusCode} {detail}", null, response.StatusCode);
    }
    private static string Explain(JsonNode error) => error is JsonObject obj ? (obj["message"] ?? obj["detail"] ?? obj["code"])?.ToString() ?? error.ToString() : error.ToString();
}

/// <summary>An incomplete local response whose exact daemon run has no acknowledged terminal stop.</summary>
internal sealed class DulcheRunStopUnconfirmedException(string? runId, string message, Exception? inner = null)
    : IOException(message, inner)
{
    internal string? RunId { get; } = runId;
}
