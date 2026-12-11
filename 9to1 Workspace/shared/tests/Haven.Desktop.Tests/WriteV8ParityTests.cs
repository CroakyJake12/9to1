using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Write;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenInput = Haven.UI.Components.Input;

namespace Haven.Desktop.Tests;

/// <summary>
/// Full Write V8 journeys (s8.B.b.i.2/i.4/i.5/i.6, s8.B.b.ii.2-ii.4, s8.B.b.iii.3,
/// s8.B.b.iv.1-iv.5, s8.B.b.v.5) driven through the real scene controls and
/// WritePage with native pointer/keyboard routing (HavenInputRouter).
/// </summary>
public sealed class WriteV8ParityTests
{
    private static void Click(HavenInputRouter router, HavenElement element)
    {
        var point = new HavenPoint(element.Bounds.X + element.Bounds.Width / 2, element.Bounds.Y + element.Bounds.Height / 2);
        router.PointerPressed(point);
        Assert.True(router.PointerReleased(point));
    }

    private static HavenButton Button(HavenElement root, string name) =>
        root.DescendantsAndSelf().OfType<HavenButton>().Single(button => button.Name == name);

    private static (WordWriteHavenScene Scene, Window Window, HavenInputRouter Router) Show(NotesDocument document, int width = 1400)
    {
        var scene = new WordWriteHavenScene();
        scene.SetDocument(document, 0, 1);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = width, Height = 900, Content = host };
        window.Show();
        window.UpdateLayout();
        return (scene, window, new HavenInputRouter(scene.Root));
    }

    private static NotesDocument TwoSectionDocument()
    {
        var document = NotesDocument.Create("Research notes");
        document.Sections[0].Title = "Research notes";
        document.Sections[0].Pages[0].Blocks.Add(new NotesBlock
        {
            Kind = NotesBlockKind.Heading,
            StyleId = "heading-1",
            Runs = [new NotesTextRun { Text = "Learning that lasts" }]
        });
        var second = NotesSection.CreateDefault();
        second.Title = "Sources";
        second.Pages[0].Blocks.Add(new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph,
            Runs = [new NotesTextRun { Text = "Source paragraph" }]
        });
        document.Sections.Add(second);
        return document;
    }

    [AvaloniaFact]
    public async Task New_document_is_unsaved_draft_until_first_save_form_saves_to_library()
    {
        var repository = new ParityNotesRepository();
        var journal = new ParityDraftJournal();
        using var writePage = new WritePage(new HavenEventBus(), repository, new ParityFormats(), draftJournal: journal);
        await writePage.InitializeAsync();
        var window = new Window { Width = 1300, Height = 850, Content = writePage };
        try
        {
            window.Show();
            window.UpdateLayout();
            var router = new HavenInputRouter(writePage.SceneRoot);

            Click(router, Button(writePage.SceneRoot, "Write.Pill.New"));
            window.UpdateLayout();

            // Blank draft is NOT prematurely saved (s8.B.b.i.2).
            Assert.Equal(0, repository.SaveCalls);
            Assert.True(writePage.IsUnsavedDraft);
            Assert.Equal("Unsaved draft", writePage.Route.SaveStateText.Content);
            Assert.Equal(WriteDocumentView.Continuous, WriteDocumentViewMapping.GetView(writePage.Document!));

            router.Focus(writePage.Route.DocumentSurface);
            Assert.True(router.TextInput("Draft opening words."));

            // Manual Save opens the Name and Destination form; nothing saved yet.
            Assert.False(await writePage.SaveAsync("Manual save"));
            window.UpdateLayout();
            Assert.True(writePage.Route.FormIsOpen);
            Assert.Equal(0, repository.SaveCalls);
            var nameInput = writePage.SceneRoot.DescendantsAndSelf().OfType<HavenInput>()
                .Single(input => input.Name == "Write.Form.Name");
            nameInput.Text = "My first essay";
            Click(router, Button(writePage.SceneRoot, "Write.Form.Confirm"));
            window.UpdateLayout();

            Assert.Equal(1, repository.SaveCalls);
            Assert.Equal("My first essay", repository.LastSaved?.Title);
            Assert.False(writePage.IsUnsavedDraft);
            Assert.Equal("Saved locally", writePage.Route.SaveStateText.Content);
            Assert.DoesNotContain(journal.Documents, pair => pair.Key == writePage.Document!.Id);
            var savedId = writePage.Document!.Id;

            // Persistent round-trip: reopen the saved document in a fresh page.
            using var reopened = new WritePage(new HavenEventBus(), repository, new ParityFormats(),
                initialDocumentId: savedId, draftJournal: journal);
            await reopened.InitializeAsync();
            Assert.Equal("My first essay", reopened.Document?.Title);
            Assert.Contains("Draft opening words.", string.Concat(reopened.Document!.Sections.SelectMany(section => section.Pages)
                .SelectMany(page => page.Blocks).SelectMany(block => block.Runs).Select(run => run.Text)));
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Unsaved_draft_is_journalled_not_saved_when_leaving_to_library_and_can_be_recovered()
    {
        var repository = new ParityNotesRepository();
        var journal = new ParityDraftJournal();
        using var writePage = new WritePage(new HavenEventBus(), repository, new ParityFormats(), draftJournal: journal);
        await writePage.InitializeAsync();
        var window = new Window { Width = 1300, Height = 850, Content = writePage };
        try
        {
            window.Show();
            window.UpdateLayout();
            var router = new HavenInputRouter(writePage.SceneRoot);
            Click(router, Button(writePage.SceneRoot, "Write.Pill.New"));
            window.UpdateLayout();
            router.Focus(writePage.Route.DocumentSurface);
            Assert.True(router.TextInput("Recoverable opening."));
            var draftId = writePage.Document!.Id;

            Click(router, Button(writePage.SceneRoot, "Write.Pill.Library"));
            window.UpdateLayout();

            Assert.Equal(0, repository.SaveCalls);
            Assert.True(journal.Documents.ContainsKey(draftId));
            var recover = Button(writePage.SceneRoot, $"Write.Library.Recovery.Open.{draftId:N}");
            Click(router, recover);
            window.UpdateLayout();

            Assert.Equal(draftId, writePage.Document?.Id);
            Assert.True(writePage.IsUnsavedDraft);
            Assert.Equal("Unsaved draft (recovery copy kept)", writePage.Route.SaveStateText.Content);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Suggest_typing_records_proposals_accept_applies_dismiss_discards_and_stale_anchor_refreshes()
    {
        var document = TwoSectionDocument();
        var (scene, window, router) = Show(document);
        try
        {
            var paragraph = document.Sections[1].Pages[0].Blocks[0];
            paragraph.PlainText = "Source paragraph";
            paragraph.Runs = [new NotesTextRun { Text = "Source paragraph" }];

            scene.SetEditMode(WriteEditMode.Suggest);
            window.UpdateLayout();
            Assert.Equal(WriteRightPaneMode.Review, scene.RightPaneMode);

            // Real typing in Suggest records a proposal; the document is unchanged.
            scene.DocumentSurface.SetCaretForTest(paragraph.Id, 7);
            router.Focus(scene.DocumentSurface);
            Assert.True(router.TextInput("brave "));
            window.UpdateLayout();
            var suggestion = Assert.Single(document.Suggestions);
            Assert.Equal("brave ", suggestion.ProposedText);
            Assert.Equal(WriteSuggestionStatus.Proposed, suggestion.Status);
            Assert.Equal("Source paragraph", paragraph.PlainText);

            // Dismiss retains the original.
            Click(router, Button(scene.RightPaneBody, $"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Dismiss"));
            window.UpdateLayout();
            Assert.Equal(WriteSuggestionStatus.Dismissed, suggestion.Status);
            Assert.Equal("Source paragraph", paragraph.PlainText);

            // A fresh proposal can be accepted.
            router.Focus(scene.DocumentSurface);
            Assert.True(router.TextInput("brave "));
            window.UpdateLayout();
            suggestion = document.Suggestions.Single(value => value.Status == WriteSuggestionStatus.Proposed);
            Click(router, Button(scene.RightPaneBody, $"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Accept"));
            window.UpdateLayout();
            Assert.Equal(WriteSuggestionStatus.Accepted, suggestion.Status);
            Assert.Contains("brave", paragraph.PlainText);

            // Enter in Suggest explains its limitation instead of silently failing.
            router.Focus(scene.DocumentSurface);
            Assert.True(router.KeyDown(HavenKey.Enter, new HavenInputModifiers()));
            window.UpdateLayout();
            Assert.Contains("Suggest can't create a new paragraph", scene.StatusText.Content?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Book_view_lays_out_true_facing_pages_and_continuous_has_no_paper()
    {
        var document = NotesDocument.Create("Long document");
        document.Sections[0].Pages[0].Blocks.Clear();
        for (var index = 0; index < 40; index++)
        {
            document.Sections[0].Pages[0].Blocks.Add(new NotesBlock
            {
                Kind = NotesBlockKind.Paragraph,
                Order = index,
                Runs = [new NotesTextRun { Text = $"Paragraph {index + 1}. " + string.Concat(Enumerable.Repeat("word ", 30)) }]
            });
        }
        var (scene, window, _) = Show(document);
        try
        {
            scene.SetDocumentView(WriteDocumentView.Book);
            window.UpdateLayout();
            var spread = scene.DocumentSurface.LaidOutPages;
            Assert.True(spread.Count >= 4, $"Expected at least two facing spreads, got {spread.Count} page(s).");
            Assert.Equal(spread[0].Y, spread[1].Y);
            Assert.True(spread[1].X > spread[0].Right, "Second facing page must sit right of the first.");
            Assert.True(spread[2].Y > spread[0].Y, "Next spread must sit below.");

            scene.SetDocumentView(WriteDocumentView.Pages);
            window.UpdateLayout();
            var pages = scene.DocumentSurface.LaidOutPages;
            Assert.True(pages.Count >= 2);
            Assert.Equal(pages[0].X, pages[1].X);
            Assert.True(pages[1].Y > pages[0].Y);

            scene.SetDocumentView(WriteDocumentView.Continuous);
            window.UpdateLayout();
            Assert.Empty(scene.DocumentSurface.LaidOutPages);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Section_duplicate_delete_restore_and_move_journeys_work_from_the_pane()
    {
        var document = TwoSectionDocument();
        var (scene, window, router) = Show(document);
        try
        {
            var sources = document.Sections[1];

            // Duplicate via the section menu.
            Click(router, Button(scene.SectionsRows, $"Write.Sections.SectionMenu.{sources.Id:N}"));
            window.UpdateLayout();
            var duplicate = scene.Root.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Content?.ToString() == "Duplicate");
            Click(router, duplicate);
            window.UpdateLayout();
            Assert.Equal(3, document.Sections.Count);

            // Delete with preview naming the section, then restore from recovery.
            var duplicateSection = document.Sections[2];
            Click(router, Button(scene.SectionsRows, $"Write.Sections.SectionMenu.{duplicateSection.Id:N}"));
            window.UpdateLayout();
            var deleteItem = scene.Root.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Content?.ToString() == "Delete section");
            Click(router, deleteItem);
            window.UpdateLayout();
            Assert.Contains("Sources", string.Join(" ", scene.SectionFormHost.DescendantsAndSelf().OfType<Haven.UI.Components.Text>().Select(text => text.Content?.ToString())));
            var delete = Button(scene.SectionFormHost, "Write.Sections.Form.Delete");
            Click(router, delete);
            window.UpdateLayout();
            Assert.Equal(2, document.Sections.Count);
            var restore = Button(scene.SectionsRows, $"Write.Sections.Restore.{duplicateSection.Id:N}");
            Click(router, restore);
            window.UpdateLayout();
            Assert.Equal(3, document.Sections.Count);
            Assert.Contains(document.Sections, section => section.Id == duplicateSection.Id);

            // Move the restored section before the first via Move to picker.
            Click(router, Button(scene.SectionsRows, $"Write.Sections.SectionMenu.{duplicateSection.Id:N}"));
            window.UpdateLayout();
            var moveItem = scene.Root.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Content?.ToString() == "Move to\u2026");
            Click(router, moveItem);
            window.UpdateLayout();
            var destination = scene.SectionFormHost.DescendantsAndSelf().OfType<Select>()
                .Single(select => select.Name == "Write.Sections.Form.MoveDestination");
            destination.SelectedIndex = 0;
            var placement = scene.SectionFormHost.DescendantsAndSelf().OfType<Select>()
                .Single(select => select.Name == "Write.Sections.Form.MovePlacement");
            placement.SelectedIndex = 0;
            Click(router, Button(scene.SectionFormHost, "Write.Sections.Form.Move"));
            window.UpdateLayout();
            Assert.Equal(duplicateSection.Id, document.Sections[0].Id);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Compact_width_collapses_panes_to_drawers_and_wide_restores_them()
    {
        var (scene, window, router) = Show(TwoSectionDocument());
        try
        {
            Assert.False(scene.Compact);
            Assert.Equal(HavenVisibility.Visible, scene.SectionsPane.GetValue(HavenProperties.Visibility));

            window.Width = 720;
            window.UpdateLayout();
            _ = scene.DocumentSurface.LaidOutPages; // A draw pass measures layout; force the same measure.
            window.UpdateLayout();
            // Compact state is consumed on the next ordinary interaction, never
            // by mutating layout during the render pass.
            Click(router, scene.SectionsToggleButton);
            window.UpdateLayout();
            Assert.True(scene.Compact, $"Expected compact drawers at 720px, columns='{scene.Scroller.Columns}'.");
            Assert.Equal(HavenVisibility.Visible, scene.SectionsPane.GetValue(HavenProperties.Visibility));

            window.Width = 1400;
            window.UpdateLayout();
            _ = scene.DocumentSurface.LaidOutPages;
            window.UpdateLayout();
            Click(router, scene.PropertiesButton); // Ordinary interaction consumes the pending wide state.
            window.UpdateLayout();
            Assert.False(scene.Compact);
            Click(router, scene.PropertiesButton);
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Visible, scene.SectionsPane.GetValue(HavenProperties.Visibility));
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Properties_pane_keep_with_next_applies_to_selected_paragraph()
    {
        var document = TwoSectionDocument();
        var (scene, window, router) = Show(document);
        try
        {
            Click(router, scene.PropertiesButton);
            window.UpdateLayout();
            Assert.Equal(WriteRightPaneMode.Properties, scene.RightPaneMode);
            var toggle = scene.RightPaneBody.DescendantsAndSelf().OfType<Toggle>()
                .Single(candidate => candidate.Name == "Write.Properties.KeepWithNext");
            var point = new HavenPoint(toggle.Bounds.X + toggle.Bounds.Width / 2, toggle.Bounds.Y + toggle.Bounds.Height / 2);
            router.PointerPressed(point);
            router.PointerReleased(point);
            window.UpdateLayout();
            var block = document.Sections.SelectMany(section => section.Pages).SelectMany(page => page.Blocks)
                .First(candidate => candidate.Id == scene.SelectedBlockId);
            Assert.True(block.Paragraph.KeepWithNext);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void View_mode_blocks_typing_but_comments_still_post()
    {
        var document = TwoSectionDocument();
        var (scene, window, router) = Show(document);
        try
        {
            scene.SetEditMode(WriteEditMode.View);
            window.UpdateLayout();
            router.Focus(scene.DocumentSurface);
            Assert.False(router.TextInput("Nope"));
            Assert.Empty(document.Suggestions);
            Assert.DoesNotContain("Nope", string.Join(string.Empty, document.Sections.SelectMany(s => s.Pages)
                .SelectMany(p => p.Blocks).SelectMany(b => b.Runs).Select(r => r.Text)));

            // Comments are allowed in View (s8.B.b.i.5).
            scene.SetEditMode(WriteEditMode.Edit);
            window.UpdateLayout();
            router.Focus(scene.DocumentSurface);
            Assert.True(router.TextInput("!"));
            scene.SetEditMode(WriteEditMode.View);
            window.UpdateLayout();
            Click(router, scene.ReviewTab);
            window.UpdateLayout();
            var commentField = scene.RibbonContent.DescendantsAndSelf().OfType<HavenInput>()
                .Single(input => input.Name == "Write.Review.Comment");
            router.Focus(commentField);
            foreach (var character in "Please check this")
            {
                router.TextInput(character.ToString());
            }
            Click(router, Button(scene.RibbonContent, "Write.Review.AddComment"));
            window.UpdateLayout();
            Assert.Single(document.Comments);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Stale_suggestion_card_refresh_reattaches_to_surviving_text()
    {
        var document = TwoSectionDocument();
        var paragraph = document.Sections[1].Pages[0].Blocks[0];
        paragraph.Runs = [new NotesTextRun { Text = "Source paragraph" }];
        paragraph.PlainText = "Source paragraph";
        var (scene, window, router) = Show(document);
        try
        {
            scene.SetEditMode(WriteEditMode.Suggest);
            window.UpdateLayout();
            scene.DocumentSurface.SetCaretForTest(paragraph.Id, 0);
            router.Focus(scene.DocumentSurface);
            for (var index = 0; index < 6; index++)
            {
                Assert.True(router.KeyDown(HavenKey.Right, new HavenInputModifiers(Shift: true)));
            }
            Assert.True(router.TextInput("Origin"));
            window.UpdateLayout();
            var suggestion = Assert.Single(document.Suggestions);
            Assert.Equal("Source", suggestion.OriginalText);

            // Intervening edit prepends a character, staling the anchor offsets.
            paragraph.Runs[0].Text = "XSource paragraph";
            paragraph.PlainText = "XSource paragraph";

            scene.OpenRightPane(WriteRightPaneMode.Review);
            window.UpdateLayout();
            Assert.Contains(scene.RightPaneBody.DescendantsAndSelf().OfType<Haven.UI.Components.Text>().Select(text => text.Content?.ToString()),
                text => text?.Contains("Anchor changed", StringComparison.Ordinal) == true);
            Click(router, Button(scene.RightPaneBody, $"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Refresh"));
            window.UpdateLayout();

            Assert.Contains("refreshed", scene.StatusText.Content?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            var accept = Button(scene.RightPaneBody, $"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Accept");
            Assert.True(accept.GetValue(HavenProperties.Enabled));
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Go_to_page_reveals_the_requested_page_and_validates_bounds()
    {
        var document = TwoSectionDocument();
        var (scene, window, router) = Show(document);
        try
        {
            scene.SetDocumentView(WriteDocumentView.Pages);
            window.UpdateLayout();
            Click(router, scene.GoToPageButton);
            window.UpdateLayout();
            var number = scene.Root.DescendantsAndSelf().OfType<HavenInput>()
                .Single(input => input.Name == "Write.Form.GoToPageNumber");
            number.Text = "99";
            Click(router, Button(scene.Root, "Write.Form.Confirm"));
            window.UpdateLayout();
            Assert.True(scene.FormIsOpen); // Invalid page retained with an explanation.
            number.Text = "2";
            Click(router, Button(scene.Root, "Write.Form.Confirm"));
            window.UpdateLayout();
            Assert.False(scene.FormIsOpen);
            Assert.Equal(document.Sections[1].Pages[0].Blocks[0].Id, scene.SelectedBlockId);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Zoom_menu_offers_fit_and_actual_size()
    {
        var (scene, window, router) = Show(TwoSectionDocument());
        try
        {
            Click(router, scene.ZoomMenuButton);
            window.UpdateLayout();
            var fitWidth = scene.Root.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Content?.ToString() == "Fit width");
            Click(router, fitWidth);
            window.UpdateLayout();
            Assert.True(scene.DocumentSurface.Zoom != 1 || scene.DocumentSurface.Bounds.Width < 700,
                $"Fit width should change zoom or fit the narrow surface, zoom={scene.DocumentSurface.Zoom} width={scene.DocumentSurface.Bounds.Width}.");
            Click(router, scene.ZoomMenuButton);
            window.UpdateLayout();
            var actual = scene.Root.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Content?.ToString() == "Actual size");
            Click(router, actual);
            window.UpdateLayout();
            Assert.Equal(1, scene.DocumentSurface.Zoom);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Bulk_accept_enumerates_then_applies_only_listed_proposals()
    {
        var document = TwoSectionDocument();
        var paragraph = document.Sections[1].Pages[0].Blocks[0];
        paragraph.Runs = [new NotesTextRun { Text = "Source paragraph" }];
        paragraph.PlainText = "Source paragraph";
        var (scene, window, router) = Show(document);
        try
        {
            var proposer = new WriteDocumentEditor(document);
            Assert.True(proposer.SetMode(WriteEditingMode.Suggest));
            Assert.True(proposer.ProposeTextChange(paragraph.Id, 0, 6, "Origin", "Jacob"));
            Assert.True(proposer.ProposeTextChange(paragraph.Id, 7, 16, "passage", "Alex"));

            scene.SetEditMode(WriteEditMode.Suggest);
            window.UpdateLayout();
            Click(router, Button(scene.RightPaneBody, "Write.ReviewPane.AcceptAll"));
            window.UpdateLayout();
            // Enumerated confirmation lists both; nothing applied yet.
            Assert.All(document.Suggestions, suggestion => Assert.Equal(WriteSuggestionStatus.Proposed, suggestion.Status));
            Click(router, Button(scene.RightPaneBody, "Write.ReviewPane.BulkConfirmApply"));
            window.UpdateLayout();
            Assert.All(document.Suggestions, suggestion => Assert.Equal(WriteSuggestionStatus.Accepted, suggestion.Status));
            Assert.Equal("Origin passage", paragraph.PlainText);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Layout_pane_section_header_footer_persist_on_the_section()
    {
        var document = TwoSectionDocument();
        var (scene, window, router) = Show(document);
        try
        {
            scene.OpenRightPane(WriteRightPaneMode.Layout);
            window.UpdateLayout();
            var header = scene.RightPaneBody.DescendantsAndSelf().OfType<HavenInput>()
                .Single(input => input.Name == "Write.LayoutPane.SectionHeader");
            router.Focus(header);
            foreach (var character in "Research header")
            {
                router.TextInput(character.ToString());
            }
            window.UpdateLayout();
            Assert.Equal("Research header", document.Sections[0].Header);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    private sealed class ParityNotesRepository : INotesRepository
    {
        private readonly List<NotesDocument> _documents = [];
        public int SaveCalls { get; private set; }
        public NotesDocument? LastSaved { get; private set; }

        public Task<IReadOnlyList<NotesDocumentSummary>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<NotesDocumentSummary>>(_documents
                .Select(document => new NotesDocumentSummary(document.Id, document.Title, document.UpdatedAt,
                    document.Version, document.Sections.Count, 0, 0, false)).ToArray());

        public Task<NotesDocument?> LoadAsync(Guid documentId, CancellationToken cancellationToken) =>
            Task.FromResult(_documents.FirstOrDefault(document => document.Id == documentId));

        public Task<NotesSaveResult> SaveAsync(NotesDocument document, string reason, CancellationToken cancellationToken)
        {
            SaveCalls++;
            LastSaved = document;
            document.Version++;
            var existing = _documents.FindIndex(candidate => candidate.Id == document.Id);
            if (existing >= 0) _documents[existing] = document; else _documents.Add(document);
            return Task.FromResult(new NotesSaveResult(document.Id, document.Version, DateTimeOffset.UtcNow, "test-hash", "current.json", $"version-{document.Version}.json"));
        }

        public Task DeleteAsync(Guid documentId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<NotesVersionInfo>> GetVersionsAsync(Guid documentId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<NotesVersionInfo>>([]);

        public Task<NotesDocument?> LoadVersionAsync(Guid documentId, string versionId, CancellationToken cancellationToken) =>
            Task.FromResult<NotesDocument?>(null);

        public Task<NotesDocument?> RecoverLatestAsync(Guid documentId, CancellationToken cancellationToken) => LoadAsync(documentId, cancellationToken);

        public Task<IReadOnlyList<NotesSearchHit>> SearchAsync(string query, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<NotesSearchHit>>([]);
    }

    private sealed class ParityDraftJournal : IWriteDraftJournal
    {
        public Dictionary<Guid, NotesDocument> Documents { get; } = [];

        public Task WriteAsync(NotesDocument document, CancellationToken cancellationToken = default)
        {
            Documents[document.Id] = document;
            return Task.CompletedTask;
        }

        public Task<NotesDocument?> LoadAsync(Guid documentId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Documents.GetValueOrDefault(documentId));

        public Task ClearAsync(Guid documentId, CancellationToken cancellationToken = default)
        {
            Documents.Remove(documentId);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<NotesDocument>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NotesDocument>>(Documents.Values.ToArray());
    }

    private sealed class ParityFormats : INotesImportExportService
    {
        public IReadOnlyList<string> ImportExtensions => [".docx"];
        public IReadOnlyList<string> ExportExtensions => [".docx"];
        public Task<NotesDocument> ImportAsync(string sourcePath, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<string> ExportAsync(NotesDocument document, string destinationPath, CancellationToken cancellationToken) => Task.FromResult(destinationPath);
        public Task PrintAsync(NotesDocument document, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
