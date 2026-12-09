using System.Collections.Concurrent;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

public interface IOriginalRootBindingEffectOwner : IOriginalRootBindingReviewOwner
{
    Task<object> StageOriginalRootBindingAsync(IDeveloperProjectOriginalRootRegistrationSelection selection,
        DeveloperProjectOriginalRootRegistrationObservation root,
        OriginalRootBindingReviewObservation planned, HomeOriginalRootBindingCommitEntry heldHome, CancellationToken token);
    Task<DeveloperProjectOriginalStepOutcomeObservation> VerifyOriginalRootBindingAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection,
        Task<object> originalTask, object originalResult, CancellationToken token);
}

public sealed class HomeOriginalRootBindingCommitEntry
{
    private readonly IDeveloperProjectOriginalRootRegistrationSelection _selection;
    private readonly DeveloperProjectOriginalRootRegistrationObservation _root;
    private readonly OriginalRootBindingReviewObservation _planned;
    private readonly IHomeLocalOperationLease _lease;
    private readonly Func<HomeOriginalRootBindingCommitEntry, bool> _sameHeld;

    internal HomeOriginalRootBindingCommitEntry(IDeveloperProjectOriginalRootRegistrationSelection selection,
        DeveloperProjectOriginalRootRegistrationObservation root, OriginalRootBindingReviewObservation planned,
        IHomeLocalOperationLease lease, Func<HomeOriginalRootBindingCommitEntry, bool> sameHeld) =>
        (_selection, _root, _planned, _lease, _sameHeld) = (selection, root, planned, lease, sameHeld);

    public async ValueTask<bool> IsCurrentForAsync(IDeveloperProjectOriginalRootRegistrationSelection selection,
        DeveloperProjectOriginalRootRegistrationObservation root, OriginalRootBindingReviewObservation planned,
        CancellationToken token) =>
        _sameHeld(this) && ReferenceEquals(selection, _selection) && ReferenceEquals(root, _root) &&
        ReferenceEquals(planned, _planned) && await _lease.IsCurrentAsync(token).ConfigureAwait(false) && _sameHeld(this);
}

internal sealed partial class HomeDeveloperRootBindingReviewSource
{
    private readonly ConcurrentDictionary<HomeOriginalRootBindingCommitEntry, byte> _heldEntries = new();

    // Only the explicitly tested private graph has this driver. The result is
    // a staged non-resolvable binding acknowledgement, never a project reference.
    internal async Task<DeveloperProjectSetupCheckpoint> RunApprovedOriginalBindingAsync(ApprovedBinding approved,
        CancellationToken token)
    {
        var context = approved.OriginalContext;
        var attempt = context.Attempt;
        var binding = attempt.Preparation.Binding;
        var attested = approved.Attestation;
        if (!IsIssuedOriginalWrite(context, attempt.Preparation.Intent.OriginalActor, Action, context.OriginalScope) ||
            !ReferenceEquals(broker.CaptureClaimedAttestation(attested.Capability), attested) ||
            binding.Source is not IOriginalRootBindingEffectOwner issuer)
            throw new UnauthorizedAccessException("The exact approved original binding and configured Files stage owner are required.");
        await DemandCurrentAsync(context, token).ConfigureAwait(false);
        approved.BeginEffect();
        Task<object>? effect = null;
        var terminalAttempted = false;
        try
        {
            await Track(attempt, () => preparator.Journal.AdvanceOriginalRootBindingAsync(context, broker, attested, null, token))
                .ConfigureAwait(false);
            var completion = await attested.Capability.AcquireCommitCompletionLeaseAsync(broker, token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The original binding completion entry is unavailable.");
            object actual;
            await using (completion.ConfigureAwait(false))
            {
                var home = await broker.AcquireClaimedResourceLeaseAsync(_store, _profiles, [attested], token).ConfigureAwait(false)
                    ?? throw new UnauthorizedAccessException("The original held Home bind entry is unavailable.");
                await using (home.ConfigureAwait(false))
                {
                    var lease = new HomeOriginalRootBindingCommitEntry(binding.Selection, binding.Observation,
                        context.Observation, home, _heldEntries.ContainsKey);
                    if (!_heldEntries.TryAdd(lease, 0)) throw new InvalidOperationException("The exact binding lease already exists.");
                    try
                    {
                        actual = await Track(attempt, () => effect = issuer.StageOriginalRootBindingAsync(binding.Selection,
                            binding.Observation, context.Observation, lease, token)).ConfigureAwait(false);
                    }
                    finally { _heldEntries.TryRemove(lease, out _); }
                }
            }
            // A staged row is intentionally ineligible for ordinary root
            // admission; use the actual retained issuer outcome for readback.
            var verified = await Track(attempt, () => issuer.VerifyOriginalRootBindingAsync(binding.Selection, effect!, actual,
                token)).ConfigureAwait(false);
            var checkpoint = await Track(attempt, () => preparator.Journal.AdvanceOriginalRootBindingAsync(context, broker,
                attested, verified, token)).ConfigureAwait(false);
            await Complete(HomePermissionRequestState.Succeeded, "DEV_ROOT_BINDING_STAGED_ACKNOWLEDGED");
            return checkpoint;
        }
        catch (Exception cause)
        {
            if (terminalAttempted) throw; // preserve the first exact audit candidate
            try
            {
                await Complete(effect is null ? HomePermissionRequestState.Failed : HomePermissionRequestState.PartiallyCompleted,
                    "DEV_ROOT_BINDING_INSPECTION_REQUIRED");
            }
            catch (Exception close) { throw new AggregateException("The original binding and terminal settlement need inspection.", cause, close); }
            throw;
        }
        finally { approved.FinishEffect(); }

        async Task Complete(HomePermissionRequestState state, string code)
        {
            terminalAttempted = true;
            var terminal = await Track(attempt, () => broker.CompleteExecutionAsync(attested.Capability,
                new(state, code, "The original stage outcome is retained. This does not register or open a project.", []),
                CancellationToken.None)).ConfigureAwait(false);
            if (!terminal.Succeeded) throw new InvalidOperationException("The exact binding result audit did not settle: " + terminal.Code);
        }
    }
}
