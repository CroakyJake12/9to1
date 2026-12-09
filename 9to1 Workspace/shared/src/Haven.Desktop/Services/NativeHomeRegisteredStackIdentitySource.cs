using System.Runtime.CompilerServices;
using Haven.Application;
using HavenOS.Apps.Stacks;
using HavenOS.Files;
using HavenOS.Files.NativeHost;

namespace Haven.Desktop.Services;

/// <summary>Proves that an original local Home profile owns the Files registration of this actual
/// Stacks project. This is not a writable lease, policy decision, open session, or store API.</summary>
internal sealed partial class NativeHomeRegisteredStackIdentitySource(FilesNativeBrowserService browser)
{
    internal sealed class Proof
    {
        internal Proof(string profileId, string actorId, Guid storeId, Guid registeredRootId,
            Guid backingFolderId, Guid projectId)
        {
            ProfileId = profileId; ActorId = actorId; StoreId = storeId; RegisteredRootId = registeredRootId;
            BackingFolderId = backingFolderId; ProjectId = projectId;
        }

        internal string ProfileId { get; }
        internal string ActorId { get; }
        internal Guid StoreId { get; }
        internal Guid RegisteredRootId { get; }
        internal Guid BackingFolderId { get; }
        internal Guid ProjectId { get; }
    }

    private sealed record Original(FilesNativeBrowserPage Page, HostedItemMetadata Row, AuthenticatedResourceActor Actor,
        Func<bool> Current, Func<CancellationToken, ValueTask<bool>> Ownership, CancellationToken Revocation,
        FilesNativeFolderReference Folder, JsonFileStackProjectStore Store, IStackOriginalSourceRevision Pair);

    private readonly ConditionalWeakTable<Proof, Original> _issued = new();

    internal async Task<Proof> ObserveAsync(FilesNativeBrowserPage page, HostedItemMetadata row,
        AuthenticatedResourceActor actor, Guid expectedProjectId, Func<bool> originalWindowCurrent,
        CancellationToken ownerRevocation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(originalWindowCurrent);
        if (expectedProjectId == Guid.Empty || !ownerRevocation.CanBeCanceled || actor.AccountId is not null ||
            actor.OrganisationId is not null || !Guid.TryParse(actor.ProfileId, out var profileId) || profileId == Guid.Empty ||
            string.IsNullOrWhiteSpace(actor.ActorId))
            throw new UnauthorizedAccessException("Keep the original local Home project and owner window.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ownerRevocation, cancellationToken);
        bool Current() => !ownerRevocation.IsCancellationRequested && originalWindowCurrent();
        var token = linked.Token;
        var ownership = await browser.ObserveOriginalStackOwnershipAsync(page, row, actor, Current, token).ConfigureAwait(false);
        using var selected = await browser.ReadOriginalStacksSelectionAsync(page, row, actor, Current, token).ConfigureAwait(false);
        var folder = selected.Source;
        if (folder.StoreID != page.StoreID || folder.ObservedActor != actor || folder.OwningAppID != "stacks" ||
            folder.RootFolderID is not { } root || root == Guid.Empty || root != page.ParentID || row.ParentId?.Value != root ||
            folder.FolderID != row.Id.Value || folder.FolderRevision != row.CurrentRevisionId?.ToString())
            throw new UnauthorizedAccessException("The same registered Stacks folder was not observed.");

        await RequireAsync(selected, ownership, token).ConfigureAwait(false);
        var store = new JsonFileStackProjectStore(selected.DirectoryPath);
        var source = await store.LoadBorrowedOriginalAsync(token).ConfigureAwait(false);
        if (source.Manifest.ProjectId != expectedProjectId)
            throw new UnauthorizedAccessException("The actual Stacks project does not match the selected project identity.");
        await RequireAsync(selected, ownership, token).ConfigureAwait(false);
        await store.ValidateBorrowedOriginalRevisionPairAsync(source.Revision, source.Revision, token).ConfigureAwait(false);
        await RequireAsync(selected, ownership, token).ConfigureAwait(false);
        var proof = new Proof(actor.ProfileId, actor.ActorId, page.StoreID, root, row.Id.Value, expectedProjectId);
        _issued.Add(proof, new(page, row, actor, Current, ownership, ownerRevocation, folder, store, source.Revision));
        return proof;
    }

    internal async Task RevalidateAsync(Proof proof, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        if (!_issued.TryGetValue(proof, out var original))
            throw new UnauthorizedAccessException("The same Stacks identity issuer did not observe this project.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Revocation, cancellationToken);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        if (!await original.Ownership(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The original local Home project ownership is unavailable.");
        using var selected = await browser.ReadOriginalStacksSelectionAsync(
            original.Page, original.Row, original.Actor, original.Current, token).ConfigureAwait(false);
        if (selected.Source != original.Folder ||
            !string.Equals(selected.DirectoryPath, original.Store.ProjectDirectory, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The original registered Stacks mapping changed.");
        await RequireAsync(selected, original.Ownership, token).ConfigureAwait(false);
        var latest = await original.Store.LoadBorrowedOriginalAsync(token).ConfigureAwait(false);
        if (latest.Manifest.ProjectId != proof.ProjectId)
            throw new UnauthorizedAccessException("The actual Stacks project changed.");
        await original.Store.ValidateBorrowedOriginalRevisionPairAsync(latest.Revision, original.Pair, token).ConfigureAwait(false);
        await RequireAsync(selected, original.Ownership, token).ConfigureAwait(false);
    }

    private static async Task RequireAsync(FilesNativeFolderReadLease selected,
        Func<CancellationToken, ValueTask<bool>> ownership, CancellationToken token)
    {
        if (!await ownership(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The original Home/Files owner changed.");
        await selected.RevalidateAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }
}
