using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSetupScopeSource : IHomeOriginalRootFolderEffectOwner
{
    private sealed class OriginalRootFolderEffect(RootRegistrationSelection local)
    {
        internal RootRegistrationSelection Selection { get; } = local;
        internal Task<object>? Outer;
        internal Task<FilesResult<FilesOperation>>? ProviderTask;
        internal FilesResult<FilesOperation>? Result;
    }

    private readonly Dictionary<Guid, OriginalRootFolderEffect> _rootFolderEffects = [];

    Task<object> IHomeOriginalRootFolderEffectOwner.RunOriginalRootFolderEffectAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection, DeveloperProjectOriginalRootRegistrationObservation observed,
        HomeOriginalRootFolderCommitEntry entry, CancellationToken token)
    {
        DemandOriginalRootFolderCommitCurrent(selection, observed);
        var local = (RootRegistrationSelection)selection;
        var intent = observed.Intent;
        var step = intent.Steps[0];
        var effect = new OriginalRootFolderEffect(local);
        return effect.Outer = Start<object>(async sources =>
        {
            token.ThrowIfCancellationRequested();
            if (!await sources.Observe(() => entry.IsCurrentForAsync(selection, observed, token).AsTask()).ConfigureAwait(false))
                throw new UnauthorizedAccessException("The actual Home folder entry does not own this selection.");
            DemandOriginalRootFolderCommitCurrent(selection, observed);
            lock (_gate)
            {
                if (_retiring || _rootFolderEffects.Count >= 128 || !_rootFolderEffects.TryAdd(intent.SetupId, effect))
                    throw new UnauthorizedAccessException("The original root folder effect is retired or already reserved.");
            }
            var destination = local.Destination;
            var parent = new HostedItemId(intent.OriginalDestinationFolderId);
            var folder = new HostedItemId(intent.ProjectFolderId);
            var revision = new FilesRevisionId(Guid.Parse(intent.OriginalDestinationFolderRevision));
            var now = DateTimeOffset.UtcNow;
            var operation = new FilesOperation(new(step.StepId), intent.OriginalActor.ActorId, folder, null, parent,
                "CreateFolder", revision, null, FilesOperationState.Pending, now, now, null, null);
            var guard = new FilesCommitAuthorityGuard(intent.OriginalActor.ActorId, async ct =>
            {
                DemandOriginalRootFolderCommitCurrent(selection, observed);
                if (!await sources.Observe(() => entry.IsCurrentForAsync(selection, observed, ct).AsTask()).ConfigureAwait(false))
                    return false;
                DemandOriginalRootFolderCommitCurrent(selection, observed);
                return true;
            });
            effect.Result = await sources.Observe(() => effect.ProviderTask =
                destination.Workspace.Provider.CreateOriginalDeveloperFolderAsync(operation, intent.ProjectName,
                    intent.OriginalFilesStoreId, [new(parent, revision)], guard, token)).ConfigureAwait(false);
            if (effect.Result is not { IsSuccess: true, Value: { State: FilesOperationState.Committed } })
                throw new InvalidOperationException("Files did not commit the exact root folder record: " + effect.Result.Error?.Code);
            return effect;
        });
    }

    Task<HomeRootFolderRecoveryObservation> IHomeOriginalRootFolderEffectOwner.InspectOriginalRootFolderEffectAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection, DeveloperProjectOriginalRootRegistrationObservation observed,
        HomeRootFolderInspectionEntry inspection, CancellationToken token) => Start(async sources =>
    {
        if (!inspection.IsCurrentFor(selection, observed))
            throw new UnauthorizedAccessException("The original Home folder-inspection entry is not current.");
        DemandOriginalRootFolderCommitCurrent(selection, observed);
        var local = (RootRegistrationSelection)selection;
        var historical = inspection.HistoricalIntent;
        var result = await sources.Observe(() => local.Destination.Workspace.Provider.InspectOriginalDeveloperFolderAsync(
            historical.OriginalFilesStoreId, new(historical.Steps[0].StepId), new(historical.ProjectFolderId),
            new(historical.OriginalDestinationFolderId), new(Guid.Parse(historical.OriginalDestinationFolderRevision)),
            historical.OriginalActor.ActorId, historical.ProjectName, sources.OriginalSynchronousScope,
            sources.RetainOriginalTask, token)).ConfigureAwait(false);
        DemandOriginalRootFolderCommitCurrent(selection, observed);
        if (!inspection.IsCurrentFor(selection, observed))
            throw new UnauthorizedAccessException("The original Home inspection retired during the durable read.");
        return result switch
        {
            OriginalDeveloperFolderInspection.NotObserved => HomeRootFolderRecoveryObservation.NotObserved,
            OriginalDeveloperFolderInspection.ExactCommitObserved => HomeRootFolderRecoveryObservation.ExactCommitObserved,
            _ => HomeRootFolderRecoveryObservation.Conflict
        };
    });

    Task<DeveloperProjectOriginalStepOutcomeObservation> IHomeOriginalRootFolderEffectOwner.VerifyOriginalRootFolderEffectAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection, Task<object> originalTask, object actualOutcome,
        CancellationToken token) => Start(async sources =>
    {
        if (actualOutcome is not OriginalRootFolderEffect effect || !ReferenceEquals(effect.Selection, selection) ||
            !ReferenceEquals(effect.Outer, originalTask) || !originalTask.IsCompletedSuccessfully ||
            !ReferenceEquals(originalTask.Result, effect) || effect.ProviderTask is not { } providerTask ||
            effect.Result is not { Value: { } result } providerResult)
            throw new UnauthorizedAccessException("An actual retained root folder operation and outcome are required.");
        var local = effect.Selection;
        var intent = local.Observation.Intent;
        lock (_gate)
            if (_retiring || !_rootFolderEffects.TryGetValue(intent.SetupId, out var issued) || !ReferenceEquals(issued, effect))
                throw new UnauthorizedAccessException("The original Files folder result is not retained by this configured owner.");
        DemandOriginalRootFolderCommitCurrent(selection, local.Observation);
        await sources.ObserveVoid(() => local.Destination.Workspace.Provider.VerifyOriginalDeveloperFolderCommitAsync(
            providerTask, providerResult, sources.OriginalSynchronousScope, sources.RetainOriginalTask, token)).ConfigureAwait(false);
        DemandOriginalRootFolderCommitCurrent(selection, local.Observation);
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(result))).ToLowerInvariant();
        return new DeveloperProjectOriginalStepOutcomeObservation("dev-original-root-folder:" + result.Id, digest);
    });
}
