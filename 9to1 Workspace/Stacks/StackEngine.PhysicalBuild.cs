namespace HavenOS.Apps.Stacks;

public sealed partial class StackEngine
{
    /// <summary>Publish only the exact reviewed native link metadata, using the existing
    /// Stacks authoring fence and journal. The owning host must supply the genuine scoped
    /// Home/Files admission fence; the proposal does not convey that authority.</summary>
    public async Task<StackPhysicalBuildWorktreeLinkReview> PublishReviewedPhysicalBuildLinkAsync(
        StackPhysicalBuildWorktreeLinkReview approved, StackActor actor,
        Func<StackPhysicalBuildWorktreeLinkReview, CancellationToken, ValueTask<bool>> originalWriteCurrent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(originalWriteCurrent);
        if (_store is not JsonFileStackProjectStore store)
            throw Failure(StackFailureCode.CapabilityUnavailable, "This Stacks source cannot store a reviewed Build worktree link.", "");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_originalSourceNeedsReopen || _originalSourceRevision is not { } original ||
                _manifest?.ProjectId != approved.Link.StackProjectId)
                throw Failure(StackFailureCode.RevisionConflict, "Reopen the original Stacks project before linking a Build worktree.", "");
            var borrowed = await store.LoadBorrowedOriginalAsync(cancellationToken).ConfigureAwait(false);
            var comparison = await store.CompareBorrowedPhysicalBuildLinkAsync(borrowed.Revision,
                approved.Link, cancellationToken).ConfigureAwait(false);
            if (approved != comparison)
                throw Failure(StackFailureCode.RevisionConflict, "The reviewed worktree link changed. Review it again.", "");

            async ValueTask DemandOwnedWriteAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Demand(actor, StackCapability.ViewSource, "");
                Demand(actor, StackCapability.Contribute, "");
                if (!await originalWriteCurrent(comparison, token).ConfigureAwait(false))
                    throw new UnauthorizedAccessException("The original approval for this Stacks worktree link is no longer current.");
                token.ThrowIfCancellationRequested();
            }

            await DemandOwnedWriteAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var published = await store.SaveReviewedPhysicalBuildLinkAsync(comparison, original,
                    DemandOwnedWriteAsync, cancellationToken).ConfigureAwait(false);
                _originalSourceRevision = published.Revision;
                _manifest = published.Manifest;
                return comparison;
            }
            catch
            {
                // Once Save has begun, a durable journal may exist. Never replay it.
                _originalSourceNeedsReopen = true;
                _originalSourceRevision = null;
                _manifest = null;
                throw;
            }
        }
        finally { _gate.Release(); }
    }
}
