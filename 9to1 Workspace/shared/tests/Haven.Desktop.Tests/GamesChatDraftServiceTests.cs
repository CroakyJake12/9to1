using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Tests;

public sealed class GamesChatDraftServiceTests
{
    [AvaloniaFact]
    public async Task Native_page_help_revalidates_on_UI_thread_through_real_SQLite_and_reuses_navigation_retry()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(true, token);
        var project = Path.Combine(store.Paths.DataDirectory, "project");
        Directory.CreateDirectory(project);
        const string saved = "extends Node\n";
        const string unsaved = "extends Node\n# Exact unsaved explanation context: λ\n";
        await File.WriteAllTextAsync(Path.Combine(project, "project.godot"), "config_version=5\n", token);
        // A script is its own code document now, so this help flow uses an
        // ordinary editable project text file that stays in Manage Game.
        var sourcePath = Path.Combine(project, "notes.txt");
        await File.WriteAllTextAsync(sourcePath, saved, token);
        var origin = new BrowseAppContentRequest(Guid.NewGuid(), AppContentAddress.Parse("9to1://games"),
            "test", BrowserTabPrivacy.Standard);
        var borrowed = new UiThreadBorrowedFixture();
        var navigations = new List<(string Route, Task Settlement)>();
        var session = new GamesBrowseAppContentSession(origin, store.Paths,
            CancellationTokenSource.CreateLinkedTokenSource(token), null, (intent, settlement) =>
            {
                Dispatcher.UIThread.VerifyAccess();
                navigations.Add((intent.Address.Value, settlement));
                return navigations.Count > 1; // First navigation fails after the durable commit.
            }, store.Drafts, store.Spaces);
        session.AttachBorrowed(borrowed);
        GamesWorkspacePage? page = null;
        Window? window = null;
        try
        {
            await session.InitializeAsync(token);
            page = Assert.IsType<GamesWorkspacePage>(session.OriginalNativeView);
            window = new Window { Content = page, Width = 1180, Height = 800 };
            window.Show(); window.UpdateLayout();
            await page.OpenProjectAsync(project, token);
            var files = page.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "games-files");
            files.SelectedItem = files.Items.Cast<object>().Single(item =>
                item.ToString()!.Contains("notes.txt", StringComparison.Ordinal));
            await page.ActAsync("open-file");
            var input = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source");
            Assert.Equal(saved, input.Text);
            input.Text = unsaved;
            var admittedBeforeHelp = borrowed.Revalidations;

            var preparing = page.ActAsync("prepare-help");
            await preparing.WaitAsync(TimeSpan.FromSeconds(10), token);

            var navigation = Assert.Single(navigations);
            Assert.Same(preparing, navigation.Settlement);
            Assert.True(borrowed.Revalidations >= admittedBeforeHelp + 4);
            var id = RouteId(navigation.Route);
            var branch = Assert.IsType<ConversationBranch>(await store.Drafts.GetCurrentBranchAsync(id, token));
            var draft = Assert.IsType<ConversationDraft>(await store.Drafts.GetDraftAsync(id, branch.Id, token));
            Assert.Contains(unsaved, draft.Content, StringComparison.Ordinal);
            Assert.Empty(await store.Rows.GetMessagesAsync(id, token));
            Assert.Empty(await store.Drafts.GetTurnsAsync(id, branch.Id, token));
            Assert.Equal(saved, await File.ReadAllTextAsync(sourcePath, token));
            Assert.True(page.HasDirtySource);
            Assert.Contains("Retry", page.GetVisualDescendants().OfType<TextBlock>()
                .Single(c => c.Name == "games-status").Text, StringComparison.Ordinal);

            await page.ActAsync("prepare-help").WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal(2, navigations.Count);
            Assert.Equal(navigation.Route, navigations[1].Route);
            Assert.Equal(1L, await store.CountAsync("conversations", token));
            Assert.Equal(draft, await store.Drafts.GetDraftAsync(id, branch.Id, token));
        }
        finally
        {
            // Release only this disposable test editor; the help action never saves source.
            if (page is not null)
                page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source").Text = saved;
            await session.CloseAndDrainAsync();
            window?.Close();
        }
    }

    [Fact]
    public async Task Explicit_help_creates_exact_durable_unsent_Chat_without_changing_project_source()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(true, token);
        var request = Request(store);
        Directory.CreateDirectory(Path.Combine(request.ProjectRoot, "scripts"));
        var sourcePath = Path.Combine(request.ProjectRoot, request.RelativePath);
        const string saved = "extends Node\r\n";
        await File.WriteAllTextAsync(sourcePath, saved, new UTF8Encoding(false), token);
        var before = await File.ReadAllBytesAsync(sourcePath, token);
        var admissions = 0;
        var service = new GamesChatDraftService(store.Drafts, store.Spaces, (captured, cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            Assert.Equal(request, captured);
            admissions++;
            return Task.CompletedTask;
        });

        var route = await service.PrepareAsync(request, token);
        var id = RouteId(route);
        var conversation = Assert.IsType<Conversation>(await store.Rows.GetAsync(id, token));
        Assert.Equal(SpaceRegistry.ChatSpaceId, conversation.SpaceId);
        Assert.Equal(HavenMode.Chat, conversation.Mode);
        Assert.Equal(ConversationKind.Chat, conversation.Kind);
        Assert.False(conversation.IsTemporary);
        var branch = Assert.IsType<ConversationBranch>(await store.Drafts.GetCurrentBranchAsync(id, token));
        var draft = Assert.IsType<ConversationDraft>(await store.Drafts.GetDraftAsync(id, branch.Id, token));
        Assert.Contains(request.SourceText, draft.Content, StringComparison.Ordinal);
        Assert.Contains(request.BaselineSha256, draft.Content, StringComparison.Ordinal);
        Assert.Contains(Hash(request.SourceText), draft.Content, StringComparison.Ordinal);
        Assert.Contains("Unsaved editor draft", draft.Content, StringComparison.Ordinal);
        Assert.Contains("Prepared as an unsent draft", draft.Content, StringComparison.Ordinal);
        Assert.Contains("````gdscript", draft.Content, StringComparison.Ordinal); // Source contains a triple-backtick sequence.
        Assert.Contains(request.Diagnostics!, draft.Content, StringComparison.Ordinal);
        Assert.Empty(await store.Rows.GetMessagesAsync(id, token));
        Assert.Empty(await store.Drafts.GetTurnsAsync(id, branch.Id, token));
        Assert.Equal("[]", draft.AttachmentIdsJson);
        Assert.Equal(before, await File.ReadAllBytesAsync(sourcePath, token));
        Assert.Equal(3, admissions); // Before selection, before transaction and inside transaction.

        var reopened = new SafeConversationProductionRepository(store.Database, store.Rows,
            new ConversationProductionRepository(store.Database, store.Rows));
        Assert.Equal(draft, await reopened.GetDraftAsync(id, branch.Id, token));
        Assert.Equal(1L, await store.CountAsync("conversations", token));
    }

    [Fact]
    public async Task In_transaction_profile_or_source_revocation_rolls_back_the_whole_help_draft()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(true, token);
        var admissions = 0;
        var service = new GamesChatDraftService(store.Drafts, store.Spaces, (_, _) =>
        {
            if (++admissions == 3) throw new UnauthorizedAccessException("The original Games source or profile changed.");
            return Task.CompletedTask;
        });
        var request = Request(store);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PrepareAsync(request, token));
        Assert.Equal(0L, await store.CountAsync("conversations", token));
        Assert.Equal(0L, await store.CountAsync("conversation_branches", token));
        Assert.Equal(0L, await store.CountAsync("conversation_drafts", token));

        var retry = await service.PrepareAsync(request, token);
        Assert.NotEqual(Guid.Empty, RouteId(retry));
        Assert.Equal(1L, await store.CountAsync("conversations", token));
    }

    [Fact]
    public async Task Navigation_retry_reuses_the_receipt_without_overwriting_the_users_edited_Chat_draft()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(true, token);
        var allowed = true;
        var service = new GamesChatDraftService(store.Drafts, store.Spaces, (_, _) => allowed
            ? Task.CompletedTask : Task.FromException(new UnauthorizedAccessException("Profile changed.")));
        var request = Request(store);
        var route = await service.PrepareAsync(request, token);
        var id = RouteId(route);
        var branch = Assert.IsType<ConversationBranch>(await store.Drafts.GetCurrentBranchAsync(id, token));
        var original = Assert.IsType<ConversationDraft>(await store.Drafts.GetDraftAsync(id, branch.Id, token));
        var edited = original with { Content = "My reviewed question; preserve this text." };
        await store.Drafts.SaveDraftAsync(edited, token);

        Assert.Equal(route, await service.PrepareAsync(request, token));
        Assert.Equal(edited, await store.Drafts.GetDraftAsync(id, branch.Id, token));
        Assert.Equal(1L, await store.CountAsync("conversations", token));
        allowed = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PrepareAsync(request, token));
        Assert.Equal(1L, await store.CountAsync("conversations", token));

        allowed = true;
        var revised = request with { SourceRevision = request.SourceRevision + 1, SourceText = request.SourceText + "# newer draft\n" };
        Assert.NotEqual(route, await service.PrepareAsync(revised, token));
        Assert.Equal(2L, await store.CountAsync("conversations", token));
        Assert.Equal(edited, await store.Drafts.GetDraftAsync(id, branch.Id, token));
    }

    [Fact]
    public async Task Concurrent_identical_requests_create_one_draft_and_return_the_same_route()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(true, token);
        var service = new GamesChatDraftService(store.Drafts, store.Spaces, (_, _) => Task.CompletedTask);
        var request = Request(store);
        var routes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => service.PrepareAsync(request, token)));
        Assert.Single(routes.Distinct(StringComparer.Ordinal));
        Assert.Equal(1L, await store.CountAsync("conversations", token));
        Assert.Equal(1L, await store.CountAsync("conversation_drafts", token));
    }

    [Fact]
    public async Task Missing_Chat_space_is_not_seeded_as_a_side_effect_of_requesting_help()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(false, token);
        var service = new GamesChatDraftService(store.Drafts, store.Spaces, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PrepareAsync(Request(store), token));
        Assert.Null(await store.Spaces.ReadExistingAsync(SpaceRegistry.ChatSpaceId, token));
        Assert.Equal(0L, await store.CountAsync("conversations", token));
    }

    [Theory]
    [InlineData("source")]
    [InlineData("diagnostics")]
    [InlineData("hash")]
    [InlineData("path")]
    public async Task Invalid_or_oversized_snapshots_are_refused_before_admission_without_truncation(string problem)
    {
        var token = TestContext.Current.CancellationToken;
        using var store = await Store.CreateAsync(true, token);
        var request = Request(store);
        request = problem switch
        {
            "source" => request with { SourceText = new string('x', GamesChatDraftService.MaximumSourceBytes + 1) },
            "diagnostics" => request with { Diagnostics = new string('x', GamesChatDraftService.MaximumDiagnosticBytes + 1) },
            "hash" => request with { BaselineSha256 = "missing" },
            "path" => request with { RelativePath = "../other.gd" },
            _ => throw new InvalidOperationException()
        };
        var admissions = 0;
        var service = new GamesChatDraftService(store.Drafts, store.Spaces, (_, _) => { admissions++; return Task.CompletedTask; });
        await Assert.ThrowsAsync<InvalidDataException>(() => service.PrepareAsync(request, token));
        Assert.Equal(0, admissions);
        Assert.Equal(0L, await store.CountAsync("conversations", token));
    }

    private static GodotHelpRequest Request(Store store) => new(Path.Combine(store.Paths.DataDirectory, "project"),
        "Disposable Godot sample", "scripts/main.gd", Hash("extends Node\r\n"),
        "extends Node\r\n# Preserve mixed endings and a Unicode symbol: λ\nvar example = \"```\"\r\n",
        true, 7, "SCRIPT ERROR: Parse Error\n   at: GDScript::reload (res://scripts/main.gd:3)\n");

    private static Guid RouteId(string route)
    {
        Assert.StartsWith($"9to1://spaces/selected/{SpaceRegistry.ChatSpaceId:D}/chat/", route, StringComparison.Ordinal);
        return Guid.ParseExact(route[(route.LastIndexOf('/') + 1)..], "D");
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    // This fixture checks the genuine borrowed resource's UI-thread contract; it does not
    // claim to qualify the native Home runtime. The page, session and SQLite store are real.
    private sealed class UiThreadBorrowedFixture : IBuildBorrowedResources
    {
        internal int Revalidations { get; private set; }
        public Task? OriginalAdmission { get; private set; }
        public ICuiSceneReadiness BorrowOriginalHomeReadiness()
            => throw new InvalidOperationException("Games must not manufacture Home readiness.");
        public void DemandOriginalHomeJoin() { }
        public Task CloseAndDrainAsync() => Task.CompletedTask;
        public Task AdmitOriginalShellInitializationAsync(CancellationToken cancellationToken)
        {
            Dispatcher.UIThread.VerifyAccess();
            cancellationToken.ThrowIfCancellationRequested();
            return OriginalAdmission = Task.CompletedTask;
        }
        public void CheckOriginalAppContentProfile(string expectedProfile)
        {
            Dispatcher.UIThread.VerifyAccess();
            Assert.Equal("test", expectedProfile);
        }
        public async Task RevalidateOriginalAppContentAsync(string expectedProfile, CancellationToken cancellationToken)
        {
            Dispatcher.UIThread.VerifyAccess();
            cancellationToken.ThrowIfCancellationRequested();
            CheckOriginalAppContentProfile(expectedProfile);
            Revalidations++;
            // Force an asynchronous admission so ConfigureAwait(false) in the production
            // draft flow really leaves the UI context before its next admission callback.
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            Dispatcher.UIThread.VerifyAccess();
        }
    }

    private sealed class Store : IDisposable
    {
        internal readonly Paths Paths = new();
        internal readonly SqliteDatabase Database;
        internal readonly ConversationRepository Rows;
        internal readonly IConversationProductionRepository Drafts;
        internal readonly SpaceRegistry Spaces;

        private Store()
        {
            Directory.CreateDirectory(Paths.DataDirectory);
            Database = new(Paths);
            Rows = new(Database);
            Drafts = new SafeConversationProductionRepository(Database, Rows, new ConversationProductionRepository(Database, Rows));
            Spaces = new SpaceRegistry(new VersionedAtomicSettingsStore(Paths));
        }

        internal static async Task<Store> CreateAsync(bool seedSpace, CancellationToken token)
        {
            var store = new Store();
            try
            {
                await new ConversationProductionDatabase(store.Database).InitializeAsync(token);
                if (seedSpace) _ = await store.Spaces.GetAsync(SpaceRegistry.ChatSpaceId, token);
                return store;
            }
            catch { store.Dispose(); throw; }
        }

        internal async Task<long> CountAsync(string table, CancellationToken token)
        {
            if (table is not ("conversations" or "conversation_branches" or "conversation_drafts")) throw new ArgumentException(nameof(table));
            await using var connection = await Database.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM " + table;
            return (long)(await command.ExecuteScalarAsync(token))!;
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Paths.DataDirectory)) Directory.Delete(Paths.DataDirectory, true); }
            catch (IOException) { }
        }
    }

    private sealed class Paths : IAppPaths
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-chat-draft-" + Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "test.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "missing.json");
    }
}
