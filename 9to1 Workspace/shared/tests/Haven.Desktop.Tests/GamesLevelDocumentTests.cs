using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesLevelDocumentTests
{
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
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-leveldoc-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public Paths Paths { get; }
        public Rig()
        {
            Directory.CreateDirectory(Project);
            Paths = new(Path.Combine(Root, "profile"));
            File.WriteAllText(Path.Combine(Project, "project.godot"),
                "config_version=5\n[application]\nconfig/name=\"Level document sample\"\nrun/main_scene=\"res://levels/main.tscn\"\n");
            Directory.CreateDirectory(Path.Combine(Project, "levels"));
            File.WriteAllText(Path.Combine(Project, "levels", "main.tscn"), SceneText);
            File.WriteAllText(Path.Combine(Project, "main.gd"), "extends Node\n");
        }
        public const string SceneText = "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n";
        public void Dispose() => Directory.Delete(Root, true);
    }

    private sealed class Mount : IDisposable
    {
        private readonly Window _window;
        public Mount(Control page, Control? sibling = null)
        {
            Control content = page;
            if (sibling is not null)
            {
                sibling.IsVisible = false;
                content = new Grid { Children = { page, sibling } };
            }
            _window = new Window { Content = content, Width = 1180, Height = 900 };
            _window.Show(); _window.Activate();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); _window.UpdateLayout();
        }
        public void Refresh()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
        }
        public void Dispose() => _window.Close();
        public Window Window => _window;
    }

    private static T Control<T>(GamesWorkspacePage page, string key) where T : Control
    {
        var matches = page.AuthoredControls().OfType<T>().Where(control => control.Name == "games-" + key).ToArray();
        return matches.Length == 1 ? matches[0]
            : throw new InvalidOperationException($"Expected one mounted {typeof(T).Name} named games-{key}; found {matches.Length}. "
                + "Materialized controls: " + string.Join(", ", page.GetVisualDescendants().OfType<Control>()
                    .Select(control => control.Name).Where(name => name is not null).Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)));
    }

    private static void ChooseScene(GamesWorkspacePage page, string relative)
    {
        var list = Control<SelectingItemsControl>(page, "files");
        list.SelectedItem = list.Items.Cast<object>().Single(item =>
            item.ToString()!.EndsWith(" · " + relative, StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void Level_route_round_trips_project_identity_and_scene_path()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-route-" + Guid.NewGuid().ToString("N"));
        var address = GamesLevelDocumentRoute.For(root, "levels/space scene.tscn");
        Assert.Equal(AppContentNamespace.NativeApp, address.Namespace);
        Assert.Equal("games", address.Authority);
        Assert.StartsWith("9to1://games/level/", address.Value);
        var route = GamesLevelDocumentRoute.Parse(address);
        Assert.Equal("levels/space scene.tscn", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(root), route.ProjectIdentity);
        Assert.Equal("Scene · space scene", route.Title);
        // The same saved project and level must produce the same tab identity,
        // which is what lets the host focus an already-open level tab.
        Assert.Equal(address, GamesLevelDocumentRoute.For(root + Path.DirectorySeparatorChar, "levels/space scene.tscn"));
        Assert.True(GamesLevelDocumentRoute.IsLevelAddress(address));
        Assert.False(GamesLevelDocumentRoute.IsLevelAddress(
            AppContentAddress.Parse("9to1://games")));
        Assert.NotEqual(GamesLevelDocumentRoute.ProjectIdentityOf(root),
            GamesLevelDocumentRoute.ProjectIdentityOf(root + "-other"));
    }

    [Fact]
    public void Level_route_refuses_traversal_absolute_and_non_scene_paths()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-route-escape-" + Guid.NewGuid().ToString("N"));
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.For(root, "../outside.tscn"));
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.For(root, "levels/../outside.tscn"));
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.For(root, "/absolute.tscn"));
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.For(root, "levels/main.gd"));
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.For(root, ""));
        var identity = GamesLevelDocumentRoute.ProjectIdentityOf(root);
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("../outside.tscn"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var escaped = AppContentAddress.Parse($"9to1://games/level/{identity}/{encoded}");
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.Parse(escaped));
        var notBase64 = AppContentAddress.Parse($"9to1://games/level/{identity}/A");
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.Parse(notBase64));
        Assert.Throws<UnauthorizedAccessException>(() => GamesLevelDocumentRoute.Parse(
            AppContentAddress.Parse($"9to1://files/level/{identity}")));
    }

    [AvaloniaFact]
    public async Task Opening_a_scene_from_Contents_requests_its_own_project_bound_document_tab()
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
        await page.InitializeAsync(token);
        await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("contents"); mount.Refresh();
        ChooseScene(page, "levels/main.tscn");
        await page.ActAsync("open-file"); mount.Refresh();
        var route = GamesLevelDocumentRoute.Parse(AppContentAddress.Parse(Assert.Single(requested)));
        Assert.Equal("levels/main.tscn", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(rig.Project), route.ProjectIdentity);
        // Manage Game keeps Contents; the scene is not loaded into this tab.
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "games-source" && control.IsEffectivelyVisible);
        Assert.Contains("own document tab", Control<TextBlock>(page, "status").Text);
        Assert.True(Control<Button>(page, "contents-add").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task A_level_document_tab_opens_its_saved_scene_without_the_Manage_Game_header()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using (var manager = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var managerMount = new Mount(manager);
            await manager.InitializeAsync(token);
            await manager.OpenProjectAsync(rig.Project, token);
        }
        var route = GamesLevelDocumentRoute.Parse(GamesLevelDocumentRoute.For(rig.Project, "levels/main.tscn"));
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            levelDocument: route);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        Assert.Contains("levels/main.tscn", Control<TextBlock>(page, "scene-heading").Text);
        Assert.Equal("Main scene", Control<TextBlock>(page, "level-badge").Text);
        Assert.Contains("Editing levels/main.tscn as its own scene document",
            Control<TextBlock>(page, "status").Text);
        Assert.False(page.HasDirtySource);
        // The Manage Game header and its project library belong to the manager tab.
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(),
            control => control.Name == "games-project" && control.IsEffectivelyVisible);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
            control => control.Name == "games-new-project" && control.IsEffectivelyVisible);
        Assert.True(Control<TextBlock>(page, "scene-heading").IsEffectivelyVisible);
    }

    [AvaloniaTheory]
    [InlineData("clean")]
    [InlineData("hidden")]
    [InlineData("dirty")]
    [InlineData("other destination")]
    [InlineData("new disk bytes")]
    public async Task Published_HUD_rebinds_only_the_same_clean_scene_tab_without_reopening_or_navigating(string situation)
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using (var manager = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var managerMount = new Mount(manager);
            await manager.InitializeAsync(token);
            await manager.OpenProjectAsync(rig.Project, token);
        }

        const string relative = "levels/main.tscn";
        var route = GamesLevelDocumentRoute.Parse(GamesLevelDocumentRoute.For(rig.Project, relative));
        var navigation = new List<string>();
        var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            levelDocument: route, navigate: (address, _) => { navigation.Add(address); return true; });
        Exception? testFailure = null;
        // Keep the actual native page mounted through its ordinary close path.
        var otherTabControl = new TextBox { Text = "Other tab" };
        using var mount = new Mount(page, otherTabControl);
        try
        {
            await page.InitializeAsync(token);
            // Source is a lazily mounted pane, not a Contents control. Acquire
            // the actual editor through its normal destination before starting.
            await page.ActAsync("source-pane");
            mount.Refresh();
            var tabSource = Control<TextBox>(page, "source");
            Assert.True(tabSource.IsEffectivelyVisible);
            Assert.Equal(Rig.SceneText, tabSource.Text);
            await page.ActAsync("contents");
            mount.Refresh();
            Assert.True(Control<Button>(page, "contents-add").IsEffectivelyVisible);
            var original = page.CaptureHudSceneRebind();
            var path = Path.Combine(rig.Project, relative);
            var savedText = Rig.SceneText + "\n[node name=\"PublishedHud\" type=\"CanvasLayer\" parent=\".\"]\n";
            await File.WriteAllTextAsync(path, savedText, token);
            var published = await new LocalGodotProjectWorkspace().ReadAsync(rig.Project, relative, token);

            if (situation == "hidden")
            {
                page.IsVisible = false;
                otherTabControl.IsVisible = true;
                mount.Refresh();
                Assert.True(otherTabControl.Focus());
                Assert.True(otherTabControl.IsFocused);
            }
            else if (situation == "dirty")
                tabSource.Text = Rig.SceneText + "\n; local draft\n";
            else if (situation == "other destination")
                await page.ActAsync("source-pane");
            else if (situation == "new disk bytes")
                await File.WriteAllTextAsync(path, savedText + "\n; external change\n", token);

            var originalView = page.CaptureHudSceneRebind().View;
            Assert.Equal(situation is "clean" or "hidden", await page.RebindPublishedHudSceneAsync(original, published, token));
            mount.Refresh();
            if (situation == "hidden")
            {
                // A background document can refresh without bringing its tab
                // or authoring controls to the front of the host.
                Assert.False(page.IsEffectivelyVisible);
                Assert.True(otherTabControl.IsFocused);
                otherTabControl.IsVisible = false;
                page.IsVisible = true;
                mount.Refresh();
            }
            Assert.Empty(navigation); // The original mounted editor never requests focus in another tab.
            var refreshed = situation is "clean" or "hidden";
            if (refreshed)
            {
                Assert.False(page.HasDirtySource);
                Assert.True(Control<TextBlock>(page, "scene-heading").IsEffectivelyVisible);
                Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                    control => control.Name == "games-contents-add" && control.IsEffectivelyVisible);
            }
            else
            {
                Assert.Equal(originalView, page.CaptureHudSceneRebind().View);
                Assert.Equal(situation == "dirty", page.HasDirtySource);
            }
            // Inspect the source without reopening the scene or its tab.
            if (page.CaptureHudSceneRebind().View != "development")
                await page.ActAsync("source-pane");
            mount.Refresh();
            var sameEditor = Control<TextBox>(page, "source");
            Assert.Same(tabSource, sameEditor);
            Assert.True(sameEditor.IsEffectivelyVisible);
            Assert.Equal(refreshed ? savedText : situation == "dirty" ? Rig.SceneText + "\n; local draft\n" : Rig.SceneText,
                sameEditor.Text);
            Assert.Empty(navigation);
            if (situation == "dirty")
            {
                Assert.False(page.PrepareToClose());
                page.PersistDraftNow();
                var journal = Assert.Single(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "draft-*.json"));
                Assert.Contains("; local draft", await File.ReadAllTextAsync(journal, token));
                // Reload is the ordinary two-step conflict recovery. After
                // preserving the verified draft, reapply it to the new disk base.
                await page.ActAsync("reload");
                Assert.True(page.HasDirtySource);
                await page.ActAsync("reload");
                Assert.Equal(savedText, sameEditor.Text);
                sameEditor.Text = savedText + "\n; local draft\n";
                await page.ActAsync("save");
                Assert.Equal(savedText + "\n; local draft\n", await File.ReadAllTextAsync(path, token));
            }
        }
        catch (Exception error) { testFailure = error; throw; }
        finally
        {
            try
            {
                // On an earlier assertion failure delay disposal until the
                // disposable page has used ordinary explicit reload/discard.
                // A cleanup failure must not hide the original assertion.
                if (page.HasDirtySource)
                {
                    await page.ActAsync("reload");
                    if (page.HasDirtySource) await page.ActAsync("reload");
                }
                await page.StopEngineAuthoringAsync();
                Assert.True(page.PrepareToClose());
                page.Dispose();
            }
            catch (Exception cleanup) when (testFailure is not null)
            {
                throw new AggregateException("The scene verification and its normal close both failed.", testFailure, cleanup);
            }
        }
    }

    [AvaloniaFact]
    public async Task Reopening_Manage_Game_routes_its_remembered_scene_to_a_document_tab_instead_of_opening_it_twice()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var directory = Path.Combine(rig.Paths.DataDirectory, "Games");
        Directory.CreateDirectory(directory);
        var profile = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("test"))).ToLowerInvariant();
        File.WriteAllText(Path.Combine(directory, "workspace-" + profile + ".json"),
            "{\"Schema\":1,\"SelectedRoot\":" + System.Text.Json.JsonSerializer.Serialize(rig.Project)
            + ",\"SelectedFile\":\"levels/main.tscn\",\"View\":\"3d\"}");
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
        await page.InitializeAsync(token); mount.Refresh();
        // The remembered scene becomes its own document tab, so Manage Game must
        // not also hold an in-place editor and its recovery lease for that file.
        var route = GamesLevelDocumentRoute.Parse(AppContentAddress.Parse(Assert.Single(requested)));
        Assert.Equal("levels/main.tscn", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(rig.Project), route.ProjectIdentity);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "games-source" && control.IsEffectivelyVisible);
        Assert.Contains("own document tab", Control<TextBlock>(page, "status").Text);
        Assert.True(Control<Button>(page, "contents-add").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task A_restored_Manage_Game_stays_on_Contents_when_the_host_already_holds_the_level_tab()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var directory = Path.Combine(rig.Paths.DataDirectory, "Games");
        Directory.CreateDirectory(directory);
        var profile = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("test"))).ToLowerInvariant();
        File.WriteAllText(Path.Combine(directory, "workspace-" + profile + ".json"),
            "{\"Schema\":1,\"SelectedRoot\":" + System.Text.Json.JsonSerializer.Serialize(rig.Project)
            + ",\"SelectedFile\":\"levels/main.tscn\",\"View\":\"3d\"}");
        // Restoring saved tabs has no current action: the host may already hold
        // the level's own tab, so its navigation request is refused. The saved
        // Manage Game tab must still publish on Contents rather than fail.
        var requested = new List<string>();
        bool Navigate(string address, Task settlement)
        {
            Assert.False(settlement.IsFaulted);
            requested.Add(address);
            return false;
        }
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            navigate: Navigate);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        Assert.NotEmpty(requested);
        var route = GamesLevelDocumentRoute.Parse(AppContentAddress.Parse(requested[0]));
        Assert.Equal("levels/main.tscn", route.RelativePath);
        Assert.True(Control<Button>(page, "contents-add").IsEffectivelyVisible);
        Assert.Contains("keeps its own saved scene tab", Control<TextBlock>(page, "status").Text);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "games-source" && control.IsEffectivelyVisible);
        // A refused route must not fall back to an in-place editor: that would
        // hold the level's exclusive recovery lease beside its own tab.
        Assert.Empty(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "draft-*.json.lock"));
    }

    [AvaloniaFact]
    public async Task Manage_Game_Scene_destination_routes_the_open_level_instead_of_a_second_editor()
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
        await page.InitializeAsync(token); mount.Refresh();
        await page.OpenProjectAsync(rig.Project, token); mount.Refresh();
        await page.ActAsync("scene"); mount.Refresh();
        // Choose the Scene destination from Manage Game: the level is already
        // its own document tab, so focus that tab instead of opening the same
        // file in place with a second draft.
        var route = GamesLevelDocumentRoute.Parse(AppContentAddress.Parse(Assert.Single(requested)));
        Assert.Equal("levels/main.tscn", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(rig.Project), route.ProjectIdentity);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "games-source" && control.IsEffectivelyVisible);
        Assert.True(Control<Button>(page, "contents-add").IsEffectivelyVisible);
        Assert.Contains("own document tab", Control<TextBlock>(page, "status").Text);
        Assert.Empty(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "draft-*.json.lock"));
    }

    [AvaloniaFact]
    public async Task A_level_document_routes_a_different_level_to_its_own_tab_instead_of_replacing_itself()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        File.WriteAllText(Path.Combine(rig.Project, "levels", "second.tscn"),
            Rig.SceneText.Replace("World", "Second", StringComparison.Ordinal));
        var current = GamesLevelDocumentRoute.Parse(GamesLevelDocumentRoute.For(rig.Project, "levels/main.tscn"));
        using (var manager = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var managerMount = new Mount(manager);
            await manager.InitializeAsync(token);
            await manager.OpenProjectAsync(rig.Project, token);
        }
        var requested = new List<string>();
        bool Navigate(string address, Task settlement)
        {
            Assert.False(settlement.IsFaulted);
            requested.Add(address);
            return true;
        }
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            navigate: Navigate, levelDocument: current);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        // Opening the level this tab already holds is a no-op: no second tab and
        // no in-place reload that could disturb the visible scene.
        await OpenTileAsync(page, mount, "main.tscn");
        Assert.Empty(requested);
        Assert.Contains("levels/main.tscn", Control<TextBlock>(page, "scene-heading").Text);
        // Opening a different level must route to its own document instead of
        // replacing this level document with another scene path.
        await OpenTileAsync(page, mount, "second.tscn");
        var route = GamesLevelDocumentRoute.Parse(AppContentAddress.Parse(Assert.Single(requested)));
        Assert.Equal("levels/second.tscn", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(rig.Project), route.ProjectIdentity);
        Assert.Contains("levels/main.tscn", Control<TextBlock>(page, "scene-heading").Text);
        Assert.Contains("own document tab", Control<TextBlock>(page, "status").Text);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "games-source" && control.IsEffectivelyVisible);
    }

    private static async Task OpenTileAsync(GamesWorkspacePage page, Mount mount, string name)
    {
        var tiles = Control<SelectingItemsControl>(page, "asset-tiles");
        tiles.SelectedItem = tiles.Items.Cast<object>().Single(item => item.ToString() == name);
        mount.Refresh();
        await page.OpenSelectedAssetAsync();
        mount.Refresh();
    }

    [AvaloniaFact]
    public async Task A_level_route_for_a_project_that_is_not_saved_in_this_profile_is_refused_clearly()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var route = GamesLevelDocumentRoute.Parse(GamesLevelDocumentRoute.For(rig.Project, "levels/main.tscn"));
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            levelDocument: route);
        using var mount = new Mount(page);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => page.InitializeAsync(token));
        Assert.Contains("saved game projects", error.Message);
        Assert.Null(page.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(control => control.Name == "games-source")?.Text);
    }
}
