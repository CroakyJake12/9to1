using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure.Tests;

/// <summary>
/// Specification V8 s8.B.b runtime semantics owned by the Write model lane:
/// canonical first save and recoverable drafts (i.2/i.4/v.5), stable
/// sections and views (ii.1-ii.4), and Edit/Suggest/View editing semantics
/// (i.5/iv). Uses the real .9to1w package store and the real file journal.
/// </summary>
public sealed class WriteDocumentRuntimeTests
{
    [Fact]
    public async Task CreateDraft_is_unsaved_and_journal_write_never_reports_saved()
    {
        using var directory = new TemporaryDirectory();
        var journal = new FileWriteDraftJournal(directory.Sub("drafts"));
        var store = new WriteNativeDocumentPackageStore();
        var session = WriteDocumentSession.CreateDraft(store, journal);

        Assert.True(session.IsUnsavedDraft);
        Assert.False(session.IsDirty);
        Assert.Null(session.CanonicalDestinationPath);
        Assert.Equal("Unsaved draft", session.SaveStateText);
        Assert.Equal(WriteDocumentView.Continuous, session.Editor.View);
        Assert.Equal(NotesLayoutMode.Continuous, session.Document.LayoutMode);
        Assert.Equal(0, session.Document.Version);

        var block = session.Document.Sections[0].Pages[0].Blocks[0];
        session.Editor.ReplaceSelectedText("Recoverable words", 17);
        Assert.True(session.IsDirty);

        Assert.True(await session.JournalAsync());
        Assert.True(session.HasRecoverableDraft);
        Assert.True(session.IsUnsavedDraft);
        Assert.Contains("Unsaved draft", session.SaveStateText);
        Assert.Null(session.CanonicalDestinationPath);

        var recovered = await journal.LoadAsync(session.Document.Id);
        Assert.NotNull(recovered);
        Assert.Equal(session.Document.Id, recovered!.Id);
        Assert.Equal("Recoverable words", recovered.Sections[0].Pages[0].Blocks[0].PlainText);

        var cancelled = await session.SaveAsync();
        Assert.Equal(WriteSaveOutcome.NeedsDestination, cancelled.Outcome);
        Assert.True(session.IsUnsavedDraft);
        Assert.NotNull(await journal.LoadAsync(session.Document.Id));
    }

    [Fact]
    public async Task First_canonical_save_establishes_destination_and_clears_journal()
    {
        using var directory = new TemporaryDirectory();
        var journal = new FileWriteDraftJournal(directory.Sub("drafts"));
        var store = new WriteNativeDocumentPackageStore();
        var session = WriteDocumentSession.CreateDraft(store, journal, "Coursework");
        session.Editor.ReplaceSelectedText("First version", 13);
        Assert.True(await session.JournalAsync());

        var destination = Path.Combine(directory.Sub("docs"), "coursework.9to1w");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var first = await session.SaveAsync(destination);

        Assert.Equal(WriteSaveOutcome.Saved, first.Outcome);
        Assert.True(first.IsFirstCanonicalSave);
        Assert.False(session.IsUnsavedDraft);
        Assert.False(session.IsDirty);
        Assert.False(session.HasRecoverableDraft);
        Assert.Equal("Saved locally", session.SaveStateText);
        Assert.Equal(Path.GetFullPath(destination), session.CanonicalDestinationPath);
        Assert.Null(await journal.LoadAsync(session.Document.Id));

        session.Editor.ReplaceSelectedText("Second version", 14);
        Assert.True(session.IsDirty);
        Assert.Equal("Unsaved changes", session.SaveStateText);
        var second = await session.SaveAsync();
        Assert.Equal(WriteSaveOutcome.Saved, second.Outcome);
        Assert.False(second.IsFirstCanonicalSave);

        var opened = await store.OpenAsync(destination);
        Assert.True(opened.IsSuccess, opened.Error?.Message);
        Assert.Equal("Second version", opened.Value!.Sections[0].Pages[0].Blocks[0].PlainText);
        Assert.Equal(session.Document.Id, opened.Value.Id);
    }

    [Fact]
    public async Task Failed_first_save_keeps_unsaved_draft_state_and_journal()
    {
        using var directory = new TemporaryDirectory();
        var journal = new FileWriteDraftJournal(directory.Sub("drafts"));
        var store = new WriteNativeDocumentPackageStore();
        var session = WriteDocumentSession.CreateDraft(store, journal);
        session.Editor.ReplaceSelectedText("Kept safe", 9);
        Assert.True(await session.JournalAsync());

        var wrongExtension = await session.SaveAsync(Path.Combine(directory.Path, "draft.docx"));
        Assert.Equal(WriteSaveOutcome.Failed, wrongExtension.Outcome);
        Assert.Equal(WriteNativeDocumentPackageErrorCode.ExportUnsupported, wrongExtension.Error!.Code);
        Assert.True(session.IsUnsavedDraft);
        Assert.Null(session.CanonicalDestinationPath);
        Assert.NotNull(await journal.LoadAsync(session.Document.Id));

        var missingFolder = await session.SaveAsync(Path.Combine(directory.Path, "missing", "draft.9to1w"));
        Assert.Equal(WriteSaveOutcome.Failed, missingFolder.Outcome);
        Assert.True(session.IsUnsavedDraft);
        Assert.NotNull(await journal.LoadAsync(session.Document.Id));
    }

    [Fact]
    public async Task SaveCopy_creates_independent_document_and_leaves_original_alone()
    {
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.Sub("docs"));
        var journal = new FileWriteDraftJournal(directory.Sub("drafts"));
        var store = new WriteNativeDocumentPackageStore();
        var session = WriteDocumentSession.CreateDraft(store, journal);
        var block = session.Document.Sections[0].Pages[0].Blocks[0];
        block.PlainText = "Shared wording";
        block.Runs = [new NotesTextRun { Text = "Shared wording" }];
        var child = session.Editor.CreateSection("Appendix", WriteSectionPlacement.Inside, session.Document.Sections[0].Id);
        Assert.NotNull(child);
        session.Editor.SelectBlock(block.Id);
        session.Editor.AddComment("Check this");

        var originalPath = Path.Combine(directory.Sub("docs"), "original.9to1w");
        Assert.Equal(WriteSaveOutcome.Saved, (await session.SaveAsync(originalPath)).Outcome);
        var originalSectionIds = session.Document.Sections.Select(section => section.Id).ToHashSet();
        var originalBlockIds = session.Document.Sections.SelectMany(s => s.Pages).SelectMany(p => p.Blocks).Select(b => b.Id).ToHashSet();

        var copyPath = Path.Combine(directory.Sub("docs"), "copy.9to1w");
        var copy = await session.SaveCopyAsync(copyPath);

        Assert.NotEqual(session.Document.Id, copy.Document.Id);
        Assert.Equal(Path.GetFullPath(copyPath), copy.CanonicalDestinationPath);
        Assert.False(copy.IsUnsavedDraft);
        Assert.All(copy.Document.Sections.Select(section => section.Id), id => Assert.DoesNotContain(id, originalSectionIds));
        Assert.All(copy.Document.Sections.SelectMany(s => s.Pages).SelectMany(p => p.Blocks).Select(b => b.Id), id => Assert.DoesNotContain(id, originalBlockIds));
        var copiedChild = copy.Document.Sections.Single(section => section.Title == "Appendix");
        Assert.Equal(copy.Document.Sections[0].Id, copiedChild.ParentId);
        var copiedComment = Assert.Single(copy.Document.Comments);
        Assert.Equal(copy.Document.Sections[0].Pages[0].Blocks[0].Id, copiedComment.BlockId);
        Assert.Equal(session.Document.Id, (await store.OpenAsync(originalPath)).Value!.Id);
    }

    [Fact]
    public async Task Views_preserve_selection_and_content_and_persist_through_package()
    {
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.Sub("docs"));
        var session = WriteDocumentSession.CreateDraft(new WriteNativeDocumentPackageStore(), null);
        var page = session.Document.Sections[0].Pages[0];
        var first = page.Blocks[0];
        first.PlainText = "Alpha";
        first.Runs = [new NotesTextRun { Text = "Alpha" }];
        var second = NotesBlock.CreateParagraph();
        second.PlainText = "Beta";
        second.Runs = [new NotesTextRun { Text = "Beta" }];
        page.Blocks.Add(second);
        first.Order = 0;
        second.Order = 1;

        session.Editor.SetDocumentCaret(first.Id, 2);
        session.Editor.SetDocumentCaret(second.Id, 3, extendSelection: true);
        var caretBefore = session.Editor.DocumentCaret;
        Assert.True(session.Editor.HasDocumentSelection);

        Assert.True(session.Editor.SetView(WriteDocumentView.Book));
        Assert.Equal(WriteDocumentView.Book, session.Editor.View);
        Assert.Equal(NotesLayoutMode.Paginated, session.Document.LayoutMode);
        Assert.Equal(caretBefore, session.Editor.DocumentCaret);
        Assert.True(session.Editor.HasDocumentSelection);
        Assert.Equal("Alpha", first.PlainText);
        Assert.Equal("Beta", second.PlainText);

        Assert.True(session.Editor.SetView(WriteDocumentView.Continuous));
        Assert.Equal(WriteDocumentView.Continuous, session.Editor.View);
        Assert.True(session.Editor.SetView(WriteDocumentView.Book));

        var path = Path.Combine(directory.Sub("docs"), "views.9to1w");
        var store = new WriteNativeDocumentPackageStore();
        Assert.True((await store.SaveAsync(session.Document, path)).IsSuccess);
        var opened = await store.OpenAsync(path);
        Assert.True(opened.IsSuccess, opened.Error?.Message);
        Assert.Equal(WriteDocumentView.Book, WriteDocumentViewMapping.GetView(opened.Value!));
        Assert.Equal(NotesLayoutMode.Paginated, opened.Value!.LayoutMode);
    }

    [Fact]
    public void View_mode_blocks_authored_edits_and_suggest_mode_records_proposals()
    {
        var document = NotesDocument.Create("Modes");
        var block = document.Sections[0].Pages[0].Blocks[0];
        block.PlainText = "Alpha beta";
        block.Runs = [new NotesTextRun { Text = "Alpha beta" }];
        var editor = new WriteDocumentEditor(document);

        editor.SetMode(WriteEditingMode.View);
        editor.SelectBlock(block.Id, 5);
        Assert.False(editor.InsertDocumentText("new "));
        editor.ReplaceSelectedText("Changed", 7);
        editor.ToggleCharacter(WriteCharacterFormat.Bold);
        Assert.Equal("Alpha beta", block.PlainText);
        Assert.False(block.Runs[0].Bold);
        Assert.False(editor.Undo());

        editor.SetMode(WriteEditingMode.Suggest);
        editor.SetDocumentCaret(block.Id, 6);
        Assert.True(editor.InsertDocumentText("brave "));
        Assert.Equal("Alpha beta", block.PlainText);
        var insertion = Assert.Single(editor.PendingSuggestions);
        Assert.Equal(WriteSuggestionKind.Insertion, insertion.Kind);
        Assert.Equal("", insertion.OriginalText);
        Assert.Equal("brave ", insertion.ProposedText);
        Assert.Equal(block.Id, insertion.BlockId);

        Assert.True(editor.AcceptSuggestion(insertion.Id));
        Assert.Equal("Alpha brave beta", block.PlainText);
        Assert.Empty(editor.PendingSuggestions);

        editor.SetDocumentCaret(block.Id, 6);
        Assert.True(editor.ProposeTextChange(block.Id, 6, 12, string.Empty));
        var deletion = Assert.Single(editor.PendingSuggestions);
        Assert.Equal(WriteSuggestionKind.Deletion, deletion.Kind);
        Assert.True(editor.DismissSuggestion(deletion.Id));
        Assert.Equal("Alpha brave beta", block.PlainText);
        Assert.Empty(editor.PendingSuggestions);

        // A proposal against text that has since changed must not overwrite it.
        Assert.True(editor.ProposeTextChange(block.Id, 0, 5, "Omega"));
        var stale = Assert.Single(editor.PendingSuggestions);
        editor.SetMode(WriteEditingMode.Edit);
        editor.ReplaceSelectedText("Zeta brave beta", 15);
        editor.SetMode(WriteEditingMode.Suggest);
        Assert.False(editor.AcceptSuggestion(stale.Id));
        Assert.Equal("Zeta brave beta", block.PlainText);
        Assert.Equal(stale.Id, Assert.Single(editor.PendingSuggestions).Id);
    }

    [Fact]
    public void Sections_keep_stable_identity_through_create_move_duplicate_delete_restore()
    {
        var document = NotesDocument.Create("Sections");
        var editor = new WriteDocumentEditor(document);
        var root = document.Sections[0];
        root.Pages[0].Blocks[0].PlainText = "Root words";
        root.Pages[0].Blocks[0].Runs = [new NotesTextRun { Text = "Root words" }];

        var child = editor.CreateSection("Chapter", WriteSectionPlacement.Inside, root.Id);
        Assert.NotNull(child);
        Assert.Equal(root.Id, child!.ParentId);
        Assert.Equal(child.Id, Assert.Single(editor.ChildSections(root.Id)).Id);
        Assert.False(editor.RenameAuthoredSection(child.Id, "  "));
        Assert.True(editor.RenameAuthoredSection(child.Id, "Chapter One"));
        Assert.Equal("Chapter One", child.Title);

        var sibling = editor.CreateSection("Appendix", WriteSectionPlacement.After, root.Id);
        Assert.NotNull(sibling);
        Assert.True(editor.MoveSection(child.Id, WriteSectionPlacement.Before, sibling!.Id));
        Assert.Null(child.ParentId);
        Assert.True(DocumentOrder(editor).IndexOf(child.Id) < DocumentOrder(editor).IndexOf(sibling.Id));
        Assert.False(editor.MoveSection(sibling.Id, WriteSectionPlacement.Inside, sibling.Id));
        var nested = editor.CreateSection("Nested", WriteSectionPlacement.Inside, child.Id);
        Assert.NotNull(nested);
        Assert.False(editor.MoveSection(child.Id, WriteSectionPlacement.Inside, nested!.Id));
        Assert.Equal(child.Id, nested.ParentId);
        Assert.Equal(root.Id, editor.ChildSections(null).First().Id);

        child.Pages[0].Blocks[0].PlainText = "Chapter body";
        child.Pages[0].Blocks[0].Runs = [new NotesTextRun { Text = "Chapter body" }];
        editor.SelectBlock(child.Pages[0].Blocks[0].Id);
        editor.AddComment("On the chapter only");
        var duplicate = editor.DuplicateSection(child.Id);
        Assert.NotNull(duplicate);
        Assert.NotEqual(child.Id, duplicate!.Id);
        Assert.NotEqual(child.Pages[0].Id, duplicate.Pages[0].Id);
        Assert.NotEqual(child.Pages[0].Blocks[0].Id, duplicate.Pages[0].Blocks[0].Id);
        Assert.Equal("Chapter body", duplicate.Pages[0].Blocks[0].PlainText);
        Assert.Single(document.Comments);
        Assert.Equal(child.Pages[0].Blocks[0].Id, document.Comments[0].BlockId);

        var preview = editor.PreviewSectionDeletion(duplicate.Id);
        Assert.NotNull(preview);
        Assert.True(preview!.IsPopulated);
        Assert.Equal(2, preview.WordCount);
        Assert.True(preview.CanDelete);
        Assert.True(editor.DeleteSection(duplicate.Id));
        Assert.DoesNotContain(document.Sections, section => section.Id == duplicate.Id);
        Assert.Contains(duplicate.Id, editor.RecoverableSectionIds);
        Assert.True(editor.RestoreDeletedSection(duplicate.Id));
        Assert.Contains(document.Sections, section => section.Id == duplicate.Id);
        Assert.Equal("Chapter body", document.Sections.Single(s => s.Id == duplicate.Id).Pages[0].Blocks[0].PlainText);

        // The final remaining section can never be deleted out from under the document.
        var only = new WriteDocumentEditor(NotesDocument.Create("Only"));
        Assert.False(only.DeleteSection(only.Document.Sections[0].Id));

        // Section edits are authored edits: View mode blocks them.
        editor.SetMode(WriteEditingMode.View);
        Assert.Null(editor.CreateSection("Nope"));
        Assert.False(editor.MoveSection(child.Id, WriteSectionPlacement.After, sibling.Id));
        Assert.False(editor.DeleteSection(child.Id));
    }

    [Fact]
    public async Task Journal_detects_tampering_and_preserves_the_file()
    {
        using var directory = new TemporaryDirectory();
        var drafts = directory.Sub("drafts");
        var journal = new FileWriteDraftJournal(drafts);
        var document = NotesDocument.Create("Tamper");
        await journal.WriteAsync(document);
        var path = Path.Combine(drafts, $"{document.Id:N}.draft.json");
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[^5] = (byte)(bytes[^5] ^ 0xFF);
        await File.WriteAllBytesAsync(path, bytes);

        await Assert.ThrowsAsync<InvalidDataException>(() => journal.LoadAsync(document.Id));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Validator_rejects_section_parent_cycles_and_dangling_parents()
    {
        var validator = new NotesDocumentValidator();
        var document = NotesDocument.Create("Nested");
        Assert.True(validator.Validate(document).IsValid);
        var root = document.Sections[0];
        var child = new NotesSection { Title = "Child", ParentId = root.Id };
        document.Sections.Add(child);
        Assert.True(validator.Validate(document).IsValid);

        root.ParentId = child.Id;
        Assert.False(validator.Validate(document).IsValid);

        root.ParentId = Guid.NewGuid();
        Assert.False(validator.Validate(document).IsValid);
    }

    [Fact]
    public async Task Reading_anchor_is_captured_on_save_and_restored_on_reopen()
    {
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.Sub("docs"));
        var store = new WriteNativeDocumentPackageStore();
        var session = WriteDocumentSession.CreateDraft(store, null);
        var page = session.Document.Sections[0].Pages[0];
        var first = page.Blocks[0];
        first.PlainText = "Alpha";
        first.Runs = [new NotesTextRun { Text = "Alpha" }];
        var second = NotesBlock.CreateParagraph();
        second.PlainText = "Beta";
        second.Runs = [new NotesTextRun { Text = "Beta" }];
        page.Blocks.Add(second);
        first.Order = 0;
        second.Order = 1;
        Assert.True(session.Editor.SetView(WriteDocumentView.Book));
        session.Editor.SetDocumentCaret(first.Id, 2);
        session.Editor.SetDocumentCaret(second.Id, 3, extendSelection: true);
        var caret = session.Editor.DocumentCaret;

        var path = Path.Combine(directory.Sub("docs"), "anchor.9to1w");
        Assert.Equal(WriteSaveOutcome.Saved, (await session.SaveAsync(path)).Outcome);

        var opened = await store.OpenAsync(path);
        Assert.True(opened.IsSuccess, opened.Error?.Message);
        var reopened = WriteDocumentSession.Attach(opened.Value!, path, store, null);
        Assert.Equal(WriteDocumentView.Book, reopened.Editor.View);
        Assert.True(reopened.RestoreReadingAnchor());
        Assert.Equal(caret, reopened.Editor.DocumentCaret);
        Assert.True(reopened.Editor.HasDocumentSelection);
        Assert.Equal("pha\nBet", reopened.Editor.SelectedDocumentText);

        var orphan = WriteDocumentSession.Attach(NotesDocument.Create("No anchor"), path, store, null);
        Assert.False(orphan.RestoreReadingAnchor());
    }

    private static List<Guid> DocumentOrder(WriteDocumentEditor editor) =>
        editor.AuthoredSections.Select(section => section.Id).ToList();

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"write-runtime-tests-{Guid.NewGuid():N}");
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public string Sub(string name)
        {
            var path = System.IO.Path.Combine(Path, name);
            Directory.CreateDirectory(path);
            return path;
        }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
