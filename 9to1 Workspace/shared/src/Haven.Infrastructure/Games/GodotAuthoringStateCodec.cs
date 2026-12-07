using System.Text.Json;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>Closed, data-only protocol mapping. This codec never evaluates text or resolves a caller resource path.</summary>
internal static class GodotAuthoringStateCodec
{
    private const long MaximumExactInteger = 9_007_199_254_740_991;
    private const double MaximumMagnitude = 1_000_000;
    private const double MaximumLayoutMagnitude = 1_000_000_000;

    public static GodotAuthoringState Freeze(GodotAuthoringState state, IReadOnlyDictionary<string, string> textures)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(state.Nodes);
        ArgumentNullException.ThrowIfNull(state.Theme);
        DemandOpaqueId(state.SceneId, "scene identity");
        if (state.Sequence is < 1 or > MaximumExactInteger || state.Revision is < 0 or > MaximumExactInteger)
            throw new InvalidDataException("Authoring sequence and revision must be bounded exact integers.");
        if (!Enum.IsDefined(state.View) || !Enum.IsDefined(state.Tool))
            throw new InvalidDataException("The requested authoring view or tool is unsupported.");
        Vector(state.Canvas);
        if (state.Canvas.X is < 1 or > 8192 || state.Canvas.Y is < 1 or > 8192
            || state.Canvas.X != Math.Truncate(state.Canvas.X) || state.Canvas.Y != Math.Truncate(state.Canvas.Y)
            || state.Canvas.X * state.Canvas.Y > 16_000_000)
            throw new InvalidDataException("The authoring canvas exceeds its 8192-edge or 16-megapixel limit.");
        Color(state.Theme.Background); Color(state.Theme.Grid); Color(state.Theme.Outline); Color(state.Theme.Selection);
        if (state.Camera is { } camera)
        {
            if (state.View != GodotAuthoringView.TwoD)
                throw new InvalidDataException("An authoring camera is supported only in the 2D view.");
            Vector(camera.Offset); Number(camera.Zoom);
            if (camera.Zoom is < .01 or > 100) throw new InvalidDataException("Authoring zoom must be between 0.01 and 100.");
        }
        if (state.Nodes.Count > 512) throw new InvalidDataException("The authoring renderer supports at most 512 admitted nodes.");
        var nodes = state.Nodes.Select(node => node is null
            ? throw new InvalidDataException("An authoring node cannot be null.") : node with { }).ToArray();
        var byId = new Dictionary<string, GodotAuthoringNode>(StringComparer.Ordinal);
        var canvasLayers = new HashSet<int>();
        foreach (var node in nodes)
        {
            Identity(node.Id);
            if (!byId.TryAdd(node.Id, node)) throw new InvalidDataException("Authoring node identities must be unique.");
            if (node.ParentId is not null) Identity(node.ParentId);
            if (node.Name is not null) Text(node.Name, 256);
            if (!Enum.IsDefined(node.Kind)) throw new InvalidDataException("An authoring node type is unsupported.");
            if (node.CameraMarker && node.Kind != GodotAuthoringNodeKind.Node2D)
                throw new InvalidDataException("An inert camera marker must use the Node2D authoring kind.");
            if (node.Kind == GodotAuthoringNodeKind.CollisionShape2D)
                DemandPassiveShape(node);
            else if (node.Shape is not null || node.Disabled)
                throw new InvalidDataException("Primitive shape data and disabled collision state require a passive CollisionShape2D overlay.");
            if (node.Kind == GodotAuthoringNodeKind.CanvasLayer)
            {
                if (node.Layer is < -1024 or > 1024 or 0 || !canvasLayers.Add(node.Layer))
                    throw new InvalidDataException("CanvasLayer requires a distinct non-zero layer between -1024 and 1024; the default canvas uses layer zero.");
                DemandFixedCanvasLayer(node);
            }
            else if (node.Layer != 0)
                throw new InvalidDataException("Only CanvasLayer may specify a canvas layer.");
            if (node.ZIndex is < -4096 or > 4096) throw new InvalidDataException("Authoring z-index is out of range.");
            foreach (var number in Transform(node.Transform)) Number(number);
            foreach (var anchor in Edges(node.Anchors))
                if (!double.IsFinite(anchor) || anchor is < 0 or > 1) throw new InvalidDataException("Control anchors must be between zero and one.");
            foreach (var offset in Edges(node.Offsets)) Number(offset);
            Vector(node.Minimum);
            if (node.Minimum.X < 0 || node.Minimum.Y < 0) throw new InvalidDataException("Control minimum sizes cannot be negative.");
            if (node.GrowHorizontal is < 0 or > 2 || node.GrowVertical is < 0 or > 2)
                throw new InvalidDataException("Control grow directions must be 0, 1 or 2.");
            Number(node.RotationRadians); Vector(node.Scale); Vector(node.Pivot); Vector(node.Offset);
            Text(node.Text, 4096);
            if (node.TextureId is { } texture)
            {
                DemandOpaqueId(texture, "texture identity");
                if (!textures.ContainsKey(texture)) throw new InvalidDataException("The scene references a texture that was not explicitly admitted.");
                if (node.Kind is not (GodotAuthoringNodeKind.Sprite2D or GodotAuthoringNodeKind.TextureRect))
                    throw new InvalidDataException("Only Sprite2D and TextureRect accept admitted textures.");
            }
            if (node.ExpandMode is < 0 or > 5 || node.StretchMode is < 0 or > 6)
                throw new InvalidDataException("The texture sizing mode is unsupported.");
            Color(node.Color); Color(node.Modulate);
            if (node.FontSize is { } fontSize && fontSize is < 1 or > 256)
                throw new InvalidDataException("The admitted font size must be between 1 and 256.");
            if (node.FontColor is { } fontColor) Color(fontColor);
            if (node.BackgroundColor is { } backgroundColor) Color(backgroundColor);
            if (!IsControl(node.Kind) && (node.FontSize is not null || node.FontColor is not null || node.BackgroundColor is not null))
                throw new InvalidDataException("Theme overrides require an admitted Control node.");
            if (node.Text.Length != 0 && node.Kind is not (GodotAuthoringNodeKind.Label or GodotAuthoringNodeKind.Button or GodotAuthoringNodeKind.TextEdit))
                throw new InvalidDataException("Text content requires an admitted Label, Button or TextEdit node.");
        }
        foreach (var node in nodes)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal) { node.Id };
            var parent = node.ParentId;
            while (parent is not null)
            {
                if (!byId.TryGetValue(parent, out var ancestor)) throw new InvalidDataException("An authoring node parent is missing.");
                if (!visited.Add(parent) || visited.Count > 32)
                    throw new InvalidDataException("The authoring hierarchy is cyclic or exceeds 32 levels.");
                parent = ancestor.ParentId;
            }
        }
        if (state.SelectedNodeId is not null && !byId.ContainsKey(state.SelectedNodeId))
            throw new InvalidDataException("The selected node is absent from this authoring snapshot.");
        return state with { Nodes = Array.AsReadOnly(nodes) };
    }

    public static byte[] Encode(GodotAuthoringState state, IReadOnlyDictionary<string, string> textures)
    {
        var wire = new Dictionary<string, object?>
        {
            ["type"] = "state", ["sceneId"] = state.SceneId, ["sequence"] = state.Sequence, ["revision"] = state.Revision,
            ["view"] = state.View == GodotAuthoringView.TwoD ? "2d" : "ui", ["canvas"] = Pair(state.Canvas),
            ["selected"] = state.SelectedNodeId, ["tool"] = state.Tool.ToString().ToLowerInvariant(),
            ["nodes"] = state.Nodes.Select(node => NodeWire(node, textures)).ToArray(),
            ["theme"] = new { background = Rgba(state.Theme.Background), grid = Rgba(state.Theme.Grid),
                outline = Rgba(state.Theme.Outline), selection = Rgba(state.Theme.Selection) }
        };
        if (state.Camera is { } camera) wire["camera"] = new { offset = Pair(camera.Offset), zoom = camera.Zoom };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(wire);
        if (bytes.Length >= GodotAuthoringBridge.MaximumFrameBytes)
            throw new InvalidDataException("The authoring snapshot exceeds the one-MiB protocol limit.");
        var frame = new byte[bytes.Length + 1];
        bytes.CopyTo(frame, 0); frame[^1] = (byte)'\n';
        return frame;
    }

    private static Dictionary<string, object?> NodeWire(GodotAuthoringNode node, IReadOnlyDictionary<string, string> textures)
    {
        if (node.Kind == GodotAuthoringNodeKind.CanvasLayer)
        {
            // CanvasLayer is a structural Node, not a CanvasItem or Control. Do not
            // send their defaults as if the donor could apply those properties.
            var layer = new Dictionary<string, object?>
            {
                ["id"] = node.Id, ["parent"] = node.ParentId, ["type"] = "CanvasLayer",
                ["visible"] = node.Visible, ["editable"] = false, ["layer"] = node.Layer
            };
            if (node.Name is not null) layer["name"] = node.Name;
            return layer;
        }
        var result = new Dictionary<string, object?>
        {
            ["id"] = node.Id, ["parent"] = node.ParentId, ["type"] = node.Kind.ToString(),
            ["visible"] = node.Visible, ["editable"] = node.Editable, ["zIndex"] = node.ZIndex,
            ["zAsRelative"] = node.ZAsRelative, ["topLevel"] = node.TopLevel, ["modulate"] = Rgba(node.Modulate)
        };
        if (IsNode2D(node.Kind))
            result["transform"] = Transform(node.Transform);
        if (node.CameraMarker) result["cameraMarker"] = true;
        if (node.Kind == GodotAuthoringNodeKind.CollisionShape2D)
        {
            result["shape"] = ShapeWire(node.Shape!);
            result["disabled"] = node.Disabled;
        }
        if (IsControl(node.Kind))
        {
            result["anchors"] = Edges(node.Anchors); result["offsets"] = Edges(node.Offsets);
            result["minimum"] = Pair(node.Minimum); result["grow"] = new[] { node.GrowHorizontal, node.GrowVertical };
            result["rotationRadians"] = node.RotationRadians; result["scale"] = Pair(node.Scale);
            result["pivot"] = Pair(node.Pivot); result["clipContents"] = node.ClipContents;
        }
        if (node.Kind is GodotAuthoringNodeKind.Sprite2D)
        { result["centered"] = node.Centered; result["offset"] = Pair(node.Offset); }
        if (node.Kind is GodotAuthoringNodeKind.Sprite2D or GodotAuthoringNodeKind.TextureRect)
        { result["flipH"] = node.FlipH; result["flipV"] = node.FlipV; }
        if (node.Kind is GodotAuthoringNodeKind.TextureRect)
        { result["expandMode"] = node.ExpandMode; result["stretchMode"] = node.StretchMode; }
        if (node.Kind is GodotAuthoringNodeKind.ColorRect) result["color"] = Rgba(node.Color);
        if (node.Kind is GodotAuthoringNodeKind.Label or GodotAuthoringNodeKind.Button or GodotAuthoringNodeKind.TextEdit)
            result["text"] = node.Text;
        if (node.Name is not null) result["name"] = node.Name;
        if (node.TextureId is not null) result["texture"] = textures[node.TextureId];
        if (node.FontSize is not null) result["fontSize"] = node.FontSize;
        if (node.FontColor is { } fontColor) result["fontColor"] = Rgba(fontColor);
        if (node.BackgroundColor is { } backgroundColor) result["backgroundColor"] = Rgba(backgroundColor);
        return result;
    }

    private static Dictionary<string, object?> ShapeWire(GodotAuthoringShape2D shape) => shape.Kind switch
    {
        GodotAuthoringShape2DKind.Rectangle => new() { ["type"] = "RectangleShape2D", ["size"] = Pair(shape.Size) },
        GodotAuthoringShape2DKind.Circle => new() { ["type"] = "CircleShape2D", ["radius"] = shape.Radius },
        GodotAuthoringShape2DKind.Capsule => new() { ["type"] = "CapsuleShape2D", ["radius"] = shape.Radius, ["height"] = shape.Height },
        _ => throw new InvalidDataException("The primitive authoring shape is unsupported.")
    };

    public static GodotAuthoringProposal? ReadProposal(JsonElement message, string type, GodotAuthoringState state)
    {
        if (type == "pointer-down")
        {
            Fields(message, "type", "sceneId", "sequence", "revision");
            return new GodotAuthoringPointerDownProposal(state.SceneId, state.Sequence, state.Revision);
        }
        if (type == "camera")
        {
            if (state.View != GodotAuthoringView.TwoD)
                throw new InvalidDataException("Camera gestures require the current 2D authoring view.");
            Fields(message, "type", "sceneId", "sequence", "revision", "offset", "zoom");
            var offset = Point(message, "offset", MaximumMagnitude);
            if (!message.TryGetProperty("zoom", out var zoomValue) || zoomValue.ValueKind != JsonValueKind.Number
                || !zoomValue.TryGetDouble(out var zoom) || !double.IsFinite(zoom) || zoom is < .01 or > 100)
                throw new InvalidDataException("Authoring zoom must be between 0.01 and 100.");
            return new GodotAuthoringCameraProposal(state.SceneId, state.Sequence, state.Revision, offset, zoom);
        }
        if (type == "select")
        {
            if (!message.TryGetProperty("id", out var idValue)) throw new InvalidDataException("A selection is missing its identity.");
            var id = idValue.ValueKind == JsonValueKind.Null ? null : String(message, "id", 256);
            if (id is not null && !state.Nodes.Any(node => node.Id == id))
                throw new InvalidDataException("The renderer selected a node outside the applied snapshot.");
            return new GodotAuthoringSelectProposal(state.SceneId, state.Sequence, state.Revision, id);
        }
        var nodeId = String(message, "nodeId", 256);
        var node = state.Nodes.SingleOrDefault(node => node.Id == nodeId)
            ?? throw new InvalidDataException("The renderer edited a node outside the applied snapshot.");
        if (node.Kind == GodotAuthoringNodeKind.CanvasLayer)
            throw new InvalidDataException("CanvasLayer does not expose editable canvas geometry.");
        var operation = String(message, "operation", 16);
        var property = String(message, "property", 16);
        if (!node.Editable || state.SelectedNodeId != nodeId)
            throw new InvalidDataException("The renderer proposed an edit without current node admission and selection.");
        if (operation == "move" && state.Tool == GodotAuthoringTool.Move)
        {
            if (property == "position" && IsNode2D(node.Kind))
            {
                var values = Values(message, 2);
                return new GodotAuthoringMoveProposal(state.SceneId, state.Sequence, state.Revision, nodeId,
                    new GodotAuthoringVector(values[0], values[1]), null);
            }
            if (property == "offsets" && IsControl(node.Kind))
            {
                var values = Values(message, 4);
                return new GodotAuthoringMoveProposal(state.SceneId, state.Sequence, state.Revision, nodeId, null,
                    new GodotAuthoringEdges(values[0], values[1], values[2], values[3]));
            }
        }
        if (state.View == GodotAuthoringView.TwoD && node.Kind is GodotAuthoringNodeKind.Node2D or GodotAuthoringNodeKind.Sprite2D)
        {
            if (operation == "rotate" && state.Tool == GodotAuthoringTool.Rotate && property == "degrees")
            {
                var angle = Values(message, 1)[0];
                if (angle is < -180 or > 180) throw new InvalidDataException("A single rotation gesture must be between -180 and 180 degrees.");
                return new GodotAuthoringRotateProposal(state.SceneId, state.Sequence, state.Revision, nodeId, angle);
            }
            if (operation == "scale" && state.Tool == GodotAuthoringTool.Scale && property == "factor")
            {
                var factor = Values(message, 1)[0];
                if (factor is < .05 or > 20) throw new InvalidDataException("A single scale gesture must be between 0.05 and 20 times its starting size.");
                return new GodotAuthoringScaleProposal(state.SceneId, state.Sequence, state.Revision, nodeId, factor);
            }
        }
        if (operation == "resize" && state.Tool == GodotAuthoringTool.Resize && property == "offsets" && IsControl(node.Kind))
        {
            var values = Values(message, 4);
            return new GodotAuthoringResizeProposal(state.SceneId, state.Sequence, state.Revision, nodeId,
                new GodotAuthoringEdges(values[0], values[1], values[2], values[3]));
        }
        throw new InvalidDataException("The renderer proposed an edit outside the current tool's supported properties.");
    }

    public static GodotAuthoringAppliedLayout ReadLayout(JsonElement message, GodotAuthoringState state)
    {
        var result = new List<GodotAuthoringLayoutNode>();
        if (!message.TryGetProperty("layout", out var layout))
            return new(state.SceneId, state.Sequence, state.Revision, result.AsReadOnly());
        if (layout.ValueKind != JsonValueKind.Array || layout.GetArrayLength() > state.Nodes.Count || layout.GetArrayLength() > 512)
            throw new InvalidDataException("The acknowledged authoring layout exceeds its node bound.");
        var nodes = state.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in layout.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) throw new InvalidDataException("A layout entry must be an object.");
            Fields(entry, "id", "corners", "visible", "position", "size");
            var id = String(entry, "id", 256);
            if (!seen.Add(id) || !nodes.TryGetValue(id, out var node)
                || node.Kind is GodotAuthoringNodeKind.Node or GodotAuthoringNodeKind.CanvasLayer)
                throw new InvalidDataException("The acknowledged layout contains a duplicate or unadmitted canvas node.");
            if (!entry.TryGetProperty("visible", out var visible) || visible.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("An acknowledged layout visibility must be a boolean.");
            if (!entry.TryGetProperty("corners", out var corners) || corners.ValueKind != JsonValueKind.Array || corners.GetArrayLength() != 4)
                throw new InvalidDataException("An acknowledged layout requires exactly four corners.");
            var points = corners.EnumerateArray().Select(corner => Point(corner, MaximumLayoutMagnitude)).ToArray();
            GodotAuthoringVector? position = null, size = null;
            var hasPosition = entry.TryGetProperty("position", out var positionValue);
            var hasSize = entry.TryGetProperty("size", out var sizeValue);
            if (hasPosition != hasSize || (hasPosition && !IsControl(node.Kind)))
                throw new InvalidDataException("Only a Control layout may supply both local position and size.");
            if (hasPosition)
            {
                position = Point(positionValue, MaximumLayoutMagnitude);
                size = Point(sizeValue, MaximumLayoutMagnitude);
                if (size.Value.X < 0 || size.Value.Y < 0) throw new InvalidDataException("A Control layout size cannot be negative.");
            }
            result.Add(new(id, Array.AsReadOnly(points), visible.GetBoolean(), position, size));
        }
        return new(state.SceneId, state.Sequence, state.Revision, result.AsReadOnly());
    }

    private static void Fields(JsonElement value, params string[] allowed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
            if (!seen.Add(field.Name) || !allowed.Contains(field.Name, StringComparer.Ordinal))
                throw new InvalidDataException("The authoring frame contains a duplicate or unsupported field.");
    }

    private static GodotAuthoringVector Point(JsonElement value, string field, double maximum)
    {
        if (!value.TryGetProperty(field, out var point)) throw new InvalidDataException("An authoring coordinate pair is missing: " + field);
        return Point(point, maximum);
    }

    private static GodotAuthoringVector Point(JsonElement value, double maximum)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2)
            throw new InvalidDataException("An authoring coordinate pair must contain two numbers.");
        var numbers = value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out var number)
            && double.IsFinite(number) && Math.Abs(number) <= maximum ? number
            : throw new InvalidDataException("An authoring coordinate exceeds its finite bound.")).ToArray();
        return new(numbers[0], numbers[1]);
    }

    private static bool IsControl(GodotAuthoringNodeKind kind) => kind is GodotAuthoringNodeKind.Control
        or GodotAuthoringNodeKind.Label or GodotAuthoringNodeKind.Button or GodotAuthoringNodeKind.TextureRect
        or GodotAuthoringNodeKind.ColorRect or GodotAuthoringNodeKind.Panel or GodotAuthoringNodeKind.TextEdit;

    private static bool IsNode2D(GodotAuthoringNodeKind kind) => kind is GodotAuthoringNodeKind.Node2D
        or GodotAuthoringNodeKind.Sprite2D or GodotAuthoringNodeKind.CollisionShape2D;

    private static void DemandPassiveShape(GodotAuthoringNode node)
    {
        var shape = node.Shape ?? throw new InvalidDataException("A passive CollisionShape2D overlay requires admitted primitive geometry.");
        if (!Enum.IsDefined(shape.Kind)) throw new InvalidDataException("The primitive authoring shape is unsupported.");
        Vector(shape.Size); Number(shape.Radius); Number(shape.Height);
        var valid = shape.Kind switch
        {
            GodotAuthoringShape2DKind.Rectangle => shape.Size.X > 0 && shape.Size.Y > 0 && shape.Radius == 0 && shape.Height == 0,
            GodotAuthoringShape2DKind.Circle => shape.Radius > 0 && shape.Size == default && shape.Height == 0,
            GodotAuthoringShape2DKind.Capsule => shape.Radius > 0 && shape.Height >= 2 * shape.Radius && shape.Size == default,
            _ => false
        };
        if (!valid) throw new InvalidDataException("Primitive dimensions must be positive and applicable to the selected shape; capsule height must be at least its diameter.");
        if (node.Anchors != default || node.Offsets != default || node.Minimum != default
            || node.GrowHorizontal != 1 || node.GrowVertical != 1 || node.RotationRadians != 0
            || node.Scale != new GodotAuthoringVector(1, 1) || node.Pivot != default || node.ClipContents || node.Text != ""
            || node.TextureId is not null || !node.Centered || node.Offset != default || node.FlipH || node.FlipV
            || node.ExpandMode != 0 || node.StretchMode != 0 || node.Color != GodotAuthoringColor.White
            || node.FontSize is not null || node.FontColor is not null || node.BackgroundColor is not null)
            throw new InvalidDataException("A passive collision overlay accepts only its canvas transform, primitive geometry and disabled source state; Control and sprite fields must retain their defaults.");
    }

    private static void DemandFixedCanvasLayer(GodotAuthoringNode node)
    {
        if (node.Editable || node.Transform != GodotAuthoringTransform.Identity || node.ZIndex != 0 || !node.ZAsRelative
            || node.TopLevel || node.Modulate != GodotAuthoringColor.White || node.Anchors != default || node.Offsets != default
            || node.Minimum != default || node.GrowHorizontal != 1 || node.GrowVertical != 1 || node.RotationRadians != 0
            || node.Scale != new GodotAuthoringVector(1, 1) || node.Pivot != default || node.ClipContents || node.Text != ""
            || node.TextureId is not null || !node.Centered || node.Offset != default || node.FlipH || node.FlipV
            || node.ExpandMode != 0 || node.StretchMode != 0 || node.Color != GodotAuthoringColor.White
            || node.FontSize is not null || node.FontColor is not null || node.BackgroundColor is not null)
            throw new InvalidDataException("CanvasLayer supports only identity, hierarchy, visibility and a fixed screen layer; inapplicable properties must retain their defaults.");
    }

    public static string String(JsonElement element, string field, int maximumLength)
    {
        if (!element.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("An authoring frame is missing a required string field: " + field);
        var text = value.GetString()!;
        Text(text, maximumLength, allowNewlines: field == "message");
        return text;
    }

    public static long Integer(JsonElement element, string field, long minimum)
    {
        if (!element.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var integer)
            || integer < minimum || integer > MaximumExactInteger)
            throw new InvalidDataException("An authoring frame contains an invalid integer: " + field);
        return integer;
    }

    public static void DemandOpaqueId(string id, string description)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 128 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new InvalidDataException("The " + description + " must be an opaque ASCII identifier, not a resource path.");
    }

    private static void Identity(string id)
    {
        Text(id, 256, allowNewlines: false);
        if (id.Length == 0) throw new InvalidDataException("An authoring node identity cannot be empty.");
    }
    private static void Text(string text, int maximumLength, bool allowNewlines = true)
    {
        if (text is null || text.Length > maximumLength || text.Any(c => char.IsControl(c)
            && !(allowNewlines && c is '\n' or '\r' or '\t')))
            throw new InvalidDataException("Authoring text contains unsupported characters or exceeds its size limit.");
    }
    private static void Number(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > MaximumMagnitude)
            throw new InvalidDataException("Authoring coordinates must be finite and bounded.");
    }
    private static void Vector(GodotAuthoringVector value) { Number(value.X); Number(value.Y); }
    private static void Color(GodotAuthoringColor value)
    {
        foreach (var channel in Rgba(value))
            if (!double.IsFinite(channel) || channel is < 0 or > 1)
                throw new InvalidDataException("Authoring colour channels must be between zero and one.");
    }
    private static double[] Values(JsonElement message, int count)
    {
        if (!message.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != count)
            throw new InvalidDataException("The authoring gesture has an invalid number of coordinates.");
        var numbers = value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out var number)
            ? number : throw new InvalidDataException("An authoring gesture coordinate must be numeric.")).ToArray();
        foreach (var number in numbers) Number(number);
        return numbers;
    }
    private static double[] Pair(GodotAuthoringVector value) => [value.X, value.Y];
    private static double[] Edges(GodotAuthoringEdges value) => [value.Left, value.Top, value.Right, value.Bottom];
    private static double[] Transform(GodotAuthoringTransform value) => [value.Xx, value.Xy, value.Yx, value.Yy, value.Tx, value.Ty];
    private static double[] Rgba(GodotAuthoringColor value) => [value.R, value.G, value.B, value.A];
}
