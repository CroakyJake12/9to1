using System.Runtime.ExceptionServices;
using Haven.Application;
using HavenOS.Apps.Dev;

namespace HavenOS.Files.NativeHost;

/// <summary>Admitted directory metadata only; never a source manifest, file READ or WRITE.
/// Close before closing the borrowed exact Home READ.</summary>
public interface IFilesOriginalRegisteredDirectoryRead : IAsyncDisposable
{
    Task<DeveloperProjectDirectoryMetadataResult> ReadPageAsync(string directory,
        IDeveloperProjectDirectoryMetadataCursor? cursor, CancellationToken token);
}

public interface IFilesOriginalRegisteredSelectedFileRead : IFilesOriginalRegisteredDirectoryRead
{
    Task<DeveloperLargeSourceSectionReview> PrepareLargeSectionReviewAsync(DeveloperExactFileReadBinding binding,
        IDeveloperProjectOriginalReadAdmission contentAdmission, DeveloperLargeSourceSectionEdit edit, CancellationToken token);

    Task<DeveloperExactFileReadBinding> PrepareFileAsync(string path, CancellationToken token);
    Task<byte[]> ReadFileChunkAsync(DeveloperExactFileReadBinding binding,
        IDeveloperProjectOriginalReadAdmission contentAdmission, long offset, int count, CancellationToken token);
}

public sealed partial class FilesDeveloperOriginalSourceSelection : IDeveloperExactFileContentSelectionSource
{
    public bool IsIssuedOriginalExactFileBinding(DeveloperExactFileReadBinding binding) =>
        binding.Selection is Selection selection && selection.Registered is not null &&
        IsIssuedOriginal(binding.Selection) &&
        _physical is IDeveloperProjectOriginalExactFileReadTargetAuthority exact &&
        exact.IsIssuedOriginalExactFileReadTarget(binding.Root, binding.Selection, binding.MetadataRead, binding.Target);

    public Task<bool> RevalidateOriginalExactFileBindingAsync(DeveloperExactFileReadBinding binding, CancellationToken token) =>
        Start(async sources =>
        {
            if (!IsIssuedOriginalExactFileBinding(binding) ||
                _physical is not IDeveloperProjectOriginalExactFileReadTargetAuthority exact)
                throw new UnauthorizedAccessException("The configured Files root did not issue this exact file witness.");
            var selection = Require(binding.Selection);
            await RevalidateBody(selection, selection.Workspace.Actor, sources, token).ConfigureAwait(false);
            return await sources.Observe(() => exact.RevalidateOriginalExactFileReadTargetAsync(binding.Root,
                binding.Selection, binding.MetadataRead, binding.Target, token)).ConfigureAwait(false);
        });

    /// <summary>Confirms a saved registration for routing. Disposes its short-lived
    /// native path probe rather than retaining an unused original selection for the window.</summary>
    public async Task<bool> ProbeOriginalRegisteredDirectoryAsync(Guid storeId, DeveloperResolvedProject project,
        bool demandMetadataReadIdentity, CancellationToken token)
    {
        var selected = Require(await SelectOriginalRegisteredProjectAsync(storeId, project, token).ConfigureAwait(false));
        try
        {
            var descriptor = GetOriginalRegisteredDescriptor(selected);
            return demandMetadataReadIdentity
                ? HasOriginalRegisteredReadTrustIdentity(selected, descriptor)
                : IsIssuedOriginalRegisteredDescriptor(selected, descriptor);
        }
        finally
        {
            await selected.Root.DisposeAsync().ConfigureAwait(false);
            ReleaseSettledRegisteredSelection(selected);
        }
    }

    public async Task<AuthenticatedResourceActor?> ObserveOriginalRegisteredActorAsync(Guid storeId,
        DeveloperResolvedProject project, CancellationToken token)
    {
        var selected = Require(await SelectOriginalRegisteredProjectAsync(storeId, project, token).ConfigureAwait(false));
        try
        {
            var descriptor = GetOriginalRegisteredDescriptor(selected);
            if (!IsIssuedOriginalRegisteredDescriptor(selected, descriptor)) return null;
            await RevalidateOriginalAsync(selected, descriptor.OriginalActor, token).ConfigureAwait(false);
            return descriptor.OriginalActor;
        }
        finally
        {
            await selected.Root.DisposeAsync().ConfigureAwait(false);
            ReleaseSettledRegisteredSelection(selected);
        }
    }

    private void ReleaseSettledRegisteredSelection(Selection selected)
    {
        lock (_gate)
        {
            if (_captures.Values.Contains(selected))
                throw new InvalidOperationException("The selected root still owns an original source capture.");
            _selections.Remove(selected);
        }
    }

    public Task<IFilesOriginalRegisteredDirectoryRead> CaptureOriginalRegisteredDirectoryReadAsync(
        IDeveloperProjectOriginalReadSelection actualSelection,
        IDeveloperOriginalRegisteredProjectDescriptor actualDescriptor,
        IDeveloperProjectOriginalReadAdmission actualReadAdmission, CancellationToken token)
        => Start<IFilesOriginalRegisteredDirectoryRead>(async sources =>
        {
            var selection = Require(actualSelection);
            if (selection.Registered is not { } descriptor || !ReferenceEquals(descriptor, actualDescriptor))
                throw new UnauthorizedAccessException("The exact registered directory descriptor is required.");
            await RevalidateBody(selection, descriptor.OriginalActor, sources, token).ConfigureAwait(false);
            await sources.ObserveVoid(() => reads.ValidateOriginalRegisteredPurposeAsync(selection, descriptor,
                actualReadAdmission, token)).ConfigureAwait(false);

            var saved = await CaptureRegisteredWitnessAsync(selection, actualReadAdmission, sources, token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The genuine native saved project was not observed.");
            IDeveloperProjectOriginalExistingRootRead? root = null;
            try
            {
                root = await sources.Observe(() => _physical.CaptureOriginalRootReadAsync(selection.Root,
                    selection, actualReadAdmission, token)).ConfigureAwait(false);
                if (!StringComparer.Ordinal.Equals(root.OriginalProjectRoot, descriptor.RegisteredProjectRoot))
                    throw new UnauthorizedAccessException("The native directory does not match the registered project.");
                await ValidateRegisteredDirectoryAsync(selection, descriptor, actualReadAdmission, saved, root, sources, token)
                    .ConfigureAwait(false);
                await sources.ObserveVoid(() => root.RevalidateOriginalAsync(token)).ConfigureAwait(false);
                return new RegisteredDirectoryRead(this, selection, descriptor, actualReadAdmission, saved, root);
            }
            catch (Exception acquisition)
            {
                try { await CloseRegisteredDirectoryAsync(saved, root).ConfigureAwait(false); }
                catch (Exception cleanup) { throw new AggregateException("Original directory acquisition and cleanup failed.", acquisition, cleanup); }
                throw;
            }
        });

    private async Task ValidateRegisteredDirectoryAsync(Selection selection, RegisteredDescriptor descriptor,
        IDeveloperProjectOriginalReadAdmission admission, RegisteredWitness saved,
        IDeveloperProjectOriginalExistingRootRead root, FilesOriginalReadSourceScope sources, CancellationToken token)
    {
        await RevalidateBody(selection, descriptor.OriginalActor, sources, token).ConfigureAwait(false);
        await sources.ObserveVoid(() => reads.ValidateOriginalRegisteredPurposeAsync(selection, descriptor, admission, token))
            .ConfigureAwait(false);
        await sources.ObserveVoid(() => saved.Native.ValidateRegisteredOriginalReadWithinSourceAsync(selection,
            saved.ActualCapture, saved.Read, sources.OriginalSynchronousScope, sources.RetainOriginalTask, token))
            .ConfigureAwait(false);
        _ = sources.Invoke(() =>
        {
            saved.Native.DemandSameRegisteredDirectoryRoot(selection, admission, saved.ActualCapture, saved.Read, root);
            return true;
        });
    }

    private static async Task CloseRegisteredDirectoryAsync(RegisteredWitness saved,
        IDeveloperProjectOriginalExistingRootRead? root)
    {
        Exception? rootError = null;
        if (root is not null)
            try { await root.DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { rootError = error; }
        try
        {
            var close = saved.Read.DisposeAsync().AsTask();
            await close.ConfigureAwait(false);
            if (!saved.Native.IsClosedRegisteredOriginalRead(saved.Selection, saved.ActualCapture, saved.Read, close))
                throw new InvalidOperationException("The exact registered saved directory witness did not close.");
        }
        catch (Exception error) when (rootError is not null)
        { throw new AggregateException("Both registered directory sources failed to close.", rootError, error); }
        if (rootError is not null) ExceptionDispatchInfo.Capture(rootError).Throw();
    }

    private sealed class RegisteredDirectoryRead(FilesDeveloperOriginalSourceSelection owner, Selection selection,
        RegisteredDescriptor descriptor, IDeveloperProjectOriginalReadAdmission admission, RegisteredWitness saved,
        IDeveloperProjectOriginalExistingRootRead root) : IFilesOriginalRegisteredSelectedFileRead
    {
        private readonly object _gate = new();
        private Task? _pending;
        private Task? _close;

        public Task<DeveloperProjectDirectoryMetadataResult> ReadPageAsync(string directory,
            IDeveloperProjectDirectoryMetadataCursor? cursor, CancellationToken token) =>
            Run(() => root.ReadDirectoryMetadataPageAsync(directory, cursor, token), token);

        public Task<DeveloperExactFileReadBinding> PrepareFileAsync(string path, CancellationToken token) =>
            PrepareFileCoreAsync(Run(() => root.PrepareExactFileReadTargetAsync(path, token), token));

        private async Task<DeveloperExactFileReadBinding> PrepareFileCoreAsync(Task<DeveloperProjectExactFileReadTargetResult> original)
        {
            var result = await original.ConfigureAwait(false);
            return result is DeveloperProjectExactFileReadTargetResult.Prepared prepared
                ? new DeveloperExactFileReadBinding(selection, root, admission, prepared.Target)
                : throw new IOException("The selected file is unavailable or changed.");
        }

        public Task<byte[]> ReadFileChunkAsync(DeveloperExactFileReadBinding binding,
            IDeveloperProjectOriginalReadAdmission contentAdmission, long offset, int count, CancellationToken token)
        {
            if (!ReferenceEquals(binding.Root, root) || !ReferenceEquals(binding.Selection, selection) ||
                !ReferenceEquals(binding.MetadataRead, admission) || owner._physical is not IDeveloperExactFileChunkSource chunks)
                throw new UnauthorizedAccessException("The exact registered file and native content provider are required.");
            return Run(() => chunks.ReadOriginalExactFileChunkAsync(binding, contentAdmission, offset, count, token), token);
        }

        public Task<DeveloperLargeSourceSectionReview> PrepareLargeSectionReviewAsync(DeveloperExactFileReadBinding binding,
            IDeveloperProjectOriginalReadAdmission contentAdmission, DeveloperLargeSourceSectionEdit edit, CancellationToken token)
        {
            if (!ReferenceEquals(binding.Root, root) || !ReferenceEquals(binding.Selection, selection) ||
                !ReferenceEquals(binding.MetadataRead, admission) || owner._physical is not IDeveloperLargeSourceSectionReviewSource source)
                throw new UnauthorizedAccessException("The exact registered large source and original native review provider are required.");
            return Run(() => source.PrepareOriginalLargeSourceReviewAsync(binding, contentAdmission, edit, token), token);
        }

        private Task<T> Run<T>(Func<Task<T>> operation, CancellationToken token)
        {
            lock (_gate)
            {
                if (_close is not null) throw new ObjectDisposedException(nameof(RegisteredDirectoryRead));
                if (_pending is { IsCompleted: false }) throw new InvalidOperationException("A registered file observation is in progress.");
                var actual = owner.Start(async sources =>
                {
                    await owner.ValidateRegisteredDirectoryAsync(selection, descriptor, admission, saved, root, sources, token)
                        .ConfigureAwait(false);
                    var result = await sources.Observe(operation).ConfigureAwait(false);
                    await owner.ValidateRegisteredDirectoryAsync(selection, descriptor, admission, saved, root, sources, token)
                        .ConfigureAwait(false);
                    return result;
                });
                _pending = actual;
                return actual;
            }
        }

        public ValueTask DisposeAsync()
        {
            owner.DemandExternalOriginalCaptureJoin();
            lock (_gate) return new(_close ??= JoinAndCloseAsync(_pending));
        }

        private async Task JoinAndCloseAsync(Task? pending)
        {
            if (pending is not null)
                try { await pending.ConfigureAwait(false); }
                catch { /* The page caller and original Files ledger retain the exact page failure. */ }
            await CloseRegisteredDirectoryAsync(saved, root).ConfigureAwait(false);
            owner.ReleaseSettledRegisteredSelection(selection);
        }
    }
}
