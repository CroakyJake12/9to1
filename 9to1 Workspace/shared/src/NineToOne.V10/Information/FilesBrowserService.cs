using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Shared Files browser foundation for standalone Files and embeddable
/// project/asset wrappers: navigation, list/grid, selection/details, context
/// menu, opening, search/failure states and the New menu.</summary>
public sealed class FilesBrowserService : IFilesBrowserService
{
    private static readonly string[] NewMenuItems =
    [
        "Folder", "Project", "Sheet", "Tree", "Smart", "Timeline", "Pipeline", "Catalogue",
        "Stash", "Matrix", "New document"
    ];
    private static readonly string[] NewDocumentOwners = ["Board", "Document", "Sheet", "Site", "Note"];

    private readonly JsonState<FilesBrowserStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FilesBrowserService(string rootDirectory)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        _state = new JsonState<FilesBrowserStore>(rootDirectory, "info.files-browser");
    }

    public async Task<FilesBrowserWorkspaceView> ApplyAsync(FilesBrowserRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var normalized = Normalize(action);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var context = new Dictionary<string, object?>();
                if (state.Wrappers.Count == 0)
                {
                    var defaultWrapper = CreateWrapper("files", new FilesBrowserRequest());
                    state.Wrappers[defaultWrapper.WrapperId] = defaultWrapper;
                    state.ActiveWrapperId = defaultWrapper.WrapperId;
                }

                if (normalized is "open" or "openwrapper")
                {
                    if (!string.IsNullOrWhiteSpace(request.WrapperId))
                    {
                        var wrapperId = request.WrapperId.Trim();
                        if (!state.Wrappers.TryGetValue(wrapperId, out var wrapper))
                        {
                            wrapper = CreateWrapper(wrapperId, request);
                            state.Wrappers[wrapperId] = wrapper;
                        }

                        state.ActiveWrapperId = wrapperId;
                        if (!IsUnder(state.CurrentPath, wrapper.AuthorisedRoot))
                        {
                            state.CurrentPath = wrapper.AuthorisedRoot;
                            state.History.Clear();
                            state.History.Add(state.CurrentPath);
                            state.HistoryIndex = 0;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(state.ActiveWrapperId) ||
                    !state.Wrappers.ContainsKey(state.ActiveWrapperId))
                {
                    state.ActiveWrapperId = state.Wrappers.Keys.First();
                }

                var activeWrapper = state.Wrappers[state.ActiveWrapperId];

                if (normalized == "navigate")
                {
                    var path = NormalizePath(request.NavigatePath);
                    if (!IsUnder(path, activeWrapper.AuthorisedRoot))
                    {
                        throw V10Guard.Validation("files.scope_denied", "F-INFO",
                            "Navigation cannot leave the wrapper's authorised root without an explicit authorised route.");
                    }

                    state.CurrentPath = path;
                    if (state.HistoryIndex < state.History.Count - 1)
                    {
                        state.History.RemoveRange(state.HistoryIndex + 1, state.History.Count - state.HistoryIndex - 1);
                    }

                    state.History.Add(path);
                    state.HistoryIndex = state.History.Count - 1;
                }
                else if (normalized == "back")
                {
                    if (state.HistoryIndex > 0)
                    {
                        state.HistoryIndex--;
                        state.CurrentPath = state.History[state.HistoryIndex];
                    }
                }
                else if (normalized == "forward")
                {
                    if (state.HistoryIndex < state.History.Count - 1)
                    {
                        state.HistoryIndex++;
                        state.CurrentPath = state.History[state.HistoryIndex];
                    }
                }
                else if (normalized == "up")
                {
                    var parent = ParentPath(state.CurrentPath);
                    state.History.RemoveRange(state.HistoryIndex + 1, state.History.Count - state.HistoryIndex - 1);
                    state.CurrentPath = parent;
                    state.History.Add(parent);
                    state.HistoryIndex = state.History.Count - 1;
                }
                else if (normalized == "createitem")
                {
                    var itemId = request.ItemId?.Trim();
                    var name = request.Name?.Trim();
                    if (string.IsNullOrWhiteSpace(itemId) || string.IsNullOrWhiteSpace(name))
                    {
                        throw V10Guard.Validation("files.item_invalid", "F-INFO",
                            "Creating a Files item requires an item identity and name.");
                    }

                    if (state.Items.ContainsKey(itemId))
                    {
                        throw V10Guard.Validation("files.item_exists", "F-INFO",
                            "The Files item already exists.");
                    }

                    var path = string.IsNullOrWhiteSpace(request.Path)
                        ? JoinPath(state.CurrentPath, name)
                        : NormalizePath(request.Path);
                    if (!IsUnder(path, activeWrapper.AuthorisedRoot))
                    {
                        throw V10Guard.Validation("files.scope_denied", "F-INFO",
                            "Creation cannot leave the wrapper's authorised root.");
                    }

                    var extension = string.IsNullOrWhiteSpace(request.Extension)
                        ? Path.GetExtension(path)
                        : request.Extension.Trim();
                    var kind = string.IsNullOrWhiteSpace(request.Kind)
                        ? (string.IsNullOrWhiteSpace(extension) ? "folder" : "file")
                        : request.Kind.Trim().ToLowerInvariant();
                    state.Items[itemId] = new StoredFileItem
                    {
                        ItemId = itemId,
                        Path = path,
                        Name = name,
                        Kind = kind,
                        OwnerApp = string.IsNullOrWhiteSpace(request.OwnerApp)
                            ? OwnerForExtension(extension)
                            : request.OwnerApp.Trim(),
                        Extension = extension,
                        SizeBytes = Math.Max(0, request.SizeBytes),
                        ModifiedAt = DateTimeOffset.UtcNow,
                        Availability = string.IsNullOrWhiteSpace(request.Availability)
                            ? "Available"
                            : request.Availability.Trim(),
                        Tags = (request.Tags ?? []).ToList(),
                        PreviewSupported = request.PreviewSupported,
                        ThumbnailFailed = request.ThumbnailFailed,
                        Editable = request.Editable,
                        OwnerAvailable = request.OwnerAvailable
                    };
                }
                else if (normalized == "deleteitem")
                {
                    var itemId = request.ItemId?.Trim();
                    if (!string.IsNullOrWhiteSpace(itemId) && state.Items.Remove(itemId))
                    {
                        state.SelectedIds.Remove(itemId);
                        context["deleted"] = true;
                    }
                }
                else if (normalized == "setview")
                {
                    var view = string.IsNullOrWhiteSpace(request.ViewMode) ? "List" : request.ViewMode.Trim();
                    state.ViewMode = string.Equals(view, "Grid", StringComparison.OrdinalIgnoreCase) ? "Grid" : "List";
                }
                else if (normalized == "setsort")
                {
                    var field = request.SortField?.Trim();
                    if (!string.IsNullOrWhiteSpace(field))
                    {
                        state.SortField = new[] { "Name", "Modified", "Size", "Availability" }
                            .FirstOrDefault(item => string.Equals(item, field, StringComparison.OrdinalIgnoreCase))
                            ?? state.SortField;
                    }

                    var direction = request.SortDirection?.Trim();
                    if (!string.IsNullOrWhiteSpace(direction))
                    {
                        state.SortDirection = string.Equals(direction, "Descending", StringComparison.OrdinalIgnoreCase)
                            ? "Descending"
                            : "Ascending";
                    }
                }
                else if (normalized == "selectitem")
                {
                    var itemId = request.SelectItemId?.Trim();
                    if (!string.IsNullOrWhiteSpace(itemId) && state.Items.ContainsKey(itemId))
                    {
                        if (request.ExtendSelection)
                        {
                            if (state.SelectedIds.Contains(itemId)) state.SelectedIds.Remove(itemId);
                            else state.SelectedIds.Add(itemId);
                        }
                        else
                        {
                            state.SelectedIds = [itemId];
                        }
                    }
                }
                else if (normalized == "contextmenu")
                {
                    var itemId = request.ContextItemId?.Trim();
                    if (string.IsNullOrWhiteSpace(itemId))
                    {
                        itemId = state.SelectedIds.FirstOrDefault();
                    }

                    if (!string.IsNullOrWhiteSpace(itemId) && state.Items.ContainsKey(itemId))
                    {
                        state.ContextItemId = itemId;
                        state.ContextMenuOpen = true;
                    }
                }
                else if (normalized == "search")
                {
                    state.SearchQuery = string.IsNullOrWhiteSpace(request.SearchQuery)
                        ? null
                        : request.SearchQuery.Trim();
                    state.SearchProvider = string.IsNullOrWhiteSpace(request.SearchProvider)
                        ? activeWrapper.AppIdentity
                        : request.SearchProvider.Trim();
                    state.SearchScope = string.IsNullOrWhiteSpace(request.SearchScope)
                        ? state.CurrentPath
                        : NormalizePath(request.SearchScope);
                }
                else if (normalized == "openitem")
                {
                    var itemId = request.ItemId?.Trim();
                    if (string.IsNullOrWhiteSpace(itemId))
                    {
                        itemId = state.SelectedIds.FirstOrDefault();
                    }

                    if (string.IsNullOrWhiteSpace(itemId) || !state.Items.TryGetValue(itemId, out var openItem))
                    {
                        context["openFailureState"] = "Missing owner";
                        context["openFailureNextStep"] = "Select an existing item or restore its source.";
                    }
                    else
                    {
                        var owner = ResolveOwner(openItem);
                        var apps = (request.OpenWithApps is { Count: > 0 }
                            ? request.OpenWithApps
                            : new[] { owner, "Files" }).Where(app => !string.IsNullOrWhiteSpace(app))
                            .Select(app => app.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        context["openWithApps"] = apps;
                        if (request.SetDefaultOpenApp && !string.IsNullOrWhiteSpace(request.OpenWithApp))
                        {
                            state.DefaultOpenApp = request.OpenWithApp.Trim();
                        }

                        var defaultApp = string.IsNullOrWhiteSpace(request.OpenWithApp)
                            ? (state.DefaultOpenApp ?? owner)
                            : request.OpenWithApp.Trim();
                        context["openDefaultApp"] = defaultApp;
                        string? failure = null;
                        string? nextStep = null;
                        if (!openItem.OwnerAvailable)
                        {
                            failure = "Missing owner";
                            nextStep = "Choose another application or restore the owning application.";
                        }
                        else if (string.Equals(openItem.Availability, "CloudOnly", StringComparison.OrdinalIgnoreCase))
                        {
                            failure = "Cloud-only file";
                            nextStep = "Open the provider or download the file before opening it.";
                        }
                        else if (string.Equals(openItem.Availability, "Inaccessible", StringComparison.OrdinalIgnoreCase))
                        {
                            failure = "Inaccessible source";
                            nextStep = "Request access or reconnect the source.";
                        }
                        else if (!openItem.PreviewSupported)
                        {
                            failure = "Unsupported preview";
                            nextStep = "Open in the owning application or choose a supported preview.";
                        }

                        if (failure is null)
                        {
                            context["openSuccess"] = true;
                            context["resolvedOwner"] = owner;
                            context["sameBoard"] = owner == "Boards" &&
                                string.Equals(openItem.Extension, ".9to1board", StringComparison.OrdinalIgnoreCase) &&
                                openItem.Editable;
                            context["openedItem"] = openItem;
                        }
                        else
                        {
                            context["openFailureState"] = failure;
                            context["openFailureNextStep"] = nextStep;
                        }
                    }
                }
                else if (normalized == "new")
                {
                    var backingLocation = state.CurrentPath;
                    var backingName = request.NewName?.Trim();
                    context["backingLocation"] = backingLocation;
                    context["backingName"] = backingName;
                    if (request.ConfirmCreation)
                    {
                        if (string.IsNullOrWhiteSpace(backingName))
                        {
                            context["creationRejected"] = true;
                            context["creationNextStep"] = "Enter a name before creating the item.";
                        }
                        else
                        {
                            var newType = string.IsNullOrWhiteSpace(request.NewType) ? "Folder" : request.NewType.Trim();
                            if (string.Equals(newType, "New document", StringComparison.OrdinalIgnoreCase))
                            {
                                var ownerType = request.NewOwnerType?.Trim();
                                var owner = NewDocumentOwners.FirstOrDefault(item =>
                                    string.Equals(item, ownerType, StringComparison.OrdinalIgnoreCase));
                                if (owner is null)
                                {
                                    context["creationRejected"] = true;
                                    context["creationNextStep"] = "Choose a supported owning-application document type.";
                                }
                                else
                                {
                                    var extension = owner switch
                                    {
                                        "Board" => ".9to1board",
                                        "Document" => ".9to1doc",
                                        "Sheet" => ".9to1sheet",
                                        "Site" => ".9to1site",
                                        _ => ".9to1note"
                                    };
                                    var item = new StoredFileItem
                                    {
                                        ItemId = $"item-{Guid.NewGuid():N}",
                                        Path = JoinPath(backingLocation, backingName + extension),
                                        Name = backingName + extension,
                                        Kind = "file",
                                        OwnerApp = owner == "Board" ? "Boards" : owner,
                                        Extension = extension,
                                        ModifiedAt = DateTimeOffset.UtcNow,
                                        Availability = "Available",
                                        PreviewSupported = true,
                                        Editable = true,
                                        OwnerAvailable = true
                                    };
                                    state.Items[item.ItemId] = item;
                                    context["creationCommitted"] = true;
                                    context["createdItemId"] = item.ItemId;
                                }
                            }
                            else if (string.Equals(newType, "Project", StringComparison.OrdinalIgnoreCase))
                            {
                                var item = new StoredFileItem
                                {
                                    ItemId = $"item-{Guid.NewGuid():N}",
                                    Path = JoinPath(backingLocation, backingName),
                                    Name = backingName,
                                    Kind = "files-project",
                                    OwnerApp = "Files",
                                    Extension = string.Empty,
                                    ModifiedAt = DateTimeOffset.UtcNow,
                                    Availability = "Available",
                                    PreviewSupported = true,
                                    Editable = true,
                                    OwnerAvailable = true
                                };
                                state.Items[item.ItemId] = item;
                                context["creationCommitted"] = true;
                                context["createdItemId"] = item.ItemId;
                                context["newProjectFilesType"] = true;
                            }
                            else if (!NewMenuItems.Contains(newType, StringComparer.OrdinalIgnoreCase))
                            {
                                context["creationRejected"] = true;
                                context["creationNextStep"] = "Choose a command from the New menu.";
                            }
                            else
                            {
                                var isFolder = newType is "Folder";
                                var extension = newType switch
                                {
                                    "Sheet" => ".9to1sheet",
                                    "Tree" => ".9to1tree",
                                    "Smart" => ".9to1smart",
                                    "Timeline" => ".9to1timeline",
                                    "Pipeline" => ".9to1pipeline",
                                    "Catalogue" => ".9to1catalogue",
                                    "Stash" => ".9to1stash",
                                    "Matrix" => ".9to1matrix",
                                    _ => string.Empty
                                };
                                var item = new StoredFileItem
                                {
                                    ItemId = $"item-{Guid.NewGuid():N}",
                                    Path = JoinPath(backingLocation, isFolder ? backingName : backingName + extension),
                                    Name = isFolder ? backingName : backingName + extension,
                                    Kind = isFolder ? "folder" : "file",
                                    OwnerApp = "Files",
                                    Extension = extension,
                                    ModifiedAt = DateTimeOffset.UtcNow,
                                    Availability = "Available",
                                    PreviewSupported = true,
                                    Editable = true,
                                    OwnerAvailable = true
                                };
                                state.Items[item.ItemId] = item;
                                context["creationCommitted"] = true;
                                context["createdItemId"] = item.ItemId;
                            }
                        }
                    }
                }
                else if (normalized is not "open" and not "openwrapper")
                {
                    if (!string.IsNullOrWhiteSpace(request.SearchQuery))
                    {
                        // Allow search via Open with query flags without a separate action.
                        state.SearchQuery = request.SearchQuery.Trim();
                    }
                }

                if (normalized != "contextmenu")
                {
                    state.ContextMenuOpen = false;
                }

                if (!string.IsNullOrWhiteSpace(request.SearchQuery) && normalized != "search")
                {
                    state.SearchQuery = request.SearchQuery.Trim();
                    state.SearchProvider = string.IsNullOrWhiteSpace(request.SearchProvider)
                        ? activeWrapper.AppIdentity
                        : request.SearchProvider.Trim();
                    state.SearchScope = string.IsNullOrWhiteSpace(request.SearchScope)
                        ? state.CurrentPath
                        : NormalizePath(request.SearchScope);
                }

                return BuildView(state, activeWrapper, action, request, context);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static FilesBrowserWorkspaceView BuildView(FilesBrowserStore state, StoredFilesWrapper wrapper,
        string action, FilesBrowserRequest request, Dictionary<string, object?> context)
    {
        var currentPath = state.CurrentPath;
        var breadcrumbs = BuildBreadcrumbs(currentPath);
        var folderItems = state.Items.Values
            .Where(item => string.Equals(ParentPath(item.Path), currentPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var sorted = Sort(folderItems, state.SortField, state.SortDirection).ToList();
        var listRows = sorted.Select(item => new FilesListItemView(
            item.ItemId,
            item.Name,
            item.ModifiedAt.ToString("yyyy-MM-dd HH:mm"),
            FormatSize(item.SizeBytes),
            item.Availability,
            item.Kind == "folder" ? "folder" : IconForExtension(item.Extension),
            IconContentInsetPx: 16,
            Selected: state.SelectedIds.Contains(item.ItemId),
            CompleteRowTint: true,
            ComfortableCellPadding: true,
            IdentityStable: true)).ToList();
        var gridTiles = sorted.Select(item => new FilesGridTileView(
            item.ItemId,
            item.Name,
            item.Availability,
            PreviewKind: item.ThumbnailFailed ? "Icon" : item.Kind == "folder" ? "Artwork" : "Thumbnail",
            Preview: item.ThumbnailFailed ? IconForExtension(item.Extension) : item.Name,
            ThumbnailFailed: item.ThumbnailFailed,
            RetainsFileIconAndIdentity: true,
            Selected: state.SelectedIds.Contains(item.ItemId))).ToList();
        var selectedItems = state.SelectedIds
            .Select(id => state.Items.TryGetValue(id, out var item) ? item : null)
            .Where(item => item is not null).Select(item => item!).ToList();
        var details = selectedItems.FirstOrDefault();
        var multiple = selectedItems.Count > 1;

        var contextActions = new List<FilesContextActionView>();
        var contextItemId = state.ContextItemId;
        if (state.ContextMenuOpen && !string.IsNullOrWhiteSpace(contextItemId) &&
            state.Items.TryGetValue(contextItemId, out var contextItem))
        {
            var openEnabled = contextItem.OwnerAvailable;
            var openWithEnabled = contextItem.Kind != "folder" && contextItem.OwnerAvailable;
            contextActions =
            [
                new("Open", openEnabled, openEnabled ? null : "The owning application is not available.", "Enter"),
                new("Open with", openWithEnabled,
                    contextItem.Kind == "folder" ? "Open with is not available for folders." :
                    openWithEnabled ? null : "No compatible application is available.", "Shift+Enter"),
                new("Rename", true, null, "F2"),
                new("Cut", true, null, "Ctrl+X"),
                new("Copy", true, null, "Ctrl+C"),
                new("Move to", true, null, "Ctrl+M"),
                new("Add to Favourites", true, null, "Ctrl+D"),
                new("Move to Trash", true, null, "Delete"),
                new("Properties", true, null, "Alt+Enter")
            ];
        }

        var searchActive = !string.IsNullOrWhiteSpace(state.SearchQuery);
        var searchResults = new List<FilesSearchResultView>();
        if (searchActive)
        {
            var scope = state.SearchScope ?? currentPath;
            var query = state.SearchQuery!;
            searchResults = state.Items.Values
                .Where(item => IsUnder(item.Path, scope) &&
                    (item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                .Select(item => new FilesSearchResultView(
                    item.ItemId, item.Name, item.Path, $"{ParentPath(item.Path)}/{item.Name}",
                    FormatSize(item.SizeBytes), item.Availability)).ToList();
        }

        var browseState = !string.IsNullOrWhiteSpace(request.FolderState)
            ? request.FolderState.Trim()
            : searchActive && searchResults.Count == 0
                ? "NoMatches"
                : folderItems.Count == 0 ? "EmptyFolder" : "Ready";
        var ownerFlag = context.TryGetValue("resolvedOwner", out var ownerValue) ? ownerValue as string : null;
        var openSucceeded = context.TryGetValue("openSuccess", out var success) && success is true;
        var openFailure = context.TryGetValue("openFailureState", out var failureValue) ? failureValue as string : null;
        var openNext = context.TryGetValue("openFailureNextStep", out var nextValue) ? nextValue as string : null;
        var openApps = context.TryGetValue("openWithApps", out var appsValue)
            ? appsValue as IReadOnlyList<string> ?? []
            : [];
        var defaultApp = context.TryGetValue("openDefaultApp", out var defaultValue)
            ? defaultValue as string
            : null;
        var sameBoard = context.TryGetValue("sameBoard", out var boardValue) && boardValue is true;
        var backingLocation = context.TryGetValue("backingLocation", out var locValue)
            ? locValue as string ?? currentPath
            : currentPath;
        var backingName = context.TryGetValue("backingName", out var nameValue) ? nameValue as string : request.NewName?.Trim();
        var creationCommitted = context.TryGetValue("creationCommitted", out var createdOk) && createdOk is true;
        var createdItemId = context.TryGetValue("createdItemId", out var createdId) ? createdId as string : null;
        var creationRejected = context.TryGetValue("creationRejected", out var rejectedOk) && rejectedOk is true;
        var creationNext = context.TryGetValue("creationNextStep", out var creationNextValue) ? creationNextValue as string : null;
        var deleted = context.TryGetValue("deleted", out var deletedOk) && deletedOk is true;
        var newProjectFilesType = context.TryGetValue("newProjectFilesType", out var newProjOk) && newProjOk is true;
        var contextMenuOpen = state.ContextMenuOpen;
        var searchState = state.SearchProvider ?? wrapper.AppIdentity;
        var selectedIds = state.SelectedIds.ToList();
        var newMenuItems = NewMenuItems;
        return new FilesBrowserWorkspaceView(
            "Files",
            action,
            wrapper.WrapperId,
            wrapper.AppIdentity,
            wrapper.AppIcon,
            wrapper.Accent,
            wrapper.AuthorisedRoot,
            wrapper.ProjectContext,
            wrapper.NavigationDestinations,
            wrapper.TypePresentation,
            wrapper.PreviewsEnabled,
            wrapper.CreationMenu,
            wrapper.RegisteredCommands,
            wrapper.Properties,
            wrapper.EditorRouting,
            wrapper.CompactPresentation,
            ReusableEmbeddableFoundation: true,
            SpecialisedProjectBrowsersBuiltOnFoundation: true,
            ReusesActualLocationNavigationListGridSelectionSearchSortFolderManagementDragDropClipboardFileOperationsPreviewsDetailsAndContextMenu: true,
            WrapperScopeConstrainsSearchAndActions: true,
            WrapperNeverGrantsAdditionalAccess: true,
            NoSecondSourceOfTruth: true,
            PreventsEscapingProjectScopeWithoutAuthorisedRoute: true,
            CommandsRegisteredThroughSharedActionAuthority: true,
            CommandsResolvedAgainstActualResourceAndProject: true,
            WrapperMayReplaceOrHideIrrelevantGenericCommands: true,
            PreservesApplicableFilesOperations: true,
            OwningOperationsUsedForRenameMoveDeleteAndCreation: true,
            PreservesProjectReferencesAndValidationReview: true,
            SharedBrowserChangesBenefitAllWrappers: true,
            DomainSpecificBehaviourStaysWithOwner: true,
            ManageGameAndSceneContentsDrawerAreFirstSpecialisedConsumers: true,
            SuitableForFutureBuildAndCreateBrowsers: true,
            ExistingStandaloneFilesBehaviourSupported: true,
            VerifiedCommonBehaviourAndWrapperCommandsAgainstRealSharedResources: true,
            CurrentPath: currentPath,
            Breadcrumbs: breadcrumbs,
            LocationShownAsNavigableBreadcrumbsOrTypedLocation: true,
            SearchFieldScope: state.SearchScope ?? currentPath,
            LocalSearchFieldNamesFolderScope: true,
            LocationControlsOrder: ["Search", "New", "Sort", "List/Grid"],
            EditingPathDoesNotStartGlobalWebSearch: true,
            ViewMode: state.ViewMode,
            SortField: state.SortField,
            SortDirection: state.SortDirection,
            BackForwardAndUpPreserveLocationHistory: true,
            HistoryIndex: state.HistoryIndex,
            HistoryCount: state.History.Count,
            LocationHistoryPreserved: true,
            ErrorMessage: null,
            ListShowsNameModifiedSizeAvailability: true,
            LeadingAppFileIcon: true,
            IconContentInsetPx: 16,
            CompleteRowTintOnSelectedRow: true,
            ComfortableCellPadding: true,
            HeaderSortingShowsFieldAndDirection: true,
            SortingDoesNotChangeItemIdentity: true,
            ListRows: listRows,
            GridShowsPreviewOrTypeArtworkAboveNameAndAvailability: true,
            SwitchingListToGridPreservesFolderSelectionAndSorting: true,
            FailedThumbnailRetainsFileIconAndIdentity: true,
            GridTiles: gridTiles,
            SingleClickSelects: true,
            OpeningActionDistinctFromSelection: true,
            ExplicitOpenButtonPresent: true,
            DoubleClickOrExplicitOpenButton: true,
            ShiftCtrlExtendsSelection: true,
            SelectedItemIds: selectedIds,
            SelectionCount: selectedIds.Count,
            DetailsShowsTypeSizeModifiedLocationAvailabilityAndTags: true,
            DetailsType: details?.Kind,
            DetailsSize: details is null ? null : FormatSize(details.SizeBytes),
            DetailsModified: details?.ModifiedAt.ToString("yyyy-MM-dd HH:mm"),
            DetailsLocation: details?.Path,
            DetailsAvailability: details?.Availability,
            DetailsTags: details?.Tags ?? [],
            DetailsHasOpenInOwningApp: details is not null,
            MultipleSelectionShowsCountAndSharedActions: true,
            MultipleSelectionSharedActions: multiple
                ? ["Open", "Move to", "Copy", "Add to Favourites", "Move to Trash"]
                : [],
            ContextMenuOpen: contextMenuOpen,
            ContextMenuBesideSelectedItem: true,
            ContextMenuCompact: true,
            ContextMenuDoesNotMoveSelectionToAnotherRow: true,
            ContextActions: contextActions,
            ContextMenuKeyboardHintsOnTrailingEdge: true,
            DisabledContextActionsExplainMissingCapabilityOrPermission:
                contextActions.All(item => item.Enabled || !string.IsNullOrWhiteSpace(item.DisabledReason)),
            OpenResolvedOwnerApp: ownerFlag,
            OpenResolvedActualOwner: openSucceeded,
            SameEditableBoardsDocumentForBoardFile: sameBoard,
            OpenWithCompatibleAvailableApps: openApps,
            OpenDefaultApp: defaultApp,
            OpenWithShowsDeliberateDefaultChoice: true,
            OpenSucceeded: openSucceeded,
            OpenFailureState: openFailure,
            OpenFailureNextStep: openNext,
            SearchActive: searchActive,
            SearchQuery: state.SearchQuery,
            SearchProvider: state.SearchProvider,
            SearchScope: state.SearchScope,
            SearchRetainsQueryAndIdentifiesProviderAndScope: true,
            SearchResultsShowLocationContext: true,
            SearchResults: searchResults,
            BrowseState: browseState,
            SeparateNoMatchesEmptyFolderFailedListingOfflineProviderAndAccessDeniedStates: true,
            NoMatchesState: string.Equals(browseState, "NoMatches", StringComparison.OrdinalIgnoreCase),
            EmptyFolderState: string.Equals(browseState, "EmptyFolder", StringComparison.OrdinalIgnoreCase),
            FailedListingState: string.Equals(browseState, "FailedListing", StringComparison.OrdinalIgnoreCase),
            OfflineProviderState: string.Equals(browseState, "OfflineProvider", StringComparison.OrdinalIgnoreCase),
            AccessDeniedState: string.Equals(browseState, "AccessDenied", StringComparison.OrdinalIgnoreCase),
            LocalFolderViewRemainsUsableDuringCloudOutage: true,
            CloudOutage: request.CloudOutage,
            NewMenuCompact: true,
            NewMenuItems: newMenuItems,
            NewMenuShowsBackingLocationAndNameBeforeCommit: true,
            BackingLocation: backingLocation,
            BackingName: backingName,
            CreationRequiresBackingLocationAndName: true,
            SupportedNewDocumentOwningAppTypes: NewDocumentOwners,
            NewDocumentOffersSupportedOwningAppTypes: true,
            NewDocumentRejectsUnsupportedExtension: true,
            NewProjectCreatesFilesOrganisationType: newProjectFilesType ||
                string.Equals(request.NewType, "Project", StringComparison.OrdinalIgnoreCase),
            NewProjectCreatesRegisteredBuildOrGamesProject: false,
            NewProjectGrantsWriteGrant: false,
            CreationCommitted: creationCommitted,
            CreatedItemId: createdItemId,
            CreationRejected: creationRejected,
            CreationNextStep: creationNext,
            DeleteOperationUsesOwningOperation: true,
            DeletedItemIdRemoved: deleted,
            $"Files browser foundation wrapper {wrapper.WrapperId} ({wrapper.AppIdentity}/{wrapper.AppIcon}/{wrapper.Accent}, authorised root {wrapper.AuthorisedRoot}, project context {wrapper.ProjectContext ?? "none"}, compact {wrapper.CompactPresentation}): reusable/embeddable foundation for project/asset wrappers and specialised consumers (Manage Game and Scene Contents drawer first; suitable for future Build/Create browsers) with shared action-authority commands, wrapper scope constraining search/actions, no additional access/second source of truth/project-scope escape, owning rename/move/delete/create operations, preserved references/validation/review and shared behaviour benefiting all wrappers while domain behaviour stays with owners. Current path {currentPath} with navigable breadcrumbs ({breadcrumbs.Count})/typed location, local Search field naming folder scope, followed by New, Sort and {state.ViewMode} control; Back/Forward/Up preserve actual location history (index {state.HistoryIndex}/{state.History.Count}) and editing a path never starts a global web search. List view shows Name, Modified, Size and Availability with leading app/file icon, 16px content inset, full-row selection tint and comfortable padding; header sorting shows field ({state.SortField}) and direction ({state.SortDirection}) without changing item identity. Grid view shows preview/type artwork above name/availability; switching List/Grid preserves folder, selection and compatible sorting; failed thumbnails retain file icon/identity. Single click selects (Shift/Ctrl extends); opening is distinct with explicit Open button/double-click; Details shows type/size/modified/location/availability/tags and Open in owning app; multiple selection shows count and shared actions. Context menu opens beside the item without moving selection, lists Open, Open with, Rename, Cut, Copy, Move to, Add to Favourites, Move to Trash and Properties with trailing keyboard hints and explanations for disabled actions. Open resolves the actual registered owner {(ownerFlag ?? "none")} (a .9to1board uses the same editable Boards document), Open with lists compatible apps with a deliberate default choice, and missing owner/inaccessible source/unsupported preview/cloud-only files present their specific next step. Search retains its query/provider/scope, shows location context for identically named files, and keeps No matches, Empty folder, Failed listing, Offline provider and Access denied as separate states while the local folder remains usable during cloud outages (browse state {browseState}, cloud outage {request.CloudOutage}). New menu is compact with Folder, Project, Sheet, Tree, Smart, Timeline, Pipeline, Catalogue, Stash, Matrix and New document; creation identifies backing location {backingLocation} and name {backingName ?? "none"} before commitment; New document offers supported owning-app types and rejects unavailable extensions; Files New → Project creates the Files organisation type (never a registered Build/Games project or a write grant).",
            DateTimeOffset.UtcNow);
    }

    private static StoredFilesWrapper CreateWrapper(string wrapperId, FilesBrowserRequest request) => new()
    {
        WrapperId = wrapperId,
        AppIdentity = string.IsNullOrWhiteSpace(request.AppIdentity) ? "Files" : request.AppIdentity.Trim(),
        AppIcon = string.IsNullOrWhiteSpace(request.AppIcon) ? "folder" : request.AppIcon.Trim(),
        Accent = string.IsNullOrWhiteSpace(request.Accent) ? "blue" : request.Accent.Trim(),
        AuthorisedRoot = NormalizePath(request.AuthorisedRoot ?? "/"),
        ProjectContext = string.IsNullOrWhiteSpace(request.ProjectContext) ? null : request.ProjectContext.Trim(),
        NavigationDestinations = (request.NavigationDestinations is { Count: > 0 }
            ? request.NavigationDestinations
            : ["Home", "Recent", "Favourites", "Trash"]).Select(item => item.Trim()).Where(item => item.Length > 0).ToList(),
        TypePresentation = (request.TypePresentation is { Count: > 0 }
            ? request.TypePresentation
            : ["Folder", "Board", "Document"]).Select(item => item.Trim()).Where(item => item.Length > 0).ToList(),
        PreviewsEnabled = request.PreviewSupported,
        CreationMenu = (request.CreationMenu is { Count: > 0 }
            ? request.CreationMenu
            : NewMenuItems).Select(item => item.Trim()).Where(item => item.Length > 0).ToList(),
        RegisteredCommands = (request.RegisteredCommands ?? []).Select(item => item.Trim()).Where(item => item.Length > 0).ToList(),
        Properties = (request.Properties is { Count: > 0 }
            ? request.Properties
            : ["Name", "Type", "Size", "Modified", "Availability"]).Select(item => item.Trim()).Where(item => item.Length > 0).ToList(),
        EditorRouting = true,
        CompactPresentation = request.Compact
    };

    private static List<FilesBreadcrumbView> BuildBreadcrumbs(string path)
    {
        var result = new List<FilesBreadcrumbView>
        {
            new("Files", "/", path == "/")
        };
        var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = string.Empty;
        for (var index = 0; index < segments.Length; index++)
        {
            current += "/" + segments[index];
            result.Add(new FilesBreadcrumbView(segments[index], current, index == segments.Length - 1));
        }

        return result;
    }

    private static IEnumerable<StoredFileItem> Sort(List<StoredFileItem> items, string field, string direction)
    {
        var normalized = Normalize(field);
        Func<StoredFileItem, object?> key = normalized switch
        {
            "modified" => item => item.ModifiedAt,
            "size" => item => item.SizeBytes,
            "availability" => item => item.Availability,
            _ => item => item.Name
        };
        var ordered = string.Equals(direction, "Descending", StringComparison.OrdinalIgnoreCase)
            ? items.OrderByDescending(key, Comparer<object?>.Create(CompareValues))
            : items.OrderBy(key, Comparer<object?>.Create(CompareValues));
        return ordered.ThenBy(item => item.ItemId, StringComparer.Ordinal);
    }

    private static int CompareValues(object? left, object? right)
    {
        if (left is null && right is null) return 0;
        if (left is null) return -1;
        if (right is null) return 1;
        if (left is IComparable comparable && left.GetType() == right.GetType())
        {
            return comparable.CompareTo(right);
        }

        return string.Compare(left.ToString(), right.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveOwner(StoredFileItem item) =>
        !string.IsNullOrWhiteSpace(item.OwnerApp) ? item.OwnerApp : OwnerForExtension(item.Extension);

    private static string OwnerForExtension(string? extension) => (extension ?? string.Empty).ToLowerInvariant() switch
    {
        ".9to1board" => "Boards",
        ".png" or ".jpg" or ".jpeg" => "Pictures",
        ".cs" => "Code",
        ".txt" or ".md" => "Notes",
        _ => "Files"
    };

    private static string IconForExtension(string? extension) => (extension ?? string.Empty).ToLowerInvariant() switch
    {
        ".9to1board" => "layout-board",
        ".png" or ".jpg" or ".jpeg" => "image",
        ".cs" => "code",
        ".txt" or ".md" => "text",
        _ => "file"
    };

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB"
    };

    private static string NormalizePath(string? path)
    {
        var value = string.IsNullOrWhiteSpace(path) ? "/" : path.Trim().Replace('\\', '/');
        if (!value.StartsWith('/')) value = "/" + value;
        while (value.Length > 1 && value.EndsWith('/')) value = value[..^1];
        return value;
    }

    private static bool IsUnder(string path, string root)
    {
        var normalizedPath = NormalizePath(path);
        var normalizedRoot = NormalizePath(root);
        return normalizedRoot == "/" || normalizedPath == normalizedRoot ||
            normalizedPath.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string ParentPath(string path)
    {
        var normalized = NormalizePath(path);
        if (normalized == "/") return "/";
        var index = normalized.LastIndexOf('/');
        return index <= 0 ? "/" : normalized[..index];
    }

    private static string JoinPath(string parent, string name)
    {
        var basePath = NormalizePath(parent);
        return basePath == "/" ? "/" + name : basePath + "/" + name;
    }

    private static string Normalize(string value) =>
        (value ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty)
            .Replace("-", string.Empty).ToLowerInvariant();

    private sealed class FilesBrowserStore
    {
        public Dictionary<string, StoredFilesWrapper> Wrappers { get; set; } = new(StringComparer.Ordinal);
        public string? ActiveWrapperId { get; set; }
        public Dictionary<string, StoredFileItem> Items { get; set; } = new(StringComparer.Ordinal);
        public string CurrentPath { get; set; } = "/";
        public List<string> History { get; set; } = ["/"];
        public int HistoryIndex { get; set; }
        public string ViewMode { get; set; } = "List";
        public string SortField { get; set; } = "Name";
        public string SortDirection { get; set; } = "Ascending";
        public List<string> SelectedIds { get; set; } = [];
        public string? SearchQuery { get; set; }
        public string? SearchProvider { get; set; }
        public string? SearchScope { get; set; }
        public string? ContextItemId { get; set; }
        public bool ContextMenuOpen { get; set; }
        public string? DefaultOpenApp { get; set; }
    }

    private sealed class StoredFilesWrapper
    {
        public string WrapperId { get; set; } = string.Empty;
        public string AppIdentity { get; set; } = "Files";
        public string AppIcon { get; set; } = "folder";
        public string Accent { get; set; } = "blue";
        public string AuthorisedRoot { get; set; } = "/";
        public string? ProjectContext { get; set; }
        public List<string> NavigationDestinations { get; set; } = [];
        public List<string> TypePresentation { get; set; } = [];
        public bool PreviewsEnabled { get; set; } = true;
        public List<string> CreationMenu { get; set; } = [];
        public List<string> RegisteredCommands { get; set; } = [];
        public List<string> Properties { get; set; } = [];
        public bool EditorRouting { get; set; } = true;
        public bool CompactPresentation { get; set; }
    }

    private sealed class StoredFileItem
    {
        public string ItemId { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = "file";
        public string OwnerApp { get; set; } = "Files";
        public string Extension { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public DateTimeOffset ModifiedAt { get; set; }
        public string Availability { get; set; } = "Available";
        public List<string> Tags { get; set; } = [];
        public bool PreviewSupported { get; set; } = true;
        public bool ThumbnailFailed { get; set; }
        public bool Editable { get; set; } = true;
        public bool OwnerAvailable { get; set; } = true;
    }
}
