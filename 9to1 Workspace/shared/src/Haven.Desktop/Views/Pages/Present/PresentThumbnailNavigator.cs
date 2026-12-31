using Haven.Core;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed class PresentThumbnailNavigator : HavenElement, IHavenDrawCommandSource, IHavenPointerInputTarget, IHavenScrollInputTarget, IHavenKeyboardInputTarget
{
    private Action<HavenDrawingContext, PresentDocument, PresentSlide, HavenRect, double>? _previewRenderer;
    internal void SetPreviewRenderer(Action<HavenDrawingContext, PresentDocument, PresentSlide, HavenRect, double> renderer)
    { _previewRenderer = renderer ?? throw new ArgumentNullException(nameof(renderer)); Invalidate(); }
    private const double HorizontalPadding = 10;
    private const double VerticalPadding = 8;
    private const double ItemGap = 12;
    private const double LabelHeight = 30;
    private const double DragThresholdSquared = 25;

    private PresentDocument? _document;
    private int _selectedIndex;
    private Guid _selectedSlideId;
    // s8.B.c.ii.1: Shift-click selects a contiguous range from the anchor and
    // Ctrl/Cmd-click toggles individual slides; the active slide keeps its
    // accent outline and multi-selection uses a separate treatment.
    private readonly SortedSet<int> _multiSelected = [];
    private int _anchorIndex;
    private bool _pressShift;
    private bool _pressToggle;
    private HavenSize? _viewportSize;
    private double _scrollOffset;
    private int? _pressedIndex;
    private HavenPoint _pressPoint;
    private bool _dragging;
    private int _dropIndex = -1;

    public PresentThumbnailNavigator()
    {
        Name = "Present.Slides.Navigator";
        Accessibility.Role = HavenAccessibleRole.List;
        Accessibility.Focusable = true;
        Accessibility.AccessibleName = "Slide thumbnails";
        Accessibility.Description = "Scroll, select, and drag slides to reorder them.";
        SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SetValue(HavenProperties.Height, HavenLength.Percent(100));
        SetValue(HavenProperties.MinHeight, HavenLength.Px(300));
        SetValue(HavenProperties.Clip, true);
        SetValue(HavenProperties.Background, "Transparent");
    }

    public event EventHandler? PasteRequested;
    public event Action<int>? SlideSelected;
    public event Action<int, int>? SlideReorderRequested;
    public event Action<IReadOnlyList<int>>? SlidesSelectionChanged;
    public event Action<IReadOnlyList<int>, int>? SlidesReorderRequested;
    public IReadOnlyList<int> SelectedIndices => _multiSelected.ToArray();
    public bool IsMultiSelected(int index) => _multiSelected.Contains(index);

    public int SelectedIndex => _selectedIndex;
    public double ScrollOffset => _scrollOffset;
    public int SlideCount => _document?.Slides.Count ?? 0;

    // Logical automation items describe the same retained thumbnail geometry
    // drawn and hit-tested below; they never add visual child elements.
    internal IReadOnlyList<PresentThumbnailItem> GetVisibleItems()
    {
        SynchronizeViewport();
        if (_document is null || Bounds.Width <= 1 || Bounds.Height <= 1) return [];
        var items = new List<PresentThumbnailItem>();
        var itemWidth = Math.Max(40, Bounds.Width - HorizontalPadding * 2);
        var itemHeight = ThumbnailHeight(itemWidth) + LabelHeight;
        var stride = itemHeight + ItemGap;
        var first = Math.Max(0, (int)Math.Floor((_scrollOffset - VerticalPadding) / stride));
        var last = Math.Min(_document.Slides.Count - 1, (int)Math.Ceiling((_scrollOffset + Bounds.Height) / stride));
        for (var index = first; index <= last; index++)
        {
            var rect = ItemBounds(index, itemWidth, itemHeight);
            var left = Math.Max(rect.Left, Bounds.Left);
            var top = Math.Max(rect.Top, Bounds.Top);
            var right = Math.Min(rect.Right, Bounds.Right);
            var bottom = Math.Min(rect.Bottom, Bounds.Bottom);
            if (right <= left || bottom <= top) continue;
            var slide = _document.Slides[index];
            var title = string.IsNullOrWhiteSpace(slide.Title) ? "Untitled slide" : slide.Title.Trim();
            items.Add(new PresentThumbnailItem(slide.Id, $"Slide {index + 1}: {title}",
                new HavenRect(left, top, right - left, bottom - top), index == _selectedIndex));
        }
        return items;
    }

    internal bool ActivateSlide(Guid slideId)
    {
        if (_document is null) return false;
        var index = _document.Slides.FindIndex(slide => slide.Id == slideId);
        return index >= 0 && SelectKeyboardSlide(index);
    }

    internal void RefreshText() => Invalidate(HavenInvalidationKinds.Paint);

    public void SetDocument(PresentDocument document, int selectedIndex, IReadOnlyCollection<Guid>? selectedSlideIds = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Normalize();
        var index = Math.Clamp(selectedIndex, 0, Math.Max(0, document.Slides.Count - 1));
        var slideId = document.Slides[index].Id;
        var selectionChanged = _document?.Id != document.Id || _selectedIndex != index || _selectedSlideId != slideId;
        // A slide can be inserted, moved or deleted on the same mutable document.
        // The editor's primary slide always owns the canvas and the rail outline.
        var newDeck = _document?.Id != document.Id;
        _document = document;
        _selectedIndex = index;
        _selectedSlideId = slideId;
        _multiSelected.Clear();
        _multiSelected.Add(index);
        if (selectedSlideIds is { Count: > 1 })
        {
            var ids = selectedSlideIds.ToHashSet();
            for (var i = 0; i < document.Slides.Count; i++)
                if (ids.Contains(document.Slides[i].Id)) _multiSelected.Add(i);
        }
        if (newDeck || _multiSelected.Count == 1 || !_multiSelected.Contains(_anchorIndex))
            _anchorIndex = index;
        _pressedIndex = null;
        _dragging = false;
        _dropIndex = -1;
        ClampScroll();
        // A binding/status refresh must not undo the user browsing other slides.
        if (selectionChanged) EnsureSelectedVisible();
        Accessibility.Description = $"{_document.Slides.Count} slides. Slide {_selectedIndex + 1} selected. Scroll, select, or drag a thumbnail to reorder.";
        Invalidate();
    }

    public bool PointerPressed(HavenPointerInput input)
    {
        if (_document is null || _document.Slides.Count == 0) return false;
        var index = IndexAt(input.LocalPosition);
        if (index < 0) return false;
        _pressedIndex = index;
        _pressShift = input.Modifiers.HasFlag(HavenKeyModifiers.Shift);
        _pressToggle = input.Modifiers.HasFlag(HavenKeyModifiers.Control) || input.Modifiers.HasFlag(HavenKeyModifiers.Meta);
        _pressPoint = input.LocalPosition;
        _dragging = false;
        _dropIndex = index;
        Invalidate();
        return true;
    }

    public bool PointerMoved(HavenPointerInput input)
    {
        if (_pressedIndex is null || _document is null) return false;
        var dx = input.LocalPosition.X - _pressPoint.X;
        var dy = input.LocalPosition.Y - _pressPoint.Y;
        if (!_dragging && dx * dx + dy * dy < DragThresholdSquared) return true;
        _dragging = true;
        AutoScroll(input.LocalPosition.Y);
        _dropIndex = DropIndexAt(input.LocalPosition.Y);
        Invalidate();
        return true;
    }

    public bool PointerReleased(HavenPointerInput input)
    {
        if (_pressedIndex is not { } pressed || _document is null) return false;
        var wasDragging = _dragging;
        var target = wasDragging ? DropIndexAt(input.LocalPosition.Y) : pressed;
        _pressedIndex = null;
        _dragging = false;
        _dropIndex = -1;
        if (wasDragging)
        {
            // Dragging a member of a multi-selection moves the whole set in
            // its existing relative order (s8.B.c.ii.2).
            if (_multiSelected.Count > 1 && _multiSelected.Contains(pressed))
            {
                if (target >= 0) SlidesReorderRequested?.Invoke(SelectedIndices, target);
            }
            else if (target >= 0 && target != pressed) SlideReorderRequested?.Invoke(pressed, target);
        }
        else if (_pressShift)
        {
            _multiSelected.Clear();
            for (var i = Math.Min(_anchorIndex, pressed); i <= Math.Max(_anchorIndex, pressed); i++) _multiSelected.Add(i);
            _selectedIndex = pressed;
            EnsureSelectedVisible();
            UpdateAccessibilityDescription();
            SlidesSelectionChanged?.Invoke(SelectedIndices);
            SlideSelected?.Invoke(pressed);
        }
        else if (_pressToggle)
        {
            if (!_multiSelected.Remove(pressed)) _multiSelected.Add(pressed);
            if (_multiSelected.Count == 0) _multiSelected.Add(pressed);
            _anchorIndex = pressed;
            _selectedIndex = _multiSelected.Contains(pressed) ? pressed : _multiSelected.Min;
            EnsureSelectedVisible();
            UpdateAccessibilityDescription();
            SlidesSelectionChanged?.Invoke(SelectedIndices);
            SlideSelected?.Invoke(_selectedIndex);
        }
        else
        {
            _multiSelected.Clear();
            _multiSelected.Add(pressed);
            _anchorIndex = pressed;
            _selectedIndex = pressed;
            SlideSelected?.Invoke(pressed);
        }
        Invalidate();
        return true;
    }

    public bool PointerWheel(HavenPoint localPosition, double deltaX, double deltaY)
    {
        if (_document is null || _document.Slides.Count == 0 || !double.IsFinite(deltaY) || Math.Abs(deltaY) < .001) return false;
        SynchronizeViewport();
        var before = _scrollOffset;
        // HavenInputRouter receives logical scroll pixels, already converted by
        // the backend. Positive Y moves down; do not invert or multiply again.
        _scrollOffset += deltaY;
        ClampScroll();
        if (Math.Abs(before - _scrollOffset) < .001) return false;
        Invalidate();
        return true;
    }

    public bool KeyDown(HavenKeyInput input)
    {
        if (_document is null || _document.Slides.Count == 0) return false;
        if (input.Key == HavenKey.Escape)
        {
            if (!_dragging && _pressedIndex is null) return false;
            _pressedIndex = null; _dragging = false; _dropIndex = -1; Invalidate(); return true;
        }
        // The selected slide is already the destination. Keep keyboard
        // navigation here until the editor accepts the incoming objects.
        if (input.Key == HavenKey.V && input.PrimaryModifier && !input.Shift && !input.Alt &&
            !_dragging && _pressedIndex is null && _multiSelected.Count == 1 &&
            _multiSelected.Contains(_selectedIndex) && PasteRequested is { } paste)
        {
            paste(this, EventArgs.Empty);
            return true;
        }
        if (input.PrimaryModifier && input.Key == HavenKey.Up) return RequestKeyboardReorder(-1);
        if (input.PrimaryModifier && input.Key == HavenKey.Down) return RequestKeyboardReorder(1);
        if (input.Shift && input.Key == HavenKey.Up) return ExtendSelection(-1);
        if (input.Shift && input.Key == HavenKey.Down) return ExtendSelection(1);
        return input.Key switch
        {
            HavenKey.Up => SelectKeyboardSlide(_selectedIndex - 1),
            HavenKey.Down => SelectKeyboardSlide(_selectedIndex + 1),
            HavenKey.Home => SelectKeyboardSlide(0),
            HavenKey.End => SelectKeyboardSlide(_document.Slides.Count - 1),
            _ => false
        };
    }

    public bool KeyUp(HavenKeyInput input) => input.Key is HavenKey.Up or HavenKey.Down or HavenKey.Home or HavenKey.End;

    private bool SelectKeyboardSlide(int index)
    {
        if (_document is null || _document.Slides.Count == 0) return false;
        SynchronizeViewport();
        var target = Math.Clamp(index, 0, _document.Slides.Count - 1);
        if (target == _selectedIndex)
        {
            // Home/End can reveal a selected slide that the user scrolled away.
            EnsureSelectedVisible();
            Invalidate();
            return true;
        }
        _selectedIndex = target;
        // Plain keyboard navigation is a single selection, exactly like a plain
        // pointer press: keep the multi-selection anchor in step. Without this,
        // the render triggered by SlideSelected re-enters SetDocument, finds the
        // new index absent from the stale multi-selection, and snaps the
        // selection back to its minimum (Down appears to do nothing).
        _multiSelected.Clear();
        _multiSelected.Add(target);
        _anchorIndex = target;
        EnsureSelectedVisible();
        UpdateAccessibilityDescription();
        SlideSelected?.Invoke(target);
        Invalidate();
        return true;
    }

    private bool RequestKeyboardReorder(int delta)
    {
        if (_document is null || _document.Slides.Count < 2) return false;
        var target = Math.Clamp(_selectedIndex + delta, 0, _document.Slides.Count - 1);
        if (target == _selectedIndex) return true;
        var from = _selectedIndex;
        _selectedIndex = target;
        EnsureSelectedVisible();
        UpdateAccessibilityDescription();
        SlideReorderRequested?.Invoke(from, target);
        Invalidate();
        return true;
    }

    private bool ExtendSelection(int delta)
    {
        if (_document is null) return false;
        var target = Math.Clamp(_selectedIndex + delta, 0, _document.Slides.Count - 1);
        _multiSelected.Clear();
        for (var i = Math.Min(_anchorIndex, target); i <= Math.Max(_anchorIndex, target); i++) _multiSelected.Add(i);
        _selectedIndex = target;
        EnsureSelectedVisible();
        UpdateAccessibilityDescription();
        SlidesSelectionChanged?.Invoke(SelectedIndices);
        SlideSelected?.Invoke(target);
        Invalidate();
        return true;
    }

    private void UpdateAccessibilityDescription()
    {
        var count = _document?.Slides.Count ?? 0;
        Accessibility.Description = count == 0
            ? "No slides."
            : $"{count} slides. Slide {_selectedIndex + 1} selected. Use Up and Down to select, or Control plus Up and Down to reorder.";
    }

    public void Draw(HavenDrawingContext context, double opacity)
    {
        SynchronizeViewport();
        if (_document is null || Bounds.Width <= 1 || Bounds.Height <= 1) return;
        var itemWidth = Math.Max(40, Bounds.Width - HorizontalPadding * 2);
        var thumbHeight = ThumbnailHeight(itemWidth);
        var itemHeight = thumbHeight + LabelHeight;
        var stride = itemHeight + ItemGap;
        var first = Math.Max(0, (int)Math.Floor((_scrollOffset - VerticalPadding) / stride));
        var last = Math.Min(_document.Slides.Count - 1, (int)Math.Ceiling((_scrollOffset + Bounds.Height) / stride));
        context.Add(new HavenPushClipCommand(Bounds));
        for (var index = first; index <= last; index++)
        {
            var itemRect = ItemBounds(index, itemWidth, itemHeight);
            if (itemRect.Bottom < Bounds.Y || itemRect.Y > Bounds.Bottom) continue;
            DrawThumbnail(context, _document.Slides[index], index, itemRect, opacity);
        }
        if (_dragging && _dropIndex >= 0) DrawInsertionMarker(context, itemWidth, itemHeight, stride, opacity);
        DrawScrollbar(context, opacity);
        context.Add(new HavenPopClipCommand(Bounds));
    }

    private void DrawThumbnail(HavenDrawingContext context, PresentSlide slide, int index, HavenRect itemRect, double opacity)
    {
        var thumbRect = new HavenRect(itemRect.X, itemRect.Y, itemRect.Width, itemRect.Height - LabelHeight);
        var selected = index == _selectedIndex;
        var multi = _multiSelected.Contains(index) && !selected;
        context.Add(new HavenShadowCommand(thumbRect, new HavenShadow(new HavenSolidBrush(55, 0, 0, 0), 8, 0, 2, 0, .22), 5));
        var renderer = _previewRenderer ?? throw new InvalidOperationException("Present thumbnails require the owning slide renderer.");
        renderer(context, _document!, slide, thumbRect, opacity);
        if (selected || multi)
            context.Add(new HavenStrokeRoundedRectCommand(thumbRect,
                new HavenPen(new HavenTokenBrush("Accent"), selected ? 3 : 2), 7, opacity));
        var title = string.IsNullOrWhiteSpace(slide.Title) ? "Untitled slide" : slide.Title.Trim();

        var numberRect = new HavenRect(itemRect.X + 2, thumbRect.Bottom + 7, 24, LabelHeight - 7);
        context.Add(new HavenTextCommand(numberRect, new HavenTextLayout($"{index + 1}", "Montserrat", 11, 500, numberRect.Width, false), new HavenTokenBrush("TextSecondary"), opacity));
        var labelRect = new HavenRect(itemRect.X + 28, thumbRect.Bottom + 7, itemRect.Width - 30, LabelHeight - 7);
        var label = title.Replace('\r', ' ').Replace('\n', ' ').Trim();
        context.Add(new HavenTextCommand(labelRect, new HavenTextLayout(label, "Montserrat", 11, selected ? 600 : 500, labelRect.Width, false)
            { SingleLineEllipsis = true }, new HavenTokenBrush(selected ? "TextPrimary" : "TextSecondary"), opacity));
    }

    private void DrawInsertionMarker(HavenDrawingContext context, double itemWidth, double itemHeight, double stride, double opacity)
    {
        var y = VerticalPadding + _dropIndex * stride - _scrollOffset;
        if (_pressedIndex is { } pressed && _dropIndex > pressed) y += itemHeight;
        var start = new HavenPoint(Bounds.X + HorizontalPadding - 2, Bounds.Y + y - ItemGap / 2);
        var end = new HavenPoint(Bounds.X + HorizontalPadding + itemWidth + 2, start.Y);
        context.Add(new HavenLineCommand(start, end, new HavenPen(new HavenTokenBrush("Accent"), 3), opacity));
    }

    private void DrawScrollbar(HavenDrawingContext context, double opacity)
    {
        var contentHeight = ContentHeight();
        if (contentHeight <= Bounds.Height + 1) return;
        var trackHeight = Math.Max(20, Bounds.Height - 12);
        var thumbHeight = Math.Max(28, trackHeight * Bounds.Height / contentHeight);
        var maxScroll = Math.Max(1, contentHeight - Bounds.Height);
        var thumbY = Bounds.Y + 6 + (trackHeight - thumbHeight) * (_scrollOffset / maxScroll);
        context.Add(new HavenFillRoundedRectCommand(new HavenRect(Bounds.Right - 5, thumbY, 3, thumbHeight), new HavenTokenBrush("TextSecondary"), 2, opacity * .45));
    }

    private int IndexAt(HavenPoint local)
    {
        SynchronizeViewport();
        if (_document is null) return -1;
        var itemWidth = Math.Max(40, Bounds.Width - HorizontalPadding * 2);
        var stride = ThumbnailHeight(itemWidth) + LabelHeight + ItemGap;
        var contentY = local.Y + _scrollOffset - VerticalPadding;
        if (contentY < 0) return -1;
        var index = (int)(contentY / stride);
        if (index < 0 || index >= _document.Slides.Count) return -1;
        var within = contentY - index * stride;
        return within <= stride - ItemGap ? index : -1;
    }

    private int DropIndexAt(double localY)
    {
        if (_document is null || _document.Slides.Count == 0) return -1;
        var itemWidth = Math.Max(40, Bounds.Width - HorizontalPadding * 2);
        var stride = ThumbnailHeight(itemWidth) + LabelHeight + ItemGap;
        var contentY = localY + _scrollOffset - VerticalPadding;
        var index = (int)Math.Floor((contentY + stride / 2) / stride);
        return Math.Clamp(index, 0, _document.Slides.Count - 1);
    }

    private void AutoScroll(double localY)
    {
        if (Bounds.Height <= 1) return;
        const double edge = 44;
        if (localY < edge) _scrollOffset -= Math.Min(24, edge - localY);
        else if (localY > Bounds.Height - edge) _scrollOffset += Math.Min(24, localY - (Bounds.Height - edge));
        ClampScroll();
    }

    private void SynchronizeViewport()
    {
        if (_document is null || Bounds.Width <= 1 || Bounds.Height <= 1) return;
        var size = new HavenSize(Bounds.Width, Bounds.Height);
        if (_viewportSize == size) return;
        _viewportSize = size;
        // SetDocument can precede native arrange. Use the actual final viewport
        // before drawing, hit testing or exposing matching virtual slide items.
        ClampScroll();
        EnsureSelectedVisible();
    }

    private void EnsureSelectedVisible()
    {
        if (_document is null || Bounds.Height <= 1) return;
        var itemWidth = Math.Max(40, Bounds.Width - HorizontalPadding * 2);
        var itemHeight = ThumbnailHeight(itemWidth) + LabelHeight;
        var stride = itemHeight + ItemGap;
        var top = VerticalPadding + _selectedIndex * stride;
        var bottom = top + itemHeight;
        if (top < _scrollOffset) _scrollOffset = top;
        else if (bottom > _scrollOffset + Bounds.Height) _scrollOffset = bottom - Bounds.Height;
        ClampScroll();
    }

    private void ClampScroll()
    {
        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, ContentHeight() - Math.Max(0, Bounds.Height)));
    }

    private double ContentHeight()
    {
        if (_document is null || _document.Slides.Count == 0) return 0;
        var itemWidth = Math.Max(40, Bounds.Width - HorizontalPadding * 2);
        var itemHeight = ThumbnailHeight(itemWidth) + LabelHeight;
        return VerticalPadding * 2 + _document.Slides.Count * itemHeight + Math.Max(0, _document.Slides.Count - 1) * ItemGap;
    }

    private HavenRect ItemBounds(int index, double itemWidth, double itemHeight) =>
        new(Bounds.X + HorizontalPadding, Bounds.Y + VerticalPadding + index * (itemHeight + ItemGap) - _scrollOffset,
            itemWidth, itemHeight);

    private double ThumbnailHeight(double itemWidth) => Math.Max(36, itemWidth * (_document?.SlideSize.HeightInches ?? 7.5) / (_document?.SlideSize.WidthInches ?? 13.333333));


}

internal readonly record struct PresentThumbnailItem(Guid SlideId, string Name, HavenRect Bounds, bool IsSelected);
