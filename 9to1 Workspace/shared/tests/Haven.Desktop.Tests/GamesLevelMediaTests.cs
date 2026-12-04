using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesLevelMediaTests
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
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-level-media-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public Paths Paths { get; }
        public Rig()
        {
            Directory.CreateDirectory(Path.Combine(Project, "levels"));
            Paths = new(Path.Combine(Root, "profile"));
            File.WriteAllText(Path.Combine(Project, "project.godot"),
                "config_version=5\n[application]\nconfig/name=\"Level media sample\"\nrun/main_scene=\"res://levels/main.tscn\"\n");
            File.WriteAllText(Path.Combine(Project, "levels", "main.tscn"),
                "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n");
            File.WriteAllText(Path.Combine(Project, "hello.gd"), "extends Node\n");
            File.WriteAllBytes(Path.Combine(Project, "sprite.png"), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII="));
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    private sealed class Mount : IDisposable
    {
        private readonly Window _window;
        public Mount(Control page)
        {
            _window = new Window { Content = page, Width = 1180, Height = 900 };
            _window.Show(); _window.Activate();
            Refresh();
        }
        public void Refresh()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
        }
        public void Dispose() => _window.Close();
    }

    private static T Control<T>(GamesWorkspacePage page, string key) where T : Control
    {
        var match = page.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == "games-" + key);
        return match ?? throw new InvalidOperationException("No materialized control named games-" + key + ". Materialized: "
            + string.Join(", ", page.GetVisualDescendants().OfType<Control>().Select(control => control.Name)
                .Where(name => name is not null).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
    }

    private static void SelectTile(GamesWorkspacePage page, string relativePath)
    {
        var tiles = Control<SelectingItemsControl>(page, "asset-tiles");
        tiles.SelectedItem = tiles.Items.Cast<object>().Single(item =>
            item.ToString()!.Contains(relativePath, StringComparison.Ordinal));
    }

    private static async Task<GamesWorkspacePage> OpenLevelAsync(Rig rig, CancellationToken token,
        Func<string, Task, bool>? navigate = null)
    {
        using (var manager = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var managerMount = new Mount(manager);
            await manager.InitializeAsync(token);
            await manager.OpenProjectAsync(rig.Project, token);
        }
        var route = GamesLevelDocumentRoute.Parse(GamesLevelDocumentRoute.For(rig.Project, "levels/main.tscn"));
        return new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            navigate: navigate, levelDocument: route);
    }

    [AvaloniaFact]
    public async Task Opening_a_script_from_a_level_document_keeps_the_level_and_opens_its_code_document()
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
        using var page = await OpenLevelAsync(rig, token, Navigate);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        SelectTile(page, "hello.gd");
        await page.OpenSelectedAssetAsync(); mount.Refresh();
        var route = GamesCodeDocumentRoute.Parse(AppContentAddress.Parse(Assert.Single(requested)));
        Assert.Equal("hello.gd", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(rig.Project), route.ProjectIdentity);
        // The level document keeps its own level; the script gets its own Code tab.
        Assert.Contains("levels/main.tscn", Control<TextBlock>(page, "scene-heading").Text);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "games-source" && control.IsEffectivelyVisible);
        Assert.Contains("own code document tab", Control<TextBlock>(page, "status").Text);
        Assert.False(page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Hosts_without_navigation_keep_the_in_place_script_editor()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = await OpenLevelAsync(rig, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        SelectTile(page, "hello.gd");
        await page.OpenSelectedAssetAsync(); mount.Refresh();
        Assert.Equal("hello.gd", Control<TextBlock>(page, "file-heading").Text);
        Assert.True(Control<TextBox>(page, "source").IsEffectivelyVisible);
        Assert.Contains("extends Node", Control<TextBox>(page, "source").Text);
        Assert.Contains("source editor", Control<TextBlock>(page, "status").Text);
        Assert.False(page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Opening_an_image_from_a_level_document_shows_its_real_preview()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = await OpenLevelAsync(rig, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        SelectTile(page, "sprite.png");
        await page.OpenSelectedAssetAsync(); mount.Refresh();
        Assert.Contains("sprite.png", Control<TextBlock>(page, "asset-info").Text);
        Assert.NotNull(Control<Image>(page, "asset-preview").Source);
        Assert.Contains("Showing sprite.png in Assets.", Control<TextBlock>(page, "status").Text);
        Assert.False(page.HasDirtySource);
    }
}
