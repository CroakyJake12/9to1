using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Haven.Core;

namespace Haven.Infrastructure;

public sealed partial class OllamaClient
{
    private readonly DulcheCapabilityResolver _capabilities = resolver ?? new();
    private readonly ConcurrentDictionary<string,
        (DateTimeOffset Modified, DateTimeOffset Until, DulcheCapabilityResolver.Report Report)> _details = new(StringComparer.Ordinal);

    private async Task<IReadOnlyList<ModelDescriptor>> DescribeModelsAsync(IReadOnlyList<OllamaModel> models, CancellationToken token)
    {
        if (models.Count == 0) return [];
        var loaded = new Dictionary<string, int>(StringComparer.Ordinal);
        var running = await OptionalMetadataAsync("api/ps", null, token).ConfigureAwait(false);
        if (running is { ValueKind: JsonValueKind.Object } ps && ps.TryGetProperty("models", out var live) &&
            live.ValueKind == JsonValueKind.Array)
            foreach (var item in live.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object &&
                    (item.TryGetProperty("name", out var key) || item.TryGetProperty("model", out key)) &&
                    key.ValueKind == JsonValueKind.String && key.GetString() is { Length: > 0 } name &&
                    item.TryGetProperty("context_length", out var length) && DulcheCapabilityResolver.Positive(length) is { } ctx)
                    loaded[name] = ctx;
        var choices = await _capabilities.ReadPreferencesAsync(token).ConfigureAwait(false);
        var result = new ModelDescriptor[models.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, models.Count), new ParallelOptions
            { MaxDegreeOfParallelism = 3, CancellationToken = token }, async (index, ct) =>
        {
            var model = models[index];
            var name = model.Name ?? model.Model ?? throw new InvalidDataException("Ollama omitted the model name.");
            if (!_details.TryGetValue(name, out var entry) || entry.Modified != model.ModifiedAt || entry.Until <= DateTimeOffset.UtcNow)
            {
                var show = await OptionalMetadataAsync("api/show", name, ct).ConfigureAwait(false);
                var details = show is { ValueKind: JsonValueKind.Object } root ? ReadShow(root) : new DulcheCapabilityResolver.Report();
                _details[name] = entry = (model.ModifiedAt, DateTimeOffset.UtcNow.AddSeconds(show.HasValue ? 300 : 20), details);
            }
            var caps = new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Streaming };
            var descriptor = new ModelDescriptor(name, model.Size, model.Details?.Family ?? "",
                model.Details?.ParameterSize ?? "", model.Details?.QuantizationLevel ?? "", caps, model.ModifiedAt);
            var reported = loaded.TryGetValue(name, out var runtime) ? entry.Report with { Loaded = runtime } : entry.Report;
            // No speculative model starts during discovery. Only consider a
            // one-token probe for a resident model with unknown tool support.
            result[index] = await _capabilities.ResolveAsync("ollama", httpClient.BaseAddress!.AbsoluteUri, descriptor,
                reported, true, reported.Loaded.HasValue
                    ? probe => _capabilities.ProbeAsync(httpClient, "ollama", name, probe, "v1/chat/completions")
                    : null, ct, choices: choices).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return result;
    }

    private async Task<JsonElement?> OptionalMetadataAsync(string path, string? model, CancellationToken token)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
        bounded.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var response = model is null
                ? await httpClient.GetAsync(path, bounded.Token).ConfigureAwait(false)
                : await httpClient.PostAsJsonAsync(path, new { model }, JsonOptions, bounded.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var data = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(bounded.Token)
                .ConfigureAwait(false), cancellationToken: bounded.Token).ConfigureAwait(false);
            return data.RootElement.Clone();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is IOException or JsonException or HttpRequestException) { return null; }
    }

    private static DulcheCapabilityResolver.Report ReadShow(JsonElement root)
    {
        int? trained = null, configured = null;
        bool? tools = null, vision = null;
        if (root.TryGetProperty("model_info", out var info) && info.ValueKind == JsonValueKind.Object)
        {
            var architecture = info.TryGetProperty("general.architecture", out var arch) && arch.ValueKind == JsonValueKind.String
                ? arch.GetString() : null;
            foreach (var field in info.EnumerateObject())
                if (field.Name is "context_length" || field.Name == architecture + ".context_length" ||
                    architecture is null && field.Name.EndsWith(".context_length", StringComparison.Ordinal))
                    trained ??= DulcheCapabilityResolver.Positive(field.Value);
        }
        if (root.TryGetProperty("parameters", out var parameters))
        {
            if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("num_ctx", out var count))
                configured = DulcheCapabilityResolver.Positive(count);
            if (parameters.ValueKind == JsonValueKind.String)
                foreach (var line in parameters.GetString()!.Split('\n'))
                    if (line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is ["num_ctx", var raw] &&
                        int.TryParse(raw, out var value) && value > 0) configured = value;
        }
        if (root.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Array)
        {
            tools = caps.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.ValueEquals("tools"));
            vision = caps.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.ValueEquals("vision"));
        }
        if (root.TryGetProperty("template", out var template) && template.ValueKind == JsonValueKind.String &&
            template.GetString()!.Contains(".Tools", StringComparison.Ordinal)) tools ??= true;
        if (root.TryGetProperty("projector_info", out var projector) && projector.ValueKind == JsonValueKind.Object && projector.EnumerateObject().Any() ||
            root.TryGetProperty("mmproj", out var mm) && (mm.ValueKind == JsonValueKind.True ||
                mm.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(mm.GetString()))) vision ??= true;
        return new(configured ?? trained, tools, vision, Trained: trained);
    }
}
