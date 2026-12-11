using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Suggest-mode proposals (Specification V8 s8.B.b.i.5, s8.B.b.iv.2-iv.5).
/// A suggestion is a separate record anchored to stable block identities and
/// character ranges — one block for text/formatting proposals, or a start
/// and end block for multi-block text proposals. Recording one never changes
/// document content; accepting validates the exact captured target first and
/// commits only that change; dismissing retains the original. Stale anchors
/// are refused, never overwritten, and can be recovered by refreshing to a
/// unique exact match or by explicit reattachment to a host-chosen range.
/// </summary>
public sealed partial class WriteDocumentEditor
{
    /// <summary>Pending suggestions in document order.</summary>
    public IReadOnlyList<WriteSuggestion> PendingSuggestions =>
        Document.Suggestions.Where(suggestion => suggestion.Status == WriteSuggestionStatus.Proposed).ToArray();

    /// <summary>
    /// Records a proposal replacing one block's range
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
            Author = AuthorOrDefault(author)
        });
        return true;
    }

    /// <summary>
    /// Records a proposal replacing the document range from
    /// <paramref name="start"/> to <paramref name="end"/> (which may span
    /// several text blocks) with <paramref name="proposedText"/>. Positions
    /// are normalised into reading order; the exact captured text joins block
    /// segments with newlines, so acceptance revalidates every segment.
    /// Newlines in the proposed text are applied as paragraph splits.
    /// </summary>
    public bool ProposeDocumentRangeText(WriteDocumentPosition start, WriteDocumentPosition end, string? proposedText, string? author = null)
    {
        if (Mode != WriteEditingMode.Suggest) return false;
        var blocks = TextBlocks();
        var startIndex = IndexOf(blocks, start.BlockId);
        var endIndex = IndexOf(blocks, end.BlockId);
        if (startIndex < 0 || endIndex < 0) return false;
        var (from, to, fromIndex, toIndex) = OrderPositions(blocks, start, end, startIndex, endIndex);
        var fromBlock = blocks[fromIndex];
        var toBlock = blocks[toIndex];
        var fromOffset = Math.Clamp(from.Offset, 0, EditableText(fromBlock).Length);
        var toOffset = Math.Clamp(to.Offset, 0, EditableText(toBlock).Length);
        if (fromIndex == toIndex)
            return ProposeTextChange(fromBlock.Id, fromOffset, toOffset, proposedText, author);
        var original = CaptureRangeText(blocks, fromIndex, toIndex, fromOffset, toOffset);
        var proposed = proposedText ?? string.Empty;
        if (original == proposed) return false;
        AddSuggestion(new WriteSuggestion
        {
            BlockId = fromBlock.Id,
            StartOffset = fromOffset,
            EndBlockId = toBlock.Id,
            EndOffset = toOffset,
            OriginalText = original,
            ProposedText = proposed,
            Kind = KindOf(original, proposed),
            Author = AuthorOrDefault(author)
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
            Author = AuthorOrDefault(author)
        });
        return true;
    }

    /// <summary>
    /// Records a character-formatting proposal over the current selection
    /// (or the active run when there is no selection), capturing the exact
    /// anchored text and the uniform formatting value across the range
    /// (null when mixed). Document text and formatting stay unchanged until
    /// acceptance. Only available in Suggest mode.
    /// </summary>
    public bool ProposeCharacterFormatting(WriteCharacterFormat format, bool enabled, string? author = null)
    {
        if (Mode != WriteEditingMode.Suggest) return false;
        if (!TrySuggestionRange(out var block, out var start, out var end)) return false;
        return ProposeFormattingCore(block, start, end, format, enabled, author);
    }

    /// <summary>
    /// Proposes the toggle counterpart of <c>ToggleCharacter</c> for the
    /// current selection: enabled when any run in range lacks the format.
    /// </summary>
    public bool ProposeToggleCharacter(WriteCharacterFormat format, string? author = null)
    {
        if (Mode != WriteEditingMode.Suggest) return false;
        if (!TrySuggestionRange(out var block, out var start, out var end)) return false;
        var runs = OverlappingRuns(block, start, end);
        if (runs.Count == 0) return false;
        var enable = runs.Any(run => !CharacterEnabled(run, format));
        return ProposeFormattingCore(block, start, end, format, enable, author);
    }

    /// <summary>
    /// Computes how exactly a suggestion anchor still matches the document:
    /// Exact anchors may be accepted, Stale anchors were changed by
    /// intervening edits, and missing blocks are unresolved/recoverable.
    /// </summary>
    public WriteSuggestionAnchorState AnchorStateOf(WriteSuggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        var blocks = TextBlocks();
        var startIndex = IndexOf(blocks, suggestion.BlockId);
        if (startIndex < 0) return WriteSuggestionAnchorState.MissingAnchorBlock;
        var startBlock = blocks[startIndex];
        var startText = EditableText(startBlock);
        if (suggestion.StartOffset < 0 || suggestion.StartOffset > startText.Length)
            return WriteSuggestionAnchorState.Stale;
        if (IsMultiBlock(suggestion))
        {
            var endIndex = IndexOf(blocks, suggestion.EndBlockId!.Value);
            if (endIndex < 0) return WriteSuggestionAnchorState.MissingEndBlock;
            if (!RangeStillMatches(blocks, startIndex, endIndex, suggestion)) return WriteSuggestionAnchorState.Stale;
            return WriteSuggestionAnchorState.Exact;
        }
        if (suggestion.EndOffset < suggestion.StartOffset || suggestion.EndOffset > startText.Length)
            return WriteSuggestionAnchorState.Stale;
        if (!startText.AsSpan(suggestion.StartOffset, suggestion.EndOffset - suggestion.StartOffset)
                .SequenceEqual(suggestion.OriginalText.AsSpan()))
            return WriteSuggestionAnchorState.Stale;
        if (suggestion.Kind == WriteSuggestionKind.Formatting && suggestion.OriginalFormatEnabled is { } expected)
        {
            var uniform = UniformFormatState(
                OverlappingRuns(startBlock, suggestion.StartOffset, suggestion.EndOffset), ToCharacterFormat(suggestion.Format));
            if (uniform != expected) return WriteSuggestionAnchorState.Stale;
        }
        return WriteSuggestionAnchorState.Exact;
    }

    /// <summary>
    /// Recovers a single-block suggestion whose anchor moved or whose block
    /// was replaced: finds a unique exact occurrence of the captured text
    /// (in the anchor block when it survives, otherwise document-wide) and
    /// re-anchors there. Refuses when the text is empty, occurs zero or
    /// multiple times, or the suggestion spans blocks.
    /// </summary>
    public bool TryRefreshSuggestionAnchor(Guid suggestionId)
    {
        if (Mode == WriteEditingMode.View) return false;
        var suggestion = Document.Suggestions.FirstOrDefault(candidate => candidate.Id == suggestionId);
        if (suggestion is null || suggestion.Status != WriteSuggestionStatus.Proposed) return false;
        if (IsMultiBlock(suggestion) || suggestion.OriginalText.Length == 0) return false;
        var blocks = TextBlocks();
        var anchor = blocks.FirstOrDefault(candidate => candidate.Id == suggestion.BlockId);
        var candidates = anchor is not null ? [anchor] : blocks;
        var found = new List<(NotesBlock Block, int Offset)>();
        foreach (var block in candidates)
        {
            var text = EditableText(block);
            var searchFrom = 0;
            while (searchFrom <= text.Length - suggestion.OriginalText.Length)
            {
                var at = text.IndexOf(suggestion.OriginalText, searchFrom, StringComparison.Ordinal);
                if (at < 0) break;
                found.Add((block, at));
                searchFrom = at + 1;
            }
        }
        if (found.Count != 1) return false;
        var (targetBlock, targetOffset) = found[0];
        MutateCore(() =>
        {
            suggestion.BlockId = targetBlock.Id;
            suggestion.StartOffset = targetOffset;
            suggestion.EndOffset = targetOffset + suggestion.OriginalText.Length;
            suggestion.EndBlockId = null;
            if (suggestion.Kind == WriteSuggestionKind.Formatting)
                suggestion.OriginalFormatEnabled = UniformFormatState(
                    OverlappingRuns(targetBlock, targetOffset, suggestion.EndOffset), ToCharacterFormat(suggestion.Format));
        }, "Refreshed suggestion anchor");
        return true;
    }

    /// <summary>
    /// Explicitly reattaches a proposed suggestion to a host-chosen range.
    /// Succeeds only when the text currently at that range equals both the
    /// caller's expected text and the suggestion's captured original text,
    /// so reattachment can never silently retarget a proposal.
    /// </summary>
    public bool ReattachSuggestion(Guid suggestionId, Guid blockId, int startOffset, int endOffset, string? expectedOriginalText)
    {
        if (Mode == WriteEditingMode.View) return false;
        var suggestion = Document.Suggestions.FirstOrDefault(candidate => candidate.Id == suggestionId);
        if (suggestion is null || suggestion.Status != WriteSuggestionStatus.Proposed) return false;
        var block = TextBlocks().FirstOrDefault(candidate => candidate.Id == blockId);
        if (block is null) return false;
        var current = EditableText(block);
        if (startOffset < 0 || endOffset < startOffset || endOffset > current.Length) return false;
        var atRange = current[startOffset..endOffset];
        if (!string.Equals(atRange, expectedOriginalText, StringComparison.Ordinal)
            || !string.Equals(atRange, suggestion.OriginalText, StringComparison.Ordinal)) return false;
        MutateCore(() =>
        {
            suggestion.BlockId = block.Id;
            suggestion.StartOffset = startOffset;
            suggestion.EndOffset = endOffset;
            suggestion.EndBlockId = null;
            if (suggestion.Kind == WriteSuggestionKind.Formatting)
                suggestion.OriginalFormatEnabled = UniformFormatState(
                    OverlappingRuns(block, startOffset, endOffset), ToCharacterFormat(suggestion.Format));
        }, "Reattached suggestion");
        return true;
    }

    /// <summary>
    /// Accepts one pending suggestion after exact-anchor validation commits
    /// only the displayed change. Blocked in View mode because accepting is
    /// an authored edit. Undo reverses the accepted edit through the normal
    /// single history while preserving the review record.
    /// </summary>
    public bool AcceptSuggestion(Guid suggestionId)
    {
        if (Mode == WriteEditingMode.View) return false;
        var suggestion = Document.Suggestions.FirstOrDefault(candidate => candidate.Id == suggestionId);
        if (suggestion is null || suggestion.Status != WriteSuggestionStatus.Proposed) return false;
        if (suggestion.Kind == WriteSuggestionKind.Formatting) return AcceptFormattingSuggestion(suggestion);
        if (IsMultiBlock(suggestion)) return AcceptMultiBlockSuggestion(suggestion);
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
            MarkAccepted(suggestion, block.Id);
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

    /// <summary>Dismisses one pending suggestion, retaining the original content.</summary>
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

    private bool AcceptFormattingSuggestion(WriteSuggestion suggestion)
    {
        if (AnchorStateOf(suggestion) != WriteSuggestionAnchorState.Exact) return false;
        var block = TextBlocks().First(candidate => candidate.Id == suggestion.BlockId);
        var format = ToCharacterFormat(suggestion.Format);
        MutateCore(() =>
        {
            SplitRunBoundary(block, suggestion.StartOffset);
            SplitRunBoundary(block, suggestion.EndOffset);
            foreach (var run in OverlappingRuns(block, suggestion.StartOffset, suggestion.EndOffset))
                SetCharacter(run, format, suggestion.ProposedFormatEnabled);
            MarkAccepted(suggestion, block.Id, "Accepted formatting suggestion");
        }, "Accepted formatting suggestion");
        return suggestion.Status == WriteSuggestionStatus.Accepted;
    }

    private bool AcceptMultiBlockSuggestion(WriteSuggestion suggestion)
    {
        var blocks = TextBlocks();
        var startIndex = IndexOf(blocks, suggestion.BlockId);
        var endIndex = IndexOf(blocks, suggestion.EndBlockId!.Value);
        if (startIndex < 0 || endIndex < startIndex) return false;
        if (!RangeStillMatches(blocks, startIndex, endIndex, suggestion)) return false;
        var startBlock = blocks[startIndex];
        var endBlock = blocks[endIndex];
        var middleBlocks = blocks.Skip(startIndex + 1).Take(endIndex - startIndex - 1).ToArray();
        var prefix = EditableText(startBlock)[..suggestion.StartOffset];
        var suffix = EditableText(endBlock)[suggestion.EndOffset..];
        var lines = suggestion.ProposedText.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n').Split('\n');
        var affectedIds = blocks.Skip(startIndex).Take(endIndex - startIndex + 1).Select(block => block.Id).ToHashSet();
        var page = PageFor(startBlock);
        MutateCore(() =>
        {
            var firstText = lines.Length == 1 ? prefix + lines[0] + suffix : prefix + lines[0];
            ReplaceTextPreservingRuns(startBlock, firstText);
            foreach (var middle in middleBlocks) RemoveBlock(middle);
            if (lines.Length > 1)
            {
                var insertion = page.Blocks.IndexOf(startBlock) + 1;
                for (var index = 1; index < lines.Length - 1; index++)
                    page.Blocks.Insert(insertion++, CreateContinuationBlock(startBlock, lines[index]));
                page.Blocks.Insert(insertion, CreateContinuationBlock(endBlock, lines[^1] + suffix));
            }
            RemoveBlock(endBlock);
            Renumber(page);
            MarkAccepted(suggestion, startBlock.Id);
            if (SelectedBlockId is { } selected && affectedIds.Contains(selected))
            {
                _documentAnchor = null;
                SetCaretState(new WriteDocumentPosition(startBlock.Id,
                    Math.Clamp(prefix.Length + lines[0].Length, 0, EditableText(startBlock).Length)));
            }
        }, "Accepted suggestion");
        return suggestion.Status == WriteSuggestionStatus.Accepted;
    }

    private static bool RangeStillMatches(IReadOnlyList<NotesBlock> blocks, int startIndex, int endIndex, WriteSuggestion suggestion)
    {
        if (suggestion.StartOffset < 0 || suggestion.EndOffset < 0) return false;
        var segments = suggestion.OriginalText.Split('\n');
        if (segments.Length != endIndex - startIndex + 1) return false;
        for (var index = startIndex; index <= endIndex; index++)
        {
            var text = EditableText(blocks[index]);
            var segment = segments[index - startIndex];
            if (index == startIndex && index == endIndex)
            {
                if (suggestion.EndOffset > text.Length || suggestion.StartOffset > suggestion.EndOffset) return false;
                if (text[suggestion.StartOffset..suggestion.EndOffset] != segment) return false;
            }
            else if (index == startIndex)
            {
                if (suggestion.StartOffset > text.Length || text[suggestion.StartOffset..] != segment) return false;
            }
            else if (index == endIndex)
            {
                if (suggestion.EndOffset > text.Length || text[..suggestion.EndOffset] != segment) return false;
            }
            else if (text != segment) return false;
        }
        return true;
    }

    private static string CaptureRangeText(IReadOnlyList<NotesBlock> blocks, int startIndex, int endIndex, int startOffset, int endOffset)
    {
        var parts = new List<string>();
        for (var index = startIndex; index <= endIndex; index++)
        {
            var text = EditableText(blocks[index]);
            if (index == startIndex && index == endIndex) parts.Add(text[startOffset..endOffset]);
            else if (index == startIndex) parts.Add(text[startOffset..]);
            else if (index == endIndex) parts.Add(text[..endOffset]);
            else parts.Add(text);
        }
        return string.Join("\n", parts);
    }

    private static (WriteDocumentPosition From, WriteDocumentPosition To, int FromIndex, int ToIndex) OrderPositions(
        IReadOnlyList<NotesBlock> blocks, WriteDocumentPosition start, WriteDocumentPosition end, int startIndex, int endIndex)
    {
        _ = blocks;
        if (startIndex < endIndex || (startIndex == endIndex && start.Offset <= end.Offset))
            return (start, end, startIndex, endIndex);
        return (end, start, endIndex, startIndex);
    }

    private bool ProposeFormattingCore(NotesBlock block, int start, int end, WriteCharacterFormat format, bool enabled, string? author)
    {
        var current = EditableText(block);
        start = Math.Clamp(start, 0, current.Length);
        end = Math.Clamp(end, start, current.Length);
        if (end == start) return false;
        var runs = OverlappingRuns(block, start, end);
        if (runs.Count == 0) return false;
        var uniform = UniformFormatState(runs, format);
        if (uniform == enabled) return false;
        AddSuggestion(new WriteSuggestion
        {
            BlockId = block.Id,
            StartOffset = start,
            EndOffset = end,
            OriginalText = current[start..end],
            ProposedText = string.Empty,
            Kind = WriteSuggestionKind.Formatting,
            Format = ToSuggestionFormat(format),
            OriginalFormatEnabled = uniform,
            ProposedFormatEnabled = enabled,
            Author = AuthorOrDefault(author)
        });
        return true;
    }

    private bool TrySuggestionRange(out NotesBlock block, out int start, out int end)
    {
        block = null!;
        start = end = 0;
        if (HasDocumentSelection && TryOrderedSelection(out var docStart, out var docEnd)
            && docStart.BlockId == docEnd.BlockId)
        {
            var selected = TextBlocks().FirstOrDefault(candidate => candidate.Id == docStart.BlockId);
            if (selected is null) return false;
            block = selected; start = docStart.Offset; end = docEnd.Offset;
            return end > start;
        }
        if (SelectedBlock is not { } current || !IsTextBlock(current)) return false;
        block = current;
        if (HasSelection) { start = SelectionStart; end = SelectionEnd; return end > start; }
        EnsureRuns(block);
        var offset = 0;
        var active = Math.Clamp(ActiveRunIndex, 0, block.Runs.Count - 1);
        for (var index = 0; index < block.Runs.Count; index++)
        {
            var length = block.Runs[index].Text.Length;
            if (index == active) { start = offset; end = offset + length; break; }
            offset += length;
        }
        return end > start;
    }

    private List<NotesTextRun> OverlappingRuns(NotesBlock block, int start, int end)
    {
        EnsureRuns(block);
        var result = new List<NotesTextRun>();
        var offset = 0;
        foreach (var run in block.Runs)
        {
            var runEnd = offset + run.Text.Length;
            if (offset < end && runEnd > start) result.Add(run);
            offset = runEnd;
        }
        return result;
    }

    private static bool? UniformFormatState(IReadOnlyList<NotesTextRun> runs, WriteCharacterFormat format)
    {
        if (runs.Count == 0) return null;
        var first = CharacterEnabled(runs[0], format);
        return runs.All(run => CharacterEnabled(run, format) == first) ? first : null;
    }

    private void MarkAccepted(WriteSuggestion suggestion, Guid blockId, string summary = "Accepted suggestion")
    {
        suggestion.Status = WriteSuggestionStatus.Accepted;
        suggestion.ReviewedAt = DateTimeOffset.UtcNow;
        suggestion.ReviewedBy = Environment.UserName;
        Document.Revisions.Add(new NotesRevision
        {
            Kind = NotesRevisionKind.Edited,
            BlockId = blockId,
            Summary = summary,
            Author = Environment.UserName
        });
    }

    private static bool IsMultiBlock(WriteSuggestion suggestion) =>
        suggestion.EndBlockId is { } endId && endId != suggestion.BlockId;

    private static string AuthorOrDefault(string? author) =>
        string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim();

    private static WriteSuggestionFormat ToSuggestionFormat(WriteCharacterFormat format) => format switch
    {
        WriteCharacterFormat.Bold => WriteSuggestionFormat.Bold,
        WriteCharacterFormat.Italic => WriteSuggestionFormat.Italic,
        WriteCharacterFormat.Underline => WriteSuggestionFormat.Underline,
        WriteCharacterFormat.StrikeThrough => WriteSuggestionFormat.StrikeThrough,
        _ => WriteSuggestionFormat.None
    };

    private static WriteCharacterFormat ToCharacterFormat(WriteSuggestionFormat format) => format switch
    {
        WriteSuggestionFormat.Bold => WriteCharacterFormat.Bold,
        WriteSuggestionFormat.Italic => WriteCharacterFormat.Italic,
        WriteSuggestionFormat.Underline => WriteCharacterFormat.Underline,
        WriteSuggestionFormat.StrikeThrough => WriteCharacterFormat.StrikeThrough,
        _ => WriteCharacterFormat.Bold
    };

    private void AddSuggestion(WriteSuggestion suggestion)
    {
        MutateCore(() => Document.Suggestions.Add(suggestion), "Recorded suggestion");
    }

    private static WriteSuggestionKind KindOf(string original, string proposed) =>
        original.Length == 0 ? WriteSuggestionKind.Insertion
        : proposed.Length == 0 ? WriteSuggestionKind.Deletion
        : WriteSuggestionKind.Replacement;

    // Suggest-mode typing delegates. Single-line operations anchor exactly
    // across one or more blocks; newline-typed paragraph splits at a bare
    // caret still return false so the host can explain the limitation
    // instead of silently editing (s8.B.b.i.5).
    private bool ProposeTypedText(string text)
    {
        if (text.Contains('\n') || text.Contains('\r')) return false;
        if (HasDocumentSelection)
        {
            if (!TryOrderedSelection(out var start, out var end)) return false;
            if (text.Length == 0) return ProposeDocumentRangeText(start, end, string.Empty);
            return ProposeDocumentRangeText(start, end, text);
        }
        var caret = DocumentCaret;
        if (caret.BlockId == Guid.Empty) return false;
        if (text.Length == 0) return ProposeSelectionDeletion();
        return ProposeTextChange(caret.BlockId, caret.Offset, caret.Offset, text);
    }

    private bool ProposeSelectionDeletion()
    {
        if (!HasDocumentSelection || !TryOrderedSelection(out var start, out var end)) return false;
        return ProposeDocumentRangeText(start, end, string.Empty);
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
