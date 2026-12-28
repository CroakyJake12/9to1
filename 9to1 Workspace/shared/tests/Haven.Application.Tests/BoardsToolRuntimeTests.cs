using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Application.Tests;

public sealed class BoardsToolRuntimeTests
{
    [Fact]
    public async Task CreateAddPageAddBlockAndReadNotebook_RoundTripsThroughBoardsService()
    {
        var fake = new FakeBoardsWorkspaceService();
        var runtime = new BoardsToolRuntime(fake);

        var created = await runtime.ExecuteAsync(Call(BoardsToolRuntime.CreateNotebookTool,
            new { title = "Sprint Plan", initial_text = "Initial scope" }), CancellationToken.None);
        Assert.True(created.Activity.Succeeded);
        Assert.Contains("Sprint Plan", created.Output);

        var listed = await runtime.ExecuteAsync(Call(BoardsToolRuntime.ListNotebooksTool, new { }), CancellationToken.None);
        Assert.True(listed.Activity.Succeeded);
        Assert.Contains("Sprint Plan", listed.Output);

        var notebookId = fake.Notebooks.Single().Id.ToString();
        var addedPage = await runtime.ExecuteAsync(Call(BoardsToolRuntime.AddPageTool,
            new { notebook_id = notebookId, title = "Bug Triage", initial_text = "Fix chat tools" }), CancellationToken.None);
        Assert.True(addedPage.Activity.Succeeded);
        Assert.Contains("Bug Triage", addedPage.Output);

        var pageId = fake.Notebooks.Single().Sections[0].Pages.Last().Id.ToString();
        var addedBlock = await runtime.ExecuteAsync(Call(BoardsToolRuntime.AddBlockTool,
            new { notebook_id = notebookId, page_id = pageId, kind = "heading", text = "P0 Blockers" }), CancellationToken.None);
        Assert.True(addedBlock.Activity.Succeeded);

        var read = await runtime.ExecuteAsync(Call(BoardsToolRuntime.ReadNotebookTool,
            new { title = "Sprint Plan" }), CancellationToken.None);
        Assert.True(read.Activity.Succeeded);
        Assert.Contains("Initial scope", read.Output);
        Assert.Contains("Bug Triage", read.Output);
        Assert.Contains("Fix chat tools", read.Output);
        Assert.Contains("[Heading] P0 Blockers", read.Output);
        Assert.True(fake.SaveCount >= 3);
    }

    [Fact]
    public void BoardsRiskClassification_SeparatesReadOnlyFromMutations()
    {
        Assert.Equal(CapabilityRiskClass.ReadOnly,
            ConversationApprovalPolicyService.Risk(ToolRuntimeKind.Boards, BoardsToolRuntime.ListNotebooksTool));
        Assert.Equal(CapabilityRiskClass.ReadOnly,
            ConversationApprovalPolicyService.Risk(ToolRuntimeKind.Boards, BoardsToolRuntime.ReadNotebookTool));
        Assert.Equal(CapabilityRiskClass.Consequential,
            ConversationApprovalPolicyService.Risk(ToolRuntimeKind.Boards, BoardsToolRuntime.CreateNotebookTool));
        Assert.Equal(CapabilityRiskClass.Consequential,
            ConversationApprovalPolicyService.Risk(ToolRuntimeKind.Boards, BoardsToolRuntime.AddPageTool));
        Assert.Equal(CapabilityRiskClass.Consequential,
            ConversationApprovalPolicyService.Risk(ToolRuntimeKind.Boards, BoardsToolRuntime.AddBlockTool));
    }

    [Fact]
    public void ToolAvailability_AdvertisesAutoSafeRunCommand_AndNativeBoardsWhenEnabled()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "haven-tool-avail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var plan = ToolAvailabilityPlanner.Default.Create(
                new ToolAvailabilityContext(
                    HavenMode.Tasks, tempRoot, [],
                    PermissionMode.AutoSafe, PermissionMode.AutoSafe, PermissionMode.Ask,
                    IsWindowsHost: false, BrowserHostAvailable: false,
                    BrowserInteractiveHostAvailable: false, AutomationHostAvailable: false)
                { BoardsAvailable = true },
                new ToolDefinitionSources([new OllamaToolDefinition("run_command", "Run command", new Dictionary<string, object>(), ["command"])], [], [], [], [], []));

            Assert.Contains(plan.Definitions, d => d.Name == "run_command");
            Assert.Contains(plan.Definitions, d => d.Name == BoardsToolRuntime.ListNotebooksTool);
            Assert.Contains(plan.Definitions, d => d.Name == BoardsToolRuntime.CreateNotebookTool);
            Assert.True(plan.TryGetRuntime(BoardsToolRuntime.ReadNotebookTool, out var runtime));
            Assert.Equal(ToolRuntimeKind.Boards, runtime);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static OllamaToolCall Call(string name, object args)
    {
        var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(args));
        foreach (var prop in doc.RootElement.EnumerateObject())
            dict[prop.Name] = prop.Value.Clone();
        return new OllamaToolCall(name, dict, Guid.NewGuid().ToString("N"));
    }

    private sealed class FakeBoardsWorkspaceService : IBoardsWorkspaceService
    {
        public List<NotesDocument> Notebooks { get; } = [];
        public int SaveCount { get; private set; }

        public Task<IReadOnlyList<NotesDocumentSummary>> ListNotebooksAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<NotesDocumentSummary>>(Notebooks.Select(n =>
                new NotesDocumentSummary(n.Id, n.Title, n.UpdatedAt, n.Version, n.Sections.Count,
                    n.Sections.SelectMany(s => s.Pages).Sum(p => p.Blocks.Count), 10, false)).ToArray());

        public Task<IReadOnlyList<NotesDocumentSummary>> ListDeletedNotebooksAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<NotesDocumentSummary>>([]);

        public Task<NotesDocument> CreateNotebookAsync(string title, CancellationToken cancellationToken)
        {
            var doc = new NotesDocument { Title = title };
            Notebooks.Add(doc);
            return Task.FromResult(doc);
        }

        public Task<NotesDocument?> OpenNotebookAsync(Guid notebookId, CancellationToken cancellationToken) =>
            Task.FromResult(Notebooks.FirstOrDefault(n => n.Id == notebookId));

        public Task<bool> DeleteNotebookAsync(Guid notebookId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<bool> RestoreNotebookAsync(Guid notebookId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task SaveAsync(NotesDocument notebook, string reason, CancellationToken cancellationToken) { SaveCount++; return Task.CompletedTask; }
        public Task RenameNotebookAsync(NotesDocument notebook, string title, CancellationToken cancellationToken) { notebook.Title = title; return Task.CompletedTask; }
        public NotesSection AddSection(NotesDocument notebook, string? title = null) { var s = new NotesSection { Title = title ?? "Section" }; notebook.Sections.Add(s); return s; }
        public NotesPage AddPage(NotesDocument notebook, Guid sectionId, string? title = null)
        {
            var section = notebook.Sections.First(s => s.Id == sectionId);
            var page = new NotesPage { Title = title ?? "Page" };
            section.Pages.Add(page);
            return page;
        }
        public NotesBlock AddBlock(NotesDocument notebook, Guid pageId, NotesBlockKind kind, string? text = null)
        {
            var page = notebook.Sections.SelectMany(s => s.Pages).First(p => p.Id == pageId);
            var block = new NotesBlock { Kind = kind, PlainText = text ?? string.Empty };
            page.Blocks.Add(block);
            return block;
        }
        public void MoveSection(NotesDocument notebook, Guid sectionId, int targetIndex) { }
        public void MovePage(NotesDocument notebook, Guid pageId, Guid targetSectionId, int targetIndex) { }
        public IReadOnlyList<BoardsPageHierarchyItem> ListPageHierarchy(NotesDocument notebook, bool includeDeleted = false) => [];
        public NotesPage AddChildPage(NotesDocument notebook, Guid parentPageId, string? title = null) => throw new NotImplementedException();
        public void SetPageParent(NotesDocument notebook, Guid pageId, Guid? parentPageId) { }
        public void MovePageWithinParent(NotesDocument notebook, Guid pageId, int direction) { }
        public void MoveBlock(NotesDocument notebook, Guid pageId, Guid blockId, int targetIndex) { }
        public bool RenamePage(NotesDocument notebook, Guid pageId, string? title) => false;
        public bool DeletePage(NotesDocument notebook, Guid pageId) => false;
        public bool RestorePage(NotesDocument notebook, Guid pageId) => false;
        public IReadOnlyList<NotesPage> ListDeletedPages(NotesDocument notebook) => [];
        public BoardsPageEditMode GetEditMode(NotesDocument notebook, Guid pageId) => BoardsPageEditMode.Edit;
        public void SetEditMode(NotesDocument notebook, Guid pageId, BoardsPageEditMode mode) { }
        public BoardsPageLayoutMode GetLayoutMode(NotesDocument notebook, Guid pageId) => BoardsPageLayoutMode.Unlocked;
        public void SetLayoutMode(NotesDocument notebook, Guid pageId, BoardsPageLayoutMode mode) { }
        public bool UpdateListItem(NotesDocument notebook, Guid pageId, Guid blockId, Guid itemId, string? text = null, bool? isChecked = null) => false;
        public bool UpdateTableCell(NotesDocument notebook, Guid pageId, Guid blockId, Guid cellId, string? text) => false;
        public bool IsPinned(NotesDocument notebook) => false;
        public void SetPinned(NotesDocument notebook, bool pinned) { }
        public NotesCanvasObject AddCanvasObject(NotesDocument notebook, Guid pageId, NotesCanvasObjectKind kind, string? text, double x, double y, double width = 260, double height = 160) => throw new NotImplementedException();
        public bool MoveCanvasObject(NotesDocument notebook, Guid pageId, Guid objectId, double x, double y) => false;
        public bool ResizeCanvasObject(NotesDocument notebook, Guid pageId, Guid objectId, double width, double height) => false;
        public bool UpdateCanvasObjectText(NotesDocument notebook, Guid pageId, Guid objectId, string? text) => false;
        public Task<NotesBlock> AttachAsync(NotesDocument notebook, Guid pageId, string sourcePath, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<BoardsAttachmentResolution> ResolveAttachmentAsync(NotesMediaData media, CancellationToken cancellationToken) => throw new NotImplementedException();
        public bool UpdateComponentSource(NotesDocument notebook, Guid componentId, Action<BoardsLiveComponentSource> update) => false;
        public IReadOnlyList<BoardsLiveComponentPlacement> GetPlacements(NotesDocument notebook) => [];
        public BoardsLiveComponent AddComponent(NotesDocument notebook, NotesPage page, BoardsLiveComponentKind kind) => throw new NotImplementedException();
        public BoardsLiveComponentPlacement PlaceComponent(NotesDocument notebook, NotesPage page, Guid componentId) => throw new NotImplementedException();
        public bool UpdateComponentItem(NotesDocument notebook, Guid componentId, Guid itemId, Action<BoardsLiveComponentItem> update) => false;
        public IReadOnlyList<BoardsLiveComponent> GetComponents(NotesDocument notebook) => [];
    }
}
