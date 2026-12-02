using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Browser;
using Haven.Core;
using Haven.Application;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Desktop.Views.Shell;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Tests;

public sealed class GamesWorkspaceTests
{
    public static bool IsLinux => OperatingSystem.IsLinux();
    private sealed class MountedPage : IDisposable
    {
        private readonly Window _window;
        public MountedPage(Control page)
        {
            _window = new Window { Content = page, Width = 1180, Height = 800 };
            _window.Show(); _window.UpdateLayout();
        }
        public void UpdateLayout() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); _window.UpdateLayout(); }
        public void Dispose() => _window.Close();
    }
    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "state.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }
    [AvaloniaFact]
    public async Task Native_page_opens_real_project_saves_source_and_reopens_preferences()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-native-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Native sample\"\n");
        File.WriteAllText(Path.Combine(project, "main.gd"), "extends Node\n");
        var paths = new Paths(Path.Combine(root, "profile"));
        try
        {
            using (var page = new GamesWorkspacePage(paths, "test-profile", _ => Task.CompletedTask, TestContext.Current.CancellationToken))
            {
                using var mounted = new MountedPage(page);
                await page.InitializeAsync(TestContext.Current.CancellationToken);
                await page.OpenProjectAsync(project, TestContext.Current.CancellationToken);
                await page.ActAsync("open-file");
                var source = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source");
                Assert.Equal("extends Node\n", source.Text);
                source.Text += "# student-authored edit\n";
                Assert.True(page.HasDirtySource);
                var recoveryDirectory = Path.Combine(paths.DataDirectory, "Games");
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (Directory.GetFiles(recoveryDirectory, "draft-*.json").Length == 0 && DateTime.UtcNow < deadline)
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                Assert.Contains("student-authored edit", File.ReadAllText(Assert.Single(Directory.GetFiles(recoveryDirectory, "draft-*.json"))));
                Assert.False(page.PrepareToClose());
                await page.ActAsync("save");
                Assert.False(page.HasDirtySource);
                Assert.True(page.PrepareToClose());
            }
            using var reopened = new GamesWorkspacePage(paths, "test-profile", _ => Task.CompletedTask, TestContext.Current.CancellationToken);
            using var reopenedMount = new MountedPage(reopened);
            await reopened.InitializeAsync(TestContext.Current.CancellationToken);
            await reopened.ActAsync("open-file");
            Assert.Contains("student-authored edit", reopened.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source").Text);
            Assert.Single(Directory.GetFiles(paths.DataDirectory, "workspace-*.json", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Failed_save_retains_draft_and_requires_explicit_discard_before_reload()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-conflict-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "project.godot"), "config_version=5\n");
        File.WriteAllText(Path.Combine(root, "main.gd"), "extends Node\n");
        try
        {
            using var page = new GamesWorkspacePage(new Paths(Path.Combine(root, "prefs")), "test", _ => Task.CompletedTask, TestContext.Current.CancellationToken);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(TestContext.Current.CancellationToken); await page.OpenProjectAsync(root, TestContext.Current.CancellationToken); await page.ActAsync("open-file");
            var input = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source");
            input.Text = "my draft"; File.WriteAllText(Path.Combine(root, "main.gd"), "external change");
            await page.ActAsync("save"); Assert.Equal("my draft", input.Text); Assert.True(page.HasDirtySource);
            await page.ActAsync("reload"); Assert.Equal("my draft", input.Text);
            await page.ActAsync("reload"); Assert.Equal("external change", input.Text); Assert.False(page.HasDirtySource);
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delayed_file_or_project_load_locks_editor_and_preserves_a_newer_draft(bool reopenProject)
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-pending-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "project.godot"), "config_version=5\n");
        File.WriteAllText(Path.Combine(root, "main.gd"), "extends Node\n");
        var workspace = new DelayedWorkspace();
        try
        {
            using var page = new GamesWorkspacePage(new Paths(Path.Combine(root, "prefs")), "test", _ => Task.CompletedTask,
                TestContext.Current.CancellationToken, workspace: workspace);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(TestContext.Current.CancellationToken);
            await page.OpenProjectAsync(root, TestContext.Current.CancellationToken);
            await page.ActAsync("open-file");
            var input = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source");
            Assert.False(input.IsReadOnly);
            workspace.Pause = true;
            var pending = reopenProject ? page.OpenProjectAsync(root, TestContext.Current.CancellationToken) : page.ActAsync("reload");
            await workspace.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(input.IsReadOnly); Assert.False(page.PrepareToClose());
            // A programmatic edit (for example an editor extension) must also survive the pending read.
            input.Text = "newer draft during load";
            workspace.Release.TrySetResult();
            if (reopenProject) await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
            else await pending;
            Assert.Equal("newer draft during load", input.Text);
            Assert.True(page.HasDirtySource); Assert.False(input.IsReadOnly);
            workspace.Pause = false;
            await page.ActAsync("reload"); await page.ActAsync("reload");
            Assert.Equal("extends Node\n", input.Text); Assert.False(page.HasDirtySource);
        }
        finally { workspace.Release.TrySetResult(); Directory.Delete(root, true); }
    }

    [AvaloniaFact(SkipUnless = nameof(IsLinux), Skip = "Owned Linux process fixture; not Godot engine qualification.")]
    public async Task Starting_engine_check_from_projects_enables_visible_stop_before_the_process_exits()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "project.godot"), "config_version=5\n");
        var executable = Path.Combine(root, "process-fixture");
        File.WriteAllText(executable, "#!/bin/sh\nsleep 20\n");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var paths = new Paths(Path.Combine(root, "prefs"));
        var directory = Path.Combine(paths.DataDirectory, "Games"); Directory.CreateDirectory(directory);
        var profileHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test"))).ToLowerInvariant();
        File.WriteAllText(Path.Combine(directory, "workspace-" + profileHash + ".json"),
            JsonSerializer.Serialize(new { Schema = 1, Executable = executable, SelectedRoot = root }));
        var runner = new GodotProcessRunner();
        // Capture the test token before the Avalonia dispatcher can resume a different execution context.
        var token = TestContext.Current.CancellationToken;
        try
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token, runner: runner);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(token); mounted.UpdateLayout();
            var stop = page.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "games-stop");
            await page.ActAsync("projects"); mounted.UpdateLayout();
            // Engine diagnostics and Stop remain visible across native editing modes.
            // With no owned execution, Stop must not imply that a process is running.
            Assert.Contains(stop, page.GetVisualDescendants());
            Assert.True(stop.IsEffectivelyVisible); Assert.False(stop.IsEffectivelyEnabled);
            var running = page.ActAsync("check");
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!runner.IsRunning && !running.IsCompleted && DateTime.UtcNow < deadline)
                    await Task.Delay(10, token);
                Assert.True(runner.IsRunning); Assert.False(running.IsCompleted);
                mounted.UpdateLayout();
                Assert.Contains(stop, page.GetVisualDescendants());
                Assert.True(stop.IsEffectivelyVisible); Assert.True(stop.IsEffectivelyEnabled);
            }
            finally { await page.ActAsync("stop"); await running.WaitAsync(TimeSpan.FromSeconds(5), token); }
            Assert.False(runner.IsRunning); Assert.True(page.PrepareToClose());
        }
        finally { runner.Stop(); Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Session_prepared_close_rejects_a_later_edit_and_joins_borrowed_retirement()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-retirement-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "project.godot"), "config_version=5\n");
        File.WriteAllText(Path.Combine(root, "main.gd"), "extends Node\n");
        var request = new BrowseAppContentRequest(Guid.NewGuid(), AppContentAddress.Parse("9to1://games"), "test", BrowserTabPrivacy.Standard);
        var borrowed = new BorrowedFixture();
        var session = new GamesBrowseAppContentSession(request, new Paths(Path.Combine(root, "prefs")),
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken), null, null);
        session.AttachBorrowed(borrowed);
        try
        {
            var initialization = session.InitializeAsync(TestContext.Current.CancellationToken);
            Assert.Same(initialization, session.OriginalInitialization); await initialization;
            var page = Assert.IsType<GamesWorkspacePage>(session.OriginalNativeView);
            using var mounted = new MountedPage(page);
            await page.OpenProjectAsync(root, TestContext.Current.CancellationToken); await page.ActAsync("open-file");
            var prepared = await session.PrepareCloseAsync(TestContext.Current.CancellationToken); Assert.NotNull(prepared); Assert.True(prepared.IsCurrent);
            var input = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source");
            input.Text += "# later edit\n";
            Assert.False(prepared.IsCurrent); Assert.Throws<InvalidOperationException>(() => { _ = prepared.BeginClose(); });
            Assert.Null(session.OriginalClose); Assert.True(session.IsPublicationCurrent);
            await prepared.AbortAsync(); await page.ActAsync("save");
            var current = await session.PrepareCloseAsync(TestContext.Current.CancellationToken); Assert.NotNull(current);
            var close = current.BeginClose(); Assert.Same(close, session.OriginalClose);
            await borrowed.Closing.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(close.IsCompleted); Assert.False(session.CanRetireOriginalView);
            borrowed.Release.TrySetResult(); await close;
            Assert.True(session.CanRetireOriginalView); Assert.False(session.IsPublicationCurrent);
            Assert.Contains("later edit", File.ReadAllText(Path.Combine(root, "main.gd")));
        }
        finally { borrowed.Release.TrySetResult(); Directory.Delete(root, true); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_restores_unsaved_source_without_overwriting_disk_and_preserves_conflicts(bool externalChange)
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n");
        var sourcePath = Path.Combine(project, "main.gd");
        File.WriteAllText(sourcePath, "extends Node\n");
        var paths = new Paths(Path.Combine(root, "profile"));
        var directory = Path.Combine(paths.DataDirectory, "Games"); Directory.CreateDirectory(directory);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test"))).ToLowerInvariant();
        var state = Path.Combine(directory, "workspace-" + hash + ".json");
        var token = TestContext.Current.CancellationToken;
        try
        {
            File.WriteAllText(state, JsonSerializer.Serialize(new { Schema = 1, SelectedRoot = project, SelectedFile = "main.gd" }));
            var baseline = await new LocalGodotProjectWorkspace().ReadAsync(project, "main.gd", token);
            // Release the lease without clearing the journal, as after process termination.
            using (var journal = new GamesDraftStore(state, project, "main.gd"))
                journal.Write(baseline, "extends Node\n# unsaved work\n");
            if (externalChange) File.WriteAllText(sourcePath, "# external\n");
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(token);
            var input = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source");
            Assert.Contains("unsaved work", input.Text);
            Assert.True(page.HasDirtySource);
            Assert.Equal(externalChange ? "# external\n" : "extends Node\n", File.ReadAllText(sourcePath));
            input.Text += "# further edits\n";
            page.PersistDraftNow();
            var saved = Assert.Single(Directory.GetFiles(directory, "draft-*.json"));
            Assert.Contains("further edits", File.ReadAllText(saved));
            await page.ActAsync("save");
            if (externalChange)
            {
                Assert.True(page.HasDirtySource);
                Assert.Equal("# external\n", File.ReadAllText(sourcePath));
                Assert.True(File.Exists(saved));
                await page.ActAsync("reload");
                Assert.True(page.HasDirtySource);
                await page.ActAsync("reload");
                Assert.Equal("# external\n", input.Text);
            }
            else Assert.Contains("further edits", File.ReadAllText(sourcePath));
            Assert.False(page.HasDirtySource);
            Assert.False(File.Exists(saved));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Journal_is_exclusive_profile_scoped_and_rejects_wrong_source_hash()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-journal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "main.gd"), "extends Node\n");
            var baseline = await new LocalGodotProjectWorkspace().ReadAsync(root, "main.gd", TestContext.Current.CancellationToken);
            var profile = Path.Combine(root, "workspace-one.json");
            using (var first = new GamesDraftStore(profile, root, "main.gd"))
            {
                first.Write(baseline, "draft one");
                Assert.ThrowsAny<IOException>(() => { using var duplicate = new GamesDraftStore(profile, root, "main.gd"); });
                using var second = new GamesDraftStore(Path.Combine(root, "workspace-two.json"), root, "main.gd");
                Assert.Null(second.Read());
                second.Write(baseline, "draft two");
                Assert.Throws<InvalidDataException>(() => first.Write(baseline with { Sha256 = "wrong" }, "invalid"));
                Assert.Equal("draft one", first.Read()!.Text);
            }
            using var recovered = new GamesDraftStore(profile, root, "main.gd");
            Assert.Equal("draft one", recovered.Read()!.Text);
            recovered.Clear();
            Assert.Null(recovered.Read());
            Assert.Single(Directory.GetFiles(root, "draft-*.json"));
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Already_published_journal_is_cleared_without_restoring_a_dirty_editor()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-already-saved-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n");
        var source = Path.Combine(project, "main.gd");
        File.WriteAllText(source, "old");
        var paths = new Paths(Path.Combine(root, "profile"));
        var directory = Path.Combine(paths.DataDirectory, "Games"); Directory.CreateDirectory(directory);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test"))).ToLowerInvariant();
        var state = Path.Combine(directory, "workspace-" + hash + ".json");
        var token = TestContext.Current.CancellationToken;
        try
        {
            File.WriteAllText(state, JsonSerializer.Serialize(new { Schema = 1, SelectedRoot = project, SelectedFile = "main.gd" }));
            var baseline = await new LocalGodotProjectWorkspace().ReadAsync(project, "main.gd", token);
            using (var journal = new GamesDraftStore(state, project, "main.gd")) journal.Write(baseline, "new");
            File.WriteAllText(source, "new");
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(token);
            Assert.Equal("new", page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source").Text);
            Assert.False(page.HasDirtySource);
            Assert.Empty(Directory.GetFiles(directory, "draft-*.json"));
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class BorrowedFixture : IBuildBorrowedResources
    {
        public TaskCompletionSource Closing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ICuiSceneReadiness BorrowOriginalHomeReadiness() => throw new InvalidOperationException("Games must not manufacture Home readiness.");
        public void DemandOriginalHomeJoin() { }
        public Task CloseAndDrainAsync() { Closing.TrySetResult(); return Release.Task; }
        public Task? OriginalAdmission { get; private set; }
        public Task AdmitOriginalShellInitializationAsync(CancellationToken cancellationToken)
            => OriginalAdmission = Task.CompletedTask;
        public void CheckOriginalAppContentProfile(string expectedProfile) => Assert.Equal("test", expectedProfile);
        public Task RevalidateOriginalAppContentAsync(string expectedProfile, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); CheckOriginalAppContentProfile(expectedProfile); return Task.CompletedTask; }
    }

    private sealed class DelayedWorkspace : IGodotProjectWorkspace
    {
        private readonly LocalGodotProjectWorkspace _inner = new();
        public bool Pause { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private async Task WaitAsync(CancellationToken token)
        {
            if (!Pause) return;
            Started.TrySetResult(); await Release.Task.WaitAsync(token);
        }
        public async Task<GodotProjectSnapshot> OpenAsync(string path, CancellationToken token = default)
        { await WaitAsync(token); return await _inner.OpenAsync(path, token); }
        public async Task<GodotSourceSnapshot> ReadAsync(string root, string relativePath, CancellationToken token = default)
        { await WaitAsync(token); return await _inner.ReadAsync(root, relativePath, token); }
        public Task<GodotSourceSnapshot> SaveAsync(string root, GodotSourceSnapshot expected, string text, CancellationToken token = default)
            => _inner.SaveAsync(root, expected, text, token);
    }

    [Fact]
    public void Games_has_its_own_canonical_registration_without_replacing_Play()
    {
        var games = Assert.Single(BuiltInModeSeed.Modes, x => x.Key == "games");
        var play = Assert.Single(BuiltInModeSeed.Modes, x => x.Key == "play");
        Assert.NotEqual(play.Id, games.Id);
        Assert.Equal(HavenAppRouteKind.ModeWorkspace, HavenAppRoutePolicy.Resolve(games).Kind);
        var factory = new UnstartedFactory();
        var bindings = NativeAppContentRegistry.NativeAppContentRegistrations.Build(factory, factory, factory, null, null, null, null, null, factory);
        Assert.Equal(games.Id, Assert.Single(bindings, x => x.AppKey == "games").AppId);
    }
    private sealed class UnstartedFactory : IBrowseAppContentFactory
    { public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request) => throw new InvalidOperationException("Registration must not start a session."); }
}
