using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Desktop.HavenUI.Backend;
using Haven.UI;
using PopupPositioning = Avalonia.Controls.Primitives.PopupPositioning;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    private Popup? _addMenuPopup;
    private HavenSceneControl? _addMenuPopupHost;
    private TopLevel? _addMenuPopupOwner;
    private TopLevel? _addMenuPopupTopLevel;
    private Control? _addMenuPopupTarget;
    private Control? _focusBeforeAddMenuPopup;
    private bool? _restoreFocusAfterPopupClose;
    private bool _focusPopupOnOpen;
    private bool _addMenuFocusPending;
    private bool _retiringAddMenuPopup;

    // These read-only seams let the owning Avalonia regression inspect the actual native popup
    // and hosted scene, rather than treating an in-scene z-index as proof of correct layering.
    internal Popup? AddMenuPopup => _addMenuPopup;
    internal HavenSceneControl? AddMenuPopupHost => _addMenuPopupHost;
    private (double Width, double Height, bool Compact)? _attachViewport;

    private void InitializeAddMenuPopup()
    {
        _addMenuPopupHost = new HavenSceneControl(new HavenDesktopImageResolver(),
            new HavenAvaloniaNativeControlResolver())
        {
            Root = AddMenuPrefab,
            Focusable = true
        };
        _addMenuPopupHost.AddHandler(InputElement.KeyDownEvent, OnAddMenuPopupKeyDown,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _addMenuPopupHost.LayoutUpdated += OnAddMenuPopupLayoutUpdated;

        _addMenuPopup = new Popup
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
            Child = _addMenuPopupHost
        };
        // The card owns its opaque surface; keep only the native PopupRoot backing transparent.
        CuiPopupPresentation.RequestTransparency(_addMenuPopup);
        _addMenuPopup.Closed += OnAddMenuPopupClosed;
        _addMenu.Dismissed += OnAddMenuDismissed;
        ComposerView.AddHandler(InputElement.KeyDownEvent, OnComposerAddMenuKeyDown,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        ComposerView.AttachedToVisualTree += OnComposerAttachedToVisualTree;
        ComposerView.DetachedFromVisualTree += OnComposerDetachedFromVisualTree;
        ComposerView.LayoutUpdated += OnAddMenuOwnerLayoutUpdated;
        InitializeAttachQuery();
    }

    private void OnComposerAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_addMenu.IsOpen) OpenAddMenuPopupIfAttached(_focusPopupOnOpen);
    }

    private void OnComposerDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // The native layer belongs to this exact mounted composer. Retire it when the native host
        // leaves its owner, even if the parent Window remains open for another tab.
        HideAddMenu();
    }

    private void OnAddMenuPopupKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _addMenuPopup?.IsOpen != true) return;
        if (HandleAttachQueryKey(e)) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideAddMenu();
            return;
        }
        var key = e.Key switch
        {
            Key.Up => HavenKey.Up,
            Key.Down => HavenKey.Down,
            Key.Home => HavenKey.Home,
            Key.End => HavenKey.End,
            _ => HavenKey.Unknown
        };
        if (_addMenu.TryGetAdjacentAttachCategory(key, out var next) && next is not null)
        {
            e.Handled = _addMenuPopupHost?.FocusElement(next) == true;
            _addMenu.RevealFocusedAttachControl();
        }
        else if (e.Key == Key.Tab)
        {
            // The existing Haven router owns Tab. Reveal its settled target without moving
            // focus or trapping the search input in a second keyboard/navigation owner.
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && !_retiringAddMenuPopup && _addMenuPopup?.IsOpen == true)
                    _addMenu.RevealFocusedAttachControl();
            }, DispatcherPriority.Input);
        }
    }

    private void OnComposerAddMenuKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || HandleAttachQueryKey(e)) return;
        if (e.Key != Key.Escape || _focusPopupOnOpen || _addMenuPopup?.IsOpen != true) return;
        e.Handled = true;
        HideAddMenu();
    }

    private void OnAddMenuDismissed(object? sender, EventArgs e)
    {
        EndAttachQuery();
        CloseAddMenuPopup();
        if (!_disposed && !_retiringAddMenuPopup) ComposerView.RefreshSurface();
    }

    private void OnAddMenuOwnerLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_disposed && !_retiringAddMenuPopup && _addMenuPopup?.IsOpen == true)
            UpdateAddMenuPopupViewport();
    }

    private void OnAddMenuPopupLayoutUpdated(object? sender, EventArgs e)
    {
        if (_addMenuFocusPending) TryFocusFirstAddMenuRow();
    }

    private void UpdateAddMenuPopupViewport()
    {
        if (_addMenuPopup is null || _addMenuPopupHost is null || _addMenuPopupTarget is null
            || _addMenuPopupOwner is not { } owner) return;
        var viewportWidth = owner.ClientSize.Width;
        var viewportHeight = owner.ClientSize.Height;
        if (!double.IsFinite(viewportWidth) || !double.IsFinite(viewportHeight)
            || viewportWidth <= 0 || viewportHeight <= 0) return;
        var compact = viewportWidth <= 600;
        var availableWidth = Math.Max(1, viewportWidth - 24);
        var composerWidth = ComposerView.Bounds.Width > 0 ? ComposerView.Bounds.Width : availableWidth;
        var width = Math.Min(820, Math.Min(composerWidth, availableWidth));
        if (ComposerView.TranslatePoint(default, owner) is not { } composerPoint
            || _addMenuPopupTarget.TranslatePoint(default, owner) is not { } targetPoint) return;

        // Expanded composition moves Attach below the editor. Anchor the card to the whole
        // composer's top, not that lower button, so the retained draft stays clear. Use the
        // actual available space rather than assuming a fixed header/composer height.
        const double edge = 12;
        const double gap = 8;
        var above = Math.Max(1, composerPoint.Y - edge - gap);
        var below = Math.Max(1, viewportHeight - edge - composerPoint.Y - ComposerView.Bounds.Height - gap);
        var openBelow = above < 120 && below > above;
        var maximumHeight = Math.Min(470, openBelow ? below : above);
        var viewport = (width, maximumHeight, compact);
        if (_attachViewport != viewport)
        {
            _attachViewport = viewport;
            _addMenu.UpdateAttachViewport(width, maximumHeight, compact);
        }
        // Avoid invalidating measure again for a layout callback that observes the same
        // viewport. Size and gravity settle before offsets are applied.
        if (_addMenuPopupHost.Width != width) _addMenuPopupHost.Width = width;
        if (_addMenuPopupHost.MaxHeight != maximumHeight) _addMenuPopupHost.MaxHeight = maximumHeight;
        if (_addMenuPopupHost.MaxWidth != width) _addMenuPopupHost.MaxWidth = width;
        var safeLeft = Math.Clamp(composerPoint.X, edge, Math.Max(edge, viewportWidth - width - edge));
        // A category expansion changes popup content size, not its anchor. Avoid
        // triggering the positioner again for subpixel noise during owner layout.
        var horizontalOffset = safeLeft - targetPoint.X;
        var gravity = openBelow ? PopupPositioning.PopupGravity.BottomRight : PopupPositioning.PopupGravity.TopRight;
        var verticalOffset = (openBelow
            ? composerPoint.Y + ComposerView.Bounds.Height + gap
            : composerPoint.Y - gap) - targetPoint.Y;
        if (Math.Abs(_addMenuPopup.HorizontalOffset - horizontalOffset) > .25)
            _addMenuPopup.HorizontalOffset = horizontalOffset;
        if (_addMenuPopup.PlacementGravity != gravity)
            _addMenuPopup.PlacementGravity = gravity;
        if (Math.Abs(_addMenuPopup.VerticalOffset - verticalOffset) > .25)
            _addMenuPopup.VerticalOffset = verticalOffset;
    }

    private void OpenAddMenuPopupIfAttached(bool focusPopup)
    {
        if (_retiringAddMenuPopup || _disposed || !_addMenu.IsOpen || _addMenuPopup is null
            || !ComposerView.IsAttachedToVisualTree()) return;
        if (focusPopup) BeginAttachQuery();
        if (_attachQuery is not null) focusPopup = false;

        // The real composer owns explicit Attach keyboard input. Native pointer-down
        // focus on this canvas would collapse an empty composer and move the anchored
        // category before pointer-up. Set this before Open/pointer admission, not after
        // a row is invoked; native PopupRoot must also leave OS keyboard focus alone.
        // Restore the existing row-focus path when no composer query owns the menu.
        if (_addMenuPopupHost is { } popupHost) popupHost.Focusable = _attachQuery is null;
        _addMenuPopup.TakesFocusFromNativeControl = _attachQuery is null;

        if (_addMenuPopup.IsOpen)
        {
            // Mention and explicit Attach queries keep the actual input as keyboard owner.
            // Only a popup without a live composer query may move focus to a row.
            _focusPopupOnOpen = focusPopup;
            if (!focusPopup) _addMenuFocusPending = false;
            UpdateAddMenuPopupViewport();
            if (focusPopup) FocusFirstAddMenuRow();
            else FocusAttachQueryInput();
            return;
        }

        // Settle the authored formatting close before the new native popup takes focus. Do this
        // once per opening; live mention-query updates above keep their input/caret and do not
        // force a fresh layout on every edit.
        ComposerView.RefreshSurface();
        ComposerView.SettleResizeAnimation();
        // Explicit Attach queries focus the actual draft before capturing the anchor.
        // Otherwise the first popup layout is measured with the compact composer and
        // immediately invalidated by the expanded draft receiving focus.
        FocusAttachQueryInput();
        ComposerView.UpdateLayout();

        var addButton = FindComposerAddButton();
        if (addButton is null || TopLevel.GetTopLevel(addButton) is not { } owner) return;

        _addMenuPopupTarget = addButton;
        _addMenuPopup.PlacementTarget = addButton;
        _addMenuPopupOwner = owner;
        _focusBeforeAddMenuPopup = owner.FocusManager?.GetFocusedElement() as Control;
        _restoreFocusAfterPopupClose = null;
        _focusPopupOnOpen = focusPopup;
        _addMenuFocusPending = false;
        UpdateAddMenuPopupViewport();
        try
        {
            // ContentPresenter realizes overlay content only while logically attached.
            // Keep this programmatic popup in the exact composer's logical tree, just
            // as authored popup controls do; a native PopupRoot alone masks this gap.
            ((ISetLogicalParent)_addMenuPopup).SetParent(ComposerView);
            _addMenuPopup.Open();
            _addMenuPopupTopLevel = TopLevel.GetTopLevel(_addMenuPopupHost!);
            if (focusPopup) FocusFirstAddMenuRow();
            else FocusAttachQueryInput();
        }
        catch
        {
            ((ISetLogicalParent)_addMenuPopup).SetParent(null);
            _addMenuPopupOwner = null;
            _addMenuPopupTopLevel = null;
            _addMenuPopupTarget = null;
            _focusBeforeAddMenuPopup = null;
            _restoreFocusAfterPopupClose = null;
            _focusPopupOnOpen = false;
            _addMenuFocusPending = false;
            _addMenu.Hide();
            throw;
        }
    }

    private Control? FindComposerAddButton() => ComposerView.GetVisualDescendants().OfType<Control>()
        .FirstOrDefault(control => AutomationProperties.GetName(control) == "Add files or actions");

    private void FocusFirstAddMenuRow()
    {
        _addMenuFocusPending = true;
        TryFocusFirstAddMenuRow();
    }

    private void TryFocusFirstAddMenuRow()
    {
        if (!_addMenuFocusPending || _disposed || _retiringAddMenuPopup || !_focusPopupOnOpen
            || _addMenuPopup?.IsOpen != true || _addMenuPopupHost?.IsAttachedToVisualTree() != true)
            return;
        // Overlay realization can finish after Open returns. Focus only this explicit Add
        // opening, once its real first row is arranged; mention updates never request it.
        var row = _addMenu.AttachFilesButton;
        if (row.Bounds.Width <= 0 || row.Bounds.Height <= 0) return;
        _addMenuPopupTopLevel = TopLevel.GetTopLevel(_addMenuPopupHost);
        var focused = _addMenuPopupOwner?.FocusManager?.GetFocusedElement() as Control;
        if (focused is not null && !ReferenceEquals(focused, _focusBeforeAddMenuPopup)
            && !ReferenceEquals(focused, _addMenuPopupTarget) && !PopupOwnsFocus())
        {
            _addMenuFocusPending = false;
            return;
        }
        if (_addMenuPopupHost.FocusElement(row) && PopupOwnsFocus()) _addMenuFocusPending = false;
    }

    private bool PopupOwnsFocus()
    {
        var focused = _addMenuPopupTopLevel?.FocusManager?.GetFocusedElement() as Control;
        return focused is not null && _addMenuPopupHost is not null
            && (ReferenceEquals(focused, _addMenuPopupHost) || _addMenuPopupHost.IsVisualAncestorOf(focused)
                || focused.GetLogicalAncestors().Any(ancestor => ReferenceEquals(ancestor, _addMenuPopupHost)));
    }

    private void CapturePopupFocusRestoreRequest()
    {
        if (_restoreFocusAfterPopupClose.HasValue) return;
        var popupOwnsFocus = PopupOwnsFocus();
        var ownerFocus = _addMenuPopupOwner?.FocusManager?.GetFocusedElement() as Control;
        var ownerFocusUnchanged = ownerFocus is null || ReferenceEquals(ownerFocus, _focusBeforeAddMenuPopup);
        _restoreFocusAfterPopupClose = popupOwnsFocus && ownerFocusUnchanged;
    }

    private void OnAddMenuPopupClosed(object? sender, EventArgs e)
    {
        CapturePopupFocusRestoreRequest();
        var owner = _addMenuPopupOwner;
        var focus = _focusBeforeAddMenuPopup;
        var restoreFocus = _restoreFocusAfterPopupClose == true;
        _addMenuPopupOwner = null;
        _addMenuPopupTopLevel = null;
        _addMenuPopupTarget = null;
        _focusBeforeAddMenuPopup = null;
        _restoreFocusAfterPopupClose = null;
        _focusPopupOnOpen = false;
        _addMenuFocusPending = false;

        if (_addMenuPopup is not null) ((ISetLogicalParent)_addMenuPopup).SetParent(null);
        _addMenu.Hide();
        ComposerView.RefreshSurface();
        if (!restoreFocus || _disposed || owner is null || focus is null || !focus.Focusable
            || !focus.IsEffectivelyEnabled || !focus.IsEffectivelyVisible || !focus.IsAttachedToVisualTree()
            || !ReferenceEquals(TopLevel.GetTopLevel(focus), owner)) return;

        // Restore only when the popup still owned focus and the owner has no newer focus target.
        var ownerFocus = owner.FocusManager?.GetFocusedElement() as Control;
        if (ownerFocus is null || ReferenceEquals(ownerFocus, focus))
            focus.Focus(NavigationMethod.Unspecified);
    }

    private void CloseAddMenuPopup()
    {
        if (_retiringAddMenuPopup || _addMenuPopup?.IsOpen != true) return;
        CapturePopupFocusRestoreRequest();
        _addMenuPopup.Close();
    }

    private void RetireAddMenuPopup()
    {
        if (_retiringAddMenuPopup) return;
        _retiringAddMenuPopup = true;
        try
        {
            RetireAttachQuery();
            ComposerView.AttachedToVisualTree -= OnComposerAttachedToVisualTree;
            ComposerView.DetachedFromVisualTree -= OnComposerDetachedFromVisualTree;
            ComposerView.LayoutUpdated -= OnAddMenuOwnerLayoutUpdated;
            ComposerView.RemoveHandler(InputElement.KeyDownEvent, OnComposerAddMenuKeyDown);
            _addMenu.Dismissed -= OnAddMenuDismissed;
            if (_addMenuPopup is not null)
            {
                _addMenuPopup.Closed -= OnAddMenuPopupClosed;
                if (_addMenuPopup.IsOpen) _addMenuPopup.Close();
                _addMenuPopup.Child = null;
                _addMenuPopup.PlacementTarget = null;
                ((ISetLogicalParent)_addMenuPopup).SetParent(null);
                _addMenuPopup = null;
            }
            if (_addMenuPopupHost is not null)
            {
                _addMenuPopupHost.RemoveHandler(InputElement.KeyDownEvent, OnAddMenuPopupKeyDown);
                _addMenuPopupHost.LayoutUpdated -= OnAddMenuPopupLayoutUpdated;
                _addMenuPopupHost.Root = null;
                _addMenuPopupHost = null;
            }
            _addMenu.Hide();
            _addMenuPopupOwner = null;
            _addMenuPopupTopLevel = null;
            _addMenuPopupTarget = null;
            _focusBeforeAddMenuPopup = null;
            _restoreFocusAfterPopupClose = null;
            _focusPopupOnOpen = false;
            _addMenuFocusPending = false;
            _attachViewport = null;
        }
        finally { _retiringAddMenuPopup = false; }
    }
}
