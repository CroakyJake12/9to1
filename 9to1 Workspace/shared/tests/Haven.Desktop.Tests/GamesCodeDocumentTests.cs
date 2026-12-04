using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesCodeDocumentTests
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
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-code-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public Paths Paths { get; }
        public Rig()
        {
            Directory.CreateDirectory(Project);
            Paths = new(Path.Combine(Root, "profile"));
            File.WriteAllText(Path.Combine(Project, "project.godot"),
                "config_version=5\n[application]\nconfig/name=\"Code document sample\"\nrun/main_scene=\"res://levels/main.tscn\"\n");
            Directory.CreateDirectory(Path.Combine(Project, "levels"));
            File.WriteAllText(Path.Combine(Project, "levels", "main.tscn"), SceneText);
            File.WriteAllText(Path.Combine(Project, "hello.gd"), "extends Node\n");
            File.WriteAllText(Path.Combine(Project, "tint.gdshader"), "shader_type canvas_item;\n");
        }
        public const string SceneText = "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n";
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

    [AvaloniaFact]
    public void Code_route_round_trips_project_identity_and_source_path()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-code-route-" + Guid.NewGuid().ToString("N"));
        var address = GamesCodeDocumentRoute.For(root, "scripts/space script.gd");
        Assert.Equal(AppContentNamespace.NativeApp, address.Namespace);
        Assert.Equal("games", address.Authority);
        Assert.StartsWith("9to1://games/code/", address.Value);
        var route = GamesCodeDocumentRoute.Parse(address);
        Assert.Equal("scripts/space script.gd", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(root), route.ProjectIdentity);
        Assert.Equal("Code · space script.gd", route.Title);
        // The same saved project and code file produce the same tab identity.
        Assert.Equal(address, GamesCodeDocumentRoute.For(root + Path.DirectorySeparatorChar, "scripts/space script.gd"));
        Assert.True(GamesCodeDocumentRoute.IsCodeAddress(address));
        Assert.False(GamesCodeDocumentRoute.IsCodeAddress(AppContentAddress.Parse("9to1://games")));
        Assert.False(GamesCodeDocumentRoute.IsCodeAddress(
            GamesLevelDocumentRoute.For(root, "levels/main.tscn")));
    }

    [Fact]
    public void Code_route_refuses_traversal_absolute_and_non_code_paths()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-code-escape-" + Guid.NewGuid().ToString("N"));
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.For(root, "../outside.gd"));
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.For(root, "scripts/../outside.gd"));
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.For(root, "/absolute.gd"));
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.For(root, "levels/main.tscn"));
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.For(root, "sprite.png"));
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.For(root, ""));
        var identity = GamesLevelDocumentRoute.ProjectIdentityOf(root);
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("../outside.gd"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var escaped = AppContentAddress.Parse($"9to1://games/code/{identity}/{encoded}");
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.Parse(escaped));
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.Parse(
            AppContentAddress.Parse($"9to1://games/code/{identity}")));
        Assert.Throws<UnauthorizedAccessException>(() => GamesCodeDocumentRoute.Parse(
            AppContentAddress.Parse($"9to1://files/code/{identity}")));
    }

    [AvaloniaFact]
    public async Task Opening_a_script_from_Manage_Game_requests_its_own_code_document_tab()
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
        mount.Refresh();
        await page.ActAsync("contents"); mount.Refresh();
        var files = Control<SelectingItemsControl>(page, "files");
        files.SelectedItem = files.Items.Cast<object>().Single(item =>
            item.ToString()!.EndsWith(" · hello.gd", StringComparison.Ordinal));
        await page.ActAsync("open-file"); mount.Refresh();
        var route = GamesCodeDocumentRoute.Parse(AppContentAddress.Parse(Assert.Single(requested)));
        Assert.Equal("hello.gd", route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(rig.Project), route.ProjectIdentity);
        // Manage Game keeps Contents; the script is not loaded in this tab.
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "games-source" && control.IsEffectivelyVisible);
        Assert.Contains("own code document tab", Control<TextBlock>(page, "status").Text);
    }

    [AvaloniaFact]
    public async Task A_code_document_tab_opens_its_saved_script_without_the_Manage_Game_header()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using (var manager = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var managerMount = new Mount(manager);
            await manager.InitializeAsync(token);
            await manager.OpenProjectAsync(rig.Project, token);
        }
        var route = GamesCodeDocumentRoute.Parse(GamesCodeDocumentRoute.For(rig.Project, "hello.gd"));
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            codeDocument: route);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        Assert.Equal("hello.gd", Control<TextBlock>(page, "file-heading").Text);
        Assert.Contains("extends Node", Control<TextBox>(page, "source").Text);
        Assert.Contains("own code document", Control<TextBlock>(page, "status").Text);
        Assert.True(Control<TextBox>(page, "source").IsEffectivelyVisible);
        Assert.False(page.HasDirtySource);
        // The project library belongs to Manage Game, not to this document tab.
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(),
            control => control.Name == "games-project" && control.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task A_code_document_does_not_open_another_code_file_in_place()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using (var manager = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token))
        {
            using var managerMount = new Mount(manager);
            await manager.InitializeAsync(token);
            await manager.OpenProjectAsync(rig.Project, token);
        }
        var route = GamesCodeDocumentRoute.Parse(GamesCodeDocumentRoute.For(rig.Project, "hello.gd"));
        var requested = new List<string>();
        bool Navigate(string address, Task settlement)
        {
            Assert.False(settlement.IsFaulted);
            requested.Add(address);
            return true;
        }
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            navigate: Navigate, codeDocument: route);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();
        // Opening the file this document already holds is a no-op.
        var tiles = Control<SelectingItemsControl>(page, "asset-tiles");
        tiles.SelectedItem = tiles.Items.Cast<object>().Single(item => item.ToString() == "hello.gd");
        await page.OpenSelectedAssetAsync(); mount.Refresh();
        Assert.Empty(requested);
        Assert.Equal("hello.gd", Control<TextBlock>(page, "file-heading").Text);
        // A different shader must route to its own tab, not replace this one.
        tiles.SelectedItem = tiles.Items.Cast<object>().Single(item => item.ToString() == "tint.gdshader");
        await page.OpenSelectedAssetAsync(); mount.Refresh();
        var other = GamesCodeDocumentRoute.Parse(AppContentAddress.Parse(Assert.Single(requested)));
        Assert.Equal("tint.gdshader", other.RelativePath);
        Assert.Equal("hello.gd", Control<TextBlock>(page, "file-heading").Text);
    }

    [AvaloniaFact]
    public async Task A_code_route_for_a_project_that_is_not_saved_in_this_profile_is_refused_clearly()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        var route = GamesCodeDocumentRoute.Parse(GamesCodeDocumentRoute.For(rig.Project, "hello.gd"));
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token,
            codeDocument: route);
        using var mount = new Mount(page);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => page.InitializeAsync(token));
        Assert.Contains("saved game projects", error.Message);
        Assert.Null(page.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(control => control.Name == "games-source")?.Text);
    }
}
