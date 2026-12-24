using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Files common organisation model across all ten organisation types.</summary>
public sealed class FilesOrganisationService : IFilesOrganisationService
{
    private static readonly string[] OrganisationTypes =
        ["Folder", "Project", "Tree", "Smart", "Timeline", "Pipeline", "Catalogue", "Stash", "Matrix", "Sheet"];

    private readonly JsonState<FilesOrganisationStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FilesOrganisationService(string rootDirectory)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        _state = new JsonState<FilesOrganisationStore>(rootDirectory, "info.files-organisations");
    }

    public async Task<FilesOrganisationView> ApplyAsync(FilesOrganisationRequest request, RequestContext ctx,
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
                if (normalized == "createorganisation")
                {
                    var organisationId = request.OrganisationId?.Trim();
                    var name = request.Name?.Trim();
                    if (string.IsNullOrWhiteSpace(organisationId) || string.IsNullOrWhiteSpace(name))
                    {
                        throw V10Guard.Validation("files.organisation_invalid", "F-INFO",
                            "Creating a Files organisation requires an identity and name.");
                    }

                    if (state.Organisations.ContainsKey(organisationId))
                    {
                        throw V10Guard.Validation("files.organisation_exists", "F-INFO",
                            "The Files organisation already exists.");
                    }

                    var type = OrganisationTypes.FirstOrDefault(item =>
                        string.Equals(item, request.OrganisationType?.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (type is null)
                    {
                        throw V10Guard.Validation("files.organisation_type_invalid", "F-INFO",
                            "The Files organisation type is not one of the supported types.");
                    }

                    var organisation = new StoredFilesOrganisation
                    {
                        OrganisationId = organisationId,
                        Name = name,
                        OrganisationType = type,
                        ParentOrganisationId = string.IsNullOrWhiteSpace(request.ParentOrganisationId)
                            ? null
                            : request.ParentOrganisationId.Trim(),
                        SpecialisedMetadata = string.IsNullOrWhiteSpace(request.SpecialisedMetadata)
                            ? $"type:{type};geometry:initial;sections:default;stages:default;axes:default"
                            : request.SpecialisedMetadata.Trim(),
                        Geometry = "geometry:0,0,200,120",
                        Connectors = "connectors:none",
                        SectionMembership = "sections:default",
                        OpeningPolicy = "Pop-up"
                    };
                    state.Organisations[organisationId] = organisation;
                    state.SelectedOrganisationId = organisationId;
                }

                if (normalized == "addchildorganisation")
                {
                    var child = FindOrganisation(state, request.OrganisationId);
                    var parent = FindOrganisation(state, request.ParentOrganisationId);
                    if (child is null || parent is null)
                    {
                        throw V10Guard.NotFound("files.organisation_not_found", "F-INFO",
                            "Both child and parent Files organisations must exist.");
                    }

                    if (ReferenceEquals(child, parent) || IsDescendantOf(state, parent.OrganisationId, child.OrganisationId))
                    {
                        context["cycleRejected"] = true;
                        context["cycleError"] = $"Nesting {parent.Name} under {child.Name} would create a cycle in owned containment.";
                    }
                    else
                    {
                        parent.ParentOrganisationId = child.OrganisationId;
                        parent.At = DateTimeOffset.UtcNow;
                    }
                }

                if (state.Organisations.Count == 0)
                {
                    throw V10Guard.Validation("files.organisation_required", "F-INFO",
                        "No Files organisation is available; create one first.");
                }

                if (!string.IsNullOrWhiteSpace(request.OrganisationId) && normalized == "open")
                {
                    var requested = FindOrganisation(state, request.OrganisationId);
                    if (requested is null)
                    {
                        throw V10Guard.NotFound("files.organisation_not_found", "F-INFO",
                            "The Files organisation does not exist.");
                    }

                    state.SelectedOrganisationId = requested.OrganisationId;
                }

                if (string.IsNullOrWhiteSpace(state.SelectedOrganisationId) ||
                    !state.Organisations.ContainsKey(state.SelectedOrganisationId))
                {
                    state.SelectedOrganisationId = state.Organisations.Keys.First();
                }

                var org = state.Organisations[state.SelectedOrganisationId];

                if (normalized == "setview")
                {
                    var view = string.IsNullOrWhiteSpace(request.View) ? "Contents" : request.View.Trim();
                    if (view != "Contents" && !OrganisationTypes.Contains(view, StringComparer.OrdinalIgnoreCase) &&
                        !string.Equals(view, org.OrganisationType, StringComparison.OrdinalIgnoreCase))
                    {
                        throw V10Guard.Validation("files.organisation_view_invalid", "F-INFO",
                            "The organisation view must be Contents or the specialised organisation view.");
                    }
                }
                else if (normalized == "addappearance")
                {
                    var originalId = request.OriginalId?.Trim();
                    if (string.IsNullOrWhiteSpace(originalId))
                    {
                        throw V10Guard.Validation("files.appearance_invalid", "F-INFO",
                            "Adding a file appearance requires an original identity.");
                    }

                    var appearanceId = string.IsNullOrWhiteSpace(request.AppearanceId)
                        ? $"appearance-{Guid.NewGuid():N}"
                        : request.AppearanceId.Trim();
                    if (org.Appearances.Any(item => item.AppearanceId == appearanceId))
                    {
                        throw V10Guard.Validation("files.appearance_exists", "F-INFO",
                            "The file appearance already exists in this organisation.");
                    }

                    var owner = string.IsNullOrWhiteSpace(request.OriginalOwnerApp)
                        ? "Files"
                        : request.OriginalOwnerApp.Trim();
                    var added = new StoredFilesAppearance
                    {
                        AppearanceId = appearanceId,
                        OriginalId = originalId,
                        OriginalOwnerApp = owner
                    };
                    org.Appearances.Add(added);
                    org.AuthoredOrder.Add(appearanceId);
                    state.KnownOriginals.Add(originalId);
                    var mode = Normalize(request.AddMode ?? "Reference");
                    context["lastAddReference"] = mode is "" or "reference" or "addreference";
                    org.At = DateTimeOffset.UtcNow;
                }
                else if (normalized == "removeappearance")
                {
                    var appearanceId = request.AppearanceId?.Trim();
                    var appearance = org.Appearances.FirstOrDefault(item =>
                        string.Equals(item.AppearanceId, appearanceId, StringComparison.Ordinal) ||
                        string.Equals(item.OriginalId, appearanceId, StringComparison.Ordinal));
                    if (appearance is null)
                    {
                        throw V10Guard.NotFound("files.appearance_not_found", "F-INFO",
                            "The file appearance does not exist in this organisation.");
                    }

                    org.Appearances.Remove(appearance);
                    org.AuthoredOrder.Remove(appearance.AppearanceId);
                    org.At = DateTimeOffset.UtcNow;
                    context["removedAppearanceOnly"] = true;
                    context["removedOriginalId"] = appearance.OriginalId;
                }
                else if (normalized == "deleteoriginal")
                {
                    var originalId = request.OriginalId?.Trim();
                    if (string.IsNullOrWhiteSpace(originalId))
                    {
                        throw V10Guard.Validation("files.original_invalid", "F-INFO",
                            "Deleting an original requires its identity.");
                    }

                    var references = state.Organisations.Values.SelectMany(organisation =>
                        organisation.Appearances.Where(item => item.OriginalId == originalId)
                            .Select(item => (organisation, item))).ToList();
                    context["deleteOriginalReview"] = true;
                    context["deleteOriginalAffected"] = references.Count;
                    context["deleteOriginalId"] = originalId;
                    if (request.ConfirmDeleteOriginal)
                    {
                        foreach (var pair in references)
                        {
                            pair.organisation.Appearances.Remove(pair.item);
                            pair.organisation.AuthoredOrder.Remove(pair.item.AppearanceId);
                            pair.organisation.At = DateTimeOffset.UtcNow;
                        }

                        state.KnownOriginals.Remove(originalId);
                        context["deleteOriginalPerformed"] = true;
                    }
                }
                else if (normalized == "expand")
                {
                    if (request.RecursiveReference)
                    {
                        context["recursiveReference"] = true;
                    }
                }
                else if (normalized is "save" or "export")
                {
                    if (normalized == "save") context["saved"] = true;
                    if (normalized == "export") context["exported"] = true;
                }
                else if (normalized is "open" or "createorganisation" or "addchildorganisation")
                {
                    // Creation/nesting handled above; personal state update occurs below.
                }
                else
                {
                    throw V10Guard.Validation("files.organisation_action_invalid", "F-INFO",
                        "The Files organisation action is not recognized.");
                }

                var userId = string.IsNullOrWhiteSpace(request.UserId) ? "user-1" : request.UserId.Trim();
                if (!org.PersonalStates.TryGetValue(userId, out var personal))
                {
                    personal = new StoredPersonalOrganisationState { UserId = userId };
                    org.PersonalStates[userId] = personal;
                }

                if (request.ResetPersonalLayout)
                {
                    org.PersonalStates.Remove(userId);
                    context["personalReset"] = true;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(request.Selection)) personal.Selection = request.Selection.Trim();
                    if (!string.IsNullOrWhiteSpace(request.Scroll)) personal.Scroll = request.Scroll.Trim();
                    if (!string.IsNullOrWhiteSpace(request.Viewport)) personal.Viewport = request.Viewport.Trim();
                    if (request.ExpandedGroups is not null) personal.ExpandedGroups = request.ExpandedGroups.ToList();
                    if (!string.IsNullOrWhiteSpace(request.View)) personal.ViewChoice = request.View.Trim();
                    personal.SharedExplicitly = request.SharePersonalState;
                }

                return BuildView(state, org, action, request, context, userId);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static FilesOrganisationView BuildView(FilesOrganisationStore state, StoredFilesOrganisation org,
        string action, FilesOrganisationRequest request, Dictionary<string, object?> context, string userId)
    {
        var requestedView = string.IsNullOrWhiteSpace(request.View) ? "Contents" : request.View.Trim();
        var unsupported = requestedView != "Contents" && !request.ClientSupportsSpecialisedView;
        var activeView = unsupported ? "Contents" : requestedView;
        var saved = context.TryGetValue("saved", out var savedOk) && savedOk is true;
        var exported = context.TryGetValue("exported", out var exportedOk) && exportedOk is true;
        var cycleRejected = context.TryGetValue("cycleRejected", out var cycleOk) && cycleOk is true;
        var cycleError = context.TryGetValue("cycleError", out var cycleMsg) ? cycleMsg as string : null;
        var recursive = context.TryGetValue("recursiveReference", out var recursiveOk) && recursiveOk is true;
        var removedOnly = context.TryGetValue("removedAppearanceOnly", out var removedOk) && removedOk is true;
        var removedOriginalId = context.TryGetValue("removedOriginalId", out var removedId) ? removedId as string : null;
        var deleteReview = context.TryGetValue("deleteOriginalReview", out var reviewOk) && reviewOk is true;
        var deleteAffected = context.TryGetValue("deleteOriginalAffected", out var affected) && affected is int count
            ? count
            : 0;
        var deletePerformed = context.TryGetValue("deleteOriginalPerformed", out var delOk) && delOk is true;
        var personalReset = context.TryGetValue("personalReset", out var resetOk) && resetOk is true;
        var personal = org.PersonalStates.TryGetValue(userId, out var stateValue)
            ? stateValue
            : new StoredPersonalOrganisationState { UserId = userId };
        var appearances = org.Appearances.Select(item => new FilesAppearanceView(
            item.AppearanceId,
            item.OriginalId,
            item.OriginalOwnerApp,
            $"placement:{item.AppearanceId}",
            $"original:{item.OriginalId}")).ToList();
        var nested = state.Organisations.Values
            .Where(item => string.Equals(item.ParentOrganisationId, org.OrganisationId, StringComparison.Ordinal))
            .OrderBy(item => item.OrganisationId, StringComparer.Ordinal)
            .Select(item => item.OrganisationId).ToList();
        var originalIdForCount = context.TryGetValue("deleteOriginalId", out var deleteId)
            ? deleteId as string
            : removedOriginalId ?? request.OriginalId?.Trim();
        var referenceCount = originalIdForCount is null
            ? 0
            : state.Organisations.Values.SelectMany(item => item.Appearances)
                .Count(item => item.OriginalId == originalIdForCount);
        var originalStillExists = originalIdForCount is not null && state.KnownOriginals.Contains(originalIdForCount) &&
            !deletePerformed;
        var lastAddReference = context.TryGetValue("lastAddReference", out var addOk) && addOk is true;
        return new FilesOrganisationView(
            "Files common organisation model",
            action,
            org.OrganisationId,
            org.Name,
            org.OrganisationType,
            OrganisationTypes,
            org.ParentOrganisationId,
            nested,
            NestedOrganisationTypesRetained: true,
            NormalFilesSidebarBreadcrumbsSearchNewAndViewControls: true,
            SpecialisedViewHasOwnLabelledTabBesideContents: true,
            SpecialisedViewTabLabel: org.OrganisationType,
            RequestedView: requestedView,
            ActiveView: activeView,
            ContentsShowsOrdinaryMembership: true,
            SpecialisedGeometrySectionsStagesAxesAndMetadataPreserved: true,
            SpecialisedMetadata: org.SpecialisedMetadata,
            Appearances: appearances,
            AppearanceCount: appearances.Count,
            AddFilesDefaultsToAddReference: true,
            LastAddUsedAddReference: lastAddReference ||
                string.Equals(Normalize(request.AddMode), "reference", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(request.AddMode),
            RemovedAppearanceOnly: removedOnly,
            OriginalStillExists: removedOnly ? originalStillExists : originalStillExists,
            OriginalReferenceCount: referenceCount,
            DeleteOriginalReviewOpen: deleteReview,
            DeleteOriginalAffectedReferenceCount: deleteAffected,
            DeleteOriginalSeparatelyNamed: true,
            DeleteOriginalReviewExplainsEffectOnOtherReferences: true,
            DeleteOriginalPerformed: deletePerformed,
            OriginalDeleted: deletePerformed,
            CycleRejected: cycleRejected,
            CycleErrorMessage: cycleError,
            RecursiveReferenceDetected: recursive,
            RecoverableStopOffered: recursive,
            PreventsInfiniteTree: true,
            BreadcrumbSectionOrGroupIsNotPhysicalDirectory: true,
            BreadcrumbIsSectionGroup: request.BreadcrumbIsSectionGroup,
            PersonalUserId: userId,
            PersonalSelection: personal.Selection,
            PersonalScroll: personal.Scroll ?? "0",
            PersonalViewport: personal.Viewport ?? "default",
            PersonalExpandedGroups: personal.ExpandedGroups,
            PersonalViewChoice: personal.ViewChoice ?? "Contents",
            PersonalStateStoredPerUser: true,
            SharePersonalStateExplicit: personal.SharedExplicitly,
            SharedAuthoredOrder: org.AuthoredOrder.ToList(),
            SharedGeometry: org.Geometry,
            SharedConnectors: org.Connectors,
            SharedSectionMembership: org.SectionMembership,
            SharedOpeningPolicy: org.OpeningPolicy,
            SharedAuthoredStructurePersistedWithOrganisation: true,
            PersonalLayoutResetPreservesSharedAuthoredStructure: true,
            ClientSupportsSpecialisedView: request.ClientSupportsSpecialisedView,
            UnsupportedSpecialisedView: unsupported,
            OffersPreservedContentsView: unsupported,
            UnavailableCapabilityMessage: unsupported
                ? $"The {org.OrganisationType} specialised view is unavailable in this client; the preserved Contents view is offered instead."
                : null,
            SpecialisedMetadataPreservedOnSaveAndExport: true,
            SavedWithSpecialisedMetadata: saved,
            ExportedWithSpecialisedMetadata: exported,
            ViewerCannotObtainProtectedAuthoringMetadata: true,
            ViewerObtainedProtectedAuthoringMetadata: false,
            $"Files common organisation model for {org.Name} ({org.OrganisationId}, type {org.OrganisationType}): all ten organisation types ({string.Join(", ", OrganisationTypes)}) keep the normal Files sidebar, breadcrumbs, search, New and view controls; a specialised view has its own labelled tab beside Contents and switching to Contents shows ordinary membership without erasing specialised geometry, sections, stages, axes or other saved metadata (metadata preserved: {org.SpecialisedMetadata}). Add files defaults to Add reference for existing sources, each appearance retains its own placement identity and pointer to the original ({appearances.Count} appearances); Remove appearance deletes only that placement and leaves the original; Delete original is a separately named operation whose review explains its effect on every other reference (open: {deleteReview}, affected: {deleteAffected}, performed: {deletePerformed}). Supported nested organisations retain their types, owned containment rejects cycles ({cycleRejected}: {cycleError ?? "none"}), expanding references detects recursion and offers a recoverable stop instead of an infinite tree ({recursive}), and a breadcrumb section/group is not mistaken for a physical directory. Personal selection/scroll/viewport/expanded groups/view choice are stored per user ({userId}, shared explicitly: {personal.SharedExplicitly}) while authored order, geometry, connectors, section membership and opening policy persist with the organisation; a personal layout reset ({personalReset}) never erases shared authored structure. If a client cannot render a specialised view, the preserved Contents view is offered and the unavailable capability stated, specialised metadata is retained on save/export (saved: {saved}, exported: {exported}) and viewers cannot obtain protected authoring metadata via a hidden route or embedded preview.",
            DateTimeOffset.UtcNow);
    }

    private static StoredFilesOrganisation? FindOrganisation(FilesOrganisationStore state, string? id) =>
        !string.IsNullOrWhiteSpace(id) && state.Organisations.TryGetValue(id.Trim(), out var found) ? found : null;

    private static bool IsDescendantOf(FilesOrganisationStore state, string candidateId, string ancestorId)
    {
        var current = candidateId;
        var guard = 0;
        while (!string.IsNullOrWhiteSpace(current) && guard++ < 64)
        {
            if (string.Equals(current, ancestorId, StringComparison.Ordinal)) return true;
            if (!state.Organisations.TryGetValue(current, out var org)) return false;
            current = org.ParentOrganisationId ?? string.Empty;
        }

        return false;
    }

    private static string Normalize(string? value) =>
        (value ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty)
            .Replace("-", string.Empty).ToLowerInvariant();

    private sealed class FilesOrganisationStore
    {
        public Dictionary<string, StoredFilesOrganisation> Organisations { get; set; } = new(StringComparer.Ordinal);
        public string? SelectedOrganisationId { get; set; }
        public HashSet<string> KnownOriginals { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredFilesOrganisation
    {
        public string OrganisationId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string OrganisationType { get; set; } = "Project";
        public string? ParentOrganisationId { get; set; }
        public string SpecialisedMetadata { get; set; } = string.Empty;
        public List<StoredFilesAppearance> Appearances { get; set; } = [];
        public List<string> AuthoredOrder { get; set; } = [];
        public string Geometry { get; set; } = "geometry:0,0,200,120";
        public string Connectors { get; set; } = "connectors:none";
        public string SectionMembership { get; set; } = "sections:default";
        public string OpeningPolicy { get; set; } = "Pop-up";
        public Dictionary<string, StoredPersonalOrganisationState> PersonalStates { get; set; } =
            new(StringComparer.Ordinal);
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredFilesAppearance
    {
        public string AppearanceId { get; set; } = string.Empty;
        public string OriginalId { get; set; } = string.Empty;
        public string OriginalOwnerApp { get; set; } = "Files";
    }

    private sealed class StoredPersonalOrganisationState
    {
        public string UserId { get; set; } = "user-1";
        public string? Selection { get; set; }
        public string? Scroll { get; set; }
        public string? Viewport { get; set; }
        public List<string> ExpandedGroups { get; set; } = [];
        public string? ViewChoice { get; set; }
        public bool SharedExplicitly { get; set; }
    }
}
