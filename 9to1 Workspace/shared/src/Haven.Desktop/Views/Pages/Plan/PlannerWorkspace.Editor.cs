using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Plan;

internal sealed partial class PlannerWorkspace
{
    private string _editor = "";
    private PlannerEvent? _event;
    private PlannerTask? _task;
    private bool _scheduled, _allDay;
    private static readonly string?[] Rules = [null, "FREQ=DAILY", "FREQ=WEEKLY", "FREQ=MONTHLY", "FREQ=YEARLY"];
    private static InvalidOperationException Changed() =>
        new("This item changed or was removed. Cancel this draft and refresh Planner before editing it again.");

    private async Task OpenAsync(Pick pick, CancellationToken token)
    {
        switch (pick.Kind)
        {
            case "Task": EditTask(await CurrentTaskAsync(pick, token), false); break;
            case "Event":
                var item = await _store.GetEventAsync(pick.Id, token);
                if (item is null || item.DeletedAt is not null) throw Changed();
                if (!_calendars.Any(c => c.Id == item.CalendarId && (c.IsVisible || _selectedCalendar == c.Id)))
                    throw new InvalidOperationException("Show the source calendar to open this event.");
                if (item.IsReadOnly || !_calendars.Any(c => c.Id == item.CalendarId && CanEdit(c)))
                {
                    Notice($"{item.Title} · View only · {item.TimeZoneId}\n{item.Location}\n{item.Notes}");
                    return;
                }
                EditEvent(item, SourceDate(item, item.StartsAt), 9);
                break;
            case "Schedule" or "Burrow": await OpenGroupAsync(pick.Kind == "Burrow", pick.Id, token); break;
            default: throw Changed();
        }
    }

    private async Task<PlannerTask> CurrentTaskAsync(Pick pick, CancellationToken token)
    {
        if (pick.Kind != "Task") throw Changed();
        return await ReadCurrentTaskAsync(pick.Id, token) ?? throw Changed();
    }

    private async Task<PlannerTask?> ReadCurrentTaskAsync(Guid taskId, CancellationToken token)
    {
        var target = await PlannerTaskTargets.ReadAsync(_store, taskId, includeArchived: false, token);
        return target is not null && _collections.Contains(target.Collection) &&
            target.Task.Status != PlannerTaskStatus.Cancelled && _tasks.Contains(target.Task) ? target.Task : null;
    }

    private async Task ToggleAsync(Pick pick, CancellationToken token)
    {
        var task = await CurrentTaskAsync(pick, token);
        if (task.Status == PlannerTaskStatus.Completed)
            await _store.UpsertTaskAsync(task with
            {
                CompletedAt = null, UpdatedAt = DateTimeOffset.UtcNow,
                Status = task.StartsAt is null ? PlannerTaskStatus.Inbox : PlannerTaskStatus.Planned
            }, token);
        else await _store.CompleteTaskAsync(task.Id, DateTimeOffset.UtcNow, token);
    }

    private void Begin(string kind, string name, bool existing, string context)
    {
        if (!Editing)
            _editorReturnFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        _setting = true;
        _editor = kind;
        _changed = _confirm = false;
        var label = kind == "Burrow" ? kind : kind.ToLowerInvariant();
        Set("editTitle", (existing ? "Edit " : "New ") + label);
        Set("saveLabel", "Save " + label);
        Set("name", name); Set("context", context);
        Set("existing", existing);
        Set("taskDraft", kind == "Task"); Set("eventDraft", kind == "Event");
        Set("hasNotes", !Grouping); Set("grouping", Grouping);
        Set("confirming", false); Set("ordinary", true);
        Notice("");
    }

    private void Ready()
    {
        EditorVisibility();
        Present();
        _setting = false;
        Dispatcher.UIThread.Post(FocusEditor, DispatcherPriority.Input);
    }

    private void EditorVisibility()
    {
        Set("allDay", _allDay);
        Set("scheduled", _scheduled);
        Set("scheduleLabel", _scheduled ? "Unschedule" : "Schedule");
        var timed = _editor == "Event" || _editor == "Task" && _scheduled;
        Set("showTimes", timed);
        Set("showClock", timed && !_allDay);
        Set("showEnd", _editor == "Event" && !_allDay);
        if (timed) Preview();
    }

    private void EditTask(PlannerTask? task, bool schedule)
    {
        if (_collections.Count == 0 || task is not null && !_collections.Any(c => c.Id == task.CollectionId))
            throw new InvalidOperationException("This task needs an active list.");
        _task = task;
        _event = null;
        _scheduled = schedule || task?.StartsAt is not null;
        _allDay = false;
        Begin("Task", task?.Title ?? "", task is not null,
            "A due date is a deadline. Schedule a separate time to work on this task. Times use " + Zone.Id + ".");
        Set("lists", _collections.Select(c => c.Name).ToArray());
        Set("listIndex", Math.Max(0, _collections.ToList().FindIndex(c => c.Id == (task?.CollectionId ?? PlannerDefaults.PersonalCollectionId))));
        Set("priority", (int)(task?.Priority ?? PlannerPriority.None));
        Set("notes", task?.Notes ?? "");
        Set("minutes", task is null ? "30" : task.EstimatedMinutes?.ToString(Format) ?? "");
        Set("due", task?.DueAt is { } due ? Iso(DateOf(due)) : "");
        Set("dueTime", task?.DueAt?.ToLocalTime().ToString("HH:mm") ?? "");
        Set("date", task?.StartsAt is { } start ? Iso(DateOf(start)) : Iso(_day));
        Set("start", task?.StartsAt?.ToLocalTime().ToString("HH:mm") ?? "09:00");
        Ready();
        if (schedule && task?.StartsAt is null) _changed = true;
    }

    private void EditEvent(PlannerEvent? item, DateOnly date, int hour)
    {
        var writable = Writable;
        if (writable.Length == 0) throw new InvalidOperationException("No editable local calendar is available.");
        var repeating = !string.IsNullOrEmpty(item?.RecurrenceRule);
        var index = Array.IndexOf(Rules, item?.RecurrenceRule);
        if (index < 0 || repeating && item?.TimeZoneId != Zone.Id)
            throw new InvalidOperationException("This series uses custom dates or a different timezone. Its original schedule has been preserved.");
        _task = null;
        _event = item;
        _scheduled = false;
        _allDay = item?.IsAllDay ?? hour == -1;
        var start = item is null || _allDay ? date.ToDateTime(new TimeOnly(Math.Max(hour, 0), 0)) : item.StartsAt.LocalDateTime;
        if (_allDay) start = date.ToDateTime(new TimeOnly(9, 0));
        var end = item is null || _allDay ? start.AddHours(1) : item.EndsAt.LocalDateTime;
        var last = item?.IsAllDay == true ? SourceDate(item, item.EndsAt).AddDays(-1) : DateOnly.FromDateTime(end);
        Begin("Event", item?.Title ?? "", item is not null,
            (repeating ? "Editing the entire series. " : "") + "Local calendar · " + Zone.Id +
            (item is not null && item.TimeZoneId != Zone.Id ? " · Original timezone " + item.TimeZoneId : ""));
        Set("writable", writable.Select(c => c.Name + (c.IsVisible ? "" : " · hidden")).ToArray());
        Set("calendarIndex", Math.Max(0, Array.FindIndex(writable, c => c.Id == (item?.CalendarId ?? _selectedCalendar ?? PlannerDefaults.LocalCalendarId))));
        Set("repeatIndex", index);
        Set("date", Iso(DateOnly.FromDateTime(start))); Set("start", start.ToString("HH:mm"));
        Set("endDate", Iso(last)); Set("end", end.ToString("HH:mm"));
        Set("location", item?.Location ?? ""); Set("notes", item?.Notes ?? "");
        Ready();
    }

    private static DateTimeOffset Local(string date, string clock)
    {
        if (!TimeOnly.TryParseExact(clock, ["H:mm", "HH:mm"], Format, DateTimeStyles.None, out var time))
            throw new FormatException("Use a 24-hour time like 09:30.");
        var stamp = ParseDate(date).ToDateTime(time, DateTimeKind.Unspecified);
        if (Zone.IsAmbiguousTime(stamp) || Zone.IsInvalidTime(stamp))
            throw new FormatException("The clocks change at this time. Choose an unambiguous local time.");
        return new DateTimeOffset(stamp, Zone.GetUtcOffset(stamp));
    }

    private int? Duration()
    {
        if (!_scheduled && Field("minutes") == "") return null;
        if (!int.TryParse(Field("minutes"), NumberStyles.None, Format, out var minutes) || minutes is < 1 or > 525600)
            throw new FormatException("Use a positive estimate in minutes, up to one year.");
        return minutes;
    }

    private (DateTimeOffset Start, DateTimeOffset End) Interval()
    {
        var from = Local(Field("date"), _allDay ? "00:00" : Field("start"));
        var to = _editor == "Task" ? from.AddMinutes(Duration()!.Value) :
            _allDay ? Local(Iso(ParseDate(Field("endDate")).AddDays(1)), "00:00") :
            Local(Field("endDate"), Field("end"));
        if (to <= from) throw new FormatException("End must be after start. Check the dates and times.");
        return (from, to);
    }

    private void Preview()
    {
        try
        {
            var (start, end) = Interval();
            var label = _allDay ? $"All day · {Field("date")} through {Field("endDate")} inclusive" :
                $"{start.ToLocalTime():ddd d MMM HH:mm} – {end.ToLocalTime():ddd d MMM HH:mm} · {Zone.Id}";
            if (_editor == "Event" && Index("repeatIndex") is > 0 and < 5)
                label += $" · Next {PlannerRecurrence.GetNextOccurrence(start, Rules[Index("repeatIndex")], Zone.Id)?.ToLocalTime():d MMM}";
            Set("preview", label);
        }
        catch (Exception e) when (e is FormatException or ArgumentException) { Set("preview", e.Message); }
    }

    private void Nudge(int delta)
    {
        var (from, to) = Interval();
        var start = from.AddMinutes(delta).ToLocalTime();
        var end = to.AddMinutes(delta).ToLocalTime();
        Set("date", Iso(DateOf(start))); Set("start", start.ToString("HH:mm"));
        if (_editor != "Event") return;
        Set("endDate", Iso(DateOf(end))); Set("end", end.ToString("HH:mm"));
    }

    private void FieldChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_setting || !Editing || _busy) return;
        if (args.PropertyName is "name" or "date" or "start" or "endDate" or "end" or "minutes" or "notes" or "due" or
            "dueTime" or "location" or "priority" or "calendarIndex" or "listIndex" or "repeatIndex")
        {
            _changed = true;
            Notice("");
            if (_confirm) Confirm(false);
            if (_editor == "Event" || _scheduled) Preview();
        }
    }

    private void Confirm(bool confirm)
    {
        _confirm = confirm;
        Set("confirming", confirm); Set("ordinary", !confirm);
        var source = _event?.Title ?? _task?.Title ?? _schedule?.Schedule.Name ?? _burrow?.Name ?? "";
        var tail = Grouping ? " Linked items will be kept." :
            _event?.RecurrenceRule is not null ? " This removes the entire series." :
            _editor == "Task" ? " This also removes its completion history." : "";
        Set("question", $"Delete “{source}”?{tail}");
    }

    private async Task EditActionAsync(string action, object? parameter, CancellationToken token)
    {
        if (action == "Cancel")
        {
            CloseEditor();
            Present();
            return;
        }
        if (action == "Keep") { Confirm(false); return; }
        if (action == "Remove" && _vm.Get("existing") is true) { Confirm(true); return; }
        if (action == "Confirm" && _confirm)
        {
            await DeleteAsync(token);
            CloseEditor();
            await RefreshAsync(token);
            Notice("Deleted.");
            return;
        }
        if (_confirm) return;
        switch (action)
        {
            case "AllDay": _allDay = !_allDay; break;
            case "Allocate": _scheduled = !_scheduled; break;
            case "NudgeLater": Nudge(15); break;
            case "NudgeEarlier": Nudge(-15); break;
            case "Save":
                var label = _editor;
                if (Grouping) await SaveGroupAsync(token);
                else if (_editor == "Event") await SaveEventAsync(token);
                else await SaveTaskAsync(token);
                CloseEditor();
                await RefreshAsync(token);
                Notice(label + " saved.");
                return;
            default:
                if (Grouping) await GroupActionAsync(action, parameter, token);
                return;
        }
        _changed = true;
        EditorVisibility();
    }

    private void CloseEditor()
    {
        _editor = "";
        Set("editing", false); Set("browsing", true);
        _changed = _confirm = _setting = false;
        _event = null; _task = null; _burrow = null; _schedule = null;
        var previous = _editorReturnFocus;
        _editorReturnFocus = null;
        Notice("");
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && !Editing && previous?.IsAttachedToVisualTree() == true && previous.IsEffectivelyEnabled)
                previous.Focus();
        }, DispatcherPriority.Input);
    }

    private string TitleValue() => Field("name") is { Length: > 0 and <= 300 } title ? title :
        throw new InvalidOperationException("Enter a title of up to 300 characters.");

    private async Task SaveEventAsync(CancellationToken token)
    {
        var title = TitleValue();
        var (start, end) = Interval();
        if (Writable.ElementAtOrDefault(Index("calendarIndex")) is not { } calendar ||
            !(await _store.GetCalendarsAsync(false, token)).Contains(calendar))
            throw new InvalidOperationException("Select a current, editable local calendar.");
        var now = DateTimeOffset.UtcNow;
        if (_event is not null && await _store.GetEventAsync(_event.Id, token) != _event) throw Changed();
        if (Index("repeatIndex") is < 0 or > 4) throw new InvalidOperationException("Choose whether to repeat this event.");
        var item = new PlannerEvent(_event?.Id ?? Guid.NewGuid(), calendar.Id, title, Field("notes"), Field("location"),
            start, end, _allDay, Rules[Index("repeatIndex")], _event?.ReminderAt + (start - _event?.StartsAt), false,
            _event?.ProviderEventId, _event?.ProviderETag, _event?.CreatedAt ?? now, now, TimeZoneId: Zone.Id);
        await _store.UpsertEventAsync(item, token);
        _day = DateOf(start);
    }

    private async Task SaveTaskAsync(CancellationToken token)
    {
        var title = TitleValue();
        if (_collections.ElementAtOrDefault(Index("listIndex")) is not { } list ||
            !(await _store.GetCollectionsAsync(false, token)).Contains(list)) throw new InvalidOperationException("Choose a current task list.");
        var estimate = Duration();
        DateTimeOffset? start = _scheduled ? Interval().Start : null;
        DateTimeOffset? due = Field("due").Length == 0 ? null : Local(Field("due"), Field("dueTime") == "" ? "23:59" : Field("dueTime"));
        if (due is null && Field("dueTime").Length > 0) throw new FormatException("Add a due date or clear the due time.");
        if (start > due) throw new FormatException("Schedule this task before its deadline or change its due date.");
        if (Index("priority") is < 0 or > 4) throw new FormatException("Choose a priority.");
        var now = DateTimeOffset.UtcNow;
        if (_task is not null && await _store.GetTaskAsync(_task.Id, token) != _task) throw Changed();
        var status = _task?.Status is PlannerTaskStatus.Completed or PlannerTaskStatus.InProgress ?
            _task.Status : _scheduled ? PlannerTaskStatus.Planned : PlannerTaskStatus.Inbox;
        var item = new PlannerTask(_task?.Id ?? Guid.NewGuid(), list.Id, _task?.ParentTaskId, title, Field("notes"),
            (PlannerPriority)Index("priority"), status, _task?.TagsJson ?? "[]", estimate, start, due,
            _task?.RecurrenceRule, _task?.ReminderAt, _task?.CompletedAt, _task?.SortOrder ?? 0,
            _task?.CreatedAt ?? now, now, _task?.TimeZoneId ?? Zone.Id);
        await _store.UpsertTaskAsync(item, token);
        if (start.HasValue) _day = DateOf(start.Value);
        _search = ""; _filter = "All"; Set("query", "");
    }

    private async Task DeleteAsync(CancellationToken token)
    {
        if (_event is not null)
        {
            if (await _store.GetEventAsync(_event.Id, token) != _event ||
                !(await _store.GetCalendarsAsync(false, token)).Any(c => c.Id == _event.CalendarId && CanEdit(c))) throw Changed();
            await _store.DeleteEventAsync(_event.Id, DateTimeOffset.UtcNow, token);
        }
        else if (_task is not null)
        {
            if (await _store.GetTaskAsync(_task.Id, token) != _task) throw Changed();
            if ((await _store.GetTasksAsync(new(IncludeCompleted: true), token)).Any(t => t.ParentTaskId == _task.Id))
                throw new InvalidOperationException("Move the subtasks before deleting this task.");
            await _store.DeleteTaskAsync(_task.Id, token);
        }
        else if (_schedule is not null)
            await _entities.DeleteAsync(PlannerStructuredEntityKind.Schedule,
                _schedule.Schedule.ScheduleId, _schedule.Schedule.Revision, token);
        else if (_burrow is not null)
            await SaveGroupsAsync(CurrentGroups().Where(b => b.Id != _burrow.Id).ToArray(), token);
        else throw Changed();
    }
}
