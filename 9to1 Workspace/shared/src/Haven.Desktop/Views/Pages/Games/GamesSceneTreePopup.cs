using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
    private const double MinimumHeight = 180;

    private readonly Control _host;
    private readonly Control _header;
    private readonly Control _anchor;
    private readonly Func<bool> _isPinned;
    private readonly Action<string> _sideChanged;
    private readonly Border _frame;
    private readonly Popup _popup;
    private readonly EventHandler<PointerPressedEventArgs> _ownerPointerPressed;
    private readonly EventHandler<KeyEventArgs> _keyDown;
    private readonly EventHandler<PointerPressedEventArgs> _headerPointerPressed;
    private readonly EventHandler<PointerEventArgs> _headerPointerMoved;
    private readonly EventHandler<PointerReleasedEventArgs> _headerPointerReleased;
    private Panel? _dock;
    private int _dockIndex;
    private TopLevel? _owner;
    private IInputElement? _restoreFocus;
    private IPointer? _dragPointer;
    private Point _dragOrigin;
    private double _dragStartX, _dragStartY;
    private double _width = 240;
    private bool _open, _dismissing, _disposed;

    /// <summary>The authored hierarchy host this presentation moves. It is the same instance
    /// the docked layout shows, so selection, search and rows are shared, not duplicated.</summary>
    public GamesSceneTreePopup(Control host, Control header, Control anchor,
        Func<bool> isPinned, Action<string> sideChanged)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _header = header ?? throw new ArgumentNullException(nameof(header));
        _anchor = anchor ?? throw new ArgumentNullException(nameof(anchor));
        _isPinned = isPinned ?? throw new ArgumentNullException(nameof(isPinned));
        _sideChanged = sideChanged ?? throw new ArgumentNullException(nameof(sideChanged));
        _ownerPointerPressed = OnOwnerPointerPressed;
        _keyDown = OnKeyDown;
        _headerPointerPressed = OnHeaderPointerPressed;
        _headerPointerMoved = OnHeaderPointerMoved;
        _headerPointerReleased = OnHeaderPointerReleased;
        _frame = new Border { ClipToBounds = true };
        // The floating panel borrows the exact CUI popup chrome: opaque palette-backed
        // surface, theme-owned radius, soft shadow and the shadow's own reserved margin.
        // Professional keeps its transparent popup outline, so no thin border frame is added.
        _frame.Bind(Border.BackgroundProperty, anchor.GetResourceObservable("CuiPopupSurfaceBrush"));
        _frame.Bind(Border.BorderBrushProperty, anchor.GetResourceObservable("CuiPopupBorderBrush"));
        _frame.Bind(Border.CornerRadiusProperty, anchor.GetResourceObservable("CuiPopupRadius"));
        _frame.Bind(Border.BoxShadowProperty, anchor.GetResourceObservable("CuiPopupShadow"));
        _frame.Bind(Border.MarginProperty, anchor.GetResourceObservable("CuiPopupShadowMargin"));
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
            Child = _frame,
        };
        _frame.AddHandler(InputElement.KeyDownEvent, _keyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        _header.AddHandler(InputElement.PointerPressedEvent, _headerPointerPressed, RoutingStrategies.Tunnel);
        _header.AddHandler(InputElement.PointerMovedEvent, _headerPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _header.AddHandler(InputElement.PointerReleasedEvent, _headerPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        _header.PointerCaptureLost += OnHeaderCaptureLost;
        _header.Cursor = new Cursor(StandardCursorType.SizeAll);
    }

    /// <summary>Whether the floating presentation currently owns the authored host.</summary>
    public bool IsOpen => _open;

    /// <summary>Where the floating tree currently sits against the viewport.</summary>
    public string Side { get; private set; } = "left";

    /// <summary>Show the authored Scene Tree over the live viewport, at the resolved side and
    /// size. Repeated calls reposition the SAME host without re-parenting it.</summary>
    public void Show(string side, double width, bool pinned)
    {
        if (_disposed) return;
        Side = string.Equals(side, "right", StringComparison.Ordinal) ? "right" : "left";
        _width = Math.Clamp(width, 210, 420);
        if (!_open) Open(pinned);
        else Place();
    }

    /// <summary>Close the floating tree and restore the SAME authored host to its grid cell.</summary>
    public void Dismiss()
    {
        if (!_open || _dismissing) return;
        _dismissing = true;
        try
        {
            _open = false;
            DetachOwnerHandler();
            if (_popup.IsOpen) _popup.Close();
            MoveBackToDock();
            RestoreFocus();
        }
        finally { _dismissing = false; }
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

    private void Open(bool pinned)
    {
        _dock = _host.Parent as Panel;
        _dockIndex = _dock is null ? 0 : Math.Max(0, _dock.Children.IndexOf(_host));
        _dock?.Children.Remove(_host);
        _frame.Child = _host;
        _owner = TopLevel.GetTopLevel(_anchor);
        _owner?.AddHandler(InputElement.PointerPressedEvent, _ownerPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _restoreFocus = _owner?.FocusManager?.GetFocusedElement();
        _open = true;
        Place();
        if (!_popup.IsOpen) _popup.Open();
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

    private void Place()
    {
        if (_disposed) return;
        var anchorWidth = _anchor.Bounds.Width > 0 ? _anchor.Bounds.Width : BoundsFallbackWidth();
        var anchorHeight = _anchor.Bounds.Height > 0 ? _anchor.Bounds.Height : BoundsFallbackHeight();
        var width = Math.Min(_width, Math.Max(210, anchorWidth - EdgeMargin * 2));
        _frame.Width = width;
        _frame.MinWidth = 210;
        // The height is content-aware: the panel sizes to the tree, but never grows past the
        // live viewport, so its own list scrolls while the viewport stays usable.
        _frame.MaxHeight = Math.Max(MinimumHeight, anchorHeight - EdgeMargin * 2);
        var x = Side == "right" ? anchorWidth - width - EdgeMargin : EdgeMargin;
        _popup.HorizontalOffset = Math.Max(0, x);
        _popup.VerticalOffset = EdgeMargin;
    }

    private double BoundsFallbackWidth() => _owner?.ClientSize.Width > 0 ? _owner.ClientSize.Width : 900;

    private double BoundsFallbackHeight() => _owner?.ClientSize.Height > 0 ? _owner.ClientSize.Height : 600;

    private void MoveBackToDock()
    {
        if (_dock is null) return;
        _frame.Child = null;
        _frame.Width = double.NaN;
        _frame.MaxHeight = double.PositiveInfinity;
        if (!ReferenceEquals(_host.Parent, _dock))
            _dock.Children.Insert(Math.Min(_dockIndex, _dock.Children.Count), _host);
    }

    private void RestoreFocus()
    {
        if (_restoreFocus is InputElement element && element.IsAttachedToVisualTree() && element.IsEffectivelyVisible)
            element.Focus();
        _restoreFocus = null;
    }

    private void DetachOwnerHandler() =>
        _owner?.RemoveHandler(InputElement.PointerPressedEvent, _ownerPointerPressed);

    private void OnOwnerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_open || _isPinned() || _dismissing) return;
        // A press in the owning window is never inside a real popup surface. The launcher's
        // own action then reconciles the panel, so dismissing here never fights that toggle.
        Dismiss();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_open || e.Key != Key.Escape) return;
        e.Handled = true;
        // A pinned tree stays open until the owner unpins it; Escape only returns keyboard
        // focus to the owning surface instead of discarding a tree the owner is using.
        if (_isPinned()) RestoreFocus();
        else Dismiss();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_open || !e.GetCurrentPoint(_header).Properties.IsLeftButtonPressed) return;
        // The header's own buttons keep their command press; dragging starts from the
        // remaining header surface, which is the drag affordance the owner asked for.
        if (e.Source is Visual source && IsCommandControl(source)) return;
        _dragPointer = e.Pointer;
        _dragOrigin = e.GetPosition(_owner ?? TopLevel.GetTopLevel(_header));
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
            if (current is Button or ToggleButton) return true;
            current = current.GetVisualParent();
        }
        return false;
    }

    private void OnHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_open || _dragPointer is null || !ReferenceEquals(e.Pointer, _dragPointer)) return;
        var origin = TopLevel.GetTopLevel(_header);
        if (origin is null) return;
        var point = e.GetPosition(origin);
        _popup.HorizontalOffset = Math.Max(0, _dragStartX + (point.X - _dragOrigin.X));
        _popup.VerticalOffset = Math.Max(0, _dragStartY + (point.Y - _dragOrigin.Y));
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
        _frame.RemoveHandler(InputElement.KeyDownEvent, _keyDown);
        _header.RemoveHandler(InputElement.PointerPressedEvent, _headerPointerPressed);
        _header.RemoveHandler(InputElement.PointerMovedEvent, _headerPointerMoved);
        _header.RemoveHandler(InputElement.PointerReleasedEvent, _headerPointerReleased);
        _header.PointerCaptureLost -= OnHeaderCaptureLost;
        _popup.Child = null;
    }
}
