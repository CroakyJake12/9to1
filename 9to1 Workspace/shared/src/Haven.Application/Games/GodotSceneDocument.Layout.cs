using System.Numerics;

namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    private static GodotControlLayout ReadControl(IReadOnlyList<GodotSceneDocumentProperty> properties)
    {
        var names = new[] { "anchor_left", "anchor_top", "anchor_right", "anchor_bottom", "offset_left", "offset_top", "offset_right", "offset_bottom" };
        var values = new double[8]; var valid = true;
        for (var i = 0; i < names.Length; i++) valid &= TryNumber(properties, names[i], 0, out values[i]);
        valid &= values.Take(4).All(v => v is >= 0 and <= 1);
        valid &= TryVector(properties, "custom_minimum_size", GodotSceneValueKind.Vector2, Vector3.Zero, out var minimum)
            && minimum.X >= 0 && minimum.Y >= 0;
        valid &= TryNumber(properties, "layout_mode", 0, out var mode) && mode != 2;
        valid &= TryNumber(properties, "grow_horizontal", 1, out var growX) && growX is 0 or 1 or 2;
        valid &= TryNumber(properties, "grow_vertical", 1, out var growY) && growY is 0 or 1 or 2;
        valid &= TryNumber(properties, "rotation", 0, out var rotation) && rotation == 0;
        valid &= TryVector(properties, "scale", GodotSceneValueKind.Vector2, Vector3.One, out var scale) && scale == Vector3.One;
        valid &= TryVector(properties, "pivot_offset", GodotSceneValueKind.Vector2, Vector3.Zero, out var pivot) && pivot == Vector3.Zero;
        // Legacy rect/margin properties require their original Godot-version layout rules.
        valid &= !properties.Any(p => p.Name.StartsWith("margin_", StringComparison.Ordinal) || p.Name.StartsWith("rect_", StringComparison.Ordinal));
        var text = properties.FirstOrDefault(p => p.Name == "text");
        return new(text?.Text, values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7],
            new(minimum.X, minimum.Y), valid, valid ? null : "Container-managed, rotated/scaled, legacy or unsupported layout values are retained read-only; their final rectangle requires engine layout.",
            (int)growX, (int)growY);
    }

    public string SetControlText(string currentSourceText, GodotSceneNodeIdentity identity, string text)
    {
        var node = DemandCurrent(currentSourceText, identity);
        if (node.Control is null || node.Property("text") is null && (node.Type is null || !TextControlTypes.Contains(node.Type)))
            throw new InvalidDataException("This Control does not expose a supported text property.");
        return SetKnownProperties(currentSourceText, identity, [("text", Quoted(text))]);
    }
    public string SetControlAnchors(string currentSourceText, GodotSceneNodeIdentity identity, double left, double top, double right, double bottom)
    {
        _ = DemandControl(currentSourceText, identity);
        if (new[] { left, top, right, bottom }.Any(v => !Finite(v) || v < 0 || v > 1) || right < left || bottom < top)
            throw new InvalidDataException("Control anchors must be ordered values between zero and one.");
        return SetKnownProperties(currentSourceText, identity,
            [("anchor_left", NumberLiteral(left)), ("anchor_top", NumberLiteral(top)), ("anchor_right", NumberLiteral(right)), ("anchor_bottom", NumberLiteral(bottom))]);
    }
    public string SetControlOffsets(string currentSourceText, GodotSceneNodeIdentity identity, double left, double top, double right, double bottom)
    {
        _ = DemandControl(currentSourceText, identity);
        if (new[] { left, top, right, bottom }.Any(v => !Finite(v))) throw new InvalidDataException("Control offsets exceed the finite inspector bounds.");
        return SetKnownProperties(currentSourceText, identity,
            [("offset_left", NumberLiteral(left)), ("offset_top", NumberLiteral(top)), ("offset_right", NumberLiteral(right)), ("offset_bottom", NumberLiteral(bottom))]);
    }
    public string SetControlWidth(string currentSourceText, GodotSceneNodeIdentity identity, double width)
    {
        var layout = DemandControl(currentSourceText, identity);
        if (!Finite(width) || width < 0) throw new InvalidDataException("Width must be finite and non-negative.");
        if (layout.AnchorLeft != layout.AnchorRight)
            throw new InvalidDataException("A stretched Control's width depends on its parent; choose matching horizontal anchors before setting a fixed width.");
        return SetKnownProperties(currentSourceText, identity, [("offset_right", NumberLiteral(layout.OffsetLeft + width))]);
    }
    private GodotControlLayout DemandControl(string current, GodotSceneNodeIdentity identity)
    {
        var node = DemandCurrent(current, identity);
        return node.Control is { IsSupported: true } layout ? layout
            : throw new InvalidDataException(node.Control?.Notice ?? "Select a supported Control node.");
    }

    private static GodotPrimitiveMesh? ReadMesh(IReadOnlyList<GodotSceneDocumentProperty> properties, Dictionary<string, Section> resources)
    {
        var mesh = properties.FirstOrDefault(p => p.Name == "mesh");
        var id = mesh is null ? null : ReferenceId(mesh.RawValue, "SubResource");
        if (id is null || !resources.TryGetValue(id, out var section)
            || !section.Attributes.TryGetValue("type", out var rawType) || !TryQuoted(rawType, out var type)
            || section.Properties.GroupBy(p => p.Name, StringComparer.Ordinal).Any(g => g.Count() > 1)) return null;
        var p = section.Properties; var center = Vector3.Zero;
        if (!TryVector(p, "center_offset", GodotSceneValueKind.Vector3, Vector3.Zero, out center)) return null;
        if (type == "BoxMesh")
        {
            if (!TryVector(p, "size", GodotSceneValueKind.Vector3, Vector3.One, out var size) || size.X <= 0 || size.Y <= 0 || size.Z <= 0) return null;
            return new(GodotPrimitiveMeshKind.Box, id, size, center, 0, 0, 0, size.Y, 1);
        }
        if (type is "PlaneMesh" or "QuadMesh")
        {
            var fallback = type == "QuadMesh" ? Vector3.One : new Vector3(2, 2, 0);
            if (!TryVector(p, "size", GodotSceneValueKind.Vector2, fallback, out var plane)
                || plane.X <= 0 || plane.Y <= 0 || !TryNumber(p, "orientation", type == "QuadMesh" ? 2 : 1, out var orientation)
                || orientation is not (0 or 1 or 2)) return null;
            var size = orientation switch { 0 => new Vector3(0, plane.X, plane.Y), 1 => new Vector3(plane.X, 0, plane.Y), _ => new Vector3(plane.X, plane.Y, 0) };
            return new(type == "QuadMesh" ? GodotPrimitiveMeshKind.Quad : GodotPrimitiveMeshKind.Plane, id, size, center, 0, 0, 0, 0, (int)orientation);
        }
        if (type == "CylinderMesh")
        {
            if (!TryNumber(p, "top_radius", .5, out var top) || !TryNumber(p, "bottom_radius", .5, out var bottom)
                || !TryNumber(p, "height", 2, out var height) || top < 0 || bottom < 0 || top + bottom <= 0 || height <= 0) return null;
            var radius = Math.Max(top, bottom);
            return new(GodotPrimitiveMeshKind.Cylinder, id, new((float)(radius * 2), (float)height, (float)(radius * 2)), center, radius, top, bottom, height, 1);
        }
        if (type is "SphereMesh" or "CapsuleMesh")
        {
            if (!TryNumber(p, "radius", .5, out var radius) || !TryNumber(p, "height", type == "SphereMesh" ? 1 : 2, out var height)
                || radius <= 0 || height <= 0 || type == "CapsuleMesh" && height < radius * 2
                || p.Any(v => v.Name == "is_hemisphere" && v.Boolean != false)) return null;
            return new(type == "SphereMesh" ? GodotPrimitiveMeshKind.Sphere : GodotPrimitiveMeshKind.Capsule,
                id, new((float)(radius * 2), (float)height, (float)(radius * 2)), center, radius, radius, radius, height, 1);
        }
        return null;
    }

    public string AddNode(string currentSourceText, GodotSceneNodeIdentity parentIdentity, string name, string registeredType)
    {
        var parent = DemandCurrent(currentSourceText, parentIdentity);
        if (!RegisteredNodeTypes.Contains(registeredType, StringComparer.Ordinal)
            || _sections.FirstOrDefault()?.Attributes.GetValueOrDefault("format") != "3")
            throw new InvalidDataException("Choose a registered built-in node type in a format-3 scene.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || name is "." or ".."
            || name.Any(c => char.IsControl(c) || c is '.' or '/' or '\\' or ':' or '@' or '"' or '%'))
            throw new InvalidDataException("Use a unique child-node name without path separators or reserved characters.");
        if (Nodes.Count >= GodotSceneOutline.MaximumNodes) throw new InvalidDataException("The scene node limit was reached.");
        var path = parent.NodePath == "." ? name : parent.NodePath + "/" + name;
        if (Nodes.Any(n => n.NodePath == path)) throw new InvalidDataException("A node with that path already exists; it was preserved.");
        var position = _sections.FirstOrDefault(s => s.Kind is "connection" or "editable")?.Header.Start ?? SourceText.Length;
        var newline = PreferredNewline();
        var leading = position > 0 && SourceText[position - 1] is not ('\r' or '\n') ? newline : "";
        var declaration = leading + newline + $"[node name={Quoted(name)} type={Quoted(registeredType)} parent={Quoted(parent.NodePath)}]" + newline;
        return Replace(currentSourceText, [(new(position, 0), declaration)]);
    }
}
