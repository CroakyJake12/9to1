using System.Collections.Frozen;
using Haven.Application;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesArtifactResourceResolver
{
    /// <summary>Capture an exact current Flow selection. Metadata CAS is deliberately
    /// independent of the current immutable content revision after Files Rename/Move.</summary>
    public async Task<IOriginalCanonicalReadContext> CaptureOriginalFlowReadAsync(
        NativeFilesWorkspace original, HostedItemId file, FilesRevisionId metadataRevision,
        Func<bool> lifetime, Action<Action> originalSource, Action<Task> retainOriginalTask,
        CancellationToken token = default)
    {
        var source = FilesOriginalParentSourceCallbacks.Create(originalSource, retainOriginalTask);
        var (current, folders) = await CaptureFlowCurrentAsync(original, lifetime, source, token).ConfigureAwait(false);
        var observed = await source.Observe(() => original.Provider.GetArtifactSnapshotForOriginalStoreAsync(
            original.Configuration.StoreId, file, metadataRevision, token,
            source.OriginalSynchronousScope, source.RetainOriginalTask)).ConfigureAwait(false);
        if (!observed.IsSuccess || observed.Value is not { } snapshot ||
            snapshot.Artifact.OwnerAppId != "flow" || snapshot.Artifact.ArtifactType != nameof(FilesArtifactType.Flow) ||
            !await source.Observe(() => current(token).AsTask()).ConfigureAwait(false))
            throw new UnauthorizedAccessException("Select the unchanged original Flow artifact in Files.");
        return new OriginalRead(this, original.Actor,
            new(ResourceKind, file.ToString(), metadataRevision.ToString(), ResourceAccess.Read),
            "flow.file.open", original.Configuration.StoreId, folders["flow"].Value,
            original.Provider, original.Directories, current, source, folders);
    }

    public async Task<IOriginalCanonicalWriteContext> CaptureOriginalFlowWriteAsync(
        IOriginalCanonicalReadContext sameOriginalRead, CancellationToken token = default)
    {
        if (sameOriginalRead is not OriginalRead original || !ReferenceEquals(original.Issuer, this) ||
            original.Action != "flow.file.open" || original.IsRetired || original.Source is null ||
            original.OriginalMaterializationFolderId is null)
            throw new UnauthorizedAccessException("Retain the same privately issued Flow display observation.");
        var decision = await original.Source.Observe(() => EvaluateOriginalReadAsync(original, original.Actor,
            original.Action, original.OriginalScope, token).AsTask()).ConfigureAwait(false);
        if (!decision.Allowed || !await original.Source.Observe(() => original.Current(token).AsTask()).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The original Flow read baseline changed.");
        return new OriginalWrite(this, original);
    }

    /// <summary>Only the actually configured Flow folder is a creation target. Its exact
    /// revision and original store are re-admitted by Home and the final Files commit fence.</summary>
    public async Task<IOriginalCanonicalWriteContext> CaptureOriginalFlowCreateAsync(
        NativeFilesWorkspace original, Func<bool> lifetime, Action<Action> originalSource,
        Action<Task> retainOriginalTask, CancellationToken token = default)
    {
        var source = FilesOriginalParentSourceCallbacks.Create(originalSource, retainOriginalTask);
        var (current, folders) = await CaptureFlowCurrentAsync(original, lifetime, source, token).ConfigureAwait(false);
        var observed = await source.Observe(() => original.Provider.GetForOriginalStoreAsync(
            original.Configuration.StoreId, folders["flow"], token, source.OriginalSynchronousScope,
            source.RetainOriginalTask)).ConfigureAwait(false);
        if (!observed.IsSuccess || observed.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: { } revision } folder ||
            !await source.Observe(() => current(token).AsTask()).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The configured original Flow folder is unavailable.");
        return new OriginalWrite(this, new OriginalRead(this, original.Actor,
            new(ResourceKind, folder.Id.ToString(), revision.ToString(), ResourceAccess.Write),
            "flow.file.create", original.Configuration.StoreId, folder.Id.Value,
            original.Provider, original.Directories, current, source, folders));
    }

    private async Task<(Func<CancellationToken, ValueTask<bool>> Current, IReadOnlyDictionary<string, HostedItemId> Folders)>
        CaptureFlowCurrentAsync(NativeFilesWorkspace original, Func<bool> lifetime,
            FilesOriginalReadSourceScope source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(original); ArgumentNullException.ThrowIfNull(lifetime);
        if (_originalAuthority is null || !original.Configuration.AppFolders.TryGetValue("flow", out var folder) || folder.Value == Guid.Empty)
            throw new UnauthorizedAccessException("Complete original Files Flow-folder setup before opening or creating Flow content.");
        var folders = original.Configuration.AppFolders.ToFrozenDictionary(StringComparer.Ordinal);
        var current = await source.Observe(() => _originalAuthority.CaptureOriginalReadCheckAsync(
            original, lifetime, source, token).AsTask()).ConfigureAwait(false);
        if (!await source.Observe(() => current(token).AsTask()).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The original Flow workspace changed.");
        return (current, folders);
    }
}
