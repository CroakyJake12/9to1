using Haven.Infrastructure;

namespace HavenOS.Apps.Stacks.NativeUI;

public sealed record StackNativeRow(string Key, string Label, object Target)
{
    public string HierarchyMargin { get; init; } = "0";
}
public sealed record StackNativeDiffRow(string Key, string BeforeNumber, string AfterNumber,
    string BeforeText, string AfterText, string Change);

public sealed partial class StackCuiWorkspace
{
    private const int PageSize = 100;
    private int _filteredCount;
    private abstract record RowTarget(StackCuiWorkspace Owner, object Snapshot);
    private sealed record ProjectTarget(StackCuiWorkspace Owner, object Snapshot, ProjectTab Tab) : RowTarget(Owner, Snapshot);
    private sealed record DomainTarget(StackCuiWorkspace Owner, object Snapshot, ProjectTab Tab, StackPersistedDomainInfo Domain) : RowTarget(Owner, Snapshot);
    private sealed record FileTarget(StackCuiWorkspace Owner, object Snapshot, ProjectTab Tab, string Path) : RowTarget(Owner, Snapshot);
    private readonly HashSet<object> _issuedRows = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<StackNativeRow> _tabRows = [], _projectRows = [], _domainRows = [], _fileRows = [];
    private IReadOnlyList<StackNativeDiffRow> _diffRows = [];
    private T DemandRow<T>(object? parameter) where T : RowTarget
    {
        if (parameter is not T target || !ReferenceEquals(target.Owner, this) || !ReferenceEquals(target.Snapshot, _snapshot) || !_issuedRows.Contains(target))
            throw new InvalidOperationException("This Stacks row belongs to a previous view or another workspace.");
        if (target is DomainTarget domain && !ReferenceEquals(domain.Tab, _tab) || target is FileTarget file && !ReferenceEquals(file.Tab, _tab))
            throw new InvalidOperationException("This Stacks row belongs to another project tab.");
        return target;
    }
    private StackNativeRow Issue(string key, string label, RowTarget target)
    { _issuedRows.Add(target); return new(key, label, target); }
    private void PublishRows()
    {
        _issuedRows.Clear();
        _projectRows = _projects.Where(p => p.Summary is not null).Select(p => Issue(p.Summary!.ProjectId.ToString("D"), p.Summary.Name,
            new ProjectTarget(this, _snapshot, p))).ToArray();
        _tabRows = _projectRows;
        if (_tab is null) _domainRows = [];
        else
        {
            var ordered = OrderedDomains(_tab.Domains);
            _tab.DomainPage = Math.Clamp(_tab.DomainPage, 0, Math.Max(0, (ordered.Count - 1) / PageSize));
            _domainRows = ordered.Skip(_tab.DomainPage * PageSize).Take(PageSize).Select(item => Issue(item.Domain.Id.ToString("D"),
                $"{item.Domain.Kind} · {item.Domain.Name}{(item.Domain.IsActive ? " · active" : "")}{(item.Domain.HasWorkingChanges ? " · changed" : "")}",
                new DomainTarget(this, _snapshot, _tab, item.Domain)) with
            { HierarchyMargin = FormattableString.Invariant($"{item.Depth * 12},0,0,0") }).ToArray();
        }
        PublishFileRows(); PublishDiffRows(); PublishConflictRows();
    }
    private static IReadOnlyList<(StackPersistedDomainInfo Domain, int Depth)> OrderedDomains(IReadOnlyList<StackPersistedDomainInfo> domains)
    {
        var live = domains.ToArray();
        var children = live.Where(d => d.ParentId is not null).GroupBy(d => d.ParentId!.Value).ToDictionary(g => g.Key,
            g => g.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray());
        var ordered = new List<(StackPersistedDomainInfo, int)>(); var seen = new HashSet<Guid>();
        void Add(StackPersistedDomainInfo domain, int depth)
        {
            if (depth > 3 || !seen.Add(domain.Id)) throw new InvalidDataException("The actual domain hierarchy is cyclic or exceeds Main/Branch/Twig/Leaf.");
            ordered.Add((domain, depth));
            if (children.TryGetValue(domain.Id, out var nested)) foreach (var child in nested) Add(child, depth + 1);
        }
        foreach (var root in live.Where(d => d.ParentId is null)) Add(root, 0);
        if (ordered.Count != live.Length) throw new InvalidDataException("The actual domain hierarchy has an unavailable parent.");
        return ordered;
    }
    private IReadOnlyList<string> FilteredFiles()
    {
        if (_tab?.Tree is null || _tab.Domain is null) return [];
        var filter = _fields["FileFilter"];
        var changedPaths = _onlyChanges
            ? _tab.Changes!.Changes.SelectMany(change => change.RenameTo is { } next
                ? new[] { change.Path, next } : new[] { change.Path }).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        return _tab.Tree.Files.Keys.Union(_tab.Domain.BaseTree.Keys, StringComparer.OrdinalIgnoreCase)
            .Where(path => changedPaths is null || changedPaths.Contains(path))
            .Where(path => string.IsNullOrEmpty(filter) || path.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private void PublishFileRows()
    {
        _issuedRows.RemoveWhere(row => row is FileTarget);
        var all = FilteredFiles();
        _filteredCount = all.Count;
        if (_tab is not null) _tab.FilePage = Math.Clamp(_tab.FilePage, 0, Math.Max(0, (all.Count - 1) / PageSize));
        _fileRows = _tab is null ? [] : all.Skip(_tab.FilePage * PageSize).Take(PageSize).Select(path =>
        {
            var domain = _tab.Domain!; var current = _tab.Tree!.Files.GetValueOrDefault(path); var before = domain.BaseTree.GetValueOrDefault(path);
            var owned = _tab.Changes!.Changes.Any(change => string.Equals(change.Path, path, StringComparison.OrdinalIgnoreCase) || string.Equals(change.RenameTo, path, StringComparison.OrdinalIgnoreCase));
            var suffix = current is null ? " · deleted" : before is null ? " · added" : owned ? " · owned change" : " · inherited";
            var working = domain.WorkingChanges.FirstOrDefault(item =>
                string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.RenameTo, path, StringComparison.OrdinalIgnoreCase));
            if (RenamedAway(path)) suffix = " · moved";
            else if (_tab.Changes!.Changes.Any(item => item.Kind == StackMutationKind.Rename &&
                string.Equals(item.RenameTo, path, StringComparison.OrdinalIgnoreCase))) suffix = " · renamed";
            if (working is not null) suffix += _staged.Contains(working.Path) ? " · staged" : " · uncommitted";
            if (ProtectedPath(path)) suffix += " · protected";
            if (current?.IsBinary == true || before?.IsBinary == true) suffix += " · binary";
            return Issue(path, path + suffix, new FileTarget(this, _snapshot, _tab, path));
        }).ToArray();
    }
    private void PublishDiffRows()
    {
        var lines = _displayLines;
        if (_tab is not null) _tab.DiffPage = Math.Clamp(_tab.DiffPage, 0, Math.Max(0, (lines.Count - 1) / PageSize));
        _diffRows = lines.Skip((_tab?.DiffPage ?? 0) * PageSize).Take(PageSize).Select((line, index) => new StackNativeDiffRow(
            ((_tab?.DiffPage ?? 0) * PageSize + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
            line.BeforeLineNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            line.AfterLineNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            line.BeforeText ?? "", line.AfterText ?? "", line.Kind switch
            { SourceTextDiffKind.Added => "+", SourceTextDiffKind.Removed => "−", _ => "" })).ToArray();
    }
    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (_borrowedAuthority.IsCancellationRequested) { value = null; return true; }
        value = item switch
        {
            StackNativeRow row when path == "Selected" => row.Target switch
            {
                DomainTarget domain => domain.Domain.Id == DomainId,
                FileTarget file => file.Path == _tab?.SelectedPath,
                ProjectTarget project => ReferenceEquals(_tab, project.Tab),
                _ => false
            },
            StackNativeRow row => path switch { "Key" => row.Key, "Label" => row.Label, "Target" => row.Target, "HierarchyMargin" => row.HierarchyMargin, _ => null },
            StackNativeDiffRow row => path switch { "Key" => row.Key, "BeforeNumber" => row.BeforeNumber, "AfterNumber" => row.AfterNumber,
                "BeforeText" => row.BeforeText, "AfterText" => row.AfterText, "Change" => row.Change, _ => null }, _ => null
        };
        return value is not null;
    }
    public bool TrySetItemValue(object item, string path, object? value) => false;
}
