using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace HavenOS.Files;

/// <summary>Hosted hierarchy authority. Structural operations, journal and resumable events commit atomically.</summary>
public sealed partial class DurableDriveProvider : IFilesProvider, IFilesOwningAppRevisionSink
{
    public sealed record Entry(HostedItemMetadata Metadata, bool Deleted = false, DateTimeOffset? DeletedAt = null)
    {
        // Optional on pre-existing and purely virtual records. A trashed device item
        // must be restored from the exact same file, never a replacement at its path.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? DeviceLocationKey { get; init; }
    }
    public sealed record State(IReadOnlyList<Entry> Items, IReadOnlyList<FilesOperation> Operations, IReadOnlyList<FilesChangeEvent> Events)
    {
        public Guid? StoreId { get; init; }
        public DateTimeOffset? StoreCreatedAtUtc { get; init; }
        public Guid? CreationSessionId { get; init; }
        public string? StoreOwnerPrincipalId { get; init; }
        public FilesLocationId? StoreLocationId { get; init; }
        public IReadOnlyList<FilesArtifactReference> Artifacts { get; init; } = [];
        public IReadOnlyList<FilesRevision> Revisions { get; init; } = [];
        public IReadOnlyDictionary<string, string?> RevisionContentReferences { get; init; } = new Dictionary<string, string?>();
        public IReadOnlyList<FilesUploadedContent> UploadedContents { get; init; } = [];
        public IReadOnlyList<FilesEmailShare> Shares { get; init; } = [];
        public IReadOnlyList<FilesShareJournalEntry> ShareJournal { get; init; } = [];
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<FilesBrowserDownloadRegistration>? BrowserDownloads { get; init; }
    }
    private readonly VersionedJsonStateStore<State> _store;
    private readonly string _owner;
    private readonly TimeProvider _shareClock;
    private readonly Guid _creationSessionId = Guid.NewGuid();
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, Channel<bool>>> Subscriptions = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, Channel<bool>> _subscribers;

    public DurableDriveProvider(string statePath, FilesLocationId locationId, string ownerPrincipalId)
        : this(statePath, locationId, ownerPrincipalId, TimeProvider.System) { }

    public DurableDriveProvider(string statePath, FilesLocationId locationId, string ownerPrincipalId, TimeProvider? shareClock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerPrincipalId);
        _owner = ownerPrincipalId;
        _shareClock = shareClock ?? TimeProvider.System;
        _subscribers = Subscriptions.GetOrAdd(Path.GetFullPath(statePath), static _ => new());
        Location = new(locationId, "9to1 Drive", FilesLocationKind.Drive,
            FilesProviderCapabilities.Read | FilesProviderCapabilities.Write | FilesProviderCapabilities.Rename |
            FilesProviderCapabilities.Move | FilesProviderCapabilities.Copy | FilesProviderCapabilities.Trash |
            FilesProviderCapabilities.PermanentDelete | FilesProviderCapabilities.Search |
            FilesProviderCapabilities.ChangeFeed | FilesProviderCapabilities.Sharing, "9to1.drive");
        _store = new(statePath, 1, () => new State([], [], [])
        {
            StoreId = Guid.NewGuid(), StoreCreatedAtUtc = DateTimeOffset.UtcNow,
            CreationSessionId = _creationSessionId, StoreOwnerPrincipalId = _owner, StoreLocationId = locationId
        });
    }

    public FilesLocation Location { get; }

    public async Task<FilesResult<HostedItemMetadata>> GetAsync(HostedItemId itemId, CancellationToken cancellationToken)
    {
        var state = await _store.ReadAsync(cancellationToken);
        var item = state.Items.FirstOrDefault(item => item.Metadata.Id == itemId);
        return item is null || !IsVisible(state, item) ? Fail<HostedItemMetadata>(FilesErrorCode.ItemNotFound, "Item is unavailable.", "Get", itemId) : FilesResult<HostedItemMetadata>.Success(ProjectSharingMetadata(state, item.Metadata));
    }

    public async Task<FilesPage<HostedItemMetadata>> ListAsync(HostedItemId? parentId, FilesSearchQuery? query, string? pageToken, CancellationToken cancellationToken)
    {
        var state = await _store.ReadAsync(cancellationToken);
        int offset = ParseOffset(pageToken);
        int limit = query?.Limit ?? 100;
        if (limit is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(query));
        var scopeId = query?.ParentId ?? parentId;
        var items = state.Items.Where(item => IsVisible(state, item) &&
            (query is null || !query.Recursive
                ? item.Metadata.ParentId == parentId
                : IsInScope(state, item, scopeId)) &&
            (query is null || item.Metadata.Name.Contains(query.Text, StringComparison.OrdinalIgnoreCase)))
            .Select(item => ProjectSharingMetadata(state, item.Metadata)).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Id.Value).ToArray();
        if (offset > items.Length) throw new ArgumentException("Invalid page token.", nameof(pageToken));
        var page = items.Skip(offset).Take(limit).ToArray();
        return new(page, offset + page.Length < items.Length ? (offset + page.Length).ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
    }

    public Task<FilesResult<FilesOperation>> MutateAsync(FilesOperation operation, string? newName, CancellationToken cancellationToken) =>
        MutateCoreAsync(operation, newName, null, [], null, cancellationToken);

    /// <summary>Trusted original Dev import only. No other structural mutation is exposed through
    /// this additive port. The caller owns the actual held Home entry and once-created step IDs.</summary>
    public Task<FilesResult<FilesOperation>> CreateOriginalDeveloperFolderAsync(FilesOperation operation, string newName,
        Guid originalStoreId, IReadOnlyList<FilesItemRevisionPrecondition> originalParents,
        FilesCommitAuthorityGuard originalAuthority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation); ArgumentNullException.ThrowIfNull(originalParents);
        ArgumentNullException.ThrowIfNull(originalAuthority);
        var captured = originalParents.ToArray();
        if (originalStoreId == Guid.Empty || operation.Operation != "CreateFolder" || operation.State != FilesOperationState.Pending ||
            operation.ActorId != _owner || originalAuthority.ActorId != _owner || operation.ItemId.Value == Guid.Empty ||
            captured.Length is 0 or > 65 || captured.Any(value => value is null || value.ItemId.Value == Guid.Empty || value.ExpectedRevision is null) ||
            captured.Select(value => value.ItemId).Distinct().Count() != captured.Length ||
            operation.DestinationParentId is not { } parent || !captured.Any(value => value.ItemId == parent))
            return Task.FromResult(Fail<FilesOperation>(FilesErrorCode.PermissionDenied,
                "Retain the original owned store, parent revisions, once-created folder/step IDs and held commit authority.", operation.Operation, operation.ItemId));
        var actual = MutateCoreAsync(operation, newName, originalStoreId, captured, originalAuthority, cancellationToken);
        _originalDeveloperFolderCommits.Add(actual, new(originalStoreId, operation));
        return actual;
    }

    /// <summary>Owning native browser commit after its actual Home claim. The exact displayed
    /// store revision and parent/item revisions are checked inside the metadata transaction;
    /// the supplied guard holds the same claimed Home fence through durable publication.</summary>
    public Task<FilesResult<FilesOperation>> CommitNativeBrowserStructureAsync(FilesOperation operation,
        string? newName, Guid originalStoreId, string originalStoreRevision,
        IReadOnlyList<FilesItemRevisionPrecondition> originalParents, FilesCommitAuthorityGuard originalAuthority,
        CancellationToken cancellationToken) =>
        CommitNativeBrowserStructureAsync(operation, newName, originalStoreId, originalStoreRevision,
            originalParents, originalAuthority, cancellationToken, null);

    internal Task<FilesResult<FilesOperation>> CommitNativeBrowserStructureAsync(FilesOperation operation,
        string? newName, Guid originalStoreId, string originalStoreRevision,
        IReadOnlyList<FilesItemRevisionPrecondition> originalParents, FilesCommitAuthorityGuard originalAuthority,
        CancellationToken cancellationToken, Func<CancellationToken, ValueTask>? publishDeviceChange,
        FilesOriginalArtifactFile.DeviceMove? deviceMove = null)
    {
        ArgumentNullException.ThrowIfNull(operation); ArgumentNullException.ThrowIfNull(originalParents);
        ArgumentNullException.ThrowIfNull(originalAuthority);
        var parents = originalParents.ToArray();
        if (deviceMove is not null && (publishDeviceChange is null ||
                operation.Operation is not ("Move" or "Rename" or "Delete" or "Restore" or "Copy")) ||
            deviceMove is null && publishDeviceChange is not null && operation.Operation != "CreateFolder" ||
            originalStoreId == Guid.Empty || string.IsNullOrWhiteSpace(originalStoreRevision)
            || operation.State != FilesOperationState.Pending || operation.Id.Value == Guid.Empty
            || operation.ItemId.Value == Guid.Empty || operation.ActorId != _owner || originalAuthority.ActorId != _owner
            || operation.Operation is not ("CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet" or "Rename" or "Move" or "Delete" or "Restore" or "Copy" or "Purge") || parents.Length > 2
            || parents.Any(parent => parent is null || parent.ItemId.Value == Guid.Empty || parent.ExpectedRevision is null)
            || parents.Select(parent => parent.ItemId).Distinct().Count() != parents.Length
            || operation.Operation is "CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet" && (operation.BaseRevisionId is not null
                || operation.DestinationParentId is not { } destination || parents.Length != 1 || parents[0].ItemId != destination)
            || operation.Operation is not ("CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet") && operation.BaseRevisionId is null
            || operation.Operation is "Delete" or "Restore" or "Move" or "Purge" && newName is not null
            || operation.Operation == "Copy" && (operation.DestinationParentId is not { } copyDestination
                || parents.Length != 1 || parents[0].ItemId != copyDestination)
            || operation.Operation == "Purge" && parents.Length != 0
            || operation.Operation != "Move" && parents.Length > 1
            || operation.Operation == "Move" && (operation.DestinationParentId is not { } moveDestination
                || !parents.Any(parent => parent.ItemId == moveDestination)
                || operation.SourceParentId is { } sourceParent && !parents.Any(parent => parent.ItemId == sourceParent)))
            return Task.FromResult(Fail<FilesOperation>(FilesErrorCode.PermissionDenied,
                "Retain the exact native browser operation, original store/parents and held Home commit guard.", operation.Operation, operation.ItemId));
        return MutateCoreAsync(operation, newName, originalStoreId, parents, originalAuthority,
            cancellationToken, originalStoreRevision, publishDeviceChange: publishDeviceChange, deviceMove: deviceMove);
    }

    private async Task<FilesResult<FilesOperation>> MutateCoreAsync(FilesOperation operation, string? newName,
        Guid? originalStoreId, IReadOnlyList<FilesItemRevisionPrecondition> originalParents,
        FilesCommitAuthorityGuard? originalAuthority, CancellationToken cancellationToken,
        string? expectedStoreRevision = null, FilesShareId? sharedAccess = null, Guid? sharedStoreId = null,
        Func<CancellationToken, ValueTask>? publishDeviceChange = null, FilesOriginalArtifactFile.DeviceMove? deviceMove = null)
    {
        FilesResult<FilesOperation>? result = null;
        try
        {
        State? sharedSnapshot = null;
        async ValueTask ValidateAuthorityAsync(CancellationToken token)
        {
            await originalAuthority!.ValidateAsync(token).ConfigureAwait(false);
            if (sharedAccess is { } shared && sharedSnapshot is { } snapshot &&
                !CanUseShare(snapshot, shared, operation.ActorId, operation.ItemId, write: true))
                throw new FilesCommitAuthorityChangedException();
        }
        Task<State> actual;
        ValueTask PublishDeviceAsync(CancellationToken token) =>
            result is { IsSuccess: true, Value.State: FilesOperationState.Committed }
                ? publishDeviceChange!(token) : ValueTask.CompletedTask;
        try { actual = _store.UpdateWithPublicationAsync(state =>
        {
            if (originalStoreId is { } store && state.StoreId != store) throw new OriginalFilesStoreChangedException();
            if (expectedStoreRevision is not null && (state.StoreOwnerPrincipalId != _owner ||
                state.StoreLocationId != Location.Id || expectedStoreRevision != Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state)))))
            { result = Fail<FilesOperation>(FilesErrorCode.RevisionConflict, "The displayed Files store changed before publication.", operation.Operation, operation.ItemId); return state; }
            foreach (var expected in originalParents)
            {
                var actual = state.Items.SingleOrDefault(value => value.Metadata.Id == expected.ItemId);
                if (actual is null || !IsVisible(state, actual) || actual.Metadata.Kind != HostedItemKind.Folder ||
                    actual.Metadata.CurrentRevisionId != expected.ExpectedRevision)
                { result = Fail<FilesOperation>(FilesErrorCode.RevisionConflict, "An original project parent changed before folder publication.", operation.Operation, operation.ItemId); return state; }
            }
            if (sharedAccess is not null && (sharedStoreId is null || state.StoreId != sharedStoreId))
                throw new FilesCommitAuthorityChangedException();
            if (sharedAccess is { } shared && (originalAuthority is null || originalAuthority.ActorId != operation.ActorId ||
                operation.Operation != "Rename" || operation.State != FilesOperationState.Pending || operation.Id.Value == Guid.Empty ||
                !CanUseShare(state, shared, operation.ActorId, operation.ItemId, write: true)))
            { result = Fail<FilesOperation>(FilesErrorCode.PermissionDenied, "The current grant does not permit this action on this item.", operation.Operation, operation.ItemId); return state; }
            if (sharedAccess is not null) sharedSnapshot = state;
            var prior = state.Operations.FirstOrDefault(item => item.Id == operation.Id);
            if (originalStoreId is not null && prior is not null)
            { result = Fail<FilesOperation>(FilesErrorCode.InvalidState, "The original setup step is already recorded; inspect its outcome without another folder admission.", operation.Operation, operation.ItemId); return state; }
            if (prior is not null)
            {
                result = prior.ActorId == operation.ActorId && prior.ItemId == operation.ItemId && prior.Operation == operation.Operation &&
                    prior.DestinationParentId == operation.DestinationParentId && prior.BaseRevisionId == operation.BaseRevisionId && prior.Payload?.NewName == newName
                    ? FilesResult<FilesOperation>.Success(prior) : Fail<FilesOperation>(FilesErrorCode.InvalidState, "Operation ID was reused with different arguments.", operation.Operation, operation.ItemId);
                return state;
            }
            if (sharedAccess is null && operation.ActorId != _owner)
            { result = Fail<FilesOperation>(FilesErrorCode.PermissionDenied, "Caller does not own this Drive.", operation.Operation, operation.ItemId); return state; }
            var existing = state.Items.FirstOrDefault(item => item.Metadata.Id == operation.ItemId);
            bool create = operation.Operation is "CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet";
            if ((!create && existing is null) || (create && existing is not null))
            { result = Fail<FilesOperation>(FilesErrorCode.ItemNotFound, "Invalid target identity.", operation.Operation, operation.ItemId); return state; }
            if (!create && !IsVisible(state, existing!) && operation.Operation is not ("Restore" or "Purge"))
            { result = Fail<FilesOperation>(FilesErrorCode.ItemNotFound, "Item is in Trash.", operation.Operation, operation.ItemId); return state; }
            if (operation.Operation == "Restore" && !existing!.Deleted)
            { result = Fail<FilesOperation>(FilesErrorCode.InvalidState, "Only a deleted item can be restored.", operation.Operation, operation.ItemId); return state; }
            if (operation.Operation == "Purge" && !existing!.Deleted)
            { result = Fail<FilesOperation>(FilesErrorCode.InvalidState, "Only a trashed item can be permanently deleted.", operation.Operation, operation.ItemId); return state; }
            if (!create && operation.BaseRevisionId != existing!.Metadata.CurrentRevisionId)
            { result = Fail<FilesOperation>(FilesErrorCode.RevisionConflict, "The item changed; refresh before retrying.", operation.Operation, operation.ItemId); return state; }
            if (operation.Operation == "Move" && operation.SourceParentId != existing!.Metadata.ParentId)
            { result = Fail<FilesOperation>(FilesErrorCode.RevisionConflict, "The original source folder changed; refresh before moving.", operation.Operation, operation.ItemId); return state; }
            if (operation.Operation == "Move" && operation.DestinationParentId == existing!.Metadata.ParentId)
            { result = Fail<FilesOperation>(FilesErrorCode.InvalidState, "The item is already in this folder.", operation.Operation, operation.ItemId); return state; }
            var name = create || operation.Operation is "Rename" or "Copy" ? newName : existing!.Metadata.Name;
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', '\0']) >= 0)
            { result = Fail<FilesOperation>(FilesErrorCode.InvalidName, "Name must be a single non-empty path component.", operation.Operation, operation.ItemId); return state; }
            var parent = create || operation.Operation is "Move" or "Copy" ? operation.DestinationParentId : existing!.Metadata.ParentId;
            if (parent is { } parentId && operation.Operation != "Purge")
            {
                var destination = state.Items.FirstOrDefault(item => item.Metadata.Id == parentId);
                if (destination is null || !IsVisible(state, destination) || destination.Metadata.Kind != HostedItemKind.Folder)
                { result = Fail<FilesOperation>(FilesErrorCode.DestinationUnavailable, "Destination folder is unavailable.", operation.Operation, operation.ItemId); return state; }
                var cursor = destination;
                var ancestry = new HashSet<HostedItemId>();
                while (cursor is not null)
                {
                    if (!ancestry.Add(cursor.Metadata.Id))
                    { result = Fail<FilesOperation>(FilesErrorCode.InvalidState, "Stored folder ancestry contains a cycle.", operation.Operation, operation.ItemId); return state; }
                    if (cursor.Metadata.Id == operation.ItemId)
                    { result = Fail<FilesOperation>(FilesErrorCode.InvalidState, "A folder cannot contain itself.", operation.Operation, operation.ItemId); return state; }
                    cursor = state.Items.FirstOrDefault(item => item.Metadata.Id == cursor.Metadata.ParentId);
                }
            }
            FilesEmailShare[] inheritedSharesToPreserve = [];
            if (operation.Operation == "Move")
            {
                if (operation.PermissionInheritancePolicy is { } selectedPolicy && !Enum.IsDefined(selectedPolicy))
                { result = Fail<FilesOperation>(FilesErrorCode.InvalidState, "Choose a supported permission inheritance policy.", operation.Operation, operation.ItemId); return state; }
                bool permissionChanges = MoveChangesEffectivePermissions(state, operation.ItemId, parent, DateTimeOffset.UtcNow);
                if (permissionChanges && (operation.PermissionInheritancePolicy is null or FilesPermissionInheritancePolicy.RequireApprovalOnChange))
                {
                    result = Fail<FilesOperation>(FilesErrorCode.PermissionRequired,
                        "Review the affected direct and inherited grants, then choose Preserve current access or Use destination access.",
                        operation.Operation, operation.ItemId);
                    return state;
                }
                if (permissionChanges && operation.PermissionInheritancePolicy is FilesPermissionInheritancePolicy.PreserveExplicitGrants)
                    inheritedSharesToPreserve = InheritedSharesToPreserve(state, operation.ItemId, parent, DateTimeOffset.UtcNow);
            }
            if (operation.Operation is not ("CreateFolder" or "CreateProject" or "CreateTree" or "CreateSmart" or "CreateTimeline" or "CreatePipeline" or "CreateCatalogue" or "CreateStash" or "CreateMatrix" or "CreateSheet" or "Rename" or "Move" or "Delete" or "Restore" or "Copy" or "Purge"))
            { result = FilesProviderCapabilityExtensions.Unsupported<FilesOperation>(Location, operation.Operation); return state; }
            bool NameTaken(string candidate) => state.Items.Any(item => !item.Deleted && item.Metadata.Id != operation.ItemId && item.Metadata.ParentId == parent && item.Metadata.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase));
            if (operation.Operation == "Copy")
            {
                // Keep-both is the copy collision policy: uniquify inside this transaction
                // (the source itself counts as taken) so a race after review can never
                // silently overwrite an existing item.
                bool Taken(string candidate) => state.Items.Any(item => !item.Deleted && item.Metadata.ParentId == parent && item.Metadata.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase));
                var dot = name!.LastIndexOf('.');
                var (stem, extension) = dot > 0 && existing!.Metadata.Kind == HostedItemKind.File ? (name[..dot], name[dot..]) : (name, string.Empty);
                var attempt = 0;
                while (Taken(name))
                {
                    attempt++;
                    name = attempt == 1 ? $"{stem} (copy){extension}" : $"{stem} (copy {attempt}){extension}";
                    if (attempt > 1000) break;
                }
            }
            if (operation.Operation is not ("Delete" or "Purge") && NameTaken(name!))
            { result = Fail<FilesOperation>(FilesErrorCode.NameConflict, "Destination already contains this name.", operation.Operation, operation.ItemId); return state; }
            var now = DateTimeOffset.UtcNow;
            var revision = new FilesRevisionId(Guid.NewGuid());
            IReadOnlyList<FilesEmailShare> shares = state.Shares;
            if (inheritedSharesToPreserve.Length != 0)
            {
                shares = [.. state.Shares, .. inheritedSharesToPreserve.Select(grant => new FilesEmailShare(
                    grant.Share with { Id = new FilesShareId(Guid.NewGuid()), ItemId = operation.ItemId,
                        CreatedAt = now, IsRevoked = false }, grant.RecipientEmail, _owner))];
            }
            if (operation.Operation == "Copy")
            {
                // Independent copy: new identities and revisions for the item and its live
                // descendants; shares are not copied; trashed descendants stay behind.
                var subtree = SubtreeIds(state, operation.ItemId);
                var sources = subtree.Select(id => state.Items.First(item => item.Metadata.Id == id))
                    .Where(item => !item.Deleted && IsVisible(state, item))
                    .OrderBy(item => item.Metadata.ParentId is null ? 0 : 1).ToArray();
                var idMap = sources.ToDictionary(item => item.Metadata.Id, _ => new HostedItemId(Guid.NewGuid()));
                var copied = new List<Entry>();
                var copyEvents = new List<FilesChangeEvent>();
                FilesRevisionId? rootRevision = null;
                foreach (var source in sources)
                {
                    var copyRevision = new FilesRevisionId(Guid.NewGuid());
                    if (source.Metadata.Id == operation.ItemId) rootRevision = copyRevision;
                    var copyParent = source.Metadata.Id == operation.ItemId ? parent
                        : source.Metadata.ParentId is { } oldParent && idMap.TryGetValue(oldParent, out var mapped) ? (HostedItemId?)mapped : null;
                    var copyMetadata = source.Metadata with
                    {
                        Id = idMap[source.Metadata.Id], ParentId = copyParent,
                        Name = source.Metadata.Id == operation.ItemId ? name! : source.Metadata.Name,
                        CurrentRevisionId = copyRevision, CreatedAt = now, ModifiedAt = now, IsShared = false
                    };
                    copied.Add(new Entry(copyMetadata));
                    copyEvents.Add(new FilesChangeEvent(Guid.NewGuid().ToString("N"),
                        new(state.Events.Count + copyEvents.Count + 1), operation.Id, copyMetadata.Id, operation.ActorId,
                        operation.Operation, source.Metadata.CurrentRevisionId, copyRevision, now, copyMetadata));
                }
                if (deviceMove is { } copy)
                {
                    if (copied.Count != 1 || copy.Name != name || copy.OldName != existing!.Metadata.Name ||
                        copy.Folder != (existing.Metadata.Kind == HostedItemKind.Folder) ||
                        existing.Metadata.ParentId != parent || copy.From != copy.To ||
                        existing.DeviceLocationKey is { } key && key != copy.Original.Key)
                    {
                        result = Fail<FilesOperation>(FilesErrorCode.RevisionConflict,
                            "The item or destination changed. Refresh before duplicating.", operation.Operation, operation.ItemId);
                        return state;
                    }
                    if (!copy.Folder)
                    {
                        var src = state.UploadedContents.SingleOrDefault(row => row.FileId == operation.ItemId &&
                            row.RevisionId == operation.BaseRevisionId);
                        if (src is null || rootRevision is not { } head ||
                            state.RevisionContentReferences.GetValueOrDefault(src.RevisionId.ToString()) != copy.OldReference)
                        {
                            result = Fail<FilesOperation>(FilesErrorCode.RevisionConflict,
                                "The source content changed. Refresh before duplicating.", operation.Operation, operation.ItemId);
                            return state;
                        }
                        var target = copied[0].Metadata;
                        var revisionRow = new FilesRevision(head, target.Id, null, now, _owner,
                            "files-upload", src.ContentHash, src.SizeBytes, "files", head.ToString(), true);
                        var independent = src with { FileId = target.Id, RevisionId = head, ExpectedRevision = null,
                            ParentFolderId = parent, Name = copy.Name, CommittedAt = now, ProviderContentReference = copy.NewReference };
                        state = state with
                        {
                            Revisions = [.. state.Revisions, revisionRow],
                            UploadedContents = [.. state.UploadedContents, independent],
                            RevisionContentReferences = new Dictionary<string, string?>(state.RevisionContentReferences)
                                { [head.ToString()] = copy.NewReference }
                        };
                    }
                }
                var copyCommitted = operation with
                {
                    State = FilesOperationState.Committed, ResultRevisionId = rootRevision, UpdatedAt = now,
                    Payload = (operation.Payload ?? new FilesOperationPayload()) with { NewName = name },
                    Sequence = state.Events.Count + 1
                };
                result = FilesResult<FilesOperation>.Success(copyCommitted);
                return state with
                {
                    Items = [.. state.Items, .. copied], Shares = shares,
                    Operations = [.. state.Operations, copyCommitted], Events = [.. state.Events, .. copyEvents]
                };
            }
            if (operation.Operation == "Purge")
            {
                // Permanent deletion removes the trashed entry, its whole retained subtree
                // and every direct grant on those items. Revision records are retained as
                // orphaned history metadata; no live item can reach them.
                var removed = SubtreeIds(state, operation.ItemId);
                var purgeCommitted = operation with
                {
                    State = FilesOperationState.Committed, ResultRevisionId = revision, UpdatedAt = now,
                    Payload = (operation.Payload ?? new FilesOperationPayload()) with { NewName = newName },
                    Sequence = state.Events.Count + 1
                };
                var purgeChange = new FilesChangeEvent(Guid.NewGuid().ToString("N"), new(state.Events.Count + 1),
                    operation.Id, operation.ItemId, operation.ActorId, operation.Operation, operation.BaseRevisionId, revision, now, existing!.Metadata);
                result = FilesResult<FilesOperation>.Success(purgeCommitted);
                return state with
                {
                    Items = state.Items.Where(item => !removed.Contains(item.Metadata.Id)).ToArray(),
                    Shares = state.Shares.Where(share => !removed.Contains(share.Share.ItemId)).ToArray(),
                    Operations = [.. state.Operations, purgeCommitted], Events = [.. state.Events, purgeChange]
                };
            }
            var metadata = create ? new HostedItemMetadata(operation.ItemId, Location.Id, parent, name!, HostedItemKind.Folder, null, _owner, "personal", null, now, now, revision, SyncAvailability.AlwaysAvailable, false, null) :
                existing!.Metadata with { Name = name!, ParentId = parent, CurrentRevisionId = revision, ModifiedAt = now, IsShared = false };
            if (operation.Operation == "Move")
                metadata = ProjectSharingMetadata(state with { Shares = shares }, metadata);
            if (deviceMove is not null && (existing is null ||
                deviceMove.Folder != (metadata.Kind == HostedItemKind.Folder) ||
                existing.DeviceLocationKey is { } expectedKey && expectedKey != deviceMove.Original.Key ||
                operation.Operation != "Restore" && existing.Metadata.Name != deviceMove.OldName ||
                operation.Operation != "Delete" && metadata.Name != deviceMove.Name))
            {
                result = Fail<FilesOperation>(FilesErrorCode.RevisionConflict,
                    "The selected item changed. Refresh its folder and try again.", operation.Operation, operation.ItemId);
                return state;
            }
            var entry = new Entry(metadata, operation.Operation == "Delete", operation.Operation == "Delete" ? now : null)
            {
                DeviceLocationKey = deviceMove?.Original.Key ?? existing?.DeviceLocationKey
            };
            if (!create && expectedStoreRevision is not null)
                state = PreserveFileContents(state, existing!.Metadata, metadata, deviceMove);
            var committed = operation with { State = FilesOperationState.Committed, ResultRevisionId = revision, UpdatedAt = now,
                Payload = (operation.Payload ?? new FilesOperationPayload()) with { NewName = newName }, Sequence = state.Events.Count + 1 };
            var change = new FilesChangeEvent(Guid.NewGuid().ToString("N"), new(state.Events.Count + 1), operation.Id, operation.ItemId, operation.ActorId, operation.Operation, operation.BaseRevisionId, revision, now, metadata);
            result = FilesResult<FilesOperation>.Success(committed);
            return state with { Items = [.. state.Items.Where(item => item.Metadata.Id != operation.ItemId), entry],
                Shares = shares, Operations = [.. state.Operations, committed], Events = [.. state.Events, change] };
        }, originalAuthority is null ? null : ValidateAuthorityAsync,
            publishDeviceChange is null ? null : PublishDeviceAsync, cancellationToken); }
        catch (OperationCanceledException original) when (originalAuthority is not null)
        { throw new AggregateException("The original folder commit source returned no canceled original Task; outcome may be unknown.", original); }
        try { await actual.ConfigureAwait(false); }
        catch when (originalAuthority is not null && actual.IsFaulted &&
            actual.Exception!.InnerExceptions.Count != 1) { throw actual.Exception!; }
        catch (Exception) when (originalAuthority is not null && actual.IsFaulted &&
            actual.Exception!.InnerException is not (OriginalFilesStoreChangedException or FilesCommitAuthorityChangedException or FilesDirectoryCollisionException or FilesDeviceChangedException))
        { throw actual.Exception!; }
        }
        catch (FilesDeviceChangedException error) when (deviceMove is not null)
        { return Fail<FilesOperation>(FilesErrorCode.RevisionConflict, error.Message, operation.Operation, operation.ItemId); }
        catch (FilesDirectoryCollisionException) when (publishDeviceChange is not null)
        { return Fail<FilesOperation>(FilesErrorCode.NameConflict, "A file or folder already has that name. Choose another.", operation.Operation, operation.ItemId); }
        catch (OriginalFilesStoreChangedException)
        { return Fail<FilesOperation>(FilesErrorCode.RevisionConflict, "The destination changed. Refresh the folder and try again.", operation.Operation, operation.ItemId); }
        catch (FilesCommitAuthorityChangedException)
        { return Fail<FilesOperation>(FilesErrorCode.PermissionDenied, "Access changed before Files could finish the update.", operation.Operation, operation.ItemId); }
        if (result!.IsSuccess) foreach (var subscriber in _subscribers.Values) subscriber.Writer.TryWrite(true);
        return result;
    }

    public async Task<FilesPage<FilesChangeEvent>> GetChangesAsync(FilesChangeCursor? after, int limit, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(limit));
        var state = await _store.ReadAsync(cancellationToken);
        long cursor = after?.Revision ?? 0;
        if (cursor < 0 || cursor > state.Events.Count) throw new ArgumentException("Invalid change cursor.", nameof(after));
        var page = state.Events.Where(item => item.Cursor.Revision > cursor).Take(limit).ToArray();
        return new(page, page.Length > 0 && page[^1].Cursor.Revision < state.Events.Count ? page[^1].Cursor.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
    }

    public async IAsyncEnumerable<FilesChangeEvent> SubscribeAsync(FilesChangeCursor? after, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        _subscribers[id] = wake;
        try
        {
            var cursor = after;
            while (true)
            {
                var page = await GetChangesAsync(cursor, 500, cancellationToken);
                foreach (var item in page.Items) { cursor = item.Cursor; yield return item; }
                if (page.NextPageToken is not null) continue;
                await wake.Reader.ReadAsync(cancellationToken);
            }
        }
        finally { _subscribers.TryRemove(id, out _); }
    }

    // Recursive-search scope: an item is in scope when its ancestry passes through the
    // scope folder (or anywhere when the scope is the root). Cycle-safe.
    private static bool IsInScope(State state, Entry entry, HostedItemId? scopeId)
    {
        if (scopeId is null) return true;
        var seen = new HashSet<HostedItemId>();
        Entry? cursor = entry;
        while (cursor is not null && seen.Add(cursor.Metadata.Id))
        {
            if (cursor.Metadata.ParentId == scopeId) return true;
            cursor = cursor.Metadata.ParentId is { } parent
                ? state.Items.FirstOrDefault(item => item.Metadata.Id == parent) : null;
        }
        return false;
    }

    // The item itself plus every entry below it, cycle-safe. Trashed subtrees included
    // so permanent deletion removes the whole retained tree.
    private static HashSet<HostedItemId> SubtreeIds(State state, HostedItemId rootId)
    {
        var ids = new HashSet<HostedItemId> { rootId };
        var frontier = new Queue<HostedItemId>();
        frontier.Enqueue(rootId);
        while (frontier.TryDequeue(out var current))
            foreach (var child in state.Items.Where(item => item.Metadata.ParentId == current))
                if (ids.Add(child.Metadata.Id)) frontier.Enqueue(child.Metadata.Id);
        return ids;
    }

    private static bool IsVisible(State state, Entry entry)
    {
        var seen = new HashSet<HostedItemId>();
        Entry? cursor = entry;
        while (cursor is not null)
        {
            if (cursor.Deleted || !seen.Add(cursor.Metadata.Id)) return false;
            if (cursor.Metadata.ParentId is not { } parent) return true;
            cursor = state.Items.FirstOrDefault(item => item.Metadata.Id == parent);
            if (cursor is null) return false;
        }
        return true;
    }

    private static int ParseOffset(string? token) => token is null ? 0 : int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var offset) && offset >= 0 ? offset : throw new ArgumentException("Invalid page token.", nameof(token));
    private static FilesResult<T> Fail<T>(FilesErrorCode code, string message, string action, HostedItemId id) =>
        FilesResult<T>.Failure(new(code, message, "9to1.Files." + action, id.ToString(),
            code is FilesErrorCode.RevisionConflict or FilesErrorCode.NameConflict or FilesErrorCode.PermissionRequired, false));
}
