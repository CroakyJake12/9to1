using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Core;
using Haven.Desktop.Views.Pages.Plan;

namespace Haven.Desktop.Tests;

public sealed class PlannerEventScheduleTests
{
    private static readonly DateTimeOffset Anchor = new(2027, 1, 4, 11, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("FREQ=DAILY;COUNT=3")]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,FR;UNTIL=20270208")]
    [InlineData("FREQ=MONTHLY;UNTIL=20270304T110000Z")]
    [InlineData("FREQ=YEARLY")]
    public void Editor_keeps_the_same_upcoming_occurrences_and_inclusive_end(string original)
    {
        var model = new CuiViewModel();
        PlannerEventScheduleEditor.Load(model, PlannerRecurrence.Parse(original), null);
        var rule = Assert.IsType<string>(PlannerEventScheduleEditor.Rule(model, Anchor, "UTC"));
        static DateTimeOffset[] Starts(string rule) => PlannerRecurrence.GetOccurrenceStarts(
            Anchor, rule, "UTC", Anchor, Anchor.AddYears(2), CancellationToken.None).ToArray();
        Assert.Equal(Starts(original), Starts(rule));
    }

    [Fact]
    public void Frequency_switch_ignores_hidden_fields_and_invalid_visible_ends_refuse_to_save()
    {
        var model = new CuiViewModel();
        PlannerEventScheduleEditor.Load(model, PlannerRecurrence.Parse("FREQ=WEEKLY;BYDAY=MO,TH;COUNT=4"), null);
        Assert.True(Assert.IsType<bool>(model.Get("repeatDay3")));
        model.Set("repeatCount", "0");
        Assert.Throws<FormatException>(() => PlannerEventScheduleEditor.Rule(model, Anchor, "UTC"));
        model.Set("repeatIndex", 1);
        model.Set("repeatEndIndex", 2);
        model.Set("repeatThrough", "2027-01-03");
        Assert.Throws<FormatException>(() => PlannerEventScheduleEditor.Rule(model, Anchor, "UTC"));
        model.Set("repeatThrough", "2027-01-04");
        Assert.Equal("FREQ=DAILY;UNTIL=20270104", PlannerEventScheduleEditor.Rule(model, Anchor, "UTC"));
        model.Set("repeatIndex", 0);
        model.Set("repeatInterval", "bad");
        Assert.Null(PlannerEventScheduleEditor.Rule(model, Anchor, "UTC"));
    }

    [Fact]
    public void Reminder_round_trips_exact_offsets_and_rejects_silent_removal()
    {
        var model = new CuiViewModel();
        foreach (TimeSpan? lead in new TimeSpan?[] { null, TimeSpan.Zero, TimeSpan.FromMinutes(15),
                     TimeSpan.FromMinutes(-10), TimeSpan.FromSeconds(90) })
        {
            PlannerEventScheduleEditor.Load(model, null, lead);
            Assert.Equal(Anchor - lead, PlannerEventScheduleEditor.Reminder(model, Anchor, lead));
        }
        model.Set("reminderIndex", 2);
        model.Set("reminderMinutes", "-1");
        Assert.Throws<FormatException>(() => PlannerEventScheduleEditor.Reminder(model, Anchor, null));
        model.Set("reminderMinutes", "20");
        Assert.Equal(Anchor.AddMinutes(-20), PlannerEventScheduleEditor.Reminder(model, Anchor, null));
        model.Set("reminderIndex", 0);
        Assert.Null(PlannerEventScheduleEditor.Reminder(model, Anchor, TimeSpan.FromMinutes(15)));
    }

    [Fact]
    public void Actual_embedded_planner_document_parses_with_the_repeat_and_reminder_fields()
    {
        using var stream = typeof(PlannerWorkspace).Assembly.GetManifestResourceStream("Haven.Desktop.Planner.cui");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var markup = reader.ReadToEnd();
        var parser = new CuiRichParser();
        parser.Parse(markup, "Planner.cui");
        Assert.DoesNotContain(parser.Diagnostics.Diagnostics, diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error);
        foreach (var field in new[] { "repeatInterval", "repeatDay0", "repeatDay6", "repeatEndIndex", "repeatCount",
                     "repeatThrough", "repeatUtc", "reminderIndex", "reminderMinutes" })
            Assert.Contains("{Binding " + field + ", mode=TwoWay", markup);
    }
}
