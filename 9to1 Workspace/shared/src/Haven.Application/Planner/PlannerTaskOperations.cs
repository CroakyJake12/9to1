using Haven.Core;

namespace Haven.Application;

/// <summary>Compatibility policy is explicit: the canonical editor only operates
/// on active lists, while the retained legacy editor can inspect/edit an archived
/// list. Neither policy supplies profile admission or permissions.</summary>
public enum PlannerTaskListPolicy { ActiveOnly, IncludeArchived }
public enum PlannerTaskChildDeletion { RequireNoChildren, DetachChildren }

/// <summary>Task fields editable by one or more presentations. A caller editing
/// existing material starts from that exact task; unexposed metadata is retained.
/// </summary>
public sealed record PlannerTaskDraft(Guid CollectionId, Guid? ParentTaskId, string Title, string Notes,
    PlannerPriority Priority, PlannerTaskStatus Status, string TagsJson, int? EstimatedMinutes,
    DateTimeOffset? StartsAt, DateTimeOffset? DueAt, string? RecurrenceRule, DateTimeOffset? ReminderAt,
    int SortOrder, string TimeZoneId)
{
    public static PlannerTaskDraft FromTask(PlannerTask task) => new(task.CollectionId, task.ParentTaskId,
        task.Title, task.Notes, task.Priority, task.Status, task.TagsJson, task.EstimatedMinutes,
        task.StartsAt, task.DueAt, task.RecurrenceRule, task.ReminderAt, task.SortOrder, task.TimeZoneId);

    public static PlannerTaskDraft New(Guid collectionId, string title, string timezone) =>
        new(collectionId, null, title, string.Empty, PlannerPriority.None, PlannerTaskStatus.Inbox, "[]",
            null, null, null, null, null, 0, timezone);
}

/// <summary>Exact captured records for an atomic mutation in the already-admitted
/// Planner repository. A completed edit may need the existing recurring-task
/// completion workflow in the same transaction rather than two independent writes.</summary>
public sealed record PlannerTaskMutation(PlannerTaskTarget? Expected, PlannerCollection Destination,
    PlannerTask Candidate, PlannerTaskListPolicy ListPolicy, bool CompleteAfterSave,
    PlannerTask? ExpectedParent = null)
{
    // Explicit captured completion instant (used when no edit precedes the
    // completion). Keep the public positional constructor and existing editor
    // behavior intact. The repository refuses unrelated candidate changes.
    public DateTimeOffset? CompletionAt { get; init; }
}
public sealed record PlannerTaskRemoval(PlannerTaskTarget Expected, PlannerTaskListPolicy ListPolicy,
    PlannerTaskChildDeletion ChildPolicy);

/// <summary>Additional capability of the authoritative task repository. Existing
/// IPlannerRepository ABI stays intact; callers must not simulate a transaction
/// with separate public Get/Upsert/Complete calls if this capability is absent.</summary>
public interface IPlannerTaskMutationRepository
{
    Task<PlannerTask> CommitTaskMutationAsync(PlannerTaskMutation mutation, CancellationToken cancellationToken);
    Task RemoveTaskMutationAsync(PlannerTaskRemoval removal, CancellationToken cancellationToken);
}

/// <summary>Shared local Planner edit lifecycle. Presentations keep their visible
/// field validation, selection, confirmations and admission, while this owner
/// determines identity, revision, completion state, and persistence semantics.</summary>
public static class PlannerTaskOperations
{
    private static IPlannerTaskMutationRepository DemandAtomic(IPlannerRepository repository) =>
        repository as IPlannerTaskMutationRepository ??
        throw new InvalidOperationException("The current Planner store does not support safe task mutations.");

    public static Task<PlannerTask> SaveAsync(IPlannerRepository repository, PlannerTaskTarget? expected,
        PlannerCollection destination, PlannerTaskDraft draft, PlannerTaskListPolicy listPolicy,
        CancellationToken token, PlannerTask? expectedParent = null) =>
        SaveAtAsync(repository, expected, destination, draft, listPolicy, DateTimeOffset.UtcNow, token, expectedParent);

    internal static Task<PlannerTask> SaveAtAsync(IPlannerRepository repository, PlannerTaskTarget? expected,
        PlannerCollection destination, PlannerTaskDraft draft, PlannerTaskListPolicy listPolicy,
        DateTimeOffset now, CancellationToken token, PlannerTask? expectedParent = null)
    {
        token.ThrowIfCancellationRequested();
        if (destination.Id == Guid.Empty || draft.CollectionId != destination.Id)
            throw new InvalidOperationException("Choose the current task list.");
        if (!Enum.IsDefined(draft.Status) || !Enum.IsDefined(draft.Priority) || !Enum.IsDefined(listPolicy))
            throw new ArgumentException("Choose a supported task status, priority and list.");
        var original = expected?.Task;
        if (original is not null && expected!.Collection.Id != original.CollectionId)
            throw new InvalidOperationException("The selected task list changed.");
        var complete = draft.Status == PlannerTaskStatus.Completed && original?.Status != PlannerTaskStatus.Completed;
        var candidate = new PlannerTask(original?.Id ?? Guid.NewGuid(), destination.Id, draft.ParentTaskId,
            draft.Title.Trim(), draft.Notes, draft.Priority,
            complete ? original?.Status ?? PlannerTaskStatus.Inbox : draft.Status,
            draft.TagsJson, draft.EstimatedMinutes, draft.StartsAt, draft.DueAt, draft.RecurrenceRule,
            draft.ReminderAt, draft.Status == PlannerTaskStatus.Completed && !complete ? original?.CompletedAt : null,
            draft.SortOrder, original?.CreatedAt ?? now, now, draft.TimeZoneId);
        return DemandAtomic(repository).CommitTaskMutationAsync(
            new(expected, destination, candidate, listPolicy, complete, expectedParent), token);
    }

    // Study linkage/deadline edits retain the complete captured task (including
    // fields that are not exposed in Study). Existing identity, list, status and
    // completion history cannot change through this metadata operation.
    internal static Task<PlannerTask> ReviseCapturedAsync(IPlannerRepository repository,
        PlannerTaskTarget expected, PlannerTask candidate, PlannerTaskListPolicy policy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var previous = expected.Task;
        if (candidate.Id != previous.Id || candidate.CollectionId != previous.CollectionId ||
            candidate.Status != previous.Status || candidate.CompletedAt != previous.CompletedAt ||
            candidate.CreatedAt != previous.CreatedAt || expected.Collection.Id != previous.CollectionId)
            throw new InvalidOperationException("That task metadata edit no longer has a valid target.");
        return DemandAtomic(repository).CommitTaskMutationAsync(
            new(expected, expected.Collection, candidate, policy, false), token);
    }

    // An explicit completion (without a preceding edit) uses the same repository
    // transaction and occurrence-history algorithm, with the caller's original
    // clock. A replay must not upsert a new revision before the history check.
    internal static Task<PlannerTask> CompleteAtAsync(IPlannerRepository repository,
        PlannerTaskTarget expected, DateTimeOffset completedAt, PlannerTaskListPolicy policy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var complete = expected.Task.Status != PlannerTaskStatus.Completed;
        return DemandAtomic(repository).CommitTaskMutationAsync(
            new(expected, expected.Collection, expected.Task, policy, complete)
            { CompletionAt = complete ? completedAt : null }, token);
    }

    public static Task<PlannerTask> SetStatusAsync(IPlannerRepository repository, PlannerTaskTarget expected,
        PlannerTaskStatus status, PlannerTaskListPolicy listPolicy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (status == expected.Task.Status)
            return DemandAtomic(repository).CommitTaskMutationAsync(
                new(expected, expected.Collection, expected.Task, listPolicy, false), token);
        return SaveAsync(repository, expected, expected.Collection,
            PlannerTaskDraft.FromTask(expected.Task) with { Status = status }, listPolicy, token);
    }

    public static Task<PlannerTask> ToggleCompletionAsync(IPlannerRepository repository, PlannerTaskTarget expected,
        PlannerTaskListPolicy listPolicy, CancellationToken token) => SetStatusAsync(repository, expected,
        expected.Task.Status == PlannerTaskStatus.Completed
            ? expected.Task.StartsAt is null ? PlannerTaskStatus.Inbox : PlannerTaskStatus.Planned
            : PlannerTaskStatus.Completed, listPolicy, token);

    /// <summary>Legacy day drag moves a deadline (and a pre-existing relative
    /// work start), not a separate calendar event. The typed task id, list,
    /// recurrence, estimate, timezone and history remain in the same row.</summary>
    public static Task<PlannerTask> MoveDeadlineAsync(IPlannerRepository repository, PlannerTaskTarget expected,
        DateOnly targetDate, TimeZoneInfo displayZone, PlannerTaskListPolicy listPolicy, CancellationToken token)
    {
        var task = expected.Task;
        var time = task.DueAt is { } originalDue
            ? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(originalDue, displayZone).DateTime)
            : new TimeOnly(17, 0);
        var dueAt = PlannerScheduleTimes.AtLocal(targetDate, time, displayZone);
        var startsAt = task.StartsAt is { } start && task.DueAt is { } oldDue
            ? dueAt - (oldDue - start) : task.StartsAt;
        return SaveAsync(repository, expected, expected.Collection, PlannerTaskDraft.FromTask(task) with
        { StartsAt = startsAt, DueAt = dueAt, Status = PlannerTaskStatus.Planned }, listPolicy, token);
    }

    public static Task DeleteAsync(IPlannerRepository repository, PlannerTaskTarget expected, PlannerTaskListPolicy listPolicy,
        PlannerTaskChildDeletion childPolicy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return DemandAtomic(repository).RemoveTaskMutationAsync(new(expected, listPolicy, childPolicy), token);
    }
}
