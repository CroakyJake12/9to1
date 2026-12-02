using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

// The two native-tested Search regressions are isolated from invocation-policy
// fixtures here. This fixture uses real Git and the production search method.
public sealed class DeveloperSearchFilesTests
{
    [Fact]
    public async Task Search_reports_a_git_failure_instead_of_empty_matches()
    {
        var root = Directory.CreateTempSubdirectory("9to1-search-no-repo-");
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => DeveloperAutonomousWorkspaceTools.SearchFilesAsync(root.FullName, "baseline"));
            Assert.Contains("Search failed", error.Message);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Search_distinguishes_real_matches_from_no_matches_and_respects_literal_scope()
    {
        var root = Directory.CreateTempSubdirectory("9to1-search-literal-scope-");
        try
        {
            var repo = root.FullName;
            Directory.CreateDirectory(Path.Combine(repo, "src"));
            File.WriteAllText(Path.Combine(repo, "src", "TestNamedImplementation.cs"), "// baseline\n");
            await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
            Directory.CreateDirectory(Path.Combine(repo, "literal[1]"));
            Directory.CreateDirectory(Path.Combine(repo, "literal1"));
            File.WriteAllText(Path.Combine(repo, "literal[1]", "inside.cs"), "// scoped needle\n");
            File.WriteAllText(Path.Combine(repo, "literal1", "outside.cs"), "// scoped needle\n");
            await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);

            Assert.Equal("No matches found.", await DeveloperAutonomousWorkspaceTools.SearchFilesAsync(repo, "nonexistent-needle"));
            Assert.Contains("src/TestNamedImplementation.cs:1:", await DeveloperAutonomousWorkspaceTools.SearchFilesAsync(repo, "baseline", "src"));
            var result = await DeveloperAutonomousWorkspaceTools.SearchFilesAsync(repo, "scoped needle", "literal[1]");
            Assert.Contains("literal[1]/inside.cs:1:", result);
            Assert.DoesNotContain("outside.cs", result);
            Assert.Equal("No matches found.", await DeveloperAutonomousWorkspaceTools.SearchFilesAsync(repo, "scoped needle", "literal*"));
        }
        finally { root.Delete(true); }
    }
}
