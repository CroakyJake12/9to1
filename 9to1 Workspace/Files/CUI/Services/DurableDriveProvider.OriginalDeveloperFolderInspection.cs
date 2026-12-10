namespace HavenOS.Files;

/// <summary>Only a durable observation. None of these outcomes authorizes replay, an ACK or compensation.</summary>
public enum OriginalDeveloperFolderInspection { NotObserved, ExactCommitObserved, Conflict }

public sealed partial class DurableDriveProvider
{
    public async Task<OriginalDeveloperFolderInspection> InspectOriginalDeveloperFolderAsync(Guid originalStoreId,
        FilesOperationId originalOperationId, HostedItemId originalFolder, HostedItemId originalParent,
        FilesRevisionId originalParentRevision, string originalActor, string originalName,
        Action<Action> originalScope, Action<Task> retainOriginalTask, CancellationToken token)
    {
        if (originalOperationId.Value == Guid.Empty || originalFolder.Value == Guid.Empty ||
            originalParent.Value == Guid.Empty || originalParentRevision.Value == Guid.Empty || originalActor != _owner ||
            string.IsNullOrWhiteSpace(originalName)) throw new UnauthorizedAccessException("The original folder step metadata is incomplete.");
        var state = await FilesOriginalDeveloperTaskSource.ObserveAsync(() => _store.ReadExistingAsync(token),
            originalScope, retainOriginalTask).ConfigureAwait(false);
        OriginalDeveloperFolderInspection observed = OriginalDeveloperFolderInspection.Conflict;
        FilesOriginalDeveloperTaskSource.Invoke(() =>
        {
            token.ThrowIfCancellationRequested();
            RequireOriginalReadStore(state, originalStoreId);
            var operations = state.Operations.Where(value => value.Id == originalOperationId ||
                value.ItemId == originalFolder).Take(2).ToArray();
            var changes = state.Events.Where(value => value.OperationId == originalOperationId ||
                value.ItemId == originalFolder).Take(2).ToArray();
            var items = state.Items.Where(value => value.Metadata.Id == originalFolder).Take(2).ToArray();
            if (operations.Length == 0 && changes.Length == 0 && items.Length == 0)
                observed = OriginalDeveloperFolderInspection.NotObserved; // never a replay decision
            else if (operations is [var operation] && changes is [var change] && items is [var item] &&
                operation.Id == originalOperationId && operation.ItemId == originalFolder &&
                operation.DestinationParentId == originalParent && operation.SourceParentId is null &&
                operation.Operation == "CreateFolder" && operation.State == FilesOperationState.Committed &&
                operation.ActorId == originalActor && operation.BaseRevisionId == originalParentRevision &&
                operation.ResultRevisionId is { } result && result.Value != Guid.Empty &&
                operation.Payload?.NewName == originalName && item.Metadata.Name == originalName &&
                item.Metadata.ParentId == originalParent && item.Metadata.Kind == HostedItemKind.Folder &&
                item.Metadata.CurrentRevisionId == result && !item.Metadata.IsShared && IsVisible(state, item) &&
                change.OperationId == originalOperationId && change.ItemId == originalFolder &&
                change.ActorId == originalActor && change.Kind == operation.Operation &&
                change.BaseRevisionId == originalParentRevision && change.ResultRevisionId == result &&
                change.Metadata == item.Metadata)
            {
                RequireOriginalReadItem(item.Metadata);
                observed = OriginalDeveloperFolderInspection.ExactCommitObserved;
            }
            // Later renamed/deleted/moved rows, duplicate records, partial publication,
            // and foreign operation IDs are not silently interpreted as recovery success.
        }, originalScope);
        return observed;
    }
}
