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

    // Use the installed artwork rather than a parallel hard-coded drawing.
    private static IImage? ResolveGamesAtlasIcon(string source, Control target)
    {
        if (source.StartsWith("icon:", StringComparison.Ordinal))
            return ResolveCatalogIcon(source[5..], target);
        return source is "avares://Haven/Assets/GamesAtlas/2d.svg" or "avares://Haven/Assets/GamesAtlas/3d.svg"
            or "avares://Haven/Assets/GamesAtlas/arrow.svg" or "avares://Haven/Assets/GamesAtlas/dev.svg"
            or "avares://Haven/Assets/GamesAtlas/play.svg" or "avares://Haven/Assets/GamesAtlas/search.svg"
            or "avares://Haven/Assets/GamesAtlas/ui.svg"
                ? Haven.Desktop.HavenUI.Backend.HavenPackagedSvgResolver.Resolve(source, target)
                : null;
    }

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
