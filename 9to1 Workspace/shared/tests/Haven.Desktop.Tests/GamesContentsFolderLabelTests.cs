using Haven.Desktop.Views.Pages.Games;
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
    public void Display_label_is_indented_own_name_not_flat_path()
    {
        var browser = Create();
        browser.SetItems([], ["art", "art/sprites", "art/sprites/player"]);
        var labels = browser.Folders().Select(GamesWorkspacePage.ContentsFolderDisplayLabel).ToArray();
        Assert.Equal("Project root", labels[0]);
        Assert.Equal("art", labels[1]);
        Assert.Equal("  sprites", labels[2]);
        Assert.Equal("    player", labels[3]);
        Assert.Equal(2, browser.Folders()[2].Depth);
        Assert.Equal("player", browser.Folders()[3].Label);
    }
}
