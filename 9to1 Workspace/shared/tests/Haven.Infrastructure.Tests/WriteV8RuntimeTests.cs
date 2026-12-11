using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure.Tests;

/// <summary>
/// Lane-06 Write V8 runtime journeys added with the draft/recovery
/// reconciliation (s8.B.b.i.2, s8.B.b.ii.7, s8.B.b.iv.3, s8.B.b.iv.5, s8.B.b.v.5).
/// </summary>
public sealed class WriteV8RuntimeTests
{
    private static NotesDocument DocumentWithParagraph(string text)
    {
        var document = NotesDocument.Create("Doc");
        var block = document.Sections[0].Pages[0].Blocks[0];
        block.Kind = NotesBlockKind.Paragraph;
        block.PlainText = text;
        block.Runs = [new NotesTextRun { Text = text }];
        return document;
    }

    [Fact]
    public async Task Draft_journal_lists_retained_drafts_for_recovery_offer()
    {
        var directory = Directory.CreateTempSubdirectory("write-journal-").FullName;
        try
        {
            var journal = new FileWriteDraftJournal(directory);
            var draft = NotesDocument.Create("Recovered essay");
            await journal.WriteAsync(draft);

            var listed = await journal.ListAsync();
            var only = Assert.Single(listed);
            Assert.Equal(draft.Id, only.Id);
            Assert.Equal("Recovered essay", only.Title);

            await journal.ClearAsync(draft.Id);
            Assert.Empty(await journal.ListAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Stale_suggestion_anchor_refreshes_to_unique_match_then_accepts()
    {
        var document = DocumentWithParagraph("The quick brown fox");
        var suggester = new WriteDocumentEditor(document);
        Assert.True(suggester.SetMode(WriteEditingMode.Suggest));
        var block = document.Sections[0].Pages[0].Blocks[0];
        Assert.True(suggester.ProposeTextChange(block.Id, 4, 9, "slow", "Jacob"));
        var suggestion = Assert.Single(document.Suggestions);

        // Intervening direct edit moves the original text.
        var direct = new WriteDocumentEditor(document); // Fresh editors start in Edit mode.
        direct.SelectBlock(block.Id);
        direct.ReplaceSelectedText("A quick brown fox", 17);

        Assert.Equal(WriteSuggestionAnchorState.Stale, suggester.AnchorStateOf(suggestion));
        Assert.False(suggester.AcceptSuggestion(suggestion.Id));

        Assert.True(suggester.TryRefreshSuggestionAnchor(suggestion.Id));
        Assert.Equal(WriteSuggestionAnchorState.Exact, suggester.AnchorStateOf(suggestion));
        Assert.True(suggester.AcceptSuggestion(suggestion.Id));
        Assert.Equal("A slow brown fox", block.PlainText);
    }

    [Fact]
    public void Stale_suggestion_reattaches_only_to_matching_selected_text()
    {
        var document = DocumentWithParagraph("Alpha beta gamma");
        var editor = new WriteDocumentEditor(document);
        Assert.True(editor.SetMode(WriteEditingMode.Suggest));
        var block = document.Sections[0].Pages[0].Blocks[0];
        Assert.True(editor.ProposeTextChange(block.Id, 6, 10, "delta", "Jacob"));
        var suggestion = Assert.Single(document.Suggestions);

        // Move the anchored word elsewhere in the document.
        var direct = new WriteDocumentEditor(document);
        direct.SelectBlock(block.Id);
        direct.ReplaceSelectedText("Alpha gamma beta", 16);
        Assert.Equal(WriteSuggestionAnchorState.Stale, editor.AnchorStateOf(suggestion));

        // Reattach to the moved "beta" (offset 12..16) with matching expected text.
        Assert.False(editor.ReattachSuggestion(suggestion.Id, block.Id, 12, 16, "wrong"));
        Assert.True(editor.ReattachSuggestion(suggestion.Id, block.Id, 12, 16, "beta"));
        Assert.Equal(WriteSuggestionAnchorState.Exact, editor.AnchorStateOf(suggestion));
    }

    [Fact]
    public void Comments_post_reply_resolve_and_delete_in_view_mode()
    {
        var document = DocumentWithParagraph("Please review this sentence.");
        var editor = new WriteDocumentEditor(document);
        Assert.True(editor.SetMode(WriteEditingMode.View));
        editor.AddComment("Check the evidence here.");
        var comment = Assert.Single(document.Comments);

        Assert.True(editor.ReplyToComment(comment.Id, "Will do."));
        Assert.True(editor.SetCommentResolved(comment.Id, resolved: true));
        Assert.Equal(NotesCommentState.Resolved, comment.State);
        Assert.Single(comment.Replies);

        Assert.True(editor.SetCommentResolved(comment.Id, resolved: false));
        Assert.Equal(NotesCommentState.Reopened, comment.State);
        Assert.True(editor.DeleteComment(comment.Id));
        Assert.Empty(document.Comments);
    }

    [Fact]
    public void Page_layout_applies_as_one_undoable_change()
    {
        var document = DocumentWithParagraph("Body");
        var editor = new WriteDocumentEditor(document);
        var before = document.PageSetup.WidthPoints;

        Assert.True(editor.ApplyPageLayout(612, 792, "Portrait", 36, 36, 48, 48));
        Assert.Equal(612, document.PageSetup.WidthPoints);
        Assert.Equal(36, document.PageSetup.MarginTopPoints);

        Assert.True(editor.Undo());
        Assert.Equal(before, document.PageSetup.WidthPoints);

        Assert.False(editor.ApplyPageLayout(10, 792, "Portrait", 36, 36, 48, 48));
        Assert.Equal(before, document.PageSetup.WidthPoints);
    }

    [Fact]
    public void Footnotes_insert_renumber_by_document_order_and_delete_with_marker()
    {
        var document = DocumentWithParagraph("First paragraph here.");
        document.Sections[0].Pages[0].Blocks.Add(new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph,
            Order = 1,
            PlainText = "Second paragraph here.",
            Runs = [new NotesTextRun { Text = "Second paragraph here." }]
        });
        var editor = new WriteDocumentEditor(document);
        var second = document.Sections[0].Pages[0].Blocks[1];
        editor.SetDocumentCaret(second.Id, 7);
        var late = editor.InsertFootnote("Note in second paragraph");
        Assert.NotNull(late);
        var first = document.Sections[0].Pages[0].Blocks[0];
        editor.SetDocumentCaret(first.Id, 6);
        var early = editor.InsertFootnote("Note in first paragraph");
        Assert.NotNull(early);

        Assert.Equal(1, editor.FootnoteMarker(early!));
        Assert.Equal(2, editor.FootnoteMarker(late!));
        Assert.True(editor.Undo()); // Undo second insert; first note renumbers.
        Assert.Equal(1, editor.FootnoteMarker(late!));
        Assert.True(editor.Redo());
        Assert.True(editor.DeleteFootnote(early!.Id));
        Assert.Equal(1, editor.FootnoteMarker(late!));

        // Footnotes refused outside Edit mode with no silent bypass.
        Assert.True(editor.SetMode(WriteEditingMode.Suggest));
        Assert.Null(editor.InsertFootnote("Nope"));
        Assert.True(editor.SetMode(WriteEditingMode.View));
        Assert.Null(editor.InsertFootnote("Nope"));
    }

    [Fact]
    public void Endnotes_number_independently_and_page_numbering_scopes()
    {
        var document = DocumentWithParagraph("Body text here.");
        var editor = new WriteDocumentEditor(document);
        editor.SetDocumentCaret(document.Sections[0].Pages[0].Blocks[0].Id, 5);
        var end1 = editor.InsertEndnote("First endnote");
        var note1 = editor.InsertFootnote("First footnote");
        Assert.NotNull(end1);
        Assert.NotNull(note1);
        Assert.Equal(1, editor.FootnoteMarker(end1!));
        Assert.Equal(1, editor.FootnoteMarker(note1!));
        Assert.True(editor.DeleteFootnote(note1!.Id));
        Assert.Single(editor.EndnotesInDocumentOrder());

        Assert.True(editor.SetPageNumbering("LowerRoman", 4));
        Assert.Equal("LowerRoman", document.PageSetup.PageNumberFormat);
        Assert.Equal(4, document.PageSetup.PageNumberStart);
        Assert.True(editor.SetPageNumbering("UpperAlpha", 3, document.Sections[0].Id));
        Assert.Equal("UpperAlpha", document.Sections[0].PageSetup!.PageNumberFormat);
        Assert.Equal("LowerRoman", document.PageSetup.PageNumberFormat); // Section scope must not rewrite the document setup.
    }

    [Fact]
    public void Document_check_flags_missing_alt_ambiguous_links_and_heading_jumps()
    {
        var document = DocumentWithParagraph("Body");
        var page = document.Sections[0].Pages[0];
        page.Blocks.Add(new NotesBlock
        {
            Kind = NotesBlockKind.Image,
            Order = 1,
            Media = new NotesMediaData { OriginalName = "diagram.png", AltText = string.Empty }
        });
        page.Blocks.Add(new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph,
            Order = 2,
            PlainText = "Click here",
            Runs = [new NotesTextRun { Text = "Click here", Link = "https://example.invalid/x" }]
        });
        page.Blocks.Add(new NotesBlock
        {
            Kind = NotesBlockKind.Heading,
            StyleId = "heading-2",
            Order = 3,
            Runs = [new NotesTextRun { Text = "Skipped level" }]
        });
        var editor = new WriteDocumentEditor(document);
        var kinds = editor.DocumentCheckIssues().Select(issue => issue.Kind).ToArray();
        Assert.Contains("AlternativeText", kinds);
        Assert.Contains("LinkText", kinds);
        Assert.Contains("HeadingOrder", kinds);
    }

    [Fact]
    public void Spell_checker_uses_dictionary_stemming_suggestions_and_user_words()
    {
        var directory = Directory.CreateTempSubdirectory("write-spell-").FullName;
        try
        {
            var dictionaryDir = Path.Combine(directory, "hunspell");
            Directory.CreateDirectory(dictionaryDir);
            File.WriteAllLines(Path.Combine(dictionaryDir, "en_US.dic"),
                ["4", "hello", "world", "spelling", "evidence", "paragraph"]);
            var userPath = Path.Combine(directory, "user-dictionary.txt");
            var checker = new HunspellSpellChecker(userPath, dictionaryDir);

            Assert.True(checker.IsAvailable);
            Assert.True(checker.IsCorrect("hello"));
            Assert.True(checker.IsCorrect("paragraphs")); // Stemmed plural.
            Assert.False(checker.IsCorrect("helo"));
            Assert.Contains("hello", checker.Suggest("helo"));
            Assert.True(checker.AddToUserDictionary("helo"));
            Assert.True(checker.IsCorrect("helo"));
            Assert.Contains("helo", File.ReadAllText(userPath));

            var unavailable = new HunspellSpellChecker(userPath, Path.Combine(directory, "missing"));
            Assert.False(unavailable.IsAvailable);
            Assert.True(unavailable.IsCorrect("anything")); // Never flag without a dictionary.

            var document = DocumentWithParagraph("A helo world.");
            var editor = new WriteDocumentEditor(document);
            Assert.Empty(editor.SpellCheckIssues(unavailable));
            var issues = editor.SpellCheckIssues(checker);
            Assert.Empty(issues); // "helo" is now a user word.
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Print_generates_pdf_off_windows_and_reports_viewer_state_honestly()
    {
        var document = DocumentWithParagraph("Printable body text.");
        await using var diagnostics = new ProductionDiagnostics(new PrintTestPaths());
        var service = new NotesImportExportService(new NotesDocumentValidator(), diagnostics);
        var expectedPath = Path.Combine(Path.GetTempPath(), "Haven", "Print", "haven-notes-" + document.Id.ToString("N") + ".pdf");
        try
        {
            await service.PrintAsync(document, CancellationToken.None);
        }
        catch (InvalidOperationException ex)
        {
            // Off Windows the PDF is generated and handed to the platform viewer;
            // if no viewer is available the failure names the PDF path.
            Assert.Contains(".pdf", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        Assert.True(File.Exists(expectedPath), $"Print PDF missing at {expectedPath}");
    }

    [Fact]
    public void Paragraph_constraints_persist_and_toggle_independently()
    {
        var document = DocumentWithParagraph("Body");
        var editor = new WriteDocumentEditor(document);
        var block = document.Sections[0].Pages[0].Blocks[0];

        editor.SetKeepWithNext(true);
        editor.SetKeepLinesTogether(false);
        editor.SetWidowOrphanControl(false);

        Assert.True(block.Paragraph.KeepWithNext);
        Assert.False(block.Paragraph.KeepLinesTogether);
        Assert.False(block.Paragraph.WidowOrphanControl);

        var roundTripped = System.Text.Json.JsonSerializer.Deserialize<NotesDocument>(
            System.Text.Json.JsonSerializer.Serialize(document, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var copy = roundTripped!.Sections[0].Pages[0].Blocks[0];
        Assert.True(copy.Paragraph.KeepWithNext);
        Assert.False(copy.Paragraph.KeepLinesTogether);
    }

    private sealed class PrintTestPaths : IAppPaths
    {
        public PrintTestPaths()
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "haven-write-print-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataDirectory);
        }
        public string DataDirectory { get; }
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "missing.json");
    }
}
