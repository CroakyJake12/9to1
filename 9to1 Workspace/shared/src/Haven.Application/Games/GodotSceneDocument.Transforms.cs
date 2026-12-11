using System.Numerics;

namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    private static readonly HashSet<string> SpatialTypes = new(StringComparer.Ordinal)
    { "Node3D", "MeshInstance3D", "Camera3D", "DirectionalLight3D", "OmniLight3D", "SpotLight3D", "CharacterBody3D", "RigidBody3D",
        "StaticBody3D", "AnimatableBody3D", "Area3D", "CollisionShape3D", "CollisionPolygon3D", "Marker3D", "GPUParticles3D", "CPUParticles3D",
        "Path3D", "PathFollow3D", "CSGBox3D", "CSGSphere3D", "CSGCylinder3D", "CSGMesh3D", "CSGCombiner3D", "SpringArm3D",
        "VehicleBody3D", "VehicleWheel3D", "Skeleton3D", "BoneAttachment3D", "NavigationRegion3D", "NavigationLink3D", "AudioStreamPlayer3D",
        "Decal", "ReflectionProbe", "FogVolume", "VisualInstance3D", "GeometryInstance3D", "Light3D" };
    private static readonly HashSet<string> CanvasTypes = new(StringComparer.Ordinal)
    { "Node2D", "Sprite2D", "AnimatedSprite2D", "CharacterBody2D", "RigidBody2D", "StaticBody2D", "AnimatableBody2D", "Area2D",
        "CollisionShape2D", "CollisionPolygon2D", "Marker2D", "Camera2D", "Polygon2D", "Line2D", "TileMap", "TileMapLayer", "Path2D",
        "PathFollow2D", "GPUParticles2D", "CPUParticles2D", "NavigationRegion2D", "NavigationLink2D", "AudioStreamPlayer2D", "Bone2D",
        "Skeleton2D", "PointLight2D", "DirectionalLight2D", "LightOccluder2D" };
    private static readonly HashSet<string> ControlTypes = new(StringComparer.Ordinal)
    { "Control", "Label", "Button", "LineEdit", "TextEdit", "CodeEdit", "RichTextLabel", "Panel", "PanelContainer", "MarginContainer",
        "VBoxContainer", "HBoxContainer", "GridContainer", "CenterContainer", "AspectRatioContainer", "ScrollContainer", "Container",
        "TextureRect", "ColorRect", "ProgressBar", "TextureProgressBar", "CheckBox", "CheckButton", "OptionButton", "MenuButton",
        "LinkButton", "SpinBox", "HSlider", "VSlider", "HScrollBar", "VScrollBar", "HSplitContainer", "VSplitContainer", "TabContainer",
        "TabBar", "Tree", "ItemList", "GraphEdit", "GraphNode", "VideoStreamPlayer", "SubViewportContainer", "ReferenceRect" };
    private static readonly HashSet<string> TextControlTypes = new(StringComparer.Ordinal)
    { "Label", "Button", "CheckBox", "CheckButton", "OptionButton", "MenuButton", "LinkButton", "LineEdit", "TextEdit", "CodeEdit", "RichTextLabel" };
    public static IReadOnlyList<string> RegisteredNodeTypes { get; } = Array.AsReadOnly(SpatialTypes.Concat(CanvasTypes)
        .Concat(ControlTypes).Concat(["Node", "CanvasLayer", "Timer", "AnimationPlayer", "AnimationTree", "WorldEnvironment", "AudioStreamPlayer"])
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());

    public static GodotSceneTransformKind NodeTransformKind(string? type) =>
        type is not null && ControlTypes.Contains(type) ? GodotSceneTransformKind.Control
        : type is not null && SpatialTypes.Contains(type) ? GodotSceneTransformKind.Spatial3D
        : type is not null && CanvasTypes.Contains(type) ? GodotSceneTransformKind.Canvas2D
        : type == "Node" ? GodotSceneTransformKind.None : GodotSceneTransformKind.Unsupported;

    private GodotSceneDocumentNode BuildNode(GodotSceneNode declaration, Section section, Dictionary<string, Section> resources, bool editable)
    {
        var properties = section.Properties;
        var duplicate = properties.GroupBy(p => p.Name, StringComparer.Ordinal).Any(g => g.Count() > 1);
        var type = declaration.Type;
        var kind = NodeTransformKind(type);
        var transform = properties.FirstOrDefault(p => p.Name == "transform");
        // An instance can author a real transform override without declaring its base class.
        if (declaration.Type is null && transform is not null)
            kind = transform.Kind == GodotSceneValueKind.Transform3D ? GodotSceneTransformKind.Spatial3D
                : transform.Kind == GodotSceneValueKind.Transform2D ? GodotSceneTransformKind.Canvas2D : kind;
        var matrix = Matrix4x4.Identity; var position = Vector3.Zero;
        Vector3? rotation = null, scale = null;
        var supported = !duplicate && kind != GodotSceneTransformKind.Unsupported;
        string? notice = duplicate ? "Duplicate properties make this entity ambiguous; its inspector is read-only."
            : kind == GodotSceneTransformKind.Unsupported ? "This entity's transform/type is not supported by the native inspector." : null;
        var topProperty = properties.FirstOrDefault(p => p.Name == "top_level");
        var topLevel = topProperty?.Boolean == true;
        if (topProperty is not null && topProperty.Kind != GodotSceneValueKind.Boolean) supported = false;
        GodotControlLayout? control = null;
        if (kind == GodotSceneTransformKind.Control)
        {
            control = ReadControl(properties);
            supported = false; // Anchor-dependent geometry is resolved with the actual parent rectangle.
            notice = control.Notice ?? "Control geometry uses anchors and the parent size; use the HUD layout inspector.";
        }
        else if (kind is GodotSceneTransformKind.Spatial3D or GodotSceneTransformKind.Canvas2D)
        {
            var spatial = kind == GodotSceneTransformKind.Spatial3D;
            var direct = properties.Any(p => p.Name is "position" or "rotation" or "rotation_degrees" or "scale" or "skew" or "quaternion");
            if (transform is not null)
            {
                var expected = spatial ? GodotSceneValueKind.Transform3D : GodotSceneValueKind.Transform2D;
                if (!transform.IsEditable || transform.Kind != expected || direct) supported = false;
                else matrix = Matrix(transform.Components, spatial);
            }
            else
            {
                var vectorKind = spatial ? GodotSceneValueKind.Vector3 : GodotSceneValueKind.Vector2;
                var rotKey = properties.Any(p => p.Name == "rotation_degrees") ? "rotation_degrees" : "rotation";
                if (!TryVector(properties, "position", vectorKind, Vector3.Zero, out position)
                    || !TryVector(properties, "scale", vectorKind, Vector3.One, out var directScale)
                    || properties.Any(p => p.Name == "quaternion")
                    || properties.Any(p => p.Name == "rotation") && properties.Any(p => p.Name == "rotation_degrees")) supported = false;
                else if (spatial)
                {
                    if (!TryVector(properties, rotKey, GodotSceneValueKind.Vector3, Vector3.Zero, out var spatialAngle)
                        || !TryNumber(properties, "rotation_order", 2, out var spatialOrder) || spatialOrder != 2) supported = false;
                    else
                    {
                        rotation = rotKey == "rotation" ? spatialAngle * (180f / MathF.PI) : spatialAngle;
                        scale = directScale; matrix = Compose(position, rotation.Value, directScale);
                    }
                }
                else if (!TryNumber(properties, rotKey, 0, out var canvasAngle) || !TryNumber(properties, "skew", 0, out var skew)) supported = false;
                else
                {
                    var radians = rotKey == "rotation" ? canvasAngle : canvasAngle * Math.PI / 180;
                    matrix = new((float)(Math.Cos(radians) * directScale.X), (float)(Math.Sin(radians) * directScale.X), 0, 0,
                        (float)(-Math.Sin(radians + skew) * directScale.Y), (float)(Math.Cos(radians + skew) * directScale.Y), 0, 0,
                        0, 0, 1, 0, position.X, position.Y, 0, 1);
                    rotation = new(0, 0, (float)(radians * 180 / Math.PI)); scale = new(directScale.X, directScale.Y, 1);
                }
            }
            if (supported)
            {
                position = new(matrix.M41, matrix.M42, matrix.M43);
                if (transform is not null)
                {
                    if (TryDecompose(matrix, spatial, out var decomposedRotation, out var decomposedScale))
                    { rotation = decomposedRotation; scale = decomposedScale; }
                    else notice = "The stored basis includes shear, a reflection or a zero axis. Position remains editable; rotation/scale decomposition is read-only.";
                }
                if (spatial && (!TryNumber(properties, "rotation_order", 2, out var order) || order != 2))
                { rotation = null; notice = "This scene uses a non-default Euler order; its exact basis and position are retained, but Euler rotation editing is read-only."; }
            }
            else notice ??= "The transform uses an unsupported value or mixes a stored transform with component overrides; edit the source explicitly.";
        }
        var mesh = ReadMesh(properties, resources);
        return new()
        {
            Identity = new(ProjectRoot, SceneRelativePath, declaration.NodePath), Declaration = declaration,
            Properties = properties.AsReadOnly(), TransformKind = kind, LocalTransform = matrix, Position = position,
            RotationDegrees = rotation, Scale = scale, HasSupportedTransform = supported, TopLevel = topLevel,
            TransformNotice = notice, Control = control, Mesh = mesh, IsEditable = editable && !duplicate,
            ReadOnlyReason = duplicate ? "Duplicate property names make this entity ambiguous." : null
        };
    }

    private static bool TryNumber(IReadOnlyList<GodotSceneDocumentProperty> properties, string name, double fallback, out double value)
    {
        var property = properties.FirstOrDefault(p => p.Name == name);
        value = property?.Number ?? fallback;
        return property is null || property.Kind == GodotSceneValueKind.Number;
    }
    private static bool TryVector(IReadOnlyList<GodotSceneDocumentProperty> properties, string name, GodotSceneValueKind kind, Vector3 fallback, out Vector3 value)
    {
        var property = properties.FirstOrDefault(p => p.Name == name); value = fallback;
        if (property is null) return true;
        if (property.Kind != kind) return false;
        value = new((float)property.Components[0], (float)property.Components[1], kind == GodotSceneValueKind.Vector3 ? (float)property.Components[2] : fallback.Z);
        return true;
    }
    private static Matrix4x4 Matrix(IReadOnlyList<double> n, bool spatial) => spatial
        ? new((float)n[0], (float)n[1], (float)n[2], 0, (float)n[3], (float)n[4], (float)n[5], 0,
            (float)n[6], (float)n[7], (float)n[8], 0, (float)n[9], (float)n[10], (float)n[11], 1)
        : new((float)n[0], (float)n[1], 0, 0, (float)n[2], (float)n[3], 0, 0, 0, 0, 1, 0, (float)n[4], (float)n[5], 0, 1);
    private static Matrix4x4 Compose(Vector3 position, Vector3 degrees, Vector3 scale) => Matrix4x4.CreateScale(scale)
        * Matrix4x4.CreateRotationZ(degrees.Z * MathF.PI / 180) * Matrix4x4.CreateRotationX(degrees.X * MathF.PI / 180)
        * Matrix4x4.CreateRotationY(degrees.Y * MathF.PI / 180) * Matrix4x4.CreateTranslation(position);

    private static bool TryDecompose(Matrix4x4 matrix, bool spatial, out Vector3 degrees, out Vector3 scale)
    {
        degrees = default;
        var x = new Vector3(matrix.M11, matrix.M12, matrix.M13);
        var y = new Vector3(matrix.M21, matrix.M22, matrix.M23);
        var z = new Vector3(matrix.M31, matrix.M32, matrix.M33);
        scale = new(x.Length(), y.Length(), z.Length());
        if (scale.X < 1e-7 || scale.Y < 1e-7 || scale.Z < 1e-7) return false;
        x /= scale.X; y /= scale.Y; z /= scale.Z;
        if (Math.Abs(Vector3.Dot(x, y)) > 1e-5 || Math.Abs(Vector3.Dot(x, z)) > 1e-5
            || Math.Abs(Vector3.Dot(y, z)) > 1e-5 || Vector3.Dot(Vector3.Cross(x, y), z) < 0.9999f) return false;
        if (!spatial) { degrees = new(0, 0, MathF.Atan2(x.Y, x.X) * 180 / MathF.PI); return true; }
        var pitch = MathF.Asin(Math.Clamp(-z.Y, -1f, 1f));
        var yaw = Math.Abs(MathF.Cos(pitch)) > 1e-5 ? MathF.Atan2(z.X, z.Z) : MathF.Atan2(-x.Z, x.X);
        var roll = Math.Abs(MathF.Cos(pitch)) > 1e-5 ? MathF.Atan2(x.Y, y.Y) : 0;
        degrees = new(pitch, yaw, roll); degrees *= 180 / MathF.PI; return true;
    }

    public string SetPosition(string currentSourceText, GodotSceneNodeIdentity identity, Vector2 position)
        => SetPosition(currentSourceText, identity, new Vector3(position, 0));
    public string SetPosition(string currentSourceText, GodotSceneNodeIdentity identity, Vector3 position)
    {
        var node = DemandTransform(currentSourceText, identity, position);
        if (node.Position == position) return currentSourceText;
        var spatial = node.TransformKind == GodotSceneTransformKind.Spatial3D;
        if (node.Property("transform") is { } transform)
            return ReplaceComponents(currentSourceText, transform, spatial ? 9 : 4, spatial ? [position.X, position.Y, position.Z] : [position.X, position.Y]);
        return SetKnownProperties(currentSourceText, identity, [("position", VectorLiteral(position, spatial))]);
    }
    public string SetRotationDegrees(string currentSourceText, GodotSceneNodeIdentity identity, Vector3 degrees)
    {
        var node = DemandTransform(currentSourceText, identity, degrees, rotation: true);
        if (node.RotationDegrees is not { } existing || node.Scale is not { } scale)
            throw new InvalidDataException(node.TransformNotice ?? "This rotation cannot be decomposed without changing the stored basis.");
        if (existing == degrees) return currentSourceText;
        var spatial = node.TransformKind == GodotSceneTransformKind.Spatial3D;
        if (node.Property("transform") is { } transform)
            return ReplaceBasis(currentSourceText, transform, Compose(Vector3.Zero, degrees, scale), spatial);
        var key = node.Property("rotation_degrees") is not null ? "rotation_degrees" : "rotation";
        var angle = key == "rotation" ? degrees * (MathF.PI / 180) : degrees;
        return SetKnownProperties(currentSourceText, identity, [(key, spatial ? VectorLiteral(angle, true) : NumberLiteral(angle.Z))]);
    }
    public string SetScale(string currentSourceText, GodotSceneNodeIdentity identity, Vector3 scale)
    {
        var node = DemandTransform(currentSourceText, identity, scale, scale: true);
        if (node.Scale is not { } existing || node.RotationDegrees is null)
            throw new InvalidDataException(node.TransformNotice ?? "This scale cannot be separated from the stored basis.");
        if (existing == scale) return currentSourceText;
        var spatial = node.TransformKind == GodotSceneTransformKind.Spatial3D;
        if (node.Property("transform") is { } transform)
        {
            var matrix = node.LocalTransform;
            matrix.M11 *= scale.X / existing.X; matrix.M12 *= scale.X / existing.X; matrix.M13 *= scale.X / existing.X;
            matrix.M21 *= scale.Y / existing.Y; matrix.M22 *= scale.Y / existing.Y; matrix.M23 *= scale.Y / existing.Y;
            matrix.M31 *= scale.Z / existing.Z; matrix.M32 *= scale.Z / existing.Z; matrix.M33 *= scale.Z / existing.Z;
            return ReplaceBasis(currentSourceText, transform, matrix, spatial);
        }
        return SetKnownProperties(currentSourceText, identity, [("scale", VectorLiteral(scale, spatial))]);
    }

    private GodotSceneDocumentNode DemandTransform(string current, GodotSceneNodeIdentity identity, Vector3 value, bool rotation = false, bool scale = false)
    {
        if (!Finite(value.X) || !Finite(value.Y) || !Finite(value.Z)) throw new InvalidDataException("Transform components must be finite and within the inspector bounds.");
        var node = DemandCurrent(current, identity);
        if (!node.HasSupportedTransform || node.TransformKind is not (GodotSceneTransformKind.Spatial3D or GodotSceneTransformKind.Canvas2D))
            throw new InvalidDataException(node.TransformNotice ?? "Use the selected node's supported layout properties.");
        if (node.TransformKind == GodotSceneTransformKind.Canvas2D &&
            (rotation ? value.X != 0 || value.Y != 0 : scale ? value.Z != 1 : value.Z != 0))
            throw new InvalidDataException("A 2D node uses XY position/scale and Z rotation only.");
        return node;
    }
    private static string VectorLiteral(Vector3 value, bool spatial) => spatial
        ? $"Vector3({NumberLiteral(value.X)}, {NumberLiteral(value.Y)}, {NumberLiteral(value.Z)})"
        : $"Vector2({NumberLiteral(value.X)}, {NumberLiteral(value.Y)})";
    private static string ReplaceBasis(string current, GodotSceneDocumentProperty property, Matrix4x4 matrix, bool spatial) =>
        ReplaceComponents(current, property, 0, spatial
            ? [matrix.M11, matrix.M12, matrix.M13, matrix.M21, matrix.M22, matrix.M23, matrix.M31, matrix.M32, matrix.M33]
            : [matrix.M11, matrix.M12, matrix.M21, matrix.M22]);
    private static string ReplaceComponents(string current, GodotSceneDocumentProperty property, int offset, IReadOnlyList<double> replacements)
    {
        var spatial = property.Kind == GodotSceneValueKind.Transform3D;
        if (!property.IsEditable || !TryComponents(property.RawValue, spatial ? "Transform3D" : "Transform2D", spatial ? 12 : 6, out var original, out var spans))
            throw new InvalidDataException("The stored transform cannot be edited without replacing unsupported source.");
        List<(GodotSceneTextSpan Span, string Text)> edits = [];
        for (var i = 0; i < replacements.Count; i++)
        {
            if ((float)original[offset + i] == (float)replacements[i]) continue;
            var span = spans[offset + i];
            edits.Add((new(property.ValueSpan.Start + span.Start, span.Length), NumberLiteral(replacements[i])));
        }
        return Replace(current, edits);
    }
}
