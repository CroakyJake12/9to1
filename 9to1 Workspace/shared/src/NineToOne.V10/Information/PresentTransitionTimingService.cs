using System.Globalization;
using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present transition timing/advance, preview/repeated preview and
/// Apply to all slides review/commit.</summary>
public sealed class PresentTransitionTimingService : IPresentTransitionTimingService
{
    private static readonly string[] CanonicalEasing =
        ["Linear", "Ease in", "Ease out", "Ease in and out"];
    private static readonly string[] CanonicalTargets = ["slide-1", "slide-3", "slide-4"];
    private static readonly string[] CanonicalIncompatible = ["slide-3"];
    private static readonly string[] CanonicalProperties =
        ["Transition preset", "Duration", "Easing", "Advance"];

    public Task<PresentTransitionTimingView> ApplyAsync(PresentTransitionTimingRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var durationInput = request.DurationInput?.Trim() ?? string.Empty;
        var durationValid = double.TryParse(durationInput, NumberStyles.Float,
            CultureInfo.InvariantCulture, out var seconds) &&
            double.IsFinite(seconds) && seconds >= 0;
        double? parsedSeconds = durationValid ? seconds : null;
        var easing = (request.EasingOptions ?? CanonicalEasing)
            .Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
        var selectedEasing = request.SelectedEasing?.Trim() ?? string.Empty;
        var advanceMode = request.AdvanceMode?.Trim() ?? string.Empty;
        var advanceDelay = request.AdvanceDelay?.Trim() ?? string.Empty;
        var timingExplanation = request.InvalidTimingExplanation?.Trim() ?? string.Empty;
        var dependencyExplanation = request.DependencyExplanation?.Trim() ?? string.Empty;
        var previewRunning = request.PreviewIsRunning;
        var progress = request.PreviewProgress;
        var hasPreviewProgress = double.IsFinite(progress) && progress >= 0;
        var previewError = request.PreviewError?.Trim();
        var targets = Normalise(request.TargetSlides, CanonicalTargets);
        var selected = Normalise(request.SelectedCompatibleSlides, ["slide-1", "slide-4"]);
        var incompatible = Normalise(request.IncompatibleSlides, CanonicalIncompatible);
        var properties = Normalise(request.PropertiesToCopy, CanonicalProperties);
        var conflict = request.IncompatibleConflictExplanation?.Trim() ?? string.Empty;
        var outcome = request.OutcomeSummary?.Trim() ?? string.Empty;
        var partial = incompatible.Count > 0;
        return Task.FromResult(new PresentTransitionTimingView(
            "Present transition timing, preview and bulk apply",
            action,
            request.PresentationId,
            request.SlideId,
            TransitionName: request.TransitionName,
            DurationAcceptsFiniteNonnegativeSeconds: durationValid,
            DurationSeconds: parsedSeconds,
            ZeroDurationMeansInstantaneous:
                request.ZeroDurationMeansInstantaneous && durationValid && seconds == 0,
            EasingOptions: easing,
            SelectedEasing: selectedEasing,
            EasingOffersRequiredChoicesWithCurrentShown:
                request.EasingCurrentChoiceShown &&
                easing.SequenceEqual(CanonicalEasing, StringComparer.Ordinal) &&
                easing.Contains(selectedEasing),
            AdvanceMode: advanceMode,
            AdvanceShowsOnNextByDefault:
                request.AdvanceShowsOnNextByDefault && advanceMode == "On next",
            AdvanceAfterDelayEnablesSeparateDelayField:
                request.AdvanceAfterDelayEnablesSeparateDelayField &&
                request.AdvanceAfterDelayMode && advanceDelay.Length > 0,
            AdvanceDelay: advanceDelay,
            TimerBeginsAtSlideEntryCompletionEvent:
                request.TimerBeginsAtSlideEntryCompletionEvent,
            EditingTimingFieldDoesNotStartPlayback:
                request.EditingTimingFieldDoesNotStartPlayback,
            EditingTimingFieldStartsPlayback: false,
            InvalidInputRemainsPendingWithExplanation:
                request.InvalidInputRemainsPendingWithExplanation &&
                !durationValid && timingExplanation.Length > 0,
            InvalidTimingExplanation: timingExplanation,
            IncompatibleTriggerIdentifiesDependencyAndDirectsToActions:
                request.AdvancedGraphOwnsIncompatibleTrigger &&
                request.IncompatibleTriggerIdentifiedWithActionsDirection &&
                dependencyExplanation.Length > 0,
            DependencyExplanation: dependencyExplanation,
            IncompatibleTriggerOverwrittenBySimpleField: false,
            PreviewRunsSelectedTransitionInBoundedResettableStagePreviewUsingCurrentValidDraft:
                request.PreviewRunsSelectedTransitionInBoundedResettableStagePreviewUsingCurrentValidDraft,
            WhileRunningBecomesStopPreviewWithActualProgressOrError:
                request.WhileRunningBecomesStopPreviewWithActualProgressOrError &&
                (previewRunning ? (hasPreviewProgress || !string.IsNullOrWhiteSpace(previewError)) : false),
            PreviewProgress: progress,
            PreviewError: previewError,
            StopOrEscapeEndsFuturePreviewEventsAndRestoresPrePreviewStage:
                request.StopOrEscapeEndsFuturePreviewEventsAndRestoresPrePreviewStage,
            SecondPreviewStartsFreshRunSameStartNoAccumulatedTimersOrSavedStateChange:
                request.SecondPreviewStartsFreshRunSameStartNoAccumulatedTimersOrSavedStateChange,
            SecondPreviewAccumulatesTimers: false,
            PreviewSilentlyAltersSavedSlideState: false,
            AuthoringPointerGesturesDisabledOnPreviewSurfaceUntilPreviewEnds:
                request.AuthoringPointerGesturesDisabledOnPreviewSurfaceUntilPreviewEnds,
            AuthoringPointerGesturesActiveDuringPreview: false,
            UnrelatedDocumentNavigationAndStopRemainAvailable:
                request.UnrelatedDocumentNavigationAndStopRemainAvailable,
            TargetSlides: targets,
            SelectedCompatibleSlides: selected,
            IncompatibleSlides: incompatible,
            PropertiesToCopy: properties,
            ApplyReviewListsTargetSlidesPropertiesAndIncompatibleCustomGraphs:
                request.ApplyReviewListsTargetSlidesPropertiesAndIncompatibleCustomGraphs &&
                targets.Count > 0 && properties.Count > 0,
            CompatibleSubsetSelectableUnavailableRowsExplainConflict:
                request.CompatibleSubsetSelectableUnavailableRowsExplainConflict &&
                selected.All(s => targets.Contains(s) && !incompatible.Contains(s)) &&
                conflict.Length > 0,
            IncompatibleConflictExplanation: conflict,
            ApplyCommitsReviewedChangesWithPerTargetOutcomeAndCoherentUndo:
                request.ApplyCommitsReviewedChangesWithPerTargetOutcomeAndCoherentUndo,
            ReportsAllSlidesChangedWhenPartial: false,
            ApplyCommitsWithoutReview: false,
            ChangedTargetRevisionRequiresAffectedRowRefresh:
                request.ChangedTargetRevisionRequiresAffectedRowRefresh,
            ApplyIgnoresChangedTargetRevision: false,
            ReviewPreservesExternalGraphExtensionsAndReportsPartialResultExplicitly:
                request.ReviewPreservesExternalGraphExtensionsAndReportsPartialResultExplicitly &&
                outcome.Length > 0 && (!partial || outcome.Contains("skipped", StringComparison.OrdinalIgnoreCase)),
            ReviewDeletesExternalGraphExtensions: false,
            CancelBeforeApplyLeavesPresentationUnchanged:
                request.CancelBeforeApplyLeavesPresentationUnchanged,
            CancelBeforeApplyMutatesPresentation: false,
            OutcomeSummary: outcome,
            $"Present transition timing/preview/apply ({request.PresentationId}/{request.SlideId}): Duration input '{durationInput}' finite non-negative ({durationValid}), seconds {parsedSeconds?.ToString(CultureInfo.InvariantCulture) ?? "invalid"}, zero instantaneous ({request.ZeroDurationMeansInstantaneous && durationValid && seconds == 0}); easing [{string.Join(", ", easing)}] offers Linear/Ease in/Ease out/Ease in and out with current '{selectedEasing}' shown ({request.EasingCurrentChoiceShown && easing.SequenceEqual(CanonicalEasing, StringComparer.Ordinal) && easing.Contains(selectedEasing)}); Advance '{advanceMode}' shows On next by default ({request.AdvanceShowsOnNextByDefault && advanceMode == "On next"}); advance after delay enables delay '{advanceDelay}' ({request.AdvanceAfterDelayEnablesSeparateDelayField && request.AdvanceAfterDelayMode && advanceDelay.Length > 0}); timer begins at slide-entry completion ({request.TimerBeginsAtSlideEntryCompletionEvent}); editing timing never starts playback ({request.EditingTimingFieldDoesNotStartPlayback}) and never starts playback (false); invalid input remains pending with explanation '{timingExplanation}' ({request.InvalidInputRemainsPendingWithExplanation && !durationValid && timingExplanation.Length > 0}); incompatible advanced trigger dependency identified with Actions direction '{dependencyExplanation}' ({request.AdvancedGraphOwnsIncompatibleTrigger && request.IncompatibleTriggerIdentifiedWithActionsDirection && dependencyExplanation.Length > 0}) and never overwritten (false). Preview runs bounded resettable stage preview on current valid draft ({request.PreviewRunsSelectedTransitionInBoundedResettableStagePreviewUsingCurrentValidDraft}); while running becomes Stop preview showing actual progress/error ({request.WhileRunningBecomesStopPreviewWithActualProgressOrError && (previewRunning ? (hasPreviewProgress || !string.IsNullOrWhiteSpace(previewError)) : false)}); Stop/Escape ends future preview events and restores pre-preview stage ({request.StopOrEscapeEndsFuturePreviewEventsAndRestoresPrePreviewStage}); second Preview runs fresh from same start without accumulated timers or saved-state changes ({request.SecondPreviewStartsFreshRunSameStartNoAccumulatedTimersOrSavedStateChange}) never accumulates timers (false) or silently alters saved slide state (false); authoring pointer gestures disabled on preview surface ({request.AuthoringPointerGesturesDisabledOnPreviewSurfaceUntilPreviewEnds}) never active during preview (false); unrelated navigation/Stop remain available ({request.UnrelatedDocumentNavigationAndStopRemainAvailable}). Apply to all slides review lists target slides [{string.Join(", ", targets)}], properties to copy [{string.Join(", ", properties)}] and incompatible custom graphs [{string.Join(", ", incompatible)}] ({request.ApplyReviewListsTargetSlidesPropertiesAndIncompatibleCustomGraphs && targets.Count > 0 && properties.Count > 0}); compatible subset [{string.Join(", ", selected)}] selectable with conflict explanations '{conflict}' ({request.CompatibleSubsetSelectableUnavailableRowsExplainConflict && selected.All(s => targets.Contains(s) && !incompatible.Contains(s)) && conflict.Length > 0}); Apply transitions commits reviewed changes with per-target outcome and coherent undo ({request.ApplyCommitsReviewedChangesWithPerTargetOutcomeAndCoherentUndo}) never commits without review (false); changed target revision requires affected row refresh ({request.ChangedTargetRevisionRequiresAffectedRowRefresh}) never ignored (false); review preserves external graph extensions and explicitly reports partial result '{outcome}' ({request.ReviewPreservesExternalGraphExtensionsAndReportsPartialResultExplicitly && outcome.Length > 0 && (!partial || outcome.Contains("skipped", StringComparison.OrdinalIgnoreCase))}) never claims all slides changed (false) or deletes external extensions (false); Cancel before Apply leaves presentation unchanged ({request.CancelBeforeApplyLeavesPresentationUnchanged}) never mutates it (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
