using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using PopupPositioning = Avalonia.Controls.Primitives.PopupPositioning;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Optional composer attach-query hooks owned by the caller (e.g. ChatHavenScene.AttachQuery).</summary>
internal sealed record ChatAttachmentMenuQueryHooks(
    Action Begin,
    Func<bool> IsActive,
    Func<KeyEventArgs, bool> HandleKey,
    Action FocusInput,
    Action End,
    Action Retire);

/// <summary>
/// Shared native Avalonia overlay popup host for <see cref="ChatAttachmentMenu"/>.
/// Owns Linux overlay placement, responsive anchor clamping, Escape/Up/Down/Enter
/// routing, focus-on-open / focus-restore custody, and visual-tree detach retirement.
/// </summary>
internal sealed class ChatAttachmentMenuPopup
{
    private readonly ChatAttachmentMenu _menu;
    private readonly Control _composerView;
    private readonly Action _hideMenu;
    private readonly Action _refreshSurface;
    private readonly Action _stopComposerMotion;
    private readonly Func<bool> _isOwnerDisposed;
    private readonly Func<Control?> _findAddButton;
    private readonly Func<Control?>? _findTopBoundaryAncestor;
    private readonly ChatAttachmentMenuQueryHooks? _attachQuery;

    private Popup? _popup;
    private ContentControl? _popupHost;
    private TopLevel? _popupOwner;
    private TopLevel? _popupTopLevel;
    private Control? _popupTarget;
    private Control? _focusBeforePopup;
    private bool? _restoreFocusAfterPopupClose;
    private bool _focusPopupOnOpen;
    private bool _focusPending;
    private bool _retiring;
    private (double Width, double Height, bool Compact)? _attachViewport;

    internal Popup? Popup => _popup;
    internal ContentControl? PopupHost => _popupHost;
    internal bool IsRetiring => _retiring;

    internal ChatAttachmentMenuPopup(
        ChatAttachmentMenu menu,
        Control composerView,
        Action hideMenu,
        Action refreshSurface,
        Action stopComposerMotion,
        Func<bool> isOwnerDisposed,
        Func<Control?>? findAddButton = null,
        Func<Control?>? findTopBoundaryAncestor = null,
        ChatAttachmentMenuQueryHooks? attachQuery = null)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(composerView);
        ArgumentNullException.ThrowIfNull(hideMenu);
        ArgumentNullException.ThrowIfNull(refreshSurface);
        ArgumentNullException.ThrowIfNull(stopComposerMotion);
        ArgumentNullException.ThrowIfNull(isOwnerDisposed);

        _menu = menu;
        _composerView = composerView;
        _hideMenu = hideMenu;
        _refreshSurface = refreshSurface;
        _stopComposerMotion = stopComposerMotion;
        _isOwnerDisposed = isOwnerDisposed;
        _findAddButton = findAddButton ?? FindDefaultAddButton;
        _findTopBoundaryAncestor = findTopBoundaryAncestor;
        _attachQuery = attachQuery;

        _popupHost = _menu.Host;
        _popupHost.AddHandler(InputElement.KeyDownEvent, OnPopupKeyDown,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _popupHost.LayoutUpdated += OnPopupLayoutUpdated;

        _popup = new Popup
        {
            Placement = PlacementMode.AnchorAndGravity,
            // The Atlas card is part of its owner's workspace, not a floating OS window.
            // Linux/X11 popup resizing can move a detached popup on category expansion;
            // keep it in the same native Avalonia overlay coordinate space as the composer.
            ShouldUseOverlayLayer = OperatingSystem.IsLinux(),
            // Above the actual CUI Add button; the overlay still supports flip/slide constraints.
            PlacementAnchor = PopupPositioning.PopupAnchor.TopLeft,
            PlacementGravity = PopupPositioning.PopupGravity.TopRight,
            PlacementConstraintAdjustment = PopupPositioning.PopupPositionerConstraintAdjustment.All,
            VerticalOffset = -8,
            IsLightDismissEnabled = true,
            // Attach is nonmodal. The outside pointer must still reach the control the user
            // selected; consuming it made the first click on another input/button disappear.
            OverlayDismissEventPassThrough = true,
            WindowManagerAddShadowHint = false,
            Child = _popupHost
        };
        // The card owns its opaque surface; keep only the native PopupRoot backing transparent.
        CuiPopupPresentation.RequestTransparency(_popup);
        _popup.Closed += OnPopupClosed;
        _menu.Dismissed += OnMenuDismissed;
        _composerView.AddHandler(InputElement.KeyDownEvent, OnComposerKeyDown,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _composerView.AttachedToVisualTree += OnComposerAttachedToVisualTree;
        _composerView.DetachedFromVisualTree += OnComposerDetachedFromVisualTree;
        _composerView.LayoutUpdated += OnOwnerLayoutUpdated;
    }

    private Control? FindDefaultAddButton() => _composerView.GetVisualDescendants().OfType<Control>()
        .FirstOrDefault(control => AutomationProperties.GetName(control) == "Add files or actions");

    private void OnComposerAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_menu.IsOpen) OpenIfAttached(_focusPopupOnOpen);
    }

    private void OnComposerDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // The native layer belongs to this exact mounted composer. Retire it when the native host
        // leaves its owner, even if the parent Window remains open for another tab.
        _hideMenu();
    }

    private void OnPopupKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _popup?.IsOpen != true) return;
        if (_attachQuery?.HandleKey(e) == true) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _hideMenu();
            return;
        }
        if (e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            _menu.MoveComposerAttachChoice(e.Key == Key.Down ? 1 : -1);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _menu.ActivateComposerAttachChoice();
        }
    }

    private void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _attachQuery?.HandleKey(e) == true) return;
        if (e.Key != Key.Escape || _focusPopupOnOpen || _popup?.IsOpen != true) return;
        e.Handled = true;
        _hideMenu();
    }

    private void OnMenuDismissed(object? sender, EventArgs e)
    {
        _attachQuery?.End();
        Close();
        if (!_isOwnerDisposed() && !_retiring) _refreshSurface();
    }

    private void OnOwnerLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_isOwnerDisposed() && !_retiring && _popup?.IsOpen == true)
            UpdateViewport();
    }

    private void OnPopupLayoutUpdated(object? sender, EventArgs e)
    {
        _menu.OnLayout();
        if (_focusPending) TryFocusFirstRow();
    }

    private void UpdateViewport()
    {
        if (_popup is null || _popupHost is null || _popupTarget is null
            || _popupOwner is not { } owner) return;
        var viewportWidth = owner.ClientSize.Width;
        var viewportHeight = owner.ClientSize.Height;
        if (!double.IsFinite(viewportWidth) || !double.IsFinite(viewportHeight)
            || viewportWidth <= 0 || viewportHeight <= 0) return;
        var compact = viewportWidth <= 600;
        var availableWidth = Math.Max(1, viewportWidth - 24);
        var composerWidth = _composerView.Bounds.Width > 0 ? _composerView.Bounds.Width : availableWidth;
        var scale = CuiInterfaceScale.For(_composerView);
        var width = Math.Min(464 * scale, Math.Min(composerWidth, availableWidth));
        if (_composerView.TranslatePoint(default, owner) is not { } composerPoint
            || _popupTarget.TranslatePoint(default, owner) is not { } targetPoint) return;

        // Expanded composition moves Attach below the editor. Anchor the card to the whole
        // composer's top, not that lower button, so the retained draft stays clear. Use the
        // actual available space rather than assuming a fixed header/composer height.
        const double edge = 12;
        const double gap = 8;
        var top = edge;
        if (_findTopBoundaryAncestor?.Invoke() is { } boundary &&
            boundary.TranslatePoint(default, owner) is { } origin && origin.Y < composerPoint.Y - 120 * scale)
            top = Math.Max(edge, origin.Y + 6 * scale);
        var above = Math.Max(1, composerPoint.Y - top - gap);
        var below = Math.Max(1, viewportHeight - edge - composerPoint.Y - _composerView.Bounds.Height - gap);
        var openBelow = above < 120 && below > above;
        var maximumHeight = Math.Min(518 * scale, openBelow ? below : above);
        var viewport = (width, maximumHeight, compact);
        if (_attachViewport != viewport)
        {
            _attachViewport = viewport;
            _menu.UpdateAttachViewport(width);
        }
        // Avoid invalidating measure again for a layout callback that observes the same
        // viewport. Size and gravity settle before offsets are applied.
        if (_popupHost.Width != width) _popupHost.Width = width;
        if (_popupHost.MaxHeight != maximumHeight) _popupHost.MaxHeight = maximumHeight;
        if (_popupHost.MaxWidth != width) _popupHost.MaxWidth = width;
        var safeLeft = Math.Clamp(composerPoint.X, edge, Math.Max(edge, viewportWidth - width - edge));
        // A category expansion changes popup content size, not its anchor. Avoid
        // triggering the positioner again for subpixel noise during owner layout.
        var horizontalOffset = safeLeft - targetPoint.X;
        var gravity = openBelow ? PopupPositioning.PopupGravity.BottomRight : PopupPositioning.PopupGravity.TopRight;
        var verticalOffset = (openBelow
            ? _composerView.Bounds.Height + composerPoint.Y + gap
            : composerPoint.Y - gap) - targetPoint.Y;
        if (Math.Abs(_popup.HorizontalOffset - horizontalOffset) > .25)
            _popup.HorizontalOffset = horizontalOffset;
        if (_popup.PlacementGravity != gravity)
            _popup.PlacementGravity = gravity;
        if (Math.Abs(_popup.VerticalOffset - verticalOffset) > .25)
            _popup.VerticalOffset = verticalOffset;
    }

    internal void OpenIfAttached(bool focusPopup)
    {
        if (_retiring || _isOwnerDisposed() || !_menu.IsOpen || _popup is null
            || !_composerView.IsAttachedToVisualTree()) return;
        if (focusPopup) _attachQuery?.Begin();
        if (_attachQuery?.IsActive() == true) focusPopup = false;

        // The real composer owns explicit Attach keyboard input. Native pointer-down
        // focus on this canvas would collapse an empty composer and move the anchored
        // category before pointer-up. Set this before Open/pointer admission, not after
        // a row is invoked; native PopupRoot must also leave OS keyboard focus alone.
        // Restore the existing row-focus path when no composer query owns the menu.
        var queryActive = _attachQuery?.IsActive() == true;
        if (_popupHost is { } popupHost) popupHost.Focusable = !queryActive;
        _popup.TakesFocusFromNativeControl = !queryActive;

        if (_popup.IsOpen)
        {
            // Mention and explicit Attach queries keep the actual input as keyboard owner.
            // Only a popup without a live composer query may move focus to a row.
            _focusPopupOnOpen = focusPopup;
            if (!focusPopup) _focusPending = false;
            UpdateViewport();
            if (focusPopup) FocusFirstRow();
            else _attachQuery?.FocusInput();
            return;
        }

        // Settle the authored formatting close before the new native popup takes focus. Do this
        // once per opening; live mention-query updates above keep their input/caret and do not
        // force a fresh layout on every edit.
        _refreshSurface();
        // Capture the settled anchor without replaying motion as results arrive.
        _attachQuery?.FocusInput();
        _stopComposerMotion();
        _composerView.UpdateLayout();

        var addButton = _findAddButton();
        if (addButton is null || TopLevel.GetTopLevel(addButton) is not { } owner) return;

        _popupTarget = addButton;
        _popup.PlacementTarget = addButton;
        _popupOwner = owner;
        _focusBeforePopup = owner.FocusManager?.GetFocusedElement() as Control;
        _restoreFocusAfterPopupClose = null;
        _focusPopupOnOpen = focusPopup;
        _focusPending = false;
        UpdateViewport();
        try
        {
            // ContentPresenter realizes overlay content only while logically attached.
            // Keep this programmatic popup in the exact composer's logical tree, just
            // as authored popup controls do; a native PopupRoot alone masks this gap.
            ((ISetLogicalParent)_popup).SetParent(_composerView);
            _popup.Open();
            _popupTopLevel = TopLevel.GetTopLevel(_popupHost!);
            if (focusPopup) FocusFirstRow();
            else _attachQuery?.FocusInput();
        }
        catch
        {
            ((ISetLogicalParent)_popup).SetParent(null);
            _popupOwner = null;
            _popupTopLevel = null;
            _popupTarget = null;
            _focusBeforePopup = null;
            _restoreFocusAfterPopupClose = null;
            _focusPopupOnOpen = false;
            _focusPending = false;
            _menu.Hide();
            throw;
        }
    }

    private void FocusFirstRow()
    {
        _focusPending = true;
        TryFocusFirstRow();
    }

    private void TryFocusFirstRow()
    {
        if (!_focusPending || _isOwnerDisposed() || _retiring || !_focusPopupOnOpen
            || _popup?.IsOpen != true || _popupHost?.IsAttachedToVisualTree() != true)
            return;
        // Overlay realization can finish after Open returns. Focus only this explicit Add
        // opening, once its real first row is arranged; mention updates never request it.
        if (_popupHost.Bounds.Width <= 0 || _popupHost.Bounds.Height <= 0) return;
        _popupTopLevel = TopLevel.GetTopLevel(_popupHost);
        var focused = _popupOwner?.FocusManager?.GetFocusedElement() as Control;
        if (focused is not null && !ReferenceEquals(focused, _focusBeforePopup)
            && !ReferenceEquals(focused, _popupTarget) && !PopupOwnsFocus())
        {
            _focusPending = false;
            return;
        }
        if (_popupHost.Focus() && PopupOwnsFocus()) _focusPending = false;
    }

    private bool PopupOwnsFocus()
    {
        var focused = _popupTopLevel?.FocusManager?.GetFocusedElement() as Control;
        return focused is not null && _popupHost is not null
            && (ReferenceEquals(focused, _popupHost) || _popupHost.IsVisualAncestorOf(focused)
                || focused.GetLogicalAncestors().Any(ancestor => ReferenceEquals(ancestor, _popupHost)));
    }

    private void CaptureFocusRestoreRequest()
    {
        if (_restoreFocusAfterPopupClose.HasValue) return;
        var popupOwnsFocus = PopupOwnsFocus();
        var ownerFocus = _popupOwner?.FocusManager?.GetFocusedElement() as Control;
        var ownerFocusUnchanged = ownerFocus is null || ReferenceEquals(ownerFocus, _focusBeforePopup);
        _restoreFocusAfterPopupClose = popupOwnsFocus && ownerFocusUnchanged;
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        CaptureFocusRestoreRequest();
        var owner = _popupOwner;
        var focus = _focusBeforePopup;
        var restoreFocus = _restoreFocusAfterPopupClose == true;
        _popupOwner = null;
        _popupTopLevel = null;
        _popupTarget = null;
        _focusBeforePopup = null;
        _restoreFocusAfterPopupClose = null;
        _focusPopupOnOpen = false;
        _focusPending = false;

        if (_popup is not null) ((ISetLogicalParent)_popup).SetParent(null);
        _menu.Hide();
        _refreshSurface();
        if (!restoreFocus || _isOwnerDisposed() || owner is null || focus is null || !focus.Focusable
            || !focus.IsEffectivelyEnabled || !focus.IsEffectivelyVisible || !focus.IsAttachedToVisualTree()
            || !ReferenceEquals(TopLevel.GetTopLevel(focus), owner)) return;

        // Restore only when the popup still owned focus and the owner has no newer focus target.
        var ownerFocus = owner.FocusManager?.GetFocusedElement() as Control;
        if (ownerFocus is null || ReferenceEquals(ownerFocus, focus))
            focus.Focus(NavigationMethod.Unspecified);
    }

    internal void Close()
    {
        if (_retiring || _popup?.IsOpen != true) return;
        CaptureFocusRestoreRequest();
        _popup.Close();
    }

    internal void Retire()
    {
        if (_retiring) return;
        _retiring = true;
        try
        {
            _attachQuery?.Retire();
            _composerView.AttachedToVisualTree -= OnComposerAttachedToVisualTree;
            _composerView.DetachedFromVisualTree -= OnComposerDetachedFromVisualTree;
            _composerView.LayoutUpdated -= OnOwnerLayoutUpdated;
            _composerView.RemoveHandler(InputElement.KeyDownEvent, OnComposerKeyDown);
            _menu.Dismissed -= OnMenuDismissed;
            if (_popup is not null)
            {
                _popup.Closed -= OnPopupClosed;
                if (_popup.IsOpen) _popup.Close();
                _popup.Child = null;
                _popup.PlacementTarget = null;
                ((ISetLogicalParent)_popup).SetParent(null);
                _popup = null;
            }
            if (_popupHost is not null)
            {
                _popupHost.RemoveHandler(InputElement.KeyDownEvent, OnPopupKeyDown);
                _popupHost.LayoutUpdated -= OnPopupLayoutUpdated;
                _popupHost = null;
            }
            _menu.Hide();
            _popupOwner = null;
            _popupTopLevel = null;
            _popupTarget = null;
            _focusBeforePopup = null;
            _restoreFocusAfterPopupClose = null;
            _focusPopupOnOpen = false;
            _focusPending = false;
            _attachViewport = null;
        }
        finally { _retiring = false; }
    }
}
