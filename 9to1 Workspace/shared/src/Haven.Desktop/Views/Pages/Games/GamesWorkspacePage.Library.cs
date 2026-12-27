using Avalonia.Controls;
using CakeOS.Cui;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private sealed record SavedGame(string Root, string Name, bool Pinned, GamesCanonicalProjectListing? Native, string? Scene);
    private sealed class LibraryActions(GamesWorkspacePage page) : ICuiActionDispatcher
    {
        public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested || parameter is not string key ||
                command is not ("game.open" or "game.pin") || !page._gameRows.TryGetValue(key, out var game) ||
                page._busy || page._retiring || page._disposed || page._loadingProject || !page._initialized ||
                page._activeView != "projects" || page.ShowNativeGame || page._showNewProject || page._gameSelection != null) return;
            page._gameSelection = game;
            try { await page.ActAsync(command); }
            finally { page._gameSelection = null; }
        }
    }

    private readonly Dictionary<string, SavedGame> _gameRows = new(StringComparer.Ordinal);
    private SavedGame? _gameSelection;
    private bool _managingNative;
    private string _gameSection = "overview";
    private bool ShowNativeGame => _managingNative && _canonicalProjectRoot != null && _canonicalProject != null && _activeView == "projects";

    private string ShortGamePath(string root)
    {
        var parent = ManagedProjectsParent();
        if (SameCanonicalRoot(root, parent)) return Path.GetFileName(Path.GetDirectoryName(parent)) + " / " + Path.GetFileName(parent);
        var directory = Path.GetDirectoryName(root);
        return directory != null && SameCanonicalRoot(directory, parent) ?
            Path.GetFileName(parent) + " / " + Path.GetFileName(root) : root;
    }

    private void PresentLibrary(string query)
    {
        var games = new List<SavedGame>();
        var pins = _preferences.PinnedNativeGames ?? [];
        foreach (var listing in _canonicalListings)
            games.Add(new(listing.Root, listing.Name, pins.Contains(listing.Root, PreferencePathComparer), listing, null));
        foreach (var game in _preferences.Projects ?? [])
            games.Add(new(game.Root, game.Name, game.Pinned, null, game.Scene));
        var rows = new List<Dictionary<string, object?>>();
        _gameRows.Clear();
        foreach (var game in games.Where(g => (g.Name + " " + g.Root).Contains(query, StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(g => g.Pinned).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
        {
            var key = Guid.NewGuid().ToString("N");
            _gameRows.Add(key, game);
            var format = game.Native is { IsValid: false } ? "Check project files"
                : game.Native != null ? "Unreal Engine 6" : "Godot" + (game.Scene == null ? "" : " · " + Path.GetFileName(game.Scene));
            rows.Add(new()
            {
                ["Id"] = key, ["Name"] = game.Name, ["Root"] = game.Root,
                ["Detail"] = format + "   ·   " + ShortGamePath(game.Root),
                ["Open"] = "Open " + game.Name, ["Pinned"] = game.Pinned, ["Pin"] = (game.Pinned ? "Unpin " : "Pin ") + game.Name
            });
        }
        var first = games.Count == 0;
        _bindings.Set("Games.LibraryRows", rows.ToArray());
        _bindings.Set("Games.SavedGames", !first);
        _bindings.Set("Games.LibraryActionAlignment", first ? "Center" : "Left");
        _bindings.Set("Games.Searching", query.Length != 0);
        _bindings.Set("Games.FirstGame", first);
        _bindings.Set("Games.NoResults", !first && rows.Count == 0);
    }

    private async Task UseGameAsync(bool pin, CancellationToken token)
    {
        if (_gameSelection is not { } game || !_gameRows.ContainsValue(game)) return;
        if (pin)
        {
            var previous = _preferences;
            if (game.Native != null)
            {
                var pinned = (_preferences.PinnedNativeGames ?? []).ToHashSet(PreferencePathComparer);
                if (!pinned.Remove(game.Root))
                {
                    if (pinned.Count >= 100) throw new InvalidOperationException("Unpin a game before adding another.");
                    pinned.Add(game.Root);
                }
                _preferences = _preferences with { PinnedNativeGames = pinned.ToArray() };
            }
            else
                _preferences = _preferences with { Projects = (_preferences.Projects ?? []).Select(p =>
                    p.Root == game.Root ? p with { Pinned = !p.Pinned } : p).ToArray() };
            try { await SavePreferencesAsync(token); }
            catch { _preferences = previous; throw; }
            PresentProjects();
            return;
        }
        DemandSaved();
        if (game.Native != null)
        {
            if (!game.Native.IsValid) throw new InvalidDataException(game.Native.Error ?? "Check the project folder and try again.");
            var current = await _canonicalStore.DescribeAsync(game.Root, token);
            if (current is not { IsValid: true } || current.Id != game.Native.Id)
                throw new InvalidDataException("The project changed on disk. Open its project file to check it again.");
            await OpenCanonicalAsync(game.Root, token, savePreference: true, restored: false);
            Label("status", "");
        }
        else
        {
            await OpenProjectAsync(game.Root, token);
            _managingNative = false;
        }
    }

    private void SetGameSection(string section)
    {
        _gameSection = section;
        foreach (var name in new[] { "overview", "scene", "objects", "assets", "tools" })
            _bindings.Set("Games.Section." + name, section == name);
    }

    private void MountGameLibrary()
    {
        _loader.SetActionDispatcher(new LibraryActions(this));
        _bindings.Set("Games.LibraryRows", Array.Empty<Dictionary<string, object?>>());
        foreach (var section in new[] { "overview", "scene", "objects", "assets", "tools" })
        {
            var button = new Button();
            Mount("section-" + section, button);
            button.Click += (_, _) =>
            {
                if (ShowNativeGame && !_retiring && !_disposed && !_showNewProject) SetGameSection(section);
            };
        }
        SetGameSection(_gameSection);
    }
}
