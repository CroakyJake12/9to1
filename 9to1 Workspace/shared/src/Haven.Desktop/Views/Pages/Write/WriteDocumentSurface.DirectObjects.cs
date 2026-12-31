using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.Desktop.Views.Pages.Work;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WriteDocumentSurface
{
    private enum WriteObjectDragMode { None, Move, Resize }

    private Guid? _activeTableCellId;
    private int _tableCellCaret;
    private (Guid CellId, int Start, int Length)? _tableCellSelection;
    private WriteObjectDragMode _objectDragMode;
    private HavenPoint _objectDragStart;
    private HavenPoint _objectDragCurrent;
    private NotesBlock? _dragBlock;
    private long _dragRevision;
    private double _dragZoom;

    private void EndObjectGesture()
    {
        if (_objectDragMode != WriteObjectDragMode.None)
            Accessibility.Description = "Document editor. Select text, table cells, images or shapes to edit them directly.";
        _objectDragMode = WriteObjectDragMode.None;
        _startVectorTransform = null;
        _dragBlock = null;
    }

    public bool PointerCancelled(HavenPointerInput input) => OwnOriginalInput(() =>
    {
        var active = _pointerSelecting || _objectDragMode != WriteObjectDragMode.None;
        _pointerSelecting = false;
        EndObjectGesture();
        if (active) Invalidate();
        return active;
    });

    private double _startMediaWidth;
    private double _startMediaHeight;
    private DocumentVectorTransform? _startVectorTransform;
    private double _startVectorWidth, _startVectorHeight;

    public Guid? ActiveTableCellId => ActiveTableCell()?.Id;

    internal void SyncTableSelection()
    {
        _activeTableCellId = _editor?.SelectedTableCellId;
        _tableCellSelection = null;
        _tableCellCaret = Math.Clamp(_tableCellCaret, 0, ActiveTableCell()?.Text.Length ?? 0);
        RefreshAfterEdit();
    }

    /// <summary>Test hook: places the document caret without pointer geometry.</summary>
    internal void SetCaretForTest(Guid blockId, int offset)
    {
        _editor?.SetDocumentCaret(blockId, offset);
        Invalidate();
    }

    private string? SelectedTableText
    {
        get
        {
            if (_tableCellSelection is not { } selection || ActiveTableCell() is not { } cell || cell.Id != selection.CellId)
                return null;

            var start = Math.Clamp(selection.Start, 0, cell.Text.Length);
            var length = Math.Clamp(selection.Length, 0, cell.Text.Length - start);
            return length > 0 ? cell.Text.Substring(start, length) : null;
        }
    }

    internal int LaidOutPageCount
    {
        get { BuildLayout(); return _pages.Count; }
    }

    /// <summary>Laid-out paper rects for the current view (empty in Continuous); used to verify Book facing pages.</summary>
    internal IReadOnlyList<HavenRect> LaidOutPages
    {
        get { BuildLayout(); return _pages.ToArray(); }
    }

    internal bool TryGetBlockBounds(Guid blockId, out HavenRect bounds)
    {
        BuildLayout();
        var layout = _layouts.FirstOrDefault(value => value.Block.Id == blockId);
        if (layout is null) { bounds = default; return false; }
        bounds = DisplayRectLocal(layout);
        return true;
    }

    internal bool TryGetTableCellBounds(Guid cellId, out HavenRect bounds)
    {
        BuildLayout();
        foreach (var layout in _layouts.Where(value => value.Block.Kind == NotesBlockKind.Table))
        {
            var hit = BuildTableCellLayouts(layout).FirstOrDefault(value => value.Cell.Id == cellId);
            if (hit is not null) { bounds = hit.Rect; return true; }
        }
        bounds = default;
        return false;
    }

    internal bool SelectFindMatch(WriteFindResult match, string query)
    {
        if (_editor is null || string.IsNullOrEmpty(query)) return false;
        var block = _editor.Blocks().FirstOrDefault(value => value.Id == match.BlockId);
        if (block is null) return false;

        _pointerSelecting = false;
        _activeTableCellId = null;
        _tableCellSelection = null;
        if (IsTextBlock(block))
        {
            var text = TextOf(block);
            if (match.Offset < 0 || match.Offset + query.Length > text.Length) return false;
            _editor.SetDocumentCaret(block.Id, match.Offset);
            _editor.SetDocumentCaret(block.Id, match.Offset + query.Length, extendSelection: true);
        }
        else
        {
            _editor.SelectBlock(block.Id);
            if (block.Table is { } table)
            {
                var remainingOffset = match.Offset;
                var selectedCell = false;
                foreach (var cell in table.Rows.SelectMany(row => row.Cells))
                {
                    if (remainingOffset >= 0 && remainingOffset + query.Length <= cell.Text.Length)
                    {
                        _editor.SelectTableCell(block.Id, cell.Id);
                        _activeTableCellId = cell.Id;
                        _tableCellCaret = remainingOffset + query.Length;
                        _tableCellSelection = (cell.Id, remainingOffset, query.Length);
                        selectedCell = true;
                        break;
                    }

                    remainingOffset -= cell.Text.Length + Environment.NewLine.Length;
                }

                if (!selectedCell) return false;
            }
        }

        InvalidateDocument();
        return true;
    }

    internal void ClearFindSelection()
    {
        _pointerSelecting = false;
        _activeTableCellId = null;
        _tableCellSelection = null;
        if (_editor is { } editor)
        {
            var caret = editor.DocumentCaret;
            if (caret.BlockId != Guid.Empty)
                editor.SelectBlock(caret.BlockId, caret.Offset);
            else if (editor.Blocks().FirstOrDefault() is { } first)
                editor.SelectBlock(first.Id);
        }
        InvalidateDocument();
    }

    private bool DeleteTableCellSelection()
    {
        if (_editor is null || _tableCellSelection is not { } selection || ActiveTableCell() is not { } cell || cell.Id != selection.CellId)
            return false;

        var start = Math.Clamp(selection.Start, 0, cell.Text.Length);
        var length = Math.Clamp(selection.Length, 0, cell.Text.Length - start);
        _tableCellSelection = null;
        if (length > 0)
            _editor.UpdateTableCell(cell.Id, cell.Text.Remove(start, length));
        _tableCellCaret = start;
        InvalidateDocument();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        return length > 0;
    }

    private bool TryPointerPressSpecial(HavenPointerInput input)
    {
        if (_editor is null) return false;
        if (HitTableCell(input.LocalPosition) is { } tableHit)
        {
            _editor.SelectTableCell(tableHit.Block.Id, tableHit.Cell.Id);
            _activeTableCellId = tableHit.Cell.Id;
            _tableCellSelection = null;
            _tableCellCaret = CaretForCellPoint(tableHit, input.LocalPosition);
            if (input.ClickCount >= 2) SelectCellText(tableHit.Cell, notify: false);
            _pointerSelecting = false;
            EndObjectGesture();
            Accessibility.Description = $"Editing table cell {tableHit.Row + 1}, {tableHit.Column + 1}. Tab moves between cells.";
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
            return true;
        }

        // The selected handle straddles the object's edge. Test it before
        // body hit-testing, otherwise the outer half of the visible handle is
        // ignored and a normal corner drag can start a text selection instead.
        var selectedLayout = _layouts.LastOrDefault(layout => layout.Block.Id == _editor.SelectedBlockId &&
            (layout.Block.Kind is NotesBlockKind.Image or NotesBlockKind.Audio or NotesBlockKind.Video or NotesBlockKind.Shape));
        var onSelectedHandle = selectedLayout is not null && ResizeHandle(DisplayRectLocal(selectedLayout)).Contains(input.LocalPosition);
        var objectLayout = onSelectedHandle ? selectedLayout : _layouts.LastOrDefault(layout =>
            layout.Block.Kind is NotesBlockKind.Image or NotesBlockKind.Audio or NotesBlockKind.Video or NotesBlockKind.Shape &&
            DisplayRectLocal(layout).Contains(input.LocalPosition));
        if (objectLayout is null) return false;

        _editor.SelectBlock(objectLayout.Block.Id);
        _activeTableCellId = null;
        _tableCellSelection = null;
        _pointerSelecting = false;
        // The toolbar and page layout can change on selection. Only actual
        // pointer travel in the window should move an object.
        _objectDragStart = _objectDragCurrent = input.Position;
        _dragBlock = objectLayout.Block;
        _dragRevision = _editRevision;
        _dragZoom = _zoom;
        _objectDragMode = ResizeHandle(DisplayRectLocal(objectLayout)).Contains(input.LocalPosition) ? WriteObjectDragMode.Resize : WriteObjectDragMode.Move;
        if (objectLayout.Block.Media is { } media)
        {
            var rendered = DisplayRectLocal(objectLayout);
            _startMediaWidth = Math.Min(media.Width, rendered.Width / Math.Max(.001, _zoom));
            _startMediaHeight = Math.Min(media.Height, rendered.Height / Math.Max(.001, _zoom));
        }
        _startVectorTransform = objectLayout.Block.VectorShape is { } shape ? CloneTransform(shape.Transform) : null;
        if (_startVectorTransform is not null)
        {
            var dimensions = ShapeSize(objectLayout.Block, objectLayout.ContentRect.Width);
            _startVectorWidth = dimensions.Width / _zoom;
            _startVectorHeight = dimensions.Height / _zoom;
        }
        Accessibility.Description = _objectDragMode == WriteObjectDragMode.Resize
            ? "Resizing selected document object. Hold Shift while dragging to rotate."
            : "Moving selected document object.";
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
        return true;
    }

    private bool TryPointerMoveSpecial(HavenPointerInput input)
    {
        if (_objectDragMode == WriteObjectDragMode.None || _editor?.SelectedBlock is null) return false;
        _objectDragCurrent = input.Position;
        Invalidate();
        return true;
    }

    private bool TryPointerReleaseSpecial(HavenPointerInput input)
    {
        if (_objectDragMode == WriteObjectDragMode.None) return false;
        _objectDragCurrent = input.Position;
        if (_editor?.SelectedBlock is not { } block || !ReferenceEquals(_dragBlock, block) ||
            _editRevision != _dragRevision || _zoom != _dragZoom ||
            Math.Max(Math.Abs(input.Position.X - _objectDragStart.X), Math.Abs(input.Position.Y - _objectDragStart.Y)) < 2)
        {
            EndObjectGesture();
            Invalidate();
            return true;
        }
        var dx = (_objectDragCurrent.X - _objectDragStart.X) / Math.Max(.001, _zoom);
        var dy = (_objectDragCurrent.Y - _objectDragStart.Y) / Math.Max(.001, _zoom);
        var changed = false;

        if (block.Media is not null)
        {
            if (_objectDragMode == WriteObjectDragMode.Resize && (Math.Abs(dx) >= 1 || Math.Abs(dy) >= 1))
                changed = input.Modifiers.HasFlag(HavenKeyModifiers.Shift)
                    ? _editor.RotateSelectedMedia(dx * .35)
                    : _editor.ResizeSelectedMedia(_startMediaWidth + dx, _startMediaHeight + dy);
            else if (Math.Abs(dy) >= 24)
                changed = _editor.MoveSelected(dy < 0 ? -1 : 1);
        }
        else if (block.VectorShape is not null && _startVectorTransform is { } start)
        {
            var next = CloneTransform(start);
            if (_objectDragMode == WriteObjectDragMode.Resize)
            {
                if (input.Modifiers.HasFlag(HavenKeyModifiers.Shift)) next.RotationDegrees += dx * .35;
                else
                {
                    next.ScaleX = ClampScale(start.ScaleX * Math.Max(40 / _zoom, _startVectorWidth + dx) / _startVectorWidth);
                    next.ScaleY = ClampScale(start.ScaleY * Math.Max(40 / _zoom, _startVectorHeight + dy) / _startVectorHeight);
                }
            }
            else
            {
                next.TranslateX = start.TranslateX + dx;
                next.TranslateY = start.TranslateY + dy;
            }
            changed = _editor.UpdateSelectedCustomShape(shapeEditor => shapeEditor.SetTransform(next));
        }

        EndObjectGesture();
        if (changed) InvalidateDocument(); else Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool TryTableTextInput(string? text)
    {
        if (_editor is null || ActiveTableCell() is not { } cell || string.IsNullOrEmpty(text)) return false;
        var caret = Math.Clamp(_tableCellCaret, 0, cell.Text.Length);
        var selectionLength = 0;
        if (_tableCellSelection is { } selection && selection.CellId == cell.Id)
        {
            caret = Math.Clamp(selection.Start, 0, cell.Text.Length);
            selectionLength = Math.Clamp(selection.Length, 0, cell.Text.Length - caret);
        }
        var next = cell.Text.Remove(caret, selectionLength).Insert(caret, text);
        _editor.UpdateTableCell(cell.Id, next);
        _tableCellCaret = caret + text.Length;
        _tableCellSelection = null;
        InvalidateDocument();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void SelectCellText(NotesTableCell cell, bool notify = true)
    {
        _tableCellCaret = cell.Text.Length;
        _tableCellSelection = _tableCellCaret == 0 ? null : (cell.Id, 0, _tableCellCaret);
        if (!notify) return;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    private void MoveCellCaret(NotesTableCell cell, int offset, bool extend)
    {
        var anchor = _tableCellCaret;
        if (extend && _tableCellSelection is { } selection && selection.CellId == cell.Id)
            anchor = selection.Start == _tableCellCaret ? selection.Start + selection.Length : selection.Start;
        anchor = Math.Clamp(anchor, 0, cell.Text.Length);
        _tableCellCaret = Math.Clamp(offset, 0, cell.Text.Length);
        _tableCellSelection = !extend || anchor == _tableCellCaret ? null :
            (cell.Id, Math.Min(anchor, _tableCellCaret), Math.Abs(anchor - _tableCellCaret));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    private bool TryTableKeyDown(HavenKey key, HavenInputModifiers modifiers)
    {
        if (_editor is null || ActiveTableCell() is not { } cell) return false;
        _tableCellCaret = Math.Clamp(_tableCellCaret, 0, cell.Text.Length);
        // Keep the cell selected for Ctrl+A and editing keys. The editor's fallback
        // document caret may refer to a completely unrelated paragraph.
        if (modifiers.Control && key == HavenKey.A)
        {
            SelectCellText(cell);
            return true;
        }
        if (modifiers.Control && key is not (HavenKey.Left or HavenKey.Right or HavenKey.Home or
            HavenKey.End or HavenKey.Backspace or HavenKey.Delete or HavenKey.Up or HavenKey.Down)) return false;
        int Boundary(bool forward) => DocumentTextEdit.Boundary(cell.Text, _tableCellCaret, forward, modifiers.Control);
        switch (key)
        {
            case HavenKey.Escape:
                if (!CollapseTableCellSelection(toEnd: true))
                {
                    _activeTableCellId = null;
                    _tableCellSelection = null;
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                    Invalidate();
                }
                return true;
            case HavenKey.Left:
            case HavenKey.Right:
                if (!modifiers.Shift && CollapseTableCellSelection(key == HavenKey.Right)) return true;
                MoveCellCaret(cell, Boundary(key == HavenKey.Right), modifiers.Shift);
                return true;
            case HavenKey.Home:
            case HavenKey.End:
                MoveCellCaret(cell, key == HavenKey.Home ? 0 : cell.Text.Length, modifiers.Shift);
                return true;
            case HavenKey.Backspace:
                if (DeleteTableCellSelection()) return true;
                if (_tableCellCaret <= 0) return true;
                var previous = Boundary(false);
                _editor.UpdateTableCell(cell.Id, cell.Text.Remove(previous, _tableCellCaret - previous));
                _tableCellCaret = previous; InvalidateDocument(); return true;
            case HavenKey.Delete:
                if (DeleteTableCellSelection()) return true;
                if (_tableCellCaret >= cell.Text.Length) return true;
                _editor.UpdateTableCell(cell.Id, cell.Text.Remove(_tableCellCaret, Boundary(true) - _tableCellCaret));
                InvalidateDocument(); return true;
            case HavenKey.Enter: return TryTableTextInput("\n");
            case HavenKey.Tab: return MoveTableCell(modifiers.Shift ? -1 : 1);
            case HavenKey.Up: return MoveTableCellVertical(-1);
            case HavenKey.Down: return MoveTableCellVertical(1);
            default: return false;
        }
    }

    // Traverse visible anchors in exactly the same order used for paint and hit testing.
    private bool MoveTableCell(int delta) => MoveCell(delta, vertical: false);
    private bool MoveTableCellVertical(int deltaRow) => MoveCell(deltaRow, vertical: true);

    private bool MoveCell(int delta, bool vertical)
    {
        if (_editor?.SelectedBlock is not { Table: { } } block || ActiveTableCell() is not { } active) return false;
        BuildLayout();
        var visible = _layouts.Where(layout => layout.Block.Id == block.Id)
            .SelectMany(BuildTableCellLayouts).DistinctBy(c => c.Cell.Id).ToArray();
        var index = Array.FindIndex(visible, c => c.Cell.Id == active.Id);
        if (index < 0) return true;
        var current = visible[index];
        var next = visible[Math.Clamp(index + delta, 0, visible.Length - 1)];
        if (vertical)
        {
            var row = delta < 0 ? current.Row - 1 : current.Row + current.Cell.RowSpan;
            next = visible.FirstOrDefault(c => c.Row <= row && row < c.Row + c.Cell.RowSpan &&
                c.Column <= current.Column && current.Column < c.Column + c.Cell.ColumnSpan) ?? current;
        }
        _tableCellSelection = null;
        _activeTableCellId = next.Cell.Id;
        _editor.SelectTableCell(block.Id, next.Cell.Id);
        _tableCellCaret = Math.Min(_tableCellCaret, next.Cell.Text.Length);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
        return true;
    }

    private bool CollapseTableCellSelection(bool toEnd)
    {
        if (_tableCellSelection is not { } selection || ActiveTableCell()?.Id != selection.CellId)
            return false;
        _tableCellCaret = toEnd ? selection.Start + selection.Length : selection.Start;
        _tableCellSelection = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
        return true;
    }

    private NotesTableCell? ActiveTableCell()
    {
        if (_activeTableCellId is not { } id) return null;
        return NotesStructuredEditing.FindTableCell(_editor?.SelectedBlock, id);
    }

    private TableCellLayout? HitTableCell(HavenPoint point)
    {
        foreach (var layout in _layouts.Where(value => value.Block.Kind == NotesBlockKind.Table))
        {
            var hit = BuildTableCellLayouts(layout).LastOrDefault(value => value.Rect.Contains(point));
            if (hit is not null) return hit;
        }
        return null;
    }

    private IReadOnlyList<TableCellLayout> BuildTableCellLayouts(BlockLayout layout)
    {
        return layout.Table?.Cells.Select(cell => cell with { Rect = new HavenRect(
            layout.ContentRect.X + cell.Rect.X, layout.ContentRect.Y + cell.Rect.Y,
            cell.Rect.Width, cell.Rect.Height) }).ToArray() ?? [];
    }

    private int CaretForCellPoint(TableCellLayout hit, HavenPoint point)
    {
        var origin = WorkTableRenderer.Origin(hit.Visual, hit.Rect, hit.Paragraph, _zoom);
        return hit.Paragraph.HitTest(new HavenPoint(point.X - origin.X, point.Y - origin.Y));
    }

    private HavenRect DisplayRectLocal(BlockLayout layout)
    {
        var rect = layout.ContentRect;
        if (layout.Block.Media is { } media)
        {
            rect = new HavenRect(rect.X, rect.Y, Math.Min(rect.Width, Math.Max(media.Width * _zoom, 80 * _zoom)), Math.Clamp(media.Height * _zoom, 80 * _zoom, Math.Max(80 * _zoom, layout.ContentRect.Height)));
        }
        else if (layout.Block.VectorShape is { } shape)
        {
            var transform = shape.Transform;
            var size = ShapeSize(layout.Block, rect.Width);
            rect = new HavenRect(rect.X + transform.TranslateX * _zoom, rect.Y + transform.TranslateY * _zoom, size.Width, size.Height);
        }

        if (_objectDragMode != WriteObjectDragMode.None && _editor?.SelectedBlockId == layout.Block.Id)
        {
            var dx = _objectDragCurrent.X - _objectDragStart.X;
            var dy = _objectDragCurrent.Y - _objectDragStart.Y;
            if (_objectDragMode == WriteObjectDragMode.Move) rect = new HavenRect(rect.X + dx, rect.Y + dy, rect.Width, rect.Height);
            else if (_objectDragMode == WriteObjectDragMode.Resize) rect = new HavenRect(rect.X, rect.Y, Math.Max(40, rect.Width + dx), Math.Max(40, rect.Height + dy));
        }
        return rect;
    }

    private void DrawObjectHandles(HavenDrawingContext context, BlockLayout layout, double opacity)
    {
        if (layout.Block.Kind is not (NotesBlockKind.Image or NotesBlockKind.Audio or NotesBlockKind.Video or NotesBlockKind.Shape)) return;
        var local = DisplayRectLocal(layout);
        var handle = Absolute(ResizeHandle(local));
        context.Add(new HavenFillRoundedRectCommand(handle, new HavenSolidBrush(255, 57, 110, 220), 2, opacity));
        context.Add(new HavenStrokeRoundedRectCommand(handle, new HavenPen(new HavenSolidBrush(255, 255, 255, 255), 1), 2, opacity));
        if (layout.Block.Media is { } media)
        {
            var info = $"{media.Width:0}×{media.Height:0} · {media.Rotation:0.#}° · crop {media.CropLeft:P0}/{media.CropTop:P0}/{media.CropRight:P0}/{media.CropBottom:P0}";
            var rect = Absolute(local);
            context.Add(new HavenTextCommand(new HavenRect(rect.X, Math.Max(Bounds.Y, rect.Y - 21), rect.Width, 18), new HavenTextLayout(info, "Montserrat", 9 * _zoom, 500, rect.Width), new HavenSolidBrush(255, 57, 73, 96), opacity));
        }
    }

    private HavenRect ResizeHandle(HavenRect rect) => new(rect.Right - 7, rect.Bottom - 7, 14, 14);

    private static DocumentVectorTransform CloneTransform(DocumentVectorTransform source) => new()
    {
        TranslateX = source.TranslateX, TranslateY = source.TranslateY, ScaleX = source.ScaleX, ScaleY = source.ScaleY,
        RotationDegrees = source.RotationDegrees, OriginX = source.OriginX, OriginY = source.OriginY
    };

    private static double ClampScale(double value)
    {
        if (!double.IsFinite(value)) return 1;
        var sign = value < 0 ? -1 : 1;
        return sign * Math.Clamp(Math.Abs(value), .1, 10);
    }

    private sealed record TableCellLayout(NotesBlock Block, NotesTableCell Cell, int Row, int Column, HavenRect Rect,
        HavenParagraphLayout Paragraph, DocumentCellLayout Visual);
}
