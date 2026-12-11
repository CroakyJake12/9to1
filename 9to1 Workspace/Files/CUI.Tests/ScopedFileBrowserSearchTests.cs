using Xunit;
using HavenOS.Files.Browsing;

namespace HavenOS.Files.CUI.Tests;

public class ScopedFileBrowserSearchTests
{
    private static FileBrowserScope MakeScope() =>
        new("test-app", "Test App", "icon", "accent", "Test Scope",
            Path.GetTempPath(), FileBrowserPresentation.Full);

    [Fact]
    public void SearchFiltersItemsByCaseInsensitiveSubstring()
    {
        var browser = new ScopedFileBrowser(MakeScope());
        browser.SetItems(
        [
            new("alpha.txt", "alpha.txt", "text", "Text", "text"),
            new("beta.txt", "beta.txt", "text", "Text", "text"),
            new("gamma.md", "gamma.md", "markdown", "Markdown", "markdown"),
            new("ALPHA.TXT", "ALPHA.TXT", "text", "Text", "text")
        ]);

        browser.SetQuery("alpha");
        var visible = browser.VisibleItems();
        Assert.Equal(2, visible.Count);
        Assert.Contains(visible, i => i.Name == "alpha.txt");
        Assert.Contains(visible, i => i.Name == "ALPHA.TXT");
    }

    [Fact]
    public void SearchReturnsEmptyWhenNoMatch()
    {
        var browser = new ScopedFileBrowser(MakeScope());
        browser.SetItems(
        [
            new("readme.md", "readme.md", "markdown", "Markdown", "markdown")
        ]);

        browser.SetQuery("zzz");
        var visible = browser.VisibleItems();
        Assert.Empty(visible);
        Assert.Contains("No content matches", browser.EmptyMessage());
    }

    [Fact]
    public void SearchWithEmptyQueryShowsAll()
    {
        var browser = new ScopedFileBrowser(MakeScope());
        browser.SetItems(
        [
            new("a.txt", "a.txt", "text", "Text", "text"),
            new("b.txt", "b.txt", "text", "Text", "text")
        ]);

        browser.SetQuery("");
        Assert.Equal(2, browser.VisibleItems().Count);
    }

    [Fact]
    public void SearchMatchesFolders()
    {
        var browser = new ScopedFileBrowser(MakeScope());
        browser.SetItems([], ["src/main", "src/test"]);

        browser.SetQuery("src");
        var visible = browser.VisibleItems();
        Assert.Equal(2, visible.Count);
        Assert.All(visible, i => Assert.True(i.IsFolder));
    }

    [Fact]
    public void SearchMultiTermRequiresAllTerms()
    {
        var browser = new ScopedFileBrowser(MakeScope());
        browser.SetItems(
        [
            new("hello-world.txt", "hello-world.txt", "text", "Text", "text"),
            new("hello.txt", "hello.txt", "text", "Text", "text"),
            new("world.txt", "world.txt", "text", "Text", "text")
        ]);

        browser.SetQuery("hello world");
        var visible = browser.VisibleItems();
        Assert.Single(visible);
        Assert.Equal("hello-world.txt", visible[0].Name);
    }
}
