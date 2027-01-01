using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;
using static Haven.Desktop.Tests.GamesWorkspaceTests;

namespace Haven.Desktop.Tests;

public sealed class GamesWorkspaceSprintTests
{
    [AvaloniaTheory]
    [InlineData("flat", "2d")]
    [InlineData("depth", "3d")]
    public async Task Local_creation_uses_the_reviewed_dimension_and_stages_a_pinned_project(string button, string dimension)
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        using var page = new GamesWorkspacePage(profile, "test", _ => Task.CompletedTask, token,
            managedProjectsParent: () => profile.DataDirectory, engineCatalog: new DefaultGameEngineCatalog());
        var window = new Window { Content = page, Width = 1180, Height = 900 };
        try
        {
            await page.InitializeAsync(token);
            window.Show();
            await Click(page, "new-project", token);
            Assert.True(page.IsNewProjectOpen);
            var input = Find<TextBox>(page, "new-project-name");
            input.Text = "../outside";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(Find<Button>(page, "project-create").IsEffectivelyEnabled);
            input.Text = "Journey";
            await Click(page, "dimension-" + button, token);
            await Click(page, "project-create", token);
            Assert.False(page.IsNewProjectOpen, page.IsNewProjectOpen ? Find<TextBlock>(page, "new-project-notice").Text : "");
            var root = Path.Combine(profile.DataDirectory, "Journey");
            var store = new GamesCanonicalProjectStore();
            var game = await store.OpenProjectAsync(root, token);
            Assert.Equal(GameEngineFoundation.PinnedUe6Revision, game.Engine.Revision);
            Assert.Equal(dimension, Assert.Single(game.Scenes).Dimension);
            Assert.Equal(dimension, (await store.OpenSceneAsync(root, game.Scenes[0].Path, token)).Dimension);
            Assert.Single(Directory.GetFiles(root, "*.uproject"));
            Assert.Single(Directory.GetFiles(root, "GamesEditorBridge.uplugin", SearchOption.AllDirectories));
            Assert.Single(Directory.GetFiles(root, "NineToOneExtension.verse", SearchOption.AllDirectories));
            Assert.True(page.PrepareToClose());
            var preferences = Assert.Single(Directory.GetFiles(Path.Combine(profile.DataDirectory, "Games"), "workspace-*.json"));
            using var document = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(preferences, token));
            Assert.Equal(root, Assert.Single(document.RootElement.GetProperty("CanonicalProjects").EnumerateArray()).GetString());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Colliding_folder_stays_untouched_and_creation_can_be_cancelled()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var root = Directory.CreateDirectory(Path.Combine(profile.DataDirectory, "Existing")).FullName;
        var file = Path.Combine(root, "Notes.txt");
        await File.WriteAllTextAsync(file, "preserve", token);
        using var page = new GamesWorkspacePage(profile, "test", _ => Task.CompletedTask, token,
            managedProjectsParent: () => profile.DataDirectory, engineCatalog: new DefaultGameEngineCatalog());
        var window = new Window { Content = page, Width = 1180, Height = 900 };
        try
        {
            await page.InitializeAsync(token);
            window.Show();
            await Click(page, "new-project", token);
            Find<TextBox>(page, "new-project-name").Text = "Existing";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Click(page, "project-create", token);
            Assert.True(page.IsNewProjectOpen);
            Assert.Contains("already exists", Find<TextBlock>(page, "new-project-notice").Text);
            Assert.Equal(file, Assert.Single(Directory.GetFileSystemEntries(root)));
            Assert.Equal("preserve", await File.ReadAllTextAsync(file, token));
            await Click(page, "project-create-cancel", token);
            Assert.False(page.IsNewProjectOpen);
            Assert.True(page.PrepareToClose());
        }
        finally { window.Close(); }
    }
}
