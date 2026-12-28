using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Home;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Plan;

/// <summary>Haven provides the profile and operation lifetime. Planner owns every dated record.</summary>
internal sealed partial class PlannerWorkspace : UserControl, ILocalWorkspaceContent, ICuiActionDispatcher
{
    private readonly IPlannerRepository _store;
    private readonly PlannerCalendarConnections _calendarConnections;
    private readonly PlannerStructuredEntityService _entities;
    private readonly HavenLayoutPreferences<PlannerGroups> _groups;
    private readonly WorkspaceAction _run;
    private Guid? _initialTask;
    private readonly CuiViewModel _vm = new();
    private readonly CuiControlLoader _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly CancellationTokenSource _lifetime = new();
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Local;
    private static readonly CultureInfo Format = CultureInfo.InvariantCulture;
    private DateOnly _day = Today;
    private string _section = "Calendar", _view = "Month", _filter = "All", _search = "";
    private bool _narrow, _hours, _busy, _active, _jump, _setting, _changed, _confirm, _disposed;
    private IReadOnlyList<PlannerCalendar> _calendars = [];
    private IReadOnlyList<PlannerCollection> _collections = [];
    private IReadOnlyList<PlannerEvent> _events = [], _allEvents = [];
    private Guid? _selectedCalendar;
    private bool _addingCalendar;
    private Control? _editorReturnFocus;
    private IReadOnlyList<PlannerTask> _tasks = [];
    private IReadOnlyList<PlannerStructuredEntityEnvelope> _schedules = [];
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private static bool CanEdit(PlannerCalendar item) =>
        PlannerEventOperations.CanWrite(item, PlannerEventCalendarPolicy.LocalOnly);
    private PlannerCalendar[] Writable => _calendars.Where(CanEdit).ToArray();
    private bool Editing => _editor.Length != 0;
    private bool Grouping => _editor is "Schedule" or "Burrow";
    private void Set(string key, object value) => _vm.Set(key, value);
    private string Field(string key) => _vm.Get(key)?.ToString()?.Trim() ?? "";
    private int Index(string key) => _vm.Get(key) is int n ? n : -1;
    private Control? FindControlById(string id) => this.GetVisualDescendants().OfType<Control>()
        .FirstOrDefault(control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);
    private void FocusEditor()
    {
        if (_disposed || !Editing) return;
        if (FindControlById("planner-editor-dialog") is { } dialog)
            KeyboardNavigation.SetTabNavigation(dialog, KeyboardNavigationMode.Cycle);
        if (FindControlById("planner-title") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } title)
            title.Focus();
        else if (FindControlById("planner-editor-back") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } back)
            back.Focus();
    }
    private void Notice(string text)
    {
        if (Editing && text.Length != 0 && text == Field("preview")) text = "";
        Set("notice", text);
        Set("hasNotice", text.Length != 0);
    }

    internal PlannerWorkspace(IPlannerRepository store, PlannerStructuredEntityService entities, WorkspaceAction run,
        HavenLayoutPreferences<PlannerGroups> groups, PlannerCalendarConnections calendarConnections, Guid? initialTask = null)
    {
        _initialTask = initialTask;
        _store = store;
        _calendarConnections = calendarConnections;
        _entities = entities;
        _run = run;
        _groups = groups;
        _loader.SetSurface("Planner");
        _loader.SetAppearance(CuiThemeScopeApplier.DetectAppearance());
        _loader.SetBindingContext(_vm);
        _loader.SetActionDispatcher(this);
        foreach (var key in ("name location notes date start endDate end minutes due dueTime preview activity membersLabel " +
            "question editTitle saveLabel context query scheduleLabel nameLabel namePlaceholder removeLabel removeAccess confirmLabel readOnlyTitle readOnlyDetails").Split(' ')) Set(key, "");
        foreach (var key in "lists writable options".Split(' ')) Set(key, Array.Empty<string>());
        foreach (var key in "listIndex calendarIndex optionIndex priority repeatIndex".Split(' ')) Set(key, -1);
        foreach (var key in ("taskDraft eventDraft hasNotes grouping allDay scheduled existing confirming " +
            "hasOptions ordinary showClock showEnd showTimes showName nameEnabled saveVisible removeVisible removeEnabled hasReadOnlyDetails hasTaskListFilter allowNewTask").Split(' ')) Set(key, false);
        Set("links", Array.Empty<Row>());
        Set("priorities", Enum.GetNames<PlannerPriority>());
        Set("repeats", new[] { "Never", "Daily", "Weekly", "Monthly", "Yearly" });
        Set("jumpDate", Iso(_day));
        Set("calendarName", "");
        Set("addingCalendar", false);
        Notice("");
        Present();
        using var resource = GetType().Assembly.GetManifestResourceStream("Haven.Desktop.Planner.cui")
            ?? throw new InvalidDataException("The Planner view is missing.");
        using var reader = new StreamReader(resource);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "Planner.cui");
        var view = _loader.TryLoad(document);
        var errors = parser.Diagnostics.Diagnostics.Concat(view.Diagnostics)
            .Where(x => x.Severity == CuiDiagnosticSeverity.Error).ToArray();
        if (view.Root is null || errors.Length != 0)
        {
            foreach (var error in errors.Take(5)) Console.Error.WriteLine("[Planner CUI] " + error);
            _loader.Dispose();
            throw new InvalidDataException("Could not load Planner.");
        }
        _loader.WireBindings(view.Root);
        Content = view.Root;
        _vm.PropertyChanged += FieldChanged;
        _clock.Tick += Tick;
        SizeChanged += (_, _) =>
        {
            var narrow = Bounds.Width is > 0 and < 940;
            if (_disposed) return;
            var changed = narrow != _narrow;
            _narrow = narrow;
            if (!changed) { Present(); return; }
            if (narrow && _view == "Week") _view = "Agenda";
            Present();
        };
        KeyDown += OnPlannerKey;
        // A linked task can be prepared before the original tab is published.
        // Focus the actual editor once this control is mounted as well.
        AttachedToVisualTree += (_, _) =>
        {
            if (Editing) Dispatcher.UIThread.Post(FocusEditor, DispatcherPriority.Input);
        };
    }

    bool ILocalWorkspaceContent.CanLeave => !_busy && !_changed && _loader.WhenActionsIdleAsync().IsCompletedSuccessfully;
    Task ILocalWorkspaceContent.FinishAsync() => _loader.WhenActionsIdleAsync();

    public async Task ActivateAsync(CancellationToken token)
    {
        _active = true;
        _clock.Start();
        await ObserveAsync(async ct =>
        {
            await Task.Run(() => _store.EnsureDefaultsAsync(ct), ct);
            if (_initialTask.HasValue) _section = "Tasks";
            await RefreshAsync(ct);
            if (_initialTask is { } taskId)
            {
                _initialTask = null;
                // LocalWorkspaceContent has admitted the original profile before
                // this callback. Resolve against that existing repository only.
                var task = await ReadCurrentTaskAsync(taskId, ct);
                ct.ThrowIfCancellationRequested();
                if (!_active) return;
                if (task is null)
                {
                    Notice("That Planner task is unavailable in this profile or active list. No task was opened.");
                    return;
                }
                EditTask(task, false);
            }
        }, token);
    }

    public void Deactivate()
    {
        _active = false;
        _clock.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Deactivate();
        _lifetime.Cancel();
        _clock.Tick -= Tick;
        _vm.PropertyChanged -= FieldChanged;
        _loader.Dispose();
        _lifetime.Dispose();
        Content = null;
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (_busy || !_active || !IsEffectivelyVisible) return;
        if (Editing)
        {
            if (_editor == "Schedule") ScheduleProgress();
            return;
        }
        await _run(() => ObserveAsync(RefreshAsync, _lifetime.Token));
    }

    private async void OnPlannerKey(object? sender, KeyEventArgs e)
    {
        if (!_active || e.Handled || _busy) return;
        var command = (e.Key, e.KeyModifiers) switch
        {
            (Key.S, KeyModifiers.Control) when Editing && !_confirm && _vm.Get("saveVisible") is true => "Save",
            (Key.Escape, KeyModifiers.None) when _confirm => "Keep",
            (Key.Escape, KeyModifiers.None) when Editing && !_changed => "Cancel",
            (Key.Enter, KeyModifiers.None) when !Editing && _jump => "Go",
            (Key.Enter, KeyModifiers.None) when !Editing && _section == "Tasks" => "Filter",
            (Key.Left, KeyModifiers.Alt) when !Editing && _section == "Calendar" => "Previous",
            (Key.Right, KeyModifiers.Alt) when !Editing && _section == "Calendar" => "Next",
            _ => null
        };
        if (command is null) return;
        e.Handled = true;
        await DispatchAsync("planner." + command, null);
    }

    private async Task ObserveAsync(Func<CancellationToken, Task> action, CancellationToken token)
    {
        if (_busy || !_active) return;
        _busy = true;
        try { await action(token); }
        catch (OperationCanceledException) when (!_active || token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_active)
                Notice(ex is ArgumentException or InvalidOperationException or FormatException or InvalidDataException ?
                    ex.Message : "Planner could not complete that change. Refresh to check the saved records.");
        }
        finally { _busy = false; }
    }

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (!_active || _busy || !command.StartsWith("planner.", StringComparison.Ordinal)) return;
        await _run(() => ObserveAsync(async token =>
        {
            Notice("");
            var action = command[8..];
            if (Editing)
            {
                await EditActionAsync(action, parameter, token);
                return;
            }
            switch (action)
            {
                case "Calendar" or "Tasks" or "Lists" or "Schedules" or "Burrows" or "Connections":
                    _providerDisconnect = null;
                    _section = action;
                    _jump = false;
                    break;
                case "Day" or "Week" or "Month" or "Agenda": _view = action; break;
                case "Today": _day = Today; break;
                case "Previous" or "Next":
                    var step = action == "Next" ? 1 : -1;
                    _day = _view switch
                    {
                        "Month" => _day.AddMonths(step),
                        "Day" => _day.AddDays(step),
                        _ => _day.AddDays(step * 7)
                    };
                    break;
                case "Jump": _jump = !_jump; Set("jumpDate", Iso(_day)); Present(); return;
                case "Go": _day = ParseDate(Field("jumpDate")); _jump = false; break;
                case "Hours": _hours = !_hours; Present(); return;
                case "New":
                    if (_section == "Connections") return;
                    if (_section is "Burrows" or "Schedules") await OpenGroupAsync(_section == "Burrows", null, token);
                    else if (_section == "Lists") EditList(null);
                    else if (_section == "Tasks")
                    {
                        if (ViewingArchivedTasks) throw new InvalidOperationException("Restore this list before adding tasks.");
                        EditTask(null, false);
                    }
                    else EditEvent(null, _day, 9);
                    return;
                case "NewTask":
                    if (ViewingArchivedTasks) throw new InvalidOperationException("Restore this list before adding tasks.");
                    if (SelectedTaskList?.IsArchived == true) _selectedTaskList = null;
                    _section = "Tasks";
                    EditTask(null, false); return;
                case "ViewListTasks" when parameter is ListPick list:
                    ViewListTasks(list); break;
                case "ClearTaskList" when _section == "Tasks":
                    _selectedTaskList = null; _filter = "All"; _search = ""; Set("query", ""); break;
                case "All" or "Active" or "Completed": _filter = action; Present(); return;
                case "Filter": _search = Field("query"); Present(); return;
                case "Clear": _search = ""; _filter = "All"; Set("query", ""); Present(); return;
                case "AllCalendars": _selectedCalendar = null; _section = "Calendar"; break;
                case "SelectCalendar" when parameter is Guid chosen:
                    if (!_calendars.Any(c => c.Id == chosen)) throw Changed();
                    _selectedCalendar = chosen; _section = "Calendar"; break;
                case "AddCalendar":
                    _addingCalendar = true; Set("calendarName", ""); Present(); return;
                case "CancelCalendar":
                    _addingCalendar = false; Set("calendarName", ""); Present(); return;
                case "CreateCalendar":
                    var name = Field("calendarName");
                    if (name.Length is < 1 or > 100) throw new ArgumentException("Enter a calendar name of up to 100 characters.");
                    var calendarId = Guid.NewGuid();
                    await _store.UpsertCalendarAsync(new PlannerCalendar(calendarId, null, CalendarProviderKind.Local,
                        calendarId.ToString("N"), name, "#365DAB", CalendarPermission.Owner, true, DateTimeOffset.UtcNow), token);
                    _selectedCalendar = calendarId; _addingCalendar = false; Set("calendarName", "");
                    _section = "Calendar"; break;
                case "ToggleCalendar" when parameter is Guid id:
                    var shown = _calendars.Single(x => x.Id == id);
                    var current = (await _store.GetCalendarsAsync(false, token)).SingleOrDefault(x => x.Id == id);
                    if (current != shown) throw Changed();
                    await _store.UpsertCalendarAsync(shown with
                        { IsVisible = !shown.IsVisible, UpdatedAt = DateTimeOffset.UtcNow }, token);
                    break;
                case "Select" when parameter is Cell date: _day = date.Date; _view = "Day"; break;
                case "Slot" when parameter is Cell slot: EditEvent(null, slot.Date, slot.Hour); return;
                case "Open" when parameter is ListPick list: EditList(DemandDisplayedList(list)); return;
                case "Open" or "Tile" when parameter is Pick item: await OpenAsync(item, token); return;
                case "Schedule" when parameter is Pick item: EditTask(await CurrentTaskAsync(item, token), true); return;
                case "Toggle" when parameter is Pick item: await ToggleAsync(item, token); break;
                case "MoveUp" or "MoveDown" when parameter is ListPick list:
                    await MoveListAsync(list, action == "MoveUp" ? -1 : 1, token);
                    break;
                case "MoveUp" or "MoveDown" when parameter is Pick item:
                    if (item.Kind != "Burrow" || _section != "Burrows") throw Changed();
                    await MoveBurrowAsync(item.Id, action == "MoveUp" ? -1 : 1, token);
                    break;
                case "ProviderConnect" or "ProviderSync" or "ProviderDisconnect" or "ProviderConfirmDisconnect" or "ProviderCancelDisconnect"
                    or "ConflictKeepHaven" or "ConflictKeepProvider" or "ConflictDuplicate":
                    if (_section != "Connections") throw new InvalidOperationException("Open calendar accounts first.");
                    await ConnectionActionAsync(action, parameter, token);
                    return;
                case "Refresh": break;
                default: throw new InvalidOperationException("Choose a current Planner item.");
            }
            await RefreshAsync(token);
        }, cancellationToken));
    }

    private async Task RefreshAsync(CancellationToken token)
    {
        var (first, count) = Period();
        // All-day events use their original calendar dates. Include enough
        // margin for provider offsets before projecting into the visible days.
        var from = StartOfDay(first.AddDays(-2));
        var to = StartOfDay(first.AddDays(count + 2));
        var loaded = await Task.Run(async () =>
        {
            var calendars = await _store.GetCalendarsAsync(false, token);
            var collections = await _store.GetCollectionsAsync(true, token);
            var tasks = await _store.GetTasksAsync(new(IncludeCompleted: true), token);
            var events = await _store.GetEventsAsync(from, to, null, token);
            var schedules = new List<PlannerStructuredEntityEnvelope>();
            string? cursor = null;
            do
            {
                var page = await _entities.ListAsync(new(PlannerStructuredEntityKind.Schedule,
                    PageSize: 100, ContinuationToken: cursor), token);
                schedules.AddRange(page.Items);
                cursor = page.ContinuationToken;
            } while (cursor is not null);
            return (calendars, collections, tasks, events, schedules);
        }, token);
        if (!_active) return;
        _calendars = loaded.calendars;
        _allCollections = loaded.collections;
        _collections = loaded.collections.Where(list => !list.IsArchived).ToArray();
        _allTasks = loaded.tasks;
        var activeListIds = _collections.Select(list => list.Id).ToHashSet();
        _tasks = loaded.tasks.Where(task => task.Status != PlannerTaskStatus.Cancelled &&
            activeListIds.Contains(task.CollectionId)).ToArray();
        if (_selectedTaskList.HasValue && SelectedTaskList is null)
        {
            _selectedTaskList = null;
            Notice("That list is no longer available. Showing active lists.");
        }
        _allEvents = loaded.events;
        _events = loaded.events.Where(x => _calendars.Any(c => c.Id == x.CalendarId && c.IsVisible)).ToArray();
        if (_selectedCalendar is { } selected && !_calendars.Any(c => c.Id == selected)) _selectedCalendar = null;
        _schedules = loaded.schedules;
        if (_groups.Current is null || _section == "Burrows") await _groups.RestoreAsync(token);
        if (_section == "Connections") await RefreshConnectionsAsync(token);
        Present();
    }

    private void Present()
    {
        if (_disposed) return;
        Set("narrow", _narrow);
        Set("sidebar", !_narrow);
        Set("outerGap", _narrow ? 0 : 23);
        Set("dialogWidth", Math.Min(600, Math.Max(240, Bounds.Width > 0 ? Bounds.Width - 32 : 600)));
        Set("dialogHeight", Math.Max(200, Bounds.Height > 0 ? Bounds.Height - 32 : 620));
        Set("pageMargin", _narrow ? "13" : "19 16 25 19");
        Set("titleSize", _narrow ? 20 : 25);
        Set("editing", Editing);
        Set("browsing", !Editing);
        if (Editing) return;
        var now = DateTimeOffset.Now;
        var unscheduled = _tasks.Where(x => x.StartsAt is null && x.Status != PlannerTaskStatus.Completed).ToArray();
        Set("summary", $"{unscheduled.Length} unscheduled · {_tasks.Count(t => t.DueAt < now && t.Status != PlannerTaskStatus.Completed)} overdue");
        Set("addingCalendar", _addingCalendar);
        Set("allCalendars", _selectedCalendar is null);
        Set("calendars", _calendars.Select(c => new Row
        {
            ["id"] = c.Id, ["title"] = c.Name, ["selected"] = _selectedCalendar == c.Id,
            ["meta"] = $"{c.Provider} · {(CanEdit(c) ? "Editable" : "View only")} · {(c.IsVisible ? "On" : "Off")}",
            ["access"] = (c.IsVisible ? "Hide " : "Show ") + c.Name,
            ["selectAccess"] = "View " + c.Name,
            ["icon"] = c.IsVisible ? "icon:check-circle" : "icon:calendar"
        }).ToArray());
        foreach (var key in new[] { "Calendar", "Tasks", "Lists", "Schedules", "Burrows", "Connections" }) Set("is" + key, _section == key);
        foreach (var key in new[] { "Month", "Week", "Day", "Agenda" }) Set("is" + key, _view == key);
        foreach (var key in new[] { "All", "Active", "Completed" }) Set("is" + key, _filter == key);
        Set("jumping", _jump && _section == "Calendar");
        Set("filtered", _filter != "All" || _search.Length > 0 || Field("query").Length > 0);
        Set("hasTaskListFilter", _selectedTaskList.HasValue);
        Set("allowNewTask", _collections.Count > 0 && !ViewingArchivedTasks);
        Set("showNew", _section != "Connections" && (_section != "Tasks" || _collections.Count > 0 && !ViewingArchivedTasks));
        Set("newLabel", _section switch
        {
            "Calendar" => "+  New event", "Tasks" => "+  Add task", "Lists" => "+  New list", "Schedules" => "+  New schedule", _ => "+  New Burrow"
        });
        Set("title", _section == "Calendar" ? PeriodLabel() : _section == "Connections" ? "Calendar accounts" :
            _section == "Tasks" && SelectedTaskList is { } list ? list.Name : _section);
        Set("subtitle", _section switch
        {
            "Calendar" => (_selectedCalendar is { } calendar ? (_calendars.FirstOrDefault(c => c.Id == calendar)?.Name ?? "Calendar") + "  ·  " : "All calendars  ·  ") + Zone.Id + "  ·  " + (_view == "Month" ? "Choose a day to see its times" :
                _view == "Agenda" ? "Next seven days" : "Choose a free time to add an event"),
            "Tasks" => (ViewingArchivedTasks ? "Archived list · Read only · Restore from Lists" :
                (SelectedTaskList is null ? "All active lists · " : "Task list · ") + "Ordered by due date") +
                (_search.Length == 0 ? "" : "  ·  Matching “" + _search + "”"),
            "Lists" => "Create, rename, reorder, archive and restore your local task lists.",
            "Schedules" => "Timetables built from your events and scheduled tasks",
            "Connections" => "Manage provider connections and review calendar sync conflicts",
            _ => "Keep related tasks, events and schedules together"
        });
        PresentConnections();
        PresentRows(unscheduled);
    }
}
