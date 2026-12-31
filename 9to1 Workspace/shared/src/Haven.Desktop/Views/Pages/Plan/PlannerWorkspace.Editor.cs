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
    private PlannerEventTarget? _eventTarget;
    private PlannerCalendar[] _editorCalendars = [];
    private PlannerTask? _task;
    private PlannerTaskTarget? _taskTarget;
    private PlannerCollection[] _editorTaskCollections = [];
    private bool _scheduled, _allDay;
    private static InvalidOperationException Changed() =>
        new("This item changed or was removed. Cancel this draft and refresh Planner before editing it again.");

    private bool IsCurrentDisplayedOccurrence(Pick pick, PlannerEvent series)
    {
        if (pick.Occurrence <= 0 || pick.Id != series.Id) return false;
        var day = DateOf(new DateTimeOffset(pick.Occurrence, TimeSpan.Zero));
        return _allEvents.Any(projection => PlannerEventOperations.IsProjectionOf(projection, series) &&
            (projection.IsAllDay ? SourceDate(projection, projection.StartsAt) <= day &&
                day < SourceDate(projection, projection.EndsAt) : projection.StartsAt.UtcTicks == pick.Occurrence));
    }

    private async Task OpenAsync(Pick pick, CancellationToken token, bool linkedSource = false)
    {
        switch (pick.Kind)
        {
            case "Task":
                if (ViewingArchivedTasks && !linkedSource) await OpenArchivedTaskAsync(pick, token);
                else EditTask(await CurrentTaskAsync(pick, token), false);
                break;
            case "Event":
                var item = await _store.GetEventAsync(pick.Id, token);
                // A calendar tile carries one exact occurrence (or rendered
                // all-day date). A saved Burrow/Schedule reference addresses
                // the existing source series even outside the loaded period.
                if (item is null || item.DeletedAt is not null ||
                    !linkedSource && !IsCurrentDisplayedOccurrence(pick, item)) throw Changed();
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

    private async Task<PlannerTask?> ReadCurrentTaskAsync(Guid taskId, CancellationToken token) =>
        (await ReadCurrentTaskTargetAsync(taskId, token))?.Task;

    private async Task<PlannerTaskTarget?> ReadCurrentTaskTargetAsync(Guid taskId, CancellationToken token)
    {
        var target = await PlannerTaskTargets.ReadAsync(_store, taskId, includeArchived: false, token);
        return target is not null && _collections.Contains(target.Collection) &&
            target.Task.Status != PlannerTaskStatus.Cancelled && _tasks.Contains(target.Task) ? target : null;
    }

    private PlannerTaskTarget CapturedTask(PlannerTask task) =>
        _taskTarget is { } captured && captured.Task == task ? captured : throw Changed();

    private async Task ToggleAsync(Pick pick, CancellationToken token)
    {
        if (pick.Kind != "Task") throw Changed();
        var target = await ReadCurrentTaskTargetAsync(pick.Id, token) ?? throw Changed();
        await PlannerTaskOperations.ToggleCompletionAsync(_store, target, PlannerTaskListPolicy.ActiveOnly, token);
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
        Set("hasNotes", kind is "Task" or "Event"); Set("grouping", Grouping);
        Set("showName", true); Set("nameLabel", "Title"); Set("namePlaceholder", "Give it a title"); Set("nameEnabled", true);
        Set("saveVisible", true); Set("removeVisible", existing); Set("removeEnabled", existing);
        Set("removeLabel", "Delete"); Set("removeAccess", "Review deletion"); Set("confirmLabel", "Delete");
        Set("hasReadOnlyDetails", false); Set("readOnlyTitle", ""); Set("readOnlyDetails", "");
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
        var capturedLists = _collections.ToArray();
        _task = task;
        _editorTaskCollections = capturedLists;
        _taskTarget = task is null ? null : new(task, capturedLists.Single(list => list.Id == task.CollectionId));
        _event = null;
        _eventTarget = null;
        _editorCalendars = [];
        _listTarget = null;
        _scheduled = schedule || task?.StartsAt is not null;
        _allDay = false;
        Begin("Task", task?.Title ?? "", task is not null,
            "A due date is a deadline. Schedule a separate time to work on this task. Times use " + Zone.Id + ".");
        Set("lists", capturedLists.Select(c => c.Name).ToArray());
        var preferredList = task?.CollectionId ??
            (SelectedTaskList is { IsArchived: false } list ? list.Id : PlannerDefaults.PersonalCollectionId);
        Set("listIndex", Math.Max(0, Array.FindIndex(capturedLists, c => c.Id == preferredList)));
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
        var pattern = repeating ? PlannerRecurrence.Parse(item!.RecurrenceRule!) : null;
        if (pattern?.HasAdditionalFields == true || repeating && item?.TimeZoneId != Zone.Id)
            throw new InvalidOperationException("This series uses custom dates or a different timezone. Its original schedule has been preserved.");
        var source = item is null ? null : writable.SingleOrDefault(calendar => calendar.Id == item.CalendarId);
        if (item is not null && source is null) throw Changed();
        _task = null; _taskTarget = null; _editorTaskCollections = [];
        _listTarget = null;
        _event = item;
        _eventTarget = item is not null ? new(item, source!) : null;
        _editorCalendars = writable;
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
        PlannerEventScheduleEditor.Load(_vm, pattern, item?.StartsAt - item?.ReminderAt);
        Set("date", Iso(DateOnly.FromDateTime(start))); Set("start", start.ToString("HH:mm"));
        Set("endDate", Iso(last)); Set("end", end.ToString("HH:mm"));
        Set("location", item?.Location ?? ""); Set("notes", item?.Notes ?? "");
        Ready();
    }

    private static DateTimeOffset Local(string date, string clock)
    {
        if (!TimeOnly.TryParseExact(clock, ["H:mm", "HH:mm"], Format, DateTimeStyles.None, out var time))
            throw new FormatException("Use a 24-hour time like 09:30.");
        return PlannerScheduleTimes.AtLocal(ParseDate(date), time, Zone);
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
        // All-day events use source calendar dates; ordinary timed fields and
        // task deadlines use the display clock, without changing the series timezone.
        var allDayZone = _allDay && _event is { } existing
            ? TimeZoneInfo.FindSystemTimeZoneById(string.IsNullOrWhiteSpace(existing.TimeZoneId) ? "UTC" : existing.TimeZoneId) : Zone;
        var from = _allDay ? PlannerDayTimeline.StartOfDay(ParseDate(Field("date")), allDayZone)
            : Local(Field("date"), Field("start"));
        var to = _editor == "Task" ? from.AddMinutes(Duration()!.Value) :
            _allDay ? PlannerDayTimeline.StartOfDay(ParseDate(Field("endDate")).AddDays(1), allDayZone) :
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
            if (_editor == "Event")
            {
                if (PlannerEventScheduleEditor.Rule(_vm, start, Zone.Id) is { } rule)
                {
                    var dates = PlannerRecurrence.GetOccurrenceStarts(start, rule, Zone.Id, start,
                            DateTimeOffset.MaxValue, _lifetime.Token, _allDay)
                        .Skip(1).Take(3).Select(value => value.ToLocalTime().ToString(
                            _allDay ? "ddd d MMM yyyy" : "ddd d MMM HH:mm zzz")).ToArray();
                    label += dates.Length == 0 ? " · No later occurrences" : " · Next " + string.Join(", ", dates);
                }
                if (PlannerEventScheduleEditor.Reminder(_vm, start, _event?.StartsAt - _event?.ReminderAt) is { } reminder)
                    label += $" · Planner reminder {reminder.ToLocalTime():ddd d MMM HH:mm:ss zzz}";
            }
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
            "dueTime" or "location" or "priority" or "calendarIndex" or "listIndex" ||
            PlannerEventScheduleEditor.IsField(args.PropertyName))
        {
            if (_editor == "Event" && args.PropertyName is "repeatIndex" or "repeatEndIndex" or "reminderIndex")
                PlannerEventScheduleEditor.UpdateVisibility(_vm);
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
        if (_editor == "List" && _listTarget is { } list)
            Set("question", $"Archive “{list.Name}”? Its tasks and completion history remain stored locally. Restore it from Lists when needed.");
        else
        {
            var source = _event?.Title ?? _task?.Title ?? _schedule?.Schedule.Name ?? _burrow?.Name ?? "";
            var tail = Grouping ? " Linked items will be kept." :
                _event?.RecurrenceRule is not null ? " This removes the entire series." :
                _editor == "Task" ? " This also removes its completion history." : "";
            Set("question", $"Delete “{source}”?{tail}");
        }
        // Review focuses the safe response instead of implicitly selecting the
        // destructive operation. Footer controls remain outside scrolling.
        if (confirm) Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && _active && Editing && _confirm &&
                FindControlById("planner-editor-keep") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } keep)
                keep.Focus();
        }, DispatcherPriority.Input);
    }

    private async Task EditActionAsync(string action, object? parameter, CancellationToken token)
    {
        if (action == "Cancel")
        {
            CloseEditor();
            Present();
            return;
        }
        if (action == "Keep")
        {
            Confirm(false);
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && _active && Editing && !_confirm &&
                    FindControlById("planner-editor-remove") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } remove)
                    remove.Focus();
            }, DispatcherPriority.Input);
            return;
        }
        if (action == "Remove")
        {
            if (_vm.Get("removeVisible") is true && _vm.Get("removeEnabled") is true) Confirm(true);
            return;
        }
        if (action == "Confirm" && _confirm)
        {
            var isList = _editor == "List";
            if (isList) await ArchiveListAsync(token);
            else await DeleteAsync(token);
            CloseEditor();
            await RefreshAsync(token);
            Notice(isList ? "List archived. Its tasks and history are kept." : "Deleted.");
            return;
        }
        if (_confirm || _editor == "ArchivedTask") return;
        switch (action)
        {
            case "AllDay": _allDay = !_allDay; break;
            case "Allocate": _scheduled = !_scheduled; break;
            case "NudgeLater": Nudge(15); break;
            case "NudgeEarlier": Nudge(-15); break;
            case "Save":
                if (_vm.Get("saveVisible") is not true) return;
                var label = _editor;
                var restoring = _listTarget?.IsArchived == true;
                if (Grouping) await SaveGroupAsync(token);
                else if (_editor == "List") await SaveListAsync(token);
                else if (_editor == "Event") await SaveEventAsync(token);
                else if (_editor == "Task") await SaveTaskAsync(token);
                else return;
                CloseEditor();
                await RefreshAsync(token);
                Notice(restoring ? "List restored to active Planner." : label + " saved.");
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
        _event = null; _eventTarget = null; _editorCalendars = [];
        _task = null; _taskTarget = null; _editorTaskCollections = [];
        _listTarget = null; _burrow = null; _schedule = null;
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
        if (_editorCalendars.ElementAtOrDefault(Index("calendarIndex")) is not { } calendar)
            throw new InvalidOperationException("Select a current, editable local calendar.");
        if (_event is not null && _eventTarget is null) throw Changed();
        var draft = new PlannerEventDraft(title, Field("notes"), Field("location"), start, end, _allDay,
            PlannerEventScheduleEditor.Rule(_vm, start, Zone.Id),
            PlannerEventScheduleEditor.Reminder(_vm, start, _event?.StartsAt - _event?.ReminderAt),
            _event?.TimeZoneId ?? Zone.Id);
        await PlannerEventOperations.SaveAsync(_store, _eventTarget, calendar, draft,
            PlannerEventCalendarPolicy.LocalOnly, token);
        _day = DateOf(start);
    }

    private async Task SaveTaskAsync(CancellationToken token)
    {
        var title = TitleValue();
        if (_editorTaskCollections.ElementAtOrDefault(Index("listIndex")) is not { } list)
            throw new InvalidOperationException("Choose a current task list.");
        var estimate = Duration();
        DateTimeOffset? start = _scheduled ? Interval().Start : null;
        DateTimeOffset? due = Field("due").Length == 0 ? null : Local(Field("due"), Field("dueTime") == "" ? "23:59" : Field("dueTime"));
        if (due is null && Field("dueTime").Length > 0) throw new FormatException("Add a due date or clear the due time.");
        if (start > due) throw new FormatException("Schedule this task before its deadline or change its due date.");
        if (Index("priority") is < 0 or > 4) throw new FormatException("Choose a priority.");
        var status = _task?.Status is PlannerTaskStatus.Completed or PlannerTaskStatus.InProgress ?
            _task.Status : _scheduled ? PlannerTaskStatus.Planned : PlannerTaskStatus.Inbox;
        var draft = (_task is { } original ? PlannerTaskDraft.FromTask(original) : PlannerTaskDraft.New(list.Id, title, Zone.Id))
            with
            {
                CollectionId = list.Id, Title = title, Notes = Field("notes"), Priority = (PlannerPriority)Index("priority"),
                Status = status, EstimatedMinutes = estimate, StartsAt = start, DueAt = due
            };
        await PlannerTaskOperations.SaveAsync(_store, _task is { } captured ? CapturedTask(captured) : null,
            list, draft, PlannerTaskListPolicy.ActiveOnly, token);
        if (start.HasValue) _day = DateOf(start.Value);
        _search = ""; _filter = "All"; Set("query", "");
    }

    private async Task DeleteAsync(CancellationToken token)
    {
        if (_event is not null)
        {
            if (_eventTarget is not { } target) throw Changed();
            await PlannerEventOperations.DeleteAsync(_store, target, PlannerEventCalendarPolicy.LocalOnly, token);
        }
        else if (_task is not null)
        {
            await PlannerTaskOperations.DeleteAsync(_store, CapturedTask(_task), PlannerTaskListPolicy.ActiveOnly,
                PlannerTaskChildDeletion.RequireNoChildren, token);
        }
        else if (_schedule is not null)
            await _entities.DeleteAsync(PlannerStructuredEntityKind.Schedule,
                _schedule.Schedule.ScheduleId, _schedule.Schedule.Revision, token);
        else if (_burrow is not null)
            await SaveGroupsAsync(CurrentGroups().Where(b => b.Id != _burrow.Id).ToArray(), token);
        else throw Changed();
    }
}
