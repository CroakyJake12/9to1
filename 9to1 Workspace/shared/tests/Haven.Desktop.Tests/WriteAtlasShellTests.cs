using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Write;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Tests;

/// <summary>
/// V8 Atlas shell (s8.B.b.i.3–i.6, s8.B.b.ii.1–ii.6): Edit/Suggest/View segment gating,
/// Sections pane rows and footer counts, status-row page position, and the Views menu.
/// </summary>
public sealed class WriteAtlasShellTests
{
    private static NotesDocument TwoSectionDocument()
    {
        var document = NotesDocument.Create("Research notes");
        var firstSection = document.Sections[0];
        firstSection.Title = "Research notes";
        firstSection.Pages[0].Blocks.Add(new NotesBlock
        {
            Kind = NotesBlockKind.Heading,
            StyleId = "heading-1",
            Runs = [new NotesTextRun { Text = "Learning that lasts" }]
        });
        var secondSection = NotesSection.CreateDefault();
        secondSection.Title = "Sources";
        secondSection.Pages[0].Blocks.Add(new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph,
            Runs = [new NotesTextRun { Text = "Source paragraph" }]
        });
        document.Sections.Add(secondSection);
        return document;
    }

    private static void Click(HavenInputRouter router, HavenElement element)
    {
        var point = new HavenPoint(element.Bounds.X + element.Bounds.Width / 2, element.Bounds.Y + element.Bounds.Height / 2);
        router.PointerPressed(point);
        Assert.True(router.PointerReleased(point));
    }

    private static (WordWriteHavenScene Scene, Window Window, HavenInputRouter Router) Show(NotesDocument document)
    {
        var scene = new WordWriteHavenScene();
        scene.SetDocument(document, 0, 1);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        window.UpdateLayout();
        return (scene, window, new HavenInputRouter(scene.Root));
    }

    [AvaloniaFact]
    public void Library_recent_card_stretches_so_row_body_clicks_open_the_document()
    {
        var scene = new WordWriteHavenScene();
        var summary = new NotesDocumentSummary(Guid.NewGuid(), "Recent probe", DateTimeOffset.UtcNow, 3, 1, 4, 26, false);
        scene.SetLibrary([summary]);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            var card = scene.Root.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Name?.StartsWith("Write.Library.Card.", StringComparison.Ordinal) == true);
            Assert.True(card.Bounds.Width > 400,
                $"Recent card is only {card.Bounds.Width}px wide; clicks on the row body miss the open button.");
            Guid? openedId = null;
            scene.DocumentOpenRequested += id => openedId = id;
            var router = new HavenInputRouter(scene.Root);
            var bodyPoint = new HavenPoint(card.Bounds.Right - 24, card.Bounds.Y + card.Bounds.Height / 2);
            router.PointerPressed(bodyPoint);
            Assert.True(router.PointerReleased(bodyPoint));
            Assert.Equal(summary.Id, openedId);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Sections_pane_lists_sections_and_derived_headings_with_real_counts()
    {
        var (scene, window, router) = Show(TwoSectionDocument());
        try
        {
            Assert.Equal(HavenVisibility.Visible, scene.SectionsPane.GetValue(HavenProperties.Visibility));
            var sectionButtons = scene.SectionsRows.DescendantsAndSelf().OfType<HavenButton>()
                .Where(button => button.Name?.StartsWith("Write.Sections.Section.", StringComparison.Ordinal) == true)
                .ToArray();
            Assert.Equal(2, sectionButtons.Length);
            Assert.Contains(sectionButtons, button => button.Content?.ToString() == "Research notes");
            Assert.Contains(sectionButtons, button => button.Content?.ToString() == "Sources");
            var headingButton = scene.SectionsRows.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Name?.StartsWith("Write.Sections.Heading.", StringComparison.Ordinal) == true);
            Assert.Equal("H1 Learning that lasts", headingButton.Content?.ToString());
            Assert.StartsWith("2 sections · ", scene.SectionsFooterCounts.Content, StringComparison.Ordinal);
            Assert.Equal("Continuous · Research notes", scene.PagePositionText.Content);

            // Selecting the derived heading selects its real block in the shared editor.
            Click(router, headingButton);
            window.UpdateLayout();
            Assert.Equal(headingButton.Name, $"Write.Sections.Heading.{scene.SelectedBlockId:N}");
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void View_mode_gates_editing_controls_and_Edit_restores_them()
    {
        var (scene, window, _) = Show(TwoSectionDocument());
        try
        {
            Assert.True(scene.SaveButton.GetValue(HavenProperties.Enabled));

            scene.SetEditMode(WriteEditMode.View);

            Assert.False(scene.SaveButton.GetValue(HavenProperties.Enabled));
            Assert.False(scene.UndoButton.GetValue(HavenProperties.Enabled));
            Assert.False(scene.TitleInput.GetValue(HavenProperties.Enabled));
            // Editing controls present in the current tab must be disabled while View is active.
            Assert.All(
                scene.RibbonContent.DescendantsAndSelf().OfType<HavenButton>()
                    .Where(button => button.Name?.StartsWith("Write.Home.", StringComparison.Ordinal) == true),
                button => Assert.False(button.GetValue(HavenProperties.Enabled), button.Name));

            scene.SetEditMode(WriteEditMode.Edit);

            Assert.True(scene.SaveButton.GetValue(HavenProperties.Enabled));
            Assert.True(scene.TitleInput.GetValue(HavenProperties.Enabled));
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Suggest_mode_opens_Review_and_status_reports_its_whole_document_page_position()
    {
        var document = TwoSectionDocument();
        document.LayoutMode = NotesLayoutMode.Paginated;
        var (scene, window, _) = Show(document);
        try
        {
            Assert.Equal("Page 1 of 2", scene.PagePositionText.Content);

            scene.SetEditMode(WriteEditMode.Suggest);

            Assert.Equal(WriteEditMode.Suggest, scene.EditMode);
            Assert.Contains("Suggest mode", scene.StatusText.Content, StringComparison.Ordinal);
            // Suggest reveals the right Review pane (s8.B.b.iv.1) with the AI
            // proposal workflow available and enabled there.
            Assert.Equal(WriteRightPaneMode.Review, scene.RightPaneMode);
            var aiPropose = scene.RightPaneBody.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Name == "Write.Review.AiPropose");
            Assert.True(aiPropose.GetValue(HavenProperties.Enabled));
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Print_pane_destination_copy_matches_linux_print_behaviour()
    {
        var (scene, window, _) = Show(TwoSectionDocument());
        try
        {
            scene.OpenRightPane(WriteRightPaneMode.Print);
            window.UpdateLayout();
            var destination = scene.RightPaneBody.DescendantsAndSelf().OfType<Haven.UI.Components.Text>()
                .Select(text => text.Content?.ToString() ?? string.Empty)
                .Single(content => content.Contains("Destination:", StringComparison.Ordinal));
            // Linux printing works via the system print host (verified
            // natively); the pane must not claim it requires Windows.
            Assert.DoesNotContain("requires Windows", destination, StringComparison.Ordinal);
            Assert.Contains("system print host", destination, StringComparison.Ordinal);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Views_menu_switches_layout_mode_and_toggles_the_sections_pane()
    {
        var (scene, window, router) = Show(TwoSectionDocument());
        try
        {
            scene.OpenViewsMenu();
            window.UpdateLayout();

            var popup = Assert.IsType<PopupMenu>(scene.Root.Children.Single(child => child.Name == "Write.Views.Menu"));
            var pagesItem = popup.Card.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Content?.ToString() == "Pages");
            Click(router, pagesItem);
            window.UpdateLayout();

            Assert.Equal(NotesLayoutMode.Paginated, scene.Document?.LayoutMode);
            Assert.Equal("Page 1 of 2", scene.PagePositionText.Content);

            scene.OpenViewsMenu();
            window.UpdateLayout();
            var sectionsItem = scene.Root.Children.OfType<PopupMenu>()
                .Single(menu => menu.Name == "Write.Views.Menu")
                .Card.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Content?.ToString() == "✓ Sections pane");
            Click(router, sectionsItem);
            window.UpdateLayout();

            Assert.False(scene.SectionsVisible);
            Assert.Equal(HavenVisibility.Collapsed, scene.SectionsPane.GetValue(HavenProperties.Visibility));
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Atlas_shell_fits_the_window_at_desktop_width()
    {
        var (scene, window, _) = Show(TwoSectionDocument());
        try
        {
            scene.SetSaveState("Saved locally");
            window.UpdateLayout();

            Assert.True(
                Math.Abs(scene.SectionsPane.Bounds.Width - 240) < 1,
                $"Sections pane width={scene.SectionsPane.Bounds.Width} x={scene.SectionsPane.Bounds.X} " +
                $"columns='{scene.Scroller.Columns}' docScrollerX={scene.DocumentScroller.Bounds.X} " +
                $"docScrollerWidth={scene.DocumentScroller.Bounds.Width} surfaceX={scene.DocumentSurface.Bounds.X} " +
                $"surfaceWidth={scene.DocumentSurface.Bounds.Width}");
            Assert.True(scene.DocumentSurface.Bounds.Width > 700);
            Assert.True(scene.DocumentSurface.Bounds.Right <= scene.Root.Bounds.Right + .01);
            Assert.True(scene.ModeViewButton.Bounds.Right <= scene.Header.Bounds.Right + .01);
            Assert.True(scene.ViewsButton.Bounds.Right <= scene.Ribbon.Bounds.Right + .01);
            Assert.True(scene.PagePositionText.Bounds.Right <= scene.StatusBar.Bounds.Right + .01);
            Assert.True(scene.ReviewButton.Bounds.Right <= scene.StatusBar.Bounds.Right + .01);

        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Header_save_state_reflects_host_reported_saving_outcome()
    {
        var (scene, window, _) = Show(TwoSectionDocument());
        try
        {
            Assert.Equal(HavenVisibility.Collapsed, scene.SaveStateText.GetValue(HavenProperties.Visibility));

            scene.SetSaveState("Unsaved changes");
            Assert.Equal("Unsaved changes", scene.SaveStateText.Content);
            Assert.Equal(HavenVisibility.Visible, scene.SaveStateText.GetValue(HavenProperties.Visibility));

            scene.SetSaveState("Saved locally");
            Assert.Equal("Saved locally", scene.SaveStateText.Content);

            scene.SetSaveState(null);
            Assert.Equal(HavenVisibility.Collapsed, scene.SaveStateText.GetValue(HavenProperties.Visibility));
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void New_section_form_creates_named_section_in_edit_mode_and_refuses_in_view_mode()
    {
        // s8.B.b.ii.2: New section opens a Name + Destination form anchored in
        // the Sections pane; only confirming it creates the section.
        var document = TwoSectionDocument();
        var (scene, window, router) = Show(document);
        try
        {
            Click(router, scene.SectionsNewButton);
            window.UpdateLayout();
            Assert.Equal(2, document.Sections.Count);
            var name = scene.SectionFormHost.DescendantsAndSelf().OfType<Input>()
                .Single(input => input.Name == "Write.Sections.Form.Name");
            name.Text = "Methods";
            var create = scene.SectionFormHost.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Name == "Write.Sections.Form.Create");
            Click(router, create);
            window.UpdateLayout();
            Assert.Equal(3, document.Sections.Count);
            Assert.Contains(document.Sections, section => section.Title == "Methods");

            scene.SetEditMode(WriteEditMode.View);
            Click(router, scene.SectionsNewButton);
            window.UpdateLayout();
            var viewName = scene.SectionFormHost.DescendantsAndSelf().OfType<Input>()
                .Single(input => input.Name == "Write.Sections.Form.Name");
            viewName.Text = "Should not appear";
            var viewCreate = scene.SectionFormHost.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Name == "Write.Sections.Form.Create");
            Click(router, viewCreate);
            window.UpdateLayout();
            Assert.Equal(3, document.Sections.Count);
            Assert.Contains("Edit mode", scene.SectionFormHost.DescendantsAndSelf().OfType<Haven.UI.Components.Text>().Select(text => text.Content?.ToString() ?? string.Empty).FirstOrDefault(text => text.Contains("Edit mode", StringComparison.Ordinal)) ?? scene.StatusText.Content, StringComparison.Ordinal);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Views_menu_book_item_selects_book_view_and_reports_pages()
    {
        var document = TwoSectionDocument();
        var (scene, window, router) = Show(document);
        try
        {
            scene.OpenViewsMenu();
            window.UpdateLayout();
            var popup = Assert.IsType<PopupMenu>(scene.Root.Children.Single(child => child.Name == "Write.Views.Menu"));
            var bookItem = popup.Card.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Content?.ToString() == "Book");
            Click(router, bookItem);
            window.UpdateLayout();

            Assert.Equal(NotesLayoutMode.Paginated, document.LayoutMode);
            Assert.StartsWith("Page ", scene.PagePositionText.Content, StringComparison.Ordinal);
            Assert.Equal(ButtonVariant.Primary, scene.SectionsViewBookButton.Variant);
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }

    [AvaloniaFact]
    public void Review_suggestion_accept_applies_the_recorded_proposal()
    {
        var document = TwoSectionDocument();
        var block = document.Sections[0].Pages[0].Blocks[0];
        var proposer = new WriteDocumentEditor(document);
        Assert.True(proposer.SetMode(WriteEditingMode.Suggest));
        Assert.True(proposer.ProposeBlockText(block.Id, "Proposed words", "Jacob"));
        var suggestion = Assert.Single(document.Suggestions);

        var (scene, window, router) = Show(document);
        try
        {
            scene.SetEditMode(WriteEditMode.Suggest);
            window.UpdateLayout();
            Assert.Equal(WriteRightPaneMode.Review, scene.RightPaneMode);
            var accept = scene.RightPaneBody.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Name == $"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Accept");
            Click(router, accept);
            window.UpdateLayout();

            Assert.Equal(WriteSuggestionStatus.Accepted, suggestion.Status);
            var applied = document.Sections.SelectMany(section => section.Pages)
                .SelectMany(page => page.Blocks).Single(value => value.Id == block.Id);
            Assert.Equal("Proposed words", string.Concat(applied.Runs.Select(run => run.Text)));
        }
        finally
        {
            window.Content = null;
            window.Close();
            scene.Dispose();
        }
    }
}
