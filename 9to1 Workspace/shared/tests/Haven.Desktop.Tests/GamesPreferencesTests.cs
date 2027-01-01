using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;
using static Haven.Desktop.Tests.GamesWorkspaceTests;

namespace Haven.Desktop.Tests;

public sealed class GamesPreferencesTests
{
    private static GamesWorkspacePage Page(Profile profile, CancellationToken token) =>
        new(profile, "test", _ => Task.CompletedTask, token, engineCatalog: new DefaultGameEngineCatalog(),
            managedProjectsParent: () => Path.Combine(profile.DataDirectory, "Projects"));

    private static Task Remember(GamesWorkspacePage page, string? root, CancellationToken token) =>
        (Task)typeof(GamesWorkspacePage).GetMethod("RememberCanonicalAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, [root, token])!;

    private static async Task CreateAsync(GamesWorkspacePage page, string name, CancellationToken token)
    {
        await Click(page, "new-project", token);
        Find<TextBox>(page, "new-project-name").Text = name;
        Dispatcher.UIThread.RunJobs();
        await Click(page, "project-create", token);
        Assert.False(page.IsNewProjectOpen);
    }

    [AvaloniaFact]
    public async Task Two_open_tabs_keep_both_new_projects_and_the_last_deliberate_selection()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        using var first = Page(profile, token);
        using var second = Page(profile, token);
        var one = new Window { Width = 1100, Height = 780, Content = first };
        var two = new Window { Width = 1100, Height = 780, Content = second };
        try
        {
            await first.InitializeAsync(token);
            await second.InitializeAsync(token);
            one.Show();
            two.Show();
            await CreateAsync(first, "First", token);
            await CreateAsync(second, "Second", token);
            var file = Assert.Single(Directory.GetFiles(Path.Combine(profile.DataDirectory, "Games"), "workspace-*.json"));
            var a = Path.Combine(profile.DataDirectory, "Projects", "First");
            var b = Path.Combine(profile.DataDirectory, "Projects", "Second");
            async Task Check(string selected, string other)
            {
                using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(file, token));
                Assert.Equal(selected, saved.RootElement.GetProperty("CanonicalRoot").GetString());
                Assert.Equal(new[] { selected, other }, saved.RootElement.GetProperty("CanonicalProjects")
                    .EnumerateArray().Select(item => item.GetString()));
            }
            await Check(b, a);
            await Remember(first, a, token);
            await Check(a, b);
            using var reopened = Page(profile, token);
            await reopened.InitializeAsync(token);
            var window = new Window { Width = 1120, Height = 820, Content = reopened };
            try
            {
                window.Show();
                window.UpdateLayout();
                var buttons = reopened.GetVisualDescendants().OfType<Button>().Where(item => item.IsEffectivelyVisible)
                    .Select(item => AutomationProperties.GetName(item)).ToArray();
                Assert.Contains("Open First", buttons);
                Assert.Contains("Open Second", buttons);
            }
            finally { window.Close(); }
        }
        finally { one.Close(); two.Close(); }
    }

    [AvaloniaFact]
    public async Task Pin_changes_and_layout_metadata_survive_an_unrelated_tab_save()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "", token);
        await File.WriteAllTextAsync(game.Preferences, JsonSerializer.Serialize(new
        {
            Schema = 1, CanonicalProjects = new[] { game.Root }, LevelPanels = new[] { "content" },
            WorkspaceLayout = new { Width = 123 }
        }), token);
        using var first = Page(profile, token);
        using var second = Page(profile, token);
        await first.InitializeAsync(token);
        await second.InitializeAsync(token);
        var window = new Window { Width = 1120, Height = 820, Content = first };
        try
        {
            window.Show();
            window.UpdateLayout();
            var pin = Assert.Single(first.GetVisualDescendants().OfType<Button>(),
                item => AutomationProperties.GetName(item) == "Pin Journey");
            Assert.True(pin.IsEffectivelyVisible && pin.IsEffectivelyEnabled);
            pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (first.HasActiveWork) await Task.Delay(10, timeout.Token);
            await Remember(second, game.Root, token);
            using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(game.Preferences, token));
            Assert.Equal(game.Root, Assert.Single(saved.RootElement.GetProperty("PinnedNativeGames").EnumerateArray()).GetString());
            Assert.Equal("content", Assert.Single(saved.RootElement.GetProperty("LevelPanels").EnumerateArray()).GetString());
            Assert.Equal(123, saved.RootElement.GetProperty("WorkspaceLayout").GetProperty("Width").GetInt32());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_new_selection_evicts_only_an_unpinned_recent_at_the_limit()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "", token);
        var old = Enumerable.Range(0, 100).Select(index => Path.Combine(profile.DataDirectory, index.ToString())).ToArray();
        await File.WriteAllTextAsync(game.Preferences, JsonSerializer.Serialize(new
        {
            Schema = 1, CanonicalProjects = old, PinnedNativeGames = new[] { old[^1] }
        }), token);
        using var page = Page(profile, token);
        await page.InitializeAsync(token);
        await Remember(page, game.Root, token);
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(game.Preferences, token));
        var roots = saved.RootElement.GetProperty("CanonicalProjects").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Equal(100, roots.Length);
        Assert.Equal(game.Root, roots.First());
        Assert.Contains(old.Last(), roots);
        Assert.DoesNotContain(old[^2], roots);
    }

    [AvaloniaTheory]
    [InlineData("{\"Schema\":0}")]
    [InlineData("{\"Schema\":1,\"Schema\":1}")]
    [InlineData("{\"Schema\":1,\"CanonicalProjects\":[\"../unrelated\"]}")]
    [InlineData("{}")]
    [InlineData("{")]
    public async Task Damaged_or_ambiguous_workspace_bytes_are_preserved(string bytes)
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "", token);
        using var first = Page(profile, token);
        await first.InitializeAsync(token);
        await File.WriteAllTextAsync(game.Preferences, bytes, token);
        await Remember(first, game.Root, token);
        using var reopened = Page(profile, token);
        var error = await Record.ExceptionAsync(() => reopened.InitializeAsync(token));
        Assert.True(error is InvalidDataException or JsonException, error?.ToString());
        Assert.Equal(bytes, await File.ReadAllTextAsync(game.Preferences, token));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(game.Preferences)!, "*.tmp"));
    }

    [AvaloniaFact]
    public async Task Cancelled_selection_does_not_advance_prefs_or_publish_a_replacement()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "", token);
        var original = await File.ReadAllBytesAsync(game.Preferences, token);
        using var page = Page(profile, token);
        await page.InitializeAsync(token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Remember(page, game.Root, new(canceled: true)));
        Assert.Equal(original, await File.ReadAllBytesAsync(game.Preferences, token));
        await Remember(page, game.Root, token);
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(game.Preferences, token));
        Assert.Equal(game.Root, saved.RootElement.GetProperty("CanonicalRoot").GetString());
    }
}
