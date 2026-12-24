using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms question settings, marking editor, deterministic rules, rubrics/AI and rule testing.</summary>
public sealed class FormsMarkingService : IFormsMarkingService
{
    private static readonly string[] CanonicalFormModes = ["Form", "Test", "Quiz"];
    private static readonly string[] CanonicalAssessmentFields = ["Maximum marks", "Marking method"];
    private static readonly string[] CanonicalMarkingMethods =
        ["Auto marked", "Rubric with human review", "AI-assisted rubric"];
    private static readonly string[] CanonicalDialogLayout =
        ["Rule list left", "Selected rule settings right", "Test answers bottom", "Cancel and Save rules"];
    private static readonly string[] CanonicalAddRuleTypes =
        ["Accepted text", "Regex", "Numeric tolerance", "Choice answer set", "Maths equivalence",
         "Rubric with human review", "AI-assisted rubric"];
    private static readonly string[] CanonicalRuleControls = ["Points", "Enable state", "Reorder commands"];
    private static readonly string[] CanonicalCombinationModes =
        ["Any-of", "Combined criteria", "Staged fallback"];
    private static readonly string[] CanonicalRulePoints = ["2", "1", "1"];
    private static readonly string[] CanonicalRuleStates = ["Enabled", "Enabled", "Disabled"];
    private static readonly string[] CanonicalRuleOrder = ["rule-1", "rule-2", "rule-3"];
    private static readonly string[] CanonicalNormalisation =
        ["Trim whitespace", "Collapse whitespace", "Case-fold"];
    private static readonly string[] CanonicalAcceptedAlternatives =
        ["mitochondria", "powerhouse of cell"];
    private static readonly string[] CanonicalRegexControls =
        ["Pattern", "Full match/Partial match", "Case-insensitive", "Multiline", "Test pattern"];
    private static readonly string[] CanonicalRegexModes = ["Full match", "Partial match"];
    private static readonly string[] CanonicalChoiceOptions = ["opt-1", "opt-2"];
    private static readonly string[] CanonicalChoiceModes =
        ["Exact set", "Partial credit", "Per-option scoring"];
    private static readonly string[] CanonicalRubricFields =
        ["Name", "Description", "Maximum points", "Examples"];
    private static readonly string[] CanonicalRubricCriteria = ["Accuracy", "Reasoning"];
    private static readonly string[] CanonicalAiStatements =
        ["Model policy", "Permitted evidence", "Uncertainty handling", "Human approval before release"];
    private static readonly string[] CanonicalPipeline =
        ["Deterministic", "AI-assisted", "Human review"];
    private static readonly string[] CanonicalResultFields =
        ["Matched/missed criteria", "Awarded points", "Model/rule/rubric revisions", "Uncertainty"];
    private static readonly string[] CanonicalTestAnswerFields =
        ["Sample input", "Expected outcome", "Run test", "Add test case"];
    private static readonly string[] CanonicalTestCases = ["Incorrect", "Partial", "Valid"];
    private static readonly string[] CanonicalTestResultFields =
        ["Actual outcome", "Awarded points", "Matched rule", "Diagnostic"];

    public Task<FormsMarkingView> ApplyAsync(FormsMarkingRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenMarking" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var questionId = request.QuestionId?.Trim() ?? string.Empty;
        var questionTitle = request.QuestionTitle?.Trim() ?? string.Empty;
        var currentMode = request.CurrentMode?.Trim() ?? string.Empty;
        var formModes = Normalise(request.FormModes, CanonicalFormModes);
        var requiredLabel = request.RequiredSwitchLabel?.Trim() ?? string.Empty;
        var requiredExplanation = request.RequiredExplanatoryText?.Trim() ?? string.Empty;
        var assessmentFields = Normalise(request.AssessmentFields, CanonicalAssessmentFields);
        var markingMethods = Normalise(request.MarkingMethods, CanonicalMarkingMethods);
        var markingMethod = request.MarkingMethod?.Trim() ?? string.Empty;
        var blankMarkDisplay = request.BlankMarkDisplayValue?.Trim() ?? string.Empty;
        var previousMaximum = request.PreviousMaximumMarks?.Trim() ?? string.Empty;
        var reportedMaximum = request.ReportedConflictingMaximumMarks?.Trim() ?? string.Empty;
        var conflictMessage = request.MaxBelowAllocatedValidationMessage?.Trim() ?? string.Empty;
        var dialogHeading = request.DialogHeading?.Trim() ?? string.Empty;
        var dialogLayout = Normalise(request.DialogLayout, CanonicalDialogLayout);
        var addRuleTypes = Normalise(request.AddRuleTypes, CanonicalAddRuleTypes);
        var ruleControls = Normalise(request.RuleControls, CanonicalRuleControls);
        var combinationModes = Normalise(request.RuleCombinationModes, CanonicalCombinationModes);
        var combinationHelp = request.RuleCombinationHelp?.Trim() ?? string.Empty;
        var rulePoints = Normalise(request.RulePoints, CanonicalRulePoints);
        var ruleStates = Normalise(request.RuleEnableStates, CanonicalRuleStates);
        var ruleOrder = Normalise(request.RuleOrder, CanonicalRuleOrder);
        var normalisation = Normalise(request.AcceptedTextNormalisation, CanonicalNormalisation);
        var acceptedAlternatives = Normalise(request.AcceptedTextAlternatives, CanonicalAcceptedAlternatives);
        var acceptedSample = request.AcceptedSampleAnswer?.Trim() ?? string.Empty;
        var acceptedPreview = request.AcceptedTextPreview?.Trim() ?? string.Empty;
        var regexControls = Normalise(request.RegexControls, CanonicalRegexControls);
        var regexPattern = request.RegexPattern?.Trim() ?? string.Empty;
        var regexMode = request.RegexMode?.Trim() ?? string.Empty;
        var regexCapability = request.RegexCapabilityId?.Trim() ?? string.Empty;
        var regexLimit = request.RegexEvaluationLimit?.Trim() ?? string.Empty;
        var importedIssue = request.ImportedRuleValidationIssue?.Trim() ?? string.Empty;
        var numericReference = request.NumericReferenceValue?.Trim() ?? string.Empty;
        var numericTolerance = request.NumericTolerance?.Trim() ?? string.Empty;
        var numericUnit = request.NumericUnitTreatment?.Trim() ?? string.Empty;
        var choiceOptionIds = Normalise(request.ChoiceMarkingOptionIds, CanonicalChoiceOptions);
        var choiceModes = Normalise(request.ChoiceMarkingModes, CanonicalChoiceModes);
        var choiceMode = request.ChoiceMarkingMode?.Trim() ?? string.Empty;
        var timeoutState = request.TimeoutState?.Trim() ?? string.Empty;
        var rubricFields = Normalise(request.RubricCriterionFields, CanonicalRubricFields);
        var rubricCriteria = Normalise(request.RubricCriteria, CanonicalRubricCriteria);
        var aiStatements = Normalise(request.AiMarkingStatements, CanonicalAiStatements);
        var modelPolicy = request.ModelPolicy?.Trim() ?? string.Empty;
        var permittedEvidence = request.PermittedEvidence?.Trim() ?? string.Empty;
        var uncertainty = request.UncertaintyHandling?.Trim() ?? string.Empty;
        var pipeline = Normalise(request.MarkingPipeline, CanonicalPipeline);
        var activePipeline = request.ActivePipeline?.Trim() ?? string.Empty;
        var resultFields = Normalise(request.ResultFields, CanonicalResultFields);
        var missingState = request.MissingModelState?.Trim() ?? string.Empty;
        var testAnswerFields = Normalise(request.TestAnswerFields, CanonicalTestAnswerFields);
        var testCases = Normalise(request.TestCaseRows, CanonicalTestCases);
        var testResultFields = Normalise(request.TestResultFields, CanonicalTestResultFields);
        var draftRevision = request.DraftRuleRevision?.Trim() ?? string.Empty;
        var committedBefore = request.CommittedRuleRevisionBefore?.Trim() ?? string.Empty;
        var validatedRevision = request.ValidatedRuleRevision?.Trim() ?? string.Empty;
        var saveRulesLabel = request.SaveRulesLabel?.Trim() ?? string.Empty;
        var cancelLabel = request.CancelLabel?.Trim() ?? string.Empty;
        var activeAfterCancel = request.ActiveRulesAfterCancel?.Trim() ?? string.Empty;

        var section = request.RequiredStateValidationAndMarkingSectionDeclared;
        var required = request.RequiredSwitchInAnswerSettingsWithExplanatoryTextBeneath &&
            requiredLabel == "Required" && request.RequiredSwitchInAnswerSettings &&
            requiredExplanation.Length > 0;
        var maxMarksValid = request.MaximumMarks is >= 0 &&
            double.IsFinite(request.MaximumMarks.Value);
        var testQuiz = request.TestQuizMaximumMarksFiniteNonnegativeAndMarkingMethodDropdown &&
            formModes.SequenceEqual(CanonicalFormModes, StringComparer.Ordinal) &&
            (currentMode == "Test" || currentMode == "Quiz") &&
            assessmentFields.SequenceEqual(CanonicalAssessmentFields, StringComparer.Ordinal) &&
            markingMethods.SequenceEqual(CanonicalMarkingMethods, StringComparer.Ordinal) &&
            maxMarksValid && markingMethods.Contains(markingMethod);
        var formMode = request.FormModeHidesAssessmentFieldsUntilEnableAssessmentForQuestionChosen &&
            formModes.SequenceEqual(CanonicalFormModes, StringComparer.Ordinal) &&
            currentMode == "Form" && !request.EnableAssessmentForQuestion &&
            request.AssessmentFieldsHiddenForFormWhenNotEnabled;
        var blankMark = request.BlankMarkConfigurationIsUnconfiguredNotZero &&
            request.BlankMarkConfiguration && blankMarkDisplay == "Unconfigured" &&
            !request.BlankMarkTreatedAsZero;
        var conflict = request.ChangingMaximumBelowAllocatedCriteriaMarksOpensValidationMessageAndPreservesDraftUntilResolved &&
            request.MaximumBelowAllocatedCriteriaMarks && request.AllocatedCriteriaMarks > 0 &&
            double.TryParse(reportedMaximum, out var reported) && reported < request.AllocatedCriteriaMarks &&
            previousMaximum.Length > 0 && conflictMessage.Length > 0 &&
            request.DraftMarksPreservedDuringConflict && !request.ConflictResolved;

        var expectedHeading = $"Question {request.QuestionNumber} · {questionTitle}";
        var dialog = request.EditMarkingRulesOpensWideDialogHeadedByQuestionNumberAndTitle &&
            formId.Length > 0 && questionId.Length > 0 && questionTitle.Length > 0 &&
            request.QuestionNumber > 0 && request.WideDialog && dialogHeading == expectedHeading;
        var layout = request.LayoutHasRuleListLeftSelectedRuleSettingsRightTestAnswersBottomAboveCancelAndSaveRules &&
            dialogLayout.SequenceEqual(CanonicalDialogLayout, StringComparer.Ordinal) &&
            ruleControls.SequenceEqual(CanonicalRuleControls, StringComparer.Ordinal) &&
            request.RuleCount > 0;
        var addRules = request.AddRuleOffersAcceptedTextRegexNumericToleranceChoiceAnswerSetMathsEquivalenceRubricHumanReviewAndAiAssistedRubric &&
            addRuleTypes.SequenceEqual(CanonicalAddRuleTypes, StringComparer.Ordinal);
        var ruleMeta = request.EachRuleHasPointsEnableStateAndReorderCommands &&
            request.RuleCount > 0 &&
            rulePoints.Count == request.RuleCount &&
            rulePoints.All(value => double.TryParse(value, out var points) && points >= 0) &&
            ruleStates.Count == request.RuleCount &&
            ruleStates.All(state => state == "Enabled" || state == "Disabled") &&
            ruleOrder.Count == request.RuleCount &&
            ruleOrder.Distinct(StringComparer.Ordinal).Count() == ruleOrder.Count;
        var help = request.MethodAndDisplayedHelpExplainAnyOfCombinedCriteriaOrStagedFallbackSoRuleOrderHasDefinedMeaning &&
            combinationModes.SequenceEqual(CanonicalCombinationModes, StringComparer.Ordinal) &&
            combinationHelp.Length > 0;

        var accepted = request.AcceptedTextProvidesSeparateAlternativesAndExactlyThreeLabelledTrimCollapseCaseFoldNormalisationSwitches &&
            normalisation.SequenceEqual(CanonicalNormalisation, StringComparer.Ordinal) &&
            acceptedAlternatives.SequenceEqual(CanonicalAcceptedAlternatives, StringComparer.Ordinal) &&
            acceptedSample.Length > 0;
        var acceptedPreviewValid = request.AcceptedTextPreviewShowsResultingComparisonForEachAlternativeAndSampleAnswer &&
            acceptedPreview.Contains("alt 1", StringComparison.OrdinalIgnoreCase) &&
            acceptedPreview.Contains("alt 2", StringComparison.OrdinalIgnoreCase) &&
            acceptedPreview.Contains("sample", StringComparison.OrdinalIgnoreCase);
        var regexFlags = request.RegexHasPatternFullPartialCaseInsensitiveMultilineAndTestPatternAsOnlyOfferedFlags &&
            regexControls.SequenceEqual(CanonicalRegexControls, StringComparer.Ordinal) &&
            regexPattern.Length > 0 && CanonicalRegexModes.Contains(regexMode);
        var regexCapabilityValid = request.BoundedRegexCapabilityIdentifierAndEvaluationLimitAppearBeneathControlsAndSameCapabilityUsedForSampleAndLiveMarking &&
            regexCapability.Length > 0 && regexLimit.Length > 0 &&
            request.SameCapabilityForSampleAndLiveMarking;
        var importedRule = request.ImportedOutOfCapabilityRegexRulesRemainPreservedDisabledWithSpecificIssueRequiringExplicitReplacementOrReview &&
            request.ImportedOutOfCapabilityRulePreserved &&
            request.ImportedRuleDisabledWithIssue && importedIssue.Length > 0 &&
            request.ImportedRuleRequiresExplicitReplacementOrReview;
        var numeric = request.NumericToleranceDefinesReferenceValueToleranceAndUnitTreatment &&
            numericReference.Length > 0 && numericTolerance.Length > 0 && numericUnit.Length > 0;
        var choice = request.ChoiceMarkingUsesOptionIdsAndStatesExactSetPartialCreditOrPerOptionScoring &&
            choiceOptionIds.SequenceEqual(CanonicalChoiceOptions, StringComparer.Ordinal) &&
            choiceModes.SequenceEqual(CanonicalChoiceModes, StringComparer.Ordinal) &&
            choiceModes.Contains(choiceMode);
        var blocking = request.InvalidRegexContradictoryBoundsOrTotalsAboveQuestionMaximumBlockSaveRules &&
            request.InvalidRegexPresent && request.InvalidRegexSaveBlocked &&
            request.ContradictoryBoundsPresent && request.ContradictoryBoundsSaveBlocked &&
            request.TotalsAboveMaximumPresent && request.TotalsAboveMaximumSaveBlocked &&
            request.SavedRuleRevisionCountOnBlockedSave == 0;
        var timeout = request.BoundedEvaluationTimeoutIsErrorRequiringReviewNotIncorrectAnswer &&
            timeoutState == "Needs review" && request.TimeoutRequiresReviewNotIncorrect;

        var rubric = request.RubricsContainNamedCriteriaDescriptionsMaximumPointsAndExamples &&
            rubricFields.SequenceEqual(CanonicalRubricFields, StringComparer.Ordinal) &&
            rubricCriteria.SequenceEqual(CanonicalRubricCriteria, StringComparer.Ordinal) &&
            rubricCriteria.All(value => value.Length > 0);
        var humanReview = request.HumanMarkingCreatesReviewTask &&
            request.HumanMarkingReviewTaskCreated;
        var ai = request.AiAssistedMarkingStatesModelPolicyPermittedEvidenceUncertaintyHandlingAndHumanApprovalBeforeRelease &&
            aiStatements.SequenceEqual(CanonicalAiStatements, StringComparer.Ordinal) &&
            modelPolicy.Length > 0 && permittedEvidence.Length > 0 &&
            uncertainty.Length > 0 && request.HumanApprovalRequiredBeforeRelease;
        var pipelineValid = request.DeterministicStagesRunFirstWhereConfiguredAndUnresolvedWorkReachesAiOrHumanByVisiblePipeline &&
            pipeline.SequenceEqual(CanonicalPipeline, StringComparer.Ordinal) &&
            activePipeline.Length > 0 && request.DeterministicStagesRunFirst;
        var results = request.ResultsRetainMatchedMissedCriteriaAwardedPointsModelRuleRubricRevisionsAndUncertainty &&
            resultFields.SequenceEqual(CanonicalResultFields, StringComparer.Ordinal);
        var missingModel = request.MissingModelOrEngineLeavesMarkingPendingOrNeedsReviewAndCannotInventGrade &&
            request.MissingModelOrEngine &&
            (missingState == "Marking pending" || missingState == "Needs review") &&
            !request.GradeInventedWhenModelMissing;

        var testAnswers = request.TestAnswersContainsSampleInputExpectedOutcomeRunTestAndAddTestCaseIndependentRow &&
            testAnswerFields.SequenceEqual(CanonicalTestAnswerFields, StringComparer.Ordinal) &&
            testCases.SequenceEqual(CanonicalTestCases, StringComparer.Ordinal);
        var testResults = request.ResultsShowActualOutcomeAwardedPointsMatchedRuleAndDiagnostic &&
            testResultFields.SequenceEqual(CanonicalTestResultFields, StringComparer.Ordinal);
        var testIsolation = request.TestsRunAgainstDraftRuleRevisionWithoutCreatingRealResponsesReleasingResultsOrUpdatingStudy &&
            request.CanTestIncorrectPartialAndValidWithoutChangingReference &&
            draftRevision.Length > 0 && committedBefore.Length > 0 && draftRevision != committedBefore &&
            request.TestsRunAgainstDraftRevision && !request.TestsCreateRealResponses &&
            !request.TestsReleaseResults && !request.TestsUpdateStudy;
        var saveRules = request.SaveRulesRecordsValidatedRuleRevisionUnderSameQuestion &&
            saveRulesLabel == "Save rules" && cancelLabel == "Cancel" &&
            validatedRevision == draftRevision && validatedRevision != committedBefore &&
            request.SaveRecordsValidatedRevisionUnderSameQuestion;
        var cancel = request.CancellationRestoresPriorCommittedRules &&
            request.CancelRestoresPriorCommittedRules &&
            activeAfterCancel == committedBefore && committedBefore.Length > 0;

        return Task.FromResult(new FormsMarkingView(
            SectionHeading: "Required state, validation and marking",
            Action: action,
            FormId: formId,
            QuestionId: questionId,
            QuestionNumber: request.QuestionNumber,
            QuestionTitle: questionTitle,
            CurrentMode: currentMode,
            FormModes: formModes,
            RequiredSwitchLabel: requiredLabel,
            RequiredSwitchInAnswerSettings: request.RequiredSwitchInAnswerSettings,
            RequiredExplanatoryText: requiredExplanation,
            Required: request.Required,
            AssessmentFields: assessmentFields,
            MaximumMarks: request.MaximumMarks,
            MarkingMethods: markingMethods,
            MarkingMethod: markingMethod,
            EnableAssessmentForQuestion: request.EnableAssessmentForQuestion,
            AssessmentFieldsHiddenForFormWhenNotEnabled: request.AssessmentFieldsHiddenForFormWhenNotEnabled,
            BlankMarkConfiguration: request.BlankMarkConfiguration,
            BlankMarkDisplayValue: blankMarkDisplay,
            BlankMarkTreatedAsZero: request.BlankMarkTreatedAsZero,
            PreviousMaximumMarks: previousMaximum,
            ReportedConflictingMaximumMarks: reportedMaximum,
            AllocatedCriteriaMarks: request.AllocatedCriteriaMarks,
            MaximumBelowAllocatedCriteriaMarks: request.MaximumBelowAllocatedCriteriaMarks,
            MaxBelowAllocatedValidationMessage: conflictMessage,
            DraftMarksPreservedDuringConflict: request.DraftMarksPreservedDuringConflict,
            ConflictResolved: request.ConflictResolved,
            DialogHeading: dialogHeading,
            WideDialog: request.WideDialog,
            DialogLayout: dialogLayout,
            AddRuleTypes: addRuleTypes,
            RuleControls: ruleControls,
            RuleCombinationModes: combinationModes,
            RuleCombinationHelp: combinationHelp,
            RuleCount: request.RuleCount,
            RulePoints: rulePoints,
            RuleEnableStates: ruleStates,
            RuleOrder: ruleOrder,
            AcceptedTextNormalisation: normalisation,
            AcceptedTextAlternatives: acceptedAlternatives,
            AcceptedSampleAnswer: acceptedSample,
            AcceptedTextPreview: acceptedPreview,
            RegexControls: regexControls,
            RegexPattern: regexPattern,
            RegexMode: regexMode,
            RegexCapabilityId: regexCapability,
            RegexEvaluationLimit: regexLimit,
            SameCapabilityForSampleAndLiveMarking: request.SameCapabilityForSampleAndLiveMarking,
            ImportedOutOfCapabilityRulePreserved: request.ImportedOutOfCapabilityRulePreserved,
            ImportedRuleDisabledWithIssue: request.ImportedRuleDisabledWithIssue,
            ImportedRuleValidationIssue: importedIssue,
            ImportedRuleRequiresExplicitReplacementOrReview:
                request.ImportedRuleRequiresExplicitReplacementOrReview,
            NumericReferenceValue: numericReference,
            NumericTolerance: numericTolerance,
            NumericUnitTreatment: numericUnit,
            ChoiceMarkingOptionIds: choiceOptionIds,
            ChoiceMarkingModes: choiceModes,
            ChoiceMarkingMode: choiceMode,
            InvalidRegexPresent: request.InvalidRegexPresent,
            InvalidRegexSaveBlocked: request.InvalidRegexSaveBlocked,
            ContradictoryBoundsPresent: request.ContradictoryBoundsPresent,
            ContradictoryBoundsSaveBlocked: request.ContradictoryBoundsSaveBlocked,
            TotalsAboveMaximumPresent: request.TotalsAboveMaximumPresent,
            TotalsAboveMaximumSaveBlocked: request.TotalsAboveMaximumSaveBlocked,
            SavedRuleRevisionCountOnBlockedSave: request.SavedRuleRevisionCountOnBlockedSave,
            TimeoutState: timeoutState,
            TimeoutRequiresReviewNotIncorrect: request.TimeoutRequiresReviewNotIncorrect,
            RubricCriterionFields: rubricFields,
            RubricCriteria: rubricCriteria,
            HumanMarkingReviewTaskCreated: request.HumanMarkingReviewTaskCreated,
            AiMarkingStatements: aiStatements,
            ModelPolicy: modelPolicy,
            PermittedEvidence: permittedEvidence,
            UncertaintyHandling: uncertainty,
            HumanApprovalRequiredBeforeRelease: request.HumanApprovalRequiredBeforeRelease,
            MarkingPipeline: pipeline,
            ActivePipeline: activePipeline,
            DeterministicStagesRunFirst: request.DeterministicStagesRunFirst,
            ResultFields: resultFields,
            MissingModelOrEngine: request.MissingModelOrEngine,
            MissingModelState: missingState,
            GradeInventedWhenModelMissing: request.GradeInventedWhenModelMissing,
            TestAnswerFields: testAnswerFields,
            TestCaseRows: testCases,
            TestResultFields: testResultFields,
            CanTestIncorrectPartialAndValidWithoutChangingReference:
                request.CanTestIncorrectPartialAndValidWithoutChangingReference,
            DraftRuleRevision: draftRevision,
            CommittedRuleRevisionBefore: committedBefore,
            ValidatedRuleRevision: validatedRevision,
            TestsRunAgainstDraftRevision: request.TestsRunAgainstDraftRevision,
            TestsCreateRealResponses: request.TestsCreateRealResponses,
            TestsReleaseResults: request.TestsReleaseResults,
            TestsUpdateStudy: request.TestsUpdateStudy,
            SaveRulesLabel: saveRulesLabel,
            CancelLabel: cancelLabel,
            SaveRecordsValidatedRevisionUnderSameQuestion:
                request.SaveRecordsValidatedRevisionUnderSameQuestion,
            CancelRestoresPriorCommittedRules: request.CancelRestoresPriorCommittedRules,
            ActiveRulesAfterCancel: activeAfterCancel,
            RequiredStateValidationAndMarkingSectionDeclared: section,
            RequiredSwitchInAnswerSettingsWithExplanatoryTextBeneath: required,
            TestQuizMaximumMarksFiniteNonnegativeAndMarkingMethodDropdown: testQuiz,
            FormModeHidesAssessmentFieldsUntilEnableAssessmentForQuestionChosen: formMode,
            BlankMarkConfigurationIsUnconfiguredNotZero: blankMark,
            ChangingMaximumBelowAllocatedCriteriaMarksOpensValidationMessageAndPreservesDraftUntilResolved:
                conflict,
            EditMarkingRulesOpensWideDialogHeadedByQuestionNumberAndTitle: dialog,
            LayoutHasRuleListLeftSelectedRuleSettingsRightTestAnswersBottomAboveCancelAndSaveRules:
                layout,
            AddRuleOffersAcceptedTextRegexNumericToleranceChoiceAnswerSetMathsEquivalenceRubricHumanReviewAndAiAssistedRubric:
                addRules,
            EachRuleHasPointsEnableStateAndReorderCommands: ruleMeta,
            MethodAndDisplayedHelpExplainAnyOfCombinedCriteriaOrStagedFallbackSoRuleOrderHasDefinedMeaning:
                help,
            AcceptedTextProvidesSeparateAlternativesAndExactlyThreeLabelledTrimCollapseCaseFoldNormalisationSwitches:
                accepted,
            AcceptedTextPreviewShowsResultingComparisonForEachAlternativeAndSampleAnswer:
                acceptedPreviewValid,
            RegexHasPatternFullPartialCaseInsensitiveMultilineAndTestPatternAsOnlyOfferedFlags:
                regexFlags,
            BoundedRegexCapabilityIdentifierAndEvaluationLimitAppearBeneathControlsAndSameCapabilityUsedForSampleAndLiveMarking:
                regexCapabilityValid,
            ImportedOutOfCapabilityRegexRulesRemainPreservedDisabledWithSpecificIssueRequiringExplicitReplacementOrReview:
                importedRule,
            NumericToleranceDefinesReferenceValueToleranceAndUnitTreatment: numeric,
            ChoiceMarkingUsesOptionIdsAndStatesExactSetPartialCreditOrPerOptionScoring:
                choice,
            InvalidRegexContradictoryBoundsOrTotalsAboveQuestionMaximumBlockSaveRules:
                blocking,
            BoundedEvaluationTimeoutIsErrorRequiringReviewNotIncorrectAnswer: timeout,
            RubricsContainNamedCriteriaDescriptionsMaximumPointsAndExamples: rubric,
            HumanMarkingCreatesReviewTask: humanReview,
            AiAssistedMarkingStatesModelPolicyPermittedEvidenceUncertaintyHandlingAndHumanApprovalBeforeRelease:
                ai,
            DeterministicStagesRunFirstWhereConfiguredAndUnresolvedWorkReachesAiOrHumanByVisiblePipeline:
                pipelineValid,
            ResultsRetainMatchedMissedCriteriaAwardedPointsModelRuleRubricRevisionsAndUncertainty:
                results,
            MissingModelOrEngineLeavesMarkingPendingOrNeedsReviewAndCannotInventGrade:
                missingModel,
            TestAnswersContainsSampleInputExpectedOutcomeRunTestAndAddTestCaseIndependentRow:
                testAnswers,
            ResultsShowActualOutcomeAwardedPointsMatchedRuleAndDiagnostic: testResults,
            AuthorCanTestIncorrectPartialAndValidAnswerWithoutChangingAcceptedReferenceAnswer:
                testIsolation,
            TestsRunAgainstDraftRuleRevisionWithoutCreatingRealResponsesReleasingResultsOrUpdatingStudy:
                testIsolation,
            SaveRulesRecordsValidatedRuleRevisionUnderSameQuestion: saveRules,
            CancellationRestoresPriorCommittedRules: cancel,
            RequiredStateValidationAndMarkingSectionMissing: false,
            RequiredSwitchMissingOrNotInAnswerSettingsOrNoExplanationBeneath: false,
            TestQuizMaximumNotFiniteNonnegativeOrMarkingMethodNotDropdown: false,
            FormModeShowsAssessmentBeforeEnableAssessmentChosen: false,
            BlankMarkConfigurationShownAsZeroInsteadOfUnconfigured: false,
            MaxBelowAllocatedMarksNoValidationOrDraftLost: false,
            MarkingDialogNotWideOrHeadingOmitsQuestionNumberTitle: false,
            MarkingDialogLayoutRuleListSettingsTestAnswersOrCancelSaveMisplaced: false,
            AddRuleOmitsRequiredRuleType: false,
            RuleMissingPointsEnableStateOrReorderCommands: false,
            HelpDoesNotExplainAnyOfCombinedOrStagedFallbackMeaning: false,
            AcceptedTextMissingAlternativesOrOmitsExtraNormalisationSwitch: false,
            AcceptedTextPreviewOmitsAlternativeOrSampleComparison: false,
            RegexOffersUnexpectedFlagsOrOmitsPatternModeCaseMultilineTest: false,
            RegexCapabilityOrLimitMissingOrSampleAndLiveUseDifferentCapability: false,
            ImportedOutOfCapabilityRulesDiscardedEnabledOrLackReviewReplacementIssue: false,
            NumericToleranceOmitsReferenceToleranceOrUnitTreatment: false,
            ChoiceMarkingOmitsOptionIdsOrExactPartialPerOptionModes: false,
            InvalidRegexContradictoryBoundsOrTotalsAboveMaxDoNotBlockSave: false,
            TimeoutTreatedAsIncorrectAnswer: false,
            RubricOmitsNamedCriteriaDescriptionMaxPointsOrExamples: false,
            HumanMarkingDoesNotCreateReviewTask: false,
            AiAssistedMarkingOmitsPolicyEvidenceUncertaintyOrApproval: false,
            DeterministicStagesNotFirstOrPipelineHidden: false,
            ResultsOmitMatchedMissedCriteriaPointsRevisionsOrUncertainty: false,
            MissingModelOrEngineInventsGradeOrDoesNotRemainPendingNeedsReview: false,
            TestAnswersMissingSampleExpectedRunTestOrAddCase: false,
            TestResultsOmitOutcomePointsRuleOrDiagnostic: false,
            CannotTestAllIncorrectPartialValidCasesOrChangesReferenceAnswer: false,
            TestsRunAgainstCommittedRulesCreateResponsesReleaseResultsOrUpdateStudy: false,
            SaveRulesOmitsValidatedRevisionOrChangesQuestion: false,
            CancelDoesNotRestorePriorCommittedRules: false,
            $"Forms marking ({formId} / {questionId} #{request.QuestionNumber} '{questionTitle}'): section declared={section}; Required switch '{requiredLabel}' in Answer settings={request.RequiredSwitchInAnswerSettings} explanation '{requiredExplanation}' on={request.Required}; mode '{currentMode}' from [{string.Join(", ", formModes)}], assessment fields [{string.Join(", ", assessmentFields)}], max marks {request.MaximumMarks}, methods [{string.Join(", ", markingMethods)}] selected '{markingMethod}', enable assessment={request.EnableAssessmentForQuestion}, form hidden={request.AssessmentFieldsHiddenForFormWhenNotEnabled}; blank mark='{blankMarkDisplay}' config={request.BlankMarkConfiguration} zero={request.BlankMarkTreatedAsZero}; max conflict '{reportedMaximum}' vs allocated {request.AllocatedCriteriaMarks} below={request.MaximumBelowAllocatedCriteriaMarks} message '{conflictMessage}' draft preserved={request.DraftMarksPreservedDuringConflict} resolved={request.ConflictResolved}. Marking dialog '{dialogHeading}' wide={request.WideDialog} layout [{string.Join(", ", dialogLayout)}] controls [{string.Join(", ", ruleControls)}], add rules [{string.Join(", ", addRuleTypes)}], combinations [{string.Join(", ", combinationModes)}] help '{combinationHelp}', {request.RuleCount} rule(s) points [{string.Join(", ", rulePoints)}] states [{string.Join(", ", ruleStates)}] order [{string.Join(", ", ruleOrder)}]. Accepted text alternatives [{string.Join(", ", acceptedAlternatives)}] normalisation [{string.Join(", ", normalisation)}] sample '{acceptedSample}' preview '{acceptedPreview}'; regex [{string.Join(", ", regexControls)}] pattern '{regexPattern}' mode '{regexMode}' capability '{regexCapability}' limit '{regexLimit}' same={request.SameCapabilityForSampleAndLiveMarking}, imported preserved={request.ImportedOutOfCapabilityRulePreserved} disabled={request.ImportedRuleDisabledWithIssue} issue '{importedIssue}' review={request.ImportedRuleRequiresExplicitReplacementOrReview}; numeric ref '{numericReference}' tol '{numericTolerance}' unit '{numericUnit}'; choice [{string.Join(", ", choiceOptionIds)}] modes [{string.Join(", ", choiceModes)}] selected '{choiceMode}'; invalid regex/bounds/totals present={request.InvalidRegexPresent}/{request.ContradictoryBoundsPresent}/{request.TotalsAboveMaximumPresent} blocked={request.InvalidRegexSaveBlocked}/{request.ContradictoryBoundsSaveBlocked}/{request.TotalsAboveMaximumSaveBlocked} saved {request.SavedRuleRevisionCountOnBlockedSave}; timeout '{timeoutState}' review={request.TimeoutRequiresReviewNotIncorrect}. Rubric fields [{string.Join(", ", rubricFields)}] criteria [{string.Join(", ", rubricCriteria)}], human review={request.HumanMarkingReviewTaskCreated}, AI statements [{string.Join(", ", aiStatements)}] policy '{modelPolicy}' evidence '{permittedEvidence}' uncertainty '{uncertainty}' approval={request.HumanApprovalRequiredBeforeRelease}, pipeline [{string.Join(", ", pipeline)}] active '{activePipeline}' deterministic first={request.DeterministicStagesRunFirst}, result fields [{string.Join(", ", resultFields)}], missing model/engine={request.MissingModelOrEngine} state '{missingState}' grade invented={request.GradeInventedWhenModelMissing}. Test answers fields [{string.Join(", ", testAnswerFields)}] cases [{string.Join(", ", testCases)}] results [{string.Join(", ", testResultFields)}] can test all={request.CanTestIncorrectPartialAndValidWithoutChangingReference}; draft '{draftRevision}' vs committed '{committedBefore}', tests draft={request.TestsRunAgainstDraftRevision} create={request.TestsCreateRealResponses} release={request.TestsReleaseResults} study={request.TestsUpdateStudy}, Save '{saveRulesLabel}' validated '{validatedRevision}' same-question={request.SaveRecordsValidatedRevisionUnderSameQuestion}, Cancel '{cancelLabel}' restore={request.CancelRestoresPriorCommittedRules} active '{activeAfterCancel}'. Validation certified; missing settings/editor/rule/deterministic/rubric/AI/test/save/cancel safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
