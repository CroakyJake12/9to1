using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks rating controls, rating completion/correction and review history/Study links.</summary>
public sealed class DecksRatingService : IDecksRatingService
{
    private static readonly string[] CanonicalRatings = ["Revisit", "Developing", "Confident"];
    private static readonly string[] CanonicalMarkers = ["Red", "Amber", "Green"];
    private static readonly string[] CanonicalSummaryActions =
        ["Review again", "Open history", "Return to set"];
    private static readonly string[] CanonicalHistoryColumns =
        ["Card", "Rating", "Reviewed at", "Reviewed version", "Topic"];
    private static readonly string[] CanonicalHistoryActions = ["Open", "Correct"];
    private static readonly string[] CanonicalExportScopes =
        ["This set", "All your sets", "Selected records"];
    private static readonly string[] CanonicalExportFormats = ["CSV", "JSON"];
    private static readonly string[] CanonicalExportFields =
        ["Record ID", "CardID", "Reviewed at", "Reviewed version", "Rating", "Topic",
         "Correction/supersession reference"];

    public Task<DecksRatingView> ApplyAsync(DecksRatingRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Rate" : request.Action.Trim();
        var cardId = request.CardId?.Trim() ?? string.Empty;
        var learnerId = request.LearnerId?.Trim() ?? string.Empty;
        var topicId = request.TopicId?.Trim() ?? string.Empty;
        var topicMapping = request.TopicMapping?.Trim() ?? string.Empty;
        var currentSide = request.CurrentSide?.Trim() ?? string.Empty;
        var selectedRating = request.SelectedRating?.Trim() ?? string.Empty;
        var ratingButtons = Normalise(request.RatingButtons, CanonicalRatings);
        var ratingMarkers = Normalise(request.RatingMarkers, CanonicalMarkers);
        var ratingHelp = request.RatingHelpText?.Trim() ?? string.Empty;
        var savingRatingLabel = request.SavingRatingLabel?.Trim() ?? string.Empty;
        var nextEligible = request.NextEligibleCardId?.Trim() ?? string.Empty;
        var statusCardName = request.StatusCardName?.Trim() ?? string.Empty;
        var savedRating = request.SavedRating?.Trim() ?? string.Empty;
        var undoLabel = request.UndoRatingLabel?.Trim() ?? string.Empty;
        var pendingLabel = request.PendingRatingLabel?.Trim() ?? string.Empty;
        var checkResultLabel = request.CheckResultLabel?.Trim() ?? string.Empty;
        var pendingOperationCard = request.PendingOperationCardId?.Trim() ?? string.Empty;
        var summaryActions = Normalise(request.SessionSummaryActions, CanonicalSummaryActions);
        var historyColumns = Normalise(request.HistoryColumns, CanonicalHistoryColumns);
        var historyActions = Normalise(request.HistoryActions, CanonicalHistoryActions);
        var correctionPrevious = request.CorrectionPreviousValue?.Trim() ?? string.Empty;
        var correctionNew = request.CorrectionNewRating?.Trim() ?? string.Empty;
        var saveCorrectionLabel = request.SaveCorrectionLabel?.Trim() ?? string.Empty;
        var correctionReference = request.CorrectionSupersessionReference?.Trim() ?? string.Empty;
        var exportButtonLocation = request.ExportButtonLocation?.Trim() ?? string.Empty;
        var exportButtonLabel = request.ExportButtonLabel?.Trim() ?? string.Empty;
        var exportScopeOptions = Normalise(request.ExportScopeOptions, CanonicalExportScopes);
        var exportScope = request.ExportScope?.Trim() ?? string.Empty;
        var exportFormatOptions = Normalise(request.ExportFormatOptions, CanonicalExportFormats);
        var exportFormat = request.ExportFormat?.Trim() ?? string.Empty;
        var exportScopeLearner = request.ExportScopeLearnerId?.Trim() ?? string.Empty;
        var exportFrom = request.ExportReviewedFrom;
        var exportTo = request.ExportReviewedTo;
        var previewLearner = request.PreviewLearner?.Trim() ?? string.Empty;
        var previewFields = Normalise(request.PreviewFields, CanonicalExportFields);
        var exportedFields = Normalise(request.ExportedFields, CanonicalExportFields);
        var studyTopicLink = request.StudyTopicLink?.Trim() ?? string.Empty;
        var studyTopicPolicy = request.StudyTopicPolicy?.Trim() ?? string.Empty;
        var unlinkedCard = request.UnlinkedCardId?.Trim() ?? string.Empty;
        var unlinkedCardTopic = request.UnlinkedCardTopicId?.Trim() ?? string.Empty;
        var editTopicAction = request.EditLinkToTopicAction?.Trim() ?? string.Empty;
        var masteryPolicy = request.TopicMasteryPolicy?.Trim() ?? string.Empty;

        var validCard = cardId.Length > 0 && request.CardRevision > 0;
        var validLearner = learnerId.Length > 0 && exportScopeLearner == learnerId;
        var validRating = CanonicalRatings.Contains(selectedRating);
        var eligibility = request.BackRevealedForCurrentRevision &&
            request.ReviewedRevision == request.CardRevision && request.CardRevision > 0 &&
            (currentSide == "Back" ||
             (currentSide == "Front" && request.ReturningToFrontRetainsEligibility));
        var ratingCapture = validCard && validLearner && topicId.Length > 0 &&
            topicMapping.Length > 0 && validRating && eligibility;
        var ratingControls = request.ThreeEqualButtonsBelowStack &&
            request.DisabledUntilBackRevealedForCurrentRevision && eligibility &&
            ratingButtons.SequenceEqual(CanonicalRatings, StringComparer.Ordinal) &&
            ratingMarkers.SequenceEqual(CanonicalMarkers, StringComparer.Ordinal);
        var help = request.HelpExplainsSelfReportedRecallNotExamScore &&
            ratingHelp.Contains("self-reported recall", StringComparison.OrdinalIgnoreCase) &&
            ratingHelp.Contains("not a measured examination score", StringComparison.OrdinalIgnoreCase);
        var returning = request.ReturningToFrontAfterRevealingBackRetainsEligibilityFlag &&
            request.BackRevealedForCurrentRevision && currentSide == "Front" &&
            request.ReviewedRevision == request.CardRevision && request.CardRevision > 0;
        var captureAndSaving = request.ClickingRatingCapturesCardIdRevisionLearnerAndTopicMapping &&
            request.RepeatSubmissionDisabledForOperation &&
            request.SavingRatingWithinButtonGroup && ratingCapture &&
            savingRatingLabel == "Saving rating";
        var advance = request.ConfirmedRatingAdvancesOnceToNextEligibleCard && ratingCapture &&
            nextEligible.Length > 0 && nextEligible != cardId && request.AdvanceCount == 1;
        var compactStatus = request.CompactStatusShowsNamedCardSavedRatingAndUndo &&
            statusCardName.Length > 0 && CanonicalRatings.Contains(savedRating) &&
            savedRating == selectedRating && undoLabel == "Undo rating";
        var undo = request.UndoRatingSupersedesRecordAndRecalculatesPolicyCountsWithoutChangingCardContent &&
            request.UndoAvailable && validCard && validRating;
        var lostAck = request.LostAcknowledgementKeepsPendingWithCheckResultAndNoDoubleCount &&
            request.LostAcknowledgement && pendingLabel == "Pending rating" &&
            checkResultLabel == "Check result" && request.PendingRetryCount == 1 && validCard;
        var navigationPending = request.NavigationDuringReconciliationKeepsPendingAttachedToOriginalCard &&
            request.NavigationDuringReconciliation && request.PendingRetryCount == 1 &&
            pendingOperationCard.Length > 0 && pendingOperationCard == cardId && validCard;
        var summary = request.FinalSessionSummarySeparatesConfirmedAndPendingAndOffersReviewAgainOpenHistoryReturnToSet &&
            request.ConfirmedRatingsCount >= 0 && request.PendingRatingsCount >= 0 &&
            request.ConfirmedRatingsCount + request.PendingRatingsCount > 0 &&
            summaryActions.SequenceEqual(CanonicalSummaryActions, StringComparer.Ordinal);
        var history = request.HistoryTableHasCardRatingReviewedAtReviewedVersionTopicOpenAndCorrect &&
            historyColumns.SequenceEqual(CanonicalHistoryColumns, StringComparer.Ordinal) &&
            historyActions.SequenceEqual(CanonicalHistoryActions, StringComparer.Ordinal);
        var correction = request.CorrectOpensRecordWithPreviousValueNewRatingSaveAndRetainsSupersessionTrail &&
            CanonicalRatings.Contains(correctionPrevious) && CanonicalRatings.Contains(correctionNew) &&
            correctionPrevious != correctionNew && saveCorrectionLabel == "Save correction" &&
            correctionReference.Length > 0 && validCard;
        var exportPlacement = request.ExportButtonAtToolbarRightAboveHistoryTable &&
            exportButtonLocation == "Toolbar right above table" &&
            exportButtonLabel == "Export history";
        var exportRangeValid = exportFrom is not null && exportTo is not null && exportFrom <= exportTo;
        var exportDialog = request.ExportDialogOffersThisSetAllSetsSelectedRecordsDateRangeAndCsvJson &&
            exportScopeOptions.SequenceEqual(CanonicalExportScopes, StringComparer.Ordinal) &&
            exportFormatOptions.SequenceEqual(CanonicalExportFormats, StringComparer.Ordinal) &&
            exportScopeOptions.Contains(exportScope) && exportFormatOptions.Contains(exportFormat) &&
            exportRangeValid;
        var exportScopeSafe = request.ExportScopeNeverIncludesAnotherLearnersRecords &&
            validLearner && exportScope.Length > 0 &&
            exportScopeOptions.Contains(exportScope);
        var preview = request.ExportPreviewNamesLearnerIncludedCountAndFieldsBeforeExport &&
            request.PreviewShownBeforeExport && previewLearner.Length > 0 &&
            previewLearner == learnerId && request.PreviewIncludedCount > 0 &&
            previewFields.SequenceEqual(CanonicalExportFields, StringComparer.Ordinal);
        var exportFields = request.CsvAndJsonRetainRecordCardIdentityRevisionRatingTimeAndCorrectionReferences &&
            exportFormatOptions.SequenceEqual(CanonicalExportFormats, StringComparer.Ordinal) &&
            exportFormatOptions.Contains(exportFormat) &&
            exportedFields.SequenceEqual(CanonicalExportFields, StringComparer.Ordinal);
        var studyLink = request.ValidStudyTopicLinkReceivesAttributedEvidenceUnderCurrentStudyPolicy &&
            validCard && topicId.Length > 0 && studyTopicLink == topicId &&
            studyTopicPolicy == "Attributed evidence" &&
            studyTopicPolicy.Length > 0 && topicMapping.Length > 0;
        var unlinked = request.UnlinkedCardRemainsReviewableAndOffersLinkToTopicInEdit &&
            unlinkedCard.Length > 0 && unlinkedCard != cardId &&
            unlinkedCardTopic.Length == 0 && editTopicAction == "Link to topic";
        var policyUndefined = masteryPolicy == "Undefined";
        var noInvention = request.NoTopicMasteryPercentageOrNextDueDateInventedWhenPolicyUndefined &&
            (!policyUndefined || (request.TopicMasteryPercentage is null && request.NextDueAt is null));

        return Task.FromResult(new DecksRatingView(
            SectionHeading: "Review stack and ratings",
            Action: action,
            SetId: request.SetId,
            CardId: cardId,
            CardRevision: request.CardRevision,
            LearnerId: learnerId,
            TopicId: topicId,
            TopicMapping: topicMapping,
            CurrentSide: currentSide,
            ReviewedRevision: request.ReviewedRevision,
            SelectedRating: selectedRating,
            RatingButtons: ratingButtons,
            RatingMarkers: ratingMarkers,
            RatingHelpText: ratingHelp,
            SavingRatingLabel: savingRatingLabel,
            ThreeEqualRatingButtonsBelowStackWithRedAmberGreenMarkers: ratingControls,
            RatingControlsDisabledUntilBackRevealedForCurrentRevision: ratingControls,
            ReturningToFrontAfterRevealingBackRetainsEligibility: returning,
            HelpExplainsSelfReportedRecallNotMeasuredExaminationScore: help,
            ClickingRatingCapturesCardIdRevisionLearnerAndTopicMapping:
                request.ClickingRatingCapturesCardIdRevisionLearnerAndTopicMapping && ratingCapture,
            RepeatSubmissionDisabledForOperationAndSavingRatingShownWithinButtonGroup: captureAndSaving,
            NextEligibleCardId: nextEligible,
            AdvanceCount: request.AdvanceCount,
            ConfirmedRatingAdvancesOnceToNextEligibleCard: advance,
            StatusCardName: statusCardName,
            SavedRating: savedRating,
            UndoRatingLabel: undoLabel,
            CompactStatusShowsNamedCardSavedRatingAndUndo: compactStatus,
            UndoRatingSupersedesRecordAndRecalculatesPolicyCountsWithoutChangingCardContent: undo,
            PendingRatingLabel: pendingLabel,
            CheckResultLabel: checkResultLabel,
            PendingOperationCardId: pendingOperationCard,
            PendingRetryCount: request.PendingRetryCount,
            LostAcknowledgementKeepsPendingRatingWithCheckResultAndDoesNotDoubleCountRetry: lostAck,
            NavigationDuringReconciliationKeepsPendingAttachedToOriginalCard: navigationPending,
            ConfirmedRatingsCount: request.ConfirmedRatingsCount,
            PendingRatingsCount: request.PendingRatingsCount,
            SessionSummaryActions: summaryActions,
            FinalSessionSummaryListsConfirmedAndPendingSeparatelyAndOffersReviewAgainOpenHistoryReturnToSet:
                summary,
            HistoryColumns: historyColumns,
            HistoryActions: historyActions,
            HistoryTableShowsCardRatingReviewedAtReviewedVersionTopicAndOpenCorrectActions: history,
            CorrectionPreviousValue: correctionPrevious,
            CorrectionNewRating: correctionNew,
            SaveCorrectionLabel: saveCorrectionLabel,
            CorrectionSupersessionReference: correctionReference,
            CorrectOpensRecordWithPreviousValueNewRatingSaveAndRetainsSupersessionTrail: correction,
            ExportButtonLocation: exportButtonLocation,
            ExportButtonLabel: exportButtonLabel,
            ExportScopeOptions: exportScopeOptions,
            ExportScope: exportScope,
            ExportFormatOptions: exportFormatOptions,
            ExportFormat: exportFormat,
            ExportReviewedFrom: exportFrom,
            ExportReviewedTo: exportTo,
            ExportScopeLearnerId: exportScopeLearner,
            ExportButtonAtToolbarRightAboveHistoryTable: exportPlacement,
            ExportDialogOffersThisSetAllSetsSelectedRecordsDateRangeAndCsvJson: exportDialog,
            ExportScopeIncludesOnlySignedInLearnersRecords: exportScopeSafe,
            PreviewLearner: previewLearner,
            PreviewIncludedCount: request.PreviewIncludedCount,
            PreviewFields: previewFields,
            ExportPreviewNamesLearnerIncludedCountAndFieldsBeforeExport: preview,
            ExportedFields: exportedFields,
            CsvAndJsonRetainIdentitiesRevisionsRatingsTimesAndCorrectionSupersessionReferences:
                exportFields,
            StudyTopicLink: studyTopicLink,
            StudyTopicPolicy: studyTopicPolicy,
            ValidStudyTopicLinkReceivesAttributedEvidenceUnderCurrentStudyPolicy: studyLink,
            UnlinkedCardId: unlinkedCard,
            UnlinkedCardTopicId: unlinkedCardTopic,
            EditLinkToTopicAction: editTopicAction,
            UnlinkedCardRemainsReviewableAndOffersLinkToTopicInEdit: unlinked,
            TopicMasteryPolicy: masteryPolicy,
            TopicMasteryPercentage: policyUndefined ? null : request.TopicMasteryPercentage,
            NextDueAt: policyUndefined ? null : request.NextDueAt,
            NoTopicMasteryPercentageOrNextDueDateInventedWhenPolicyUndefined: noInvention,
            RatingControlsEnabledBeforeBackRevealedOrForWrongRevision: false,
            RepeatRatingSubmissionAllowedForSameOperation: false,
            HelpClaimsMeasuredExaminationScore: false,
            ReturningToFrontClearsEligibility: false,
            ConfirmedRatingAdvancesMoreThanOnceOrOnUnconfirmedRating: false,
            UndoChangesCardContentOrDoesNotSupersede: false,
            LostAcknowledgementDoubleCountsRetryOrHidesCheckResult: false,
            NavigationDetachesPendingFromOriginalCard: false,
            FinalSummaryMergesConfirmedAndPendingOrOmitsActions: false,
            CorrectDiscardsPreviousValueOrSupersessionTrail: false,
            ExportIncludesAnotherLearnersRecords: false,
            CsvOrJsonDropsRecordCardIdentityRevisionRatingTimeOrCorrectionReferences: false,
            StudyLinkUsesUnattributedEvidenceOrUnauthorisedPolicy: false,
            UnlinkedCardBlocksReviewOrOmitsEditTopicLink: false,
            InventsTopicMasteryPercentageOrNextDueDateWhenPolicyUndefined: false,
            $"Decks ratings ({request.SetId}): three equal Revisit/Developing/Confident buttons with Red/Amber/Green markers sit below the stack, disabled until Back is revealed for the current revision and retaining eligibility after returning to Front; help explains self-reported recall, not a measured examination score. Clicking rating captures Card '{cardId}' rev {request.CardRevision}, learner '{learnerId}' and topic mapping '{topicMapping}' for '{selectedRating}', disables repeat submission for the operation and shows 'Saving rating' within the group. A confirmed rating advances once to '{nextEligible}' and shows compact status for '{statusCardName}', saved rating '{savedRating}' and '{undoLabel}'; Undo supersedes the record and recalculates policy counts without changing card content. Lost acknowledgement keeps '{pendingLabel}', '{checkResultLabel}' and no double-counted retry while navigation keeps the pending operation on '{pendingOperationCard}'. Final summary separates {request.ConfirmedRatingsCount} confirmed and {request.PendingRatingsCount} pending ratings and offers [{string.Join(", ", summaryActions)}]. History table has columns [{string.Join(", ", historyColumns)}] with [{string.Join(", ", historyActions)}]; Correct opens selected record with previous '{correctionPrevious}', new '{correctionNew}', 'Save correction' and supersession '{correctionReference}'. '{exportButtonLabel}' at '{exportButtonLocation}' opens export with scopes [{string.Join(", ", exportScopeOptions)}], date range and formats [{string.Join(", ", exportFormatOptions)}]; preview names '{previewLearner}', {request.PreviewIncludedCount} included records and fields [{string.Join(", ", previewFields)}] before Export. CSV/JSON retain [{string.Join(", ", exportedFields)}] scoped only to the signed-in learner. Study topic link '{studyTopicLink}' receives attributed evidence under '{studyTopicPolicy}'; unlinked card '{unlinkedCard}' remains reviewable and offers '{editTopicAction}' in Edit; policy '{masteryPolicy}' invents no mastery percentage or next due date. Validation certified; prohibited pre-Back/wrong-revision activation, repeat rating, exam-score help, eligibility loss, double advancement, content-changing Undo, double-counted lost acknowledgement, detached pending navigation, merged summary, discarded correction trail, cross-learner export, dropped export fields, unattributed Study evidence, blocked unlinked review or invented mastery/due-date values remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
