using System.Text.Json;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed record GamesAuthoringProjectionResult(GodotAuthoringState? State, IReadOnlyList<string> Warnings)
{
    public bool IsSupported => State is not null;
}

/// <summary>
/// Projects an already admitted, declarative scene into the closed authoring protocol.
/// This owns no files, image decoding, scripts, resource loading or source mutation.
/// It preserves actual parent identities: a generic Node remains a non-CanvasItem,
/// and mixed Control/Node2D ancestors are resolved by the real renderer, not flattened.
/// Unsupported geometry refuses the snapshot explicitly, retaining the source editor.
/// </summary>
internal static class GamesAuthoringProjection
{
    private const int MaximumNodes = 512;
    private const int MaximumTextures = 64;
    private const int MaximumWarnings = 64;
    private const double MaximumMagnitude = 1_000_000;
    private const long MaximumExactInteger = 9_007_199_254_740_991;
    private static readonly HashSet<string> PassiveCanvasTypes = new(StringComparer.Ordinal)
    { "CharacterBody2D", "RigidBody2D", "StaticBody2D", "AnimatableBody2D", "Area2D", "Marker2D", "AudioStreamPlayer2D" };
    private static readonly HashSet<string> GenericNodeTypes = new(StringComparer.Ordinal)
    { "Node", "Timer", "AnimationPlayer", "AnimationTree", "AudioStreamPlayer", "WorldEnvironment" };
    private static readonly HashSet<string> CanvasLayerFields = new(StringComparer.Ordinal)
    {
        "layer", "visible", "offset", "rotation", "scale", "transform", "follow_viewport_enabled", "follow_viewport_scale",
        "script", "process_mode", "process_priority", "process_physics_priority", "process_thread_group", "editor_description",
        "unique_name_in_owner"
    };
    private static readonly HashSet<string> CommonFields = new(StringComparer.Ordinal)
    {
        "visible", "top_level", "z_index", "z_as_relative", "modulate", "self_modulate", "script",
        "show_behind_parent", "y_sort_enabled", "clip_children", "visibility_layer", "texture_filter", "texture_repeat",
        "process_mode", "process_priority", "process_physics_priority", "process_thread_group", "editor_description",
        "unique_name_in_owner"
    };
    private static readonly HashSet<string> TransformFields = new(StringComparer.Ordinal)
    { "position", "rotation", "rotation_degrees", "scale", "skew", "transform" };
    private static readonly HashSet<string> CameraFields = new(StringComparer.Ordinal)
    {
        "anchor_mode", "custom_viewport", "enabled", "ignore_rotation", "offset", "zoom", "process_callback",
        "position_smoothing_enabled", "position_smoothing_speed", "rotation_smoothing_enabled", "rotation_smoothing_speed",
        "limit_enabled", "limit_left", "limit_top", "limit_right", "limit_bottom", "limit_smoothed",
        "drag_horizontal_enabled", "drag_vertical_enabled", "drag_horizontal_offset", "drag_vertical_offset",
        "drag_left_margin", "drag_top_margin", "drag_right_margin", "drag_bottom_margin",
        "editor_draw_screen", "editor_draw_limits", "editor_draw_drag_margin"
    };
    private static readonly HashSet<string> CollisionShapeFields = new(StringComparer.Ordinal)
    { "shape", "disabled", "one_way_collision", "one_way_collision_direction", "one_way_collision_margin", "debug_color" };
    private static readonly HashSet<string> ControlFields = new(StringComparer.Ordinal)
    {
        "anchor_left", "anchor_top", "anchor_right", "anchor_bottom", "offset_left", "offset_top", "offset_right", "offset_bottom",
        "custom_minimum_size", "grow_horizontal", "grow_vertical", "rotation", "rotation_degrees", "scale", "pivot_offset",
        "clip_contents", "layout_mode", "anchors_preset", "size_flags_horizontal", "size_flags_vertical", "size_flags_stretch_ratio",
        "mouse_filter", "mouse_force_pass_scroll_events", "mouse_default_cursor_shape", "focus_mode", "focus_next", "focus_previous",
        "focus_neighbor_left", "focus_neighbor_top", "focus_neighbor_right", "focus_neighbor_bottom", "tooltip_text",
        "theme_override_font_sizes/font_size", "theme_override_colors/font_color"
    };
    private static readonly HashSet<string> SpriteFields = new(StringComparer.Ordinal)
    { "texture", "centered", "offset", "flip_h", "flip_v", "hframes", "vframes", "frame", "region_enabled", "region_rect", "region_filter_clip_enabled" };
    private static readonly HashSet<string> TextureRectFields = new(StringComparer.Ordinal)
    { "texture", "expand_mode", "stretch_mode", "flip_h", "flip_v" };
    private static readonly HashSet<string> PassivePhysicsFields = new(StringComparer.Ordinal)
    {
        "collision_layer", "collision_mask", "collision_priority", "input_pickable", "motion_mode", "floor_stop_on_slope",
        "floor_constant_speed", "floor_block_on_wall", "floor_max_angle", "floor_snap_length", "wall_min_slide_angle",
        "up_direction", "safe_margin", "max_slides", "platform_floor_layers", "platform_wall_layers", "platform_on_leave",
        "mass", "inertia", "center_of_mass_mode", "center_of_mass", "gravity_scale", "linear_damp_mode", "linear_damp",
        "angular_damp_mode", "angular_damp", "linear_velocity", "angular_velocity", "constant_force", "constant_torque",
        "freeze", "freeze_mode", "lock_rotation", "sleeping", "can_sleep", "continuous_cd", "contact_monitor",
        "max_contacts_reported", "physics_material_override", "constant_linear_velocity", "constant_angular_velocity",
        "monitoring", "monitorable", "gravity_space_override", "gravity_point", "gravity_point_unit_distance", "gravity_point_center",
        "gravity_direction", "gravity", "linear_damp_space_override", "angular_damp_space_override", "priority"
    };

    public static IReadOnlyList<string> GetTextureRequests(GodotSceneDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!document.IsEditable) throw new InvalidDataException("A malformed or ambiguous scene cannot request authoring textures.");
        var catalog = Catalog(document);
        return TextureRequests(document, catalog);
    }
    private static IReadOnlyList<string> TextureRequests(GodotSceneDocument document, IReadOnlyDictionary<string, GodotSceneResource> catalog)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in document.Nodes.Where(n => n.Type is "Sprite2D" or "TextureRect"))
        {
            var path = TexturePath(node, catalog);
            if (path is null) continue;
            if (paths.Add(path) && paths.Count > MaximumTextures)
                throw new InvalidDataException("This scene exceeds the 64 distinct PNG texture admission limit.");
        }
        return Array.AsReadOnly(paths.Order(StringComparer.Ordinal).ToArray());
    }

    public static GamesAuthoringProjectionResult Build(GodotSceneDocument document, GodotAuthoringView view,
        string sceneId, long sequence, long revision, GodotAuthoringVector canvas, string? selectedNodeId,
        GodotAuthoringTool tool, GodotAuthoringTheme theme, IReadOnlyDictionary<string, string> admittedTextureIdsByRelativePath,
        GamesAuthoringScriptLiterals? provenRuntimeOnly = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(admittedTextureIdsByRelativePath);
        OpaqueId(sceneId, "scene identity");
        if (sequence is < 1 or > MaximumExactInteger || revision is < 0 or > MaximumExactInteger
            || !Enum.IsDefined(view) || !Enum.IsDefined(tool))
            throw new InvalidDataException("The authoring generation, view or tool is invalid.");
        if (!Finite(canvas.X) || !Finite(canvas.Y) || canvas.X is < 1 or > 8192 || canvas.Y is < 1 or > 8192
            || canvas.X != Math.Truncate(canvas.X) || canvas.Y != Math.Truncate(canvas.Y) || canvas.X * canvas.Y > 16_000_000)
            throw new InvalidDataException("The authoring canvas must be a finite integer size within 8192 edges and 16 megapixels.");
        DemandColor(theme.Background); DemandColor(theme.Grid); DemandColor(theme.Outline); DemandColor(theme.Selection);
        var warnings = new List<string>();
        void Warn(string message)
        {
            if (warnings.Count < MaximumWarnings && !warnings.Contains(message, StringComparer.Ordinal)) warnings.Add(message);
        }
        GamesAuthoringProjectionResult Refuse(string reason)
        {
            if (warnings.Count == MaximumWarnings) warnings.RemoveAt(warnings.Count - 1);
            Warn("Engine authoring projection unavailable: " + reason + " The original scene remains available in Development.");
            return new(null, Array.AsReadOnly(warnings.ToArray()));
        }
        foreach (var warning in document.Warnings) Warn(warning);
        try
        {
            if (!document.IsEditable) return Refuse("the scene structure is malformed, ambiguous or exceeds the parser limits.");
            if (document.Nodes.Any(n => n.Type is null || n.Declaration.InstancePath is not null) || HasInstanceDeclaration(document))
                return Refuse("instanced or inherited scenes must be resolved explicitly; owner PackedScene resources are never loaded by this renderer.");
            if (document.Nodes.Any(n => !GodotSceneDocument.RegisteredNodeTypes.Contains(n.Type!, StringComparer.Ordinal)))
                return Refuse("one or more declared node types are outside the registered built-in scene types.");
            var byPath = document.Nodes.ToDictionary(n => n.NodePath, StringComparer.Ordinal);
            var included = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in document.Nodes.Where(n => n.TransformKind is GodotSceneTransformKind.Canvas2D or GodotSceneTransformKind.Control
                || n.Type == "CanvasLayer"))
            {
                var current = node;
                var visited = new HashSet<string>(StringComparer.Ordinal);
                while (true)
                {
                    if (!visited.Add(current.NodePath) || visited.Count > 32)
                        return Refuse("the canvas hierarchy is cyclic or exceeds 32 levels.");
                    included.Add(current.NodePath);
                    if (current.Parent is not { } parent) break;
                    if (!byPath.TryGetValue(parent, out var parentNode)) return Refuse("parent " + parent + " is not declared in this scene.");
                    current = parentNode;
                }
            }
            if (included.Count > MaximumNodes) return Refuse("the declared 2D/UI hierarchy exceeds 512 nodes.");
            var catalog = Catalog(document);
            _ = TextureRequests(document, catalog);
            var mapped = new Dictionary<string, GodotAuthoringNode>(StringComparer.Ordinal);
            var canvasLayers = new HashSet<int>();
            foreach (var source in document.Nodes.Where(n => included.Contains(n.NodePath)))
            {
                if (!source.IsEditable) return Refuse(source.Name + ": " + (source.ReadOnlyReason ?? "ambiguous source properties."));
                Identity(source.NodePath); if (source.Parent is { } parent) Identity(parent);
                DemandText(source.Name, 256, false);
                var kind = MapKind(source);
                if (source.Type != kind.ToString()) Warn(source.Name + ": the " + source.Type + " node contributes its declared hierarchy/transform only; its runtime behaviour is not executed.");
                if (kind == GodotAuthoringNodeKind.CanvasLayer)
                {
                    DemandFixedCanvasLayer(source);
                    var layer = Integer(source, "layer", 1, -1024, 1024);
                    if (layer == 0 || !canvasLayers.Add(layer))
                        throw Failure(source, "CanvasLayer requires a distinct non-zero layer; the default world canvas owns layer zero.");
                    mapped.Add(source.NodePath, new(source.NodePath, source.Parent, kind)
                    {
                        Name = source.Name, Layer = layer, Visible = Boolean(source, "visible", true), Editable = false
                    });
                    if (source.Property("script") is { RawValue: not "null" })
                        Warn("Attached scripts and exported runtime behaviour are not executed in this declarative authoring view.");
                    continue;
                }
                if (kind == GodotAuthoringNodeKind.Node)
                {
                    // Node3D and known non-CanvasItem ancestor types break canvas
                    // transform/visibility/modulate inheritance exactly like Node.
                    mapped.Add(source.NodePath, new(source.NodePath, source.Parent, kind) { Name = source.Name, Editable = false });
                    continue;
                }
                DemandSupportedProperties(document, source, kind, provenRuntimeOnly);
                var projected = new GodotAuthoringNode(source.NodePath, source.Parent, kind)
                {
                    Name = source.Name, Visible = Boolean(source, "visible", true),
                    TopLevel = Boolean(source, "top_level", false),
                    ZIndex = Integer(source, "z_index", 0, -4096, 4096),
                    ZAsRelative = Boolean(source, "z_as_relative", true),
                    Modulate = Color(source, "modulate", GodotAuthoringColor.White),
                    Editable = true
                };
                if (kind is GodotAuthoringNodeKind.Node2D or GodotAuthoringNodeKind.Sprite2D or GodotAuthoringNodeKind.CollisionShape2D)
                {
                    if (!source.HasSupportedTransform)
                        return Refuse(source.Name + ": " + (source.TransformNotice ?? "the transform cannot be read without guessing."));
                    var m = source.LocalTransform;
                    var transform = source.Property("transform") is { Kind: GodotSceneValueKind.Transform2D, Components.Count: 6 } raw
                        ? new GodotAuthoringTransform(raw.Components[0], raw.Components[1], raw.Components[2], raw.Components[3], raw.Components[4], raw.Components[5])
                        : new GodotAuthoringTransform(m.M11, m.M12, m.M21, m.M22, m.M41, m.M42);
                    foreach (var value in new[] { transform.Xx, transform.Xy, transform.Yx, transform.Yy, transform.Tx, transform.Ty }) DemandNumber(value);
                    var determinant = transform.Xx * transform.Yy - transform.Xy * transform.Yx;
                    var invertible = Math.Abs(determinant) >= 1e-9;
                    var basisTool = tool is GodotAuthoringTool.Rotate or GodotAuthoringTool.Scale;
                    var admitsBasis = kind is GodotAuthoringNodeKind.Node2D or GodotAuthoringNodeKind.Sprite2D
                        && source.Type != "Camera2D" && source.RotationDegrees is not null
                        && source.Scale is { X: > 0, Y: > 0 };
                    projected = projected with
                    {
                        Transform = transform,
                        Editable = invertible && (!basisTool || admitsBasis),
                        CameraMarker = source.Type == "Camera2D"
                    };
                    if (!invertible) Warn(source.Name + ": its singular transform is rendered read-only; gestures cannot invert it safely.");
                    if (projected.CameraMarker)
                        Warn("Camera2D is an inactive editor marker at its authored node transform. Enabled state, zoom, offset, limits and smoothing do not drive the authoring camera; its runtime view is not previewed here.");
                    if (kind == GodotAuthoringNodeKind.CollisionShape2D)
                    {
                        var disabled = Boolean(source, "disabled", false);
                        try
                        {
                            projected = projected with { Shape = document.ReadInlineCollisionShape2D(source.Identity), Disabled = disabled };
                            Warn("Collision shapes are passive authoring overlays of declared geometry. Physics, one-way collision and solver behavior are not executed; source debug colors are preserved while overlay styling follows the editor theme.");
                            if (disabled) Warn(source.Name + ": collision is disabled; its authoring overlay remains selectable and is crossed out.");
                        }
                        catch (InvalidDataException e)
                        {
                            projected = projected with { Kind = GodotAuthoringNodeKind.Node2D, Editable = false, Shape = null, Disabled = false };
                            Warn("Unsupported collision geometry is omitted. Affected nodes retain only a read-only hierarchy/transform entry, and their original shape references remain source-only.");
                            Warn(source.Name + ": " + e.Message);
                        }
                    }
                    if (kind == GodotAuthoringNodeKind.Sprite2D)
                        projected = projected with
                        {
                            Centered = Boolean(source, "centered", true), Offset = Vector(source, "offset", new(0, 0)),
                            FlipH = Boolean(source, "flip_h", false), FlipV = Boolean(source, "flip_v", false),
                            TextureId = AdmittedTexture(source, catalog, admittedTextureIdsByRelativePath)
                        };
                }
                else
                {
                    var layout = source.Control ?? throw Failure(source, "no literal Control layout is available.");
                    var anchors = new GodotAuthoringEdges(Number(source, "anchor_left", 0), Number(source, "anchor_top", 0),
                        Number(source, "anchor_right", 0), Number(source, "anchor_bottom", 0));
                    foreach (var value in new[] { anchors.Left, anchors.Top, anchors.Right, anchors.Bottom })
                        if (value is < 0 or > 1) throw Failure(source, "anchors outside zero to one cannot be projected.");
                    var minimum = Vector(source, "custom_minimum_size", new(0, 0));
                    if (minimum.X < 0 || minimum.Y < 0) throw Failure(source, "minimum size cannot be negative.");
                    if (source.Property("rotation") is not null && source.Property("rotation_degrees") is not null)
                        throw Failure(source, "rotation and rotation_degrees are both authored.");
                    var rotation = source.Property("rotation_degrees") is not null
                        ? Number(source, "rotation_degrees", 0) * Math.PI / 180 : Number(source, "rotation", 0);
                    var scale = Vector(source, "scale", new(1, 1));
                    projected = projected with
                    {
                        Anchors = anchors,
                        Offsets = new(Number(source, "offset_left", 0), Number(source, "offset_top", 0),
                            Number(source, "offset_right", 0), Number(source, "offset_bottom", 0)),
                        Minimum = minimum,
                        GrowHorizontal = Integer(source, "grow_horizontal", 1, 0, 2),
                        GrowVertical = Integer(source, "grow_vertical", 1, 0, 2),
                        RotationRadians = rotation, Scale = scale, Pivot = Vector(source, "pivot_offset", new(0, 0)),
                        ClipContents = Boolean(source, "clip_contents", false),
                        FontSize = source.Property("theme_override_font_sizes/font_size") is null ? null
                            : Integer(source, "theme_override_font_sizes/font_size", 16, 1, 256),
                        FontColor = source.Property("theme_override_colors/font_color") is null ? null
                            : Color(source, "theme_override_colors/font_color", GodotAuthoringColor.White),
                        Editable = layout.IsSupported && rotation == 0 && scale == new GodotAuthoringVector(1, 1)
                    };
                    if (!projected.Editable) Warn(source.Name + ": its literal rotated/scaled/pivot layout is rendered read-only; use source for these transforms.");
                    if (kind is GodotAuthoringNodeKind.Label or GodotAuthoringNodeKind.Button or GodotAuthoringNodeKind.TextEdit)
                    {
                        var text = Text(source, "text", ""); DemandText(text, 4096, true);
                        projected = projected with { Text = text };
                    }
                    if (kind == GodotAuthoringNodeKind.TextureRect)
                        projected = projected with
                        {
                            TextureId = AdmittedTexture(source, catalog, admittedTextureIdsByRelativePath),
                            ExpandMode = Integer(source, "expand_mode", 0, 0, 5), StretchMode = Integer(source, "stretch_mode", 0, 0, 6),
                            FlipH = Boolean(source, "flip_h", false), FlipV = Boolean(source, "flip_v", false)
                        };
                    if (kind == GodotAuthoringNodeKind.ColorRect)
                        projected = projected with { Color = Color(source, "color", GodotAuthoringColor.White) };
                }
                if (source.Property("script") is { RawValue: not "null" })
                    Warn("Attached scripts and exported runtime behaviour are not executed in this declarative authoring view.");
                mapped.Add(source.NodePath, projected);
            }
            // A read-only/singular CanvasItem ancestor must not leave a child with
            // active handles. Generic Node parents, CanvasLayer canvas boundaries
            // and top_level break that transform chain without flattening hierarchy.
            bool Editable(GodotAuthoringNode node)
            {
                if (!node.Editable) return false;
                if (node.TopLevel || node.ParentId is null) return true;
                var parent = mapped[node.ParentId];
                return parent.Kind is GodotAuthoringNodeKind.Node or GodotAuthoringNodeKind.CanvasLayer || Editable(parent);
            }
            var nodes = document.Nodes.Where(n => mapped.ContainsKey(n.NodePath)).Select(n =>
            {
                var node = mapped[n.NodePath]; var editable = Editable(node);
                if (node.Editable && !editable) Warn(n.Name + ": handles are read-only because an applicable canvas ancestor is read-only.");
                return node with { Editable = editable };
            }).ToArray();
            if (nodes.Length == 0) Warn("This scene contains no declared 2D or Control nodes to project.");
            if (selectedNodeId is not null && !mapped.ContainsKey(selectedNodeId))
            { Warn("The selected object is outside this declared 2D/UI projection."); selectedNodeId = null; }
            var state = new GodotAuthoringState(sceneId, sequence, revision, view, canvas, selectedNodeId, tool,
                Array.AsReadOnly(nodes), theme);
            // This full record is more verbose than the closed wire shape. Leave
            // substantial room for wire identity/asset metadata beneath its 1 MiB cap.
            if (JsonSerializer.SerializeToUtf8Bytes(state).Length > 768 * 1024)
                return Refuse("the bounded node/text snapshot exceeds the safe protocol payload budget.");
            return new(state, Array.AsReadOnly(warnings.ToArray()));
        }
        catch (InvalidDataException e) { return Refuse(e.Message); }
    }

    /// <summary>Whether this CanvasItem belongs to the default world canvas. A neutral
    /// Node or top_level breaks transform inheritance, but never escapes a CanvasLayer.
    /// The complete structural chain determines membership; no geometry is calculated.</summary>
    public static bool IsWorldCanvasItem(GodotAuthoringState state, string nodeId)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(state.Nodes);
        if (state.Nodes.Count > MaximumNodes || string.IsNullOrEmpty(nodeId)) return false;
        var byId = new Dictionary<string, GodotAuthoringNode>(StringComparer.Ordinal);
        foreach (var item in state.Nodes)
            if (item is null || string.IsNullOrEmpty(item.Id) || !byId.TryAdd(item.Id, item)) return false;
        if (!byId.TryGetValue(nodeId, out var node) || !Enum.IsDefined(node.Kind)
            || node.Kind is GodotAuthoringNodeKind.Node or GodotAuthoringNodeKind.CanvasLayer) return false;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            if (!visited.Add(node.Id) || visited.Count > 32 || !Enum.IsDefined(node.Kind)
                || node.Kind == GodotAuthoringNodeKind.CanvasLayer) return false;
            if (node.ParentId is null) return true;
            if (!byId.TryGetValue(node.ParentId, out var parent)) return false;
            node = parent;
        }
    }

    private static GodotAuthoringNodeKind MapKind(GodotSceneDocumentNode node)
    {
        if (node.Type == "Camera2D") return GodotAuthoringNodeKind.Node2D;
        if (node.Type is { } type && Enum.TryParse<GodotAuthoringNodeKind>(type, false, out var kind) && kind.ToString() == type) return kind;
        if (node.Type is { } passive && PassiveCanvasTypes.Contains(passive)) return GodotAuthoringNodeKind.Node2D;
        if (node.TransformKind == GodotSceneTransformKind.Spatial3D || node.Type is { } generic && GenericNodeTypes.Contains(generic))
            return GodotAuthoringNodeKind.Node;
        throw Failure(node, "the " + node.Type + " type is not in the renderer's declarative type set.");
    }

    private static void DemandSupportedProperties(GodotSceneDocument document, GodotSceneDocumentNode node,
        GodotAuthoringNodeKind kind, GamesAuthoringScriptLiterals? provenRuntimeOnly)
    {
        var control = kind is not (GodotAuthoringNodeKind.Node or GodotAuthoringNodeKind.CanvasLayer
            or GodotAuthoringNodeKind.Node2D or GodotAuthoringNodeKind.Sprite2D or GodotAuthoringNodeKind.CollisionShape2D);
        foreach (var property in node.Properties)
        {
            var name = property.Name;
            if (CommonFields.Contains(name) || name.StartsWith("metadata/", StringComparison.Ordinal)
                || !control && TransformFields.Contains(name) || control && ControlFields.Contains(name)
                || kind == GodotAuthoringNodeKind.Sprite2D && SpriteFields.Contains(name)
                || kind == GodotAuthoringNodeKind.TextureRect && TextureRectFields.Contains(name)
                || kind == GodotAuthoringNodeKind.ColorRect && name == "color"
                || node.Type == "Camera2D" && CameraFields.Contains(name)
                || node.Type == "CollisionShape2D" && CollisionShapeFields.Contains(name)
                || kind is GodotAuthoringNodeKind.Label or GodotAuthoringNodeKind.Button or GodotAuthoringNodeKind.TextEdit && name == "text"
                || node.Type is { } passive && PassiveCanvasTypes.Contains(passive) && PassivePhysicsFields.Contains(name)) continue;
            // Only explicitly qualified, source-proven typed script values are
            // safely omitted. Keep all actual geometry and resource refusals.
            if (provenRuntimeOnly?.Covers(document, node, property) == true) continue;
            throw Failure(node, "property '" + name + "' is not projected; refusing to substitute its default geometry or appearance.");
        }
        if (Boolean(node, "show_behind_parent", false) || Boolean(node, "y_sort_enabled", false)
            || Integer(node, "clip_children", 0, 0, 2) != 0 || Integer(node, "visibility_layer", 1, 0, int.MaxValue) != 1
            || Integer(node, "texture_filter", 0, 0, 6) != 0 || Integer(node, "texture_repeat", 0, 0, 3) != 0
            || Color(node, "self_modulate", GodotAuthoringColor.White) != GodotAuthoringColor.White)
            throw Failure(node, "authored canvas sorting, masking, texture sampling or self-modulation requires unsupported renderer fields.");
        if (control && Integer(node, "layout_mode", 0, 0, 3) == 2)
            throw Failure(node, "container-managed layout requires its actual Container and is not projected as free offsets.");
        if (kind == GodotAuthoringNodeKind.Sprite2D && (Integer(node, "hframes", 1, 1, 16384) != 1
            || Integer(node, "vframes", 1, 1, 16384) != 1 || Integer(node, "frame", 0, 0, int.MaxValue) != 0
            || Boolean(node, "region_enabled", false)))
            throw Failure(node, "sprite sheets and regions are not represented by a whole-PNG texture.");
    }

    private static void DemandFixedCanvasLayer(GodotSceneDocumentNode node)
    {
        foreach (var property in node.Properties)
            if (!CanvasLayerFields.Contains(property.Name) && !property.Name.StartsWith("metadata/", StringComparison.Ordinal))
                throw Failure(node, "CanvasLayer property '" + property.Name + "' is not supported by the fixed-screen authoring projection.");
        if (Vector(node, "offset", new(0, 0)) != new GodotAuthoringVector(0, 0)
            || Number(node, "rotation", 0) != 0 || Vector(node, "scale", new(1, 1)) != new GodotAuthoringVector(1, 1))
            throw Failure(node, "CanvasLayer offset, rotation and scale must retain their identity values for fixed-screen authoring.");
        if (node.Property("transform") is { } transform && (transform.Kind != GodotSceneValueKind.Transform2D
            || transform.Components.Count != 6 || !transform.Components.SequenceEqual(new double[] { 1, 0, 0, 1, 0, 0 })))
            throw Failure(node, "CanvasLayer transform must be an exact identity Transform2D literal.");
        if (Boolean(node, "follow_viewport_enabled", false) || Number(node, "follow_viewport_scale", 1) != 1)
            throw Failure(node, "CanvasLayer viewport following is not supported; follow_viewport_enabled must be false and follow_viewport_scale must be one.");
    }

    private static IReadOnlyDictionary<string, GodotSceneResource> Catalog(GodotSceneDocument document)
    {
        var outline = GodotSceneOutline.Parse(document.SourceText, document.SceneRelativePath);
        if (outline.Truncated) throw new InvalidDataException("The scene resource catalog is incomplete.");
        return outline.Resources.GroupBy(r => r.Id, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
    }
    private static bool HasInstanceDeclaration(GodotSceneDocument document)
    {
        // The outline intentionally exposes only successfully resolved instance
        // links. Also reject an unresolved/placeholder instance attribute on an
        // otherwise typed node, without mistaking quoted names for attributes.
        var declarations = document.Nodes.Select(n => n.Declaration.SourceLine).ToHashSet();
        using var reader = new StringReader(document.SourceText);
        var number = 0;
        while (reader.ReadLine() is { } line)
        {
            if (!declarations.Contains(++number)) continue;
            var quoted = false; var escaped = false;
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (quoted)
                {
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') quoted = false;
                    continue;
                }
                if (c == '"') { quoted = true; continue; }
                if (c == ';' || c == ']') break;
                if (!(char.IsAsciiLetter(c) || c == '_')) continue;
                var start = i;
                while (i + 1 < line.Length && (char.IsAsciiLetterOrDigit(line[i + 1]) || line[i + 1] == '_')) i++;
                var name = line[start..(i + 1)];
                if (name is not ("instance" or "instance_placeholder")) continue;
                var next = i + 1;
                while (next < line.Length && char.IsWhiteSpace(line[next])) next++;
                if (next < line.Length && line[next] == '=') return true;
            }
        }
        return false;
    }
    private static string? TexturePath(GodotSceneDocumentNode node, IReadOnlyDictionary<string, GodotSceneResource> catalog)
    {
        var property = node.Property("texture");
        if (property is null || property.RawValue.Trim() == "null") return null;
        var raw = property.RawValue.Trim();
        if (!raw.StartsWith("ExtResource(", StringComparison.Ordinal) || !raw.EndsWith(')'))
            throw Failure(node, "texture is not a single external PNG resource; built-in/procedural textures are not loaded.");
        var argument = raw[12..^1].Trim();
        string? id;
        try { id = JsonSerializer.Deserialize<string>(argument); }
        catch (JsonException) { throw Failure(node, "texture resource ID is not an exact quoted literal."); }
        if (id is null || !catalog.TryGetValue(id, out var resource) || resource.Type != "Texture2D")
            throw Failure(node, "texture resource ID is missing, duplicated or has an unsupported type.");
        var path = resource.RelativePath;
        if (path is null || GodotDiagnostics.SafeProjectRelativePath(path) != path)
            throw Failure(node, "texture has no safely resolved project-relative path.");
        if (!Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw Failure(node, "only explicitly admitted PNG textures are currently supported (" + path + ").");
        return path;
    }
    private static string? AdmittedTexture(GodotSceneDocumentNode node, IReadOnlyDictionary<string, GodotSceneResource> catalog,
        IReadOnlyDictionary<string, string> admitted)
    {
        var path = TexturePath(node, catalog);
        if (path is null) return null;
        if (!admitted.TryGetValue(path, out var id)) throw Failure(node, "PNG texture " + path + " has not been admitted by the workspace.");
        OpaqueId(id, "texture identity"); return id;
    }
    private static double Number(GodotSceneDocumentNode node, string key, double fallback)
    {
        var p = node.Property(key);
        if (p is null) return fallback;
        if (p.Kind != GodotSceneValueKind.Number || p.Number is not { } value || !Finite(value))
            throw Failure(node, key + " must be a finite bounded number literal.");
        return value;
    }
    private static int Integer(GodotSceneDocumentNode node, string key, int fallback, int min, int max)
    {
        var value = Number(node, key, fallback);
        if (value != Math.Truncate(value) || value < min || value > max) throw Failure(node, key + " is outside its supported integer range.");
        return (int)value;
    }
    private static bool Boolean(GodotSceneDocumentNode node, string key, bool fallback)
    {
        var p = node.Property(key);
        if (p is null) return fallback;
        return p.Kind == GodotSceneValueKind.Boolean && p.Boolean is { } value ? value
            : throw Failure(node, key + " must be a boolean literal.");
    }
    private static GodotAuthoringVector Vector(GodotSceneDocumentNode node, string key, GodotAuthoringVector fallback)
    {
        var p = node.Property(key);
        if (p is null) return fallback;
        if (p.Kind != GodotSceneValueKind.Vector2 || p.Components.Count != 2 || p.Components.Any(v => !Finite(v)))
            throw Failure(node, key + " must be a finite bounded Vector2 literal.");
        return new(p.Components[0], p.Components[1]);
    }
    private static GodotAuthoringColor Color(GodotSceneDocumentNode node, string key, GodotAuthoringColor fallback)
    {
        var p = node.Property(key);
        if (p is null) return fallback;
        if (p.Kind != GodotSceneValueKind.Color || p.Components.Count != 4 || p.Components.Any(v => !double.IsFinite(v) || v is < 0 or > 1))
            throw Failure(node, key + " must be a Color literal with channels between zero and one.");
        return new(p.Components[0], p.Components[1], p.Components[2], p.Components[3]);
    }
    private static string Text(GodotSceneDocumentNode node, string key, string fallback)
    {
        var p = node.Property(key);
        if (p is null) return fallback;
        return p.Kind == GodotSceneValueKind.String && p.Text is { } text ? text
            : throw Failure(node, key + " must be a literal string.");
    }
    private static bool Finite(double value) => double.IsFinite(value) && Math.Abs(value) <= MaximumMagnitude;
    private static void DemandNumber(double value)
    { if (!Finite(value)) throw new InvalidDataException("A projected coordinate exceeds the finite one-million-unit protocol bound."); }
    private static void DemandColor(GodotAuthoringColor color)
    {
        if (new[] { color.R, color.G, color.B, color.A }.Any(v => !double.IsFinite(v) || v is < 0 or > 1))
            throw new InvalidDataException("Projection theme colour channels must be between zero and one.");
    }
    private static void DemandText(string text, int limit, bool multiline)
    {
        if (text.Length > limit || text.Any(c => char.IsControl(c) && !(multiline && c is '\r' or '\n' or '\t')))
            throw new InvalidDataException("A projected name or text exceeds the protocol text limit or contains unsupported controls.");
    }
    private static void Identity(string value)
    { if (value.Length == 0) throw new InvalidDataException("A projected node path is empty."); DemandText(value, 256, false); }
    private static void OpaqueId(string value, string description)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 128 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new InvalidDataException("The " + description + " must be a bounded opaque ASCII ID, not a resource path.");
    }
    private static InvalidDataException Failure(GodotSceneDocumentNode node, string message) => new(node.Name + " (" + node.NodePath + "): " + message);
}
