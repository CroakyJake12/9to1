using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application.Games;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;
using static Haven.Desktop.Tests.GamesWorkspaceTests;

namespace Haven.Desktop.Tests;

public sealed class GamesNativeAuthoringTests
{
    private sealed class Appearance(CuiAppearance appearance) : ICuiThemePreferenceSource
    {
        public CuiThemePreferenceSnapshot Current { get; } = new("Professional", 1, "games-authoring", true,
            CuiAccessibilitySettings.Default, appearance);
        public event EventHandler? Changed { add { } remove { } }
    }

    private static GamesWorkspacePage Page(Profile profile, SavedGame game, CancellationToken token,
        Func<CancellationToken, Task> authorise, CuiThemePreferenceContext? theme = null) =>
        new(profile, "test", authorise, token, theme,
            levelDocument: GamesLevelDocumentRoute.Parse(GamesLevelDocumentRoute.For(game.Root, "scenes/main.scene")),
            engineCatalog: new DefaultGameEngineCatalog());

    [AvaloniaTheory]
    [InlineData("position", "1.5", "7", "-2")]
    [InlineData("rotation", "90", "-15.5", "180")]
    [InlineData("scale", "2", "3.25", "1.25")]
    public async Task Inspector_commits_only_finite_approved_values_for_the_displayed_scene(
        string property, string x, string y, string z)
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "public class Logic { }", token);
        var store = new GamesCanonicalProjectStore();
        var file = Path.Combine(game.Root, "scenes/main.scene");
        var before = await File.ReadAllBytesAsync(file, token);
        var deny = false;
        using var page = Page(profile, game, token, _ => deny
            ? Task.FromException(new UnauthorizedAccessException("Access expired.")) : Task.CompletedTask);
        var window = new Window { Width = 1260, Height = 870, Content = page };
        try
        {
            await page.InitializeAsync(token);
            window.Show();
            window.UpdateLayout();
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(), button =>
                button.Name == "games-level-run" && button.IsEffectivelyVisible);
            if (!page.GetVisualDescendants().OfType<Button>().Any(button =>
                button.Name == "games-level-transform" && button.IsEffectivelyVisible))
            {
                await Click(page, "float-panels", token);
                await Click(page, "float-properties", token);
            }
            await Click(page, "level-transform", token);
            var fields = new[] { "x", "y", "z" }.Select(axis =>
                Find<TextBox>(page, "canonical-" + property + "-" + axis)).ToArray();
            Assert.All(fields, field =>
            {
                Assert.True(field.IsEffectivelyVisible && !field.IsReadOnly);
                Assert.True(field.Bounds.Width >= 32, field.Bounds.ToString());
            });
            var command = "canonical-set-" + property;
            fields[0].Text = "NaN";
            await Click(page, command, token);
            Assert.Equal(before, await File.ReadAllBytesAsync(file, token));
            fields[0].Text = x;
            fields[1].Text = y;
            fields[2].Text = z;
            deny = true;
            await Click(page, command, token);
            Assert.Equal(before, await File.ReadAllBytesAsync(file, token));
            deny = false;
            await Click(page, command, token);
            var scene = await store.OpenSceneAsync(game.Root, "scenes/main.scene", token);
            var transform = Assert.Single(scene.Entities).Transform;
            var actual = property switch
            {
                "position" => transform.Position,
                "rotation" => transform.Rotation,
                _ => transform.Scale
            };
            Assert.Equal(new[] { x, y, z }.Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)), actual);
            await Click(page, "float-undo", token);
            Assert.Equal(before, await File.ReadAllBytesAsync(file, token));
            var external = await store.AddEntityAsync(game.Root, "scenes/main.scene", "Other view", null, token);
            var changed = await File.ReadAllBytesAsync(file, token);
            fields[0].Text = "4";
            await Click(page, command, token);
            Assert.Equal(changed, await File.ReadAllBytesAsync(file, token));
            Assert.Contains((await store.OpenSceneAsync(game.Root, "scenes/main.scene", token)).Entities,
                entity => entity.Id == external.Id);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Content_drawer_preserves_a_refused_import_then_reopens_the_saved_asset_and_rendered_CUI()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "public class Logic { }", token);
        var store = new GamesCanonicalProjectStore();
        var source = Path.Combine(profile.DataDirectory, "reference.txt");
        var deny = false;
        using var page = Page(profile, game, token, _ => deny
            ? Task.FromException(new UnauthorizedAccessException("Access expired.")) : Task.CompletedTask);
        var window = new Window { Width = 1220, Height = 840, Content = page };
        try
        {
            await page.InitializeAsync(token);
            window.Show();
            window.UpdateLayout();
            await Click(page, "level-content", token);
            var field = Find<TextBox>(page, "canonical-asset-path");
            Assert.True(field.IsEffectivelyVisible && !field.IsReadOnly);
            field.Text = source;
            await Click(page, "canonical-import-asset", token);
            Assert.Equal(source, field.Text);
            Assert.Empty((await store.OpenProjectAsync(game.Root, token)).Assets);
            await File.WriteAllTextAsync(source, "reference content", token);
            deny = true;
            await Click(page, "canonical-import-asset", token);
            Assert.Empty((await store.OpenProjectAsync(game.Root, token)).Assets);
            Assert.Equal(source, field.Text);
            deny = false;
            await Click(page, "canonical-import-asset", token);
            var asset = Assert.Single((await store.OpenProjectAsync(game.Root, token)).Assets);
            Assert.Equal("reference content", await File.ReadAllTextAsync(Path.Combine(game.Root, asset.Path), token));
            Assert.Equal("reference content", await File.ReadAllTextAsync(source, token));
            Assert.True(string.IsNullOrEmpty(field.Text));
            Assert.False(Find<Button>(page, "canonical-click-hud").IsEffectivelyEnabled);
            await Click(page, "canonical-add-hud", token);
            var button = Assert.Single(await store.GetHudButtonsAsync(game.Root, token));
            Assert.True(Find<Button>(page, "canonical-click-hud").IsEffectivelyEnabled);
            Assert.Contains(page.GetVisualDescendants().OfType<Button>(), control =>
                control.IsEffectivelyVisible && control.Content?.ToString() == button.ButtonText);
            var bytes = await File.ReadAllBytesAsync(Path.Combine(game.Root, button.UiPath), token);
            await Click(page, "canonical-add-hud", token);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(game.Root, button.UiPath), token));
            Assert.Single((await store.OpenProjectAsync(game.Root, token)).Ui);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(CuiAppearance.Dark, "modelling", 1)]
    [InlineData(CuiAppearance.Bright, "landscape", 1)]
    [InlineData(CuiAppearance.Bright, "pgc", 9)]
    public async Task Placement_undo_and_redo_round_trip_the_same_scene_without_changing_project_files(
        CuiAppearance appearance, string tool, int count)
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "public class Logic { }", token);
        var store = new GamesCanonicalProjectStore();
        Task<GamesCanonicalScene> Read() => store.OpenSceneAsync(game.Root, "scenes/main.scene", token);
        var manifest = Path.Combine(game.Root, GamesCanonicalFormat.ProjectFileName);
        var original = await File.ReadAllBytesAsync(manifest, token);
        var before = await Read();
        using var theme = new CuiThemePreferenceContext(new Appearance(appearance));
        using var page = Page(profile, game, token, _ => Task.CompletedTask, theme);
        var window = new Window { Width = 1180, Height = 820, Content = page };
        try
        {
            await page.InitializeAsync(token);
            window.Show();
            window.UpdateLayout();
            foreach (var (width, height) in new[] { (1180, 820), (760, 600), (1280, 900) })
            {
                window.Width = width;
                window.Height = height;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var surface = Assert.Single(page.GetVisualDescendants().OfType<GamesSceneViewport>());
                Assert.True(surface.IsEffectivelyVisible);
                Assert.True(surface.Bounds.Width > width / 2 && surface.Bounds.Height > height / 2, surface.Bounds.ToString());
                Assert.NotNull(surface.Foreground);
                Assert.NotNull(surface.Background);
                Assert.NotEqual(surface.Background.ToString(), surface.Foreground.ToString());
            }
            await Click(page, "float-mode", token);
            await Click(page, "float-" + tool, token);
            await Click(page, "float-place", token);
            var after = await Read();
            Assert.Equal(before.Entities.Length + count, after.Entities.Length);
            Assert.Equal(after.Entities.Length, after.Entities.Select(item => item.Id).Distinct().Count());
            await Click(page, "float-undo", token);
            Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await Read()));
            await Click(page, "float-redo", token);
            Assert.Equal(JsonSerializer.Serialize(after), JsonSerializer.Serialize(await Read()));
            Assert.Equal(original, await File.ReadAllBytesAsync(manifest, token));
            Assert.Equal("public class Logic { }", await File.ReadAllTextAsync(game.Path, token));
            Assert.True(page.PrepareToClose());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Revocation_during_placement_and_external_edits_before_undo_keep_the_saved_scene_intact()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "", token);
        var store = new GamesCanonicalProjectStore();
        var file = Path.Combine(game.Root, "scenes/main.scene");
        var before = await File.ReadAllBytesAsync(file, token);
        var admissions = 0;
        var denyPublish = false;
        Task Authorise(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (denyPublish && ++admissions >= 2) throw new UnauthorizedAccessException("The profile changed.");
            return Task.CompletedTask;
        }
        using var page = Page(profile, game, token, Authorise);
        var window = new Window { Width = 1180, Height = 820, Content = page };
        try
        {
            await page.InitializeAsync(token);
            window.Show();
            window.UpdateLayout();
            await Click(page, "float-mode", token);
            await Click(page, "float-modelling", token);
            denyPublish = true;
            await Click(page, "float-place", token);
            Assert.True(admissions >= 2);
            Assert.Equal(before, await File.ReadAllBytesAsync(file, token));
            Assert.False(Find<Button>(page, "float-undo").IsEffectivelyEnabled);
            denyPublish = false;
            await Click(page, "float-place", token);
            Assert.NotEqual(before, await File.ReadAllBytesAsync(file, token));
            var external = await store.AddEntityAsync(game.Root, "scenes/main.scene", "Unrelated edit", null, token);
            var changed = await File.ReadAllBytesAsync(file, token);
            await Click(page, "float-undo", token);
            Assert.Equal(changed, await File.ReadAllBytesAsync(file, token));
            Assert.Contains((await store.OpenSceneAsync(game.Root, "scenes/main.scene", token)).Entities, row => row.Id == external.Id);
            Assert.False(Find<Button>(page, "float-redo").IsEffectivelyEnabled);
        }
        finally { window.Close(); }
    }
}
