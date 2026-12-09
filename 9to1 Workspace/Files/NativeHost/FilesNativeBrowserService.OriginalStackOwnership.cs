using Haven.Application;
using HavenOS.Files;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesNativeBrowserService
{
    public const string StacksBranchWriteAction = "files.stacks.branch-working-edit";

    /// <summary>Captures a distinct Files WRITE resource observation for this privately issued,
    /// directly registered local Stacks child. It grants no approval and returns no path, writable
    /// handle or Stacks engine. A Build read lease is not an input to this operation.</summary>
    public async Task<IOriginalCanonicalWriteContext> CaptureOriginalStacksBranchWriteAsync(
        FilesNativeBrowserPage page, HostedItemMetadata row, AuthenticatedResourceActor actor,
        Func<bool> currentOwnerWindow, CancellationToken token = default)
    {
        var ownership = await ObserveOriginalStackOwnershipAsync(page, row, actor, currentOwnerWindow, token).ConfigureAwait(false);
        if (actor.AccountId is not null || actor.OrganisationId is not null || !_originalPages.TryGetValue(page, out var owner) ||
            row.CurrentRevisionId is not { } revision || row.ParentId is not { } root || page.ParentID != root.Value)
            throw new UnauthorizedAccessException("Keep the same directly registered local Stacks project.");
        using var selected = await ReadOriginalStacksSelectionAsync(page, row, actor, currentOwnerWindow, token).ConfigureAwait(false);
        var exactFolder = selected.Source;
        var exactDirectory = selected.DirectoryPath;
        var issuer = _originalFolders!.BorrowOriginalItemReadIssuer();
        return await issuer.CaptureOriginalStacksBranchWriteAsync(owner.Workspace, row.Id, root, revision.ToString(),
            async currentToken =>
            {
                if (!currentOwnerWindow() || !await ownership(currentToken).ConfigureAwait(false)) return false;
                using var observed = await ReadOriginalStacksSelectionAsync(page, row, actor, currentOwnerWindow, currentToken)
                    .ConfigureAwait(false);
                return observed.Source == exactFolder && StringComparer.Ordinal.Equals(observed.DirectoryPath, exactDirectory) &&
                    currentOwnerWindow() && await ownership(currentToken).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
    }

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
