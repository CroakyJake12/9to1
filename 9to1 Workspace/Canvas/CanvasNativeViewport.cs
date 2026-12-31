using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Canvas;
using CakeOS.Cui.Runtime;
using System.Runtime.InteropServices;

namespace HavenOS.Apps.Canvas;

/// <summary>A retained native viewport over the owning structured Canvas document.
/// The route owns the document lifetime; this control owns only its operation raster.</summary>
public partial class CanvasNativeViewport : UserControl, IDisposable
{
    private readonly CanvasRnoteDocument _document;
    private readonly ICuiSceneReadiness _readiness;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    // The fitted Image is arranged inside a letterbox. Transform the full
    // viewport so the image and every drawing layer share the same origin.
    private readonly Grid _camera = new() { RenderTransformOrigin = RelativePoint.TopLeft };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly SelectionFeedbackControl _selectionFeedback;
    private readonly IDisposable _selectionBrushBinding;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CanvasOriginalWorkOwner _originalWork = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WriteableBitmap? _bitmap;
    private CanvasPaintFrame? _frame;
    private CanvasRasterFrame? _raster;
    internal DrawingAids Aids { get; }
    private (Guid ArtifactId, Guid RevisionId)? _frameIdentity;
    private bool _disposed;
    private Rect? _fitContent;
    private double _zoom = 1;
    private Vector _pan;
    private IPointer? _panPointer;
    private Point _panStart;
    private bool _panWithPrimaryButton, _temporaryPan;
    public bool PanWithPrimaryButton
    {
        get => _panWithPrimaryButton;
        set { Dispatcher.UIThread.VerifyAccess(); if (_panWithPrimaryButton == value) return; ReleasePan(); _panWithPrimaryButton = value; }
    }
    public event EventHandler? ViewChanged;
    public double ViewZoom => _zoom;
    public Vector ViewPan => _pan;

    public CanvasNativeViewport(CanvasRnoteDocument document, ICuiSceneReadiness readiness)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _selectionFeedback = new SelectionFeedbackControl(this) { IsHitTestVisible = false, ClipToBounds = true };
        _selectionBrushBinding = _selectionFeedback.Bind(SelectionFeedbackControl.OutlineBrushProperty,
            _selectionFeedback.GetResourceObservable("CuiAccentBrush"));
        ClipToBounds = true;
        Focusable = true;
        KeyDown += (_, args) =>
        {
            if (args.Key != Key.Space || args.KeyModifiers != KeyModifiers.None || _panPointer is not null) return;
            // A space belongs to the focused field, including inside an editable table.
            if (args.Source is TextBox || args.Source is Control control && control.FindAncestorOfType<TextBox>() is not null) return;
            _temporaryPan = true;
            args.Handled = true;
        };
        KeyUp += (_, args) => { if (args.Key == Key.Space) _temporaryPan = false; };
        LostFocus += (_, _) => _temporaryPan = false;
        _camera.Children.Add(_image);
        InkDraft = new CanvasInkDraft(this);
        Blocks = new WorkLayer(this);
        Aids = new DrawingAids(this);
        Content = new Grid
        {
            Background = Brushes.Transparent,
            Children = { _camera, InkDraft, Blocks, Aids, _status, _selectionFeedback }
        };
        PointerWheelChanged += Wheel;
        PointerPressed += BeginPan;
        PointerMoved += ContinuePan;
        PointerReleased += EndPan;
        PointerCaptureLost += LostPan;
        DetachedFromVisualTree += (_, _) => ReleasePan();
    }

    public Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
        => _originalWork.RunOriginalAsync(RefreshOriginalAsync, cancellationToken);
    private async Task<bool> RefreshOriginalAsync(CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        await _gate.WaitAsync(operation.Token);
        try
        {
            var before = await _originalWork.ObserveOriginalAsync(_readiness.CheckAsync(operation.Token).AsTask());
            if (before.State != CuiSceneAvailabilityState.Ready) { Clear(before.Message); return false; }
            var snapshot = _document.Identity;
            var edge = _document.CompatibilityReport.SourceFormat is "pdf" or "png" or "jpg" or "jpeg" or "svg" or "rnote" or "xopp"
                ? 4096 : 2048;
            var output = await _originalWork.ObserveOriginalAsync(Task.Run(() => _document.Paint(edge), operation.Token));
            operation.Token.ThrowIfCancellationRequested();
            var after = await _originalWork.ObserveOriginalAsync(_readiness.CheckAsync(operation.Token).AsTask());
            operation.Token.ThrowIfCancellationRequested();
            if (after.State != CuiSceneAvailabilityState.Ready) { Clear(after.Message); return false; }
            // Read identity after the awaited readiness check; it can yield to a newer edit.
            if (_document.Identity != snapshot)
            {
                Clear("Canvas changed while rendering. Refresh the current document.");
                return false;
            }
            var raster = output.Raster;
            var bitmap = CreateBitmap(raster);
            try
            {
                if (_document.Identity != snapshot)
                {
                    bitmap.Dispose();
                    Clear("Canvas changed while rendering. Refresh the current document.");
                    return false;
                }
                var old = _bitmap;
                _bitmap = bitmap;
                _frame = output;
                _raster = raster;
                _frameIdentity = snapshot;
                _image.Source = bitmap;
                CaptureFitContent();
                UpdateCamera();
                Blocks.IsVisible = true;
                Blocks.InvalidateArrange();
                _status.IsVisible = false;
                old?.Dispose();
                _selectionFeedback.Reproject();
                InkDraft?.InvalidateVisual();
                Aids.InvalidateVisual();
                return true;
            }
            catch { bitmap.Dispose(); throw; }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException or InvalidOperationException)
        {
            Clear(error.Message);
            return false;
        }
        finally { _gate.Release(); }
    }

    private static WriteableBitmap CreateBitmap(CanvasRasterFrame raster)
    {
        var bitmap = new WriteableBitmap(new(raster.Width, raster.Height), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using (var buffer = bitmap.Lock())
                for (var row = 0; row < raster.Height; row++)
                    Marshal.Copy(raster.PremultipliedBgra, row * raster.Stride,
                        IntPtr.Add(buffer.Address, row * buffer.RowBytes), raster.Width * 4);
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    public Point? ToDocumentPoint(Point viewportPosition)
    {
        if (!HasCurrentFrame() || Bounds.Width <= 0 || Bounds.Height <= 0) return null;
        if (!double.IsFinite(viewportPosition.X) || !double.IsFinite(viewportPosition.Y) ||
            viewportPosition.X < 0 || viewportPosition.Y < 0 || viewportPosition.X > Bounds.Width || viewportPosition.Y > Bounds.Height) return null;
        if (!TryProjection(out var projection, out var clip) ||
            !_document.ExpandsWithContent && !clip.Contains(viewportPosition) ||
            !projection.TryInvert(out var inverse)) return null;
        var point = viewportPosition.Transform(inverse);
        if (_document.ExpandsWithContent && (Math.Abs(point.X) > 100000 || Math.Abs(point.Y) > 100000)) return null;
        return point;
    }

    /// <summary>Changes only this native view, never the donor document or durable Files revision.</summary>
    public bool ZoomAt(double factor, Point anchor)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _bitmap is null || !double.IsFinite(factor) || factor <= 0 ||
            !double.IsFinite(anchor.X) || !double.IsFinite(anchor.Y)) return false;
        var zoom = Math.Clamp(_zoom * factor, 0.25, 8);
        var ratio = zoom / _zoom;
        var pan = new Vector(anchor.X - (anchor.X - _pan.X) * ratio,
            anchor.Y - (anchor.Y - _pan.Y) * ratio);
        if (!ValidPan(pan)) return false;
        _zoom = zoom; _pan = pan; ApplyView(); return true;
    }

    public bool PanBy(Vector delta)
    {
        Dispatcher.UIThread.VerifyAccess();
        var pan = _pan + delta;
        if (_disposed || _bitmap is null || !ValidPan(pan)) return false;
        _pan = pan; ApplyView(); return true;
    }

    // Restore only a local presentation transform onto a freshly authorised frame.
    internal bool RestoreView(double zoom, Vector pan)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!HasCurrentFrame() || !double.IsFinite(zoom) || zoom is < 0.25 or > 8 || !ValidPan(pan)) return false;
        _zoom = zoom; _pan = pan; ApplyView(); return true;
    }

    public void ResetView()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed) return;
        CaptureFitContent();
        _zoom = 1; _pan = default; ApplyView();
    }

    /// <summary>Transient accelerated-surface feedback from the authoritative donor path.
    /// No guessed paint bounds, artifact mutation or resource authority is supplied here.</summary>
    public bool SetSelectionFeedback(CanvasSelectionPath? path, double deltaX = 0, double deltaY = 0, bool visible = true)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed) return false;
        if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY)) throw new ArgumentException("Selection offsets must be finite.");
        if (path is not null && (path.ArtifactId == Guid.Empty || path.RevisionId == Guid.Empty || path.StrokeId == Guid.Empty ||
            path.Geometry is null || path.Geometry.Segments is null)) throw new ArgumentException("Selection feedback requires its exact retained path identity.");
        return _selectionFeedback.Set(path, new(deltaX, deltaY), visible);
    }

    // Read-only geometry observation used by focused native projection checks. These are
    // contour bounds, not claimed bounds of a pressure-varying painted stroke.
    internal bool TryGetSelectionFeedbackBounds(out Rect original, out Rect preview)
        => _selectionFeedback.TryGetBounds(out original, out preview);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && _selectionFeedback is not null)
        {
            UpdateCamera();
            _selectionFeedback.Reproject();
            InkDraft?.InvalidateVisual();
            Aids.InvalidateVisual();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool HasCurrentFrame()
        => !_disposed && _bitmap is not null && _frame is not null &&
           _frameIdentity is { } identity && _document.Identity == identity;
    private static bool ValidPan(Vector pan) => double.IsFinite(pan.X) && double.IsFinite(pan.Y) &&
        Math.Abs(pan.X) <= 1_000_000 && Math.Abs(pan.Y) <= 1_000_000;
    // Freeze the framing until Fit or a newly opened revision. A drag, pen
    // gesture or keystroke must never move the viewport under the pointer.
    private void CaptureFitContent()
    {
        _fitContent = null;
        if (!_document.ExpandsWithContent || _frame is not { } frame) return;
        var extent = new Rect(frame.X, frame.Y, frame.Width, frame.Height);
        foreach (var block in Blocks.Extents)
            extent = extent.Union(block);
        foreach (var gesture in InkDraft.Extents)
            extent = extent.Union(gesture);
        _fitContent = extent;
    }

    private Matrix Camera()
    {
        var scale = 1d;
        var offset = default(Vector);
        if (_fitContent is { } content && _frame is { } frame && _bitmap is { } bitmap &&
            Bounds.Width > 0 && Bounds.Height > 0)
        {
            var fit = Math.Min(Bounds.Width / bitmap.PixelSize.Width, Bounds.Height / bitmap.PixelSize.Height);
            var dx = bitmap.PixelSize.Width * fit / frame.Width;
            var dy = bitmap.PixelSize.Height * fit / frame.Height;
            scale = Math.Min(1, Math.Min(Bounds.Width / (content.Width * dx), Bounds.Height / (content.Height * dy)));
            var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
            var shift = new Vector((content.Center.X - frame.X - frame.Width / 2) * dx,
                (content.Center.Y - frame.Y - frame.Height / 2) * dy);
            offset = centre - (centre + shift) * scale;
        }
        var translation = _pan + offset * _zoom;
        return new Matrix(_zoom * scale, 0, 0, _zoom * scale, translation.X, translation.Y);
    }

    private void UpdateCamera() => _camera.RenderTransform = new MatrixTransform(Camera());

    private void ApplyView()
    {
        UpdateCamera();
        _selectionFeedback.Reproject();
        InkDraft?.InvalidateVisual();
        Aids.InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }
    private void Wheel(object? sender, PointerWheelEventArgs args)
    {
        if (args.Delta.Y != 0 && ZoomAt(Math.Pow(1.2, Math.Clamp(args.Delta.Y, -8, 8)), args.GetPosition(this))) args.Handled = true;
    }
    private void BeginPan(object? sender, PointerPressedEventArgs args)
    {
        if (_disposed || _bitmap is null || _panPointer is not null) return;
        var point = args.GetCurrentPoint(this);
        if (point.Properties.IsLeftButtonPressed) Focus();
        if (!((PanWithPrimaryButton || _temporaryPan) && point.Properties.IsLeftButtonPressed) &&
            !(args.Pointer.Type == PointerType.Mouse && point.Properties.IsMiddleButtonPressed)) return;
        _panPointer = args.Pointer; _panStart = point.Position;
        args.Pointer.Capture(this); args.PreventGestureRecognition(); args.Handled = true;
    }
    private void ContinuePan(object? sender, PointerEventArgs args)
    {
        if (_panPointer != args.Pointer) return;
        var position = args.GetPosition(this);
        PanBy(position - _panStart); _panStart = position; args.Handled = true;
    }
    private void EndPan(object? sender, PointerReleasedEventArgs args)
    { if (_panPointer == args.Pointer) { ReleasePan(); args.Handled = true; } }
    private void LostPan(object? sender, PointerCaptureLostEventArgs args) => _panPointer = null;
    private void ReleasePan()
    { var pointer = _panPointer; _panPointer = null; pointer?.Capture(null); }

    private void Clear(string message)
    {
        ReleasePan();
        _selectionFeedback.Clear();
        InkDraft.InvalidateVisual();
        Blocks.IsVisible = false;
        _image.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        _frame = null;
        _fitContent = null;
        _raster = null;
        Aids.Clear();
        _frameIdentity = null;
        _status.Text = message;
        _status.IsVisible = true;
    }

    public Task CloseAndDrainAsync()
    {
        if (!Dispatcher.UIThread.CheckAccess()) return Dispatcher.UIThread.InvokeAsync(CloseAndDrainAsync);
        _disposed = true;
        return _originalWork.CloseAndDrainAsync(() =>
        {
            var errors = new List<Exception>();
            try { _lifetime.Cancel(); } catch (Exception error) { errors.Add(error); }
            try { Clear("Canvas viewport closed."); } catch (Exception error) { errors.Add(error); }
            try { Blocks.Release(); } catch (Exception error) { errors.Add(error); }
            try { InkDraft.ReleasePaint(); } catch (Exception error) { errors.Add(error); }
            try { Aids.Dispose(); } catch (Exception error) { errors.Add(error); }
            try { _selectionBrushBinding.Dispose(); } catch (Exception error) { errors.Add(error); }
            try { _lifetime.Dispose(); } catch (Exception error) { errors.Add(error); }
            if (errors.Count != 0) throw new AggregateException("Canvas viewport native cleanup failed.", errors);
            return Task.CompletedTask;
        });
    }
    public void Dispose() { _ = CloseAndDrainAsync(); }

    /// <summary>Intrinsic drawing feedback inside the CUI-owned CanvasSpatialSurface. All
    /// curves come from retained donor data; the brush is a live CUI semantic resource.</summary>
    private sealed class SelectionFeedbackControl(CanvasNativeViewport owner) : Control
    {
        internal static readonly StyledProperty<IBrush?> OutlineBrushProperty =
            AvaloniaProperty.Register<SelectionFeedbackControl, IBrush?>(nameof(OutlineBrush));
        public IBrush? OutlineBrush { get => GetValue(OutlineBrushProperty); set => SetValue(OutlineBrushProperty, value); }
        private CanvasSelectionPath? _path;
        private StreamGeometry? _projected;
        private Vector _documentDelta, _pixelDelta;
        private bool _visible;

        internal bool Set(CanvasSelectionPath? path, Vector delta, bool visible)
        {
            var changed = !ReferenceEquals(_path, path);
            _path = path; _documentDelta = delta; _visible = visible;
            if (changed || _projected is null) Reproject(); else { UpdateDelta(); InvalidateVisual(); }
            return Ready() && OutlineBrush is not null;
        }
        internal void Clear() { _path = null; _projected = null; _visible = false; _pixelDelta = default; InvalidateVisual(); }
        private bool Current() => owner.HasCurrentFrame() && _path is not null &&
            owner._frameIdentity == (_path.ArtifactId, _path.RevisionId);
        private bool Ready() => _visible && _projected is not null && Current();
        internal void Reproject()
        {
            _projected = null;
            if (!Current()) { InvalidateVisual(); return; }
            try
            {
                var geometry = new StreamGeometry();
                using (var drawing = geometry.Open())
                {
                    var path = _path!.Geometry;
                    if (path.SchemaVersion != 1 || path.Segments.Count == 0 || path.Segments.Count > CanvasStructuredStrokeTransactionLimits.MaximumSegmentsPerPath)
                        throw new InvalidDataException("Unsupported selection contour geometry.");
                    drawing.BeginFigure(Map(path.Start.X, path.Start.Y), false);
                    foreach (var segment in path.Segments)
                    {
                        var end = Map(segment.End.X, segment.End.Y);
                        switch (segment.Kind)
                        {
                            case CanvasStrokePathSegmentKind.Line: drawing.LineTo(end); break;
                            case CanvasStrokePathSegmentKind.Quadratic when segment.Control1 is { } one:
                                drawing.QuadraticBezierTo(Map(one.X, one.Y), end); break;
                            case CanvasStrokePathSegmentKind.Cubic when segment.Control1 is { } first && segment.Control2 is { } second:
                                drawing.CubicBezierTo(Map(first.X, first.Y), Map(second.X, second.Y), end); break;
                            default: throw new InvalidDataException("Selection contour control points are invalid.");
                        }
                    }
                    drawing.EndFigure(false);
                }
                _projected = geometry; UpdateDelta();
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException)
            { _projected = null; }
            InvalidateVisual();
        }
        private Point Map(double x, double y)
        {
            if (!owner.TryProjection(out var projection, out _))
                throw new InvalidDataException("The drawing no longer has a visible frame.");
            var result = new Point(x, y).Transform(projection);
            if (!double.IsFinite(result.X) || !double.IsFinite(result.Y)) throw new InvalidDataException("Selection projection is not finite.");
            return result;
        }
        private void UpdateDelta()
        {
            if (!Current()) { _pixelDelta = default; return; }
            if (!owner.TryProjection(out var projection, out _)) { _projected = null; return; }
            _pixelDelta = new(_documentDelta.X * projection.M11, _documentDelta.Y * projection.M22);
            if (!double.IsFinite(_pixelDelta.X) || !double.IsFinite(_pixelDelta.Y)) _projected = null;
        }
        internal bool TryGetBounds(out Rect original, out Rect preview)
        {
            original = preview = default;
            if (!Ready()) return false;
            original = _projected!.Bounds;
            preview = new Rect(original.X + _pixelDelta.X, original.Y + _pixelDelta.Y, original.Width, original.Height);
            return true;
        }
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        { base.OnPropertyChanged(change); if (change.Property == OutlineBrushProperty) InvalidateVisual(); }
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (!Ready() || OutlineBrush is not { } brush) return;
            // Painting only prepared geometry avoids parsing/native work on every frame.
            if (_pixelDelta.X == 0 && _pixelDelta.Y == 0) context.DrawGeometry(null, new Pen(brush, 2), _projected!);
            else
            {
                using (context.PushOpacity(.45)) context.DrawGeometry(null, new Pen(brush, 2), _projected!);
                using (context.PushTransform(new Matrix(1, 0, 0, 1, _pixelDelta.X, _pixelDelta.Y)))
                    context.DrawGeometry(null, new Pen(brush, 2.5), _projected!);
            }
        }
    }

}
