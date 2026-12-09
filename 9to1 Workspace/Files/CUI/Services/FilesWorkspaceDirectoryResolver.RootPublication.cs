using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Files;

public sealed partial class FilesWorkspaceDirectoryResolver
{
    private readonly Func<IDeveloperRootPublicationReader>? _rootPublications;
    private readonly Guid? _originalRootStoreId;

    private sealed record ProjectedRootPublication(FilesWorkspaceDirectoryBinding Binding,
        RootOnlyStagedDirectoryBinding Staged, DeveloperRootPublication Publication);

    private async Task<FilesWorkspaceDirectoryBinding?> ResolvePublishedRootBindingAsync(BindingState state,
        Guid accountId, Guid? profileId, string? appId, HostedItemId? folderId, CancellationToken token)
        => (await ObservePublishedRootBindingAsync(state, accountId, profileId, appId, folderId, token).ConfigureAwait(false))?.Binding;

    private async Task<ProjectedRootPublication?> ObservePublishedRootBindingAsync(BindingState state,
        Guid accountId, Guid? profileId, string? appId, HostedItemId? folderId, CancellationToken token)
    {
        if (accountId != Guid.Empty || profileId is not { } profile || profile == Guid.Empty ||
            _originalRootStoreId is not { } store || _rootPublications is null) return null;
        var candidates = (state.RootOnlyStagedBindings ?? []).Where(row => row.ProfileId == profile && row.StoreId == store &&
            (appId is null || row.AppId == appId) && (!folderId.HasValue || row.Folder == folderId.Value)).Take(2).ToArray();
        if (candidates.Length != 1) return null;
        var staged = candidates[0];
        // The original native registry still owns the row. A pending row alone
        // is not a binding, and a Home record for another root cannot expose it.
        var marker = await _rootPublications().ReadProjectPublicationAsync(staged.ProjectId, token).ConfigureAwait(false);
        if (marker is null || !marker.IsWellFormed() || marker.SetupId != staged.SetupId || marker.ProfileId != profile ||
            marker.FilesStoreId != store || marker.ProjectId != staged.ProjectId || marker.FilesFolderId != staged.Folder.Value ||
            marker.CanonicalRoot != staged.CanonicalRoot || marker.NativeRootSha256 != staged.NativeRootSha256 ||
            marker.BindingStageSha256 != Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(staged))).ToLowerInvariant())
            return null;
        if (state.Bindings.Any(row => row.FolderId == staged.Folder || row.OwningAppId == staged.AppId ||
            string.Equals(row.DirectoryPath, staged.CanonicalRoot, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) return null;
        if (_profileProviders?.Invoke(profile) is not DurableDriveProvider provider || provider.Location.Id != staged.Location)
            return null;
        var current = await provider.GetAsync(staged.Folder, token).ConfigureAwait(false);
        if (!current.IsSuccess || current.Value is not { } folder || folder.LocationId != staged.Location ||
            folder.OwnerPrincipalId != OwnerId(Guid.Empty, profile) || folder.Kind != HostedItemKind.Folder ||
            folder.CurrentRevisionId != staged.FolderRevision)
            return null;
        return new(new FilesWorkspaceDirectoryBinding(Guid.Empty, staged.Folder, staged.Location, staged.CanonicalRoot,
            staged.AppId, folder.CreatedAt, profile), staged, marker);
    }
}
