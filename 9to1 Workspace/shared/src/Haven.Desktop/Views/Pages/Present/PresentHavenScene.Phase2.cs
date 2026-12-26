using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed partial class PresentHavenScene
{
    public event EventHandler? ImportRequested;
    public event EventHandler? PresentRequested;
    public event EventHandler? PresentFromBeginningRequested;
    public event EventHandler? PresentLastSavedRequested;
    public event EventHandler? UndoRequested;
    public event EventHandler? RedoRequested;
    public event EventHandler? DuplicateSlideRequested;
    public event EventHandler? MoveSlideEarlierRequested;
    public event EventHandler? MoveSlideLaterRequested;
    public event EventHandler? AddTextRequested;
    public event EventHandler? AddShapeRequested;
    public event Action<string>? ShapePresetRequested;
    public event Action<string, string>? EquationInsertRequested;
    public event EventHandler? CopyRequested;
    public event EventHandler? PasteRequested;
    public event EventHandler? DeleteObjectRequested;
    public event EventHandler? GroupRequested;
    public event EventHandler? UngroupRequested;
    public event EventHandler? BringForwardRequested;
    public event EventHandler? SendBackwardRequested;
    public event EventHandler? CutRequested;
    public event EventHandler? DuplicateObjectRequested;
    public event EventHandler? SelectAllObjectsRequested;
    public event EventHandler? UnderlineRequested;
    public event EventHandler? SkipSlideRequested;
    public event EventHandler? SaveCopyRequested;
    public event EventHandler? VersionHistoryRequested;
    public event Action<IReadOnlyList<int>>? SlidesSelectionChanged;
    public event Action<IReadOnlyList<int>, int>? SlidesReorderRequested;
    // s8.B.c.ii.7 precise inspector (inches for X/Y/W/H, degrees, opacity 0-1).
    public event Action<double?, double?, double?, double?, double?>? PreciseGeometryRequested;
    public event Action<double>? PreciseOpacityRequested;
    // s8.B.c.ii.8 Layers visibility/lock for the named object.
    public event Action<Guid, bool>? ElementVisibilityRequested;
    public event Action<Guid, bool>? ElementLockRequested;
    public event EventHandler? AutoFitRequested;
    public event Action<string>? OverflowActionRequested;
    public event Action<string>? ActionNodeAddRequested;
    public event Action<Guid, Guid>? ActionConnectRequested;
    public event Action<Guid>? ActionNodeDeleteRequested;
    public event Action<Guid, double>? ActionNodeDurationRequested;
    public event Action<Guid, Guid?>? ActionNodeTargetSlideRequested;
    public event EventHandler? BuildTransitionActionsRequested;
    public event EventHandler? ActionsPreviewRequested;
    public event Action<string>? VariantCreateRequested;
    public event Action<Guid>? VariantSwitchRequested;
    public event Action<Guid>? VariantDuplicateRequested;
    public event Action<Guid>? VariantArchiveRequested;
    public event Action<Guid, Guid>? VariantCompareRequested;
    public event Action<Guid, Guid, IReadOnlyCollection<Guid>, IReadOnlyDictionary<Guid, PresentMergeResolution>>? VariantMergeRequested;
    public event EventHandler? BringFrontRequested;
    public event EventHandler? SendBackRequested;
    public event EventHandler? BoldRequested;
    public event EventHandler? ItalicRequested;
    public event EventHandler? MoveObjectLeftRequested;
    public event EventHandler? MoveObjectRightRequested;
    public event EventHandler? MoveObjectUpRequested;
    public event EventHandler? MoveObjectDownRequested;
    public event EventHandler? GrowObjectRequested;
    public event EventHandler? ShrinkObjectRequested;
    public event EventHandler? RotateLeftRequested;
    public event EventHandler? RotateRightRequested;
    public event EventHandler? AlignLeftRequested;
    public event EventHandler? AlignCenterRequested;
    public event EventHandler? AlignTopRequested;
    public event EventHandler? AlignMiddleRequested;
    public event Action<int>? SlideSelected;
    public event Action<int, int>? SlideReorderRequested;
    public event Action<Guid>? ObjectSelectionToggled;
    public event Action<Guid?>? CanvasSelectionRequested;
    public event Action<IReadOnlyCollection<Guid>>? CanvasSelectionSetRequested;
    public event Action<double, double, bool>? CanvasMoveSelectionRequested;
    public event EventHandler? ConnectorModeRequested;
    public event Action<double, double, double, double, double>? CanvasTransformSelectionRequested;
    public event Action<Guid, Guid, PresentVectorHandleKind, double, double>? CanvasVectorHandleMoveRequested;
    public event Action<string>? CanvasTitleTextPreviewRequested;
    public event Action<Guid, string>? CanvasElementTextPreviewRequested;
    public event EventHandler? CanvasTextEditCommitRequested;
    public event EventHandler? CanvasTextEditCancelRequested;

    public HavenButton ImportButton { get; private set; } = null!;
    public HavenButton PresentButton { get; private set; } = null!;
    public HavenButton UndoButton { get; private set; } = null!;
    public HavenButton RedoButton { get; private set; } = null!;
    public HavenButton DuplicateSlideButton { get; private set; } = null!;
    public HavenButton MoveSlideEarlierButton { get; private set; } = null!;
    public HavenButton MoveSlideLaterButton { get; private set; } = null!;
    public PresentThumbnailNavigator SlideNavigator { get; private set; } = null!;
    public Container ObjectNavigator { get; private set; } = null!;
    public Container ObjectToolbar { get; private set; } = null!;
    public Container TransformToolbar { get; private set; } = null!;
    public HavenText InspectorText { get; private set; } = null!;
    public HavenButton UnderlineButton { get; private set; } = null!;
    public HavenButton AutoFitButton { get; private set; } = null!;
    public HavenButton BringForwardButton { get; private set; } = null!;
    public HavenButton SendBackwardButton { get; private set; } = null!;
    public Input PreciseXInput { get; private set; } = null!;
    public Input PreciseYInput { get; private set; } = null!;
    public Input PreciseWidthInput { get; private set; } = null!;
    public Input PreciseHeightInput { get; private set; } = null!;
    public Input PreciseRotationInput { get; private set; } = null!;
    public Input PreciseOpacityInput { get; private set; } = null!;
    public HavenText PreciseTitleText { get; private set; } = null!;
    internal PresentDocument? StatisticsDocument { get; private set; }
    internal int StatisticsSlideIndex { get; private set; }
    internal IReadOnlyCollection<Guid> StatisticsSelectedIds { get; private set; } = [];
    internal bool CurrentSlideHidden { get; private set; }
    private bool _suppressPreciseSync;

    private HavenButton[] _phase2Buttons = [];

    private void BuildPhase2Controls()
    {
        ImportButton = NewButton("Present.Deck.Import", "Import .pptx");
        PresentButton = NewButton("Present.Deck.Present", "Present");
        // Keep playback/import actions on the deck row; SlideToolbar remains the separate root row below.
        PresentButton.Variant = ButtonVariant.Primary;
        DeckToolbar.Add(PresentButton);
        DeckToolbar.Add(ImportButton);

        UndoButton = NewButton("Present.Edit.Undo", "Undo");
        RedoButton = NewButton("Present.Edit.Redo", "Redo");
        DuplicateSlideButton = NewButton("Present.Slide.Duplicate", "Duplicate slide");
        MoveSlideEarlierButton = NewButton("Present.Slide.MoveEarlier", "Move earlier");
        MoveSlideLaterButton = NewButton("Present.Slide.MoveLater", "Move later");
        SlideToolbar.Add(UndoButton);
        SlideToolbar.Add(RedoButton);
        SlideToolbar.Add(DuplicateSlideButton);
        SlideToolbar.Add(MoveSlideEarlierButton);
        SlideToolbar.Add(MoveSlideLaterButton);

        SlideNavigator = new PresentThumbnailNavigator();
        var previewCanvas = new PresentSlideCanvas();
        SlideNavigator.SetPreviewRenderer(previewCanvas.DrawPreview);
        SlideNavigator.SlideSelected += index => SlideSelected?.Invoke(index);
        SlideNavigator.SlideReorderRequested += (fromIndex, toIndex) => SlideReorderRequested?.Invoke(fromIndex, toIndex);
        SlideNavigator.SlidesSelectionChanged += indices => SlidesSelectionChanged?.Invoke(indices);
        SlideNavigator.SlidesReorderRequested += (indices, toIndex) => SlidesReorderRequested?.Invoke(indices, toIndex);
        SlidePane.Add(SlideNavigator);

        InspectorPane.Add(Caption("Objects · Shift-click on the slide for multi-select"));
        ObjectNavigator = new Container { Name = "Present.Objects.Navigator", Layout = HavenLayout.Vertical };
        ObjectNavigator.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        ObjectNavigator.SetValue(HavenProperties.Gap, HavenLength.Px(5));
        InspectorPane.Add(ObjectNavigator);

        ObjectToolbar = NewToolbar("Present.Objects.Toolbar", 0);
        var addText = NewButton("Present.Object.AddText", "Text");
        addText.Accessibility.AccessibleName = "Add text box";
        var addShape = NewButton("Present.Object.AddShape", "Shape");
        addShape.Accessibility.AccessibleName = "Add shape";
        var copy = NewButton("Present.Object.Copy", "Copy");
        var paste = NewButton("Present.Object.Paste", "Paste");
        var delete = NewButton("Present.Object.Delete", "Delete");
        delete.Accessibility.AccessibleName = "Delete selected object";
        var group = NewButton("Present.Object.Group", "Group");
        var ungroup = NewButton("Present.Object.Ungroup", "Ungroup");
        var front = NewButton("Present.Object.Front", "Front");
        front.Accessibility.AccessibleName = "Bring to front";
        var back = NewButton("Present.Object.Back", "Back");
        back.Accessibility.AccessibleName = "Send to back";
        var bold = NewButton("Present.Object.Bold", "B");
        bold.Accessibility.AccessibleName = "Bold";
        var italic = NewButton("Present.Object.Italic", "I");
        italic.Accessibility.AccessibleName = "Italic";
        var underline = NewButton("Present.Object.Underline", "U");
        underline.Accessibility.AccessibleName = "Underline";
        var autoFit = NewButton("Present.Object.AutoFit", "Fit");
        autoFit.Accessibility.AccessibleName = "Toggle Auto-fit for the selected text object";
        var forward = NewButton("Present.Object.Forward", "Forward");
        forward.Accessibility.AccessibleName = "Bring forward";
        var backward = NewButton("Present.Object.Backward", "Backward");
        backward.Accessibility.AccessibleName = "Send backward";
        foreach (var button in new[] { addText, addShape, copy, paste, delete, group, ungroup, front, back, forward, backward, bold, italic, underline, autoFit }) ObjectToolbar.Add(button);
        UnderlineButton = underline;
        AutoFitButton = autoFit;
        InspectorPane.Add(ObjectToolbar);

        TransformToolbar = NewToolbar("Present.Transform.Toolbar", 0);
        var left = NewButton("Present.Object.Left", "←");
        var right = NewButton("Present.Object.Right", "→");
        var up = NewButton("Present.Object.Up", "↑");
        var down = NewButton("Present.Object.Down", "↓");
        var grow = NewButton("Present.Object.Grow", "Grow");
        var shrink = NewButton("Present.Object.Shrink", "Shrink");
        var rotateLeft = NewButton("Present.Object.RotateLeft", "Rotate −15°");
        var rotateRight = NewButton("Present.Object.RotateRight", "Rotate +15°");
        var alignLeft = NewButton("Present.Object.AlignLeft", "Align left");
        var alignCenter = NewButton("Present.Object.AlignCenter", "Align centre");
        var alignTop = NewButton("Present.Object.AlignTop", "Align top");
        var alignMiddle = NewButton("Present.Object.AlignMiddle", "Align middle");
        foreach (var button in new[] { left, right, up, down, grow, shrink, rotateLeft, rotateRight, alignLeft, alignCenter, alignTop, alignMiddle }) TransformToolbar.Add(button);
        InspectorPane.Add(TransformToolbar);

        InspectorText = new HavenText { Name = "Present.Inspector", Level = TextLevel.Caption };
        InspectorText.SetValue(HavenProperties.Foreground, "TextSecondary");
        InspectorPane.Add(InspectorText);
        BuildPreciseInspector();
        BuildDesignPlaybackControls();

        SlideCanvas.SelectionRequested += elementId => CanvasSelectionRequested?.Invoke(elementId);
        SlideCanvas.SelectionSetRequested += elementIds => CanvasSelectionSetRequested?.Invoke(elementIds);
        SlideCanvas.MoveSelectionRequested += (deltaX, deltaY, bypassSnap) => CanvasMoveSelectionRequested?.Invoke(deltaX, deltaY, bypassSnap);
        SlideCanvas.TransformSelectionRequested += (deltaX, deltaY, deltaWidth, deltaHeight, deltaRotation) => CanvasTransformSelectionRequested?.Invoke(deltaX, deltaY, deltaWidth, deltaHeight, deltaRotation);
        SlideCanvas.VectorHandleMoveRequested += (elementId, nodeId, kind, x, y) => CanvasVectorHandleMoveRequested?.Invoke(elementId, nodeId, kind, x, y);
        SlideCanvas.TitleTextPreviewRequested += value => CanvasTitleTextPreviewRequested?.Invoke(value);
        SlideCanvas.ElementTextPreviewRequested += (elementId, value) => CanvasElementTextPreviewRequested?.Invoke(elementId, value);
        SlideCanvas.TextEditCommitRequested += (_, _) => CanvasTextEditCommitRequested?.Invoke(this, EventArgs.Empty);
        SlideCanvas.TextEditCancelRequested += (_, _) => CanvasTextEditCancelRequested?.Invoke(this, EventArgs.Empty);
        SlideCanvas.OverflowBadgeClicked += elementId => ShowOverflowMenu(elementId);
        SlideCanvas.GroupEnteredChanged += breadcrumb => SetStatus(
            breadcrumb == "Slide" ? "Exited group · slide level." : $"Inside group: {breadcrumb} · Escape leaves this group.");

        ImportButton.Invoked += (_, _) => ImportRequested?.Invoke(this, EventArgs.Empty);
        PresentButton.Invoked += (_, _) => PresentRequested?.Invoke(this, EventArgs.Empty);
        UndoButton.Invoked += (_, _) => UndoRequested?.Invoke(this, EventArgs.Empty);
        RedoButton.Invoked += (_, _) => RedoRequested?.Invoke(this, EventArgs.Empty);
        DuplicateSlideButton.Invoked += (_, _) => DuplicateSlideRequested?.Invoke(this, EventArgs.Empty);
        MoveSlideEarlierButton.Invoked += (_, _) => MoveSlideEarlierRequested?.Invoke(this, EventArgs.Empty);
        MoveSlideLaterButton.Invoked += (_, _) => MoveSlideLaterRequested?.Invoke(this, EventArgs.Empty);
        addText.Invoked += (_, _) => AddTextRequested?.Invoke(this, EventArgs.Empty);
        addShape.Invoked += (_, _) => AddShapeRequested?.Invoke(this, EventArgs.Empty);
        copy.Invoked += (_, _) => CopyRequested?.Invoke(this, EventArgs.Empty);
        paste.Invoked += (_, _) => PasteRequested?.Invoke(this, EventArgs.Empty);
        delete.Invoked += (_, _) => DeleteObjectRequested?.Invoke(this, EventArgs.Empty);
        group.Invoked += (_, _) => GroupRequested?.Invoke(this, EventArgs.Empty);
        ungroup.Invoked += (_, _) => UngroupRequested?.Invoke(this, EventArgs.Empty);
        front.Invoked += (_, _) => BringFrontRequested?.Invoke(this, EventArgs.Empty);
        back.Invoked += (_, _) => SendBackRequested?.Invoke(this, EventArgs.Empty);
        bold.Invoked += (_, _) => BoldRequested?.Invoke(this, EventArgs.Empty);
        italic.Invoked += (_, _) => ItalicRequested?.Invoke(this, EventArgs.Empty);
        underline.Invoked += (_, _) => UnderlineRequested?.Invoke(this, EventArgs.Empty);
        autoFit.Invoked += (_, _) => AutoFitRequested?.Invoke(this, EventArgs.Empty);
        forward.Invoked += (_, _) => BringForwardRequested?.Invoke(this, EventArgs.Empty);
        backward.Invoked += (_, _) => SendBackwardRequested?.Invoke(this, EventArgs.Empty);
        BringForwardButton = forward; SendBackwardButton = backward;
        left.Invoked += (_, _) => MoveObjectLeftRequested?.Invoke(this, EventArgs.Empty);
        right.Invoked += (_, _) => MoveObjectRightRequested?.Invoke(this, EventArgs.Empty);
        up.Invoked += (_, _) => MoveObjectUpRequested?.Invoke(this, EventArgs.Empty);
        down.Invoked += (_, _) => MoveObjectDownRequested?.Invoke(this, EventArgs.Empty);
        grow.Invoked += (_, _) => GrowObjectRequested?.Invoke(this, EventArgs.Empty);
        shrink.Invoked += (_, _) => ShrinkObjectRequested?.Invoke(this, EventArgs.Empty);
        rotateLeft.Invoked += (_, _) => RotateLeftRequested?.Invoke(this, EventArgs.Empty);
        rotateRight.Invoked += (_, _) => RotateRightRequested?.Invoke(this, EventArgs.Empty);
        alignLeft.Invoked += (_, _) => AlignLeftRequested?.Invoke(this, EventArgs.Empty);
        alignCenter.Invoked += (_, _) => AlignCenterRequested?.Invoke(this, EventArgs.Empty);
        alignTop.Invoked += (_, _) => AlignTopRequested?.Invoke(this, EventArgs.Empty);
        alignMiddle.Invoked += (_, _) => AlignMiddleRequested?.Invoke(this, EventArgs.Empty);

        _phase2Buttons =
        [
            ImportButton, PresentButton, UndoButton, RedoButton, DuplicateSlideButton, MoveSlideEarlierButton, MoveSlideLaterButton,
            addText, addShape, copy, paste, delete, group, ungroup, front, back, forward, backward, bold, italic, underline, autoFit,
            left, right, up, down, grow, shrink, rotateLeft, rotateRight, alignLeft, alignCenter, alignTop, alignMiddle
        ];
    }

    public void SetPhase2Document(
        PresentDocument document, int slideIndex, IReadOnlyCollection<Guid> selectedElementIds, bool canUndo, bool canRedo,
        IReadOnlyCollection<Guid>? selectedSlideIds = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        selectedElementIds ??= Array.Empty<Guid>();
        document.Normalize();
        slideIndex = Math.Clamp(slideIndex, 0, document.Slides.Count - 1);
        var slide = document.Slides[slideIndex];
        var selected = selectedElementIds.ToHashSet();
        SlideCanvas.SetSlide(document, slide, selected);

        UndoButton.SetValue(HavenProperties.Enabled, canUndo);
        RedoButton.SetValue(HavenProperties.Enabled, canRedo);
        MoveSlideEarlierButton.SetValue(HavenProperties.Enabled, slideIndex > 0);
        MoveSlideLaterButton.SetValue(HavenProperties.Enabled, slideIndex < document.Slides.Count - 1);

        SlideNavigator.SetDocument(document, slideIndex, selectedSlideIds);

        ClearChildren(ObjectNavigator);
        foreach (var element in slide.Elements.OrderBy(item => item.Order))
        {
            var capturedId = element.Id;
            var label = element.Kind switch
            {
                PresentElementKind.Text => string.IsNullOrWhiteSpace(element.Text) ? "Text box" : TrimLabel(element.Text),
                PresentElementKind.Image => "Image · " + TrimLabel(element.AlternativeText),
                PresentElementKind.Media => "Media · " + TrimLabel(element.AlternativeText),
                PresentElementKind.Shape => "Shape · " + (string.IsNullOrWhiteSpace(element.ShapeType) ? "rect" : element.ShapeType),
                PresentElementKind.Group => "Group",
                PresentElementKind.GenUi => "Interactive 9to1 UI",
                _ => element.Kind.ToString()
            };
            var row = new Container { Name = $"Present.Object.Row.{element.Id:N}", Layout = HavenLayout.Wrap };
            row.SetValue(HavenProperties.Gap, HavenLength.Px(4));
            var button = NewButton($"Present.Object.{element.Id:N}", label);
            button.Accessibility.AccessibleName = $"{element.Kind} object: {label}";
            button.SetState(HavenElementState.Selected, selected.Contains(element.Id));
            button.Invoked += (_, _) => ObjectSelectionToggled?.Invoke(capturedId);
            row.Add(button);
            var capturedElement = element;
            var hideButton = NewButton($"Present.Object.Hide.{element.Id:N}", capturedElement.Visible ? "Hide" : "Show");
            hideButton.Accessibility.AccessibleName = capturedElement.Visible ? $"Hide {label}" : $"Show {label}";
            hideButton.Invoked += (_, _) => ElementVisibilityRequested?.Invoke(capturedId, !capturedElement.Visible);
            row.Add(hideButton);
            var lockButton = NewButton($"Present.Object.Lock.{element.Id:N}", capturedElement.Locked ? "Unlock" : "Lock");
            lockButton.Accessibility.AccessibleName = capturedElement.Locked ? $"Unlock {label}" : $"Lock {label}";
            lockButton.SetState(HavenElementState.Selected, capturedElement.Locked);
            lockButton.Invoked += (_, _) => ElementLockRequested?.Invoke(capturedId, !capturedElement.Locked);
            row.Add(lockButton);
            ObjectNavigator.Add(row);
        }

        StatisticsDocument = document;
        StatisticsSlideIndex = slideIndex;
        StatisticsSelectedIds = selected;
        CurrentSlideHidden = slide.Hidden;
        var selectedElements = slide.Elements.Where(element => selected.Contains(element.Id)).ToArray();
        SyncPreciseInspector(document, selectedElements);
        if (selectedElements.Length == 1 && selectedElements[0].Kind is PresentElementKind.Text or PresentElementKind.Shape)
        {
            UnderlineButton.SetState(HavenElementState.Selected, selectedElements[0].TextStyle.Underline);
            AutoFitButton.SetState(HavenElementState.Selected, selectedElements[0].AutoFit);
        }
        RefreshStatisticsPanel();
        RefreshActionsPanel(document);
        RefreshVariantsPanel(document);
        _notesSlideNumber = slideIndex + 1;
        UpdateNotesHeading();
        UpdateSelectionStatus(selectedElements.Length, selectedElements.Length == 1 ? selectedElements[0].Kind.ToString() : null);
        SetDesignPlaybackDocument(document, slide, selectedElements);
        var selectedDescription = selectedElements.Length == 0
            ? "No object selected"
            : selectedElements.Length == 1
                ? $"1 selected · {selectedElements[0].Kind} · x {selectedElements[0].X:0.###}, y {selectedElements[0].Y:0.###}, {selectedElements[0].Width:0.###} × {selectedElements[0].Height:0.###} · {selectedElements[0].RotationDegrees:0.#}°"
                : $"{selectedElements.Length} objects selected";
        InspectorText.Content =
            $"{document.SlideSize.WidthInches:0.##} × {document.SlideSize.HeightInches:0.##} in · {document.Theme.Name} · {selectedDescription} · transition {slide.Transition.Kind} · {slide.Animations.Count} animation cue(s)";
    }


    // s8.B.c.ii.7 precise properties: name/type first, then paired X/Y,
    // Width/Height, aspect note, Rotation and Opacity in the document's
    // displayed units (inches for geometry on this slide size). Enter (the
    // input's commit/invalidate) applies the captured selection's fields;
    // invalid values stay in the field with an inline explanation and are
    // never coerced. Mixed selections show "Mixed" and stay unchanged until
    // a single object is selected.
    private void BuildPreciseInspector()
    {
        PreciseTitleText = new HavenText("No object selected") { Name = "Present.Inspector.Precise.Title", Level = TextLevel.Caption };
        PreciseTitleText.SetValue(HavenProperties.FontWeight, 650);
        InspectorPane.Add(PreciseTitleText);
        PreciseXInput = NewInspectorInput("Present.Inspector.X", "X position in inches", "X position in inches");
        PreciseYInput = NewInspectorInput("Present.Inspector.Y", "Y position in inches", "Y position in inches");
        PreciseWidthInput = NewInspectorInput("Present.Inspector.Width", "Width in inches", "Width in inches");
        PreciseHeightInput = NewInspectorInput("Present.Inspector.Height", "Height in inches", "Height in inches");
        PreciseRotationInput = NewInspectorInput("Present.Inspector.Rotation", "Rotation in degrees", "Rotation in degrees");
        PreciseOpacityInput = NewInspectorInput("Present.Inspector.Opacity", "Opacity percent", "Opacity percent");
        foreach (var input in new[] { PreciseXInput, PreciseYInput, PreciseWidthInput, PreciseHeightInput, PreciseRotationInput, PreciseOpacityInput })
        {
            input.Invalidated += (_, _) => CommitPreciseInspector();
            InspectorPane.Add(input);
        }
    }

    private void SyncPreciseInspector(PresentDocument document, IReadOnlyList<PresentElement> selectedElements)
    {
        if (PreciseXInput is null) return;
        _suppressPreciseSync = true;
        try
        {
            var widthIn = document.SlideSize.WidthInches;
            var heightIn = document.SlideSize.HeightInches;
            if (selectedElements.Count == 1)
            {
                var element = selectedElements[0];
                PreciseTitleText.Content = $"{element.Kind} · {TrimLabel(element.Text.Length > 0 ? element.Text : element.AlternativeText)}";
                PreciseXInput.Text = (element.X * widthIn).ToString("0.###");
                PreciseYInput.Text = (element.Y * heightIn).ToString("0.###");
                PreciseWidthInput.Text = (element.Width * widthIn).ToString("0.###");
                PreciseHeightInput.Text = (element.Height * heightIn).ToString("0.###");
                PreciseRotationInput.Text = element.RotationDegrees.ToString("0.#");
                PreciseOpacityInput.Text = (element.Opacity * 100d).ToString("0");
            }
            else
            {
                PreciseTitleText.Content = selectedElements.Count == 0 ? "No object selected" : $"{selectedElements.Count} objects selected";
                foreach (var input in new[] { PreciseXInput, PreciseYInput, PreciseWidthInput, PreciseHeightInput, PreciseRotationInput, PreciseOpacityInput })
                {
                    input.Text = string.Empty;
                    input.Placeholder = selectedElements.Count == 0 ? "Select an object" : "Mixed";
                }
            }
        }
        finally { _suppressPreciseSync = false; }
    }

    private void CommitPreciseInspector()
    {
        if (_suppressPreciseSync || _disposed) return;
        if (StatisticsSelectedIds.Count != 1)
        {
            SetStatus("Select one object to edit precise position, size, rotation and opacity.");
            return;
        }
        static double? Parse(Input input, string label, Action<string> error)
        {
            var text = input.Text?.Trim() ?? string.Empty;
            if (text.Length == 0 || string.Equals(text, "Mixed", StringComparison.OrdinalIgnoreCase)) return null;
            if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value)) return value;
            error($"{label} needs a finite number.");
            return null;
        }
        string? error = null;
        var x = Parse(PreciseXInput, "X", message => error = message);
        var y = Parse(PreciseYInput, "Y", message => error ??= message);
        var w = Parse(PreciseWidthInput, "Width", message => error ??= message);
        var h = Parse(PreciseHeightInput, "Height", message => error ??= message);
        var rotation = Parse(PreciseRotationInput, "Rotation", message => error ??= message);
        var opacity = Parse(PreciseOpacityInput, "Opacity", message => error ??= message);
        if (error is not null) { SetStatus(error); return; }
        if (opacity is { } percent && (percent < 0 || percent > 100)) { SetStatus("Opacity must be between 0 and 100 percent."); return; }
        if (w is <= 0 || h is <= 0) { SetStatus("Width and height must be positive."); return; }
        if (x is null && y is null && w is null && h is null && rotation is null && opacity is null) return;
        PreciseGeometryRequested?.Invoke(x, y, w, h, rotation);
        if (opacity is { } value) PreciseOpacityRequested?.Invoke(Math.Clamp(value / 100d, 0, 1));
    }

    public void SetPhase2Busy(bool busy)
    {
        foreach (var button in _phase2Buttons)
        {
            if (ReferenceEquals(button, UndoButton) || ReferenceEquals(button, RedoButton) || ReferenceEquals(button, MoveSlideEarlierButton) || ReferenceEquals(button, MoveSlideLaterButton)) continue;
            button.SetValue(HavenProperties.Enabled, !busy);
        }
    }

    private static void ClearChildren(Container container)
    {
        foreach (var child in container.Children.ToArray()) container.Remove(child);
    }

    private static string DisplayTitle(string? value) => string.IsNullOrWhiteSpace(value) ? "Untitled slide" : value.Trim();

    private static string TrimLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Untitled";
        var normalized = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return normalized.Length <= 30 ? normalized : normalized[..27] + "\u2026";
    }
}
