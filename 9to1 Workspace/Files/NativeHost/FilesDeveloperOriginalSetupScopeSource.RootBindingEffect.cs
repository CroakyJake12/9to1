using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSetupScopeSource : IOriginalRootBindingEffectOwner
{
    private sealed class RootBindingEffect(RootRegistrationSelection local)
    {
        internal RootRegistrationSelection Selection { get; } = local;
        internal Task<object>? Outer;
        internal FilesWorkspaceDirectoryResolver.OriginalRootBindingStageOutcome? Stage;
    }
    private readonly Dictionary<Guid, RootBindingEffect> _rootBindingEffects = [];

    Task<object> IOriginalRootBindingEffectOwner.StageOriginalRootBindingAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection, DeveloperProjectOriginalRootRegistrationObservation root,
        OriginalRootBindingReviewObservation planned, HomeOriginalRootBindingCommitEntry heldHome, CancellationToken token)
    {
        DemandOriginalRootFolderCommitCurrent(selection, root);
        var local = (RootRegistrationSelection)selection;
        var intent = root.Intent;
        var originalStep = intent.Steps[2];
        if (!ReferenceEquals(planned.SameIntent, intent) || planned.CurrentRootIdentity != root.NativeRootIdentity ||
            planned.NativeRootObservation.OriginalReceiptReference != root.RootReadReference ||
            planned.NativeRootObservation.OriginalOutcomeDigest != root.RootReadDigest ||
            originalStep.Kind != DeveloperProjectSetupStepKind.BindRootOnlyProjectFolder)
            throw new UnauthorizedAccessException("The exact original root binding step and native observation are required.");
        var owned = new RootBindingEffect(local);
        return owned.Outer = Start<object>(async sources =>
        {
            if (!await sources.Observe(() => heldHome.IsCurrentForAsync(selection, root, planned, token).AsTask()).ConfigureAwait(false))
                throw new UnauthorizedAccessException("No original held Home binding entry owns this Files operation.");
            DemandOriginalRootFolderCommitCurrent(selection, root);
            OriginalRootFolderEffect folder;
            lock (_gate)
            {
                if (_retiring || _rootBindingEffects.Count >= 128 || !_rootFolderEffects.TryGetValue(intent.SetupId, out var original) ||
                    !ReferenceEquals(original.Selection, selection) || !_rootBindingEffects.TryAdd(intent.SetupId, owned))
                    throw new UnauthorizedAccessException("The original staged bind is unavailable or already attempted.");
                folder = original;
            }
            if (folder.ProviderTask is not { IsCompletedSuccessfully: true } actual || folder.Result is not
                { Value: { ResultRevisionId: { } revision } value } result || value.Id.Value != planned.FolderOperationId ||
                revision.Value != planned.FolderRevision)
                throw new UnauthorizedAccessException("The exact originally committed folder and approved revision are required.");
            var workspace = local.Destination.Workspace;
            var provider = workspace.Provider;
            var nested = new RootOnlyStagedDirectoryBinding(intent.SetupId, originalStep.StepId, intent.ProjectId,
                Guid.Parse(intent.OriginalActor.ProfileId), intent.OriginalFilesStoreId, workspace.Configuration.LocationId,
                new(intent.ProjectFolderId), revision, value.Id, intent.OriginalExistingProjectRoot!,
                root.NativeRootIdentity.Algorithm, root.NativeRootIdentity.Sha256);
            var guard = new FilesCommitAuthorityGuard(intent.OriginalActor.ActorId, ct =>
                new ValueTask<bool>(sources.Observe(() => heldHome.IsCurrentForAsync(selection, root, planned, ct).AsTask())));
            DurableDriveProvider.OriginalFolderBindingPin? acquired = null;
            var errors = new List<Exception>();
            try
            {
                await sources.ObserveProduct(() => provider.AcquireOriginalFolderBindingPinAsync(actual, result,
                    sources.OriginalSynchronousScope, sources.RetainOriginalTask, token), product => acquired = product).ConfigureAwait(false);
                var pin = acquired ?? throw new UnauthorizedAccessException("The actual original Drive binding pin was not retained.");
                owned.Stage = await sources.Observe(() => workspace.Directories.StageOriginalRootBindingAsync(nested, provider,
                    pin, guard, NativeRootCurrent, sources.OriginalSynchronousScope, sources.RetainOriginalTask, token))
                    .ConfigureAwait(false);
            }
            catch (Exception cause) { Add(errors, cause); }
            finally
            {
                if (acquired is not null)
                    try { await sources.ObserveVoid(() => acquired.DisposeAsync().AsTask()).ConfigureAwait(false); }
                    catch (Exception cause) { Add(errors, cause); }
            }
            if (errors.Count != 0) throw new AggregateException("The exact staged binding or retained folder pin requires inspection.", errors);
            return owned;

            bool NativeRootCurrent()
            {
                DemandOriginalRootFolderCommitCurrent(selection, root);
                return true;
            }
        });
    }

    Task<DeveloperProjectOriginalStepOutcomeObservation> IOriginalRootBindingEffectOwner.VerifyOriginalRootBindingAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection, Task<object> originalTask, object originalResult,
        CancellationToken token) => Start(async sources =>
    {
        if (originalResult is not RootBindingEffect actual || !ReferenceEquals(actual.Selection, selection) ||
            !ReferenceEquals(actual.Outer, originalTask) || !originalTask.IsCompletedSuccessfully ||
            !ReferenceEquals(originalTask.Result, actual) || actual.Stage is not { } staged)
            throw new UnauthorizedAccessException("The exact retained native binding Task and actual Files stage outcome are required.");
        var local = actual.Selection;
        lock (_gate)
            if (_retiring || !_rootBindingEffects.TryGetValue(local.Observation.Intent.SetupId, out var owned) || !ReferenceEquals(owned, actual))
                throw new UnauthorizedAccessException("The original native root binding owner has retired or lost its effect.");
        DemandOriginalRootFolderCommitCurrent(selection, local.Observation);
        await sources.ObserveVoid(() => local.Destination.Workspace.Directories.VerifyOriginalRootBindingStageAsync(staged,
            sources.OriginalSynchronousScope, sources.RetainOriginalTask, token)).ConfigureAwait(false);
        DemandOriginalRootFolderCommitCurrent(selection, local.Observation);
        return new DeveloperProjectOriginalStepOutcomeObservation("dev-original-root-binding:" + staged.Row.BindingStepId.ToString("N"),
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(staged.Row))).ToLowerInvariant());
    });
}
