using Haven.Core;
using Haven.Desktop.Views.Pages.Work;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed partial class PresentSlideCanvas
{
    public event Action<Guid, int, int, string>? TableCellPreviewRequested;
    private int _cellRow, _cellColumn;

    private static HavenRect CellBounds(HavenRect frame, DocumentCellLayout cell) =>
        new(frame.X + cell.X, frame.Y + cell.Y, cell.Width, cell.Height);

    private static DocumentTableLayout TableLayout(PresentElement element, HavenRect frame) =>
        DocumentTable.Layout(DocumentTable.FromPresentation(element.ReadTable()),
            Math.Max(.001, frame.Width), Math.Max(.001, frame.Height));

    private HavenRect EditingOwnerBounds(HavenRect fallback) =>
        _textEditTarget == PresentTextEditTarget.TableCell &&
        _slide?.Elements.FirstOrDefault(item => item.Id == _textEditElementId) is { } table
            ? ElementRect(table, SlideRectLocal(), false) : fallback;

    private DocumentCellLayout? CurrentCell(PresentElement element)
    {
        var frame = ElementRect(element, SlideRectLocal(), false);
        foreach (var cell in TableLayout(element, frame).Cells)
            if (cell.Row == _cellRow && cell.Column == _cellColumn) return cell;
        return null;
    }

    private void DrawTable(HavenDrawingContext context, PresentElement element, HavenRect rect, double opacity)
    {
        context.Add(new HavenPushClipCommand(rect));
        foreach (var cell in TableLayout(element, rect).Cells)
        {
            var editing = _textEditTarget == PresentTextEditTarget.TableCell && _textEditElementId == element.Id &&
                _cellRow == cell.Row && _cellColumn == cell.Column;
            WorkTableRenderer.Draw(context, cell, CellBounds(rect, cell), WorkTableRenderer.Shape(cell, 1),
                1, opacity, editing, editing ? _textCaret : null, editing ? SelectedTextRange : null);
        }
        context.Add(new HavenPopClipCommand(rect));
    }

    private bool BeginCellEdit(PresentElement element, HavenPoint? local, int index = 0)
    {
        if (element.Locked || IsPresenterSurface || _slide is null || !_selectedIds.Contains(element.Id)) return false;
        var frame = ElementRect(element, SlideRectLocal(), false);
        var grid = TableLayout(element, frame);
        var point = local is { } pointer ? InverseRotatePoint(pointer, frame, element.RotationDegrees) : default;
        if (local.HasValue)
        {
            index = 0;
            while (index < grid.Cells.Count && !CellBounds(frame, grid.Cells[index]).Contains(point)) index++;
        }
        if (index < 0 || index >= grid.Cells.Count) return false;
        var cell = grid.Cells[index];
        _cellRow = cell.Row;
        _cellColumn = cell.Column;
        BeginTextEdit(PresentTextEditTarget.TableCell, element.Id, cell.Cell.Text, CellBounds(frame, cell), point, default);
        _textSelectionAnchor = 0;
        _textCaret = _editingText.Length;
        _textPointerSelecting = false;
        Accessibility.Description = $"Editing row {cell.Row + 1}, column {cell.Column + 1}. Tab moves between cells.";
        InvalidateInteraction();
        return true;
    }

    private bool StepTableCell(int direction)
    {
        if (_slide?.Elements.FirstOrDefault(item => item.Id == _textEditElementId) is not { } table) return false;
        var cells = TableLayout(table, ElementRect(table, SlideRectLocal(), false)).Cells;
        var index = 0;
        while (index < cells.Count && (cells[index].Row != _cellRow || cells[index].Column != _cellColumn)) index++;
        CommitTextEdit();
        if (index < cells.Count && _slide?.Elements.FirstOrDefault(item => item.Id == table.Id) is { } current)
            BeginCellEdit(current, null, index + direction);
        return true;
    }
}
