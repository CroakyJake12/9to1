using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class GamesBuildScriptHandoffTests
{
    [Fact]
    public void Opens_exact_saved_build_project_and_csharp_document()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "sample-game"));
        var saved = Project(root);
        var other = Project(root + "-copy");
        var address = GamesBuildScriptHandoff.Resolve([saved, other], root, "Scripts/Main.cs", default);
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
        Assert.Null(GamesBuildScriptHandoff.Resolve([saved], root + "-other", "Main.cs", default));
        Assert.Null(GamesBuildScriptHandoff.Resolve([saved, Project(root)], root, "Main.cs", default));
        Assert.Null(GamesBuildScriptHandoff.Resolve([Project(root, "remote")], root, "Main.cs", default));
        Assert.Null(GamesBuildScriptHandoff.Resolve([saved], root, "../Main.cs", default));
        Assert.Null(GamesBuildScriptHandoff.Resolve([saved], root, "shader.gdshader", default));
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
