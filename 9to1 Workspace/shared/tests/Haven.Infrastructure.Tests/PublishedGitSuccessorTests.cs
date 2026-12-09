using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;
using Haven.Infrastructure;
using Xunit;

namespace Haven.Infrastructure.Tests;

public sealed class PublishedGitSuccessorTests
{
    [Fact]
    public void First_ordinary_git_metadata_keeps_exact_published_root_and_workspace()
    {
        var id = Guid.NewGuid();
        var root = Guid.NewGuid();
        var project = Guid.NewGuid();
        var setup = Guid.NewGuid();
        var path = Path.GetFullPath("private-published-fixture");
        var marker = new DeveloperRootPublication(setup, id, project, root, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            path, new string('1', 64), new string('2', 64), new string('3', 64), new string('4', 64), new string('5', 64));
        var initial = new
        {
            workspaceId = id, revision = 1, modifiedAt = DateTimeOffset.Parse("2026-12-09T01:00:00+00:00"),
            projects = new[] { new { projectId = project, revision = 1, rootIds = new[] { root }, name = "Fixture" } },
            roots = new[] { new { rootId = root, environmentId = "local", location = path } },
            sourceControlBindings = Array.Empty<object>(), tasks = Array.Empty<object>()
        };
        var original = JsonSerializer.SerializeToElement(new { schemaVersion = 1, setupId = setup, workspace = initial });
        var next = JsonSerializer.SerializeToNode(new { schemaVersion = 1, workspace = initial })!.AsObject();
        var ws = next["workspace"]!;
        ws["revision"] = 2;
        ws["modifiedAt"] = "2026-12-09T01:01:00+00:00";
        ws["projects"]![0]!["revision"] = 2;
        ws["sourceControlBindings"] = JsonSerializer.SerializeToNode(new[]
        {
            new { bindingId = "native-git-root:" + root.ToString("N"), rootId = root, providerId = "git",
                canonicalRepositoryId = "native-git:" + new string('a', 64) }
        });
        void Verify(JsonNode document) => WorkspaceToolService.DemandFirstPublishedGitSuccessor(original,
            JsonSerializer.SerializeToElement(document), marker);
        Verify(next);

        var wrongRoot = next.DeepClone();
        wrongRoot["workspace"]!["roots"]![0]!["location"] = Path.GetFullPath("other-fixture");
        Assert.Throws<UnauthorizedAccessException>(() => Verify(wrongRoot));
        var stale = next.DeepClone();
        stale["workspace"]!["revision"] = 1;
        Assert.Throws<UnauthorizedAccessException>(() => Verify(stale));
        var otherEffect = next.DeepClone();
        otherEffect["workspace"]!["projects"]![0]!["name"] = "Modified outside Git enrollment";
        Assert.Throws<UnauthorizedAccessException>(() => Verify(otherEffect));
        var repo = next.DeepClone();
        repo["workspace"]!["sourceControlBindings"]![0]!["rootId"] = Guid.NewGuid().ToString();
        Assert.Throws<UnauthorizedAccessException>(() => Verify(repo));
    }
}
