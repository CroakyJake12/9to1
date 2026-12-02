namespace HavenOS.Files;

public sealed partial class DurableDriveProvider
{
    /// <summary>Original Files setup only: create one root app folder against the captured
    /// existing store snapshot. The actual setup guard owns actor/configuration/physical
    /// custody. No caller can move, replace, adopt or replay another structural operation here.</summary>
    public Task<FilesResult<FilesOperation>> CreateOriginalAppFolderAsync(FilesOperation original,
        string name, Guid expectedStoreId, string expectedStoreRevision,
        FilesCommitAuthorityGuard originalAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(original); ArgumentNullException.ThrowIfNull(originalAuthority);
        if (original.Operation != "CreateFolder" || original.State != FilesOperationState.Pending ||
            original.Id.Value == Guid.Empty || original.ItemId.Value == Guid.Empty ||
            original.ActorId != _owner || originalAuthority.ActorId != _owner ||
            original.SourceParentId is not null || original.DestinationParentId is not null || original.BaseRevisionId is not null ||
            expectedStoreId == Guid.Empty || string.IsNullOrWhiteSpace(expectedStoreRevision))
            return Task.FromResult(Fail<FilesOperation>(FilesErrorCode.PermissionDenied,
                "Retain the original root-folder setup identity, store snapshot and final authority.", "CreateAppFolder", original.ItemId));
        return MutateCoreAsync(original, name, expectedStoreId, [], originalAuthority, token, expectedStoreRevision);
    }

    /// <summary>Observe an existing root slot without initializing the Files store. The
    /// observation is used to refuse orphaned/conflicting setup, never to adopt a name.</summary>
    public async Task<FilesResult<HostedItemMetadata>> GetOriginalRootAppFolderSlotAsync(Guid expectedStoreId,
        string name, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var state = await _store.ReadExistingAsync(token).ConfigureAwait(false);
        RequireOriginalReadStore(state, expectedStoreId);
        var candidates = state.Items.Where(value => IsVisible(state, value) && value.Metadata.ParentId is null &&
            value.Metadata.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (candidates.Length == 0)
            return Fail<HostedItemMetadata>(FilesErrorCode.ItemNotFound, "The original app folder slot is not registered.", "ReadAppFolderSlot", new(Guid.Empty));
        if (candidates.Length != 1)
            return Fail<HostedItemMetadata>(FilesErrorCode.InvalidState, "The original app folder slot is ambiguous; preserve it for recovery.", "ReadAppFolderSlot", candidates[0].Metadata.Id);
        RequireOriginalReadItem(candidates[0].Metadata);
        return FilesResult<HostedItemMetadata>.Success(ProjectSharingMetadata(state, candidates[0].Metadata));
    }
}
