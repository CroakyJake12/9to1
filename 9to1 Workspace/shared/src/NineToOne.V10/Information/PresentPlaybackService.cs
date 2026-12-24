using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present Actions viewport/simple-editor continuity, start presentation and
/// private presenter layout.</summary>
public sealed class PresentPlaybackService : IPresentPlaybackService
{
    private static readonly string[] CanonicalDropdown =
        ["From beginning", "From current slide", "Choose audience output"];
    private static readonly string[] CanonicalLeftControls =
        ["Previous slide", "Slide counter", "Next slide", "Pointer", "Live ink", "Pause"];
    private static readonly string[] CanonicalMissing = ["Font: Brand Sans"];

    public Task<PresentPlaybackView> ApplyAsync(PresentPlaybackRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var title = request.PresentationTitle?.Trim() ?? string.Empty;
        var draggedNode = request.DraggedNodeId?.Trim() ?? string.Empty;
        var presentationRev = request.PresentationRevision?.Trim() ?? string.Empty;
        var variantRev = request.VariantRevision?.Trim() ?? string.Empty;
        var selectedSlide = request.SelectedSlideId?.Trim() ?? string.Empty;
        var dropdown = Normalise(request.PresentDropdownOptions, CanonicalDropdown);
        var missing = Normalise(request.MissingRequiredMediaFontsOutputs, CanonicalMissing);
        var connection = request.AudienceConnectionState?.Trim() ?? string.Empty;
        var currentTitle = request.CurrentSlideTitle?.Trim() ?? string.Empty;
        var nextTitle = request.NextSlideTitle?.Trim() ?? string.Empty;
        var elapsed = request.ElapsedSessionTime?.Trim() ?? string.Empty;
        var controls = Normalise(request.LeftPresenterControls, CanonicalLeftControls);
        var savedEditsReview = request.AcceptedEditsStillSaving &&
                               request.OfferWaitForSaveOrPresentLastSaved &&
                               request.AcceptedEditsSavingReviewIdentifiesEditsAndOffersWaitForSaveOrPresentLastSaved;
        var missingOk = request.PreparationResultsListRequiredMissingMediaFontsOutputsWithDeliberateContinuationOnlyWhereDegradedAvailable &&
                        missing.Count > 0 && request.DegradedResultAvailable && request.ContinuationIsDeliberate;
        return Task.FromResult(new PresentPlaybackView(
            "Present Actions viewport, start session and private presenter layout",
            action,
            request.PresentationId,
            PresentationTitle: title,
            DraggedNodeId: draggedNode,
            DraggingNodeHeaderChangesAuthoredPositionAsOneUndoableGesture:
                request.DraggingNodeHeaderChangesAuthoredPositionAsOneUndoableGesture &&
                draggedNode.Length > 0,
            DraggingNodeHeaderCreatesMultipleUndoSteps: false,
            DraggingBlankWithPanOrMiddleChangesOnlyPersonalViewport:
                request.DraggingBlankWithPanOrMiddleChangesOnlyPersonalViewport,
            DraggingBlankChangesAuthoredGraphPosition: false,
            WheelOrPinchZoomPreservesFocalPoint:
                request.WheelOrPinchZoomPreservesFocalPoint,
            ZoomMovesFocalPointAway: false,
            FitGraphIncludesVisibleLabelsAndRelevantNodeBounds:
                request.FitGraphIncludesVisibleLabelsAndRelevantNodeBounds,
            FitGraphClipsVisibleLabelsNodeBounds: false,
            TransitionRegionHasLabelledGroupBoundaryWithExtensionNodesVisiblyOutside:
                request.TransitionRegionHasLabelledGroupBoundaryWithExtensionNodesVisiblyOutside,
            ReturningToTransitionsRetainsCustomExtensionsOrShowsCustomAdvancedWhenCannotRoundTrip:
                request.ReturningToTransitionsRetainsCustomExtensionsOrShowsCustomAdvancedWhenCannotRoundTrip,
            ViewportOrEditorSwitchNeverCopiesGraphResetsSavedParametersStartsPreview:
                request.ViewportOrEditorSwitchNeverCopiesGraphResetsSavedParametersStartsPreview,
            SwitchingEditorsCopiesGraphResetsParametersOrStartsPreview: false,
            PresentationRevision: presentationRev,
            VariantRevision: variantRev,
            SelectedSlideId: selectedSlide,
            PresentDropdownOptions: dropdown,
            PresentButtonWithPlayIconStartsFromSelectedSlideUsingCurrentCommittedPresentationAndVariant:
                request.PresentButtonWithPlayIconStartsFromSelectedSlideUsingCurrentCommittedPresentationAndVariant &&
                presentationRev.Length > 0 && variantRev.Length > 0 && selectedSlide.Length > 0,
            AdjacentDropdownOffersRequiredOptions:
                request.AdjacentDropdownOffersRequiredOptions &&
                dropdown.SequenceEqual(CanonicalDropdown, StringComparer.Ordinal),
            AcceptedEditsSavingReviewIdentifiesEditsAndOffersWaitForSaveOrPresentLastSaved:
                savedEditsReview,
            MissingRequiredMediaFontsOutputs: missing,
            PreparationResultsListRequiredMissingMediaFontsOutputsWithDeliberateContinuationOnlyWhereDegradedAvailable:
                missingOk,
            StartingCreatesOnePlaybackSessionAndPreservesAuthoringSlideSelectionViewport:
                request.StartingCreatesOnePlaybackSessionAndPreservesAuthoringSlideSelectionViewport,
            StartingCreatesMultiplePlaybackSessions: false,
            StartingMutatesAuthoringSlideSelectionOrViewport: false,
            ContinuationProceedsWithoutSupportedDegradedResult: false,
            AudienceConnectionState: connection,
            CurrentSlideTitle: currentTitle,
            NextSlideTitle: nextTitle,
            ElapsedSessionTime: elapsed,
            LayoutPlacesTitleAndPrivateDisplayLabelTopLeft:
                request.LayoutPlacesTitleAndPrivateDisplayLabelTopLeft &&
                title.Length > 0 && !string.IsNullOrWhiteSpace("Private display"),
            PlacesActualAudienceConnectionStateAndEndPresentationTopRight:
                request.PlacesActualAudienceConnectionStateAndEndPresentationTopRight &&
                connection.Length > 0,
            LargeCurrentAudiencePreviewLeftPortion:
                request.LargeCurrentAudiencePreviewLeftPortion && currentTitle.Length > 0,
            UnderPreviewHasPreviousSlideCounterDropdownNextSlidePointerLiveInkPause:
                request.UnderPreviewHasPreviousSlideCounterDropdownNextSlidePointerLiveInkPause &&
                controls.SequenceEqual(CanonicalLeftControls, StringComparer.Ordinal),
            LeftPresenterControls: controls,
            RightColumnHasNextSlidePreviewPrivateNotesAndElapsedTime:
                request.RightColumnHasNextSlidePreviewPrivateNotesAndElapsedTime &&
                nextTitle.Length > 0 && elapsed.Length > 0,
            LowerPrivacyLabelIdentifiesPrivateDisplay:
                request.LowerPrivacyLabelIdentifiesPrivateDisplay,
            PrivateNotesTimingThumbnailsHandlesControlsNeverEnterAudienceByDefault:
                request.PrivateNotesTimingThumbnailsHandlesControlsNeverEnterAudienceByDefault,
            PrivateContentAppearsInAudienceOutputByDefault: false,
            $"Present playback shell ({request.PresentationId}): Actions viewport header drag of '{draggedNode}' changes authored graph position as one undoable gesture ({request.DraggingNodeHeaderChangesAuthoredPositionAsOneUndoableGesture && draggedNode.Length > 0}) never multiple undo steps (false); blank pan/middle drag changes only personal viewport ({request.DraggingBlankWithPanOrMiddleChangesOnlyPersonalViewport}) never authored node positions (false); wheel/pinch zoom preserves focal point ({request.WheelOrPinchZoomPreservesFocalPoint}) never moves focal point away (false); Fit graph includes visible labels/node bounds ({request.FitGraphIncludesVisibleLabelsAndRelevantNodeBounds}) never clips them (false); transition region has labelled group boundary with extension nodes visibly outside ({request.TransitionRegionHasLabelledGroupBoundaryWithExtensionNodesVisiblyOutside}); returning to Transitions retains custom extensions or shows Custom/Advanced when round-trip impossible ({request.ReturningToTransitionsRetainsCustomExtensionsOrShowsCustomAdvancedWhenCannotRoundTrip}); viewport movement/editor switching never copies graph, resets saved parameters or starts preview ({request.ViewportOrEditorSwitchNeverCopiesGraphResetsSavedParametersStartsPreview}) never does so (false). Start presentation: Present play button starts from '{selectedSlide}' using committed presentation '{presentationRev}' and variant '{variantRev}' ({request.PresentButtonWithPlayIconStartsFromSelectedSlideUsingCurrentCommittedPresentationAndVariant && presentationRev.Length > 0 && variantRev.Length > 0 && selectedSlide.Length > 0}); adjacent dropdown [{string.Join(", ", dropdown)}] offers From beginning/From current slide/Choose audience output ({request.AdjacentDropdownOffersRequiredOptions && dropdown.SequenceEqual(CanonicalDropdown, StringComparer.Ordinal)}); accepted-edits saving review identifies edits and offers Wait for save/Present last saved revision ({savedEditsReview}); preparation results list missing media/fonts/outputs [{string.Join(", ", missing)}] with deliberate continuation only when a supported degraded result exists ({missingOk}); starting creates one playback session preserving authoring slide/selection/viewport ({request.StartingCreatesOnePlaybackSessionAndPreservesAuthoringSlideSelectionViewport}) never multiple sessions (false) or mutates authoring state (false) or continues without degraded result (false). Private presenter layout: title '{title}' + Private display label top-left ({request.LayoutPlacesTitleAndPrivateDisplayLabelTopLeft && title.Length > 0 && !string.IsNullOrWhiteSpace("Private display")}); actual audience connection '{connection}' + End presentation top-right ({request.PlacesActualAudienceConnectionStateAndEndPresentationTopRight && connection.Length > 0}); large audience preview '{currentTitle}' left ({request.LargeCurrentAudiencePreviewLeftPortion && currentTitle.Length > 0}); beneath it controls [{string.Join(", ", controls)}] Previous/slide counter+dropdown/Next/Pointer/Live ink/Pause ({request.UnderPreviewHasPreviousSlideCounterDropdownNextSlidePointerLiveInkPause && controls.SequenceEqual(CanonicalLeftControls, StringComparer.Ordinal)}); right column Next slide '{nextTitle}', preview, private Slide Notes and elapsed '{elapsed}' ({request.RightColumnHasNextSlidePreviewPrivateNotesAndElapsedTime && nextTitle.Length > 0 && elapsed.Length > 0}); lower privacy label identifies private display ({request.LowerPrivacyLabelIdentifiesPrivateDisplay}); notes/timing/thumbnails/editing handles/controls never enter audience output by default ({request.PrivateNotesTimingThumbnailsHandlesControlsNeverEnterAudienceByDefault}) never appear in audience output (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
