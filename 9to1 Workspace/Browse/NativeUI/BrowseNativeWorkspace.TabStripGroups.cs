using Avalonia.Media;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private TabStripGroup[] _tabStripGroups = [];

    /// <summary>A visual container only. Both members keep their genuine tab identities,
    /// close controls, native views, profiles and independent navigation state.</summary>
    public sealed record TabStripGroup(string Key, IReadOnlyList<TabRow> Tabs, bool IsSplit)
    {
        public string Description => IsSplit
            ? "Split view: " + string.Join(" and ", Tabs.Select(tab => tab.Label))
            : Tabs[0].Description;
        public IBrush Background => IsSplit
            ? new SolidColorBrush(Color.FromArgb(40, TabDropAccentColor().R, TabDropAccentColor().G, TabDropAccentColor().B))
            : Brushes.Transparent;
    }

    private void IssueTabStripGroups()
    {
        var rows = _tabRows.ToDictionary(row => row.Key, StringComparer.Ordinal);
        var issued = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<TabStripGroup>();
        foreach (var row in _tabRows)
        {
            if (!issued.Add(row.Key)) continue;
            var split = _snapshot.SplitViews.FirstOrDefault(item =>
                item.PaneTabIds.Any(id => id.ToString("D") == row.Key));
            var members = split?.PaneTabIds.Select(id => rows.GetValueOrDefault(id.ToString("D")))
                .Where(item => item is not null).Cast<TabRow>().ToArray();
            if (split is not null && members is { Length: 2 })
            {
                foreach (var member in members) issued.Add(member.Key);
                groups.Add(new("split:" + split.Id.ToString("D"), members, true));
            }
            else groups.Add(new(row.Key, [row], false));
        }
        if (_tabStripGroups.Length == groups.Count && _tabStripGroups.Zip(groups).All(pair =>
            pair.First.Key == pair.Second.Key && pair.First.IsSplit == pair.Second.IsSplit &&
            pair.First.Tabs.Count == pair.Second.Tabs.Count &&
            pair.First.Tabs.Zip(pair.Second.Tabs).All(member => ReferenceEquals(member.First, member.Second)))) return;
        _tabStripGroups = groups.ToArray();
    }
}
