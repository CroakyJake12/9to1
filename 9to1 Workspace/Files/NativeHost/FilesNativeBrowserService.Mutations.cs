using System.Text.Json;
using System.Runtime.CompilerServices;
using Haven.Application;
using Haven.Application.Compatibility;
using HavenOS.Apps.Dev;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Files.NativeHost;

public sealed record FilesNativeBrowserMutationOutcome(FilesResult<FilesOperation>? Operation,
    bool AwaitingHomeReview, bool AuditRecorded, string Message)
{
    // Used only by the owning cut reservation's typed, pre-capability no-effect
    // check. Not a provider receipt, audit, ordinary exception or approval.
    public bool RefusedBeforeAdmission { get; internal init; }
}

// Correctable errors from the name field, before review and before any effect.
public sealed class FilesNameException(string message) : ArgumentException(message);

public sealed partial class FilesNativeBrowserService
{
    private readonly HomeResourceOperationBroker? _mutationBroker;
    private IFilesCanonicalOperationRecorder? _canonicalRecorder;
    private IFilesCanonicalSearch? _canonicalSearch;
    private IFilesCanonicalRetentionGate? _canonicalRetentionGate;
    private IFilesCanonicalSharing? _canonicalSharing;

    public void AttachCanonicalSharing(IFilesCanonicalSharing sharing)
    {
        ArgumentNullException.ThrowIfNull(sharing);
        var prior = Interlocked.CompareExchange(ref _canonicalSharing, sharing, null);
        if (prior is not null && !ReferenceEquals(prior, sharing))
            throw new InvalidOperationException("The Files canonical V10 sharing is already attached.");
    }

    public async Task EnsureCanonicalSharingItemAsync(Guid itemId, string name, Guid? parentId, Guid storeId,
        string kind, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var sharing = _canonicalSharing ?? throw new NotSupportedException("Canonical V10 sharing is unavailable in this runtime.");
        await sharing.EnsureItemAsync(itemId, name, parentId, storeId, kind, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<FilesCanonicalGrant>> ListCanonicalGrantsAsync(Guid itemId, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var sharing = _canonicalSharing;
        return sharing is null ? [] : await sharing.ListGrantsAsync(itemId, token).ConfigureAwait(false);
    }

    public async Task<FilesCanonicalGrant> GrantCanonicalAsync(Guid itemId, string recipient, string role, CancellationToken token = default)
    {
        var sharing = _canonicalSharing ?? throw new NotSupportedException("Canonical V10 sharing is unavailable in this runtime.");
        return await sharing.GrantAsync(itemId, recipient, role, token).ConfigureAwait(false);
    }

    public async Task<bool> RevokeCanonicalGrantAsync(Guid itemId, string grantId, CancellationToken token = default)
    {
        var sharing = _canonicalSharing ?? throw new NotSupportedException("Canonical V10 sharing is unavailable in this runtime.");
        return await sharing.RevokeAsync(itemId, grantId, token).ConfigureAwait(false);
    }

    /// <summary>Attach the one canonical V10 search supplied by the trusted composition root.</summary>
    public void AttachCanonicalSearch(IFilesCanonicalSearch search)
    {
        ArgumentNullException.ThrowIfNull(search);
        var prior = Interlocked.CompareExchange(ref _canonicalSearch, search, null);
        if (prior is not null && !ReferenceEquals(prior, search))
            throw new InvalidOperationException("The Files canonical V10 search is already attached.");
    }

    /// <summary>Attach the one canonical V10 retention gate supplied by the trusted composition root.</summary>
    public void AttachCanonicalRetentionGate(IFilesCanonicalRetentionGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        var prior = Interlocked.CompareExchange(ref _canonicalRetentionGate, gate, null);
        if (prior is not null && !ReferenceEquals(prior, gate))
            throw new InvalidOperationException("The Files canonical V10 retention gate is already attached.");
    }

    public async Task<IReadOnlyList<FilesCanonicalSearchResult>> SearchCanonicalAsync(string query, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        token.ThrowIfCancellationRequested();
        var search = _canonicalSearch;
        return search is null ? [] : await search.SearchAsync(query.Trim(), token).ConfigureAwait(false);
    }

    public async Task<FilesCanonicalAnchorResolution> ResolveCanonicalAnchorAsync(string resultId, string anchorId, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var search = _canonicalSearch;
        if (search is null || string.IsNullOrWhiteSpace(resultId) || string.IsNullOrWhiteSpace(anchorId))
            return new(false, "unavailable", null, "Canonical search is unavailable; refresh the search.");
        return await search.ResolveAnchorAsync(resultId, anchorId, token).ConfigureAwait(false);
    }

    /// <summary>Attach the one canonical V10 recorder supplied by the trusted composition root.
    /// It cannot be replaced after attachment.</summary>
    public void AttachCanonicalRecorder(IFilesCanonicalOperationRecorder recorder)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        var prior = Interlocked.CompareExchange(ref _canonicalRecorder, recorder, null);
        if (prior is not null && !ReferenceEquals(prior, recorder))
            throw new InvalidOperationException("The Files canonical V10 recorder is already attached.");
    }
    private sealed class ActualOperationObservation
    {
        private FilesResult<FilesOperation>? _result;
        internal FilesResult<FilesOperation>? Read() => Volatile.Read(ref _result);
        internal void Capture(FilesResult<FilesOperation> actualReturnedResult)
        {
            var prior = Interlocked.CompareExchange(ref _result, actualReturnedResult, null);
            if (prior is not null && !ReferenceEquals(prior, actualReturnedResult))
                throw new InvalidOperationException("The original actual Files result cannot be replaced.");
        }
    }
    // Readonly private issuer cell; no caller can fabricate a returned provider ACK.
    private readonly ConditionalWeakTable<PreparedMutation, ActualOperationObservation> _issuedNativeMutations = new();

    private FilesResult<FilesOperation>? ReadObservedOperation(PreparedMutation original)
    {
        DemandNativeMutation(original);
        return _issuedNativeMutations.GetValue(original, _ => throw new UnauthorizedAccessException()).Read();
    }

    private void DemandNativeMutation(PreparedMutation original)
    {
        if (!ReferenceEquals(original.Issuer, this) || !_issuedNativeMutations.TryGetValue(original, out _))
            throw new UnauthorizedAccessException("Only the SAME privately issued native Files mutation is available.");
    }

    public FilesNativeBrowserService(NativeFilesWorkspaceAuthority workspaces,
        IAuthenticatedResourceActorSource actors, ResourceAuthorizationService resources,
        ICompatibilityPackageContentSource packages, FilesOriginalChildFolderReadSource originalFolders,
        HomeResourceOperationBroker? mutationBroker) : this(workspaces, actors, resources, packages, originalFolders)
        => _mutationBroker = mutationBroker;

    // The shared native Dev composition keeps its SAME durable project store while
    // supplying this SAME optional Home broker. Legacy owners remain unchanged.
    public FilesNativeBrowserService(NativeFilesWorkspaceAuthority workspaces,
        IAuthenticatedResourceActorSource actors, ResourceAuthorizationService resources,
        ICompatibilityPackageContentSource packages, FilesOriginalChildFolderReadSource originalFolders,
        FileDeveloperWorkspaceStore originalDeveloperProjects, HomeResourceOperationBroker? mutationBroker)
        : this(workspaces, actors, resources, packages, originalFolders, originalDeveloperProjects)
        => _mutationBroker = mutationBroker;

    public bool HasNativeMutationOwner => _mutationBroker is not null;
    public bool CanRenameNativeSelection(FilesNativeBrowserPage page, HostedItemMetadata row) =>
        !page.IsTrash && CanChangeNativeSelection(page, row);
    public bool CanDeleteNativeSelection(FilesNativeBrowserPage page, HostedItemMetadata row) =>
        !page.IsTrash && CanChangeNativeSelection(page, row);
    public bool CanMoveNativeSelection(FilesNativeBrowserPage page, HostedItemMetadata row) =>
        !page.IsTrash && CanChangeNativeSelection(page, row);
    public bool CanRestoreNativeSelection(FilesNativeBrowserPage page, HostedItemMetadata row) =>
        page.IsTrash && CanChangeNativeSelection(page, row);
    public bool CanCopyNativeSelection(FilesNativeBrowserPage page, HostedItemMetadata row) =>
        !page.IsTrash && page.ParentID is { } parent && row.ParentId?.Value == parent &&
        row.Kind is HostedItemKind.Folder or HostedItemKind.File && !IsBoardDocumentCandidate(row) &&
        CanChangeNativeSelection(page, row);
    public bool CanPurgeNativeSelection(FilesNativeBrowserPage page, HostedItemMetadata row) =>
        page.IsTrash && !page.RestoreOnly.Contains(row.Id) && CanChangeNativeSelection(page, row);
    // Keep-both naming for a duplicate, computed against the displayed page. The provider
    // transaction is the authority and repeats this policy for post-review races.
    private static string UniqueCopyName(FilesNativeBrowserPage page, HostedItemMetadata source)
    {
        var sourceName = source.Name;
        bool Taken(string candidate) => page.Items.Any(item =>
            item.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase));
        if (!Taken(sourceName)) return sourceName;
        var dot = sourceName.LastIndexOf('.');
        var (stem, extension) = dot > 0 && source.Kind == HostedItemKind.File ? (sourceName[..dot], sourceName[dot..]) : (sourceName, string.Empty);
        var attempt = 0;
        string candidate = sourceName;
        while (Taken(candidate) && attempt < 1000)
        {
            attempt++;
            candidate = attempt == 1 ? $"{stem} (copy){extension}" : $"{stem} (copy {attempt}){extension}";
        }
        return candidate;
    }

    private bool CanChangeNativeSelection(FilesNativeBrowserPage page, HostedItemMetadata row) =>
        HasNativeMutationOwner && _originalPages.TryGetValue(page, out var original)
        && page.Items.Any(item => ReferenceEquals(item, row)) && row.CurrentRevisionId is not null
        && !original.Workspace.Configuration.AppFolders.Values.Contains(row.Id);

    /// <summary>Private original page/operation custody. Displayed request metadata is not
    /// an execution grant; only the SAME broker may begin, claim and fence its actual commit.</summary>
    public sealed class PreparedMutation
    {
        internal readonly FilesNativeBrowserService Issuer;
        internal readonly NativeFilesWorkspace Workspace;
        internal readonly FilesNativeBrowserPage Page;
        internal readonly FilesNativeBrowserPage? DestinationPage;
        internal readonly string? DestinationName;
        internal HavenMoveReservation? HavenCutMove;
        internal string? DeviceParent { get; init; }
        internal FilesOriginalArtifactFile.DeviceMove? DeviceMove { get; init; }
        internal readonly AuthenticatedResourceActor Actor;
        internal readonly FilesOperation OriginalOperation;
        internal readonly string Name;
        internal readonly IReadOnlyList<ResourceScope> Scopes;
        internal readonly IReadOnlyList<FilesItemRevisionPrecondition> Parents;
        internal readonly JsonElement Arguments;
        internal readonly Func<bool> Lifetime;
        internal readonly object Gate = new();
        internal Task<FilesNativeBrowserMutationOutcome>? ActualApply;
        internal HomeResourceExecutionCapability? Capability;
        internal HomeExecutionOutcome? OriginalOutcome;
        internal int ReviewAttempts;
        internal bool Retired;
        internal PreparedMutation(FilesNativeBrowserService issuer, NativeFilesWorkspace workspace,
            FilesNativeBrowserPage page, AuthenticatedResourceActor actor, FilesOperation operation,
            string name, IReadOnlyList<ResourceScope> scopes, IReadOnlyList<FilesItemRevisionPrecondition> parents,
            JsonElement arguments, Func<bool> lifetime, HomePermissionAuthorization approval,
            FilesNativeBrowserPage? destinationPage = null, string? destinationName = null)
        { Issuer = issuer; Workspace = workspace; Page = page; Actor = actor; OriginalOperation = operation;
            Name = name; Scopes = scopes; Parents = parents; Arguments = arguments; Lifetime = lifetime; Approval = approval;
            DestinationPage = destinationPage; DestinationName = destinationName; }
        public HomePermissionAuthorization Approval { get; }
        /// <summary>SAME actual provider return, retained before cleanup/audit. Observation grants no effect replay.</summary>
        public FilesResult<FilesOperation>? ObservedOperation => Issuer.ReadObservedOperation(this);
        public string Description => OriginalOperation.Operation switch
        {
            "CreateFolder" => $"New folder: {Name}",
            "CreateProject" => $"New project: {Name}",
            "CreateTree" => $"New tree: {Name}",
            "CreateSmart" => $"New smart: {Name}",
            "CreateTimeline" => $"New timeline: {Name}",
            "CreatePipeline" => $"New pipeline: {Name}",
            "CreateCatalogue" => $"New catalogue: {Name}",
            "CreateStash" => $"New stash: {Name}",
            "CreateMatrix" => $"New matrix: {Name}",
            "CreateSheet" => $"New sheet: {Name}",

            "AddOrganisationSection" => $"Add section: {Name}",
            "MoveOrganisationItem" => $"Move to section: {Name}",
            "AddSmartRule" => $"Add rule ‘{Name}’",
            "RemoveSmartRule" => $"Remove rule ‘{Name}’",
            "SetSmartMode" => $"Set rules mode: {Name}",
            "SetTimelineDateSource" => $"Set date source: {Name}",
            "SetTimelineAssignedDate" => $"Assign date {Name}",
            "SetTimelineDeadlineDate" => $"Set deadline {Name}",
            "AddCatalogueField" => $"Add field: {Name}",
            "SetCatalogueLocalValue" => $"Set local value {Name}",
            "SetSheetOpeningPolicy" => $"Set opening policy: {Name}",
            "RemoveSheetAppearance" => $"Remove appearance: {Name}",
            "ConnectTreeItem" => $"Connect under: {Name}",
            "DisconnectTreeItem" => $"Disconnect item: {Name}",
            "ReorderStashItem" => $"Reorder entry {Name}",
            "RenameOrganisationSection" => $"Rename section to: {Name}",
            "AddMatrixColumn" => $"Add column: {Name}",
            "AssignMatrixColumn" => $"Assign column {Name}",
            "RemoveMatrixColumn" => $"Remove column: {Name}",
            "RemoveOrganisationSection" => $"Remove section: {Name}",
            "SortOrganisationSectionItems" => $"Sort section by: {Name}",
            "PinSmartItem" => $"Pin item: {Name}",
            "UnpinSmartItem" => $"Unpin item: {Name}",
            "Delete" => $"Move to Trash: {Name}. Contents remain recoverable.",
            "Restore" => $"Restore to original folder: {Name}",
            "Move" => $"Move ‘{Name}’ to ‘{DestinationName}’",
            "Copy" => $"Duplicate as: {Name}",
            "Purge" => $"Delete permanently: {Name}",
            "Share.Revoke" or "Share.Grant" => Issuer.DescribeNativeShareMutation(this),
            _ => $"Rename to: {Name}"
        };
        public bool HasObservedOutcome { get { lock (Gate) return OriginalOutcome is not null; } }
    }

    public void RetireNativeMutationReview(PreparedMutation sameOriginal)
    {
        DemandNativeMutation(sameOriginal);
        lock (sameOriginal.Gate)
        {
            if (sameOriginal.Capability is not null || sameOriginal.ActualApply is { IsCompleted: false })
                throw new InvalidOperationException("The original execution must settle before review retirement.");
            sameOriginal.Retired = true; // No execution was acquired. This is not a Home approval or terminal audit.
        }
        // Release only this exact unclaimed cut reservation. Refusing a review
        // is not a committed move, nor does it consume the original cut.
        if (sameOriginal.HavenCutMove is { } cut)
            ReleaseHavenReservation(cut, committed: false, uncertain: false);
    }

    public Task<PreparedMutation> PrepareNativeMutationAsync(FilesNativeBrowserPage samePage,
        HostedItemMetadata? sameRow, AuthenticatedResourceActor sameActor, string operation, string name,
        Func<bool> originalLifetime, string sessionId, CancellationToken token = default)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actual = PrepareAfterPublicationAsync(start.Task, samePage, sameRow, sameActor, operation,
            name, originalLifetime, sessionId, token);
        start.SetResult(); return actual;
    }

    private async Task<PreparedMutation> PrepareAfterPublicationAsync(Task start,
        FilesNativeBrowserPage page, HostedItemMetadata? row, AuthenticatedResourceActor actor,
        string operation, string name, Func<bool> lifetime, string sessionId, CancellationToken token)
    {
        await start.ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(lifetime);
        var broker = _mutationBroker ?? throw new NotSupportedException("Home-reviewed Files editing is not configured.");
        if (operation is "CreateFolder" or "Rename" &&
            (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name is "." or ".." ||
             operation == "CreateFolder" && (name.StartsWith('.') || name.EndsWith('.') || name.EndsWith(' ')) ||
             name.Any(c => char.IsControl(c) || "/\\<>:\"|?*".Contains(c))))
            throw new FilesNameException("Use a name without hidden prefixes, trailing spaces or path characters.");
        if (operation is not ("CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet" or "Rename" or "Delete" or "Restore" or "Copy" or "Purge" or "AddOrganisationSection" or "MoveOrganisationItem" or "AddSmartRule" or "RemoveSmartRule" or "SetSmartMode" or "SetTimelineDateSource" or "SetTimelineAssignedDate" or "SetTimelineDeadlineDate" or "AddCatalogueField" or "SetCatalogueLocalValue" or "SetSheetOpeningPolicy" or "RemoveSheetAppearance" or "ConnectTreeItem" or "DisconnectTreeItem" or "ReorderStashItem" or "RenameOrganisationSection" or "AddMatrixColumn" or "AssignMatrixColumn" or "RemoveMatrixColumn" or "RemoveOrganisationSection" or "SortOrganisationSectionItems" or "PinSmartItem" or "UnpinSmartItem") || string.IsNullOrWhiteSpace(name)
            || operation is "CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet" or "Rename" && (name.Length > 255 || name is "." or ".."
                || name.Any(character => char.IsControl(character) || "/\\<>:\"|?*".Contains(character)))
            || string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 256)
            throw new ArgumentException("Choose a supported operation and a single bounded file name.");
        if ((operation is "AddOrganisationSection" or "MoveOrganisationItem" or "RenameOrganisationSection") && (name.Length > 255 || name is "." or ".."
                || name.Any(character => char.IsControl(character) || "/\\<>:\"|?*".Contains(character))))
            throw new ArgumentException("Choose a single bounded section name.");
        // A Smart rule term is stored comma-separated inside the semicolon
        // key=value Settings string, so the separators themselves and '=' are
        // refused rather than silently corrupting neighbouring settings.
        if (operation is "AddSmartRule" or "RemoveSmartRule" && (name.Trim().Length is 0 or > 100
                || name.Any(character => char.IsControl(character) || ",;=".Contains(character))))
            throw new ArgumentException("Choose a single bounded rule term without separators.");
        if (operation == "SetSmartMode" && !name.Equals("All", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("Any", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose the All or Any rules mode.");
        if (operation == "SetTimelineDateSource" && !TimelineDateSources.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a supported Timeline date source.");
        if (operation == "AddCatalogueField" && !TryParseCatalogueField(name, out _, out _, out _, out var fieldError))
            throw new ArgumentException(fieldError);
        if (operation == "SetCatalogueLocalValue" && !TryParseCatalogueLocalValueName(name, out _, out _, out var localValueError))
            throw new ArgumentException(localValueError);
        if (operation == "SetSheetOpeningPolicy" && !SheetOpeningPolicies.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Choose the Pop-up or Owning app opening policy.");
        if (operation is "AddMatrixColumn" or "RemoveMatrixColumn" && (name.Trim().Length is 0 or > 40
                || name.Any(character => char.IsControl(character) || ",;=".Contains(character))))
            throw new ArgumentException("Choose a single bounded column name without separators.");
        if (operation == "SortOrganisationSectionItems" && !name.Trim().Equals("Name", StringComparison.OrdinalIgnoreCase)
                && !name.Trim().Equals("Modified", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose the Name or Modified sort mode.");
        if (operation == "ReorderStashItem" && !name.Trim().Equals("up", StringComparison.OrdinalIgnoreCase)
                && !name.Trim().Equals("down", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose the up or down reorder direction.");
        if (operation is "SetTimelineAssignedDate" or "SetTimelineDeadlineDate" && !DateOnly.TryParseExact(name.Trim(),
                "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            throw new ArgumentException("Enter the date as yyyy-MM-dd.");
        if (!lifetime() || !_originalPages.TryGetValue(page, out var original) || original.Actor != actor)
            throw new UnauthorizedAccessException("Retain the SAME original displayed Files page and actor.");
        if (page.IsTrash != (operation is "Restore" or "Purge"))
            throw new InvalidOperationException("Restore or permanently delete an original Trash selection; other changes require a live folder.");
        await RevalidateAsync(page, actor, token).ConfigureAwait(false);
        var workspace = original.Workspace;
        HostedItemMetadata scopeItem;
        string? renameFromSection = null;
        string? removeReassignTo = null;
        var removeMatrixUnassignedCount = 0;
        var parents = new List<FilesItemRevisionPrecondition>();
        if (operation == "AddMatrixColumn")
        {
            // Metadata-only reviewed mutation (Spec s6.B.a.iv.11): the Matrix
            // organisation folder is the scope and its revision the
            // precondition; the column name must not already be configured.
            if (row is not null || page.ParentID is not { } columnParentId || page.Organisation is not { } columnOrganisation
                || columnOrganisation.Type != FilesOrganisation.MatrixType
                || columnOrganisation.FolderId != columnParentId.ToString("D"))
                throw new InvalidOperationException("Open a Matrix organisation folder before adding a column.");
            var columnName = name.Trim();
            if (MatrixColumns(columnOrganisation).Any(existing =>
                    existing.Equals(columnName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"‘{columnName}’ is already a column of this Matrix. Choose another name.");
            var columnParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(columnParentId), token).ConfigureAwait(false);
            scopeItem = columnParent.IsSuccess && columnParent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? columnParent.Value : throw new InvalidOperationException("The original Matrix organisation folder is unavailable.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else if (operation == "AssignMatrixColumn")
        {
            // The selected item is placed in a configured column cell (Spec
            // s6.B.a.iv.11); the item itself and its row entry are untouched.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } assignColumnParentId || page.Organisation is not { } assignColumnOrganisation
                || assignColumnOrganisation.Type != FilesOrganisation.MatrixType
                || assignColumnOrganisation.FolderId != assignColumnParentId.ToString("D"))
                throw new InvalidOperationException("Select an item in this Matrix before assigning its column.");
            if (!MatrixColumns(assignColumnOrganisation).Any(column =>
                    column.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"‘{name.Trim()}’ is not a column of this Matrix. Add the column first or choose another name.");
            var assignColumnParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(assignColumnParentId), token).ConfigureAwait(false);
            if (!assignColumnParent.IsSuccess || assignColumnParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original Matrix organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(assignColumnParent.Value.Id, assignColumnParent.Value.CurrentRevisionId));
        }
        else if (operation == "RemoveMatrixColumn")
        {
            // Reviewed mutation (Spec s6.B.a.iv.11): deleting a column axis
            // is reviewed with its reassignment effect named - items assigned
            // to the removed column become unassigned; appearances and rows
            // are preserved. The last remaining column cannot be removed.
            if (row is not null || page.ParentID is not { } removeColumnParentId || page.Organisation is not { } removeColumnOrganisation
                || removeColumnOrganisation.Type != FilesOrganisation.MatrixType
                || removeColumnOrganisation.FolderId != removeColumnParentId.ToString("D"))
                throw new InvalidOperationException("Open a Matrix organisation folder before removing a column.");
            var removeColumns = MatrixColumns(removeColumnOrganisation);
            if (removeColumns.Length < 2)
                throw new InvalidOperationException("The last remaining column of this Matrix cannot be removed.");
            if (!removeColumns.Any(column => column.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"‘{name.Trim()}’ is not a column of this Matrix. Type an existing column name.");
            removeMatrixUnassignedCount = MatrixCellColumns(removeColumnOrganisation).Values
                .Count(column => column.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            var removeColumnParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(removeColumnParentId), token).ConfigureAwait(false);
            scopeItem = removeColumnParent.IsSuccess && removeColumnParent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? removeColumnParent.Value : throw new InvalidOperationException("The original Matrix organisation folder is unavailable.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else if (operation == "SortOrganisationSectionItems")
        {
            // Reviewed mutation (Spec s6.B.a.iv.2): sorts the items of the
            // selected item's Project section by Name or by Modified
            // (newest first), materializing explicit entry orders.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } sortParentId || page.Organisation is not { } sortOrganisation
                || sortOrganisation.Type != FilesOrganisation.ProjectType
                || sortOrganisation.FolderId != sortParentId.ToString("D"))
                throw new InvalidOperationException("Select an item in a Project section before sorting it.");
            renameFromSection = page.ItemSections is not null
                && page.ItemSections.TryGetValue(row.Id.Value.ToString("D"), out var placedSort)
                ? placedSort : sortOrganisation.SectionNameForItem(row.Id.Value.ToString("D"));
            var sortParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(sortParentId), token).ConfigureAwait(false);
            if (!sortParent.IsSuccess || sortParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(sortParent.Value.Id, sortParent.Value.CurrentRevisionId));
        }
        else if (operation == "RemoveOrganisationSection")
        {
            // Reviewed mutation (Spec s6.B.a.iv.2/.iv.11): removes the section
            // holding the selected item in a Project or Matrix organisation,
            // reassigning its entries to the first remaining section. The
            // last remaining section cannot be removed.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } removeParentId || page.Organisation is not { } removeOrganisation
                || (removeOrganisation.Type != FilesOrganisation.ProjectType
                    && removeOrganisation.Type != FilesOrganisation.MatrixType)
                || removeOrganisation.FolderId != removeParentId.ToString("D"))
                throw new InvalidOperationException("Select an item in a Project or Matrix organisation before removing its section.");
            if (removeOrganisation.Sections.Count < 2)
                throw new InvalidOperationException("This organisation has only one section; it cannot be removed.");
            renameFromSection = page.ItemSections is not null
                && page.ItemSections.TryGetValue(row.Id.Value.ToString("D"), out var placedRemove)
                ? placedRemove : removeOrganisation.SectionNameForItem(row.Id.Value.ToString("D"));
            removeReassignTo = removeOrganisation.Sections
                .Where(section => !section.Name.Equals(renameFromSection, StringComparison.OrdinalIgnoreCase))
                .OrderBy(section => section.Order).First().Name;
            var removeParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(removeParentId), token).ConfigureAwait(false);
            if (!removeParent.IsSuccess || removeParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(removeParent.Value.Id, removeParent.Value.CurrentRevisionId));
        }
        else if (operation == "RenameOrganisationSection")
        {
            // Reviewed mutation (Spec s6.B.a.iv.2/.iv.11): renames the section
            // holding the selected item in a Project or Matrix organisation.
            // Section identity (and therefore every entry membership) is
            // preserved; only the display name changes.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } renameParentId || page.Organisation is not { } renameOrganisation
                || (renameOrganisation.Type != FilesOrganisation.ProjectType
                    && renameOrganisation.Type != FilesOrganisation.MatrixType)
                || renameOrganisation.FolderId != renameParentId.ToString("D"))
                throw new InvalidOperationException("Select an item in a Project or Matrix organisation before renaming its section.");
            renameFromSection = page.ItemSections is not null
                && page.ItemSections.TryGetValue(row.Id.Value.ToString("D"), out var placedSection)
                ? placedSection : renameOrganisation.SectionNameForItem(row.Id.Value.ToString("D"));
            var newSectionName = name.Trim();
            if (renameFromSection.Equals(newSectionName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"‘{renameFromSection}’ is already this item’s section name. Choose another name.");
            if (renameOrganisation.Sections.Any(section =>
                    section.Name.Equals(newSectionName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"‘{newSectionName}’ is already a section of this organisation. Choose another name.");
            var renameParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(renameParentId), token).ConfigureAwait(false);
            if (!renameParent.IsSuccess || renameParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(renameParent.Value.Id, renameParent.Value.CurrentRevisionId));
        }
        else if (operation == "ReorderStashItem")
        {
            // Reviewed mutation (Spec s6.B.a.iv.9): moves the selected entry
            // one place up/down in the Stash sequence. The organisation folder
            // revision is the precondition; the item itself is untouched.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } reorderParentId || page.Organisation is not { } reorderOrganisation
                || reorderOrganisation.Type != FilesOrganisation.StashType
                || reorderOrganisation.FolderId != reorderParentId.ToString("D"))
                throw new InvalidOperationException("Select an entry in this Stash before reordering it.");
            var sequenceIds = page.Items.Select(item => item.Id.Value.ToString("D")).ToArray();
            var reorderIndex = Array.IndexOf(sequenceIds, row.Id.Value.ToString("D"));
            var direction = name.Trim().ToLowerInvariant();
            if (direction == "up" && reorderIndex <= 0)
                throw new InvalidOperationException($"‘{row.Name}’ is already the first entry in this Stash.");
            if (direction == "down" && reorderIndex >= sequenceIds.Length - 1)
                throw new InvalidOperationException($"‘{row.Name}’ is already the last entry in this Stash.");
            var reorderParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(reorderParentId), token).ConfigureAwait(false);
            if (!reorderParent.IsSuccess || reorderParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original Stash organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(reorderParent.Value.Id, reorderParent.Value.CurrentRevisionId));
        }
        else if (operation == "SetSheetOpeningPolicy")
        {
            // Metadata-only reviewed mutation (Spec s6.B.a.v.3): the Sheet
            // organisation folder is the scope and its current revision the
            // precondition; switching to the already-current policy is refused.
            if (row is not null || page.ParentID is not { } policyParentId || page.Organisation is not { } policyOrganisation
                || policyOrganisation.Type != FilesOrganisation.SheetType
                || policyOrganisation.FolderId != policyParentId.ToString("D"))
                throw new InvalidOperationException("Open a Sheet organisation folder before switching its opening policy.");
            var targetPolicy = SheetOpeningPolicies.First(policy =>
                policy.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (SheetOpeningPolicyOf(policyOrganisation) == targetPolicy)
                throw new InvalidOperationException($"This Sheet already uses the {targetPolicy} opening policy.");
            var policyParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(policyParentId), token).ConfigureAwait(false);
            scopeItem = policyParent.IsSuccess && policyParent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? policyParent.Value : throw new InvalidOperationException("The original Sheet organisation folder is unavailable.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else if (operation == "AddCatalogueField")
        {
            // Metadata-only reviewed mutation (Spec s6.B.a.iv.8): the Catalogue
            // organisation folder is the scope and its current revision the
            // precondition; the field display name must not already exist.
            if (row is not null || page.ParentID is not { } fieldParentId || page.Organisation is not { } fieldOrganisation
                || fieldOrganisation.Type != FilesOrganisation.CatalogueType
                || fieldOrganisation.FolderId != fieldParentId.ToString("D"))
                throw new InvalidOperationException("Open a Catalogue organisation folder before adding a field.");
            TryParseCatalogueField(name, out var display, out _, out _, out _);
            if (CatalogueFieldDefinitions(fieldOrganisation).Any(existing =>
                    existing.Display.Equals(display, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"‘{display}’ is already a field of this catalogue. Choose another field name.");
            var fieldParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(fieldParentId), token).ConfigureAwait(false);
            scopeItem = fieldParent.IsSuccess && fieldParent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? fieldParent.Value : throw new InvalidOperationException("The original Catalogue organisation folder is unavailable.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else if (operation == "SetCatalogueLocalValue")
        {
            // Reviewed mutation (Spec s6.B.a.iv.8): editing a local field
            // value (rating/note) affects only this catalogue's entry; the
            // original item and other catalogues using it are untouched.
            // The name-box text is Field=value for a plain (unmapped) field.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } localParentId || page.Organisation is not { } localOrganisation
                || localOrganisation.Type != FilesOrganisation.CatalogueType
                || localOrganisation.FolderId != localParentId.ToString("D"))
                throw new InvalidOperationException("Select an entry in this catalogue before setting a local value.");
            if (!TryParseCatalogueLocalValueName(name, out var localField, out _, out var localError)
                || !CataloguePlainFieldDisplays(localOrganisation).Any(display =>
                    display.Equals(localField, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(localError.Length > 0 ? localError
                    : $"‘{localField}’ is not a plain local field of this catalogue. Add it as a plain field first.");
            var canonicalLocalField = CataloguePlainFieldDisplays(localOrganisation)
                .First(display => display.Equals(localField, StringComparison.OrdinalIgnoreCase));
            if (canonicalLocalField.Equals("Rating", StringComparison.OrdinalIgnoreCase)
                && (!int.TryParse(name[(name.IndexOf('=') + 1)..].Trim(), out var rating) || rating is < 1 or > 5))
                throw new InvalidOperationException("Enter a rating from 1 to 5 as Rating=<1-5>.");
            var localParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(localParentId), token).ConfigureAwait(false);
            if (!localParent.IsSuccess || localParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original catalogue organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(localParent.Value.Id, localParent.Value.CurrentRevisionId));
        }
        else if (operation == "SetTimelineDateSource")
        {
            // Metadata-only reviewed mutation (Spec s6.B.a.iv.5): the Timeline
            // organisation folder is the scope and its current revision the
            // precondition; switching to the already-current source is refused.
            if (row is not null || page.ParentID is not { } sourceParentId || page.Organisation is not { } sourceOrganisation
                || sourceOrganisation.Type != FilesOrganisation.TimelineType
                || sourceOrganisation.FolderId != sourceParentId.ToString("D"))
                throw new InvalidOperationException("Open a Timeline organisation folder before switching its date source.");
            var targetSource = TimelineDateSources.First(source =>
                source.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (TimelineDateSourceOf(sourceOrganisation) == targetSource)
                throw new InvalidOperationException($"This Timeline already uses the {targetSource} date source.");
            var sourceParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(sourceParentId), token).ConfigureAwait(false);
            scopeItem = sourceParent.IsSuccess && sourceParent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? sourceParent.Value : throw new InvalidOperationException("The original Timeline organisation folder is unavailable.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else if (operation == "SetTimelineAssignedDate")
        {
            // The selected item gets a local Assigned date (Spec s6.B.a.iv.5);
            // its source-derived Created/Modified metadata is never rewritten.
            // The organisation folder revision is the precondition.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } assignParentId || page.Organisation is not { } assignOrganisation
                || assignOrganisation.Type != FilesOrganisation.TimelineType
                || assignOrganisation.FolderId != assignParentId.ToString("D"))
                throw new InvalidOperationException("Select an item in this Timeline before assigning its date.");
            var assignParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(assignParentId), token).ConfigureAwait(false);
            if (!assignParent.IsSuccess || assignParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original Timeline organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(assignParent.Value.Id, assignParent.Value.CurrentRevisionId));
        }
        else if (operation == "SetTimelineDeadlineDate")
        {
            // The selected item gets a local Deadline date (Spec s6.B.a.iv.5):
            // an explicit owning-metadata operation on this Timeline only;
            // source-derived Created/Modified metadata is never rewritten
            // and Assigned placements are untouched.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } deadlineParentId || page.Organisation is not { } deadlineOrganisation
                || deadlineOrganisation.Type != FilesOrganisation.TimelineType
                || deadlineOrganisation.FolderId != deadlineParentId.ToString("D"))
                throw new InvalidOperationException("Select an item in this Timeline before setting its deadline.");
            var deadlineParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(deadlineParentId), token).ConfigureAwait(false);
            if (!deadlineParent.IsSuccess || deadlineParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original Timeline organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(deadlineParent.Value.Id, deadlineParent.Value.CurrentRevisionId));
        }
        else if (operation == "SetSmartMode")
        {
            // Metadata-only reviewed mutation (Spec s6.B.a.iv.4): the Smart
            // organisation folder is the scope and its current revision the
            // precondition; switching to the already-current mode is refused.
            if (row is not null || page.ParentID is not { } modeParentId || page.Organisation is not { } modeOrganisation
                || modeOrganisation.Type != FilesOrganisation.SmartType
                || modeOrganisation.FolderId != modeParentId.ToString("D"))
                throw new InvalidOperationException("Open a Smart organisation folder before switching its rules mode.");
            if (SmartModeOf(modeOrganisation).Equals(name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"This Smart organisation already uses the {SmartModeOf(modeOrganisation)} rules mode.");
            var modeParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(modeParentId), token).ConfigureAwait(false);
            scopeItem = modeParent.IsSuccess && modeParent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? modeParent.Value : throw new InvalidOperationException("The original Smart organisation folder is unavailable.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else if (operation == "RemoveSmartRule")
        {
            // Metadata-only reviewed mutation (Spec s6.B.a.iv.4): removing a
            // rule term from the Smart organisation; the term must be saved.
            if (row is not null || page.ParentID is not { } removeParentId || page.Organisation is not { } removeOrganisation
                || removeOrganisation.Type != FilesOrganisation.SmartType
                || removeOrganisation.FolderId != removeParentId.ToString("D"))
                throw new InvalidOperationException("Open a Smart organisation folder before removing a rule.");
            var removeTerm = name.Trim();
            if (!SmartRuleTerms(removeOrganisation).Any(existing =>
                    existing.Equals(removeTerm, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"‘{removeTerm}’ is not a rule of this Smart organisation. Refresh and try again.");
            var removeParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(removeParentId), token).ConfigureAwait(false);
            scopeItem = removeParent.IsSuccess && removeParent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? removeParent.Value : throw new InvalidOperationException("The original Smart organisation folder is unavailable.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else if (operation == "AddSmartRule")
        {
            // Metadata-only reviewed mutation (Spec s6.B.a.iv.4): the Smart
            // organisation folder is the scope and its current revision the
            // precondition; the rule term must not already be saved.
            if (row is not null || page.ParentID is not { } smartParentId || page.Organisation is not { } smartOrganisation
                || smartOrganisation.Type != FilesOrganisation.SmartType
                || smartOrganisation.FolderId != smartParentId.ToString("D"))
                throw new InvalidOperationException("Open a Smart organisation folder before adding a rule.");
            var term = name.Trim();
            if (SmartRuleTerms(smartOrganisation).Any(existing =>
                    existing.Equals(term, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"‘{term}’ is already a rule of this Smart organisation. Choose another rule.");
            var smartParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(smartParentId), token).ConfigureAwait(false);
            scopeItem = smartParent.IsSuccess && smartParent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? smartParent.Value : throw new InvalidOperationException("The original Smart organisation folder is unavailable.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else if (operation is "PinSmartItem" or "UnpinSmartItem")
        {
            // The selected item is pinned/unpinned in the Smart organisation
            // only; the item and its contents are untouched. The organisation
            // folder revision is the precondition, as for MoveOrganisationItem.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } pinParentId || page.Organisation is not { } pinOrganisation
                || pinOrganisation.Type != FilesOrganisation.SmartType
                || pinOrganisation.FolderId != pinParentId.ToString("D") || name != row.Name)
                throw new InvalidOperationException("Select an item in this Smart organisation before pinning or unpinning it.");
            var pinned = SmartPinIds(pinOrganisation).Contains(row.Id.Value.ToString("D"));
            if (operation == "PinSmartItem" && pinned)
                throw new InvalidOperationException($"‘{row.Name}’ is already pinned in this Smart organisation.");
            if (operation == "UnpinSmartItem" && !pinned)
                throw new InvalidOperationException($"‘{row.Name}’ is not pinned in this Smart organisation.");
            var pinParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(pinParentId), token).ConfigureAwait(false);
            if (!pinParent.IsSuccess || pinParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original Smart organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(pinParent.Value.Id, pinParent.Value.CurrentRevisionId));
        }
        else if (operation == "RemoveSheetAppearance")
        {
            // Reviewed mutation (Spec s6.B.a.v.4/iii.2): removing a Sheet
            // appearance deletes only that placement (recorded in the Sheet
            // settings); the original item and Contents membership are
            // untouched - a distinct operation from deleting the source.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } sheetParentId || page.Organisation is not { } sheetOrganisation
                || sheetOrganisation.Type != FilesOrganisation.SheetType
                || sheetOrganisation.FolderId != sheetParentId.ToString("D") || name != row.Name)
                throw new InvalidOperationException("Select an appearance in this Sheet before removing it.");
            if (SheetRemovedAppearanceIds(sheetOrganisation).Contains(row.Id.Value.ToString("D")))
                throw new InvalidOperationException($"‘{row.Name}’ has no appearance left to remove in this Sheet.");
            var sheetParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(sheetParentId), token).ConfigureAwait(false);
            if (!sheetParent.IsSuccess || sheetParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original Sheet organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(sheetParent.Value.Id, sheetParent.Value.CurrentRevisionId));
        }
        else if (operation is "ConnectTreeItem" or "DisconnectTreeItem")
        {
            // Reviewed mutations (Spec s6.B.a.iv.3): connecting a group under
            // another item is an editor action on this Tree only; invalid
            // cycles are rejected here before saving. Disconnect removes
            // only the selected item's connection.
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } treeParentId || page.Organisation is not { } treeOrganisation
                || treeOrganisation.Type != FilesOrganisation.TreeType
                || treeOrganisation.FolderId != treeParentId.ToString("D"))
                throw new InvalidOperationException("Select an item in this Tree before connecting or disconnecting it.");
            var connections = TreeConnections(treeOrganisation);
            var childId = row.Id.Value.ToString("D");
            if (operation == "DisconnectTreeItem")
            {
                if (name != row.Name)
                    throw new InvalidOperationException("Select an item in this Tree before disconnecting it.");
                if (!connections.ContainsKey(childId))
                    throw new InvalidOperationException($"‘{row.Name}’ is not connected under another item in this Tree.");
            }
            else
            {
                var parent = page.Items.SingleOrDefault(item =>
                    item.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
                if (parent is null || ReferenceEquals(parent, row))
                    throw new InvalidOperationException($"‘{name.Trim()}’ is not another item in this Tree. Type the exact name of the item to connect under.");
                var parentId = parent.Id.Value.ToString("D");
                if (connections.TryGetValue(childId, out var currentParent)
                    && currentParent.Equals(parentId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"‘{row.Name}’ is already connected under ‘{parent.Name}’ in this Tree.");
                if (TreeWouldCycle(connections, childId, parentId))
                    throw new InvalidOperationException($"Connecting ‘{row.Name}’ under ‘{parent.Name}’ would create a cycle in this Tree.");
            }
            var treeParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(treeParentId), token).ConfigureAwait(false);
            if (!treeParent.IsSuccess || treeParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original Tree organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(treeParent.Value.Id, treeParent.Value.CurrentRevisionId));
        }
        else if (operation == "MoveOrganisationItem")
        {
            // The selected item is the scope; the organisation folder revision is
            // the precondition. Destination is an existing section by exact name
            // other than the item's current section (no-op moves are refused here).
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || page.ParentID is not { } moveParentId || page.Organisation is not { } moveOrganisation
                || moveOrganisation.FolderId != moveParentId.ToString("D"))
                throw new InvalidOperationException("Select an item in this organisation before moving it between sections.");
            if (!moveOrganisation.Sections.Any(section => section.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                || (page.ItemSections is not null && page.ItemSections.TryGetValue(row.Id.Value.ToString("D"), out var placedHere)
                        ? placedHere : moveOrganisation.SectionNameForItem(row.Id.Value.ToString("D")))
                    .Equals(name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"‘{name}’ is not another section of this organisation. Refresh and try again.");
            var moveParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(moveParentId), token).ConfigureAwait(false);
            if (!moveParent.IsSuccess || moveParent.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                throw new InvalidOperationException("The original organisation folder is unavailable.");
            scopeItem = row;
            parents.Add(new(moveParent.Value.Id, moveParent.Value.CurrentRevisionId));
        }
        else if (operation == "AddOrganisationSection")
        {
            // Metadata-only reviewed mutation: the organisation folder is the scope,
            // its current revision is the precondition, and the section name must
            // not collide with an existing section on this page.
            if (row is not null || page.ParentID is not { } sectionParentId || page.Organisation is not { } organisation
                || organisation.FolderId != sectionParentId.ToString("D"))
                throw new InvalidOperationException("Open an organisation folder before adding a section.");
            if (organisation.Sections.Any(section => section.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"‘{name}’ is already a section of this organisation. Choose another name.");
            var sectionParent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(sectionParentId), token).ConfigureAwait(false);
            scopeItem = sectionParent.IsSuccess && sectionParent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? sectionParent.Value : throw new InvalidOperationException("The original organisation folder is unavailable.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else if (operation is "CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet")
        {
            if (row is not null || page.ParentID is not { } parentId)
                throw new InvalidOperationException("Open a folder before creating a child folder.");
            var parent = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(parentId), token).ConfigureAwait(false);
            scopeItem = parent.IsSuccess && parent.Value is { Kind: HostedItemKind.Folder, CurrentRevisionId: not null }
                ? parent.Value : throw new InvalidOperationException("The original destination folder is unavailable.");
            if (page.Items.Any(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new FilesNameException($"‘{name}’ already exists in this folder. Choose another name.");
            parents.Add(new(scopeItem.Id, scopeItem.CurrentRevisionId));
        }
        else
        {
            if (row is null || !page.Items.Any(item => ReferenceEquals(item, row)) || row.CurrentRevisionId is null
                || workspace.Configuration.AppFolders.Values.Contains(row.Id))
                throw new InvalidOperationException("Select an original item; configured App folders keep their registered names.");
            if (operation is "Delete" or "Restore" or "Purge" && name != row.Name)
                throw new InvalidOperationException("Retain the original selected item name for this review.");
            // Fail fast on a name collision visible on this page, before spending a Home
            // review on an operation the provider transaction would refuse. The provider
            // repeats the check inside the commit transaction for races beyond the page.
            if (operation == "Rename" && page.Items.Any(item => !ReferenceEquals(item, row)
                && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new FilesNameException($"‘{name}’ already exists in this folder. Choose another name.");
            if (operation == "Copy" && !CanCopyNativeSelection(page, row))
                throw new FilesNameException("Open the original folder to duplicate an ordinary file.");
            scopeItem = row;
            var parent = operation == "Copy" ? page.ParentID : row.ParentId?.Value;
            if (parent is { } parentId)
            {
                var parentResult = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(parentId), token).ConfigureAwait(false);
                if (!parentResult.IsSuccess || parentResult.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null })
                    throw new InvalidOperationException("The original parent folder is unavailable. Restore it before restoring this item.");
                parents.Add(new(parentResult.Value.Id, parentResult.Value.CurrentRevisionId));
            }
        }
        var now = DateTimeOffset.UtcNow;
        // Copy keeps both items: uniquify the displayed name against this page now; the
        // provider transaction repeats the policy for any race after review.
        var effectiveName = operation == "Copy" ? UniqueCopyName(page, scopeItem) : name;
        var itemId = operation is "CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet" ? HostedItemId.New() : scopeItem.Id;
        var intent = new FilesOperation(new(Guid.NewGuid()), actor.ActorId, itemId, scopeItem.ParentId,
            operation is "CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet" ? scopeItem.Id
                : operation == "Copy" ? new HostedItemId(page.ParentID!.Value) : null, operation,
            operation is not ("CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet") ? scopeItem.CurrentRevisionId : null, null, FilesOperationState.Pending, now, now, null, null);
        if (operation == "Purge" && _canonicalRetentionGate is { } retentionGate)
        {
            var blocked = await retentionGate.CheckPurgeAsync(intent.ItemId.Value, token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(blocked))
                throw new InvalidOperationException(blocked);
        }
        var deviceMove = row is null ? null : await PrepareDeviceMoveAsync(workspace, row,
            operation, effectiveName, row.ParentId, token).ConfigureAwait(false);
        if (operation == "Copy" && deviceMove is null)
            throw new FilesNameException("Use the owning app to make a copy of this item.");
        var scopeItems = new List<HostedItemMetadata> { scopeItem };
        if (operation == "Copy" && page.ParentID is { } copyDestId)
        {
            var dest = await workspace.Provider.GetForOriginalStoreAsync(page.StoreID, new(copyDestId), token).ConfigureAwait(false);
            if (!dest.IsSuccess || dest.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: not null } destFolder)
                throw new InvalidOperationException("The original destination folder is unavailable.");
            scopeItems.Add(destFolder);
        }
        var scopes = Array.AsReadOnly(scopeItems.Select(item => new ResourceScope("files.item", item.Id.ToString(),
            item.CurrentRevisionId!.Value.ToString(), ResourceAccess.Write)).ToArray());
        var arguments = JsonSerializer.SerializeToElement(new { operationID = intent.Id.Value, storeID = page.StoreID,
            expectedStoreRevision = page.StoreRevision, itemID = itemId.Value,
            parentID = row is not null && operation is "Rename" or "Restore" or "Delete" or "Purge"
                ? scopeItem.ParentId?.Value : page.ParentID,
            expectedRevision = intent.BaseRevisionId?.ToString(), operation, name = effectiveName });
        string? deviceParent = null;
        if (operation == "CreateFolder")
        {
            deviceParent = await ResolvePhysicalDirectoryAsync(workspace, scopeItem.Id.Value, token).ConfigureAwait(false);
            if (deviceParent is null || !FilesPhysicalDirectory.IsDirectDirectory(deviceParent))
                throw new FilesNameException("This folder has no available location on this device. Choose another folder.");
            try
            {
                if (Directory.EnumerateFileSystemEntries(deviceParent).Any(path =>
                    string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase)))
                    throw new FilesNameException($"‘{name}’ already exists on this device. Choose another name.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new FilesNameException("This location is unavailable. Refresh and choose a folder on this device.");
            }
        }
        var description = operation switch
        {
            "CreateFolder" => $"Create folder ‘{name}’ in ‘{scopeItem.Name}’.",
            "CreateProject" => $"Create project ‘{name}’ in ‘{scopeItem.Name}’.",
            "CreateTree" => $"Create tree ‘{name}’ in ‘{scopeItem.Name}’.",
            "CreateSmart" => $"Create smart ‘{name}’ in ‘{scopeItem.Name}’.",
            "CreateTimeline" => $"Create timeline ‘{name}’ in ‘{scopeItem.Name}’.",
            "CreatePipeline" => $"Create pipeline ‘{name}’ in ‘{scopeItem.Name}’.",
            "CreateCatalogue" => $"Create catalogue ‘{name}’ in ‘{scopeItem.Name}’.",
            "CreateStash" => $"Create stash ‘{name}’ in ‘{scopeItem.Name}’.",
            "CreateMatrix" => $"Create matrix ‘{name}’ in ‘{scopeItem.Name}’.",
            "CreateSheet" => $"Create sheet ‘{name}’ in ‘{scopeItem.Name}’.",
            "AddOrganisationSection" => $"Add section ‘{name}’ to organisation ‘{scopeItem.Name}’.",
            "MoveOrganisationItem" => $"Move ‘{scopeItem.Name}’ to section ‘{name}’.",
            "AddSmartRule" => $"Add rule ‘{name.Trim()}’ to Smart organisation ‘{scopeItem.Name}’. Results matching the rules will explain why they match.",
            "RemoveSmartRule" => $"Remove rule ‘{name.Trim()}’ from Smart organisation ‘{scopeItem.Name}’. Results will then be explained under the remaining rules.",
            "SetSmartMode" => $"Switch Smart organisation ‘{scopeItem.Name}’ rules mode to {SmartModeOfName(name)}. Every result will then explain its match under {SmartModeOfName(name)}.",
            "SetTimelineDateSource" => $"Switch Timeline organisation ‘{scopeItem.Name}’ date source to {TimelineDateSources.First(source => source.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))}. Appearances will then be arranged by that source; undated items stay in the tray.",
            "AddCatalogueField" => $"Add field ‘{name.Trim()}’ to catalogue ‘{scopeItem.Name}’. Entries will show it from its mapped source property where one applies.",
            "SetCatalogueLocalValue" => $"Set local field ‘{name.Trim().Split('=', 2)[0].Trim()}’ to ‘{name.Trim().Split('=', 2)[1].Trim()}’ for ‘{scopeItem.Name}’ in catalogue ‘{page.FolderTitle}’. This changes only this catalogue’s local value; the original and other catalogues are unaffected.",
            "SetSheetOpeningPolicy" => $"Switch Sheet organisation ‘{scopeItem.Name}’ file-opening policy to {SheetOpeningPolicies.First(policy => policy.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))}. This changes the Sheet default; a one-off open in an owning app does not.",
            "RemoveSheetAppearance" => $"Remove appearance ‘{scopeItem.Name}’ from Sheet ‘{page.FolderTitle}’. Only this Sheet placement is removed; the original item is preserved.",
            "ConnectTreeItem" => $"Connect ‘{scopeItem.Name}’ under ‘{page.Items.Single(item => item.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)).Name}’ in Tree ‘{page.FolderTitle}’. This changes only this Tree's connection; the items themselves are preserved.",
            "DisconnectTreeItem" => $"Disconnect ‘{scopeItem.Name}’ from its parent in Tree ‘{page.FolderTitle}’. The item itself and its contents are preserved.",
            "ReorderStashItem" => $"Move ‘{scopeItem.Name}’ {name.Trim().ToLowerInvariant()} in Stash organisation ‘{page.FolderTitle}’. The open entry stays on the same item.",
            "RenameOrganisationSection" => $"Rename section ‘{renameFromSection}’ to ‘{name.Trim()}’ in organisation ‘{page.FolderTitle}’. Section membership is preserved.",
            "RemoveOrganisationSection" => $"Remove section ‘{renameFromSection}’ from organisation ‘{page.FolderTitle}’, reassigning its items to ‘{removeReassignTo}’. The items themselves are preserved.",
            "SortOrganisationSectionItems" => $"Sort section ‘{renameFromSection}’ by {name.Trim()} in Project organisation ‘{page.FolderTitle}’. Only the order of its items changes.",
            "AddMatrixColumn" => $"Add column ‘{name.Trim()}’ to Matrix organisation ‘{scopeItem.Name}’. Existing cell assignments are preserved.",
            "AssignMatrixColumn" => $"Assign ‘{scopeItem.Name}’ to column ‘{MatrixColumns(page.Organisation!).First(column => column.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))}’ in Matrix organisation ‘{page.FolderTitle}’. Its row membership is unchanged.",
            "RemoveMatrixColumn" => $"Remove column ‘{MatrixColumns(page.Organisation!).First(column => column.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))}’ from Matrix organisation ‘{scopeItem.Name}’. {(removeMatrixUnassignedCount == 1 ? "1 item assigned to it will become unassigned" : $"{removeMatrixUnassignedCount} items assigned to it will become unassigned")}; appearances and rows are preserved.",
            "SetTimelineAssignedDate" => $"Assign local date ‘{name.Trim()}’ to ‘{scopeItem.Name}’ in Timeline organisation ‘{page.FolderTitle}’. This changes only the local Assigned placement; the item's own Created/Modified dates are unchanged.",
            "SetTimelineDeadlineDate" => $"Set deadline ‘{name.Trim()}’ for ‘{scopeItem.Name}’ in Timeline organisation ‘{page.FolderTitle}’. This changes only this Timeline's local deadline; the item's own Created/Modified dates and its Assigned placement are unchanged.",
            "PinSmartItem" => $"Pin ‘{scopeItem.Name}’ in Smart organisation ‘{page.FolderTitle}’. A pinned item stays listed even when it does not match the rules, labelled as pinned.",
            "UnpinSmartItem" => $"Unpin ‘{scopeItem.Name}’ in Smart organisation ‘{page.FolderTitle}’. A dynamic match returns while the rules still match.",
            "Delete" => $"Move ‘{scopeItem.Name}’ to Trash. Its contents are retained for recovery; no files are permanently removed.",
            "Restore" => $"Restore ‘{scopeItem.Name}’ to its original parent folder.",
            "Copy" => $"Duplicate ‘{scopeItem.Name}’ as ‘{effectiveName}’ in this folder. The copy is a separate item; the original is unchanged.",
            "Purge" => scopeItem.Kind == HostedItemKind.Folder
                ? $"Permanently delete ‘{scopeItem.Name}’ and everything inside it. This cannot be undone."
                : $"Permanently delete ‘{scopeItem.Name}’. This cannot be undone.",
            _ => $"Rename ‘{scopeItem.Name}’ to ‘{name}’."
        };
        var approval = await ObserveOriginalAsync(broker.AuthorizeForActorAsync(actor, "files", "9to1.Files." + operation,
            scopes, arguments, description, null, sessionId, token)).ConfigureAwait(false);
        await RevalidateAsync(page, actor, token).ConfigureAwait(false);
        if (!lifetime()) throw new ObjectDisposedException("Original Files view");
        var prepared = new PreparedMutation(this, workspace, page, actor, intent, effectiveName, scopes,
            Array.AsReadOnly(parents.ToArray()), arguments, lifetime, approval) { DeviceParent = deviceParent, DeviceMove = deviceMove };
        _issuedNativeMutations.Add(prepared, new ActualOperationObservation());
        return prepared;
    }

    public Task<FilesNativeBrowserMutationOutcome> ApplyNativeMutationAsync(PreparedMutation sameOriginal,
        CancellationToken token = default)
    {
        DemandNativeMutation(sameOriginal);
        lock (sameOriginal.Gate)
        {
            if (sameOriginal.ActualApply is { } prior && !(prior.IsCompletedSuccessfully && prior.Result.AwaitingHomeReview)) return prior;
            if (sameOriginal.Retired || sameOriginal.Capability is not null || sameOriginal.ReviewAttempts++ >= 32)
                throw new InvalidOperationException("Inspect the original operation; another effect admission is unavailable.");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var actual = sameOriginal.ActualApply = sameOriginal.HavenCutMove is not null
                ? ApplyHavenMoveAndSettleAsync(start.Task, sameOriginal, token)
                : ApplyAfterPublicationAsync(start.Task, sameOriginal, token);
            start.SetResult(); return actual;
        }
    }

    private async Task<FilesNativeBrowserMutationOutcome> ApplyAfterPublicationAsync(Task start,
        PreparedMutation original, CancellationToken token)
    {
        await start.ConfigureAwait(false);
        var broker = _mutationBroker!;
        bool Alive() => !original.Retired && original.Lifetime();
        if (!Alive()) throw new ObjectDisposedException("Original Files view");
        await RevalidateMutationPagesAsync(original, token).ConfigureAwait(false);
        if (original.OriginalOperation.Operation == "CreateFolder" &&
            (original.DeviceParent is null || original.Page.ParentID is not { } parent ||
             original.OriginalOperation.DestinationParentId?.Value != parent ||
             await ResolvePhysicalDirectoryAsync(original.Workspace, parent, token).ConfigureAwait(false) != original.DeviceParent))
            throw new InvalidOperationException("The destination changed. Refresh before creating this folder.");
        var capability = await ObserveOriginalAsync(broker.BeginExecutionCapabilityAsync(original.Approval.RequestId, original.Arguments, token)).ConfigureAwait(false);
        if (capability is null) return new(null, true, false, "Home has not admitted execution. Check its current decision before choosing Apply.");
        lock (original.Gate) original.Capability = capability;
        HomeClaimedResourceCommitFence? fence = null;
        FilesOriginalArtifactDirectory? createdFolder = null;
        FilesOriginalArtifactFile.MoveLease? moving = null;
        FilesOriginalArtifactFile? copiedFile = null;
        async ValueTask PublishDeviceChange(CancellationToken current)
        {
            if (original.DeviceMove is { } move)
            {
                if (moving is not null || copiedFile is not null || createdFolder is not null)
                    throw new InvalidOperationException("The device change was already attempted.");
                var change = original.OriginalOperation;
                var row = original.Page.Items.Single(item => item.Id == change.ItemId && item.CurrentRevisionId == change.BaseRevisionId);
                // Only inspect the exact content after Home has claimed this operation.
                // No unapproved bytes enter the display or leave the physical owner.
                if (change.Operation == "Copy")
                {
                    if (move.Folder)
                    {
                        var fresh = await FilesOriginalArtifactFile.ObserveDeviceMoveAsync(move.From, move.OldName,
                            move.To, move.Name, true, move.OldReference, move.NewReference, current).ConfigureAwait(false);
                        if (fresh != move || Directory.EnumerateFileSystemEntries(Path.Combine(move.From, move.OldName)).Any())
                            throw new FilesDeviceChangedException();
                        createdFolder = await FilesOriginalArtifactFile.CreateDirectoryAsync(move.To, move.Name, current)
                            .ConfigureAwait(false);
                    }
                    else copiedFile = await FilesOriginalArtifactFile.DuplicateAsync(move, row, current).ConfigureAwait(false);
                    return;
                }
                if (!move.Folder && (await HashPhysicalFileAsync(Path.Combine(move.From, move.OldName), current)
                    .ConfigureAwait(false) is not { } hashed || NormalizeTextPreviewHash(hashed.Hash) != NormalizeTextPreviewHash(row.ContentHash)))
                    throw new FilesDeviceChangedException();
                moving = await FilesOriginalArtifactFile.MoveLease.AcquireAsync(move, current).ConfigureAwait(false);
                await moving.PublishAsync(current).ConfigureAwait(false);
                return;
            }
            if (createdFolder is not null || original.DeviceParent is null)
                throw new InvalidOperationException("The folder request is no longer current.");
            var actual = FilesOriginalArtifactFile.CreateDirectoryAsync(original.DeviceParent, original.Name, current);
            try { createdFolder = await actual.ConfigureAwait(false); }
            catch when (actual.IsFaulted && actual.Exception!.InnerExceptions.Count > 1) { throw actual.Exception!; }
            createdFolder.DemandUnchanged();
        }
        FilesResult<FilesOperation>? result = null;
        bool claimed = false;
        List<Exception> failures = [];
        try
        {
            if (!Alive()) throw new ObjectDisposedException("Original Files view");
            await RevalidateMutationPagesAsync(original, token).ConfigureAwait(false);
            var claim = await ObserveOriginalAsync(broker.ClaimExecutionObservedAsync(capability, "files",
                "9to1.Files." + original.OriginalOperation.Operation, original.Scopes, original.Arguments, token)).ConfigureAwait(false);
            if (claim.Disposition != HomeResourceClaimDisposition.Claimed || claim.Actor != original.Actor)
                throw new UnauthorizedAccessException("Home did not claim the SAME original Files operation.");
            claimed = true;
            fence = await ObserveOriginalAsync(workspaces.CaptureBrowserCommitFenceAsync(original.Workspace, broker, capability,
                Alive, token).AsTask()).ConfigureAwait(false);
            var guard = new FilesCommitAuthorityGuard(original.Actor.ActorId, async current =>
            {
                var valid = await fence.ValidateAsync(current).ConfigureAwait(false);
                createdFolder?.DemandUnchanged();
                moving?.DemandCurrent();
                if (copiedFile is not null) copiedFile.DemandUnchanged(original.DeviceMove!.Original.Size);
                // Once a directory exists, any lost publication fence is an uncertain
                // outcome. Preserve it for recovery and never replay the creation.
                if (!valid && (createdFolder is not null || copiedFile is not null || moving?.Moved == true))
                    throw new IOException("The device location changed. Refresh to check it in Files.");
                return valid;
            });
            // AddOrganisationSection is metadata-only: it has no provider structure
            // effect, so under the SAME Home claim and store fence it appends the
            // section to the organisation record instead of committing a provider
            // operation. The synthetic committed result keeps the once-only ACK
            // and terminal audit semantics identical to provider commits.
            var actual = original.OriginalOperation.Operation == "AddOrganisationSection"
                ? AddOrganisationSectionAsync(original, token)
                : original.OriginalOperation.Operation == "MoveOrganisationItem"
                ? MoveOrganisationItemAsync(original, token)
                : original.OriginalOperation.Operation == "AddSmartRule"
                ? AddSmartRuleAsync(original, token)
                : original.OriginalOperation.Operation == "RemoveSmartRule"
                ? RemoveSmartRuleAsync(original, token)
                : original.OriginalOperation.Operation == "SetSmartMode"
                ? SetSmartModeAsync(original, token)
                : original.OriginalOperation.Operation == "AddCatalogueField"
                ? AddCatalogueFieldAsync(original, token)
                : original.OriginalOperation.Operation == "SetCatalogueLocalValue"
                ? SetCatalogueLocalValueAsync(original, token)
                : original.OriginalOperation.Operation == "AddMatrixColumn"
                ? AddMatrixColumnAsync(original, token)
                : original.OriginalOperation.Operation == "AssignMatrixColumn"
                ? AssignMatrixColumnAsync(original, token)
                : original.OriginalOperation.Operation == "RemoveMatrixColumn"
                ? RemoveMatrixColumnAsync(original, token)
                : original.OriginalOperation.Operation == "SortOrganisationSectionItems"
                ? SortOrganisationSectionItemsAsync(original, token)
                : original.OriginalOperation.Operation == "RemoveOrganisationSection"
                ? RemoveOrganisationSectionAsync(original, token)
                : original.OriginalOperation.Operation == "RenameOrganisationSection"
                ? RenameOrganisationSectionAsync(original, token)
                : original.OriginalOperation.Operation == "ReorderStashItem"
                ? ReorderStashItemAsync(original, token)
                : original.OriginalOperation.Operation == "SetSheetOpeningPolicy"
                ? SetSheetOpeningPolicyAsync(original, token)
                : original.OriginalOperation.Operation == "RemoveSheetAppearance"
                ? RemoveSheetAppearanceAsync(original, token)
                : original.OriginalOperation.Operation is "ConnectTreeItem" or "DisconnectTreeItem"
                ? SetTreeConnectionAsync(original, original.OriginalOperation.Operation == "ConnectTreeItem", token)
                : original.OriginalOperation.Operation == "SetTimelineDateSource"
                ? SetTimelineDateSourceAsync(original, token)
                : original.OriginalOperation.Operation == "SetTimelineAssignedDate"
                ? SetTimelineAssignedDateAsync(original, token)
                : original.OriginalOperation.Operation == "SetTimelineDeadlineDate"
                ? SetTimelineDeadlineDateAsync(original, token)
                : original.OriginalOperation.Operation is "PinSmartItem" or "UnpinSmartItem"
                ? SetSmartPinAsync(original, original.OriginalOperation.Operation == "PinSmartItem", token)
                : original.Workspace.Provider.CommitNativeBrowserStructureAsync(original.OriginalOperation,
                    original.OriginalOperation.Operation is "Delete" or "Restore" or "Move" or "Purge" ? null : original.Name,
                    original.Page.StoreID, original.Page.StoreRevision, original.Parents, guard, token,
                    original.DeviceParent is null && original.DeviceMove is null ? null : PublishDeviceChange,
                    original.DeviceMove);
            try
            {
                result = await actual.ConfigureAwait(false);
                // Only the actual provider Task return can populate this once-only ACK.
                // Capture BEFORE fence disposal and Home terminal audit can fault.
                _issuedNativeMutations.GetValue(original, _ => throw new UnauthorizedAccessException()).Capture(result);
                if (result is { IsSuccess: true, Value.State: FilesOperationState.Committed }
                    && original.OriginalOperation.Operation is "CreateProject" or "CreateTree" or "CreateSmart"
                        or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash"
                        or "CreateMatrix" or "CreateSheet")
                {
                    // The backing folder committed above; registering the organisation record
                    // is metadata-only and never re-runs the folder effect.
                    var organisation = FilesOrganisation.CreateOrganisation(
                        original.OriginalOperation.Operation["Create".Length..], original.Name,
                        original.OriginalOperation.ItemId.Value.ToString("D"));
                    await OrganisationStoreFor(original.Workspace).AddAsync(organisation, token).ConfigureAwait(false);
                }
            }
            catch when (actual.IsFaulted) { throw actual.Exception!; }
        }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            if (copiedFile is not null)
                try { await ObserveOriginalAsync(copiedFile.DisposeAsync().AsTask()).ConfigureAwait(false); }
                catch (Exception error) { failures.Add(error); }
            if (moving is not null)
                try { await ObserveOriginalAsync(moving.DisposeAsync().AsTask()).ConfigureAwait(false); }
                catch (Exception error) { failures.Add(error); }
            if (createdFolder is not null)
                try { await ObserveOriginalAsync(createdFolder.DisposeAsync().AsTask()).ConfigureAwait(false); }
                catch (Exception error) { failures.Add(error); }
            // Release the SAME held Home fence before any Home terminal audit.
            if (fence is not null)
                try { await ObserveOriginalAsync(fence.DisposeAsync().AsTask()).ConfigureAwait(false); }
                catch (Exception error) { failures.Add(error); }
        }
        if (!claimed)
        {
            try
            {
                var audit = await ObserveOriginalAsync(broker.AbortUnclaimedExecutionAsync(capability, CancellationToken.None)).ConfigureAwait(false);
                if (!audit.Succeeded && audit.Code != "HOME_EXECUTION_ABORT_NOT_OWNED")
                    failures.Add(new InvalidOperationException(audit.Message));
            }
            catch (Exception error) { failures.Add(error); }
            throw new AggregateException("Original Files admission refused; no replacement effect is available.", failures);
        }
        // A returned structured failure is known no commit. A fault/cancellation may be
        // post-publication: retain uncertainty and never admit another mutation on this original.
        var committed = result is { IsSuccess: true, Value.State: FilesOperationState.Committed };
        var state = committed ? HomePermissionRequestState.Succeeded
            : result is not null ? HomePermissionRequestState.Failed : HomePermissionRequestState.PartiallyCompleted;
        var outcome = new HomeExecutionOutcome(state,
            committed ? "FILES_STRUCTURE_COMMITTED" : result?.Error?.Code.ToString() ?? "FILES_STRUCTURE_OUTCOME_UNKNOWN",
            committed ? "The exact original Files operation committed." : result?.Error?.Message
                ?? "The original commit or cleanup failed; inspect the saved operation before further work.",
            committed ? [new("files.item", original.OriginalOperation.ItemId.ToString())] : []);
        lock (original.Gate) original.OriginalOutcome = outcome;
        if (committed && _canonicalRecorder is { } canonicalRecorder)
        {
            try
            {
                await canonicalRecorder.RecordCommittedAsync(original.OriginalOperation, original.Page,
                    original.Actor, original.Name, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failures.Add(new InvalidOperationException(
                    "The V10 canonical Files record did not complete after the provider commit.", error));
            }
        }
        HomePermissionOperationResult? recorded = null;
        try { recorded = await ObserveOriginalAsync(broker.CompleteExecutionAsync(capability, outcome, CancellationToken.None)).ConfigureAwait(false); }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0) throw new AggregateException("Original Files commit/audit/cleanup failed; the original cannot replay.", failures);
        return new(result, false, recorded?.Succeeded == true,
            committed ? recorded?.Succeeded == true
                ? original.OriginalOperation.Operation == "Copy" ? $"Created ‘{original.Name}’."
                    : createdFolder is not null ? $"Created ‘{original.Name}’ on this device." : "Files updated."
                : "Files updated. Choose Retry audit to finish recording the change."
                : result?.Error?.Message ?? "Inspect the original Files operation.");
    }

    /// <summary>Appends one section under the SAME claimed Home fence as provider commits.
    /// Re-reads the organisation inside the fence window so a section added or renamed
    /// since review is a structured refusal, never a silent overwrite.</summary>
    private async Task<FilesResult<FilesOperation>> AddOrganisationSectionAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The organisation no longer exists. Refresh this folder.");
        if (organisation.Sections.Any(section => section.Name.Equals(original.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"‘{original.Name}’ is already a section of this organisation. Choose another name.");
        var order = organisation.Sections.Count == 0 ? 0 : organisation.Sections.Max(section => section.Order) + 1;
        var updated = organisation with
        {
            Sections = [.. organisation.Sections, new FilesOrganisationSection(Guid.NewGuid().ToString("D"), original.Name, order)]
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Moves one appearance to another existing section under the SAME claimed
    /// fence. The entry (or a new appearance at the end of the target section) is the
    /// only metadata change; the underlying item and its contents are untouched.</summary>
    private async Task<FilesResult<FilesOperation>> MoveOrganisationItemAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The organisation no longer exists. Refresh this folder.");
        var target = organisation.Sections.SingleOrDefault(section =>
                section.Name.Equals(original.Name, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"‘{original.Name}’ is no longer a section of this organisation. Refresh and try again.");
        var existing = organisation.Entries.FirstOrDefault(entry => entry.ItemId == itemId);
        var currentSection = existing is not null
            ? organisation.Sections.FirstOrDefault(section => section.Id == existing.SectionId)?.Name
                ?? organisation.SectionNameForItem(itemId)
            : organisation.SectionNameForItem(itemId);
        if (target.Name.Equals(currentSection, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"‘{original.Name}’ is already this item’s section. Refresh and try again.");
        var order = organisation.Entries.Where(entry => entry.SectionId == target.Id)
            .Select(entry => entry.Order).DefaultIfEmpty(-1).Max() + 1;
        var moved = existing is not null
            ? existing with { SectionId = target.Id, Order = order }
            : new FilesOrganisationEntry(Guid.NewGuid().ToString("D"), itemId, target.Id, order);
        var updated = organisation with
        {
            Entries = [.. organisation.Entries.Where(entry => entry.ItemId != itemId), moved]
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Canonical Smart rules mode ("All" unless the saved mode is Any).</summary>
    public static string SmartModeOf(FilesOrganisation organisation) =>
        organisation.Setting("mode").Equals("Any", StringComparison.OrdinalIgnoreCase) ? "Any" : "All";

    private static string SmartModeOfName(string name) =>
        name.Equals("Any", StringComparison.OrdinalIgnoreCase) ? "Any" : "All";

    /// <summary>Timeline date sources in Switch-date-source cycle order (Spec
    /// s6.B.a.iv.5). Deadline has no item metadata yet, so under Deadline every
    /// appearance is undated and lands in the tray.</summary>
    public static readonly string[] TimelineDateSources = ["Created", "Modified", "Assigned", "Deadline"];

    /// <summary>Canonical Timeline date source (Created unless the saved source
    /// is Modified, Assigned or Deadline).</summary>
    public static string TimelineDateSourceOf(FilesOrganisation organisation)
    {
        var saved = organisation.Setting("dateSource");
        return TimelineDateSources.FirstOrDefault(source =>
            source.Equals(saved, StringComparison.OrdinalIgnoreCase)) ?? "Created";
    }

    /// <summary>Next date source in the Switch cycle after the saved source.</summary>
    public static string NextTimelineDateSource(FilesOrganisation organisation)
    {
        var current = TimelineDateSourceOf(organisation);
        var index = Array.FindIndex(TimelineDateSources, source => source == current);
        return TimelineDateSources[(index + 1) % TimelineDateSources.Length];
    }

    /// <summary>Locally assigned Timeline dates saved in the organisation
    /// Settings as assigned=&lt;itemId&gt;=yyyy-MM-dd,... (Spec s6.B.a.iv.5:
    /// dragging under Assigned edits the local placement date; the keyboard
    /// equivalent here is the reviewed SetTimelineAssignedDate mutation).
    /// Source-derived dates are never written here.</summary>
    public static Dictionary<string, DateOnly> TimelineAssignedDates(FilesOrganisation organisation) =>
        TimelineLocalDates(organisation, "assigned");

    /// <summary>Local Timeline deadline dates saved in the organisation
    /// Settings as deadline=&lt;itemId&gt;=yyyy-MM-dd,... (Spec s6.B.a.iv.5:
    /// Deadline is a locally held date source; setting it is an explicit
    /// owning-metadata operation on this Timeline only).</summary>
    public static Dictionary<string, DateOnly> TimelineDeadlineDates(FilesOrganisation organisation) =>
        TimelineLocalDates(organisation, "deadline");

    private static Dictionary<string, DateOnly> TimelineLocalDates(FilesOrganisation organisation, string settingKey)
    {
        var dates = new Dictionary<string, DateOnly>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in organisation.Setting(settingKey)
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && DateOnly.TryParseExact(parts[1].Trim(),
                    "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var date))
                dates[parts[0].Trim()] = date;
        }
        return dates;
    }

    /// <summary>Sheet file-opening policies (Spec s6.B.a.v.3). New Sheets
    /// default to Pop-up; Owning app is the alternative.</summary>
    public static readonly string[] SheetOpeningPolicies = ["Pop-up", "Owning app"];

    /// <summary>Canonical Sheet opening policy (Pop-up unless saved as Owning app).</summary>
    public static string SheetOpeningPolicyOf(FilesOrganisation organisation) =>
        organisation.Setting("openingPolicy").Equals("Owning app", StringComparison.OrdinalIgnoreCase)
            ? "Owning app" : "Pop-up";

    /// <summary>The other Sheet opening policy, for the Switch control.</summary>
    public static string NextSheetOpeningPolicy(FilesOrganisation organisation) =>
        SheetOpeningPolicyOf(organisation) == "Owning app" ? "Pop-up" : "Owning app";

    /// <summary>Item IDs whose Sheet appearance placement was removed (Spec
    /// s6.B.a.v.4/s6.B.a.iii.2), saved in Settings removedAppearances.
    /// Removing a placement never deletes the original item.</summary>
    public static HashSet<string> SheetRemovedAppearanceIds(FilesOrganisation organisation) =>
        new(organisation.Setting("removedAppearances")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>Tree connection edges saved in the organisation Settings as
    /// connections=&lt;childItemId&gt;=&lt;parentItemId&gt;,... (Spec
    /// s6.B.a.iv.3). Each item has at most one parent connection.</summary>
    public static Dictionary<string, string> TreeConnections(FilesOrganisation organisation)
    {
        var connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in organisation.Setting("connections")
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim().Length > 0 && parts[1].Trim().Length > 0)
                connections[parts[0].Trim()] = parts[1].Trim();
        }
        return connections;
    }

    private static string EncodeTreeConnections(IReadOnlyDictionary<string, string> connections) =>
        string.Join(",", connections.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key}={pair.Value}"));

    /// <summary>True when connecting child under parent would close a cycle:
    /// walking the parent chain from the proposed parent reaches the child
    /// (identity included).</summary>
    public static bool TreeWouldCycle(IReadOnlyDictionary<string, string> connections, string childId, string parentId)
    {
        var current = parentId;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (current is not null && visited.Add(current))
        {
            if (current.Equals(childId, StringComparison.OrdinalIgnoreCase)) return true;
            if (!connections.TryGetValue(current, out var next)) return false;
            current = next;
        }
        return false;
    }

    /// <summary>Configured Matrix column names (Settings columns, comma-separated).</summary>
    public static string[] MatrixColumns(FilesOrganisation organisation) =>
        organisation.Setting("columns")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Per-item Matrix cell column assignments saved in the
    /// organisation Settings as cellColumns=&lt;itemId&gt;=&lt;columnName&gt;,...
    /// Entry metadata carries no column, so assignments live here until the
    /// entry record itself grows a column field.</summary>
    public static Dictionary<string, string> MatrixCellColumns(FilesOrganisation organisation)
    {
        var assignments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in organisation.Setting("cellColumns")
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim().Length > 0 && parts[1].Trim().Length > 0)
                assignments[parts[0].Trim()] = parts[1].Trim();
        }
        return assignments;
    }

    private static string EncodeMatrixCellColumns(IReadOnlyDictionary<string, string> assignments) =>
        string.Join(",", assignments.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key}={pair.Value}"));

    /// <summary>Source properties a Catalogue field may map to (Spec
    /// s6.B.a.iv.8: Add field names its type and any source-property mapping).</summary>
    public static readonly string[] CatalogueSourceProperties =
        ["Name", "Type", "Created", "Modified", "Size", "Availability"];

    /// <summary>Parses one saved Catalogue field token: DisplayName, or
    /// DisplayName:type, or DisplayName:type=SourceProperty. Plain legacy
    /// tokens are text fields sourced from their own name. Lenient: used for
    /// display, where unknown sources render as not available.</summary>
    public static (string Display, string Type, string Source)[] CatalogueFieldDefinitions(FilesOrganisation organisation)
    {
        var tokens = organisation.Setting("fields")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) tokens = ["Name", "Type", "Modified"];
        return tokens.Select(token =>
        {
            var parts = token.Split(':', 2);
            var display = parts[0].Trim();
            var type = "text";
            var source = display;
            if (parts.Length == 2)
            {
                var typeParts = parts[1].Split('=', 2);
                if (typeParts[0].Trim().Length > 0) type = typeParts[0].Trim().ToLowerInvariant();
                if (typeParts.Length == 2 && typeParts[1].Trim().Length > 0) source = typeParts[1].Trim();
            }
            return (Display: display, Type: type, Source: source);
        }).ToArray();
    }

    /// <summary>Display names of Catalogue fields with no source-property
    /// mapping (no '=' in the token; AddCatalogueField canonicalizes a plain
    /// name to Name:text, which is still unmapped) and whose name is not a
    /// known source property. Only these hold local per-entry values (Spec
    /// s6.B.a.iv.8 rating/note); mapped fields derive from their source.</summary>
    public static string[] CataloguePlainFieldDisplays(FilesOrganisation organisation) =>
        organisation.Setting("fields")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => !token.Contains('='))
            .Select(token => token.Split(':', 2)[0].Trim())
            .Where(display => display.Length > 0
                && !CatalogueSourceProperties.Any(source =>
                    source.Equals(display, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

    /// <summary>Parses name-box text Field=value for a local Catalogue value.
    /// The field name carries no separators; the value is bounded text
    /// without the Settings separators , ; =.</summary>
    public static bool TryParseCatalogueLocalValueName(string text, out string field, out string value, out string error)
    {
        field = ""; value = ""; error = "";
        var parts = text.Trim().Split('=', 2);
        if (parts.Length != 2)
        {
            error = "Enter the local value as Field=value, for example Rating=4 or Note=Read again.";
            return false;
        }
        field = parts[0].Trim();
        value = parts[1].Trim();
        if (field.Length is 0 or > 40 || field.Any(character => char.IsControl(character) || ",;:".Contains(character))
            || value.Length is 0 or > 100 || value.Any(character => char.IsControl(character) || ",;=".Contains(character)))
        {
            error = "Enter a bounded local value as Field=value without , ; or = separators.";
            return false;
        }
        return true;
    }

    /// <summary>Local per-entry Catalogue values (Settings
    /// localValues=&lt;itemId&gt;=&lt;Field&gt;:&lt;value&gt;,...). Keyed by
    /// item ID + field display (case-insensitive); scoped to this catalogue
    /// organisation only.</summary>
    public static Dictionary<string, string> CatalogueLocalValues(FilesOrganisation organisation)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in organisation.Setting("localValues")
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2) continue;
            var fieldParts = parts[1].Split(':', 2);
            if (fieldParts.Length == 2 && parts[0].Trim().Length > 0 && fieldParts[0].Trim().Length > 0)
                values[$"{parts[0].Trim()}|{fieldParts[0].Trim().ToLowerInvariant()}"] = fieldParts[1].Trim();
        }
        return values;
    }

    private static string EncodeCatalogueLocalValues(IReadOnlyDictionary<string, string> values) =>
        string.Join(",", values.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair =>
            {
                var separator = pair.Key.IndexOf('|');
                return separator < 0
                    ? pair.Key
                    : $"{pair.Key[..separator]}={pair.Key[(separator + 1)..]}:{pair.Value}";
            }));

    /// <summary>Strictly parses user-entered Catalogue field text
    /// (Name, Name:type, or Name:type=SourceProperty) for AddCatalogueField.
    /// Date fields must map to Created/Modified and number fields to Size, so
    /// an incompatible typed field is refused at review instead of being
    /// silently converted later.</summary>
    private static bool TryParseCatalogueField(string text, out string display, out string type,
        out string canonicalToken, out string error)
    {
        display = ""; type = "text"; canonicalToken = ""; error = "";
        var input = text.Trim();
        if (input.Length is 0 or > 80 || input.Any(character => char.IsControl(character)))
        {
            error = "Enter one field as Name, Name:type, or Name:type=SourceProperty.";
            return false;
        }
        var parts = input.Split(':', 2);
        display = parts[0].Trim();
        if (display.Length is 0 or > 40 || display.Any(character => ",;=".Contains(character)))
        {
            error = "Choose a field name of at most 40 characters without ',', ';' or '='.";
            return false;
        }
        string? mapping = null;
        if (parts.Length == 2)
        {
            var typeParts = parts[1].Split('=', 2);
            type = typeParts[0].Trim().ToLowerInvariant();
            if (typeParts.Length == 2 && typeParts[1].Trim().Length > 0) mapping = typeParts[1].Trim();
        }
        if (type is not ("text" or "number" or "date"))
        {
            error = "Choose a field type of text, number or date.";
            return false;
        }
        string? canonicalMapping = null;
        if (mapping is not null)
        {
            canonicalMapping = CatalogueSourceProperties.FirstOrDefault(source =>
                source.Equals(mapping, StringComparison.OrdinalIgnoreCase));
            if (canonicalMapping is null)
            {
                error = $"Unknown source property ‘{mapping}’. Use one of: {string.Join(", ", CatalogueSourceProperties)}.";
                return false;
            }
        }
        var effectiveSource = canonicalMapping ?? display;
        if (type == "date" && effectiveSource is not ("Created" or "Modified")
            && !effectiveSource.Equals("Created", StringComparison.OrdinalIgnoreCase)
            && !effectiveSource.Equals("Modified", StringComparison.OrdinalIgnoreCase))
        {
            error = "A date field must map to Created or Modified, e.g. Edited:date=Modified.";
            return false;
        }
        if (type == "number" && !effectiveSource.Equals("Size", StringComparison.OrdinalIgnoreCase))
        {
            error = "A number field must map to Size, e.g. Bytes:number=Size.";
            return false;
        }
        canonicalToken = mapping is null ? $"{display}:{type}" : $"{display}:{type}={canonicalMapping}";
        return true;
    }

    private static string EncodeTimelineAssignedDates(IReadOnlyDictionary<string, DateOnly> dates) =>
        string.Join(",", dates.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key}={pair.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}"));

    /// <summary>Comma-separated Smart rule terms saved in the organisation Settings.</summary>
    public static string[] SmartRuleTerms(FilesOrganisation organisation) =>
        organisation.Setting("query").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Item IDs manually pinned in a Smart organisation (Settings pins).</summary>
    public static HashSet<string> SmartPinIds(FilesOrganisation organisation) =>
        organisation.Setting("pins").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Replaces one key in the bounded semicolon key=value Settings string,
    /// preserving every other key (and unknown keys) in their saved order.</summary>
    private static string WithOrganisationSetting(FilesOrganisation organisation, string key, string value)
    {
        var pairs = organisation.Settings
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => (Key: parts[0], Value: parts[1]))
            .ToList();
        var index = pairs.FindIndex(pair => pair.Key == key);
        if (index >= 0) pairs[index] = (key, value); else pairs.Add((key, value));
        return string.Join(";", pairs.Select(pair => $"{pair.Key}={pair.Value}"));
    }

    /// <summary>Appends one rule term to a Smart organisation under the SAME claimed
    /// fence (Spec s6.B.a.iv.4). Re-reads the organisation inside the fence window so
    /// a rule added since review is a structured refusal, never a silent overwrite.</summary>
    private async Task<FilesResult<FilesOperation>> AddSmartRuleAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Smart organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.SmartType)
            throw new InvalidOperationException("This organisation is not a Smart organisation. Refresh this folder.");
        var term = original.Name.Trim();
        if (SmartRuleTerms(organisation).Any(existing => existing.Equals(term, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"‘{term}’ is already a rule of this Smart organisation. Refresh and try again.");
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "query",
                string.Join(",", SmartRuleTerms(organisation).Append(term)))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Switches a Smart organisation's All/Any rules mode under the SAME
    /// claimed fence (Spec s6.B.a.iv.4). Only the mode setting changes; the saved
    /// query, sources and pins are preserved verbatim.</summary>
    private async Task<FilesResult<FilesOperation>> SetSmartModeAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Smart organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.SmartType)
            throw new InvalidOperationException("This organisation is not a Smart organisation. Refresh this folder.");
        var target = SmartModeOfName(original.Name);
        if (SmartModeOf(organisation).Equals(target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"This Smart organisation already uses the {target} rules mode. Refresh and try again.");
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "mode", target)
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Removes one rule term from a Smart organisation under the SAME
    /// claimed fence (Spec s6.B.a.iv.4). Re-reads the organisation inside the
    /// fence window so a term removed since review is a structured refusal.</summary>
    private async Task<FilesResult<FilesOperation>> RemoveSmartRuleAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Smart organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.SmartType)
            throw new InvalidOperationException("This organisation is not a Smart organisation. Refresh this folder.");
        var term = original.Name.Trim();
        var remaining = SmartRuleTerms(organisation)
            .Where(existing => !existing.Equals(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (remaining.Length == SmartRuleTerms(organisation).Length)
            throw new InvalidOperationException($"‘{term}’ is not a rule of this Smart organisation. Refresh and try again.");
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "query", string.Join(",", remaining))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Appends one typed field definition to a Catalogue organisation
    /// under the SAME claimed fence (Spec s6.B.a.iv.8). Re-reads the
    /// organisation inside the fence window so a field added since review is
    /// a structured refusal, never a silent overwrite.</summary>
    /// <summary>Sets one entry's local Catalogue field value under the SAME
    /// claimed fence (Spec s6.B.a.iv.8). Only this catalogue's localValues
    /// setting changes; the original item and other catalogues are
    /// untouched, and a second catalogue using the same original keeps its
    /// own values because they live in its own organisation record.</summary>
    private async Task<FilesResult<FilesOperation>> SetCatalogueLocalValueAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The catalogue organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Catalogue organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.CatalogueType)
            throw new InvalidOperationException("This organisation is not a Catalogue organisation. Refresh this folder.");
        if (!TryParseCatalogueLocalValueName(original.Name, out var field, out var value, out var error))
            throw new InvalidOperationException(error);
        var canonicalField = CataloguePlainFieldDisplays(organisation)
            .FirstOrDefault(display => display.Equals(field, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"‘{field}’ is not a plain local field of this catalogue. Refresh and try again.");
        if (canonicalField.Equals("Rating", StringComparison.OrdinalIgnoreCase)
            && (!int.TryParse(value, out var rating) || rating is < 1 or > 5))
            throw new InvalidOperationException("Enter a rating from 1 to 5 as Rating=<1-5>.");
        var values = CatalogueLocalValues(organisation);
        values[$"{itemId}|{canonicalField.ToLowerInvariant()}"] = value;
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "localValues", EncodeCatalogueLocalValues(values))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    private async Task<FilesResult<FilesOperation>> AddCatalogueFieldAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Catalogue organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.CatalogueType)
            throw new InvalidOperationException("This organisation is not a Catalogue organisation. Refresh this folder.");
        if (!TryParseCatalogueField(original.Name, out var display, out _, out var canonicalToken, out var error))
            throw new InvalidOperationException(error);
        if (CatalogueFieldDefinitions(organisation).Any(existing =>
                existing.Display.Equals(display, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"‘{display}’ is already a field of this catalogue. Refresh and try again.");
        var existingTokens = organisation.Setting("fields")
            .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(token => token.Trim()).ToArray();
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "fields",
                string.Join(",", existingTokens.Append(canonicalToken)))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Appends one column to a Matrix organisation under the SAME
    /// claimed fence (Spec s6.B.a.iv.11). Existing columns, cell assignments
    /// and entries are preserved verbatim.</summary>
    private async Task<FilesResult<FilesOperation>> AddMatrixColumnAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Matrix organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.MatrixType)
            throw new InvalidOperationException("This organisation is not a Matrix organisation. Refresh this folder.");
        var columnName = original.Name.Trim();
        if (MatrixColumns(organisation).Any(existing =>
                existing.Equals(columnName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"‘{columnName}’ is already a column of this Matrix. Refresh and try again.");
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "columns",
                string.Join(",", MatrixColumns(organisation).Append(columnName)))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Assigns one item to a configured Matrix column under the SAME
    /// claimed fence (Spec s6.B.a.iv.11). Only the cellColumns setting
    /// changes; the item, its row entry and contents are untouched.</summary>
    private async Task<FilesResult<FilesOperation>> AssignMatrixColumnAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The Matrix organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Matrix organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.MatrixType)
            throw new InvalidOperationException("This organisation is not a Matrix organisation. Refresh this folder.");
        var column = MatrixColumns(organisation).FirstOrDefault(candidate =>
                candidate.Equals(original.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"‘{original.Name.Trim()}’ is not a column of this Matrix. Refresh and try again.");
        var assignments = MatrixCellColumns(organisation);
        assignments[itemId] = column;
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "cellColumns", EncodeMatrixCellColumns(assignments))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Removes one Matrix column under the SAME claimed fence (Spec
    /// s6.B.a.iv.11). The column axis and every cell assignment pointing at it
    /// are removed (those appearances become unassigned); rows, entries and
    /// items are untouched.</summary>
    private async Task<FilesResult<FilesOperation>> RemoveMatrixColumnAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The Matrix organisation folder is unavailable. Refresh this folder.");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Matrix organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.MatrixType)
            throw new InvalidOperationException("This organisation is not a Matrix organisation. Refresh this folder.");
        var columns = MatrixColumns(organisation);
        if (columns.Length < 2)
            throw new InvalidOperationException("The last remaining column of this Matrix cannot be removed. Refresh and try again.");
        var column = columns.FirstOrDefault(candidate =>
                candidate.Equals(original.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"‘{original.Name.Trim()}’ is not a column of this Matrix. Refresh and try again.");
        var assignments = MatrixCellColumns(organisation);
        foreach (var itemId in assignments.Where(pair =>
                         pair.Value.Equals(column, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key).ToArray())
            assignments.Remove(itemId);
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "columns",
                string.Join(",", columns.Where(candidate =>
                    !candidate.Equals(column, StringComparison.OrdinalIgnoreCase))))
        };
        updated = updated with
        {
            Settings = WithOrganisationSetting(updated, "cellColumns", EncodeMatrixCellColumns(assignments))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Sorts one Project section's items under the SAME claimed fence
    /// (Spec s6.B.a.iv.2) by Name (A-Z) or Modified (newest first),
    /// materializing explicit entry orders for the section. Other sections
    /// and entries are preserved; items themselves are untouched.</summary>
    private async Task<FilesResult<FilesOperation>> SortOrganisationSectionItemsAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.ProjectType)
            throw new InvalidOperationException("Only Project sections can be sorted here. Refresh this folder.");
        var entry = organisation.Entries.FirstOrDefault(candidate => candidate.ItemId == itemId);
        var section = entry is not null
            ? organisation.Sections.FirstOrDefault(candidate => candidate.Id == entry.SectionId)
            : null;
        section ??= organisation.Sections.OrderBy(candidate => candidate.Order).FirstOrDefault()
            ?? throw new InvalidOperationException("This organisation has no sections to sort. Refresh this folder.");
        HostedItemMetadata[] SortItems() => original.Page.Items
            .Where(item =>
            {
                var placed = organisation.Entries.FirstOrDefault(candidate =>
                    candidate.ItemId == item.Id.Value.ToString("D"));
                var sectionName = placed is not null
                    ? organisation.Sections.FirstOrDefault(candidate => candidate.Id == placed.SectionId)?.Name
                    : null;
                return sectionName is not null
                    ? sectionName == section!.Name
                    : organisation.SectionNameForItem(item.Id.Value.ToString("D")) == section!.Name;
            })
            .ToArray();
        var mode = original.Name.Trim();
        var sorted = mode.Equals("Modified", StringComparison.OrdinalIgnoreCase)
            ? SortItems().OrderByDescending(item => item.ModifiedAt)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray()
            : SortItems().OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.ModifiedAt).ToArray();
        var existingByItem = organisation.Entries.ToDictionary(candidate => candidate.ItemId);
        var sortedEntries = sorted.Select((item, position) =>
        {
            var id = item.Id.Value.ToString("D");
            return existingByItem.TryGetValue(id, out var existing)
                ? existing with { SectionId = section!.Id, Order = position }
                : new FilesOrganisationEntry(Guid.NewGuid().ToString("D"), id, section!.Id, position);
        }).ToList();
        var sortedIds = sorted.Select(item => item.Id.Value.ToString("D")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var preserved = organisation.Entries
            .Where(candidate => !sortedIds.Contains(candidate.ItemId)).ToArray();
        var updated = organisation with { Entries = [.. sortedEntries, .. preserved] };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Removes the section holding one item under the SAME claimed
    /// fence (Spec s6.B.a.iv.2/.iv.11), reassigning its entries to the first
    /// remaining section (appended after that section's existing entries).
    /// Items and their contents are preserved; only the section goes away.</summary>
    private async Task<FilesResult<FilesOperation>> RemoveOrganisationSectionAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.ProjectType && organisation.Type != FilesOrganisation.MatrixType)
            throw new InvalidOperationException("Only Project and Matrix sections can be removed here. Refresh this folder.");
        if (organisation.Sections.Count < 2)
            throw new InvalidOperationException("This organisation has only one section; it cannot be removed. Refresh and try again.");
        var entry = organisation.Entries.FirstOrDefault(candidate => candidate.ItemId == itemId);
        var removed = entry is not null
            ? organisation.Sections.FirstOrDefault(candidate => candidate.Id == entry.SectionId)
            : null;
        removed ??= organisation.Sections.OrderBy(candidate => candidate.Order).First();
        var target = organisation.Sections
            .Where(candidate => candidate.Id != removed.Id)
            .OrderBy(candidate => candidate.Order).First();
        var targetMaxOrder = organisation.Entries
            .Where(candidate => candidate.SectionId == target.Id)
            .Select(candidate => candidate.Order).DefaultIfEmpty(-1).Max();
        var nextOrder = targetMaxOrder + 1;
        var updated = organisation with
        {
            Sections = organisation.Sections.Where(candidate => candidate.Id != removed.Id).ToList(),
            Entries = organisation.Entries.Select(candidate => candidate.SectionId == removed.Id
                ? candidate with { SectionId = target.Id, Order = nextOrder++ }
                : candidate).ToList()
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Renames the section holding one item under the SAME claimed
    /// fence (Spec s6.B.a.iv.2/.iv.11). The section identity, order and every
    /// entry membership are preserved; only the display name changes.</summary>
    private async Task<FilesResult<FilesOperation>> RenameOrganisationSectionAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.ProjectType && organisation.Type != FilesOrganisation.MatrixType)
            throw new InvalidOperationException("Only Project and Matrix sections can be renamed here. Refresh this folder.");
        var entry = organisation.Entries.FirstOrDefault(candidate => candidate.ItemId == itemId);
        var section = entry is not null
            ? organisation.Sections.FirstOrDefault(candidate => candidate.Id == entry.SectionId)
            : null;
        section ??= organisation.Sections.OrderBy(candidate => candidate.Order).FirstOrDefault()
            ?? throw new InvalidOperationException("This organisation has no sections to rename. Refresh this folder.");
        var newName = original.Name.Trim();
        if (section.Name.Equals(newName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"‘{section.Name}’ is already this section’s name. Refresh and try again.");
        if (organisation.Sections.Any(candidate => candidate.Id != section.Id
                && candidate.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"‘{newName}’ is already a section of this organisation. Refresh and try again.");
        var updated = organisation with
        {
            Sections = organisation.Sections.Select(candidate =>
                candidate.Id == section.Id ? candidate with { Name = newName } : candidate).ToList()
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Moves one Stash entry one place in the sequence under the SAME
    /// claimed fence (Spec s6.B.a.iv.9). The issued page sequence is
    /// materialized as explicit entry orders (entries that did not exist yet
    /// are created in the Stash section; unrelated entries are preserved), so
    /// reordering also fixes the order of never-entered items. The selected
    /// item's identity is untouched, preserving the open reader entry.</summary>
    private async Task<FilesResult<FilesOperation>> ReorderStashItemAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The Stash organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Stash organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.StashType)
            throw new InvalidOperationException("This organisation is not a Stash organisation. Refresh this folder.");
        var section = organisation.Sections.OrderBy(candidate => candidate.Order).FirstOrDefault()
            ?? throw new InvalidOperationException("This Stash has no section to place entries in. Refresh this folder.");
        var sequence = original.Page.Items.Select(item => item.Id.Value.ToString("D")).ToList();
        var index = sequence.IndexOf(itemId);
        if (index < 0)
            throw new InvalidOperationException("This entry is no longer in the Stash sequence. Refresh and try again.");
        var direction = original.Name.Trim().ToLowerInvariant();
        var target = direction == "up" ? index - 1 : index + 1;
        if (target < 0 || target >= sequence.Count)
            throw new InvalidOperationException("This entry is already at that end of the Stash sequence. Refresh and try again.");
        (sequence[index], sequence[target]) = (sequence[target], sequence[index]);
        var existingByItem = organisation.Entries.ToDictionary(entry => entry.ItemId);
        var materialized = sequence.Select((id, position) => existingByItem.TryGetValue(id, out var existing)
                ? existing with { SectionId = section.Id, Order = position }
                : new FilesOrganisationEntry(Guid.NewGuid().ToString("D"), id, section.Id, position))
            .ToList();
        var preserved = organisation.Entries.Where(entry => !sequence.Contains(entry.ItemId)).ToArray();
        var updated = organisation with { Entries = [.. materialized, .. preserved] };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Switches a Sheet organisation's file-opening policy under the
    /// SAME claimed fence (Spec s6.B.a.v.3). Only the openingPolicy setting
    /// changes; geometry and every other setting are preserved verbatim.</summary>
    private async Task<FilesResult<FilesOperation>> SetSheetOpeningPolicyAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Sheet organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.SheetType)
            throw new InvalidOperationException("This organisation is not a Sheet organisation. Refresh this folder.");
        var target = SheetOpeningPolicies.First(policy =>
            policy.Equals(original.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (SheetOpeningPolicyOf(organisation) == target)
            throw new InvalidOperationException($"This Sheet already uses the {target} opening policy. Refresh and try again.");
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "openingPolicy", target)
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Switches a Timeline organisation's date source under the SAME
    /// claimed fence (Spec s6.B.a.iv.5). Only the dateSource setting changes;
    /// assigned dates and every other setting are preserved verbatim.</summary>
    private async Task<FilesResult<FilesOperation>> SetTimelineDateSourceAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Timeline organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.TimelineType)
            throw new InvalidOperationException("This organisation is not a Timeline organisation. Refresh this folder.");
        var target = TimelineDateSources.First(source =>
            source.Equals(original.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (TimelineDateSourceOf(organisation) == target)
            throw new InvalidOperationException($"This Timeline already uses the {target} date source. Refresh and try again.");
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "dateSource", target)
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Assigns one item's local Assigned date under the SAME claimed
    /// fence (Spec s6.B.a.iv.5). Only the organisation's assigned map changes;
    /// the item's own metadata and contents are untouched.</summary>
    private async Task<FilesResult<FilesOperation>> SetTimelineAssignedDateAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The Timeline organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Timeline organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.TimelineType)
            throw new InvalidOperationException("This organisation is not a Timeline organisation. Refresh this folder.");
        if (!DateOnly.TryParseExact(original.Name.Trim(), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
            throw new InvalidOperationException("Enter the assigned date as yyyy-MM-dd. Refresh and try again.");
        var assigned = TimelineAssignedDates(organisation);
        assigned[itemId] = date;
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "assigned", EncodeTimelineAssignedDates(assigned))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Sets one item's local Timeline deadline under the SAME claimed
    /// fence (Spec s6.B.a.iv.5). Only the organisation's deadline map changes;
    /// the item's own metadata and Assigned placement are untouched.</summary>
    private async Task<FilesResult<FilesOperation>> SetTimelineDeadlineDateAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The Timeline organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Timeline organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.TimelineType)
            throw new InvalidOperationException("This organisation is not a Timeline organisation. Refresh this folder.");
        if (!DateOnly.TryParseExact(original.Name.Trim(), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
            throw new InvalidOperationException("Enter the deadline date as yyyy-MM-dd. Refresh and try again.");
        var deadlines = TimelineDeadlineDates(organisation);
        deadlines[itemId] = date;
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "deadline", EncodeTimelineAssignedDates(deadlines))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Connects or disconnects one Tree item under the SAME claimed
    /// fence (Spec s6.B.a.iv.3). Only the connections setting changes; items,
    /// sections and contents are untouched, and cycles are re-checked here.</summary>
    private async Task<FilesResult<FilesOperation>> SetTreeConnectionAsync(PreparedMutation original, bool connect, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The Tree organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Tree organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.TreeType)
            throw new InvalidOperationException("This organisation is not a Tree organisation. Refresh this folder.");
        var connections = TreeConnections(organisation);
        if (connect)
        {
            // The parent item is resolved by name against the issued page, as
            // presented at review; item identities are stable across reloads.
            var parent = original.Page.Items.SingleOrDefault(item =>
                    item.Name.Equals(original.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"‘{original.Name.Trim()}’ is not an item in this Tree. Refresh and try again.");
            var parentId = parent.Id.Value.ToString("D");
            if (parentId.Equals(itemId, StringComparison.OrdinalIgnoreCase)
                || (connections.TryGetValue(itemId, out var currentParent)
                    && currentParent.Equals(parentId, StringComparison.OrdinalIgnoreCase))
                || TreeWouldCycle(connections, itemId, parentId))
                throw new InvalidOperationException("Connecting these items would be a no-op or create a cycle in this Tree. Refresh and try again.");
            connections[itemId] = parentId;
        }
        else if (!connections.Remove(itemId))
            throw new InvalidOperationException("This item is not connected under another item in this Tree. Refresh and try again.");
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "connections", EncodeTreeConnections(connections))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Pins or unpins one item in a Smart organisation under the SAME claimed
    /// fence (Spec s6.B.a.iv.4). Only the pins setting changes; the item itself and
    /// any dynamic match behaviour are untouched.</summary>
    private async Task<FilesResult<FilesOperation>> SetSmartPinAsync(PreparedMutation original, bool pin, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The Smart organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Smart organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.SmartType)
            throw new InvalidOperationException("This organisation is not a Smart organisation. Refresh this folder.");
        var pins = SmartPinIds(organisation);
        if (pin && !pins.Add(itemId))
            throw new InvalidOperationException("This item is already pinned in this Smart organisation. Refresh and try again.");
        if (!pin && !pins.Remove(itemId))
            throw new InvalidOperationException("This item is not pinned in this Smart organisation. Refresh and try again.");
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "pins", string.Join(",", pins))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Removes one Sheet appearance placement under the SAME claimed
    /// fence (Spec s6.B.a.v.4/iii.2). Only the removedAppearances setting
    /// changes; the original item, its contents and Contents membership are
    /// untouched.</summary>
    private async Task<FilesResult<FilesOperation>> RemoveSheetAppearanceAsync(PreparedMutation original, CancellationToken token)
    {
        var folderId = original.Page.ParentID?.ToString("D")
            ?? throw new InvalidOperationException("The Sheet organisation folder is unavailable. Refresh this folder.");
        var itemId = original.OriginalOperation.ItemId.Value.ToString("D");
        var store = OrganisationStoreFor(original.Workspace);
        var organisation = (await store.ListAsync(token).ConfigureAwait(false))
            .SingleOrDefault(candidate => candidate.FolderId == folderId)
            ?? throw new InvalidOperationException("The Sheet organisation no longer exists. Refresh this folder.");
        if (organisation.Type != FilesOrganisation.SheetType)
            throw new InvalidOperationException("This organisation is not a Sheet organisation. Refresh this folder.");
        var removed = SheetRemovedAppearanceIds(organisation);
        if (!removed.Add(itemId))
            throw new InvalidOperationException("This appearance was already removed from the Sheet. Refresh and try again.");
        var updated = organisation with
        {
            Settings = WithOrganisationSetting(organisation, "removedAppearances", string.Join(",", removed))
        };
        await store.UpdateAsync(updated, token).ConfigureAwait(false);
        return FilesResult<FilesOperation>.Success(
            original.OriginalOperation with { State = FilesOperationState.Committed });
    }

    /// <summary>Retries only the SAME detached terminal outcome. Never prepares, claims or mutates Files again.</summary>
    public Task<HomePermissionOperationResult> RetryNativeMutationAuditAsync(PreparedMutation sameOriginal,
        CancellationToken token = default)
    {
        DemandNativeMutation(sameOriginal);
        lock (sameOriginal.Gate)
        {
            if (sameOriginal.Capability is null || sameOriginal.OriginalOutcome is null)
                throw new InvalidOperationException("No source-owned observed mutation outcome is available for audit retry.");
            return ObserveOriginalAsync(_mutationBroker!.RetryCompletionAuditAsync(sameOriginal.Capability, token));
        }
    }

    // Await the SAME actual source task and retain every fault, including siblings that
    // an ordinary await alone would select down to one exception. No replacement work.
    private static async Task<T> ObserveOriginalAsync<T>(Task<T> actual)
    {
        try { return await actual.ConfigureAwait(false); }
        catch when (actual.IsFaulted) { throw actual.Exception!; }
    }
    private static async Task ObserveOriginalAsync(Task actual)
    {
        try { await actual.ConfigureAwait(false); }
        catch when (actual.IsFaulted) { throw actual.Exception!; }
    }
}
