using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private static CuiControlRegistry CreateGamesAtlasRegistry()
    {
        var registry = new CuiControlRegistry();
        registry.RegisterImageSourceResolver(ResolveGamesAtlasIcon);
        return registry;
    }

    // Direct native drawing translation of the seven fixed GamesAtlas SVGs.
    // No arbitrary URI/file access and no relaxation of the strict packaged SVG resolver.
    private static IImage? ResolveGamesAtlasIcon(string source, Control target)
    {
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
        var pen = new Pen(brush, 1.75, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var shape in shapes) group.Children.Add(new GeometryDrawing { Geometry = shape, Pen = pen });
        return new DrawingImage(group) { Viewbox = new Rect(0, 0, 24, 24) };
    }
}
