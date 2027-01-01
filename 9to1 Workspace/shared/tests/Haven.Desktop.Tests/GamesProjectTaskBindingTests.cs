using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Application.Games;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Tests;

/// <summary>Real metadata persistence and source-context tests. These do not submit a
/// provider request or claim that a deterministic fixture is a production agent.</summary>
public sealed class GamesProjectTaskBindingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Context_checks_exact_UTF8_and_BOM_hash_without_copying_source_into_prompt(bool bom)
    {
        using var project = new GamesProjectTaskTestProject();
        var selection = project.Selection("// private source λ\r\npublic class Logic { }\n", bom);
        GamesProjectTaskContext.Validate(selection);
        var instruction = GamesProjectTaskContext.BuildInstruction(new(selection, LocalModel(), "Explain the selected script."));
        Assert.Contains(selection.Source.Sha256, instruction, StringComparison.Ordinal);
        Assert.Contains("scripts/Logic.cs", instruction, StringComparison.Ordinal);
        Assert.DoesNotContain(selection.Source.Text, instruction, StringComparison.Ordinal);
        Assert.Contains("existing explicit review/permission", instruction, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => GamesProjectTaskContext.Validate(selection with
        { Source = selection.Source with { Text = selection.Source.Text + "# changed\n" } }));
        Assert.Throws<InvalidDataException>(() => GamesProjectTaskContext.Validate(selection with
        { Source = selection.Source with { Utf8Bom = !bom } }));
        Assert.Throws<NotSupportedException>(() => GamesProjectTaskContext.BuildInstruction(
            new(selection, LocalModel() with { IsLocal = false }, "Explain the selected script.")));
    }

    [Fact]
    public void Invalidated_or_consumed_selection_cannot_enter_a_later_original_producer()
    {
        var stale = new GamesProjectTaskSelectionFence();
        stale.Invalidate();
        Assert.False(stale.IsPending);
        Assert.Throws<InvalidOperationException>(stale.EnterOriginalProducer);
        var admitted = new GamesProjectTaskSelectionFence();
        admitted.EnterOriginalProducer();
        admitted.Invalidate(); // Cannot turn actual producer entry back into a queued request.
        Assert.False(admitted.IsPending);
        Assert.Throws<InvalidOperationException>(admitted.EnterOriginalProducer);
    }

    [Fact]
    public async Task Exact_saved_project_reuses_one_real_SQLite_container_without_source_writes()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(token);
        var binding = new GamesProjectTaskContainerBinding(store.Rows);
        var before = File.ReadAllBytes(store.Project.SourcePath);
        var first = await binding.GetOrCreateAsync(store.Resolved, Admit, token);
        var second = await new GamesProjectTaskContainerBinding(store.Rows).GetOrCreateAsync(store.Resolved, Admit, token);
        Assert.Equal(first, second);
        Assert.Equal(first, Assert.Single(await store.Rows.GetByModeAsync(HavenMode.Tasks, token)));
        Assert.Equal(JsonSerializer.Serialize(store.Resolved.Reference), first.Context);
        Assert.Equal(store.Project.Root, first.RootPath);
        Assert.Equal(before, File.ReadAllBytes(store.Project.SourcePath));
        Assert.Equal(0L, await store.CountConversationsAsync(token));
    }

    [Fact]
    public async Task Two_binders_over_the_same_original_repository_serialize_initial_container_creation()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(token);
        var rows = new InterceptedContainers(store.Rows) { HoldFirstWrite = true };
        var first = new GamesProjectTaskContainerBinding(rows).GetOrCreateAsync(store.Resolved, Admit, token);
        Task<ContainerDefinition>? second = null;
        try
        {
            await rows.WriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            second = new GamesProjectTaskContainerBinding(rows).GetOrCreateAsync(store.Resolved, Admit, token);
            Assert.False(second.IsCompleted);
            Assert.Equal(1, rows.WriteCalls);
        }
        finally
        {
            rows.ReleaseWrite.TrySetResult();
            _ = await Record.ExceptionAsync(() => first.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
            if (second is not null)
                _ = await Record.ExceptionAsync(() => second.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
        }
        var a = await first;
        var b = await (second ?? throw new InvalidOperationException("The second binding was not started."));
        Assert.Equal(a, b);
        Assert.Equal(1, rows.WriteCalls);
        Assert.Equal(a, Assert.Single(await store.Rows.GetByModeAsync(HavenMode.Tasks, token)));
    }

    [Fact]
    public async Task Uncertain_write_reconciles_the_original_container_ID_without_rewrite_or_replacement()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(token);
        var rows = new InterceptedContainers(store.Rows) { FailAfterFirstCommit = true };
        var binding = new GamesProjectTaskContainerBinding(rows);
        await Assert.ThrowsAsync<IOException>(() => binding.GetOrCreateAsync(store.Resolved, Admit, token));
        var committed = Assert.Single(await store.Rows.GetByModeAsync(HavenMode.Tasks, token));
        var recovered = await new GamesProjectTaskContainerBinding(rows).GetOrCreateAsync(store.Resolved, Admit, token);
        Assert.Equal(committed, recovered);
        Assert.Equal(1, rows.WriteCalls);
        Assert.Equal(committed, Assert.Single(await store.Rows.GetByModeAsync(HavenMode.Tasks, token)));
    }

    [Fact]
    public async Task Changed_uncertain_receipt_is_refused_without_overwriting_the_users_container()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(token);
        var rows = new InterceptedContainers(store.Rows) { FailAfterFirstCommit = true };
        var binding = new GamesProjectTaskContainerBinding(rows);
        await Assert.ThrowsAsync<IOException>(() => binding.GetOrCreateAsync(store.Resolved, Admit, token));
        var committed = Assert.Single(await store.Rows.GetByModeAsync(HavenMode.Tasks, token));
        var edited = committed with { Instructions = "A real subsequent user instruction." };
        await store.Rows.UpsertAsync(edited, token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => binding.GetOrCreateAsync(store.Resolved, Admit, token));
        Assert.Equal(1, rows.WriteCalls);
        Assert.Equal(edited, Assert.Single(await store.Rows.GetByModeAsync(HavenMode.Tasks, token)));
    }

    [Fact]
    public async Task Ambiguous_existing_containers_are_not_replaced_or_silently_selected()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(token);
        var binding = new GamesProjectTaskContainerBinding(store.Rows);
        var first = await binding.GetOrCreateAsync(store.Resolved, Admit, token);
        var second = first with { Id = Guid.NewGuid(), Name = "User-created second metadata container" };
        await store.Rows.UpsertAsync(second, token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => binding.GetOrCreateAsync(store.Resolved, Admit, token));
        Assert.Equal(new[] { first.Id, second.Id }.Order(),
            (await store.Rows.GetByModeAsync(HavenMode.Tasks, token)).Select(row => row.Id).Order());
    }

    [Fact]
    public async Task Actor_revocation_at_final_metadata_admission_prevents_the_real_repository_write()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(token);
        var rows = new InterceptedContainers(store.Rows);
        var admissions = 0;
        Task AdmitOnceMore(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (++admissions == 3) throw new UnauthorizedAccessException("Original profile changed.");
            return Task.CompletedTask;
        }
        var binding = new GamesProjectTaskContainerBinding(rows);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => binding.GetOrCreateAsync(store.Resolved, AdmitOnceMore, token));
        Assert.Equal(0, rows.WriteCalls);
        Assert.Empty(await store.Rows.GetByModeAsync(HavenMode.Tasks, token));
        Assert.Equal("public class Logic { }\n", File.ReadAllText(store.Project.SourcePath));
    }

    private static Task Admit(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }

    internal static ProviderModelDescriptor LocalModel() => new("configured-fixture", true,
        new ModelDescriptor("fixture-model", 0, "test", "", "", new HashSet<ToolCapability>(), DateTimeOffset.UnixEpoch));

    private sealed class InterceptedContainers(IContainerRepository inner) : IContainerRepository
    {
        internal bool HoldFirstWrite, FailAfterFirstCommit;
        internal int WriteCalls;
        internal readonly TaskCompletionSource WriteEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<ContainerDefinition>> GetByModeAsync(HavenMode mode, CancellationToken token) => inner.GetByModeAsync(mode, token);
        public Task<IReadOnlyList<ContainerDefinition>> GetArchivedByModeAsync(HavenMode mode, int limit, CancellationToken token)
            => inner.GetArchivedByModeAsync(mode, limit, token);
        public async Task UpsertAsync(ContainerDefinition item, CancellationToken token)
        {
            var call = Interlocked.Increment(ref WriteCalls);
            if (call == 1 && HoldFirstWrite) { WriteEntered.TrySetResult(); await ReleaseWrite.Task.WaitAsync(token); }
            await inner.UpsertAsync(item, token);
            if (call == 1 && FailAfterFirstCommit) throw new IOException("The real commit completed but its caller did not receive acknowledgement.");
        }
        public Task<Lesson> CreateSubjectAsync(ContainerDefinition subject, CancellationToken token) => inner.CreateSubjectAsync(subject, token);
        public Task DeleteAsync(Guid id, CancellationToken token) => inner.DeleteAsync(id, token);
        public Task DeleteAndDetachConversationsAsync(Guid id, CancellationToken token) => inner.DeleteAndDetachConversationsAsync(id, token);
        public Task<IReadOnlyList<Lesson>> GetLessonsAsync(Guid subjectId, CancellationToken token) => inner.GetLessonsAsync(subjectId, token);
        public Task UpsertLessonAsync(Lesson lesson, CancellationToken token) => inner.UpsertLessonAsync(lesson, token);
        public Task DeleteLessonAsync(Guid id, CancellationToken token) => inner.DeleteLessonAsync(id, token);
    }

    private sealed class Store : IDisposable
    {
        internal readonly GamesProjectTaskTestProject Project = new();
        internal readonly SqliteDatabase Database;
        internal readonly IContainerRepository Rows;
        internal readonly DeveloperResolvedProject Resolved;
        private Store()
        {
            Directory.CreateDirectory(Project.Paths.DataDirectory);
            Database = new(Project.Paths); Rows = new ContainerRepository(Database);
            Resolved = Project.DescribeSavedProject();
        }
        internal static async Task<Store> CreateAsync(CancellationToken token)
        {
            var result = new Store();
            try { await result.Database.InitializeAsync(token); return result; }
            catch { result.Dispose(); throw; }
        }
        internal async Task<long> CountConversationsAsync(CancellationToken token)
        {
            await using var connection = await Database.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM conversations;";
            return (long)(await command.ExecuteScalarAsync(token))!;
        }
        public void Dispose() => Project.Dispose();
    }
}

internal sealed class GamesProjectTaskTestProject : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "9to1-games-agent-binding-" + Guid.NewGuid().ToString("N"));
    internal string Root => _game?.Root ?? Path.Combine(_directory, "project");
    private GamesWorkspaceTests.SavedGame? _game;
    private string ProjectId { get; } = Guid.NewGuid().ToString("N");
    internal string SourcePath => Path.Combine(Root, "scripts/Logic.cs");
    internal IAppPaths Paths { get; }
    internal GamesCodeDocumentRoute Code => (_game ?? throw new InvalidOperationException("Create a saved project first.")).Code;
    internal static async Task<GamesProjectTaskTestProject> CreateAsync(CancellationToken token)
    {
        var project = new GamesProjectTaskTestProject(savedProject: true);
        try
        {
            project._game = await GamesWorkspaceTests.CreateSavedGame(project.Paths, "public class Logic { }\n", token);
            return project;
        }
        catch { project.Dispose(); throw; }
    }
    internal GamesProjectTaskTestProject(bool savedProject = false)
    {
        Paths = new FixturePaths(Path.Combine(_directory, "profile"));
        if (savedProject) return;
        Directory.CreateDirectory(Path.Combine(Root, "scripts"));
        File.WriteAllText(Path.Combine(Root, GamesCanonicalFormat.ProjectFileName),
            JsonSerializer.Serialize(new { id = ProjectId, schema = GamesCanonicalFormat.ProjectSchema }));
        File.WriteAllText(SourcePath, "public class Logic { }\n");
    }
    internal GamesProjectTaskSelection Selection(string text = "public class Logic { }\n", bool bom = false)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bom) bytes = new byte[] { 0xef, 0xbb, 0xbf }.Concat(bytes).ToArray();
        var source = new GamesSourceSnapshot("scripts/Logic.cs", text, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), bom);
        return new(new(Root, "Disposable agent fixture", ProjectId), source, 3, 4, null);
    }
    internal DeveloperResolvedProject DescribeSavedProject()
    {
        var root = new DeveloperWorkspaceRoot(Guid.NewGuid(), Root);
        var project = new DeveloperProject(Guid.NewGuid(), "ue6", "Disposable Games agent metadata fixture", [root.RootId],
            "csharp", "UE6", "UE6", [], [], [], [], null);
        var workspace = DeveloperWorkspace.Create([root]) with { Projects = [project] };
        return new(new(workspace.WorkspaceId, workspace.Revision, project.ProjectId, project.Revision, root.RootId),
            workspace, project, root, null);
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    private sealed class FixturePaths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "test.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "missing.json");
    }
}
