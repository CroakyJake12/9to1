using System.Collections.Immutable;
using Haven.Application;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSetupScopeSource : IDeveloperProjectOriginalRootRegistrationSelectionSource
{
    private sealed record RootRegistrationSelection(FilesDeveloperOriginalSetupScopeSource Owner, Destination Destination,
        DeveloperProjectOriginalRootRegistrationObservation Observation) : IDeveloperProjectOriginalRootRegistrationSelection;

    private readonly Dictionary<IDeveloperProjectOriginalExistingRootRead, RootRegistrationSelection> _rootRegistrations =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>Prepares only the exact root-only review selection. The caller retains the
    /// original root and Home READ until the encompassing review/drain has settled. This
    /// cannot publish the four planned effects or create a persistent registration.</summary>
    public Task<IDeveloperProjectOriginalRootRegistrationSelection> PrepareOriginalRootRegistrationSelectionAsync(
        Destination destination, IDeveloperProjectOriginalReadSelection original,
        IDeveloperProjectOriginalReadAdmission read, IDeveloperProjectOriginalExistingRootRead root,
        string projectName, CancellationToken token)
        => Start<IDeveloperProjectOriginalRootRegistrationSelection>(async sources =>
        {
            RequireDestination(destination);
            lock (_gate)
                if (_rootRegistrations.Count >= 128 || _rootRegistrations.ContainsKey(root))
                    throw new InvalidOperationException("This root-only review already exists or retained capacity is full.");
            var actor = destination.OriginalActor;
            var current = await ObserveRootRegistrationMetadataAsync(destination, original, read, root, actor, sources, token)
                .ConfigureAwait(false);
            var projectFolder = Guid.NewGuid();
            var steps = ImmutableArray.Create(
                DeveloperProjectSetupStepKind.RecordRootOnlyProjectFolder,
                DeveloperProjectSetupStepKind.ObserveRootOnlyExistingDirectory,
                DeveloperProjectSetupStepKind.BindRootOnlyProjectFolder,
                DeveloperProjectSetupStepKind.SaveRootOnlyDevWorkspace)
                .Select(kind => new DeveloperProjectSetupStep(Guid.NewGuid(), kind, FolderId: projectFolder)).ToImmutableArray();
            var intent = new DeveloperProjectSetupIntent(Guid.NewGuid(), actor, destination.OriginalStoreId,
                destination.OriginalConfigurationDigest, destination.OriginalFolderId, destination.OriginalFolderRevision,
                current.ReadReference, current.ReadDigest, Guid.NewGuid(), 0, Guid.NewGuid(), Guid.NewGuid(),
                projectFolder, projectName, [], [], steps)
            {
                Mode = DeveloperProjectSetupMode.RegisterExistingRootOnly,
                OriginalExistingProjectRoot = current.RootPath, OriginalRootIdentity = current.NativeIdentity
            };
            if (intent.Validate() is { } invalid) throw new ArgumentException(invalid, nameof(projectName));
            await DemandNoRegistrationAsync(destination, intent, sources, token).ConfigureAwait(false);
            if (await ObserveRootRegistrationMetadataAsync(destination, original, read, root, actor, sources, token)
                .ConfigureAwait(false) != current)
                throw new UnauthorizedAccessException("The genuine root or destination changed before preparing its exact review.");
            var result = new RootRegistrationSelection(this, destination, new(intent, original, read, root,
                destination.OriginalStoreId, destination.OriginalConfigurationDigest, destination.OriginalFolderId,
                destination.OriginalFolderRevision, current.ReadReference, current.ReadDigest, current.NativeIdentity));
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (_retiring || _rootRegistrations.Count >= 128 || !_rootRegistrations.TryAdd(root, result))
                    throw new UnauthorizedAccessException("The original root review owner retired or already holds this root.");
            }
            return result;
        });

    public bool IsIssuedOriginalRootRegistration(IDeveloperProjectOriginalRootRegistrationSelection sameSelection)
    {
        lock (_gate)
            return !_retiring && sameSelection is RootRegistrationSelection local && ReferenceEquals(local.Owner, this) &&
                _rootRegistrations.TryGetValue(local.Observation.RootWitness, out var active) && ReferenceEquals(local, active);
    }

    public Task<DeveloperProjectOriginalRootRegistrationObservation> ObserveCurrentOriginalRootRegistrationAsync(
        IDeveloperProjectOriginalRootRegistrationSelection sameSelection, AuthenticatedResourceActor sameActor, CancellationToken token)
        => Start(async sources =>
        {
            if (!IsIssuedOriginalRootRegistration(sameSelection) || sameSelection is not RootRegistrationSelection local ||
                sameActor != local.Destination.OriginalActor)
                throw new UnauthorizedAccessException("The actual originating Files registered-root review selection and actor are required.");
            var previous = local.Observation;
            await DemandNoRegistrationAsync(local.Destination, previous.Intent, sources, token).ConfigureAwait(false);
            var current = await ObserveRootRegistrationMetadataAsync(local.Destination, previous.ReadSelection, previous.ReadAdmission,
                previous.RootWitness, sameActor, sources, token).ConfigureAwait(false);
            if (!IsIssuedOriginalRootRegistration(local) ||
                !StringComparer.Ordinal.Equals(previous.Intent.OriginalExistingProjectRoot, current.RootPath) ||
                previous.RootReadReference != current.ReadReference || previous.RootReadDigest != current.ReadDigest ||
                previous.NativeRootIdentity != current.NativeIdentity)
                throw new UnauthorizedAccessException("The exact original root registration observation changed.");
            return previous;
        });

    // Called only while the exact commit owner holds its actual Home WRITE entry.
    // This is finite identity verification, not permission nor a fresh resource lookup.
    internal void DemandOriginalRootFolderCommitCurrent(IDeveloperProjectOriginalRootRegistrationSelection sameSelection,
        DeveloperProjectOriginalRootRegistrationObservation originalObservation)
    {
        if (!IsIssuedOriginalRootRegistration(sameSelection) || sameSelection is not RootRegistrationSelection local ||
            !ReferenceEquals(local.Observation, originalObservation) || captures is not FilesDeveloperOriginalSourceSelection files)
            throw new UnauthorizedAccessException("The exact originally validated Files setup root observation is required.");
        files.DemandOriginalRootFolderCommitCurrent(originalObservation);
    }

    private async Task<DeveloperOriginalRootRegistrationIdentityObservation> ObserveRootRegistrationMetadataAsync(
        Destination destination, IDeveloperProjectOriginalReadSelection original, IDeveloperProjectOriginalReadAdmission read,
        IDeveloperProjectOriginalExistingRootRead root, AuthenticatedResourceActor actor, FilesOriginalReadSourceScope sources,
        CancellationToken token)
    {
        await RevalidateDestination(destination, sources, token).ConfigureAwait(false);
        if (captures is not FilesDeveloperOriginalSourceSelection files)
            throw new UnauthorizedAccessException("The configured Files setup source does not own the actual root READ.");
        var result = await sources.Observe(() => files.ObserveOriginalRootRegistrationReadAsync(original, read, root, actor,
            destination.OriginalStoreId, destination.OriginalConfigurationDigest, token)).ConfigureAwait(false);
        await RevalidateDestination(destination, sources, token).ConfigureAwait(false);
        return result;
    }

    private static Task DemandNoRegistrationAsync(Destination destination, DeveloperProjectSetupIntent intent,
        FilesOriginalReadSourceScope sources, CancellationToken token)
        => sources.ObserveVoid(() => destination.Workspace.Directories.DemandOriginalRootRegistrationCandidateAsync(
            Guid.Parse(destination.OriginalActor.ProfileId), destination.Workspace.Provider, intent.OriginalExistingProjectRoot!,
            intent.ProjectId, intent.ProjectFolderId, sources.OriginalSynchronousScope, sources.RetainOriginalTask, token));
}
