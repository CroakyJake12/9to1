using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HavenOS.Apps.Stacks;

public sealed partial class JsonFileStackProjectStore
{
    /// <summary>Runs the maintained known-delta projection under the existing read-only fence.
    /// It does not expose projected writable metadata or journal/publish any files.</summary>
    internal Task<StackVirtualBranchDeltaReview> CompareBorrowedBranchWorkingProjectionAsync(
        IStackOriginalSourceRevision current, IStackOriginalSourceRevision observed,
        StackManifest proposed, StackVirtualTextDraft draft, StackMutation expected,
        IStackOriginalSourceRevision? openedOriginal, CancellationToken token)
    {
        if (current is not OriginalRevision fresh || observed is not OriginalRevision exact ||
            !ReferenceEquals(fresh.Owner, this) || !ReferenceEquals(exact.Owner, this) ||
            fresh.ProjectId != draft.ProjectId || exact.ProjectId != draft.ProjectId ||
            fresh.Borrowed is not { } fence || exact.Borrowed != fence)
            throw OriginalConflict("The branch projection is not bound to the same original borrowed source.");
        var owned = openedOriginal as OriginalRevision;
        if (openedOriginal is not null && (owned is null || !ReferenceEquals(owned.Owner, this) ||
            owned.ProjectId != draft.ProjectId || owned.Borrowed is not null))
            throw OriginalConflict("The authoring baseline did not come from this original Stacks source.");
        ValidateManifest(proposed);
        var typedNext = Node(Serialize(proposed));
        var rootsNext = Node(SerializeRoots(proposed));
        if (!JsonNode.DeepEquals(rootsNext, fresh.KnownRoots) ||
            !JsonNode.DeepEquals(WorkingChanges(typedNext, draft.DomainId)[draft.Path],
                JsonSerializer.SerializeToNode(expected, JsonOptions)))
            throw OriginalConflict("The draft altered protected Roots or did not produce the exact working edit.");

        return WithinBorrowedFenceAsync(fence, async _ =>
        {
            DemandSettledJournals();
            var raw = await ReadOriginalPairAsync(token).ConfigureAwait(false);
            if (fresh.Consumed || exact.Consumed || !raw.Matches(fresh.Raw) || !raw.Matches(exact.Raw))
                throw OriginalConflict("The paired source changed before branch-delta comparison.");
            if (owned is not null && (owned.Consumed || !raw.Matches(owned.Raw)))
                throw OriginalConflict("The opened Stacks authoring baseline changed. Reopen it before reviewing this draft.");
            var unmodified = Node(raw.Manifest);
            var projected = ApplyKnownDelta(unmodified, fresh.KnownManifest, typedNext);
            var rawWorking = WorkingChanges(unmodified, draft.DomainId);
            var projectedWorking = WorkingChanges(projected, draft.DomainId);
            var projectedRow = projectedWorking[draft.Path] as JsonObject
                ?? throw OriginalConflict("The projected branch has no exact working row.");
            var bytes = projectedRow["resource"]?["content"];
            if (!JsonNode.DeepEquals(bytes, JsonSerializer.SerializeToNode(draft.DraftBytes.ToArray(), JsonOptions)))
                throw OriginalConflict("The projected working row differs from the exact frozen draft bytes.");

            var beforeMask = unmodified.DeepClone();
            var afterMask = projected.DeepClone();
            var beforeRow = WorkingChanges(beforeMask, draft.DomainId);
            var afterRow = WorkingChanges(afterMask, draft.DomainId);
            if (rawWorking.ContainsKey(draft.Path))
            {
                // If a working row already exists, only its content may change.
                // This includes preserving any originally supplied unknown metadata.
                if (beforeRow[draft.Path]?["resource"] is not JsonObject beforeResource ||
                    afterRow[draft.Path]?["resource"] is not JsonObject afterResource ||
                    !beforeResource.Remove("content") || !afterResource.Remove("content"))
                    throw OriginalConflict("The exact working row has an unfamiliar source shape.");
            }
            else if (!afterRow.Remove(draft.Path))
                throw OriginalConflict("The projected working row was not confined to the selected branch.");

            if (!JsonNode.DeepEquals(beforeMask, afterMask))
                throw OriginalConflict("The projected edit would change something outside the exact branch/file working row.");
            var projectedManifest = Bytes(projected);
            DemandBound(projectedManifest);
            if (owned is not null)
            {
                // Whole-pair preimage on this fence, not just matching the head or selected file.
                var last = await ReadOriginalPairAsync(token).ConfigureAwait(false);
                if (!last.Matches(raw))
                    throw OriginalConflict("The paired source changed during the authoring baseline check.");
            }
            return new StackVirtualBranchDeltaReview(draft.ProjectId, draft.DomainId, draft.RevisionId,
                draft.RevisionSequence, draft.Path, draft.BaselineSha256, draft.DraftSha256,
                raw.ManifestHash, Convert.ToHexString(SHA256.HashData(projectedManifest)), raw.RootsHash,
                proposed.Domains.Count - 1);
        }, token);
    }

    private static JsonObject WorkingChanges(JsonNode manifest, Guid branchId)
    {
        if (manifest["domains"] is not JsonArray domains)
            throw OriginalConflict("The projected source has no exact domain list.");
        var candidates = domains.OfType<JsonObject>().Where(domain =>
            domain["id"] is JsonValue value && value.TryGetValue<string>(out var id) &&
            Guid.TryParse(id, out var parsed) && parsed == branchId).Take(2).ToArray();
        return candidates.Length == 1 && candidates[0]["workingChanges"] is JsonObject working
            ? working : throw OriginalConflict("The projected source has no unique branch working state.");
    }
}
