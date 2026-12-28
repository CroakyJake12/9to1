using Avalonia.Threading;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WriteDocumentSurface
{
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
        if (alignTop || top < 20) DocumentScroller.ScrollY += top - 28;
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
