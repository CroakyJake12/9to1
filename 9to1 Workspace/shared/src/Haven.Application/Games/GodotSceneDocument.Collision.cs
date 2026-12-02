namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    /// <summary>
    /// Reads only an unambiguous built-in Shape2D declared in this exact text
    /// scene. It never opens a resource path, evaluates a value, instantiates a
    /// script or changes the source. Runtime collision settings are not a
    /// promise of physics execution in an authoring projection.
    /// </summary>
    public GodotAuthoringShape2D ReadInlineCollisionShape2D(GodotSceneNodeIdentity identity)
    {
        var node = DemandCurrent(SourceText, identity);
        if (node.Type != "CollisionShape2D")
            throw new InvalidDataException("Select a declared CollisionShape2D node to read its shape.");
        if (_sections[0].Attributes.GetValueOrDefault("format") != "3")
            throw new InvalidDataException("Collision overlays currently require a format 3 text scene; the original resource remains source-only.");
        var property = node.Property("shape");
        var raw = property?.RawValue.Trim() ?? "";
        var opening = raw.IndexOf('(');
        if (raw.Length == 0 || raw == "null")
            throw new InvalidDataException("No collision shape is assigned.");
        if (raw.Contains('\r') || raw.Contains('\n') || opening < 0 || !raw.EndsWith(')')
            || raw[..opening].Trim() != "SubResource"
            || !TryQuoted(raw[(opening + 1)..^1].Trim(), out var id) || ScalarId(raw[(opening + 1)..^1].Trim()) is null)
            throw new InvalidDataException("Only a quoted inline SubResource shape is represented; external resources and expressions remain source-only.");

        var matches = _sections.Where(section => section.Kind == "sub_resource"
            && section.Attributes.TryGetValue("id", out var resourceId) && ScalarId(resourceId) == id).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException("The inline collision shape resource is missing or has an ambiguous duplicate ID.");
        var shape = matches[0];
        if (shape.Header.Number >= _sections.First(section => section.Kind == "node").Header.Number
            || shape.Attributes.Keys.Any(key => key is not ("type" or "id"))
            || !shape.Attributes.TryGetValue("id", out var headerId) || !TryQuoted(headerId, out _)
            || !shape.Attributes.TryGetValue("type", out var rawType) || !TryQuoted(rawType, out var type))
            throw new InvalidDataException("The inline shape declaration is malformed, out of resource order or contains unsupported attributes.");
        if (shape.Properties.GroupBy(value => value.Name, StringComparer.Ordinal).Any(group => group.Count() > 1))
            throw new InvalidDataException("Duplicate inline shape properties are ambiguous; collision geometry remains source-only.");

        string[] dimensions = type switch
        {
            "RectangleShape2D" => new[] { "size" },
            "CircleShape2D" => ["radius"],
            "CapsuleShape2D" => ["radius", "height"],
            _ => throw new InvalidDataException("Only inline RectangleShape2D, CircleShape2D and CapsuleShape2D geometry is represented.")
        };
        foreach (var value in shape.Properties)
        {
            if (dimensions.Contains(value.Name, StringComparer.Ordinal) || value.Name.StartsWith("metadata/", StringComparison.Ordinal)) continue;
            if (value.Name == "resource_name" && value.Kind == GodotSceneValueKind.String
                || value.Name == "resource_local_to_scene" && value.Kind == GodotSceneValueKind.Boolean
                || value.Name == "custom_solver_bias" && value.Kind == GodotSceneValueKind.Number
                || value.Name == "script" && value.RawValue.Trim() == "null") continue;
            throw new InvalidDataException("Inline shape property '" + value.Name + "' is not represented by the passive built-in overlay.");
        }

        const double maximum = 1_000_000;
        double Positive(string name, double fallback)
        {
            if (!TryNumber(shape.Properties, name, fallback, out var value) || value <= 0 || value > maximum)
                throw new InvalidDataException("Collision shape dimensions must be positive finite literals no larger than 1,000,000.");
            return value;
        }
        if (type == "RectangleShape2D")
        {
            var size = shape.Properties.FirstOrDefault(value => value.Name == "size");
            if (size is not null && (!size.IsEditable || size.Kind != GodotSceneValueKind.Vector2
                || size.Components.Count != 2 || size.Components.Any(value => value <= 0 || value > maximum)))
                throw new InvalidDataException("RectangleShape2D size requires two positive finite bounded components.");
            // Godot 4 defaults: RectangleShape2D.size = Vector2(20, 20).
            return new(GodotAuthoringShape2DKind.Rectangle,
                size is null ? new(20, 20) : new(size.Components[0], size.Components[1]));
        }
        var radius = Positive("radius", 10);
        if (type == "CircleShape2D") return new(GodotAuthoringShape2DKind.Circle, Radius: radius);
        var height = Positive("height", 30);
        if (height < radius * 2)
            throw new InvalidDataException("CapsuleShape2D height is smaller than twice its radius; refusing to guess the donor's property normalization.");
        return new(GodotAuthoringShape2DKind.Capsule, Radius: radius, Height: height);
    }
}
