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
        internal sealed record DraftPath(StreamGeometry Geometry, Pen Pen, Point Start, bool Dot, int SampleCount);
        private sealed record Entry(CanvasStrokeWriteIntent Intent, DraftPath Path);
        private readonly CanvasNativeViewport _view;
        private readonly List<Entry> _entries = [];
        private readonly Stack<Entry> _redo = [];
        private DraftPath? _drawing;
        private IReadOnlyList<RnotePointerSample>? _pendingSamples;
        private CanvasRnoteInkStyle? _pendingStyle;
        private int _points;
        private int _generation, _painted;
        private bool _painting;
        private Avalonia.Media.Imaging.WriteableBitmap? _paint;
        private CanvasPaintFrame? _layer;

        internal CanvasInkDraft(CanvasNativeViewport view)
        {
            _view = view;
            IsHitTestVisible = false;
            ClipToBounds = true;
        }

        internal Action? StrokeAdded { get; set; }
        internal IReadOnlyList<CanvasStrokeWriteIntent> Pending => _entries.Select(entry => entry.Intent).ToArray();
        internal void DiscardRedo() => _redo.Clear();
        internal int Count => _entries.Count;
        internal IEnumerable<Rect> Extents => _entries.Select(entry =>
            (entry.Path.Dot ? new Rect(entry.Path.Start, default(Size)) : entry.Path.Geometry.Bounds)
                .Inflate(Math.Max(1, entry.Path.Pen.Thickness)));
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
            _drawing = CreatePreview(samples, style);
        }

        internal static DraftPath? CreatePreview(IReadOnlyList<RnotePointerSample> samples, CanvasRnoteInkStyle style)
        {
            if (samples.Count == 0) return null;
            var geometry = new StreamGeometry();
            var start = new Point(samples[0].X, samples[0].Y);
            var shape = CanvasShapeOutline.Supports(style.Kind);
            var dot = true;
            using (var path = geometry.Open())
            {
                if (shape)
                {
                    if (samples.Count != 2 || !CanvasShapeOutline.HasExtent(style.Kind, samples[0], samples[1])) return null;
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
            return new(geometry, pen, start, dot, samples.Count);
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
            QueuePaint();
            StrokeAdded?.Invoke();
        }

        // Prepare the whole clipboard selection before staging any of it.
        // The owner records a single undo step for its blocks and strokes.
        internal void StageGroup(IReadOnlyList<CanvasStrokeWriteIntent> strokes)
        {
            if (strokes.Count == 0) return;
            var entries = new List<Entry>();
            var points = _points;
            foreach (var stroke in strokes)
            {
                if (!_view.HasCurrentFrame() || _view._frameIdentity != (stroke.ArtifactId, stroke.ExpectedArtifactRevision) ||
                    Count + entries.Count >= CanvasStructuredStrokeTransactionLimits.MaximumEntriesPerSet ||
                    stroke.Samples.Count > CanvasStructuredStrokeTransactionLimits.MaximumAggregateSampleAndSegmentEntries - points)
                    throw new InvalidOperationException("The drawing changed or the selection is too large.");
                var path = CreatePreview(stroke.Samples, stroke.Style) ?? throw new InvalidDataException("This stroke cannot be displayed.");
                points += stroke.Samples.Count;
                entries.Add(new(stroke, path));
            }
            _entries.AddRange(entries);
            _points = points;
            _redo.Clear();
            InvalidateVisual();
            QueuePaint();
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
            if (_painted > Count) ReleasePaint();
            QueuePaint();
            InvalidateVisual();
            return true;
        }

        internal void ReleasePaint()
        {
            _paint?.Dispose();
            _paint = null;
            _layer = null;
            _painted = 0;
        }

        // One native task and one transparent image per viewport. Pointer
        // feedback remains immediate while the last complete draft is painted.
        private void QueuePaint()
        {
            _generation++;
            if (_painting || !_entries.Any(entry => entry.Intent.Style.TextureSeed.HasValue)) return;
            _painting = true;
            _ = ObservePaintAsync(_view._originalWork.RunOriginalAsync(PaintPendingAsync, _view._lifetime.Token));
        }

        private async Task ObservePaintAsync(Task paint)
        {
            try { await paint; }
            catch (OperationCanceledException) when (_view._disposed) { }
            catch (Exception)
            {
                // The viewport owner retains the exact failure for close and recovery.
                if (_view._disposed) return;
                _view._status.Text = "Pencil preview is unavailable. Your edits are still in this drawing.";
                _view._status.IsVisible = true;
            }
        }

        private async Task PaintPendingAsync(CancellationToken token)
        {
            try
            {
                while (Count > 0 && !_view._disposed && !token.IsCancellationRequested)
                {
                    var generation = _generation;
                    var frozen = Capture();
                    CanvasPaintFrame output;
                    try { output = await Task.Run(() => frozen.PaintDraft(2048, token), token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    if (_view._disposed || token.IsCancellationRequested || !_view.HasCurrentFrame()) return;
                    if (generation != _generation) continue;
                    var bitmap = CreateBitmap(output.Raster);
                    ReleasePaint();
                    _paint = bitmap;
                    _layer = output;
                    _painted = Count;
                    InvalidateVisual();
                    return;
                }
            }
            finally { _painting = false; }
        }

        private Color PaintedSample(Point point, Color backdrop)
        {
            if (_layer is not { } layer) return backdrop;
            var image = layer.Raster;
            var x = (int)Math.Floor((point.X - layer.X) / layer.Width * image.Width);
            var y = (int)Math.Floor((point.Y - layer.Y) / layer.Height * image.Height);
            if (x < 0 || y < 0 || x >= image.Width || y >= image.Height) return backdrop;
            var p = y * image.Stride + 4 * x;
            var data = image.PremultipliedBgra;
            var remaining = 1 - data[p + 3] / 255d;
            var alpha = data[p + 3] + remaining * backdrop.A;
            if (alpha <= 0) return backdrop;
            byte Mix(int channel, byte under) => (byte)Math.Clamp(Math.Round(
                (data[p + channel] * 255 + remaining * under * backdrop.A) / alpha), 0, 255);
            return Color.FromArgb((byte)Math.Round(alpha), Mix(2, backdrop.R), Mix(1, backdrop.G), Mix(0, backdrop.B));
        }

        // The displayed sample includes local unsaved ink, but never cursors,
        // selection handles, the temporary ruler, or application controls.
        internal Color CompositeAt(Point point, Color backdrop)
        {
            backdrop = PaintedSample(point, backdrop);
            foreach (var entry in _entries.Skip(_painted))
            {
                var path = entry.Path;
                if (path.Pen.Brush is not ISolidColorBrush brush ||
                    !(path.Dot ? DistanceBetween(point, path.Start) <= path.Pen.Thickness / 2
                        : path.Geometry.StrokeContains(path.Pen, point))) continue;
                var a = brush.Color.A / 255.0 * brush.Opacity;
                var b = (1 - a) * backdrop.A / 255.0;
                var result = a + b;
                if (result <= 0) continue;
                byte Mix(byte top, byte bottom) => (byte)Math.Round((top * a + bottom * b) / result);
                backdrop = Color.FromArgb((byte)Math.Round(result * 255), Mix(brush.Color.R, backdrop.R),
                    Mix(brush.Color.G, backdrop.G), Mix(brush.Color.B, backdrop.B));
            }
            return backdrop;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (!_view.TryProjection(out var projection, out var frame)) return;
            using var clip = context.PushClip(_view._document.ExpandsWithContent ? new Rect(Bounds.Size) : frame);
            using var transform = context.PushTransform(projection);
            BuildPreview();
            if (_paint is { } ink && _layer is { } layer)
                context.DrawImage(ink, new Rect(ink.Size), new Rect(layer.X, layer.Y, layer.Width, layer.Height));
            for (var i = _painted; i < Count; i++) Paint(context, _entries[i].Path);
            if (_drawing is { } current) Paint(context, current);
        }

        internal static void Paint(DrawingContext context, DraftPath path)
        {
            if (path.Dot) context.DrawEllipse(path.Pen.Brush, null, path.Start, path.Pen.Thickness / 2, path.Pen.Thickness / 2);
            else context.DrawGeometry(null, path.Pen, path.Geometry);
        }
    }
}
