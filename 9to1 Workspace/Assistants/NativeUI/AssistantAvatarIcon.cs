using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Haven.UI;

namespace HavenOS.Apps.Assistants.NativeUI;

/// <summary>Native rasterisation of the maintained canonical icon catalogue.
/// Text is the CUI-owned icon-key binding; it is never parsed as a path or URI.
/// This control opens no asset, store, network source or alternate UI scene.</summary>
public sealed class AssistantAvatarIcon : TextBlock
{
    public static readonly StyledProperty<IBrush?> BadgeBrushProperty =
        AvaloniaProperty.Register<AssistantAvatarIcon, IBrush?>(nameof(BadgeBrush));
    public IBrush? BadgeBrush { get => GetValue(BadgeBrushProperty); set => SetValue(BadgeBrushProperty, value); }
    static AssistantAvatarIcon() => AffectsRender<AssistantAvatarIcon>(BadgeBrushProperty);
    private readonly Func<string, IImage?>? _image;
    public AssistantAvatarIcon() : this(null) { }
    public AssistantAvatarIcon(Func<string, IImage?>? image)
    {
        _image = image;
        Bind(BadgeBrushProperty, this.GetResourceObservable("HavenAccentBrush"));
        Bind(ForegroundProperty, this.GetResourceObservable("HavenAccentInkBrush"));
        IsHitTestVisible = false;
    }
    public string IconKey => AssistantAvatarCatalogue.DisplayKey(Text);
    protected override Size MeasureOverride(Size availableSize) => new(48, 48);
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty) InvalidateVisual();
    }
    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0 || !double.IsFinite(size)) return;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        if (AssistantAvatarCatalogue.TryDot(IconKey, out var colour, out var face))
        {
            DrawDot(context, center, size, colour, face);
            return;
        }
        if (!AssistantAvatarCatalogue.IsListed(IconKey))
        {
            if (_image?.Invoke(IconKey) is { } image)
            {
                var bounds = new Rect(center.X - size / 2, center.Y - size / 2, size, size);
                using (context.PushGeometryClip(new EllipseGeometry(bounds))) context.DrawImage(image, bounds);
            }
            else DrawDot(context, center, size, 0, 0);
            return;
        }
        context.DrawEllipse(BadgeBrush, null, center, size / 2, size / 2);
        var source = HavenIconCatalog.Resolve(IconKey);
        var box = source.ViewBox ?? new HavenRect(0, 0, 24, 24);
        var scale = size * .60 / Math.Max(box.Width, box.Height);
        Point Map(HavenPoint point) => new(center.X + (point.X - box.X - box.Width / 2) * scale,
            center.Y + (point.Y - box.Y - box.Height / 2) * scale);
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.SetFillRule(source.Path.FillRule == HavenFillRule.NonZero ? FillRule.NonZero : FillRule.EvenOdd);
            foreach (var figure in source.Path.Figures)
            {
                path.BeginFigure(Map(figure.Start), false);
                foreach (var segment in figure.Segments)
                {
                    switch (segment)
                    {
                        case HavenLineSegment line: path.LineTo(Map(line.End), true); break;
                        case HavenQuadraticBezierSegment quadratic:
                            path.QuadraticBezierTo(Map(quadratic.Control), Map(quadratic.End), true); break;
                        case HavenCubicBezierSegment cubic:
                            path.CubicBezierTo(Map(cubic.Control1), Map(cubic.Control2), Map(cubic.End), true); break;
                        case HavenArcSegment arc:
                            path.ArcTo(Map(arc.End), new Size(arc.Radius.Width * scale, arc.Radius.Height * scale),
                                arc.RotationDegrees, arc.IsLargeArc,
                                arc.SweepDirection == HavenSweepDirection.Clockwise ? SweepDirection.Clockwise : SweepDirection.CounterClockwise, true); break;
                        default: throw new InvalidOperationException("The canonical icon contains an unsupported path segment.");
                    }
                }
                path.EndFigure(figure.Closed);
            }
        }
        context.DrawGeometry(null, new Pen(Foreground, Math.Max(1.5, size / 24)), geometry);
    }

    // Avatar colours are authored art. They never replace the theme's control colours.
    private static readonly IBrush[] Swatches = new[]
    {
        "#53D1CA", "#AE99FF", "#FFCA68", "#FF8B76", "#83DFB3", "#79BCFF", "#FFA4C9", "#BDDE68"
    }.Select(Brush.Parse).ToArray();
    private static readonly IBrush Ink = Brush.Parse("#182237");
    private static readonly IBrush Blush = Brush.Parse("#50F55372");
    private static void DrawDot(DrawingContext ctx, Point centre, double size, int colour, int face)
    {
        var r = size / 2;
        Point P(double x, double y) => new(centre.X + x * r, centre.Y + y * r);
        void Spot(double x, double y, double width, double height, IBrush? fill = null) =>
            ctx.DrawEllipse(fill ?? Ink, null, P(x,y), r * width, r * height);
        var line = new Pen(Ink, Math.Max(1.1, r * .115), lineCap: PenLineCap.Round);
        void Curve(double x, double y, double half, double depth)
        {
            var shape = new StreamGeometry();
            using (var path = shape.Open())
            {
                path.BeginFigure(P(x - half,y), false);
                path.QuadraticBezierTo(P(x, y + depth), P(x + half,y), true);
                path.EndFigure(false);
            }
            ctx.DrawGeometry(null, line, shape);
        }
        ctx.DrawEllipse(Swatches[colour], null, centre, r, r);
        if (face == 2)
        {
            ctx.DrawEllipse(null, line, P(-.34,-.10), .25*r, .25*r);
            ctx.DrawEllipse(null, line, P(.34,-.10), .25*r, .25*r);
            ctx.DrawLine(line, P(-.08,-.13), P(.08,-.13));
            Spot(-.32,-.09,.064,.10); Spot(.32,-.09,.064,.10);
        }
        else if (face is 4 or 5)
        {
            Curve(-.33,-.08,.14, face == 4 ? .16 : -.22);
            Curve(.33,-.08,.14, face == 4 ? .16 : -.22);
        }
        else
        {
            Spot(-.32,-.1,.095,.165);
            if (face == 1) Curve(.33,-.06,.14,-.17);
            else Spot(.32,-.10,.095,.165);
        }
        Spot(-.53,.21,.14,.074,Blush); Spot(.53,.21,.14,.074,Blush);
        if (face == 3) Spot(0,.32,.102,.13);
        else if (face == 5) Spot(0,.34,.20,.155);
        else Curve(0,.26,face == 4 ? .13 : .19,face == 4 ? .09 : .225);
    }
}
