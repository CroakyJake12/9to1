using System.Security.Cryptography;
using Haven.Application;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

public sealed record DeveloperRunConfigurationEditObservation(DeveloperOperationResult<DeveloperRunConfigurationEditResult>? OriginalStoreResult,
    IReadOnlyList<Exception> OriginalErrors);

internal sealed record DeveloperGitEnrollmentObservation(DeveloperOperationResult<DeveloperGitEnrollmentEditResult>? OriginalStoreResult,
    IReadOnlyList<Exception> OriginalErrors);

public sealed record DeveloperBuildStageEditObservation(DeveloperOperationResult<DeveloperBuildStageEditResult>? OriginalStoreResult,
    IReadOnlyList<Exception> OriginalErrors);

public sealed partial class DeveloperManualSourceReadOwner
{
    public async Task<DeveloperRunConfigurationEditObservation> SaveReviewedRunConfigurationAsync(
        FileDeveloperWorkspaceStore store, FilesDeveloperOriginalCurrentProjectExecutionBridge? execution,
        IProviderSecretStore keys, IAppPaths paths, DeveloperResolvedProject project,
        DeveloperRunConfigurationEditReview reviewed, long expectedRecoveryGeneration,
        Action<Action> originalCallerCallback, CancellationToken token)
    {
        var original = await SaveReviewedMetadataAsync<DeveloperRunConfigurationEditResult>(store, execution, keys, paths, project, new RunMetadataDeclaration(reviewed),
            expectedRecoveryGeneration, originalCallerCallback, token).ConfigureAwait(false);
        return new(original.Result, original.Errors);
    }
    public async Task<DeveloperBuildStageEditObservation> SaveReviewedBuildStageAsync(
        FileDeveloperWorkspaceStore store, FilesDeveloperOriginalCurrentProjectExecutionBridge? execution,
        IProviderSecretStore keys, IAppPaths paths, DeveloperResolvedProject project,
        DeveloperBuildStageEditReview reviewed, long expectedRecoveryGeneration,
        Action<Action> originalCallerCallback, CancellationToken token)
    {
        var original = await SaveReviewedMetadataAsync<DeveloperBuildStageEditResult>(store, execution, keys, paths, project, new BuildStageMetadataDeclaration(reviewed),
            expectedRecoveryGeneration, originalCallerCallback, token).ConfigureAwait(false);
        return new(original.Result, original.Errors);
    }
    /// <summary>Normal hosting entry for a deliberately selected, already registered
    /// Build project. Observes Git through Home's process approval, then requests a
    /// separate metadata-only Home approval. No automatic checkout or path discovery.</summary>
    internal async Task<DeveloperGitEnrollmentObservation?> ReviewOriginalRegisteredGitEnrollmentAsync(
        FileDeveloperWorkspaceStore store, FilesDeveloperOriginalCurrentProjectExecutionBridge? execution,
        IProviderSecretStore keys, IAppPaths paths, DeveloperResolvedProject project,
        DeveloperManualProjectProcessOwner gitOwner, HomeDeveloperGitEnrollmentReview homeReview,
        long expectedRecoveryGeneration, Func<string, CancellationToken, Task<bool>> presentMetadataReview,
        Action<Action> originalCallerCallback, CancellationToken token)
    {
        var configuration = await files.GetConfigurationAsync(token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The original configured Files workspace is unavailable.");
        var inspected = await gitOwner.PrepareOriginalGitEnrollmentAsync(project, configuration.StoreId,
            originalCallerCallback, token).ConfigureAwait(false);
        if (inspected is null) return null;
        var selection = await SelectRegisteredAsync(project, token).ConfigureAwait(false);
        DeveloperGitEnrollmentObservation? observation = null;
        var published = await homeReview.ReviewAndPublishAsync(inspected, selection, presentMetadataReview, async (entry, ct) =>
        {
            observation = await SaveOriginalReviewedGitEnrollmentAsync(store, execution, keys, paths, project,
                gitOwner, inspected, expectedRecoveryGeneration, entry, originalCallerCallback, ct).ConfigureAwait(false);
            if (observation.OriginalErrors.Count != 0) throw new AggregateException(observation.OriginalErrors);
            if (observation.OriginalStoreResult is not { Succeeded: true })
                throw new IOException("The exact original Git repository link was not published.");
        }, token).ConfigureAwait(false);
        return published ? observation : null;
    }

    /// <summary>Write one previously reviewed Git association to the actual Build
    /// metadata store; the coordinating host must demand its separately scoped approval.
    /// Neither the inspection nor this metadata update grants physical source writes.</summary>
    internal async Task<DeveloperGitEnrollmentObservation> SaveOriginalReviewedGitEnrollmentAsync(
        FileDeveloperWorkspaceStore store, FilesDeveloperOriginalCurrentProjectExecutionBridge? execution,
        IProviderSecretStore keys, IAppPaths paths, DeveloperResolvedProject project,
        DeveloperManualProjectProcessOwner gitOwner, DeveloperGitEnrollmentReview reviewed, long expectedRecoveryGeneration,
        HomeDeveloperGitEnrollmentReview.OriginalCommit scopedApproval,
        Action<Action> originalCallerCallback, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(gitOwner);
        ArgumentNullException.ThrowIfNull(scopedApproval);
        var result = await SaveReviewedMetadataAsync<DeveloperGitEnrollmentEditResult>(store, execution, keys, paths, project,
            new GitEnrollmentDeclaration(reviewed, scopedApproval), expectedRecoveryGeneration, originalCallerCallback, token,
            async current =>
            {
                var configured = await files.GetConfigurationAsync(current).ConfigureAwait(false);
                gitOwner.DemandOriginalGitEnrollment(reviewed, project, configured?.StoreId ?? Guid.Empty);
                await scopedApproval.DemandCurrentAsync(reviewed, current).ConfigureAwait(false);
            }).ConfigureAwait(false);
        return new(result.Result, result.Errors);
    }

    private sealed record OriginalMetadataEdit<T>(DeveloperOperationResult<T>? Result, IReadOnlyList<Exception> Errors) where T : class;
    private abstract class MetadataDeclaration<T> where T : class
    {
        internal abstract bool IsCurrent(DeveloperResolvedProject project);
        internal abstract Task<DeveloperOperationResult<T>> SaveAsync(FileDeveloperWorkspaceStore store, DeveloperResolvedProject project,
            DeveloperDraftRecoveryScope scope, long expectedGeneration, Func<CancellationToken, Task<byte[]>> readKey,
            Func<CancellationToken, Task> revalidate, CancellationToken token);
    }
    private sealed class RunMetadataDeclaration(DeveloperRunConfigurationEditReview value) : MetadataDeclaration<DeveloperRunConfigurationEditResult>
    {
        internal override bool IsCurrent(DeveloperResolvedProject project) => DeveloperRunConfigurationEdit.IsCurrent(project, value);
        internal override Task<DeveloperOperationResult<DeveloperRunConfigurationEditResult>> SaveAsync(FileDeveloperWorkspaceStore store,
            DeveloperResolvedProject project, DeveloperDraftRecoveryScope scope, long expectedGeneration, Func<CancellationToken, Task<byte[]>> readKey,
            Func<CancellationToken, Task> revalidate, CancellationToken token) =>
            store.SaveReviewedRunConfigurationAsync(project, value, scope, expectedGeneration, readKey, revalidate, token);
    }
    private sealed class BuildStageMetadataDeclaration(DeveloperBuildStageEditReview value) : MetadataDeclaration<DeveloperBuildStageEditResult>
    {
        internal override bool IsCurrent(DeveloperResolvedProject project) => DeveloperBuildStageEdit.IsCurrent(project, value);
        internal override Task<DeveloperOperationResult<DeveloperBuildStageEditResult>> SaveAsync(FileDeveloperWorkspaceStore store,
            DeveloperResolvedProject project, DeveloperDraftRecoveryScope scope, long expectedGeneration, Func<CancellationToken, Task<byte[]>> readKey,
            Func<CancellationToken, Task> revalidate, CancellationToken token) =>
            store.SaveReviewedBuildStageAsync(project, value, scope, expectedGeneration, readKey, revalidate, token);
    }

    private sealed class GitEnrollmentDeclaration(DeveloperGitEnrollmentReview value, HomeDeveloperGitEnrollmentReview.OriginalCommit receipt) : MetadataDeclaration<DeveloperGitEnrollmentEditResult>
    {
        internal override bool IsCurrent(DeveloperResolvedProject project) => value.Matches(project);
        internal override Task<DeveloperOperationResult<DeveloperGitEnrollmentEditResult>> SaveAsync(FileDeveloperWorkspaceStore store,
            DeveloperResolvedProject project, DeveloperDraftRecoveryScope scope, long expectedGeneration,
            Func<CancellationToken, Task<byte[]>> readKey, Func<CancellationToken, Task> revalidate, CancellationToken token) =>
            store.SaveReviewedGitEnrollmentAsync(project, value, scope, expectedGeneration, readKey, (_, ct) => revalidate(ct), (rename, ct) => receipt.PublishFinalAsync(value, rename, ct), token);
    }

    /// <summary>Deliberate canonical declaration update after genuine registered Home READ.
    /// The SAME source/store/profile/key owner and reciprocal manual/Task start exclusion remain
    /// in custody through atomic metadata/recovery migration. No source or process is written.</summary>
    private async Task<OriginalMetadataEdit<T>> SaveReviewedMetadataAsync<T>(
        FileDeveloperWorkspaceStore store, FilesDeveloperOriginalCurrentProjectExecutionBridge? execution,
        IProviderSecretStore keys, IAppPaths paths, DeveloperResolvedProject project,
        MetadataDeclaration<T> reviewed, long expectedRecoveryGeneration,
        Action<Action> originalCallerCallback, CancellationToken token,
        Func<CancellationToken, Task>? demandRegisteredGitApproval = null) where T : class
    {
        var sources = new CloudflareOriginalTaskLedger(); sources.BindOriginalOwner(sources);
        sources.BindOriginalCallerCallback(originalCallerCallback);
        IDisposable? manualReservation = null, taskReservation = null;
        ManualReadLease? lease = null;
        IDeveloperProjectOriginalReadAdmission? metadataOnlyRead = null;
        var retainedKeys = new List<byte[]>();
        DeveloperOperationResult<T>? result = null;
        try
        {
            await sources.RunToOriginalSettlementAsync(async () =>
            {
                DemandOriginalRecoveryKeys(keys, paths);
                if (!reviewed.IsCurrent(project))
                    throw new UnauthorizedAccessException("The exact reviewed project declaration changed before source admission.");
                IDeveloperProjectOriginalReadSelection selection;
                if (demandRegisteredGitApproval is { } approval)
                {
                    // Only the original registered Git association may use this bounded
                    // metadata-only lease; console/target declarations keep their existing path.
                    await sources.AwaitAsync(sources.Invoke(() => approval(token))).ConfigureAwait(false);
                    selection = await sources.AwaitAsync(sources.Invoke(() => SelectRegisteredAsync(project, token))).ConfigureAwait(false);
                    metadataOnlyRead = await sources.CaptureOriginalAcquisitionAsync(() => reads.AcquireOriginalAsync(selection, token),
                        actual => metadataOnlyRead = actual).ConfigureAwait(false);
                }
                else
                {
                    lease = await sources.CaptureOriginalAcquisitionAsync(() => AcquireAsync(project, token), actual => lease = actual).ConfigureAwait(false);
                    selection = lease.Selection;
                }

                var profile = sources.Invoke(() => DemandEditorSessionStore(store, selection));
                var scope = new DeveloperDraftRecoveryScope(profile, Guid.Empty, Guid.Empty, Guid.Empty, IsManual: true);
                var actor = sources.Invoke(() => selections.GetOriginalRegisteredDescriptor(selection).OriginalActor);
                if (metadataOnlyRead is { } registration)
                    _ = await sources.CaptureOriginalAcquisitionAsync(() =>
                        selections.AcquireOriginalRegistrationMetadataUpdateAsync(selection, registration, actor, token),
                        actual => manualReservation = actual).ConfigureAwait(false);
                else
                    _ = sources.Invoke(() => manualReservation = selections.AcquireOriginalManualMetadataUpdate(selection, lease!.Capture, actor));
                if (execution is not null) _ = sources.Invoke(() => taskReservation = execution.AcquireOriginalEditorSessionUpdate(project.Reference.WorkspaceId, actor));
                if (metadataOnlyRead is { } originalRegistration)
                {
                    await sources.AwaitAsync(sources.Invoke(() => originalRegistration.RevalidateOriginalAsync(token))).ConfigureAwait(false);
                    await sources.ObserveOriginalCloseAsync(originalRegistration.DisposeAsync).ConfigureAwait(false); metadataOnlyRead = null;
                }
                else
                {
                    await sources.AwaitAsync(sources.Invoke(() => lease!.Admission.RevalidateOriginalAsync(token))).ConfigureAwait(false);
                    await sources.ObserveOriginalCloseAsync(lease!.DisposeAsync).ConfigureAwait(false); lease = null;
                }
                async Task DemandCurrentAsync(CancellationToken ct)
                {
                    await sources.AwaitAsync(sources.Invoke(() => selections.RevalidateOriginalAsync(selection, actor, ct))).ConfigureAwait(false);
                    if (demandRegisteredGitApproval is { } scoped)
                        await sources.AwaitAsync(sources.Invoke(() => scoped(ct))).ConfigureAwait(false);
                }
                // Close the actual metadata witness READ before its inode changes. Retain both
                // exclusion reservations through key custody, all CAS checks and atomic rename.
                var saved = await sources.CaptureOriginalAcquisitionAsync(() => reviewed.SaveAsync(store, project, scope,
                    expectedRecoveryGeneration, async ct =>
                    {
                        await DemandCurrentAsync(ct).ConfigureAwait(false);
                        var key = await sources.CaptureOriginalAcquisitionAsync(() => ReadRecoveryKeyAsync(keys, profile,
                            project.Reference.WorkspaceId, required: true, ct), actual => retainedKeys.Add(actual)).ConfigureAwait(false);
                        return key;
                    }, DemandCurrentAsync, token),
                    actual => result = actual).ConfigureAwait(false);
                return saved;
            }).ConfigureAwait(false);
        }
        catch (Exception error) { sources.Retain(error); }
        finally
        {
            if (lease is not null)
                try { await sources.ObserveOriginalCloseAsync(lease.DisposeAsync).ConfigureAwait(false); } catch (Exception error) { sources.Retain(error); }
            if (metadataOnlyRead is not null)
                try { await sources.ObserveOriginalCloseAsync(metadataOnlyRead.DisposeAsync).ConfigureAwait(false); } catch (Exception error) { sources.Retain(error); }
            // Independent releases even after a saved metadata result. A later close fault does
            // not authorize replay; the page must inspect the canonical revision before retrying.
            foreach (var reservation in new[] { taskReservation, manualReservation })
                if (reservation is not null)
                    try { sources.Invoke(() => { reservation.Dispose(); return true; }); } catch (Exception error) { sources.Retain(error); }
            foreach (var key in retainedKeys) CryptographicOperations.ZeroMemory(key);
            await sources.ObserveAllOriginalTasksAsync().ConfigureAwait(false);
        }
        return new(result, Array.AsReadOnly(sources.OriginalErrors.ToArray()));
    }
}
