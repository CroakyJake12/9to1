using Haven.Core;

namespace Haven.Application;

public sealed partial class WriteDocumentEditor
{
    /// <summary>Accept only detached objects already cloned by Home. A single paste
    /// creates one undo step, even for several paragraphs or a whole table.</summary>
    public bool PasteSelection(IReadOnlyList<NotesBlock> blocks)
    {
        if (!AllowsDirectEdit || blocks.Count == 0 || blocks.Any(block => block.Id == Guid.Empty ||
            (!IsTextBlock(block) && block.Kind is not (NotesBlockKind.Table or NotesBlockKind.Shape or
                NotesBlockKind.List or NotesBlockKind.Canvas))) ||
            blocks.Select(b => b.Id).Distinct().Count() != blocks.Count ||
            blocks.Select(b => b.Id).Intersect(Blocks().Select(b => b.Id)).Any()) return false;
        // Resolve automatic colours at the destination. Slides and boards inherit
        // them from the surface. Write represents automatic ink and no fill explicitly.
        var transfer = new NotesDocument();
        var incoming = transfer.Sections[0].Pages[0];
        incoming.Blocks = [.. blocks];
        Renumber(incoming);
        foreach (var run in blocks.SelectMany(block => block.Runs))
        {
            if (string.IsNullOrWhiteSpace(run.Foreground)) run.Foreground = NotesTextRun.AutomaticInk;
            if (string.IsNullOrWhiteSpace(run.Background)) run.Background = NotesTextRun.NoFill;
        }
        // Never admit an unsaveable clipboard item to edit history. The same validator
        // also checks the complete document at the repository boundary.
        if (!new NotesDocumentValidator().Validate(transfer).IsValid)
            throw new InvalidDataException("This selection contains unsupported formatting. Try pasting as plain text.");
        if (SelectedBlock is { } text && IsTextBlock(text) && blocks.All(IsTextBlock))
            return PasteParagraphs(blocks);
        var page = PageForSelection();
        var selected = SelectedBlock;
        var at = selected is null ? page.Blocks.Count : page.Blocks.IndexOf(selected) + 1;
        if (HasDocumentSelection) return false;
        Mutate(() =>
        {
            if (selected is not null && IsTextBlock(selected))
            {
                var position = DocumentCaret;
                if (position.Offset == 0) at--;
                else if (position.Offset < EditableText(selected).Length)
                {
                    var after = new NotesBlock { Kind = selected.Kind, StyleId = selected.StyleId,
                        Runs = DetachTail(selected, position.Offset) };
                    WriteNamedStyleOperations.CopyParagraph(selected.Paragraph, after.Paragraph);
                    FinishRuns(selected, new());
                    FinishRuns(after, new());
                    page.Blocks.Insert(at, after);
                }
            }
            page.Blocks.InsertRange(at, blocks);
            Renumber(page);
            SelectBlock(blocks[^1].Id);
        }, "Pasted document selection");
        return true;
    }
}
