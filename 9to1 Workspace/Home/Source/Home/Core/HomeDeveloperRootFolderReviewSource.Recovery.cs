using Haven.Application;

namespace HavenOS.Home.Core;

public enum HomeRootFolderRecoveryObservation { NotObserved, ExactCommitObserved, Conflict }

// Inspection entry binds a current independently admitted Files root observation
// to a historical device-local Home record. It is not the old execution entry.
public sealed class HomeRootFolderInspectionEntry
{
    private int _retired;
    private readonly IDeveloperProjectOriginalRootRegistrationSelection _selection;
    private readonly DeveloperProjectOriginalRootRegistrationObservation _current;
    public DeveloperProjectSetupIntent HistoricalIntent { get; }

    internal HomeRootFolderInspectionEntry(IDeveloperProjectOriginalRootRegistrationSelection selection,
        DeveloperProjectOriginalRootRegistrationObservation current, DeveloperProjectSetupIntent historical)
        => (_selection, _current, HistoricalIntent) = (selection, current, historical);

    public bool IsCurrentFor(IDeveloperProjectOriginalRootRegistrationSelection selection,
        DeveloperProjectOriginalRootRegistrationObservation current) =>
        Volatile.Read(ref _retired) == 0 && ReferenceEquals(selection, _selection) && ReferenceEquals(current, _current);

    internal void Retire() => Interlocked.Exchange(ref _retired, 1);
}

internal sealed partial class HomeDeveloperRootFolderReviewSource
{
    /// <summary>Find only an already admitted original folder action. A fresh authenticated
    /// actor and genuine current root READ are required; no old task, authority or ACK is minted.</summary>
    internal async Task<HomeRootFolderRecoveryObservation> InspectOriginalAdmittedRootFolderAsync(Guid originalSetupId,
        HomeDeveloperRootOnlyRegistrationReview.Binding freshBinding, CloudflareOriginalTaskLedger freshOriginal,
        CancellationToken token)
    {
        if (originalSetupId == Guid.Empty || freshBinding.Source is not IHomeOriginalRootFolderEffectOwner issuer)
            throw new UnauthorizedAccessException("The exact admitted setup and configured Files owner are required.");
        await Journal.ValidateOriginalRootFolderInspectionBindingAsync(freshBinding, freshOriginal, token).ConfigureAwait(false);
        var current = freshBinding.Observation;
        var recovered = await ReadEligibleCheckpointAsync().ConfigureAwait(false);
        var entry = new HomeRootFolderInspectionEntry(freshBinding.Selection, current, recovered.Intent);
        try
        {
            var inspection = await freshOriginal.Track(freshOriginal.Invoke(() => issuer.InspectOriginalRootFolderEffectAsync(
                freshBinding.Selection, current, entry, token))).ConfigureAwait(false);
            await Journal.ValidateOriginalRootFolderInspectionBindingAsync(freshBinding, freshOriginal, token).ConfigureAwait(false);
            var final = await ReadEligibleCheckpointAsync().ConfigureAwait(false);
            if (final.Intent.Digest() != recovered.Intent.Digest())
                throw new UnauthorizedAccessException("The original admitted folder checkpoint changed during inspection.");
            return inspection;
        }
        finally { entry.Retire(); }

        async Task<DeveloperProjectSetupCheckpoint> ReadEligibleCheckpointAsync()
        {
            var checkpoint = await Journal.ReadCheckpointAsync(originalSetupId, freshBinding.Actor, token).ConfigureAwait(false);
            if (checkpoint is not { Revision: 2 } || checkpoint.Intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly ||
                checkpoint.Observations[0].State != DeveloperProjectSetupStepState.Admitted ||
                checkpoint.Observations.Skip(1).Any(value => value.State != DeveloperProjectSetupStepState.NotStarted) ||
                checkpoint.Observations.Any(value => value.OriginalReceiptReference is not null || value.OriginalOutcomeDigest is not null))
                throw new UnauthorizedAccessException("No exact unresolved root-folder admission could be read.");
            var historical = checkpoint.Intent;
            if (historical.OriginalActor.ActorId != freshBinding.Actor.ActorId ||
                historical.OriginalActor.ProfileId != freshBinding.Actor.ProfileId ||
                historical.OriginalActor.AccountId is not null || historical.OriginalActor.OrganisationId is not null ||
                historical.OriginalFilesStoreId != current.FilesStoreId ||
                historical.OriginalFilesConfigurationDigest != current.FilesConfigurationDigest ||
                historical.OriginalDestinationFolderId != current.DestinationFolderId ||
                historical.OriginalDestinationFolderRevision != current.DestinationFolderRevision ||
                historical.OriginalExistingProjectRoot != current.Intent.OriginalExistingProjectRoot ||
                historical.OriginalRootIdentity != current.NativeRootIdentity)
                throw new UnauthorizedAccessException("The current Files actor, destination or native root differs from the recorded attempt.");
            return checkpoint;
        }
    }
}
