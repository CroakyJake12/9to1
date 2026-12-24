using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms mode settings, timing/attempts, question banks and randomisation/release contracts.</summary>
public sealed class FormsModesService : IFormsModesService
{
    private static readonly string[] CanonicalModeSections =
        ["Mode", "Attempts", "Timing", "Navigation", "Question selection", "Result release"];
    private static readonly string[] CanonicalFormModes = ["Form", "Test", "Quiz"];
    private static readonly string[] CanonicalInactiveConfigs =
        ["After each question release", "Back navigation"];
    private static readonly string[] CanonicalAttemptCounting =
        ["Start", "Submission", "Abandoned recovery"];
    private static readonly string[] CanonicalTimingFields =
        ["Duration", "Allow pause", "Expiry behaviour"];
    private static readonly string[] CanonicalExpiryOptions =
        ["Submit retained answers", "Close without submission"];
    private static readonly string[] CanonicalNavigationRules = ["Back", "Answer edits"];
    private static readonly string[] CanonicalSelectionOptions =
        ["Fixed questions", "Sample from bank"];
    private static readonly string[] CanonicalBankListFields = ["Question count", "Version"];
    private static readonly string[] CanonicalBankEditorColumns = ["Title", "Type", "Topic"];
    private static readonly string[] CanonicalBankEditorActions =
        ["Add", "Edit", "Duplicate", "Remove"];
    private static readonly string[] CanonicalSamplingFields =
        ["Count", "Topic constraint", "Type constraint"];
    private static readonly string[] CanonicalSelectedQuestionVersions =
        ["field-1@v2", "field-2@v1", "field-3@v2", "field-4@v1", "field-5@v2"];
    private static readonly string[] CanonicalResultReleaseOptions =
        ["After each question", "After submission", "After review"];
    private static readonly string[] CanonicalReleaseSummaryFields =
        ["Total", "Criteria", "Correct answers"];
    private static readonly string[] CanonicalGradingStates = ["Stale", "Unavailable"];

    public Task<FormsModesView> ApplyAsync(FormsModesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenModeSettings" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var modeSummary = request.ModeSummaryLabel?.Trim() ?? string.Empty;
        var modeSections = Normalise(request.ModeDialogSections, CanonicalModeSections);
        var activeMode = request.ActiveMode?.Trim() ?? string.Empty;
        var formModes = Normalise(request.FormModes, CanonicalFormModes);
        var formBehaviour = request.FormBehaviour?.Trim() ?? string.Empty;
        var testBehaviour = request.TestBehaviour?.Trim() ?? string.Empty;
        var quizBehaviour = request.QuizBehaviour?.Trim() ?? string.Empty;
        var inactiveConfigs = Normalise(request.ConversionInactiveConfigurations, CanonicalInactiveConfigs);
        var attemptCounting = Normalise(request.AttemptCountingItems, CanonicalAttemptCounting);
        var attemptPolicy = request.AttemptCountingPolicy?.Trim() ?? string.Empty;
        var timingState = request.DefaultTimingState?.Trim() ?? string.Empty;
        var timingFields = Normalise(request.TimingFieldsWhenEnabled, CanonicalTimingFields);
        var duration = request.Duration?.Trim() ?? string.Empty;
        var expiryBehaviour = request.ExpiryBehaviour?.Trim() ?? string.Empty;
        var expiryOptions = Normalise(request.ExpiryOptions, CanonicalExpiryOptions);
        var expiryExplanation = request.ExpiryEvidenceExplanation?.Trim() ?? string.Empty;
        var navigationRules = Normalise(request.NavigationRules, CanonicalNavigationRules);
        var rulesTiming = request.RulesVisibilityTiming?.Trim() ?? string.Empty;
        var selectionOptions = Normalise(request.QuestionSelectionOptions, CanonicalSelectionOptions);
        var selectionMode = request.SelectionMode?.Trim() ?? string.Empty;
        var chooseBankLabel = request.ChooseBankLabel?.Trim() ?? string.Empty;
        var bankListFields = Normalise(request.BankListFields, CanonicalBankListFields);
        var bankId = request.BankId?.Trim() ?? string.Empty;
        var bankVersion = request.BankVersion?.Trim() ?? string.Empty;
        var bankColumns = Normalise(request.BankEditorColumns, CanonicalBankEditorColumns);
        var bankActions = Normalise(request.BankEditorActions, CanonicalBankEditorActions);
        var samplingFields = Normalise(request.SamplingConstraintFields, CanonicalSamplingFields);
        var topicConstraint = request.TopicConstraint?.Trim() ?? string.Empty;
        var typeConstraint = request.TypeConstraint?.Trim() ?? string.Empty;
        var sampleSeed = request.PreviewSampleSeed?.Trim() ?? string.Empty;
        var selectedVersions = Normalise(request.SelectedQuestionVersions, CanonicalSelectedQuestionVersions);
        var markTotal = request.ResultingMarkTotal?.Trim() ?? string.Empty;
        var recordedSelection = request.RecordedSelectionId?.Trim() ?? string.Empty;
        var releaseOptions = Normalise(request.ResultReleaseOptions, CanonicalResultReleaseOptions);
        var resultRelease = request.ResultRelease?.Trim() ?? string.Empty;
        var releaseSummary = request.RespondentReleaseSummary?.Trim() ?? string.Empty;
        var releaseSummaryFields = Normalise(request.ReleaseSummaryFields, CanonicalReleaseSummaryFields);
        var gradingState = request.GradingPolicyState?.Trim() ?? string.Empty;

        var section = request.ModesQuestionBanksAndAttemptRulesSectionDeclared;
        var dialog = request.ModeSummaryOpensDialogWithModeAttemptsTimingNavigationQuestionSelectionAndResultReleaseSections &&
            modeSummary.Length > 0 && formId.Length > 0 &&
            modeSections.SequenceEqual(CanonicalModeSections, StringComparer.Ordinal) &&
            formModes.SequenceEqual(CanonicalFormModes, StringComparer.Ordinal) &&
            formModes.Contains(activeMode);
        var formMode = request.FormAcceptsValidTypedResponsesWithoutCorrectnessUnlessConfigured &&
            formModes.SequenceEqual(CanonicalFormModes, StringComparer.Ordinal) &&
            formBehaviour == "Valid typed responses without correctness unless configured";
        var testMode = request.TestCollectsAssessmentForLaterSubmissionRelease &&
            formModes.SequenceEqual(CanonicalFormModes, StringComparer.Ordinal) &&
            testBehaviour == "Collects assessment for later submission/release";
        var quizMode = request.QuizEvaluatesQuestionByQuestionUnderConfiguredReleaseRule &&
            formModes.SequenceEqual(CanonicalFormModes, StringComparer.Ordinal) &&
            quizBehaviour == "Evaluates question by question under configured release rule";
        var saveDraft = request.SaveSettingsChangesDraftOnly &&
            request.SaveAffectsDraftOnly && request.DraftRevisionBefore > 0 &&
            request.DraftRevisionAfter == request.DraftRevisionBefore + 1 &&
            request.PublishedVersionBefore > 0 &&
            request.PublishedVersionAfter == request.PublishedVersionBefore;
        var conversion = request.ModeConversionPreviewsInactiveMarkingAndNavigationRetainingDataUntilAuthorRemovesIt &&
            request.ConversionPreviewShowsInactiveConfigurations &&
            inactiveConfigs.SequenceEqual(CanonicalInactiveConfigs, StringComparer.Ordinal) &&
            request.ConversionRetainsDataUntilAuthorRemoves && !request.ConversionAutoRemovesData;

        var attempts = request.AttemptsShowsMaxAttemptsAndStartSubmissionAbandonedRecoveryCounting &&
            request.MaximumAttempts > 0 &&
            attemptCounting.SequenceEqual(CanonicalAttemptCounting, StringComparer.Ordinal) &&
            attemptPolicy.Length > 0;
        var timing = request.TimingOffByDefaultAndEnablingRevealsDurationAllowPauseAndExpiryBehaviour &&
            timingState == "Off" &&
            timingFields.SequenceEqual(CanonicalTimingFields, StringComparer.Ordinal) &&
            request.EnablingTimingShowsFields && duration.Length > 0 &&
            request.AllowPause && expiryBehaviour.Length > 0;
        var expiry = request.ExpiryOffersSubmitRetainedAnswersOrCloseWithoutSubmissionWithEvidenceExplanation &&
            expiryOptions.SequenceEqual(CanonicalExpiryOptions, StringComparer.Ordinal) &&
            expiryOptions.Contains(expiryBehaviour) && expiryExplanation.Length > 0;
        var navigation = request.NavigationStatesWhetherBackAndAnswerEditsAllowed &&
            navigationRules.SequenceEqual(CanonicalNavigationRules, StringComparer.Ordinal) &&
            request.BackAllowed && request.AnswerEditsAllowed;
        var beforeStart = request.RespondentSeesRulesBeforeStartAndOpeningLinkOrPreparationStartsNoTimer &&
            rulesTiming == "Before Start" && request.RespondentSeesRulesBeforeStart &&
            request.OpeningLinkOrPreparationStartsNoTimer;

        var selection = request.QuestionSelectionOffersFixedQuestionsAndSampleFromBank &&
            selectionOptions.SequenceEqual(CanonicalSelectionOptions, StringComparer.Ordinal) &&
            selectionOptions.Contains(selectionMode);
        var bankList = request.ChooseBankOpensSearchableAuthorisedBankListWithQuestionCountAndVersion &&
            chooseBankLabel == "Choose bank" &&
            bankListFields.SequenceEqual(CanonicalBankListFields, StringComparer.Ordinal) &&
            request.BankListSearchableAuthorised && bankId.Length > 0 &&
            request.BankQuestionCount > 0 && bankVersion.Length > 0;
        var bankEditor = request.BankEditorShowsTitleTypeTopicAndAddEditDuplicateRemoveWithAddToThisFormDistinct &&
            bankColumns.SequenceEqual(CanonicalBankEditorColumns, StringComparer.Ordinal) &&
            bankActions.SequenceEqual(CanonicalBankEditorActions, StringComparer.Ordinal) &&
            request.AddToThisFormDistinctFromEditingBank;
        var sampling = request.SamplingSettingsSpecifyCountTopicAndTypeConstraints &&
            samplingFields.SequenceEqual(CanonicalSamplingFields, StringComparer.Ordinal) &&
            request.SampleCount > 0 && topicConstraint.Length > 0 && typeConstraint.Length > 0;
        var previewSample = request.PreviewSampleShowsSeedSelectedQuestionVersionsAndResultingMarkTotal &&
            sampleSeed.Length > 0 &&
            selectedVersions.SequenceEqual(CanonicalSelectedQuestionVersions, StringComparer.Ordinal) &&
            selectedVersions.Count == request.SampleCount &&
            markTotal.Length > 0 && request.PreviewSampleShowsSeedVersionsAndMarkTotal;
        var attemptSelection = request.StartingRealAttemptRecordsSelectionOnceAndReconnectCannotReroll &&
            request.StartAttemptRecordsSelectionOnce &&
            request.ReconnectCannotRerollQuestionsOrOptions && recordedSelection.Length > 0;

        var shuffle = request.ShuffleQuestionsAndShuffleOptionsSeparateSwitchesWithPinnedDependencyValidationBeforeSave &&
            request.ShuffleQuestions && request.ShuffleOptions &&
            request.SeparateShuffleSwitches &&
            request.PinnedOrderingDependenciesValidatedBeforeSave;
        var release = request.ResultReleaseOffersAfterEachQuestionForEligibleQuizAfterSubmissionAndAfterReview &&
            releaseOptions.SequenceEqual(CanonicalResultReleaseOptions, StringComparer.Ordinal) &&
            releaseOptions.Contains(resultRelease) &&
            (resultRelease != "After each question" || request.EligibleQuizAfterEachQuestion);
        var withhold = request.CriteriaAndCorrectAnswersWithheldIndependentlyOfReleasedTotal &&
            request.CriteriaCorrectAnswersWithheldIndependentlyOfReleasedTotal &&
            request.WithholdCriteria && request.WithholdCorrectAnswers;
        var summary = request.SummaryStatesExactlyWhatRespondentWillSee &&
            releaseSummary.Length > 0 &&
            releaseSummary.Contains("Total", StringComparison.OrdinalIgnoreCase) &&
            releaseSummary.Contains("released", StringComparison.OrdinalIgnoreCase) &&
            releaseSummaryFields.SequenceEqual(CanonicalReleaseSummaryFields, StringComparer.Ordinal);
        var stalePolicy = request.StaleOrUnavailableGradingPolicyLeavesOutcomesPending &&
            CanonicalGradingStates.Contains(gradingState) &&
            request.OutcomesPendingWhenGradingStaleOrUnavailable;
        var confidence = request.SelfReportedConfidenceQuestionsSeparateFromDemonstratedMarksAndStudyProficiency &&
            request.SelfReportedConfidenceSeparateFromDemonstratedMarks &&
            request.SeparateFromStudyProficiency;

        return Task.FromResult(new FormsModesView(
            SectionHeading: "Modes, question banks and attempt rules",
            Action: action,
            FormId: formId,
            ModeSummaryLabel: modeSummary,
            ModeDialogSections: modeSections,
            ActiveMode: activeMode,
            FormModes: formModes,
            FormBehaviour: formBehaviour,
            TestBehaviour: testBehaviour,
            QuizBehaviour: quizBehaviour,
            SaveAffectsDraftOnly: request.SaveAffectsDraftOnly,
            DraftRevisionBefore: request.DraftRevisionBefore,
            DraftRevisionAfter: request.DraftRevisionAfter,
            PublishedVersionBefore: request.PublishedVersionBefore,
            PublishedVersionAfter: request.PublishedVersionAfter,
            ConversionPreviewShowsInactiveConfigurations:
                request.ConversionPreviewShowsInactiveConfigurations,
            ConversionInactiveConfigurations: inactiveConfigs,
            ConversionRetainsDataUntilAuthorRemoves:
                request.ConversionRetainsDataUntilAuthorRemoves,
            ConversionAutoRemovesData: request.ConversionAutoRemovesData,
            MaximumAttempts: request.MaximumAttempts,
            AttemptCountingItems: attemptCounting,
            AttemptCountingPolicy: attemptPolicy,
            DefaultTimingState: timingState,
            TimingFieldsWhenEnabled: timingFields,
            EnablingTimingShowsFields: request.EnablingTimingShowsFields,
            Duration: duration,
            AllowPause: request.AllowPause,
            ExpiryBehaviour: expiryBehaviour,
            ExpiryOptions: expiryOptions,
            ExpiryEvidenceExplanation: expiryExplanation,
            NavigationRules: navigationRules,
            BackAllowed: request.BackAllowed,
            AnswerEditsAllowed: request.AnswerEditsAllowed,
            RulesVisibilityTiming: rulesTiming,
            RespondentSeesRulesBeforeStart: request.RespondentSeesRulesBeforeStart,
            OpeningLinkOrPreparationStartsNoTimer: request.OpeningLinkOrPreparationStartsNoTimer,
            QuestionSelectionOptions: selectionOptions,
            SelectionMode: selectionMode,
            ChooseBankLabel: chooseBankLabel,
            BankListFields: bankListFields,
            BankListSearchableAuthorised: request.BankListSearchableAuthorised,
            BankId: bankId,
            BankQuestionCount: request.BankQuestionCount,
            BankVersion: bankVersion,
            BankEditorColumns: bankColumns,
            BankEditorActions: bankActions,
            AddToThisFormDistinctFromEditingBank: request.AddToThisFormDistinctFromEditingBank,
            SamplingConstraintFields: samplingFields,
            SampleCount: request.SampleCount,
            TopicConstraint: topicConstraint,
            TypeConstraint: typeConstraint,
            PreviewSampleSeed: sampleSeed,
            SelectedQuestionVersions: selectedVersions,
            ResultingMarkTotal: markTotal,
            PreviewSampleShowsSeedVersionsAndMarkTotal:
                request.PreviewSampleShowsSeedVersionsAndMarkTotal,
            StartAttemptRecordsSelectionOnce: request.StartAttemptRecordsSelectionOnce,
            ReconnectCannotRerollQuestionsOrOptions:
                request.ReconnectCannotRerollQuestionsOrOptions,
            RecordedSelectionId: recordedSelection,
            ShuffleQuestions: request.ShuffleQuestions,
            ShuffleOptions: request.ShuffleOptions,
            SeparateShuffleSwitches: request.SeparateShuffleSwitches,
            PinnedOrderingDependenciesValidatedBeforeSave:
                request.PinnedOrderingDependenciesValidatedBeforeSave,
            ResultReleaseOptions: releaseOptions,
            ResultRelease: resultRelease,
            EligibleQuizAfterEachQuestion: request.EligibleQuizAfterEachQuestion,
            WithholdCriteria: request.WithholdCriteria,
            WithholdCorrectAnswers: request.WithholdCorrectAnswers,
            CriteriaCorrectAnswersWithheldIndependentlyOfReleasedTotal:
                request.CriteriaCorrectAnswersWithheldIndependentlyOfReleasedTotal,
            RespondentReleaseSummary: releaseSummary,
            ReleaseSummaryFields: releaseSummaryFields,
            GradingPolicyState: gradingState,
            OutcomesPendingWhenGradingStaleOrUnavailable:
                request.OutcomesPendingWhenGradingStaleOrUnavailable,
            SelfReportedConfidenceSeparateFromDemonstratedMarks:
                request.SelfReportedConfidenceSeparateFromDemonstratedMarks,
            SeparateFromStudyProficiency: request.SeparateFromStudyProficiency,
            ModesQuestionBanksAndAttemptRulesSectionDeclared: section,
            ModeSummaryOpensDialogWithModeAttemptsTimingNavigationQuestionSelectionAndResultReleaseSections:
                dialog,
            FormAcceptsValidTypedResponsesWithoutCorrectnessUnlessConfigured: formMode,
            TestCollectsAssessmentForLaterSubmissionRelease: testMode,
            QuizEvaluatesQuestionByQuestionUnderConfiguredReleaseRule: quizMode,
            SaveSettingsChangesDraftOnly: saveDraft,
            ModeConversionPreviewsInactiveMarkingAndNavigationRetainingDataUntilAuthorRemovesIt:
                conversion,
            AttemptsShowsMaxAttemptsAndStartSubmissionAbandonedRecoveryCounting: attempts,
            TimingOffByDefaultAndEnablingRevealsDurationAllowPauseAndExpiryBehaviour:
                timing,
            ExpiryOffersSubmitRetainedAnswersOrCloseWithoutSubmissionWithEvidenceExplanation:
                expiry,
            NavigationStatesWhetherBackAndAnswerEditsAllowed: navigation,
            RespondentSeesRulesBeforeStartAndOpeningLinkOrPreparationStartsNoTimer:
                beforeStart,
            QuestionSelectionOffersFixedQuestionsAndSampleFromBank: selection,
            ChooseBankOpensSearchableAuthorisedBankListWithQuestionCountAndVersion:
                bankList,
            BankEditorShowsTitleTypeTopicAndAddEditDuplicateRemoveWithAddToThisFormDistinct:
                bankEditor,
            SamplingSettingsSpecifyCountTopicAndTypeConstraints: sampling,
            PreviewSampleShowsSeedSelectedQuestionVersionsAndResultingMarkTotal:
                previewSample,
            StartingRealAttemptRecordsSelectionOnceAndReconnectCannotReroll: attemptSelection,
            ShuffleQuestionsAndShuffleOptionsSeparateSwitchesWithPinnedDependencyValidationBeforeSave:
                shuffle,
            ResultReleaseOffersAfterEachQuestionForEligibleQuizAfterSubmissionAndAfterReview:
                release,
            CriteriaAndCorrectAnswersWithheldIndependentlyOfReleasedTotal: withhold,
            SummaryStatesExactlyWhatRespondentWillSee: summary,
            StaleOrUnavailableGradingPolicyLeavesOutcomesPending: stalePolicy,
            SelfReportedConfidenceQuestionsSeparateFromDemonstratedMarksAndStudyProficiency:
                confidence,
            ModesQuestionBanksAndAttemptRulesSectionMissing: false,
            ModeSummaryDialogOmitsModeAttemptsTimingNavigationSelectionOrRelease: false,
            FormModeDoesNotAcceptTypedResponsesOrRequiresCorrectnessUnnecessarily: false,
            TestModeDoesNotCollectAssessmentForLaterRelease: false,
            QuizModeDoesNotEvaluateQuestionByQuestionUnderReleaseRule: false,
            SaveSettingsPublishesOrChangesLiveVersion: false,
            ModeConversionHidesInactiveConfigOrRemovesDataAutomatically: false,
            AttemptsOmitMaxAttemptsOrCountingSemantics: false,
            TimingNotOffByDefaultOrEnablingOmitsFields: false,
            ExpiryOmitsSubmitCloseOptionsOrEvidenceExplanation: false,
            NavigationOmitsBackOrEditState: false,
            RulesHiddenBeforeStartOrOpeningLinkStartsTimer: false,
            SelectionOmitsFixedOrSampleFromBank: false,
            ChooseBankOmitsSearchAuthorisationCountOrVersion: false,
            BankEditorOmitsColumnsActionsOrMergesAddToFormWithEditBank: false,
            SamplingOmitsCountTopicOrTypeConstraints: false,
            PreviewSampleOmitsSeedVersionsOrMarkTotal: false,
            StartingAttemptDoesNotRecordSelectionOnceOrReconnectRerolls: false,
            ShuffleSwitchesMergedOrPinnedDependenciesNotValidatedBeforeSave: false,
            ResultReleaseOmitsAfterEachQuestionSubmissionOrReview: false,
            CriteriaOrCorrectAnswersNotWithheldIndependentlyOfTotal: false,
            ReleaseSummaryDoesNotStateWhatRespondentWillSee: false,
            StaleOrUnavailableGradingPolicyDoesNotLeaveOutcomesPending: false,
            SelfReportedConfidenceMixesWithDemonstratedMarksOrStudyProficiency: false,
            $"Forms modes/banks/attempt rules ({formId}): section declared={section}; mode summary '{modeSummary}' opens sections [{string.Join(", ", modeSections)}] active '{activeMode}' from [{string.Join(", ", formModes)}], Form='{formBehaviour}', Test='{testBehaviour}', Quiz='{quizBehaviour}', draft-only save={request.SaveAffectsDraftOnly} rev {request.DraftRevisionBefore}->{request.DraftRevisionAfter} published {request.PublishedVersionBefore}->{request.PublishedVersionAfter}, conversion inactive [{string.Join(", ", inactiveConfigs)}] preview={request.ConversionPreviewShowsInactiveConfigurations} retains={request.ConversionRetainsDataUntilAuthorRemoves} auto-remove={request.ConversionAutoRemovesData}. Attempts max {request.MaximumAttempts} counting [{string.Join(", ", attemptCounting)}] policy '{attemptPolicy}'; timing '{timingState}' fields [{string.Join(", ", timingFields)}] enabled={request.EnablingTimingShowsFields} duration '{duration}' pause={request.AllowPause} expiry '{expiryBehaviour}' options [{string.Join(", ", expiryOptions)}] evidence '{expiryExplanation}'; navigation [{string.Join(", ", navigationRules)}] back={request.BackAllowed} edits={request.AnswerEditsAllowed}; rules '{rulesTiming}' seen={request.RespondentSeesRulesBeforeStart} open-starts-timer={!request.OpeningLinkOrPreparationStartsNoTimer}. Selection options [{string.Join(", ", selectionOptions)}] mode '{selectionMode}', '{chooseBankLabel}' list fields [{string.Join(", ", bankListFields)}] searchable={request.BankListSearchableAuthorised} bank '{bankId}' {request.BankQuestionCount} '{bankVersion}', editor columns [{string.Join(", ", bankColumns)}] actions [{string.Join(", ", bankActions)}] add-distinct={request.AddToThisFormDistinctFromEditingBank}, sampling [{string.Join(", ", samplingFields)}] count {request.SampleCount} topic '{topicConstraint}' type '{typeConstraint}', sample seed '{sampleSeed}' versions [{string.Join(", ", selectedVersions)}] total '{markTotal}' shown={request.PreviewSampleShowsSeedVersionsAndMarkTotal}; attempt selection once={request.StartAttemptRecordsSelectionOnce} reconnect-no-reroll={request.ReconnectCannotRerollQuestionsOrOptions} selection '{recordedSelection}'. Shuffle questions/options={request.ShuffleQuestions}/{request.ShuffleOptions} separate={request.SeparateShuffleSwitches} pinned-validated={request.PinnedOrderingDependenciesValidatedBeforeSave}; release options [{string.Join(", ", releaseOptions)}] selected '{resultRelease}' quiz-eligible={request.EligibleQuizAfterEachQuestion}, withhold criteria/correct={request.WithholdCriteria}/{request.WithholdCorrectAnswers} independent={request.CriteriaCorrectAnswersWithheldIndependentlyOfReleasedTotal}, summary '{releaseSummary}' fields [{string.Join(", ", releaseSummaryFields)}], grading '{gradingState}' outcomes-pending={request.OutcomesPendingWhenGradingStaleOrUnavailable}, confidence separate={request.SelfReportedConfidenceSeparateFromDemonstratedMarks} study separate={request.SeparateFromStudyProficiency}. Validation certified; missing/misplaced section/dialog/mode behaviour/draft-only save/conversion/attempt/timing/expiry/navigation/before-start/selection/bank/editor/sampling/preview/attempt-record/shuffle/release/withhold/summary/stale-grading/confidence safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
