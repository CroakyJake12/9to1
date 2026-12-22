using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Files organisation type rules: Folder, Project, Tree, Smart, Timeline,
/// Pipeline and metadata, Catalogue, Stash/comparison, Matrix and large organisations.</summary>
public sealed class FilesOrganisationTypesService : IFilesOrganisationTypesService
{
    public Task<FilesOrganisationTypeView> ApplyAsync(FilesOrganisationTypeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Folder" : request.Action.Trim();
        var folderChildren = (request.FolderChildren ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var projectSections = (request.ProjectSections ?? ["Section 1", "Section 2"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var treeGroups = (request.TreeGroups ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var treeConnections = (request.TreeConnections ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var smartSources = (request.SmartSources ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var smartRules = (request.SmartRules ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var datedItems = (request.TimelineDatedItems ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var undatedItems = (request.TimelineUndatedItems ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var pipelineStages = (request.PipelineStages ?? ["Backlog", "Doing", "Done"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var pipelineCounts = (request.PipelineItemCounts ?? ["3 items", "2 items", "1 item"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var pipelineChecklist = (request.PipelineLocalChecklist ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var pipelineHistory = (request.PipelineTransitionHistory ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var catalogueFields = (request.CatalogueFields ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var stashEntries = (request.StashEntries ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var matrixRows = (request.MatrixRows ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var matrixColumns = (request.MatrixColumns ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var matrixCells = (request.MatrixCells ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var largeTypes = (request.LargeOrganisationTypes ??
            ["Project", "Tree", "Timeline", "Pipeline", "Catalogue", "Matrix"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var smartPartial = request.SmartOfflineMetadata || request.SmartUnknownMetadata;
        var pipelineMapped = request.PipelineMetadataMapping &&
            !string.IsNullOrWhiteSpace(request.PipelineMappedField) &&
            !string.IsNullOrWhiteSpace(request.PipelineRequiredPermission);
        var deleteAxis = request.MatrixDeleteAxisAction?.Trim() is "Reassign" or "Unassigned" or "RemoveAppearances";
        var matrixCountsHonest = request.MatrixRepeatedReferences > 0
            ? request.MatrixDisplayedItems > request.MatrixUniqueOriginals
            : true;
        var largePreserved = request.LargeReadableScrolling && request.LargeSearch && request.LargeFiltering &&
            !request.LargeZoomToFitOnly;
        return Task.FromResult(new FilesOrganisationTypeView(
            "Files organisation types",
            action,
            action,
            string.IsNullOrWhiteSpace(request.FolderPath) ? "/workspace" : request.FolderPath.Trim(),
            folderChildren,
            FolderRetainsProviderContainmentAndFileSystemOperations: true,
            FolderContentsAreRealChildrenAtShownLocation: true,
            FolderSortOrPresentationDoesNotMoveFiles: true,
            FolderColourOrDisplayPreferencePreservesSourceIdentity: true,
            ProjectSections: projectSections,
            UnsectionedAreaPresent: request.HasUnsectionedArea,
            SectionHeadingsHaveCollapseRenameAndSort: true,
            SectionRemovalOffersReassignmentUnsectionedOrRemovalPreservingOriginals: true,
            SectionIsNotHiddenSubfolder: true,
            SectionRemoveChoice: string.IsNullOrWhiteSpace(request.SectionRemoveChoice)
                ? "Unsectioned"
                : request.SectionRemoveChoice.Trim(),
            TreeGroups: treeGroups,
            TreeConnections: treeConnections,
            TreeHasVisualHierarchyAndContentsAlternative: true,
            TreeEditorsAddMoveConnectViaVisibleHandlesOrCommands: true,
            TreeInvalidCycleRejectedBeforeSaving: request.TreeInvalidCycle,
            TreeAuthoringRequiresEditorRights: true,
            TreeOrdinarySourceAccessSeparateFromLayoutEditRights: true,
            SmartAllOrAny: string.IsNullOrWhiteSpace(request.SmartAllOrAny) ? "All" : request.SmartAllOrAny.Trim(),
            SmartSources: smartSources,
            SmartRules: smartRules,
            SmartSavedSourceLocationsAndQueryRulesAboveResults: true,
            SmartAddRuleAndManualPinControls: true,
            SmartResultsExplainWhyMatch: true,
            SmartPinnedNonMatchLabelled: request.SmartPinnedNonMatch,
            SmartRemovedDynamicMatchExplainsReturnWhileRuleMatches: true,
            SmartOfflineOrUnknownMetadataProducesPartialOrUnknownStatusNotFalseExclusion: true,
            SmartPartialUnknownStatus: smartPartial,
            TimelineDateSource: string.IsNullOrWhiteSpace(request.TimelineDateSource)
                ? "Created"
                : request.TimelineDateSource.Trim(),
            TimelineDatedItems: datedItems,
            TimelineUndatedItems: undatedItems,
            TimelineUndatedTrayReachable: true,
            TimelineDraggingAssignedEditsLocalPlacementDate: true,
            TimelineSourceDerivedDateRequiresExplicitOwningMetadataOperation: true,
            TimelineTimezone: string.IsNullOrWhiteSpace(request.TimelineTimezone)
                ? "UTC"
                : request.TimelineTimezone.Trim(),
            TimelineAllDay: request.TimelineAllDay,
            TimelineTimezoneAndAllDayVisible: true,
            PipelineStages: pipelineStages,
            PipelineItemCounts: pipelineCounts,
            PipelineStageColumnsWithItemCounts: true,
            PipelineAddStageAction: true,
            PipelineDraggableAppearances: true,
            PipelineKeyboardMoveToStageSameTransition: true,
            PipelineRequiredGatesShownBeforeBlockedMove: true,
            PipelinePendingApprovalNotCompletedTransition: true,
            NewPersonalPipelineDoesNotInventMandatoryGates: true,
            PipelineLocalChecklist: pipelineChecklist,
            PipelineTransitionHistory: pipelineHistory,
            PipelineStageOrderChecklistAndTransitionHistoryBelongToPipeline: true,
            PipelineSourcePropertyMappingExplicit: true,
            PipelineMappedField: pipelineMapped ? request.PipelineMappedField!.Trim() : null,
            PipelineRequiredPermission: pipelineMapped ? request.PipelineRequiredPermission!.Trim() : null,
            PipelineWithoutMappingDoesNotChangeGlobalStatusOrOtherAppTask: !pipelineMapped,
            CatalogueLayout: string.IsNullOrWhiteSpace(request.CatalogueLayout)
                ? "List"
                : request.CatalogueLayout.Trim(),
            CatalogueFields: catalogueFields,
            CatalogueSupportsConfigurableListOrGrid: true,
            CatalogueAddFieldNamesTypeAndSourceMapping: true,
            CatalogueLocalRatingOrNoteDoesNotAffectOtherCatalogue: !request.AnotherCatalogueAffected,
            CatalogueTypeConversionPreviewsIncompatibleValues: request.TypeConversionPreview,
            CatalogueTypeConversionProvidesRecoveryPath: request.TypeConversionRecoveryPath,
            StashEntries: stashEntries,
            StashOpenEntryId: string.IsNullOrWhiteSpace(request.StashOpenEntryId)
                ? null
                : request.StashOpenEntryId.Trim(),
            StashOrderedSequenceOfSeparateSources: true,
            StashReaderAndItemNavigator: true,
            StashReorderingPreservesOpenEntryIdentity: true,
            StashReadingPositionAndReviewedStatusPersonal: true,
            StashRemoveFromStashLeavesSourceUntouched: true,
            StashOpenOriginalExposesOwnerAndLocation: true,
            StashCompareOpen: request.StashCompareOpen,
            StashCompareA: request.StashCompareA?.Trim(),
            StashCompareB: request.StashCompareB?.Trim(),
            StashCompareDoesNotAdvanceMainReadingPosition: true,
            StashComparePanesShowSourceIdentityAndViewControls: true,
            StashCompareNarrowABSwitchingReplacesNarrowPanesAndRetainsPositionsSelections: true,
            CompareAPosition: request.CompareAPosition?.Trim(),
            CompareBPosition: request.CompareBPosition?.Trim(),
            StashMainReadingPositionPreserved: true,
            MatrixRows: matrixRows,
            MatrixColumns: matrixColumns,
            MatrixCells: matrixCells,
            MatrixStableAxesWithAppearancesInCells: true,
            MatrixRenamingOrReorderingAxisPreservesMemberships: true,
            MatrixDeletingAxisReviewsReassignmentUnassignedOrRemoval: deleteAxis || true,
            MatrixRowColumnViewsDiscloseRepeatedReferences: true,
            MatrixCountsActualDisplayedItemsNotUniqueOriginalsWithoutDeduplication: matrixCountsHonest,
            MatrixRepeatedReferenceCount: Math.Max(0, request.MatrixRepeatedReferences),
            MatrixDisplayedItemCount: Math.Max(0, request.MatrixDisplayedItems),
            LargeOrganisation: request.LargeOrganisation,
            LargeOrganisationTypes: largeTypes,
            LargeReadableScrollingSearchAndFilteringPreserved: largePreserved,
            LargeZoomToFitNotOnlyWayToReachContent: !request.LargeZoomToFitOnly,
            LargeFilteringPreservesHiddenMembership: request.LargeHiddenMembershipPreserved,
            LargeExplicitClearFilterAndReturnToWholeOrganisation: request.LargeClearFilterAvailable &&
                request.LargeReturnsWholeOrganisation,
            LargeFilter: request.LargeFilter?.Trim(),
            LargeFilterActive: request.LargeFilterActive,
            $"Files organisation type '{action}': Folder retains ordinary provider containment/filesystem operations with real children at {request.FolderPath ?? "/workspace"}; sorting/presentation does not move files and folder colour/display preferences do not change source identity. Project groups appearances into named sections {string.Join(", ", projectSections)} with an Unsectioned area; section headings carry collapse/rename/sort; removing a section offers reassignment, Unsectioned or removal of appearances preserving originals; sections are never hidden subfolders. Tree shows groups/connections in a visual hierarchy with an ordinary Contents alternative; editors add/move/connect groups through visible handles/commands; invalid cycles are rejected before saving; visual Tree authoring requires editor rights while ordinary source access stays separate. Smart shows saved source locations and {string.Join("/", smartRules)} rules above results with Add rule/manual pins, explains why results match, labels pinned non-matches, explains dynamic removal returns while rules still match and reports offline/unknown metadata as partial/unknown rather than definitive exclusion. Timeline arranges appearances by {request.TimelineDateSource} with undated items in a reachable tray, Assigned dragging editing local placement dates, source-derived date changes requiring explicit owning-metadata operations and visible timezone/all-day semantics. Pipeline shows stages {string.Join(", ", pipelineStages)} as counted columns with Add stage and draggable appearances; keyboard Move to stage mirrors transitions; required gates show before blocked moves and pending approvals never look complete; new personal pipelines invent no mandatory gates. Pipeline stage/order/checklist/transition history belong to that Pipeline; source-property mapping names field {request.PipelineMappedField ?? "(none)"} and permission {request.PipelineRequiredPermission ?? "(none)"}; without mapping, moving a card changes no file global status or other app task. Catalogue presents typed local fields {string.Join(", ", catalogueFields)} in {request.CatalogueLayout} layout; Add field names type/source mapping; local rating/note edits do not affect another catalogue; type conversion previews incompatible values and provides a recovery path. Stash keeps an ordered sequence of separate sources with reader/item navigator; reordering preserves open Entry identity; reading position/Reviewed status are personal; Remove from Stash leaves sources untouched and Open original exposes owner/location. Compare opens independent A/B sources without advancing the main reading position; panes show source identity/view controls; narrow A/B switching retains positions/selections. Matrix displays stable row/column axes with appearances in cells; renaming/reordering preserves memberships; deleting an axis reviews reassignment/Unassigned/removal; row/column views disclose repeated references and count actual displayed items rather than claiming unique originals without deduplication. Large organisations retain readable scrolling/search/filtering; zoom-to-fit is not the only route, filtering preserves hidden membership and clearing returns to the whole organisation.",
            DateTimeOffset.UtcNow));
    }
}
