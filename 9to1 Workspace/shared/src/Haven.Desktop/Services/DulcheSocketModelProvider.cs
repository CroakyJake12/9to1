using System.Collections.Frozen;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using HavenOS.Apps.Dev.Autonomous;

namespace Haven.Desktop.Services;

/// <summary>Catalogue and inference through the same supervised device-local Dulche owner.</summary>
internal sealed partial class DulcheSocketModelProvider(DulcheLocalClient client,
    DulcheCapabilityResolver? resolver = null) : IDulcheQuestionTransport
{
    internal const string ProviderId = "dulche-local";
    private readonly DulcheCapabilityResolver _resolver = resolver ?? new();
    private static readonly IReadOnlySet<ToolCapability> TextCapabilities =
        new[] { ToolCapability.Text, ToolCapability.Streaming }.ToFrozenSet();

    public string Id => ProviderId;
    public string DisplayName => "Dulche on this device";
    public ModelProviderKind Kind => ModelProviderKind.OpenAICompatible;
    public bool IsLocal => true;
    public bool CanManageModels => false;

    public async Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken)
    {
        var raw = await client.GetAsync("status", cancellationToken).ConfigureAwait(false) as JsonObject ?? new JsonObject();
        var status = DulcheUnixSocketGateway.ParseStatus(raw);
        if (status.StopAll || !string.Equals(status.Phase, "ready", StringComparison.Ordinal)) return [];
        var rows = raw["models"] as JsonArray ?? new JsonArray();
        // Unloaded entries require an explicit admission promise from the current daemon.
        // Older daemons remain usable for loaded text models without pretending they can cold-start.
        var eligible = status.Models.Where(model => model.IsLoaded || model.CanStart == true)
            .GroupBy(model => model.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single());
        var choices = await _resolver.ReadPreferencesAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<ProviderModelDescriptor>();
        foreach (var model in eligible)
        {
            var row = rows.OfType<JsonObject>().Single(item => item["id"]?.ToString() == model.Id);
            var caps = ReadCapabilities(row["capabilities"]);
            // Thunder is managed by Dulche. Use only the daemon's observation of
            // this exact model, never connect to an unverified port from the catalogue.
            var runtime = DulcheCapabilityResolver.RuntimeReport(JsonSerializer.SerializeToElement(row["props"]),
                JsonSerializer.SerializeToElement(row["slots"]), model.Id, true);
            int? context = model.ContextLength > 0 ? model.ContextLength : null;
            var declared = row["capabilities"] is JsonArray;
            var report = new DulcheCapabilityResolver.Report(runtime.Context ?? context,
                declared ? caps.Contains(ToolCapability.Tools) : runtime.Tools,
                declared ? caps.Contains(ToolCapability.Vision) : runtime.Vision,
                model.IsLoaded ? runtime.Loaded ?? context : null);
            var descriptor = await _resolver.ResolveAsync(Id, client.SocketIdentity,
                new(model.Id, 0, DisplayName, "", "", caps, DateTimeOffset.UnixEpoch), report, true, null, cancellationToken, choices: choices)
                .ConfigureAwait(false);
            if (descriptor.Evidence is { } evidence && ReadAssignment(row, model) is { } assignment)
                descriptor = descriptor with { Evidence = evidence with { Assignment = assignment } };
            result.Add(new(Id, IsLocal, descriptor, descriptor.ReportedContextWindow, model.Name));
        }
        return result;
    }

    private static ModelRuntimeAssignment? ReadAssignment(JsonObject row, DeveloperModelInfo model)
    {
        static string? Label(JsonNode? value) =>
            value is JsonValue field && field.TryGetValue<string>(out var text) && text.Length is > 0 and <= 96 &&
            text.All(c => char.IsAsciiLetterOrDigit(c) || " ._-/+()".Contains(c)) ? text : null;
        var engine = Label(row["engine"]);
        var device = Label(row["gpu"]);
        if (engine is null || engine != model.Engine) return null;
        // The maintained managed-strata contract fixes the engine, device,
        // quantization and allocation. Neither a model title nor its family
        // establishes that contract. Other backends can report an assignment
        // without making a claim about the available alternatives.
        var fixedEngine = row["managed"] is JsonValue managed && managed.TryGetValue<bool>(out var owned) && owned &&
            Label(row["kind"]) == "managed-strata" && row["settings"] is JsonObject settings &&
            Label(settings["profile"]) == "verified" && Label(settings["engine"]) == engine &&
            device is not null && Label(settings["gpu"]) == device && Label(row["quantization"]) is { } quantization &&
            Label(settings["quantization"]) == quantization && settings["context"] is JsonValue context &&
            context.TryGetValue<int>(out var tokens) && tokens > 0 && tokens == model.ContextLength;
        return new(engine, device, model.IsLoaded, fixedEngine);
    }

    private static IReadOnlySet<ToolCapability> ReadCapabilities(JsonNode? value)
    {
        if (value is not JsonArray list) return TextCapabilities;
        var result = new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Streaming };
        foreach (var item in list)
        {
            var cap = item?.ToString().ToLowerInvariant();
            if (cap is "tools" or "tool_calls") result.Add(ToolCapability.Tools);
            if (cap is "vision" or "images") result.Add(ToolCapability.Vision);
            if (cap is "structured_output") result.Add(ToolCapability.StructuredOutput);
            if (cap is "usage") result.Add(ToolCapability.UsageReporting);
        }
        return result.ToFrozenSet();
    }

    private async Task<IReadOnlySet<ToolCapability>> RequireCapabilityAsync(
        string model, ToolCapability capability, CancellationToken token)
    {
        // Keep this action's snapshot local so a concurrent catalogue refresh cannot
        // clear or replace its capabilities halfway through rich-request validation.
        var models = await GetModelsAsync(token).ConfigureAwait(false);
        var caps = models.SingleOrDefault(item => item.Name == model)?.Capabilities;
        if (caps is null || !caps.Contains(capability))
            throw new NotSupportedException($"Dulche does not currently advertise {capability} for {model}.");
        return caps;
    }

    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var ready = (await GetModelsAsync(cancellationToken).ConfigureAwait(false)).Count > 0;
            return new(Id, ready, ready ? "Dulche has models available for inference." : "Dulche has no eligible model.",
                Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            return new(Id, false, "The local Dulche status is unavailable.", Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
        }
    }

    private Func<CancellationToken, Task>? PrivateDispatch(GenerationOptions? options)
    {
        if (!OriginalPrivateContextDispatch.RequiresGuard(options)) return null;
        OriginalPrivateContextDispatch.ValidateProviderRoute(options, this);
        return token => OriginalPrivateContextDispatch.ValidateProviderAsync(options, this, token);
    }

    public IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken cancellationToken) =>
        StreamCoreAsync(request, request.ReasoningId, cancellationToken);

    private async IAsyncEnumerable<string> StreamCoreAsync(OllamaChatRequest request, string? reasoningId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Model);
        if (request.EnableTools ||
            request.Messages.Any(message => message.Role is not ("system" or "user" or "assistant")))
            throw new NotSupportedException("Use the typed Dulche tool route.");
        if (request.Messages.Any(message => message.Images is { Count: > 0 }))
            await RequireCapabilityAsync(request.Model, ToolCapability.Vision, cancellationToken).ConfigureAwait(false);

        var messages = OpenAiCompatibleModelProviderBase.BuildToolMessages(
            request.Messages.Select(message => new OllamaToolTurn(message.Role, message.Content, Images: message.Images)).ToArray(),
            request.SystemPrompt);
        var payload = await BindReasoningAsync(request.Model, reasoningId, new
        {
            model = request.Model, messages, stream = true,
            specialist_id = request.Options?.SpecialistId?.ToString("D"),
            temperature = Math.Clamp(request.Options?.Temperature ?? 0.7, 0, 2),
        }, cancellationToken, request.Options?.OutputTokenLimit).ConfigureAwait(false);
        await foreach (var piece in client.StreamLocalModelAsync(payload, cancellationToken,
            PrivateDispatch(request.Options), request.GenerationRate,
            detail => _resolver.ObserveLimit(Id, client.SocketIdentity, request.Model, detail)).ConfigureAwait(false)) yield return piece;
    }

    public async Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken)
    {
        var result = new StringBuilder();
        await foreach (var delta in StreamChatAsync(request, cancellationToken).ConfigureAwait(false)) result.Append(delta);
        return result.ToString();
    }

    public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken) =>
        ToolsCoreAsync(request, request.ReasoningId, cancellationToken);

    private async Task<OllamaToolResponse> ToolsCoreAsync(OllamaToolRequest request, string? reasoningId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Model);
        var capabilities = await RequireCapabilityAsync(request.Model, ToolCapability.Tools, cancellationToken).ConfigureAwait(false);
        if (request.Messages.Any(message => message.Images is { Count: > 0 }) &&
            !capabilities.Contains(ToolCapability.Vision))
            throw new NotSupportedException("Dulche has not advertised vision for the selected tool model.");
        var calls = new SortedDictionary<int, (StringBuilder Id, StringBuilder Name, StringBuilder Arguments)>();
        string? finish = null;
        // The SSE reader caps each frame. This turn is also reconstructed
        // across frames and calls, and needs one aggregate ceiling of its own.
        var buffered = 0L;
        void Charge(string? fragment)
        {
            if (fragment is null) return;
            buffered += Encoding.UTF8.GetByteCount(fragment);
            if (buffered > ProviderStreamDeadline.MaximumBufferedBytes)
                throw new InvalidDataException("The model returned too much data for a single tool response.");
        }
        void Observe(JsonNode frame)
        {
            var entries = frame["choices"]?.AsArray();
            if (entries is { Count: > 1 }) throw new InvalidDataException("Dulche returned multiple competing responses.");
            var choice = entries?.FirstOrDefault();
            finish = choice?["finish_reason"]?.GetValue<string>() ?? finish;
            if (choice?["delta"]?["tool_calls"] is not JsonArray deltas) return;
            if (deltas.Count > 64) throw new InvalidDataException("Dulche returned too many calls.");
            foreach (var delta in deltas)
            {
                var index = delta?["index"]?.GetValue<int>() ?? -1;
                if (index is < 0 or >= 64) throw new InvalidDataException("Dulche returned an invalid tool-call index.");
                if (!calls.TryGetValue(index, out var call))
                    calls[index] = call = (new StringBuilder(), new StringBuilder(), new StringBuilder());
                var id = delta?["id"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(id))
                {
                    if (id.Length > 512 || id.Trim() != id || id.Any(char.IsControl))
                        throw new InvalidDataException("Dulche returned an invalid function identity.");
                    if (call.Id.Length != 0 && call.Id.ToString() != id)
                        throw new InvalidDataException("Dulche changed an issued tool-call identity.");
                    if (call.Id.Length == 0) call.Id.Append(id);
                }
                var part = delta?["function"];
                var name = part?["name"]?.GetValue<string>();
                var arguments = part?["arguments"]?.GetValue<string>();
                Charge(name);
                Charge(arguments);
                call.Name.Append(name);
                call.Arguments.Append(arguments);
                if (call.Name.Length > 256 || call.Arguments.Length > 4 * 1024 * 1024)
                    throw new InvalidDataException("Dulche returned an oversized tool call.");
            }
        }
        var content = new StringBuilder();
        var payload = await BindReasoningAsync(request.Model, reasoningId, new
        {
            model = request.Model,
            specialist_id = request.Options?.SpecialistId?.ToString("D"),
            messages = OpenAiCompatibleModelProviderBase.BuildToolMessages(request.Messages,
                request.AllowAssistantUpdates && request.ExecutionContext is null
                    ? NativeClock.BeforeSnapshot(request.SystemPrompt, ChatAssistantUpdates.Instruction) : request.SystemPrompt),
            tools = request.Tools.Select(tool => new
            {
                type = "function",
                function = new
                {
                    name = tool.Name, description = tool.Description,
                    parameters = tool.InputSchema is { } schema ? (object)schema : new Dictionary<string, object>
                    { ["type"] = "object", ["properties"] = tool.Properties, ["required"] = tool.Required }
                }
            }).ToArray(),
            tool_choice = "auto", stream = true,
            temperature = Math.Clamp(request.Options?.Temperature ?? 0.7, 0, 2),
        }, cancellationToken, request.Options?.OutputTokenLimit).ConfigureAwait(false);
        await foreach (var delta in client.StreamLocalToolModelAsync(payload, Observe, cancellationToken, PrivateDispatch(request.Options), request.GenerationRate,
            detail => _resolver.ObserveLimit(Id, client.SocketIdentity, request.Model, detail)).ConfigureAwait(false))
        {
            Charge(delta);
            content.Append(delta);
        }
        if ((calls.Count > 0) != (finish == "tool_calls"))
            throw new InvalidDataException("Dulche's tool response and terminal reason disagree.");
        var parsed = new List<OllamaToolCall>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, call) in calls)
        {
            var id = call.Id.ToString();
            var name = call.Name.ToString();
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id) || !request.Tools.Any(tool => tool.Name == name))
                throw new InvalidDataException("Dulche returned an ambiguous or unrequested tool call.");
            using var arguments = JsonDocument.Parse(call.Arguments.ToString(),
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (arguments.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Dulche tool arguments must be a complete JSON object.");
            parsed.Add(new(name, arguments.RootElement.EnumerateObject().ToDictionary(
                item => item.Name, item => item.Value.Clone(), StringComparer.Ordinal), id));
        }
        return new(content.ToString(), parsed)
        {
            HasPublicAssistantText = content.Length > 0 && parsed.Count > 0 && request.AllowAssistantUpdates &&
                request.ExecutionContext is null
        };
    }
}
