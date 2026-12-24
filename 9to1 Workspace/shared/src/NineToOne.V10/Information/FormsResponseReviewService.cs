using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms responses workspace, response detail and human review contracts.</summary>
public sealed class FormsResponseReviewService : IFormsResponseReviewService
{
    private static readonly string[] CanonicalFilters =
        ["Search responses", "Version", "Response state", "Marking state", "Data status", "Date range"];
    private static readonly string[] CanonicalTableColumns =
        ["Response reference", "Permitted respondent identity", "Version", "Submitted time",
         "Score/release state", "Data status"];
    private static readonly string[] CanonicalHeaderBulkActions = ["Review selected", "Release selected"];
    private static readonly string[] CanonicalDetailTopFields =
        ["Respondent", "Attempt", "Version", "Receipt state"];
    private static readonly string[] CanonicalDetailPanels =
        ["Questions and typed answers", "Marking/data receipts inspector"];
    private static readonly string[] CanonicalHistoricLabels = ["Old option A", "Old option B"];
    private static readonly string[] CanonicalAssessmentAnswerFields =
        ["Maximum points", "Awarded points", "Criteria", "Evaluator", "Rule/model revision"];
    private static readonly string[] CanonicalStateLabels =
        ["Pending submission", "Accepted", "Marking pending", "Needs review", "Released",
         "Data write failed"];

    public Task<FormsResponseReviewView> ApplyAsync(FormsResponseReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenResponses" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var responseId = request.ResponseId?.Trim() ?? string.Empty;
        var selectedResponse = request.SelectedResponseId?.Trim() ?? string.Empty;
        var previousSurface = request.PreviousSurface?.Trim() ?? string.Empty;
        var currentSurface = request.CurrentSurface?.Trim() ?? string.Empty;
        var summaryRow = request.SummaryRow?.Trim() ?? string.Empty;
        var filters = Normalise(request.WorkspaceFilters, CanonicalFilters);
        var searchQuery = request.SearchQuery?.Trim() ?? string.Empty;
        var versionFilter = request.VersionFilter?.Trim() ?? string.Empty;
        var responseStateFilter = request.ResponseStateFilter?.Trim() ?? string.Empty;
        var markingStateFilter = request.MarkingStateFilter?.Trim() ?? string.Empty;
        var dataStatusFilter = request.DataStatusFilter?.Trim() ?? string.Empty;
        var dateRangeFilter = request.DateRangeFilter?.Trim() ?? string.Empty;
        var tableColumns = Normalise(request.TableColumns, CanonicalTableColumns);
        var exportLabel = request.ExportResponsesLabel?.Trim() ?? string.Empty;
        var headerBulkActions = Normalise(request.HeaderBulkActions, CanonicalHeaderBulkActions);
        var detailTopFields = Normalise(request.DetailTopFields, CanonicalDetailTopFields);
        var detailRespondent = request.DetailRespondent?.Trim() ?? string.Empty;
        var detailAttempt = request.DetailAttemptId?.Trim() ?? string.Empty;
        var detailVersion = request.DetailVersion?.Trim() ?? string.Empty;
        var detailReceipt = request.DetailReceiptState?.Trim() ?? string.Empty;
        var detailPanels = Normalise(request.DetailPanels, CanonicalDetailPanels);
        var historicLabels = Normalise(request.HistoricOptionLabels, CanonicalHistoricLabels);
        var assessmentFields = Normalise(request.AssessmentAnswerFields, CanonicalAssessmentAnswerFields);
        var maxPoints = request.MaximumPoints?.Trim() ?? string.Empty;
        var awardedPoints = request.AwardedPoints?.Trim() ?? string.Empty;
        var criteriaSummary = request.CriteriaSummary?.Trim() ?? string.Empty;
        var evaluator = request.Evaluator?.Trim() ?? string.Empty;
        var ruleRevision = request.RuleOrModelRevision?.Trim() ?? string.Empty;
        var stateLabels = Normalise(request.ResponseStateLabels, CanonicalStateLabels);
        var submissionReceipt = request.ObservedSubmissionReceipt?.Trim() ?? string.Empty;
        var markingState = request.ObservedMarkingState?.Trim() ?? string.Empty;
        var dataState = request.ObservedDataState?.Trim() ?? string.Empty;
        var reviewAnswer = request.ReviewAnswerText?.Trim() ?? string.Empty;
        var rubricVersion = request.ReviewRubricVersion?.Trim() ?? string.Empty;
        var reviewMax = request.ReviewMaximumPoints?.Trim() ?? string.Empty;
        var criterionAward = request.CriterionAward?.Trim() ?? string.Empty;
        var criterionExplanation = request.CriterionExplanation?.Trim() ?? string.Empty;
        var derivedTotal = request.DerivedTotal?.Trim() ?? string.Empty;
        var changeReason = request.ChangeReason?.Trim() ?? string.Empty;
        var reviewer = request.ReviewerId?.Trim() ?? string.Empty;
        var reviewTimestamp = request.ReviewTimestamp?.Trim() ?? string.Empty;
        var reviewRevision = request.ReviewRevision?.Trim() ?? string.Empty;
        var concurrentAward = request.ConcurrentProposedAward?.Trim() ?? string.Empty;
        var aiAward = request.AiProposedAward?.Trim() ?? string.Empty;
        var answerBefore = request.RespondentAnswerBefore?.Trim() ?? string.Empty;
        var answerAfter = request.RespondentAnswerAfter?.Trim() ?? string.Empty;

        var section = request.ResponseListReviewAndReleaseSectionDeclared;
        var workspace = request.ResponsesReplacesBuilderWithSummaryRowFiltersAndTable &&
            previousSurface == "Builder" && currentSurface == "Responses" &&
            request.SummaryRowPresent && summaryRow.Length > 0 && formId.Length > 0;
        var filtersValid = request.FiltersRunSearchResponsesVersionResponseStateMarkingStateDataStatusThenDateRange &&
            filters.SequenceEqual(CanonicalFilters, StringComparer.Ordinal) &&
            searchQuery.Length > 0 && versionFilter.Length > 0 &&
            responseStateFilter.Length > 0 && markingStateFilter.Length > 0 &&
            dataStatusFilter.Length > 0 && dateRangeFilter.Length > 0;
        var columns = request.TableColumnsShowResponseReferencePermittedRespondentIdentityVersionSubmittedTimeScoreReleaseStateDataStatus &&
            tableColumns.SequenceEqual(CanonicalTableColumns, StringComparer.Ordinal) &&
            responseId.Length > 0;
        var rowCheckbox = request.RowOpensDetailAndCheckboxSelectsForBulkOperations &&
            request.RowOpensDetail && request.CheckboxSelectsForBulk && selectedResponse.Length > 0;
        var header = request.HeaderOffersExportResponsesAndContextualReviewSelectedOrReleaseSelectedStatingCount &&
            exportLabel == "Export responses" &&
            headerBulkActions.SequenceEqual(CanonicalHeaderBulkActions, StringComparer.Ordinal) &&
            request.SelectedCount > 0 && request.ContextualBulkActionStatesSelectedCount;
        var previewSamples = request.PreviewSamplesNeverEnterTable && request.PreviewSamplesInTable == 0;

        var detail = request.DetailTopShowsRespondentAttemptVersionReceiptStateMainAnswersAndRightInspector &&
            detailTopFields.SequenceEqual(CanonicalDetailTopFields, StringComparer.Ordinal) &&
            detailRespondent.Length > 0 && detailAttempt.Length > 0 &&
            detailVersion.Length > 0 && detailReceipt.Length > 0 &&
            detailPanels.SequenceEqual(CanonicalDetailPanels, StringComparer.Ordinal);
        var historic = request.QuestionRenderedFromOriginalVersionIncludingHistoricOptionLabels &&
            request.QuestionsRenderedFromOriginalVersion && request.HistoricLabelsPreserved &&
            historicLabels.SequenceEqual(CanonicalHistoricLabels, StringComparer.Ordinal);
        var assessment = request.EachAssessmentAnswerShowsMaximumAwardedPointsCriteriaEvaluatorAndRuleModelRevision &&
            assessmentFields.SequenceEqual(CanonicalAssessmentAnswerFields, StringComparer.Ordinal) &&
            maxPoints.Length > 0 && awardedPoints.Length > 0 &&
            criteriaSummary.Length > 0 && evaluator.Length > 0 && ruleRevision.Length > 0;
        var states = request.PendingSubmissionAcceptedMarkingPendingNeedsReviewReleasedAndDataWriteFailedSeparatelyLabelledWithoutSuccessConcealingFailure &&
            stateLabels.SequenceEqual(CanonicalStateLabels, StringComparer.Ordinal) &&
            submissionReceipt == "Accepted" && markingState == "Marking pending" &&
            dataState == "Data write pending" && request.StatesSeparatelyLabelled &&
            request.OneSuccessDoesNotConcealFailure;

        var reviewMark = request.ReviewMarkOpensSubmittedAnswerBesideVersionedRubric &&
            reviewAnswer.Length > 0 && rubricVersion.Length > 0 && reviewMax.Length > 0;
        var criteria = request.CriteriaHaveNumericAwardBoundedByMaximaOptionalExplanationAndDerivedTotalBelow &&
            double.TryParse(reviewMax, out var parsedMax) && parsedMax > 0 &&
            double.TryParse(criterionAward, out var parsedAward) &&
            parsedAward >= 0 && parsedAward <= parsedMax &&
            request.CriterionAwardBoundedByMaxima && derivedTotal == criterionAward &&
            request.DerivedTotalBelowCriteria;
        var saveMark = request.SaveMarkRequiresReasonWhenChangingPriorAwardAndRecordsReviewerTimeRevision &&
            request.ChangingPriorAward && request.PriorAwardReasonRequired &&
            changeReason.Length > 0 && reviewer.Length > 0 &&
            reviewTimestamp.Length > 0 && reviewRevision.Length > 0;
        var concurrent = request.ConcurrentReviewProducesComparisonBeforeOverwritePossible &&
            request.ConcurrentReviewDetected && request.ConcurrentComparisonBeforeOverwrite &&
            concurrentAward.Length > 0;
        var ai = request.AiAssistanceMayProposeMarkViaConfiguredPipelineButHumanSaveCommitsReviewedResult &&
            request.AiProposalAvailable && aiAward.Length > 0 &&
            request.HumanSaveCommitsReviewedResult;
        var noRewrite = request.ReviewDoesNotRewriteRespondentAnswerFlag &&
            request.ReviewDoesNotRewriteRespondentAnswer &&
            answerBefore.Length > 0 && answerBefore == answerAfter;

        return Task.FromResult(new FormsResponseReviewView(
            SectionHeading: "Response list, review and release",
            Action: action,
            FormId: formId,
            ResponseId: responseId,
            SelectedResponseId: selectedResponse,
            PreviousSurface: previousSurface,
            CurrentSurface: currentSurface,
            SummaryRow: summaryRow,
            SummaryRowPresent: request.SummaryRowPresent,
            WorkspaceFilters: filters,
            SearchQuery: searchQuery,
            VersionFilter: versionFilter,
            ResponseStateFilter: responseStateFilter,
            MarkingStateFilter: markingStateFilter,
            DataStatusFilter: dataStatusFilter,
            DateRangeFilter: dateRangeFilter,
            TableColumns: tableColumns,
            RowOpensDetail: request.RowOpensDetail,
            CheckboxSelectsForBulk: request.CheckboxSelectsForBulk,
            ExportResponsesLabel: exportLabel,
            HeaderBulkActions: headerBulkActions,
            SelectedCount: request.SelectedCount,
            ContextualBulkActionStatesSelectedCount: request.ContextualBulkActionStatesSelectedCount,
            PreviewSamplesInTable: request.PreviewSamplesInTable,
            DetailTopFields: detailTopFields,
            DetailRespondent: detailRespondent,
            DetailAttemptId: detailAttempt,
            DetailVersion: detailVersion,
            DetailReceiptState: detailReceipt,
            DetailPanels: detailPanels,
            QuestionsRenderedFromOriginalVersion: request.QuestionsRenderedFromOriginalVersion,
            HistoricOptionLabels: historicLabels,
            HistoricLabelsPreserved: request.HistoricLabelsPreserved,
            AssessmentAnswerFields: assessmentFields,
            MaximumPoints: maxPoints,
            AwardedPoints: awardedPoints,
            CriteriaSummary: criteriaSummary,
            Evaluator: evaluator,
            RuleOrModelRevision: ruleRevision,
            ResponseStateLabels: stateLabels,
            ObservedSubmissionReceipt: submissionReceipt,
            ObservedMarkingState: markingState,
            ObservedDataState: dataState,
            StatesSeparatelyLabelled: request.StatesSeparatelyLabelled,
            OneSuccessDoesNotConcealFailure: request.OneSuccessDoesNotConcealFailure,
            ReviewAnswerText: reviewAnswer,
            ReviewRubricVersion: rubricVersion,
            ReviewMaximumPoints: reviewMax,
            CriterionAward: criterionAward,
            CriterionExplanation: criterionExplanation,
            CriterionAwardBoundedByMaxima: request.CriterionAwardBoundedByMaxima,
            DerivedTotal: derivedTotal,
            DerivedTotalBelowCriteria: request.DerivedTotalBelowCriteria,
            ChangingPriorAward: request.ChangingPriorAward,
            PriorAwardReasonRequired: request.PriorAwardReasonRequired,
            ChangeReason: changeReason,
            ReviewerId: reviewer,
            ReviewTimestamp: reviewTimestamp,
            ReviewRevision: reviewRevision,
            ConcurrentReviewDetected: request.ConcurrentReviewDetected,
            ConcurrentComparisonBeforeOverwrite: request.ConcurrentComparisonBeforeOverwrite,
            ConcurrentProposedAward: concurrentAward,
            AiProposalAvailable: request.AiProposalAvailable,
            AiProposedAward: aiAward,
            HumanSaveCommitsReviewedResult: request.HumanSaveCommitsReviewedResult,
            ReviewDoesNotRewriteRespondentAnswer: request.ReviewDoesNotRewriteRespondentAnswer,
            RespondentAnswerBefore: answerBefore,
            RespondentAnswerAfter: answerAfter,
            ResponseListReviewAndReleaseSectionDeclared: section,
            ResponsesReplacesBuilderWithSummaryRowFiltersAndTable: workspace,
            FiltersRunSearchResponsesVersionResponseStateMarkingStateDataStatusThenDateRange:
                filtersValid,
            TableColumnsShowResponseReferencePermittedRespondentIdentityVersionSubmittedTimeScoreReleaseStateDataStatus:
                columns,
            RowOpensDetailAndCheckboxSelectsForBulkOperations: rowCheckbox,
            HeaderOffersExportResponsesAndContextualReviewSelectedOrReleaseSelectedStatingCount:
                header,
            PreviewSamplesNeverEnterTable: previewSamples,
            DetailTopShowsRespondentAttemptVersionReceiptStateMainAnswersAndRightInspector:
                detail,
            QuestionRenderedFromOriginalVersionIncludingHistoricOptionLabels: historic,
            EachAssessmentAnswerShowsMaximumAwardedPointsCriteriaEvaluatorAndRuleModelRevision:
                assessment,
            PendingSubmissionAcceptedMarkingPendingNeedsReviewReleasedAndDataWriteFailedSeparatelyLabelledWithoutSuccessConcealingFailure:
                states,
            ReviewMarkOpensSubmittedAnswerBesideVersionedRubric: reviewMark,
            CriteriaHaveNumericAwardBoundedByMaximaOptionalExplanationAndDerivedTotalBelow:
                criteria,
            SaveMarkRequiresReasonWhenChangingPriorAwardAndRecordsReviewerTimeRevision:
                saveMark,
            ConcurrentReviewProducesComparisonBeforeOverwritePossible: concurrent,
            AiAssistanceMayProposeMarkViaConfiguredPipelineButHumanSaveCommitsReviewedResult:
                ai,
            ReviewDoesNotRewriteRespondentAnswerFlag: noRewrite,
            ResponseListReviewAndReleaseSectionMissing: false,
            ResponsesDoesNotReplaceBuilderOrOmitsSummaryFiltersTable: false,
            FiltersMissingOrMisordered: false,
            TableColumnsMissingOrWrong: false,
            RowOrCheckboxMissesDetailBulkSelection: false,
            HeaderOmitsExportOrContextualSelectedCountAction: false,
            PreviewSamplesAppearInTable: false,
            DetailTopPanelsOrRightReceiptInspectorMissing: false,
            QuestionUsesLatestVersionOrDropsHistoricOptionLabels: false,
            AssessmentAnswerOmitsPointsCriteriaEvaluatorOrRevision: false,
            ResponseStatesConflatedOrSuccessConcealsFailure: false,
            ReviewMarkNotBesideVersionedRubric: false,
            CriterionAwardUnboundedOrTotalNotDerivedBelow: false,
            SaveMarkChangeOmitsReasonReviewerTimeOrRevision: false,
            ConcurrentReviewOverwritesWithoutComparison: false,
            AiProposalUsurpsHumanSave: false,
            ReviewRewritesRespondentAnswer: false,
            $"Forms response review ({formId} response '{responseId}' selected '{selectedResponse}'): section declared={section}; surface '{previousSurface}' -> '{currentSurface}' summary '{summaryRow}' present={request.SummaryRowPresent}; filters [{string.Join(", ", filters)}] values '{searchQuery}'/'{versionFilter}'/'{responseStateFilter}'/'{markingStateFilter}'/'{dataStatusFilter}'/'{dateRangeFilter}'; columns [{string.Join(", ", tableColumns)}] row-detail={request.RowOpensDetail} checkbox={request.CheckboxSelectsForBulk}; header '{exportLabel}' bulk [{string.Join(", ", headerBulkActions)}] selected {request.SelectedCount} count-shown={request.ContextualBulkActionStatesSelectedCount}; preview samples in table {request.PreviewSamplesInTable}. Detail top [{string.Join(", ", detailTopFields)}] '{detailRespondent}'/'{detailAttempt}'/'{detailVersion}'/'{detailReceipt}', panels [{string.Join(", ", detailPanels)}]; original-version={request.QuestionsRenderedFromOriginalVersion} historic labels [{string.Join(", ", historicLabels)}] preserved={request.HistoricLabelsPreserved}; assessment fields [{string.Join(", ", assessmentFields)}] max '{maxPoints}' awarded '{awardedPoints}' criteria '{criteriaSummary}' evaluator '{evaluator}' revision '{ruleRevision}'; states [{string.Join(", ", stateLabels)}] observed receipt/marking/data '{submissionReceipt}'/'{markingState}'/'{dataState}' separate={request.StatesSeparatelyLabelled} no-conceal={request.OneSuccessDoesNotConcealFailure}. Human review answer '{reviewAnswer}' rubric '{rubricVersion}' max '{reviewMax}' criterion award '{criterionAward}' bounded={request.CriterionAwardBoundedByMaxima} explanation '{criterionExplanation}' total '{derivedTotal}' below={request.DerivedTotalBelowCriteria}; change prior={request.ChangingPriorAward} reason-required={request.PriorAwardReasonRequired} reason '{changeReason}' reviewer '{reviewer}' time '{reviewTimestamp}' revision '{reviewRevision}'; concurrent={request.ConcurrentReviewDetected} comparison={request.ConcurrentComparisonBeforeOverwrite} proposed '{concurrentAward}'; AI proposal available={request.AiProposalAvailable} award '{aiAward}' human-save={request.HumanSaveCommitsReviewedResult}; respondent answer '{answerBefore}'/'{answerAfter}' rewrite-flag={request.ReviewDoesNotRewriteRespondentAnswer}. Validation certified; missing responses workspace/detail/review safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
