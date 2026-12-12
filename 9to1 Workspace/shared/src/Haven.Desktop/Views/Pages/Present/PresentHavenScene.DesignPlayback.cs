using System.Globalization;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed partial class PresentHavenScene
{
    public event Action<string>? ThemePresetRequested;
    public event Action<PresentSlideSizePreset>? SlideSizePresetRequested;
    public event Action<double, double, bool>? SlideSizeCustomRequested;
    public event Action<Guid>? SlideLayoutRequested;
    public event Action<string>? SlideBackgroundRequested;
    public event Action<PresentTransitionKind>? TransitionKindRequested;
    public event Action<PresentEasingKind>? TransitionEasingRequested;
    public event Action<PresentMotionDirection>? TransitionDirectionRequested;
    public event Action<double>? TransitionDurationRequested;
    public event EventHandler? TransitionPreviewRequested;
    public event EventHandler? TransitionPreviewStopRequested;
    public event Action<Guid, string>? MasterBackgroundRequested;
    public event Action<Guid, string, double, double, double, double>? MasterPlaceholderRequested;
    public event Action<PresentAnimationEffect, PresentAnimationTrigger>? AddAnimationRequested;
    public event EventHandler? RemoveAnimationRequested;
    public event Action<bool>? SlideHiddenRequested;
    public event Action<bool, bool, double, double?>? MediaPlaybackRequested;
    public event Action<string>? AlternativeTextRequested;

    public Container DesignPlaybackControls { get; private set; } = null!;
    public Select ThemeSelect { get; private set; } = null!;
    public Select SlideSizeSelect { get; private set; } = null!;
    public Input SlideSizeWidthInput { get; private set; } = null!;
    public Input SlideSizeHeightInput { get; private set; } = null!;
    public Select LayoutSelect { get; private set; } = null!;
    public Select TransitionSelect { get; private set; } = null!;
    public Select TransitionEasingSelect { get; private set; } = null!;
    public Select TransitionDirectionSelect { get; private set; } = null!;
    public Input TransitionDurationInput { get; private set; } = null!;
    public HavenButton TransitionPreviewButton { get; private set; } = null!;
    public HavenButton LayoutGalleryButton { get; private set; } = null!;
    public HavenText LayoutMappingText { get; private set; } = null!;
    public Container LayoutGalleryPanel { get; private set; } = null!;
    private Guid? _pendingLayoutId;
    private string _currentLayoutName = string.Empty;
    public Select AnimationEffectSelect { get; private set; } = null!;
    public Select AnimationTriggerSelect { get; private set; } = null!;
    public Toggle HiddenSlideToggle { get; private set; } = null!;
    public Toggle MediaAutoPlayToggle { get; private set; } = null!;
    public Toggle MediaLoopToggle { get; private set; } = null!;
    public Input MediaStartInput { get; private set; } = null!;
    public Input MediaEndInput { get; private set; } = null!;
    public Input AlternativeTextInput { get; private set; } = null!;
    public HavenButton AddAnimationButton { get; private set; } = null!;
    public HavenButton RemoveAnimationButton { get; private set; } = null!;

    private Guid[] _designLayoutIds = [];

    private void BuildDesignPlaybackControls()
    {
        DesignPlaybackControls = new Container { Name = "Present.DesignPlayback", Layout = HavenLayout.Vertical };
        DesignPlaybackControls.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        DesignPlaybackControls.SetValue(HavenProperties.Gap, HavenLength.Px(7));
        InspectorPane.Add(DesignPlaybackControls);

        DesignPlaybackControls.Add(Caption("Design"));
        ThemeSelect = NewInspectorSelect("Present.Design.Theme", "Theme", ["Haven", "Aurora", "Midnight", "Paper"]);
        SlideSizeSelect = NewInspectorSelect("Present.Design.Size", "Slide size", Enum.GetNames<PresentSlideSizePreset>());
        LayoutSelect = NewInspectorSelect("Present.Design.Layout", "Slide layout", []);
        DesignPlaybackControls.Add(ThemeSelect);
        DesignPlaybackControls.Add(SlideSizeSelect);
        var customSizeRow = NewToolbar("Present.Design.CustomSize", 0);
        customSizeRow.Layout = HavenLayout.Wrap;
        SlideSizeWidthInput = NewInspectorInput("Present.Design.Size.Width", "Custom slide width in inches", "Width (in)");
        SlideSizeHeightInput = NewInspectorInput("Present.Design.Size.Height", "Custom slide height in inches", "Height (in)");
        customSizeRow.Add(SlideSizeWidthInput);
        customSizeRow.Add(SlideSizeHeightInput);
        var scaleButton = NewButton("Present.Design.Size.Scale", "Scale content");
        scaleButton.Accessibility.AccessibleName = "Apply custom slide size scaling content";
        var keepButton = NewButton("Present.Design.Size.Keep", "Keep object sizes");
        keepButton.Accessibility.AccessibleName = "Apply custom slide size keeping object sizes in inches";
        customSizeRow.Add(scaleButton);
        customSizeRow.Add(keepButton);
        DesignPlaybackControls.Add(customSizeRow);
        void ApplyCustomSize(bool scaleContent)
        {
            if (double.TryParse((SlideSizeWidthInput.Text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                && double.TryParse((SlideSizeHeightInput.Text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
                && double.IsFinite(w) && double.IsFinite(h) && w is >= 1 and <= 100 && h is >= 1 and <= 100)
                SlideSizeCustomRequested?.Invoke(w, h, scaleContent);
            else SetStatus("Slide size needs finite width and height from 1 to 100 inches. Your entries are kept.");
        }
        scaleButton.Invoked += (_, _) => ApplyCustomSize(true);
        keepButton.Invoked += (_, _) => ApplyCustomSize(false);
        DesignPlaybackControls.Add(LayoutSelect);

        var backgrounds = NewToolbar("Present.Design.Background", 0);
        // Wrap so all four presets stay reachable inside the docked panel
        // instead of scrolling off its right edge.
        backgrounds.Layout = HavenLayout.Wrap;
        backgrounds.Accessibility.AccessibleName = "Slide background presets";
        foreach (var preset in new[] { ("Theme", string.Empty), ("White", "#FFFFFF"), ("Warm", "#FFF7ED"), ("Dark", "#111827") })
        {
            var captured = preset;
            var button = NewButton("Present.Design.Background." + captured.Item1, captured.Item1);
            button.Invoked += (_, _) => SlideBackgroundRequested?.Invoke(captured.Item2);
            backgrounds.Add(button);
        }
        DesignPlaybackControls.Add(backgrounds);

        HiddenSlideToggle = new Toggle { Name = "Present.Design.HiddenSlide" };
        HiddenSlideToggle.Accessibility.AccessibleName = "Hide slide during presentation";
        HiddenSlideToggle.CheckedChanged += (_, _) => { if (!_suppressChanges) SlideHiddenRequested?.Invoke(HiddenSlideToggle.IsChecked); };
        DesignPlaybackControls.Add(HiddenSlideToggle);

        DesignPlaybackControls.Add(Caption("Transition"));
        TransitionSelect = NewInspectorSelect("Present.Transition.Kind", "Slide transition", Enum.GetNames<PresentTransitionKind>());
        TransitionEasingSelect = NewInspectorSelect("Present.Transition.Easing", "Transition easing", Enum.GetNames<PresentEasingKind>());
        TransitionDirectionSelect = NewInspectorSelect("Present.Transition.Direction", "Transition direction", Enum.GetNames<PresentMotionDirection>());
        TransitionDurationInput = new Input { Name = "Present.Transition.Duration", Placeholder = "Duration (s): 0 = instant" };
        TransitionDurationInput.Accessibility.AccessibleName = "Transition duration in seconds, zero is instantaneous";
        TransitionDurationInput.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        TransitionDurationInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(40));
        DesignPlaybackControls.Add(TransitionSelect);
        DesignPlaybackControls.Add(TransitionEasingSelect);
        DesignPlaybackControls.Add(TransitionDirectionSelect);
        DesignPlaybackControls.Add(TransitionDurationInput);
        var transitionActions = NewToolbar("Present.Transition.Actions", 0);
        transitionActions.Layout = HavenLayout.Wrap;
        TransitionPreviewButton = NewButton("Present.Transition.Preview", "Preview transition");
        TransitionPreviewButton.Accessibility.AccessibleName = "Preview transition on stage";
        var stopPreview = NewButton("Present.Transition.StopPreview", "Stop preview");
        transitionActions.Add(TransitionPreviewButton);
        transitionActions.Add(stopPreview);
        DesignPlaybackControls.Add(transitionActions);
        LayoutGalleryButton = NewButton("Present.Design.LayoutGallery", "Layout gallery…");
        LayoutGalleryButton.Accessibility.AccessibleName = "Open layout gallery";
        DesignPlaybackControls.Add(LayoutGalleryButton);
        LayoutMappingText = new HavenText { Name = "Present.Design.LayoutMapping", Level = TextLevel.Caption };
        LayoutMappingText.SetValue(HavenProperties.Foreground, "TextSecondary");
        DesignPlaybackControls.Add(LayoutMappingText);
        BuildLayoutGalleryPanel();
        TransitionPreviewButton.Invoked += (_, _) => TransitionPreviewRequested?.Invoke(this, EventArgs.Empty);
        stopPreview.Invoked += (_, _) => TransitionPreviewStopRequested?.Invoke(this, EventArgs.Empty);
        LayoutGalleryButton.Invoked += (_, _) => SetLayoutGalleryVisible(LayoutGalleryPanel.GetValue<HavenVisibility>(HavenProperties.Visibility) != HavenVisibility.Visible);

        DesignPlaybackControls.Add(Caption("Animations"));
        AnimationEffectSelect = NewInspectorSelect("Present.Animation.Effect", "Animation effect", Enum.GetNames<PresentAnimationEffect>());
        AnimationTriggerSelect = NewInspectorSelect("Present.Animation.Trigger", "Animation trigger", Enum.GetNames<PresentAnimationTrigger>());
        DesignPlaybackControls.Add(AnimationEffectSelect);
        DesignPlaybackControls.Add(AnimationTriggerSelect);
        var animationActions = NewToolbar("Present.Animation.Actions", 0);
        animationActions.Layout = HavenLayout.Wrap;
        AddAnimationButton = NewButton("Present.Animation.Add", "Add animation");
        RemoveAnimationButton = NewButton("Present.Animation.Remove", "Remove animations");
        animationActions.Add(AddAnimationButton);
        animationActions.Add(RemoveAnimationButton);
        DesignPlaybackControls.Add(animationActions);

        DesignPlaybackControls.Add(Caption("Accessibility & media"));
        AlternativeTextInput = new Input { Name = "Present.Accessibility.AltText", Placeholder = "Describe selected visual\u2026" };
        AlternativeTextInput.Accessibility.AccessibleName = "Alternative text for selected visual";
        AlternativeTextInput.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        AlternativeTextInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(40));
        DesignPlaybackControls.Add(AlternativeTextInput);

        var mediaToggles = NewToolbar("Present.Media.PlaybackToggles", 0);
        MediaAutoPlayToggle = new Toggle { Name = "Present.Media.AutoPlay" };
        MediaAutoPlayToggle.Accessibility.AccessibleName = "Autoplay selected media";
        MediaLoopToggle = new Toggle { Name = "Present.Media.Loop" };
        MediaLoopToggle.Accessibility.AccessibleName = "Loop selected media";
        mediaToggles.Add(MediaAutoPlayToggle);
        mediaToggles.Add(MediaLoopToggle);
        DesignPlaybackControls.Add(mediaToggles);
        var trim = NewToolbar("Present.Media.Trim", 0);
        trim.Layout = HavenLayout.Wrap;
        MediaStartInput = NewInspectorInput("Present.Media.Start", "Media start time in seconds", "Start s");
        MediaEndInput = NewInspectorInput("Present.Media.End", "Media end time in seconds", "End s");
        trim.Add(MediaStartInput); trim.Add(MediaEndInput); DesignPlaybackControls.Add(trim);

        // Keep the final inspector controls fully scrollable above the fixed bottom status row.
        var bottomSafeArea = new Container { Name = "Present.Inspector.BottomSafeArea" };
        bottomSafeArea.SetValue(HavenProperties.Height, HavenLength.Px(56));
        bottomSafeArea.SetValue(HavenProperties.MinHeight, HavenLength.Px(56));
        bottomSafeArea.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.None);
        DesignPlaybackControls.Add(bottomSafeArea);

        ThemeSelect.SelectionChanged += (_, _) => { if (!_suppressChanges && ThemeSelect.SelectedItem is { } value) ThemePresetRequested?.Invoke(value); };
        SlideSizeSelect.SelectionChanged += (_, _) =>
        {
            if (!_suppressChanges && SlideSizeSelect.SelectedItem is { } value && Enum.TryParse<PresentSlideSizePreset>(value, out var preset)) SlideSizePresetRequested?.Invoke(preset);
        };
        LayoutSelect.SelectionChanged += (_, _) =>
        {
            if (!_suppressChanges && LayoutSelect.SelectedIndex >= 0 && LayoutSelect.SelectedIndex < _designLayoutIds.Length) SlideLayoutRequested?.Invoke(_designLayoutIds[LayoutSelect.SelectedIndex]);
        };
        TransitionSelect.SelectionChanged += (_, _) =>
        {
            if (!_suppressChanges && TransitionSelect.SelectedItem is { } value && Enum.TryParse<PresentTransitionKind>(value, out var kind)) TransitionKindRequested?.Invoke(kind);
        };
        TransitionEasingSelect.SelectionChanged += (_, _) =>
        {
            if (!_suppressChanges && TransitionEasingSelect.SelectedItem is { } value && Enum.TryParse<PresentEasingKind>(value, out var easing)) TransitionEasingRequested?.Invoke(easing);
        };
        TransitionDirectionSelect.SelectionChanged += (_, _) =>
        {
            if (!_suppressChanges && TransitionDirectionSelect.SelectedItem is { } value && Enum.TryParse<PresentMotionDirection>(value, out var direction)) TransitionDirectionRequested?.Invoke(direction);
        };
        TransitionDurationInput.Invalidated += (_, _) =>
        {
            if (_suppressChanges) return;
            var token = (TransitionDurationInput.Text ?? string.Empty).Trim().TrimEnd('s').Trim();
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration)
                && double.IsFinite(duration) && duration >= 0 && duration <= 30)
            {
                TransitionDurationRequested?.Invoke(duration);
            }
            else SetStatus("Transition duration must be a finite number of seconds from 0 to 30; 0 is instantaneous. Your entry is kept.");
        };
        AddAnimationButton.Invoked += (_, _) =>
        {
            if (AnimationEffectSelect.SelectedItem is not { } effectText || AnimationTriggerSelect.SelectedItem is not { } triggerText) return;
            if (Enum.TryParse<PresentAnimationEffect>(effectText, out var effect) && Enum.TryParse<PresentAnimationTrigger>(triggerText, out var trigger)) AddAnimationRequested?.Invoke(effect, trigger);
        };
        RemoveAnimationButton.Invoked += (_, _) => RemoveAnimationRequested?.Invoke(this, EventArgs.Empty);
        AlternativeTextInput.Invalidated += (_, _) => { if (!_suppressChanges) AlternativeTextRequested?.Invoke(AlternativeTextInput.Text); };
        MediaAutoPlayToggle.CheckedChanged += (_, _) => EmitMediaPlaybackSettings();
        MediaLoopToggle.CheckedChanged += (_, _) => EmitMediaPlaybackSettings();
        MediaStartInput.Invalidated += (_, _) => EmitMediaPlaybackSettings();
        MediaEndInput.Invalidated += (_, _) => EmitMediaPlaybackSettings();
    }


    private Container? _layoutGalleryButtons;
    private HavenButton? _layoutApplyButton;
    private Container? _masterButtons;
    private HavenText? _masterInfoText;
    private Input? _masterXInput, _masterYInput, _masterWInput, _masterHInput;
    private Guid? _selectedMasterId;
    private string _selectedMasterRole = string.Empty;

    // s8.B.c.ii.3 layout gallery: named previews (buttons naming each layout,
    // checkmark on the current one). Browsing/focusing a layout commits
    // nothing; selecting one shows how the body placeholder maps; Apply
    // commits as one undoable change through the editor, Cancel retains.
    private void BuildLayoutGalleryPanel()
    {
        LayoutGalleryPanel = new Container { Name = "Present.Design.LayoutGalleryPanel", Layout = HavenLayout.Vertical };
        LayoutGalleryPanel.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        LayoutGalleryPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _layoutGalleryButtons = new Container { Name = "Present.Design.LayoutGallery.Choices", Layout = HavenLayout.Wrap };
        _layoutGalleryButtons.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        LayoutGalleryPanel.Add(_layoutGalleryButtons);
        var mastersHeading = new HavenText("Master") { Name = "Present.Design.MasterHeading", Level = TextLevel.Caption };
        mastersHeading.SetValue(HavenProperties.FontWeight, 650);
        LayoutGalleryPanel.Add(mastersHeading);
        _masterButtons = new Container { Name = "Present.Design.Masters", Layout = HavenLayout.Wrap };
        _masterButtons.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        LayoutGalleryPanel.Add(_masterButtons);
        var masterBackgrounds = NewToolbar("Present.Design.MasterBackgrounds", 0);
        foreach (var preset in new[] { ("Theme", string.Empty), ("White", "#FFFFFF"), ("Warm", "#FFF7ED"), ("Dark", "#111827") })
        {
            var captured = preset;
            var button = NewButton("Present.Design.MasterBackground." + captured.Item1, captured.Item1);
            button.Invoked += (_, _) => { if (_selectedMasterId is { } masterId) MasterBackgroundRequested?.Invoke(masterId, captured.Item2); };
            masterBackgrounds.Add(button);
        }
        LayoutGalleryPanel.Add(masterBackgrounds);
        _masterInfoText = new HavenText { Name = "Present.Design.MasterInfo", Level = TextLevel.Caption };
        _masterInfoText.SetValue(HavenProperties.Foreground, "TextSecondary");
        LayoutGalleryPanel.Add(_masterInfoText);
        var masterGeometry = NewToolbar("Present.Design.MasterGeometry", 0);
        _masterXInput = NewInspectorInput("Present.Design.Master.X", "Master placeholder X in inches", "X (in)");
        _masterYInput = NewInspectorInput("Present.Design.Master.Y", "Master placeholder Y in inches", "Y (in)");
        _masterWInput = NewInspectorInput("Present.Design.Master.Width", "Master placeholder width in inches", "Width (in)");
        _masterHInput = NewInspectorInput("Present.Design.Master.Height", "Master placeholder height in inches", "Height (in)");
        foreach (var input in new[] { _masterXInput, _masterYInput, _masterWInput, _masterHInput }) masterGeometry.Add(input);
        var applyMaster = NewButton("Present.Design.Master.ApplyPlaceholder", "Apply to inheriting layouts");
        applyMaster.Accessibility.AccessibleName = "Apply master placeholder geometry to inheriting layouts";
        masterGeometry.Add(applyMaster);
        LayoutGalleryPanel.Add(masterGeometry);
        applyMaster.Invoked += (_, _) =>
        {
            if (_selectedMasterId is not { } masterId || _selectedMasterRole.Length == 0) return;
            static double? Parse(Input? input) =>
                double.TryParse((input?.Text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value) ? value : null;
            if (Parse(_masterXInput) is { } x && Parse(_masterYInput) is { } y
                && Parse(_masterWInput) is { } w && Parse(_masterHInput) is { } h && w > 0 && h > 0)
                MasterPlaceholderRequested?.Invoke(masterId, _selectedMasterRole, x, y, w, h);
            else SetStatus("Master placeholder needs finite X/Y and positive width/height in inches. Your entries are kept.");
        };
        var footer = NewToolbar("Present.Design.LayoutGallery.Footer", 0);
        _layoutApplyButton = NewButton("Present.Design.LayoutGallery.Apply", "Apply layout");
        var cancel = NewButton("Present.Design.LayoutGallery.Cancel", "Cancel");
        _layoutApplyButton.Accessibility.AccessibleName = "Apply selected layout";
        footer.Add(_layoutApplyButton);
        footer.Add(cancel);
        LayoutGalleryPanel.Add(footer);
        DesignPlaybackControls.Add(LayoutGalleryPanel);
        _layoutApplyButton.Invoked += (_, _) =>
        {
            if (_pendingLayoutId is { } layoutId) SlideLayoutRequested?.Invoke(layoutId);
            _pendingLayoutId = null;
            SetLayoutGalleryVisible(false);
        };
        cancel.Invoked += (_, _) =>
        {
            _pendingLayoutId = null;
            LayoutMappingText.Content = string.Empty;
            SetLayoutGalleryVisible(false);
        };
    }

    public void SetLayoutGalleryVisible(bool visible)
    {
        if (LayoutGalleryPanel is null) return;
        LayoutGalleryPanel.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
    }

    private void RefreshLayoutGallery(PresentDocument document, PresentSlide slide)
    {
        if (_layoutGalleryButtons is null) return;
        foreach (var child in _layoutGalleryButtons.Children.ToArray()) _layoutGalleryButtons.Remove(child);
        _pendingLayoutId = null;
        foreach (var layout in document.Layouts)
        {
            var captured = layout;
            var isCurrent = slide.LayoutId == captured.Id;
            var button = NewButton($"Present.Design.Layout.{captured.Id:N}", (isCurrent ? "✓ " : string.Empty) + captured.Name);
            button.Accessibility.AccessibleName = $"Layout {captured.Name}{(isCurrent ? ", current" : string.Empty)}";
            button.SetState(HavenElementState.Selected, isCurrent);
            button.Invoked += (_, _) =>
            {
                _pendingLayoutId = captured.Id;
                var body = captured.Placeholders.FirstOrDefault(value => value.Kind == PresentPlaceholderKind.Body);
                LayoutMappingText.Content = body is null
                    ? $"{captured.Name}: no body placeholder; existing objects stay as independent objects."
                    : $"{captured.Name}: body text moves to the new body placeholder; other objects stay as independent objects.";
            };
            _layoutGalleryButtons.Add(button);
        }
        if (_layoutApplyButton is not null)
            _layoutApplyButton.SetValue(HavenProperties.Enabled, _pendingLayoutId is not null);
        if (!string.IsNullOrEmpty(_currentLayoutName))
            LayoutMappingText.Content = $"Current layout: {_currentLayoutName}";
        RefreshMasters(document, slide);
    }


    private void RefreshMasters(PresentDocument document, PresentSlide slide)
    {
        if (_masterButtons is null) return;
        foreach (var child in _masterButtons.Children.ToArray()) _masterButtons.Remove(child);
        var slideMasterId = slide.LayoutId is { } layoutId
            ? document.Layouts.FirstOrDefault(layout => layout.Id == layoutId)?.MasterId
            : null;
        _selectedMasterId ??= slideMasterId;
        if (_selectedMasterId is not { } selectedId || document.Masters.All(master => master.Id != selectedId))
            _selectedMasterId = slideMasterId;
        foreach (var master in document.Masters)
        {
            var captured = master;
            var isCurrent = slideMasterId == captured.Id;
            var button = NewButton($"Present.Design.Master.{captured.Id:N}", (isCurrent ? "✓ " : string.Empty) + captured.Name);
            button.Accessibility.AccessibleName = $"Master {captured.Name}{(isCurrent ? ", current" : string.Empty)}";
            button.SetState(HavenElementState.Selected, _selectedMasterId == captured.Id);
            button.Invoked += (_, _) =>
            {
                _selectedMasterId = captured.Id;
                RefreshMasters(document, slide);
            };
            _masterButtons.Add(button);
        }
        if (_selectedMasterId is { } chosenId && document.Masters.FirstOrDefault(item => item.Id == chosenId) is { } chosenMaster)
        {
            var layoutIds = document.Layouts.Where(layout => layout.MasterId == chosenId).Select(layout => layout.Id).ToHashSet();
            var inheriting = document.Slides.Count(item => item.LayoutId is { } id && layoutIds.Contains(id)
                && item.Background.Kind == PresentBackgroundKind.Theme);
            if (_masterInfoText is not null)
                _masterInfoText.Content = $"{chosenMaster.Name}: {inheriting} slide(s) inherit its background; explicit slide backgrounds are overrides.";
            var placeholder = chosenMaster.Placeholders.FirstOrDefault();
            _selectedMasterRole = placeholder?.Role ?? string.Empty;
            if (placeholder is not null && _masterXInput is not null)
            {
                _suppressChanges = true;
                try
                {
                    _masterXInput.Text = (placeholder.X * document.SlideSize.WidthInches).ToString("0.###", CultureInfo.InvariantCulture);
                    _masterYInput!.Text = (placeholder.Y * document.SlideSize.HeightInches).ToString("0.###", CultureInfo.InvariantCulture);
                    _masterWInput!.Text = (placeholder.Width * document.SlideSize.WidthInches).ToString("0.###", CultureInfo.InvariantCulture);
                    _masterHInput!.Text = (placeholder.Height * document.SlideSize.HeightInches).ToString("0.###", CultureInfo.InvariantCulture);
                }
                finally { _suppressChanges = false; }
            }
        }
    }

    private void SetDesignPlaybackDocument(PresentDocument document, PresentSlide slide, IReadOnlyList<PresentElement> selectedElements)
    {
        var oldSuppress = _suppressChanges;
        _suppressChanges = true;
        try
        {
            ThemeSelect.SelectedIndex = Math.Max(0, Array.FindIndex(ThemeSelect.Items.ToArray(), item => item.Equals(document.Theme.Name, StringComparison.OrdinalIgnoreCase)));
            SlideSizeSelect.SelectedIndex = Array.IndexOf(Enum.GetNames<PresentSlideSizePreset>(), document.SlideSize.Preset.ToString());
            SlideSizeWidthInput.Text = document.SlideSize.WidthInches.ToString("0.###", CultureInfo.InvariantCulture);
            SlideSizeHeightInput.Text = document.SlideSize.HeightInches.ToString("0.###", CultureInfo.InvariantCulture);
            _designLayoutIds = document.Layouts.Select(layout => layout.Id).ToArray();
            LayoutSelect.Items = document.Layouts.Select(layout => layout.Name).ToArray();
            LayoutSelect.SelectedIndex = slide.LayoutId is { } layoutId ? Array.IndexOf(_designLayoutIds, layoutId) : -1;
            HiddenSlideToggle.IsChecked = slide.Hidden;
            TransitionSelect.SelectedIndex = (int)slide.Transition.Kind;
            TransitionEasingSelect.SelectedIndex = (int)slide.Transition.Easing;
            TransitionDirectionSelect.SelectedIndex = (int)slide.Transition.Direction;
            TransitionDurationInput.Text = slide.Transition.DurationSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            _currentLayoutName = slide.LayoutId is { } currentLayoutId
                ? document.Layouts.FirstOrDefault(layout => layout.Id == currentLayoutId)?.Name ?? string.Empty
                : string.Empty;
            RefreshLayoutGallery(document, slide);
            if (AnimationEffectSelect.SelectedIndex < 0) AnimationEffectSelect.SelectedIndex = (int)PresentAnimationEffect.Fade;
            if (AnimationTriggerSelect.SelectedIndex < 0) AnimationTriggerSelect.SelectedIndex = (int)PresentAnimationTrigger.OnClick;

            var visual = selectedElements.Count == 1 && selectedElements[0].Kind is PresentElementKind.Image or PresentElementKind.Media or PresentElementKind.Shape ? selectedElements[0] : null;
            AlternativeTextInput.Text = visual?.AlternativeText ?? string.Empty;
            AlternativeTextInput.SetValue(HavenProperties.Enabled, visual is not null);

            var media = selectedElements.Count == 1 && selectedElements[0].Kind == PresentElementKind.Media ? selectedElements[0] : null;
            MediaAutoPlayToggle.IsChecked = media?.Media.AutoPlay == true;
            MediaLoopToggle.IsChecked = media?.Media.Loop == true;
            MediaStartInput.Text = media is null ? string.Empty : media.Media.StartSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            MediaEndInput.Text = media?.Media.EndSeconds?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty;
            foreach (var control in new HavenElement[] { MediaAutoPlayToggle, MediaLoopToggle, MediaStartInput, MediaEndInput }) control.SetValue(HavenProperties.Enabled, media is not null);
            AddAnimationButton.SetValue(HavenProperties.Enabled, selectedElements.Count > 0);
            RemoveAnimationButton.SetValue(HavenProperties.Enabled, selectedElements.Any(element => slide.Animations.Any(cue => cue.TargetElementId == element.Id)));
        }
        finally
        {
            _suppressChanges = oldSuppress;
        }
    }

    private void EmitMediaPlaybackSettings()
    {
        if (_suppressChanges) return;
        _ = double.TryParse(MediaStartInput.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var start);
        double? end = double.TryParse(MediaEndInput.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedEnd) ? parsedEnd : null;
        MediaPlaybackRequested?.Invoke(MediaAutoPlayToggle.IsChecked, MediaLoopToggle.IsChecked, Math.Max(0, start), end);
    }

    private static Select NewInspectorSelect(string name, string accessibleName, IReadOnlyList<string> items)
    {
        var select = new Select { Name = name, Items = items };
        select.Accessibility.AccessibleName = accessibleName;
        select.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        select.SetValue(HavenProperties.MinHeight, HavenLength.Px(40));
        return select;
    }

    private static Input NewInspectorInput(string name, string accessibleName, string placeholder)
    {
        var input = new Input { Name = name, Placeholder = placeholder };
        input.Accessibility.AccessibleName = accessibleName;
        input.SetValue(HavenProperties.Width, HavenLength.Px(105));
        input.SetValue(HavenProperties.MinHeight, HavenLength.Px(40));
        return input;
    }

    private static int NearestIndex(IReadOnlyList<double> values, double target)
    {
        var best = 0; var distance = double.MaxValue;
        for (var index = 0; index < values.Count; index++)
        {
            var candidate = Math.Abs(values[index] - target);
            if (candidate >= distance) continue;
            distance = candidate; best = index;
        }
        return best;
    }
}
