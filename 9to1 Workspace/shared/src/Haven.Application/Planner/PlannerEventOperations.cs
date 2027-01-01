using Haven.Core;

namespace Haven.Application;

/// <summary>Presentation policy within the already-admitted Planner repository.
/// The current workspace writes local calendars only; the retained provider UI
/// may use its existing writable remote calendars and repository outbox.</summary>
public enum PlannerEventCalendarPolicy { LocalOnly, ExistingWritableProvider }
public sealed record PlannerEventTarget(PlannerEvent Series, PlannerCalendar Calendar);

/// <summary>Only user-editable event fields. Provider ID/ETag, identity, ownership,
/// creation time and deletion state are not editable draft fields.</summary>
public sealed record PlannerEventDraft(string Title, string Notes, string Location,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool IsAllDay, string? RecurrenceRule,
    DateTimeOffset? ReminderAt, string TimeZoneId)
{
    public static PlannerEventDraft FromEvent(PlannerEvent item) => new(item.Title, item.Notes, item.Location,
        item.StartsAt, item.EndsAt, item.IsAllDay, item.RecurrenceRule, item.ReminderAt, item.TimeZoneId);
}

public sealed record PlannerEventMutation(PlannerEventTarget? Expected, PlannerCalendar Destination,
    PlannerEvent Candidate, PlannerEventCalendarPolicy CalendarPolicy);
public sealed record PlannerEventRemoval(PlannerEventTarget Expected, PlannerEventCalendarPolicy CalendarPolicy,
    DateTimeOffset DeletedAt);

/// <summary>Atomic capability of the same authoritative Planner repository. No
/// fallback to a check followed by separate raw upsert/deletion, which could
/// overwrite a newer edit or resurrect a soft-deleted event.</summary>
public interface IPlannerEventMutationRepository
{
    Task<PlannerEvent> CommitEventMutationAsync(PlannerEventMutation mutation, CancellationToken token);
    Task RemoveEventMutationAsync(PlannerEventRemoval removal, CancellationToken token);
}

public static class PlannerEventOperations
{
    private static IPlannerEventMutationRepository DemandAtomic(IPlannerRepository repository) =>
        repository as IPlannerEventMutationRepository ??
        throw new InvalidOperationException("The current Planner store does not support safe event mutations.");

    public static bool CanWrite(PlannerCalendar calendar, PlannerEventCalendarPolicy policy) =>
        Enum.IsDefined(policy) && (calendar.Permission is CalendarPermission.Owner or CalendarPermission.Writer) &&
        (policy == PlannerEventCalendarPolicy.LocalOnly
            ? calendar.Provider == CalendarProviderKind.Local && calendar.AccountId is null
            : Enum.IsDefined(calendar.Provider) &&
              (calendar.Provider == CalendarProviderKind.Local ? calendar.AccountId is null :
                calendar.AccountId is { } account && account != Guid.Empty));

    /// <summary>GetEvents projects recurring occurrences using the persisted series
    /// id. Resolve the actual series before creating a mutation target; never
    /// submit an occurrence projection as if it were a new persisted series.
    /// Projection records here come only from the caller's existing repository.</summary>
    public static bool IsProjectionOf(PlannerEvent projection, PlannerEvent series) =>
        series.DeletedAt is null && projection.DeletedAt is null &&
        (projection == series || !string.IsNullOrWhiteSpace(series.RecurrenceRule) &&
         projection.StartsAt >= series.StartsAt &&
         // Compare intervals to avoid overflow near DateTimeOffset.MaxValue.
         // A removed or edited reminder must still invalidate a stale projection.
         projection.ReminderAt - projection.StartsAt == series.ReminderAt - series.StartsAt &&
         (projection with
         {
             StartsAt = series.StartsAt, EndsAt = series.EndsAt, ReminderAt = series.ReminderAt
         }) == series);

    public static async Task<PlannerEventTarget?> ReadExactAsync(IPlannerRepository repository, PlannerEvent expected,
        CancellationToken token)
    {
        var current = await repository.GetEventAsync(expected.Id, token).ConfigureAwait(false);
        if (current is null || current != expected || current.DeletedAt is not null) return null;
        var calendar = (await repository.GetCalendarsAsync(false, token).ConfigureAwait(false))
            .SingleOrDefault(c => c.Id == current.CalendarId);
        return calendar is null ? null : new(current, calendar);
    }

    public static Task<PlannerEvent> SaveAsync(IPlannerRepository repository, PlannerEventTarget? expected,
        PlannerCalendar destination, PlannerEventDraft draft, PlannerEventCalendarPolicy policy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanWrite(destination, policy) || destination.Id == Guid.Empty)
            throw new InvalidOperationException("Choose a current, editable calendar.");
        var original = expected?.Series;
        if (expected is not null && (original!.CalendarId != expected.Calendar.Id || original.IsReadOnly ||
            original.DeletedAt is not null || !CanWrite(expected.Calendar, policy)))
            throw new InvalidOperationException("This event or source calendar is no longer editable.");
        // Legacy provider edits already keep their source calendar. Only two
        // native local calendars may exchange an event without a remote move.
        if (expected is not null && expected.Calendar.Id != destination.Id &&
            (expected.Calendar.Provider != CalendarProviderKind.Local || destination.Provider != CalendarProviderKind.Local))
            throw new InvalidOperationException("Moving an event between provider calendars is not supported.");
        var now = DateTimeOffset.UtcNow;
        var item = new PlannerEvent(original?.Id ?? Guid.NewGuid(), destination.Id, draft.Title.Trim(), draft.Notes,
            draft.Location, draft.StartsAt, draft.EndsAt, draft.IsAllDay, draft.RecurrenceRule, draft.ReminderAt,
            false, original?.ProviderEventId, original?.ProviderETag, original?.CreatedAt ?? now, now, null, draft.TimeZoneId);
        return DemandAtomic(repository).CommitEventMutationAsync(new(expected, destination, item, policy), token);
    }

    public static Task DeleteAsync(IPlannerRepository repository, PlannerEventTarget expected,
        PlannerEventCalendarPolicy policy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return DemandAtomic(repository).RemoveEventMutationAsync(new(expected, policy, DateTimeOffset.UtcNow), token);
    }

    /// <summary>Legacy calendar drag is a whole-series move, not creation of a
    /// detached single occurrence. Keep length and recurrence, and shift the
    /// anchor by the displayed occurrence's day delta. Timed single events use
    /// the display zone; whole-day/recurring events retain their source zone.</summary>
    public static Task<PlannerEvent> MoveSeriesAsync(IPlannerRepository repository, PlannerEventTarget expected,
        PlannerEvent projection, DateOnly targetDate, TimeZoneInfo displayZone, PlannerEventCalendarPolicy policy,
        CancellationToken token, DateOnly? displayedRowDate = null)
    {
        var series = expected.Series;
        if (!IsProjectionOf(projection, series))
            throw new InvalidOperationException("The displayed event changed. Refresh Planner before moving it.");
        var repeating = !string.IsNullOrWhiteSpace(series.RecurrenceRule);
        var zone = series.IsAllDay || repeating
            ? TimeZoneInfo.FindSystemTimeZoneById(string.IsNullOrWhiteSpace(series.TimeZoneId) ? "UTC" : series.TimeZoneId)
            : displayZone;
        var projectionZone = displayedRowDate is null && series.IsAllDay ? zone : displayZone;
        var projectionStartDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(projection.StartsAt, projectionZone).DateTime);
        var projectedDate = displayedRowDate ?? projectionStartDate;
        var delta = targetDate.DayNumber - projectedDate.DayNumber;
        var anchor = TimeZoneInfo.ConvertTime(series.StartsAt, zone).DateTime;
        var start = PlannerScheduleTimes.AtLocal(DateOnly.FromDateTime(anchor).AddDays(delta), TimeOnly.FromDateTime(anchor), zone);
        var end = series.IsAllDay
            ? PlannerScheduleTimes.AtLocal(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(series.EndsAt, zone).DateTime)
                .AddDays(delta), TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(series.EndsAt, zone).DateTime), zone)
            : start + (series.EndsAt - series.StartsAt);

        // Prove the moved anchor really moves the same projected occurrence.
        // Custom weekday/month rules need not translate by a constant date
        // delta. Never claim a successful drag to a day that this preserved
        // series cannot represent; the explicit series editor owns rule edits.
        var newOccurrence = start;
        if (repeating && projection.StartsAt != series.StartsAt)
        {
            // Use the same anchored recurrence as the repository. A skipped
            // month-end or clock gap can change the moved occurrence's date.
            using var moved = PlannerRecurrence.GetOccurrenceStarts(start, series.RecurrenceRule!,
                series.TimeZoneId, start, DateTimeOffset.MaxValue, token, series.IsAllDay).GetEnumerator();
            var matched = false;
            foreach (var occurrence in PlannerRecurrence.GetOccurrenceStarts(series.StartsAt, series.RecurrenceRule!,
                series.TimeZoneId, series.StartsAt, projection.StartsAt, token, series.IsAllDay))
            {
                if (!moved.MoveNext()) break;
                if (occurrence != projection.StartsAt) continue;
                newOccurrence = moved.Current;
                matched = true;
                break;
            }
            if (!matched)
                throw new InvalidOperationException("This recurring occurrence cannot be moved safely. Edit the series instead.");
        }
        if (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(newOccurrence, projectionZone).DateTime) != projectionStartDate.AddDays(delta))
            throw new InvalidOperationException("The original recurrence cannot place this occurrence on that day. Edit the series instead.");

        // Existing drag policy retained: it changes the interval, not an
        // explicitly authored reminder or recurrence rule.
        return SaveAsync(repository, expected, expected.Calendar, PlannerEventDraft.FromEvent(series) with
        { StartsAt = start, EndsAt = end }, policy, token);
    }
}

/// <summary>Shared wall-clock conversion for task deadlines, scheduled work and
/// calendar events. The actual local date/time determines the offset, not
/// midnight's offset; clock gaps/duplicates are explicit refusals.</summary>
public static class PlannerScheduleTimes
{
    public static DateTimeOffset AtLocal(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var stamp = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsAmbiguousTime(stamp) || zone.IsInvalidTime(stamp))
            throw new FormatException("The clocks change at this time. Choose an unambiguous local time.");
        return new DateTimeOffset(stamp, zone.GetUtcOffset(stamp));
    }
}
