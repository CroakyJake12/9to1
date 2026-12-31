using Haven.UI.Components;

namespace Haven.UI;

public enum HavenPointerKind { Mouse, Touch, Pen }
public enum HavenPointerButton { Primary, Secondary, Middle }
public enum HavenKey { Unknown, Enter, Space, Escape, Tab, Left, Right, Up, Down, Home, End, Backspace, Delete, A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z, PageUp, PageDown }

public sealed class HavenInputRouter(HavenElement root)
{
    private readonly HavenActionExecutor _actions = new();
    private readonly HashSet<HavenElement> _hoverPath = [];
    private HavenElement? _hovered;
    private HavenElement? _hoverTargetElement;
    private HavenElement? _pressed;
    private HavenElement? _focused;
    private IHavenPointerInputTarget? _pointerTarget;
    private HavenElement? _pointerTargetElement;
    private Input? _dragInput;
    private int _dragSelectionAnchor;
    private HavenPointerKind _activePointerKind = HavenPointerKind.Mouse;
    private HavenPointerButton _activePointerButton = HavenPointerButton.Primary;
    private HavenPoint _lastPointerPoint;
    private HavenInputModifiers _lastPointerModifiers;
    private HavenElement? _touchScrollOrigin;
    private HavenPoint _touchScrollStart;
    private HavenPoint _touchScrollLast;
    private bool _touchScrollStarted;
    private bool _pointerConsumed;
    private Container? _scrollBarHover;
    private VerticalScrollBarCapture? _scrollBarCapture;
    // Kept even when a resize, detachment or popup invalidates the capture.
    // Its eventual release must never activate a newly exposed child.
    private bool _scrollBarSequence;
    private HavenVerticalScrollBarStyle _verticalScrollBarStyle = HavenVerticalScrollBarStyle.Default;
    private sealed record VerticalScrollBarCapture(Container Owner, HavenElement[] Path,
        HavenVerticalScrollBar Geometry, double? GrabOffset, HavenVerticalScrollBarStyle Style);

    public HavenElement? Hovered => _hovered;
    public HavenElement? Pressed => _pressed;
    public HavenElement? Focused => _focused;
    public Func<Input, HavenPoint, int>? InputCaretHitTest { get; set; }
    public Func<Input, HavenKey, int>? InputCaretNavigation { get; set; }
    /// <summary>Backend-shaped vertical viewport scroll, returning the actual
    /// consumed portion of the wheel delta for an explicitly opted input.</summary>
    public Func<Input, double, double>? InputVerticalScroll { get; set; }
    public event Action<Input>? InputSubmitted;
    public event Action<string>? ClipboardCopyRequested;
    public event Action? ClipboardPasteRequested;
    public HavenVerticalScrollBarStyle VerticalScrollBarStyle
    {
        get => _verticalScrollBarStyle;
        set
        {
            if (_verticalScrollBarStyle == value) return;
            _verticalScrollBarStyle = value;
            RevokeScrollBarCapture();
            SetScrollBarHover(null);
        }
    }
    public HavenElement? HitTest(HavenPoint point) => HitTestCore(root, point, VerticalScrollBarStyle);

    public HavenCursor CursorAt(HavenPoint point)
    {
        if (_scrollBarSequence)
            return _scrollBarCapture?.GrabOffset is not null ? HavenCursor.Grabbing : HavenCursor.Default;
        // Preserve the original no-hit-test path for an already captured
        // custom pointer target (e.g. a native canvas/ink gesture).
        if (_pointerTargetElement is { } captured)
            return captured is IHavenCursorInputTarget capturedCursor
                ? capturedCursor.GetCursor(new HavenPoint(point.X - captured.Bounds.X, point.Y - captured.Bounds.Y))
                : captured.GetValue(HavenProperties.Cursor);
        var hit = HitTest(point);
        if (TryScrollBarHit(hit, point, out _, out var geometry)
            && !IsSelectPopupAt(point))
            return geometry.ThumbContains(point) ? HavenCursor.Grab : HavenCursor.Pointer;
        var target = FindPointerTarget(hit);
        if (target is IHavenCursorInputTarget cursor)
            return cursor.GetCursor(new HavenPoint(point.X - target.Bounds.X, point.Y - target.Bounds.Y));
        return (target ?? hit)?.GetValue(HavenProperties.Cursor) ?? HavenCursor.Default;
    }

    public void PointerMoved(
        HavenPoint point,
        HavenPointerKind pointerKind = HavenPointerKind.Mouse,
        HavenInputModifiers modifiers = default)
    {
        var previousTouchPoint = _touchScrollLast;
        _lastPointerPoint = point;
        _lastPointerModifiers = modifiers;
        if (_scrollBarSequence)
        {
            MoveScrollBarCapture(point);
            return;
        }
        if (_pointerTarget is not null && _pointerTargetElement is not null)
            _pointerConsumed |= _pointerTarget.PointerMoved(PointerInput(_pointerTargetElement, point, _activePointerKind, modifiers, _activePointerButton));

        if (_activePointerKind == HavenPointerKind.Touch
            && _activePointerButton == HavenPointerButton.Primary
            && _touchScrollOrigin is not null
            && _pointerTarget is null
            && _dragInput is null)
        {
            _touchScrollLast = point;
            var fromStartX = point.X - _touchScrollStart.X;
            var fromStartY = point.Y - _touchScrollStart.Y;
            if (!_touchScrollStarted && fromStartX * fromStartX + fromStartY * fromStartY >= 36d)
            {
                _touchScrollStarted = true;
                _pointerConsumed = true;
                _pressed?.SetState(HavenElementState.Pressed, false);
            }

            if (_touchScrollStarted)
                ScrollContainerAncestors(_touchScrollOrigin, previousTouchPoint.X - point.X, previousTouchPoint.Y - point.Y);
        }

        if (_pressed is Slider activeSlider && _activePointerButton == HavenPointerButton.Primary && !_touchScrollStarted)
            activeSlider.SetFromPointer(point.X);
        if (_dragInput is not null && _activePointerButton == HavenPointerButton.Primary)
            _dragInput.SetSelection(_dragSelectionAnchor, HitInputCaret(_dragInput, point));
        UpdatePointerHover(point);
    }

    public void PointerExited()
    {
        SetScrollBarHover(null);
        UpdateHover(null);
    }

    public void PointerPressed(
        HavenPoint point,
        HavenPointerKind pointerKind = HavenPointerKind.Mouse,
        HavenPointerButton pointerButton = HavenPointerButton.Primary,
        HavenInputModifiers modifiers = default,
        int clickCount = 1)
    {
        // The host owns the native capture. A further press cannot redirect
        // an outstanding scrollbar gesture into another control.
        if (_scrollBarSequence) return;
        PointerMoved(point, pointerKind, modifiers);
        _pressed?.SetState(HavenElementState.Pressed, false);
        _pointerTarget = null;
        _pointerTargetElement = null;
        _dragInput = null;
        _pointerConsumed = false;
        _activePointerKind = pointerKind;
        _activePointerButton = pointerButton;
        _touchScrollOrigin = null;
        _touchScrollStart = point;
        _touchScrollLast = point;
        _touchScrollStarted = false;

        if (pointerButton == HavenPointerButton.Primary)
        {
            foreach (var candidate in root.DescendantsAndSelf().OfType<Select>()
                         .Where(select => select.IsExpanded && IsInteractive(select))
                         .OrderByDescending(select => select.GetValue(HavenProperties.ZIndex)))
            {
                var popup = candidate.GetPopupLayout(root.Bounds);
                if (popup is null || !popup.Bounds.Contains(point)) continue;
                foreach (var other in root.DescendantsAndSelf().OfType<Select>().Where(select => !ReferenceEquals(select, candidate) && select.IsExpanded))
                    other.IsExpanded = false;
                _pressed = candidate;
                _pressed.SetState(HavenElementState.Pressed, true);
                Focus(candidate, keyboard: false);
                _pointerConsumed = true;
                return;
            }
        }

        var rawHit = HitTest(point);
        if (pointerKind == HavenPointerKind.Touch
            && pointerButton == HavenPointerButton.Primary
            && FindScrollableAncestor(rawHit) is not null)
            _touchScrollOrigin = rawHit;
        var hitSelect = FindAncestor<Select>(rawHit);
        foreach (var expanded in root.DescendantsAndSelf().OfType<Select>().Where(select => select.IsExpanded && !ReferenceEquals(select, hitSelect)))
            expanded.IsExpanded = false;

        if (TryScrollBarHit(rawHit, point, out var scrollOwner, out var scrollGeometry))
        {
            // Popup row presses were admitted above. A scrollbar is a virtual
            // part of its exact container, never a child click/focus gesture.
            _pressed = null;
            _touchScrollOrigin = null;
            _scrollBarSequence = true;
            SetScrollBarHover(null);
            UpdateHover(null);
            // Dismissal/hover handlers may change the current scene. Bind
            // only to the still-visible original owner and fresh geometry.
            if (!ReferenceEquals(HitTest(point), scrollOwner)
                || !HavenVerticalScrollBar.TryGet(scrollOwner, VerticalScrollBarStyle, out scrollGeometry)
                || !scrollGeometry.Track.Contains(point))
                return;
            var grab = pointerButton == HavenPointerButton.Primary && scrollGeometry.ThumbContains(point)
                ? (double?)(point.Y - scrollGeometry.Thumb.Top) : null;
            var captured = new VerticalScrollBarCapture(scrollOwner, CapturePath(scrollOwner), scrollGeometry, grab, VerticalScrollBarStyle);
            if (!CapturePathIsCurrent(captured)) return;
            _scrollBarCapture = captured;
            foreach (var node in captured.Path) node.InvalidationRaised += ScrollBarOwnerInvalidated;
            if (pointerButton == HavenPointerButton.Primary)
            {
                if (grab is not null)
                    scrollOwner.ScrollThumbState = HavenScrollThumbState.Dragging;
                else
                    scrollOwner.ScrollBy(0, point.Y < scrollGeometry.Thumb.Top
                        ? -scrollOwner.ViewportSize.Height : scrollOwner.ViewportSize.Height);
            }
            return;
        }

        var pointerTargetElement = FindPointerTarget(rawHit);
        _pressed = pointerTargetElement ?? ResolveInteractionTarget(rawHit);
        if (_pressed is null) return;

        var input = FindAncestor<Input>(rawHit);
        var inputWasFocused = input is not null && ReferenceEquals(_focused, input);
        var selectionAnchor = input is null ? 0 : input.HasSelection ? input.SelectionAnchor : input.CaretIndex;

        _pressed.SetState(HavenElementState.Pressed, true);
        if (_pressed is Slider slider && pointerButton == HavenPointerButton.Primary) slider.SetFromPointer(point.X);
        if (pointerTargetElement is IHavenPointerInputTarget pointerTarget)
        {
            _pointerTarget = pointerTarget;
            _pointerTargetElement = pointerTargetElement;
            _pointerConsumed = pointerTarget.PointerPressed(PointerInput(pointerTargetElement, point, pointerKind, modifiers, pointerButton) with { ClickCount = clickCount });
        }
        if (_pressed.Accessibility.Focusable) Focus(_pressed, keyboard: false);

        if (input is not null && pointerButton == HavenPointerButton.Primary)
        {
            var caret = HitInputCaret(input, point);
            if (modifiers.Shift && inputWasFocused)
            {
                input.SetSelection(selectionAnchor, caret);
                _dragSelectionAnchor = selectionAnchor;
            }
            else
            {
                input.SetSelection(caret, caret);
                _dragSelectionAnchor = caret;
            }
            _dragInput = input;
            _pointerConsumed = true;
        }
    }

    public bool CancelPointer()
    {
        if (_scrollBarSequence)
        {
            EndScrollBarCapture();
            SetScrollBarHover(null);
            return true;
        }
        var released = _pressed;
        var pointerTarget = _pointerTarget;
        var pointerTargetElement = _pointerTargetElement;
        if (released is null && pointerTarget is null && _dragInput is null) return false;

        if (pointerTarget is not null && pointerTargetElement is not null)
            pointerTarget.PointerCancelled(PointerInput(pointerTargetElement, _lastPointerPoint, _activePointerKind, _lastPointerModifiers, _activePointerButton));

        released?.SetState(HavenElementState.Pressed, false);
        _pressed = null;
        _pointerTarget = null;
        _pointerTargetElement = null;
        _dragInput = null;
        _pointerConsumed = false;
        _touchScrollOrigin = null;
        _touchScrollStarted = false;
        _activePointerKind = HavenPointerKind.Mouse;
        _activePointerButton = HavenPointerButton.Primary;
        return true;
    }

    public bool PointerReleased(HavenPoint point, HavenInputModifiers modifiers = default)
    {
        if (_scrollBarSequence)
        {
            MoveScrollBarCapture(point);
            EndScrollBarCapture();
            _lastPointerPoint = point;
            _lastPointerModifiers = modifiers;
            UpdatePointerHover(point);
            return true;
        }
        var released = _pressed;
        if (released is null) return false;
        var pointerButton = _activePointerButton;

        if (released is Select popupSelect && pointerButton == HavenPointerButton.Primary && popupSelect.IsExpanded)
        {
            var popup = popupSelect.GetPopupLayout(root.Bounds);
            if (popup is not null && popup.Bounds.Contains(point))
            {
                var item = popup.Items.FirstOrDefault(item => item.Bounds.Contains(point));
                released.SetState(HavenElementState.Pressed, false);
                _pressed = null;
                _pointerTarget = null;
                _pointerTargetElement = null;
                _dragInput = null;
                _pointerConsumed = false;
                _touchScrollOrigin = null;
                _touchScrollStarted = false;
                _activePointerKind = HavenPointerKind.Mouse;
                _activePointerButton = HavenPointerButton.Primary;
                if (item is not null)
                {
                    popupSelect.SelectedIndex = item.Index;
                    popupSelect.IsExpanded = false;
                }
                return true;
            }
        }

        if (released is Slider slider && pointerButton == HavenPointerButton.Primary) slider.SetFromPointer(point.X);
        if (_dragInput is not null && _activePointerButton == HavenPointerButton.Primary)
            _dragInput.SetSelection(_dragSelectionAnchor, HitInputCaret(_dragInput, point));

        var consumed = _pointerConsumed;
        if (_pointerTarget is not null && _pointerTargetElement is not null)
            consumed |= _pointerTarget.PointerReleased(PointerInput(_pointerTargetElement, point, _activePointerKind, modifiers, pointerButton));

        released.SetState(HavenElementState.Pressed, false);
        _pressed = null;
        _pointerTarget = null;
        _pointerTargetElement = null;
        _dragInput = null;
        _pointerConsumed = false;
        _touchScrollOrigin = null;
        _touchScrollStarted = false;
        _activePointerKind = HavenPointerKind.Mouse;
        _activePointerButton = HavenPointerButton.Primary;
        if (consumed) return true;
        if (!ReferenceEquals(ResolveInteractionTarget(HitTest(point)), released)) return false;
        if (pointerButton == HavenPointerButton.Secondary)
            released.InvokeSecondary();
        else if (pointerButton == HavenPointerButton.Primary)
            Activate(released);
        return true;
    }

    public bool Scroll(HavenPoint point, double deltaX, double deltaY)
    {
        foreach (var select in root.DescendantsAndSelf().OfType<Select>()
                     .Where(select => select.IsExpanded && IsInteractive(select))
                     .OrderByDescending(select => select.GetValue(HavenProperties.ZIndex)))
        {
            var popup = select.GetPopupLayout(root.Bounds);
            if (popup is null || !popup.Bounds.Contains(point)) continue;
            select.ScrollPopup(deltaY, root.Bounds);
            return true;
        }

        var remainingX = deltaX;
        var remainingY = deltaY;
        var changed = false;
        for (var element = HitTest(point); element is not null; element = element.Parent)
        {
            if (Math.Abs(remainingX) < .0001d && Math.Abs(remainingY) < .0001d) return true;
            if (element is IHavenScrollInputTarget scrollTarget
                && scrollTarget.PointerWheel(new HavenPoint(point.X - element.Bounds.X, point.Y - element.Bounds.Y), remainingX, remainingY))
                return true;
            if (element is Input { UsesBoundedMultilineViewport: true } input && IsInteractive(input)
                && InputVerticalScroll is { } scrollInput && double.IsFinite(remainingY))
            {
                var consumed = scrollInput(input, remainingY);
                if (double.IsFinite(consumed))
                {
                    consumed = Math.Clamp(consumed, Math.Min(remainingY, 0), Math.Max(remainingY, 0));
                    remainingY -= consumed;
                    changed |= Math.Abs(consumed) >= .0001d;
                    if (Math.Abs(remainingX) < .0001d && Math.Abs(remainingY) < .0001d) return changed;
                }
            }
            if (element is not Container container || container.GetValue(HavenProperties.Overflow) != HavenOverflow.Scroll) continue;
            changed |= ApplyContainerScroll(container, ref remainingX, ref remainingY);
        }
        return changed;
    }

    public bool TextInput(string? text)
    {
        RepairDetachedFocus();
        if (_focused is Input input) return input.InsertText(text);
        return _focused is IHavenTextInputTarget custom && custom.TextInput(text);
    }

    private void RepairDetachedFocus()
    {
        if (_focused is null || root.DescendantsAndSelf().Contains(_focused)) return;
        var stale = _focused;
        var stableName = stale.Name;
        stale.SetState(HavenElementState.Focused | HavenElementState.KeyboardFocus, false);
        _focused = null;
        if (string.IsNullOrWhiteSpace(stableName)) return;
        var replacement = root.DescendantsAndSelf().FirstOrDefault(element =>
            string.Equals(element.Name, stableName, StringComparison.Ordinal)
            && element.Accessibility.Focusable
            && IsInteractive(element));
        if (replacement is not null) Focus(replacement);
    }

    public bool PasteText(string? text)
    {
        if (_focused is Input input) return input.InsertText(text);
        return _focused is IHavenClipboardInputTarget custom && custom.Paste(text);
    }

    public string? Copy() => (_focused as IHavenClipboardInputTarget)?.Copy();
    public string? Cut() => (_focused as IHavenClipboardInputTarget)?.Cut();
    public bool Paste(string? text) => _focused is IHavenClipboardInputTarget target && target.Paste(text);

    public bool KeyDown(HavenKey key, bool shift) => KeyDown(key, new HavenInputModifiers(Shift: shift));

    public bool KeyDown(HavenKey key, HavenInputModifiers modifiers = default)
    {
        if (!modifiers.Control && !modifiers.Alt && !modifiers.Meta &&
            key is HavenKey.Escape or HavenKey.Tab or HavenKey.Up or HavenKey.Down or HavenKey.Home or HavenKey.End or HavenKey.Enter or HavenKey.Space &&
            root.Children.OfType<PopupMenu>().LastOrDefault(IsInteractive) is { } popup &&
            HandleMenuKey(popup, key, modifiers.Shift)) return true;
        var keyInput = new HavenKeyInput(key, ToKeyModifiers(modifiers));
        if (_focused is IHavenKeyboardInputTarget custom && custom.KeyDown(keyInput)) return true;
        if ((modifiers.Control || modifiers.Meta) && _focused is IHavenClipboardInputTarget clipboardTarget)
        {
            switch (key)
            {
                case HavenKey.C:
                {
                    var copied = clipboardTarget.Copy();
                    if (copied is null) return false;
                    ClipboardCopyRequested?.Invoke(copied);
                    return true;
                }
                case HavenKey.X:
                {
                    var cut = clipboardTarget.Cut();
                    if (cut is null) return false;
                    ClipboardCopyRequested?.Invoke(cut);
                    return true;
                }
                case HavenKey.V:
                    ClipboardPasteRequested?.Invoke();
                    return true;
            }
        }
        if (key == HavenKey.Tab) return MoveFocus(modifiers.Shift ? -1 : 1);

        if (_focused is Input input)
        {
            var command = modifiers.Control || modifiers.Meta;
            if (command)
            {
                switch (key)
                {
                    case HavenKey.A:
                        input.SelectAll();
                        return true;
                    case HavenKey.C:
                        if (input.HasSelection && input.CanExposeSecretToClipboard) ClipboardCopyRequested?.Invoke(input.SelectedText);
                        return true;
                    case HavenKey.X:
                        if (input.HasSelection && input.CanExposeSecretToClipboard)
                        {
                            ClipboardCopyRequested?.Invoke(input.SelectedText);
                            input.CutSelection();
                        }
                        return true;
                    case HavenKey.V:
                        ClipboardPasteRequested?.Invoke();
                        return true;
                    case HavenKey.Z:
                        if (modifiers.Shift) input.Redo(); else input.Undo();
                        return true;
                    case HavenKey.Y:
                        input.Redo();
                        return true;
                    case HavenKey.Enter:
                        InputSubmitted?.Invoke(input);
                        return true;
                    case HavenKey.Home:
                        input.PlaceCaretAtStart(modifiers.Shift);
                        return true;
                    case HavenKey.End:
                        input.PlaceCaretAtEnd(modifiers.Shift);
                        return true;
                }
            }

            switch (key)
            {
                case HavenKey.Left: return input.MoveCaret(-1, modifiers.Shift);
                case HavenKey.Right: return input.MoveCaret(1, modifiers.Shift);
                case HavenKey.Up when input.Multiline && InputCaretNavigation is not null: return NavigateInputCaret(input, HavenKey.Up, modifiers.Shift);
                case HavenKey.Down when input.Multiline && InputCaretNavigation is not null: return NavigateInputCaret(input, HavenKey.Down, modifiers.Shift);
                case HavenKey.Home when input.Multiline && InputCaretNavigation is not null: return NavigateInputCaret(input, HavenKey.Home, modifiers.Shift);
                case HavenKey.End when input.Multiline && InputCaretNavigation is not null: return NavigateInputCaret(input, HavenKey.End, modifiers.Shift);
                case HavenKey.Home: input.PlaceCaretAtStart(modifiers.Shift); return true;
                case HavenKey.End: input.PlaceCaretAtEnd(modifiers.Shift); return true;
                case HavenKey.Backspace: return input.Backspace();
                case HavenKey.Delete: return input.Delete();
                case HavenKey.Enter when input.Multiline && (!input.SubmitOnEnter || modifiers.Shift): return input.InsertText("\n");
                case HavenKey.Enter: InputSubmitted?.Invoke(input); return true;
                case HavenKey.Space: return false;
            }
        }
        if (_focused is Button tabButton && TryNavigateTab(tabButton, key)) return true;
        if (_focused is Slider slider)
        {
            if (key == HavenKey.Left || key == HavenKey.Down) { slider.Nudge(-1); return true; }
            if (key == HavenKey.Right || key == HavenKey.Up) { slider.Nudge(1); return true; }
        }
        if (_focused is Select select)
        {
            if (key == HavenKey.Left || key == HavenKey.Up) { select.MoveSelection(-1); return true; }
            if (key == HavenKey.Right || key == HavenKey.Down) { select.MoveSelection(1); return true; }
            if (key == HavenKey.Home) { select.SelectBoundary(false); return true; }
            if (key == HavenKey.End) { select.SelectBoundary(true); return true; }
            if (key == HavenKey.Escape && select.IsExpanded) { select.IsExpanded = false; return true; }
        }
        if (key == HavenKey.Space && _focused is IHavenTextInputTarget) return false;
        if (_focused is null || key is not (HavenKey.Enter or HavenKey.Space)) return false;
        _focused.SetState(HavenElementState.Pressed, true);
        return true;
    }

    private bool HandleMenuKey(PopupMenu menu, HavenKey key, bool shift)
    {
        if (key == HavenKey.Escape)
        {
            menu.Dismiss();
            Focus(root.DescendantsAndSelf().Contains(menu.Anchor) ? menu.Anchor : null);
            return true;
        }
        if (_focused is Input field && field.Parent == menu.Card && key is (HavenKey.Space or HavenKey.Home or HavenKey.End))
            return false;
        var choices = menu.Card.Children.Where(item => (item is Button or Input) && IsInteractive(item)).ToArray();
        if (choices.Length == 0) return true;
        var current = Array.FindIndex(choices, item => ReferenceEquals(item, _focused));
        if (key == HavenKey.Enter && current >= 0 && choices[current] is Input)
        {
            if (choices.OfType<Button>().FirstOrDefault() is { } match) Activate(match);
            return true;
        }
        if (key is HavenKey.Enter or HavenKey.Space)
        {
            if (current >= 0) return false; // The focussed Button owns press and release.
            Focus(choices[0]);
            return true;
        }
        var next = key switch
        {
            HavenKey.Home => 0,
            HavenKey.End => choices.Length - 1,
            HavenKey.Up => current <= 0 ? choices.Length - 1 : current - 1,
            HavenKey.Tab when shift => current <= 0 ? choices.Length - 1 : current - 1,
            _ => (current + 1) % choices.Length
        };
        var target = choices[next];
        Focus(target);
        var viewport = menu.Card.Bounds;
        if (target.Bounds.Y < viewport.Y + 6)
            menu.Card.ScrollBy(0, target.Bounds.Y - viewport.Y - 6);
        else if (target.Bounds.Bottom > viewport.Bottom - 6)
            menu.Card.ScrollBy(0, target.Bounds.Bottom - viewport.Bottom + 6);
        return true;
    }

    public bool KeyUp(HavenKey key)
    {
        if (_focused is IHavenKeyboardInputTarget custom)
        {
            var focusedBeforeKeyUp = _focused;
            var wasPressed = focusedBeforeKeyUp.State.HasFlag(HavenElementState.Pressed);
            if (custom.KeyUp(new HavenKeyInput(key, HavenKeyModifiers.None)))
            {
                // Canonical Button handles its own Enter/Space pressed state and Invoke(),
                // so the router's generic Activate() path is not reached. Preserve pointer
                // parity by executing the same declarative ClickActions after a successful
                // keyboard activation, without invoking the button a second time.
                if (focusedBeforeKeyUp is Button button
                    && key is HavenKey.Enter or HavenKey.Space
                    && wasPressed
                    && !button.State.HasFlag(HavenElementState.Disabled))
                    _actions.ExecuteClick(root, button);
                return true;
            }
        }
        if (key == HavenKey.Tab) return true;
        if (_focused is Button tabButton && IsTabButton(tabButton) && key is (HavenKey.Left or HavenKey.Right or HavenKey.Home or HavenKey.End)) return true;
        if (_focused is Input && key is HavenKey.Enter or HavenKey.Space or HavenKey.Left or HavenKey.Right or HavenKey.Up or HavenKey.Down or HavenKey.Home or HavenKey.End or HavenKey.Backspace or HavenKey.Delete or HavenKey.A or HavenKey.C or HavenKey.V or HavenKey.X or HavenKey.Y or HavenKey.Z) return true;
        if (_focused is Slider && key is HavenKey.Left or HavenKey.Right or HavenKey.Up or HavenKey.Down) return true;
        if (_focused is Select && key is HavenKey.Left or HavenKey.Right or HavenKey.Up or HavenKey.Down or HavenKey.Home or HavenKey.End or HavenKey.Escape) return true;
        if (key == HavenKey.Space && _focused is IHavenTextInputTarget) return false;
        if (_focused is null || key is not (HavenKey.Enter or HavenKey.Space)) return false;
        _focused.SetState(HavenElementState.Pressed, false);
        Activate(_focused);
        return true;
    }

    private static HavenKeyModifiers ToKeyModifiers(HavenInputModifiers modifiers)
    {
        var result = HavenKeyModifiers.None;
        if (modifiers.Shift) result |= HavenKeyModifiers.Shift;
        if (modifiers.Control) result |= HavenKeyModifiers.Control;
        if (modifiers.Alt) result |= HavenKeyModifiers.Alt;
        if (modifiers.Meta) result |= HavenKeyModifiers.Meta;
        return result;
    }

    private static bool IsTabButton(Button button)
    {
        for (var element = button.Parent; element is not null; element = element.Parent)
        {
            if (element is not TabStrip strip) continue;
            for (var i = 0; i < strip.ItemButtons.Count; i++)
                if (ReferenceEquals(strip.ItemButtons[i], button)) return true;
            return false;
        }
        return false;
    }

    private bool TryNavigateTab(Button currentButton, HavenKey key)
    {
        if (key is not (HavenKey.Left or HavenKey.Right or HavenKey.Home or HavenKey.End)) return false;
        TabStrip? strip = null;
        for (var element = currentButton.Parent; element is not null; element = element.Parent)
        {
            if (element is not TabStrip candidate) continue;
            strip = candidate;
            break;
        }
        if (strip is null || strip.ItemButtons.Count == 0) return false;

        var currentIndex = -1;
        for (var i = 0; i < strip.ItemButtons.Count; i++)
        {
            if (!ReferenceEquals(strip.ItemButtons[i], currentButton)) continue;
            currentIndex = i;
            break;
        }
        if (currentIndex < 0) return false;

        var nextIndex = key switch
        {
            HavenKey.Left => (currentIndex - 1 + strip.ItemButtons.Count) % strip.ItemButtons.Count,
            HavenKey.Right => (currentIndex + 1) % strip.ItemButtons.Count,
            HavenKey.Home => 0,
            HavenKey.End => strip.ItemButtons.Count - 1,
            _ => currentIndex
        };
        var target = strip.ItemButtons[nextIndex];
        if (ReferenceEquals(target, currentButton)) return true;
        Focus(target);
        strip.EnsureVisible(target);
        Activate(target);
        return true;
    }

    private bool NavigateInputCaret(Input input, HavenKey key, bool extendSelection)
    {
        var resolver = InputCaretNavigation;
        if (resolver is null) return false;
        var target = Math.Clamp(resolver(input, key), 0, input.Text.Length);
        if (extendSelection)
        {
            var anchor = input.HasSelection ? input.SelectionAnchor : input.CaretIndex;
            input.SetSelection(anchor, target);
        }
        else
        {
            input.SetSelection(target, target);
        }
        return true;
    }

    public bool DismissPopups(Select? except = null)
    {
        var changed = false;
        foreach (var select in root.DescendantsAndSelf().OfType<Select>().Where(select => select.IsExpanded && !ReferenceEquals(select, except)))
        {
            select.IsExpanded = false;
            changed = true;
        }
        return changed;
    }

    public void Focus(HavenElement? element) => Focus(element, keyboard: true);

    private void Focus(HavenElement? element, bool keyboard)
    {
        if (ReferenceEquals(_focused, element))
        {
            _focused?.SetState(HavenElementState.KeyboardFocus, keyboard);
            return;
        }
        var next = element is { Accessibility.Focusable: true } && IsInteractive(element) ? element : null;
        DismissPopups(next as Select);
        _focused?.SetState(HavenElementState.Focused | HavenElementState.KeyboardFocus, false);
        _focused = next;
        if (_focused is Input input) input.PlaceCaretAtEnd();
        _focused?.SetState(HavenElementState.Focused, true);
        _focused?.SetState(HavenElementState.KeyboardFocus, keyboard);
    }

    private bool MoveFocus(int direction)
    {
        var focusable = root.DescendantsAndSelf().Where(element => element.Accessibility.Focusable && IsInteractive(element)).ToArray();
        if (focusable.Length == 0) return false;
        var current = Array.IndexOf(focusable, _focused);
        var next = current < 0
            ? direction < 0 ? focusable.Length - 1 : 0
            : (current + direction + focusable.Length) % focusable.Length;
        Focus(focusable[next]);
        return true;
    }

    private int HitInputCaret(Input input, HavenPoint globalPoint)
    {
        var local = new HavenPoint(globalPoint.X - input.Bounds.X, globalPoint.Y - input.Bounds.Y);
        var value = InputCaretHitTest?.Invoke(input, local) ?? input.CaretIndex;
        return Math.Clamp(value, 0, input.Text.Length);
    }

    private bool TryScrollBarHit(HavenElement? hit, HavenPoint point,
        out Container owner, out HavenVerticalScrollBar geometry)
    {
        geometry = default;
        if (hit is Container { VerticalScrollBarEnabled: true } container
            && InPotentialScrollGutter(container, point, VerticalScrollBarStyle)
            && HavenVerticalScrollBar.TryGet(container, VerticalScrollBarStyle, out geometry)
            && geometry.Track.Contains(point))
        {
            owner = container;
            return true;
        }
        owner = null!;
        return false;
    }

    private bool IsSelectPopupAt(HavenPoint point) =>
        root.DescendantsAndSelf().OfType<Select>().Any(select => select.IsExpanded
            && IsInteractive(select) && select.GetPopupLayout(root.Bounds)?.Bounds.Contains(point) == true);

    private void UpdatePointerHover(HavenPoint point)
    {
        var hit = HitTest(point);
        if (TryScrollBarHit(hit, point, out var owner, out _) && !IsSelectPopupAt(point))
        {
            SetScrollBarHover(owner);
            UpdateHover(null);
            return;
        }
        SetScrollBarHover(null);
        UpdateHover(hit);
    }

    private void SetScrollBarHover(Container? owner)
    {
        if (ReferenceEquals(owner, _scrollBarHover)) return;
        if (_scrollBarHover is { } previous) previous.ScrollThumbState = HavenScrollThumbState.Normal;
        _scrollBarHover = owner;
        if (owner is not null) owner.ScrollThumbState = HavenScrollThumbState.Hovered;
    }

    private static HavenElement[] CapturePath(Container owner)
    {
        var path = new List<HavenElement>();
        for (HavenElement? current = owner; current is not null; current = current.Parent)
            path.Add(current);
        return path.ToArray();
    }

    private void MoveScrollBarCapture(HavenPoint point)
    {
        if (_scrollBarCapture is not { } captured) return;
        if (!CapturePathIsCurrent(captured)
            || captured.Style != VerticalScrollBarStyle
            || !HavenVerticalScrollBar.TryGet(captured.Owner, VerticalScrollBarStyle, out var geometry)
            || geometry.Track != captured.Geometry.Track
            || geometry.Thumb.Height != captured.Geometry.Thumb.Height
            || geometry.Thumb.Width != captured.Geometry.Thumb.Width
            || geometry.MaxScroll != captured.Geometry.MaxScroll
            || !ReferenceEquals(HitTest(new HavenPoint(geometry.Track.Left + geometry.Track.Width / 2,
                geometry.Track.Top + geometry.Track.Height / 2)), captured.Owner)
            || root.Children.OfType<PopupMenu>().Any(IsInteractive)
            || root.DescendantsAndSelf().OfType<Select>().Any(select => select.IsExpanded && IsInteractive(select)))
        {
            // Keep consuming the original native sequence, but revoke its
            // authority to affect a changed, obscured or detached owner.
            RevokeScrollBarCapture();
            return;
        }
        if (captured.GrabOffset is { } grab && double.IsFinite(point.Y))
            captured.Owner.ScrollY = geometry.ScrollAt(point.Y - grab);
    }

    private bool CapturePathIsCurrent(VerticalScrollBarCapture captured)
    {
        if (!captured.Owner.VerticalScrollBarEnabled
            || captured.Owner.GetValue(HavenProperties.Overflow) != HavenOverflow.Scroll
            || captured.Path.Length == 0 || !ReferenceEquals(captured.Path[^1], root))
            return false;
        HavenElement? current = captured.Owner;
        foreach (var expected in captured.Path)
        {
            if (!ReferenceEquals(current, expected) || !HavenVerticalScrollBar.IsAvailable(expected))
                return false;
            current = expected.Parent;
        }
        return current is null;
    }

    private void ScrollBarOwnerInvalidated(HavenElement node, HavenInvalidationKinds kinds)
    {
        // Revoke immediately if the exact owner/path becomes unavailable or
        // detached, even if later reattached before the next pointer sample.
        // No geometry/layout query is made from this invalidation callback.
        if (_scrollBarCapture is { } captured && !CapturePathIsCurrent(captured))
            RevokeScrollBarCapture();
    }

    private void RevokeScrollBarCapture()
    {
        if (_scrollBarCapture is not { } captured) return;
        _scrollBarCapture = null;
        foreach (var node in captured.Path) node.InvalidationRaised -= ScrollBarOwnerInvalidated;
        captured.Owner.ScrollThumbState = HavenScrollThumbState.Normal;
    }

    private void EndScrollBarCapture()
    {
        RevokeScrollBarCapture();
        _scrollBarSequence = false;
        _touchScrollOrigin = null;
        _touchScrollStarted = false;
        _activePointerKind = HavenPointerKind.Mouse;
        _activePointerButton = HavenPointerButton.Primary;
    }

    private void UpdateHover(HavenElement? rawHit)
    {
        var hoverTarget = FindPointerTarget(rawHit);
        if (!ReferenceEquals(hoverTarget, _hoverTargetElement))
            (_hoverTargetElement as IHavenHoverInputTarget)?.PointerHovered(null);
        _hoverTargetElement = hoverTarget;
        if (hoverTarget is IHavenHoverInputTarget hover)
            hover.PointerHovered(new HavenPoint(_lastPointerPoint.X - hoverTarget.Bounds.X, _lastPointerPoint.Y - hoverTarget.Bounds.Y));
        var nextPath = new HashSet<HavenElement>();
        for (var element = rawHit; element is not null; element = element.Parent)
            if (element.GetValue(HavenProperties.Hover) == true) nextPath.Add(element);

        foreach (var element in _hoverPath.Where(element => !nextPath.Contains(element)).ToArray())
            element.SetState(HavenElementState.Hover, false);
        foreach (var element in nextPath.Where(element => !_hoverPath.Contains(element)))
            element.SetState(HavenElementState.Hover, true);

        _hoverPath.Clear();
        _hoverPath.UnionWith(nextPath);
        _hovered = ResolveInteractionTarget(rawHit);
    }

    private static HavenElement? ResolveInteractionTarget(HavenElement? element)
    {
        for (var current = element; current is not null; current = current.Parent)
            if (current is IHavenPointerInputTarget || current.Accessibility.Focusable) return current;
        return element;
    }

    private static HavenElement? FindPointerTarget(HavenElement? element)
    {
        for (var current = element; current is not null; current = current.Parent)
            if (current is IHavenPointerInputTarget) return current;
        return null;
    }

    private static Container? FindScrollableAncestor(HavenElement? element)
    {
        for (var current = element; current is not null; current = current.Parent)
            if (current is Container container
                && container.GetValue(HavenProperties.Overflow) == HavenOverflow.Scroll
                && (container.MaxScrollX > .0001d || container.MaxScrollY > .0001d))
                return container;
        return null;
    }

    private static bool ScrollContainerAncestors(HavenElement origin, double deltaX, double deltaY)
    {
        var remainingX = deltaX;
        var remainingY = deltaY;
        var changed = false;
        for (HavenElement? current = origin; current is not null; current = current.Parent)
        {
            if (current is not Container container || container.GetValue(HavenProperties.Overflow) != HavenOverflow.Scroll) continue;
            changed |= ApplyContainerScroll(container, ref remainingX, ref remainingY);
            if (Math.Abs(remainingX) < .0001d && Math.Abs(remainingY) < .0001d) break;
        }
        return changed;
    }

    private static bool ApplyContainerScroll(Container container, ref double remainingX, ref double remainingY)
    {
        var beforeX = container.ScrollX;
        var beforeY = container.ScrollY;
        container.ScrollBy(remainingX, remainingY);
        var consumedX = container.ScrollX - beforeX;
        var consumedY = container.ScrollY - beforeY;
        remainingX -= consumedX;
        remainingY -= consumedY;
        return Math.Abs(consumedX) >= .0001d || Math.Abs(consumedY) >= .0001d;
    }

    private static T? FindAncestor<T>(HavenElement? element) where T : HavenElement
    {
        for (var current = element; current is not null; current = current.Parent)
            if (current is T match) return match;
        return null;
    }

    private static bool IsInteractive(HavenElement element) =>
        element.IsIncluded
        && element.GetValue(HavenProperties.Visibility) == HavenVisibility.Visible
        && element.GetValue(HavenProperties.Enabled)
        && element.GetValue(HavenProperties.PointerEvents) != HavenPointerEvents.None;

    private static HavenPointerInput PointerInput(
        HavenElement element,
        HavenPoint point,
        HavenPointerKind pointerKind,
        HavenInputModifiers modifiers,
        HavenPointerButton button) =>
        new(point, new HavenPoint(point.X - element.Bounds.X, point.Y - element.Bounds.Y), pointerKind, ToKeyModifiers(modifiers), button);

    private void Activate(HavenElement element)
    {
        switch (element)
        {
            case Toggle toggle: toggle.ToggleValue(); break;
            case Select select: select.IsExpanded = !select.IsExpanded; break;
        }
        element.Invoke();
        _actions.ExecuteClick(root, element);
    }

    private static bool InPotentialScrollGutter(Container owner, HavenPoint point, HavenVerticalScrollBarStyle style)
    {
        // Exactly the candidate hit rectangle, before inspecting the path and
        // descendants. Ordinary pointer samples outside the authored gutter
        // never pay for the scrollbar's conservative overlap check.
        var inner = owner.ScrollViewportBounds;
        var right = owner.Bounds.Right - 1;
        return point.X >= Math.Max(inner.Right, right - style.HitThickness) && point.X <= right
            && point.Y >= inner.Top && point.Y <= inner.Bottom;
    }

    private static HavenElement? HitTestCore(HavenElement element, HavenPoint point, HavenVerticalScrollBarStyle scrollBarStyle)
    {
        if (!element.IsIncluded
            || element.GetValue(HavenProperties.Visibility) != HavenVisibility.Visible
            || !element.GetValue(HavenProperties.Enabled)
            || element.GetValue(HavenProperties.PointerEvents) == HavenPointerEvents.None) return null;
        var clipsChildren = element.GetValue(HavenProperties.Clip)
            || element.GetValue(HavenProperties.Overflow) is HavenOverflow.Clip or HavenOverflow.Scroll;
        if (clipsChildren && !element.Bounds.Contains(point)) return null;
        if (element is Container { VerticalScrollBarEnabled: true } owner
            && InPotentialScrollGutter(owner, point, scrollBarStyle)
            && HavenVerticalScrollBar.TryGet(owner, scrollBarStyle, out var scrollBar)
            && scrollBar.Track.Contains(point))
            return owner;
        foreach (var child in element.Children.Select((value, index) => (value, index)).OrderByDescending(item => item.value.GetValue(HavenProperties.ZIndex)).ThenByDescending(item => item.index).Select(item => item.value))
        {
            if (!child.IsIncluded) continue;
            var hit = HitTestCore(child, point, scrollBarStyle);
            if (hit is not null) return hit;
        }
        if (element.GetValue(HavenProperties.PointerEvents) == HavenPointerEvents.ChildrenOnly) return null;
        return element.Bounds.Contains(point) ? element : null;
    }
}
