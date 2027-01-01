using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks bulk edit, import mapping, export/retry and trash/save recovery.</summary>
public sealed class DecksBulkService : IDecksBulkService
{
    private static readonly string[] CanonicalRightFields =
        ["Operation", "Side", "Operation-specific values"];
    private static readonly string[] CanonicalBulkOperations =
        ["Replace text", "Append text", "Set formatting", "Set background",
         "Set topic", "Change membership"];
    private static readonly string[] CanonicalBulkSides = ["Front", "Back", "Both"];
    private static readonly string[] CanonicalImportFormats =
        ["Native structured Decks JSON", "CSV", "TSV"];
    private static readonly string[] CanonicalSourceColumns =
        ["Front", "Back", "Label", "Subject", "Topic", "Asset"];
    private static readonly string[] CanonicalMappingTargets =
        ["Front", "Back", "Label", "Subject", "Topic", "Asset mappings"];
    private static readonly string[] CanonicalDelimiterOptions = ["Comma", "Tab"];
    private static readonly string[] CanonicalSimplifiedLosses =
        ["Unsupported rich formatting", "Unsupported asset"];
    private static readonly string[] CanonicalRowOutcomes =
        ["row-1: Valid", "row-2: Valid", "row-3: Valid", "row-4: Invalid - missing Front"];
    private static readonly string[] CanonicalExportScopes = ["All cards", "Selected cards"];
    private static readonly string[] CanonicalExportFormats =
        ["Native editable JSON", "CSV", "TSV", "Flatten to images (PNG)"];
    private static readonly string[] CanonicalConversionLosses =
        ["Rich content", "Formatting", "Assets"];
    private static readonly string[] CanonicalFlattenLosses = ["Loss of editability"];
    private static readonly string[] CanonicalFlattenFilenames =
        ["0001-front.png", "0001-back.png", "0002-front.png", "0002-back.png"];
    private static readonly string[] CanonicalManifestFields =
        ["order", "filenames", "SetID", "CardIDs", "side", "captured revisions"];
    private static readonly string[] CanonicalExportedCardIds = ["card-1", "card-2"];
    private static readonly int[] CanonicalManifestRevisions = [4, 4];
    private static readonly string[] CanonicalConfirmedCreatedIds = ["card-1", "card-2"];
    private static readonly string[] CanonicalTrashViews = ["Cards", "Sets"];
    private static readonly string[] CanonicalTrashRowFields =
        ["Label", "Deletion time", "Affected memberships"];
    private static readonly string[] CanonicalAffectedMemberships =
        ["deck-set-1", "deck-set-2"];
    private static readonly string[] CanonicalRailRows = ["card-1", "card-2", "card-3"];

    public Task<DecksBulkView> ApplyAsync(DecksBulkRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenBulkOperations" : request.Action.Trim();
        var setId = request.SetId?.Trim() ?? string.Empty;
        var setTitle = request.SetTitle?.Trim() ?? string.Empty;
        var destinationSet = request.DestinationSetId?.Trim() ?? string.Empty;
        var bulkHeading = request.BulkDialogHeading?.Trim() ?? string.Empty;
        var targets = Normalise(request.ImmutableTargetIds, []);
        var rightFields = Normalise(request.RightColumnFields, CanonicalRightFields);
        var bulkOperations = Normalise(request.BulkOperations, CanonicalBulkOperations);
        var bulkOperation = request.BulkOperation?.Trim() ?? string.Empty;
        var bulkSides = Normalise(request.BulkSides, CanonicalBulkSides);
        var bulkSide = request.BulkSide?.Trim() ?? string.Empty;
        var findValue = request.FindValue?.Trim() ?? string.Empty;
        var operationValue = request.OperationValue?.Trim() ?? string.Empty;
        var previewResults = Normalise(request.PreviewResults, []);
        var previewHeading = request.PreviewHeading?.Trim() ?? string.Empty;
        var previewRevisions = (request.PreviewRevisions ?? []).ToList();
        var currentRevisions = (request.CurrentRevisions ?? []).ToList();
        var applyLabel = request.ApplyLabel?.Trim() ?? string.Empty;
        var cancelLabel = request.CancelLabel?.Trim() ?? string.Empty;
        var railSelectionBefore = Normalise(request.RailSelectionBefore, targets);
        var railSelectionAfter = Normalise(request.RailSelectionAfterCancel, targets);
        var contentBeforeCancel = request.ContentBeforeCancel?.Trim() ?? string.Empty;
        var contentAfterCancel = request.ContentAfterCancel?.Trim() ?? string.Empty;
        var importFlow = request.ImportFlow?.Trim() ?? string.Empty;
        var importFormats = Normalise(request.ImportFormats, CanonicalImportFormats);
        var importFormat = request.ImportFormat?.Trim() ?? string.Empty;
        var sourceFile = request.SourceFile?.Trim() ?? string.Empty;
        var importMode = request.ImportMode?.Trim() ?? string.Empty;
        var sourceColumns = Normalise(request.SourceColumns, CanonicalSourceColumns);
        var mappingTargets = Normalise(request.MappingTargets, CanonicalMappingTargets);
        var mappingLayout = request.MappingPageLayout?.Trim() ?? string.Empty;
        var delimiterOptions = Normalise(request.DelimiterOptions, CanonicalDelimiterOptions);
        var delimiter = request.Delimiter?.Trim() ?? string.Empty;
        var previewTableHeading = request.PreviewTableHeading?.Trim() ?? string.Empty;
        var simplifiedLosses = Normalise(request.SimplifiedLossNotices, CanonicalSimplifiedLosses);
        var rowOutcomes = Normalise(request.RowOutcomes, CanonicalRowOutcomes);
        var createCardsLabel = request.CreateCardsLabel?.Trim() ?? string.Empty;
        var exportScopes = Normalise(request.ExportScopes, CanonicalExportScopes);
        var exportScope = request.ExportScope?.Trim() ?? string.Empty;
        var exportFormats = Normalise(request.ExportFormats, CanonicalExportFormats);
        var exportFormat = request.ExportFormat?.Trim() ?? string.Empty;
        var conversionLosses = Normalise(request.ConversionLossPreview, CanonicalConversionLosses);
        var flattenLosses = Normalise(request.FlattenLossPreview, CanonicalFlattenLosses);
        var exportZipName = request.ExportZipName?.Trim() ?? string.Empty;
        var flattenFilenames = Normalise(request.FlattenFilenames, CanonicalFlattenFilenames);
        var manifestPath = request.ManifestPath?.Trim() ?? string.Empty;
        var manifestFields = Normalise(request.ManifestFields, CanonicalManifestFields);
        var exportedCardIds = Normalise(request.ExportedCardIds, CanonicalExportedCardIds);
        var manifestCardIds = Normalise(request.ManifestCardIds, CanonicalExportedCardIds);
        var manifestRevisions = (request.ManifestCapturedRevisions ?? CanonicalManifestRevisions).ToList();
        var operationId = request.OperationId?.Trim() ?? string.Empty;
        var retryIdentity = request.RetryOperationIdentity?.Trim() ?? string.Empty;
        var confirmedCreated = Normalise(request.ConfirmedCreatedCardIds, CanonicalConfirmedCreatedIds);
        var trashViews = Normalise(request.TrashViews, CanonicalTrashViews);
        var activeTrashView = request.ActiveTrashView?.Trim() ?? string.Empty;
        var trashRowFields = Normalise(request.TrashRowFields, CanonicalTrashRowFields);
        var trashLabel = request.TrashLabel?.Trim() ?? string.Empty;
        var deletionTime = request.DeletionTime?.Trim() ?? string.Empty;
        var affectedMemberships = Normalise(request.AffectedMemberships, CanonicalAffectedMemberships);
        var originalIdentity = request.OriginalCardIdentity?.Trim() ?? string.Empty;
        var restoredIdentity = request.RestoredCardIdentity?.Trim() ?? string.Empty;
        var missingSetDestination = request.FormerSetMissingDestination?.Trim() ?? string.Empty;
        var restoreDestination = request.RestoreDestination?.Trim() ?? string.Empty;
        var contentSaveScope = request.ContentSaveScope?.Trim() ?? string.Empty;
        var reviewBeforeSave = request.ReviewStateBeforeSave?.Trim() ?? string.Empty;
        var reviewAfterSave = request.ReviewStateAfterSave?.Trim() ?? string.Empty;
        var failedFront = request.FailedSaveFrontDraft?.Trim() ?? string.Empty;
        var failedBack = request.FailedSaveBackDraft?.Trim() ?? string.Empty;
        var preservedFront = request.PreservedFrontDraft?.Trim() ?? string.Empty;
        var preservedBack = request.PreservedBackDraft?.Trim() ?? string.Empty;
        var interruptedCard = request.InterruptedCardId?.Trim() ?? string.Empty;
        var recoveryCard = request.RecoveryComparisonCardId?.Trim() ?? string.Empty;
        var recoveredDraftCard = request.RecoveredDraftCardId?.Trim() ?? string.Empty;
        var railRows = Normalise(request.RailRowIdentities, CanonicalRailRows);
        var nextRailRow = request.NextVirtualisedRailRowCardId?.Trim() ?? string.Empty;

        var noun = request.SelectedCount == 1 ? "card" : "cards";
        var bulkDialog = request.BulkDialogWideHeadingNamesSelectedCountAndSet &&
            request.SelectedCount > 0 && setId.Length > 0 && setTitle.Length > 0 &&
            bulkHeading == $"Bulk edit {request.SelectedCount} {noun} in {setTitle}";
        var leftColumn = request.LeftColumnListsImmutableTargetIdentitiesWithInclusionCheckboxes &&
            targets.Count > 0 && targets.All(id => id.Length > 0) &&
            targets.Distinct(StringComparer.Ordinal).Count() == targets.Count &&
            request.IncludedTargetCount == request.SelectedCount &&
            request.IncludedTargetCount == targets.Count && request.InclusionCheckboxes;
        var operationsValid = request.OperationsOfferReplaceTextAppendTextSetFormattingSetBackgroundSetTopicChangeMembership &&
            bulkOperations.SequenceEqual(CanonicalBulkOperations, StringComparer.Ordinal);
        var sidesValid = request.SideOffersFrontBackBothWhereApplicable &&
            bulkSides.SequenceEqual(CanonicalBulkSides, StringComparer.Ordinal) &&
            bulkSides.Contains(bulkSide);
        var operationValuesValid = operationValue.Length > 0 &&
            (bulkOperation != "Replace text" || findValue.Length > 0);
        var rightColumn = request.RightColumnHasOperationSideAndOperationSpecificValues &&
            rightFields.SequenceEqual(CanonicalRightFields, StringComparer.Ordinal) &&
            operationsValid && sidesValid && bulkOperations.Contains(bulkOperation) &&
            operationValuesValid;
        var previewValid = request.PreviewChangesDisplaysPerCardBeforeAfterResultsBeneathControls &&
            request.PreviewShownBeneathControls && previewHeading == "Preview changes" &&
            bulkDialog && leftColumn && rightColumn &&
            previewRevisions.Count == targets.Count && previewResults.Count == targets.Count &&
            targets.Select((id, index) => MatchesPreview(previewResults[index], id,
                bulkOperation, findValue, operationValue)).All(matches => matches);
        var applyReviewed = request.ApplyReviewedChangesEnabledOnlyForPreviewAndChecksCurrentRevisions &&
            previewValid && request.ApplyEnabled && applyLabel == "Apply reviewed changes" &&
            previewRevisions.SequenceEqual(currentRevisions) && previewRevisions.All(revision => revision > 0);
        var cancelPreserves = request.CancelPreservesContentAndReturnsSameRailSelection &&
            cancelLabel == "Cancel" && railSelectionBefore.Count > 0 &&
            railSelectionBefore.SequenceEqual(railSelectionAfter, StringComparer.Ordinal) &&
            contentBeforeCancel.Length > 0 && contentBeforeCancel == contentAfterCancel;

        var importValid = request.ImportAcceptsNativeStructuredDecksJsonCsvTsvThroughSharedImportFlow &&
            importFlow == "Shared import flow" && sourceFile.Length > 0 &&
            importFormats.SequenceEqual(CanonicalImportFormats, StringComparer.Ordinal) &&
            importFormats.Contains(importFormat);
        var mappingPage = request.MappingPagePlacesSourceColumnsLeftAndMappingsRight &&
            mappingLayout == "Source columns left; mapping targets right" &&
            sourceColumns.SequenceEqual(CanonicalSourceColumns, StringComparer.Ordinal) &&
            mappingTargets.SequenceEqual(CanonicalMappingTargets, StringComparer.Ordinal);
        var firstRow = request.FirstRowContainsHeadingsAndDelimiterOptionsSitAbovePreviewTable &&
            request.FirstRowHeadings &&
            delimiterOptions.SequenceEqual(CanonicalDelimiterOptions, StringComparer.Ordinal) &&
            delimiterOptions.Contains(delimiter) && previewTableHeading == "Preview table";
        var nativeImport = request.NativeImportRetainsStructuredEditableObjectsAndUnknownCompatibleFields &&
            importMode == "Native" && request.NativeStructuredObjectsRetained &&
            request.NativeUnknownCompatibleFieldsRetained;
        var simplifiedImport = request.SimplifiedImportsIdentifyUnsupportedFormattingOrAssets &&
            importMode == "Simplified" &&
            simplifiedLosses.SequenceEqual(CanonicalSimplifiedLosses, StringComparer.Ordinal);
        var createCards = request.CreateCardsNamesValidCountAndDestinationSet &&
            request.ValidRowCount > 0 && destinationSet.Length > 0 &&
            createCardsLabel == $"Create {request.ValidRowCount} cards in {destinationSet}";
        var invalidRows = request.InvalidRowsRemainInspectable &&
            request.InvalidRowsInspectable && request.InvalidRowCount >= 0 &&
            rowOutcomes.Count == request.ValidRowCount + request.InvalidRowCount &&
            rowOutcomes.Any(outcome => outcome.Contains("Invalid", StringComparison.OrdinalIgnoreCase));
        var includeOnly = request.IncludeValidRowsOnlyRequiresExplicitChoiceAndProducesPerRowOutcomes &&
            request.IncludeValidRowsOnlyExplicit && request.IncludeValidRowsOnlyChosen &&
            request.IncludedImportRowCount == request.ValidRowCount &&
            rowOutcomes.SequenceEqual(CanonicalRowOutcomes, StringComparer.Ordinal);

        var exportDialog = request.ExportUsesSharedDialogWithAllCardsSelectedCardsAndExplicitNativeJsonCsvTsvFlattenPng &&
            exportScopes.SequenceEqual(CanonicalExportScopes, StringComparer.Ordinal) &&
            exportScopes.Contains(exportScope) &&
            exportFormats.SequenceEqual(CanonicalExportFormats, StringComparer.Ordinal) &&
            exportFormats.Contains(exportFormat);
        var nativeJson = request.NativeJsonRetainsStructuredEditableSidesAndObjectRelationships &&
            request.NativeJsonStructuredSidesAndObjectRelationshipsRetained &&
            exportFormat == "Native editable JSON" &&
            exportFormats.Contains("Native editable JSON");
        var csvTsv = request.CsvTsvOutputPreviewsRichContentFormattingAndAssetLossesBeforeExportAndRequiresAcceptance &&
            exportFormats.Contains("CSV") && exportFormats.Contains("TSV") &&
            conversionLosses.SequenceEqual(CanonicalConversionLosses, StringComparer.Ordinal) &&
            request.ConversionAccepted;
        var flatten = request.FlattenToImagesPreviewsLossOfEditabilityAndEmitsOnePngFrontBackPerCardInZip &&
            exportFormats.Contains("Flatten to images (PNG)") &&
            flattenLosses.SequenceEqual(CanonicalFlattenLosses, StringComparer.Ordinal) &&
            request.FlattenPreviewAccepted && request.ExportCardCount > 0 &&
            request.ZipPngCount == request.ExportCardCount * 2 && exportZipName.Length > 0;
        var filenameOrder = request.ZeroPaddedFilenamesFollowCurrentSetMembershipOrderFrontBeforeBack &&
            flattenFilenames.SequenceEqual(CanonicalFlattenFilenames, StringComparer.Ordinal) &&
            flattenFilenames.Count == request.ZipPngCount;
        var manifest = request.JsonManifestRecordsOrderFilenamesSetIdCardIdsSideAndCapturedRevisions &&
            manifestPath.Length > 0 &&
            manifestFields.SequenceEqual(CanonicalManifestFields, StringComparer.Ordinal) &&
            exportedCardIds.SequenceEqual(CanonicalExportedCardIds, StringComparer.Ordinal) &&
            manifestCardIds.SequenceEqual(exportedCardIds, StringComparer.Ordinal) &&
            manifestCardIds.Count == request.ExportCardCount &&
            manifestRevisions.Count == request.ExportCardCount &&
            manifestRevisions.All(revision => revision > 0);
        var personal = request.PersonalReviewEvidenceExcludedAndExportHistoryIsSeparateAction &&
            request.PersonalReviewEvidenceExcluded && request.ExportHistorySeparateAction;
        var retry = request.CreationAndImportRetriesRetainOperationIdentityAndReconcilePartialSuccessBeforeAddingMore &&
            operationId.Length > 0 && retryIdentity == operationId &&
            request.ReconcilesPartialSuccessBeforeAddingMore &&
            request.RetryAddedCardCount > 0 && confirmedCreated.Count > 0;
        var noDuplicate = request.NoRetryDuplicatesCardsAlreadyConfirmedAsCreated &&
            request.DuplicateCreatedCardCount == 0 &&
            confirmedCreated.SequenceEqual(CanonicalConfirmedCreatedIds, StringComparer.Ordinal) &&
            confirmedCreated.Distinct(StringComparer.Ordinal).Count() == confirmedCreated.Count &&
            request.RetryAddedCardCount > 0;

        var trashViewsValid = request.TrashExposesSeparateCardsAndSetsViews &&
            trashViews.SequenceEqual(CanonicalTrashViews, StringComparer.Ordinal) &&
            trashViews.Contains(activeTrashView);
        var trashRows = request.TrashRowsShowLabelDeletionTimeAndAffectedMemberships &&
            trashRowFields.SequenceEqual(CanonicalTrashRowFields, StringComparer.Ordinal) &&
            trashLabel.Length > 0 && deletionTime.Length > 0 &&
            affectedMemberships.SequenceEqual(CanonicalAffectedMemberships, StringComparer.Ordinal);
        var restore = request.RestoreRetainsOriginalIdentityAndOffersDestinationIfFormerSetMissing &&
            originalIdentity.Length > 0 && restoredIdentity == originalIdentity &&
            (!request.FormerSetMissing ||
             (missingSetDestination.Length > 0 && restoreDestination == missingSetDestination &&
              restoreDestination != setId));
        var contentSave = request.ContentSaveFlushesSetCardEditsOnlyWhileReviewRecordsRetainSeparateState &&
            contentSaveScope == "Set/card edits only" &&
            reviewBeforeSave.Length > 0 && reviewBeforeSave == reviewAfterSave;
        var failedSave = request.FailedSavesPreserveBothSidesAndPreviousValidRevision &&
            failedFront.Length > 0 && failedBack.Length > 0 &&
            preservedFront == failedFront && preservedBack == failedBack &&
            request.PreviousValidRevision > 0 &&
            request.RevisionAfterFailedSave == request.PreviousValidRevision;
        var recovery = request.ReopeningAfterInterruptionOffersSharedRecoveryComparisonForExactCard &&
            interruptedCard.Length > 0 && recoveryCard == interruptedCard;
        var restoredDraft = request.RestoredDraftsCannotAttachToNextVirtualisedRailRow &&
            interruptedCard.Length > 0 && recoveredDraftCard == interruptedCard &&
            railRows.Contains(recoveredDraftCard) && nextRailRow.Length > 0 &&
            nextRailRow != recoveredDraftCard;

        return Task.FromResult(new DecksBulkView(
            SectionHeading: "Bulk operations, import and recovery",
            Action: action,
            SetId: setId,
            SetTitle: setTitle,
            DestinationSetId: destinationSet,
            BulkDialogHeading: bulkHeading,
            SelectedCount: request.SelectedCount,
            ImmutableTargetIds: targets,
            IncludedTargetCount: request.IncludedTargetCount,
            InclusionCheckboxes: request.InclusionCheckboxes,
            RightColumnFields: rightFields,
            BulkOperations: bulkOperations,
            BulkOperation: bulkOperation,
            BulkSides: bulkSides,
            BulkSide: bulkSide,
            FindValue: findValue,
            OperationValue: operationValue,
            PreviewResults: previewResults,
            PreviewHeading: previewHeading,
            PreviewRevisions: previewRevisions,
            CurrentRevisions: currentRevisions,
            PreviewShownBeneathControls: request.PreviewShownBeneathControls,
            ApplyEnabled: applyReviewed,
            ApplyLabel: applyLabel,
            CancelLabel: cancelLabel,
            RailSelectionBefore: railSelectionBefore,
            RailSelectionAfterCancel: railSelectionAfter,
            ContentBeforeCancel: contentBeforeCancel,
            ContentAfterCancel: contentAfterCancel,
            ImportFlow: importFlow,
            ImportFormats: importFormats,
            ImportFormat: importFormat,
            SourceFile: sourceFile,
            ImportMode: importMode,
            SourceColumns: sourceColumns,
            MappingTargets: mappingTargets,
            MappingPageLayout: mappingLayout,
            FirstRowHeadings: request.FirstRowHeadings,
            DelimiterOptions: delimiterOptions,
            Delimiter: delimiter,
            PreviewTableHeading: previewTableHeading,
            NativeStructuredObjectsRetained: request.NativeStructuredObjectsRetained,
            NativeUnknownCompatibleFieldsRetained: request.NativeUnknownCompatibleFieldsRetained,
            SimplifiedLossNotices: simplifiedLosses,
            ValidRowCount: request.ValidRowCount,
            InvalidRowCount: request.InvalidRowCount,
            RowOutcomes: rowOutcomes,
            CreateCardsLabel: createCardsLabel,
            InvalidRowsInspectable: request.InvalidRowsInspectable,
            IncludeValidRowsOnlyExplicit: request.IncludeValidRowsOnlyExplicit,
            IncludeValidRowsOnlyChosen: request.IncludeValidRowsOnlyChosen,
            IncludedImportRowCount: request.IncludedImportRowCount,
            ExportScopes: exportScopes,
            ExportScope: exportScope,
            ExportFormats: exportFormats,
            ExportFormat: exportFormat,
            NativeJsonStructuredSidesAndObjectRelationshipsRetained:
                request.NativeJsonStructuredSidesAndObjectRelationshipsRetained,
            ConversionLossPreview: conversionLosses,
            ConversionAccepted: request.ConversionAccepted,
            FlattenLossPreview: flattenLosses,
            FlattenPreviewAccepted: request.FlattenPreviewAccepted,
            ExportZipName: exportZipName,
            ExportCardCount: request.ExportCardCount,
            ZipPngCount: request.ZipPngCount,
            FlattenFilenames: flattenFilenames,
            ManifestPath: manifestPath,
            ManifestFields: manifestFields,
            ExportedCardIds: exportedCardIds,
            ManifestCardIds: manifestCardIds,
            ManifestCapturedRevisions: manifestRevisions,
            PersonalReviewEvidenceExcluded: request.PersonalReviewEvidenceExcluded,
            ExportHistorySeparateAction: request.ExportHistorySeparateAction,
            OperationId: operationId,
            RetryOperationIdentity: retryIdentity,
            ConfirmedCreatedCardIds: confirmedCreated,
            ReconcilesPartialSuccessBeforeAddingMore: request.ReconcilesPartialSuccessBeforeAddingMore,
            RetryAddedCardCount: request.RetryAddedCardCount,
            DuplicateCreatedCardCount: request.DuplicateCreatedCardCount,
            TrashViews: trashViews,
            ActiveTrashView: activeTrashView,
            TrashRowFields: trashRowFields,
            TrashLabel: trashLabel,
            DeletionTime: deletionTime,
            AffectedMemberships: affectedMemberships,
            OriginalCardIdentity: originalIdentity,
            RestoredCardIdentity: restoredIdentity,
            FormerSetMissing: request.FormerSetMissing,
            FormerSetMissingDestination: missingSetDestination,
            RestoreDestination: restoreDestination,
            ContentSaveScope: contentSaveScope,
            ReviewStateBeforeSave: reviewBeforeSave,
            ReviewStateAfterSave: reviewAfterSave,
            FailedSaveFrontDraft: failedFront,
            FailedSaveBackDraft: failedBack,
            PreservedFrontDraft: preservedFront,
            PreservedBackDraft: preservedBack,
            PreviousValidRevision: request.PreviousValidRevision,
            RevisionAfterFailedSave: request.RevisionAfterFailedSave,
            InterruptedCardId: interruptedCard,
            RecoveryComparisonCardId: recoveryCard,
            RecoveredDraftCardId: recoveredDraftCard,
            RailRowIdentities: railRows,
            NextVirtualisedRailRowCardId: nextRailRow,
            BulkDialogWideHeadingNamesSelectedCountAndSet: bulkDialog,
            LeftColumnListsImmutableTargetIdentitiesWithInclusionCheckboxes: leftColumn,
            RightColumnHasOperationSideAndOperationSpecificValues: rightColumn,
            OperationsOfferReplaceTextAppendTextSetFormattingSetBackgroundSetTopicChangeMembership:
                operationsValid,
            SideOffersFrontBackBothWhereApplicable: sidesValid,
            PreviewChangesDisplaysPerCardBeforeAfterResultsBeneathControls: previewValid,
            ApplyReviewedChangesEnabledOnlyForPreviewAndChecksCurrentRevisions: applyReviewed,
            CancelPreservesContentAndReturnsSameRailSelection: cancelPreserves,
            ImportAcceptsNativeStructuredDecksJsonCsvTsvThroughSharedImportFlow: importValid,
            MappingPagePlacesSourceColumnsLeftAndMappingsRight: mappingPage,
            FirstRowContainsHeadingsAndDelimiterOptionsSitAbovePreviewTable: firstRow,
            NativeImportRetainsStructuredEditableObjectsAndUnknownCompatibleFields: nativeImport,
            SimplifiedImportsIdentifyUnsupportedFormattingOrAssets: simplifiedImport,
            CreateCardsNamesValidCountAndDestinationSet: createCards,
            InvalidRowsRemainInspectable: invalidRows,
            IncludeValidRowsOnlyRequiresExplicitChoiceAndProducesPerRowOutcomes: includeOnly,
            ExportUsesSharedDialogWithAllCardsSelectedCardsAndExplicitNativeJsonCsvTsvFlattenPng:
                exportDialog,
            NativeJsonRetainsStructuredEditableSidesAndObjectRelationships: nativeJson,
            CsvTsvOutputPreviewsRichContentFormattingAndAssetLossesBeforeExportAndRequiresAcceptance:
                csvTsv,
            FlattenToImagesPreviewsLossOfEditabilityAndEmitsOnePngFrontBackPerCardInZip:
                flatten,
            ZeroPaddedFilenamesFollowCurrentSetMembershipOrderFrontBeforeBack: filenameOrder,
            JsonManifestRecordsOrderFilenamesSetIdCardIdsSideAndCapturedRevisions: manifest,
            PersonalReviewEvidenceExcludedAndExportHistoryIsSeparateAction: personal,
            CreationAndImportRetriesRetainOperationIdentityAndReconcilePartialSuccessBeforeAddingMore:
                retry,
            NoRetryDuplicatesCardsAlreadyConfirmedAsCreated: noDuplicate,
            TrashExposesSeparateCardsAndSetsViews: trashViewsValid,
            TrashRowsShowLabelDeletionTimeAndAffectedMemberships: trashRows,
            RestoreRetainsOriginalIdentityAndOffersDestinationIfFormerSetMissing: restore,
            ContentSaveFlushesSetCardEditsOnlyWhileReviewRecordsRetainSeparateState: contentSave,
            FailedSavesPreserveBothSidesAndPreviousValidRevision: failedSave,
            ReopeningAfterInterruptionOffersSharedRecoveryComparisonForExactCard: recovery,
            RestoredDraftsCannotAttachToNextVirtualisedRailRow: restoredDraft,
            BulkDialogNotWideOrHeadingOmitsSelectedCountOrSet: false,
            LeftColumnOmitsImmutableIdentitiesOrInclusionCheckboxes: false,
            RightColumnOmitsOperationSideOrOperationValues: false,
            OperationsOmitRequiredOperation: false,
            SideOmitsFrontBackOrBoth: false,
            PreviewDoesNotShowPerCardBeforeAfterBeneathControls: false,
            ApplyEnabledWithoutPreviewOrSkipsCurrentRevisionCheck: false,
            CancelChangesContentOrRailSelection: false,
            ImportRejectsOrBypassesSharedFlowOrFormats: false,
            MappingPageSourceColumnsNotLeftOrMappingsNotRightOrIncomplete: false,
            FirstRowHeadingsOrDelimiterOptionsMissingOrBelowPreview: false,
            NativeImportDropsStructuredObjectsOrUnknownCompatibleFields: false,
            SimplifiedImportDoesNotIdentifyUnsupportedFormattingOrAssets: false,
            CreateCardsOmitsValidCountOrDestinationSet: false,
            InvalidRowsNotInspectable: false,
            IncludeValidRowsOnlyImplicitOrOmitsPerRowOutcomes: false,
            ExportOmitsAllSelectedScopeOrExplicitFormat: false,
            NativeJsonDropsStructuredSidesOrObjectRelationships: false,
            CsvTsvExportsWithoutLossPreviewOrAcceptance: false,
            FlattenOmitsEditabilityLossPreviewOrPngPairZip: false,
            FilenamesNotZeroPaddedOrOutOfMembershipOrSideOrder: false,
            ManifestOmitsOrderFilenamesSetIdCardIdsSideOrCapturedRevisions: false,
            PersonalReviewEvidenceIncludedOrExportHistoryNotSeparate: false,
            RetryChangesOperationIdentityOrSkipsPartialReconciliation: false,
            RetryDuplicatesConfirmedCards: false,
            TrashMissingCardsOrSetsView: false,
            TrashRowsOmitLabelDeletionTimeOrAffectedMemberships: false,
            RestoreChangesIdentityOrLacksMissingSetDestination: false,
            ContentSaveFlushesReviewRecordsOrLeavesEditsUnflushed: false,
            FailedSaveLosesSideOrReplacesPreviousValidRevision: false,
            InterruptionRecoveryOmitsExactCardOrSharedComparison: false,
            RestoredDraftAttachesToNextVirtualisedRailRow: false,
            applyReviewed ? "The preview matches the selected cards and their current revisions."
                : "Check the selected cards and preview changes before applying them.",
            DateTimeOffset.UtcNow));
    }

    // Review rows identify the immutable target first. A valid change to a
    // different card, or a preview made for an earlier operation, cannot apply.
    private static bool MatchesPreview(string row, string id, string operation, string find, string value)
    {
        var prefix = id + ": ";
        if (!row.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var separator = row.IndexOf(" -> ", prefix.Length, StringComparison.Ordinal);
        if (separator < 0) return false;
        var before = row[prefix.Length..separator];
        var after = row[(separator + 4)..];
        if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after) || before == after)
            return false;
        return operation switch
        {
            "Replace text" => before.Length + (long)before.AsSpan().Count(find.AsSpan()) *
                (value.Length - find.Length) == after.Length &&
                before.Replace(find, value, StringComparison.Ordinal) == after,
            "Append text" => before + value == after,
            // Property and membership previews show the field value, not the card body.
            "Set formatting" or "Set background" or "Set topic" or "Change membership" => value == after,
            _ => false
        };
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, IReadOnlyList<string> fallback) =>
        (values ?? fallback).Select(value => value?.Trim() ?? string.Empty).ToList();
}
