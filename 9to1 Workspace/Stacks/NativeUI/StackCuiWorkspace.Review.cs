using Haven.Infrastructure;

namespace HavenOS.Apps.Stacks.NativeUI;

public sealed partial class StackCuiWorkspace
{
    // Staging is an explicit selection on one exact observation. A refresh cannot silently
    // carry an old selection across new file contents, a domain switch or a new grant.
    private readonly HashSet<string> _staged = new(StringComparer.OrdinalIgnoreCase);
    private StackPersistedWorkspaceObservation? _observed;
    private bool _onlyChanges, _onlyDiff, _showHistory;
    private IReadOnlyList<SourceTextDiffLine> _displayLines = [];
    private int _added, _removed;

    private bool CanContribute => !_registeredProjectId.HasValue && _tab?.Source.Actor.Can(StackCapability.Contribute) == true;
    private bool CanManageDomains => !_registeredProjectId.HasValue && _tab?.Source.Actor.Can(StackCapability.CreateDomain) == true;

    private bool ProtectedPath(string path) => _observed is not { } state ||
        state.ActiveFreezes.Any(item => item.Path is null || StackPath.IsWithin(path, item.Path)) ||
        state.ProtectedPaths.Any(root => StackPath.IsWithin(path, root)) ||
        _tab!.Conflicts.Any(item => !item.IsResolved && string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));

    private readonly HashSet<string> _eligible = new(StringComparer.OrdinalIgnoreCase);
    private bool Eligible(StackMutation mutation) => _eligible.Contains(mutation.Path);

    private void ObserveEligibleChanges(StackDomainSnapshot domain)
    {
        _eligible.Clear();
        if (!CanContribute) return;
        var edits = domain.WorkingChanges;
        var blocked = edits.Where(edit => ProtectedPath(edit.Path) ||
            edit.RenameTo is { } destination && ProtectedPath(destination)).Select(edit => edit.Path);
        _eligible.UnionWith(edits.Select(edit => edit.Path));
        _eligible.ExceptWith(StackWorkingSelection.Related(edits, blocked));
    }

    private bool RenamedAway(string path) => _tab?.Tree is { } tree && !tree.Files.ContainsKey(path)
        && _tab.Changes!.Changes.Any(edit => edit.Kind == StackMutationKind.Rename &&
            string.Equals(edit.Path, path, StringComparison.OrdinalIgnoreCase));

    private StackMutation? WorkingFile => _tab?.SelectedPath is { } path
        ? _tab.Domain?.WorkingChanges.FirstOrDefault(item =>
            string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.RenameTo, path, StringComparison.OrdinalIgnoreCase))
        : null;

    private string Lineage()
    {
        if (_tab?.Domain is not { } current) return "";
        var path = new List<string> { current.Name };
        var parent = current.ParentId;
        while (path.Count < 4 && parent is { } id && _tab.Domains.FirstOrDefault(candidate => candidate.Id == id) is { } item)
        {
            path.Add(item.Name);
            parent = item.ParentId;
        }
        path.Reverse();
        return string.Join("  /  ", path);
    }

    private bool TryGetReviewValue(string path, out object? value)
    {
        var state = _tab is null ? null : _observed;
        value = path switch
        {
            "Ancestry" => Lineage(),
            "HasWorktree" => state?.PhysicalLink is not null,
            "Worktree" => state?.PhysicalLink is not { } link ? "" :
                $"Build worktree · {link.Branch} · recorded at revision {link.LinkedSequence} ({link.Commit[..10]})" +
                (link.MatchesHead ? "" : " · selected revision differs"),
            "HasHistory" => state?.RecentRevisions.Count > 0,
            "ShowHistory" => _showHistory,
            "History" => !_showHistory || state is null ? "" : string.Join("\n", state.RecentRevisions.Select(item =>
                $"{item.Sequence} · {item.CreatedAt.LocalDateTime:g} · {item.PathCount} paths · {item.Message}")),
            "Boundaries" => state is null ? "" : string.Join("\n",
                state.ActiveFreezes.Select(freeze => "Frozen · " + (freeze.Path ?? "Entire domain") +
                    (freeze.ExpiresAt is { } expiry ? $" · expiry {expiry.LocalDateTime:g}" : ""))
                .Concat(state.ProtectedPaths.Select(root => "Protected root · " + root))),
            "OnlyChanges" => _onlyChanges,
            "OnlyDiff" => _onlyDiff,
            "DiffSummary" => $"+{_added} added    −{_removed} removed",
            "HasChangedLines" => _added + _removed > 0,
            "NoFiles" => _filteredCount == 0,
            "ManageDomains" => CanManageDomains,
            "CanAddChild" => CanManageDomains && _tab?.Domain?.Kind != StackDomainKind.Leaf,
            "CanRename" => CanManageDomains && _tab?.Domain?.Kind != StackDomainKind.Main,
            "CanStageFile" => CanContribute && !HasDraft && WorkingFile is { } selected && Eligible(selected),
            "StageFileLabel" => WorkingFile is { } change && _tab?.Domain is { } selectedDomain
                ? (_staged.Contains(change.Path) ? "Unstage " : "Stage ") +
                    (StackWorkingSelection.Related(selectedDomain.WorkingChanges, [change.Path]).Length > 1
                        ? "linked changes" : "file")
                : "",
            "HasWork" => CanContribute && _tab?.Domain?.WorkingChanges.Count > 0,
            "CanStageAll" => IsActionAvailable("9to1.Stacks.StageAll"),
            "HasStage" => CanContribute && _staged.Count > 0,
            "StageSummary" => $"{_staged.Count} of {_tab?.Domain?.WorkingChanges.Count ?? 0} working changes staged",
            "StageList" => _tab?.Domain is not { } stagedDomain ? "" : string.Join("\n",
                stagedDomain.WorkingChanges.Where(change => _staged.Contains(change.Path)).Select(change =>
                    change.RenameTo is { } destination ? $"{change.Path} → {destination}" : change.Path)),
            "CanChooseDomain" => !_registeredProjectId.HasValue && _tab?.Domain is { IsDeleted: false } domain && domain.Id != ActiveDomainId,
            "Unresolved" => _tab is null ? "" : string.Join("\n", _tab.Conflicts.Where(item => !item.IsResolved)
                .Select(item => "Conflict · " + item.Path)),
            _ => null
        };
        return value is not null;
    }

    private void UpdateDiff()
    {
        var lines = _diff?.Lines ?? [];
        _added = lines.Count(line => line.Kind == SourceTextDiffKind.Added);
        _removed = lines.Count(line => line.Kind == SourceTextDiffKind.Removed);
        if (_added + _removed == 0) _onlyDiff = false;
        _displayLines = _onlyDiff ? lines.Where(line => line.Kind != SourceTextDiffKind.Unchanged).ToArray() : lines;
        if (_tab is not null) _tab.DiffPage = 0;
    }
}
