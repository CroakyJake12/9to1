using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace CakeOS.Apps.Boards.App;

/// <summary>Native visual adapter for the canonical page drawing layer.</summary>
public static class BoardInkOverlayRenderer
{
    public static async Task RenderReadOnlyAsync(Panel overlay, BoardsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(viewModel);
        var pageId = viewModel.SelectedPageId;
        var panX = viewModel.InkPanX;
        var panY = viewModel.InkPanY;
        var zoom = viewModel.InkZoom;
        var strokes = await viewModel.GetInkStrokesAsync(pageId);
        if (!string.Equals(pageId, viewModel.SelectedPageId, StringComparison.Ordinal)) return;
        overlay.Children.Clear();
        overlay.IsHitTestVisible = false;
        AutomationProperties.SetName(overlay, "Page drawing layer");
        FitPage(overlay, strokes, panX, panY, zoom, 0);
        foreach (var stroke in strokes)
        {
            if (stroke.Points.Count == 0) continue;
            stroke.Selected = false;
            AddRenderedStroke(overlay, stroke, panX, panY, zoom);
        }
    }

    /// <summary>The containing page grid supplies the content extent.
    /// A minimum keeps blank pages writable and lets ink grow the scroll area.
    /// An explicit height would centre a short overlay inside a tall document.</summary>
    public static void ApplyOverlayExtent(Panel overlay, double strokeExtentHeight) =>
        ApplyOverlayExtent(overlay, strokeExtentHeight, 0);

    internal static void ApplyOverlayExtent(Panel overlay, double strokeExtentHeight, double viewportHeight)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        overlay.MinHeight = Math.Max(0, Math.Max(viewportHeight, strokeExtentHeight));
    }

    // Keep page coordinates independent of window size. A smaller window
    // needs access to the ink outside its initial horizontal viewport.
    internal static void FitPage(Panel overlay, IReadOnlyList<InkStrokeView> strokes,
        double panX, double panY, double zoom, double viewportHeight)
    {
        var right = 0d;
        var bottom = 0d;
        foreach (var stroke in strokes)
        foreach (var point in stroke.Points)
        {
            right = Math.Max(right, point.X * zoom + panX + stroke.Width + 12);
            bottom = Math.Max(bottom, point.Y * zoom + panY + stroke.Width + 48);
        }
        overlay.MinWidth = right;
        ApplyOverlayExtent(overlay, bottom, viewportHeight);
    }

    public static void AddRenderedStroke(Panel overlay, InkStrokeView stroke, double panX, double panY, double zoom)
    {
        if (stroke.Points.Count == 1)
        {
            var point = ToOverlayCoordinates(stroke.Points[0].X, stroke.Points[0].Y, panX, panY, zoom);
            var diameter = EffectiveStrokeWidth(stroke, stroke.Points) * 1.5;
            AddDot(overlay, point, diameter, BrushForInk(stroke.Color));
            if (stroke.Selected) AddDot(overlay, point, Math.Max(10, diameter + 4), Brushes.Transparent, BoardsTheme.AccentBrush, 2);
            return;
        }

        var points = stroke.Points.Select(point => ToOverlayCoordinates(point.X, point.Y, panX, panY, zoom)).ToArray();
        AddPolyline(overlay, points, BrushForInk(stroke.Color), EffectiveStrokeWidth(stroke, stroke.Points),
            string.Equals(stroke.Tool, "Highlighter", StringComparison.OrdinalIgnoreCase) ? 0.42 : 1);
        if (!stroke.Selected) return;
        foreach (var endpoint in new[] { stroke.Points[0], stroke.Points[^1] })
        {
            var point = ToOverlayCoordinates(endpoint.X, endpoint.Y, panX, panY, zoom);
            AddDot(overlay, point, 10, Brushes.White, BoardsTheme.AccentBrush, 2);
        }
    }

    public static void AddLiveDot(Panel overlay, Point point, double diameter, IBrush fill) =>
        AddDot(overlay, point, diameter, fill, tag: "live-ink");

    public static void AddLiveStroke(Panel overlay, IReadOnlyList<Point> points, IBrush brush,
        double width, double opacity) => AddPolyline(overlay, points, brush, width, opacity, "live-ink");

    // An outline keeps dark ink legible on a dark page (and vice versa).
    // Never rewrite the stroke, its clipboard payload or its exported colour.
    private static IBrush? Outline(Panel overlay, IBrush ink)
    {
        if (ink is not ISolidColorBrush { Color.A: > 0 } pen ||
            !overlay.TryFindResource("CuiBackgroundBrush", out var resource) ||
            resource is not ISolidColorBrush background ||
            CuiContrast.Ratio(pen.Color, background.Color) >= 3) return null;
        return new SolidColorBrush(CuiContrast.EnsureForegroundContrast(pen.Color, background.Color, 4.5));
    }

    private static void AddDot(Panel overlay, Point center, double diameter, IBrush fill,
        IBrush? stroke = null, double strokeThickness = 0, object? tag = null)
    {
        if (stroke is null && Outline(overlay, fill) is { } edge)
        {
            stroke = edge;
            strokeThickness = 1;
            diameter += 2;
        }
        var dot = new Ellipse
        {
            Tag = tag,
            Width = diameter,
            Height = diameter,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = strokeThickness,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
        };
        PlaceAtCenter(overlay, dot, center);
        overlay.Children.Add(dot);
    }

    private static void AddPolyline(Panel overlay, IReadOnlyList<Point> points, IBrush brush,
        double width, double opacity, object? tag = null)
    {
        if (points.Count < 2) return;
        var minX = points.Min(point => point.X);
        var minY = points.Min(point => point.Y);
        var maxX = points.Max(point => point.X);
        var maxY = points.Max(point => point.Y);
        var boundsWidth = Math.Max(1, maxX - minX);
        var boundsHeight = Math.Max(1, maxY - minY);
        var path = points.Select(point => new Point(point.X - minX, point.Y - minY)).ToList();
        if (opacity == 1 && Outline(overlay, brush) is { } edge) Paint(edge, width + 2);
        Paint(brush, width);

        void Paint(IBrush pen, double thickness)
        {
            var polyline = new Polyline
            {
                Tag = tag,
                Points = path,
                Stroke = pen,
                StrokeThickness = thickness,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Opacity = opacity,
                Width = boundsWidth,
                Height = boundsHeight,
                Stretch = Stretch.None,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            };
            PlaceAtCenter(overlay, polyline, new Point(minX + boundsWidth / 2, minY + boundsHeight / 2));
            overlay.Children.Add(polyline);
        }
    }

    private static void PlaceAtCenter(Panel overlay, Control element, Point center)
    {
        if (overlay is Canvas)
        {
            Canvas.SetLeft(element, center.X - element.Width / 2);
            Canvas.SetTop(element, center.Y - element.Height / 2);
            return;
        }

        CuiLayoutProperties.SetDocumentCenter(element, center);
    }

    private static Point ToOverlayCoordinates(double x, double y, double panX, double panY, double zoom) =>
        new(x * zoom + panX, y * zoom + panY);

    private static double EffectiveStrokeWidth(InkStrokeView stroke, IReadOnlyList<InkPointView> points) =>
        Math.Clamp(stroke.Width * Math.Clamp(points.Average(point => point.Pressure), 0.25, 1), 0.8, 64);

    private static IBrush BrushForInk(string color)
    {
        try { return new SolidColorBrush(Color.Parse(color)); }
        catch { return Brushes.Black; }
    }
}
