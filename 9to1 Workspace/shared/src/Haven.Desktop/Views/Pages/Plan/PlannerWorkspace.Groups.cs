using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Plan;

// Burrows are profile navigation lists. Store only references, never copies
// of a calendar record, its private fields, or permission to open it.
internal sealed record PlannerBurrow(Guid Id, string Name, PlannerEntityReference[] Links);
internal sealed record PlannerGroups(PlannerBurrow[] Items)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => Items is { Length: <= 500 } &&
        Items.All(x => x is { Name.Length: > 0 and <= 300, Links.Length: <= 500 } && x.Id != Guid.Empty &&
            x.Links.All(r => r is { AppId: "plan", EntityType: "Task" or "Event" or "Schedule" } &&
                Guid.TryParseExact(r.EntityId, "N", out var id) && id != Guid.Empty) &&
            x.Links.Distinct().Count() == x.Links.Length) && Items.Select(x => x.Id).Distinct().Count() == Items.Length;
}

internal sealed partial class PlannerWorkspace
{
    private sealed record Link(Pick Target, string Title, string Detail, PlannerScheduleItem? Slot = null);
    private readonly List<Link> _links = [];
    private Link[] _options = [];
    private PlannerScheduleAggregate? _schedule;
    private PlannerBurrow? _burrow;
    private PlannerBurrow[] CurrentGroups() => _groups.Current?.Value.Items ??
        throw new InvalidOperationException("Reload the Burrows list to verify this profile before saving.");

    private static PlannerEntityReference Reference(Pick pick) => new("plan", pick.Kind, pick.Id.ToString("N"));
    private static string Range(DateTimeOffset start, DateTimeOffset end) =>
        $"{start.ToLocalTime():ddd d MMM, HH:mm} – " +
        end.ToLocalTime().ToString(DateOf(start) == DateOf(end) ? "HH:mm" : "d MMM HH:mm");

    private IEnumerable<Link> Candidates(bool burrow)
    {
        foreach (var item in _events.Where(e => burrow || !e.IsAllDay))
        {
            var target = new Pick("Event", item.Id, burrow ? 0 : item.StartsAt.UtcTicks);
            var when = item.IsAllDay ? SourceDate(item, item.StartsAt).ToString("d MMM") + " · All day" :
                Range(item.StartsAt, item.EndsAt);
            yield return new(target, item.Title, "Event · " + when, burrow ? null :
                new(Guid.NewGuid(), item.Title, item.StartsAt, item.EndsAt, null, null, item.Location,
                    [Reference(target)], EventId: item.Id, Revision: 1));
        }
        foreach (var task in _tasks)
        {
            var target = new Pick("Task", task.Id);
            if (task.StartsAt is { } start && task.EstimatedMinutes is > 0)
            {
                var end = start.AddMinutes(task.EstimatedMinutes.Value);
                yield return new(target, task.Title, "Task · " + Range(start, end), burrow ? null :
                    new(Guid.NewGuid(), task.Title, start, end, null, null, null,
                        [Reference(target)], PlannerTaskId: task.Id, Revision: 1));
            }
            else if (burrow) yield return new(target, task.Title, "Task · " + task.Status);
        }
        if (burrow)
            foreach (var item in _schedules) yield return new(new("Schedule", item.Id), item.Name, "Schedule");
    }

    private async Task OpenGroupAsync(bool burrow, Guid? id, CancellationToken token)
    {
        _links.Clear();
        _task = null; _taskTarget = null; _editorTaskCollections = [];
        _event = null; _eventTarget = null; _editorCalendars = []; _listTarget = null;
        _scheduled = _allDay = false;
        _schedule = null; _burrow = null;
        if (burrow)
        {
            var saved = CurrentGroups();
            if (id is not null)
            {
                _burrow = saved.FirstOrDefault(x => x.Id == id) ?? throw Changed();
                var available = Candidates(true).DistinctBy(x => x.Target).ToDictionary(x => x.Target);
                foreach (var link in _burrow.Links)
                {
                    var pick = new Pick(link.EntityType, Guid.ParseExact(link.EntityId, "N"));
                    if (available.TryGetValue(pick, out var row)) _links.Add(row);
                    else if (pick.Kind == "Event" && await _store.GetEventAsync(pick.Id, token) is { DeletedAt: null } entry &&
                        _calendars.Any(c => c.Id == entry.CalendarId && c.IsVisible))
                        _links.Add(new(pick, entry.Title, "Event · " + Range(entry.StartsAt, entry.EndsAt)));
                    else _links.Add(new(pick, "Unavailable " + pick.Kind.ToLowerInvariant(), "Source is hidden or missing"));
                }
            }
        }
        else if (id is not null)
        {
            _schedule = await _entities.GetScheduleAsync(id.Value, token) ?? throw Changed();
            foreach (var slot in _schedule.Items.OrderBy(s => s.StartsAt))
            {
                var target = slot.EventId is { } eventId ? new Pick("Event", eventId, slot.StartsAt.UtcTicks) :
                    slot.PlannerTaskId is { } taskId ? new Pick("Task", taskId) : new Pick("Slot", slot.ScheduleItemId);
                var info = Range(slot.StartsAt, slot.EndsAt);
                var title = slot.Title;
                if (slot.PlannerTaskId is { } task)
                {
                    var current = _tasks.FirstOrDefault(x => x.Id == task);
                    if (current is null) info += " · Task unavailable";
                    else
                    {
                        title = current.Title;
                        if (current.StartsAt is null) info += " · Task now unscheduled";
                        else if (current.StartsAt != slot.StartsAt || current.EstimatedMinutes != (slot.EndsAt - slot.StartsAt).TotalMinutes)
                            info += " · Task time changed";
                    }
                }
                else if (slot.EventId is { } source)
                {
                    var current = await _store.GetEventAsync(source, token);
                    if (current is null || current.DeletedAt is not null ||
                        !_calendars.Any(c => c.Id == current.CalendarId && c.IsVisible)) info += " · Event unavailable";
                    else
                    {
                        title = current.Title;
                        if (current.RecurrenceRule is null &&
                            (current.StartsAt != slot.StartsAt || current.EndsAt != slot.EndsAt)) info += " · Event time changed";
                    }
                }
                _links.Add(new(target, title, info, slot with { Title = title }));
            }
        }
        Begin(burrow ? "Burrow" : "Schedule", _burrow?.Name ?? _schedule?.Schedule.Name ?? "", id is not null,
            burrow ? "Organise links without moving the originals. Choose a saved link to open its source." :
            "Add timed events and scheduled tasks. Slots keep their chosen times, ordered in " + Zone.Id + ".");
        RenderLinks();
        Ready();
    }

    private void RenderLinks()
    {
        var burrow = _editor == "Burrow";
        var selected = _links.Select(x => x.Target).ToHashSet();
        _options = Candidates(burrow).DistinctBy(row => row.Target).Where(row => !selected.Contains(row.Target))
            .OrderBy(x => x.Slot?.StartsAt).ThenBy(x => x.Title).ToArray();
        Set("hasOptions", _options.Length > 0);
        Set("options", _options.Select(x => x.Title + "  ·  " + x.Detail).ToArray());
        Set("optionIndex", _options.Length > 0 ? 0 : -1);
        Set("membersLabel", $"{(burrow ? "Linked items" : "Time slots")}   ·   {_links.Count}");
        Set("links", _links.Select((link, i) => new Row
        {
            ["id"] = link.Slot?.ScheduleItemId.ToString("N") ?? link.Target.Key,
            ["title"] = link.Title, ["meta"] = link.Detail, ["pick"] = link,
            ["access"] = "Open " + link.Title, ["canVisit"] = link.Target.Kind != "Slot",
            ["up"] = burrow && i > 0, ["down"] = burrow && i < _links.Count - 1
        }).ToArray());
        if (burrow) Set("activity", "Removing a link keeps the original item.");
        else ScheduleProgress();
    }

    private void ScheduleProgress()
    {
        if (_links.Count == 0)
        {
            Set("activity", "Choose an item above. If there are no choices, add an event or schedule a task first.");
            return;
        }
        var status = PlannerScheduleProgressCalculator.Calculate(_links.Select(x => x.Slot!), DateTimeOffset.Now);
        var previous = status.Previous ?? _links.Select(x => x.Slot!).LastOrDefault(x => x.EndsAt <= DateTimeOffset.Now);
        var labels = new List<string>();
        if (previous is not null) labels.Add("Previous   " + previous.Title);
        if (status.Current is { } active)
            labels.Add($"Now   {active.Title} · {status.PercentageElapsed:P0} elapsed · {Math.Ceiling(status.Remaining.TotalMinutes)} min left");
        if (status.Next is { } next) labels.Add($"Next   {next.Title} · {next.StartsAt.ToLocalTime():d MMM HH:mm}");
        Set("activity", string.Join("\n", labels));
    }

    private async Task GroupActionAsync(string action, object? parameter, CancellationToken token)
    {
        if (action == "Add")
        {
            var candidate = _options.ElementAtOrDefault(Index("optionIndex")) ??
                throw new InvalidOperationException("Choose an item to add.");
            if (candidate.Slot is { } slot && _links.Any(x => x.Slot is { } other &&
                slot.StartsAt < other.EndsAt && other.StartsAt < slot.EndsAt))
                throw new InvalidOperationException("Those times overlap. Adjust the event or task before adding it.");
            _links.Add(candidate);
            if (_editor == "Schedule") _links.Sort((a, b) => a.Slot!.StartsAt.CompareTo(b.Slot!.StartsAt));
        }
        else if (parameter is Link item)
        {
            var index = _links.IndexOf(item);
            if (index < 0) return;
            if (action == "Visit")
            {
                if (_changed) throw new InvalidOperationException("Save your changes before opening a linked item.");
                var target = item.Target;
                CloseEditor();
                Present();
                await OpenAsync(target, token, linkedSource: true);
                return;
            }
            if (action == "Detach") _links.RemoveAt(index);
            else if (_editor == "Burrow" && action is "Earlier" or "Later")
            {
                var target = index + (action == "Earlier" ? -1 : 1);
                if (target < 0 || target >= _links.Count) return;
                (_links[index], _links[target]) = (_links[target], _links[index]);
            }
            else return;
        }
        else return;
        _changed = true;
        RenderLinks();
    }

    private async Task SaveGroupAsync(CancellationToken token)
    {
        var title = TitleValue();
        if (_editor == "Burrow")
        {
            var saved = CurrentGroups();
            var item = new PlannerBurrow(_burrow?.Id ?? Guid.NewGuid(), title, _links.Select(x => Reference(x.Target)).ToArray());
            await SaveGroupsAsync(_burrow is null ? [..saved, item] :
                saved.Select(x => x.Id == item.Id ? item : x).ToArray(), token);
            return;
        }
        if (_links.Count == 0) throw new InvalidOperationException("Add at least one event or scheduled task.");
        var slots = _links.Select(x => x.Slot!).ToArray();
        var now = DateTimeOffset.UtcNow;
        var source = _schedule?.Schedule;
        var definition = source ?? new PlannerSchedule(Guid.NewGuid(), title, Zone.Id, null, null, [], [], 1, now, now);
        await _entities.SaveScheduleAsync(definition with
        {
            Name = title, ScheduleItemIds = slots.Select(s => s.ScheduleItemId).ToArray(), ModifiedAt = now
        }, slots, source?.Revision, token);
    }

    private async Task SaveGroupsAsync(PlannerBurrow[] groups, CancellationToken token)
    {
        var current = _groups.Current ?? throw Changed();
        var result = await _groups.SaveAsync(current, new(groups), token);
        if (!result.Saved) throw new InvalidOperationException(result.Message);
    }

    private async Task MoveBurrowAsync(Guid id, int delta, CancellationToken token)
    {
        var groups = CurrentGroups().ToArray();
        var index = Array.FindIndex(groups, b => b.Id == id);
        var destination = index + delta;
        if (index < 0 || destination < 0 || destination >= groups.Length) throw Changed();
        (groups[destination], groups[index]) = (groups[index], groups[destination]);
        await SaveGroupsAsync(groups, token);
    }
}
