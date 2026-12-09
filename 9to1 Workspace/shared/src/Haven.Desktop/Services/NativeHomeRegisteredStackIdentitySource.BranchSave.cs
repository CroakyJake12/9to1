#if !ANDROID
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Apps.Stacks;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;

namespace Haven.Desktop.Services;

internal sealed partial class NativeHomeRegisteredStackIdentitySource
{
    /// <summary>The common owner-side implementation for an exact owned Branch Save. Build may
    /// propose frozen text, never grant authority for the original Stacks or Files owner.</summary>
    internal async Task<StackVirtualBranchDeltaReview?> SaveReviewedOriginalBranchAsync(
        Proof proof, NativeHomeFilesStackReadSource.SelectedVirtualSource selected,
        BuildStackVirtualReadAdmission.ReadOnlyDocument originalRead, ReadOnlyMemory<byte> draft,
        HomeResourceOperationBroker broker, Func<bool> originalEditCurrent,
        Func<HomePermissionAuthorization, CancellationToken, Task> presentOriginalReview,
        string session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(originalRead);
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(originalEditCurrent);
        ArgumentNullException.ThrowIfNull(presentOriginalReview);
        ArgumentException.ThrowIfNullOrWhiteSpace(session);
        var clicked = selected.StackSelection;
        var id = clicked.Identity;
        if (!_issued.TryGetValue(proof, out var owning) || selected.Actor != owning.Actor ||
            selected.FilesStoreId != proof.StoreId || selected.BackingFolderId.Value != proof.BackingFolderId ||
            id.ProjectId != proof.ProjectId || originalRead.Source.Identity != id ||
            originalRead.OriginalRevocation != clicked.OriginalRevocation || originalRead.Source.IsBinary ||
            originalRead.Source.Content.IsDefault)
            throw new UnauthorizedAccessException("Reopen the exact registered Stacks source before saving.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, owning.Revocation, clicked.OriginalRevocation);
        var token = linked.Token;
        bool Current() => !token.IsCancellationRequested && owning.Current() && originalEditCurrent() && selected.IsOriginalCurrent;
        async Task DemandSourceAsync()
        {
            token.ThrowIfCancellationRequested();
            if (!Current()) throw new UnauthorizedAccessException("The original Stacks tab or edit changed.");
            await RevalidateAsync(proof, token).ConfigureAwait(false);
            await clicked.ValidateOriginalAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!Current()) throw new UnauthorizedAccessException("The original Stacks tab or edit changed.");
        }

        await DemandSourceAsync().ConfigureAwait(false);
        // This is a fresh owning engine, not the ViewSource-only borrowed presentation.
        // Before the independent write claim this engine is used only for borrowed comparison.
        var author = new StackActor(owning.Actor.ActorId,
            new HashSet<StackCapability> { StackCapability.ViewSource, StackCapability.Contribute });
        var engine = new StackEngine(owning.Store);
        var baseline = await engine.ObserveBorrowedPersistedSourceAsync(id.ProjectId, id.DomainId, author, token)
            .ConfigureAwait(false);
        if (baseline.RevisionId != id.RevisionId || baseline.RevisionSequence != id.RevisionSequence)
            throw new UnauthorizedAccessException("This is no longer the original selected Stacks branch revision.");
        var frozen = await engine.CompareBorrowedVirtualTextDraftAsync(baseline, id.Path,
            Convert.ToHexString(SHA256.HashData(originalRead.Source.Content.AsSpan())), draft, author, token)
            .ConfigureAwait(false);
        var approvalTarget = await engine.CompareBorrowedBranchDeltaAsync(frozen, author, token).ConfigureAwait(false);
        await DemandSourceAsync().ConfigureAwait(false);
        var write = await browser.CaptureOriginalStacksBranchWriteAsync(owning.Page, owning.Row, owning.Actor, Current, token)
            .ConfigureAwait(false);
        ResourceScope[] scopes = [write.OriginalScope];
        var action = FilesNativeBrowserService.StacksBranchWriteAction;
        // No code bytes, local paths, or leases leave the actual owning process.
        var args = JsonSerializer.SerializeToElement(new
        {
            operation = "save-selected-stacks-branch-working-edit", source = proof.StoreId,
            folder = proof.BackingFolderId, originalSelection = id.SelectionId, edit = approvalTarget
        });
        var approval = await broker.AuthorizeOriginalWriteForActorAsync(owning.Actor, write, "files", action, scopes,
            args, $"Save the reviewed working change to {ReviewLabel(id.Path)} in {ReviewLabel(clicked.DomainName)}.",
            null, session, token).ConfigureAwait(false);
        try
        {
            if (approval.State == HomePermissionRequestState.PendingApproval)
                await presentOriginalReview(approval, token).ConfigureAwait(false);
            if (!Current()) return null;
            approval = await broker.GetAuthorizationAsync(approval.RequestId, token).ConfigureAwait(false);
            if (!approval.IsAllowed || approval.State != HomePermissionRequestState.Approved) return null;
            await DemandSourceAsync().ConfigureAwait(false);
            var claim = await broker.BeginExecutionCapabilityAsync(approval.RequestId, args, token).ConfigureAwait(false);
            if (claim is null) return null;
            var execution = await broker.ClaimExecutionObservedAsync(claim, "files", action, scopes, args, token).ConfigureAwait(false);
            if (execution.Disposition != HomeResourceClaimDisposition.Claimed || execution.Actor != owning.Actor) return null;
            StackVirtualBranchDeltaReview? published = null;
            var attempted = false;
            Exception? originalFailure = null;
            try
            {
                await DemandSourceAsync().ConfigureAwait(false);
                await engine.OpenProjectAsync(token).ConfigureAwait(false);
                if (await engine.CheckOpenedOriginalBranchWriteBaselineAsync(frozen, author, token).ConfigureAwait(false) != approvalTarget)
                    throw new UnauthorizedAccessException("The opened Stacks authoring baseline changed during review.");
                await using var held = await browser.CaptureClaimedOriginalStacksBranchCommitAsync(owning.Page, owning.Row, owning.Actor,
                    write, owning.Store.ProjectDirectory, broker, claim, Current, token).ConfigureAwait(false);
                attempted = true;
                // Only held Files/claimed Home and immutable owner lifetime remain in this guard.
                // Re-entering either live store while it holds the lease would deadlock its owner.
                published = await engine.PublishReviewedOwnedBranchWorkingEditAsync(frozen, approvalTarget, author,
                    (same, ct) => same == approvalTarget && Current() ? held.IsCurrentAsync(ct) : ValueTask.FromResult(false), token)
                    .ConfigureAwait(false);
            }
            catch (Exception failure) { originalFailure = failure; }
            try
            {
                var audit = await broker.CompleteExecutionAsync(claim, new(
                    originalFailure is null && published is not null ? HomePermissionRequestState.Succeeded :
                        attempted ? HomePermissionRequestState.PartiallyCompleted : HomePermissionRequestState.Failed,
                    originalFailure is null && published is not null ? "STACKS_BRANCH_WORKING_EDIT_SAVED" :
                        attempted ? "STACKS_BRANCH_WORKING_EDIT_REQUIRES_REOPEN" : "STACKS_BRANCH_WORKING_EDIT_REFUSED",
                    originalFailure is null && published is not null ? "Saved the reviewed change without publishing to Main." :
                        attempted ? "Reopen the original Stacks project and check its retained save before retrying." : "No branch edit was started.",
                    published is null ? [] : [new(write.OriginalScope.Kind, write.OriginalScope.Id)]), CancellationToken.None)
                    .ConfigureAwait(false);
                if (!audit.Succeeded) throw new InvalidOperationException("Home could not record the exact Stacks working change.");
            }
            catch (Exception audit) when (originalFailure is not null)
            { throw new AggregateException("The Stacks write and its Home audit could not complete.", originalFailure, audit); }
            if (originalFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(originalFailure).Throw();
            return published;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(approval.RequestId))
                await broker.WithdrawOriginalStacksBranchWriteAsync(approval.RequestId, owning.Actor, write.OriginalScope, args)
                    .ConfigureAwait(false);
        }
    }

    private static string ReviewLabel(string value)
    {
        var text = new string(value.Where(c => !char.IsControl(c) &&
            char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(100).ToArray());
        return text.Length == 0 ? "(unnamed)" : text;
    }
}
#endif
