namespace HavenOS.Files;

public sealed partial class DurableDriveProvider
{
    internal async Task<(string? DeviceKey, string? Reference)> DeviceLocationAsync(Guid storeId,
        HostedItemMetadata selected, bool trash, CancellationToken token)
    {
        var state = await _store.ReadExistingAsync(token).ConfigureAwait(false);
        RequireOriginalReadStore(state, storeId);
        var item = state.Items.SingleOrDefault(entry => entry.Metadata.Id == selected.Id);
        if (item is null || item.Deleted != trash || !trash && !IsVisible(state, item) ||
            item.Metadata.CurrentRevisionId != selected.CurrentRevisionId || item.Metadata.Name != selected.Name ||
            item.Metadata.ParentId != selected.ParentId || item.Metadata.Kind != selected.Kind)
            throw new InvalidOperationException("The selected file changed. Refresh before continuing.");
        RequireOriginalReadItem(item.Metadata);
        return (item.DeviceLocationKey, item.Metadata.CurrentRevisionId is { } revision
            ? state.RevisionContentReferences.GetValueOrDefault(revision.ToString()) : null);
    }

    // The structural revision is also the new readable head. A rename must not
    // discard the previous bytes or make a freshly renamed document unreadable.
    // A moved device folder also rebases the exact relative references of its
    // physical descendants. Other app-owned storage references remain private.
    private static State PreserveFileContents(State state, HostedItemMetadata before,
        HostedItemMetadata after, FilesOriginalArtifactFile.DeviceMove? move)
    {
        if (move is { Folder: true } && move.OldReference != move.NewReference)
        {
            var subtree = SubtreeIds(state, before.Id);
            var prefix = move.OldReference + "/";
            var refs = new Dictionary<string, string?>(state.RevisionContentReferences);
            foreach (var revision in state.Revisions.Where(item => item.IsCurrent && subtree.Contains(item.ItemId)))
                if (refs.GetValueOrDefault(revision.Id.ToString()) is { } reference &&
                    reference.StartsWith(prefix, StringComparison.Ordinal))
                    refs[revision.Id.ToString()] = move.NewReference + "/" + reference[prefix.Length..];
            return state with { RevisionContentReferences = refs };
        }
        if (before.Kind != HostedItemKind.File || before.CurrentRevisionId is not { } head ||
            after.CurrentRevisionId is not { } revisionId) return state;
        var current = state.Revisions.SingleOrDefault(row => row.ItemId == before.Id && row.Id == head && row.IsCurrent);
        var uploaded = state.UploadedContents.SingleOrDefault(row => row.FileId == before.Id && row.RevisionId == head);
        if (current is null || uploaded is null ||
            state.RevisionContentReferences.GetValueOrDefault(head.ToString()) is not { } referencePath) return state;
        var nextReference = move?.NewReference ?? referencePath;
        var next = current with { Id = revisionId, ParentRevisionId = head, CreatedAt = after.ModifiedAt };
        var upload = uploaded with
        {
            RevisionId = revisionId, ExpectedRevision = head, CommittedAt = after.ModifiedAt, Name = after.Name,
            ParentFolderId = move is null ? uploaded.ParentFolderId : after.ParentId,
            ProviderContentReference = nextReference
        };
        return state with
        {
            Revisions = [.. state.Revisions.Select(row => row.Id == head ? row with { IsCurrent = false } : row), next],
            UploadedContents = [.. state.UploadedContents, upload],
            RevisionContentReferences = new Dictionary<string, string?>(state.RevisionContentReferences)
            { [revisionId.ToString()] = nextReference }
        };
    }
}
