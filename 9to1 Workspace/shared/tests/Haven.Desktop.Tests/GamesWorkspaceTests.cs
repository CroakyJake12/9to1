using System.Collections.Immutable;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Browser;
using Haven.Core;
using Haven.Application;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Haven.Infrastructure.Native.Linux;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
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
            _window.Show();
            // Hit testing follows the active headless window; activation also
            // lets render-dependent engine authoring sync settle (mirrors
            // GamesWorkspaceSprintTests.Mount).
            _window.Activate();
            UpdateLayout();
        }
        public void UpdateLayout()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
            // Paint this window's frame, then run the jobs it queued, so
            // render-dependent engine authoring sync can settle (mirrors
            // GamesWorkspaceSprintTests.Mount.Refresh).
            _window.CaptureRenderedFrame()?.Dispose();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
        }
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

    [AvaloniaFact(SkipUnless = nameof(IsLinux), Skip = "Fake .NET engine shell fixture; Linux only.")]
    public async Task Invalid_csharp_then_correction_then_play_builds_without_stale_scene_reload()
    {
        // NEA-readiness path (V8 parity P1): New Game project with C# attached ->
        // Play with invalid C# must fail at build with a located diagnostic and
        // never start the engine; after correction the ordinary Play must work
        // from the corrected file without reloading/discarding the scene draft,
        // and a saved Play must rebuild successfully.
        var token = TestContext.Current.CancellationToken;
        var dotnet = GamesCsharpBuildRunner.FindDotNet();
        var tfm = dotnet is null ? null : GamesCsharpBuildRunner.FindTargetFramework(dotnet);
        if (tfm is null) return; // No local SDK in this environment: nothing to build with.
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-csharp-recovery-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var engineDir = Path.Combine(root, "engine"); Directory.CreateDirectory(engineDir);
        var engineLog = Path.Combine(root, "engine.log");
        var fakeEngine = Path.Combine(engineDir, "godot");
        File.WriteAllText(fakeEngine,
            "#!/bin/sh\necho \"$@\" >> " + engineLog + "\nif [ \"$1\" = \"--version\" ]; then echo \"4.3.stable.mono\"; fi\nexit 0\n");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(fakeEngine, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var managedApi = Path.Combine(engineDir, "GodotSharp", "Api", "Debug");
        Directory.CreateDirectory(managedApi);
        File.WriteAllText(Path.Combine(managedApi, "GodotSharp.dll"), "");
        const string sceneText = "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n";
        File.WriteAllText(Path.Combine(project, "project.godot"),
            "config_version=5\n[application]\nconfig/name=\"Recovery sample\"\nrun/main_scene=\"res://main.tscn\"\n");
        File.WriteAllText(Path.Combine(project, "main.tscn"), sceneText);
        File.WriteAllText(Path.Combine(project, "Player.cs"), "public class Player { public void Broken( { } }\n");
        File.WriteAllText(Path.Combine(project, "Game.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n<PropertyGroup>\n<TargetFramework>" + tfm + "</TargetFramework>\n" +
            "<ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable>\n</PropertyGroup>\n</Project>\n");
        var paths = new Paths(Path.Combine(root, "prefs"));
        var profileHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test"))).ToLowerInvariant();
        var prefsDir = Path.Combine(paths.DataDirectory, "Games"); Directory.CreateDirectory(prefsDir);
        File.WriteAllText(Path.Combine(prefsDir, "workspace-" + profileHash + ".json"),
            JsonSerializer.Serialize(new { Schema = 1, Executable = fakeEngine, SelectedRoot = project }));
        try
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mounted = new MountedPage(page);
            TextBox Source() => page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source");
            TextBlock Status() => page.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "games-status");
            TextBox Output() => page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-output");
            await page.InitializeAsync(token);
            await page.OpenProjectAsync(project, token);
            var files = page.GetVisualDescendants().OfType<SelectingItemsControl>().Single(c => c.Name == "games-files");
            files.SelectedItem = files.Items.Cast<object>().Single(item =>
                item.ToString()!.EndsWith(" · main.tscn", StringComparison.Ordinal));
            await page.ActAsync("open-file"); mounted.UpdateLayout();
            Assert.Equal(sceneText, Source().Text);

            // 1. Ordinary Play (run-engine) with invalid C#: build fails, located
            //    diagnostic is presented, and the engine is never started.
            await page.ActAsync("run-engine"); mounted.UpdateLayout();
            Assert.Contains("C# build failed", Status().Text);
            Assert.Contains("CS1026", Output().Text);
            Assert.Contains("Player.cs", Output().Text);
            Assert.False(File.Exists(engineLog), "Engine must not start against a failed C# build.");

            // 2. Correct the C# on disk (as a Build-document fix would), return to
            //    the development view (the source editor unmounts in preview), then
            //    make a valid unsaved scene-draft edit.
            File.WriteAllText(Path.Combine(project, "Player.cs"), "public class Player { public void Ready() { } }\n");
            await page.ActAsync("stop-preview"); await page.ActAsync("development"); mounted.UpdateLayout();
            Source().Text = sceneText.Replace("World", "WorldDraft");
            Assert.True(page.HasDirtySource);

            // 3. Ordinary Play (preview) after correction: opens the preview from
            //    the current draft. Returning must show the same draft text: a
            //    stale reload from disk would revert it to the saved scene.
            await page.ActAsync("play"); mounted.UpdateLayout();
            Assert.Contains("Scene preview opened paused", Status().Text);
            await page.ActAsync("stop-preview"); await page.ActAsync("development"); mounted.UpdateLayout();
            Assert.Equal(sceneText.Replace("World", "WorldDraft"), Source().Text);
            Assert.True(page.HasDirtySource);

            // 4. Save the draft, then Play again: the corrected C# rebuilds
            //    successfully (no stale assembly / stale scene refusal).
            await page.ActAsync("save");
            Assert.False(page.HasDirtySource);
            await page.ActAsync("run-engine"); mounted.UpdateLayout();
            Assert.DoesNotContain("C# build failed", Status().Text);
            Assert.Contains("Build succeeded", Output().Text);
            Assert.Equal(sceneText.Replace("World", "WorldDraft"), File.ReadAllText(Path.Combine(project, "main.tscn")));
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

    [AvaloniaFact]
    public async Task Prefab_creation_leaves_the_document_lease_for_the_scene_tab()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("9to1-games-prefab-tab-").FullName;
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var paths = new Paths(Path.Combine(root, "prefs"));
        try
        {
            File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n");
            string? opened = null;
            using var manager = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token,
                navigate: (address, _) => { opened = address; return true; });
            using var mount = new MountedPage(manager);
            await manager.InitializeAsync(token);
            await manager.OpenProjectAsync(project, token);
            await manager.ActAsync("contents-add");
            mount.UpdateLayout();
            manager.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-new-path").Text = "Spinner";
            await manager.ActAsync("new-prefab");
            mount.UpdateLayout();

            const string relative = "prefabs/Spinner.tscn";
            var address = GamesLevelDocumentRoute.For(project, relative);
            var prefab = File.ReadAllText(Path.Combine(project, relative));
            Assert.True(GodotLevelStyle.IsPrefab(GodotSceneDocument.Parse(project, relative, prefab)));
            await manager.ActAsync("open-file");
            Assert.Equal(address.Value, opened);

            using var editor = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token,
                levelDocument: GamesLevelDocumentRoute.Parse(address));
            using var editorMount = new MountedPage(editor);
            await editor.InitializeAsync(token);
            await editor.ActAsync("source-pane");
            editorMount.UpdateLayout();
            Assert.Equal(prefab, editor.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source").Text);
            Assert.False(editor.HasDirtySource);
            Assert.False(manager.HasDirtySource);
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Scene_document_uses_its_own_dimension_after_another_scene()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("9to1-games-dimension-").FullName;
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var paths = new Paths(Path.Combine(root, "prefs"));
        try
        {
            File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n");
            File.WriteAllText(Path.Combine(project, "world.tscn"), "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node3D\"]\n");
            File.WriteAllText(Path.Combine(project, "map.tscn"), "[gd_scene format=3]\n\n[node name=\"Map\" type=\"Node2D\"]\n");
            using var manager = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mount = new MountedPage(manager);
            await manager.InitializeAsync(token);
            await manager.OpenProjectAsync(project, token);

            async Task CheckView(string relative, GamesSceneViewKind expected)
            {
                var route = GamesLevelDocumentRoute.Parse(GamesLevelDocumentRoute.For(project, relative));
                using var editor = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token, levelDocument: route);
                using var editorMount = new MountedPage(editor);
                await editor.InitializeAsync(token);
                editorMount.UpdateLayout();
                Assert.Equal(expected, editor.GetVisualDescendants().OfType<GamesSceneViewport>().Single().ViewKind);
                var buttons = editor.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);
                Assert.DoesNotContain(buttons, button => button.Name == "games-3d");
                if (expected == GamesSceneViewKind.Top2D)
                {
                    Assert.DoesNotContain(buttons, button => button.Name is "games-2d" or "games-projection-perspective"
                        or "games-projection-orthographic");
                    return;
                }
                // The original top camera stays available in 3D without switching dimensions.
                var top = Assert.Single(buttons, button => button.Name == "games-2d");
                Assert.Equal("Top projection", AutomationProperties.GetName(top));
                await editor.ActAsync("2d");
                editorMount.UpdateLayout();
                Assert.Contains(buttons, button => button.Name == "games-projection-perspective" && button.IsEffectivelyEnabled);
                await editor.ActAsync("projection-perspective");
                editorMount.UpdateLayout();
                Assert.Equal(expected, editor.GetVisualDescendants().OfType<GamesSceneViewport>().Single().ViewKind);
            }

            await CheckView("world.tscn", GamesSceneViewKind.Perspective3D);
            await CheckView("map.tscn", GamesSceneViewKind.Top2D);
            await CheckView("world.tscn", GamesSceneViewKind.Perspective3D);
        }
        finally { Directory.Delete(root, true); }
    }

    public static bool IsQualifiedHudFixturePlatform => OperatingSystem.IsLinux()
        && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;

    [AvaloniaFact(SkipUnless = nameof(IsQualifiedHudFixturePlatform), Skip = "Requires original Linux x64 file identity.")]
    public async Task Cold_published_scene_drawer_resolves_original_HUD_audit_and_reveals_generated_artifacts()
    {
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        guard.CancelAfter(TimeSpan.FromSeconds(20));
        var token = guard.Token;
        var root = Directory.CreateTempSubdirectory("9to1-games-hud-drawer-").FullName;
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var paths = new Paths(Path.Combine(root, "prefs"));
        var borrowed = new BorrowedFixture();
        GamesBrowseAppContentSession? session = null;
        try
        {
            var fixture = await CompleteHudDrawerReviewAsync(root, project, token);
            using (var manager = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token))
            {
                using var managerMount = new MountedPage(manager);
                await manager.InitializeAsync(token);
                await manager.OpenProjectAsync(project, token);
            }

            var address = GamesLevelDocumentRoute.For(project, "scenes/Main.tscn");
            var request = new BrowseAppContentRequest(Guid.NewGuid(), address, "test", BrowserTabPrivacy.Standard);
            var listings = new GamesProjectListingChanges();
            var proofReads = 0;
            session = new GamesBrowseAppContentSession(request, paths,
                CancellationTokenSource.CreateLinkedTokenSource(token), null, null,
                level: GamesLevelDocumentRoute.Parse(address), listingChanges: listings,
                qualifyCompletedHud: async (actualRoot, actualScene, operation, current) =>
                {
                    Assert.Equal(project, actualRoot);
                    Assert.Equal("scenes/Main.tscn", actualScene.RelativePath);
                    Assert.Equal(fixture.Intent.Effects[3].AfterSha256, actualScene.Sha256);
                    Assert.Equal(fixture.Intent.OperationId, operation);
                    var read = await fixture.Broker.ReadCompletedGamesHudForPlayAsync(
                        fixture.Store, fixture.Profiles, fixture.Actor, operation, current);
                    System.Threading.Interlocked.Increment(ref proofReads);
                    return read;
                });
            session.AttachBorrowed(borrowed);
            await session.InitializeAsync(token);
            Assert.Equal(0, proofReads); // Cold page construction must never consume a proof attempt.
            var page = Assert.IsType<GamesWorkspacePage>(session.OriginalNativeView);
            using var mount = new MountedPage(page);
            var artifacts = new[] { Path.GetFileName(fixture.Backup(2)), Path.GetFileName(fixture.Backup(3)),
                Path.GetFileName(GamesHudGeneratedContents.RuntimeManifest) };
            await UntilAsync(() => proofReads == 1 && artifacts.All(name => !Tiles().Contains(name)));
            Assert.Contains("InputLoop.cs", Tiles());
            Assert.Contains("Menu.cui", Tiles());
            await page.ActAsync("asset-generated"); mount.UpdateLayout();
            Assert.All(artifacts, name => Assert.Contains(name, Tiles()));
            await page.ActAsync("asset-generated"); mount.UpdateLayout();
            Assert.All(artifacts, name => Assert.DoesNotContain(name, Tiles()));

            File.WriteAllText(fixture.Backup(2), "User edited this copy");
            listings.Changed("test", project);
            Assert.Same(page, session.OriginalNativeView);
            await UntilAsync(() => proofReads >= 2 && Tiles().Contains(artifacts[0]) && !Tiles().Contains(artifacts[1])
                && !Tiles().Contains(artifacts[2]));
            Assert.Equal("User edited this copy", File.ReadAllText(fixture.Backup(2)));
            Assert.False(page.HasDirtySource);

            string[] Tiles() => page.GetVisualDescendants().OfType<ListBox>()
                .Single(control => control.Name == "games-asset-tiles" && control.IsEffectivelyVisible)
                .Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray();
            async Task UntilAsync(Func<bool> condition)
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested(); mount.UpdateLayout();
                    if (condition()) return;
                    await Task.Delay(15, token);
                }
            }
        }
        finally
        {
            borrowed.Release.TrySetResult();
            if (session is { IsPublicationCurrent: true })
            {
                var close = await session.PrepareCloseAsync(token);
                Assert.NotNull(close);
                await close!.BeginClose();
            }
            Directory.Delete(root, true);
        }
    }

    private sealed record HudDrawerFixture(HomeResourceOperationBroker Broker, FileHomeCoreStateStore Store,
        HomeLocalProfileIdentity Profiles, AuthenticatedResourceActor Actor, HomeGamesHudAttachmentIntent Intent,
        DrawerFileEffects Observation)
    {
        internal string Backup(int i) => Path.Combine(Observation.Root, Observation.BackupRelative(i));
    }

    // Uses actual Home approval, claim, guarded journal, terminal audit and opaque
    // readback with real checked Linux inodes. The controlled file owner is only a
    // component fixture; it makes no claim about installed runtime signing.
    private static async Task<HudDrawerFixture> CompleteHudDrawerReviewAsync(string root, string project, CancellationToken token)
    {
        const string actionScript = "Logic/InputLoop.cs";
        const string hud = "<Cui><Button Text=\"Menu\" /></Cui>";
        const string csharp = "// exact C#";
        const string projectText = "<Project Sdk=\"Godot.NET.Sdk/4.7.2\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";
        const string scene = "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://Logic/InputLoop.cs\" id=\"root\"]\n\n[node name=\"Main\" type=\"Node2D\"]\nscript = ExtResource(\"root\")\n";
        foreach (var folder in new[] { "Hud", "scenes", "Logic" }) Directory.CreateDirectory(Path.Combine(project, folder));
        File.WriteAllText(Path.Combine(project, "project.godot"),
            "config_version=5\n[application]\nconfig/name=\"Cold drawer\"\nrun/main_scene=\"res://scenes/Main.tscn\"\n");
        File.WriteAllText(Path.Combine(project, "Hud/Menu.cui"), hud);
        File.WriteAllText(Path.Combine(project, actionScript), csharp);
        File.WriteAllText(Path.Combine(project, "Arcade.csproj"), projectText);
        File.WriteAllText(Path.Combine(project, "scenes/Main.tscn"), scene);
        var operation = Guid.NewGuid();
        var plan = GamesHudExistingProjectEdit.Prepare(GodotSceneDocument.Parse(project, "scenes/Main.tscn", scene),
            new("Hud/Menu.cui", DrawerFileEffects.Hash(hud), "menu.resume", GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256),
            "Arcade.csproj", projectText, actionScript, GamesSavedHudPlayDeclaration.CompanionSha256,
            GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256, operation);
        string[] payload = ["// fixture companion", "bounded fixture manifest", plan.ProjectText, plan.SceneText];
        var exact = GamesHudAttachmentRecoveryShape.ClosedFootprint("Arcade.csproj", "scenes/Main.tscn",
            DrawerFileEffects.Hash(payload[0]), DrawerFileEffects.Hash(payload[1]), DrawerFileEffects.Hash(projectText),
            DrawerFileEffects.Hash(payload[2]), DrawerFileEffects.Hash(scene), DrawerFileEffects.Hash(payload[3]));
        var intent = new HomeGamesHudAttachmentIntent(operation, Guid.NewGuid(), Guid.NewGuid(), "1", new('a', 64), "Hud/Menu.cui",
            DrawerFileEffects.Hash(hud), "menu.resume", new('b', 64), new('c', 64), new('d', 64), new('e', 64), new('f', 64),
            DateTimeOffset.UtcNow.AddMinutes(2), exact.ToImmutableArray(), actionScript, DrawerFileEffects.Hash(csharp));
        var store = new FileHomeCoreStateStore(Path.Combine(root, "home.json"));
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(token) ?? throw new InvalidOperationException("Fixture has no original Home actor.");
        var policy = new HomeGamesHudAttachmentActionPolicySource();
        var permissions = new HomePermissionTrustService(store, policy.TryGet);
        var observation = new DrawerFileEffects(project, intent, actor);
        var broker = new HomeResourceOperationBroker(new ResourceAuthorizationService(profiles, [observation]), permissions);
        var scope = intent.DescribeHomeScope();
        var args = intent.DescribeHomeArguments();
        var review = await broker.AuthorizeOriginalWriteForActorAsync(actor, observation, "games",
            HomeGamesHudAttachmentIntent.HomeAction, [scope], args, "Review exact disposable game files", null, "hud-drawer", token);
        Assert.Equal(HomePermissionRequestState.PendingApproval, review.State);
        Assert.True((await permissions.DecideAsync(review.RequestId, HomeApprovalChoice.Accept, cancellationToken: token)).Succeeded);
        var capability = await broker.BeginExecutionCapabilityAsync(review.RequestId, args, token);
        Assert.NotNull(capability);
        Assert.Equal(HomeResourceClaimDisposition.Claimed, (await broker.ClaimExecutionObservedAsync(capability!, "games",
            HomeGamesHudAttachmentIntent.HomeAction, [scope], args, token)).Disposition);
        var terminal = await broker.PublishReviewedGamesHudAsync(store, profiles, capability!, actor, observation, intent, payload, token);
        Assert.True(terminal.Cursor.Terminal);
        Assert.True((await broker.CompleteExecutionAsync(capability!, new(HomePermissionRequestState.Succeeded,
            HomeGamesHudAttachmentIntent.CompletedOutcomeCode, "Exact reviewed disposable HUD saved.", [new(scope.Kind, scope.Id)]), token)).Succeeded);
        return new(broker, store, profiles, actor, intent, observation);
    }

    private sealed class DrawerFileEffects(string root, HomeGamesHudAttachmentIntent intent, AuthenticatedResourceActor actor)
        : IHomeOriginalGamesHudReview, IHomeGamesHudNativeEffectOwner, IOriginalCanonicalWriteResolver
    {
        internal string Root => root;
        internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        public ResourceScope OriginalScope { get; } = intent.DescribeHomeScope();
        public string ResourceKind => OriginalScope.Kind;
        public IHomeGamesHudNativeEffectOwner NativeEffectOwner => this;
        public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actual,
            string action, ResourceScope scope) => ReferenceEquals(context, this) && actual == actor &&
            action == HomeGamesHudAttachmentIntent.HomeAction && scope == OriginalScope;
        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actual, string action, ResourceScope scope,
            CancellationToken token) => ValueTask.FromResult(Decision(false, actual, scope));
        public ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
            AuthenticatedResourceActor actual, string action, ResourceScope scope, CancellationToken token)
            => ValueTask.FromResult(Decision(IsIssuedOriginalWrite(context, actual, action, scope), actual, scope));
        private static ResourceAccessDecision Decision(bool allowed, AuthenticatedResourceActor actual, ResourceScope scope) =>
            new(allowed, "DISPOSABLE_HUD_DRAWER_FIXTURE", actual.ActorId, scope.Revision, actual.OrganisationId);
        public Task ValidateOriginalHudRuntimeAsync(HomeGamesHudAttachmentIntent original, IReadOnlyList<string> payload, CancellationToken token)
            => ReferenceEquals(original, intent) ? Task.CompletedTask : throw new UnauthorizedAccessException();
        public Task<GamesHudRecoveryProgress> InspectOriginalProgressAsync(GamesHudRecoveryJournalCursor cursor, CancellationToken token)
            => Task.FromResult(InspectOwnedPublicationProgress(intent.Effects, cursor));
        public GamesHudRecoveryProgress InspectOwnedPublicationProgress(IReadOnlyList<GamesHudRecoveryFileEffect> effects,
            GamesHudRecoveryJournalCursor cursor) => GamesHudAttachmentRecoveryShape.Inspect(effects, cursor,
            effects.Select(e => File.Exists(Path.Combine(root, e.Path))
                ? new GamesHudRecoveryObservedFile(e.Path, GamesHudRecoveryObservedKind.Regular, Hash(File.ReadAllText(Path.Combine(root, e.Path))))
                : new GamesHudRecoveryObservedFile(e.Path, GamesHudRecoveryObservedKind.Absent, null)).ToArray());
        internal string BackupRelative(int index)
        {
            var path = intent.Effects[index].Path;
            return path[..(path.LastIndexOf('/') + 1)] + $".9to1-games-hud-{intent.OperationId:N}-{index}";
        }
        public async Task<HomeGamesHudEffectReceipt> PublishOriginalHudEffectAsync(HomeGamesHudEffectPermit permit,
            string reviewedText, CancellationToken token)
        {
            var path = permit.Effect.Path;
            var target = Path.Combine(root, path);
            var stage = target + ".fixture-stage";
            File.WriteAllText(stage, reviewedText);
            return await permit.CommitOnceAsync(this, path, Hash(reviewedText), () =>
            {
                string? preimage = null;
                if (permit.Effect.BeforeSha256 is null)
                    File.Move(stage, target, overwrite: false);
                else
                {
                    var relative = BackupRelative(permit.Index);
                    File.Replace(stage, target, Path.Combine(root, relative));
                    preimage = Identity(relative);
                }
                return new HomeGamesHudEffectReceipt(permit.Index, path, Hash(File.ReadAllText(target)), Identity(path), preimage);
            }, token);
        }
        private string Identity(string relative)
        {
            using var directory = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(root, mutable: false);
            using var entry = LinuxOriginalDownloadPaths.OpenAt(directory, relative, 0x80000UL | 0x800UL);
            return GamesHudNativeIdentityProof.Fingerprint(LinuxOriginalDownloadPaths.ReadIdentity(entry));
        }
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
    [AvaloniaFact]
    public async Task Selecting_a_scene_root_shows_the_contextual_entity_toolbar()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-entity-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(Path.Combine(project, "scenes"));
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Entity sample\"\nrun/main_scene=\"res://scenes/main.tscn\"\n");
        File.WriteAllText(Path.Combine(project, "scenes", "main.tscn"),
            "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n\n[node name=\"Sprite\" type=\"Sprite2D\" parent=\".\"]\nposition = Vector2(40, 30)\n");
        var paths = new Paths(Path.Combine(root, "profile"));
        try
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, TestContext.Current.CancellationToken);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(TestContext.Current.CancellationToken);
            await page.OpenProjectAsync(project, TestContext.Current.CancellationToken);
            await page.ActAsync("scene");
            mounted.UpdateLayout();
            var pageType = typeof(GamesWorkspacePage);
            pageType.GetField("_selectedSceneNode", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page, ".");
            var viewport = (GamesSceneViewport)pageType.GetField("_sceneViewport", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;
            viewport.SelectedPath = ".";
            // First present requests visibility (binding-first realization);
            // the layout pass then realizes the container for the second.
            pageType.GetMethod("PresentEntityToolbar", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
            mounted.UpdateLayout();
            pageType.GetMethod("PresentEntityToolbar", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
            mounted.UpdateLayout();
            var toolbar = page.GetVisualDescendants().OfType<Control>()
                .Single(c => Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "games-entity-toolbar");
            Assert.True(toolbar.IsEffectivelyVisible,
                $"Entity toolbar margin={toolbar.Margin} bounds={toolbar.Bounds}");
            Assert.True(toolbar.Margin.Left >= 0 && toolbar.Margin.Top >= 0);
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Entity_delete_button_is_enabled_only_for_a_plain_leaf_entity()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-delete-gate-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(Path.Combine(project, "scenes"));
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Delete gate\"\nrun/main_scene=\"res://scenes/main.tscn\"\n");
        File.WriteAllText(Path.Combine(project, "scenes", "main.tscn"),
            "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node3D\"]\n\n[node name=\"Door\" type=\"Node3D\" parent=\".\"]\nposition = Vector3(1, 0, 2)\n\n[node name=\"Entity\" type=\"Node\" parent=\"Door\"]\n");
        var paths = new Paths(Path.Combine(root, "profile"));
        var token = TestContext.Current.CancellationToken;
        try
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(token);
            await page.OpenProjectAsync(project, token);
            await page.ActAsync("scene");
            mounted.UpdateLayout();
            var pageType = typeof(GamesWorkspacePage);
            var viewport = (GamesSceneViewport)pageType.GetField("_sceneViewport", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;
            Button Delete() => page.GetVisualDescendants().OfType<Button>()
                .Single(c => c.Name == "games-entity-delete");
            void Select(string path)
            {
                pageType.GetField("_selectedSceneNode", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page, path);
                viewport.SelectedPath = path;
                pageType.GetMethod("PresentEntityToolbar", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
                mounted.UpdateLayout();
                pageType.GetMethod("PresentEntityToolbar", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
                mounted.UpdateLayout();
            }

            // A parent with children is outside the certified plain-leaf
            // deletion route: the button must not present as a working
            // control (native regression: Delete entity silently no-oped).
            Select("Door");
            Assert.False(Delete().IsEnabled,
                "Delete was enabled for a non-leaf entity the delete route must refuse.");
            // Its plain leaf child is exactly what the certified route accepts.
            Select("Door/Entity");
            Assert.True(Delete().IsEnabled,
                "Delete stayed disabled for a plain leaf entity.");
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Camera_settings_panel_refreshes_attach_targets_and_dismisses_on_escape()
    {
        // Regression (Astra G-03/G-06): the editor-camera panel covered its
        // own trigger, Escape did not dismiss it, and entities added while
        // it stayed open never appeared in the attach-to-entity list
        // (paths were only refreshed on toggle/reset).
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-camera-panel-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(Path.Combine(project, "scenes"));
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Camera panel\"\nrun/main_scene=\"res://scenes/main.tscn\"\n");
        File.WriteAllText(Path.Combine(project, "scenes", "main.tscn"),
            "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node3D\"]\n");
        var paths = new Paths(Path.Combine(root, "profile"));
        var token = TestContext.Current.CancellationToken;
        try
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(token);
            await page.OpenProjectAsync(project, token);
            await page.ActAsync("scene");
            mounted.UpdateLayout();
            var pageType = typeof(GamesWorkspacePage);
            bool PanelVisible() => (bool)pageType.GetField("_cameraSettingsVisible", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;
            string[] AttachPaths() => (string[])pageType.GetField("_cameraAttachPaths", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;

            await page.ActAsync("camera-settings");
            mounted.UpdateLayout();
            Assert.True(PanelVisible());
            Assert.Equal(["."], AttachPaths());

            // Add an entity while the panel stays open: the attach list
            // must reflect the current document immediately.
            await page.ActAsync("hierarchy-add");
            mounted.UpdateLayout();
            page.GetVisualDescendants().OfType<SelectingItemsControl>()
                .Single(c => c.Name == "games-component-type").SelectedItem = "Node3D";
            page.GetVisualDescendants().OfType<TextBox>()
                .Single(c => c.Name == "games-component-name").Text = "CedarNew";
            await page.ActAsync("add-component");
            mounted.UpdateLayout();
            Assert.Contains("CedarNew", AttachPaths());
            var attachBox = page.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Entity for editor camera attachment");
            Assert.Contains(attachBox.ItemsSource!.Cast<object>(), item => item.ToString() == "CedarNew (CedarNew)");

            // The panel's Close button action dismisses it too (regression:
            // camera-close was missing from the action routing list, leaving
            // a visible but dead button).
            await page.ActAsync("camera-close");
            mounted.UpdateLayout();
            Assert.False(PanelVisible());
            await page.ActAsync("camera-settings");
            mounted.UpdateLayout();
            Assert.True(PanelVisible());

            // Escape closes the panel (and is reported handled) instead of
            // falling through to maximised/preview handling.
            var handled = await (Task<bool>)pageType.GetMethod("HandleEditorShortcutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(page, [Avalonia.Input.Key.Escape, false])!;
            Assert.True(handled);
            Assert.False(PanelVisible());

            // Discard the draft so Dispose settles immediately.
            await page.ActAsync("reload");
            await page.ActAsync("reload");
            for (var pass = 0; pass < 600 && page.HasActiveWork; pass++)
            {
                mounted.UpdateLayout();
                await Task.Delay(10, token);
            }
            mounted.UpdateLayout();
            Assert.False(page.HasActiveWork, "The Games action did not settle.");
            Assert.False(page.HasDirtySource);
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Entity_delete_action_removes_the_selected_plain_leaf()
    {
        // Regression: the toolbar's entity-delete case used to dispatch a
        // nested ActAsync("delete-scene-leaf") from inside RunActionAsync,
        // which returned immediately on _busy and silently did nothing.
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-delete-leaf-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(Path.Combine(project, "scenes"));
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Delete leaf\"\nrun/main_scene=\"res://scenes/main.tscn\"\n");
        const string sceneText = "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n\n[node name=\"Crate\" type=\"Node2D\" parent=\".\"]\nposition = Vector2(4, 5)\n";
        File.WriteAllText(Path.Combine(project, "scenes", "main.tscn"), sceneText);
        var paths = new Paths(Path.Combine(root, "profile"));
        var token = TestContext.Current.CancellationToken;
        try
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(token);
            await page.OpenProjectAsync(project, token);
            await page.ActAsync("scene");
            mounted.UpdateLayout();
            var pageType = typeof(GamesWorkspacePage);
            pageType.GetField("_selectedSceneNode", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page, "Crate");
            await page.ActAsync("entity-delete");
            await page.ActAsync("source-pane");
            mounted.UpdateLayout();
            var source = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source").Text;
            Assert.DoesNotContain("Crate", source);
            Assert.True(page.HasDirtySource);

            // Discard the draft so Dispose settles immediately; save
            // persistence itself is covered by the save-scene tests.
            // Reload is two-stage: the first arms the discard, the second does it.
            await page.ActAsync("reload");
            await page.ActAsync("reload");
            for (var pass = 0; pass < 600 && page.HasActiveWork; pass++)
            {
                mounted.UpdateLayout();
                await Task.Delay(10, token);
            }
            mounted.UpdateLayout();
            Assert.False(page.HasActiveWork, "The Games action did not settle.");
            Assert.False(page.HasDirtySource);
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Hierarchy_delete_key_removes_the_selected_plain_leaf()
    {
        // Regression: rename/delete existed only on the hierarchy context
        // menu (pointer-only). With the tree focused, Delete must dispatch
        // the same certified delete-scene-leaf action as the menu/button.
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-tree-delete-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(Path.Combine(project, "scenes"));
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Tree delete\"\nrun/main_scene=\"res://scenes/main.tscn\"\n");
        File.WriteAllText(Path.Combine(project, "scenes", "main.tscn"),
            "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n\n[node name=\"Crate\" type=\"Node2D\" parent=\".\"]\nposition = Vector2(4, 5)\n");
        var paths = new Paths(Path.Combine(root, "profile"));
        var token = TestContext.Current.CancellationToken;
        try
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(token);
            await page.OpenProjectAsync(project, token);
            await page.ActAsync("scene");
            mounted.UpdateLayout();
            var pageType = typeof(GamesWorkspacePage);
            pageType.GetField("_selectedSceneNode", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page, "Crate");
            var nodes = page.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.SelectingItemsControl>()
                .Single(c => c.Name == "games-authoring-nodes");
            nodes.RaiseEvent(new Avalonia.Input.KeyEventArgs
            {
                RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                Key = Avalonia.Input.Key.Delete,
            });
            for (var pass = 0; pass < 600 && page.HasActiveWork; pass++)
            {
                mounted.UpdateLayout();
                await Task.Delay(10, token);
            }
            await page.ActAsync("source-pane");
            mounted.UpdateLayout();
            var source = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source").Text;
            Assert.DoesNotContain("Crate", source);
            Assert.True(page.HasDirtySource);

            await page.ActAsync("reload");
            await page.ActAsync("reload");
            for (var pass = 0; pass < 600 && page.HasActiveWork; pass++)
            {
                mounted.UpdateLayout();
                await Task.Delay(10, token);
            }
            Assert.False(page.HasActiveWork, "The Games action did not settle.");
            Assert.False(page.HasDirtySource);
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Strip_folder_action_toggles_the_asset_drawer()
    {
        // Regression: strip-folder used to dispatch a nested
        // ActAsync("asset-drawer-toggle") from inside RunActionAsync,
        // which returned immediately on _busy and silently did nothing.
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-strip-folder-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n");
        var paths = new Paths(Path.Combine(root, "profile"));
        var token = TestContext.Current.CancellationToken;
        try
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(token);
            await page.OpenProjectAsync(project, token);
            mounted.UpdateLayout();
            var drawerField = typeof(GamesWorkspacePage).GetField("_showAssetDrawer", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var before = (bool)drawerField.GetValue(page)!;
            await page.ActAsync("strip-folder");
            mounted.UpdateLayout();
            Assert.NotEqual(before, (bool)drawerField.GetValue(page)!);
            for (var pass = 0; pass < 600 && page.HasActiveWork; pass++)
            {
                mounted.UpdateLayout();
                await Task.Delay(10, token);
            }
            Assert.False(page.HasActiveWork, "The Games action did not settle.");
        }
        finally { Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Dirty_draft_play_refusal_is_presented_in_run_output()
    {
        // Regression: a run-engine refusal (unsaved draft) only reached the
        // bottom status label, which sits below the asset drawer and is
        // clipped at short window heights - Play looked dead. The refusal
        // must land in the run output with the output pane shown.
        var root = Path.Combine(Path.GetTempPath(), "9to1-games-dirty-play-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(Path.Combine(project, "scenes"));
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Dirty play\"\nrun/main_scene=\"res://scenes/main.tscn\"\n");
        File.WriteAllText(Path.Combine(project, "scenes", "main.tscn"),
            "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n");
        var paths = new Paths(Path.Combine(root, "profile"));
        var token = TestContext.Current.CancellationToken;
        try
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token);
            using var mounted = new MountedPage(page);
            await page.InitializeAsync(token);
            await page.OpenProjectAsync(project, token);
            await page.ActAsync("scene");
            await page.ActAsync("source-pane");
            mounted.UpdateLayout();
            var source = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-source");
            source.Text += "; unsaved edit\n";
            Assert.True(page.HasDirtySource);
            await page.ActAsync("run-engine");
            mounted.UpdateLayout();
            var output = page.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "games-output");
            Assert.True(output.IsEffectivelyVisible, "The output pane holding the refusal is not visible.");
            Assert.DoesNotContain("Save the current draft", output.Text);
            var summary = page.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "games-diagnostic-summary");
            Assert.Contains("Save the current draft", summary.Text);

            // Discard via two-stage reload so Dispose settles cleanly.
            await page.ActAsync("reload");
            await page.ActAsync("reload");
            for (var pass = 0; pass < 600 && page.HasActiveWork; pass++)
            {
                mounted.UpdateLayout();
                await Task.Delay(10, token);
            }
            Assert.False(page.HasActiveWork, "The Games action did not settle.");
            Assert.False(page.HasDirtySource);
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class UnstartedFactory : IBrowseAppContentFactory
    { public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request) => throw new InvalidOperationException("Registration must not start a session."); }
}
