/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/OllamaClient.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns OllamaClient, OllamaTagsResponse, OllamaModel, OllamaDetails. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// Represents ollama client and keeps its related state and behavior together.
/// </summary>
public sealed partial class OllamaClient(HttpClient httpClient, ProviderUsageCaptureBuffer usageCapture,
    DulcheCapabilityResolver? resolver = null) : IOllamaClient
{
    /// <summary>
    /// Stores json options locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // Local discovery probes the standard, optional listener even on a fresh
    // installation. An explicitly configured endpoint must still report faults.
    internal bool IsOptionalLocalDiscovery => httpClient.BaseAddress?.AbsoluteUri == "http://127.0.0.1:11434/" &&
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OLLAMA_HOST"));

    /// <summary>
    /// Reports whether available async applies to the current state.
    /// </summary>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync("api/tags", cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
    }

    /// <summary>
    /// Retrieves models async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync("api/tags", cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<OllamaTagsResponse>(JsonOptions, cancellationToken).ConfigureAwait(false);
        return await DescribeModelsAsync(payload?.Models ?? [], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs stream chat asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = JsonContent.Create(BuildPayload(request, stream: true), options: JsonOptions)
        };
        using var response = await httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await ProviderStreamDeadline.ReadErrorAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _capabilities.ObserveLimit("ollama", httpClient.BaseAddress!.AbsoluteUri, request.Model, detail);
            throw new HttpRequestException($"Ollama returned {(int)response.StatusCode}: {ProviderHttp.SafeError(detail)}", null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var publicChannel = true;
        var activity = new ProviderStreamDeadline.Progress();
        var channel = new PublicAssistantChannel();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await ProviderStreamDeadline.ReadLineAsync(reader, cancellationToken, activity).ConfigureAwait(false);
            if (line is null) throw new EndOfStreamException("Ollama disconnected before the final response.");
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            _capabilities.DemandModelFrame(root, "ollama", httpClient.BaseAddress!.AbsoluteUri, request.Model);
            var visibleRoot = ProviderHttp.IsPublicTextChannel(root, "assistant");
            if (!visibleRoot) publicChannel = false;
            if (root.TryGetProperty("message", out var message))
            {
                activity.ObserveDelta(message);
                if (!visibleRoot || !ProviderHttp.IsPublicTextChannel(message, "assistant"))
                    publicChannel = false;
                else if (!publicChannel)
                    // A bare continuation cannot reopen a private channel.
                    publicChannel = root.TryGetProperty("channel", out _) || root.TryGetProperty("visibility", out _) ||
                        message.TryGetProperty("channel", out _) || message.TryGetProperty("visibility", out _);

                // An actual private frame still pins this attempt. No thinking
                // text or encoded control marker belongs in a string stream
                // also consumed by collaborative history and speech.
                if (message.TryGetProperty("thinking", out var thinking) &&
                    thinking.ValueKind == JsonValueKind.String && !thinking.ValueEquals(string.Empty))
                    yield return string.Empty;
                if (message.TryGetProperty("content", out var content) && content.ValueKind != JsonValueKind.Null)
                {
                    var chunk = PublicContent(content, publicChannel);
                    if (chunk.Length > 0)
                    {
                        var visible = channel.Append(chunk);
                        if (activity.TakeFirstGeneration() || visible.Length > 0) yield return visible;
                    }
                    else if (!content.ValueEquals(string.Empty))
                    {
                        publicChannel = false;
                        yield return string.Empty;
                    }
                }
            }
            if (root.TryGetProperty("done", out var done) && done.GetBoolean())
            {
                CaptureUsage(root, request.Model, request.GenerationRate);
                channel.ObserveFinish(request.GenerationRate, publicChannel && StoppedNormally(root));
                yield break;
            }
        }
    }

    /// <summary>
    /// Performs complete asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync("api/chat", BuildPayload(request, stream: false), JsonOptions, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await ProviderStreamDeadline.ReadErrorAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _capabilities.ObserveLimit("ollama", httpClient.BaseAddress!.AbsoluteUri, request.Model, detail);
            throw new HttpRequestException($"Ollama returned {(int)response.StatusCode}: {ProviderHttp.SafeError(detail)}", null, response.StatusCode);
        }
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        _capabilities.DemandModelFrame(document.RootElement, "ollama", httpClient.BaseAddress!.AbsoluteUri, request.Model);
        CaptureUsage(document.RootElement, request.Model, request.GenerationRate);
        var root = document.RootElement;
        var message = root.GetProperty("message");
        return PublicAssistantChannel.Filter(PublicContent(message.GetProperty("content"), ProviderHttp.IsPublicTextChannel(root, "assistant") &&
            ProviderHttp.IsPublicTextChannel(message, "assistant")), false, request.GenerationRate, StoppedNormally(root));
    }

    private static bool StoppedNormally(JsonElement root) =>
        root.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True &&
        root.TryGetProperty("done_reason", out var reason) && reason.ValueKind == JsonValueKind.String &&
        reason.ValueEquals("stop");

    private static string PublicContent(JsonElement content, bool visible)
    {
        if (content.ValueKind == JsonValueKind.Null) return string.Empty;
        if (content.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Ollama returned invalid message text.");
        if (!visible) return string.Empty;
        var text = content.GetString()!;
        // A provider string cannot masquerade as a legacy internal control frame.
        return text.Contains('\0') ? string.Empty : text;
    }

    /// <summary>
    /// Performs chat with tools asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync("api/chat", BuildToolPayload(request), JsonOptions, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await ProviderStreamDeadline.ReadErrorAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _capabilities.ObserveLimit("ollama", httpClient.BaseAddress!.AbsoluteUri, request.Model, detail);
            throw new HttpRequestException($"Ollama returned {(int)response.StatusCode}: {ProviderHttp.SafeError(detail)}", null, response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        _capabilities.DemandModelFrame(document.RootElement, "ollama", httpClient.BaseAddress!.AbsoluteUri, request.Model);
        CaptureUsage(document.RootElement, request.Model, request.GenerationRate);
        var message = document.RootElement.GetProperty("message");
        var content = message.TryGetProperty("content", out var contentElement)
            ? PublicContent(contentElement, ProviderHttp.IsPublicTextChannel(document.RootElement, "assistant") &&
                ProviderHttp.IsPublicTextChannel(message, "assistant")) : string.Empty;
        if (!message.TryGetProperty("tool_calls", out var toolCalls) || toolCalls.ValueKind == JsonValueKind.Null)
            return new(PublicAssistantChannel.Filter(content, false, request.GenerationRate,
                StoppedNormally(document.RootElement)), []);
        if (toolCalls.ValueKind != JsonValueKind.Array || !ProviderHttp.IsPublicTextChannel(document.RootElement, "assistant") ||
            !ProviderHttp.IsPublicTextChannel(message, "assistant") ||
            document.RootElement.TryGetProperty("done", out var done) && done.ValueKind != JsonValueKind.True ||
            document.RootElement.TryGetProperty("done_reason", out var reason) && reason.ValueKind == JsonValueKind.String &&
                reason.GetString() is "length" or "error")
            throw new InvalidDataException("Ollama returned a private or incomplete tool-call list.");

        // Verify every member before publishing the batch. Native calls may omit an
        // ID, but the application must see every ID the provider actually issued.
        var calls = new List<OllamaToolCall>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in toolCalls.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                (item.TryGetProperty("type", out var type) &&
                    (type.ValueKind != JsonValueKind.String || type.GetString() != "function")) ||
                !item.TryGetProperty("function", out var function) || function.ValueKind != JsonValueKind.Object ||
                !function.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String ||
                nameElement.GetString() is not { Length: > 0 } name || name.Trim() != name || name.Any(char.IsControl))
                throw new InvalidDataException("Ollama returned a malformed function call.");

            string? callId = null;
            if (item.TryGetProperty("id", out var id))
            {
                if (id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= 512 } value ||
                    value.Trim() != value || value.Any(char.IsControl) || !ids.Add(value))
                    throw new InvalidDataException("Ollama returned an invalid or repeated tool-call identifier.");
                callId = value;
            }
            var arguments = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            if (function.TryGetProperty("arguments", out var data))
                ReadToolArguments(data, arguments);
            else if (request.Tools.Where(tool => tool.Name == name).ToArray() is not [{ Required.Count: 0 }])
                throw new InvalidDataException("Ollama omitted the function arguments.");
            calls.Add(new OllamaToolCall(name, arguments, callId));
        }
        content = PublicAssistantChannel.Filter(content, calls.Count > 0, request.GenerationRate,
            StoppedNormally(document.RootElement));
        return new OllamaToolResponse(content, calls)
            { HasPublicAssistantText = content.Length > 0 && ProviderHttp.HasPublicText(request, message, calls.Count) };
    }

    private static void ReadToolArguments(JsonElement data, Dictionary<string, JsonElement> arguments)
    {
        // Both native objects and serialized objects occur. An unreadable value
        // must never become a valid zero-argument invocation.
        try
        {
            using var parsed = data.ValueKind == JsonValueKind.String
                ? JsonDocument.Parse(data.GetString()!, new JsonDocumentOptions { AllowDuplicateProperties = false })
                : null;
            var value = parsed?.RootElement ?? data;
            if (value.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Ollama returned non-object tool arguments.");
            foreach (var property in value.EnumerateObject())
                if (!arguments.TryAdd(property.Name, property.Value.Clone()))
                    throw new InvalidDataException("Ollama returned duplicate tool arguments.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Ollama returned malformed tool arguments.");
        }
    }

    /// <summary>
    /// Performs pull model asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task PullModelAsync(string model, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("A model name is required.", nameof(model));
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/pull")
        {
            Content = JsonContent.Create(new { model = model.Trim(), stream = true }, options: JsonOptions)
        };
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"Ollama returned {(int)response.StatusCode}: {detail}", null, response.StatusCode);
        }
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        while (await ProviderStreamDeadline.ReadLineAsync(reader, cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.TryGetProperty("error", out var error))
                throw new InvalidOperationException(error.GetString() ?? "Ollama model download failed.");
            if (document.RootElement.TryGetProperty("total", out var totalElement) &&
                document.RootElement.TryGetProperty("completed", out var completedElement) &&
                totalElement.TryGetInt64(out var total) && completedElement.TryGetInt64(out var completed) && total > 0)
                progress?.Report(Math.Clamp((double)completed / total, 0, 1));
        }
        progress?.Report(1);
    }

    /// <summary>
    /// Performs delete model asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task DeleteModelAsync(string model, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("A model name is required.", nameof(model));
        using var request = new HttpRequestMessage(HttpMethod.Delete, "api/delete")
        {
            Content = JsonContent.Create(new { model = model.Trim() }, options: JsonOptions)
        };
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"Ollama returned {(int)response.StatusCode}: {detail}", null, response.StatusCode);
        }
    }

    /// <summary>
    /// Performs the capture usage step owned by this component.
    /// </summary>
    private void CaptureUsage(JsonElement root, string model, ChatGenerationRate? generation)
    {
        var input = ReadInt64(root, "prompt_eval_count");
        var output = ReadInt64(root, "eval_count");
        if (input is null && output is null) return;
        generation?.ObserveUsage(input, output);
        usageCapture.Set(new ProviderUsageSnapshot(
            "ollama", model, input, output, null, null,
            UsageMeasurementKind.ProviderConfirmed, DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Performs the read int64 step owned by this component.
    /// </summary>
    private static long? ReadInt64(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : null;

    /// <summary>
    /// Builds payload from the currently available inputs.
    /// </summary>
    private static Dictionary<string, object> GenerationSettings(LocalInferenceRuntimeProfile runtime, GenerationOptions? options)
    {
        var settings = new Dictionary<string, object>
        {
            ["num_ctx"] = runtime.ContextLimit, ["temperature"] = Math.Clamp(options?.Temperature ?? 0.7, 0, 2)
        };
        if (options?.ProfileRepetitionPenalty is > 0 and <= 2 and var penalty)
            settings["repeat_penalty"] = penalty;
        if (options?.OutputTokenLimit is > 0 and var limit) settings["num_predict"] = limit;
        return settings;
    }

    private static object BuildPayload(OllamaChatRequest request, bool stream)
    {
        var runtimeProfile = LocalInferenceRuntimeProfile.Create(
            request.Effort,
            request.Options?.ContextLimit ?? 32768);
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt)) messages.Add(new { role = "system", content = request.SystemPrompt });
        messages.AddRange(request.Messages.Select(x => new { role = x.Role, content = x.Content, images = x.Images }));
        return new
        {
            model = request.Model,
            messages,
            stream,
            options = GenerationSettings(runtimeProfile, request.Options),
            keep_alive = runtimeProfile.KeepAlive
        };
    }

    /// <summary>
    /// Builds tool payload from the currently available inputs.
    /// </summary>
    private static object BuildToolPayload(OllamaToolRequest request)
    {
        var runtimeProfile = LocalInferenceRuntimeProfile.Create(
            request.Effort,
            request.Options?.ContextLimit ?? 32768);
        var messages = new List<object>();
        var prompt = ProviderHttp.ToolSystemPrompt(request);
        if (!string.IsNullOrWhiteSpace(prompt)) messages.Add(new { role = "system", content = prompt });
        foreach (var correlated in ProviderToolTurnCorrelation.Correlate(request.Messages, "ollama"))
        {
            var message = correlated.Turn;
            if (message.ToolCalls is { Count: > 0 })
            {
                messages.Add(new
                {
                    role = message.Role,
                    content = message.Content,
                    tool_calls = correlated.Calls.Select(correlation => new
                    {
                        id = correlation.Id,
                        type = "function",
                        function = new { name = correlation.Call.Name, arguments = correlation.Call.Arguments }
                    })
                });
            }
            else if (!string.IsNullOrWhiteSpace(message.ToolName))
            {
                messages.Add(new { role = message.Role, content = message.Content, tool_name = message.ToolName, tool_call_id = correlated.ResultCallId });
            }
            else
            {
                messages.Add(new { role = message.Role, content = message.Content, images = message.Images });
            }
        }

        var tools = request.Tools.Select(tool => new
        {
            type = "function",
            function = new
            {
                name = tool.Name,
                description = tool.Description,
                parameters = ProviderHttp.ConvertToolSchema(tool)
            }
        });
        return new
        {
            model = request.Model,
            messages,
            tools,
            stream = false,
            options = GenerationSettings(runtimeProfile, request.Options),
            keep_alive = runtimeProfile.KeepAlive
        };
    }

    /// <summary>
    /// Represents ollama tags response and keeps its related state and behavior together.
    /// </summary>
    private sealed record OllamaTagsResponse(IReadOnlyList<OllamaModel> Models);
    /// <summary>
    /// Represents ollama model and keeps its related state and behavior together.
    /// </summary>
    private sealed record OllamaModel(
        string? Name,
        string? Model,
        long Size,
        [property: JsonPropertyName("modified_at")] DateTimeOffset ModifiedAt,
        OllamaDetails? Details);
    /// <summary>
    /// Represents ollama details and keeps its related state and behavior together.
    /// </summary>
    private sealed record OllamaDetails(
        string? Family,
        [property: JsonPropertyName("parameter_size")] string? ParameterSize,
        [property: JsonPropertyName("quantization_level")] string? QuantizationLevel);
}
