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

public sealed class GamesCodeDocumentTests
{
    [Fact]
    public void Document_identity_round_trips_without_disclosing_its_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "private-root", "My project");
        const string path = "scripts/新 story.verse";
        var address = GamesCodeDocumentRoute.For(root, path);
        var route = GamesCodeDocumentRoute.Parse(address);
        Assert.True(GamesCodeDocumentRoute.IsCodeAddress(address));
        Assert.Equal("Code · 新 story.verse", route.Title);
        Assert.Equal(path, route.RelativePath);
        Assert.Equal(GamesLevelDocumentRoute.ProjectIdentityOf(root), route.ProjectIdentity);
        Assert.Equal(address, GamesCodeDocumentRoute.For(root + Path.DirectorySeparatorChar, path));
        Assert.NotEqual(address, GamesCodeDocumentRoute.For(root + " 2", path));
        Assert.DoesNotContain("private-root", address.Value);
        Assert.False(GamesCodeDocumentRoute.IsCodeAddress(AppContentAddress.Parse("9to1://games")));
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.Parse(AppContentAddress.Parse("9to1://games/code/invalid/a")));
        Assert.Throws<UnauthorizedAccessException>(() => GamesCodeDocumentRoute.Parse(AppContentAddress.Parse("9to1://files")));
    }

    [Theory]
    [InlineData("scripts/../outside.verse")]
    [InlineData("scripts/nested//deeper.verse")]
    [InlineData("scripts/.hidden/file.verse")]
    [InlineData("scripts/bin/cache.verse")]
    [InlineData("scripts/bad:stream.verse")]
    [InlineData("scripts/other.txt")]
    [InlineData("unregistered.verse")]
    [InlineData("/absolute.verse")]
    [InlineData("C:\\Other\\item.verse")]
    public void Invalid_documents_are_refused_on_creation_and_external_navigation(string path)
    {
        var root = Path.GetTempPath();
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.For(root, path));
        var address = GamesCodeDocumentRoute.For(root, "scripts/新 story.verse").Value;
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(path)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var malformed = AppContentAddress.Parse(address[..(address.LastIndexOf('/') + 1)] + encoded);
        Assert.Throws<FormatException>(() => GamesCodeDocumentRoute.Parse(malformed));
    }

    [AvaloniaFact]
    public async Task A_known_document_address_does_not_grant_access_in_another_profile()
    {
        var token = TestContext.Current.CancellationToken;
        using var owner = new Profile();
        using var other = new Profile();
        var game = await CreateSavedGame(owner, "public class Logic { }", token);
        var route = GamesCodeDocumentRoute.Parse(GamesCodeDocumentRoute.For(game.Root, "scripts/新 story.verse"));
        using var page = new GamesWorkspacePage(other, "test", _ => Task.CompletedTask, token,
            codeDocument: route, engineCatalog: new DefaultGameEngineCatalog());
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => page.InitializeAsync(token));
        Assert.Contains("current profile", error.Message);
        Assert.False(page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task A_segmented_code_address_reopens_the_same_unmodified_source()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "public class Logic { }", token);
        var relative = "scripts/" + string.Concat(Enumerable.Repeat("nested source/", 30)) + "Logic.verse";
        var path = Path.Combine(game.Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string source = "# Saved Verse source\n";
        await File.WriteAllTextAsync(path, source, token);
        var address = GamesCodeDocumentRoute.For(game.Root, relative);
        Assert.True(address.ResourceSegments.Count > 3);
        var route = GamesCodeDocumentRoute.Parse(address);
        Assert.Equal(relative, route.RelativePath);
        using var page = new GamesWorkspacePage(profile, "test", _ => Task.CompletedTask, token,
            codeDocument: route, engineCatalog: new DefaultGameEngineCatalog());
        var window = new Window { Content = page, Width = 1160, Height = 820 };
        try
        {
            await page.InitializeAsync(token);
            window.Show();
            Assert.Equal(source, Find<TextBox>(page, "source").Text);
            Assert.False(page.HasDirtySource);
            Assert.Equal(source, await File.ReadAllTextAsync(path, token));
        }
        finally { window.Close(); }
    }
}
