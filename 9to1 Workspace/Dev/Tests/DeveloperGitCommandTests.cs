using Haven.Application;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed class DeveloperGitCommandTests
{
    [Theory]
    [InlineData(DeveloperProjectGitInspectionKind.Status)]
    [InlineData(DeveloperProjectGitInspectionKind.Diff)]
    [InlineData(DeveloperProjectGitInspectionKind.Branches)]
    [InlineData(DeveloperProjectGitInspectionKind.WorktreeIdentity)]
    public void Inspection_uses_literal_current_root_and_disables_optional_locks_and_fsmonitor(DeveloperProjectGitInspectionKind operation)
    {
        var project = Project(); var result = DeveloperGitCommand.Prepare(project, operation);
        Assert.True(result.Succeeded, result.Error?.Message);
        var command = result.Value!;
        Assert.Equal(project.Reference, command.Project); Assert.Contains("'--no-pager'", command.Command);
        Assert.Contains("'--no-optional-locks'", command.Command); Assert.Contains("'core.fsmonitor=false'", command.Command);
        Assert.Contains(OperatingSystem.IsWindows() ? "''" : "'\"'\"'", command.Command);
        var expectedArguments = operation switch
        {
            DeveloperProjectGitInspectionKind.Status => "'status' '--porcelain=v1' '--branch' '--untracked-files=all'",
            DeveloperProjectGitInspectionKind.Diff => "'diff' '--no-color' '--no-ext-diff' '--no-textconv' '--'",
            DeveloperProjectGitInspectionKind.Branches => "'branch' '--list' '--no-color'",
            DeveloperProjectGitInspectionKind.WorktreeIdentity => "'worktree' 'list' '--porcelain' '-z'",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        Assert.EndsWith(expectedArguments, command.Command, StringComparison.Ordinal);
        if (operation == DeveloperProjectGitInspectionKind.Diff)
        { Assert.Contains("'--no-ext-diff'", command.Command); Assert.Contains("'--no-textconv'", command.Command); }
        Assert.Equal(64, command.DefinitionSha256.Length); Assert.Equal(command.DefinitionSha256, DeveloperGitCommand.Prepare(project, operation).Value!.DefinitionSha256);
    }

    [Fact]
    public void Exact_definition_captures_repository_identity_operation_and_root_without_normalisation()
    {
        var project = Project(); var original = DeveloperGitCommand.Prepare(project, DeveloperProjectGitInspectionKind.Status).Value!;
        var changedRepository = project with { Repository = project.Repository! with { CanonicalRepositoryId = "another-repository" } };
        Assert.NotEqual(original.DefinitionSha256, DeveloperGitCommand.Prepare(changedRepository, DeveloperProjectGitInspectionKind.Status).Value!.DefinitionSha256);
        Assert.NotEqual(original.DefinitionSha256, DeveloperGitCommand.Prepare(project, DeveloperProjectGitInspectionKind.Branches).Value!.DefinitionSha256);
        Assert.NotEqual(original.DefinitionSha256, DeveloperGitCommand.Prepare(project with { Root = project.Root with { Location = project.Root.Location + "-other" } }, DeveloperProjectGitInspectionKind.Status).Value!.DefinitionSha256);
    }

    [Fact]
    public void Missing_foreign_or_stale_repository_binding_and_unknown_operation_are_explicit_refusals()
    {
        var project = Project();
        foreach (var candidate in new[] { project with { Repository = null }, project with { Repository = project.Repository! with { ProviderId = "other" } },
            project with { Reference = project.Reference with { RepositoryBindingId = "foreign" } } })
        { var result = DeveloperGitCommand.Prepare(candidate, DeveloperProjectGitInspectionKind.Status); Assert.False(result.Succeeded); Assert.Null(result.Value); }
        Assert.Throws<ArgumentOutOfRangeException>((Action)(() => { _ = DeveloperGitCommand.Prepare(project, (DeveloperProjectGitInspectionKind)99); }));
    }

    [Fact]
    public void Existing_Task_branch_validation_and_literal_quoting_are_preserved()
    {
        foreach (var branch in new[] { "-option", "bad space", "bad..ref", "bad\nref", "bad:ref", "bad\\ref" })
            Assert.Throws<ArgumentException>((Action)(() => { _ = DeveloperGitCommand.Prepare(Project(), DeveloperGitOperation.CreateBranch, branch); }));
        var created = DeveloperGitCommand.Prepare(Project(), DeveloperGitOperation.CreateBranch, "feature/it's-literal");
        Assert.True(created.Succeeded); Assert.Contains("'branch' '--'", created.Value!.Command);
        Assert.DoesNotContain("'--no-optional-locks'", created.Value.Command); // Existing mutation route, never manual inspection.
    }

    [Fact]
    public void Worktree_identity_requires_exact_root_attached_head_and_oid_from_one_complete_result()
    {
        var sha = new string('a', 40);
        var root = Project().Root.Location;
        ProcessResult Run(string text, int code = 0, bool timedOut = false) => new(code, text, "", TimeSpan.Zero, timedOut);
        string Row(string path, string head, string identity) => $"worktree {path}\0HEAD {head}\0{identity}\0\0";
        var valid = Row(root, sha, "branch refs/heads/private/test-fixture");
        var unrelated = Row(root + "-other", sha, "branch refs/heads/private/elsewhere");
        Assert.Equal(new DeveloperGitWorktreeIdentity("refs/heads/private/test-fixture", sha),
            DeveloperGitWorktreeIdentity.FromCompletedPorcelain(Run(unrelated + valid), root));
        foreach (var invalid in new[] { valid + valid, valid[..^1], unrelated,
            Row(root, "(initial)", "branch refs/heads/private/test-fixture"),
            Row(root, new string('0', 40), "branch refs/heads/private/test-fixture"),
            Row(root, sha, "detached"), Row(root, sha, "branch refs/heads/bad.branch.lock") })
            Assert.Null(DeveloperGitWorktreeIdentity.FromCompletedPorcelain(Run(invalid), root));
        Assert.Null(DeveloperGitWorktreeIdentity.FromCompletedPorcelain(Run(valid), Path.Combine(root, "subdir")));
        Assert.Null(DeveloperGitWorktreeIdentity.FromCompletedPorcelain(Run(valid, code: 1), root));
        Assert.Null(DeveloperGitWorktreeIdentity.FromCompletedPorcelain(Run(valid, timedOut: true), root));
    }

    [Fact]
    public void Native_enrollment_is_a_distinct_observation_for_only_the_unbound_local_root()
    {
        if (!OperatingSystem.IsLinux()) return;
        var project = Project();
        var unbound = project with { Workspace = project.Workspace with { SourceControlBindings = [] },
            Repository = null, Reference = project.Reference with { RepositoryBindingId = null } };
        var native = DeveloperGitCommand.Prepare(unbound, DeveloperProjectGitInspectionKind.EnrollWorktreeIdentity);
        Assert.True(native.Succeeded);
        Assert.Contains("'rev-parse' '--path-format=absolute' '--git-common-dir' &&", native.Value!.Command);
        Assert.EndsWith("'worktree' 'list' '--porcelain' '-z'", native.Value.Command, StringComparison.Ordinal);
        Assert.False(DeveloperGitCommand.Prepare(project, DeveloperProjectGitInspectionKind.EnrollWorktreeIdentity).Succeeded);
        Assert.False(DeveloperGitCommand.Prepare(unbound, DeveloperProjectGitInspectionKind.WorktreeIdentity).Succeeded);
        Assert.False(DeveloperGitCommand.Prepare(unbound with { Workspace = project.Workspace },
            DeveloperProjectGitInspectionKind.EnrollWorktreeIdentity).Succeeded);
        var sha = new string('a', 40);
        var store = Guid.NewGuid();
        var common = Path.GetFullPath("native-disposable-common");
        var stdout = $"{common}\nworktree {unbound.Root.Location}\0HEAD {sha}\0branch refs/heads/test/worktree\0\0";
        var output = new ProcessResult(0, stdout, "", TimeSpan.Zero, false);
        var observed = Assert.IsType<DeveloperGitWorktreeIdentity>(
            DeveloperGitWorktreeIdentity.FromCompletedNativeProbe(output, unbound.Root.Location, store));
        Assert.StartsWith("native-git:", observed.NativeRepositoryId!);
        Assert.NotEqual(observed.NativeRepositoryId,
            DeveloperGitWorktreeIdentity.FromCompletedNativeProbe(output, unbound.Root.Location, Guid.NewGuid())!.NativeRepositoryId);
        Assert.NotEqual(observed.NativeRepositoryId,
            DeveloperGitWorktreeIdentity.FromCompletedNativeProbe(output with { StandardOutput = stdout.Replace(common,
                common + ".different", StringComparison.Ordinal) }, unbound.Root.Location, store)!.NativeRepositoryId);
        Assert.Null(DeveloperGitWorktreeIdentity.FromCompletedNativeProbe(output, Path.Combine(unbound.Root.Location, "subdir"), store));
        Assert.Null(DeveloperGitWorktreeIdentity.FromCompletedNativeProbe(output with { StandardOutput = stdout[..^1] },
            unbound.Root.Location, store));
    }

    private static DeveloperResolvedProject Project()
    {
        var root = new DeveloperWorkspaceRoot(Guid.NewGuid(), Path.GetFullPath("project's literal ; $(not-executed) root"));
        var project = new DeveloperProject(Guid.NewGuid(), "code", "Git project", [root.RootId], "cui", null, "custom", [], [], [], [], null);
        var repository = new DeveloperSourceControlBinding("git-binding", root.RootId, "git", "canonical-existing-repository");
        var workspace = DeveloperWorkspace.Create([root]) with { Projects = [project], SourceControlBindings = [repository] };
        return new(new(workspace.WorkspaceId, 1, project.ProjectId, 1, root.RootId, repository.BindingId), workspace, project, root, repository);
    }
}
