using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>The editor shell around the scene: live draft application with undo,
/// a contextual add dialog, the docked asset browser and resizable panes.</summary>
internal sealed partial class GamesWorkspacePage
{
    private string? _livePendingKey;
    private string? _contentsFolder;
    private bool _restoringLayout;
    private readonly DispatcherTimer _layoutSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };

    private static string AssetIcon(GodotProjectFile file) => file.Kind switch
    {
        GodotFileKind.Scene => "layers",
        GodotFileKind.Script => "code",
        GodotFileKind.Asset => Path.GetExtension(file.RelativePath).ToLowerInvariant() is ".wav" or ".ogg" or ".mp3" ? "volume" : "image",
        GodotFileKind.Resource => "file",
        GodotFileKind.Project => "settings",
        _ => "file"
    };

    private static string AssetKindLabel(GodotProjectFile file) => file.Kind switch
    {
        GodotFileKind.Scene => "Scene",
        GodotFileKind.Script => "Script",
        GodotFileKind.Asset => Path.GetExtension(file.RelativePath).ToLowerInvariant() is ".wav" or ".ogg" or ".mp3" ? "Audio" : "Image",
        GodotFileKind.Resource => "Resource",
        GodotFileKind.Project => "Project",
        _ => "File"
    };

    private static string AssetFolder(string relative)
    {
        var slash = relative.LastIndexOf('/');
        return slash <= 0 ? "/" : relative[..slash];
    }

    private static bool IsPlaceableAsset(string relative) => Path.GetExtension(relative).ToLowerInvariant()
        is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gd";

    private sealed record FolderChoice(string? Path, string Label)
    { public override string ToString() => Label; }

    private static string FileKindLabel(GodotProjectFile file)
    {
        var extension = Path.GetExtension(file.RelativePath).ToLowerInvariant();
        if (IsGraphPath(file.RelativePath)) return "Visual script";
        return file.Kind switch
        {
            GodotFileKind.Scene => extension is ".glb" or ".gltf" or ".obj" ? "Model" : "Scene",
            GodotFileKind.Script => extension is ".gdshader" or ".shader" or ".glsl" ? "Shader" : "Script",
            GodotFileKind.Resource => "Resource",
            GodotFileKind.Asset => extension switch
            {
                ".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" or ".bmp" => "Image",
                ".wav" or ".ogg" or ".mp3" or ".flac" => "Audio",
                ".glb" or ".gltf" or ".obj" or ".fbx" => "Model",
                ".ttf" or ".otf" => "Font",
                _ => "File"
            },
            GodotFileKind.Project => "Project",
            _ => "File"
        };
    }

    private ListBox CreateFileTileList()
    {
        ListBox? list = null;
        list = new ListBox
        {
            Name = "games-files",
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<FileChoice>((choice, _) =>
            {
                var file = choice?.File;
                var image = new Image
                {
                    Width = 48, Height = 36, Stretch = Stretch.Uniform,
                    Source = file is null ? null : ResolveGamesAtlasIcon("icon:" + AssetIcon(file), list!)
                };
                var name = new TextBlock
                {
                    Text = file is null ? "" : Path.GetFileName(file.RelativePath), FontSize = 10.5, MaxWidth = 104,
                    TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                var kind = new TextBlock
                {
                    Text = file is null ? "" : FileKindLabel(file), FontSize = 9, Opacity = .68,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                var stack = new StackPanel { Spacing = 2, Children = { image, name, kind } };
                var border = new Border { Width = 112, Padding = new Thickness(5), Child = stack };
                ToolTip.SetTip(border, file?.RelativePath ?? "");
                return border;
            })
        };
        return list;
    }

    private string ContentsFolder() => _contentsFolder ?? "";

    private void PresentContentsFolders()
    {
        var folders = Select("contents-folders");
        if (folders is null || !_controls.ContainsKey("contents-folders")) return;
        var choices = new List<FolderChoice> { new(null, "All contents"), new("", "Project root") };
        foreach (var folder in _project?.Directories ?? [])
            choices.Add(new(folder, folder));
        var selected = _contentsFolder;
        folders.ItemsSource = choices;
        folders.SelectedItem = choices.FirstOrDefault(choice => choice.Path == selected) ?? choices[0];
        PresentContentsPath();
    }

    private void PresentContentsPath()
    {
        var project = _project;
        var label = project is null ? "Contents" : project.Name;
        if (_contentsFolder is { Length: > 0 } folder)
            label += " / " + folder.Replace("/", " / ", StringComparison.Ordinal);
        else if (_contentsFolder is not null) label += " / Project";
        Label("contents-path", label);
    }

    private ListBox CreateAssetTileList() => new()
    {
        Name = "games-asset-tiles",
        ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
        ItemTemplate = new FuncDataTemplate<AssetTile>((tile, _) =>
        {
            var image = new Image { Width = 52, Height = 38, Stretch = Stretch.Uniform, Source = tile?.Preview };
            var name = new TextBlock
            {
                Text = tile?.Name ?? "", FontSize = 10.5, MaxWidth = 92, TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center
            };
            var kind = new TextBlock
            {
                Text = tile?.Kind ?? "", FontSize = 9, Opacity = .68,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var stack = new StackPanel { Spacing = 2, Children = { image, name, kind } };
            var border = new Border { Width = 98, Padding = new Thickness(4), Child = stack };
            ToolTip.SetTip(border, tile?.Detail ?? "");
            return border;
        })
    };

    private async Task RefreshAssetTilesAsync(CancellationToken token)
    {
        ClearAssetTiles();
        var project = _project;
        if (project is null) { PresentAssetTiles(); return; }
        var iconTarget = _controls["asset-tiles"];
        var operations = _workspace as IGodotProjectFileOperations;
        var thumbnailBudget = 36;
        var files = project.Files.Where(file => file.Kind != GodotFileKind.Project).Take(400).ToArray();
        var tiles = new List<AssetTile>(files.Length);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_project, project)) return;
            IImage? preview = null;
            var extension = Path.GetExtension(file.RelativePath).ToLowerInvariant();
            if (extension is ".png" or ".jpg" or ".jpeg" or ".webp" && operations is not null && thumbnailBudget > 0)
            {
                thumbnailBudget--;
                try
                {
                    var data = await operations.ReadAssetPreviewAsync(project.Root, file.RelativePath, token);
                    token.ThrowIfCancellationRequested();
                    using var stream = new MemoryStream(data.Bytes, writable: false);
                    var bitmap = Bitmap.DecodeToWidth(stream, 96);
                    _assetTileBitmaps.Add(bitmap);
                    preview = bitmap;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException
                    or NotSupportedException or InvalidOperationException) { preview = null; }
            }
            preview ??= ResolveGamesAtlasIcon("icon:" + AssetIcon(file), iconTarget);
            tiles.Add(new AssetTile(file.RelativePath, Path.GetFileName(file.RelativePath),
                AssetKindLabel(file), AssetFolder(file.RelativePath), preview, file.RelativePath));
        }
        if (!ReferenceEquals(_project, project)) return;
        _assetTiles.Clear(); _assetTiles.AddRange(tiles);
        var folders = new[] { "All folders" }.Concat(_assetTiles.Select(tile => tile.Folder)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase)).ToArray();
        var previousFolder = Select("asset-folders").SelectedItem as string ?? "All folders";
        Select("asset-folders").ItemsSource = folders;
        Select("asset-folders").SelectedItem = folders.FirstOrDefault(folder =>
            string.Equals(folder, previousFolder, StringComparison.OrdinalIgnoreCase)) ?? folders[0];
        PresentAssetTiles();
    }

    private void PresentAssetTiles()
    {
        var tiles = Select("asset-tiles");
        if (tiles is null || !_controls.ContainsKey("asset-tiles")) return;
        var query = Input("asset-search").Text?.Trim() ?? "";
        var folder = Select("asset-folders").SelectedItem as string ?? "All folders";
        var kind = (Select("asset-kind").SelectedItem as KindChoice)?.Kind;
        var selected = (tiles.SelectedItem as AssetTile)?.RelativePath;
        var shown = _assetTiles.Where(tile =>
                (query.Length == 0 || tile.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase))
                && (folder == "All folders" || string.Equals(tile.Folder, folder, StringComparison.OrdinalIgnoreCase))
                && (kind is null || tile.Kind == kind.Value.ToString() || kind == GodotFileKind.Asset && tile.Kind is "Image" or "Audio"))
            .ToArray();
        tiles.ItemsSource = shown;
        tiles.SelectedItem = shown.FirstOrDefault(tile => tile.RelativePath == selected);
        Enabled("asset-drawer-close", _initialized && !_busy && !_retiring);
    }

    private void ClearAssetTiles()
    {
        _assetTiles.Clear();
        Select("asset-tiles").ItemsSource = Array.Empty<AssetTile>();
        foreach (var bitmap in _assetTileBitmaps) bitmap.Dispose();
        _assetTileBitmaps.Clear();
    }

    private async Task OpenSelectedAssetAsync()
    {
        if (_busy || _loadingProject || _retiring || IsPreview) return;
        if (Select("asset-tiles").SelectedItem is not AssetTile tile) return;
        var extension = Path.GetExtension(tile.RelativePath).ToLowerInvariant();
        if (extension == ".tscn")
        {
            try
            {
                DemandSaved();
                await OpenSourceAsync(tile.RelativePath, _lifetime.Token);
                await ShowSceneViewAsync("return", _lifetime.Token);
                Label("status", "Opened " + tile.RelativePath + ".");
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            { Label("status", error.Message); }
            return;
        }
        if (extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".wav" or ".ogg" or ".mp3")
        {
            var file = _project?.Files.FirstOrDefault(candidate => candidate.RelativePath == tile.RelativePath);
            if (file is null) { Label("status", "Refresh the project contents before opening this file."); return; }
            try
            {
                await OpenFileAsync(file, _lifetime.Token);
                SetWorkspaceView("assets");
                Label("status", "Showing " + tile.RelativePath + " in Assets.");
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            { Label("status", error.Message); }
            return;
        }
        try
        {
            DemandSaved();
            await OpenSourceAsync(tile.RelativePath, _lifetime.Token);
            SetWorkspaceView("development");
            Label("status", "Opened " + tile.RelativePath + " in the project source editor.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        { Label("status", error.Message); }
    }

    private void BeginAssetDrag(PointerPressedEventArgs args)
    {
        if (_busy || _loadingProject || _retiring || _project is null || _sceneDocument is null
            || IsPreview || !IsSceneSource || !args.GetCurrentPoint(Select("asset-tiles")).Properties.IsLeftButtonPressed) return;
        var source = args.Source as Visual;
        while (source is not null and not ListBoxItem) source = source.GetVisualParent();
        if (source is not ListBoxItem { DataContext: AssetTile tile } || !IsPlaceableAsset(tile.RelativePath)) return;
        CancelAssetDrag();
        _assetDrag = new(tile, _project.Root, _sceneDocument.SceneRelativePath, _sceneDocument.SourceSha256,
            _sourceRevision, args.Pointer, args.GetPosition(Select("asset-tiles")));
        Select("asset-tiles").Focus();
        args.Pointer.Capture(Select("asset-tiles"));
        Label("status", "Drag " + tile.Name + " onto the viewport to place it on the selected object.");
    }

    private void EndAssetDrag(PointerReleasedEventArgs args)
    {
        if (_assetDrag is not { } drag || drag.Pointer != args.Pointer) return;
        var end = args.GetPosition(Select("asset-tiles"));
        var moved = Math.Abs(end.X - drag.Start.X) + Math.Abs(end.Y - drag.Start.Y) > 4;
        var target = _sceneViewportHost;
        var overViewport = target.IsEffectivelyVisible
            && new Rect(default(Point), target.Bounds.Size).Contains(args.GetPosition(target));
        CancelAssetDrag();
        if (!moved || !overViewport) return;
        args.Handled = true;
        _pendingAssetDrop = new(drag.Tile, drag.ProjectRoot, drag.SourceSha, drag.Revision);
        _ = ActAsync("place-asset");
    }

    private void CancelAssetDrag()
    {
        var drag = _assetDrag; _assetDrag = null;
        drag?.Pointer.Capture(null);
    }

    private async Task PlaceAssetAsync(CancellationToken token)
    {
        var drop = _pendingAssetDrop; _pendingAssetDrop = null;
        var project = _project ?? throw new InvalidOperationException("Open a game project first.");
        if (drop is null || !IsSceneSource || IsPreview || _sceneDocument is null)
            throw new InvalidOperationException("Open a scene before placing an asset.");
        if (drop.ProjectRoot != project.Root || drop.Revision != _sourceRevision
            || drop.SourceSha != _sceneDocument.SourceSha256)
            throw new InvalidOperationException("The scene changed during the drag. The source draft was preserved; try again.");
        if (!project.Files.Any(file => file.RelativePath == drop.Tile.RelativePath))
            throw new InvalidOperationException("Refresh the project contents before placing this file.");
        var extension = Path.GetExtension(drop.Tile.RelativePath).ToLowerInvariant();
        if (extension is ".png" or ".jpg" or ".jpeg" or ".webp")
            await FileOperations().ReadAssetPreviewAsync(project.Root, drop.Tile.RelativePath, token);
        else
            _ = await _workspace.ReadAsync(project.Root, drop.Tile.RelativePath, token);
        var selected = DemandEditableSceneNode();
        if (extension == ".gd")
        {
            if (selected.Type is null || !GodotSceneDocument.RegisteredNodeTypes.Contains(selected.Type))
                throw new InvalidOperationException("Select a registered scene object before placing a script.");
            EditScene((document, node) => document.AssignExternalResource(document.SourceText, node.Identity,
                document.SourceSha256, drop.Tile.RelativePath), "asset:" + drop.Tile.RelativePath);
            Label("status", "Placed " + drop.Tile.RelativePath + " on " + selected.Name + ". Save scene to publish it.");
            return;
        }
        if (selected.Type is "Sprite2D" or "TextureRect")
        {
            EditScene((document, node) => document.AssignExternalResource(document.SourceText, node.Identity,
                document.SourceSha256, drop.Tile.RelativePath), "asset:" + drop.Tile.RelativePath);
            Label("status", "Placed " + drop.Tile.RelativePath + " on " + selected.Name + ". Save scene to publish it.");
            return;
        }
        // A texture dropped on any other object becomes a new Sprite2D child of that object.
        var name = Path.GetFileNameWithoutExtension(drop.Tile.RelativePath);
        if (string.IsNullOrWhiteSpace(name)) name = "Sprite";
        var path = selected.NodePath == "." ? name : selected.NodePath + "/" + name;
        var index = 1;
        while (_sceneDocument.Nodes.Any(node => node.NodePath == path)) path = (selected.NodePath == "." ? "" : selected.NodePath + "/")
            + name + (++index).ToString(CultureInfo.InvariantCulture);
        EditScene((document, node) =>
        {
            var text = document.AddNode(document.SourceText, node.Identity, path[(path.LastIndexOf('/') + 1)..], "Sprite2D");
            var next = GodotSceneDocument.Parse(document.ProjectRoot, document.SceneRelativePath, text);
            return next.AssignExternalResource(text, next.GetNode(path).Identity, next.SourceSha256, drop.Tile.RelativePath);
        }, "asset:" + drop.Tile.RelativePath);
        _selectedSceneNode = path;
        Label("status", "Added " + path + " with " + drop.Tile.RelativePath + ". Save scene to publish it.");
    }

    private void ShowComponentDialog()
    {
        if (!IsSceneSource || IsPreview) { Label("status", "Open a scene before adding an object."); return; }
        _showComponentDialog = true;
        var type = Select("component-type").SelectedItem as string ?? "Node3D";
        var suggested = SceneGraphType(type).Split(' ')[0];
        Input("component-name").Text = suggested;
        Present();
        Input("component-name").Focus();
        Input("component-name").SelectAll();
    }

    private void CloseComponentDialog()
    {
        _showComponentDialog = false;
        Present();
    }

    private void PushUndo(string previous, string? coalesceKey = null)
    {
        var now = DateTime.UtcNow;
        if (coalesceKey is not null && coalesceKey == _liveEditKey && (now - _liveEditAt).TotalSeconds < 1.5
            && _undo.Count > 0)
        { _liveEditAt = now; _redo.Clear(); return; }
        _undo.Add(previous);
        if (_undo.Count > 80) _undo.RemoveAt(0);
        _redo.Clear();
        _liveEditKey = coalesceKey ?? "";
        _liveEditAt = now;
    }

    private void UndoScene()
    {
        if (!IsSceneSource || _undo.Count == 0) { Label("status", "Nothing to undo in this scene."); return; }
        var current = Input("source").Text ?? "";
        var previous = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(current);
        ApplySceneHistory(previous, "Undid the last scene edit.");
    }

    private void RedoScene()
    {
        if (!IsSceneSource || _redo.Count == 0) { Label("status", "Nothing to redo in this scene."); return; }
        var current = Input("source").Text ?? "";
        var next = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(current);
        ApplySceneHistory(next, "Redid the scene edit.");
    }

    private void ApplySceneHistory(string text, string message)
    {
        Input("source").Text = text;
        UpdateAuthoringDocument();
        if (_selectedSceneNode is { } selected && _sceneDocument?.Nodes.Any(node => node.NodePath == selected) != true)
            _selectedSceneNode = _sceneDocument?.Nodes.FirstOrDefault()?.NodePath;
        _inspectorIdentity = null;
        PresentAuthoring(); PresentSource();
        Label("status", message + " Save scene to publish it.");
    }

    private void QueueLiveEdit(string key)
    {
        if (_applyingInspector || _presentingAuthoring || !_initialized || _busy || _loadingProject
            || _retiring || IsPreview || !IsSceneSource) return;
        _livePendingKey = key;
        _liveTimer.Stop(); _liveTimer.Start();
    }

    private void FlushLiveEdit()
    {
        _liveTimer.Stop();
        var key = _livePendingKey; _livePendingKey = null;
        if (key is null || _applyingInspector || _presentingAuthoring || !_initialized || _busy
            || _loadingProject || _retiring || IsPreview || !IsSceneSource || _sceneDocument is null) return;
        try
        {
            if (key.StartsWith("transform:", StringComparison.Ordinal))
                ApplyTransform(NumberVector("position"), NumberVector("rotation"), NumberVector("scale"), key);
            else if (key.StartsWith("hud:", StringComparison.Ordinal))
                ApplyHud(key);
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException
            or ArgumentException or FormatException)
        { Label("status", error.Message); }
    }

    private void ResizePane(bool horizontal, double value)
    {
        if (_restoringLayout) return;
        if (horizontal) _hierarchyWidth = value; else _inspectorWidth = value;
        LayoutAuthoring(IsNarrowLayout);
        PersistLayoutPreference();
    }

    private void PersistLayoutPreference()
    {
        if (_restoringLayout) return;
        _preferences = _preferences with
        {
            HierarchyWidth = _hierarchyWidth, InspectorWidth = _inspectorWidth,
            AssetDrawerHeight = _assetDrawerHeight, AssetDrawer = _showAssetDrawer
        };
        _layoutSaveTimer.Stop(); _layoutSaveTimer.Start();
    }

    private void RestoreLayoutPreferences()
    {
        _restoringLayout = true;
        try
        {
            _hierarchyWidth = Math.Clamp(_preferences.HierarchyWidth ?? _hierarchyWidth, 170, 460);
            _inspectorWidth = Math.Clamp(_preferences.InspectorWidth ?? _inspectorWidth, 250, 520);
            _assetDrawerHeight = Math.Clamp(_preferences.AssetDrawerHeight ?? _assetDrawerHeight, 120, 400);
            _showAssetDrawer = _preferences.AssetDrawer ?? _showAssetDrawer;
            ((GamesPanelSplitter)_controls["hierarchy-resize"]).SetValue(_hierarchyWidth);
            ((GamesPanelSplitter)_controls["inspector-resize"]).SetValue(_inspectorWidth);
            ((GamesPanelSplitter)_controls["asset-drawer-resize"]).SetValue(_assetDrawerHeight);
        }
        finally { _restoringLayout = false; }
        LayoutAuthoring(IsNarrowLayout);
    }

    private void SetComponentDialogHelp()
    {
        var parent = SelectedSceneNode();
        Label("component-dialog-help", parent is null
            ? "Select a parent object in the hierarchy first."
            : parent.NodePath == "." ? "The new object becomes a child of the scene root."
            : "The new object becomes a child of " + parent.Name + ".");
    }

    private async Task SaveLayoutPreferenceAsync(CancellationToken token)
    {
        _layoutSaveTimer.Stop();
        try { await SavePreferencesAsync(token); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or OperationCanceledException or System.Text.Json.JsonException)
        { if (!_disposed && !_retiring) Label("status", "The editor layout could not be saved: " + error.Message); }
    }
}
