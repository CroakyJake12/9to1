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
    private (Guid DocumentId, Guid SlideId, Guid NotesId)? _notesViewportOwner;
    private bool _disposed;

    public PresentHavenScene()
    {
        Root = new Page { Name = "Present.Root", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto 1fr Auto" };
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

        // Construct live commands once, then place them directly in their
        // final omnibar/rail owners. No collapsed staging toolbars or workspace.
        SaveButton = NewButton("Present.Deck.Save", "Save");
        (SaveStatePill, SaveStateDot) = DocumentOmnibar.CreateSaveIndicator("Present.Header.SaveState");
        SetSaveState("unknown");
        AddSlideButton = NewButton("Present.Slide.Add", "+ Slide");
        DeleteSlideButton = NewButton("Present.Slide.Delete", "Delete");

        SlideCanvas = new PresentSlideCanvas();
        SlideCanvas.SetValue(HavenProperties.Row, 0);
        SlideCanvas.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SlideCanvas.SetValue(HavenProperties.MinHeight, HavenLength.Px(430));

        NotesInput = new Input
        {
            Name = "Present.Slide.Notes", Placeholder = "Add speaker notes…",
            Multiline = true, BoundedMultilineViewport = true
        };
        NotesInput.Accessibility.AccessibleName = "Slide Notes";
        NotesInput.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        NotesInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(72));
        NotesInput.SetValue(HavenProperties.MaxHeight, HavenLength.Px(118));
        NotesInput.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(8)));

        InspectorPane = new Container { Name = "Present.Inspector.Pane", Layout = HavenLayout.Vertical };
        InspectorPane.SetValue(HavenProperties.Column, 2);
        InspectorPane.SetValue(HavenProperties.Width, HavenLength.Px(InspectorWidth));
        InspectorPane.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        InspectorPane.SetValue(HavenProperties.Responsive, true);
        InspectorPane.SetValue(HavenProperties.Background, "SurfaceRaised");
        InspectorPane.SetValue(HavenProperties.BorderColor, "Border");
        InspectorPane.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        InspectorPane.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14)));
        InspectorPane.SetValue(HavenProperties.Padding, HavenThickness.Parse("10px"));
        InspectorPane.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        InspectorPane.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        InspectorPane.VerticalScrollBarEnabled = true;
        BuildInspectorHeader();
        InspectorPane.Add(new HavenText("Format") { Level = TextLevel.H3 });
        RichContentText = new HavenText { Name = "Present.Slide.RichContent", Level = TextLevel.Caption };
        RichContentText.SetValue(HavenProperties.Foreground, "TextSecondary"); InspectorPane.Add(RichContentText);

        // Compatibility fields remain model mirrors for existing callers/tests but no longer consume editor space.
        SlideTitleInput = new Input { Name = "Present.Slide.Title", Placeholder = "Slide title" };
        SlideTitleInput.Accessibility.AccessibleName = "Slide title"; SlideTitleInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        BodyInput = new Input { Name = "Present.Slide.Body", Placeholder = "Slide content", Multiline = true };
        BodyInput.Accessibility.AccessibleName = "Slide content"; BodyInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);

        StatusText = new HavenText("Opening local presentations...") { Name = "Present.Status", Level = TextLevel.Caption };
        StatusText.SetValue(HavenProperties.Row, 2); StatusText.SetValue(HavenProperties.Foreground, "TextSecondary"); Root.Add(StatusText);

        DeckTitleInput.TextChanged += OnDeckTitleInvalidated;
        SlideTitleInput.TextChanged += OnSlideTitleInvalidated;
        BodyInput.TextChanged += OnBodyInvalidated;
        NotesInput.TextChanged += OnNotesInvalidated;
        SaveButton.Invoked += (_, _) => SaveRequested?.Invoke(this, EventArgs.Empty);
        AddSlideButton.Invoked += (_, _) => AddSlideRequested?.Invoke(this, EventArgs.Empty);
        DeleteSlideButton.Invoked += (_, _) => DeleteSlideRequested?.Invoke(this, EventArgs.Empty);
        BuildPhase2Controls();
        BuildPresenterControls();
        // Trusted platform slot only: its child is the actual Home-emitted object CUI, never authored native controls.
        SharedInkPreviewHost = new global::Haven.UI.Components.NativeHost { Name = "Present.SharedInk.Preview" };
        SharedInkPreviewHost.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SharedInkPreviewHost.SetValue(HavenProperties.Height, HavenLength.Px(220));
        SharedInkPreviewHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        BuildWorkspaceControls();
    }

    public event EventHandler? NewDeckRequested;
    public event EventHandler? SaveRequested;
    public event EventHandler? AddSlideRequested; public event EventHandler? DeleteSlideRequested;
    public event Action<string>? DeckTitleChanged; public event Action<string>? SlideTitleChanged; public event Action<string>? BodyChanged; public event Action<string>? NotesChanged;

    public Page Root { get; } public Container Header { get; } public Container DeckBadge { get; private set; } = null!; public Input DeckTitleInput { get; } public HavenText PositionText { get; }
    public Container SaveStatePill { get; private set; } = null!; public Container SaveStateDot { get; private set; } = null!;
    public Container InspectorPane { get; }
    internal PresentSlideCanvas SlideCanvas { get; }
    internal global::Haven.UI.Components.NativeHost SharedInkPreviewHost { get; }
    public HavenButton SaveButton { get; } public HavenButton AddSlideButton { get; } public HavenButton DeleteSlideButton { get; }
    public Input SlideTitleInput { get; } public Input BodyInput { get; } public Input NotesInput { get; } public HavenText RichContentText { get; } public HavenText StatusText { get; }

    public void SetDocument(PresentDocument document, int deckIndex, int deckCount, int slideIndex)
    {
        ArgumentNullException.ThrowIfNull(document); document.Normalize();
        slideIndex = Math.Clamp(slideIndex, 0, document.Slides.Count - 1);
        var slide = document.Slides[slideIndex]; var body = slide.GetOrCreateBodyText();
        _suppressChanges = true;
        try
        {
            var notesOwner = (DocumentId: document.Id, SlideId: slide.Id, NotesId: slide.NotesId);
            if (_notesViewportOwner != notesOwner)
            {
                _notesViewportOwner = notesOwner;
                NotesInput.ResetMultilineViewport();
            }
            _deckTitle = document.Title; _slideTitle = slide.Title; _bodyText = body.Text; _notesText = slide.SpeakerNotes;
            DeckTitleInput.Text = _deckTitle; SlideTitleInput.Text = _slideTitle; BodyInput.Text = _bodyText; NotesInput.Text = _notesText;
            // Spec s8.B.c.i.8 status row: slide number, total and (via
            // UpdateSelectionStatus) the selection description. Deck/version
            // detail already lives in the header save-state pill.
            _positionBase = $"Slide {slideIndex + 1} of {document.Slides.Count}";
            _notesSlideNumber = slideIndex + 1;
            UpdatePositionText();
            UpdateNotesHeading();
            var count = slide.Elements.Count(element => element.Kind != PresentElementKind.Text ||
                !string.IsNullOrWhiteSpace(element.Text));
            RichContentText.Content = count == 1 ? "1 object on this slide" : $"{count} objects on this slide";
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

    /// <summary>The dot and Save command describe the same document state.
    /// A pending edit or failed save never inherits a previous success.</summary>
    public void SetSaveState(string kind, string detail = "")
    {
        SaveStateKind = kind ?? "unknown";
        var (label, colour) = SaveStateKind switch
        {
            "saved" => ("Saved locally", "CuiSuccessBrush"),
            "saving" => ("Saving…", "CuiAccentTextForegroundBrush"),
            "unsaved" => ("Unsaved changes", "Warning"),
            "failed" => ("Save failed", "Danger"),
            "recovered" => ("Recovered copy · save to keep changes", "Warning"),
            "none" => ("No presentation open", "TextMuted"),
            _ => ("Opening presentation…", "TextMuted")
        };
        var state = string.IsNullOrWhiteSpace(detail) ? label : $"{label} · {detail}";
        DocumentOmnibar.SetSaveState(SaveButton, SaveStateDot, "Save presentation", state, colour, SaveStateKind != "none");
    }

    public string SaveStateKind { get; private set; } = "unknown";
    public void SetBusy(bool busy)
    {
        var enabled = !busy;
        foreach (var button in new[] { SaveButton, AddSlideButton, DeleteSlideButton }) button.SetValue(HavenProperties.Enabled, enabled);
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
        DocumentOmnibar.ConfigureFeedback(button);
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
