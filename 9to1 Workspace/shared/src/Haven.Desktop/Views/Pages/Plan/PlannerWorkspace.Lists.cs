using Haven.Application;
using Haven.Core;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Plan;

internal sealed partial class PlannerWorkspace
{
    // The same repository owns both active and archived collections. Keep
    // archived records available for explicit inspection and restoration, but
    // don't expose them as live task destinations or calendar work slots.
    private IReadOnlyList<PlannerCollection> _allCollections = [];
    private IReadOnlyList<PlannerTask> _allTasks = [];
    private Guid? _selectedTaskList;
    private PlannerCollection? _listTarget;
    private PlannerCollection? SelectedTaskList => _selectedTaskList is { } id
        ? _allCollections.SingleOrDefault(list => list.Id == id) : null;
    private bool ViewingArchivedTasks => _section == "Tasks" && SelectedTaskList?.IsArchived == true;

    // A rendered list row carries the actual observed revision and its
    // complete active order, not a bare id re-resolved against newer UI data.
    private sealed record ListPick(PlannerCollection List, PlannerCollection[] ActiveOrder);

    private PlannerCollection DemandDisplayedList(ListPick pick)
    {
        if (_section != "Lists" || !_allCollections.Contains(pick.List))
            throw new InvalidOperationException("That list changed or is unavailable. Refresh Planner first.");
        return pick.List;
    }

    private void EditList(PlannerCollection? list)
    {
        _task = null; _taskTarget = null; _editorTaskCollections = [];
        _event = null; _eventTarget = null; _editorCalendars = [];
        _schedule = null; _burrow = null;
        _scheduled = _allDay = false;
        _listTarget = list;
        var archived = list?.IsArchived == true;
        var context = list is null ? "Create a local list for related tasks." :
            archived ? "Restore this list and its tasks to active Planner. Its tasks and completion history remain unchanged." :
            "Rename or archive this list without deleting its tasks or completion history.";
        if (list is { IsArchived: false } && _collections.Count <= 1)
            context += " Keep at least one active list: create or restore another list before archiving this one.";
        Begin("List", list?.Name ?? "", list is not null, context);
        Set("editTitle", archived ? "Restore list" : list is null ? "New list" : "Edit list");
        Set("saveLabel", archived ? "Restore list" : list is null ? "Create list" : "Save list");
        Set("nameLabel", "List name");
        Set("namePlaceholder", "Enter a list name");
        Set("nameEnabled", !archived);
        Set("removeVisible", list is not null && !archived);
        Set("removeEnabled", list is not null && !archived && _collections.Count > 1);
        Set("removeLabel", "Archive");
        Set("removeAccess", "Review archive of this list");
        Set("confirmLabel", "Archive");
        Ready();
    }

    private async Task SaveListAsync(CancellationToken token)
    {
        if (_listTarget is { IsArchived: true } archived)
            await PlannerCollectionOperations.RestoreAsync(_store, archived, token);
        else if (_listTarget is { } current)
            await PlannerCollectionOperations.RenameAsync(_store, current, Field("name"), token);
        else
            await PlannerCollectionOperations.CreateAsync(_store, Field("name"), token);
    }

    private async Task ArchiveListAsync(CancellationToken token)
    {
        if (_listTarget is not { IsArchived: false } list) throw Changed();
        await PlannerCollectionOperations.ArchiveAsync(_store, list, token);
    }

    private async Task MoveListAsync(ListPick pick, int direction, CancellationToken token)
    {
        var target = DemandDisplayedList(pick);
        await PlannerCollectionOperations.MoveAsync(_store, pick.ActiveOrder, target, direction, token);
    }

    private void ViewListTasks(ListPick pick)
    {
        _selectedTaskList = DemandDisplayedList(pick).Id;
        _section = "Tasks"; _filter = "All"; _search = "";
        Set("query", "");
    }

    private IEnumerable<Row> CollectionRows()
    {
        var taskCounts = _allTasks.GroupBy(task => task.CollectionId)
            .ToDictionary(group => group.Key, group => group.Count());
        var capturedOrder = _collections.ToArray();
        var activeIndex = 0;
        var firstActive = true;
        var firstArchived = true;
        foreach (var list in _allCollections)
        {
            var count = taskCounts.GetValueOrDefault(list.Id);
            var group = list.IsArchived
                ? firstArchived ? "Archived lists" : ""
                : firstActive ? "Active lists" : "";
            if (list.IsArchived) firstArchived = false;
            else firstActive = false;
            var row = ListRow(new("List", list.Id), list.Name,
                $"{count} task{(count == 1 ? "" : "s")} · {(list.IsArchived ? "Archived" : "Active")}", group,
                order: list.IsArchived ? -1 : activeIndex++, count: _collections.Count);
            row["pick"] = new ListPick(list, capturedOrder);
            row["list"] = true;
            row["listManageLabel"] = list.IsArchived ? "Restore" : "Edit";
            row["listManageAccess"] = (list.IsArchived ? "Restore " : "Edit ") + list.Name;
            row["access"] = row["listManageAccess"] + " · " + count + " task" + (count == 1 ? "" : "s");
            row["listViewLabel"] = _narrow ? "Tasks" : list.IsArchived ? "View archived tasks" : "View tasks";
            row["listViewAccess"] = $"View {(list.IsArchived ? "archived " : "")}tasks in {list.Name}";
            row["moveUpAccess"] = $"Move {list.Name} earlier";
            row["moveDownAccess"] = $"Move {list.Name} later";
            yield return row;
        }
    }

    // Archived tasks stay discoverable as actual read-only records. This
    // separate presentation is not an edit target and cannot invoke Delete,
    // Save, Schedule or Complete. Restore the exact list before changing them.
    private async Task OpenArchivedTaskAsync(Pick pick, CancellationToken token)
    {
        var target = await PlannerTaskTargets.ReadAsync(_store, pick.Id, includeArchived: true, token);
        if (target is null || !target.Collection.IsArchived || SelectedTaskList?.Id != target.Collection.Id ||
            !_allCollections.Contains(target.Collection) || !_allTasks.Contains(target.Task)) throw Changed();
        var task = target.Task;
        _task = null; _taskTarget = null; _editorTaskCollections = [];
        _event = null; _eventTarget = null; _editorCalendars = [];
        _listTarget = null; _schedule = null; _burrow = null;
        _scheduled = _allDay = false;
        Begin("ArchivedTask", task.Title, false,
            "This task is stored in an archived list. Restore the list from Lists to make changes. Times use " + Zone.Id + ".");
        Set("editTitle", "Archived task");
        Set("showName", false);
        Set("saveVisible", false);
        Set("readOnlyTitle", task.Title);
        var details = new List<string> { target.Collection.Name + " · " + task.Status };
        if (task.Priority != PlannerPriority.None) details.Add("Priority: " + task.Priority);
        if (task.EstimatedMinutes is { } estimate) details.Add("Estimate: " + estimate + " min");
        if (task.StartsAt is { } start) details.Add("Work starts: " + TaskDate(start));
        if (task.DueAt is { } due) details.Add("Deadline: " + TaskDate(due));
        if (task.CompletedAt is { } completed) details.Add("Completed: " + TaskDate(completed));
        if (task.RecurrenceRule is { } recurrence) details.Add("Recurrence: " + recurrence);
        if (task.ReminderAt is { } reminder) details.Add("Reminder: " + TaskDate(reminder));
        if (!string.IsNullOrWhiteSpace(task.Notes)) details.Add("Notes\n" + task.Notes);
        Set("readOnlyDetails", string.Join("\n\n", details));
        Set("hasReadOnlyDetails", true);
        Ready();
    }
}
