/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/Persistence/ModelGovernanceStores.cs, in the Infrastructure layer.
 * What: Owns VersionedModelFallbackOrderStore, VersionedModelPersonalisationStore and
 *       VersionedModelPermissionStore — JSON-backed implementations of the shared model governance
 *       contracts persisted through IVersionedSettingsStore (atomic, versioned, exportable).
 * How: Each store serialises its document under a dedicated settings key; corrupt data falls back to defaults.
 * Why: Persistence details stay in Infrastructure so Application policy remains platform-neutral.
 * Maintenance: Preserve forward compatibility: unknown fields are ignored; null personality members mean
 *              "use 9to1 defaults" and must survive the round trip as explicit nulls.
 */

using System.Text.Json.Serialization;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Persisted ordered fallback list (most preferred first).</summary>
public sealed record ModelFallbackOrderDocument(IReadOnlyList<string> Order);

public sealed class VersionedModelFallbackOrderStore : IModelFallbackOrderStore
{
    private const string Key = "models.fallback-order.v1";
    private readonly IVersionedSettingsStore _settings;

    public VersionedModelFallbackOrderStore(IVersionedSettingsStore settings) => _settings = settings;

    public async Task<IReadOnlyList<string>> GetOrderAsync(CancellationToken cancellationToken)
    {
        var document = await _settings.GetAsync<ModelFallbackOrderDocument>(Key, cancellationToken).ConfigureAwait(false);
        return document?.Order ?? [];
    }

    public Task SetOrderAsync(IReadOnlyList<string> orderedModelKeys, CancellationToken cancellationToken)
        => _settings.SetAsync(Key,
            new ModelFallbackOrderDocument(Normalise(orderedModelKeys)), cancellationToken);

    private static IReadOnlyList<string> Normalise(IReadOnlyList<string> keys)
        => keys.Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}

/// <summary>One persisted fallback group (s13.C.20). <see cref="Takeover"/> null means every
/// fallback member is takeover-enabled (the authored-without-restriction form).</summary>
public sealed record ModelFallbackGroupEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("primary")] string? Primary,
    [property: JsonPropertyName("fallbacks")] IReadOnlyList<string> Fallbacks,
    [property: JsonPropertyName("takeover")] IReadOnlyList<string>? Takeover);

/// <summary>Persisted fallback-group catalogue document.</summary>
public sealed record ModelFallbackGroupDocument(
    [property: JsonPropertyName("groups")] IReadOnlyList<ModelFallbackGroupEntry> Groups);

/// <summary>
/// Canonical persisted fallback groups, in the same ModelGovernance settings-store family
/// as the global fallback order (no parallel store). The permanent Default group is always
/// present; malformed entries are skipped rather than discarding the whole catalogue.
/// </summary>
public sealed class VersionedModelFallbackGroupStore : IFallbackGroupStore
{
    private const string Key = "models.fallback-groups.v1";
    private readonly IVersionedSettingsStore _settings;

    public VersionedModelFallbackGroupStore(IVersionedSettingsStore settings) => _settings = settings;

    public async Task<FallbackGroupCatalogue> GetCatalogueAsync(CancellationToken cancellationToken)
    {
        var document = await _settings.GetAsync<ModelFallbackGroupDocument>(Key, cancellationToken).ConfigureAwait(false);
        var catalogue = FallbackGroupCatalogue.WithDefaultOnly();
        if (document?.Groups is null) return catalogue;
        foreach (var entry in document.Groups)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Name))
                continue;
            try
            {
                catalogue = catalogue.WithGroup(FallbackGroup.Create(
                    entry.Id, entry.Name, entry.Primary, entry.Fallbacks ?? [], entry.Takeover));
            }
            catch (ArgumentException)
            {
                // A malformed persisted group must not take the Default group down with it.
            }
        }
        return catalogue;
    }

    public Task SaveCatalogueAsync(FallbackGroupCatalogue catalogue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        var entries = catalogue.Groups.Select(group => new ModelFallbackGroupEntry(
            group.Id,
            group.Name,
            group.PrimaryProfileKey,
            group.FallbackProfileKeys.ToArray(),
            group.TakeoverProfileKeys?.ToArray())).ToArray();
        return _settings.SetAsync(Key, new ModelFallbackGroupDocument(entries), cancellationToken);
    }
}

/// <summary>Persisted shared personality defaults plus per-model entries.</summary>
public sealed record ModelPersonalisationDocument(
    [property: JsonPropertyName("shared")] ModelPersonality? Shared,
    [property: JsonPropertyName("entries")] IReadOnlyList<ModelPersonalisationEntry> Entries);

public sealed class VersionedModelPersonalisationStore : IModelPersonalisationStore
{
    private const string Key = "models.personalisation.v1";
    private readonly IVersionedSettingsStore _settings;

    public VersionedModelPersonalisationStore(IVersionedSettingsStore settings) => _settings = settings;

    public async Task<ModelPersonality> GetSharedDefaultsAsync(CancellationToken cancellationToken)
    {
        var document = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return document?.Shared ?? ModelPersonality.Defaults;
    }

    public Task SetSharedDefaultsAsync(ModelPersonality personality, CancellationToken cancellationToken)
        => SaveAsync(current => current with { Shared = personality }, cancellationToken);

    public async Task<IReadOnlyList<ModelPersonalisationEntry>> GetEntriesAsync(CancellationToken cancellationToken)
    {
        var document = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return document?.Entries ?? [];
    }

    public async Task SaveEntryAsync(ModelPersonalisationEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.ModelKey)) throw new ArgumentException("Model key is required.", nameof(entry));
        var normalised = entry with
        {
            ModelKey = entry.ModelKey.Trim(),
            Nickname = string.IsNullOrWhiteSpace(entry.Nickname) ? null : entry.Nickname!.Trim()
        };
        await SaveAsync(current =>
        {
            var entries = current.Entries
                .Where(item => !item.ModelKey.Equals(normalised.ModelKey, StringComparison.OrdinalIgnoreCase))
                .Append(normalised)
                .ToArray();
            return current with { Entries = entries };
        }, cancellationToken);
    }

    public async Task RemoveEntryAsync(string modelKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(modelKey)) return;
        await SaveAsync(current => current with
        {
            Entries = current.Entries.Where(item => !item.ModelKey.Equals(modelKey.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray()
        }, cancellationToken);
    }

    private async Task<ModelPersonalisationDocument?> ReadAsync(CancellationToken cancellationToken)
        => await _settings.GetAsync<ModelPersonalisationDocument>(Key, cancellationToken).ConfigureAwait(false);

    private async Task SaveAsync(Func<ModelPersonalisationDocument, ModelPersonalisationDocument> mutate, CancellationToken cancellationToken)
    {
        var current = await ReadAsync(cancellationToken).ConfigureAwait(false) ?? new ModelPersonalisationDocument(null, []);
        var updated = mutate(current);
        await _settings.SetAsync(Key, updated, cancellationToken).ConfigureAwait(false);
    }
}

public sealed class VersionedModelPermissionStore : IModelPermissionStore
{
    private const string Key = "models.permissions.v1";
    private readonly IVersionedSettingsStore _settings;

    public VersionedModelPermissionStore(IVersionedSettingsStore settings) => _settings = settings;

    public async Task<ModelPermissionPolicy> GetPolicyAsync(CancellationToken cancellationToken)
    {
        Task<ModelPermissionPolicy?> original;
        try { original = _settings.GetAsync<ModelPermissionPolicy>(Key, cancellationToken); }
        catch (OperationCanceledException source) { throw new AggregateException("Synchronous model-policy source fault.", source); }
        try
        {
            var policy = await original.ConfigureAwait(false) ?? ModelPermissionPolicy.Empty;
            if (policy.Rules is null || policy.Rules.Any(rule => rule is null || rule.Id == Guid.Empty ||
                    !Enum.IsDefined(rule.Target) || !Enum.IsDefined(rule.Scope) || rule.Denied is null ||
                    rule.Denied.Any(action => !Enum.IsDefined(action))) ||
                policy.Rules.Select(rule => rule.Id).Distinct().Count() != policy.Rules.Count)
                throw new InvalidDataException("The model permission list contains unrecognised rules. The original data was preserved.");
            return policy;
        }
        catch (Exception) when (original.IsFaulted)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(original.Exception!).Throw(); throw; }
    }

    public Task SavePolicyAsync(ModelPermissionPolicy policy, CancellationToken cancellationToken)
        => _settings.SetAsync(Key, policy ?? ModelPermissionPolicy.Empty, cancellationToken);

    public async Task<bool> TryReplaceAsync(ModelPermissionPolicy expected, ModelPermissionPolicy replacement,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(replacement);
        if (_settings is not IVersionedSettingsCompareExchange writer) return false;
        // Empty is the sentinel for an absent key in GetPolicyAsync. An actual
        // stored list with no rules is a distinct, serialised policy.
        var previous = ReferenceEquals(expected, ModelPermissionPolicy.Empty) ? null :
            System.Text.Json.JsonSerializer.Serialize(expected);
        var next = System.Text.Json.JsonSerializer.Serialize(replacement);
        return (await writer.CompareExchangeAsync(Key, previous, next, token).ConfigureAwait(false)).Exchanged;
    }
}
