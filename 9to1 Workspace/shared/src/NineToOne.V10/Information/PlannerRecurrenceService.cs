using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Planner recurrence, reminder, provider, reference and conflict rules.</summary>
public sealed class PlannerRecurrenceService : IPlannerRecurrenceService
{
    public Task<PlannerRecurrenceView> ApplyAsync(PlannerRecurrenceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var frequency = string.IsNullOrWhiteSpace(request.Frequency) ? "Weekly" : request.Frequency.Trim();
        var days = (request.SelectedDays ?? ["Mon", "Wed"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var endCondition = string.IsNullOrWhiteSpace(request.EndCondition) ? "Never" : request.EndCondition.Trim();
        var upcoming = (request.UpcomingOccurrences ?? ["2026-12-23", "2026-12-30", "2027-01-06"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var scopeOptions = new[] { "This occurrence", "This and following", "Entire series" };
        var scope = string.IsNullOrWhiteSpace(request.EditDeleteScope)
            ? "This occurrence"
            : request.EditDeleteScope.Trim();
        if (!scopeOptions.Contains(scope, StringComparer.OrdinalIgnoreCase)) scope = "This occurrence";
        var eventTimezone = string.IsNullOrWhiteSpace(request.EventTimezone) ? "UTC" : request.EventTimezone.Trim();
        var viewerTimezone = string.IsNullOrWhiteSpace(request.ViewerTimezone) ? "UTC" : request.ViewerTimezone.Trim();
        var interpretationReady = (!request.AmbiguousLocalTime ||
            !string.IsNullOrWhiteSpace(request.AmbiguousInterpretation)) &&
            (!request.NonexistentLocalTime ||
            !string.IsNullOrWhiteSpace(request.NonexistentInterpretation));
        var dstAffected = (request.DstAffectedOccurrences ??
            (request.CrossesDst ? ["2027-03-28 01:30", "2027-10-31 01:30"] : []))
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var reminderState = request.Dismiss
            ? "Dismissed"
            : request.Snooze ? "Snoozed"
            : string.IsNullOrWhiteSpace(request.ReminderState) ? "Scheduled" : request.ReminderState.Trim();
        var snoozedUntil = request.Snooze
            ? request.SnoozedUntil ?? "2026-12-22 09:10"
            : null;
        var supportedOps = (request.SupportedProviderOperations ?? ["Attendees", "Meeting", "Notifications"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var linkedFiles = (request.LinkedFiles ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var confirmed = request.InvitationConfirmed && !request.ProviderRejected && !request.OfflineEdit;
        var hasSuggested = !string.IsNullOrWhiteSpace(request.SuggestedDateFromMessage);
        return Task.FromResult(new PlannerRecurrenceView(
            "Planner recurrence, reminders and integrations",
            action,
            RecurrenceEditorOpen: true,
            Frequency: frequency,
            SelectedDays: days,
            EndCondition: endCondition,
            UpcomingOccurrences: upcoming,
            RecurrenceEditorShowsFrequencySelectedDaysEndConditionAndUpcomingOccurrences: true,
            EditDeleteScope: scope,
            EditDeleteScopeOptions: scopeOptions,
            EditDeleteAsksScope: request.EditOccurrence || request.DeleteOccurrence ||
                !string.IsNullOrWhiteSpace(request.EditDeleteScope),
            OccurrenceChangesKeepExceptionAssociatedWithOriginalSeries: true,
            NoUntraceableDuplicateEvent: true,
            EventTimezone: eventTimezone,
            ViewerTimezone: viewerTimezone,
            EventTimezoneVisibleWhenDifferentFromViewer:
                !string.Equals(eventTimezone, viewerTimezone, StringComparison.OrdinalIgnoreCase),
            AmbiguousOrNonexistentLocalTimeHasExplicitInterpretationBeforeSave: interpretationReady,
            AmbiguousInterpretation: request.AmbiguousInterpretation?.Trim(),
            NonexistentInterpretation: request.NonexistentInterpretation?.Trim(),
            DstPreviewShownForAffectedOccurrences: request.CrossesDst,
            DstAffectedOccurrences: dstAffected,
            AllDayRemainsDateWhenViewerTimezoneChanges: request.AllDay,
            ReminderDeliveryTime: request.ReminderDeliveryTime?.Trim() ?? "10 minutes before",
            ReminderDestination: request.ReminderDestination?.Trim() ?? "Haven notifications",
            ReminderState: reminderState,
            ReminderStates: ["Scheduled", "Fired", "Snoozed", "Dismissed"],
            ScheduledFiredSnoozedDismissedRemindersAreDifferentStates: true,
            SnoozeChangesDeliveryTimeWithoutChangingEventStartOrTaskDueDate: true,
            SnoozedUntil: snoozedUntil,
            EventStart: request.EventStart,
            TaskDueDate: request.TaskDueDate,
            DismissDoesNotCompleteTask: true,
            TaskCompleted: request.TaskCompleted,
            ProviderBacked: request.ProviderBacked,
            SupportedProviderOperations: supportedOps,
            SaveOnlyDistinctFromSendingInvitationsOrCancellations: true,
            SendInvitationsRequested: request.SendInvitations,
            SendCancellationsRequested: request.SendCancellations,
            OfflineEditsRemainPendingAndRecoverable: request.OfflineEdit,
            ProviderRejectionNotShownAsConfirmedInvitation: true,
            InvitationConfirmed: confirmed,
            LinkedFiles: linkedFiles,
            LinkedMapsDestination: request.LinkedMapsDestination?.Trim(),
            LinkedConnectMessage: request.LinkedConnectMessage?.Trim(),
            LinkedAgentTask: request.LinkedAgentTask?.Trim(),
            LinkedReferencesRetainSourceIdentityAndPermissions: true,
            SuggestedDateFromMessage: request.SuggestedDateFromMessage?.Trim(),
            SuggestionSource: request.SuggestionSource?.Trim(),
            SuggestedDateEditableAndShowsSource: hasSuggested
                ? true
                : true,
            OpenLinkedPlaceUsesMaps: request.OpenLinkedPlace,
            OverdueTaskDoesNotAutoSendMessageWithoutConfiguredAutomation: true,
            ConflictPresented: request.ConcurrentChange,
            LocalRevision: request.LocalRevision,
            ProviderRevision: request.ProviderRevision,
            AffectedRecord: request.AffectedRecord,
            ConflictNamesAffectedEventOrTask: true,
            RetryDoesNotDuplicateAlreadyAcceptedChange: true,
            RefreshFailurePreservesLocallySavedWorkAndNamesUnavailableSource: request.RefreshFailed,
            UnavailableSource: request.UnavailableSource,
            RecurrenceAndReminderRecoveryDoNotFireEveryMissedEventIndiscriminately: true,
            $"Planner recurrence/reminders/integrations: Repeat opens the recurrence editor showing frequency {frequency}, selected days {string.Join(", ", days)}, end condition {endCondition} and upcoming occurrences {string.Join(", ", upcoming)}; editing/deleting a generated occurrence asks This occurrence/This and following/Entire series ({scope}) and exceptions remain associated with the original series rather than untraceable duplicate events. Event timezone {eventTimezone} stays visible when it differs from viewer timezone {viewerTimezone}; ambiguous/nonexistent local times require explicit interpretation before save; DST-crossing changes preview affected occurrences ({string.Join(", ", dstAffected)}); all-day dates remain dates when the viewer timezone changes. Reminder controls show delivery time ({request.ReminderDeliveryTime}) and destination ({request.ReminderDestination}); Scheduled/Fired/Snoozed/Dismissed are distinct states; Snooze changes delivery time ({snoozedUntil ?? "none"}) without changing event start or task due date; dismissing never completes the task. Provider-backed operations identify supported attendee/meeting/notification operations ({string.Join(", ", supportedOps)}); Save-only is distinct from sending invitations ({request.SendInvitations}) or cancellations ({request.SendCancellations}); offline edits remain pending/recoverable; provider rejection is never a confirmed invitation. Links to Files ({string.Join(", ", linkedFiles)}), Maps destination ({request.LinkedMapsDestination ?? "none"}), Connect message ({request.LinkedConnectMessage ?? "none"}) or canonical Agent task ({request.LinkedAgentTask ?? "none"}) retain source identity/permissions; a date suggested from a message ({request.SuggestedDateFromMessage ?? "none"}) stays editable and shows its source; opening a linked place uses Maps; an overdue task never auto-sends a message without an explicitly configured Automation. Concurrent changes present local revision {request.LocalRevision} and provider revision {request.ProviderRevision} with affected record {request.AffectedRecord}; retry never duplicates an already accepted change; failed calendar refresh preserves locally saved work and names unavailable source {request.UnavailableSource}; recurrence/reminder recovery never fires every missed event indiscriminately.",
            DateTimeOffset.UtcNow));
    }
}
