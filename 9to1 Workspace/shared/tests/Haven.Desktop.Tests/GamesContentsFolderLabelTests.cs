using HavenOS.Files.Browsing;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Owner P0 (12:23): Contents folder paths were flat slash-separated
/// strings. Nested folders must read as a hierarchy: own name, indented by
/// depth, parents before children, full path kept for tooltips/details.</summary>
public sealed class GamesContentsFolderLabelTests
{
    private static ScopedFileBrowser Create() => new(new FileBrowserScope("games", "Games", "games",
        "games-accent", "Test project", Path.Combine(Path.GetTempPath(), "scoped-browser-test"),
        FileBrowserPresentation.Full));

    [Fact]
    public void Folders_are_depth_first_with_parents_before_children()
    {
        var browser = Create();
        browser.SetItems([], ["audio", "art/sprites/player", "a-b", "art", "a/b", "art/sprites", "scenes"]);
        Assert.Equal(
            new[] { "", "a/b", "a-b", "art", "art/sprites", "art/sprites/player", "audio", "scenes" },
            browser.Folders().Select(folder => folder.Path));
    }

    [Fact]
    public void Browser_reports_each_folder_label_and_its_own_depth()
    {
        var browser = Create();
        browser.SetItems([], ["art", "art/sprites", "art/sprites/player"]);
        Assert.True(browser.Folders()[0].IsRoot);
        Assert.Equal(new[] { "art", "sprites", "player" }, browser.Folders().Skip(1).Select(folder => folder.Label));
        Assert.Equal(new[] { 1, 2, 3 }, browser.Folders().Skip(1).Select(folder => folder.Depth));
        Assert.Equal(2, browser.Folders()[2].Depth);
        Assert.Equal("player", browser.Folders()[3].Label);
    }
}
