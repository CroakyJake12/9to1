using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;
using HavenOS.Home.NativeUI;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>An editor shortcut captured from the embedded host's own X
/// connection (see GodotEmbeddedGameHost.EditorKeyRequested).</summary>
internal sealed class EditorKeyShortcutEventArgs(Key key, bool shift, bool control = false) : EventArgs
{
    public Key Key { get; } = key;
    public bool Shift { get; } = shift;
    public bool Control { get; } = control;
}

/// <summary>Reasons a CUI surface cannot be drawn over the raised native game
/// child. They are independent, so a menu closing as it opens a dialog must not
/// restore the engine surface between the two.</summary>
[Flags]
internal enum SurfaceOcclusionReason
{
    None = 0,
    Modal = 1,
    Menu = 2,
    HomeApproval = 4
}

/// <summary>
/// Owns a genuine platform child window for Godot's --wid game renderer. A run
/// lease keeps that native child alive until the caller observes process exit.
/// The page must connect StopRequested to its owned runner before acquiring it.
/// </summary>
internal sealed class GodotEmbeddedGameHost : NativeControlHost, IDisposable
{
    private IPlatformHandle? _handle;
    private IPlatformHandle? _pendingDestroy;
    private RunLease? _run;
    private bool _attached, _disposed;
    private nint _clipDisplay, _clippedHolder;
    private PixelRect[]? _lastShapeRects;
    private IReadOnlyList<Control> _overlayControls = [];
    private bool _shapeUnavailable;
    private SurfaceOcclusionReason _surfaceOcclusion;
    private IDisposable? _homeReviewVisibility;
    private nint _hiddenHolder;
    private bool _inputTransparent, _clippedInputTransparent;

    public event EventHandler? StateChanged;
    public event EventHandler? StopRequested;
    /// <summary>Raised on the UI thread when a passively grabbed editor
    /// shortcut (F5/F6/Escape) is pressed while the embedded game child owns
    /// X keyboard focus, so the Games page never sees an Avalonia KeyDown.</summary>
    public event EventHandler<EditorKeyShortcutEventArgs>? EditorKeyRequested;
    public bool HasRunLease => _run is not null;
    internal bool IsSurfaceOccluded => _surfaceOcclusion != SurfaceOcclusionReason.None;

    /// <summary>The raised native engine child is drawn over the authoring
    /// viewport and accepts pointer input across the same area, so a CUI drag
    /// cannot track a release there. While a drag is armed this removes only
    /// that child's input region; it keeps rendering and the same input region
    /// returns when the drag ends.</summary>
    internal bool IsSurfaceInputTransparent => _inputTransparent;

    /// <summary>The platform shape extension could not confine the native
    /// surface. Its raised child then owns pointer input across the window.</summary>
    internal bool IsSurfaceShapeUnavailable => _shapeUnavailable;
    public bool IsReady => EmbeddedWindow is not null;
    public bool HasAttachedGame => _run?.Attachment?.IsAttached == true;

    /// <summary>Armed by the Games page only while the authoring renderer (not a
    /// Play run) owns the surface. The engine grabs the pointer with
    /// GrabModeSync on viewport input; a lost release can leave that grab
    /// frozen, which starves every later pointer event in the app. The
    /// attachment's key poll then probes the grab state and stops the wedged
    /// renderer through StopRequested so the page can restart it.</summary>
    internal bool PointerFreezeWatchdogArmed { get; set; }

    /// <summary>While the viewport is maximised, Escape must exit it no matter
    /// where X focus sits. The holder grab only fires for focus inside the
    /// embedded subtree; with Avalonia focus (or none) Escape is lost before
    /// the page. Armed by the Games page only in the maximised authoring
    /// state, the attachment additionally grabs Escape on the top-level
    /// window and its poll forwards it through the same shortcut path.</summary>
    internal bool MaximisedEscapeGrabArmed { get; set; }

    internal const int PointerFreezeScoreToStop = 40;

    /// <summary>Score one probe: a grab failure (Frozen 4 from the wedged
    /// engine grab, or AlreadyGrabbed 1 from a sync grab held outright)
    /// adds 1; a successful probe grab (the engine thawed) subtracts 2,
    /// floored at 0. The threshold is ~10s of sustained failure: the engine
    /// grabs sync during drags, resizes and post-restart publish settles for
    /// seconds at a time (all observed), but a lost release never thaws, so
    /// only a true wedge stays above it. The reported button mask cannot
    /// discriminate — while frozen it keeps reporting the pressed button
    /// whose release was lost.</summary>
    internal static int NextPointerFreezeScore(int score, bool grabbedByOther) =>
        grabbedByOther ? score + 1 : Math.Max(0, score - 2);

    internal static bool ShouldStopForPointerFreeze(bool armed, int freezeScore) =>
        armed && freezeScore >= PointerFreezeScoreToStop;

    public GodotEmbeddedWindow? EmbeddedWindow
    {
        get
        {
            if (_disposed || !_attached || !IsEffectivelyVisible || _handle is null || _handle.Handle == IntPtr.Zero)
                return null;
            // --wid alone does not guarantee embedding. Only the implemented,
            // verified native attachment path may advertise play readiness.
            if (!OperatingSystem.IsLinux() || _handle.HandleDescriptor != "XID") return null;
            var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var width = Bounds.Width * scale;
            var height = Bounds.Height * scale;
            if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1
                || width > 8192 || height > 8192 || width * height > 16777216) return null;
            return new(_handle.Handle, _handle.HandleDescriptor, (int)width, (int)height);
        }
    }

    public GodotEmbeddedGameHost()
    {
        Focusable = true;
        // Avalonia's X11 NativeControlHost places a separate, raised native
        // holder in the top-level. A scroll presenter does not clip that window.
        // Shape the HOLDER, not just the Godot child (which would leave a black
        // holder over the shell). Do not resize the game's logical framebuffer.
        LayoutUpdated += (_, _) => UpdateNativeClip();
        SizeChanged += (_, _) =>
        {
            if (_run?.Attachment is { IsAttached: true } attached && EmbeddedWindow is { } target)
            {
                try { attached.Resize(target.Width, target.Height); }
                catch (Exception) { StopRequested?.Invoke(this, EventArgs.Empty); }
            }
            StateChanged?.Invoke(this, EventArgs.Empty);
        };
        PointerPressed += (_, _) => FocusGame();
        GotFocus += (_, e) =>
        {
            if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional or NavigationMethod.Pointer)
                FocusGame();
        };
    }

    public IDisposable AcquireRun(out GodotEmbeddedWindow embeddedWindow)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_run is not null) throw new InvalidOperationException("Stop the existing embedded game before starting another.");
        if (StopRequested is null) throw new InvalidOperationException("Connect the embedded window's stop request to its owned runner before play.");
        embeddedWindow = EmbeddedWindow ?? throw new InvalidOperationException(
            "The embedded game viewport is not ready. Keep its native view visible before playing.");
        var lease = new RunLease(this, _handle!);
        _run = lease;
        try { StateChanged?.Invoke(this, EventArgs.Empty); }
        catch { _run = null; throw; }
        return lease;
    }

    /// <summary>Adopts only the exact process started by the runner, before RunAsync reports a successful attachment.</summary>
    public Task EnsureAttachedAsync(GodotOwnedProcess process, CancellationToken token) =>
        Dispatcher.UIThread.InvokeAsync(() => EnsureAttachedCoreAsync(process, token));

    private async Task EnsureAttachedCoreAsync(GodotOwnedProcess process, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        var lease = _run ?? throw new InvalidOperationException("The embedded game no longer owns a native host lease.");
        if (lease.Attachment is not null) throw new InvalidOperationException("The owned game already has an attachment attempt.");
        var target = EmbeddedWindow ?? throw new InvalidOperationException("The native game viewport is no longer available.");
        lease.Attachment = new X11Attachment(process, target.Handle,
            shortcut => EditorKeyRequested?.Invoke(this, shortcut),
            () => PointerFreezeWatchdogArmed,
            () => StopRequested?.Invoke(this, EventArgs.Empty),
            () => MaximisedEscapeGrabArmed,
            () => TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.Handle ?? 0);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_run, lease) || !_attached || _disposed)
                throw new InvalidOperationException("The native game viewport retired before attachment completed.");
            target = EmbeddedWindow ?? throw new InvalidOperationException("The native game viewport became hidden before attachment.");
            if (lease.Attachment.TryAttach(target.Width, target.Height))
            { UpdateNativeClip(); StateChanged?.Invoke(this, EventArgs.Empty); return; }
            await Task.Delay(25, token);
        }
    }

    /// <summary>The native engine surface is a raised X11 child window, so a CUI
    /// dialog or menu drawn in the page is behind it and cannot be read or clicked.
    /// Shape the holder and the engine child away while any such surface is open,
    /// and restore the same visible clip when the last reason closes. The process
    /// keeps running; this only removes the native surface from display and input.</summary>
    public void SetSurfaceOccluded(SurfaceOcclusionReason reason, bool occluded)
    {
        Dispatcher.UIThread.VerifyAccess();
        var next = occluded ? _surfaceOcclusion | reason : _surfaceOcclusion & ~reason;
        if (_surfaceOcclusion == next) return;
        _surfaceOcclusion = next;
        _lastShapeRects = null;
        UpdateNativeClip();
    }

    /// <summary>Registers the page controls drawn over this host's viewport
    /// frame (transform tools, panel launchers, history/preview clusters,
    /// contents strip, camera panel). The raised native child is shaped
    /// away from their bounds so they stay painted and clickable while the
    /// engine owns the rest of the frame; without the cutouts the X11 child
    /// covers them entirely. Registration is by control identity: bounds
    /// are re-measured on every clip update.</summary>
    internal void SetOverlayControls(IReadOnlyList<Control> controls)
    {
        Dispatcher.UIThread.VerifyAccess();
        _overlayControls = controls ?? throw new ArgumentNullException(nameof(controls));
        _lastShapeRects = null;
        UpdateNativeClip();
    }

    /// <summary>Re-measures registered overlay bounds and reapplies the
    /// shape. Called by the page after presenting authoring state (panel
    /// visibility and placement change without resizing this host).</summary>
    internal void RefreshOverlayShape()
    {
        if (_disposed || _overlayControls.Count == 0) return;
        _lastShapeRects = null;
        UpdateNativeClip();
    }

    /// <summary>Removes only the native engine child's pointer input region,
    /// independently of its paint clip, so the page can follow a drag across
    /// the viewport and receive the release. The engine keeps rendering and
    /// the surface keeps the same visible paint area.</summary>
    public void SetSurfaceInputTransparent(bool transparent)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_inputTransparent == transparent) return;
        _inputTransparent = transparent;
        _lastShapeRects = null;
        UpdateNativeClip();
    }

    /// <summary>Call only from an explicit user focus gesture; attaching a game never steals focus.</summary>
    public void FocusGame()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_run?.Attachment is not { IsAttached: true } attached) return;
        try { attached.Focus(); }
        catch (Exception) { StopRequested?.Invoke(this, EventArgs.Empty); }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _attached = true;
        _lastShapeRects = null;
        base.OnAttachedToVisualTree(e);
        if (OperatingSystem.IsLinux() && TopLevel.GetTopLevel(this) is Window window)
        {
            var observe = HomeNativeApprovalWindowOwner.ObserveInlineReviewVisibility(window, visible =>
            {
                if (!_disposed && _attached && ReferenceEquals(TopLevel.GetTopLevel(this), window))
                    SetSurfaceOccluded(SurfaceOcclusionReason.HomeApproval, visible);
            });
            _homeReviewVisibility = observe;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        StopObservingHomeReview();
        if (_run is not null) StopRequested?.Invoke(this, EventArgs.Empty);
        CloseNativeClip();
        base.OnDetachedFromVisualTree(e);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        _handle = handle;
        // A newly created native holder has no children yet; do not let the
        // previous clip cache suppress the first shape pass over the engine
        // child window that Godot creates immediately afterwards.
        _lastShapeRects = null;
        return handle;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (ReferenceEquals(_handle, control))
        {
            CloseNativeClip();
            _handle = null;
        }
        if (_run is not null && ReferenceEquals(_run.Handle, control))
        {
            // Avalonia first reparents the owned child into its orphan window.
            // Do not destroy it beneath a live Godot process during retirement.
            _pendingDestroy = control;
            StopRequested?.Invoke(this, EventArgs.Empty);
        }
        else base.DestroyNativeControlCore(control);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // This is an intersection in host-local DIPs, independently of native
    // rendering or its position in an outer scroll viewer.
    private Rect GetViewportClip()
    {
        var visible = new Rect(Bounds.Size);
        foreach (var ancestor in this.GetVisualAncestors())
        {
            if (!ancestor.IsVisible) return default;
            if (!ancestor.ClipToBounds && ancestor is not ScrollContentPresenter && ancestor is not TopLevel)
                continue;
            var transform = ancestor.TransformToVisual(this);
            if (transform is null) return default;
            visible = visible.Intersect(new Rect(ancestor.Bounds.Size).TransformToAABB(transform.Value));
            if (visible.Width <= 0 || visible.Height <= 0) return default;
        }
        return visible;
    }

    internal static PixelRect PixelClip(Rect visible, double scale)
    {
        // Round inward to avoid even a one-pixel overlap into application chrome.
        if (!double.IsFinite(scale) || scale <= 0 || visible.Width <= 0 || visible.Height <= 0)
            return default;
        var left = (int)Math.Clamp(Math.Ceiling(visible.X * scale), 0, 8192);
        var top = (int)Math.Clamp(Math.Ceiling(visible.Y * scale), 0, 8192);
        var right = (int)Math.Clamp(Math.Floor(visible.Right * scale), left, 8192);
        var bottom = (int)Math.Clamp(Math.Floor(visible.Bottom * scale), top, 8192);
        return new PixelRect(left, top, right - left, bottom - top);
    }

    private void UpdateNativeClip()
    {
        if (!_attached || _disposed || _shapeUnavailable || !OperatingSystem.IsLinux()
            || !IsEffectivelyVisible || _handle is not { HandleDescriptor: "XID" } handle || handle.Handle == 0
            || TopLevel.GetTopLevel(this) is not { } top
            || top.TryGetPlatformHandle() is not { HandleDescriptor: "XID" } topHandle)
            return;
        if (_clipDisplay == 0)
        {
            try
            {
                _clipDisplay = XOpenDisplayForClip(0);
                if (_clipDisplay == 0) return;
                if (XShapeQueryExtension(_clipDisplay, out _, out _) == 0)
                { CloseNativeClip(); _shapeUnavailable = true; return; }
            }
            catch (DllNotFoundException) { CloseNativeClip(); _shapeUnavailable = true; return; }
            catch (EntryPointNotFoundException) { CloseNativeClip(); _shapeUnavailable = true; return; }
        }
        // Verify the immediate holder belongs to this exact top-level before
        // touching it. Never shape a root window or another app's window.
        var holder = GetClipParent(handle.Handle);
        if (holder == 0 || holder == topHandle.Handle || GetClipParent(holder) != topHandle.Handle)
            return;
        if (_surfaceOcclusion != SurfaceOcclusionReason.None)
        {
            // A CUI modal or menu is drawn in the page under this raised child.
            // Shaping the child away leaves the page's pixels behind it
            // unpainted, so the modal is still invisible. Unmap the holder
            // instead: the engine child stays alive under an unmapped parent
            // and the page genuinely repaints where it was.
            if (_hiddenHolder != holder)
            {
                XUnmapWindowForClip(_clipDisplay, holder);
                _hiddenHolder = holder;
                _clippedHolder = 0; _lastShapeRects = null;
                XFlushForClip(_clipDisplay);
            }
            return;
        }
        var clip = PixelClip(GetViewportClip(), top.RenderScaling);
        if (_hiddenHolder != 0)
        {
            _hiddenHolder = 0;
            XMapWindowForClip(_clipDisplay, holder);
            XRaiseWindowForClip(_clipDisplay, holder);
        }
        var shapes = SurfaceShapes(clip, OverlayObstacles(top.RenderScaling, clip), _inputTransparent);
        var shapeRects = shapes.Bounding.Select(shape => new PixelRect(shape.X, shape.Y, shape.Width, shape.Height)).ToArray();
        if (_clippedHolder == holder && _lastShapeRects is not null
            && _lastShapeRects.SequenceEqual(shapeRects)
            && _clippedInputTransparent == _inputTransparent) return;
        // Keep the native holder and the engine child inside the visible
        // drawing area, shaped away from registered page overlays. Input
        // follows the paint shape unless a page drag owns the pointer; the
        // child then cannot accept clicks outside it either way. The Godot
        // process keeps running.
        ShapeSubtree(holder, shapes.Bounding, shapes.Input);
        XFlushForClip(_clipDisplay);
        _clippedHolder = holder; _lastShapeRects = shapeRects; _clippedInputTransparent = _inputTransparent;
    }

    /// <summary>Registered overlay bounds in host-local pixels, rounded
    /// outward (with a small inflation for borders/shadows) so the shaped
    /// cutout always fully uncovers the painted control.</summary>
    private List<PixelRect> OverlayObstacles(double scale, PixelRect clip)
    {
        var obstacles = new List<PixelRect>();
        if (clip.Width <= 0 || clip.Height <= 0) return obstacles;
        foreach (var overlay in _overlayControls)
        {
            if (overlay is null || !overlay.IsEffectivelyVisible || overlay.Bounds.Width <= 0 || overlay.Bounds.Height <= 0)
                continue;
            if (overlay.TranslatePoint(new Point(0, 0), this) is not { } origin) continue;
            var bounds = new Rect(origin.X - 2, origin.Y - 2, overlay.Bounds.Width + 4, overlay.Bounds.Height + 4);
            var rect = PixelClipOutward(bounds, scale);
            if (rect.Width > 0 && rect.Height > 0) obstacles.Add(rect);
        }
        return obstacles;
    }

    /// <summary>Outward rounding for obstacle rects (the complement of
    /// <see cref="PixelClip"/>'s inward rounding): never leaves a painted
    /// sliver of an overlay under the native child.</summary>
    internal static PixelRect PixelClipOutward(Rect visible, double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0 || visible.Width <= 0 || visible.Height <= 0)
            return default;
        var left = (int)Math.Clamp(Math.Floor(visible.X * scale), 0, 8192);
        var top = (int)Math.Clamp(Math.Floor(visible.Y * scale), 0, 8192);
        var right = (int)Math.Clamp(Math.Ceiling(visible.Right * scale), left, 8192);
        var bottom = (int)Math.Clamp(Math.Ceiling(visible.Bottom * scale), top, 8192);
        return new PixelRect(left, top, right - left, bottom - top);
    }

    /// <summary>The bounding region follows the visible clip minus any
    /// registered overlay obstacles; the input region is empty only while a
    /// page drag claims the pointer. An empty visible clip leaves both
    /// regions empty, so no child covers chrome.</summary>
    internal static (XShapeRectangle[] Bounding, XShapeRectangle[] Input) SurfaceShapes(
        PixelRect clip, bool inputTransparent) =>
        SurfaceShapes(clip, [], inputTransparent);

    internal static (XShapeRectangle[] Bounding, XShapeRectangle[] Input) SurfaceShapes(
        PixelRect clip, IReadOnlyList<PixelRect> obstacles, bool inputTransparent)
    {
        if (clip.Width <= 0 || clip.Height <= 0) return ([], []);
        var bounding = SubtractRects(clip, obstacles)
            .Select(rect => new XShapeRectangle((short)rect.X, (short)rect.Y, (ushort)rect.Width, (ushort)rect.Height))
            .ToArray();
        return (bounding, inputTransparent ? [] : bounding);
    }

    /// <summary>Rectangular decomposition of <paramref name="clip"/> minus
    /// every obstacle (XShape rectangles union, so subtraction is expressed
    /// as a partition). Result rects are disjoint and stay inside the clip.</summary>
    internal static PixelRect[] SubtractRects(PixelRect clip, IReadOnlyList<PixelRect> obstacles)
    {
        if (clip.Width <= 0 || clip.Height <= 0) return [];
        var remaining = new List<PixelRect> { clip };
        foreach (var obstacle in obstacles)
        {
            if (obstacle.Width <= 0 || obstacle.Height <= 0 || remaining.Count == 0) continue;
            var next = new List<PixelRect>();
            foreach (var rect in remaining)
            {
                var hit = Intersect(rect, obstacle);
                if (hit.Width <= 0 || hit.Height <= 0) { next.Add(rect); continue; }
                if (hit.X > rect.X)
                    next.Add(new PixelRect(rect.X, rect.Y, hit.X - rect.X, rect.Height));
                if (hit.Right < rect.Right)
                    next.Add(new PixelRect(hit.Right, rect.Y, rect.Right - hit.Right, rect.Height));
                if (hit.Y > rect.Y)
                    next.Add(new PixelRect(hit.X, rect.Y, hit.Width, hit.Y - rect.Y));
                if (hit.Bottom < rect.Bottom)
                    next.Add(new PixelRect(hit.X, hit.Bottom, hit.Width, rect.Bottom - hit.Bottom));
            }
            remaining = next;
        }
        return remaining.ToArray();
    }

    private static PixelRect Intersect(PixelRect left, PixelRect right)
    {
        var x = Math.Max(left.X, right.X);
        var y = Math.Max(left.Y, right.Y);
        var width = Math.Min(left.Right, right.Right) - x;
        var height = Math.Min(left.Bottom, right.Bottom) - y;
        return width > 0 && height > 0 ? new PixelRect(x, y, width, height) : default;
    }

    // X11/extensions/shapeconst.h: ShapeClip (1) only clips paint and does
    // not affect hit testing; ShapeInput (2) is the pointer hit region.
    internal const int ShapeBounding = 0, ShapeClip = 1, ShapeInput = 2;

    private void ShapeSubtree(nint window, XShapeRectangle[] bounding, XShapeRectangle[] input, int depth = 0)
    {
        if (window == 0 || depth > 4) return;
        XShapeCombineRectangles(_clipDisplay, window, ShapeBounding, 0, 0,
            bounding, bounding.Length, 0 /* ShapeSet */, 0 /* Unsorted */);
        XShapeCombineRectangles(_clipDisplay, window, ShapeInput, 0, 0,
            input, input.Length, 0 /* ShapeSet */, 0 /* Unsorted */);
        if (XQueryTreeForClip(_clipDisplay, window, out _, out _, out var children, out var count) == 0 || children == 0)
            return;
        try
        {
            var handles = new nint[(int)Math.Min(count, 32)];
            System.Runtime.InteropServices.Marshal.Copy(children, handles, 0, handles.Length);
            foreach (var child in handles) ShapeSubtree(child, bounding, input, depth + 1);
        }
        finally { XFreeForClip(children); }
    }

    private nint GetClipParent(nint window)
    {
        var result = XQueryTreeForClip(_clipDisplay, window, out _, out var parent, out var children, out _);
        if (children != 0) XFreeForClip(children);
        return result == 0 ? 0 : parent;
    }

    private void CloseNativeClip()
    {
        if (_clipDisplay != 0) { XCloseDisplayForClip(_clipDisplay); _clipDisplay = 0; }
        _clippedHolder = 0; _lastShapeRects = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct XShapeRectangle(short x, short y, ushort width, ushort height)
    {
        internal readonly short X = x, Y = y;
        internal readonly ushort Width = width, Height = height;
    }
    [DllImport("libX11.so.6", EntryPoint = "XOpenDisplay")] private static extern nint XOpenDisplayForClip(nint display);
    [DllImport("libX11.so.6", EntryPoint = "XCloseDisplay")] private static extern int XCloseDisplayForClip(nint display);
    [DllImport("libX11.so.6", EntryPoint = "XQueryTree")] private static extern int XQueryTreeForClip(nint display, nint window,
        out nint root, out nint parent, out nint children, out uint count);
    [DllImport("libX11.so.6", EntryPoint = "XFree")] private static extern int XFreeForClip(nint value);
    [DllImport("libX11.so.6", EntryPoint = "XFlush")] private static extern int XFlushForClip(nint display);
    [DllImport("libX11.so.6", EntryPoint = "XMapWindow")] private static extern int XMapWindowForClip(nint display, nint window);
    [DllImport("libX11.so.6", EntryPoint = "XUnmapWindow")] private static extern int XUnmapWindowForClip(nint display, nint window);
    [DllImport("libX11.so.6", EntryPoint = "XRaiseWindow")] private static extern int XRaiseWindowForClip(nint display, nint window);
    [DllImport("libXext.so.6")] private static extern int XShapeQueryExtension(nint display, out int eventBase, out int errorBase);
    [DllImport("libXext.so.6")] private static extern void XShapeCombineRectangles(nint display, nint window, int kind,
        int xOffset, int yOffset, [In] XShapeRectangle[] rectangles, int count, int operation, int ordering);

    private void Release(RunLease lease)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!ReferenceEquals(_run, lease)) return;
        if (lease.Attachment?.IsProcessAlive == true)
            throw new InvalidOperationException("The owned game must exit before its native attachment lease is released.");
        lease.Attachment?.Dispose();
        _run = null;
        if (_pendingDestroy is { } retired)
        {
            _pendingDestroy = null;
            base.DestroyNativeControlCore(retired);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopObservingHomeReview()
    {
        _homeReviewVisibility?.Dispose();
        _homeReviewVisibility = null;
        // Call only after detachment or disposal, so clearing a bit cannot
        // remap a retired holder or affect a different Window.
        SetSurfaceOccluded(SurfaceOcclusionReason.HomeApproval, false);
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed) return;
        if (_run is not null) throw new InvalidOperationException("Observe the owned game's exit before disposing its embedded window.");
        _disposed = true;
        StopObservingHomeReview();
        CloseNativeClip();
        // NativeControlHost retains the handle until visual detachment; destroying
        // it here would leave its live platform attachment with a stale handle.
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class RunLease(GodotEmbeddedGameHost owner, IPlatformHandle handle) : IDisposable
    {
        private GodotEmbeddedGameHost? _owner = owner;
        internal IPlatformHandle Handle { get; } = handle;
        internal X11Attachment? Attachment { get; set; }
        public void Dispose()
        {
            if (_owner is not { } current) return;
            current.Release(this);
            _owner = null;
        }
    }

    /// <summary>All calls stay on the UI thread, matching NativeControlHost's native lifetime.</summary>
    internal sealed class X11Attachment : IDisposable
    {
        private readonly GodotOwnedProcess _identity;
        private readonly Process _process;
        private readonly nint _host;
        private readonly Action<EditorKeyShortcutEventArgs>? _onEditorKey;
        private nint _display, _pidAtom, _child;
        private bool _editorKeysGrabbed, _disposed;
        private readonly Dictionary<int, Key> _grabbedKeycodes = [];
        private readonly Func<bool>? _freezeWatchdogArmed;
        private readonly Action? _onFreezeWedged;
        private readonly Func<bool>? _escapeGrabArmed;
        private readonly Func<nint>? _topWindowProvider;
        private int _maximiseKeycode, _escapeKeycode, _probeTick, _frozenReadings;
        private bool _topEscapeGrabbed;
        private nint _topWindow;
        private readonly byte[] _eventBuffer = new byte[256];
        private DispatcherTimer? _keyTimer;
        private nint _previousErrorHandler;
        // Keep the delegate rooted for the connection's lifetime; Xlib calls
        // it for asynchronous errors (e.g. another client already grabbed a
        // shortcut), which must not kill the host process. Errors from other
        // connections (Avalonia's display shares this process-global handler)
        // are chained to the previously installed handler.
        private readonly XErrorHandler _errorHandler;
        private delegate int XErrorHandler(nint display, nint errorEvent);
        public bool IsAttached => _child != 0 && _display != 0;
        public bool IsProcessAlive
        {
            get
            {
                try { return !_process.HasExited && _process.StartTime.ToUniversalTime().Ticks == _identity.StartTimeUtcTicks; }
                catch (InvalidOperationException) { return false; }
            }
        }

        internal X11Attachment(GodotOwnedProcess identity, nint host,
            Action<EditorKeyShortcutEventArgs>? onEditorKey = null,
            Func<bool>? freezeWatchdogArmed = null, Action? onFreezeWedged = null,
            Func<bool>? escapeGrabArmed = null, Func<nint>? topWindowProvider = null)
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Native game attachment currently requires X11.");
            _identity = identity; _host = host; _onEditorKey = onEditorKey;
            _freezeWatchdogArmed = freezeWatchdogArmed; _onFreezeWedged = onFreezeWedged;
            _escapeGrabArmed = escapeGrabArmed; _topWindowProvider = topWindowProvider;
            _errorHandler = (display, errorEvent) =>
            {
                if (display == _display || _previousErrorHandler == 0) return 0;
                try { return Marshal.GetDelegateForFunctionPointer<XErrorHandler>(_previousErrorHandler)(display, errorEvent); }
                catch (Exception) { return 0; }
            };
            _process = Process.GetProcessById(identity.ProcessId);
            try
            {
                DemandProcess();
                _display = XOpenDisplay(0);
                if (_display == 0) throw new InvalidOperationException("The native X11 connection could not be opened.");
                _previousErrorHandler = XSetErrorHandler(Marshal.GetFunctionPointerForDelegate(_errorHandler));
                _pidAtom = XInternAtom(_display, "_NET_WM_PID", false);
                if (_pidAtom == 0) throw new InvalidOperationException("The native process identity property is unavailable.");
            }
            catch { Dispose(); throw; }
        }

        internal bool TryAttach(int width, int height)
        {
            DemandProcess();
            if (_display == 0) throw new ObjectDisposedException(nameof(X11Attachment));
            // With --wid the installed engine still initially owns a root window.
            // Search a bounded root tree and adopt only its exact PID, never by title.
            var root = XDefaultRootWindow(_display);
            var queue = new Queue<(nint Window, int Depth)>();
            // --wid can already have placed the renderer several levels below
            // the WM frame and the Avalonia holder. Search our exact host
            // directly, independently of the bounded root-tree fallback.
            queue.Enqueue((_host, 0));
            queue.Enqueue((root, 0));
            var seen = new HashSet<nint>();
            var visited = 0;
            while (queue.Count > 0 && visited++ < 4096)
            {
                var (window, depth) = queue.Dequeue();
                if (!seen.Add(window)) continue;
                if (window != root && window != _host && Pid(window) == _identity.ProcessId)
                {
                    DemandProcess();
                    // Reparenting an already embedded OpenGL window can
                    // disrupt its renderer. Adopt it in place when possible.
                    if (Parent(window) != _host)
                        XReparentWindow(_display, window, _host, 0, 0);
                    XMoveResizeWindow(_display, window, 0, 0, (uint)width, (uint)height);
                    XMapWindow(_display, window);
                    XSync(_display, false);
                    if (Parent(window) != _host || Pid(window) != _identity.ProcessId)
                        throw new InvalidOperationException("The owned game window did not attach to the requested native viewport.");
                    _child = window;
                    GrabEditorKeys();
                    Resize(width, height);
                    return true;
                }
                if (depth >= 3) continue;
                foreach (var child in Children(window))
                {
                    if (queue.Count + visited >= 4096) break;
                    queue.Enqueue((child, depth + 1));
                }
            }
            return false;
        }

        internal void Resize(int width, int height)
        {
            DemandAttached();
            XMoveResizeWindow(_display, _child, 0, 0, (uint)width, (uint)height);
            XSync(_display, false);
            if (XGetGeometry(_display, _child, out _, out _, out _, out var actualWidth, out var actualHeight, out _, out _) == 0
                || actualWidth != (uint)width || actualHeight != (uint)height)
                throw new InvalidOperationException("The embedded game did not resize with its native viewport.");
        }

        /// <summary>Passively grab the editor shortcuts (F5 play/pause, F6
        /// restart, Escape exit preview) on the host window so they reach
        /// the Games page even while the embedded game child holds keyboard
        /// focus. The grab is scoped to this attachment's lifetime; gameplay
        /// keys are untouched. Grab failures (another client owns the key)
        /// are swallowed via the connection error handler.
        /// The grab alone is not enough: grabbed KeyPress events are queued
        /// on THIS attachment's X connection, which Avalonia never reads.
        /// PollEditorKeys (UI thread, matching this class's confinement)
        /// drains that queue and forwards each grabbed key to the page.</summary>
        private void GrabEditorKeys()
        {
            if (_editorKeysGrabbed || _display == 0 || _host == 0 || _onEditorKey is null) return;
            foreach (var (keysym, key) in new (nint, Key)[] { (0xFFC2, Key.F5), (0xFFC3, Key.F6), (0xFF1B, Key.Escape) })
            {
                var keycode = XKeysymToKeycode(_display, keysym);
                if (keycode == 0) continue;
                XGrabKey(_display, keycode, 32768 /* AnyModifier */, _host, true, 0, 0);
                _grabbedKeycodes[keycode] = key;
                if (key == Key.Escape) _escapeKeycode = keycode;
            }
            // The maximise toggle advertises Ctrl+Shift+M; grab M with exactly
            // those modifiers so plain gameplay M typing is untouched.
            var maximisedKeycode = XKeysymToKeycode(_display, 0x6D /* m */);
            if (maximisedKeycode != 0 && !_grabbedKeycodes.ContainsKey(maximisedKeycode))
            {
                XGrabKey(_display, maximisedKeycode, 5 /* ShiftMask|ControlMask */, _host, true, 0, 0);
                _maximiseKeycode = maximisedKeycode;
            }
            XSync(_display, false);
            _editorKeysGrabbed = true;
            if (IntPtr.Size == 8)
            {
                _keyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                _keyTimer.Tick += (_, _) => PollEditorKeys();
                _keyTimer.Start();
            }
        }

        /// <summary>Drain grabbed KeyPress events from this connection.
        /// XKeyEvent layout (LP64, Xlib.h): type@0, state@80, keycode@84;
        /// KeyPress is event type 2. Runs only on the UI thread.</summary>
        /// <summary>Grab Escape on the top-level window only while the page
        /// arms it (maximised authoring). The same connection already holds
        /// the holder grab, so the server delivers a grabbed Escape once and
        /// the poll forwards it exactly once. Released as soon as the page
        /// disarms, so no other surface loses Escape to this attachment.</summary>
        private void ManageMaximisedEscapeGrab()
        {
            var want = _escapeGrabArmed?.Invoke() == true && _escapeKeycode != 0 && _onEditorKey is not null;
            if (want && !_topEscapeGrabbed)
            {
                _topWindow = _topWindowProvider?.Invoke() ?? 0;
                if (_topWindow == 0) _topWindow = TopLevelWindow();
                if (_topWindow != 0)
                {
                    XGrabKey(_display, _escapeKeycode, 32768 /* AnyModifier */, _topWindow, true, 0, 0);
                    XSync(_display, false);
                    _topEscapeGrabbed = true;
                }
            }
            else if (!want && _topEscapeGrabbed)
            {
                XUngrabKey(_display, _escapeKeycode, 32768 /* AnyModifier */, _topWindow);
                XSync(_display, false);
                _topEscapeGrabbed = false;
                _topWindow = 0;
            }
        }

        private nint TopLevelWindow()
        {
            var root = XDefaultRootWindow(_display);
            var window = _host;
            for (var depth = 0; window != 0 && depth < 8; depth++)
            {
                var parent = Parent(window);
                if (parent == 0 || parent == root) return parent == root ? window : 0;
                window = parent;
            }
            return 0;
        }

        private void PollEditorKeys()
        {
            if (_disposed || _display == 0) return;
            ManageMaximisedEscapeGrab();
            if (++_probeTick % 5 == 0) ProbePointerFreeze();
            if (_disposed || _display == 0) return;
            while (XPending(_display) > 0)
            {
                XNextEvent(_display, _eventBuffer);
                if (BitConverter.ToInt32(_eventBuffer, 0) != 2 /* KeyPress */) continue;
                var keycode = BitConverter.ToUInt32(_eventBuffer, 84);
                var state = BitConverter.ToUInt32(_eventBuffer, 80);
                var shift = (state & 1) != 0 /* ShiftMask */;
                var control = (state & 4) != 0 /* ControlMask */;
                if ((int)keycode == _maximiseKeycode && _maximiseKeycode != 0 && control && shift)
                {
                    _onEditorKey?.Invoke(new EditorKeyShortcutEventArgs(Key.M, true, true));
                    if (_disposed || _display == 0) return;
                    continue;
                }
                if (!_grabbedKeycodes.TryGetValue((int)keycode, out var key)) continue;
                _onEditorKey?.Invoke(new EditorKeyShortcutEventArgs(key, shift, control));
                if (_disposed || _display == 0) return;
            }
        }

        /// <summary>Probe for a pointer grab wedged by the engine process. The
        /// probe grab is instant and holds no event mask. Failures score +1
        /// and successful thaws score −1 (see
        /// <see cref="GodotEmbeddedGameHost.NextPointerFreezeScore"/>); at the
        /// threshold the release is lost and every later pointer event
        /// app-wide is starved, so stop the wedged renderer through the same
        /// StopRequested route a failed resize uses and let the page restart it.
        /// Each probe uses a fresh X connection on the root window: grabbing
        /// from this long-lived attachment connection spuriously succeeds
        /// during a real engine wedge (observed live), and the holder handle
        /// captured at attach time can go stale when the holder is recreated.</summary>
        private void ProbePointerFreeze()
        {
            if (_freezeWatchdogArmed?.Invoke() != true || _onFreezeWedged is null || _disposed || _display == 0)
            { _frozenReadings = 0; return; }
            var probeDisplay = XOpenDisplay(0);
            if (probeDisplay == 0)
            { _frozenReadings = GodotEmbeddedGameHost.NextPointerFreezeScore(_frozenReadings, false); return; }
            try
            {
                var status = XGrabPointer(probeDisplay, XDefaultRootWindow(probeDisplay), true, 0, 0, 0, 0, 0, 0);
                if (status == 0 /* GrabSuccess */)
                {
                    XUngrabPointer(probeDisplay, 0);
                    XSync(probeDisplay, false);
                }
                // GrabFrozen (4) is reported for the engine's wedged passive
                // grab; AlreadyGrabbed (1) for a sync grab held outright.
                _frozenReadings = GodotEmbeddedGameHost.NextPointerFreezeScore(
                    _frozenReadings, status is 1 or 4);
            }
            finally { XCloseDisplay(probeDisplay); }
            if (!GodotEmbeddedGameHost.ShouldStopForPointerFreeze(true, _frozenReadings)) return;
            _frozenReadings = 0;
            _onFreezeWedged();
        }

        private void UngrabEditorKeys()
        {
            if (_topEscapeGrabbed && _display != 0 && _topWindow != 0 && _escapeKeycode != 0)
            {
                XUngrabKey(_display, _escapeKeycode, 32768 /* AnyModifier */, _topWindow);
                _topEscapeGrabbed = false;
                _topWindow = 0;
            }
            _keyTimer?.Stop();
            _keyTimer = null;
            if (!_editorKeysGrabbed || _display == 0) return;
            foreach (var keycode in _grabbedKeycodes.Keys)
                XUngrabKey(_display, keycode, 32768 /* AnyModifier */, _host);
            _grabbedKeycodes.Clear();
            XSync(_display, false);
            _editorKeysGrabbed = false;
        }

        internal void Focus()
        {
            DemandAttached();
            XSetInputFocus(_display, _child, 2 /* RevertToParent */, 0 /* CurrentTime */);
            XFlush(_display);
        }

        private void DemandProcess()
        {
            if (!IsProcessAlive) throw new InvalidOperationException("The exact owned game process exited or changed identity before attachment.");
        }
        private void DemandAttached()
        {
            DemandProcess();
            if (!IsAttached || Parent(_child) != _host || Pid(_child) != _identity.ProcessId)
                throw new InvalidOperationException("The exact owned native game attachment is no longer current.");
        }
        private int Pid(nint window)
        {
            var result = XGetWindowProperty(_display, window, _pidAtom, 0, 1, false, 6 /* XA_CARDINAL */,
                out var type, out var format, out var count, out _, out var data);
            try
            {
                if (result != 0 || type != 6 || format != 32 || count == 0 || data == 0) return 0;
                // Xlib expands format-32 properties into native unsigned longs.
                return unchecked((int)Marshal.ReadIntPtr(data).ToInt64());
            }
            finally { if (data != 0) XFree(data); }
        }
        private nint Parent(nint window)
        {
            var result = XQueryTree(_display, window, out _, out var parent, out var children, out _);
            if (children != 0) XFree(children);
            return result == 0 ? 0 : parent;
        }
        private nint[] Children(nint window)
        {
            var result = XQueryTree(_display, window, out _, out _, out var children, out var count);
            try
            {
                if (result == 0 || children == 0) return [];
                var length = (int)Math.Min(count, 4096U);
                var found = new nint[length];
                for (var i = 0; i < length; i++) found[i] = Marshal.ReadIntPtr(children, i * IntPtr.Size);
                return found;
            }
            finally { if (children != 0) XFree(children); }
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { UngrabEditorKeys(); }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { }
            if (_display != 0)
            {
                XSetErrorHandler(_previousErrorHandler);
                XCloseDisplay(_display); _display = 0;
            }
            _child = 0;
            _process.Dispose();
        }

        [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint displayName);
        [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
        [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint display);
        [DllImport("libX11.so.6", CharSet = CharSet.Ansi)] private static extern nint XInternAtom(nint display, string name, bool onlyIfExists);
        [DllImport("libX11.so.6")] private static extern int XGetWindowProperty(nint display, nint window, nint property,
            nint offset, nint length, bool delete, nint requestedType, out nint actualType, out int actualFormat,
            out nuint count, out nuint bytesAfter, out nint propertyData);
        [DllImport("libX11.so.6")] private static extern int XQueryTree(nint display, nint window, out nint root,
            out nint parent, out nint children, out uint count);
        [DllImport("libX11.so.6")] private static extern int XReparentWindow(nint display, nint window, nint parent, int x, int y);
        [DllImport("libX11.so.6")] private static extern int XMoveResizeWindow(nint display, nint window, int x, int y, uint width, uint height);
        [DllImport("libX11.so.6")] private static extern int XGetGeometry(nint display, nint drawable, out nint root,
            out int x, out int y, out uint width, out uint height, out uint borderWidth, out uint depth);
        [DllImport("libX11.so.6")] private static extern int XMapWindow(nint display, nint window);
        [DllImport("libX11.so.6")] private static extern int XSetInputFocus(nint display, nint window, int revertTo, nint time);
        [DllImport("libX11.so.6")] private static extern int XSync(nint display, bool discard);
        [DllImport("libX11.so.6")] private static extern int XFlush(nint display);
        [DllImport("libX11.so.6")] private static extern nint XSetErrorHandler(nint handler);
        [DllImport("libX11.so.6")] private static extern int XKeysymToKeycode(nint display, nint keysym);
        [DllImport("libX11.so.6")] private static extern int XGrabKey(nint display, int keycode, uint modifiers, nint grabWindow,
            bool ownerEvents, int pointerMode, int keyboardMode);
        [DllImport("libX11.so.6")] private static extern int XGrabPointer(nint display, nint grabWindow,
            bool ownerEvents, uint eventMask, int pointerMode, int keyboardMode, nint confineTo, nint cursor, nint time);
        [DllImport("libX11.so.6")] private static extern int XUngrabPointer(nint display, nint time);
        [DllImport("libX11.so.6")] private static extern int XUngrabKey(nint display, int keycode, uint modifiers, nint grabWindow);
        [DllImport("libX11.so.6")] private static extern int XPending(nint display);
        [DllImport("libX11.so.6")] private static extern int XNextEvent(nint display, byte[] eventBuffer);
        [DllImport("libX11.so.6")] private static extern int XFree(nint data);
    }
}
