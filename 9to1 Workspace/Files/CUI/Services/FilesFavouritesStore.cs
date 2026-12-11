namespace HavenOS.Files;

public sealed class FilesFavouritesState
{
	public List<string> FavouriteIds { get; init; } = new();
}

/// <summary>Persists Files favourites (files and folders) by stable HostedItemId with insertion order.</summary>
public sealed class FilesFavouritesStore
{
	private readonly VersionedJsonStateStore<FilesFavouritesState> _store;

	public FilesFavouritesStore(string path) =>
		_store = new VersionedJsonStateStore<FilesFavouritesState>(path, 1, static () => new FilesFavouritesState());

	public async Task<IReadOnlyList<string>> GetFavouritesAsync(CancellationToken cancellationToken = default)
	{
		FilesFavouritesState state = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
		return state.FavouriteIds.AsReadOnly();
	}

	public async Task AddFavouriteAsync(HostedItemId itemId, CancellationToken cancellationToken = default)
	{
		ValidateItemId(itemId);
		await _store.UpdateAsync(state =>
		{
			string key = itemId.ToString();
			if (state.FavouriteIds.Contains(key))
				return state;
			var ids = new List<string>(state.FavouriteIds) { key };
			return new FilesFavouritesState { FavouriteIds = ids };
		}, cancellationToken).ConfigureAwait(false);
	}

	public async Task RemoveFavouriteAsync(HostedItemId itemId, CancellationToken cancellationToken = default)
	{
		ValidateItemId(itemId);
		await _store.UpdateAsync(state =>
		{
			string key = itemId.ToString();
			if (!state.FavouriteIds.Contains(key))
				return state;
			var ids = state.FavouriteIds.Where(id => id != key).ToList();
			return new FilesFavouritesState { FavouriteIds = ids };
		}, cancellationToken).ConfigureAwait(false);
	}

	public async Task<bool> IsFavouriteAsync(HostedItemId itemId, CancellationToken cancellationToken = default)
	{
		ValidateItemId(itemId);
		FilesFavouritesState state = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
		return state.FavouriteIds.Contains(itemId.ToString());
	}

	private static void ValidateItemId(HostedItemId itemId)
	{
		if (itemId.Value == Guid.Empty)
			throw new ArgumentException("Favourite requires a stable non-empty HostedItemId.", nameof(itemId));
	}
}
