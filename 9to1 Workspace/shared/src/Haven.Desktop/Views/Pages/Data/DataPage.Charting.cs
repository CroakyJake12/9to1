using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Data;

public sealed partial class DataPage
{
    private Container? _chartCard;
    private Container? _chartHost;
    private Input? _chartTitleInput;
    private Input? _chartRangeInput;
    private Input? _chartXAxisInput;
    private Input? _chartYAxisInput;
    private Input? _chartCategoryInput, _chartSeriesInput;
    private HavenButton? _chartTypeButton;
    private HavenButton? _chartLegendButton;
    private HavenButton? _chartHeadersButton, _chartInsertButton;
    private Container? _chartSavedActions, _chartDraftActions;
    private HavenText? _chartContext, _chartReviewStatus;
    private DataChartSurface? _chartSurface;
    private int _chartIndex;
    private HavenButton? _chartTrigger;
    private bool _syncingChartUi;
    // An insertion preview has no workbook membership, dirty state or undo entry.
    private DataChartDefinition? _chartDraft, _chartInputsFor;
    private DataWorkbook? _chartDraftWorkbook;
    private DataSheet? _chartDraftSheet;
    private string? _chartInputError;
    private bool _chartSaveBlocked;

    private void InitializeCharting()
    {
        var toolbar = _route.Root.DescendantsAndSelf().OfType<Container>().FirstOrDefault(element => element.Name == "Data.Grid.Toolbar");
        if (toolbar is not null && !toolbar.Children.Any(child => child.Name == "Data.Chart.Create"))
        {
            _chartTrigger = RecoveredButton("Data.Chart.Create", "Charts", OpenChartMenu);
            toolbar.Add(_chartTrigger);
        }
        if (_chartCard is not null) return;

        _chartCard = RecoveredCard("Data.Chart.Editor");
        _chartCard.SetValue(HavenProperties.Padding, HavenThickness.Parse("14px 20px"));
        _chartCard.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        _chartContext = new HavenText("") { Name = "Data.Chart.Context", Level = TextLevel.Caption };
        _chartContext.SetValue(HavenProperties.Foreground, "TextSecondary");
        _chartCard.Add(_chartContext);
        _chartSavedActions = RecoveredToolbar("Data.Chart.SavedActions");
        _chartSavedActions.Add(RecoveredButton("Data.Chart.Previous", "Previous", () => MoveChart(-1)));
        _chartSavedActions.Add(RecoveredButton("Data.Chart.Next", "Next", () => MoveChart(1)));
        _chartSavedActions.Add(RecoveredButton("Data.Chart.Delete", "Delete chart", DeleteCurrentChart)); _chartCard.Add(_chartSavedActions);
        var nav = RecoveredToolbar("Data.Chart.Actions");
        _chartTypeButton = RecoveredButton("Data.Chart.Type", "Column", CycleChartType); nav.Add(_chartTypeButton);
        _chartHeadersButton = RecoveredButton("Data.Chart.Headers", "First row as headers: on", ToggleChartHeaders); nav.Add(_chartHeadersButton);
        _chartLegendButton = RecoveredButton("Data.Chart.Legend", "Legend on", ToggleChartLegend); nav.Add(_chartLegendButton);
        _chartCard.Add(nav);

        _chartTitleInput = RecoveredInput("Data.Chart.Title", "Chart title", "Chart");
        _chartRangeInput = RecoveredInput("Data.Chart.Range", "Source range", "A1:B10");
        _chartCategoryInput = RecoveredInput("Data.Chart.Category", "Category column", "A");
        _chartSeriesInput = RecoveredInput("Data.Chart.Series", "Series columns", "B, C");
        _chartXAxisInput = RecoveredInput("Data.Chart.XAxis", "X axis title", "");
        _chartYAxisInput = RecoveredInput("Data.Chart.YAxis", "Y axis title", "");
        var fields = new Container { Name = "Data.Chart.Fields", Layout = HavenLayout.Vertical };
        fields.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        foreach (var input in new[] { _chartTitleInput, _chartRangeInput, _chartCategoryInput, _chartSeriesInput, _chartXAxisInput, _chartYAxisInput })
        {
            var field = new Container { Name = input.Name + ".Field", Layout = HavenLayout.Grid, Columns = "127px 1fr", Rows = "Auto" };
            field.SetValue(HavenProperties.Gap, HavenLength.Px(10));
            var label = new HavenText(input.Accessibility.AccessibleName ?? string.Empty) { Name = input.Name + ".Label", Level = TextLevel.Caption };
            label.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center); label.SetValue(HavenProperties.Column, 0);
            input.SetValue(HavenProperties.Column, 1); input.TextChanged += (_, _) => UpdateChartFromInputs();
            field.Add(label); field.Add(input); fields.Add(field);
        }
        _chartCard.Add(fields);
        // Draft actions sit above the preview: at 900px window heights the
        // preview (and the pane's own wheel-scroll) could push Cancel/Close/
        // Insert below the fold, making chart insertion pointer-unreachable.
        // The preview is live feedback and tolerates being last/lowest.
        _chartDraftActions = RecoveredToolbar("Data.Chart.DraftActions");
        _chartDraftActions.Add(RecoveredButton("Data.Chart.Cancel", "Cancel", CancelChartDraft));
        _chartInsertButton = RecoveredButton("Data.Chart.Insert", "Insert chart", InsertChartDraft);
        DocumentOmnibar.ConfigureCommand(_chartInsertButton, "chart", "Insert chart", "Insert chart", ButtonVariant.Primary);
        _chartDraftActions.Add(_chartInsertButton);
        _chartCard.Add(_chartDraftActions);
        _chartReviewStatus = new HavenText("") { Name = "Data.Chart.ReviewStatus", Level = TextLevel.Caption };
        _chartReviewStatus.SetValue(HavenProperties.Foreground, "TextSecondary");
        _chartCard.Add(_chartReviewStatus);
        // Bounded preview height (see actions note above); the chart
        // letterboxes into these bounds.
        _chartHost = new Container { Name = "Data.Chart.SurfaceHost", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "1fr" };
        _chartHost.SetValue(HavenProperties.Height, HavenLength.Px(200));
        _chartCard.Add(_chartHost);
        // s5.B.d.iii.1: the Insert chart panel is a right-side panel beside the
        // workbook (which stays visible), not a card in the editor scroll flow.
        _chartCard.SetValue(HavenProperties.Width, HavenLength.Px(380));
        _chartCard.SetValue(HavenProperties.MaxWidth, HavenLength.Px(380));
        if (_chartCard.Parent is null) _route.ChartHost.Add(_chartCard);
        SyncChartUi();
    }

    private void OpenChartMenu()
    {
        if (_disposed || _busy || !BrowseAllowsWork || Workbook is null ||
            CurrentSheet is null || _chartTrigger is null) return;
        var saved = CurrentSheetCharts();
        if (saved.Count == 0 || IsCurrentChartDraft()) { CreateChartFromSelection(); return; }
        var items = new List<PopupMenuItem> { new("Chart from selection", CreateChartFromSelection, IconKey: "plus") };
        foreach (var chart in saved)
        {
            var label = string.IsNullOrWhiteSpace(chart.Title) ? "Chart" : chart.Title;
            items.Add(new($"{label} · {chart.SourceRange}", () =>
            {
                if (_disposed || _busy || !BrowseAllowsWork || IsCurrentChartDraft()) return;
                var current = CurrentSheetCharts();
                var index = current.ToList().FindIndex(candidate => ReferenceEquals(candidate, chart));
                if (index < 0) { _route.SetStatus("The sheet changed. Reopen Charts to choose a chart."); return; }
                _chartIndex = index;
                OpenSavedCharts();
            }, IconKey: "chart"));
        }
        OpenMenu(_chartTrigger, "Charts", items);
    }

    private void CreateChartFromSelection()
    {
        if (_disposed || _busy || Workbook is null || CurrentSheet is null || SpreadsheetSurface() is not { } surface) return;
        if (_chartDraft is not null && IsCurrentChartDraft())
        { OpenSavedCharts(); return; }
        var selected = surface.Selection; if (!ValidateCommandRange(selected, "preview a chart")) return;
        var range = new DataCellRange { StartRow = selected.StartRow, StartColumn = selected.StartColumn, EndRow = selected.EndRow, EndColumn = selected.EndColumn };
        var chart = new DataChartDefinition
        {
            SheetId = CurrentSheet.Id, SourceRange = range, Title = $"Chart {Workbook.Charts.Count(value => value.SheetId == CurrentSheet.Id) + 1}",
            FirstRowIsHeaders = selected.RowCount > 1, CategoryColumn = selected.StartColumn,
            SeriesColumns = Enumerable.Range(selected.StartColumn, selected.ColumnCount).Where(column => column != selected.StartColumn).ToList()
        };
        if (chart.SeriesColumns.Count == 0) chart.SeriesColumns.Add(selected.StartColumn);
        _chartDraftWorkbook = Workbook; _chartDraftSheet = CurrentSheet; _chartDraft = chart;
        _chartInputError = null;
        ShowTool(_chartCard!, "Charts");
        SyncChartUi();
        _route.SetStatus($"Chart preview for {CurrentSheet.Name}!{range}. Review the settings, then Insert chart.");
    }

    private bool IsCurrentChartDraft() => _chartDraft is { } chart && !_disposed &&
        ReferenceEquals(Workbook, _chartDraftWorkbook) && ReferenceEquals(CurrentSheet, _chartDraftSheet) &&
        _chartDraftWorkbook!.Sheets.Any(sheet => ReferenceEquals(sheet, _chartDraftSheet)) && chart.SheetId == _chartDraftSheet!.Id;

    private void InsertChartDraft()
    {
        if (_disposed || _busy || _chartDraft is null) return;
        if (!IsCurrentChartDraft())
        { ClearChartDraft(); SyncChartUi(); _route.SetStatus("The workbook or sheet changed. No chart was inserted."); return; }
        UpdateChartFromInputs();
        if (_chartInputError is not null || _chartDraft is null) return;
        if (RefuseChartMutationDuringSave()) return;
        var chart = CloneChartDefinition(_chartDraft);
        var activity = BeginDataActivity("Insert spreadsheet chart", $"Inserting a live chart from {CurrentSheet!.Name}!{chart.SourceRange}.");
        CaptureSpreadsheetUndo(); Workbook!.Charts.Add(chart);
        _chartIndex = Workbook.Charts.Count(value => value.SheetId == chart.SheetId) - 1;
        ClearChartDraft(); MarkDirty(); SyncChartUi();
        var status = $"Inserted live chart from {chart.SourceRange}."; _route.SetStatus(status); CompleteDataActivity(activity, status);
    }

    private void ClearChartDraft()
    { _chartDraft = null; _chartDraftWorkbook = null; _chartDraftSheet = null; _chartInputsFor = null; _chartInputError = null; _chartSaveBlocked = false; }
    private void CancelChartDraft()
    {
        if (_chartDraft is null) return;
        ClearChartDraft();
        HideTool(_chartCard);
        SyncChartUi();
        _route.SetStatus("Chart preview closed. No chart was inserted.");
    }

    private IReadOnlyList<DataChartDefinition> CurrentSheetCharts() => Workbook is null || CurrentSheet is null ? [] : Workbook.Charts.Where(chart => chart.SheetId == CurrentSheet.Id).ToArray();
    internal string SelectedTextForChat()
    {
        if (!BrowseAllowsWork || CurrentSheet is not { } sheet || SpreadsheetSurface() is not { } surface) return "";
        var region = surface.Selection;
        return string.Join("\n", sheet.Cells.Where(c => c.Row >= region.StartRow && c.Row <= region.EndRow &&
            c.Column >= region.StartColumn && c.Column <= region.EndColumn && !string.IsNullOrWhiteSpace(c.Value))
            .OrderBy(c => c.Row).ThenBy(c => c.Column).Take(100)
            .Select(c => $"R{c.Row + 1}C{c.Column + 1} {c.Value}"));
    }

    internal DataChartDefinition? SavedChartForLink => !_disposed && !_busy && !_dirty && _chartDraft == null &&
        Workbook is { Version: > 0 } && BrowseAllowsWork ? CurrentChart() : null;

    private DataChartDefinition? CurrentChart() { if (_chartDraft is not null) return IsCurrentChartDraft() ? _chartDraft : null; var charts = CurrentSheetCharts(); if (charts.Count == 0) return null; _chartIndex = Math.Clamp(_chartIndex, 0, charts.Count - 1); return charts[_chartIndex]; }

    private void MoveChart(int delta) { if (_chartDraft is not null) return; var charts = CurrentSheetCharts(); if (charts.Count == 0) return; _chartIndex = (_chartIndex + delta + charts.Count) % charts.Count; SyncChartUi(); }
    private void CycleChartType() => ChangeChartOption(chart => chart.Type = (DataChartType)(((int)chart.Type + 1) % Enum.GetValues<DataChartType>().Length));
    private void ToggleChartLegend() => ChangeChartOption(chart => chart.ShowLegend = !chart.ShowLegend);
    private void ToggleChartHeaders() => ChangeChartOption(chart => chart.FirstRowIsHeaders = !chart.FirstRowIsHeaders);
    private void ChangeChartOption(Action<DataChartDefinition> change)
    { if (_disposed || _busy || CurrentChart() is not { } chart) return; if (_chartDraft is null) { if (RefuseChartMutationDuringSave()) return; CaptureSpreadsheetUndo(); } change(chart); if (_chartDraft is null) MarkDirty(); UpdateChartFromInputs(); SyncChartUi(); }
    private void DeleteCurrentChart() { if (_disposed || _busy || _chartDraft is not null || Workbook is null || CurrentChart() is not { } chart) return; if (RefuseChartMutationDuringSave()) return; CaptureSpreadsheetUndo(); Workbook.Charts.Remove(chart); _chartIndex = Math.Max(0, _chartIndex - 1); MarkDirty(); SyncChartUi(); _route.SetStatus("Deleted chart."); }

    private bool RefuseChartMutationDuringSave()
    {
        if (Volatile.Read(ref _saveRunning) == 0) { _chartSaveBlocked = false; return false; }
        // The repository saves a detached snapshot. Adding or editing a saved chart
        // now would not enter that snapshot, but its completion clears the dirty flag.
        // Keep the preview/raw fields intact and let the user retry after settlement.
        _chartSaveBlocked = true;
        _route.SetStatus("The workbook is being saved. Chart changes were not applied; retry after saving finishes.");
        UpdateChartReviewState();
        return true;
    }

    private void UpdateChartFromInputs()
    {
        if (_syncingChartUi || _disposed || _busy || CurrentChart() is not { } chart) return;
        if (!TryReadChartInputs(chart, out var range, out var category, out var series, out var error))
        {
            _chartInputError = error;
            UpdateChartReviewState();
            return;
        }
        _chartInputError = null;
        var title = (_chartTitleInput?.Text ?? string.Empty).Trim(); if (title.Length == 0) title = chart.Title;
        var xAxis = (_chartXAxisInput?.Text ?? string.Empty).Trim();
        var yAxis = (_chartYAxisInput?.Text ?? string.Empty).Trim();
        var changed = !string.Equals(title, chart.Title, StringComparison.Ordinal) ||
            !string.Equals(xAxis, chart.XAxisTitle, StringComparison.Ordinal) ||
            !string.Equals(yAxis, chart.YAxisTitle, StringComparison.Ordinal) ||
            range.ToString() != chart.SourceRange.ToString() || category != chart.CategoryColumn ||
            !series.SequenceEqual(chart.SeriesColumns);
        if (changed)
        {
            if (_chartDraft is null) { if (RefuseChartMutationDuringSave()) return; CaptureSpreadsheetUndo(); }
            chart.Title = title; chart.XAxisTitle = xAxis; chart.YAxisTitle = yAxis;
            chart.SourceRange = range; chart.CategoryColumn = category; chart.SeriesColumns = series;
            if (_chartDraft is null) MarkDirty();
            UpdateChartSurface(chart);
        }
        UpdateChartReviewState();
    }

    private bool TryReadChartInputs(DataChartDefinition chart, out DataCellRange range, out int category, out List<int> series, out string? error)
    {
        category = 0; series = []; error = null;
        if (!DataCellRange.TryParse(_chartRangeInput?.Text, out range))
        { error = "Enter a source range such as A1:C10."; return false; }
        if (range.EndRow >= DataSpreadsheetSurface.MaximumRows || range.EndColumn >= DataSpreadsheetSurface.MaximumColumns ||
            (long)range.RowCount * range.ColumnCount > 100_000)
        { error = "Choose a range within the sheet containing at most 100,000 cells."; return false; }
        if (!TryReadChartColumn(_chartCategoryInput?.Text, out category) || category < range.StartColumn || category > range.EndColumn)
        { error = "Choose a category column inside the source range, such as A."; return false; }
        foreach (var value in (_chartSeriesInput?.Text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries))
        {
            if (!TryReadChartColumn(value, out var column) || column < range.StartColumn || column > range.EndColumn)
            { error = "Choose series columns inside the source range, separated by commas, such as B, C."; return false; }
            if (!series.Contains(column)) series.Add(column);
        }
        if (chart.FirstRowIsHeaders && range.RowCount < 2)
        { error = "Include a data row below the headers, or turn off First row as headers."; return false; }
        return true;
    }

    private static bool TryReadChartColumn(string? value, out int column)
    {
        column = 0; var text = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (text.Length is < 1 or > 3 || text.Any(letter => letter is < 'A' or > 'Z')) return false;
        if (!DataCellRange.TryParse(text + "1", out var cell) || cell.StartColumn >= DataSpreadsheetSurface.MaximumColumns) return false;
        column = cell.StartColumn; return true;
    }

    private static string ChartColumnName(int column) => new DataCellRange { StartColumn = column, EndColumn = column }.ToString().Split(':')[0][..^1];

    private void UpdateChartReviewState()
    {
        var chart = CurrentChart();
        if (_chartContext is not null && chart is not null)
            _chartContext.Content = $"{CurrentSheet?.Name} · {chart.SourceRange}";
        if (_chartReviewStatus is not null)
            _chartReviewStatus.Content = _chartInputError ?? (_chartSaveBlocked
                ? (_chartDraft is not null
                    ? "Saving prevented insertion. Your preview and fields were kept. Select Insert chart again after saving finishes."
                    : "Saving prevented the chart change. Your fields were kept; after saving finishes, retry the action or edit a field to apply the settings.")
                : _chartDraft is not null
                ? "Preview · Insert to link this chart to the selected cells."
                 : "Linked to the source cells.");
        // Busy execution is checked again by InsertChartDraft; it must not leave this
        // button disabled after a background query or save finishes.
        _chartInsertButton?.SetValue(HavenProperties.Enabled, IsCurrentChartDraft() && _chartInputError is null);
    }

    private void SyncChartUi()
    {
        if (_chartCard is null || _chartHost is null) return;
        if (_chartDraft is not null && !IsCurrentChartDraft())
        { ClearChartDraft(); _route.SetStatus("The workbook or sheet changed. The chart preview was discarded; no chart was inserted."); }
        var chart = CurrentChart();
        if (chart is null) HideTool(_chartCard);
        else Show(_chartCard, _activeTool == _chartCard);
        if (chart is null)
        {
            _chartHost.Children.ToList().ForEach(child => child.Parent?.Remove(child));
            _chartSurface = null; _chartInputsFor = null; _chartInputError = null; _chartSaveBlocked = false;
            _chartInsertButton?.SetValue(HavenProperties.Enabled, false);
            return;
        }
        _syncingChartUi = true;
        try
        {
            // Refreshing cells must not overwrite unfinished or invalid form values.
            if (!ReferenceEquals(_chartInputsFor, chart))
            {
                _chartInputsFor = chart; _chartInputError = null; _chartSaveBlocked = false;
                if (_chartTitleInput is not null) _chartTitleInput.Text = chart.Title;
                if (_chartRangeInput is not null) _chartRangeInput.Text = chart.SourceRange.ToString();
                if (_chartCategoryInput is not null) _chartCategoryInput.Text = ChartColumnName(chart.CategoryColumn);
                if (_chartSeriesInput is not null) _chartSeriesInput.Text = string.Join(", ", chart.SeriesColumns.Select(ChartColumnName));
                if (_chartXAxisInput is not null) _chartXAxisInput.Text = chart.XAxisTitle;
                if (_chartYAxisInput is not null) _chartYAxisInput.Text = chart.YAxisTitle;
            }
            var preview = _chartDraft is not null;
            if (_activeTool == _chartCard)
                _toolTitle.Content = preview ? "Insert chart" : "Charts";
            _chartSavedActions?.SetValue(HavenProperties.Visibility, preview ? HavenVisibility.Collapsed : HavenVisibility.Visible);
            _chartDraftActions?.SetValue(HavenProperties.Visibility, preview ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            if (_chartTypeButton is not null) _chartTypeButton.Content = chart.Type.ToString();
            if (_chartLegendButton is not null) _chartLegendButton.Content = chart.ShowLegend ? "Legend on" : "Legend off";
            if (_chartHeadersButton is not null) _chartHeadersButton.Content = chart.FirstRowIsHeaders ? "First row as headers: on" : "First row as headers: off";
            UpdateChartSurface(chart); UpdateChartReviewState();
        }
        finally { _syncingChartUi = false; }
    }

    private void UpdateChartSurface(DataChartDefinition chart)
    {
        if (_chartHost is null || CurrentSheet is null) return;
        if (_chartSurface is null) { _chartSurface = new DataChartSurface(CurrentSheet, chart); _chartHost.Children.ToList().ForEach(child => child.Parent?.Remove(child)); _chartHost.Add(_chartSurface); } else _chartSurface.Update(CurrentSheet, chart);
    }
}
