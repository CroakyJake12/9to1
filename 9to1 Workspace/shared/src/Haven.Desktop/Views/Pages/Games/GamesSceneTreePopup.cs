using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using PopupPositioning = Avalonia.Controls.Primitives.PopupPositioning;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>
/// Presents the authored Scene Tree while the embedded engine's raised native child owns the
/// viewport area.
/// </summary>
/// <remarks>
/// The engine renders into a real child window, so page content painted over that region is
/// covered rather than shown, and the previous workaround (removing the native surface while a
/// CUI modal was open) cannot be used for a panel that must stay live beside the game. This
/// host re-parents the SAME authored hierarchy host — never a copy — into a real
/// <see cref="Popup"/>. Native hosting is retained because the owning window has child-window
/// airspace (<see cref="CuiPopupPresentation.PreferOverlayHost"/> is false there), so the
/// floating tree is a genuine platform surface rather than an in-page overlay.
/// The authored list, search and add handlers stay attached to that one control, so pinning,
/// dismissal and the header drag are independent of the docked presentation and no duplicate
/// model is introduced. Showing is idempotent; dismissal restores the very same authored host
/// to the grid cell it came from.
/// </remarks>
internal sealed class GamesSceneTreePopup : IDisposable
{
    private const double EdgeMargin = 10;

    private readonly Control _host;
    private readonly Control _header;
    private readonly Control _anchor;
    private readonly Control? _toggle;
    private readonly Func<bool> _isPinned;
    private readonly Action<string> _sideChanged;
    private readonly Action? _dismissed;
    private readonly Border _frame;
    private readonly Popup _popup;
    private readonly EventHandler<PointerPressedEventArgs> _ownerPointerPressed;
    private readonly EventHandler<KeyEventArgs> _keyDown;
    private readonly EventHandler<PointerPressedEventArgs> _headerPointerPressed;
    private readonly EventHandler<PointerEventArgs> _headerPointerMoved;
    private readonly EventHandler<PointerReleasedEventArgs> _headerPointerReleased;
    private Control? _dock;
    private int _dockIndex;
    private TopLevel? _owner;
    private PopupRoot? _nativeSurface;
    private (PixelRect Bounds, int Radius)? _lastClip;
    private IInputElement? _restoreFocus;
    private IPointer? _dragPointer;
    private PixelPoint _dragOrigin;
    private double _dragStartX, _dragStartY;
    private double _width = 240;
    private readonly List<Visual> _visibilityLineage = [];
    private bool _requested, _open, _dismissing, _disposed, _visibilityUpdatePending, _anchorDeparted, _openFailed;

    /// <summary>The authored hierarchy host this presentation moves. It is the same instance
    /// the docked layout shows, so selection, search and rows are shared, not duplicated.</summary>
    public GamesSceneTreePopup(Control host, Control header, Control anchor,
        Func<bool> isPinned, Action<string> sideChanged, Control? toggle = null, Action? dismissed = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _header = header ?? throw new ArgumentNullException(nameof(header));
        _anchor = anchor ?? throw new ArgumentNullException(nameof(anchor));
        _toggle = toggle;
        _isPinned = isPinned ?? throw new ArgumentNullException(nameof(isPinned));
        _sideChanged = sideChanged ?? throw new ArgumentNullException(nameof(sideChanged));
        _dismissed = dismissed is null ? null : () => dismissed();
        _ownerPointerPressed = OnOwnerPointerPressed;
        _keyDown = OnKeyDown;
        _headerPointerPressed = OnHeaderPointerPressed;
        _headerPointerMoved = OnHeaderPointerMoved;
        _headerPointerReleased = OnHeaderPointerReleased;
        _frame = new Border { ClipToBounds = true };
        // The viewport already provides depth. Keep the panel opaque, rounded, and free
        // of a surrounding shadow reserve so a native X11 surface cannot show a hard matte.
        _frame.Bind(Border.BackgroundProperty, anchor.GetResourceObservable("CuiPopupSurfaceBrush"));
        _frame.Bind(Border.BorderBrushProperty, anchor.GetResourceObservable("CuiPopupBorderBrush"));
        _frame.Bind(Border.CornerRadiusProperty, anchor.GetResourceObservable("CuiPopupRadius"));
        _frame.Bind(Border.BorderThicknessProperty, anchor.GetResourceObservable("CuiControlBorderWidth"));
        _popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupPositioning.PopupAnchor.TopLeft,
            // BottomRight gravity keeps the panel's top-left exactly at the solved offset.
            PlacementGravity = PopupPositioning.PopupGravity.BottomRight,
            PlacementConstraintAdjustment = PopupPositioning.PopupPositionerConstraintAdjustment.None,
            IsLightDismissEnabled = false,
            WindowManagerAddShadowHint = false,
            // The owner window hosts the raised engine child, so a same-window overlay would
            // be covered by it. The floating tree is therefore a real native popup surface.
            ShouldUseOverlayLayer = false,
            PreferNativeAboveChild = true,
            Child = _frame,
        };
        CuiPopupPresentation.RequestTransparency(_popup);
        _popup.BeforeShow += OnNativeBeforeShow;
        _popup.Closed += OnNativeClosed;
        _frame.AddHandler(InputElement.PointerPressedEvent, FocusNativePopup, RoutingStrategies.Tunnel);
        _frame.AddHandler(InputElement.KeyDownEvent, _keyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        _header.AddHandler(InputElement.PointerPressedEvent, _headerPointerPressed, RoutingStrategies.Tunnel);
        _header.AddHandler(InputElement.PointerMovedEvent, _headerPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _header.AddHandler(InputElement.PointerReleasedEvent, _headerPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        _header.PointerCaptureLost += OnHeaderCaptureLost;
        _anchor.SizeChanged += OnAnchorSizeChanged;
        if (_anchor.IsAttachedToVisualTree()) ObserveVisibilityLineage();
        _anchor.AttachedToVisualTree += OnAnchorAttached;
        _anchor.DetachedFromVisualTree += OnAnchorDetached;
        _header.Cursor = new Cursor(StandardCursorType.SizeAll);
    }

    /// <summary>Whether the floating presentation currently owns the authored host.</summary>
    public bool IsOpen => _open;

    /// <summary>The authored hierarchy host this presentation moves. It is the same instance
    /// the docked layout shows, so selection, search and rows are shared, not duplicated.</summary>
    public Control Host => _host;

    /// <summary>Where the floating tree currently sits against the viewport.</summary>
    public string Side { get; private set; } = "left";

    /// <summary>True once the native popup surface refused to open (for example
    /// over the embedded engine child). The host has been restored to its dock
    /// cell and Show stays a no-op until the anchor re-attaches, so the page
    /// can fall back to the docked presentation instead of stranding the
    /// authored tree inside a popup frame nobody can see.</summary>
    public bool OpenFailed => _openFailed;

    /// <summary>Show the authored Scene Tree over the live viewport, at the resolved side and
    /// size. Repeated calls reposition the SAME host without re-parenting it.</summary>
    public void Show(string side, double width)
    {
        if (_disposed || _openFailed) return;
        Side = string.Equals(side, "right", StringComparison.Ordinal) ? "right" : "left";
        _width = Math.Clamp(width, 210, 420);
        _requested = true;
        if (!AnchorCanShow) return;
        if (!_open) Open(focus: true);
        else
        {
            // The page can present before this control is attached. Attach the owner-window
            // dismissal handler as soon as the window exists, then keep placing the panel.
            AttachOwnerHandler();
            Place();
            TryOpen();
        }
    }

    private bool AnchorCanShow => _anchor.IsEffectivelyVisible && _anchor.IsAttachedToVisualTree()
        && TopLevel.GetTopLevel(_anchor) is not null;

    private void ObserveVisibilityLineage()
    {
        ClearVisibilityLineage();
        foreach (var visual in _anchor.GetVisualAncestors().Prepend(_anchor))
        {
            _visibilityLineage.Add(visual);
            visual.PropertyChanged += OnAncestorVisibilityChanged;
        }
    }

    private void ClearVisibilityLineage()
    {
        foreach (var visual in _visibilityLineage) visual.PropertyChanged -= OnAncestorVisibilityChanged;
        _visibilityLineage.Clear();
    }

    private void OnAncestorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty) ScheduleVisibilityReconciliation();
    }

    private void OnAnchorAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // A fresh attachment is a new presentation context: a popup surface
        // that refused over the previous host/child arrangement may open now.
        _openFailed = false;
        ObserveVisibilityLineage();
        ScheduleVisibilityReconciliation();
    }

    private void OnAnchorDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        ClearVisibilityLineage();
        _anchorDeparted = true;
        ScheduleVisibilityReconciliation();
    }

    private void ScheduleVisibilityReconciliation()
    {
        if (_visibilityUpdatePending || _disposed) return;
        _visibilityUpdatePending = true;
        // Let Avalonia finish its visibility or detach cascade before
        // reparenting the authored panel; do it before the next render.
        Dispatcher.UIThread.Post(() =>
        {
            _visibilityUpdatePending = false;
            if (_disposed) return;
            if (_anchorDeparted || !AnchorCanShow) DismissCore(restoreFocus: false);
            _anchorDeparted = false;
            if (!_openFailed && _requested && !_open && AnchorCanShow) Open(focus: false);
        }, DispatcherPriority.Send);
    }

    /// <summary>Open the real surface once the anchor is in a window. Presenting before the
    /// page is attached must not leave the tree silently closed for the rest of the session.</summary>
    private void TryOpen()
    {
        if (!_open || _popup.IsOpen) return;
        if (TopLevel.GetTopLevel(_anchor) is null)
        {
            // Retry from the anchor's own layout pass; it is the first point at which the
            // page is genuinely in a window. Subscribed once and removed on success.
            _anchor.LayoutUpdated -= OnAnchorLayoutUpdated;
            _anchor.LayoutUpdated += OnAnchorLayoutUpdated;
            return;
        }
        _anchor.LayoutUpdated -= OnAnchorLayoutUpdated;
        TryOpenPopup();
    }

    private void OnAnchorLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_open || _popup.IsOpen)
        {
            _anchor.LayoutUpdated -= OnAnchorLayoutUpdated;
            return;
        }
        if (TopLevel.GetTopLevel(_anchor) is null) return;
        _anchor.LayoutUpdated -= OnAnchorLayoutUpdated;
        TryOpenPopup();
    }

    /// <summary>Open the native popup surface, latching failure instead of
    /// stranding the authored host inside the popup frame: a refused open
    /// (native child airspace can refuse it) restores the host to its dock
    /// cell and reports OpenFailed so the page falls back to docked.</summary>
    private void TryOpenPopup()
    {
        try { _popup.Open(); }
        catch (Exception)
        {
            _openFailed = true;
            DismissCore(restoreFocus: false);
        }
    }

    /// <summary>Close the floating tree and restore the SAME authored host to its grid cell.
    /// The page calls this when authoring ends or the owner hides the pane; it never rewrites
    /// the owner's launcher preference.</summary>
    public void Dismiss()
    {
        _requested = false;
        DismissCore(restoreFocus: AnchorCanShow);
    }

    private bool DismissCore(bool restoreFocus)
    {
        if (!_open || _dismissing) return false;
        _dismissing = true;
        try
        {
            _open = false;
            DetachOwnerHandler();
            _anchor.LayoutUpdated -= OnAnchorLayoutUpdated;
            if (_popup.IsOpen) _popup.Close();
            MoveBackToDock();
            if (restoreFocus) RestoreFocus();
            return true;
        }
        finally { _dismissing = false; }
    }

    private void DismissFromOwner(bool restoreFocus)
    {
        _requested = false;
        if (!DismissCore(restoreFocus)) return;
        // A genuine outside click or Escape closed the panel: turn its launcher off so the next
        // ordinary presentation does not immediately reopen what the owner just dismissed.
        _dismissed?.Invoke();
    }

    /// <summary>Re-resolve the panel's bounds after a viewport resize or a preference change.</summary>
    public void Refresh(string side, double width)
    {
        if (!_open) return;
        Side = string.Equals(side, "right", StringComparison.Ordinal) ? "right" : "left";
        _width = Math.Clamp(width, 210, 420);
        Place();
    }

    /// <summary>Whether a pointer press landed outside the floating tree. A pinned tree keeps
    /// its position and its input; an unpinned one is dismissed by the same click.</summary>
    public bool IsOutside(Control? source)
    {
        if (!_open || source is null) return false;
        return !_frame.IsVisualAncestorOf(source) && !ReferenceEquals(source, _frame);
    }

    private void Open(bool focus)
    {
        // The authored panel lives in a CUI cell (a Border) in the real page and in a Grid in
        // the focused tests. Detach from the actual visual slot first: setting the popup
        // frame's child alone would leave the panel in the old slot's visual collection too.
        var slot = _host.GetVisualParent() as Control;
        _dock = slot;
        _dockIndex = slot is Panel panel ? Math.Max(0, panel.Children.IndexOf(_host)) : 0;
        Detach(slot, _host);
        _frame.Child = _host;
        _open = true;
        AttachOwnerHandler();
        Place();
        TryOpen();
        if (!focus) return;
        // Keyboard navigation starts in the tree's own search field, so opening the panel is
        // immediately usable by typing and Escape still reaches this host.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_open || _disposed) return;
            var search = _host.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => box.Name == "games-hierarchy-search");
            if (search is { IsEffectivelyVisible: true, Focusable: true })
                search.Focus(NavigationMethod.Pointer);
            else _host.Focus();
        });
    }

    private static void Detach(Control? owner, Control child)
    {
        switch (owner)
        {
            case Panel panel:
                panel.Children.Remove(child);
                break;
            case Decorator decorator when ReferenceEquals(decorator.Child, child):
                decorator.Child = null;
                break;
            case ContentControl content when ReferenceEquals(content.Content, child):
                content.Content = null;
                break;
        }
    }

    private void AttachOwnerHandler()
    {
        if (_owner is not null) return;
        _owner = TopLevel.GetTopLevel(_anchor);
        if (_owner is null) return;
        _owner.AddHandler(InputElement.PointerPressedEvent, _ownerPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        // The owner's focus at first presentation: closing or dismissing the tree returns
        // keyboard focus to the surface the owner was using before it opened.
        _restoreFocus ??= _owner.FocusManager?.GetFocusedElement();
    }

    private void Place()
    {
        if (_disposed) return;
        var anchorWidth = _anchor.Bounds.Width > 0 ? _anchor.Bounds.Width : BoundsFallbackWidth();
        var anchorHeight = _anchor.Bounds.Height > 0 ? _anchor.Bounds.Height : BoundsFallbackHeight();
        var box = ResolvePlacement(anchorWidth, anchorHeight, _width, _frame.Margin, Side == "right");
        _frame.Width = box.Width;
        _frame.MinWidth = Math.Min(210, box.Width);
        _frame.MaxHeight = box.Height;
        _popup.HorizontalOffset = box.X;
        _popup.VerticalOffset = box.Y;
    }

    private void FocusNativePopup(object? sender, PointerPressedEventArgs e)
    {
        if (_nativeSurface?.PlatformImpl is IPopupImpl native) native.TakeFocus();
    }

    private void OnNativeBeforeShow(object? sender, Popup.PopupBeforeShowEventArgs args)
    {
        if (args.Destination.TryGetPlatformHandle()?.HandleDescriptor != "XID") return;
        OnNativeClosed(sender, EventArgs.Empty);
        _nativeSurface = args.Destination;
        _nativeSurface.LayoutUpdated += UpdateNativeClip;
    }

    private void UpdateNativeClip(object? sender, EventArgs e)
    {
        if (_nativeSurface?.PlatformImpl is not IPopupImpl native || _frame.Bounds.Size == default
            || _frame.TranslatePoint(default, _nativeSurface) is not { } position) return;
        var scale = _nativeSurface.RenderScaling;
        var bounds = new PixelRect((int)Math.Round(position.X * scale), (int)Math.Round(position.Y * scale),
            (int)Math.Round(_frame.Bounds.Width * scale), (int)Math.Round(_frame.Bounds.Height * scale));
        var radius = (int)Math.Round(_frame.CornerRadius.TopLeft * scale);
        var clip = (bounds, radius);
        if (_lastClip != clip && native.TrySetRoundedClip(bounds, radius)) _lastClip = clip;
    }

    private void OnNativeClosed(object? sender, EventArgs e)
    {
        if (_nativeSurface is not null) _nativeSurface.LayoutUpdated -= UpdateNativeClip;
        _nativeSurface = null;
        _lastClip = null;
    }

    private void OnAnchorSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_open && _dragPointer is null) Place();
    }

    internal static Rect ResolvePlacement(double viewportWidth, double viewportHeight, double requestedWidth,
        Thickness shadowMargin, bool right)
    {
        // CUI's shadow reserve is outside the card: fit the whole X11 window,
        // not just the visible panel, so it never straddles a narrow editor.
        var chromeX = shadowMargin.Left + shadowMargin.Right;
        var chromeY = shadowMargin.Top + shadowMargin.Bottom;
        var width = Math.Min(requestedWidth, Math.Max(0, viewportWidth - 2 * EdgeMargin - chromeX));
        var height = Math.Max(0, viewportHeight - 2 * EdgeMargin - chromeY);
        return new Rect(right ? Math.Max(EdgeMargin, viewportWidth - width - chromeX - EdgeMargin) : EdgeMargin,
            EdgeMargin, width, height);
    }

    private double BoundsFallbackWidth() => _owner?.ClientSize.Width > 0 ? _owner.ClientSize.Width : 900;

    private double BoundsFallbackHeight() => _owner?.ClientSize.Height > 0 ? _owner.ClientSize.Height : 600;

    private void MoveBackToDock()
    {
        if (_dock is null) return;
        _frame.Child = null;
        _frame.Width = double.NaN;
        _frame.MaxHeight = double.PositiveInfinity;
        switch (_dock)
        {
            case Panel panel when !panel.Children.Contains(_host):
                panel.Children.Insert(Math.Min(_dockIndex, panel.Children.Count), _host);
                break;
            case Decorator decorator when !ReferenceEquals(decorator.Child, _host):
                decorator.Child = _host;
                break;
            case ContentControl content when !ReferenceEquals(content.Content, _host):
                content.Content = _host;
                break;
        }
    }

    private void RestoreFocus()
    {
        if (_restoreFocus is InputElement element && element.IsAttachedToVisualTree() && element.IsEffectivelyVisible)
            element.Focus();
        _restoreFocus = null;
    }

    private void DetachOwnerHandler()
    {
        _owner?.RemoveHandler(InputElement.PointerPressedEvent, _ownerPointerPressed);
        _owner = null;
    }

    /// <summary>The native child receives pointer input separately from Avalonia.</summary>
    public void OnViewportPointerDown()
    {
        if (!_isPinned()) DismissFromOwner(restoreFocus: false);
    }

    private void OnOwnerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_open || _isPinned() || _dismissing) return;
        // A press inside the popup's own surface is not an outside dismissal. The real popup
        // delivers its pointer input in a separate window, but an overlay fallback (and the
        // headless platform) routes through the owner, so check the surface explicitly.
        if (e.Source is Visual source && IsWithin(_frame, source)) return;
        // The Scene Tree launcher is a toggle: its own action closes and opens the panel, so
        // dismissing here too would make the click reopen what it just closed.
        if (_toggle is not null && e.Source is Visual opener && IsWithin(_toggle, opener)) return;
        // The click that dismisses is also the click the owner aimed at the canvas or a tool,
        // so do not restore the tree's old focus over the target's own focus.
        DismissFromOwner(restoreFocus: false);
    }

    private static bool IsWithin(Control ancestor, Visual source) =>
        ReferenceEquals(ancestor, source) || ancestor.IsVisualAncestorOf(source);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_open || e.Key != Key.Escape) return;
        e.Handled = true;
        // A pinned tree stays open until the owner unpins it; Escape only returns keyboard
        // focus to the owning surface instead of discarding a tree the owner is using.
        if (_isPinned()) RestoreFocus();
        else DismissFromOwner(restoreFocus: true);
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_open || !e.GetCurrentPoint(_header).Properties.IsLeftButtonPressed) return;
        // The header's own buttons keep their command press; dragging starts from the
        // remaining header surface, which is the drag affordance the owner asked for.
        if (e.Source is Visual source && IsCommandControl(source)) return;
        _dragPointer = e.Pointer;
        _dragOrigin = _header.PointToScreen(e.GetPosition(_header));
        _dragStartX = _popup.HorizontalOffset;
        _dragStartY = _popup.VerticalOffset;
        e.Pointer.Capture(_header);
        e.Handled = true;
    }

    private static bool IsCommandControl(Visual source)
    {
        Visual? current = source;
        while (current is not null)
        {
            if (current is Button button) return button.Name != "games-scene-tree-drag";
            if (current is ToggleButton) return true;
            current = current.GetVisualParent();
        }
        return false;
    }

    private void OnHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_open || _dragPointer is null || !ReferenceEquals(e.Pointer, _dragPointer)) return;
        if (TopLevel.GetTopLevel(_header) is not { } surface) return;
        // Screen coordinates stay stable while the popup moves under the pointer.
        var point = _header.PointToScreen(e.GetPosition(_header));
        var scale = Math.Max(.01, _owner?.RenderScaling ?? surface.RenderScaling);
        var margin = _frame.Margin;
        var maxX = Math.Max(0, _anchor.Bounds.Width - _frame.Width - margin.Left - margin.Right);
        var maxY = Math.Max(0, _anchor.Bounds.Height - _frame.Bounds.Height - margin.Top - margin.Bottom);
        _popup.HorizontalOffset = Math.Clamp(_dragStartX + (point.X - _dragOrigin.X) / scale, 0, maxX);
        _popup.VerticalOffset = Math.Clamp(_dragStartY + (point.Y - _dragOrigin.Y) / scale, 0, maxY);
        e.Handled = true;
    }

    private void OnHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragPointer is null || !ReferenceEquals(e.Pointer, _dragPointer)) return;
        _dragPointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (!_open) return;
        // Only the header positions the panel: release snaps it to the nearer side of the
        // viewport, and the chosen side is what the page remembers for the next open.
        var anchorWidth = _anchor.Bounds.Width > 0 ? _anchor.Bounds.Width : BoundsFallbackWidth();
        var centre = _popup.HorizontalOffset + _frame.Width / 2;
        Side = centre <= anchorWidth / 2 ? "left" : "right";
        Place();
        _sideChanged(Side);
    }

    private void OnHeaderCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _dragPointer = null;

    public void Dispose()
    {
        if (_disposed) return;
        Dismiss();
        _disposed = true;
        _popup.BeforeShow -= OnNativeBeforeShow;
        _popup.Closed -= OnNativeClosed;
        OnNativeClosed(null, EventArgs.Empty);
        _frame.RemoveHandler(InputElement.PointerPressedEvent, FocusNativePopup);
        _frame.RemoveHandler(InputElement.KeyDownEvent, _keyDown);
        _header.RemoveHandler(InputElement.PointerPressedEvent, _headerPointerPressed);
        _header.RemoveHandler(InputElement.PointerMovedEvent, _headerPointerMoved);
        _header.RemoveHandler(InputElement.PointerReleasedEvent, _headerPointerReleased);
        _header.PointerCaptureLost -= OnHeaderCaptureLost;
        _anchor.SizeChanged -= OnAnchorSizeChanged;
        ClearVisibilityLineage();
        _anchor.AttachedToVisualTree -= OnAnchorAttached;
        _anchor.DetachedFromVisualTree -= OnAnchorDetached;
        _popup.Child = null;
    }
}
