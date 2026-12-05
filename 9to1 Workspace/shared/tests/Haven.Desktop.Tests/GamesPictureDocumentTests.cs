using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesPictureDocumentTests
{
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=";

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
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-picture-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public Paths Paths { get; }
        public Rig()
        {
            Directory.CreateDirectory(Project);
            Paths = new(Path.Combine(Root, "profile"));
            File.WriteAllText(Path.Combine(Project, "project.godot"),
                "config_version=5\n[application]\nconfig/name=\"Picture document sample\"\nrun/main_scene=\"res://levels/main.tscn\"\n");
            Directory.CreateDirectory(Path.Combine(Project, "levels"));
            File.WriteAllText(Path.Combine(Project, "levels", "main.tscn"),
                "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n");
            Directory.CreateDirectory(Path.Combine(Project, "art"));
            File.WriteAllBytes(Path.Combine(Project, "art", "brand mark.png"), Convert.FromBase64String(OnePixelPng));
            File.WriteAllText(Path.Combine(Project, "hello.gd"), "extends Node\n");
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
        var matches = page.GetVisualDescendants().OfType<T>().Where(control => control.Name == "games-" + key).ToArray();
        return matches.Length == 1 ? matches[0]
            : throw new InvalidOperationException($"Expected one mounted {typeof(T).Name} named games-{key}; found {matches.Length}. "
                + "Materialized controls: " + string.Join(", ", page.GetVisualDescendants().OfType<Control>()
                    .Select(control => control.Name).Where(name => name is not null).Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)));
    }

    private static void ChooseFile(GamesWorkspacePage page, string relative)
    {
        var list = Control<SelectingItemsControl>(page, "files");
        list.SelectedItem = list.Items.Cast<object>().Single(item =>
            item.ToString()!.EndsWith(" · " + relative, StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void Picture_route_round_trips_project_identity_and_image_path()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-picture-route-" + Guid.NewGuid().ToString("N"));
        var address = GamesPictureDocumentRoute.For(root, "art/brand mark.png");
        Assert.Equal(AppContentNamespace.NativeApp, address.Namespace);
        Assert.Equal("games", address.Authority);
        Assert.StartsWith("9to1://games/picture/", address.Value);
        var route = GamesPictureDocumentRoute.Parse(address);
        Assert.Equal("art/brand mark.png", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(root), route.ProjectIdentity);
        Assert.Equal("Picture · brand mark.png", route.Title);
        // The same saved project and image produce the same tab identity.
        Assert.Equal(address, GamesPictureDocumentRoute.For(root + Path.DirectorySeparatorChar, "art/brand mark.png"));
        Assert.True(GamesPictureDocumentRoute.IsPictureAddress(address));
        Assert.False(GamesPictureDocumentRoute.IsPictureAddress(AppContentAddress.Parse("9to1://games")));
        Assert.False(GamesPictureDocumentRoute.IsPictureAddress(
            GamesCodeDocumentRoute.For(root, "hello.gd")));
        Assert.False(GamesPictureDocumentRoute.IsPictureAddress(
            GamesLevelDocumentRoute.For(root, "levels/main.tscn")));
    }

    [Fact]
    public void Picture_route_refuses_traversal_absolute_and_non_picture_paths()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-picture-escape-" + Guid.NewGuid().ToString("N"));
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.For(root, "../outside.png"));
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.For(root, "art/../outside.png"));
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.For(root, "/absolute.png"));
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.For(root, "hello.gd"));
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.For(root, "levels/main.tscn"));
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.For(root, "notes.txt"));
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.For(root, ""));
        var identity = GamesLevelDocumentRoute.ProjectIdentityOf(root);
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("../outside.png"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var escaped = AppContentAddress.Parse($"9to1://games/picture/{identity}/{encoded}");
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.Parse(escaped));
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.Parse(
            AppContentAddress.Parse($"9to1://games/picture/{identity}")));
        Assert.Throws<UnauthorizedAccessException>(() => GamesPictureDocumentRoute.Parse(
            AppContentAddress.Parse($"9to1://files/picture/{identity}")));
    }

    [AvaloniaFact]
    public async Task Opening_an_image_from_Manage_Game_requests_its_own_picture_document_tab()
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
        ChooseFile(page, "art/brand mark.png");
        await page.ActAsync("open-file"); mount.Refresh();
        var route = GamesPictureDocumentRoute.Parse(AppContentAddress.Parse(Assert.Single(requested)));
        Assert.Equal("art/brand mark.png", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(rig.Project), route.ProjectIdentity);
        // Manage Game keeps Contents; the image is not loaded into this tab.
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Image>(),
            control => control.Name == "games-asset-preview" && control.Source is not null);
        Assert.Contains("own picture document tab", Control<TextBlock>(page, "status").Text);
        Assert.True(Control<Button>(page, "contents-add").IsEffectivelyVisible);
        // Manage Game keeps its scene run controls; only the Picture document
        // removes them.
        Assert.True(Control<Button>(page, "run-engine").IsEffectivelyVisible);
        Assert.True(Control<Button>(page, "stop").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task A_picture_document_tab_shows_its_saved_image_without_the_Manage_Game_header()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using (var manager = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var managerMount = new Mount(manager);
            await manager.InitializeAsync(token);
            await manager.OpenProjectAsync(rig.Project, token);
        }
        var route = GamesPictureDocumentRoute.Parse(
            GamesPictureDocumentRoute.For(rig.Project, "art/brand mark.png"));
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            pictureDocument: route);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        Assert.Equal("art/brand mark.png", Control<TextBlock>(page, "picture-heading").Text);
        Assert.Contains("1 × 1", Control<TextBlock>(page, "picture-info").Text);
        Assert.Contains("image/png", Control<TextBlock>(page, "picture-info").Text);
        Assert.NotNull(Control<Image>(page, "picture-preview").Source);
        Assert.Contains("own picture document", Control<TextBlock>(page, "status").Text);
        Assert.False(page.HasDirtySource);
        // Run and Stop belong to a scene. A Picture document has no scene to
        // start, so they must not sit in its status row as inert controls.
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
            control => control.Name is "games-run-engine" or "games-stop");
        // The status text itself remains visible in the Picture document.
        Assert.True(Control<TextBlock>(page, "status").IsEffectivelyVisible);
        // The Manage Game header and its project library belong to the manager tab.
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(),
            control => control.Name == "games-project" && control.IsEffectivelyVisible);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
            control => control.Name == "games-new-project" && control.IsEffectivelyVisible);
        Assert.True(Control<Image>(page, "picture-preview").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task A_picture_route_for_a_project_that_is_not_saved_in_this_profile_is_refused_clearly()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var route = GamesPictureDocumentRoute.Parse(
            GamesPictureDocumentRoute.For(rig.Project, "art/brand mark.png"));
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            pictureDocument: route);
        using var mount = new Mount(page);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => page.InitializeAsync(token));
        Assert.Contains("saved game projects", error.Message);
        Assert.Null(Control<Image>(page, "picture-preview").Source);
    }
}
