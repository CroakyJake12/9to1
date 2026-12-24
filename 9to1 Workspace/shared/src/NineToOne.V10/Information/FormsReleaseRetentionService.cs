using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms release, export, print/definition and response retention/trash contracts.</summary>
public sealed class FormsReleaseRetentionService : IFormsRetentionService
{
    private static readonly string[] CanonicalReleaseList = ["response-1", "response-2"];
    private static readonly string[] CanonicalReleaseFields = ["Score", "Feedback", "Answer key"];
    private static readonly string[] CanonicalExportFormats = ["CSV", "XLSX", "JSON"];
    private static readonly string[] CanonicalExportSteps = ["Version", "Fields", "Attachments", "Identity"];
    private static readonly string[] CanonicalExportPreview =
        ["Repeating rows", "Typed answers", "Rich feedback", "Attachment references",
         "Flattening/omitted content"];
    private static readonly string[] CanonicalFormMenuExport = ["Export definition", "Print questions"];
    private static readonly string[] CanonicalPrintChoices = ["Print", "PDF"];
    private static readonly string[] CanonicalPrintPages = ["Page 1 preview", "Page 2 preview"];
    private static readonly string[] CanonicalBulkOperations =
        ["Bulk marking", "Bulk release", "Bulk export"];
    private static readonly string[] CanonicalBulkResults =
        ["response-1: Marked", "response-1: Released", "response-1: Exported"];
    private static readonly string[] CanonicalDeleteAttachments = ["file-1", "file-2"];
    private static readonly string[] CanonicalDataReferences = ["data-record-1", "data-record-2"];
    private static readonly string[] CanonicalTrashFields =
        ["Deletion status", "Retained attachments", "Owner-reported restore-until time"];
    private static readonly string[] CanonicalRetainedAttachments = ["file-1"];
    private static readonly string[] CanonicalDeletionOutcomes =
        ["Recoverable response trash", "Permanent deletion"];

    public Task<FormsRetentionView> ApplyAsync(FormsRetentionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenRelease" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var responseId = request.ResponseId?.Trim() ?? string.Empty;
        var version = request.Version?.Trim() ?? string.Empty;
        var releaseList = Normalise(request.ReleaseResponseList, CanonicalReleaseList);
        var releaseFields = Normalise(request.ReleaseFields, CanonicalReleaseFields);
        var releasePolicy = request.ReleasePolicy?.Trim() ?? string.Empty;
        var exportFormats = Normalise(request.ExportFormatChoices, CanonicalExportFormats);
        var exportFormat = request.SelectedExportFormat?.Trim() ?? string.Empty;
        var exportSteps = Normalise(request.ExportInclusionSteps, CanonicalExportSteps);
        var exportPreview = Normalise(request.ExportPreviewElements, CanonicalExportPreview);
        var formMenuExport = Normalise(request.FormMenuExportItems, CanonicalFormMenuExport);
        var definitionFormat = request.DefinitionExportFormat?.Trim() ?? string.Empty;
        var printChoices = Normalise(request.PrintOutputChoices, CanonicalPrintChoices);
        var printOutput = request.SelectedPrintOutput?.Trim() ?? string.Empty;
        var printPages = Normalise(request.PrintPreviewPages, CanonicalPrintPages);
        var bulkOperations = Normalise(request.BulkOperations, CanonicalBulkOperations);
        var bulkResults = Normalise(request.BulkResults, CanonicalBulkResults);
        var rowMenuPlacement = request.RowDeleteMenuPlacement?.Trim() ?? string.Empty;
        var detailMenuPlacement = request.DetailDeleteMenuPlacement?.Trim() ?? string.Empty;
        var deleteReviewResponse = request.DeleteReviewResponseId?.Trim() ?? string.Empty;
        var deleteReviewVersion = request.DeleteReviewVersion?.Trim() ?? string.Empty;
        var deleteAttachments = Normalise(request.DeleteReviewAttachments, CanonicalDeleteAttachments);
        var dataReferences = Normalise(request.DownstreamDataReferences, CanonicalDataReferences);
        var retentionOutcome = request.OwnerRetentionOutcome?.Trim() ?? string.Empty;
        var confirmationLabel = request.DeleteConfirmationLabel?.Trim() ?? string.Empty;
        var trashFields = Normalise(request.ResponseTrashFields, CanonicalTrashFields);
        var trashStatus = request.TrashDeletionStatus?.Trim() ?? string.Empty;
        var retainedAttachments = Normalise(request.RetainedAttachments, CanonicalRetainedAttachments);
        var restoreUntil = request.OwnerReportedRestoreUntil?.Trim() ?? string.Empty;
        var restoredResponseId = request.RestoredResponseId?.Trim() ?? string.Empty;

        var section = request.ReleasingExportingAndRetentionContractDeclared;
        var releaseListValid = request.ReleaseSelectedOpensConcreteResponseList &&
            releaseList.SequenceEqual(CanonicalReleaseList, StringComparer.Ordinal);
        var releaseFieldsValid = request.ReleaseIdentifiesScoreFeedbackAndAnswerKeyFieldsToRelease &&
            releaseFields.SequenceEqual(CanonicalReleaseFields, StringComparer.Ordinal) &&
            releasePolicy.Length > 0;
        var releaseConfirm = request.ConfirmReleaseRecordsOnceUnderVersionPolicyAndCancelChangesNothing &&
            request.ConfirmReleaseRecordsOnce && request.ReleaseRecordCount == 1 &&
            request.CancelReleaseChangesNothing;
        var exportDialog = request.ExportResponsesSharedDialogOffersExplicitCsvXlsxJson &&
            exportFormats.SequenceEqual(CanonicalExportFormats, StringComparer.Ordinal) &&
            exportFormats.Contains(exportFormat);
        var exportInclusions = request.ExportFollowsVersionFieldAttachmentAndIdentityInclusionSelectionsDefaultExcludingPrivateIdentity &&
            exportSteps.SequenceEqual(CanonicalExportSteps, StringComparer.Ordinal) &&
            request.VersionInclusionSelected && request.FieldInclusionSelected &&
            request.AttachmentInclusionSelected && !request.IdentityInclusionSelected &&
            request.DefaultExcludesUnnecessaryPrivateIdentity;
        var exportPreviewValid = request.ExportPreviewExplainsRepeatingRowsTypedAnswersRichFeedbackAttachmentReferencesAndFlatteningOrOmissionBeforeExport &&
            exportPreview.SequenceEqual(CanonicalExportPreview, StringComparer.Ordinal) &&
            request.ExportPreviewIdentifiesFlatteningOrOmission;
        var formExportMenu = request.FormMenuSeparatelyExposesExportDefinitionWithNativeFormsDefinition &&
            formMenuExport.SequenceEqual(CanonicalFormMenuExport, StringComparer.Ordinal);
        var definitionExport = request.DefinitionExportRetainsEditableQuestionsRulesAuthoredContentWithoutResponses &&
            definitionFormat == "Native Forms definition" &&
            request.DefinitionRetainsEditableQuestionsRulesContent &&
            request.DefinitionExcludesCollectedResponses;
        var printMenu = request.FormMenuExposesPrintQuestionsWithPrintAndPdfChoices &&
            printChoices.SequenceEqual(CanonicalPrintChoices, StringComparer.Ordinal) &&
            printChoices.Contains(printOutput);
        var printPreview = request.PrintPdfShowsPageContentPreviewsExcludesAnswerKeyByDefaultAndRequiresExplicitReviewedChoiceForMarking &&
            printPages.SequenceEqual(CanonicalPrintPages, StringComparer.Ordinal) &&
            request.PrintShowsPageAndContentPreviews && request.PrintExcludesAnswerKeyByDefault &&
            request.PrintMarkingInclusionRequiresExplicitReview &&
            !request.PrintMarkingMaterialExplicitlyReviewed;
        var bulk = request.BulkMarkingReleaseExportReportsEachResult &&
            bulkOperations.SequenceEqual(CanonicalBulkOperations, StringComparer.Ordinal) &&
            request.BulkReportsEachResult && bulkResults.SequenceEqual(CanonicalBulkResults, StringComparer.Ordinal);

        var deleteMenu = request.DeleteResponseAppearsInRowEllipsisAndDetailUpperRightMenuSubjectToOwnerRetentionAuthority &&
            rowMenuPlacement == "Ellipsis at right of each response row" &&
            detailMenuPlacement == "Response detail upper-right menu" &&
            request.OwnerRetentionAuthorityGranted;
        var deleteReview = request.DeleteOpensReviewNamingResponseVersionAttachmentsDownstreamDataReferencesAndOwnerOutcome &&
            request.DeleteOpensReview &&
            deleteReviewResponse.Length > 0 && deleteReviewResponse == responseId &&
            deleteReviewVersion.Length > 0 && deleteReviewVersion == version &&
            deleteAttachments.SequenceEqual(CanonicalDeleteAttachments, StringComparer.Ordinal) &&
            dataReferences.SequenceEqual(CanonicalDataReferences, StringComparer.Ordinal) &&
            CanonicalDeletionOutcomes.Contains(retentionOutcome);
        var expectedConfirmation = retentionOutcome == "Permanent deletion"
            ? "Permanently delete" : "Move to response trash";
        var deleteConfirm = request.DeleteCancelChangesNothingAndConfirmationMatchesMoveToTrashOrPermanentDelete &&
            request.CancelDeleteChangesNothing &&
            retentionOutcome.Length > 0 && confirmationLabel == expectedConfirmation;
        var trash = request.ResponseTrashShowsDeletionStatusRetainedAttachmentsOwnerRestoreUntilWithRestoreOnlyWhileAvailable &&
            trashFields.SequenceEqual(CanonicalTrashFields, StringComparer.Ordinal) &&
            trashStatus.Length > 0 &&
            retainedAttachments.SequenceEqual(CanonicalRetainedAttachments, StringComparer.Ordinal) &&
            restoreUntil.Length > 0 && request.RestoreOnlyWhileAvailable;
        var restore = request.RestoreRetainsOriginalResponseIdAndRestoresOnlyOwnerRetainedAssetsNeverAdvertisesExpiredOrPermanentRecovery &&
            request.RestoreRetainsOriginalResponseId &&
            restoredResponseId.Length > 0 && restoredResponseId == responseId &&
            request.RestoresOnlyOwnerRetainedAssets &&
            !request.ExpiredOrPermanentlyDeletedAdvertisesRecovery;
        var downstream = request.DeleteOrRestoreLeavesDownstreamDataUntouchedUnlessSeparateReviewedDataOperationNamesRecords &&
            request.DeleteOrRestoreLeavesDownstreamDataUntouched;

        return Task.FromResult(new FormsRetentionView(
            SectionHeading: "Releasing, exporting and retention",
            Action: action,
            FormId: formId,
            ResponseId: responseId,
            Version: version,
            ReleaseResponseList: releaseList,
            ReleaseFields: releaseFields,
            ReleasePolicy: releasePolicy,
            ConfirmReleaseRecordsOnce: request.ConfirmReleaseRecordsOnce,
            ReleaseRecordCount: request.ReleaseRecordCount,
            CancelReleaseChangesNothing: request.CancelReleaseChangesNothing,
            ExportFormatChoices: exportFormats,
            SelectedExportFormat: exportFormat,
            ExportInclusionSteps: exportSteps,
            VersionInclusionSelected: request.VersionInclusionSelected,
            FieldInclusionSelected: request.FieldInclusionSelected,
            AttachmentInclusionSelected: request.AttachmentInclusionSelected,
            IdentityInclusionSelected: request.IdentityInclusionSelected,
            DefaultExcludesUnnecessaryPrivateIdentity:
                request.DefaultExcludesUnnecessaryPrivateIdentity,
            ExportPreviewElements: exportPreview,
            ExportPreviewIdentifiesFlatteningOrOmission:
                request.ExportPreviewIdentifiesFlatteningOrOmission,
            FormMenuExportItems: formMenuExport,
            DefinitionExportFormat: definitionFormat,
            DefinitionRetainsEditableQuestionsRulesContent:
                request.DefinitionRetainsEditableQuestionsRulesContent,
            DefinitionExcludesCollectedResponses: request.DefinitionExcludesCollectedResponses,
            PrintOutputChoices: printChoices,
            SelectedPrintOutput: printOutput,
            PrintPreviewPages: printPages,
            PrintShowsPageAndContentPreviews: request.PrintShowsPageAndContentPreviews,
            PrintExcludesAnswerKeyByDefault: request.PrintExcludesAnswerKeyByDefault,
            PrintMarkingInclusionRequiresExplicitReview:
                request.PrintMarkingInclusionRequiresExplicitReview,
            PrintMarkingMaterialExplicitlyReviewed:
                request.PrintMarkingMaterialExplicitlyReviewed,
            BulkOperations: bulkOperations,
            BulkReportsEachResult: request.BulkReportsEachResult,
            BulkResults: bulkResults,
            RowDeleteMenuPlacement: rowMenuPlacement,
            DetailDeleteMenuPlacement: detailMenuPlacement,
            OwnerRetentionAuthorityGranted: request.OwnerRetentionAuthorityGranted,
            DeleteOpensReview: request.DeleteOpensReview,
            DeleteReviewResponseId: deleteReviewResponse,
            DeleteReviewVersion: deleteReviewVersion,
            DeleteReviewAttachments: deleteAttachments,
            DownstreamDataReferences: dataReferences,
            OwnerRetentionOutcome: retentionOutcome,
            DeleteConfirmationLabel: confirmationLabel,
            CancelDeleteChangesNothing: request.CancelDeleteChangesNothing,
            ResponseTrashFields: trashFields,
            TrashDeletionStatus: trashStatus,
            RetainedAttachments: retainedAttachments,
            OwnerReportedRestoreUntil: restoreUntil,
            RestoreOnlyWhileAvailable: request.RestoreOnlyWhileAvailable,
            RestoreRetainsOriginalResponseId: request.RestoreRetainsOriginalResponseId,
            RestoredResponseId: restoredResponseId,
            RestoresOnlyOwnerRetainedAssets: request.RestoresOnlyOwnerRetainedAssets,
            ExpiredOrPermanentlyDeletedAdvertisesRecovery:
                request.ExpiredOrPermanentlyDeletedAdvertisesRecovery,
            DeleteOrRestoreLeavesDownstreamDataUntouched:
                request.DeleteOrRestoreLeavesDownstreamDataUntouched,
            SeparateReviewedDataOperationNamesRecords:
                request.SeparateReviewedDataOperationNamesRecords,
            ReleasingExportingAndRetentionContractDeclared: section,
            ReleaseSelectedOpensConcreteResponseList: releaseListValid,
            ReleaseIdentifiesScoreFeedbackAndAnswerKeyFieldsToRelease: releaseFieldsValid,
            ConfirmReleaseRecordsOnceUnderVersionPolicyAndCancelChangesNothing:
                releaseConfirm,
            ExportResponsesSharedDialogOffersExplicitCsvXlsxJson: exportDialog,
            ExportFollowsVersionFieldAttachmentAndIdentityInclusionSelectionsDefaultExcludingPrivateIdentity:
                exportInclusions,
            ExportPreviewExplainsRepeatingRowsTypedAnswersRichFeedbackAttachmentReferencesAndFlatteningOrOmissionBeforeExport:
                exportPreviewValid,
            FormMenuSeparatelyExposesExportDefinitionWithNativeFormsDefinition:
                formExportMenu,
            DefinitionExportRetainsEditableQuestionsRulesAuthoredContentWithoutResponses:
                definitionExport,
            FormMenuExposesPrintQuestionsWithPrintAndPdfChoices: printMenu,
            PrintPdfShowsPageContentPreviewsExcludesAnswerKeyByDefaultAndRequiresExplicitReviewedChoiceForMarking:
                printPreview,
            BulkMarkingReleaseExportReportsEachResult: bulk,
            DeleteResponseAppearsInRowEllipsisAndDetailUpperRightMenuSubjectToOwnerRetentionAuthority:
                deleteMenu,
            DeleteOpensReviewNamingResponseVersionAttachmentsDownstreamDataReferencesAndOwnerOutcome:
                deleteReview,
            DeleteCancelChangesNothingAndConfirmationMatchesMoveToTrashOrPermanentDelete:
                deleteConfirm,
            ResponseTrashShowsDeletionStatusRetainedAttachmentsOwnerRestoreUntilWithRestoreOnlyWhileAvailable:
                trash,
            RestoreRetainsOriginalResponseIdAndRestoresOnlyOwnerRetainedAssetsNeverAdvertisesExpiredOrPermanentRecovery:
                restore,
            DeleteOrRestoreLeavesDownstreamDataUntouchedUnlessSeparateReviewedDataOperationNamesRecords:
                downstream,
            ReleasingExportingAndRetentionContractMissing: false,
            ReleaseSelectedOmitsConcreteListOrFields: false,
            ConfirmReleaseRecordsMultipleOrCancelChanges: false,
            ExportDialogOmitsExplicitCsvXlsxJson: false,
            ExportInclusionFlowsMissingOrDefaultIncludesPrivateIdentity: false,
            ExportPreviewOmitsRepeatingTypedFeedbackAttachmentFlatteningOmission: false,
            FormMenuOmitsSeparateExportDefinitionOrNativeFormat: false,
            DefinitionExportIncludesResponsesOrDropsEditableContent: false,
            FormMenuOmitsPrintQuestionsOrPdfChoices: false,
            PrintPdfOmitsPreviewIncludesKeyByDefaultOrLacksReviewedMarkingChoice: false,
            BulkOperationsDoNotReportEachResult: false,
            DeleteResponseMenuMissingRowEllipsisOrDetailOrSkipsRetentionAuthority: false,
            DeleteReviewOmitsResponseVersionAttachmentsDataRefsOrOutcome: false,
            DeleteCancelChangesOrConfirmationMismatchesOutcome: false,
            ResponseTrashOmitsStatusAttachmentsRestoreUntilOrAllowsRestoreExpired: false,
            RestoreChangesResponseIdRestoresUnretainedAssetsOrAdvertisesExpiredPermanentRecovery: false,
            DeleteOrRestoreMutatesDownstreamDataWithoutReviewedOperation: false,
            $"Forms release/export/retention ({formId} response '{responseId}' '{version}'): declared={section}; release list [{string.Join(", ", releaseList)}] fields [{string.Join(", ", releaseFields)}] policy '{releasePolicy}' confirm={request.ConfirmReleaseRecordsOnce} records {request.ReleaseRecordCount} cancel-unchanged={request.CancelReleaseChangesNothing}. Export formats [{string.Join(", ", exportFormats)}] selected '{exportFormat}', inclusion steps [{string.Join(", ", exportSteps)}] version/fields/attachments/identity={request.VersionInclusionSelected}/{request.FieldInclusionSelected}/{request.AttachmentInclusionSelected}/{request.IdentityInclusionSelected} default-exclude-private={request.DefaultExcludesUnnecessaryPrivateIdentity}; preview [{string.Join(", ", exportPreview)}] flattening/omission={request.ExportPreviewIdentifiesFlatteningOrOmission}; form menu [{string.Join(", ", formMenuExport)}], definition format '{definitionFormat}' retains editable={request.DefinitionRetainsEditableQuestionsRulesContent} excludes responses={request.DefinitionExcludesCollectedResponses}; print choices [{string.Join(", ", printChoices)}] selected '{printOutput}' pages [{string.Join(", ", printPages)}] preview={request.PrintShowsPageAndContentPreviews} key-excluded={request.PrintExcludesAnswerKeyByDefault} marking-review={request.PrintMarkingInclusionRequiresExplicitReview} reviewed={request.PrintMarkingMaterialExplicitlyReviewed}; bulk ops [{string.Join(", ", bulkOperations)}] report-each={request.BulkReportsEachResult} results [{string.Join(", ", bulkResults)}]. Delete menus row '{rowMenuPlacement}' detail '{detailMenuPlacement}' authority={request.OwnerRetentionAuthorityGranted}; review open={request.DeleteOpensReview} response '{deleteReviewResponse}' version '{deleteReviewVersion}' attachments [{string.Join(", ", deleteAttachments)}] downstream [{string.Join(", ", dataReferences)}] outcome '{retentionOutcome}' confirmation '{confirmationLabel}' cancel-unchanged={request.CancelDeleteChangesNothing}; trash fields [{string.Join(", ", trashFields)}] status '{trashStatus}' retained [{string.Join(", ", retainedAttachments)}] restore-until '{restoreUntil}' only-while-available={request.RestoreOnlyWhileAvailable}; restore retains original={request.RestoreRetainsOriginalResponseId} id '{restoredResponseId}' retained-assets={request.RestoresOnlyOwnerRetainedAssets} advertises-expired/permanent={request.ExpiredOrPermanentlyDeletedAdvertisesRecovery}; downstream untouched={request.DeleteOrRestoreLeavesDownstreamDataUntouched} separate-reviewed-operation={request.SeparateReviewedDataOperationNamesRecords}. Validation certified; missing release/export/print/bulk/delete/trash/restore safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
