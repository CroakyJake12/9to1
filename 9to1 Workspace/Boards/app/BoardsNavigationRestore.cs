using CakeOS.Apps.Boards.Contract;

namespace CakeOS.Apps.Boards.App;

/// <summary>Navigation-only projection of ordinary active Board pages. Tabber panes (and
/// their descendants) are not independent sidebar destinations. Never inspect Trash or
/// introduce an edit, embedded-artifact admission, or separate persistence owner here.</summary>
public static class BoardsNavigationRestore
{
    /// <summary>Eligible page identities from the exact admitted/committed bytes, not a live draft.</summary>
    public static IReadOnlySet<string> CommittedPageIds(HavenBoardDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (document.RichNotes is { } notes)
            foreach (var section in notes.Sections)
                ids.UnionWith(NavigableIds(section.Pages.Select(page =>
                    (page.Id, page.ParentPageId, page.TabberOwnerBlockId))));
        return ids;
    }

    /// <summary>Capture only the current normal page, not the caret/block, a hidden pane or Trash row.</summary>
    public static string? SelectedPage(BoardsViewModel vm)
    {
        if (!vm.HasOpenBoard || vm.IsLanding) return null;
        var section = vm.Session.Document.Sections.FirstOrDefault(item => item.Id == vm.SelectedSectionId);
        if (section is null) return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var id = vm.SelectedPageId;
        var page = section.Pages.FirstOrDefault(item => item.Id == id);
        while (page is not null && page.TabberOwnerBlockId is null && seen.Add(page.Id))
        {
            if (page.ParentPageId is null) return id;
            var parent = page.ParentPageId;
            page = section.Pages.FirstOrDefault(item => item.Id == parent);
        }
        return null;
    }

    /// <summary>Use the existing SelectPageById navigation operation after actual fresh document
    /// admission. Absent/stale hints keep the existing navigable default or choose the first
    /// ordinary visible root, never a detached pane, inaccessible page or new document.</summary>
    public static void Restore(BoardsViewModel vm, string? pageId)
    {
        if (!vm.HasOpenBoard || vm.IsLanding) return;
        if (pageId is not null)
        {
            var found = vm.Session.Document.Sections.Any(section =>
                NavigableIds(section.Pages.Select(page => (page.Id, page.ParentPageId, page.TabberOwnerBlockId)))
                    .Contains(pageId, StringComparer.Ordinal));
            if (found)
            {
                if (SelectedPage(vm) != pageId) vm.SelectPageById(pageId);
                return;
            }
        }
        if (SelectedPage(vm) is not null) return;
        foreach (var section in vm.Session.Document.Sections)
        {
            var fallback = NavigableIds(section.Pages.Select(page =>
                (page.Id, page.ParentPageId, page.TabberOwnerBlockId))).FirstOrDefault();
            if (fallback is not null && vm.SelectPageById(fallback)) return;
        }
    }

    // Reachability follows the actual sidebar's normal parent tree. A visit guard refuses
    // malformed/cyclic branches rather than substituting a hidden page. Contract validation
    // already checks the normal saved tree and reciprocal tabber ownership.
    private static IEnumerable<string> NavigableIds(IEnumerable<(string Id, string? Parent, string? Tabber)> pages)
    {
        var children = pages.Where(page => page.Tabber is null)
            .ToLookup(page => page.Parent, StringComparer.Ordinal);
        var pending = new Stack<string>(children[null].Select(page => page.Id).Reverse());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out var id))
        {
            if (!seen.Add(id)) continue;
            yield return id;
            foreach (var child in children[id].Reverse()) pending.Push(child.Id);
        }
    }
}
