using Avalonia.Platform.Storage;
using Haven.Desktop.Services;
using Tree = HavenOS.Apps.Dev.Autonomous.DeveloperWorkforceWorktree;
using Team = Haven.Desktop.Services.DeveloperWorkforceSession.Worktree;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperSavedProjectsPage
{
    private sealed record SourceRow(string Raw)
    {
        public string Key { get; } = Guid.NewGuid().ToString("N");
        public Tree.Selection? Choice { get; } = Tree.Selection.Parse(Raw);
    }

    private bool _editPaths;
    private SourceRow? _lineRow;
    private string _firstLine = "", _lastLine = "";

    // The action token is local to this list. A stale click cannot select a
    // replacement row, and a typed path never becomes a CUI element ID.
    private string? _listedFiles;
    private SourceRow[] _fileRows = [];
    private SourceRow[] SourceList(Team team)
    {
        if (_listedFiles == team.Files) return _fileRows;
        _listedFiles = team.Files;
        var rows = Tree.SourceRows(team.Files);
        _fileRows = rows.Length > Tree.FileLimit ? [] : rows.Select(s => new SourceRow(s)).ToArray();
        return _fileRows;
    }

    private static bool ReadSourceRow(SourceRow item, string path, out object? value)
    {
        var file = item.Choice?.File ?? item.Raw;
        value = path switch
        {
            "Key" => item.Key,
            "Name" => Path.GetFileName(file),
            "Location" => Path.GetDirectoryName(file) ?? "",
            "Nested" => !string.IsNullOrEmpty(Path.GetDirectoryName(file)),
            "Lines" => item.Choice?.First is { } first ? $"Lines {first}–{item.Choice.Last}" : "Lines…",
            "EditLabel" => $"Choose lines in {file}",
            "RemoveLabel" => $"Remove {file} from this task",
            _ => null
        };
        return value != null;
    }

    private void UpdateSource(Team team, string action, string? key)
    {
        team.DraftFeedback("");
        if (action == "paths")
        {
            if (_editPaths && Tree.SourceRows(team.Files).Length > Tree.FileLimit)
            { team.DraftFeedback($"Keep up to {Tree.FileLimit} files, one per line."); return; }
            _editPaths = !_editPaths;
            return;
        }
        if (action == "cancel-lines") { _lineRow = null; return; }

        var items = SourceList(team);
        var item = items.FirstOrDefault(row => row.Key == (_lineRow?.Key ?? key));
        if (item == null) { _lineRow = null; team.DraftFeedback("The file list changed. Choose the file again."); return; }
        if (action == "remove")
        {
            team.Files = string.Join("\n", items.Where(x => x != item).Select(x => x.Raw));
            return;
        }
        if (item.Choice is not { } choice)
        {
            _editPaths = true;
            team.DraftFeedback("Check this file path and line range.");
            return;
        }
        if (action == "lines")
        {
            _lineRow = item;
            _firstLine = (choice.First ?? 1).ToString();
            _lastLine = choice.Last?.ToString() ?? "";
            return;
        }

        var revised = new Tree.Selection(choice.File);
        if (action == "use-lines")
        {
            if (!int.TryParse(_firstLine, out var first) || !int.TryParse(_lastLine, out var last) ||
                first < 1 || last < first || last > 9_999_999 || last - first >= Tree.LineLimit)
            {
                team.DraftFeedback($"Choose up to {Tree.LineLimit} lines. Start at line 1 or later and end at or after the start.");
                return;
            }
            revised = new(choice.File, first, last);
        }
        else if (action != "whole-file") return;
        team.Files = string.Join("\n", items.Select(x => x == item ? revised.ToString() : x.Raw));
        _lineRow = null;
    }

    // A picker changes only the draft. InspectAsync remains the only path to a
    // reviewable snapshot and checks the actual worktree, paths and contents.
    private static void AddSourcePaths(Team team, IReadOnlyList<string> paths)
    {
        var root = Path.TrimEndingDirectorySeparator(team.Folder.Trim());
        var selected = Tree.SourceRows(team.Files).ToList();
        var before = selected.Count;
        foreach (var path in paths)
        {
            if (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl))
            {
                team.DraftFeedback("Choose local source files in the selected worktree.");
                return;
            }
            var relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal) ||
                relative.Contains(':') || relative.Contains('\\') || relative.Trim() != relative ||
                Path.GetExtension(relative) is not (".cs" or ".cui"))
            {
                team.DraftFeedback("Choose only C# or CUI files inside the selected worktree. No files were added.");
                return;
            }
            if (!selected.Any(row => Tree.Selection.Parse(row)?.File == relative)) selected.Add(relative);
            if (selected.Count > Tree.FileLimit)
            {
                team.DraftFeedback($"Choose up to {Tree.FileLimit} files in total. No files were added.");
                return;
            }
        }
        if (before == selected.Count) { team.DraftFeedback("Those files are already selected."); return; }
        team.Files = string.Join("\n", selected);
        team.DraftFeedback("");
    }

    private async Task<string[]> ChooseSourcesAsync(DesktopOriginalWorkLifetime.Original original,
        IStorageProvider storage, string folder, CancellationToken token)
    {
        using var start = await original.AwaitAsync(InvokeOriginalSource(() => storage.TryGetFolderFromPathAsync(folder.Trim())));
        if (start == null) throw new InvalidDataException("Choose an existing worktree folder first.");
        token.ThrowIfCancellationRequested();
        var selected = await original.AwaitAsync(InvokeOriginalSource(() => storage.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Add source files", SuggestedStartLocation = start, AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("C# and CUI") { Patterns = ["*.cs", "*.cui"] }]
            })));
        try
        {
            return selected.Select(file => file.TryGetLocalPath() ??
                throw new InvalidDataException("Choose files stored on this device.")).ToArray();
        }
        finally { foreach (var file in selected) file.Dispose(); }
    }
}
