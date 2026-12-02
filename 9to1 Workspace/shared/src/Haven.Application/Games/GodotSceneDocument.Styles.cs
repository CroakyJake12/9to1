namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    /// <summary>
    /// Changes only requested built-in text/rectangle style properties in the original scene text.
    /// Null means leave that property unchanged, including any inherited theme. This creates no resources.
    /// The existing exact-source and node-identity admission applies before any replacement is produced.
    /// </summary>
    public string SetControlStyle(string currentSourceText, GodotSceneNodeIdentity identity,
        int? fontSize, GodotAuthoringColor? fontColor, GodotAuthoringColor? rectangleColor)
    {
        var node = DemandCurrent(currentSourceText, identity);
        if (node.Type is not ("Label" or "Button" or "TextEdit" or "ColorRect"))
            throw new InvalidDataException("Style editing supports declared Label, Button, TextEdit and ColorRect nodes.");
        if ((fontSize is not null || fontColor is not null) && node.Type is not ("Label" or "Button" or "TextEdit"))
            throw new InvalidDataException("Font overrides require a declared Label, Button or TextEdit node.");
        if (rectangleColor is not null && node.Type != "ColorRect")
            throw new InvalidDataException("A rectangle colour requires a declared ColorRect node.");
        if (fontSize is { } size && size is < 1 or > 256)
            throw new InvalidDataException("Font size must be a whole number from 1 to 256.");

        var values = new List<(string Name, string Literal)>();
        if (fontSize is { } requestedSize)
        {
            const string property = "theme_override_font_sizes/font_size";
            if (node.Property(property) is not { Kind: GodotSceneValueKind.Number, Number: { } currentSize } || currentSize != requestedSize)
                values.Add((property, NumberLiteral(requestedSize)));
        }
        if (fontColor is { } requestedFontColor)
            AddColor("theme_override_colors/font_color", requestedFontColor);
        if (rectangleColor is { } requestedRectangleColor)
            AddColor("color", requestedRectangleColor);
        return SetKnownProperties(currentSourceText, identity, values);

        void AddColor(string property, GodotAuthoringColor color)
        {
            var components = new[] { color.R, color.G, color.B, color.A };
            if (components.Any(channel => !double.IsFinite(channel) || channel is < 0 or > 1))
                throw new InvalidDataException("Style colours require finite RGBA channels from zero to one.");
            // A semantic no-op preserves the original spacing and exponent spelling of a valid four-channel colour.
            if (node.Property(property) is { Kind: GodotSceneValueKind.Color, Components: { Count: 4 } existing }
                && existing.SequenceEqual(components)) return;
            values.Add((property, "Color(" + string.Join(", ", components.Select(NumberLiteral)) + ")"));
        }
    }
}
