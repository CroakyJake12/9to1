/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/GeminiModelProvider.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns GeminiModelProvider. Read the type and member comments below as a map of each responsibility.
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
/// Represents gemini model provider and keeps its related state and behavior together.
/// </summary>
public sealed class GeminiModelProvider(
    IHttpClientFactory httpClients,
    IProviderConfigurationStore configurations,
    IProviderSecretStore secrets,
    ProviderUsageCaptureBuffer usageCapture, DulcheCapabilityResolver? resolver = null) : IModelProvider
{
    private readonly DulcheCapabilityResolver _capabilities = resolver ?? new();
    private readonly ProviderToolTurnState<string?[]> _signatures = new();
    /// <summary>
    /// Stores default endpoint locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const string DefaultEndpoint = "https://generativelanguage.googleapis.com/v1beta/";

    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public string Id => "gemini";
    /// <summary>
    /// Gets or updates display name, the bindable or domain state represented by this property.
    /// </summary>
    public string DisplayName => "Google Gemini";
    /// <summary>
    /// Gets or updates kind, the bindable or domain state represented by this property.
    /// </summary>
    public ModelProviderKind Kind => ModelProviderKind.Gemini;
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
            using var response = await client.GetAsync("models?pageSize=1", cancellationToken).ConfigureAwait(false);
            await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
            return new(Id, true, "Connected to Google Gemini.", System.Diagnostics.Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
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
        try
        {
            configuration = await ProviderHttp.RequireEnabledAsync(configurations, Id, DefaultEndpoint, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return [];
        }

        using var client = await CreateClientAsync(configuration, cancellationToken).ConfigureAwait(false);
        using var response = await client.GetAsync("models?pageSize=1000", cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (!document.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
            return [];

        var choices = await _capabilities.ReadPreferencesAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<ProviderModelDescriptor>();
        foreach (var item in models.EnumerateArray())
        {
            var resourceName = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(resourceName)) continue;
            var modelName = resourceName.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                ? resourceName["models/".Length..]
                : resourceName;
            var supportsGenerateContent = item.TryGetProperty("supportedGenerationMethods", out var methodsElement)
                && methodsElement.ValueKind == JsonValueKind.Array
                && methodsElement.EnumerateArray().Any(value => string.Equals(value.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase));
            if (!supportsGenerateContent) continue;
            var displayName = item.TryGetProperty("displayName", out var displayElement) ? displayElement.GetString() : modelName;
            var contextWindow = item.TryGetProperty("inputTokenLimit", out var contextElement)
                ? DulcheCapabilityResolver.Positive(contextElement) : null;
            var hints = InferCapabilities(modelName);
            var descriptor = await _capabilities.ResolveAsync(Id, client.BaseAddress!.AbsoluteUri,
                new(modelName, 0, "Google Gemini", "", "", hints, DateTimeOffset.UtcNow),
                new(contextWindow), false, null, cancellationToken, choices: choices,
                estimatedTools: hints.Contains(ToolCapability.Tools) ? true : null,
                estimatedVision: hints.Contains(ToolCapability.Vision) ? true : null).ConfigureAwait(false);
            result.Add(new(Id, false, descriptor, descriptor.ReportedContextWindow, displayName));
        }
        return result;
    }

    /// <summary>
    /// Performs stream chat asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async IAsyncEnumerable<string> StreamChatAsync(
        OllamaChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{GetModelResource(request.Model)}:streamGenerateContent?alt=sse")
        {
            Content = JsonContent.Create(BuildChatPayload(request), options: ProviderHttp.Json)
        };
        using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken,
            detail => _capabilities.ObserveLimit(Id, client.BaseAddress!.AbsoluteUri, request.Model, detail)).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var channel = new PublicAssistantChannel();
        ProviderUsageSnapshot? lastUsage = null;
        var finished = false;
        var activity = new ProviderStreamDeadline.Progress();
        while (await ProviderStreamDeadline.ReadDataLineAsync(reader, cancellationToken, activity).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            var json = line[5..].Trim();
            if (json == "[DONE]") { finished = true; break; }
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            _capabilities.DemandModelFrame(document.RootElement, Id, client.BaseAddress!.AbsoluteUri, request.Model);
            lastUsage = ReadUsage(document.RootElement, request.Model) ?? lastUsage;
            activity.ObserveTokens(lastUsage?.OutputTokens);
            foreach (var part in EnumerateCandidateParts(document.RootElement)) activity.ObserveDelta(part);
            var text = channel.Append(ReadText(document.RootElement));
            if (FinishReason(document.RootElement) is { } reason)
            {
                finished = true;
                channel.ObserveFinish(request.GenerationRate, reason == "STOP");
            }
            if (activity.TakeFirstGeneration() || text.Length > 0) yield return text;
        }
        if (!finished) throw new EndOfStreamException("Gemini disconnected before the response finished.");
        if (lastUsage is not null)
        {
            request.GenerationRate?.ObserveUsage(lastUsage.InputTokens, lastUsage.OutputTokens);
            usageCapture.Set(lastUsage);
        }
    }

    /// <summary>
    /// Performs complete asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken)
    {
        using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
        using var response = await client.PostAsJsonAsync(
            $"{GetModelResource(request.Model)}:generateContent",
            BuildChatPayload(request),
            ProviderHttp.Json,
            cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken,
            detail => _capabilities.ObserveLimit(Id, client.BaseAddress!.AbsoluteUri, request.Model, detail)).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        _capabilities.DemandModelFrame(document.RootElement, Id, client.BaseAddress!.AbsoluteUri, request.Model);
        if (ReadUsage(document.RootElement, request.Model) is { } usage)
        {
            request.GenerationRate?.ObserveUsage(usage.InputTokens, usage.OutputTokens);
            usageCapture.Set(usage);
        }
        return PublicAssistantChannel.Filter(ReadText(document.RootElement), false, request.GenerationRate,
            FinishReason(document.RootElement) == "STOP");
    }

    private static string? FinishReason(JsonElement root) =>
        root.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array &&
        candidates.GetArrayLength() == 1 && candidates[0].ValueKind == JsonValueKind.Object &&
        candidates[0].TryGetProperty("finishReason", out var reason) && reason.ValueKind == JsonValueKind.String
            ? reason.GetString() : null;

    /// <summary>
    /// Performs chat with tools asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken)
    {
        var configuration = await ProviderHttp.RequireEnabledAsync(configurations, Id, DefaultEndpoint, cancellationToken).ConfigureAwait(false);
        using var client = await CreateClientAsync(configuration, cancellationToken).ConfigureAwait(false);
        using var response = await client.PostAsJsonAsync(
            $"{GetModelResource(request.Model)}:generateContent",
            BuildToolPayload(request, configuration),
            ProviderHttp.Json,
            cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken,
            detail => _capabilities.ObserveLimit(Id, client.BaseAddress!.AbsoluteUri, request.Model, detail)).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        _capabilities.DemandModelFrame(document.RootElement, Id, client.BaseAddress!.AbsoluteUri, request.Model);
        if (ReadUsage(document.RootElement, request.Model) is { } usage)
        {
            request.GenerationRate?.ObserveUsage(usage.InputTokens, usage.OutputTokens);
            usageCapture.Set(usage);
        }

        var root = document.RootElement;
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() != 1 || !ProviderHttp.IsPublicTextChannel(root, "model") ||
            !ProviderHttp.IsPublicTextChannel(candidates[0], "model") ||
            !candidates[0].TryGetProperty("content", out var content) || !ProviderHttp.IsPublicTextChannel(content, "model"))
            throw new InvalidDataException("Gemini did not return one public model response.");
        var calls = new List<OllamaToolCall>();
        var signatures = new List<string?>();
        foreach (var part in EnumerateCandidateParts(root))
        {
            if (!part.TryGetProperty("functionCall", out var functionCall)) continue;
            if (!ProviderHttp.IsPublicTextChannel(part, "model") || functionCall.ValueKind != JsonValueKind.Object ||
                candidates[0].TryGetProperty("finishReason", out var reason) && !reason.ValueEquals("STOP"))
                throw new InvalidDataException("Gemini returned a hidden or incomplete function call.");
            string? signature = null;
            if (part.TryGetProperty("thoughtSignature", out var signatureElement))
            {
                if (signatureElement.ValueKind != JsonValueKind.String ||
                    signatureElement.GetString() is not { Length: > 0 and <= 262144 } signed || signed.Any(char.IsControl))
                    throw new InvalidDataException("Gemini returned an invalid function continuation.");
                signature = signed;
            }
            signatures.Add(signature);

            string? callId = null;
            if (functionCall.TryGetProperty("id", out var idElement))
            {
                if (idElement.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(idElement.GetString()))
                    throw new InvalidDataException("Gemini returned a functionCall with an invalid identifier.");
                callId = idElement.GetString();
            }

            var name = functionCall.TryGetProperty("name", out var nameElement)
                && nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException("Gemini returned a functionCall without a name.");

            var arguments = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            if (functionCall.TryGetProperty("args", out var args))
            {
                if (args.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"Gemini returned non-object args for function '{name}'.");
                foreach (var property in args.EnumerateObject())
                {
                    if (!arguments.TryAdd(property.Name, property.Value.Clone()))
                        throw new InvalidDataException(
                            $"Gemini returned duplicate arg '{property.Name}' for function '{name}'.");
                }
            }
            calls.Add(new OllamaToolCall(name, arguments, callId));
        }
        var answer = PublicAssistantChannel.Filter(ReadText(root), calls.Count > 0, request.GenerationRate,
            FinishReason(root) == "STOP");
        return new OllamaToolResponse(answer, calls)
        {
            ProviderTurnKey = calls.Count != 0 && signatures.Any(value => value is not null)
                ? _signatures.Keep(configuration, request.Model, calls, signatures.ToArray()) : null,
            HasPublicAssistantText = answer.Length > 0 && calls.Count > 0 && ProviderHttp.CanReportUpdates(request)
                && document.RootElement.GetProperty("candidates").GetArrayLength() == 1
        };
    }

    /// <summary>
    /// Creates client async with the invariants required by its callers.
    /// </summary>
    private async Task<HttpClient> CreateClientAsync(CancellationToken cancellationToken) =>
        await CreateClientAsync(
            await ProviderHttp.RequireEnabledAsync(configurations, Id, DefaultEndpoint, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Creates client async with the invariants required by its callers.
    /// </summary>
    private async Task<HttpClient> CreateClientAsync(ProviderConfiguration configuration, CancellationToken cancellationToken)
    {
        var client = ProviderHttp.CreateClient(httpClients, "Haven.ModelProvider.gemini", configuration);
        ProviderStreamDeadline.LimitModelBuffer(client);
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "x-goog-api-key",
            await ProviderHttp.RequireSecretAsync(secrets, Id, cancellationToken).ConfigureAwait(false));
        return client;
    }

    /// <summary>
    /// Builds chat payload from the currently available inputs.
    /// </summary>
    private static object BuildChatPayload(OllamaChatRequest request)
    {
        var payload = new Dictionary<string, object>
        {
            ["contents"] = BuildChatContents(request.Messages),
            ["generationConfig"] = new
            {
                temperature = Math.Clamp(request.Options?.Temperature ?? 0.7, 0, 2),
                maxOutputTokens = GenerationOptions.ResolveOutputBudget(request.Options,
                    Math.Clamp(request.Options?.ContextLimit / 4 ?? 4096, 256, 65536))
            }
        };
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
            payload["systemInstruction"] = new { parts = new[] { new { text = request.SystemPrompt } } };
        return payload;
    }

    /// <summary>
    /// Builds tool payload from the currently available inputs.
    /// </summary>
    private object BuildToolPayload(OllamaToolRequest request, ProviderConfiguration configuration)
    {
        var payload = new Dictionary<string, object>
        {
            ["contents"] = BuildToolContents(request.Messages,
                message => _signatures.Read(configuration, request.Model, message)),
            ["generationConfig"] = new
            {
                temperature = Math.Clamp(request.Options?.Temperature ?? 0.7, 0, 2),
                maxOutputTokens = GenerationOptions.ResolveOutputBudget(request.Options,
                    Math.Clamp(request.Options?.ContextLimit / 4 ?? 4096, 256, 65536))
            },
            ["tools"] = new[]
            {
                new
                {
                    functionDeclarations = request.Tools.Select(tool => new
                    {
                        name = tool.Name,
                        description = tool.Description,
                        parameters = ProviderHttp.ConvertToolSchema(tool)
                    })
                }
            }
        };
        if (ProviderHttp.ToolSystemPrompt(request) is { Length: > 0 } instruction)
            payload["systemInstruction"] = new { parts = new[] { new { text = instruction } } };
        return payload;
    }

    /// <summary>
    /// Builds chat contents from the currently available inputs.
    /// </summary>
    private static IReadOnlyList<object> BuildChatContents(IReadOnlyList<OllamaMessage> messages)
    {
        var result = new List<object>();
        foreach (var message in messages)
        {
            var role = MapRole(message.Role);
            if (role is null) continue;
            var parts = new List<object>();
            if (!string.IsNullOrWhiteSpace(message.Content)) parts.Add(new { text = message.Content });
            if (message.Images is { Count: > 0 })
                parts.AddRange(message.Images.Select(image => (object)new { inlineData = new { mimeType = "image/jpeg", data = image } }));
            if (parts.Count > 0) result.Add(new { role, parts });
        }
        return result;
    }

    /// <summary>
    /// Builds tool contents from the currently available inputs.
    /// </summary>
    internal static IReadOnlyList<object> BuildToolContents(IReadOnlyList<OllamaToolTurn> messages) =>
        BuildToolContents(messages, _ => null);

    private static IReadOnlyList<object> BuildToolContents(IReadOnlyList<OllamaToolTurn> messages,
        Func<OllamaToolTurn, string?[]?> continuation)
    {
        var correlated = ProviderToolTurnCorrelation.Correlate(messages, "gemini_haven");
        var suppliedIds = correlated.SelectMany(group => group.Calls).Where(item => item.Call.Id is not null)
            .Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var result = new List<object>(correlated.Count);

        for (var index = 0; index < correlated.Count; index++)
        {
            var current = correlated[index];
            var message = current.Turn;

            if (current.Calls.Count > 0)
            {
                var parts = new List<object>();
                if (!string.IsNullOrWhiteSpace(message.Content))
                    parts.Add(new { text = message.Content });
                var signatures = continuation(message);
                if (signatures is not null && signatures.Length != current.Calls.Count)
                    throw new InvalidDataException("The function continuation count changed.");
                for (var callIndex = 0; callIndex < current.Calls.Count; callIndex++)
                {
                    var value = current.Calls[callIndex];
                    var function = new Dictionary<string, object> { ["name"] = value.Call.Name, ["args"] = value.Call.Arguments };
                    if (value.Call.Id is not null) function["id"] = value.Id;
                    var part = new Dictionary<string, object> { ["functionCall"] = function };
                    // Preserve the opaque signature on the exact part that issued
                    // it. Never combine signed parts or create a substitute ID.
                    if (signatures?[callIndex] is { } signature) part["thoughtSignature"] = signature;
                    parts.Add(part);
                }
                result.Add(new { role = "model", parts });
                continue;
            }

            if (current.ResultCallId is not null)
            {
                var parts = new List<object>();
                while (index < correlated.Count && correlated[index].ResultCallId is not null)
                {
                    var toolResult = correlated[index];
                    var function = new Dictionary<string, object?>
                    {
                        ["name"] = toolResult.Turn.ToolName,
                        ["response"] = ParseToolResponse(toolResult.Turn.Content)
                    };
                    if (toolResult.ResultCallId is { } originalId && suppliedIds.Contains(originalId))
                        function["id"] = toolResult.ResultCallId;
                    parts.Add(new { functionResponse = function });
                    index++;
                }
                index--;
                result.Add(new { role = "user", parts });
                continue;
            }

            var role = MapRole(message.Role);
            if (role is null) continue;
            var normalParts = new List<object>();
            if (!string.IsNullOrWhiteSpace(message.Content))
                normalParts.Add(new { text = message.Content });
            if (message.Images is { Count: > 0 })
            {
                normalParts.AddRange(message.Images.Select(image => (object)new
                {
                    inlineData = new { mimeType = "image/jpeg", data = image }
                }));
            }
            if (normalParts.Count > 0)
                result.Add(new { role, parts = normalParts });
        }

        return result;
    }

    /// <summary>
    /// Performs the parse tool response step owned by this component.
    /// </summary>
    private static object ParseToolResponse(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return new Dictionary<string, object?> { ["result"] = null };
        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return new Dictionary<string, string> { ["result"] = content };
        }
    }

    /// <summary>
    /// Performs the map role step owned by this component.
    /// </summary>
    private static string? MapRole(string role) => role.ToLowerInvariant() switch
    {
        "user" => "user",
        "assistant" => "model",
        "model" => "model",
        _ => null
    };

    /// <summary>
    /// Retrieves model resource for the current operation.
    /// </summary>
    private static string GetModelResource(string model)
    {
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("A Gemini model name is required.", nameof(model));
        var trimmed = model.Trim();
        if (trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed["models/".Length..];
        if (trimmed.Length == 0 || trimmed.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_' or '.')))
            throw new ArgumentException("The Gemini model name contains unsupported characters.", nameof(model));
        return "models/" + trimmed;
    }

    /// <summary>
    /// Performs the infer capabilities step owned by this component.
    /// </summary>
    private static IReadOnlySet<ToolCapability> InferCapabilities(string modelName)
    {
        var capabilities = new HashSet<ToolCapability>
        {
            ToolCapability.Text,
            ToolCapability.Streaming,
            ToolCapability.UsageReporting
        };
        if (modelName.Contains("gemini", StringComparison.OrdinalIgnoreCase))
        {
            capabilities.Add(ToolCapability.Vision);
            capabilities.Add(ToolCapability.Tools);
            capabilities.Add(ToolCapability.StructuredOutput);
        }
        return capabilities;
    }

    /// <summary>
    /// Performs the read usage step owned by this component.
    /// </summary>
    private static ProviderUsageSnapshot? ReadUsage(JsonElement root, string model)
    {
        if (!root.TryGetProperty("usageMetadata", out var usage) || usage.ValueKind != JsonValueKind.Object) return null;
        var input = ReadInt64(usage, "promptTokenCount");
        var output = ReadInt64(usage, "candidatesTokenCount");
        var cached = ReadInt64(usage, "cachedContentTokenCount");
        var reasoning = ReadInt64(usage, "thoughtsTokenCount");
        if (input is null && output is null && cached is null && reasoning is null) return null;
        return new ProviderUsageSnapshot(
            "gemini", model, input, output, cached, reasoning,
            UsageMeasurementKind.ProviderConfirmed, DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Performs the read int64 step owned by this component.
    /// </summary>
    private static long? ReadInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : null;

    /// <summary>
    /// Performs the enumerate candidate parts step owned by this component.
    /// </summary>
    private static IEnumerable<JsonElement> EnumerateCandidateParts(JsonElement root) =>
        ReadCandidateParts(root, publicTextOnly: false);

    private static IEnumerable<JsonElement> ReadCandidateParts(JsonElement root, bool publicTextOnly)
    {
        if (publicTextOnly && !ProviderHttp.IsPublicTextChannel(root, "model")) yield break;
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array) yield break;
        foreach (var candidate in candidates.EnumerateArray())
        {
            if (publicTextOnly && !ProviderHttp.IsPublicTextChannel(candidate, "model")) continue;
            if (!candidate.TryGetProperty("content", out var content) ||
                publicTextOnly && !ProviderHttp.IsPublicTextChannel(content, "model") ||
                !content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array) continue;
            foreach (var part in parts.EnumerateArray())
            {
                if (publicTextOnly && !ProviderHttp.IsPublicTextChannel(part, "model", part: true)) continue;
                yield return part;
            }
        }
    }

    /// <summary>
    /// Performs the read text step owned by this component.
    /// </summary>
    private static string ReadText(JsonElement root) => string.Concat(
        ReadCandidateParts(root, publicTextOnly: true)
            .Where(part => part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
            .Select(part => part.GetProperty("text").GetString()));
}
