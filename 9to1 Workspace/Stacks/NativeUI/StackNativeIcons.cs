using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CakeOS.Cui.Runtime;
using Haven.UI;

namespace HavenOS.Apps.Stacks.NativeUI;

/// <summary>Bounded CUI image resolver for the Stacks NativeUI surface. It resolves only
/// symbolic `icon:` requests from the shared canonical vector catalogue and performs no
/// file or network access. Each registry owns its resolver; no global state is installed.</summary>
internal static class StackNativeIcons
{
    internal static CuiControlRegistry CreateRegistry()
    {
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        registry.RegisterImageSourceResolver(Resolve);
        return registry;
    }

    private static IImage? Resolve(string source, Control target)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Length > 128 ||
            !source.StartsWith("icon:", StringComparison.Ordinal)) return null;
        var key = source[5..];
        if (key.Length == 0 || key.Length > 64 ||
            key.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-')) return null;
        IBrush brush = Brushes.White;
        if (target.Resources.TryGetResource("CuiTextBrush", null, out var resource) && resource is IBrush found)
            brush = found;
        return DrawCatalogIcon(key, brush);
    }

    private static IImage DrawCatalogIcon(string key, IBrush brush)
    {
        var sourceGeometry = HavenIconCatalog.Resolve(key);
        var geometry = new StreamGeometry();
        using (var writer = geometry.Open())
        {
            writer.SetFillRule(sourceGeometry.Path.FillRule == HavenFillRule.NonZero ? FillRule.NonZero : FillRule.EvenOdd);
            foreach (var figure in sourceGeometry.Path.Figures)
            {
                writer.BeginFigure(Point(figure.Start), false);
                foreach (var segment in figure.Segments)
                {
                    switch (segment)
                    {
                        case HavenLineSegment line: writer.LineTo(Point(line.End), true); break;
                        case HavenQuadraticBezierSegment quadratic:
                            writer.QuadraticBezierTo(Point(quadratic.Control), Point(quadratic.End), true); break;
                        case HavenCubicBezierSegment cubic:
                            writer.CubicBezierTo(Point(cubic.Control1), Point(cubic.Control2), Point(cubic.End), true); break;
                        case HavenArcSegment arc:
                            writer.ArcTo(Point(arc.End), new Size(arc.Radius.Width, arc.Radius.Height), arc.RotationDegrees,
                                arc.IsLargeArc, arc.SweepDirection == HavenSweepDirection.Clockwise
                                    ? SweepDirection.Clockwise : SweepDirection.CounterClockwise, true);
                            break;
                        default: throw new InvalidOperationException($"Unsupported canonical icon segment: {segment.GetType().Name}.");
                    }
                }
                writer.EndFigure(figure.Closed);
            }
        }
        var pen = new Pen(brush, HavenIconCatalog.StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var image = new DrawingImage(new GeometryDrawing { Geometry = geometry, Pen = pen });
        if (sourceGeometry.ViewBox is { } viewBox)
            image.Viewbox = new Rect(viewBox.X, viewBox.Y, viewBox.Width, viewBox.Height);
        return image;
    }

    private static Point Point(HavenPoint point) => new(point.X, point.Y);
}
