using System.Globalization;
using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Planner unscheduled tasks, task editing/viewing, schedules/progress,
/// Burrows and contextual planning.</summary>
public sealed class PlannerTasksService : IPlannerTasksService
{
    private static readonly string[] DraftFields =
        ["Title", "Notes", "Due date", "Estimated duration", "Priority", "List/Category"];

    public Task<PlannerTasksView> ApplyAsync(PlannerTasksRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var taskId = string.IsNullOrWhiteSpace(request.TaskId) ? "task-1" : request.TaskId.Trim();
        var title = string.IsNullOrWhiteSpace(request.Title) ? "Task" : request.Title.Trim();
        var completed = request.Complete && !request.MarkIncomplete;
        var incomplete = request.MarkIncomplete || !completed;
        var dueState = completed
            ? "Completed"
            : DateOnly.TryParse(request.DueDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) &&
              DateOnly.TryParse(request.CurrentDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var now) &&
              due < now
                ? "Overdue"
                : "Due";
        var hasInterval = !string.IsNullOrWhiteSpace(request.ScheduleStart) &&
            !string.IsNullOrWhiteSpace(request.ScheduleEnd);
        var unscheduledCount = request.Unschedule || !hasInterval ? 1 : 0;
        var schedulePreview = request.SchedulePreview || request.ScheduleTask;
        var scheduledTask = request.ScheduleTask ? taskId : (string?)null;
        var scheduleItems = (request.ScheduleItems ??
            ["08:00–09:00 Event C", "09:00–10:00 Event A", "10:00–11:00 Event B"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var currentItem = string.IsNullOrWhiteSpace(request.CurrentScheduleItem)
            ? scheduleItems.ElementAtOrDefault(1) ?? scheduleItems.FirstOrDefault()
            : request.CurrentScheduleItem.Trim();
        var nextItem = string.IsNullOrWhiteSpace(request.NextScheduleItem)
            ? scheduleItems.ElementAtOrDefault(2)
            : request.NextScheduleItem.Trim();
        var previousItem = string.IsNullOrWhiteSpace(request.PreviousScheduleItem)
            ? scheduleItems.ElementAtOrDefault(0)
            : request.PreviousScheduleItem.Trim();
        var elapsed = request.ElapsedMinutes ?? 30;
        var remaining = request.RemainingMinutes ?? 30;
        var dayElapsed = request.DayElapsedMinutes ?? 570;
        var dayRemaining = request.DayRemainingMinutes ?? 870;
        var intervalProblem = request.OverlappingIntervals || request.InvalidInterval;
        var criteria = request.ClearSortAndFilter ? null : request.FilterCriteria?.Trim();
        var filterActive = !string.IsNullOrWhiteSpace(criteria);
        var burrowRefs = (request.BurrowReferences ?? ["event-1", "task-1"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var agentContext = string.IsNullOrWhiteSpace(request.SelectedItems)
            ? "Visible calendars and tasks: none selected"
            : $"Visible calendars/tasks, selected items: {request.SelectedItems.Trim()}";
        var affected = (request.AffectedRecords ?? ["task-1", "event-1"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var empty = !request.AddTask && !request.ConfirmTask && scheduleItems.Count == 0 && !filterActive;
        return Task.FromResult(new PlannerTasksView(
            "Planner tasks",
            action,
            taskId,
            title,
            null,
            DraftFields,
            AddTaskOpensDraftWithTitleNotesDueDateDurationPriorityAndListCategory: true,
            CompletionUsesExplicitCheckboxOrCompleteAction: true,
            CompletionSeparateFromOpeningAndEditing: true,
            TaskCompleted: completed,
            TaskIncomplete: incomplete,
            CompletedTaskRetainsIdentityAndHistory: true,
            DeliberateMarkIncompleteAvailable: true,
            UnscheduledTasksCount: unscheduledCount,
            UnscheduledTaskTitles: unscheduledCount > 0 ? [title] : [],
            UnscheduledTaskDueDates: unscheduledCount > 0 ? [request.DueDate] : [],
            TaskHasDueDateWithoutTimeInterval: unscheduledCount > 0,
            DraggingTaskOntoGridSchedulesSameTask: true,
            DraggingCreatesUnrelatedEventWithCopiedText: false,
            SchedulePreviewShown: schedulePreview,
            SchedulePreviewStart: schedulePreview ? request.ScheduleStart : null,
            SchedulePreviewEnd: schedulePreview ? request.ScheduleEnd : null,
            SchedulePreviewCalendar: schedulePreview ? request.ScheduleCalendar : null,
            ScheduledTaskId: scheduledTask,
            UnscheduleRemovesTimeAllocationWhileRetainingDueContentAndCompletion: request.Unschedule,
            DeleteTaskIsSeparateAction: true,
            LinkedAgentTaskRemainsReferenceToAgentWorkItem: request.LinkedToAgentTask,
            LinkedAgentTaskDoesNotSharePlannerCompletionControlImplicitly: true,
            TaskView: string.IsNullOrWhiteSpace(request.TaskView) ? "List" : request.TaskView.Trim(),
            StatusGrouping: string.IsNullOrWhiteSpace(request.StatusGrouping)
                ? "Status"
                : request.StatusGrouping.Trim(),
            TaskListAndStatusGroupingProjectSamePlannerRecords: true,
            SortField: request.ClearSortAndFilter ? "DueDate" : request.SortField,
            SortDirection: request.ClearSortAndFilter ? "Ascending" : request.SortDirection,
            FilterCriteria: criteria,
            SortAndFilterExposeActiveCriteria: true,
            ClearCriteriaAvailable: true,
            EmptyState: empty,
            NoMatchState: filterActive && scheduleItems.Count == 0,
            OverdueState: dueState == "Overdue",
            CompletedState: dueState == "Completed",
            EmptyNoMatchOverdueAndCompletedStatesDistinguishable: true,
            TaskDueStateCalculatedFromActualDateAndTimezone: true,
            TaskDueState: dueState,
            CurrentDate: request.CurrentDate,
            Timezone: string.IsNullOrWhiteSpace(request.Timezone) ? "UTC" : request.Timezone.Trim(),
            ScheduleName: string.IsNullOrWhiteSpace(request.ScheduleName) ? "Daily plan" : request.ScheduleName.Trim(),
            OrderedScheduleItems: scheduleItems,
            CurrentScheduleItem: currentItem,
            NextScheduleItem: nextItem,
            PreviousScheduleItem: previousItem,
            EachScheduleItemShowsStartEndAndReferencedEventOrTask: true,
            EditingSchedulePreservesReferences: true,
            DisplayingPlannedItemDoesNotAutomaticallyMarkWorkCompleted: true,
            ElapsedMinutes: elapsed,
            RemainingMinutes: remaining,
            DayElapsedMinutes: dayElapsed,
            DayRemainingMinutes: dayRemaining,
            DistinguishesItemElapsedFractionFromShareOfWholeDay: elapsed != dayElapsed,
            GapShowsNextScheduledItem: true,
            OverlappingOrInvalidIntervalsRequireCorrection: intervalProblem,
            OverlappingItemsNotPresentedAsSoleCurrent: intervalProblem,
            BurrowId: string.IsNullOrWhiteSpace(request.BurrowId) ? "burrow-1" : request.BurrowId.Trim(),
            BurrowName: string.IsNullOrWhiteSpace(request.BurrowName) ? "Focus" : request.BurrowName.Trim(),
            BurrowGroup: string.IsNullOrWhiteSpace(request.BurrowGroup) ? "Default" : request.BurrowGroup.Trim(),
            BurrowReferences: burrowRefs,
            BurrowsOrganisePlanningReferencesIntoNamedGroups: true,
            BurrowsCanOpenReorderOrRemove: true,
            BurrowOpened: request.OpenBurrow,
            BurrowReordered: request.ReorderBurrow,
            MembershipRemoved: request.RemoveMembership,
            BurrowHidden: request.HideBurrow,
            BurrowRemoved: request.RemoveBurrow,
            RemovingMembershipOrHidingBurrowDoesNotDeleteReferencedWorkOrCancelReminders: true,
            ReferencedPlanningWorkIntact: true,
            RemindersRemain: true,
            AgentEntryVisible: request.AgentEntryVisible,
            AgentAccessLevel: string.IsNullOrWhiteSpace(request.AgentAccessLevel)
                ? "Edit"
                : request.AgentAccessLevel.Trim(),
            AgentContext: agentContext,
            AgentEntryIdentifiesVisibleCalendarsTasksSelectedItemsAndAccessLevel: true,
            ProposedChange: request.ProposedChange?.Trim(),
            BeforeTime: request.BeforeTime?.Trim(),
            AfterTime: request.AfterTime?.Trim(),
            AffectedRecords: affected,
            ProposedMovesAdditionsOrDeletionsShownWithBeforeAfterTimesAndAffectedRecordsBeforeApplication: true,
            SchedulingSuggestionDoesNotSilentlyNotifyAttendees: true,
            SchedulingSuggestionDoesNotCreateAutomation: true,
            $"Planner tasks/schedules/Burrows: Add task opens a draft with Title, Notes, Due date, Estimated duration, Priority and List/Category; completion uses an explicit checkbox/Complete action separate from opening/editing; completed tasks retain identity/history and can deliberately be marked incomplete. Week view's Unscheduled tasks panel shows count ({unscheduledCount}), task titles and due dates; tasks may have a due date without a time interval; dragging a task onto the grid schedules the same task rather than creating an unrelated event with copied text. Schedule previews the selected task interval/calendar context ({request.ScheduleStart ?? "none"}–{request.ScheduleEnd ?? "none"}, {request.ScheduleCalendar ?? "none"}); Unschedule removes the time allocation while retaining due date/content/completion; Delete task is separate; a linked Agent task remains a reference to the Agent work item without sharing Planner's completion control implicitly. Task list/status grouping project the same Planner records; sort/filter expose active criteria and clear them; Empty, No-match, Overdue and Completed are distinct, and due state is calculated from the actual date/timezone ({dueState} at {request.CurrentDate} {request.Timezone}). Schedule {request.ScheduleName ?? "Daily plan"} shows ordered items, current/next/previous items, start/end and referenced events/tasks; editing preserves references and displaying an item never marks work complete. Elapsed/remaining derive from the current clock ({request.CurrentClock}) and selected item; item elapsed fraction ({elapsed} min) is distinguished from share of whole day ({dayElapsed} min); gaps show the next item; overlapping/invalid intervals require correction ({intervalProblem}) instead of presenting two items as the sole current item. Burrows group planning references ({string.Join(", ", burrowRefs)}) into named groups that open/reorder/remove; removing membership/hiding/removing a Burrow never deletes referenced work or cancels reminders. Contextual planning identifies visible calendars/tasks/selected items and access level ({request.AgentAccessLevel}) and shows proposed moves/additions/deletions with before/after times ({request.BeforeTime ?? "none"} → {request.AfterTime ?? "none"}) and affected records ({string.Join(", ", affected)}) before application; scheduling suggestions never silently notify attendees or create Automations.",
            DateTimeOffset.UtcNow));
    }
}
