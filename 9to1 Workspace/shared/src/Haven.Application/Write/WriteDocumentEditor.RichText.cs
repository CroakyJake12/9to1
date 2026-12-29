using Haven.Core;

namespace Haven.Application;

public sealed partial class WriteDocumentEditor
{
    // A mark at a collapsed caret applies to the next input, never retroactively
    // to the entire paragraph. It is transient until real content is inserted.
    private NotesTextRun? _typingFormat;

    public List<NotesNamedStyle> AvailableStyles
    {
        get
        {
            var defaults = NotesNamedStyle.CreateDefaults();
            var styles = Document.Styles.ToList();
            // Do not dirty older documents just by displaying the choices.
            for (var i = 0; i < defaults.Count; i++)
                if (!styles.Any(s => s.Id.Equals(defaults[i].Id, StringComparison.OrdinalIgnoreCase)))
                    styles.Insert(Math.Min(i, styles.Count), defaults[i]);
            return styles;
        }
    }

    private void RegisterStyle(NotesNamedStyle style)
    {
        if (!Document.Styles.Any(s => s.Id.Equals(style.Id, StringComparison.OrdinalIgnoreCase)))
            Document.Styles.Add(style);
    }

    public int StyleUseCount(string id) => TextBlocks().Count(b => b.StyleId == id);

    /// <summary>Rebase inherited properties in one history entry. Explicit
    /// marks, links, colours, custom spacing and unrelated styles survive.</summary>
    public bool UpdateStyle(string id, string family, double size, bool bold, bool italic, double spacing,
        bool? underline = null, bool? strikeThrough = null, NotesTextAlignment? alignment = null)
    {
        if (!AllowsDirectEdit || PageScopeId is not null || string.IsNullOrWhiteSpace(family)
            || family.Length > 256 || family.Any(char.IsControl) || !double.IsFinite(size)
            || size is < 4 or > 300 || !double.IsFinite(spacing) || spacing is < .7 or > 4
            || alignment is { } proposedAlignment && !Enum.IsDefined(proposedAlignment)) return false;
        var style = AvailableStyles.FirstOrDefault(s => s.Id == id);
        if (style is null) return false;
        var old = style.Character;
        Mutate(() =>
        {
            RegisterStyle(style);
            _typingFormat = null;
            foreach (var block in TextBlocks().Where(b => b.StyleId == id))
            {
                EnsureRuns(block);
                foreach (var run in block.Runs)
                {
                    if (run.FontFamily == old.FontFamily) run.FontFamily = family;
                    if (run.FontSize == old.FontSize) run.FontSize = size;
                    if (run.Bold == old.Bold) run.Bold = bold;
                    if (run.Italic == old.Italic) run.Italic = italic;
                    if (underline is { } underlineValue && run.Underline == old.Underline) run.Underline = underlineValue;
                    if (strikeThrough is { } strikeValue && run.StrikeThrough == old.StrikeThrough) run.StrikeThrough = strikeValue;
                }
                if (block.Paragraph.LineSpacing == style.Paragraph.LineSpacing)
                    block.Paragraph.LineSpacing = spacing;
                if (alignment is { } aligned && block.Paragraph.Alignment == style.Paragraph.Alignment)
                    block.Paragraph.Alignment = aligned;
            }
            old.FontFamily = family;
            old.FontSize = size;
            old.Bold = bold;
            old.Italic = italic;
            if (underline is { } finalUnderline) old.Underline = finalUnderline;
            if (strikeThrough is { } finalStrike) old.StrikeThrough = finalStrike;
            style.Paragraph.LineSpacing = spacing;
            if (alignment is { } finalAlignment) style.Paragraph.Alignment = finalAlignment;
        }, "Updated " + style.Name);
        return true;
    }

    private IEnumerable<NotesBlock> ParagraphsInSelection()
    {
        if (!TryOrderedSelection(out var from, out var to))
        {
            if (SelectedBlock is { } selected && IsTextBlock(selected)) yield return selected;
            yield break;
        }
        foreach (var block in TextBlocks().SkipWhile(b => b.Id != from.BlockId))
        {
            if (block.Id != to.BlockId || to.Offset > 0) yield return block;
            if (block.Id == to.BlockId) break;
        }
    }

    public bool TryHeadingShortcut()
    {
        if (!AllowsDirectEdit || HasDocumentSelection || SelectedBlock is not { Kind: NotesBlockKind.Paragraph } block)
            return false;
        var prefix = EditableText(block);
        if (prefix.Length is < 1 or > 6 || DocumentCaret.Offset != prefix.Length || prefix.Any(c => c != '#'))
            return false;
        var style = AvailableStyles.First(s => s.Id.Equals($"heading-{prefix.Length}", StringComparison.OrdinalIgnoreCase));
        Mutate(() =>
        {
            _typingFormat = null;
            RegisterStyle(style);
            block.Runs.Clear();
            block.PlainText = string.Empty;
            WriteNamedStyleOperations.Apply(block, style);
            SetCaretState(new(block.Id, 0));
        }, "Turned a heading shortcut into a heading");
        return true;
    }

    private static NotesTextRun WithText(NotesTextRun format, string text)
    {
        var run = CloneRun(format);
        run.Id = Guid.NewGuid();
        run.Text = text;
        return run;
    }

    // Split once and retain the original right-hand runs, including links and
    // inline marks. The left-hand block keeps its identity and all its anchors.
    private static List<NotesTextRun> DetachTail(NotesBlock block, int offset)
    {
        EnsureRuns(block);
        SplitRunBoundary(block, offset);
        var index = 0;
        while (index < block.Runs.Count && offset > 0)
            offset -= block.Runs[index++].Text.Length;
        var tail = block.Runs.GetRange(index, block.Runs.Count - index);
        block.Runs.RemoveRange(index, tail.Count);
        return tail;
    }

    private static void FinishRuns(NotesBlock block, NotesTextRun emptyFormat)
    {
        block.Runs.RemoveAll(r => r.Text.Length == 0);
        if (block.Runs.Count == 0) block.Runs.Add(WithText(emptyFormat, string.Empty));
        block.PlainText = EditableText(block);
    }

    private void InsertLines(NotesBlock block, int offset, string[] lines)
    {
        EnsureRuns(block);
        var format = _typingFormat ?? RunAt(block, RunIndexAtCaret(block, offset));
        var tail = DetachTail(block, offset);
        if (lines[0].Length > 0) block.Runs.Add(WithText(format, lines[0]));
        var page = PageFor(block);
        var at = page.Blocks.IndexOf(block) + 1;
        var current = block;
        var nextFormat = format;
        for (var i = 1; i < lines.Length; i++)
        {
            FinishRuns(current, nextFormat);
            current = NotesBlock.CreateParagraph();
            current.Runs.Clear();
            if (block.Kind == NotesBlockKind.Heading || block.StyleId is "title" or "subtitle")
            {
                var normal = Document.Styles.FirstOrDefault(s => s.Id == "normal");
                nextFormat = normal?.Character ?? new NotesTextRun();
                if (normal is not null) WriteNamedStyleOperations.CopyParagraph(normal.Paragraph, current.Paragraph);
            }
            if (lines[i].Length > 0) current.Runs.Add(WithText(nextFormat, lines[i]));
            page.Blocks.Insert(at++, current);
        }
        current.Runs.AddRange(tail);
        FinishRuns(current, nextFormat);
        if (lines.Length > 1) Renumber(page);
        _typingFormat = null;
        SetCaretState(new(current.Id, lines.Length == 1 ? offset + lines[0].Length : lines[^1].Length));
    }

    private static void JoinText(NotesBlock first, int offset, NotesBlock last, int suffixStart)
    {
        var format = RunAt(first, RunIndexAtCaret(first, offset));
        var suffix = DetachTail(last, suffixStart);
        DetachTail(first, offset);
        first.Runs.AddRange(suffix);
        FinishRuns(first, format);
    }

    public IReadOnlyList<NotesBlock> CopySelectionBlocks()
    {
        if (!TryOrderedSelection(out var start, out var end)) return [];
        var result = new List<NotesBlock>();
        foreach (var block in TextBlocks().SkipWhile(b => b.Id != start.BlockId))
        {
            var from = block.Id == start.BlockId ? start.Offset : 0;
            var to = block.Id == end.BlockId ? end.Offset : EditableText(block).Length;
            var clipped = new NotesBlock { Kind = block.Kind, StyleId = block.StyleId,
                ListMarker = from == 0 && to > 0 ? block.ListMarker : null };
            WriteNamedStyleOperations.CopyParagraph(block.Paragraph, clipped.Paragraph);
            var at = 0;
            foreach (var run in block.Runs)
            {
                var left = Math.Max(0, from - at);
                var right = Math.Min(run.Text.Length, to - at);
                if (right > left) clipped.Runs.Add(WithText(run, run.Text[left..right]));
                at += run.Text.Length;
            }
            if (block.Runs.Count == 0) clipped.Runs.Add(new NotesTextRun { Text = block.PlainText[from..to] });
            clipped.PlainText = EditableText(clipped);
            result.Add(clipped);
            if (block.Id == end.BlockId) break;
        }
        return result;
    }

    public bool PastePicture(NotesMediaData media)
    {
        if (!AllowsDirectEdit || DocumentCaret.BlockId == Guid.Empty) return false;
        Mutate(() =>
        {
            if (HasDocumentSelection) DeleteDocumentSelectionCore();
            var caret = DocumentCaret;
            var block = TextBlocks().First(b => b.Id == caret.BlockId);
            var page = PageFor(block);
            var at = page.Blocks.IndexOf(block);
            var after = block;
            if (caret.Offset > 0)
            {
                var format = RunAt(block, RunIndexAtCaret(block, caret.Offset));
                after = new NotesBlock { Runs = DetachTail(block, caret.Offset) };
                FinishRuns(block, format);
                FinishRuns(after, block.Kind == NotesBlockKind.Heading ? new NotesTextRun() : format);
                page.Blocks.Insert(++at, after);
            }
            page.Blocks.Insert(at, new NotesBlock { Kind = NotesBlockKind.Image, Media = media });
            Renumber(page);
            _typingFormat = null;
            EnsureRuns(after); // Retain the original admitted picture edit's run initialization.
            SetCaretState(new(after.Id, 0));
        }, "Pasted picture");
        return true;
    }

    /// <summary>Insert an inert clipboard fragment as one undoable document edit.</summary>
    public bool PasteParagraphs(IReadOnlyList<NotesBlock> source)
    {
        if (!AllowsDirectEdit || DocumentCaret.BlockId == Guid.Empty || source.Count == 0 || source.Any(b => !IsTextBlock(b)))
            return false;
        var styles = AvailableStyles;
        Mutate(() =>
        {
            if (HasDocumentSelection) DeleteDocumentSelectionCore();
            var caret = DocumentCaret;
            var target = TextBlocks().First(b => b.Id == caret.BlockId);
            var page = PageFor(target);
            var at = page.Blocks.IndexOf(target) + 1;
            var empty = EditableText(target).Length == 0;
            var original = target;
            var separate = source[0].ListMarker != null || source[0].StyleId != "normal";
            // A list or heading starts on its own line. At the beginning of an occupied
            // paragraph keep that paragraph and its anchors with the untouched text.
            if (separate && !empty && caret.Offset == 0)
            {
                page.Blocks.Insert(at - 1, target = new NotesBlock());
                empty = true;
            }
            var tail = DetachTail(target, caret.Offset);
            if (separate && caret.Offset > 0)
            {
                FinishRuns(target, new NotesTextRun());
                page.Blocks.Insert(at++, target = new NotesBlock());
                empty = true;
            }
            for (var i = 0; i < source.Count; i++)
            {
                var block = source[i];
                if (i > 0)
                {
                    target = new NotesBlock();
                    page.Blocks.Insert(at++, target);
                }
                if (i > 0 || empty)
                {
                    var style = styles.FirstOrDefault(s => s.Id == block.StyleId);
                    if (style is not null)
                    {
                        RegisterStyle(style);
                        WriteNamedStyleOperations.Apply(target, style);
                        target.Runs.Clear();
                    }
                    WriteNamedStyleOperations.CopyParagraph(block.Paragraph, target.Paragraph);
                    target.ListMarker = block.ListMarker;
                }
                foreach (var run in block.Runs) target.Runs.Add(WithText(run, run.Text));
                FinishRuns(target, block.Runs.FirstOrDefault() ?? new NotesTextRun());
            }
            var end = target.PlainText.Length;
            if ((source[^1].ListMarker != null || source[^1].StyleId != "normal") && tail.Any(run => run.Text.Length > 0))
            {
                var after = new NotesBlock { Kind = original.Kind, StyleId = original.StyleId, Runs = tail };
                WriteNamedStyleOperations.CopyParagraph(original.Paragraph, after.Paragraph);
                FinishRuns(after, new NotesTextRun());
                page.Blocks.Insert(at, after);
            }
            else
            {
                target.Runs.AddRange(tail);
                FinishRuns(target, target.Runs[0]);
            }
            Renumber(page);
            _typingFormat = null;
            SetCaretState(new(target.Id, end));
        }, "Pasted formatted text");
        return true;
    }
}
