using System.Text.Json;
using Haven.Application.Canvas;

namespace HavenOS.Apps.Canvas;

/// <summary>Shape feedback in document coordinates. Live drafts use the drag box.
/// Saved selection outlines use the native geometry and its retained affine transform.</summary>
public static class CanvasShapeOutline
{
    public static string Label(string toolId) => toolId switch
    {
        "shape.rectangle" => "Rectangle",
        "shape.ellipse" => "Ellipse",
        "shape.line" => "Line",
        "shape.arrow" => "Arrow",
        "highlighter" => "Marker",
        _ => "Stroke"
    };

    public static bool Supports(CanvasRnoteInkKind kind) => kind is CanvasRnoteInkKind.Rectangle
        or CanvasRnoteInkKind.Ellipse or CanvasRnoteInkKind.Line or CanvasRnoteInkKind.Arrow;

    public static bool HasExtent(CanvasRnoteInkKind kind, RnotePointerSample a, RnotePointerSample b) =>
        a.IsValid && b.IsValid && Supports(kind) && (kind is CanvasRnoteInkKind.Rectangle or CanvasRnoteInkKind.Ellipse
            ? Math.Abs(a.X - b.X) >= .5 && Math.Abs(a.Y - b.Y) >= .5
            : Math.Abs(a.X - b.X) >= .5 || Math.Abs(a.Y - b.Y) >= .5);

    public static CanvasStrokePathGeometry Draft(CanvasRnoteInkStyle style, RnotePointerSample a, RnotePointerSample b)
    {
        if (!HasExtent(style.Kind, a, b)) throw new ArgumentException("Drag to give the shape a size.");
        if (style.Kind is CanvasRnoteInkKind.Line or CanvasRnoteInkKind.Arrow)
            return Line(style, new(a.X, a.Y), new(b.X, b.Y));
        var centreX = (a.X + b.X) * .5;
        var centreY = (a.Y + b.Y) * .5;
        return Box(style.Kind, Math.Abs(a.X - b.X) * .5, Math.Abs(a.Y - b.Y) * .5,
            (x, y) => new(centreX + x, centreY + y));
    }

    internal static CanvasStrokePathGeometry Read(JsonElement entity, CanvasRnoteInkStyle style)
    {
        if (entity.ValueKind != JsonValueKind.Object || !entity.TryGetProperty("shape", out var shape) ||
            shape.ValueKind != JsonValueKind.Object) throw Invalid();
        var name = style.Kind switch
        {
            CanvasRnoteInkKind.Rectangle => "rect", CanvasRnoteInkKind.Ellipse => "ellipse",
            CanvasRnoteInkKind.Line => "line", CanvasRnoteInkKind.Arrow => "arrow",
            _ => throw Invalid()
        };
        if (!shape.TryGetProperty(name, out var node) || node.ValueKind != JsonValueKind.Object) throw Invalid();
        if (style.Kind is CanvasRnoteInkKind.Line or CanvasRnoteInkKind.Arrow)
            return Line(style, Vector(node, "start"), Vector(node, style.Kind == CanvasRnoteInkKind.Line ? "end" : "tip"));
        if (!node.TryGetProperty("transform", out var transform) || transform.ValueKind != JsonValueKind.Object ||
            !transform.TryGetProperty("affine", out var matrix) || matrix.ValueKind != JsonValueKind.Array ||
            matrix.GetArrayLength() != 9) throw Invalid();
        var m = matrix.EnumerateArray().Select(Number).ToArray();
        if (m[2] != 0 || m[5] != 0 || m[8] != 1) throw Invalid();
        var extent = style.Kind == CanvasRnoteInkKind.Ellipse ? Vector(node, "radii") :
            node.TryGetProperty("cuboid", out var cuboid) ? Vector(cuboid, "half_extents") : throw Invalid();
        // Rnote serialises nalgebra's affine columns in column-major order.
        return Box(style.Kind, extent.X, extent.Y,
            (x, y) => new(x * m[0] + y * m[3] + m[6], x * m[1] + y * m[4] + m[7]));
    }

    private static CanvasStrokePathPoint Vector(JsonElement node, string name)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(name, out var n) ||
            n.ValueKind != JsonValueKind.Array || n.GetArrayLength() != 2) throw Invalid();
        return new(Number(n[0]), Number(n[1]));
    }

    private static double Number(JsonElement value) => value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var number) && double.IsFinite(number) ? number : throw Invalid();
    private static InvalidDataException Invalid() => new("The selected shape has no supported outline.");
    private static CanvasStrokePathElement At(CanvasStrokePathPoint point) => new(point.X, point.Y, 1);

    private static CanvasStrokePathSegment To(CanvasStrokePathPoint end) =>
        new() { Kind = CanvasStrokePathSegmentKind.Line, End = At(end) };

    private static CanvasStrokePathGeometry Line(CanvasRnoteInkStyle style, CanvasStrokePathPoint a, CanvasStrokePathPoint b)
    {
        var path = new CanvasStrokePathGeometry { Start = At(a), Segments = [To(b)] };
        if (style.Kind == CanvasRnoteInkKind.Arrow)
        {
            // The donor sizes both arrowhead arms from the stroke width.
            var length = 10 * (1 + .18 * style.BaseWidth);
            var direction = Math.Atan2(b.Y - a.Y, b.X - a.X);
            CanvasStrokePathPoint Arm(double angle) => new(b.X + length * Math.Cos(direction + angle),
                b.Y + length * Math.Sin(direction + angle));
            path.Segments.Add(To(Arm(13 * Math.PI / 16)));
            path.Segments.Add(To(b));
            path.Segments.Add(To(Arm(-13 * Math.PI / 16)));
        }
        return path;
    }

    private static CanvasStrokePathGeometry Box(CanvasRnoteInkKind kind, double x, double y,
        Func<double, double, CanvasStrokePathPoint> map)
    {
        if (kind == CanvasRnoteInkKind.Rectangle)
            return new() { Start = At(map(-x, -y)), Segments = [To(map(x, -y)), To(map(x, y)), To(map(-x, y)), To(map(-x, -y))] };
        // Four cubic arcs. Only the feedback uses this approximation. The saved
        // ellipse keeps its actual Rnote radii and transform.
        const double k = .5522847498307936;
        CanvasStrokePathSegment Arc(double ax, double ay, double bx, double by, double ex, double ey) =>
            new() { Kind = CanvasStrokePathSegmentKind.Cubic, Control1 = map(ax, ay), Control2 = map(bx, by), End = At(map(ex, ey)) };
        return new()
        {
            Start = At(map(x, 0)),
            Segments = [Arc(x, k*y, k*x, y, 0, y), Arc(-k*x, y, -x, k*y, -x, 0),
                Arc(-x, -k*y, -k*x, -y, 0, -y), Arc(k*x, -y, x, -k*y, x, 0)]
        };
    }
}
