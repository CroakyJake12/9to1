namespace Haven.Application.Games;

public enum GodotAuthoringView { TwoD, Ui }
public enum GodotAuthoringTool { Select, Move, Resize, Pan, Rotate, Scale }
public enum GodotAuthoringNodeKind { Node, Node2D, Sprite2D, Control, Label, Button, TextureRect, ColorRect, Panel, TextEdit, CanvasLayer, CollisionShape2D }
public enum GodotAuthoringShape2DKind { Rectangle, Circle, Capsule }

public readonly record struct GodotAuthoringVector(double X, double Y);
public readonly record struct GodotAuthoringEdges(double Left, double Top, double Right, double Bottom);
public readonly record struct GodotAuthoringTransform(double Xx, double Xy, double Yx, double Yy, double Tx, double Ty)
{
    public static GodotAuthoringTransform Identity => new(1, 0, 0, 1, 0, 0);
}
public readonly record struct GodotAuthoringColor(double R, double G, double B, double A = 1)
{
    public static GodotAuthoringColor White => new(1, 1, 1, 1);
}

/// <summary>The native theme owner supplies primitive colours; the engine owns no application chrome.</summary>
public sealed record GodotAuthoringTheme(GodotAuthoringColor Background, GodotAuthoringColor Grid,
    GodotAuthoringColor Outline, GodotAuthoringColor Selection);
public sealed record GodotAuthoringCamera(GodotAuthoringVector Offset, double Zoom = 1);

/// <summary>Primitive data for a passive authoring overlay, never an owner resource path or active physics shape.
/// Rectangle uses Size, Circle uses Radius, Capsule uses Radius and Height. Unused fields remain zero.</summary>
public sealed record GodotAuthoringShape2D(GodotAuthoringShape2DKind Kind,
    GodotAuthoringVector Size = default, double Radius = 0, double Height = 0);

/// <summary>Explicitly admitted PNG bytes. Id is an opaque caller key, never a filesystem path.</summary>
public sealed record GodotAuthoringAsset(string Id, ReadOnlyMemory<byte> PngBytes);

/// <summary>
/// A bounded projection of declarative scene data. No scripts, expressions, packed scenes or resource paths are accepted.
/// Id and ParentId are opaque stable identities, not Godot object names. Editable is a host admission decision.
/// </summary>
public sealed record GodotAuthoringNode(string Id, string? ParentId, GodotAuthoringNodeKind Kind)
{
    public string? Name { get; init; }
    public bool Visible { get; init; } = true;
    public bool Editable { get; init; }
    /// <summary>Node2D only: an inert authoring marker for a source Camera2D; never activates a camera.</summary>
    public bool CameraMarker { get; init; }
    /// <summary>CollisionShape2D only: explicitly admitted primitive geometry drawn using the authoring theme.</summary>
    public GodotAuthoringShape2D? Shape { get; init; }
    /// <summary>CollisionShape2D only: distinguishes disabled collision source state in the passive overlay.</summary>
    public bool Disabled { get; init; }
    /// <summary>CanvasLayer only: distinct non-zero layer in -1024..1024. Other kinds retain zero.
    /// This first slice supports fixed-screen identity layers; no transform or viewport-follow setting is admitted.</summary>
    public int Layer { get; init; }
    public int ZIndex { get; init; }
    public bool ZAsRelative { get; init; } = true;
    public bool TopLevel { get; init; }
    public GodotAuthoringTransform Transform { get; init; } = GodotAuthoringTransform.Identity;
    public GodotAuthoringEdges Anchors { get; init; }
    public GodotAuthoringEdges Offsets { get; init; }
    public GodotAuthoringVector Minimum { get; init; }
    public int GrowHorizontal { get; init; } = 1;
    public int GrowVertical { get; init; } = 1;
    public double RotationRadians { get; init; }
    public GodotAuthoringVector Scale { get; init; } = new(1, 1);
    public GodotAuthoringVector Pivot { get; init; }
    public bool ClipContents { get; init; }
    public string Text { get; init; } = "";
    public string? TextureId { get; init; }
    public bool Centered { get; init; } = true;
    public GodotAuthoringVector Offset { get; init; }
    public bool FlipH { get; init; }
    public bool FlipV { get; init; }
    public int ExpandMode { get; init; }
    public int StretchMode { get; init; }
    public GodotAuthoringColor Color { get; init; } = GodotAuthoringColor.White;
    public GodotAuthoringColor Modulate { get; init; } = GodotAuthoringColor.White;
    public int? FontSize { get; init; }
    public GodotAuthoringColor? FontColor { get; init; }
    public GodotAuthoringColor? BackgroundColor { get; init; }
}

/// <summary>
/// Sequence is a strictly increasing host generation for every published snapshot, including selection/tool changes.
/// SceneId binds the snapshot to an opaque project/scene session; the page additionally fences source SHA and node identity.
/// </summary>
public sealed record GodotAuthoringState(string SceneId, long Sequence, long Revision, GodotAuthoringView View,
    GodotAuthoringVector Canvas, string? SelectedNodeId, GodotAuthoringTool Tool,
    IReadOnlyList<GodotAuthoringNode> Nodes, GodotAuthoringTheme Theme, GodotAuthoringCamera? Camera = null);

/// <summary>Engine gestures are proposals only. The host validates current source identity before accepting or persisting one.</summary>
public abstract record GodotAuthoringProposal(string SceneId, long Sequence, long Revision);
public sealed record GodotAuthoringSelectProposal(string SceneId, long Sequence, long Revision, string? NodeId)
    : GodotAuthoringProposal(SceneId, Sequence, Revision);
/// <summary>Exactly one of Position (Node2D or a passive collision overlay) and Offsets (Control) is supplied by the protocol parser.</summary>
public sealed record GodotAuthoringMoveProposal(string SceneId, long Sequence, long Revision, string NodeId,
    GodotAuthoringVector? Position, GodotAuthoringEdges? Offsets)
    : GodotAuthoringProposal(SceneId, Sequence, Revision);
public sealed record GodotAuthoringResizeProposal(string SceneId, long Sequence, long Revision, string NodeId,
    GodotAuthoringEdges Offsets)
    : GodotAuthoringProposal(SceneId, Sequence, Revision);

/// <summary>A relative 2D angle or uniform scale factor, applied to the admitted source node.</summary>
public sealed record GodotAuthoringRotateProposal(string SceneId, long Sequence, long Revision, string NodeId, double Degrees)
    : GodotAuthoringProposal(SceneId, Sequence, Revision);
public sealed record GodotAuthoringScaleProposal(string SceneId, long Sequence, long Revision, string NodeId, double Factor)
    : GodotAuthoringProposal(SceneId, Sequence, Revision);

/// <summary>Two-dimensional editor camera only; accepting this proposal never changes authored scene data.</summary>
public sealed record GodotAuthoringCameraProposal(string SceneId, long Sequence, long Revision,
    GodotAuthoringVector Offset, double Zoom)
    : GodotAuthoringProposal(SceneId, Sequence, Revision);

/// <summary>Viewport input for transient chrome, not a scene edit.</summary>
public sealed record GodotAuthoringPointerDownProposal(string SceneId, long Sequence, long Revision)
    : GodotAuthoringProposal(SceneId, Sequence, Revision);

/// <summary>Actual donor canvas-space corners after layout. Arrays returned by the bridge are immutable snapshots.</summary>
public sealed record GodotAuthoringLayoutNode(string Id, IReadOnlyList<GodotAuthoringVector> Corners,
    bool Visible, GodotAuthoringVector? Position = null, GodotAuthoringVector? Size = null);

/// <summary>Layout belongs to this exact applied state, including its camera; missing protocol layout produces an empty list.</summary>
public sealed record GodotAuthoringAppliedLayout(string SceneId, long Sequence, long Revision,
    IReadOnlyList<GodotAuthoringLayoutNode> Nodes);
