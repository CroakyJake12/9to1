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
            // Rotate around the selected accent, with the brightest band
            // centred on the chosen stop. The resting rail schedules no frames.
            var hue = theme.H - 38 + 58 * _shown;
            Color Tone(double offset, double light) => new HslColor(1, (hue + offset + 360) % 360,
                Math.Clamp(theme.S, .52, .79), light).ToRgb();
            var gradient = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(vertical ? 0 : reverse ? 1 : 0, vertical && reverse ? 1 : 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(vertical ? 0 : reverse ? 0 : 1, vertical && !reverse ? 1 : 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Tone(-23, .40), 0),
                    new GradientStop(Tone(4, .60), .22),
                    new GradientStop(Tone(28, .69 + .06 * _pulse), .56),
                    new GradientStop(Tone(9, .53), 1)
                }
            };
            using (context.PushOpacity(.40)) context.DrawRectangle(gradient, null, pill);
            using (context.PushClip(filled))
            {
                context.DrawRectangle(gradient, null, pill);
                var count = Math.Clamp((int)(length / size * 2.4), 9, 60);
                for (var i = 0; i < count; i++)
                {
                    var along = ((i + .35) / count) * (length - size) + size * .5;
                    var across = breadth * .5 + Math.Sin(2.4 * i + .8 * _shown) * thickness * .34;
                    var radius = size * (.021 + .019 * (i % 5) / 4) * (1 + .4 * _pulse);
                    var point = vertical ? new Point(across, along) : new Point(along, across);
                    using var opacity = context.PushOpacity(.32 + .54 * (i % 7) / 6);
                    context.DrawEllipse(foreground, null, point, radius, radius);
                }
            }
        }
        if (owner.IsKeyboardFocusWithin || _pulse > 0)
        {
            var halo = size * (.54 + .06 * _pulse);
            using var opacity = context.PushOpacity(.26 + .28 * _pulse);
            context.DrawEllipse(accent, null, centre, halo, halo);
        }
    }
}
