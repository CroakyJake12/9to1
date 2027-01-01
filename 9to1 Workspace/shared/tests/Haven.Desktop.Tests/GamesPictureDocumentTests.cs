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

public sealed class GamesPictureDocumentTests
{
    [Fact]
    public void Document_identity_round_trips_without_disclosing_its_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "private-root", "My project");
        const string path = "assets/brand mark.png";
        var address = GamesPictureDocumentRoute.For(root, path);
        var route = GamesPictureDocumentRoute.Parse(address);
        Assert.True(GamesPictureDocumentRoute.IsPictureAddress(address));
        Assert.Equal("Picture · brand mark.png", route.Title);
        Assert.Equal(path, route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(root), route.ProjectIdentity);
        Assert.Equal(address, GamesPictureDocumentRoute.For(root + Path.DirectorySeparatorChar, path));
        Assert.NotEqual(address, GamesPictureDocumentRoute.For(root + " 2", path));
        Assert.DoesNotContain("private-root", address.Value);
        Assert.False(GamesPictureDocumentRoute.IsPictureAddress(AppContentAddress.Parse("9to1://games")));
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.Parse(AppContentAddress.Parse("9to1://games/picture/invalid/a")));
        Assert.Throws<UnauthorizedAccessException>(() => GamesPictureDocumentRoute.Parse(AppContentAddress.Parse("9to1://files")));
    }

    [Theory]
    [InlineData("assets/../outside.png")]
    [InlineData("assets/nested//deeper.png")]
    [InlineData("assets/.hidden/file.png")]
    [InlineData("assets/bin/cache.png")]
    [InlineData("assets/bad:stream.png")]
    [InlineData("assets/other.txt")]
    [InlineData("unregistered.png")]
    [InlineData("/absolute.png")]
    [InlineData("C:\\Other\\item.png")]
    public void Invalid_documents_are_refused_on_creation_and_external_navigation(string path)
    {
        var root = Path.GetTempPath();
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.For(root, path));
        var address = GamesPictureDocumentRoute.For(root, "assets/brand mark.png").Value;
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(path)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var malformed = AppContentAddress.Parse(address[..(address.LastIndexOf('/') + 1)] + encoded);
        Assert.Throws<FormatException>(() => GamesPictureDocumentRoute.Parse(malformed));
    }

    [AvaloniaFact]
    public async Task A_known_document_address_does_not_grant_access_in_another_profile()
    {
        var token = TestContext.Current.CancellationToken;
        using var owner = new Profile();
        using var other = new Profile();
        var game = await CreateSavedGame(owner, "public class Logic { }", token);
        var route = GamesPictureDocumentRoute.Parse(GamesPictureDocumentRoute.For(game.Root, "assets/brand mark.png"));
        using var page = new GamesWorkspacePage(other, "test", _ => Task.CompletedTask, token,
            pictureDocument: route, engineCatalog: new DefaultGameEngineCatalog());
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => page.InitializeAsync(token));
        Assert.Contains("current profile", error.Message);
        Assert.False(page.HasDirtySource);
    }

    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=";

    [AvaloniaFact]
    public async Task A_picture_document_checks_the_registered_content_hash_before_decoding()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "", token);
        var file = Path.Combine(profile.DataDirectory, "one.png");
        await File.WriteAllBytesAsync(file, Convert.FromBase64String(OnePixelPng), token);
        var store = new GamesCanonicalProjectStore();
        var image = await store.ImportAssetAsync(game.Root, file, "One", "texture", token);
        var address = GamesPictureDocumentRoute.For(game.Root, image.Path);
        GamesWorkspacePage Page() => new(profile, "test", _ => Task.CompletedTask, token,
            pictureDocument: GamesPictureDocumentRoute.Parse(address), engineCatalog: new DefaultGameEngineCatalog());
        using (var page = Page())
        {
            var window = new Window { Content = page, Width = 1160, Height = 820 };
            try
            {
                await page.InitializeAsync(token);
                window.Show();
                Assert.Contains(page.GetVisualDescendants().OfType<Image>(),
                    item => item.IsEffectivelyVisible && item.Source is Avalonia.Media.Imaging.Bitmap);
                Assert.True(page.PrepareToClose());
            }
            finally { window.Close(); }
        }
        await File.WriteAllTextAsync(Path.Combine(game.Root, image.Path), "external change", token);
        using var changed = Page();
        var error = await Assert.ThrowsAsync<GamesCanonicalException>(() => changed.InitializeAsync(token));
        Assert.Contains("changed", error.Message);
        Assert.Equal("external change", await File.ReadAllTextAsync(Path.Combine(game.Root, image.Path), token));
    }
}
