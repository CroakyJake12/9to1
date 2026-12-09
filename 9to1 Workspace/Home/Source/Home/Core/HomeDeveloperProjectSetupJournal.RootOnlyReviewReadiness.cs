using System.Collections.Immutable;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Home.Core;

public sealed partial class HomeDeveloperProjectSetupJournal
{
    internal bool IsBoundToRootOnlyHome(FileHomeCoreStateStore sameStore, HomeLocalProfileIdentity sameProfiles) =>
        ReferenceEquals(store, sameStore) && ReferenceEquals(_profileAuthority, sameProfiles) &&
        sameProfiles.IsBoundToStore(sameStore);

    private HomeDeveloperRootOnlyRegistrationReview? _rootOnlyReadinessOwner;
    private readonly Dictionary<Guid, RootOnlyReviewPreparation> _rootOnlyReviewPreparations = [];

    // Inert, in-process readiness only. It cannot be supplied to AdmitOriginalStepAsync
    // or used to publish a request or effect. A separate operation can record it as not started.
    internal sealed class RootOnlyReviewPreparation(HomeDeveloperProjectSetupJournal owner,
        HomeDeveloperRootOnlyRegistrationReview.Binding binding)
    {
        internal HomeDeveloperProjectSetupJournal Owner { get; } = owner;
        internal HomeDeveloperRootOnlyRegistrationReview.Binding Binding { get; } = binding;
        internal DeveloperProjectSetupIntent Intent => Binding.Observation.Intent;
    }

    // Explicit isolated composition only. The production graph does not call this until
    // exact Files currentness/step gates, durable preparation, and recovery are implemented.
    internal void BindRootOnlyReviewReadinessOwner(HomeDeveloperRootOnlyRegistrationReview owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (!_profileAuthority.IsBoundToStore(store) || !owner.IsBoundToProfiles(_profileAuthority))
            throw new UnauthorizedAccessException("The root-only review requires the same configured local Home store and profile authority.");
        lock (_gate)
        {
            if (_retiring) throw new ObjectDisposedException(nameof(HomeDeveloperProjectSetupJournal));
            if (_rootOnlyReadinessOwner is not null && !ReferenceEquals(_rootOnlyReadinessOwner, owner))
                throw new UnauthorizedAccessException("The original root-only review owner cannot be replaced.");
            _rootOnlyReadinessOwner = owner;
        }
    }

    internal Task<RootOnlyReviewPreparation> PrepareOriginalRootOnlyReviewReadinessAsync(
        HomeDeveloperRootOnlyRegistrationReview.Binding binding, CloudflareOriginalTaskLedger enclosingOriginal,
        CancellationToken token) => Run(async original =>
    {
        ArgumentNullException.ThrowIfNull(binding);
        var review = DemandRootOnlyReadinessOwner(binding);
        await Await(original, () => review.ValidateOriginalAsync(enclosingOriginal, binding, token)).ConfigureAwait(false);
        var intent = binding.Observation.Intent;
        // Once per original selection and setup ID, within the actual configured owners.
        // Never remove a reservation on a fault or unknown result.
        await DemandNoPersistedRootOnlyPreparationAsync(original, intent, token).ConfigureAwait(false);
        await Await(original, () => review.ValidateOriginalAsync(enclosingOriginal, binding, token)).ConfigureAwait(false);
        await RequireActorAsync(original, intent.OriginalActor, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_retiring) throw new ObjectDisposedException(nameof(HomeDeveloperProjectSetupJournal));
            if (!_reservedPreparations.Add(intent.SetupId))
                throw new InvalidOperationException("The same original root setup is already reserved; do not reprepare or mint replacement IDs.");
            if (_reservedPreparations.Count > 128)
                throw _capacityFault ??= new InvalidOperationException("Dev setup custody reached its finite 128-original runtime limit.");
            review.ReserveOriginalRootOnlyJournalPreparation(enclosingOriginal, binding);
            var prepared = new RootOnlyReviewPreparation(this, binding);
            _rootOnlyReviewPreparations.Add(intent.SetupId, prepared);
            return prepared;
        }
    });

    internal Task ValidateOriginalRootOnlyReviewReadinessAsync(RootOnlyReviewPreparation preparation,
        CloudflareOriginalTaskLedger enclosingOriginal, CancellationToken token) => Run(async original =>
    {
        ArgumentNullException.ThrowIfNull(preparation);
        DemandIssuedRootOnlyPreparation(preparation);
        var binding = preparation.Binding;
        var review = DemandRootOnlyReadinessOwner(binding);
        await Await(original, () => review.ValidateOriginalAsync(enclosingOriginal, binding, token)).ConfigureAwait(false);
        await DemandNoPersistedRootOnlyPreparationAsync(original, preparation.Intent, token).ConfigureAwait(false);
        await Await(original, () => review.ValidateOriginalAsync(enclosingOriginal, binding, token)).ConfigureAwait(false);
        await RequireActorAsync(original, preparation.Intent.OriginalActor, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        DemandIssuedRootOnlyPreparation(preparation);
        return true;
    });

    /// <summary>Records the once-issued attempt before any effects exist. The existing
    /// ReadCheckpointAsync can recover this historical metadata; neither method issues a
    /// Prepared, approval, step admission or retry. An uncertain write is never replayed.</summary>
    internal Task<DeveloperProjectSetupCheckpoint> RecordOriginalRootOnlyAttemptAsync(
        RootOnlyReviewPreparation preparation, CloudflareOriginalTaskLedger enclosingOriginal,
        CancellationToken token) => Run(async original =>
    {
        DemandIssuedRootOnlyPreparation(preparation);
        var binding = preparation.Binding;
        var review = DemandRootOnlyReadinessOwner(binding);
        var intent = preparation.Intent;
        if (intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly)
            throw new UnauthorizedAccessException("Only the original root-only setup may enter this journal path.");

        await Await(original, () => review.ValidateOriginalAsync(enclosingOriginal, binding, token)).ConfigureAwait(false);
        await RequireActorAsync(original, intent.OriginalActor, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        // Only the exact validated enclosing original can reserve a write. Keep the
        // reservation on an uncertain outcome. Across journal lifetimes the original
        // record ID is reserved by create-only storage, never re-prepared.
        lock (_gate)
        {
            DemandIssuedRootOnlyPreparation(preparation);
            if (!_rootOnlyDurableAttempts.Add(intent.SetupId))
                throw new InvalidOperationException("This root setup was already recorded or attempted. Inspect the same setup ID.");
        }
        var id = RecordId(intent.OriginalActor, intent.SetupId);
        var checkpoint = new DeveloperProjectSetupCheckpoint(intent, 1, intent.Steps.Select(step =>
            new DeveloperProjectSetupStepObservation(step.StepId, DeveloperProjectSetupStepState.NotStarted,
                null, null, null)).ToImmutableArray());
        var payload = JsonSerializer.SerializeToElement(checkpoint);
        if (!DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(payload))
            throw new InvalidDataException("The recorded attempt must use the exact root-only checkpoint schema.");
        var record = new HomeCoreStateRecord(id, RecordType, 1, HomeDataScope.DeviceLocal,
            HomeRecordAuthority.LocalCanonical, checkpoint.Revision, payload);
        var write = await Await(original, () => store.WriteGuardedAsync(record, 0, intent.OriginalActor,
            new RootOnlyAttemptGuard(this, original, preparation, id), token)).ConfigureAwait(false);
        if (!write.IsSuccess) throw new StorageFailure(write.Failure!);
        var acknowledged = Decode(write.State!.Records.Single(value => value.RecordId == id));
        if (JsonSerializer.Serialize(acknowledged) != payload.GetRawText())
            throw new InvalidDataException("The acknowledged root-only attempt differs from the exact no-start checkpoint.");

        // The write records history, not continuing identity authority. Re-observation
        // failure after it must leave the exact historical record for inspection.
        await Await(original, () => review.ValidateOriginalAsync(enclosingOriginal, binding, token)).ConfigureAwait(false);
        await RequireActorAsync(original, intent.OriginalActor, token).ConfigureAwait(false);
        return acknowledged;
    });

    // Authentic first-step review preflight only. Holding or recovering the row
    // cannot invoke any old journal step, create a Home claim, or run Files.
    internal Task ValidateRecordedRootFolderReviewAsync(RootOnlyReviewPreparation preparation,
        CloudflareOriginalTaskLedger enclosingOriginal, DeveloperProjectSetupStep step,
        CancellationToken token) => Run(async original =>
    {
        DemandIssuedRootOnlyPreparation(preparation);
        var intent = preparation.Intent;
        if (intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly ||
            !ReferenceEquals(intent.Steps[0], step) || step.Kind != DeveloperProjectSetupStepKind.RecordRootOnlyProjectFolder ||
            step.FolderId != intent.ProjectFolderId)
            throw new UnauthorizedAccessException("Only the same original first root-folder step can be reviewed.");
        var binding = preparation.Binding;
        var review = DemandRootOnlyReadinessOwner(binding);
        await Await(original, () => review.ValidateOriginalAsync(enclosingOriginal, binding, token)).ConfigureAwait(false);
        await RequireActorAsync(original, intent.OriginalActor, token).ConfigureAwait(false);
        var read = await Await(original, () => store.ReadAsync(token)).ConfigureAwait(false);
        if (!read.IsSuccess) throw new StorageFailure(read.Failure!);
        var record = read.State!.Records.SingleOrDefault(value => value.RecordId == RecordId(intent.OriginalActor, intent.SetupId))
            ?? throw new UnauthorizedAccessException("Record the original root-only attempt before requesting this step.");
        var checkpoint = Decode(record);
        if (checkpoint.Revision != 1 || checkpoint.Intent.Digest() != intent.Digest() ||
            checkpoint.Observations.Any(value => value.State != DeveloperProjectSetupStepState.NotStarted))
            throw new UnauthorizedAccessException("The exact root-only attempt is not in its original no-effect state.");
        await Await(original, () => review.ValidateOriginalAsync(enclosingOriginal, binding, token)).ConfigureAwait(false);
        await RequireActorAsync(original, intent.OriginalActor, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return true;
    });

    private readonly HashSet<Guid> _rootOnlyDurableAttempts = [];

    private sealed class RootOnlyAttemptGuard(HomeDeveloperProjectSetupJournal owner, Original original,
        RootOnlyReviewPreparation preparation, string id) : IHomeStateCommitActorGuard
    {
        public async ValueTask<bool> CheckAsync(HomeCoreStoredState state, AuthenticatedResourceActor expectedActor,
            HomeStateCommitPhase phase, CancellationToken token)
        {
            var actor = preparation.Intent.OriginalActor;
            if (actor != expectedActor || state.Records.Any(record => record.RecordId == id)) return false;
            owner.Acquire(original, () => { owner.DemandIssuedRootOnlyPreparation(preparation); return true; });
            // Do not enter Files or attempt to mint an effect while Home holds the store gate.
            if (!await owner.Await(original, () => owner._profileAuthority.CheckAsync(state, actor, phase, token).AsTask())
                    .ConfigureAwait(false)) return false;
            return owner.Acquire(original, () => { owner.DemandIssuedRootOnlyPreparation(preparation); return true; });
        }
    }

    internal Task ValidateOriginalRootFolderInspectionBindingAsync(
        HomeDeveloperRootOnlyRegistrationReview.Binding binding, CloudflareOriginalTaskLedger freshOriginal,
        CancellationToken token) => Run(async original =>
    {
        var review = DemandRootOnlyReadinessOwner(binding);
        await Await(original, () => review.ValidateOriginalAsync(freshOriginal, binding, token)).ConfigureAwait(false);
        await RequireActorAsync(original, binding.Actor, token).ConfigureAwait(false);
        return true;
    });

    private HomeDeveloperRootOnlyRegistrationReview DemandRootOnlyReadinessOwner(
        HomeDeveloperRootOnlyRegistrationReview.Binding binding)
    {
        lock (_gate)
        {
            if (_retiring) throw new ObjectDisposedException(nameof(HomeDeveloperProjectSetupJournal));
            if (_rootOnlyReadinessOwner is not { } owner || !ReferenceEquals(owner, binding.Issuer))
                throw new UnauthorizedAccessException("The same configured Home root-only review owner is required.");
            return owner;
        }
    }

    private void DemandIssuedRootOnlyPreparation(RootOnlyReviewPreparation preparation)
    {
        lock (_gate)
        {
            if (_retiring) throw new ObjectDisposedException(nameof(HomeDeveloperProjectSetupJournal));
            if (!ReferenceEquals(preparation.Owner, this) ||
                !_rootOnlyReviewPreparations.TryGetValue(preparation.Intent.SetupId, out var original) ||
                !ReferenceEquals(preparation, original))
                throw new UnauthorizedAccessException("The exact journal-issued root-only readiness receipt is required.");
        }
    }

    private async Task DemandNoPersistedRootOnlyPreparationAsync(Original original, DeveloperProjectSetupIntent intent,
        CancellationToken token)
    {
        var read = await Await(original, () => store.ReadAsync(token)).ConfigureAwait(false);
        if (!read.IsSuccess) throw new StorageFailure(read.Failure!);
        // Even a matching no-start record must go through a future recovery owner. Public
        // persisted shape, missing ACKs, or ambiguous observations never reissue this receipt.
        if (read.State!.Records.Any(record => record.RecordId == RecordId(intent.OriginalActor, intent.SetupId)))
            throw new InvalidOperationException("The original root setup already has a journal record and requires recovery inspection.");
    }
}
