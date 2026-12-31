using Avalonia.Threading;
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
        if (_editor is null) return false;
        var caret = _editor.DocumentCaret;
        var layout = _layouts.FirstOrDefault(b => b.Block.Id == caret.BlockId);
        if (layout?.Paragraph is not { } paragraph) return false;
        var position = paragraph.CaretRect(caret.Offset);
        bounds = new(layout.ContentRect.X + position.X, layout.ContentRect.Y + position.Y,
            Math.Max(1, position.Width), position.Height);
        return true;
    }
}

internal sealed partial class WordWriteHavenScene
{
    internal event Action? FocusDocumentRequested;
    private bool _followPending;

    private void FollowInput()
    {
        if (_editor is null || _followPending || !DocumentSurface.State.HasFlag(HavenElementState.Focused)) return;
        _followPending = true;
        var owner = _editor;
        // The compositor may still have the previous paragraph's measured
        // height during input. Commit the scroll after that layout has settled.
        Dispatcher.UIThread.Post(() =>
        {
            _followPending = false;
            if (_disposed || !ReferenceEquals(owner, _editor) || !DocumentSurface.State.HasFlag(HavenElementState.Focused)) return;
            OwnOriginalCallback(() =>
            {
                if (DocumentSurface.TryCaretRect(out var caret)) RevealRect(caret, alignTop: false);
            });
        }, DispatcherPriority.Loaded);
    }

    private void RevealRect(HavenRect rect, bool alignTop)
    {
        var viewport = DocumentScroller.Bounds;
        if (viewport.Height <= 0 || viewport.Width <= 0) return;
        var top = DocumentSurface.Bounds.Y + rect.Y - viewport.Y;
        var left = DocumentSurface.Bounds.X + rect.X - viewport.X;
        // A forced page jump needs room to keep writing. Normal line-by-line
        // typing near the bottom still uses the small scroll below.
        if (alignTop || top < 20 || top >= viewport.Height)
            DocumentScroller.ScrollY += top - (alignTop ? 28 : Math.Min(120, viewport.Height * .18));
        else if (top + rect.Height > viewport.Height - 26)
            DocumentScroller.ScrollY += top + rect.Height - viewport.Height + 32;
        if (left < 8) DocumentScroller.ScrollX += left - 16;
        else if (left + rect.Width > viewport.Width - 8)
            DocumentScroller.ScrollX += left + Math.Min(rect.Width, viewport.Width - 32) - viewport.Width + 16;
    }
}

public sealed partial class WritePage
{
    private void FocusDocument()
    {
        if (CanPublishOriginal) Scene.FocusElement(_route.DocumentSurface);
    }
}
