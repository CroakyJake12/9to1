using System.Text.Json;

namespace Haven.Application.Play;

/// <summary>Read just the owned key and keep its actual serialized revision
/// for publication. Concurrent readers cannot overwrite an unrelated turn.</summary>
internal sealed class PlayLibraryRevision<T> where T : class
{
    private readonly IVersionedSettingsStore _store;
    private readonly string _key;
    private readonly string? _before;
    internal T? Value { get; }

    private PlayLibraryRevision(IVersionedSettingsStore store, string key, JsonDocument? data)
    {
        _store = store;
        _key = key;
        if (data is null) return;
        _before = data.RootElement.GetRawText();
        Value = data.RootElement.Deserialize<T>() ?? throw new JsonException("Saved Play data is invalid.");
    }

    internal static async Task<PlayLibraryRevision<T>> ReadAsync(IVersionedSettingsStore store, string key, CancellationToken token)
    {
        using var data = await store.GetAsync<JsonDocument>(key, token).ConfigureAwait(false);
        return new(store, key, data);
    }

    internal async Task PublishAsync(T updated, CancellationToken token)
    {
        if (_store is not IVersionedSettingsCompareExchange writer)
            throw new InvalidOperationException("This store cannot safely save Play results.");
        var receipt = await writer.CompareExchangeAsync(_key, _before, JsonSerializer.Serialize(updated), token)
            .ConfigureAwait(false);
        if (!receipt.Exchanged)
            throw new InvalidOperationException("Play changed in another window. Reopen the game before continuing.");
    }
}
