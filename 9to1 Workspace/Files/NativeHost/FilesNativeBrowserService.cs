using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Haven.Application;
using Haven.Application.Compatibility;
using HavenOS.Files;

namespace HavenOS.Files.NativeHost;

public sealed record FilesNativeBrowserCursor(Guid StoreID, string StoreRevision, Guid? ParentID,
    string Search, string Offset, AuthenticatedResourceActor OriginalActor, bool IsTrash = false);

public sealed record FilesNativeBrowserPage(Guid StoreID, string StoreRevision, Guid? ParentID,
    IReadOnlyList<HostedItemMetadata> Items, FilesNativeBrowserCursor? Next, bool IsTrash = false,
    string FolderTitle = "Files", string PageKind = "Folder",
    IReadOnlyList<Guid>? FavouriteIds = null, FilesOrganisation? Organisation = null,
    IReadOnlyDictionary<string, string>? ItemSections = null,
    IReadOnlyDictionary<string, string>? ItemOrganisationTypes = null,
    IReadOnlyList<Guid>? ReviewedItemIds = null)
{
    // Navigation entries are metadata from the same authorized store revision.
    // They are never candidates for Open, rename or other selection operations.
    public IReadOnlyList<HostedItemId> RestoreOnly { get; internal init; } = [];
    public IReadOnlyList<HostedItemMetadata> Locations { get; internal init; } = [];
    public IReadOnlyDictionary<HostedItemId, string> LibraryApps { get; internal init; } =
        new Dictionary<HostedItemId, string>();
    public IReadOnlyList<HostedItemMetadata> Ancestors { get; internal init; } = [];
    public IReadOnlyList<FilesArtifactReference> Artifacts { get; internal init; } = [];
    // Presentation metadata is scoped to folders already present in this issued page.
    public IReadOnlyDictionary<Guid, string> FolderColors { get; internal init; } = new Dictionary<Guid, string>();
}

/// <summary>Canonical metadata navigation bound to the actor captured at the original host click.
/// Cursor revisions pin the real Files state, rather than inferring stability from names or timestamps.</summary>
public sealed partial class FilesNativeBrowserService(NativeFilesWorkspaceAuthority workspaces,
    IAuthenticatedResourceActorSource actors, ResourceAuthorizationService resources,
    ICompatibilityPackageContentSource packages)
{
    /// <summary>Synthetic navigation identities for the personal Recent/Favourites places.
    /// They are never item identities; ListAsync branches on them before folder validation.</summary>
    public static readonly Guid RecentFolderId = Guid.Parse("f17e5a01-0000-4000-8000-000000000001");
    public static readonly Guid FavouritesFolderId = Guid.Parse("f17e5a01-0000-4000-8000-000000000002");

    private sealed record OriginalPage(NativeFilesWorkspace Workspace, AuthenticatedResourceActor Actor,
        FilesStoreEvidence? LibraryEvidence = null);
    private readonly ConditionalWeakTable<FilesNativeBrowserPage, OriginalPage> _originalPages = new();
    private readonly FilesOriginalChildFolderReadSource? _originalFolders;
    private ResourceAuthorizationService OriginalMailResources => resources;

    /// <summary>Identity observation only; canonical read methods still authorize every operation.</summary>
    public bool IsBoundToOriginalComposition(NativeFilesWorkspaceAuthority expectedWorkspaces,
        IAuthenticatedResourceActorSource expectedActors, ResourceAuthorizationService expectedResources,
        ICompatibilityPackageContentSource expectedPackages)
        => ReferenceEquals(workspaces, expectedWorkspaces) && ReferenceEquals(actors, expectedActors)
            && ReferenceEquals(resources, expectedResources) && ReferenceEquals(packages, expectedPackages);


    public FilesNativeBrowserService(NativeFilesWorkspaceAuthority workspaces, IAuthenticatedResourceActorSource actors,
        ResourceAuthorizationService resources, ICompatibilityPackageContentSource packages,
        FilesOriginalChildFolderReadSource originalFolders) : this(workspaces, actors, resources, packages)
    { _originalFolders = originalFolders ?? throw new ArgumentNullException(nameof(originalFolders)); }

    /// <summary>Filter for the destination picker only. The create owner independently
    /// validates the live folder, actor, revision and review before any write.</summary>
    public bool IsRegisteredBoardFolder(FilesNativeBrowserPage page, HostedItemMetadata row,
        AuthenticatedResourceActor actor) => !page.IsTrash && row.Kind == HostedItemKind.Folder &&
        _originalPages.TryGetValue(page, out var issued) && issued.Actor == actor &&
        issued.Workspace.Configuration.StoreId == page.StoreID &&
        issued.Workspace.Configuration.AppFolders.TryGetValue("boards", out var folder) &&
        folder == row.Id && page.Items.Any(item => ReferenceEquals(item, row));

    public bool HasOriginalStacksSelection(FilesNativeBrowserPage originalPage, HostedItemMetadata originalRow,
        AuthenticatedResourceActor originalActor, bool directChildOnly = false)
        => _originalFolders is not null && _originalPages.TryGetValue(originalPage, out var retained) &&
            retained.Actor == originalActor && retained.Workspace.Configuration.StoreId == originalPage.StoreID &&
            retained.Workspace.Configuration.AppFolders.TryGetValue("stacks", out var root) && root.Value != Guid.Empty &&
            (!directChildOnly || originalPage.ParentID == root.Value && originalRow.ParentId == root) &&
            !originalPage.IsTrash && originalRow.Kind == HostedItemKind.Folder && originalRow.Id != root && originalRow.CurrentRevisionId is not null &&
            originalPage.Items.Any(row => ReferenceEquals(row, originalRow));

    public async Task<FilesNativeFolderReadLease> ReadOriginalStacksSelectionAsync(FilesNativeBrowserPage originalPage,
        HostedItemMetadata originalRow, AuthenticatedResourceActor originalActor, Func<bool> originalLifetime,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(originalLifetime);
        if (!HasOriginalStacksSelection(originalPage, originalRow, originalActor) || !originalLifetime() ||
            !_originalPages.TryGetValue(originalPage, out var retained))
            throw new UnauthorizedAccessException("Select an original privately issued registered Stacks child.");
        bool Current() => originalLifetime() && HasOriginalStacksSelection(originalPage, originalRow, originalActor);
        var lease = await _originalFolders!.ReadConfiguredChildAsync(retained.Workspace, "stacks", originalRow.Id.Value,
            originalRow.CurrentRevisionId!.Value.ToString(), Current, token).ConfigureAwait(false);
        try
        {
            await lease.RevalidateAsync(token).ConfigureAwait(false);
            var evidence = await retained.Workspace.Provider.GetStoreEvidenceAsync(originalPage.StoreID, token).ConfigureAwait(false);
            await lease.RevalidateAsync(token).ConfigureAwait(false);
            if (!Current() || evidence.StoreId != originalPage.StoreID || evidence.Revision != originalPage.StoreRevision)
                throw new UnauthorizedAccessException("The original selected Stacks page retired or changed.");
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    public Task<FilesNativeBrowserPage> ListAsync(AuthenticatedResourceActor originalActor,
        Guid? parentID = null, string search = "", FilesNativeBrowserCursor? cursor = null,
        CancellationToken token = default, Guid? expectedStoreId = null, bool isTrash = false)
        => ListCoreAsync(originalActor, parentID, search, cursor, token, expectedStoreId, isTrash, includeNavigation: false);

    public Task<FilesNativeBrowserPage> ListForBrowserAsync(AuthenticatedResourceActor originalActor,
        Guid? parentID = null, string search = "", FilesNativeBrowserCursor? cursor = null,
        CancellationToken token = default, Guid? expectedStoreId = null, bool isTrash = false)
        => ListCoreAsync(originalActor, parentID, search, cursor, token, expectedStoreId, isTrash, includeNavigation: true);

    private async Task<FilesNativeBrowserPage> ListCoreAsync(AuthenticatedResourceActor originalActor, Guid? parentID,
        string search, FilesNativeBrowserCursor? cursor, CancellationToken token, Guid? expectedStoreId,
        bool isTrash, bool includeNavigation)
    {
        ArgumentNullException.ThrowIfNull(originalActor);
        expectedStoreId ??= cursor?.StoreID;
        if (expectedStoreId == Guid.Empty) throw new ArgumentException("Retain the original Files store UUID.");
        ArgumentNullException.ThrowIfNull(search);
        if (parentID == Guid.Empty || isTrash && parentID is not null)
            throw new ArgumentException("Select a canonical folder.");
        var workspace = await RequireWorkspaceAsync(originalActor, expectedStoreId, token).ConfigureAwait(false);
        var before = await workspace.Provider.GetStoreEvidenceAsync(workspace.Configuration.StoreId, token).ConfigureAwait(false);
        if (cursor is not null && (cursor.OriginalActor != originalActor || cursor.StoreID != before.StoreId ||
            cursor.StoreRevision != before.Revision || cursor.ParentID != parentID || cursor.Search != search || cursor.IsTrash != isTrash))
            throw new InvalidOperationException("This Files page changed. Refresh before continuing.");
        var isRecent = parentID == RecentFolderId;
        var isFavourites = parentID == FavouritesFolderId;
        HostedItemMetadata? currentFolder = null;
        var folderTitle = isTrash ? "Trash" : isRecent ? "Recent" : isFavourites ? "Favourites" : "Files";
        if (parentID is { } parent && !isRecent && !isFavourites)
        {
            var result = await workspace.Provider.GetAsync(new(parent), token).ConfigureAwait(false);
            if (!result.IsSuccess || result.Value!.Kind != HostedItemKind.Folder)
                throw new InvalidOperationException("The canonical folder is unavailable.");
            await RequireMetadataAsync(result.Value, originalActor, workspace.Configuration.StoreId, token).ConfigureAwait(false);
            currentFolder = result.Value;
            folderTitle = currentFolder.Name;
        }
        FilesPage<HostedItemMetadata> page;
        IReadOnlyList<HostedItemId> restoreOnly = [];
        if (isTrash)
        {
            var trash = await workspace.Provider.ListTrashForOriginalStoreAsync(before.StoreId,
                search, cursor?.Offset, 100, token).ConfigureAwait(false);
            restoreOnly = Array.AsReadOnly(trash.Items.Where(entry => entry.RestoreOnly).Select(entry => entry.Metadata.Id).ToArray());
            page = new(trash.Items.Select(entry => entry.Metadata).ToArray(), trash.NextPageToken);
        }
        else if (isRecent || isFavourites)
        {
            var all = await TraverseAllItemsAsync(workspace, token).ConfigureAwait(false);
            IEnumerable<HostedItemMetadata> scoped = all;
            if (search.Length > 0)
                scoped = scoped.Where(item => item.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
            if (isRecent)
                scoped = scoped.OrderByDescending(item => item.ModifiedAt).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
            else
            {
                var favourites = (await PresentationStoreFor(workspace).ListFavouriteIdsAsync(token).ConfigureAwait(false))
                    .Select(id => id.Value).ToHashSet();
                scoped = scoped.Where(item => favourites.Contains(item.Id.Value))
                    .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
            }
            page = new(scoped.Take(100).ToArray(), null);
        }
        else
        {
            page = await workspace.Provider.ListAsync(parentID is { } id ? new HostedItemId(id) : null,
                // A typed search scopes to this folder and below; an empty query is the folder listing itself.
                new FilesSearchQuery(search, Limit: 100, Recursive: search.Length > 0), cursor?.Offset, token).ConfigureAwait(false);
            // Adopt-on-read (lane01/03 QA): apps such as Games and Build create project
            // folders on the filesystem (under their canonical app folder, or under a
            // top-level workspace folder such as Projects) without a catalogue record, so
            // they were invisible here. Register missing immediate child directories of
            // the listed folder as ordinary provider folders, then re-list once.
            if (cursor is null && search.Length == 0
                && await AdoptPhysicalChildrenAsync(workspace, parentID, page.Items, token).ConfigureAwait(false) > 0)
            {
                page = await workspace.Provider.ListAsync(parentID is { } adoptParentId ? new HostedItemId(adoptParentId) : null,
                    new FilesSearchQuery(search, Limit: 100, Recursive: false), null, token).ConfigureAwait(false);
                before = await workspace.Provider.GetStoreEvidenceAsync(workspace.Configuration.StoreId, token).ConfigureAwait(false);
            }
        }
        FilesOrganisation? organisation = null;
        IReadOnlyDictionary<string, string>? itemSections = null;
        IReadOnlyDictionary<string, string>? itemOrganisationTypes = null;
        if (!isTrash && !isRecent && !isFavourites && parentID is { } orgParentId)
        {
            organisation = await OrganisationStoreFor(workspace)
                .GetByFolderAsync(orgParentId.ToString("D"), token).ConfigureAwait(false);
            if (organisation is not null)
            {
                // Nested organisations retain their types (s6.B.a.iv.3): label
                // each item on this page that is itself an organisation folder
                // by its organisation type, so specialised views (Tree first)
                // can tell a nested organisation from an ordinary folder.
                var allOrganisations = await OrganisationStoreFor(workspace).ListAsync(token).ConfigureAwait(false);
                var typeByFolder = allOrganisations
                    .Where(candidate => candidate.FolderId is not null)
                    .ToDictionary(candidate => candidate.FolderId!, candidate => candidate.Type);
                itemOrganisationTypes = page.Items
                    .Where(item => typeByFolder.ContainsKey(item.Id.Value.ToString("D")))
                    .ToDictionary(item => item.Id.Value.ToString("D"),
                        item => typeByFolder[item.Id.Value.ToString("D")]);
            }
            if (organisation is not null && search.Length == 0)
            {
                var sectionRank = organisation.Sections.OrderBy(section => section.Order)
                    .Select((section, index) => (section.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
                var entryByItem = organisation.Entries.ToDictionary(entry => entry.ItemId, entry => entry);
                var ordered = page.Items
                    .OrderBy(item => entryByItem.TryGetValue(item.Id.Value.ToString("D"), out var entry)
                        && sectionRank.TryGetValue(entry.SectionId, out var rank) ? rank : sectionRank.Count)
                    .ThenBy(item => entryByItem.TryGetValue(item.Id.Value.ToString("D"), out var entry) ? entry.Order : int.MaxValue)
                    .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                page = new(ordered, page.NextPageToken);
                itemSections = ordered.ToDictionary(
                    item => item.Id.Value.ToString("D"),
                    item => organisation.SectionNameForItem(item.Id.Value.ToString("D")));
            }
        }
        foreach (var item in page.Items)
            await RequireMetadataAsync(item, originalActor, workspace.Configuration.StoreId, token, isTrash).ConfigureAwait(false);
        if (includeNavigation && !isTrash && !isRecent && !isFavourites && search.Length == 0 &&
            parentID is { } parentFolder)
            await RegisterDeviceFilesAsync(workspace, parentFolder, page.Items, token).ConfigureAwait(false);
        // Resolve the file's real owner while the page revision is pinned. File
        // names and extensions are not used to decide which app may receive it.
        var artifacts = new List<FilesArtifactReference>();
        if (includeNavigation && !isTrash)
        {
            foreach (var row in page.Items.Where(item => item.Kind == HostedItemKind.Artifact && item.CurrentRevisionId is not null))
            {
                var reference = await workspace.Provider.GetArtifactAsync(row.Id, token).ConfigureAwait(false);
                if (reference.IsSuccess && reference.Value is { } artifact && artifact.FileId == row.Id)
                    artifacts.Add(artifact);
            }
        }
        IReadOnlyList<HostedItemMetadata> locations = [], ancestors = [];
        if (includeNavigation)
            (locations, ancestors) = await ReadNavigationAsync(workspace, originalActor, currentFolder,
                parentID is null && !isTrash && search.Length == 0 && cursor is null ? page.Items : null, token).ConfigureAwait(false);
        var after = await workspace.Provider.GetStoreEvidenceAsync(workspace.Configuration.StoreId, token).ConfigureAwait(false);
        if (before.StoreId != workspace.Configuration.StoreId || after != before ||
            !ReferenceEquals((await RequireWorkspaceAsync(originalActor, expectedStoreId, token).ConfigureAwait(false)).Provider, workspace.Provider))
            throw new InvalidOperationException("Files changed during navigation. Refresh this folder.");
        var favouriteIds = (await PresentationStoreFor(workspace).ListFavouriteIdsAsync(token).ConfigureAwait(false))
            .Select(id => id.Value).ToArray();
        // Personal Stash reviewed state rides the issued page (Spec
        // s6.B.a.iv.9); it lives in the presentation store, never in the
        // shared organisation record.
        IReadOnlyList<Guid>? reviewedItemIds = null;
        if (organisation?.Type == FilesOrganisation.StashType && parentID is { } stashParentId)
            reviewedItemIds = (await PresentationStoreFor(workspace)
                .ListReviewedStashItemIdsAsync(new(stashParentId), token).ConfigureAwait(false))
                .Select(id => id.Value).ToArray();
        var displayedFolderIds = page.Items.Concat(locations).Concat(ancestors)
            .Where(item => item.Kind == HostedItemKind.Folder).Select(item => item.Id).Distinct();
        var folderColors = await PresentationStoreFor(workspace).GetColorsAsync(displayedFolderIds, token).ConfigureAwait(false);
        var issued = new FilesNativeBrowserPage(before.StoreId, before.Revision, parentID, Array.AsReadOnly(page.Items.ToArray()),
            page.NextPageToken is { } next ? new(before.StoreId, before.Revision, parentID, search, next, originalActor, isTrash) : null, isTrash, folderTitle,
            isRecent ? "Recent" : isFavourites ? "Favourites" : "Folder", favouriteIds, organisation, itemSections, itemOrganisationTypes, reviewedItemIds)
        {
            RestoreOnly = restoreOnly,
            Locations = locations,
            LibraryApps = LibraryAppsFor(workspace, locations),
            Ancestors = ancestors,
            Artifacts = artifacts.AsReadOnly(),
            FolderColors = folderColors
        };
        _originalPages.Add(issued, new(workspace, originalActor));
        return issued;
    }

    private static IReadOnlyDictionary<HostedItemId, string> LibraryAppsFor(
        NativeFilesWorkspace workspace, IReadOnlyList<HostedItemMetadata> locations) =>
        workspace.Configuration.AppFolders
            .Where(pair => locations.Any(folder => folder.Id == pair.Value))
            .GroupBy(pair => pair.Value).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Key);

    private async Task<(IReadOnlyList<HostedItemMetadata> Locations, IReadOnlyList<HostedItemMetadata> Ancestors)>
        ReadNavigationAsync(NativeFilesWorkspace workspace, AuthenticatedResourceActor actor, HostedItemMetadata? folder,
            IReadOnlyList<HostedItemMetadata>? displayedRoot, CancellationToken token,
            FilesOriginalReadSourceScope? original = null)
    {
        Task<T> Read<T>(Func<Task<T>> request) => original is null ? request() : original.Observe(request);
        // A sidebar read never adopts physical content or traverses the store. Use the
        // same bounded first page as Home. Hidden or inaccessible parents stop the trail.
        var root = displayedRoot ?? (await Read(() => workspace.Provider.ListAsync(null,
            new FilesSearchQuery("", Limit: 100, Recursive: false), null, token)).ConfigureAwait(false)).Items;
        var locations = new List<HostedItemMetadata>();
        foreach (var item in root.Where(row => row.Kind == HostedItemKind.Folder && row.ParentId is null)
                     .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (displayedRoot is null && !await CanShowAsync(item).ConfigureAwait(false)) continue;
            locations.Add(item);
        }
        var ancestors = new List<HostedItemMetadata>();
        var visited = new HashSet<Guid>();
        if (folder is not null) visited.Add(folder.Id.Value);
        while (folder?.ParentId is { } parent && ancestors.Count < 64 && visited.Add(parent.Value))
        {
            var candidate = await Read(() => workspace.Provider.GetAsync(parent, token)).ConfigureAwait(false);
            if (!candidate.IsSuccess || candidate.Value is not { Kind: HostedItemKind.Folder } ancestor ||
                !await CanShowAsync(ancestor).ConfigureAwait(false)) break;
            ancestors.Add(ancestor);
            folder = ancestor;
        }
        ancestors.Reverse();
        return (locations.AsReadOnly(), ancestors.AsReadOnly());

        async Task<bool> CanShowAsync(HostedItemMetadata item)
        {
            try
            {
                if (original is null)
                    await RequireMetadataAsync(item, actor, workspace.Configuration.StoreId, token).ConfigureAwait(false);
                else
                    await RequireOriginalDeveloperMetadataAsync(item, actor, workspace.Configuration.StoreId, original, token)
                        .ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                // Never continue in a different session in order to display a shortcut.
                if (original is null) await RequireWorkspaceAsync(actor, workspace.Configuration.StoreId, token).ConfigureAwait(false);
                else await RequireOriginalDeveloperWorkspaceAsync(actor, workspace.Configuration.StoreId, original, token).ConfigureAwait(false);
                return false;
            }
            return true;
        }
    }

    /// <summary>Registers immediate physical child directories and files of the listed
    /// folder that have no catalogue item yet (created directly on disk by their owning
    /// app: Games/Build project folders and the files inside them — B-03). Bounded and
    /// idempotent: names already listed are skipped, the provider transaction remains
    /// the authority for name conflicts, hidden/reparse-point entries are skipped, and
    /// folders with no resolvable physical directory (purely virtual catalogue folders)
    /// are never enumerated. Files are adopted through the provider's uploaded-content
    /// commit with a hash of the physical bytes and a reference relative to the owning
    /// app anchor (or workspace root), so the catalogue record points at the real file
    /// instead of copying it. `.9to1board` files are excluded: Boards owns a dedicated
    /// artifact publish contract for them (lane02 coordination), and a generic plain-file
    /// record would diverge from the board document identity. Returns the number adopted.</summary>
    private static async Task<int> AdoptPhysicalChildrenAsync(NativeFilesWorkspace workspace, Guid? parentId,
        IReadOnlyList<HostedItemMetadata> listed, CancellationToken token)
    {
        var physical = await ResolvePhysicalDirectoryAsync(workspace, parentId, token).ConfigureAwait(false);
        if (physical is null) return 0;
        try
        {
            if (!FilesPhysicalDirectory.IsDirectDirectory(physical)) return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 0; }
        var known = listed.Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var adopted = 0;
        string[] directories;
        try { directories = Directory.EnumerateDirectories(physical).ToArray(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 0; }
        foreach (var directory in directories.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).Take(100))
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
            if (name.Length == 0 || name is "." or ".." || name.StartsWith('.') || known.Contains(name)) continue;
            try { if (new DirectoryInfo(directory).LinkTarget is not null) continue; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            var now = DateTimeOffset.UtcNow;
            var operation = new FilesOperation(new(Guid.NewGuid()), workspace.Actor.ActorId, HostedItemId.New(),
                null, parentId is { } parent ? new HostedItemId(parent) : null, "CreateFolder", null, null,
                FilesOperationState.Pending, now, now, null, null);
            var created = await workspace.Provider.MutateAsync(operation, name, token).ConfigureAwait(false);
            if (created.IsSuccess) { adopted++; known.Add(name); }
        }
        // Physical files (B-03): project files created on disk by Games/Build were
        // invisible because adoption only registered directories. Adopt immediate
        // child files of folders that sit inside a resolvable anchor.
        if (parentId is { } adoptParentId)
        {
            string[] files;
            try { files = Directory.EnumerateFiles(physical).ToArray(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return adopted; }
            var anchor = await ResolvePhysicalAnchorAsync(workspace, adoptParentId, token).ConfigureAwait(false);
            var parentItem = await workspace.Provider.GetAsync(new(adoptParentId), token).ConfigureAwait(false);
            if (anchor is { } resolved && parentItem.IsSuccess && parentItem.Value is { Kind: HostedItemKind.Folder })
            {
                var precondition = new FilesItemRevisionPrecondition(new(adoptParentId), parentItem.Value.CurrentRevisionId);
                foreach (var file in files.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).Take(100))
                {
                    var name = Path.GetFileName(file);
                    if (name.Length == 0 || name is "." or ".." || name.StartsWith('.') || known.Contains(name)
                        || name.EndsWith(".9to1board", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".9to1board.bak", StringComparison.OrdinalIgnoreCase)) continue;
                    if (await HashPhysicalFileAsync(file, token).ConfigureAwait(false) is not { } hashed) continue;
                    var relative = Path.GetRelativePath(resolved.Directory, Path.GetFullPath(file))
                        .Replace('\\', '/');
                    if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathFullyQualified(relative)) continue;
                    var content = new FilesUploadedContent(HostedItemId.New(), new(adoptParentId), name,
                        PhysicalFileMimeType(name), new FilesRevisionId(Guid.NewGuid()), null,
                        workspace.Actor.ActorId, DateTimeOffset.UtcNow, hashed.Size, hashed.Hash, relative);
                    var committed = await workspace.Provider
                        .CommitUploadedContentAsync(content, [precondition], token).ConfigureAwait(false);
                    if (committed.IsSuccess) { adopted++; known.Add(name); }
                }
            }
        }
        return adopted;
    }

    /// <summary>The owning anchor for physical adoption: the canonical app folder
    /// binding containing the folder, or the workspace root when no app folder
    /// contains it (e.g. Build's top-level Projects). Content references for
    /// adopted files are relative to this directory.</summary>
    private static async Task<(Guid? AnchorFolderId, string Directory)?> ResolvePhysicalAnchorAsync(
        NativeFilesWorkspace workspace, Guid parentId, CancellationToken token)
    {
        var current = parentId;
        for (var depth = 0; depth < 16; depth++)
        {
            var appId = workspace.Configuration.AppFolders
                .FirstOrDefault(pair => pair.Value.Value == current).Key;
            if (appId is not null)
            {
                if (!Guid.TryParse(workspace.Actor.ProfileId, out var profile)) return null;
                var binding = await workspace.Directories.ResolveProfileAsync(profile, appId, token).ConfigureAwait(false);
                if (!binding.IsSuccess || binding.Value is null) return null;
                return (current, binding.Value.DirectoryPath);
            }
            var item = await workspace.Provider.GetAsync(new(current), token).ConfigureAwait(false);
            if (!item.IsSuccess || item.Value!.Kind != HostedItemKind.Folder) return null;
            if (item.Value.ParentId is not { } parent) return (null, workspace.Configuration.RootDirectory);
            current = parent.Value;
        }
        return null;
    }

    /// <summary>Hashes one physical file for adoption, bounded to 16 MiB and
    /// refusing links, unstable sizes and unreadable files (adoption simply
    /// skips them, leaving today's invisible behaviour for outliers).</summary>
    private static async Task<(long Size, string Hash)?> HashPhysicalFileAsync(string path, CancellationToken token)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null || info.Length < 0 || info.Length > 16 * 1024 * 1024) return null;
            token.ThrowIfCancellationRequested();
            await using var file = FilesOriginalArtifactFile.OpenRead(info.DirectoryName!, info.Name);
            var hash = await file.HashDeviceFileAsync(info.Length, token).ConfigureAwait(false);
            return (info.Length, hash);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static string? PhysicalFileMimeType(string name) =>
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".md" => "text/markdown",
            ".txt" or ".cs" or ".9to1game" or ".scene" or ".verse" or ".json" => "text/plain",
            _ => null
        };

    /// <summary>Resolves the physical directory backing a folder item by walking its
    /// catalogue ancestry to the workspace root or a canonical app-folder binding.
    /// Names along the chain are catalogue identities (single path components enforced
    /// by the provider), so the composed path stays inside the binding/root.</summary>
    private static async Task<string?> ResolvePhysicalDirectoryAsync(NativeFilesWorkspace workspace, Guid? parentId,
        CancellationToken token)
    {
        var names = new List<string>();
        var current = parentId;
        for (var depth = 0; depth < 16; depth++)
        {
            if (current is null)
                return names.Count == 0 ? workspace.Configuration.RootDirectory
                    : Path.Combine([workspace.Configuration.RootDirectory, .. names.AsEnumerable().Reverse()]);
            var appId = workspace.Configuration.AppFolders
                .FirstOrDefault(pair => pair.Value.Value == current.Value).Key;
            if (appId is not null)
            {
                if (!Guid.TryParse(workspace.Actor.ProfileId, out var profile)) return null;
                var binding = await workspace.Directories.ResolveProfileAsync(profile, appId, token).ConfigureAwait(false);
                if (!binding.IsSuccess || binding.Value is null) return null;
                return names.Count == 0 ? binding.Value.DirectoryPath
                    : Path.Combine([binding.Value.DirectoryPath, .. names.AsEnumerable().Reverse()]);
            }
            var item = await workspace.Provider.GetAsync(new(current.Value), token).ConfigureAwait(false);
            if (!item.IsSuccess || item.Value!.Kind != HostedItemKind.Folder) return null;
            if (!IsDeviceComponent(item.Value.Name)) return null;
            names.Add(item.Value.Name);
            current = item.Value.ParentId?.Value;
        }
        return null;
    }

    private static bool IsDeviceComponent(string name) => !string.IsNullOrWhiteSpace(name) &&
        !name.StartsWith('.') && !Path.IsPathRooted(name) && name.IndexOfAny(['/', '\\', '\0']) < 0 &&
        !(OperatingSystem.IsWindows() && (name.Contains(':') || name.EndsWith('.') || name.EndsWith(' ')));

    private static FilesFolderPresentationStore PresentationStoreFor(NativeFilesWorkspace workspace) =>
        new(Path.Combine(workspace.Configuration.RootDirectory,
            LocalWorkspaceFolders.MetadataFolderName, "presentations.json"));

    private static FilesOrganisationStore OrganisationStoreFor(NativeFilesWorkspace workspace) =>
        new(Path.Combine(workspace.Configuration.RootDirectory,
            LocalWorkspaceFolders.MetadataFolderName, "organisations.json"));

    // Bounded breadth-first walk of live items across every folder. Recent/Favourites are
    // personal projections over the same canonical identities; they never copy items.
    private static async Task<IReadOnlyList<HostedItemMetadata>> TraverseAllItemsAsync(
        NativeFilesWorkspace workspace, CancellationToken token)
    {
        var all = new List<HostedItemMetadata>();
        var seenFolders = new HashSet<Guid>();
        var frontier = new Queue<HostedItemId?>();
        frontier.Enqueue(null);
        while (frontier.TryDequeue(out var parentId))
        {
            string? pageToken = null;
            do
            {
                var page = await workspace.Provider.ListAsync(parentId, null, pageToken, token).ConfigureAwait(false);
                foreach (var item in page.Items)
                {
                    all.Add(item);
                    if (all.Count > 2000) return all;
                    if (item.Kind == HostedItemKind.Folder && seenFolders.Add(item.Id.Value))
                        frontier.Enqueue(item.Id);
                }
                pageToken = page.NextPageToken;
            } while (pageToken is not null);
        }
        return all;
    }

    /// <summary>Personal favourite toggle for an item displayed on the SAME issued page.
    /// Presentation-only state: no canonical revision, share or Home-review effect.</summary>
    public async Task SetNativeFavouriteAsync(FilesNativeBrowserPage page, HostedItemMetadata row,
        AuthenticatedResourceActor actor, bool favourite, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(page); ArgumentNullException.ThrowIfNull(row); ArgumentNullException.ThrowIfNull(actor);
        if (page.IsTrash || !_originalPages.TryGetValue(page, out var original) || original.Actor != actor
            || !page.Items.Any(item => ReferenceEquals(item, row)))
            throw new UnauthorizedAccessException("Retain the SAME original displayed Files page, actor and selection.");
        await RevalidateAsync(page, actor, token).ConfigureAwait(false);
        await PresentationStoreFor(original.Workspace).SetFavouriteAsync(row.Id, favourite, token).ConfigureAwait(false);
    }

    /// <summary>Set personal folder colour only for the original displayed folder and actor.</summary>
    public async Task SetNativeFolderColorAsync(FilesNativeBrowserPage page, HostedItemMetadata row,
        AuthenticatedResourceActor actor, string? color, Func<Task> requireCurrentSelection, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(page); ArgumentNullException.ThrowIfNull(row); ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(requireCurrentSelection);
        if (page.IsTrash || row.Kind != HostedItemKind.Folder || !_originalPages.TryGetValue(page, out var original)
            || original.Actor != actor || !page.Items.Any(item => ReferenceEquals(item, row)))
            throw new UnauthorizedAccessException("Retain the same displayed folder, Files page and actor.");
        await RevalidateAsync(page, actor, token).ConfigureAwait(false);
        await requireCurrentSelection().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await PresentationStoreFor(original.Workspace).SetAsync(row.Id, color, DateTimeOffset.UtcNow, actor.ActorId, token).ConfigureAwait(false);
    }

    /// <summary>Personal Stash reviewed toggle for an item displayed on the SAME
    /// issued page (Spec s6.B.a.iv.9). Presentation-only state, like favourites:
    /// no canonical revision, organisation record or Home-review effect.</summary>
    public async Task SetNativeStashReviewedAsync(FilesNativeBrowserPage page, HostedItemMetadata row,
        AuthenticatedResourceActor actor, bool reviewed, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(page); ArgumentNullException.ThrowIfNull(row); ArgumentNullException.ThrowIfNull(actor);
        if (page.IsTrash || !_originalPages.TryGetValue(page, out var original) || original.Actor != actor
            || !page.Items.Any(item => ReferenceEquals(item, row))
            || page.ParentID is not { } folderId)
            throw new UnauthorizedAccessException("Retain the SAME original displayed Files page, actor and selection.");
        await RevalidateAsync(page, actor, token).ConfigureAwait(false);
        await PresentationStoreFor(original.Workspace)
            .SetStashReviewedAsync(new(folderId), row.Id, reviewed, token).ConfigureAwait(false);
    }

    /// <summary>Retain the SAME privately issued page's Home/configuration observation.
    /// This callback grants no access and never resolves a replacement Files workspace.</summary>
    public async ValueTask<Func<CancellationToken, ValueTask<bool>>> CaptureOriginalPageReadCheckAsync(
        FilesNativeBrowserPage originalPage, AuthenticatedResourceActor originalActor,
        Func<bool> originalLifetime, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(originalPage);
        ArgumentNullException.ThrowIfNull(originalActor);
        ArgumentNullException.ThrowIfNull(originalLifetime);
        if (!_originalPages.TryGetValue(originalPage, out var retained) ||
            retained.Actor != originalActor ||
            retained.Workspace.Configuration.StoreId != originalPage.StoreID)
            throw new UnauthorizedAccessException("Retain the SAME privately issued original Files page.");
        bool Paired()
        {
            try
            {
                return originalLifetime() && _originalPages.TryGetValue(originalPage, out var current) &&
                    ReferenceEquals(current, retained) && current.Actor == originalActor &&
                    current.Workspace.Configuration.StoreId == originalPage.StoreID;
            }
            catch { return false; }
        }
        if (!Paired()) throw new UnauthorizedAccessException("The original Files page retired.");
        var check = await workspaces.CaptureOriginalReadCheckAsync(retained.Workspace, Paired, token)
            .ConfigureAwait(false);
        if (!Paired() || !await check(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The original Files Home binding retired.");
        return async currentToken => Paired() && await check(currentToken).ConfigureAwait(false) && Paired();
    }

    /// <summary>Close-only retained page owner check over the same actor/page/store. It allows only
    /// canonical additive workspace app-folder backfill, never a replacement workspace or page.</summary>
    public async ValueTask<Func<CancellationToken, ValueTask<bool>>> CaptureOriginalPageCloseCheckAsync(
        FilesNativeBrowserPage originalPage, AuthenticatedResourceActor originalActor,
        Func<bool> originalLifetime, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(originalPage);
        ArgumentNullException.ThrowIfNull(originalActor);
        ArgumentNullException.ThrowIfNull(originalLifetime);
        if (!_originalPages.TryGetValue(originalPage, out var retained) ||
            retained.Actor != originalActor ||
            retained.Workspace.Configuration.StoreId != originalPage.StoreID)
            throw new UnauthorizedAccessException("Retain the SAME privately issued original Files page.");
        bool Paired()
        {
            try
            {
                return originalLifetime() && _originalPages.TryGetValue(originalPage, out var current) &&
                    ReferenceEquals(current, retained) && current.Actor == originalActor &&
                    current.Workspace.Configuration.StoreId == originalPage.StoreID;
            }
            catch { return false; }
        }
        if (!Paired()) throw new UnauthorizedAccessException("The original Files page retired.");
        var check = await workspaces.CaptureOriginalReadCloseCheckAsync(retained.Workspace, Paired, token)
            .ConfigureAwait(false);
        if (!Paired() || !await check(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The original Files Home binding retired.");
        return async currentToken => Paired() && await check(currentToken).ConfigureAwait(false) && Paired();
    }

    /// <summary>Resolve the canonical parent of the original current folder; names never determine identity.</summary>
    public async Task<(Guid? ID, string Title)> GetParentAsync(FilesNativeBrowserPage originalPage,
        AuthenticatedResourceActor originalActor, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(originalPage);
        if (originalPage.ParentID is not { } currentFolderID)
            throw new InvalidOperationException("The Files root has no parent folder.");
        await RevalidateAsync(originalPage, originalActor, token).ConfigureAwait(false);
        var workspace = await RequireWorkspaceAsync(originalActor, originalPage.StoreID, token).ConfigureAwait(false);
        var current = await workspace.Provider.GetAsync(new(currentFolderID), token).ConfigureAwait(false);
        if (!current.IsSuccess || current.Value!.Kind != HostedItemKind.Folder)
            throw new InvalidOperationException("The original canonical folder is unavailable.");
        await RequireMetadataAsync(current.Value, originalActor, originalPage.StoreID, token).ConfigureAwait(false);
        (Guid? ID, string Title) destination = (null, "Files");
        if (current.Value.ParentId is { } parentID)
        {
            var parent = await workspace.Provider.GetAsync(parentID, token).ConfigureAwait(false);
            if (!parent.IsSuccess || parent.Value!.Kind != HostedItemKind.Folder)
                throw new InvalidOperationException("The canonical parent folder is unavailable.");
            await RequireMetadataAsync(parent.Value, originalActor, originalPage.StoreID, token).ConfigureAwait(false);
            destination = (parent.Value.Id.Value, parent.Value.Name);
        }
        await RevalidateAsync(originalPage, originalActor, token).ConfigureAwait(false);
        if (!ReferenceEquals((await RequireWorkspaceAsync(originalActor, originalPage.StoreID, token).ConfigureAwait(false)).Provider, workspace.Provider))
            throw new UnauthorizedAccessException("The Files provider changed during parent navigation.");
        return destination;
    }

    public async Task RevalidateAsync(FilesNativeBrowserPage page, AuthenticatedResourceActor originalActor,
        CancellationToken token)
    {
        if (!await IsListingCurrentAsync(page, originalActor, token).ConfigureAwait(false))
            throw new InvalidOperationException("The displayed Files folder changed.");
    }

    /// <summary>Ordinary navigation may encounter a newer store revision after another
    /// application saves. False means the old listing must be replaced. It never
    /// authorises an operation on a selected item, a mutation or a second attempt.</summary>
    public async Task<bool> IsListingCurrentAsync(FilesNativeBrowserPage page,
        AuthenticatedResourceActor originalActor, CancellationToken token)
    {
        var workspace = await RequireWorkspaceAsync(originalActor, page.StoreID, token).ConfigureAwait(false);
        var evidence = await workspace.Provider.GetStoreEvidenceAsync(page.StoreID, token).ConfigureAwait(false);
        if (page.StoreID != evidence.StoreId)
            throw new UnauthorizedAccessException("The Files workspace changed.");
        if (page.StoreRevision != evidence.Revision) return false;
        foreach (var item in page.Items)
            await RequireMetadataAsync(item, originalActor, page.StoreID, token, page.IsTrash).ConfigureAwait(false);
        foreach (var entry in page.Locations.Concat(page.Ancestors).DistinctBy(row => row.Id))
            if (!page.Items.Any(row => ReferenceEquals(row, entry)))
                await RequireMetadataAsync(entry, originalActor, page.StoreID, token).ConfigureAwait(false);
        if (await workspace.Provider.GetStoreEvidenceAsync(page.StoreID, token).ConfigureAwait(false) != evidence)
            return false;
        if (!ReferenceEquals(workspace.Provider,
                (await RequireWorkspaceAsync(originalActor, page.StoreID, token).ConfigureAwait(false)).Provider))
            throw new UnauthorizedAccessException("The Files provider changed.");
        return true;
    }

    public async Task<CompatibilityPackageSource> ReadPackageSelectionAsync(FilesNativeBrowserPage originalPage, HostedItemMetadata displayed,
        AuthenticatedResourceActor originalActor, long maximumBytes, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(originalPage);
        if (!originalPage.Items.Contains(displayed))
            throw new InvalidOperationException("Select an item from the original displayed Files page.");
        await RevalidateAsync(originalPage, originalActor, token).ConfigureAwait(false);
        var workspace = await RequireWorkspaceAsync(originalActor, originalPage.StoreID, token).ConfigureAwait(false);
        if (workspace.Configuration.StoreId != originalPage.StoreID)
            throw new UnauthorizedAccessException("The original Files store changed.");
        await RequireMetadataAsync(displayed, originalActor, originalPage.StoreID, token).ConfigureAwait(false);
        if (displayed.Kind != HostedItemKind.File)
            throw new InvalidOperationException("Select a canonical package file.");
        var content = await workspace.Provider.GetCurrentArtifactContentAsync(displayed.Id, token).ConfigureAwait(false);
        if (!content.IsSuccess) throw new InvalidOperationException("The selected file has no immutable content.");
        await using var lease = await packages.ReadAsync(originalPage.StoreID, originalActor, displayed.Id.Value,
            content.Value!.Revision.Id.ToString(), maximumBytes, token).ConfigureAwait(false);
        if (lease.Source.StoreId != originalPage.StoreID || lease.Source.ObservedActor != originalActor || lease.Source.Name != displayed.Name ||
            lease.Source.MetadataRevision != displayed.CurrentRevisionId?.ToString())
            throw new InvalidOperationException("The original selected file changed.");
        await lease.RevalidateAsync(token).ConfigureAwait(false);
        await RequireWorkspaceAsync(originalActor, originalPage.StoreID, token).ConfigureAwait(false);
        await RevalidateAsync(originalPage, originalActor, token).ConfigureAwait(false);
        if (!ReferenceEquals((await RequireWorkspaceAsync(originalActor, originalPage.StoreID, token).ConfigureAwait(false)).Provider, workspace.Provider))
            throw new UnauthorizedAccessException("The original Files provider changed.");
        return lease.Source;
    }

    private async Task<NativeFilesWorkspace> RequireWorkspaceAsync(AuthenticatedResourceActor originalActor, Guid? expectedStoreId,
        CancellationToken token)
    {
        if (await actors.GetCurrentAsync(token).ConfigureAwait(false) != originalActor)
            throw new UnauthorizedAccessException("The original Files session changed.");
        var workspace = expectedStoreId is { } originalStore
            ? await workspaces.GetCurrentAsync(originalStore, token).ConfigureAwait(false)
            : await workspaces.GetCurrentAsync(token).ConfigureAwait(false);
        if (workspace?.Actor != originalActor || await actors.GetCurrentAsync(token).ConfigureAwait(false) != originalActor)
            throw new UnauthorizedAccessException("The original session has no verified Files binding. Set up Files in Home.");
        return workspace;
    }

    private async Task RequireMetadataAsync(HostedItemMetadata item, AuthenticatedResourceActor originalActor,
        Guid expectedStoreId, CancellationToken token, bool isTrash = false)
    {
        if (await resources.AuthorizeAsync(isTrash ? "files.browser.trash.read" : "files.browser.read", [new("files.item", item.Id.ToString(),
            item.CurrentRevisionId?.ToString() ?? "uncommitted", ResourceAccess.Read)], token).ConfigureAwait(false) != originalActor)
            throw new UnauthorizedAccessException("The original session cannot read this canonical Files item.");
        var workspace = await RequireWorkspaceAsync(originalActor, expectedStoreId, token).ConfigureAwait(false);
        var current = isTrash
            ? await workspace.Provider.GetTrashedForOriginalStoreAsync(expectedStoreId, item.Id, token).ConfigureAwait(false)
            : await workspace.Provider.GetAsync(item.Id, token).ConfigureAwait(false);
        if (!current.IsSuccess || current.Value != item)
            throw new InvalidOperationException("The displayed canonical Files item changed.");
    }
}
