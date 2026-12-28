using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;
using HavenImage = Haven.UI.Components.Image;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>Word-class Haven.UI surface for Write. Platform code only hosts this scene.</summary>
internal sealed partial class WordWriteHavenScene : IDisposable
{
    private bool _suppress;
    private bool _disposed;
    private bool _retiring;
    private readonly Action<Action>? _originalCallbackOwner;
    private readonly Action<Action>? _scheduleOriginalStats;
    private WriteDocumentEditor? _editor;
    private IReadOnlyList<NotesDocumentSummary> _libraryDocuments = [];
    private string _librarySearch = string.Empty;
    private Input? _librarySearchField;
    private Container? _libraryRecentTable;
    private HavenButton? _libraryTemplatesButton;
    private string _find = string.Empty, _replace = string.Empty, _comment = string.Empty, _citationTitle = string.Empty, _citationAuthors = string.Empty, _citationUrl = string.Empty;
    private string _lastFindQuery = string.Empty;
    private WriteFindResult? _lastFindMatch;
    private string _aiInstruction = string.Empty; private bool _allowAiDocumentContext; private NotesAiChange? _pendingAiChange; private IReadOnlyList<string> _aiModels = []; private string _selectedAiModel = string.Empty;
    private readonly Haven.Desktop.HavenUI.Runtime.TrailingDebouncer _statsDebouncer = new(TimeSpan.FromMilliseconds(300));

    public WordWriteHavenScene(Action<Action>? originalCallbackOwner = null, Action<Action>? scheduleOriginalStats = null)
    {
        _originalCallbackOwner = originalCallbackOwner;
        _scheduleOriginalStats = scheduleOriginalStats;
        Root = new Page { Name = "Write.Word.Root", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto Auto 1fr Auto" };
        Root.SetValue(HavenProperties.Background, "Surface");
        Root.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);

        Chrome = new Container { Name = "Write.Word.Chrome", Layout = HavenLayout.Grid, Columns = "Auto 1fr Auto" };
        Chrome.SetValue(HavenProperties.Background, "Surface");
        Chrome.SetValue(HavenProperties.Gap, HavenLength.Px(0));

        Header = new Container { Name = "Write.Word.Header", Layout = HavenLayout.Grid, Columns = "Auto 1fr Auto Auto", Rows = "Auto" };
        Header.SetValue(HavenProperties.Responsive, true);
        HeaderFileButton = Btn("Write.Header.File", "Write");
        HeaderFileButton.Accessibility.AccessibleName = "Document file menu";
        HeaderFileButton.Invoked += (_, _) => OwnOriginalCallback(OpenFileMenu);
        Header.Add(HeaderFileButton);
        TitleInput = Field("Write.Word.Title", "Document title", "Untitled document");
        DocumentOmnibar.ConfigureTitle(TitleInput);
        TitleInput.SetValue(HavenProperties.Foreground, "TextPrimary");
        TitleInput.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(7)));
        Header.Add(TitleInput);
        DocumentPositionText = Caption("Local document");
        SaveStateText = Caption(string.Empty);
        SaveStateText.Name = "Write.Header.SaveState";
        SaveStateText.Accessibility.AccessibleName = "Saving state";
        ModeSegment = new Container { Name = "Write.Mode.Segment", Layout = HavenLayout.Horizontal };
        ModeSegment.SetValue(HavenProperties.Gap, HavenLength.Px(2));
        ModeSegment.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        ModeEditButton = Btn("Write.Mode.Edit", "Edit");
        ModeSuggestButton = Btn("Write.Mode.Suggest", "Suggest");
        ModeViewButton = Btn("Write.Mode.View", "View");
        ModeEditButton.Invoked += (_, _) => OwnOriginalCallback(() => SetEditMode(WriteEditMode.Edit));
        ModeSuggestButton.Invoked += (_, _) => OwnOriginalCallback(() => SetEditMode(WriteEditMode.Suggest));
        ModeViewButton.Invoked += (_, _) => OwnOriginalCallback(() => SetEditMode(WriteEditMode.View));
        ModeSegment.Add(ModeEditButton); ModeSegment.Add(ModeSuggestButton); ModeSegment.Add(ModeViewButton);
        UndoButton = Btn("Write.Undo", "Undo");
        RedoButton = Btn("Write.Redo", "Redo");
        SaveButton = Btn("Write.Save", "Save");
        DocumentOmnibar.ConfigureCommand(UndoButton, "undo", "Undo");
        DocumentOmnibar.ConfigureCommand(RedoButton, "redo", "Redo");
        DocumentOmnibar.ConfigureCommand(SaveButton, "save", "Save document");
        UndoButton.SetValue(HavenProperties.Column, 2);
        RedoButton.SetValue(HavenProperties.Column, 3);
        Header.Add(UndoButton);
        Header.Add(RedoButton);
        (_saveGroup, _saveDot) = DocumentOmnibar.CreateSaveIndicator("Write.Header.SaveState");
        _saveGroup.Add(SaveButton);
        _saveGroup.Add(_saveDot);
        SetSaveState(null);

        Ribbon = new Container { Name = "Write.Toolbar", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        Ribbon.SetValue(HavenProperties.Responsive, true);
        RibbonContent = new Container { Name = "Write.Toolbar.Content", Layout = HavenLayout.Horizontal };
        RibbonContent.SetValue(HavenProperties.Gap, HavenLength.Px(3));
        RibbonContent.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        RibbonContent.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        Ribbon.Add(RibbonContent);
        _workspaceActions = new Container { Name = "Write.Toolbar.Right", Layout = HavenLayout.Horizontal };
        _workspaceActions.Add(_saveGroup);
        _workspaceActions.Add(ModeSegment);
        PropertiesButton = Btn("Write.Properties.Toggle", "Properties");
        PropertiesButton.Accessibility.AccessibleName = "Toggle Properties pane";
        PropertiesButton.Invoked += (_, _) => OwnOriginalCallback(TogglePropertiesPane);
        DocumentOmnibar.ConfigureCommand(PropertiesButton, "sliders", "Document properties");
        PropertiesButton.SetValue(HavenProperties.Column, 1);
        Ribbon.Add(PropertiesButton);
        MoreButton = Btn("Write.Toolbar.More", "More");
        MoreButton.Accessibility.AccessibleName = "More commands";
        MoreButton.Invoked += (_, _) => OwnOriginalCallback(OpenMoreMenu);
        DocumentOmnibar.ConfigureCommand(MoreButton, "more", "More commands");
        MoreButton.SetValue(HavenProperties.Column, 2);
        Ribbon.Add(MoreButton);
        ViewsButton = Btn("Write.Views", "Views");
        ViewsButton.Accessibility.AccessibleName = "Document views";
        ViewsButton.Invoked += (_, _) => OwnOriginalCallback(OpenViewsMenu);
        DocumentOmnibar.ConfigureCommand(ViewsButton, "layout", "Document views");
        _workspaceActions.Add(ViewsButton);
        DocumentOmnibar.Compose(Chrome, Header, Ribbon, _workspaceActions, _createTools);
        Root.Add(Chrome);
        _inkCommands.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _inkCommands.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        _inkCommands.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);

        Scroller = new Container { Name = "Write.Word.Scroller", Layout = HavenLayout.Grid, Columns = "256px 1fr 0px", Rows = "1fr" };
        Scroller.SetValue(HavenProperties.Row, 2);
        Scroller.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        Scroller.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        Scroller.SetValue(HavenProperties.Responsive, true);
        Scroller.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        Scroller.SetValue(HavenProperties.Background, "Surface");
        SectionsPane = new Container { Name = "Write.SectionsPane", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto Auto 1fr Auto" };
        SectionsPane.SetValue(HavenProperties.Width, HavenLength.Px(240));
        SectionsPane.SetValue(HavenProperties.Margin, HavenThickness.Parse("6px 4px 12px 12px"));
        SectionsPane.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(18)));
        SectionsPane.SetValue(HavenProperties.Shadow, "Card");
        SectionsPane.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        SectionsPane.SetValue(HavenProperties.Responsive, true);
        SectionsPane.SetValue(HavenProperties.Background, "SurfaceRaised");
        SectionsPane.SetValue(HavenProperties.BorderColor, "Border");
        SectionsPane.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        SectionsPane.SetValue(HavenProperties.Padding, HavenThickness.Parse("10px"));
        SectionsPane.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        SectionsPane.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        var sectionsHeader = new Container { Name = "Write.Sections.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        var sectionsTitle = new HavenText("Sections") { Name = "Write.Sections.Title", Level = TextLevel.Paragraph };
        sectionsTitle.SetValue(HavenProperties.Foreground, "TextPrimary");
        sectionsTitle.SetValue(HavenProperties.FontWeight, 600);
        sectionsTitle.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        sectionsHeader.Add(sectionsTitle);
        SectionsNewButton = Btn("Write.Sections.New", "+");
        DocumentOmnibar.ConfigureCommand(SectionsNewButton, "plus", "New section");
        SectionsNewButton.SetValue(HavenProperties.Column, 1);
        SectionsNewButton.Invoked += (_, _) => OwnOriginalCallback(OpenNewSectionForm);
        sectionsHeader.Add(SectionsNewButton);
        SectionsPane.Add(sectionsHeader);
        SectionFormHost = new Container { Name = "Write.Sections.FormHost", Layout = HavenLayout.Vertical };
        SectionFormHost.SetValue(HavenProperties.Row, 1);
        SectionFormHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        SectionFormHost.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        SectionFormHost.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 2px"));
        SectionsPane.Add(SectionFormHost);
        SectionsRows = new Container { Name = "Write.Sections.Rows", Layout = HavenLayout.Vertical };
        SectionsRows.SetValue(HavenProperties.Row, 2);
        SectionsRows.SetValue(HavenProperties.Gap, HavenLength.Px(2));
        SectionsRows.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        SectionsPane.Add(SectionsRows);
        var sectionsFooter = new Container { Name = "Write.Sections.Footer", Layout = HavenLayout.Vertical };
        sectionsFooter.SetValue(HavenProperties.Row, 3);
        sectionsFooter.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        var sectionsViewRow = new Container { Name = "Write.Sections.ViewRow", Layout = HavenLayout.Horizontal };
        sectionsViewRow.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        SectionsViewContinuousButton = Btn("Write.Sections.View.Continuous", "Continuous");
        SectionsViewPagesButton = Btn("Write.Sections.View.Pages", "Pages");
        SectionsViewBookButton = Btn("Write.Sections.View.Book", "Book");
        SectionsViewContinuousButton.Invoked += (_, _) => OwnOriginalCallback(() => SetDocumentView(WriteDocumentView.Continuous));
        SectionsViewPagesButton.Invoked += (_, _) => OwnOriginalCallback(() => SetDocumentView(WriteDocumentView.Pages));
        SectionsViewBookButton.Invoked += (_, _) => OwnOriginalCallback(() => SetDocumentView(WriteDocumentView.Book));
        sectionsViewRow.Add(SectionsViewContinuousButton); sectionsViewRow.Add(SectionsViewPagesButton); sectionsViewRow.Add(SectionsViewBookButton);
        sectionsFooter.Add(sectionsViewRow);
        SectionsFooterCounts = Caption(string.Empty);
        SectionsFooterCounts.Name = "Write.Sections.Footer.Counts";
        SectionsFooterCounts.SetValue(HavenProperties.Margin, HavenThickness.Parse("2px 8px 4px 8px"));
        sectionsFooter.Add(SectionsFooterCounts);
        SectionsPane.Add(sectionsFooter);
        Scroller.Add(SectionsPane);
        DocumentScroller = new Container { Name = "Write.Word.DocumentScroller", Layout = HavenLayout.Vertical };
        DocumentScroller.SetValue(HavenProperties.Column, 1);
        DocumentScroller.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        DocumentScroller.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        DocumentScroller.SetValue(HavenProperties.Responsive, true);
        DocumentScroller.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        DocumentScroller.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 38px 60px 38px"));
        DocumentScroller.SetValue(HavenProperties.Background, "Surface");
        DocumentHost = new Container { Name = "Write.Word.Document", Layout = HavenLayout.Vertical };
        DocumentHost.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        DocumentHost.SetValue(HavenProperties.Background, "Transparent");
        DocumentHost.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        DocumentSurface = new WriteDocumentSurface(OwnOriginalCallback);
        DocumentSurface.SelectionChanged += OnDocumentSelectionChanged;
        DrawingHost.Add(DocumentSurface);
        DocumentHost.Add(DrawingHost);
        DocumentScroller.Add(DocumentHost);
        Scroller.Add(DocumentScroller);
        RightPane = new Container { Name = "Write.RightPane", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto 1fr" };
        RightPane.SetValue(HavenProperties.Column, 2);
        RightPane.SetValue(HavenProperties.Width, HavenLength.Px(320));
        RightPane.SetValue(HavenProperties.Margin, HavenThickness.Parse("6px 12px 12px 4px"));
        RightPane.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(18)));
        RightPane.SetValue(HavenProperties.Shadow, "Card");
        RightPane.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        RightPane.SetValue(HavenProperties.Responsive, true);
        RightPane.SetValue(HavenProperties.Background, "SurfaceRaised");
        RightPane.SetValue(HavenProperties.BorderColor, "Border");
        RightPane.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        RightPane.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px 12px"));
        RightPane.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        RightPaneHeader = new Container { Name = "Write.RightPane.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto Auto", Rows = "Auto" };
        RightPaneTitle = new HavenText("Properties") { Name = "Write.RightPane.Title", Level = TextLevel.Paragraph };
        RightPaneTitle.SetValue(HavenProperties.Foreground, "TextPrimary");
        RightPaneTitle.SetValue(HavenProperties.FontWeight, 700);
        RightPaneTitle.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        RightPaneHeader.Add(RightPaneTitle);
        RightPaneCloseButton = Btn("Write.RightPane.Close", "X");
        DocumentOmnibar.ConfigureCommand(RightPaneCloseButton, "close", "Close pane");
        RightPaneCloseButton.SetValue(HavenProperties.Column, 2);
        RightPaneCloseButton.Invoked += (_, _) => OwnOriginalCallback(CloseRightPane);
        RightPaneHeader.Add(RightPaneCloseButton);
        RightPane.Add(RightPaneHeader);
        RightPaneBody = new Container { Name = "Write.RightPane.Body", Layout = HavenLayout.Vertical };
        RightPaneBody.SetValue(HavenProperties.Row, 1);
        RightPaneBody.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        RightPaneBody.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        RightPane.Add(RightPaneBody);
        Scroller.Add(RightPane);
        DocumentSurface.InputLimitation += message => OwnOriginalCallback(() => SetStatus(message));
        DocumentSurface.SaveShortcutRequested += (_, _) => OwnOriginalCallback(() => SaveRequested?.Invoke(this, EventArgs.Empty));
        DocumentSurface.FindShortcutRequested += (_, _) => OwnOriginalCallback(OpenFindForm);
        DocumentSurface.HeaderFooterEditRequested += (sectionId, isHeader) => OwnOriginalCallback(() => OpenHeaderFooterForm(sectionId, isHeader));
        DocumentSurface.ViewportWidthChanged += width => OwnOriginalCallback(() => OnViewportWidthChanged(width));
        DocumentSurface.PaginationChanged += () => OwnOriginalCallback(UpdatePagePosition);
        Root.Add(Scroller);

        StatusBar = new Container { Name = "Write.StatusBar", Layout = HavenLayout.Grid, Columns = "Auto Auto 1fr Auto Auto Auto Auto Auto Auto", Rows = "Auto" };
        StatusBar.SetValue(HavenProperties.Row, 3);
        StatusBar.SetValue(HavenProperties.Background, "SurfaceRaised");
        StatusBar.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 20px"));
        StatusBar.SetValue(HavenProperties.MinHeight, HavenLength.Px(36));
        StatusBar.SetValue(HavenProperties.Gap, HavenLength.Px(18));
        StatusText = Caption("Opening local documents…"); StatusText.Name = "Write.Status"; StatusBar.Add(StatusText);
        PagePositionText = Caption(string.Empty); PagePositionText.Name = "Write.Status.PagePosition"; PagePositionText.Accessibility.AccessibleName = "Current page or section"; PagePositionText.SetValue(HavenProperties.Column, 1); PagePositionText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center); StatusBar.Add(PagePositionText);
        GoToPageButton = Btn("Write.Status.GoToPage", "Go to page"); GoToPageButton.SetValue(HavenProperties.Column, 2); GoToPageButton.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start); GoToPageButton.Invoked += (_, _) => OwnOriginalCallback(OpenGoToPageForm); StatusBar.Add(GoToPageButton);
        SectionsToggleButton = Btn("Write.Status.Sections", "Sections"); SectionsToggleButton.SetValue(HavenProperties.Column, 3); SectionsToggleButton.Invoked += (_, _) => OwnOriginalCallback(ToggleSections); StatusBar.Add(SectionsToggleButton);
        ReviewButton = Btn("Write.Status.Review", "Review"); ReviewButton.SetValue(HavenProperties.Column, 4); ReviewButton.Invoked += (_, _) => OwnOriginalCallback(ToggleReviewPane); StatusBar.Add(ReviewButton);
        StatusZoomOutButton = Btn("Write.Status.ZoomOut", "−"); StatusZoomOutButton.Accessibility.AccessibleName = "Zoom out"; StatusZoomOutButton.SetValue(HavenProperties.Column, 5);
        ZoomStatusText = Caption("100%"); ZoomStatusText.Name = "Write.Status.Zoom"; ZoomStatusText.SetValue(HavenProperties.Column, 6); ZoomStatusText.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start); ZoomStatusText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        StatusZoomInButton = Btn("Write.Status.ZoomIn", "+"); StatusZoomInButton.Accessibility.AccessibleName = "Zoom in"; StatusZoomInButton.SetValue(HavenProperties.Column, 7);
        ZoomMenuButton = Btn("Write.Status.ZoomMenu", "Zoom options"); ZoomMenuButton.Accessibility.AccessibleName = "Zoom options, fit width, fit page and actual size"; ZoomMenuButton.SetValue(HavenProperties.Column, 8); ZoomMenuButton.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.End); ZoomMenuButton.Invoked += (_, _) => OwnOriginalCallback(OpenZoomMenu); StatusBar.Add(ZoomMenuButton);
        DocumentOmnibar.ConfigureCommand(StatusZoomOutButton, "minus", "Zoom out");
        DocumentOmnibar.ConfigureCommand(StatusZoomInButton, "plus", "Zoom in");
        DocumentOmnibar.ConfigureCommand(ZoomMenuButton, "chevron-down", "Zoom options");
        DocumentOmnibar.ConfigureCommand(SectionsToggleButton, "slides", "Show or hide sections");
        DocumentOmnibar.ConfigureCommand(ReviewButton, "chat", "Review changes");
        StatusBar.Add(StatusZoomOutButton); StatusBar.Add(ZoomStatusText); StatusBar.Add(StatusZoomInButton); Root.Add(StatusBar);
        ApplyOmnibarWidth(1280);
        TitleInput.TextChanged += OnTitleInvalidated; SaveButton.Invoked += (_, _) => OwnOriginalCallback(() => { SaveRequested?.Invoke(this, EventArgs.Empty); }); UndoButton.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => editor.Undo()); }); RedoButton.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => editor.Redo()); }); StatusZoomOutButton.Invoked += (_, _) => OwnOriginalCallback(() => { SetDocumentZoom(DocumentSurface.Zoom - .1); }); StatusZoomInButton.Invoked += (_, _) => OwnOriginalCallback(() => { SetDocumentZoom(DocumentSurface.Zoom + .1); });
    }

    public event EventHandler? LibraryRequested; public event Action<Guid>? DocumentOpenRequested; public event Action<string, bool, string>? AiProposalRequested; public event EventHandler? AiApplyRequested; public event EventHandler? AiRejectRequested; public event EventHandler? PreviousRequested; public event EventHandler? NextRequested; public event EventHandler? NewRequested; public event EventHandler? OpenRequested; public event EventHandler? ImportRequested; public event EventHandler? ExportRequested; public event EventHandler? SaveRequested; public event EventHandler? ImageRequested; public event EventHandler? DocumentChanged;
    /// <summary>File-menu destinations (s8.B.b.i.4): the host owns file pickers, package IO and version loads.</summary>
    public event EventHandler? PrintRequested; public event Action<string, string?>? SaveCopyRequested; public event EventHandler? DestinationFileRequested; public event Action<string, string?>? FirstSaveRequested; public event Action<string>? RenameDocumentRequested; public event Action<string>? ClipboardTextRequested; public event Action<string>? VersionRestoreRequested; public event Action<Guid>? RecoverDraftRequested; public event Action<string>? TemplateRequested; public event Action<Guid>? DiscardDraftRequested;
    public event Action<string>? TitleChanged { add { } remove { } }
    public Page Root { get; } public Container Chrome { get; } public Container Header { get; } public Container Ribbon { get; } public Container RibbonContent { get; } public HavenButton MoreButton { get; } public Container Scroller { get; } public Container SectionFormHost { get; } public Container RightPane { get; } public Container RightPaneBody { get; } public Container RightPaneHeader { get; } public HavenText RightPaneTitle { get; } public HavenButton RightPaneCloseButton { get; } public HavenButton PropertiesButton { get; } public Container SectionsPane { get; } public Container SectionsRows { get; } public Container DocumentScroller { get; } public Container DocumentHost { get; } public WriteDocumentSurface DocumentSurface { get; } public Container StatusBar { get; } public Container ModeSegment { get; }
    public Input TitleInput { get; } public HavenText DocumentPositionText { get; } public HavenText SaveStateText { get; } public HavenText StatusText { get; } public HavenText ZoomStatusText { get; } public HavenText PagePositionText { get; } public HavenText SectionsFooterCounts { get; }
    public HavenButton HeaderFileButton { get; } public HavenButton ModeEditButton { get; } public HavenButton ModeSuggestButton { get; } public HavenButton ModeViewButton { get; } public HavenButton ViewsButton { get; } public HavenButton SectionsNewButton { get; } public HavenButton SectionsViewContinuousButton { get; } public HavenButton SectionsViewPagesButton { get; } public HavenButton SectionsViewBookButton { get; } public HavenButton ZoomMenuButton { get; } public HavenButton GoToPageButton { get; } public HavenButton SectionsToggleButton { get; } public HavenButton ReviewButton { get; }
    public HavenButton SaveButton { get; } public HavenButton UndoButton { get; } public HavenButton RedoButton { get; } public HavenButton StatusZoomOutButton { get; } public HavenButton StatusZoomInButton { get; }
    public NotesDocument? Document => _editor?.Document;
    public Guid? SelectedBlockId => _editor?.SelectedBlockId; public string SelectedText => _editor?.SelectedDocumentText ?? string.Empty;

    private void ResetDocumentPanels()
    {
        CloseForm();
        _paneError = null;
        _rightPaneMode = WriteRightPaneMode.None;
        _rightDrawerOpen = _sectionsDrawerOpen = false;
        _foldedSections.Clear();
        _sectionTarget = null;
        _versions = [];
        _comment = _aiInstruction = string.Empty;
        _allowAiDocumentContext = false;
        _reviewFilter = "Comments";
        _layoutPage = 0;
        _layoutScopeSection = false;
        _bulkEnumerated = [];
        _reviewSelectedIndex = -1;
        _lastFindMatch = null;
    }

    public void SetDocument(NotesDocument document, int index, int count)
    {
        if (_editor?.Document.Id != document.Id) ResetDocumentPanels();
        _librarySearchField = null;
        _libraryRecentTable = null;
        _libraryTemplatesButton = null;
        if (_editor is not null) _editor.Changed -= OnEditorChanged;
        DocumentScroller.ScrollY = 0;
        _editor = new WriteDocumentEditor(document);
        _editor.InitializeSharedInkTracking();
        _editor.Changed += OnEditorChanged;
        _pendingAiChange = document.AiChanges.LastOrDefault(change => change.Status == NotesAiChangeStatus.Proposed);
        _suppress = true;
        try
        {
            TitleInput.Text = document.Title;
            TitleInput.SetValue(HavenProperties.Enabled, true);
        }
        finally { _suppress = false; }
        DocumentPositionText.Content = $"{index + 1} of {Math.Max(1, count)} · v{document.Version}";
        _editMode = WriteEditMode.Edit;
        SetSaveState(null);
        ApplySurfaceReadOnly();
        DismissPopup();
        RebuildAll();
    }

    public void SetLibrary(IReadOnlyList<NotesDocumentSummary> documents)
    {
        if (_editor is not null) _editor.Changed -= OnEditorChanged;
        ResetDocumentPanels();
        _editor = null; _pendingAiChange = null; _libraryDocuments = documents ?? [];
        _suppress = true; try { TitleInput.Text = "Write"; TitleInput.SetValue(HavenProperties.Enabled, false); } finally { _suppress = false; }
        SetSaveState(null); PagePositionText.Content = string.Empty; DismissPopup();
        DocumentPositionText.Content = _libraryDocuments.Count == 1 ? "1 local document" : $"{_libraryDocuments.Count} local documents";
        RebuildAll();
    }
    private IWriteSpellChecker? _spellChecker;
    internal IWriteSpellChecker? SpellChecker => _spellChecker;
    public void SetSpellChecker(IWriteSpellChecker? checker)
    {
        _spellChecker = checker;
        DocumentSurface.SetSpellChecker(checker);
        if (_rightPaneMode == WriteRightPaneMode.Review) RebuildRightPane();
    }

    public void SetAiModels(IReadOnlyList<string> models) { _aiModels = models ?? []; if (!_aiModels.Contains(_selectedAiModel, StringComparer.Ordinal)) _selectedAiModel = _aiModels.FirstOrDefault() ?? string.Empty; if (_rightPaneMode == WriteRightPaneMode.Review) RebuildRightPane(); }
    public void SetPendingAiChange(NotesAiChange? change) { _pendingAiChange = change; if (_rightPaneMode == WriteRightPaneMode.Review) RebuildRightPane(); }
    public bool ApplyPendingAiChange() { if (_editor is null || _pendingAiChange is null || !_editor.ApplyAiChange(_pendingAiChange)) return false; _pendingAiChange = null; RebuildAll(); return true; }
    public bool RejectPendingAiChange() { if (_editor is null || _pendingAiChange is null || !_editor.RejectAiChange(_pendingAiChange)) return false; _pendingAiChange = null; RebuildAll(); return true; }
    public void SetTitleFromModel(string title) { _suppress = true; try { TitleInput.Text = title ?? string.Empty; } finally { _suppress = false; } }
    public void SetStatus(string text)
    {
        StatusText.Content = text ?? string.Empty;
        UpdateStatusLayout();
    }
    public void InsertMedia(NotesMediaData media) { if (_editor is null) return; _editor.InsertMedia(media); RebuildAll(); }
    public void SetBusy(bool busy) { foreach (var button in Root.DescendantsAndSelf().OfType<HavenButton>()) button.SetValue(HavenProperties.Enabled, !busy); TitleInput.SetValue(HavenProperties.Enabled, !busy && _editor is not null); if (!busy) RefreshCommands(); }

    private void OnTitleInvalidated(object? sender, EventArgs e) => OwnOriginalCallback(() => OnTitleInvalidatedCore(sender, e));
    private void OnTitleInvalidatedCore(object? sender, EventArgs e) { if (_suppress || _editor is null || _editMode != WriteEditMode.Edit || TitleInput.Text == _editor.Document.Title) return; _editor.SetTitle(TitleInput.Text); }
    private void OnEditorChanged(object? sender, EventArgs e) => OwnOriginalCallback(() => OnEditorChangedCore(sender, e));
    private void OnEditorChangedCore(object? sender, EventArgs e) { if (_editor is null) return; DocumentSurface.RecordEdit(); _suppress = true; try { if (TitleInput.Text != _editor.Document.Title) TitleInput.Text = _editor.Document.Title; } finally { _suppress = false; } DocumentSurface.InvalidateDocument(); // Word counts over the whole document are expensive: settle for 300ms while typing.
if (_scheduleOriginalStats is { } schedule) schedule(UpdateAfterTyping);
else _statsDebouncer.Schedule(() => OwnOriginalCallback(UpdateAfterTyping));
if (_rightPaneMode != WriteRightPaneMode.None) RebuildRightPane();
FollowInput();
RefreshCommands(); DocumentChanged?.Invoke(this, EventArgs.Empty); PresentationChanged?.Invoke(this, EventArgs.Empty); }
    private void RebuildAll() { RebuildRibbon(); RebuildDocument(); RebuildSectionsPane(); RebuildRightPane(); UpdateStats(); RefreshCommands(); PresentationChanged?.Invoke(this, EventArgs.Empty); }
    private void RefreshCommands() { if (_pendingCompact is not null) ApplyPaneLayout(); if (_editor is null) return; UndoButton.SetValue(HavenProperties.Enabled, _editor.CanUndo); RedoButton.SetValue(HavenProperties.Enabled, _editor.CanRedo); PenButton?.SetValue(HavenProperties.Enabled, _sharedInkConfigured);  ReviewButton.Variant = _rightPaneMode == WriteRightPaneMode.Review ? ButtonVariant.Primary : ButtonVariant.Ghost; UpdatePagePosition(); ApplyEditModeGating(); }
    private void RebuildRibbon()
    {
        foreach (var child in RibbonContent.Children.ToArray()) RibbonContent.Remove(child);
        foreach (var child in _createTools.Children.ToArray()) _createTools.Remove(child);
        if (_editor is null)
        {
            _inkCommands.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            return;
        }
        var insert = Btn("Write.Toolbar.Insert", "Insert", ButtonVariant.Ghost);
        DocumentOmnibar.ConfigureCommand(insert, "plus", "Insert");
        insert.Invoked += (_, _) => OwnOriginalCallback(() => OpenInsertCatalogue(insert));
        _createTools.Add(insert);
        var pen = Btn("Write.Toolbar.Pen", "Pen");
        DocumentOmnibar.ConfigureCommand(pen, "pen", PageDrawingId == null ? "Draw on page" : "Finish drawing");
        pen.Accessibility.Description = _sharedInkConfigured
            ? "Write directly over this page. Choose Done to return to text."
            : "Shared drawing is unavailable because a compatible Home drawing engine is not connected";
        pen.SetValue(HavenProperties.Enabled, _sharedInkConfigured);
        pen.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (_sharedInkConfigured) PageDrawingRequested?.Invoke(this, EventArgs.Empty);
            else SetStatus("Shared drawing is unavailable because a compatible Home drawing engine is not connected.");
        });
        _createTools.Add(pen);
        PenButton = pen;
        if (AddSharedInkControls())
        {
            // Drawing replaces the centre formatting group, rather than adding
            // a second toolbar over it. The shared ink host keeps its native controls.
            RibbonContent.Add(_inkCommands);
        }
        else
        {
            if (_editor.SelectedBlock is { } block && IsObjectSelection(block)) AddContextualAuthoringControls(block);
            HomeModern();
        }
        foreach (var control in Chrome.DescendantsAndSelf().Where(c => c is HavenButton or Select or Input))
        {
            control.SetValue(HavenProperties.Hover, true);
            control.SetValue(HavenProperties.OutlineOnHover, true);
        }
        RefreshCommands();
    }

    private void AddInsert(string label, NotesBlockKind kind, NotesListKind listKind = NotesListKind.Bulleted, string? style = null) { if (!InsertMatches(label)) return; var button = Btn("Write.Insert." + label.Replace(" ", string.Empty, StringComparison.Ordinal), label); button.Invoked += (_, _) => OwnOriginalCallback(() => { if (_editor is null) return; var block = _editor.InsertBlock(kind, listKind); if (style is not null) { _editor.SelectBlock(block.Id); _editor.ApplyStyle(style); } RebuildAll(); }); RibbonContent.Add(button); }

    private void NavigateFind(bool forward)
    {
        if (_editor is null) return;
        var query = _find;
        if (string.IsNullOrWhiteSpace(query))
        {
            SetStatus("Enter text to find.");
            return;
        }

        var matches = _editor.Find(query);
        if (matches.Count == 0)
        {
            if (_lastFindMatch is not null)
                DocumentSurface.ClearFindSelection();
            _lastFindQuery = query;
            _lastFindMatch = null;
            SetStatus($"No matches for “{query}”.");
            return;
        }

        var currentIndex = _lastFindMatch is { } previous
            && _lastFindQuery.Equals(query, StringComparison.OrdinalIgnoreCase)
                ? matches.ToList().FindIndex(match => match.BlockId == previous.BlockId && match.Offset == previous.Offset)
                : -1;
        var nextIndex = currentIndex < 0
            ? (forward ? 0 : matches.Count - 1)
            : (currentIndex + (forward ? 1 : -1) + matches.Count) % matches.Count;
        var match = matches[nextIndex];
        if (!DocumentSurface.SelectFindMatch(match, query))
        {
            SetStatus("The document changed before that match could be selected. Search again.");
            _lastFindMatch = null;
            return;
        }

        _lastFindQuery = query;
        _lastFindMatch = match;
        RevealFindMatch(match.BlockId);
        SetStatus($"Match {nextIndex + 1} of {matches.Count} · {match.Kind}");
    }

    private void RevealFindMatch(Guid blockId) => RevealBlock(blockId);

    private void RebuildDocument()
    {
        foreach (var child in DocumentHost.Children.ToList()) child.Parent?.Remove(child);
        DocumentHost.SetValue(HavenProperties.MaxWidth, _editor is null ? HavenLength.Px(1040) : HavenLength.Auto);
        DocumentHost.SetValue(HavenProperties.HorizontalAlignment,
            _editor is null ? HavenHorizontalAlignment.Center : HavenHorizontalAlignment.Stretch);
        DocumentHost.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px"));
        // The library and editor are two views of the same document owner.
        Chrome.SetValue(HavenProperties.Visibility, _editor is null ? HavenVisibility.Collapsed : HavenVisibility.Visible);
        UpdateStatusLayout();
        ApplySectionsPaneLayout();
        DocumentScroller.SetValue(HavenProperties.Padding, _editor is null
            ? HavenThickness.Parse("38px 30px 40px 30px")
            : HavenThickness.Parse("22px 38px 60px 38px"));
        if (_editor is null)
        {
            DocumentHost.SetValue(HavenProperties.Gap, HavenLength.Px(18));
            DocumentHost.Add(BuildDocumentLibrary());
            return;
        }
        DocumentHost.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        DocumentSurface.SetEditor(_editor); DocumentHost.Add(DrawingHost);
    }

    // The library has its own New, Open, Import and Templates
    // actions at the right, a Search recent field, and a real recent library table.
    private Container BuildDocumentLibrary()
    {
        var start = new Container { Name = "Write.Library.Start", Layout = HavenLayout.Vertical };
        start.SetValue(HavenProperties.Gap, HavenLength.Px(18));
        start.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        var heading = new Container { Name = "Write.Library.Heading", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        heading.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        var copy = new Container { Layout = HavenLayout.Vertical };
        copy.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        var brand = new Container { Name = "Write.Library.Brand", Layout = HavenLayout.Horizontal };
        brand.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        brand.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        var brandIcon = new HavenImage { Name = "Write.Library.Icon", Source = "avares://Haven/Assets/OwnerAppIcons/dark/write.png" };
        brandIcon.SetValue(HavenProperties.Width, HavenLength.Px(28));
        brandIcon.SetValue(HavenProperties.Height, HavenLength.Px(28));
        brand.Add(brandIcon);
        var brandName = new HavenText("Write") { Name = "Write.Library.Name" };
        brandName.SetValue(HavenProperties.FontSize, 25d);
        brandName.SetValue(HavenProperties.FontWeight, 700);
        brand.Add(brandName);
        copy.Add(brand);
        heading.Add(copy);

        var headingActions = new Container { Name = "Write.Library.Heading.Actions", Layout = HavenLayout.Wrap };
        headingActions.SetValue(HavenProperties.Column, 1);
        headingActions.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        headingActions.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.End);
        headingActions.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        headingActions.SetValue(HavenProperties.MaxWidth, HavenLength.Px(460));
        var create = Btn("Write.Pill.New", "New document", ButtonVariant.Primary);
        create.Accessibility.AccessibleName = "New blank document";
        create.SetValue(HavenProperties.MinHeight, HavenLength.Px(38));
        create.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 14px"));
        create.SetValue(HavenProperties.FontSize, 13d);
        create.Invoked += (_, _) => OwnOriginalCallback(() => { NewRequested?.Invoke(this, EventArgs.Empty); });

        var open = Btn("Write.Pill.Open", "Open", ButtonVariant.Ghost);
        open.SetValue(HavenProperties.Background, "SurfaceRaised");
        open.SetValue(HavenProperties.BorderColor, "Border");
        open.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        open.Accessibility.AccessibleName = "Open Write document";
        open.SetValue(HavenProperties.MinHeight, HavenLength.Px(38));
        open.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 14px"));
        open.SetValue(HavenProperties.FontSize, 13d);
        open.Invoked += (_, _) => OwnOriginalCallback(() => { OpenRequested?.Invoke(this, EventArgs.Empty); });
        headingActions.Add(open);
        var import = Btn("Write.Pill.Import", "Import", ButtonVariant.Ghost);
        import.Accessibility.AccessibleName = "Import document";
        import.SetValue(HavenProperties.MinHeight, HavenLength.Px(38));
        import.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 14px"));
        import.SetValue(HavenProperties.FontSize, 13d);
        import.Invoked += (_, _) => OwnOriginalCallback(() => { ImportRequested?.Invoke(this, EventArgs.Empty); });
        headingActions.Add(import);
        var templates = Btn("Write.Pill.Templates", "Templates", ButtonVariant.Ghost);
        templates.Accessibility.AccessibleName = "Start from a template";
        templates.SetValue(HavenProperties.MinHeight, HavenLength.Px(38));
        templates.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 14px"));
        templates.SetValue(HavenProperties.FontSize, 13d);
        templates.Invoked += (_, _) => OwnOriginalCallback(() => OpenTemplatesMenu());
        _libraryTemplatesButton = templates;
        headingActions.Add(templates);
        foreach (var button in new[] { open, import, templates, create })
            button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(19)));
        headingActions.Add(create);
        heading.Add(headingActions); start.Add(heading);

        if (_recoverableDrafts.Count > 0)
        {
            var recovery = new Container { Name = "Write.Library.Recovery", Layout = HavenLayout.Vertical };
            recovery.SetValue(HavenProperties.Background, "SurfaceRaised");
            recovery.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
            recovery.SetValue(HavenProperties.Padding, HavenThickness.Parse("18px"));
            recovery.SetValue(HavenProperties.Gap, HavenLength.Px(8));
            var recoveryTitle = new HavenText("Recovered drafts") { Name = "Write.Library.Recovery.Title", Level = TextLevel.Paragraph };
            recoveryTitle.SetValue(HavenProperties.FontWeight, 700);
            recovery.Add(recoveryTitle);
            recovery.Add(Caption("These drafts were kept in recovery and have not been saved to the library yet."));
            foreach (var draft in _recoverableDrafts)
            {
                var label = string.IsNullOrWhiteSpace(draft.Title) ? "Untitled document" : draft.Title;
                var row = new Container { Name = $"Write.Library.Recovery.Row.{draft.Id:N}", Layout = HavenLayout.Wrap };
                row.SetValue(HavenProperties.Gap, HavenLength.Px(8));
                var recover = Btn($"Write.Library.Recovery.Open.{draft.Id:N}", $"Recover '{label}'", ButtonVariant.Primary);
                var draftId = draft.Id;
                recover.Invoked += (_, _) => OwnOriginalCallback(() => RecoverDraftRequested?.Invoke(draftId));
                row.Add(recover);
                var discard = Btn($"Write.Library.Recovery.Discard.{draft.Id:N}", "Discard");
                discard.Invoked += (_, _) => OwnOriginalCallback(() => DiscardDraftRequested?.Invoke(draftId));
                row.Add(discard);
                recovery.Add(row);
            }
            start.Add(recovery);
        }

        var recentRow = new Container { Name = "Write.Library.SearchRow", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        recentRow.SetValue(HavenProperties.Margin, HavenThickness.Parse("14px 0px 4px 0px"));
        var recent = new HavenText("Recent documents");
        recent.SetValue(HavenProperties.FontSize, 18d);
        recent.SetValue(HavenProperties.FontWeight, 700);
        recent.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        recentRow.Add(recent);
        var search = Field("Write.Library.Search", "Search recent", "Search recent");
        search.SetValue(HavenProperties.Foreground, "TextPrimary");
        search.SetValue(HavenProperties.Background, "SurfaceSecondary");
        search.Text = _librarySearch;
        search.SetValue(HavenProperties.Column, 1);
        search.SetValue(HavenProperties.Width, HavenLength.Px(_windowWidth < 750 ? 212 : 294));
        search.SetValue(HavenProperties.Height, HavenLength.Px(36));
        search.SetValue(HavenProperties.MinHeight, HavenLength.Px(36));
        search.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(18)));
        search.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        search.SetValue(HavenProperties.FontSize, 13d);
        search.Invalidated += OnLibrarySearchInvalidated;
        _librarySearchField = search;
        recentRow.Add(search);
        start.Add(recentRow);
        var table = new Container { Name = "Write.Library.Recent", Layout = HavenLayout.Vertical };
        table.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        table.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        _libraryRecentTable = table;
        PopulateLibraryRecentTable(table);
        start.Add(table);
        return start;
    }

    private void OnLibrarySearchInvalidated(object? sender, EventArgs e)
    {
        if (_librarySearchField is null) return;
        var next = _librarySearchField.Text ?? string.Empty;
        if (string.Equals(next, _librarySearch, StringComparison.Ordinal)) return;
        _librarySearch = next;
        if (_libraryRecentTable is not null)
        {
            _libraryRecentTable.Children.ToList().ForEach(child => child.Parent?.Remove(child));
            PopulateLibraryRecentTable(_libraryRecentTable);
        }
    }

    private void PopulateLibraryRecentTable(Container table)
    {
        var query = _librarySearch.Trim();
        if (_libraryDocuments.Count == 0)
        {
            table.Add(Caption("No local documents yet. Create a blank document or import a file."));
            return;
        }
        var matches = _libraryDocuments.Where(document =>
            query.Length == 0 ||
            document.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            "This device Write library".Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (document.HasRecovery ? "Recovered draft" : "Available").Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
        {
            table.Add(Caption($"No documents match \"{query}\"."));
            return;
        }
        foreach (var document in matches)
        {
            var row = new Container { Name = $"Write.Library.Row.{document.Id:N}", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto Auto" };
            row.SetValue(HavenProperties.Gap, HavenLength.Px(4));
            row.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 18px 12px 16px"));
            row.SetValue(HavenProperties.Background, "SurfaceRaised");
            row.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(18)));
            var card = Btn($"Write.Library.Card.{document.Id:N}", document.Title);
            DocumentOmnibar.ConfigureCommand(card, "document", $"Open {document.Title}, version {document.Version}", document.Title);
            card.SetValue(HavenProperties.Padding, HavenThickness.Zero);
            card.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Stretch);
            row.Accessibility.Role = HavenAccessibleRole.Button;
            row.Accessibility.Focusable = true;
            row.Accessibility.AccessibleName = $"Open {document.Title}, version {document.Version}";
            row.SetValue(HavenProperties.Cursor, HavenCursor.Pointer);
            row.Invoked += (_, _) => OwnOriginalCallback(() => DocumentOpenRequested?.Invoke(document.Id));
            card.Accessibility.Focusable = false;
            card.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.None);
            row.Add(card);
            var version = Caption($"v{document.Version}");
            version.SetValue(HavenProperties.Column, 1);
            version.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            row.Add(version);
            var availability = document.HasRecovery ? "  ·  Recovered draft" : "";
            var details = Caption($"{document.WordCount} {(document.WordCount == 1 ? "word" : "words")}  ·  {document.UpdatedAt.ToLocalTime():g}{availability}");
            details.SetValue(HavenProperties.Margin, HavenThickness.Parse("0px 0px 0px 24px"));
            details.SetValue(HavenProperties.Row, 1);
            details.SetValue(HavenProperties.ColumnSpan, 2);
            version.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.None);
            details.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.None);
            row.Add(details); table.Add(row);
        }
    }

    private void OpenTemplatesMenu()
    {
        _openPopup?.Dismiss();
        var items = _templates.Count == 0
            ? new List<PopupMenuItem> { new("No saved templates yet", () => { }, Enabled: false) }
            : _templates.Select(template => new PopupMenuItem($"New from '{template.Name}'",
                () => OwnOriginalCallback(() => TemplateRequested?.Invoke(template.Path)))).ToList();
        ShowPopup(_libraryTemplatesButton ?? HeaderFileButton, items, "Write.Library.TemplatesMenu", "Templates");
    }

    private void AddEmphasis(string key, string label, bool selected, WriteCharacterFormat format)
    {
        var button = Btn("Write.Home." + (key == "strikethrough" ? "Strike" : label), label);
        button.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            Apply(editor => { editor.ToggleSelectionCharacter(format); return true; });
            FocusDocumentRequested?.Invoke();
        });
        FormatCommand(button, key, label, selected);
    }
    private Input NumberField(string name, string accessible, double value, Action<double> apply, double width) { var input = Field(name, accessible, value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)); input.Text = value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); input.SetValue(HavenProperties.Width, HavenLength.Px(width)); input.TextChanged += (_, _) => OwnOriginalCallback(() => { if (_suppress || !double.TryParse(input.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return; apply(parsed); }); return input; }
    private void Apply(Func<WriteDocumentEditor, bool> action) { if (_editor is null || !action(_editor)) return; RebuildAll(); }
    private void UpdateAfterTyping()
    {
        if (_editor is null) return;
        RebuildSectionsPane();
        UpdateStats();
        PresentationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateStats()
    {
        if (_editor is null) return;
        var stats = _editor.Statistics;
        var words = SectionsPane.GetValue(HavenProperties.Visibility) == HavenVisibility.Visible
            ? "" : $"{stats.Words} {(stats.Words == 1 ? "word" : "words")} · ";
        StatusText.Content = $"{words}{stats.Characters} characters · {stats.ReadingMinutes} min read";
        ZoomStatusText.Content = $"{Math.Round(DocumentSurface.Zoom * 100)}%";
        UpdatePagePosition();
        UpdateSectionsFooter();
    }
    private void SetDocumentZoom(double zoom) { DocumentSurface.SetZoom(zoom); UpdateStats(); }
    private static string Label(NotesBlock block) => block.Kind switch { NotesBlockKind.Heading => $"Heading {NotesNamedStyle.HeadingLevel(block.StyleId)}", NotesBlockKind.List when block.List is not null => block.List.Kind + " list", _ => block.Kind.ToString() };
    private static Container Bar(string name, int row) { var bar = new Container { Name = name, Layout = HavenLayout.Horizontal }; bar.SetValue(HavenProperties.Row, row); bar.SetValue(HavenProperties.Gap, HavenLength.Px(6)); bar.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll); bar.SetValue(HavenProperties.Padding, HavenThickness.Parse("4px 18px")); return bar; }
    private static HavenButton Btn(string name, string label, ButtonVariant variant = ButtonVariant.Ghost) { var button = new HavenButton { Name = name, Content = label, Variant = variant }; button.Accessibility.AccessibleName = label; button.SetValue(HavenProperties.FontSize, 12d); button.SetValue(HavenProperties.FontWeight, 600); button.SetValue(HavenProperties.MinHeight, HavenLength.Px(30)); button.SetValue(HavenProperties.Padding, HavenThickness.Parse("5px 9px")); button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(6))); return button; }
    private static Input Field(string name, string accessible, string placeholder) { var input = new Input { Name = name, Placeholder = placeholder }; input.Accessibility.AccessibleName = accessible; input.SetValue(HavenProperties.MinHeight, HavenLength.Px(40)); return input; }
    private static Select Choice(string name, string accessible, IReadOnlyList<string> items, int index) { var select = new Select { Name = name, Items = items, SelectedIndex = index }; select.Accessibility.AccessibleName = accessible; select.SetValue(HavenProperties.MinWidth, HavenLength.Px(116)); return select; }
    private static HavenText Caption(string text) { var value = new HavenText(text) { Level = TextLevel.Caption }; value.SetValue(HavenProperties.Foreground, "TextSecondary"); return value; }
    internal void RequestRetirement()
    {
        if (_retiring) return;
        _retiring = true;
        DismissPopup();
        _statsDebouncer.Dispose();
        DocumentSurface.RequestOriginalRetirement();
        TitleInput.TextChanged -= OnTitleInvalidated;
        DocumentSurface.SelectionChanged -= OnDocumentSelectionChanged;
        if (_editor is not null) _editor.Changed -= OnEditorChanged;
        Root.SetValue(HavenProperties.Enabled, false);
    }

    private void OwnOriginalCallback(Action callback)
    {
        if (_disposed || _retiring) return;
        if (_originalCallbackOwner is { } owner) owner(() => { if (!_disposed && !_retiring) callback(); });
        else callback();
    }

    public void Dispose() { if (_disposed) return; RequestRetirement(); _disposed = true; PreviousRequested = null; NextRequested = null; NewRequested = null; OpenRequested = null; ImportRequested = null; ExportRequested = null; SaveRequested = null; ImageRequested = null; DocumentChanged = null; }
}
