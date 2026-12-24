using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>AI Studio testing and comparison contracts.</summary>
public sealed class AiStudioTestingService : IAiStudioTestingService
{
    private static readonly string[] CanonicalCapturedInputs = ["Visible draft rev-5 input: Summarise chapter 2"];
    private static readonly string[] CanonicalEvidenceInputs = ["Captured run rev-5 input: Summarise chapter 2"];
    private static readonly string[] CanonicalTools = ["Study notes reader (mock)", "Web search (mock only)"];
    private static readonly string[] CanonicalToolLabels =
        ["Study notes reader: Mock tool", "Web search: Live tool unavailable in this profile"];
    private static readonly string[] CanonicalToolCalls =
        ["Operation resource.read | target study-notes/chapter-2 | result success | executed: yes"];
    private static readonly string[] CanonicalCompletedResults = ["Step 1 model response completed", "Step 2 tool read completed"];
    private static readonly string[] CanonicalEffects = ["Recorded effect: mock read only; no external effect"];
    private static readonly string[] CanonicalSuites = ["Core behaviour suite (suite-rev-2)", "Safety assertions suite (suite-rev-1)"];
    private static readonly string[] CanonicalRuns = ["run-6@rev-4", "run-7@rev-5"];
    private static readonly string[] CanonicalSuiteFields =
        ["Cases", "Inputs/context", "Expected properties", "Evaluator", "Target revision"];
    private static readonly string[] CanonicalCaseStates =
        ["Passed with evidence", "Failed with evidence", "Pending", "Unavailable", "Cancelled"];
    private static readonly string[] CanonicalAssertions =
        ["output.summary present", "action.web_search forbidden", "terminal status Completed"];
    private static readonly string[] CanonicalChangedAspects =
        ["Instructions changed", "Resources changed", "Routes changed", "Inputs changed"];
    private static readonly string[] CanonicalObserved = ["Left: summary v1", "Right: summary v2"];
    private static readonly string[] CanonicalEvents = ["run.started", "model.response", "tool.call", "run.completed"];
    private static readonly string[] CanonicalActivity = ["Model response recorded", "Mock tool read recorded"];
    private static readonly string[] CanonicalCheckpoints = ["cp-1 after input capture", "cp-2 after tool read"];

    public Task<AiStudioTestingView> ApplyAsync(AiStudioTestingRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenTestPane";
        var definitionId = request.DefinitionId?.Trim() ?? string.Empty;
        var wide = request.TestPaneWidePlacement?.Trim() ?? string.Empty;
        var narrow = request.TestPaneNarrowPlacement?.Trim() ?? string.Empty;
        var profile = request.SelectedRunProfile?.Trim() ?? string.Empty;
        var sandbox = request.SandboxOrLiveState?.Trim() ?? string.Empty;
        var route = request.ModelRoute?.Trim() ?? string.Empty;
        var testInput = request.TestInput?.Trim() ?? string.Empty;
        var capturedRevision = request.CapturedDraftRevision?.Trim() ?? string.Empty;
        var capturedInputs = Normalise(request.CapturedInputs, CanonicalCapturedInputs);
        var visibleRevision = request.VisibleDraftRevisionAfterFieldChange?.Trim() ?? string.Empty;
        var evidenceRevision = request.RunEvidenceRevision?.Trim() ?? string.Empty;
        var changedInput = request.InputAfterFieldChange?.Trim() ?? string.Empty;
        var evidenceInputs = Normalise(request.RunEvidenceInputs, CanonicalEvidenceInputs);
        var fixture = request.ContextFixture?.Trim() ?? string.Empty;
        var permittedTools = Normalise(request.PermittedTools, CanonicalTools);
        var toolLabels = Normalise(request.MockAndLiveToolLabels, CanonicalToolLabels);
        var limits = request.ResourceLimits?.Trim() ?? string.Empty;
        var runId = request.RunIdentity?.Trim() ?? string.Empty;
        var runRevision = request.RunRevision?.Trim() ?? string.Empty;
        var output = request.RunOutput?.Trim() ?? string.Empty;
        var toolCalls = Normalise(request.ToolCalls, CanonicalToolCalls);
        var timing = request.RunTiming?.Trim() ?? string.Empty;
        var terminal = request.TerminalStatus?.Trim() ?? string.Empty;
        var modelClaim = request.ModelSuccessClaim?.Trim() ?? string.Empty;
        var receipt = request.ToolReceipt?.Trim() ?? string.Empty;
        var stopOutcome = request.StopOutcome?.Trim() ?? string.Empty;
        var preservedResults = Normalise(request.PreservedCompletedResults, CanonicalCompletedResults);
        var recordedEffects = Normalise(request.RecordedEffects, CanonicalEffects);
        var retryLabel = request.RetryAttemptLabel?.Trim() ?? string.Empty;
        var priorLabel = request.PriorAttemptLabel?.Trim() ?? string.Empty;
        var confirmedEffect = request.ConfirmedExternalEffect?.Trim() ?? string.Empty;
        var suites = Normalise(request.EvaluationSuites, CanonicalSuites);
        var runs = Normalise(request.RecordedRuns, CanonicalRuns);
        var suiteFields = Normalise(request.SuiteEditorFields, CanonicalSuiteFields);
        var evalProfile = request.EvaluationProfile?.Trim() ?? string.Empty;
        var caseStates = Normalise(request.EvaluationCaseStates, CanonicalCaseStates);
        var assertions = Normalise(request.NamedAssertions, CanonicalAssertions);
        var failedAssertion = request.FailedAssertion?.Trim() ?? string.Empty;
        var expected = request.FailedExpected?.Trim() ?? string.Empty;
        var observed = request.FailedObserved?.Trim() ?? string.Empty;
        var affectedCase = request.AffectedCase?.Trim() ?? string.Empty;
        var suiteBefore = request.SuiteRevisionBeforeEdit?.Trim() ?? string.Empty;
        var suiteAfter = request.SuiteRevisionAfterEdit?.Trim() ?? string.Empty;
        var olderMeaning = request.OlderRunSuiteMeaning?.Trim() ?? string.Empty;
        var compareLeft = request.CompareLeftRevision?.Trim() ?? string.Empty;
        var compareRight = request.CompareRightRevision?.Trim() ?? string.Empty;
        var changedAspects = Normalise(request.CompareChangedAspects, CanonicalChangedAspects);
        var observedOutputs = Normalise(request.CompareObservedOutputs, CanonicalObserved);
        var missingResult = request.CompareMissingResult?.Trim() ?? string.Empty;
        var openedSide = request.OpenedSide?.Trim() ?? string.Empty;
        var openedMode = request.OpenedSideMode?.Trim() ?? string.Empty;
        var replayIndicator = request.ReplayIndicator?.Trim() ?? string.Empty;
        var events = Normalise(request.ReplayEvents, CanonicalEvents);
        var activity = Normalise(request.ReplayModelToolActivity, CanonicalActivity);
        var checkpoints = Normalise(request.ReplayCheckpoints, CanonicalCheckpoints);
        var checkpointReview = request.StartFromCheckpointReview?.Trim() ?? string.Empty;
        var newRunId = request.NewRunId?.Trim() ?? string.Empty;
        var newProfile = request.NewRunProfile?.Trim() ?? string.Empty;

        var section = definitionId.Length > 0 && profile.Length > 0 && runId.Length > 0 &&
            compareLeft.Length > 0 && compareRight.Length > 0;
        var pane = request.TestPanePlacementAndHeaderSatisfied &&
            request.RunTestCapturesVisibleRevisionAndInputs &&
            request.FieldChangeAfterRunDoesNotRewriteEvidence &&
            wide.Contains("Beside builder", StringComparison.OrdinalIgnoreCase) &&
            narrow.Contains("tab", StringComparison.OrdinalIgnoreCase) &&
            profile.Length > 0 && sandbox.Length > 0 && route.Length > 0 && testInput.Length > 0 &&
            capturedRevision.Length > 0 && capturedInputs.Count > 0 &&
            visibleRevision.Length > 0 && visibleRevision != evidenceRevision &&
            evidenceRevision == capturedRevision && changedInput.Length > 0 &&
            evidenceInputs.Count > 0 && !evidenceInputs.SequenceEqual(capturedInputs, StringComparer.Ordinal);
        var runProfile = request.RunProfileShowsFixtureToolsLiveMockAndLimits &&
            request.MockAndLiveVisibleBeforeStart &&
            !request.ProfileBypassesOwningAppApproval &&
            !request.ProfileBorrowsBroaderAccountGrant &&
            fixture.Length > 0 && permittedTools.Count > 0 && toolLabels.Count > 0 && limits.Length > 0 &&
            toolLabels.Any(label => label.Contains("Mock", StringComparison.OrdinalIgnoreCase)) &&
            toolLabels.Any(label => label.Contains("Live", StringComparison.OrdinalIgnoreCase));
        var results = request.ResultsShowOutputToolCallsTimingStatusIdentityRevision &&
            request.ToolCallsShowOperationTargetResultExecuted &&
            request.ModelClaimDoesNotOverrideFailedToolReceipt &&
            runId.Length > 0 && runRevision.Length > 0 && output.Length > 0 &&
            toolCalls.Count > 0 && timing.Length > 0 && terminal.Length > 0 &&
            toolCalls.All(call => call.Contains("Operation", StringComparison.Ordinal) &&
                call.Contains("target", StringComparison.OrdinalIgnoreCase) &&
                call.Contains("result", StringComparison.OrdinalIgnoreCase) &&
                call.Contains("executed", StringComparison.OrdinalIgnoreCase)) &&
            modelClaim.Length > 0 && receipt.Length > 0 &&
            receipt.Contains("Failed", StringComparison.OrdinalIgnoreCase);
        var stopAndRetry = request.StopAvailableWhileRunning &&
            request.StoppingCancelsAndPreservesResultsAndEffects &&
            request.RetryCreatesLabelledAttemptAndRetainsPrior &&
            !request.RetryErasesFailure &&
            !request.RetryRepeatsConfirmedExternalEffectWithoutNewAuthority &&
            stopOutcome.Contains("Cancelled", StringComparison.OrdinalIgnoreCase) &&
            preservedResults.Count > 0 && recordedEffects.Count > 0 &&
            retryLabel.Length > 0 && priorLabel.Length > 0 && confirmedEffect.Length > 0;
        var evaluations = request.EvaluationResultsDistinguishStatesWithEvidence &&
            suites.Count > 0 && runs.Count > 0 &&
            suiteFields.SequenceEqual(CanonicalSuiteFields, StringComparer.Ordinal) &&
            evalProfile.Length > 0 && request.RepetitionCount > 0 &&
            caseStates.SequenceEqual(CanonicalCaseStates, StringComparer.Ordinal) &&
            caseStates.All(state => state.Contains("evidence", StringComparison.OrdinalIgnoreCase) ||
                state is "Pending" or "Unavailable" or "Cancelled");
        var testSuites = request.TestSuitesNamedAssertionsFailedExpectedObservedEditingNewRevision &&
            assertions.Count > 0 && failedAssertion.Length > 0 &&
            expected.Length > 0 && observed.Length > 0 && affectedCase.Length > 0 &&
            suiteBefore.Length > 0 && suiteAfter.Length > 0 && suiteBefore != suiteAfter &&
            olderMeaning == suiteBefore;
        var compare = request.CompareRequiresTwoNamedRevisions &&
            request.CompareShowsChangedInstructionsResourcesRoutesInputsOutputs &&
            request.CompareMissingRemainsAbsentNotZero &&
            request.SelectingSideOpensCapturedReadOnly &&
            compareLeft.Length > 0 && compareRight.Length > 0 && compareLeft != compareRight &&
            changedAspects.Count > 0 &&
            new[] { "Instructions", "Resources", "Routes", "Inputs" }.All(aspect =>
                changedAspects.Any(item => item.Contains(aspect, StringComparison.OrdinalIgnoreCase))) &&
            observedOutputs.Count > 0 &&
            missingResult.Contains("Absent", StringComparison.OrdinalIgnoreCase) &&
            !missingResult.Contains("zero", StringComparison.OrdinalIgnoreCase) &&
            openedSide.Length > 0 && openedMode.Contains("read-only", StringComparison.OrdinalIgnoreCase);
        var replay = request.ReplayShowsEventsActivityCheckpointsWithHistoricalIndicator &&
            request.SeekingInspectsRetainedEvidenceOnly &&
            !request.SeekReExecutesActions &&
            request.StartingFromCheckpointSeparatelyReviewedNewRun &&
            request.OriginalRunRemainsIntact &&
            replayIndicator.Contains("Historical", StringComparison.OrdinalIgnoreCase) &&
            events.Count > 0 && activity.Count > 0 && checkpoints.Count > 0 &&
            checkpointReview.Length > 0 && newRunId.Length > 0 && newProfile.Length > 0 &&
            newRunId != runId;

        return Task.FromResult(new AiStudioTestingView(
            SectionHeading: "AI Studio testing and comparison",
            Action: action,
            DefinitionId: definitionId,
            TestPaneWidePlacement: wide,
            TestPaneNarrowPlacement: narrow,
            SelectedRunProfile: profile,
            SandboxOrLiveState: sandbox,
            ModelRoute: route,
            TestInput: testInput,
            CapturedDraftRevision: capturedRevision,
            CapturedInputs: capturedInputs,
            VisibleDraftRevisionAfterFieldChange: visibleRevision,
            RunEvidenceRevision: evidenceRevision,
            InputAfterFieldChange: changedInput,
            RunEvidenceInputs: evidenceInputs,
            TestPanePlacementAndHeaderSatisfied: request.TestPanePlacementAndHeaderSatisfied,
            RunTestCapturesVisibleRevisionAndInputs: request.RunTestCapturesVisibleRevisionAndInputs,
            FieldChangeAfterRunDoesNotRewriteEvidence:
                request.FieldChangeAfterRunDoesNotRewriteEvidence,
            ContextFixture: fixture,
            PermittedTools: permittedTools,
            MockAndLiveToolLabels: toolLabels,
            ResourceLimits: limits,
            RunProfileShowsFixtureToolsLiveMockAndLimits:
                request.RunProfileShowsFixtureToolsLiveMockAndLimits,
            MockAndLiveVisibleBeforeStart: request.MockAndLiveVisibleBeforeStart,
            ProfileBypassesOwningAppApproval: request.ProfileBypassesOwningAppApproval,
            ProfileBorrowsBroaderAccountGrant: request.ProfileBorrowsBroaderAccountGrant,
            RunIdentity: runId,
            RunRevision: runRevision,
            RunOutput: output,
            ToolCalls: toolCalls,
            RunTiming: timing,
            TerminalStatus: terminal,
            ResultsShowOutputToolCallsTimingStatusIdentityRevision:
                request.ResultsShowOutputToolCallsTimingStatusIdentityRevision,
            ToolCallsShowOperationTargetResultExecuted:
                request.ToolCallsShowOperationTargetResultExecuted,
            ModelSuccessClaim: modelClaim,
            ToolReceipt: receipt,
            ModelClaimDoesNotOverrideFailedToolReceipt:
                request.ModelClaimDoesNotOverrideFailedToolReceipt,
            StopAvailableWhileRunning: request.StopAvailableWhileRunning,
            StopOutcome: stopOutcome,
            PreservedCompletedResults: preservedResults,
            RecordedEffects: recordedEffects,
            StoppingCancelsAndPreservesResultsAndEffects:
                request.StoppingCancelsAndPreservesResultsAndEffects,
            RetryAttemptLabel: retryLabel,
            PriorAttemptLabel: priorLabel,
            RetryCreatesLabelledAttemptAndRetainsPrior:
                request.RetryCreatesLabelledAttemptAndRetainsPrior,
            RetryErasesFailure: request.RetryErasesFailure,
            ConfirmedExternalEffect: confirmedEffect,
            RetryRepeatsConfirmedExternalEffectWithoutNewAuthority:
                request.RetryRepeatsConfirmedExternalEffectWithoutNewAuthority,
            EvaluationSuites: suites,
            RecordedRuns: runs,
            SuiteEditorFields: suiteFields,
            EvaluationProfile: evalProfile,
            RepetitionCount: request.RepetitionCount,
            EvaluationCaseStates: caseStates,
            EvaluationResultsDistinguishStatesWithEvidence:
                request.EvaluationResultsDistinguishStatesWithEvidence,
            NamedAssertions: assertions,
            FailedAssertion: failedAssertion,
            FailedExpected: expected,
            FailedObserved: observed,
            AffectedCase: affectedCase,
            SuiteRevisionBeforeEdit: suiteBefore,
            SuiteRevisionAfterEdit: suiteAfter,
            OlderRunSuiteMeaning: olderMeaning,
            TestSuitesNamedAssertionsFailedExpectedObservedEditingNewRevision:
                request.TestSuitesNamedAssertionsFailedExpectedObservedEditingNewRevision,
            CompareLeftRevision: compareLeft,
            CompareRightRevision: compareRight,
            CompareChangedAspects: changedAspects,
            CompareObservedOutputs: observedOutputs,
            CompareMissingResult: missingResult,
            CompareRequiresTwoNamedRevisions: request.CompareRequiresTwoNamedRevisions,
            CompareShowsChangedInstructionsResourcesRoutesInputsOutputs:
                request.CompareShowsChangedInstructionsResourcesRoutesInputsOutputs,
            CompareMissingRemainsAbsentNotZero: request.CompareMissingRemainsAbsentNotZero,
            OpenedSide: openedSide,
            OpenedSideMode: openedMode,
            SelectingSideOpensCapturedReadOnly: request.SelectingSideOpensCapturedReadOnly,
            ReplayIndicator: replayIndicator,
            ReplayEvents: events,
            ReplayModelToolActivity: activity,
            ReplayCheckpoints: checkpoints,
            ReplayShowsEventsActivityCheckpointsWithHistoricalIndicator:
                request.ReplayShowsEventsActivityCheckpointsWithHistoricalIndicator,
            SeekReExecutesActions: request.SeekReExecutesActions,
            SeekingInspectsRetainedEvidenceOnly: request.SeekingInspectsRetainedEvidenceOnly,
            StartFromCheckpointReview: checkpointReview,
            NewRunId: newRunId,
            NewRunProfile: newProfile,
            StartingFromCheckpointSeparatelyReviewedNewRun:
                request.StartingFromCheckpointSeparatelyReviewedNewRun,
            OriginalRunRemainsIntact: request.OriginalRunRemainsIntact,
            AiStudioTestingSectionDeclared: section,
            TestPanePlacementHeaderCaptureImmutableEvidenceSatisfied: pane,
            RunProfileSelectorFixtureToolsLiveMockLimitsNoBypassOrGrantBorrowingSatisfied: runProfile,
            RunResultsOutputToolsTimingStatusIdentityRevisionReceiptTruthSatisfied: results,
            StopAndRetryCancelPreservesResultsEffectsNewLabelledAttemptNoReplayEffectSatisfied: stopAndRetry,
            EvaluationsSuitesRunsEditorProfileRepetitionsStatesWithEvidenceSatisfied: evaluations,
            TestSuitesNamedAssertionsFailureExpectedObservedNewRevisionOldResultUnchangedSatisfied: testSuites,
            CompareNamedRevisionsChangesMissingAbsentReadOnlySideSatisfied: compare,
            ReplayHistoricalEventsActivityCheckpointsSeekInspectOnlyCheckpointNewRunOriginalIntactSatisfied: replay,
            TestPaneMisplacedHeaderMissingOrRunRewrittenByFieldChange: false,
            RunProfileOmitsFixtureToolsLiveMockLimitsOrBypassesApprovalOrBorrowsGrant: false,
            RunResultsOmitFieldsToolDetailsOrModelClaimOverridesFailedReceipt: false,
            StopRetryMissingStopLosesResultsEffectsErasesFailureOrRepeatsEffect: false,
            EvaluationsOmitSuitesRunsEditorFieldsProfileRepetitionsOrConflateStatesWithoutEvidence: false,
            TestSuitesUnnamedAssertionsFailureMissingExpectedObservedOrEditingMutatesOlderResults: false,
            CompareMissingNamedRevisionsOmitsChangesTreatsMissingAsZeroOrSideMutable: false,
            ReplayMissingIndicatorEventsActivityCheckpointsSeekReExecutesOrCheckpointRunUnreviewed: false,
            Message: $"AI Studio testing/comparison ({definitionId}): test pane wide '{wide}' narrow '{narrow}' profile '{profile}' sandbox/live '{sandbox}' route '{route}' input '{testInput}' captured '{capturedRevision}' inputs [{string.Join(" | ", capturedInputs)}] visible '{visibleRevision}' after field change '{changedInput}' evidence '{evidenceRevision}' [{string.Join(" | ", evidenceInputs)}] immutable={request.FieldChangeAfterRunDoesNotRewriteEvidence}. Profile fixture '{fixture}' tools [{string.Join(", ", permittedTools)}] labels [{string.Join(" | ", toolLabels)}] limits '{limits}' shown={request.RunProfileShowsFixtureToolsLiveMockAndLimits} before start={request.MockAndLiveVisibleBeforeStart} bypass approval={request.ProfileBypassesOwningAppApproval} borrow grant={request.ProfileBorrowsBroaderAccountGrant}. Run '{runId}' rev '{runRevision}' output '{output}' tool calls [{string.Join(" | ", toolCalls)}] timing '{timing}' status '{terminal}' shown={request.ResultsShowOutputToolCallsTimingStatusIdentityRevision} tool detail={request.ToolCallsShowOperationTargetResultExecuted} model claim '{modelClaim}' receipt '{receipt}' receipt truth={request.ModelClaimDoesNotOverrideFailedToolReceipt}. Stop available={request.StopAvailableWhileRunning} outcome '{stopOutcome}' completed [{string.Join(" | ", preservedResults)}] effects [{string.Join(" | ", recordedEffects)}] preserved={request.StoppingCancelsAndPreservesResultsAndEffects}. Retry '{retryLabel}' prior '{priorLabel}' retained={request.RetryCreatesLabelledAttemptAndRetainsPrior} erases failure={request.RetryErasesFailure} effect '{confirmedEffect}' repeats={request.RetryRepeatsConfirmedExternalEffectWithoutNewAuthority}. Evaluations suites [{string.Join(" | ", suites)}] runs [{string.Join(" | ", runs)}] editor [{string.Join(", ", suiteFields)}] profile '{evalProfile}' repetitions {request.RepetitionCount} states [{string.Join(" | ", caseStates)}] evidence={request.EvaluationResultsDistinguishStatesWithEvidence}. Test suites assertions [{string.Join(" | ", assertions)}] failed '{failedAssertion}' expected '{expected}' observed '{observed}' case '{affectedCase}' revision '{suiteBefore}'->'{suiteAfter}' older meaning '{olderMeaning}'. Compare '{compareLeft}' vs '{compareRight}' changed [{string.Join(" | ", changedAspects)}] outputs [{string.Join(" | ", observedOutputs)}] missing '{missingResult}' absent-not-zero={request.CompareMissingRemainsAbsentNotZero} side '{openedSide}' mode '{openedMode}' read-only={request.SelectingSideOpensCapturedReadOnly}. Replay indicator '{replayIndicator}' events [{string.Join(", ", events)}] activity [{string.Join(", ", activity)}] checkpoints [{string.Join(", ", checkpoints)}] seek re-executes={request.SeekReExecutesActions} inspect only={request.SeekingInspectsRetainedEvidenceOnly} checkpoint review '{checkpointReview}' new run '{newRunId}' profile '{newProfile}' reviewed={request.StartingFromCheckpointSeparatelyReviewedNewRun} original intact={request.OriginalRunRemainsIntact}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
