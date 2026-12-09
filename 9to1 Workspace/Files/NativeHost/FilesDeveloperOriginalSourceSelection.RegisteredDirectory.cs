using System.Runtime.ExceptionServices;
using Haven.Application;

namespace HavenOS.Files.NativeHost;

/// <summary>Admitted directory metadata only; never a source manifest, file READ or WRITE.
/// Close before closing the borrowed exact Home READ.</summary>
public interface IFilesOriginalRegisteredDirectoryRead : IAsyncDisposable
{
    Task<DeveloperProjectDirectoryMetadataResult> ReadPageAsync(string directory,
        IDeveloperProjectDirectoryMetadataCursor? cursor, CancellationToken token);
}

public sealed partial class FilesDeveloperOriginalSourceSelection
{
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
        IDeveloperProjectOriginalExistingRootRead root) : IFilesOriginalRegisteredDirectoryRead
    {
        private readonly object _gate = new();
        private Task<DeveloperProjectDirectoryMetadataResult>? _pending;
        private Task? _close;

        public Task<DeveloperProjectDirectoryMetadataResult> ReadPageAsync(string directory,
            IDeveloperProjectDirectoryMetadataCursor? cursor, CancellationToken token)
        {
            lock (_gate)
            {
                if (_close is not null) throw new ObjectDisposedException(nameof(RegisteredDirectoryRead));
                if (_pending is { IsCompleted: false }) throw new InvalidOperationException("A registered metadata page is in progress.");
                return _pending = owner.Start(async sources =>
                {
                    await owner.ValidateRegisteredDirectoryAsync(selection, descriptor, admission, saved, root, sources, token)
                        .ConfigureAwait(false);
                    var result = await sources.Observe(() => root.ReadDirectoryMetadataPageAsync(directory, cursor, token))
                        .ConfigureAwait(false);
                    await owner.ValidateRegisteredDirectoryAsync(selection, descriptor, admission, saved, root, sources, token)
                        .ConfigureAwait(false);
                    return result;
                });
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
        }
    }
}
