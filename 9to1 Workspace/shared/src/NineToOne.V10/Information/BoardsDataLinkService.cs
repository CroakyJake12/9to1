using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Boards Data-linked blocks: ownership, source selection, header,
/// views, record editing, revision policy, actions and migration.</summary>
public sealed class BoardsDataLinkService : IBoardsDataLinkService
{
    public Task<BoardsDataLinkView> ApplyAsync(BoardsDataLinkRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var columns = (request.SourceDialogColumns ?? ["name", "owner/location", "availability"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var headerActions = (request.HeaderActions ?? ["View", "Refresh", "Open in Data", "overflow menu"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var views = (request.NaturalViewChoices ??
            ["Table", "Board", "List", "Gallery", "Calendar", "Chart"])
            .Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
        var overflow = (request.OverflowMenu ??
            ["View settings", "Source and revision", "Copy reference", "Duplicate placement",
             "Open in Data", "Remove from page"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var policy = string.Equals(request.RevisionPolicyLabel, "Live", StringComparison.OrdinalIgnoreCase)
            ? "Live" : "Pinned";
        var legacy = request.LegacyDatabaseBlockPresent;
        var legacyName = request.LegacyBlockName?.Trim();
        return Task.FromResult(new BoardsDataLinkView(
            "Boards blocks linked directly to Data",
            action,
            request.BlockId,
            request.PageId,
            DataLinkedReplacesFormerDatabaseBlockType: true,
            DataOwnsWorkbookTablesSchemaRecordsFormulasRelationshipsChartsAndDatasetRevision:
                request.DataOwnsWorkbookAndDatasetRevision,
            BoardsOwnsPlacementRegionViewConfigAndPresentationOverrides:
                request.BoardsOwnsPlacementRegionViewAndPresentationOverrides,
            BoardMaintainsParallelDatabaseOrSecondAuthoritativeCopy: false,
            AuthoredLayoutTableRemainsSeparate:
                request.AuthoredLayoutTableRemainsSeparateBlockType,
            CatalogueAndPropertiesUseDataLinkedLabel:
                request.CatalogueAndPropertiesUseDataLinkedBlockLabel,
            ExposesOwningDataSource:
                request.EveryDataLinkedBlockExposesOwningDataSource &&
                !string.IsNullOrWhiteSpace(request.SourceName),
            SelectingBlockOpensSourceDialogWithSearchAndAuthorisedList:
                request.SelectingBlockOpensSourceDialogWithSearchDataAndAuthorisedWorkbookList,
            SourceDialogColumns: columns,
            RowsShowNameOwnerLocationAndAvailability:
                request.RowsShowNameOwnerOrLocationAndAvailability,
            SelectingRegionPreviewsBelowList:
                request.SelectingRegionShowsPreviewBelowRegionList,
            DestinationPage: request.DestinationPage,
            FooterStatesDestinationAndCancelInsertLink:
                request.FooterStatesDestinationPageWithCancelAndInsertLink,
            SelectedSourceRegionPolicyVisibleBeforeInsertion:
                request.SelectedSourceRegionAndRevisionPolicyVisibleBeforeInsertion,
            CreateInDataAvailableAndReturnsSelectableSource:
                request.NoSuitableOriginalOffersCreateInData &&
                request.CreatedOriginalReturnedAsSelectableSource,
            SourceName: request.SourceName,
            SourceRegionName: request.SourceRegionName,
            RevisionPolicyLabel: policy,
            FreshnessState: request.FreshnessState?.Trim(),
            RenderedRevision: request.RenderedRevision,
            HeaderShowsIconSourceRegionPolicyFreshnessRevisionAndActions:
                request.HeaderShowsDataIconSourceNameRegionPolicyAndRenderedRevision &&
                !string.IsNullOrWhiteSpace(request.SourceName) &&
                !string.IsNullOrWhiteSpace(request.SourceRegionName),
            HeaderActions: headerActions,
            SourceChipOpensDetailsWithoutEditing:
                request.SourceChipOpensDetailsWithoutStartingEdit,
            OpenInDataOpensExactWorkbookAndRegion:
                request.OpenInDataOpensExactWorkbookAndRegion,
            RefreshSpinnerReplacesOnlyRefreshWhilePending:
                request.RefreshSpinnerReplacesOnlyRefreshWhilePending,
            LoadingStaleUnavailableAndPermissionDeniedReadableBesideIdentity:
                request.LoadingStaleUnavailableAndPermissionDeniedReadableBesideIdentity,
            NaturalViewChoices: views,
            SelectedViewType: request.SelectedViewType,
            NaturalViewsRequireSupportedFieldsOrChartObject:
                request.NaturalViewsOnlyWhenSourceSupportsRequiredFields &&
                request.BoardViewRequestsGroupingField &&
                request.CalendarRequestsDateField &&
                request.GalleryRequestsTitleAndOptionalImageField,
            SetupExplainsMissingRequirementsAndOpenInData:
                request.SetupExplainsMissingRequirementsAndOpenInData,
            PlacementViewConfigBelongsUnlessSavedDataView:
                request.FiltersColumnsSortingGroupingAndDensityBelongToPlacementUnlessSavedDataView,
            ChangingBoardViewCreatesDatasetOrRewritesFieldValues: false,
            SingleClickSelectsRowOrCard: request.SingleClickSelectsRowOrCard,
            OpenRecordOpensRegisteredDataRecordEditorWithSourceIdentity:
                request.OpenRecordDoubleClickOrEnterOpensRegisteredDataRecordEditor &&
                request.RecordEditorShowsSourceIdentityAtTop,
            EditableFieldsFollowSourceTypesAndValidation:
                request.EditableFieldsFollowSourceTypesAndValidation,
            SaveCommitsThroughDataAndShowsRevisionBeforeBoardSuccess:
                request.SaveCommitsThroughDataAndShowsRevisionBeforeBoardSuccess,
            ViewOnlyAccessReadableWithDisabledEditingAndReason:
                request.ViewOnlyAccessReadableWithDisabledControlsAndReason,
            ManualDragPreviewsFieldChangeAndCommitsExactAuthorisedDataMutation:
                request.ManualDragBetweenGroupsPreviewsFieldChangeAndCommitsExactDataMutation,
            AgentGeneratedChangePassesExactDataActionReview:
                request.AgentGeneratedChangePassesExactDataActionReview,
            ReorderingCardsImpliesUnrequestedSourceFieldChange: false,
            LivePolicyUpdatesPreservingSurvivingSelectionAndScroll:
                policy != "Live" || request.LivePolicyUpdatesWhilePreservingNearestSurvivingSelectionAndScroll,
            PinnedPolicyOpensRevisionPickerAndRetainsExactVersion:
                policy != "Pinned" || request.SelectingPinnedOpensRevisionPickerAndRetainsExactVersion,
            RefreshRequestsCurrentPolicyVersionWithoutSwitchingPinned:
                request.RefreshRequestsCurrentPolicyVersionWithoutSwitchingPinned,
            FailedRefreshRetainsLastRenderingLabelledStale:
                request.FailedRefreshRetainsLastRenderingLabelledActualRevisionAndStale,
            DeletedRowRenamedFieldOrChangedSchemaIdentifiesMappingAndOffersRepair:
                request.DeletedRowRenamedFieldOrChangedSchemaIdentifiesMappingAndOffersRepair,
            SilentlyRetargetsDifferentColumnByPosition: false,
            OverflowMenu: overflow,
            OverflowMenuHasRequiredActions:
                overflow.SequenceEqual(
                    ["View settings", "Source and revision", "Copy reference",
                     "Duplicate placement", "Open in Data", "Remove from page"],
                    StringComparer.Ordinal),
            DuplicatePlacementReferencesSameOriginalWithCopiedViewSettings:
                request.DuplicatePlacementReferencesSameOriginalWhileCopyingViewSettings,
            RemoveFromPageRemovesOnlyBoardPlacement: request.RemoveFromPageRemovesOnlyBoardPlacement,
            DatasetManagementOpensData: request.DatasetManagementOpensData,
            MakeIndependentCopyNamesDataDestinationAndCreatesNewOriginal:
                request.MakeIndependentCopyNamesDataDestinationAndCreatesNewOriginal,
            PlacementUndoSeparateFromDataRecordUndo:
                request.PlacementUndoSeparateFromDataRecordUndo,
            LegacyDatabaseBlockPresent: legacy,
            LegacyBlockName: legacy ? legacyName : null,
            MigrationNoticeNamesBlockAndRetainedData:
                !legacy || request.MigrationNoticeNamesBlockAndRetainedData,
            ReviewMigrationShowsProposedMapping:
                !legacy ||
                request.ReviewMigrationShowsProposedDestinationSchemaRecordsFormulasRelationshipsMapping,
            MigrateValidatesAndReplacesOnlyAfterSuccess:
                !legacy || request.MigrateValidatesAndReplacesOnlyAfterSuccess,
            FailedOrIncompleteMigrationKeepsRecoverableBlockAndReport:
                request.FailedOrIncompleteMigrationKeepsRecoverableBlockAndReport,
            ReadOnlyRetainedContentAvailableWhileUnresolved:
                !legacy || request.ReadOnlyRetainedContentAvailableWhileUnresolved,
            ClaimsLegacyEngineRemainsSupportedImplementation: false,
            $"Boards Data-linked block ({request.BlockId} on {request.PageId}): replaces former database-block type (true); Data owns workbook/tables/schema/records/formulas/relationships/charts/dataset revision ({request.DataOwnsWorkbookAndDatasetRevision}) while Boards owns placement/region/view config/presentation overrides ({request.BoardsOwnsPlacementRegionViewAndPresentationOverrides}); no parallel DB/second authoritative copy (false); authored layout table separate ({request.AuthoredLayoutTableRemainsSeparateBlockType}); catalogue/Properties label Data-linked block ({request.CatalogueAndPropertiesUseDataLinkedBlockLabel}) and every block exposes owning source ({request.EveryDataLinkedBlockExposesOwningDataSource && !string.IsNullOrWhiteSpace(request.SourceName)}). Source picker: dialog Search Data top + authorised workbook list + selected workbook tables/named ranges/charts ({request.SelectingBlockOpensSourceDialogWithSearchDataAndAuthorisedWorkbookList}) with columns [{string.Join(", ", columns)}], rows name/owner-location/availability ({request.RowsShowNameOwnerOrLocationAndAvailability}); region preview below list ({request.SelectingRegionShowsPreviewBelowRegionList}); footer destination '{request.DestinationPage}' + Cancel + Insert link ({request.FooterStatesDestinationPageWithCancelAndInsertLink}); selected source/region/policy visible before insertion ({request.SelectedSourceRegionAndRevisionPolicyVisibleBeforeInsertion}); Create in Data flow returns new selectable source ({request.NoSuitableOriginalOffersCreateInData && request.CreatedOriginalReturnedAsSelectableSource}). Header: icon/source '{request.SourceName}'/region '{request.SourceRegionName}' policy {policy} freshness '{request.FreshnessState ?? "none"}' revision {request.RenderedRevision} and actions [{string.Join(", ", headerActions)}] ({request.HeaderShowsDataIconSourceNameRegionPolicyAndRenderedRevision && !string.IsNullOrWhiteSpace(request.SourceName) && !string.IsNullOrWhiteSpace(request.SourceRegionName)}); chip opens details without edit ({request.SourceChipOpensDetailsWithoutStartingEdit}); Open in Data opens exact workbook/region ({request.OpenInDataOpensExactWorkbookAndRegion}); refresh spinner replaces only Refresh ({request.RefreshSpinnerReplacesOnlyRefreshWhilePending}); loading/stale/unavailable/permission states readable beside identity ({request.LoadingStaleUnavailableAndPermissionDeniedReadableBesideIdentity}). Views [{string.Join(", ", views)}]: selected {request.SelectedViewType}; only offered when source supports fields/chart (Board grouping/{request.BoardViewRequestsGroupingField}, Calendar date/{request.CalendarRequestsDateField}, Gallery title+optional image/{request.GalleryRequestsTitleAndOptionalImageField}) ({request.NaturalViewsOnlyWhenSourceSupportsRequiredFields && request.BoardViewRequestsGroupingField && request.CalendarRequestsDateField && request.GalleryRequestsTitleAndOptionalImageField}); setup explains missing requirements/Open in Data ({request.SetupExplainsMissingRequirementsAndOpenInData}); filters/columns/sorting/grouping/density placement-owned unless saved Data view ({request.FiltersColumnsSortingGroupingAndDensityBelongToPlacementUnlessSavedDataView}); changing Board view never creates datasets or rewrites field values (false). Records: single click selects row/card ({request.SingleClickSelectsRowOrCard}); Open record/double-click/Enter opens Data record editor with source identity top ({request.OpenRecordDoubleClickOrEnterOpensRegisteredDataRecordEditor && request.RecordEditorShowsSourceIdentityAtTop}); fields follow source types/validation ({request.EditableFieldsFollowSourceTypesAndValidation}); Save commits through Data showing revision before Board success ({request.SaveCommitsThroughDataAndShowsRevisionBeforeBoardSuccess}); view-only readable/editing disabled with reason ({request.ViewOnlyAccessReadableWithDisabledControlsAndReason}); manual group drag previews field change/commits exact authorised Data mutation ({request.ManualDragBetweenGroupsPreviewsFieldChangeAndCommitsExactDataMutation}); agent record/schema/value changes pass exact Data action-review ({request.AgentGeneratedChangePassesExactDataActionReview}); card reorder implies no field change (false). Revision policy {policy}: Live updates preserve nearest surviving selection/scroll ({policy != "Live" || request.LivePolicyUpdatesWhilePreservingNearestSurvivingSelectionAndScroll}); Pinned opens revision picker/retains exact version ({policy != "Pinned" || request.SelectingPinnedOpensRevisionPickerAndRetainsExactVersion}); Refresh requests policy-selected version without switching Pinned ({request.RefreshRequestsCurrentPolicyVersionWithoutSwitchingPinned}); failed refresh keeps last rendering labelled actual revision/stale ({request.FailedRefreshRetainsLastRenderingLabelledActualRevisionAndStale}); deleted row/renamed field/changed schema identifies mapping/offers Repair view ({request.DeletedRowRenamedFieldOrChangedSchemaIdentifiesMappingAndOffersRepair}); never silently retargets different column by position (false). Overflow [{string.Join(", ", overflow)}] ({overflow.SequenceEqual(["View settings", "Source and revision", "Copy reference", "Duplicate placement", "Open in Data", "Remove from page"], StringComparer.Ordinal)}); Duplicate placement references same original while copying view settings ({request.DuplicatePlacementReferencesSameOriginalWhileCopyingViewSettings}); Remove from page removes only Board placement ({request.RemoveFromPageRemovesOnlyBoardPlacement}); dataset management opens Data ({request.DatasetManagementOpensData}); Make independent copy names Data destination and creates new Data-owned original ({request.MakeIndependentCopyNamesDataDestinationAndCreatesNewOriginal}); placement Undo separate from Data record Undo ({request.PlacementUndoSeparateFromDataRecordUndo}). Legacy database block {legacy} '{legacyName ?? "none"}': migration notice names block/retained data ({!legacy || request.MigrationNoticeNamesBlockAndRetainedData}); review shows proposed Data destination/schema/records/formulas/relationships/view mapping ({!legacy || request.ReviewMigrationShowsProposedDestinationSchemaRecordsFormulasRelationshipsMapping}); Migrate validates/transfers then replaces block only after success ({!legacy || request.MigrateValidatesAndReplacesOnlyAfterSuccess}); failed/incomplete keeps recoverable block with report ({request.FailedOrIncompleteMigrationKeepsRecoverableBlockAndReport}); read-only retained content available while unresolved ({!legacy || request.ReadOnlyRetainedContentAvailableWhileUnresolved}); notice never claims legacy engine remains supported (false).",
            DateTimeOffset.UtcNow));
    }
}
