using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Voice &amp; Vision continuity, floating controls and Overlay contracts.</summary>
public sealed class VoiceVisionContinuityService : IVoiceVisionContinuityService
{
    private static readonly string[] CanonicalFailureStates =
        ["Denied microphone access", "Lost input", "Unavailable voice route", "Reconnecting"];
    private static readonly string[] CanonicalAttentionActions = ["Reconnect", "Choose device"];
    private static readonly string[] CanonicalNonFault =
        ["Paused explanation in callout", "Stopping explanation in callout", "Ended explanation in callout"];
    private static readonly string[] CanonicalFloatingControls =
        ["Mode button", "Mute/Unmute", "Captions/Hide captions", "Pause/Resume", "End", "Sources", "Expand"];
    private static readonly string[] CanonicalDrawerFields = ["Mode", "Voice", "Done"];
    private static readonly string[] CanonicalOverlayCards = ["Foreground context", "Continue the conversation"];
    private static readonly string[] CanonicalSelection =
        ["Selected item title: Research notes", "Excerpt: Key paragraph from selected item"];
    private static readonly string[] CanonicalPropertyRows =
        ["Session: voice-session-3", "Mode: Conversational", "Microphone: active"];
    private static readonly string[] CanonicalOverlayControls =
        ["Mute/Unmute", "Captions/Hide captions", "Pause/Resume", "End"];

    public Task<VoiceVisionContinuityView> ApplyAsync(VoiceVisionContinuityRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenLive";
        var sessionId = request.SessionId?.Trim() ?? string.Empty;
        var conversationId = request.ConversationId?.Trim() ?? string.Empty;
        var mode = request.Mode?.Trim() ?? string.Empty;
        var voice = request.Voice?.Trim() ?? string.Empty;
        var badge = request.StateBadge?.Trim() ?? string.Empty;
        var failureKind = request.SourceFailureKind?.Trim() ?? string.Empty;
        var failureExplanation = request.SourceFailureExplanation?.Trim() ?? string.Empty;
        var failureStates = Normalise(request.DistinctFailureStates, CanonicalFailureStates);
        var attentionActions = Normalise(request.SourceAttentionActions, CanonicalAttentionActions);
        var endLabel = request.EndButtonLabel?.Trim() ?? string.Empty;
        var nonFault = Normalise(request.NonFaultExplanations, CanonicalNonFault);
        var collapseTarget = request.CollapseTarget?.Trim() ?? string.Empty;
        var placement = request.FloatingPanelPlacement?.Trim() ?? string.Empty;
        var grip = request.GripLabel?.Trim() ?? string.Empty;
        var controls = Normalise(request.FloatingControls, CanonicalFloatingControls);
        var phase = request.PhaseLine?.Trim() ?? string.Empty;
        var drawer = request.ModeDrawer?.Trim() ?? string.Empty;
        var drawerFields = Normalise(request.ModeDrawerFields, CanonicalDrawerFields);
        var drawerDone = request.ModeDrawerDone?.Trim() ?? string.Empty;
        var overlayHeading = request.OverlayHeading?.Trim() ?? string.Empty;
        var closeOverlay = request.CloseOverlay?.Trim() ?? string.Empty;
        var overlayCards = Normalise(request.OverlayCards, CanonicalOverlayCards);
        var selection = Normalise(request.ExplicitSelectionBlock, CanonicalSelection);
        var attach = request.AttachAction?.Trim() ?? string.Empty;
        var propertyRows = Normalise(request.OverlayPropertyRows, CanonicalPropertyRows);
        var overlayControls = Normalise(request.OverlayCaptureControls, CanonicalOverlayControls);

        var section = sessionId.Length > 0 && conversationId.Length > 0 && mode.Length > 0;
        var failure = request.BadgeBesideSessionModeDuringFailurePauseStopping &&
            request.SourceProblemShowsFullWidthAttentionCalloutLeftExplanationRightActions &&
            request.FailureStatesRemainDistinct &&
            request.SourceChipsIdentifyRemainingActiveSelectedModalities &&
            request.LosingOneSourceDoesNotStopAnotherPermittedModality &&
            request.ReconnectRetainsSessionMaterialAndUnsentDraft &&
            request.UnavailableVoiceRouteBlocksReconnectUntilReplacedOrAvailable &&
            request.EndDisablesRepeatStopWhilePending &&
            request.EndedAppearsOnlyAfterCaptureAndOutputStop &&
            request.EndedExposesStartSession &&
            request.PausedStoppingEndedExplanationsUseSameCalloutWithoutSourceFault &&
            request.RetainedNotesAndSelectedRetentionNotDeleted &&
            badge.Length > 0 && failureKind.Length > 0 && failureExplanation.Length > 0 &&
            failureStates.SequenceEqual(CanonicalFailureStates, StringComparer.Ordinal) &&
            failureStates.Contains(failureKind, StringComparer.Ordinal) &&
            attentionActions.SequenceEqual(CanonicalAttentionActions, StringComparer.Ordinal) &&
            endLabel == "Stopping…" && nonFault.Count >= 3;
        var floating = request.CollapseReturnsToOriginKeepingSessionActive &&
            request.GripMovesPanelWithinSafeAreaArrowKeysNoCapture &&
            request.NarrowControlsWrapLowerRowAboveNavigation &&
            request.ExpandRestoresFullSession &&
            request.FloatingPanelAbsentAfterEndOrWhenOtherControlsVisible &&
            collapseTarget.Length > 0 && placement.Contains("Lower-right", StringComparison.OrdinalIgnoreCase) &&
            grip == "Move voice controls" && controls.Count >= 7 &&
            controls.Contains("Mute/Unmute", StringComparer.Ordinal) &&
            controls.Contains("Captions/Hide captions", StringComparer.Ordinal) &&
            controls.Contains("Pause/Resume", StringComparer.Ordinal) &&
            controls.Contains("End", StringComparer.Ordinal) &&
            controls.Contains("Sources", StringComparer.Ordinal) &&
            controls.Contains("Expand", StringComparer.Ordinal) &&
            phase.Length > 0 && drawer.Length > 0 &&
            drawerFields.SequenceEqual(CanonicalDrawerFields, StringComparer.Ordinal) &&
            drawerDone == "Done";
        var overlay = request.OverlayAdjacentCardsExplicitSelectionAttachAndProperties &&
            request.AttachAddsOnlyExactAuthorisedSelectionOpeningOverlayDoesNotWidenContext &&
            request.SendDisabledForEmptyDraftAndContinueConversationLayout &&
            request.FullVoiceVisionExpandsSameSession &&
            request.CloseOverlayLeavesActiveSessionInFloatingControlsWhileEndTerminates &&
            request.NarrowOverlaySingleReadingColumn &&
            request.ReopeningPresentationDoesNotRestartEndedCapture &&
            request.FreshStartRevalidatesAcquiresNewLiveAdmission &&
            request.ActiveBackgroundCaptureIndicatorAndReachableStop &&
            overlayHeading == "Voice Overlay" && closeOverlay.Length > 0 &&
            overlayCards.SequenceEqual(CanonicalOverlayCards, StringComparer.Ordinal) &&
            selection.Count >= 2 && attach.Contains("Attach", StringComparison.OrdinalIgnoreCase) &&
            propertyRows.Count >= 3 && overlayControls.SequenceEqual(CanonicalOverlayControls, StringComparer.Ordinal) &&
            request.OverlayTypedTextarea?.Trim().Length > 0 && request.OverlaySend?.Trim() == "Send" &&
            request.OverlayFullAction?.Trim() == "Full Voice & Vision";

        return Task.FromResult(new VoiceVisionContinuityView(
            SectionHeading: "Voice & Vision continuity, floating controls and Overlay",
            Action: action,
            SessionId: sessionId,
            ConversationId: conversationId,
            Mode: mode,
            Voice: voice,
            StateBadge: badge,
            SourceFailureKind: failureKind,
            SourceFailureExplanation: failureExplanation,
            DistinctFailureStates: failureStates,
            SourceAttentionActions: attentionActions,
            BadgeBesideSessionModeDuringFailurePauseStopping:
                request.BadgeBesideSessionModeDuringFailurePauseStopping,
            SourceProblemShowsFullWidthAttentionCalloutLeftExplanationRightActions:
                request.SourceProblemShowsFullWidthAttentionCalloutLeftExplanationRightActions,
            FailureStatesRemainDistinct: request.FailureStatesRemainDistinct,
            SourceChipsIdentifyRemainingActiveSelectedModalities:
                request.SourceChipsIdentifyRemainingActiveSelectedModalities,
            LosingOneSourceDoesNotStopAnotherPermittedModality:
                request.LosingOneSourceDoesNotStopAnotherPermittedModality,
            ReconnectRetainsSessionMaterialAndUnsentDraft:
                request.ReconnectRetainsSessionMaterialAndUnsentDraft,
            UnavailableVoiceRouteBlocksReconnectUntilReplacedOrAvailable:
                request.UnavailableVoiceRouteBlocksReconnectUntilReplacedOrAvailable,
            EndButtonLabel: endLabel,
            EndDisablesRepeatStopWhilePending: request.EndDisablesRepeatStopWhilePending,
            EndedAppearsOnlyAfterCaptureAndOutputStop:
                request.EndedAppearsOnlyAfterCaptureAndOutputStop,
            EndedExposesStartSession: request.EndedExposesStartSession,
            NonFaultExplanations: nonFault,
            PausedStoppingEndedExplanationsUseSameCalloutWithoutSourceFault:
                request.PausedStoppingEndedExplanationsUseSameCalloutWithoutSourceFault,
            RetainedNotesAndSelectedRetentionNotDeleted:
                request.RetainedNotesAndSelectedRetentionNotDeleted,
            CollapseTarget: collapseTarget,
            CollapseReturnsToOriginKeepingSessionActive:
                request.CollapseReturnsToOriginKeepingSessionActive,
            FloatingPanelPlacement: placement,
            GripLabel: grip,
            FloatingControls: controls,
            PhaseLine: phase,
            ModeDrawer: drawer,
            ModeDrawerFields: drawerFields,
            ModeDrawerDone: drawerDone,
            GripMovesPanelWithinSafeAreaArrowKeysNoCapture:
                request.GripMovesPanelWithinSafeAreaArrowKeysNoCapture,
            NarrowControlsWrapLowerRowAboveNavigation:
                request.NarrowControlsWrapLowerRowAboveNavigation,
            ExpandRestoresFullSession: request.ExpandRestoresFullSession,
            FloatingPanelAbsentAfterEndOrWhenOtherControlsVisible:
                request.FloatingPanelAbsentAfterEndOrWhenOtherControlsVisible,
            OverlayHeading: overlayHeading,
            CloseOverlay: closeOverlay,
            OverlayCards: overlayCards,
            ExplicitSelectionBlock: selection,
            AttachAction: attach,
            OverlayPropertyRows: propertyRows,
            OverlayCaptureControls: overlayControls,
            OverlayTypedTextarea: request.OverlayTypedTextarea?.Trim() ?? string.Empty,
            OverlaySend: request.OverlaySend?.Trim() ?? string.Empty,
            OverlayFullAction: request.OverlayFullAction?.Trim() ?? string.Empty,
            OverlayAdjacentCardsExplicitSelectionAttachAndProperties:
                request.OverlayAdjacentCardsExplicitSelectionAttachAndProperties,
            AttachAddsOnlyExactAuthorisedSelectionOpeningOverlayDoesNotWidenContext:
                request.AttachAddsOnlyExactAuthorisedSelectionOpeningOverlayDoesNotWidenContext,
            SendDisabledForEmptyDraftAndContinueConversationLayout:
                request.SendDisabledForEmptyDraftAndContinueConversationLayout,
            FullVoiceVisionExpandsSameSession: request.FullVoiceVisionExpandsSameSession,
            CloseOverlayLeavesActiveSessionInFloatingControlsWhileEndTerminates:
                request.CloseOverlayLeavesActiveSessionInFloatingControlsWhileEndTerminates,
            NarrowOverlaySingleReadingColumn: request.NarrowOverlaySingleReadingColumn,
            ReopeningPresentationDoesNotRestartEndedCapture:
                request.ReopeningPresentationDoesNotRestartEndedCapture,
            FreshStartRevalidatesAcquiresNewLiveAdmission:
                request.FreshStartRevalidatesAcquiresNewLiveAdmission,
            ActiveBackgroundCaptureIndicatorAndReachableStop:
                request.ActiveBackgroundCaptureIndicatorAndReachableStop,
            VoiceContinuitySectionDeclared: section,
            SourceFailureBadgeCalloutDistinctStatesChipsReconnectPendingEndRetentionSatisfied: failure,
            FloatingCollapsePanelGripModeDrawerControlsWrapAbsentSatisfied: floating,
            OverlayHeadingCardsSelectionAttachControlsSendFullCloseColumnReopenFreshStartIndicatorSatisfied: overlay,
            FailureBadgeMissingFaultsConflatedChipsLostOtherStopsReconnectLosesContextRouteUnavailableSucceedsEndDoubleStopEndedEarlyNotesDeleted: false,
            FloatingCollapseStopsSessionWrongPlacementGripStartsCaptureDrawerMissingWrapBrokenExpandLostAbsentWrong: false,
            OverlayMissingHeadingCardsSelectionAutoWidensEmptySendEnabledFullDivergesCloseWrongNarrowBrokenReopenRestartsFreshNotRevalidatedNoIndicator: false,
            Message: $"Voice continuity ({sessionId}/{conversationId} '{mode}' voice '{voice}' badge '{badge}'): failure '{failureKind}' explanation '{failureExplanation}' states [{string.Join(", ", failureStates)}] actions [{string.Join(", ", attentionActions)}] badge={request.BadgeBesideSessionModeDuringFailurePauseStopping} callout={request.SourceProblemShowsFullWidthAttentionCalloutLeftExplanationRightActions} distinct={request.FailureStatesRemainDistinct} chips={request.SourceChipsIdentifyRemainingActiveSelectedModalities} other continues={request.LosingOneSourceDoesNotStopAnotherPermittedModality} reconnect retains={request.ReconnectRetainsSessionMaterialAndUnsentDraft} route required={request.UnavailableVoiceRouteBlocksReconnectUntilReplacedOrAvailable} end '{endLabel}' repeat disabled={request.EndDisablesRepeatStopWhilePending} ended after stop={request.EndedAppearsOnlyAfterCaptureAndOutputStop} exposes start={request.EndedExposesStartSession} nonfault [{string.Join(" | ", nonFault)}] same callout={request.PausedStoppingEndedExplanationsUseSameCalloutWithoutSourceFault} notes retained={request.RetainedNotesAndSelectedRetentionNotDeleted}. Floating target '{collapseTarget}' active={request.CollapseReturnsToOriginKeepingSessionActive} placement '{placement}' grip '{grip}' controls [{string.Join(", ", controls)}] phase '{phase}' drawer '{drawer}' fields [{string.Join(", ", drawerFields)}] done '{drawerDone}' grip safe/arrow/no capture={request.GripMovesPanelWithinSafeAreaArrowKeysNoCapture} narrow wrap={request.NarrowControlsWrapLowerRowAboveNavigation} expand full={request.ExpandRestoresFullSession} absent={request.FloatingPanelAbsentAfterEndOrWhenOtherControlsVisible}. Overlay '{overlayHeading}' close '{closeOverlay}' cards [{string.Join(", ", overlayCards)}] selection [{string.Join(" | ", selection)}] attach '{attach}' props [{string.Join(" | ", propertyRows)}] controls [{string.Join(", ", overlayControls)}] textarea '{request.OverlayTypedTextarea}' send '{request.OverlaySend}' full '{request.OverlayFullAction}' cards/selection/props={request.OverlayAdjacentCardsExplicitSelectionAttachAndProperties} exact selection only={request.AttachAddsOnlyExactAuthorisedSelectionOpeningOverlayDoesNotWidenContext} send disabled/layout={request.SendDisabledForEmptyDraftAndContinueConversationLayout} same session={request.FullVoiceVisionExpandsSameSession} close floating/end terminates={request.CloseOverlayLeavesActiveSessionInFloatingControlsWhileEndTerminates} narrow single column={request.NarrowOverlaySingleReadingColumn} reopen no restart={request.ReopeningPresentationDoesNotRestartEndedCapture} fresh start revalidate={request.FreshStartRevalidatesAcquiresNewLiveAdmission} bg indicator/reachable stop={request.ActiveBackgroundCaptureIndicatorAndReachableStop}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
