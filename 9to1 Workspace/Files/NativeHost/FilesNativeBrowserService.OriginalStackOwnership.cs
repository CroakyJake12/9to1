using Haven.Application;
using HavenOS.Files;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesNativeBrowserService
{
    /// <summary>Observe the original local Home ownership/configuration of a directly registered
    /// Stacks selection. This identity check grants neither a folder mapping nor access to source.</summary>
    public async ValueTask<Func<CancellationToken, ValueTask<bool>>> ObserveOriginalStackOwnershipAsync(
        FilesNativeBrowserPage page, HostedItemMetadata row, AuthenticatedResourceActor actor,
        Func<bool> currentOwnerWindow, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(currentOwnerWindow);
        bool Current() => currentOwnerWindow() && HasOriginalStacksSelection(page, row, actor, directChildOnly: true);
        if (!Current() || !_originalPages.TryGetValue(page, out var retained))
            throw new UnauthorizedAccessException("The selected Stacks project has no current original Files owner.");
        var ownership = await workspaces.CaptureOriginalReadCheckAsync(retained.Workspace, Current, token).ConfigureAwait(false);
        if (!await ownership(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("Original local Home ownership changed.");
        return ownership;
    }
}
