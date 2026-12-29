using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Study;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    private static StudyWorkspaceRow StudyPlanningRow(long generation, ContainerDefinition subject, Lesson? topic,
        PlannerStudyAssignment assignment, PlannerCollection? activeList, bool validLink, bool supported)
    {
        var task = assignment.Task;
        var details = new List<string> { subject.Name };
        if (topic is not null) details.Add(topic.Name);
        details.Add(task.Status == PlannerTaskStatus.InProgress ? "In progress" : task.Status.ToString());
        if (task.StartsAt is { } start) details.Add("Scheduled " + DisplayStudyPlanTime(start, task.TimeZoneId));
        details.Add(task.DueAt is { } due ? "Due " + DisplayStudyPlanTime(due, task.TimeZoneId) : "No deadline");
        if (!validLink) details.Add("Linked topic unavailable");
        if (supported && activeList is null) details.Add("Archived or unavailable list · read only");
        else if (activeList is not null) details.Add(activeList.Name);
        var canEdit = supported && activeList is not null && validLink && task.Status != PlannerTaskStatus.Cancelled;
        StudyWorkspaceIntent Edit(StudyWorkspaceRoute route) => new(generation, route, subject.Id, assignment.Link.LessonId)
            { OriginalSubject = subject, OriginalTopic = topic, OriginalAssignment = assignment, OriginalList = activeList };
        return new(task.Id.ToString("N"), task.Title, string.Join(" · ", details), "Start linked Study session",
            validLink ? new(generation, StudyWorkspaceRoute.StartSession, subject.Id, assignment.Link.LessonId) : null)
        {
            EditDeadline = canEdit ? Edit(StudyWorkspaceRoute.PlanDeadline) : null,
            CompleteAssignment = canEdit && task.Status != PlannerTaskStatus.Completed ? Edit(StudyWorkspaceRoute.PlanComplete) : null
        };
    }

    private static string DisplayStudyPlanTime(DateTimeOffset instant, string zoneId)
    {
        try { return TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById(zoneId)).ToString("g"); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        { return instant.ToString("g") + $" ({instant:zzz})"; }
    }

    // All actions run through the original Study session's command serial and
    // authority. The captured service still owns the actual task/list CAS,
    // relationship validation, scheduling, completion and durable transaction.
    private async Task ExecuteStudyPlanningAsync(StudyWorkspaceView owner, StudyAuthority authority,
        StudyPlanningRequest request, CancellationToken token)
    {
        async Task DemandCurrent()
        {
            await DemandStudyAuthorityAsync(authority, token);
            if (!IsStudyMountedCurrent() || !ReferenceEquals(_studyPage, owner) ||
                request.Intent.Generation != _studyGeneration || !owner.OwnsPlanning(request))
                throw new SpacesWorkspaceActionRefusal("The original Study task editor changed. Your draft is retained.");
        }
        try
        {
            await DemandCurrent();
            if (_services.GetRequiredService<IStudyPlannerService>() is not IStudyPlannerCapturedOperations captured)
                throw new SpacesWorkspaceActionRefusal("Safe Study task editing is unavailable in this workspace.");
            var repository = _services.GetRequiredService<IContainerRepository>();
            async Task DemandStudyContext(ContainerDefinition subject, Lesson? topic)
            {
                if (subject.Mode != HavenMode.Study || subject.IsArchived ||
                    (await repository.GetByModeAsync(HavenMode.Study, token)).SingleOrDefault(item => item.Id == subject.Id) != subject ||
                    (topic is not null && (topic.SubjectId != subject.Id ||
                        (await repository.GetLessonsAsync(subject.Id, token)).SingleOrDefault(item => item.Id == topic.Id) != topic)))
                    throw new SpacesWorkspaceActionRefusal("The selected Study subject or topic changed. Refresh Study before saving.");
            }
            PlannerStudyAssignment saved;
            switch (request.Intent.Route)
            {
                case StudyWorkspaceRoute.PlanAssignment:
                case StudyWorkspaceRoute.PlanRevision:
                {
                    var subject = request.Subject?.Subject ?? throw new SpacesWorkspaceActionRefusal("Select the original Study subject.");
                    var list = request.List ?? throw new SpacesWorkspaceActionRefusal("Select an active Planner list.");
                    await DemandStudyContext(subject, request.Topic);
                    await DemandCurrent();
                    if (request.Intent.Route == StudyWorkspaceRoute.PlanAssignment && request.Assignment is { } draft &&
                        request.Revision is null && draft.SubjectId == subject.Id && draft.LessonId == request.Topic?.Id &&
                        draft.CollectionId == list.Id && !list.IsArchived)
                        saved = await captured.CreateCapturedAsync(draft, list, request.RequestedAt, token);
                    else if (request.Intent.Route == StudyWorkspaceRoute.PlanRevision && request.Revision is { } revision &&
                        request.Assignment is null && revision.SubjectId == subject.Id && revision.LessonId == request.Topic?.Id &&
                        revision.CollectionId == list.Id && !list.IsArchived)
                        saved = await captured.ScheduleCapturedRevisionAsync(revision, list, request.RequestedAt, token);
                    else throw new SpacesWorkspaceActionRefusal("The Study task does not match its selected subject, topic and active list.");
                    break;
                }
                case StudyWorkspaceRoute.PlanDeadline:
                case StudyWorkspaceRoute.PlanComplete:
                {
                    if (request.Intent.OriginalSubject is not { } subject || request.Intent.OriginalAssignment is not { } assignment ||
                        request.Target is not { } expected || expected.Task.Collection.IsArchived ||
                        expected.Link.SubjectId != subject.Id || expected.Link.LessonId != request.Intent.OriginalTopic?.Id)
                        throw new SpacesWorkspaceActionRefusal("Refresh the original Study assignment before editing.");
                    await DemandStudyContext(subject, request.Intent.OriginalTopic);
                    var target = await captured.CaptureAssignmentAsync(assignment, token);
                    if (target != expected || target.Task.Collection.IsArchived)
                        throw new SpacesWorkspaceActionRefusal("The assignment or its list changed. Close and refresh Study before editing.");
                    await DemandCurrent();
                    if (request.Intent.Route == StudyWorkspaceRoute.PlanComplete)
                    {
                        if (target.Task.Task.Status is PlannerTaskStatus.Completed or PlannerTaskStatus.Cancelled)
                            throw new SpacesWorkspaceActionRefusal("This task is no longer awaiting completion.");
                        saved = await captured.CompleteCapturedAsync(target, request.RequestedAt, token);
                    }
                    else saved = await captured.UpdateCapturedDeadlineAsync(target, request.Deadline, request.RequestedAt, token);
                    break;
                }
                default: throw new SpacesWorkspaceActionRefusal("This Study task action is not supported.");
            }
            // Once the service acknowledges the durable operation, clear the
            // exact pending draft before any further await. A failed refresh
            // must never invite another create or repeated completion.
            owner.AcknowledgePlanning(request, saved);
            try
            {
                await DemandStudyAuthorityAsync(authority, token);
                if (!IsStudyMountedCurrent() || !ReferenceEquals(_studyPage, owner))
                    throw new SpacesWorkspaceActionRefusal("Study changed while the task was saved.");
                await OpenStudyWorkspaceAsync(StudyWorkspaceRoute.Planner, null, token);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or OperationCanceledException or System.Data.Common.DbException)
            { owner.ReportPlanningFailure(request, "Task saved. Refresh Study to see the current list: " + error.Message); }
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or FormatException)
        { owner.ReportPlanningFailure(request, error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or System.Data.Common.DbException)
        { owner.ReportPlanningFailure(request, "Saving was interrupted. Close and refresh Study to check the result before trying again: " + error.Message, true); }
    }
}
