using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Views.Pages.Data;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;
using System.Text.Json;

namespace Haven.Desktop.Tests;

public sealed class DataChartInsertionTests
{
    [AvaloniaTheory]
    [InlineData("Data.Chart.Cancel", false)]
    [InlineData("Data.Inspector.Close", false)]
    [InlineData("Data.Chart.Cancel", true)]
    [InlineData("Data.Inspector.Close", true)]
    public async Task Chart_preview_can_be_cancelled_without_changing_the_workbook(string closeAction, bool hasSavedChart)
    {
        var workbook = CreateWorkbook("Sales workbook");
        var savedChart = new DataChartDefinition
        {
            SheetId = workbook.Sheets[0].Id, Title = "Saved sales", SourceRange = new DataCellRange { EndRow = 2, EndColumn = 1 },
            CategoryColumn = 0, SeriesColumns = [1]
        };
        if (hasSavedChart) workbook.Charts.Add(savedChart);
        var repository = new MemoryRepository(workbook);
        using var page = new DataPage(new HavenEventBus(), repository, new UnusedFormats(), new UnusedQueries());
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        Grid(page).SelectRange(0, 0, 2, 2);

        Activate(page, "Data.Chart.Create");
        if (hasSavedChart)
        {
            var menu = Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<PopupMenu>());
            PressEnter(Assert.Single(menu.Card.Children.OfType<HavenButton>(), item => item.Content == "Chart from selection"));
        }
        Field(page, "Data.Chart.Title").Text = "Uncommitted forecast";
        Field(page, "Data.Chart.Series").Text = "C";
        Field(page, "Data.Chart.XAxis").Text = "Month";
        Field(page, "Data.Chart.YAxis").Text = "Value";
        Activate(page, "Data.Chart.Type");
        Activate(page, "Data.Chart.Legend");
        Activate(page, "Data.Chart.Headers");
        Activate(page, "Data.Chart.Headers");

        Assert.Equal(hasSavedChart ? 1 : 0, workbook.Charts.Count);
        Assert.Equal("Saved sales", savedChart.Title);
        Assert.Equal(DataChartType.Column, savedChart.Type);
        Assert.True(savedChart.ShowLegend);
        Assert.Equal(new[] { 12d, 22d }, Assert.Single(Preview(page).SnapshotSeriesValues()));
        Assert.False(page.IsDirty);
        Assert.False(Command(page, "Data.Grid.Undo").GetValue(HavenProperties.Enabled));
        Assert.True(await page.SaveAsync("Save while reviewing chart", TestContext.Current.CancellationToken));
        Assert.Empty(repository.SavedChartIds);

        Activate(page, closeAction);

        Assert.Equal(hasSavedChart ? 1 : 0, workbook.Charts.Count);
        Assert.False(page.IsDirty);
        Assert.False(Command(page, "Data.Chart.Insert").GetValue(HavenProperties.Enabled));
        Assert.False(Command(page, "Data.Grid.Undo").GetValue(HavenProperties.Enabled));
        if (hasSavedChart)
        {
            Assert.Same(savedChart, Assert.Single(workbook.Charts));
            Assert.Equal("Saved sales", Field(page, "Data.Chart.Title").Text);
            Assert.Equal(new[] { 10d, 20d }, Assert.Single(Preview(page).SnapshotSeriesValues()));
        }
        else Assert.Equal(HavenVisibility.Collapsed, Element<Container>(page, "Data.Chart.Editor").GetValue(HavenProperties.Visibility));
        page.SceneRoot.ValidateUniqueNames();
    }

    [AvaloniaFact]
    public async Task Chart_insert_commits_once_to_the_reviewed_range_with_live_values_and_undo()
    {
        var workbook = CreateWorkbook("Sales workbook");
        var sheet = workbook.Sheets[0];
        var repository = new MemoryRepository(workbook);
        using var page = new DataPage(new HavenEventBus(), repository, new UnusedFormats(), new UnusedQueries());
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        Grid(page).SelectRange(0, 0, 2, 1);
        Activate(page, "Data.Chart.Create");
        Grid(page).SelectRange(10, 4, 12, 5);
        Activate(page, "Data.Chart.Create");
        Assert.Equal("A1:B3", Field(page, "Data.Chart.Range").Text);

        Field(page, "Data.Chart.Range").Text = "A1:C3";
        Field(page, "Data.Chart.Series").Text = "C, B";
        Field(page, "Data.Chart.Title").Text = "Forecast and actual";
        Activate(page, "Data.Chart.Type");
        Assert.Empty(workbook.Charts);
        Assert.False(page.IsDirty);

        Activate(page, "Data.Chart.Insert");

        var inserted = Assert.Single(workbook.Charts);
        Assert.Equal(sheet.Id, inserted.SheetId);
        Assert.Equal("A1:C3", inserted.SourceRange.ToString());
        Assert.Equal(0, inserted.CategoryColumn);
        Assert.Equal(new[] { 2, 1 }, inserted.SeriesColumns);
        Assert.Equal("Forecast and actual", inserted.Title);
        Assert.Equal(DataChartType.Bar, inserted.Type);
        Assert.True(page.IsDirty);
        var insert = Command(page, "Data.Chart.Insert");
        Assert.False(insert.GetValue(HavenProperties.Enabled));
        PressEnter(insert);
        Assert.Single(workbook.Charts);

        Activate(page, "Data.Grid.Undo");
        Assert.Empty(workbook.Charts);
        Activate(page, "Data.Grid.Redo");
        Assert.Equal(inserted.Id, Assert.Single(workbook.Charts).Id);
        Grid(page).SelectCell(1, 1);
        page.Route.CellValueInput.Text = "42";
        var liveValues = Preview(page).SnapshotSeriesValues();
        Assert.Equal(2, liveValues.Count);
        Assert.Equal(new[] { 12d, 22d }, liveValues[0]);
        Assert.Equal(new[] { 42d, 20d }, liveValues[1]);
        Assert.True(await page.SaveAsync("Save inserted chart", TestContext.Current.CancellationToken));
        Assert.Equal(inserted.Id, Assert.Single(Assert.Single(repository.SavedChartIds)));
        Assert.False(page.IsDirty);
    }

    [AvaloniaFact]
    public async Task Chart_draft_actions_stay_inside_the_pane_at_900px_height()
    {
        var workbook = CreateWorkbook("Sales workbook");
        var repository = new MemoryRepository(workbook);
        using var page = new DataPage(new HavenEventBus(), repository, new UnusedFormats(), new UnusedQueries());
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        var window = new Avalonia.Controls.Window { Width = 1400, Height = 900, Content = page };
        window.Show();
        try
        {
            window.UpdateLayout();
            Grid(page).SelectRange(0, 0, 2, 1);
            Activate(page, "Data.Chart.Create");
            window.UpdateLayout();

            var host = Element<Container>(page, "Data.Chart.Host");
            var insert = Command(page, "Data.Chart.Insert");
            Assert.True(insert.Bounds.Bottom <= host.Bounds.Bottom + .01,
                $"Insert chart bottom {insert.Bounds.Bottom} below pane host bottom {host.Bounds.Bottom} (host {host.Bounds}, insert {insert.Bounds})");
            Assert.True(insert.Bounds.Bottom <= 900 + .01,
                $"Insert chart bottom {insert.Bounds.Bottom} below the 900px window");
            Assert.True(Command(page, "Data.Chart.Cancel").Bounds.Bottom <= host.Bounds.Bottom + .01,
                $"Cancel bottom {Command(page, "Data.Chart.Cancel").Bounds.Bottom} below pane host bottom {host.Bounds.Bottom}");
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Chart_insert_waits_for_a_captured_save_and_keeps_the_review_pending()
    {
        var token = TestContext.Current.CancellationToken;
        var workbook = CreateWorkbook("Sales workbook");
        var repository = new MemoryRepository(workbook);
        using var page = new DataPage(new HavenEventBus(), repository, new UnusedFormats(), new UnusedQueries());
        await page.InitializeAsync(token);
        Grid(page).SelectRange(0, 0, 2, 1);
        Activate(page, "Data.Chart.Create");
        Field(page, "Data.Chart.Title").Text = "Pending forecast";
        Grid(page).SelectCell(1, 1);
        page.Route.CellValueInput.Text = "15";

        repository.HoldNextSave = true;
        var saving = page.SaveAsync("Save captured before chart insertion", token);
        try
        {
            await repository.SaveSnapshotCaptured.Task.WaitAsync(token);
            Assert.False(saving.IsCompleted);
            // Draft-only editing stays usable while the saved workbook is locked.
            Field(page, "Data.Chart.Range").Text = "A1:C3";
            Field(page, "Data.Chart.Series").Text = "C";
            Activate(page, "Data.Chart.Type");
            Activate(page, "Data.Chart.Insert");

            Assert.Empty(workbook.Charts);
            Assert.True(Command(page, "Data.Chart.Insert").GetValue(HavenProperties.Enabled));
            Assert.Equal("Pending forecast", Field(page, "Data.Chart.Title").Text);
            Assert.Equal("A1:C3", Field(page, "Data.Chart.Range").Text);
            Assert.Equal("C", Field(page, "Data.Chart.Series").Text);
            Assert.Equal(new[] { 12d, 22d }, Assert.Single(Preview(page).SnapshotSeriesValues()));
            Assert.Contains("retry", page.Route.StatusText.Content, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            repository.ReleaseSave.TrySetResult();
            Assert.True(await saving);
        }

        Assert.Empty(Assert.Single(repository.SavedSnapshots).Charts);
        Assert.False(page.IsDirty);
        Assert.Equal("Pending forecast", Field(page, "Data.Chart.Title").Text);
        Assert.True(Command(page, "Data.Chart.Insert").GetValue(HavenProperties.Enabled));
        Activate(page, "Data.Chart.Insert");
        var chart = Assert.Single(workbook.Charts);
        Assert.Equal("Pending forecast", chart.Title);
        Assert.Equal(DataChartType.Bar, chart.Type);
        Assert.Equal("A1:C3", chart.SourceRange.ToString());
        Assert.Equal(new[] { 2 }, chart.SeriesColumns);
        Assert.True(page.IsDirty);
        Assert.True(await page.SaveAsync("Save chart after the earlier snapshot settled", token));
        Assert.Equal(chart.Id, Assert.Single(repository.SavedSnapshots[1].Charts).Id);
        Assert.False(page.IsDirty);
    }

    [AvaloniaFact]
    public async Task Saved_chart_changes_wait_for_save_and_keep_unapplied_form_values()
    {
        var token = TestContext.Current.CancellationToken;
        var workbook = CreateWorkbook("Sales workbook");
        var chart = new DataChartDefinition
        {
            SheetId = workbook.Sheets[0].Id, Title = "Saved sales", SourceRange = new DataCellRange { EndRow = 2, EndColumn = 1 },
            CategoryColumn = 0, SeriesColumns = [1]
        };
        workbook.Charts.Add(chart);
        var repository = new MemoryRepository(workbook);
        using var page = new DataPage(new HavenEventBus(), repository, new UnusedFormats(), new UnusedQueries());
        await page.InitializeAsync(token);
        Grid(page).SelectCell(1, 1);
        page.Route.CellValueInput.Text = "15";

        repository.HoldNextSave = true;
        var saving = page.SaveAsync("Save captured before chart settings changed", token);
        try
        {
            await repository.SaveSnapshotCaptured.Task.WaitAsync(token);
            Field(page, "Data.Chart.Title").Text = "Unapplied forecast";
            Field(page, "Data.Chart.Range").Text = "A1:C3";
            Field(page, "Data.Chart.Category").Text = "B";
            Field(page, "Data.Chart.Series").Text = "C";
            Field(page, "Data.Chart.XAxis").Text = "Month";
            Field(page, "Data.Chart.YAxis").Text = "Value";
            Activate(page, "Data.Chart.Type");
            Activate(page, "Data.Chart.Legend");
            Activate(page, "Data.Chart.Headers");
            Activate(page, "Data.Chart.Delete");

            Assert.Same(chart, Assert.Single(workbook.Charts));
            Assert.Equal("Saved sales", chart.Title);
            Assert.Equal("A1:B3", chart.SourceRange.ToString());
            Assert.Equal(0, chart.CategoryColumn);
            Assert.Equal(new[] { 1 }, chart.SeriesColumns);
            Assert.Equal("", chart.XAxisTitle); Assert.Equal("", chart.YAxisTitle);
            Assert.Equal(DataChartType.Column, chart.Type);
            Assert.True(chart.ShowLegend); Assert.True(chart.FirstRowIsHeaders);
            Assert.Equal(new[] { 15d, 20d }, Assert.Single(Preview(page).SnapshotSeriesValues()));
            Assert.Contains("retry", page.Route.StatusText.Content, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            repository.ReleaseSave.TrySetResult();
            Assert.True(await saving);
        }

        Assert.Equal("Saved sales", Assert.Single(Assert.Single(repository.SavedSnapshots).Charts).Title);
        Assert.False(page.IsDirty);
        Assert.Equal("Unapplied forecast", Field(page, "Data.Chart.Title").Text);
        Assert.Equal("A1:C3", Field(page, "Data.Chart.Range").Text);
        Assert.Equal("B", Field(page, "Data.Chart.Category").Text);
        Assert.Equal("C", Field(page, "Data.Chart.Series").Text);
        Assert.Equal("Month", Field(page, "Data.Chart.XAxis").Text);
        Assert.Equal("Value", Field(page, "Data.Chart.YAxis").Text);
        // The only undo entry is the cell edit made before saving; denied actions
        // must not populate history with snapshots of the same saved chart.
        Activate(page, "Data.Grid.Undo");
        Assert.False(Command(page, "Data.Grid.Undo").GetValue(HavenProperties.Enabled));
        Assert.Equal("10", workbook.Sheets[0].GetCell(1, 1)!.Value);

        Field(page, "Data.Chart.Title").Text = "Retried forecast";
        Activate(page, "Data.Chart.Type");
        Activate(page, "Data.Chart.Legend");
        Activate(page, "Data.Chart.Headers");
        var retried = Assert.Single(workbook.Charts);
        Assert.Equal("Retried forecast", retried.Title);
        Assert.Equal(DataChartType.Bar, retried.Type);
        Assert.False(retried.ShowLegend); Assert.False(retried.FirstRowIsHeaders);
        Assert.True(page.IsDirty);
    }

    [AvaloniaTheory]
    [InlineData("Data.Chart.Range", "", "A1:B3")]
    [InlineData("Data.Chart.Range", "not a range", "A1:B3")]
    [InlineData("Data.Chart.Range", "A1:XFE2", "A1:B3")]
    [InlineData("Data.Chart.Range", "A1:B100000", "A1:B3")]
    [InlineData("Data.Chart.Category", "C", "A")]
    [InlineData("Data.Chart.Series", "C", "B")]
    [InlineData("Data.Chart.Series", "", "B")]
    public async Task Invalid_chart_mapping_stays_visible_and_cannot_insert_a_stale_preview(string inputName, string invalidValue, string correctedValue)
    {
        var workbook = CreateWorkbook("Sales workbook");
        var repository = new MemoryRepository(workbook);
        using var page = new DataPage(new HavenEventBus(), repository, new UnusedFormats(), new UnusedQueries());
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        Grid(page).SelectRange(0, 0, 2, 1);
        Activate(page, "Data.Chart.Create");
        var input = Field(page, inputName);

        input.Text = invalidValue;

        Assert.Equal(invalidValue, input.Text);
        Assert.False(Command(page, "Data.Chart.Insert").GetValue(HavenProperties.Enabled));
        Assert.DoesNotContain("Preview only", Element<HavenText>(page, "Data.Chart.ReviewStatus").Content, StringComparison.Ordinal);
        Assert.Equal(new[] { 10d, 20d }, Assert.Single(Preview(page).SnapshotSeriesValues()));
        PressEnter(Command(page, "Data.Chart.Insert"));
        Assert.Empty(workbook.Charts);
        Assert.False(page.IsDirty);

        Grid(page).SelectCell(1, 1);
        page.Route.CellValueInput.Text = "15";
        Assert.True(await page.SaveAsync("Save cells while chart mapping is invalid", TestContext.Current.CancellationToken));
        Assert.Empty(Assert.Single(repository.SavedChartIds));
        Assert.Equal(invalidValue, input.Text);
        Assert.False(Command(page, "Data.Chart.Insert").GetValue(HavenProperties.Enabled));
        Assert.Equal(new[] { 15d, 20d }, Assert.Single(Preview(page).SnapshotSeriesValues()));

        input.Text = correctedValue;
        Activate(page, "Data.Chart.Insert");

        var inserted = Assert.Single(workbook.Charts);
        Assert.Equal("A1:B3", inserted.SourceRange.ToString());
        Assert.Equal(0, inserted.CategoryColumn);
        Assert.Equal(new[] { 1 }, inserted.SeriesColumns);
        Assert.True(page.IsDirty);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changing_sheet_or_workbook_discards_the_chart_preview(bool switchWorkbook)
    {
        var first = CreateWorkbook("First workbook");
        var second = CreateWorkbook("Second workbook");
        // Matching sheet IDs in different workbooks must not make a preview reusable.
        second.Sheets[0].Id = first.Sheets[0].Id;
        var otherSheet = DataSheet.Create(1, "Other sheet");
        first.Sheets.Add(otherSheet);
        var repository = new MemoryRepository(first, second);
        using var page = new DataPage(new HavenEventBus(), repository, new UnusedFormats(), new UnusedQueries());
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        Grid(page).SelectRange(0, 0, 2, 1);
        Activate(page, "Data.Chart.Create");
        Field(page, "Data.Chart.Title").Text = "Must not move";
        var originalInsert = Command(page, "Data.Chart.Insert");

        if (switchWorkbook) Assert.True(await page.OpenWorkbookAsync(second.Id, TestContext.Current.CancellationToken));
        else Activate(page, $"Data.Explorer.Sheet.{otherSheet.Id:N}");

        Assert.False(originalInsert.GetValue(HavenProperties.Enabled));
        PressEnter(originalInsert);
        Assert.Empty(first.Charts);
        Assert.Empty(second.Charts);
        Assert.False(page.IsDirty);
        Assert.Empty(repository.SavedChartIds);
        Assert.Equal(HavenVisibility.Collapsed, Element<Container>(page, "Data.Chart.Editor").GetValue(HavenProperties.Visibility));
    }

    private static DataWorkbook CreateWorkbook(string title)
    {
        var workbook = DataWorkbook.Create(title);
        var sheet = workbook.Sheets[0]; sheet.Name = "Sales";
        sheet.SetCell(0, 0, "Month"); sheet.SetCell(0, 1, "Actual"); sheet.SetCell(0, 2, "Forecast");
        sheet.SetCell(1, 0, "Jan"); sheet.SetCell(1, 1, "10"); sheet.SetCell(1, 2, "12");
        sheet.SetCell(2, 0, "Feb"); sheet.SetCell(2, 1, "20"); sheet.SetCell(2, 2, "22");
        return workbook;
    }

    private static T Element<T>(DataPage page, string name) where T : HavenElement =>
        Assert.IsType<T>(Assert.Single(page.SceneRoot.DescendantsAndSelf(), element => element.Name == name));
    private static Input Field(DataPage page, string name) => Element<Input>(page, name);
    private static HavenButton Command(DataPage page, string name) => Element<HavenButton>(page, name);
    private static DataSpreadsheetSurface Grid(DataPage page) => Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>());
    private static DataChartSurface Preview(DataPage page) => Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<DataChartSurface>());
    private static void Activate(DataPage page, string name)
    {
        var button = Command(page, name);
        Assert.True(button.GetValue(HavenProperties.Enabled), name + " should be enabled.");
        PressEnter(button);
    }
    private static void PressEnter(HavenButton button)
    {
        var input = new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None);
        Assert.True(button.KeyDown(input)); Assert.True(button.KeyUp(input));
    }

    private sealed class MemoryRepository(params DataWorkbook[] workbooks) : IDataWorkbookRepository
    {
        private readonly List<DataWorkbook> _workbooks = [.. workbooks];
        public List<Guid[]> SavedChartIds { get; } = [];
        public List<DataWorkbook> SavedSnapshots { get; } = [];
        public bool HoldNextSave { get; set; }
        public TaskCompletionSource SaveSnapshotCaptured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<DataWorkbookSummary>> ListAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<DataWorkbookSummary> result = _workbooks.Select(workbook => new DataWorkbookSummary(workbook.Id, workbook.Title, workbook.UpdatedAt,
                workbook.Version, workbook.Sheets.Count, workbook.Queries.Count, workbook.Recovery.RecoveredFromBackup)).ToArray();
            return Task.FromResult(result);
        }
        public Task<DataWorkbook?> LoadAsync(Guid workbookId, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(_workbooks.FirstOrDefault(workbook => workbook.Id == workbookId)); }
        public async Task<DataSaveResult> SaveAsync(DataWorkbook workbook, string reason, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Match the production repository's detached snapshot before asynchronous IO.
            var snapshot = JsonSerializer.Deserialize<DataWorkbook>(JsonSerializer.Serialize(workbook))!;
            snapshot.Normalize();
            if (HoldNextSave)
            {
                HoldNextSave = false;
                SaveSnapshotCaptured.TrySetResult();
                await ReleaseSave.Task.WaitAsync(cancellationToken);
            }
            snapshot.Version++;
            workbook.Version = snapshot.Version;
            SavedSnapshots.Add(snapshot);
            SavedChartIds.Add(snapshot.Charts.Select(chart => chart.Id).ToArray());
            return new DataSaveResult(workbook.Id, workbook.Version, DateTimeOffset.UtcNow, "current.json", "previous.json");
        }
        public Task DeleteAsync(Guid workbookId, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); _workbooks.RemoveAll(workbook => workbook.Id == workbookId); return Task.CompletedTask; }
    }

    private sealed class UnusedFormats : IDataWorkbookFormatService
    {
        public IReadOnlyList<string> ImportExtensions { get; } = [];
        public IReadOnlyList<string> ExportExtensions { get; } = [];
        public Task<DataWorkbook> ImportAsync(string sourcePath, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string> ExportAsync(DataWorkbook workbook, string destinationPath, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class UnusedQueries : IDataWorkbookQueryService
    {
        public Task<DataQueryResult> ExecuteReadOnlyAsync(DataWorkbook workbook, string sql, int maxRows, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
