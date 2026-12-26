using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed partial class PresentHavenScene : IDisposable
{
    private bool _suppressChanges;
    private string _deckTitle = string.Empty;
    private string _slideTitle = string.Empty;
    private string _bodyText = string.Empty;
    private string _notesText = string.Empty;
    private bool _disposed;

    public PresentHavenScene()
    {
        Root = new Page { Name = "Present.Root", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "58px 48px 48px 1fr 34px" };
        Root.SetValue(HavenProperties.Padding, HavenThickness.Parse("10px 14px"));
        Root.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        Root.SetValue(HavenProperties.Background, "Surface");
        Root.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        Root.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        Root.SetValue(HavenProperties.Responsive, true);
        Root.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);

        Header = new Container { Name = "Present.Header", Layout = HavenLayout.Grid, Columns = "Auto 1fr Auto Auto", Rows = "Auto" };
        Header.SetValue(HavenProperties.Row, 0);
        Header.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        Header.SetValue(HavenProperties.Height, HavenLength.Px(58));
        Header.SetValue(HavenProperties.Responsive, true);
        Header.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        DeckBadge = new Container { Name = "Present.Deck.Badge", Layout = HavenLayout.Grid, Columns = "Auto", Rows = "Auto" };
        DeckBadge.SetValue(HavenProperties.Column, 0);
        DeckBadge.SetValue(HavenProperties.Width, HavenLength.Px(56));
        DeckBadge.SetValue(HavenProperties.Height, HavenLength.Px(56));
        DeckBadge.SetValue(HavenProperties.Background, "Accent");
        DeckBadge.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(28)));
        DeckBadge.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        DeckBadge.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        var badgeLabel = new HavenText("P") { Level = TextLevel.H3 };
        badgeLabel.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        badgeLabel.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        badgeLabel.Accessibility.AccessibleName = "Presentation deck badge";
        badgeLabel.SetValue(HavenProperties.FontWeight, 700);
        badgeLabel.SetValue(HavenProperties.Foreground, "TextOnAccent");

        DeckBadge.Add(badgeLabel);
        Header.Add(DeckBadge);
        DeckTitleInput = new Input { Name = "Present.Deck.Title", Placeholder = "Untitled presentation" };
        DeckTitleInput.Accessibility.AccessibleName = "Presentation title";
        DeckTitleInput.SetValue(HavenProperties.Column, 1);
        DeckTitleInput.SetValue(HavenProperties.FontSize, 26d);
        DeckTitleInput.SetValue(HavenProperties.FontWeight, 700);
        DeckTitleInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(52));
        Header.Add(DeckTitleInput);
        PositionText = new HavenText { Name = "Present.Position", Level = TextLevel.Caption };
        PositionText.SetValue(HavenProperties.Column, 2);
        PositionText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        PositionText.SetValue(HavenProperties.Foreground, "TextSecondary");
        Header.Add(PositionText);

        // Truthful document save state. The page drives this from the actual repository
        // save result; it never carries reference text of its own.
        SaveStatePill = new Container { Name = "Present.Header.SaveState", Layout = HavenLayout.Horizontal };
        SaveStatePill.SetValue(HavenProperties.Column, 3);
        SaveStatePill.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        SaveStatePill.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        SaveStatePill.SetValue(HavenProperties.MinHeight, HavenLength.Px(28));
        SaveStatePill.SetValue(HavenProperties.Padding, HavenThickness.Parse("4px 10px"));
        SaveStatePill.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14)));
        SaveStatePill.SetValue(HavenProperties.Background, "SurfaceSecondary");
        SaveStatePill.SetValue(HavenProperties.BorderColor, "Border");
        SaveStatePill.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        SaveStatePill.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.None);
        SaveStateDot = new Container { Name = "Present.Header.SaveState.Dot", Layout = HavenLayout.Grid };
        SaveStateDot.SetValue(HavenProperties.Width, HavenLength.Px(10));
        SaveStateDot.SetValue(HavenProperties.Height, HavenLength.Px(10));
        SaveStateDot.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(5)));
        SaveStateDot.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        SaveStateDot.SetValue(HavenProperties.Background, "TextMuted");
        SaveStatePill.Add(SaveStateDot);
        SaveStateText = new HavenText { Name = "Present.Header.SaveState.Text", Level = TextLevel.Caption };
        SaveStateText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        SaveStateText.SetValue(HavenProperties.Foreground, "TextSecondary");
        SaveStateText.Accessibility.AccessibleName = "Presentation save state";
        SaveStatePill.Add(SaveStateText);
        SetSaveState("unknown", "Opening…");
        Header.Add(SaveStatePill); Root.Add(Header);

        DeckToolbar = NewToolbar("Present.Deck.Toolbar", 1);
        PreviousDeckButton = NewButton("Present.Deck.Previous", "Previous deck");
        NextDeckButton = NewButton("Present.Deck.Next", "Next deck");
        NewDeckButton = NewButton("Present.Deck.New", "New deck");
        SaveButton = NewButton("Present.Deck.Save", "Save");
        ExportButton = NewButton("Present.Deck.Export", "Export .pptx");
        DeckToolbar.Add(PreviousDeckButton); DeckToolbar.Add(NextDeckButton); DeckToolbar.Add(NewDeckButton); DeckToolbar.Add(SaveButton); DeckToolbar.Add(ExportButton);
        Root.Add(DeckToolbar);

        SlideToolbar = NewToolbar("Present.Slide.Toolbar", 2);
        PreviousSlideButton = NewButton("Present.Slide.Previous", "Previous slide");
        NextSlideButton = NewButton("Present.Slide.Next", "Next slide");
        AddSlideButton = NewButton("Present.Slide.Add", "+ Slide");
        DeleteSlideButton = NewButton("Present.Slide.Delete", "Delete");
        SlideToolbar.Add(PreviousSlideButton); SlideToolbar.Add(NextSlideButton); SlideToolbar.Add(AddSlideButton); SlideToolbar.Add(DeleteSlideButton);
        Root.Add(SlideToolbar);

        Workspace = new Container { Name = "Present.Workspace", Layout = HavenLayout.Grid, Columns = "190px 1fr 270px", Rows = "1fr" };
        Workspace.SetValue(HavenProperties.Row, 3);
        Workspace.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        Workspace.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        Workspace.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        Workspace.SetValue(HavenProperties.Responsive, true);
        Workspace.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        Workspace.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.ChildrenOnly);

        SlidePane = new Container { Name = "Present.Slides.Pane", Layout = HavenLayout.Vertical };
        SlidePane.SetValue(HavenProperties.Column, 0);
        SlidePane.SetValue(HavenProperties.Width, HavenLength.Px(190));
        SlidePane.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        SlidePane.SetValue(HavenProperties.Responsive, true);
        SlidePane.SetValue(HavenProperties.Background, "SurfaceRaised");
        SlidePane.SetValue(HavenProperties.BorderColor, "Border");
        SlidePane.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        SlidePane.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14)));
        SlidePane.SetValue(HavenProperties.Padding, HavenThickness.Parse("10px"));
        SlidePane.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        SlidePane.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        SlidePane.Add(new HavenText("Slides") { Level = TextLevel.H3 });
        Workspace.Add(SlidePane);

        EditorHost = new Container { Name = "Present.Editor.Host", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "1fr Auto" };
        EditorHost.SetValue(HavenProperties.Column, 1);
        EditorHost.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        EditorHost.SetValue(HavenProperties.MinWidth, HavenLength.Px(480));
        EditorHost.SetValue(HavenProperties.Responsive, true);
        EditorHost.SetValue(HavenProperties.Background, "SurfaceSubtle");
        EditorHost.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14)));
        EditorHost.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px"));
        EditorHost.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        EditorHost.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        EditorHost.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.ChildrenOnly);

        SlideCanvas = new PresentSlideCanvas();
        SlideCanvas.SetValue(HavenProperties.Row, 0);
        SlideCanvas.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SlideCanvas.SetValue(HavenProperties.MinHeight, HavenLength.Px(430));
        EditorHost.Add(SlideCanvas);

        NotesHost = new Container { Name = "Present.Notes.Host", Layout = HavenLayout.Vertical };
        NotesHost.SetValue(HavenProperties.Row, 1);
        NotesHost.SetValue(HavenProperties.Background, "SurfaceRaised");
        NotesHost.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(10)));
        NotesHost.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 10px"));
        NotesHost.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        NotesLabel = Caption("Slide Notes"); NotesHost.Add(NotesLabel);
        NotesInput = new Input { Name = "Present.Slide.Notes", Placeholder = "Add speaker notes…", Multiline = true };
        NotesInput.Accessibility.AccessibleName = "Slide Notes";
        NotesInput.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        NotesInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(72));
        NotesInput.SetValue(HavenProperties.MaxHeight, HavenLength.Px(118));
        NotesInput.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(8)));
        NotesHost.Add(NotesInput);
        EditorHost.Add(NotesHost);
        Workspace.Add(EditorHost);

        InspectorPane = new Container { Name = "Present.Inspector.Pane", Layout = HavenLayout.Vertical };
        InspectorPane.SetValue(HavenProperties.Column, 2);
        InspectorPane.SetValue(HavenProperties.Width, HavenLength.Px(270));
        InspectorPane.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        InspectorPane.SetValue(HavenProperties.Responsive, true);
        InspectorPane.SetValue(HavenProperties.Background, "SurfaceRaised");
        InspectorPane.SetValue(HavenProperties.BorderColor, "Border");
        InspectorPane.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        InspectorPane.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14)));
        InspectorPane.SetValue(HavenProperties.Padding, HavenThickness.Parse("10px"));
        InspectorPane.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        InspectorPane.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        InspectorPane.Add(new HavenText("Format") { Level = TextLevel.H3 });
        RichContentText = new HavenText { Name = "Present.Slide.RichContent", Level = TextLevel.Caption };
        RichContentText.SetValue(HavenProperties.Foreground, "TextSecondary"); InspectorPane.Add(RichContentText);
        Workspace.Add(InspectorPane);

        // Compatibility fields remain model mirrors for existing callers/tests but no longer consume editor space.
        SlideLabel = Caption("Slide");
        SlideTitleInput = new Input { Name = "Present.Slide.Title", Placeholder = "Slide title" };
        SlideTitleInput.Accessibility.AccessibleName = "Slide title"; SlideTitleInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        BodyLabel = Caption("Slide content");
        BodyInput = new Input { Name = "Present.Slide.Body", Placeholder = "Slide content", Multiline = true };
        BodyInput.Accessibility.AccessibleName = "Slide content"; BodyInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);

        Root.Add(Workspace);

        StatusText = new HavenText("Opening local presentations...") { Name = "Present.Status", Level = TextLevel.Caption };
        StatusText.SetValue(HavenProperties.Row, 4); StatusText.SetValue(HavenProperties.Foreground, "TextSecondary"); Root.Add(StatusText);

        DeckTitleInput.TextChanged += OnDeckTitleInvalidated;
        SlideTitleInput.TextChanged += OnSlideTitleInvalidated;
        BodyInput.TextChanged += OnBodyInvalidated;
        NotesInput.TextChanged += OnNotesInvalidated;
        PreviousDeckButton.Invoked += (_, _) => PreviousDeckRequested?.Invoke(this, EventArgs.Empty);
        NextDeckButton.Invoked += (_, _) => NextDeckRequested?.Invoke(this, EventArgs.Empty);
        NewDeckButton.Invoked += (_, _) => NewDeckRequested?.Invoke(this, EventArgs.Empty);
        SaveButton.Invoked += (_, _) => SaveRequested?.Invoke(this, EventArgs.Empty);
        ExportButton.Invoked += (_, _) => ExportRequested?.Invoke(this, EventArgs.Empty);
        PreviousSlideButton.Invoked += (_, _) => PreviousSlideRequested?.Invoke(this, EventArgs.Empty);
        NextSlideButton.Invoked += (_, _) => NextSlideRequested?.Invoke(this, EventArgs.Empty);
        AddSlideButton.Invoked += (_, _) => AddSlideRequested?.Invoke(this, EventArgs.Empty);
        DeleteSlideButton.Invoked += (_, _) => DeleteSlideRequested?.Invoke(this, EventArgs.Empty);
        BuildPhase2Controls();
        BuildPresenterControls();
        BuildWorkspaceControls();
        // Trusted platform slot only: its child is the actual Home-emitted object CUI, never authored native controls.
        SharedInkPreviewHost = new global::Haven.UI.Components.NativeHost { Name = "Present.SharedInk.Preview" };
        SharedInkPreviewHost.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SharedInkPreviewHost.SetValue(HavenProperties.Height, HavenLength.Px(220));
        SharedInkPreviewHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        AdvancedPanel.Remove(DesignPlaybackControls);
        AdvancedPanel.Add(SharedInkPreviewHost);
        AdvancedPanel.Add(DesignPlaybackControls);
    }

    public event EventHandler? PreviousDeckRequested; public event EventHandler? NextDeckRequested; public event EventHandler? NewDeckRequested;
    public event EventHandler? SaveRequested; public event EventHandler? ExportRequested;
    public event EventHandler? PreviousSlideRequested; public event EventHandler? NextSlideRequested; public event EventHandler? AddSlideRequested; public event EventHandler? DeleteSlideRequested;
    public event Action<string>? DeckTitleChanged; public event Action<string>? SlideTitleChanged; public event Action<string>? BodyChanged; public event Action<string>? NotesChanged;

    public Page Root { get; } public Container Header { get; } public Container DeckBadge { get; private set; } = null!; public Input DeckTitleInput { get; } public HavenText PositionText { get; }
    public Container SaveStatePill { get; private set; } = null!; public Container SaveStateDot { get; private set; } = null!; public HavenText SaveStateText { get; private set; } = null!;
    public Container DeckToolbar { get; } public Container SlideToolbar { get; } public Container Workspace { get; } public Container SlidePane { get; } public Container EditorHost { get; } public Container NotesHost { get; } public Container InspectorPane { get; }
    internal PresentSlideCanvas SlideCanvas { get; }
    internal global::Haven.UI.Components.NativeHost SharedInkPreviewHost { get; }
    public HavenButton PreviousDeckButton { get; } public HavenButton NextDeckButton { get; } public HavenButton NewDeckButton { get; } public HavenButton SaveButton { get; } public HavenButton ExportButton { get; }
    public HavenButton PreviousSlideButton { get; } public HavenButton NextSlideButton { get; } public HavenButton AddSlideButton { get; } public HavenButton DeleteSlideButton { get; }
    public HavenText SlideLabel { get; } public Input SlideTitleInput { get; } public HavenText BodyLabel { get; } public Input BodyInput { get; } public HavenText NotesLabel { get; } public Input NotesInput { get; } public HavenText RichContentText { get; } public HavenText StatusText { get; }

    public void SetDocument(PresentDocument document, int deckIndex, int deckCount, int slideIndex)
    {
        ArgumentNullException.ThrowIfNull(document); document.Normalize();
        slideIndex = Math.Clamp(slideIndex, 0, document.Slides.Count - 1);
        var slide = document.Slides[slideIndex]; var body = slide.GetOrCreateBodyText();
        _suppressChanges = true;
        try
        {
            _deckTitle = document.Title; _slideTitle = slide.Title; _bodyText = body.Text; _notesText = slide.SpeakerNotes;
            DeckTitleInput.Text = _deckTitle; SlideTitleInput.Text = _slideTitle; BodyInput.Text = _bodyText; NotesInput.Text = _notesText;
            // Spec s8.B.c.i.8 status row: slide number, total and (via
            // UpdateSelectionStatus) the selection description. Deck/version
            // detail already lives in the header save-state pill.
            _positionBase = $"Slide {slideIndex + 1} of {document.Slides.Count}";
            _notesSlideNumber = slideIndex + 1;
            UpdatePositionText();
            UpdateNotesHeading();
            var rich = slide.Elements.Count(element => element.Kind != PresentElementKind.Text);
            RichContentText.Content = rich == 0 ? "All slide content in this view is directly editable." : $"{rich} richer 9to1 element{(rich == 1 ? string.Empty : "s")} preserved in this slide.";
        }
        finally { _suppressChanges = false; }
    }

    internal void UpdateTextEdit(bool canUndo, bool canRedo)
    {
        UndoButton.SetValue(HavenProperties.Enabled, canUndo);
        RedoButton.SetValue(HavenProperties.Enabled, canRedo);
        SlideNavigator.RefreshText();
        SlideCanvas.RefreshText();
        if (StatisticsPanel.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Visible)
            RefreshStatisticsPanel();
    }

    public void SetStatus(string text) => StatusText.Content = text ?? string.Empty;

    /// <summary>
    /// Reflects the actual document save state observed by the page. The pill never
    /// invents a saved result: only a completed repository save produces "Saved".
    /// </summary>
    public void SetSaveState(string kind, string detail = "")
    {
        SaveStateKind = kind ?? "unknown";
        var (label, dot, foreground) = SaveStateKind switch
        {
            "saved" => ("Saved", "Accent", "TextSecondary"),
            "saving" => ("Saving…", "Warning", "TextSecondary"),
            "unsaved" => ("Unsaved changes", "Warning", "TextSecondary"),
            "failed" => ("Save failed", "Danger", "Danger"),
            "recovered" => ("Recovered, unsaved", "Danger", "Danger"),
            "none" => ("No deck open", "TextMuted", "TextMuted"),
            _ => ("Save state unknown", "TextMuted", "TextMuted")
        };
        var description = string.IsNullOrWhiteSpace(detail) ? label : $"{label} · {detail}";
        SaveStateText.Content = SaveStateKind switch
        {
            "unsaved" => "Unsaved", "failed" => "Failed", "recovered" => "Recovered", "unknown" => "Opening…",
            _ => label
        };
        SaveStatePill.Accessibility.AccessibleName = "Presentation save state: " + description;
        SaveStateText.Accessibility.Description = description;
        SaveStateDot.SetValue(HavenProperties.Background, dot);
        SaveStateText.SetValue(HavenProperties.Foreground, foreground);
    }

    public string SaveStateKind { get; private set; } = "unknown";
    public void SetBusy(bool busy)
    {
        var enabled = !busy;
        foreach (var button in new[] { PreviousDeckButton, NextDeckButton, NewDeckButton, SaveButton, ExportButton, PreviousSlideButton, NextSlideButton, AddSlideButton, DeleteSlideButton }) button.SetValue(HavenProperties.Enabled, enabled);
        foreach (var input in new[] { DeckTitleInput, SlideTitleInput, BodyInput, NotesInput }) input.SetValue(HavenProperties.Enabled, enabled);
    }

    private void OnDeckTitleInvalidated(object? sender, EventArgs e) { if (_suppressChanges || DeckTitleInput.Text == _deckTitle) return; _deckTitle = DeckTitleInput.Text; DeckTitleChanged?.Invoke(_deckTitle); }
    private void OnSlideTitleInvalidated(object? sender, EventArgs e) { if (_suppressChanges || SlideTitleInput.Text == _slideTitle) return; _slideTitle = SlideTitleInput.Text; SlideTitleChanged?.Invoke(_slideTitle); }
    private void OnBodyInvalidated(object? sender, EventArgs e) { if (_suppressChanges || BodyInput.Text == _bodyText) return; _bodyText = BodyInput.Text; BodyChanged?.Invoke(_bodyText); }
    private void OnNotesInvalidated(object? sender, EventArgs e) { if (_suppressChanges || NotesInput.Text == _notesText) return; _notesText = NotesInput.Text; NotesChanged?.Invoke(_notesText); }

    private static Container NewToolbar(string name, int row)
    {
        var toolbar = new Container { Name = name, Layout = HavenLayout.Horizontal };
        toolbar.SetValue(HavenProperties.Row, row);
        toolbar.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        toolbar.SetValue(HavenProperties.Responsive, true);
        toolbar.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        toolbar.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        return toolbar;
    }
    private static HavenButton NewButton(string name, string label)
    {
        var button = new HavenButton { Name = name, Variant = ButtonVariant.Ghost, Content = label };
        button.Accessibility.AccessibleName = label;
        button.SetValue(HavenProperties.FontSize, 12d);
        button.SetValue(HavenProperties.FontWeight, 600);
        button.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 10px"));
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(8)));
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(32));
        return button;
    }
    private static HavenText Caption(string text)
    {
        var label = new HavenText(text) { Level = TextLevel.Caption }; label.SetValue(HavenProperties.Foreground, "TextSecondary"); return label;
    }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        DeckTitleInput.Invalidated -= OnDeckTitleInvalidated; SlideTitleInput.Invalidated -= OnSlideTitleInvalidated; BodyInput.Invalidated -= OnBodyInvalidated; NotesInput.Invalidated -= OnNotesInvalidated;
    }
}
