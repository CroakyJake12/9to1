using Haven.Application;
using HavenOS.Files;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesArtifactResourceResolver
{
    // Caller is only the actual native Files selection issuer. Generic resource callers cannot
    // substitute a folder ID for this original provider/configuration/mapping custody.
    internal async Task<IOriginalCanonicalWriteContext> CaptureOriginalStacksBranchWriteAsync(
        NativeFilesWorkspace workspace, HostedItemId projectFolder, HostedItemId registeredRoot,
        string exactFolderRevision, Func<CancellationToken, ValueTask<bool>> originalCurrent,
        CancellationToken token)
    {
        if (_originalAuthority is null || projectFolder.Value == Guid.Empty || registeredRoot.Value == Guid.Empty ||
            projectFolder == registeredRoot || workspace.Actor.AccountId is not null || workspace.Actor.OrganisationId is not null ||
            !workspace.Configuration.AppFolders.TryGetValue("stacks", out var configuredRoot) || configuredRoot != registeredRoot ||
            !Guid.TryParse(exactFolderRevision, out var revision) || revision == Guid.Empty ||
            !await originalCurrent(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The original configured Stacks branch-write resource is unavailable.");
        var action = FilesNativeBrowserService.StacksBranchWriteAction;
        var scope = new ResourceScope(ResourceKind, projectFolder.ToString(), exactFolderRevision, ResourceAccess.Read);
        var original = new OriginalRead(this, workspace.Actor, scope, action, workspace.Configuration.StoreId, null,
            workspace.Provider, workspace.Directories, originalCurrent, folders: workspace.Configuration.AppFolders);
        return new OriginalWrite(this, original);
    }
}
