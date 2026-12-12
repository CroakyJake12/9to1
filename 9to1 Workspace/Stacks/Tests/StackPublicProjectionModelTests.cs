using HavenOS.Apps.Stacks;
using Xunit;

namespace HavenOS.Apps.Stacks.Tests;

/// <summary>ED-STACKS-005: public projection verifies reachable object/history content excludes private resources and secrets rather than hiding
/// them only in the browser, and corruption/missing infrastructure is not ordinary source deletion.</summary>
public sealed class StackPublicProjectionModelTests
{
    private static StackResource Public(string content) => new(System.Text.Encoding.UTF8.GetBytes(content), StackVisibility.Public);
    private static StackResource Private(string content) => new(System.Text.Encoding.UTF8.GetBytes(content), StackVisibility.Private);
    private static StackResource Secret() => new(System.Text.Encoding.UTF8.GetBytes("token=9to1:secret"), StackVisibility.Public);

    private static StackDomainRecord Domain(params (string path, StackResource? resource)[] entries)
    {
        var domain = new StackDomainRecord { Id = Guid.NewGuid(), ProjectId = Guid.NewGuid(), Name = "d", Kind = StackDomainKind.Branch };
        foreach (var entry in entries) domain.BaseTree[entry.path] = entry.resource;
        return domain;
    }

    [Fact]
    public void PrivateResourceAnywhereInHistoryBlocksPublication()
    {
        // A private resource inherited from an ancestor is still reachable and blocks publication.
        var ancestry = new[] { Domain(("secret.txt", Private("x"))), Domain(("readme.md", Public("hi"))) };
        var reachable = StackPublicProjectionModel.ComputeReachable(ancestry);
        Assert.False(StackPublicProjectionModel.IsSafeToPublish(reachable));
        Assert.Contains(StackPublicProjectionModel.FindViolations(reachable), v => v.Path == "secret.txt");
    }

    [Fact]
    public void AllPublicProjectionIsSafe()
    {
        var ancestry = new[] { Domain(("a.md", Public("a")), ("b.md", Public("b"))) };
        Assert.True(StackPublicProjectionModel.IsSafeToPublish(StackPublicProjectionModel.ComputeReachable(ancestry)));
    }

    [Fact]
    public void SecretMarkedContentBlocksPublicationEvenIfPublicVisibility()
    {
        var reachable = StackPublicProjectionModel.ComputeReachable([Domain(("config.txt", Secret()))]);
        Assert.False(StackPublicProjectionModel.IsSafeToPublish(reachable));
        Assert.Contains(StackPublicProjectionModel.FindViolations(reachable), v => v.Path == "config.txt");
    }

    [Fact]
    public void MissingStoreIsInfrastructureNotOrdinaryEmpty()
    {
        Assert.Equal(StackLoadFailureKind.InfrastructureMissing, StackPublicProjectionModel.ClassifyLoadFailure(fileMissing: true, manifestCorrupt: false));
        Assert.Equal(StackLoadFailureKind.Corrupt, StackPublicProjectionModel.ClassifyLoadFailure(false, manifestCorrupt: true));
        Assert.Equal(StackLoadFailureKind.OrdinaryEmpty, StackPublicProjectionModel.ClassifyLoadFailure(false, false));
    }

    [Fact]
    public void DescendantOverridesAncestorForSamePath()
    {
        var ancestry = new[] { Domain(("file.txt", Public("old"))), Domain(("file.txt", Public("new"))) };
        var reachable = StackPublicProjectionModel.ComputeReachable(ancestry);
        Assert.Equal("new", System.Text.Encoding.UTF8.GetString(reachable["file.txt"]!.Content));
    }

    [Fact]
    public void FindHistoryViolationsDetectsAncestorSecretOverwrittenByPublicDescendant()
    {
        // Ancestor has a secret-marked resource; descendant overwrites it with a public resource.
        var ancestor = Domain(("config.txt", Secret()));
        var descendant = Domain(("config.txt", Public("safe")));
        var ancestry = new[] { ancestor, descendant };

        // ComputeReachable/FindViolations would NOT catch this (descendant overwrites)
        var reachable = StackPublicProjectionModel.ComputeReachable(ancestry);
        Assert.True(StackPublicProjectionModel.IsSafeToPublish(reachable));

        // But FindHistoryViolations catches the ancestor's secret
        var violations = StackPublicProjectionModel.FindHistoryViolations(ancestry);
        Assert.Contains(violations, v => v.Path == "config.txt" && v.Reason.Contains("Secret-marked"));
        Assert.False(StackPublicProjectionModel.IsAncestrySafeToPublish(ancestry));
    }

    [Fact]
    public void FindHistoryViolationsDetectsAncestorPrivateDeletedByDescendant()
    {
        // Ancestor has a private resource; descendant deletes it (null)
        var ancestor = Domain(("secret.txt", Private("data")));
        var descendant = Domain(("secret.txt", null));
        var ancestry = new[] { ancestor, descendant };

        // ComputeReachable/FindViolations would NOT catch this (descendant sets to null)
        var reachable = StackPublicProjectionModel.ComputeReachable(ancestry);
        Assert.True(StackPublicProjectionModel.IsSafeToPublish(reachable));

        // But FindHistoryViolations catches the ancestor's private resource
        var violations = StackPublicProjectionModel.FindHistoryViolations(ancestry);
        Assert.Contains(violations, v => v.Path == "secret.txt" && v.Reason.Contains("Private"));
        Assert.False(StackPublicProjectionModel.IsAncestrySafeToPublish(ancestry));
    }

    [Fact]
    public void FindHistoryViolationsDetectsPrivateInLocalChanges()
    {
        var domain = Domain(("readme.md", Public("hi")));
        domain.LocalChanges["local-secret.txt"] = new StackMutation(
            StackMutationKind.Upsert, "local-secret.txt", Private("local data"));
        var ancestry = new[] { domain };

        var violations = StackPublicProjectionModel.FindHistoryViolations(ancestry);
        Assert.Contains(violations, v => v.Path == "local-secret.txt" && v.Reason.Contains("Private"));
        Assert.False(StackPublicProjectionModel.IsAncestrySafeToPublish(ancestry));
    }

    [Fact]
    public void FindHistoryViolationsDetectsSecretInWorkingChanges()
    {
        var domain = Domain(("readme.md", Public("hi")));
        domain.WorkingChanges["working-secret.txt"] = new StackMutation(
            StackMutationKind.Upsert, "working-secret.txt", Secret());
        var ancestry = new[] { domain };

        var violations = StackPublicProjectionModel.FindHistoryViolations(ancestry);
        Assert.Contains(violations, v => v.Path == "working-secret.txt" && v.Reason.Contains("Secret-marked"));
        Assert.False(StackPublicProjectionModel.IsAncestrySafeToPublish(ancestry));
    }

    [Fact]
    public void FindHistoryViolationsReturnsEmptyForAllPublicAncestry()
    {
        var ancestry = new[] { Domain(("a.md", Public("a")), ("b.md", Public("b"))) };
        Assert.Empty(StackPublicProjectionModel.FindHistoryViolations(ancestry));
        Assert.True(StackPublicProjectionModel.IsAncestrySafeToPublish(ancestry));
    }

    [Fact]
    public void FindHistoryViolationsDetectsMultipleViolationsAcrossDomains()
    {
        var ancestor = Domain(("secret.txt", Secret()));
        var middle = Domain(("private.txt", Private("data")));
        middle.WorkingChanges["working.txt"] = new StackMutation(
            StackMutationKind.Upsert, "working.txt", Secret());
        var descendant = Domain(("safe.txt", Public("safe")));
        var ancestry = new[] { ancestor, middle, descendant };

        var violations = StackPublicProjectionModel.FindHistoryViolations(ancestry);
        Assert.Equal(3, violations.Count);
        Assert.Contains(violations, v => v.Path == "secret.txt");
        Assert.Contains(violations, v => v.Path == "private.txt");
        Assert.Contains(violations, v => v.Path == "working.txt");
        Assert.False(StackPublicProjectionModel.IsAncestrySafeToPublish(ancestry));
    }
}
