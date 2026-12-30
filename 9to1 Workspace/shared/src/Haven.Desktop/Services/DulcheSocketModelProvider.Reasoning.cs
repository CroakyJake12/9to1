using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;

namespace Haven.Desktop.Services;

internal sealed partial class DulcheSocketModelProvider : INamedReasoningProvider
{
    // Dulche already publishes verified model-specific options for the shared
    // Swarm UI. Never infer a protocol from an entry's file name or family.
    private sealed record Controls(string Protocol, IReadOnlyList<string> Levels);

    private async Task<Controls?> ReadControlsAsync(string model, CancellationToken token)
    {
        var descriptor = (await client.GetAsync("swarms", token).ConfigureAwait(false))
            ["reasoning_modes"]?[model] as JsonObject;
        if (descriptor?["modes"] is not JsonArray modes) return null;
        bool Allows(string name) => modes.Any(node => node?.ToString() == name);
        if (!Allows("enabled")) return null;
        switch (descriptor["protocol"]?.ToString())
        {
            case "native_strata" when descriptor["efforts"] is JsonArray efforts:
                var levels = new List<string>();
                if (Allows("disabled")) levels.Add("none");
                foreach (var effort in efforts)
                {
                    if (effort is not JsonValue entry || !entry.TryGetValue<string>(out var level)
                        || string.IsNullOrWhiteSpace(level) || levels.Contains(level, StringComparer.Ordinal))
                        return null;
                    levels.Add(level);
                }
                return efforts.Count == 0 ? null : new("native_strata", levels.AsReadOnly());
            case "gguf_enable_thinking" when Allows("disabled"):
                return new("gguf_enable_thinking", ["disabled", "enabled"]);
            default:
                return null;
        }
    }

    internal async Task<IReadOnlyList<string>?> AdvertisedReasoningAsync(string model, CancellationToken token)
    {
        try { return (await ReadControlsAsync(model, token).ConfigureAwait(false))?.Levels; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or
            JsonException or OperationCanceledException or PlatformNotSupportedException)
        {
            // Older local services may not publish capability metadata.
            return null;
        }
    }

    private async Task<object> BindReasoningAsync(string model, string? id, object payload, CancellationToken token,
        int? outputLimit)
    {
        if (id is null && outputLimit is not > 0) return payload;
        var body = JsonSerializer.SerializeToNode(payload, JsonSerializerOptions.Web)!.AsObject();
        if (outputLimit is > 0) body["max_tokens"] = outputLimit.Value;
        if (id is null) return body;
        var controls = await ReadControlsAsync(model, token).ConfigureAwait(false);
        if (controls is null || !controls.Levels.Contains(id, StringComparer.Ordinal))
            throw new UnsupportedCapabilityException("The original model no longer offers this reasoning option.", id);
        if (controls.Protocol == "native_strata") body["reasoning_effort"] = id;
        else body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = id == "enabled" };
        return body;
    }

    public IAsyncEnumerable<string> StreamChatWithReasoningAsync(OllamaChatRequest request, string reasoningId,
        CancellationToken cancellationToken) =>
        StreamCoreAsync(request, RequireMatchingId(request.ReasoningId, reasoningId), cancellationToken);

    public Task<OllamaToolResponse> ChatWithToolsWithReasoningAsync(OllamaToolRequest request, string reasoningId,
        CancellationToken cancellationToken) =>
        ToolsCoreAsync(request, RequireMatchingId(request.ReasoningId, reasoningId), cancellationToken);

    private static string RequireMatchingId(string? embedded, string selected)
    {
        if (string.IsNullOrWhiteSpace(selected) || embedded is not null && embedded != selected)
            throw new UnsupportedCapabilityException("Choose an available reasoning option.");
        return selected;
    }
}
