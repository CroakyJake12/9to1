using Haven.Application;

namespace HavenOS.Home.Core;

public sealed partial class HomeDeveloperProjectSetupJournal
{
    private HomeDeveloperRootOnlyRegistrationReview? _rootOnlyReadinessOwner;
    private readonly Dictionary<Guid, RootOnlyReviewPreparation> _rootOnlyReviewPreparations = [];

    // Inert, in-process readiness only. It cannot be supplied to AdmitOriginalStepAsync,
    // persisted as a completed journal record, or used to publish a request or effect.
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
