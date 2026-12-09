using System.Runtime.CompilerServices;

namespace HavenOS.Files;

public sealed partial class DurableDriveProvider
{
    private sealed record OriginalDeveloperFolderCommit(Guid StoreId, FilesOperation Pending);
    private readonly ConditionalWeakTable<Task<FilesResult<FilesOperation>>, OriginalDeveloperFolderCommit>
        _originalDeveloperFolderCommits = new();

    /// <summary>Verify the retained actual strict folder publication against this instance's
    /// already-existing durable Drive item, operation and change event. This observation never
    /// publishes Home ACK, authorizes a write, replays a commit or accepts copied results.</summary>
    public async Task VerifyOriginalDeveloperFolderCommitAsync(Task<FilesResult<FilesOperation>> originalTask,
        FilesResult<FilesOperation> originalResult, Action<Action> originalScope, Action<Task> retainOriginalTask,
        CancellationToken token)
    {
        var (planned, expected) = RequireOriginalDeveloperFolderCommit(originalTask, originalResult, originalScope, token);
        var state = await FilesOriginalDeveloperTaskSource.ObserveAsync(() => _store.ReadExistingAsync(token),
            originalScope, retainOriginalTask).ConfigureAwait(false);
        FilesOriginalDeveloperTaskSource.Invoke(() =>
        {
            token.ThrowIfCancellationRequested();
            DemandExactOriginalDeveloperFolder(state, planned, expected);
        }, originalScope);
    }

    private (OriginalDeveloperFolderCommit Planned, FilesOperation Expected) RequireOriginalDeveloperFolderCommit(
        Task<FilesResult<FilesOperation>> originalTask, FilesResult<FilesOperation> originalResult,
        Action<Action> originalScope, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(originalTask);
        ArgumentNullException.ThrowIfNull(originalResult);
        OriginalDeveloperFolderCommit? retained = null;
        FilesOperation? committed = null;
        FilesOriginalDeveloperTaskSource.Invoke(() =>
        {
            token.ThrowIfCancellationRequested();
            if (!_originalDeveloperFolderCommits.TryGetValue(originalTask, out var issued) ||
                !originalTask.IsCompletedSuccessfully || !ReferenceEquals(originalTask.Result, originalResult) ||
                !originalResult.IsSuccess || originalResult.Value is not { State: FilesOperationState.Committed,
                    ResultRevisionId: { } revision } outcome || revision.Value == Guid.Empty ||
                outcome.Id != issued.Pending.Id || outcome.ItemId != issued.Pending.ItemId ||
                outcome.BaseRevisionId != issued.Pending.BaseRevisionId ||
                outcome.DestinationParentId != issued.Pending.DestinationParentId || outcome.ActorId != _owner)
                throw new UnauthorizedAccessException("The same settled strict folder creation Task and result are required.");
            retained = issued;
            committed = outcome;
        }, originalScope);
        return (retained ?? throw new InvalidOperationException("Original folder custody is unavailable."),
            committed ?? throw new InvalidOperationException("Original folder outcome is unavailable."));
    }

    private void DemandExactOriginalDeveloperFolder(State state, OriginalDeveloperFolderCommit planned, FilesOperation expected)
    {
        RequireOriginalReadStore(state, planned.StoreId);
        var operation = state.Operations.SingleOrDefault(value => value.Id == expected.Id);
        var item = state.Items.SingleOrDefault(value => value.Metadata.Id == expected.ItemId);
        var change = state.Events.SingleOrDefault(value => value.OperationId == expected.Id);
        if (operation != expected || item is null || !IsVisible(state, item) ||
            item.Metadata.Kind != HostedItemKind.Folder || item.Metadata.IsShared ||
            item.Metadata.ParentId != expected.DestinationParentId ||
            item.Metadata.CurrentRevisionId != expected.ResultRevisionId ||
            !StringComparer.Ordinal.Equals(item.Metadata.Name, expected.Payload?.NewName) ||
            change is null || change.ItemId != expected.ItemId || change.ActorId != expected.ActorId ||
            change.Kind != expected.Operation || change.BaseRevisionId != expected.BaseRevisionId ||
            change.ResultRevisionId != expected.ResultRevisionId || change.Metadata != item.Metadata)
            throw new InvalidDataException("The exact original durable folder record changed; no successful observation was returned.");
        RequireOriginalReadItem(item.Metadata);
    }
}
