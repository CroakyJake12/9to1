using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

internal interface IHomeOriginalRootFolderEffectOwner : IDeveloperProjectOriginalRootRegistrationSelectionSource
{
    Task<object> RunOriginalRootFolderEffectAsync(IDeveloperProjectOriginalRootRegistrationSelection selection,
        DeveloperProjectOriginalRootRegistrationObservation observed, HomeDeveloperRootFolderReviewSource.RootFolderEntry entry,
        CancellationToken token);
    Task<DeveloperProjectOriginalStepOutcomeObservation> VerifyOriginalRootFolderEffectAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection, Task<object> originalTask, object actualOutcome,
        CancellationToken token);
}

internal sealed partial class HomeDeveloperRootFolderReviewSource
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<RootFolderEntry, byte> _activeFolderEntries = new();
    internal sealed class RootFolderEntry(HomeDeveloperRootFolderReviewSource owner, Context context, IHomeLocalOperationLease lease)
    {
        internal async ValueTask<bool> IsCurrentForAsync(IDeveloperProjectOriginalRootRegistrationSelection selection,
            DeveloperProjectOriginalRootRegistrationObservation observed, CancellationToken token)
        {
            if (!owner._activeFolderEntries.ContainsKey(this) ||
                !ReferenceEquals(context.Preparation.Binding.Selection, selection) ||
                !ReferenceEquals(context.Preparation.Binding.Observation, observed)) return false;
            return await lease.IsCurrentAsync(token).ConfigureAwait(false) && owner._activeFolderEntries.ContainsKey(this);
        }
    }

    internal async Task<DeveloperProjectSetupCheckpoint> RunApprovedOriginalFolderAsync(ApprovedFolderStep approved,
        FileHomeCoreStateStore actualStore, HomeLocalProfileIdentity profiles, CancellationToken token)
    {
        var context = approved.OriginalContext;
        var binding = context.Preparation.Binding;
        var attested = approved.Attestation;
        if (!IsIssuedOriginalWrite(context, context.Actor, Action, context.OriginalScope) ||
            !ReferenceEquals(Broker.CaptureClaimedAttestation(attested.Capability), attested) ||
            binding.Source is not IHomeOriginalRootFolderEffectOwner issuer)
            throw new UnauthorizedAccessException("The same original Home folder claim and configured Files effect owner are required.");
        await Journal.ValidateRecordedRootFolderReviewAsync(context.Preparation, context.Original, context.Step, token)
            .ConfigureAwait(false);
        approved.BeginEffect();
        Task<object>? actualEffect = null;
        try
        {
            // The exact durable Admitted state precedes any possible Files effect.
            await Observe(() => Journal.AdvanceOriginalRootFolderAsync(context.Preparation, Broker, attested, null, token))
                .ConfigureAwait(false);
            var completion = await attested.Capability.AcquireCommitCompletionLeaseAsync(Broker, token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The same claimed completion entry is unavailable.");
            object outcome;
            await using (completion.ConfigureAwait(false))
            {
                var home = await Broker.AcquireClaimedResourceLeaseAsync(actualStore, profiles, [attested], token)
                    .ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The same held Home WRITE entry is unavailable.");
                await using (home.ConfigureAwait(false))
                {
                    var entry = new RootFolderEntry(this, context, home);
                    if (!_activeFolderEntries.TryAdd(entry, 0)) throw new InvalidOperationException("Folder entry already issued.");
                    try
                    {
                        outcome = await Observe(() => actualEffect = issuer.RunOriginalRootFolderEffectAsync(binding.Selection,
                            binding.Observation, entry, token)).ConfigureAwait(false);
                    }
                    finally { _activeFolderEntries.TryRemove(entry, out _); }
                }
            }
            // No Home store lease is held during Files readback or final journal CAS.
            var result = await Observe(() => issuer.VerifyOriginalRootFolderEffectAsync(binding.Selection, actualEffect!,
                outcome, token)).ConfigureAwait(false);
            await context.Original.Track(context.Original.Invoke(() =>
                binding.Issuer.ValidateOriginalAsync(context.Original, binding, token))).ConfigureAwait(false);
            var acknowledged = await Observe(() => Journal.AdvanceOriginalRootFolderAsync(context.Preparation, Broker, attested,
                result, token)).ConfigureAwait(false);
            await Complete(HomePermissionRequestState.Succeeded, "DEV_ROOT_FOLDER_ACKNOWLEDGED",
                "Only the Files folder was recorded and acknowledged. The project is not registered.");
            return acknowledged;
        }
        catch (Exception cause)
        {
            try
            {
                await Complete(actualEffect is null ? HomePermissionRequestState.Failed : HomePermissionRequestState.PartiallyCompleted,
                    "DEV_ROOT_FOLDER_INSPECTION_REQUIRED", "Retain the original setup and folder operation IDs for inspection; do not retry.");
            }
            catch (Exception close) { throw new AggregateException("Original root-folder operation or terminal audit requires inspection.", cause, close); }
            throw;
        }

        Task<T> Observe<T>(Func<Task<T>> source) => context.Original.Track(context.Original.Invoke(source));
        async Task Complete(HomePermissionRequestState state, string code, string message)
        {
            var done = await Observe(() => Broker.CompleteExecutionAsync(attested.Capability,
                new(state, code, message, []), CancellationToken.None)).ConfigureAwait(false);
            if (!done.Succeeded) throw new InvalidOperationException("Original folder terminal audit refused: " + done.Code);
        }
    }
}
