using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HavenOS.Apps.Stacks;

public sealed partial class JsonFileStackProjectStore
{
    /// <summary>Preview an exact metadata-only association from the genuine borrowed source.
    /// No link is written and no physical worktree file is accessed by the Stacks store.</summary>
    public Task<StackPhysicalBuildWorktreeLinkReview> CompareBorrowedPhysicalBuildLinkAsync(
        IStackOriginalSourceRevision sourceRevision, StackPhysicalBuildWorktreeLink link, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (sourceRevision is not OriginalRevision source || !ReferenceEquals(source.Owner, this) ||
            source.Borrowed is not { } fence || source.ProjectId != link.StackProjectId)
            throw OriginalConflict("Select the original owned Stacks branch before linking its Build worktree.");
        return WithinBorrowedFenceAsync(fence, async _ =>
        {
            DemandSettledJournals();
            var raw = await ReadOriginalPairAsync(token).ConfigureAwait(false);
            if (source.Consumed || !source.Raw.Matches(raw))
                throw OriginalConflict("The original Stacks project changed before the worktree link was reviewed.");
            return ProjectPhysicalBuildLink(source, link).Review;
        }, token);
    }

    internal async Task<StackOriginalSourceLoad> SaveReviewedPhysicalBuildLinkAsync(
        StackPhysicalBuildWorktreeLinkReview approved, IStackOriginalSourceRevision current,
        Func<CancellationToken, ValueTask> demandOwnedWrite, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(demandOwnedWrite);
        if (current is not OriginalRevision source || !ReferenceEquals(source.Owner, this) ||
            source.Borrowed is not null || source.ProjectId != approved.Link.StackProjectId)
            throw OriginalConflict("A physical Build link requires the original owned Stacks source.");
        var (proposed, expected) = ProjectPhysicalBuildLink(source, approved.Link);
        if (expected != approved)
            throw OriginalConflict("The worktree link is no longer the exact reviewed Stacks change.");
        var accepted = await SaveOriginalCoreAsync(proposed, source, token, demandOwnedWrite: demandOwnedWrite,
            approvedLink: approved).ConfigureAwait(false);
        return new(proposed, accepted);
    }

    private static (StackManifest Manifest, StackPhysicalBuildWorktreeLinkReview Review) ProjectPhysicalBuildLink(
        OriginalRevision source, StackPhysicalBuildWorktreeLink link)
    {
        var manifest = source.KnownManifest.Deserialize<StackManifest>(JsonOptions)
            ?? throw OriginalConflict("The original Stacks worktree link baseline is missing.");
        var roots = source.KnownRoots.Deserialize<StackRootsDocument>(JsonOptions)
            ?? throw OriginalConflict("The original Stacks Roots baseline is missing.");
        manifest.Roots = roots.Roots.ToList();
        var domain = manifest.Domains.SingleOrDefault(value => value.Id == link.StackBranchId && !value.IsDeleted);
        var revision = manifest.Revisions.SingleOrDefault(value => value.Id == link.StackRevisionId && value.DomainId == link.StackBranchId);
        if (!link.IsValidForProject(manifest.ProjectId) || domain is null || domain.Kind == StackDomainKind.Main ||
            revision is null || revision.Sequence != link.StackRevisionSequence ||
            (revision.GitCommitId is not null && revision.GitCommitId != link.GitCommitObjectId) ||
            (domain.HeadRevisionId ?? domain.BaseRevisionId) != link.StackRevisionId ||
            (manifest.PhysicalBuildWorktreeLinks ?? []).Any(value => value.StackBranchId == link.StackBranchId ||
                (value.BuildWorkspaceId == link.BuildWorkspaceId && value.BuildRootId == link.BuildRootId)))
            throw OriginalConflict("Choose an unlinked Stacks branch and its exact registered Build worktree.");
        var typedLinks = manifest.PhysicalBuildWorktreeLinks ??= [];
        typedLinks.Add(link);
        ValidateManifest(manifest);
        var nextManifest = Node(Serialize(manifest));
        var originalManifest = Node(source.Raw.Manifest);
        var projected = ApplyKnownDelta(originalManifest, source.KnownManifest, nextManifest);
        // The publication must not write any other property, including unknown metadata.
        var before = originalManifest.DeepClone() as JsonObject;
        var after = projected.DeepClone() as JsonObject;
        if (before is null || after is null ||
            after["physicalBuildWorktreeLinks"] is not JsonArray links ||
            links.Count != typedLinks.Count ||
            !JsonNode.DeepEquals(links[^1], JsonSerializer.SerializeToNode(link, JsonOptions)))
            throw OriginalConflict("The exact Stacks worktree association could not be projected.");
        links.RemoveAt(links.Count - 1);
        if (!before.ContainsKey("physicalBuildWorktreeLinks") && links.Count == 0)
            after.Remove("physicalBuildWorktreeLinks");
        if (!JsonNode.DeepEquals(before, after) || !JsonNode.DeepEquals(source.KnownRoots, Node(SerializeRoots(manifest))))
            throw OriginalConflict("Linking the Build worktree cannot change other Stacks metadata or Roots.");
        var bytes = Bytes(projected);
        DemandBound(bytes);
        return (manifest, new(link, source.Raw.ManifestHash, Convert.ToHexString(SHA256.HashData(bytes)), source.Raw.RootsHash));
    }
}
