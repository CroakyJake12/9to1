using Haven.Application;
using HavenOS.Files;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesNativeBrowserService
{
    /// <summary>One read-only catalogue per query, privately issued as original
    /// folder pages after checking all visible item scopes. A null result means
    /// the current Library size limit was exceeded. No truncated set is issued.</summary>
    public async Task<IReadOnlyList<FilesNativeBrowserPage>?> ReadOriginalLibraryPagesWithinSourceAsync(
        AuthenticatedResourceActor actor, Guid store, Func<bool> lifetime,
        Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        var source = FilesOriginalParentSourceCallbacks.Create(scope, retain);
        if (store == Guid.Empty || !source.Invoke(lifetime)) throw new UnauthorizedAccessException();
        var workspace = await source.Observe(() =>
            RequireOriginalDeveloperWorkspaceAsync(actor, store, source, token)).ConfigureAwait(false);
        var current = await source.Observe(() =>
            workspaces.CaptureOriginalReadCheckAsync(workspace, lifetime, source, token).AsTask()).ConfigureAwait(false);
        var catalog = await source.Observe(() =>
            workspace.Provider.ReadLibraryMetadataAsync(store, token)).ConfigureAwait(false);
        if (catalog.Rows is null) return null;

        var parents = catalog.Rows.Where(row => row.Kind == HostedItemKind.Folder)
            .ToDictionary(folder => folder.Id, folder => folder.Name);
        var pages = new List<FilesNativeBrowserPage>();
        foreach (var folder in catalog.Rows.GroupBy(row => row.ParentId))
        {
            token.ThrowIfCancellationRequested();
            var name = "Files";
            if (folder.Key is { } parent && !parents.TryGetValue(parent, out name))
                throw new InvalidDataException("The selected Files folder is unavailable.");
            var sorted = folder.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Id.Value);
            // No cursors are accepted from the caller. Each partition is sealed
            // by the issuer and is only used by the original Library selectors.
            foreach (var chunk in sorted.Chunk(100))
                pages.Add(new FilesNativeBrowserPage(store, catalog.Evidence.Revision, folder.Key?.Value,
                    Array.AsReadOnly(chunk), null, FolderTitle: name));
        }

        await ValidateLibraryScopesAsync(catalog.Rows, workspace, catalog.Evidence, current, lifetime, source, token)
            .ConfigureAwait(false);
        source.Invoke(() =>
        {
            token.ThrowIfCancellationRequested();
            if (!lifetime()) throw new UnauthorizedAccessException("The Library view retired.");
            foreach (var page in pages) _originalPages.Add(page, new(workspace, actor, catalog.Evidence));
            return true;
        });
        return pages.AsReadOnly();
    }

    /// <summary>Recheck the exact immutable, privately issued selections before
    /// publishing results. Single item actions retain their independent checks.</summary>
    public async Task RevalidateOriginalLibraryPagesWithinSourceAsync(IReadOnlyList<FilesNativeBrowserPage> pages,
        AuthenticatedResourceActor actor, Func<bool> lifetime, Action<Action> scope, Action<Task> retain,
        CancellationToken token)
    {
        var source = FilesOriginalParentSourceCallbacks.Create(scope, retain);
        var selected = pages.Distinct<FilesNativeBrowserPage>(ReferenceEqualityComparer.Instance).ToArray();
        if (selected.Length == 0) return;
        if (!source.Invoke(lifetime)) throw new UnauthorizedAccessException();
        var store = selected[0].StoreID;
        var workspace = await source.Observe(() =>
            RequireOriginalDeveloperWorkspaceAsync(actor, store, source, token)).ConfigureAwait(false);
        var current = await source.Observe(() =>
            workspaces.CaptureOriginalReadCheckAsync(workspace, lifetime, source, token).AsTask()).ConfigureAwait(false);
        var evidence = await source.Observe(() =>
            workspace.Provider.GetStoreEvidenceAsync(store, token)).ConfigureAwait(false);
        var rows = new List<HostedItemMetadata>();
        foreach (var page in selected)
        {
            if (!_originalPages.TryGetValue(page, out var issued) || issued.Actor != actor || issued.LibraryEvidence != evidence ||
                !ReferenceEquals(issued.Workspace.Provider, workspace.Provider) ||
                !ReferenceEquals(issued.Workspace.Directories, workspace.Directories) ||
                !ReferenceEquals(issued.Workspace.Materializations, workspace.Materializations) ||
                page.StoreID != store || page.IsTrash || page.StoreRevision != evidence.Revision)
                throw new UnauthorizedAccessException("Refresh Library after the Files workspace changes.");
            rows.AddRange(page.Items);
        }
        await ValidateLibraryScopesAsync(rows, workspace, evidence, current, lifetime, source, token).ConfigureAwait(false);
    }

    private async Task ValidateLibraryScopesAsync(IReadOnlyList<HostedItemMetadata> rows, NativeFilesWorkspace workspace,
        FilesStoreEvidence evidence, Func<CancellationToken, ValueTask<bool>> current,
        Func<bool> lifetime, FilesOriginalReadSourceScope source, CancellationToken token)
    {
        foreach (var group in rows.Chunk(100))
        {
            token.ThrowIfCancellationRequested();
            var scopes = group.Select(item => new ResourceScope("files.item", item.Id.ToString(),
                item.CurrentRevisionId?.ToString() ?? "uncommitted", ResourceAccess.Read)).ToArray();
            if (!source.Invoke(lifetime) || await source.Observe(() => resources.AuthorizeForActorAsync(workspace.Actor,
                "files.browser.read", scopes, token).AsTask()).ConfigureAwait(false) != workspace.Actor)
                throw new UnauthorizedAccessException("The current profile cannot read these Files items.");
        }
        // The evidence revision covers the entire canonical Files state.
        if (!await source.Observe(() => current(token).AsTask()).ConfigureAwait(false) ||
            await source.Observe(() => workspace.Provider.GetStoreEvidenceAsync(evidence.StoreId, token))
                .ConfigureAwait(false) != evidence ||
            !await source.Observe(() => current(token).AsTask()).ConfigureAwait(false) ||
            !source.Invoke(lifetime))
            throw new UnauthorizedAccessException("The Files catalogue or profile changed while loading Library.");
    }
}
