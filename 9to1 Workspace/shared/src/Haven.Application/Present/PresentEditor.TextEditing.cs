using Haven.Core;

namespace Haven.Application;

public sealed partial class PresentEditor
{
    private HistoryEntry? _liveTextEditBefore;

    public bool IsLiveTextEditActive => _liveTextEditBefore is not null;

    public void BeginLiveTextEdit()
    {
        _liveTextEditBefore ??= CaptureHistoryEntry();
    }

    public bool PreviewSlideTitle(Guid slideId, string? title)
    {
        var slide = RequireSlide(slideId);
        var value = title ?? string.Empty;
        if (string.Equals(slide.Title, value, StringComparison.Ordinal)) return false;
        BeginLiveTextEdit();
        slide.Title = value;
        return true;
    }

    public bool PreviewElementText(Guid slideId, Guid elementId, string? text)
    {
        var slide = RequireSlide(slideId);
        var element = slide.Elements.FirstOrDefault(item => item.Id == elementId)
            ?? throw new ArgumentOutOfRangeException(nameof(elementId));
        if (element.Locked) return false;
        var value = text ?? string.Empty;
        if (string.Equals(element.Text, value, StringComparison.Ordinal)) return false;
        BeginLiveTextEdit();
        element.Text = value;
        // Range formatting is bound to exact text offsets; editing the text
        // collapses runs to the element style (cancel restores via history).
        element.TextRuns = [];
        return true;
    }

    public bool CommitLiveTextEdit()
    {
        if (_liveTextEditBefore is null) return false;
        var before = _liveTextEditBefore;
        _liveTextEditBefore = null;
        Document.Normalize();
        var after = Snapshot(Document);
        if (string.Equals(before.Snapshot, after, StringComparison.Ordinal)) return false;
        Push(_undo, before);
        _redo.Clear();
        Document.UpdatedAt = _timeProvider.GetUtcNow();
        EnsureSelectionIsValid();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool CancelLiveTextEdit()
    {
        if (_liveTextEditBefore is null) return false;
        var before = _liveTextEditBefore;
        _liveTextEditBefore = null;
        Restore(before);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
