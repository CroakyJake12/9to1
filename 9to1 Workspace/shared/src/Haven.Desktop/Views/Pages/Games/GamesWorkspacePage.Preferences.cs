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
                await _authorize(token);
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
                await _authorize(token);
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
        using var document = JsonDocument.Parse(bytes, new() { AllowDuplicateProperties = false });
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty(nameof(Preferences.Schema), out _))
            throw new InvalidDataException("The saved Games workspace has no schema. Its contents were preserved.");
        var preferences = document.RootElement.Deserialize<Preferences>()
            ?? throw new InvalidDataException("The saved Games workspace is empty. Its contents were preserved.");
        ValidatePreferences(preferences);
        return preferences;
    }

    private static Preferences MergePreferences(Preferences baseline, Preferences local, Preferences current, bool selectedExplicitly)
    {
        // Apply only this tab's changes. A stale tab may neither evict projects
        // added in a different tab nor silently unpin them.
        var pins = (current.PinnedNativeGames ?? []).ToHashSet(PreferencePathComparer);
        var original = (baseline.PinnedNativeGames ?? []).ToHashSet(PreferencePathComparer);
        var selected = (local.PinnedNativeGames ?? []).ToHashSet(PreferencePathComparer);
        pins.ExceptWith(original.Except(selected, PreferencePathComparer));
        pins.UnionWith(selected.Except(original, PreferencePathComparer));

        var selectedRoot = selectedExplicitly ? local.CanonicalRoot : current.CanonicalRoot;
        var projects = (current.CanonicalProjects ?? []).ToList();
        if (selectedExplicitly && selectedRoot is not null)
        {
            projects.RemoveAll(path => PreferencePathComparer.Equals(PreferenceRootKey(path), selectedRoot));
            projects.Insert(0, selectedRoot);
            if (projects.Count > 100)
            {
                var remove = projects.FindLastIndex(path => !pins.Contains(path));
                if (remove <= 0) throw new InvalidDataException("Unpin a game before adding another project.");
                projects.RemoveAt(remove);
            }
        }

        return current with
        {
            CanonicalProjects = projects.ToArray(),
            CanonicalRoot = selectedRoot,
            PinnedNativeGames = pins.Order(PreferencePathComparer).ToArray(),
            LevelPanels = (baseline.LevelPanels ?? []).SequenceEqual(local.LevelPanels ?? [], StringComparer.Ordinal)
                ? current.LevelPanels : local.LevelPanels
        };
    }

    private static string PreferenceRootKey(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private static void ValidatePreferences(Preferences preferences)
    {
        if (preferences.Schema != 1)
            throw new InvalidDataException("The saved Games workspace has an unsupported schema. Its contents were preserved.");
        static bool Invalid(string? path) => string.IsNullOrWhiteSpace(path) ||
            !Path.IsPathFullyQualified(path) || path.Contains('\0');
        if (preferences.CanonicalRoot is { } root && Invalid(root))
            throw new InvalidDataException("The saved Games project root is invalid. Its contents were preserved.");
        foreach (var paths in new[] { preferences.CanonicalProjects, preferences.PinnedNativeGames })
        {
            if (paths is not null && (paths.Length > 100 || paths.Any(Invalid) ||
                paths.Select(PreferenceRootKey).Distinct(PreferencePathComparer).Count() != paths.Length))
                throw new InvalidDataException("The Games workspace contains invalid or duplicate project paths. Its contents were preserved.");
        }
        if (preferences.LevelPanels is { } panels && (panels.Any(string.IsNullOrWhiteSpace) ||
            panels.Distinct(StringComparer.Ordinal).Count() != panels.Length))
            throw new InvalidDataException("The Games workspace has invalid panel entries. Its contents were preserved.");
    }

    private static void DemandUnlinkedPreferencePath(string path)
    {
        try { GamesProjectPaths.DemandUnlinkedPath(path); }
        catch (GamesCanonicalException error) { throw new IOException("Games preferences cannot use a linked path.", error); }
    }
}
