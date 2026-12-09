using System.Security.Cryptography;

namespace HavenOS.Apps.Stacks;

/// <summary>A compare-only footprint. It carries no writable state, admission, or execution method.</summary>
public sealed record StackVirtualBranchDeltaReview(Guid ProjectId, Guid BranchId, Guid RevisionId,
    long RevisionSequence, string WorkingPath, string BeforeContentSha256, string AfterContentSha256,
    string OriginalManifestSha256, string ProjectedManifestSha256, string PreservedRootsSha256,
    int UnchangedDomainCount);

public sealed partial class StackEngine
{
    /// <summary>Composes the one canonical working edit on a detached original snapshot and proves
    /// its exact branch/file footprint without writing, reserving a write, or reconciling ancestors.</summary>
    public Task<StackVirtualBranchDeltaReview> CompareBorrowedBranchDeltaAsync(StackVirtualTextDraft draft,
        StackActor actor, CancellationToken cancellationToken = default)
        => CompareBranchDeltaAsync(draft, actor, requireOpenedOriginal: false, cancellationToken);

    /// <summary>Checks the already opened original Stacks storage baseline for this exact draft.
    /// Does not open or refresh an owner session, mint Home/Files authority, reserve a subsequent
    /// write, expose projected metadata bytes, or publish anything.</summary>
    public Task<StackVirtualBranchDeltaReview> CheckOpenedOriginalBranchWriteBaselineAsync(
        StackVirtualTextDraft draft, StackActor actor, CancellationToken cancellationToken = default)
        => CompareBranchDeltaAsync(draft, actor, requireOpenedOriginal: true, cancellationToken);

    private async Task<StackVirtualBranchDeltaReview> CompareBranchDeltaAsync(StackVirtualTextDraft draft,
        StackActor actor, bool requireOpenedOriginal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        await RevalidateBorrowedVirtualTextDraftAsync(draft, actor, cancellationToken).ConfigureAwait(false);
        if (_store is not JsonFileStackProjectStore original)
            throw Failure(StackFailureCode.CapabilityUnavailable, "This source does not expose an exact branch-delta comparison.", draft.Path);
        if (draft.BaselineSha256 == draft.DraftSha256)
            throw Failure(StackFailureCode.RevisionConflict, "The selected file has no draft changes to compare.", draft.Path);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IStackOriginalSourceRevision? openedOriginal = null;
            if (requireOpenedOriginal)
            {
                if (_originalSourceNeedsReopen || _originalSourceRevision is null || _manifest?.ProjectId != draft.ProjectId)
                    throw Failure(StackFailureCode.RevisionConflict,
                        "The original Stacks authoring source must be opened and current before checking this draft.", draft.Path);
                openedOriginal = _originalSourceRevision;
            }
            var loaded = await original.LoadBorrowedOriginalAsync(cancellationToken).ConfigureAwait(false);
            await original.ValidateBorrowedOriginalRevisionPairAsync(loaded.Revision, draft.Source.Receipt, cancellationToken)
                .ConfigureAwait(false);
            var detached = loaded.Manifest;
            var target = FindDomain(detached, draft.DomainId);
            Demand(actor, StackCapability.ViewSource, draft.Path);
            Demand(actor, StackCapability.Contribute, draft.Path);
            if (target.Id == detached.MainDomainId || target.ParentId is null || target.Kind == StackDomainKind.Main)
                throw Failure(StackFailureCode.RevisionConflict, "This comparison is only for an explicitly selected owned branch.", draft.Path);
            if (target.WorkingChanges.Values.Any(change => change.Kind == StackMutationKind.Rename &&
                (string.Equals(change.Path, draft.Path, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(change.RenameTo, draft.Path, StringComparison.OrdinalIgnoreCase))) ||
                (target.WorkingChanges.TryGetValue(draft.Path, out var existing) && existing.Kind != StackMutationKind.Upsert))
                throw Failure(StackFailureCode.RevisionConflict, "A pending rename or deletion must be resolved separately.", draft.Path);
            var before = BuildEffectiveTree(detached, target.Id);
            var mutation = NormalizeMutation(new(StackMutationKind.Upsert, draft.Path,
                new StackResource(draft.DraftBytes.ToArray(), draft.Visibility)));
            // Reuse the real working mutation, but on the store's detached borrowed
            // observation only. Do not call ApplyChangeCore, Cascade, audit or Save.
            ApplyWorkingMutation(target, mutation);
            var after = BuildEffectiveTree(detached, target.Id);
            var changed = before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase)
                .Where(path => !Equivalent(before.GetValueOrDefault(path), after.GetValueOrDefault(path))).ToArray();
            if (changed.Length != 1 || !string.Equals(changed[0], draft.Path, StringComparison.Ordinal) ||
                !after.TryGetValue(draft.Path, out var projectedFile) ||
                Convert.ToHexString(SHA256.HashData(projectedFile.Content)) != draft.DraftSha256)
                throw Failure(StackFailureCode.RevisionConflict, "The draft would change more than its exact selected source.", draft.Path);

            var footprint = await original.CompareBorrowedBranchWorkingProjectionAsync(loaded.Revision, draft.Source.Receipt,
                detached, draft, mutation, openedOriginal, cancellationToken).ConfigureAwait(false);
            Demand(actor, StackCapability.ViewSource, draft.Path);
            Demand(actor, StackCapability.Contribute, draft.Path);
            cancellationToken.ThrowIfCancellationRequested();
            return footprint;
        }
        finally { _gate.Release(); }
    }
}
