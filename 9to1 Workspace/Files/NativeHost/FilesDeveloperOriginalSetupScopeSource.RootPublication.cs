using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.Core;
using HavenOS.Files;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSetupScopeSource : IOriginalDeveloperRootFilesPublicationStages
{
    Task<IOriginalDeveloperRootFilesPublicationHold> IOriginalDeveloperRootFilesPublicationStages.HoldFilesForPublicationAsync(
        DeveloperProjectSetupCheckpoint checkpoint, CancellationToken token) => Start<IOriginalDeveloperRootFilesPublicationHold>(async sources =>
    {
        var intent = checkpoint.Intent;
        RootBindingEffect binding;
        OriginalRootFolderEffect folder;
        lock (_gate)
        {
            if (_retiring || checkpoint.Revision != 7 || intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly ||
                !_rootBindingEffects.TryGetValue(intent.SetupId, out var mapped) ||
                !_rootFolderEffects.TryGetValue(intent.SetupId, out var created) ||
                !ReferenceEquals(mapped.Selection, created.Selection) ||
                mapped.Selection.Observation.Intent.Digest() != intent.Digest())
                throw new UnauthorizedAccessException("The exact original Files setup cannot be held for publication.");
            binding = mapped; folder = created;
        }
        var local = binding.Selection;
        var stage = binding.Stage;
        var provider = local.Destination.Workspace.Provider;
        if (stage is null || folder.ProviderTask is not { IsCompletedSuccessfully: true } folderTask ||
            folder.Result is not { Value: { ResultRevisionId: { } revision } committed } folderResult ||
            stage.Row.OriginalFolderOperation != committed.Id || stage.Row.FolderRevision != revision ||
            checkpoint.Observations[2].OriginalOutcomeDigest !=
                Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(stage.Row))).ToLowerInvariant())
            throw new UnauthorizedAccessException("The same staged mapping and exact native folder receipt are required.");

        DemandOriginalRootFolderCommitCurrent(local, local.Observation);
        DurableDriveProvider.OriginalFolderBindingPin? pin = null;
        FilesWorkspaceDirectoryResolver.OriginalRootBindingPublicationHold? mapping = null;
        try
        {
            await sources.ObserveProduct(() => provider.AcquireOriginalFolderBindingPinAsync(folderTask, folderResult,
                sources.OriginalSynchronousScope, sources.RetainOriginalTask, token), value => pin = value).ConfigureAwait(false);
            await sources.ObserveProduct(() => local.Destination.Workspace.Directories.HoldRootBindingPublicationAsync(stage, token),
                value => mapping = value).ConfigureAwait(false);
            var exactPin = pin!;
            var exactMapping = mapping!;
            var hold = new FilesRootPublicationHold(exactPin, exactMapping, () =>
            {
                DemandOriginalRootFolderCommitCurrent(local, local.Observation);
                return exactPin.IsHeldForStore(provider, intent.OriginalFilesStoreId, committed.Id,
                    new(intent.ProjectFolderId), revision) && exactMapping.HoldsCurrent();
            });
            if (!hold.HoldsCurrent()) throw new UnauthorizedAccessException("The original Files publication hold is no longer current.");
            pin = null; mapping = null;
            return hold;
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            if (mapping is not null)
                try { await mapping.DisposeAsync().ConfigureAwait(false); } catch (Exception close) { errors.Add(close); }
            if (pin is not null)
                try { await pin.DisposeAsync().ConfigureAwait(false); } catch (Exception close) { errors.Add(close); }
            if (errors.Count != 1) throw new AggregateException(errors);
            throw;
        }
    });

    private sealed class FilesRootPublicationHold(IAsyncDisposable originalFolder, IAsyncDisposable originalMapping,
        Func<bool> current) : IOriginalDeveloperRootFilesPublicationHold
    {
        private int _closed;
        public bool HoldsCurrent()
        {
            if (Volatile.Read(ref _closed) != 0) return false;
            try { return current(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.ComponentModel.Win32Exception or ObjectDisposedException)
            { return false; }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            var errors = new List<Exception>();
            try { await originalMapping.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
            try { await originalFolder.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
            if (errors.Count != 0) throw new AggregateException(errors);
        }
    }
}
