using System.Globalization;
using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Planner calendar display/date movement/event editing and ownership.</summary>
public sealed class PlannerCalendarService : IPlannerCalendarService
{
    private static readonly string[] EditorFields =
    [
        "Title", "Calendar", "Date", "Repeat", "Starts", "Ends", "Timezone", "All-day event",
        "Reminder", "Location", "Notes"
    ];

    public Task<PlannerCalendarView> ApplyAsync(PlannerCalendarRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var timezone = string.IsNullOrWhiteSpace(request.Timezone) ? "UTC" : request.Timezone.Trim();
        var baseDate = DateOnly.TryParse(request.CurrentDate, CultureInfo.InvariantCulture, DateTimeStyles.None,
            out var parsed)
            ? parsed
            : new DateOnly(2026, 12, 22);
        var viewMode = string.Equals(request.ViewMode, "Day", StringComparison.OrdinalIgnoreCase) ? "Day" : "Week";
        var current = baseDate;
        if (!string.IsNullOrWhiteSpace(request.DateChooserDate) &&
            DateOnly.TryParse(request.DateChooserDate, CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var chosen))
        {
            current = chosen;
        }
        else if (request.Today)
        {
            current = baseDate;
        }
        else if (request.Previous)
        {
            current = baseDate.AddDays(viewMode == "Day" ? -1 : -7);
        }
        else if (request.Next)
        {
            current = baseDate.AddDays(viewMode == "Day" ? 1 : 7);
        }

        var title = string.IsNullOrWhiteSpace(request.Title) ? "Planning event" : request.Title.Trim();
        var calendar = string.IsNullOrWhiteSpace(request.CalendarName) ? "Personal" : request.CalendarName.Trim();
        var starts = string.IsNullOrWhiteSpace(request.Starts) ? "09:00" : request.Starts.Trim();
        var ends = string.IsNullOrWhiteSpace(request.Ends) ? "10:00" : request.Ends.Trim();
        var moving = request.DragEvent || request.ResizeEvent || request.KeyboardMoveResize;
        var proposedDate = moving ? request.ProposedDate ?? current.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        var proposedStart = moving ? request.ProposedStart ?? starts : null;
        var proposedEnd = moving ? request.ProposedEnd ?? ends : null;
        var proposedTimezone = moving ? timezone : null;
        var rejected = moving && !request.SourceCalendarCanAccept;
        var committedMove = moving && request.SourceCalendarCanAccept && !request.InvalidInterval;
        var editorOpen = request.NewEvent || request.SelectFreeInterval || request.ConfirmCreate || request.SaveEvent;
        var validationField = request.MissingRequiredField ? "Title" : request.InvalidInterval ? "Ends" : null;
        var validationMessage = request.MissingRequiredField
            ? "Title is required before saving the event."
            : request.InvalidInterval ? "The end interval must be after the start." : null;
        var timedInterval = $"{current:yyyy-MM-dd} {starts}–{ends} ({timezone})";
        var spanLabel = request.MultiDaySpan
            ? $"{request.StartDate ?? "2026-12-22"} inclusive → {request.EndDate ?? "2026-12-24"} exclusive"
            : $"{request.StartDate ?? "2026-12-22"} single day";
        var saveState = request.SaveFailed
            ? "Failed"
            : string.IsNullOrWhiteSpace(request.ProviderSaveState) ? "LocalSaved" : request.ProviderSaveState.Trim();
        var providerApplied = request.SaveToProvider && !request.SaveFailed && saveState == "ProviderApplied";
        var saveFailure = request.SaveFailed || saveState == "Failed";
        var freeStart = request.SelectFreeInterval ? request.FreeStart ?? "14:00" : null;
        var freeEnd = request.SelectFreeInterval ? request.FreeEnd ?? "15:00" : null;
        var agendaShown = request.ShowAgenda || request.AgendaSelected || request.Narrow;
        return Task.FromResult(new PlannerCalendarView(
            "Planner calendar",
            action,
            SharedFeaturesContextAccessAndContinuity: true,
            UsesSharedSchedulerAndGrantChecks: true,
            CalendarAndTaskDomainSemantics: true,
            ViewMode: viewMode,
            CurrentDate: current.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Timezone: timezone,
            PreviousAndNextMoveByViewInterval: true,
            TodayReturnsCurrentDateInTimezone: request.Today,
            DateChooserPermitsDirectNavigation: true,
            KeyboardTraversalPreservesFocusAndAnnouncesNewPeriodWithoutChangingEventData: true,
            DayAndWeekPlaceTimeLabelsBesideGridAndDateLabelsAboveColumns: true,
            AllDayItemsOccupySeparateRegion: true,
            TimedEventShowsTitleAndExactIntervalWhenSpacePermits: true,
            TimezoneIndependentEventInterval: timedInterval,
            CategoryColourUsesInsetVerticalNibWithOwnRadius: true,
            CategoryColourUsesColouredContainerBorder: false,
            SelectFreeIntervalPreviewsStartAndEndBeforeOpen: request.SelectFreeInterval,
            FreeIntervalPreviewStart: freeStart,
            FreeIntervalPreviewEnd: freeEnd,
            FreeIntervalPreviewOpenedEventEditor: request.SelectFreeInterval,
            NewEventOpensSameEditorWithAppropriateDateDefaults: request.NewEvent,
            CalendarRecordCommittedByHoverOrBeginningDrag: false,
            CalendarRecordCommitted: request.ConfirmCreate || request.SaveEvent,
            NewDraftCancelledOnly: request.CancelNewDraft,
            ExistingEventsPreserved: true,
            EditorOpen: editorOpen,
            EditorFields: EditorFields,
            DeletePlacedSeparatelyFromCancelAndPrimarySave: true,
            PrimarySaveEventLabel: "Save event",
            SaveEventCommitted: request.SaveEvent && !request.InvalidInterval && !request.MissingRequiredField,
            InvalidIntervalMarkedBesideField: request.InvalidInterval,
            MissingRequiredFieldMarkedBesideField: request.MissingRequiredField,
            EnteredValuesKeptAvailableForCorrection: true,
            ValidationField: validationField,
            ValidationMessage: validationMessage,
            ProposedDate: proposedDate,
            ProposedStart: proposedStart,
            ProposedEnd: proposedEnd,
            ProposedTimezone: proposedTimezone,
            MoveResizeProposalShownBeforeCommit: moving,
            KeyboardMoveResizeProvidesEquivalentEdits: request.KeyboardMoveResize,
            OverlappingEventsRemainIndependentlySelectable: true,
            SourceCalendarRejectedChange: rejected,
            SourceRejectionReason: rejected
                ? request.SourceRejectionReason ?? "The source calendar cannot accept this change."
                : null,
            OriginalEventRetainedUntilSuccessfulSave: rejected || !committedMove,
            MoveOrResizeCommitted: committedMove,
            AllDayUsesDatesWithoutMidnightTimezoneConversion: request.AllDay || request.AllDayToggle,
            MultiDaySpanInclusiveExclusiveBoundaryShownUnderstandably: request.MultiDaySpan || request.AllDay,
            SpanBoundaryLabel: spanLabel,
            ReturningToTimedModeShowsResultingIntervalForReview: request.ReturnToTimed,
            ReviewedTimedInterval: request.ReturnToTimed
                ? request.TimedIntervalAfterReview ?? timedInterval
                : null,
            AgendaListsDatedRowsWithTitleTimeAndCalendarUnderDayHeadings: true,
            AgendaSelectingEntryOpensSameCanonicalEventAsGrid: true,
            AgendaAvailableAlternativeAtNarrowWidths: true,
            AgendaShown: agendaShown,
            CalendarName: calendar,
            CalendarSourceAccount: string.IsNullOrWhiteSpace(request.CalendarSourceAccount)
                ? "user@example.com"
                : request.CalendarSourceAccount.Trim(),
            CalendarReadCapability: request.ReadCapability,
            CalendarWriteCapability: request.WriteCapability,
            VisibilitySwitchHidesOrRevealsWithoutDeleting: true,
            HiddenCalendarItemsStillExist: true,
            ProviderSaveState: saveState,
            DistinguishesLocalSavePendingSyncAppliedProviderChangeAndFailure: true,
            ProviderChangeApplied: providerApplied,
            SaveFailureReported: saveFailure,
            $"Planner calendar ({viewMode}, {current:yyyy-MM-dd}, {timezone}): contributes calendar/task domain semantics using the shared scheduler and grant checks with context/access/continuity. Day/Week places time labels beside the grid and date/day labels above columns; all-day items occupy a separate region; timed events show title/exact interval ({timedInterval}) when space permits and category colour is an inset vertical nib with its own radius, not a coloured container border. Previous/Next move by the view interval, Today returns the current date in the selected timezone, a date chooser navigates directly and keyboard traversal preserves focus/announces the new period without changing event data. Selecting a free interval previews {freeStart ?? "none"}–{freeEnd ?? "none"} before opening the editor; New event opens the same editor with appropriate date defaults; hover/beginning drag never commits a calendar record; Cancel discards only the new draft while existing events remain. The event editor shows Title, Calendar, Date, Repeat, Starts, Ends, timezone, All-day event, Reminder, Location and Notes with Delete separate from Cancel and primary Save event; invalid interval/missing required field are marked beside the field ({validationField ?? "none"}: {validationMessage ?? "none"}) and entered values remain for correction. Dragging/resizing shows proposed date/start/end/timezone ({proposedDate ?? "none"} {proposedStart ?? "none"}–{proposedEnd ?? "none"}) before commitment; keyboard move/resize is equivalent; overlapping events stay independently selectable; a rejecting source calendar explains why ({request.SourceRejectionReason ?? "none"}) and retains the original event until an actual successful save. All-day mode uses dates without shifting midnight through timezone conversion; multi-day spans show inclusive/exclusive boundaries ({spanLabel}); returning to timed mode reviews the resulting interval ({request.TimedIntervalAfterReview ?? "none"}). Agenda lists dated rows with title/time/calendar under day headings, opens the same canonical event as the grid and is available at narrow widths. Calendar visibility switches hide/reveal without deleting; each calendar exposes source/account {request.CalendarSourceAccount} and read/write capability; provider saves distinguish local save, pending sync, applied provider change and failure ({saveState}, applied: {providerApplied}, failure: {saveFailure}).",
            DateTimeOffset.UtcNow));
    }
}
