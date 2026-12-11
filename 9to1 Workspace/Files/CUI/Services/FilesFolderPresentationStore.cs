namespace HavenOS.Files;

public sealed class FilesFolderPresentationState
{
	public Dictionary<string, FilesFolderPresentation> Presentations { get; init; } = new(StringComparer.Ordinal);

	/// <summary>Personal favourite item identities (stable IDs, never names/paths).</summary>
	public List<string> FavouriteItemIds { get; init; } = [];
}

/// <summary>Persists Files-owned folder colour overrides by stable FolderID rather than by display path.</summary>
public sealed class FilesFolderPresentationStore
{
	private readonly VersionedJsonStateStore<FilesFolderPresentationState> _store;

	public FilesFolderPresentationStore(string path) =>
		_store = new VersionedJsonStateStore<FilesFolderPresentationState>(path, 1, static () => new FilesFolderPresentationState());

	public async Task<FilesFolderPresentation?> GetAsync(HostedItemId folderId, CancellationToken cancellationToken = default)
	{
		ValidateFolderId(folderId);
		FilesFolderPresentationState state = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
		return state.Presentations.TryGetValue(folderId.ToString(), out FilesFolderPresentation? presentation) ? presentation : null;
	}

	public async Task<FilesFolderPresentation?> SetAsync(
		HostedItemId folderId,
		string? colorHex,
		DateTimeOffset updatedAt,
		string updatedByPrincipalId,
		CancellationToken cancellationToken = default)
	{
		ValidateFolderId(folderId);
		ArgumentException.ThrowIfNullOrWhiteSpace(updatedByPrincipalId);
		string? normalizedColor = colorHex is null ? null : FilesFolderPresentation.ValidateColor(colorHex);
		FilesFolderPresentation? result = null;
		await _store.UpdateAsync(state =>
		{
			var values = new Dictionary<string, FilesFolderPresentation>(state.Presentations, StringComparer.Ordinal);
			string key = folderId.ToString();
			if (normalizedColor is null)
			{
				values.Remove(key);
			}
			else
			{
				result = new FilesFolderPresentation(folderId, normalizedColor, updatedAt, updatedByPrincipalId);
				values[key] = result;
			}
			return new FilesFolderPresentationState { Presentations = values };
		}, cancellationToken).ConfigureAwait(false);
		return result;
	}

	public async Task<IReadOnlyList<HostedItemId>> ListFavouriteIdsAsync(CancellationToken cancellationToken = default)
	{
		FilesFolderPresentationState state = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
		return state.FavouriteItemIds
			.Where(id => Guid.TryParse(id, out _))
			.Select(id => new HostedItemId(Guid.Parse(id))).ToArray();
	}

	/// <summary>Personal favourite state only: no canonical revision changes, no sharing effect.</summary>
	public async Task SetFavouriteAsync(HostedItemId itemId, bool favourite, CancellationToken cancellationToken = default)
	{
		ValidateFolderId(itemId);
		await _store.UpdateAsync(state =>
		{
			var ids = new List<string>(state.FavouriteItemIds);
			var key = itemId.ToString();
			if (favourite)
			{
				if (!ids.Contains(key, StringComparer.Ordinal)) ids.Add(key);
			}
			else ids.RemoveAll(id => string.Equals(id, key, StringComparison.Ordinal));
			return new FilesFolderPresentationState { Presentations = state.Presentations, FavouriteItemIds = ids };
		}, cancellationToken).ConfigureAwait(false);
	}

	private static void ValidateFolderId(HostedItemId folderId)
	{
		if (folderId.Value == Guid.Empty)
			throw new ArgumentException("Folder colour requires a stable non-empty FolderID.", nameof(folderId));
	}
}
