using System.Collections.Concurrent;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

// The configured Files owner controls the held staged-binding and Drive
// observation during the callback. This interface adds no read/write grants.
public interface IOriginalRootWorkspaceEffectFenceOwner : IOriginalRootWorkspaceReviewOwner
{
    Task<object> RunWithOriginalRootWorkspaceFenceAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection,
        DeveloperProjectOriginalRootRegistrationObservation root,
        OriginalRootWorkspaceReviewObservation staged, HomeOriginalRootWorkspaceCommitEntry home,
        Func<Func<CancellationToken, Task>, Task<object>> effect, CancellationToken token);
}

public interface IOriginalRootWorkspaceStageOwner
{
    bool IsConfiguredOriginalWorkspaceStore(IDeveloperProjectOriginalWorkspaceMetadataStore store);
    Task<object> StageOriginalWorkspaceAsync(HomeOriginalRootWorkspaceCommitEntry home,
        DeveloperProjectSetupCheckpoint admitted, Func<CancellationToken, Task> demandCurrent, CancellationToken token);
    Task<DeveloperProjectOriginalStepOutcomeObservation> VerifyOriginalWorkspaceAsync(
        HomeOriginalRootWorkspaceCommitEntry home, Task<object> actualTask, object actualResult, CancellationToken token);
}

public sealed class HomeOriginalRootWorkspaceCommitEntry
{
    private readonly IHomeLocalOperationLease _lease;
    private readonly Func<HomeOriginalRootWorkspaceCommitEntry, bool> _sameHeld;
    internal HomeOriginalRootWorkspaceCommitEntry(IHomeLocalOperationLease lease,
        Func<HomeOriginalRootWorkspaceCommitEntry, bool> sameHeld, IDeveloperProjectOriginalWorkspaceMetadataStore store,
        IDeveloperProjectOriginalRootRegistrationSelection selection, DeveloperProjectOriginalRootRegistrationObservation root,
        OriginalRootWorkspaceReviewObservation staged, DeveloperProjectSetupCheckpoint admitted)
    {
        (_lease, _sameHeld, Store, Selection, Root, Staged, Admitted) = (lease, sameHeld, store, selection, root, staged, admitted);
    }

    public IDeveloperProjectOriginalWorkspaceMetadataStore Store { get; }
    internal IDeveloperProjectOriginalRootRegistrationSelection Selection { get; }
    internal DeveloperProjectOriginalRootRegistrationObservation Root { get; }
    internal OriginalRootWorkspaceReviewObservation Staged { get; }
    internal DeveloperProjectSetupCheckpoint Admitted { get; }

    public async Task DemandCurrentAsync(IDeveloperProjectOriginalWorkspaceMetadataStore store,
        DeveloperProjectSetupCheckpoint admitted, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(Store, store) || !ReferenceEquals(Admitted, admitted) || !_sameHeld(this) ||
            !await _lease.IsCurrentAsync(token).ConfigureAwait(false) || !_sameHeld(this))
            throw new UnauthorizedAccessException("The same live individually permitted Home workspace-stage entry is required.");
    }

    public Task DemandFilesCurrentAsync(IDeveloperProjectOriginalRootRegistrationSelection selection,
        DeveloperProjectOriginalRootRegistrationObservation root, OriginalRootWorkspaceReviewObservation staged,
        CancellationToken token)
    {
        if (!ReferenceEquals(Selection, selection) || !ReferenceEquals(Root, root) || !ReferenceEquals(Staged, staged))
            throw new UnauthorizedAccessException("The same original Files staging and root are required for this Home entry.");
        return DemandCurrentAsync(Store, Admitted, token);
    }
}

internal sealed partial class HomeDeveloperRootWorkspaceReviewSource
{
    private readonly ConcurrentDictionary<HomeOriginalRootWorkspaceCommitEntry, byte> _heldWorkspaceEntries = new();
    private readonly ConcurrentDictionary<VerifiedWorkspace, Context> _verifiedWorkspaces = new();
    internal sealed class VerifiedWorkspace(DeveloperProjectOriginalStepOutcomeObservation observation)
    {
        internal DeveloperProjectOriginalStepOutcomeObservation Observation { get; } = observation;
    }
    internal bool IsRetainedVerifiedWorkspace(Context context, VerifiedWorkspace outcome) =>
        _verifiedWorkspaces.TryGetValue(outcome, out var known) && ReferenceEquals(known, context);

    internal async Task<bool> RunApprovedOriginalWorkspaceStageAsync(Context actual,
        Func<IOriginalRootWorkspaceStageOwner?> configuredWriter, CancellationToken token)
    {
        var actor = actual.Attempt.Preparation.Intent.OriginalActor;
        var binding = actual.Attempt.Preparation.Binding;
        if (!IsIssuedOriginalWrite(actual, actor, Action, actual.OriginalScope) ||
            Volatile.Read(ref actual.OriginalRequest) is not { } requested)
            throw new UnauthorizedAccessException("The exact requested workspace review is required.");
        var decision = await Track(actual.Attempt, () => _broker.GetAuthorizationAsync(requested.RequestId, token)).ConfigureAwait(false);
        if (decision.RequestId != requested.RequestId)
            throw new UnauthorizedAccessException("Home returned a different workspace request.");
        if (decision.State == HomePermissionRequestState.Denied && decision.Code == "HOME_PERMISSION_DENIED") return false;
        var writer = configuredWriter();
        if (decision.State != HomePermissionRequestState.Approved || !decision.IsAllowed || writer is null ||
            !writer.IsConfiguredOriginalWorkspaceStore(actual.SameStore) ||
            binding.Source is not IOriginalRootWorkspaceEffectFenceOwner files ||
            !(await EvaluateOriginalWriteAsync(actual, actor, Action, actual.OriginalScope, token).ConfigureAwait(false)).Allowed ||
            Interlocked.Exchange(ref actual.ClaimStarted, 1) != 0)
            throw new UnauthorizedAccessException("No current individual workspace-stage approval and configured Files/Dev effect owners exist.");

        var capability = await Track(actual.Attempt, () => _broker.BeginExecutionCapabilityAsync(requested.RequestId, actual.Arguments, token))
            .ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The exact workspace-stage capability was not issued.");
        Task<object>? effect = null;
        var acknowledged = false;
        int writerEntered = 0;
        Exception? failure = null;
        try
        {
            var claim = await Track(actual.Attempt, () => _broker.ClaimExecutionObservedAsync(capability, "dev", Action,
                [actual.OriginalScope], actual.Arguments, token)).ConfigureAwait(false);
            var attested = _broker.CaptureClaimedAttestation(capability);
            if (claim.Disposition != HomeResourceClaimDisposition.Claimed || claim.Actor != actor || attested is null ||
                attested.Policy != TryGet("dev", Action) || !ReferenceEquals(configuredWriter(), writer))
                throw new UnauthorizedAccessException("No original individual workspace-stage claim was issued to this configured writer.");
            var admitted = await Track(actual.Attempt, () => _preparator.Journal.AdvanceOriginalRootWorkspaceStageAsync(actual,
                this, _broker, attested, token)).ConfigureAwait(false);
            DeveloperProjectOriginalStepOutcomeObservation? verified = null;
            var completion = await capability.AcquireCommitCompletionLeaseAsync(_broker, token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The original workspace completion entry is unavailable.");
            await using (completion.ConfigureAwait(false))
            {
                var lease = await _broker.AcquireClaimedResourceLeaseAsync(_store, _profiles, [attested], token).ConfigureAwait(false)
                    ?? throw new UnauthorizedAccessException("The original claimed Home workspace operation is not held.");
                await using (lease.ConfigureAwait(false))
                {
                    var entry = new HomeOriginalRootWorkspaceCommitEntry(lease, _heldWorkspaceEntries.ContainsKey,
                        actual.SameStore, binding.Selection, binding.Observation, actual.Staged, admitted);
                    if (!_heldWorkspaceEntries.TryAdd(entry, 0)) throw new InvalidOperationException("The exact Home workspace entry collided.");
                    try
                    {
                        await Track(actual.Attempt, () => files.RunWithOriginalRootWorkspaceFenceAsync(binding.Selection,
                            binding.Observation, actual.Staged, entry, async demandFiles =>
                            {
                                if (Interlocked.Exchange(ref writerEntered, 1) != 0 || !ReferenceEquals(configuredWriter(), writer))
                                    throw new UnauthorizedAccessException("The original workspace effect cannot be repeated or moved to another writer.");
                                var result = await Track(actual.Attempt, () => effect = writer.StageOriginalWorkspaceAsync(
                                    entry, admitted, demandFiles, token)).ConfigureAwait(false);
                                var observed = await Track(actual.Attempt, () => writer.VerifyOriginalWorkspaceAsync(entry,
                                    effect!, result, token)).ConfigureAwait(false);
                                if (observed.OriginalReceiptReference != "dev-original-root-workspace:" + admitted.Intent.Steps[3].StepId.ToString("N") ||
                                    observed.OriginalOutcomeDigest is not { Length: 64 })
                                    throw new UnauthorizedAccessException("The native owner did not verify this precise workspace step.");
                                verified = observed;
                                return result;
                            }, token)).ConfigureAwait(false);
                    }
                    finally { _heldWorkspaceEntries.TryRemove(entry, out _); }
                }
            }
            if (verified is null || effect?.IsCompletedSuccessfully != true ||
                !ReferenceEquals(configuredWriter(), writer) || !writer.IsConfiguredOriginalWorkspaceStore(actual.SameStore))
                throw new UnauthorizedAccessException("The exact staged workspace owner did not drain a verified result.");
            var fresh = await Track(actual.Attempt, () => files.ObserveOriginalRootWorkspaceReviewAsync(binding.Selection,
                binding.Observation, token)).ConfigureAwait(false);
            if (fresh != actual.Staged || !ReferenceEquals(fresh.SameIntent, actual.Staged.SameIntent))
                throw new UnauthorizedAccessException("The original staged Files binding changed before workspace acknowledgement.");
            var retained = new VerifiedWorkspace(verified);
            if (!_verifiedWorkspaces.TryAdd(retained, actual))
                throw new InvalidOperationException("The exact verified workspace outcome could not be retained.");
            try
            {
                await Track(actual.Attempt, () => _preparator.Journal.AdvanceOriginalRootWorkspaceStageAsync(actual, this,
                    _broker, attested, token, retained)).ConfigureAwait(false);
                acknowledged = true;
            }
            finally { _verifiedWorkspaces.TryRemove(retained, out _); }
        }
        catch (Exception caught) { failure = caught; }
        try
        {
            var terminal = capability.IsUncompletedClaim(_broker)
                ? await _broker.CompleteExecutionAsync(capability,
                    new(acknowledged ? HomePermissionRequestState.Succeeded :
                            effect is null ? HomePermissionRequestState.Failed : HomePermissionRequestState.PartiallyCompleted,
                        acknowledged ? "DEV_ROOT_WORKSPACE_STAGED_ACKNOWLEDGED" : "DEV_ROOT_WORKSPACE_INSPECTION_REQUIRED", "No active workspace or registration was published.", []),
                    CancellationToken.None).ConfigureAwait(false)
                : await _broker.AbortUnclaimedExecutionAsync(capability, CancellationToken.None).ConfigureAwait(false);
            if (!terminal.Succeeded) throw new InvalidOperationException("The workspace-stage Home claim did not settle: " + terminal.Code);
        }
        catch (Exception close) when (failure is not null) { throw new AggregateException(failure, close); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return acknowledged; // staged metadata ACK only, never active registration
    }
}
