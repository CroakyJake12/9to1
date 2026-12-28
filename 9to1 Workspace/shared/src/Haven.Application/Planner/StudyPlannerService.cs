/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Application/Planner/StudyPlannerService.cs, in the Application layer.
 * What: Implements Study assignment workflows by linking Study context to canonical PlannerTask records.
 * How: Subject/lesson ownership is validated through IContainerRepository; task state is created and mutated only through IPlannerRepository.
 * Why: A Study assignment should be the same task/deadline the user sees in Plan, not a duplicated record.
 * Maintenance: Do not introduce assignment persistence here; reserved task metadata is only a relationship marker.
 */

using Haven.Core;

namespace Haven.Application;

public sealed class StudyPlannerService(
    IPlannerRepository planner,
    IContainerRepository containers,
    IPlannerAvailabilityService availability) : IStudyPlannerService, IStudyPlannerCapturedOperations
{
    public Task<IReadOnlyList<PlannerCollection>> ReadActiveListsAsync(CancellationToken cancellationToken) =>
        planner.GetCollectionsAsync(includeArchived: false, cancellationToken);

    public Task<PlannerStudyAssignment> CreateAsync(StudyPlanAssignmentDraft draft, DateTimeOffset now, CancellationToken cancellationToken) =>
        CreateCoreAsync(draft, null, now, cancellationToken);

    public Task<PlannerStudyAssignment> CreateCapturedAsync(StudyPlanAssignmentDraft draft, PlannerCollection destination,
        DateTimeOffset now, CancellationToken cancellationToken) =>
        CreateCoreAsync(draft, destination, now, cancellationToken);

    private async Task<PlannerStudyAssignment> CreateCoreAsync(StudyPlanAssignmentDraft draft, PlannerCollection? captured,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ValidateDraft(draft);
        await ValidateContextAsync(draft.SubjectId, draft.LessonId, cancellationToken).ConfigureAwait(false);
        var destination = await DemandActiveDestinationAsync(draft.CollectionId, captured, cancellationToken).ConfigureAwait(false);
        return await PersistAssignmentAsync(draft, destination, now, cancellationToken).ConfigureAwait(false);
    }

    public Task<PlannerStudyAssignment> ScheduleRevisionAsync(StudyRevisionScheduleRequest request,
        DateTimeOffset now, CancellationToken cancellationToken) =>
        ScheduleRevisionCoreAsync(request, null, now, cancellationToken);

    public Task<PlannerStudyAssignment> ScheduleCapturedRevisionAsync(StudyRevisionScheduleRequest request, PlannerCollection destination,
        DateTimeOffset now, CancellationToken cancellationToken) =>
        ScheduleRevisionCoreAsync(request, destination, now, cancellationToken);

    private async Task<PlannerStudyAssignment> ScheduleRevisionCoreAsync(StudyRevisionScheduleRequest request, PlannerCollection? captured,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SubjectId == Guid.Empty) throw new ArgumentException("Study subject ID is required.", nameof(request));
        if (request.CollectionId == Guid.Empty) throw new ArgumentException("Plan collection ID is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Title)) throw new ArgumentException("Revision title is required.", nameof(request));
        if (request.DurationMinutes <= 0) throw new ArgumentOutOfRangeException(nameof(request), "Revision duration must be positive.");
        if (request.WindowEnd <= request.WindowStart) throw new ArgumentException("Revision scheduling window must have a positive duration.", nameof(request));
        if (request.DueAt is { } deadline && deadline <= request.WindowStart)
            throw new ArgumentException("Revision deadline must be after the scheduling window starts.", nameof(request));

        var timeZoneId = string.IsNullOrWhiteSpace(request.TimeZoneId) ? "UTC" : request.TimeZoneId.Trim();
        _ = PlannerDayTimeline.GetDayBounds(request.WindowStart, timeZoneId);
        await ValidateContextAsync(request.SubjectId, request.LessonId, cancellationToken).ConfigureAwait(false);
        var destination = await DemandActiveDestinationAsync(request.CollectionId, captured, cancellationToken).ConfigureAwait(false);

        var required = TimeSpan.FromMinutes(request.DurationMinutes);
        var effectiveWindowEnd = request.DueAt is { } dueAt && dueAt < request.WindowEnd ? dueAt : request.WindowEnd;
        var cursor = request.WindowStart;
        while (cursor < effectiveWindowEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (_, dayEnd) = PlannerDayTimeline.GetDayBounds(cursor, timeZoneId);
            var searchEnd = effectiveWindowEnd < dayEnd ? effectiveWindowEnd : dayEnd;
            if (cursor < searchEnd)
            {
                var free = await availability.GetFreeWindowsAsync(
                    cursor,
                    now,
                    timeZoneId,
                    cursor,
                    searchEnd,
                    required,
                    cancellationToken).ConfigureAwait(false);
                var slot = free.FirstOrDefault();
                if (slot is not null)
                {
                    var draft = new StudyPlanAssignmentDraft(
                        request.SubjectId,
                        request.LessonId,
                        request.CollectionId,
                        request.Title,
                        request.Notes,
                        request.DueAt,
                        request.ReminderAt,
                        request.DurationMinutes,
                        request.Priority,
                        slot.StartsAt,
                        timeZoneId);
                    ValidateDraft(draft);
                    // Revalidate the Study relationship before persistence after
                    // a potentially lengthy free-window search. The captured
                    // list and task mutation still settle in one transaction.
                    await ValidateContextAsync(draft.SubjectId, draft.LessonId, cancellationToken).ConfigureAwait(false);
                    return await PersistAssignmentAsync(draft, destination, now, cancellationToken).ConfigureAwait(false);
                }
            }

            if (dayEnd <= cursor) break;
            cursor = dayEnd;
        }

        throw new InvalidOperationException("No Plan free window can fit this revision session before the requested deadline.");
    }

    private async Task<PlannerCollection> DemandActiveDestinationAsync(Guid collectionId, PlannerCollection? captured,
        CancellationToken token)
    {
        var current = (await ReadActiveListsAsync(token).ConfigureAwait(false))
            .SingleOrDefault(list => list.Id == collectionId && !list.IsArchived);
        if (current is null || captured is not null && current != captured)
            throw new InvalidOperationException("Choose a current active Plan list. Refresh Study before saving.");
        return captured ?? current;
    }

    private async Task<PlannerStudyAssignment> PersistAssignmentAsync(
        StudyPlanAssignmentDraft draft, PlannerCollection destination, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var task = await PlannerTaskOperations.SaveAtAsync(planner, null, destination,
            PlannerTaskDraft.New(draft.CollectionId, draft.Title, string.IsNullOrWhiteSpace(draft.TimeZoneId) ? "UTC" : draft.TimeZoneId.Trim()) with
            {
                Notes = draft.Notes?.Trim() ?? string.Empty,
                Priority = draft.Priority, Status = PlannerTaskStatus.Planned,
                TagsJson = PlannerStudyAssignmentTags.Attach("[]", draft.SubjectId, draft.LessonId),
                EstimatedMinutes = draft.EstimatedMinutes, StartsAt = draft.StartsAt,
                DueAt = draft.DueAt, ReminderAt = draft.ReminderAt
            }, PlannerTaskListPolicy.ActiveOnly, now, cancellationToken).ConfigureAwait(false);
        return new(new PlannerStudyLink(draft.SubjectId, draft.LessonId), task);
    }

    private static void ValidateDraft(StudyPlanAssignmentDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.SubjectId == Guid.Empty) throw new ArgumentException("Study subject ID is required.", nameof(draft));
        if (draft.CollectionId == Guid.Empty) throw new ArgumentException("Plan collection ID is required.", nameof(draft));
        if (string.IsNullOrWhiteSpace(draft.Title)) throw new ArgumentException("Assignment title is required.", nameof(draft));
        if (draft.EstimatedMinutes < 0) throw new ArgumentException("Estimated minutes cannot be negative.", nameof(draft));
        if (draft.StartsAt is not null && draft.DueAt is not null && draft.DueAt < draft.StartsAt)
            throw new ArgumentException("Assignment due time cannot be before its start.", nameof(draft));
    }

    public async Task<PlannerStudyAssignment> LinkExistingAsync(
        Guid planTaskId,
        Guid subjectId,
        Guid? lessonId,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        if (planTaskId == Guid.Empty) throw new ArgumentException("Plan task ID is required.", nameof(planTaskId));
        await ValidateContextAsync(subjectId, lessonId, cancellationToken).ConfigureAwait(false);
        var target = await ReadTaskTargetAsync(planTaskId, cancellationToken).ConfigureAwait(false);
        var updated = await PlannerTaskOperations.ReviseCapturedAsync(planner, target, target.Task with
        {
            TagsJson = PlannerStudyAssignmentTags.Attach(target.Task.TagsJson, subjectId, lessonId),
            UpdatedAt = updatedAt
        }, PlannerTaskListPolicy.IncludeArchived, cancellationToken).ConfigureAwait(false);
        return new(new PlannerStudyLink(subjectId, lessonId), updated);
    }

    public async Task<IReadOnlyList<PlannerStudyAssignment>> GetAssignmentsAsync(
        Guid subjectId,
        bool includeCompleted,
        CancellationToken cancellationToken)
    {
        if (subjectId == Guid.Empty) throw new ArgumentException("Study subject ID is required.", nameof(subjectId));
        var tasks = await planner.GetTasksAsync(new PlannerTaskQuery(IncludeCompleted: includeCompleted), cancellationToken).ConfigureAwait(false);
        return tasks
            .Select(task => PlannerStudyAssignmentTags.TryRead(task.TagsJson, out var link)
                ? new PlannerStudyAssignment(link, task)
                : null)
            .Where(item => item is not null && item.Link.SubjectId == subjectId)
            .Select(item => item!)
            .OrderBy(item => item.Task.DueAt ?? item.Task.StartsAt ?? DateTimeOffset.MaxValue)
            .ThenBy(item => item.Task.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private async Task<PlannerTaskTarget> ReadTaskTargetAsync(Guid planTaskId, CancellationToken token) =>
        await PlannerTaskTargets.ReadAsync(planner, planTaskId, includeArchived: true, token).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The Plan task or its list no longer exists.");

    private static StudyAssignmentTarget DemandAssignment(PlannerTaskTarget target)
    {
        if (!PlannerStudyAssignmentTags.TryRead(target.Task.TagsJson, out var link))
            throw new InvalidOperationException("The Plan task is not linked to a Study assignment.");
        return new(link, target);
    }

    private static void DemandLink(StudyAssignmentTarget target)
    {
        if (DemandAssignment(target.Task).Link != target.Link)
            throw new InvalidOperationException("The Study assignment link changed. Refresh Study first.");
    }

    public async Task<StudyAssignmentTarget> CaptureAssignmentAsync(PlannerStudyAssignment rendered,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rendered);
        var current = DemandAssignment(await ReadTaskTargetAsync(rendered.PlanTaskId, cancellationToken).ConfigureAwait(false));
        if (current.Link != rendered.Link || current.Task.Task != rendered.Task)
            throw new InvalidOperationException("This Study assignment changed. Refresh Study before editing it.");
        await ValidateContextAsync(current.Link.SubjectId, current.Link.LessonId, cancellationToken).ConfigureAwait(false);
        return current;
    }

    public async Task<PlannerStudyAssignment> UpdateDeadlineAsync(Guid planTaskId, DateTimeOffset? dueAt,
        DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        var target = DemandAssignment(await ReadTaskTargetAsync(planTaskId, cancellationToken).ConfigureAwait(false));
        return await UpdateDeadlineCoreAsync(target, dueAt, updatedAt, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlannerStudyAssignment> UpdateCapturedDeadlineAsync(StudyAssignmentTarget target, DateTimeOffset? dueAt,
        DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        DemandLink(target);
        await ValidateContextAsync(target.Link.SubjectId, target.Link.LessonId, cancellationToken).ConfigureAwait(false);
        return await UpdateDeadlineCoreAsync(target, dueAt, updatedAt, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PlannerStudyAssignment> UpdateDeadlineCoreAsync(StudyAssignmentTarget target, DateTimeOffset? dueAt,
        DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        var task = target.Task.Task;
        if (task.StartsAt is { } startsAt && dueAt is { } deadline && deadline < startsAt)
            throw new ArgumentException("Assignment due time cannot be before its start.", nameof(dueAt));
        // Legacy Study can still inspect/mutate its linked archived records by
        // explicit address; no new assignments are admitted to archived lists.
        var updated = await PlannerTaskOperations.ReviseCapturedAsync(planner, target.Task,
            task with { DueAt = dueAt, UpdatedAt = updatedAt }, PlannerTaskListPolicy.IncludeArchived,
            cancellationToken).ConfigureAwait(false);
        return new(target.Link, updated);
    }

    public async Task<PlannerStudyAssignment> CompleteAsync(Guid planTaskId, DateTimeOffset completedAt, CancellationToken cancellationToken)
    {
        var target = DemandAssignment(await ReadTaskTargetAsync(planTaskId, cancellationToken).ConfigureAwait(false));
        return await CompleteCoreAsync(target, completedAt, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlannerStudyAssignment> CompleteCapturedAsync(StudyAssignmentTarget target, DateTimeOffset completedAt,
        CancellationToken cancellationToken)
    {
        DemandLink(target);
        await ValidateContextAsync(target.Link.SubjectId, target.Link.LessonId, cancellationToken).ConfigureAwait(false);
        return await CompleteCoreAsync(target, completedAt, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PlannerStudyAssignment> CompleteCoreAsync(StudyAssignmentTarget target, DateTimeOffset completedAt,
        CancellationToken cancellationToken)
    {
        var updated = await PlannerTaskOperations.CompleteAtAsync(planner, target.Task, completedAt,
            PlannerTaskListPolicy.IncludeArchived, cancellationToken).ConfigureAwait(false);
        return new(target.Link, updated);
    }

    public async Task UnlinkAsync(Guid planTaskId, DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        var target = await ReadTaskTargetAsync(planTaskId, cancellationToken).ConfigureAwait(false);
        if (!PlannerStudyAssignmentTags.TryRead(target.Task.TagsJson, out _)) return;
        await PlannerTaskOperations.ReviseCapturedAsync(planner, target, target.Task with
        {
            TagsJson = PlannerStudyAssignmentTags.Detach(target.Task.TagsJson),
            UpdatedAt = updatedAt
        }, PlannerTaskListPolicy.IncludeArchived, cancellationToken).ConfigureAwait(false);
    }

    private async Task ValidateContextAsync(Guid subjectId, Guid? lessonId, CancellationToken cancellationToken)
    {
        if (subjectId == Guid.Empty) throw new ArgumentException("Study subject ID is required.", nameof(subjectId));
        if (lessonId == Guid.Empty) throw new ArgumentException("Study lesson ID cannot be empty.", nameof(lessonId));

        var subjects = await containers.GetByModeAsync(HavenMode.Study, cancellationToken).ConfigureAwait(false);
        if (!subjects.Any(subject => subject.Id == subjectId))
            throw new InvalidOperationException("The Study subject does not exist or is archived.");
        if (lessonId is null) return;

        var lessons = await containers.GetLessonsAsync(subjectId, cancellationToken).ConfigureAwait(false);
        if (!lessons.Any(lesson => lesson.Id == lessonId.Value))
            throw new InvalidOperationException("The Study lesson does not belong to the selected subject.");
    }
}
