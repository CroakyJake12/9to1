using Haven.Core;

namespace Haven.Application;

/// <summary>Caches installed-model discovery so a network inventory request does not block every chat turn.</summary>
public sealed class ChatModelInventoryCache(IOllamaClient ollama, TimeSpan? lifetime = null)
{
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly TimeSpan _lifetime = lifetime ?? TimeSpan.FromSeconds(30);
    private IReadOnlyList<ModelDescriptor> _models = [];
    private DateTimeOffset _expiresAt = DateTimeOffset.MinValue;

    public async Task<IReadOnlyList<ModelDescriptor>> GetAsync(
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        if (!forceRefresh && DateTimeOffset.UtcNow < _expiresAt)
            return _models;

        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && DateTimeOffset.UtcNow < _expiresAt)
                return _models;

            var discovered = await ollama.GetModelsAsync(cancellationToken).ConfigureAwait(false);
            _models = discovered.ToArray();
            _expiresAt = DateTimeOffset.UtcNow + _lifetime;
            return _models;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>Use exact provider identity whenever recorded. An unavailable
    /// selection never silently becomes another provider after a refresh.</summary>
    public static ModelDescriptor? Select(IReadOnlyList<ModelDescriptor> inventory, ModelDescriptor? current,
        string? preferred)
    {
        var name = current?.Name ?? preferred;
        if (string.IsNullOrWhiteSpace(name))
            return inventory.FirstOrDefault(model => model.ProviderIdentity is { IsLocal: true } &&
                model.Supports(ToolCapability.Text));
        var matches = inventory.Where(candidate => current?.ProviderIdentity is { } provider
            ? candidate.ProviderIdentity == provider
            : string.Equals(candidate.Name, name, StringComparison.Ordinal)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>Resolve an explicitly ordered agent choice exactly. An
    /// unavailable saved primary and fallback require a new selection. A
    /// default-only agent uses the same local default path as a new Chat.</summary>
    public static ModelDescriptor? SelectAgent(AgentDefinition agent, IReadOnlyList<ModelDescriptor> inventory)
    {
        var text = inventory.Where(item => item.Supports(ToolCapability.Text)).ToArray();
        var choices = new[] { agent.PreferredModel, agent.FallbackModel }
            .Where(key => !string.IsNullOrWhiteSpace(key) && !key.Equals("default", StringComparison.OrdinalIgnoreCase))
            .Select(key => key!.Trim()).ToArray();
        if (choices.Length == 0) return Select(text, null, null);
        foreach (var key in choices)
        {
            var candidates = text.Where(item => item.Name == key ||
                item.ProviderIdentity is { } id && $"{id.ProviderId}:{id.ModelId}" == key).Take(2).ToArray();
            if (candidates.Length == 1) return candidates[0];
        }
        return null;
    }

    public static string Describe(IReadOnlyList<ModelDescriptor> inventory, ModelDescriptor? selected) =>
        inventory.Count == 0 ? "Connect a provider or add a model in Settings." :
        selected is null ? "Choose an available model to continue." :
        inventory.Count == 1 ? "1 model available" : $"{inventory.Count} models available";

    public void Invalidate() => _expiresAt = DateTimeOffset.MinValue;
}