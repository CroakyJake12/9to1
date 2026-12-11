using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure.Tests;

/// <summary>
/// Specification V8 s8.B.b.iv tranche: formatting and multi-block
/// suggestions, exact-anchor stale refusal/recovery, suggestion validation,
/// and revision restore semantics (v.5). Model/persistence only.
/// </summary>
public sealed class WriteSuggestionRuntimeTests
{
    [Fact]
    public void Formatting_suggestion_records_without_applying_and_accept_applies_only_its_range()
    {
        var document = ParagraphDocument("Alpha beta");
        var block = document.Sections[0].Pages[0].Blocks[0];
        var editor = new WriteDocumentEditor(document);
        editor.SetMode(WriteEditingMode.Suggest);
        editor.SelectBlock(block.Id, 10, 6, 10);

        editor.ToggleCharacter(WriteCharacterFormat.Bold);
        var suggestion = Assert.Single(editor.PendingSuggestions);
        Assert.Equal(WriteSuggestionKind.Formatting, suggestion.Kind);
        Assert.Equal(WriteSuggestionFormat.Bold, suggestion.Format);
        Assert.False(suggestion.OriginalFormatEnabled);
        Assert.True(suggestion.ProposedFormatEnabled);
        Assert.Equal("beta", suggestion.OriginalText);
        Assert.DoesNotContain(block.Runs, run => run.Bold);

        Assert.True(editor.AcceptSuggestion(suggestion.Id));
        Assert.Equal("Alpha beta", block.PlainText);
        Assert.Contains(block.Runs, run => run.Text == "beta" && run.Bold);
        Assert.Contains(block.Runs, run => run.Text.StartsWith("Alpha", StringComparison.Ordinal) && !run.Bold);

        // Already-uniform formatting proposes nothing.
        editor.SelectBlock(block.Id, 10, 6, 10);
        Assert.False(editor.ProposeCharacterFormatting(WriteCharacterFormat.Bold, enabled: true));
    }

    [Fact]
    public void Formatting_suggestion_is_stale_after_intervening_formatting_edit()
    {
        var document = ParagraphDocument("Alpha beta");
        var block = document.Sections[0].Pages[0].Blocks[0];
        var editor = new WriteDocumentEditor(document);
        editor.SetMode(WriteEditingMode.Suggest);
        editor.SelectBlock(block.Id, 10, 6, 10);
        Assert.True(editor.ProposeCharacterFormatting(WriteCharacterFormat.Bold, enabled: true));
        var suggestion = Assert.Single(editor.PendingSuggestions);

        editor.SetMode(WriteEditingMode.Edit);
        editor.SelectBlock(block.Id, 10, 6, 10);
        editor.ToggleCharacter(WriteCharacterFormat.Bold);
        Assert.Contains(block.Runs, run => run.Bold);

        editor.SetMode(WriteEditingMode.Suggest);
        Assert.Equal(WriteSuggestionAnchorState.Stale, editor.AnchorStateOf(suggestion));
        Assert.False(editor.AcceptSuggestion(suggestion.Id));
        Assert.Equal(WriteSuggestionStatus.Proposed, suggestion.Status);
    }

    [Fact]
    public void Multi_block_proposal_revalidates_every_segment_on_accept()
    {
        var document = ParagraphDocument("Alpha", "Beta", "Gamma");
        var editor = new WriteDocumentEditor(document);
        var blocks = editor.TextBlocks().ToArray();
        editor.SetMode(WriteEditingMode.Suggest);
        Assert.True(editor.ProposeDocumentRangeText(
            new WriteDocumentPosition(blocks[0].Id, 2),
            new WriteDocumentPosition(blocks[2].Id, 3), "merged\ntail"));
        var suggestion = Assert.Single(editor.PendingSuggestions);
        Assert.Equal("pha\nBeta\nGam", suggestion.OriginalText);
        Assert.Equal(blocks[2].Id, suggestion.EndBlockId);
        Assert.Equal(3, editor.TextBlocks().Count);

        Assert.True(editor.AcceptSuggestion(suggestion.Id));
        Assert.Equal(["Almerged", "tailma"], editor.TextBlocks().Select(block => block.PlainText).ToArray());

        Assert.True(editor.Undo());
        Assert.Equal(["Alpha", "Beta", "Gamma"], editor.TextBlocks().Select(block => block.PlainText).ToArray());
    }

    [Fact]
    public void Multi_block_deletion_and_typing_proposals_and_stale_refusal()
    {
        var document = ParagraphDocument("Alpha", "Beta", "Gamma");
        var editor = new WriteDocumentEditor(document);
        var blocks = editor.TextBlocks().ToArray();
        editor.SetMode(WriteEditingMode.Suggest);
        editor.SetDocumentCaret(blocks[0].Id, 2);
        editor.SetDocumentCaret(blocks[2].Id, 3, extendSelection: true);
        Assert.True(editor.InsertDocumentText("X"));
        Assert.Equal(["Alpha", "Beta", "Gamma"], editor.TextBlocks().Select(block => block.PlainText).ToArray());
        var typing = Assert.Single(editor.PendingSuggestions);
        Assert.Equal(blocks[2].Id, typing.EndBlockId);

        editor.SetMode(WriteEditingMode.Edit);
        editor.SelectBlock(blocks[1].Id);
        editor.ReplaceSelectedText("Changed", 7);
        editor.SetMode(WriteEditingMode.Suggest);
        Assert.False(editor.AcceptSuggestion(typing.Id));
        Assert.Equal(["Alpha", "Changed", "Gamma"], editor.TextBlocks().Select(block => block.PlainText).ToArray());

        Assert.True(editor.DismissSuggestion(typing.Id));
        Assert.True(editor.ProposeDocumentRangeText(
            new WriteDocumentPosition(blocks[0].Id, 2),
            new WriteDocumentPosition(blocks[2].Id, 3), string.Empty));
        var deletion = Assert.Single(editor.PendingSuggestions);
        Assert.True(editor.AcceptSuggestion(deletion.Id));
        Assert.Equal(["Alma"], editor.TextBlocks().Select(block => block.PlainText).ToArray());
    }

    [Fact]
    public void Refresh_and_reattach_recover_moved_and_missing_anchors_exactly()
    {
        var document = ParagraphDocument("Alpha one", "Second block");
        var editor = new WriteDocumentEditor(document);
        var blocks = editor.TextBlocks().ToArray();
        editor.SetMode(WriteEditingMode.Suggest);
        Assert.True(editor.ProposeTextChange(blocks[0].Id, 6, 9, "1"));
        var moved = Assert.Single(editor.PendingSuggestions);

        editor.SetMode(WriteEditingMode.Edit);
        editor.SelectBlock(blocks[0].Id);
        editor.ReplaceSelectedText("Alpha uno one", 13);
        editor.SetMode(WriteEditingMode.Suggest);
        Assert.Equal(WriteSuggestionAnchorState.Stale, editor.AnchorStateOf(moved));
        Assert.True(editor.TryRefreshSuggestionAnchor(moved.Id));
        Assert.Equal(10, moved.StartOffset);
        Assert.True(editor.AcceptSuggestion(moved.Id));
        Assert.Equal("Alpha uno 1", blocks[0].PlainText);

        // Anchor block deleted: refresh can reattach only to a unique exact match.
        Assert.True(editor.ProposeTextChange(blocks[1].Id, 0, 6, "2nd"));
        var orphaned = Assert.Single(editor.PendingSuggestions);
        editor.SetMode(WriteEditingMode.Edit);
        editor.SelectBlock(blocks[1].Id);
        Assert.True(editor.DeleteSelected());
        editor.SetMode(WriteEditingMode.Suggest);
        Assert.Equal(WriteSuggestionAnchorState.MissingAnchorBlock, editor.AnchorStateOf(orphaned));
        Assert.False(editor.TryRefreshSuggestionAnchor(orphaned.Id));

        editor.SetMode(WriteEditingMode.Edit);
        var recreated = editor.InsertBlock(NotesBlockKind.Paragraph);
        editor.ReplaceSelectedText("Second block", 12);
        editor.SetMode(WriteEditingMode.Suggest);
        Assert.False(editor.ReattachSuggestion(orphaned.Id, recreated.Id, 0, 6, "Wrong!"));
        Assert.True(editor.ReattachSuggestion(orphaned.Id, recreated.Id, 0, 6, "Second"));
        Assert.True(editor.AcceptSuggestion(orphaned.Id));
        Assert.Equal("2nd block", recreated.PlainText);
    }

    [Fact]
    public void Validator_checks_suggestion_structure_and_warns_on_missing_anchors()
    {
        var validator = new NotesDocumentValidator();
        var document = ParagraphDocument("Alpha", "Beta");
        var blocks = document.Sections[0].Pages[0].Blocks;
        var suggestion = new WriteSuggestion
        {
            BlockId = blocks[0].Id, StartOffset = 0, EndOffset = 5,
            OriginalText = "Alpha", ProposedText = "Al", Kind = WriteSuggestionKind.Replacement
        };
        document.Suggestions.Add(suggestion);
        Assert.True(validator.Validate(document).IsValid);

        suggestion.StartOffset = -1;
        Assert.False(validator.Validate(document).IsValid);
        suggestion.StartOffset = 0;

        suggestion.Status = WriteSuggestionStatus.Accepted;
        Assert.False(validator.Validate(document).IsValid);
        suggestion.Status = WriteSuggestionStatus.Proposed;

        suggestion.Format = WriteSuggestionFormat.Bold;
        Assert.False(validator.Validate(document).IsValid);
        suggestion.Kind = WriteSuggestionKind.Formatting;
        suggestion.Format = WriteSuggestionFormat.None;
        Assert.False(validator.Validate(document).IsValid);
        suggestion.Kind = WriteSuggestionKind.Replacement;
        suggestion.Format = WriteSuggestionFormat.None;

        document.Suggestions.Add(new WriteSuggestion { Id = suggestion.Id, BlockId = blocks[1].Id, OriginalText = "", Kind = WriteSuggestionKind.Insertion });
        Assert.False(validator.Validate(document).IsValid);
        document.Suggestions.RemoveAt(1);

        suggestion.EndBlockId = blocks[1].Id;
        suggestion.EndOffset = 4;
        suggestion.OriginalText = "Alpha\nBeta";
        Assert.True(validator.Validate(document).IsValid);
        suggestion.EndBlockId = blocks[0].Id;
        suggestion.EndOffset = 5;
        suggestion.OriginalText = "Alpha";
        Assert.True(validator.Validate(document).IsValid);

        var orphan = new WriteSuggestion
        {
            BlockId = Guid.NewGuid(), StartOffset = 0, EndOffset = 3,
            OriginalText = "abc", ProposedText = "x", Kind = WriteSuggestionKind.Replacement
        };
        document.Suggestions.Add(orphan);
        var result = validator.Validate(document);
        Assert.True(result.IsValid);
        Assert.Contains(result.Issues, issue => !issue.IsError && issue.Path.Contains("suggestions"));
    }

    [Fact]
    public void Revision_restore_appends_history_keeps_version_and_is_undoable()
    {
        var document = ParagraphDocument("First text");
        var editor = new WriteDocumentEditor(document);
        var block = editor.TextBlocks().Single();
        var snapshot = editor.Snapshot();
        document.Version = 7;

        editor.SelectBlock(block.Id);
        editor.ReplaceSelectedText("Second text", 11);
        editor.AddComment("Later note");
        Assert.Equal("Second text", block.PlainText);

        Assert.True(editor.RestoreContentFrom(snapshot));
        var restoredBlock = editor.TextBlocks().Single();
        Assert.Equal("First text", restoredBlock.PlainText);
        Assert.Empty(document.Comments);
        Assert.Equal(7, document.Version);
        Assert.Contains(document.Revisions, revision => revision.Kind == NotesRevisionKind.Restored);

        Assert.True(editor.Undo());
        Assert.Equal("Second text", editor.TextBlocks().Single().PlainText);
        Assert.Single(document.Comments);
        Assert.True(editor.Redo());
        Assert.Equal("First text", editor.TextBlocks().Single().PlainText);

        var other = ParagraphDocument("Other");
        Assert.False(editor.RestoreContentFrom(other));
        Assert.Equal("First text", editor.TextBlocks().Single().PlainText);

        editor.SetMode(WriteEditingMode.View);
        Assert.False(editor.RestoreContentFrom(snapshot));

        Assert.Equal("First text", snapshot.Sections[0].Pages[0].Blocks[0].PlainText);
    }

    private static NotesDocument ParagraphDocument(params string[] texts)
    {
        var document = NotesDocument.Create("Suggestions");
        var page = document.Sections[0].Pages[0];
        page.Blocks.Clear();
        for (var index = 0; index < texts.Length; index++)
        {
            var block = NotesBlock.CreateParagraph(texts[index]);
            block.Runs = [new NotesTextRun { Text = texts[index] }];
            block.Order = index;
            page.Blocks.Add(block);
        }
        return document;
    }
}
