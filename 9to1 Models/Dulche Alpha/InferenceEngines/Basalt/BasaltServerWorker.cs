using System.Collections.Frozen;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net.Http.Json;
using System.Threading.Channels;
using Haven.Application;
using Haven.Core;

namespace Dulche.Runtime;

/// <summary>Strict OpenAI-shaped tool conversion for the Basalt transport. The donor server
/// already translates each model's native tool markup into OpenAI <c>tool_calls</c>; this
/// codec is the Dulche-side validity gate (known names, fresh ids, object arguments,
/// required fields present) so a corrupt or foreign call surfaces as a refusal instead of executing.</summary>
public static class BasaltToolCodec
{
    public const int MaximumBytes = 16 * 1024 * 1024;
    private const int MaximumCalls = 128;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 16 };

    /// <summary>OpenAI <c>tools</c> array for the donor server, preserving each definition's
    /// exact supplied schema (or the synthesized object schema from properties/required).</summary>
    public static object BuildTools(IReadOnlyList<OllamaToolDefinition> definitions)
    {
        var tools = new List<object>();
        foreach (var definition in definitions)
        {
            var schema = definition.InputSchema is { } supplied ? supplied.Clone()
                : JsonSerializer.SerializeToElement(new
                { type = "object", properties = definition.Properties, required = definition.Required }, Json);
            tools.Add(new { type = "function", function = new { name = definition.Name, description = definition.Description, parameters = schema } });
        }
        return tools;
    }

    /// <summary>Maps Dulche tool turns to OpenAI messages, correlating tool results to their
    /// preceding unmatched calls by name and freezing the historical call ids.</summary>
    public static (List<object> Messages, HashSet<string> HistoricalIds) BuildMessages(OllamaToolRequest request)
    {
        var messages = new List<object>();
        var historical = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(request.SystemPrompt)) messages.Add(new { role = "system", content = request.SystemPrompt });
        var pending = new List<(string Name, string Id)>();
        var started = false;
        foreach (var turn in request.Messages)
        {
            if (turn is null || turn.Content is null)
                throw new InvalidDataException("The Basalt tool request contains an invalid turn.");
            if (turn.ToolCalls is { Count: > 0 } calls)
            {
                if (turn.Role != "assistant") throw new InvalidDataException("Only an assistant turn can own tool calls.");
                var wire = new List<object>();
                foreach (var call in calls)
                {
                    if (call is null || string.IsNullOrWhiteSpace(call.Name) || string.IsNullOrWhiteSpace(call.Id))
                        throw new InvalidDataException("History must preserve original call names/identifiers.");
                    if (!historical.Add(call.Id!))
                        throw new InvalidDataException("History call identifiers must be distinct.");
                    pending.Add((call.Name, call.Id!));
                    wire.Add(new { id = call.Id, type = "function", function = new { name = call.Name, arguments = JsonSerializer.Serialize(call.Arguments, Json) } });
                }
                messages.Add(new { role = "assistant", content = turn.Content, tool_calls = wire });
            }
            else if (turn.Role == "tool" || turn.ToolName is not null)
            {
                if (turn.Role != "tool" || string.IsNullOrWhiteSpace(turn.ToolName))
                    throw new InvalidDataException("A named tool result must be a tool turn.");
                var match = pending.FindIndex(item => item.Name == turn.ToolName);
                if (match < 0) throw new InvalidDataException("A tool result has no preceding unmatched original call.");
                var (name, id) = pending[match];
                pending.RemoveAt(match);
                messages.Add(new { role = "tool", tool_call_id = id, name, content = turn.Content });
            }
            else if (turn.Role is "system" or "user" or "assistant")
            {
                if (turn.Role == "system" && started)
                    throw new InvalidDataException("System turns must precede the conversation.");
                started = true;
                messages.Add(new { role = turn.Role, content = turn.Content });
            }
            else throw new InvalidDataException("The Basalt tool request contains an unsupported role.");
        }
        return (messages, historical);
    }

    /// <summary>Validates one non-streaming donor response into typed proposals. Unknown
    /// functions, duplicate/reused ids, non-object arguments and missing required fields
    /// refuse explicitly; nothing here executes a call.</summary>
    public static OllamaToolResponse ParseResponse(OllamaToolRequest request, JsonElement root, IReadOnlySet<string> historicalIds)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1)
            throw new InvalidDataException("The Basalt tool response has no single choice.");
        if (!choices[0].TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The Basalt tool response choice has no message object.");
        var content = message.TryGetProperty("content", out var contentElement) && contentElement.ValueKind == JsonValueKind.String
            ? contentElement.GetString()! : "";
        var definitions = request.Tools.ToDictionary(tool => tool.Name, StringComparer.Ordinal);
        var calls = new List<OllamaToolCall>();
        var seen = new HashSet<string>(historicalIds, StringComparer.Ordinal);
        if (message.TryGetProperty("tool_calls", out var wireCalls) && wireCalls.ValueKind != JsonValueKind.Null)
        {
            if (wireCalls.ValueKind != JsonValueKind.Array || wireCalls.GetArrayLength() > MaximumCalls)
                throw new InvalidDataException("The Basalt tool response call list is invalid.");
            foreach (var call in wireCalls.EnumerateArray())
            {
                if (call.ValueKind != JsonValueKind.Object
                    || !call.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String
                    || !call.TryGetProperty("function", out var function) || function.ValueKind != JsonValueKind.Object
                    || !function.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("The Basalt tool call is not a typed function call.");
                var id = idElement.GetString()!;
                var name = nameElement.GetString()!;
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id) || !definitions.TryGetValue(name, out var definition))
                    throw new InvalidDataException("The Basalt tool response contains an unknown, duplicate or reused call.");
                if (!function.TryGetProperty("arguments", out var argumentsElement))
                    throw new InvalidDataException("The Basalt tool call has no arguments.");
                var arguments = ParseArguments(argumentsElement);
                foreach (var required in definition.Required)
                    if (!arguments.ContainsKey(required))
                        throw new InvalidDataException("The proposed Basalt call is missing a required argument.");
                calls.Add(new OllamaToolCall(name, arguments, id));
            }
        }
        return new(content, calls.AsReadOnly()) { ExecutionContext = request.ExecutionContext };
    }

    private static void DemandJson(JsonElement value, int depth)
    {
        if (depth > 16) throw new InvalidDataException("Basalt tool arguments exceed the finite depth limit.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            { if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate Basalt tool argument fields are ambiguous."); DemandJson(property.Value, depth + 1); }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var element in value.EnumerateArray()) DemandJson(element, depth + 1);
        else if (value.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("Undefined JSON is not a Basalt tool value.");
    }

    private static IReadOnlyDictionary<string, JsonElement> ParseArguments(JsonElement element)
    {
        JsonElement arguments;
        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString()!;
            if (Encoding.UTF8.GetByteCount(text) > MaximumBytes) throw new InvalidDataException("Basalt tool arguments exceed the finite limit.");
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text, new JsonDocumentOptions { MaxDepth = 16 });
            arguments = document.RootElement.Clone();
        }
        else arguments = element.Clone();
        if (arguments.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Basalt tool arguments must be a JSON object.");
        DemandJson(arguments, 0);
        var output = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
        {
            if (!output.TryAdd(property.Name, property.Value.Clone()))
                throw new InvalidDataException("Duplicate Basalt tool argument fields are ambiguous.");
        }
        if (output.Count > 4096) throw new InvalidDataException("Basalt tool arguments exceed the finite field limit.");
        return output;
    }
}

/// <summary>Actual Basalt worker over the donor's loopback OpenAI-compatible server. In owned
/// mode Dulche launches `basalt serve` itself (hash-verified launcher, generated config in a
/// private temp directory, allow-listed environment, HOME redirected into that directory) and
/// owns the process tree until whole close. In external mode the host owns a server Dulche did
/// not start; the worker only ever talks to its loopback address and refuses API-key servers.
/// Cancellation aborts the HTTP request, which the donor treats as client disconnect and
/// cancels the slot. Usage accounting uses the server's reported accepted completion tokens
/// only; speculative draft tokens are never counted as delivered.</summary>
public sealed class BasaltServerWorker : IBasaltNativeWorker, IOriginalInferenceCalibrationSource
{
    private const int FrameLimit = 16 * 1024 * 1024;
    private const int StderrCap = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 16 };

    private readonly object _gate = new();
    private readonly BasaltOriginalModelLease _model;
    private readonly InferenceModelRequirements _requirements;
    private readonly Uri _baseAddress;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly BasaltAdmissionController _admission;
    private readonly string _runtimeFingerprint;
    private readonly string _expectedVersion;
    private readonly CancellationTokenSource _retirement = new();
    private readonly AsyncLocal<ClosePhase?> _executing = new();
    private readonly List<Task> _drivers = [];
    private Process? _process;
    private Task? _processExit;
    private Task? _stderrTask;
    private Task? _stdoutTask;
    private string? _tempDirectory;
    private Task? _close;
    private bool _sealed;
    private bool _loaded;
    private bool _invalidated;
    private bool _supportsVision;
    private bool _toolsProven;
    private Task? _originalToolProbe;
    private InferenceCalibrationReading? _lastCalibration;
    private Task? _lastCalibrationOriginal;
    private StrataGenerationObservation? _lastGeneration;
    private readonly StringBuilder _stderrTail = new();

    public BasaltConcurrencyPlan Plan { get; }
    public string RuntimeFingerprint => _runtimeFingerprint;
    public InferenceModelRequirements Model => _requirements;
    public StrataGenerationObservation? LastGeneration { get { lock (_gate) return _lastGeneration; } }
    public bool SupportsVision { get { lock (_gate) return _loaded && _supportsVision && !_sealed && !_invalidated; } }

    private BasaltServerWorker(BasaltOriginalModelLease model, Uri baseAddress, HttpClient http,
        bool ownsHttpClient, BasaltConcurrencyPlan plan, string runtimeFingerprint, string expectedVersion)
    {
        _model = model;
        var requirements = model.Requirements;
        _requirements = requirements with
        {
            RequiredFeatures = requirements.RequiredFeatures.ToFrozenSet(StringComparer.Ordinal),
            PreferredEngines = requirements.PreferredEngines?.ToArray()
        };
        _baseAddress = baseAddress;
        _http = http;
        _ownsHttpClient = ownsHttpClient;
        _admission = new BasaltAdmissionController(plan);
        Plan = plan;
        _runtimeFingerprint = runtimeFingerprint;
        _expectedVersion = expectedVersion;
    }

    /// <summary>Owned-server creation. The returned driver must be retained by the caller before
    /// <paramref name="originalStart"/> is released.</summary>
    public static Task<BasaltServerWorker> CreateOwnedAfterPublicationAsync(Task originalStart,
        BasaltBundledServer bundled, BasaltOriginalModelLease model, BasaltConcurrencyPlan plan,
        BasaltCandidateProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(originalStart); ArgumentNullException.ThrowIfNull(bundled); ArgumentNullException.ThrowIfNull(profile); ArgumentNullException.ThrowIfNull(model); ArgumentNullException.ThrowIfNull(plan);
        var refusal = profile.Refusal(model.Requirements.Model);
        if (refusal is not null) throw refusal;
        var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
        var worker = new BasaltServerWorker(model, bundled.BaseAddress, http, ownsHttpClient: true, plan,
            BasaltDonorPin.RuntimeFingerprint(bundled.ExpectedSha256), profile.Version);
        return worker.StartOwnedAsync(originalStart, bundled, profile, cancellationToken);
    }

    private async Task<BasaltServerWorker> StartOwnedAsync(Task originalStart, BasaltBundledServer bundled,
        BasaltCandidateProfile profile, CancellationToken cancellationToken)
    {
        try
        {
            await originalStart.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await LaunchOwnedServerAsync(bundled, cancellationToken).ConfigureAwait(false);
            await InitializeAsync(cancellationToken, profile.StartupTimeout ?? TimeSpan.FromMinutes(5)).ConfigureAwait(false);
            return this;
        }
        catch (Exception cause)
        {
            var errors = new List<Exception>(); Add(errors, cause);
            try { await DisposeAsync().ConfigureAwait(false); } catch (Exception error) { Add(errors, error); }
            Throw(errors);
            throw;
        }
    }

    /// <summary>External-server creation (host-owned keyless loopback Basalt server). Used by
    /// tests against a fake donor and by a future host composition that owns server custody
    /// outside Dulche. Dulche never starts, stops or reconfigures that process.</summary>
    public static Task<BasaltServerWorker> CreateExternalAfterPublicationAsync(Task originalStart,
        Uri baseAddress, BasaltOriginalModelLease model, BasaltConcurrencyPlan plan,
        HttpClient httpClient, bool ownsHttpClient, CancellationToken cancellationToken,
        string expectedVersion = BasaltDonorPin.Version, TimeSpan? startupTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(originalStart); ArgumentNullException.ThrowIfNull(model); ArgumentNullException.ThrowIfNull(httpClient);
        if (!baseAddress.IsLoopback)
            throw new ArgumentException("The external Basalt server must be loopback.", nameof(baseAddress));
        var worker = new BasaltServerWorker(model, baseAddress, httpClient, ownsHttpClient, plan,
            BasaltDonorPin.RuntimeFingerprint("external"), expectedVersion);
        return worker.StartExternalAsync(originalStart, startupTimeout ?? TimeSpan.FromSeconds(30), cancellationToken);
    }

    private async Task<BasaltServerWorker> StartExternalAsync(Task originalStart, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await originalStart.ConfigureAwait(false);
            await InitializeAsync(cancellationToken, timeout).ConfigureAwait(false);
            return this;
        }
        catch (Exception cause)
        {
            var errors = new List<Exception>(); Add(errors, cause);
            try { await DisposeAsync().ConfigureAwait(false); } catch (Exception error) { Add(errors, error); }
            Throw(errors);
            throw;
        }
    }

    private async Task LaunchOwnedServerAsync(BasaltBundledServer bundled, CancellationToken cancellationToken)
    {
        DemandBinding();
        if (!bundled.BaseAddress.IsLoopback || bundled.BaseAddress.Port <= 0)
            throw new InvalidOperationException("The bundled Basalt server must publish an explicit loopback port.");
        if (_model.ActualCudaDeviceIndices.Count == 0)
            throw new NotSupportedException("The held Basalt pack names no actual CUDA devices.");
        if (string.IsNullOrWhiteSpace(_model.OriginalPackFilePath) || !File.Exists(_model.OriginalPackFilePath))
            throw new NotSupportedException("The held Basalt pack path is not an actual file.");
        // Re-verify the exact launcher bytes before execution, mirroring the Strata worker.
        await using (var executable = new FileStream(bundled.ExecutablePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous))
        {
            var hash = await SHA256.HashDataAsync(executable, cancellationToken).ConfigureAwait(false);
            if (!Convert.ToHexString(hash).Equals(bundled.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Bundled Basalt server digest mismatch.");
        }
        DemandBinding();
        _tempDirectory = Path.Combine(Path.GetTempPath(), "dulche-basalt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
        var configPath = Path.Combine(_tempDirectory, "basalt_config.json");
        var config = new
        {
            version = 2,
            models = new[]
            {
                new Dictionary<string, object>
                {
                    ["model"] = _model.OriginalPackFilePath,
                    ["alias"] = Model.Model.ModelId,
                    ["gpu"] = string.Join(",", _model.ActualCudaDeviceIndices),
                    // Qualified candidate precision/placement (never lowered for speed):
                    // int8 KV and the RAM-resident ple table, as calibrated.
                    ["kv"] = "int8",
                    ["ple-io"] = "ram",
                    ["max-context"] = Model.ContextTokens,
                    ["max-running"] = Plan.Slots
                }
            },
            engine = new Dictionary<string, object>(),
            server = new Dictionary<string, object>
            {
                ["host"] = "127.0.0.1",
                ["port"] = bundled.BaseAddress.Port
            }
        };
        await File.WriteAllTextAsync(configPath, JsonSerializer.Serialize(config, Json), cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsLinux())
        {
            try { File.SetUnixFileMode(configPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { /* best effort on the candidate path */ }
        }
        var start = new ProcessStartInfo(bundled.ExecutablePath)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true
        };
        if (bundled.InterpreterPath is not null)
        {
            start.FileName = bundled.InterpreterPath;
            start.ArgumentList.Add(bundled.ExecutablePath);
        }
        start.ArgumentList.Add("serve");
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(configPath);
        var workingDirectory = Path.GetDirectoryName(Path.GetFullPath(bundled.ExecutablePath));
        if (!string.IsNullOrEmpty(workingDirectory)) start.WorkingDirectory = workingDirectory;
        start.Environment.Clear();
        start.Environment["LANG"] = "C.UTF-8";
        start.Environment["HOME"] = _tempDirectory;
        start.Environment["PYTHONUNBUFFERED"] = "1";
        foreach (var name in bundled.EnvironmentPassthrough ?? ["PATH", "LD_LIBRARY_PATH"])
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value)) start.Environment[name] = value;
        }
        // Producer-observed explicit environment (e.g. the donor serve
        // PYTHONPATH carrying its pinned packages) wins over passthrough.
        if (bundled.ExplicitEnvironment is not null)
            foreach (var (name, value) in bundled.ExplicitEnvironment)
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrEmpty(value))
                    start.Environment[name] = value;
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        _process = process;
        if (!process.Start()) throw new InvalidOperationException("The actual bundled Basalt server did not start.");
        _processExit = process.WaitForExitAsync(CancellationToken.None);
        _stderrTask = DrainStderrAsync(process.StandardError.BaseStream);
        _stdoutTask = DrainStdoutAsync(process.StandardOutput.BaseStream);
    }

    private async Task DrainStderrAsync(Stream stream)
    {
        var buffer = new byte[4096];
        int read;
        try
        {
            while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                lock (_gate)
                {
                    _stderrTail.Append(Encoding.UTF8.GetString(buffer, 0, read));
                    if (_stderrTail.Length > StderrCap) _stderrTail.Remove(0, _stderrTail.Length - StderrCap);
                }
            }
        }
        catch (Exception) { /* pipe closes at exit; the tail is diagnostic only */ }
    }

    private static async Task DrainStdoutAsync(Stream stream)
    {
        var buffer = new byte[4096];
        try { while (await stream.ReadAsync(buffer).ConfigureAwait(false) > 0) { } }
        catch (Exception) { /* discarded by design */ }
    }

    private string StderrTail()
    {
        lock (_gate)
        {
            var tail = _stderrTail.ToString().Trim();
            return tail.Length == 0 ? "" : " Basalt server tail: " + (tail.Length > 2000 ? tail[^2000..] : tail);
        }
    }

    private async Task InitializeAsync(CancellationToken cancellationToken, TimeSpan timeout)
    {
        DemandBinding();
        if (_requirements.WeightFormat != "Basalt" || _requirements.Topology != "centralized"
            || _requirements.ContextTokens <= 0 || _requirements.NativeRegistration is null)
            throw new NotSupportedException("This worker preserves version-2 Basalt packs and centralized topology only.");
        if (!_baseAddress.IsLoopback || _baseAddress.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("The Basalt worker only talks to an explicit loopback server address.");
        var deadline = DateTimeOffset.UtcNow + (timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(30));
        bool loaded = false;
        while (!loaded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow > deadline)
                throw new InferenceEngineException(new(DulcheErrorCode.ProviderUnavailable,
                    "Basalt server did not report a loaded model before the startup timeout." + StderrTail(),
                    Model.Model.StableKey, true));
            if (_process is { HasExited: true })
                throw new InferenceEngineException(new(DulcheErrorCode.ProviderUnavailable,
                    "The owned Basalt server exited during startup." + StderrTail(), Model.Model.StableKey, true));
            try
            {
                using var response = await SendAsync(HttpMethod.Get, "/health", null, cancellationToken).ConfigureAwait(false);
                if ((int)response.StatusCode == 401)
                    throw new InferenceEngineException(new(DulcheErrorCode.AuthenticationFailed,
                        "The Basalt server requires an API key; this candidate runs keyless loopback only.", Model.Model.StableKey, false));
                if (response.IsSuccessStatusCode)
                {
                    using var document = JsonDocument.Parse(await ReadBoundedAsync(response).ConfigureAwait(false));
                    var root = document.RootElement;
                    if (root.TryGetProperty("api_key", out var apiKey) && apiKey.ValueKind == JsonValueKind.True)
                        throw new InferenceEngineException(new(DulcheErrorCode.AuthenticationFailed,
                            "The Basalt server requires an API key; this candidate runs keyless loopback only.", Model.Model.StableKey, false));
                    if (root.TryGetProperty("service", out var service) && service.GetString() != "basalt")
                        throw new InvalidDataException("The loopback endpoint is not a Basalt server.");
                    loaded = root.TryGetProperty("loaded", out var loadedElement) && loadedElement.ValueKind == JsonValueKind.True;
                }
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            {
                if (cancellationToken.IsCancellationRequested || _retirement.IsCancellationRequested) throw;
                // Server not listening yet; keep polling until the deadline or process exit.
            }
            if (!loaded) await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
        // The loaded model must be the SAME canonical model this session was leased for.
        using (var modelsResponse = await SendAsync(HttpMethod.Get, "/v1/models", null, cancellationToken).ConfigureAwait(false))
        {
            if (!modelsResponse.IsSuccessStatusCode)
                throw new InvalidDataException($"Basalt model catalogue: HTTP {(int)modelsResponse.StatusCode}.");
            using var document = JsonDocument.Parse(await ReadBoundedAsync(modelsResponse).ConfigureAwait(false));
            var root = document.RootElement;
            var found = false;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var row in data.EnumerateArray())
                    if (row.TryGetProperty("id", out var id) && id.GetString() == Model.Model.ModelId) found = true;
            if (!found) throw new InvalidDataException("The Basalt server does not list the SAME canonical model.");
        }
        // Optional capability/version confirmation; absence fails closed for vision only.
        _supportsVision = BasaltDonorCatalog.TryGet(Model.Architecture, Model.Family, out var profile)
            && profile.Inputs.Contains("image");
        try
        {
            using var propsResponse = await SendAsync(HttpMethod.Get, "/props", null, cancellationToken).ConfigureAwait(false);
            if (propsResponse.IsSuccessStatusCode)
            {
                using var document = JsonDocument.Parse(await ReadBoundedAsync(propsResponse).ConfigureAwait(false));
                var root = document.RootElement;
                if (root.TryGetProperty("basalt", out var basalt) && basalt.ValueKind == JsonValueKind.Object
                    && basalt.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String
                    && version.GetString() is { } reported && reported != _expectedVersion)
                    throw new InvalidDataException($"Basalt server version {reported} does not match the pinned candidate {_expectedVersion}.");
                if (root.TryGetProperty("modalities", out var modalities) && modalities.ValueKind == JsonValueKind.Object
                    && modalities.TryGetProperty("vision", out var vision))
                    _supportsVision = vision.ValueKind == JsonValueKind.True;
            }
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested || _retirement.IsCancellationRequested) throw;
            // Props are confirmatory only; catalogue-derived vision above remains in force.
        }
        DemandBinding();
        lock (_gate) { if (_sealed) throw new InvalidOperationException("The Basalt worker was sealed during initialization."); _loaded = true; }
    }


    public bool OriginalStructuredToolsAvailable
    {
        get
        {
            lock (_gate)
            {
                if (_sealed || _invalidated || !_loaded || !_toolsProven || _originalToolProbe?.IsCompletedSuccessfully != true)
                    return false;
            }
            return IndependentToolInventory();
        }
    }

    private bool IndependentToolInventory()
    {
        try { DemandBinding(); } catch { return false; }
        var support = _model.OriginalBuildSupport;
        return support is { Engine: InferenceEngine.Basalt, Available: true, RequiresCuda: true }
            && support.RuntimeBuild == RuntimeFingerprint
            && support.Features.Contains("Tools")
            && support.NativeRegistrations is { } registrations
            && Model.NativeRegistration is not null && registrations.Contains(Model.NativeRegistration);
    }

    public Task<OperationResult<Unit>> ObserveOriginalInitializedModelAsync(ModelIdentity sameModel, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DemandBinding();
        bool live;
        lock (_gate) live = _loaded && !_invalidated && !_sealed && sameModel == Model.Model
            && (_process is null || !_process.HasExited);
        DemandBinding();
        lock (_gate) live = live && _loaded && !_invalidated && !_sealed;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(live ? OperationResult<Unit>.Success(Unit.Value)
            : OperationResult<Unit>.Failure(new(DulcheErrorCode.ModelLoadFailed,
                "No current initialized Basalt model is available.", sameModel.StableKey, true)));
    }

    public bool TryObserveOriginalCalibration(ModelIdentity sameModel, out InferenceCalibrationReading? reading)
    {
        reading = null;
        lock (_gate)
        {
            if (_sealed || _invalidated || !_loaded || _lastCalibration is null
                || _lastCalibrationOriginal?.IsCompletedSuccessfully != true || sameModel != Model.Model) return false;
        }
        var hardware = CurrentHardware();
        if (hardware is null) return false;
        lock (_gate)
        {
            if (_sealed || _invalidated || !_loaded || _lastCalibration is null
                || _lastCalibrationOriginal?.IsCompletedSuccessfully != true
                || sameModel != Model.Model || _lastCalibration.Key.HardwareFingerprint != hardware.Fingerprint) return false;
            reading = _lastCalibration;
            return true;
        }
    }

    public bool IsIssuedOriginalCalibration(InferenceCalibrationReading sameOriginal)
    {
        lock (_gate) return !_sealed && !_invalidated && _loaded && ReferenceEquals(sameOriginal, _lastCalibration)
            && _lastCalibrationOriginal?.IsCompletedSuccessfully == true;
    }

    private InferenceHardware? CurrentHardware()
    {
        try
        {
            if (_model is IBasaltOriginalHardwareBinding basalt) { DemandBinding(); return basalt.OriginalHardwareObservation; }
            if (_model is IStrataOriginalHardwareBinding strata) { DemandBinding(); return strata.OriginalHardwareObservation; }
        }
        catch { return null; }
        return null;
    }

    public Task<Haven.Core.ProviderHealthStatus> CheckOriginalHealthAsync(string providerId, CancellationToken cancellationToken)
        => Track(async () =>
        {
            var clock = Stopwatch.StartNew();
            DemandUsable();
            try
            {
                using var response = await SendAsync(HttpMethod.Get, "/health", null, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    return new ProviderHealthStatus(providerId, false,
                        $"Basalt server health HTTP {(int)response.StatusCode}.", clock.Elapsed, DateTimeOffset.UtcNow);
                using var document = JsonDocument.Parse(await ReadBoundedAsync(response).ConfigureAwait(false));
                var healthy = document.RootElement.TryGetProperty("loaded", out var loaded) && loaded.ValueKind == JsonValueKind.True
                    && (_process is null || !_process.HasExited);
                return new ProviderHealthStatus(providerId, healthy,
                    healthy ? "Actual Basalt server reports the leased model loaded." : "Basalt server is not reporting the leased model loaded.",
                    clock.Elapsed, DateTimeOffset.UtcNow);
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            {
                if (cancellationToken.IsCancellationRequested) throw;
                return new ProviderHealthStatus(providerId, false,
                    "Basalt server is unreachable: " + error.Message, clock.Elapsed, DateTimeOffset.UtcNow);
            }
        });

    public IAsyncEnumerable<string> StreamOriginalAsync(OllamaChatRequest request, CancellationToken cancellationToken)
        => StreamAsync(request, cancellationToken);

    private async IAsyncEnumerable<string> StreamAsync(OllamaChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ValidateChatRequest(request);
        var output = Channel.CreateBounded<string>(new BoundedChannelOptions(8)
        { SingleWriter = true, SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _retirement.Token);
        var driverSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var producer = Track(RunProducerAsync());
        async Task RunProducerAsync()
        {
            try { await ProduceStreamAsync(request, output.Writer, linked.Token, driverSignal.Task).ConfigureAwait(false); driverSignal.TrySetResult(); output.Writer.TryComplete(); }
            catch (Exception error) { driverSignal.TrySetException(error); output.Writer.TryComplete(error); throw; }
        }
        try
        {
            await foreach (var token in output.Reader.ReadAllAsync(linked.Token).ConfigureAwait(false))
                yield return token;
        }
        finally
        {
            try { linked.Cancel(); } catch { }
            try { await producer.ConfigureAwait(false); }
            catch (Exception)
            {
                // The producer completes the channel with its failure, so a fault that
                // matters has already surfaced to the reader; a producer still running
                // past a consumer break is cancelled above. Rethrow only a failure that
                // somehow never reached the channel (reader completed successfully).
                if (output.Reader.Completion.IsCompletedSuccessfully) throw;
            }
        }
    }

    private async Task ProduceStreamAsync(OllamaChatRequest request, ChannelWriter<string> output,
        CancellationToken cancellationToken, Task driverSignal)
    {
        DemandUsable();
        var lease = await _admission.AcquireAsync(BasaltRequestPriority.Interactive,
            EstimateContextTokens(request.Messages, request.SystemPrompt, request.Options), cancellationToken).ConfigureAwait(false);
        try
        {
            var clock = Stopwatch.StartNew();
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseAddress, "/v1/chat/completions"))
            { Content = JsonContent.Create(BuildChatBody(request, stream: true), options: Json) };
            if (request.ExecutionContext is { } executionContext && executionContext.ContextId != Guid.Empty)
                httpRequest.Headers.Add("X-Session-Id", executionContext.ContextId.ToString("N"));
            using var response = await SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw await HttpFailureAsync(response).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream);
            UsageReading? usage = null;
            TimingsReading? timings = null;
            string? finish = null;
            TimeSpan? firstToken = null;
            var lines = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null) break;
                if (++lines > 1_000_000) throw new InvalidDataException("Basalt stream exceeded its finite line custody.");
                if (line.Length == 0 || line.StartsWith(":", StringComparison.Ordinal)) continue;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var payload = line[5..].Trim();
                if (payload == "[DONE]") break;
                using var document = JsonDocument.Parse(payload);
                var root = document.RootElement;
                if (root.TryGetProperty("error", out var errorElement))
                    throw new InvalidDataException("Basalt stream error: " + ErrorMessage(errorElement));
                if (root.TryGetProperty("usage", out var usageElement) && usageElement.ValueKind == JsonValueKind.Object)
                    usage = ParseUsage(usageElement);
                if (root.TryGetProperty("timings", out var timingsElement) && timingsElement.ValueKind == JsonValueKind.Object)
                    timings = ParseTimings(timingsElement);
                if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                    continue;
                var choice = choices[0];
                if (choice.TryGetProperty("finish_reason", out var finishElement) && finishElement.ValueKind == JsonValueKind.String)
                    finish = finishElement.GetString();
                if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                {
                    if (delta.TryGetProperty("reasoning_content", out var reasoning) && reasoning.ValueKind == JsonValueKind.String
                        && reasoning.GetString() is { Length: > 0 }) firstToken ??= clock.Elapsed;
                    if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                        && content.GetString() is { Length: > 0 } text)
                    {
                        firstToken ??= clock.Elapsed;
                        await output.WriteAsync(text, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            DemandBinding();
            RecordGeneration(usage, timings, firstToken, clock.Elapsed, finish,
                request.Options?.Temperature ?? 0.7, request.Effort, driverSignal);
        }
        finally { await lease.DisposeAsync().ConfigureAwait(false); }
    }

    public Task<string> CompleteOriginalAsync(OllamaChatRequest request, CancellationToken cancellationToken)
        => Track(async () =>
        {
            var output = new StringBuilder();
            await foreach (var token in StreamAsync(request, cancellationToken).ConfigureAwait(false))
                output.Append(token);
            return output.ToString();
        });

    public Task<OllamaToolResponse> ToolsOriginalAsync(OllamaToolRequest request, CancellationToken cancellationToken)
        => ToolsInternalAsync(request, probe: false, cancellationToken);

    public Task<bool> ProbeOriginalStructuredToolsAsync(CancellationToken cancellationToken)
    {
        if (!IndependentToolInventory())
            throw new NotSupportedException("No same-worker independent Basalt Tools inventory exists.");
        lock (_gate) { if (_sealed) throw new InvalidOperationException("The Basalt worker is sealed."); _toolsProven = false; _originalToolProbe = null; }
        var nonce = Guid.NewGuid().ToString("N");
        var definition = new OllamaToolDefinition("dulche_transport_probe",
            "Return the exact supplied nonce; the host does not execute this probe.",
            new Dictionary<string, object> { ["nonce"] = new { type = "string" } }, ["nonce"]);
        var request = new OllamaToolRequest(Model.Model.ModelId,
            [new("user", "Propose exactly one dulche_transport_probe call with nonce " + nonce + ".")],
            [definition], EffortLevel.Medium, Options: new(0.7, Model.ContextTokens, 24));
        var driver = ToolsInternalAsync(request, probe: true, cancellationToken);
        return ProbeAsync(driver);
        async Task<bool> ProbeAsync(Task<OllamaToolResponse> actual)
        {
            var result = await actual.ConfigureAwait(false);
            DemandBinding();
            if (result.ToolCalls.Count != 1 || result.ToolCalls[0].Name != definition.Name
                || result.ToolCalls[0].Arguments.Count != 1
                || !result.ToolCalls[0].Arguments.TryGetValue("nonce", out var value)
                || value.ValueKind != JsonValueKind.String || value.GetString() != nonce)
                throw new NotSupportedException("The actual Basalt model did not produce the correlated tool probe.");
            lock (_gate)
            {
                if (_sealed || _invalidated || !_loaded) throw new InvalidOperationException("The Basalt model retired during its tool probe.");
                _toolsProven = true;
                _originalToolProbe = actual;
            }
            return true;
        }
    }

    private Task<OllamaToolResponse> ToolsInternalAsync(OllamaToolRequest request, bool probe, CancellationToken cancellationToken)
        => Track(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            DemandUsable();
            if (request.Model != Model.Model.ModelId)
                throw new NotSupportedException("This raw provider admits the SAME text model only.");
            if (probe ? !IndependentToolInventory() : !OriginalStructuredToolsAvailable)
                throw new NotSupportedException("No actual same-model structured tool support has been observed.");
            ValidateToolRequest(request);
            var (messages, historical) = BasaltToolCodec.BuildMessages(request);
            var body = new Dictionary<string, object?>
            {
                ["model"] = Model.Model.ModelId,
                ["messages"] = messages,
                ["stream"] = false,
                ["temperature"] = request.Options?.Temperature ?? 0.7,
                ["reasoning_effort"] = MapEffort(request.Effort),
                ["tools"] = BasaltToolCodec.BuildTools(request.Tools),
                ["tool_choice"] = "auto"
            };
            var clock = Stopwatch.StartNew();
            var driverSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lease = await _admission.AcquireAsync(BasaltRequestPriority.Interactive,
                EstimateToolContextTokens(request), cancellationToken).ConfigureAwait(false);
            try
            {
                using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseAddress, "/v1/chat/completions"))
                { Content = JsonContent.Create(body, options: Json) };
                if (request.ExecutionContext is { } executionContext && executionContext.ContextId != Guid.Empty)
                    httpRequest.Headers.Add("X-Session-Id", executionContext.ContextId.ToString("N"));
                using var response = await SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw await HttpFailureAsync(response).ConfigureAwait(false);
                var text = await ReadBoundedAsync(response, cancellationToken).ConfigureAwait(false);
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                if (root.TryGetProperty("error", out var errorElement))
                    throw new InvalidDataException("Basalt tool error: " + ErrorMessage(errorElement));
                var result = BasaltToolCodec.ParseResponse(request, root, historical);
                UsageReading? usage = root.TryGetProperty("usage", out var usageElement) && usageElement.ValueKind == JsonValueKind.Object
                    ? ParseUsage(usageElement) : null;
                TimingsReading? timings = root.TryGetProperty("timings", out var timingsElement) && timingsElement.ValueKind == JsonValueKind.Object
                    ? ParseTimings(timingsElement) : null;
                var finish = root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0
                    && choices[0].TryGetProperty("finish_reason", out var finishElement) && finishElement.ValueKind == JsonValueKind.String
                    ? finishElement.GetString() : null;
                DemandBinding();
                driverSignal.TrySetResult();
                RecordGeneration(usage, timings, clock.Elapsed, clock.Elapsed, finish,
                    request.Options?.Temperature ?? 0.7, request.Effort, driverSignal.Task, isTools: true);
                return result;
            }
            catch { driverSignal.TrySetCanceled(); throw; }
            finally { await lease.DisposeAsync().ConfigureAwait(false); }
        });

    private void ValidateChatRequest(OllamaChatRequest request)
    {
        DemandUsable();
        if (request.Model != Model.Model.ModelId)
            throw new NotSupportedException("This raw provider admits the SAME text model only; tools require the typed tool path.");
        if (request.EnableTools)
            throw new NotSupportedException("Structured tools require the actual typed tool-response path.");
        if (request.Messages is null || request.Messages.Count is < 1 or > 4096)
            throw new InvalidDataException("The Basalt chat request is outside its finite bounds.");
        foreach (var message in request.Messages)
        {
            if (message is null || message.Content is null || message.Role is not ("system" or "user" or "assistant"))
                throw new NotSupportedException("This Basalt chat transport preserves system/user/assistant text turns only.");
            if (message.Images is { Count: > 0 } && !SupportsVision)
                throw new NotSupportedException("The actual Basalt model/server has no proven image input in this session.");
        }
        ValidateSettings(request.Effort, request.Options);
    }

    private void ValidateToolRequest(OllamaToolRequest request)
    {
        if (request.Model != Model.Model.ModelId)
            throw new NotSupportedException("This raw provider admits the SAME model only.");
        if (request.Messages is null || request.Messages.Count is < 1 or > 4096
            || request.Tools is null || request.Tools.Count is < 1 or > 128)
            throw new InvalidDataException("The Basalt tool request is outside its finite bounds.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in request.Tools)
        {
            if (tool is null || string.IsNullOrWhiteSpace(tool.Name) || tool.Description is null || tool.Properties is null || tool.Required is null
                || !names.Add(tool.Name))
                throw new InvalidDataException("The Basalt tool definitions are invalid or duplicated.");
        }
        foreach (var turn in request.Messages)
        {
            if (turn is null) throw new InvalidDataException("The Basalt tool request contains an invalid turn.");
            if (turn.Images is { Count: > 0 } && !SupportsVision)
                throw new NotSupportedException("The actual Basalt model/server has no proven image input in this session.");
        }
        ValidateSettings(request.Effort, request.Options);
    }

    private void ValidateSettings(EffortLevel effort, GenerationOptions? options)
    {
        _ = MapEffort(effort);
        if (options is null) return;
        var temperature = options.Temperature;
        if (!double.IsFinite(temperature) || temperature < 0)
            throw new NotSupportedException("The Basalt worker has no faithful mapping for this temperature.");
        if (options.ContextLimit <= 0 || options.ContextLimit > Model.ContextTokens)
            throw new NotSupportedException("Requested context exceeds the loaded Basalt context or is non-positive.");
    }

    private static string MapEffort(EffortLevel effort) => effort switch
    {
        EffortLevel.Low => "low",
        EffortLevel.Medium => "medium",
        EffortLevel.High => "high",
        EffortLevel.Max => "max",
        _ => throw new NotSupportedException("The Basalt worker has no mapping for this effort level.")
    };

    private Dictionary<string, object?> BuildChatBody(OllamaChatRequest request, bool stream)
    {
        var messages = new List<object>();
        if (!string.IsNullOrEmpty(request.SystemPrompt))
            messages.Add(new { role = "system", content = request.SystemPrompt });
        foreach (var message in request.Messages)
        {
            if (message.Images is { Count: > 0 })
            {
                var parts = new List<object>();
                if (message.Content.Length > 0) parts.Add(new { type = "text", text = message.Content });
                foreach (var image in message.Images)
                {
                    if (!image.StartsWith("data:", StringComparison.Ordinal) && image.Contains("://", StringComparison.Ordinal))
                        throw new NotSupportedException("Remote image URLs are refused: the loopback Basalt server must not fetch arbitrary URLs. Dulche carries inline base64 images only.");
                    var url = image.StartsWith("data:", StringComparison.Ordinal)
                        ? image : "data:image/jpeg;base64," + image;
                    parts.Add(new { type = "image_url", image_url = new { url } });
                }
                messages.Add(new { role = message.Role, content = parts });
            }
            else messages.Add(new { role = message.Role, content = message.Content });
        }
        var body = new Dictionary<string, object?>
        {
            ["model"] = Model.Model.ModelId,
            ["messages"] = messages,
            ["stream"] = stream,
            ["temperature"] = request.Options?.Temperature ?? 0.7,
            // Dulche effort names map 1:1 onto the donor frontend levels (low/medium/high/max);
            // each dialect renders its own equivalent. No max_tokens is sent: Dulche carries no
            // output-token setting, and inventing one would silently change answer length/quality.
            ["reasoning_effort"] = MapEffort(request.Effort)
        };
        if (stream) body["stream_options"] = new Dictionary<string, object> { ["include_usage"] = true };
        return body;
    }

    private int EstimateContextTokens(IReadOnlyList<OllamaMessage> messages, string? systemPrompt, GenerationOptions? options)
    {
        long chars = (systemPrompt?.Length ?? 0) + messages.Sum(message => (long)message.Content.Length + (message.Images?.Sum(image => (long)image.Length) ?? 0));
        var estimate = (int)Math.Min(Model.ContextTokens, Math.Max(1, (chars + 3) / 4 + 256));
        if (options is { ContextLimit: > 0 } requested) estimate = Math.Min(estimate, Math.Max(1, requested.ContextLimit));
        return Math.Max(1, estimate);
    }

    private int EstimateToolContextTokens(OllamaToolRequest request)
    {
        long chars = (request.SystemPrompt?.Length ?? 0)
            + request.Messages.Sum(turn => (long)turn.Content.Length + (turn.ToolCalls?.Sum(call => (long)call.Name.Length) ?? 0))
            + request.Tools.Sum(tool => (long)tool.Name.Length + tool.Description.Length + (tool.InputSchema?.GetRawText().Length ?? 0));
        return Math.Max(1, Math.Min(Model.ContextTokens, (int)((chars + 3) / 4 + 256)));
    }

    private void DemandUsable()
    {
        lock (_gate)
        {
            if (_sealed || _invalidated || !_loaded)
                throw new InvalidOperationException("The Basalt session must be reinitialized.");
            if (_process is { HasExited: true })
            {
                _invalidated = true;
                throw new InvalidOperationException("The owned Basalt server exited; the session must be reinitialized.");
            }
        }
        DemandBinding();
    }

    private void DemandBinding() => _model.DemandCurrentOriginalBinding();

    private void RecordGeneration(UsageReading? usage, TimingsReading? timings, TimeSpan? firstToken,
        TimeSpan total, string? finish, double temperature, EffortLevel effort, Task driver, bool isTools = false)
    {
        if (usage is null)
        {
            lock (_gate) { _lastCalibration = null; _lastCalibrationOriginal = null; }
            return;
        }
        var cached = Math.Min(usage.Value.Cached, usage.Value.Prompt);
        var prefillTokens = Math.Max(0, usage.Value.Prompt - cached);
        var prefillSeconds = timings?.PromptMs is > 0 ? timings.Value.PromptMs / 1000d
            : firstToken is { } first && first.TotalSeconds > 0 ? first.TotalSeconds : total.TotalSeconds;
        var decodeSeconds = timings?.DecodeMs is > 0 ? timings.Value.DecodeMs / 1000d
            : Math.Max(0, total.TotalSeconds - (firstToken?.TotalSeconds ?? total.TotalSeconds));
        var stopped = finish is "stop" or "tool_calls" or "length";
        var observed = new StrataGenerationObservation(usage.Value.Prompt, prefillTokens, usage.Value.Completion,
            prefillSeconds, decodeSeconds, usage.Value.HasCached ? cached : null,
            usage.Value.HasCached ? cached > 0 : null, stopped);
        var hardware = CurrentHardware();
        lock (_gate)
        {
            if (_sealed || _invalidated || !_loaded)
                throw new InvalidOperationException("The Basalt session retired before terminal disclosure.");
            _lastGeneration = observed;
            _lastCalibration = null;
            _lastCalibrationOriginal = null;
            if (!isTools && hardware is not null && temperature == 0.7 && effort == EffortLevel.Medium
                && prefillTokens > 0 && usage.Value.Completion > 0
                && double.IsFinite(prefillSeconds) && double.IsFinite(decodeSeconds)
                && prefillSeconds > 0 && decodeSeconds > 0 && prefillSeconds / prefillTokens > 0
                && decodeSeconds / usage.Value.Completion > 0)
            {
                _lastCalibration = new InferenceCalibrationReading(
                    new InferenceCalibrationKey(InferenceEngine.Basalt, Model.Model, Model.ArtifactFingerprint,
                        hardware.Fingerprint, RuntimeFingerprint, Model.ContextTokens,
                        InferenceCalibrationCache.DefaultSettings), observed);
                _lastCalibrationOriginal = driver;
            }
        }
    }

    private readonly record struct UsageReading(long Prompt, long Completion, long Cached, bool HasCached);
    private readonly record struct TimingsReading(double PromptMs, double DecodeMs);

    private static UsageReading ParseUsage(JsonElement usage)
    {
        long PromptValue(string name) => usage.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var number) ? Math.Max(0, number) : 0;
        long cachedTokens = 0;
        var hasCached = false;
        if (usage.TryGetProperty("prompt_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object
            && details.TryGetProperty("cached_tokens", out var cached) && cached.ValueKind == JsonValueKind.Number
            && cached.TryGetInt64(out var cachedValue))
        {
            hasCached = true;
            cachedTokens = Math.Max(0, cachedValue);
        }
        return new(PromptValue("prompt_tokens"), PromptValue("completion_tokens"), cachedTokens, hasCached);
    }

    private static TimingsReading ParseTimings(JsonElement timings)
    {
        double Ms(string name) => timings.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var number) && double.IsFinite(number) ? Math.Max(0, number) : 0;
        return new(Ms("prompt_ms"), Ms("decode_ms"));
    }

    private static string ErrorMessage(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String) return error.GetString() ?? "unknown";
        if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message)
            && message.ValueKind == JsonValueKind.String) return message.GetString() ?? "unknown";
        return error.GetRawText();
    }

    private async Task<Exception> HttpFailureAsync(HttpResponseMessage response)
    {
        string body;
        try { body = await ReadBoundedAsync(response).ConfigureAwait(false); }
        catch { body = ""; }
        if ((int)response.StatusCode == 401)
            return new InferenceEngineException(new(DulcheErrorCode.AuthenticationFailed,
                "The Basalt server requires an API key; this candidate runs keyless loopback only.", Model.Model.StableKey, false));
        return new InvalidDataException($"Basalt server HTTP {(int)response.StatusCode}: {Truncate(body)}");
    }

    private static string Truncate(string value) => value.Length <= 2000 ? value : value[..2000];

    private async Task<string> ReadBoundedAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _retirement.Token);
        var text = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
        if (Encoding.UTF8.GetByteCount(text) > FrameLimit)
            throw new InvalidDataException("Basalt response exceeds its finite byte limit.");
        return text;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(_baseAddress, path));
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        return await SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _retirement.Token);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
        if ((int)response.StatusCode == 401)
        {
            response.Dispose();
            throw new InferenceEngineException(new(DulcheErrorCode.AuthenticationFailed,
                "The Basalt server requires an API key; this candidate runs keyless loopback only.", Model.Model.StableKey, false));
        }
        return response;
    }

    private Task<T> Track<T>(Func<Task<T>> factory) => Track(factory());

    private Task<T> Track<T>(Task<T> task)
    {
        lock (_gate) _drivers.Add(task);
        _ = task.ContinueWith(finished =>
        {
            lock (_gate) _drivers.Remove(finished);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private Task Track(Task task)
    {
        lock (_gate) _drivers.Add(task);
        _ = task.ContinueWith(finished =>
        {
            lock (_gate) _drivers.Remove(finished);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    public void DemandExternalOriginalJoin()
    {
        if (_executing.Value?.Live == true)
            throw new InvalidOperationException("A Basalt worker cleanup cannot join its containing close.");
    }

    public ValueTask DisposeAsync()
    {
        Task actual;
        lock (_gate)
        {
            if (_close is null)
            {
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _close = CloseAsync(start.Task);
                start.TrySetResult();
            }
            actual = _close;
        }
        return new ValueTask(actual);
    }

    private async Task CloseAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var phase = new ClosePhase();
        _executing.Value = phase;
        var errors = new List<Exception>();
        try
        {
            lock (_gate) _sealed = true;
            try { _retirement.Cancel(); } catch (Exception error) { Add(errors, error); }
            Task[] drivers;
            lock (_gate) drivers = _drivers.ToArray();
            foreach (var driver in drivers)
            {
                try { await driver.ConfigureAwait(false); }
                catch (Exception error) { Add(errors, error); }
            }
            try { await _admission.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { Add(errors, error); }
            if (_process is not null)
            {
                try
                {
                    if (!_process.HasExited)
                    {
                        try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    }
                    if (_processExit is not null)
                    {
                        var finished = await Task.WhenAny(_processExit, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
                        if (finished != _processExit)
                        {
                            try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                            await _processExit.ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception error) { Add(errors, error); }
                finally { try { _process.Dispose(); } catch (Exception error) { Add(errors, error); } }
            }
            foreach (var drain in new[] { _stderrTask, _stdoutTask })
            {
                if (drain is null) continue;
                try { await drain.ConfigureAwait(false); } catch (Exception error) { Add(errors, error); }
            }
            if (_ownsHttpClient)
            {
                try { _http.Dispose(); } catch (Exception error) { Add(errors, error); }
            }
            if (_tempDirectory is not null)
            {
                try { if (Directory.Exists(_tempDirectory)) Directory.Delete(_tempDirectory, recursive: true); }
                catch (Exception error) { Add(errors, error); }
            }
            // The held pack lease is NOT disposed here: the factory's custody lease owns
            // exactly one close after this worker, mirroring Strata's scoped-model rule.
            try { _retirement.Dispose(); } catch (Exception error) { Add(errors, error); }
        }
        finally { phase.Live = false; _executing.Value = null; }
        Throw(errors);
    }

    private sealed class ClosePhase { public volatile bool Live = true; }
    private static void Add(List<Exception> errors, Exception error) { if (!errors.Any(value => ReferenceEquals(value, error))) errors.Add(error); }
    private static void Throw(List<Exception> errors)
    {
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count > 1) throw new AggregateException(errors);
    }
}
