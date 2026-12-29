using Haven.Core;

namespace Haven.Application;

/// <summary>Canonical materialization of a Notes named style; callers own authorization, transaction and undo.</summary>
public static class WriteNamedStyleOperations
{
    public static void Apply(NotesBlock block, NotesNamedStyle style)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(style);
        block.StyleId = style.Id;
        block.Metadata.Remove("docxParagraphStyle");
        block.Kind = style.Id switch
        {
            "heading-1" or "heading-2" or "heading-3" or "heading-4" or "heading-5" or "heading-6" => NotesBlockKind.Heading,
            "quote" => NotesBlockKind.Quote,
            "code" => NotesBlockKind.Code,
            _ => NotesBlockKind.Paragraph
        };
        if (block.Kind == NotesBlockKind.Heading)
            block.Metadata["headingLevel"] = style.Id[^1].ToString();
        else block.Metadata.Remove("headingLevel");
        CopyParagraph(style.Paragraph, block.Paragraph);
        EnsureRuns(block);
        foreach (var run in block.Runs)
        {
            var link = run.Link;
            var language = run.Language;
            CopyCharacter(style.Character, run);
            run.Link = link;
            run.Language = language;
        }
    }

    // An unmaterialized legacy text block has the same formatting defaults in
    // a read-only projection as it does when an admitted edit creates its run.
    // The detached projection has no document-owned run identity and is never
    // inserted into the block, including when the document is in View mode.
    internal static NotesTextRun DefaultRun(NotesBlock block, bool detached)
    {
        var run = new NotesTextRun
        {
            Text = block.PlainText,
            Bold = block.Kind == NotesBlockKind.Heading,
            Italic = block.Kind == NotesBlockKind.Quote,
            FontFamily = block.Kind == NotesBlockKind.Code ? "Cascadia Mono" : "Montserrat",
            FontSize = block.Kind == NotesBlockKind.Heading ? 24 : 14
        };
        if (detached) run.Id = Guid.Empty;
        return run;
    }

    internal static void EnsureRuns(NotesBlock block)
    {
        if (block.Runs.Count == 0) block.Runs.Add(DefaultRun(block, detached: false));
    }
    internal static void CopyCharacter(NotesTextRun source, NotesTextRun target) { var text = target.Text; target.FontFamily = source.FontFamily; target.FontSize = source.FontSize; target.Bold = source.Bold; target.FontWeight = source.FontWeight; target.Italic = source.Italic; target.Underline = source.Underline; target.StrikeThrough = source.StrikeThrough; target.Foreground = source.Foreground; target.Background = source.Background; target.Link = source.Link; target.Language = source.Language; target.Text = text; }
    internal static void CopyParagraph(NotesParagraphFormat source, NotesParagraphFormat target) { target.Alignment = source.Alignment; target.LineSpacing = source.LineSpacing; target.SpaceBefore = source.SpaceBefore; target.SpaceAfter = source.SpaceAfter; target.IndentLeft = source.IndentLeft; target.IndentRight = source.IndentRight; target.FirstLineIndent = source.FirstLineIndent; target.KeepWithNext = source.KeepWithNext; target.KeepLinesTogether = source.KeepLinesTogether; target.WidowOrphanControl = source.WidowOrphanControl; target.PageBreakBefore = source.PageBreakBefore; }
}
