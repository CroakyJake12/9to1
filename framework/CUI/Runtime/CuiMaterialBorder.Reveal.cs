using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace CakeOS.Cui.Runtime;

public partial class CuiMaterialBorder
{
    private TextReveal? _textReveal;
    private Point? _entry;

    internal void SetRevealOrigin(Point origin)
    {
        _entry = origin;
        _textReveal?.SetRevealOrigin(origin);
    }

    internal void SetTextReveal(IBrush? rim, TimeSpan duration)
    {
        if (_textReveal is null && rim is not null)
        {
            _textReveal = new TextReveal(this) { IsHitTestVisible = false, Focusable = false };
            if (_entry is { } point) _textReveal.SetRevealOrigin(point);
            VisualChildren.Add(_textReveal);
            InvalidateArrange();
        }
        _textReveal?.SetTextReveal(rim, duration);
    }

    private sealed class TextReveal(CuiMaterialBorder owner) : Control
    {
        private IBrush? _rim;
        private Point? _revealOrigin;
        private double _shown;
        private double _from;
        private double _target;
        private long _start;
        private TimeSpan _interval;
        private DispatcherTimer? _revealClock;

        internal void SetRevealOrigin(Point origin) => _revealOrigin = origin;

        internal void SetTextReveal(IBrush? rim, TimeSpan duration)
        {
            if (_rim is null && rim is null) return;
            var target = rim is null ? 0d : 1d;
            if (rim is not null && !Equals(rim, _rim))
            {
                _rim = rim;
                InvalidateVisual();
            }
            if (duration <= TimeSpan.Zero)
            {
                _revealClock?.Stop();
                _shown = _target = target;
                _rim = rim;
                InvalidateVisual();
                return;
            }
            if (_target == target) return;
            _target = target;
            _start = Stopwatch.GetTimestamp();
            _from = _shown;
            _interval = TimeSpan.FromMilliseconds(duration.TotalMilliseconds * (target == 1 ? 1.3 : .7));
            if (_revealClock is null)
            {
                _revealClock = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
                _revealClock.Tick += OnRevealFrame;
            }
            _revealClock.Start();
        }

        private void OnRevealFrame(object? sender, EventArgs args)
        {
            var t = Math.Clamp(Stopwatch.GetElapsedTime(_start).TotalMilliseconds / _interval.TotalMilliseconds, 0, 1);
            _shown = _from + (_target - _from) * (1 - (1 - t) * (1 - t));
            if (t >= 1)
            {
                _revealClock?.Stop();
                if (_target == 0) _rim = null;
            }
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (_rim is not { } ink || _shown <= 0 || Bounds.Width <= 2 || Bounds.Height <= 2) return;
            var bounds = new Rect(Bounds.Size);
            var point = _revealOrigin ?? bounds.Center;
            var x = Math.Max(point.X, bounds.Width - point.X);
            var y = Math.Max(point.Y, bounds.Height - point.Y);
            var radius = _shown * Math.Sqrt(x * x + y * y);
            using var mask = context.PushGeometryClip(new EllipseGeometry(
                new Rect(point.X - radius, point.Y - radius, 2 * radius, 2 * radius)));
            var shape = bounds.Deflate(.85);
            var rounding = Math.Min(owner.CornerRadius.TopLeft, shape.Height / 2);
            using (context.PushOpacity(.068)) context.DrawRectangle(ink, null, shape, rounding, rounding);
            context.DrawRectangle(null, new Pen(ink, 1.45), shape, rounding, rounding);
        }
    }
}
