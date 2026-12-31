using System.Buffers;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace HavenOS.Apps.Browse;

/// <summary>Raw pointer gesture forwarded from the engine surface to CDP. The X/Y
/// coordinates and wheel deltas are already scaled to the render viewport.</summary>
public sealed record ChromiumMouseArgs(string Type, double X, double Y, string? Button, int Buttons, int ClickCount, double DeltaX = 0, double DeltaY = 0, int Modifiers = 0);

/// <summary>Host drag/drop gesture in viewport coordinates. <see cref="Type"/> is one of
/// dragEnter/dragOver/drop/dragCancel and the payload is already bounded and validated.</summary>
public sealed record ChromiumHostDragArgs(string Type, double X, double Y, IReadOnlyList<string> Files, string? Text, int DragOperationsMask, int Modifiers = 0);

/// <summary>Host context-menu action for the focused Chromium page.</summary>
public enum ChromiumContextAction
{
    Copy,
    Cut,
    Paste,
    SelectAll
}

/// <summary>Raw key gesture forwarded from the engine surface to CDP. The text
/// carries the genuine platform symbol (layout/shift-aware) for printable keys and
/// is null for control/navigation keys; modifiers is the CDP bitmask.</summary>
public sealed record ChromiumKeyArgs(string Type, string Key, string Code, bool AutoRepeat, int VirtualKeyCode, string? Text = null, int Modifiers = 0);

/// <summary>Raw text input forwarded from the engine surface to CDP.</summary>
public sealed record ChromiumTextArgs(string Text);

/// <summary>A low-level Chromium engine view contract used by the Browse tab. The
/// production implementation is an approved-Avalonia control; tests may supply a
/// lightweight fake so engine logic runs without a UI host.</summary>
public interface IChromiumEngineView
{
    Control View { get; }
    /// <summary>Presents an encoded frame: an engine frame or a one-off still.</summary>
    void PresentFrame(byte[] encoded);
}

// Payload-free receipt of an actual Chromium frame publication. Gecko uses the
// same surface but does not supply this Chromium session/presentation metadata.
internal sealed record ChromiumFrameScope(string Target, string Session, long Document, long Presentation, ChromiumViewport Viewport);
internal sealed record ChromiumFrameStamp(ChromiumFrameScope Scope, long Arrival, long? InteractiveVersion = null,
    long? InputBaseline = null);
internal sealed record ChromiumFramePublication(ChromiumFrameStamp Stamp, long Count);

/// <summary>UI-thread state: input uses only the viewport of the displayed, decoded frame.</summary>
internal sealed class ChromiumViewportFrameState
{
    internal ChromiumViewport Requested { get; private set; } = ChromiumViewport.Default;
    internal ChromiumViewport Acknowledged { get; private set; } = ChromiumViewport.Default;
    internal ChromiumViewport Displayed { get; private set; } = ChromiumViewport.Default;
    internal bool CanAcceptInput { get; private set; }
    internal void Request(ChromiumViewport value) { Requested = value; CanAcceptInput = false; }
    internal void Acknowledge(ChromiumViewport value) { Acknowledged = value; CanAcceptInput = false; }
    internal void Publish(ChromiumViewport? value)
    {
        CanAcceptInput = value is not null && value == Requested && value == Acknowledged;
        if (CanAcceptInput) Displayed = value!;
    }
}


/// <summary>
/// The low-level interactive Chromium engine surface: an approved-Avalonia control
/// that displays Page.startScreencast frames and routes genuine pointer/key/
/// text input back to the renderer through CDP. Frames are coalesced to the latest
/// one with a single bounded UI post, superseded bitmaps are disposed, pointer
/// coordinates are scaled from the control to the render viewport, and the control
/// is focusable so keyboard input reaches the page. It is rendering/process/input
/// infrastructure only — CUI owns every surrounding browser control.
/// </summary>
public sealed class ChromiumEngineSurface : Control, IChromiumEngineView
{
    // The single logical render viewport shared by the CSS viewport emulation, the
    // screencast capture constraint, and this surface's pointer/key coordinate
    // mapping. They must all agree so the displayed bitmap and the input space are
    // consistent (Browser15).
    internal const int RenderWidth = 1280;
    internal const int RenderHeight = 800;

    private ChromiumViewport _requestedViewport = ChromiumViewport.Default;
    private readonly ChromiumViewportFrameState _frameViewport = new();
    private readonly HashSet<string> _pressedMouseButtons = new(StringComparer.Ordinal);
    private int _clickCount = 1;
    private ContextMenu? _contextMenu;
    private Point _menuPosition;
    private bool _hostDragActive;
    private object? _hostDragTransfer;
    private ChromiumHostDragPayload? _hostDragPayload;
    private double _hostDragX, _hostDragY;
    private int _hostDragModifiers;
    private TopLevel? _topLevel;
    private readonly bool _forceSystemDpi;
    internal ChromiumViewport RequestedViewport => Volatile.Read(ref _requestedViewport);
    internal event EventHandler<ChromiumViewport>? ViewportChanged;
    internal void ApplyViewport(ChromiumViewport value)
    {
        Dispatcher.UIThread.VerifyAccess();
        ClearRegion();
        _canCrop = false;
        _frameViewport.Acknowledge(value);
        InvalidateVisual();
    }
    /// <summary>Resolve the owning top level lazily. It can be unavailable at the moment of attach -
    /// the surface is often attached inside a template before its root window is established - and in
    /// that case the old code fell through to a render scale of 1 forever: ScalingChanged is only
    /// subscribed once a top level exists, and if the user never changes scaling nothing ever corrected
    /// it. Measured owner symptom on 29 October: the web surface "not scaling properly to the correct
    /// resolution" - a 1x page composited into a scaled window reads as soft, wrongly sized text.</summary>
    private void EnsureTopLevel()
    {
        if (_topLevel is not null) return;
        var actual = TopLevel.GetTopLevel(this);
        if (actual is null) return;
        _topLevel = actual;
        actual.ScalingChanged += OnScalingChanged;
        EmitDiagnostic("surface top level resolved scaling=" + actual.RenderScaling);
        UpdateViewport();
    }

    private void UpdateViewport()
    {
        EnsureTopLevel();
        if (!_attached || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var next = ChromiumViewport.From(Bounds.Size, _forceSystemDpi ? _topLevel?.RenderScaling ?? 1 : 1);
        if (_topLevel?.Screens?.ScreenFromVisual(this) is { } screen && screen.Scaling > 0 && double.IsFinite(screen.Scaling))
        {
            next = next with
            {
                ScreenWidth = Math.Max(next.Width, (int)Math.Round(screen.Bounds.Width / screen.Scaling)),
                ScreenHeight = Math.Max(next.Height, (int)Math.Round(screen.Bounds.Height / screen.Scaling))
            };
        }
        if (next == _requestedViewport) return;
        Volatile.Write(ref _requestedViewport, next);
        ClearRegion();
        _canCrop = false;
        _frameViewport.Request(next);
        ViewportChanged?.Invoke(this, next);
    }
    private void OnScalingChanged(object? sender, EventArgs args) => UpdateViewport();
    private void OnLayoutRetryTopLevel(object? sender, EventArgs args)
    {
        if (_topLevel is not null) { LayoutUpdated -= OnLayoutRetryTopLevel; return; }
        EnsureTopLevel();
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) UpdateViewport();
    }

    private readonly object _gate = new();
    private readonly HashSet<Key> _pressedKeys = new();
    private IImage? _current;
    // A BiDi input region is actual renderer output. It is usable only over
    // a complete frame for the same document and viewport. The next complete
    // image retires it even if the rest of the page did not change.
    private readonly InputRegion _region = new();
    private volatile bool _canCrop;

    // Keep this a non-input visual. A small native repaint must not force
    // Avalonia to redraw and upload the entire 4K image underneath it.
    private sealed class InputRegion : Visual
    {
        private Bitmap? _image;
        public void Replace(Bitmap? image, Rect bounds)
        {
            if (_image == null && image == null) return;
            var previous = _image;
            _image = image;
            Bounds = bounds;
            InvalidateVisual();
            previous?.Dispose();
        }
        public override void Render(DrawingContext context)
        {
            if (_image != null)
                context.DrawImage(_image, new Rect(_image.Size), new Rect(Bounds.Size));
        }
    }
    private sealed record PendingFrame(byte[] Encoded, ChromiumViewport? Viewport, long Epoch, Rect? Region, bool CheckDamage, ChromiumFrameStamp? Stamp);
    private PendingFrame? _latestFrame;
    private long _chromiumPresentation;
    private long _chromiumInteractiveVersion;
    private long _chromiumPublications, _chromiumFallbackRejected;
    private ChromiumFramePublication? _chromiumPublication;
    internal bool PublicationAttached => _attached;
    internal ChromiumFramePublication? LatestChromiumPublication => Volatile.Read(ref _chromiumPublication);
    internal long ChromiumPublicationCount => Interlocked.Read(ref _chromiumPublications);
    internal long ChromiumFallbackRejected => Interlocked.Read(ref _chromiumFallbackRejected);
    internal void ObserveChromiumPresentation(long generation) => Volatile.Write(ref _chromiumPresentation, generation);
    internal void ObserveChromiumInteractiveVersion(long version) => Volatile.Write(ref _chromiumInteractiveVersion, version);

    private bool CanPublishChromiumFallback(ChromiumFrameStamp? stamp)
    {
        if (stamp is not { InteractiveVersion: { } version }) return true;
        if (stamp.Scope.Presentation != Volatile.Read(ref _chromiumPresentation) ||
            version != Volatile.Read(ref _chromiumInteractiveVersion)) return false;
        // A normal current frame may finish decoding while the earlier one-shot
        // image is in flight. Never replace that legitimate fresh publication.
        var published = LatestChromiumPublication;
        return stamp.InputBaseline is { } baseline &&
            (published is null || published.Stamp.Scope != stamp.Scope || published.Stamp.Arrival <= baseline);
    }

    private void RecordChromiumPublication(PendingFrame frame)
    {
        if (frame.Stamp is { } stamp)
            Volatile.Write(ref _chromiumPublication, new ChromiumFramePublication(stamp, Interlocked.Increment(ref _chromiumPublications)));
    }
    private Task? _decoder;
    private long _frameEpoch;
    private bool _decoderClosed;
    private int _framesReceived, _framesDecoded;
    private volatile bool _attached;
    private bool _reportedReceived, _reportedDecoded, _reportedAttached, _reportedDetached;
    private bool _reportedEmptyRender, _reportedImageRender;
    private ChromiumViewport? _lastMeasured;
    private int _measurements;

    /// <summary>Optional per-instance diagnostic sink (default: guarded Console.Error).
    /// Emits bounded, payload-free surface lifecycle facts (frame counts/sizes, decode,
    /// render/attach state) so a white-viewport stall can be pinpointed without leaking
    /// image content.</summary>
    internal Action<string>? DiagnosticSink;

    private void EmitDiagnostic(string line)
    {
        try { if (DiagnosticSink is not null) DiagnosticSink(line); else Console.Error.WriteLine(line); }
        catch { /* diagnostics are best-effort and never fatal */ }
    }

    public ChromiumEngineSurface() : this(true) { }

    internal ChromiumEngineSurface(bool forceSystemDpi)
    {
        _forceSystemDpi = forceSystemDpi;
        VisualChildren.Add(_region);
        LostFocus += (_, _) => Interlocked.Increment(ref _focusEpoch);
        Focusable = true;
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, OnHostDragOver);
        DragDrop.AddDragOverHandler(this, OnHostDragOver);
        DragDrop.AddDragLeaveHandler(this, OnHostDragLeave);
        DragDrop.AddDropHandler(this, OnHostDrop);
    }

    public Control View => this;

    /// <summary>Raised for every accepted frame (full frames, never individual update regions).</summary>
    public event Action<byte[]>? FramePresented;

    /// <summary>Raised for host-side drag/drop gestures (external files or text).</summary>
    public event EventHandler<ChromiumHostDragArgs>? HostDragGesture;

    /// <summary>Raised when the host context menu invokes Copy/Cut/Paste/Select All.</summary>
    public event EventHandler<ChromiumContextAction>? ContextAction;

    /// <summary>Raised for pointer pressed/moved/released/wheel gestures.</summary>
    public event EventHandler<ChromiumMouseArgs>? MouseGesture;

    /// <summary>Raised for keyboard down/up gestures.</summary>
    public event EventHandler<ChromiumKeyArgs>? KeyGesture;

    /// <summary>Raised for composed text input.</summary>
    public event EventHandler<ChromiumTextArgs>? TextGesture;

    /// <summary>Feeds the next encoded frame to the surface. Only the
    /// latest frame is ever published; a single bounded UI drain coalesces the
    /// queue so notifications never accumulate unboundedly.</summary>
    public void PresentFrame(byte[] encoded) => PresentFrame(encoded, null);

    internal void PresentFrame(byte[] encoded, ChromiumViewport? viewport, Rect? region = null, bool checkDamage = false,
        ChromiumFrameStamp? stamp = null)
    {
        if (encoded is null || encoded.Length == 0) return;
        if (!CanPublishChromiumFallback(stamp)) { Interlocked.Increment(ref _chromiumFallbackRejected); return; }
        if (region == null) FramePresented?.Invoke(encoded);
        var received = Interlocked.Increment(ref _framesReceived);
        if (!_reportedReceived)
        {
            _reportedReceived = true;
            EmitDiagnostic($"surface received bytes={encoded.Length} frames={received} attached={_attached}");
        }
        lock (_gate)
        {
            if (_decoderClosed) return;
            if (region != null && _latestFrame is { Region: null }) return;
            _latestFrame = new(encoded, viewport, _frameEpoch, region, checkDamage, stamp);
            if (_attached) _decoder ??= Task.Run(DecodeFramesAsync);
        }
    }

    // A restored renderer may have different pixels even at the same size.
    // Do not let a stale frame take input for the new document.
    internal void InvalidateDocument()
    {
        lock (_gate) { _latestFrame = null; _frameEpoch++; }
        Dispatcher.UIThread.Post(() =>
        {
            CancelHostDrag();
            _contextMenu?.Close();
            IImage? old;
            lock (_gate) { old = _current; _current = null; }
            (old as IDisposable)?.Dispose();
            ClearRegion();
            _canCrop = false;
            _frameViewport.Publish(null);
            InvalidateVisual();
        }, DispatcherPriority.Send);
    }

    // One decoding worker and at most one queued input per visible tab. Await the
    // UI handoff before decoding another frame so a busy layout cannot grow a
    // backlog of decoded 4K bitmaps. Epochs invalidate work across detach/navigation.
    private async Task DecodeFramesAsync()
    {
        while (true)
        {
            PendingFrame frame;
            lock (_gate)
            {
                if (!_attached || _decoderClosed || _latestFrame is null)
                {
                    _decoder = null;
                    return;
                }
                frame = _latestFrame;
                _latestFrame = null;
            }
            Bitmap? decoded = null;
            try
            {
                using var stream = new MemoryStream(frame.Encoded, writable: false);
                decoded = new Bitmap(stream);
                if (frame.CheckDamage && CropChange(frame, decoded, out var regionBounds) is { } crop)
                {
                    decoded.Dispose();
                    decoded = crop;
                    frame = frame with { Region = regionBounds };
                }
                var image = decoded;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    lock (_gate)
                    {
                        if (!_attached || _decoderClosed || frame.Epoch != _frameEpoch) return;
                        // The extra one-shot fallback may finish after the original
                        // presentation has departed, even at identical geometry.
                        // Retain the normal stream's existing epoch/viewport guards.
                        if (!CanPublishChromiumFallback(frame.Stamp))
                        {
                            Interlocked.Increment(ref _chromiumFallbackRejected);
                            return;
                        }
                        if (frame.Viewport is { } requested && (requested != _frameViewport.Requested ||
                            requested != _frameViewport.Acknowledged)) return;
                        if (frame.Region is { } region)
                        {
                            if (!_frameViewport.CanAcceptInput || _current == null || frame.Viewport != _frameViewport.Displayed ||
                                Math.Abs(image.PixelSize.Width - region.Width * _frameViewport.Displayed.Scale) > 1 ||
                                Math.Abs(image.PixelSize.Height - region.Height * _frameViewport.Displayed.Scale) > 1) return;
                            decoded = null;
                            var target = _frameViewport.Displayed.Destination(Bounds.Size);
                            var x = target.Width / _frameViewport.Displayed.Width;
                            var y = target.Height / _frameViewport.Displayed.Height;
                            _region.Replace(image, new Rect(target.X + region.X * x, target.Y + region.Y * y,
                                region.Width * x, region.Height * y));
                            RecordChromiumPublication(frame);
                            return;
                        }
                        decoded = null; // the surface now owns this bitmap
                        PublishFrame(frame, image);
                    }
                }, DispatcherPriority.Render).GetTask().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                if (!_reportedDecoded) { _reportedDecoded = true; EmitDiagnostic("surface decode skipped " + error.GetType().Name); }
            }
            finally { decoded?.Dispose(); }
        }
    }

    // Chromium frames are complete images. For a large display, compare
    // horizontal strips with the last full image, never with a previous
    // patch. Replacing the patch therefore also restores any unchanged rows.
    // The comparison and crop both happen on the single decoding worker.
    private Bitmap? CropChange(PendingFrame frame, Bitmap image, out Rect bounds)
    {
        bounds = default;
        const int rows = 32;
        var size = image.PixelSize;
        if (frame.Viewport is not { } view || (long)size.Width * size.Height < 2_000_000 ||
            size.Width != view.CaptureWidth || size.Height != view.CaptureHeight ||
            image.Format is not { } format || image.AlphaFormat is not { } alpha ||
            format != PixelFormat.Bgra8888 && format != PixelFormat.Rgba8888) return null;
        Bitmap baseline;
        lock (_gate)
        {
            if (!_canCrop || _frameEpoch != frame.Epoch || _current is not Bitmap current || current.PixelSize != size ||
                current.Format != format || current.AlphaFormat != alpha) return null;
            baseline = current;
        }
        var stride = checked(size.Width * 4);
        var block = rows * stride;
        var storage = ArrayPool<byte>.Shared.Rent(block * 2);
        var pinned = GCHandle.Alloc(storage, GCHandleType.Pinned);
        try
        {
            var data = pinned.AddrOfPinnedObject();
            var first = -1;
            var end = 0;
            for (var y = 0; y < size.Height; y += rows)
            {
                var strip = new PixelRect(0, y, size.Width, Math.Min(rows, size.Height - y));
                var length = strip.Height * stride;
                image.CopyPixels(strip, data, length, stride);
                lock (_gate)
                {
                    if (_frameEpoch != frame.Epoch || !ReferenceEquals(_current, baseline) || _decoderClosed) return null;
                    baseline.CopyPixels(strip, data + block, length, stride);
                }
                if (storage.AsSpan(0, length).SequenceEqual(storage.AsSpan(block, length))) continue;
                if (first < 0) first = y;
                end = y + strip.Height;
                if (end - first > size.Height / 3) return null;
            }
            if (first < 0 || end <= first) return null;
            var changed = new PixelRect(0, first, size.Width, end - first);
            var bytes = changed.Height * stride;
            if (bytes > storage.Length)
            {
                var larger = ArrayPool<byte>.Shared.Rent(bytes);
                pinned.Free();
                ArrayPool<byte>.Shared.Return(storage, clearArray: true);
                storage = larger;
                pinned = GCHandle.Alloc(storage, GCHandleType.Pinned);
                data = pinned.AddrOfPinnedObject();
            }
            image.CopyPixels(changed, data, bytes, stride);
            if (alpha != AlphaFormat.Opaque)
                for (var i = 3; i < bytes; i += 4)
                    if (storage[i] != 255) return null;
            bounds = new Rect(0, (double)first * view.Height / size.Height, view.Width,
                (double)changed.Height * view.Height / size.Height);
            return new Bitmap(format, alpha, data, new PixelSize(changed.Width, changed.Height), image.Dpi, stride);
        }
        catch (NotSupportedException) { return null; }
        finally
        {
            if (pinned.IsAllocated) pinned.Free();
            ArrayPool<byte>.Shared.Return(storage, clearArray: true);
        }
    }

    internal Task CloseFrameDecoderAsync()
    {
        lock (_gate)
        {
            _decoderClosed = true;
            _frameEpoch++;
            _latestFrame = null;
            return _decoder ?? Task.CompletedTask;
        }
    }

    private void ClearRegion() => _region.Replace(null, default);

    private void PublishFrame(PendingFrame frame, Bitmap image)
    {
        ClearRegion();
        var decoded = Interlocked.Increment(ref _framesDecoded);
        if (!_reportedDecoded)
        {
            _reportedDecoded = true;
            EmitDiagnostic($"surface decoded frames={decoded} width={image.Size.Width} height={image.Size.Height}");
        }

        if (frame.Viewport is { } view && view != _lastMeasured && _measurements < 4)
        {
            _lastMeasured = view;
            _measurements++;
            EmitDiagnostic($"surface CSS {view.Width}x{view.Height} at {view.Scale}x, decoded {image.PixelSize.Width}x{image.PixelSize.Height}");
        }
        IImage? previous;
        lock (_gate) { previous = _current; _current = image; }
        _frameViewport.Publish(frame.Viewport);
        _canCrop = _frameViewport.CanAcceptInput;
        (previous as IDisposable)?.Dispose();
        InvalidateVisual();
        RecordChromiumPublication(frame);
    }

    public override void Render(DrawingContext context)
    {
        IImage? image;
        lock (_gate) image = _current;
        if (image is null)
        {
            if (!_reportedEmptyRender)
            {
                _reportedEmptyRender = true;
                EmitDiagnostic($"surface render empty boundsW={Bounds.Width} boundsH={Bounds.Height} attached={_attached}");
            }
            context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
            return;
        }
        if (!_reportedImageRender)
        {
            _reportedImageRender = true;
            EmitDiagnostic($"surface render image width={image.Size.Width} height={image.Size.Height} boundsW={Bounds.Width} boundsH={Bounds.Height} attached={_attached}");
        }
        var target = _frameViewport.CanAcceptInput
            ? _frameViewport.Displayed.Destination(Bounds.Size)
            : ChromiumViewport.Fit(image.Size, Bounds.Size);
        context.DrawImage(image, new Rect(image.Size), target);
    }

    private (double X, double Y) Scale(Point p)
    {
        var mapped = _frameViewport.Displayed.MapPoint(p, Bounds.Size);
        return (mapped.X, mapped.Y);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!_frameViewport.CanAcceptInput) { e.Handled = true; return; }
        Focus();
        var (button, _) = ResolveButton(e);
        var (x, y) = Scale(e.GetPosition(this));
        _pressedMouseButtons.Add(button);
        _clickCount = Math.Max(1, e.ClickCount);
        // Capture so held-button movement, drag-out and release outside the
        // content bounds keep reaching the page instead of losing the gesture.
        e.Pointer.Capture(this);
        MouseGesture?.Invoke(this, new ChromiumMouseArgs("mousePressed", x, y, button, PressedButtonMask(), _clickCount,
            Modifiers: ChromiumKeyMap.ToCdpModifiers(e.KeyModifiers)));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var (button, _) = ResolveButton(e);
        if (!_pressedMouseButtons.Remove(button)) { e.Handled = true; return; }
        // Finish an admitted press even while resizing, outside page content so the
        // stale image cannot turn its release into a click on a different element.
        var canUsePage = _frameViewport.CanAcceptInput && new Rect(Bounds.Size).Contains(e.GetPosition(this));
        var (x, y) = canUsePage ? Scale(e.GetPosition(this)) : (-1d, -1d);
        var buttons = PressedButtonMask();
        if (_pressedMouseButtons.Count == 0) e.Pointer.Capture(null);
        MouseGesture?.Invoke(this, new ChromiumMouseArgs("mouseReleased", x, y, button, buttons, _clickCount,
            Modifiers: ChromiumKeyMap.ToCdpModifiers(e.KeyModifiers)));
        if (canUsePage && button == "right")
        {
            _menuPosition = e.GetPosition(this);
            RequestContextMenu();
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_frameViewport.CanAcceptInput) { e.Handled = true; return; }
        // Read the real held-button state from the pointer rather than the update kind:
        // a move carries "Other", so checking LeftButtonPressed here reported buttons=0
        // and ended the page's drag state on every mouse-move.
        var properties = e.GetCurrentPoint(this).Properties;
        var buttons = (properties.IsLeftButtonPressed ? 1 : 0) |
            (properties.IsRightButtonPressed ? 2 : 0) |
            (properties.IsMiddleButtonPressed ? 4 : 0) |
            (properties.IsXButton1Pressed ? 8 : 0) |
            (properties.IsXButton2Pressed ? 16 : 0);
        var (x, y) = Scale(e.GetPosition(this));
        // Chromium consumes both the DOM bitmask and the held button identity
        // for drag selection and native HTML drag initiation. Only presses that
        // began on this surface may become a drag in its document.
        buttons &= PressedButtonMask();
        var held = (buttons & 1) != 0 ? "left" : (buttons & 2) != 0 ? "right" :
            (buttons & 4) != 0 ? "middle" : (buttons & 8) != 0 ? "back" : (buttons & 16) != 0 ? "forward" : null;
        MouseGesture?.Invoke(this, new ChromiumMouseArgs("mouseMoved", x, y, held, buttons, 0,
            Modifiers: ChromiumKeyMap.ToCdpModifiers(e.KeyModifiers)));
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        // A revoked capture is cancellation, not permission to finish a drop.
        ReleaseHeldButtons((-1d, -1d));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!_frameViewport.CanAcceptInput) { e.Handled = true; return; }
        var (x, y) = Scale(e.GetPosition(this));
        var delta = ChromiumViewport.WheelPixels(e.Delta, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        MouseGesture?.Invoke(this, new ChromiumMouseArgs("mouseWheel", x, y, null, 0, 0, delta.X, delta.Y,
            Modifiers: ChromiumKeyMap.ToCdpModifiers(e.KeyModifiers)));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Give the parent scene its keyboard commands even when the page has
        // focus. Do not inject those keystrokes into the untrusted document.
        if (e.Handled || BrowseNativeSurface.IsBrowserShortcut(e.Key, e.KeyModifiers)) return;
        if (!_frameViewport.CanAcceptInput) { e.Handled = true; return; }
        // The approved fork has no IsRepeat property; derive auto-repeat from the
        // set of still-pressed keys so key repeats are still reported genuinely.
        var autoRepeat = !_pressedKeys.Add(e.Key);
        var domKey = ChromiumKeyMap.ToDomKey(e.Key);
        var domCode = ChromiumKeyMap.ToDomCode(e.PhysicalKey);
        var vk = ChromiumKeyMap.ToWindowsVirtualKeyCode(e.Key);
        var modifiers = ChromiumKeyMap.ToCdpModifiers(e.KeyModifiers);
        // The genuine keyDown text (Enter = CR for the default action, printable keys =
        // the native symbol, everything else = null, no shortcut text). Never synthesize
        // a character from the raw key.
        var text = ChromiumKeyMap.ToKeyDownText(e.Key, e.KeySymbol, modifiers);
        KeyGesture?.Invoke(this, new ChromiumKeyArgs("keyDown", domKey, domCode, autoRepeat, vk, text, modifiers));
        e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (!_pressedKeys.Remove(e.Key)) { e.Handled = true; return; }
        var domKey = ChromiumKeyMap.ToDomKey(e.Key);
        var domCode = ChromiumKeyMap.ToDomCode(e.PhysicalKey);
        var vk = ChromiumKeyMap.ToWindowsVirtualKeyCode(e.Key);
        var modifiers = ChromiumKeyMap.ToCdpModifiers(e.KeyModifiers);
        KeyGesture?.Invoke(this, new ChromiumKeyArgs("keyUp", domKey, domCode, false, vk, null, modifiers));
        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (!_frameViewport.CanAcceptInput) { e.Handled = true; return; }
        if (!string.IsNullOrEmpty(e.Text))
        {
            TextGesture?.Invoke(this, new ChromiumTextArgs(e.Text));
            e.Handled = true;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        lock (_gate)
        {
            _attached = true;
            if (!_decoderClosed && _latestFrame is not null) _decoder ??= Task.Run(DecodeFramesAsync);
        }
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null) _topLevel.ScalingChanged += OnScalingChanged;
        UpdateViewport();
        // Bounds are not measured until the first layout after attach, so the same lazy resolution
        // runs again on the next layout pass rather than being latched at attach time.
        LayoutUpdated += OnLayoutRetryTopLevel;
        if (!_reportedAttached) { _reportedAttached = true; EmitDiagnostic("surface attached"); }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Interlocked.Increment(ref _focusEpoch);
        base.OnDetachedFromVisualTree(e);
        CancelHostDrag();
        _contextMenu?.Close();
        ReleaseHeldButtons((-1d, -1d));
        lock (_gate) { _attached = false; _frameEpoch++; _latestFrame = null; }
        _canCrop = false;
        _frameViewport.Publish(null);
        ClearRegion();
        LayoutUpdated -= OnLayoutRetryTopLevel;
        if (_topLevel is not null) _topLevel.ScalingChanged -= OnScalingChanged;
        _topLevel = null;
        if (!_reportedDetached) { _reportedDetached = true; EmitDiagnostic("surface detached"); }
        IImage? current;
        lock (_gate) { current = _current; _current = null; }
        (current as IDisposable)?.Dispose();
    }

    // A clipboard gesture expires when its original surface loses focus, even
    // if the user switches straight back before the transfer completes.
    private long _focusEpoch;
    internal long ClipboardFocusEpoch => Interlocked.Read(ref _focusEpoch);

    internal bool CanUseClipboard => _attached && IsEffectivelyVisible && IsKeyboardFocusWithin &&
        _frameViewport.CanAcceptInput && _topLevel is Window { IsActive: true };

    internal async Task<ChromiumPaste?> ReadClipboardGestureAsync(bool plainOnly, long focus)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return await Dispatcher.UIThread.InvokeAsync(() => ReadClipboardGestureAsync(plainOnly, focus));
        if (!CanUseClipboard || ClipboardFocusEpoch != focus || _topLevel?.Clipboard is not { } clipboard) return null;
        using var transfer = await clipboard.TryGetDataAsync();
        if (transfer is null || !CanUseClipboard || ClipboardFocusEpoch != focus) return null;
        // Image viewers may also advertise their local file URI as text.
        // Send regenerated pixels only. Never expose a file-manager path.
        var bitmap = transfer.Contains(DataFormat.Bitmap);
        if (plainOnly || !bitmap)
        {
            if (transfer.Contains(DataFormat.File)) return null;
            var text = await transfer.TryGetTextAsync();
            if (bitmap && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.IsFile) return null;
            return CanUseClipboard && text is { Length: > 0 and <= ChromiumClipboard.MaxTextCharacters }
                ? new(text, null) : null;
        }
        using var image = await transfer.TryGetBitmapAsync();
        if (image is null || !CanUseClipboard || image.PixelSize.Width < 1 || image.PixelSize.Height < 1 ||
            (long)image.PixelSize.Width * image.PixelSize.Height > 12_000_000) return null;
        // Transport only regenerated PNG pixels. Ignore arbitrary clipboard
        // formats, metadata, file lists and application-specific payloads.
        return await Task.Run(() =>
        {
            using var bytes = new MemoryStream();
            image.Save(bytes);
            if (bytes.Length is < 8 or > 8 * 1024 * 1024 ||
                !bytes.GetBuffer().AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return null;
            return new ChromiumPaste(null, Convert.ToBase64String(bytes.GetBuffer(), 0, (int)bytes.Length));
        });
    }

    internal async Task<bool> TryWriteClipboardTextAsync(string text, long focus)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return await Dispatcher.UIThread.InvokeAsync(() => TryWriteClipboardTextAsync(text, focus));
        if (!CanUseClipboard || ClipboardFocusEpoch != focus || _topLevel?.Clipboard is not { } clipboard) return false;
        await clipboard.SetTextAsync(text);
        return CanUseClipboard && ClipboardFocusEpoch == focus;
    }

    private void RequestContextMenu()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_attached || !_frameViewport.CanAcceptInput) return;
            (_contextMenu ??= BuildContextMenu()).Open(this);
        });
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        AddContextItem(menu, "Copy", ChromiumContextAction.Copy);
        AddContextItem(menu, "Cut", ChromiumContextAction.Cut);
        AddContextItem(menu, "Paste", ChromiumContextAction.Paste);
        menu.Items.Add(new Separator());
        AddContextItem(menu, "Select All", ChromiumContextAction.SelectAll);
        menu.Items.Add(new Separator());
        var inspect = new MenuItem { Header = "Inspect", InputGesture = new KeyGesture(Key.F12) };
        Avalonia.Automation.AutomationProperties.SetName(inspect, "Inspect element");
        inspect.Click += (_, _) =>
        {
            var point = _menuPosition;
            menu.Close();
            Dispatcher.UIThread.Post(() =>
            {
                if (_attached && _topLevel is Window { IsActive: true } && _frameViewport.CanAcceptInput)
                    RaiseEvent(new BrowseInspectEventArgs(point));
            }, DispatcherPriority.Input);
        };
        menu.Items.Add(inspect);
        return menu;
    }

    private void AddContextItem(ContextMenu menu, string header, ChromiumContextAction action)
    {
        var item = new MenuItem { Header = header };
        Avalonia.Automation.AutomationProperties.SetName(item, header);
        item.Click += (_, _) =>
        {
            _contextMenu?.Close();
            Dispatcher.UIThread.Post(() =>
            {
                if (_attached && _topLevel is Window { IsActive: true } && Focus())
                    ContextAction?.Invoke(this, action);
            }, DispatcherPriority.Input);
        };
        menu.Items.Add(item);
    }

    private void OnHostDragOver(object? sender, DragEventArgs e)
    {
        if (!_frameViewport.CanAcceptInput)
        {
            CancelHostDrag();
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (!EnsureHostDragPayload(e.DataTransfer))
        {
            CancelHostDrag();
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        var payload = _hostDragPayload!;
        var (x, y) = MapHostDragPoint(e.GetPosition(this));
        _hostDragX = x; _hostDragY = y;
        _hostDragModifiers = ChromiumKeyMap.ToCdpModifiers(e.KeyModifiers);
        var type = _hostDragActive ? "dragOver" : "dragEnter";
        _hostDragActive = true;
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
        HostDragGesture?.Invoke(this, new ChromiumHostDragArgs(type, x, y, payload.Files, payload.Text,
            payload.DragOperationsMask, _hostDragModifiers));
    }

    private void OnHostDragLeave(object? sender, DragEventArgs e)
    {
        CancelHostDrag();
        e.Handled = true;
    }

    private void OnHostDrop(object? sender, DragEventArgs e)
    {
        if (!_frameViewport.CanAcceptInput)
        {
            CancelHostDrag();
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        var payload = ChromiumDragDrop.TryRead(e.DataTransfer) ?? _hostDragPayload;
        if (payload is null)
        {
            CancelHostDrag();
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        var (x, y) = MapHostDragPoint(e.GetPosition(this));
        var modifiers = ChromiumKeyMap.ToCdpModifiers(e.KeyModifiers);
        var wasActive = _hostDragActive;
        _hostDragActive = false;
        _hostDragTransfer = null;
        _hostDragPayload = null;
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
        if (!wasActive)
            HostDragGesture?.Invoke(this, new ChromiumHostDragArgs("dragEnter", x, y, payload.Files, payload.Text,
                payload.DragOperationsMask, modifiers));
        HostDragGesture?.Invoke(this, new ChromiumHostDragArgs("drop", x, y, payload.Files, payload.Text,
            payload.DragOperationsMask, modifiers));
    }

    private bool EnsureHostDragPayload(IDataTransfer transfer)
    {
        if (_hostDragActive && ReferenceEquals(transfer, _hostDragTransfer) && _hostDragPayload is not null) return true;
        var payload = ChromiumDragDrop.TryRead(transfer);
        if (payload is null) return false;
        if (_hostDragActive) CancelHostDrag();
        _hostDragTransfer = transfer;
        _hostDragPayload = payload;
        return true;
    }

    private (double X, double Y) MapHostDragPoint(Point point)
    {
        var mapped = _frameViewport.Displayed.MapPoint(point, Bounds.Size);
        return (mapped.X, mapped.Y);
    }

    private void CancelHostDrag()
    {
        if (!_hostDragActive || _hostDragPayload is not { } payload)
        {
            _hostDragActive = false;
            _hostDragTransfer = null;
            _hostDragPayload = null;
            return;
        }
        var x = _hostDragX; var y = _hostDragY; var modifiers = _hostDragModifiers;
        _hostDragActive = false;
        _hostDragTransfer = null;
        _hostDragPayload = null;
        HostDragGesture?.Invoke(this, new ChromiumHostDragArgs("dragCancel", x, y, payload.Files, payload.Text,
            payload.DragOperationsMask, modifiers));
    }

    private void ReleaseHeldButtons((double X, double Y) position)
    {
        if (_pressedMouseButtons.Count == 0) return;
        var held = _pressedMouseButtons.ToArray();
        _pressedMouseButtons.Clear();
        var buttons = 0;
        foreach (var button in held) buttons |= ButtonBit(button);
        foreach (var button in held)
        {
            buttons &= ~ButtonBit(button);
            MouseGesture?.Invoke(this, new ChromiumMouseArgs("mouseReleased", position.X, position.Y, button, buttons, 1));
        }
    }

    private int PressedButtonMask()
    {
        var buttons = 0;
        foreach (var button in _pressedMouseButtons) buttons |= ButtonBit(button);
        return buttons;
    }

    private static int ButtonBit(string button) => button switch
    {
        "left" => 1,
        "right" => 2,
        "middle" => 4,
        "back" => 8,
        "forward" => 16,
        _ => 0
    };

    private (string Button, int Bit) ResolveButton(PointerEventArgs e)
    {
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        return kind switch
        {
            PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => ("right", 2),
            PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => ("middle", 4),
            PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => ("back", 8),
            PointerUpdateKind.XButton2Pressed or PointerUpdateKind.XButton2Released => ("forward", 16),
            _ => ("left", 1)
        };
    }
}
