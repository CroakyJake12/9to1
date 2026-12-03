using HavenOS.Files.Browsing;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class ScopedFileBrowserTests
{
    private static ScopedFileBrowser Create(FileBrowserPresentation presentation = FileBrowserPresentation.Full)
        => new(new FileBrowserScope("games", "Games", "games", "games-accent", "Test project",
            Path.Combine(Path.GetTempPath(), "scoped-browser-test"), presentation));

    private static FileBrowserItem File(string path, string kind = "script", long bytes = 10,
        bool generated = false, bool edit = true, bool mainLevel = false)
        => new(path, Path.GetFileName(path), kind, kind == "scene" ? "Scene" : "Script",
            kind == "scene" ? "scene" : "script", bytes, null, IsGenerated: generated,
            CanEdit: edit, IsMainLevel: mainLevel);

    [Fact]
    public void Normalize_refuses_escape_and_absolute_paths()
    {
        var browser = Create();
        Assert.Equal("scripts/main.gd", browser.Scope.Normalize("scripts\\main.gd"));
        Assert.Equal("scripts/main.gd", browser.Scope.Normalize("./scripts//main.gd"));
        Assert.Throws<InvalidDataException>(() => browser.Scope.Normalize("../outside.gd"));
        Assert.Throws<InvalidDataException>(() => browser.Scope.Normalize("/etc/passwd"));
        Assert.Throws<InvalidDataException>(() => browser.Scope.Normalize("scripts/../../outside.gd"));
    }

    [Fact]
    public void SetItems_refuses_duplicate_and_outside_identities()
    {
        var browser = Create();
        Assert.Throws<InvalidDataException>(() => browser.SetItems([File("a.gd"), File("./a.gd")]));
        Assert.Throws<InvalidDataException>(() => browser.SetItems([File("../a.gd")]));
    }

    [Fact]
    public void Folders_search_sort_and_generated_filter_share_one_state()
    {
        var browser = Create();
        browser.SetItems(
        [
            File("scripts/player_move.gd", bytes: 30),
            File("scripts/player_shoot.gd", bytes: 10),
            File("art/player.png", "image", bytes: 50),
            File("scenes/world.tscn", "scene", bytes: 20),
            File("scenes/world.tscn.uid", "generated", generated: true)
        ], ["scripts", "art", "scenes", "empty"]);
        browser.SetQuery("player");
        Assert.Equal(["art/player.png", "scripts/player_move.gd", "scripts/player_shoot.gd"],
            browser.VisibleFiles().Select(item => item.RelativePath));
        browser.SetQuery("move");
        Assert.Equal(["scripts/player_move.gd"], browser.VisibleFiles().Select(item => item.RelativePath));
        browser.SetQuery("");
        browser.SetSort(FileBrowserSortKey.Size);
        Assert.Equal(["scripts/player_shoot.gd", "scenes/world.tscn", "scripts/player_move.gd", "art/player.png"],
            browser.VisibleFiles().Select(item => item.RelativePath));
        browser.SetShowGenerated(true);
        Assert.Contains(browser.VisibleFiles(), item => item.IsGenerated);
        browser.SetSort(FileBrowserSortKey.Name);
        Assert.Equal("art/player.png", browser.VisibleFiles()[0].RelativePath);
        Assert.Equal(4, browser.Folders().Count - 1);
    }

    [Fact]
    public void Navigation_is_scoped_with_history_and_breadcrumbs()
    {
        var browser = Create();
        browser.SetItems([File("a/one.gd"), File("a/b/two.gd")], ["a", "a/b"]);
        browser.Navigate("a/b");
        Assert.Equal(["a/b/two.gd"], browser.VisibleFiles().Select(item => item.RelativePath));
        Assert.Equal(["Test project", "a", "b"], browser.Breadcrumbs().Select(row => row.Label));
        Assert.True(browser.GoUp());
        Assert.Equal("a", browser.Folder);
        Assert.True(browser.GoBack());
        Assert.Equal("a/b", browser.Folder);
        Assert.True(browser.GoForward());
        Assert.Equal("a", browser.Folder);
        Assert.Throws<InvalidDataException>(() => browser.Navigate("not-a-project-folder"));
    }

    [Fact]
    public void Empty_folder_is_visible_and_selection_survives_refresh()
    {
        var browser = Create();
        browser.SetItems([File("scenes/world.tscn", "scene")], ["scenes", "empty"]);
        browser.Select("scenes/world.tscn");
        browser.SetItems([File("scenes/world.tscn", "scene", bytes: 99)], ["scenes", "empty"]);
        Assert.Equal("scenes/world.tscn", browser.SelectedPath);
        browser.Navigate("empty");
        Assert.Empty(browser.VisibleItems());
        Assert.Contains("empty", browser.EmptyMessage(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Generated_selection_is_cleared_when_generated_files_are_hidden()
    {
        var browser = Create();
        browser.SetItems([File("scenes/world.tscn.uid", "generated", generated: true)]);
        browser.SetShowGenerated(true);
        browser.Select("scenes/world.tscn.uid");
        browser.SetShowGenerated(false);
        Assert.Null(browser.SelectedPath);
    }

    [Fact]
    public void Commands_are_contextual_and_destructive_actions_are_last()
    {
        var browser = Create();
        browser.SetItems([File("scenes/world.tscn", "scene"), File("scenes/world.tscn.uid", "generated", generated: true)], ["scenes"]);
        var scene = browser.CommandsFor("scenes/world.tscn");
        Assert.Contains(scene, command => command.Id == FileBrowserCommandIds.SetMainLevel);
        var generated = browser.CommandsFor("scenes/world.tscn.uid");
        Assert.DoesNotContain(generated, command => command.Id == FileBrowserCommandIds.Delete);
        Assert.Equal(FileBrowserCommandIds.Delete, scene[^1].Id);
        Assert.True(scene[^1].Destructive);
        Assert.Equal(FileBrowserCommandIds.NewFolder, browser.CommandsFor(null)[0].Id);
        Assert.Equal(FileBrowserCommandIds.Open,
            browser.CommandsFor("scenes")[0].Id);
        Assert.Empty(browser.CommandsFor("not-in-the-project"));
    }

    [Fact]
    public void Compact_wrapper_defaults_to_grid_while_full_defaults_to_list()
    {
        Assert.Equal(FileBrowserViewMode.Grid, Create(FileBrowserPresentation.Compact).ViewMode);
        Assert.Equal(FileBrowserViewMode.List, Create(FileBrowserPresentation.Full).ViewMode);
    }
}
