using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Haven.Application.Canvas;

namespace HavenOS.Apps.Canvas;

public partial class CanvasNativeViewport
{
    internal CanvasInkDraft InkDraft { get; }

    /// <summary>Transient pen feedback in the same document coordinates as the
    /// native frame. Only the Files owner's acknowledged revision is durable.</summary>
    internal sealed class CanvasInkDraft : Control
    {
        private sealed record DraftPath(StreamGeometry Geometry, Pen Pen, Point Start, bool Dot, int SampleCount);
        private sealed record Entry(CanvasStrokeWriteIntent Intent, DraftPath Path);
        private readonly CanvasNativeViewport _view;
        private readonly List<Entry> _entries = [];
        private readonly Stack<Entry> _redo = [];
        private DraftPath? _drawing;
        private int _points;

        internal CanvasInkDraft(CanvasNativeViewport view)
        {
            _view = view;
            IsHitTestVisible = false;
            ClipToBounds = true;
        }

        internal int Count => _entries.Count;
        internal bool CanRedo => _redo.Count > 0;
        internal bool Fits(int sampleCount) => Count < CanvasStructuredStrokeTransactionLimits.MaximumEntriesPerSet
            && sampleCount <= CanvasStructuredStrokeTransactionLimits.MaximumAggregateSampleAndSegmentEntries - _points;
        internal CanvasStrokeBatch Capture() => CanvasStrokeBatch.Capture(_entries.Select(entry => entry.Intent));

        internal void Preview(IReadOnlyList<RnotePointerSample> samples, CanvasRnoteInkStyle style)
        {
            if (samples.Count == 0) return;
            var geometry = new StreamGeometry();
            var start = new Point(samples[0].X, samples[0].Y);
            var dot = true;
            using (var path = geometry.Open())
            {
                path.BeginFigure(start, false);
                for (var i = 1; i < samples.Count; i++)
                {
                    var point = new Point(samples[i].X, samples[i].Y);
                    if (point != start) dot = false;
                    path.LineTo(point);
                }
                path.EndFigure(false);
            }
            var colour = Color.Parse(style.Color);
            var brush = new SolidColorBrush(colour, style.Opacity);
            var pen = new Pen(brush, style.BaseWidth * .5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            _drawing = new(geometry, pen, start, dot, samples.Count);
            InvalidateVisual();
        }

        internal void Stage(CanvasStrokeWriteIntent stroke)
        {
            if (_drawing is null || !Fits(_drawing.SampleCount) || !_view.HasCurrentFrame() ||
                _view._frameIdentity != (stroke.ArtifactId, stroke.ExpectedArtifactRevision))
                throw new InvalidOperationException("This drawing changed before the stroke was captured.");
            _entries.Add(new(stroke, _drawing));
            _points += _drawing.SampleCount;
            _redo.Clear();
            ClearPreview();
        }

        internal void ClearPreview() { _drawing = null; InvalidateVisual(); }

        internal bool TryHistory(bool undo)
        {
            if (undo && Count > 0)
            {
                var entry = _entries[^1];
                _entries.RemoveAt(Count - 1);
                _points -= entry.Path.SampleCount;
                _redo.Push(entry);
            }
            else if (!undo && _redo.TryPop(out var redo))
            {
                _entries.Add(redo);
                _points += redo.Path.SampleCount;
            }
            else return false;
            InvalidateVisual();
            return true;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (!_view.HasCurrentFrame() || _view._frame is not { } frame || _view._bitmap is not { } bitmap
                || Bounds.Width <= 0 || Bounds.Height <= 0) return;
            var fit = Math.Min(Bounds.Width / bitmap.PixelSize.Width, Bounds.Height / bitmap.PixelSize.Height);
            var w = fit * bitmap.PixelSize.Width;
            var h = fit * bitmap.PixelSize.Height;
            var sx = w / frame.Width * _view._zoom;
            var sy = h / frame.Height * _view._zoom;
            var left = (Bounds.Width - w) * .5 * _view._zoom + _view._pan.X;
            var top = (Bounds.Height - h) * .5 * _view._zoom + _view._pan.Y;
            using var clip = context.PushClip(new Rect(left, top, w * _view._zoom, h * _view._zoom));
            using var transform = context.PushTransform(new Matrix(sx, 0, 0, sy, left - frame.X * sx, top - frame.Y * sy));
            foreach (var entry in _entries) Paint(entry.Path);
            if (_drawing is { } current) Paint(current);

            void Paint(DraftPath path)
            {
                if (path.Dot) context.DrawEllipse(path.Pen.Brush, null, path.Start, path.Pen.Thickness / 2, path.Pen.Thickness / 2);
                else context.DrawGeometry(null, path.Pen, path.Geometry);
            }
        }
    }
}
