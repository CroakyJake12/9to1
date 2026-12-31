using Haven.Application;
using Haven.Desktop.Views.Pages.Work;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Present;

internal sealed partial class PresentHavenScene
{
    private PopupMenu? _workspacePopup;
    private PresentDocumentSummary[] _libraryDocuments = [];
    private string _libraryFilter = string.Empty;
    private bool _suppressInlineText;
    private Guid? _inlineTextElementId;
    private Guid? _activeVectorElementId;
    private PresentThemeColors _shapeThemeColors = new();
    private HavenButton _contextBoldButton = null!;
    private HavenButton _contextItalicButton = null!;
    private HavenButton _shapeFillButton = null!;
    private HavenButton _shapeOutlineButton = null!;
    private HavenButton _shapeEditPointsButton = null!;
    private HavenButton _contextCopyButton = null!;
    private HavenButton _contextArrangeButton = null!;
    private HavenButton _contextDeleteButton = null!;

    public event Action<Guid>? OpenDocumentRequested;
    public event Action<Guid>? PinDocumentRequested;
    public event Action<string>? TemplateRequested;
    public event EventHandler? ReturnToLibraryRequested;
    public event EventHandler? AiCreateRequested;
    public event EventHandler? AddImageRequested;
    public event EventHandler? AddMediaRequested;
    public event EventHandler? AddTableRequested;
    public event EventHandler? AddChartRequested;
    public event Action<Guid, string>? InlineTextChanged;
    public event Action<int, int>? TableSizeRequested;
    public event Action<string>? TableDataRequested;
    public event Action<PresentChartType>? ChartTypeRequested;
    public event Action<string>? ChartDataRequested;
    public event Action<string, string, string, string, bool, long?>? ChartSourceRequested;
    public event Action<string, int, int, bool>? ExportWithScopeRequested;
    public event Action<string, int, int, bool, string>? ExportCompatibilityCheckRequested;
    public event EventHandler? DistributeHorizontalRequested;
    public event EventHandler? DistributeVerticalRequested;
    public event EventHandler? AiEditRequested;
    public event Action? StageFocusRequested;
    public event Action<string?>? ShapeFillRequested;
    public event Action<string?>? ShapeStrokeRequested;
    public event Action<double>? ShapeStrokeWidthRequested;

    public Container EditorChrome { get; private set; } = null!;
    public Container MenuBar { get; private set; } = null!;
    public Container LibraryHost { get; private set; } = null!;
    public Input LibrarySearch { get; private set; } = null!;
    public HavenText LibrarySearchSummary { get; private set; } = null!;
    public Container RecentDecks { get; private set; } = null!;
    public Container PinnedDecks { get; private set; } = null!;
    public Container WorkspaceHost { get; private set; } = null!;
    public Container SlideRail { get; private set; } = null!;
    public Container StageHost { get; private set; } = null!;
    public Container CanvasOverlay { get; private set; } = null!;
    internal global::Haven.UI.Components.NativeHost FreehandToolsHost { get; private set; } = null!;
    internal global::Haven.UI.Components.NativeHost FreehandInputHost { get; private set; } = null!;
    public Container WorkspacePill { get; private set; } = null!;
    public HavenButton AdvancedButton { get; private set; } = null!;
    public Container AdvancedPanel { get; private set; } = null!;
    public Container ContextPill { get; private set; } = null!;
    public Container StructuredEditor { get; private set; } = null!;
    private readonly Container _tableProperties = new() { Name = "Present.Table.Properties", Layout = HavenLayout.Vertical };
    private readonly Container _chartProperties = new() { Name = "Present.Chart.Properties", Layout = HavenLayout.Vertical };
    private HavenButton _pinnedChart = null!, _liveChart = null!;
    public Input InlineTextInput { get; private set; } = null!;
    public Input TableRowsInput { get; private set; } = null!;
    public Input TableColumnsInput { get; private set; } = null!;
    public Input TableDataInput { get; private set; } = null!;
    public Input ChartDataInput { get; private set; } = null!;
    public Input ChartSourceWorkbookInput { get; private set; } = null!;
    public Input ChartSourceSheetInput { get; private set; } = null!;
    public Input ChartSourceRangeInput { get; private set; } = null!;
    public Input ChartSourceRevisionInput { get; private set; } = null!;
    public Container ExportPanel { get; private set; } = null!;
    public Container EquationPanel { get; private set; } = null!;
    public Input EquationLatexInput { get; private set; } = null!;
    public Input EquationAltInput { get; private set; } = null!;
    public Select ExportScopeSelect { get; private set; } = null!;
    public Input ExportFromInput { get; private set; } = null!;
    public Input ExportToInput { get; private set; } = null!;
    public HavenButton ExportNotesToggleButton { get; private set; } = null!;
    public Select ExportFormatSelect { get; private set; } = null!;
    public HavenText ExportCompatibilityText { get; private set; } = null!;
    // viii.2 narrow drawers: in-drawer close buttons, visible only in
    // narrow layout (the toolbar toggles reopen from the same identity).
    public HavenButton SlideRailCloseButton { get; private set; } = null!;
    private bool _chartSourceLive;
    private bool _exportIncludeNotes;
    public Container PlaybackOverlay { get; private set; } = null!;
    public PresentSlideCanvas PlaybackCanvas { get; private set; } = null!;
    public HavenText PlaybackNotes { get; private set; } = null!;
    public HavenButton PlaybackPreviousButton { get; private set; } = null!;
    public HavenButton PlaybackAdvanceButton { get; private set; } = null!;
    public HavenButton PlaybackExitButton { get; private set; } = null!;
    // Atlas editor composition (spec s8.B.c.i): slide-rail toggle, Properties
    // inspector, collapsible Slide Notes pane and the status/zoom row. These are
    // pure view state over the existing controls; none of them changes the
    // document, the active slide or the actual object selection.
    public HavenButton SlideRailToggleButton { get; private set; } = null!;
    public HavenButton PropertiesButton { get; private set; } = null!;
    public HavenButton MoreButton { get; private set; } = null!;
    public HavenButton InspectorCloseButton { get; private set; } = null!;
    public Container NotesPane { get; private set; } = null!;
    public HavenText NotesHeadingText { get; private set; } = null!;
    public HavenButton NotesCollapseButton { get; private set; } = null!;
    public HavenButton NotesToggleButton { get; private set; } = null!;
    public Container StatusBar { get; private set; } = null!;
    public HavenButton ZoomOutButton { get; private set; } = null!;
    public HavenButton ZoomInButton { get; private set; } = null!;
    public HavenButton ZoomFitButton { get; private set; } = null!;
    public Slider ZoomSlider { get; private set; } = null!;
    public Input ZoomPercentInput { get; private set; } = null!;
    private bool _slideRailVisible = true;
    private bool _narrowLayout;
    private bool _wideRail = true, _wideInspector;
    private bool _suppressViewState;
    private bool _inspectorVisible;
    private bool _notesVisible;
    private bool _suppressZoomSync;
    private int _notesSlideNumber;
    public Container StatisticsPanel { get; private set; } = null!;
    public HavenText StatisticsText { get; private set; } = null!;
    public HavenButton StatisticsScopeButton { get; private set; } = null!;
    public HavenButton StatisticsExcludeButton { get; private set; } = null!;
    public Input StatisticsWpmInput { get; private set; } = null!;
    public Container HelpPanel { get; private set; } = null!;
    public HavenText VersionsText { get; private set; } = null!;
    public Container VersionsPanel { get; private set; } = null!;
    private string _statisticsScope = "All slides";
    public Container ActionsPanel { get; private set; } = null!;
    public HavenText ActionsDiagnosticsText { get; private set; } = null!;
    public HavenText ActionsPreviewText { get; private set; } = null!;
    private Container? _actionNodesContainer;
    private Select? _actionFromSelect;
    private Select? _actionToSelect;
    private Select? _actionTargetSlideSelect;
    private Input? _actionDurationInput;
    private Guid? _selectedActionNodeId;
    private Guid[] _actionNodeIds = [];
    private Guid[] _actionSlideIds = [];
    public Container VariantsPanel { get; private set; } = null!;
    private Container? _variantBranchesContainer;
    private Container? _variantDiffsContainer;
    private Select? _variantSourceSelect;
    private Select? _variantTargetSelect;
    private Input? _variantNameInput;
    private Guid? _selectedVariantId;
    private Guid[] _variantIds = [];
    private PresentVariantComparison? _variantComparison;
    private readonly HashSet<Guid> _variantIncluded = [];
    private readonly Dictionary<Guid, PresentMergeResolution> _variantResolutions = [];
    private bool _statisticsExcludeHidden = true;
    private double _statisticsWpm = 130;
    private Container _notesHeader = null!;
    private HavenText _notesPrivate = null!;
    private Container _exportBody = null!;
    private bool _compactNotesHeader;
    private string _positionBase = string.Empty;
    private string _selectionSuffix = string.Empty;

    private void BuildInspectorHeader()
    {
        var inspectorHeader = new Container { Name = "Present.Inspector.Header", Layout = HavenLayout.Grid, Columns = "1fr 32px", Rows = "Auto" };
        inspectorHeader.SetValue(HavenProperties.Responsive, true);
        var inspectorTitle = new HavenText("Properties") { Level = TextLevel.H4 };
        inspectorTitle.SetValue(HavenProperties.FontSize, 15d);
        inspectorTitle.SetValue(HavenProperties.FontWeight, 650);
        inspectorTitle.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        inspectorHeader.Add(inspectorTitle);
        InspectorCloseButton = ActionButton("Present.Inspector.Close", "X", ButtonVariant.Ghost, () => SetInspectorVisible(false));
        DocumentOmnibar.ConfigureCommand(InspectorCloseButton, "close", "Close properties");
        InspectorCloseButton.SetValue(HavenProperties.Padding, HavenThickness.Zero);
        InspectorCloseButton.SetValue(HavenProperties.Column, 1);
        InspectorCloseButton.SetValue(HavenProperties.Width, HavenLength.Px(32));
        InspectorCloseButton.SetValue(HavenProperties.Height, HavenLength.Px(32));
        InspectorCloseButton.SetValue(HavenProperties.MinHeight, HavenLength.Px(32));
        inspectorHeader.Add(InspectorCloseButton);
        InspectorPane.Add(inspectorHeader);
        InlineTextInput = new Input { Name = "Present.InlineText", Multiline = true, Placeholder = "Type on the slide…" };
        InlineTextInput.Accessibility.AccessibleName = "Selected slide text";
        // Direct editing stays on the authored slide. Keep a keyboard-accessible
        // text field in Properties without covering the document or its handles.
        InlineTextInput.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        InlineTextInput.SetValue(HavenProperties.Height, HavenLength.Px(88));
        InlineTextInput.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px"));
        InlineTextInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        InlineTextInput.SetValue(HavenProperties.Background, "SurfaceRaised");
        InlineTextInput.SetValue(HavenProperties.BorderColor, "Accent");
        InlineTextInput.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        InlineTextInput.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(4)));
        InlineTextInput.TextChanged += OnInlineTextInvalidated;
        InspectorPane.Add(InlineTextInput);
        StructuredEditor = new Container { Name = "Present.StructuredEditor", Layout = HavenLayout.Vertical };
        StructuredEditor.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _tableProperties.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        _chartProperties.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        StructuredEditor.Add(_tableProperties);
        StructuredEditor.Add(_chartProperties);
        InspectorPane.Add(StructuredEditor);
    }

    private void BuildWorkspaceControls()
    {
        Root.SetValue(HavenProperties.Padding, HavenThickness.Parse("10px 16px 12px 16px"));
        Header.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        // Header, rail, stage, inspector and playback are created directly in
        // their final presentation tree. No collapsed shadow workspace.
        _presentOptions = ActionButton("Present.Header.PresentOptions", "", ButtonVariant.Ghost,
            () => ShowPresentationOptions(_presentOptions));
        EditorChrome = new Container { Name = "Present.EditorChrome", Layout = HavenLayout.Grid,
            Columns = "320px 1fr 320px", Rows = "1fr" };
        EditorChrome.SetValue(HavenProperties.Row, 0);
        EditorChrome.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        EditorChrome.SetValue(HavenProperties.Height, HavenLength.Px(64));
        EditorChrome.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 14px 10px 14px"));
        EditorChrome.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        EditorChrome.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        Root.Add(EditorChrome);
        MenuBar = new Container { Name = "Present.MenuBar", Layout = HavenLayout.Horizontal };
        SlideRailToggleButton = ActionButton("Present.Menu.SlideRail", "", ButtonVariant.Ghost, ToggleSlideRail);

        LibraryHost = new Container { Name = "Present.Library", Layout = HavenLayout.Vertical };
        LibraryHost.SetValue(HavenProperties.Row, 1);
        LibraryHost.SetValue(HavenProperties.MaxWidth, HavenLength.Px(1180));
        LibraryHost.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        LibraryHost.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        LibraryHost.SetValue(HavenProperties.Padding, HavenThickness.Parse("28px 28px"));
        LibraryHost.SetValue(HavenProperties.Gap, HavenLength.Px(18));
        LibraryHost.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        LibrarySearch = new Input { Name = "Present.Library.Search", Placeholder = "Search presentation titles" };
        LibrarySearch.Accessibility.AccessibleName = "Search local presentation titles";
        LibrarySearch.Invalidated += (_, _) =>
        {
            if (_disposed) return;
            var filter = LibrarySearch.Text?.Trim() ?? string.Empty;
            if (string.Equals(filter, _libraryFilter, StringComparison.Ordinal)) return;
            _libraryFilter = filter;
            RenderFilteredLibrary();
        };
        LibrarySearchSummary = new HavenText(string.Empty) { Name = "Present.Library.SearchSummary", Level = TextLevel.Caption };
        PinnedDecks = DeckGallery("Present.Library.Pinned");
        RecentDecks = DeckGallery("Present.Library.Recent");
        Root.Add(LibraryHost);

        WorkspaceHost = new Container { Name = "Present.Workspace", Layout = HavenLayout.Grid, Columns = "190px 1fr", Rows = "1fr" };
        WorkspaceHost.SetValue(HavenProperties.Row, 1);
        WorkspaceHost.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        WorkspaceHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);

        SlideRail = new Container { Name = "Present.SlideRail", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto 1fr Auto Auto" };
        SlideRail.SetValue(HavenProperties.Column, 0);
        SlideRail.SetValue(HavenProperties.Responsive, true);
        SlideRail.SetValue(HavenProperties.Background, "SurfaceRaised");
        SlideRail.SetValue(HavenProperties.BorderColor, "Border");
        SlideRail.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        SlideRail.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        SlideRail.SetValue(HavenProperties.Padding, HavenThickness.Parse("10px"));
        SlideRail.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        SlideRail.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        SlideRail.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        // Spec s8.B.c.ii.1: the rail heading carries a plus button for a new
        // slide; the rail footer keeps its own New slide button after the rows.
        var slidesHeadingRow = new Container { Name = "Present.SlideRail.Heading", Layout = HavenLayout.Grid, Columns = "1fr Auto Auto", Rows = "Auto" };
        slidesHeadingRow.SetValue(HavenProperties.Responsive, true);
        var slidesHeading = SectionHeading("Slides");
        slidesHeading.SetValue(HavenProperties.FontSize, 13d);
        slidesHeading.SetValue(HavenProperties.FontWeight, 650);
        slidesHeading.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        slidesHeadingRow.Add(slidesHeading);
        var newSlideAtTop = ActionButton("Present.SlideRail.New", "+", ButtonVariant.Ghost, () => AddSlideRequested?.Invoke(this, EventArgs.Empty));
        newSlideAtTop.Accessibility.AccessibleName = "New slide";
        newSlideAtTop.SetValue(HavenProperties.Column, 1);
        newSlideAtTop.SetValue(HavenProperties.Width, HavenLength.Px(32));
        newSlideAtTop.SetValue(HavenProperties.Height, HavenLength.Px(32));
        newSlideAtTop.SetValue(HavenProperties.MinHeight, HavenLength.Px(32));
        newSlideAtTop.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        slidesHeadingRow.Add(newSlideAtTop);
        SlideRailCloseButton = ActionButton("Present.SlideRail.CloseDrawer", "Close", ButtonVariant.Ghost, () => SetSlideRailVisible(false));
        SlideRailCloseButton.Accessibility.AccessibleName = "Close slide rail drawer";
        SlideRailCloseButton.SetValue(HavenProperties.Column, 2);
        SlideRailCloseButton.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        SlideRailCloseButton.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        slidesHeadingRow.Add(SlideRailCloseButton);
        SlideRail.Add(slidesHeadingRow);
        SlideNavigator.SetValue(HavenProperties.Row, 1);
        SlideNavigator.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        SlideNavigator.SetValue(HavenProperties.Responsive, true);
        SlideNavigator.ClearValue(HavenProperties.Height, HavenValueSource.Explicit);
        SlideRail.Add(SlideNavigator);
        AddSlideButton.SetValue(HavenProperties.Row, 2);
        AddSlideButton.Content = "New slide";
        AddSlideButton.IconKey = "plus";
        AddSlideButton.Variant = ButtonVariant.Tertiary;
        AddSlideButton.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 16px"));
        AddSlideButton.SetValue(HavenProperties.Height, HavenLength.Px(36));
        AddSlideButton.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(18)));
        SlideRail.Add(AddSlideButton);
        DeleteSlideButton.SetValue(HavenProperties.Row, 3);
        // Destructive slide actions remain on the slide menu.
        DeleteSlideButton.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        DeleteSlideButton.Variant = ButtonVariant.Ghost;
        SlideRail.Add(DeleteSlideButton);
        PolishSlideRail();
        WorkspaceHost.Add(SlideRail);

        StageHost = new Container { Name = "Present.Stage", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "1fr Auto Auto" };
        StageHost.SetValue(HavenProperties.Column, 1);
        StageHost.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        CanvasOverlay = new Container { Name = "Present.Stage.CanvasOverlay", Layout = HavenLayout.Overlay };
        CanvasOverlay.SetValue(HavenProperties.Row, 0);
        // A fixed 500px stage plus 430px canvas minimum forced the bottom row outside
        // the available app viewport. Like Atlas minmax(0,1fr), the paper now fits the actual row.
        CanvasOverlay.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        CanvasOverlay.SetValue(HavenProperties.Responsive, true);
        CanvasOverlay.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        SlideCanvas.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        SlideCanvas.SetValue(HavenProperties.Responsive, true);
        CanvasOverlay.Add(SlideCanvas);
        // Typed CUI input slot follows measured paper bounds; the existing slide scene still paints ink.
        FreehandInputHost = new global::Haven.UI.Components.NativeHost { Name = "Present.Freehand.Input" };
        FreehandInputHost.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
        FreehandInputHost.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
        FreehandInputHost.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Start);
        FreehandInputHost.SetValue(HavenProperties.ZIndex, 45);
        FreehandInputHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        CanvasOverlay.Add(FreehandInputHost);

        WorkspacePill = new Container { Name = "Present.Output", Layout = HavenLayout.Horizontal };
        _insert = ActionButton("Present.Insert", "Insert", ButtonVariant.Ghost, () => ShowInsertMenu(_insert));
        // One compact CUI drawing command slot inside the existing unified toolbar.
        FreehandToolsHost = new global::Haven.UI.Components.NativeHost { Name = "Present.Freehand.Tools" };
        FreehandToolsHost.SetValue(HavenProperties.Width, HavenLength.Px(164));
        FreehandToolsHost.SetValue(HavenProperties.Height, HavenLength.Px(34));
        FreehandToolsHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        AdvancedButton = ActionButton("Present.Workspace.Design", "Actions", ButtonVariant.Ghost,
            () => SetActionsVisible(ActionsPanel.GetValue<HavenVisibility>(HavenProperties.Visibility) != HavenVisibility.Visible));
        AdvancedButton.Accessibility.AccessibleName = "Slide actions";
        PropertiesButton = ActionButton("Present.Workspace.Properties", "Properties", ButtonVariant.Ghost, ToggleInspector);
        MoreButton = ActionButton("Present.Workspace.More", "", ButtonVariant.Ghost, () => ShowMoreMenu(MoreButton));

        AdvancedPanel = new Container { Name = "Present.AdvancedPanel", Layout = HavenLayout.Vertical };
        AdvancedPanel.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
        AdvancedPanel.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.End);
        AdvancedPanel.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Start);
        AdvancedPanel.SetValue(HavenProperties.Width, HavenLength.Px(340));
        AdvancedPanel.SetValue(HavenProperties.MaxHeight, HavenLength.Px(720));
        AdvancedPanel.SetValue(HavenProperties.Margin, HavenThickness.Parse("64px 12px 0px 0px"));
        AdvancedPanel.SetValue(HavenProperties.Padding, HavenThickness.Parse("14px"));
        AdvancedPanel.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        AdvancedPanel.SetValue(HavenProperties.Background, "SurfaceRaised");
        AdvancedPanel.SetValue(HavenProperties.BorderColor, "Border");
        AdvancedPanel.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        AdvancedPanel.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        AdvancedPanel.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        AdvancedPanel.VerticalScrollBarEnabled = true;
        AdvancedPanel.SetValue(HavenProperties.ZIndex, 200);
        AdvancedPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        AdvancedPanel.Add(SharedInkPreviewHost);
        AdvancedPanel.Add(DesignPlaybackControls);
        CanvasOverlay.Add(AdvancedPanel);

        ContextPill = new Container { Name = "Present.ContextPill", Layout = HavenLayout.Horizontal };
        _contextBoldButton = ActionButton("Present.Context.Bold", "B", ButtonVariant.Ghost, () => BoldRequested?.Invoke(this, EventArgs.Empty));
        _contextItalicButton = ActionButton("Present.Context.Italic", "I", ButtonVariant.Ghost, () => ItalicRequested?.Invoke(this, EventArgs.Empty));
        _shapeFillButton = ActionButton("Present.Context.Shape.Fill", "Fill", ButtonVariant.Tertiary, () => ShowShapeFillMenu(_shapeFillButton));
        _shapeOutlineButton = ActionButton("Present.Context.Shape.Outline", "Outline", ButtonVariant.Ghost, () => ShowShapeOutlineMenu(_shapeOutlineButton));
        _shapeEditPointsButton = ActionButton("Present.Context.Shape.EditPoints", "Edit points", ButtonVariant.Ghost, ToggleVectorPointEditing);
        _contextCopyButton = ActionButton("Present.Context.Copy", "Copy", ButtonVariant.Ghost, () => CopyRequested?.Invoke(this, EventArgs.Empty));
        _contextArrangeButton = ActionButton("Present.Context.Arrange", "Arrange", ButtonVariant.Ghost, () => ShowArrangeMenu(_contextArrangeButton));
        _contextDeleteButton = ActionButton("Present.Context.Delete", "Delete", ButtonVariant.Ghost, () => DeleteObjectRequested?.Invoke(this, EventArgs.Empty));
        // Formatting belongs to the middle pill. Keep the slide free of floating command overlays.
        _tableProperties.Add(SectionHeading("Table"));
        _tableProperties.Add(Caption("Rows and columns"));
        var tableRow = new Container { Name = "Present.Table.Size", Layout = HavenLayout.Horizontal };
        tableRow.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        TableRowsInput = new Input { Name = "Present.Table.Rows", Placeholder = "Rows" };
        TableRowsInput.Accessibility.AccessibleName = "Table rows";
        TableRowsInput.SetValue(HavenProperties.Width, HavenLength.Px(70));
        TableColumnsInput = new Input { Name = "Present.Table.Columns", Placeholder = "Columns" };
        TableColumnsInput.Accessibility.AccessibleName = "Table columns";
        TableColumnsInput.SetValue(HavenProperties.Width, HavenLength.Px(80));
        tableRow.Add(TableRowsInput); tableRow.Add(TableColumnsInput);
        tableRow.Add(ActionButton("Present.Table.ApplySize", "Apply", ButtonVariant.Tertiary, ApplyTableSize));
        _tableProperties.Add(tableRow);
        TableDataInput = new Input { Name = "Present.Table.Data", Multiline = true, Placeholder = "Cell | Cell\nCell | Cell" };
        TableDataInput.Accessibility.AccessibleName = "Table cell data";
        TableDataInput.SetValue(HavenProperties.Height, HavenLength.Px(110));
        TableDataInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(110));
        _tableProperties.Add(Caption("Double-click a cell to edit it."));
        _tableProperties.Add(Caption("Use | between cells"));
        _tableProperties.Add(TableDataInput);
        _tableProperties.Add(ActionButton("Present.Table.ApplyData", "Apply table data", ButtonVariant.Tertiary, () => TableDataRequested?.Invoke(TableDataInput.Text)));
        _chartProperties.Add(SectionHeading("Chart"));
        var chartTypes = new Container { Name = "Present.Chart.Types", Layout = HavenLayout.Wrap };
        chartTypes.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        foreach (var type in new[] { PresentChartType.Column, PresentChartType.Bar, PresentChartType.Line, PresentChartType.Area, PresentChartType.Pie })
        {
            var captured = type;
            chartTypes.Add(ActionButton($"Present.Chart.{captured}", captured.ToString(), ButtonVariant.Ghost, () => ChartTypeRequested?.Invoke(captured)));
        }
        _chartProperties.Add(chartTypes);
        ChartDataInput = new Input { Name = "Present.Chart.Data", Multiline = true, Placeholder = "Category, value\nCategory, value" };
        ChartDataInput.Accessibility.AccessibleName = "Chart data";
        ChartDataInput.SetValue(HavenProperties.Height, HavenLength.Px(110));
        ChartDataInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(110));
        _chartProperties.Add(ChartDataInput);
        _chartProperties.Add(ActionButton("Present.Chart.ApplyData", "Apply chart data", ButtonVariant.Tertiary, () => ChartDataRequested?.Invoke(ChartDataInput.Text)));
        ChartSourceWorkbookInput = new Input { Name = "Present.Chart.SourceWorkbook", Placeholder = "Data workbook ID" };
        ChartSourceWorkbookInput.Accessibility.AccessibleName = "Chart Data source workbook identity";
        _chartProperties.Add(ChartSourceWorkbookInput);
        ChartSourceSheetInput = new Input { Name = "Present.Chart.SourceSheet", Placeholder = "Sheet or table" };
        ChartSourceSheetInput.Accessibility.AccessibleName = "Chart Data source sheet or table";
        _chartProperties.Add(ChartSourceSheetInput);
        ChartSourceRangeInput = new Input { Name = "Present.Chart.SourceRange", Placeholder = "Range, e.g. A1:B5" };
        ChartSourceRangeInput.Accessibility.AccessibleName = "Chart Data source range";
        _chartProperties.Add(ChartSourceRangeInput);
        ChartSourceRevisionInput = new Input { Name = "Present.Chart.SourceRevision", Placeholder = "Pinned revision (optional)" };
        ChartSourceRevisionInput.Accessibility.AccessibleName = "Chart pinned source revision";
        _chartProperties.Add(ChartSourceRevisionInput);
        var chartPolicyRow = new Container { Name = "Present.Chart.SourcePolicy", Layout = HavenLayout.Wrap };
        chartPolicyRow.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        var pinnedButton = ActionButton("Present.Chart.SourcePinned", "Pinned", ButtonVariant.Ghost, () =>
        {
            _chartSourceLive = false;
        });
        var liveButton = ActionButton("Present.Chart.SourceLive", "Live", ButtonVariant.Ghost, () =>
        {
            _chartSourceLive = true;
        });
        _pinnedChart = pinnedButton;
        _liveChart = liveButton;
        pinnedButton.SetState(HavenElementState.Selected, true);
        pinnedButton.Invoked += (_, _) => { pinnedButton.SetState(HavenElementState.Selected, true); liveButton.SetState(HavenElementState.Selected, false); };
        liveButton.Invoked += (_, _) => { liveButton.SetState(HavenElementState.Selected, true); pinnedButton.SetState(HavenElementState.Selected, false); };
        chartPolicyRow.Add(pinnedButton);
        chartPolicyRow.Add(liveButton);
        _chartProperties.Add(chartPolicyRow);
        _chartProperties.Add(ActionButton("Present.Chart.ApplySource", "Apply Data source", ButtonVariant.Tertiary, () =>
        {
            long? revision = long.TryParse((ChartSourceRevisionInput.Text ?? string.Empty).Trim(), out var parsed) ? parsed : null;
            ChartSourceRequested?.Invoke(ChartSourceWorkbookInput.Text ?? string.Empty,
                ChartSourceWorkbookInput.Text ?? string.Empty,
                ChartSourceSheetInput.Text ?? string.Empty,
                ChartSourceRangeInput.Text ?? string.Empty,
                _chartSourceLive, revision);
        }));

        BuildStatisticsPanel();
        BuildHelpAndVersionsPanels();
        BuildActionsPanel();
        BuildVariantsPanel();
        BuildExportPanel();
        BuildEquationPanel();

        // The sole presenter host is mounted directly over the authored stage.
        PresenterHost.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
        PresenterHost.SetValue(HavenProperties.ZIndex, 300);
        CanvasOverlay.Add(PresenterHost);

        StageHost.Add(CanvasOverlay);
        // Spec s8.B.c.ii.10 / Atlas selected state: Slide Notes expands below
        // the stage with a heading naming the active slide and a Collapse
        // action. It starts open-compact so notes stay editable by default;
        // collapsing returns its height to the stage (Fit recomputes from the
        // canvas bounds) without touching the selection or any notes draft.
        NotesPane = new Container { Name = "Present.NotesBar", Layout = HavenLayout.Vertical };
        NotesPane.SetValue(HavenProperties.Row, 1);
        NotesPane.SetValue(HavenProperties.Responsive, true);
        NotesPane.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        _notesHeader = new Container { Name = "Present.Notes.Header", Layout = HavenLayout.Grid, Columns = "Auto 1fr 180px Auto", Rows = "Auto" };
        _notesHeader.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        NotesHeadingText = new HavenText("Notes") { Name = "Present.Notes.Heading", Level = TextLevel.Caption };
        NotesHeadingText.SetValue(HavenProperties.FontWeight, 600);
        NotesHeadingText.SetValue(HavenProperties.Foreground, "TextSecondary");
        NotesHeadingText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        _notesHeader.Add(NotesHeadingText);
        _notesPrivate = new HavenText("Private to presenter") { Name = "Present.Notes.Private", Level = TextLevel.Caption };
        _notesPrivate.SetValue(HavenProperties.Column, 1);
        _notesPrivate.SetValue(HavenProperties.Foreground, "TextSecondary");
        _notesPrivate.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        _notesHeader.Add(_notesPrivate);
        SlideTitleInput.SetValue(HavenProperties.Column, 2);
        SlideTitleInput.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        SlideTitleInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(36));
        SlideTitleInput.SetValue(HavenProperties.FontSize, 13d);
        SlideTitleInput.Placeholder = "Slide name";
        _notesHeader.Add(SlideTitleInput);
        NotesCollapseButton = ActionButton("Present.Notes.Collapse", "Collapse", ButtonVariant.Ghost, () => SetNotesVisible(false));
        NotesCollapseButton.Accessibility.AccessibleName = "Collapse Slide Notes";
        NotesCollapseButton.SetValue(HavenProperties.Column, 3);
        _notesHeader.Add(NotesCollapseButton);
        NotesPane.Add(_notesHeader);
        NotesInput.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        NotesInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(54));
        NotesInput.SetValue(HavenProperties.MaxHeight, HavenLength.Px(92));
        NotesPane.Add(NotesInput);
        StageHost.Add(NotesPane);

        // Spec s8.B.c.i.8 / Atlas presentStatus: Slide Notes button at the
        // left, the active slide position (PositionText, now including the
        // actual selection description), then Zoom out, slider, percentage
        // or Fit, Zoom in and the icon-style Fit button on the right. Zoom
        // only changes the canvas view scale; it never alters authored sizes.
        StatusBar = new Container { Name = "Present.StatusBar", Layout = HavenLayout.Grid, Columns = "Auto 1fr Auto Auto 120px 64px Auto Auto", Rows = "Auto" };
        StatusBar.SetValue(HavenProperties.Row, 2);
        StatusBar.SetValue(HavenProperties.Responsive, true);
        StatusBar.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        NotesToggleButton = ActionButton("Present.Notes.Toggle", "Slide Notes", ButtonVariant.Ghost, ToggleNotesPane);
        NotesToggleButton.Accessibility.AccessibleName = "Collapse Slide Notes";
        NotesToggleButton.SetState(HavenElementState.Selected, true);
        StatusBar.Add(NotesToggleButton);
        PositionText.SetValue(HavenProperties.Column, 1);
        PositionText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        StatusBar.Add(PositionText);
        ZoomOutButton = ActionButton("Present.Zoom.Out", "-", ButtonVariant.Ghost, () => ApplyViewScale(SlideCanvas.ViewScale / 1.25d));
        ZoomOutButton.Accessibility.AccessibleName = "Zoom out";
        ZoomOutButton.SetValue(HavenProperties.Column, 3);
        StatusBar.Add(ZoomOutButton);
        ZoomSlider = new Slider { Name = "Present.Zoom.Slider", Minimum = .1d, Maximum = 4d, Step = .05d, Value = 1d };
        ZoomSlider.Accessibility.AccessibleName = "Zoom";
        ZoomSlider.SetValue(HavenProperties.Column, 4);
        ZoomSlider.SetValue(HavenProperties.Width, HavenLength.Px(120));
        ZoomSlider.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        ZoomSlider.ValueChanged += (_, _) => { if (!_suppressZoomSync && !_disposed) ApplyViewScale(ZoomSliderExplicitValue); };
        StatusBar.Add(ZoomSlider);
        ZoomPercentInput = new Input { Name = "Present.Zoom.Percentage", Placeholder = "Fit" };
        ZoomPercentInput.Accessibility.AccessibleName = "Zoom percentage, Fit";
        ZoomPercentInput.SetValue(HavenProperties.Column, 5);
        ZoomPercentInput.SetValue(HavenProperties.Width, HavenLength.Px(64));
        ZoomPercentInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        _suppressZoomSync = true;
        try { ZoomPercentInput.Text = "Fit"; } finally { _suppressZoomSync = false; }
        ZoomPercentInput.TextChanged += OnZoomPercentTextChanged;
        StatusBar.Add(ZoomPercentInput);
        ZoomInButton = ActionButton("Present.Zoom.In", "+", ButtonVariant.Ghost, () => ApplyViewScale(SlideCanvas.ViewScale * 1.25d));
        ZoomInButton.Accessibility.AccessibleName = "Zoom in";
        ZoomInButton.SetValue(HavenProperties.Column, 6);
        StatusBar.Add(ZoomInButton);
        ZoomFitButton = ActionButton("Present.Zoom.Fit", "Fit", ButtonVariant.Ghost, () => ApplyViewScale(1d));
        ZoomFitButton.Accessibility.AccessibleName = "Fit to window";
        ZoomFitButton.Accessibility.Description = "Fit slide to window";
        ZoomFitButton.SetValue(HavenProperties.Column, 7);
        DocumentOmnibar.ConfigureCommand(ZoomFitButton, "fit", "Fit to window");
        StatusBar.Add(ZoomFitButton);
        StageHost.Add(StatusBar);
        SetNotesVisible(false);
        WorkspaceHost.Add(StageHost);
        InspectorPane.SetValue(HavenProperties.Column, 2);
        InspectorPane.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        WorkspaceHost.Add(InspectorPane);
        Root.Add(WorkspaceHost);

        PlaybackOverlay = new Container { Name = "Present.Playback", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "1fr Auto" };
        PlaybackOverlay.SetValue(HavenProperties.Row, 0);
        PlaybackOverlay.SetValue(HavenProperties.RowSpan, 3);
        PlaybackOverlay.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
        PlaybackOverlay.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        PlaybackOverlay.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        PlaybackOverlay.SetValue(HavenProperties.Background, "Surface");
        PlaybackOverlay.SetValue(HavenProperties.ZIndex, 800);
        PlaybackOverlay.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        PlaybackCanvas = new PresentSlideCanvas { ShowEditorFrame = false };
        PlaybackCanvas.SetValue(HavenProperties.Row, 0);
        PlaybackCanvas.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        PlaybackOverlay.Add(PlaybackCanvas);
        var playbackBar = new Container { Name = "Present.Playback.Controls", Layout = HavenLayout.Grid, Columns = "Auto Auto 1fr Auto", Rows = "Auto" };
        playbackBar.SetValue(HavenProperties.Row, 1);
        playbackBar.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        playbackBar.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 12px"));
        playbackBar.SetValue(HavenProperties.MinHeight, HavenLength.Px(44));
        PlaybackPreviousButton = ActionButton("Present.Playback.Previous", "Previous", ButtonVariant.Ghost, () => PlaybackPreviousRequested?.Invoke(this, EventArgs.Empty));
        PlaybackAdvanceButton = ActionButton("Present.Playback.Next", "Next", ButtonVariant.Primary, () => PlaybackAdvanceRequested?.Invoke(this, EventArgs.Empty));
        PlaybackNotes = new HavenText { Name = "Present.Playback.Notes", Level = TextLevel.Caption };
        PlaybackNotes.SetValue(HavenProperties.Column, 2);
        PlaybackNotes.SetValue(HavenProperties.Foreground, "TextSecondary");
        PlaybackExitButton = ActionButton("Present.Playback.Exit", "Exit presentation", ButtonVariant.Tertiary, () => PlaybackExitRequested?.Invoke(this, EventArgs.Empty));
        PlaybackPreviousButton.SetValue(HavenProperties.Column, 0); PlaybackAdvanceButton.SetValue(HavenProperties.Column, 1); PlaybackExitButton.SetValue(HavenProperties.Column, 3);
        playbackBar.Add(PlaybackPreviousButton); playbackBar.Add(PlaybackAdvanceButton); playbackBar.Add(PlaybackNotes); playbackBar.Add(PlaybackExitButton);
        PlaybackOverlay.Add(playbackBar);
        Root.Add(PlaybackOverlay);
        ApplyWorkspacePolish();
    }

    // Distinguish an acknowledged library-only route from an absent or
    // incomplete document. The original scene owns these retained controls.
    internal bool IsLibraryDisplayed =>
        ReferenceEquals(LibraryHost.Parent, Root) &&
        ReferenceEquals(WorkspaceHost.Parent, Root) &&
        ReferenceEquals(EditorChrome.Parent, Root) &&
        LibraryHost.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Visible &&
        WorkspaceHost.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Collapsed &&
        EditorChrome.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Collapsed &&
        PlaybackOverlay.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Collapsed;

    public void SetLibrary(IReadOnlyList<PresentDocumentSummary> documents)
    {
        documents ??= Array.Empty<PresentDocumentSummary>();
        var libraryHost = LibraryHost ?? throw new InvalidOperationException("Presentation library controls are unavailable.");
        libraryHost.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        WorkspaceHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        SetEditorChromeVisible(false);
        PlaybackOverlay.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _libraryDocuments = documents.ToArray();
        RenderFilteredLibrary();
        StatusText.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        SetStatus(documents.Count == 0 ? "No presentations yet. Create one or import a PowerPoint file." : $"{documents.Count} presentation{(documents.Count == 1 ? string.Empty : "s")} available locally.");
    }

    private void RenderFilteredLibrary()
    {
        if (_disposed) return;
        var matches = _libraryDocuments.Where(document => _libraryFilter.Length == 0 ||
            document.Title.Contains(_libraryFilter, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        FillDeckGalleryPolished(PinnedDecks, matches.Where(document => document.Pinned));
        FillDeckGalleryPolished(RecentDecks, matches);
        LibrarySearchSummary.Content = _libraryFilter.Length == 0
            ? $"{matches.Length} local presentation{(matches.Length == 1 ? string.Empty : "s")}."
            : matches.Length == 0 ? "No local presentation titles match your search."
                : $"{matches.Length} of {_libraryDocuments.Length} local presentations match.";
    }

    public void SetWorkspaceDocument(PresentDocument document, int slideIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        LibraryHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        WorkspaceHost.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        SetEditorChromeVisible(true);
        PlaybackOverlay.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        StatisticsDocument = document;
        StatisticsSlideIndex = Math.Clamp(slideIndex, 0, Math.Max(0, document.Slides.Count - 1));
        CurrentSlideHidden = document.Slides[StatisticsSlideIndex].Hidden;
        RefreshStatisticsPanel();
        _notesSlideNumber = Math.Clamp(slideIndex, 0, Math.Max(0, document.Slides.Count - 1)) + 1;
        UpdateNotesHeading();
        StatusText.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
    }

    public void SetWorkspaceSelection(PresentDocument document, int slideIndex, IReadOnlyCollection<Guid> selectedElementIds)
    {
        var selected = selectedElementIds?.ToHashSet() ?? [];
        var slide = document.Slides[Math.Clamp(slideIndex, 0, document.Slides.Count - 1)];
        var elements = slide.Elements.Where(element => selected.Contains(element.Id)).ToArray();
        // The workspace-selection projection is the live sync point for the
        // precise inspector, statistics scope and skip state (the Phase2
        // document path updates the same fields with the same values).
        StatisticsDocument = document;
        StatisticsSlideIndex = Math.Clamp(slideIndex, 0, Math.Max(0, document.Slides.Count - 1));
        StatisticsSelectedIds = selected;
        CurrentSlideHidden = slide.Hidden;
        SyncPreciseInspector(document, elements);
        if (elements.Length == 1 && elements[0].Kind is PresentElementKind.Text or PresentElementKind.Shape)
            UnderlineButton.SetState(HavenElementState.Selected, elements[0].TextStyle.Underline);
        RefreshStatisticsPanel();
        // Pure projection of the actual selection the page passed in: the
        // status row describes it, this call never changes it.
        UpdateSelectionStatus(elements.Length, elements.Length == 1 ? ObjectKindLabel(elements[0]) : null);
        _shapeThemeColors = document.Theme.Colors;
        var single = elements.Length == 1 ? elements[0] : null;
        var isShape = single?.Kind == PresentElementKind.Shape;
        var isVector = isShape && single?.VectorShape is not null;
        _activeVectorElementId = isVector ? single!.Id : null;
        if (!isVector) SlideCanvas.SetVectorPointEditing(null);
        var pointEditing = isVector && SlideCanvas.VectorPointEditingElementId == single!.Id;
        _shapeEditPointsButton.SetState(HavenElementState.Selected, pointEditing);
        _shapeEditPointsButton.Content = pointEditing ? "Done" : "Edit points";
        _shapeEditPointsButton.Accessibility.AccessibleName = pointEditing ? "Finish editing vector points" : "Edit vector points";
        UpdateOmnibarSelection(single, elements.Length);
        SetContextVisibility(StructuredEditor, single?.Kind is PresentElementKind.Table or PresentElementKind.Chart);
        SetContextVisibility(_chartProperties, single?.Kind == PresentElementKind.Chart);
        SetContextVisibility(_tableProperties, single?.Kind == PresentElementKind.Table);
        StructuredEditor.SetValue(HavenProperties.Enabled, single is { Locked: false });

        _inlineTextElementId = elements.Length == 1 && elements[0].Kind == PresentElementKind.Text ? elements[0].Id : null;
        if (_inlineTextElementId is not null)
        {
            var element = elements[0];
            _suppressInlineText = true;
            try { InlineTextInput.Text = element.Text; } finally { _suppressInlineText = false; }
            InlineTextInput.SetValue(HavenProperties.Enabled, !element.Locked);
            InlineTextInput.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        }
        else InlineTextInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);

        if (elements.Length == 1 && elements[0].Kind == PresentElementKind.Table)
        {
            var table = elements[0].ReadTable();
            TableRowsInput.Text = table.Rows.ToString(System.Globalization.CultureInfo.InvariantCulture);
            TableColumnsInput.Text = table.Columns.ToString(System.Globalization.CultureInfo.InvariantCulture);
            TableDataInput.Text = DocumentTable.Delimited(DocumentTable.FromPresentation(table), '|');
            TableDataInput.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
            ChartDataInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        }
        else if (elements.Length == 1 && elements[0].Kind == PresentElementKind.Chart)
        {
            var chart = elements[0].ReadChart();
            var series = chart.Series.FirstOrDefault();
            TableDataInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            ChartDataInput.Text = string.Join("\n", chart.Categories.Select((category, index) => $"{category}, {(series is not null && index < series.Values.Count ? series.Values[index] : 0):0.###}"));
            if (ChartSourceWorkbookInput is not null)
            {
                ChartSourceWorkbookInput.Text = chart.SourceWorkbookId;
                ChartSourceSheetInput.Text = chart.SourceSheet;
                ChartSourceRangeInput.Text = chart.SourceRange;
                ChartSourceRevisionInput.Text = chart.SourceRevision?.ToString() ?? string.Empty;
                _chartSourceLive = chart.RevisionPolicy == PresentChartRevisionPolicy.Live;
                _pinnedChart.SetState(HavenElementState.Selected, !_chartSourceLive);
                _liveChart.SetState(HavenElementState.Selected, _chartSourceLive);
            }
            ChartDataInput.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        }
        else
        {
            TableDataInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            ChartDataInput.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        }
    }

    public void SetPlayback(PresentDocument document, PresentPlaybackFrame frame)
    {
        WorkspaceHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        SetEditorChromeVisible(false);
        StatusText.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        PlaybackOverlay.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        PlaybackCanvas.SetSlide(document, BuildPlaybackSlide(frame), Array.Empty<Guid>());
        PlaybackNotes.Content = $"Slide {frame.SlideNumber} of {frame.SlideCount} · reveal {frame.ActiveAnimations.Count}/{frame.Slide.Animations.Count} · {frame.Elapsed.ToString(@"mm\:ss")} · {frame.SpeakerNotes}";
    }

    public void HidePlayback()
    {
        PlaybackOverlay.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        WorkspaceHost.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        SetEditorChromeVisible(true);
        StatusText.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
    }

    private void SetEditorChromeVisible(bool visible)
    {
        var visibility = visible ? HavenVisibility.Visible : HavenVisibility.Collapsed;
        EditorChrome.SetValue(HavenProperties.Visibility, visibility);
        Header.SetValue(HavenProperties.Visibility, visibility);
        MenuBar.SetValue(HavenProperties.Visibility, visibility);
        WorkspacePill.SetValue(HavenProperties.Visibility, visibility);
    }

    private static Container DeckGallery(string name)
    {
        var gallery = new Container { Name = name, Layout = HavenLayout.Wrap };
        gallery.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        return gallery;
    }

    private static HavenText SectionHeading(string text)
    {
        var heading = new HavenText(text) { Level = TextLevel.H4 };
        heading.SetValue(HavenProperties.FontSize, 18d);
        return heading;
    }

    private static Container Pill(string name)
    {
        var pill = new Container { Name = name, Layout = HavenLayout.Horizontal };
        pill.SetValue(HavenProperties.Background, "SurfaceRaised");
        pill.SetValue(HavenProperties.BorderColor, "Border");
        pill.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        pill.SetValue(HavenProperties.Padding, HavenThickness.Parse("6px 8px"));
        pill.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        pill.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(22)));
        pill.SetValue(HavenProperties.Shadow, "Card");
        return pill;
    }

    private static HavenButton ActionButton(string name, string content, ButtonVariant variant, Action action)
    {
        var button = new HavenButton { Name = name, Content = content, Variant = variant };
        DocumentOmnibar.ConfigureFeedback(button);
        button.Accessibility.AccessibleName = content;
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        button.Invoked += (_, _) => action();
        return button;
    }

    private void ShowFileMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "File menu",
    [
        new PopupMenuItem("New presentation", () => NewDeckRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Open presentation…", () => ReturnToLibraryRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Import presentation…", () => ImportRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Save", () => SaveRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Save a copy", () => SaveCopyRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Export…", () => SetExportPanelVisible(true)),
        new PopupMenuItem("Version history", () => VersionHistoryRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Document tools", () => ShowDocumentToolsMenu(anchor)),
        new PopupMenuItem("Back to presentations", () => ReturnToLibraryRequested?.Invoke(this, EventArgs.Empty))
    ]);

    // s8.B.c.i.4 Document tools: the shared menu targets that Present can
    // honour today act on the real document; unavailable targets stay
    // labelled with their reason instead of simulating success.
    private void ShowDocumentToolsMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Document tools",
    [
        new PopupMenuItem("Document properties", () => ShowDocumentProperties()),
        new PopupMenuItem("Document theme", ToggleAdvancedPanel),
        new PopupMenuItem("Save as template — unavailable: templates are not connected to Present yet", () => { }, false, "", false),
        new PopupMenuItem("Comments — unavailable: no comment service connected to Present", () => { }, false, "", false)
    ]);

    private void ShowDocumentProperties()
    {
        var document = StatisticsDocument;
        if (document is null) { SetStatus("Open a presentation to see its document properties."); return; }
        SetStatus($"Document properties · {document.Title} · {document.Slides.Count} slide(s) · version {document.Version} · updated {document.UpdatedAt:yyyy-MM-dd HH:mm}");
    }

    private void ShowEditMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Edit menu",
    [
        new PopupMenuItem("Undo", () => UndoRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Redo", () => RedoRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Cut", () => CutRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Copy", () => CopyRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Paste", () => PasteRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Duplicate object", () => DuplicateObjectRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Select all objects", () => SelectAllObjectsRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Delete selected object", () => DeleteObjectRequested?.Invoke(this, EventArgs.Empty), true)
    ]);

    // Spec s8.B.c.i.6: View entries open or close their identified views
    // without changing content. Every entry below toggles a real panel.
    private void ShowViewMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "View menu",
    [
        new PopupMenuItem(_slideRailVisible ? "Hide slide rail" : "Show slide rail", () => SetSlideRailVisible(!_slideRailVisible)),
        new PopupMenuItem(_notesVisible ? "Collapse Slide Notes" : "Show Slide Notes", () => SetNotesVisible(!_notesVisible)),
        new PopupMenuItem(_inspectorVisible ? "Close Properties" : "Properties", () => SetInspectorVisible(!_inspectorVisible)),
        new PopupMenuItem("Design, transitions and animations", ToggleAdvancedPanel),
        new PopupMenuItem("Text statistics", () => SetStatisticsVisible(StatisticsPanel.GetValue<HavenVisibility>(HavenProperties.Visibility) != HavenVisibility.Visible)),
        new PopupMenuItem("Actions graph", () => SetActionsVisible(ActionsPanel.GetValue<HavenVisibility>(HavenProperties.Visibility) != HavenVisibility.Visible)),
        new PopupMenuItem("Variants", () => SetVariantsVisible(VariantsPanel.GetValue<HavenVisibility>(HavenProperties.Visibility) != HavenVisibility.Visible)),
        new PopupMenuItem("Fit to window", () => ApplyViewScale(1d)),
        new PopupMenuItem("Presentation library", () => ReturnToLibraryRequested?.Invoke(this, EventArgs.Empty))
    ]);

    private void ShowSlideMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Slide menu",
    [
        new PopupMenuItem("New slide", () => AddSlideRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem(CurrentSlideHidden ? "Include in presentation (currently skipped)" : "Skip in presentation", () => SkipSlideRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Layout and slide size", ToggleAdvancedPanel),
        new PopupMenuItem("Duplicate slide", () => DuplicateSlideRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Move earlier", () => MoveSlideEarlierRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Move later", () => MoveSlideLaterRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Delete slide", () => DeleteSlideRequested?.Invoke(this, EventArgs.Empty), true)
    ]);

    private static void SetContextVisibility(HavenElement element, bool visible) =>
        element.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);

    private void ToggleVectorPointEditing()
    {
        if (_activeVectorElementId is not { } id) return;
        var enable = SlideCanvas.VectorPointEditingElementId != id;
        SlideCanvas.SetVectorPointEditing(enable ? id : null);
        _shapeEditPointsButton.SetState(HavenElementState.Selected, enable);
        _shapeEditPointsButton.Content = enable ? "Done" : "Edit points";
        _shapeEditPointsButton.Accessibility.AccessibleName = enable ? "Finish editing vector points" : "Edit vector points";
        SetStatus(enable ? "Drag a point or curve handle." : "Drag the shape to move it, or use the handles to resize or rotate.");
        StageFocusRequested?.Invoke();
    }

    private void ShowShapeFillMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Shape fill",
    [
        new PopupMenuItem("No fill", () => ShapeFillRequested?.Invoke(null)),
        new PopupMenuItem("Accent 1", () => ShapeFillRequested?.Invoke(_shapeThemeColors.Accent1)),
        new PopupMenuItem("Accent 2", () => ShapeFillRequested?.Invoke(_shapeThemeColors.Accent2)),
        new PopupMenuItem("Accent 3", () => ShapeFillRequested?.Invoke(_shapeThemeColors.Accent3)),
        new PopupMenuItem("Accent 4", () => ShapeFillRequested?.Invoke(_shapeThemeColors.Accent4)),
        new PopupMenuItem("Accent 5", () => ShapeFillRequested?.Invoke(_shapeThemeColors.Accent5)),
        new PopupMenuItem("Accent 6", () => ShapeFillRequested?.Invoke(_shapeThemeColors.Accent6)),
        new PopupMenuItem("White", () => ShapeFillRequested?.Invoke("#FFFFFFFF")),
        new PopupMenuItem("Black", () => ShapeFillRequested?.Invoke("#FF202020"))
    ]);

    private void ShowShapeOutlineMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Shape outline",
    [
        new PopupMenuItem("No outline", () => ShapeStrokeRequested?.Invoke(null)),
        new PopupMenuItem("Accent 1", () => ShapeStrokeRequested?.Invoke(_shapeThemeColors.Accent1)),
        new PopupMenuItem("Accent 2", () => ShapeStrokeRequested?.Invoke(_shapeThemeColors.Accent2)),
        new PopupMenuItem("Accent 3", () => ShapeStrokeRequested?.Invoke(_shapeThemeColors.Accent3)),
        new PopupMenuItem("Dark", () => ShapeStrokeRequested?.Invoke("#FF202020")),
        new PopupMenuItem("Thin · 1 pt", () => ShapeStrokeWidthRequested?.Invoke(1)),
        new PopupMenuItem("Medium · 2 pt", () => ShapeStrokeWidthRequested?.Invoke(2)),
        new PopupMenuItem("Bold · 4 pt", () => ShapeStrokeWidthRequested?.Invoke(4)),
        new PopupMenuItem("Heavy · 8 pt", () => ShapeStrokeWidthRequested?.Invoke(8))
    ]);

    private void ShowArrangeMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Arrange menu",
    [
        new PopupMenuItem("Bring forward", () => BringForwardRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Send backward", () => SendBackwardRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Bring to front", () => BringFrontRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Send to back", () => SendBackRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Group", () => GroupRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Ungroup", () => UngroupRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Align left (selection bounds)", () => AlignLeftRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Align centre (selection bounds)", () => AlignCenterRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Align top (selection bounds)", () => AlignTopRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Align middle (selection bounds)", () => AlignMiddleRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Distribute horizontally", () => DistributeHorizontalRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Distribute vertically", () => DistributeVerticalRequested?.Invoke(this, EventArgs.Empty))
    ]);


    // s8.B.c.ii.10-11: Text statistics panel. Scope, hidden/skipped filter and
    // speaking rate are personal view preferences; recounting never edits content.
    private void BuildStatisticsPanel()
    {
        StatisticsPanel = new Container { Name = "Present.StatisticsPanel", Layout = HavenLayout.Vertical };
        StatisticsPanel.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
        StatisticsPanel.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.End);
        StatisticsPanel.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Start);
        StatisticsPanel.SetValue(HavenProperties.Width, HavenLength.Px(300));
        StatisticsPanel.SetValue(HavenProperties.Margin, HavenThickness.Parse("64px 12px 0px 0px"));
        StatisticsPanel.SetValue(HavenProperties.Padding, HavenThickness.Parse("14px"));
        StatisticsPanel.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        StatisticsPanel.SetValue(HavenProperties.Background, "SurfaceRaised");
        StatisticsPanel.SetValue(HavenProperties.BorderColor, "Border");
        StatisticsPanel.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        StatisticsPanel.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        StatisticsPanel.SetValue(HavenProperties.Shadow, "Card");
        StatisticsPanel.SetValue(HavenProperties.ZIndex, 190);
        StatisticsPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        var heading = new Container { Name = "Present.Statistics.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        var title = new HavenText("Text statistics") { Level = TextLevel.H4 };
        title.SetValue(HavenProperties.FontSize, 15d);
        title.SetValue(HavenProperties.FontWeight, 650);
        heading.Add(title);
        var close = ActionButton("Present.Statistics.Close", "X", ButtonVariant.Ghost, () => SetStatisticsVisible(false));
        close.Accessibility.AccessibleName = "Close Text statistics";
        close.SetValue(HavenProperties.Column, 1);
        heading.Add(close);
        StatisticsPanel.Add(heading);
        StatisticsScopeButton = ActionButton("Present.Statistics.Scope", "Scope: All slides", ButtonVariant.Secondary, ShowStatisticsScopeMenu);
        StatisticsScopeButton.Accessibility.AccessibleName = "Statistics scope";
        StatisticsPanel.Add(StatisticsScopeButton);
        StatisticsExcludeButton = ActionButton("Present.Statistics.ExcludeHidden", "Exclude hidden/skipped slides: On", ButtonVariant.Ghost, () =>
        {
            _statisticsExcludeHidden = !_statisticsExcludeHidden;
            StatisticsExcludeButton.Content = $"Exclude hidden/skipped slides: {(_statisticsExcludeHidden ? "On" : "Off")}";
            StatisticsExcludeButton.SetState(HavenElementState.Selected, _statisticsExcludeHidden);
            RefreshStatisticsPanel();
        });
        StatisticsExcludeButton.SetState(HavenElementState.Selected, true);
        StatisticsPanel.Add(StatisticsExcludeButton);
        StatisticsWpmInput = new Input { Name = "Present.Statistics.WordsPerMinute", Placeholder = "Words per minute (130)" };
        StatisticsWpmInput.Accessibility.AccessibleName = "Words per minute for speaking estimate";
        StatisticsWpmInput.Text = "130";
        StatisticsWpmInput.Invalidated += (_, _) =>
        {
            if (_disposed) return;
            var text = StatisticsWpmInput.Text?.Trim() ?? string.Empty;
            if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rate)
                && double.IsFinite(rate) && rate > 0)
            {
                _statisticsWpm = rate;
                RefreshStatisticsPanel();
            }
            else SetStatus("Words per minute must be a positive number. Your entry is kept.");
        };
        StatisticsPanel.Add(StatisticsWpmInput);
        StatisticsText = new HavenText { Name = "Present.Statistics.Text", Level = TextLevel.Caption };
        StatisticsPanel.Add(StatisticsText);
        CanvasOverlay.Add(StatisticsPanel);
    }

    private void ShowStatisticsScopeMenu()
    {
        var scopes = new[] { "Selection", "Current slide", "Current notes", "All slides", "All notes", "Slides and notes" };
        ShowWorkspacePopup(StatisticsScopeButton, "Statistics scope",
            scopes.Select(scope => new PopupMenuItem(scope, () =>
            {
                _statisticsScope = scope;
                StatisticsScopeButton.Content = $"Scope: {scope}";
                RefreshStatisticsPanel();
            })).ToArray());
    }

    public void RefreshStatisticsPanel()
    {
        if (StatisticsText is null || StatisticsDocument is null) return;
        static (int Words, int WithSpaces, int WithoutSpaces) Count(string text)
        {
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            var without = text.Count(character => !char.IsWhiteSpace(character));
            return (words, text.Length, without);
        }
        static string SlideText(PresentSlide slide) =>
            string.Join("\n", new[] { slide.Title }.Concat(slide.Elements.Select(element => element.Text)));
        var document = StatisticsDocument;
        var slide = document.Slides[Math.Clamp(StatisticsSlideIndex, 0, document.Slides.Count - 1)];
        var slidesForScope = document.Slides.Where(active => !_statisticsExcludeHidden || !active.Hidden).ToArray();
        var selectedText = string.Join("\n", slide.Elements.Where(element => StatisticsSelectedIds.Contains(element.Id)).Select(element => element.Text));
        string slideScopeText, notesScopeText;
        var hiddenTag = slide.Hidden ? " (Hidden/skipped)" : string.Empty;
        switch (_statisticsScope)
        {
            case "Selection":
                if (string.IsNullOrWhiteSpace(selectedText))
                {
                    StatisticsText.Content = "Select text first";
                    return;
                }
                slideScopeText = selectedText; notesScopeText = string.Empty; break;
            case "Current slide": slideScopeText = SlideText(slide); notesScopeText = string.Empty; break;
            case "Current notes": slideScopeText = string.Empty; notesScopeText = slide.SpeakerNotes; break;
            case "All notes": slideScopeText = string.Empty; notesScopeText = string.Join("\n", slidesForScope.Select(active => active.SpeakerNotes)); break;
            case "Slides and notes":
                slideScopeText = string.Join("\n", slidesForScope.Select(SlideText));
                notesScopeText = string.Join("\n", slidesForScope.Select(active => active.SpeakerNotes)); break;
            default: // All slides
                slideScopeText = string.Join("\n", slidesForScope.Select(SlideText)); notesScopeText = string.Empty; break;
        }
        var slideCounts = Count(slideScopeText);
        var noteCounts = Count(notesScopeText);
        var total = (Words: slideCounts.Words + noteCounts.Words, WithSpaces: slideCounts.WithSpaces + noteCounts.WithSpaces, WithoutSpaces: slideCounts.WithoutSpaces + noteCounts.WithoutSpaces);
        var lines = new List<string>
        {
            $"Scope: {_statisticsScope}{(slideScopeText.Length > 0 && slide.Hidden && _statisticsScope.StartsWith("Current", StringComparison.Ordinal) ? hiddenTag : string.Empty)}",
            $"Words: {total.Words}",
            $"Characters with spaces: {total.WithSpaces}",
            $"Characters without spaces: {total.WithoutSpaces}"
        };
        if (_statisticsScope == "Slides and notes")
        {
            lines.Add($"Slide text: {slideCounts.Words} words");
            lines.Add($"Speaker notes: {noteCounts.Words} words");
        }
        lines.Add("Speaking estimate (estimate only)");
        lines.Add(noteCounts.Words == 0
            ? "No notes in this scope"
            : $"Notes speaking time: {noteCounts.Words / _statisticsWpm:0.#} min at {_statisticsWpm:0} words per minute");
        StatisticsText.Content = string.Join("\n", lines);
    }

    private void BuildHelpAndVersionsPanels()
    {
        HelpPanel = OverlayPanel("Present.HelpPanel", 200);
        var helpTitle = new HavenText("Present help") { Level = TextLevel.H4 };
        helpTitle.SetValue(HavenProperties.FontSize, 15d);
        helpTitle.SetValue(HavenProperties.FontWeight, 650);
        HelpPanel.Add(helpTitle);
        var helpBody = new HavenText(
            "Keyboard shortcuts\n" +
            "Slide rail: Up/Down select a slide, Home/End jump to first/last, Ctrl+Up/Down reorder, Shift+Up/Down extend selection, Escape cancels a drag.\n" +
            "On the slide: Enter or double-click edits text; Escape leaves text editing, then clears selection.\n\n" +
            "Present help\n" +
            "File saves and exports. Insert adds content to the current slide. The Present button plays from the current slide. Slide Notes stay private to the presenter unless an export profile includes them.") { Name = "Present.Help.Text", Level = TextLevel.Caption };
        HelpPanel.Add(helpBody);
        HelpPanel.Add(ActionButton("Present.Help.Close", "Close", ButtonVariant.Secondary, () => SetHelpVisible(false)));
        CanvasOverlay.Add(HelpPanel);

        VersionsPanel = OverlayPanel("Present.VersionsPanel", 201);
        var versionsTitle = new HavenText("Version history") { Level = TextLevel.H4 };
        versionsTitle.SetValue(HavenProperties.FontSize, 15d);
        versionsTitle.SetValue(HavenProperties.FontWeight, 650);
        VersionsPanel.Add(versionsTitle);
        VersionsText = new HavenText { Name = "Present.Versions.Text", Level = TextLevel.Caption };
        VersionsPanel.Add(VersionsText);
        VersionsPanel.Add(ActionButton("Present.Versions.Close", "Close", ButtonVariant.Secondary,
            () => VersionsPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed)));
        CanvasOverlay.Add(VersionsPanel);
    }

    private static Container OverlayPanel(string name, int zIndex)
    {
        var panel = new Container { Name = name, Layout = HavenLayout.Vertical };
        panel.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
        panel.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.End);
        panel.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Start);
        panel.SetValue(HavenProperties.Width, HavenLength.Px(340));
        panel.SetValue(HavenProperties.Margin, HavenThickness.Parse("64px 12px 0px 0px"));
        panel.SetValue(HavenProperties.Padding, HavenThickness.Parse("14px"));
        panel.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        panel.SetValue(HavenProperties.Background, "SurfaceRaised");
        panel.SetValue(HavenProperties.BorderColor, "Border");
        panel.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        panel.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        panel.SetValue(HavenProperties.Shadow, "Card");
        panel.SetValue(HavenProperties.ZIndex, zIndex);
        panel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        return panel;
    }


    // s8.B.c.v Actions workspace: catalogue, node selection, typed connect,
    // inspector, diagnostics and isolated preview. Opening/selecting never
    // executes an action; Preview runs the snapshot runner only.
    private void BuildActionsPanel()
    {
        ActionsPanel = OverlayPanel("Present.ActionsPanel", 210);
        ActionsPanel.SetValue(HavenProperties.Width, HavenLength.Px(360));
        var heading = new Container { Name = "Present.Actions.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        var title = new HavenText("Actions") { Level = TextLevel.H4 };
        title.SetValue(HavenProperties.FontSize, 15d);
        title.SetValue(HavenProperties.FontWeight, 650);
        heading.Add(title);
        var close = ActionButton("Present.Actions.Close", "X", ButtonVariant.Ghost, () => SetActionsVisible(false));
        close.Accessibility.AccessibleName = "Close Actions";
        close.SetValue(HavenProperties.Column, 1);
        heading.Add(close);
        ActionsPanel.Add(heading);
        var info = new HavenText { Name = "Present.Actions.Info", Level = TextLevel.Caption };
        info.SetValue(HavenProperties.Foreground, "TextSecondary");
        ActionsPanel.Add(info);
        ActionsPanel.SetValue(HavenProperties.Name, "Present.ActionsPanel");
        var catalogue = ActionButton("Present.Actions.Add", "Add action…", ButtonVariant.Secondary, ShowActionCatalogue);
        catalogue.Accessibility.AccessibleName = "Add action node";
        ActionsPanel.Add(catalogue);
        var buildTransitions = ActionButton("Present.Actions.BuildTransitions", "Build transition actions", ButtonVariant.Secondary,
            () => BuildTransitionActionsRequested?.Invoke(this, EventArgs.Empty));
        buildTransitions.Accessibility.AccessibleName = "Build transition-owned action nodes from slide transitions";
        ActionsPanel.Add(buildTransitions);
        _actionNodesContainer = new Container { Name = "Present.Actions.Nodes", Layout = HavenLayout.Wrap };
        _actionNodesContainer.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        ActionsPanel.Add(_actionNodesContainer);
        _actionDurationInput = new Input { Name = "Present.Actions.Duration", Placeholder = "Duration (s)" };
        _actionDurationInput.Accessibility.AccessibleName = "Selected action duration in seconds";
        _actionDurationInput.Invalidated += (_, _) =>
        {
            if (_suppressChanges) return;
            if (_selectedActionNodeId is { } nodeId
                && double.TryParse((_actionDurationInput.Text ?? string.Empty).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                && double.IsFinite(seconds) && seconds >= 0 && seconds <= 120)
                ActionNodeDurationRequested?.Invoke(nodeId, seconds);
            else if (_selectedActionNodeId is not null)
                SetStatus("Action duration must be a finite number from 0 to 120 seconds. Your entry is kept.");
        };
        ActionsPanel.Add(_actionDurationInput);
        _actionTargetSlideSelect = new Select { Name = "Present.Actions.TargetSlide" };
        _actionTargetSlideSelect.Accessibility.AccessibleName = "Selected action target slide";
        _actionTargetSlideSelect.SelectionChanged += (_, _) =>
        {
            if (_suppressChanges) return;
            if (_selectedActionNodeId is { } nodeId && _actionTargetSlideSelect.SelectedIndex >= 0
                && _actionTargetSlideSelect.SelectedIndex < _actionSlideIds.Length)
                ActionNodeTargetSlideRequested?.Invoke(nodeId, _actionSlideIds[_actionTargetSlideSelect.SelectedIndex]);
        };
        ActionsPanel.Add(_actionTargetSlideSelect);
        ActionsPanel.Add(ActionButton("Present.Actions.DeleteNode", "Delete selected action", ButtonVariant.Ghost, () =>
        {
            if (_selectedActionNodeId is { } nodeId) ActionNodeDeleteRequested?.Invoke(nodeId);
        }));
        var connectRow = new Container { Name = "Present.Actions.ConnectRow", Layout = HavenLayout.Wrap };
        connectRow.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        _actionFromSelect = new Select { Name = "Present.Actions.From" };
        _actionFromSelect.Accessibility.AccessibleName = "Connect from node";
        _actionToSelect = new Select { Name = "Present.Actions.To" };
        _actionToSelect.Accessibility.AccessibleName = "Connect to node";
        connectRow.Add(_actionFromSelect);
        connectRow.Add(_actionToSelect);
        connectRow.Add(ActionButton("Present.Actions.Connect", "Connect", ButtonVariant.Secondary, () =>
        {
            if (_actionFromSelect.SelectedIndex >= 0 && _actionToSelect.SelectedIndex >= 0
                && _actionFromSelect.SelectedIndex < _actionNodeIds.Length
                && _actionToSelect.SelectedIndex < _actionNodeIds.Length)
                ActionConnectRequested?.Invoke(_actionNodeIds[_actionFromSelect.SelectedIndex], _actionNodeIds[_actionToSelect.SelectedIndex]);
        }));
        ActionsPanel.Add(connectRow);
        ActionsDiagnosticsText = new HavenText { Name = "Present.Actions.Diagnostics", Level = TextLevel.Caption };
        ActionsPanel.Add(ActionsDiagnosticsText);
        var previewRow = new Container { Name = "Present.Actions.PreviewRow", Layout = HavenLayout.Wrap };
        previewRow.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        previewRow.Add(ActionButton("Present.Actions.Preview", "Preview", ButtonVariant.Primary,
            () => ActionsPreviewRequested?.Invoke(this, EventArgs.Empty)));
        previewRow.Add(ActionButton("Present.Actions.ResetPreview", "Reset preview", ButtonVariant.Ghost,
            () => ActionsPreviewText.Content = "No preview run yet."));
        ActionsPanel.Add(previewRow);
        ActionsPreviewText = new HavenText("No preview run yet.") { Name = "Present.Actions.PreviewLog", Level = TextLevel.Caption };
        ActionsPanel.Add(ActionsPreviewText);
        CanvasOverlay.Add(ActionsPanel);
    }


    // s8.B.c.viii.1 export scope: All / Selected / validated range, notes off
    // by default. The panel commits nothing until Export is activated;
    // the page then opens the format picker for the scoped snapshot.
    private void BuildExportPanel()
    {
        // Use the complete authored stage viewport, not only the paper row.
        // The Notes and status rows must not reduce the export scroll body.
        // Private presenter ownership suspends this overlay until editing resumes.
        ExportPanel = OverlayPanel("Present.ExportPanel", 280);
        ExportPanel.Layout = HavenLayout.Grid;
        ExportPanel.Columns = "1fr";
        ExportPanel.Rows = "Auto 1fr Auto";
        ExportPanel.GridTrackExtent = HavenGridTrackExtent.Viewport;
        ExportPanel.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Stretch);
        ExportPanel.SetValue(HavenProperties.Margin, HavenThickness.Parse("12px 12px 12px 0px"));
        ExportPanel.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        var heading = new Container { Name = "Present.Export.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        var title = new HavenText("Export presentation") { Level = TextLevel.H4 };
        title.SetValue(HavenProperties.FontSize, 15d);
        title.SetValue(HavenProperties.FontWeight, 650);
        heading.Add(title);
        var close = ActionButton("Present.Export.Close", "X", ButtonVariant.Ghost, () => SetExportPanelVisible(false));
        close.Accessibility.AccessibleName = "Close Export";
        close.SetValue(HavenProperties.Column, 1);
        heading.Add(close);
        ExportPanel.Add(heading);
        _exportBody = new Container { Name = "Present.Export.Body", Layout = HavenLayout.Vertical };
        _exportBody.SetValue(HavenProperties.Row, 1);
        _exportBody.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        _exportBody.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        _exportBody.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        ExportPanel.Add(_exportBody);
        _exportBody.Add(Caption("Slides"));
        ExportScopeSelect = new Select { Name = "Present.Export.Scope", Items = new[] { "All slides", "Selected slide", "Range" } };
        ExportScopeSelect.SelectedFill = "AccentSubtle";
        ExportScopeSelect.Accessibility.AccessibleName = "Export slide scope";
        ExportScopeSelect.SelectedIndex = 0;
        _exportBody.Add(ExportScopeSelect);
        var fromLabel = Caption("First slide");
        _exportBody.Add(fromLabel);
        ExportFromInput = new Input { Name = "Present.Export.From", Placeholder = "First slide" };
        ExportFromInput.Accessibility.AccessibleName = "Export range from slide number";
        _exportBody.Add(ExportFromInput);
        var toLabel = Caption("Last slide");
        _exportBody.Add(toLabel);
        ExportToInput = new Input { Name = "Present.Export.To", Placeholder = "Last slide" };
        ExportToInput.Accessibility.AccessibleName = "Export range to slide number";
        _exportBody.Add(ExportToInput);
        ExportNotesToggleButton = ActionButton("Present.Export.IncludeNotes", "Include speaker notes: Off", ButtonVariant.Ghost, () =>
        {
            _exportIncludeNotes = !_exportIncludeNotes;
            ExportNotesToggleButton.Content = $"Include speaker notes: {(_exportIncludeNotes ? "On" : "Off")}";
            ExportNotesToggleButton.SetState(HavenElementState.Selected, _exportIncludeNotes);
        });
        _exportBody.Add(ExportNotesToggleButton);
        // viii.1 preflight: the compatibility report for the chosen format is
        // shown here before any derived output is created.
        _exportBody.Add(Caption("Format"));
        ExportFormatSelect = new Select
        {
            Name = "Present.Export.Format",
            Items = OfficeExchange.Available
                ? ["PowerPoint (.pptx)", "9to1 presentation (.9to1p)", "OpenDocument (.odp)", "PDF (.pdf)", "Slide image (.png)"]
                : ["PowerPoint (.pptx)", "9to1 presentation (.9to1p)"]
        };
        ExportFormatSelect.SelectedFill = "AccentSubtle";
        ExportFormatSelect.Accessibility.AccessibleName = "Export format";
        ExportFormatSelect.SelectedIndex = 0;
        _exportBody.Add(ExportFormatSelect);
        ExportCompatibilityText = new HavenText("") { Name = "Present.Export.Compatibility", Level = TextLevel.Caption };
        _exportBody.Add(ExportCompatibilityText);
        void UpdateOptions()
        {
            if (ExportExtension == ".png" && ExportScopeSelect.SelectedIndex != 1)
                ExportScopeSelect.SelectedIndex = 1;
            var range = ExportScopeSelect.SelectedIndex == 2;
            ExportScopeSelect.SetValue(HavenProperties.Enabled, ExportExtension != ".png");
            SetContextVisibility(ExportNotesToggleButton, CanIncludeNotes);
            SetContextVisibility(fromLabel, range);
            SetContextVisibility(ExportFromInput, range);
            SetContextVisibility(toLabel, range);
            SetContextVisibility(ExportToInput, range);
            ExportCompatibilityText.Content = ExportExtension switch
            {
                ".pdf" => "Export the slides as fixed pages. Speaker notes stay in Present.",
                ".png" => "Save the current slide as a single image.",
                ".9to1p" => "Keep the presentation editable, including native objects.",
                _ => "Check which elements can change during conversion."
            };
        }
        ExportScopeSelect.SelectionChanged += (_, _) => UpdateOptions();
        ExportFormatSelect.SelectionChanged += (_, _) => UpdateOptions();
        UpdateOptions();
        var footer = new Container { Name = "Present.Export.Footer", Layout = HavenLayout.Vertical };
        footer.SetValue(HavenProperties.Row, 2);
        footer.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        footer.Add(ActionButton("Present.Export.CheckCompatibility", "Check compatibility", ButtonVariant.Ghost, () =>
        {
            var (scope, from, to) = ReadExportScope();
            ExportCompatibilityCheckRequested?.Invoke(scope, from, to, CanIncludeNotes && _exportIncludeNotes, ExportExtension);
        }));
        footer.Add(ActionButton("Present.Export.Run", "Export…", ButtonVariant.Primary, () =>
        {
            var (scope, from, to) = ReadExportScope();
            if (scope == "Range" && (from < 1 || to < from || to > (StatisticsDocument?.Slides.Count ?? 0)))
            {
                ExportCompatibilityText.Content = "Enter the first and last slide numbers in order, within this presentation.";
                return;
            }
            SetExportPanelVisible(false);
            ExportWithScopeRequested?.Invoke(scope, from, to, CanIncludeNotes && _exportIncludeNotes);
        }));
        ExportPanel.Add(footer);
        StageHost.Add(ExportPanel);
    }

    internal string ExportExtension => ExportFormatSelect.SelectedIndex switch
    {
        1 => ".9to1p", 2 => ".odp", 3 => ".pdf", 4 => ".png", _ => ".pptx"
    };

    private bool CanIncludeNotes => ExportExtension is not (".pdf" or ".png");

    private (string Scope, int From, int To) ReadExportScope()
    {
        var scope = ExportScopeSelect.SelectedIndex switch { 1 => "Selected", 2 => "Range", _ => "All" };
        var from = int.TryParse(ExportFromInput.Text?.Trim(), out var parsedFrom) ? parsedFrom : 0;
        var to = int.TryParse(ExportToInput.Text?.Trim(), out var parsedTo) ? parsedTo : 0;
        return (scope, from, to);
    }

    public void SetExportCompatibilityText(string text) =>
        ExportCompatibilityText.Content = text;

    public void SetExportPanelVisible(bool visible)
    {
        if (_disposed || ExportPanel is null) return;
        if (visible && PresenterHost is not null &&
            PresenterHost.GetValue<HavenVisibility>(HavenProperties.Visibility) == HavenVisibility.Visible) return;
        if (!visible) _restoreExportAfterPresenter = false;
        if (visible && ExportPanel.GetValue<HavenVisibility>(HavenProperties.Visibility) != HavenVisibility.Visible)
            _exportBody.ScrollY = 0;
        if (visible && StatisticsDocument is { } document)
        {
            ExportFromInput.Text = (StatisticsSlideIndex + 1).ToString();
            ExportToInput.Text = document.Slides.Count.ToString();
        }
        ExportPanel.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
    }

    private void ShowActionCatalogue()
    {
        var anchor = ActionsPanel.DescendantsAndSelf().OfType<HavenButton>()
            .FirstOrDefault(button => button.Name == "Present.Actions.Add");
        if (anchor is null) return;
        var items = Enum.GetValues<PresentActionNodeKind>().Select(kind =>
        {
            var captured = kind;
            return new PopupMenuItem(captured.ToString(), () => ActionNodeAddRequested?.Invoke(captured.ToString()));
        }).ToArray();
        ShowWorkspacePopup(anchor, "Add action", items);
    }

    public void SetActionsVisible(bool visible)
    {
        if (ActionsPanel is null) return;
        ActionsPanel.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        if (visible) RefreshActionsPanel(StatisticsDocument);
    }

    public void SetActionsPreviewLog(IReadOnlyList<string> lines)
    {
        if (ActionsPreviewText is null) return;
        ActionsPreviewText.Content = lines.Count == 0 ? "No preview run yet." : string.Join("\n", lines);
    }

    private void RefreshActionsPanel(PresentDocument? document)
    {
        if (_actionNodesContainer is null || document is null) return;
        document.Normalize();
        var graph = document.Actions;
        _actionNodeIds = graph.Nodes.Select(node => node.Id).ToArray();
        _actionSlideIds = document.Slides.Select(slide => slide.Id).ToArray();
        foreach (var child in _actionNodesContainer.Children.ToArray()) _actionNodesContainer.Remove(child);
        foreach (var node in graph.Nodes)
        {
            var captured = node;
            var label = captured.OwnerSlideId is not null ? $"◆ {captured.Name}" : captured.Name;
            var button = ActionButton($"Present.Actions.Node.{captured.Id:N}", label, ButtonVariant.Ghost, () =>
            {
                _selectedActionNodeId = captured.Id;
                RefreshActionsPanel(document);
            });
            button.Accessibility.AccessibleName = $"Action node {captured.Name} ({captured.Kind})";
            button.SetState(HavenElementState.Selected, _selectedActionNodeId == captured.Id);
            _actionNodesContainer.Add(button);
        }
        var info = ActionsPanel.DescendantsAndSelf().OfType<HavenText>()
            .FirstOrDefault(text => text.Name == "Present.Actions.Info");
        if (info is not null)
            info.Content = $"Graph revision {graph.Revision} · {graph.Nodes.Count} node(s) · {graph.Edges.Count} connection(s). ◆ marks transition-owned nodes.";
        var nodeNames = graph.Nodes.Select(node => node.Name).ToArray();
        if (_actionFromSelect is not null) { _actionFromSelect.Items = nodeNames; _actionFromSelect.SelectedIndex = -1; }
        if (_actionToSelect is not null) { _actionToSelect.Items = nodeNames; _actionToSelect.SelectedIndex = -1; }
        if (_actionTargetSlideSelect is not null)
        {
            _suppressChanges = true;
            try
            {
                _actionTargetSlideSelect.Items = document.Slides
                    .Select(slide => string.IsNullOrWhiteSpace(slide.Title) ? "Untitled slide" : slide.Title.Trim()).ToArray();
                var selected = graph.Nodes.FirstOrDefault(node => node.Id == _selectedActionNodeId);
                _actionTargetSlideSelect.SelectedIndex = selected?.TargetSlideId is { } targetId
                    ? Array.IndexOf(_actionSlideIds, targetId) : -1;
                if (_actionDurationInput is not null && selected is not null)
                    _actionDurationInput.Text = selected.DurationSeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            }
            finally { _suppressChanges = false; }
        }
        var diagnostics = PresentActionGraphValidator.Validate(graph, document);
        ActionsDiagnosticsText.Content = diagnostics.Count == 0
            ? "No diagnostics. Graph is ready to preview."
            : string.Join("\n", diagnostics.Select(diagnostic =>
                $"{(diagnostic.IsError ? "Error" : "Warning")} [{diagnostic.Code}] {diagnostic.Message}"));
    }


    // s8.B.c.vii Variants workspace: branch list, create/switch/duplicate/
    // archive, three-way compare with inclusion + conflict resolution,
    // preview summary, and one-transaction commit through the editor.
    private void BuildVariantsPanel()
    {
        VariantsPanel = OverlayPanel("Present.VariantsPanel", 220);
        VariantsPanel.SetValue(HavenProperties.Width, HavenLength.Px(380));
        // A long diff list must not push Preview/Commit merge below the
        // viewport: cap the panel and scroll its content (ExportPanel pattern).
        VariantsPanel.SetValue(HavenProperties.MaxHeight, HavenLength.Px(720));
        VariantsPanel.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        var heading = new Container { Name = "Present.Variants.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        var title = new HavenText("Variants") { Level = TextLevel.H4 };
        title.SetValue(HavenProperties.FontSize, 15d);
        title.SetValue(HavenProperties.FontWeight, 650);
        heading.Add(title);
        var close = ActionButton("Present.Variants.Close", "X", ButtonVariant.Ghost, () => SetVariantsVisible(false));
        close.Accessibility.AccessibleName = "Close Variants";
        close.SetValue(HavenProperties.Column, 1);
        heading.Add(close);
        VariantsPanel.Add(heading);
        _variantBranchesContainer = new Container { Name = "Present.Variants.Branches", Layout = HavenLayout.Wrap };
        _variantBranchesContainer.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        VariantsPanel.Add(_variantBranchesContainer);
        var branchActions = new Container { Name = "Present.Variants.BranchActions", Layout = HavenLayout.Wrap };
        branchActions.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        branchActions.Add(ActionButton("Present.Variants.Switch", "Open branch", ButtonVariant.Secondary, () =>
        {
            if (_selectedVariantId is { } id) VariantSwitchRequested?.Invoke(id);
        }));
        branchActions.Add(ActionButton("Present.Variants.Duplicate", "Duplicate branch", ButtonVariant.Ghost, () =>
        {
            if (_selectedVariantId is { } id) VariantDuplicateRequested?.Invoke(id);
        }));
        branchActions.Add(ActionButton("Present.Variants.Archive", "Archive branch", ButtonVariant.Ghost, () =>
        {
            if (_selectedVariantId is { } id) VariantArchiveRequested?.Invoke(id);
        }));
        VariantsPanel.Add(branchActions);
        _variantNameInput = new Input { Name = "Present.Variants.NewName", Placeholder = "New variant name" };
        _variantNameInput.Accessibility.AccessibleName = "New variant name";
        VariantsPanel.Add(_variantNameInput);
        VariantsPanel.Add(ActionButton("Present.Variants.Create", "Create variant from current", ButtonVariant.Secondary, () =>
            VariantCreateRequested?.Invoke(_variantNameInput.Text ?? string.Empty)));
        var compareRow = new Container { Name = "Present.Variants.CompareRow", Layout = HavenLayout.Wrap };
        compareRow.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        _variantSourceSelect = new Select { Name = "Present.Variants.Source" };
        _variantSourceSelect.Accessibility.AccessibleName = "Bring changes from variant";
        _variantSourceSelect.SetValue(HavenProperties.Width, HavenLength.Px(150));
        _variantTargetSelect = new Select { Name = "Present.Variants.Target" };
        _variantTargetSelect.Accessibility.AccessibleName = "Into variant";
        _variantTargetSelect.SetValue(HavenProperties.Width, HavenLength.Px(150));
        compareRow.Add(_variantSourceSelect);
        compareRow.Add(_variantTargetSelect);
        compareRow.Add(ActionButton("Present.Variants.Compare", "Compare", ButtonVariant.Secondary, () =>
        {
            if (_variantSourceSelect.SelectedIndex >= 0 && _variantTargetSelect.SelectedIndex >= 0
                && _variantSourceSelect.SelectedIndex < _variantIds.Length
                && _variantTargetSelect.SelectedIndex < _variantIds.Length)
                VariantCompareRequested?.Invoke(_variantIds[_variantSourceSelect.SelectedIndex], _variantIds[_variantTargetSelect.SelectedIndex]);
        }));
        VariantsPanel.Add(compareRow);
        _variantDiffsContainer = new Container { Name = "Present.Variants.Diffs", Layout = HavenLayout.Vertical };
        _variantDiffsContainer.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        VariantsPanel.Add(_variantDiffsContainer);
        var mergeRow = new Container { Name = "Present.Variants.MergeRow", Layout = HavenLayout.Wrap };
        mergeRow.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        mergeRow.Add(ActionButton("Present.Variants.PreviewMerge", "Preview merge", ButtonVariant.Ghost, PreviewVariantMerge));
        mergeRow.Add(ActionButton("Present.Variants.CommitMerge", "Commit merge", ButtonVariant.Primary, CommitVariantMerge));
        VariantsPanel.Add(mergeRow);
        var back = ActionButton("Present.Variants.Back", "Back to editor", ButtonVariant.Ghost, () => SetVariantsVisible(false));
        back.Accessibility.AccessibleName = "Back to editor";
        VariantsPanel.Add(back);
        CanvasOverlay.Add(VariantsPanel);
    }

    public void SetVariantsVisible(bool visible)
    {
        if (VariantsPanel is null) return;
        VariantsPanel.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        if (visible) RefreshVariantsPanel(StatisticsDocument);
    }

    public void SetVariantComparison(PresentVariantComparison comparison)
    {
        _variantComparison = comparison;
        _variantIncluded.Clear();
        foreach (var diff in comparison.Diffs.Where(diff => !diff.IsConflict)) _variantIncluded.Add(diff.SlideId);
        _variantResolutions.Clear();
        RefreshVariantsPanel(StatisticsDocument);
    }

    private void PreviewVariantMerge()
    {
        if (_variantComparison is null) { SetStatus("Compare two variants first."); return; }
        var included = _variantComparison.Diffs.Where(diff => _variantIncluded.Contains(diff.SlideId)).ToArray();
        var unresolved = included.Where(diff => diff.IsConflict && !_variantResolutions.ContainsKey(diff.SlideId)).ToArray();
        var lines = new List<string>
        {
            $"Merge preview into {_variantComparison.TargetName} from {_variantComparison.SourceName} (base {_variantComparison.BaseName}): {included.Length} change(s)."
        };
        lines.AddRange(included.Select(diff => $"- {diff.Title}: {diff.Kind} ({string.Join(", ", diff.Changes)})"));
        if (unresolved.Length > 0)
            lines.Add($"Unresolved conflicts: {string.Join(", ", unresolved.Select(diff => diff.Title))}. Commit is disabled until each is resolved.");
        SetStatus(string.Join("\n", lines));
    }

    private void CommitVariantMerge()
    {
        if (_variantComparison is null || _variantSourceSelect?.SelectedIndex is not { } sourceIndex
            || _variantTargetSelect?.SelectedIndex is not { } targetIndex
            || sourceIndex < 0 || targetIndex < 0
            || sourceIndex >= _variantIds.Length || targetIndex >= _variantIds.Length) return;
        VariantMergeRequested?.Invoke(_variantIds[sourceIndex], _variantIds[targetIndex],
            _variantIncluded.ToArray(), new Dictionary<Guid, PresentMergeResolution>(_variantResolutions));
    }

    private void RefreshVariantsPanel(PresentDocument? document)
    {
        if (_variantBranchesContainer is null || document is null) return;
        document.Normalize();
        // Open/Duplicate/Archive act on the selected branch row. Default the
        // selection to the active branch so those actions work on a freshly
        // opened panel instead of silently doing nothing; keep a still-valid
        // user choice, and recover when the selected branch was archived away.
        if (_selectedVariantId is not { } selectedVariant
            || !document.Variants.Any(variant => !variant.Archived && variant.Id == selectedVariant))
        {
            _selectedVariantId = document.ActiveVariantId;
        }
        _variantIds = document.Variants.Where(variant => !variant.Archived).Select(variant => variant.Id).ToArray();
        foreach (var child in _variantBranchesContainer.Children.ToArray()) _variantBranchesContainer.Remove(child);
        foreach (var variant in document.Variants.Where(item => !item.Archived))
        {
            var captured = variant;
            var isActive = captured.Id == document.ActiveVariantId;
            var button = ActionButton($"Present.Variants.Branch.{captured.Id:N}",
                (isActive ? "✓ " : string.Empty) + captured.Name, ButtonVariant.Ghost, () =>
                {
                    _selectedVariantId = captured.Id;
                    RefreshVariantsPanel(document);
                });
            button.Accessibility.AccessibleName = $"Variant {captured.Name}{(isActive ? ", active" : string.Empty)}";
            button.SetState(HavenElementState.Selected, _selectedVariantId == captured.Id);
            _variantBranchesContainer.Add(button);
        }
        var names = document.Variants.Where(variant => !variant.Archived).Select(variant => variant.Name).ToArray();
        var activeIndex = Array.IndexOf(_variantIds, document.ActiveVariantId);
        if (_variantSourceSelect is not null)
        {
            _variantSourceSelect.Items = names;
            // Default the source to the first non-active branch so Compare is
            // usable immediately; keep a still-valid user choice otherwise.
            if (_variantSourceSelect.SelectedIndex < 0 || _variantSourceSelect.SelectedIndex >= names.Length
                || _variantSourceSelect.SelectedIndex == activeIndex)
            {
                var sourceIndex = Array.FindIndex(_variantIds, id => id != document.ActiveVariantId);
                _variantSourceSelect.SelectedIndex = sourceIndex;
            }
        }
        if (_variantTargetSelect is not null)
        {
            _variantTargetSelect.Items = names;
            _variantTargetSelect.SelectedIndex = activeIndex;
        }
        if (_variantDiffsContainer is null) return;
        foreach (var child in _variantDiffsContainer.Children.ToArray()) _variantDiffsContainer.Remove(child);
        if (_variantComparison is null) return;
        foreach (var diff in _variantComparison.Diffs)
        {
            var captured = diff;
            var row = ActionButton($"Present.Variants.Diff.{captured.SlideId:N}",
                $"{(captured.IsConflict ? "Conflict · " : string.Empty)}{captured.Title}: {captured.Kind} ({string.Join(", ", captured.Changes)})",
                ButtonVariant.Ghost, () =>
                {
                    if (!_variantIncluded.Add(captured.SlideId)) _variantIncluded.Remove(captured.SlideId);
                    RefreshVariantsPanel(document);
                });
            row.Accessibility.AccessibleName = $"Toggle inclusion of {captured.Title}: {captured.Kind}";
            row.SetState(HavenElementState.Selected, _variantIncluded.Contains(captured.SlideId));
            _variantDiffsContainer.Add(row);
            if (captured.IsConflict)
            {
                var resolutionRow = new Container { Name = $"Present.Variants.Resolution.{captured.SlideId:N}", Layout = HavenLayout.Wrap };
                resolutionRow.SetValue(HavenProperties.Gap, HavenLength.Px(4));
                var keep = ActionButton($"Present.Variants.KeepTarget.{captured.SlideId:N}", "Keep target", ButtonVariant.Ghost, () =>
                {
                    _variantResolutions[captured.SlideId] = PresentMergeResolution.KeepTarget;
                    RefreshVariantsPanel(document);
                });
                keep.SetState(HavenElementState.Selected,
                    _variantResolutions.GetValueOrDefault(captured.SlideId) == PresentMergeResolution.KeepTarget);
                var take = ActionButton($"Present.Variants.TakeSource.{captured.SlideId:N}", "Take source", ButtonVariant.Ghost, () =>
                {
                    _variantResolutions[captured.SlideId] = PresentMergeResolution.TakeSource;
                    RefreshVariantsPanel(document);
                });
                take.SetState(HavenElementState.Selected,
                    _variantResolutions.GetValueOrDefault(captured.SlideId) == PresentMergeResolution.TakeSource);
                resolutionRow.Add(keep);
                resolutionRow.Add(take);
                _variantDiffsContainer.Add(resolutionRow);
            }
        }
    }

    private void ToggleAdvancedPanel()
    {
        var visible = AdvancedPanel.GetValue<HavenVisibility>(HavenProperties.Visibility) != HavenVisibility.Visible;
        AdvancedPanel.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        AdvancedButton.SetState(HavenElementState.Selected, visible);
        AdvancedButton.Accessibility.AccessibleName = visible ? "Close actions, design, transitions and animations" : "Actions, design, transitions and animations";
    }

    // Spec s8.B.c.i.6: Help contains keyboard shortcuts and Present help, and
    // opens alongside the current work without disturbing the selection.
    private void ShowHelpMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Help menu",
    [
        new PopupMenuItem("Keyboard shortcuts", () => SetHelpVisible(true)),
        new PopupMenuItem("Present help", () => SetHelpVisible(true)),
        new PopupMenuItem("Toggle slide rail", ToggleSlideRail),
        new PopupMenuItem("Toggle Slide Notes", ToggleNotesPane),
        new PopupMenuItem("Toggle Properties", ToggleInspector)
    ]);

    public void SetHelpVisible(bool visible)
    {
        if (HelpPanel is null) return;
        HelpPanel.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
    }

    public void SetStatisticsVisible(bool visible)
    {
        if (StatisticsPanel is null) return;
        StatisticsPanel.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        if (visible) RefreshStatisticsPanel();
    }

    public void SetVersionHistoryLines(IReadOnlyList<string> lines)
    {
        if (VersionsText is null || VersionsPanel is null) return;
        VersionsText.Content = lines.Count == 0 ? "No saved versions found for this presentation." : string.Join("\n", lines);
        VersionsPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
    }

    // Spec s8.B.c.i.7: More commands expose overflowed controls with the same
    // labels and actions as the toolbar/object commands they mirror.
    private void ShowMoreMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "More commands",
    [
        new PopupMenuItem("Edit", () => ShowEditMenu(anchor), IconKey: "edit"),
        new PopupMenuItem("Slide", () => ShowSlideMenu(anchor), IconKey: "slides"),
        new PopupMenuItem("Arrange", () => ShowArrangeMenu(anchor), IconKey: "align-objects"),
        new PopupMenuItem("View", () => ShowViewMenu(anchor), IconKey: "layout"),
        new PopupMenuItem("Help", () => ShowHelpMenu(anchor)),
        .. _textSelection ? new[] { new PopupMenuItem("Format text", () => ShowFormatMenu(anchor), IconKey: "text") } : Array.Empty<PopupMenuItem>(),
        .. _shapeSelection ? new[]
        {
            new PopupMenuItem("Shape fill", () => ShowShapeFillMenu(anchor)),
            new PopupMenuItem("Shape outline", () => ShowShapeOutlineMenu(anchor)),
            new PopupMenuItem("Edit shape points", ToggleVectorPointEditing, Enabled: _activeVectorElementId is not null)
        } : Array.Empty<PopupMenuItem>(),
        new PopupMenuItem("Properties", ToggleInspector, IconKey: "sliders"),
        .. !_sharedAssistantMounted ? new[] { new PopupMenuItem("Slide assistant", () => AiEditRequested?.Invoke(this, EventArgs.Empty), IconKey: "sparkles") } : Array.Empty<PopupMenuItem>(),
        new PopupMenuItem("Design and transitions", ToggleAdvancedPanel, IconKey: "transition"),
        new PopupMenuItem("Presentation options", () => ShowPresentationOptions(anchor), IconKey: "play")
    ]);

    // View-state toggles for the rail, notes pane and inspector. Each one only
    // changes visibility (and the workspace column tracks that follow), so
    // opening or closing a panel preserves the active slide, the actual
    // object selection and any recoverable text draft, per s8.B.c.i.1-3,8.
    private void ToggleSlideRail() => SetSlideRailVisible(!_slideRailVisible);

    public event Action<bool, bool, bool, double>? ViewStateChanged;

    private void RaiseViewStateChanged()
    {
        if (!_suppressViewState)
            ViewStateChanged?.Invoke(_slideRailVisible, _notesVisible, _inspectorVisible, SlideCanvas.ViewScale);
    }

    // s8.B.c.viii.2 narrow layout: below the threshold the rail and inspector
    // become overlays over the stage (opened by their existing toggles)
    // instead of fixed columns squeezing the slide. Returning wide restores
    // the column layout and prior panel visibility.
    internal void ApplyNarrowLayout(bool narrow)
    {
        if (WorkspaceHost is null || CanvasOverlay is null) return;
        if (IsPrivatePresenterDisplayed)
        {
            // Do not reparent or restore any authoring drawer while private
            // playback owns the actual stage. Even a resize back across the
            // original breakpoint supersedes an earlier deferred resize.
            _presenterPendingNarrowLayout = narrow;
            return;
        }
        if (_narrowLayout == narrow) return;
        _narrowLayout = narrow;
        _suppressViewState = true;
        try
        {
            if (narrow)
            {
                _wideRail = _slideRailVisible;
                _wideInspector = _inspectorVisible;
                WorkspaceHost.Remove(SlideRail);
                SlideRail.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
                // The drawer can cover white slide paper; its own canonical
                // raised surface keeps labels and actions readable in every theme.
                SlideRail.SetValue(HavenProperties.Background, "SurfaceRaised");
                SlideRail.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
                SlideRail.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Stretch);
                SlideRail.SetValue(HavenProperties.Width, HavenLength.Px(216));
                SlideRail.SetValue(HavenProperties.Height, HavenLength.Percent(100));
                SlideRail.SetValue(HavenProperties.ZIndex, 250);
                CanvasOverlay.Add(SlideRail);

                WorkspaceHost.Remove(InspectorPane);
                InspectorPane.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
                InspectorPane.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.End);
                InspectorPane.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Stretch);
                InspectorPane.SetValue(HavenProperties.Width, HavenLength.Px(InspectorWidth));
                InspectorPane.SetValue(HavenProperties.Height, HavenLength.Percent(100));
                InspectorPane.SetValue(HavenProperties.ZIndex, 250);
                CanvasOverlay.Add(InspectorPane);

                SetSlideRailVisible(false);
                SetInspectorVisible(false);
                SlideRailCloseButton.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
            }
            else
            {
                SlideRailCloseButton.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
                CanvasOverlay.Remove(SlideRail);
                SlideRail.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Flow);
                SlideRail.SetValue(HavenProperties.Background, "Transparent");
                SlideRail.SetValue(HavenProperties.Column, 0);
                WorkspaceHost.Add(SlideRail);

                CanvasOverlay.Remove(InspectorPane);
                InspectorPane.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Flow);
                InspectorPane.SetValue(HavenProperties.Column, 2);
                WorkspaceHost.Add(InspectorPane);

                SetSlideRailVisible(_wideRail);
                SetInspectorVisible(_wideInspector);
                ApplyWorkspaceColumns();
            }
        }
        finally { _suppressViewState = false; }
    }

    internal void SetSlideRailVisible(bool visible)
    {
        if (IsPrivatePresenterDisplayed) return;
        _slideRailVisible = visible;
        SlideRail.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        SlideRailToggleButton.SetState(HavenElementState.Selected, visible);
        SlideRailToggleButton.Accessibility.AccessibleName = visible ? "Hide slide rail" : "Show slide rail";
        ApplyWorkspaceColumns();
        RaiseViewStateChanged();
    }

    private void ToggleInspector() => SetInspectorVisible(!_inspectorVisible);

    internal void SetInspectorVisible(bool visible)
    {
        if (IsPrivatePresenterDisplayed) return;
        _inspectorVisible = visible;
        InspectorPane.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        PropertiesButton.SetState(HavenElementState.Selected, visible);
        PropertiesButton.Accessibility.AccessibleName = visible ? "Close Properties inspector" : "Toggle Properties inspector";
        ApplyWorkspaceColumns();
        RaiseViewStateChanged();
    }

    private void ToggleNotesPane() => SetNotesVisible(!_notesVisible);

    internal void SetNotesVisible(bool visible)
    {
        if (IsPrivatePresenterDisplayed) return;
        _notesVisible = visible;
        NotesPane.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        NotesToggleButton.SetState(HavenElementState.Selected, visible);
        NotesToggleButton.Accessibility.AccessibleName = visible ? "Collapse Slide Notes" : "Show Slide Notes";
        RaiseViewStateChanged();
    }

    private void ApplyWorkspaceColumns()
    {
        if (WorkspaceHost is null) return;
        FitSlideAssistant();
        if (IsPrivatePresenterDisplayed || _narrowLayout)
        {
            WorkspaceHost.Columns = "0px 1fr 0px";
            return;
        }
        var rail = _slideRailVisible ? "216px" : "0px";
        var inspector = _inspectorVisible ? $"{InspectorWidth}px" : "0px";
        WorkspaceHost.Columns = $"{rail} 1fr {inspector}";
    }

    private void FitNotesHeader(double stageWidth)
    {
        if (_notesHeader is null) return;
        var compact = stageWidth < 620;
        if (_compactNotesHeader == compact) return;
        _compactNotesHeader = compact;
        // Keep all four retained controls and their draft/focus state.
        // The second row leaves the privacy label an intrinsic Auto track
        // instead of shrinking it down to characters beside the fixed title.
        _notesHeader.Columns = compact ? "1fr Auto" : "Auto 1fr 180px Auto";
        _notesHeader.Rows = compact ? "Auto Auto" : "Auto";
        NotesCollapseButton.SetValue(HavenProperties.Column, compact ? 1 : 3);
        _notesPrivate.SetValue(HavenProperties.Row, compact ? 1 : 0);
        _notesPrivate.SetValue(HavenProperties.Column, 1);
        SlideTitleInput.SetValue(HavenProperties.Row, compact ? 1 : 0);
        SlideTitleInput.SetValue(HavenProperties.Column, compact ? 0 : 2);
    }

    private void UpdateNotesHeading()
    {
        if (NotesHeadingText is null) return;
        NotesHeadingText.Content = _notesSlideNumber > 0 ? $"Notes · Slide {_notesSlideNumber}" : "Notes";
    }

    private void UpdatePositionText()
    {
        PositionText.Content = _compactPosition ? _positionBase : _positionBase + _selectionSuffix;
        PositionText.Accessibility.Description = _positionBase + _selectionSuffix;
    }

    private void UpdateSelectionStatus(int selectedCount, string? singleKindLabel)
    {
        _selectionSuffix = selectedCount == 0 ? string.Empty
            : selectedCount == 1 ? $" · {singleKindLabel} selected"
            : $" · {selectedCount} selected";
        UpdatePositionText();
    }

    // Spec s8.B.c.i.8: manual percentage entry changes only the viewport
    // scale. Invalid input is rejected with the user's text retained and the
    // current scale unchanged. Fit always clears any manual scale.
    // Slider.Value reads through the Animation layer, so during a
    // SliderChange transition it reports the transition's from-value instead
    // of the value just set. The zoom sync therefore reads and compares the
    // Explicit layer, which always holds the intended scale.
    private double ZoomSliderExplicitValue =>
        ZoomSlider.GetValue(Slider.ValueProperty, HavenValueSource.Explicit) is double value ? value : ZoomSlider.Value;

    internal void ApplyViewScale(double scale)
    {
        if (ZoomSlider is null || ZoomPercentInput is null) return;
        var next = double.IsFinite(scale) ? Math.Clamp(scale, .1d, 4d) : 1d;
        var isFit = next >= .999d && next <= 1.001d;
        SlideCanvas.ManualScale = null;
        if (Math.Abs(SlideCanvas.ViewScale - next) > .000001d) SlideCanvas.ViewScale = next;
        _suppressZoomSync = true;
        try
        {
            if (Math.Abs(ZoomSliderExplicitValue - next) > .000001d) ZoomSlider.Value = next;
            ZoomPercentInput.Text = isFit ? "Fit" : $"{next * 100d:0}%";
        }
        finally { _suppressZoomSync = false; }
        ZoomFitButton?.SetValue(HavenProperties.Visibility, isFit ? HavenVisibility.Collapsed : HavenVisibility.Visible);
        ZoomPercentInput.Accessibility.AccessibleName = isFit
            ? "Zoom percentage, Fit"
            : $"Zoom percentage, {next * 100d:0} percent";
        RaiseViewStateChanged();
    }

    private void RaiseViewScaleChanged()
    {
        if (!_suppressZoomSync) RaiseViewStateChanged();
    }

    private void OnZoomPercentTextChanged(object? sender, EventArgs e)
    {
        if (_suppressZoomSync || _disposed) return;
        var text = ZoomPercentInput.Text?.Trim() ?? string.Empty;
        if (text.Equals("Fit", StringComparison.OrdinalIgnoreCase)) { ApplyViewScale(1d); return; }
        var digits = text.TrimEnd('%').Trim();
        if (double.TryParse(digits, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var percent)
            && percent >= 10d && percent <= 400d)
        {
            ApplyViewScale(percent / 100d);
            return;
        }
        SetStatus("Enter a zoom percentage from 10% to 400%, or Fit.");
    }

    private static Container NewObjectActionsWrap(string name, IReadOnlyList<HavenElement> children)
    {
        var wrap = new Container { Name = name, Layout = HavenLayout.Wrap };
        wrap.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        wrap.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        foreach (var child in children) wrap.Add(child);
        return wrap;
    }

    private void ShowInsertMenu(HavenButton anchor) => ShowWorkspacePopup(anchor, "Insert menu",
    [
        new PopupMenuItem("Text box", () => AddTextRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Image", () => AddImageRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Shape…", () => ShowShapeGalleryMenu(anchor)),
        new PopupMenuItem("Table", () => AddTableRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Chart", () => AddChartRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Connector", () => ConnectorModeRequested?.Invoke(this, EventArgs.Empty)),
        new PopupMenuItem("Equation…", () => SetEquationVisible(true)),
        new PopupMenuItem("Media", () => AddMediaRequested?.Invoke(this, EventArgs.Empty))
    ]);

    // s8.B.c.iii.1/iii.3 shape gallery: choosing a tile arms canvas placement
    // (click inserts default size, drag defines bounds, Escape cancels).
    // ii.9 overflow badge choices for the exact affected object.
    private void ShowOverflowMenu(Guid elementId)
    {
        CanvasSelectionRequested?.Invoke(elementId);
        ShowWorkspacePopup(SlideCanvas, "Text overflow",
        [
            new PopupMenuItem("Resize box", () => OverflowActionRequested?.Invoke("resize")),
            new PopupMenuItem("Reduce font size", () => OverflowActionRequested?.Invoke("font")),
            new PopupMenuItem("Toggle Auto-fit", () => OverflowActionRequested?.Invoke("autofit"))
        ]);
        _ = elementId;
    }


    // s8.B.c.iii.7 equation insertion: LaTeX source + accessible alternative
    // go to the shared semantic editor owner; Cancel inserts nothing.
    private void BuildEquationPanel()
    {
        EquationPanel = OverlayPanel("Present.EquationPanel", 240);
        var heading = new Container { Name = "Present.Equation.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        var title = new HavenText("Equation") { Level = TextLevel.H4 };
        title.SetValue(HavenProperties.FontSize, 15d);
        title.SetValue(HavenProperties.FontWeight, 650);
        heading.Add(title);
        var close = ActionButton("Present.Equation.Close", "X", ButtonVariant.Ghost, () => SetEquationVisible(false));
        close.Accessibility.AccessibleName = "Close Equation";
        close.SetValue(HavenProperties.Column, 1);
        heading.Add(close);
        EquationPanel.Add(heading);
        EquationLatexInput = new Input { Name = "Present.Equation.Latex", Placeholder = "LaTeX source, e.g. x^2 + y^2 = z^2" };
        EquationLatexInput.Accessibility.AccessibleName = "Equation LaTeX source";
        EquationPanel.Add(EquationLatexInput);
        EquationAltInput = new Input { Name = "Present.Equation.Alternative", Placeholder = "Accessible alternative text" };
        EquationAltInput.Accessibility.AccessibleName = "Equation accessible alternative text";
        EquationPanel.Add(EquationAltInput);
        var row = new Container { Name = "Present.Equation.Actions", Layout = HavenLayout.Wrap };
        row.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        row.Add(ActionButton("Present.Equation.Cancel", "Cancel", ButtonVariant.Ghost, () => SetEquationVisible(false)));
        row.Add(ActionButton("Present.Equation.Insert", "Insert equation", ButtonVariant.Primary, () =>
        {
            SetEquationVisible(false);
            EquationInsertRequested?.Invoke(EquationLatexInput.Text ?? string.Empty, EquationAltInput.Text ?? string.Empty);
        }));
        EquationPanel.Add(row);
        CanvasOverlay.Add(EquationPanel);
    }

    public void SetEquationVisible(bool visible)
    {
        if (EquationPanel is null) return;
        EquationPanel.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
    }

    private void ShowShapeGalleryMenu(HavenButton anchor)
    {
        var items = DocumentShapePresets.All.Select(preset =>
        {
            var captured = preset;
            return new PopupMenuItem($"{captured.Category}: {captured.Name}", () => ShapePresetRequested?.Invoke(captured.Id));
        }).ToList();
        ShowWorkspacePopup(anchor, "Shape gallery", items);
    }

    private void ShowWorkspacePopup(HavenElement anchor, string name, IReadOnlyList<PopupMenuItem> items)
    {
        _workspacePopup?.Dismiss();
        var popup = new PopupMenu(anchor, Root, items, 250d, name);
        popup.Dismissed += (_, _) => { if (ReferenceEquals(_workspacePopup, popup)) _workspacePopup = null; };
        _workspacePopup = popup;
        Root.Add(popup);
    }

    private void ApplyTableSize()
    {
        if (!int.TryParse(TableRowsInput.Text, out var rows) || !int.TryParse(TableColumnsInput.Text, out var columns))
        {
            SetStatus("Enter whole-number rows and columns.");
            return;
        }
        if (rows is < 1 or > 100 || columns is < 1 or > 100)
        {
            SetStatus("Choose between 1 and 100 rows and columns.");
            return;
        }
        TableSizeRequested?.Invoke(rows, columns);
    }

    private void OnInlineTextInvalidated(object? sender, EventArgs e)
    {
        if (_suppressInlineText || _inlineTextElementId is not { } id) return;
        InlineTextChanged?.Invoke(id, InlineTextInput.Text);
    }
}
