using Haven.Application;
using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSetupScopeSource : IOriginalRootBindingReviewOwner
{
    Task<OriginalRootBindingReviewObservation?> IOriginalRootBindingReviewOwner.ObserveOriginalRootBindingReviewAsync(
        IDeveloperProjectOriginalRootRegistrationSelection original, DeveloperProjectOriginalRootRegistrationObservation observed,
        CancellationToken token) => Start<OriginalRootBindingReviewObservation?>(async sources =>
    {
        DemandOriginalRootFolderCommitCurrent(original, observed);
        var same = await sources.Observe(() => ObserveCurrentOriginalRootRegistrationAsync(original,
            observed.Intent.OriginalActor, token)).ConfigureAwait(false);
        if (!ReferenceEquals(same, observed))
            throw new UnauthorizedAccessException("The configured Files owner returned a different original root selection.");
        var intent = observed.Intent;
        OriginalRootFolderEffect effect;
        lock (_gate)
        {
            if (_retiring || !_rootFolderEffects.TryGetValue(intent.SetupId, out var actual) ||
                !ReferenceEquals(actual.Selection, original))
                throw new UnauthorizedAccessException("The genuine first folder operation is no longer held by Files.");
            effect = actual;
        }
        if (effect.Outer is not { IsCompletedSuccessfully: true } outer ||
            effect.ProviderTask is not { IsCompletedSuccessfully: true } raw || effect.Result?.Value is not
                { ResultRevisionId: { } revision, State: FilesOperationState.Committed } result)
            throw new UnauthorizedAccessException("The original first folder result is not available.");
        var provider = effect.Selection.Destination.Workspace.Provider;
        var inspection = await sources.Observe(() => provider.InspectOriginalDeveloperFolderAsync(intent.OriginalFilesStoreId,
            new(intent.Steps[0].StepId), new(intent.ProjectFolderId), new(intent.OriginalDestinationFolderId),
            new(Guid.Parse(intent.OriginalDestinationFolderRevision)), intent.OriginalActor.ActorId, intent.ProjectName,
            sources.OriginalSynchronousScope, sources.RetainOriginalTask, token)).ConfigureAwait(false);
        if (inspection != OriginalDeveloperFolderInspection.ExactCommitObserved) return null; // expected stale outcome; no durable effect
        var actualOutcome = await sources.Observe(() => ((IHomeOriginalRootFolderEffectOwner)this)
            .VerifyOriginalRootFolderEffectAsync(original, outer, effect, token)).ConfigureAwait(false);
        if (!ReferenceEquals(raw, effect.ProviderTask)) throw new UnauthorizedAccessException("The raw folder operation changed.");
        DemandOriginalRootFolderCommitCurrent(original, observed);
        return new OriginalRootBindingReviewObservation(intent, result.Id.Value, revision.Value, actualOutcome, observed.NativeRootIdentity,
            new(observed.RootReadReference, observed.RootReadDigest));
    });
}
