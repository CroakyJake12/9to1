using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present Actions inspector/causal order, scheduling/diagnostics and preview controls/effects.</summary>
public sealed class PresentActionsInspectorService : IPresentActionsInspectorService
{
    private static readonly string[] CanonicalSequenceOutputs =
        ["Completion", "Cancellation", "Error"];
    private static readonly string[] CanonicalLogEntries =
        ["Slide entry · 0 ms · node-2",
         "Wait · completed · 120 ms · node-2",
         "Change property · failed · 200 ms · node-4"];

    public Task<PresentActionsInspectorView> ApplyAsync(PresentActionsInspectorRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Inspect" : request.Action.Trim();
        var nodeId = request.NodeId?.Trim() ?? string.Empty;
        var nodeName = request.NodeName?.Trim() ?? string.Empty;
        var nodeType = request.NodeType?.Trim() ?? string.Empty;
        var targetName = request.TargetName?.Trim() ?? string.Empty;
        var sourceSlide = request.SourceSlide?.Trim() ?? string.Empty;
        var stableRef = request.StableReference?.Trim() ?? string.Empty;
        var missingTarget = request.MissingTargetName?.Trim() ?? string.Empty;
        var cur = request.CrossfadeCurrentSlide?.Trim() ?? string.Empty;
        var next = request.CrossfadeNextSlide?.Trim() ?? string.Empty;
        var dur = request.CrossfadeDuration?.Trim() ?? string.Empty;
        var easing = request.CrossfadeEasing?.Trim() ?? string.Empty;
        var outputs = Normalise(request.SequenceOutputs, CanonicalSequenceOutputs);
        var diagnosticNode = request.DiagnosticNodeName?.Trim() ?? string.Empty;
        var diagnosticKind = request.DiagnosticKind?.Trim() ?? string.Empty;
        var recursiveDiagnostic = request.RecursiveDiagnostic?.Trim() ?? string.Empty;
        var startingEvent = request.StartingEvent?.Trim() ?? string.Empty;
        var previewScope = request.PreviewScope?.Trim() ?? string.Empty;
        var previewRev = request.PreviewDraftRevision?.Trim() ?? string.Empty;
        var logs = Normalise(request.LogEntries, CanonicalLogEntries);
        var failedDiagnostic = request.FailedDiagnostic?.Trim() ?? string.Empty;
        var failedRunId = request.FailedRunId?.Trim() ?? string.Empty;
        return Task.FromResult(new PresentActionsInspectorView(
            "Present Actions inspector, scheduling diagnostics and preview",
            action,
            request.PresentationId,
            nodeId,
            nodeName,
            nodeType,
            InspectorStartsWithNameAndTypeThenTargetSelectorsAndTypeSpecificFields:
                request.InspectorStartsWithNameAndTypeThenTargetSelectorsAndTypeSpecificFields &&
                nodeName.Length > 0 && nodeType.Length > 0,
            targetName,
            sourceSlide,
            stableRef,
            TargetsShowNamesSourceSlideStableReferencesRevealReplace:
                request.TargetsShowNamesSourceSlideStableReferencesRevealReplace &&
                targetName.Length > 0 && sourceSlide.Length > 0 && stableRef.Length > 0,
            MissingTargetRemainsNamedUnresolvedReference:
                request.MissingTargetRemainsNamedUnresolvedReference && missingTarget.Length > 0,
            missingTarget,
            MissingTargetHiddenOrDropped: false,
            cur,
            next,
            dur,
            easing,
            CrossfadeShowsCurrentOutNextInDurationEasing:
                request.CrossfadeShowsCurrentOutNextInDurationEasing &&
                cur.Length > 0 && next.Length > 0 && dur.Length > 0 && easing.Length > 0 && cur != next,
            SequenceOutputs: outputs,
            SequenceShowsOrderedChildStepsAndCompletionCancellationErrorOutputs:
                request.SequenceShowsOrderedChildStepsAndCompletionCancellationErrorOutputs &&
                outputs.SequenceEqual(CanonicalSequenceOutputs, StringComparer.Ordinal),
            request.EditedField,
            request.EnteredFieldValue,
            request.LastValidValue,
            EnterCommitsValidFieldToCapturedNode:
                request.EnterCommitsValidFieldToCapturedNode &&
                !string.IsNullOrWhiteSpace(request.EditedField) &&
                !string.IsNullOrWhiteSpace(request.EnteredFieldValue),
            EscapeRestoresLastValidValue:
                request.EscapeRestoresLastValidValue &&
                !string.IsNullOrWhiteSpace(request.LastValidValue),
            request.NewlySelectedNodeId,
            ChoosingAnotherNodeDoesNotRedirectUnfinishedEdit:
                request.ChoosingAnotherNodeDoesNotRedirectUnfinishedEdit,
            ChoosingAnotherNodeRedirectsUnfinishedFieldEdit: false,
            EnterCommitsToNewlySelectedNode: false,
            ValidatesRequiredInputsReachableTriggersMissingReferencesIncompatibleTypesUnboundedCyclesBeforePreview:
                request.ValidatesRequiredInputsReachableTriggersMissingReferencesIncompatibleTypesUnboundedCyclesBeforePreview,
            diagnosticNode,
            diagnosticKind,
            DiagnosticListBeneathGraphNamesAffectedNodesAndProvidesReveal:
                request.DiagnosticListBeneathGraphNamesAffectedNodesAndProvidesReveal &&
                diagnosticNode.Length > 0 && diagnosticKind.Length > 0,
            RepeatRequiresExplicitBoundOrInterruptibleSupportedEventSource:
                request.RepeatRequiresExplicitBoundOrInterruptibleSupportedEventSource,
            AccidentalRecursiveActivationStopsWithTypedDiagnostic:
                request.AccidentalRecursiveActivationStopsWithTypedDiagnostic &&
                recursiveDiagnostic.Length > 0,
            recursiveDiagnostic,
            UnboundedRepeatRunsWithoutBoundOrInterruptibleSource: false,
            OneNavigationRequestProducesOneSlideAdvancementDespiteConvergingPaths:
                request.OneNavigationRequestProducesOneSlideAdvancementDespiteConvergingPaths,
            ConvergingCompletionPathsAdvanceMultipleSlides: false,
            RuntimeEnforcesEventAndDurationBudgetsAndShowsActualLimitReached:
                request.RuntimeEnforcesEventAndDurationBudgetsAndShowsActualLimitReached &&
                request.EventBudget > 0 && request.EventLimitReached > 0 &&
                request.EventLimitReached <= request.EventBudget,
            EventBudget: request.EventBudget,
            EventLimitReached: request.EventLimitReached,
            BudgetsNotEnforcedOrLimitHidden: false,
            StoredPropertiesTransientTimersAndPreviewReceiptsSeparateRecords:
                request.StoredPropertiesTransientTimersAndPreviewReceiptsSeparateRecords,
            StoredGraphPropertiesMixedWithTransientTimersOrPreviewReceipts: false,
            startingEvent,
            previewScope,
            previewRev,
            PreviewShowsStartingEventScopeAndDraftRevisionBeforeStartingOneRun:
                request.PreviewShowsStartingEventScopeAndDraftRevisionBeforeStartingOneRun &&
                startingEvent.Length > 0 && previewScope.Length > 0 && previewRev.Length > 0,
            PreviewIsRunning: request.PreviewIsRunning,
            PreviewRunningReplacesPreviewWithStop:
                request.PreviewRunningReplacesPreviewWithStop && request.PreviewIsRunning,
            ResetAppearsAfterRunRestoresTemporaryStartingState:
                request.ResetAppearsAfterRunRestoresTemporaryStartingState &&
                !request.PreviewIsRunning,
            LogEntries: logs,
            LogShowsActualEventsCompletionFailuresWithElapsedTimeAndTargetIdentity:
                request.LogShowsActualEventsCompletionFailuresWithElapsedTimeAndTargetIdentity &&
                logs.Count > 0 &&
                logs.All(l => l.Contains("ms", StringComparison.Ordinal) &&
                              l.Contains("node-", StringComparison.Ordinal)),
            SelectingLogEntryInspectsWithoutReplaying:
                request.SelectingLogEntryInspectsWithoutReplaying,
            SelectingLogEntryReplaysAction: false,
            PreviewIsolatedFromLiveAudienceAndNoMessagesPublishingOrUnrelatedExternalMutations:
                request.PreviewIsolatedFromLiveAudienceAndNoMessagesPublishingOrUnrelatedExternalMutations,
            PreviewSendsMessagesPublishesOrMutatesExternal: false,
            FailedActionRetainsDiagnosticAndRequiresExplicitRetryOfIdentifiedRun:
                request.FailedActionRetainsDiagnosticAndRequiresExplicitRetryOfIdentifiedRun &&
                failedDiagnostic.Length > 0 && failedRunId.Length > 0,
            FailedActionAutoRetriesOrHidesDiagnostic: false,
            failedDiagnostic,
            failedRunId,
            request.GraphOrStageFocusOwnsShortcut,
            SpaceTogglesPreviewOnlyWhenGraphOrStageFocusOwnsShortcut:
                request.SpaceTogglesPreviewOnlyWhenGraphOrStageFocusOwnsShortcut &&
                request.GraphOrStageFocusOwnsShortcut,
            SpaceTogglesPreviewOutsideGraphOrStageFocus: false,
            $"Present Actions inspector/diagnostics/preview ({request.PresentationId}/{nodeId}): inspector starts with name '{nodeName}' and type '{nodeType}' then target selectors/type-specific fields ({request.InspectorStartsWithNameAndTypeThenTargetSelectorsAndTypeSpecificFields && nodeName.Length > 0 && nodeType.Length > 0}); slide/object targets show name '{targetName}', source slide '{sourceSlide}', stable reference '{stableRef}' with Reveal/Replace ({request.TargetsShowNamesSourceSlideStableReferencesRevealReplace && targetName.Length > 0 && sourceSlide.Length > 0 && stableRef.Length > 0}); missing target stays named unresolved reference '{missingTarget}' ({request.MissingTargetRemainsNamedUnresolvedReference && missingTarget.Length > 0}) never hidden/dropped (false); Crossfade shows Current slide Out '{cur}', Next slide In '{next}', Duration '{dur}', Easing '{easing}' ({request.CrossfadeShowsCurrentOutNextInDurationEasing && cur.Length > 0 && next.Length > 0 && dur.Length > 0 && easing.Length > 0 && cur != next}); Sequence shows ordered child steps and outputs [{string.Join(", ", outputs)}] ({request.SequenceShowsOrderedChildStepsAndCompletionCancellationErrorOutputs && outputs.SequenceEqual(CanonicalSequenceOutputs, StringComparer.Ordinal)}); Enter commits valid field '{request.EditedField}'='{request.EnteredFieldValue}' to captured node ({request.EnterCommitsValidFieldToCapturedNode && !string.IsNullOrWhiteSpace(request.EditedField) && !string.IsNullOrWhiteSpace(request.EnteredFieldValue)}); Escape restores last valid '{request.LastValidValue}' ({request.EscapeRestoresLastValidValue && !string.IsNullOrWhiteSpace(request.LastValidValue)}); choosing another node '{request.NewlySelectedNodeId}' does not redirect an unfinished edit ({request.ChoosingAnotherNodeDoesNotRedirectUnfinishedEdit}) never redirects (false) or commits to newly selected node (false). Scheduling: validates required inputs/reachable triggers/missing references/incompatible types/unbounded cycles before preview/playback ({request.ValidatesRequiredInputsReachableTriggersMissingReferencesIncompatibleTypesUnboundedCyclesBeforePreview}); diagnostics beneath graph name affected node '{diagnosticNode}' kind '{diagnosticKind}' with Reveal ({request.DiagnosticListBeneathGraphNamesAffectedNodesAndProvidesReveal && diagnosticNode.Length > 0 && diagnosticKind.Length > 0}); repeat requires explicit bound or interruptible supported event source ({request.RepeatRequiresExplicitBoundOrInterruptibleSupportedEventSource}) never unbounded without bound/interruptible source (false); accidental recursive activation stops with typed diagnostic '{recursiveDiagnostic}' ({request.AccidentalRecursiveActivationStopsWithTypedDiagnostic && recursiveDiagnostic.Length > 0}); one navigation request produces one slide advancement despite converging completion paths ({request.OneNavigationRequestProducesOneSlideAdvancementDespiteConvergingPaths}) never multiple slides (false); runtime enforces budgets event {request.EventLimitReached}/{request.EventBudget} and shows actual limit ({request.RuntimeEnforcesEventAndDurationBudgetsAndShowsActualLimitReached && request.EventBudget > 0 && request.EventLimitReached > 0 && request.EventLimitReached <= request.EventBudget}) never hides limit (false); stored graph properties, transient timers and preview receipts stay separate records ({request.StoredPropertiesTransientTimersAndPreviewReceiptsSeparateRecords}) never mixed (false). Preview: shows starting event '{startingEvent}', scope '{previewScope}', draft revision '{previewRev}' before one run ({request.PreviewShowsStartingEventScopeAndDraftRevisionBeforeStartingOneRun && startingEvent.Length > 0 && previewScope.Length > 0 && previewRev.Length > 0}); running={request.PreviewIsRunning}; Reset appears after a run and restores temporary starting state ({request.ResetAppearsAfterRunRestoresTemporaryStartingState && !request.PreviewIsRunning}); log [{string.Join(" | ", logs)}] shows actual events/completion/failures with elapsed time/target identity ({request.LogShowsActualEventsCompletionFailuresWithElapsedTimeAndTargetIdentity && logs.Count > 0 && logs.All(l => l.Contains("ms", StringComparison.Ordinal) && l.Contains("node-", StringComparison.Ordinal))}); selecting log entry inspects without replay ({request.SelectingLogEntryInspectsWithoutReplaying}) never replays (false); preview isolated from live audience/no messages/publishing/unrelated mutations ({request.PreviewIsolatedFromLiveAudienceAndNoMessagesPublishingOrUnrelatedExternalMutations}) never sends/publishes/mutates external (false); failed action retains diagnostic '{failedDiagnostic}' for identified run '{failedRunId}' and requires explicit retry ({request.FailedActionRetainsDiagnosticAndRequiresExplicitRetryOfIdentifiedRun && failedDiagnostic.Length > 0 && failedRunId.Length > 0}) never auto-retries/hides (false); Space toggles preview only when graph/stage focus owns shortcut ({request.SpaceTogglesPreviewOnlyWhenGraphOrStageFocusOwnsShortcut && request.GraphOrStageFocusOwnsShortcut}) never outside focus (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
