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

public sealed class GamesLevelDocumentTests
{
    [Fact]
    public void Document_identity_round_trips_without_disclosing_its_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "private-root", "My project");
        const string path = "scenes/main.scene";
        var address = GamesLevelDocumentRoute.For(root, path);
        var route = GamesLevelDocumentRoute.Parse(address);
        Assert.True(GamesLevelDocumentRoute.IsLevelAddress(address));
        Assert.Equal("Scene · main", route.Title);
        Assert.Equal(path, route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(root), route.ProjectIdentity);
        Assert.Equal(address, GamesLevelDocumentRoute.For(root + Path.DirectorySeparatorChar, path));
        Assert.NotEqual(address, GamesLevelDocumentRoute.For(root + " 2", path));
        Assert.DoesNotContain("private-root", address.Value);
        Assert.False(GamesLevelDocumentRoute.IsLevelAddress(AppContentAddress.Parse("9to1://games")));
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.Parse(AppContentAddress.Parse("9to1://games/level/invalid/a")));
        Assert.Throws<UnauthorizedAccessException>(() => GamesLevelDocumentRoute.Parse(AppContentAddress.Parse("9to1://files")));
    }

    [Theory]
    [InlineData("scenes/../outside.scene")]
    [InlineData("scenes/nested//deeper.scene")]
    [InlineData("scenes/.hidden/file.scene")]
    [InlineData("scenes/bin/cache.scene")]
    [InlineData("scenes/bad:stream.scene")]
    [InlineData("scenes/other.txt")]
    [InlineData("unregistered.scene")]
    [InlineData("/absolute.scene")]
    [InlineData("C:\\Other\\item.scene")]
    public void Invalid_documents_are_refused_on_creation_and_external_navigation(string path)
    {
        var root = Path.GetTempPath();
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.For(root, path));
        var address = GamesLevelDocumentRoute.For(root, "scenes/main.scene").Value;
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(path)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var malformed = AppContentAddress.Parse(address[..(address.LastIndexOf('/') + 1)] + encoded);
        Assert.Throws<FormatException>(() => GamesLevelDocumentRoute.Parse(malformed));
    }

    [AvaloniaFact]
    public async Task A_known_document_address_does_not_grant_access_in_another_profile()
    {
        var token = TestContext.Current.CancellationToken;
        using var owner = new Profile();
        using var other = new Profile();
        var game = await CreateSavedGame(owner, "public class Logic { }", token);
        var route = GamesLevelDocumentRoute.Parse(GamesLevelDocumentRoute.For(game.Root, "scenes/main.scene"));
        using var page = new GamesWorkspacePage(other, "test", _ => Task.CompletedTask, token,
            levelDocument: route, engineCatalog: new DefaultGameEngineCatalog());
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => page.InitializeAsync(token));
        Assert.Contains("current profile", error.Message);
        Assert.False(page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task A_level_document_reopens_the_registered_scene_without_running_the_engine()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "", token);
        var store = new GamesCanonicalProjectStore();
        var scene = await store.AddSceneAsync(game.Root, "Second scene", "2d", token);
        var address = GamesLevelDocumentRoute.For(game.Root, scene.Path);
        var original = await File.ReadAllBytesAsync(Path.Combine(game.Root, scene.Path), token);
        using var page = new GamesWorkspacePage(profile, "test", _ => Task.CompletedTask, token,
            levelDocument: GamesLevelDocumentRoute.Parse(address), engineCatalog: new DefaultGameEngineCatalog());
        await page.InitializeAsync(token);
        var selection = typeof(GamesWorkspacePage).GetField("_canonicalSelectedSceneId",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.Equal(scene.Id, selection!.GetValue(page));
        Assert.True(page.PrepareToClose());
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(game.Root, scene.Path), token));
    }
}
