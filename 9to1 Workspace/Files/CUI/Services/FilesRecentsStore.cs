namespace HavenOS.Files;

public sealed class FilesRecentsState
{
	public List<string> RecentIds { get; init; } = new();
}

/// <summary>Persists Files recents (opened files) by stable HostedItemId with most-recent-first ordering.</summary>
public sealed class FilesRecentsStore
{
	private readonly VersionedJsonStateStore<FilesRecentsState> _store;

	public FilesRecentsStore(string path) =>
		_store = new VersionedJsonStateStore<FilesRecentsState>(path, 1, static () => new FilesRecentsState());

	public async Task<IReadOnlyList<string>> GetRecentsAsync(CancellationToken cancellationToken = default)
	{
		FilesRecentsState state = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
		return state.RecentIds.AsReadOnly();
	}

	public async Task RecordOpenAsync(HostedItemId itemId, CancellationToken cancellationToken = default)
	{
		ValidateItemId(itemId);
		await _store.UpdateAsync(state =>
		{
			string key = itemId.ToString();
			var ids = new List<string>(state.RecentIds);
			ids.Remove(key);
			ids.Insert(0, key);
			return new FilesRecentsState { RecentIds = ids };
		}, cancellationToken).ConfigureAwait(false);
	}

	private static void ValidateItemId(HostedItemId itemId)
	{
		if (itemId.Value == Guid.Empty)
			throw new ArgumentException("Recent requires a stable non-empty HostedItemId.", nameof(itemId));
	}
}
