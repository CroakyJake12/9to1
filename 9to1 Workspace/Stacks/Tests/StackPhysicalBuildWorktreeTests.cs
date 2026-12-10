using System.Text.Json.Nodes;
using Xunit;

namespace HavenOS.Apps.Stacks.Tests;

public sealed class StackPhysicalBuildWorktreeTests
{
    [Fact]
    public async Task Approved_link_writes_only_reviewed_metadata_and_retains_roots_and_virtual_branches()
    {
        if (!OperatingSystem.IsLinux()) return; // Native borrowed source fence support.
        var folder = Path.Combine(Path.GetTempPath(), "9to1-physical-link-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owner = new StackActor("stacks-physical-fixture",
                new HashSet<StackCapability> { StackCapability.ViewSource, StackCapability.Contribute, StackCapability.CreateDomain });
            var store = new JsonFileStackProjectStore(folder);
            var engine = new StackEngine(store);
            var main = await engine.CreateProjectAsync(new("Disposable repo association", StackStorageMode.Files, folder), owner);
            var branch = await engine.CreateBranchAsync(main.ProjectId, "Stack branch title is not a Git ref", owner);
            await engine.ApplyChangeAsync(branch.Id, new(StackMutationKind.Upsert, "test.txt", new([42])), owner);
            await engine.CreateCommitAsync(branch.Id, "An original virtual revision", owner);
            var manifestPath = Path.Combine(folder, JsonFileStackProjectStore.ManifestRelativePath);
            var rootsPath = Path.Combine(folder, JsonFileStackProjectStore.RootsRelativePath);
            var raw = await File.ReadAllBytesAsync(manifestPath);
            var roots = await File.ReadAllBytesAsync(rootsPath);
            var prior = JsonNode.Parse(raw)!.AsObject();
            Assert.False(prior.ContainsKey("physicalBuildWorktreeLinks"));
            var borrowed = await store.LoadBorrowedOriginalAsync();
            var branchSource = borrowed.Manifest.Domains.Single(value => value.Id == branch.Id);
            var head = borrowed.Manifest.Revisions.Single(value => value.Id == branchSource.HeadRevisionId);
            var link = new StackPhysicalBuildWorktreeLink(main.ProjectId, branch.Id, Guid.NewGuid(), Guid.NewGuid(),
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "git-binding", "exact-registered-repo",
                "refs/heads/feature/explicit-selection", new string('a', 40), head.Id, head.Sequence);
            var review = await store.CompareBorrowedPhysicalBuildLinkAsync(borrowed.Revision, link, default);
            await Assert.ThrowsAsync<StackFailureException>(() => store.CompareBorrowedPhysicalBuildLinkAsync(
                borrowed.Revision, link with { StackRevisionId = Guid.NewGuid() }, default));
            await Assert.ThrowsAsync<StackFailureException>(() => store.CompareBorrowedPhysicalBuildLinkAsync(
                borrowed.Revision, link with { FullGitReference = "refs/heads/main" }, default));
            await engine.OpenProjectAsync();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                engine.PublishReviewedPhysicalBuildLinkAsync(review, owner, (_, _) => ValueTask.FromResult(false)));
            Assert.Equal(raw, await File.ReadAllBytesAsync(manifestPath));
            Assert.Equal(roots, await File.ReadAllBytesAsync(rootsPath));
            Assert.Equal(review, await engine.PublishReviewedPhysicalBuildLinkAsync(review, owner,
                (expected, _) => ValueTask.FromResult(expected == review)));
            var after = JsonNode.Parse(await File.ReadAllBytesAsync(manifestPath))!.AsObject();
            Assert.True(after.Remove("physicalBuildWorktreeLinks"));
            Assert.True(JsonNode.DeepEquals(prior, after));
            Assert.Equal(roots, await File.ReadAllBytesAsync(rootsPath));
            var cold = await new JsonFileStackProjectStore(folder).LoadBorrowedOriginalAsync();
            Assert.Equal(link, Assert.Single(cold.Manifest.PhysicalBuildWorktreeLinks!));
            var reopened = await store.LoadBorrowedOriginalAsync();
            await Assert.ThrowsAsync<StackFailureException>(() =>
                store.CompareBorrowedPhysicalBuildLinkAsync(reopened.Revision, link, default));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }
}
