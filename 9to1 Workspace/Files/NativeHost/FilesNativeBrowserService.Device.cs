namespace HavenOS.Files.NativeHost;

public sealed partial class FilesNativeBrowserService
{
    // Only a previously issued, still-current personal Files row comes here.
    // Its name cannot identify a different physical object after the review.
    private static async Task<FilesOriginalArtifactFile.DeviceMove?> PrepareDeviceMoveAsync(
        NativeFilesWorkspace workspace, HostedItemMetadata row, string operation, string targetName,
        HostedItemId? targetParent, CancellationToken token)
    {
        if (row.Kind is not (HostedItemKind.File or HostedItemKind.Folder) ||
            operation is not ("Rename" or "Copy" or "Move" or "Delete" or "Restore" or "Purge")) return null;
        var restoring = operation is "Restore" or "Purge";
        var (key, reference) = await workspace.Provider.DeviceLocationAsync(workspace.Configuration.StoreId,
            row, restoring, token).ConfigureAwait(false);
        if (restoring && key is null) return null;
        if (operation == "Purge")
            throw new FilesNameException("This device keeps the item in Trash. Restore it before managing it on disk.");
        if (!IsDeviceComponent(row.Name) || !IsDeviceComponent(targetName))
            throw new FilesNameException("Choose a visible file or folder name.");
        if (operation == "Rename" && row.Name == targetName)
            throw new FilesNameException("Enter a different name.");
        var folder = row.Kind == HostedItemKind.Folder;
        var from = await ResolvePhysicalDirectoryAsync(workspace, row.ParentId?.Value, token).ConfigureAwait(false);
        if (from is null || !FilesPhysicalDirectory.IsDirectDirectory(from))
        {
            if (key is null && reference is null) return null;
            throw new FilesNameException("The original folder is unavailable. Refresh its location.");
        }
        var oldReference = await DeviceReferenceAsync(workspace, row.ParentId, from, row.Name, token).ConfigureAwait(false);
        if (!folder && reference != oldReference)
        {
            if (key is not null) throw new FilesNameException("The stored location changed. Refresh before continuing.");
            // The owner manages immutable content separately, e.g. a Boards revision.
            // Never move a coincidental local file bearing the display name.
            return null;
        }
        var to = operation == "Move"
            ? await ResolvePhysicalDirectoryAsync(workspace, targetParent?.Value, token).ConfigureAwait(false) : from;
        if (to is null || !FilesPhysicalDirectory.IsDirectDirectory(to))
            throw new FilesNameException("Choose an available destination on this device.");
        var newReference = operation is "Delete" or "Restore" ? oldReference :
            await DeviceReferenceAsync(workspace, operation == "Move" ? targetParent : row.ParentId,
                to, targetName, token).ConfigureAwait(false);
        var trash = ".9to1-trash-" + row.Id.Value.ToString("N");
        var oldName = restoring ? trash : row.Name;
        var newName = operation == "Delete" ? trash : targetName;
        if (folder && key is null && !Directory.Exists(Path.Combine(from, oldName)))
        {
            // Specialised Files organisations may be purely logical collections.
            var organisation = await OrganisationStoreFor(workspace)
                .GetByFolderAsync(row.Id.Value.ToString("D"), token).ConfigureAwait(false);
            if (organisation is not null) return null;
            throw new FilesNameException("The original folder is missing on this device. Refresh before you continue.");
        }
        try
        {
            if (Directory.EnumerateFileSystemEntries(to).Any(path =>
                string.Equals(Path.GetFileName(path), newName, StringComparison.OrdinalIgnoreCase) &&
                !(from == to && Path.GetFileName(path) == oldName)))
                throw new FilesNameException($"‘{targetName}’ is already in the destination. Choose another name.");
            var move = await FilesOriginalArtifactFile.ObserveDeviceMoveAsync(from, oldName, to, newName,
                folder, oldReference, newReference, token).ConfigureAwait(false);
            if (key is not null && key != move.Original.Key)
                throw new FilesNameException("This item was replaced on disk. Refresh its folder before continuing.");
            if (operation == "Copy" && folder && Directory.EnumerateFileSystemEntries(Path.Combine(from, oldName)).Any())
                throw new FilesNameException("This folder contains items. Duplicate the files you need inside it.");
            if (!folder && (row.SizeBytes != move.Original.Size || row.SizeBytes is > 16 * 1024 * 1024 ||
                NormalizeTextPreviewHash(row.ContentHash) is null))
                throw new FilesNameException("This file changed or exceeds the device preview limit. The original has been kept.");
            return move;
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or
            UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new FilesNameException("This item can’t be moved here. Check the folder and refresh Files.");
        }
    }

    private static async Task<string> DeviceReferenceAsync(NativeFilesWorkspace workspace, HostedItemId? parent,
        string directory, string name, CancellationToken token)
    {
        var root = parent is { } id
            ? (await ResolvePhysicalAnchorAsync(workspace, id.Value, token).ConfigureAwait(false))?.Directory
            : workspace.Configuration.RootDirectory;
        if (root is null) throw new FilesNameException("The original library is unavailable.");
        var relative = Path.GetRelativePath(root, Path.Combine(directory, name)).Replace('\\', '/');
        if (Path.IsPathRooted(relative) || relative.Split('/').Any(component => !IsDeviceComponent(component)))
            throw new FilesNameException("Choose a folder inside the active library.");
        return relative;
    }
}
