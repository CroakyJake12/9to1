using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed partial class PresentHavenScene
{
    private static readonly JsonSerializerOptions PresenterJson = new(JsonSerializerDefaults.Web);

    public event EventHandler? PlaybackPreviousRequested;
    public event EventHandler? PlaybackAdvanceRequested;
    public event EventHandler? PlaybackExitRequested;
    // s8.B.c.vi.2/vi.5: Pause freezes timed progression and the session clock.
    public event EventHandler? PlaybackPauseRequested;
    // s8.B.c.vi.3: the slide-counter chooser requests a stable slide identity.
    public event Action<Guid>? PlaybackGoToRequested;
    public event EventHandler? PresenterClearInkRequested;
    public event EventHandler? PresenterSaveInkRequested;

    public Container PresenterHost { get; private set; } = null!;
    public PresentSlideCanvas PresenterCanvas { get; private set; } = null!;
    public PresentSlideCanvas PresenterNextCanvas { get; private set; } = null!;
    public HavenText PresenterStatus { get; private set; } = null!;
    public HavenText PresenterNotes { get; private set; } = null!;
    public HavenText PresenterTitleText { get; private set; } = null!;
    public HavenButton PresenterPreviousButton { get; private set; } = null!;
    public HavenButton PresenterAdvanceButton { get; private set; } = null!;
    public HavenButton PresenterExitButton { get; private set; } = null!;
    public HavenButton PresenterCounterButton { get; private set; } = null!;
    public HavenButton PresenterPointerButton { get; private set; } = null!;
    public HavenButton PresenterInkButton { get; private set; } = null!;
    public HavenButton PresenterPauseButton { get; private set; } = null!;

    private bool _presenterPointerActive;
    private bool _presenterInkActive;
    // Presentation/transition preview owns the actual mounted stage while
    // visible. Record only the final breakpoint; authoring reparent and
    // remembered drawer state settle when the owner really returns to editing.
    private bool? _presenterPendingNarrowLayout;
    private bool _restoreExportAfterPresenter;
    private Container _presenterNotesViewport = null!;
    private Guid? _presenterNoteSlideId;
    private bool IsPrivatePresenterDisplayed => PresenterHost is not null && WorkspaceHost is not null &&
        PresenterHost.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Visible &&
        WorkspaceHost.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Visible;
    private IReadOnlyList<PresentSlide> _presenterSlides = [];
    public bool PresenterPointerActive => _presenterPointerActive;
    public bool PresenterInkActive => _presenterInkActive;

    private void BuildPresenterControls()
    {
        // s8.B.c.vi.2 private presenter layout: title + Private display at the
        // top left, connection state + End at the top right, a large audience
        // preview with its transport beneath it on the left, and Next slide,
        // private Slide Notes and elapsed time in the right column. Notes and
        // controls live only in this host, never in the audience canvas.
        PresenterHost = new Container { Name = "Present.Playback.Host", Layout = HavenLayout.Grid, Columns = "1fr 300px", Rows = "48px 1fr Auto" };
        PresenterHost.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        PresenterHost.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        PresenterHost.SetValue(HavenProperties.MinHeight, HavenLength.Px(360));
        PresenterHost.SetValue(HavenProperties.Background, "SurfaceRaised");
        PresenterHost.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));
        PresenterHost.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px"));
        PresenterHost.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        PresenterHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        PresenterHost.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.ChildrenOnly);
        // Leaf canvases measure to the full available height, inflating the
        // fraction rows; Responsive constrains those tracks to the host so
        // the transport row and side notes stay inside the presenter surface.
        PresenterHost.SetValue(HavenProperties.Responsive, true);

        var header = new Container { Name = "Present.Playback.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto Auto", Rows = "Auto" };
        // Span both host columns so connection state + End sit at the far right.
        header.SetValue(HavenProperties.ColumnSpan, 2);
        header.SetValue(HavenProperties.Height, HavenLength.Px(48));
        header.SetValue(HavenProperties.MinHeight, HavenLength.Px(48));
        PresenterTitleText = new HavenText("Private display") { Name = "Present.Playback.Title", Level = TextLevel.H4 };
        PresenterTitleText.Accessibility.AccessibleName = "Presentation title and private display";
        header.Add(PresenterTitleText);
        var connection = new HavenText("Private display only") { Name = "Present.Playback.Connection", Level = TextLevel.Caption };
        connection.Accessibility.AccessibleName = "Audience connection state";
        connection.SetValue(HavenProperties.Column, 1);
        connection.SetValue(HavenProperties.Foreground, "TextSecondary");
        connection.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        header.Add(connection);
        PresenterExitButton = NewButton("Present.Playback.Exit", "End presentation");
        PresenterExitButton.SetValue(HavenProperties.Column, 2);
        header.Add(PresenterExitButton);
        PresenterHost.Add(header);

        // The private audience preview occupies the bounded fraction row;
        // the real transport has its own Auto row below it. The former
        // Overlay docked controls over the paper when available height fell
        // (including the measured shared Ask AI clearance). A responsive
        // leaf fits the resolved grid slot directly, without an oversized
        // intermediary or a minimum paper height pushing into transport.
        PresenterCanvas = new PresentSlideCanvas { Name = "Present.Playback.Canvas", ShowEditorFrame = false, IsPresenterSurface = true };
        PresenterCanvas.SetValue(HavenProperties.Row, 1);
        PresenterCanvas.SetValue(HavenProperties.Responsive, true);
        PresenterCanvas.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        PresenterCanvas.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.None);
        PresenterHost.Add(PresenterCanvas);

        var controls = NewToolbar("Present.Playback.Controls", 2);
        // Wrap rather than scroll-clip: at presenter widths the eight
        // transport actions exceed the audience column, and the last ones
        // (Clear ink / Save ink to slide) must stay visible and reachable.
        controls.Layout = HavenLayout.Wrap;
        controls.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        controls.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.End);
        controls.SetValue(HavenProperties.MinHeight, HavenLength.Px(48));
        PresenterPreviousButton = NewButton("Present.Playback.Previous", "Previous slide");
        PresenterAdvanceButton = NewButton("Present.Playback.Advance", "Next slide");
        PresenterAdvanceButton.Variant = ButtonVariant.Primary;
        PresenterCounterButton = NewButton("Present.Playback.Counter", "1 / 1");
        PresenterCounterButton.Accessibility.AccessibleName = "Choose slide";
        PresenterPointerButton = NewButton("Present.Playback.Pointer", "Pointer");
        PresenterPointerButton.Accessibility.AccessibleName = "Presenter pointer";
        PresenterInkButton = NewButton("Present.Playback.Ink", "Live ink");
        PresenterInkButton.Accessibility.AccessibleName = "Live ink";
        PresenterPauseButton = NewButton("Present.Playback.Pause", "Pause");
        PresenterPauseButton.Accessibility.AccessibleName = "Pause presentation";
        controls.Add(PresenterPreviousButton);
        controls.Add(PresenterCounterButton);
        controls.Add(PresenterAdvanceButton);
        controls.Add(PresenterPointerButton);
        controls.Add(PresenterInkButton);
        controls.Add(PresenterPauseButton);
        var clearInk = NewButton("Present.Playback.ClearInk", "Clear ink");
        clearInk.Accessibility.AccessibleName = "Clear live ink on the current slide";
        clearInk.Invoked += (_, _) => PresenterClearInkRequested?.Invoke(this, EventArgs.Empty);
        controls.Add(clearInk);
        var saveInk = NewButton("Present.Playback.SaveInk", "Save ink to slide");
        saveInk.Accessibility.AccessibleName = "Save live ink strokes on this slide as editable objects";
        saveInk.Invoked += (_, _) => PresenterSaveInkRequested?.Invoke(this, EventArgs.Empty);
        controls.Add(saveInk);
        PresenterHost.Add(controls);

        // Retain intrinsic labels, next-preview and status; only private notes
        // scroll in the bounded fraction row when a long note needs more room.
        var side = new Container
        {
            Name = "Present.Playback.Side", Layout = HavenLayout.Grid, Columns = "1fr",
            Rows = "Auto Auto Auto 1fr Auto", GridTrackExtent = HavenGridTrackExtent.Viewport
        };
        side.SetValue(HavenProperties.Row, 1);
        side.SetValue(HavenProperties.Column, 1);
        // Explicit width matches the 300px host track: without it this 1fr-grid
        // container desires the full available width, EnsureSpans then expands
        // the fixed track to full width and starves the audience column to 0.
        side.SetValue(HavenProperties.Width, HavenLength.Px(300));
        side.SetValue(HavenProperties.Responsive, true);
        // The wrapped transport can reduce the final sibling track after
        // provisional measure; keep the status in the actual Side slot.
        // Only the retained notes child scrolls, not the whole side grid.
        side.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        side.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        var nextLabel = new HavenText("Next slide") { Name = "Present.Playback.NextLabel", Level = TextLevel.Caption };
        nextLabel.SetValue(HavenProperties.FontWeight, 650);
        side.Add(nextLabel);
        PresenterNextCanvas = new PresentSlideCanvas { Name = "Present.Playback.NextCanvas", ShowEditorFrame = false };
        PresenterNextCanvas.SetValue(HavenProperties.Row, 1);
        // Explicit preview size: a leaf canvas with no size measures to the
        // full available width/height, which would inflate the side column's
        // desired size and (via EnsureSpans) expand the fixed 300px track to
        // full width, starving the audience column to zero. The canvas
        // letterboxes the slide into these bounds.
        PresenterNextCanvas.SetValue(HavenProperties.Width, HavenLength.Px(300));
        PresenterNextCanvas.SetValue(HavenProperties.Height, HavenLength.Px(180));
        // The canvas's ordinary editor minimum is 420px, which overrides an
        // explicit 180px preview and starves the note/status tracks at compact
        // heights. This real preview is bounded by its own resolved slot.
        PresenterNextCanvas.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        PresenterNextCanvas.SetValue(HavenProperties.Responsive, true);
        PresenterNextCanvas.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.None);
        side.Add(PresenterNextCanvas);
        var notesLabel = new HavenText("Slide Notes") { Name = "Present.Playback.NotesLabel", Level = TextLevel.Caption };
        notesLabel.SetValue(HavenProperties.Row, 2);
        notesLabel.SetValue(HavenProperties.FontWeight, 650);
        side.Add(notesLabel);
        _presenterNotesViewport = new Container { Name = "Present.Playback.NotesViewport", Layout = HavenLayout.Vertical };
        _presenterNotesViewport.SetValue(HavenProperties.Row, 3);
        _presenterNotesViewport.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        _presenterNotesViewport.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        _presenterNotesViewport.SetValue(HavenProperties.Responsive, true);
        _presenterNotesViewport.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        _presenterNotesViewport.SetValue(HavenProperties.Clip, true);
        _presenterNotesViewport.Accessibility.AccessibleName = "Private speaker notes";
        PresenterNotes = new HavenText { Name = "Present.Playback.Notes", Level = TextLevel.Caption };
        PresenterNotes.Accessibility.AccessibleName = "Slide Notes, private to presenter";
        PresenterNotes.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        PresenterNotes.SetValue(HavenProperties.Foreground, "TextSecondary");
        _presenterNotesViewport.Add(PresenterNotes);
        side.Add(_presenterNotesViewport);
        PresenterStatus = new HavenText { Name = "Present.Playback.Status", Level = TextLevel.Caption };
        PresenterStatus.Accessibility.AccessibleName = "Presentation playback status, elapsed time and audience privacy";
        PresenterStatus.SetValue(HavenProperties.Row, 4);
        PresenterStatus.SetValue(HavenProperties.Foreground, "TextSecondary");
        side.Add(PresenterStatus);
        PresenterHost.Add(side);

        var privacy = new HavenText("Your notes are visible only on this display.") { Name = "Present.Playback.Privacy", Level = TextLevel.Caption };
        privacy.SetValue(HavenProperties.Row, 2);
        privacy.SetValue(HavenProperties.Column, 1);
        privacy.SetValue(HavenProperties.Foreground, "TextSecondary");
        PresenterHost.Add(privacy);

        PresenterCanvas.PresenterEscapeRequested += (_, _) => PlaybackExitRequested?.Invoke(this, EventArgs.Empty);
        PresenterPreviousButton.Invoked += (_, _) => PlaybackPreviousRequested?.Invoke(this, EventArgs.Empty);
        PresenterAdvanceButton.Invoked += (_, _) => PlaybackAdvanceRequested?.Invoke(this, EventArgs.Empty);
        PresenterExitButton.Invoked += (_, _) => PlaybackExitRequested?.Invoke(this, EventArgs.Empty);
        PresenterPauseButton.Invoked += (_, _) => PlaybackPauseRequested?.Invoke(this, EventArgs.Empty);
        PresenterCounterButton.Invoked += (_, _) => ShowPresenterSlideChooser(PresenterCounterButton);
        PresenterPointerButton.Invoked += (_, _) => SetPresenterMode(pointer: !_presenterPointerActive, ink: false);
        PresenterInkButton.Invoked += (_, _) => SetPresenterMode(pointer: false, ink: !_presenterInkActive);
    }

    // s8.B.c.vi.4: Pointer and Live ink are mutually exclusive transient modes.
    private void SetPresenterMode(bool pointer, bool ink)
    {
        _presenterPointerActive = pointer && !ink;
        _presenterInkActive = ink && !_presenterPointerActive;
        PresenterCanvas.SetPresenterToolMode(_presenterPointerActive
            ? PresentSlideCanvas.PresenterToolMode.Pointer
            : _presenterInkActive ? PresentSlideCanvas.PresenterToolMode.Ink : PresentSlideCanvas.PresenterToolMode.None);
        PresenterCanvas.SetValue(HavenProperties.PointerEvents,
            _presenterPointerActive || _presenterInkActive ? HavenPointerEvents.Auto : HavenPointerEvents.None);
        PresenterPointerButton.SetState(HavenElementState.Selected, _presenterPointerActive);
        PresenterInkButton.SetState(HavenElementState.Selected, _presenterInkActive);
        PresenterPointerButton.Accessibility.AccessibleName = _presenterPointerActive ? "Presenter pointer on" : "Presenter pointer";
        PresenterInkButton.Accessibility.AccessibleName = _presenterInkActive ? "Live ink on" : "Live ink";
    }

    internal void ShowPendingPresenterInk(Guid slideId, bool current)
    {
        ShowWorkspacePopup(PresenterExitButton, "Unsaved live ink",
        [
            current
                ? new PopupMenuItem("Save ink to this slide", () => PresenterSaveInkRequested?.Invoke(this, EventArgs.Empty))
                : new PopupMenuItem("Review slide with ink", () => PlaybackGoToRequested?.Invoke(slideId)),
            new PopupMenuItem("Return to presentation", () => _workspacePopup?.Dismiss()),
            new PopupMenuItem("Discard all live ink and end", () =>
            {
                PresenterCanvas.ClearSessionInk(null);
                PlaybackExitRequested?.Invoke(this, EventArgs.Empty);
            }, Destructive: true)
        ]);
    }

    private void ShowPresenterSlideChooser(HavenButton anchor)
    {
        if (_presenterSlides.Count == 0) return;
        var items = _presenterSlides.Select((slide, index) =>
            new PopupMenuItem($"Slide {index + 1}: {(string.IsNullOrWhiteSpace(slide.Title) ? "Untitled slide" : slide.Title.Trim())}",
                () => PlaybackGoToRequested?.Invoke(slide.Id))).ToArray();
        ShowWorkspacePopup(anchor, "Choose slide", items);
    }

    public void SetPresenterVisible(bool visible)
    {
        var wasVisible = PresenterHost.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Visible;
        if (visible && !wasVisible)
        {
            // Export is a sibling overlay of the authored canvas, so a private
            // presenter must explicitly suspend it. Capture once per actual
            // entry, not on each timer, animation or slide frame.
            _restoreExportAfterPresenter = ExportPanel is not null &&
                ExportPanel.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Visible;
            if (_restoreExportAfterPresenter)
            {
                ExportScopeSelect.IsExpanded = false;
                ExportFormatSelect.IsExpanded = false;
                ExportPanel!.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            }
        }
        PresenterHost.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        SlideCanvas.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Collapsed : HavenVisibility.Visible);
        if (visible)
        {
            // The presenter surface replaces the authoring chrome and panels;
            // restoring on exit returns each panel to its remembered state so
            // the captured authoring view (slide, selection, open panels) is
            // intact for the return journey (s8.B.c.vi.1/vi.7).
            if (EditorChrome is not null) EditorChrome.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            if (SlideRail is not null) SlideRail.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            if (NotesPane is not null) NotesPane.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            if (StatusBar is not null) StatusBar.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            if (InspectorPane is not null) InspectorPane.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            if (WorkspaceHost is not null) WorkspaceHost.Columns = "0px 1fr 0px";
        }
        else
        {
            SetPresenterMode(pointer: false, ink: false);
            _presenterNoteSlideId = null;
            // The presenter is no longer visible. Apply only the latest
            // deferred breakpoint using the ordinary authoring transition;
            // intermediate playback resizes never change remembered drawers.
            var pendingLayout = _presenterPendingNarrowLayout;
            _presenterPendingNarrowLayout = null;
            if (pendingLayout is { } narrow) ApplyNarrowLayout(narrow);
            if (EditorChrome is not null) EditorChrome.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
            if (SlideRail is not null) SlideRail.SetValue(HavenProperties.Visibility, _slideRailVisible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            if (InspectorPane is not null) InspectorPane.SetValue(HavenProperties.Visibility, _inspectorVisible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            if (NotesPane is not null) NotesPane.SetValue(HavenProperties.Visibility, _notesVisible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            if (StatusBar is not null) StatusBar.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
            ApplyWorkspaceColumns();
            if (wasVisible)
            {
                // Restore the same retained controls, including range, report
                // and body scroll, rather than reopening/resetting the editor.
                if (!_disposed && _restoreExportAfterPresenter && ExportPanel is not null &&
                    WorkspaceHost.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Visible)
                    ExportPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
                _restoreExportAfterPresenter = false;
            }
        }
    }

    public void SetPresenterFrame(PresentDocument document, PresentPlaybackFrame frame)
    {
        var playbackSlide = BuildPlaybackSlide(frame);
        PresenterCanvas.SetSlide(document, playbackSlide, Array.Empty<Guid>());
        // Next-slide preview (private): the following non-hidden slide, if any.
        _presenterSlides = document.Slides.Where(slide => !slide.Hidden).ToArray();
        var currentIndex = Array.FindIndex(_presenterSlides.ToArray(), slide => slide.Id == frame.Slide.Id);
        var hasNext = currentIndex >= 0 && currentIndex + 1 < _presenterSlides.Count;
        PresenterNextCanvas.SetValue(HavenProperties.Visibility, hasNext ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        if (hasNext)
        {
            var next = JsonSerializer.Deserialize<PresentSlide>(
                JsonSerializer.Serialize(_presenterSlides[currentIndex + 1], PresenterJson), PresenterJson)!;
            PresenterNextCanvas.SetSlide(document, next, Array.Empty<Guid>());
        }
        var totalAnimations = frame.Slide.Animations.Count;
        var transition = frame.Slide.Transition;
        PresenterTitleText.Content = $"{(string.IsNullOrWhiteSpace(document.Title) ? "Presentation" : document.Title.Trim())} · Private display";
        PresenterCounterButton.Content = $"{frame.SlideNumber} / {frame.SlideCount}";
        PresenterStatus.Content = $"Slide {frame.SlideNumber} of {frame.SlideCount} · {(int)frame.Elapsed.TotalMinutes:00}:{frame.Elapsed.Seconds:00} · reveal {frame.AnimationStep}/{totalAnimations} · {transition.Kind} {transition.DurationSeconds:0.##}s{(frame.IsPaused ? " · Paused" : string.Empty)}";
        // Do not reset the reader's scroll on animation, pause, timing or
        // resize; only a genuinely different slide/session starts at the top.
        if (_presenterNoteSlideId != frame.Slide.Id)
        {
            _presenterNoteSlideId = frame.Slide.Id;
            _presenterNotesViewport.ScrollY = 0;
        }
        PresenterNotes.Content = string.IsNullOrWhiteSpace(frame.SpeakerNotes) ? "No speaker notes" : frame.SpeakerNotes;
        PresenterPreviousButton.SetValue(HavenProperties.Enabled, frame.SlideNumber > 1);
        PresenterAdvanceButton.Content = frame.SlideNumber == frame.SlideCount && frame.AnimationStep >= totalAnimations ? "End presentation" : "Next slide";
        PresenterPauseButton.Content = frame.IsPaused ? "Resume" : "Pause";
        PresenterPauseButton.Accessibility.AccessibleName = frame.IsPaused ? "Resume presentation" : "Pause presentation";
        PresenterPauseButton.SetState(HavenElementState.Selected, frame.IsPaused);
        SetPresenterVisible(true);
    }

    private static PresentSlide BuildPlaybackSlide(PresentPlaybackFrame frame)
    {
        var clone = JsonSerializer.Deserialize<PresentSlide>(JsonSerializer.Serialize(frame.Slide, PresenterJson), PresenterJson)
            ?? throw new InvalidDataException("Presentation slide could not be prepared for playback.");
        var animatedTargets = frame.Slide.Animations.Select(cue => cue.TargetElementId).ToHashSet();
        if (animatedTargets.Count == 0) return clone;
        var revealedTargets = frame.ActiveAnimations.Select(cue => cue.TargetElementId).ToHashSet();
        clone.Elements.RemoveAll(element => animatedTargets.Contains(element.Id) && !revealedTargets.Contains(element.Id));
        return clone;
    }
}
