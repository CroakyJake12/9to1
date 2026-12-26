using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed partial class PresentHavenScene
{
    private HavenButton _askSlide = null!;
    private HavenButton _fileMenu = null!;
    private HavenButton _insert = null!;
    private HavenButton _slideMenu = null!;
    private HavenButton _presentOptions = null!;
    private HavenButton _typeSize = null!;
    private HavenButton _textAlignment = null!;
    private HavenButton _underline = null!;
    private HavenButton _newText = null!;
    private HavenButton _newImage = null!;
    private HavenButton _newShape = null!;
    private HavenButton _newSlide = null!;
    private double _barWidth = 1280;
    private double _commandSpace;
    private bool _compactPosition;
    private bool _textSelection;
    private int _selectionCount;
    internal event Action<Action<PresentTextStyle>>? FormatRequested;

    // The three groups stay in flow above the page. Selection changes only
    // affect editing commands, never the title, save controls or slide fit.
    private void ComposeOmnibar()
    {
        EditorChrome.SetValue(HavenProperties.Responsive, true);
        Header.Columns = "Auto 1fr Auto Auto";
        Header.ClearValue(HavenProperties.Width, HavenValueSource.Explicit);
        _fileMenu = ActionButton("Present.Menu.File", "File", ButtonVariant.Ghost, () => ShowFileMenu(_fileMenu));
        ConfigureCommand(_fileMenu, "present", "File menu", "File");
        Header.Add(_fileMenu);
        DeckTitleInput.SetValue(HavenProperties.Column, 1);
        DeckTitleInput.SetValue(HavenProperties.MinWidth, HavenLength.Px(0));
        DeckTitleInput.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 6px"));
        DeckTitleInput.SetValue(HavenProperties.Height, HavenLength.Px(34));
        DeckTitleInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        DeckTitleInput.SetValue(HavenProperties.MaxHeight, HavenLength.Px(34));
        DeckTitleInput.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        DeckTitleInput.SetValue(HavenProperties.FontSize, 13d);
        DeckTitleInput.SetValue(HavenProperties.FontWeight, 650);
        DeckTitleInput.SetValue(HavenProperties.Background, "Transparent");
        DeckTitleInput.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        ConfigureCommand(UndoButton, "undo", "Undo");
        ConfigureCommand(RedoButton, "redo", "Redo");
        UndoButton.SetValue(HavenProperties.Column, 2);
        RedoButton.SetValue(HavenProperties.Column, 3);
        Header.Add(UndoButton);
        Header.Add(RedoButton);

        MenuBar.SetValue(HavenProperties.Responsive, true);
        MenuBar.Layout = HavenLayout.Grid;
        MenuBar.Columns = "1fr Auto";
        MenuBar.Rows = "Auto";
        ObjectToolbar.ClearValue(HavenProperties.Width, HavenValueSource.Explicit);
        ObjectToolbar.SetValue(HavenProperties.Column, 0);
        ObjectToolbar.SetValue(HavenProperties.Row, 0);
        ObjectToolbar.SetValue(HavenProperties.Gap, HavenLength.Px(3));
        ObjectToolbar.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        ObjectToolbar.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        MenuBar.Add(ObjectToolbar);
        ConfigureCommand(MoreButton, "more", "More commands");
        MoreButton.SetValue(HavenProperties.Column, 1);
        MenuBar.Add(MoreButton);
        _slideMenu = ActionButton("Present.Menu.Slide", "", ButtonVariant.Ghost, () => ShowSlideMenu(_slideMenu));
        _newSlide = ActionButton("Present.Quick.Slide", "", ButtonVariant.Ghost, () => AddSlideRequested?.Invoke(this, EventArgs.Empty));
        _newText = ActionButton("Present.Quick.Text", "", ButtonVariant.Ghost, () => AddTextRequested?.Invoke(this, EventArgs.Empty));
        _newImage = ActionButton("Present.Quick.Image", "", ButtonVariant.Ghost, () => AddImageRequested?.Invoke(this, EventArgs.Empty));
        _newShape = ActionButton("Present.Quick.Shape", "", ButtonVariant.Ghost, () => ShowShapeGalleryMenu(_newShape));
        ConfigureCommand(SlideRailToggleButton, "slides", "Show or hide slides");
        ConfigureCommand(_insert, "plus", "Insert", "Insert", ButtonVariant.Tertiary);
        ConfigureCommand(_slideMenu, "layout", "Slide menu", "Slide");
        ConfigureCommand(AdvancedButton, "transition", "Slide actions", "Actions");
        ConfigureCommand(_newSlide, "add-slide", "New slide");
        ConfigureCommand(_newText, "text", "Insert text box");
        ConfigureCommand(_newImage, "image", "Insert image");
        ConfigureCommand(_newShape, "shape", "Insert shape");
        foreach (var command in new HavenElement[] { SlideRailToggleButton, _insert, _slideMenu,
            _newSlide, _newText, _newImage, _newShape, ContextPill, AdvancedButton, FreehandToolsHost })
            ObjectToolbar.Add(command);

        ContextPill.SetValue(HavenProperties.Gap, HavenLength.Px(2));
        ContextPill.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        _typeSize = ActionButton("Present.Text.Size", "", ButtonVariant.Ghost, () => ShowSizeMenu(_typeSize));
        _textAlignment = ActionButton("Present.Text.Alignment", "", ButtonVariant.Ghost, () => ShowAlignmentMenu(_textAlignment));
        _underline = ActionButton("Present.Text.Underline", "", ButtonVariant.Ghost, () => UnderlineRequested?.Invoke(this, EventArgs.Empty));
        ConfigureCommand(_typeSize, "", "Text size", "22 pt");
        ConfigureCommand(_contextBoldButton, "bold", "Bold");
        ConfigureCommand(_contextItalicButton, "italic", "Italic");
        ConfigureCommand(_underline, "underline", "Underline");
        ConfigureCommand(_textAlignment, "align-text", "Text alignment");
        ConfigureCommand(_contextCopyButton, "copy", "Copy selected objects");
        ConfigureCommand(_contextArrangeButton, "align-objects", "Arrange selected objects");
        ConfigureCommand(_contextDeleteButton, "delete", "Delete selected objects");
        ConfigureCommand(_shapeFillButton, "", "Shape fill", "Fill");
        ConfigureCommand(_shapeOutlineButton, "", "Shape outline", "Outline");
        ConfigureCommand(_shapeEditPointsButton, "", "Edit vector points", "Edit points");
        foreach (var command in new[] { _typeSize, _contextBoldButton, _contextItalicButton, _underline, _textAlignment,
            _shapeFillButton, _shapeOutlineButton, _shapeEditPointsButton, _contextArrangeButton, _contextCopyButton, _contextDeleteButton })
            ContextPill.Add(command);

        SaveStatePill.SetValue(HavenProperties.Width, HavenLength.Px(88));
        SaveStatePill.SetValue(HavenProperties.Background, "Transparent");
        SaveStatePill.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        SaveStatePill.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 6px"));
        SaveStateDot.SetValue(HavenProperties.Width, HavenLength.Px(7));
        SaveStateDot.SetValue(HavenProperties.Height, HavenLength.Px(7));
        SaveStateText.SetValue(HavenProperties.FontSize, 12d);
        ConfigureCommand(SaveButton, "save", "Save");
        ConfigureCommand(PropertiesButton, "sliders", "Properties");
        ConfigureCommand(PresentButton, "play", "Present from this slide", "Present", ButtonVariant.Primary);
        ConfigureCommand(_presentOptions, "chevron-down", "Presentation options");
        foreach (var command in new HavenElement[] { SaveStatePill, SaveButton, PropertiesButton, PresentButton, _presentOptions })
            WorkspacePill.Add(command);

        var index = 0;
        foreach (var group in new[] { Header, MenuBar, WorkspacePill })
        {
            group.SetValue(HavenProperties.Column, index++);
            group.SetValue(HavenProperties.Row, 0);
            group.SetValue(HavenProperties.Height, HavenLength.Px(46));
            group.SetValue(HavenProperties.MinHeight, HavenLength.Px(46));
            group.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            group.SetValue(HavenProperties.Padding, HavenThickness.Parse("6px"));
            group.SetValue(HavenProperties.Gap, HavenLength.Px(2));
            group.SetValue(HavenProperties.Background, "SurfaceRaised");
            group.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(23)));
            group.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
            EditorChrome.Add(group);
        }
        Header.Accessibility.AccessibleName = "Presentation and history";
        MenuBar.Accessibility.AccessibleName = "Edit slide";
        WorkspacePill.Accessibility.AccessibleName = "Save and present";
        _askSlide = ActionButton("Present.Workspace.AI", "Slide assistant", ButtonVariant.Ghost,
            () => AiEditRequested?.Invoke(this, EventArgs.Empty));
        ConfigureCommand(_askSlide, "sparkles", "Open the assistant for this slide", "Slide assistant");
        _askSlide.SetValue(HavenProperties.Background, "SurfaceRaised");
        _askSlide.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 16px"));
        _askSlide.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        _askSlide.SetValue(HavenProperties.Column, 0);
        _askSlide.SetValue(HavenProperties.ColumnSpan, 7);
        _askSlide.SetValue(HavenProperties.Shadow, "Card");
        StatusBar.Add(_askSlide);
        ApplyOmnibarWidth(_barWidth);
    }

    private static void ConfigureCommand(HavenButton button, string icon, string name,
        string label = "", ButtonVariant variant = ButtonVariant.Ghost)
    {
        button.Variant = variant;
        button.IconKey = icon;
        button.Content = label;
        button.Accessibility.AccessibleName = name;
        button.Accessibility.Description = name;
        button.SetValue(HavenProperties.Height, HavenLength.Px(34));
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        button.SetValue(HavenProperties.MaxHeight, HavenLength.Px(34));
        button.SetValue(HavenProperties.FontSize, 13d);
        button.SetValue(HavenProperties.FontWeight, 600);
        button.SetValue(HavenProperties.Padding, label == "" ? HavenThickness.Zero : HavenThickness.Parse("0px 10px"));
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(17)));
        button.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        if (label == "") button.SetValue(HavenProperties.Width, HavenLength.Px(34));
        else button.ClearValue(HavenProperties.Width, HavenValueSource.Explicit);
    }

    internal void ApplyOmnibarWidth(double width)
    {
        _barWidth = width;
        var compact = width < 1020;
        var narrow = width < 760;
        var small = width < 580;
        // Give the grid a finite measure for each group. Percentage widths in
        // an Auto title field otherwise request the whole window on the first pass.
        var (left, right) = width switch
        {
            < 440 => (100, 84),
            < 580 => (148, 122),
            < 760 => (204, 154),
            < 1020 => (238, 214),
            < 1200 => (286, 304),
            _ => (344, 316)
        };
        var middle = Math.Max(0, width - left - right - (narrow ? 20 : 48));
        _commandSpace = Math.Max(0, middle - 52);
        EditorChrome.Columns = $"{left}px 1fr {right}px";
        Header.SetValue(HavenProperties.Width, HavenLength.Px(left));
        MenuBar.SetValue(HavenProperties.Width, HavenLength.Px(middle));
        ObjectToolbar.SetValue(HavenProperties.MaxWidth, HavenLength.Px(Math.Max(0, middle - 48)));
        WorkspacePill.SetValue(HavenProperties.Width, HavenLength.Px(right));
        EditorChrome.SetValue(HavenProperties.Padding, HavenThickness.Parse(narrow ? "6px 5px" : "8px 14px 10px 14px"));
        EditorChrome.SetValue(HavenProperties.Gap, HavenLength.Px(narrow ? 5 : 10));
        ConfigureCommand(_fileMenu, "present", "File menu", compact ? "" : "File");
        ConfigureCommand(PresentButton, "play", "Present from this slide", compact ? "" : "Present", ButtonVariant.Primary);
        ConfigureCommand(_insert, "plus", "Insert", _commandSpace < 320 ? "" : "Insert", ButtonVariant.Ghost);
        _insert.SetValue(HavenProperties.Background, "AccentMuted");
        _insert.SetValue(HavenProperties.Foreground, "TextPrimary");
        ConfigureCommand(_slideMenu, "layout", "Slide menu", compact ? "" : "Slide");
        ConfigureCommand(AdvancedButton, "transition", "Slide actions", width < 1320 ? "" : "Actions");
        SetContextVisibility(UndoButton, !small);
        SetContextVisibility(RedoButton, !small);
        SetContextVisibility(SaveStatePill, !narrow);
        SetContextVisibility(SaveButton, !compact || (narrow && width >= 440));
        SetContextVisibility(_presentOptions, !small);
        SetContextVisibility(SlideRailToggleButton, !small);
        SetContextVisibility(_slideMenu, !narrow && _commandSpace >= 290);
        AddSlideButton.SetValue(HavenProperties.Foreground, "TextPrimary");
        AddSlideButton.SetValue(HavenProperties.Background, "AccentMuted");
        FitSlideAssistant();
        UpdateEditingCommands();
    }

    private void FitSlideAssistant()
    {
        if (_askSlide is null) return;
        var stage = _barWidth - (!_narrowLayout && _slideRailVisible ? 216 : 0)
            - (!_narrowLayout && _inspectorVisible ? 270 : 0);
        var compact = stage < 860;
        var label = compact ? "" : "Slide assistant";
        if (_askSlide.Content != label)
            ConfigureCommand(_askSlide, "sparkles", "Open the assistant for this slide", label);
        _compactPosition = stage < 795;
        UpdatePositionText();
        SetContextVisibility(_askSlide, stage >= 465);
        SetContextVisibility(PositionText, stage >= 420);
        ConfigureCommand(NotesToggleButton, "notes", _notesVisible ? "Collapse slide notes" : "Show slide notes",
            stage < 720 ? "" : "Slide notes");
        SetContextVisibility(ZoomSlider, stage >= 740);
        ZoomSlider.SetValue(HavenProperties.Background, "Transparent");
        ZoomSlider.SetValue(HavenProperties.Height, HavenLength.Px(34));
        ZoomSlider.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        StatusBar.Columns = stage < 740 ? "Auto 1fr Auto 0px 54px Auto Auto" : "Auto 1fr Auto 120px 64px Auto Auto";
    }

    private void UpdateOmnibarSelection(PresentElement? single, int count)
    {
        _selectionCount = count;
        _shapeSelection = single is { Kind: PresentElementKind.Shape, Locked: false };
        _textSelection = single is { Kind: PresentElementKind.Text, Locked: false };
        if (_textSelection)
        {
            var style = single!.TextStyle;
            _typeSize.Content = $"{style.FontSizePoints:0.#} pt";
            _typeSize.Accessibility.AccessibleName = "Text size " + _typeSize.Content;
            _contextBoldButton.SetState(HavenElementState.Selected, style.Bold);
            _contextItalicButton.SetState(HavenElementState.Selected, style.Italic);
            _underline.SetState(HavenElementState.Selected, style.Underline);
        }
        UpdateEditingCommands();
    }

    private void UpdateEditingCommands()
    {
        // Capacity is the usable centre group, including the side drawers'
        // effect on the page width. More always stays outside the scroller.
        var empty = _selectionCount == 0;
        var budget = _commandSpace - (_barWidth >= 580 ? 37 : 0)
            - (_commandSpace < 320 ? 37 : 96)
            - (_barWidth >= 760 && _commandSpace >= 290 ? (_barWidth < 1020 ? 37 : 92) : 0);

        bool Take(int pixels)
        {
            if (budget < pixels) return false;
            budget -= pixels;
            return true;
        }

        var formatting = _textSelection && Take(110);
        var shapes = _shapeSelection && Take(212);
        var arrange = !empty && Take(37);
        var size = formatting && Take(74);
        SetContextVisibility(_typeSize, size);
        SetContextVisibility(_contextBoldButton, formatting);
        SetContextVisibility(_contextItalicButton, formatting);
        SetContextVisibility(_underline, formatting);
        SetContextVisibility(_textAlignment, formatting && Take(37));
        SetContextVisibility(_shapeFillButton, shapes);
        SetContextVisibility(_shapeOutlineButton, shapes);
        SetContextVisibility(_shapeEditPointsButton, shapes && _activeVectorElementId is not null);
        SetContextVisibility(_contextArrangeButton, arrange);
        SetContextVisibility(_contextCopyButton, arrange && Take(37));
        SetContextVisibility(_contextDeleteButton, arrange && Take(37));
        SetContextVisibility(ContextPill, formatting || shapes || arrange);
        SetContextVisibility(_newSlide, empty && Take(37));
        SetContextVisibility(_newText, empty && Take(37));
        SetContextVisibility(_newImage, empty && Take(37));
        SetContextVisibility(_newShape, empty && Take(37));
        SetContextVisibility(AdvancedButton, Take(_barWidth < 1320 ? 37 : 110));
    }

    private bool _shapeSelection;

    private void ShowPresentationOptions(HavenButton anchor) => ShowWorkspacePopup(anchor, "Present options",
    [
        new PopupMenuItem("From beginning", () => PresentFromBeginningRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("From current slide", () => PresentRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Present last saved revision", () => PresentLastSavedRequested?.Invoke(this, EventArgs.Empty))
    ]);

    private void ShowFormatMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Format text",
    [
        new PopupMenuItem("Text size", () => ShowSizeMenu(anchor), IconKey: "text"),
        new PopupMenuItem("Bold", () => BoldRequested?.Invoke(this, EventArgs.Empty), IconKey: "bold"),
        new PopupMenuItem("Italic", () => ItalicRequested?.Invoke(this, EventArgs.Empty), IconKey: "italic"),
        new PopupMenuItem("Underline", () => UnderlineRequested?.Invoke(this, EventArgs.Empty), IconKey: "underline"),
        new PopupMenuItem("Alignment", () => ShowAlignmentMenu(anchor), IconKey: "align-text"),
        new PopupMenuItem("Auto-fit", () => AutoFitRequested?.Invoke(this, EventArgs.Empty), IconKey: "fit")
    ]);

    private void ShowSizeMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Text size",
        new[] { 10, 12, 14, 16, 18, 20, 22, 24, 28, 32, 36, 40, 44, 48, 56, 64, 72, 96 }
            .Select(points => new PopupMenuItem($"{points} pt", () => FormatRequested?.Invoke(style => style.FontSizePoints = points)))
            .ToArray());

    private void ShowAlignmentMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Text alignment",
        Enum.GetValues<PresentTextHorizontalAlignment>()
            .Select(alignment => new PopupMenuItem(alignment == PresentTextHorizontalAlignment.Center ? "Centre" : alignment.ToString(),
                () => FormatRequested?.Invoke(style => style.HorizontalAlignment = alignment),
                IconKey: "align-" + alignment.ToString().ToLowerInvariant())).ToArray());
}
