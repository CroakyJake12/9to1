using System.Collections.Immutable;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    // Keep the original guarded storage format. Project boundaries as rows for
    // editing so dragging the first shortcut in a group never takes its line.
    private sealed record SideRow(string Key, HomeSidebarItem? Shortcut)
    {
        public bool Divider => Shortcut is null;
        public string Label => Shortcut?.Label ?? "Divider";
        public string Icon => Shortcut?.Icon ?? "grip";
        public static SideRow Rule(string next) => new("divider:" + next, null);
        public static SideRow Link(HomeSidebarItem item) => new(item.Key, item);
    }

    private List<SideRow> PreviewRows()
    {
        var rows = new List<SideRow>();
        foreach (var item in _sideDraft.Items)
        {
            if (item.Divider && rows.Count > 0) rows.Add(SideRow.Rule(item.Key));
            rows.Add(SideRow.Link(item));
        }
        return rows;
    }

    private SideRow? SelectedSideRow => _sideSelected is null ? null :
        PreviewRows().FirstOrDefault(row => row.Key == _sideSelected);

    private static bool DividerFits(List<SideRow> rows, int index) =>
        index > 0 && index < rows.Count && !rows[index - 1].Divider && !rows[index].Divider;

    private int DividerPosition()
    {
        var rows = PreviewRows();
        var start = rows.FindIndex(row => row.Key == _sideSelected);
        if (start < 0) start = rows.Count - 1;
        for (var distance = 0; distance < rows.Count; distance++)
        {
            if (DividerFits(rows, start + distance)) return start + distance;
            if (DividerFits(rows, start - distance)) return start - distance;
        }
        return -1;
    }

    private static int AdjacentPosition(List<SideRow> rows, int from, int direction)
    {
        if (from < 0) return -1;
        var row = rows[from];
        rows.RemoveAt(from);
        for (var i = from + direction; i >= 0 && i <= rows.Count; i += direction)
            if (!row.Divider || DividerFits(rows, i)) return i;
        return -1;
    }

    private void SetRows(List<SideRow> rows, string? select)
    {
        // Empty groups have no visual representation in Home. A move which
        // empties a group leaves at most one separator between neighbours.
        var items = ImmutableArray.CreateBuilder<HomeSidebarItem>();
        var divider = false;
        foreach (var row in rows)
        {
            if (row.Shortcut is not { } item)
            {
                divider = items.Count > 0;
                continue;
            }
            items.Add(item with { Divider = divider });
            divider = false;
        }
        if (SetSideDraft(new(items.ToImmutable()))) SelectSide(select, follow: true);
    }

    private void PlaceRow(SideRow row, int position, bool insert = false)
    {
        var rows = PreviewRows();
        if (!insert && !rows.Remove(row)) return;
        if (position < 0 || position > rows.Count) return;
        if (row.Divider && !DividerFits(rows, position))
        {
            _sideMessage = "Place a divider between two shortcuts.";
            return;
        }
        var key = row.Divider ? SideRow.Rule(rows[position].Key).Key : row.Key;
        rows.Insert(position, row);
        SetRows(rows, key);
    }

    private void RemoveRow(SideRow row)
    {
        var rows = PreviewRows();
        var index = rows.IndexOf(row);
        if (index < 0 || row.Key == "explore") return;
        rows.RemoveAt(index);
        var next = rows.Skip(index).FirstOrDefault(x => !x.Divider) ?? rows.Last(x => !x.Divider);
        SetRows(rows, next.Key);
    }

    private bool _sideExit;
    private bool? _backDestination;
    private bool PendingSidebar => SideDirty || SideInputIssue() != "" ||
        _sideView == SideView.Link && (!string.IsNullOrWhiteSpace(_sideUrl.Text) || !string.IsNullOrWhiteSpace(_sideName.Text));

    private bool ReviewSidebarBeforeLeaving(bool? dashboard)
    {
        if (_sideSaving) return true;
        if (!_active || !IsAlive || !PendingSidebar) return false;
        EndLayoutDrag();
        _editingSidebar = true;
        if (_category != "layout") SelectCategory("layout", scroll: false);
        _sideExit = true;
        _backDestination = dashboard;
        PublishSidebar();
        return true;
    }

    private async Task ResolveSidebarExitAsync(string command, CancellationToken token)
    {
        var destination = _backDestination;
        _sideExit = false;
        _backDestination = null;
        if (command == "Sidebar.Discard") RestoreSidebarDraft();
        PublishSidebar();
        if (command == "Sidebar.Stay") return;
        if (command == "Sidebar.SaveAndLeave")
        {
            await RunAuthorizedAsync(inner => SaveSidebarAsync(true, inner), token);
            if (!IsAlive || !_active || PendingSidebar) return;
        }
        if (destination is { } dashboard && NavigateHomeAsync is { } navigate) await navigate(dashboard, token);
    }
}
