using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesWorkspaceSprintTests
{
    public static bool IsLinux => OperatingSystem.IsLinux();
    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "state.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }
    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-sprint-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public Paths Paths { get; }
        public Rig(bool withScene = true)
        {
            Directory.CreateDirectory(Project);
            Paths = new(Path.Combine(Root, "profile"));
            File.WriteAllText(Path.Combine(Project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Disposable Games workflow\"\n");
            File.WriteAllText(Path.Combine(Project, "main.gd"), "extends Node\n# inspect this second line\n# third line\n");
            File.WriteAllText(Path.Combine(Project, "notes.txt"), "extends Node\n# inspect this second line\n# third line\n");
            if (withScene)
                File.WriteAllText(Path.Combine(Project, "main.tscn"), "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://main.gd\" id=\"1_main\"]\n\n[node name=\"Main\" type=\"Node\"]\nscript = ExtResource(\"1_main\")\n");
            File.WriteAllBytes(Path.Combine(Project, "sprite.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII="));
        }
        public void SaveRuntime(string executable, string? selectedFile = null)
        {
            var directory = Path.Combine(Paths.DataDirectory, "Games"); Directory.CreateDirectory(directory);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test"))).ToLowerInvariant();
            File.WriteAllText(Path.Combine(directory, "workspace-" + hash + ".json"),
                JsonSerializer.Serialize(new { Schema = 1, Executable = executable, SelectedRoot = Project, SelectedFile = selectedFile }));
        }
        public void Dispose() => Directory.Delete(Root, true);
    }
    private sealed class Mount : IDisposable
    {
        private readonly Window _window;
        public Mount(Control page, int width = 1180, int height = 900)
        {
            _window = new Window { Content = page, Width = width, Height = height };
            _window.Show();
            // Hit testing follows the active headless window. Earlier tests in the
            // assembly may have left another window active, which would make this
            // window's rendered tree unreachable even though it is visible.
            _window.Activate();
            Refresh();
        }
        public void Refresh()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
            // Paint this window's frame, then run the jobs it queued, so hit
            // testing sees the layout the action just produced rather than the
            // frame before it. Capture is per window, unlike a global render tick.
            _window.CaptureRenderedFrame()?.Dispose();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
        }
        /// <summary>The actual rendered window, for input hit testing and pointer input.</summary>
        internal Visual? Hit(Point point) => _window.InputHitTest(point) as Visual;
        /// <summary>The control's centre in window coordinates after the last layout pass.</summary>
        internal Point Center(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, _window)
            ?? throw new InvalidOperationException("The control is not attached to the test window.");
        /// <summary>Dispatches real pointer input through the window rather than invoking a handler.</summary>
        internal void Click(Control control)
        {
            var point = Center(control);
            _window.MouseMove(point);
            _window.MouseDown(point, MouseButton.Left);
            _window.MouseUp(point, MouseButton.Left);
            Refresh();
        }
        internal void PressEscape()
        {
            _window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
            _window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
            Refresh();
        }
        /// <summary>Types through the window's text input, as a keyboard does,
        /// rather than assigning a control's Text property.</summary>
        internal void Type(string text)
        {
            foreach (var character in text)
            {
                _window.KeyTextInput(character.ToString());
                Refresh();
            }
        }
        public void Dispose() => _window.Close();
    }
    private static T Control<T>(GamesWorkspacePage page, string key) where T : Control
    {
        var matches = page.AuthoredControls().OfType<T>().Where(c => c.Name == "games-" + key).ToArray();
        return matches.Length == 1 ? matches[0]
            : throw new InvalidOperationException($"Expected one mounted {typeof(T).Name} named games-{key}; found {matches.Length}. "
                + "Materialized controls: " + string.Join(", ", page.AuthoredControls().OfType<Control>()
                    .Select(c => c.Name).Where(name => name is not null).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
    }
    private static IStorageFile StorageFile(string path)
    {
        // The maintained Avalonia local storage item, as returned by the native
        // picker. Only the returned-item continuation is exercised here.
        var type = typeof(IStorageFile).Assembly.GetType("Avalonia.Platform.Storage.FileIO.BclStorageFile")
            ?? throw new InvalidOperationException("The maintained local storage-file type is unavailable.");
        return (IStorageFile)(Activator.CreateInstance(type, new FileInfo(path))
            ?? throw new InvalidOperationException("The actual local storage file was not created."));
    }

    private static void ChooseFile(GamesWorkspacePage page, string relative)
    {
        var list = Control<SelectingItemsControl>(page, "files");
        list.SelectedItem = list.Items.Cast<object>().Single(x => x.ToString()!.EndsWith(" · " + relative, StringComparison.Ordinal));
    }
    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n')
        .Select(line => line.TrimEnd()).Where(line => line.Length > 0).ToArray();
    private static async Task Settle(GamesWorkspacePage page)
    {
        if (page.HasDirtySource) { await page.ActAsync("reload"); await page.ActAsync("reload"); }
    }

    [AvaloniaFact]
    public async Task Create_edit_refresh_and_reopen_preserve_the_selected_source_and_refuse_collisions()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using (var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var mount = new Mount(page);
            try
            {
                await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token); mount.Refresh();
                await page.ActAsync("assets"); mount.Refresh();
                await page.ActAsync("contents-add"); mount.Refresh();
                Control<TextBox>(page, "new-path").Text = "scripts";
                await page.ActAsync("new-folder");
                Assert.True(Directory.Exists(Path.Combine(rig.Project, "scripts")));
                Control<TextBox>(page, "new-path").Text = "scripts/new_script.cs";
                await page.ActAsync("new-script"); mount.Refresh();
                await page.ActAsync("development"); mount.Refresh();
                var source = Control<TextBox>(page, "source");
                Assert.Equal("using Godot;\n\npublic partial class new_script : Node\n{\n}\n", source.Text);
                source.Text += "// authored test edit\n";
                await page.ActAsync("assets"); mount.Refresh();
                Control<TextBox>(page, "new-path").Text = "blocked.cs";
                await page.ActAsync("new-script");
                Assert.False(File.Exists(Path.Combine(rig.Project, "blocked.cs"))); Assert.True(page.HasDirtySource);
                await page.ActAsync("save"); await page.ActAsync("refresh");
                await page.ActAsync("development"); mount.Refresh();
                Assert.Contains("authored test edit", source.Text);
                Assert.Equal("scripts/new_script.cs", Control<TextBlock>(page, "file-heading").Text);
                await page.ActAsync("assets"); mount.Refresh();
                Control<TextBox>(page, "new-path").Text = "scripts/new_script.cs";
                await page.ActAsync("new-script");
                Assert.Contains("already exists", Control<TextBlock>(page, "status").Text);
                Assert.Contains("authored test edit", File.ReadAllText(Path.Combine(rig.Project, "scripts/new_script.cs")));
            }
            finally { await Settle(page); }
        }
        using var reopened = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var reopenedMount = new Mount(reopened);
        await reopened.InitializeAsync(token); reopenedMount.Refresh();
        Assert.Equal("scripts/new_script.cs", Control<TextBlock>(reopened, "file-heading").Text);
        Assert.Contains("authored test edit", Control<TextBox>(reopened, "source").Text);
    }

    [AvaloniaFact]
    public async Task Scene_outline_opens_its_real_script_and_line_navigation_preserves_text()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page, 700);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token); mount.Refresh();
        await page.ActAsync("assets"); mount.Refresh();
        Control<SelectingItemsControl>(page, "file-kind").SelectedIndex = 2; mount.Refresh();
        Assert.Single(Control<SelectingItemsControl>(page, "files").Items);
        await page.ActAsync("open-file"); mount.Refresh();
        await page.ActAsync("assets"); mount.Refresh();
        Assert.Single(Control<SelectingItemsControl>(page, "scene-nodes").Items);
        Assert.True(Control<Button>(page, "open-node-script").IsEffectivelyEnabled);
        await page.ActAsync("open-node-script");
        await page.ActAsync("development"); mount.Refresh();
        Assert.Equal("main.gd", Control<TextBlock>(page, "file-heading").Text);
        var input = Control<TextBox>(page, "source");
        var original = input.Text;
        Control<TextBox>(page, "go-line").Text = "2";
        await page.ActAsync("go-to-line");
        Assert.Equal("# inspect this second line", input.SelectedText);
        Assert.Equal(original, input.Text); Assert.False(page.HasDirtySource);
        await page.ActAsync("view-scene"); mount.Refresh();
        Assert.Equal("main.tscn", Control<TextBlock>(page, "file-heading").Text);
        Assert.Contains("[node name=\"Main\"", input.SelectedText);
    }

    [AvaloniaFact]
    public async Task Asset_preview_reopens_and_a_corrupt_remembered_image_keeps_Games_usable()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using (var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var mount = new Mount(page);
            await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token); mount.Refresh();
            await page.ActAsync("assets"); mount.Refresh();
            ChooseFile(page, "sprite.png"); await page.ActAsync("open-file"); mount.Refresh();
            Assert.Equal("sprite.png", Control<TextBlock>(page, "file-heading").Text);
            await page.ActAsync("assets"); mount.Refresh();
            Assert.NotNull(Control<Image>(page, "asset-preview").Source);
            Assert.Contains("1 × 1", Control<TextBlock>(page, "asset-info").Text);
            Assert.True(page.PrepareToClose());
        }
        // Header admission is real in the headless test host; its bitmap decoder is a
        // stub. Native decoder behaviour belongs to the separate native-window probe.
        var corrupt = File.ReadAllBytes(Path.Combine(rig.Project, "sprite.png"))[..12];
        File.WriteAllBytes(Path.Combine(rig.Project, "sprite.png"), corrupt);
        using var reopened = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var reopenedMount = new Mount(reopened);
        await reopened.InitializeAsync(token); reopenedMount.Refresh();
        await reopened.ActAsync("assets"); reopenedMount.Refresh();
        Assert.Contains("Preview unavailable", Control<TextBlock>(reopened, "asset-info").Text);
        Assert.Null(Control<Image>(reopened, "asset-preview").Source);
        ChooseFile(reopened, "main.gd"); await reopened.ActAsync("open-file");
        await reopened.ActAsync("development"); reopenedMount.Refresh();
        Assert.Equal("main.gd", Control<TextBlock>(reopened, "file-heading").Text);
        Assert.False(Control<TextBox>(reopened, "source").IsReadOnly);
    }

    [AvaloniaFact(SkipUnless = nameof(IsLinux), Skip = "Linux process fixture, separate from real-engine qualification.")]
    public async Task Zero_exit_parser_error_is_reported_and_opens_its_source_line()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var executable = Path.Combine(rig.Root, "godot-output-fixture");
        File.WriteAllText(executable, "#!/bin/sh\nprintf 'SCRIPT ERROR: Parse Error: deliberate fixture\\n   at: GDScript::reload (res://main.gd:2)\\n' >&2\nexit 0\n");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        rig.SaveRuntime(executable);
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.ActAsync("development");
        await page.ActAsync("toggle-output"); await page.ActAsync("check"); mount.Refresh();
        Assert.Contains("1 errors", Control<TextBlock>(page, "diagnostic-summary").Text);
        Assert.Contains("code 0", Control<TextBlock>(page, "status").Text);
        Assert.Contains("reported errors", Control<TextBlock>(page, "status").Text);
        Assert.Single(Control<SelectingItemsControl>(page, "diagnostics").Items);
        await page.ActAsync("open-diagnostic"); mount.Refresh();
        Assert.Equal("main.gd", Control<TextBlock>(page, "file-heading").Text);
        Assert.Equal("# inspect this second line", Control<TextBox>(page, "source").SelectedText);
    }

    [AvaloniaFact]
    public async Task Help_handoff_captures_unsaved_source_and_refuses_navigation_after_a_later_edit()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var entered = new TaskCompletionSource<GodotHelpRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var navigations = new List<string>();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            navigate: (route, _) => { navigations.Add(route); return true; },
            prepareHelp: async (request, cancellation) => { entered.TrySetResult(request); return await release.Task.WaitAsync(cancellation); });
        using var mount = new Mount(page);
        Task? preparing = null;
        try
        {
            await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
            // A script is its own code document now; the help handoff uses an
            // ordinary editable project text file that stays in Manage Game.
            var files = Control<SelectingItemsControl>(page, "files");
            files.SelectedItem = files.Items.Cast<object>().Single(item =>
                item.ToString()!.Contains("notes.txt", StringComparison.Ordinal));
            await page.ActAsync("open-file"); mount.Refresh();
            var input = Control<TextBox>(page, "source");
            input.Text += "# unsaved explanation context\n";
            var captured = page.CaptureHelpRequest();
            Assert.True(captured.HasUnsavedChanges); Assert.True(page.IsHelpRequestCurrent(captured));
            preparing = page.ActAsync("prepare-help");
            var request = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(captured, request); Assert.True(input.IsReadOnly);
            input.Text += "# later edit during asynchronous preparation\n";
            Assert.False(page.IsHelpRequestCurrent(captured));
            release.TrySetResult("9to1://spaces"); await preparing;
            Assert.Empty(navigations);
            Assert.True(page.HasDirtySource);
            Assert.DoesNotContain("unsaved explanation context", File.ReadAllText(Path.Combine(rig.Project, "notes.txt")));
            Assert.Contains("source changed", Control<TextBlock>(page, "status").Text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            release.TrySetResult("9to1://spaces");
            if (preparing is not null) await preparing.WaitAsync(TimeSpan.FromSeconds(5), token);
            // Explicit disposable-fixture cleanup must not mask an earlier assertion
            // with the production refusal to retire a dirty or active editor.
            if (page.HasDirtySource) Control<TextBox>(page, "source").Text = File.ReadAllText(Path.Combine(rig.Project, "notes.txt"));
            page.PersistDraftNow();
        }
    }

    [AvaloniaFact]
    public async Task Create_project_writes_a_real_godot_project_in_an_empty_folder_and_opens_its_scene()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        var folder = Path.Combine(rig.Root, "new-game");
        Directory.CreateDirectory(folder);
        var created = await page.CreateProjectAsync(folder, null, token);
        mount.Refresh();
        Assert.Equal(folder, created.Root);
        Assert.Equal("new-game", created.Name);
        var configuration = File.ReadAllText(Path.Combine(folder, "project.godot"));
        Assert.Contains("config/name=\"new-game\"", configuration);
        Assert.Contains("run/main_scene=\"res://scenes/main.tscn\"", configuration);
        // The created project must not paint the engine's branded boot splash into the
        // embedded viewport; the boot surface uses the native neutral canvas colour.
        Assert.Contains("boot_splash/show_image=false", configuration);
        Assert.Contains("boot_splash/bg_color=Color(0.09, 0.09, 0.09, 1)", configuration);
        // A new project is a 9to1 project: the bounded manifest sits beside the
        // engine project and both files open the same root.
        var manifestText = File.ReadAllText(Path.Combine(folder, "project.9to1game"));
        Assert.Contains("\"schema\": \"9to1.game-project\"", manifestText);
        Assert.Contains("\"version\": 1", manifestText);
        Assert.Contains("\"project\": \"project.godot\"", manifestText);
        var newScene = File.ReadAllText(Path.Combine(folder, "scenes/main.tscn"));
        Assert.Contains("[node name=\"Main\" type=\"Node2D\"]", newScene);
        // New projects must use metadata identifiers Godot accepts; a digit-leading
        // key made the engine report two errors and drop the saved level style.
        Assert.Contains("metadata/_9to1_level = true", newScene);
        Assert.Contains("metadata/_9to1_lighting_style = \"in_world\"", newScene);
        Assert.Contains(created.Files, file => file.RelativePath == "scenes/main.tscn"
            && file.Kind == Haven.Application.Games.GodotFileKind.Scene && file.CanEdit);
        Assert.Equal("new-game", Control<TextBlock>(page, "project").Text);
        Assert.Contains("Created a game project", Control<TextBlock>(page, "status").Text);
        // The project is admitted, so the Projects destination lists it and the Scene
        // destination holds its scene without leaving Games for the Dev app.
        await page.ActAsync("projects"); mount.Refresh();
        Assert.Equal(folder, Control<TextBlock>(page, "location").Text);
        Assert.Contains(Control<SelectingItemsControl>(page, "recent").Items.Cast<object>(),
            item => item.ToString()!.Contains(folder, StringComparison.Ordinal));

        var occupied = Path.Combine(rig.Root, "occupied");
        Directory.CreateDirectory(occupied);
        File.WriteAllText(Path.Combine(occupied, "existing.txt"), "keep this file");
        await Assert.ThrowsAsync<InvalidDataException>(() => page.CreateProjectAsync(occupied, "Other", token));
        Assert.Equal("keep this file", File.ReadAllText(Path.Combine(occupied, "existing.txt")));
        Assert.False(File.Exists(Path.Combine(occupied, "project.godot")));
    }

    [AvaloniaFact]
    public async Task Opening_the_manifest_entry_point_reaches_the_same_recent_project()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        var folder = Path.Combine(rig.Root, "manifest-entry");
        Directory.CreateDirectory(folder);
        await page.CreateProjectAsync(folder, null, token); mount.Refresh();
        // Opening the 9to1 manifest resolves the same canonical root as the engine
        // entry point, so the recent list keeps one entry, not a duplicate alias.
        await page.OpenProjectAsync(Path.Combine(folder, "project.9to1game"), token); mount.Refresh();
        await page.ActAsync("projects"); mount.Refresh();
        Assert.Equal(folder, Control<TextBlock>(page, "location").Text);
        Assert.Equal("manifest-entry", Control<TextBlock>(page, "project").Text);
        var recent = Control<SelectingItemsControl>(page, "recent").Items.Cast<object>().ToArray();
        Assert.Single(recent);
        Assert.Contains(folder, recent[0]!.ToString()!);
        await page.OpenProjectAsync(Path.Combine(folder, "project.godot"), token); mount.Refresh();
        await page.ActAsync("projects"); mount.Refresh();
        Assert.Single(Control<SelectingItemsControl>(page, "recent").Items.Cast<object>());
    }

    [AvaloniaFact]
    public async Task The_native_open_picker_distinguishes_both_project_formats_and_opens_the_returned_entry()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        File.WriteAllText(Path.Combine(rig.Project, "project.9to1game"),
            "{\"schema\": \"9to1.game-project\", \"version\": 1, \"id\": \"" +
            Guid.NewGuid().ToString("N") + "\", \"name\": \"Picker fixture\", " +
            "\"engine\": { \"project\": \"project.godot\" }, \"metadata\": {} }");
        FilePickerOpenOptions? captured = null;
        await page.OpenProjectFromPickerAsync(options =>
        {
            captured = options;
            return Task.FromResult<IReadOnlyList<IStorageFile>>(
                [StorageFile(Path.Combine(rig.Project, "project.9to1game"))]);
        }, token); mount.Refresh();
        Assert.NotNull(captured);
        Assert.False(captured.AllowMultiple);
        Assert.Equal("Open existing game project", captured.Title);
        Assert.Equal(2, captured.FileTypeFilter!.Count);
        Assert.Equal("Native game project", captured.FileTypeFilter![0].Name);
        Assert.Equal(["project.9to1game"], captured.FileTypeFilter![0].Patterns);
        Assert.Equal("Compatible engine project", captured.FileTypeFilter![1].Name);
        Assert.Equal(["project.godot"], captured.FileTypeFilter![1].Patterns);
        // The manifest entry point resolves the engine project's own identity.
        Assert.Equal("Disposable Games workflow", Control<TextBlock>(page, "project").Text);
        await page.ActAsync("projects"); mount.Refresh();
        Assert.Equal(rig.Project, Control<TextBlock>(page, "location").Text);
        Assert.Single(Control<SelectingItemsControl>(page, "recent").Items.Cast<object>());
        // A dismissed picker changes nothing; the admitted project stays visible.
        await page.OpenProjectFromPickerAsync(
            _ => Task.FromResult<IReadOnlyList<IStorageFile>>([]), token); mount.Refresh();
        await page.ActAsync("projects"); mount.Refresh();
        Assert.Equal(rig.Project, Control<TextBlock>(page, "location").Text);
        Assert.Equal("Disposable Games workflow", Control<TextBlock>(page, "project").Text);
    }

    private static async Task SettleAsync(GamesWorkspacePage page, Mount mount, CancellationToken token)
    {
        for (var pass = 0; pass < 600; pass++)
        {
            mount.Refresh();
            if (!page.HasActiveWork) return;
            await Task.Delay(10, token);
        }
        mount.Refresh();
        Assert.False(page.HasActiveWork, "The Games action did not settle.");
    }

    private sealed class FailingScriptWorkspace : IGodotProjectWorkspace, IGodotProjectFileOperations, IGodotProjectBootstrap, IGodotLevelRuntimeInstaller, IGodotCsharpProjectScaffolder, IGodotSourceWriteCapacity
    {
        private readonly LocalGodotProjectWorkspace _inner = new();
        public long MaximumSourceUtf8Bytes => LocalGodotProjectWorkspace.MaximumSourceBytes;
        public Task<GodotProjectSnapshot> OpenAsync(string selectedPath, CancellationToken token = default) => _inner.OpenAsync(selectedPath, token);
        public Task<GodotSourceSnapshot> ReadAsync(string root, string relativePath, CancellationToken token = default) => _inner.ReadAsync(root, relativePath, token);
        public Task<GodotSourceSnapshot> SaveAsync(string root, GodotSourceSnapshot expected, string text, CancellationToken token = default) => _inner.SaveAsync(root, expected, text, token);
        public Task<GodotSourceSnapshot> CreateSourceAsync(string root, string relativePath, string text, CancellationToken token = default) =>
            relativePath == "scripts/Main.cs"
                ? throw new IOException("Simulated starter script failure.")
                : _inner.CreateSourceAsync(root, relativePath, text, token);
        public Task CreateDirectoryAsync(string root, string relativePath, CancellationToken token = default) => _inner.CreateDirectoryAsync(root, relativePath, token);
        public Task<GodotProjectFile> ImportAssetAsync(string root, string sourcePath, string relativePath, CancellationToken token = default) => _inner.ImportAssetAsync(root, sourcePath, relativePath, token);
        public Task<GodotAssetPreview> ReadAssetPreviewAsync(string root, string relativePath, CancellationToken token = default) => _inner.ReadAssetPreviewAsync(root, relativePath, token);
        public Task<GodotSourceSnapshot> CreateProjectAsync(string selectedFolder, string projectName, string mainSceneRelativePath, CancellationToken token = default) => _inner.CreateProjectAsync(selectedFolder, projectName, mainSceneRelativePath, token);
        public Task<GodotLevelRuntimeSnapshot> EnsureLevelRuntimeAsync(string root, CancellationToken token = default) => _inner.EnsureLevelRuntimeAsync(root, token);
        public Task<GodotCsharpProjectSnapshot> EnsureCsharpProjectAsync(string root, string sdkVersion, string targetFramework, string? projectName = null, CancellationToken token = default) => _inner.EnsureCsharpProjectAsync(root, sdkVersion, targetFramework, projectName, token);
    }

    [AvaloniaFact]
    public async Task New_game_dialog_creates_a_managed_project_from_a_name_and_registers_it()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var managed = Path.Combine(rig.Root, "Games");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token, managedProjectsParent: () => managed);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        // Primary action on the empty Projects state is discoverable and opens
        // the one Name + destination flow; no folder is prepared anywhere first.
        mount.Click(Control<Button>(page, "new-project"));
        await SettleAsync(page, mount, token);
        Assert.True(page.IsNewProjectOpen);
        Assert.Equal(managed, Control<TextBlock>(page, "new-project-destination").Text);
        Assert.False(Directory.Exists(managed));
        mount.Click(Control<TextBox>(page, "new-project-name"));
        mount.Type("Star Garden"); mount.Refresh();
        Assert.Equal("Star Garden", Control<TextBox>(page, "new-project-name").Text);
        mount.Click(Control<Button>(page, "project-create"));
        await SettleAsync(page, mount, token);
        var root = Path.Combine(managed, "Star Garden");
        Assert.False(page.IsNewProjectOpen);
        Assert.True(File.Exists(Path.Combine(root, "project.godot")));
        Assert.True(File.Exists(Path.Combine(root, "project.9to1game")));
        var scene = File.ReadAllText(Path.Combine(root, "scenes", "main.tscn"));
        Assert.Contains("[node name=\"Main\" type=\"Node2D\"]", scene);
        var script = File.ReadAllText(Path.Combine(root, "scripts", "Main.cs"));
        Assert.Contains("public partial class Main : Node2D", script);
        var hud = File.ReadAllText(Path.Combine(root, "Hud", "main.cui"));
        // The shared UI editor's static preview requires exactly one
        // top-level Page (DEVCP003); a bare Container root must never regress.
        Assert.Contains("<Cui version=\"1\">", hud);
        Assert.Equal(2, hud.Split("<Page ", StringSplitOptions.None).Length);
        Assert.Contains("Star Garden", hud);
        // The shared UI editor's real static preview compiler must admit the
        // starter HUD (named font weights, literal attributes, one Page).
        var preview = HavenOS.Apps.Dev.DeveloperCuiDraftPreviewCompiler.Compile("Hud/main.cui", hud);
        Assert.True(preview.Succeeded,
            string.Join(Environment.NewLine, preview.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.Contains("Created a game project", Control<TextBlock>(page, "status").Text);
        // Registration: the project is the open project and the one recent entry.
        await page.ActAsync("projects"); mount.Refresh();
        Assert.Equal(root, Control<TextBlock>(page, "location").Text);
        Assert.Single(Control<SelectingItemsControl>(page, "recent").Items.Cast<object>());
        Assert.Contains(root, Control<SelectingItemsControl>(page, "recent").Items.Cast<object>().Single().ToString()!);
        // Reopen through the manifest entry point keeps the same single identity.
        await page.OpenProjectAsync(Path.Combine(root, "project.9to1game"), token); mount.Refresh();
        await page.ActAsync("projects"); mount.Refresh();
        Assert.Single(Control<SelectingItemsControl>(page, "recent").Items.Cast<object>());
        Assert.Equal(root, Control<TextBlock>(page, "location").Text);
        Assert.Equal("Star Garden", Control<TextBlock>(page, "project").Text);
    }

    [AvaloniaFact]
    public async Task Named_creation_supports_a_3d_main_scene()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token, managedProjectsParent: () => rig.Root);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        var created = await page.CreateNamedProjectAsync("Deep Space", rig.Root, "3d", token);
        mount.Refresh();
        var root = Path.Combine(rig.Root, "Deep Space");
        Assert.Equal(root, created.Root);
        Assert.Contains("[node name=\"Main\" type=\"Node3D\"]",
            File.ReadAllText(Path.Combine(root, "scenes", "main.tscn")));
        Assert.Contains("run/main_scene=\"res://scenes/main.tscn\"",
            File.ReadAllText(Path.Combine(root, "project.godot")));
        Assert.True(File.Exists(Path.Combine(root, "scripts", "Main.cs")));
        Assert.Contains("public partial class Main : Node3D",
            File.ReadAllText(Path.Combine(root, "scripts", "Main.cs")));
        Assert.True(File.Exists(Path.Combine(root, "Hud", "main.cui")));
    }

    [AvaloniaFact]
    public async Task New_game_dialog_refuses_an_invalid_name_without_creating_anything()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var managed = Path.Combine(rig.Root, "Games");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token, managedProjectsParent: () => managed);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        mount.Click(Control<Button>(page, "new-project"));
        await SettleAsync(page, mount, token);
        mount.Click(Control<TextBox>(page, "new-project-name"));
        mount.Type("Bad/name"); mount.Refresh();
        mount.Click(Control<Button>(page, "project-create"));
        await SettleAsync(page, mount, token);
        Assert.True(page.IsNewProjectOpen, "A refused name must keep the dialog open for correction.");
        Assert.Contains("without", Control<TextBlock>(page, "new-project-notice").Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Bad/name", Control<TextBox>(page, "new-project-name").Text);
        Assert.False(Directory.Exists(managed), "An invalid name must not create the destination or any project folder.");
        Assert.Equal("Create or open a project", Control<TextBlock>(page, "empty-title").Text);
        // Escape cancels the same dialog without creating anything.
        mount.PressEscape();
        Assert.False(page.IsNewProjectOpen);
        Assert.False(Directory.Exists(managed));
        // And Cancel closes a reopened dialog the same way, keeping no phantom.
        mount.Click(Control<Button>(page, "new-project"));
        await SettleAsync(page, mount, token);
        Assert.True(page.IsNewProjectOpen);
        mount.Click(Control<Button>(page, "project-create-cancel"));
        await SettleAsync(page, mount, token);
        Assert.False(page.IsNewProjectOpen);
        Assert.False(Directory.Exists(managed));
        Assert.Equal("Create or open a project", Control<TextBlock>(page, "empty-title").Text);
    }

    [AvaloniaFact]
    public async Task Named_creation_refuses_occupied_and_existing_project_destinations_untouched()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token, managedProjectsParent: () => rig.Root);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        var occupied = Path.Combine(rig.Root, "Kept");
        Directory.CreateDirectory(occupied);
        File.WriteAllText(Path.Combine(occupied, "keep.txt"), "keep this file");
        var occupiedError = await Assert.ThrowsAsync<InvalidDataException>(
            () => page.CreateNamedProjectAsync("Kept", rig.Root, "2d", token));
        Assert.Contains("not empty", occupiedError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("keep this file", File.ReadAllText(Path.Combine(occupied, "keep.txt")));
        Assert.False(File.Exists(Path.Combine(occupied, "project.godot")));
        var existing = Path.Combine(rig.Root, "Already");
        Directory.CreateDirectory(existing);
        File.WriteAllText(Path.Combine(existing, "project.godot"), "config_version=5\n");
        var existingError = await Assert.ThrowsAsync<InvalidDataException>(
            () => page.CreateNamedProjectAsync("Already", rig.Root, "2d", token));
        Assert.Contains("Open existing project", existingError.Message, StringComparison.Ordinal);
        Assert.Equal("Create or open a project", Control<TextBlock>(page, "empty-title").Text);
    }

    [AvaloniaFact]
    public async Task A_scaffold_failure_removes_the_partial_project_and_registers_nothing()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var managed = Path.Combine(rig.Root, "Games");
        Directory.CreateDirectory(managed);
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            workspace: new FailingScriptWorkspace(), managedProjectsParent: () => managed);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => page.CreateNamedProjectAsync("Partial", managed, "2d", token));
        Assert.Contains("were removed", error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(managed, "Partial")),
            "The folder Games created for the failed project must be removed again.");
        Assert.Empty(Directory.EnumerateFileSystemEntries(managed));
        mount.Refresh();
        Assert.Equal("Create or open a project", Control<TextBlock>(page, "empty-title").Text);
        var stateFiles = Directory.Exists(rig.Paths.DataDirectory)
            ? Directory.GetFiles(rig.Paths.DataDirectory, "*", SearchOption.AllDirectories)
            : [];
        Assert.DoesNotContain(stateFiles, file => File.ReadAllText(file).Contains("Partial", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Creation_registers_the_project_in_Files_through_the_build_handoff_and_reports_the_outcome()
    {
        var token = TestContext.Current.CancellationToken;
        // Registered: the handoff returns an address for the starter script.
        using (var rig = new Rig())
        {
            string? seenRoot = null, seenScript = null;
            using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
                resolveBuildScript: (root, script, _) =>
                {
                    seenRoot = root; seenScript = script;
                    return Task.FromResult(new Haven.Desktop.Services.GamesBuildScriptHandoff.OpenDecision(
                        Haven.Core.AppContentAddress.Parse("9to1://dev")));
                });
            using var mount = new Mount(page);
            await page.InitializeAsync(token); mount.Refresh();
            var created = await page.CreateNamedProjectAsync("Registered Garden", rig.Root, "2d", token);
            mount.Refresh();
            Assert.Equal(created.Root, seenRoot);
            Assert.Equal("scripts/Main.cs", seenScript);
            Assert.Contains("Registered in Files.", Control<TextBlock>(page, "status").Text, StringComparison.Ordinal);
        }
        // Declined: no Files claim is made; the declined notice reaches the status.
        using (var rig = new Rig())
        {
            using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
                resolveBuildScript: (_, _, _) => Task.FromResult(
                    new Haven.Desktop.Services.GamesBuildScriptHandoff.OpenDecision(null,
                        Haven.Desktop.Services.GamesBuildScriptHandoff.DeclinedApproval.Setup)));
            using var mount = new Mount(page);
            await page.InitializeAsync(token); mount.Refresh();
            await page.CreateNamedProjectAsync("Declined Garden", rig.Root, "2d", token);
            mount.Refresh();
            var status = Control<TextBlock>(page, "status").Text ?? "";
            Assert.Contains("Build registration declined.", status, StringComparison.Ordinal);
            Assert.DoesNotContain("Registered in Files.", status, StringComparison.Ordinal);
            Assert.Contains("listed in Games.", status, StringComparison.Ordinal);
        }
    }

    [AvaloniaFact]
    public async Task Saving_an_existing_engine_project_as_a_9to1_project_adds_only_the_manifest()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token);
        await page.OpenProjectAsync(rig.Project, token); mount.Refresh();
        var engine = File.ReadAllBytes(Path.Combine(rig.Project, "project.godot"));
        Assert.False(File.Exists(Path.Combine(rig.Project, "project.9to1game")));
        await page.ActAsync("save-native"); mount.Refresh();
        Assert.True(File.Exists(Path.Combine(rig.Project, "project.9to1game")));
        Assert.Equal(engine, File.ReadAllBytes(Path.Combine(rig.Project, "project.godot")));
        var manifest = File.ReadAllText(Path.Combine(rig.Project, "project.9to1game"));
        Assert.Contains("\"schema\": \"9to1.game-project\"", manifest);
        Assert.Contains("\"name\": \"Disposable Games workflow\"", manifest);
        Assert.Contains("Saved project.9to1game", Control<TextBlock>(page, "status").Text);
        await page.ActAsync("assets"); mount.Refresh();
        var choices = Control<SelectingItemsControl>(page, "files").Items.Cast<object>().Select(x => x!.ToString()!).ToArray();
        Assert.Contains(choices, x => x.EndsWith(" · project.9to1game", StringComparison.Ordinal));
        // A second explicit save refuses to replace the published manifest and
        // reports the next action instead of accumulating duplicate identity.
        await page.ActAsync("save-native"); mount.Refresh();
        Assert.Contains("already has", Control<TextBlock>(page, "status").Text);
        Assert.Equal(manifest, File.ReadAllText(Path.Combine(rig.Project, "project.9to1game")));
        Assert.Equal(engine, File.ReadAllBytes(Path.Combine(rig.Project, "project.godot")));
    }

    [AvaloniaFact]
    public async Task Choosing_a_scene_destination_without_an_open_project_reports_an_actionable_status()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        // A destination click before any project is opened must not be a silent no-op:
        // the contextual status row carries the reason and the next step.
        await page.ActAsync("scene"); mount.Refresh();
        // The engine status row belongs to an open project; the projects destination
        // reports the refusal beside its own actions.
        var notice = Control<TextBlock>(page, "project-notice");
        Assert.True(notice.IsEffectivelyVisible);
        Assert.Contains("Open a game project first", notice.Text);
    }

    [AvaloniaFact]
    public async Task A_failed_preference_write_keeps_the_visible_project_and_files_consistent_with_the_opened_root()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token); mount.Refresh();
        var other = Path.Combine(rig.Root, "second-project"); Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Second disposable project\"\n");
        File.WriteAllText(Path.Combine(other, "second.gd"), "extends Node\n# second project identity\n");
        var preferences = Assert.Single(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "workspace-*.json"));
        const string corrupt = "{ invalid external preferences";
        File.WriteAllText(preferences, corrupt);
        await Assert.ThrowsAsync<JsonException>(() => page.OpenProjectAsync(other, token)); mount.Refresh();
        Assert.Equal("Second disposable project", Control<TextBlock>(page, "project").Text);
        await page.ActAsync("projects"); mount.Refresh();
        Assert.Equal(other, Control<TextBlock>(page, "location").Text);
        await page.ActAsync("assets"); mount.Refresh();
        var choices = Control<SelectingItemsControl>(page, "files").Items.Cast<object>().Select(x => x.ToString()).ToArray();
        Assert.Contains(choices, x => x!.EndsWith(" · second.gd", StringComparison.Ordinal));
        Assert.DoesNotContain(choices, x => x!.EndsWith(" · main.gd", StringComparison.Ordinal));
        ChooseFile(page, "second.gd"); await page.ActAsync("open-file");
        await page.ActAsync("development"); mount.Refresh();
        Assert.Equal("second.gd", Control<TextBlock>(page, "file-heading").Text);
        Assert.Contains("second project identity", Control<TextBox>(page, "source").Text);
        Assert.Equal(corrupt, File.ReadAllText(preferences));
    }

    [AvaloniaFact]
    public async Task Contents_without_a_project_offers_a_truthful_empty_state_and_no_dead_file_actions()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token);
        await page.ActAsync("contents"); mount.Refresh();

        // The project-scoped browser is reachable, but with no project it explains
        // what Contents is for and offers the two real ways to establish one.
        var empty = Control<Control>(page, "contents-empty");
        Assert.True(empty.IsEffectivelyVisible);
        Assert.True(Control<TextBlock>(page, "contents-empty-title").IsEffectivelyVisible);
        Assert.Equal("Open or create a game project", Control<TextBlock>(page, "contents-empty-title").Text);
        Assert.True(Control<Button>(page, "contents-new-project").IsEffectivelyEnabled);
        Assert.True(Control<Button>(page, "contents-open-project").IsEffectivelyEnabled);
        foreach (var key in new[] { "contents-add", "contents-import", "contents-create-level", "contents-generated", "contents-up" })
            Assert.False(Control<Button>(page, key).IsEffectivelyEnabled, key + " must stay disabled without a project");

        // Opening a real project replaces the empty state and restores the actions.
        await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();
        Assert.False(page.IsContentsEmpty);
        Assert.False(empty.IsEffectivelyVisible);
        Assert.True(Control<Button>(page, "contents-add").IsEffectivelyEnabled);
        Assert.True(Control<Button>(page, "contents-import").IsEffectivelyEnabled);
        Assert.True(Control<Button>(page, "contents-create-level").IsEffectivelyEnabled);
    }

    /// <summary>Waits for the action started by real pointer input, exactly as a
    /// person would let the dialog settle before their next click.</summary>
    private static async Task SettleActionsAsync(GamesWorkspacePage page, Mount mount, CancellationToken token)
    {
        for (var pass = 0; pass < 200 && page.HasActiveWork; pass++)
        {
            mount.Refresh();
            await Task.Delay(5, token);
        }
        mount.Refresh();
    }

    private static string Describe(Visual? hit) => hit is Control { Name: { } name } ? name
        : hit?.GetType().Name ?? "nothing";

    [AvaloniaFact]
    public async Task Add_to_contents_dialog_receives_real_pointer_input_and_blocks_click_through()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        // Owner regression: the + Add control must open its dialog through the
        // rendered input tree, not only through a direct handler call.
        var add = Control<Button>(page, "contents-add");
        Assert.True(add.IsEffectivelyVisible && add.IsEffectivelyEnabled);
        var addPoint = mount.Center(add);
        var addHit = mount.Hit(addPoint);
        Assert.True(addHit is not null && (ReferenceEquals(addHit, add) || add.IsVisualAncestorOf(addHit)),
            "The + Add control is not reachable at its own centre; hit " + Describe(addHit));
        mount.Click(add);
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsContentsCreateOpen);

        // The overlay must stay hit-test visible: a non-hit-test-visible
        // ancestor excluded the whole dialog subtree, so the name field typed
        // but the dialog's buttons could not receive real clicks. Hit-test and
        // click a real button rather than raising its event directly.
        var close = Control<Button>(page, "contents-create-close");
        var layer = Control<Control>(page, "contents-create-layer");
        var closeHit = mount.Hit(mount.Center(close));
        Assert.True(closeHit is not null && (ReferenceEquals(closeHit, close) || close.IsVisualAncestorOf(closeHit)),
            "The dialog close button is not reachable; hit " + Describe(closeHit));
        Assert.True(ReferenceEquals(closeHit, layer) || layer.IsVisualAncestorOf(closeHit));

        // The modal layer blocks click-through to the page underneath: hit-test a
        // real toolbar control that the overlay covers and require the modal
        // layer, not that control, to receive the point.
        var underneath = Control<Button>(page, "contents-import");
        var outside = mount.Hit(mount.Center(underneath));
        Assert.True(outside is not null && !ReferenceEquals(outside, underneath) && !underneath.IsVisualAncestorOf(outside),
            "A click outside the dialog reached " + Describe(underneath) + " beneath it; hit " + Describe(outside));
        Assert.True(ReferenceEquals(outside, layer) || layer.IsVisualAncestorOf(outside),
            "The modal layer did not own the click outside the dialog; hit " + Describe(outside));

        mount.Click(close);
        await SettleActionsAsync(page, mount, token);
        Assert.False(page.IsContentsCreateOpen);
        Assert.True(add.IsFocused, "Closing the dialog must return keyboard focus to its opener.");
    }

    [AvaloniaFact]
    public async Task Add_to_contents_dialog_dismisses_with_escape_and_returns_focus()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        var add = Control<Button>(page, "contents-add");
        mount.Click(add);
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsContentsCreateOpen);

        mount.PressEscape();
        Assert.False(page.IsContentsCreateOpen);
        Assert.True(add.IsFocused, "Escape must return keyboard focus to the dialog opener.");
    }

    [AvaloniaFact]
    public async Task Add_to_contents_dialog_is_visible_and_reachable_from_the_scene_drawer()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh(); ChooseFile(page, "main.tscn");
        await page.ActAsync("open-file"); await page.ActAsync("3d"); mount.Refresh();

        // Adding content must be available from the docked browser while the
        // scene editor is showing, not only from the full-page destination.
        var add = Control<Button>(page, "asset-add");
        Assert.True(add.IsEffectivelyVisible && add.IsEffectivelyEnabled);
        mount.Click(add);
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsContentsCreateOpen);
        Assert.True(page.IsEmbeddedSurfaceOccluded,
            "The modal did not remove the raised native engine surface.");
        var layer = Control<Control>(page, "contents-create-layer");
        Assert.True(layer.IsEffectivelyVisible,
            "The Add to Contents dialog stays hidden over the scene editor.");
        var dialog = Control<Control>(page, "contents-create-dialog");
        var hit = mount.Hit(mount.Center(dialog));
        Assert.True(hit is not null && (ReferenceEquals(hit, dialog) || dialog.IsVisualAncestorOf(hit)),
            "The scene-drawer Add to Contents dialog is not reachable; hit " + Describe(hit));
        var newScene = Control<Button>(page, "new-scene-from-contents");
        var newSceneHit = mount.Hit(mount.Center(newScene));
        Assert.True(newSceneHit is not null && (ReferenceEquals(newSceneHit, newScene) || newScene.IsVisualAncestorOf(newSceneHit)),
            "The New scene action in the scene drawer is not reachable; hit " + Describe(newSceneHit));
        mount.Click(Control<Button>(page, "contents-create-close"));
        await SettleActionsAsync(page, mount, token);
        Assert.False(page.IsContentsCreateOpen);
        Assert.False(page.IsEmbeddedSurfaceOccluded,
            "Closing the modal did not restore the native engine surface.");
    }

    [AvaloniaFact]
    public async Task Contents_create_level_row_and_submit_are_reachable_by_real_pointer_input()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        // The shared Add to Contents dialog names its scene creator honestly.
        mount.Click(Control<Button>(page, "contents-add"));
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsContentsCreateOpen);
        Assert.Equal("New scene…", Control<Button>(page, "new-scene-from-contents").Content);
        mount.Click(Control<Button>(page, "contents-create-close"));
        await SettleActionsAsync(page, mount, token);
        Assert.False(page.IsContentsCreateOpen);

        // The owner saw the Create scene row painted but reported a possible
        // painted-vs-hit-test offset. Walk the rendered input tree instead of
        // calling the action directly.
        var create = Control<Button>(page, "contents-create-level");
        Assert.True(create.IsEffectivelyVisible && create.IsEffectivelyEnabled);
        var createHit = mount.Hit(mount.Center(create));
        Assert.True(createHit is not null && (ReferenceEquals(createHit, create) || create.IsVisualAncestorOf(createHit)),
            "The Create scene control is not reachable at its own centre; hit " + Describe(createHit));
        mount.Click(create);
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsSceneCreationOpen);
        var submit = Control<Button>(page, "create-scene");
        Assert.True(submit.IsEffectivelyVisible && submit.IsEffectivelyEnabled);

        Control<TextBox>(page, "scene-create-path").Text = "pointer_level";
        var submitHit = mount.Hit(mount.Center(submit));
        Assert.True(submitHit is not null && (ReferenceEquals(submitHit, submit) || submit.IsVisualAncestorOf(submitHit)),
            "The Create scene submit control is not reachable at its own centre; hit " + Describe(submitHit));
        mount.Click(submit);
        await SettleActionsAsync(page, mount, token);

        var created = Path.Combine(rig.Project, "pointer_level.tscn");
        Assert.True(File.Exists(created));
        Assert.Contains("metadata/_9to1_level = true", File.ReadAllText(created));
        Assert.False(page.IsSceneCreationOpen);
    }

    [AvaloniaFact]
    public async Task Create_level_from_Contents_keeps_Manage_Game_on_Contents()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var requested = new List<string>();
        bool Navigate(string address, Task settlement)
        {
            Assert.False(settlement.IsFaulted);
            requested.Add(address);
            return true;
        }
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            navigate: Navigate);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        // The Create scene action belongs to Manage Game > Contents. Opening its
        // dialog must not replace Contents with the Scene destination.
        var create = Control<Button>(page, "contents-create-level");
        mount.Click(create);
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsSceneCreationOpen);
        Assert.True(Control<Control>(page, "contents-body").IsEffectivelyVisible);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
            control => control.Name == "games-new-scene" && control.IsEffectivelyVisible);

        Control<TextBox>(page, "scene-create-path").Text = "native_from_contents";
        await page.ActAsync("create-scene");
        await SettleActionsAsync(page, mount, token);
        Assert.False(page.IsSceneCreationOpen);
        var route = GamesLevelDocumentRoute.Parse(AppContentAddress.Parse(Assert.Single(requested)));
        Assert.Equal("native_from_contents.tscn", route.RelativePath);
        Assert.True(Control<Control>(page, "contents-body").IsEffectivelyVisible);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
            control => control.Name == "games-new-scene" && control.IsEffectivelyVisible);
        var created = Path.Combine(rig.Project, "native_from_contents.tscn");
        Assert.True(File.Exists(created));
        Assert.Contains("metadata/_9to1_level = true", File.ReadAllText(created));
    }

    [AvaloniaFact]
    public async Task Retained_contents_on_return_reads_an_import_without_resetting_its_browse_state()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var versions = new GamesProjectListingChanges();
        using var contents = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            observeListingVersion: root => versions.Version("test", root));
        using var mount = new Mount(contents);
        await contents.InitializeAsync(token);
        await contents.OpenProjectAsync(rig.Project, token);
        await contents.ActAsync("contents-view-list");
        var search = Control<TextBox>(contents, "file-search");
        var kind = Control<ComboBox>(contents, "file-kind");
        var sort = Control<ComboBox>(contents, "file-sort");
        var list = Control<SelectingItemsControl>(contents, "contents-list");
        search.Text = "SPRITE";
        kind.SelectedIndex = 5; // Media
        sort.SelectedIndex = 1; // Name Z–A
        mount.Refresh();
        Assert.Contains("sprite.png", Assert.Single(list.Items.Cast<object>()).ToString());
        Assert.Equal("sprite.png", Control<TextBlock>(contents, "contents-detail-name").Text);

        using var writer = new GamesWorkspacePage(new Paths(Path.Combine(rig.Root, "writer-prefs")),
            "test", _ => Task.CompletedTask, token, signalListingChange: root => versions.Changed("test", root));
        await writer.InitializeAsync(token);
        await writer.OpenProjectAsync(rig.Project, token);
        var import = Path.Combine(rig.Root, "sprite-copy.png");
        File.Copy(Path.Combine(rig.Project, "sprite.png"), import);
        contents.IsVisible = false;
        await writer.ImportDroppedFilesAsync([import], token);
        contents.ScheduleChangedContentsListing();
        mount.Refresh();
        Assert.Single(list.Items.Cast<object>());
        Assert.Equal(1L, versions.Version("test", rig.Project));
        Assert.Equal(0L, versions.Version("different-profile", rig.Project));
        Assert.Equal(0L, versions.Version("test", Path.Combine(rig.Root, "other-project")));

        // The shell obtains the original view, then makes it visible. The
        // queued refresh observes the final visibility, not the old tab state.
        contents.ScheduleChangedContentsListing();
        contents.IsVisible = true;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (list.ItemCount != 2 && DateTime.UtcNow < deadline)
        {
            mount.Refresh();
            if (list.ItemCount != 2) await Task.Delay(15, token);
        }
        Assert.True(list.IsEffectivelyVisible);
        Assert.Equal("SPRITE", search.Text);
        Assert.Equal(5, kind.SelectedIndex);
        Assert.Equal(1, sort.SelectedIndex);
        Assert.Equal("sprite.png", Control<TextBlock>(contents, "contents-detail-name").Text);
        Assert.Collection(list.Items.Cast<object>(),
            item => Assert.Contains("sprite.png", item.ToString()),
            item => Assert.Contains("sprite-copy.png", item.ToString()));
    }

    [AvaloniaFact]
    public async Task Create_level_from_Contents_starts_in_the_browsed_folder_and_its_action_is_clickable()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "levels"));
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        // The owner browses into a folder, then asks for a new level. The
        // suggestion names that folder instead of silently creating at the root.
        var folders = Control<SelectingItemsControl>(page, "contents-folders");
        folders.SelectedItem = folders.Items.Cast<object>().Single(item => item.ToString() == "levels");
        mount.Refresh();
        await page.ActAsync("contents-create-level"); mount.Refresh();
        Assert.True(page.IsSceneCreationOpen);
        var path = Control<TextBox>(page, "scene-create-path");
        Assert.Equal("levels/new_scene", path.Text);

        // The Create scene action shares the panel's second row with lighting.
        // Hit-test it as a real pointer target rather than invoking the action.
        var create = Control<Button>(page, "create-scene");
        var hit = mount.Hit(mount.Center(create));
        Assert.True(hit is not null && (ReferenceEquals(hit, create) || create.IsVisualAncestorOf(hit)),
            "The Create scene action is painted but not reachable; hit " + Describe(hit));
        mount.Click(create);
        await SettleActionsAsync(page, mount, token);
        Assert.True(File.Exists(Path.Combine(rig.Project, "levels", "new_scene.tscn")));
        await page.ActAsync("contents"); mount.Refresh();
        Assert.Equal("new_scene.tscn", Control<TextBlock>(page, "contents-detail-name").Text);

        // The suggestion is only a prefill: replacing it with another bare name
        // must still create in the folder the owner is browsing, not at the root.
        await page.ActAsync("contents");
        await page.ActAsync("contents-create-level"); mount.Refresh();
        Control<TextBox>(page, "scene-create-path").Text = "meadow";
        await page.ActAsync("create-scene");
        await SettleActionsAsync(page, mount, token);
        Assert.True(File.Exists(Path.Combine(rig.Project, "levels", "meadow.tscn")));
        Assert.False(File.Exists(Path.Combine(rig.Project, "meadow.tscn")));
    }

    [AvaloniaFact]
    public async Task Reopening_a_project_selects_the_remembered_level_in_contents()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        rig.SaveRuntime("/bin/true", "main.tscn");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token);
        await page.ActAsync("contents"); mount.Refresh();
        // The remembered file must not be replaced by the first project file in
        // the grid and details. The saved level is the selected Contents item.
        Assert.Equal("main.tscn", Control<TextBlock>(page, "contents-detail-name").Text);
        Assert.Equal("main.tscn", Control<TextBlock>(page, "contents-detail-path").Text);
    }

    [AvaloniaFact]
    public async Task Add_to_contents_accepts_a_bare_script_name_and_reports_a_refusal_inside_the_dialog()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "notes"));
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        var add = Control<Button>(page, "contents-add");
        mount.Click(add);
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsContentsCreateOpen);

        // A bare name is a script name, not an extensionless file the writer
        // refuses. The real dialog button, reached by pointer input, creates it.
        Control<TextBox>(page, "new-path").Text = "notes/hello";
        mount.Click(Control<Button>(page, "new-script"));
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsContentsCreateOpen);
        Assert.Equal("using Godot;\n\npublic partial class hello : Node\n{\n}\n",
            File.ReadAllText(Path.Combine(rig.Project, "notes", "hello.cs")));
        Assert.Equal("", Control<TextBox>(page, "new-path").Text);
        Assert.Contains("notes/hello.cs", Control<TextBlock>(page, "contents-create-notice").Text);

        // A refusal belongs beside the name field: the page status bar sits
        // behind the modal, so a refusal visible only there looked like a dead
        // button. The typed input and keyboard focus are retained. The create
        // route itself was already exercised through real pointer input above.
        // New gameplay scripts are C#; an existing GDScript path is refused
        // with the unsupported-language diagnostic instead of writing a .gd.
        var path = Control<TextBox>(page, "new-path");
        path.Text = "notes/hello.gd";
        await page.ActAsync("new-script");
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsContentsCreateOpen);
        Assert.Equal("notes/hello.gd", path.Text);
        Assert.False(File.Exists(Path.Combine(rig.Project, "notes", "hello.gd")));
        var notice = Control<TextBlock>(page, "contents-create-notice");
        Assert.Contains("not a C# gameplay script", notice.Text);
        Assert.True(path.IsFocused, "A refused create must keep keyboard focus in the name field.");
    }

    [AvaloniaFact]
    public async Task Create_level_accepts_a_bare_name_and_reports_a_refusal_in_its_panel()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents-create-level"); mount.Refresh();
        Assert.True(Control<Button>(page, "create-scene").IsEffectivelyVisible);

        // A bare level name gains .tscn and publishes real level metadata with
        // the chosen lighting choice instead of refusing silently.
        var path = Control<TextBox>(page, "scene-create-path");
        path.Text = "meadow";
        await page.ActAsync("create-scene"); mount.Refresh();
        var created = Path.Combine(rig.Project, "meadow.tscn");
        Assert.True(File.Exists(created));
        var text = File.ReadAllText(created);
        Assert.Contains("metadata/_9to1_level = true", text);
        Assert.Contains("metadata/_9to1_lighting_style = \"in_world\"", text);
        Assert.False(page.IsSceneCreationOpen);

        // A refused extension is explained in the panel, not only in the page
        // status bar behind it, and the typed path is retained.
        await page.ActAsync("contents-create-level"); mount.Refresh();
        path = Control<TextBox>(page, "scene-create-path");
        path.Text = "meadow.txt";
        await page.ActAsync("create-scene"); mount.Refresh();
        Assert.True(page.IsSceneCreationOpen);
        Assert.Equal("meadow.txt", path.Text);
        Assert.Contains("Enter a level name, or a scene path", Control<TextBlock>(page, "scene-create-notice").Text);
        Assert.False(File.Exists(Path.Combine(rig.Project, "meadow.txt")));
    }

    [AvaloniaFact]
    public async Task Add_scene_object_dialog_receives_real_pointer_input_without_covering_the_hierarchy()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh(); ChooseFile(page, "main.tscn");
        await page.ActAsync("open-file"); await page.ActAsync("3d"); mount.Refresh();

        var add = Control<Button>(page, "hierarchy-add");
        Assert.True(add.IsEffectivelyVisible && add.IsEffectivelyEnabled);
        mount.Click(add);
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsComponentDialogOpen);

        // The dialog sits inside a layer that used to be excluded from hit
        // testing, so its fields focused but its buttons could not be clicked.
        // Hit-test a real dialog button instead of raising its event.
        var layer = Control<Control>(page, "component-dialog-layer");
        var close = Control<Button>(page, "component-dialog-close");
        var closeHit = mount.Hit(mount.Center(close));
        Assert.True(closeHit is not null && (ReferenceEquals(closeHit, close) || close.IsVisualAncestorOf(closeHit)),
            "The add-object dialog close button is not reachable; hit " + Describe(closeHit));
        Assert.True(ReferenceEquals(closeHit, layer) || layer.IsVisualAncestorOf(closeHit));

        // The dialog is a contextual popover, not an invisible wall over the
        // hierarchy/palette column: a real pointer outside it still reaches the
        // scene hierarchy while the dialog stays open.
        var search = Control<Control>(page, "hierarchy-search");
        var outside = mount.Hit(mount.Center(search));
        Assert.True(outside is not null && !ReferenceEquals(outside, layer) && !layer.IsVisualAncestorOf(outside),
            "The add-object layer covered the hierarchy; hit " + Describe(outside));
        Assert.True(ReferenceEquals(outside, search) || search.IsVisualAncestorOf(outside));

        mount.Click(close);
        await SettleActionsAsync(page, mount, token);
        Assert.False(page.IsComponentDialogOpen);
        Assert.True(add.IsFocused, "Closing the dialog must return keyboard focus to its opener.");
    }

    [AvaloniaFact]
    public async Task Create_level_panel_receives_real_pointer_input_and_leaves_the_editor_reachable()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh(); ChooseFile(page, "main.tscn");
        await page.ActAsync("open-file"); await page.ActAsync("3d"); mount.Refresh();

        var opener = Control<Button>(page, "new-scene");
        Assert.True(opener.IsEffectivelyVisible && opener.IsEffectivelyEnabled);
        mount.Click(opener);
        await SettleActionsAsync(page, mount, token);
        Assert.True(page.IsSceneCreationOpen);

        var name = Control<TextBox>(page, "scene-create-path");
        Assert.True(name.IsFocused, "Opening Create scene must focus its name field after the busy action completes.");
        mount.Type("keyboard_scene");
        Assert.Equal("keyboard_scene", name.Text);

        // The Create scene panel had the same non-hit-test-visible ancestor:
        // its path field focused but its Create scene button could not be
        // clicked. Hit-test and click the real controls.
        var layer = Control<Control>(page, "scene-create-layer");
        var create = Control<Button>(page, "create-scene");
        var createHit = mount.Hit(mount.Center(create));
        Assert.True(createHit is not null && (ReferenceEquals(createHit, create) || create.IsVisualAncestorOf(createHit)),
            "The Create scene button is not reachable; hit " + Describe(createHit));
        Assert.True(ReferenceEquals(createHit, layer) || layer.IsVisualAncestorOf(createHit));

        var search = Control<Control>(page, "hierarchy-search");
        var outside = mount.Hit(mount.Center(search));
        Assert.True(outside is not null && !ReferenceEquals(outside, layer) && !layer.IsVisualAncestorOf(outside),
            "The Create scene layer covered the editor; hit " + Describe(outside));

        var close = Control<Button>(page, "scene-create-close");
        mount.Click(close);
        await SettleActionsAsync(page, mount, token);
        Assert.False(page.IsSceneCreationOpen);
        Assert.True(opener.IsFocused, "Closing the Create scene panel must focus its opener.");
    }

    [AvaloniaFact]
    public async Task Create_level_row_takes_real_pointer_focus_and_publishes_the_level()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();
        await page.ActAsync("contents-create-level"); mount.Refresh();
        Assert.True(page.IsSceneCreationOpen);

        // The panel's name field, its two pickers and its Create scene action
        // must accept the same real pointer input as the header's Close button.
        // Hit-testing the wrapper and invoking the action is not enough: the
        // row is what the owner found dead.
        var path = Control<TextBox>(page, "scene-create-path");
        Assert.True(path.IsEffectivelyEnabled, "The level name field is present but disabled.");
        mount.Click(path);
        Assert.True(path.IsFocused, "Real pointer input on the level path must focus it.");
        // The dialog now suggests a name inside the browsed folder; the owner
        // replaces that suggestion as they would with a normal text selection.
        path.CaretIndex = 0; path.SelectionStart = 0; path.SelectionEnd = (path.Text ?? "").Length; mount.Refresh();
        mount.Type("pointer_level");
        Assert.Equal("pointer_level", path.Text);

        // A picker opens from a real pointer click, and its drop-down is
        // dismissed by Escape without losing the panel.
        var type = Control<ComboBox>(page, "scene-create-type");
        Assert.True(type.IsEffectivelyEnabled, "The level type picker is present but disabled.");
        mount.Click(type);
        Assert.True(type.IsDropDownOpen, "A real click on the level type picker must open its list.");
        mount.PressEscape();
        Assert.False(type.IsDropDownOpen);
        Assert.True(page.IsSceneCreationOpen);

        var lighting = Control<ComboBox>(page, "scene-create-lighting");
        Assert.True(lighting.IsEffectivelyEnabled, "The lighting picker is present but disabled.");
        mount.Click(lighting);
        Assert.True(lighting.IsDropDownOpen, "A real click on the lighting picker must open its list.");
        mount.PressEscape();
        Assert.False(lighting.IsDropDownOpen);

        var create = Control<Button>(page, "create-scene");
        Assert.True(create.IsEffectivelyEnabled, "The Create scene action is present but disabled.");
        Assert.Equal("pointer_level", path.Text);
        mount.Click(create);
        await SettleActionsAsync(page, mount, token);
        Assert.False(page.IsSceneCreationOpen, "A real click on Create scene must complete creation.");
        Assert.True(File.Exists(Path.Combine(rig.Project, "pointer_level.tscn")));
    }

    [AvaloniaFact]
    public async Task First_launch_create_level_panel_is_usable_without_another_action()
    {
        var token = TestContext.Current.CancellationToken;
        // A project with no scene shows its first level panel straight after
        // opening. Its row still has to accept pointer input then, not only
        // after a later selection happens to present the page again.
        using var rig = new Rig(withScene: false);
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page, 1600, 1000);
        await page.InitializeAsync(token);
        await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("scene"); mount.Refresh();
        var visible = Control<Button>(page, "create-scene");
        Assert.True(visible.IsEffectivelyVisible, "A project with no scene must show its first level panel.");

        var path = Control<TextBox>(page, "scene-create-path");
        Assert.True(path.IsEffectivelyVisible && path.IsEffectivelyEnabled,
            "The first-launch level name field is visible but not usable.");
        mount.Click(path);
        Assert.True(path.IsFocused, "The first-launch level path must take pointer focus.");
        mount.Type("first_level");
        Assert.Equal("first_level", path.Text);
        var create = Control<Button>(page, "create-scene");
        Assert.True(create.IsEffectivelyEnabled, "The first-launch Create scene action is disabled.");
        mount.Click(create);
        await SettleActionsAsync(page, mount, token);
        Assert.True(File.Exists(Path.Combine(rig.Project, "first_level.tscn")));
    }

    [AvaloniaFact]
    public async Task Contents_browser_navigates_folders_creates_content_and_imports_multiple_files_safely()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "art"));
        File.WriteAllText(Path.Combine(rig.Project, "art", "readme.txt"), "art folder");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();
        await page.ActAsync("contents-add"); mount.Refresh();

        // Opening a project lands on Contents: the project-scoped browser, not the Scene editor.
        Assert.True(Control<Button>(page, "contents").IsEffectivelyVisible);
        Assert.Contains("Disposable Games workflow", Control<TextBlock>(page, "contents-path").Text);
        Assert.Contains("matching files in this project", Control<TextBlock>(page, "file-count").Text);
        var folders = Control<SelectingItemsControl>(page, "contents-folders");
        folders.SelectedItem = folders.Items.Cast<object>().Single(item => item.ToString() == "art");
        mount.Refresh();
        Assert.Contains("art", Control<TextBlock>(page, "contents-path").Text);
        var visible = Control<SelectingItemsControl>(page, "files").Items.Cast<object>().Select(item => item.ToString()).ToArray();
        Assert.Single(visible); Assert.EndsWith(" · art/readme.txt", visible[0]);
        await page.ActAsync("contents-up"); mount.Refresh();
        // Up from a top-level folder lands on the project root, not the all-contents view.
        Assert.Contains("matching files in the project root", Control<TextBlock>(page, "file-count").Text);
        Assert.Contains("Project", Control<TextBlock>(page, "contents-path").Text);

        // Create scene is visible from Contents, not buried in another destination.
        Assert.True(Control<Button>(page, "contents-create-level").IsEffectivelyVisible);
        await page.ActAsync("contents-create-level"); mount.Refresh();
        Assert.True(Control<Button>(page, "create-scene").IsEffectivelyVisible);
        await page.ActAsync("contents"); mount.Refresh();

        // Add is visible from the browser; folder creation and source creation publish real files.
        Control<TextBox>(page, "new-path").Text = "notes";
        await page.ActAsync("new-folder"); mount.Refresh();
        Assert.True(Directory.Exists(Path.Combine(rig.Project, "notes")));
        Assert.Contains("notes", Control<TextBlock>(page, "contents-path").Text);
        Control<TextBox>(page, "new-path").Text = "notes/hello.cs";
        await page.ActAsync("new-script"); mount.Refresh();
        Assert.Equal("using Godot;\n\npublic partial class hello : Node\n{\n}\n",
            File.ReadAllText(Path.Combine(rig.Project, "notes", "hello.cs")));

        // Multi-file import copies into the current folder, keeps originals and never overwrites.
        var first = Path.Combine(rig.Root, "incoming-one.png");
        var second = Path.Combine(rig.Root, "incoming-two.txt");
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=");
        File.WriteAllBytes(first, bytes); File.WriteAllText(second, "incoming text");
        await page.ImportFilesFromPickerAsync(_ => Task.FromResult<IReadOnlyList<IStorageFile>>(
            [StorageFile(first), StorageFile(second)]), token); mount.Refresh();
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(rig.Project, "notes", "incoming-one.png")));
        Assert.Equal("incoming text", File.ReadAllText(Path.Combine(rig.Project, "notes", "incoming-two.txt")));
        Assert.Equal(bytes, File.ReadAllBytes(first));
        Assert.Contains("Imported 2 files", Control<TextBlock>(page, "status").Text);
        await page.ImportFilesFromPickerAsync(_ => Task.FromResult<IReadOnlyList<IStorageFile>>(
            [StorageFile(first)]), token); mount.Refresh();
        Assert.Contains("kept 1 existing file", Control<TextBlock>(page, "status").Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(rig.Project, "notes", "incoming-one.png")));
    }

    [AvaloniaFact]
    public async Task Contents_renames_and_moves_real_files_only_when_no_saved_reference_remains()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "art"));
        Directory.CreateDirectory(Path.Combine(rig.Project, "archive"));
        File.WriteAllText(Path.Combine(rig.Project, "art", "free.gd"), "extends Node\n# keep these exact bytes\n");
        File.WriteAllText(Path.Combine(rig.Project, "art", "readme.gd"), "extends Node\n# referenced\n");
        File.WriteAllText(Path.Combine(rig.Project, "art", "user.gd"),
            "const README = preload(\"res://art/readme.gd\")\n");
        File.WriteAllText(Path.Combine(rig.Project, "art", "taken.gd"), "extends Node\n# occupied\n");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();
        var folders = Control<SelectingItemsControl>(page, "contents-folders");
        folders.SelectedItem = folders.Items.Cast<object>().Single(item => item.ToString() == "art");
        mount.Refresh();

        // A saved project file that names the old path stops the rename before
        // any file moves; the reference itself is never rewritten by Games.
        ChooseFile(page, "art/readme.gd"); mount.Refresh();
        await page.ActAsync("contents-rename"); mount.Refresh();
        Assert.True(Control<Button>(page, "contents-relocate").IsEffectivelyVisible);
        Assert.Equal("art/readme.gd", Control<TextBox>(page, "new-path").Text);
        Control<TextBox>(page, "new-path").Text = "art/readme2.gd";
        await page.ActAsync("contents-relocate"); mount.Refresh();
        Assert.Contains("still reference", Control<TextBlock>(page, "status").Text);
        Assert.True(File.Exists(Path.Combine(rig.Project, "art", "readme.gd")));
        Assert.False(File.Exists(Path.Combine(rig.Project, "art", "readme2.gd")));
        Assert.Contains("res://art/readme.gd",
            File.ReadAllText(Path.Combine(rig.Project, "art", "user.gd")));
        await page.ActAsync("contents-create-close"); mount.Refresh();

        // An unreferenced file keeps its exact bytes under the new name; a bare
        // name stays in the selected folder.
        ChooseFile(page, "art/free.gd"); mount.Refresh();
        var bytes = File.ReadAllBytes(Path.Combine(rig.Project, "art", "free.gd"));
        await page.ActAsync("contents-rename"); mount.Refresh();
        Control<TextBox>(page, "new-path").Text = "renamed.gd";
        await page.ActAsync("contents-relocate"); mount.Refresh();
        Assert.Contains("Renamed art/free.gd to art/renamed.gd", Control<TextBlock>(page, "status").Text);
        Assert.False(File.Exists(Path.Combine(rig.Project, "art", "free.gd")));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(rig.Project, "art", "renamed.gd")));

        // A collision is refused without overwriting either file, and a later
        // move into another existing folder preserves the same bytes.
        ChooseFile(page, "art/renamed.gd"); mount.Refresh();
        await page.ActAsync("contents-rename"); mount.Refresh();
        Control<TextBox>(page, "new-path").Text = "art/taken.gd";
        await page.ActAsync("contents-relocate"); mount.Refresh();
        Assert.Contains("already exists", Control<TextBlock>(page, "status").Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(rig.Project, "art", "renamed.gd")));
        Assert.Contains("occupied", File.ReadAllText(Path.Combine(rig.Project, "art", "taken.gd")));

        await page.ActAsync("contents-create-close"); mount.Refresh();
        ChooseFile(page, "art/renamed.gd"); mount.Refresh();
        await page.ActAsync("contents-move"); mount.Refresh();
        Control<TextBox>(page, "new-path").Text = "archive/renamed.gd";
        await page.ActAsync("contents-relocate"); mount.Refresh();
        Assert.Contains("Moved art/renamed.gd to archive/renamed.gd", Control<TextBlock>(page, "status").Text);
        Assert.False(File.Exists(Path.Combine(rig.Project, "art", "renamed.gd")));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(rig.Project, "archive", "renamed.gd")));
    }

    [AvaloniaFact]
    public async Task Contents_refuses_entry_points_and_follows_the_open_source_to_its_new_path()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "art"));
        File.WriteAllText(Path.Combine(rig.Project, "art", "note.gd"), "extends Node\n# keep this source\n");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token); mount.Refresh();
        await page.ActAsync("contents"); mount.Refresh();

        // The engine and 9to1 open the project through project.godot. The rename is
        // refused before the file changes, so the project still opens afterwards.
        ChooseFile(page, "project.godot"); mount.Refresh();
        await page.ActAsync("contents-rename"); mount.Refresh();
        Control<TextBox>(page, "new-path").Text = "engine.godot";
        await page.ActAsync("contents-relocate"); mount.Refresh();
        Assert.Contains("open the project through that file", Control<TextBlock>(page, "status").Text);
        Assert.True(File.Exists(Path.Combine(rig.Project, "project.godot")));
        Assert.False(File.Exists(Path.Combine(rig.Project, "engine.godot")));
        await page.ActAsync("contents-create-close"); mount.Refresh();
        await page.OpenProjectAsync(rig.Project, token); mount.Refresh();

        // Renaming the open source keeps the same asset in the editor, so a later
        // Save writes the new path instead of recreating the old file.
        await page.ActAsync("contents"); mount.Refresh();
        ChooseFile(page, "art/note.gd"); await page.ActAsync("open-file"); mount.Refresh();
        Assert.Equal("art/note.gd", Control<TextBlock>(page, "file-heading").Text);
        await page.ActAsync("contents"); mount.Refresh();
        ChooseFile(page, "art/note.gd"); mount.Refresh();
        await page.ActAsync("contents-rename"); mount.Refresh();
        Control<TextBox>(page, "new-path").Text = "art/entry.gd";
        await page.ActAsync("contents-relocate"); mount.Refresh();
        Assert.Contains("followed the open file", Control<TextBlock>(page, "status").Text);
        await page.ActAsync("development"); mount.Refresh();
        Assert.Equal("art/entry.gd", Control<TextBlock>(page, "file-heading").Text);
        Assert.False(File.Exists(Path.Combine(rig.Project, "art", "note.gd")));
        Control<TextBox>(page, "source").Text += "# saved under the new name\n";
        await page.ActAsync("save"); mount.Refresh();
        Assert.Contains("saved under the new name", File.ReadAllText(Path.Combine(rig.Project, "art", "entry.gd")));
        Assert.False(File.Exists(Path.Combine(rig.Project, "art", "note.gd")));
        Assert.Equal("art/entry.gd", Control<TextBlock>(page, "file-heading").Text);
    }

    [AvaloniaFact]
    public async Task Contextual_project_commands_name_their_action_with_an_icon()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);

        static IEnumerable<MenuItem> Items(Control surface) =>
            surface.ContextMenu?.Items.Cast<object>().OfType<MenuItem>() ?? [];
        static MenuItem Named(IEnumerable<MenuItem> items, string header) =>
            Assert.Single(items, item => (item.Header as string) == header);

        // The full-page Contents browser, the docked drawer and the scene
        // hierarchy share one contextual command set. Every real command names
        // itself with the same outline glyph as the matching toolbar action, so
        // the menu's icon column is never an empty gutter.
        await page.ActAsync("contents"); mount.Refresh();
        var contents = Items(Control<SelectingItemsControl>(page, "files")).ToArray();
        Assert.NotEmpty(contents);
        foreach (var item in contents)
        {
            Assert.NotNull(item.Icon);
            Assert.IsType<Image>(item.Icon);
        }
        var creation = Named(contents, "New").ItemsSource!.Cast<object>().OfType<MenuItem>().ToArray();
        // Folder, C# script, Material, Prefab, Visual script and Scene: the
        // same six creation commands as the Add to Contents dialog.
        Assert.Equal(6, creation.Length);
        foreach (var item in creation) Assert.IsType<Image>(item.Icon);
    }

    [AvaloniaFact]
    public async Task Contents_context_menu_offers_real_import_and_creation_in_the_shown_folder()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "art"));
        File.WriteAllText(Path.Combine(rig.Project, "art", "readme.txt"), "art folder");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        // The drawer thumbnail grid and the destination share the one browser and
        // one contextual menu; Import and New are visible without another panel.
        static IEnumerable<MenuItem> Items(Control surface) =>
            surface.ContextMenu?.Items.Cast<object>().OfType<MenuItem>() ?? [];
        var gridItems = Items(Control<SelectingItemsControl>(page, "files")).ToArray();
        Assert.Contains(gridItems, item => (item.Header as string) == "Import files…");
        var newMenu = Assert.Single(gridItems, item => (item.Header as string) == "New");
        var creation = newMenu.ItemsSource!.Cast<object>().OfType<MenuItem>().ToArray();
        foreach (var header in new[] { "Folder", "C# script…", "Material", "Visual script", "Scene…" })
            Assert.Contains(creation, item => (item.Header as string) == header);

        // With nothing selected, the menu still offers Import and New: adding
        // content is not hidden behind first selecting a file.
        var filesList = Control<SelectingItemsControl>(page, "files");
        filesList.SelectedItem = null;
        mount.Refresh();
        var menu = filesList.ContextMenu!;
        menu.Open();
        mount.Refresh();
        Assert.True(menu.IsOpen);
        var noSelection = menu.Items.Cast<object>().OfType<MenuItem>().ToArray();
        Assert.True(Assert.Single(noSelection, item => (item.Header as string) == "Import files…").IsEnabled);
        Assert.True(Assert.Single(noSelection, item => (item.Header as string) == "New").IsEnabled);
        menu.Close();

        // Work inside the art folder, as a right-click on its tile would.
        var folders = Control<SelectingItemsControl>(page, "contents-folders");
        folders.SelectedItem = folders.Items.Cast<object>().Single(item => item.ToString() == "art");
        mount.Refresh();

        // The context route offers the canonical named action in the visible folder.
        // Opening, leaving the folder prefix unchanged, or cancelling writes nothing.
        var script = Path.Combine(rig.Project, "art", "NamedHook.cs");
        await page.ActAsync("contents-new-script"); mount.Refresh();
        var scriptPath = Control<TextBox>(page, "new-path");
        Assert.True(page.IsContentsCreateOpen);
        Assert.Equal("art/", scriptPath.Text);
        Assert.Empty(Directory.GetFiles(Path.Combine(rig.Project, "art"), "*.cs"));
        await page.ActAsync("new-script"); mount.Refresh();
        Assert.True(page.IsContentsCreateOpen);
        Assert.Empty(Directory.GetFiles(Path.Combine(rig.Project, "art"), "*.cs"));
        await page.ActAsync("contents-create-close"); mount.Refresh();
        Assert.False(page.IsContentsCreateOpen);
        Assert.Empty(Directory.GetFiles(Path.Combine(rig.Project, "art"), "*.cs"));

        await page.ActAsync("contents-new-script"); mount.Refresh();
        scriptPath.Text = "art/NamedHook";
        await page.ActAsync("new-script"); mount.Refresh();
        const string namedScript = "using Godot;\n\npublic partial class NamedHook : Node\n{\n}\n";
        Assert.Equal(namedScript, File.ReadAllText(script));
        Assert.Contains("Created art/NamedHook.cs", Control<TextBlock>(page, "status").Text);

        await page.ActAsync("contents-new-script"); mount.Refresh();
        scriptPath.Text = "art/NamedHook";
        await page.ActAsync("new-script"); mount.Refresh();
        Assert.True(page.IsContentsCreateOpen);
        Assert.Equal(namedScript, File.ReadAllText(script));
        Assert.Single(Directory.GetFiles(Path.Combine(rig.Project, "art"), "*.cs"));
        await page.ActAsync("contents-create-close"); mount.Refresh();

        await page.ActAsync("contents-new-material"); mount.Refresh();
        Assert.Contains("StandardMaterial3D",
            File.ReadAllText(Path.Combine(rig.Project, "art", "new_material.tres")));

        await page.ActAsync("contents-new-folder"); mount.Refresh();
        Assert.True(Directory.Exists(Path.Combine(rig.Project, "art", "New folder")));
        Assert.Contains("art / New folder", Control<TextBlock>(page, "contents-path").Text);

        await page.ActAsync("contents-new-graph"); mount.Refresh();
        var graphPath = Path.Combine(rig.Project, "art", "New folder", "new_gameplay.9to1graph.json");
        Assert.True(File.Exists(graphPath));
        Assert.Contains("SchemaVersion", File.ReadAllText(graphPath));

        // A level needs its explicit dimensionality and lighting, so the
        // contextual route opens the real Create scene panel with an unused path.
        await page.ActAsync("contents"); mount.Refresh();
        await page.ActAsync("contents-new-scene"); mount.Refresh();
        Assert.True(Control<Button>(page, "create-scene").IsEffectivelyVisible);
        Assert.Equal("art/New folder/new_scene", Control<TextBox>(page, "scene-create-path").Text);
    }

    [AvaloniaFact]
    public async Task A_short_window_keeps_the_contents_filter_sort_and_search_visible_and_trims_folder_names()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        // Many folders push the navigation card past a short window unless the
        // folder list itself is bounded and scrolls.
        for (var index = 0; index < 14; index++)
            Directory.CreateDirectory(Path.Combine(rig.Project, "level-" + index.ToString("00")));
        Directory.CreateDirectory(Path.Combine(rig.Project, "addons", "9to1_level_runtime"));
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page, height: 700);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        var folders = Control<ListBox>(page, "contents-folders");
        Assert.True(folders.Bounds.Height > 0);
        // The authored page bounds the folder list so the kind filter, sort order
        // and search beneath it stay in the visible browser area at a short height.
        Assert.True(folders.Bounds.Height <= 171, "The folder list must scroll inside its bounded card.");
        static Rect Bounds(Visual control, Visual pane)
        {
            var origin = control.TranslatePoint(default, pane)
                ?? throw new InvalidOperationException("The contents controls must share the page layout.");
            return new Rect(origin, control.Bounds.Size);
        }
        foreach (var key in new[] { "file-kind", "file-sort", "file-search" })
        {
            var control = Control<Control>(page, key);
            Assert.True(control.IsEffectivelyVisible, key + " must stay visible");
            var bounds = Bounds(control, page);
            Assert.True(bounds.Height > 0, key + " must have a real height");
            Assert.True(bounds.Bottom <= page.Bounds.Height, key + " must stay inside the page");
        }

        // A deep folder is trimmed with an ellipsis rather than cut mid-word, and
        // the full project-relative path stays available as the item's tooltip.
        var label = folders.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(item => item.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault())
            .FirstOrDefault(text => text?.Text is { } value && value.Contains("9to1_level_runtime", StringComparison.Ordinal));
        Assert.NotNull(label);
        Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
        Assert.Equal("addons/9to1_level_runtime", ToolTip.GetTip(label) as string);
    }

    [AvaloniaFact]
    public async Task The_contents_grid_keeps_a_working_area_and_the_selection_context_scrolls_in_a_bounded_band()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page, height: 700);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();
        ChooseFile(page, "main.tscn"); mount.Refresh(); mount.Refresh();

        var files = Control<SelectingItemsControl>(page, "files");
        var details = Control<Control>(page, "contents-details");
        Assert.True(details.IsEffectivelyVisible, "A selected file's context must be visible in Contents.");
        // The thumbnail grid keeps a real working area at a short window instead of
        // being pushed below the fold by the selected-file context, and its own
        // footer stays reachable.
        Assert.True(files.Bounds.Height >= 240, $"The thumbnail grid must keep a real working height (files={files.Bounds.Height:0.#} page={page.Bounds.Height:0.#} detailsTop={details.Bounds.Top:0.#} detailsH={details.Bounds.Height:0.#}).");
        var open = Control<Button>(page, "open-file");
        Assert.True(open.IsEffectivelyVisible, "The grid's own action must stay visible.");
        var openOrigin = open.TranslatePoint(default, page);
        Assert.NotNull(openOrigin);
        Assert.True(openOrigin.Value.Y + open.Bounds.Height <= page.Bounds.Height + 0.5,
            "The grid's action must stay inside the page.");
        // The selection context scrolls on its own bounded band. The whole
        // destination must not scroll as one long document.
        var scroller = details.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
        Assert.NotNull(scroller);
        Assert.True(scroller.Viewport.Height > 0, "The selection context needs a real viewport.");
        Assert.True(scroller.Viewport.Height <= 221,
            "The selection context must scroll inside a bounded band, not the whole destination.");
        Assert.True(details.Bounds.Top < page.Bounds.Height, "The selection context must start inside the page.");
    }

    [AvaloniaFact]
    public async Task Setting_the_main_level_marks_the_scene_and_updates_the_startup_scene()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        File.WriteAllText(Path.Combine(rig.Project, "project.godot"),
            "config_version=5\n\n[application]\n\nconfig/name=\"Disposable Games workflow\"\n\n[rendering]\n\nrenderer/rendering_method=\"gl_compatibility\"\n");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh(); ChooseFile(page, "main.tscn");
        await page.ActAsync("open-file"); await page.ActAsync("3d"); mount.Refresh();
        // An imported engine scene starts as a reusable scene, not an asserted level.
        Assert.Equal("Scene", Control<TextBlock>(page, "level-badge").Text);
        var before = File.ReadAllText(Path.Combine(rig.Project, "main.tscn"));
        await page.ActAsync("set-main-level"); mount.Refresh();
        Assert.Contains("as the main scene", Control<TextBlock>(page, "status").Text);
        var config = File.ReadAllText(Path.Combine(rig.Project, "project.godot"));
        Assert.Contains("run/main_scene=\"res://main.tscn\"", config);
        Assert.Contains("config/name=\"Disposable Games workflow\"", config);
        Assert.Contains("renderer/rendering_method=\"gl_compatibility\"", config);
        Assert.Contains("Level=\"*res://addons/9to1_level_runtime/level_runtime.gd\"", config);
        Assert.True(File.Exists(Path.Combine(rig.Project, "addons/9to1_level_runtime/level_runtime.gd")));
        Assert.Single(config.Split('\n'), line => line.StartsWith("run/main_scene=", StringComparison.Ordinal));
        // The saved scene is classified as a level and keeps its root, script and
        // every unrelated line; project.godot and the scene agree afterwards.
        var marked = File.ReadAllText(Path.Combine(rig.Project, "main.tscn"));
        var document = GodotSceneDocument.Parse(rig.Project, "main.tscn", marked);
        Assert.True(GodotLevelStyle.IsLevel(document));
        Assert.Equal(GodotLevelLightingStyle.InWorld, GodotLevelStyle.Read(document));
        Assert.Equal("Main", Assert.Single(document.Nodes).Name);
        Assert.Equal("Node", Assert.Single(document.Nodes).Type);
        Assert.Contains("script = ExtResource(\"1_main\")", marked);
        Assert.Equal(Lines(before), Lines(marked).Where(line => !line.StartsWith("metadata/", StringComparison.Ordinal)).ToArray());
        Assert.Equal("Main scene", Control<TextBlock>(page, "level-badge").Text);
        Assert.False(Control<Button>(page, "set-main-level").IsEffectivelyEnabled);
        // Contents names the startup scene as the main scene in its grid.
        await page.ActAsync("contents"); mount.Refresh();
        Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Text == "Main scene" && text.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task Main_level_setup_refuses_a_conflicting_Level_autoload_before_publishing_any_change()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        const string conflicting = "config_version=5\n\n[application]\n\nconfig/name=\"Disposable Games workflow\"\n\n"
            + "[autoload]\n\nLevel=\"*res://existing/level.gd\"\n";
        var configPath = Path.Combine(rig.Project, "project.godot");
        var scenePath = Path.Combine(rig.Project, "main.tscn");
        File.WriteAllText(configPath, conflicting);
        var scene = File.ReadAllBytes(scenePath);
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh(); ChooseFile(page, "main.tscn");
        await page.ActAsync("open-file"); await page.ActAsync("3d"); mount.Refresh();

        await page.ActAsync("set-main-level"); mount.Refresh();

        Assert.Contains("already uses the Level autoload", Control<TextBlock>(page, "status").Text);
        Assert.Equal(conflicting, File.ReadAllText(configPath));
        Assert.Equal(scene, File.ReadAllBytes(scenePath));
        Assert.False(File.Exists(Path.Combine(rig.Project, "addons/9to1_level_runtime/level_runtime.gd")));
        Assert.DoesNotContain("Level=\"*res://addons/9to1_level_runtime/level_runtime.gd\"",
            File.ReadAllText(configPath));
    }

    [AvaloniaFact]
    public async Task Contents_reads_scene_root_markers_so_other_levels_are_named_levels()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        // A level created in Games carries its own root marker. An imported
        // engine scene without the marker is a reusable scene, not a level.
        File.WriteAllText(Path.Combine(rig.Project, "forest.tscn"),
            "[gd_scene format=3]\n\n[node name=\"Forest\" type=\"Node3D\"]\n"
            + "metadata/_9to1_level = true\nmetadata/_9to1_lighting_style = \"lit\"\n");
        File.WriteAllText(Path.Combine(rig.Project, "prop.tscn"),
            "[gd_scene format=3]\n\n[node name=\"Prop\" type=\"Node2D\"]\n");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        static string[] TileKinds(GamesWorkspacePage page, string kind) =>
            Control<SelectingItemsControl>(page, "files").GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && text.Text == kind)
                .Select(text => text.Text!).ToArray();
        // Before a startup scene is chosen, the marked level is still a level.
        Assert.Equal(2, TileKinds(page, "Reusable scene").Length);
        Assert.Single(TileKinds(page, "Scene"));
        Assert.Empty(TileKinds(page, "Main scene"));

        ChooseFile(page, "main.tscn");
        await page.ActAsync("open-file"); await page.ActAsync("3d"); mount.Refresh();
        await page.ActAsync("set-main-level");
        await page.ActAsync("contents"); mount.Refresh();

        // The startup scene is the main level, the marked scene stays a level,
        // and the ordinary engine scene stays a scene.
        Assert.Single(TileKinds(page, "Main scene"));
        Assert.Single(TileKinds(page, "Scene"));
        Assert.Single(TileKinds(page, "Reusable scene"));
    }

    [AvaloniaFact]
    public async Task Mark_as_level_classifies_an_imported_scene_without_setting_the_startup_scene()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var engine = File.ReadAllBytes(Path.Combine(rig.Project, "project.godot"));
        var path = Path.Combine(rig.Project, "main.tscn");
        var before = File.ReadAllText(path);
        using (var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var mount = new Mount(page);
            await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
            await page.ActAsync("contents"); mount.Refresh(); ChooseFile(page, "main.tscn");
            await page.ActAsync("open-file"); await page.ActAsync("3d"); mount.Refresh();

            // An imported engine scene is a reusable scene until the owner
            // classifies it explicitly; the action is discoverable right there.
            Assert.Equal("Scene", Control<TextBlock>(page, "level-badge").Text);
            Assert.True(Control<Button>(page, "mark-level").IsEffectivelyVisible);
            Assert.True(Control<Button>(page, "mark-level").IsEffectivelyEnabled, "mark-level enabled="
                + Control<Button>(page, "mark-level").IsEnabled + " status=" + Control<TextBlock>(page, "status").Text
                + " active=" + page.HasActiveWork + " dirty=" + page.HasDirtySource);

            await page.ActAsync("mark-level"); mount.Refresh();
            Assert.True(page.HasDirtySource);
            Assert.Equal(before, File.ReadAllText(path));
            Assert.Equal("Scene", Control<TextBlock>(page, "level-badge").Text);
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "games-mark-level");

            // The classification is one reversible draft edit like any other.
            await page.ActAsync("history-undo"); mount.Refresh();
            Assert.False(page.HasDirtySource);
            Assert.Equal("Scene", Control<TextBlock>(page, "level-badge").Text);
            Assert.True(Control<Button>(page, "mark-level").IsEffectivelyVisible);
            await page.ActAsync("history-redo"); mount.Refresh();

            await page.ActAsync("save-scene"); mount.Refresh();
            Assert.False(page.HasDirtySource);
        }
        var marked = File.ReadAllText(path);
        var document = GodotSceneDocument.Parse(rig.Project, "main.tscn", marked);
        Assert.True(GodotLevelStyle.IsLevel(document));
        // Only the root metadata is added; the scene's own nodes, resources,
        // references and every unrelated line stay byte-equivalent.
        Assert.Contains("metadata/_9to1_level = true", marked);
        Assert.Equal(Lines(before), Lines(marked).Where(line => !line.StartsWith("metadata/", StringComparison.Ordinal)).ToArray());
        // Classifying a level never makes it the startup scene or rewrites project.godot.
        Assert.Equal(engine, File.ReadAllBytes(Path.Combine(rig.Project, "project.godot")));

        using var reopened = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var remount = new Mount(reopened);
        await reopened.InitializeAsync(token); await reopened.OpenProjectAsync(rig.Project, token);
        await reopened.ActAsync("contents"); remount.Refresh(); ChooseFile(reopened, "main.tscn");
        await reopened.ActAsync("open-file"); await reopened.ActAsync("3d"); remount.Refresh();
        Assert.Equal("Scene", Control<TextBlock>(reopened, "level-badge").Text);
        Assert.DoesNotContain(reopened.GetVisualDescendants().OfType<Button>(),
            button => button.Name == "games-mark-level");
    }

    [AvaloniaFact]
    public async Task Scene_drawer_and_contents_destination_are_one_project_browser_with_visible_add_and_import()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "art"));
        File.WriteAllText(Path.Combine(rig.Project, "art", "player.gd"), "extends Node\n");
        File.WriteAllText(Path.Combine(rig.Project, "art", "readme.txt"), "art notes");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh(); ChooseFile(page, "main.tscn");
        await page.ActAsync("open-file"); await page.ActAsync("3d"); mount.Refresh();

        // Owner blocker: adding content is discoverable from the docked Contents
        // browser while a project is open, not buried in another destination.
        Assert.True(Control<Button>(page, "asset-add").IsEffectivelyVisible);
        Assert.True(Control<Button>(page, "asset-import").IsEffectivelyVisible);
        Assert.True(Control<Button>(page, "asset-add").IsEffectivelyEnabled);
        Assert.True(Control<Button>(page, "asset-import").IsEffectivelyEnabled);

        // The dialog is contextual: it opens and closes on request and is not a
        // permanently mounted form.
        await page.ActAsync("contents-add"); mount.Refresh();
        Assert.True(page.IsContentsCreateOpen);
        Assert.True(Control<Button>(page, "new-folder").IsEffectivelyVisible);
        await page.ActAsync("contents-create-close"); mount.Refresh();
        Assert.False(page.IsContentsCreateOpen);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Control>(),
            control => control.Name == "games-contents-create-dialog" && control.IsEffectivelyVisible);

        // Drive the drawer to a folder and search; both destinations must resolve
        // to that same project-scoped browser state.
        Control<TextBox>(page, "asset-search").Text = "player";
        var drawerFolders = Control<SelectingItemsControl>(page, "asset-folders");
        drawerFolders.SelectedItem = drawerFolders.Items.Cast<object>().Single(item => item.ToString() == "art");
        mount.Refresh();
        Assert.Single(Control<SelectingItemsControl>(page, "asset-tiles").Items.Cast<object>());

        await page.ActAsync("contents"); mount.Refresh();
        Assert.Equal("player", Control<TextBox>(page, "file-search").Text);
        Assert.Equal("art", Control<SelectingItemsControl>(page, "contents-folders").SelectedItem!.ToString());
        Assert.Single(Control<SelectingItemsControl>(page, "files").Items.Cast<object>());

        // A change in the full-page destination is the same state when the drawer
        // is shown again; it is not a second independent filter or folder.
        Control<TextBox>(page, "file-search").Text = "readme";
        mount.Refresh();
        await page.ActAsync("3d"); mount.Refresh();
        Assert.Equal("readme", Control<TextBox>(page, "asset-search").Text);
        Assert.Equal("art", Control<SelectingItemsControl>(page, "asset-folders").SelectedItem!.ToString());
        var tile = Control<SelectingItemsControl>(page, "asset-tiles").Items.Cast<object>().Single();
        Assert.EndsWith("readme.txt", tile.ToString(), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Scene_and_source_toolbar_buttons_control_the_same_run_output_drawer()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh(); ChooseFile(page, "main.tscn");
        await page.ActAsync("open-file"); await page.ActAsync("3d"); mount.Refresh();

        bool OutputVisible() => page.GetVisualDescendants().OfType<Button>()
            .Any(button => button.Name == "games-output-close" && button.IsEffectivelyVisible);
        Assert.False(OutputVisible());
        mount.Click(Control<Button>(page, "output-toggle"));
        await SettleActionsAsync(page, mount, token);
        Assert.True(OutputVisible());
        mount.Click(Control<Button>(page, "output-close"));
        await SettleActionsAsync(page, mount, token);
        Assert.False(OutputVisible());

        await page.ActAsync("source-pane"); mount.Refresh();
        Assert.False(OutputVisible());
        mount.Click(Control<Button>(page, "output-toggle-source"));
        await SettleActionsAsync(page, mount, token);
        Assert.True(OutputVisible());
        mount.Click(Control<Button>(page, "output-close"));
        await SettleActionsAsync(page, mount, token);
        Assert.False(OutputVisible());
    }

    [AvaloniaFact]
    public async Task Hud_support_names_without_an_original_completed_review_stay_visible_in_Games_Contents()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        const string rootPreimage = ".9to1-games-hud-5cac8b6100eb4e2386a161ea6cb18482-2";
        const string scenePreimage = ".9to1-games-hud-5cac8b6100eb4e2386a161ea6cb18482-3";
        const string manifest = "9to1-game-hud-runtime.sha256";
        Directory.CreateDirectory(Path.Combine(rig.Project, "Hud"));
        File.WriteAllText(Path.Combine(rig.Project, rootPreimage), "A user-authored collision");
        File.WriteAllText(Path.Combine(rig.Project, scenePreimage), "Another user-authored collision");
        File.WriteAllText(Path.Combine(rig.Project, "Hud", manifest), "User-owned contents");
        File.WriteAllText(Path.Combine(rig.Project, "Hud", "Designer.cui"), "<Cui />");
        File.WriteAllText(Path.Combine(rig.Project, "Action.cs"), "// gameplay");

        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token);
        await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents");
        mount.Refresh();
        Assert.Contains(VisibleFiles(), item => item.EndsWith(" · " + rootPreimage, StringComparison.Ordinal));
        Assert.Contains(VisibleFiles(), item => item.EndsWith(" · " + scenePreimage, StringComparison.Ordinal));
        Assert.Contains(VisibleFiles(), item => item.EndsWith(" · Action.cs", StringComparison.Ordinal));

        var folders = Control<SelectingItemsControl>(page, "contents-folders");
        folders.SelectedItem = folders.Items.Cast<object>().Single(item => item.ToString() == "Hud");
        mount.Refresh();
        Assert.Contains(VisibleFiles(), item => item.EndsWith(" · Hud/" + manifest, StringComparison.Ordinal));
        Assert.Contains(VisibleFiles(), item => item.EndsWith(" · Hud/Designer.cui", StringComparison.Ordinal));

        string[] VisibleFiles() => Control<SelectingItemsControl>(page, "files").Items.Cast<object>()
            .Select(item => item.ToString() ?? "").ToArray();
    }

    [AvaloniaFact]
    public async Task Generated_engine_metadata_is_hidden_from_contents_until_explicitly_revealed()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        File.WriteAllText(Path.Combine(rig.Project, "main.gd.uid"), "uid://disposable");
        var runtime = Path.Combine(rig.Project, "addons/9to1_level_runtime/level_runtime.gd");
        Directory.CreateDirectory(Path.GetDirectoryName(runtime)!);
        File.WriteAllText(runtime, "extends Node");
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();

        static bool Listed(GamesWorkspacePage page, string key) => Control<SelectingItemsControl>(page, key)
            .Items.Cast<object>().Any(item => item.ToString()!.Contains("main.gd.uid", StringComparison.Ordinal));
        static bool RuntimeListed(GamesWorkspacePage page) => Control<SelectingItemsControl>(page, "files")
            .Items.Cast<object>().Any(item => item.ToString()!.Contains("level_runtime.gd", StringComparison.Ordinal));
        Assert.False(RuntimeListed(page));
        // The resource-UID file is engine metadata, not game content: it is listed
        // honestly behind an explicit reveal rather than shown as an editable asset.
        Assert.False(Listed(page, "files"));
        Assert.True(Control<Button>(page, "contents-generated").IsEffectivelyVisible);
        await page.ActAsync("contents-generated"); mount.Refresh();
        Assert.True(Listed(page, "files"));
        Assert.True(RuntimeListed(page));
        Assert.Contains("Showing generated engine files", Control<TextBlock>(page, "status").Text);

        // The docked drawer reads the same project-scoped reveal, not a second filter.
        await page.ActAsync("3d"); mount.Refresh();
        Assert.True(Listed(page, "asset-tiles"));
        await page.ActAsync("asset-generated"); mount.Refresh();
        Assert.False(Listed(page, "asset-tiles"));
        Assert.Contains("Hiding generated engine files", Control<TextBlock>(page, "status").Text);
        await page.ActAsync("contents"); mount.Refresh();
        Assert.False(Listed(page, "files"));
    }
}
