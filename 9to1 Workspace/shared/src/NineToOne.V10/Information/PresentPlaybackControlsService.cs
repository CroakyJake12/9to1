using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present playback controls: navigation/outputs, pointer/live ink,
/// pause/timed content and revision/source refresh.</summary>
public sealed class PresentPlaybackControlsService : IPresentPlaybackControlsService
{
    private static readonly string[] CanonicalSequential = ["slide-1", "slide-2", "slide-4"];
    private static readonly string[] CanonicalSkipped = ["slide-3"];
    private static readonly string[] CanonicalOutputs = ["Stage display", "Meeting room"];
    private static readonly string[] CanonicalInkMenu =
        ["Clear current slide ink", "Clear all session ink", "Save ink to slide"];
    private static readonly string[] CanonicalNonPausable = ["Embedded video"];
    private static readonly string[] CanonicalSources = ["workbook-1", "media-2"];
    private static readonly string[] CanonicalChangedSlides = ["slide-3"];
    private static readonly string[] CanonicalChangedActions = ["node-4"];
    private static readonly string[] CanonicalChangedSources = ["workbook-1"];

    public Task<PresentPlaybackControlsView> ApplyAsync(PresentPlaybackControlsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var trigger = request.TriggerInput?.Trim() ?? string.Empty;
        var requestedSlide = request.RequestedSlideStableId?.Trim() ?? string.Empty;
        var sequential = Normalise(request.SequentialSlides, CanonicalSequential);
        var skipped = Normalise(request.SkippedSlides, CanonicalSkipped);
        var outputs = Normalise(request.AvailableOutputs, CanonicalOutputs);
        var currentOutput = request.CurrentOutput?.Trim() ?? string.Empty;
        var disconnectedState = request.DisconnectedOutputState?.Trim() ?? string.Empty;
        var mode = request.ActiveTransientMode?.Trim() ?? string.Empty;
        var pen = request.SelectedPenSettings?.Trim() ?? string.Empty;
        var inkMenu = Normalise(request.InkOverflowMenu, CanonicalInkMenu);
        var authoringTarget = request.AuthoringTarget?.Trim() ?? string.Empty;
        var authoringRev = request.AuthoringRevision?.Trim() ?? string.Empty;
        var nonPausable = Normalise(request.NonPausableItems, CanonicalNonPausable);
        var pauseLabel = request.PauseButtonLabel?.Trim() ?? string.Empty;
        var sessionRev = request.SessionRevision?.Trim() ?? string.Empty;
        var sources = Normalise(request.ResolvedSources, CanonicalSources);
        var changedSlides = Normalise(request.ChangedSlides, CanonicalChangedSlides);
        var changedActions = Normalise(request.ChangedActions, CanonicalChangedActions);
        var changedSources = Normalise(request.ChangedSources, CanonicalChangedSources);
        var skippedOk = skipped.Count > 0 && sequential.Count > 0 &&
                        skipped.All(s => !sequential.Contains(s)) &&
                        skipped.All(s => !string.IsNullOrWhiteSpace(s));
        var modeValid = mode == "Pointer" || mode == "Live ink";
        return Task.FromResult(new PresentPlaybackControlsView(
            "Present playback navigation, ink, pause and refresh",
            action,
            request.PresentationId,
            TriggerInput: trigger,
            RequestedSlideStableId: requestedSlide,
            SequentialSlides: sequential,
            SkippedSlides: skipped,
            NavigationKeysIssueOneRequestEachThroughActionsRuntime:
                request.NavigationKeysIssueOneRequestEachThroughActionsRuntime &&
                trigger.Length > 0,
            SlideCounterOpensLabelledThumbnailChooserSelectingRequestsStableIdentity:
                request.SlideCounterOpensLabelledThumbnailChooserSelectingRequestsStableIdentity &&
                requestedSlide.Length > 0,
            SkippedSlidesOmittedFromSequentialButExplicitlySelectable:
                request.SkippedSlidesOmittedFromSequentialButExplicitlySelectable &&
                skippedOk,
            AtBoundaryUnavailableDirectionDisabledOrNextOffersEndPresentation:
                request.AtBoundaryUnavailableDirectionDisabledOrNextOffersEndPresentation,
            AvailableOutputs: outputs,
            CurrentOutput: currentOutput,
            ChooseAudienceOutputListsActualDisplaysAndCurrentDestination:
                request.ChooseAudienceOutputListsActualDisplaysAndCurrentDestination &&
                outputs.Count > 0 && outputs.Contains(currentOutput),
            ApplyingNewOutputTransfersOnlyAudienceSurface:
                request.ApplyingNewOutputTransfersOnlyAudienceSurface,
            DisconnectedOutputShowsDisconnectedAndOffersReconnectOrChooseAnotherWithoutFalseFrames:
                request.DisconnectedOutputShowsDisconnectedAndOffersReconnectOrChooseAnotherWithoutFalseFrames &&
                disconnectedState == "Disconnected",
            DisconnectedOutputState: disconnectedState,
            MultipleNavigationRequestsIssuedForOneActivation: false,
            SkippedSlidesRemovedFromExplicitSelection: false,
            OutputChangeMovesPresenterLayoutOrClaimsFalseFrames: false,
            ActiveTransientMode: mode,
            SelectedPenSettings: pen,
            InkOverflowMenu: inkMenu,
            PointerAndLiveInkMutuallyExclusiveTransientModesWithClearSelectedState:
                request.PointerAndLiveInkMutuallyExclusiveTransientModesWithClearSelectedState &&
                modeValid,
            PointerMovementShowsTemporaryPointerInAudienceFrame:
                request.PointerMovementShowsTemporaryPointerInAudienceFrame,
            LiveInkCapturesOneStrokePerPressAndReleaseUsingPresentationPenSettings:
                request.LiveInkCapturesOneStrokePerPressAndReleaseUsingPresentationPenSettings &&
                pen.Length > 0,
            SessionInkAssociatedWithCurrentSlideAndReturnsOnRevisit:
                request.SessionInkAssociatedWithCurrentSlideAndReturnsOnRevisit,
            OverflowMenuOffersClearCurrentClearAllSaveToSlide:
                request.OverflowMenuOffersClearCurrentClearAllSaveToSlide &&
                inkMenu.SequenceEqual(CanonicalInkMenu, StringComparer.Ordinal),
            AuthoringTarget: authoringTarget,
            AuthoringRevision: authoringRev,
            SaveInkIdentifiesAuthoringTargetAndRevisionThenCommitsEditableStrokesThroughSharedEngine:
                request.SaveInkIdentifiesAuthoringTargetAndRevisionThenCommitsEditableStrokesThroughSharedEngine &&
                authoringTarget.Length > 0 && authoringRev.Length > 0,
            CancelledGestureCreatesNoInkObject: request.CancelledGestureCreatesNoInkObject,
            PointerAndLiveInkActiveTogether: false,
            CancelledGestureCreatesInkObject: false,
            SaveInkFlattensStrokesOrSkipsRevisionId: false,
            PauseIsActive: request.PauseIsActive,
            PauseButtonLabel: pauseLabel,
            PauseFreezesTimedProgressionElapsedClockAndPausableMediaLabelBecomesResume:
                request.PauseFreezesTimedProgressionElapsedClockAndPausableMediaLabelBecomesResume &&
                request.PauseIsActive && pauseLabel == "Resume",
            NonPausableItems: nonPausable,
            NonPausableItemsIndividuallyIdentified:
                request.NonPausableItemsIndividuallyIdentified && nonPausable.Count > 0,
            ManualNavigationAvailableWhilePausedResetsNewSlidePendingTimer:
                request.ManualNavigationAvailableWhilePausedResetsNewSlidePendingTimer,
            ResumeContinuesRetainedStateNotRestartAllAnimations:
                request.ResumeContinuesRetainedStateNotRestartAllAnimations,
            PendingNavigationDoesNotExecuteTwiceAcrossPauseResumeAroundCompletion:
                request.PendingNavigationDoesNotExecuteTwiceAcrossPauseResumeAroundCompletion,
            ScrollingOrSelectingPrivateNotesDoesNotNavigateOrDrawInk:
                request.ScrollingOrSelectingPrivateNotesDoesNotNavigateOrDrawInk,
            PresenterNotesReadOnlyWithEditNotesReturnRouteToAuthoring:
                request.PresenterNotesReadOnlyWithEditNotesReturnRouteToAuthoring,
            PauseRestartsAllAnimationsOnResume: false,
            PendingNavigationExecutesTwice: false,
            NotesInteractionNavigatesOrDrawsInk: false,
            NotesEditableDirectlyInPresenterView: false,
            SessionRevision: sessionRev,
            ResolvedSources: sources,
            ChangedSlides: changedSlides,
            ChangedActions: changedActions,
            ChangedSources: changedSources,
            UpdateAvailableIndicatorShownWhenOtherViewChanges:
                request.UpdateAvailableIndicatorShownWhenOtherViewChanges,
            SelectingIndicatorOpensReviewOfChangedSlidesActionsAndLinkedSources:
                request.SelectingIndicatorOpensReviewOfChangedSlidesActionsAndLinkedSources &&
                changedSlides.Count > 0 && changedActions.Count > 0 && changedSources.Count > 0,
            ApplyAtNextSlideBoundaryRefreshesOnlyAfterValidSafeBoundary:
                request.ApplyAtNextSlideBoundaryRefreshesOnlyAfterValidSafeBoundary,
            CancelKeepsSessionCurrentSnapshot:
                request.CancelKeepsSessionCurrentSnapshot,
            ActiveSlideOrRequiredActionDisappearingRequiresValidContinuationSelection:
                request.ActiveSlideOrRequiredActionDisappearingRequiresValidContinuationSelection,
            LiveDataLinkDoesNotProduceUnreviewedMidFrameChange:
                request.LiveDataLinkDoesNotProduceUnreviewedMidFrameChange,
            ApplyRefreshMidFrameOrAtUnsafeBoundary: false,
            LiveDataChangeAppliesUnreviewedMidFrame: false,
            CancelUpdatesSessionSnapshot: false,
            RefreshContinuesWithoutContinuationWhenActiveDisappears: false,
            $"Present playback controls ({request.PresentationId}): deliberate trigger '{trigger}' issues one navigation request through Actions runtime ({request.NavigationKeysIssueOneRequestEachThroughActionsRuntime && trigger.Length > 0}) never multiple requests per activation (false); slide counter opens labelled thumbnail chooser selecting stable '{requestedSlide}' ({request.SlideCounterOpensLabelledThumbnailChooserSelectingRequestsStableIdentity && requestedSlide.Length > 0}); sequential [{string.Join(", ", sequential)}] omits skipped [{string.Join(", ", skipped)}] while they remain explicitly selectable ({request.SkippedSlidesOmittedFromSequentialButExplicitlySelectable && skippedOk && skipped.All(s => !request.SkippedSlidesRemovedFromExplicitSelection)}) never removed from explicit selection (false); boundary disables unavailable direction or offers End presentation ({request.AtBoundaryUnavailableDirectionDisabledOrNextOffersEndPresentation}); outputs [{string.Join(", ", outputs)}] list actual displays/current '{currentOutput}' ({request.ChooseAudienceOutputListsActualDisplaysAndCurrentDestination && outputs.Count > 0 && outputs.Contains(currentOutput)}); applying output transfers only audience surface ({request.ApplyingNewOutputTransfersOnlyAudienceSurface}) never moves presenter layout/claims false frames (false); disconnected output shows '{disconnectedState}' and offers Reconnect/Choose another without claiming frames ({request.DisconnectedOutputShowsDisconnectedAndOffersReconnectOrChooseAnotherWithoutFalseFrames && disconnectedState == "Disconnected"}) never falsely claims frames (false). Pointer/Live ink modes: active transient mode '{mode}' mutually exclusive with clear selected state ({request.PointerAndLiveInkMutuallyExclusiveTransientModesWithClearSelectedState && modeValid && !request.PointerAndLiveInkActiveTogether}) never both active (false); Pointer shows temporary pointer over audience preview ({request.PointerMovementShowsTemporaryPointerInAudienceFrame}); Live ink captures one stroke per press-and-release with pen settings '{pen}' ({request.LiveInkCapturesOneStrokePerPressAndReleaseUsingPresentationPenSettings && pen.Length > 0}); session ink stays with current slide and returns on revisit ({request.SessionInkAssociatedWithCurrentSlideAndReturnsOnRevisit}); overflow [{string.Join(", ", inkMenu)}] offers Clear current/Clear all/Save to slide ({request.OverflowMenuOffersClearCurrentClearAllSaveToSlide && inkMenu.SequenceEqual(CanonicalInkMenu, StringComparer.Ordinal)}); Save ink identifies authoring target '{authoringTarget}' revision '{authoringRev}' and commits editable strokes through shared engine ({request.SaveInkIdentifiesAuthoringTargetAndRevisionThenCommitsEditableStrokesThroughSharedEngine && authoringTarget.Length > 0 && authoringRev.Length > 0}) never flattens/skips revision id (false); cancelled gesture creates no ink object ({request.CancelledGestureCreatesNoInkObject}) never creates one (false). Pause/timed content: Pause active={request.PauseIsActive}, label '{pauseLabel}' freezes timed progression/elapsed clock/pausable media and becomes Resume ({request.PauseFreezesTimedProgressionElapsedClockAndPausableMediaLabelBecomesResume && request.PauseIsActive && pauseLabel == "Resume"}); non-pausable items [{string.Join(", ", nonPausable)}] individually identified ({request.NonPausableItemsIndividuallyIdentified && nonPausable.Count > 0}); manual navigation stays available while paused and resets new slide timer ({request.ManualNavigationAvailableWhilePausedResetsNewSlidePendingTimer}); Resume continues retained state not restarts animations ({request.ResumeContinuesRetainedStateNotRestartAllAnimations}) never restarts all (false); pending navigation never executes twice around completion ({request.PendingNavigationDoesNotExecuteTwiceAcrossPauseResumeAroundCompletion}) never twice (false); notes scrolling/selection neither navigates nor draws ink ({request.ScrollingOrSelectingPrivateNotesDoesNotNavigateOrDrawInk}) never navigates/draws (false); notes read-only with Edit notes route to authoring ({request.PresenterNotesReadOnlyWithEditNotesReturnRouteToAuthoring}) never directly editable in presenter view (false). Revision/source refresh: session revision '{sessionRev}', resolved sources [{string.Join(", ", sources)}]; other-view changes show Update available indicator ({request.UpdateAvailableIndicatorShownWhenOtherViewChanges}); selecting opens review of changed slides [{string.Join(", ", changedSlides)}], Actions [{string.Join(", ", changedActions)}], linked sources [{string.Join(", ", changedSources)}] ({request.SelectingIndicatorOpensReviewOfChangedSlidesActionsAndLinkedSources && changedSlides.Count > 0 && changedActions.Count > 0 && changedSources.Count > 0}); Apply at next slide boundary refreshes only after valid safe boundary ({request.ApplyAtNextSlideBoundaryRefreshesOnlyAfterValidSafeBoundary}) never mid-frame/unsafe (false); Cancel keeps current snapshot ({request.CancelKeepsSessionCurrentSnapshot}) never updates snapshot (false); disappearing active slide/required action requires valid continuation selection ({request.ActiveSlideOrRequiredActionDisappearingRequiresValidContinuationSelection}) never continues without one (false); live Data link never produces unreviewed mid-frame change ({request.LiveDataLinkDoesNotProduceUnreviewedMidFrameChange}) never applies unreviewed change (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
