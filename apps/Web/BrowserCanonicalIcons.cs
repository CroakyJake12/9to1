using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.UI;
using System.Runtime.CompilerServices;

namespace NineToOne.Web;

/// <summary>Resolves canonical Image sources from the maintained vector catalog.
/// This adapter performs no file/network access and owns no application controls.</summary>
internal static class BrowserCanonicalIcons
{
    private static readonly ConditionalWeakTable<CuiControlRegistry, object> Registrations = new();
    private static readonly object RegistrationLock = new();
    private static readonly ConditionalWeakTable<Control, CanonicalIconInk> Inks = new();
    internal static void Register(CuiControlRegistry registry, Func<string, Control, IImage?>? additionalSource = null)
    {
        lock (RegistrationLock)
        {
            if (Registrations.TryGetValue(registry, out _)) return;
            registry.RegisterImageSourceResolver((source, target) => additionalSource?.Invoke(source, target) ?? Resolve(source, target));
            Registrations.Add(registry, new object());
        }
    }

    private static IImage? Resolve(string source, Control target)
    {
        // Colour samples are picker data, not an alternate application palette.
        if (source.StartsWith("color:", StringComparison.Ordinal) && Color.TryParse(source[6..], out var colour))
        {
            var outline = target.TryFindResource("CuiLineBrush", out var value) && value is IBrush line ? line : null;
            return new DrawingImage(new GeometryDrawing
            {
                Geometry = new RectangleGeometry(new Rect(3, 3, 18, 18), 3, 3),
                Brush = new SolidColorBrush(colour), Pen = outline is null ? null : new Pen(outline, 1)
            }) { Viewbox = new Rect(0, 0, 24, 24) };
        }
        if (!source.StartsWith("icon:", StringComparison.Ordinal)) return null;
        return ResolveCatalogIcon(source[5..], target);
    }

    internal static IImage ResolveCatalogIcon(string key, Control target)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 64 || key.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
            throw new ArgumentException("A catalog icon requires a bounded symbolic key.", nameof(key));
        if (!target.Resources.TryGetResource("CuiTextBrush", null, out var resource) || resource is not IBrush brush)
            throw new InvalidOperationException("The icon's scoped CUI text brush is unavailable.");
        return DrawCatalogIcon(key, brush, target);
    }

    // A permanent mark on a coloured file image has its own ink. Interactive
    // icons still follow the nearest live CUI foreground via ResolveCatalogIcon.
    internal static IImage DrawCatalogIcon(string key, IBrush brush, Control? target = null,
        double stroke = HavenIconCatalog.StrokeWidth)
    {
        // The shared browser/Spaces host uses the canonical management glyph. Desktop may
        // supply its packaged Spaces rail SVG first through additionalSource.
        var sourceGeometry = HavenIconCatalog.Resolve(key == "manage-spaces" ? "settings" : key);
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
                        case HavenQuadraticBezierSegment quadratic: writer.QuadraticBezierTo(Point(quadratic.Control), Point(quadratic.End), true); break;
                        case HavenCubicBezierSegment cubic: writer.CubicBezierTo(Point(cubic.Control1), Point(cubic.Control2), Point(cubic.End), true); break;
                        case HavenArcSegment arc: writer.ArcTo(Point(arc.End), new Size(arc.Radius.Width, arc.Radius.Height), arc.RotationDegrees, arc.IsLargeArc,
                            arc.SweepDirection == HavenSweepDirection.Clockwise ? SweepDirection.Clockwise : SweepDirection.CounterClockwise, true); break;
                        default: throw new InvalidOperationException($"Unsupported canonical icon segment: {segment.GetType().Name}.");
                    }
                }
                writer.EndFigure(figure.Closed);
            }
        }
        var pen = new Pen(brush, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var image = new DrawingImage(new GeometryDrawing
        {
            Geometry = geometry,
            Pen = pen
        });
        if (target is not null) TrackInk(target, brush, ink => pen.Brush = ink);
        if (sourceGeometry.ViewBox is { } viewBox)
            image.Viewbox = new Rect(viewBox.X, viewBox.Y, viewBox.Width, viewBox.Height);
        return image;
    }

    private static Point Point(HavenPoint point) => new(point.X, point.Y);

    // A decoded currentColor path and a catalogue stroke follow the same
    // foreground. Rebinding an Image replaces the previous paint callback.
    internal static void TrackInk(Control target, IBrush fallback, Action<IBrush> paint) =>
        Inks.GetValue(target, static control => new CanonicalIconInk(control)).Set(paint, fallback);

    private sealed class CanonicalIconInk
    {
        private readonly Control _target;
        private TemplatedControl? _owner;
        private Action<IBrush>? _paint;
        private IBrush? _fallback;
        private IBrush? _last;

        internal CanonicalIconInk(Control target)
        {
            _target = target;
            target.AttachedToVisualTree += (_, _) => Attach();
            target.DetachedFromVisualTree += (_, _) => Detach();
            target.ResourcesChanged += (_, _) => Apply();
            if (target.IsAttachedToVisualTree()) Attach();
        }

        internal void Set(Action<IBrush> paint, IBrush fallback)
        {
            _paint = paint;
            _fallback = fallback;
            _last = null;
            Apply();
        }

        private void Attach()
        {
            Detach();
            _owner = _target is Button or MenuItem ? (TemplatedControl)_target
                : _target.GetVisualAncestors().OfType<TemplatedControl>().FirstOrDefault(item => item is Button or MenuItem);
            if (_owner is not null) _owner.PropertyChanged += Changed;
            Apply();
        }

        private void Detach()
        {
            if (_owner is not null) _owner.PropertyChanged -= Changed;
            _owner = null;
        }

        private void Changed(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == TemplatedControl.ForegroundProperty) Apply();
        }

        private void Apply()
        {
            if (_paint is null) return;
            var ink = _owner?.Foreground ??
                (_target.TryFindResource("CuiTextBrush", out var value) ? value as IBrush : null) ?? _fallback;
            if (ink is null || ReferenceEquals(ink, _last)) return;
            _last = ink;
            _paint(ink);
            _target.InvalidateVisual();
        }
    }
}
