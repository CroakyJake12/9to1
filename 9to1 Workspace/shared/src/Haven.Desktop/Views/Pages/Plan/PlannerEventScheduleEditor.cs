using System.Globalization;
using CakeOS.Cui.Runtime;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Plan;

/// <summary>Maps the Planner editor to the same anchored recurrence used by the repository.</summary>
internal static class PlannerEventScheduleEditor
{
    private static readonly string[] Frequencies = ["", "DAILY", "WEEKLY", "MONTHLY", "YEARLY"];
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static bool IsField(string? key) => key is "repeatIndex" or "repeatInterval" or "repeatEndIndex" or
        "repeatCount" or "repeatThrough" or "repeatUtc" or "reminderIndex" or "reminderMinutes" ||
        key?.StartsWith("repeatDay", StringComparison.Ordinal) == true;

    internal static void Load(CuiViewModel model, PlannerRecurrence.RecurrencePattern? pattern, TimeSpan? lead)
    {
        if (pattern?.HasAdditionalFields == true)
            throw new FormatException("This series has additional repeat settings. Its original schedule has been preserved.");
        model.Set("repeats", new[] { "Never", "Daily", "Weekly", "Monthly", "Yearly" });
        model.Set("repeatIndex", pattern is null ? 0 : Array.IndexOf(Frequencies, pattern.Frequency));
        model.Set("repeatInterval", (pattern?.Interval ?? 1).ToString(Invariant));
        for (var day = 0; day < 7; day++) model.Set($"repeatDay{day}", pattern?.Weekdays.Contains(day) == true);
        model.Set("repeatEnds", new[] { "No end", "After a number of events", "Through a date", "At a UTC time" });
        model.Set("repeatEndIndex", pattern?.Count is not null ? 1 : pattern?.LastDate is not null ? 2 :
            pattern?.LastInstant is not null ? 3 : 0);
        model.Set("repeatCount", pattern?.Count?.ToString(Invariant) ?? "");
        model.Set("repeatThrough", pattern?.LastDate?.ToString("yyyy-MM-dd", Invariant) ?? "");
        model.Set("repeatUtc", pattern?.LastInstant?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", Invariant) ?? "");
        var choices = new List<string> { "None", "At the start", "Minutes before", "Minutes after" };
        var exact = lead is { } value && value.Ticks % TimeSpan.TicksPerMinute != 0;
        if (exact) choices.Add("Keep the original offset");
        model.Set("reminderChoices", choices.ToArray());
        model.Set("reminderIndex", lead is null ? 0 : exact ? 4 : lead == TimeSpan.Zero ? 1 : lead > TimeSpan.Zero ? 2 : 3);
        model.Set("reminderMinutes", lead is { } span && span != TimeSpan.Zero && !exact
            ? (Math.Abs(span.Ticks) / TimeSpan.TicksPerMinute).ToString(Invariant) : "15");
        UpdateVisibility(model);
    }

    internal static void UpdateVisibility(CuiViewModel model)
    {
        var repeat = Index(model, "repeatIndex");
        model.Set("showRepeat", repeat > 0);
        model.Set("showWeekdays", repeat == 2);
        var end = Index(model, "repeatEndIndex");
        model.Set("repeatByCount", end == 1);
        model.Set("repeatByDate", end == 2);
        model.Set("repeatByInstant", end == 3);
        model.Set("showReminderMinutes", Index(model, "reminderIndex") is 2 or 3);
    }

    internal static string? Rule(CuiViewModel model, DateTimeOffset first, string zone)
    {
        var frequency = Index(model, "repeatIndex");
        if (frequency == 0) return null;
        if (frequency < 0 || frequency >= Frequencies.Length)
            throw new FormatException("Choose how often this event repeats.");
        var interval = Integer(model, "repeatInterval", "Enter an interval from 1 to 999.");
        var days = frequency == 2
            ? Enumerable.Range(0, 7).Where(day => model.Get($"repeatDay{day}") is true).ToArray()
            : Array.Empty<int>();
        int? count = null;
        DateOnly? lastDate = null;
        DateTimeOffset? lastInstant = null;
        switch (Index(model, "repeatEndIndex"))
        {
            case 0: break;
            case 1:
                count = Integer(model, "repeatCount", "Enter a positive event count including the first event.");
                break;
            case 2:
                if (!DateOnly.TryParseExact(Text(model, "repeatThrough"), "yyyy-MM-dd", Invariant,
                        DateTimeStyles.None, out var date))
                    throw new FormatException("Enter the last date as YYYY-MM-DD.");
                lastDate = date;
                break;
            case 3:
                if (!DateTimeOffset.TryParseExact(Text(model, "repeatUtc"), "yyyy-MM-dd HH:mm:ss", Invariant,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant))
                    throw new FormatException("Enter the final UTC date and time as YYYY-MM-DD HH:MM:SS.");
                lastInstant = instant;
                break;
            default: throw new FormatException("Choose when the series ends.");
        }
        var rule = PlannerRecurrence.Format(new(Frequencies[frequency], interval, days, count, lastDate, lastInstant));
        PlannerRecurrence.Validate(rule, first, zone);
        return rule;
    }

    internal static DateTimeOffset? Reminder(CuiViewModel model, DateTimeOffset start, TimeSpan? originalLead)
    {
        var mode = Index(model, "reminderIndex");
        if (mode == 0) return null;
        if (mode == 1) return start;
        if (mode == 4 && originalLead is { } lead && lead.Ticks % TimeSpan.TicksPerMinute != 0)
            return start - lead;
        if (mode is not (2 or 3)) throw new FormatException("Choose when to receive a reminder.");
        var minutes = Integer(model, "reminderMinutes", "Enter a positive number of minutes for the reminder.");
        return start.AddMinutes(mode == 2 ? -minutes : minutes);
    }

    private static string Text(CuiViewModel model, string key) => model.Get(key)?.ToString()?.Trim() ?? "";
    private static int Index(CuiViewModel model, string key) => model.Get(key) is int i ? i : -1;
    private static int Integer(CuiViewModel model, string key, string message) =>
        int.TryParse(Text(model, key), NumberStyles.None, Invariant, out var value) && value > 0
            ? value : throw new FormatException(message);
}
