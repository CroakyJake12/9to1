using Haven.Application;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesNativeBrowserService
{
    // The catalogue also predates the materialisation registry. Refresh may
    // complete a missing local mapping, never replace a moved or dirty one.
    private async Task RegisterDeviceFilesAsync(NativeFilesWorkspace workspace, Guid parent,
        IReadOnlyList<HostedItemMetadata> rows, CancellationToken token)
    {
        var owner = workspace.Actor.AccountId is { } account ? account.ToString("N") : "local-profile:" + workspace.Actor.ProfileId;
        var candidates = rows.Where(row => row.Kind == HostedItemKind.File && row.ParentId?.Value == parent &&
            row.LocationId == workspace.Configuration.LocationId && row.Scope == "personal" && row.OwnerPrincipalId == owner &&
            row.CurrentRevisionId is not null && row.Availability == SyncAvailability.AvailableOffline &&
            row.SizeBytes is > 0 and <= 16 * 1024 * 1024 && IsAttachmentHash(row.ContentHash) &&
            IsDeviceComponent(row.Name) && !row.Name.EndsWith(".9to1board", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length == 0) return;
        var mapped = await workspace.Materializations.RegisteredItemsAsync(token).ConfigureAwait(false);
        if (candidates.All(row => mapped.Contains(row.Id))) return;
        var physical = await ResolvePhysicalDirectoryAsync(workspace, parent, token).ConfigureAwait(false);
        if (physical is null || !FilesPhysicalDirectory.IsDirectDirectory(physical) ||
            await ResolvePhysicalAnchorAsync(workspace, parent, token).ConfigureAwait(false) is not { } anchor) return;
        FilesCommitAuthorityGuard? guard = null;
        foreach (var row in candidates)
        {
            if (mapped.Contains(row.Id)) continue;
            token.ThrowIfCancellationRequested();
            var current = await workspace.Provider.GetCurrentArtifactContentForOriginalStoreAsync(
                workspace.Configuration.StoreId, row.Id, row.CurrentRevisionId, token).ConfigureAwait(false);
            if (!current.IsSuccess || current.Value is not { Revision: { Source: "files-upload", IsCurrent: true } revision } content ||
                content.UploadAnchorFolderId != row.ParentId || revision.ItemId != row.Id ||
                revision.Id != row.CurrentRevisionId || revision.SizeBytes != row.SizeBytes ||
                revision.ContentHash != row.ContentHash) continue;
            var file = Path.GetFullPath(Path.Combine(physical, row.Name));
            var relative = Path.GetRelativePath(anchor.Directory, file).Replace('\\', '/');
            if (Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal) ||
                !string.Equals(relative, content.ProviderContentReference, StringComparison.Ordinal)) continue;
            guard ??= await workspaces.CaptureCommitAuthorityAsync(workspace.Actor, workspace.Provider,
                () => !token.IsCancellationRequested, token).ConfigureAwait(false);
            await workspace.Materializations.RecordDeviceFileAsync(file, new FilesMaterializationProof(
                row.Id, revision.Id, row.ContentHash!, row.SizeBytes!.Value, DateTimeOffset.UtcNow), guard, token)
                .ConfigureAwait(false);
        }
    }
}
