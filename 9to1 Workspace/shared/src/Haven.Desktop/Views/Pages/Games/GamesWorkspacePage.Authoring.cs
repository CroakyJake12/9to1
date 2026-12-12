using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.HavenUI.Components;
using Haven.Desktop.Services;
using Haven.Infrastructure.Games;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private sealed record SceneChoice(string RelativePath)
    { public override string ToString() => RelativePath; }
    private static string SceneGraphType(string? type) => type switch
    {
        "Node3D" => "Entity (3D)", "Node2D" => "Entity (2D)", "CharacterBody3D" or "CharacterBody2D" => "Character",
        "MeshInstance3D" => "Mesh Component", "Camera3D" or "Camera2D" => "Camera Component",
        "StaticBody3D" or "StaticBody2D" => "Static Entity", "RigidBody3D" or "RigidBody2D" => "Physics Entity",
        "CollisionShape3D" or "CollisionShape2D" => "Collision Component", "Area3D" or "Area2D" => "Trigger Volume",
        "DirectionalLight3D" => "Directional Light", "OmniLight3D" => "Point Light", "SpotLight3D" => "Spot Light",
        "Marker3D" or "Marker2D" => "Marker", "SpringArm3D" => "Spring Arm Component",
        "Sprite2D" => "Sprite Component", "AudioStreamPlayer3D" or "AudioStreamPlayer2D" => "Audio Component",
        // UI types are presented by their CUI element contract, never by the
        // internal engine storage type underneath them.
        "AnimationPlayer" => "Animation Component", "Control" => "Canvas", "TextureRect" => "Image",
        "Label" => "Text", "Button" => "Button", "Panel" => "Panel", "TextEdit" => "Text input",
        // Engine container node types are internal storage only; the authored
        // contract the user sees is the CUI Stack. Existing scene data keeps
        // its engine type untouched underneath this label.
        var container when container is not null && container.EndsWith("Container", StringComparison.Ordinal) => "Stack",
        null => "Scene instance", _ => "Entity"
    };
    private sealed record AuthoringNodeChoice(GodotSceneDocumentNode Node, int Depth, bool HasChildren, bool Collapsed)
    {
        public override string ToString() => new string(' ', Math.Min(12, Depth) * 2) +
            (HasChildren ? Collapsed ? "▸ " : "▾ " : "  ") + Node.Name + " · " + SceneGraphType(Node.Type);
    }
    /// <summary>Two hierarchy presentations show the same row when they carry the
    /// same parsed node and disclosure state. Reusing the realized list then does
    /// not reset a list that a context menu or the add dialog is still using.</summary>
    private sealed class AuthoringRowComparer : IEqualityComparer<AuthoringNodeChoice>
    {
        internal static readonly AuthoringRowComparer Instance = new();
        public bool Equals(AuthoringNodeChoice? left, AuthoringNodeChoice? right) =>
            left is not null && right is not null && ReferenceEquals(left.Node, right.Node)
            && left.Depth == right.Depth && left.HasChildren == right.HasChildren
            && left.Collapsed == right.Collapsed;
        public int GetHashCode(AuthoringNodeChoice row) =>
            HashCode.Combine(row.Node, row.Depth, row.HasChildren, row.Collapsed);
    }
    private readonly HashSet<string> _collapsedSceneNodes = new(StringComparer.Ordinal);
    private string? _sceneGraphIdentity;
    private sealed record PropertyChoice(GodotSceneDocumentProperty Property)
    { public override string ToString() => Property.Name; }
    private sealed record AssetTile(string RelativePath, string Name, string Kind, string Folder, IImage? Preview, string Detail)
    { public override string ToString() => Name; }
    private sealed record AssetDrag(AssetTile Tile, string ProjectRoot, string SceneRelativePath, string SourceSha, long Revision, IPointer Pointer, Point Start, Control Host);
    private sealed record AssetDrop(AssetTile Tile, string ProjectRoot, string SourceSha, long Revision, Point? ViewportPoint = null, System.Numerics.Vector3? WorldPosition = null);
    private readonly List<AssetTile> _assetTiles = [];
    private readonly List<Bitmap> _assetTileBitmaps = [];
    private AssetDrag? _assetDrag;
    private AssetDrop? _pendingAssetDrop;
    private readonly List<string> _undo = [];
    private readonly List<string> _redo = [];
    private string _liveEditKey = "";
    private DateTime _liveEditAt = DateTime.MinValue;
    private bool _applyingInspector;
    internal bool IsComponentDialogOpen => _showComponentDialog;
    private bool _showComponentDialog;
    private bool _showAssetDrawer = true;
    // 150 (was 190): with the scene toolbar, status bar and shell chrome the
    // 190px default drawer pushed the status row below the window bottom
    // on a 900px-tall surface, clipping tile labels and status text. The
    // drawer container also caps at this via MaxHeight (see GamesWorkspace.cui)
    // so it self-sizes to its content instead of forcing the full height.
    private double _hierarchyWidth = 248, _inspectorWidth = 320, _assetDrawerHeight = 150;
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private bool _showOutliner = true, _showDetails = true;
    private bool _detailsExplicit, _treeExplicit;
    // Starting or stopping Play should not reopen docked editor panes on a live viewport.
    private bool UseViewportFirst => HasNativeAuthoringPlatform && (WantsEngineAuthoring || IsPreview || _enginePreview);
    private bool ShowEditorTree => _showOutliner && !_maximisedViewport
        && (_treePinned || _treeExplicit || !UseViewportFirst);
    // The real editor starts viewport-first. Keep the standalone fallback's familiar
    // pane layout but let a deliberate Properties click always override the default.
    private bool ShowEditorDetails => _showDetails && !_maximisedViewport
        && (_detailsExplicit || !UseViewportFirst);
    private bool _maximisedViewport;
    private bool _treePinned, _treeFloating, _treeFloatTransient;
    private bool _restartAfterEngine;
    private string _treeSide = "left";
    private GamesSceneTreePopup? _sceneTreePopup;
    private bool _preMaximiseOutliner = true, _preMaximiseDetails = true, _preMaximiseDrawer = true;
    private string _activeView = "projects";
    private bool _showProjects
    {
        get => _activeView == "projects";
        set { if (value) SetWorkspaceView("projects"); else if (_activeView == "projects") ShowSceneDestination(); }
    }
    private readonly GamesSceneViewport _sceneViewport = new();
    private readonly Border _sceneViewportHost = new();
    private readonly GodotEmbeddedGameHost _embeddedHost = new();
    private readonly Border _embeddedHostBorder = new();
    private bool _enginePreview;
    private CancellationTokenSource? _ownedRunCancellation;
    private string? _inspectorIdentity;
    private (string Root, string Scene, string Node)? _scriptAttachmentTarget;
    private string? _levelLightingIdentity;
    private string? _scenePickerSourceKey;
    private GamesHudEditBaseline? _hudBaseline;
    private readonly Dictionary<string, string> _componentTypesByView = new(StringComparer.Ordinal);
    private GodotSceneDocument? _sceneDocument;
    private string? _selectedSceneNode;
    // An explicit empty-space click clears the selection (Games V3.1 §5/§7):
    // the inspector closes and the entity toolbar hides instead of the root
    // being resurrected by the normal open-scene default below. The flag is
    // scoped to the scene it was cleared in and resets on scene change.
    private bool _selectionCleared;
    private string? _selectionClearedScene;
    private bool SelectionClearedForCurrentScene => _selectionCleared && _sceneDocument is not null
        && _selectionClearedScene == _sceneDocument!.ProjectRoot + "\0" + _sceneDocument.SceneRelativePath;
    private void ClearSceneSelection()
    {
        _selectionCleared = true;
        _selectionClearedScene = _sceneDocument is null ? null
            : _sceneDocument.ProjectRoot + "\0" + _sceneDocument.SceneRelativePath;
        _showDetails = false; _detailsExplicit = false;
    }
    private bool _presentingAuthoring;
    private GamesSceneViewKind _lastSceneView = GamesSceneViewKind.Perspective3D;
    private bool _topProjection;
    private GodotSceneDocument? _previewDocument;
    private bool _leavePreviewAfterEngine;
    private string _hudCanvasDescription = "1152 × 648 preview canvas";
    private GamesViewportTransformEventArgs? _pendingViewportTransform;
    private string? _pendingViewportSource;
    private bool IsAuthoring => _activeView is "3d" or "2d" or "ui" or "preview" or "development";
    private bool IsPreview => _activeView == "preview";
    private GamesSceneViewKind EffectiveSceneView => IsPreview ? _sceneViewport.ViewKind
        : _activeView == "ui" ? GamesSceneViewKind.Hud
        : _activeView == "2d" || (_activeView == "3d" && _topProjection) ? GamesSceneViewKind.Top2D
        : _activeView == "development" ? _sceneViewport.ViewKind : GamesSceneViewKind.Perspective3D;
    private bool IsSceneSource => _sceneDocument is not null && _source?.RelativePath == _sceneDocument.SceneRelativePath;
    private NumericUpDown Number(string key) => (NumericUpDown)_controls[key];
    private static readonly string[] AuthoringActions =
    ["save-scene", "scene-source", "play-scene", "stop-preview", "open-scene", "fit-scene", "inspect-asset", "set-main-level",
     "tool-select", "tool-pan", "tool-move", "tool-rotate", "tool-scale", "tool-resize", "preview-toggle", "preview-restart",
     "focus-game", "zoom-in", "zoom-out", "toggle-branch", "apply-transform", "apply-hud",
     "apply-property", "entity-source", "apply-viewport", "run-engine", "add-component", "assign-asset", "attach-script",
     "source-pane", "toggle-outliner", "toggle-details", "selected-properties", "toggle-output", "viewport-maximise",
     "projection-perspective", "projection-orthographic", "apply-level-lighting", "setup-level-runtime", "mark-level", "snap-toggle",
     "entity-properties", "entity-copy", "entity-delete", "entity-overflow", "camera-settings", "camera-close", "strip-folder",
     "camera-attach-apply", "camera-detach", "camera-reset", "update-saved-hud"];

    private string _snapStatus = "";
    private GamesSceneTool _snapShownTool;

    private Control? _entityToolbarControl;
    private int _entityToolbarAttempts;
    private bool _entityToolbarRetryPosted;
    private Control? _contentsStripControl;
    private readonly List<string> _contentsPinned = [];
    private readonly List<string> _contentsRecent = [];

    /// <summary>Games V3.1 §6 contextual entity toolbar: Properties, Copy
    /// (entity-copy service), Delete and overflow (Duplicate/Rename/Open
    /// source), placed below/above/right/left of the selected entity's
    /// projected bounds inside the workspace, following camera moves via
    /// the viewport ViewChanged event. Hidden when no valid position or
    /// no visible selection exists.</summary>
    /// <summary>Every distinct instance of one entity-toolbar action: the
    /// wired control plus any realized visual copy under its authored name.
    /// The bound toolbar container realizes lazily, and setting only the
    /// wired instance left the visible button with stale enablement.</summary>
    private IEnumerable<Control> EntityActionButtons(string controlKey, string authoredName)
    {
        var seen = new HashSet<Control>(ReferenceEqualityComparer.Instance);
        if (_controls.TryGetValue(controlKey, out var wired) && seen.Add(wired)) yield return wired;
        foreach (var realized in this.GetVisualDescendants().OfType<Control>()
            .Where(c => c.Name == authoredName))
            if (seen.Add(realized)) yield return realized;
    }

    private void PresentEntityToolbar()
    {
        var selected = SelectedSceneNode();
        // Action enablement reflects the selection even before the toolbar
        // container realizes or a placement spot is found: an enabled Delete
        // the certified leaf route will refuse is a fake control. The bound
        // toolbar container realizes lazily, so the wired control and the
        // realized visual button can be different instances; set both.
        var readyNow = _initialized && !_busy && !_loadingProject && !_retiring && !IsPreview
            && IsSceneSource && _sceneDocument is not null;
        var editableNow = readyNow && selected?.IsEditable == true;
        var canDeleteLeaf = editableNow && selected is not null
            && _sceneDocument!.CanChangePlainSceneLeaf(selected.NodePath);
        foreach (var deleteNow in EntityActionButtons("entity-delete", "games-entity-delete"))
        {
            CuiPropertyPresentation.Set(deleteNow, "IsEnabled", canDeleteLeaf,
                CuiPropertyLevel.Instance, "Games", order: 2);
            ToolTip.SetTip(deleteNow, canDeleteLeaf ? "Delete entity"
                : "Only a plain leaf entity without children can be deleted here");
        }
        foreach (var copyNow in EntityActionButtons("entity-copy", "games-entity-copy"))
            CuiPropertyPresentation.Set(copyNow, "IsEnabled", readyNow && selected is not null,
                CuiPropertyLevel.Instance, "Games", order: 2);
        foreach (var propertiesNow in EntityActionButtons("entity-properties", "games-entity-properties"))
            CuiPropertyPresentation.Set(propertiesNow, "IsEnabled", selected is not null,
                CuiPropertyLevel.Instance, "Games", order: 2);
        var hasBounds = _sceneViewport.TryGetSelectedBounds(out var bounds);
        // Set the binding before locating the control: an invisible bound
        // container is not realized until shown, so the finder can only
        // succeed after a prior pass has requested visibility.
        var wanted = !IsPreview && selected is not null && hasBounds;
        _bindings.Set("Games.EntityToolbarVisible", wanted);
        if (!wanted) _entityToolbarAttempts = 0;
        _entityToolbarControl ??= this.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == "games-entity-toolbar");
        var toolbar = _entityToolbarControl;
        if (!wanted) return;
        if (toolbar is null)
        {
            // The bound container realizes on the next layout pass after
            // visibility is requested; retry after layout until it is in
            // the tree.
            PostEntityToolbarRetry();
            return;
        }
        // The toolbar's immediate parent is its content-sized layout
        // cell, not the viewport frame; placement must be computed
        // against the frame itself.
        var frame = this.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == "games-scene-viewport-frame")
            ?? toolbar!.Parent as Control;
        if (frame is null || frame.Bounds.Width <= 0 || frame.Bounds.Height <= 0)
        {
            // Keep the container visible so the layout pass can arrange
            // its cell, then retry after layout. Hiding it here detaches
            // the cell before it can ever be arranged, so the toolbar
            // would never appear.
            PostEntityToolbarRetry();
            return;
        }
        _entityToolbarAttempts = 0;
        var origin = _sceneViewport.TranslatePoint(bounds.TopLeft, frame) ?? bounds.TopLeft;
        // Measure without the previous placement margin: DesiredSize
        // includes Margin, so re-presenting with an old margin would
        // inflate the measured size and reject every candidate spot.
        CuiPropertyPresentation.Set(toolbar, "Margin", new Thickness(0),
            CuiPropertyLevel.Instance, "Games entity toolbar", order: 3);
        toolbar.Measure(Size.Infinity);
        var width = Math.Max(toolbar.DesiredSize.Width, 130);
        var height = Math.Max(toolbar.DesiredSize.Height, 36);
        var centerX = origin.X + bounds.Width / 2;
        var centerY = origin.Y + bounds.Height / 2;
        (double X, double Y)[] candidates =
        [
            (centerX - width / 2, origin.Y + bounds.Height + 10),
            (centerX - width / 2, origin.Y - height - 10),
            (origin.X + bounds.Width + 10, centerY - height / 2),
            (origin.X - width - 10, centerY - height / 2)
        ];
        (double X, double Y)? chosen = null;
        foreach (var candidate in candidates)
        {
            if (candidate.X >= 0 && candidate.Y >= 0 && candidate.X + width <= frame.Bounds.Width && candidate.Y + height <= frame.Bounds.Height)
            {
                chosen = candidate;
                break;
            }
        }
        _bindings.Set("Games.EntityToolbarVisible", chosen is not null);
        if (chosen is { } spot)
            CuiPropertyPresentation.Set(toolbar, "Margin", new Thickness(spot.X, spot.Y, 0, 0),
                CuiPropertyLevel.Instance, "Games entity toolbar", order: 3);
    }

    /// <summary>Retry entity-toolbar presentation after the next layout
    /// pass. Coalesced to at most one queued retry, with a bounded chain
    /// so a page that never arranges cannot spin the dispatcher.</summary>
    private void PostEntityToolbarRetry()
    {
        if (_entityToolbarRetryPosted || _entityToolbarAttempts >= 50) return;
        _entityToolbarRetryPosted = true;
        _entityToolbarAttempts++;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _entityToolbarRetryPosted = false;
            PresentEntityToolbar();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void ShowEntityOverflowMenu()
    {
        if (!_controls.TryGetValue("entity-overflow", out var anchor) || anchor is not Control anchorControl) return;
        var selected = SelectedSceneNode();
        var ready = _initialized && !_busy && !_loadingProject && !_retiring && !IsPreview
            && IsSceneSource && _sceneDocument is not null;
        var editable = ready && selected?.IsEditable == true;
        var menu = new ContextMenu();
        var duplicate = new HavenMenuItem { Header = "Duplicate entity", Icon = GamesMenuIcon("duplicate", anchorControl) };
        duplicate.Click += async (_, _) => await ActAsync("duplicate-entity");
        var rename = new HavenMenuItem { Header = "Rename entity\u2026", Icon = GamesMenuIcon("pen", anchorControl), IsVisible = editable };
        rename.Click += async (_, _) => await ActAsync("rename-scene-leaf");
        var source = new HavenMenuItem { Header = "Open script or source", Icon = GamesMenuIcon("code", anchorControl) };
        source.Click += async (_, _) => await ActAsync("entity-source");
        menu.Items.Add(duplicate);
        menu.Items.Add(rename);
        menu.Items.Add(source);
        menu.Open(anchorControl);
    }

    /// <summary>Editor-camera settings (Games V3.1 §10): movement speed,
    /// perspective field of view, attach-to-entity follow and reset.
    /// Speed/FOV persist in Games editor preferences; attaching never
    /// modifies a gameplay camera.</summary>
    private bool _cameraSettingsVisible;
    private string[] _cameraAttachPaths = [];

    /// <summary>Editor-camera settings panel (Games V3.1 \u00a710): movement
    /// speed, perspective field of view, attach-to-entity follow and
    /// reset, presented as an in-page CUI panel under the camera tools
    /// (raw popup TopLevels do not apply CUI control templates).
    /// Speed/FOV persist in Games editor preferences; attaching never
    /// modifies a gameplay camera.</summary>
    private void ToggleCameraSettingsPanel()
    {
        _cameraSettingsVisible = !_cameraSettingsVisible;
        PresentCameraSettingsPanel();
    }

    /// <summary>Close the editor-camera panel (Escape, click-away, or a
    /// pointer press into the live engine viewport). The trigger button
    /// keeps its own toggle behaviour.</summary>
    private void DismissCameraSettingsPanel()
    {
        if (!_cameraSettingsVisible) return;
        _cameraSettingsVisible = false;
        PresentCameraSettingsPanel();
    }

    /// <summary>Refreshes the attach-to-entity choices from the CURRENT
    /// scene document while keeping the panel open (entities added,
    /// renamed, reparented or deleted while it is open must appear/disappear
    /// immediately, with the current attachment preserved as the selection).</summary>
    private void RefreshCameraAttachPaths()
    {
        var paths = _sceneDocument is null
            ? []
            : _sceneDocument.Nodes.Select(node => node.NodePath).Distinct(StringComparer.Ordinal).ToArray();
        if (_controls.TryGetValue("camera-attach", out var attachControl) && attachControl is ComboBox attachBox)
        {
            var selectedPath = attachBox.SelectedIndex >= 0 && attachBox.SelectedIndex < _cameraAttachPaths.Length
                ? _cameraAttachPaths[attachBox.SelectedIndex]
                : _sceneViewport.FollowNodePath;
            if (!paths.SequenceEqual(_cameraAttachPaths))
            {
                _cameraAttachPaths = paths;
                attachBox.ItemsSource = paths.Select(path =>
                {
                    var node = _sceneDocument!.Nodes.First(candidate => candidate.NodePath == path);
                    return $"{node.Name} ({path})";
                }).ToArray();
            }
            var index = selectedPath is null ? -1 : Array.IndexOf(paths, selectedPath);
            if (attachBox.SelectedIndex != index) attachBox.SelectedIndex = index;
        }
        else _cameraAttachPaths = paths;
    }

    private void PresentCameraSettingsPanel()
    {
        _bindings.Set("Games.CameraSettingsVisible", _cameraSettingsVisible);
        if (!_cameraSettingsVisible) return;
        if (_controls.TryGetValue("camera-speed", out var speedControl) && speedControl is Slider speed)
        {
            speed.Value = _sceneViewport.CameraSpeed;
            _bindings.Set("Games.CameraSpeedLabel", $"Movement speed {speed.Value:0.0}");
        }
        var perspective = _sceneViewport.ViewKind == GamesSceneViewKind.Perspective3D;
        _bindings.Set("Games.CameraFovVisible", perspective);
        if (_controls.TryGetValue("camera-fov", out var fovControl) && fovControl is Slider fov)
        {
            CuiPropertyPresentation.Set(fov, "IsVisible", perspective,
                CuiPropertyLevel.Instance, "Games camera settings", order: 3);
            fov.Value = _sceneViewport.FieldOfViewDegrees;
            _bindings.Set("Games.CameraFovLabel", $"Field of view {fov.Value:0}\u00b0");
        }
        RefreshCameraAttachPaths();
        if (_controls.TryGetValue("camera-detach", out var detach))
            CuiPropertyPresentation.Set(detach, "IsVisible", _sceneViewport.FollowNodePath is not null,
                CuiPropertyLevel.Instance, "Games camera settings", order: 3);
    }

    /// <summary>Records an asset as most-recently used (Games V3.1 §9
    /// contents strip recency). Persisted with explicit pins.</summary>
    private void RecordRecentAsset(string relativePath)
    {
        _contentsRecent.RemoveAll(path => StringComparer.OrdinalIgnoreCase.Equals(path, relativePath));
        _contentsRecent.Insert(0, relativePath);
        if (_contentsRecent.Count > 20) _contentsRecent.RemoveRange(20, _contentsRecent.Count - 20);
        PersistLayoutPreference();
        PresentContentsStrip();
    }

    private async Task PlaceStripSlotAsync(int slot)
    {
        if (!_controls.TryGetValue($"strip-slot-{slot}", out var control) || control.DataContext is not AssetTile tile) return;
        if (_busy || _loadingProject || _retiring || _project is null || _sceneDocument is null || IsPreview || !IsSceneSource) return;
        if (!IsPlaceableAsset(tile.RelativePath)) { Label("status", tile.Name + " cannot be placed as a scene object."); return; }
        _pendingAssetDrop = new(tile, _project.Root, _sceneDocument.SourceSha256, _sourceRevision);
        await ActAsync("place-asset");
        RecordRecentAsset(tile.RelativePath);
    }

    private void ShowStripSlotMenu(int slot, Control anchor)
    {
        if (!_controls.TryGetValue($"strip-slot-{slot}", out var control) || control.DataContext is not AssetTile tile) return;
        var pinned = _contentsPinned.Contains(tile.RelativePath, StringComparer.OrdinalIgnoreCase);
        var menu = new ContextMenu();
        var toggle = new HavenMenuItem { Header = pinned ? "Unpin asset" : "Pin asset" };
        toggle.Click += (_, _) =>
        {
            if (pinned) _contentsPinned.RemoveAll(path => StringComparer.OrdinalIgnoreCase.Equals(path, tile.RelativePath));
            else _contentsPinned.Add(tile.RelativePath);
            PersistLayoutPreference();
            PresentContentsStrip();
        };
        menu.Items.Add(toggle);
        menu.Open(anchor);
    }

    /// <summary>Games V3.1 §9 contents strip: folder toggle plus three
    /// asset-shortcut slots. Explicit pins keep their slots; remaining
    /// slots fill with distinct recent assets. Missing pinned assets are
    /// dropped and reported; empty slots stay empty.</summary>
    private void PresentContentsStrip()
    {
        _bindings.Set("Games.ContentsStripVisible", IsAuthoring && !IsPreview);
        _contentsStripControl ??= this.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == "games-contents-strip");
        if (_contentsStripControl is not null && _contentsStripControl.Tag as string != "wired")
        {
            _contentsStripControl.Tag = "wired";
            _contentsStripControl.AddHandler(PointerPressedEvent, (_, args) => BeginAssetDrag(args), Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _contentsStripControl.AddHandler(PointerReleasedEvent, (_, args) => EndAssetDrag(args), Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _contentsStripControl.PointerCaptureLost += (_, _) => CancelAssetDrag();
        }
        var lookup = _assetTiles.ToDictionary(tile => tile.RelativePath, StringComparer.OrdinalIgnoreCase);
        var missingPinned = _contentsPinned.Where(path => !lookup.ContainsKey(path)).ToArray();
        if (missingPinned.Length > 0)
        {
            foreach (var path in missingPinned)
                _contentsPinned.RemoveAll(existing => StringComparer.OrdinalIgnoreCase.Equals(existing, path));
            Label("status", "Pinned asset no longer exists: " + missingPinned[0] + ". Its shortcut was removed.");
            PersistLayoutPreference();
        }
        var ordered = _contentsPinned
            .Concat(_contentsRecent.Where(path => !_contentsPinned.Contains(path, StringComparer.OrdinalIgnoreCase)))
            .Where(lookup.ContainsKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToArray();
        for (var slot = 0; slot < 3; slot++)
        {
            if (!_controls.TryGetValue($"strip-slot-{slot}", out var control) || control is not Button button) continue;
            if (slot < ordered.Length && lookup.TryGetValue(ordered[slot], out var tile))
            {
                var pinned = _contentsPinned.Contains(tile.RelativePath, StringComparer.OrdinalIgnoreCase);
                button.DataContext = tile;
                // A bare string clips mid-word in the 52px slot ("DoorEn…"
                // with no ellipsis). Trim with an ellipsis instead; the full
                // path already rides on the tooltip below.
                var label = tile.Name + (pinned ? " ★" : "");
                if (button.Content is TextBlock slotLabel) slotLabel.Text = label;
                else button.Content = new TextBlock
                {
                    Text = label, TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                };
                button.IsEnabled = IsPlaceableAsset(tile.RelativePath);
                ToolTip.SetTip(button, tile.RelativePath);
                AutomationProperties.SetName(button, (pinned ? "Pinned asset " : "Recent asset ") + tile.Name);
            }
            else
            {
                button.DataContext = null;
                button.Content = (slot + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                button.IsEnabled = false;
                ToolTip.SetTip(button, null);
                AutomationProperties.SetName(button, $"Empty asset shortcut {slot + 1}");
            }
        }
    }

    private void CommitSnapIncrement()
    {
        if (_controls.TryGetValue("snap-increment", out var field) && field is TextBox text)
        {
            var snap = _sceneViewport.SnapSettings;
            var tool = _sceneViewport.Tool;
            var parsed = double.TryParse(text.Text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var value);
            var accepted = parsed && tool switch
            {
                GamesSceneTool.Move => snap.TrySetMoveIncrement(value),
                GamesSceneTool.Rotate => snap.TrySetRotateIncrement(value),
                GamesSceneTool.Scale => snap.TrySetScaleIncrement(value),
                _ => false
            };
            _snapStatus = accepted ? "" :
                $"Enter a positive finite number for the {tool.ToString().ToLowerInvariant()} increment.";
            if (!accepted)
            {
                // Rejection retains the last valid value visibly, not only in
                // the stored configuration (Games V3.1 §4).
                var retained = tool switch
                {
                    GamesSceneTool.Move => snap.MoveIncrement,
                    GamesSceneTool.Rotate => snap.RotateIncrement,
                    GamesSceneTool.Scale => snap.ScaleIncrement,
                    _ => double.NaN
                };
                if (double.IsFinite(retained))
                    text.Text = retained.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            }
            if (accepted) PersistLayoutPreference();
            Label("snap-status", _snapStatus);
        PresentEntityToolbar();
        PresentContentsStrip();
        }
    }

    private void MountAuthoringControls()
    {
        foreach (var key in "scene-heading scene-state level-badge level-class hierarchy-title viewport-mode viewport-space viewport-footer scene-support entity-name entity-type entity-role preview-info hud-layout-notice level-runtime-state attachment-script-note attachment-current-script saved-hud-state".Split(' ')) Mount(key, new TextBlock());
        foreach (var key in "hud-text component-value component-name component-query".Split(' ')) Mount(key, new TextBox());
        foreach (var key in "scene-picker hud-anchor component-property component-category level-lighting attachment-script move-space".Split(' ')) Mount(key, new ComboBox());
        Mount("component-type", new ListBox());
        Mount("authoring-nodes", CreateSceneHierarchyList());
        AttachHierarchyContextMenu(Select("authoring-nodes"));
        Mount("scene-assets", new ListBox());
        // The game editor is a dense desktop surface. Its hierarchy and Contents
        // rows use the compact list role; other apps keep the shared rhythm.
        // The override sits on each list, the nearest resource scope an item
        // reads, so it survives later theme publication.
        foreach (var key in "authoring-nodes files contents-list contents-folders asset-tiles asset-folders scene-assets component-type".Split(' '))
            if (_controls.TryGetValue(key, out var list)) CompactList(list);
        foreach (var key in "position-x position-y position-z rotation-x rotation-y rotation-z scale-x scale-y scale-z hud-x hud-y hud-width hud-height".Split(' '))
        {
            var number = new NumericUpDown
            {
                Minimum = -1_000_000_000, Maximum = 1_000_000_000, Increment = .1m,
                FormatString = "0.###", ShowButtonSpinner = false,
                // The authored CUI field applies its own compact metrics after mounting;
                // keep the replacement consistent so binding does not fight that layout.
                Width = 64, MinWidth = 64, MaxWidth = 64,
                Height = 26, MinHeight = 26, MaxHeight = 26,
                FontSize = 12, Padding = new Avalonia.Thickness(6, 0)
            };
            Mount(key, number);
            // Live draft application: typing or stepping a transform field updates the
            // scene draft after a short pause, coalesced into one undo entry per field.
            number.ValueChanged += (_, _) => QueueLiveEdit("transform:" + key);
        }
        Number("hud-width").Minimum = 0;
        Number("hud-height").Minimum = 0;
        foreach (var key in AuthoringActions.Where(x => x != "apply-viewport"))
        {
            var button = new Button();
            var authoredId = key switch
            {
                "toggle-outliner" => "games-outliner-toggle",
                "toggle-details" => "games-details-toggle",
                _ => null
            };
            // These authored buttons predate their dispatch keys. Bind the visible controls
            // without changing their accessibility and focus identities.
            if (authoredId is not null)
            {
                _controls[key] = button;
                _loader.BindAuthoredControl(authoredId, _ => button);
            }
            else Mount(key, button);
            button.Click += async (_, _) => await ActAsync(key);
        }
        Mount("hierarchy-resize", new GamesPanelSplitter(Avalonia.Layout.Orientation.Horizontal, invert: false)
        { Minimum = 170, Maximum = 460, Value = _hierarchyWidth });
        // The floating Scene Tree keeps the authored hierarchy host's own list, search and
        // add controls. Its own header supplies the drag affordance and the pin that keeps
        // the panel open over the live engine surface.
        Mount("scene-tree-pin", new Button());
        Mount("scene-tree-drag", new Button());
        Mount("snap-increment", new TextBox());
        Mount("snap-unit", new TextBlock());
        Mount("snap-status", new TextBlock());
        var cameraSpeed = new Slider
        {
            Minimum = 0.1, Maximum = 5, TickFrequency = 0.1, SmallChange = 0.1, LargeChange = 0.5,
            Width = 220, Value = _sceneViewport.CameraSpeed
        };
        AutomationProperties.SetName(cameraSpeed, "Editor camera movement speed");
        Mount("camera-speed", cameraSpeed);
        cameraSpeed.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            _sceneViewport.CameraSpeed = cameraSpeed.Value;
            _bindings.Set("Games.CameraSpeedLabel", $"Movement speed {cameraSpeed.Value:0.0}");
            PersistLayoutPreference();
        };
        var cameraFov = new Slider
        {
            Minimum = 10, Maximum = 120, TickFrequency = 1, SmallChange = 1, LargeChange = 5,
            Width = 220, Value = _sceneViewport.FieldOfViewDegrees
        };
        AutomationProperties.SetName(cameraFov, "Editor camera field of view");
        Mount("camera-fov", cameraFov);
        cameraFov.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            _sceneViewport.FieldOfViewDegrees = cameraFov.Value;
            _bindings.Set("Games.CameraFovLabel", $"Field of view {cameraFov.Value:0}\u00b0");
            PersistLayoutPreference();
        };
        var cameraAttach = new ComboBox { Width = 220 };
        AutomationProperties.SetName(cameraAttach, "Entity for editor camera attachment");
        Mount("camera-attach", cameraAttach);
        CuiPropertyPresentation.Set(cameraFov, "IsVisible", false,
            CuiPropertyLevel.Instance, "Games camera settings", order: 3);
        if (_controls.TryGetValue("camera-detach", out var cameraDetach))
            CuiPropertyPresentation.Set(cameraDetach, "IsVisible", false,
                CuiPropertyLevel.Instance, "Games camera settings", order: 3);
        _bindings.Set("Games.CameraSettingsVisible", false);
        _bindings.Set("Games.CameraSpeedLabel", $"Movement speed {cameraSpeed.Value:0.0}");
        _bindings.Set("Games.CameraFovLabel", $"Field of view {cameraFov.Value:0}\u00b0");
        _bindings.Set("Games.CameraFovVisible", false);
        for (var slot = 0; slot < 3; slot++)
        {
            var slotButton = new Button { Width = 52, Height = 44, MinWidth = 52, MinHeight = 44, Padding = new Thickness(4) };
            AutomationProperties.SetName(slotButton, $"Asset shortcut {slot + 1}");
            Mount($"strip-slot-{slot}", slotButton);
            var capturedSlot = slot;
            slotButton.Click += async (_, _) => await PlaceStripSlotAsync(capturedSlot);
            slotButton.PointerPressed += (_, args) =>
            {
                if (!args.GetCurrentPoint(slotButton).Properties.IsRightButtonPressed) return;
                ShowStripSlotMenu(capturedSlot, slotButton);
                args.Handled = true;
            };
        }
        var snapIncrement = (TextBox)_controls["snap-increment"];
        snapIncrement.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitSnapIncrement(); e.Handled = true; }
        };
        snapIncrement.LostFocus += (_, _) => CommitSnapIncrement();
        // A full 3D transform row labels Position/Rotation/Scale beside three
        // 62 px axis fields. A narrower inspector would clip the Z value, so the
        // panel keeps a minimum that still fits the dense editor layout.
        Mount("inspector-resize", new GamesPanelSplitter(Avalonia.Layout.Orientation.Horizontal, invert: true)
        { Minimum = 300, Maximum = 520, Value = _inspectorWidth });
        Mount("asset-drawer-resize", new GamesPanelSplitter(Avalonia.Layout.Orientation.Vertical, invert: true)
        { Minimum = 120, Maximum = 400, Value = _assetDrawerHeight });
        _sceneViewportHost.Child = _sceneViewport;
        Mount("scene-viewport", _sceneViewportHost);
        _embeddedHostBorder.IsVisible = false;
        _embeddedHostBorder.Child = _embeddedHost;
        Mount("play-host", _embeddedHostBorder);
        MountUiAuthoringControls();
        MountCsharpExportControls();
    }

    /// <summary>The editor's own list density, applied at the list scope so an
    /// item reads it before the shared default and keeps it across theme
    /// publication.</summary>
    private static void CompactList(Control list)
    {
        list.Resources["CuiListRowPadding"] = new Thickness(8, 2);
        list.Resources["CuiListRowMinHeight"] = 24d;
    }

    /// <summary>Scene hierarchy rows keep the authored parent/child depth, a
    /// disclosure glyph for a branch, a type icon and a quieter type label.
    /// Indentation comes from a real inset rather than padding inside the text,
    /// so selection, hit-testing and truncated long names stay aligned.</summary>
    private ListBox CreateSceneHierarchyList()
    {
        ListBox? list = null;
        list = new ListBox
        {
            Name = "games-authoring-nodes",
            ItemTemplate = new FuncDataTemplate<AuthoringNodeChoice>((choice, _) =>
            {
                var node = choice?.Node;
                var depth = Math.Clamp(choice?.Depth ?? 0, 0, 10);
                var type = SceneGraphType(node?.Type);
                var icon = new Image
                {
                    Width = 15, Height = 15, Stretch = Stretch.Uniform,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Source = node is null ? null
                        : ResolveGamesAtlasIcon("icon:" + SceneNodeIcon(node.Type), list!)
                };
                var disclosure = new TextBlock
                {
                    Text = choice?.HasChildren == true ? (choice.Collapsed ? "▸" : "▾") : "",
                    Width = 12, FontSize = 10, Opacity = .72,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                };
                var name = new TextBlock
                {
                    FontFamily = EditorInterfaceFont(list), Text = node?.Name ?? "", FontSize = 12, FontWeight = FontWeight.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                };
                var kind = new TextBlock
                {
                    FontFamily = EditorInterfaceFont(list), Text = type, FontSize = 11, Opacity = .62, MaxWidth = 112,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Margin = new Thickness(7, 0, 0, 0)
                };
                var grid = new Grid
                {
                    // Object identity takes precedence over kind at any panel width.
                    // A proportional cap keeps indentation from turning names into ellipses.
                    ColumnDefinitions = new ColumnDefinitions("Auto,Auto,3*,*"),
                    Height = 25,
                    Margin = new Thickness(4 + depth * 11, 0, 4, 0)
                };
                Grid.SetColumn(disclosure, 0);
                Grid.SetColumn(icon, 1);
                Grid.SetColumn(name, 2);
                Grid.SetColumn(kind, 3);
                icon.Margin = new Thickness(4, 0, 0, 0);
                grid.Children.Add(disclosure); grid.Children.Add(icon);
                grid.Children.Add(name); grid.Children.Add(kind);
                AutomationProperties.SetName(grid,
                    (node?.Name ?? "") + (type.Length > 0 ? ", " + type : ""));
                if (node is not null)
                {
                    // This runtime-built row needs the same per-target native popup backing as authored CUI tooltips.
                    ToolTip.SetConfigurePopup(grid, CuiPopupPresentation.RequestTransparency);
                    ToolTip.SetTip(grid, node.Name + " · " + type +
                        (node.NodePath is "." or "" ? "" : "\n" + node.NodePath));
                }
                return grid;
            })
        };
        return list;
    }

    private static string SceneNodeIcon(string? type) => type switch
    {
        "Node3D" or "Node2D" => "layers",
        "CharacterBody3D" or "CharacterBody2D" => "move",
        "RigidBody3D" or "RigidBody2D" => "scale",
        "StaticBody3D" or "StaticBody2D" or "CollisionShape3D" or "CollisionShape2D" => "shield-check",
        "Area3D" or "Area2D" => "target",
        "MeshInstance3D" => "shape",
        "Camera3D" or "Camera2D" => "vision",
        "DirectionalLight3D" or "OmniLight3D" or "SpotLight3D" => "sparkles",
        "Marker3D" or "Marker2D" => "pin",
        "SpringArm3D" => "swap-vertical",
        "Sprite2D" or "TextureRect" => "image",
        "AudioStreamPlayer3D" or "AudioStreamPlayer2D" => "volume",
        "AnimationPlayer" => "play",
        "Label" => "text",
        "Control" or "Button" or "Panel" => "rectangle",
        _ => "file"
    };

    private void InitializeAuthoring()
    {
        var moveSpace = Select("move-space");
        moveSpace.ItemsSource = new[] { "View", "Ground (XZ)", "X axis", "Y axis", "Z axis" };
        moveSpace.SelectedIndex = (int)_sceneViewport.MoveConstraint;
        moveSpace.SelectionChanged += (_, _) =>
        {
            if (moveSpace.SelectedIndex is >= 0 and <= 4)
                _sceneViewport.MoveConstraint = (GamesSceneViewport.MoveSpace)moveSpace.SelectedIndex;
        };
        Select("hud-anchor").ItemsSource = new[] { "Top left", "Top right", "Bottom left", "Bottom right", "Keep authored anchors" };
        InitializeComponentPicker();
        Select("level-lighting").ItemsSource = new[] { "In World", "Lit" };
        Select("level-lighting").SelectedIndex = 0;
        Input("hierarchy-search").TextChanged += (_, _) => { if (!_presentingAuthoring) PresentAuthoringSelection(); };
        // The floating Scene Tree is the SAME authored hierarchy host, presented in a real
        // popup while the embedded engine's raised child owns the viewport area. The pin and
        // the header drag are independent of the docked layout and never hide the engine.
        var treeHost = AuthoredControl("games-scene-tree-panel");
        var treeHeader = AuthoredControl("games-scene-tree-header");
        // The data viewport is hidden when the native engine is active. Anchor to the
        // containing frame that is arranged in both renderer modes.
        var viewportFrame = AuthoredControl("games-scene-viewport-frame");
        if (treeHost is not null && treeHeader is not null && viewportFrame is not null)
            _sceneTreePopup = new GamesSceneTreePopup(treeHost, treeHeader, viewportFrame,
                () => _treePinned, side =>
                {
                    _treeSide = side;
                    _bindings.Set("Games.SceneTreeLauncherColumn", side == "right" ? 2 : 0);
                    _bindings.Set("Games.PropertiesLauncherColumn", side == "right" ? 0 : 2);
                    PersistLayoutPreference();
                },
                toggle: AuthoredControl("games-outliner-toggle"), dismissed: OnSceneTreeDismissed);
        // Every other direct child of the viewport frame is a page overlay
        // drawn over the engine surface (transform tools, panel launchers,
        // history/camera/preview clusters, camera panel, contents strip).
        // The raised native child is shaped away from these bounds so they
        // stay visible and clickable while the engine owns the frame.
        var frameChildren = viewportFrame switch
        {
            CuiContainerControl container => container.AuthoredChildren,
            Panel panel => panel.Children.OfType<Control>(),
            _ => []
        };
        var overlays = frameChildren
            .Where(child => !ReferenceEquals(child, _sceneViewportHost)
                && !ReferenceEquals(child, _embeddedHostBorder)
                && !ReferenceEquals(child, _sceneViewport))
            .ToList();
        _embeddedHost.SetOverlayControls(overlays);
        // Click-away dismissal for the editor-camera panel: a press outside
        // the panel and outside its own trigger closes it (the press still
        // reaches its target). Presses on the live engine surface arrive as
        // proposals instead and dismiss in ReceiveEngineProposal.
        this.AddHandler(InputElement.PointerPressedEvent, (_, args) =>
        {
            if (!_cameraSettingsVisible || args.Source is not Visual source) return;
            // Resolve lazily: the panel starts invisible and unrealized, so
            // a wire-time lookup finds nothing.
            var cameraPanel = AuthoredControl("games-camera-settings-panel");
            if (cameraPanel is not null && (ReferenceEquals(source, cameraPanel) || cameraPanel.IsVisualAncestorOf(source))) return;
            if (_controls.TryGetValue("camera-settings", out var trigger)
                && (ReferenceEquals(source, trigger) || trigger.IsVisualAncestorOf(source))) return;
            DismissCameraSettingsPanel();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ((Button)_controls["scene-tree-pin"]).Click += (_, _) =>
        {
            _treePinned = !_treePinned;
            // Unpinning makes the panel transient; it does not close it
            // (Games V3.1 §8/D04). It stays floating until an outside click,
            // Escape, or the tree-button closes it.
            if (!_treePinned) { _treeFloatTransient = true; _treeExplicit = true; }
            PersistLayoutPreference();
            PresentAuthoring();
        };        var tiles = Select("asset-tiles");
        tiles.DoubleTapped += async (_, _) => await OpenSelectedAssetAsync();
        tiles.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await OpenSelectedAssetAsync(); }
            else if (e.Key == Key.Escape && _assetDrag is not null) { CancelAssetDrag(); e.Handled = true; }
        };
        tiles.AddHandler(PointerPressedEvent, (_, args) => BeginAssetDrag(args), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        tiles.AddHandler(PointerReleasedEvent, (_, args) => EndAssetDrag(args), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Placement preview follows the captured pointer at page level so it
        // tracks across the viewport (and its native engine overlay) too.
        this.AddHandler(PointerMovedEvent, (_, args) => UpdateAssetDragPreview(args), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Losing the capture ends the drag, so the engine surface must get its
        // pointer input region back even when no release reached this page.
        tiles.PointerCaptureLost += (_, _) => CancelAssetDrag();
        ((GamesPanelSplitter)_controls["hierarchy-resize"]).ValueChanged += (_, _) =>
            ResizePane(horizontal: true, ((GamesPanelSplitter)_controls["hierarchy-resize"]).Value);
        ((GamesPanelSplitter)_controls["inspector-resize"]).ValueChanged += (_, _) =>
            ResizePane(horizontal: false, ((GamesPanelSplitter)_controls["inspector-resize"]).Value);
        ((GamesPanelSplitter)_controls["asset-drawer-resize"]).ValueChanged += (_, _) =>
        {
            _assetDrawerHeight = ((GamesPanelSplitter)_controls["asset-drawer-resize"]).Value;
            _bindings.Set("Games.AssetDrawerHeight", EffectiveAssetDrawerHeight);
            PersistLayoutPreference();
        };
        _liveTimer.Tick += (_, _) => FlushLiveEdit();
        _layoutSaveTimer.Tick += async (_, _) => await SaveLayoutPreferenceAsync(_lifetime.Token);
        Input("hud-text").TextChanged += (_, _) => QueueLiveEdit("hud:text");
        Select("hud-anchor").SelectionChanged += (_, _) => QueueLiveEdit("hud:anchor");
        foreach (var key in "hud-x hud-y hud-width hud-height".Split(' '))
            Number(key).ValueChanged += (_, _) => QueueLiveEdit("hud:" + key);
        Select("authoring-nodes").SelectionChanged += async (_, _) =>
        {
            if (_presentingAuthoring || IsPreview) return;
            if (Select("authoring-nodes").SelectedItem is AuthoringNodeChoice selected)
            {
                _selectionCleared = false; _selectionClearedScene = null;
                _selectedSceneNode = selected.Node.NodePath;
                // This is presentation of the hierarchy's selection, not a second gesture.
                _sceneViewport.SelectedPath = _selectedSceneNode;
                PresentAuthoringInspector();
                await RememberSceneSelectionAsync();
                QueueEngineAuthoringUpdate();
            }
        };
        // Keyboard equivalents for the hierarchy context menu, which is
        // otherwise pointer-only: F2 renames and Delete removes the selected
        // plain leaf through the same certified actions the menu dispatches.
        Select("authoring-nodes").KeyDown += async (_, e) =>
        {
            if (e.Key == Key.F2) { e.Handled = true; await ActAsync("rename-scene-leaf"); }
            else if (e.Key == Key.Delete) { e.Handled = true; await ActAsync("delete-scene-leaf"); }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && e.Key == Key.Up)
            { e.Handled = true; await ActAsync("reorder-scene-node-up"); }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && e.Key == Key.Down)
            { e.Handled = true; await ActAsync("reorder-scene-node-down"); }
        };
        Select("component-property").SelectionChanged += (_, _) =>
        {
            if (Select("component-property").SelectedItem is PropertyChoice choice)
                Input("component-value").Text = choice.Property.RawValue;
        };
        Select("scene-assets").SelectionChanged += (_, _) => PresentAssetAssignment();
        Select("attachment-script").SelectionChanged += (_, _) => PresentScriptAttachmentAction();
        _sceneViewport.SelectionChanged += async (_, e) =>
        {
            if (_presentingAuthoring || IsPreview) return;
            _selectedSceneNode = e.NodePath;
            _sceneViewport.SelectedPath = e.NodePath;
            if (e.NodePath is null) ClearSceneSelection();
            else { _selectionCleared = false; _selectionClearedScene = null; }
            // Full present so the Details binding follows a cleared selection
            // (inspector closes) instead of only rebinding its contents.
            PresentAuthoring();
            await RememberSceneSelectionAsync();
            QueueEngineAuthoringUpdate();
        };
        _sceneViewport.ViewChanged += (_, _) => PresentEntityToolbar();
        _sceneViewport.TransformProposed += async (_, e) =>
        {
            if (_busy || _loadingProject || _retiring || IsPreview || !IsSceneSource) return;
            _pendingViewportTransform = e; _pendingViewportSource = _sceneDocument!.SourceText;
            await ActAsync("apply-viewport");
        };
        _embeddedHost.StopRequested += (_, _) =>
        { _ownedRunCancellation?.Cancel(); _runner.Stop(); _authoringCancellation?.Cancel(); _authoringRunner?.Stop(); };
        // While the native game child owns X focus, F5/F6/Escape never reach
        // this page as Avalonia keys; the host's passive X grab forwards them.
        _embeddedHost.EditorKeyRequested += async (_, shortcut) =>
        {
            if (shortcut.Key == Key.M && shortcut.Shift && shortcut.Control)
            { await ActAsync("viewport-maximise"); return; }
            await HandleEditorShortcutAsync(shortcut.Key, shortcut.Shift);
        };
        _runner.StateChanged += OnEngineStateChanged;
        _sceneViewport.HudCanvasSize = new Size(1152, 648);
        PresentAuthoring();
    }

    /// <summary>Leave the read-only game preview and present the editable scene
    /// again, so Stop does not strand the hierarchy in its inert preview state.</summary>
    private void ReturnToAuthoringAfterRun()
    {
        _leavePreviewAfterEngine = false;
        SetWorkspaceView(_lastSceneView == GamesSceneViewKind.Hud ? "ui"
            : _lastSceneView == GamesSceneViewKind.Top2D ? "2d" : "3d");
        PresentAuthoring();
    }

    private void SetWorkspaceView(string view)
    {
        if (_activeView != view)
        {
            CancelUiPaletteDrag(); _pendingUiDrop = null;
            _topProjection = false;
            if (view == "ui" && _sceneViewport.Tool is (GamesSceneTool.Pan or GamesSceneTool.Rotate or GamesSceneTool.Scale))
                _sceneViewport.Tool = GamesSceneTool.Select;
            if (view is "2d" or "3d")
                _engineResizeTool = false;
            if ((_activeView is "2d" or "3d" or "ui") && Select("component-type").SelectedItem is string previous)
                _componentTypesByView[_activeView] = previous;
            if (view is "2d" or "3d" or "ui")
                ResetComponentPicker(view, ComponentDefaultFor(view));
        }
        if (_activeView == "preview" && view != "preview")
        { _previewDocument = null; }
        _activeView = view;
    }

    /// <summary>Dismisses the Create level panel when the owner chooses another
    /// Manage Game destination. Opening the panel is not a destination change, so
    /// a creation route that reveals the Scene viewport keeps the form it is
    /// completing. An automatically shown first-level form was never opened from
    /// a destination and is left alone. Unlike CloseSceneCreation this does not
    /// restore focus into an opener on another page, but it still reports the
    /// dismissal: otherwise the footer kept asking the owner to fill in a form
    /// that was no longer on screen.</summary>
    private void DismissSceneCreationForDestination(string destination)
    {
        if (!_showSceneCreation || _sceneCreationOrigin.Length == 0) return;
        var origin = _sceneCreationOrigin is "2d" or "3d" or "ui" or "preview" ? "scene" : _sceneCreationOrigin;
        if (string.Equals(origin, destination, StringComparison.Ordinal)) return;
        _showSceneCreation = false;
        _pendingFocus = null;
        ForgetContentsDestination();
        Label("status", "Create scene closed. No project file was changed.");
    }

    // The Scene destination is not a viewport kind. Showing the creation form must
    // keep the current 2D/3D/UI viewport option instead of resetting the viewport
    // to perspective while a scene is being created.
    private void ShowSceneDestination() => SetWorkspaceView(
        _lastSceneView == GamesSceneViewKind.Hud ? "ui"
        : _lastSceneView == GamesSceneViewKind.Top2D ? "2d" : "3d");

    private string SceneViewFromDefinition() =>
        _sceneDocument?.Nodes.FirstOrDefault()?.TransformKind switch
        {
            GodotSceneTransformKind.Canvas2D => "2d",
            GodotSceneTransformKind.Spatial3D => "3d",
            GodotSceneTransformKind.Control => "ui",
            _ => _sceneDocument?.Nodes.Any(x => x.TransformKind == GodotSceneTransformKind.Canvas2D) == true
                && !_sceneDocument.Nodes.Any(x => x.TransformKind == GodotSceneTransformKind.Spatial3D) ? "2d" : "3d"
        };

    private async Task ShowSceneViewAsync(string view, CancellationToken token, bool startRenderer = true, Action? validateContext = null)
    {
        var project = Project();
        validateContext?.Invoke();
        await ReadHudCanvasAsync(project.Root, token, validateContext);
        if (!IsSceneSource)
        {
            DemandSaved();
            var remembered = (_preferences.Projects ?? []).FirstOrDefault(x => x.Root == project.Root)?.Scene;
            var scene = _sceneDocument?.SceneRelativePath ?? remembered ?? project.MainScene;
            if (scene is not null) scene = GodotDiagnostics.SafeProjectRelativePath(scene);
            if (scene is null || !scene.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
                || !project.Files.Any(x => x.RelativePath == scene))
                scene = project.Files.FirstOrDefault(x => x.Kind == GodotFileKind.Scene && x.CanEdit && x.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))?.RelativePath;
            if (scene is null)
            {
                // A new game can have no text scene yet. The Scene workspace
                // presents its Create level panel as the editor instead of
                // refusing the destination: a level is never invented on the
                // owner's behalf, and creating one opens its own document tab.
                _showSceneCreation = true;
                SetWorkspaceView(view);
                _lastSceneView = view == "ui" ? GamesSceneViewKind.Hud
                    : view == "2d" ? GamesSceneViewKind.Top2D : GamesSceneViewKind.Perspective3D;
                PresentAuthoring();
                await RememberSceneSelectionAsync();
                validateContext?.Invoke();
                return;
            }
            if (RoutesLevelsToDocuments)
            {
                // In Manage Game a level is its own document tab. A second
                // in-place editor here would hold the same file's exclusive
                // recovery lease twice; route or focus the level instead.
                // The tab stays on Contents when the host owns that tab.
                TryOpenLevelDocument(scene);
                validateContext?.Invoke();
                return;
            }
            await OpenSourceAsync(scene, token);
            validateContext?.Invoke();
        }
        UpdateAuthoringDocument();
        if (view is "auto" or "return")
        {
            var remembered = (_preferences.Projects ?? []).FirstOrDefault(x =>
                x.Root == project.Root && x.Scene == _sceneDocument?.SceneRelativePath);
            // A HUD is an editing surface, not the dimension of the scene.
            // Never inherit a different document's camera or let an old view
            // hide the nodes after the scene definition has changed.
            view = remembered?.View == "ui" ? "ui" : SceneViewFromDefinition();
            _topProjection = false;
        }
        SetWorkspaceView(view);
        _lastSceneView = view == "ui" ? GamesSceneViewKind.Hud : view == "2d" ? GamesSceneViewKind.Top2D : GamesSceneViewKind.Perspective3D;
        if (view == "ui" && !SelectionClearedForCurrentScene && _sceneDocument?.Nodes.FirstOrDefault(x => x.NodePath == _selectedSceneNode)?.Control is null)
            _selectedSceneNode = _sceneDocument?.Nodes.FirstOrDefault(x => x.Control is not null)?.NodePath;
        PresentAuthoring(); _sceneViewport.FitToScene();
        await RememberSceneSelectionAsync();
        validateContext?.Invoke();
        if (startRenderer) await SynchronizeEngineAuthoringSafelyAsync(token);
        validateContext?.Invoke();
    }

    private void UpdateAuthoringDocument()
    {
        if (_project is null || _source is null || !_source.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            _sceneDocument = GodotSceneDocument.Parse(_project.Root, _source.RelativePath, Input("source").Text ?? "");
            _sceneRelative = _source.RelativePath;
            // A remembered node belongs to the scene it was remembered in. Reusing
            // it for a different scene of the same project could select a
            // coincidental same-path node in the wrong document.
            _selectedSceneNode = EnsureSceneSelection()?.NodePath;
        }
        catch (Exception e) when (e is InvalidDataException or System.Text.EncoderFallbackException)
        { _sceneDocument = null; Label("scene-support", e.Message); }
    }

    private void FollowOpenedScene(string relative)
    {
        // A successful source open is explicit navigation, even when it reopens
        // the current scene. Saving or presenting that scene is not navigation.
        if (relative.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)) _scenePickerSourceKey = null;
    }

    private void PresentScenePicker()
    {
        var scenes = _project?.Files.Where(x => x.Kind == GodotFileKind.Scene && x.CanEdit && x.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
            .Select(x => new SceneChoice(x.RelativePath)).ToArray() ?? [];
        var current = _source?.RelativePath is { } sourcePath && sourcePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
            ? sourcePath : _sceneDocument?.SceneRelativePath;
        var key = _project is null ? null : _project.Root + "\0" + current;
        // Preserve a deliberately chosen alternate through busy/ready redraws,
        // saves and refreshes until Open scene reads it. A newly opened scene
        // supersedes that choice; a removed choice falls back to the open scene.
        var wanted = key != _scenePickerSourceKey ? current
            : (Select("scene-picker").SelectedItem as SceneChoice)?.RelativePath ?? current;
        _scenePickerSourceKey = key;
        Select("scene-picker").ItemsSource = scenes;
        Select("scene-picker").SelectedItem = scenes.FirstOrDefault(x => x.RelativePath == wanted)
            ?? scenes.FirstOrDefault(x => x.RelativePath == current) ?? scenes.FirstOrDefault();
    }

    private async Task ActAuthoringAsync(string action, CancellationToken token)
    {
        switch (action)
        {
            case "set-main-level": await SetMainLevelAsync(token); break;
            case "mark-level": MarkLevelDraft(); break;
            case "apply-level-lighting": await ApplyLevelLightingAsync(token); break;
            case "setup-level-runtime": await SetUpLevelRuntimeAsync(token); break;
            case "history-undo": UndoScene(); break;
            case "history-redo": RedoScene(); break;
            case "duplicate-entity": DuplicateSelectedEntity(); break;
            case "hierarchy-add": ShowComponentDialog(); break;
            case "component-dialog-close": CloseComponentDialog(); break;
            case "component-add-ui":
                ShowComponentDialog("Label"); break;
            case "asset-drawer-toggle":
                _showAssetDrawer = !_showAssetDrawer; PersistLayoutPreference(); Present();
                if (_showAssetDrawer) await RefreshAssetTilesAsync(token);
                break;
            case "asset-drawer-close":
                _showAssetDrawer = false; PersistLayoutPreference(); Present(); break;
            case "viewport-maximise":
                if (_maximisedViewport)
                {
                    _maximisedViewport = false;
                    _showOutliner = _preMaximiseOutliner; _showDetails = _preMaximiseDetails;
                    _showAssetDrawer = _preMaximiseDrawer;
                    Label("status", "Restored the editor panels.");
                }
                else
                {
                    _preMaximiseOutliner = _showOutliner; _preMaximiseDetails = _showDetails;
                    _preMaximiseDrawer = _showAssetDrawer;
                    _maximisedViewport = true;
                    _showOutliner = false; _showDetails = false; _showAssetDrawer = false;
                    Label("status", "Viewport maximised. Toggle again to restore the editor panels.");
                }
                // Present rebuilds the authored controls and drops the button's
                // keyboard focus, after which Escape/Ctrl+Shift+M never reach
                // the page. Refocus the toggle through the pending-focus path
                // so the advertised exit shortcuts keep working.
                FocusWhenAvailable("viewport-maximise", () => !_disposed && !_retiring);
                break;
            case "asset-refresh":
                DemandSaved(); await RefreshFilesAsync(token); await RefreshAssetTilesAsync(token); break;
            case "scene-create-close":
                CloseSceneCreation(); await RememberSceneSelectionAsync(); break;
            case "output-close": _showOutput = false; Present(); break;
            case "place-asset": await PlaceAssetAsync(token); break;
            case "open-scene":
                DemandSaved();
                if (Select("scene-picker").SelectedItem is SceneChoice choice)
                {
                    if (TryOpenLevelDocument(choice.RelativePath)) break;
                    await OpenSourceAsync(choice.RelativePath, token);
                    await ShowSceneViewAsync(_activeView == "ui" ? "ui" : "auto", token);
                }
                else Label("status", "Choose a scene from the scene list, then open it.");
                break;
            case "scene-source": SetWorkspaceView("development"); break;
            case "entity-source":
                if (_sceneDocument?.Nodes.FirstOrDefault(x => x.NodePath == _selectedSceneNode)?.ScriptPath is { } script)
                {
                    DemandSaved();
                    // The entity's script is its own code document. Opening it
                    // here would replace the level's scene with the script.
                    if (_navigate is not null && GamesCodeDocumentRoute.IsCodePath(script))
                        await OpenEditableCodeDocumentAsync(script, token);
                    else { await OpenSourceAsync(script, token); SetWorkspaceView("development"); }
                }
                else
                { SetWorkspaceView("development"); if (SelectedSceneNode() is { } node && IsSceneSource) SelectSourceLine(node.Declaration.SourceLine); }
                break;
            case "fit-scene": if (_authoringVisible) FrameEngineAuthoring(); else _sceneViewport.FitToScene(_sceneViewport.SelectedPath is not null); break;
            case "zoom-in": ZoomEngineAuthoring(1.25); break;
            case "zoom-out": ZoomEngineAuthoring(.8); break;
            case "inspect-asset":
                DemandSaved();
                if (Select("scene-assets").SelectedItem is FileChoice asset)
                { await OpenFileAsync(asset.File, token); SetWorkspaceView("development"); }
                break;
            case "assign-asset":
                if (Select("scene-assets").SelectedItem is not FileChoice assignment)
                    throw new InvalidOperationException("Choose an existing project texture or C# gameplay script file.");
                await AssignSceneAssetAsync(assignment.File.RelativePath,
                    () => (Select("scene-assets").SelectedItem as FileChoice)?.File.RelativePath, token);
                break;
            case "attach-script":
                if (Select("attachment-script").SelectedItem is not FileChoice attachmentChoice
                    || !IsProjectCsharpScript(attachmentChoice.File))
                    throw new InvalidOperationException("Choose an existing C# project script first.");
                await AssignSceneAssetAsync(attachmentChoice.File.RelativePath,
                    () => (Select("attachment-script").SelectedItem as FileChoice)?.File.RelativePath, token);
                break;
            case "tool-pan": _engineResizeTool = false; _sceneViewport.Tool = GamesSceneTool.Pan; break;
            case "tool-select": _engineResizeTool = false; _sceneViewport.Tool = GamesSceneTool.Select; break;
            case "tool-move": _engineResizeTool = false; _sceneViewport.Tool = GamesSceneTool.Move; break;
            case "tool-rotate": _engineResizeTool = false; _sceneViewport.Tool = GamesSceneTool.Rotate; break;
            case "tool-scale": _engineResizeTool = false; _sceneViewport.Tool = GamesSceneTool.Scale; break;
            case "tool-resize": _engineResizeTool = true; _sceneViewport.Tool = GamesSceneTool.Select; break;
            case "entity-properties":
                _showDetails = true; _detailsExplicit = true; _maximisedViewport = false; break;
            case "entity-copy":
            {
                // Copy places the declared entity (with its children) on the
                // clipboard; it must not mutate the scene. Duplicate in the
                // overflow menu is the command that creates a second object.
                var selected = SelectedSceneNode()
                    ?? throw new InvalidOperationException("Select an entity before copying it.");
                var text = _sceneDocument!.CopyNodeText(selected.NodePath);
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is null)
                {
                    Label("status", "This host has no clipboard for copying the selected entity.");
                    break;
                }
                await clipboard.SetTextAsync(text);
                Label("status", "Copied entity " + selected.Name + " and its children to the clipboard. The scene was not changed.");
                break;
            }
            case "entity-delete":
                // Entry rewrites this to delete-scene-leaf; apply inline here
                // too so a nested dispatch can never silently no-op on _busy.
                ApplyPlainSceneLeafAction(CapturePlainSceneLeafAction()
                    ?? throw new InvalidOperationException("Select an eligible scene entity first."), null, token);
                break;
            case "entity-overflow":
                ShowEntityOverflowMenu(); break;
            case "update-saved-hud":
            {
                if (!IsSceneSource || IsPreview || _sceneDocument is null || HasDirtySource)
                    throw new InvalidOperationException("Open a saved scene before updating its HUD reference.");
                var declaration = _sceneDocument.ReadCanonicalSavedHud();
                var hudRevision = _sourceRevision; var hudSource = _source; var hudRoot = Project().Root;
                var hudAsset = await _workspace.ReadAsync(hudRoot, declaration.AssetPath, token);
                token.ThrowIfCancellationRequested();
                if (_disposed || _retiring || _sourceRevision != hudRevision || !ReferenceEquals(_source, hudSource)
                    || HasDirtySource || IsPreview)
                    throw new InvalidOperationException("The scene changed while checking the saved HUD. No changes were made.");
                if (string.Equals(hudAsset.Sha256, declaration.AssetSha256, StringComparison.Ordinal))
                {
                    Label("status", "The saved HUD reference is already up to date with " + declaration.AssetPath + ".");
                    break;
                }
                PushUndo(Input("source").Text ?? "");
                Input("source").Text = _sceneDocument.DraftUpdatedPreparedHudSha(hudAsset.Sha256);
                UpdateAuthoringDocument();
                PresentAuthoring(); PresentSource(); Present();
                Label("status", "Updated the saved HUD reference in the scene draft to the current HUD file. Use Save scene before Play.");
                break;
            }
            case "camera-settings":
                ToggleCameraSettingsPanel(); break;
            case "camera-close":
                DismissCameraSettingsPanel(); break;
            case "camera-attach-apply":
                if (_controls.TryGetValue("camera-attach", out var attachControl) && attachControl is ComboBox attachBox
                    && attachBox.SelectedIndex >= 0 && attachBox.SelectedIndex < _cameraAttachPaths.Length)
                {
                    _sceneViewport.FollowNodePath = _cameraAttachPaths[attachBox.SelectedIndex];
                    _sceneViewport.RaiseViewChanged();
                    if (_controls.TryGetValue("camera-detach", out var attachDetach))
                        CuiPropertyPresentation.Set(attachDetach, "IsVisible", true,
                            CuiPropertyLevel.Instance, "Games camera settings", order: 3);
                }
                break;
            case "camera-detach":
                _sceneViewport.FollowNodePath = null;
                _sceneViewport.RaiseViewChanged();
                if (_controls.TryGetValue("camera-detach", out var detachControl))
                    CuiPropertyPresentation.Set(detachControl, "IsVisible", false,
                        CuiPropertyLevel.Instance, "Games camera settings", order: 3);
                break;
            case "camera-reset":
                _sceneViewport.ResetCamera();
                PresentCameraSettingsPanel();
                PersistLayoutPreference();
                break;
            case "strip-folder":
                // Entry rewrites this to asset-drawer-toggle; toggle inline
                // here too so a nested dispatch can never silently no-op.
                _showAssetDrawer = !_showAssetDrawer; PersistLayoutPreference(); Present();
                if (_showAssetDrawer) await RefreshAssetTilesAsync(token);
                break;
            case "snap-toggle":
            {
                var snap = _sceneViewport.SnapSettings;
                switch (_sceneViewport.Tool)
                {
                    case GamesSceneTool.Move: snap.SetMoveEnabled(!snap.MoveEnabled); break;
                    case GamesSceneTool.Rotate: snap.SetRotateEnabled(!snap.RotateEnabled); break;
                    case GamesSceneTool.Scale: snap.SetScaleEnabled(!snap.ScaleEnabled); break;
                    default: throw new InvalidOperationException("Choose Move, Rotate or Scale to change snapping.");
                }
                _snapStatus = "";
                PersistLayoutPreference();
                break;
            }
            case "apply-transform":
                ApplyTransform(NumberVector("position"), NumberVector("rotation"), NumberVector("scale")); break;
            case "apply-viewport":
            {
                var proposal = _pendingViewportTransform; var expected = _pendingViewportSource;
                _pendingViewportTransform = null; _pendingViewportSource = null;
                if (proposal is null || expected != Input("source").Text || proposal.NodePath != _selectedSceneNode)
                    throw new InvalidOperationException("The selected scene changed during the gesture. Its draft was preserved.");
                if (proposal.HudBounds is { } bounds)
                {
                    var selected = DemandEditableSceneNode(); var control = selected.Control
                        ?? throw new InvalidOperationException("This node has no authored HUD layout.");
                    if (!control.IsSupported || !HasSupportedHudAncestors(selected, _sceneDocument!))
                        throw new InvalidOperationException("This layout requires engine resolution before it can be transformed.");
                    var parent = HudParentRect(selected, _sceneDocument!);
                    var before = control.ResolveRect(new((float)parent.Width, (float)parent.Height));
                    if (bounds.Width < control.MinimumSize.X || bounds.Height < control.MinimumSize.Y)
                        throw new InvalidOperationException("The element cannot be smaller than its authored minimum size.");
                    if (bounds.Width != before.Width && bounds.Width > Math.Max(0, parent.Right - Math.Max(parent.X, bounds.X)))
                        throw new InvalidOperationException("The new width must fit the available parent canvas.");
                    if (bounds.Height != before.Height && bounds.Height > Math.Max(0, parent.Bottom - Math.Max(parent.Y, bounds.Y)))
                        throw new InvalidOperationException("The new height must fit the available parent canvas.");
                    EditScene((doc, node) => doc.SetControlOffsets(doc.SourceText, node.Identity,
                        bounds.X - parent.X - control.AnchorLeft * parent.Width,
                        bounds.Y - parent.Y - control.AnchorTop * parent.Height,
                        bounds.Right - parent.X - control.AnchorRight * parent.Width,
                        bounds.Bottom - parent.Y - control.AnchorBottom * parent.Height));
                }
                else ApplyTransform(proposal.Position, proposal.RotationDegrees, proposal.Scale);
                break;
            }
            case "toggle-branch":
                if (SelectedSceneNode() is { } branch && _sceneDocument!.Nodes.Any(node => node.Parent == branch.NodePath))
                { if (!_collapsedSceneNodes.Add(branch.NodePath)) _collapsedSceneNodes.Remove(branch.NodePath); }
                break;
            case "add-component":
            {
                var name = Input("component-name").Text?.Trim() ?? "";
                if (name.Length == 0) throw new InvalidDataException("Enter a name for the new object.");
                var type = Select("component-type").SelectedItem as string ?? throw new InvalidOperationException("Choose a registered node type.");
                var parent = DemandEditableSceneNode();
                var path = parent.NodePath == "." ? name : parent.NodePath + "/" + name;
                EditScene((doc, node) =>
                {
                    var text = doc.AddNode(doc.SourceText, node.Identity, name, type);
                    if (type is "Label" or "Button")
                    {
                        var next = GodotSceneDocument.Parse(doc.ProjectRoot, doc.SceneRelativePath, text);
                        var added = next.GetNode(path);
                        text = next.SetControlOffsets(text, added.Identity, 24, 24, 224, 68);
                        next = GodotSceneDocument.Parse(doc.ProjectRoot, doc.SceneRelativePath, text);
                        text = next.SetControlText(text, added.Identity, type == "Label" ? "New label" : "New button");
                    }
                    return text;
                });
                _selectedSceneNode = path; Input("component-name").Text = "";
                CloseComponentDialog();
                await RememberSceneSelectionAsync();
                break;
            }
            case "apply-hud": ApplyHud(); break;
            case "apply-property":
                if (Select("component-property").SelectedItem is PropertyChoice property)
                    EditScene((doc, node) => doc.EditProperty(doc.SourceText, node.Identity, property.Property.Name, Input("component-value").Text ?? ""));
                break;
            case "play": case "play-scene":
                await StartScenePreviewAsync(token); break;
            case "preview-restart": ResetScenePreview(); break;
            case "stop-preview": SetWorkspaceView(_lastSceneView == GamesSceneViewKind.Hud ? "ui" : _lastSceneView == GamesSceneViewKind.Top2D ? "2d" : "3d"); break;

        }
        PresentAuthoring();
    }

    private GodotSceneDocumentNode? SelectedSceneNode() => _sceneDocument?.Nodes.FirstOrDefault(x => x.NodePath == _selectedSceneNode);

    /// <summary>The selection invariant for an open scene: exactly one visible
    /// authored object is selected, so the hierarchy, inspector, palette and
    /// Add workflows always agree about the current parent. A remembered node
    /// is reused only for the scene it was remembered in; otherwise the scene
    /// root is the safe default — in the UI view, the root UI canvas surface.
    /// The fallback never crosses documents: it only resolves inside the
    /// document <see cref="IsSceneSource"/> already proved is the open source,
    /// and it is inert in preview. A still-valid visible selection is kept.</summary>
    private GodotSceneDocumentNode? EnsureSceneSelection()
    {
        if (_sceneDocument is null || IsPreview || !IsSceneSource) return SelectedSceneNode();
        if (SelectionClearedForCurrentScene && SelectedSceneNode() is null) return null;
        var nodes = _sceneDocument.Nodes;
        if (nodes.Count == 0) { _selectedSceneNode = null; return null; }
        var selected = SelectedSceneNode();
        if (selected is not null && (_activeView != "ui" || selected.Control is not null)) return selected;
        var remembered = (_preferences.Projects ?? []).FirstOrDefault(x => x.Root == _project?.Root
            && string.Equals(x.Scene, _sceneDocument.SceneRelativePath, StringComparison.Ordinal));
        var candidate = _activeView == "ui"
            ? nodes.FirstOrDefault(x => x.NodePath == remembered?.Node && x.Control is not null)
                ?? nodes.FirstOrDefault(x => x.Parent is null && x.Control is not null)
                ?? nodes.FirstOrDefault(x => x.Control is not null)
                ?? nodes.FirstOrDefault(x => x.Parent is null) ?? nodes[0]
            : nodes.FirstOrDefault(x => x.NodePath == remembered?.Node)
                ?? nodes.FirstOrDefault(x => x.Parent is null) ?? nodes[0];
        _selectedSceneNode = candidate.NodePath;
        return candidate;
    }

    private GodotSceneDocumentNode DemandEditableSceneNode()
    {
        if (IsPreview || !IsSceneSource || _sceneDocument is not { IsEditable: true })
            throw new InvalidOperationException("Open this object's scene for authoring before changing its properties.");
        var selected = EnsureSceneSelection()
            ?? throw new InvalidOperationException(SelectionClearedForCurrentScene
                ? "Select an entity in the scene before editing it. The current document was not changed."
                : "Open a scene with objects before editing. The current document was not changed.");
        if (!selected.IsEditable) throw new InvalidOperationException(selected.ReadOnlyReason ?? "This object is read-only.");
        return selected;
    }
    private static bool CanEditTransform(GodotSceneDocumentNode node) => node.HasSupportedTransform
        && node.TransformKind is GodotSceneTransformKind.Spatial3D or GodotSceneTransformKind.Canvas2D;

    private bool CanAssignSelectedAsset()
    {
        var node = SelectedSceneNode();
        if (node?.IsEditable != true || !IsSceneSource || _workspace is not IGodotProjectFileOperations
            || Select("scene-assets").SelectedItem is not FileChoice selected) return false;
        var extension = Path.GetExtension(selected.File.RelativePath).ToLowerInvariant();
        return extension == GodotGameplayScript.Extension && node.Type is not null && GodotSceneDocument.RegisteredNodeTypes.Contains(node.Type)
            || extension is ".png" or ".jpg" or ".jpeg" or ".webp" && node.Type is "Sprite2D" or "TextureRect";
    }
    private void PresentAssetAssignment() => Enabled("assign-asset", _initialized && !_busy && !_loadingProject
        && !_retiring && !IsPreview && CanAssignSelectedAsset());

    private async Task AssignSceneAssetAsync(string relative, Func<string?>? currentChoice, CancellationToken token)
    {
        var node = DemandEditableSceneNode();
        var doc = _sceneDocument!; var project = Project(); var revision = _sourceRevision;
        if (!project.Files.Any(x => x.RelativePath == relative)) throw new InvalidOperationException("Refresh the project files before assigning this resource.");
        if (GodotGameplayScript.IsDefinition(relative))
            throw new InvalidDataException(GodotGameplayScript.UnsupportedLanguage + " Assign a C# .cs file instead.");
        var extension = Path.GetExtension(relative).ToLowerInvariant();
        if (extension == GodotGameplayScript.Extension)
        {
            if (!CanAttachCsharpTo(node))
                throw new InvalidOperationException("Select a registered editable scene object before attaching a C# script.");
            _ = await _workspace.ReadAsync(project.Root, relative, token);
        }
        else if (extension is ".png" or ".jpg" or ".jpeg" or ".webp" && node.Type is "Sprite2D" or "TextureRect")
            _ = await FileOperations().ReadAssetPreviewAsync(project.Root, relative, token);
        else throw new InvalidOperationException("Choose a C# script, or choose an image for an image entity.");
        DemandUnchangedSource(revision);
        if (_project?.Root != project.Root || _sceneDocument?.SceneRelativePath != doc.SceneRelativePath
            || _selectedSceneNode != node.NodePath || _sceneDocument.SourceSha256 != doc.SourceSha256
            || currentChoice is not null && currentChoice() != relative)
            throw new InvalidOperationException("The scene, object or asset selection changed before assignment. Its draft was preserved.");
        EditScene((current, selectedNode) => current.AssignExternalResource(current.SourceText, selectedNode.Identity, doc.SourceSha256, relative));
        Label("status", "Assigned " + relative + " to " + node.Name + ". Save scene, then Import / check to validate it with the engine.");
    }
    private static bool CanAttachCsharpTo(GodotSceneDocumentNode? node) =>
        node is { IsEditable: true, Type: { } type } && GodotSceneDocument.RegisteredNodeTypes.Contains(type);

    private static bool IsProjectCsharpScript(GodotProjectFile file) =>
        file.Kind == GodotFileKind.Script && file.CanEdit && !IsGeneratedProjectFile(file)
        && Path.GetExtension(file.RelativePath).Equals(GodotGameplayScript.Extension, StringComparison.OrdinalIgnoreCase);

    private void PresentScriptAttachment(GodotSceneDocumentNode? node)
    {
        var show = !IsPreview && IsSceneSource && _workspace is IGodotProjectFileOperations
            && _project is not null && CanAttachCsharpTo(node);
        _bindings.Set("Games.CanShowScriptAttachment", show);
        var scriptPath = node?.ScriptPath;
        var linked = node?.Property("script") is { } property && property.RawValue.Trim() != "null";
        var scriptName = scriptPath is null ? null : Path.GetFileName(scriptPath);
        var isCsharp = scriptPath is not null && Path.GetExtension(scriptPath)
            .Equals(GodotGameplayScript.Extension, StringComparison.OrdinalIgnoreCase);
        Label("attachment-current-script", !show ? "" : scriptPath is not null
            ? (isCsharp ? "Attached: " : "Existing non-C# script: ") + scriptName
            : linked ? "Attached script path could not be resolved." : "No script attached.");
        ToolTip.SetTip(_controls["attachment-current-script"], show ? scriptPath : null);
        var field = Select("attachment-script");
        (string Root, string Scene, string Node)? target = show
            ? (_project!.Root, _sceneDocument!.SceneRelativePath, node!.NodePath) : null;
        var existing = target == _scriptAttachmentTarget
            ? (field.SelectedItem as FileChoice)?.File.RelativePath : null;
        _scriptAttachmentTarget = target;
        var scripts = show ? _project!.Files.Where(IsProjectCsharpScript)
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).Select(file => new FileChoice(file)).ToArray() : [];
        if (!field.Items.OfType<FileChoice>().Select(choice => choice.File).SequenceEqual(scripts.Select(choice => choice.File)))
            field.ItemsSource = scripts;
        var selected = field.Items.OfType<FileChoice>().FirstOrDefault(choice => choice.File.RelativePath == existing);
        field.SelectedItem = selected;
        var canChoose = show && _initialized && !_busy && !_loadingProject && !_retiring && scripts.Length != 0;
        Enabled("attachment-script", canChoose);
        Label("attachment-script-note", show && scripts.Length == 0 ? "No C# scripts yet. Create one from Contents." : "");
        PresentScriptAttachmentAction();
    }

    private void PresentScriptAttachmentAction()
    {
        var node = SelectedSceneNode();
        var hasScript = node?.ScriptPath is not null
            || node?.Property("script") is { } script && script.RawValue.Trim() != "null";
        CuiPropertyPresentation.Set(_controls["attach-script"], "Content",
            hasScript ? "Replace C# script" : "Attach C# script", CuiPropertyLevel.Instance, "Games", order: 2);
        Enabled("attach-script", _scriptAttachmentTarget is not null && _initialized && !_busy
            && !_loadingProject && !_retiring && !IsPreview && CanAttachCsharpTo(node)
            && Select("attachment-script").SelectedItem is FileChoice choice && IsProjectCsharpScript(choice.File));
    }

    private Vector3 NumberVector(string prefix) => new((float)(Number(prefix + "-x").Value ?? 0),
        (float)(Number(prefix + "-y").Value ?? 0), (float)(Number(prefix + "-z").Value ?? 0));
    private void SetNumberVector(string prefix, Vector3 value)
    { Number(prefix + "-x").Value = (decimal)value.X; Number(prefix + "-y").Value = (decimal)value.Y; Number(prefix + "-z").Value = (decimal)value.Z; }

    private void EditScene(Func<GodotSceneDocument, GodotSceneDocumentNode, string> edit, string? coalesceKey = null)
    {
        var selected = DemandEditableSceneNode();
        var current = GodotSceneDocument.Parse(Project().Root, _sceneDocument!.SceneRelativePath, Input("source").Text ?? "");
        var previous = Input("source").Text ?? "";
        var replacement = edit(current, current.GetNode(selected.NodePath));
        if (replacement == previous) return;
        PushUndo(previous, coalesceKey);
        Input("source").Text = replacement;
        UpdateAuthoringDocument(); PresentAuthoring(); PresentSource();
        Label("status", "Scene draft updated. Save scene publishes these changes to the same project file.");
    }
    /// <summary>Duplicates the selected entity and its supported child hierarchy
    /// into the current scene draft. The copy becomes the selection; the scene
    /// file is not written until the ordinary Save scene action.</summary>
    private void DuplicateSelectedEntity()
    {
        var selected = DemandEditableSceneNode();
        var previous = Input("source").Text ?? "";
        var current = GodotSceneDocument.Parse(Project().Root, _sceneDocument!.SceneRelativePath, previous);
        var duplicate = current.DuplicateNode(previous, selected.Identity);
        if (duplicate.Text == previous) return;
        PushUndo(previous);
        Input("source").Text = duplicate.Text;
        _selectedSceneNode = duplicate.NodePath;
        _inspectorIdentity = null;
        UpdateAuthoringDocument();
        PresentAuthoring(); PresentSource();
        var name = duplicate.NodePath[(duplicate.NodePath.LastIndexOf('/') + 1)..];
        Label("status", "Duplicated " + selected.Name + " as " + name
            + ". Save scene to publish it to the same project file.");
    }

    private sealed record PlainSceneLeafAction(GodotSceneDocument Document, GodotSceneDocumentNode Node, long Revision);

    private PlainSceneLeafAction? CapturePlainSceneLeafAction()
    {
        var document = _sceneDocument;
        var node = SelectedSceneNode();
        return document is not null && node is not null && !IsPreview && IsSceneSource
            && document.CanChangePlainSceneLeaf(node.NodePath) ? new(document, node, _sourceRevision) : null;
    }

    private void ApplyPlainSceneLeafAction(PlainSceneLeafAction captured, string? newName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_disposed || _retiring || IsPreview || !IsSceneSource || _sourceRevision != captured.Revision
            || !ReferenceEquals(_sceneDocument, captured.Document) || SelectedSceneNode()?.Identity != captured.Node.Identity)
            throw new InvalidOperationException("The scene or selection changed. No changes were made.");
        var previous = Input("source").Text ?? "";
        var node = captured.Node;
        var (next, selectedPath) = newName is null
            ? (captured.Document.DeleteSceneLeaf(previous, node.Identity), node.Parent!)
            : captured.Document.RenameSceneLeaf(previous, node.Identity, newName);
        if (next == previous) return;
        PushUndo(previous);
        Input("source").Text = next;
        _selectedSceneNode = selectedPath;
        _inspectorIdentity = null;
        UpdateAuthoringDocument(); PresentAuthoring(); PresentSource();
        Label("status", newName is null
            ? "Removed " + node.Name + " from the scene draft. Undo restores it. Save scene publishes the change."
            : "Renamed " + node.Name + " to " + newName + " in the scene draft. Save scene publishes the change.");
    }

    private sealed record SceneReparentAction(GodotSceneDocument Document, GodotSceneDocumentNode Node, long Revision);

    private SceneReparentAction? CaptureSceneReparentAction()
    {
        var document = _sceneDocument;
        var node = SelectedSceneNode();
        return document is not null && node is not null && !IsPreview && IsSceneSource
            && document.CanReparentSceneNodeToAnyParent(node.NodePath)
            ? new(document, node, _sourceRevision) : null;
    }

    private void ApplySceneReparentAction(SceneReparentAction captured, string newParentPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_disposed || _retiring || IsPreview || !IsSceneSource || _sourceRevision != captured.Revision
            || !ReferenceEquals(_sceneDocument, captured.Document) || SelectedSceneNode()?.Identity != captured.Node.Identity)
            throw new InvalidOperationException("The scene or selection changed. No changes were made.");
        var previous = Input("source").Text ?? "";
        var node = captured.Node;
        var next = captured.Document.ReparentSceneNode(previous, node.Identity, newParentPath);
        if (next == previous) return;
        PushUndo(previous);
        Input("source").Text = next;
        _selectedSceneNode = newParentPath == "." ? node.Name : newParentPath + "/" + node.Name;
        _inspectorIdentity = null;
        UpdateAuthoringDocument(); PresentAuthoring(); PresentSource();
        Label("status", "Moved " + node.Name + " under " + newParentPath
            + " in the scene draft. Undo restores it. Save scene publishes the change.");
    }

    private sealed record SceneReorderAction(GodotSceneDocument Document, GodotSceneDocumentNode Node, long Revision, int Delta);

    private SceneReorderAction? CaptureSceneReorderAction(int delta)
    {
        var document = _sceneDocument;
        var node = SelectedSceneNode();
        return document is not null && node is not null && !IsPreview && IsSceneSource
            && document.CanReorderSceneNode(node.NodePath, delta)
            ? new(document, node, _sourceRevision, delta) : null;
    }

    private void ApplySceneReorderAction(SceneReorderAction captured, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_disposed || _retiring || IsPreview || !IsSceneSource || _sourceRevision != captured.Revision
            || !ReferenceEquals(_sceneDocument, captured.Document) || SelectedSceneNode()?.Identity != captured.Node.Identity)
            throw new InvalidOperationException("The scene or selection changed. No changes were made.");
        var previous = Input("source").Text ?? "";
        var node = captured.Node;
        var next = captured.Document.ReorderSceneNode(previous, node.Identity, captured.Delta);
        if (next == previous) return;
        PushUndo(previous);
        Input("source").Text = next;
        _inspectorIdentity = null;
        UpdateAuthoringDocument(); PresentAuthoring(); PresentSource();
        Label("status", "Moved " + node.Name + (captured.Delta < 0 ? " up" : " down")
            + " among its siblings in the scene draft. Undo restores it. Save scene publishes the change.");
    }

    private void ApplyTransform(Vector3 position, Vector3 rotation, Vector3 scale, string? coalesceKey = null)
    {
        var selected = DemandEditableSceneNode();
        // Translation can remain editable even when a sheared/reflected basis cannot
        // safely be decomposed into the rotation/scale fields.
        EditScene((doc, node) =>
        {
            var text = doc.SetPosition(doc.SourceText, node.Identity, position);
            var next = GodotSceneDocument.Parse(doc.ProjectRoot, doc.SceneRelativePath, text);
            if (selected.RotationDegrees is { } originalRotation && rotation != originalRotation)
            { text = next.SetRotationDegrees(text, node.Identity, rotation); next = GodotSceneDocument.Parse(doc.ProjectRoot, doc.SceneRelativePath, text); }
            if (selected.Scale is { } originalScale && scale != originalScale) text = next.SetScale(text, node.Identity, scale);
            return text;
        }, coalesceKey);
    }
    private void ApplyHud(string? coalesceKey = null)
    {
        var selected = DemandEditableSceneNode();
        var baseline = _hudBaseline ?? throw new InvalidOperationException("Select a HUD element before applying its properties.");
        if (selected.Control is null) throw new InvalidOperationException("The selected object is not a HUD element.");
        var text = Input("hud-text").Text ?? "";
        var anchors = Select("hud-anchor").SelectedIndex;
        var x = (double)(Number("hud-x").Value ?? 0);
        var y = (double)(Number("hud-y").Value ?? 0);
        var width = (double)(Number("hud-width").Value ?? 0);
        var height = (double)(Number("hud-height").Value ?? 0);
        var changesLayout = anchors != baseline.AnchorIndex && anchors != 4
            || x != baseline.X || y != baseline.Y || width != baseline.Width || height != baseline.Height;
        if (changesLayout && baseline.ResolvedSize is not null && ReadHudInspection(selected) != baseline)
            throw new InvalidOperationException("The computed UI layout changed. Reselect the element before applying layout changes. Its text and source draft were preserved.");
        EditScene((doc, node) => GamesHudEditor.Apply(doc, node, baseline, text, anchors, x, y, width, height), coalesceKey);
    }

    private void OnEngineStateChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    { if (!_disposed && !_retiring) PresentAuthoring(); });

    private async Task FocusEngineAsync()
    {
        var owned = _ownedRunCancellation;
        var authoring = _authoringBridge; var authoringRun = _authoringRun;
        try
        {
            await _authorize(_lifetime.Token);
            if ((owned is not null && ReferenceEquals(owned, _ownedRunCancellation) && _runner.IsRunning
                || authoring is not null && ReferenceEquals(authoring, _authoringBridge)
                    && ReferenceEquals(authoringRun, _authoringRun) && _authoringVisible && _authoringRunner?.IsRunning == true) && _embeddedHost.HasAttachedGame)
                _embeddedHost.FocusGame();
        }
        catch (Exception e) { if (!_disposed) Label("status", e.Message); }
    }

    private long _sceneSelectionRequest;

    private async Task RememberSceneSelectionAsync()
    {
        if (!_initialized || _project is null || _sceneDocument is null || _retiring || _disposed || IsPreview) return;
        var request = ++_sceneSelectionRequest;
        var project = _project; var source = _source; var sourceRevision = _sourceRevision;
        var scene = _sceneDocument.SceneRelativePath; var node = _selectedSceneNode; var view = _activeView;
        var root = project.Root;
        var statusRevision = _statusRevision;
        // Selection preferences are metadata. A same-scene edit/save must not discard
        // its latest selection merely because the source snapshot or revision advanced.
        bool IsSelectionCurrent() => !_disposed && !_retiring && request == _sceneSelectionRequest
            && SamePreferenceRoot(_project?.Root, root)
            && _sceneDocument?.SceneRelativePath == scene && _selectedSceneNode == node;
        bool IsFeedbackCurrent() => IsSelectionCurrent() && !IsPreview && _activeView == view && ReferenceEquals(_project, project)
            && ReferenceEquals(_source, source) && _sourceRevision == sourceRevision;
        try
        {
            await _authorize(_lifetime.Token);
            if (!IsSelectionCurrent()) return;
            // Keep a pending selection outside the shared preferences record until its
            // own actor admission succeeds. An older authorized save may coalesce only
            // already-admitted records, never a newer selection whose admission is pending.
            _preferences = _preferences with { Projects = (_preferences.Projects ?? []).Select(x => x.Root == root
                ? x with { Scene = scene, Node = node,
                    View = _activeView is "3d" or "2d" or "ui" ? _activeView :
                        _lastSceneView == GamesSceneViewKind.Hud ? "ui" : _lastSceneView == GamesSceneViewKind.Top2D ? "2d" : "3d" } : x).ToArray() };
            await SavePreferencesAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            // A newer selection or action owns its own feedback. Do not replace its
            // result with an older asynchronous preference warning, even for the same text.
            if (IsFeedbackCurrent() && _statusRevision == statusRevision)
                Label("status", "The scene remains open, but its selection could not be remembered: " + e.Message);
        }
    }

    private async Task ToggleEnginePauseAsync()
    {
        var owned = _ownedRunCancellation;
        try
        {
            await _authorize(_lifetime.Token);
            if (owned is null || !ReferenceEquals(owned, _ownedRunCancellation) || !_runner.IsRunning) return;
            if (!_runner.CanPause) throw new InvalidOperationException("Pausing is unavailable for this platform's engine host.");
            if (!_runner.SetPaused(!_runner.IsPaused))
                throw new InvalidOperationException("The engine could not change its pause state. Its current run was preserved.");
            Label("status", _runner.IsPaused ? "The owned engine process is paused." : "The owned engine process resumed.");
        }
        catch (Exception e) { if (!_disposed) Label("status", e.Message); }
        finally { if (!_disposed) PresentAuthoring(); }
    }

    private async Task StartScenePreviewAsync(CancellationToken token)
    {
        await StopEngineAuthoringAsync();
        if (_activeView == "preview") return;
        if (!IsSceneSource) await ShowSceneViewAsync("return", token, startRenderer: false);
        UpdateAuthoringDocument();
        _previewDocument = _sceneDocument ?? throw new InvalidOperationException("Open a scene before previewing it.");
        SetWorkspaceView("preview"); ResetScenePreview();
        Label("status", "Scene preview opened paused. Play starts the saved scene's actual game code inside Games.");
    }
    private void ResetScenePreview()
    {
        _previewDocument = _sceneDocument;
        PresentAuthoring();
    }

    private async Task ReadHudCanvasAsync(string root, CancellationToken token, Action? validateContext = null)
    {
        var width = 1152; var height = 648; var declared = false;
        var source = await _workspace.ReadAsync(root, "project.godot", token);
        token.ThrowIfCancellationRequested();
        validateContext?.Invoke();
        var display = false;
        foreach (var raw in source.Text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { display = line == "[display]"; continue; }
            if (!display) continue;
            var equals = line.IndexOf('='); if (equals < 1) continue;
            var name = line[..equals].Trim(); var value = line[(equals + 1)..].Split(';')[0].Trim();
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size is < 1 or > 8192) continue;
            if (name == "window/size/viewport_width") { width = size; declared = true; }
            if (name == "window/size/viewport_height") { height = size; declared = true; }
        }
        var canvas = new Size(width, height);
        if (_sceneViewport.HudCanvasSize != canvas) { _inspectorIdentity = null; _authoringPublishedKey = null; }
        _sceneViewport.HudCanvasSize = canvas;
        _hudCanvasDescription = $"{width} × {height} " + (declared ? "project viewport" : "preview canvas · dimensions not declared in project");
    }

    private IReadOnlyList<GamesViewportNode> BuildViewportNodes(GodotSceneDocument document, bool preview)
    {
        var byPath = document.Nodes.ToDictionary(x => x.NodePath, StringComparer.Ordinal);
        var matrices = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        bool Inherits(GodotSceneDocumentNode node, GodotSceneDocumentNode parent) => !node.TopLevel &&
            (node.TransformKind == GodotSceneTransformKind.Spatial3D && parent.TransformKind == GodotSceneTransformKind.Spatial3D
            || node.TransformKind == GodotSceneTransformKind.Canvas2D && parent.TransformKind == GodotSceneTransformKind.Canvas2D);
        Matrix4x4 World(GodotSceneDocumentNode node, int depth = 0)
        {
            if (matrices.TryGetValue(node.NodePath, out var ready)) return ready;
            if (depth > 64) return Matrix4x4.Identity;
            var local = node.LocalTransform;
            var parent = node.Parent is { } path && byPath.TryGetValue(path, out var n) && Inherits(node, n) ? World(n, depth + 1) : Matrix4x4.Identity;
            return matrices[node.NodePath] = local * parent;
        }
        var result = new List<GamesViewportNode>();
        foreach (var node in document.Nodes)
        {
            var parent = node.Parent is { } path && byPath.TryGetValue(path, out var p) && Inherits(node, p) ? World(p) : Matrix4x4.Identity;
            var primitive = node.Mesh is null ? GamesPrimitiveKind.Marker : Enum.Parse<GamesPrimitiveKind>(node.Mesh.Kind.ToString());
            Rect? hud = null;
            if (node.Control is { IsSupported: true } control && HasSupportedHudAncestors(node, document))
            {
                var parentRect = HudParentRect(node, document);
                var r = control.ResolveRect(new((float)parentRect.Width, (float)parentRect.Height));
                hud = new(parentRect.X + r.X, parentRect.Y + r.Y, r.Width, r.Height);
            }
            var position = node.Position;
            result.Add(new(node.NodePath, node.Name, node.Type ?? "Scene instance", position,
                node.RotationDegrees ?? Vector3.Zero, node.Scale ?? Vector3.One, World(node), parent,
                primitive, node.Mesh?.Size, hud, node.Control?.Text,
                !preview && node.IsEditable && (CanEditTransform(node) && HasSupportedCpuTransformAncestors(node, document)
                    || node.Control?.IsSupported == true && HasSupportedHudAncestors(node, document)) && IsSceneSource,
                node.TransformKind == GodotSceneTransformKind.Canvas2D,
                node.Mesh?.CenterOffset ?? Vector3.Zero, node.Mesh?.TopRadius, node.Mesh?.BottomRadius,
                node.Mesh?.PlaneOrientation ?? 1, CanRotateScale: node.RotationDegrees is not null && node.Scale is not null,
                HudMinimumSize: node.Control is { } layout ? new Size(layout.MinimumSize.X, layout.MinimumSize.Y) : null));
        }
        return result;
    }
    private static bool HasSupportedHudAncestors(GodotSceneDocumentNode node, GodotSceneDocument document)
    {
        if (HasUnsupportedCpuCanvasLayerAncestor(node, document)) return false;
        var current = node; var seen = new HashSet<string>(StringComparer.Ordinal);
        while (!current.TopLevel && current.Parent is { } path)
        {
            if (!seen.Add(path)) return false;
            var parent = document.Nodes.FirstOrDefault(x => x.NodePath == path);
            if (parent is null) return false;
            if (parent.TransformKind == GodotSceneTransformKind.Canvas2D || parent.Type?.EndsWith("Container", StringComparison.Ordinal) == true)
                return false;
            if (parent.TransformKind != GodotSceneTransformKind.Control) return true;
            if (parent.Control?.IsSupported != true || parent.Type is not ("Control" or "ColorRect")) return false;
            current = parent;
        }
        return true;
    }

    private static bool HasSupportedCpuTransformAncestors(GodotSceneDocumentNode node, GodotSceneDocument document)
    {
        if (node.TransformKind == GodotSceneTransformKind.Canvas2D && HasUnsupportedCpuCanvasLayerAncestor(node, document)) return false;
        var current = node; var seen = new HashSet<string>(StringComparer.Ordinal);
        while (!current.TopLevel && current.Parent is { } path)
        {
            if (!seen.Add(path)) return false;
            var parent = document.Nodes.FirstOrDefault(x => x.NodePath == path);
            if (parent is null) return false;
            if (current.TransformKind == GodotSceneTransformKind.Canvas2D && parent.TransformKind == GodotSceneTransformKind.Control) return false;
            if (parent.TransformKind != current.TransformKind) return true;
            if (!parent.HasSupportedTransform) return false;
            current = parent;
        }
        return true;
    }

    private static bool HasUnsupportedCpuCanvasLayerAncestor(GodotSceneDocumentNode node, GodotSceneDocument document)
    {
        // A CanvasLayer still owns descendant canvases through neutral Node and
        // top_level transform boundaries. The source-only viewport does not model
        // its independent canvas transform; it cannot safely offer those handles.
        var current = node; var seen = new HashSet<string>(StringComparer.Ordinal);
        while (current.Parent is { } path)
        {
            if (!seen.Add(path)) return true;
            var parent = document.Nodes.FirstOrDefault(x => x.NodePath == path);
            if (parent is null || parent.Type == "CanvasLayer") return true;
            current = parent;
        }
        return false;
    }

    private Rect HudParentRect(GodotSceneDocumentNode node, GodotSceneDocument document, int depth = 0)
    {
        var canvas = new Rect(0, 0, _sceneViewport.HudCanvasSize.Width, _sceneViewport.HudCanvasSize.Height);
        if (depth > 64 || node.TopLevel || node.Parent is null) return canvas;
        var parent = document.Nodes.FirstOrDefault(x => x.NodePath == node.Parent);
        if (parent?.Control is not { IsSupported: true } control) return canvas;
        var ancestor = HudParentRect(parent, document, depth + 1);
        var rect = control.ResolveRect(new((float)ancestor.Width, (float)ancestor.Height));
        return new(ancestor.X + rect.X, ancestor.Y + rect.Y, rect.Width, rect.Height);
    }

    private void PresentAuthoringViewport()
    {
        var document = IsPreview ? _previewDocument : _sceneDocument;
        _sceneViewport.ViewKind = EffectiveSceneView;
        _sceneViewport.ShowHudOverlay = IsPreview;
        _sceneViewport.Nodes = document is null ? [] : BuildViewportNodes(document, IsPreview);
        _sceneViewport.SelectedPath = IsPreview ? null : _selectedSceneNode;
        PresentMoveSpaceVisibility(SelectedSceneNode());
        var projection = _activeView == "3d" && _topProjection ? " · top X/Z"
            : EffectiveSceneView == GamesSceneViewKind.Perspective3D
            ? _sceneViewport.Orthographic ? " · orthographic" : " · perspective" : "";
        Label("viewport-mode", (IsPreview ? (_enginePreview
                ? _runner.IsRunning ? (_runner.IsPaused ? "Paused · engine" : "Playing · engine") : "Starting · engine"
                : "Paused · authored scene")
            : _activeView == "ui" ? "UI · HUD" : _activeView == "2d" ? "2D · top view" : "3D") + projection);
        Label("viewport-space", _activeView == "ui" ? "Responsive" : "World");
        _bindings.Set("Games.ViewportFooterVisible", _activeView == "ui" && !IsPreview);
        Label("viewport-footer", _hudCanvasDescription);
        Label("preview-info", _enginePreview
            ? !_runner.IsRunning ? "Starting the saved scene inside Games. Runtime state is separate from authored scene files."
                : _runner.IsPaused ? "The game process is paused. Resume continues the current run. Runtime state is separate from authored scene files."
                : "The project is executing inside Games. Focus the game to use its configured controls. Runtime state is separate from authored scene files."
            : "Authored layout preview. Play starts the saved scene's actual scripts and physics inside Games. No movement behaviour is inferred from node or property names.");
    }

    private string PreviewSupportMessage() => !_enginePreview
        ? "Authored layout preview. Play starts the saved scene's scripts and physics inside Games."
        : !_runner.IsRunning ? "Starting the saved scene in the game runtime…"
        : _runner.IsPaused ? "Game runtime paused. Resume continues this run; Stop ends it."
        : "Running saved scene. Its scripts and physics execute inside Games.";
    private void PresentAuthoringSelection()
    {
        _presentingAuthoring = true;
        try
        {
            var identity = _sceneDocument is null ? null : _sceneDocument.ProjectRoot + "\0" + _sceneDocument.SceneRelativePath;
            if (identity != _sceneGraphIdentity) { _collapsedSceneNodes.Clear(); _sceneGraphIdentity = identity; _selectionCleared = false; _selectionClearedScene = null; }
            // The tree must show the selection it claims: resolve the root
            // default before rows are built, so a scene opened with no (or an
            // invisible) selection still presents its root as selected.
            EnsureSceneSelection();
            var sourceNodes = _sceneDocument?.Nodes ?? [];
            var children = sourceNodes.GroupBy(node => node.Parent ?? "\0", StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            var rows = new List<AuthoringNodeChoice>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var query = Input("hierarchy-search").Text?.Trim() ?? "";
            var matched = new HashSet<string>(StringComparer.Ordinal);
            var matchedPaths = new HashSet<string>(sourceNodes.Select(node => node.NodePath), StringComparer.Ordinal);
            if (query.Length > 0)
            {
                var hits = sourceNodes.Where(node => node.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || node.NodePath.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
                matched.UnionWith(hits.Select(node => node.NodePath));
                var pending = hits.Select(node => node.Parent).Where(parent => parent is not null).ToArray();
                while (pending.Length > 0)
                {
                    var next = new List<string?>();
                    foreach (var path in pending)
                    {
                        if (path is null || !matched.Add(path)) continue;
                        next.Add(sourceNodes.FirstOrDefault(node => node.NodePath == path)?.Parent);
                    }
                    pending = next.Where(parent => parent is not null).ToArray();
                }
            }
            else matched.UnionWith(matchedPaths);
            if (_selectedSceneNode is { } selectedPath)
            {
                var current = sourceNodes.FirstOrDefault(node => node.NodePath == selectedPath);
                var ancestorPaths = new HashSet<string>(StringComparer.Ordinal);
                while (current?.Parent is { } parent && ancestorPaths.Add(parent))
                { _collapsedSceneNodes.Remove(parent); current = sourceNodes.FirstOrDefault(node => node.NodePath == parent); }
            }
            void Visit(GodotSceneDocumentNode root, int depth)
            {
                if (!visited.Add(root.NodePath)) return;
                var show = (_activeView != "ui" || root.Control is not null)
                    && (query.Length == 0 || matched.Contains(root.NodePath));
                var descendants = children.GetValueOrDefault(root.NodePath) ?? [];
                var collapsed = show && query.Length == 0 && _collapsedSceneNodes.Contains(root.NodePath);
                if (show) rows.Add(new(root, depth, descendants.Length > 0, collapsed));
                foreach (var child in descendants)
                {
                    if (collapsed) { MarkHidden(child); continue; }
                    Visit(child, depth + (show ? 1 : 0));
                }
            }
            void MarkHidden(GodotSceneDocumentNode node)
            {
                if (!visited.Add(node.NodePath)) return;
                foreach (var child in children.GetValueOrDefault(node.NodePath) ?? []) MarkHidden(child);
            }
            foreach (var root in children.GetValueOrDefault("\0") ?? []) Visit(root, 0);
            foreach (var node in sourceNodes) if (!visited.Contains(node.NodePath)) Visit(node, 0);
            var nodes = rows.ToArray();
            var hierarchy = Select("authoring-nodes");
            // Replacing the source of a realized list resets its virtualized rows.
            // A host can still be showing the hierarchy menu while the add dialog
            // is presented, and Avalonia then removes realized rows whose count no
            // longer matches. Replace the source only when the visible rows
            // actually changed, and reuse the existing row for the selection.
            if (hierarchy.ItemsSource is not IEnumerable<AuthoringNodeChoice> shownRows
                || !shownRows.SequenceEqual(nodes, AuthoringRowComparer.Instance))
                hierarchy.ItemsSource = nodes;
            var selectedRow = nodes.FirstOrDefault(x => x.Node.NodePath == _selectedSceneNode);
            if (hierarchy.SelectedItem as AuthoringNodeChoice is not { } shown
                || !ReferenceEquals(shown.Node, selectedRow?.Node))
            {
                hierarchy.SelectedItem = selectedRow;
                if (selectedRow is not null) hierarchy.ScrollIntoView(selectedRow);
            }
            var selected = nodes.FirstOrDefault(x => x.Node.NodePath == _selectedSceneNode);
            ToolTip.SetTip(_controls["toggle-branch"], selected?.Collapsed == true
                ? "Expand the selected branch" : "Collapse the selected branch");
        }
        finally { _presentingAuthoring = false; }
    }
    private void PresentMoveSpaceVisibility(GodotSceneDocumentNode? selected) =>
        _bindings.Set("Games.MoveSpaceVisible", IsAuthoring && !IsPreview && !_enginePreview && !_authoringVisible &&
            _sceneViewport.Tool == GamesSceneTool.Move && selected?.TransformKind == GodotSceneTransformKind.Spatial3D &&
            _sceneViewport.CanConstrainMove(selected.NodePath));

    private void PresentAuthoringInspector()
    {
        var selected = EnsureSceneSelection();
        PresentEntityToolbar();
        PresentMoveSpaceVisibility(selected);
        _bindings.Set("Games.SelectedPropertiesAction", IsAuthoring && !IsPreview && selected is not null);
        PresentTransformAxes(selected);
        Label("entity-name", selected?.Name ?? (_activeView == "ui" ? "No HUD element selected" : "Select an object"));
        var entityDetail = selected is null ? "" : (selected.Type is null ? "Linked scene instance" : SceneGraphType(selected.Type))
            + (selected.NodePath is "." or "" ? "" : " · " + selected.NodePath);
        Label("entity-type", entityDetail);
        ToolTip.SetTip(_controls["entity-role"], selected is null ? null : entityDetail);
        Label("entity-role", selected is null ? "" : SceneGraphType(selected.Type));
        var identity = selected is null ? null : _sceneDocument!.ProjectRoot + "\0" + _sceneDocument.SceneRelativePath + "\0" + _sceneDocument.SourceSha256 + "\0" + selected.NodePath;
        var newIdentity = identity != _inspectorIdentity;
        // Busy/ready presentation must not replace values the owner has just typed
        // before the Apply action reads them. Only a new source/selection repopulates.
        if (identity != _inspectorIdentity)
        {
            _inspectorIdentity = identity;
            _hudBaseline = null;
            _applyingInspector = true;
            try
            {
            if (selected is not null)
            {
                SetNumberVector("position", selected.Position);
                SetNumberVector("rotation", selected.RotationDegrees ?? Vector3.Zero);
                SetNumberVector("scale", selected.Scale ?? Vector3.One);
                if (selected.Control is { } control)
                {
                    _hudBaseline = ReadHudInspection(selected);
                    Input("hud-text").Text = _hudBaseline.Text;
                    Select("hud-anchor").SelectedIndex = _hudBaseline.AnchorIndex;
                    Number("hud-x").Value = (decimal)_hudBaseline.X;
                    Number("hud-y").Value = (decimal)_hudBaseline.Y;
                    // Existing authored dimensions (including zero/oversized values) must not
                    // be clamped into an unintended layout edit when only text changes.
                    Number("hud-width").Maximum = Math.Max(1_000_000_000m, (decimal)_hudBaseline.Width);
                    Number("hud-width").Value = (decimal)_hudBaseline.Width;
                    Number("hud-height").Maximum = Math.Max(1_000_000_000m, (decimal)_hudBaseline.Height);
                    Number("hud-height").Value = (decimal)_hudBaseline.Height;
                }
            }
            var propertyName = (Select("component-property").SelectedItem as PropertyChoice)?.Property.Name;
            var properties = (selected?.Properties ?? []).Where(x => x.IsEditable
                && (x.Kind is GodotSceneValueKind.Number or GodotSceneValueKind.Boolean or GodotSceneValueKind.String)
                && !GodotLevelStyle.IsLevelProperty(x.Name)
                && x.Name is not ("text" or "anchor_left" or "anchor_top" or "anchor_right" or "anchor_bottom" or "offset_left" or "offset_top" or "offset_right" or "offset_bottom"))
                .Select(x => new PropertyChoice(x)).ToArray();
            Select("component-property").ItemsSource = properties;
            Select("component-property").SelectedItem = properties.FirstOrDefault(x => x.Property.Name == propertyName) ?? properties.FirstOrDefault();
            }
            finally { _applyingInspector = false; }
        }
        var ready = _initialized && !_busy && !_loadingProject && !_retiring && !IsPreview;
        var editable = ready && IsSceneSource && selected?.IsEditable == true;
        PresentUiStyle(selected, newIdentity, editable);
        PresentScriptAttachment(selected);
        PresentCsharpExportInspector();
        var hasProperties = Select("component-property").Items.Count > 0;
        _bindings.Set("Games.TransformInspector", !IsPreview && _activeView != "ui" && selected is not null);
        _bindings.Set("Games.HudInspector", !IsPreview && _activeView == "ui" && selected?.Control is not null);
        _bindings.Set("Games.HasComponentProperties", !IsPreview && hasProperties);
        foreach (var axis in new[] { "x", "y", "z" })
        {
            Enabled("position-" + axis, editable && CanEditTransform(selected!));
            Enabled("rotation-" + axis, editable && selected!.RotationDegrees is not null);
            Enabled("scale-" + axis, editable && selected!.Scale is not null);
            if (selected?.TransformKind == GodotSceneTransformKind.Canvas2D)
            {
                if (axis == "z") { Enabled("position-z", false); Enabled("scale-z", false); }
                if (axis != "z") Enabled("rotation-" + axis, false);
            }
        }
        foreach (var key in new[] { "hud-x", "hud-y", "hud-width", "hud-height" }) Enabled(key, editable && _hudBaseline?.CanEditLayout == true);
        Enabled("hud-anchor", editable && _hudBaseline?.CanEditLayout == true);
        Input("hud-text").IsReadOnly = !editable || _hudBaseline?.CanEditText != true;
        Label("hud-layout-notice", _hudBaseline?.LayoutNotice ?? "");
        Input("component-value").IsReadOnly = !editable;
        Enabled("component-property", editable);
        Enabled("component-type", editable);
        Enabled("component-query", editable);
        Enabled("component-category", editable);
        Input("component-name").IsReadOnly = !editable;
        Enabled("add-component", editable && Select("component-type").SelectedItem is string);
        Enabled("authoring-nodes", ready);
        Enabled("toggle-branch", ready && selected is not null && _sceneDocument!.Nodes.Any(node => node.Parent == selected.NodePath));
        Enabled("scene-picker", ready);
        Enabled("scene-assets", ready);
        _sceneViewport.IsEnabled = ready || IsPreview;
        Enabled("apply-transform", editable && CanEditTransform(selected!));
        Enabled("apply-hud", editable && (_hudBaseline?.CanEditLayout == true || _hudBaseline?.CanEditText == true));
        Enabled("apply-property", editable && hasProperties);
        Enabled("entity-source", ready && selected is not null);
        UpdateHierarchyContextMenu();
        PresentAssetAssignment();
    }
    /// <summary>The transform axes belong to the selected object, not to the viewport
    /// projection. A Node2D selected while the viewport still shows the 3D perspective
    /// is still a 2D transform: X/Y position and scale, one angle field. Only a
    /// spatial object exposes the Z axis, even in the 2D view. With no selection the
    /// viewport's own view remains the default for the next authored object.</summary>
    private void PresentTransformAxes(GodotSceneDocumentNode? selected)
    {
        var transformKind = selected?.TransformKind;
        _bindings.Set("Games.Axis3D", IsAuthoring && (transformKind == GodotSceneTransformKind.Spatial3D
            || transformKind is null && EffectiveSceneView == GamesSceneViewKind.Perspective3D));
        _bindings.Set("Games.Axis2D", IsAuthoring && (transformKind == GodotSceneTransformKind.Canvas2D
            || transformKind is null && EffectiveSceneView == GamesSceneViewKind.Top2D));
    }

    private void PresentAuthoring()
    {
        if (!_controls.ContainsKey("scene-heading")) return;
        // CUI authored Number inputs render a tall spinner by default. Scene transforms
        // stay dense single-line fields so the viewport keeps the available height.
        foreach (var key in "position-x position-y position-z rotation-x rotation-y rotation-z scale-x scale-y scale-z hud-x hud-y hud-width hud-height".Split(' '))
            if (_controls.TryGetValue(key, out var field) && field is NumericUpDown number)
                number.ShowButtonSpinner = false;
        _bindings.Set("Games.Authoring", IsAuthoring);
        _bindings.Set("Games.Outliner", IsAuthoring && ShowEditorTree);
        _bindings.Set("Games.Details", IsAuthoring && ShowEditorDetails);
        _bindings.Set("Games.ViewportMaximised", IsAuthoring && _maximisedViewport);
        _bindings.Set("Games.WideLayout", !IsNarrowLayout);
        PresentTransformAxes(SelectedSceneNode());
        _bindings.Set("Games.AssetDrawer", IsAuthoring && _showAssetDrawer);
        _bindings.Set("Games.AssetDrawerHeight", EffectiveAssetDrawerHeight);
        _bindings.Set("Games.ComponentDialog", _showComponentDialog);
        _bindings.Set("Games.EngineRunning", _enginePreview || _authoringVisible || _ownedRunCancellation is not null || _runner.IsRunning);
        UpdateHierarchyContextMenu();
        _bindings.Set("Games.EnginePreview", _enginePreview);
        _bindings.Set("Games.EngineSurface", _enginePreview || _authoringVisible);
        // The freeze watchdog may only stop the authoring renderer, never a
        // Play run (whose pointer capture can be legitimate gameplay input).
        _embeddedHost.PointerFreezeWatchdogArmed = _authoringBridge is not null && !_enginePreview;
        _embeddedHost.MaximisedEscapeGrabArmed = _maximisedViewport && _authoringBridge is not null && !_enginePreview;
        _bindings.Set("Games.DataViewport", !_enginePreview && !_authoringVisible);
        _bindings.Set("Games.ThreeD", _activeView == "3d");
        _bindings.Set("Games.TwoD", _activeView == "2d");
        _bindings.Set("Games.EngineTwoD", _activeView == "2d" && _authoringVisible);
        var hud = _activeView == "ui";
        _bindings.Set("Games.Hud", hud);
        _bindings.Set("Games.ReturnToScene", hud && SceneViewFromDefinition() != "ui");
        _bindings.Set("Games.TopProjection", _activeView == "3d" && _topProjection);
        _bindings.Set("Games.WorldTransformTools", !hud);
        _bindings.Set("Games.SelectToolTip", hud ? "Select a UI element" : "Select (Q)");
        _bindings.Set("Games.MoveToolTip", hud ? "Move the selected UI element" : "Move (W)");
        _bindings.Set("Games.Perspective", !_sceneViewport.Orthographic && EffectiveSceneView == GamesSceneViewKind.Perspective3D);
        _bindings.Set("Games.Orthographic", _sceneViewport.Orthographic && EffectiveSceneView == GamesSceneViewKind.Perspective3D);
        _bindings.Set("Games.Preview", IsPreview);
        _bindings.Set("Games.EditScene", !IsPreview);
        _bindings.Set("Games.TransformScene", !IsPreview && _activeView != "ui" && !_authoringVisible);
        _bindings.Set("Games.ToolPan", _sceneViewport.Tool == GamesSceneTool.Pan);
        _bindings.Set("Games.PanAvailable", _activeView != "ui");
        _bindings.Set("Games.ToolSelect", _sceneViewport.Tool == GamesSceneTool.Select && !_engineResizeTool);
        _bindings.Set("Games.ToolResize", _engineResizeTool);
        _bindings.Set("Games.ToolMove", _sceneViewport.Tool == GamesSceneTool.Move);
        _bindings.Set("Games.ToolRotate", _sceneViewport.Tool == GamesSceneTool.Rotate);
        _bindings.Set("Games.ToolScale", _sceneViewport.Tool == GamesSceneTool.Scale);
        var snapSettings = _sceneViewport.SnapSettings;
        var snapTool = _sceneViewport.Tool;
        var snapVisible = IsAuthoring && !IsPreview && (snapTool is (GamesSceneTool.Move or GamesSceneTool.Rotate or GamesSceneTool.Scale));
        _bindings.Set("Games.SnapToolSettingsVisible", snapVisible);
        _bindings.Set("Games.SnapEnabled", snapTool switch
        {
            GamesSceneTool.Move => snapSettings.MoveEnabled,
            GamesSceneTool.Rotate => snapSettings.RotateEnabled,
            GamesSceneTool.Scale => snapSettings.ScaleEnabled,
            _ => false
        });
        _bindings.Set("Games.SnapUnit", snapTool switch
        {
            GamesSceneTool.Rotate => "degrees",
            GamesSceneTool.Scale => "scale factor",
            _ => "units"
        });
        Label("snap-unit", snapTool switch
        {
            GamesSceneTool.Rotate => "degrees",
            GamesSceneTool.Scale => "scale factor",
            _ => "units"
        });
        Label("snap-status", _snapStatus);
        if (snapVisible && _snapShownTool != snapTool)
        {
            _snapShownTool = snapTool;
            if (_controls.TryGetValue("snap-increment", out var snapField) && snapField is TextBox snapText)
            {
                var shown = snapTool switch
                {
                    GamesSceneTool.Rotate => snapSettings.RotateIncrement,
                    GamesSceneTool.Scale => snapSettings.ScaleIncrement,
                    _ => snapSettings.MoveIncrement
                };
                snapText.Text = shown.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        Label("scene-heading", _sceneDocument?.SceneRelativePath ?? "Choose a scene");
        var scenePath = _sceneDocument?.SceneRelativePath;
        // project.godot stores the startup scene as a res:// reference; compare it
        // with the open project-relative scene path rather than the raw setting.
        var mainScene = _project?.MainScene is { } declared ? GodotDiagnostics.SafeProjectRelativePath(declared) : null;
        var isMainLevel = scenePath is not null && string.Equals(mainScene, scenePath, StringComparison.Ordinal);
        // Distinguish the level the game starts from other levels and from reusable
        // engine scenes, using the saved project setting and the scene's own marker.
        var isLevel = _sceneDocument is not null && GodotLevelStyle.IsLevel(_sceneDocument);
        Label("level-badge", scenePath is null ? "" : isMainLevel ? "Main scene" : "Scene");
        // An imported engine scene can be classified as a level explicitly. Selection
        // alone must not convert it, so the action appears only while it is still an
        // ordinary scene and never during preview.
        var sceneMarkable = scenePath is not null && IsSceneSource && !IsPreview && !isLevel;
        _bindings.Set("Games.SceneMarkable", sceneMarkable);
        Label("level-class", sceneMarkable ? "Reusable engine scene" : "");
        _bindings.Set("Games.Level", scenePath is not null);
        var levelStyle = _sceneDocument is null ? GodotLevelLightingStyle.InWorld : GodotLevelStyle.Read(_sceneDocument);
        var levelStyleLabel = GodotLevelStyle.Label(levelStyle);
        // Sync the choice only when the open scene or its saved source changes. A
        // routine refresh must not undo the style the owner has just chosen.
        var levelLightingIdentity = _sceneDocument is null ? null
            : _sceneDocument.ProjectRoot + "\0" + _sceneDocument.SceneRelativePath + "\0" + _sceneDocument.SourceSha256;
        if (levelLightingIdentity != _levelLightingIdentity)
        {
            _levelLightingIdentity = levelLightingIdentity;
            Select("level-lighting").SelectedItem = levelStyleLabel;
        }
        var levelRuntimeReady = _project?.Files.Any(file =>
            string.Equals(file.RelativePath, "addons/9to1_level_runtime/level_runtime.gd", StringComparison.Ordinal)) == true;
        Label("level-runtime-state", levelRuntimeReady ? "Scene runtime ready" : "Runtime not set up");
        _bindings.Set("Games.SceneDraftStateVisible", IsSceneSource && HasDirtySource);
        Label("scene-state", IsSceneSource && HasDirtySource ? "Unsaved" : "Saved scene source");
        Label("hierarchy-title", _activeView == "ui" ? "Elements" : "Scene Tree");
        var ready = _initialized && !_busy && !_loadingProject && !_retiring;
        // Entity-toolbar actions are selection-gated by PresentEntityToolbar
        // (delete only for a certifiable plain leaf); the generic ready loop
        // must not re-enable them behind that gate.
        foreach (var action in AuthoringActions.Where(x => x is not ("apply-transform" or "apply-hud" or "apply-property" or "apply-viewport" or "entity-source" or "add-component" or "assign-asset" or "attach-script" or "projection-perspective" or "projection-orthographic" or "entity-delete" or "entity-copy" or "entity-properties")))
            Enabled(action, ready && (action != "save-scene" || IsSceneSource && HasDirtySource && !IsPreview));
        Enabled("projection-perspective", ready && _activeView == "3d" && (_topProjection || _sceneViewport.Orthographic));
        Enabled("projection-orthographic", ready && _activeView == "3d" && (_topProjection || !_sceneViewport.Orthographic));
        PresentScenePicker();
        var assets = _project?.Files.Where(x => x.Kind is GodotFileKind.Asset or GodotFileKind.Resource or GodotFileKind.Script
            && (_contentsBrowser?.ShowGenerated == true || !IsGeneratedContentsFile(x))).Select(x => new FileChoice(x)).ToArray() ?? [];
        var selectedAsset = (Select("scene-assets").SelectedItem as FileChoice)?.File.RelativePath;
        Select("scene-assets").ItemsSource = assets;
        Select("scene-assets").SelectedItem = assets.FirstOrDefault(x => x.File.RelativePath == selectedAsset) ?? assets.FirstOrDefault();
        PresentAuthoringSelection(); PresentAuthoringInspector(); PresentAuthoringViewport();
        Enabled("preview-toggle", _enginePreview && _runner.IsRunning ? _runner.CanPause : ready);
        Enabled("preview-restart", ready || _ownedRunCancellation is not null);
        Enabled("stop-preview", ready || _ownedRunCancellation is not null);
        Enabled("focus-game", (_enginePreview && _runner.IsRunning || _authoringVisible && _authoringRunner?.IsRunning == true) && _embeddedHost.HasAttachedGame);
        CuiPropertyPresentation.Set(_controls["preview-toggle"], "Selected",
            _enginePreview && _runner.IsRunning, CuiPropertyLevel.Instance, "Games", order: 2);
        ToolTip.SetTip(_controls["preview-toggle"], _enginePreview && _runner.IsRunning
            ? (_runner.IsPaused ? "Resume the embedded game" : "Pause the embedded game")
            : "Play the saved scene in the embedded engine");
        if (_controls.TryGetValue("preview-toggle", out var toggleControl) && toggleControl is Button toggleButton
            && toggleButton.Content is Image toggleIcon)
        {
            var runningUnpaused = _enginePreview && _runner.IsRunning && !_runner.IsPaused;
            toggleIcon.Source = ResolveGamesAtlasIcon(runningUnpaused ? "icon:pause" : "icon:play", toggleIcon);
        }
        var savedHudUpdate = false;
        if (IsSceneSource && _sceneDocument is not null && !IsPreview)
        {
            try
            {
                var declaration = _sceneDocument.ReadCanonicalSavedHud();
                savedHudUpdate = declaration.SetupOperationId is null
                    && declaration.AssetPath == GamesPreparedStarterHudDraft.Asset;
            }
            catch (InvalidDataException) { savedHudUpdate = false; }
        }
        _bindings.Set("Games.CanUpdateSavedHud", savedHudUpdate);
        Label("saved-hud-state", savedHudUpdate
            ? "This scene plays the prepared starter HUD. If you edited its interface file, update the reference and Save scene before Play."
            : "");
        Enabled("update-saved-hud", ready && savedHudUpdate && IsSceneSource && !HasDirtySource && !IsPreview);
        Enabled("history-undo", ready && IsSceneSource && _undo.Count > 0 && !IsPreview);
        Enabled("history-redo", ready && IsSceneSource && _redo.Count > 0 && !IsPreview);
        Enabled("set-main-level", ready && IsSceneSource && !HasDirtySource && !IsPreview && !isMainLevel);
        Enabled("mark-level", ready && sceneMarkable && !_busy);
        Enabled("level-lighting", ready && IsSceneSource && !IsPreview);
        Enabled("apply-level-lighting", ready && IsSceneSource && !IsPreview);
        Enabled("setup-level-runtime", ready && _project is not null);
        Enabled("hierarchy-add", ready && IsSceneSource && !IsPreview);
        Enabled("hierarchy-search", ready && IsSceneSource);
        Enabled("asset-drawer-toggle", ready);
        Enabled("asset-drawer-close", ready);
        Enabled("asset-refresh", ready);
        Enabled("asset-add", ready && _project is not null && !HasDirtySource);
        Enabled("asset-import", ready && _project is not null && !HasDirtySource);
        Enabled("asset-search", ready);
        Enabled("asset-kind", ready);
        Enabled("asset-folders", ready);
        Enabled("asset-tiles", ready);
        Enabled("component-add-ui", ready && IsSceneSource && _activeView == "ui" && !IsPreview);
        SetComponentDialogHelp();
        var notices = _sceneDocument?.Warnings.Concat(_sceneDocument.Nodes.Where(x => x.TransformNotice is not null).Select(x => x.Name + ": " + x.TransformNotice)).Distinct().Take(4).ToArray() ?? [];
        var supportText = IsPreview ? PreviewSupportMessage()
            : string.Join(" ", notices.Concat(string.IsNullOrEmpty(_authoringNotice) ? [] : new[] { _authoringNotice }));
        Label("scene-support", supportText);
        _bindings.Set("Games.SceneSupportTip", supportText);
        PresentContentsStrip();
        PresentSceneTree();
        if (_cameraSettingsVisible) RefreshCameraAttachPaths();
        _embeddedHost.RefreshOverlayShape();
    }

    /// <summary>Present the Scene Tree in its live-viewport form: over the embedded engine's
    /// raised child the authored host is a real popup surface, because page content over that
    /// region is covered and hiding the engine would hide the game. Everywhere else the same
    /// host stays in its authored grid cell. The pin is only offered while floating, and the
    /// docked layout gives the hierarchy column back while the panel floats.</summary>
    private void PresentSceneTree()
    {
        var floating = IsAuthoring && ShowEditorTree && _sceneTreePopup is not null
            && (_enginePreview || _authoringVisible || _treeFloatTransient
                || _treePinned && WantsEngineAuthoring && HasNativeAuthoringPlatform);
        _bindings.Set("Games.SceneTreeFloating", floating);
        _bindings.Set("Games.SceneTreeLauncherColumn", _treeSide == "right" ? 2 : 0);
        _bindings.Set("Games.PropertiesLauncherColumn", _treeSide == "right" ? 0 : 2);
        CuiPropertyPresentation.Set(_controls["scene-tree-pin"], "Selected", _treePinned,
            CuiPropertyLevel.Instance, "Games", order: 2);
        ToolTip.SetTip(_controls["scene-tree-pin"], _treePinned
            ? "Unpin the floating Scene Tree" : "Keep the floating Scene Tree open");
        if (_sceneTreePopup is null) return;
        if (floating) _sceneTreePopup.Show(_treeSide, _hierarchyWidth);
        else _sceneTreePopup.Dismiss();
        if (floating && _sceneTreePopup.OpenFailed)
        {
            // The native popup surface refused to open over the embedded
            // child. The popup restored the authored host to its dock cell;
            // present docked instead of leaving the hierarchy column empty
            // for a panel nobody can see.
            floating = false;
            _bindings.Set("Games.SceneTreeFloating", false);
            Label("status", "The floating Scene Tree could not open over the game viewport; it stays docked beside it instead.");
        }
        if (floating == _treeFloating) return;
        _treeFloating = floating;
        LayoutAuthoring(IsNarrowLayout);
    }

    /// <summary>A click into the canvas or Escape closed an unpinned floating tree. Turning its
    /// launcher off keeps the panel closed until the owner opens it again; a close this page
    /// requested (leaving the scene, hiding the pane) never rewrites the launcher state.</summary>
    private void OnSceneTreeDismissed()
    {
        _treeFloatTransient = false;
        if (!_showOutliner) return;
        _showOutliner = false;
        _treeExplicit = true;
        _treeFloating = false;
        _bindings.Set("Games.Outliner", false);
        _bindings.Set("Games.SceneTreeFloating", false);
        LayoutAuthoring(IsNarrowLayout);
    }

    /// <summary>Every materialized authored control. While the Scene Tree floats it is a real
    /// platform popup and no longer a visual descendant of this page; callers that resolve
    /// authored controls by name include the SAME host rather than a second tree.</summary>
    internal IEnumerable<Control> AuthoredControls()
    {
        // A native popup surface re-parents the SAME authored host out of this page, so the
        // page's own tree no longer reaches it. Yield each control once even if the platform
        // hosts the popup inside the page (overlay fallback), so a lookup by name never
        // matches the same control twice.
        var seen = new HashSet<Control>(ReferenceEqualityComparer.Instance);
        foreach (var control in this.GetVisualDescendants().OfType<Control>())
            if (seen.Add(control)) yield return control;
        if (_sceneTreePopup is not { IsOpen: true } popup) yield break;
        if (seen.Add(popup.Host)) yield return popup.Host;
        foreach (var control in popup.Host.GetVisualDescendants().OfType<Control>())
            if (seen.Add(control)) yield return control;
    }

    /// <summary>Find an authored CUI control by its own id. It is the control the authored
    /// document created, not a copy, so moving it keeps its bindings and handlers.</summary>
    private Control? AuthoredControl(string name) => Content is not Control root ? null
        : root.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(control => control.Name == name);

    /// <summary>Persists the start-up world through the real project.godot writer,
    /// preserving conflict detection and everything else in the file. This is the
    /// explicit main-level choice, never a hidden change on selection.</summary>
    private async Task SetMainLevelAsync(CancellationToken token)
    {
        var project = Project();
        var scene = _sceneDocument?.SceneRelativePath
            ?? throw new InvalidOperationException("Open a scene before setting it as the main scene.");
        DemandSaved();
        if (!scene.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only a text scene can be the main scene.");
        // Install the trusted level runtime before marking or writing the startup
        // setting. Level.Load is the game-facing transition contract, and a
        // conflicting Level autoload must refuse the whole operation before any
        // scene or project.godot change is published.
        await EnsureLevelRuntimeAsync(project.Root, token);
        // Classify the scene as a level first. The project.godot startup setting is
        // only written after that succeeds, so a refused scene write cannot leave a
        // main-level setting pointing at a scene that was never marked.
        var source = _source;
        if (source is not null && string.Equals(source.RelativePath, scene, StringComparison.Ordinal))
        {
            var current = Input("source").Text ?? "";
            var document = GodotSceneDocument.Parse(project.Root, scene, current);
            var marked = document.MarkAsLevel(current);
            if (!string.Equals(marked, current, StringComparison.Ordinal))
            {
                var markedSource = await _workspace.SaveAsync(project.Root, source, marked, token);
                _source = markedSource;
                AssignSource();
                PresentSourceContext(markedSource.RelativePath, markedSource.Text);
            }
        }
        var config = await _workspace.ReadAsync(project.Root, "project.godot", token);
        var lines = config.Text.Replace("\r\n", "\n").Split('\n').ToList();
        var setting = "run/main_scene=\"res://" + scene + "\"";
        var application = lines.FindIndex(line => line.Trim() == "[application]");
        if (application < 0)
        {
            application = lines.FindIndex(line => line.TrimStart().StartsWith("[", StringComparison.Ordinal));
            if (application < 0) application = lines.Count;
            lines.Insert(application, "[application]");
        }
        var end = lines.FindIndex(application + 1, line => line.TrimStart().StartsWith("[", StringComparison.Ordinal));
        if (end < 0) end = lines.Count;
        var existing = lines.FindIndex(application + 1, line => line.TrimStart().StartsWith("run/main_scene=", StringComparison.Ordinal));
        if (existing >= 0 && existing < end) lines[existing] = setting;
        else lines.Insert(Math.Min(application + 1, end), setting);
        var updated = string.Join('\n', lines);
        if (!updated.EndsWith('\n')) updated += "\n";
        var saved = await _workspace.SaveAsync(project.Root, config, updated, token);
        var refreshed = await _workspace.OpenAsync(project.Root, token);
        _project = refreshed;
        RememberSceneLevel(_project, scene, _source?.Text ?? "");
        Label("status", "Set " + scene + " as the main scene. The game engine now starts this scene; other project settings were preserved.");
        PresentFiles(); PresentContentsFolders(); PresentAuthoring(); PresentBrowsing();
    }

    /// <summary>Classifies an imported engine scene as a playable 9to1 level as an
    /// explicit, reversible draft edit. Only the scene root metadata changes; the
    /// scene's nodes, resources, references and engine format stay byte-equivalent,
    /// and the owner still chooses when to save the scene.</summary>
    private void MarkLevelDraft()
    {
        if (IsPreview) throw new InvalidOperationException("Return to scene authoring before making this scene playable.");
        if (!IsSceneSource || _sceneDocument is not { IsEditable: true })
            throw new InvalidOperationException("Open the scene's source before making it playable.");
        var document = GodotSceneDocument.Parse(Project().Root, _sceneDocument.SceneRelativePath, Input("source").Text ?? "");
        if (GodotLevelStyle.IsLevel(document))
        { Label("status", "The open scene is already playable."); return; }
        var previous = Input("source").Text ?? "";
        var marked = document.MarkAsLevel(previous);
        if (string.Equals(marked, previous, StringComparison.Ordinal))
        { Label("status", "The open scene is already playable."); return; }
        PushUndo(previous, "mark-level");
        Input("source").Text = marked;
        UpdateAuthoringDocument();
        PresentAuthoring(); PresentSource();
        Label("status", "Classified " + _sceneDocument.SceneRelativePath
            + " as playable in the scene draft. Its contents and references are unchanged; save scene to publish it.");
    }

    /// <summary>Persists a level's lighting style on the scene root and makes sure the
    /// trusted runtime is installed, so the saved choice affects actual play and
    /// export. The scene itself remains the source of truth; only root metadata is
    /// drafted, and the owner still saves explicitly.</summary>
    private async Task ApplyLevelLightingAsync(CancellationToken token)
    {
        if (IsPreview) throw new InvalidOperationException("Return to scene authoring before changing scene lighting.");
        if (!IsSceneSource || _sceneDocument is not { IsEditable: true })
            throw new InvalidOperationException("Open the level's scene source before changing its lighting style.");
        var requested = LevelLightingChoice(Select("level-lighting").SelectedItem as string);
        var project = Project();
        // The scene metadata is meaningful only when the runtime that reads it is
        // present. Install first so a failure cannot leave a Lit-looking draft that
        // would not change play or export.
        await EnsureLevelRuntimeAsync(project.Root, token);
        var current = GodotSceneDocument.Parse(project.Root, _sceneDocument.SceneRelativePath, Input("source").Text ?? "");
        var previous = Input("source").Text ?? "";
        var replacement = current.SetLevelLightingStyle(current.SourceText, requested);
        if (!string.Equals(replacement, previous, StringComparison.Ordinal))
        {
            PushUndo(previous, "level-lighting");
            Input("source").Text = replacement;
            UpdateAuthoringDocument();
        }
        await RefreshFilesAsync(token);
        PresentAuthoring(); PresentSource();
        Label("status", "Scene lighting set to " + GodotLevelStyle.Label(requested)
            + " in the scene draft. Save scene to publish it; the scene runtime applies it in play and export.");
    }

    /// <summary>Explicit installation of the trusted level runtime. It provides the
    /// documented Level.Load API and applies the saved lighting style at runtime;
    /// an existing different script or conflicting autoload is refused, not replaced.</summary>
    private async Task SetUpLevelRuntimeAsync(CancellationToken token)
    {
        var project = Project();
        var installer = _workspace as IGodotLevelRuntimeInstaller
            ?? throw new InvalidOperationException("This project provider cannot install the scene runtime.");
        var result = await installer.EnsureLevelRuntimeAsync(project.Root, token);
        await RefreshFilesAsync(token);
        PresentFiles(); PresentContentsFolders(); PresentAuthoring();
        Label("status", result.ScriptCreated || result.ProjectUpdated
            ? "Installed the scene runtime. Level transitions are available in play and export."
            : "The level runtime is already installed and up to date.");
    }

    private async Task<GodotLevelRuntimeSnapshot> EnsureLevelRuntimeAsync(string root, CancellationToken token)
    {
        var installer = _workspace as IGodotLevelRuntimeInstaller
            ?? throw new InvalidOperationException("This project provider cannot install the scene runtime required for Lit levels.");
        return await installer.EnsureLevelRuntimeAsync(root, token);
    }

    private double EffectiveAssetDrawerHeight => IsNarrowLayout && Bounds.Height > 0
        ? Math.Min(_assetDrawerHeight, Math.Clamp(Bounds.Height * .19, 120, 165))
        : _assetDrawerHeight;

    private void LayoutAuthoring(bool narrow)
    {
        // Narrow windows stack the same three panes instead of dropping them, so the
        // hierarchy and inspector stay reachable while their own scroll regions persist.
        // The stacked rows share the editor height proportionally: fixed 210/232 rows
        // consumed the whole editor on a 720-DIP window and collapsed the viewport to
        // zero. The viewport keeps the largest share at every height, and the panes
        // shrink with their own scrolling instead of being clipped by an overflowing
        // row set.
        _bindings.Set("Games.WideLayout", !narrow);
        _bindings.Set("Games.ViewportColumnSpan", 1);
        // A floating Scene Tree is no longer docked in the editor grid: its column hands the
        // space to the live viewport, which is the point of floating it over the game.
        var showTree = ShowEditorTree && !_treeFloating;
        // The splitter belongs to the docked column only. A floating tree is not in the grid,
        // so its resize handle must not paint over the viewport's edge.
        _bindings.Set("Games.HierarchyResizeVisible", showTree && !narrow);
        if (narrow && Bounds.Width >= 700 && showTree && ShowEditorDetails && !_maximisedViewport)
        {
            // At laptop widths stack the viewport above a single, taller row
            // shared by the tree and inspector. Very narrow windows still stack.
            _bindings.Set("Games.SceneColumns", "42fr 6 58fr");
            _bindings.Set("Games.SceneRows", "55fr 45fr");
            _bindings.Set("Games.ViewportRow", 0); _bindings.Set("Games.ViewportColumn", 0);
            _bindings.Set("Games.ViewportColumnSpan", 3);
            _bindings.Set("Games.HierarchyRow", 1); _bindings.Set("Games.HierarchyColumn", 0);
            _bindings.Set("Games.InspectorRow", 1); _bindings.Set("Games.InspectorColumn", 2);
        }
        else if (narrow)
        {
            // A collapsed pane must hand its row back to the viewport; a static
            // three-row split would otherwise leave an empty band under the viewport.
            var stacked = _maximisedViewport ? "1fr 0 0"
                : showTree && ShowEditorDetails ? "42fr 34fr 24fr"
                : showTree ? "70fr 30fr 0"
                : ShowEditorDetails ? "70fr 0 30fr"
                : "1fr 0 0";
            _bindings.Set("Games.SceneColumns", "1fr");
            _bindings.Set("Games.SceneRows", stacked);
            _bindings.Set("Games.HierarchyRow", 1); _bindings.Set("Games.HierarchyColumn", 0);
            _bindings.Set("Games.ViewportRow", 0); _bindings.Set("Games.ViewportColumn", 0);
            _bindings.Set("Games.InspectorRow", 2); _bindings.Set("Games.InspectorColumn", 0);
        }
        else
        {
            var hierarchy = showTree ? Math.Clamp((int)_hierarchyWidth, 170, 460) + " 4 " : "0 0 ";
            var inspector = ShowEditorDetails ? " 4 " + Math.Clamp((int)_inspectorWidth, 300, 520) : " 0 0";
            _bindings.Set("Games.SceneColumns", hierarchy + "1fr" + inspector);
            _bindings.Set("Games.SceneRows", "1fr");
            _bindings.Set("Games.HierarchyRow", 0); _bindings.Set("Games.HierarchyColumn", 0);
            _bindings.Set("Games.ViewportRow", 0); _bindings.Set("Games.ViewportColumn", 2);
            _bindings.Set("Games.InspectorRow", 0); _bindings.Set("Games.InspectorColumn", 4);
        }
        _bindings.Set("Games.AssetColumns", _project is null ? "1fr" : narrow ? "220 1fr" : "260 1fr");
        _bindings.Set("Games.ContentsColumn", _project is null ? 0 : 1);
        _bindings.Set("Games.AssetDrawerHeight", EffectiveAssetDrawerHeight);
    }
    private void ResetAuthoring()
    {
        _sceneDocument = null; _selectedSceneNode = null; _inspectorIdentity = null; _hudBaseline = null; _scenePickerSourceKey = null;
        _previewDocument = null; _leavePreviewAfterEngine = false;
        SetWorkspaceView("development");
    }
}
