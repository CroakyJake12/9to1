namespace HavenOS.Files;

public sealed class FilesFolderPresentationState
{
	public Dictionary<string, FilesFolderPresentation> Presentations { get; init; } = new(StringComparer.Ordinal);

	/// <summary>Personal favourite item identities (stable IDs, never names/paths).</summary>
	public List<string> FavouriteItemIds { get; init; } = [];

	/// <summary>Personal Stash reviewed keys ("folderId|itemId", stable IDs only;
	/// Spec s6.B.a.iv.9: reading position and Reviewed status are personal).</summary>
	public List<string> ReviewedStashKeys { get; init; } = [];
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

	/// <summary>Read personal colours for the already-authorized displayed folders in one snapshot.</summary>
	public async Task<IReadOnlyDictionary<Guid, string>> GetColorsAsync(IEnumerable<HostedItemId> folderIds,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(folderIds);
		var ids = folderIds.Select(id => id.Value).Where(id => id != Guid.Empty).ToHashSet();
		var state = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
		var colors = new Dictionary<Guid, string>();
		foreach (var entry in state.Presentations)
		{
			if (!Guid.TryParse(entry.Key, out var id) || !ids.Contains(id) ||
				entry.Value is not { ColorHex: { } hex } presentation || presentation.FolderId.Value != id) continue;
			try { colors[id] = FilesFolderPresentation.ValidateColor(hex); }
			catch (ArgumentException) { /* A corrupt individual preference never breaks folder navigation. */ }
		}
		return colors;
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
			return new FilesFolderPresentationState { Presentations = values, FavouriteItemIds = state.FavouriteItemIds, ReviewedStashKeys = state.ReviewedStashKeys };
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
			return new FilesFolderPresentationState { Presentations = state.Presentations, FavouriteItemIds = ids, ReviewedStashKeys = state.ReviewedStashKeys };
		}, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Personal Stash reviewed item identities for one Stash folder.</summary>
	public async Task<IReadOnlyList<HostedItemId>> ListReviewedStashItemIdsAsync(HostedItemId folderId, CancellationToken cancellationToken = default)
	{
		ValidateFolderId(folderId);
		var state = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
		var prefix = folderId + "|";
		var ids = new List<HostedItemId>();
		foreach (var key in state.ReviewedStashKeys)
		{
			if (key.StartsWith(prefix, StringComparison.Ordinal)
				&& Guid.TryParse(key[prefix.Length..], out var itemGuid) && itemGuid != Guid.Empty)
				ids.Add(new HostedItemId(itemGuid));
		}
		return ids;
	}

	/// <summary>Personal Stash reviewed toggle only: no canonical revision
	/// changes and no shared organisation effect (Spec s6.B.a.iv.9/iii.4).</summary>
	public async Task SetStashReviewedAsync(HostedItemId folderId, HostedItemId itemId, bool reviewed, CancellationToken cancellationToken = default)
	{
		ValidateFolderId(folderId);
		ValidateFolderId(itemId);
		await _store.UpdateAsync(state =>
		{
			var keys = new List<string>(state.ReviewedStashKeys);
			var key = folderId + "|" + itemId;
			if (reviewed)
			{
				if (!keys.Contains(key, StringComparer.Ordinal)) keys.Add(key);
			}
			else
			{
				keys.RemoveAll(existing => string.Equals(existing, key, StringComparison.Ordinal));
			}
			return new FilesFolderPresentationState { Presentations = state.Presentations, FavouriteItemIds = state.FavouriteItemIds, ReviewedStashKeys = keys };
		}, cancellationToken).ConfigureAwait(false);
	}

	private static void ValidateFolderId(HostedItemId folderId)
	{
		if (folderId.Value == Guid.Empty)
			throw new ArgumentException("Folder colour requires a stable non-empty FolderID.", nameof(folderId));
	}
}
