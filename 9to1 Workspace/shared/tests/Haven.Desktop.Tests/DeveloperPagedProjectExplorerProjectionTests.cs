using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using Projection = Haven.Desktop.Services.DeveloperPagedProjectExplorerProjection;

namespace Haven.Desktop.Tests;

public sealed class DeveloperPagedProjectExplorerProjectionTests
{
    [Fact]
    public void Projection_exposes_only_current_safe_rows_and_no_native_cursor()
    {
        var projection = new Projection();
        var scope = new Projection.Scope(Project(), "src/ui");
        var input = new List<DeveloperProjectDirectoryMetadataEntry>
        {
            new("Main.cui", DeveloperProjectDirectoryMetadataKind.File),
            new("Parts", DeveloperProjectDirectoryMetadataKind.Directory),
            new("unsafe-link", DeveloperProjectDirectoryMetadataKind.Unavailable)
        };
        Assert.True(projection.TryPublish(projection.Restart(scope), new(input, 2, new Cursor())));
        input.Clear(); // The presentation never aliases the source's mutable list.
        var page = Assert.IsType<Projection.Page>(projection.Current);
        Assert.Equal(scope, page.Target);
        Assert.Equal(2, page.OmittedUnsafeNames);
        Assert.Equal(Projection.Continuation.Available, page.Next);
        Assert.Equal("src/ui/Main.cui", projection.FindCurrentSelection(scope, page.Rows[0].SelectionKey)?.RelativePath);
        Assert.Equal("src/ui/Parts", projection.FindCurrentSelection(scope, page.Rows[1].SelectionKey)?.RelativePath);
        Assert.False(page.Rows[2].CanSelect);
        Assert.Null(projection.FindCurrentSelection(scope, page.Rows[2].SelectionKey));
        Assert.Null(projection.FindCurrentSelection(scope, page.Rows[0].SelectionKey[..33] + "00"));
    }

    [Fact]
    public void Next_is_single_use_and_old_keys_cannot_select_same_filename_on_a_different_page()
    {
        var projection = new Projection();
        var scope = new Projection.Scope(Project(), "");
        Assert.True(projection.TryPublish(projection.Restart(scope), FilePage("Same.cui", next: true)));
        var former = projection.Current!;
        var next = Assert.IsType<Projection.Request>(projection.TryTakeNext(scope, former.Id));
        Assert.Equal(former.Id, next.AfterPageId);
        Assert.Equal(Projection.Continuation.Consumed, projection.Current!.Next);
        Assert.Null(projection.TryTakeNext(scope, former.Id));
        Assert.Null(projection.FindCurrentSelection(scope, former.Rows[0].SelectionKey));
        Assert.True(projection.TryPublish(next, FilePage("Same.cui")));
        Assert.False(projection.TryPublish(next, FilePage("forged.cui")));
        var current = projection.Current!;
        Assert.Equal(Projection.Continuation.End, current.Next);
        Assert.Null(projection.TryTakeNext(scope, current.Id));
        Assert.Null(projection.FindCurrentSelection(scope, former.Rows[0].SelectionKey));
        Assert.Equal("Same.cui", projection.FindCurrentSelection(scope, current.Rows[0].SelectionKey)?.RelativePath);
    }

    [Fact]
    public void Folder_or_project_switch_retires_visible_keys_and_late_page_results()
    {
        var projection = new Projection();
        var scope = new Projection.Scope(Project(), "one");
        Assert.True(projection.TryPublish(projection.Restart(scope), FilePage("Main.cui", next: true)));
        var old = projection.Current!;
        var wrongRevision = scope with { Project = scope.Project with { ProjectRevision = scope.Project.ProjectRevision + 1 } };
        var otherFolder = scope with { Folder = "two" };
        Assert.Null(projection.FindCurrentSelection(wrongRevision, old.Rows[0].SelectionKey));
        Assert.Null(projection.FindCurrentSelection(otherFolder, old.Rows[0].SelectionKey));
        Assert.Null(projection.TryTakeNext(otherFolder, old.Id));
        var obsolete = Assert.IsType<Projection.Request>(projection.TryTakeNext(scope, old.Id));

        var folderRequest = projection.Restart(otherFolder);
        var otherProject = otherFolder with { Project = Project() };
        var realRequest = projection.Restart(otherProject);
        Assert.False(projection.TryPublish(obsolete, FilePage("late.cui")));
        Assert.False(projection.TryPublish(folderRequest, FilePage("late.cui")));
        Assert.False(projection.TryPublish(realRequest with { }, FilePage("copied-ticket.cui")));
        Assert.True(projection.TryPublish(realRequest, FilePage("Main.cui")));
        Assert.Null(projection.FindCurrentSelection(otherProject, old.Rows[0].SelectionKey));
        Assert.Equal("two/Main.cui", projection.FindCurrentSelection(otherProject, projection.Current!.Rows[0].SelectionKey)?.RelativePath);
        projection.Invalidate();
        Assert.Null(projection.Current);
        Assert.False(projection.TryPublish(realRequest, FilePage("late.cui")));
    }

    [Theory]
    [InlineData("../outside.cui")]
    [InlineData("folder/file.cui")]
    [InlineData("folder\\file.cui")]
    [InlineData("a:b")]
    public void Invalid_names_are_never_projected_as_paths(string name)
    {
        var projection = new Projection();
        var request = projection.Restart(new(Project(), ""));
        Assert.False(projection.TryPublish(request, FilePage(name)));
        Assert.False(projection.TryPublish(request, FilePage("recalled.cui")));
        Assert.Null(projection.Current);
    }

    private static DeveloperProjectReference Project() => new(Guid.NewGuid(), 3, Guid.NewGuid(), 9, Guid.NewGuid(), "repo");

    private static DeveloperProjectDirectoryMetadataPage FilePage(string name, bool next = false) =>
        new([new(name, DeveloperProjectDirectoryMetadataKind.File)], 0, next ? new Cursor() : null);

    private sealed class Cursor : IDeveloperProjectDirectoryMetadataCursor { }
}
