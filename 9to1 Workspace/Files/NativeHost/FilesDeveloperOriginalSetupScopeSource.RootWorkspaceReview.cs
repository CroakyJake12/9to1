using Haven.Application;
using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSetupScopeSource : IOriginalRootWorkspaceReviewOwner
{
    Task<OriginalRootWorkspaceReviewObservation> IOriginalRootWorkspaceReviewOwner.ObserveOriginalRootWorkspaceReviewAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection, DeveloperProjectOriginalRootRegistrationObservation original,
        CancellationToken token) => Start(async sources =>
    {
        DemandOriginalRootFolderCommitCurrent(selection, original);
        var intent = original.Intent;
        RootBindingEffect binding;
        OriginalRootFolderEffect folder;
        lock (_gate)
        {
            if (_retiring || !_rootBindingEffects.TryGetValue(intent.SetupId, out var actualBinding) ||
                !ReferenceEquals(actualBinding.Selection, selection) ||
                !_rootFolderEffects.TryGetValue(intent.SetupId, out var actualFolder) ||
                !ReferenceEquals(actualFolder.Selection, selection))
                throw new UnauthorizedAccessException("The actual original staged binding and strict committed folder are required.");
            binding = actualBinding;
            folder = actualFolder;
        }
        if (binding.Outer is not { IsCompletedSuccessfully: true } heldBind ||
            folder.ProviderTask is not { IsCompletedSuccessfully: true } heldFolder ||
            folder.Result is not { Value: { ResultRevisionId: { } folderRevision } } folderResult ||
            captures is not FilesDeveloperOriginalSourceSelection configured)
            throw new UnauthorizedAccessException("The exact original Files folder and native binding outcomes are unavailable.");
        // The normal new-registration probe must refuse staged rows; it is not used here.
        // Use the original scoped root READ, the actual Drive result and held bind receipt.
        var fresh = await sources.Observe(() => configured.ObserveOriginalRootRegistrationReadAsync(original.ReadSelection,
            original.ReadAdmission, original.RootWitness, intent.OriginalActor, original.FilesStoreId,
            original.FilesConfigurationDigest, token)).ConfigureAwait(false);
        if (fresh.RootPath != intent.OriginalExistingProjectRoot || fresh.NativeIdentity != original.NativeRootIdentity ||
            fresh.ReadReference != original.RootReadReference || fresh.ReadDigest != original.RootReadDigest)
            throw new UnauthorizedAccessException("The actual same root READ descriptor or source scope changed.");
        await sources.ObserveVoid(() => folder.Selection.Destination.Workspace.Provider.VerifyOriginalDeveloperFolderCommitAsync(
            heldFolder, folderResult, sources.OriginalSynchronousScope, sources.RetainOriginalTask, token)).ConfigureAwait(false);
        var staged = await sources.Observe(() => ((IOriginalRootBindingEffectOwner)this)
            .VerifyOriginalRootBindingAsync(selection, heldBind, binding, token)).ConfigureAwait(false);
        DemandOriginalRootFolderCommitCurrent(selection, original);
        return new OriginalRootWorkspaceReviewObservation(intent, folderRevision.Value, fresh.NativeIdentity, staged);
    });
}
