using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using static Haven.UI.Components.DocumentOmnibar;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed partial class PresentHavenScene
{
    private const int InspectorWidth = 306;
    private HavenButton _editStructured = null!, _editCell = null!;
    internal event Action<Guid, Func<NotesTableData, bool>>? TableEditRequested;
    private PresentElementKind? _structuredKind;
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
    private bool _sharedAssistantMounted;
    private double _sharedAssistantBottomInset;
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
        DocumentOmnibar.ConfigureTitle(DeckTitleInput);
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
        _editStructured = ActionButton("Present.Selected.Edit", "", ButtonVariant.Ghost, () =>
        {
            if (_structuredKind == PresentElementKind.Table) ShowTableMenu(_editStructured, false);
            else SetInspectorVisible(true);
        });
        _editCell = ActionButton("Present.Selected.Cell", "", ButtonVariant.Ghost, () => ShowTableMenu(_editCell, true));
        ConfigureCommand(_editCell, "", "Cell options", "Cell");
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
        foreach (var command in new[] { _editStructured, _editCell, _typeSize, _contextBoldButton, _contextItalicButton, _underline, _textAlignment,
            _shapeFillButton, _shapeOutlineButton, _shapeEditPointsButton, _contextArrangeButton, _contextCopyButton, _contextDeleteButton })
            ContextPill.Add(command);

        ConfigureCommand(SaveButton, "save", "Save presentation");
        SaveStatePill.Add(SaveButton);
        SaveStatePill.Add(SaveStateDot);
        SetSaveState(SaveStateKind);
        ConfigureCommand(PropertiesButton, "sliders", "Properties");
        ConfigureCommand(PresentButton, "play", "Present from this slide", "Present", ButtonVariant.Primary);
        ConfigureCommand(_presentOptions, "chevron-down", "Presentation options");
        foreach (var command in new HavenElement[] { SaveStatePill, PropertiesButton, PresentButton, _presentOptions })
            WorkspacePill.Add(command);

        DocumentOmnibar.Compose(EditorChrome, Header, MenuBar, WorkspacePill);
        Header.Accessibility.AccessibleName = "Presentation and history";
        MenuBar.Accessibility.AccessibleName = "Edit slide";
        WorkspacePill.Accessibility.AccessibleName = "Save and present";
        _askSlide = ActionButton("Present.Workspace.AI", "Slide assistant", ButtonVariant.Ghost,
            () => AiEditRequested?.Invoke(this, EventArgs.Empty));
        ConfigureCommand(_askSlide, "sparkles", "Open the assistant for this slide", "Slide assistant");
        _askSlide.SetValue(HavenProperties.Background, "SurfaceRaised");
        _askSlide.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 16px"));
        _askSlide.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        // A genuine alternate host subscriber may still use the command,
        // but it gets its own flow cell rather than spanning the zoom row.
        _askSlide.SetValue(HavenProperties.Column, 2);
        _askSlide.SetValue(HavenProperties.Shadow, "Card");
        StatusBar.Add(_askSlide);
        ApplyOmnibarWidth(_barWidth);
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
            < 760 => (204, 158),
            < 1020 => (238, 158),
            < 1200 => (286, 228),
            _ => (344, 228)
        };
        var middle = DocumentOmnibar.Arrange(EditorChrome, Header, MenuBar, WorkspacePill, width, left, right);
        _commandSpace = Math.Max(0, middle - 52);
        ObjectToolbar.SetValue(HavenProperties.MaxWidth, HavenLength.Px(Math.Max(0, middle - 48)));
        ConfigureCommand(_fileMenu, "present", "File menu", compact ? "" : "File");
        ConfigureCommand(PresentButton, "play", "Present from this slide", compact ? "" : "Present", ButtonVariant.Primary);
        ConfigureCommand(_insert, "plus", "Insert", _commandSpace < 320 ? "" : "Insert", ButtonVariant.Tertiary);
        ConfigureCommand(_slideMenu, "layout", "Slide menu", compact ? "" : "Slide");
        ConfigureCommand(AdvancedButton, "transition", "Slide actions", width < 1320 ? "" : "Actions");
        SetContextVisibility(UndoButton, !small);
        SetContextVisibility(RedoButton, !small);
        SetContextVisibility(SaveStatePill, width >= 440);
        SetContextVisibility(_presentOptions, !small);
        SetContextVisibility(SlideRailToggleButton, !small);
        SetContextVisibility(_slideMenu, !narrow && _commandSpace >= 290);
        FitSlideAssistant();
        UpdateEditingCommands();
    }

    private void FitSlideAssistant()
    {
        if (_askSlide is null) return;
        var stage = _barWidth - (!_narrowLayout && _slideRailVisible ? 216 : 0)
            - (!_narrowLayout && _inspectorVisible ? InspectorWidth : 0);
        var compact = stage < 860;
        var label = compact ? "" : "Slide assistant";
        if (_askSlide.Content != label)
            ConfigureCommand(_askSlide, "sparkles", "Open the assistant for this slide", label);
        _compactPosition = stage < 795;
        UpdatePositionText();
        SetContextVisibility(_askSlide, !_sharedAssistantMounted && stage >= 465);
        FitNotesHeader(stage);
        SetContextVisibility(PositionText, stage >= 420);
        ConfigureCommand(NotesToggleButton, "notes", _notesVisible ? "Collapse slide notes" : "Show slide notes",
            stage < 720 ? "" : "Slide notes");
        SetContextVisibility(ZoomSlider, stage >= 740);
        ZoomSlider.SetValue(HavenProperties.Background, "Transparent");
        ZoomSlider.SetValue(HavenProperties.Height, HavenLength.Px(34));
        ZoomSlider.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        var assistantTrack = !_sharedAssistantMounted && stage >= 465 ? "Auto" : "0px";
        StatusBar.Columns = stage < 740
            ? $"Auto 1fr {assistantTrack} Auto 0px 54px Auto Auto"
            : $"Auto 1fr {assistantTrack} Auto 120px 64px Auto Auto";
    }

    // The shell supplies actual measured collapsed opener clearance; no
    // independent bar or placement constant exists in this presentation.
    private double SharedAssistantInset(bool mounted, double? measuredInset) =>
        !mounted ? 0 : measuredInset is { } value && double.IsFinite(value) && value >= 0
            ? value : _sharedAssistantBottomInset;

    internal bool SharedAssistantMountMatches(bool mounted, double? measuredInset) =>
        mounted == _sharedAssistantMounted &&
        Math.Abs(SharedAssistantInset(mounted, measuredInset) - _sharedAssistantBottomInset) < .001d;

    internal void SetSharedAssistantMount(bool mounted, double? measuredInset)
    {
        if (SharedAssistantMountMatches(mounted, measuredInset)) return;
        var inset = SharedAssistantInset(mounted, measuredInset);
        _sharedAssistantMounted = mounted;
        _sharedAssistantBottomInset = inset;
        var zero = HavenLength.Px(0);
        Root.SetValue(HavenProperties.Padding, new HavenThickness(zero, zero, zero, HavenLength.Px(inset)));
        FitSlideAssistant();
    }

    private void UpdateOmnibarSelection(PresentElement? single, int count)
    {
        _selectionCount = count;
        _structuredKind = single is { Locked: false, Kind: PresentElementKind.Table or PresentElementKind.Chart }
            ? single.Kind : null;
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

        var labelledEdit = _structuredKind is not null && Take(126);
        var structured = labelledEdit || _structuredKind is not null && Take(37);
        if (structured)
        {
            var table = _structuredKind == PresentElementKind.Table;
            var title = table ? "Table" : "Edit chart";
            ConfigureCommand(_editStructured, table ? "table" : "chart", title, labelledEdit ? title : "");
        }
        SetContextVisibility(_editStructured, structured);
        SetContextVisibility(_editCell, structured && _structuredKind == PresentElementKind.Table && Take(60));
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
        SetContextVisibility(ContextPill, structured || formatting || shapes || arrange);
        SetContextVisibility(_newSlide, empty && Take(37));
        SetContextVisibility(_newText, empty && Take(37));
        SetContextVisibility(_newImage, empty && Take(37));
        SetContextVisibility(_newShape, empty && Take(37));
        SetContextVisibility(AdvancedButton, Take(_barWidth < 1320 ? 37 : 110));
    }

    private bool _shapeSelection;

    private void ShowTableMenu(HavenButton anchor, bool cellMenu)
    {
        SlideCanvas.CommitTextEdit();
        if (SlideCanvas.SelectedCell() is not { } target) return;
        var (element, row, column) = target;
        var grid = DocumentTable.FromPresentation(element.ReadTable());
        var current = grid.Rows[row].Cells[column];
        void Apply(Func<NotesTableData, bool> change)
        {
            if (SlideCanvas.SelectedCell() is { } live && live.Element.Id == element.Id &&
                live.Row == row && live.Column == column)
                TableEditRequested?.Invoke(element.Id, change);
        }
        void Axis(DocumentTableAxis direction, int index, bool remove) =>
            Apply(value => DocumentTable.EditAxis(value, direction, index, remove));
        if (cellMenu)
        {
            var actions = CellCommands(
                fill => Apply(value => { value.Rows[row].Cells[column].Background = fill; return true; }),
                DocumentTable.CanMergeRight(grid, row, column) ? () => Apply(value => DocumentTable.MergeRight(value, row, column)) : null,
                current.RowSpan > 1 || current.ColumnSpan > 1 ? () => Apply(value => DocumentTable.Split(value, row, column)) : null);
            ShowWorkspacePopup(anchor, $"Cell · Row {row + 1}, column {column + 1}", actions);
            return;
        }
        var menu = TableCommands(() => CopyRequested?.Invoke(this, EventArgs.Empty),
            () => PasteRequested?.Invoke(this, EventArgs.Empty),
            grid.Rows.Count < 100 ? () => Axis(DocumentTableAxis.Row, row + current.RowSpan, false) : null,
            grid.Rows.Count > 1 ? () => Axis(DocumentTableAxis.Row, row, true) : null,
            grid.Rows[0].Cells.Count < 100 ? () => Axis(DocumentTableAxis.Column, column + current.ColumnSpan, false) : null,
            grid.Rows[0].Cells.Count > 1 ? () => Axis(DocumentTableAxis.Column, column, true) : null).ToList();
        menu.Insert(0, new PopupMenuItem("Cell options", () => ShowTableMenu(anchor, true)));
        menu.Add(new PopupMenuItem(grid.HeaderRow ? "Remove header style" : "Use header row",
            () => Apply(value => { value.HeaderRow = !value.HeaderRow; return true; })));
        menu.Add(new PopupMenuItem("Edit table data…", () => SetInspectorVisible(true)));
        ShowWorkspacePopup(anchor, "Table", menu);
    }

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
