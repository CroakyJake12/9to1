using System.Numerics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using CakeOS.Cui.Runtime;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private string _toolMenu = "", _editorMode = "select";
    private readonly HashSet<string> _pinnedPanels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CanonicalEntityChoice> _treeRows = new();
    private sealed record Change(string Root, string Path, GamesCanonicalScene Before, GamesCanonicalScene After);
    private readonly List<Change> _previousChanges = [], _futureChanges = [];
    private bool _hasPicked;

    private void MountFloatingControls()
    {
        Mount("level-search", new TextBox());
        Input("level-search").TextChanged += (_, _) => RefreshHierarchy();
        foreach (var key in new[] { "mode", "select", "landscape", "modelling", "pgc", "place", "done", "save",
            "undo", "redo", "camera", "panels", "settings", "tree", "content", "log", "properties", "tree-header",
            "content-header", "log-header", "properties-header", "tree-pin", "content-pin", "log-pin", "properties-pin",
            "content-close", "log-close", "show-properties", "copy", "delete", "more", "components", "parent", "focus",
            "scenes", "scene-options", "all-games", "get", "reset-camera" })
        {
            var button = new Button();
            Mount("float-" + key, button);
            button.Click += async (_, _) => await FloatActionAsync(key);
        }
        _levelView.AddHandler(PointerPressedEvent, (_, _) =>
        {
            if (!LevelInteractive) return;
            _toolMenu = "";
            if (!_pinnedPanels.Contains("tree")) _outliner = false;
            if (!_pinnedPanels.Contains("content")) _contentDrawer = false;
            if (!_pinnedPanels.Contains("log")) _showingLog = false;
            if (!_pinnedPanels.Contains("properties")) _details = false;
            LayoutLevel();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!LevelInteractive || e.Handled) return;
            if (e.Key == Key.Escape && _toolMenu != "") { _toolMenu = ""; LayoutLevel(); e.Handled = true; }
            else if (e.Key == Key.Escape && _editorMode != "select")
            { _editorMode = "select"; LayoutLevel(); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OpenLevelPanels()
    {
        ResetLevelAssistant();
        _pinnedPanels.Clear();
        foreach (var key in _preferences.LevelPanels ?? [])
            if (key is "tree" or "content" or "log" or "properties") _pinnedPanels.Add(key);
        _outliner = _pinnedPanels.Contains("tree");
        _contentDrawer = _pinnedPanels.Contains("content");
        _showingLog = _pinnedPanels.Contains("log");
        _details = _pinnedPanels.Contains("properties");
        _hasPicked = false;
        _toolMenu = "";
        _editorMode = "select";
        Input("level-search").Text = "";
        _previousChanges.Clear(); _futureChanges.Clear();
    }

    private void ToggleLevelPanel(string key, bool force = false)
    {
        switch (key)
        {
            case "tree": _outliner = force || !_outliner; _editorMode = "select"; break;
            case "properties": _details = force || !_details; break;
            case "content":
                _contentDrawer = force || !_contentDrawer;
                if (_contentDrawer && !_pinnedPanels.Contains("log")) _showingLog = false;
                break;
            case "log":
                _showingLog = force || !_showingLog;
                if (_showingLog && !_pinnedPanels.Contains("content")) _contentDrawer = false;
                break;
        }
        LayoutLevel();
    }

    private async Task FloatActionAsync(string key)
    {
        if (!LevelInteractive) return;
        if (key is "mode" or "panels" or "camera" or "more" or "scenes")
        {
            _toolMenu = _toolMenu == key ? "" : key;
            LayoutLevel();
            return;
        }
        if (key.EndsWith("-pin", StringComparison.Ordinal) || key.EndsWith("-header", StringComparison.Ordinal))
        {
            var name = key.Split('-')[0];
            if (!_pinnedPanels.Remove(name)) { _pinnedPanels.Add(name); ToggleLevelPanel(name, true); }
            LayoutLevel();
            await ActAsync("level.persist");
            return;
        }
        _toolMenu = "";
        switch (key)
        {
            case "select": case "done": case "landscape": case "modelling": case "pgc":
                _editorMode = key == "done" ? "select" : key;
                if (_editorMode != "select") _outliner = false;
                SetLevelTool("select");
                break;
            case "tree": case "properties": case "content": case "log": ToggleLevelPanel(key); break;
            case "content-close": _contentDrawer = false; break;
            case "log-close": _showingLog = false; break;
            case "settings": case "scene-options": _details = true; _levelInspector = "World"; break;
            case "components": _details = true; _levelInspector = "Components"; break;
            case "show-properties": case "parent": _details = true; _levelInspector = "Transform"; break;
            case "reset-camera": _levelView.ResetCamera(); break;
            case "focus": _levelView.FitToScene(true); break;
            case "all-games": await ActAsync("projects"); break;
            case "get": await CheckEditorDownloadAsync(); break;
            case "save": await ActCanonicalAsync("stage"); break;
            case "copy": case "delete": case "undo": case "redo": case "place": await ActAsync("level." + key); break;
        }
        LayoutLevel();
    }

    private void PickHierarchyNode(string key)
    {
        if (!LevelInteractive || !_treeRows.TryGetValue(key, out var row) ||
            !_canonicalEntities.Any(e => ReferenceEquals(e, row))) return;
        _hasPicked = true;
        _toolMenu = "";
        Select("canonical-entities").SelectedItem = row;
        PresentLevel();
    }

    private void RefreshHierarchy()
    {
        if (!ShowNativeGame || _disposed) return;
        var filter = Input("level-search").Text?.Trim() ?? "";
        _treeRows.Clear();
        var roots = _canonicalEntities.ToLookup(e => e.ParentId ?? "");
        var order = new Stack<(CanonicalEntityChoice Row, int Depth)>();
        foreach (var row in roots[""].Reverse()) order.Push((row, 0));
        var rows = new List<Dictionary<string, object?>>();
        while (order.TryPop(out var next))
        {
            var (row, depth) = next;
            foreach (var child in roots[row.EntityId].Reverse()) order.Push((child, depth + 1));
            if (!row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var key = Guid.NewGuid().ToString("N");
            _treeRows.Add(key, row);
            rows.Add(new()
            {
                ["Key"] = key, ["Name"] = row.Name, ["Selected"] = row.EntityId == _canonicalSelectedEntity?.EntityId,
                ["Path"] = row.ParentName == null ? row.Name : row.ParentName + " / " + row.Name,
                ["Indent"] = $"{12 + Math.Min(5, depth) * 12} 0 0 0"
            });
        }
        _bindings.Set("Games.Hierarchy", rows.ToArray());
        _bindings.Set("Games.NoEntities", rows.Count == 0);
    }

    private void LayoutFloating()
    {
        var h = Bounds.Height > 0 ? Bounds.Height : 820;
        var w = Bounds.Width > 0 ? Bounds.Width : 1400;
        var drawer = Math.Clamp((int)(h * .34), 156, 300);
        var log = Math.Clamp((int)(h * .24), 122, 200);
        var offset = (_contentDrawer ? drawer + 7 : 0) + (_showingLog ? log + 7 : 0);
        var dock = (_contentDrawer && _pinnedPanels.Contains("content") ? drawer + 7 : 0) +
            (_showingLog && _pinnedPanels.Contains("log") ? log + 7 : 0);
        _bindings.Set("Games.ContentHeight", drawer);
        _bindings.Set("Games.LogHeight", log);
        _bindings.Set("Games.MenuHeight", Math.Max(128, h - 110));
        _bindings.Set("Games.StatusWidth", Math.Clamp(w * .5 - 86, 60, 445));
        PlaceLevelAssistant();
        _bindings.Set("Games.ContentMargin", "14 0 14 72");
        _bindings.Set("Games.LogMargin", $"14 0 14 {72 + (_contentDrawer ? drawer + 7 : 0)}");
        _bindings.Set("Games.TreeHeight", Math.Clamp(102 + 38 * _treeRows.Count + 40, 196, Math.Max(196, h - 196 - offset)));
        _bindings.Set("Games.PropertiesHeight", Math.Max(182, h - 145 - offset));
        _bindings.Set("Games.ViewportInsets", $"0 0 0 {dock}");
        _bindings.Set("Games.SelectionMargin", $"0 0 0 {Math.Clamp((int)(h / 5), 74, 160) + offset}");
        _bindings.Set("Games.LevelHasSelection", _hasPicked && _canonicalSelectedEntity != null && !_details &&
            (!_outliner || w > 1060) && offset < h * .5);
        foreach (var name in new[] { "mode", "camera", "panels", "scenes", "more" })
            _bindings.Set("Games.Menu." + name, name == _toolMenu);
        foreach (var name in new[] { "tree", "properties", "content", "log" })
        {
            _bindings.Set("Games.Pinned." + name, _pinnedPanels.Contains(name));
            _bindings.Set("Games.Open." + name, name switch { "tree" => _outliner, "properties" => _details, "log" => _showingLog, _ => _contentDrawer });
        }
        foreach (var name in new[] { "select", "modelling", "landscape", "pgc" })
            _bindings.Set("Games.Mode." + name, name == _editorMode);
        _bindings.Set("Games.SpecialMode", _editorMode != "select");
        _bindings.Set("Games.ModeTitle", _editorMode switch
        {
            "modelling" => "Modelling · Box", "landscape" => "Landscape · Ground plane", "pgc" => "PGC · Grid of nine", _ => "Select"
        });
        _bindings.Set("Games.Orthographic", _levelView.Orthographic);
        var state = _canonicalNotice.Length > 0 ? _canonicalNotice :
            $"{_canonicalPreviewSceneName} level · {_canonicalPreviewScene?.Dimension.ToUpperInvariant()} scene · {_levelView.Tool}";
        _bindings.Set("Games.LevelStatus", state);
    }

    private async Task ApplyLevelActionAsync(string action, CancellationToken token)
    {
        if (action == "level.persist")
        {
            _preferences = _preferences with { LevelPanels = _pinnedPanels.Order().ToArray() };
            await SavePreferencesAsync(token);
            return;
        }
        if (!ShowNativeGame || _canonicalProjectRoot is not { } root || _canonicalPreviewScene is not { } before ||
            _canonicalSceneChoices.FirstOrDefault(s => s.Id == before.Id) is not { } choice ||
            _canonicalStore is not GamesCanonicalProjectStore store) return;
        var rows = before.Entities.ToList();
        var pick = _canonicalSelectedEntity?.EntityId;
        var history = action == "level.undo" ? _previousChanges : _futureChanges;
        var isHistory = action is "level.undo" or "level.redo";
        string Unique(string stem)
        {
            string name = stem;
            for (var suffix = 2; rows.Any(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); suffix++)
                name = stem + " " + suffix;
            return name;
        }
        GamesCanonicalScene after;
        if (isHistory)
        {
            if (history.Count == 0) return;
            var entry = history[^1];
            if (entry.Root != root || entry.Path != choice.Path ||
                !ReferenceEquals(before, action == "level.undo" ? entry.After : entry.Before) &&
                JsonSerializer.Serialize(before) != JsonSerializer.Serialize(action == "level.undo" ? entry.After : entry.Before))
                throw new InvalidOperationException("The scene changed. Reopen the original scene to review it.");
            after = action == "level.undo" ? entry.Before : entry.After;
        }
        else
        {
            if (action == "level.place")
            {
                if (_editorMode is not ("landscape" or "modelling" or "pgc")) return;
                var plane = _editorMode == "landscape";
                var count = _editorMode == "pgc" ? 9 : 1;
                var span = before.Dimension == "2d" ? 80d : 3d;
                for (var i = 0; i < count; i++)
                {
                    pick = Guid.NewGuid().ToString("N");
                    var x = count == 1 ? 0 : (i % 3 - 1) * span;
                    var d = count == 1 ? 0 : (i / 3 - 1) * span;
                    var label = plane ? "Ground" : count == 1 ? "Box" : "Grid box";
                    var transform = new GamesCanonicalTransform(before.Dimension == "2d" ? [x, d, 0] : [x, 0, d],
                        [0,0,0], [1,1,1]);
                    rows.Add(new(pick, Unique(label), null, transform, [], new()
                    {
                        ["9to1.blockout"] = JsonSerializer.SerializeToElement(plane ? "plane" : "box")
                    }));
                }
            }
            else
            {
                var selected = rows.FirstOrDefault(e => e.Id == pick);
                if (selected == null) return;
                if (action == "level.delete")
                {
                    if (rows.Any(e => e.Parent == selected.Id) || selected.Components.Any(c =>
                        c.Bindings?.Length > 0 || c.EventBindings?.Length > 0 || c.Type == "cui"))
                        throw new InvalidOperationException("Move children and remove event or UI bindings first.");
                    rows.Remove(selected);
                    pick = null;
                }
                else if (action == "level.copy")
                {
                    if (selected.Components.Any(c => c.Bindings?.Length > 0 || c.EventBindings?.Length > 0 || c.Type == "cui"))
                        throw new InvalidOperationException("Remove UI or event bindings before duplicating this entity.");
                    pick = Guid.NewGuid().ToString("N");
                    var pos = selected.Transform.Position.ToArray();
                    pos[0] += before.Dimension == "2d" ? 48 : 2;
                    rows.Add(selected with { Id = pick, Name = Unique(selected.Name + " copy"),
                        Transform = selected.Transform with { Position = pos },
                        Components = selected.Components.Select(c => c with { Id = Guid.NewGuid().ToString("N") }).ToArray() });
                }
                else return;
            }
            after = before with { Entities = rows.ToArray() };
        }
        await store.ApplySceneRevisionAsync(root, choice.Path, before, after, token);
        if (isHistory)
        {
            var dest = action == "level.undo" ? _futureChanges : _previousChanges;
            dest.Add(history[^1]);
            history.RemoveAt(history.Count - 1);
        }
        else RecordLevelChange(root, choice.Path, before, after);
        await RefreshCanonicalAsync(root, token);
        _canonicalSelectedEntity = _canonicalEntities.FirstOrDefault(e => e.EntityId == pick);
        _hasPicked = _canonicalSelectedEntity != null;
        _canonicalStage = await store.StageAsync(root, token);
        _canonicalNotice = action == "level.place" ? "Blockout saved in the 9to1 scene." :
            action == "level.delete" ? "Entity deleted. Use Undo to restore it." : "Scene saved.";
        if (action == "level.place" || isHistory && before.Entities.Length != after.Entities.Length)
        {
            BindSceneViewport(_canonicalPreviewScene);
            _levelView.FitToScene();
        }
    }

    private void RecordLevelChange(string root, string path, GamesCanonicalScene before, GamesCanonicalScene after)
    {
        if (before.Id != after.Id || JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after)) return;
        _futureChanges.Clear();
        _previousChanges.Add(new(root, path, before, after));
        if (_previousChanges.Count > 20) _previousChanges.RemoveAt(0);
    }

    private async Task CheckEditorDownloadAsync()
    {
        if (_busy || _disposed || _retiring) return;
        _busy = true;
        var token = _lifetime.Token;
        try
        {
            _canonicalNotice = "Checking 9to1 releases…";
            PresentLevel();
            await _authorize(token);
            _canonicalNotice = await GamesEditorDownload.FetchAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidDataException or
            InvalidOperationException or System.Security.Cryptography.CryptographicException or JsonException or
            UnauthorizedAccessException or FormatException or ArgumentException or OperationCanceledException)
        {
            _canonicalNotice = "The 9to1 editor download could not be verified. Check your connection and try again.";
        }
        finally { _busy = false; if (!_disposed && !_retiring) Present(); }
    }
}
