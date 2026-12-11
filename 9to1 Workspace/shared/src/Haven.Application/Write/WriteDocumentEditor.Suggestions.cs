using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Suggest-mode proposals (Specification V8 s8.B.b.i.5, s8.B.b.iv.2-iv.4).
/// A suggestion is a separate record anchored to a stable block identity and
/// character range. Recording one never changes document text; accepting
/// commits only the displayed change, dismissing retains the original.
/// </summary>
public sealed partial class WriteDocumentEditor
{
    /// <summary>Pending suggestions in document order.</summary>
    public IReadOnlyList<WriteSuggestion> PendingSuggestions =>
        Document.Suggestions.Where(suggestion => suggestion.Status == WriteSuggestionStatus.Proposed).ToArray();

    /// <summary>
    /// Records a proposal replacing the current block's range
    /// [<paramref name="startOffset"/>, <paramref name="endOffset"/>) with
    /// <paramref name="proposedText"/>. Only available in Suggest mode; the
    /// anchored text is captured exactly so a stale target is detectable at
    /// review time instead of being silently overwritten.
    /// </summary>
    public bool ProposeTextChange(Guid blockId, int startOffset, int endOffset, string? proposedText, string? author = null)
    {
        if (Mode != WriteEditingMode.Suggest) return false;
        var block = TextBlocks().FirstOrDefault(candidate => candidate.Id == blockId);
        if (block is null) return false;
        var current = EditableText(block);
        var start = Math.Clamp(startOffset, 0, current.Length);
        var end = Math.Clamp(endOffset, start, current.Length);
        var original = current[start..end];
        var proposed = proposedText ?? string.Empty;
        if (original == proposed) return false;
        AddSuggestion(new WriteSuggestion
        {
            BlockId = block.Id,
            StartOffset = start,
            EndOffset = end,
            OriginalText = original,
            ProposedText = proposed,
            Kind = KindOf(original, proposed),
            Author = string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim()
        });
        return true;
    }

    /// <summary>
    /// Records a proposal that the selected block's whole text becomes
    /// <paramref name="proposedText"/>. Used by whole-block editors running in
    /// Suggest mode so their edits become reviewable proposals.
    /// </summary>
    public bool ProposeBlockText(Guid blockId, string? proposedText, string? author = null)
    {
        if (Mode != WriteEditingMode.Suggest) return false;
        var block = TextBlocks().FirstOrDefault(candidate => candidate.Id == blockId);
        return block is not null && ProposeBlockTextCore(block, proposedText ?? string.Empty, author);
    }

    internal bool ProposeBlockTextCore(NotesBlock block, string proposedText, string? author = null)
    {
        var current = EditableText(block);
        if (current == proposedText) return false;
        AddSuggestion(new WriteSuggestion
        {
            BlockId = block.Id,
            StartOffset = 0,
            EndOffset = current.Length,
            OriginalText = current,
            ProposedText = proposedText,
            Kind = KindOf(current, proposedText),
            Author = string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim()
        });
        return true;
    }

    /// <summary>
    /// Accepts one pending suggestion: validates that the anchored text still
    /// matches what was proposed against, then commits only that change.
    /// Blocked in View mode because accepting is an authored edit. Undo
    /// reverses the accepted edit through the normal single history.
    /// </summary>
    public bool AcceptSuggestion(Guid suggestionId)
    {
        if (Mode == WriteEditingMode.View) return false;
        var suggestion = Document.Suggestions.FirstOrDefault(candidate => candidate.Id == suggestionId);
        if (suggestion is null || suggestion.Status != WriteSuggestionStatus.Proposed) return false;
        var block = TextBlocks().FirstOrDefault(candidate => candidate.Id == suggestion.BlockId);
        if (block is null) return false;
        var current = EditableText(block);
        if (suggestion.StartOffset < 0 || suggestion.EndOffset < suggestion.StartOffset
            || suggestion.EndOffset > current.Length) return false;
        if (!current.AsSpan(suggestion.StartOffset, suggestion.EndOffset - suggestion.StartOffset)
                .SequenceEqual(suggestion.OriginalText.AsSpan()))
            return false; // Stale target: never overwrite intervening edits (s8.B.b.iv.3).
        MutateCore(() =>
        {
            var next = current[..suggestion.StartOffset] + suggestion.ProposedText + current[suggestion.EndOffset..];
            ReplaceTextPreservingRuns(block, next);
            suggestion.Status = WriteSuggestionStatus.Accepted;
            suggestion.ReviewedAt = DateTimeOffset.UtcNow;
            suggestion.ReviewedBy = Environment.UserName;
            Document.Revisions.Add(new NotesRevision
            {
                Kind = NotesRevisionKind.Edited,
                BlockId = block.Id,
                Summary = "Accepted suggestion",
                Author = Environment.UserName
            });
            var delta = suggestion.ProposedText.Length - suggestion.OriginalText.Length;
            if (SelectedBlockId == block.Id && CaretIndex >= suggestion.StartOffset)
            {
                CaretIndex = Math.Clamp(
                    CaretIndex >= suggestion.EndOffset ? CaretIndex + delta : suggestion.StartOffset + suggestion.ProposedText.Length,
                    0, next.Length);
                SelectionStart = SelectionEnd = CaretIndex;
                ActiveRunIndex = RunIndexAtCaret(block, CaretIndex);
                _documentCaret = new WriteDocumentPosition(block.Id, CaretIndex);
                _documentAnchor = null;
            }
        }, "Accepted suggestion");
        return suggestion.Status == WriteSuggestionStatus.Accepted;
    }

    /// <summary>Dismisses one pending suggestion, retaining the original text.</summary>
    public bool DismissSuggestion(Guid suggestionId)
    {
        var suggestion = Document.Suggestions.FirstOrDefault(candidate => candidate.Id == suggestionId);
        if (suggestion is null || suggestion.Status != WriteSuggestionStatus.Proposed) return false;
        MutateCore(() =>
        {
            suggestion.Status = WriteSuggestionStatus.Dismissed;
            suggestion.ReviewedAt = DateTimeOffset.UtcNow;
            suggestion.ReviewedBy = Environment.UserName;
        }, "Dismissed suggestion");
        return true;
    }

    private void AddSuggestion(WriteSuggestion suggestion)
    {
        MutateCore(() => Document.Suggestions.Add(suggestion), "Recorded suggestion");
    }

    private static WriteSuggestionKind KindOf(string original, string proposed) =>
        original.Length == 0 ? WriteSuggestionKind.Insertion
        : proposed.Length == 0 ? WriteSuggestionKind.Deletion
        : WriteSuggestionKind.Replacement;

    // Suggest-mode typing delegates. Single-line, single-block operations can
    // be anchored exactly; anything else returns false so the host can
    // explain the limitation instead of silently editing (s8.B.b.i.5).
    private bool ProposeTypedText(string text)
    {
        if (text.Contains('\n') || text.Contains('\r')) return false;
        if (HasDocumentSelection)
        {
            if (!TryOrderedSelection(out var start, out var end) || start.BlockId != end.BlockId) return false;
            return ProposeTextChange(start.BlockId, start.Offset, end.Offset, text);
        }
        var caret = DocumentCaret;
        if (caret.BlockId == Guid.Empty) return false;
        if (text.Length == 0) return ProposeSelectionDeletion();
        return ProposeTextChange(caret.BlockId, caret.Offset, caret.Offset, text);
    }

    private bool ProposeSelectionDeletion()
    {
        if (!HasDocumentSelection || !TryOrderedSelection(out var start, out var end)
            || start.BlockId != end.BlockId) return false;
        return ProposeTextChange(start.BlockId, start.Offset, end.Offset, string.Empty);
    }

    private bool ProposeBackspace()
    {
        var caret = DocumentCaret;
        if (caret.BlockId == Guid.Empty || caret.Offset == 0) return false;
        return ProposeTextChange(caret.BlockId, caret.Offset - 1, caret.Offset, string.Empty);
    }

    private bool ProposeDeleteForward()
    {
        var caret = DocumentCaret;
        if (caret.BlockId == Guid.Empty) return false;
        var block = TextBlocks().FirstOrDefault(candidate => candidate.Id == caret.BlockId);
        if (block is null || caret.Offset >= EditableText(block).Length) return false;
        return ProposeTextChange(caret.BlockId, caret.Offset, caret.Offset + 1, string.Empty);
    }
}
