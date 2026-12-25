using NineToOne.V10.Contracts;

namespace NineToOne.V10.Intelligence;

/// <summary>Study test preparation, attempt/submission, evaluation recovery, lessons/practice,
/// topic tracker/progress, source policy and Revision Bank contracts.</summary>
public sealed class SpacesStudyAssessmentService : ISpacesStudyAssessmentService
{
    private static readonly string[] CanonicalAttemptActions =
        ["Pause or Resume attempt (pause only when allowed; paused fields disabled; Resume with play triangle continues same attempt)", "Review submission | filled tick", "Return to Study"];
    private static readonly string[] CanonicalEvaluationActions =
        ["Retry evaluation | circular-arrow icon", "Open in Forms | up-right arrow", "Back to Study"];
    private static readonly string[] CanonicalTrackerColumns =
        ["Topic", "Current evidence", "Latest practice", "Review", "Open up-right icon always visible"];
    private static readonly string[] CanonicalProficiency =
        ["Not assessed", "Needs work", "Developing", "Confident"];
    private static readonly string[] CanonicalConfidence = ["Not sure", "Fairly sure", "Very sure"];
    private static readonly string[] CanonicalReviseThese =
        ["At most 3 eligible topics across all subjects with reason and subject context", "No untouched topics classified weak to fill places"];
    private static readonly string[] CanonicalResponseOrder =
        ["Presentation dropdown", "Study mode group (Learn/Practise/Test/Review)", "Answer sources · permissions apply group"];
    private static readonly string[] CanonicalSourceSegments = ["My sources only", "Wider knowledge allowed"];
    private static readonly string[] CanonicalRevisionCategories =
        ["Recommended", "All", "Flashcards", "Notes", "Papers", "Quizzes"];
    private static readonly string[] CanonicalCreateNew =
        ["Describe a Resource", "Flashcard", "Quiz", "Document", "Presentation", "Canvas", "Board", "Other"];

    public Task<SpacesStudyAssessmentView> ApplyAsync(SpacesStudyAssessmentRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenStudyAssessment";
        var subjectId = request.SubjectId?.Trim() ?? string.Empty;
        var subjectName = request.SubjectName?.Trim() ?? string.Empty;
        var title = request.AssessmentTitle?.Trim() ?? string.Empty;
        var scope = request.QuestionScope?.Trim() ?? string.Empty;
        var aid = request.PermittedAidSummary?.Trim() ?? string.Empty;
        var attemptActions = Normalise(request.AttemptActions, CanonicalAttemptActions);
        var resultPanel = request.ResultPanel?.Trim() ?? string.Empty;
        var evaluationActions = Normalise(request.EvaluationActions, CanonicalEvaluationActions);
        var trackerColumns = Normalise(request.TrackerColumns, CanonicalTrackerColumns);
        var proficiency = Normalise(request.ProficiencyLabels, CanonicalProficiency);
        var confidence = Normalise(request.SelfConfidenceChoices, CanonicalConfidence);
        var revise = Normalise(request.ReviseThese, CanonicalReviseThese);
        var responseOrder = Normalise(request.ResponseSectionOrder, CanonicalResponseOrder);
        var sourceSegments = Normalise(request.SourcePolicySegments, CanonicalSourceSegments);
        var categories = Normalise(request.RevisionCategories, CanonicalRevisionCategories);
        var createNew = Normalise(request.CreateNewOptions, CanonicalCreateNew);

        var section = subjectId.Length > 0 && title.Length > 0 && action.Length > 0;
        var prepOk = scope.Length > 0 && aid.Length > 0 &&
            request.TimedAttemptLabelledRowCheckboxRight &&
            request.EnablingTimedRevealsTimeLimitDirectlyBelow &&
            request.AllowPauseSeparateCheckboxRow &&
            request.SummaryIdentifiesFormsOwnerRubricSubmissionEvaluation &&
            request.FilledStartWithPlayTriangleBeforeOpenFormsUpRightArrow &&
            request.SelectingTestModeAloneStartsNoAttemptOrTimer &&
            request.UnavailableCapabilitiesExplainedWhileQuestionsScopeRulesRubricReviewable;
        var attemptOk = request.TimingStatusStripAboveQuestions &&
            request.RoundedQuestionPanelsNumberAndTextBeforeAnswerWorkingTextarea &&
            request.QuestionPanelsSideBySideWideStackNarrow &&
            attemptActions.SequenceEqual(CanonicalAttemptActions, StringComparer.Ordinal) &&
            request.PauseOnlyWhenAllowedAndPausedFieldsDisabled &&
            request.PausedActionBecomesResumeAttemptWithPlayTriangleAndContinuesSameAttempt &&
            request.ReviewOpensCentredConfirmationUnansweredQuestionsCancelBeforeFilledSubmitAnswers &&
            request.SubmissionRecordsAttemptOnceRetainsActualAnswersAndSameAttemptResolvesThroughStudyOrForms;
        var resultOk = resultPanel == "Submission retained" &&
            request.RoundedAwaitingEvaluationOrCompletedBadgeAboveQuestionAnswerSections &&
            request.MarkingUnavailableWarningStatesNoScoreGradeProficiencyUpdate &&
            evaluationActions.SequenceEqual(CanonicalEvaluationActions, StringComparer.Ordinal) &&
            request.RetryRetainsExistingSubmissionNoNewAttemptNoInventedMarks &&
            request.SelfConfidenceSeparateFromDemonstratedProficiency &&
            request.UndefinedScoringPolicyRetainsRawEvidenceLeavesDerivedProficiencyAndDueDatesUnassigned;
        var practiseOk = request.LearnExplanationSourceBackedExamplesProgressiveScaffoldingInConversation &&
            request.PractiseRoundedQuestionPanelNumberUnansweredQuestionExpressionAnswerWorkingTextarea &&
            request.PractiseActionRowUnfilledShowHintLightbulbLeftHintUseTextFilledCheckAnswerRight &&
            request.PractiseActionsVisibleBeneathAnswerFieldAndKeyboardFocusOutline &&
            request.QuestionSourcesRowLinkIconCompactFileReferencesImmediatelyBelowPanel &&
            request.TopicEvidencePanelRecordedResultInspectAttemptsSlotAndSelfConfidenceLower &&
            request.MobileTopicEvidenceLabelledDrawerXCloseWhileActivityBehind &&
            request.SavingDraftSeparateFromSubmittingAttempt &&
            request.SubmissionRetainsQuestionRubricRevisionWorkingSourcesHintsUsed &&
            request.FeedbackIdentifiesObservedMistakeAndEvaluationBasis &&
            request.LessonSolutionOrHintNotRecordedAsUnaidedAssessedSuccess &&
            request.FailedEvaluatorRetainsSubmittedAttemptRecoveryOrMarkingReview;
        var trackerOk = request.TrackerSubjectChipsBeneathHeaderWithPaperBuilderRightThenThreeSummaryCards &&
            request.TrackerFindTopicSearchLeftCategoryStatusFiltersSlidersRight &&
            trackerColumns.SequenceEqual(CanonicalTrackerColumns, StringComparer.Ordinal) &&
            request.TrackerRowsShowTopicCurrentEvidenceLatestPracticeReviewOpenUpRightAlwaysVisibleWithSubjectDate &&
            proficiency.SequenceEqual(CanonicalProficiency, StringComparer.Ordinal) &&
            request.ProficiencyPairsColourWithWrittenLabel &&
            request.TopicDetailsExposeContributingAttemptsOrReviewEvents &&
            confidence.SequenceEqual(CanonicalConfidence, StringComparer.Ordinal) &&
            request.SelfConfidenceSelectedAccentTintedAndKeyboardFocusOutline &&
            request.SelfConfidenceDoesNotDirectlySetProficiency &&
            request.ProgressDistinguishesAssessedCoverageRecordedResultsReviewActivityFromTimeEngagement &&
            revise.SequenceEqual(CanonicalReviseThese, StringComparer.Ordinal) &&
            request.ReviseTheseAtMostThreeEligibleAcrossAllSubjectsWithReasonContextNoUntouchedAsWeak &&
            request.UnavailableDerivedPolicyRetainsRawEvidenceNoInventedLabelReviewDate;
        var sourceOk = responseOrder.SequenceEqual(CanonicalResponseOrder, StringComparer.Ordinal) &&
            sourceSegments.SequenceEqual(CanonicalSourceSegments, StringComparer.Ordinal) &&
            request.SourcePolicyInsideFloatingPanelWhileQuestionSourceReferencesVisible &&
            request.SourceSegmentsRoundedSoftFilledSelectedAccentTintedStrongerText &&
            request.MySourcesOnlyRestrictsNextAnswerToAuthorisedCorpusAndIdentifiesInsufficientSupport &&
            request.WiderKnowledgeDistinguishesSuppliedMaterialPermittedOutsideResearchGeneralExplanationNoNewAccess &&
            request.SourceInspectionIdentifiesArtifactFileRevisionAndReadiness &&
            request.UnreadableUnreadyOrRevokedSourceLeavesAnswerDraftAndEarlierProvenanceIntactExplainsMissingHoldsRetrievalOrEvaluation;
        var revisionOk = categories.SequenceEqual(CanonicalRevisionCategories, StringComparer.Ordinal) &&
            createNew.SequenceEqual(CanonicalCreateNew, StringComparer.Ordinal) &&
            request.RevisionBankCategoryRowSelectedAccentTintedCreateNewPlusRight &&
            request.ResourceCardsOwnerAppIconUpperLeftEllipsisOptionsUpperRight &&
            request.ResourceCardTitleTypeTopicMetadataReasonAboveOpeningActionUpRight &&
            request.SuccessfulCreationAddsCanonicalArtifactReferenceCancellationFailureRetainsDraftNoPhantom &&
            request.OpeningDefaultsOwnerViewerInteractorEditAndOpenInAppExplicit &&
            request.RemoveFromBankDetachesCatalogueLinkWithoutDeletingSource &&
            request.CardReviewExposesRevealFlipRecallRatingNextItemThroughDecksFlipAloneNotSuccessfulRecall &&
            request.PlannerUsesSameStudyScheduleSchedulingReschedulingNotLearningCompletion;

        var all = section && prepOk && attemptOk && resultOk && practiseOk && trackerOk && sourceOk && revisionOk;
        return Task.FromResult(new SpacesStudyAssessmentView(
            SectionHeading: "Study assessment, attempt, evaluation recovery, practice, progress, source policy and Revision Bank",
            Action: action,
            SubjectId: subjectId,
            SubjectName: subjectName,
            AssessmentTitle: title,
            QuestionScope: scope,
            PermittedAidSummary: aid,
            TimedAttemptLabelledRowCheckboxRight: request.TimedAttemptLabelledRowCheckboxRight,
            EnablingTimedRevealsTimeLimitDirectlyBelow: request.EnablingTimedRevealsTimeLimitDirectlyBelow,
            AllowPauseSeparateCheckboxRow: request.AllowPauseSeparateCheckboxRow,
            SummaryIdentifiesFormsOwnerRubricSubmissionEvaluation: request.SummaryIdentifiesFormsOwnerRubricSubmissionEvaluation,
            FilledStartWithPlayTriangleBeforeOpenFormsUpRightArrow: request.FilledStartWithPlayTriangleBeforeOpenFormsUpRightArrow,
            SelectingTestModeAloneStartsNoAttemptOrTimer: request.SelectingTestModeAloneStartsNoAttemptOrTimer,
            UnavailableCapabilitiesExplainedWhileQuestionsScopeRulesRubricReviewable: request.UnavailableCapabilitiesExplainedWhileQuestionsScopeRulesRubricReviewable,
            TimingStatusStripAboveQuestions: request.TimingStatusStripAboveQuestions,
            RoundedQuestionPanelsNumberAndTextBeforeAnswerWorkingTextarea: request.RoundedQuestionPanelsNumberAndTextBeforeAnswerWorkingTextarea,
            QuestionPanelsSideBySideWideStackNarrow: request.QuestionPanelsSideBySideWideStackNarrow,
            AttemptActions: attemptActions,
            PauseOnlyWhenAllowedAndPausedFieldsDisabled: request.PauseOnlyWhenAllowedAndPausedFieldsDisabled,
            PausedActionBecomesResumeAttemptWithPlayTriangleAndContinuesSameAttempt: request.PausedActionBecomesResumeAttemptWithPlayTriangleAndContinuesSameAttempt,
            ReviewOpensCentredConfirmationUnansweredQuestionsCancelBeforeFilledSubmitAnswers: request.ReviewOpensCentredConfirmationUnansweredQuestionsCancelBeforeFilledSubmitAnswers,
            SubmissionRecordsAttemptOnceRetainsActualAnswersAndSameAttemptResolvesThroughStudyOrForms: request.SubmissionRecordsAttemptOnceRetainsActualAnswersAndSameAttemptResolvesThroughStudyOrForms,
            ResultPanel: resultPanel,
            RoundedAwaitingEvaluationOrCompletedBadgeAboveQuestionAnswerSections: request.RoundedAwaitingEvaluationOrCompletedBadgeAboveQuestionAnswerSections,
            MarkingUnavailableWarningStatesNoScoreGradeProficiencyUpdate: request.MarkingUnavailableWarningStatesNoScoreGradeProficiencyUpdate,
            EvaluationActions: evaluationActions,
            RetryRetainsExistingSubmissionNoNewAttemptNoInventedMarks: request.RetryRetainsExistingSubmissionNoNewAttemptNoInventedMarks,
            SelfConfidenceSeparateFromDemonstratedProficiency: request.SelfConfidenceSeparateFromDemonstratedProficiency,
            UndefinedScoringPolicyRetainsRawEvidenceLeavesDerivedProficiencyAndDueDatesUnassigned: request.UndefinedScoringPolicyRetainsRawEvidenceLeavesDerivedProficiencyAndDueDatesUnassigned,
            LearnExplanationSourceBackedExamplesProgressiveScaffoldingInConversation: request.LearnExplanationSourceBackedExamplesProgressiveScaffoldingInConversation,
            PractiseRoundedQuestionPanelNumberUnansweredQuestionExpressionAnswerWorkingTextarea: request.PractiseRoundedQuestionPanelNumberUnansweredQuestionExpressionAnswerWorkingTextarea,
            PractiseActionRowUnfilledShowHintLightbulbLeftHintUseTextFilledCheckAnswerRight: request.PractiseActionRowUnfilledShowHintLightbulbLeftHintUseTextFilledCheckAnswerRight,
            PractiseActionsVisibleBeneathAnswerFieldAndKeyboardFocusOutline: request.PractiseActionsVisibleBeneathAnswerFieldAndKeyboardFocusOutline,
            QuestionSourcesRowLinkIconCompactFileReferencesImmediatelyBelowPanel: request.QuestionSourcesRowLinkIconCompactFileReferencesImmediatelyBelowPanel,
            TopicEvidencePanelRecordedResultInspectAttemptsSlotAndSelfConfidenceLower: request.TopicEvidencePanelRecordedResultInspectAttemptsSlotAndSelfConfidenceLower,
            MobileTopicEvidenceLabelledDrawerXCloseWhileActivityBehind: request.MobileTopicEvidenceLabelledDrawerXCloseWhileActivityBehind,
            SavingDraftSeparateFromSubmittingAttempt: request.SavingDraftSeparateFromSubmittingAttempt,
            SubmissionRetainsQuestionRubricRevisionWorkingSourcesHintsUsed: request.SubmissionRetainsQuestionRubricRevisionWorkingSourcesHintsUsed,
            FeedbackIdentifiesObservedMistakeAndEvaluationBasis: request.FeedbackIdentifiesObservedMistakeAndEvaluationBasis,
            LessonSolutionOrHintNotRecordedAsUnaidedAssessedSuccess: request.LessonSolutionOrHintNotRecordedAsUnaidedAssessedSuccess,
            FailedEvaluatorRetainsSubmittedAttemptRecoveryOrMarkingReview: request.FailedEvaluatorRetainsSubmittedAttemptRecoveryOrMarkingReview,
            TrackerSubjectChipsBeneathHeaderWithPaperBuilderRightThenThreeSummaryCards: request.TrackerSubjectChipsBeneathHeaderWithPaperBuilderRightThenThreeSummaryCards,
            TrackerFindTopicSearchLeftCategoryStatusFiltersSlidersRight: request.TrackerFindTopicSearchLeftCategoryStatusFiltersSlidersRight,
            TrackerColumns: trackerColumns,
            TrackerRowsShowTopicCurrentEvidenceLatestPracticeReviewOpenUpRightAlwaysVisibleWithSubjectDate: request.TrackerRowsShowTopicCurrentEvidenceLatestPracticeReviewOpenUpRightAlwaysVisibleWithSubjectDate,
            ProficiencyLabels: proficiency,
            ProficiencyPairsColourWithWrittenLabel: request.ProficiencyPairsColourWithWrittenLabel,
            TopicDetailsExposeContributingAttemptsOrReviewEvents: request.TopicDetailsExposeContributingAttemptsOrReviewEvents,
            SelfConfidenceChoices: confidence,
            SelfConfidenceSelectedAccentTintedAndKeyboardFocusOutline: request.SelfConfidenceSelectedAccentTintedAndKeyboardFocusOutline,
            SelfConfidenceDoesNotDirectlySetProficiency: request.SelfConfidenceDoesNotDirectlySetProficiency,
            ProgressDistinguishesAssessedCoverageRecordedResultsReviewActivityFromTimeEngagement: request.ProgressDistinguishesAssessedCoverageRecordedResultsReviewActivityFromTimeEngagement,
            ReviseThese: revise,
            ReviseTheseAtMostThreeEligibleAcrossAllSubjectsWithReasonContextNoUntouchedAsWeak: request.ReviseTheseAtMostThreeEligibleAcrossAllSubjectsWithReasonContextNoUntouchedAsWeak,
            UnavailableDerivedPolicyRetainsRawEvidenceNoInventedLabelReviewDate: request.UnavailableDerivedPolicyRetainsRawEvidenceNoInventedLabelReviewDate,
            ResponseSectionOrder: responseOrder,
            SourcePolicySegments: sourceSegments,
            SourcePolicyInsideFloatingPanelWhileQuestionSourceReferencesVisible: request.SourcePolicyInsideFloatingPanelWhileQuestionSourceReferencesVisible,
            SourceSegmentsRoundedSoftFilledSelectedAccentTintedStrongerText: request.SourceSegmentsRoundedSoftFilledSelectedAccentTintedStrongerText,
            MySourcesOnlyRestrictsNextAnswerToAuthorisedCorpusAndIdentifiesInsufficientSupport: request.MySourcesOnlyRestrictsNextAnswerToAuthorisedCorpusAndIdentifiesInsufficientSupport,
            WiderKnowledgeDistinguishesSuppliedMaterialPermittedOutsideResearchGeneralExplanationNoNewAccess: request.WiderKnowledgeDistinguishesSuppliedMaterialPermittedOutsideResearchGeneralExplanationNoNewAccess,
            SourceInspectionIdentifiesArtifactFileRevisionAndReadiness: request.SourceInspectionIdentifiesArtifactFileRevisionAndReadiness,
            UnreadableUnreadyOrRevokedSourceLeavesAnswerDraftAndEarlierProvenanceIntactExplainsMissingHoldsRetrievalOrEvaluation: request.UnreadableUnreadyOrRevokedSourceLeavesAnswerDraftAndEarlierProvenanceIntactExplainsMissingHoldsRetrievalOrEvaluation,
            RevisionCategories: categories,
            CreateNewOptions: createNew,
            RevisionBankCategoryRowSelectedAccentTintedCreateNewPlusRight: request.RevisionBankCategoryRowSelectedAccentTintedCreateNewPlusRight,
            ResourceCardsOwnerAppIconUpperLeftEllipsisOptionsUpperRight: request.ResourceCardsOwnerAppIconUpperLeftEllipsisOptionsUpperRight,
            ResourceCardTitleTypeTopicMetadataReasonAboveOpeningActionUpRight: request.ResourceCardTitleTypeTopicMetadataReasonAboveOpeningActionUpRight,
            SuccessfulCreationAddsCanonicalArtifactReferenceCancellationFailureRetainsDraftNoPhantom: request.SuccessfulCreationAddsCanonicalArtifactReferenceCancellationFailureRetainsDraftNoPhantom,
            OpeningDefaultsOwnerViewerInteractorEditAndOpenInAppExplicit: request.OpeningDefaultsOwnerViewerInteractorEditAndOpenInAppExplicit,
            RemoveFromBankDetachesCatalogueLinkWithoutDeletingSource: request.RemoveFromBankDetachesCatalogueLinkWithoutDeletingSource,
            CardReviewExposesRevealFlipRecallRatingNextItemThroughDecksFlipAloneNotSuccessfulRecall: request.CardReviewExposesRevealFlipRecallRatingNextItemThroughDecksFlipAloneNotSuccessfulRecall,
            PlannerUsesSameStudyScheduleSchedulingReschedulingNotLearningCompletion: request.PlannerUsesSameStudyScheduleSchedulingReschedulingNotLearningCompletion,
            SpacesStudyAssessmentSectionDeclared: section,
            TestPreparationAssessmentRulesPanelTimedPauseSummaryStartOpenFormsNoAutoStartUnavailableSatisfied: prepOk,
            AttemptTimingQuestionPanelsAnswerWorkingPauseResumeReviewSubmitOnceSameAttemptSatisfied: attemptOk,
            ResultRetainedBadgeQuestionAnswersMarkingWarningRetryFormsStudyNoInventMarksConfidenceRawPolicySatisfied: resultOk,
            LearnPractiseActionsHintSourcesEvidenceDrawerDraftSeparateSubmissionFeedbackHintsNotUnaidedSuccessFailedEvaluatorSatisfied: practiseOk,
            TrackerChipsPaperBuilderCardsSearchFiltersRowsProficiencyEvidenceConfidenceProgressReviseTheseRawPolicySatisfied: trackerOk,
            SourcePolicyPanelSegmentsMySourcesWiderKnowledgeInspectionUnreadyDraftProvenanceHoldSatisfied: sourceOk,
            RevisionBankCategoriesCreateCardsOpenEditRemoveDecksReviewPlannerNoLearningCompletionSatisfied: revisionOk,
            TestPreparationAssessmentRulesPanelBroken: !prepOk,
            AttemptQuestionPanelsPauseResumeReviewSubmitSameAttemptBroken: !attemptOk,
            ResultRetainedBadgeWarningRetryConfidenceRawPolicyBroken: !resultOk,
            LearnPractiseHintSourcesEvidenceDraftSubmissionFeedbackHintsUnaidedFailedEvaluatorBroken: !practiseOk,
            TrackerChipsSummarySearchFiltersRowsProficiencyEvidenceConfidenceProgressReviseThesePolicyBroken: !trackerOk,
            SourcePolicyOrderSegmentsInspectionUnreadyDraftProvenanceHoldBroken: !sourceOk,
            RevisionBankCategoriesCreateCardsOpenEditRemoveDecksReviewPlannerBroken: !revisionOk,
            Message: $"Study assessment ({subjectId}, '{subjectName}', '{title}'): scope '{scope}' aid '{aid}' timed row={request.TimedAttemptLabelledRowCheckboxRight} time-limit-below={request.EnablingTimedRevealsTimeLimitDirectlyBelow} pause-separate={request.AllowPauseSeparateCheckboxRow} summary Forms-owner/rubric/submission/evaluation={request.SummaryIdentifiesFormsOwnerRubricSubmissionEvaluation} start-play-before-open-forms={request.FilledStartWithPlayTriangleBeforeOpenFormsUpRightArrow} Test-alone-no-start={request.SelectingTestModeAloneStartsNoAttemptOrTimer} unavailable-explained/reviewable={request.UnavailableCapabilitiesExplainedWhileQuestionsScopeRulesRubricReviewable}. Attempt strip={request.TimingStatusStripAboveQuestions} panels number/text then answer/working={request.RoundedQuestionPanelsNumberAndTextBeforeAnswerWorkingTextarea} wide-side/narrow-stack={request.QuestionPanelsSideBySideWideStackNarrow} actions [{string.Join(" | ", attemptActions)}] pause-allowed/fields-disabled={request.PauseOnlyWhenAllowedAndPausedFieldsDisabled} resume-same-attempt={request.PausedActionBecomesResumeAttemptWithPlayTriangleAndContinuesSameAttempt} review-confirm-unanswered/cancel-before-submit={request.ReviewOpensCentredConfirmationUnansweredQuestionsCancelBeforeFilledSubmitAnswers} submit-once/answers/same-attempt={request.SubmissionRecordsAttemptOnceRetainsActualAnswersAndSameAttemptResolvesThroughStudyOrForms}. Result '{resultPanel}' badge above sections={request.RoundedAwaitingEvaluationOrCompletedBadgeAboveQuestionAnswerSections} marking-unavailable-warning={request.MarkingUnavailableWarningStatesNoScoreGradeProficiencyUpdate} actions [{string.Join(" | ", evaluationActions)}] retry-retains/no-new/invented={request.RetryRetainsExistingSubmissionNoNewAttemptNoInventedMarks} confidence-separate={request.SelfConfidenceSeparateFromDemonstratedProficiency} undefined-policy-raw/unassigned={request.UndefinedScoringPolicyRetainsRawEvidenceLeavesDerivedProficiencyAndDueDatesUnassigned}. Practise learn-explanation/examples/scaffolding={request.LearnExplanationSourceBackedExamplesProgressiveScaffoldingInConversation} panel-number/unanswered/question/expression/answer/working={request.PractiseRoundedQuestionPanelNumberUnansweredQuestionExpressionAnswerWorkingTextarea} hint-lightbulb/use-text/check-answer-right/visible/focus={request.PractiseActionRowUnfilledShowHintLightbulbLeftHintUseTextFilledCheckAnswerRight}/{request.PractiseActionsVisibleBeneathAnswerFieldAndKeyboardFocusOutline} question-sources-link/files={request.QuestionSourcesRowLinkIconCompactFileReferencesImmediatelyBelowPanel} topic-evidence-result/inspect/confidence/drawer-X={request.TopicEvidencePanelRecordedResultInspectAttemptsSlotAndSelfConfidenceLower}/{request.MobileTopicEvidenceLabelledDrawerXCloseWhileActivityBehind} draft-separate={request.SavingDraftSeparateFromSubmittingAttempt} submission-revisions/working/sources/hints={request.SubmissionRetainsQuestionRubricRevisionWorkingSourcesHintsUsed} feedback-mistake/basis={request.FeedbackIdentifiesObservedMistakeAndEvaluationBasis} hints-not-unaided={request.LessonSolutionOrHintNotRecordedAsUnaidedAssessedSuccess} failed-evaluator-retains/recovery={request.FailedEvaluatorRetainsSubmittedAttemptRecoveryOrMarkingReview}. Tracker chips/PaperBuilder/cards={request.TrackerSubjectChipsBeneathHeaderWithPaperBuilderRightThenThreeSummaryCards} search-left/filters-right-sliders={request.TrackerFindTopicSearchLeftCategoryStatusFiltersSlidersRight} columns [{string.Join(", ", trackerColumns)}] rows/Open-always/context={request.TrackerRowsShowTopicCurrentEvidenceLatestPracticeReviewOpenUpRightAlwaysVisibleWithSubjectDate} proficiency [{string.Join(", ", proficiency)}] colour+written={request.ProficiencyPairsColourWithWrittenLabel} details-attempts/events={request.TopicDetailsExposeContributingAttemptsOrReviewEvents} confidence [{string.Join(", ", confidence)}] accent/focus={request.SelfConfidenceSelectedAccentTintedAndKeyboardFocusOutline} not-direct-proficiency={request.SelfConfidenceDoesNotDirectlySetProficiency} progress-distinguishes={request.ProgressDistinguishesAssessedCoverageRecordedResultsReviewActivityFromTimeEngagement} ReviseThese [{string.Join(" | ", revise)}] max3/context/no-weak={request.ReviseTheseAtMostThreeEligibleAcrossAllSubjectsWithReasonContextNoUntouchedAsWeak} policy-raw/no-invent={request.UnavailableDerivedPolicyRetainsRawEvidenceNoInventedLabelReviewDate}. Source response [{string.Join(" > ", responseOrder)}] segments [{string.Join(", ", sourceSegments)}] panel-floating/refs-visible={request.SourcePolicyInsideFloatingPanelWhileQuestionSourceReferencesVisible} rounded/soft/accent/strong={request.SourceSegmentsRoundedSoftFilledSelectedAccentTintedStrongerText} my-sources-only/insufficient={request.MySourcesOnlyRestrictsNextAnswerToAuthorisedCorpusAndIdentifiesInsufficientSupport} wider-distinguishes/no-new-access={request.WiderKnowledgeDistinguishesSuppliedMaterialPermittedOutsideResearchGeneralExplanationNoNewAccess} inspection revision/readiness={request.SourceInspectionIdentifiesArtifactFileRevisionAndReadiness} unready/revoked draft/provenance/hold={request.UnreadableUnreadyOrRevokedSourceLeavesAnswerDraftAndEarlierProvenanceIntactExplainsMissingHoldsRetrievalOrEvaluation}. Revision categories [{string.Join(", ", categories)}] create [{string.Join(", ", createNew)}] row-selected-accent/create-plus-right={request.RevisionBankCategoryRowSelectedAccentTintedCreateNewPlusRight} card-owner-icon/ellipsis={request.ResourceCardsOwnerAppIconUpperLeftEllipsisOptionsUpperRight} title/metadata/reason/open={request.ResourceCardTitleTypeTopicMetadataReasonAboveOpeningActionUpRight} create-canonical/draft-no-phantom={request.SuccessfulCreationAddsCanonicalArtifactReferenceCancellationFailureRetainsDraftNoPhantom} owner-viewer-edit-explicit={request.OpeningDefaultsOwnerViewerInteractorEditAndOpenInAppExplicit} remove-detaches-no-delete={request.RemoveFromBankDetachesCatalogueLinkWithoutDeletingSource} decks-review-flip-not-recall={request.CardReviewExposesRevealFlipRecallRatingNextItemThroughDecksFlipAloneNotSuccessfulRecall} planner-same-schedule/scheduling-not-completion={request.PlannerUsesSameStudyScheduleSchedulingReschedulingNotLearningCompletion}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
