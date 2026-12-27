using System.Numerics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private readonly GamesSceneViewport _levelView = new();
    private bool _outliner = true, _details = true, _contentDrawer, _playingFromLevel;
    private string _levelInspector = "Transform";
    private string _levelTool = "select";
    private string? _viewedLevel;
    private bool _showingLog;
    private readonly Queue<string> _operationLog = new();

    private void MountLevelControls()
    {
        MountFloatingControls();
        _levelView.Immersive = true;
        _canonicalScenePreview.Content = _levelView;
        BindStudioBrush(_levelView, GamesSceneViewport.BackgroundProperty, "CuiWorkspaceBrush");
        BindStudioBrush(_levelView, GamesSceneViewport.ForegroundProperty, "CuiTextBrush");
        BindStudioBrush(_levelView, GamesSceneViewport.AccentProperty, "CuiAccentTextForegroundBrush");
        BindStudioBrush(_levelView, GamesSceneViewport.GridBrushProperty, "CuiTextSoftBrush");
        _levelView.SelectionChanged += (_, args) =>
        {
            if (!LevelInteractive) return;
            var row = _canonicalEntities.FirstOrDefault(entity => entity.EntityId == args.NodePath);
            _hasPicked = row != null;
            Select("canonical-entities").SelectedItem = row;
            PresentLevel();
        };
        _levelView.TransformProposed += async (_, args) =>
        {
            if (!LevelInteractive || _canonicalSelectedEntity is not { } selected || selected.EntityId != args.NodePath) return;
            var channel = _levelView.Tool switch { GamesSceneTool.Rotate => "rotation", GamesSceneTool.Scale => "scale", _ => "position" };
            var xyz = channel switch { "rotation" => args.RotationDegrees, "scale" => args.Scale, _ => args.Position };
            // The same per-axis authoring operation handles fields and viewport gestures.
            Input("canonical-" + channel + "-x").Text = FormatPreviewNumber(xyz.X);
            Input("canonical-" + channel + "-y").Text = FormatPreviewNumber(xyz.Y);
            Input("canonical-" + channel + "-z").Text = FormatPreviewNumber(xyz.Z);
            await ActCanonicalAsync("set-" + channel);
        };
        _levelView.KeyDown += (_, args) =>
        {
            if (args.Handled || !LevelInteractive || args.KeyModifiers != KeyModifiers.None) return;
            var tool = args.Key switch { Key.Q => "select", Key.W => "move", Key.E => "rotate", Key.R => "scale", _ => null };
            if (tool != null) { SetLevelTool(tool); args.Handled = true; }
        };
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (!LevelInteractive) return;
            if (args.Key == Key.Space && args.KeyModifiers == KeyModifiers.Control)
            {
                ToggleLevelPanel("content");
                LayoutLevel();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape && (_contentDrawer || _showingLog))
            {
                if (!_pinnedPanels.Contains("content")) _contentDrawer = false;
                if (!_pinnedPanels.Contains("log")) _showingLog = false;
                LayoutLevel();
                _levelView.Focus();
                args.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        foreach (var action in new[] { "back", "outliner", "inspector", "content", "log", "transform", "components",
            "world", "select", "move", "rotate", "scale", "pan", "frame", "projection", "run", "engine" })
        {
            var button = new Button();
            Mount("level-" + action, button);
            button.Click += async (_, _) =>
            {
                if (!LevelInteractive) return;
                _toolMenu = "";
                switch (action)
                {
                    case "back":
                        if (_ue6Launch != null || _ue6Bridge != null)
                        {
                            _canonicalNotice = "Close the running Unreal editor session before switching projects.";
                            PresentLevel();
                            return;
                        }
                        await ActAsync("projects");
                        return;
                    case "outliner": ToggleLevelPanel("tree"); break;
                    case "inspector": _details = !_details; break;
                    case "content": ToggleLevelPanel("content"); break;
                    case "log": ToggleLevelPanel("log"); break;
                    case "transform": _levelInspector = "Transform"; break;
                    case "components": _levelInspector = "Components"; break;
                    case "world": _levelInspector = "World"; break;
                    case "projection": _levelView.Orthographic = !_levelView.Orthographic; break;
                    case "frame": _levelView.FitToScene(_levelView.SelectedPath != null); _levelView.Focus(); break;
                    case "run":
                    case "engine":
                        _playingFromLevel = action == "run";
                        try
                        {
                            await OpenUe6EditorSessionAsync();
                            if (_playingFromLevel && HasLiveUe6Session && _ue6EditorOpen && !_ue6Playing)
                                await RunUe6PlayAsync("play");
                        }
                        finally { _playingFromLevel = false; }
                        return;
                    default: SetLevelTool(action); return;
                }
                LayoutLevel();
            };
        }
    }

    private bool LevelInteractive => ShowNativeGame && _initialized && !_retiring && !_disposed && !_busy &&
        !_loadingProject && !_ue6EditorOpen && !_showNewProject && !_creationGalleryOpen && !_componentDirectoryOpen;

    private void SetLevelTool(string tool)
    {
        _levelTool = tool;
        _levelView.Tool = tool switch
        {
            "move" => GamesSceneTool.Move, "rotate" => GamesSceneTool.Rotate,
            "scale" => GamesSceneTool.Scale, "pan" => GamesSceneTool.Pan, _ => GamesSceneTool.Select
        };
        LayoutLevel();
        _levelView.Focus();
    }

    private void LayoutLevel()
    {
        var width = Bounds.Width > 0 ? Bounds.Width : 1400;
        var height = Bounds.Height > 0 ? Bounds.Height : 880;
        var narrow = width < 1050;
        var showOutliner = _outliner && (!narrow || !_details);
        _bindings.Set("Games.LevelColumns", $"{(showOutliner ? "224" : "0")} 1fr {(_details ? (width < 900 ? "284" : "328") : "0")}");
        _bindings.Set("Games.OutlinerVisible", _outliner);
        _bindings.Set("Games.DetailsVisible", _details);
        _bindings.Set("Games.LevelDrawer", _contentDrawer);
        _bindings.Set("Games.LevelLog", _showingLog);
        _bindings.Set("Games.LevelRows", "Auto 1fr " + (_contentDrawer || _showingLog ?
            Math.Clamp((int)(height * .33), 126, 250).ToString(System.Globalization.CultureInfo.InvariantCulture) : "0") + " Auto");
        foreach (var name in new[] { "Transform", "Components", "World" })
            _bindings.Set("Games.Detail" + name, name == _levelInspector);
        foreach (var name in new[] { "select", "move", "rotate", "scale", "pan" })
            _bindings.Set("Games.LevelTool." + name, name == _levelTool);
        _bindings.Set("Games.Projection3d", _canonicalPreviewScene?.Dimension == "3d");
        _bindings.Set("Games.Projection", _levelView.Orthographic ? "Orthographic" : "Perspective");
        _bindings.Set("Games.LevelWide", !narrow);
        LayoutFloating();
    }

    private void PresentLevel()
    {
        if (ShowNativeGame)
        {
            var installed = _engineCatalog.Get(GameEngineKind.Unreal).CanAuthorProjects;
            _bindings.Set("Games.HasEditor", installed);
            _bindings.Set("Games.NoEditor", !installed);
            _bindings.Set("Games.CanUndoLevel", _previousChanges.Count > 0 && !_busy);
            _bindings.Set("Games.CanRedoLevel", _futureChanges.Count > 0 && !_busy);
            RefreshHierarchy();
            _bindings.Set("Games.LevelEngine", HasLiveUe6Session ? "Resume UE6" : installed ? "UE6 Editor" : "Get editor");
            _bindings.Set("Games.SelectedEntity", _canonicalSelectedEntity?.Name ?? "Select an entity");
            _bindings.Set("Games.CanInspect", _canonicalSelectedEntity != null);
            _bindings.Set("Games.LevelStatus", string.IsNullOrWhiteSpace(_canonicalNotice)
                ? "Saved locally" : _canonicalNotice);
            _bindings.Set("Games.LevelAssets", _canonicalProject == null ? "" :
                string.Join("\n", _canonicalProject.Scenes.Select(scene => "Scene    " + scene.Path)
                    .Concat(_canonicalProject.Assets.Select(asset => asset.Kind + "    " + asset.Path))));
            if (!string.IsNullOrWhiteSpace(_canonicalNotice) && _operationLog.LastOrDefault() != _canonicalNotice)
            {
                _operationLog.Enqueue(_canonicalNotice);
                while (_operationLog.Count > 50) _operationLog.Dequeue();
            }
            _bindings.Set("Games.LevelMessages", _operationLog.Count == 0 ? "No recent operations." :
                string.Join("\n\n", _operationLog.Reverse()));
            _levelView.SelectedPath = _hasPicked ? _canonicalSelectedEntity?.EntityId : null;
            _levelView.IsEnabled = !_busy;
            LayoutLevel();
        }
    }

    private void BindSceneViewport(GamesCanonicalScene? scene)
    {
        if (scene == null) { _levelView.Nodes = []; _viewedLevel = null; return; }
        var flat = scene.Dimension == "2d";
        var level = _canonicalProjectRoot + "/" + _canonicalSelectedSceneId;
        var changed = _viewedLevel != level;
        _viewedLevel = level;
        var byId = scene.Entities.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var worlds = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        static Vector3 Vector(double[] v) => new((float)v[0], (float)v[1], (float)v[2]);
        static Matrix4x4 Local(GamesCanonicalTransform t)
        {
            var r = Vector(t.Rotation) * (MathF.PI / 180);
            return Matrix4x4.CreateScale(Vector(t.Scale)) * Matrix4x4.CreateRotationZ(r.Z) *
                Matrix4x4.CreateRotationX(r.X) * Matrix4x4.CreateRotationY(r.Y) * Matrix4x4.CreateTranslation(Vector(t.Position));
        }
        // Follow the actual parent links without recursive traversal of user input.
        foreach (var node in scene.Entities)
        {
            var trail = new Stack<GamesCanonicalEntity>();
            var current = node;
            while (!worlds.ContainsKey(current.Id))
            {
                if (trail.Count >= byId.Count) throw new InvalidDataException("The scene contains a parent loop.");
                trail.Push(current);
                if (current.Parent == null || !byId.TryGetValue(current.Parent, out var parent)) break;
                current = parent;
            }
            while (trail.TryPop(out var entry))
                worlds[entry.Id] = Local(entry.Transform) *
                    (entry.Parent == null ? Matrix4x4.Identity : worlds.GetValueOrDefault(entry.Parent, Matrix4x4.Identity));
        }
        _levelView.ViewKind = flat ? GamesSceneViewKind.Top2D : GamesSceneViewKind.Perspective3D;
        static GamesPrimitiveKind Shape(GamesCanonicalEntity e) =>
            e.Metadata?.TryGetValue("9to1.blockout", out var kind) == true && kind.ValueKind == System.Text.Json.JsonValueKind.String
                ? kind.GetString() switch { "plane" => GamesPrimitiveKind.Plane, "box" => GamesPrimitiveKind.Box, _ => GamesPrimitiveKind.Marker }
                : GamesPrimitiveKind.Marker;
        _levelView.Nodes = scene.Entities.Select(e => new GamesViewportNode(e.Id, e.Name,
            e.Components.FirstOrDefault()?.Name ?? "Entity", Vector(e.Transform.Position),
            Vector(e.Transform.Rotation), Vector(e.Transform.Scale), worlds[e.Id],
            e.Parent == null ? Matrix4x4.Identity : worlds.GetValueOrDefault(e.Parent, Matrix4x4.Identity),
            Primitive: Shape(e), MeshSize: Shape(e) == GamesPrimitiveKind.Plane ? new Vector3(12, .1f, 12) :
                flat ? new Vector3(52, 52, 1) : Vector3.One, Is2D: flat)).ToArray();
        if (changed) _levelView.ResetCamera();
    }
}
