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
        private IReadOnlyList<RnotePointerSample>? _pendingSamples;
        private CanvasRnoteInkStyle? _pendingStyle;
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
            // Input, frame drawing and Stage all run on the UI thread. Several
            // coalesced pointer events need at most one new preview per frame.
            _pendingSamples = samples;
            _pendingStyle = style;
            InvalidateVisual();
        }

        private void BuildPreview()
        {
            if (_pendingSamples is not { } samples || _pendingStyle is not { } style) return;
            _pendingSamples = null;
            _pendingStyle = null;
            _drawing = null;
            if (samples.Count == 0) return;
            var geometry = new StreamGeometry();
            var start = new Point(samples[0].X, samples[0].Y);
            var shape = CanvasShapeOutline.Supports(style.Kind);
            var dot = true;
            using (var path = geometry.Open())
            {
                if (shape)
                {
                    if (samples.Count != 2 || !CanvasShapeOutline.HasExtent(style.Kind, samples[0], samples[1])) return;
                    var outline = CanvasShapeOutline.Draft(style, samples[0], samples[1]);
                    path.BeginFigure(new Point(outline.Start.X, outline.Start.Y), false);
                    foreach (var edge in outline.Segments)
                    {
                        var end = new Point(edge.End.X, edge.End.Y);
                        if (edge.Control1 is { } one && edge.Control2 is { } two)
                            path.CubicBezierTo(new Point(one.X, one.Y), new Point(two.X, two.Y), end);
                        else path.LineTo(end);
                    }
                    dot = false;
                }
                else
                {
                    path.BeginFigure(start, false);
                    for (var i = 1; i < samples.Count; i++)
                    {
                        var point = new Point(samples[i].X, samples[i].Y);
                        if (point != start) dot = false;
                        path.LineTo(point);
                    }
                }
                path.EndFigure(false);
            }
            var brush = new SolidColorBrush(Color.Parse(style.Color), style.Opacity);
            var pen = new Pen(brush, style.BaseWidth * (shape ? 1 : .5), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            _drawing = new(geometry, pen, start, dot, samples.Count);
        }

        internal void Stage(CanvasStrokeWriteIntent stroke)
        {
            BuildPreview();
            if (_drawing is null || !Fits(_drawing.SampleCount) || !_view.HasCurrentFrame() ||
                _view._frameIdentity != (stroke.ArtifactId, stroke.ExpectedArtifactRevision))
                throw new InvalidOperationException("This drawing changed before the stroke was captured.");
            _entries.Add(new(stroke, _drawing));
            _points += _drawing.SampleCount;
            _redo.Clear();
            ClearPreview();
        }

        internal void ClearPreview()
        {
            _pendingSamples = null;
            _pendingStyle = null;
            _drawing = null;
            InvalidateVisual();
        }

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
            BuildPreview();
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
