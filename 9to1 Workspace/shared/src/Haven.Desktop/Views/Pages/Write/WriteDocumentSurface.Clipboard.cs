using Haven.Application;

namespace Haven.Desktop.Views.Pages.Write;

internal enum WriteClipboardCommand { Copy, CopyBlock, CopyPageDrawing, Cut, Paste, PasteText }

internal sealed partial class WriteDocumentSurface
{
    internal event Action<WriteClipboardCommand>? ClipboardRequested;
    // Repository save receipts update Document.UpdatedAt without touching text.
    // Only editor mutations (including undo and redo) invalidate in-flight commands.
    private long _editRevision;
    internal void RecordEdit() => _editRevision++;
    internal sealed record ClipboardTarget(WriteDocumentEditor Editor, long EditRevision,
        WriteDocumentPosition Caret, WriteDocumentPosition? Anchor, Guid? Block, Guid? Cell, int CellCaret,
        (Guid CellId, int Start, int Length)? CellSelection, WriteEditingMode Mode, bool Frozen)
    {
        internal bool Formatted => !Frozen && Cell is null && Mode == WriteEditingMode.Edit;
    }

    internal ClipboardTarget? GetTarget() => _editor is null || _retiring ? null :
        new(_editor, _editRevision, _editor.DocumentCaret, _editor.DocumentAnchor,
            _editor.SelectedBlockId, ActiveTableCell()?.Id, _tableCellCaret, _tableCellSelection, _editor.Mode, _frozen);

    internal bool RequestClipboard(WriteClipboardCommand command)
    {
        if (_frozen && command is not (WriteClipboardCommand.Copy or WriteClipboardCommand.CopyBlock)) return true;
        if (ClipboardRequested is not { } send) return false;
        send(command);
        return true;
    }

    internal void FinishBlockPaste()
    {
        _activeTableCellId = null;
        _tableCellSelection = null;
        _tableCellCaret = 0;
        RefreshAfterEdit();
    }

    internal void RefreshAfterEdit()
    {
        InvalidateDocument();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}
