namespace CakeOS.Cui.Runtime;

/// <summary>Workspace layout kinds from the Build V4 specification.
/// Fixed keeps one arrangement; Adaptive responds to activity without
/// overriding manually pinned positions (host policy); FixedStates keeps a
/// separate arrangement per (file kind, Editing/Test-running) state.</summary>
public enum CuiWorkspaceLayoutKind { Fixed, Adaptive, FixedStates }

/// <summary>
/// Pure tile-layout state for the shared CUI workspace editor (Build V4).
/// Tiles form a grid of tracks; a tile may hold a tab group (several tools
/// sharing one tile, one active). Tool bodies are owned by the host and are
/// never recreated by tab switches. Sizes snap to a 12-unit responsive grid
/// and neighbouring tracks always share their total (gap-free reflow).
/// </summary>
public sealed class CuiWorkspaceLayoutModel
{
    public const int GridSteps = 12;
    public const double MinimumColumnPixels = 150;
    public const double MinimumRowPixels = 110;

    private readonly Dictionary<string, List<string>> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _activeTabs = new(StringComparer.Ordinal);
    private readonly Dictionary<int, (double[] Cols, double[] Rows)> _tracks = new();

    public List<string> Order { get; private set; } = [];
    public List<string> Popped { get; private set; } = [];
    public CuiWorkspaceLayoutKind Kind { get; set; } = CuiWorkspaceLayoutKind.FixedStates;
    public string StateKey { get; private set; } = "default";

    public IReadOnlyDictionary<string, List<string>> Groups => _groups;
    public IReadOnlyDictionary<string, string> ActiveTabs => _activeTabs;

    public IReadOnlyList<string> MembersOf(string anchor) =>
        _groups.TryGetValue(anchor, out var members) ? members : [anchor];

    public string? AnchorOf(string tool)
    {
        if (Order.Contains(tool)) return tool;
        foreach (var anchor in Order)
            if (MembersOf(anchor).Contains(tool)) return anchor;
        return null;
    }

    public string ActiveToolOf(string anchor)
    {
        var members = MembersOf(anchor);
        return _activeTabs.TryGetValue(anchor, out var active) && members.Contains(active) ? active : members[0];
    }

    public void SetActiveTab(string anchor, string tool)
    {
        if (MembersOf(anchor).Contains(tool)) _activeTabs[anchor] = tool;
    }

    public (double[] Cols, double[] Rows) TracksFor(int tileCount)
    {
        if (!_tracks.TryGetValue(tileCount, out var tracks))
        {
            tracks = DefaultTracks(tileCount);
            _tracks[tileCount] = tracks;
        }
        return tracks;
    }

    public static (double[] Cols, double[] Rows) DefaultTracks(int tileCount)
    {
        var cols = tileCount switch
        {
            <= 1 => new[] { 1.0 },
            2 => new[] { 1.28 / 2.28, 1.0 / 2.28 },
            _ => Enumerable.Range(0, 2).Select(_ => 0.5).ToArray()
        };
        var rowsCount = Math.Max(1, (tileCount + 1) / 2);
        var rows = rowsCount == 1 ? new[] { 1.0 } :
            rowsCount == 2 ? new[] { 0.58, 0.42 } :
            Enumerable.Range(0, rowsCount).Select(_ => 1.0 / rowsCount).ToArray();
        return (cols, rows);
    }

    /// <summary>Snaps a shared track boundary to the nearest valid 1/12 stop.
    /// The pair keeps its total, so neighbours morph without gaps or overlap,
    /// and neither side drops below its pixel minimum.</summary>
    public static double[] ResizePair(double[] values, int boundary, double deltaFraction, double availablePixels, double minimumPixels)
    {
        var result = values.ToArray();
        if (boundary <= 0 || boundary >= result.Length) return result;
        var sum = result[boundary - 1] + result[boundary];
        var minimum = Math.Min(sum / 2, minimumPixels / Math.Max(availablePixels, 1));
        var prefix = result.Take(boundary - 1).Sum();
        var low = prefix + minimum;
        var high = prefix + sum - minimum;
        var best = prefix + result[boundary - 1];
        var found = false;
        for (var step = 0; step <= GridSteps; step++)
        {
            var stop = step / (double)GridSteps;
            if (stop < low - 1e-9 || stop > high + 1e-9) continue;
            if (!found || Math.Abs(stop - (prefix + result[boundary - 1] + deltaFraction)) <
                          Math.Abs(best - (prefix + result[boundary - 1] + deltaFraction)))
            {
                best = stop; found = true;
            }
        }
        if (!found) return result;
        result[boundary - 1] = best - prefix;
        result[boundary] = sum - result[boundary - 1];
        return result;
    }

    /// <summary>Which shared boundaries a tile corner can move, following the
    /// V4 two-column pairing: east/west move the column boundary, south/north
    /// move the row boundary. A full-width last tile has no column boundary.</summary>
    public (int ColumnBoundary, int RowBoundary) ResizeAxes(int tileIndex, string corner)
    {
        var count = Order.Count;
        var row = tileIndex / 2;
        var col = tileIndex % 2;
        var spansPair = count % 2 == 1 && tileIndex == count - 1 && count > 1;
        var column = !spansPair && TracksFor(count).Cols.Length > 1 &&
            ((corner.Contains('e') && col == 0) || (corner.Contains('w') && col == 1)) ? 1 : 0;
        var boundary = corner.Contains('s') ? row + 1 : row;
        var rowsLength = TracksFor(count).Rows.Length;
        var rowBoundary = boundary > 0 && boundary < rowsLength ? boundary : 0;
        return (column, rowBoundary);
    }

    public void AddTool(string tool)
    {
        Popped.Remove(tool);
        if (AnchorOf(tool) is null) Order.Add(tool);
    }

    public void MoveOrder(string anchor, int targetIndex)
    {
        var current = Order.IndexOf(anchor);
        if (current < 0) return;
        targetIndex = Math.Clamp(targetIndex, 0, Order.Count - 1);
        if (current == targetIndex) return;
        Order.RemoveAt(current);
        Order.Insert(targetIndex, anchor);
    }

    public void RemoveMember(string tool)
    {
        var anchor = AnchorOf(tool);
        if (anchor is null) return;
        var remaining = MembersOf(anchor).Where(m => m != tool).ToList();
        var index = Order.IndexOf(anchor);
        var wasActive = ActiveToolOf(anchor);
        _groups.Remove(anchor);
        _activeTabs.Remove(anchor);
        if (remaining.Count == 0)
        {
            Order.RemoveAt(index);
            return;
        }
        Order[index] = remaining[0];
        if (remaining.Count > 1)
        {
            _groups[remaining[0]] = remaining;
            _activeTabs[remaining[0]] = remaining.Contains(wasActive) ? wasActive : remaining[0];
        }
    }

    public void MergeInto(string tool, string anchor)
    {
        if (!Order.Contains(anchor) || MembersOf(anchor).Contains(tool)) return;
        var current = MembersOf(anchor).ToList();
        RemoveMember(tool);
        Popped.Remove(tool);
        _groups[anchor] = [.. current, tool];
        _activeTabs[anchor] = tool;
    }

    public void PopOut(string tool)
    {
        RemoveMember(tool);
        if (!Popped.Contains(tool)) Popped.Add(tool);
    }

    public void MoveIn(string tool)
    {
        Popped.Remove(tool);
        if (AnchorOf(tool) is null) Order.Add(tool);
    }

    public void DeleteTool(string tool)
    {
        RemoveMember(tool);
        Popped.Remove(tool);
    }

    public void ToggleTool(string tool)
    {
        if (AnchorOf(tool) is not null) RemoveMember(tool);
        else AddTool(tool);
    }

    public bool IsPlaced(string tool) => AnchorOf(tool) is not null || Popped.Contains(tool);

    public void LoadState(string stateKey, IEnumerable<string> order, IEnumerable<string> popped,
        IReadOnlyDictionary<string, List<string>>? groups,
        IReadOnlyDictionary<string, string>? activeTabs,
        IReadOnlyDictionary<int, (double[] Cols, double[] Rows)>? tracks)
    {
        StateKey = stateKey;
        Order = order.ToList();
        Popped = popped.ToList();
        _groups.Clear();
        if (groups is not null)
            foreach (var (anchor, members) in groups) _groups[anchor] = members.ToList();
        _activeTabs.Clear();
        if (activeTabs is not null)
            foreach (var (anchor, tool) in activeTabs) _activeTabs[anchor] = tool;
        _tracks.Clear();
        if (tracks is not null)
            foreach (var (count, pair) in tracks) _tracks[count] = (pair.Cols.ToArray(), pair.Rows.ToArray());
    }

    public (List<string> Order, List<string> Popped, Dictionary<string, List<string>> Groups,
        Dictionary<string, string> ActiveTabs, Dictionary<int, (double[], double[])> Tracks)
        Snapshot() => (Order.ToList(), Popped.ToList(),
            _groups.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal),
            _activeTabs.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            _tracks.ToDictionary(kv => kv.Key, kv => (kv.Value.Cols.ToArray(), kv.Value.Rows.ToArray())));
}
