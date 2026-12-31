using System.Globalization;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Apps.Canvas;

public enum CanvasRnoteInkKind { Solid, Marker, Rectangle, Ellipse, Line, Arrow }

/// <summary>Resolved properties supported by the actual native donor bridge; preset editing cannot alter earlier strokes.</summary>
public sealed record CanvasRnoteInkStyle(CanvasRnoteInkKind Kind = CanvasRnoteInkKind.Solid,
    string Color = "#FF000000", double BaseWidth = 2.5, double Opacity = 1)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public uint? TextureSeed { get; init; }
    public static CanvasRnoteInkStyle Default { get; } = new();
    internal bool IsShape => Kind is CanvasRnoteInkKind.Rectangle or CanvasRnoteInkKind.Ellipse or
        CanvasRnoteInkKind.Line or CanvasRnoteInkKind.Arrow;
    internal string ToolId => Kind switch
    {
        CanvasRnoteInkKind.Solid => "pen",
        CanvasRnoteInkKind.Marker => "highlighter",
        _ when IsShape => "shape." + Kind.ToString().ToLowerInvariant(),
        _ => throw new ArgumentOutOfRangeException(nameof(Kind))
    };

    internal (uint Tool, double Red, double Green, double Blue, double Alpha) ValidateAndResolve()
    {
        if (TextureSeed.HasValue && Kind == CanvasRnoteInkKind.Marker)
            throw new ArgumentException("Choose the pen or a shape to use a pencil texture.");
        if (!Enum.IsDefined(Kind) || !double.IsFinite(BaseWidth) || BaseWidth is < 0.5 or > 200 ||
            !double.IsFinite(Opacity) || Opacity is < 0 or > 1 || Color is null || Color.Length != 9 || Color[0] != '#' ||
            !uint.TryParse(Color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var argb))
            throw new ArgumentException("Rnote ink requires a supported drawing tool, #AARRGGBB colour, width 0.5..200 and opacity 0..1.");
        return (IsShape ? 4u : Kind == CanvasRnoteInkKind.Solid ? 0u : 1u, ((argb >> 16) & 255) / 255d,
            ((argb >> 8) & 255) / 255d, (argb & 255) / 255d, (argb >> 24) / 255d * Opacity);
    }

    internal CanvasBrushProperties BrushSnapshot()
    {
        ValidateAndResolve();
        var parameters = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["brushStyle"] = JsonSerializer.SerializeToElement(Kind.ToString().ToLowerInvariant())
        };
        if (TextureSeed is { } seed) parameters.Add("textureSeed", JsonSerializer.SerializeToElement(seed));
        return new()
        {
            EngineId = "rnote", Color = Color.ToUpperInvariant(), BaseWidth = BaseWidth, Opacity = Opacity,
            EngineParameters = parameters
        };
    }
}
