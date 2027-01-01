using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Views.Pages.Data;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Tests;

public sealed class DataPageTests
{
    [AvaloniaFact]
    public void Explorer_uses_the_actual_query_alias_and_never_runs_or_replaces_SQL_on_selection()
    {
        using var scene = new DataHavenScene();
        var workbook = DataWorkbook.Create("Delivery");
        var sheet = workbook.Sheets[0];
        sheet.Name = "Items";
        sheet.SetCell(0, 0, "Quantity");
        sheet.SetCell(1, 0, "12", kind: DataCellKind.Number);
        var table = new DataTableDefinition
        {
            SheetId = sheet.Id, Name = "Items", Range = new DataCellRange { EndRow = 1, EndColumn = 0 }
        };
        workbook.Tables.Add(table);
        scene.SetWorkbook(workbook, 0, 1, 0, 0, 0, 0, null);
        var command = Assert.Single(scene.Root.DescendantsAndSelf().OfType<HavenButton>(),
            item => item.Name == $"Data.Explorer.Table.{table.Id:N}");
        Assert.Equal("Items_2", command.Content);
        Assert.Contains("Quantity", command.Accessibility.Description);
        var original = scene.SqlInput.Text;
        var changes = new List<string>();
        scene.VisualSourceChanged += changes.Add;
        var enter = new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None);
        scene.SetBusy(true);
        command.KeyDown(enter);
        command.KeyUp(enter);
        Assert.Empty(changes);
        scene.SetBusy(false);
        command.KeyDown(enter);
        command.KeyUp(enter);
        Assert.Equal("Items_2", Assert.Single(changes));
        Assert.Equal("Items_2", scene.VisualSourceInput.Text);
        Assert.Equal(original, scene.SqlInput.Text);
        scene.Root.ValidateUniqueNames();
    }

    [AvaloniaFact]
    public void Data_scene_uses_haven_grid_explorer_visual_sql_and_accessible_inputs()
    {
        using var scene = new DataHavenScene();
        var workbook = DataWorkbook.Create("Coursework data");
        workbook.Sheets[0].Name = "People";
        workbook.Sheets[0].SetCell(0, 0, "Ada");
        workbook.Sheets[0].SetCell(0, 1, "42", kind: DataCellKind.Number);
        workbook.Queries[0].Visual.Source = "People";
        workbook.Queries[0].Sql = "SELECT A, B FROM \"People\";";
        workbook.Schema.Tables.Add(new DataSchemaTable
        {
            Name = "ExternalResults",
            Columns = [new DataSchemaColumn { Name = "Score", DataType = "NUMBER" }]
        });

        scene.SetWorkbook(workbook, 0, 1, 0, 0, 0, 0, null);

        Assert.Equal("Coursework data", scene.WorkbookTitleInput.Text);
        Assert.Equal("People", scene.SheetNameInput.Text);
        Assert.Equal("Ada", scene.CellValueInput.Text);
        Assert.Equal(HavenAccessibleRole.Input, scene.WorkbookTitleInput.Accessibility.Role);
        Assert.Equal(HavenAccessibleRole.Input, scene.SqlInput.Accessibility.Role);
        Assert.Contains(scene.Root.DescendantsAndSelf(), element => element.Name?.StartsWith("Data.Cell.A1", StringComparison.Ordinal) == true);
        Assert.Contains(scene.Root.DescendantsAndSelf(), element => element.Name?.StartsWith("Data.Explorer.Sheet.", StringComparison.Ordinal) == true);
        Assert.Contains("Sheets are exposed as SQL tables", scene.ResultsText.Content, StringComparison.Ordinal);
        Assert.True(scene.RunQueryButton.GetValue(HavenProperties.Enabled));
        // The formula field must look empty for a non-formula cell: an example
        // formula as placeholder reads as stale content for every selection.
        Assert.Equal(string.Empty, scene.CellFormulaInput.Placeholder);

        scene.SetQuerySafety("DELETE FROM \"People\"");
        Assert.False(scene.RunQueryButton.GetValue(HavenProperties.Enabled));
        Assert.Contains("Destructive", scene.SqlSafetyText.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(scene.Root.DescendantsAndSelf(), element => element is Video or Web);
        scene.Root.ValidateUniqueNames();
    }

    [AvaloniaFact]
    public async Task Data_page_edits_cells_builds_and_runs_visual_query_saves_and_exports_state()
    {
        var workbook = DataWorkbook.Create("Initial workbook");
        workbook.Sheets[0].SetCell(0, 0, "Ada");
        var repository = new FakeDataRepository(workbook);
        var formats = new FakeDataFormats();
        var queries = new FakeDataQueries(new DataQueryResult(["A"], [["Ada"]], false, "Focused test"));
        using var page = new DataPage(new HavenEventBus(), repository, formats, queries);
        await page.InitializeAsync();
        var window = new Window { Width = 1800, Height = 2400, Content = page };
        try
        {
            window.Show(); window.UpdateLayout();
            var router = new HavenInputRouter(page.SceneRoot);
            Assert.Same(page.SceneRoot, page.SceneHost.Root);
            Assert.Single(page.SceneHost.Children);

            page.Route.WorkbookTitleInput.Text = "Results workbook";
            page.Route.SheetNameInput.Text = "People";
            page.Route.CommitSheetName();
            page.Route.CellValueInput.Text = "Grace";
            page.Route.QueryNameInput.Text = "Selected people";
            page.Route.VisualSourceInput.Text = "People";
            page.Route.VisualColumnsInput.Text = "A";
            page.Route.VisualFilterInput.Text = "A IS NOT NULL";
            page.Route.VisualLimitInput.Text = "20";
            Assert.True(page.IsDirty);
            Assert.Equal("Grace", page.Workbook!.Sheets[0].GetCell(0, 0)?.Value);

            window.UpdateLayout();
            OpenSql(page, window, router);
            Click(router, page.Route.BuildSqlButton);
            Assert.Equal("SELECT A FROM \"People\" WHERE A IS NOT NULL LIMIT 20;", page.Workbook.Queries[0].Sql);
            window.UpdateLayout();
            Click(router, page.Route.RunQueryButton);
            await WaitUntilAsync(() => queries.Calls == 1);
            Assert.Contains("Ada", page.Route.ResultsText.Content, StringComparison.Ordinal);
            Assert.Equal(page.Workbook.Queries[0].Sql, queries.LastSql);

            Assert.True(await page.SaveAsync("Focused test"));
            Assert.False(page.IsDirty);
            Assert.Equal(1, repository.SaveCalls);
            Assert.Equal("Results workbook", repository.LastSaved?.Title);
            Assert.Equal("People", repository.LastSaved?.Sheets[0].Name);

            var destination = Path.Combine(Path.GetTempPath(), "data-focused.xlsx");
            Assert.True(await page.ExportToPathAsync(destination));
            Assert.Equal(destination, formats.LastExportPath);
            Assert.Same(page.Workbook, formats.LastExportedWorkbook);

            // The run above presented the query-results inspector window; a real
            // user closes it before DataPage disposal, which demands settled
            // query presentation. Drain it the same way (test-only reflection:
            // the inspector field has no internal accessor).
            var inspector = typeof(DataPage).GetField("_originalQueryInspector", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(page) as DataQueryResultsCuiWindow;
            if (inspector is not null) await inspector.CloseAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if (typeof(DataPage).GetField("_originalQueryWithInspector", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(page) is Task runTask)
                await runTask.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() =>
            {
                var runs = typeof(DataPage).GetField("_originalQueryRuns", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(page) as System.Collections.ICollection;
                var presentations = typeof(DataPage).GetField("_originalQueryPresentations", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(page) as System.Collections.ICollection;
                bool Settled(System.Collections.ICollection? tasks) => tasks is null || tasks.Cast<Task>().All(task => task.IsCompleted);
                return Settled(runs) && Settled(presentations);
            });
        }
        finally { window.Content = null; window.Close(); }
    }

    [Fact]
    public async Task Data_page_opens_an_app_owned_workbook_by_its_stable_id()
    {
        var current = DataWorkbook.Create("Current workbook");
        current.UpdatedAt = DateTimeOffset.UtcNow;
        var donor = DataWorkbook.Create("Forms responses");
        donor.Id = DataWorkbookAppLinks.FormsResponses;
        donor.UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var repository = new FakeDataRepository(current, donor);
        using var page = new DataPage(new HavenEventBus(), repository, new FakeDataFormats(), new FakeDataQueries());

        await page.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(current.Id, page.Workbook?.Id);

        var opened = await page.OpenWorkbookAsync(DataWorkbookAppLinks.FormsResponses, TestContext.Current.CancellationToken);

        Assert.True(opened);
        Assert.Equal(DataWorkbookAppLinks.FormsResponses, page.Workbook?.Id);
        Assert.Equal("Forms responses", page.Workbook?.Title);
    }

    [AvaloniaFact]
    public async Task Data_page_recalculates_formulas_renders_results_and_updates_dependents_from_cell_edits()
    {
        var workbook = DataWorkbook.Create("Formula page");
        workbook.Sheets[0].SetCell(0, 0, "10", kind: DataCellKind.Number);
        workbook.Sheets[0].SetCell(0, 1, "0", "=A1*2", DataCellKind.Formula);
        var repository = new FakeDataRepository(workbook);
        using var page = new DataPage(new HavenEventBus(), repository, new FakeDataFormats(), new FakeDataQueries());
        await page.InitializeAsync();
        var window = new Window { Width = 1800, Height = 2400, Content = page };
        try
        {
            window.Show(); window.UpdateLayout();
            Assert.Equal("20", page.Workbook!.Sheets[0].GetCell(0, 1)!.Value);
            Assert.Equal(1, page.FormulaReport.FormulaCells);
            var spreadsheet = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>());
            spreadsheet.SelectCell(0, 1); window.UpdateLayout();
            Assert.Equal("=A1*2", page.Route.CellFormulaInput.Text); Assert.Equal("20", page.Route.CellValueInput.Text); Assert.False(page.Route.CellValueInput.GetValue(HavenProperties.Enabled)); Assert.Equal("Result 20", page.Route.FormulaStatusText.Content);
            spreadsheet = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>()); spreadsheet.SelectCell(0, 0); window.UpdateLayout(); page.Route.CellValueInput.Text = "7";
            Assert.Equal("14", page.Workbook.Sheets[0].GetCell(0, 1)!.Value); Assert.True(page.IsDirty); Assert.True(await page.SaveAsync("Formula interaction test")); Assert.Equal("14", repository.LastSaved!.Sheets[0].GetCell(0, 1)!.Value);
        }
        finally { window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Formula_bar_edit_is_staged_until_commit_and_escape_cancels_without_mutating_the_workbook()
    {
        var workbook = DataWorkbook.Create("Formula bar staging");
        workbook.Sheets[0].SetCell(0, 0, "10", kind: DataCellKind.Number);
        workbook.Sheets[0].SetCell(0, 1, "0", "=A1*2", DataCellKind.Formula);
        var repository = new FakeDataRepository(workbook);
        using var page = new DataPage(new HavenEventBus(), repository, new FakeDataFormats(), new FakeDataQueries());
        await page.InitializeAsync();
        var window = new Window { Width = 1800, Height = 2400, Content = page };
        try
        {
            window.Show(); window.UpdateLayout();
            var spreadsheet = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>());
            spreadsheet.SelectCell(0, 1); window.UpdateLayout();
            Assert.Equal("=A1*2", page.Route.CellFormulaInput.Text);
            Assert.True(await page.SaveAsync("Formula bar staging baseline"));
            Assert.False(page.IsDirty);

            // Typing in the formula bar stages the edit only: the workbook cell,
            // its calculated value and the dirty state must not change yet.
            page.Route.CellFormulaInput.Text = "=A1*3";
            Assert.True(page.Route.HasCellFormulaDraft);
            Assert.Equal("=A1*2", page.Workbook!.Sheets[0].GetCell(0, 1)!.Formula);
            Assert.Equal("20", page.Workbook.Sheets[0].GetCell(0, 1)!.Value);
            Assert.False(page.IsDirty);

            // Escape cancels the staged edit and restores the committed formula.
            var escape = new KeyEventArgs { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent, Source = page };
            page.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.False(page.Route.HasCellFormulaDraft);
            Assert.Equal("=A1*2", page.Route.CellFormulaInput.Text);
            Assert.Equal("=A1*2", page.Workbook.Sheets[0].GetCell(0, 1)!.Formula);
            Assert.Equal("20", page.Workbook.Sheets[0].GetCell(0, 1)!.Value);
            Assert.False(page.IsDirty);

            // Committing applies exactly once and recalculates dependents.
            page.Route.CellFormulaInput.Text = "=A1*3";
            Assert.True(page.Route.HasCellFormulaDraft);
            page.Route.CommitCellFormulaEdit();
            Assert.False(page.Route.HasCellFormulaDraft);
            Assert.Equal("=A1*3", page.Workbook.Sheets[0].GetCell(0, 1)!.Formula);
            Assert.Equal("30", page.Workbook.Sheets[0].GetCell(0, 1)!.Value);
            Assert.True(page.IsDirty);
        }
        finally { window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Spreadsheet_selection_updates_cell_chrome_without_rebuilding_or_normalizing_the_workbook()
    {
        var workbook = DataWorkbook.Create("Selection hot path");
        using var page = new DataPage(new HavenEventBus(), new FakeDataRepository(workbook), new FakeDataFormats(), new FakeDataQueries());
        await page.InitializeAsync();
        var window = new Window { Width = 1400, Height = 1000, Content = page };
        try
        {
            window.Show(); window.UpdateLayout();
            var sheet = page.Workbook!.Sheets[0];
            var late = new DataCell { Row = 50, Column = 0, Value = "late" };
            var early = new DataCell { Row = 3, Column = 0, Value = "early" };
            sheet.Cells.Clear(); sheet.Cells.Add(late); sheet.Cells.Add(early);
            var spreadsheet = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>());

            spreadsheet.SelectCell(3, 0);

            Assert.Same(spreadsheet, Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>()));
            Assert.Same(late, sheet.Cells[0]); Assert.Same(early, sheet.Cells[1]);
            Assert.Equal("early", page.Route.CellValueInput.Text);
            Assert.Equal("A4", page.Route.SelectedCellText.Content);
            Assert.Equal("Selected cell A4", page.Route.SelectedCellText.Accessibility.AccessibleName);
        }
        finally { window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Data_page_preserves_formula_references_on_sheet_rename_and_surfaces_ref_after_delete()
    {
        var workbook = DataWorkbook.Create("Structural formulas"); workbook.Sheets[0].Name = "Rates 2026"; workbook.Sheets[0].SetCell(0, 0, "2", kind: DataCellKind.Number);
        var summary = DataSheet.Create(1, "Summary"); summary.SetCell(0, 0, "0", "='Rates 2026'!A1*3", DataCellKind.Formula); workbook.Sheets.Add(summary);
        workbook.NamedRanges.Add(new DataNamedRange { Name = "Rate", RefersTo = "='Rates 2026'!$A$1" }); workbook.Queries[0].Visual.Source = "Rates 2026"; workbook.Queries[0].Sql = workbook.Queries[0].Visual.BuildSql();
        using var page = new DataPage(new HavenEventBus(), new FakeDataRepository(workbook), new FakeDataFormats(), new FakeDataQueries()); await page.InitializeAsync();
        var window = new Window { Width = 1800, Height = 2400, Content = page };
        try
        {
            window.Show(); window.UpdateLayout(); var router = new HavenInputRouter(page.SceneRoot);
            Assert.Equal("6", summary.GetCell(0, 0)!.Value);
            OpenCommand(page, window, router, "Data", "Sheet options");
            Assert.True(page.SceneHost.FocusElement(page.Route.SheetNameInput));
            page.Route.SheetNameInput.Text = "Tax Rates";
            Assert.True(page.Route.HasSheetNameDraft);
            Assert.Equal("Rates 2026", workbook.Sheets[0].Name);
            var enter = new KeyEventArgs { Key = Key.Enter, RoutedEvent = InputElement.KeyDownEvent, Source = page.SceneHost };
            page.SceneHost.RaiseEvent(enter);
            Assert.True(enter.Handled);
            Assert.Equal("='Tax Rates'!A1*3", summary.GetCell(0, 0)!.Formula); Assert.Equal("'Tax Rates'!$A$1", workbook.NamedRanges[0].RefersTo); Assert.Equal("6", summary.GetCell(0, 0)!.Value); Assert.Equal("Tax Rates", workbook.Queries[0].Visual.Source); Assert.Contains("Tax Rates", workbook.Queries[0].Sql, StringComparison.Ordinal);
            window.UpdateLayout();
            Click(router, page.Route.DeleteSheetButton);
            window.UpdateLayout();
            Assert.Equal(2, workbook.Sheets.Count);
            ChooseMenuItem(page, window, router, "Delete Tax Rates");
            Assert.Single(workbook.Sheets); Assert.Equal("Summary", workbook.Sheets[0].Name); Assert.Equal("#REF!", workbook.Sheets[0].GetCell(0, 0)!.Value); Assert.Contains(page.FormulaReport.Issues, issue => issue.Code == DataFormulaErrorCode.Reference);
        }
        finally { window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Data_page_creates_a_workbook_automatically_on_first_open()
    {
        // Assignment (full V8 Data scope): create workbook automatically on
        // first use instead of leaving a clean profile on the landing card.
        // This replaces the earlier landing-state expectation.
        var repository = new FakeDataRepository();
        using var page = new DataPage(new HavenEventBus(), repository, new FakeDataFormats(), new FakeDataQueries());
        await page.InitializeAsync();
        Assert.NotNull(page.Workbook);
        Assert.Equal("Untitled workbook", page.Workbook!.Title);
        Assert.False(page.IsDirty);
        Assert.Equal(1, repository.SaveCalls);
        Assert.Equal(HavenVisibility.Collapsed, page.Route.Landing.GetValue(HavenProperties.Visibility));
    }

    [AvaloniaFact]
    public async Task Data_page_keeps_dirty_state_when_save_fails_and_refuses_destructive_preview()
    {
        var workbook = DataWorkbook.Create("Failure test");
        var repository = new FakeDataRepository(workbook) { FailSaves = true };
        var queries = new FakeDataQueries();
        using var page = new DataPage(new HavenEventBus(), repository, new FakeDataFormats(), queries);
        await page.InitializeAsync();
        page.Route.WorkbookTitleInput.Text = "Unsaved edit";
        page.Route.SqlInput.Text = "DELETE FROM \"Sheet 1\"";

        var saved = await page.SaveAsync("Expected failure");

        Assert.False(saved);
        Assert.True(page.IsDirty);
        Assert.Equal("Unsaved edit", page.Workbook?.Title);
        Assert.Contains("Couldn’t save", page.Route.StatusText.Content, StringComparison.Ordinal);
        Assert.False(page.Route.RunQueryButton.GetValue(HavenProperties.Enabled));
        Assert.Equal(0, queries.Calls);
    }

    [AvaloniaFact]
    public async Task Spreadsheet_table_sort_filter_and_keyboard_undo_redo_round_trip_cells_and_metadata()
    {
        var workbook = DataWorkbook.Create("Spreadsheet commands");
        var sheet = workbook.Sheets[0];
        sheet.SetCell(0, 0, "Name"); sheet.SetCell(0, 1, "Score");
        sheet.SetCell(1, 0, "beta"); sheet.SetCell(1, 1, "10", kind: DataCellKind.Number);
        sheet.SetCell(2, 0, "alpha"); sheet.SetCell(2, 1, "30", kind: DataCellKind.Number);
        sheet.SetCell(3, 0, "gamma"); sheet.SetCell(3, 1, "20", kind: DataCellKind.Number);
        using var page = new DataPage(new HavenEventBus(), new FakeDataRepository(workbook), new FakeDataFormats(), new FakeDataQueries());
        await page.InitializeAsync();
        var window = new Window { Width = 3200, Height = 1400, Content = page };
        try
        {
            window.Show(); window.UpdateLayout(); var router = new HavenInputRouter(page.SceneRoot);
            var surface = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>()); surface.SelectRange(0, 0, 3, 1);
            Click(router, Assert.IsType<HavenButton>(page.SceneRoot.DescendantsAndSelf().Single(element => element.Name == "Data.Toolbar.Filter")));
            window.UpdateLayout();
            Click(router, Assert.IsType<HavenButton>(page.SceneRoot.DescendantsAndSelf().Single(element => element.Name == "Data.Grid.Table.Create")));
            var definition = Assert.Single(page.Workbook!.Tables); Assert.Equal(0, definition.Range.StartRow); Assert.Equal(3, definition.Range.EndRow); Assert.True(definition.HasHeaders);

            surface = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>()); surface.SelectCell(1, 1); window.UpdateLayout();
            Click(router, Assert.IsType<HavenButton>(page.SceneRoot.DescendantsAndSelf().Single(element => element.Name == "Data.Grid.Sort.Ascending")));
            Assert.Equal("beta", sheet.GetCell(1, 0)?.Value); Assert.Equal("10", sheet.GetCell(1, 1)?.Value);
            Assert.Equal("gamma", sheet.GetCell(2, 0)?.Value); Assert.Equal("20", sheet.GetCell(2, 1)?.Value);
            Assert.Equal("alpha", sheet.GetCell(3, 0)?.Value); Assert.Equal("30", sheet.GetCell(3, 1)?.Value);

            var filter = Assert.IsType<Input>(page.SceneRoot.DescendantsAndSelf().Single(element => element.Name == "Data.Grid.Filter.Value")); filter.Text = "20"; window.UpdateLayout();
            Click(router, Assert.IsType<HavenButton>(page.SceneRoot.DescendantsAndSelf().Single(element => element.Name == "Data.Grid.Filter.Apply")));
            definition = Assert.Single(page.Workbook.Tables);
            var appliedFilter = Assert.Single(definition.Filters); Assert.Equal(DataFilterOperator.Contains, appliedFilter.Operator); Assert.Equal(1, appliedFilter.Column); Assert.Equal("20", appliedFilter.Value);
            surface = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>()); Assert.Equal(2, surface.FilteredOutRowCount);
            Assert.Equal("beta", sheet.GetCell(1, 0)?.Value); Assert.Equal("gamma", sheet.GetCell(2, 0)?.Value); Assert.Equal("alpha", sheet.GetCell(3, 0)?.Value);

            Assert.True(surface.KeyDown(new HavenKeyInput(HavenKey.Z, HavenKeyModifiers.Control)));
            definition = Assert.Single(page.Workbook.Tables); Assert.Empty(definition.Filters);
            surface = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>()); Assert.Equal(0, surface.FilteredOutRowCount); Assert.Equal("gamma", sheet.GetCell(2, 0)?.Value);

            Assert.True(surface.KeyDown(new HavenKeyInput(HavenKey.Z, HavenKeyModifiers.Control)));
            Assert.Equal("beta", sheet.GetCell(1, 0)?.Value); Assert.Equal("alpha", sheet.GetCell(2, 0)?.Value); Assert.Equal("gamma", sheet.GetCell(3, 0)?.Value);
            Assert.Single(page.Workbook.Tables);

            surface = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>()); Assert.True(surface.KeyDown(new HavenKeyInput(HavenKey.Y, HavenKeyModifiers.Control)));
            Assert.Equal("beta", sheet.GetCell(1, 0)?.Value); Assert.Equal("gamma", sheet.GetCell(2, 0)?.Value); Assert.Equal("alpha", sheet.GetCell(3, 0)?.Value);
            surface = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>()); Assert.True(surface.KeyDown(new HavenKeyInput(HavenKey.Y, HavenKeyModifiers.Control)));
            definition = Assert.Single(page.Workbook.Tables);
            var redoneFilter = Assert.Single(definition.Filters); Assert.Equal(DataFilterOperator.Contains, redoneFilter.Operator); Assert.Equal(1, redoneFilter.Column); Assert.Equal("20", redoneFilter.Value);
            surface = Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>()); Assert.Equal(2, surface.FilteredOutRowCount);
        }
        finally { window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Sql_command_opens_the_inspector_and_reveals_query_results_at_900px()
    {
        var workbook = DataWorkbook.Create("Scroll probe");
        workbook.Sheets[0].SetCell(0, 0, "Ada");
        var repository = new FakeDataRepository(workbook);
        var formats = new FakeDataFormats();
        var queries = new FakeDataQueries(new DataQueryResult(["A"], [["Ada"]], false, "Focused test"));
        using var page = new DataPage(new HavenEventBus(), repository, formats, queries);
        await page.InitializeAsync();
        var window = new Window { Width = 1400, Height = 900, Content = page };
        try
        {
            window.Show();
            window.UpdateLayout();
            var router = new HavenInputRouter(page.SceneRoot);
            var editor = Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<Container>(),
                item => item.Name == "Data.Inspector.Body");
            var sqlInput = page.Route.SqlInput;
            Assert.Equal(HavenVisibility.Collapsed, page.Route.QueryPanel.GetValue(HavenProperties.Visibility));
            OpenSql(page, window, router);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            window.UpdateLayout();
            var before = $"Inspector bounds={editor.Bounds} ScrollY={editor.ScrollY} MaxScrollY={editor.MaxScrollY}.";
            Assert.Equal(HavenVisibility.Visible, page.Route.QueryPanel.GetValue(HavenProperties.Visibility));
            Assert.True(sqlInput.Bounds.Height > 0 && editor.Bounds.Height > 0, before);
            Assert.Equal(0, page.Route.Editor.ScrollY);
            var after = $"Editor bounds={editor.Bounds} ScrollY={editor.ScrollY} MaxScrollY={editor.MaxScrollY}; SqlInput bounds={sqlInput.Bounds}. Before: {before}";
            Assert.True(sqlInput.Bounds.Y >= editor.Bounds.Y && sqlInput.Bounds.Bottom <= editor.Bounds.Bottom,
                $"SQL editor not fully visible after opening the inspector. {after}");
            var runButton = page.Route.RunQueryButton;
            var runCentreY = runButton.Bounds.Y + runButton.Bounds.Height / 2;
            Assert.True(runCentreY > editor.Bounds.Y && runCentreY < editor.Bounds.Bottom,
                $"Run button centre outside editor viewport after scrolling to SQL. Editor={editor.Bounds} ScrollY={editor.ScrollY}; RunQueryButton={runButton.Bounds}. {after}");
            var scrollYBeforeRun = editor.ScrollY;
            Assert.True(runButton.KeyDown(new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None)));
            Assert.True(runButton.KeyUp(new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None)));
            await WaitUntilAsync(() => queries.Calls == 1);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            window.UpdateLayout();
            var results = page.Route.ResultsText;
            var runAfter = $"Editor bounds={editor.Bounds} ScrollY={editor.ScrollY} (before run {scrollYBeforeRun}) MaxScrollY={editor.MaxScrollY}; ResultsText bounds={results.Bounds} content='{results.Content}'";
            Assert.Contains("Ada", results.Content, StringComparison.Ordinal);
            Assert.True(editor.ScrollY > scrollYBeforeRun,
                $"Editor did not scroll to the new results after run. {runAfter}");
            Assert.True(results.Bounds.Y >= editor.Bounds.Y && results.Bounds.Bottom <= editor.Bounds.Bottom,
                $"Query results not fully scrolled into view after run. {runAfter}");
            await WaitUntilAsync(() => typeof(DataPage).GetField("_originalQueryInspector", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(page) is not null);
            var inspector = typeof(DataPage).GetField("_originalQueryInspector", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(page) as DataQueryResultsCuiWindow;
            if (inspector is not null) await inspector.CloseAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if (typeof(DataPage).GetField("_originalQueryWithInspector", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(page) is Task runTask)
                await runTask.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() =>
            {
                var runs = typeof(DataPage).GetField("_originalQueryRuns", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(page) as System.Collections.ICollection;
                var presentations = typeof(DataPage).GetField("_originalQueryPresentations", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(page) as System.Collections.ICollection;
                bool Settled(System.Collections.ICollection? tasks) => tasks is null || tasks.Cast<Task>().All(task => task.IsCompleted);
                return Settled(runs) && Settled(presentations);
            });
        }
        finally { window.Content = null; window.Close(); }
    }

    private static void OpenSql(DataPage page, Window window, HavenInputRouter router)
    {
        var direct = Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<HavenButton>(),
            button => button.Name == "Data.Toolbar.Sql");
        if (direct.GetValue(HavenProperties.Visibility) == HavenVisibility.Visible)
        {
            Click(router, direct);
            window.UpdateLayout();
        }
        else OpenCommand(page, window, router, "Tools", "SQL query");
    }

    private static void OpenCommand(DataPage page, Window window, HavenInputRouter router, string menu, string command)
    {
        Click(router, Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<HavenButton>(),
            button => button.Name == "Data.Toolbar.More"));
        window.UpdateLayout();
        ChooseMenuItem(page, window, router, menu);
        ChooseMenuItem(page, window, router, command);
    }

    private static void ChooseMenuItem(DataPage page, Window window, HavenInputRouter router, string label)
    {
        var popup = Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<PopupMenu>());
        Click(router, Assert.Single(popup.Card.Children.OfType<HavenButton>(), button => button.Content == label));
        window.UpdateLayout();
    }

    private static void Click(HavenInputRouter router, HavenElement element)
    {
        var point = new HavenPoint(element.Bounds.X + element.Bounds.Width / 2, element.Bounds.Y + element.Bounds.Height / 2);
        var hit = router.HitTest(point);
        Assert.True(ReferenceEquals(element, hit), $"Expected pointer hit {element.Name}, but hit {hit?.Name ?? "<none>"}. Target bounds: {element.Bounds}. Parent {element.Parent?.Name} bounds: {element.Parent?.Bounds}. Hit bounds: {hit?.Bounds}.");
        router.PointerPressed(point);
        Assert.True(router.PointerReleased(point));
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2);
        while (!predicate())
        {
            if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException("The focused Data page action did not complete.");
            await Task.Delay(10);
        }
    }

    private sealed class FakeDataRepository(params DataWorkbook[] workbooks) : IDataWorkbookRepository
    {
        private readonly List<DataWorkbook> _workbooks = [.. workbooks];
        public int SaveCalls { get; private set; }
        public DataWorkbook? LastSaved { get; private set; }
        public bool FailSaves { get; set; }

        public Task<IReadOnlyList<DataWorkbookSummary>> ListAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<DataWorkbookSummary> result = _workbooks.OrderByDescending(workbook => workbook.UpdatedAt)
                .Select(workbook => new DataWorkbookSummary(workbook.Id, workbook.Title, workbook.UpdatedAt, workbook.Version, workbook.Sheets.Count, workbook.Queries.Count, workbook.Recovery.RecoveredFromBackup)).ToArray();
            return Task.FromResult(result);
        }

        public Task<DataWorkbook?> LoadAsync(Guid workbookId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_workbooks.FirstOrDefault(workbook => workbook.Id == workbookId));
        }

        public Task<DataSaveResult> SaveAsync(DataWorkbook workbook, string reason, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailSaves) throw new IOException("Synthetic save failure");
            SaveCalls++; workbook.Normalize(); workbook.Version++; LastSaved = workbook;
            var index = _workbooks.FindIndex(item => item.Id == workbook.Id);
            if (index < 0) _workbooks.Add(workbook); else _workbooks[index] = workbook;
            var root = Path.Combine(Path.GetTempPath(), "data-fake");
            return Task.FromResult(new DataSaveResult(workbook.Id, workbook.Version, DateTimeOffset.UtcNow, Path.Combine(root, "current.json"), Path.Combine(root, "previous.json")));
        }

        public Task DeleteAsync(Guid workbookId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); _workbooks.RemoveAll(workbook => workbook.Id == workbookId); return Task.CompletedTask;
        }
    }

    private sealed class FakeDataFormats : IDataWorkbookFormatService
    {
        public IReadOnlyList<string> ImportExtensions { get; } = [".xlsx"];
        public IReadOnlyList<string> ExportExtensions { get; } = [".xlsx"];
        public string? LastExportPath { get; private set; }
        public DataWorkbook? LastExportedWorkbook { get; private set; }
        public DataWorkbook ImportedWorkbook { get; set; } = DataWorkbook.Create("Imported workbook");
        public Task<DataWorkbook> ImportAsync(string sourcePath, CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(ImportedWorkbook); }
        public Task<string> ExportAsync(DataWorkbook workbook, string destinationPath, CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); LastExportedWorkbook = workbook; LastExportPath = destinationPath; return Task.FromResult(destinationPath); }
    }

    private sealed class FakeDataQueries(DataQueryResult? result = null) : IDataWorkbookQueryService
    {
        private readonly DataQueryResult _result = result ?? new DataQueryResult([], [], false, "Fake preview");
        public int Calls { get; private set; }
        public string? LastSql { get; private set; }
        public Task<DataQueryResult> ExecuteReadOnlyAsync(DataWorkbook workbook, string sql, int maxRows, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++; LastSql = sql; return Task.FromResult(_result);
        }
    }
}
