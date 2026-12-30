/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/CloudModelProviders.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns ProviderHttp, OpenAiCompatibleModelProviderBase, OpenAiModelProvider, OpenRouterModelProvider, CustomOpenAiCompatibleModelProvider. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// Represents provider http and keeps its related state and behavior together.
/// </summary>
internal static class ProviderHttp
{
    /// <summary>
    /// Stores json locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static bool CanReportUpdates(OllamaToolRequest request) =>
        request.AllowAssistantUpdates && request.ExecutionContext is null && request.Tools.Count > 0;

    internal static bool MatchesProbe(JsonElement root, string nonce)
    {
        static string? Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1) return false;
        var choice = choices[0];
        if (!IsPublicTextChannel(root, "assistant") || !IsPublicTextChannel(choice, "assistant") ||
            Text(choice, "finish_reason") != "tool_calls" || !choice.TryGetProperty("message", out var message) ||
            !IsPublicTextChannel(message, "assistant") || !message.TryGetProperty("tool_calls", out var calls) ||
            calls.ValueKind != JsonValueKind.Array || calls.GetArrayLength() != 1) return false;
        var call = calls[0];
        // The live OpenAI-compatible reader requires an identified function
        // call. A marker alone cannot correlate a result with this request.
        if (Text(call, "type") is { } kind && kind != "function" || Text(call, "id") is not { Length: > 0 and <= 512 } id || id.Trim() != id || id.Any(char.IsControl) ||
            !call.TryGetProperty("function", out var function) || Text(function, "name") != "echo_probe" ||
            Text(function, "arguments") is not { } arguments) return false;
        try
        {
            using var parsed = JsonDocument.Parse(arguments); var args = parsed.RootElement;
            return args.ValueKind == JsonValueKind.Object && args.EnumerateObject().Count() == 1 && Text(args, "marker") == nonce;
        }
        catch (JsonException) { return false; }
    }

    internal static string? ToolSystemPrompt(OllamaToolRequest request) =>
        CanReportUpdates(request) ? NativeClock.BeforeSnapshot(request.SystemPrompt, ChatAssistantUpdates.Instruction) : request.SystemPrompt;

    internal static bool HasPublicText(OllamaToolRequest request, JsonElement message, int callCount) =>
        CanReportUpdates(request) && callCount > 0 && message.ValueKind == JsonValueKind.Object &&
        message.TryGetProperty("role", out var role) && role.ValueKind == JsonValueKind.String &&
        role.ValueEquals("assistant") && message.TryGetProperty("content", out var content) &&
        content.ValueKind == JsonValueKind.String &&
        message.EnumerateObject().Count(field => field.NameEquals("role") || field.NameEquals("content") ||
            field.NameEquals("tool_calls")) == 3;

    // Filter the provider's structured display channel only. A separate
    // reasoning field is never text, even when the same message has an answer.
    internal static bool IsPublicTextChannel(JsonElement node, string role, bool part = false, bool requireType = false)
    {
        if (node.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in node.EnumerateObject())
        {
            var key = field.Name.Trim().Replace("_", "").Replace("-", "").ToLowerInvariant();
            if (!seen.Add(key)) return false;
            // A misspelt discriminator must not opt an otherwise untyped
            // block into the public channel.
            if ((key is "type" or "role" or "channel" or "visibility") && !field.NameEquals(key)) return false;
            var value = field.Value;
            switch (key)
            {
                case "role":
                    if (value.ValueKind != JsonValueKind.String || !value.ValueEquals(role)) return false;
                    break;
                case "channel":
                case "visibility":
                    if (value.ValueKind != JsonValueKind.String || value.GetString() is not ("final" or "public")) return false;
                    break;
                case "type":
                    if (value.ValueKind != JsonValueKind.String ||
                        value.GetString() is not ("text" or "output_text") && (part || !value.ValueEquals("message"))) return false;
                    break;
                case "reasoningcontent" or "reasoning" or "thinking" when !part &&
                    value.ValueKind is JsonValueKind.String or JsonValueKind.Null:
                    // Some chat-completion messages carry this separate sibling.
                    break;
                case "thought": case "isthought": case "thinking": case "isthinking":
                case "reasoningcontent": case "reasoning": case "isreasoning": case "analysis": case "isanalysis":
                case "hidden": case "ishidden": case "private": case "isprivate":
                case "internal": case "isinternal": case "redacted": case "isredacted":
                    if (value.ValueKind != JsonValueKind.False) return false;
                    break;
                case "public": case "ispublic": case "visible": case "isvisible":
                    if (value.ValueKind != JsonValueKind.True) return false;
                    break;
                case "functioncall": case "functionresponse": case "toolcalls": case "toolresult":
                case "inlinedata": case "filedata": case "executablecode": case "codeexecutionresult":
                    if (part) return false;
                    break;
            }
        }
        return !requireType || seen.Contains("type");
    }

    /// <summary>
    /// Performs require enabled asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public static async Task<ProviderConfiguration> RequireEnabledAsync(
        IProviderConfigurationStore configurations,
        string providerId,
        string defaultEndpoint,
        CancellationToken cancellationToken)
    {
        var configuration = await configurations.GetAsync(providerId, cancellationToken).ConfigureAwait(false)
                            ?? throw new InvalidOperationException($"Provider '{providerId}' is not configured.");
        if (!configuration.IsEnabled) throw new InvalidOperationException($"{configuration.DisplayName} is disabled in 9to1 settings.");
        var endpoint = string.IsNullOrWhiteSpace(configuration.Endpoint) ? defaultEndpoint : configuration.Endpoint;
        if (string.IsNullOrWhiteSpace(endpoint)) throw new InvalidOperationException($"{configuration.DisplayName} requires an endpoint.");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri) || endpointUri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"{configuration.DisplayName} requires an absolute HTTP or HTTPS endpoint.");
        if (endpointUri.Scheme == "http" && !endpointUri.IsLoopback)
            throw new InvalidOperationException($"{configuration.DisplayName} must use HTTPS for a non-loopback endpoint.");
        if (!endpoint.EndsWith("/", StringComparison.Ordinal)) endpoint += "/";
        return configuration with { Endpoint = endpoint };
    }

    /// <summary>
    /// Creates client with the invariants required by its callers.
    /// </summary>
    public static HttpClient CreateClient(IHttpClientFactory factory, string name, ProviderConfiguration configuration)
    {
        var client = factory.CreateClient(name);
        client.BaseAddress = new Uri(configuration.Endpoint, UriKind.Absolute);
        client.Timeout = ProviderStreamDeadline.Response;
        return client;
    }

    /// <summary>
    /// Performs require secret asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public static async Task<string> RequireSecretAsync(IProviderSecretStore secrets, string providerId, CancellationToken cancellationToken) =>
        await secrets.GetAsync(providerId, "api-key", cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException($"No API key is stored for {providerId}.");

    /// <summary>
    /// Performs ensure success asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public static async Task EnsureSuccessAsync(HttpResponseMessage response, string providerName,
        CancellationToken cancellationToken, Action<string>? observeLimit = null)
    {
        if (response.IsSuccessStatusCode) return;
        var detail = await ProviderStreamDeadline.ReadErrorAsync(response.Content, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.RequestEntityTooLarge or System.Net.HttpStatusCode.UnprocessableEntity)
            observeLimit?.Invoke(detail);
        detail = SafeError(detail);
        throw new HttpRequestException($"{providerName} returned {(int)response.StatusCode}: {detail}", null, response.StatusCode);
    }

    internal static string SafeError(string body)
    {
        if (body.Contains("reasoning", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("thinking", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("thought", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("<think", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("<analysis", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("<reason", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("<|channel|>", StringComparison.OrdinalIgnoreCase))
            return "The provider declined the model request.";
        return SensitiveTextRedactor.Redact(body, 1600);
    }

    /// <summary>
    /// Performs the convert tool schema step owned by this component.
    /// </summary>
    public static object ConvertToolSchema(OllamaToolDefinition tool) => tool.InputSchema is { } raw
        ? raw
        : new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = tool.Properties,
            ["required"] = tool.Required
        };

    /// <summary>
    /// Performs the default capabilities step owned by this component.
    /// </summary>
    public static IReadOnlySet<ToolCapability> DefaultCapabilities() => new HashSet<ToolCapability>
    {
        ToolCapability.Text,
        ToolCapability.Streaming,
        ToolCapability.StructuredOutput,
        ToolCapability.UsageReporting
    };
}

/// <summary>
/// Represents open ai compatible model provider base and keeps its related state and behavior together.
/// </summary>
public abstract class OpenAiCompatibleModelProviderBase(
    IHttpClientFactory httpClients,
    IProviderConfigurationStore configurations,
    IProviderSecretStore secrets,
    ProviderUsageCaptureBuffer usageCapture, DulcheCapabilityResolver? resolver = null) : IModelProvider
{
    /// <summary>
    /// Gets or updates default endpoint, the bindable or domain state represented by this property.
    /// </summary>
    protected abstract string DefaultEndpoint { get; }
    protected virtual bool RequiresApiKey => true;
    protected virtual void ValidateConfiguration(ProviderConfiguration configuration) { }
    protected IProviderConfigurationStore ConfigurationStore => configurations;
    protected DulcheCapabilityResolver CapabilityResolver { get; } = resolver ?? new();
    private readonly ProviderToolTurnState<string> _toolContinuations = new();

    private async Task EnsureModelResponseAsync(HttpClient client, HttpResponseMessage response, string model, CancellationToken token)
    {
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, token,
            detail => CapabilityResolver.ObserveLimit(Id, client.BaseAddress!.AbsoluteUri, model, detail)).ConfigureAwait(false);
    }

    protected Task<ProviderConfiguration?> ReadConfigurationAsync(CancellationToken token) => configurations.GetAsync(Id, token);
    /// <summary>
    /// Reports whether open router applies to the current state.
    /// </summary>
    protected virtual bool IsOpenRouter => false;

    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public abstract string Id { get; }
    /// <summary>
    /// Gets or updates display name, the bindable or domain state represented by this property.
    /// </summary>
    public abstract string DisplayName { get; }
    /// <summary>
    /// Gets or updates kind, the bindable or domain state represented by this property.
    /// </summary>
    public abstract ModelProviderKind Kind { get; }
    /// <summary>
    /// Reports whether local applies to the current state.
    /// </summary>
    public virtual bool IsLocal => false;
    /// <summary>
    /// Reports whether manage models applies to the current state.
    /// </summary>
    public bool CanManageModels => false;

    /// <summary>
    /// Performs check health asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public virtual async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
            using var response = await client.GetAsync("models", cancellationToken).ConfigureAwait(false);
            await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
            return new(Id, true, $"Connected to {DisplayName}.", System.Diagnostics.Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow);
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
    public virtual async Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken)
    {
        ProviderConfiguration configuration;
        try { configuration = await ProviderHttp.RequireEnabledAsync(configurations, Id, DefaultEndpoint, cancellationToken).ConfigureAwait(false); }
        catch (InvalidOperationException) { return []; }
        using var client = await CreateClientAsync(configuration, cancellationToken).ConfigureAwait(false);
        var target = await ReadProbeTargetAsync(configuration, client, cancellationToken).ConfigureAwait(false);
        var choices = await CapabilityResolver.ReadPreferencesAsync(cancellationToken).ConfigureAwait(false);
        // Some compatible providers offer chat completions with no listing API.
        // An explicitly supplied ID remains the wire identity. The title is presentation only.
        if (!IsLocal && configuration.Metadata.TryGetValue("specifiedModel", out var specified) &&
            !string.IsNullOrWhiteSpace(specified) && specified.Length <= 256 && !specified.Any(char.IsControl))
        {
            var title = configuration.Metadata.TryGetValue("specifiedTitle", out var label) &&
                !string.IsNullOrWhiteSpace(label) ? label : specified;
            var reported = await ReadConfiguredModelAsync(client, configuration, specified, cancellationToken).ConfigureAwait(false);
            var descriptor = await ResolveReportAsync(client, configuration, specified, reported, true, choices, target, cancellationToken)
                .ConfigureAwait(false);
            var capacity = descriptor.ReportedContextWindow;
            // The Add model form supplies an initial budget, not a provider capability.
            if (int.TryParse(configuration.Metadata.GetValueOrDefault("contextBudget"), out var budget) && budget > 0)
                descriptor = descriptor with
                {
                    InitialCloudBudget = descriptor.Evidence?.Context == ModelEvidenceSource.Estimated
                        ? budget : Math.Min(budget, capacity ?? int.MaxValue)
                };
            return [new ProviderModelDescriptor(Id, false, descriptor, capacity, title)];
        }
        using var response = await client.GetAsync("models", cancellationToken).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var result = new List<ProviderModelDescriptor>();
        foreach (var (name, report) in ReadModelReports(document.RootElement))
        {
            var descriptor = await ResolveReportAsync(client, configuration, name, report, false, choices, target, cancellationToken)
                .ConfigureAwait(false);
            result.Add(new ProviderModelDescriptor(Id, false, descriptor, descriptor.ReportedContextWindow, name));
        }
        return result;
    }

    /// <summary>
    /// Performs stream chat asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        request.GenerationRate?.Start();
        var configuration = await ProviderHttp.RequireEnabledAsync(configurations, Id, DefaultEndpoint, cancellationToken).ConfigureAwait(false);
        using var client = await CreateClientAsync(configuration, cancellationToken).ConfigureAwait(false);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(BuildChatPayload(request, true), options: ProviderHttp.Json)
        };
        if (request.Options?.ReviewedDocument is { } documentTurn)
            await documentTurn.AdmitTransportAsync(this, configuration, request, cancellationToken).ConfigureAwait(false);
        else if (request.Options?.RequireReviewedDocument == true)
            throw new UnauthorizedAccessException("Review the document again before sending.");
        using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await EnsureModelResponseAsync(client, response, request.Model, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var channel = new PublicAssistantChannel();
        var activity = new ProviderStreamDeadline.Progress();
        while (await ProviderStreamDeadline.ReadDataLineAsync(reader, cancellationToken, activity).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            var payload = line[5..].Trim();
            if (payload == "[DONE]") yield break;
            if (payload.Length == 0) continue;
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { AllowDuplicateProperties = false });
            CapabilityResolver.DemandModelFrame(document.RootElement, Id, client.BaseAddress!.AbsoluteUri, request.Model);
            CaptureUsage(document.RootElement, request.Model, request.GenerationRate);
            activity.ObserveOpenAi(document.RootElement);
            var text = channel.ReadDelta(document.RootElement, request.GenerationRate);
            if (activity.TakeFirstGeneration() || text.Length > 0) yield return text;
        }
        throw new EndOfStreamException("The model stream ended before the completion marker.");
    }

    /// <summary>
    /// Performs complete asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken)
    {
        if (request.Options is { RequireReviewedDocument: true } or { ReviewedDocument: not null })
            throw new UnauthorizedAccessException("A document approval is for one streamed answer only.");
        request.GenerationRate?.Start();
        using var client = await CreateClientAsync(cancellationToken).ConfigureAwait(false);
        using var response = await client.PostAsJsonAsync("chat/completions", BuildChatPayload(request, false), ProviderHttp.Json, cancellationToken).ConfigureAwait(false);
        await EnsureModelResponseAsync(client, response, request.Model, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        CapabilityResolver.DemandModelFrame(document.RootElement, Id, client.BaseAddress!.AbsoluteUri, request.Model);
        CaptureUsage(document.RootElement, request.Model, request.GenerationRate);
        return PublicAssistantChannel.ReadMessage(document.RootElement, generation: request.GenerationRate);
    }

    /// <summary>
    /// Performs chat with tools asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken)
    {
        if (request.Options is { RequireReviewedDocument: true } or { ReviewedDocument: not null })
            throw new UnauthorizedAccessException("A document approval is for one streamed answer only.");
        request.GenerationRate?.Start();
        var configuration = await ProviderHttp.RequireEnabledAsync(configurations, Id, DefaultEndpoint, cancellationToken).ConfigureAwait(false);
        using var client = await CreateClientAsync(configuration, cancellationToken).ConfigureAwait(false);
        var payload = BuildToolPayload(request);
        var deepSeek = !IsLocal && (request.Model.StartsWith("deepseek/", StringComparison.OrdinalIgnoreCase) ||
            request.Model.StartsWith("deepseek-", StringComparison.OrdinalIgnoreCase));
        if (request.Messages.Any(turn => turn.ProviderTurnKey is not null))
        {
            if (!deepSeek || payload is not Dictionary<string, object?> body)
                throw new InvalidOperationException("The original tool continuation belongs to another model.");
            body["messages"] = BuildToolMessages(request.Messages, ProviderHttp.ToolSystemPrompt(request),
                turn => _toolContinuations.Read(configuration, request.Model, turn));
        }
        using var response = await client.PostAsJsonAsync("chat/completions", payload, ProviderHttp.Json, cancellationToken).ConfigureAwait(false);
        await EnsureModelResponseAsync(client, response, request.Model, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        CapabilityResolver.DemandModelFrame(document.RootElement, Id, client.BaseAddress!.AbsoluteUri, request.Model);
        CaptureUsage(document.RootElement, request.Model, request.GenerationRate);
        var choices = document.RootElement.GetProperty("choices");
        if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1)
            throw new InvalidDataException("The selected provider did not return a single tool response.");
        var choice = choices[0];
        var message = choice.GetProperty("message");
        var calls = new List<OllamaToolCall>();
        if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind != JsonValueKind.Null)
        {
            if (toolCalls.ValueKind != JsonValueKind.Array || !ProviderHttp.IsPublicTextChannel(document.RootElement, "assistant") ||
                !ProviderHttp.IsPublicTextChannel(choice, "assistant") || !ProviderHttp.IsPublicTextChannel(message, "assistant") ||
                toolCalls.GetArrayLength() > 0 && choice.TryGetProperty("finish_reason", out var finish) &&
                    (finish.ValueKind != JsonValueKind.String || finish.GetString() is not ("tool_calls" or "stop")))
                throw new InvalidDataException("The provider returned an incomplete or private tool batch.");
            foreach (var item in toolCalls.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || item.TryGetProperty("type", out var type) && (type.ValueKind != JsonValueKind.String || !type.ValueEquals("function"))
                    || !item.TryGetProperty("function", out var function)
                    || function.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException($"{DisplayName} returned a malformed function tool call.");
                }

                var callId = item.TryGetProperty("id", out var idElement)
                    && idElement.ValueKind == JsonValueKind.String
                    ? idElement.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(callId))
                    throw new InvalidDataException($"{DisplayName} returned a function tool call without an identifier.");

                var name = function.TryGetProperty("name", out var nameElement)
                    && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(name))
                    throw new InvalidDataException($"{DisplayName} returned a function tool call without a name.");

                calls.Add(new OllamaToolCall(name, ParseToolArguments(function, name), callId));
            }
        }
        var answer = PublicAssistantChannel.ReadMessage(document.RootElement, calls.Count > 0, request.GenerationRate);
        // In DeepSeek tool mode a live follow-up may require the original
        // provider-only field. Retain it solely behind an opaque per-turn key.
        object? continuation = null;
        if (deepSeek && calls.Count > 0 && message.TryGetProperty("reasoning_content", out var state) &&
            state.ValueKind == JsonValueKind.String && state.GetString() is { } content)
        {
            if (content.Length > 1_048_576) throw new InvalidDataException("The provider continuation is too large.");
            continuation = _toolContinuations.Keep(configuration, request.Model, calls, content);
        }
        return new(answer, calls)
        {
            ProviderTurnKey = continuation,
            HasPublicAssistantText = answer.Length > 0 && ProviderHttp.HasPublicText(request, message, calls.Count) &&
                document.RootElement.GetProperty("choices").GetArrayLength() == 1
        };
    }

    /// <summary>
    /// Performs the parse tool arguments step owned by this component.
    /// </summary>
    private IReadOnlyDictionary<string, JsonElement> ParseToolArguments(JsonElement function, string toolName)
    {
        if (!function.TryGetProperty("arguments", out var argumentsElement))
            return new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var raw = argumentsElement.ValueKind switch
            {
                JsonValueKind.String => argumentsElement.GetString(),
                JsonValueKind.Object => argumentsElement.GetRawText(),
                _ => throw new InvalidDataException(
                    $"{DisplayName} returned non-object arguments for tool '{toolName}'.")
            };
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidDataException(
                    $"{DisplayName} returned empty arguments for tool '{toolName}'.");

            using var parsed = JsonDocument.Parse(raw);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(
                    $"{DisplayName} returned non-object arguments for tool '{toolName}'.");

            var arguments = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in parsed.RootElement.EnumerateObject())
            {
                if (!arguments.TryAdd(property.Name, property.Value.Clone()))
                    throw new InvalidDataException(
                        $"{DisplayName} returned duplicate argument '{property.Name}' for tool '{toolName}'.");
            }
            return arguments;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"{DisplayName} returned malformed JSON arguments for tool '{toolName}'.",
                ex);
        }
    }

    /// <summary>
    /// Creates client async with the invariants required by its callers.
    /// </summary>
    protected async Task<HttpClient> CreateClientAsync(CancellationToken cancellationToken) =>
        await CreateClientAsync(await ProviderHttp.RequireEnabledAsync(configurations, Id, DefaultEndpoint, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Creates client async with the invariants required by its callers.
    /// </summary>
    protected async Task<HttpClient> CreateClientAsync(ProviderConfiguration configuration, CancellationToken cancellationToken)
    {
        ValidateConfiguration(configuration);
        var client = ProviderHttp.CreateClient(httpClients, "Haven.ModelProvider." + Id, configuration);
        ProviderStreamDeadline.LimitModelBuffer(client);
        if (RequiresApiKey)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await ProviderHttp.RequireSecretAsync(secrets, Id, cancellationToken).ConfigureAwait(false));
        if (IsLocal) client.Timeout = TimeSpan.FromMinutes(2);
        if (!IsLocal && configuration.Metadata.TryGetValue("organization", out var organization) && organization.Length > 0)
            client.DefaultRequestHeaders.TryAddWithoutValidation("OpenAI-Organization", organization);
        if (!IsLocal && configuration.Metadata.TryGetValue("project", out var project) && project.Length > 0)
            client.DefaultRequestHeaders.TryAddWithoutValidation("OpenAI-Project", project);
        if (IsOpenRouter)
        {
            if (configuration.Metadata.TryGetValue("referer", out var referer) && referer.Length > 0)
                client.DefaultRequestHeaders.TryAddWithoutValidation("HTTP-Referer", referer);
            if (configuration.Metadata.TryGetValue("title", out var title) && title.Length > 0)
                client.DefaultRequestHeaders.TryAddWithoutValidation("X-Title", title);
        }
        return client;
    }

    /// <summary>
    /// Builds chat payload from the currently available inputs.
    /// </summary>
    protected virtual object BuildChatPayload(OllamaChatRequest request, bool stream)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model,
            ["messages"] = BuildMessages(request.Messages, request.SystemPrompt),
            ["stream"] = stream,
            ["temperature"] = Math.Clamp(request.Options?.Temperature ?? 0.7, 0, 2)
        };
        if (request.Options?.OutputTokenLimit is > 0 and var budget) payload["max_tokens"] = budget;
        if (stream) payload["stream_options"] = new { include_usage = true };
        return payload;
    }

    /// <summary>
    /// Builds tool payload from the currently available inputs.
    /// </summary>
    protected virtual object BuildToolPayload(OllamaToolRequest request)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model,
            ["messages"] = BuildToolMessages(request.Messages, ProviderHttp.ToolSystemPrompt(request)),
            ["tools"] = request.Tools.Select(tool => new
            {
                type = "function",
                function = new { name = tool.Name, description = tool.Description, parameters = ProviderHttp.ConvertToolSchema(tool) }
            }),
            ["tool_choice"] = "auto",
            ["stream"] = false,
            ["temperature"] = Math.Clamp(request.Options?.Temperature ?? 0.7, 0, 2)
        };
        if (request.Options?.OutputTokenLimit is > 0 and var budget) payload["max_tokens"] = budget;
        return payload;
    }

    /// <summary>
    /// Performs the capture usage step owned by this component.
    /// </summary>
    private void CaptureUsage(JsonElement root, string model, ChatGenerationRate? generation)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return;
        var input = ReadInt64(usage, "prompt_tokens") ?? ReadInt64(usage, "input_tokens");
        var output = ReadInt64(usage, "completion_tokens") ?? ReadInt64(usage, "output_tokens");
        long? cached = null;
        long? reasoning = null;
        if (usage.TryGetProperty("prompt_tokens_details", out var promptDetails) && promptDetails.ValueKind == JsonValueKind.Object)
            cached = ReadInt64(promptDetails, "cached_tokens");
        if (usage.TryGetProperty("completion_tokens_details", out var completionDetails) && completionDetails.ValueKind == JsonValueKind.Object)
            reasoning = ReadInt64(completionDetails, "reasoning_tokens");
        if (input is null && output is null && cached is null && reasoning is null) return;
        generation?.ObserveUsage(input, output);
        generation?.Observe(null, output);
        usageCapture.Set(new ProviderUsageSnapshot(Id, model, input, output, cached, reasoning, UsageMeasurementKind.ProviderConfirmed, DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Performs the read int64 step owned by this component.
    /// </summary>
    private static long? ReadInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : null;

    /// <summary>
    /// Builds messages from the currently available inputs.
    /// </summary>
    private static IReadOnlyList<object> BuildMessages(IReadOnlyList<OllamaMessage> messages, string? systemPrompt)
    {
        var result = new List<object>();
        if (!string.IsNullOrWhiteSpace(systemPrompt)) result.Add(new { role = "system", content = systemPrompt });
        foreach (var message in messages)
        {
            if (message.Images is not { Count: > 0 }) { result.Add(new { role = message.Role, content = message.Content }); continue; }
            var content = new List<object> { new { type = "text", text = message.Content } };
            content.AddRange(message.Images.Select(image => (object)new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + image } }));
            result.Add(new { role = message.Role, content });
        }
        return result;
    }

    /// <summary>
    /// Builds tool messages from the currently available inputs.
    /// </summary>
    public static IReadOnlyList<object> BuildToolMessages(IReadOnlyList<OllamaToolTurn> messages, string? systemPrompt) =>
        BuildToolMessages(messages, systemPrompt, _ => null);

    private static IReadOnlyList<object> BuildToolMessages(IReadOnlyList<OllamaToolTurn> messages, string? systemPrompt,
        Func<OllamaToolTurn, string?> continuation)
    {
        var result = new List<object>();
        if (!string.IsNullOrWhiteSpace(systemPrompt)) result.Add(new { role = "system", content = systemPrompt });

        foreach (var correlated in ProviderToolTurnCorrelation.Correlate(messages, "call_haven"))
        {
            var message = correlated.Turn;
            if (correlated.Calls.Count > 0)
            {
                var issued = new Dictionary<string, object?>
                {
                    ["role"] = message.Role,
                    ["content"] = message.Content,
                    ["tool_calls"] = correlated.Calls.Select(value => new
                    {
                        id = value.Id,
                        type = "function",
                        function = new
                        {
                            name = value.Call.Name,
                            arguments = JsonSerializer.Serialize(value.Call.Arguments)
                        }
                    })
                };
                if (continuation(message) is { } state) issued["reasoning_content"] = state;
                result.Add(issued);
                continue;
            }

            if (correlated.ResultCallId is not null)
            {
                result.Add(new
                {
                    role = "tool",
                    tool_call_id = correlated.ResultCallId,
                    content = message.Content
                });
                continue;
            }

            if (message.Images is not { Count: > 0 })
            {
                result.Add(new { role = message.Role, content = message.Content });
                continue;
            }

            var content = new List<object> { new { type = "text", text = message.Content } };
            content.AddRange(message.Images.Select(image => (object)new
            {
                type = "image_url",
                image_url = new { url = "data:image/jpeg;base64," + image }
            }));
            result.Add(new { role = message.Role, content });
        }

        return result;
    }

    private readonly object _catalogueGate = new();
    private (string Endpoint, DateTimeOffset Revision, string Id, DateTimeOffset Until, ModelReport Report)? _lastReport;

    // A manually entered ID may work without a listing endpoint. Reuse the
    // existing bounded context lookup. Never infer tools or image input from
    // the provider, a title, the context budget or a neighbouring entry.
    private async Task<ModelReport> ReadConfiguredModelAsync(HttpClient client, ProviderConfiguration cfg, string id,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_catalogueGate)
            if (_lastReport is { } previous && previous.Endpoint == cfg.Endpoint && previous.Id == id &&
                previous.Revision == cfg.UpdatedAt && previous.Until > DateTimeOffset.UtcNow)
                return previous.Report;
        ModelReport report = default;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var response = await client.GetAsync("models", timeout.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                using var data = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false));
                report = ReadModelReports(data.RootElement, id).GetValueOrDefault(id);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException) { }
        token.ThrowIfCancellationRequested();
        lock (_catalogueGate)
            _lastReport = (cfg.Endpoint, cfg.UpdatedAt, id, DateTimeOffset.UtcNow.AddMinutes(report.Capacity.HasValue ? 15 : 1), report);
        return report;
    }

    // Common model envelopes carry limits at the root, in the provider
    // record, or in a nested limits/config object. Never use output limits
    // as input capacity or copy a neighbouring catalogue entry.
    private static readonly string[] ContextKeys =
    [
        "context_length", "context_window", "context_window_size", "max_context_length",
        "max_model_len", "contextLength", "contextWindow", "max_position_embeddings", "max_input_tokens",
        "max_context_tokens", "max_input_length", "inputTokenLimit", "input_token_limit", "maxModelLen", "n_ctx",
        "maxContextLength", "maxInputTokens", "max_sequence_length"
    ];

    private static int? ReadCapacity(JsonElement row)
    {
        static int? Capacity(JsonElement obj)
        {
            if (obj.ValueKind != JsonValueKind.Object) return null;
            foreach (var key in ContextKeys)
                if (obj.TryGetProperty(key, out var field) && DulcheCapabilityResolver.Positive(field) is { } capacity)
                    return capacity;
            return null;
        }
        if (Capacity(row) is { } direct) return direct;
        if (row.ValueKind == JsonValueKind.Object)
            foreach (var container in new[] { "top_provider", "meta", "metadata", "limits", "capabilities", "config", "architecture" })
                if (row.TryGetProperty(container, out var nested) && Capacity(nested) is { } capacity)
                    return capacity;
        return null;
    }

    // These facts describe the request format. Every proposed action still
    // goes through model, role, Space, Home and per-invocation permission checks.
    // The explicit full check verifies an identified model call independently of schema acceptance.
    public async Task<bool> CheckModelToolsAsync(string model, string profile, string endpoint, DateTimeOffset revision,
        CancellationToken token)
    {
        if (IsLocal || Id is not ("openai-compatible" or "openai" or "openrouter") ||
            string.IsNullOrWhiteSpace(model) || model.Length > 256 || model.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(profile) || configurations is not ProviderConfigurationStore store)
            throw new InvalidOperationException("Tool verification is unavailable.");
        var original = await store.ReadSnapshotAsync(Id, token).ConfigureAwait(false);
        if (original.Configuration is not { IsEnabled: true, IsLocal: false, PendingCredential: null } row ||
            row.UpdatedAt != revision || row.Endpoint != endpoint ||
            row.Metadata.GetValueOrDefault("connectedProfile") != profile ||
            row.Metadata.TryGetValue("specifiedModel", out var specified) && specified != model)
            throw new ProviderConfigurationConflictException();
        using var client = await CreateClientAsync(row, token).ConfigureAwait(false);
        var nonce = Guid.NewGuid().ToString("N");
        var payload = new
        {
            model,
            messages = new[] { new { role = "user", content = "Call echo_probe once with marker equal to " + nonce + ". Return only the tool call." } },
            tools = new[] { new { type = "function", function = new { name = "echo_probe", description = "Verify tool protocol without running any action.",
                parameters = new { type = "object", properties = new { marker = new { type = "string" } }, required = new[] { "marker" } } } } },
            tool_choice = "auto", max_tokens = 128, stream = false
        };
        using var response = await client.PostAsJsonAsync("chat/completions", payload, ProviderHttp.Json, token).ConfigureAwait(false);
        await ProviderHttp.EnsureSuccessAsync(response, DisplayName, token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = document.RootElement;
        var verified = ProviderHttp.MatchesProbe(root, nonce) &&
            (!root.TryGetProperty("model", out var actual) || actual.ValueKind == JsonValueKind.String && actual.ValueEquals(model));
        await store.RecordToolCheckAsync(original, model, null, verified, token).ConfigureAwait(false);
        return verified;
    }

    protected readonly record struct ModelReport(int? Capacity, bool? Tools, bool? Vision);

    private sealed record ProbeTarget(SelectedCloudModel Selection, ProviderConfigurationRevision Connection);

    // Read once before listing. No catalogue row, display title or suggested
    // fallback can make itself the target of a credentialed probe.
    private async Task<ProbeTarget?> ReadProbeTargetAsync(ProviderConfiguration row, HttpClient client, CancellationToken token)
    {
        if (IsLocal || Id is not ("openai" or "openrouter" or "openai-compatible") ||
            row is not { IsEnabled: true, IsLocal: false, PendingCredential: null } || row.Id != Id ||
            row.Kind != Kind || row.Endpoint != client.BaseAddress?.AbsoluteUri ||
            configurations is not IProviderConfigurationMutations store ||
            !row.Metadata.TryGetValue("connectedProfile", out var profile) || string.IsNullOrWhiteSpace(profile))
            return null;
        var selected = await CapabilityResolver.SelectedCloudAsync(token).ConfigureAwait(false);
        if (selected is null || selected.ProviderId != Id || selected.Actor.ProfileId != profile ||
            row.Metadata.TryGetValue("specifiedModel", out var pinned) && pinned != selected.ModelId)
            return null;
        var current = await store.ReadSnapshotAsync(Id, token).ConfigureAwait(false);
        if (current.ProviderId != Id || current.Configuration is not
                { IsEnabled: true, IsLocal: false, PendingCredential: null } saved ||
            saved.Id != Id || saved.Kind != Kind || saved.Endpoint != row.Endpoint || saved.UpdatedAt != row.UpdatedAt ||
            saved.Metadata.GetValueOrDefault("connectedProfile") != profile ||
            saved.Metadata.GetValueOrDefault("specifiedModel") != row.Metadata.GetValueOrDefault("specifiedModel"))
            return null;
        return new(selected, current.Revision);
    }

    private async Task<bool?> ProbeSelectedAsync(ProbeTarget expected, HttpClient client, ProviderConfiguration row,
        CancellationToken token)
    {
        // The per-route cache gate may have waited for another read. Recheck
        // actor, privacy mode, selection and the exact store revision inside it.
        if (await ReadProbeTargetAsync(row, client, token).ConfigureAwait(false) != expected) return null;
        var result = await CapabilityResolver.ProbeAsync(client, Id, expected.Selection.ModelId, token).ConfigureAwait(false);
        return await ReadProbeTargetAsync(row, client, token).ConfigureAwait(false) == expected ? result : null;
    }

    private Task<ModelDescriptor> ResolveReportAsync(HttpClient client, ProviderConfiguration row, string model,
        ModelReport report, bool configured,
        IReadOnlyDictionary<string, ModelCapabilityPreference> choices, ProbeTarget? target, CancellationToken token)
    {
        if (!configured && model.Contains("embed", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(new ModelDescriptor(model, 0, DisplayName, "", "",
                new HashSet<ToolCapability> { ToolCapability.Embeddings }, DateTimeOffset.UtcNow));
        var caps = configured ? new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Streaming }
            : new HashSet<ToolCapability>(ProviderHttp.DefaultCapabilities());
        var descriptor = new ModelDescriptor(model, 0, DisplayName, "", "", caps, DateTimeOffset.UtcNow);
        var selected = target?.Selection.ModelId == model ? target : null;
        return CapabilityResolver.ResolveAsync(Id, client.BaseAddress!.AbsoluteUri, descriptor,
            new(report.Capacity, report.Tools, report.Vision), IsLocal,
            selected is not null ? ct => ProbeSelectedAsync(selected, client, row, ct) : null,
            token, ProviderConfigurationStore.HasToolCheck(row, model), choices, probeRevision: selected?.Connection);
    }

    private static Dictionary<string, ModelReport> ReadModelReports(JsonElement root, string? exactId = null)
    {
        var reports = new Dictionary<string, ModelReport>(StringComparer.Ordinal);
        var data = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (!root.TryGetProperty("data", out data) && !root.TryGetProperty("models", out data))
                return reports;
            if (root.EnumerateObject().Count(p => p.Name is "data" or "models") != 1) return reports;
        }
        if (data.ValueKind != JsonValueKind.Array) return reports;
        foreach (var row in data.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object ||
                !row.TryGetProperty("id", out var key) && !row.TryGetProperty("name", out key) && !row.TryGetProperty("model", out key) ||
                key.ValueKind != JsonValueKind.String || key.GetString() is not { } id ||
                string.IsNullOrWhiteSpace(id) || id.Length > 1024 || id.Any(char.IsControl) || exactId is not null && id != exactId)
                continue;
            // Duplicate identities cannot identify a unique capability owner.
            if (!reports.TryAdd(id, ReadReport(row))) reports[id] = new(null, false, false);
        }
        return reports;
    }

    protected static ModelReport ReadReport(JsonElement row)
    {
        bool? tools = null, vision = null;
        // A negative or malformed explicit declaration always wins. A
        // tool_choice flag alone does not establish the tools request format.
        static void Observe(ref bool? prior, bool supported) => prior = prior != false && supported;
        static bool Lists(JsonElement list, string name) =>
            list.ValueKind == JsonValueKind.Array && list.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) &&
            list.EnumerateArray().Any(item => item.GetString()?.Trim().Replace('-', '_').ToLowerInvariant() switch
            {
                "tool_calls" or "tool_calling" or "function_calling" or "function_calls" when name == "tools" => true,
                "image" or "images" when name == "vision" => true,
                var value => value == name
            });

        static bool Flag(JsonElement field) => field.ValueKind == JsonValueKind.True ||
            field.ValueKind == JsonValueKind.String && bool.TryParse(field.GetString(), out var supported) && supported;

        void ReadFields(JsonElement fields)
        {
            foreach (var property in fields.EnumerateObject())
            {
                var value = property.Value;
                switch (property.Name)
                {
                    case "supported_parameters": case "supportedParameters":
                        if (value.ValueKind == JsonValueKind.Object)
                        {
                            if (value.TryGetProperty("tools", out var declared)) Observe(ref tools, Flag(declared));
                        }
                        else if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 0)
                            Observe(ref tools, Lists(value, "tools"));
                        break;
                    case "tools": case "supports_tools": case "supports_tool_calls":
                    case "tool_calling": case "supports_tool_calling": case "function_calling": case "supports_function_calling":
                    case "supportsTools": case "supportsToolCalls": case "supportsFunctionCalling":
                        Observe(ref tools, Flag(value)); break;
                    case "input_modalities": case "inputModalities": Observe(ref vision, Lists(value, "vision")); break;
                    case "vision": case "supports_vision": case "supportsVision": Observe(ref vision, Flag(value)); break;
                }
            }
        }

        ReadFields(row);
        foreach (var identity in new[] { "id", "name", "model" })
            if (row.EnumerateObject().Count(item => item.NameEquals(identity)) > 1) return new(null, false, false);
        foreach (var field in row.EnumerateObject())
        {
            if (field.NameEquals("capabilities"))
            {
                if (field.Value.ValueKind == JsonValueKind.Object) ReadFields(field.Value);
                else if (field.Value.ValueKind != JsonValueKind.Array || field.Value.GetArrayLength() > 0)
                {
                    Observe(ref tools, Lists(field.Value, "tools"));
                    Observe(ref vision, Lists(field.Value, "vision"));
                }
            }
            if (field.Value.ValueKind != JsonValueKind.Object) continue;
            if (field.Name is "architecture" or "top_provider" or "meta" or "metadata" or "limits" or "config")
                ReadFields(field.Value);
            if (!field.NameEquals("architecture")) continue;
            foreach (var item in field.Value.EnumerateObject())
            {
                if (item.NameEquals("modality"))
                {
                    var modality = item.Value.ValueKind == JsonValueKind.String ? item.Value.GetString() : null;
                    // Only the input side can establish image comprehension.
                    Observe(ref vision, modality?.Split("->", 2)[0]
                        .Split('+', StringSplitOptions.TrimEntries).Contains("image", StringComparer.Ordinal) == true);
                }
            }
        }
        return new(ReadCapacity(row), tools, vision);
    }
}

/// <summary>
/// Represents open ai model provider and keeps its related state and behavior together.
/// </summary>
public sealed class OpenAiModelProvider(
    IHttpClientFactory clients,
    IProviderConfigurationStore configurations,
    IProviderSecretStore secrets,
    ProviderUsageCaptureBuffer usageCapture, DulcheCapabilityResolver? resolver = null)
    : OpenAiCompatibleModelProviderBase(clients, configurations, secrets, usageCapture, resolver)
{
    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public override string Id => "openai";
    /// <summary>
    /// Gets or updates display name, the bindable or domain state represented by this property.
    /// </summary>
    public override string DisplayName => "OpenAI";
    /// <summary>
    /// Gets or updates kind, the bindable or domain state represented by this property.
    /// </summary>
    public override ModelProviderKind Kind => ModelProviderKind.OpenAI;
    /// <summary>
    /// Gets or updates default endpoint, the bindable or domain state represented by this property.
    /// </summary>
    protected override string DefaultEndpoint => "https://api.openai.com/v1/";
}

/// <summary>
/// Represents open router model provider and keeps its related state and behavior together.
/// </summary>
public sealed class OpenRouterModelProvider(
    IHttpClientFactory clients,
    IProviderConfigurationStore configurations,
    IProviderSecretStore secrets,
    ProviderUsageCaptureBuffer usageCapture, DulcheCapabilityResolver? resolver = null)
    : OpenAiCompatibleModelProviderBase(clients, configurations, secrets, usageCapture, resolver)
{
    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public override string Id => "openrouter";
    /// <summary>
    /// Gets or updates display name, the bindable or domain state represented by this property.
    /// </summary>
    public override string DisplayName => "OpenRouter";
    /// <summary>
    /// Gets or updates kind, the bindable or domain state represented by this property.
    /// </summary>
    public override ModelProviderKind Kind => ModelProviderKind.OpenRouter;
    /// <summary>
    /// Gets or updates default endpoint, the bindable or domain state represented by this property.
    /// </summary>
    protected override string DefaultEndpoint => "https://openrouter.ai/api/v1/";
    /// <summary>
    /// Reports whether open router applies to the current state.
    /// </summary>
    protected override bool IsOpenRouter => true;
}

/// <summary>
/// Represents custom open ai compatible model provider and keeps its related state and behavior together.
/// </summary>
public sealed class CustomOpenAiCompatibleModelProvider(
    IHttpClientFactory clients,
    IProviderConfigurationStore configurations,
    IProviderSecretStore secrets,
    ProviderUsageCaptureBuffer usageCapture, DulcheCapabilityResolver? resolver = null)
    : OpenAiCompatibleModelProviderBase(clients, configurations, secrets, usageCapture, resolver)
{
    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public override string Id => "openai-compatible";
    /// <summary>
    /// Gets or updates display name, the bindable or domain state represented by this property.
    /// </summary>
    public override string DisplayName => "OpenAI-compatible";
    /// <summary>
    /// Gets or updates kind, the bindable or domain state represented by this property.
    /// </summary>
    public override ModelProviderKind Kind => ModelProviderKind.OpenAICompatible;
    /// <summary>
    /// Gets or updates default endpoint, the bindable or domain state represented by this property.
    /// </summary>
    protected override string DefaultEndpoint => string.Empty;
}
