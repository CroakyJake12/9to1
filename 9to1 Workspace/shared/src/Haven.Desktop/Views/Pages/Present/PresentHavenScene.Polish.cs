using Haven.Application;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed partial class PresentHavenScene
{
    private void ApplyWorkspacePolish()
    {
        BuildPolishedLibrary();

        Root.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px"));
        Root.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        // Rail | stage | inspector tracks follow the toggle state (spec
        // s8.B.c.i.1); the inspector track is 0px until Properties opens it.
        ApplyWorkspaceColumns();
        WorkspaceHost.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        WorkspaceHost.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        WorkspaceHost.ClearValue(HavenProperties.Height, HavenValueSource.Explicit);
        WorkspaceHost.SetValue(HavenProperties.Responsive, true);
        WorkspaceHost.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        WorkspaceHost.SetValue(HavenProperties.Background, "Transparent");

        StatusText.SetValue(HavenProperties.Padding, HavenThickness.Parse("5px 16px"));
        StatusText.SetValue(HavenProperties.MinHeight, HavenLength.Px(26));
        StatusText.SetValue(HavenProperties.FontSize, 12d);

        SlideRail.SetValue(HavenProperties.Width, HavenLength.Px(216));
        SlideRail.SetValue(HavenProperties.MinWidth, HavenLength.Px(216));
        SlideRail.SetValue(HavenProperties.MaxWidth, HavenLength.Px(216));
        SlideRail.ClearValue(HavenProperties.Height, HavenValueSource.Explicit);
        SlideRail.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
        SlideRail.SetValue(HavenProperties.Background, "Transparent");
        SlideRail.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        SlideRail.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(0)));
        SlideRail.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 14px 12px 14px"));
        SlideRail.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        SlideRail.ClearValue(HavenProperties.Shadow, HavenValueSource.Explicit);

        StageHost.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        StageHost.ClearValue(HavenProperties.Height, HavenValueSource.Explicit);
        StageHost.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        StageHost.SetValue(HavenProperties.Responsive, true);
        StageHost.SetValue(HavenProperties.Background, "Transparent");
        StageHost.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        StageHost.SetValue(HavenProperties.Gap, HavenLength.Px(0));

        // The slide canvas owns paper fit and all editor hit coordinates; its
        // overlay parent must share the same origin for inline edits and ink.
        SlideCanvas.SetValue(HavenProperties.Background, "Transparent");
        SlideCanvas.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        CanvasOverlay.SetValue(HavenProperties.Background, "Transparent");
        CanvasOverlay.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px"));

        ComposeOmnibar();
        // 340px: background-preset and transition-action toolbars are
        // single horizontal rows that overflow/clip at 224px.
        AdvancedPanel.SetValue(HavenProperties.Width, HavenLength.Px(340));
        AdvancedPanel.SetValue(HavenProperties.Margin, HavenThickness.Parse("8px 0px 8px 0px"));
        AdvancedPanel.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(0)));
        AdvancedPanel.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Stretch);
        AdvancedPanel.ClearValue(HavenProperties.MaxHeight, HavenValueSource.Explicit);
        // 300px minimum: the size row (Rows 70 + Columns 80 + Apply) plus
        // 12px padding each side overflows a 224px pane and clips controls.
        StructuredEditor.SetValue(HavenProperties.Width, HavenLength.Px(300));
        StructuredEditor.SetValue(HavenProperties.Margin, HavenThickness.Parse("8px 0px 8px 0px"));
        StructuredEditor.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Stretch);
        StructuredEditor.ClearValue(HavenProperties.MaxHeight, HavenValueSource.Explicit);

        if (StageHost.Children.FirstOrDefault(child => child.Name == "Present.NotesBar") is Container notesBar)
        {
            // The notes pane sizes to its heading plus a multiline notes
            // field (54-92px) instead of the former fixed 50px row that
            // squeezed NotesInput to a single 36px line. Collapsing the pane
            // hides the whole row and returns the height to the stage.
            notesBar.ClearValue(HavenProperties.Height, HavenValueSource.Explicit);
            notesBar.ClearValue(HavenProperties.MaxHeight, HavenValueSource.Explicit);
            notesBar.SetValue(HavenProperties.Background, "SurfaceRaised");
            notesBar.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
            notesBar.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(0)));
            notesBar.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 12px"));
            SlideTitleInput.SetValue(HavenProperties.Height, HavenLength.Px(36));
            SlideTitleInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(36));
            SlideTitleInput.SetValue(HavenProperties.MaxHeight, HavenLength.Px(36));
            NotesInput.ClearValue(HavenProperties.Height, HavenValueSource.Explicit);
            NotesInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(54));
            NotesInput.SetValue(HavenProperties.MaxHeight, HavenLength.Px(92));
        }

        if (StageHost.Children.FirstOrDefault(child => child.Name == "Present.StatusBar") is Container statusBar)
        {
            statusBar.SetValue(HavenProperties.Background, "Transparent");
            statusBar.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
            statusBar.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(0)));
            statusBar.SetValue(HavenProperties.Padding, HavenThickness.Parse("4px 12px"));
            statusBar.SetValue(HavenProperties.MinHeight, HavenLength.Px(42));
            foreach (var button in statusBar.Children.OfType<HavenButton>())
            {
                button.SetValue(HavenProperties.Height, HavenLength.Px(34));
                button.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
                button.SetValue(HavenProperties.MaxHeight, HavenLength.Px(34));
                button.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            }
        }

    }

    private void BuildPolishedLibrary()
    {
        LibraryHost.SetValue(HavenProperties.MaxWidth, HavenLength.Px(1320));
        LibraryHost.SetValue(HavenProperties.Padding, HavenThickness.Parse("28px 32px 32px 32px"));
        LibraryHost.SetValue(HavenProperties.Gap, HavenLength.Px(18));

        var heading = new Container { Name = "Present.Library.Hero", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        heading.SetValue(HavenProperties.Gap, HavenLength.Px(20));
        var copy = new Container { Name = "Present.Library.Hero.Copy", Layout = HavenLayout.Vertical };
        var kicker = new HavenText("9to1 Present") { Level = TextLevel.Caption };
        kicker.SetValue(HavenProperties.Foreground, "TextSecondary");
        copy.Add(kicker);
        var title = new HavenText("Your presentations") { Level = TextLevel.H2 };
        title.SetValue(HavenProperties.FontSize, 30d);
        title.SetValue(HavenProperties.FontWeight, 650);
        copy.Add(title);
        copy.Add(Caption("Create, open or import a file."));
        heading.Add(copy);
        var actions = new Container { Name = "Present.Library.Create", Layout = HavenLayout.Wrap };
        actions.SetValue(HavenProperties.Column, 1);
        actions.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        actions.Add(LibraryAction("Present.Library.Import", "Open / Import", ButtonVariant.Secondary, () => ImportRequested?.Invoke(this, EventArgs.Empty)));
        actions.Add(LibraryAction("Present.Library.AI", "Create with AI", ButtonVariant.Tertiary, () => AiCreateRequested?.Invoke(this, EventArgs.Empty)));
        heading.Add(actions);
        LibraryHost.Add(heading);

        var templates = new Container { Name = "Present.Library.Templates", Layout = HavenLayout.Wrap };
        templates.SetValue(HavenProperties.Gap, HavenLength.Px(18));
        var blank = ActionButton("Present.Library.New", "+  Blank presentation", ButtonVariant.Secondary, () => NewDeckRequested?.Invoke(this, EventArgs.Empty));
        blank.SetValue(HavenProperties.Width, HavenLength.Px(236));
        blank.SetValue(HavenProperties.Height, HavenLength.Px(206));
        blank.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));
        templates.Add(blank);
        templates.Add(TemplateCard("Title + content", "A clean opening slide and content structure.", "title-content"));
        templates.Add(TemplateCard("Lesson deck", "Teaching flow with objectives and explanation slides.", "lesson"));
        templates.Add(TemplateCard("Project pitch", "A concise story for ideas, progress and next steps.", "pitch"));
        LibraryHost.Add(templates);

        // The one search input and its original Invalidated handler already
        // exist; mount them directly in the canonical library.
        LibrarySearch.SetValue(HavenProperties.Width, HavenLength.Px(240));
        LibrarySearch.SetValue(HavenProperties.MinHeight, HavenLength.Px(36));
        LibraryHost.Add(LibrarySearch);
        LibraryHost.Add(LibrarySearchSummary);
        LibraryHost.Add(PolishedSectionHeading("Pinned", "Keep important decks within reach."));
        LibraryHost.Add(PinnedDecks);
        LibraryHost.Add(PolishedSectionHeading("Recent", "Pick up where you left off."));
        LibraryHost.Add(RecentDecks);
    }

    private Container PolishedSectionHeading(string title, string detail)
    {
        var row = new Container { Layout = HavenLayout.Vertical };
        row.SetValue(HavenProperties.Gap, HavenLength.Px(2));
        var heading = new HavenText(title) { Level = TextLevel.H4 };
        heading.SetValue(HavenProperties.FontSize, 19d);
        row.Add(heading);
        var caption = new HavenText(detail) { Level = TextLevel.Caption };
        caption.SetValue(HavenProperties.Foreground, "TextSecondary");
        row.Add(caption);
        return row;
    }

    private Container TemplateCard(string title, string detail, string templateId)
    {
        var card = new Container { Name = $"Present.Template.Card.{templateId}", Layout = HavenLayout.Vertical };
        card.SetValue(HavenProperties.Width, HavenLength.Px(236));
        card.SetValue(HavenProperties.MinHeight, HavenLength.Px(206));
        card.SetValue(HavenProperties.Background, "SurfaceRaised");
        card.SetValue(HavenProperties.BorderColor, "Border");
        card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(18)));
        card.SetValue(HavenProperties.Padding, HavenThickness.Parse("14px"));
        card.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        card.SetValue(HavenProperties.Shadow, "Card");
        var preview = new Container { Layout = HavenLayout.Vertical };
        preview.SetValue(HavenProperties.MinHeight, HavenLength.Px(142));
        preview.SetValue(HavenProperties.Background, "Surface");
        preview.SetValue(HavenProperties.BorderColor, "Accent");
        preview.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        preview.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));
        preview.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px"));
        preview.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        var previewTitle = new HavenText(title) { Level = TextLevel.H4 };
        previewTitle.SetValue(HavenProperties.FontSize, 16d);
        preview.Add(previewTitle);
        var previewDetail = new HavenText(detail) { Level = TextLevel.Caption };
        previewDetail.SetValue(HavenProperties.Foreground, "TextSecondary");
        preview.Add(previewDetail);
        card.Add(preview);
        var use = ActionButton($"Present.Template.{templateId}", title, ButtonVariant.Navigation, () => TemplateRequested?.Invoke(templateId));
        use.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        card.Add(use);
        return card;
    }

    private HavenButton LibraryAction(string name, string content, ButtonVariant variant, Action action)
    {
        var button = ActionButton(name, content, variant, action);
        button.Accessibility.AccessibleName = content.Replace("+  ", string.Empty, StringComparison.Ordinal);
        button.SetValue(HavenProperties.Height, HavenLength.Px(42));
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(42));
        button.SetValue(HavenProperties.MaxHeight, HavenLength.Px(42));
        return button;
    }

    private void FillDeckGalleryPolished(Container gallery, IEnumerable<PresentDocumentSummary> documents)
    {
        ClearChildren(gallery);
        gallery.Layout = HavenLayout.Vertical;
        gallery.SetValue(HavenProperties.Gap, HavenLength.Px(2));
        var materialized = documents.ToArray();
        // A pinned deck is also recent. Distinguish presentation identities
        // by their real group while preserving the same exact document action
        // and the established Recent row names.
        var isPinned = ReferenceEquals(gallery, PinnedDecks);
        var identityPrefix = isPinned ? "Present.Library.Pinned" : "Present.Library";
        if (materialized.Length == 0)
        {
            var empty = new Container { Layout = HavenLayout.Vertical };
            empty.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            empty.SetValue(HavenProperties.MinHeight, HavenLength.Px(92));
            empty.SetValue(HavenProperties.Background, "SurfaceRaised");
            empty.SetValue(HavenProperties.BorderColor, "Border");
            empty.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
            empty.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
            empty.SetValue(HavenProperties.Padding, HavenThickness.Parse("16px"));
            empty.SetValue(HavenProperties.Gap, HavenLength.Px(4));
            var filtering = _libraryFilter.Length != 0;
            empty.Add(new HavenText(filtering
                ? isPinned ? "No matching pinned presentations" : "No matching presentations"
                : isPinned ? "No pinned presentations yet" : "No recent presentations yet") { Level = TextLevel.H4 });
            var hint = new HavenText(filtering ? "Try another title or clear your search."
                : isPinned ? "Pin a deck to keep it here." : "Create or import a presentation and it will appear here.") { Level = TextLevel.Caption };
            hint.SetValue(HavenProperties.Foreground, "TextSecondary");
            empty.Add(hint);
            gallery.Add(empty);
            return;
        }

        foreach (var document in materialized)
        {
            // The title requests the available row width; only its track
            // may give up space. Fractional metadata tracks would be shrunk
            // along with it, clipping even a short count and edited date.
            var card = new Container { Name = $"{identityPrefix}.Card.{document.Id:N}", Layout = HavenLayout.Grid, Columns = "1fr Auto Auto 80px", Rows = "Auto" };
            card.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            card.SetValue(HavenProperties.MinHeight, HavenLength.Px(48));
            card.SetValue(HavenProperties.Background, "SurfaceRaised");
            card.SetValue(HavenProperties.Padding, HavenThickness.Parse("6px 12px"));
            card.SetValue(HavenProperties.Gap, HavenLength.Px(8));
            var open = ActionButton($"{identityPrefix}.Open.{document.Id:N}", document.Title, ButtonVariant.Navigation, () => OpenDocumentRequested?.Invoke(document.Id));
            open.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            card.Add(open);
            var count = Caption($"{document.SlideCount} slide{(document.SlideCount == 1 ? string.Empty : "s")}");
            count.SetValue(HavenProperties.Column, 1);
            count.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            card.Add(count);
            var detail = Caption($"Edited {document.UpdatedAt.LocalDateTime:g}");
            detail.SetValue(HavenProperties.Column, 2);
            detail.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            card.Add(detail);
            var pin = ActionButton($"{identityPrefix}.Pin.{document.Id:N}", document.Pinned ? "Unpin" : "Pin", ButtonVariant.Ghost, () => PinDocumentRequested?.Invoke(document.Id));
            pin.SetValue(HavenProperties.Column, 3);
            card.Add(pin);
            gallery.Add(card);
        }
    }

    private void ConfigureFloatingPill(Container pill, double height, double top)
    {
        pill.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        pill.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Start);
        pill.SetValue(HavenProperties.Height, HavenLength.Px(height));
        pill.SetValue(HavenProperties.MinHeight, HavenLength.Px(height));
        pill.SetValue(HavenProperties.MaxHeight, HavenLength.Px(height));
        pill.SetValue(HavenProperties.Margin, HavenThickness.Parse($"{top}px 0px 0px 0px"));
        pill.SetValue(HavenProperties.Padding, HavenThickness.Parse("5px 7px"));
        pill.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(height / 2d)));
        foreach (var child in pill.Children)
        {
            child.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            if (child is HavenButton button)
            {
                button.SetValue(HavenProperties.Height, HavenLength.Px(Math.Max(30, height - 12)));
                button.SetValue(HavenProperties.MinHeight, HavenLength.Px(Math.Max(30, height - 12)));
                button.SetValue(HavenProperties.MaxHeight, HavenLength.Px(Math.Max(30, height - 12)));
            }
        }
    }

    private void PolishSlideRail()
    {
        foreach (var child in SlideRail.Children.OfType<HavenButton>())
        {
            child.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            child.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(10)));
            child.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            child.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
            child.SetValue(HavenProperties.Height, HavenLength.Px(36));
            child.SetValue(HavenProperties.MinHeight, HavenLength.Px(36));
            child.SetValue(HavenProperties.MaxHeight, HavenLength.Px(36));
        }
    }
}
