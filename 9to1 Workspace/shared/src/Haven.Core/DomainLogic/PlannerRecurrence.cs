/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Core/DomainLogic/PlannerRecurrence.cs, in the dependency-free Core layer, where shared domain models and rules live.
 * What: This file owns PlannerRecurrence. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: This code stays free of UI and storage dependencies so the same rule or data shape can be reused and tested everywhere.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Globalization;

namespace Haven.Core;

/// <summary>
/// Represents planner recurrence and keeps its related state and behavior together.
/// </summary>
public static class PlannerRecurrence
{
    private static readonly string[] DayNames = ["MO", "TU", "WE", "TH", "FR", "SA", "SU"];

    /// <summary>Weekdays are sorted from Monday (0) to Sunday (6). An empty
    /// weekly selection follows the anchor weekday. COUNT includes the anchor.
    /// UNTIL is inclusive, either a source-zone date (yyyyMMdd) or an instant
    /// in UTC (yyyyMMddTHHmmssZ). Only one end condition may be supplied.</summary>
    public sealed record RecurrencePattern(string Frequency, int Interval, int[] Weekdays, int? Count,
        DateOnly? LastDate, DateTimeOffset? LastInstant)
    {
        /// <summary>Retain the original rule when it has fields the editor cannot represent.</summary>
        public bool HasAdditionalFields { get; init; }
    }

    /// <summary>Serialize a supported editor pattern without dropping end conditions or extensions.</summary>
    public static string Format(RecurrencePattern pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        if (pattern.HasAdditionalFields) throw new FormatException("This repeat uses additional settings. Keep its original rule.");
        if (pattern.Frequency is not ("DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY"))
            throw new FormatException("Choose a supported repeat frequency.");
        if (pattern.Weekdays is null || pattern.Weekdays.Any(day => day is < 0 or > 6))
            throw new FormatException("Choose weekdays from Monday through Sunday.");
        if (pattern.LastDate.HasValue && pattern.LastInstant.HasValue)
            throw new FormatException("Choose one repeat end.");
        var fields = new List<string> { "FREQ=" + pattern.Frequency };
        if (pattern.Interval != 1) fields.Add("INTERVAL=" + pattern.Interval.ToString(CultureInfo.InvariantCulture));
        if (pattern.Weekdays.Length > 0)
            fields.Add("BYDAY=" + string.Join(',', pattern.Weekdays.Order().Select(day => DayNames[day])));
        if (pattern.Count is { } count) fields.Add("COUNT=" + count.ToString(CultureInfo.InvariantCulture));
        if (pattern.LastDate is { } date) fields.Add("UNTIL=" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        if (pattern.LastInstant is { } instant)
        {
            if (instant.Ticks % TimeSpan.TicksPerSecond != 0) throw new FormatException("Repeat end must use whole seconds.");
            fields.Add("UNTIL=" + instant.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
        }
        var rule = string.Join(';', fields);
        _ = Parse(rule);
        return rule;
    }

    public static DateTimeOffset? GetNextOccurrence(DateTimeOffset occurrence, string? rule, string? timeZoneId = null)
    {
        if (string.IsNullOrWhiteSpace(rule)) return null;
        return Next(occurrence, Parse(rule), ResolveTimeZone(timeZoneId));
    }

    // A recurring task advances the stored record itself. Keep the remaining count
    // with that record, in the same transaction as its completion history.
    public static (DateTimeOffset? Next, string? RemainingRule) AdvanceTask(
        DateTimeOffset occurrence, string? rule, string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(rule)) return (null, rule);
        var repeat = Parse(rule);
        var next = Next(occurrence, repeat, ResolveTimeZone(timeZoneId));
        if (next is null || repeat.Count is not { } count) return (next, rule);
        var parts = rule.Split(';');
        var index = Array.FindIndex(parts, part => part.Split('=', 2)[0].Trim().Equals("COUNT", StringComparison.OrdinalIgnoreCase));
        parts[index] = "COUNT=" + (count - 1).ToString(CultureInfo.InvariantCulture);
        return (next, string.Join(';', parts));
    }

    public static void Validate(string? rule)
    {
        if (!string.IsNullOrWhiteSpace(rule)) _ = Parse(rule);
    }

    public static void Validate(string? rule, DateTimeOffset? first, string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(rule)) return;
        var repeat = Parse(rule);
        if (first is { } start && !WithinEnd(start, repeat, ResolveTimeZone(timeZoneId)))
            throw new FormatException("The repeat end must include the first occurrence.");
    }

    /// <summary>Enumerate actual starts in a closed interval using the original series anchor.</summary>
    public static IEnumerable<DateTimeOffset> GetOccurrenceStarts(DateTimeOffset first, string rule, string? timeZoneId,
        DateTimeOffset from, DateTimeOffset through, CancellationToken token, bool isAllDay = false)
    {
        var repeat = Parse(rule);
        var zone = ResolveTimeZone(timeZoneId);
        foreach (var start in Starts(first, repeat, zone, from, through, token, isAllDay))
            if (start >= from) yield return start;
    }

    /// <summary>Only the latest eligible occurrence is relevant after a gap in reminder polling.</summary>
    public static DateTimeOffset? LatestOccurrence(DateTimeOffset first, string rule, string? timeZoneId,
        DateTimeOffset through, CancellationToken token, bool isAllDay = false)
    {
        var repeat = Parse(rule);
        var zone = ResolveTimeZone(timeZoneId);
        DateTimeOffset? latest = null;
        foreach (var start in Starts(first, repeat, zone, through, through, token, isAllDay))
            latest = start;
        return latest;
    }

    private static DateTimeOffset? Next(DateTimeOffset first, RecurrencePattern repeat, TimeZoneInfo zone)
    {
        foreach (var start in Starts(first, repeat, zone, first, DateTimeOffset.MaxValue, CancellationToken.None, false))
            if (start > first) return start;
        return null;
    }

    private static bool WithinEnd(DateTimeOffset start, RecurrencePattern repeat, TimeZoneInfo zone) =>
        (repeat.LastInstant is not { } until || start <= until) &&
        (repeat.LastDate is not { } last || DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime) <= last);

    private static IEnumerable<DateTimeOffset> Starts(DateTimeOffset first, RecurrencePattern repeat, TimeZoneInfo zone,
        DateTimeOffset seek, DateTimeOffset through, CancellationToken token, bool isAllDay)
    {
        token.ThrowIfCancellationRequested();
        if (first > through || !WithinEnd(first, repeat, zone)) yield break;
        yield return first;
        if (repeat.Count == 1) yield break;

        var local = TimeZoneInfo.ConvertTime(first, zone).DateTime;
        var anchor = DateOnly.FromDateTime(local);
        var wallTime = TimeOnly.FromDateTime(local);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(through, zone).DateTime);
        var target = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(seek, zone).DateTime);
        if (repeat.LastDate is { } endDate && target > endDate) target = endDate;
        if (repeat.LastInstant is { } until && seek > until)
            target = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(until, zone).DateTime);
        // COUNT includes the first start and excludes skipped, nonexistent dates.
        if (repeat.Count.HasValue) target = anchor;
        var count = 1;
        foreach (var date in CandidateDates(anchor, repeat, target, last))
        {
            token.ThrowIfCancellationRequested();
            DateTimeOffset start;
            if (isAllDay)
            {
                start = PlannerDayTimeline.StartOfDay(date, zone);
                if (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime) != date) continue;
            }
            else
            {
                var stamp = date.ToDateTime(wallTime, DateTimeKind.Unspecified);
                // Skip a missing reading without permanently changing the series
                // clock. For a repeated reading use its first instant, as before.
                if (zone.IsInvalidTime(stamp)) continue;
                var offset = zone.IsAmbiguousTime(stamp) ? zone.GetAmbiguousTimeOffsets(stamp).Max() : zone.GetUtcOffset(stamp);
                if (stamp.Ticks - offset.Ticks > DateTime.MaxValue.Ticks) yield break;
                start = new DateTimeOffset(stamp, offset);
            }
            if (start > through || !WithinEnd(start, repeat, zone)) yield break;
            if (start <= first) continue;
            yield return start;
            if (++count == repeat.Count) yield break;
        }
    }

    private static IEnumerable<DateOnly> CandidateDates(DateOnly anchor, RecurrencePattern repeat, DateOnly target, DateOnly last)
    {
        if (repeat.Frequency is "DAILY" or "WEEKLY")
        {
            var weekly = repeat.Frequency == "WEEKLY";
            var interval = repeat.Interval * (weekly ? 7 : 1);
            var weekday = ((int)anchor.DayOfWeek + 6) % 7;
            var origin = anchor.DayNumber - (weekly ? weekday : 0);
            int[] days = repeat.Weekdays.Length > 0 ? repeat.Weekdays : [weekly ? weekday : 0];
            // Jump over old cycles without shifting the active week. Keep a previous
            // cycle for a reminder before today's start or a skipped local time.
            var period = Math.Max(0, (target.DayNumber - origin) / interval - 2);
            for (var day = origin + period * interval; day <= last.DayNumber; day += interval)
                foreach (var index in days)
                    if (day + index > anchor.DayNumber && day + index <= last.DayNumber)
                        yield return DateOnly.FromDayNumber(day + index);
            yield break;
        }

        // RFC 5545 skips missing dates. Clamping Jan 31 to Feb 28 would also
        // shift every later occurrence and turn a leap-day event into Feb 28.
        var months = repeat.Interval * (repeat.Frequency == "YEARLY" ? 12 : 1);
        var lastMonth = (last.Year - anchor.Year) * 12 + last.Month - anchor.Month;
        for (var delta = months; delta <= lastMonth; delta += months)
        {
            var candidate = anchor.AddMonths(delta);
            if (candidate.Day == anchor.Day && candidate <= last) yield return candidate;
        }
    }

    public static RecurrencePattern Parse(string rule)
    {
        if (string.IsNullOrWhiteSpace(rule)) throw new FormatException("Recurrence requires FREQ.");
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in rule.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || pair[0].Length == 0 || pair[1].Length == 0)
                throw new FormatException("Recurrence fragments must use key=value.");
            if (!values.TryAdd(pair[0].ToUpperInvariant(), pair[1].ToUpperInvariant()))
                throw new FormatException($"Duplicate recurrence field '{pair[0]}'.");
        }
        if (!values.TryGetValue("FREQ", out var frequency)) throw new FormatException("Recurrence requires FREQ.");
        if (frequency is not ("DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY"))
            throw new FormatException($"Unsupported recurrence frequency '{frequency}'.");
        var interval = 1;
        if (values.TryGetValue("INTERVAL", out var intervalText)
            && (!int.TryParse(intervalText, NumberStyles.None, CultureInfo.InvariantCulture, out interval) || interval is < 1 or > 999))
            throw new FormatException("Recurrence INTERVAL must be between 1 and 999.");

        int[] days = [];
        if (values.TryGetValue("BYDAY", out var byDay))
        {
            if (frequency != "WEEKLY") throw new FormatException("Weekday selection requires a weekly repeat.");
            days = byDay.Split(',', StringSplitOptions.TrimEntries).Select(day => Array.IndexOf(DayNames, day)).Order().ToArray();
            if (days.Any(day => day < 0)) throw new FormatException("Choose recognised weekdays for a weekly repeat.");
            if (days.Distinct().Count() != days.Length) throw new FormatException("Choose each weekday only once.");
        }

        int? count = null;
        DateOnly? lastDate = null;
        DateTimeOffset? lastInstant = null;
        if (values.TryGetValue("COUNT", out var countText))
        {
            if (!int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out var occurrences) || occurrences <= 0)
                throw new FormatException("Repeat count must be a positive whole number.");
            count = occurrences;
        }
        if (values.TryGetValue("UNTIL", out var until))
        {
            if (count.HasValue) throw new FormatException("Choose either an end date or a repeat count.");
            if (DateOnly.TryParseExact(until, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                lastDate = date;
            else if (DateTimeOffset.TryParseExact(until, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant))
                lastInstant = instant;
            else throw new FormatException("Repeat end must be a date (yyyyMMdd) or a UTC time (yyyyMMddTHHmmssZ).");
        }
        return new(frequency, interval, days, count, lastDate, lastInstant)
        {
            HasAdditionalFields = values.Keys.Any(key => key is not ("FREQ" or "INTERVAL" or "BYDAY" or "COUNT" or "UNTIL"))
        };
    }

    private static TimeZoneInfo ResolveTimeZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { throw new FormatException($"Unknown time zone '{id}'."); }
        catch (InvalidTimeZoneException) { throw new FormatException($"Invalid time zone '{id}'."); }
    }
}
