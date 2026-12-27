using System.Collections.Concurrent;
using System.Text.Json;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private const int MaximumPreferencesBytes = 131072;
    private static readonly StringComparer PreferencePathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PreferenceWrites = new(PreferencePathComparer);
    private Preferences _preferencesBaseline = new();
    private bool _selectionPreferenceChanged;

    private SemaphoreSlim PreferencesGate => PreferenceWrites.GetOrAdd(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(_statePath)), _ => new SemaphoreSlim(1, 1));

    private async Task LoadPreferencesAsync(CancellationToken token)
    {
        var gate = PreferencesGate;
        await gate.WaitAsync(token);
        try
        {
            var loaded = await ReadCurrentPreferencesAsync(token);
            // Discovery is a fallback rather than an explicit edit. A stale tab must not
            // replace a different runtime chosen by another tab with this discovered one.
            loaded = loaded with { Executable = loaded.Executable ?? GodotProcessRunner.FindExecutable() };
            _preferences = loaded;
            _preferencesBaseline = loaded;
            _selectionPreferenceChanged = false;
        }
        finally { gate.Release(); }
    }

    private async Task SavePreferencesAsync(CancellationToken token)
    {
        var gate = PreferencesGate;
        await gate.WaitAsync(token);
        string? temporary = null;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var local = _preferences;
                var selectedExplicitly = _selectionPreferenceChanged;
                ValidatePreferences(local);
                var current = await ReadCurrentPreferencesAsync(token);
                var merged = MergePreferences(_preferencesBaseline, local, current, selectedExplicitly);
                ValidatePreferences(merged);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(merged);
                if (bytes.Length > MaximumPreferencesBytes)
                    throw new InvalidDataException("Games preferences exceed the storage limit. The saved workspace was preserved.");
                var directory = Path.GetDirectoryName(_statePath)!;
                DemandUnlinkedPreferencePath(directory);
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
                else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                temporary = _statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                    Options = FileOptions.Asynchronous | FileOptions.WriteThrough, BufferSize = 16384
                };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using (var stream = new FileStream(temporary, options))
                {
                    await stream.WriteAsync(bytes, token);
                    await stream.FlushAsync(token);
                    stream.Flush(flushToDisk: true);
                }
                DemandUnlinkedPreferencePath(directory);
                DemandUnlinkedPreferencePath(_statePath);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_preferences, local))
                {
                    // Another gesture superseded this local snapshot during I/O. Its
                    // unpublished temporary file must not replace the saved workspace.
                    // Re-read and merge the latest preferences under the same profile gate.
                    File.Delete(temporary);
                    temporary = null;
                    continue;
                }
                File.Move(temporary, _statePath, overwrite: true);
                temporary = null;
                // Only a completed publication advances the page's baseline. Its open project
                // remains owned by _project even when another tab has the latest saved selection.
                _preferences = merged;
                _preferencesBaseline = merged;
                _selectionPreferenceChanged = false;
                return;
            }
        }
        finally
        {
            try { if (temporary is not null) File.Delete(temporary); }
            finally { gate.Release(); }
        }
    }

    private async Task<Preferences> ReadCurrentPreferencesAsync(CancellationToken token)
    {
        DemandUnlinkedPreferencePath(Path.GetDirectoryName(_statePath)!);
        DemandUnlinkedPreferencePath(_statePath);
        if (!File.Exists(_statePath))
        {
            if (Directory.Exists(_statePath))
                throw new IOException("The Games preferences path is a directory. It was preserved.");
            return new();
        }
        await using var stream = new FileStream(_statePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            16384, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaximumPreferencesBytes)
            throw new InvalidDataException("The saved Games workspace is oversized. Its contents were preserved.");
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, token);
        if (stream.ReadByte() != -1)
            throw new IOException("The saved Games workspace changed while it was read. Retry the operation.");
        var preferences = JsonSerializer.Deserialize<Preferences>(bytes)
            ?? throw new InvalidDataException("The saved Games workspace is empty. Its contents were preserved.");
        ValidatePreferences(preferences);
        return preferences;
    }

    private static Preferences MergePreferences(Preferences baseline, Preferences local, Preferences current, bool selectedExplicitly)
    {
        var before = (baseline.Projects ?? []).ToDictionary(x => PreferenceRootKey(x.Root), PreferencePathComparer);
        var projects = (current.Projects ?? []).ToDictionary(x => PreferenceRootKey(x.Root), PreferencePathComparer);
        var promoted = new List<string>();
        foreach (var choice in local.Projects ?? [])
        {
            var key = PreferenceRootKey(choice.Root);
            before.TryGetValue(key, out var prior);
            projects.TryGetValue(key, out var latest);
            if (prior is null)
            {
                // Concurrent first opens of the same project must retain a pin that the
                // other tab has already set. A new entry's default false is not an unpin.
                projects[key] = latest is null ? choice : latest with
                { Name = choice.Name, Pinned = choice.Pinned || latest.Pinned };
                promoted.Add(key);
            }
            else if (choice.Name != prior.Name || choice.Pinned != prior.Pinned
                || choice.Scene != prior.Scene || choice.Node != prior.Node || choice.View != prior.View)
            {
                projects[key] = latest is null ? choice : latest with
                {
                    Name = choice.Name != prior.Name ? choice.Name : latest.Name,
                    Pinned = choice.Pinned != prior.Pinned ? choice.Pinned : latest.Pinned,
                    Scene = choice.Scene != prior.Scene || choice.Node != prior.Node ? choice.Scene : latest.Scene,
                    Node = choice.Scene != prior.Scene || choice.Node != prior.Node ? choice.Node : latest.Node,
                    View = choice.View != prior.View ? choice.View : latest.View
                };
                if (latest is null) promoted.Add(key);
            }
        }
        // Merge per project so another tab's freshly pinned game survives unrelated saves.
        var pins = (current.PinnedNativeGames ?? []).ToHashSet(PreferencePathComparer);
        var oldPins = (baseline.PinnedNativeGames ?? []).ToHashSet(PreferencePathComparer);
        var selectedPins = (local.PinnedNativeGames ?? []).ToHashSet(PreferencePathComparer);
        pins.ExceptWith(oldPins.Except(selectedPins, PreferencePathComparer));
        pins.UnionWith(selectedPins.Except(oldPins, PreferencePathComparer));
        var selectionChanged = selectedExplicitly || !SamePreferenceRoot(local.SelectedRoot, baseline.SelectedRoot)
            || local.SelectedFile != baseline.SelectedFile;
        var first = local.Projects?.FirstOrDefault();
        if (first is not null && !SamePreferenceRoot(first.Root, baseline.Projects?.FirstOrDefault()?.Root))
            promoted.Insert(0, PreferenceRootKey(first.Root));
        if (selectionChanged && local.SelectedRoot is { } selected && projects.ContainsKey(PreferenceRootKey(selected)))
            promoted.Insert(0, PreferenceRootKey(selected));
        // Absence in a stale page is never a project deletion. Retain latest order unless
        // a new/opened project was promoted, and keep pins when the bounded list is full.
        var order = promoted.Concat((current.Projects ?? []).Select(x => PreferenceRootKey(x.Root)))
            .Concat(projects.Keys).Distinct(PreferencePathComparer).Where(projects.ContainsKey).ToArray();
        var selectedRoot = selectionChanged ? local.SelectedRoot : current.SelectedRoot;
        var retained = order.Where(x => SamePreferenceRoot(projects[x].Root, selectedRoot))
            .Concat(order.Where(x => projects[x].Pinned))
            .Concat(order).Distinct(PreferencePathComparer).Take(100).ToHashSet(PreferencePathComparer);
        return current with
        {
            Executable = local.Executable != baseline.Executable ? local.Executable : current.Executable ?? local.Executable,
            Projects = order.Where(retained.Contains).Select(x => projects[x]).ToArray(),
            SelectedRoot = selectedRoot,
            SelectedFile = selectionChanged ? local.SelectedFile : current.SelectedFile,
            // Layout is a page preference rather than a project selection. A value the
            // owner adjusted in this page is published; otherwise the latest saved layout wins.
            HierarchyWidth = local.HierarchyWidth != baseline.HierarchyWidth ? local.HierarchyWidth : current.HierarchyWidth,
            InspectorWidth = local.InspectorWidth != baseline.InspectorWidth ? local.InspectorWidth : current.InspectorWidth,
            AssetDrawerHeight = local.AssetDrawerHeight != baseline.AssetDrawerHeight ? local.AssetDrawerHeight : current.AssetDrawerHeight,
            AssetDrawer = local.AssetDrawer != baseline.AssetDrawer ? local.AssetDrawer : current.AssetDrawer,
            // The floating tree's pin and side are page preferences too. A side the owner
            // snapped this page to is published; otherwise the latest saved side wins.
            TreePinned = local.TreePinned != baseline.TreePinned ? local.TreePinned : current.TreePinned,
            TreeSide = local.TreeSide != baseline.TreeSide ? local.TreeSide : current.TreeSide,
            // Inspector/Scene Tree visibility is a layout preference like the
            // drawer: publish a value this page changed, otherwise keep latest.
            DetailsVisible = local.DetailsVisible != baseline.DetailsVisible ? local.DetailsVisible : current.DetailsVisible,
            TreeVisible = local.TreeVisible != baseline.TreeVisible ? local.TreeVisible : current.TreeVisible,
            SnapMoveEnabled = local.SnapMoveEnabled != baseline.SnapMoveEnabled ? local.SnapMoveEnabled : current.SnapMoveEnabled,
            SnapMoveIncrement = local.SnapMoveIncrement != baseline.SnapMoveIncrement ? local.SnapMoveIncrement : current.SnapMoveIncrement,
            SnapRotateEnabled = local.SnapRotateEnabled != baseline.SnapRotateEnabled ? local.SnapRotateEnabled : current.SnapRotateEnabled,
            SnapRotateIncrement = local.SnapRotateIncrement != baseline.SnapRotateIncrement ? local.SnapRotateIncrement : current.SnapRotateIncrement,
            SnapScaleEnabled = local.SnapScaleEnabled != baseline.SnapScaleEnabled ? local.SnapScaleEnabled : current.SnapScaleEnabled,
            SnapScaleIncrement = local.SnapScaleIncrement != baseline.SnapScaleIncrement ? local.SnapScaleIncrement : current.SnapScaleIncrement,
            CameraSpeed = local.CameraSpeed != baseline.CameraSpeed ? local.CameraSpeed : current.CameraSpeed,
            CameraFieldOfViewDegrees = local.CameraFieldOfViewDegrees != baseline.CameraFieldOfViewDegrees ? local.CameraFieldOfViewDegrees : current.CameraFieldOfViewDegrees,
            // Sequence comparison, not ReferenceEquals: PersistLayoutPreference
            // re-creates these arrays on every save, so a reference check made
            // a stale tab's unchanged copy always win over the latest saved one.
            ContentsPinned = SamePreferencePaths(local.ContentsPinned, baseline.ContentsPinned) ? current.ContentsPinned : local.ContentsPinned,
            ContentsRecent = SamePreferencePaths(local.ContentsRecent, baseline.ContentsRecent) ? current.ContentsRecent : local.ContentsRecent,
            // Canonical UE6 projects are separate from legacy Godot ProjectChoice
            // entries. An untouched stale page keeps the latest saved list.
            PinnedNativeGames = pins.ToArray(),
            LevelPanels = SamePreferencePaths(local.LevelPanels, baseline.LevelPanels) ? current.LevelPanels : local.LevelPanels,
            CanonicalProjects = SamePreferencePaths(local.CanonicalProjects, baseline.CanonicalProjects) ? current.CanonicalProjects : local.CanonicalProjects,
            CanonicalRoot = SamePreferenceRoot(local.CanonicalRoot, baseline.CanonicalRoot) ? current.CanonicalRoot : local.CanonicalRoot
        };
    }

    private static string PreferenceRootKey(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    private static bool SamePreferenceRoot(string? left, string? right) => left is null || right is null
        ? left is null && right is null : PreferencePathComparer.Equals(PreferenceRootKey(left), PreferenceRootKey(right));

    private static bool SamePreferencePaths(string[]? left, string[]? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return left.Length == right.Length
            && left.Zip(right).All(pair => PreferencePathComparer.Equals(pair.First, pair.Second));
    }

    private static void ValidatePreferences(Preferences preferences)
    {
        if (preferences.Schema != 1 || (preferences.Projects?.Length ?? 0) > 100)
            throw new InvalidDataException("The saved Games workspace has an unsupported schema or project count. Its contents were preserved.");
        if (preferences.Executable is { } executable && (!Path.IsPathFullyQualified(executable) || executable.Contains('\0'))
            || preferences.SelectedRoot is { } root && (!Path.IsPathFullyQualified(root) || root.Contains('\0'))
            || preferences.SelectedFile is { } file && (preferences.SelectedRoot is null || GodotDiagnostics.SafeProjectRelativePath(file) != file))
            throw new InvalidDataException("The Games workspace contains an invalid runtime or selected-project path. Its contents were preserved.");
        foreach (var size in new[] { preferences.HierarchyWidth, preferences.InspectorWidth, preferences.AssetDrawerHeight })
            if (size is { } value && (!double.IsFinite(value) || value is < 100 or > 800))
                throw new InvalidDataException("The Games workspace contains an invalid panel size. Its contents were preserved.");
        if (preferences.TreeSide is { } side && side is not ("left" or "right"))
            throw new InvalidDataException("The Games workspace contains an invalid floating tree side. Its contents were preserved.");
        if (preferences.CameraSpeed is { } speed && (!double.IsFinite(speed) || speed is < 0.1 or > 5))
            throw new InvalidDataException("The Games workspace contains an invalid editor camera speed. Its contents were preserved.");
        if (preferences.CameraFieldOfViewDegrees is { } fov && (!double.IsFinite(fov) || fov is < 10 or > 120))
            throw new InvalidDataException("The Games workspace contains an invalid editor camera field of view. Its contents were preserved.");
        foreach (var paths in new[] { preferences.ContentsPinned, preferences.ContentsRecent })
            if (paths is not null && (paths.Length > 64 || paths.Any(path => path is null || GodotDiagnostics.SafeProjectRelativePath(path) != path)))
                throw new InvalidDataException("The Games workspace contains an invalid contents shortcut. Its contents were preserved.");
        if (preferences.CanonicalRoot is { } canonicalRoot
            && (!Path.IsPathFullyQualified(canonicalRoot) || canonicalRoot.Contains('\0')))
            throw new InvalidDataException("The Games workspace contains an invalid canonical UE6 project selection. Its contents were preserved.");
        if (preferences.PinnedNativeGames is { } pins && (pins.Length > 100 ||
            pins.Any(path => string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.Contains('\0')) ||
            pins.Distinct(PreferencePathComparer).Count() != pins.Length))
            throw new InvalidDataException("The saved game pins are invalid. Your settings were preserved.");
        if (preferences.CanonicalProjects is not null)
        {
            if (preferences.CanonicalProjects.Length > 100)
                throw new InvalidDataException("The Games workspace lists too many canonical UE6 projects. Its contents were preserved.");
            var canonicalSeen = new HashSet<string>(PreferencePathComparer);
            foreach (var canonicalPath in preferences.CanonicalProjects)
                if (string.IsNullOrWhiteSpace(canonicalPath) || !Path.IsPathFullyQualified(canonicalPath)
                    || canonicalPath.Contains('\0') || !canonicalSeen.Add(canonicalPath))
                    throw new InvalidDataException("The Games workspace contains an invalid or duplicate canonical UE6 project path. Its contents were preserved.");
        }
        foreach (var increment in new[] { preferences.SnapMoveIncrement, preferences.SnapRotateIncrement, preferences.SnapScaleIncrement })
            if (increment is { } value && !GamesSnapSettings.IsValidIncrement(value))
                throw new InvalidDataException("The Games workspace contains an invalid transform snap increment. Its contents were preserved.");
        var seen = new HashSet<string>(PreferencePathComparer);
        foreach (var project in preferences.Projects ?? [])
        {
            if (project is null || string.IsNullOrWhiteSpace(project.Root) || !Path.IsPathFullyQualified(project.Root)
                || project.Root.Contains('\0') || project.Name is null || !seen.Add(PreferenceRootKey(project.Root))
                || project.View is not ("auto" or "projects" or "3d" or "2d" or "ui" or "development" or "assets" or "settings")
                || project.Scene is { } scene && (GodotDiagnostics.SafeProjectRelativePath(scene) != scene || !scene.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                || project.Node is { } node && (node.Length > 4096 || node.Any(char.IsControl)))
                throw new InvalidDataException("The Games workspace contains an invalid or duplicate project entry. Its contents were preserved.");
        }
    }

    private static void DemandUnlinkedPreferencePath(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Games preferences cannot use a linked path. Its contents were preserved.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}
