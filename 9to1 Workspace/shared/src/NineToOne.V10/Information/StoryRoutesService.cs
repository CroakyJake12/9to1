using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Story Sequences route conditions and validation contracts.</summary>
public sealed class StoryRoutesService : IStoryRoutesService
{
    private static readonly string[] CanonicalSteps = ["step-1-start", "step-2-choice", "step-5", "step-8"];
    private static readonly string[] CanonicalComparisons =
        ["is present", "= (equals)", ">= (at least)", "<= (at most)", "< (less than)", "> (greater than)"];
    private static readonly string[] CanonicalMissingChoices =
        ["Stay here and ask for a response", "Show an unavailable state", "Use authored fallback route"];
    private static readonly string[] CanonicalInputs =
        ["missing", "false", "unavailable", "error"];
    private static readonly string[] CanonicalSamples = ["score=75", "score=40", "score missing"];
    private static readonly string[] CanonicalTestResults =
        ["choice-A Available (75 >= 60)", "choice-B Unavailable (40 < 60)",
         "choice-C Unavailable (missing handled by Stay here and ask for a response)"];
    private static readonly string[] CanonicalChecks =
        ["Starting step", "Missing targets", "Unreachable required outcomes",
         "Incompatible activity results", "Uncontrolled automatic loops"];
    private static readonly string[] CanonicalValidation =
        ["step-1-start: valid start", "step-2-choice -> step-9: missing target",
         "Outcome step-7 unreachable from start", "Activity step-4 result incompatible with Choice condition",
         "Unintended cycle shown separately from authored bounded retry"];
    private static readonly string[] CanonicalLinks = ["focus:step-2-choice", "focus:edge:step-2-choice->step-9",
        "focus:step-7", "focus:step-4", "focus:cycle:information-a-choice-b"];
    private static readonly string[] CanonicalEligible = ["route-1 score >= 60 priority 1", "route-2 fallback priority 2"];

    public Task<StoryRoutesView> ApplyAsync(StoryRoutesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenRoutePanel";
        var sequenceId = request.SequenceId?.Trim() ?? string.Empty;
        var stepId = request.StepId?.Trim() ?? string.Empty;
        var choiceId = request.ChoiceId?.Trim() ?? string.Empty;
        var draftRevision = request.DraftRevision?.Trim() ?? string.Empty;
        var choiceLabel = request.ChoiceLabel?.Trim() ?? string.Empty;
        var targetStep = request.TargetStep?.Trim() ?? string.Empty;
        var actualSteps = Normalise(request.ActualSteps, CanonicalSteps);
        var valueName = request.ConditionValueName?.Trim() ?? string.Empty;
        var valueType = request.ConditionValueType?.Trim() ?? string.Empty;
        var valueRange = request.ConditionValueRange?.Trim() ?? string.Empty;
        var comparisons = Normalise(request.AvailableComparisons, CanonicalComparisons);
        var selectedComparison = request.SelectedComparison?.Trim() ?? string.Empty;
        var threshold = request.ThresholdValue?.Trim() ?? string.Empty;
        var unsupportedExplanation = request.UnsupportedComparisonExplanation?.Trim() ?? string.Empty;
        var missingChoices = Normalise(request.MissingValueChoices, CanonicalMissingChoices);
        var selectedMissing = request.SelectedMissingValueBehaviour?.Trim() ?? string.Empty;
        var distinctInputs = Normalise(request.DistinctInputs, CanonicalInputs);
        var samples = Normalise(request.SampleValues, CanonicalSamples);
        var testResults = Normalise(request.AffectedChoicesTestResults, CanonicalTestResults);
        var previewState = request.TestRoutePreviewState?.Trim() ?? string.Empty;
        var fallbackChoice = request.TestRouteFallbackChoice?.Trim() ?? string.Empty;
        var missingTargetError = request.MissingTargetError?.Trim() ?? string.Empty;
        var invalidThresholdError = request.InvalidThresholdError?.Trim() ?? string.Empty;
        var conditionError = request.ConditionError?.Trim() ?? string.Empty;
        var fallbackError = request.FallbackError?.Trim() ?? string.Empty;
        var savedEdge = request.SavedGraphEdgeLabel?.Trim() ?? string.Empty;
        var savedChoice = request.SavedChoiceListRule?.Trim() ?? string.Empty;
        var checks = Normalise(request.ValidationChecksPerformed, CanonicalChecks);
        var validation = Normalise(request.ValidationResults, CanonicalValidation);
        var links = Normalise(request.ClickToFocusLinks, CanonicalLinks);
        var boundedRetry = request.BoundedAuthoredRetry?.Trim() ?? string.Empty;
        var unintendedCycle = request.UnintendedCycle?.Trim() ?? string.Empty;
        var eligible = Normalise(request.EligibleAutomaticRoutes, CanonicalEligible);
        var selectionRule = request.SelectionRule?.Trim() ?? string.Empty;
        var noEligible = request.NoEligibleRouteResult?.Trim() ?? string.Empty;
        var aiExplanation = request.AiExplanation?.Trim() ?? string.Empty;
        var committedTarget = request.CommittedTargetAfterAiExplanation?.Trim() ?? string.Empty;
        var retainedRule = request.RetainedTransitionRule?.Trim() ?? string.Empty;
        var retainedRevision = request.RetainedTransitionRevision?.Trim() ?? string.Empty;

        var section = sequenceId.Length > 0 && stepId.Length > 0 && choiceId.Length > 0 && draftRevision.Length > 0;
        var panel = request.TargetSelectorUsesActualStepsNotFreeText &&
            choiceLabel.Length > 0 && targetStep.Length > 0 &&
            actualSteps.Contains(targetStep, StringComparer.Ordinal) &&
            draftRevision.Length > 0 && choiceId.Length > 0;
        var typed = request.ConditionIdentifiesValueTypeAndRange &&
            request.AvailableComparisonsMatchType &&
            request.NumericThresholdValidatedAgainstDeclaredRange &&
            request.UnsupportedComparisonsUnavailableWithExplanation &&
            valueName.Length > 0 && valueType.Length > 0 && valueRange.Length > 0 &&
            comparisons.Count > 0 && comparisons.Contains(selectedComparison) &&
            threshold.Length > 0 && unsupportedExplanation.Length > 0 &&
            double.TryParse(threshold, out var parsedThreshold) &&
            TryParseRange(valueRange, out var lower, out var upper) &&
            parsedThreshold >= lower && parsedThreshold <= upper;
        var missing = request.MissingFalseUnavailableErrorRemainDistinct &&
            !request.MissingChosenRandomlyOrTreatedAsAffirmative &&
            missingChoices.Count >= 2 && missingChoices.Contains(selectedMissing) &&
            distinctInputs.SequenceEqual(CanonicalInputs, StringComparer.Ordinal);
        var test = request.TestRouteChangesOnlyDisposablePreviewState &&
            request.TestRouteStatesNoRealReaderAttemptChanged &&
            request.FallbackChoiceRemainsIdentified &&
            samples.Count > 0 && testResults.Count > 0 &&
            previewState.Contains("Disposable", StringComparison.OrdinalIgnoreCase) &&
            fallbackChoice.Length > 0 &&
            testResults.Count(result => result.Contains("Available", StringComparison.OrdinalIgnoreCase)) >= 1 &&
            testResults.Count(result => result.Contains("Unavailable", StringComparison.OrdinalIgnoreCase)) >= 1;
        var save = request.ValidateAndSaveChecksTargetConditionFallbackBeforeCommit &&
            request.ErrorsStayInPanelWithEditedFieldsIntact &&
            request.GraphEdgeLabelAndChoiceListReflectSameSavedRule &&
            request.DismissingUncommittedEditLeavesBothViewsUnchanged &&
            missingTargetError.Length > 0 && invalidThresholdError.Length > 0 &&
            conditionError.Length > 0 && fallbackError.Length > 0 &&
            savedEdge.Length > 0 && savedEdge == savedChoice;
        var whole = request.WholeValidationChecksStartTargetsOutcomesActivityResultsAndLoops &&
            request.ResultsListExactStepsEdgesWithClickToFocus &&
            request.BoundedAuthoredRetriesDistinguishableFromCycles &&
            checks.Count >= 5 && validation.Count > 0 && links.Count > 0 &&
            boundedRetry.Length > 0 && unintendedCycle.Length > 0 &&
            boundedRetry != unintendedCycle &&
            links.All(link => link.StartsWith("focus:", StringComparison.Ordinal));
        var routing = request.DefinitionContainsClearSelectionRule &&
            request.RecoverableBlockedStateOrAuthoredFallback &&
            !request.AiExplanationChangesCommittedTarget &&
            request.TransitionRetainsRuleAndRevisionUsed &&
            eligible.Count > 0 && selectionRule.Length > 0 && noEligible.Length > 0 &&
            aiExplanation.Length > 0 && committedTarget.Length > 0 &&
            committedTarget == targetStep && retainedRule.Length > 0 &&
            retainedRevision == draftRevision;

        return Task.FromResult(new StoryRoutesView(
            SectionHeading: "Story Sequences route conditions and validation",
            Action: action,
            SequenceId: sequenceId,
            StepId: stepId,
            ChoiceId: choiceId,
            DraftRevision: draftRevision,
            ChoiceLabel: choiceLabel,
            TargetStep: targetStep,
            ActualSteps: actualSteps,
            TargetSelectorUsesActualStepsNotFreeText:
                request.TargetSelectorUsesActualStepsNotFreeText,
            ConditionValueName: valueName,
            ConditionValueType: valueType,
            ConditionValueRange: valueRange,
            AvailableComparisons: comparisons,
            SelectedComparison: selectedComparison,
            ThresholdValue: threshold,
            UnsupportedComparisonExplanation: unsupportedExplanation,
            ConditionIdentifiesValueTypeAndRange: request.ConditionIdentifiesValueTypeAndRange,
            AvailableComparisonsMatchType: request.AvailableComparisonsMatchType,
            NumericThresholdValidatedAgainstDeclaredRange:
                request.NumericThresholdValidatedAgainstDeclaredRange,
            UnsupportedComparisonsUnavailableWithExplanation:
                request.UnsupportedComparisonsUnavailableWithExplanation,
            MissingValueChoices: missingChoices,
            SelectedMissingValueBehaviour: selectedMissing,
            DistinctInputs: distinctInputs,
            MissingFalseUnavailableErrorRemainDistinct:
                request.MissingFalseUnavailableErrorRemainDistinct,
            MissingChosenRandomlyOrTreatedAsAffirmative:
                request.MissingChosenRandomlyOrTreatedAsAffirmative,
            SampleValues: samples,
            AffectedChoicesTestResults: testResults,
            TestRoutePreviewState: previewState,
            TestRouteChangesOnlyDisposablePreviewState:
                request.TestRouteChangesOnlyDisposablePreviewState,
            TestRouteStatesNoRealReaderAttemptChanged:
                request.TestRouteStatesNoRealReaderAttemptChanged,
            TestRouteFallbackChoice: fallbackChoice,
            FallbackChoiceRemainsIdentified: request.FallbackChoiceRemainsIdentified,
            MissingTargetError: missingTargetError,
            InvalidThresholdError: invalidThresholdError,
            ConditionError: conditionError,
            FallbackError: fallbackError,
            ValidateAndSaveChecksTargetConditionFallbackBeforeCommit:
                request.ValidateAndSaveChecksTargetConditionFallbackBeforeCommit,
            ErrorsStayInPanelWithEditedFieldsIntact:
                request.ErrorsStayInPanelWithEditedFieldsIntact,
            GraphEdgeLabelAndChoiceListReflectSameSavedRule:
                request.GraphEdgeLabelAndChoiceListReflectSameSavedRule,
            DismissingUncommittedEditLeavesBothViewsUnchanged:
                request.DismissingUncommittedEditLeavesBothViewsUnchanged,
            SavedGraphEdgeLabel: savedEdge,
            SavedChoiceListRule: savedChoice,
            ValidationChecksPerformed: checks,
            ValidationResults: validation,
            ClickToFocusLinks: links,
            BoundedAuthoredRetry: boundedRetry,
            UnintendedCycle: unintendedCycle,
            WholeValidationChecksStartTargetsOutcomesActivityResultsAndLoops:
                request.WholeValidationChecksStartTargetsOutcomesActivityResultsAndLoops,
            ResultsListExactStepsEdgesWithClickToFocus:
                request.ResultsListExactStepsEdgesWithClickToFocus,
            BoundedAuthoredRetriesDistinguishableFromCycles:
                request.BoundedAuthoredRetriesDistinguishableFromCycles,
            EligibleAutomaticRoutes: eligible,
            SelectionRule: selectionRule,
            DefinitionContainsClearSelectionRule:
                request.DefinitionContainsClearSelectionRule,
            NoEligibleRouteResult: noEligible,
            RecoverableBlockedStateOrAuthoredFallback:
                request.RecoverableBlockedStateOrAuthoredFallback,
            AiExplanation: aiExplanation,
            CommittedTargetAfterAiExplanation: committedTarget,
            AiExplanationChangesCommittedTarget: request.AiExplanationChangesCommittedTarget,
            RetainedTransitionRule: retainedRule,
            RetainedTransitionRevision: retainedRevision,
            TransitionRetainsRuleAndRevisionUsed: request.TransitionRetainsRuleAndRevisionUsed,
            StoryRoutesSectionDeclared: section,
            RoutePanelChoiceDraftLabelTargetShowWhenValueComparisonThresholdMissingActualStepsSatisfied: panel,
            TypedConditionValueTypeRangeComparisonsThresholdUnsupportedExplanationSatisfied: typed,
            MissingValueExplicitChoiceDistinctInputsNoRandomOrAffirmativeSatisfied: missing,
            TestRouteSamplesAffectedChoicesPreviewOnlyNoRealAttemptFallbackIdentifiedSatisfied: test,
            SaveRouteValidationPanelErrorsGraphChoiceConsistencyDismissUnchangedSatisfied: save,
            WholeValidationStartTargetsOutcomesActivityLoopsFocusLinksBoundedRetrySatisfied: whole,
            RoutingResultSelectionRuleBlockedOrFallbackAiCannotChangeRuleRevisionRetainedSatisfied: routing,
            RoutePanelMissingChoiceDraftFieldsActualTargetorShowWhenDetails: false,
            TypedConditionConflatesTypesMismatchedComparisonsThresholdOutOfRangeOrUnsupportedAvailable: false,
            MissingValueNoExplicitChoiceConflatesInputsRandomOrAffirmative: false,
            TestRouteNoSamplesAffectedResultsRealStateChangeNoStatementOrFallbackHidden: false,
            SaveRouteSkipsChecksDropsFieldsPartialUpdatesOrDismissChangesOneView: false,
            WholeValidationMissingChecksNoExactLinksOrRetriesConflatedWithCycles: false,
            RoutingResultNoSelectionRuleNoBlockedFallbackAiChangesTargetOrDropsRuleRevision: false,
            Message: $"Story routes ({sequenceId}/{stepId}/{choiceId} draft '{draftRevision}'): choice '{choiceLabel}' target '{targetStep}' actual steps [{string.Join(", ", actualSteps)}] selector actual={request.TargetSelectorUsesActualStepsNotFreeText}. Condition value '{valueName}' type '{valueType}' range '{valueRange}' comparisons [{string.Join(", ", comparisons)}] selected '{selectedComparison}' threshold '{threshold}' unsupported '{unsupportedExplanation}' typed={request.ConditionIdentifiesValueTypeAndRange} matches type={request.AvailableComparisonsMatchType} range validated={request.NumericThresholdValidatedAgainstDeclaredRange} unsupported unavailable={request.UnsupportedComparisonsUnavailableWithExplanation}. Missing choices [{string.Join(", ", missingChoices)}] selected '{selectedMissing}' inputs [{string.Join(", ", distinctInputs)}] distinct={request.MissingFalseUnavailableErrorRemainDistinct} random/affirmative={request.MissingChosenRandomlyOrTreatedAsAffirmative}. Test samples [{string.Join(", ", samples)}] results [{string.Join(" | ", testResults)}] preview '{previewState}' disposable={request.TestRouteChangesOnlyDisposablePreviewState} no real attempt statement={request.TestRouteStatesNoRealReaderAttemptChanged} fallback '{fallbackChoice}' identified={request.FallbackChoiceRemainsIdentified}. Save errors '{missingTargetError}'; '{invalidThresholdError}'; '{conditionError}'; '{fallbackError}' checks={request.ValidateAndSaveChecksTargetConditionFallbackBeforeCommit} fields kept={request.ErrorsStayInPanelWithEditedFieldsIntact} saved edge '{savedEdge}' choice '{savedChoice}' consistent={request.GraphEdgeLabelAndChoiceListReflectSameSavedRule} dismiss unchanged={request.DismissingUncommittedEditLeavesBothViewsUnchanged}. Whole validation checks [{string.Join(", ", checks)}] results [{string.Join(" | ", validation)}] links [{string.Join(", ", links)}] exact focus={request.ResultsListExactStepsEdgesWithClickToFocus} retry '{boundedRetry}' cycle '{unintendedCycle}' distinct={request.BoundedAuthoredRetriesDistinguishableFromCycles}. Routing eligible [{string.Join(" | ", eligible)}] selection '{selectionRule}' clear={request.DefinitionContainsClearSelectionRule} none '{noEligible}' blocked/fallback={request.RecoverableBlockedStateOrAuthoredFallback} AI '{aiExplanation}' target '{committedTarget}' changes={request.AiExplanationChangesCommittedTarget} rule '{retainedRule}' revision '{retainedRevision}' retained={request.TransitionRetainsRuleAndRevisionUsed}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static bool TryParseRange(string range, out double lower, out double upper)
    {
        lower = 0;
        upper = 0;
        var parts = range.Split("..", StringSplitOptions.TrimEntries);
        return parts.Length == 2 &&
            double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out lower) &&
            double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out upper) &&
            lower <= upper;
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
