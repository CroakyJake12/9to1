using System.Globalization;
using Avalonia.Controls;
using Haven.Core;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Plan;

internal sealed partial class PlannerWorkspace
{
    private sealed record Pick(string Kind, Guid Id, long Occurrence = 0)
    {
        public string Key => $"{Kind}-{Id:N}-{Occurrence}";
    }
    private sealed record Cell(DateOnly Date, int Hour);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", Format);
    private static DateOnly DateOf(DateTimeOffset time) => DateOnly.FromDateTime(time.LocalDateTime);
    private static DateTimeOffset StartOfDay(DateOnly date) =>
        PlannerDayTimeline.GetDayBounds(new DateTimeOffset(date.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Local)), Zone.Id).Start;
    private static DateOnly ParseDate(string value)
    {
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", Format, DateTimeStyles.None, out var result) ||
            result.Year is < 2 or > 9998)
            throw new FormatException("Use a date in YYYY-MM-DD format, for example " + Iso(Today) + ".");
        return result;
    }

    private (DateOnly From, int Count) Period()
    {
        static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
        if (_section != "Calendar") return (_day.AddDays(-7), 45);
        if (_view == "Day") return (_day, 1);
        if (_view == "Week") return (Monday(_day), 7);
        if (_view == "Agenda") return (_day, 7);
        var first = new DateOnly(_day.Year, _day.Month, 1);
        var from = Monday(first);
        var span = first.AddMonths(1).DayNumber - from.DayNumber;
        return (from, ((span + 6) / 7) * 7);
    }

    private string PeriodLabel()
    {
        if (_view == "Day") return _day.ToString("dddd, d MMMM yyyy");
        if (_view == "Month") return _day.ToString("MMMM yyyy");
        var (from, days) = Period();
        var until = from.AddDays(days - 1);
        return (from.Year != until.Year ? from.ToString("d MMM yyyy") :
            from.Month != until.Month ? from.ToString("d MMM") : from.ToString("d")) + until.ToString(" – d MMM yyyy");
    }

    private PlannerDayItem[] DayItems(DateOnly day)
    {
        var from = StartOfDay(day);
        var to = StartOfDay(day.AddDays(1));
        var events = _selectedCalendar is { } selected ? _allEvents.Where(x => x.CalendarId == selected) : _events;
        var allDay = events.Where(x => x.IsAllDay && day >= SourceDate(x, x.StartsAt) && day < SourceDate(x, x.EndsAt))
            .Select(x => x with { StartsAt = from, EndsAt = to });
        var timed = events.Where(x => !x.IsAllDay);
        return PlannerDayTimeline.Build(from, to, DateTimeOffset.Now,
            _selectedCalendar is null ? _tasks.Where(x => x.StartsAt is not null) : [], timed.Concat(allDay)).Items
            .Where(item => item.StartsAt < to && (item.StartsAt >= from || item.EndsAt > from)).ToArray();
    }

    private static DateOnly SourceDate(PlannerEvent item, DateTimeOffset value) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(value, TimeZoneInfo.FindSystemTimeZoneById(item.TimeZoneId)).DateTime);

    private static Pick Target(PlannerDayItem item) =>
        new(item.Kind.ToString(), item.EntityId, item.StartsAt?.UtcTicks ?? 0);

    private string Colour(Guid? calendarId = null)
    {
        var color = _calendars.FirstOrDefault(x => x.Id == calendarId)?.Color;
        if (color is not null && Avalonia.Media.Color.TryParse(color, out _)) return color;
        return this.TryFindResource("CuiAccentBrush", out var brush) && brush is Avalonia.Media.ISolidColorBrush solid
            ? solid.Color.ToString() : "Transparent";
    }

    private static string Interval(PlannerDayItem item)
    {
        if (item.IsAllDay) return "All day";
        if (item.StartsAt is not { } start) return "Unscheduled";
        var text = start.ToLocalTime().ToString("HH:mm");
        return item.EndsAt is not { } end ? text :
            text + "–" + end.ToLocalTime().ToString(DateOf(start) == DateOf(end) ? "HH:mm" : "d MMM HH:mm");
    }

    private Row Tile(PlannerDayItem item)
    {
        var pick = Target(item);
        var title = (item.IsCompleted ? "✓ " : "") + item.Title;
        var time = Interval(item);
        return new Row
        {
            ["id"] = pick.Key, ["pick"] = pick, ["title"] = title.Length > 45 ? title[..44] + "…" : title,
            ["time"] = time, ["access"] = title + " · " + time,
            ["showTime"] = _view != "Month" || !_narrow, ["color"] = Colour(item.CalendarId)
        };
    }

    private void GridDays((DateOnly Date, PlannerDayItem[] Items)[] days)
    {
        var month = _view == "Month";
        var dates = new List<Row>();
        var columns = month ? 7 : days.Length + 1;
        void Place(int row, int col, string label, string access, Cell? cell = null, PlannerDayItem[]? entries = null)
        {
            var tiles = entries?.Select(Tile).ToArray() ?? [];
            var dateButton = cell is { Hour: -2 };
            dates.Add(new Row
            {
                ["id"] = $"{_view}-{row}-{col}", ["row"] = row, ["col"] = col, ["label"] = label,
                ["height"] = month && row > 0 ? (_narrow ? 67 : 95) : 37,
                ["dateButton"] = dateButton, ["labelOnly"] = cell is null, ["access"] = access,
                ["today"] = dateButton && cell?.Date == Today, ["slot"] = cell is not null && !dateButton,
                ["pick"] = cell ?? new Cell(_day, -2), ["tiles"] = tiles
            });
        }
        if (month)
        {
            for (var c = 0; c < 7; c++)
                Place(0, c, days[c].Date.ToString("ddd"), days[c].Date.ToString("dddd"));
            for (var i = 0; i < days.Length; i++)
            {
                var (date, items) = days[i];
                var label = date.Month == _day.Month || _narrow ? date.Day.ToString() : date.ToString("d MMM");
                Place(i / 7 + 1, i % 7, label, date.ToLongDateString(), new(date, -2), items);
            }
        }
        else
        {
            var hours = Enumerable.Range(_hours ? 0 : 8, _hours ? 24 : 11).ToHashSet();
            static int Hour(DateOnly date, PlannerDayItem item) => item.IsAllDay ? -1 :
                item.StartsAt is { } time && DateOf(time) == date ? time.LocalDateTime.Hour : 0;
            foreach (var (date, items) in days) foreach (var item in items) hours.Add(Hour(date, item));
            hours.Add(-1);
            Place(0, 0, "Time", "Local time");
            for (var c = 0; c < days.Length; c++)
                Place(0, c + 1, days[c].Date.ToString("ddd d"), days[c].Date.ToLongDateString(), new(days[c].Date, -2));
            var row = 0;
            foreach (var h in hours.Order())
            {
                row++;
                var label = h < 0 ? "All day" : $"{h:00}:00";
                Place(row, 0, label, label);
                for (var c = 0; c < days.Length; c++)
                {
                    var (date, items) = days[c];
                    Place(row, c + 1, "", $"Add event · {date:d MMM} · {label}", new(date, h),
                        items.Where(item => Hour(date, item) == h).ToArray());
                }
            }
        }
        Set("columns", month ? "1fr 1fr 1fr 1fr 1fr 1fr 1fr" : "68 " + string.Join(' ', Enumerable.Repeat("1fr", columns - 1)));
        Set("rowsizes", string.Join(' ', Enumerable.Repeat("Auto", dates.Count / columns)));
        Set("dates", dates.ToArray());
    }

    private Row ListRow(Pick pick, string title, string meta, string group = "", bool task = false,
        bool complete = false, bool schedule = false, Guid? calendar = null, int order = -1, int count = 0) =>
        new()
        {
            ["id"] = pick.Key, ["pick"] = pick, ["title"] = title, ["meta"] = meta, ["access"] = title + " · " + meta,
            ["first"] = group.Length > 0, ["group"] = group, ["task"] = task,
            ["offer"] = schedule, ["completion"] = complete ? "Reopen" : "Complete", ["color"] = Colour(calendar),
            ["up"] = order > 0, ["down"] = order >= 0 && order < count - 1,
            ["list"] = false, ["listViewLabel"] = "", ["listViewAccess"] = "",
            ["listManageLabel"] = "", ["listManageAccess"] = "",
            ["moveUpAccess"] = "Move Burrow up", ["moveDownAccess"] = "Move Burrow down"
        };

    // Use the same unambiguous local date format for live and archived tasks.
    private static string TaskDate(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, Zone).ToString("d MMM yyyy HH:mm");

    private Row TaskRow(PlannerTask task) => TaskRow(task, readOnly: false);

    private Row TaskRow(PlannerTask task, bool readOnly)
    {
        var status = task.Status == PlannerTaskStatus.Completed;
        var cancelled = task.Status == PlannerTaskStatus.Cancelled;
        var meta = new List<string>
        {
            _allCollections.FirstOrDefault(c => c.Id == task.CollectionId)?.Name ?? "List unavailable"
        };
        if (readOnly) meta.Add("Archived · Read only");
        if (task.Priority != PlannerPriority.None) meta.Add(task.Priority.ToString() + " priority");
        if (status) meta.Add("Completed");
        if (cancelled) meta.Add("Cancelled");
        if (task.StartsAt is { } at) meta.Add(at.ToLocalTime().ToString("d MMM HH:mm"));
        else if (!status && !cancelled) meta.Add("Unscheduled");
        if (task.EstimatedMinutes is > 0) meta.Add(task.EstimatedMinutes + " min");
        if (task.DueAt is { } due) meta.Add((!readOnly && !status && !cancelled && due < DateTimeOffset.Now ? "Overdue · " : "Due ") +
            TaskDate(due));
        return ListRow(new("Task", task.Id), task.Title, string.Join("   ·   ", meta),
            task: !readOnly && !cancelled, complete: status, schedule: !readOnly && !status && !cancelled && task.StartsAt is null && !_narrow);
    }

    private void PresentRows(PlannerTask[] unscheduled)
    {
        var items = new List<Row>();
        var empty = "";
        var heading = "";
        var grid = _section == "Calendar" && _view != "Agenda";
        Set("timedGrid", grid && _view != "Month");
        Set("hoursLabel", _hours ? "Daytime" : "All hours");
        if (_section == "Calendar")
        {
            var (start, count) = Period();
            var days = Enumerable.Range(0, count).Select(i => start.AddDays(i))
                .Select(day => (Date: day, Items: DayItems(day))).ToArray();
            if (grid) GridDays(days);
            if (_view == "Agenda")
            {
                foreach (var (date, content) in days)
                {
                    var first = true;
                    foreach (var entry in content)
                    {
                        var calendar = _calendars.FirstOrDefault(x => x.Id == entry.CalendarId)?.Name ?? "Task";
                        var row = ListRow(Target(entry), entry.Title, Interval(entry) + "  ·  " + calendar,
                            first ? date.ToString("dddd, d MMMM") : "", entry.Kind == PlannerDayItemKind.Task,
                            entry.IsCompleted, calendar: entry.CalendarId);
                        row["id"] = Target(entry).Key + "-" + Iso(date);
                        items.Add(row);
                        first = false;
                    }
                }
                empty = "No events or scheduled tasks in these seven days.";
            }
            else if (_view is "Week" or "Day")
            {
                heading = $"Unscheduled tasks   ·   {unscheduled.Length}";
                items.AddRange(unscheduled.Select(TaskRow));
                empty = "All open tasks have a time.";
            }
        }
        else if (_section == "Tasks")
        {
            var readOnly = ViewingArchivedTasks;
            var candidates = (readOnly ? _allTasks : _tasks)
                .Where(task => !_selectedTaskList.HasValue || task.CollectionId == _selectedTaskList.Value).ToArray();
            var filtered = candidates.Where(x => (_filter == "All" ||
                _filter == "Completed" && x.Status == PlannerTaskStatus.Completed ||
                _filter == "Active" && x.Status is not (PlannerTaskStatus.Completed or PlannerTaskStatus.Cancelled)) &&
                (x.Title.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
                 x.Notes.Contains(_search, StringComparison.CurrentCultureIgnoreCase)));
            items.AddRange(filtered.Select(task => TaskRow(task, readOnly)));
            empty = candidates.Length == 0
                ? readOnly ? "No tasks are stored in this archived list." : _collections.Count == 0
                    ? "Create or restore a list to add tasks." : "No tasks yet. Add a task to plan your day."
                : "No tasks match this view.";
        }
        else if (_section == "Lists")
        {
            items.AddRange(CollectionRows());
            empty = "Create your first local task list.";
        }
        else if (_section == "Schedules")
        {
            foreach (var item in _schedules)
                items.Add(ListRow(new("Schedule", item.Id), item.Name, item.DueAt is { } due
                    ? "Starts " + due.ToLocalTime().ToString("ddd d MMM · HH:mm") + "  ·  Revision " + item.Revision
                    : "No time slots"));
            empty = "Create your first timetable from events and scheduled tasks.";
        }
        else if (_section == "Burrows")
        {
            var groups = _groups.Current?.Value.Items ?? [];
            for (var i = 0; i < groups.Length; i++)
                items.Add(ListRow(new("Burrow", groups[i].Id), groups[i].Name,
                    $"{groups[i].Links.Length} linked items", order: i, count: groups.Length));
            empty = _groups.Current is null ? "Burrows could not load. Check this profile’s settings and refresh." :
                "Group related work without moving the original entries.";
        }
        if (!grid)
        {
            Set("dates", Array.Empty<Row>()); Set("columns", "1fr"); Set("rowsizes", "Auto");
        }
        Set("hasGrid", grid);
        Set("items", items.ToArray());
        Set("listHeading", heading); Set("hasListHeading", heading.Length != 0);
        Set("empty", empty); Set("noItems", items.Count == 0 && empty.Length != 0);
    }
}
