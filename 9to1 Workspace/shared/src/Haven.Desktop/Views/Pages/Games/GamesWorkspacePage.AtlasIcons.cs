using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CakeOS.Cui.Runtime;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private static CuiControlRegistry CreateGamesAtlasRegistry()
    {
        var registry = new CuiControlRegistry();
        registry.RegisterImageSourceResolver(ResolveGamesAtlasIcon);
        return registry;
    }

    // Direct native drawing translation of the fixed GamesAtlas SVGs plus the shared
    // canonical vector catalog. No arbitrary URI/file access and no relaxation of the
    // strict packaged SVG resolver.
    private static IImage? ResolveGamesAtlasIcon(string source, Control target)
    {
        if (source.StartsWith("icon:", StringComparison.Ordinal))
            return ResolveCatalogIcon(source[5..], target);
        Geometry[]? shapes = source switch
        {
            "avares://Haven/Assets/GamesAtlas/2d.svg" => [StreamGeometry.Parse("M12 3v18"), StreamGeometry.Parse("M3 12h18"), new RectangleGeometry(new Rect(3, 3, 18, 18), 2, 2)],
            "avares://Haven/Assets/GamesAtlas/3d.svg" => [StreamGeometry.Parse("M21 8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16Z"), StreamGeometry.Parse("m3.3 7 8.7 5 8.7-5"), StreamGeometry.Parse("M12 22V12")],
            "avares://Haven/Assets/GamesAtlas/arrow.svg" => [StreamGeometry.Parse("M7 7h10v10"), StreamGeometry.Parse("M7 17 17 7")],
            "avares://Haven/Assets/GamesAtlas/dev.svg" => [StreamGeometry.Parse("m18 16 4-4-4-4"), StreamGeometry.Parse("m6 8-4 4 4 4"), StreamGeometry.Parse("m14.5 4-5 16")],
            "avares://Haven/Assets/GamesAtlas/play.svg" => [StreamGeometry.Parse("M5 5a2 2 0 0 1 3.008-1.728l11.997 6.998a2 2 0 0 1 .003 3.458l-12 7A2 2 0 0 1 5 19z")],
            "avares://Haven/Assets/GamesAtlas/search.svg" => [StreamGeometry.Parse("m21 21-4.34-4.34"), new EllipseGeometry(new Rect(3, 3, 16, 16))],
            "avares://Haven/Assets/GamesAtlas/ui.svg" => [new RectangleGeometry(new Rect(3, 3, 18, 18), 2, 2), StreamGeometry.Parse("M3 9h18"), StreamGeometry.Parse("M9 21V9")],
            _ => null
        };
        if (shapes is null) return null;
        if (!target.TryFindResource("CuiTextBrush", out var resource) || resource is not IBrush brush)
            throw new InvalidOperationException("Games Atlas icon text brush is unavailable.");
        var group = new DrawingGroup();
        // 2.1 in the 24-unit viewbox reads as a ~1.6px stroke at the 19px
        // toolbar size instead of a hairline the owner reported as tiny/opaque.
        var pen = new Pen(brush, 2.1, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var shape in shapes) group.Children.Add(new GeometryDrawing { Geometry = shape, Pen = pen });
        return new DrawingImage(group) { Viewbox = new Rect(0, 0, 24, 24) };
    }

    /// <summary>Shared canonical 24×24 outline geometry used by every 9to1 icon surface.</summary>
    private static IImage? ResolveCatalogIcon(string key, Control target)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 64) return null;
        foreach (var character in key)
            if (!char.IsAsciiLetterOrDigit(character) && character != '-') return null;
        if (!target.TryFindResource("CuiTextBrush", out var brushResource) || brushResource is not IBrush brush)
            return null;
        var sourceGeometry = HavenIconCatalog.Resolve(key);
        var geometry = new StreamGeometry();
        using (var writer = geometry.Open())
        {
            writer.SetFillRule(sourceGeometry.Path.FillRule == HavenFillRule.NonZero ? FillRule.NonZero : FillRule.EvenOdd);
            foreach (var figure in sourceGeometry.Path.Figures)
            {
                writer.BeginFigure(new Point(figure.Start.X, figure.Start.Y), false);
                foreach (var segment in figure.Segments)
                {
                    switch (segment)
                    {
                        case HavenLineSegment line:
                            writer.LineTo(new Point(line.End.X, line.End.Y), true); break;
                        case HavenQuadraticBezierSegment quadratic:
                            writer.QuadraticBezierTo(new Point(quadratic.Control.X, quadratic.Control.Y),
                                new Point(quadratic.End.X, quadratic.End.Y), true); break;
                        case HavenCubicBezierSegment cubic:
                            writer.CubicBezierTo(new Point(cubic.Control1.X, cubic.Control1.Y),
                                new Point(cubic.Control2.X, cubic.Control2.Y),
                                new Point(cubic.End.X, cubic.End.Y), true); break;
                        case HavenArcSegment arc:
                            writer.ArcTo(new Point(arc.End.X, arc.End.Y),
                                new Size(arc.Radius.Width, arc.Radius.Height), arc.RotationDegrees, arc.IsLargeArc,
                                arc.SweepDirection == HavenSweepDirection.Clockwise
                                    ? SweepDirection.Clockwise : SweepDirection.CounterClockwise, true); break;
                        default: return null;
                    }
                }
                writer.EndFigure(figure.Closed);
            }
        }
        var image = new DrawingImage(new GeometryDrawing
        {
            Geometry = geometry,
            Pen = new Pen(brush, 2.1, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round)
        });
        if (sourceGeometry.ViewBox is { } viewBox)
            image.Viewbox = new Rect(viewBox.X, viewBox.Y, viewBox.Width, viewBox.Height);
        return image;
    }
}
