using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Shell.NativePresentation;

/// <summary>Shared capture adapter for the retained Study assignment/revision
/// forms. The picker presents only eligible lists from the admitted service,
/// retains their exact records and never silently remaps a stale selection.</summary>
internal static class StudyPlanningCapture
{
    internal static IStudyPlannerCapturedOperations Demand(IStudyPlannerService service) =>
        service as IStudyPlannerCapturedOperations ??
        throw new InvalidOperationException("This Study workspace does not support safe Plan edits.");

    internal static void DemandSubject(NativeChatSidebar sidebar, Guid subject)
    {
        if (sidebar.CurrentMode != HavenMode.Study || sidebar.ActiveGroupId != subject)
            throw new InvalidOperationException("The active Study subject changed. Reopen this editor.");
    }

    internal static PlannerCollection[] ActiveOptions(IReadOnlyList<PlannerCollection> lists) =>
        lists.Where(list => !list.IsArchived).ToArray() is { Length: > 0 } active
            ? active : throw new InvalidOperationException("Create or restore an active list in Planner first.");

    internal static Select DestinationSelector(string name, PlannerCollection[] displayed,
        IReadOnlyList<PlannerStudyAssignment> assignments)
    {
        // Prefer the subject's previous eligible list, otherwise College,
        // otherwise the first visible active choice. The actual selected name
        // is always shown in the form before submission.
        var previous = assignments.Select(item => item.Task.CollectionId)
            .FirstOrDefault(id => displayed.Any(list => list.Id == id));
        var preferred = previous != Guid.Empty ? previous : PlannerDefaults.CollegeCollectionId;
        var index = Array.FindIndex(displayed, list => list.Id == preferred);
        var labels = displayed.Select((list, i) =>
            displayed.Count(other => string.Equals(other.Name, list.Name, StringComparison.OrdinalIgnoreCase)) > 1
            ? $"{list.Name} · List {i + 1}" : list.Name).ToArray();
        var selector = new Select { Name = name, Items = labels, SelectedIndex = Math.Max(0, index) };
        selector.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        selector.Accessibility.AccessibleName = "Active Plan list";
        return selector;
    }

    internal static PlannerCollection Selected(Select selector, PlannerCollection[] displayed)
    {
        var index = selector.SelectedIndex;
        if (index < 0 || index >= displayed.Length || displayed[index].IsArchived)
            throw new InvalidOperationException("Choose an active Plan list.");
        return displayed[index];
    }
}
