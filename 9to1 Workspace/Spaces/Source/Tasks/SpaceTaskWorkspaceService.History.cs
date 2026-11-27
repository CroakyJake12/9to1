using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Tasks;

/// <summary>Opaque read position issued for one exact selection and view. A cursor grants
/// no visibility; the same current principal and original task are checked on every read.</summary>
public sealed class TaskContextEventCursor
{
    internal SpaceTaskWorkspaceService Issuer { get; }
    internal TaskContextSelection Selection { get; }
    internal TaskExecutionEventFilter Filter { get; }
    internal long BeforeSequence { get; }
    internal TaskContextEventCursor(SpaceTaskWorkspaceService issuer, TaskContextSelection selection,
        TaskExecutionEventFilter filter, long beforeSequence)
    { Issuer = issuer; Selection = selection; Filter = filter; BeforeSequence = beforeSequence; }
}

public sealed record TaskContextEventPage(AuthorizedTaskContextObservation Task,
    IReadOnlyList<TaskExecutionEventRow> Rows, TaskContextEventCursor? Next, bool IsLatestPage);

public sealed partial class SpaceTaskWorkspaceService
{
    public bool HasTaskEventHistory => traces?.HasTaskEventHistory == true;

    /// <summary>Reads existing persisted events only. It never replays work, changes a task,
    /// substitutes conversation history or opens an unscoped global execution search.</summary>
    public async Task<TaskContextEventPage> ReadSelectedTaskEventsAsync(TaskContextSelection selection,
        TaskExecutionEventFilter filter, int maximumItems, TaskContextEventCursor? cursor,
        CancellationToken token, Action<Action>? originalSourceCallbackScope = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (!IsIssuedSelection(selection)) throw new UnauthorizedAccessException("This source did not issue the task selection.");
        if (!Enum.IsDefined(filter)) throw new ArgumentOutOfRangeException(nameof(filter));
        if (maximumItems is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(maximumItems));
        if (cursor is not null && (!ReferenceEquals(cursor.Issuer, this) ||
            !ReferenceEquals(cursor.Selection, selection) || cursor.Filter != filter))
            throw new UnauthorizedAccessException("This read position belongs to a different task selection or view.");
        var source = traces;
        if (source?.HasTaskEventHistory != true)
            throw new NotSupportedException("Task event history is unavailable from the configured source.");
        var before = await ReadSelectionAsync(selection, token, originalSourceCallbackScope).ConfigureAwait(false);
        var page = await Join(() => source.ReadTaskEventsAsync(selection.TaskId, selection.ExecutionId,
            filter, maximumItems, cursor?.BeforeSequence, token), originalSourceCallbackScope).ConfigureAwait(false);
        if (page is null || page.Rows is null || page.Rows.Count > maximumItems)
            throw new InvalidDataException("The task-event source exceeded its explicit read bound.");
        var previous = cursor?.BeforeSequence ?? long.MaxValue;
        var ids = new HashSet<Guid>();
        foreach (var row in page.Rows)
        {
            if (row is null || row.Sequence <= 0 || row.Sequence >= previous || row.Event is not { } entry ||
                entry.EventId == Guid.Empty || !ids.Add(entry.EventId) ||
                entry.TaskId != selection.TaskId || entry.ExecutionId != selection.ExecutionId ||
                filter == TaskExecutionEventFilter.ToolResults && (entry.ActionType != ExecutionActionType.ToolResult || string.IsNullOrEmpty(entry.SafeDetail)))
                throw new InvalidDataException("The task-event source changed identity, order or the selected event view.");
            previous = row.Sequence;
        }
        if (page.NextBeforeSequence is { } next && (page.Rows.Count == 0 || next != page.Rows[^1].Sequence))
            throw new InvalidDataException("The task-event source returned an invalid paging position.");
        // The query can outlive an actor, membership or owner change. Reuse the exact
        // issued selection and its fresh authorizer after the actual read has settled.
        var current = await ReadSelectionAsync(selection, token, originalSourceCallbackScope).ConfigureAwait(false);
        if (current.Snapshot.OwnerBinding != before.Snapshot.OwnerBinding ||
            current.ContextId != before.ContextId || current.Snapshot.ExecutionId != before.Snapshot.ExecutionId)
            throw new UnauthorizedAccessException("The original task changed while its event history was read.");
        var rows = page.Rows.Select(row => row with
        {
            Event = row.Event with
            {
                SafeMetadata = row.Event.SafeMetadata is null ? null :
                    new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
                        new Dictionary<string, string>(row.Event.SafeMetadata, StringComparer.Ordinal))
            }
        }).ToArray();
        return new(current, Array.AsReadOnly(rows), page.NextBeforeSequence is { } after
            ? new TaskContextEventCursor(this, selection, filter, after) : null, cursor is null);
    }
}
