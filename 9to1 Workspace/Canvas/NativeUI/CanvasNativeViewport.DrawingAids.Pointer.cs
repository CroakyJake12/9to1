using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace HavenOS.Apps.Canvas;

public partial class CanvasNativeViewport
{
    private static double DistanceBetween(Point a, Point b) => ((Vector)(b - a)).Length;

    private bool TryProjection(out Matrix matrix, out Rect clip)
    {
        matrix = Matrix.Identity; clip = default;
        if (!HasCurrentFrame() || _frame is not { } frame || _bitmap is not { } bitmap ||
            Bounds.Width <= 0 || Bounds.Height <= 0) return false;
        var fit = Math.Min(Bounds.Width / bitmap.PixelSize.Width, Bounds.Height / bitmap.PixelSize.Height);
        var w = fit * bitmap.PixelSize.Width;
        var h = fit * bitmap.PixelSize.Height;
        var camera = Camera();
        var sx = w / frame.Width * camera.M11;
        var sy = h / frame.Height * camera.M22;
        var left = (Bounds.Width - w) * .5 * camera.M11 + camera.M31;
        var top = (Bounds.Height - h) * .5 * camera.M22 + camera.M32;
        clip = new Rect(left, top, w * camera.M11, h * camera.M22);
        matrix = new Matrix(sx, 0, 0, sy, left - frame.X * sx, top - frame.Y * sy);
        return matrix.HasInverse;
    }

    internal sealed partial class DrawingAids
    {
        private Point Map(Point point) => _view.TryProjection(out var projection, out _) ? point.Transform(projection) : point;

        private void Press(object? sender, PointerPressedEventArgs args)
        {
            if (args.Handled || !UsingTools || _tool == Tool.List || _pointer is not null ||
                !args.GetCurrentPoint(_view).Properties.IsLeftButtonPressed) return;
            var cursor = args.GetPosition(_view);
            if (_view.ToDocumentPoint(cursor) is not { } point) return;
            _message = "";
            if (_tool == Tool.Colour)
            {
                Sample(point, true);
                _probe = null; _hover = null;
                Changed(); args.Handled = true;
                return;
            }
            _prior = (_a, _b);
            if (_tool == Tool.Guide && _a is { } left && _b is { } right)
            {
                if (DistanceBetween(Map(right), cursor) <= 13) _drag = Drag.Angle;
                else if (DistanceBetween(Map(Project(point, left, right)), cursor) <= 13)
                {
                    _drag = Drag.Centre;
                    _offset = point - (left + (right - left) / 2);
                }
                else return;
            }
            else if (_b is { } end && DistanceBetween(Map(end), cursor) <= 12) _drag = Drag.End;
            else if (_b is not null && _a is { } start && DistanceBetween(Map(start), cursor) <= 12) _drag = Drag.Start;
            else if (_a.HasValue && !_b.HasValue) { _drag = Drag.End; _b = point; }
            else { _a = point; _b = null; _drag = Drag.NewPoint; }
            _preview = null;
            _press = cursor;
            _pointer = args.Pointer;
            args.Pointer.Capture(_view);
            args.PreventGestureRecognition();
            args.Handled = true;
            SyncFields(); Changed();
        }

        private void Move(object? sender, PointerEventArgs args)
        {
            if (args.Handled || !UsingTools || _tool == Tool.List || _view._panPointer is not null) return;
            var cursor = args.GetPosition(_view);
            if (_view.ToDocumentPoint(cursor) is not { } point)
            {
                if (_probe is not null || _hover is not null) { _probe = null; _hover = null; Changed(); }
                return;
            }
            if (_pointer == args.Pointer)
            {
                DragTo(point, cursor, args.KeyModifiers);
                args.Handled = true;
            }
            else if (_pointer is not null) return;
            else if (_tool == Tool.Measure && _a.HasValue && !_b.HasValue) _preview = point;
            else if (_tool == Tool.Colour) Sample(point, false);
            else return;
            Changed();
        }

        private void DragTo(Point point, Point cursor, KeyModifiers modifiers)
        {
            switch (_drag)
            {
                case Drag.NewPoint:
                    if (DistanceBetween(cursor, _press) >= 3) _b = point;
                    break;
                case Drag.Start: _a = point; break;
                case Drag.End: _b = point; break;
                case Drag.Centre when _prior is ({ } a, { } b):
                    var centre = point - _offset;
                    if (InFrame(centre))
                    {
                        var half = (b - a) / 2;
                        _a = centre - half;
                        _b = centre + half;
                    }
                    break;
                case Drag.Angle when _prior is ({ } start, { } end):
                    var guideCentre = start + (end - start) / 2;
                    Vector delta = point - guideCentre;
                    if (delta.Length < .05) return;
                    var degrees = Math.Atan2(delta.Y, delta.X) * 180 / Math.PI;
                    if (modifiers.HasFlag(KeyModifiers.Shift)) degrees = 15 * Math.Round(degrees / 15);
                    SetGuide(guideCentre, degrees, DistanceBetween(end, start));
                    break;
            }
            SyncFields();
        }

        private void Release(object? sender, PointerReleasedEventArgs args)
        {
            if (_pointer != args.Pointer) return;
            var cursor = args.GetPosition(_view);
            if (UsingTools && _view.ToDocumentPoint(cursor) is { } point)
            {
                DragTo(point, cursor, args.KeyModifiers);
                ReleasePointer();
            }
            else CancelPointer();
            args.Handled = true;
            Changed();
        }

        private void ReleasePointer()
        {
            var pointer = _pointer;
            _pointer = null; _drag = Drag.None;
            pointer?.Capture(null);
        }

        private void CancelPointer()
        {
            if (_pointer is null) return;
            (_a, _b) = _prior;
            _preview = null;
            Array.Fill(_fields, "");
            SyncFields();
            ReleasePointer();
        }
        private void Lost(object? sender, PointerCaptureLostEventArgs args)
        {
            if (_pointer != args.Pointer) return;
            CancelPointer(); Changed();
        }
        private void Detached(object? sender, VisualTreeAttachmentEventArgs args) => CancelPointer();

        private void Leave(object? sender, PointerEventArgs args)
        {
            if (_probe is null && _hover is null) return;
            _probe = null; _hover = null;
            Changed();
        }

        private static Point Project(Point point, Point a, Point b)
        {
            var delta = b - a;
            var offset = point - a;
            var squared = delta.X * delta.X + delta.Y * delta.Y;
            var t = squared <= 0 ? 0 : Math.Clamp((offset.X * delta.X + offset.Y * delta.Y) / squared, 0, 1);
            return a + delta * t;
        }

        internal void BeginPen(Point point)
        {
            _snap = DrawingGuide && _a is { } a && _b is { } b &&
                DistanceBetween(Map(Project(point, a, b)), Map(point)) <= 11;
        }
        internal void EndPen() => _snap = false;
        internal Point Constrain(Point point)
        {
            if (!_snap || !DrawingGuide || _a is not { } a || _b is not { } b) return point;
            var projected = Project(point, a, b);
            return InFrame(projected) ? projected : point;
        }

        private bool Sample(Point point, bool retain)
        {
            if (!InFrame(point) || _view._raster is not { } pixels || !TryFrame(out var f)) return false;
            var colour = Pixel(pixels, f, point);
            if (retain)
            {
                _sample = colour;
                _fields[0] = Num(point.X); _fields[1] = Num(point.Y);
                _probe = null; _hover = null;
                _message = "Colour selected";
            }
            else { _probe = point; _hover = colour; _message = ""; }
            return true;
        }

        private Color Pixel(CanvasRasterFrame pixels, Rect frame, Point point)
        {
            var x = Math.Clamp((int)((point.X - frame.X) / frame.Width * pixels.Width), 0, pixels.Width - 1);
            var y = Math.Clamp((int)((point.Y - frame.Y) / frame.Height * pixels.Height), 0, pixels.Height - 1);
            var offset = y * pixels.Stride + x * 4;
            var data = pixels.PremultipliedBgra;
            var alpha = data[offset + 3];
            byte Channel(int component) => alpha == 0 ? (byte)0 :
                (byte)Math.Min(255, (data[offset + component] * 255 + alpha / 2) / alpha);
            return _view.InkDraft.CompositeAt(point, Color.FromArgb(alpha, Channel(2), Channel(1), Channel(0)));
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (!(UsingTools || DrawingGuide) || _tool == Tool.List || !_view.TryProjection(out var transform, out var clip)) return;
            var ink = _view._selectionFeedback.OutlineBrush ?? Brushes.DodgerBlue;
            if (_tool == Tool.Colour)
            {
                if (_probe is { } point && _view._raster is { } pixels && TryFrame(out var frame))
                    Magnify(context, point, pixels, frame, ink);
                return;
            }
            using var canvas = context.PushClip(clip);
            if (_a is not { } start) return;
            var a = start.Transform(transform);
            var tip = End;
            var b = tip?.Transform(transform) ?? a;
            var round = new Pen(ink, 2, lineCap: PenLineCap.Round);
            var handle = new Pen(Brushes.White, 1.6);
            if (tip.HasValue && DistanceBetween(b, a) > 0)
            {
                if (_tool == Tool.Guide)
                {
                    Vector d = b - a;
                    var unit = d / d.Length;
                    var normal = new Vector(-unit.Y, unit.X);
                    // The snap line is the straightedge's leading edge. In Pen
                    // mode keep the ruler on one side so new ink stays visible.
                    var offset = normal * (DrawingGuide ? 11 : 0);
                    using (context.PushOpacity(.16))
                        context.DrawLine(new Pen(ink, 16, lineCap: PenLineCap.Round), a + offset, b + offset);
                    var tick = new Pen(ink, 1);
                    var spacing = d.Length / DistanceBetween(start, tip.Value);
                    for (var step = 0; spacing < 7 && step < 30; step++)
                        spacing *= step % 3 == 1 ? 2.5 : 2;
                    for (var i = 0; i < 4096 && i * spacing <= d.Length; i++)
                    {
                        var p = a + unit * (i * spacing) + normal * (DrawingGuide ? 4 : 0);
                        context.DrawLine(tick, p, p + normal * (i % 5 == 0 ? 9 : 4));
                    }
                    if (DrawingGuide)
                    {
                        context.DrawLine(tick, a + normal * 3, b + normal * 3);
                        return;
                    }
                }
                context.DrawLine(new Pen(Brushes.White, 4), a, b);
                context.DrawLine(round, a, b);
            }
            context.DrawEllipse(ink, handle, a, 6, 6);
            if (tip.HasValue)
            {
                context.DrawEllipse(ink, handle, b, 6, 6);
                if (_tool == Tool.Guide) context.DrawEllipse(Brushes.White, null, b, 2.5, 2.5);
            }
        }

        private void Magnify(DrawingContext context, Point point, CanvasRasterFrame pixels, Rect frame, IBrush ink)
        {
            var cursor = Map(point);
            var origin = cursor + new Vector(cursor.X + 104 > Bounds.Width ? -96 : 20, cursor.Y < 106 ? 20 : -96);
            const int cell = 10;
            var frameBox = new Rect(origin.X - 3, origin.Y - 3, 76, 76);
            context.DrawRectangle(Brushes.White, new Pen(ink, 2), frameBox, 6, 6);
            for (var y = -3; y <= 3; y++)
                for (var x = -3; x <= 3; x++)
                {
                    var source = point + new Vector(x * frame.Width / pixels.Width, y * frame.Height / pixels.Height);
                    var colour = InFrame(source) ? Pixel(pixels, frame, source) : Colors.Transparent;
                    var box = new Rect(origin.X + (x + 3) * cell, origin.Y + (y + 3) * cell, cell, cell);
                    context.DrawRectangle(new SolidColorBrush(colour), null, box);
                }
            context.DrawRectangle(null, new Pen(ink, 2), new Rect(origin.X + 30, origin.Y + 30, cell, cell));
        }
    }
}
