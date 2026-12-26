using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Data;

internal sealed class DataHavenScene : IDisposable
{
    private const int VisibleRows = 10;
    private const int VisibleColumns = 8;
    private bool _suppressChanges;
    private bool _selectedCellHasFormula;
    private bool _disposed;
    private string _workbookTitle = string.Empty;
    private string _sheetName = string.Empty;
    private string _cellValue = string.Empty;
    private string _cellFormula = string.Empty;
    private string _queryName = string.Empty;
    private string _querySql = string.Empty;
    private string _visualSource = string.Empty;
    private string _visualColumns = string.Empty;
    private string _visualFilter = string.Empty;
    private string _visualGroup = string.Empty;
    private string _visualOrder = string.Empty;
    private string _visualLimit = string.Empty;

    public DataHavenScene()
    {
        Root = new Page { Name = "Data.Root", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto 1fr Auto" };
        Root.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px"));
        Root.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        Root.SetValue(HavenProperties.Background, "Surface");
        Root.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);

        Header = new Container { Name = "Data.Header" };
        MenuBar = new Container { Name = "Data.Workbook.MenuBar", Layout = HavenLayout.Grid,
            Columns = "Auto 1fr Auto Auto", Rows = "Auto" };
        MenuBar.Accessibility.AccessibleName = "Workbook";
        WorkbookToolbar = new Container { Name = "Data.Workbook.Toolbar", Layout = HavenLayout.Horizontal };
        WorkbookActions = new Container { Name = "Data.Workbook.Actions", Layout = HavenLayout.Horizontal };
        DocumentOmnibar.Compose(Header, MenuBar, WorkbookToolbar, WorkbookActions);

        FileButton = NewButton("Data.Menu.File", "File");
        WorkbookTitleInput = NewInput("Data.Workbook.Title", "Workbook title", "Untitled workbook");
        WorkbookTitleInput.SetValue(HavenProperties.Width, HavenLength.Auto);
        DocumentOmnibar.ConfigureTitle(WorkbookTitleInput);
        MenuBar.Add(FileButton);
        MenuBar.Add(WorkbookTitleInput);
        PositionText = Caption("");
        PositionText.Name = "Data.Position";
        SavingStateText = Caption("");
        SavingStateText.Name = "Data.Workbook.SavingState";

        PreviousWorkbookButton = NewButton("Data.Workbook.Previous", "Previous workbook");
        NextWorkbookButton = NewButton("Data.Workbook.Next", "Next workbook");
        NewWorkbookButton = NewButton("Data.Workbook.New", "New workbook");
        ImportButton = NewButton("Data.Workbook.Import", "Import workbook");
        SaveButton = NewButton("Data.Workbook.Save", "Save");
        ExportButton = NewButton("Data.Workbook.Export", "Export");
        ShareButton = NewButton("Data.Workbook.Share", "Copy reference");
        var (indicator, dot) = DocumentOmnibar.CreateSaveIndicator("Data.Save");
        _saveDot = dot;
        DocumentOmnibar.ConfigureCommand(SaveButton, "save", "Save workbook");
        indicator.Add(SaveButton);
        indicator.Add(dot);
        WorkbookActions.Add(indicator);
        WorkbookActions.Add(ShareButton);
        WorkbookActions.Add(ExportButton);
        Root.Add(Header);

        // Editor column + right chart-panel column (s5.B.d.iii.1: the Insert
        // chart panel sits at the right while the workbook stays visible).
        // The Auto column collapses when the chart card is hidden.
        Workspace = new Container { Name = "Data.Workspace", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "1fr" };
        Workspace.SetValue(HavenProperties.Row, 1);
        Workspace.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        Workspace.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        ChartHost = new Container { Name = "Data.Chart.Host", Layout = HavenLayout.Vertical };
        ChartHost.SetValue(HavenProperties.Column, 1);
        ChartHost.SetValue(HavenProperties.Row, 0);
        ChartHost.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        Workspace.Add(ChartHost);

        Explorer = NewCard("Data.Explorer");
        // Sheet and schema details live in the optional inspector.
        Explorer.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        Explorer.SetValue(HavenProperties.MinHeight, HavenLength.Px(120));

        Editor = NewCard("Data.Editor");
        Editor.SetValue(HavenProperties.Column, 0);
        Editor.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px"));
        Editor.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        Editor.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(0)));
        Editor.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        Editor.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        BuildEditor();
        Workspace.Add(Editor);
        Root.Add(Workspace);

        StatusText = new HavenText("Opening local workbooks…") { Name = "Data.Status", Level = TextLevel.Caption };
        StatusText.SetValue(HavenProperties.Row, 2);
        StatusText.SetValue(HavenProperties.Padding, HavenThickness.Parse("5px 16px"));
        StatusText.SetValue(HavenProperties.FontSize, 12d);
        StatusText.SetValue(HavenProperties.Background, "SurfaceRaised");
        StatusText.SetValue(HavenProperties.Foreground, "TextSecondary");
        Root.Add(StatusText);

        Landing = NewCard("Data.Landing");
        Landing.SetValue(HavenProperties.Row, 1);
        Landing.SetValue(HavenProperties.Padding, HavenThickness.Parse("30px"));
        Landing.SetValue(HavenProperties.Gap, HavenLength.Px(14));
        var landingTitle = new HavenText("Start with Data") { Name = "Data.Landing.Title", Level = TextLevel.H1 };
        var landingSubtitle = new HavenText("Create a workbook or bring in an existing Excel file. Your workbook opens in the full Data editor when it is ready.") { Name = "Data.Landing.Subtitle", Level = TextLevel.Paragraph };
        landingSubtitle.SetValue(HavenProperties.Foreground, "TextSecondary");
        var landingActions = new Container { Name = "Data.Landing.Actions", Layout = HavenLayout.Horizontal };
        landingActions.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        LandingNewWorkbookButton = NewActionButton("Data.Landing.New", "New workbook", ButtonVariant.Primary);
        LandingImportButton = NewActionButton("Data.Landing.Import", "Import .xlsx", ButtonVariant.Secondary);
        landingActions.Add(LandingNewWorkbookButton);
        landingActions.Add(LandingImportButton);
        Landing.Add(landingTitle);
        Landing.Add(landingSubtitle);
        Landing.Add(landingActions);
        Root.Add(Landing);

        WorkbookTitleInput.Invalidated += OnWorkbookTitleInvalidated;
        CellValueInput.Invalidated += OnCellValueInvalidated;
        CellFormulaInput.Invalidated += OnCellFormulaInvalidated;
        QueryNameInput.Invalidated += OnQueryNameInvalidated;
        SqlInput.Invalidated += OnSqlInvalidated;
        VisualSourceInput.Invalidated += OnVisualSourceInvalidated;
        VisualColumnsInput.Invalidated += OnVisualColumnsInvalidated;
        VisualFilterInput.Invalidated += OnVisualFilterInvalidated;
        VisualGroupInput.Invalidated += OnVisualGroupInvalidated;
        VisualOrderInput.Invalidated += OnVisualOrderInvalidated;
        VisualLimitInput.Invalidated += OnVisualLimitInvalidated;
        SetLandingState(true);

        ShareButton.Invoked += (_, _) => ShareRequested?.Invoke(this, EventArgs.Empty);
        PreviousWorkbookButton.Invoked += (_, _) => PreviousWorkbookRequested?.Invoke(this, EventArgs.Empty);
        NextWorkbookButton.Invoked += (_, _) => NextWorkbookRequested?.Invoke(this, EventArgs.Empty);
        NewWorkbookButton.Invoked += (_, _) => NewWorkbookRequested?.Invoke(this, EventArgs.Empty);
        SaveButton.Invoked += (_, _) => SaveRequested?.Invoke(this, EventArgs.Empty);
        ImportButton.Invoked += (_, _) => ImportRequested?.Invoke(this, EventArgs.Empty);
        ExportButton.Invoked += (_, _) => ExportRequested?.Invoke(this, EventArgs.Empty);
        AddSheetButton.Invoked += (_, _) => AddSheetRequested?.Invoke(this, EventArgs.Empty);
        DeleteSheetButton.Invoked += (_, _) => DeleteSheetRequested?.Invoke(this, EventArgs.Empty);
        PreviousRowsButton.Invoked += (_, _) => GridWindowRequested?.Invoke(-VisibleRows, 0);
        NextRowsButton.Invoked += (_, _) => GridWindowRequested?.Invoke(VisibleRows, 0);
        PreviousColumnsButton.Invoked += (_, _) => GridWindowRequested?.Invoke(0, -VisibleColumns);
        NextColumnsButton.Invoked += (_, _) => GridWindowRequested?.Invoke(0, VisibleColumns);
        AddQueryButton.Invoked += (_, _) => AddQueryRequested?.Invoke(this, EventArgs.Empty);
        DeleteQueryButton.Invoked += (_, _) => DeleteQueryRequested?.Invoke(this, EventArgs.Empty);
        BuildSqlButton.Invoked += (_, _) => BuildSqlRequested?.Invoke(this, EventArgs.Empty);
        RunQueryButton.Invoked += (_, _) => RunQueryRequested?.Invoke(this, EventArgs.Empty);
        AddShapeButton.Invoked += (_, _) => AddShapeRequested?.Invoke(this, EventArgs.Empty);
        PreviousDrawingButton.Invoked += (_, _) => PreviousDrawingRequested?.Invoke(this, EventArgs.Empty);
        NextDrawingButton.Invoked += (_, _) => NextDrawingRequested?.Invoke(this, EventArgs.Empty);
        RotateDrawingButton.Invoked += (_, _) => RotateDrawingRequested?.Invoke(this, EventArgs.Empty);
        DeleteDrawingButton.Invoked += (_, _) => DeleteDrawingRequested?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? ShareRequested;
    public event EventHandler? PreviousWorkbookRequested; public event EventHandler? NextWorkbookRequested; public event EventHandler? NewWorkbookRequested;
    public event EventHandler? SaveRequested; public event EventHandler? ImportRequested; public event EventHandler? ExportRequested;
    public event EventHandler? AddSheetRequested; public event EventHandler? DeleteSheetRequested; public event EventHandler? AddQueryRequested; public event EventHandler? DeleteQueryRequested;
    public event EventHandler? BuildSqlRequested; public event EventHandler? RunQueryRequested;
    public event EventHandler? AddShapeRequested; public event EventHandler? PreviousDrawingRequested; public event EventHandler? NextDrawingRequested; public event EventHandler? RotateDrawingRequested; public event EventHandler? DeleteDrawingRequested;
    public event Action<int>? SheetSelected; public event Action<int>? QuerySelected; public event Action<int, int>? CellSelected; public event Action<int, int>? GridWindowRequested;
    public event Action? SpreadsheetUndoRequested; public event Action? SpreadsheetRedoRequested;
    public event Action<string>? WorkbookTitleChanged; public event Action<string>? SheetNameChanged; public event Action<string>? CellValueChanged;
    public event Action<string>? QueryNameChanged; public event Action<string>? SqlChanged; public event Action<string>? VisualSourceChanged; public event Action<string>? VisualColumnsChanged; public event Action<string>? VisualFilterChanged; public event Action<string>? VisualGroupChanged; public event Action<string>? VisualOrderChanged; public event Action<string>? VisualLimitChanged;

    internal HavenButton FileButton { get; }
    internal Container WorkbookActions { get; }
    private readonly Container _saveDot;
    public Page Root { get; } public Container Header { get; } public Container MenuBar { get; } public Container WorkbookToolbar { get; } public Container Workspace { get; } public Container ChartHost { get; } public Container Explorer { get; } public Container DrawingsCard { get; private set; } = null!; public Container QueryPanel { get; private set; } = null!; public Container Editor { get; }
    public HavenButton ShareButton { get; }
    public Container Landing { get; } public HavenButton LandingNewWorkbookButton { get; } public HavenButton LandingImportButton { get; }
    public Input WorkbookTitleInput { get; } public HavenText PositionText { get; } public HavenText StatusText { get; } public HavenText SavingStateText { get; }
    public HavenButton PreviousWorkbookButton { get; } public HavenButton NextWorkbookButton { get; } public HavenButton NewWorkbookButton { get; } public HavenButton SaveButton { get; } public HavenButton ImportButton { get; } public HavenButton ExportButton { get; }
    public Input SheetNameInput { get; private set; } = null!; public Container GridHost { get; private set; } = null!; public HavenText GridWindowText { get; private set; } = null!;
    public HavenElement SharedInkHost { get; private set; } = null!;
    public HavenText DrawingSummaryText { get; private set; } = null!; public HavenButton AddShapeButton { get; private set; } = null!; public HavenButton PreviousDrawingButton { get; private set; } = null!; public HavenButton NextDrawingButton { get; private set; } = null!; public HavenButton RotateDrawingButton { get; private set; } = null!; public HavenButton DeleteDrawingButton { get; private set; } = null!;
    public HavenButton AddSheetButton { get; private set; } = null!; public HavenButton DeleteSheetButton { get; private set; } = null!; public HavenButton PreviousRowsButton { get; private set; } = null!; public HavenButton NextRowsButton { get; private set; } = null!; public HavenButton PreviousColumnsButton { get; private set; } = null!; public HavenButton NextColumnsButton { get; private set; } = null!;
    public HavenText SelectedCellText { get; private set; } = null!; public HavenText FormulaStatusText { get; private set; } = null!; public Input CellValueInput { get; private set; } = null!; public Input CellFormulaInput { get; private set; } = null!;
    public Container QueryTabs { get; private set; } = null!; public HavenButton AddQueryButton { get; private set; } = null!; public HavenButton DeleteQueryButton { get; private set; } = null!; public Input QueryNameInput { get; private set; } = null!; public Input SqlInput { get; private set; } = null!;
    public Input VisualSourceInput { get; private set; } = null!; public Input VisualColumnsInput { get; private set; } = null!; public Input VisualFilterInput { get; private set; } = null!; public Input VisualGroupInput { get; private set; } = null!; public Input VisualOrderInput { get; private set; } = null!; public Input VisualLimitInput { get; private set; } = null!;
    public HavenButton BuildSqlButton { get; private set; } = null!; public HavenButton RunQueryButton { get; private set; } = null!; public HavenText SqlSafetyText { get; private set; } = null!; public HavenText ResultsText { get; private set; } = null!;

    public void SetWorkbook(DataWorkbook workbook, int workbookIndex, int workbookCount, int sheetIndex, int queryIndex, int selectedRow, int selectedColumn, int rowOffset, int columnOffset, DataQueryResult? result)
    {
        ArgumentNullException.ThrowIfNull(workbook); workbook.Normalize(); SetLandingState(false);
        sheetIndex = Math.Clamp(sheetIndex, 0, workbook.Sheets.Count - 1); queryIndex = Math.Clamp(queryIndex, 0, workbook.Queries.Count - 1);
        var sheet = workbook.Sheets[sheetIndex]; var query = workbook.Queries[queryIndex]; var cell = sheet.GetCell(selectedRow, selectedColumn);
        _suppressChanges = true;
        try
        {
            _workbookTitle = workbook.Title; _sheetName = sheet.Name; _cellValue = cell?.Value ?? string.Empty; _cellFormula = cell?.Formula ?? string.Empty; _selectedCellHasFormula = !string.IsNullOrWhiteSpace(_cellFormula);
            _queryName = query.Name; _querySql = query.Sql; _visualSource = query.Visual.Source; _visualColumns = query.Visual.Columns; _visualFilter = query.Visual.Filter; _visualGroup = query.Visual.GroupBy; _visualOrder = query.Visual.OrderBy; _visualLimit = query.Visual.Limit?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            WorkbookTitleInput.Text = _workbookTitle; SheetNameInput.Text = _sheetName; CellValueInput.Text = _cellValue; CellFormulaInput.Text = CurrentExpression; CellValueInput.SetValue(HavenProperties.Enabled, !_selectedCellHasFormula); QueryNameInput.Text = _queryName; SqlInput.Text = _querySql;
            VisualSourceInput.Text = _visualSource; VisualColumnsInput.Text = _visualColumns; VisualFilterInput.Text = _visualFilter; VisualGroupInput.Text = _visualGroup; VisualOrderInput.Text = _visualOrder; VisualLimitInput.Text = _visualLimit;
            PositionText.Content = $"Workbook {workbookIndex + 1} of {Math.Max(workbookCount, 1)} · {workbook.Sheets.Count} sheet{(workbook.Sheets.Count == 1 ? string.Empty : "s")} · {workbook.Queries.Count} quer{(workbook.Queries.Count == 1 ? "y" : "ies")} · v{workbook.Version}";
            SelectedCellText.Content = ColumnName(selectedColumn) + (selectedRow + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            SelectedCellText.Accessibility.AccessibleName = $"Selected cell {SelectedCellText.Content}";
            RebuildExplorer(workbook, sheetIndex); RebuildGrid(sheet, selectedRow, selectedColumn, rowOffset, columnOffset); RebuildQueryTabs(workbook, queryIndex); SetQuerySafety(query.Sql); SetQueryResult(result);
        }
        finally { _suppressChanges = false; }
    }

    internal void ShowMissingWorkbook(IReadOnlyList<DataWorkbookSummary> workbooks, Action<Guid> open)
    {
        SetLandingState(true);
        Landing.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        var title = Landing.Children.OfType<HavenText>().First();
        title.Content = "Workbook unavailable";
        var subtitle = Landing.Children.OfType<HavenText>().Skip(1).First();
        subtitle.Content = "This workbook is no longer in your local library. Choose another or import a file.";
        foreach (var item in workbooks)
        {
            var button = NewActionButton($"Data.Landing.Open.{item.Id:N}", item.Title, ButtonVariant.Navigation);
            button.IconKey = "workbook";
            button.Invoked += (_, _) => open(item.Id);
            Landing.Add(button);
        }
    }

    public void SetLandingState(bool showLanding)
    {
        Landing.SetValue(HavenProperties.Visibility, showLanding ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        var editorVisibility = showLanding ? HavenVisibility.Collapsed : HavenVisibility.Visible;
        Header.SetValue(HavenProperties.Visibility, editorVisibility);
        Workspace.SetValue(HavenProperties.Visibility, editorVisibility);
        StatusText.SetValue(HavenProperties.Visibility, editorVisibility);
    }

    public void SetSelectedCell(DataCell? cell, int row, int column)
    {
        _suppressChanges = true;
        try
        {
            _cellValue = cell?.Value ?? string.Empty;
            _cellFormula = cell?.Formula ?? string.Empty;
            _selectedCellHasFormula = !string.IsNullOrWhiteSpace(_cellFormula);
            CellValueInput.Text = _cellValue;
            CellFormulaInput.Text = CurrentExpression;
            CellValueInput.SetValue(HavenProperties.Enabled, !_selectedCellHasFormula);
            SelectedCellText.Content = ColumnName(column) + (row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            SelectedCellText.Accessibility.AccessibleName = $"Selected cell {SelectedCellText.Content}";
        }
        finally { _suppressChanges = false; }
    }

    public void SetDrawingState(DataSheet sheet, int drawingIndex)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (sheet.Drawings.Count == 0)
        {
            DrawingSummaryText.Content = "No drawing objects on this sheet. Add a custom shape to create native editable vector geometry.";
            PreviousDrawingButton.SetValue(HavenProperties.Enabled, false); NextDrawingButton.SetValue(HavenProperties.Enabled, false); RotateDrawingButton.SetValue(HavenProperties.Enabled, false); DeleteDrawingButton.SetValue(HavenProperties.Enabled, false);
            return;
        }
        drawingIndex = Math.Clamp(drawingIndex, 0, sheet.Drawings.Count - 1);
        var drawing = sheet.Drawings[drawingIndex]; var vector = drawing.VectorShape;
        var paths = vector?.Paths.Count ?? 0; var nodes = vector?.Paths.Sum(path => path.Subpaths.Sum(subpath => subpath.Nodes.Count)) ?? 0;
        DrawingSummaryText.Content = drawing.Kind == DataDrawingKind.SharedInk ? $"Drawing stroke {drawingIndex + 1} of {sheet.Drawings.Count} · {drawing.Name}{(drawing.Locked ? " · locked" : string.Empty)}" : $"Shape {drawingIndex + 1} of {sheet.Drawings.Count} · {drawing.Name} · {paths} path(s) · {nodes} node(s) · {drawing.Width:0}×{drawing.Height:0} · {drawing.Rotation:0}°{(drawing.Locked ? " · locked" : string.Empty)}";
        PreviousDrawingButton.SetValue(HavenProperties.Enabled, sheet.Drawings.Count > 1); NextDrawingButton.SetValue(HavenProperties.Enabled, sheet.Drawings.Count > 1); RotateDrawingButton.SetValue(HavenProperties.Enabled, !drawing.Locked && drawing.Kind != DataDrawingKind.SharedInk); DeleteDrawingButton.SetValue(HavenProperties.Enabled, !drawing.Locked);
    }

    public void SetFormulaState(DataFormulaRecalculationReport report, DataCell? selectedCell)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (selectedCell is null || string.IsNullOrWhiteSpace(selectedCell.Formula))
        {
            FormulaStatusText.Content = report.FormulaCells == 0 ? "No formulas in this workbook. Formula cells calculate locally as you edit." : $"Workbook calculation · {report.FormulaCells} formula cell(s) · {report.Issues.Count} issue(s).";
            FormulaStatusText.SetValue(HavenProperties.Visibility, report.Issues.Count > 0 ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            return;
        }
        FormulaStatusText.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        if (selectedCell.Metadata.TryGetValue("formulaError", out var error) && !string.IsNullOrWhiteSpace(error))
        {
            FormulaStatusText.Content = selectedCell.Metadata.TryGetValue("formulaCachedFallback", out var fallback) && fallback == "xlsx"
                ? $"Imported cached result · {selectedCell.Value} · 9to1 cannot calculate this Excel formula yet: {error}"
                : $"Formula issue · {selectedCell.Value}: {error}";
        }
        else
        {
            FormulaStatusText.Content = $"Result {selectedCell.Value}";
            FormulaStatusText.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        }
    }

    public void SetStatus(string text) => StatusText.Content = text ?? string.Empty;
    public void SetSavingState(string text)
    {
        SavingStateText.Content = text;
        SavingStateText.Accessibility.AccessibleName = text;
        ApplySaveIndicator(_showingGridDraft || HasCellFormulaDraft ? "Editing cell" : text);
    }

    private void ApplySaveIndicator(string text)
    {
        var colour = text switch
        {
            _ when text.StartsWith("Saved", StringComparison.Ordinal) => "CuiSuccessBrush",
            _ when text.StartsWith("Saving", StringComparison.Ordinal) => "CuiAccentTextForegroundBrush",
            _ when text.StartsWith("Save failed", StringComparison.Ordinal) => "Danger",
            _ => "Warning"
        };
        DocumentOmnibar.SetSaveState(SaveButton, _saveDot, "Save workbook", text, colour);
    }

    public void SetQuerySafety(string sql)
    {
        var safety = DataSqlSafety.Analyze(sql);
        SqlSafetyText.Content = $"SQL safety · {safety.Risk}: {safety.Message}";
        RunQueryButton.SetValue(HavenProperties.Enabled, safety.IsReadOnly);
    }

    public void SetQueryResult(DataQueryResult? result)
    {
        if (result is null) { ResultsText.Content = "Run a read-only SELECT to preview workbook data. Sheets are exposed as SQL tables with spreadsheet columns A, B, C… and a _row column."; return; }
        var lines = new List<string>();
        if (result.Columns.Count > 0) lines.Add(string.Join(" | ", result.Columns));
        foreach (var row in result.Rows.Take(15)) lines.Add(string.Join(" | ", row.Select(value => Truncate(value, 24))));
        if (result.Rows.Count == 0) lines.Add("(no rows)");
        if (result.Truncated) lines.Add("… result truncated to the preview limit");
        ResultsText.Content = string.Join(Environment.NewLine, lines);
    }

    public void SetBusy(bool busy)
    {
        var enabled = !busy;
        Header.SetValue(HavenProperties.Enabled, enabled);
        if (GridHost.Children.OfType<DataSpreadsheetSurface>().FirstOrDefault() is { } grid)
            grid.SetValue(HavenProperties.Enabled, enabled);
        LandingNewWorkbookButton.SetValue(HavenProperties.Enabled, enabled);
        LandingImportButton.SetValue(HavenProperties.Enabled, enabled);
        foreach (var button in new[] { PreviousWorkbookButton, NextWorkbookButton, NewWorkbookButton, SaveButton, ImportButton, ExportButton, ShareButton, AddSheetButton, DeleteSheetButton, PreviousRowsButton, NextRowsButton, PreviousColumnsButton, NextColumnsButton, AddShapeButton, PreviousDrawingButton, NextDrawingButton, RotateDrawingButton, DeleteDrawingButton, AddQueryButton, DeleteQueryButton, BuildSqlButton }) button.SetValue(HavenProperties.Enabled, enabled);
        foreach (var input in new[] { WorkbookTitleInput, SheetNameInput, CellFormulaInput, QueryNameInput, SqlInput, VisualSourceInput, VisualColumnsInput, VisualFilterInput, VisualGroupInput, VisualOrderInput, VisualLimitInput }) input.SetValue(HavenProperties.Enabled, enabled); CellValueInput.SetValue(HavenProperties.Enabled, enabled && !_selectedCellHasFormula);
        if (busy) RunQueryButton.SetValue(HavenProperties.Enabled, false); else SetQuerySafety(SqlInput.Text);
    }

    private void BuildEditor()
    {
        var sheetHeader = new Container { Name = "Data.Sheet.Header", Layout = HavenLayout.Vertical };
        sheetHeader.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        sheetHeader.Add(Caption("Sheet name"));
        SheetNameInput = NewInput("Data.Sheet.Name", "Sheet name", "Sheet 1");
        sheetHeader.Add(SheetNameInput);
        var instructions = Caption("Enter to rename · Escape to cancel");
        instructions.SetValue(HavenProperties.Foreground, "TextSecondary");
        sheetHeader.Add(instructions);
        AddSheetButton = NewButton("Data.Sheet.Add", "Add sheet");
        DeleteSheetButton = NewButton("Data.Sheet.Delete", "Delete sheet…");
        DocumentOmnibar.ConfigureCommand(AddSheetButton, "plus", "Add sheet", "Add sheet");
        DocumentOmnibar.ConfigureCommand(DeleteSheetButton, "delete", "Delete sheet", "Delete sheet…");
        sheetHeader.Add(AddSheetButton);
        sheetHeader.Add(DeleteSheetButton);
        Editor.Add(sheetHeader);

        var gridToolbar = NewToolbar("Data.Grid.Toolbar", 0);
        gridToolbar.SetValue(HavenProperties.Padding, HavenThickness.Parse("6px 22px"));
        gridToolbar.SetValue(HavenProperties.MinHeight, HavenLength.Px(36));
        gridToolbar.SetValue(HavenProperties.Background, "SurfaceRaised");
        gridToolbar.SetValue(HavenProperties.BorderColor, "Border");
        gridToolbar.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        gridToolbar.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        GridWindowText = Caption("Grid window"); PreviousRowsButton = NewButton("Data.Grid.Rows.Previous", "Rows ↑"); NextRowsButton = NewButton("Data.Grid.Rows.Next", "Rows ↓"); PreviousColumnsButton = NewButton("Data.Grid.Columns.Previous", "Columns ←"); NextColumnsButton = NewButton("Data.Grid.Columns.Next", "Columns →");
        gridToolbar.Add(GridWindowText); gridToolbar.Add(PreviousRowsButton); gridToolbar.Add(NextRowsButton); gridToolbar.Add(PreviousColumnsButton); gridToolbar.Add(NextColumnsButton); Editor.Add(gridToolbar);

        GridHost = new Container { Name = "Data.Grid", Layout = HavenLayout.Grid }; GridHost.SetValue(HavenProperties.Gap, HavenLength.Px(4)); GridHost.SetValue(HavenProperties.MinHeight, HavenLength.Px(390)); GridHost.SetValue(HavenProperties.Overflow, HavenOverflow.Clip); Editor.Add(GridHost);
        Explorer.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        Editor.Add(Explorer);

        var drawings = NewCard("Data.Drawings"); DrawingsCard = drawings; drawings.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed); DrawingSummaryText = Caption("No drawing objects on this sheet."); DrawingSummaryText.Name = "Data.Drawings.Summary"; drawings.Add(DrawingSummaryText);
        var drawingActions = NewToolbar("Data.Drawings.Actions", 0); AddShapeButton = NewButton("Data.Drawings.AddShape", "Add custom shape"); PreviousDrawingButton = NewButton("Data.Drawings.Previous", "Previous shape"); NextDrawingButton = NewButton("Data.Drawings.Next", "Next shape"); RotateDrawingButton = NewButton("Data.Drawings.Rotate", "Rotate +15°"); DeleteDrawingButton = NewActionButton("Data.Drawings.Delete", "Delete shape", ButtonVariant.Danger); foreach (var button in new[] { AddShapeButton, PreviousDrawingButton, NextDrawingButton, RotateDrawingButton, DeleteDrawingButton }) drawingActions.Add(button); drawings.Add(drawingActions);
        // The typed native slot mounts the canonical DataSharedInk.cui pane; app UI is authored there.
        // NativeHost (not Container): HavenSceneControl only realizes registered
        // native controls for NativeHost/Video/Web elements.
        SharedInkHost = new Haven.UI.Components.NativeHost { Name = "Data.SharedInk.Host" }; SharedInkHost.SetValue(HavenProperties.Width, HavenLength.Percent(100)); SharedInkHost.SetValue(HavenProperties.Height, HavenLength.Px(640)); SharedInkHost.SetValue(HavenProperties.Clip, true); drawings.Add(SharedInkHost); Editor.Add(drawings);

        var cellEditor = NewCard("Data.Cell.Editor"); SelectedCellText = new HavenText { Name = "Data.Cell.Selected", Level = TextLevel.Caption }; cellEditor.Add(SelectedCellText);
        cellEditor.Add(Caption("Cell value")); CellValueInput = NewInput("Data.Cell.Value", "Selected cell value", "Value"); cellEditor.Add(CellValueInput);
        cellEditor.Add(Caption("Formula")); CellFormulaInput = NewInput("Data.Cell.Formula", "Selected cell formula", ""); CellFormulaInput.SetValue(HavenProperties.FontFamily, "Code"); cellEditor.Add(CellFormulaInput);
        FormulaStatusText = Caption("No formulas in this workbook. Formula cells calculate locally as you edit."); FormulaStatusText.Name = "Data.Cell.FormulaStatus"; FormulaStatusText.Accessibility.Description = "Live calculation status for the selected spreadsheet formula."; FormulaStatusText.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed); cellEditor.Add(FormulaStatusText); Editor.Add(cellEditor);

        var queryPanel = new Container { Name = "Data.Query.Panel", Layout = HavenLayout.Vertical };
        queryPanel.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        queryPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        QueryPanel = queryPanel;
        QueryTabs = NewToolbar("Data.Query.Tabs", 0); AddQueryButton = NewButton("Data.Query.Add", "Add query"); DeleteQueryButton = NewButton("Data.Query.Delete", "Delete query"); QueryTabs.Add(AddQueryButton); QueryTabs.Add(DeleteQueryButton); queryPanel.Add(QueryTabs);
        QueryNameInput = NewInput("Data.Query.Name", "Query name", "Query 1"); queryPanel.Add(QueryNameInput);

        var visual = NewCard("Data.Query.VisualBuilder"); visual.Add(Caption("Build SELECT visually"));
        VisualSourceInput = NewInput("Data.Query.Visual.Source", "Source table or sheet", "Sheet 1"); VisualColumnsInput = NewInput("Data.Query.Visual.Columns", "Columns", "*"); VisualFilterInput = NewInput("Data.Query.Visual.Filter", "WHERE expression", "A = 'example'"); VisualGroupInput = NewInput("Data.Query.Visual.Group", "GROUP BY expression", "A"); VisualOrderInput = NewInput("Data.Query.Visual.Order", "ORDER BY expression", "_row DESC"); VisualLimitInput = NewInput("Data.Query.Visual.Limit", "Row limit", "100");
        foreach (var input in new[] { VisualSourceInput, VisualColumnsInput, VisualFilterInput, VisualGroupInput, VisualOrderInput, VisualLimitInput }) visual.Add(input);
        BuildSqlButton = NewButton("Data.Query.BuildSql", "Build SQL"); visual.Add(BuildSqlButton); queryPanel.Add(visual);

        queryPanel.Add(Caption("SQL editor")); SqlInput = NewInput("Data.Query.Sql", "SQL query", "SELECT * FROM \"Sheet 1\";"); SqlInput.Multiline = true; SqlInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(150)); SqlInput.SetValue(HavenProperties.FontFamily, "Code"); queryPanel.Add(SqlInput);
        SqlSafetyText = new HavenText { Name = "Data.Query.Safety", Level = TextLevel.Caption }; SqlSafetyText.SetValue(HavenProperties.Foreground, "TextSecondary"); queryPanel.Add(SqlSafetyText);
        RunQueryButton = NewActionButton("Data.Query.Run", "Run read-only preview", ButtonVariant.Primary); queryPanel.Add(RunQueryButton);
        queryPanel.Add(Caption("Results")); ResultsText = new HavenText { Name = "Data.Query.Results", Level = TextLevel.Paragraph }; ResultsText.SetValue(HavenProperties.FontFamily, "Code"); ResultsText.SetValue(HavenProperties.MinHeight, HavenLength.Px(120)); queryPanel.Add(ResultsText);
        Editor.Add(queryPanel);
    }

    private void RebuildExplorer(DataWorkbook workbook, int selectedSheet)
    {
        Explorer.Children.ToList().ForEach(child => child.Parent?.Remove(child)); Explorer.Add(Caption("TABLES / SHEETS"));
        for (var index = 0; index < workbook.Sheets.Count; index++)
        {
            var captured = index; var sheet = workbook.Sheets[index]; var button = NewActionButton($"Data.Explorer.Sheet.{sheet.Id:N}", $"{sheet.Name} · {sheet.Cells.Count} cells", index == selectedSheet ? ButtonVariant.Primary : ButtonVariant.Tertiary); button.Invoked += (_, _) => SheetSelected?.Invoke(captured); Explorer.Add(button);
        }
        Explorer.Add(Caption("FIELDS"));
        var maxColumn = Math.Min(15, workbook.Sheets[selectedSheet].Cells.Count == 0 ? 7 : workbook.Sheets[selectedSheet].Cells.Max(cell => cell.Column));
        Explorer.Add(new HavenText(string.Join("  ·  ", Enumerable.Range(0, maxColumn + 1).Select(ColumnName))) { Name = "Data.Explorer.Fields", Level = TextLevel.Caption });
        if (workbook.Schema.Tables.Count > 0)
        {
            Explorer.Add(Caption("IMPORTED SCHEMA"));
            foreach (var table in workbook.Schema.Tables.Take(20)) Explorer.Add(new HavenText($"{table.Name} · {table.Columns.Count} fields") { Level = TextLevel.Caption });
        }
    }

    private void RebuildGrid(DataSheet sheet, int selectedRow, int selectedColumn, int rowOffset, int columnOffset)
    {
        GridHost.Columns = "1fr";
        GridHost.Rows = "1fr";
        GridHost.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        var spreadsheet = GridHost.Children.OfType<DataSpreadsheetSurface>().FirstOrDefault();
        if (spreadsheet is null)
        {
            spreadsheet = new DataSpreadsheetSurface();
            spreadsheet.SelectionChanged += (row, column) => CellSelected?.Invoke(row, column);
            spreadsheet.ApplyEdits = edits => ApplyEdits?.Invoke(edits) == true;
            spreadsheet.DraftChanged += text =>
            {
                _showingGridDraft = text is not null;
                CellFormulaInput.Text = text ?? CurrentExpression;
                ApplySaveIndicator(text is not null ? "Editing cell" : SavingStateText.Content ?? "");
            };
            spreadsheet.UndoRequested += () => SpreadsheetUndoRequested?.Invoke();
            spreadsheet.RedoRequested += () => SpreadsheetRedoRequested?.Invoke();
            spreadsheet.ViewportChanged += () => GridWindowText.Content = spreadsheet.ViewportSummary;
            GridHost.Add(spreadsheet);
            foreach (var pager in new[] { PreviousRowsButton, NextRowsButton, PreviousColumnsButton, NextColumnsButton })
                pager.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            if (GridWindowText.Parent is Container toolbar)
            {
                var zoomOut = NewButton("Data.Grid.Zoom.Out", "Zoom out");
                var zoomReset = NewButton("Data.Grid.Zoom.Reset", "100%");
                var zoomIn = NewButton("Data.Grid.Zoom.In", "Zoom in");
                DocumentOmnibar.ConfigureCommand(zoomOut, "minus", "Zoom out");
                DocumentOmnibar.ConfigureCommand(zoomIn, "plus", "Zoom in");
                zoomOut.Invoked += (_, _) => spreadsheet.SetZoom(spreadsheet.Zoom - .1);
                zoomReset.Invoked += (_, _) => spreadsheet.SetZoom(1);
                zoomIn.Invoked += (_, _) => spreadsheet.SetZoom(spreadsheet.Zoom + .1);
                spreadsheet.ViewportChanged += () => zoomReset.Content = $"{spreadsheet.Zoom:P0}";
                toolbar.Add(zoomOut);
                toolbar.Add(zoomReset);
                toolbar.Add(zoomIn);
            }
        }
        spreadsheet.SetSheet(sheet, selectedRow, selectedColumn);
        GridWindowText.Content = spreadsheet.ViewportSummary;
    }

    internal Func<IReadOnlyList<DataGridEdit>, bool>? ApplyEdits { get; set; }

    private void RebuildQueryTabs(DataWorkbook workbook, int selectedQuery)
    {
        QueryTabs.Children.ToList().ForEach(child => child.Parent?.Remove(child));
        for (var index = 0; index < workbook.Queries.Count; index++) { var captured = index; var query = workbook.Queries[index]; var button = NewActionButton($"Data.Query.Tab.{query.Id:N}", query.Name, index == selectedQuery ? ButtonVariant.Primary : ButtonVariant.Tertiary); button.Invoked += (_, _) => QuerySelected?.Invoke(captured); QueryTabs.Add(button); }
        QueryTabs.Add(AddQueryButton); QueryTabs.Add(DeleteQueryButton);
    }

    private void OnWorkbookTitleInvalidated(object? sender, EventArgs e) { if (_suppressChanges || WorkbookTitleInput.Text == _workbookTitle) return; _workbookTitle = WorkbookTitleInput.Text; WorkbookTitleChanged?.Invoke(_workbookTitle); }
    public bool HasSheetNameDraft => !_suppressChanges && SheetNameInput.Text != _sheetName;

    public void CommitSheetName()
    {
        if (HasSheetNameDraft) SheetNameChanged?.Invoke(SheetNameInput.Text);
    }

    public void CancelSheetName() => SheetNameInput.Text = _sheetName;

    private void OnCellValueInvalidated(object? sender, EventArgs e) { if (_suppressChanges || CellValueInput.Text == _cellValue) return; _cellValue = CellValueInput.Text; CellValueChanged?.Invoke(_cellValue); }
    private string CurrentExpression => _selectedCellHasFormula ? _cellFormula : _cellValue;

    private bool _showingGridDraft;
    public bool HasCellFormulaDraft => !_suppressChanges && !_showingGridDraft && CellFormulaInput.Text != CurrentExpression;

    private void OnCellFormulaInvalidated(object? sender, EventArgs e)
    {
        if (_suppressChanges || _showingGridDraft) return;
        CellFormulaInput.Accessibility.Description = "Enter applies the edit. Escape cancels.";
        ApplySaveIndicator(HasCellFormulaDraft ? "Editing cell" : SavingStateText.Content ?? "");
    }

    internal Func<string, bool>? SubmitExpression { get; set; }

    public bool CommitCellFormulaEdit()
    {
        if (!HasCellFormulaDraft) return true;
        return SubmitExpression?.Invoke(CellFormulaInput.Text) == true;
    }

    public void CancelCellFormulaEdit()
    {
        if (CellFormulaInput is null) return;
        _suppressChanges = true;
        try
        {
            CellFormulaInput.Text = CurrentExpression;
            ApplySaveIndicator(SavingStateText.Content ?? "");
        }
        finally { _suppressChanges = false; }
    }
    private void OnQueryNameInvalidated(object? sender, EventArgs e) { if (_suppressChanges || QueryNameInput.Text == _queryName) return; _queryName = QueryNameInput.Text; QueryNameChanged?.Invoke(_queryName); }
    private void OnSqlInvalidated(object? sender, EventArgs e) { if (_suppressChanges || SqlInput.Text == _querySql) return; _querySql = SqlInput.Text; SetQuerySafety(_querySql); SqlChanged?.Invoke(_querySql); }
    private void OnVisualSourceInvalidated(object? sender, EventArgs e) { Emit(VisualSourceInput, ref _visualSource, VisualSourceChanged); }
    private void OnVisualColumnsInvalidated(object? sender, EventArgs e) { Emit(VisualColumnsInput, ref _visualColumns, VisualColumnsChanged); }
    private void OnVisualFilterInvalidated(object? sender, EventArgs e) { Emit(VisualFilterInput, ref _visualFilter, VisualFilterChanged); }
    private void OnVisualGroupInvalidated(object? sender, EventArgs e) { Emit(VisualGroupInput, ref _visualGroup, VisualGroupChanged); }
    private void OnVisualOrderInvalidated(object? sender, EventArgs e) { Emit(VisualOrderInput, ref _visualOrder, VisualOrderChanged); }
    private void OnVisualLimitInvalidated(object? sender, EventArgs e) { Emit(VisualLimitInput, ref _visualLimit, VisualLimitChanged); }
    private void Emit(Input input, ref string cache, Action<string>? callback) { if (_suppressChanges || input.Text == cache) return; cache = input.Text; callback?.Invoke(cache); }

    private static Container NewCard(string name) { var card = new Container { Name = name, Layout = HavenLayout.Vertical }; card.SetValue(HavenProperties.Background, "SurfaceRaised"); card.SetValue(HavenProperties.BorderColor, "Border"); card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1)); card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(8))); card.SetValue(HavenProperties.Padding, HavenThickness.Parse("14px")); card.SetValue(HavenProperties.Gap, HavenLength.Px(8)); return card; }
    // Wrap (not horizontal scroll) so excess toolbar groups wrap to a second
    // visible line instead of being clipped off the right edge (s5.B.d.i.1
    // responsive requirement; handbook principle 20).
    private static Container NewToolbar(string name, int row) { var toolbar = new Container { Name = name, Layout = HavenLayout.Wrap }; toolbar.SetValue(HavenProperties.Row, row); toolbar.SetValue(HavenProperties.Gap, HavenLength.Px(5)); toolbar.SetValue(HavenProperties.Overflow, HavenOverflow.Clip); return toolbar; }
    private static HavenButton NewActionButton(string name, string label, ButtonVariant variant)
    {
        var button = new HavenButton { Name = name, Content = string.IsNullOrEmpty(label) ? " " : label, Variant = variant };
        button.Accessibility.AccessibleName = string.IsNullOrEmpty(label) ? name : label;
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(8)));
        button.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 12px"));
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(30));
        button.SetValue(HavenProperties.FontSize, 12d);
        button.SetValue(HavenProperties.FontWeight, 650);
        return button;
    }

    private static HavenButton NewButton(string name, string label)
    {
        var button = new HavenButton { Name = name, Content = string.IsNullOrEmpty(label) ? " " : label, Variant = ButtonVariant.Ghost };
        button.Accessibility.AccessibleName = string.IsNullOrEmpty(label) ? name : label;
        return StyleToolbarButton(button);
    }

    internal static HavenButton StyleToolbarButton(HavenButton button)
    {
        button.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        button.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 8px"));
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(30));
        button.SetValue(HavenProperties.FontSize, 12d);
        button.SetValue(HavenProperties.FontWeight, 600);
        return button;
    }
    private static Input NewInput(string name, string accessibleName, string placeholder) { var input = new Input { Name = name, Placeholder = placeholder }; input.Accessibility.AccessibleName = accessibleName; input.SetValue(HavenProperties.Width, HavenLength.Percent(100)); return input; }
    private static HavenText Caption(string text) { var label = new HavenText(text) { Level = TextLevel.Caption }; label.SetValue(HavenProperties.Foreground, "TextSecondary"); return label; }
    private static string Truncate(string? value, int length) { var text = value ?? string.Empty; return text.Length <= length ? text : text[..Math.Max(1, length - 1)] + "…"; }
    private static string ColumnName(int column) { var value = column + 1; var result = string.Empty; while (value > 0) { value--; result = (char)('A' + value % 26) + result; value /= 26; } return result; }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        WorkbookTitleInput.Invalidated -= OnWorkbookTitleInvalidated; CellValueInput.Invalidated -= OnCellValueInvalidated; CellFormulaInput.Invalidated -= OnCellFormulaInvalidated; QueryNameInput.Invalidated -= OnQueryNameInvalidated; SqlInput.Invalidated -= OnSqlInvalidated;
        VisualSourceInput.Invalidated -= OnVisualSourceInvalidated; VisualColumnsInput.Invalidated -= OnVisualColumnsInvalidated; VisualFilterInput.Invalidated -= OnVisualFilterInvalidated; VisualGroupInput.Invalidated -= OnVisualGroupInvalidated; VisualOrderInput.Invalidated -= OnVisualOrderInvalidated; VisualLimitInput.Invalidated -= OnVisualLimitInvalidated;
    }
}
