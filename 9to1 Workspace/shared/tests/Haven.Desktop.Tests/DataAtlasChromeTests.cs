using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Views.Pages.Data;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Tests;

/// <summary>
/// Workbook commands (V8 s5.B.d.i–iv), responsive toolbar, anchored
/// formula editor with commit/cancel and function help, named ranges, and the
/// exact-action AI review. Interactions use the retained Haven buttons/inputs
/// through their ordinary KeyDown activation, as in DataChartInsertionTests.
/// </summary>
public sealed class DataAtlasChromeTests
{
    [AvaloniaFact]
    public void Workbook_commands_remain_available_through_the_toolbar_and_more_menu()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out _);
        page.InitializeAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();

        var menu = page.Route.MenuBar.DescendantsAndSelf().OfType<HavenButton>().ToArray();
        Assert.Equal(["Data.Menu.File", "Data.Grid.Undo", "Data.Grid.Redo"], menu.Select(button => button.Name));
        Assert.All(menu, button => Assert.False(string.IsNullOrWhiteSpace(button.Accessibility.AccessibleName)));

        var toolbar = page.Route.WorkbookToolbar.DescendantsAndSelf().Select(element => element.Name).ToArray();
        foreach (var command in new[] { "Data.Chart.Create", "Data.Toolbar.Functions", "Data.Toolbar.Filter",
                     "Data.Toolbar.Sql", "Data.Toolbar.Italic", "Data.Toolbar.Align", "Data.Toolbar.Size",
                     "Data.Toolbar.Font", "Data.Toolbar.More" })
            Assert.Contains(command, toolbar);
        Assert.Contains(page.SceneRoot.DescendantsAndSelf(), element => element.Name == "Data.Workbook.Share");
        Assert.Contains(page.SceneRoot.DescendantsAndSelf(), element => element.Name == "Data.Toolbar.ReviewAi");
        Assert.Equal(HavenLayout.Grid, page.Route.WorkbookToolbar.Layout);
        Assert.Equal(HavenLayout.Grid, page.Route.MenuBar.Layout);

        Activate(page, "Data.Toolbar.More");
        var popup = Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<PopupMenu>());
        var entries = popup.Card.Children.OfType<HavenButton>().Select(item => item.Content).ToArray();
        foreach (var label in new[] { "Edit", "Insert", "Format", "Data", "Tools", "View", "Help" })
            Assert.Contains(label, entries);
    }

    [AvaloniaFact]
    public async Task Chart_editor_opens_in_the_workbook_inspector()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out _);
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        Grid(page).SelectRange(0, 0, 2, 0);
        Activate(page, "Data.Chart.Create");
        var card = Element<Container>(page, "Data.Chart.Editor");
        Assert.Equal("Data.Inspector.Body", card.Parent?.Name);
        Assert.Equal(HavenVisibility.Visible, card.GetValue(HavenProperties.Visibility));
    }

    [AvaloniaFact]
    public async Task Formula_editor_tab_completion_and_token_chips_select_referenced_ranges()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out _);
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        Grid(page).SelectCell(1, 1);
        Activate(page, "Data.Toolbar.Functions");
        var input = Field(page, "Data.FormulaEditor.Input");

        input.Text = "=SU";
        input.PlaceCaretAtEnd();
        Assert.True(page.TryCompleteFunctionWithTab());
        Assert.Equal("=SUM(", input.Text);

        // Already-completed function name passes Tab through to focus movement.
        Assert.False(page.TryCompleteFunctionWithTab());

        input.Text = "=I";
        input.PlaceCaretAtEnd();
        Assert.True(page.TryCompleteFunctionWithTab());
        Assert.Equal("=I", input.Text);
        Assert.Contains("IFERROR", Element<HavenText>(page, "Data.FormulaEditor.Help").Content, StringComparison.Ordinal);

        input.Text = "=SUM(A1:A2)+B3";
        input.PlaceCaretAtEnd();
        var chip0 = Command(page, "Data.FormulaEditor.Token.0");
        var chip1 = Command(page, "Data.FormulaEditor.Token.1");
        Assert.Contains("A1", chip0.Content?.ToString(), StringComparison.Ordinal);
        Assert.Contains("B3", chip1.Content?.ToString(), StringComparison.Ordinal);
        PressEnter(chip0);
        var selection = Grid(page).Selection;
        Assert.Equal(0, selection.StartRow);
        Assert.Equal(1, selection.EndRow);
        Assert.Equal(0, selection.StartColumn);
        Assert.Equal(0, selection.EndColumn);
    }

    [AvaloniaFact]
    public async Task Save_as_managed_copy_writes_destination_file_and_reimports()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out var repository);
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        var destination = Path.Combine(Path.GetTempPath(), $"data-saveas-{Guid.NewGuid():N}", "copy-test.9to1d");
        try
        {
            Assert.True(await page.SaveAsManagedCopyAsync(destination, TestContext.Current.CancellationToken));
            Assert.True(File.Exists(destination));
            Assert.Contains("copy-test", await File.ReadAllTextAsync(destination, TestContext.Current.CancellationToken), StringComparison.Ordinal);
            Assert.Equal(2, (await repository.ListAsync(TestContext.Current.CancellationToken)).Count);

            Assert.True(await page.ImportFromPathAsync(destination, TestContext.Current.CancellationToken));
            Assert.Equal("copy-test (import)", page.Workbook!.Title);
            Assert.NotEqual(workbook.Id, page.Workbook.Id);
            Assert.Equal(3, (await repository.ListAsync(TestContext.Current.CancellationToken)).Count);
            Assert.Equal("2", page.Workbook.Sheets[0].GetCell(0, 0)?.Value);
        }
        finally
        {
            var directory = Path.GetDirectoryName(destination);
            if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task Ai_review_execution_is_refused_when_checkpoint_save_fails()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out var repository);
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        var sheet = workbook.Sheets[0];
        page.Route.CellValueInput.Text = "99";
        Assert.True(page.IsDirty);

        Grid(page).SelectCell(2, 0);
        Activate(page, "Data.Toolbar.ReviewAi");
        Field(page, "Data.AiReview.ProposedValue").Text = "new";
        Activate(page, "Data.AiReview.Approve");
        repository.FailSaves = true;
        Activate(page, "Data.AiReview.Execute");
        await WaitUntilAsync(() => Element<HavenText>(page, "Data.AiReview.Status").Content.Contains("checkpoint", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("old", sheet.GetCell(2, 0)?.Value);
    }

    [AvaloniaFact]
    public async Task File_menu_save_item_dispatches_a_real_save()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out var repository);
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        page.Route.CellValueInput.Text = "edited in menu test";
        Assert.True(page.IsDirty);

        Activate(page, "Data.Menu.File");
        var saveItem = Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<HavenButton>(),
            button => button.Content?.ToString() == "Save workbook");
        PressEnter(saveItem);
        await WaitUntilAsync(() => !page.IsDirty);

        Assert.Equal(1, repository.SaveCalls);
        Assert.Equal("edited in menu test", repository.LastSaved?.Sheets[0].GetCell(0, 0)?.Value);
    }

    [AvaloniaFact]
    public async Task Formula_editor_commit_applies_to_pinned_cell_and_cancel_leaves_it_unchanged()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out _);
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        var surface = Grid(page);
        var sheet = workbook.Sheets[0];

        surface.SelectCell(1, 1);
        Activate(page, "Data.Toolbar.Functions");
        Assert.Equal(HavenVisibility.Visible, Element<Container>(page, "Data.FormulaEditor").GetValue(HavenProperties.Visibility));
        Assert.Equal("B2", Element<HavenText>(page, "Data.FormulaEditor.Target").Content);

        Field(page, "Data.FormulaEditor.Input").Text = "=SUM(A1:A2)";
        var help = Element<HavenText>(page, "Data.FormulaEditor.Help").Content;
        Assert.Contains("SUM", help, StringComparison.Ordinal);
        Assert.Contains("Tab to complete", help, StringComparison.Ordinal);
        Assert.Contains("A1:A2", help, StringComparison.Ordinal);

        Activate(page, "Data.FormulaEditor.Commit");
        Assert.Equal("=SUM(A1:A2)", sheet.GetCell(1, 1)?.Formula);
        Assert.Equal("5", sheet.GetCell(1, 1)?.Value);
        Assert.Equal(HavenVisibility.Collapsed, Element<Container>(page, "Data.FormulaEditor").GetValue(HavenProperties.Visibility));

        surface = Grid(page);
        surface.SelectCell(0, 1);
        Activate(page, "Data.Toolbar.Functions");
        Activate(page, "Data.FormulaEditor.Insert.SUM");
        Assert.StartsWith("=SUM(", Field(page, "Data.FormulaEditor.Input").Text, StringComparison.Ordinal);
        Field(page, "Data.FormulaEditor.Input").Text = "=SUM(A1:A9)";
        Activate(page, "Data.FormulaEditor.Cancel");
        Assert.Equal(string.Empty, sheet.GetCell(0, 1)?.Formula ?? string.Empty);
        Assert.Equal(HavenVisibility.Collapsed, Element<Container>(page, "Data.FormulaEditor").GetValue(HavenProperties.Visibility));
    }

    [AvaloniaFact]
    public async Task Named_ranges_create_navigate_and_delete_round_trip_through_undo()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out _);
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        var surface = Grid(page);

        surface.SelectRange(0, 0, 1, 0);
        Field(page, "Data.NamedRanges.Name").Text = "Inputs";
        Activate(page, "Data.NamedRanges.Create");
        var range = Assert.Single(page.Workbook!.NamedRanges);
        Assert.Equal("Inputs", range.Name);
        Assert.Equal("'Sheet 1'!$A$1:$A$2", range.RefersTo);

        surface = Grid(page);
        surface.SelectCell(4, 3);
        Activate(page, "Data.NamedRanges.Open.Inputs");
        var selection = Grid(page).Selection;
        Assert.Equal(0, selection.StartRow);
        Assert.Equal(1, selection.EndRow);
        Assert.Equal(0, selection.StartColumn);
        Assert.Equal(0, selection.EndColumn);

        Activate(page, "Data.NamedRanges.Delete.Inputs");
        Assert.Empty(page.Workbook!.NamedRanges);

        Activate(page, "Data.Grid.Undo");
        Assert.Single(page.Workbook!.NamedRanges);
    }

    [AvaloniaFact]
    public async Task Ai_review_reject_leaves_data_and_approve_then_execute_applies_exactly()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out _);
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        var sheet = workbook.Sheets[0];
        Assert.Equal("old", sheet.GetCell(2, 0)?.Value);

        Grid(page).SelectCell(2, 0);
        Activate(page, "Data.Toolbar.ReviewAi");
        Assert.Equal(HavenVisibility.Visible, Element<Container>(page, "Data.AiReview").GetValue(HavenProperties.Visibility));
        Assert.Contains("Sheet 1!A3 = old", Element<HavenText>(page, "Data.AiReview.Diff").Content, StringComparison.Ordinal);
        Assert.Contains("Write access", Element<HavenText>(page, "Data.AiReview.Target").Content, StringComparison.Ordinal);

        Field(page, "Data.AiReview.ProposedValue").Text = "new";
        Assert.Contains("Sheet 1!A3 = new", Element<HavenText>(page, "Data.AiReview.Diff").Content, StringComparison.Ordinal);
        Assert.Equal("Approve 1-cell update", Command(page, "Data.AiReview.Approve").Content?.ToString());

        Activate(page, "Data.AiReview.Reject");
        Assert.Equal("old", sheet.GetCell(2, 0)?.Value);
        Assert.Equal(HavenVisibility.Collapsed, Element<Container>(page, "Data.AiReview").GetValue(HavenProperties.Visibility));

        Grid(page).SelectCell(2, 0);
        Activate(page, "Data.Toolbar.ReviewAi");
        Field(page, "Data.AiReview.ProposedValue").Text = "new";
        Activate(page, "Data.AiReview.Approve");
        Assert.Equal("old", sheet.GetCell(2, 0)?.Value);
        Assert.Contains("not executed", Element<HavenText>(page, "Data.AiReview.Status").Content, StringComparison.OrdinalIgnoreCase);
        Assert.True(Command(page, "Data.AiReview.Execute").GetValue(HavenProperties.Enabled));

        Activate(page, "Data.AiReview.Execute");
        Assert.Equal("new", sheet.GetCell(2, 0)?.Value);
        Assert.Contains("Applied 1 reviewed cell change", Element<HavenText>(page, "Data.AiReview.Status").Content, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Chart_surface_reads_live_values_from_the_bound_source_range()
    {
        var sheet = DataSheet.Create(0, "Sales");
        sheet.SetCell(0, 0, "Day"); sheet.SetCell(0, 1, "Revenue");
        sheet.SetCell(1, 0, "Mon"); sheet.SetCell(1, 1, "10", kind: DataCellKind.Number);
        sheet.SetCell(2, 0, "Tue"); sheet.SetCell(2, 1, "20", kind: DataCellKind.Number);
        var chart = new DataChartDefinition
        {
            SheetId = sheet.Id, Title = "Weekly", SourceRange = new DataCellRange { StartRow = 0, EndRow = 2, StartColumn = 0, EndColumn = 1 },
            FirstRowIsHeaders = true, CategoryColumn = 0, SeriesColumns = [1], SeriesColours = ["#3a9b76"]
        };
        var surface = new DataChartSurface(sheet, chart);
        Assert.Equal(new double[] { 10, 20 }, Assert.Single(surface.SnapshotSeriesValues()));

        sheet.SetCell(2, 1, "25", kind: DataCellKind.Number);
        surface.Update(sheet, chart);
        Assert.Equal(new double[] { 10, 25 }, Assert.Single(surface.SnapshotSeriesValues()));
    }

    private static DataWorkbook CreateWorkbook()
    {
        var workbook = DataWorkbook.Create("Atlas chrome");
        var sheet = workbook.Sheets[0];
        sheet.SetCell(0, 0, "2", kind: DataCellKind.Number);
        sheet.SetCell(1, 0, "3", kind: DataCellKind.Number);
        // A3 holds the text cell used by the AI-review journey.
        sheet.SetCell(2, 0, "old", kind: DataCellKind.Text);
        return workbook;
    }

    [AvaloniaFact]
    public async Task Agent_proposal_fills_the_reviewed_target_without_executing()
    {
        var workbook = CreateWorkbook();
        var agent = new FakeAgentProposals("from-agent");
        using var page = CreatePage(workbook, out _, agent);
        await page.InitializeAsync(TestContext.Current.CancellationToken);
        var sheet = workbook.Sheets[0];

        Grid(page).SelectCell(2, 0);
        Activate(page, "Data.Toolbar.ReviewAi");
        Field(page, "Data.AiReview.Instruction").Text = "Rename the category";
        Activate(page, "Data.AiReview.ProposeWithAgent");
        await WaitUntilAsync(() => Field(page, "Data.AiReview.ProposedValue").Text == "from-agent");

        Assert.Equal("Rename the category", agent.LastRequest?.Instruction);
        Assert.Equal("A3", agent.LastRequest?.Address);
        Assert.Equal("old", agent.LastRequest?.CurrentValue);
        Assert.Contains("Sheet 1!A3 = from-agent", Element<HavenText>(page, "Data.AiReview.Diff").Content, StringComparison.Ordinal);
        Assert.Contains("fake-model", page.Route.StatusText.Content, StringComparison.Ordinal);
        Assert.Equal("old", sheet.GetCell(2, 0)?.Value);
    }

    [AvaloniaFact]
    public async Task Agent_proposal_without_a_connected_provider_explains_itself()
    {
        var workbook = CreateWorkbook();
        using var page = CreatePage(workbook, out _);
        await page.InitializeAsync(TestContext.Current.CancellationToken);

        Grid(page).SelectCell(2, 0);
        Activate(page, "Data.Toolbar.ReviewAi");
        Field(page, "Data.AiReview.Instruction").Text = "Rename the category";
        Activate(page, "Data.AiReview.ProposeWithAgent");
        Assert.Contains("not connected in this host", page.Route.StatusText.Content, StringComparison.Ordinal);
        Assert.Equal("old", workbook.Sheets[0].GetCell(2, 0)?.Value);
    }

    [Fact]
    public async Task Agent_proposal_adapter_falls_through_failed_models_to_a_working_one()
    {
        var client = new FakeModelClient(
            models: [Descriptor("broken-model"), Descriptor("good-model")],
            responses: new Dictionary<string, Func<Task<string>>>
            {
                ["broken-model"] = () => Task.FromException<string>(new InvalidOperationException("device unavailable")),
                ["good-model"] = () => Task.FromResult("{\"value\":\"Field equipment\"}"),
            });
        var source = new DataAgentProposalSource(client);
        var result = await source.ProposeAsync(new DataAgentProposalRequest(
            "Rename category", Guid.NewGuid(), "Workbook", Guid.NewGuid(), "Sheet 1", 2, 0, "A3", "old", string.Empty),
            TestContext.Current.CancellationToken);
        Assert.True(result.Supported);
        Assert.Equal("Field equipment", result.ProposedText);
        Assert.Contains("good-model", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agent_proposal_adapter_reports_honestly_when_every_model_fails()
    {
        var client = new FakeModelClient(
            models: [Descriptor("only-model")],
            responses: new Dictionary<string, Func<Task<string>>>
            {
                ["only-model"] = () => Task.FromException<string>(new IOException("socket gone")),
            });
        var source = new DataAgentProposalSource(client);
        var result = await source.ProposeAsync(new DataAgentProposalRequest(
            "Rename category", Guid.NewGuid(), "Workbook", Guid.NewGuid(), "Sheet 1", 2, 0, "A3", "old", string.Empty),
            TestContext.Current.CancellationToken);
        Assert.False(result.Supported);
        Assert.Null(result.ProposedText);
        Assert.Contains("only-model", result.Message, StringComparison.Ordinal);
        Assert.Contains("socket gone", result.Message, StringComparison.Ordinal);
    }

    private static ModelDescriptor Descriptor(string name) =>
        new(name, 0, "test", "0", "test", new HashSet<ToolCapability>(), DateTimeOffset.UtcNow);

    private sealed class FakeModelClient(
        IReadOnlyList<ModelDescriptor> models,
        IReadOnlyDictionary<string, Func<Task<string>>> responses) : IProviderModelClient
    {
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) => Task.FromResult(models);
        public IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken) =>
            responses.TryGetValue(request.Model, out var respond)
                ? respond()
                : Task.FromException<string>(new InvalidOperationException("unknown model"));
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static DataPage CreatePage(DataWorkbook workbook, out MemoryRepository repository, IDataAgentProposalSource? agentProposals = null)
    {
        repository = new MemoryRepository(workbook);
        return new DataPage(new HavenEventBus(), repository, new UnusedFormats(), new UnusedQueries(), null, null, null, agentProposals);
    }

    private sealed class FakeAgentProposals(string proposed) : IDataAgentProposalSource
    {
        public DataAgentProposalRequest? LastRequest { get; private set; }
        public Task<DataAgentProposalResult> ProposeAsync(DataAgentProposalRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(new DataAgentProposalResult(true, proposed, "Agent proposal from fake-model. Review the exact change below before approving."));
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(3);
        while (!predicate())
        {
            if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException("The Data Atlas chrome action did not complete.");
            await Task.Delay(10);
        }
    }

    private static T Element<T>(DataPage page, string name) where T : HavenElement =>
        Assert.IsType<T>(Assert.Single(page.SceneRoot.DescendantsAndSelf(), element => element.Name == name));
    private static Input Field(DataPage page, string name) => Element<Input>(page, name);
    private static HavenButton Command(DataPage page, string name) => Element<HavenButton>(page, name);
    private static DataSpreadsheetSurface Grid(DataPage page) => Assert.Single(page.Route.GridHost.Children.OfType<DataSpreadsheetSurface>());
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
        public int SaveCalls { get; private set; }
        public DataWorkbook? LastSaved { get; private set; }
        public bool FailSaves { get; set; }
        public Task<IReadOnlyList<DataWorkbookSummary>> ListAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<DataWorkbookSummary> result = _workbooks.Select(workbook => new DataWorkbookSummary(workbook.Id, workbook.Title, workbook.UpdatedAt,
                workbook.Version, workbook.Sheets.Count, workbook.Queries.Count, workbook.Recovery.RecoveredFromBackup)).ToArray();
            return Task.FromResult(result);
        }
        public Task<DataWorkbook?> LoadAsync(Guid workbookId, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(_workbooks.FirstOrDefault(workbook => workbook.Id == workbookId)); }
        public Task<DataSaveResult> SaveAsync(DataWorkbook workbook, string reason, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailSaves) throw new IOException("Synthetic save failure");
            SaveCalls++;
            workbook.Version++;
            LastSaved = workbook;
            if (!_workbooks.Contains(workbook)) _workbooks.Add(workbook);
            return Task.FromResult(new DataSaveResult(workbook.Id, workbook.Version, DateTimeOffset.UtcNow, "current.json", "previous.json"));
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
