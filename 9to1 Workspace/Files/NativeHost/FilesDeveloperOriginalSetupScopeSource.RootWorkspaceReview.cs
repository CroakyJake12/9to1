using Haven.Application;
using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSetupScopeSource : IOriginalRootWorkspaceEffectFenceOwner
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
    Task<object> IOriginalRootWorkspaceEffectFenceOwner.RunWithOriginalRootWorkspaceFenceAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection, DeveloperProjectOriginalRootRegistrationObservation root,
        OriginalRootWorkspaceReviewObservation staged, HomeOriginalRootWorkspaceCommitEntry home,
        Func<Func<CancellationToken, Task>, Task<object>> effect, CancellationToken token) => Start<object>(async sources =>
    {
        // Home independently re-observes the full READ before obtaining the
        // held effect lease and after releasing it. Never re-enter the Home
        // state store or a Drive observer while these original pins are held.
        if (!ReferenceEquals(staged.SameIntent, root.Intent) || staged.NativeRootIdentity != root.NativeRootIdentity)
            throw new UnauthorizedAccessException("The originally reviewed native Files root changed.");
        DemandOriginalRootFolderCommitCurrent(selection, root);
        var local = (RootRegistrationSelection)selection;
        OriginalRootFolderEffect folder;
        RootBindingEffect binding;
        lock (_gate)
        {
            if (_retiring || !_rootFolderEffects.TryGetValue(root.Intent.SetupId, out var currentFolder) ||
                !_rootBindingEffects.TryGetValue(root.Intent.SetupId, out var currentBinding) ||
                !ReferenceEquals(currentFolder.Selection, local) || !ReferenceEquals(currentBinding.Selection, local))
                throw new UnauthorizedAccessException("The original Files workspace fence retired.");
            folder = currentFolder;
            binding = currentBinding;
        }

        if (folder.ProviderTask is not { IsCompletedSuccessfully: true } originalFolder || folder.Result is not
            { Value: { ResultRevisionId: { } revision } value } originalResult || revision.Value != staged.FolderRevision ||
            binding.Stage is not { } mapping || mapping.Row.FolderRevision != revision ||
            mapping.Row.OriginalFolderOperation != value.Id)
            throw new UnauthorizedAccessException("The original exact folder revision or staged binding is unavailable.");
        var provider = local.Destination.Workspace.Provider;
        DurableDriveProvider.OriginalFolderBindingPin? retainedPin = null;
        var errors = new List<Exception>();
        object? result = null;
        try
        {
            await sources.ObserveVoid(() => home.DemandFilesCurrentAsync(selection, root, staged, token)).ConfigureAwait(false);
            await sources.ObserveProduct(() => provider.AcquireOriginalFolderBindingPinAsync(originalFolder, originalResult,
                sources.OriginalSynchronousScope, sources.RetainOriginalTask, token), pin => retainedPin = pin).ConfigureAwait(false);
            await DemandCurrent(token).ConfigureAwait(false);
            result = await sources.Observe(() => effect(DemandCurrent)).ConfigureAwait(false);
            await DemandCurrent(token).ConfigureAwait(false);
        }
        catch (Exception error) { Add(errors, error); }
        finally
        {
            if (retainedPin is not null)
                try { await sources.ObserveVoid(() => retainedPin.DisposeAsync().AsTask()).ConfigureAwait(false); }
                catch (Exception error) { Add(errors, error); }
        }
        if (errors.Count != 0) throw new AggregateException("The original Files workspace fence or effect requires inspection.", errors);
        return result ?? throw new InvalidOperationException("The original workspace fence retained no result.");

        async Task DemandCurrent(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            DemandOriginalRootFolderCommitCurrent(selection, root);
            if (retainedPin is not { } held || !held.IsHeldForStore(provider, root.FilesStoreId, value.Id,
                new(root.Intent.ProjectFolderId), revision))
                throw new UnauthorizedAccessException("The actual originally committed folder is not held.");
            await sources.ObserveVoid(() => home.DemandFilesCurrentAsync(selection, root, staged, ct)).ConfigureAwait(false);
            await sources.ObserveVoid(() => local.Destination.Workspace.Directories.VerifyOriginalRootBindingStageAsync(mapping,
                sources.OriginalSynchronousScope, sources.RetainOriginalTask, ct)).ConfigureAwait(false);
            DemandOriginalRootFolderCommitCurrent(selection, root);
            await sources.ObserveVoid(() => home.DemandFilesCurrentAsync(selection, root, staged, ct)).ConfigureAwait(false);
        }
    });
}
