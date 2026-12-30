using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haven.Application;
using Haven.Core;
using static Haven.Core.ModelEvidenceSource;

namespace Haven.Infrastructure;

/// <summary>Only Home can attest to the current saved model and its route revision.</summary>
public sealed record SelectedCloudModel(AuthenticatedResourceActor Actor, string ProviderId,
    string ModelId, string RouteId, long Revision);

/// <summary>One read per catalogue, scoped to the current Home actor. The
/// adapter receives preferences, never the original profile or credentials.</summary>
public interface IDulcheCapabilityPreferences
{
    Task<IReadOnlyDictionary<string, ModelCapabilityPreference>> ReadAsync(CancellationToken token);
    Task<SelectedCloudModel?> SelectedCloudAsync(CancellationToken token) =>
        Task.FromResult<SelectedCloudModel?>(null);
}

/// <summary>Resolve facts for an exact route. Never copy one model's report to a
/// sibling, or treat successful schema admission as a completed tool invocation.</summary>
public sealed class DulcheCapabilityResolver(IDulcheCapabilityPreferences? preferences = null)
{
    private static readonly IReadOnlyDictionary<string, ModelCapabilityPreference> Automatic =
        new Dictionary<string, ModelCapabilityPreference>(StringComparer.Ordinal);

    public Task<IReadOnlyDictionary<string, ModelCapabilityPreference>> ReadPreferencesAsync(CancellationToken token) =>
        preferences?.ReadAsync(token) ?? Task.FromResult(Automatic);

    internal async Task<SelectedCloudModel?> SelectedCloudAsync(CancellationToken token)
    {
        if (preferences is null || RuntimeSafetyState.IsSafeMode) return null;
        try { return await preferences.SelectedCloudAsync(token).ConfigureAwait(false); }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or IOException)
        { return null; }
    }

    private static string RouteKey(string provider, string endpoint, string model) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new[] { provider, endpoint.TrimEnd('/'), model })));

    public sealed record Report(int? Context = null, bool? Tools = null, bool? Vision = null,
        int? Loaded = null, int? Trained = null)
    {
        public bool CanRequestRepetitionPenalty { get; init; }
        public bool UsesEffortContext { get; init; }
    }
    private sealed class Reading(string provider, string model)
    {
        internal readonly string Provider = provider;
        internal readonly string Model = model;
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal DateTimeOffset Due;
        internal bool? Accepted;
        internal ProviderConfigurationRevision? ProbeRevision;
        internal int Limit;
        internal DateTimeOffset LimitDue;
    }

    private readonly ConcurrentDictionary<string, Reading> _cache = new(StringComparer.Ordinal);

    // Exact catalogue IDs only. These conservative ceilings are estimates for a
    // compatible host; a measured endpoint limit takes precedence.
    private static readonly IReadOnlyDictionary<string, (int Context, bool? Tools, bool? Vision)> Baselines =
        new Dictionary<string, (int, bool?, bool?)>(StringComparer.OrdinalIgnoreCase)
        {
            ["deepseek-v4.1-flash"] = (1_000_000, true, null),
            ["deepseek-v4-flash"] = (1_000_000, true, null),
            ["deepseek-v4-pro"] = (1_000_000, true, null),
            ["deepseek-flash"] = (1_000_000, true, null),
            ["gpt-4.1"] = (1_047_576, true, true),
            ["gpt-4o"] = (128_000, true, true),
            ["gemini-2.5-flash"] = (1_048_576, true, true)
        };

    private static (int Context, bool? Tools, bool? Vision) Baseline(string id)
    {
        var slash = id.IndexOf('/');
        if (slash > 0 && id[..slash].ToLowerInvariant() is "deepseek" or "openai" or "google" or "models")
            id = id[(slash + 1)..];
        return Baselines.GetValueOrDefault(id);
    }

    private Reading For(string provider, string endpoint, string model) =>
        _cache.GetOrAdd(RouteKey(provider, endpoint, model), _ => new Reading(provider, model));

    // An open chat may still hold the catalogue row from before a length
    // refusal. Consult its exact route again only when admitting a new turn.
    public int? LearnedContext(ModelDescriptor model)
    {
        if (model.ProviderIdentity is not { } id || model.Evidence?.Route is not { Length: 64 } route ||
            !_cache.TryGetValue(route, out var reading) || id.ProviderId != reading.Provider ||
            id.ModelId != reading.Model || model.Name != ProviderModelDescriptor.RequestNameFor(id.ProviderId, id.ModelId))
            return null;
        return CurrentLimit(reading, model.ReportedContextWindow, model.Evidence.Context);
    }

    private static int? CurrentLimit(Reading reading, int? context, ModelEvidenceSource source)
    {
        lock (reading)
            return reading.Limit > 0 && reading.LimitDue > DateTimeOffset.UtcNow &&
                (source == Estimated || context is null || reading.Limit <= context) ? reading.Limit : null;
    }

    public async Task<ModelDescriptor> ResolveAsync(string provider, string endpoint, ModelDescriptor input, Report report,
        bool local, Func<CancellationToken, Task<bool?>>? probe, CancellationToken token, bool verifiedTools = false,
        IReadOnlyDictionary<string, ModelCapabilityPreference>? choices = null,
        bool? estimatedTools = null, bool? estimatedVision = null,
        ProviderConfigurationRevision? probeRevision = null)
    {
        token.ThrowIfCancellationRequested();
        var route = RouteKey(provider, endpoint, input.Name);
        var choice = (choices ?? await ReadPreferencesAsync(token).ConfigureAwait(false)).GetValueOrDefault(route);
        if (choice is not null && (!choice.IsValid() || choice.Route != route))
            throw new InvalidDataException("The saved capabilities belong to a different route.");
        var reading = For(provider, endpoint, input.Name);
        var source = local ? Runtime : Provider;
        var known = Baseline(input.Name);
        var tools = report.Tools;
        var vision = report.Vision;
        var context = report.Loaded ?? report.Context ?? report.Trained;
        var toolSource = tools.HasValue ? source : Unknown;
        var visionSource = vision.HasValue ? source : Unknown;
        var contextSource = context.HasValue ? source : Unknown;
        if (tools != false && verifiedTools)
        {
            tools = true;
            toolSource = Probed;
        }
        bool? accepted = null;
        if (tools is null && probe is not null && choice?.Tools != false && !RuntimeSafetyState.IsSafeMode)
        {
            await reading.Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (reading.ProbeRevision != probeRevision || DateTimeOffset.UtcNow >= reading.Due)
                {
                    using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
                    bounded.CancelAfter(TimeSpan.FromSeconds(6));
                    try { reading.Accepted = await probe(bounded.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { reading.Accepted = null; }
                    catch (Exception e) when (e is IOException or HttpRequestException or JsonException or InvalidDataException)
                    { reading.Accepted = null; }
                    reading.ProbeRevision = probeRevision;
                    reading.Due = DateTimeOffset.UtcNow.AddMinutes(reading.Accepted.HasValue ? 60 : 2);
                }
                if (reading.Accepted is { } supported)
                {
                    accepted = tools = supported;
                    toolSource = Probed;
                }
            }
            finally { reading.Gate.Release(); }
        }
        if (!local)
        {
            if (tools is null && (known.Tools ?? estimatedTools) is { } toolHint)
            { tools = toolHint; toolSource = Estimated; }
            if (vision is null && (known.Vision ?? estimatedVision) is { } visionHint)
            { vision = visionHint; visionSource = Estimated; }
        }
        if (context is null)
        {
            // A working allocation, never a claim about physical capacity.
            context = known.Context > 0 ? known.Context : 8192;
            contextSource = Estimated;
        }
        if (CurrentLimit(reading, context, contextSource) is { } limit)
        {
            context = limit;
            contextSource = Probed;
        }
        var detectedTools = tools;
        var detectedVision = vision;
        var reportedToolSource = toolSource;
        var reportedVisionSource = visionSource;
        // An explicit negative from the adapter or probe wins over a stale
        // positive override. Unknown local engines still need runtime evidence.
        if (choice?.Tools is { } toolChoice && (!toolChoice || tools == true || tools is null && !local))
        { tools = toolChoice; toolSource = UserOverride; }
        if (choice?.Vision is { } visionChoice && (!visionChoice || vision == true || vision is null && !local))
        { vision = visionChoice; visionSource = UserOverride; }
        var caps = new HashSet<ToolCapability>(input.Capabilities);
        if (tools == true) caps.Add(ToolCapability.Tools); else caps.Remove(ToolCapability.Tools);
        if (vision == true) caps.Add(ToolCapability.Vision); else caps.Remove(ToolCapability.Vision);
        return input with
        {
            Capabilities = caps, ReportedContextWindow = context,
            Evidence = new(contextSource, toolSource, visionSource, report.Loaded, report.Trained, accepted)
            {
                Route = route, DetectedTools = detectedTools, DetectedVision = detectedVision,
                CanRequestRepetitionPenalty = report.CanRequestRepetitionPenalty,
                UsesEffortContext = report.UsesEffortContext,
                DetectedToolSource = reportedToolSource, DetectedVisionSource = reportedVisionSource
            }
        };
    }

    // Match input/context limits, never an output-only max_tokens refusal
    // or the number of tokens the caller attempted to supply.
    private static readonly Regex ContextLimit = new(
        @"(?:\b(?:maximum[ _])?(?:context[ _](?:length|window|limit)|input[ _]token[ _]limit|max_model_len|max_context_length|max_input_tokens|n_ctx)\b(?:\s+is|\s+of|\s+for this model is)?[\s:=""']{0,12}|(?:input\s+token\s+count|prompt\s+(?:length|is too long))[^\r\n]{0,96}?(?:exceeds the maximum (?:number of tokens allowed|input length|limit)|>\s*)[\s:=(]{0,12})([0-9][0-9,]{2,10})(?:\s+tokens?)?\b",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    public void ObserveLimit(string provider, string endpoint, string model, string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return;
        var match = ContextLimit.Match(error[..Math.Min(error.Length, 16000)]);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.AllowThousands,
            CultureInfo.InvariantCulture, out var limit) || limit is < 256 or > 128_000_000) return;
        var reading = For(provider, endpoint, model);
        lock (reading)
        {
            reading.Limit = limit;
            reading.LimitDue = DateTimeOffset.UtcNow.AddHours(6);
        }
    }

    // Some providers return HTTP 200 and put an error in a later frame.
    // Inspect it for the current route only. Its body is never public text.
    internal void DemandModelFrame(JsonElement frame, string provider, string endpoint, string model)
    {
        if (frame.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The model response was not an object.");
        if (!frame.TryGetProperty("error", out var error) || error.ValueKind == JsonValueKind.Null) return;
        int? status = null;
        if (error.ValueKind == JsonValueKind.Object)
            foreach (var key in new[] { "code", "status", "status_code" })
                if (error.TryGetProperty(key, out var code) && Positive(code) is >= 400 and <= 599 and var value)
                { status = value; break; }
        if (status is null or 400 or 413 or 422)
            ObserveLimit(provider, endpoint, model, error.GetRawText());
        if (status is { } http)
            throw new HttpRequestException($"The selected provider reported an error ({http}).", null, (HttpStatusCode)http);
        throw new InvalidDataException("The selected provider could not complete this response.");
    }

    internal static object ProbePayload(string model) => new
        {
            model, stream = false, max_tokens = 1,
            messages = new[] { new { role = "user", content = "Reply OK." } },
            tools = new[] { new { type = "function", function = new { name = "check_format",
                parameters = new { type = "object", properties = new { } } } } },
            tool_choice = "auto"
        };

    internal async Task<bool?> ProbeAsync(HttpClient client, string provider, string model, CancellationToken token,
        string path = "chat/completions")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        { Content = JsonContent.Create(ProbePayload(model), options: ProviderHttp.Json) };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        var endpoint = client.BaseAddress!.AbsoluteUri;
        if (response.IsSuccessStatusCode)
        {
            // A probe carries no conversation. A large, malformed or different
            // model response is inconclusive and cannot opt a route into tools.
            var body = await ProviderStreamDeadline.ReadBoundedBodyAsync(response.Content, token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return AcceptsFormat(doc.RootElement, model);
        }
        if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity or
            HttpStatusCode.RequestEntityTooLarge)) return null;
        var detail = await ProviderStreamDeadline.ReadErrorAsync(response.Content, token).ConfigureAwait(false);
        ObserveLimit(provider, endpoint, model, detail);
        return response.StatusCode == HttpStatusCode.RequestEntityTooLarge ? null : ProbeRefusal(detail);
    }

    // A context error may list the cost of a function schema. Mentioning
    // tools in an error does not establish that their format was refused.
    internal static bool? ProbeRefusal(string detail)
    {
        var text = detail[..Math.Min(detail.Length, 16_000)].ToLowerInvariant();
        if (ContextLimit.IsMatch(text) || text.Contains("context length") || text.Contains("context_length") ||
            text.Contains("context window") || text.Contains("context_window") || text.Contains("too many tokens") ||
            text.Contains("prompt is too long") || text.Contains("max_tokens") || text.Contains("max_completion_tokens")) return null;
        var format = text.Contains("tool_choice") || text.Contains("tool choice") || text.Contains("tools") ||
            text.Contains("tool call") || text.Contains("tool use") || text.Contains("function call") ||
            text.Contains("function_call") || text.Contains("functions");
        if (!format) return null;
        return text.Contains("unsupported") || text.Contains("not support") || text.Contains("not available") ||
            text.Contains("not allowed") || text.Contains("doesn't support") || text.Contains("unknown parameter") ||
            text.Contains("unrecognized") || text.Contains("unrecognised") || text.Contains("not permitted")
            ? false : null;
    }

    // Both the owned Unix-socket adapter and compatible HTTP adapters
    // must see a single ordinary model response to infer schema acceptance.
    internal static bool? AcceptsFormat(JsonElement frame, string model)
    {
        if (frame.ValueKind != JsonValueKind.Object || frame.TryGetProperty("error", out _) ||
            frame.TryGetProperty("model", out var returned) &&
                (returned.ValueKind != JsonValueKind.String || !returned.ValueEquals(model)) ||
            !frame.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() != 1 || choices[0].ValueKind != JsonValueKind.Object ||
            !choices[0].TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("role", out var role) || role.ValueKind != JsonValueKind.String ||
            !role.ValueEquals("assistant") || message.TryGetProperty("error", out _) ||
            System.Text.Encoding.UTF8.GetByteCount(frame.GetRawText()) > 16 * 1024)
            return null;
        return true;
    }

    public static Report RuntimeReport(JsonElement properties, JsonElement slots, string model, bool soleModel)
    {
        static JsonElement Field(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object &&
            row.TryGetProperty(key, out var value) ? value : default;
        static bool? Flag(JsonElement value) => value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : null;
        static bool Matches(JsonElement row, string name, bool sole)
        {
            if (row.ValueKind != JsonValueKind.Object) return false;
            var named = false;
            foreach (var property in row.EnumerateObject())
            {
                if (property.Name is not ("model_alias" or "model" or "model_id")) continue;
                if (property.Value.ValueKind != JsonValueKind.String || !property.Value.ValueEquals(name)) return false;
                named = true;
            }
            return named || sole;
        }
        // /slots may still provide the actual allocation when /props is
        // disabled. A contradictory owner rules out every anonymous slot.
        var identified = properties.ValueKind == JsonValueKind.Object && Matches(properties, model, soleModel);
        var anonymous = soleModel && (identified || properties.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null);
        int? slotContext = null;
        if (slots.ValueKind == JsonValueKind.Object) slots = Field(slots, "slots");
        if (slots.ValueKind == JsonValueKind.Array)
            foreach (var slot in slots.EnumerateArray())
                if (Matches(slot, model, anonymous) && Positive(Field(slot, "n_ctx")) is { } n)
                    slotContext = Math.Min(slotContext ?? n, n);
        if (!identified) return new(Loaded: slotContext);
        var context = Positive(Field(Field(properties, "default_generation_settings"), "n_ctx")) ??
            Positive(Field(properties, "n_ctx"));
        var template = Field(properties, "chat_template");
        var flags = Field(properties, "chat_template_caps");
        var schemas = Flag(Field(flags, "supports_tools"));
        var calls = Flag(Field(flags, "supports_tool_calls"));
        var tools = schemas == false || calls == false ? false : schemas ?? calls;
        if (tools is null && template.ValueKind == JsonValueKind.String)
        {
            var text = template.GetString()!;
            if (text.Contains("tools", StringComparison.Ordinal) && (text.Contains("tool_call", StringComparison.Ordinal) ||
                text.Contains("function", StringComparison.Ordinal))) tools = true;
        }
        var vision = Flag(Field(Field(properties, "modalities"), "vision"));
        return new(context, tools, vision, slotContext ?? context);
    }

    internal static int? Positive(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ||
            value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.Integer | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out n)) return n is > 0 and <= 128_000_000 ? n : null;
        return null;
    }
}
