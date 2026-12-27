using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Vector = Avalonia.Vector;

namespace Haven.Desktop.Views.Pages.Games;

internal enum GamesSceneViewKind { Perspective3D, Top2D, Hud }
internal enum GamesSceneTool { Select, Move, Rotate, Scale, Pan }
internal enum GamesPrimitiveKind { Marker, Box, Sphere, Capsule, Cylinder, Plane, Quad }

/// <summary>Authored scene data, never sample geometry. Matrices use row vectors and
/// world = local * parentWorld. RotationDegrees is Godot's default YXZ Euler order.
/// HudBounds/HudClipBounds are resolved canvas coordinates, including ancestor offsets.</summary>
internal sealed record GamesViewportNode(
    string NodePath, string Name, string Type,
    Vector3 Position, Vector3 RotationDegrees, Vector3 Scale,
    Matrix4x4 WorldTransform, Matrix4x4 ParentWorldTransform,
    GamesPrimitiveKind Primitive = GamesPrimitiveKind.Marker,
    Vector3? MeshSize = null, Rect? HudBounds = null, string? HudText = null,
    bool CanTransform = true, bool Is2D = false, Vector3 MeshCenterOffset = default,
    double? TopRadius = null, double? BottomRadius = null, int PlaneOrientation = 1,
    Rect? HudClipBounds = null, bool CanRotateScale = true, Size? HudMinimumSize = null)
{
    public Vector3 WorldPosition => new(WorldTransform.M41, WorldTransform.M42, WorldTransform.M43);
}

internal sealed class GamesViewportSelectionEventArgs(string? nodePath) : EventArgs
{
    public string? NodePath { get; } = nodePath;
}

internal sealed class GamesViewportTransformEventArgs(string nodePath, Vector3 position,
    Vector3 rotationDegrees, Vector3 scale, Rect? hudBounds = null) : EventArgs
{
    public string NodePath { get; } = nodePath;
    public Vector3 Position { get; } = position;
    public Vector3 RotationDegrees { get; } = rotationDegrees;
    public Vector3 Scale { get; } = scale;
    public Rect? HudBounds { get; } = hudBounds;
}

/// <summary>A native, theme-backed authoring viewport. It draws declared primitive
/// wireframes, node origins and resolved Control bounds. It neither executes a scene
/// nor writes source files. A completed gesture proposes one edit to the owning page;
/// Escape/capture loss discards it. Runtime rendering belongs to the separate engine host.</summary>
internal sealed class GamesSceneViewport : Control
{
    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<GamesSceneViewport, IBrush?>(nameof(Background));
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<GamesSceneViewport, IBrush?>(nameof(Foreground));
    public static readonly StyledProperty<IBrush?> AccentProperty =
        AvaloniaProperty.Register<GamesSceneViewport, IBrush?>(nameof(Accent));
    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<GamesSceneViewport, IBrush?>(nameof(GridBrush));
    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public IBrush? GridBrush { get => GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    private const int MaximumNodes = 2048;
    private const double FieldOfView = Math.PI / 4;
    private const double MinimumScale = 0.001;
    private const double MaximumScale = 10000;
    private IReadOnlyList<GamesViewportNode> _nodes = Array.Empty<GamesViewportNode>();
    private int _omitted;
    private string? _selectedPath;
    private GamesSceneViewKind _viewKind;
    private bool _orthographic;
    private GamesSceneTool _tool;
    private bool _showHudOverlay;
    private Size _hudCanvasSize = new(1152, 648);
    private bool _needsFit = true;
    private Vector3 _target;
    private double _distance = 16;
    private double _yaw = 0.65;
    private double _pitch = 0.55;
    private double _pixelsPerUnit = 32;
    private double _hudZoom = 1;
    private Vector _pan;
    private Matrix4x4 _viewProjection;
    private Vector3 _cameraRight;
    private Vector3 _cameraUp;
    private enum DragKind { None, Pan, Orbit, Transform, ResizeHud }
    private DragKind _drag;
    internal enum MoveSpace { View, Ground, X, Y, Z }
    internal MoveSpace MoveConstraint { get; set; }
    internal bool CanConstrainMove(string? path) =>
        ViewKind == GamesSceneViewKind.Perspective3D &&
        _nodes.Any(n => n.NodePath == path && !n.Is2D && n.HudBounds is null && n.CanTransform);
    private MoveSpace _dragMoveConstraint;
    private Matrix4x4 _dragProjection;
    private Rect _dragArea;
    private Vector _dragPan;

    private IPointer? _pointer;
    private Point _dragStart;
    private Point _lastPointer;
    private GamesViewportNode? _dragNode;
    private int _resizeCorner;
    private GamesViewportTransformEventArgs? _proposal;
    private enum GizmoKind { None, MoveAxis, MoveFree, Rotate, ScaleAxis, ScaleUniform, ScaleHandle }
    private GizmoKind _gizmo;
    private Vector3 _gizmoAxis;
    private int _gizmoHandle;
    private double _gizmoSign = 1;
    private double _gizmoStartAngle;
    private double _gizmoAngleDegrees;
    private Rect _gizmoBounds;
    private Vector3 _gizmoOrigScale;
    private string? _selectionBeforeDrag;
    private string? _interactionStatus;

    internal bool Immersive { get; set; }
    public GamesSceneViewport()
    {
        Focusable = true;
        ClipToBounds = true;
        MinHeight = 240;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        AutomationProperties.SetHelpText(this,
            "Scene authoring viewport. Arrow keys select nodes; Shift and arrows move the selected node. " +
            "F frames the selection. Plus and minus zoom. Middle drag pans; right drag orbits in 3D. " +
            "Escape cancels a transform. Changes are proposed to the scene editor and require saving.");
        UpdateAccessibleName();
    }

    public IReadOnlyList<GamesViewportNode> Nodes
    {
        get => _nodes;
        set
        {
            var source = value ?? Array.Empty<GamesViewportNode>();
            var wasEmpty = _nodes.Count == 0;
            var paths = new HashSet<string>(StringComparer.Ordinal);
            _nodes = source.Take(MaximumNodes).Where(n => IsValidNode(n) && paths.Add(n.NodePath)).ToArray();
            _omitted = Math.Max(0, source.Count - _nodes.Count);
            CancelDrag(); // An external source refresh invalidates any unfinished proposal.
            if (wasEmpty && _nodes.Count > 0) _needsFit = true;
            if (_selectedPath is not null && !_nodes.Any(n => n.NodePath == _selectedPath)) _selectedPath = null;
            UpdateAccessibleName();
            InvalidateVisual();
        }
    }

    public string? SelectedPath
    {
        get => _selectedPath;
        set
        {
            if (_selectedPath == value) return;
            CancelDrag();
            _selectedPath = value;
            UpdateAccessibleName();
            InvalidateVisual();
            RaiseViewChanged();
        }
    }

    private Point? _assetPlacementPoint;

    /// <summary>Viewport-space point of an in-flight asset drag placement
    /// preview (Games V3.1 §9), or null when no drag is over the viewport.</summary>
    public Point? AssetPlacementPoint
    {
        get => _assetPlacementPoint;
        set
        {
            if (_assetPlacementPoint == value) return;
            _assetPlacementPoint = value;
            InvalidateVisual();
        }
    }

    public string? AssetPlacementLabel { get; set; }

    public GamesSceneViewKind ViewKind
    {
        get => _viewKind;
        set
        {
            if (_viewKind == value) return;
            CancelDrag(); _viewKind = value; _needsFit = true;
            UpdateAccessibleName(); InvalidateVisual();
        }
    }

    public bool Orthographic
    {
        get => _orthographic;
        set
        {
            if (_orthographic == value) return;
            _orthographic = value;
            UpdateProjection();
            UpdateAccessibleName();
            InvalidateVisual();
        }
    }

    public GamesSceneTool Tool
    {
        get => _tool;
        set { if (_tool == value) return; CancelDrag(); _tool = value; InvalidateVisual(); }
    }

    /// <summary>Per-mode snapping configurations (Games V3.1 §4). Drag deltas
    /// are quantised from the original transformation when the active mode's
    /// configuration is enabled; the axis constraint applies before quantising.</summary>
    public GamesSnapSettings SnapSettings { get; set; } = new();

    /// <summary>Editor-camera movement speed multiplier for pan/orbit drags
    /// (Games V3.1 §10). Stored separately from gameplay camera state.</summary>
    public double CameraSpeed
    {
        get => _cameraSpeed;
        set => _cameraSpeed = double.IsFinite(value) ? Math.Clamp(value, 0.1, 5) : 1;
    }
    private double _cameraSpeed = 1;

    /// <summary>Perspective editor-camera field of view in degrees.
    /// Ignored by orthographic/2D projections.</summary>
    public double FieldOfViewDegrees
    {
        get => _fieldOfViewDegrees;
        set => _fieldOfViewDegrees = double.IsFinite(value) ? Math.Clamp(value, 10, 120) : 45;
    }
    private double _fieldOfViewDegrees = 45;

    /// <summary>Entity the editor camera follows (attachment), or null.
    /// Following never modifies any gameplay camera.</summary>
    public string? FollowNodePath { get; set; }

    public void ResetCamera()
    {
        CancelDrag();
        _pan = default; _yaw = 0.65; _pitch = 0.55;
        _cameraSpeed = 1; _fieldOfViewDegrees = 45; FollowNodePath = null;
        FitToSceneCore();
        InvalidateVisual();
        RaiseViewChanged();
    }

    public bool ShowHudOverlay
    {
        get => _showHudOverlay;
        set { if (_showHudOverlay == value) return; _showHudOverlay = value; InvalidateVisual(); }
    }

    /// <summary>The project's authored viewport size, supplied by its owner. The
    /// initial value is an explicitly labelled authoring canvas until configured.</summary>
    public Size HudCanvasSize
    {
        get => _hudCanvasSize;
        set
        {
            if (!double.IsFinite(value.Width) || !double.IsFinite(value.Height) || value.Width <= 0 || value.Height <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), "A finite positive canvas size is required.");
            if (_hudCanvasSize == value) return;
            _hudCanvasSize = value; InvalidateVisual();
        }
    }

    public event EventHandler<GamesViewportSelectionEventArgs>? SelectionChanged;
    /// <summary>Raised when camera, selection or bounds change so hosts can
    /// reposition selection-anchored overlays (entity toolbar).</summary>
    internal event EventHandler? ViewChanged;
    internal void RaiseViewChanged() => ViewChanged?.Invoke(this, EventArgs.Empty);
    public event EventHandler<GamesViewportTransformEventArgs>? TransformProposed;

    /// <summary>Explicit selection from a pointer/keyboard/hierarchy action. Assigning
    /// SelectedPath instead synchronises an existing selection without raising an event.</summary>
    public void SelectNode(string? nodePath)
    {
        if (nodePath is not null && !_nodes.Any(n => n.NodePath == nodePath)) return;
        if (SelectedPath == nodePath) return;
        SelectedPath = nodePath;
        SelectionChanged?.Invoke(this, new(nodePath));
        RaiseViewChanged();
    }

    public void FitToScene(bool selectedOnly = false)
    {
        CancelDrag();
        FitToSceneCore(selectedOnly);
        InvalidateVisual();
        RaiseViewChanged();
    }

    private void FitToSceneCore(bool selectedOnly = false)
    {
        var area = DrawingArea;
        if (area.Width < 1 || area.Height < 1) { _needsFit = true; return; }
        _pan = default; _hudZoom = 1;
        var candidates = SceneNodes().Where(n => !selectedOnly || n.NodePath == SelectedPath).ToArray();
        if (candidates.Length > 0)
        {
            var min = new Vector3(float.PositiveInfinity); var max = new Vector3(float.NegativeInfinity);
            foreach (var node in candidates)
                foreach (var point in WorldBounds(node)) { min = Vector3.Min(min, point); max = Vector3.Max(max, point); }
            _target = (min + max) / 2;
            var size = max - min;
            var radius = Math.Max(0.5, size.Length() / 2d);
            _distance = Math.Clamp(radius / Math.Sin(FieldOfViewDegrees * Math.PI / 360) * 1.35, 0.1, 1e10);
            var vertical = IsCanvas2D ? size.Y : size.Z;
            _pixelsPerUnit = Math.Clamp(Math.Min(area.Width / Math.Max(1, size.X * 1.4),
                area.Height / Math.Max(1, vertical * 1.4)), 0.0000001, 10000);
            // A single origin marker must not become a huge empty close-up.
            if (size.LengthSquared() < 0.0001f) _pixelsPerUnit = IsCanvas2D ? 1 : 40;
        }
        _needsFit = false;
        UpdateProjection();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == BackgroundProperty ||
            change.Property == ForegroundProperty || change.Property == AccentProperty || change.Property == GridBrushProperty ||
            change.Property == IsFocusedProperty) InvalidateVisual();
    }

    private Rect DrawingArea => new(12, 42, Math.Max(0, Bounds.Width - 24), Math.Max(0, Bounds.Height - 76));
    private bool IsCanvas2D => _nodes.Any(n => n.HudBounds is null && n.Is2D) &&
        !_nodes.Any(n => n.HudBounds is null && !n.Is2D && n.Primitive != GamesPrimitiveKind.Marker);
    private IEnumerable<GamesViewportNode> SceneNodes() => _nodes.Where(n => n.HudBounds is null &&
        (ViewKind != GamesSceneViewKind.Perspective3D || !n.Is2D) && ViewKind != GamesSceneViewKind.Hud);
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static bool Finite(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);
    private static bool Finite(Rect r) => double.IsFinite(r.X) && double.IsFinite(r.Y) &&
        double.IsFinite(r.Width) && double.IsFinite(r.Height) && r.Width >= 0 && r.Height >= 0;
    private static bool IsValidNode(GamesViewportNode n) => n is not null &&
        !string.IsNullOrWhiteSpace(n.NodePath) && n.NodePath.Length <= 4096 &&
        Finite(n.Position) && Finite(n.RotationDegrees) && Finite(n.Scale) &&
        Finite(n.WorldTransform) && Finite(n.ParentWorldTransform) && Finite(n.MeshCenterOffset) &&
        (n.HudBounds is null || Finite(n.HudBounds.Value)) && (n.HudClipBounds is null || Finite(n.HudClipBounds.Value));

    private void PrepareProjection()
    {
        // Rendering may calculate its initial camera, but must never invalidate
        // another render or change pointer capture from inside the render pass.
        if (_needsFit) FitToSceneCore();
        if (FollowNodePath is { } follow && _nodes.FirstOrDefault(n => n.NodePath == follow) is { } followed)
            _target = followed.WorldPosition;
        UpdateProjection();
    }

    private void UpdateProjection()
    {
        var offset = new Vector3((float)(Math.Sin(_yaw) * Math.Cos(_pitch)), (float)Math.Sin(_pitch),
            (float)(Math.Cos(_yaw) * Math.Cos(_pitch)));
        var camera = _target + offset * (float)_distance;
        var forward = -offset;
        _cameraRight = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        _cameraUp = Vector3.Normalize(Vector3.Cross(_cameraRight, forward));
        var near = (float)Math.Max(0.001, _distance / 10000);
        var far = (float)Math.Max(10000, _distance * 100);
        var aspect = (float)Math.Max(0.01, DrawingArea.Width / Math.Max(1, DrawingArea.Height));
        var projection = _orthographic && ViewKind == GamesSceneViewKind.Perspective3D
            ? Matrix4x4.CreateOrthographic((float)Math.Max(0.01, _distance * 0.9),
                (float)Math.Max(0.01, _distance * 0.9 / aspect), near, far)
            : Matrix4x4.CreatePerspectiveFieldOfView((float)(FieldOfViewDegrees * Math.PI / 180), aspect, near, far);
        _viewProjection = Matrix4x4.CreateLookAt(camera, _target, Vector3.UnitY) * projection;
    }

    private bool Project(Vector3 world, bool is2D, out Point point, out double depth)
    {
        var area = DrawingArea;
        if (ViewKind != GamesSceneViewKind.Perspective3D)
        {
            var y = is2D ? world.Y - _target.Y : world.Z - _target.Z;
            point = new(area.Center.X + _pan.X + (world.X - _target.X) * _pixelsPerUnit,
                area.Center.Y + _pan.Y + y * _pixelsPerUnit);
            depth = is2D ? -world.Z : -world.Y;
            return double.IsFinite(point.X) && double.IsFinite(point.Y);
        }
        var clip = Vector4.Transform(new Vector4(world, 1), _viewProjection);
        depth = clip.W;
        if (!float.IsFinite(clip.W) || clip.W <= 0.001f || clip.Z < 0)
        { point = default; return false; }
        point = new(area.Center.X + _pan.X + clip.X / clip.W * area.Width / 2,
            area.Center.Y + _pan.Y - clip.Y / clip.W * area.Height / 2);
        return double.IsFinite(point.X) && double.IsFinite(point.Y) && Math.Abs(point.X) < 1e9 && Math.Abs(point.Y) < 1e9;
    }

    internal bool TryGetNodeScreenPoint(string nodePath, out Point point)
    {
        PrepareProjection();
        var node = _nodes.FirstOrDefault(n => n.NodePath == nodePath);
        if (node is null) { point = default; return false; }
        if (node.HudBounds is { } hud && (ViewKind == GamesSceneViewKind.Hud || ShowHudOverlay))
        { point = HudToScreen(hud).Center; return true; }
        return Project(node.WorldPosition, node.Is2D, out point, out _);
    }

    /// <summary>Inverse of the projection used for node placement: the world
    /// point on the editing plane (2D: X/Y at Z=0; 3D: ground plane Y=0)
    /// under a viewport-space pointer point. False in the HUD view, where
    /// placement is canvas-space instead of scene-space.</summary>
    internal bool TryScreenToWorld(Point screen, bool twoDimensional, out Vector3 world)
    {
        PrepareProjection();
        world = default;
        if (ViewKind == GamesSceneViewKind.Hud || !DrawingArea.Contains(screen)
            || !double.IsFinite(screen.X) || !double.IsFinite(screen.Y)) return false;
        var area = DrawingArea;
        if (ViewKind != GamesSceneViewKind.Perspective3D)
        {
            var dx = (screen.X - area.Center.X - _pan.X) / Math.Max(1e-10, _pixelsPerUnit);
            var dy = (screen.Y - area.Center.Y - _pan.Y) / Math.Max(1e-10, _pixelsPerUnit);
            world = twoDimensional
                ? new Vector3((float)(_target.X + dx), (float)(_target.Y + dy), 0)
                : new Vector3((float)(_target.X + dx), 0, (float)(_target.Z + dy));
            return Finite(world);
        }
        if (!Matrix4x4.Invert(_viewProjection, out var inverse)) return false;
        var ndcX = (screen.X - area.Center.X - _pan.X) / Math.Max(1, area.Width / 2);
        var ndcY = -(screen.Y - area.Center.Y - _pan.Y) / Math.Max(1, area.Height / 2);
        var nearPoint = Vector4.Transform(new Vector4((float)ndcX, (float)ndcY, -1, 1), inverse);
        var farPoint = Vector4.Transform(new Vector4((float)ndcX, (float)ndcY, 1, 1), inverse);
        if (Math.Abs(nearPoint.W) < 1e-9 || Math.Abs(farPoint.W) < 1e-9) return false;
        var from = new Vector3(nearPoint.X, nearPoint.Y, nearPoint.Z) / nearPoint.W;
        var to = new Vector3(farPoint.X, farPoint.Y, farPoint.Z) / farPoint.W;
        var direction = to - from;
        if (!Finite(direction) || Math.Abs(direction.Y) < 1e-9) return false;
        var t = -from.Y / direction.Y;
        if (!double.IsFinite(t) || t < 0) return false;
        world = from + direction * (float)t;
        return Finite(world);
    }

    internal bool TryWorldToScreen(Vector3 world, bool twoDimensional, out Point point)
    {
        PrepareProjection();
        return Project(world, twoDimensional, out point, out _) && DrawingArea.Contains(point);
    }

    internal bool TryGetHudScreenBounds(string nodePath, out Rect bounds)
    {
        PrepareProjection();
        var node = _nodes.FirstOrDefault(n => n.NodePath == nodePath);
        if (ViewKind == GamesSceneViewKind.Hud && node?.HudBounds is { } hud)
        { bounds = HudToScreen(hud); return true; }
        bounds = default; return false;
    }

    /// <summary>Projected bounds of the selected entity in this control's
    /// coordinates (Games V3.1 entity-toolbar anchor). False when nothing
    /// is selected or the bounds do not intersect the drawing area.</summary>
    internal bool TryGetSelectedBounds(out Rect bounds)
    {
        bounds = default;
        var node = _nodes.FirstOrDefault(n => n.NodePath == SelectedPath);
        if (node is null) return false;
        PrepareProjection();
        if (node.HudBounds is { } hud && (ViewKind == GamesSceneViewKind.Hud || ShowHudOverlay))
        {
            bounds = HudToScreen(hud).Intersect(DrawingArea);
            return bounds.Width > 0 && bounds.Height > 0;
        }
        if (node.HudBounds is not null) return false;
        var points = new List<Point>();
        foreach (var corner in WorldBounds(node))
        {
            if (Project(corner, node.Is2D, out var projected, out _)) points.Add(projected);
        }
        if (points.Count == 0) return false;
        var minX = points.Min(p => p.X); var maxX = points.Max(p => p.X);
        var minY = points.Min(p => p.Y); var maxY = points.Max(p => p.Y);
        bounds = new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
        return bounds.Intersects(DrawingArea) && (bounds = bounds.Intersect(DrawingArea)).Width > 0;
    }

    internal bool TryGetHudCanvasPoint(Point point, out Point canvasPoint)
    {
        PrepareProjection();
        var rectangle = HudToScreen(new Rect(default(Point), HudCanvasSize));
        if (ViewKind != GamesSceneViewKind.Hud || !rectangle.Contains(point) || HudScale <= 0)
        { canvasPoint = default; return false; }
        canvasPoint = new((point.X - rectangle.X) / HudScale, (point.Y - rectangle.Y) / HudScale);
        return true;
    }

    private Rect HudFrame
    {
        get
        {
            var area = DrawingArea;
            var scale = Math.Min(area.Width / HudCanvasSize.Width, area.Height / HudCanvasSize.Height) *
                (ViewKind == GamesSceneViewKind.Hud ? _hudZoom : 1);
            var size = new Size(HudCanvasSize.Width * scale, HudCanvasSize.Height * scale);
            var pan = ViewKind == GamesSceneViewKind.Hud ? _pan : default;
            return new(area.Center.X + pan.X - size.Width / 2, area.Center.Y + pan.Y - size.Height / 2, size.Width, size.Height);
        }
    }
    private double HudScale => HudFrame.Width / HudCanvasSize.Width;
    private Rect HudToScreen(Rect r)
    {
        var frame = HudFrame; var scale = frame.Width / HudCanvasSize.Width;
        return new(frame.X + r.X * scale, frame.Y + r.Y * scale, r.Width * scale, r.Height * scale);
    }
    private Rect HudVisibleRect(GamesViewportNode node)
    {
        var bounds = HudToScreen(node.HudBounds!.Value).Intersect(HudFrame).Intersect(DrawingArea);
        return node.HudClipBounds is { } clip ? bounds.Intersect(HudToScreen(clip)) : bounds;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        PrepareProjection();
        var light = ActualThemeVariant == ThemeVariant.Light;
        var ink = Foreground ?? Brush("CuiTextBrush", light ? Brushes.Black : Brushes.White);
        // The scene is an editing surface, not a page background: a saturated
        // theme workspace behind the grid makes geometry and selection hard to
        // judge. Keep a distinct neutral surface per light/dark appearance; a
        // host may still supply an explicit viewport Background.
        var background = ResolveSurfaceBrush(ActualThemeVariant);
        var accent = Accent ?? Brush("CuiFocusBrush", Brush("CuiAccentPrimaryBrush", ink));
        var grid = GridBrush ?? Brush("CuiTextSoftBrush", ink);
        using var overallClip = context.PushClip(new Rect(Bounds.Size));
        context.DrawRectangle(background, null, new Rect(Bounds.Size));
        var title = ViewKind switch
        {
            GamesSceneViewKind.Perspective3D => "3D · authored scene",
            GamesSceneViewKind.Top2D => IsCanvas2D ? "2D · canvas X/Y" : "2D · top X/Z",
            _ => $"UI · {HudCanvasSize.Width:0} × {HudCanvasSize.Height:0} canvas"
        };
        if (!Immersive) DrawText(context, title, new(14, 12), ink, 13, Math.Max(0, Bounds.Width - 28));
        var area = DrawingArea;
        using (context.PushClip(area))
        {
            if (ViewKind != GamesSceneViewKind.Hud)
            {
                DrawGrid(context, grid, accent);
                var scene = SceneNodes().Select(PreviewNode).Select(n =>
                    (Node: n, Depth: Project(n.WorldPosition, n.Is2D, out _, out var d) ? d : double.PositiveInfinity))
                    .OrderByDescending(n => n.Depth).ToArray();
                var labelAnchors = new List<Point>();
                foreach (var entry in scene) DrawNode(context, entry.Node, ink, accent, scene.Length <= 40, labelAnchors);
            }
            if (ViewKind == GamesSceneViewKind.Hud || ShowHudOverlay) DrawHud(context, ink, accent, background);
            if (AssetPlacementPoint is { } placement && area.Contains(placement))
            {
                var previewRect = new Rect(placement.X - 28, placement.Y - 20, 56, 40);
                var previewPen = new Pen(accent, 1.5)
                { DashStyle = new DashStyle(new double[] { 6, 4 }, 0) };
                context.DrawRectangle(null, previewPen, previewRect);
                context.DrawEllipse(accent, null, placement, 3, 3);
                if (!string.IsNullOrWhiteSpace(AssetPlacementLabel))
                    DrawText(context, AssetPlacementLabel, new(previewRect.X, previewRect.Bottom + 4), accent, 11,
                        Math.Max(0, area.Right - previewRect.X));
            }
            DrawGizmos(context, ink, accent);
            var relevant = ViewKind == GamesSceneViewKind.Hud ? _nodes.Count(n => n.HudBounds is not null) : SceneNodes().Count();
            if (relevant == 0)
                DrawText(context, ViewKind == GamesSceneViewKind.Hud ? "No resolved UI bounds in this scene." :
                    "No visible spatial nodes in this scene.", new(area.X + 20, area.Center.Y), ink, 14, Math.Max(0, area.Width - 40));
        }
        // Keyboard focus is a compact accent rule under the view title, never a
        // box around the drawing area. A full-area outline reads as a camera or
        // crop frame and hides the actual editing surface.
        if (IsFocused && !Immersive)
            context.DrawRectangle(accent, null, new Rect(14, 33, 30, 2));
        var selected = _nodes.FirstOrDefault(n => n.NodePath == SelectedPath);
        var hint = _interactionStatus ?? (Tool switch
        {
            GamesSceneTool.Move => "Drag: move · Shift+arrows: nudge · Escape: cancel",
            GamesSceneTool.Rotate => selected?.HudBounds is not null ? "UI layout uses the bounds and anchors inspector." :
                selected?.Is2D == true ? "Drag horizontally: local Z rotation · Escape: cancel" : "Drag horizontally: local Y rotation · Escape: cancel",
            GamesSceneTool.Scale => "Drag up/right: uniform scale · Escape: cancel",
            _ => ViewKind == GamesSceneViewKind.Perspective3D
                ? "Click / arrows: select · Wheel: zoom · Middle drag: pan · Right drag: orbit · F: frame"
                : "Click / arrows: select · Wheel: zoom · Middle drag: pan · F: frame"
        });
        if (_omitted > 0) hint = $"{_omitted} invalid/over-limit nodes omitted. " + hint;
        // Start clear of the host's left-edge affordance pill, which otherwise
        // covers the hint's first glyph ("lick / arrows select").
        if (!Immersive) DrawText(context, hint, new(24, Math.Max(0, Bounds.Height - 24)), ink, 11, Math.Max(0, Bounds.Width - 38));
    }

    /// <summary>The actual scene editing surface: a host-provided Background
    /// wins, otherwise a neutral surface follows the light/dark appearance; the
    /// themed page workspace is never used behind the editor.</summary>
    internal IBrush ResolveSurfaceBrush(ThemeVariant variant) => Background ??
        (variant == ThemeVariant.Light ? new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xF9))
            : new SolidColorBrush(Color.FromRgb(0x15, 0x17, 0x1B)));

    private IBrush Brush(string key, IBrush fallback) => this.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;
    private void DrawText(DrawingContext context, string text, Point origin, IBrush brush, double size, double maxWidth)
    {
        if (maxWidth < 1 || string.IsNullOrEmpty(text)) return;
        var formatted = new FormattedText(text.Length > 1000 ? text[..1000] + "…" : text,
            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Haven.Desktop.HavenUI.Tokens.HavenUiFont.Resolve("Montserrat", this)), size, brush)
        { MaxTextWidth = maxWidth, MaxTextHeight = 38, Trimming = TextTrimming.CharacterEllipsis };
        context.DrawText(formatted, origin);
    }

    private void DrawGrid(DrawingContext context, IBrush grid, IBrush accent)
    {
        var is2D = ViewKind == GamesSceneViewKind.Top2D && IsCanvas2D;
        var span = ViewKind == GamesSceneViewKind.Perspective3D ? _distance : DrawingArea.Width / Math.Max(1e-10, _pixelsPerUnit);
        // Choose a 1/2/5 step near one twelfth of the visible span so the grid
        // covers the actual drawing area at a readable density. Flooring the
        // exponent made the grid up to ten times too small for the view.
        var step = GridStep(span);
        var startX = Math.Round(_target.X / step) * step;
        var startY = Math.Round((is2D ? _target.Y : _target.Z) / step) * step;
        var cells = Math.Clamp((int)Math.Ceiling(span / step) + 1, 8, 160);
        using (context.PushOpacity(0.3))
        {
            var pen = new Pen(grid, 1);
            for (var i = -cells; i <= cells; i++)
            {
                var a = new Vector3((float)(startX + i * step), 0, (float)(startY - cells * step));
                var b = new Vector3(a.X, 0, (float)(startY + cells * step));
                var c = new Vector3((float)(startX - cells * step), 0, (float)(startY + i * step));
                var d = new Vector3((float)(startX + cells * step), 0, c.Z);
                if (is2D) { a = new(a.X, a.Z, 0); b = new(b.X, b.Z, 0); c = new(c.X, c.Z, 0); d = new(d.X, d.Z, 0); }
                DrawWorldLine(context, pen, a, b, is2D); DrawWorldLine(context, pen, c, d, is2D);
            }
        }
        var length = (float)(step * 5);
        var origin = Vector3.Zero;
        DrawWorldLine(context, new Pen(accent, 1.5), origin, Vector3.UnitX * length, is2D);
        DrawWorldLine(context, new Pen(grid, 1.5), origin, (is2D ? Vector3.UnitY : Vector3.UnitZ) * length, is2D);
        if (Project(Vector3.UnitX * length, is2D, out var x, out _)) DrawText(context, "X", x, accent, 11, 20);
        if (Project((is2D ? Vector3.UnitY : Vector3.UnitZ) * length, is2D, out var y, out _))
            DrawText(context, is2D ? "Y" : "Z", y, grid, 11, 20);
        if (ViewKind == GamesSceneViewKind.Perspective3D)
        {
            DrawWorldLine(context, new Pen(grid, 1.5), origin, Vector3.UnitY * length, false);
            if (Project(Vector3.UnitY * length, false, out var up, out _)) DrawText(context, "Y", up, grid, 11, 20);
        }
    }

    private static double GridStep(double span)
    {
        var target = Math.Max(1e-7, span / 12);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(target)));
        var normalized = target / magnitude;
        return (normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10) * magnitude;
    }

    private void DrawWorldLine(DrawingContext context, IPen pen, Vector3 a, Vector3 b, bool is2D)
    {
        if (Project(a, is2D, out var start, out _) && Project(b, is2D, out var end, out _)) context.DrawLine(pen, start, end);
    }

    /// <summary>Node labels whose origins coincide (a parent and child both at
    /// the world origin, the common prefab/scene-root case) must not draw on
    /// top of each other into unreadable overprint. Each colliding label is
    /// staggered one text line down until its anchor is clear of the labels
    /// already drawn this frame.</summary>
    internal static Point ResolveNodeLabelAnchor(Point desired, IReadOnlyList<Point> occupied)
    {
        var candidate = desired;
        for (var shift = 0; shift < 8; shift++)
        {
            if (!occupied.Any(taken => Math.Abs(candidate.X - taken.X) < 180 && Math.Abs(candidate.Y - taken.Y) < 15))
                return candidate;
            candidate = new Point(candidate.X, candidate.Y + 15);
        }
        return candidate;
    }

    private void DrawNode(DrawingContext context, GamesViewportNode node, IBrush ink, IBrush accent, bool labels,
        List<Point>? labelAnchors = null)
    {
        var selected = node.NodePath == SelectedPath;
        var brush = selected ? accent : ink;
        var edges = PrimitiveEdges(node).ToArray();
        var pen = new Pen(brush, selected ? 2 : 1.2);
        foreach (var (a, b) in edges)
            DrawWorldLine(context, pen, Vector3.Transform(a + node.MeshCenterOffset, node.WorldTransform),
                Vector3.Transform(b + node.MeshCenterOffset, node.WorldTransform), node.Is2D);
        if (!Project(node.WorldPosition, node.Is2D, out var origin, out _)) return;
        context.DrawEllipse(selected ? accent : null, new Pen(brush, selected ? 2 : 1), origin, selected ? 4 : 3, selected ? 4 : 3);
        if (edges.Length == 0)
        {
            context.DrawLine(pen, new(origin.X - 6, origin.Y), new(origin.X + 6, origin.Y));
            context.DrawLine(pen, new(origin.X, origin.Y - 6), new(origin.X, origin.Y + 6));
        }
        if (selected || labels)
        {
            var anchor = new Point(origin.X + 9, origin.Y - 19);
            if (labelAnchors is not null)
            {
                anchor = ResolveNodeLabelAnchor(anchor, labelAnchors);
                labelAnchors.Add(anchor);
            }
            DrawText(context, $"{node.Name} · {DisplayType(node.Type)}" + (edges.Length == 0 ? " · origin" : ""),
                anchor, brush, selected ? 12 : 11, Math.Max(0, DrawingArea.Right - origin.X - 12));
        }
    }

    private void DrawHud(DrawingContext context, IBrush ink, IBrush accent, IBrush background)
    {
        var frame = HudFrame;
        if (frame.Width <= 0 || frame.Height <= 0) return;
        if (ViewKind == GamesSceneViewKind.Hud)
        {
            using (context.PushOpacity(0.12)) context.DrawRectangle(ink, null, frame);
        }
        context.DrawRectangle(null, new Pen(ink, 1), frame);
        using var frameClip = context.PushClip(frame.Intersect(DrawingArea));
        foreach (var original in _nodes.Where(n => n.HudBounds is not null))
        {
            var node = PreviewNode(original);
            var visible = HudVisibleRect(node);
            if (visible.Width <= 0 || visible.Height <= 0) continue;
            var rectangle = HudToScreen(node.HudBounds!.Value);
            var selected = node.NodePath == SelectedPath;
            var brush = selected ? accent : ink;
            using var nodeClip = context.PushClip(visible);
            using (context.PushOpacity(selected ? 0.18 : 0.06)) context.DrawRectangle(brush, null, rectangle);
            context.DrawRectangle(null, new Pen(brush, selected ? 2 : 1), rectangle);
            var label = string.IsNullOrWhiteSpace(node.HudText) ? $"{node.Name} · {DisplayType(node.Type)}" : node.HudText!;
            DrawText(context, label, new(rectangle.X + 5, rectangle.Y + 4), brush,
                Math.Clamp(16 * HudScale, 10, 24), Math.Max(0, rectangle.Width - 10));
            if (selected && node.CanTransform && ViewKind == GamesSceneViewKind.Hud)
                foreach (var corner in new[] { rectangle.TopLeft, rectangle.TopRight, rectangle.BottomLeft, rectangle.BottomRight })
                    context.DrawRectangle(background, new Pen(accent, 1), new Rect(corner.X - 3, corner.Y - 3, 6, 6));
        }
    }

    /// <summary>Presents an entity by its CUI/Scene contract, never by the raw
    /// engine storage type underneath it. Unknown declared types fall back to
    /// the generic Entity label rather than leaking an internal type name.</summary>
    private static string DisplayType(string? type) => type switch
    {
        "Node3D" => "Entity (3D)", "Node2D" => "Entity (2D)", "CharacterBody3D" or "CharacterBody2D" => "Character",
        "MeshInstance3D" => "Mesh Component", "Camera3D" or "Camera2D" => "Camera Component",
        "StaticBody3D" or "StaticBody2D" => "Static Entity", "RigidBody3D" or "RigidBody2D" => "Physics Entity",
        "CollisionShape3D" or "CollisionShape2D" => "Collision Component", "Area3D" or "Area2D" => "Trigger Volume",
        "DirectionalLight3D" => "Directional Light", "OmniLight3D" => "Point Light", "SpotLight3D" => "Spot Light",
        "Marker3D" or "Marker2D" => "Marker", "Sprite2D" => "Sprite Component",
        "AnimationPlayer" => "Animation Component", "Control" => "Canvas", "TextureRect" => "Image",
        "Label" => "Text", "Button" => "Button", "Panel" => "Panel", "TextEdit" => "Text input",
        var container when container is not null && container.EndsWith("Container", StringComparison.Ordinal) => "Stack",
        null => "Scene instance", _ => "Entity"
    };

    private static IEnumerable<(Vector3 A, Vector3 B)> PrimitiveEdges(GamesViewportNode n)
    {
        if (n.Primitive == GamesPrimitiveKind.Marker || n.MeshSize is not { } size || !Finite(size) ||
            size.X < 0 || size.Y < 0 || size.Z < 0 || size.LengthSquared() == 0) yield break;
        var half = size / 2;
        if (n.Primitive == GamesPrimitiveKind.Box)
        {
            var corners = Corners(-half, half).ToArray();
            for (var i = 0; i < 8; i++)
                foreach (var bit in new[] { 1, 2, 4 }) if ((i & bit) == 0) yield return (corners[i], corners[i | bit]);
            yield break;
        }
        if (n.Primitive is GamesPrimitiveKind.Plane or GamesPrimitiveKind.Quad)
        {
            // Godot FACE_X=0 (YZ), FACE_Y=1 (XZ), FACE_Z=2 (XY).
            var orientation = n.PlaneOrientation;
            Vector3 Map(float a, float b) => orientation switch { 0 => new(0, a, b), 2 => new(a, b, 0), _ => new(a, 0, b) };
            var width = orientation == 0 ? half.Y : half.X;
            var height = orientation == 2 ? half.Y : half.Z;
            var points = new[] { Map(-width, -height), Map(width, -height), Map(width, height), Map(-width, height) };
            for (var i = 0; i < 4; i++) yield return (points[i], points[(i + 1) % 4]);
            yield break;
        }
        const int segments = 32;
        if (n.Primitive == GamesPrimitiveKind.Sphere)
        {
            for (var plane = 0; plane < 3; plane++)
                for (var i = 0; i < segments; i++)
                {
                    Vector3 PointAt(double t) => plane switch
                    {
                        0 => new((float)Math.Cos(t) * half.X, (float)Math.Sin(t) * half.Y, 0),
                        1 => new((float)Math.Cos(t) * half.X, 0, (float)Math.Sin(t) * half.Z),
                        _ => new(0, (float)Math.Cos(t) * half.Y, (float)Math.Sin(t) * half.Z)
                    };
                    yield return (PointAt(i * Math.Tau / segments), PointAt((i + 1) * Math.Tau / segments));
                }
            yield break;
        }
        var radius = Math.Min(half.X, half.Z);
        if (radius <= 0 || half.Y <= 0) yield break;
        if (n.Primitive == GamesPrimitiveKind.Cylinder)
        {
            var top = (float)(n.TopRadius is { } tr && double.IsFinite(tr) && tr >= 0 ? tr : radius);
            var bottom = (float)(n.BottomRadius is { } br && double.IsFinite(br) && br >= 0 ? br : radius);
            for (var i = 0; i < segments; i++)
            {
                Vector3 Ring(int at, float r, float y) => new((float)Math.Cos(at * Math.Tau / segments) * r, y,
                    (float)Math.Sin(at * Math.Tau / segments) * r);
                yield return (Ring(i, top, half.Y), Ring(i + 1, top, half.Y));
                yield return (Ring(i, bottom, -half.Y), Ring(i + 1, bottom, -half.Y));
                if (i % 8 == 0) yield return (Ring(i, top, half.Y), Ring(i, bottom, -half.Y));
            }
            yield break;
        }
        if (n.Primitive == GamesPrimitiveKind.Capsule)
        {
            radius = Math.Min(radius, half.Y);
            var shaft = half.Y - radius;
            for (var i = 0; i < segments; i++)
            {
                Vector3 Ring(int at, float y) => new((float)Math.Cos(at * Math.Tau / segments) * radius, y,
                    (float)Math.Sin(at * Math.Tau / segments) * radius);
                yield return (Ring(i, shaft), Ring(i + 1, shaft));
                yield return (Ring(i, -shaft), Ring(i + 1, -shaft));
            }
            for (var plane = 0; plane < 2; plane++)
                foreach (var hemisphere in new[] { -1, 1 })
                    for (var i = 0; i < segments / 2; i++)
                    {
                        Vector3 Arc(int at)
                        {
                            var angle = at * Math.Tau / segments;
                            var horizontal = (float)Math.Cos(angle) * radius;
                            var y = hemisphere * (shaft + (float)Math.Sin(angle) * radius);
                            return plane == 0 ? new(horizontal, y, 0) : new(0, y, horizontal);
                        }
                        yield return (Arc(i), Arc(i + 1));
                    }
            foreach (var radial in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
                yield return (radial * radius + Vector3.UnitY * shaft, radial * radius - Vector3.UnitY * shaft);
        }
    }

    private static IEnumerable<Vector3> Corners(Vector3 min, Vector3 max)
    {
        for (var i = 0; i < 8; i++) yield return new((i & 1) == 0 ? min.X : max.X,
            (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
    }
    private static IEnumerable<Vector3> WorldBounds(GamesViewportNode node)
    {
        if (node.MeshSize is not { } size || node.Primitive == GamesPrimitiveKind.Marker || !Finite(size))
        { yield return node.WorldPosition; yield break; }
        foreach (var corner in Corners(-size / 2, size / 2))
        {
            var point = Vector3.Transform(corner + node.MeshCenterOffset, node.WorldTransform);
            if (Finite(point)) yield return point;
        }
    }

    internal string? HitTestNode(Point point)
    {
        PrepareProjection();
        if (!DrawingArea.Contains(point)) return null;
        if (ViewKind == GamesSceneViewKind.Hud || ShowHudOverlay)
            foreach (var node in _nodes.Reverse().Where(n => n.HudBounds is not null))
                if (HudVisibleRect(node).Contains(point)) return node.NodePath;
        string? hit = null; var nearest = double.PositiveInfinity;
        foreach (var node in SceneNodes())
        {
            if (!Project(node.WorldPosition, node.Is2D, out var origin, out var depth)) continue;
            var screen = WorldBounds(node).Select(p => Project(p, node.Is2D, out var projected, out _) ? (Point?)projected : null)
                .Where(p => p is not null).Select(p => p!.Value).Append(origin).ToArray();
            var minX = screen.Min(p => p.X); var maxX = screen.Max(p => p.X);
            var minY = screen.Min(p => p.Y); var maxY = screen.Max(p => p.Y);
            var bounds = new Rect(minX - 7, minY - 7, Math.Max(14, maxX - minX + 14), Math.Max(14, maxY - minY + 14));
            if (bounds.Contains(point) && depth <= nearest) { nearest = depth; hit = node.NodePath; }
        }
        return hit;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetPosition(this);
        if (!DrawingArea.Contains(point)) return;
        Focus(); PrepareProjection(); _interactionStatus = null;
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsMiddleButtonPressed || (Tool == GamesSceneTool.Pan && properties.IsLeftButtonPressed)) _drag = DragKind.Pan;
        else if (properties.IsRightButtonPressed)
        {
            // A right press during an uncommitted transform cancels it and
            // restores the pre-press selection, then pans from here
            // (Games V3.1 §5/D02): no proposal survives, no history entry.
            if (_drag is DragKind.Transform or DragKind.ResizeHud) CancelTransformForPan(point);
            _drag = ViewKind == GamesSceneViewKind.Perspective3D ? DragKind.Orbit : DragKind.Pan;
        }
        else if (properties.IsLeftButtonPressed)
        {
            var existing = _nodes.FirstOrDefault(n => n.NodePath == SelectedPath);
            if (ViewKind == GamesSceneViewKind.Hud && existing is { CanTransform: true, HudBounds: { } layout })
            {
                var rect = HudToScreen(layout);
                var corners = new[] { rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight };
                var hit = Array.FindIndex(corners, p => new Vector(p.X - point.X, p.Y - point.Y).Length <= 7);
                if (hit >= 0)
                { _resizeCorner = hit; _dragNode = existing; _drag = DragKind.ResizeHud; }
            }
            _selectionBeforeDrag = SelectedPath;
            // Gizmo handles sit outside the node bounds: test them against
            // the pre-press selection first, or the re-selection below would
            // clear the selection (empty-space click) before the gizmo drag
            // could start.
            var preSelected = _nodes.FirstOrDefault(candidate => candidate.NodePath == SelectedPath);
            var gizmoHit = _drag != DragKind.ResizeHud && preSelected is not null
                && preSelected.CanTransform && Tool is GamesSceneTool.Move or GamesSceneTool.Rotate or GamesSceneTool.Scale
                && !(Tool is GamesSceneTool.Rotate or GamesSceneTool.Scale
                    && (preSelected.HudBounds is not null || !preSelected.CanRotateScale))
                && TryHitGizmo(point, preSelected);
            if (_drag != DragKind.ResizeHud && !gizmoHit) SelectNode(HitTestNode(point));
            var selected = _nodes.FirstOrDefault(n => n.NodePath == SelectedPath);
            if (_drag != DragKind.ResizeHud && Tool != GamesSceneTool.Select && selected is not null)
            {
                if (!selected.CanTransform) _interactionStatus = "This node's transform is read-only; inspect its source notice.";
                else if ((Tool is GamesSceneTool.Rotate or GamesSceneTool.Scale) &&
                    (selected.HudBounds is not null || !selected.CanRotateScale))
                    _interactionStatus = selected.HudBounds is not null ? "Edit UI anchors and bounds in the inspector." :
                        "This basis cannot safely be edited as Euler rotation and scale.";
                else
                {
                    // Gizmo handles win over the drag-on-body gesture
                    // (Games V3.1 §5): axis/ring/handle hits start a gizmo
                    // drag, everything else keeps the body gesture.
                    if (!gizmoHit) TryHitGizmo(point, selected);
                    _dragNode = selected;
                    _drag = DragKind.Transform;
                    _dragMoveConstraint = CanConstrainMove(selected.NodePath) ? MoveConstraint : MoveSpace.View;
                    _dragProjection = _viewProjection;
                    _dragArea = DrawingArea;
                    _dragPan = _pan;
                }
            }
        }
        if (_drag != DragKind.None)
        { _dragStart = _lastPointer = point; _pointer = e.Pointer; e.Pointer.Capture(this); }
        e.Handled = true; InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag == DragKind.None || _pointer != e.Pointer) return;
        var point = e.GetPosition(this);
        if (_drag is DragKind.Transform or DragKind.ResizeHud
            && e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            CancelTransformForPan(point);
            _drag = ViewKind == GamesSceneViewKind.Perspective3D ? DragKind.Orbit : DragKind.Pan;
            _dragStart = _lastPointer = point; _pointer = e.Pointer; e.Pointer.Capture(this);
            e.Handled = true; InvalidateVisual(); RaiseViewChanged(); return;
        }
        var delta = point - _lastPointer; _lastPointer = point;
        if (_drag == DragKind.Pan) _pan += new Vector(delta.X * CameraSpeed, delta.Y * CameraSpeed);
        else if (_drag == DragKind.Orbit)
        { _yaw -= delta.X * CameraSpeed / 180; _pitch = Math.Clamp(_pitch + delta.Y * CameraSpeed / 180, -1.45, 1.45); }
        else if (_dragNode is not null && new Vector(point.X - _dragStart.X, point.Y - _dragStart.Y).Length >= 3)
        {
            _proposal = _drag == DragKind.ResizeHud
                ? BuildHudResizeProposal(_dragNode, point - _dragStart, _resizeCorner)
                : _gizmo != GizmoKind.None ? BuildGizmoProposal(_dragNode, point)
                : BuildDragProposal(_dragNode, point - _dragStart);
            _interactionStatus = _proposal is not null
                ? (_gizmo == GizmoKind.Rotate
                    ? $"Rotation {_gizmoAngleDegrees:0}° · release to update the source draft · Escape to cancel"
                    : "Transform preview · release to update the source draft · Escape to cancel")
                : Tool == GamesSceneTool.Move && _dragMoveConstraint != MoveSpace.View
                    ? "No movement on this constraint · orbit the view or choose another axis or plane."
                    : "The transform could not be represented safely.";
        }
        else if (_drag == DragKind.Transform && Tool == GamesSceneTool.Move && _dragMoveConstraint != MoveSpace.View)
        {
            // Returning to the starting point must not commit a stale preview.
            _proposal = null;
            _interactionStatus = null;
        }
        e.Handled = true; InvalidateVisual(); RaiseViewChanged();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer) return;
        var proposal = _proposal;
        CancelDrag();
        if (proposal is not null) TransformProposed?.Invoke(this, proposal);
        e.Handled = true;
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); CancelDrag(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { CancelDrag(); base.OnDetachedFromVisualTree(e); }
    private void CancelTransformForPan(Point point)
    {
        var restore = _selectionBeforeDrag;
        CancelDrag();
        _dragStart = _lastPointer = point;
        if (restore != SelectedPath) SelectNode(restore);
    }

    private void CancelDrag()
    {
        var pointer = _pointer;
        _pointer = null; _drag = DragKind.None; _dragNode = null; _proposal = null; _interactionStatus = null;
        _selectionBeforeDrag = null; _gizmo = GizmoKind.None;
        if (pointer?.Captured == this) pointer.Capture(null);
        InvalidateVisual();
    }

    private GamesViewportTransformEventArgs? MoveProposalFromDelta(GamesViewportNode node, Vector screenDelta, Vector3 worldDelta)
    {
        if (_dragMoveConstraint != MoveSpace.View && !TryConstrainedMove(
            _dragMoveConstraint, _dragProjection, _dragArea, _dragPan, node.WorldPosition, screenDelta, out worldDelta))
            return null;
        // Axis constraint first, then quantise the delta from the original
        // transformation (Games V3.1 D11).
        worldDelta = SnapSettings.QuantizeMoveDelta(worldDelta);
        if (_dragMoveConstraint != MoveSpace.View && worldDelta.LengthSquared() < 1e-12f)
            return null;
        return TryMoveByWorldDelta(node, worldDelta, out var moved) ? moved : null;
    }

    // ---- Transform gizmos (Games V3.1 §5) ----

    private static readonly IBrush GizmoXBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x4B));
    private static readonly IBrush GizmoYBrush = new SolidColorBrush(Color.FromRgb(0x57, 0xAB, 0x5A));
    private static readonly IBrush GizmoZBrush = new SolidColorBrush(Color.FromRgb(0x53, 0x9B, 0xF5));

    private static double Dist(Point a, Point b) => new Vector(a.X - b.X, a.Y - b.Y).Length;

    private Vector3[] GizmoAxesFor(GamesViewportNode node)
    {
        if (ViewKind == GamesSceneViewKind.Perspective3D)
            return new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
        return node.Is2D ? new[] { Vector3.UnitX, Vector3.UnitY } : new[] { Vector3.UnitX, Vector3.UnitZ };
    }

    private static IBrush GizmoBrushFor(Vector3 axis) =>
        axis == Vector3.UnitX ? GizmoXBrush : axis == Vector3.UnitY ? GizmoYBrush : GizmoZBrush;

    private bool AxisScreenDir(GamesViewportNode node, Vector3 axis, Point origin, out Vector dir)
    {
        dir = default;
        if (!Project(node.WorldPosition + axis, node.Is2D, out var tip, out _)) return false;
        var raw = tip - origin;
        var length = Math.Sqrt(raw.X * raw.X + raw.Y * raw.Y);
        if (length < 1e-6 || !double.IsFinite(length)) return false;
        dir = raw / length;
        return true;
    }

    private Rect ProjectedNodeBounds(GamesViewportNode node, Point origin)
    {
        var points = WorldBounds(node)
            .Select(world => Project(world, node.Is2D, out var projected, out _) ? projected : (Point?)null)
            .Where(projected => projected is not null).Select(projected => projected!.Value)
            .Append(origin).ToArray();
        var rect = new Rect(points.Min(point => point.X), points.Min(point => point.Y),
            Math.Max(1, points.Max(point => point.X) - points.Min(point => point.X)),
            Math.Max(1, points.Max(point => point.Y) - points.Min(point => point.Y)));
        return rect.Width < 48 || rect.Height < 48
            ? new Rect(origin.X - 24, origin.Y - 24, Math.Max(48, rect.Width), Math.Max(48, rect.Height)) : rect;
    }

    private static Point[] ScaleHandlePoints(Rect bounds) => new[]
    {
        bounds.TopLeft, new(bounds.Center.X, bounds.Top), bounds.TopRight,
        new(bounds.Right, bounds.Center.Y), bounds.BottomRight,
        new(bounds.Center.X, bounds.Bottom), bounds.BottomLeft, new(bounds.Left, bounds.Center.Y)
    };

    private IEnumerable<Point> RingPoints(GamesViewportNode node, Vector3 axis)
    {
        var radius = (float)Math.Max(0.5, _distance * 0.12);
        var u = axis == Vector3.UnitX ? Vector3.UnitY : Vector3.UnitX;
        var v = Vector3.Cross(axis, u);
        for (var i = 0; i < 24; i++)
        {
            var angle = i * Math.PI * 2 / 24;
            var world = node.WorldPosition + (u * (float)Math.Cos(angle) + v * (float)Math.Sin(angle)) * radius;
            if (Project(world, node.Is2D, out var point, out _)) yield return point;
        }
    }

    private bool TryScreenToPlane(Point screen, Vector3 planePoint, Vector3 normal, out Vector3 world)
    {
        world = default;
        if (ViewKind != GamesSceneViewKind.Perspective3D) return false;
        var area = DrawingArea;
        if (!Matrix4x4.Invert(_viewProjection, out var inverse)) return false;
        var ndcX = (screen.X - area.Center.X - _pan.X) / Math.Max(1, area.Width / 2);
        var ndcY = -(screen.Y - area.Center.Y - _pan.Y) / Math.Max(1, area.Height / 2);
        var nearPoint = Vector4.Transform(new Vector4((float)ndcX, (float)ndcY, -1, 1), inverse);
        var farPoint = Vector4.Transform(new Vector4((float)ndcX, (float)ndcY, 1, 1), inverse);
        if (Math.Abs(nearPoint.W) < 1e-9 || Math.Abs(farPoint.W) < 1e-9) return false;
        var from = new Vector3(nearPoint.X, nearPoint.Y, nearPoint.Z) / nearPoint.W;
        var direction = new Vector3(farPoint.X, farPoint.Y, farPoint.Z) / farPoint.W - from;
        var denom = Vector3.Dot(direction, normal);
        if (Math.Abs(denom) < 1e-9 || !Finite(direction)) return false;
        var t = Vector3.Dot(planePoint - from, normal) / denom;
        if (!double.IsFinite(t) || t < 0) return false;
        world = from + direction * (float)t;
        return Finite(world);
    }

    private static double AngleAround(Point origin, Point point) =>
        Math.Atan2(point.Y - origin.Y, point.X - origin.X) * 180 / Math.PI;

    private static double AngleDelta(double from, double to)
    {
        var delta = to - from;
        if (delta > 180) delta -= 360;
        if (delta < -180) delta += 360;
        return delta;
    }

    private bool TryHitGizmo(Point point, GamesViewportNode node)
    {
        _gizmo = GizmoKind.None;
        if (ViewKind == GamesSceneViewKind.Hud || node.HudBounds is not null) return false;
        if (!Project(node.WorldPosition, node.Is2D, out var origin, out _)) return false;
        PrepareProjection();
        switch (Tool)
        {
            case GamesSceneTool.Move:
            {
                foreach (var axis in GizmoAxesFor(node))
                {
                    if (!AxisScreenDir(node, axis, origin, out var dir)) continue;
                    if (Dist(point, origin + dir * 44) <= 12)
                    { _gizmo = GizmoKind.MoveAxis; _gizmoAxis = axis; return true; }
                }
                if (Dist(point, origin) <= 10) { _gizmo = GizmoKind.MoveFree; return true; }
                return false;
            }
            case GamesSceneTool.Rotate:
            {
                if (node.Is2D && ViewKind != GamesSceneViewKind.Perspective3D)
                {
                    if (Math.Abs(Dist(point, origin) - 52) > 11) return false;
                    _gizmo = GizmoKind.Rotate; _gizmoAxis = Vector3.UnitZ; _gizmoSign = 1;
                    _gizmoStartAngle = AngleAround(origin, point);
                    return true;
                }
                if (ViewKind != GamesSceneViewKind.Perspective3D) return false;
                foreach (var axis in GizmoAxesFor(node))
                {
                    if (!RingPoints(node, axis).Any(ringPoint => Dist(point, ringPoint) <= 11)) continue;
                    _gizmo = GizmoKind.Rotate; _gizmoAxis = axis;
                    _gizmoStartAngle = AngleAround(origin, point);
                    _gizmoSign = 1;
                    if (TryScreenToPlane(point, node.WorldPosition, axis, out var grabWorld))
                    {
                        var radialWorld = grabWorld - node.WorldPosition;
                        if (radialWorld.LengthSquared() > 1e-12)
                        {
                            var tangentWorld = Vector3.Cross(axis, Vector3.Normalize(radialWorld));
                            if (tangentWorld.LengthSquared() > 1e-12
                                && Project(node.WorldPosition + tangentWorld * 0.25f, node.Is2D, out var tangentTip, out _))
                            {
                                var tangentScreen = tangentTip - origin;
                                var radialScreen = point - origin;
                                var clockwise = new Vector(-radialScreen.Y, radialScreen.X);
                                var tangentLength = Math.Sqrt(tangentScreen.X * tangentScreen.X + tangentScreen.Y * tangentScreen.Y);
                                if (tangentLength > 1e-9)
                                    _gizmoSign = Vector.Dot(tangentScreen / tangentLength,
                                        clockwise / Math.Max(1e-9, clockwise.Length)) >= 0 ? 1 : -1;
                            }
                        }
                    }
                    return true;
                }
                return false;
            }
            case GamesSceneTool.Scale:
            {
                if (node.Is2D && ViewKind != GamesSceneViewKind.Perspective3D)
                {
                    _gizmoBounds = ProjectedNodeBounds(node, origin);
                    var handles = ScaleHandlePoints(_gizmoBounds);
                    for (var i = 0; i < handles.Length; i++)
                        if (Dist(point, handles[i]) <= 12)
                        {
                            _gizmo = GizmoKind.ScaleHandle; _gizmoHandle = i; _gizmoOrigScale = node.Scale;
                            return true;
                        }
                    return false;
                }
                foreach (var axis in GizmoAxesFor(node))
                {
                    if (!AxisScreenDir(node, axis, origin, out var dir)) continue;
                    if (Dist(point, origin + dir * 44) <= 12)
                    { _gizmo = GizmoKind.ScaleAxis; _gizmoAxis = axis; _gizmoOrigScale = node.Scale; return true; }
                }
                if (Dist(point, origin) <= 11)
                { _gizmo = GizmoKind.ScaleUniform; _gizmoOrigScale = node.Scale; return true; }
                return false;
            }
            default: return false;
        }
    }

    private GamesViewportTransformEventArgs? BuildGizmoProposal(GamesViewportNode node, Point point)
    {
        var delta = point - _dragStart;
        switch (_gizmo)
        {
            case GizmoKind.MoveFree:
                return BuildDragProposal(node, delta);
            case GizmoKind.MoveAxis:
            {
                var worldDelta = ScreenDeltaToWorld(node, delta);
                var scalar = Vector3.Dot(worldDelta, _gizmoAxis);
                return MoveProposalFromDelta(node, delta, _gizmoAxis * scalar);
            }
            case GizmoKind.Rotate:
            {
                if (!Project(node.WorldPosition, node.Is2D, out var origin, out _)) return null;
                _gizmoAngleDegrees = AngleDelta(_gizmoStartAngle, AngleAround(origin, point)) * _gizmoSign;
                return TryRotate(node, SnapSettings.QuantizeRotateDelta(_gizmoAngleDegrees), out var rotated) ? rotated : null;
            }
            case GizmoKind.ScaleHandle:
            {
                var bounds = _gizmoBounds;
                var left = bounds.Left; var top = bounds.Top; var right = bounds.Right; var bottom = bounds.Bottom;
                var current = point;
                // Corners move both edges; edge midpoints move only their edge.
                if (_gizmoHandle is 0 or 6 or 7) left += current.X - _dragStart.X;
                if (_gizmoHandle is 0 or 1 or 2) top += current.Y - _dragStart.Y;
                if (_gizmoHandle is 2 or 3 or 4) right += current.X - _dragStart.X;
                if (_gizmoHandle is 4 or 5 or 6) bottom += current.Y - _dragStart.Y;
                var factorX = bounds.Width > 4 ? Math.Clamp((right - left) / bounds.Width, 0.05, 20) : 1;
                var factorY = bounds.Height > 4 ? Math.Clamp((bottom - top) / bounds.Height, 0.05, 20) : 1;
                if (_gizmoHandle is 1 or 5) factorX = 1;
                if (_gizmoHandle is 3 or 7) factorY = 1;
                var rotation = node.RotationDegrees.Z;
                var aligned = Math.Abs(((rotation % 360) + 360) % 360) < 0.01
                    || Math.Abs(((rotation % 360) + 360) % 360 - 360) < 0.01;
                if (!aligned)
                    return TryScale(node, SnapSettings.QuantizeScaleMultiplier(Math.Sqrt(factorX * factorY)), out var uniform) ? uniform : null;
                var scale = new Vector3(
                    (float)(_gizmoOrigScale.X * SnapSettings.QuantizeScaleMultiplier(factorX)),
                    (float)(_gizmoOrigScale.Y * SnapSettings.QuantizeScaleMultiplier(factorY)),
                    _gizmoOrigScale.Z);
                return Finite(scale) ? new(node.NodePath, node.Position, node.RotationDegrees, scale) : null;
            }
            case GizmoKind.ScaleAxis:
            {
                if (!Project(node.WorldPosition, node.Is2D, out var origin, out _)
                    || !AxisScreenDir(node, _gizmoAxis, origin, out var dir)) return null;
                var factor = Math.Exp(Math.Clamp(Vector.Dot(delta, dir) / 150, -3, 3));
                var rotation = node.RotationDegrees;
                var aligned = Math.Abs(rotation.X) < 0.01 && Math.Abs(rotation.Y) < 0.01 && Math.Abs(rotation.Z) < 0.01;
                if (!aligned)
                    return TryScale(node, SnapSettings.QuantizeScaleMultiplier(factor), out var uniform) ? uniform : null;
                var scale = _gizmoOrigScale;
                var quantized = SnapSettings.QuantizeScaleMultiplier(factor);
                if (_gizmoAxis == Vector3.UnitX) scale.X *= (float)quantized;
                else if (_gizmoAxis == Vector3.UnitY) scale.Y *= (float)quantized;
                else scale.Z *= (float)quantized;
                return Finite(scale) ? new(node.NodePath, node.Position, node.RotationDegrees, scale) : null;
            }
            case GizmoKind.ScaleUniform:
                return TryScale(node, SnapSettings.QuantizeScaleMultiplier(
                    Math.Exp(Math.Clamp((delta.X - delta.Y) / 150, -20, 20))), out var scaled) ? scaled : null;
            default:
                return BuildDragProposal(node, delta);
        }
    }

    private void DrawGizmos(DrawingContext context, IBrush ink, IBrush accent)
    {
        if (Tool is GamesSceneTool.Select or GamesSceneTool.Pan) return;
        var node = _nodes.FirstOrDefault(candidate => candidate.NodePath == SelectedPath);
        if (node is null || !node.CanTransform || ViewKind == GamesSceneViewKind.Hud) return;
        if (Tool is GamesSceneTool.Rotate or GamesSceneTool.Scale
            && (node.HudBounds is not null || !node.CanRotateScale)) return;
        if (!Project(node.WorldPosition, node.Is2D, out var origin, out _)) return;
        void Handle(Point centre, IBrush fill)
        {
            context.DrawRectangle(fill, new Pen(ink, 1), new Rect(centre.X - 5, centre.Y - 5, 10, 10));
        }
        switch (Tool)
        {
            case GamesSceneTool.Move:
            {
                foreach (var axis in GizmoAxesFor(node))
                {
                    if (!AxisScreenDir(node, axis, origin, out var dir)) continue;
                    var brush = GizmoBrushFor(axis);
                    var tip = origin + dir * 44;
                    context.DrawLine(new Pen(brush, 2), origin, tip);
                    var perpendicular = new Vector(-dir.Y, dir.X);
                    context.DrawLine(new Pen(brush, 2), tip - dir * 8 + perpendicular * 4, tip);
                    context.DrawLine(new Pen(brush, 2), tip - dir * 8 - perpendicular * 4, tip);
                    Handle(tip, brush);
                }
                Handle(origin, accent);
                break;
            }
            case GamesSceneTool.Rotate:
            {
                context.DrawEllipse(accent, null, origin, 3, 3);
                if (node.Is2D && ViewKind != GamesSceneViewKind.Perspective3D)
                {
                    var ringPen = new Pen(accent, 1.5);
                    context.DrawEllipse(null, ringPen, origin, 52, 52);
                }
                else if (ViewKind == GamesSceneViewKind.Perspective3D)
                {
                    foreach (var axis in GizmoAxesFor(node))
                    {
                        var points = RingPoints(node, axis).ToArray();
                        var pen = new Pen(GizmoBrushFor(axis), 1.5);
                        for (var i = 0; i + 1 < points.Length; i++)
                            context.DrawLine(pen, points[i], points[i + 1]);
                    }
                }
                break;
            }
            case GamesSceneTool.Scale:
            {
                if (node.Is2D && ViewKind != GamesSceneViewKind.Perspective3D)
                {
                    var bounds = ProjectedNodeBounds(node, origin);
                    foreach (var handle in ScaleHandlePoints(bounds)) Handle(handle, accent);
                }
                else
                {
                    foreach (var axis in GizmoAxesFor(node))
                    {
                        if (!AxisScreenDir(node, axis, origin, out var dir)) continue;
                        Handle(origin + dir * 44, GizmoBrushFor(axis));
                    }
                    context.DrawEllipse(accent, null, origin, 6, 6);
                }
                break;
            }
        }
    }

    private GamesViewportTransformEventArgs? BuildDragProposal(GamesViewportNode node, Vector delta)
    {
        if (Tool == GamesSceneTool.Move)
        {
            if (node.HudBounds is { } hud)
            {
                var scale = HudScale;
                if (scale <= 0) return null;
                var hudDeltaX = SnapSettings.MoveEnabled ? GamesSnapSettings.Quantize(delta.X / scale, SnapSettings.MoveIncrement) : delta.X / scale;
                var hudDeltaY = SnapSettings.MoveEnabled ? GamesSnapSettings.Quantize(delta.Y / scale, SnapSettings.MoveIncrement) : delta.Y / scale;
                var movedBounds = new Rect(hud.X + hudDeltaX, hud.Y + hudDeltaY, hud.Width, hud.Height);
                return Finite(movedBounds) ? new(node.NodePath, node.Position, node.RotationDegrees, node.Scale, movedBounds) : null;
            }
            var worldDelta = ScreenDeltaToWorld(node, delta);
            return MoveProposalFromDelta(node, delta, worldDelta);
        }
        if (Tool == GamesSceneTool.Rotate)
            return TryRotate(node, SnapSettings.QuantizeRotateDelta(delta.X * 0.5), out var rotated) ? rotated : null;
        if (Tool == GamesSceneTool.Scale)
            return TryScale(node, SnapSettings.QuantizeScaleMultiplier(Math.Exp(Math.Clamp((delta.X - delta.Y) / 150, -20, 20))), out var scaled) ? scaled : null;
        return null;
    }

    private GamesViewportTransformEventArgs? BuildHudResizeProposal(GamesViewportNode node, Vector delta, int corner)
    {
        if (node.HudBounds is not { } bounds || !node.CanTransform || HudScale <= 0) return null;
        var x = SnapSettings.MoveEnabled ? GamesSnapSettings.Quantize(delta.X / HudScale, SnapSettings.MoveIncrement) : delta.X / HudScale;
        var y = SnapSettings.MoveEnabled ? GamesSnapSettings.Quantize(delta.Y / HudScale, SnapSettings.MoveIncrement) : delta.Y / HudScale;
        var minimum = node.HudMinimumSize ?? default;
        var left = bounds.Left; var top = bounds.Top; var right = bounds.Right; var bottom = bounds.Bottom;
        if (corner is 0 or 2) left = Math.Min(left + x, right - minimum.Width);
        else right = Math.Max(right + x, left + minimum.Width);
        if (corner is 0 or 1) top = Math.Min(top + y, bottom - minimum.Height);
        else bottom = Math.Max(bottom + y, top + minimum.Height);
        var resized = new Rect(left, top, right - left, bottom - top);
        return Finite(resized) ? new(node.NodePath, node.Position, node.RotationDegrees, node.Scale, resized) : null;
    }

    private Vector3 ScreenDeltaToWorld(GamesViewportNode node, Vector delta)
    {
        if (ViewKind == GamesSceneViewKind.Perspective3D)
        {
            Project(node.WorldPosition, false, out _, out var depth);
            var units = 2 * Math.Max(0.001, depth) * Math.Tan(FieldOfViewDegrees * Math.PI / 360) / Math.Max(1, DrawingArea.Height);
            return _cameraRight * (float)(delta.X * units) - _cameraUp * (float)(delta.Y * units);
        }
        return node.Is2D ? new((float)(delta.X / _pixelsPerUnit), (float)(delta.Y / _pixelsPerUnit), 0) :
            new((float)(delta.X / _pixelsPerUnit), 0, (float)(delta.Y / _pixelsPerUnit));
    }

    internal static bool TryConstrainedMove(MoveSpace space, Matrix4x4 projection, Rect area,
        Vector pan, Vector3 origin, Vector drag, out Vector3 delta)
    {
        delta = default;
        if (area.Width < 1 || area.Height < 1 || !Finite(area) ||
            !Matrix4x4.Invert(projection, out var inverse) || !Finite(inverse)) return false;
        var center = area.Center + pan;
        var clip = Vector4.Transform(new Vector4(origin, 1), projection);
        if (clip.W <= 0.001f || clip.Z < 0 || clip.Z > clip.W) return false;
        var start = new Point(center.X + clip.X / clip.W * area.Width / 2,
            center.Y - clip.Y / clip.W * area.Height / 2);
        var destination = start + drag;
        if (space is MoveSpace.X or MoveSpace.Y or MoveSpace.Z)
        {
            var axis = space == MoveSpace.X ? Vector3.UnitX : space == MoveSpace.Y ? Vector3.UnitY : Vector3.UnitZ;
            var clipAxis = Vector4.Transform(new Vector4(axis, 0), projection);
            // The screen projection of a world axis is a line; its derivative
            // supplies direction even when a unit-length endpoint is behind us.
            var direction = new Vector(
                (clipAxis.X - clip.X / clip.W * clipAxis.W) / clip.W * area.Width / 2,
                -(clipAxis.Y - clip.Y / clip.W * clipAxis.W) / clip.W * area.Height / 2);
            if (!double.IsFinite(direction.Length) || direction.Length < 0.001) return false;
            var unit = direction / direction.Length;
            destination = start + unit * (drag.X * unit.X + drag.Y * unit.Y);
            if (!Ray(start, out _, out var startDirection) ||
                Vector3.Cross(axis, startDirection).LengthSquared() < 1e-5f ||
                !Ray(destination, out var rayStart, out var rayDirection)) return false;
            var alignment = Vector3.Dot(axis, rayDirection);
            var divisor = 1 - alignment * alignment;
            if (divisor < 1e-5f) return false;
            var offset = rayStart - origin;
            var travel = (Vector3.Dot(offset, axis) - alignment * Vector3.Dot(offset, rayDirection)) / divisor;
            delta = axis * travel;
        }
        else if (space == MoveSpace.Ground)
        {
            if (!Ray(destination, out var rayStart, out var rayDirection) ||
                Math.Abs(rayDirection.Y) < 0.001f ||
                !Ray(start, out _, out var startDirection) || Math.Abs(startDirection.Y) < 0.001f ||
                Math.Sign(rayDirection.Y) != Math.Sign(startDirection.Y)) return false;
            var travel = (origin.Y - rayStart.Y) / rayDirection.Y;
            if (travel < 0) return false;
            var offset = rayStart + rayDirection * travel - origin;
            delta = new Vector3(offset.X, 0, offset.Z);
        }
        else return false;
        var target = Vector4.Transform(new Vector4(origin + delta, 1), projection);
        return Finite(delta) && target.W > 0.001f && target.Z >= 0 && target.Z <= target.W;

        bool Ray(Point screen, out Vector3 first, out Vector3 direction)
        {
            first = direction = default;
            var x = (float)((screen.X - center.X) * 2 / area.Width);
            var y = (float)((center.Y - screen.Y) * 2 / area.Height);
            var near = Vector4.Transform(new Vector4(x, y, 0, 1), inverse);
            var mid = Vector4.Transform(new Vector4(x, y, 0.5f, 1), inverse);
            if (Math.Abs(near.W) < 1e-8f || Math.Abs(mid.W) < 1e-8f) return false;
            first = new Vector3(near.X, near.Y, near.Z) / near.W;
            var middle = new Vector3(mid.X, mid.Y, mid.Z) / mid.W;
            direction = Vector3.Normalize(middle - first);
            return Finite(first) && Finite(direction);
        }
    }

    internal static bool TryMoveByWorldDelta(GamesViewportNode node, Vector3 worldDelta,
        out GamesViewportTransformEventArgs? proposal)
    {
        proposal = null;
        if (!node.CanTransform || node.HudBounds is not null || !Finite(worldDelta) ||
            !Matrix4x4.Invert(node.ParentWorldTransform, out var inverse) || !Finite(inverse)) return false;
        var position = node.Position + Vector3.TransformNormal(worldDelta, inverse);
        if (!Finite(position) || Math.Max(Math.Abs(position.X), Math.Max(Math.Abs(position.Y), Math.Abs(position.Z))) > 1e9) return false;
        proposal = new(node.NodePath, position, node.RotationDegrees, node.Scale);
        return true;
    }

    internal static bool TryRotate(GamesViewportNode node, double degrees, out GamesViewportTransformEventArgs? proposal)
    {
        proposal = null;
        if (!node.CanTransform || !node.CanRotateScale || node.HudBounds is not null || !double.IsFinite(degrees)) return false;
        var rotation = node.RotationDegrees;
        if (node.Is2D) rotation.Z = NormalizeDegrees(rotation.Z + degrees);
        else rotation.Y = NormalizeDegrees(rotation.Y + degrees);
        proposal = new(node.NodePath, node.Position, rotation, node.Scale);
        return true;
    }
    private static float NormalizeDegrees(double degrees) => (float)((degrees + 180) % 360 + 360) % 360 - 180;

    internal static bool TryScale(GamesViewportNode node, double multiplier, out GamesViewportTransformEventArgs? proposal)
    {
        proposal = null;
        if (!node.CanTransform || !node.CanRotateScale || node.HudBounds is not null || !double.IsFinite(multiplier) || multiplier <= 0) return false;
        var values = node.Is2D ? new[] { Math.Abs(node.Scale.X), Math.Abs(node.Scale.Y) } :
            new[] { Math.Abs(node.Scale.X), Math.Abs(node.Scale.Y), Math.Abs(node.Scale.Z) };
        if (values.Any(v => !float.IsFinite(v) || v < 1e-10)) return false;
        var lower = MinimumScale / values.Min(); var upper = MaximumScale / values.Max();
        if (lower > upper) return false;
        var factor = (float)Math.Clamp(multiplier, lower, upper);
        var scale = node.Scale * factor;
        if (node.Is2D) scale.Z = node.Scale.Z;
        if (!Finite(scale)) return false;
        proposal = new(node.NodePath, node.Position, node.RotationDegrees, scale);
        return true;
    }

    private GamesViewportNode PreviewNode(GamesViewportNode node)
    {
        if (_proposal is not { } edit || _dragNode is null || node.NodePath != edit.NodePath) return node;
        if (edit.HudBounds is { } hud) return node with { HudBounds = hud };
        Matrix4x4 world;
        if (Tool == GamesSceneTool.Move)
        {
            // Translation preserves every original basis entry, including supported moves of a sheared basis.
            world = node.WorldTransform;
            var worldDelta = Vector3.TransformNormal(edit.Position - node.Position, node.ParentWorldTransform);
            world.M41 += worldDelta.X; world.M42 += worldDelta.Y; world.M43 += worldDelta.Z;
        }
        else
        {
            var radians = edit.RotationDegrees * (MathF.PI / 180);
            var local = Matrix4x4.CreateScale(edit.Scale) * Matrix4x4.CreateRotationZ(radians.Z) *
                Matrix4x4.CreateRotationX(radians.X) * Matrix4x4.CreateRotationY(radians.Y) * Matrix4x4.CreateTranslation(edit.Position);
            world = local * node.ParentWorldTransform;
        }
        return node with { Position = edit.Position, RotationDegrees = edit.RotationDegrees, Scale = edit.Scale, WorldTransform = world };
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!DrawingArea.Contains(e.GetPosition(this)) || _drag != DragKind.None) return;
        PrepareProjection(); Zoom(Math.Exp(Math.Clamp(e.Delta.Y, -5, 5) * 0.14)); e.Handled = true;
    }
    private void Zoom(double factor)
    {
        if (ViewKind == GamesSceneViewKind.Perspective3D) _distance = Math.Clamp(_distance / factor, 0.05, 1e10);
        else if (ViewKind == GamesSceneViewKind.Hud) _hudZoom = Math.Clamp(_hudZoom * factor, 0.1, 20);
        else _pixelsPerUnit = Math.Clamp(_pixelsPerUnit * factor, 0.0000001, 10000);
        InvalidateVisual();
        RaiseViewChanged();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return;
        if (e.Key == Key.Escape && _drag != DragKind.None)
        {
            var inPreview = ShowHudOverlay;
            CancelDrag();
            // Escape precedence is preview > gesture > overlay: in preview the
            // key bubbles to the page to exit preview after cancelling the drag.
            e.Handled = !inPreview; return;
        }
        if (_drag != DragKind.None) return;
        PrepareProjection();
        if (e.Key == Key.F) { FitToScene(SelectedPath is not null); e.Handled = true; return; }
        if (e.Key is Key.Add or Key.OemPlus) { Zoom(1.2); e.Handled = true; return; }
        if (e.Key is Key.Subtract or Key.OemMinus) { Zoom(1 / 1.2); e.Handled = true; return; }
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)) return;
        var nodes = _nodes.Where(n => n.HudBounds is not null ? ViewKind == GamesSceneViewKind.Hud || ShowHudOverlay :
            ViewKind != GamesSceneViewKind.Hud && (ViewKind != GamesSceneViewKind.Perspective3D || !n.Is2D)).ToArray();
        if (nodes.Length == 0) return;
        var index = Array.FindIndex(nodes, n => n.NodePath == SelectedPath);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && index >= 0 && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var node = nodes[index];
            var dx = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
            var dy = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
            GamesViewportTransformEventArgs? edit = null;
            // Keyboard nudges are transformations too: when Move snapping is
            // enabled the saved increment quantises them (Games V3.1 §4/D11),
            // exactly as a drag delta is quantised from the original transform.
            if (node.CanTransform && node.HudBounds is { } hud)
            {
                var stepX = SnapSettings.MoveEnabled ? GamesSnapSettings.Quantize(dx, SnapSettings.MoveIncrement) : dx;
                var stepY = SnapSettings.MoveEnabled ? GamesSnapSettings.Quantize(dy, SnapSettings.MoveIncrement) : dy;
                edit = new(node.NodePath, node.Position, node.RotationDegrees, node.Scale, new(hud.X + stepX, hud.Y + stepY, hud.Width, hud.Height));
            }
            else if (node.HudBounds is null)
            {
                var amount = node.Is2D ? 1f : 0.1f;
                var delta = node.Is2D ? new Vector3(dx * amount, dy * amount, 0) : new Vector3(dx * amount, 0, dy * amount);
                delta = SnapSettings.QuantizeMoveDelta(delta);
                TryMoveByWorldDelta(node, delta, out edit);
            }
            if (edit is not null) TransformProposed?.Invoke(this, edit);
        }
        else
        {
            index = e.Key switch
            {
                Key.Home => 0, Key.End => nodes.Length - 1,
                Key.Left or Key.Up => index < 0 ? nodes.Length - 1 : (index + nodes.Length - 1) % nodes.Length,
                _ => (index + 1) % nodes.Length
            };
            SelectNode(nodes[index].NodePath);
        }
        e.Handled = true;
    }

    private void UpdateAccessibleName()
    {
        var selected = _nodes.FirstOrDefault(n => n.NodePath == SelectedPath);
        AutomationProperties.SetName(this, $"{ViewKind}{(_orthographic && ViewKind == GamesSceneViewKind.Perspective3D ? " orthographic" : "")} scene viewport, {_nodes.Count} declared nodes" +
            (selected is null ? ", no selection" : $", selected {selected.Name}, {DisplayType(selected.Type)}, {selected.NodePath}"));
    }
    protected override AutomationPeer OnCreateAutomationPeer() => new ViewportAutomationPeer(this);
    private sealed class ViewportAutomationPeer(GamesSceneViewport owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
        protected override string GetClassNameCore() => nameof(GamesSceneViewport);
    }
}
