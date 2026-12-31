using Haven.Core;

namespace Haven.Application;

public readonly record struct WriteDocumentPosition(Guid BlockId, int Offset);

public enum WriteSelectionRangeKind { Unavailable, Caret, Block, Document }
public enum WriteSelectionMarkState { Unavailable, Off, On, Mixed }

/// <summary>A transient formatting observation, not an editing capability.
/// LocalStart/LocalEnd retain the original block selection coordinates for
/// stale-selection checks. First is borrowed for inspection, or a detached
/// default-format projection with no document-owned run identity.</summary>
public sealed record WriteSelectionFormattingObservation(
    Guid? SelectedBlockId, Guid? AnchorPageId, Guid? CaretPageId,
    WriteDocumentPosition? Anchor, WriteDocumentPosition? Caret,
    WriteSelectionRangeKind RangeKind, int LocalStart, int LocalEnd,
    NotesTextRun? First,
    WriteSelectionMarkState Bold, WriteSelectionMarkState Italic,
    WriteSelectionMarkState Underline, WriteSelectionMarkState StrikeThrough);

public sealed partial class WriteDocumentEditor
{
    private WriteDocumentPosition? _documentAnchor;
    private WriteDocumentPosition? _documentCaret;

    public WriteDocumentPosition DocumentCaret
    {
        get
        {
            if (_documentCaret is { } caret && TextBlocks().Any(block => block.Id == caret.BlockId)) return Normalise(caret);
            var block = TextBlocks().FirstOrDefault();
            return block is null ? default : new WriteDocumentPosition(block.Id, 0);
        }
    }

    public WriteDocumentPosition? DocumentAnchor => _documentAnchor;
    public bool HasDocumentSelection => _documentAnchor is { } anchor && DocumentCaret != Normalise(anchor);

    public string SelectedDocumentText
    {
        get
        {
            if (!TryOrderedSelection(out var start, out var end)) return string.Empty;
            var blocks = TextBlocks();
            var startIndex = IndexOf(blocks, start.BlockId);
            var endIndex = IndexOf(blocks, end.BlockId);
            if (startIndex < 0 || endIndex < 0) return string.Empty;
            var parts = new List<string>();
            for (var index = startIndex; index <= endIndex; index++)
            {
                var block = blocks[index];
                var text = EditableText(block);
                var from = index == startIndex ? Math.Clamp(start.Offset, 0, text.Length) : 0;
                var to = index == endIndex ? Math.Clamp(end.Offset, 0, text.Length) : text.Length;
                parts.Add(text[from..Math.Max(from, to)]);
            }
            return string.Join("\n", parts);
        }
    }

    public IReadOnlyList<NotesBlock> TextBlocks() => Blocks().Where(IsTextBlock).ToArray();

    public void SetDocumentCaret(Guid blockId, int offset, bool extendSelection = false)
    {
        var blocks = TextBlocks();
        var block = blocks.FirstOrDefault(candidate => candidate.Id == blockId);
        if (block is null) return;
        var next = new WriteDocumentPosition(block.Id, Math.Clamp(offset, 0, EditableText(block).Length));
        var previous = DocumentCaret;
        _typingFormat = null;
        if (extendSelection) _documentAnchor ??= previous;
        else _documentAnchor = null;
        SetCaretState(next);
    }

    public void SelectAllDocumentText()
    {
        var blocks = TextBlocks();
        if (blocks.Count == 0) return;
        _typingFormat = null;
        _documentAnchor = new WriteDocumentPosition(blocks[0].Id, 0);
        var last = blocks[^1];
        SetCaretState(new WriteDocumentPosition(last.Id, EditableText(last).Length));
    }

    public (int Start, int End)? SelectionForBlock(Guid blockId)
    {
        if (!TryOrderedSelection(out var start, out var end)) return null;
        var blocks = TextBlocks();
        var blockIndex = IndexOf(blocks, blockId);
        var startIndex = IndexOf(blocks, start.BlockId);
        var endIndex = IndexOf(blocks, end.BlockId);
        if (blockIndex < startIndex || blockIndex > endIndex || blockIndex < 0) return null;
        // Drawing/hit-testing asks for a single block. Do not scan and
        // concatenate every preceding selected block just to answer it.
        return SelectionBounds(blocks[blockIndex], start, end, blockIndex == startIndex, blockIndex == endIndex);
    }

    public bool InsertDocumentText(string? text)
    {
        text ??= string.Empty;
        if (Mode == WriteEditingMode.View) return false;
        if (Mode == WriteEditingMode.Suggest) return ProposeTypedText(text);
        if (text.Length == 0 && !HasDocumentSelection) return false;
        var caret = DocumentCaret;
        if (caret.BlockId == Guid.Empty) return false;
        Mutate(() =>
        {
            if (HasDocumentSelection) DeleteDocumentSelectionCore();
            caret = DocumentCaret;
            var block = TextBlocks().First(candidate => candidate.Id == caret.BlockId);
            var current = EditableText(block);
            var offset = Math.Clamp(caret.Offset, 0, current.Length);
            var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            var lines = normalized.Split('\n');
            if (lines.Length == 1 && _typingFormat is null)
            {
                // Use the actual boundary, including when adjacent characters
                // are identical on both sides of a formatting change.
                var runIndex = RunIndexAtCaret(block, offset);
                var run = block.Runs[runIndex];
                var local = offset - block.Runs.Take(runIndex).Sum(r => r.Text.Length);
                run.Text = run.Text.Insert(local, lines[0]);
                block.PlainText = current.Insert(offset, lines[0]);
                SetCaretState(new(block.Id, offset + lines[0].Length));
            }
            else InsertLines(block, offset, lines);
        }, text.Contains('\n') || text.Contains('\r') ? "Inserted paragraph break" : "Edited document text");
        return true;
    }

    public bool DeleteDocumentSelection()
    {
        if (Mode == WriteEditingMode.View) return false;
        if (Mode == WriteEditingMode.Suggest) return ProposeSelectionDeletion();
        if (!HasDocumentSelection) return false;
        Mutate(DeleteDocumentSelectionCore, "Deleted selected text");
        return true;
    }

    public bool BackspaceDocument() => BackspaceDocument(false);

    public bool BackspaceDocument(bool byWord)
    {
        if (Mode == WriteEditingMode.View) return false;
        if (Mode == WriteEditingMode.Suggest && !HasDocumentSelection) return ProposeBackspace(byWord);
        if (HasDocumentSelection) return DeleteDocumentSelection();
        var caret = DocumentCaret;
        var blocks = TextBlocks();
        var index = IndexOf(blocks, caret.BlockId);
        if (index < 0) return false;
        var block = blocks[index];
        var text = EditableText(block);
        if (caret.Offset > 0)
        {
            Mutate(() =>
            {
                var boundary = DocumentTextEdit.Boundary(text, caret.Offset, false, byWord);
                ReplaceTextPreservingRuns(block, text.Remove(boundary, caret.Offset - boundary));
                SetCaretState(new WriteDocumentPosition(block.Id, boundary));
            }, "Deleted text");
            return true;
        }
        if (block.Paragraph.PageBreakBefore)
        {
            Mutate(() => block.Paragraph.PageBreakBefore = false, "Removed page break");
            return true;
        }
        if (index == 0) return false;
        var previous = blocks[index - 1];
        var previousText = EditableText(previous);
        Mutate(() =>
        {
            JoinText(previous, previousText.Length, block, 0);
            RemoveBlock(block);
            SetCaretState(new WriteDocumentPosition(previous.Id, previousText.Length));
        }, "Merged paragraphs");
        return true;
    }

    public bool DeleteForwardDocument() => DeleteForwardDocument(false);

    public bool DeleteForwardDocument(bool byWord)
    {
        if (Mode == WriteEditingMode.View) return false;
        if (Mode == WriteEditingMode.Suggest && !HasDocumentSelection) return ProposeDeleteForward(byWord);
        if (HasDocumentSelection) return DeleteDocumentSelection();
        var caret = DocumentCaret;
        var blocks = TextBlocks();
        var index = IndexOf(blocks, caret.BlockId);
        if (index < 0) return false;
        var block = blocks[index];
        var text = EditableText(block);
        if (caret.Offset < text.Length)
        {
            var boundary = DocumentTextEdit.Boundary(text, caret.Offset, true, byWord);
            Mutate(() => ReplaceTextPreservingRuns(block, text.Remove(caret.Offset, boundary - caret.Offset)), "Deleted text");
            SetCaretState(caret);
            return true;
        }
        if (index >= blocks.Count - 1) return false;
        var next = blocks[index + 1];
        if (next.Paragraph.PageBreakBefore)
        {
            Mutate(() => next.Paragraph.PageBreakBefore = false, "Removed page break");
            return true;
        }
        Mutate(() =>
        {
            JoinText(block, text.Length, next, 0);
            RemoveBlock(next);
            SetCaretState(new WriteDocumentPosition(block.Id, text.Length));
        }, "Merged paragraphs");
        return true;
    }

    public bool MoveDocumentCaret(int delta, bool extendSelection = false) =>
        MoveDocumentCaret(delta, extendSelection, false);

    public bool MoveDocumentCaret(int delta, bool extendSelection, bool byWord)
    {
        if (delta == 0) return false;
        if (!extendSelection && HasDocumentSelection && TryOrderedSelection(out var start, out var end))
        {
            var edge = delta < 0 ? start : end;
            SetDocumentCaret(edge.BlockId, edge.Offset, false);
            return true;
        }
        var blocks = TextBlocks();
        if (blocks.Count == 0) return false;
        var caret = DocumentCaret;
        var index = IndexOf(blocks, caret.BlockId);
        if (index < 0) return false;
        var next = caret;
        if (delta < 0)
        {
            if (caret.Offset > 0) next = caret with
                { Offset = DocumentTextEdit.Boundary(EditableText(blocks[index]), caret.Offset, false, byWord) };
            else if (index > 0) next = new WriteDocumentPosition(blocks[index - 1].Id, EditableText(blocks[index - 1]).Length);
            else return false;
        }
        else
        {
            var value = EditableText(blocks[index]);
            if (caret.Offset < value.Length) next = caret with
                { Offset = DocumentTextEdit.Boundary(value, caret.Offset, true, byWord) };
            else if (index < blocks.Count - 1) next = new WriteDocumentPosition(blocks[index + 1].Id, 0);
            else return false;
        }
        SetDocumentCaret(next.BlockId, next.Offset, extendSelection);
        return true;
    }

    public void MoveDocumentCaretToBoundary(bool end, bool extendSelection = false)
    {
        var caret = DocumentCaret;
        var block = TextBlocks().FirstOrDefault(candidate => candidate.Id == caret.BlockId);
        if (block is null) return;
        SetDocumentCaret(block.Id, end ? EditableText(block).Length : 0, extendSelection);
    }

    /// <summary>Ctrl+Home/End: caret to the first/last text block of the document (not just the current block).</summary>
    public void MoveDocumentCaretToDocumentBoundary(bool end, bool extendSelection = false)
    {
        var blocks = TextBlocks();
        if (blocks.Count == 0) return;
        var block = end ? blocks[^1] : blocks[0];
        SetDocumentCaret(block.Id, end ? EditableText(block).Length : 0, extendSelection);
    }

    private bool TryOrderedSelection(out WriteDocumentPosition start, out WriteDocumentPosition end)
    {
        start = end = default;
        if (_documentAnchor is not { } anchor) return false;
        anchor = Normalise(anchor);
        var caret = DocumentCaret;
        if (anchor == caret) return false;
        var blocks = TextBlocks();
        var anchorIndex = IndexOf(blocks, anchor.BlockId);
        var caretIndex = IndexOf(blocks, caret.BlockId);
        if (anchorIndex < 0 || caretIndex < 0) return false;
        if (anchorIndex < caretIndex || (anchorIndex == caretIndex && anchor.Offset <= caret.Offset))
        {
            start = anchor; end = caret;
        }
        else
        {
            start = caret; end = anchor;
        }
        return true;
    }

    private void DeleteDocumentSelectionCore()
    {
        if (!TryOrderedSelection(out var start, out var end)) return;
        var blocks = TextBlocks();
        var startIndex = IndexOf(blocks, start.BlockId);
        var endIndex = IndexOf(blocks, end.BlockId);
        if (startIndex < 0 || endIndex < 0) return;
        var first = blocks[startIndex];
        var firstText = EditableText(first);
        if (startIndex == endIndex)
        {
            ReplaceTextPreservingRuns(first, firstText.Remove(start.Offset, end.Offset - start.Offset));
            _documentAnchor = null;
            SetCaretState(start);
            return;
        }
        var last = blocks[endIndex];
        JoinText(first, start.Offset, last, end.Offset);
        foreach (var block in blocks.Skip(startIndex + 1).Take(endIndex - startIndex).ToArray()) RemoveBlock(block);
        _documentAnchor = null;
        SetCaretState(new WriteDocumentPosition(first.Id, start.Offset));
    }

    /// <summary>Inspect the exact formatting target without materializing runs,
    /// rewriting cached endpoints, or creating an undo entry. Caret formatting
    /// includes the existing next-input format. Both UI hosts use this owner.</summary>
    public WriteSelectionFormattingObservation ObserveSelectionFormatting()
    {
        var selected = SelectedBlock;
        var textAvailable = selected is not null && IsTextBlock(selected);
        var kind = !textAvailable ? WriteSelectionRangeKind.Unavailable
            : HasDocumentSelection ? WriteSelectionRangeKind.Document
            : HasSelection ? WriteSelectionRangeKind.Block : WriteSelectionRangeKind.Caret;
        WriteDocumentPosition? caret = textAvailable ? DocumentCaret : null;
        WriteDocumentPosition? anchor = textAvailable && DocumentAnchor is { } rawAnchor ? Normalise(rawAnchor) : null;
        if (kind == WriteSelectionRangeKind.Block)
            anchor = caret?.Offset == SelectionStart ? new WriteDocumentPosition(selected!.Id, SelectionEnd)
                : caret?.Offset == SelectionEnd ? new WriteDocumentPosition(selected!.Id, SelectionStart) : null;
        else if (kind == WriteSelectionRangeKind.Caret)
            anchor = caret;

        Guid? PageIdFor(WriteDocumentPosition? position) => position is { } value
            ? Document.Sections.SelectMany(section => section.Pages)
                .FirstOrDefault(page => page.Blocks.Any(block => block.Id == value.BlockId))?.Id : null;

        NotesTextRun? first = null;
        const int bold = 1, italic = 2, underline = 4, strike = 8;
        var common = bold | italic | underline | strike;
        var any = 0;
        void Observe(NotesTextRun run)
        {
            first ??= run;
            var marks = (run.Bold ? bold : 0) | (run.Italic ? italic : 0)
                | (run.Underline ? underline : 0) | (run.StrikeThrough ? strike : 0);
            common &= marks;
            any |= marks;
        }

        void ObserveRange(NotesBlock block, int start, int end)
        {
            if (block.Runs.Count == 0)
            {
                // The absent run would span the block's plain text. Inspect
                // that projection, not EnsureRuns, even after Undo or in View.
                if (OverlapsRange(0, block.PlainText.Length, start, end))
                    Observe(WriteNamedStyleOperations.DefaultRun(block, detached: true));
                return;
            }
            foreach (var run in ExistingRunsInRange(block, start, end)) Observe(run);
        }

        switch (kind)
        {
            case WriteSelectionRangeKind.Caret:
            {
                var caretBlock = selected!;
                Observe(_typingFormat ?? (caretBlock.Runs.Count == 0
                    ? WriteNamedStyleOperations.DefaultRun(caretBlock, detached: true)
                    : caretBlock.Runs[Math.Clamp(ActiveRunIndex, 0, caretBlock.Runs.Count - 1)]));
                break;
            }
            case WriteSelectionRangeKind.Block:
                ObserveRange(selected!, SelectionStart, SelectionEnd);
                break;
            case WriteSelectionRangeKind.Document:
                foreach (var range in DocumentSelectionRanges())
                    ObserveRange(range.Block, range.Start, range.End);
                break;
        }

        WriteSelectionMarkState Mark(int bit) => first is null ? WriteSelectionMarkState.Unavailable
            : (common & bit) != 0 ? WriteSelectionMarkState.On
            : (any & bit) != 0 ? WriteSelectionMarkState.Mixed : WriteSelectionMarkState.Off;
        return new(selected?.Id, PageIdFor(anchor), PageIdFor(caret), anchor, caret, kind,
            SelectionStart, SelectionEnd, first, Mark(bold), Mark(italic), Mark(underline), Mark(strike));
    }

    /// <summary>Existing desktop API: mixed marks are not reported as fully on.
    /// The canonical observation also represents their mixed/unavailable states.</summary>
    public (NotesTextRun? First, bool Bold, bool Italic, bool Underline, bool StrikeThrough) FormattingAtSelection()
    {
        var observation = ObserveSelectionFormatting();
        return (observation.First, observation.Bold == WriteSelectionMarkState.On,
            observation.Italic == WriteSelectionMarkState.On, observation.Underline == WriteSelectionMarkState.On,
            observation.StrikeThrough == WriteSelectionMarkState.On);
    }

    // One normalized document range for presentation and actual edits. The raw
    // anchor remains on the editor for compatibility; reads never rewrite it.
    private IEnumerable<(NotesBlock Block, int Start, int End)> DocumentSelectionRanges()
    {
        if (!TryOrderedSelection(out var start, out var end)) yield break;
        var blocks = TextBlocks();
        var startIndex = IndexOf(blocks, start.BlockId);
        var endIndex = IndexOf(blocks, end.BlockId);
        for (var blockIndex = startIndex; blockIndex <= endIndex; blockIndex++)
        {
            var block = blocks[blockIndex];
            var bounds = SelectionBounds(block, start, end, blockIndex == startIndex, blockIndex == endIndex);
            yield return (block, bounds.Start, bounds.End);
        }
    }

    private static (int Start, int End) SelectionBounds(NotesBlock block,
        WriteDocumentPosition start, WriteDocumentPosition end, bool isStart, bool isEnd)
    {
        var length = EditableText(block).Length;
        var from = isStart ? start.Offset : 0;
        var to = isEnd ? end.Offset : length;
        return (Math.Clamp(from, 0, length), Math.Clamp(to, 0, length));
    }

    private IEnumerable<NotesTextRun> SelectedRuns(bool splitBoundaries = false)
    {
        foreach (var range in DocumentSelectionRanges())
            foreach (var run in RunsInRange(range.Block, range.Start, range.End, splitBoundaries))
                yield return run;
    }

    // Actual edit paths retain their original EnsureRuns materialization and
    // end-then-start boundary splitting. The overlap operation itself is shared
    // with non-materializing presentation reads.
    private static List<NotesTextRun> RunsInRange(NotesBlock block, int start, int end, bool splitBoundaries = false)
    {
        EnsureRuns(block);
        if (splitBoundaries)
        {
            SplitRunBoundary(block, end);
            SplitRunBoundary(block, start);
        }
        return ExistingRunsInRange(block, start, end).ToList();
    }

    private static bool OverlapsRange(int runStart, int runEnd, int start, int end) =>
        runStart < end && runEnd > start;

    private static IEnumerable<NotesTextRun> ExistingRunsInRange(NotesBlock block, int start, int end)
    {
        var offset = 0;
        foreach (var run in block.Runs)
        {
            var runEnd = offset + run.Text.Length;
            if (OverlapsRange(offset, runEnd, start, end)) yield return run;
            offset = runEnd;
        }
    }

    private static void SplitRunBoundary(NotesBlock block, int offset)
    {
        if (offset <= 0) return;
        var total = block.Runs.Sum(run => run.Text.Length);
        if (offset >= total) return;
        var position = 0;
        for (var index = 0; index < block.Runs.Count; index++)
        {
            var run = block.Runs[index];
            var end = position + run.Text.Length;
            if (offset > position && offset < end)
            {
                var local = offset - position;
                var tail = CloneRun(run);
                tail.Id = Guid.NewGuid();
                tail.Text = run.Text[local..];
                run.Text = run.Text[..local];
                block.Runs.Insert(index + 1, tail);
                return;
            }
            position = end;
        }
    }

    private void SetCaretState(WriteDocumentPosition position)
    {
        var normalized = Normalise(position);
        _documentCaret = normalized;
        // A click/drag returning to its anchor is a caret, not a latent
        // selection. Otherwise the first insertion moves the caret away from
        // that anchor and the next insertion deletes the newly typed text.
        if (_documentAnchor is { } anchor && Normalise(anchor) == normalized)
            _documentAnchor = null;
        SelectedBlockId = normalized.BlockId;
        SelectedTableCellId = null;
        CaretIndex = SelectionStart = SelectionEnd = normalized.Offset;
        var block = TextBlocks().FirstOrDefault(candidate => candidate.Id == normalized.BlockId);
        ActiveRunIndex = block is null ? 0 : ObservedRunIndexAtCaret(block, normalized.Offset);
    }

    private WriteDocumentPosition Normalise(WriteDocumentPosition position)
    {
        var block = TextBlocks().FirstOrDefault(candidate => candidate.Id == position.BlockId);
        return block is null ? DocumentCaretFallback() : new WriteDocumentPosition(block.Id, Math.Clamp(position.Offset, 0, EditableText(block).Length));
    }

    private WriteDocumentPosition DocumentCaretFallback()
    {
        var block = TextBlocks().FirstOrDefault();
        return block is null ? default : new WriteDocumentPosition(block.Id, 0);
    }

    private void RemoveBlock(NotesBlock block)
    {
        var page = PageFor(block);
        page.Blocks.Remove(block);
        if (page.Blocks.Count == 0) page.Blocks.Add(NotesBlock.CreateParagraph());
        Renumber(page);
    }

    private static NotesBlock CreateContinuationBlock(NotesBlock source, string text)
    {
        var run = source.Runs.FirstOrDefault();
        var nextRun = run is null ? new NotesTextRun { Text = text } : CloneRun(run);
        nextRun.Id = Guid.NewGuid();
        nextRun.Text = text;
        return new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph,
            StyleId = "normal",
            PlainText = text,
            Runs = [nextRun],
            Paragraph = new NotesParagraphFormat()
        };
    }

    private static bool IsTextBlock(NotesBlock block) => block.Kind is NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code;

    private static int IndexOf(IReadOnlyList<NotesBlock> blocks, Guid id)
    {
        for (var index = 0; index < blocks.Count; index++) if (blocks[index].Id == id) return index;
        return -1;
    }
}
