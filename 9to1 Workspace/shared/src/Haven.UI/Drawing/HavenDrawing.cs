namespace Haven.UI;

public abstract record HavenBrush;
public sealed record HavenTokenBrush(string Token) : HavenBrush;
public sealed record HavenSolidBrush(byte A, byte R, byte G, byte B) : HavenBrush;
/// <summary>Equally spaced stops across an element, left to right or top to bottom.</summary>
public sealed record HavenLinearGradientBrush(IReadOnlyList<HavenSolidBrush> Stops, bool Vertical = false) : HavenBrush;
/// <summary>A subtle contrast tint chosen from the resolved effective surface colour.</summary>
public sealed record HavenContrastHoverBrush(HavenBrush Background) : HavenBrush;
public sealed record HavenPen(HavenBrush Brush, double Thickness);

public enum HavenFillRule { EvenOdd, NonZero }
public enum HavenSweepDirection { CounterClockwise, Clockwise }

public abstract record HavenPathSegment;
public sealed record HavenLineSegment(HavenPoint End) : HavenPathSegment;
public sealed record HavenQuadraticBezierSegment(HavenPoint Control, HavenPoint End) : HavenPathSegment;
public sealed record HavenCubicBezierSegment(HavenPoint Control1, HavenPoint Control2, HavenPoint End) : HavenPathSegment;
public sealed record HavenArcSegment(
    HavenPoint End,
    HavenSize Radius,
    double RotationDegrees = 0,
    bool IsLargeArc = false,
    HavenSweepDirection SweepDirection = HavenSweepDirection.Clockwise) : HavenPathSegment;

public sealed record HavenPathFigure(HavenPoint Start, IReadOnlyList<HavenPathSegment> Segments, bool Closed = false);

/// <summary>A backend-neutral path containing one or more independently closed figures.</summary>
public sealed record HavenPath(IReadOnlyList<HavenPathFigure> Figures, HavenFillRule FillRule = HavenFillRule.EvenOdd)
{
    public HavenPath(IReadOnlyList<HavenPoint> points, bool closed = false)
        : this(ToFigure(points, closed)) { }

    private static IReadOnlyList<HavenPathFigure> ToFigure(IReadOnlyList<HavenPoint> points, bool closed)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0) return [];
        return [new HavenPathFigure(points[0], points.Skip(1).Select(point => (HavenPathSegment)new HavenLineSegment(point)).ToArray(), closed)];
    }
}

/// <summary>Path geometry. A ViewBox maps reusable local coordinates into the command bounds.</summary>
public sealed record HavenGeometry(HavenPath Path, HavenRect? ViewBox = null);
public sealed record HavenTransform(double ScaleX = 1, double ScaleY = 1, double RotationDegrees = 0, double TranslateX = 0, double TranslateY = 0);
public sealed record HavenImage(string Source);
public enum HavenImageLayout { Contain, Cover, Fill, None }
public sealed record HavenTextLayout(string Text, string FontFamily, double FontSize, int FontWeight, double MaxWidth = double.PositiveInfinity, bool CenterVertically = false, bool Italic = false)
{
    /// <summary>Only default/system chrome opts into the host's scoped interface
    /// family. Existing authored/custom drawing layouts retain their own font.</summary>
    public bool UseInterfaceFont { get; init; }
    public bool UseHeadingFont { get; init; }
    public bool SingleLineEllipsis { get; init; }
    public HavenParagraphAlignment Alignment { get; init; }
    public bool Underline { get; init; }
    public int? EditingCaret { get; init; }
    // The retained input has one finite wrapped origin for text, selection,
    // caret and hit testing. The legacy single-line editing descriptor stays
    // unchanged and does not participate in this vertical viewport.
    public bool BoundedMultilineViewport { get; init; }
    public double MultilineViewportOffsetY { get; init; }
    public HavenParagraphLayout? Paragraph { get; init; }
    public int ParagraphStart { get; init; }
    public int ParagraphLength { get; init; }
    public HavenPoint ParagraphOrigin { get; init; }

    /// <summary>Preserves local or inherited authored font declarations while
    /// carrying default chrome intent into backend measurement and drawing.</summary>
    public static HavenTextLayout FromElement(string text, HavenElement element,
        double maxWidth = double.PositiveInfinity, bool centerVertically = false)
    {
        ArgumentNullException.ThrowIfNull(element);
        HavenElement? fontOwner = element;
        while (fontOwner is not null && fontOwner.GetValueSource(HavenProperties.FontFamily) <= HavenValueSource.SystemClass)
            fontOwner = fontOwner.Parent;
        var boundedInput = element is Components.Input { UsesBoundedMultilineViewport: true } input ? input : null;
        return new HavenTextLayout(text, (fontOwner ?? element).GetValue(HavenProperties.FontFamily),
            element.GetValue(HavenProperties.FontSize), element.GetValue(HavenProperties.FontWeight),
            maxWidth, centerVertically, Italic: element.GetValue(HavenProperties.Italic))
        {
            UseInterfaceFont = fontOwner is null,
            UseHeadingFont = fontOwner is null && element is Components.Text
                { Level: Components.TextLevel.H1 or Components.TextLevel.H2 or Components.TextLevel.H3 or Components.TextLevel.H4 },
            SingleLineEllipsis = element is Components.Input { Multiline: false }
                || element is Components.Button && element.GetValue(HavenProperties.MaxHeight) is { Unit: HavenLengthUnit.Pixel, Value: <= 38 },
            EditingCaret = element is Components.Input { Multiline: false } field &&
                field.State.HasFlag(HavenElementState.Focused) && !string.IsNullOrEmpty(field.Text) ? field.CaretIndex : null,
            BoundedMultilineViewport = boundedInput is not null,
            MultilineViewportOffsetY = boundedInput?.MultilineViewportOffsetY ?? 0d
        };
    }
}
public sealed record HavenShadow(HavenBrush Brush, double Blur, double OffsetX, double OffsetY, double Spread = 0, double Opacity = 1d);
public sealed record HavenGlow(HavenBrush Brush, double Blur, double Opacity);

/// <summary>Logical viewport and physical render-scale information supplied by a platform backend.</summary>
public sealed record HavenRenderSurfaceMetrics(HavenSize Viewport, double RenderScale, HavenPlatform Platform)
{
    public HavenSize PixelSize => new(
        Math.Max(0, Viewport.Width * Math.Max(0, RenderScale)),
        Math.Max(0, Viewport.Height * Math.Max(0, RenderScale)));
}

public abstract record HavenDrawCommand(HavenRect Bounds, double Opacity = 1d);
public sealed record HavenPushTransformCommand(HavenRect Rect, HavenTransform Transform, HavenPoint Origin) : HavenDrawCommand(Rect);
public sealed record HavenPopTransformCommand(HavenRect Rect) : HavenDrawCommand(Rect);
public sealed record HavenPushClipCommand(HavenRect Rect) : HavenDrawCommand(Rect);
public sealed record HavenPopClipCommand(HavenRect Rect) : HavenDrawCommand(Rect);
public sealed record HavenFillRoundedRectCommand(HavenRect Rect, HavenBrush Brush, double Radius, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha);
public sealed record HavenStrokeRoundedRectCommand(HavenRect Rect, HavenPen Pen, double Radius, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha);
/// <summary>
/// A retained button's independent focus indicator. The backend resolves the
/// owning theme's focus colour/thickness and insets it beyond the authored border.
/// </summary>
public sealed record HavenFocusRingCommand(HavenRect Rect, double Radius, double BorderWidth = 0d, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha)
{
    /// <summary>The current fill, used to keep the independent focus ink readable.</summary>
    public HavenBrush? Background { get; init; }
    /// <summary>Opacity of the contrast-hover overlay currently painted over that fill.</summary>
    public double HoverOpacity { get; init; }
}
public sealed record HavenTextCommand(HavenRect Rect, HavenTextLayout Layout, HavenBrush Brush, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha);
public sealed record HavenTextSelectionCommand(HavenRect Rect, HavenTextLayout Layout, int SelectionStart, int SelectionLength, HavenBrush Brush, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha);
public sealed record HavenCaretCommand(HavenRect Rect, HavenTextLayout PrefixLayout, HavenBrush Brush, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha)
{
    public HavenTextLayout? FullLayout { get; init; }
    public int CaretIndex { get; init; } = -1;
}
public sealed record HavenLineCommand(HavenPoint Start, HavenPoint End, HavenPen Pen, double Alpha = 1d) : HavenDrawCommand(new HavenRect(Math.Min(Start.X, End.X), Math.Min(Start.Y, End.Y), Math.Abs(End.X - Start.X), Math.Abs(End.Y - Start.Y)), Alpha);
public sealed record HavenEllipseCommand(HavenRect Rect, HavenBrush Brush, HavenPen? Pen = null, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha);
public sealed record HavenGeometryCommand(HavenRect Rect, HavenGeometry Geometry, HavenBrush? Fill = null, HavenPen? Stroke = null, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha);
public sealed record HavenImageCommand(HavenRect Rect, HavenImage Image, HavenImageLayout Layout = HavenImageLayout.Contain, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha);
public sealed record HavenIconCommand(HavenRect Rect, string Key, HavenBrush Brush, double Alpha = 1d) : HavenDrawCommand(Rect, Alpha);
public sealed record HavenShadowCommand(HavenRect Rect, HavenShadow Shadow, double Radius) : HavenDrawCommand(Rect, Shadow.Opacity);
public sealed record HavenGlowCommand(HavenRect Rect, HavenGlow Glow, double Radius) : HavenDrawCommand(Rect, Glow.Opacity);

public sealed class HavenDrawingContext
{
    private readonly List<HavenDrawCommand> _commands = [];
    private List<Haven.UI.Components.Select>? _overlaySelects;
    public IReadOnlyList<HavenDrawCommand> Commands => _commands;
    public void Add(HavenDrawCommand command) => _commands.Add(command ?? throw new ArgumentNullException(nameof(command)));

    internal IReadOnlyList<Haven.UI.Components.Select> OverlaySelects => _overlaySelects ?? (IReadOnlyList<Haven.UI.Components.Select>)[];

    internal void CollectOverlaySelect(Haven.UI.Components.Select select)
    {
        ArgumentNullException.ThrowIfNull(select);
        (_overlaySelects ??= []).Add(select);
    }

    internal void ClearOverlaySelects() => _overlaySelects?.Clear();
}
