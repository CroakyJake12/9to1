namespace HavenOS.Files;

/// <summary>One existing Files snapshot. Metadata.CurrentRevisionId is the current item CAS;
/// Content.Revision.Id identifies immutable bytes and may differ after a rename or move.
/// Content.Revision.OwningAppRevisionId belongs to the app and is not either Files revision.
/// This observation grants no access, materialization, execution or replay authority.</summary>
public sealed record FilesArtifactSnapshot(HostedItemMetadata Metadata,
    FilesArtifactReference Artifact, FilesArtifactContentRevision Content);

public sealed partial class DurableDriveProvider
{
    /// <summary>Reads a visible owning artifact and its current content proof from the SAME
    /// existing store snapshot, admitted against the exact current metadata CAS. No store is
    /// adopted or initialized. The trusted caller must separately authorize the read and
    /// validate the owning format, byte hash and original physical materialization binding.</summary>
    public async Task<FilesResult<FilesArtifactSnapshot>> GetArtifactSnapshotForOriginalStoreAsync(
        Guid expectedStoreId, HostedItemId fileId, FilesRevisionId expectedCurrentRevision,
        CancellationToken cancellationToken = default)
    {
        var state = await _store.ReadExistingAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var result = ProjectOriginalArtifactSnapshot(state, expectedStoreId, fileId, expectedCurrentRevision);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Retains the actual existing-store read, raw sources and closes before their
    /// original callback scopes exit. The caller owns its returned/retained Tasks, including
    /// when scope publication fails; no partially observed snapshot is returned.</summary>
    public async Task<FilesResult<FilesArtifactSnapshot>> GetArtifactSnapshotForOriginalStoreAsync(
        Guid expectedStoreId, HostedItemId fileId, FilesRevisionId expectedCurrentRevision,
        CancellationToken cancellationToken, Action<Action> originalSynchronousScope,
        Action<Task> retainOriginalTask)
    {
        ArgumentNullException.ThrowIfNull(originalSynchronousScope);
        ArgumentNullException.ThrowIfNull(retainOriginalTask);
        void Scope(Action callback) => FilesOriginalSourceCallbackScope.Invoke(callback, originalSynchronousScope);
        var state = await FilesOriginalDeveloperTaskSource.ObserveAsync(
            () => _store.ReadExistingWithinOriginalSourceAsync(Scope, retainOriginalTask, cancellationToken),
            Scope, retainOriginalTask).ConfigureAwait(false);
        FilesResult<FilesArtifactSnapshot>? result = null;
        FilesOriginalDeveloperTaskSource.Invoke(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            result = ProjectOriginalArtifactSnapshot(state, expectedStoreId, fileId, expectedCurrentRevision);
        }, Scope);
        cancellationToken.ThrowIfCancellationRequested();
        return result ?? throw new InvalidOperationException("The original artifact snapshot source produced no result.");
    }

    // These aliases retire the SAME existing store read cohort used by other Files borrowers.
    // Only its configured owner may drain it after all borrowers retire; an artifact selection
    // joins its own returned/retained Tasks rather than closing the shared provider cohort.
    public Task? OriginalArtifactReadsClose => _store.OriginalReadsClose;
    public void ThrowIfOriginalArtifactReadJoinWouldCycle() => _store.ThrowIfOriginalReadJoinWouldCycle();
    public Task CloseOriginalArtifactReadsAndDrainAsync() => _store.CloseOriginalReadsAndDrainAsync();

    private FilesResult<FilesArtifactSnapshot> ProjectOriginalArtifactSnapshot(State state,
        Guid expectedStoreId, HostedItemId fileId, FilesRevisionId expectedCurrentRevision)
    {
        RequireOriginalReadStore(state, expectedStoreId);
        FilesResult<FilesArtifactSnapshot> Error(FilesErrorCode code, string message) =>
            Fail<FilesArtifactSnapshot>(code, message, "GetOriginalArtifactSnapshot", fileId);
        if (fileId.Value == Guid.Empty || expectedCurrentRevision.Value == Guid.Empty)
            return Error(FilesErrorCode.InvalidState, "Retain the exact artifact identity and current Files revision.");
        if (state.Items.Any(item => item is null || item.Metadata is null) ||
            state.Artifacts.Any(artifact => artifact is null) || state.Revisions.Any(revision => revision is null))
            throw new InvalidDataException("The original artifact metadata is incomplete; preserve it for recovery.");
        var items = state.Items.Where(item => item.Metadata.Id == fileId).Take(2).ToArray();
        if (items.Length > 1)
            return Error(FilesErrorCode.InvalidState, "The original artifact identity is ambiguous; recovery is required.");
        if (items.Length == 0 || !IsVisible(state, items[0]))
            return Error(FilesErrorCode.ItemNotFound, "The original artifact is unavailable.");
        var metadata = items[0].Metadata;
        RequireOriginalReadItem(metadata);
        if (metadata.CurrentRevisionId != expectedCurrentRevision)
            return Error(FilesErrorCode.RevisionConflict, "The original artifact's current Files revision changed.");
        if (metadata.Kind != HostedItemKind.Artifact)
            return Error(FilesErrorCode.InvalidState, "The selected item is not an owning artifact.");
        var artifacts = state.Artifacts.Where(artifact => artifact.FileId == fileId).Take(2).ToArray();
        if (artifacts.Length != 1 || string.IsNullOrWhiteSpace(artifacts[0].OwnerAppId) ||
            string.IsNullOrWhiteSpace(artifacts[0].ArtifactId) || string.IsNullOrWhiteSpace(artifacts[0].ArtifactType))
            return Error(FilesErrorCode.InvalidState, "The original owning artifact identity is missing or ambiguous.");
        var artifact = artifacts[0];
        if (state.Artifacts.Count(value => value.OwnerAppId == artifact.OwnerAppId && value.ArtifactId == artifact.ArtifactId) != 1)
            return Error(FilesErrorCode.InvalidState, "The owning artifact identity is registered more than once.");
        var current = state.Revisions.Where(revision => revision.ItemId == fileId && revision.IsCurrent).Take(2).ToArray();
        if (current.Length != 1)
            return Error(FilesErrorCode.InvalidState, "The original current content revision is missing or ambiguous.");
        var revision = current[0];
        var reference = state.RevisionContentReferences.GetValueOrDefault(revision.Id.ToString());
        var hash = ArtifactSnapshotHash(revision.ContentHash);
        if (revision.Id.Value == Guid.Empty || state.Revisions.Count(value => value.Id == revision.Id) != 1 ||
            revision.ActorId != _owner || revision.OwningAppId != artifact.OwnerAppId ||
            string.IsNullOrWhiteSpace(revision.OwningAppRevisionId) || revision.SizeBytes is null or < 0 ||
            hash is null || metadata.SizeBytes != revision.SizeBytes ||
            !string.Equals(ArtifactSnapshotHash(metadata.ContentHash), hash, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(reference) || Path.IsPathFullyQualified(reference) ||
            reference.IndexOfAny([':', '\0']) >= 0 || reference.Split(['/', '\\']).Any(part => part is "" or "." or ".."))
            return Error(FilesErrorCode.IntegrityFailed, "The original artifact has no consistent immutable content proof.");
        // A logical rename/move updates the row and listing identity, never the owning bytes.
        // Deliberately do not equate revision.Id with metadata.CurrentRevisionId here.
        return FilesResult<FilesArtifactSnapshot>.Success(new(ProjectSharingMetadata(state, metadata),
            artifact with { DisplayName = metadata.Name, ParentFolderId = metadata.ParentId }, new(revision, reference)));
    }

    private static string? ArtifactSnapshotHash(string? hash)
    {
        if (hash?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true) hash = hash[7..];
        return hash is { Length: 64 } && hash.All(Uri.IsHexDigit) ? hash : null;
    }
}
