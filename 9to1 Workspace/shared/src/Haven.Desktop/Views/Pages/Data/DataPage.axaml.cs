using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.HavenUI.Backend;

namespace Haven.Desktop.Views.Pages.Data;

public sealed partial class DataPage : UserControl, IDisposable
{
    private readonly HavenEventBus _bus;
    private readonly IDataWorkbookRepository _repository;
    private readonly IDataWorkbookFormatService _formats;
    private readonly IDataWorkbookQueryService _queries;
    private readonly GenUiLiveActivityTracker _activities;
    private readonly GenUiInstanceStore _genUiInstances;
    private readonly IDataAgentProposalSource? _agentProposals;
    private readonly DataHavenScene _route;
    private readonly DispatcherTimer _autosaveTimer;
    private IReadOnlyList<DataWorkbookSummary> _workbooks = [];
    private DataQueryResult? _lastQueryResult;
    private int _workbookIndex;
    private bool _missingRequestedWorkbook;
    private int _sheetIndex;
    private int _queryIndex;
    private int _selectedRow;
    private int _selectedColumn;
    private int _drawingIndex;
    private int _rowOffset;
    private int _columnOffset;
    private int _saveRunning;
    private bool _initialized;
    private bool _busy;
    private bool _dirty;
    private bool _disposed;

    public DataPage(HavenEventBus bus, IDataWorkbookRepository repository, IDataWorkbookFormatService formats, IDataWorkbookQueryService queries, GenUiLiveActivityTracker? activities = null, GenUiInstanceStore? genUiInstances = null)
        : this(bus, repository, formats, queries, activities, genUiInstances, null) { }

    public DataPage(HavenEventBus bus, IDataWorkbookRepository repository, IDataWorkbookFormatService formats, IDataWorkbookQueryService queries,
        GenUiLiveActivityTracker? activities, GenUiInstanceStore? genUiInstances, HavenOS.Home.Core.HomeProductivityEngine? sharedInkEngine,
        IDataAgentProposalSource? agentProposals = null)
    {
        _agentProposals = agentProposals;
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _formats = formats ?? throw new ArgumentNullException(nameof(formats));
        _queries = queries ?? throw new ArgumentNullException(nameof(queries));
        _activities = activities ?? new GenUiLiveActivityTracker();
        _genUiInstances = genUiInstances ?? new GenUiInstanceStore();
        InitializeComponent();
        _route = new DataHavenScene(); InitializeSharedInkMount(sharedInkEngine); _ = VisualQueryGraph; _ = SpreadsheetChrome; InitializeSpreadsheetEditingTools(); InitializeRecoveredDataUi(); InitializeDataChrome();
        SizeChanged += OnDataSizeChanged;
        SpreadsheetChrome.FormulaRequested += OpenFormulaEditor;
        SpreadsheetChrome.SheetOptionsRequested += ToggleSheetHeader;
        _route.ApplyEdits = ApplyGridEdits;
        _route.SubmitExpression = SubmitExpression;
        AddHandler(InputElement.PointerPressedEvent, OnDataPointerPressed, RoutingStrategies.Tunnel);
        _route.ShareRequested += OnShareRequested;
        // Formula-editor keys (s5.B.d.ii): Tab completion is intercepted in the
        // tunnel phase while the editor is open (the Haven router otherwise
        // moves focus on Tab); Enter submits through the scene host's
        // InputSubmitted forwarding for the editor input only.
        _dataScene.InputSubmitted += OnSceneInputSubmitted;
        AddHandler(InputElement.KeyDownEvent, OnDataPagePreviewKeyDown, RoutingStrategies.Tunnel, handledEventsToo: false);
        _route.PreviousWorkbookRequested += OnPreviousWorkbookRequested; _route.NextWorkbookRequested += OnNextWorkbookRequested; _route.NewWorkbookRequested += OnNewWorkbookRequested; _route.SaveRequested += OnSaveRequested; _route.ImportRequested += OnImportRequested; _route.ExportRequested += OnExportRequested;
        _route.AddSheetRequested += OnAddSheetRequested; _route.DeleteSheetRequested += OnDeleteSheetRequested; _route.AddQueryRequested += OnAddQueryRequested; _route.DeleteQueryRequested += OnDeleteQueryRequested; _route.BuildSqlRequested += OnBuildSqlRequested; _route.RunQueryRequested += OnRunQueryRequested;
        _route.AddShapeRequested += OnAddShapeRequested; _route.PreviousDrawingRequested += OnPreviousDrawingRequested; _route.NextDrawingRequested += OnNextDrawingRequested; _route.RotateDrawingRequested += OnRotateDrawingRequested; _route.DeleteDrawingRequested += OnDeleteDrawingRequested;
        _route.SheetSelected += OnSheetSelected; _route.QuerySelected += OnQuerySelected; _route.CellSelected += OnCellSelected; _route.GridWindowRequested += OnGridWindowRequested; _route.SpreadsheetUndoRequested += UndoSpreadsheetEdit; _route.SpreadsheetRedoRequested += RedoSpreadsheetEdit;
        _route.WorkbookTitleChanged += OnWorkbookTitleChanged; _route.SheetNameChanged += OnSheetNameChanged; _route.CellValueChanged += OnCellValueChanged; _route.QueryNameChanged += OnQueryNameChanged; _route.SqlChanged += OnSqlChanged;
        _route.VisualSourceChanged += value => UpdateVisual(visual => visual.Source = value); _route.VisualColumnsChanged += value => UpdateVisual(visual => visual.Columns = value); _route.VisualFilterChanged += value => UpdateVisual(visual => visual.Filter = value); _route.VisualGroupChanged += value => UpdateVisual(visual => visual.GroupBy = value); _route.VisualOrderChanged += value => UpdateVisual(visual => visual.OrderBy = value); _route.VisualLimitChanged += OnVisualLimitChanged;
        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; _autosaveTimer.Tick += OnAutosaveTick;
        Loaded += OnLoaded; DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    public DataWorkbook? Workbook { get; private set; }
    public bool IsDirty => _dirty;
    internal DataHavenScene Route => _route; internal HavenSceneControl SceneHost => _dataScene; internal Haven.UI.Components.Page SceneRoot => _route.Root;

    internal event Action<Guid?, string?>? WorkbookLocationChanged;
    private (Guid? Id, string? Title)? _publishedWorkbook;

    private void PublishWorkbookLocation()
    {
        if (_disposed || !BrowseAllowsWork || WorkbookLocationChanged is null) return;
        Guid? id = Workbook is { Version: > 0 } current ? current.Id : null;
        var title = Workbook is null ? null : string.IsNullOrWhiteSpace(Workbook.Title) ? "Untitled workbook" : Workbook.Title;
        if (_publishedWorkbook == (id, title)) return;
        _publishedWorkbook = (id, title);
        WorkbookLocationChanged(id, title);
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        InitializeWorkspaceAsync(null, cancellationToken);

    internal async Task InitializeWorkspaceAsync(Guid? target, CancellationToken cancellationToken)
    {
        if (_initialized || _disposed) return; if (!BrowseAllowsWork) throw new ObjectDisposedException(nameof(DataPage)); _initialized = true; SetBusy(true);
        try
        {
            await RefreshWorkbooksAsync(cancellationToken);
            if (target is { } id)
            {
                // A stale bookmark must never open another workbook or create one.
                var match = _workbooks.ToList().FindIndex(item => item.Id == id);
                if (match >= 0) await OpenWorkbookAtAsync(match, cancellationToken, false);
                if (Workbook is null)
                {
                    _missingRequestedWorkbook = true;
                    _route.ShowMissingWorkbook(_workbooks, item => OpenLibraryItem(item));
                    PublishWorkbookLocation();
                }
            }
            else if (_workbooks.Count == 0) await CreateWorkbookAsync(cancellationToken);
            else await OpenWorkbookAtAsync(0, cancellationToken, false);
            if (BrowseAllowsWork) _autosaveTimer.Start(); _bus.Fire("Data.Opened");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { _initialized = false; throw; }
        catch (Exception ex) { _initialized = false; _route.SetStatus("Couldn’t open local Data workbooks: " + ex.Message); }
        finally { SetBusy(false); }
    }

    /// <summary>Opens a workbook owned by another app in the real Data editor.</summary>
    public async Task<bool> OpenWorkbookAsync(Guid workbookId, CancellationToken cancellationToken = default)
    {
        if (workbookId == Guid.Empty) return false;
        await InitializeAsync(cancellationToken);
        if (Workbook?.Id == workbookId) return true;
        await RefreshWorkbooksAsync(cancellationToken);
        var index = -1;
        for (var item = 0; item < _workbooks.Count; item++)
            if (_workbooks[item].Id == workbookId) { index = item; break; }
        if (index < 0)
        {
            _route.SetStatus("That app-owned workbook is not available in local Data storage.");
            return false;
        }
        if (!await SaveAsync("Autosave before opening an app-owned workbook", cancellationToken)) return false;
        await OpenWorkbookAtAsync(index, cancellationToken, saveBeforeSwitch: false);
        return Workbook?.Id == workbookId;
    }

    public async Task<bool> SaveAsync(string reason = "Manual save", CancellationToken cancellationToken = default)
    {
        if (_disposed || !BrowseAllowsWork) return false;
        if (HasPendingEntry && !CommitEntry()) return false;
        if (_sharedInkInput?.PendingSubmission is { IsCompleted: false }) { _route.SetStatus("Finish the current drawing stroke before saving or closing Data."); return false; }
        if (Workbook is null) return true; if (Interlocked.Exchange(ref _saveRunning, 1) != 0) return false;
        try
        {
            RecalculateWorkbook(); if (_formulaReport.ChangedCells > 0) _dirty = true; if (!_dirty) { _route.SetSavingState($"Saved locally · Version {Workbook.Version}"); RenderFormulaState(); return true; }
            if (string.IsNullOrWhiteSpace(Workbook.Title)) Workbook.Title = "Untitled workbook";
            _route.SetSavingState("Saving…");
            var savedWorkbook = Workbook;
            var savedGeneration = _sharedInkEditGeneration;
            var result = await _repository.SaveAsync(savedWorkbook, reason, cancellationToken); savedWorkbook.Version = result.Version;
            // A real receipt does not make a newer edit clean. Keep its draft for the next save.
            _dirty = !ReferenceEquals(Workbook, savedWorkbook) || savedGeneration != _sharedInkEditGeneration;
            await RefreshWorkbooksAsync(cancellationToken);
            if (_disposed || Workbook != savedWorkbook || !BrowseAllowsWork) return false;
            _workbookIndex = IndexOfWorkbook(savedWorkbook.Id);
            // An acknowledgement updates only the save affordance. Replacing a
            // live editor here would erase a new draft, range or scroll offset.
            var savedAt = result.SavedAt.LocalDateTime;
            _route.SetSavingState(_dirty ? "Unsaved changes" : $"Saved {savedAt:t} · Version {result.Version}");
            if (_dirty || HasPendingEntry) _route.SetStatus("Newer edits are pending.");
            else _route.SetStatus($"Saved locally at {savedAt:t}");
            _bus.Fire("Data.Saved");
            return !_dirty && !HasPendingEntry;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _route.SetSavingState("Save cancelled");
            throw;
        }
        catch (Exception ex)
        {
            _route.SetSavingState("Save failed");
            _route.SetStatus("Couldn’t save this workbook: " + ex.Message);
            return false;
        }
        finally { Interlocked.Exchange(ref _saveRunning, 0); RefreshSharedInkMount(); }
    }

    // Managed .9to1d copies use the repository's own JSON shape (Web defaults,
    // indented) so a Save As file reopens through Import unchanged.
    private static readonly System.Text.Json.JsonSerializerOptions ManagedWorkbookJsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true };

    internal async Task<bool> SaveAsManagedCopyAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (Workbook is null) { _route.SetStatus("Open a workbook before saving a copy."); return false; }
        if (_dirty && !await SaveAsync("Save before Save As", cancellationToken)) return false;
        try
        {
            var clone = System.Text.Json.JsonSerializer.Deserialize<DataWorkbook>(
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Workbook, ManagedWorkbookJsonOptions), ManagedWorkbookJsonOptions)
                ?? throw new InvalidDataException("The workbook copy could not be prepared.");
            clone.Id = Guid.NewGuid();
            clone.CreatedAt = DateTimeOffset.UtcNow;
            clone.UpdatedAt = DateTimeOffset.UtcNow;
            clone.Version = 0;
            clone.RevisionId = Guid.Empty;
            clone.Recovery = new DataRecoveryState();
            var title = Path.GetFileNameWithoutExtension(destinationPath);
            if (!string.IsNullOrWhiteSpace(title)) clone.Title = title.Trim();
            clone.Normalize();
            var directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(destinationPath, System.Text.Json.JsonSerializer.Serialize(clone, ManagedWorkbookJsonOptions), cancellationToken);
            var result = await _repository.SaveAsync(clone, "Saved as copy", cancellationToken);
            clone.Version = result.Version;
            await RefreshWorkbooksAsync(cancellationToken);
            if (Workbook is not null) _workbookIndex = IndexOfWorkbook(Workbook.Id);
            _route.SetStatus($"Saved a copy as {Path.GetFileName(destinationPath)} in the Data library and on this device.");
            _bus.Fire("Data.Workbook.SavedAs");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { _route.SetStatus("Couldn’t save the workbook copy: " + ex.Message); return false; }
    }

    internal async Task<bool> ImportFromPathAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (Workbook is not null && _dirty && !await SaveAsync("Autosave before import", cancellationToken)) return false;
        try
        {
            var isManagedCopy = string.Equals(Path.GetExtension(sourcePath), ".9to1d", StringComparison.OrdinalIgnoreCase);
            var workbook = isManagedCopy
                ? System.Text.Json.JsonSerializer.Deserialize<DataWorkbook>(await File.ReadAllTextAsync(sourcePath, cancellationToken), ManagedWorkbookJsonOptions)
                    ?? throw new InvalidDataException("The managed workbook file did not contain a Data workbook.")
                : await _formats.ImportAsync(sourcePath, cancellationToken);
            // An imported file may carry the identity of a workbook already
            // edited here. Import always creates an independent local record.
            if (workbook.SchemaVersion is <= 0 or > DataWorkbook.CurrentSchemaVersion)
                throw new InvalidDataException("This workbook format is not supported.");
            var originalTitle = string.IsNullOrWhiteSpace(workbook.Title) ? "Imported workbook" : workbook.Title.Trim();
            var existingTitles = _workbooks.Select(item => item.Title).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            var title = originalTitle;
            for (var suffix = 1; existingTitles.Contains(title); suffix++)
                title = $"{originalTitle} (import{(suffix == 1 ? "" : " " + suffix)})";
            workbook.Title = title;
            workbook.Id = Guid.NewGuid();
            workbook.Version = 0;
            workbook.RevisionId = Guid.Empty;
            workbook.Recovery = new DataRecoveryState();
            workbook.CreatedAt = workbook.UpdatedAt = DateTimeOffset.UtcNow;
            workbook.Normalize();
            _formulaReport = _formulaEngine.Recalculate(workbook); var result = await _repository.SaveAsync(workbook, isManagedCopy ? "Imported managed workbook" : "Imported XLSX", cancellationToken); workbook.Version = result.Version;
            await RefreshWorkbooksAsync(cancellationToken); Workbook = workbook; _workbookIndex = IndexOfWorkbook(workbook.Id); ResetViewState(); _dirty = false; RenderCurrent(); _route.SetSavingState($"Saved locally · Version {Workbook.Version}"); _route.SetStatus(isManagedCopy
                ? $"Opened a copy of {Path.GetFileName(sourcePath)}."
                : $"Imported {Path.GetFileName(sourcePath)} · {_formulaReport.Issues.Count} calculation issues. Excel formatting and charts aren’t imported."); _bus.Fire("Data.Workbook.Imported"); return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { _route.SetStatus("Couldn’t import this workbook: " + ex.Message); return false; }
    }

    internal async Task<bool> ExportToPathAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath); if (Workbook is null) return false;
        if (!await SaveAsync("Save before XLSX export", cancellationToken)) return false;
        try { var path = await _formats.ExportAsync(Workbook, destinationPath, cancellationToken); _route.SetStatus("Exported " + Path.GetFileName(path)); _bus.Fire("Data.Workbook.Exported"); return true; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { _route.SetStatus("Couldn’t export this workbook: " + ex.Message); return false; }
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e) { if (!BrowseAllowsWork || _disposed) return; await InitializeAsync(); if (!_disposed && BrowseAllowsWork) _autosaveTimer.Start(); }
    private async void OnDetachedFromVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e) { _autosaveTimer.Stop(); if (!_disposed && BrowseAllowsWork && !_browsePreparing && _dirty && Workbook is not null) await SaveAsync("Autosave on leaving Data"); }
    private async void OnAutosaveTick(object? sender, EventArgs e) { if (!_disposed && BrowseAllowsWork && !_browsePreparing && _dirty && !HasPendingEntry && !_busy && Workbook is not null) await SaveAsync("Autosave"); }
    private async void OnPreviousWorkbookRequested(object? sender, EventArgs e) => await RunBusyAsync(() => MoveWorkbookAsync(-1), "open the previous workbook");
    private async void OnNextWorkbookRequested(object? sender, EventArgs e) => await RunBusyAsync(() => MoveWorkbookAsync(1), "open the next workbook");
    private async void OnNewWorkbookRequested(object? sender, EventArgs e) => await RunBusyAsync(() => CreateWorkbookAsync(CancellationToken.None), "create a workbook");
    private void OnSceneInputSubmitted(Haven.UI.Components.Input input)
    {
        if (ReferenceEquals(input, _route.SheetNameInput))
        {
            _route.CommitSheetName();
            if (SpreadsheetSurface() is { } main) _dataScene.FocusElement(main);
        }
        else if (ReferenceEquals(input, SpreadsheetChrome.NameBox))
        {
            SpreadsheetChrome.NavigateFromNameBox();
            if (SpreadsheetSurface() is { } grid) _dataScene.FocusElement(grid);
        }
        else if (ReferenceEquals(input, _formulaEditorInput)) CommitFormulaEditor();
        else if (ReferenceEquals(input, _route.CellFormulaInput) && _route.CommitCellFormulaEdit()
                 && SpreadsheetSurface() is { } surface)
        {
            _dataScene.FocusElement(surface);
            surface.SelectCell(_selectedRow + 1, _selectedColumn);
        }
    }

    private void OnDataPagePreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control && Workbook is not null)
        {
            e.Handled = true;
            OnSaveRequested(this, EventArgs.Empty);
            return;
        }
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && _openMenu is null &&
            Workbook is not null && _route.WorkbookTitleInput.State.HasFlag(Haven.UI.HavenElementState.Focused))
        {
            e.Handled = true;
            var title = _route.WorkbookTitleInput;
            title.Text = string.IsNullOrWhiteSpace(title.Text) ? "Untitled workbook" : title.Text.Trim();
            if (SpreadsheetSurface() is { } target) _dataScene.FocusElement(target);
            return;
        }
        if (e.Key == Key.F2 && Workbook is not null && _cellEditSession?.IsEditing != true && CommitEntry())
        {
            e.Handled = true;
            _dataScene.FocusElement(_route.CellFormulaInput);
            var length = _route.CellFormulaInput.Text.Length;
            _route.CellFormulaInput.SetSelection(length, length);
            return;
        }
        if (e.Key == Key.Escape && _openMenu is null && _route.HasSheetNameDraft)
        {
            _route.CancelSheetName();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _openMenu is null && _cellEditSession?.IsEditing == true)
        {
            CancelFormulaEditor();
            if (SpreadsheetSurface() is { } main) _dataScene.FocusElement(main);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _route.HasCellFormulaDraft)
        {
            var address = Address(_selectedRow, _selectedColumn);
            _route.CancelCellFormulaEdit();
            RenderFormulaState();
            _route.SetStatus($"Edit cancelled. {CurrentSheet?.Name}!{address} is unchanged.");
            if (SpreadsheetSurface() is { } surface) _dataScene.FocusElement(surface);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab && e.KeyModifiers != KeyModifiers.Shift && TryCompleteFunctionWithTab())
            e.Handled = true;
    }

    private async void OnSaveRequested(object? sender, EventArgs e)
    {
        if (!_busy && !_browsePreparing && BrowseAllowsWork) await SaveAsync();
    }
    private async void OnShareRequested(object? sender, EventArgs e)
    {
        // s5.B.d.i.1 header Share: Data has no sharing service in this route, so
        // Share copies an exact workbook reference (title, sheet, active cell,
        // version) to the clipboard rather than simulating a sent share.
        if (Workbook is null || CurrentSheet is null) { _route.SetStatus("Open a workbook before sharing its reference."); return; }
        var address = Address(_selectedRow, _selectedColumn);
        var reference = $"{Workbook.Title} · {CurrentSheet.Name}!{address} · v{Workbook.Version}";
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) { _route.SetStatus($"Share reference: {reference} (clipboard unavailable on this surface)."); return; }
            await clipboard.SetTextAsync(reference);
            _route.SetStatus($"Copied cell reference for {CurrentSheet?.Name}!{address}.");
        }
        catch (Exception ex) { _route.SetStatus("Couldn’t copy the workbook reference: " + ex.Message); }
    }
    private async void OnImportRequested(object? sender, EventArgs e) => await RunBusyAsync(PickImportAsync, "import an XLSX workbook");
    private async void OnExportRequested(object? sender, EventArgs e) => await RunBusyAsync(PickExportAsync, "export this workbook");
    private void OnAddSheetRequested(object? sender, EventArgs e) => AddSheet();
    private void OnDeleteSheetRequested(object? sender, EventArgs e)
    {
        if (Workbook is not { } workbook || CurrentSheet is not { } sheet) return;
        if (workbook.Sheets.Count < 2)
        {
            _route.SetStatus("Keep at least one sheet in a workbook. Add a sheet first.");
            return;
        }
        OpenMenu(_route.DeleteSheetButton, "Delete sheet",
        [
            new("Cancel", () => { }, IconKey: "close"),
            new($"Delete {sheet.Name}", () =>
            {
                if (!ReferenceEquals(Workbook, workbook) || !ReferenceEquals(CurrentSheet, sheet)
                    || workbook.Sheets.Count < 2 || _busy || _disposed) return;
                DeleteSheet();
                _route.SetStatus($"Deleted {sheet.Name}.");
            }, Destructive: true, IconKey: "delete")
        ]);
    }
    private void OnAddQueryRequested(object? sender, EventArgs e) => AddQuery();
    private void OnDeleteQueryRequested(object? sender, EventArgs e) => DeleteQuery();
    private void OnBuildSqlRequested(object? sender, EventArgs e) { var query = CurrentQuery; if (query is null) return; query.Sql = query.Visual.BuildSql(); _lastQueryResult = null; MarkDirty(); RenderCurrent(); _route.SetStatus("Built SQL from the visual query fields."); }
    private async void OnRunQueryRequested(object? sender, EventArgs e) => await RunBusyAsync(RunCurrentQueryAsync, "run the read-only query preview");

    private DataSheet? CurrentSheet => Workbook is null || Workbook.Sheets.Count == 0 ? null : Workbook.Sheets[Math.Clamp(_sheetIndex, 0, Workbook.Sheets.Count - 1)];
    private DataQuery? CurrentQuery => Workbook is null || Workbook.Queries.Count == 0 ? null : Workbook.Queries[Math.Clamp(_queryIndex, 0, Workbook.Queries.Count - 1)];
    private void OnWorkbookTitleChanged(string value) { if (Workbook is null || Workbook.Title == value) return; Workbook.Title = value; MarkDirty(); PublishWorkbookLocation(); }
    private void OnSheetNameChanged(string value)
    {
        var sheet = CurrentSheet;
        if (Workbook is null || sheet is null) return;
        var name = value.Trim();
        if (name.Length == 0 || name == sheet.Name)
        {
            _route.CancelSheetName();
            if (name.Length == 0) _route.SetStatus("A sheet needs a name. The original name was kept.");
            return;
        }
        if (Workbook.Sheets.Any(other => other.Id != sheet.Id && other.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { _route.SetStatus("Sheet names must be unique for spreadsheet and SQL compatibility."); RenderCurrent(); return; }
        var old = sheet.Name; sheet.Name = name; RewriteSheetReferences(old, name);
        foreach (var query in Workbook.Queries.Where(query => query.Visual.Source.Equals(old, StringComparison.OrdinalIgnoreCase))) { var generated = query.Sql.Equals(query.Visual.BuildSql(), StringComparison.Ordinal); query.Visual.Source = name; if (generated) query.Sql = query.Visual.BuildSql(); }
        RecalculateWorkbook(); _lastQueryResult = null; MarkDirty(); RenderCurrent();
    }
    private void OnCellValueChanged(string value) => SubmitExpression(value);

    private bool SubmitExpression(string text) =>
        ApplyGridEdits([new(_selectedRow, _selectedColumn, text)]);

    private bool ApplyGridEdits(IReadOnlyList<DataGridEdit> edits)
    {
        if (_disposed || !BrowseAllowsWork || CurrentSheet is not { } sheet || edits.Count > 100_000) return false;
        var changes = new List<DataGridEdit>();
        foreach (var edit in edits)
        {
            var cell = sheet.GetCell(edit.Row, edit.Column);
            var prior = string.IsNullOrEmpty(cell?.Formula) ? cell?.Value : cell.Formula;
            if ((prior ?? string.Empty) == edit.Text) continue;
            if (!edit.Text.TrimStart().StartsWith('='))
            {
                var check = ValidateCellValue(sheet, edit.Row, edit.Column, edit.Text);
                if (!check.IsValid)
                {
                    _route.SetStatus($"{Address(edit.Row, edit.Column)} · {check.Message}");
                    return false;
                }
            }
            changes.Add(edit);
        }
        if (changes.Count == 0) return true;

        // Validate before touching the sheet, then record one undo entry
        // for a whole paste, cut, clear or cell replacement.
        CaptureSpreadsheetUndo();
        foreach (var edit in changes)
        {
            var formula = edit.Text.TrimStart().StartsWith('=');
            var literal = formula ? string.Empty : edit.Text;
            sheet.SetCell(edit.Row, edit.Column, literal, formula ? edit.Text.Trim() : null,
                formula ? DataCellKind.Formula : DataCell.InferKind(literal));
            if (sheet.GetCell(edit.Row, edit.Column) is not { } saved) continue;
            saved.Metadata.Remove("xlsxCachedValue");
            saved.Metadata.Remove("formulaCachedFallback");
            saved.Metadata.Remove("formulaError");
        }
        if (changes.Count == 1) RecalculateFrom(sheet, changes[0].Row, changes[0].Column);
        else RecalculateWorkbook();
        _lastQueryResult = null;
        MarkDirty();
        RenderCurrent();
        return true;
    }

    private bool HasPendingEntry => _route.HasSheetNameDraft || _route.HasCellFormulaDraft || SpreadsheetSurface()?.IsEditing == true;
    private bool CommitEntry()
    {
        if (_route.HasSheetNameDraft) _route.CommitSheetName();
        return SpreadsheetSurface()?.CommitEditing() != false && _route.CommitCellFormulaEdit();
    }

    private void OnDataPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_disposed || !BrowseAllowsWork || !HasPendingEntry) return;
        var point = e.GetPosition(_dataScene);
        if (_route.HasSheetNameDraft && _route.SheetNameInput.Bounds.Contains(new(point.X, point.Y))) return;
        if (_route.HasCellFormulaDraft && _route.CellFormulaInput.Bounds.Contains(new(point.X, point.Y))) return;
        if (!CommitEntry()) e.Handled = true;
    }

    private void OnQueryNameChanged(string value) { var query = CurrentQuery; if (query is null || query.Name == value) return; query.Name = string.IsNullOrWhiteSpace(value) ? $"Query {_queryIndex + 1}" : value.Trim(); MarkDirty(); }
    private void OnSqlChanged(string value) { var query = CurrentQuery; if (query is null || query.Sql == value) return; query.Sql = value; _lastQueryResult = null; MarkDirty(); }
    private void OnVisualLimitChanged(string value) { UpdateVisual(visual => visual.Limit = int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var limit) && limit > 0 ? limit : null); }
    private void UpdateVisual(Action<DataVisualQuery> update) { var query = CurrentQuery; if (query is null) return; update(query.Visual); _lastQueryResult = null; MarkDirty(); }

    private void OnSheetSelected(int index) { if (Workbook is null) return; _sheetIndex = Math.Clamp(index, 0, Workbook.Sheets.Count - 1); _selectedRow = _selectedColumn = _drawingIndex = _rowOffset = _columnOffset = 0; _lastQueryResult = null; RenderCurrent(); }
    private void OnQuerySelected(int index) { if (Workbook is null) return; _queryIndex = Math.Clamp(index, 0, Workbook.Queries.Count - 1); _lastQueryResult = null; RenderCurrent(); }
    private void OnCellSelected(int row, int column) { if (_route.HasCellFormulaDraft) _route.CommitCellFormulaEdit(); _selectedRow = Math.Max(0, row); _selectedColumn = Math.Max(0, column); _route.SetSelectedCell(CurrentSheet?.GetCell(_selectedRow, _selectedColumn), _selectedRow, _selectedColumn); SyncFormattingControls(); RenderFormulaState(); }
    private void OnGridWindowRequested(int rowDelta, int columnDelta) { _rowOffset = Math.Max(0, _rowOffset + rowDelta); _columnOffset = Math.Max(0, _columnOffset + columnDelta); _selectedRow = Math.Max(_rowOffset, _selectedRow); _selectedColumn = Math.Max(_columnOffset, _selectedColumn); RenderCurrent(); }

    private void AddSheet() { if (Workbook is null) return; var baseName = "Sheet " + (Workbook.Sheets.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture); var name = baseName; var suffix = 2; while (Workbook.Sheets.Any(sheet => sheet.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = baseName + " " + suffix++; Workbook.Sheets.Add(DataSheet.Create(Workbook.Sheets.Count, name)); _sheetIndex = Workbook.Sheets.Count - 1; ResetGridState(); MarkDirty(); RenderCurrent(); _bus.Fire("Data.Sheet.Added"); }
    private void DeleteSheet() { if (Workbook is null) return; var index = Math.Clamp(_sheetIndex, 0, Workbook.Sheets.Count - 1); var removedSheetId = Workbook.Sheets[index].Id; if (Workbook.Sheets.Count == 1) { Workbook.Sheets[0] = DataSheet.Create(0, "Sheet 1"); } else Workbook.Sheets.RemoveAt(index); Workbook.Tables.RemoveAll(value => value.SheetId == removedSheetId); Workbook.Validations.RemoveAll(value => value.SheetId == removedSheetId); Workbook.Charts.RemoveAll(value => value.SheetId == removedSheetId); for (var i = 0; i < Workbook.Sheets.Count; i++) Workbook.Sheets[i].Order = i; _sheetIndex = Math.Clamp(_sheetIndex, 0, Workbook.Sheets.Count - 1); ResetGridState(); RecalculateWorkbook(); _lastQueryResult = null; MarkDirty(); RenderCurrent(); _bus.Fire("Data.Sheet.Deleted"); }
    private void AddQuery() { if (Workbook is null) return; var query = DataQuery.Create($"Query {Workbook.Queries.Count + 1}"); query.Visual.Source = CurrentSheet?.Name ?? "Sheet 1"; query.Sql = query.Visual.BuildSql(); Workbook.Queries.Add(query); _queryIndex = Workbook.Queries.Count - 1; _lastQueryResult = null; MarkDirty(); RenderCurrent(); _bus.Fire("Data.Query.Added"); }
    private void DeleteQuery() { if (Workbook is null) return; if (Workbook.Queries.Count == 1) Workbook.Queries[0] = DataQuery.Create("Query 1"); else Workbook.Queries.RemoveAt(Math.Clamp(_queryIndex, 0, Workbook.Queries.Count - 1)); for (var i = 0; i < Workbook.Queries.Count; i++) Workbook.Queries[i].Order = i; _queryIndex = Math.Clamp(_queryIndex, 0, Workbook.Queries.Count - 1); _lastQueryResult = null; MarkDirty(); RenderCurrent(); _bus.Fire("Data.Query.Deleted"); }

    private Task RunCurrentQueryAsync() => RunOriginalQueryWithInspectorAsync();

    private void OpenLibraryItem(Guid id) => _ = RunBusyAsync(async () =>
    {
        if (Workbook is not null && !await SaveAsync("Save before switching workbooks")) return;
        await RefreshWorkbooksAsync(CancellationToken.None);
        var index = _workbooks.ToList().FindIndex(item => item.Id == id);
        if (index < 0) { _route.SetStatus("This workbook is no longer in the library."); return; }
        await OpenWorkbookAtAsync(index, CancellationToken.None, false);
    }, "open the workbook");

    private async Task MoveWorkbookAsync(int offset) { if (_workbooks.Count <= 1) return; if (_dirty && !await SaveAsync("Autosave before switching workbook")) return; var next = (_workbookIndex + offset + _workbooks.Count) % _workbooks.Count; await OpenWorkbookAtAsync(next, CancellationToken.None, false); }
    private async Task CreateWorkbookAsync(CancellationToken cancellationToken)
    {
        if (Workbook is not null && _dirty && !await SaveAsync("Autosave before creating workbook", cancellationToken)) return; var workbook = DataWorkbook.Create("Untitled workbook"); var result = await _repository.SaveAsync(workbook, "Workbook created", cancellationToken); workbook.Version = result.Version; await RefreshWorkbooksAsync(cancellationToken); Workbook = workbook; _workbookIndex = IndexOfWorkbook(workbook.Id); ResetViewState(); RecalculateWorkbook(); _dirty = false; RenderCurrent(); _route.SetSavingState($"Saved locally · Version {Workbook.Version}"); _route.SetStatus("Created a new local workbook."); _bus.Fire("Data.Workbook.Created");
    }
    private async Task OpenWorkbookAtAsync(int index, CancellationToken cancellationToken, bool saveBeforeSwitch)
    {
        if (_workbooks.Count == 0) return; if (saveBeforeSwitch && Workbook is not null && _dirty && !await SaveAsync("Autosave before switching workbook", cancellationToken)) return; index = Math.Clamp(index, 0, _workbooks.Count - 1); var loaded = await _repository.LoadAsync(_workbooks[index].Id, cancellationToken); if (loaded is null) { await RefreshWorkbooksAsync(cancellationToken); _route.SetStatus("That local workbook no longer exists."); return; } loaded.Normalize(); Workbook = loaded; _workbookIndex = index; ResetViewState(); RecalculateWorkbook(); _dirty = _formulaReport.ChangedCells > 0; RenderCurrent(); _route.SetSavingState(_dirty ? "Unsaved changes" : $"Saved locally · Version {Workbook.Version}"); _route.SetStatus(loaded.Recovery.RecoveredFromBackup ? loaded.Recovery.Message : _dirty ? $"Recalculated {_formulaReport.ChangedCells} cached formula value(s) · autosave pending" : "Saved locally · autosave is on"); _bus.Fire("Data.Workbook.Opened");
    }

    private async Task PickImportAsync()
    {
        var top = TopLevel.GetTopLevel(this); if (top?.StorageProvider is null) { _route.SetStatus("Import isn’t available from this platform surface."); return; }
        using var documents = await top.StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents);
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import workbook", SuggestedStartLocation = documents, AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("Workbooks") { Patterns = ["*.9to1d", "*.xlsx"] }, new FilePickerFileType("Excel workbook") { Patterns = ["*.xlsx"] }, new FilePickerFileType("Managed Data workbook") { Patterns = ["*.9to1d"] }] }); if (files.Count == 0) return; var file = files[0]; var localPath = file.TryGetLocalPath(); if (!string.IsNullOrWhiteSpace(localPath)) { await ImportFromPathAsync(localPath); return; }
        var suffix = file.Name.EndsWith(".9to1d", StringComparison.OrdinalIgnoreCase) ? ".9to1d" : ".xlsx";
        var temporary = Path.Combine(Path.GetTempPath(), $"haven-data-import-{Guid.NewGuid():N}{suffix}"); try { await using var source = await file.OpenReadAsync(); await using (var destination = File.Create(temporary)) await source.CopyToAsync(destination); await ImportFromPathAsync(temporary); } finally { TryDeleteTemporary(temporary); }
    }

    private bool ValidDestination(string path, string extension)
    {
        if (Path.IsPathFullyQualified(path) && !Directory.Exists(path)
            && Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path).Trim('.', ' '))) return true;
        _route.SetStatus($"Choose a file name ending in {extension}.");
        return false;
    }

    private async Task PickSaveAsAsync()
    {
        if (Workbook is null) return; var top = TopLevel.GetTopLevel(this); if (top?.StorageProvider is null) { _route.SetStatus("Save As isn’t available from this platform surface."); return; }
        using var documents = await top.StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents);
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save workbook as", SuggestedStartLocation = documents, SuggestedFileName = SanitizeFileName(Workbook.Title) + ".9to1d", DefaultExtension = "9to1d", FileTypeChoices = [new FilePickerFileType("Managed Data workbook") { Patterns = ["*.9to1d"] }], ShowOverwritePrompt = true }); if (file is null) return; var localPath = file.TryGetLocalPath(); if (!string.IsNullOrWhiteSpace(localPath))
        {
            if (!ValidDestination(localPath, ".9to1d")) return;
            await SaveAsManagedCopyAsync(localPath);
            return;
        }
        var temporary = Path.Combine(Path.GetTempPath(), $"haven-data-saveas-{Guid.NewGuid():N}.9to1d"); try { if (!await SaveAsManagedCopyAsync(temporary)) return; await using var source = File.OpenRead(temporary); await using var destination = await file.OpenWriteAsync(); destination.SetLength(0); await source.CopyToAsync(destination); await destination.FlushAsync(); _route.SetStatus("Saved copy to " + file.Name); } finally { TryDeleteTemporary(temporary); }
    }

    private async Task PickExportAsync()
    {
        if (Workbook is null) return; var top = TopLevel.GetTopLevel(this); if (top?.StorageProvider is null) { _route.SetStatus("Export isn’t available from this platform surface."); return; }
        using var documents = await top.StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents);
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export workbook", SuggestedStartLocation = documents, SuggestedFileName = SanitizeFileName(Workbook.Title) + ".xlsx", DefaultExtension = "xlsx", FileTypeChoices = [new FilePickerFileType("Excel workbook") { Patterns = ["*.xlsx"] }], ShowOverwritePrompt = true }); if (file is null) return; var localPath = file.TryGetLocalPath(); if (!string.IsNullOrWhiteSpace(localPath))
        {
            if (!ValidDestination(localPath, ".xlsx")) return;
            await ExportToPathAsync(localPath);
            return;
        }
        var temporary = Path.Combine(Path.GetTempPath(), $"haven-data-export-{Guid.NewGuid():N}.xlsx"); try { if (!await ExportToPathAsync(temporary)) return; await using var source = File.OpenRead(temporary); await using var destination = await file.OpenWriteAsync(); destination.SetLength(0); await source.CopyToAsync(destination); await destination.FlushAsync(); _route.SetStatus("Exported " + file.Name); } finally { TryDeleteTemporary(temporary); }
    }

    private void MarkDirty() { if (Workbook is null) return; ++_sharedInkEditGeneration; Workbook.UpdatedAt = DateTimeOffset.UtcNow; _dirty = true; _route.SetStatus("Unsaved changes · autosave is on"); _route.SetSavingState("Unsaved changes"); }
    private void RenderCurrent() { if (Workbook is null) return; Workbook.Normalize(); _sheetIndex = Math.Clamp(_sheetIndex, 0, Workbook.Sheets.Count - 1); _queryIndex = Math.Clamp(_queryIndex, 0, Workbook.Queries.Count - 1); var sheet = CurrentSheet; if (sheet is not null) _drawingIndex = Math.Clamp(_drawingIndex, 0, Math.Max(0, sheet.Drawings.Count - 1)); _route.SetWorkbook(Workbook, _workbookIndex, _workbooks.Count, _sheetIndex, _queryIndex, _selectedRow, _selectedColumn, _rowOffset, _columnOffset, _lastQueryResult); if (sheet is not null) _route.SetDrawingState(sheet, _drawingIndex); SpreadsheetChrome.RefreshWorkbook(); RenderFormulaState(); SyncSpreadsheetEditingUi(); SyncRecoveredDataUi(); SyncDataChromeUi(); RefreshSharedInkMount(); PublishWorkbookLocation(); }
    private void ResetViewState() { _sheetIndex = _queryIndex = _selectedRow = _selectedColumn = _drawingIndex = _rowOffset = _columnOffset = 0; _lastQueryResult = null; ResetSpreadsheetHistory(); }
    private void ResetGridState() { _selectedRow = _selectedColumn = _drawingIndex = _rowOffset = _columnOffset = 0; }
    private async Task RefreshWorkbooksAsync(CancellationToken cancellationToken) => _workbooks = await _repository.ListAsync(cancellationToken);
    private int IndexOfWorkbook(Guid id) { for (var index = 0; index < _workbooks.Count; index++) if (_workbooks[index].Id == id) return index; return 0; }
    private async Task RunBusyAsync(Func<Task> action, string description) { if (_busy || _disposed || _browsePreparing || !BrowseAllowsWork) return; SetBusy(true); try { await action(); } catch (Exception ex) { _route.SetStatus($"Couldn’t {description}: {ex.Message}"); } finally { SetBusy(false); } }
    private void SetBusy(bool busy) { _busy = busy; _route.SetBusy(busy); RefreshSharedInkMount(); }
    private static string SanitizeFileName(string title) { var value = string.IsNullOrWhiteSpace(title) ? "Untitled workbook" : title.Trim(); foreach (var invalid in Path.GetInvalidFileNameChars()) value = value.Replace(invalid, '_'); return value; }
    private void TryDeleteTemporary(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _route.SetStatus(_route.StatusText.Content + " Temporary-file cleanup failed: " + ex.Message); } }

    public void Dispose()
    {
        if (_disposed) return; if (_browseCanAdmit is not null) { _route.LandingNewWorkbookButton.Invoked -= OnNewWorkbookRequested; _route.LandingImportButton.Invoked -= OnImportRequested; } CloseRecordViewSynchronously(); DemandQueryResultsSettledBeforeDispose(); DemandSharedInkSettledBeforeDispose(); DisposeSharedInkMount(); _disposed = true; _autosaveTimer.Stop(); _autosaveTimer.Tick -= OnAutosaveTick; Loaded -= OnLoaded; DetachedFromVisualTree -= OnDetachedFromVisualTree;
        WorkbookLocationChanged = null;
        SizeChanged -= OnDataSizeChanged;
        SpreadsheetChrome.FormulaRequested -= OpenFormulaEditor;
        SpreadsheetChrome.SheetOptionsRequested -= ToggleSheetHeader;
        RemoveHandler(InputElement.PointerPressedEvent, OnDataPointerPressed);
        _route.ApplyEdits = null;
        _route.SubmitExpression = null;
        _route.ShareRequested -= OnShareRequested; _dataScene.InputSubmitted -= OnSceneInputSubmitted;
        RemoveHandler(InputElement.KeyDownEvent, OnDataPagePreviewKeyDown); DisposeDataChrome();
        _route.PreviousWorkbookRequested -= OnPreviousWorkbookRequested; _route.NextWorkbookRequested -= OnNextWorkbookRequested; _route.NewWorkbookRequested -= OnNewWorkbookRequested; _route.SaveRequested -= OnSaveRequested; _route.ImportRequested -= OnImportRequested; _route.ExportRequested -= OnExportRequested;
        _route.AddSheetRequested -= OnAddSheetRequested; _route.DeleteSheetRequested -= OnDeleteSheetRequested; _route.AddQueryRequested -= OnAddQueryRequested; _route.DeleteQueryRequested -= OnDeleteQueryRequested; _route.BuildSqlRequested -= OnBuildSqlRequested; _route.RunQueryRequested -= OnRunQueryRequested;
        _route.AddShapeRequested -= OnAddShapeRequested; _route.PreviousDrawingRequested -= OnPreviousDrawingRequested; _route.NextDrawingRequested -= OnNextDrawingRequested; _route.RotateDrawingRequested -= OnRotateDrawingRequested; _route.DeleteDrawingRequested -= OnDeleteDrawingRequested;
        _route.SheetSelected -= OnSheetSelected; _route.QuerySelected -= OnQuerySelected; _route.CellSelected -= OnCellSelected; _route.GridWindowRequested -= OnGridWindowRequested; _route.SpreadsheetUndoRequested -= UndoSpreadsheetEdit; _route.SpreadsheetRedoRequested -= RedoSpreadsheetEdit; _route.WorkbookTitleChanged -= OnWorkbookTitleChanged; _route.SheetNameChanged -= OnSheetNameChanged; _route.CellValueChanged -= OnCellValueChanged; _route.QueryNameChanged -= OnQueryNameChanged; _route.SqlChanged -= OnSqlChanged; _route.VisualLimitChanged -= OnVisualLimitChanged; _route.Dispose();
    }
}
