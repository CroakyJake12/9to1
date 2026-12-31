using Haven.Application;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WriteDocumentSurface
{
    internal (int Page, int Count) PageOf(Guid? blockId)
    {
        var selected = _layouts.FirstOrDefault(b => b.Block.Id == blockId);
        int index = selected is null ? 0 : _pages.FindIndex(page => page.Contains(new(selected.Rect.X, selected.Rect.Y)));
        return (Math.Max(1, index + 1), Math.Max(1, _pages.Count));
    }

    internal IReadOnlyList<Guid?> PageStarts()
    {
        if (_editor is null) return [];
        if (_editor.View == WriteDocumentView.Continuous)
            return _editor.Document.Sections.SelectMany(s => s.Pages).Select(p => p.Blocks.FirstOrDefault()?.Id).ToArray();
        return _pages.Select(page => _layouts.FirstOrDefault(b => page.Contains(new(b.Rect.X, b.Rect.Y)))?.Block.Id).ToArray();
    }

    internal bool TryCaretRect(out HavenRect bounds)
    {
        bounds = default;
        // DocumentCaret falls back to the first paragraph for a non-text
        // selection. Following that fallback would scroll away from the object.
        if (_objectDragMode != WriteObjectDragMode.None ||
            _editor?.SelectedBlock is not { } block || !IsTextBlock(block)) return false;
        var caret = _editor.DocumentCaret;
        var layout = _layouts.FirstOrDefault(b => b.Block.Id == caret.BlockId);
        if (layout?.Paragraph is not { } paragraph) return false;
        var position = paragraph.CaretRect(caret.Offset);
        bounds = new(layout.ContentRect.X + position.X, layout.ContentRect.Y + position.Y,
            Math.Max(1, position.Width), position.Height);
        return true;
    }
}
