using Haven.Application;
using HavenOS.Files;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Flow;

/// <summary>One original-owner byte candidate followed by the existing atomic Files commit.
/// A retained candidate is not a save acknowledgement. No direct stream or legacy grant fallback.</summary>
internal sealed class FlowFilesArtifactBridge(FlowOriginalFileFactory factory)
{
    internal async Task<FilesResult<FilesRevision>> CommitAsync(FlowHomeFileIntent intent,
        HomeResourceExecutionCapability capability, CloudflareOriginalTaskLedger originals,
        Action<Action> source, Func<bool> alive, Action commitAttempted, Action<FlowOriginalFileCommit> captureCommit,
        CancellationToken token)
    {
        FilesOriginalArtifactFile? candidate = null;
        FilesWorkspaceDirectoryResolver.FilesOriginalBindingCommitLease? mapping = null;
        HomeClaimedResourceCommitFence? fence = null;
        FilesResult<FilesRevision>? result = null; Exception? failure = null;
        try
        {
            await factory.RequireCurrentAsync(intent.Workspace, originals, source, alive, token).ConfigureAwait(false);
            if (await FlowOriginalFileFactory.ResolveBindingAsync(intent.Workspace, originals, token).ConfigureAwait(false) != intent.Binding)
                throw new UnauthorizedAccessException("The reviewed Flow destination binding changed.");
            await originals.CaptureOriginalAcquisitionAsync(() => FilesOriginalArtifactFile.WriteAsync(
                intent.Binding.DirectoryPath, intent.RelativeContentReference, intent.CapturedBytes, token), value => candidate = value).ConfigureAwait(false);
            originals.Invoke(() => { candidate!.DemandUnchanged(intent.SizeBytes); return true; });
            await originals.CaptureOriginalAcquisitionAsync(() => factory.Authority.CaptureOriginalArtifactCommitFenceAsync(
                intent.Workspace, factory.Home.Broker, capability, alive, source, task => originals.Track(task),
                value => fence = value, token), value => fence = value).ConfigureAwait(false);
            await originals.CaptureOriginalAcquisitionAsync(() => intent.Workspace.Directories.AcquireOriginalBindingCommitLeaseAsync(
                intent.Binding, intent.Workspace.Provider, token), value => mapping = value).ConfigureAwait(false);
            if (mapping is null || !mapping.IsHeld || fence is null || !alive())
                throw new UnauthorizedAccessException("The original Flow mapping or claimed Home fence retired.");
            var guard = new FilesCommitAuthorityGuard(intent.Workspace.Actor.ActorId, async ct =>
            {
                candidate!.DemandUnchanged(intent.SizeBytes);
                if (!mapping.IsHeld || !alive() || !await fence.ValidateAsync(ct).ConfigureAwait(false)) return false;
                // The Home/profile fence awaits. Re-observe the retained physical candidate
                // after it returns; this does not claim Linux namespace exclusion.
                candidate.DemandUnchanged(intent.SizeBytes);
                return mapping.IsHeld && alive();
            });
            var commit = new FilesOwningAppRevisionCommit(intent.FileId, "flow", intent.RevisionId.ToString("D"),
                intent.Workspace.Actor.ActorId, intent.PreparedAt, intent.SizeBytes, intent.ContentHash,
                intent.RelativeContentReference, intent.ExpectedFile?.Metadata.CurrentRevisionId);
            var guards = intent.IsCreate
                ? new[] { new FilesItemRevisionPrecondition(intent.Binding.FolderId, new FilesRevisionId(Guid.Parse(intent.WriteContext.OriginalScope.Revision))) }
                : new[] { new FilesItemRevisionPrecondition(intent.FileId, intent.ExpectedFile!.Metadata.CurrentRevisionId) };
            await originals.CaptureOriginalAcquisitionAsync(() =>
            {
                // Publish once-attempted state BEFORE the actual provider invocation. Losing its
                // acknowledgement can only enter observation/recovery, never another submission.
                commitAttempted();
                return intent.IsCreate
                    ? intent.Workspace.Provider.CommitCreatedArtifactAsync(new("flow", intent.ArtifactId.ToString("D"),
                        intent.FileId, intent.Binding.FolderId, nameof(FilesArtifactType.Flow), intent.ProposedArtifact.Title),
                        commit, guards, intent.StoreId, guard, token)
                    : intent.Workspace.Provider.CommitDurableRevisionAsync(commit, guards, intent.StoreId, guard, token);
            }, actual =>
            {
                result = actual;
                if (actual.IsSuccess)
                    captureCommit(new(intent.FileId, intent.ProposedArtifact, actual.Value!, actual.Value!.Id, intent.StoreId));
            }).ConfigureAwait(false);
        }
        catch (Exception error) { failure = error; originals.Retain(error); }
        // The actual Home fence must close before terminal Home audit. Try every independent
        // cleanup even after one failure, preserving the acknowledged commit above.
        if (fence is not null) await Close(() => fence.DisposeWithinOriginalSourceAsync(body => body(), task => originals.Track(task)));
        if (mapping is not null) await Close(mapping.DisposeAsync);
        if (candidate is not null) await Close(candidate.DisposeAsync);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return result ?? throw new InvalidOperationException("The actual Files owner returned no commit result.");

        async Task Close(Func<ValueTask> close)
        {
            try { await CloseActualAsync(originals, close).ConfigureAwait(false); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        }
    }

    internal static async Task CloseActualAsync(CloudflareOriginalTaskLedger originals, Func<ValueTask> close)
    {
        // Acquired physical custody must close even when the external presentation/source
        // callback refuses to run. Retain the SAME real close Task before independently joining.
        Task actual;
        try { actual = close().AsTask(); _ = originals.Track(actual); }
        catch (Exception error) { originals.Retain(error); throw; }
        await originals.AwaitAsync(actual).ConfigureAwait(false);
    }
}
