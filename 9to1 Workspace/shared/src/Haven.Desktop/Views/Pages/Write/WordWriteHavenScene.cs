using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Write;

internal enum WordWriteRibbonTab { Home, Insert, Layout, Review }

/// <summary>Word-class Haven.UI surface for Write. Platform code only hosts this scene.</summary>
internal sealed partial class WordWriteHavenScene : IDisposable
{
    private bool _suppress;
    private bool _disposed;
    private bool _retiring;
    private readonly Action<Action>? _originalCallbackOwner;
    private readonly Action<Action>? _scheduleOriginalStats;
    private WordWriteRibbonTab _tab = WordWriteRibbonTab.Home;
    private WriteDocumentEditor? _editor;
    private IReadOnlyList<NotesDocumentSummary> _libraryDocuments = [];
    private readonly Dictionary<Guid, Input> _blockInputs = [];
    private string _find = string.Empty, _replace = string.Empty, _comment = string.Empty, _citationTitle = string.Empty, _citationAuthors = string.Empty, _citationUrl = string.Empty;
    private string _lastFindQuery = string.Empty;
    private WriteFindResult? _lastFindMatch;
    private string _aiInstruction = string.Empty; private bool _allowAiDocumentContext; private NotesAiChange? _pendingAiChange; private IReadOnlyList<string> _aiModels = []; private string _selectedAiModel = string.Empty;
    private readonly Haven.Desktop.HavenUI.Runtime.TrailingDebouncer _statsDebouncer = new(TimeSpan.FromMilliseconds(300));

    public WordWriteHavenScene(Action<Action>? originalCallbackOwner = null, Action<Action>? scheduleOriginalStats = null)
    {
        _originalCallbackOwner = originalCallbackOwner;
        _scheduleOriginalStats = scheduleOriginalStats;
        Root = new Page { Name = "Write.Word.Root", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto 1fr Auto" };
        Root.SetValue(HavenProperties.Background, "Surface");
        Root.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);

        Chrome = new Container { Name = "Write.Word.Chrome", Layout = HavenLayout.Vertical };
        Chrome.SetValue(HavenProperties.Background, "SurfaceRaised");
        Chrome.SetValue(HavenProperties.Gap, HavenLength.Px(0));

        Header = new Container { Name = "Write.Word.Header", Layout = HavenLayout.Grid, Columns = "Auto 1fr Auto Auto Auto", Rows = "Auto" };
        Header.SetValue(HavenProperties.Background, "SurfaceRaised");
        Header.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 20px"));
        Header.SetValue(HavenProperties.MinHeight, HavenLength.Px(44));
        Header.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        Header.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        HeaderFileButton = Btn("Write.Header.File", "Write");
        HeaderFileButton.Accessibility.AccessibleName = "Document file menu";
        HeaderFileButton.SetValue(HavenProperties.Foreground, "ButtonTextPrimary");
        HeaderFileButton.SetValue(HavenProperties.FontWeight, 700);
        HeaderFileButton.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        HeaderFileButton.Invoked += (_, _) => OwnOriginalCallback(OpenFileMenu);
        Header.Add(HeaderFileButton);
        TitleInput = Field("Write.Word.Title", "Document title", "Untitled document");
        TitleInput.SetValue(HavenProperties.Column, 1);
        TitleInput.SetValue(HavenProperties.FontSize, 15d);
        TitleInput.SetValue(HavenProperties.FontWeight, 600);
        TitleInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(32));
        TitleInput.SetValue(HavenProperties.Background, "Transparent");
        TitleInput.SetValue(HavenProperties.Foreground, "ButtonTextPrimary");
        TitleInput.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(4)));
        Header.Add(TitleInput);
        DocumentPositionText = Caption("Local document");
        DocumentPositionText.SetValue(HavenProperties.Column, 2);
        DocumentPositionText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        Header.Add(DocumentPositionText);
        SaveStateText = Caption(string.Empty);
        SaveStateText.Name = "Write.Header.SaveState";
        SaveStateText.Accessibility.AccessibleName = "Saving state";
        SaveStateText.SetValue(HavenProperties.Column, 3);
        SaveStateText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        SaveStateText.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        Header.Add(SaveStateText);
        ModeSegment = new Container { Name = "Write.Mode.Segment", Layout = HavenLayout.Horizontal };
        ModeSegment.SetValue(HavenProperties.Column, 4);
        ModeSegment.SetValue(HavenProperties.Gap, HavenLength.Px(2));
        ModeSegment.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        ModeEditButton = Btn("Write.Mode.Edit", "Edit");
        ModeSuggestButton = Btn("Write.Mode.Suggest", "Suggest");
        ModeViewButton = Btn("Write.Mode.View", "View");
        ModeEditButton.Invoked += (_, _) => OwnOriginalCallback(() => SetEditMode(WriteEditMode.Edit));
        ModeSuggestButton.Invoked += (_, _) => OwnOriginalCallback(() => SetEditMode(WriteEditMode.Suggest));
        ModeViewButton.Invoked += (_, _) => OwnOriginalCallback(() => SetEditMode(WriteEditMode.View));
        ModeSegment.Add(ModeEditButton); ModeSegment.Add(ModeSuggestButton); ModeSegment.Add(ModeViewButton);
        Header.Add(ModeSegment);
        Chrome.Add(Header);

        QuickBar = Bar("Write.Word.Quick", 0);
        QuickBar.SetValue(HavenProperties.Background, "Surface");
        QuickBar.SetValue(HavenProperties.Margin, HavenThickness.Parse("2px 12px 0px 12px"));
        QuickBar.SetValue(HavenProperties.Padding, HavenThickness.Parse("2px 6px"));
        QuickBar.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        QuickBar.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(28)));
        QuickBar.SetValue(HavenProperties.Gap, HavenLength.Px(3));
        PreviousButton = Btn("Write.Previous", "Previous"); NextButton = Btn("Write.Next", "Next");
        NewButton = Btn("Write.New", "New"); ImportButton = Btn("Write.Import", "Open"); ExportButton = Btn("Write.Export", "Export");
        SaveButton = Btn("Write.Save", "Save", ButtonVariant.Primary); UndoButton = Btn("Write.Undo", "Undo"); RedoButton = Btn("Write.Redo", "Redo");
        foreach (var value in new[] { SaveButton, UndoButton, RedoButton, NewButton, ImportButton, ExportButton, PreviousButton, NextButton }) QuickBar.Add(value);
        Chrome.Add(QuickBar);
        Ribbon = new Container { Name = "Write.Word.Ribbon", Layout = HavenLayout.Vertical }; Ribbon.SetValue(HavenProperties.Background, "SurfaceRaised"); Ribbon.SetValue(HavenProperties.Padding, HavenThickness.Parse("2px 12px 3px 12px")); Ribbon.SetValue(HavenProperties.Gap, HavenLength.Px(2)); RibbonTabs = new Container { Name = "Write.Word.RibbonTabs", Layout = HavenLayout.Grid, Columns = "Auto Auto Auto Auto 1fr Auto", Rows = "Auto" }; RibbonTabs.SetValue(HavenProperties.Gap, HavenLength.Px(3)); RibbonTabs.SetValue(HavenProperties.Padding, HavenThickness.Parse("4px 18px")); HomeTab = Btn("Write.Tab.Home", "Home"); InsertTab = Btn("Write.Tab.Insert", "Insert"); LayoutTab = Btn("Write.Tab.Layout", "Layout"); ReviewTab = Btn("Write.Tab.Review", "Review"); HomeTab.SetValue(HavenProperties.Column, 0); InsertTab.SetValue(HavenProperties.Column, 1); LayoutTab.SetValue(HavenProperties.Column, 2); ReviewTab.SetValue(HavenProperties.Column, 3); foreach (var value in new[] { HomeTab, InsertTab, LayoutTab, ReviewTab }) RibbonTabs.Add(value); ViewsButton = Btn("Write.Views", "Views"); ViewsButton.Accessibility.AccessibleName = "Document views"; ViewsButton.SetValue(HavenProperties.Column, 5); ViewsButton.Invoked += (_, _) => OwnOriginalCallback(OpenViewsMenu); RibbonTabs.Add(ViewsButton); Ribbon.Add(RibbonTabs); RibbonContent = new Container { Name = "Write.Word.RibbonContent", Layout = HavenLayout.Horizontal }; RibbonContent.SetValue(HavenProperties.Gap, HavenLength.Px(3)); RibbonContent.SetValue(HavenProperties.Background, "Surface"); RibbonContent.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(28))); RibbonContent.SetValue(HavenProperties.Padding, HavenThickness.Parse("2px 6px")); RibbonContent.SetValue(HavenProperties.MinHeight, HavenLength.Px(34)); RibbonContent.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll); Ribbon.Add(RibbonContent); Chrome.Add(Ribbon);
        Ruler = CreateRuler();
        Chrome.Add(Ruler);
        Root.Add(Chrome);

        Scroller = new Container { Name = "Write.Word.Scroller", Layout = HavenLayout.Grid, Columns = "0px 1fr", Rows = "1fr" };
        Scroller.SetValue(HavenProperties.Row, 1);
        Scroller.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        Scroller.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        Scroller.SetValue(HavenProperties.Responsive, true);
        Scroller.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        Scroller.SetValue(HavenProperties.Background, "Surface");
        SectionsPane = new Container { Name = "Write.SectionsPane", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto 1fr Auto" };
        SectionsPane.SetValue(HavenProperties.Width, HavenLength.Px(240));
        SectionsPane.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        SectionsPane.SetValue(HavenProperties.Responsive, true);
        SectionsPane.SetValue(HavenProperties.Background, "SurfaceRaised");
        SectionsPane.SetValue(HavenProperties.BorderColor, "Border");
        SectionsPane.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        SectionsPane.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px 10px"));
        SectionsPane.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        var sectionsHeader = new Container { Name = "Write.Sections.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        var sectionsTitle = new HavenText("Sections") { Name = "Write.Sections.Title", Level = TextLevel.Paragraph };
        sectionsTitle.SetValue(HavenProperties.Foreground, "ButtonTextPrimary");
        sectionsTitle.SetValue(HavenProperties.FontWeight, 600);
        sectionsTitle.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        sectionsHeader.Add(sectionsTitle);
        SectionsNewButton = Btn("Write.Sections.New", "+");
        SectionsNewButton.Accessibility.AccessibleName = "New section";
        SectionsNewButton.SetValue(HavenProperties.Column, 1);
        SectionsNewButton.Invoked += (_, _) => OwnOriginalCallback(CreateSectionFromPane);
        sectionsHeader.Add(SectionsNewButton);
        SectionsPane.Add(sectionsHeader);
        SectionsRows = new Container { Name = "Write.Sections.Rows", Layout = HavenLayout.Vertical };
        SectionsRows.SetValue(HavenProperties.Row, 1);
        SectionsRows.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        SectionsRows.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        SectionsPane.Add(SectionsRows);
        var sectionsFooter = new Container { Name = "Write.Sections.Footer", Layout = HavenLayout.Vertical };
        sectionsFooter.SetValue(HavenProperties.Row, 2);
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
        Root.Add(Scroller);

        StatusBar = new Container { Name = "Write.StatusBar", Layout = HavenLayout.Grid, Columns = "Auto Auto 1fr Auto Auto Auto Auto Auto", Rows = "Auto" };
        StatusBar.SetValue(HavenProperties.Row, 2);
        StatusBar.SetValue(HavenProperties.Background, "SurfaceRaised");
        StatusBar.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 20px"));
        StatusBar.SetValue(HavenProperties.MinHeight, HavenLength.Px(29));
        StatusBar.SetValue(HavenProperties.Gap, HavenLength.Px(18));
        StatusText = Caption("Opening local documents…"); StatusText.Name = "Write.Status"; StatusBar.Add(StatusText);
        PagePositionText = Caption(string.Empty); PagePositionText.Name = "Write.Status.PagePosition"; PagePositionText.Accessibility.AccessibleName = "Current page or section"; PagePositionText.SetValue(HavenProperties.Column, 1); PagePositionText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center); StatusBar.Add(PagePositionText);
        SectionsToggleButton = Btn("Write.Status.Sections", "Sections"); SectionsToggleButton.SetValue(HavenProperties.Column, 3); SectionsToggleButton.Invoked += (_, _) => OwnOriginalCallback(ToggleSections); StatusBar.Add(SectionsToggleButton);
        ReviewButton = Btn("Write.Status.Review", "Review"); ReviewButton.SetValue(HavenProperties.Column, 4); ReviewButton.Invoked += (_, _) => OwnOriginalCallback(() => SetTab(_tab == WordWriteRibbonTab.Review ? WordWriteRibbonTab.Home : WordWriteRibbonTab.Review)); StatusBar.Add(ReviewButton);
        StatusZoomOutButton = Btn("Write.Status.ZoomOut", "−"); StatusZoomOutButton.Accessibility.AccessibleName = "Zoom out"; StatusZoomOutButton.SetValue(HavenProperties.Column, 5);
        ZoomStatusText = Caption("100%"); ZoomStatusText.Name = "Write.Status.Zoom"; ZoomStatusText.SetValue(HavenProperties.Column, 6); ZoomStatusText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        StatusZoomInButton = Btn("Write.Status.ZoomIn", "+"); StatusZoomInButton.Accessibility.AccessibleName = "Zoom in"; StatusZoomInButton.SetValue(HavenProperties.Column, 7);
        StatusBar.Add(StatusZoomOutButton); StatusBar.Add(ZoomStatusText); StatusBar.Add(StatusZoomInButton); Root.Add(StatusBar);
        TitleInput.Invalidated += OnTitleInvalidated; PreviousButton.Invoked += (_, _) => OwnOriginalCallback(() => { PreviousRequested?.Invoke(this, EventArgs.Empty); }); NextButton.Invoked += (_, _) => OwnOriginalCallback(() => { NextRequested?.Invoke(this, EventArgs.Empty); }); NewButton.Invoked += (_, _) => OwnOriginalCallback(() => { NewRequested?.Invoke(this, EventArgs.Empty); }); ImportButton.Invoked += (_, _) => OwnOriginalCallback(() => { ImportRequested?.Invoke(this, EventArgs.Empty); }); ExportButton.Invoked += (_, _) => OwnOriginalCallback(() => { ExportRequested?.Invoke(this, EventArgs.Empty); }); SaveButton.Invoked += (_, _) => OwnOriginalCallback(() => { SaveRequested?.Invoke(this, EventArgs.Empty); }); UndoButton.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => editor.Undo()); }); RedoButton.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => editor.Redo()); }); HomeTab.Invoked += (_, _) => OwnOriginalCallback(() => { SetTab(WordWriteRibbonTab.Home); }); InsertTab.Invoked += (_, _) => OwnOriginalCallback(() => { SetTab(WordWriteRibbonTab.Insert); }); LayoutTab.Invoked += (_, _) => OwnOriginalCallback(() => { SetTab(WordWriteRibbonTab.Layout); }); ReviewTab.Invoked += (_, _) => OwnOriginalCallback(() => { SetTab(WordWriteRibbonTab.Review); }); StatusZoomOutButton.Invoked += (_, _) => OwnOriginalCallback(() => { SetDocumentZoom(DocumentSurface.Zoom - .1); }); StatusZoomInButton.Invoked += (_, _) => OwnOriginalCallback(() => { SetDocumentZoom(DocumentSurface.Zoom + .1); });
    }

    public event EventHandler? LibraryRequested; public event Action<Guid>? DocumentOpenRequested; public event Action<string, bool, string>? AiProposalRequested; public event EventHandler? AiApplyRequested; public event EventHandler? AiRejectRequested; public event EventHandler? PreviousRequested; public event EventHandler? NextRequested; public event EventHandler? NewRequested; public event EventHandler? ImportRequested; public event EventHandler? ExportRequested; public event EventHandler? SaveRequested; public event EventHandler? ImageRequested; public event EventHandler? DocumentChanged;
    public event Action<string>? TitleChanged { add { } remove { } }
    public event Action<WriteBlockTextChangedEventArgs>? BlockTextChanged { add { } remove { } }
    public Page Root { get; } public Container Chrome { get; } public Container Header { get; } public Container QuickBar { get; } public Container Ribbon { get; } public Container RibbonTabs { get; } public Container RibbonContent { get; } public Container Ruler { get; } public Container Scroller { get; } public Container SectionsPane { get; } public Container SectionsRows { get; } public Container DocumentScroller { get; } public Container DocumentHost { get; } public WriteDocumentSurface DocumentSurface { get; } public Container StatusBar { get; } public Container ModeSegment { get; }
    public Input TitleInput { get; } public HavenText DocumentPositionText { get; } public HavenText SaveStateText { get; } public HavenText StatusText { get; } public HavenText ZoomStatusText { get; } public HavenText PagePositionText { get; } public HavenText SectionsFooterCounts { get; }
    public HavenButton HeaderFileButton { get; } public HavenButton ModeEditButton { get; } public HavenButton ModeSuggestButton { get; } public HavenButton ModeViewButton { get; } public HavenButton ViewsButton { get; } public HavenButton SectionsNewButton { get; } public HavenButton SectionsViewContinuousButton { get; } public HavenButton SectionsViewPagesButton { get; } public HavenButton SectionsViewBookButton { get; } public HavenButton SectionsToggleButton { get; } public HavenButton ReviewButton { get; }
    public HavenButton PreviousButton { get; } public HavenButton NextButton { get; } public HavenButton NewButton { get; } public HavenButton ImportButton { get; } public HavenButton ExportButton { get; } public HavenButton SaveButton { get; } public HavenButton UndoButton { get; } public HavenButton RedoButton { get; } public HavenButton HomeTab { get; } public HavenButton InsertTab { get; } public HavenButton LayoutTab { get; } public HavenButton ReviewTab { get; } public HavenButton StatusZoomOutButton { get; } public HavenButton StatusZoomInButton { get; }
    public IReadOnlyDictionary<Guid, Input> BlockInputs => _blockInputs; public NotesDocument? Document => _editor?.Document;
    public Guid? SelectedBlockId => _editor?.SelectedBlockId; public string SelectedText => _editor?.SelectedText ?? string.Empty;

    public void SetDocument(NotesDocument document, int index, int count) { if (_editor is not null) _editor.Changed -= OnEditorChanged; _editor = new WriteDocumentEditor(document); _editor.InitializeSharedInkTracking(); _editor.Changed += OnEditorChanged; _pendingAiChange = document.AiChanges.LastOrDefault(change => change.Status == NotesAiChangeStatus.Proposed); _suppress = true; try { TitleInput.Text = document.Title; TitleInput.SetValue(HavenProperties.Enabled, true); } finally { _suppress = false; } DocumentPositionText.Content = $"{index + 1} of {Math.Max(1, count)} · v{document.Version}"; _editMode = WriteEditMode.Edit; SetSaveState(null); ApplySurfaceReadOnly(); DismissPopup(); RebuildAll(); }
    public void SetLibrary(IReadOnlyList<NotesDocumentSummary> documents)
    {
        if (_editor is not null) _editor.Changed -= OnEditorChanged;
        _editor = null; _pendingAiChange = null; _libraryDocuments = documents ?? [];
        _suppress = true; try { TitleInput.Text = "Write"; TitleInput.SetValue(HavenProperties.Enabled, false); } finally { _suppress = false; }
        SetSaveState(null); PagePositionText.Content = string.Empty; DismissPopup();
        DocumentPositionText.Content = _libraryDocuments.Count == 1 ? "1 local document" : $"{_libraryDocuments.Count} local documents";
        RebuildAll();
    }
    public void SetAiModels(IReadOnlyList<string> models) { _aiModels = models ?? []; if (!_aiModels.Contains(_selectedAiModel, StringComparer.Ordinal)) _selectedAiModel = _aiModels.FirstOrDefault() ?? string.Empty; if (_tab == WordWriteRibbonTab.Review) RebuildRibbon(); }
    public void SetPendingAiChange(NotesAiChange? change) { _pendingAiChange = change; if (_tab == WordWriteRibbonTab.Review) RebuildRibbon(); }
    public bool ApplyPendingAiChange() { if (_editor is null || _pendingAiChange is null || !_editor.ApplyAiChange(_pendingAiChange)) return false; _pendingAiChange = null; RebuildAll(); return true; }
    public bool RejectPendingAiChange() { if (_editor is null || _pendingAiChange is null || !_editor.RejectAiChange(_pendingAiChange)) return false; _pendingAiChange = null; RebuildAll(); return true; }
    public void SetTitleFromModel(string title) { _suppress = true; try { TitleInput.Text = title ?? string.Empty; } finally { _suppress = false; } }
    public void SetStatus(string text) => StatusText.Content = text ?? string.Empty;
    public void InsertMedia(NotesMediaData media) { if (_editor is null) return; _editor.InsertMedia(media); RebuildAll(); }
    public void SetBusy(bool busy) { foreach (var button in Root.DescendantsAndSelf().OfType<HavenButton>()) button.SetValue(HavenProperties.Enabled, !busy); TitleInput.SetValue(HavenProperties.Enabled, !busy && _editor is not null); if (!busy) RefreshCommands(); }

    private void OnTitleInvalidated(object? sender, EventArgs e) => OwnOriginalCallback(() => OnTitleInvalidatedCore(sender, e));
    private void OnTitleInvalidatedCore(object? sender, EventArgs e) { if (_suppress || _editor is null || _editMode != WriteEditMode.Edit || TitleInput.Text == _editor.Document.Title) return; _editor.SetTitle(TitleInput.Text); }
    private void OnEditorChanged(object? sender, EventArgs e) => OwnOriginalCallback(() => OnEditorChangedCore(sender, e));
    private void OnEditorChangedCore(object? sender, EventArgs e) { if (_editor is null) return; _suppress = true; try { if (TitleInput.Text != _editor.Document.Title) TitleInput.Text = _editor.Document.Title; } finally { _suppress = false; } DocumentSurface.InvalidateDocument(); // Word counts over the whole document are expensive: settle for 300ms while typing.
if (_scheduleOriginalStats is { } schedule) schedule(UpdateStats);
else _statsDebouncer.Schedule(() => OwnOriginalCallback(UpdateStats));
RefreshCommands(); DocumentChanged?.Invoke(this, EventArgs.Empty); PresentationChanged?.Invoke(this, EventArgs.Empty); }
    private void SetTab(WordWriteRibbonTab tab) { _tab = tab; RebuildRibbon(); }
    private void RebuildAll() { RebuildRibbon(); RebuildDocument(); RebuildSectionsPane(); UpdateStats(); RefreshCommands(); PresentationChanged?.Invoke(this, EventArgs.Empty); }
    private void RefreshCommands() { if (_editor is null) return; UndoButton.SetValue(HavenProperties.Enabled, _editor.CanUndo); RedoButton.SetValue(HavenProperties.Enabled, _editor.CanRedo); StyleRibbonTab(HomeTab, _tab == WordWriteRibbonTab.Home); StyleRibbonTab(InsertTab, _tab == WordWriteRibbonTab.Insert); StyleRibbonTab(LayoutTab, _tab == WordWriteRibbonTab.Layout); StyleRibbonTab(ReviewTab, _tab == WordWriteRibbonTab.Review); ReviewButton.Content = _tab == WordWriteRibbonTab.Review ? "Review open" : "Review"; ReviewButton.Variant = _tab == WordWriteRibbonTab.Review ? ButtonVariant.Primary : ButtonVariant.Ghost; UpdatePagePosition(); ApplyEditModeGating(); }
    private void RebuildRibbon() { RibbonContent.Children.ToList().ForEach(child => child.Parent?.Remove(child)); if (_editor is null) return; switch (_tab) { case WordWriteRibbonTab.Home: HomeModern(); break; case WordWriteRibbonTab.Insert: InsertModern(); break; case WordWriteRibbonTab.Layout: LayoutModern(); break; case WordWriteRibbonTab.Review: Review(); AddReadAloudControls(); break; } AddSharedInkControls(); BuildRibbonGroups(); RefreshCommands(); }

    private void Home()
    {
        var editor = _editor!; var block = editor.SelectedBlock; var run = editor.ActiveRun; var styles = editor.Document.Styles; var styleIndex = block is null ? -1 : styles.FindIndex(value => value.Id.Equals(block.StyleId, StringComparison.OrdinalIgnoreCase)); var style = Choice("Write.Home.Style", "Paragraph style", styles.Select(value => value.Id).ToArray(), styleIndex); style.SelectionChanged += (_, _) => OwnOriginalCallback(() => { if (style.SelectedItem is { } id) Apply(value => { value.ApplyStyle(id); return true; }); }); RibbonContent.Add(style);
        var font = Field("Write.Home.Font", "Font family", "Font"); font.Text = run?.FontFamily ?? "Montserrat"; font.SetValue(HavenProperties.Width, HavenLength.Px(145)); font.Invalidated += (_, _) => OwnOriginalCallback(() => { if (!_suppress && run is not null && !font.Text.Equals(run.FontFamily, StringComparison.Ordinal)) editor.SetFontFamily(font.Text); }); RibbonContent.Add(font);
        RibbonContent.Add(NumberField("Write.Home.Size", "Font size", run?.FontSize ?? 14, editor.SetFontSize, 68)); RibbonContent.Add(Format("Write.Home.Bold", "B", run?.Bold == true, WriteCharacterFormat.Bold)); RibbonContent.Add(Format("Write.Home.Italic", "I", run?.Italic == true, WriteCharacterFormat.Italic)); RibbonContent.Add(Format("Write.Home.Underline", "U", run?.Underline == true, WriteCharacterFormat.Underline)); RibbonContent.Add(Format("Write.Home.Strike", "S", run?.StrikeThrough == true, WriteCharacterFormat.StrikeThrough));
        var fore = Field("Write.Home.Foreground", "Text colour", "#FF000000"); fore.Text = run?.Foreground ?? "#FFEEEEEE"; fore.SetValue(HavenProperties.Width, HavenLength.Px(112)); fore.Invalidated += (_, _) => OwnOriginalCallback(() => { if (!_suppress) editor.SetForeground(fore.Text); }); RibbonContent.Add(fore); var high = Field("Write.Home.Highlight", "Highlight colour", "#FFFFFF00"); high.Text = run?.Background ?? "#00000000"; high.SetValue(HavenProperties.Width, HavenLength.Px(112)); high.Invalidated += (_, _) => OwnOriginalCallback(() => { if (!_suppress) editor.SetBackground(high.Text); }); RibbonContent.Add(high); var link = Field("Write.Home.Link", "Hyperlink", "https://"); link.Text = run?.Link ?? string.Empty; link.SetValue(HavenProperties.Width, HavenLength.Px(150)); link.Invalidated += (_, _) => OwnOriginalCallback(() => { if (!_suppress) editor.SetLink(link.Text); }); RibbonContent.Add(link);
        foreach (var alignment in Enum.GetValues<NotesTextAlignment>()) { var button = Btn("Write.Align." + alignment, alignment.ToString(), block?.Paragraph.Alignment == alignment ? ButtonVariant.Primary : ButtonVariant.Tertiary); button.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => { value.SetAlignment(alignment); return true; }); }); RibbonContent.Add(button); }
        RibbonContent.Add(NumberField("Write.Home.LineSpacing", "Line spacing", block?.Paragraph.LineSpacing ?? 1.25, editor.SetLineSpacing, 78)); RibbonContent.Add(NumberField("Write.Home.Indent", "Left indent", block?.Paragraph.IndentLeft ?? 0, editor.SetLeftIndent, 78)); RibbonContent.Add(NumberField("Write.Home.FirstIndent", "First-line indent", block?.Paragraph.FirstLineIndent ?? 0, editor.SetFirstLineIndent, 86));
        var split = Btn("Write.Home.SplitRun", "Split run"); split.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => value.SplitRunAtCaret()); }); RibbonContent.Add(split); var merge = Btn("Write.Home.MergeRun", "Merge run"); merge.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => value.MergeRunWithPrevious()); }); RibbonContent.Add(merge); var up = Btn("Write.Home.Up", "↑ Block"); up.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => value.MoveSelected(-1)); }); RibbonContent.Add(up); var down = Btn("Write.Home.Down", "↓ Block"); down.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => value.MoveSelected(1)); }); RibbonContent.Add(down); var delete = Btn("Write.Home.Delete", "Delete block", ButtonVariant.Danger); delete.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => value.DeleteSelected()); }); RibbonContent.Add(delete);
    }

    internal void ShowInsertForTest() => Insert();
    internal void ShowReviewForTest() => Review();

    private void Insert() { AddInsert("Paragraph", NotesBlockKind.Paragraph); AddInsert("Heading 1", NotesBlockKind.Heading, style: "heading-1"); AddInsert("Heading 2", NotesBlockKind.Heading, style: "heading-2"); AddInsert("Quote", NotesBlockKind.Quote); AddInsert("Code", NotesBlockKind.Code); AddInsert("Bullets", NotesBlockKind.List, NotesListKind.Bulleted); AddInsert("Numbering", NotesBlockKind.List, NotesListKind.Numbered); AddInsert("Checklist", NotesBlockKind.List, NotesListKind.Checklist); var tableRows = 3d; var tableColumns = 3d; RibbonContent.Add(NumberField("Write.Insert.TableRows", "Table rows", tableRows, value => tableRows = Math.Clamp(Math.Round(value), 1, 100), 72)); RibbonContent.Add(NumberField("Write.Insert.TableColumns", "Table columns", tableColumns, value => tableColumns = Math.Clamp(Math.Round(value), 1, 50), 82)); var table = Btn("Write.Insert.Table", "Insert table"); table.Invoked += (_, _) => OwnOriginalCallback(() => { if (_editor is null) return; _editor.InsertTable((int)tableRows, (int)tableColumns); RebuildAll(); }); RibbonContent.Add(table); var image = Btn("Write.Insert.Image", "Image"); image.Invoked += (_, _) => OwnOriginalCallback(() => { ImageRequested?.Invoke(this, EventArgs.Empty); }); RibbonContent.Add(image); var shape = Btn("Write.Insert.CustomShape", "Custom shape"); shape.Invoked += (_, _) => OwnOriginalCallback(() => { if (_editor is null) return; _editor.InsertCustomShape(DocumentVectorShapes.CreateEditableStarter()); RebuildAll(); }); RibbonContent.Add(shape); AddInsert("Equation", NotesBlockKind.Equation); var pageBreak = Btn("Write.Insert.PageBreak", "Page break"); pageBreak.Invoked += (_, _) => OwnOriginalCallback(() => { if (_editor is null) return; _editor.InsertPageBreak(); RebuildAll(); }); RibbonContent.Add(pageBreak); AddInsert("Divider", NotesBlockKind.Divider); }
    private void AddInsert(string label, NotesBlockKind kind, NotesListKind listKind = NotesListKind.Bulleted, string? style = null) { var button = Btn("Write.Insert." + label.Replace(" ", string.Empty, StringComparison.Ordinal), label); button.Invoked += (_, _) => OwnOriginalCallback(() => { if (_editor is null) return; var block = _editor.InsertBlock(kind, listKind); if (style is not null) { _editor.SelectBlock(block.Id); _editor.ApplyStyle(style); } RebuildAll(); }); RibbonContent.Add(button); }

    private void Layout()
    {
        var editor = _editor!; var a4 = Btn("Write.Layout.A4", "A4"); a4.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => { value.SetPagePreset("A4"); return true; }); }); RibbonContent.Add(a4); var letter = Btn("Write.Layout.Letter", "Letter"); letter.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => { value.SetPagePreset("Letter"); return true; }); }); RibbonContent.Add(letter); foreach (var orientation in new[] { "Portrait", "Landscape" }) { var button = Btn("Write.Layout." + orientation, orientation, editor.Document.PageSetup.Orientation.Equals(orientation, StringComparison.OrdinalIgnoreCase) ? ButtonVariant.Primary : ButtonVariant.Tertiary); button.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => { value.SetOrientation(orientation); return true; }); }); RibbonContent.Add(button); } RibbonContent.Add(NumberField("Write.Layout.Margins", "Margins in points", editor.Document.PageSetup.MarginTopPoints, editor.SetMargins, 96)); var numbers = new Toggle { Name = "Write.Layout.PageNumbers", IsChecked = editor.Document.PageSetup.ShowPageNumbers }; numbers.Accessibility.AccessibleName = "Show page numbers"; numbers.CheckedChanged += (_, _) => OwnOriginalCallback(() => { if (!_suppress) editor.SetPageNumbers(numbers.IsChecked); }); RibbonContent.Add(numbers); foreach (var mode in new[] { NotesLayoutMode.Paginated, NotesLayoutMode.Continuous }) { var button = Btn("Write.Layout.Mode." + mode, mode.ToString(), editor.Document.LayoutMode == mode ? ButtonVariant.Primary : ButtonVariant.Tertiary); button.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(value => { value.SetLayout(mode); return true; }); }); RibbonContent.Add(button); } RibbonContent.Add(Caption($"{editor.Document.PageSetup.WidthPoints:0} × {editor.Document.PageSetup.HeightPoints:0} pt"));
    }

    private void Review()
    {
        var editor = _editor!; var stats = editor.Statistics; RibbonContent.Add(Caption($"{stats.Words} words · {stats.Characters} chars · {stats.Paragraphs} paragraphs · {stats.ReadingMinutes} min")); var modelIndex = _aiModels.ToList().FindIndex(value => value.Equals(_selectedAiModel, StringComparison.Ordinal)); var aiModel = Choice("Write.Review.AiModel", "AI model", _aiModels, modelIndex); aiModel.SelectionChanged += (_, _) => OwnOriginalCallback(() => { _selectedAiModel = aiModel.SelectedItem ?? string.Empty; }); RibbonContent.Add(aiModel); var aiInstruction = Field("Write.Review.AiInstruction", "AI edit instruction", "Describe the edit"); aiInstruction.Text = _aiInstruction; aiInstruction.SetValue(HavenProperties.Width, HavenLength.Px(220)); aiInstruction.Invalidated += (_, _) => OwnOriginalCallback(() => { _aiInstruction = aiInstruction.Text; }); RibbonContent.Add(aiInstruction); var aiContext = new Toggle { Name = "Write.Review.AiContext", IsChecked = _allowAiDocumentContext }; aiContext.Accessibility.AccessibleName = "Allow full document context for AI proposal"; aiContext.CheckedChanged += (_, _) => OwnOriginalCallback(() => { _allowAiDocumentContext = aiContext.IsChecked; }); RibbonContent.Add(aiContext); var propose = Btn("Write.Review.AiPropose", "Propose edit", ButtonVariant.Primary); propose.Invoked += (_, _) => OwnOriginalCallback(() => { if (string.IsNullOrWhiteSpace(_aiInstruction) || string.IsNullOrWhiteSpace(_selectedAiModel)) { SetStatus("Choose a model and describe the edit first."); return; } AiProposalRequested?.Invoke(_aiInstruction.Trim(), _allowAiDocumentContext, _selectedAiModel); }); RibbonContent.Add(propose); var find = Field("Write.Review.Find", "Find text", "Find"); find.Text = _find; find.SetValue(HavenProperties.Width, HavenLength.Px(140)); find.Invalidated += (_, _) => OwnOriginalCallback(() => { _find = find.Text; }); RibbonContent.Add(find); var replace = Field("Write.Review.Replace", "Replacement text", "Replace with"); replace.Text = _replace; replace.SetValue(HavenProperties.Width, HavenLength.Px(140)); replace.Invalidated += (_, _) => OwnOriginalCallback(() => { _replace = replace.Text; }); RibbonContent.Add(replace); var findPrevious = Btn("Write.Review.FindPrevious", "Find previous"); findPrevious.Invoked += (_, _) => OwnOriginalCallback(() => { NavigateFind(forward: false); }); RibbonContent.Add(findPrevious); var findNext = Btn("Write.Review.FindNext", "Find next"); findNext.Invoked += (_, _) => OwnOriginalCallback(() => { NavigateFind(forward: true); }); RibbonContent.Add(findNext); var replaceAll = Btn("Write.Review.ReplaceAll", "Replace all"); replaceAll.Invoked += (_, _) => OwnOriginalCallback(() => { var count = editor.ReplaceAll(_find, _replace); RebuildAll(); SetStatus($"Replaced {count} match(es)"); }); RibbonContent.Add(replaceAll);
        var comment = Field("Write.Review.Comment", "Comment", "Comment on selected block"); comment.Text = _comment; comment.SetValue(HavenProperties.Width, HavenLength.Px(190)); comment.Invalidated += (_, _) => OwnOriginalCallback(() => { _comment = comment.Text; }); RibbonContent.Add(comment); var addComment = Btn("Write.Review.AddComment", "Add comment"); addComment.Invoked += (_, _) => OwnOriginalCallback(() => { editor.AddComment(_comment); _comment = string.Empty; RebuildAll(); }); RibbonContent.Add(addComment);
        var sourceTitle = Field("Write.Review.SourceTitle", "Source title", "Source title"); sourceTitle.Text = _citationTitle; sourceTitle.SetValue(HavenProperties.Width, HavenLength.Px(150)); sourceTitle.Invalidated += (_, _) => OwnOriginalCallback(() => { _citationTitle = sourceTitle.Text; }); RibbonContent.Add(sourceTitle); var authors = Field("Write.Review.Authors", "Source authors", "Authors"); authors.Text = _citationAuthors; authors.SetValue(HavenProperties.Width, HavenLength.Px(120)); authors.Invalidated += (_, _) => OwnOriginalCallback(() => { _citationAuthors = authors.Text; }); RibbonContent.Add(authors); var url = Field("Write.Review.Url", "Source URL", "https://"); url.Text = _citationUrl; url.SetValue(HavenProperties.Width, HavenLength.Px(150)); url.Invalidated += (_, _) => OwnOriginalCallback(() => { _citationUrl = url.Text; }); RibbonContent.Add(url); var cite = Btn("Write.Review.AddSource", "Add source"); cite.Invoked += (_, _) => OwnOriginalCallback(() => { editor.AddCitation(_citationTitle, _citationAuthors, _citationUrl); _citationTitle = _citationAuthors = _citationUrl = string.Empty; RebuildAll(); }); RibbonContent.Add(cite); if (_pendingAiChange is { Status: NotesAiChangeStatus.Proposed } pending) { var original = Field("Write.Review.AiOriginal", "Original content", "Original"); original.Text = pending.OriginalContent; original.Multiline = true; original.SetValue(HavenProperties.Width, HavenLength.Px(230)); original.SetValue(HavenProperties.Enabled, false); RibbonContent.Add(original); var proposed = Field("Write.Review.AiProposed", "Proposed content", "Proposal"); proposed.Text = pending.ProposedContent; proposed.Multiline = true; proposed.SetValue(HavenProperties.Width, HavenLength.Px(260)); proposed.SetValue(HavenProperties.Enabled, false); RibbonContent.Add(proposed); RibbonContent.Add(Caption(string.IsNullOrWhiteSpace(pending.Explanation) ? "AI proposal ready for review. Nothing has been applied." : pending.Explanation)); var apply = Btn("Write.Review.AiApply", "Apply proposal", ButtonVariant.Primary); apply.Invoked += (_, _) => OwnOriginalCallback(() => { if (ApplyPendingAiChange()) AiApplyRequested?.Invoke(this, EventArgs.Empty); }); RibbonContent.Add(apply); var reject = Btn("Write.Review.AiReject", "Reject", ButtonVariant.Danger); reject.Invoked += (_, _) => OwnOriginalCallback(() => { if (RejectPendingAiChange()) AiRejectRequested?.Invoke(this, EventArgs.Empty); }); RibbonContent.Add(reject); } RibbonContent.Add(Caption($"Comments {editor.Document.Comments.Count} · Sources {editor.Document.Citations.Count} · Revisions {editor.Document.Revisions.Count}")); AddSuggestionReviewControls();
    }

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
        _blockInputs.Clear(); foreach (var child in DocumentHost.Children.ToList()) child.Parent?.Remove(child);
        DocumentHost.SetValue(HavenProperties.MaxWidth, HavenLength.Auto); DocumentHost.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px"));
        // Atlas launch and editor are mutually exclusive views of the same real document owner.
        Chrome.SetValue(HavenProperties.Visibility, _editor is null ? HavenVisibility.Collapsed : HavenVisibility.Visible);
        ApplySectionsPaneLayout();
        DocumentScroller.SetValue(HavenProperties.Padding, _editor is null
            ? HavenThickness.Parse("28px 32px 95px 32px")
            : HavenThickness.Parse("22px 38px 60px 38px"));
        if (_editor is null)
        {
            DocumentHost.SetValue(HavenProperties.Gap, HavenLength.Px(18));
            DocumentHost.Add(BuildAtlasLibrary());
            return;
        }
        DocumentHost.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        var documentActions = Pill("Write.Document.Actions");
        documentActions.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
        var library = Btn("Write.Pill.Library", "Library");
        library.Invoked += (_, _) => OwnOriginalCallback(() => { LibraryRequested?.Invoke(this, EventArgs.Empty); });
        var save = Btn("Write.Pill.Save", "Save", ButtonVariant.Primary);
        save.Invoked += (_, _) => OwnOriginalCallback(() => { SaveRequested?.Invoke(this, EventArgs.Empty); });
        documentActions.Add(library); documentActions.Add(save); DocumentHost.Add(documentActions);
        DocumentSurface.SetEditor(_editor); DocumentHost.Add(DrawingHost);
    }

    // Atlas launch: heading with open/import, blank creation tile, and a real recent table.
    // Only actions already supplied by WritePage are exposed; no sample templates or fake share state.
    private Container BuildAtlasLibrary()
    {
        var start = new Container { Name = "Write.Library.Start", Layout = HavenLayout.Vertical };
        start.SetValue(HavenProperties.Gap, HavenLength.Px(18));
        var heading = new Container { Name = "Write.Library.Heading", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        heading.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        var copy = new Container { Layout = HavenLayout.Vertical };
        copy.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        copy.Add(Caption("9to1 Write"));
        var title = new HavenText("Your documents");
        title.SetValue(HavenProperties.FontSize, 28d);
        title.SetValue(HavenProperties.FontWeight, 700);
        copy.Add(title);
        copy.Add(Caption("Create, open or import a file."));
        heading.Add(copy);
        var import = Btn("Write.Pill.Import", "Open / Import");
        import.SetValue(HavenProperties.Column, 1);
        import.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        import.Invoked += (_, _) => OwnOriginalCallback(() => { ImportRequested?.Invoke(this, EventArgs.Empty); });
        heading.Add(import); start.Add(heading);

        var actions = new Container { Name = "Write.Library.Actions", Layout = HavenLayout.Vertical };
        actions.SetValue(HavenProperties.Background, "SurfaceRaised");
        actions.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        actions.SetValue(HavenProperties.Padding, HavenThickness.Parse("18px"));
        actions.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        actions.SetValue(HavenProperties.MaxWidth, HavenLength.Px(290));
        actions.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
        var create = Btn("Write.Pill.New", "＋  Blank document", ButtonVariant.Primary);
        create.Accessibility.AccessibleName = "Create blank document";
        create.SetValue(HavenProperties.MinHeight, HavenLength.Px(50));
        create.Invoked += (_, _) => OwnOriginalCallback(() => { NewRequested?.Invoke(this, EventArgs.Empty); });
        actions.Add(create); actions.Add(Caption("Start from scratch")); start.Add(actions);

        var recent = new HavenText("Recent");
        recent.SetValue(HavenProperties.FontSize, 18d);
        recent.SetValue(HavenProperties.FontWeight, 700);
        recent.SetValue(HavenProperties.Margin, HavenThickness.Parse("16px 0px 0px 0px"));
        start.Add(recent);
        var table = new Container { Name = "Write.Library.Recent", Layout = HavenLayout.Vertical };
        table.SetValue(HavenProperties.Background, "SurfaceRaised");
        table.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        table.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px"));
        table.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        if (_libraryDocuments.Count == 0)
            table.Add(Caption("No local documents yet. Create a blank document or import a file."));
        foreach (var document in _libraryDocuments)
        {
            var row = new Container { Name = $"Write.Library.Row.{document.Id:N}", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto Auto" };
            row.SetValue(HavenProperties.Gap, HavenLength.Px(4));
            row.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 10px"));
            var card = Btn($"Write.Library.Card.{document.Id:N}", document.Title);
            card.Accessibility.AccessibleName = $"Open {document.Title}, version {document.Version}";
            card.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
            card.Invoked += (_, _) => OwnOriginalCallback(() => { DocumentOpenRequested?.Invoke(document.Id); });
            row.Add(card);
            var version = Caption($"v{document.Version}");
            version.SetValue(HavenProperties.Column, 1);
            version.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            row.Add(version);
            var details = Caption($"{document.WordCount} words · Updated {document.UpdatedAt.ToLocalTime():g}");
            details.SetValue(HavenProperties.Row, 1);
            details.SetValue(HavenProperties.ColumnSpan, 2);
            row.Add(details); table.Add(row);
        }
        start.Add(table);
        return start;
    }

    private HavenElement Block(NotesBlock block)
    {
        var card = new Container { Name = $"Write.Word.Block.{block.Id:N}", Layout = HavenLayout.Vertical }; card.SetValue(HavenProperties.Gap, HavenLength.Px(5)); card.SetValue(HavenProperties.Padding, HavenThickness.Parse("5px")); if (_editor?.SelectedBlockId == block.Id) { card.SetValue(HavenProperties.BorderColor, "AccentSecondary"); card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1)); card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(6))); } if (block.Paragraph.PageBreakBefore) card.Add(Caption("Page break")); var header = Bar($"Write.Word.Block.{block.Id:N}.Header", 0); var select = Btn($"Write.Word.Block.{block.Id:N}.Select", Label(block), _editor?.SelectedBlockId == block.Id ? ButtonVariant.Primary : ButtonVariant.Ghost); select.Invoked += (_, _) => OwnOriginalCallback(() => { _editor?.SelectBlock(block.Id); RebuildAll(); }); header.Add(select); if (block.Runs.Count > 1) header.Add(Caption($"{block.Runs.Count} formatted runs · ribbon targets run at caret")); card.Add(header); if (_editor?.SelectedBlockId == block.Id) card.Add(ContextPill(block)); switch (block.Kind) { case NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code: card.Add(TextBlock(block)); break; case NotesBlockKind.List: ListBlock(card, block); break; case NotesBlockKind.Table: TableBlock(card, block); break; case NotesBlockKind.Equation: EquationBlock(card, block); break; case NotesBlockKind.Image or NotesBlockKind.Audio or NotesBlockKind.Video: MediaBlock(card, block); break; case NotesBlockKind.Shape: ShapeBlock(card, block); break; case NotesBlockKind.Divider: var line = new Container(); line.SetValue(HavenProperties.Height, HavenLength.Px(1)); line.SetValue(HavenProperties.Background, "Border"); card.Add(line); break; default: card.Add(Caption($"{block.Kind} is preserved in the native document and remains available to its specialist editor.")); break; } return card;
    }

    private Input TextBlock(NotesBlock block)
    {
        var input = Field($"Write.Word.Block.{block.Id:N}.Input", block.Kind + " text", block.Kind == NotesBlockKind.Heading ? "Heading" : "Type here…"); input.Multiline = true; input.Text = block.Runs.Count > 0 ? string.Concat(block.Runs.Select(run => run.Text)) : block.PlainText; input.SetValue(HavenProperties.MinHeight, HavenLength.Px(block.Kind == NotesBlockKind.Heading ? 56 : 84)); var run = block.Runs.FirstOrDefault(); if (run is not null) { input.SetValue(HavenProperties.FontFamily, run.FontFamily); input.SetValue(HavenProperties.FontSize, run.FontSize); input.SetValue(HavenProperties.FontWeight, run.Bold ? 700 : 400); } else if (block.Kind == NotesBlockKind.Heading) { input.SetValue(HavenProperties.FontSize, 26d); input.SetValue(HavenProperties.FontWeight, 700); } if (block.Kind == NotesBlockKind.Code) input.SetValue(HavenProperties.FontFamily, "Cascadia Mono"); input.Invalidated += (_, _) => OwnOriginalCallback(() => { if (_suppress || _editor is null) return; _editor.SelectBlock(block.Id, input.CaretIndex, input.SelectionStart, input.SelectionEnd); _editor.ReplaceSelectedText(input.Text, input.CaretIndex); }); _blockInputs[block.Id] = input; return input;
    }

    private void ListBlock(Container card, NotesBlock block)
    {
        if (block.List is null) return; var type = Choice($"Write.Word.List.{block.Id:N}.Type", "List type", Enum.GetNames<NotesListKind>(), (int)block.List.Kind); type.SelectionChanged += (_, _) => OwnOriginalCallback(() => { if (_editor is null || type.SelectedItem is null || !Enum.TryParse<NotesListKind>(type.SelectedItem, out var kind)) return; _editor.SelectBlock(block.Id); _editor.SetListKind(kind); RebuildAll(); }); card.Add(type); foreach (var item in block.List.Items) { var row = Bar($"Write.Word.List.{item.Id:N}", 0); if (block.List.Kind == NotesListKind.Checklist) { var check = new Toggle { IsChecked = item.Checked }; check.Accessibility.AccessibleName = "Checklist item complete"; check.CheckedChanged += (_, _) => OwnOriginalCallback(() => { _editor?.SelectBlock(block.Id); _editor?.ToggleListItem(item.Id, check.IsChecked); }); row.Add(check); } var input = Field($"Write.Word.List.{item.Id:N}.Text", "List item", "List item"); input.Text = item.Text; input.SetValue(HavenProperties.Width, HavenLength.Px(440)); input.Invalidated += (_, _) => OwnOriginalCallback(() => { if (_suppress) return; _editor?.SelectBlock(block.Id); _editor?.UpdateListItem(item.Id, input.Text); }); row.Add(input); row.Add(NumberField($"Write.Word.List.{item.Id:N}.Level", "Nesting level", item.Level, value => { _editor?.SelectBlock(block.Id); _editor?.SetListItemLevel(item.Id, (int)value); }, 68)); card.Add(row); } var add = Btn($"Write.Word.List.{block.Id:N}.Add", "+ List item"); add.Invoked += (_, _) => OwnOriginalCallback(() => { _editor?.SelectBlock(block.Id); _editor?.AddListItem(); RebuildAll(); }); card.Add(add);
    }

    private void TableBlock(Container card, NotesBlock block)
    {
        if (block.Table is null || block.Table.Rows.Count == 0) return; var controls = Bar($"Write.Word.Table.{block.Id:N}.Controls", 0); foreach (var pair in new[] { ("+ Row", 1), ("− Row", 2), ("+ Column", 3), ("− Column", 4) }) { var button = Btn($"Write.Word.Table.{block.Id:N}.{pair.Item2}", pair.Item1); button.Invoked += (_, _) => OwnOriginalCallback(() => { if (_editor is null) return; _editor.SelectBlock(block.Id); switch (pair.Item2) { case 1: _editor.AddTableRow(); break; case 2: _editor.RemoveTableRow(); break; case 3: _editor.AddTableColumn(); break; case 4: _editor.RemoveTableColumn(); break; } RebuildAll(); }); controls.Add(button); } var merge = Btn($"Write.Word.Table.{block.Id:N}.Merge", "Merge right"); merge.Invoked += (_, _) => OwnOriginalCallback(() => { _editor?.SelectBlock(block.Id); Apply(value => value.MergeTableCellRight()); }); controls.Add(merge); var split = Btn($"Write.Word.Table.{block.Id:N}.Split", "Split cell"); split.Invoked += (_, _) => OwnOriginalCallback(() => { _editor?.SelectBlock(block.Id); Apply(value => value.SplitTableCell()); }); controls.Add(split); card.Add(controls); var columns = block.Table.Rows.Max(row => row.Cells.Sum(cell => Math.Max(1, cell.ColumnSpan))); var grid = new Container { Name = $"Write.Word.Table.{block.Id:N}", Layout = HavenLayout.Grid, Columns = string.Join(' ', Enumerable.Repeat("1fr", columns)), Rows = string.Join(' ', Enumerable.Repeat("Auto", block.Table.Rows.Count)) }; grid.SetValue(HavenProperties.Gap, HavenLength.Px(3)); for (var row = 0; row < block.Table.Rows.Count; row++) for (var column = 0; column < block.Table.Rows[row].Cells.Count; column++) { var cell = block.Table.Rows[row].Cells[column]; var input = Field($"Write.Word.Table.Cell.{cell.Id:N}", $"Table cell {row + 1}, {column + 1}", "Cell"); input.Text = cell.Text; input.Multiline = true; input.SetValue(HavenProperties.Row, row); input.SetValue(HavenProperties.Column, column); input.SetValue(HavenProperties.RowSpan, Math.Max(1, cell.RowSpan)); input.SetValue(HavenProperties.ColumnSpan, Math.Max(1, cell.ColumnSpan)); input.SetValue(HavenProperties.MinHeight, HavenLength.Px(48)); if (_editor?.SelectedTableCellId == cell.Id) { input.SetValue(HavenProperties.BorderColor, "AccentSecondary"); input.SetValue(HavenProperties.BorderWidth, HavenLength.Px(2)); } if (row == 0 && block.Table.HeaderRow) input.SetValue(HavenProperties.FontWeight, 700); input.Invalidated += (_, _) => OwnOriginalCallback(() => { if (_suppress) return; _editor?.SelectTableCell(block.Id, cell.Id); _editor?.UpdateTableCell(cell.Id, input.Text); }); grid.Add(input); } card.Add(grid);
    }

    private void ShapeBlock(Container card, NotesBlock block)
    {
        if (block.VectorShape is not { } shape) { card.Add(Caption("This shape has no editable vector geometry.")); return; }
        var info = Caption($"Native vector · {shape.Paths.Count} path(s) · {shape.Paths.Sum(path => path.Subpaths.Sum(subpath => subpath.Nodes.Count))} node(s) · {shape.ConnectorPoints.Count} connector point(s)");
        card.Add(info);
        var name = Field($"Write.Word.Shape.{block.Id:N}.Name", "Custom shape name", "Custom shape"); name.Text = shape.Name; name.SetValue(HavenProperties.Width, HavenLength.Px(220));
        name.Invalidated += (_, _) => OwnOriginalCallback(() => { if (_suppress || _editor is null || name.Text == shape.Name) return; _editor.SelectBlock(block.Id); if (_editor.UpdateSelectedCustomShape(editor => editor.SetName(name.Text))) RebuildAll(); }); card.Add(name);
        var alt = Field($"Write.Word.Shape.{block.Id:N}.Alt", "Custom shape alternative text", "Describe this shape"); alt.Text = shape.AccessibilityDescription; alt.SetValue(HavenProperties.Width, HavenLength.Px(300));
        alt.Invalidated += (_, _) => OwnOriginalCallback(() => { if (_suppress || _editor is null || alt.Text == shape.AccessibilityDescription) return; _editor.SelectBlock(block.Id); if (_editor.UpdateSelectedCustomShape(editor => editor.SetAccessibilityDescription(alt.Text))) RebuildAll(); }); card.Add(alt);
        if (shape.Paths.FirstOrDefault() is { } firstPath)
        {
            var style = Bar($"Write.Word.Shape.{block.Id:N}.Style", 0);
            var fill = Field($"Write.Word.Shape.{block.Id:N}.Fill", "Shape fill colour", "#FFE9EEF8"); fill.Text = firstPath.Fill.Color; fill.SetValue(HavenProperties.Width, HavenLength.Px(115));
            var stroke = Field($"Write.Word.Shape.{block.Id:N}.Stroke", "Shape stroke colour", "#FF384860"); stroke.Text = firstPath.Stroke.Color; stroke.SetValue(HavenProperties.Width, HavenLength.Px(115));
            void UpdateStyle() { if (_suppress || _editor is null) return; _editor.SelectBlock(block.Id); if (_editor.UpdateSelectedCustomShape(editor => editor.SetPathStyle(firstPath.Id, fill.Text, stroke.Text, firstPath.Stroke.Width))) RebuildAll(); }
            fill.Invalidated += (_, _) => OwnOriginalCallback(() => { if (fill.Text != firstPath.Fill.Color) UpdateStyle(); }); stroke.Invalidated += (_, _) => OwnOriginalCallback(() => { if (stroke.Text != firstPath.Stroke.Color) UpdateStyle(); }); style.Add(fill); style.Add(stroke); card.Add(style);
        }
        var transforms = Bar($"Write.Word.Shape.{block.Id:N}.Transform", 0);
        foreach (var pair in new[] { ("Rotate −15°", -15d, 1d), ("Rotate +15°", 15d, 1d), ("Scale 90%", 0d, .9d), ("Scale 110%", 0d, 1.1d) })
        {
            var button = Btn($"Write.Word.Shape.{block.Id:N}.Transform.{pair.Item1.Replace(" ", string.Empty, StringComparison.Ordinal)}", pair.Item1);
            button.Invoked += (_, _) => OwnOriginalCallback(() => { if (_editor is null || block.VectorShape is not { } current) return; _editor.SelectBlock(block.Id); var transform = current.Transform; _editor.UpdateSelectedCustomShape(editor => editor.SetTransform(new DocumentVectorTransform { TranslateX = transform.TranslateX, TranslateY = transform.TranslateY, ScaleX = transform.ScaleX * pair.Item3, ScaleY = transform.ScaleY * pair.Item3, RotationDegrees = transform.RotationDegrees + pair.Item2, OriginX = transform.OriginX, OriginY = transform.OriginY })); RebuildAll(); });
            transforms.Add(button);
        }
        card.Add(transforms);
    }

    private void EquationBlock(Container card, NotesBlock block) { if (block.Equation is null) return; var source = Field($"Write.Word.Equation.{block.Id:N}.Source", "Equation source", "LaTeX"); source.Text = block.Equation.Source; source.Multiline = true; source.SetValue(HavenProperties.FontFamily, "Cascadia Mono"); var alt = Field($"Write.Word.Equation.{block.Id:N}.Alt", "Equation accessible description", "Accessible description"); alt.Text = block.Equation.AccessibleAlternative; alt.Multiline = true; void Update() { if (_suppress || _editor is null) return; _editor.SelectBlock(block.Id); _editor.UpdateEquation(source.Text, alt.Text); } source.Invalidated += (_, _) => OwnOriginalCallback(() => { Update(); }); alt.Invalidated += (_, _) => OwnOriginalCallback(() => { Update(); }); card.Add(source); card.Add(alt); }
    private void MediaBlock(Container card, NotesBlock block) { if (block.Media is null) return; card.Add(Caption($"{block.Media.OriginalName} · {block.Media.MediaType} · {block.Media.Width:0}×{block.Media.Height:0}")); var alt = Field($"Write.Word.Media.{block.Id:N}.Alt", "Image alternative text", "Alternative text"); alt.Text = block.Media.AltText; var caption = Field($"Write.Word.Media.{block.Id:N}.Caption", "Image caption", "Caption"); caption.Text = block.Media.Caption; var wrapItems = new[] { "Inline", "Square", "Tight", "Behind text", "In front of text" }; var wrap = Choice($"Write.Word.Media.{block.Id:N}.Wrap", "Text wrapping", wrapItems, Math.Max(0, Array.IndexOf(wrapItems, block.Media.Wrapping))); void Update() { if (_suppress || _editor is null) return; _editor.SelectBlock(block.Id); _editor.UpdateMedia(alt.Text, caption.Text, wrap.SelectedItem ?? "Inline"); } alt.Invalidated += (_, _) => OwnOriginalCallback(() => { Update(); }); caption.Invalidated += (_, _) => OwnOriginalCallback(() => { Update(); }); wrap.SelectionChanged += (_, _) => OwnOriginalCallback(() => { Update(); }); card.Add(alt); card.Add(caption); card.Add(wrap); }

    private Container ContextPill(NotesBlock block)
    {
        var pill = Pill($"Write.Word.ContextPill.{block.Id:N}");
        var insert = Btn($"Write.Context.{block.Id:N}.Insert", "+"); insert.Accessibility.AccessibleName = "Insert after selection"; insert.Invoked += (_, _) => OwnOriginalCallback(() => { SetTab(WordWriteRibbonTab.Insert); }); pill.Add(insert);
        if (block.Kind is NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code)
        {
            foreach (var pair in new[] { ("B", WriteCharacterFormat.Bold), ("I", WriteCharacterFormat.Italic), ("U", WriteCharacterFormat.Underline) }) { var button = Btn($"Write.Context.{block.Id:N}.{pair.Item1}", pair.Item1); button.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => { editor.ToggleSelectionCharacter(pair.Item2); return true; }); }); pill.Add(button); }
            var review = Btn($"Write.Context.{block.Id:N}.Comment", "Comment"); review.Invoked += (_, _) => OwnOriginalCallback(() => { SetTab(WordWriteRibbonTab.Review); }); pill.Add(review);
        }
        else if (block.Kind == NotesBlockKind.Table)
        {
            var addRow = Btn($"Write.Context.{block.Id:N}.AddRow", "+ Row"); addRow.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => { editor.AddTableRow(); return true; }); }); pill.Add(addRow);
            var addColumn = Btn($"Write.Context.{block.Id:N}.AddColumn", "+ Column"); addColumn.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => { editor.AddTableColumn(); return true; }); }); pill.Add(addColumn);
            var merge = Btn($"Write.Context.{block.Id:N}.Merge", "Merge right"); merge.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => editor.MergeTableCellRight()); }); pill.Add(merge);
            var split = Btn($"Write.Context.{block.Id:N}.Split", "Split cell"); split.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => editor.SplitTableCell()); }); pill.Add(split);
        }
        else
        {
            var up = Btn($"Write.Context.{block.Id:N}.Up", "Move up"); up.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => editor.MoveSelected(-1)); }); pill.Add(up);
            var down = Btn($"Write.Context.{block.Id:N}.Down", "Move down"); down.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => editor.MoveSelected(1)); }); pill.Add(down);
        }
        var delete = Btn($"Write.Context.{block.Id:N}.Delete", "Delete", ButtonVariant.Danger); delete.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => editor.DeleteSelected()); }); pill.Add(delete);
        return pill;
    }

    private HavenButton Format(string name, string label, bool selected, WriteCharacterFormat format) { var button = Btn(name, label, selected ? ButtonVariant.Primary : ButtonVariant.Tertiary); button.SetValue(HavenProperties.FontWeight, 800); button.Invoked += (_, _) => OwnOriginalCallback(() => { Apply(editor => { editor.ToggleSelectionCharacter(format); return true; }); }); return button; }
    private Input NumberField(string name, string accessible, double value, Action<double> apply, double width) { var input = Field(name, accessible, value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)); input.Text = value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); input.SetValue(HavenProperties.Width, HavenLength.Px(width)); input.Invalidated += (_, _) => OwnOriginalCallback(() => { if (_suppress || !double.TryParse(input.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return; apply(parsed); }); return input; }
    private void Apply(Func<WriteDocumentEditor, bool> action) { if (_editor is null || !action(_editor)) return; RebuildAll(); }
    private void UpdateStats() { if (_editor is null) return; var stats = _editor.Statistics; StatusText.Content = $"{stats.Words} words · {stats.Characters} characters · {stats.ReadingMinutes} min read · autosave on"; ZoomStatusText.Content = $"{Math.Round(DocumentSurface.Zoom * 100)}%"; UpdatePagePosition(); UpdateSectionsFooter(); }
    private void SetDocumentZoom(double zoom) { DocumentSurface.SetZoom(zoom); UpdateStats(); }
    private static string Label(NotesBlock block) => block.Kind switch { NotesBlockKind.Heading => block.StyleId == "heading-2" ? "Heading 2" : "Heading 1", NotesBlockKind.List when block.List is not null => block.List.Kind + " list", _ => block.Kind.ToString() };
    private static Container Pill(string name) { var pill = new Container { Name = name, Layout = HavenLayout.Horizontal }; pill.SetValue(HavenProperties.Background, "SurfaceRaised"); pill.SetValue(HavenProperties.BorderColor, "Border"); pill.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1)); pill.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(999))); pill.SetValue(HavenProperties.Padding, HavenThickness.Parse("5px 8px")); pill.SetValue(HavenProperties.Gap, HavenLength.Px(4)); return pill; }
    private static Container Bar(string name, int row) { var bar = new Container { Name = name, Layout = HavenLayout.Horizontal }; bar.SetValue(HavenProperties.Row, row); bar.SetValue(HavenProperties.Gap, HavenLength.Px(6)); bar.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll); bar.SetValue(HavenProperties.Padding, HavenThickness.Parse("4px 18px")); return bar; }
    private static HavenButton Btn(string name, string label, ButtonVariant variant = ButtonVariant.Ghost) { var button = new HavenButton { Name = name, Content = label, Variant = variant }; button.Accessibility.AccessibleName = label; button.SetValue(HavenProperties.Foreground, "ButtonTextSecondary"); button.SetValue(HavenProperties.FontSize, 12d); button.SetValue(HavenProperties.FontWeight, 600); button.SetValue(HavenProperties.MinHeight, HavenLength.Px(30)); button.SetValue(HavenProperties.Padding, HavenThickness.Parse("5px 9px")); button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(6))); return button; }
    private static Input Field(string name, string accessible, string placeholder) { var input = new Input { Name = name, Placeholder = placeholder }; input.Accessibility.AccessibleName = accessible; input.SetValue(HavenProperties.Foreground, "ButtonTextSecondary"); input.SetValue(HavenProperties.MinHeight, HavenLength.Px(40)); return input; }
    private static Select Choice(string name, string accessible, IReadOnlyList<string> items, int index) { var select = new Select { Name = name, Items = items, SelectedIndex = index }; select.Accessibility.AccessibleName = accessible; select.SetValue(HavenProperties.Foreground, "ButtonTextSecondary"); select.SetValue(HavenProperties.MinWidth, HavenLength.Px(116)); return select; }
    private static HavenText Caption(string text) { var value = new HavenText(text) { Level = TextLevel.Caption }; value.SetValue(HavenProperties.Foreground, "ButtonTextSecondary"); return value; }
    internal void RequestRetirement()
    {
        if (_retiring) return;
        _retiring = true;
        DismissPopup();
        _statsDebouncer.Dispose();
        DocumentSurface.RequestOriginalRetirement();
        TitleInput.Invalidated -= OnTitleInvalidated;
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

    public void Dispose() { if (_disposed) return; RequestRetirement(); _disposed = true; PreviousRequested = null; NextRequested = null; NewRequested = null; ImportRequested = null; ExportRequested = null; SaveRequested = null; ImageRequested = null; DocumentChanged = null; }
}
