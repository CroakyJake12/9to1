/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/AnthropicModelProvider.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns AnthropicModelProvider. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// Represents anthropic model provider and keeps its related state and behavior together.
/// </summary>
public sealed class AnthropicModelProvider(
    IHttpClientFactory httpClients,
    IProviderConfigurationStore configurations,
    IProviderSecretStore secrets,
    ProviderUsageCaptureBuffer usageCapture) : IModelProvider
{
    /// <summary>
    /// Stores default endpoint locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const string DefaultEndpoint = "https://api.anthropic.com/v1/";
    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public string Id => "anthropic";
    /// <summary>
    /// Gets or updates display name, the bindable or domain state represented by this property.
    /// </summary>
    public string DisplayName => "Anthropic";
    /// <summary>
    /// Gets or updates kind, the bindable or domain state represented by this property.
    /// </summary>
    public ModelProviderKind Kind => ModelProviderKind.Anthropic;
    /// <summary>
    /// Reports whether local applies to the current state.
    /// </summary>
    public bool IsLocal => false;
    /// <summary>
    /// Reports whether manage models applies to the current state.
    /// </summary>
    public bool CanManageModels => false;

    /// <summary>
    /// Performs check health asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
            using var response = await client.GetAsync("models", cancellationToken).ConfigureAwait(false);
            await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
            return new(Id, true, "Connected to Anthropic.", System.Diagnostics.Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            return new(Id, false, ex.Message, System.Diagnostics.Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
        }
    }

    /// <summary>
    /// Retrieves models async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken)
    {
        ProviderConfiguration configuration;
        try { configuration = await ProviderHttp.RequireEnabledAsync(configurations, Id, DefaultEndpoint, cancellationToken).ConfigureAwait(false); }
        catch (InvalidOperationException) { return []; }
        using var client = await CreateClientAsync(configuration, cancellationToken).ConfigureAwait(false);
        using var response = await client.GetAsync("models", cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
        var result = new List<ProviderModelDescriptor>();
        foreach (var item in data.EnumerateArray())
        {
            var name = item.TryGetProperty("id", out var id) ? id.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) continue;
            var displayName = item.TryGetProperty("display_name", out var display) ? display.GetString() : name;
            var capabilities = new HashSet<ToolCapability>
            {
                ToolCapability.Text, ToolCapability.Streaming, ToolCapability.Tools,
                ToolCapability.StructuredOutput, ToolCapability.Vision, ToolCapability.PromptCaching,
                ToolCapability.UsageReporting
            };
            result.Add(new(Id, false, new ModelDescriptor(name, 0, "Anthropic", string.Empty, string.Empty, capabilities, DateTimeOffset.UtcNow), null, displayName));
        }
        return result;
    }

    /// <summary>
    /// Performs stream chat asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "messages")
        {
            Content = JsonContent.Create(BuildPayload(request, true), options: ProviderHttp.Json)
        };
        using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        long? inputTokens = null;
        long? outputTokens = null;
        long? cachedTokens = null;
        var seenMessage = false;
        var publicMessage = false;
        bool? ended = null;
        var channel = new PublicAssistantChannel();
        var lastBlock = -1;
        var publicBlock = -1;
        var activity = new ProviderStreamDeadline.Progress();
        while (await ProviderStreamDeadline.ReadDataLineAsync(reader, cancellationToken, activity).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            var json = line[5..].Trim();
            if (json.Length == 0) continue;
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
            if (type == "message_delta" && root.TryGetProperty("delta", out var terminal) &&
                terminal.ValueKind == JsonValueKind.Object && terminal.TryGetProperty("stop_reason", out var stop) &&
                stop.ValueKind != JsonValueKind.Null)
                ended = ended is null && EndedTurn(terminal);
            if (type == "message_start" && root.TryGetProperty("message", out var startMessage) && startMessage.TryGetProperty("usage", out var startUsage))
                ReadUsage(startUsage, ref inputTokens, ref outputTokens, ref cachedTokens);
            else if (type == "message_delta" && root.TryGetProperty("usage", out var deltaUsage))
                ReadUsage(deltaUsage, ref inputTokens, ref outputTokens, ref cachedTokens);
            else if (type == "message_stop")
            {
                CaptureUsage(request.Model, inputTokens, outputTokens, cachedTokens);
                channel.ObserveFinish(request.GenerationRate, publicMessage && ended == true);
                yield break;
            }

            activity.ObserveTokens(outputTokens);
            if (type == "message_start")
            {
                publicBlock = -1;
                publicMessage = !seenMessage && lastBlock < 0 &&
                    HasEnvelope(root, "message", indexed: false) && root.TryGetProperty("message", out var header) &&
                    IsPublicMessage(header) && header.TryGetProperty("type", out var messageType) &&
                    messageType.ValueEquals("message") && header.TryGetProperty("role", out var role) &&
                    role.ValueEquals("assistant") && header.TryGetProperty("content", out var initial) &&
                    initial.ValueKind == JsonValueKind.Array && initial.GetArrayLength() == 0;
                seenMessage = true;
            }
            else if (type == "content_block_start")
            {
                publicBlock = -1;
                if (!TryBlockIndex(root, out var index) || index <= lastBlock)
                {
                    publicMessage = false;
                    continue;
                }
                lastBlock = index;
                if (publicMessage && HasEnvelope(root, "content_block", indexed: true) &&
                    PublicTextBlock(root.GetProperty("content_block")) is not null)
                    publicBlock = index;
            }
            else if (type == "content_block_delta")
            {
                if (!root.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                {
                    publicBlock = -1;
                    continue;
                }
                activity.ObserveDelta(delta);
                var bound = publicBlock >= 0 && TryBlockIndex(root, out var index) && index == publicBlock &&
                    HasEnvelope(root, "delta", indexed: true) && HasEnvelope(delta, "text", indexed: false) &&
                    delta.GetProperty("type").ValueEquals("text_delta");
                if (!bound) publicBlock = -1;
                if (!delta.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String ||
                    text.ValueEquals(string.Empty))
                {
                    if (activity.TakeFirstGeneration()) yield return string.Empty;
                    continue;
                }
                _ = activity.TakeFirstGeneration();
                // An already consumed text frame still prevents provider replay,
                // even if its block or channel made the text unsuitable for display.
                var value = bound ? text.GetString()! : string.Empty;
                if (value.Contains('\0')) { publicBlock = -1; value = string.Empty; }
                yield return channel.Append(value);
            }
            else if (type != "ping" || root.EnumerateObject().Count() != 1)
                publicBlock = -1; // block stop, terminal metadata or unknown framing
        }
        throw new EndOfStreamException("The provider disconnected before the response finished.");
    }

    private static bool EndedTurn(JsonElement root) =>
        root.TryGetProperty("stop_reason", out var reason) && reason.ValueKind == JsonValueKind.String &&
        reason.ValueEquals("end_turn");

    /// <summary>
    /// Performs complete asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken)
    {
        using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
        using var response = await client.PostAsJsonAsync("messages", BuildPayload(request, false), ProviderHttp.Json, cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        CaptureUsage(document.RootElement, request.Model);
        return PublicAssistantChannel.Filter(ReadText(document.RootElement), false, request.GenerationRate,
            EndedTurn(document.RootElement));
    }

    /// <summary>
    /// Performs chat with tools asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken)
    {
        using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
        using var response = await client.PostAsJsonAsync("messages", BuildToolPayload(request), ProviderHttp.Json, cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        CaptureUsage(document.RootElement, request.Model);
        var calls = new List<OllamaToolCall>();
        if (document.RootElement.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (!block.TryGetProperty("type", out var type) || type.GetString() != "tool_use") continue;

                var callId = block.TryGetProperty("id", out var idElement)
                    && idElement.ValueKind == JsonValueKind.String
                    ? idElement.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(callId))
                    throw new InvalidDataException("Anthropic returned a tool_use block without an identifier.");

                var name = block.TryGetProperty("name", out var nameElement)
                    && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(name))
                    throw new InvalidDataException("Anthropic returned a tool_use block without a tool name.");

                if (!block.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"Anthropic returned non-object input for tool '{name}'.");

                var arguments = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in input.EnumerateObject())
                {
                    if (!arguments.TryAdd(property.Name, property.Value.Clone()))
                        throw new InvalidDataException(
                            $"Anthropic returned duplicate input '{property.Name}' for tool '{name}'.");
                }
                calls.Add(new OllamaToolCall(name, arguments, callId));
            }
        }
        // Anthropic separates text blocks from private thinking and tool_use.
        // Only the single explicitly public block can supply an update.
        var root = document.RootElement;
        var answer = PublicAssistantChannel.Filter(ReadText(root), calls.Count > 0, request.GenerationRate, EndedTurn(root));
        return new(answer, calls)
        {
            HasPublicAssistantText = answer.Length > 0 && ProviderHttp.CanReportUpdates(request) && calls.Count > 0 &&
                root.TryGetProperty("role", out var role) && role.ValueKind == JsonValueKind.String &&
                role.ValueEquals("assistant") &&
                root.EnumerateObject().Count(field => field.NameEquals("role") || field.NameEquals("content")) == 2 &&
                content.EnumerateArray().Where(block => block.TryGetProperty("type", out var type) &&
                    type.ValueKind == JsonValueKind.String && type.ValueEquals("text")).Take(2).ToArray() is [var publicBlock] &&
                publicBlock.EnumerateObject().Count(field => field.NameEquals("text") || field.NameEquals("type")) == 2 &&
                publicBlock.TryGetProperty("text", out var publicText) && publicText.ValueKind == JsonValueKind.String
        };
    }

    /// <summary>
    /// Creates client async with the invariants required by its callers.
    /// </summary>
    private async Task<HttpClient> CreateClientAsync(CancellationToken cancellationToken) =>
        await CreateClientAsync(await ProviderHttp.RequireEnabledAsync(configurations, Id, DefaultEndpoint, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Creates client async with the invariants required by its callers.
    /// </summary>
    private async Task<HttpClient> CreateClientAsync(ProviderConfiguration configuration, CancellationToken cancellationToken)
    {
        var client = ProviderHttp.CreateClient(httpClients, "Haven.ModelProvider.anthropic", configuration);
        ProviderStreamDeadline.LimitModelBuffer(client);
        client.DefaultRequestHeaders.TryAddWithoutValidation("x-api-key", await ProviderHttp.RequireSecretAsync(secrets, Id, cancellationToken).ConfigureAwait(false));
        client.DefaultRequestHeaders.TryAddWithoutValidation("anthropic-version", configuration.Metadata.TryGetValue("api-version", out var version) ? version : "2023-06-01");
        return client;
    }

    /// <summary>
    /// Builds payload from the currently available inputs.
    /// </summary>
    private static object BuildPayload(OllamaChatRequest request, bool stream) => new
    {
        model = request.Model,
        max_tokens = GenerationOptions.ResolveOutputBudget(request.Options,
            Math.Clamp(request.Options?.ContextLimit / 4 ?? 4096, 256, 32768), 32768),
        system = request.SystemPrompt,
        messages = request.Messages.Where(message => message.Role is "user" or "assistant").Select(ToMessage),
        temperature = Math.Clamp(request.Options?.Temperature ?? 0.7, 0, 1),
        stream
    };

    /// <summary>
    /// Builds tool payload from the currently available inputs.
    /// </summary>
    private static object BuildToolPayload(OllamaToolRequest request) => new
    {
        model = request.Model,
        max_tokens = GenerationOptions.ResolveOutputBudget(request.Options,
            Math.Clamp(request.Options?.ContextLimit / 4 ?? 4096, 256, 32768), 32768),
        system = ProviderHttp.ToolSystemPrompt(request),
        messages = BuildToolMessages(request.Messages),
        tools = request.Tools.Select(tool => new { name = tool.Name, description = tool.Description, input_schema = ProviderHttp.ConvertToolSchema(tool) }),
        temperature = Math.Clamp(request.Options?.Temperature ?? 0.7, 0, 1)
    };

    /// <summary>
    /// Builds tool messages from the currently available inputs.
    /// </summary>
    internal static IReadOnlyList<object> BuildToolMessages(IReadOnlyList<OllamaToolTurn> messages)
    {
        var correlated = ProviderToolTurnCorrelation.Correlate(messages, "toolu_haven");
        var result = new List<object>(correlated.Count);

        for (var index = 0; index < correlated.Count; index++)
        {
            var current = correlated[index];
            var message = current.Turn;

            if (current.Calls.Count > 0)
            {
                var content = new List<object>();
                if (!string.IsNullOrWhiteSpace(message.Content))
                    content.Add(new { type = "text", text = message.Content });
                content.AddRange(current.Calls.Select(value => (object)new
                {
                    type = "tool_use",
                    id = value.Id,
                    name = value.Call.Name,
                    input = value.Call.Arguments
                }));
                result.Add(new { role = "assistant", content });
                continue;
            }

            if (current.ResultCallId is not null)
            {
                var toolResults = new List<object>();
                while (index < correlated.Count && correlated[index].ResultCallId is not null)
                {
                    var toolResult = correlated[index];
                    toolResults.Add(new
                    {
                        type = "tool_result",
                        tool_use_id = toolResult.ResultCallId,
                        content = toolResult.Turn.Content
                    });
                    index++;
                }
                index--;
                result.Add(new { role = "user", content = toolResults });
                continue;
            }

            if (message.Role is "user" or "assistant")
                result.Add(ToToolMessage(message));
        }

        return result;
    }

    /// <summary>
    /// Performs the to message step owned by this component.
    /// </summary>
    private static object ToMessage(OllamaMessage message)
    {
        if (message.Images is not { Count: > 0 }) return new { role = message.Role, content = (object)message.Content };
        var content = new List<object>();
        content.AddRange(message.Images.Select(image => (object)new { type = "image", source = new { type = "base64", media_type = "image/jpeg", data = image } }));
        content.Add(new { type = "text", text = message.Content });
        return new { role = message.Role, content = (object)content };
    }

    /// <summary>
    /// Performs the to tool message step owned by this component.
    /// </summary>
    private static object ToToolMessage(OllamaToolTurn message)
    {
        if (message.Images is not { Count: > 0 })
            return new { role = message.Role, content = (object)message.Content };

        var content = new List<object>();
        content.AddRange(message.Images.Select(image => (object)new
        {
            type = "image",
            source = new { type = "base64", media_type = "image/jpeg", data = image }
        }));
        content.Add(new { type = "text", text = message.Content });
        return new { role = message.Role, content = (object)content };
    }

    /// <summary>
    /// Performs the capture usage step owned by this component.
    /// </summary>
    private void CaptureUsage(JsonElement root, string model)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return;
        long? input = null;
        long? output = null;
        long? cached = null;
        ReadUsage(usage, ref input, ref output, ref cached);
        CaptureUsage(model, input, output, cached);
    }

    /// <summary>
    /// Performs the capture usage step owned by this component.
    /// </summary>
    private void CaptureUsage(string model, long? input, long? output, long? cached)
    {
        if (input is null && output is null && cached is null) return;
        usageCapture.Set(new ProviderUsageSnapshot(
            Id, model, input, output, cached, null,
            UsageMeasurementKind.ProviderConfirmed, DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Performs the read usage step owned by this component.
    /// </summary>
    private static void ReadUsage(JsonElement usage, ref long? input, ref long? output, ref long? cached)
    {
        input = ReadInt64(usage, "input_tokens") ?? input;
        output = ReadInt64(usage, "output_tokens") ?? output;
        var cacheRead = ReadInt64(usage, "cache_read_input_tokens");
        var cacheCreation = ReadInt64(usage, "cache_creation_input_tokens");
        if (cacheRead is not null || cacheCreation is not null) cached = (cacheRead ?? 0) + (cacheCreation ?? 0);
    }

    /// <summary>
    /// Performs the read int64 step owned by this component.
    /// </summary>
    private static long? ReadInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : null;

    // SSE envelopes use event types rather than message/block types.
    // Only the exact native fields are eligible. Extra or duplicate
    // discriminators cannot turn a private block into a public delta.
    private static bool HasEnvelope(JsonElement node, string payload, bool indexed) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty("type", out var type) &&
        type.ValueKind == JsonValueKind.String && node.TryGetProperty(payload, out _) &&
        (!indexed || node.TryGetProperty("index", out _)) &&
        node.EnumerateObject().Count() == (indexed ? 3 : 2);

    private static bool TryBlockIndex(JsonElement frame, out int index)
    {
        index = -1;
        return frame.TryGetProperty("index", out var number) && number.ValueKind == JsonValueKind.Number &&
            number.TryGetInt32(out index) && index >= 0;
    }

    private static bool IsPublicMessage(JsonElement root) =>
        ProviderHttp.IsPublicTextChannel(root, "assistant") &&
        (!root.TryGetProperty("type", out var type) || type.ValueEquals("message"));

    private static string? PublicTextBlock(JsonElement block)
    {
        if (!ProviderHttp.IsPublicTextChannel(block, "assistant", part: true, requireType: true) ||
            !block.GetProperty("type").ValueEquals("text") ||
            !block.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) return null;
        var value = text.GetString()!;
        return value.Contains('\0') ? null : value;
    }

    private static string ReadText(JsonElement root)
    {
        if (!IsPublicMessage(root) || !root.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Array) return string.Empty;
        return string.Concat(content.EnumerateArray().Select(PublicTextBlock));
    }
}
