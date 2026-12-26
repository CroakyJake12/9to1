using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace CakeOS.Cui.Runtime;

/// <summary>Optional spectrum treatment for a discrete range. The original
/// Track and Thumb own hit testing, keyboard navigation and automation.</summary>
internal sealed class CuiSpectrumRail(Slider owner, Thumb thumb) : Control
{
    private bool _active, _queued;
    private long _started;
    private double _from, _to, _shown, _duration, _pulse;

    private bool HighContrast => owner.TryFindResource("CuiHighContrast", out var value) && value is true;
    private bool Motion => !HighContrast && !(owner.TryFindResource("CuiReduceMotion", out var value) && value is true);
    private double Position => owner.Maximum > owner.Minimum
        ? Math.Clamp((owner.Value - owner.Minimum) / (owner.Maximum - owner.Minimum), 0, 1) : 0;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _active = true;
        _from = _to = _shown = Position;
        owner.PropertyChanged += Changed;
        thumb.PropertyChanged += Changed;
        owner.ResourcesChanged += PaletteChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _active = false;
        _duration = _pulse = 0;
        owner.PropertyChanged -= Changed;
        thumb.PropertyChanged -= Changed;
        owner.ResourcesChanged -= PaletteChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void PaletteChanged(object? sender, ResourcesChangedEventArgs e)
    {
        if (!Motion) { _shown = _to; _duration = _pulse = 0; }
        InvalidateVisual();
    }

    private void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == RangeBase.ValueProperty || e.Property == RangeBase.MinimumProperty ||
            e.Property == RangeBase.MaximumProperty)
        {
            var next = Position;
            if (next == _to) return;
            _to = next;
            _from = _shown;
            _started = Stopwatch.GetTimestamp();
            _duration = Motion && owner.TryFindResource("CuiButtonMotionDuration", out var timing) &&
                timing is TimeSpan duration ? duration.TotalMilliseconds * 2 : 0;
            if (_duration > 0 && IsEffectivelyVisible) QueueFrame();
            else { _shown = _to; _pulse = _duration = 0; }
        }
        else if (e.Property != BoundsProperty && e.Property != Slider.IsDirectionReversedProperty &&
            e.Property != Slider.OrientationProperty && e.Property != IsKeyboardFocusWithinProperty) return;
        InvalidateVisual();
    }

    private void QueueFrame()
    {
        if (_queued || !_active || TopLevel.GetTopLevel(owner) is not { } top) return;
        _queued = true;
        top.RequestAnimationFrame(_ =>
        {
            _queued = false;
            if (!_active || _duration <= 0) return;
            var t = IsEffectivelyVisible && Motion
                ? Math.Clamp(Stopwatch.GetElapsedTime(_started).TotalMilliseconds / _duration, 0, 1) : 1;
            _shown = _to + (_from - _to) * Math.Pow(1 - t, 3);
            _pulse = Math.Sin(Math.PI * t);
            InvalidateVisual();
            if (t < 1) QueueFrame();
            else _duration = 0;
        });
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0 || thumb.Bounds.Width <= 0 ||
            !owner.TryFindResource("CuiAccentPrimaryBrush", out var primary) || primary is not IBrush accent ||
            !owner.TryFindResource("CuiSpectrumBaseColor", out var color) || color is not Color baseColor ||
            !owner.TryFindResource("CuiSliderTrackBrush", out var track) || track is not IBrush background ||
            !owner.TryFindResource("CuiSliderThumbBrush", out var ink) || ink is not IBrush foreground) return;
        var vertical = owner.Orientation == Orientation.Vertical;
        var reverse = owner.IsDirectionReversed != vertical;
        var length = vertical ? Bounds.Height : Bounds.Width;
        var breadth = vertical ? Bounds.Width : Bounds.Height;
        var size = Math.Min(breadth, Math.Min(thumb.Bounds.Width, thumb.Bounds.Height));
        var thickness = size * .84;
        var inset = (size - thickness) / 2;
        if (length <= size || thickness <= 0) return;
        Rect Lane(double start, double extent) => vertical
            ? new Rect((breadth - thickness) / 2, start, thickness, extent)
            : new Rect(start, (breadth - thickness) / 2, extent, thickness);
        var pill = new RoundedRect(Lane(inset, length - 2 * inset), thickness / 2);
        var centre = thumb.Bounds.Center;
        var split = Math.Clamp(vertical ? centre.Y : centre.X, 0, length);
        var filled = reverse ? Lane(split, length - split) : Lane(0, split);
        context.DrawRectangle(background, null, pill);
        using (context.PushClip(pill))
        {
            if (HighContrast) { context.DrawRectangle(accent, null, filled); return; }
            var theme = baseColor.ToHsl();
            // The three response stops progress from blue to violet. Task
            // stops deepen from coral to crimson. The last stop is gold.
            // Interpolate in unwrapped hue space during a transition.
            ReadOnlySpan<double> hues = [207, 235, 270, 358, 355, 346, 404];
            ReadOnlySpan<double> lights = [.48, .52, .52, .60, .51, .39, .49];
            var level = _shown * (hues.Length - 1);
            var at = Math.Min(hues.Length - 2, (int)level);
            var blend = level - at;
            var hue = hues[at] + blend * (hues[at + 1] - hues[at]);
            var light = lights[at] + blend * (lights[at + 1] - lights[at]);
            var depth = _shown < .5 ? 17d : 8d;
            Color Tone(double offset, double delta) => new HslColor(1, (hue + offset * depth + 360) % 360,
                Math.Min(.94, .64 + theme.S * .16 + .12 * Math.Max(0, level - 5)), light + delta).ToRgb();
            var gradient = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(vertical ? 0 : reverse ? 1 : 0, vertical && reverse ? 1 : 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(vertical ? 0 : reverse ? 0 : 1, vertical && !reverse ? 1 : 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Tone(-1, -.12), 0),
                    new GradientStop(Tone(-.25, .02 + .04 * _pulse), .33),
                    new GradientStop(Tone(.95, .08), .72),
                    new GradientStop(Tone(.2, -.02), 1)
                }
            };
            using (context.PushOpacity(.30)) context.DrawRectangle(gradient, null, pill);
            using (context.PushClip(filled)) context.DrawRectangle(gradient, null, pill);

            // Contours form a continuous relief map. Shift their crests on
            // selection changes without changing the native pointer geometry.
            var contours = new StreamGeometry();
            using (var path = contours.Open())
            {
                var drift = .10 * _shown + .04 * _pulse;
                for (var i = -4; i <= 4; i++)
                {
                    var line = i * .19;
                    Point At(double position, double elevation)
                    {
                        var axis = length * (reverse ? 1 - position : position);
                        var cross = breadth / 2 + thickness * elevation;
                        return vertical ? new Point(cross, axis) : new Point(axis, cross);
                    }
                    path.BeginFigure(At(-.12, line + .14), false);
                    path.CubicBezierTo(At(.03, line - 1.1), At(.08 + drift, line + .78), At(.24 + drift, line * .65));
                    path.CubicBezierTo(At(.38 + drift, line * .6 - .76), At(.42, line + .74), At(.60, line + .04));
                    path.CubicBezierTo(At(.71, line - .48), At(.78 + drift, line * .55 - .27), At(.86 + drift, line * .7 + .08));
                    path.CubicBezierTo(At(.94 + drift, line + .61), At(1.03, line + .19), At(1.18, line - .55));
                    path.EndFigure(false);
                }
            }
            var pen = new Pen(foreground, size * .035);
            using (context.PushOpacity(.10)) context.DrawGeometry(null, pen, contours);
            using (context.PushClip(filled))
            using (context.PushOpacity(.29 + .14 * _pulse))
                context.DrawGeometry(null, pen, contours);
        }
        if (owner.IsKeyboardFocusWithin || _pulse > 0)
        {
            var halo = size * (.54 + .06 * _pulse);
            using var opacity = context.PushOpacity(.26 + .28 * _pulse);
            context.DrawEllipse(accent, null, centre, halo, halo);
        }
    }
}
