using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class GamesBuildScriptHandoffTests
{
    [Fact]
    public void Opens_ui_layout_using_the_same_canonical_shared_editor_document()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "sample-game-ui"));
        var saved = Project(root);
        const string path = "UI/Hud.cui";
        var expected = BuildBrowseAppContentAddress.ForManualDocument(
            Assert.Single(DeveloperSavedProjectChoices.Build([saved], TestContext.Current.CancellationToken).Value!).Reference, path);
        Assert.Equal(expected, GamesBuildScriptHandoff.Resolve([saved], root, path, TestContext.Current.CancellationToken));
        Assert.True(GamesBuildScriptHandoff.Inspect([], root, path, TestContext.Current.CancellationToken).CanRegister);
        Assert.False(GamesBuildScriptHandoff.Inspect([], root, ".godot/generated.cui", TestContext.Current.CancellationToken).CanRegister);
        Assert.False(GamesBuildScriptHandoff.Inspect([], root, "../Hud.cui", TestContext.Current.CancellationToken).CanRegister);
    }

    [Fact]
    public void Opens_exact_saved_build_project_and_csharp_document()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "sample-game"));
        var saved = Project(root);
        var other = Project(root + "-copy");
        var address = GamesBuildScriptHandoff.Resolve([saved, other], root, "Scripts/Main.cs", TestContext.Current.CancellationToken);
        var parsed = BuildBrowseAppContentAddress.Parse(Assert.IsType<Haven.Core.AppContentAddress>(address));
        Assert.True(parsed.IsManualProject);
        Assert.Equal(saved.WorkspaceId, parsed.ProjectReference!.WorkspaceId);
        Assert.Equal(saved.Projects.Single().ProjectId, parsed.ProjectReference.ProjectId);
        Assert.Equal("Scripts/Main.cs", parsed.DocumentPath);
    }

    [Fact]
    public void Refuses_other_roots_ambiguous_choices_and_unsafe_paths()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "sample-game"));
        var saved = Project(root);
        Assert.Null(GamesBuildScriptHandoff.Resolve([saved], root + "-other", "Main.cs", TestContext.Current.CancellationToken));
        Assert.Null(GamesBuildScriptHandoff.Resolve([saved, Project(root)], root, "Main.cs", TestContext.Current.CancellationToken));
        Assert.Null(GamesBuildScriptHandoff.Resolve([Project(root, "remote")], root, "Main.cs", TestContext.Current.CancellationToken));
        Assert.Null(GamesBuildScriptHandoff.Resolve([saved], root, "../Main.cs", TestContext.Current.CancellationToken));
        Assert.Null(GamesBuildScriptHandoff.Resolve([saved], root, "shader.gdshader", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Only_an_exact_unregistered_authored_csharp_selection_can_request_registration()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "new-authored-game"));
        Assert.True(GamesBuildScriptHandoff.Inspect([Project(root + "-copy")], root, "Scripts/Main.cs", TestContext.Current.CancellationToken).CanRegister);
        Assert.False(GamesBuildScriptHandoff.Inspect([Project(root), Project(root)], root, "Main.cs", TestContext.Current.CancellationToken).CanRegister);
        Assert.False(GamesBuildScriptHandoff.Inspect([Project(root, "remote")], root, "Main.cs", TestContext.Current.CancellationToken).CanRegister);
        Assert.False(GamesBuildScriptHandoff.Inspect([], root, "../Main.cs", TestContext.Current.CancellationToken).CanRegister);
        Assert.False(GamesBuildScriptHandoff.Inspect([], root, ".godot/mono/Generated.cs", TestContext.Current.CancellationToken).CanRegister);
        Assert.False(GamesBuildScriptHandoff.Inspect([], root, "/tmp/Main.cs", TestContext.Current.CancellationToken).CanRegister);
        Assert.False(GamesBuildScriptHandoff.Inspect([], root, "shader.gdshader", TestContext.Current.CancellationToken).CanRegister);
        Assert.False(GamesBuildScriptHandoff.Inspect([Project(root)], root, "Main.cs", TestContext.Current.CancellationToken).CanRegister);
    }

    private static DeveloperWorkspace Project(string path, string environment = "local")
    {
        var root = new DeveloperWorkspaceRoot(Guid.NewGuid(), path, environment);
        return DeveloperWorkspace.Create([root]) with
        {
            Projects = [new DeveloperProject(Guid.NewGuid(), "generic", "Fixture Game",
                [root.RootId], "C#", null, "dotnet", [], [], [], [], null)]
        };
    }
}
