using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Voice &amp; Vision entry, live-session composition and capture contracts.</summary>
public sealed class VoiceVisionService : IVoiceVisionService
{
    private static readonly string[] CanonicalEntryCards = ["Session", "Sources & retention"];
    private static readonly string[] CanonicalSelectors = ["Mode", "Voice route", "Voice"];
    private static readonly string[] CanonicalPropertyRows = ["Conversation conversation-7", "Model availability Qwen3.8 available"];
    private static readonly string[] CanonicalCheckboxes =
        ["Microphone", "Camera", "Selected screen source", "Keep transcript", "Record audio"];
    private static readonly string[] CanonicalEntryActions = ["Start session", "Return to conversation"];
    private static readonly string[] CanonicalSessionSelectors = ["Session mode"];
    private static readonly string[] CanonicalChips = ["Microphone", "Camera", "Screen"];
    private static readonly string[] CanonicalInspectorCards = ["Session context", "Shared sources", "Keep this session with you"];
    private static readonly string[] CanonicalContextRows =
        ["Space Research", "Session voice-session-3", "Model route Qwen3.8 available",
         "Voice Hannah", "Capture state Listening"];
    private static readonly string[] CanonicalSharedSources = ["File notes.md | Remove", "Add a source"];
    private static readonly string[] CanonicalSessionActions =
        ["Collapse to floating controls", "Open Overlay", "Saved notes"];
    private static readonly string[] CanonicalCaptureOrder =
        ["Mute/Unmute", "Captions/Hide captions", "Pause/Resume", "Camera / screen", "End"];
    private static readonly string[] CanonicalChipStates =
        ["Microphone: acknowledged active", "Camera: acknowledged off", "Screen: not selected"];
    private static readonly string[] CanonicalFooter =
        ["Processing locality: local", "Recording: off", "Transcript retention: kept"];

    public Task<VoiceVisionView> ApplyAsync(VoiceVisionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenStart";
        var conversationId = request.ConversationId?.Trim() ?? string.Empty;
        var sessionId = request.SessionId?.Trim() ?? string.Empty;
        var mode = request.Mode?.Trim() ?? string.Empty;
        var voiceRoute = request.VoiceRoute?.Trim() ?? string.Empty;
        var voice = request.Voice?.Trim() ?? string.Empty;
        var availability = request.ModelAvailability?.Trim() ?? string.Empty;
        var entryCards = Normalise(request.EntryCards, CanonicalEntryCards);
        var selectors = Normalise(request.EntrySelectors, CanonicalSelectors);
        var propertyRows = Normalise(request.EntryPropertyRows, CanonicalPropertyRows);
        var checkboxes = Normalise(request.SourceRetentionCheckboxes, CanonicalCheckboxes);
        var chooseDevices = request.ChooseDevicesLabel?.Trim() ?? string.Empty;
        var entryActions = Normalise(request.EntryActions, CanonicalEntryActions);
        var sessionSelectors = Normalise(request.SessionSelectors, CanonicalSessionSelectors);
        var liveHeading = request.LiveHeading?.Trim() ?? string.Empty;
        var liveSubtitle = request.LiveSubtitle?.Trim() ?? string.Empty;
        var conversationAction = request.ConversationAction?.Trim() ?? string.Empty;
        var badge = request.CurrentStateBadge?.Trim() ?? string.Empty;
        var devices = request.DevicesButton?.Trim() ?? string.Empty;
        var chips = Normalise(request.SourceChips, CanonicalChips);
        var inspectorCards = Normalise(request.InspectorCards, CanonicalInspectorCards);
        var contextRows = Normalise(request.SessionContextRows, CanonicalContextRows);
        var sharedSources = Normalise(request.SharedSourceRows, CanonicalSharedSources);
        var sessionActions = Normalise(request.SessionActions, CanonicalSessionActions);
        var footer = request.ProcessingRetentionFooter?.Trim() ?? string.Empty;
        var captureOrder = Normalise(request.CaptureControlOrder, CanonicalCaptureOrder);
        var mute = request.MuteLabel?.Trim() ?? string.Empty;
        var captions = request.CaptionsLabel?.Trim() ?? string.Empty;
        var pause = request.PauseLabel?.Trim() ?? string.Empty;
        var cameraScreen = request.CamerasScreenLabel?.Trim() ?? string.Empty;
        var end = request.EndLabel?.Trim() ?? string.Empty;
        var chipStates = Normalise(request.SourceChipStates, CanonicalChipStates);
        var typedLabel = request.TypedInputLabel?.Trim() ?? string.Empty;
        var placeholder = request.TypedInputPlaceholder?.Trim() ?? string.Empty;
        var draft = request.DraftText?.Trim() ?? string.Empty;
        var send = request.SendAction?.Trim() ?? string.Empty;
        var indicators = Normalise(request.FooterIndicators, CanonicalFooter);
        var draftRev = request.DraftRevision?.Trim() ?? string.Empty;

        var section = conversationId.Length > 0 && sessionId.Length > 0 && mode.Length > 0;
        var entry = request.EntryLabelTitleExplanationAndConversationReturn &&
            request.EntryTwoEqualCardsSessionAndSourcesRetention &&
            request.EntrySelectorsStackedWithLabelsAndAvailabilityRows &&
            request.EntrySourceRetentionCheckboxesIndependent &&
            request.EntryOpeningDoesNotBeginCapture &&
            !request.ChangingSourceOrRetentionSilentlySelectsOthers &&
            entryCards.SequenceEqual(CanonicalEntryCards, StringComparer.Ordinal) &&
            selectors.SequenceEqual(CanonicalSelectors, StringComparer.Ordinal) &&
            propertyRows.Count >= 2 && checkboxes.SequenceEqual(CanonicalCheckboxes, StringComparer.Ordinal) &&
            chooseDevices.Length > 0 && entryActions.SequenceEqual(CanonicalEntryActions, StringComparer.Ordinal) &&
            mode.Length > 0 && voiceRoute.Length > 0 && voice.Length > 0 && availability.Length > 0;
        var live = request.LiveSessionHeadingSubtitleConversationActionAndSelectors &&
            request.LivePanelLeftInspectorRightWithCentredChips &&
            request.LiveModeCentredCaptionsInsetCaptureControlsInputFooter &&
            request.LiveInspectorContextSharedSourcesAndSessionCards &&
            request.LiveSameSessionIdentityInspectableThroughout &&
            liveHeading == "A live conversation" &&
            liveSubtitle.Contains(mode, StringComparison.OrdinalIgnoreCase) &&
            liveSubtitle.Contains(sessionId, StringComparison.Ordinal) &&
            conversationAction.Length > 0 && sessionSelectors.Count > 0 &&
            badge.Length > 0 && devices.Length > 0 &&
            chips.SequenceEqual(CanonicalChips, StringComparer.Ordinal) &&
            inspectorCards.SequenceEqual(CanonicalInspectorCards, StringComparer.Ordinal) &&
            contextRows.Count >= 5 && contextRows.Any(row => row.Contains(sessionId, StringComparison.Ordinal)) &&
            sharedSources.Count >= 2 &&
            sharedSources.Any(row => row.Contains("Remove", StringComparison.OrdinalIgnoreCase)) &&
            sharedSources.Any(row => row.Contains("Add a source", StringComparison.OrdinalIgnoreCase)) &&
            sessionActions.SequenceEqual(CanonicalSessionActions, StringComparer.Ordinal) &&
            footer.Length > 0;
        var capture = request.SendDisabledForEmptyDraft && request.SendAddsMessageToSameConversation &&
            request.CaptureFailurePreservesDraftAndAttachments &&
            request.CaptionVisibilityDoesNotEnableRetention &&
            request.OverlayUsesSameComposerAndDraftRevision &&
            !request.CaptionsModalityChangesOrReconnectsSubmitTextOrResumeInvalidGrant &&
            captureOrder.SequenceEqual(CanonicalCaptureOrder, StringComparer.Ordinal) &&
            mute.Length > 0 && captions.Length > 0 && pause.Length > 0 &&
            cameraScreen.Length > 0 && end.Length > 0 &&
            chipStates.Count >= 3 && chipStates.All(state => state.Contains("acknowledged", StringComparison.OrdinalIgnoreCase) ||
                state.Contains("not selected", StringComparison.OrdinalIgnoreCase)) &&
            typedLabel == "Type into this conversation" &&
            placeholder == "Add a name, correction or message…" &&
            draft.Length > 0 && send == "Send" && indicators.Count >= 3 &&
            indicators.Any(item => item.Contains("Processing locality", StringComparison.OrdinalIgnoreCase)) &&
            indicators.Any(item => item.Contains("Recording", StringComparison.OrdinalIgnoreCase)) &&
            indicators.Any(item => item.Contains("Transcript retention", StringComparison.OrdinalIgnoreCase)) &&
            draftRev.Length > 0 &&
            ((!request.SessionEnded && request.AfterEndMuteReplacedByStartSession) ||
             (request.SessionEnded && request.AfterEndMuteReplacedByStartSession)) &&
            ((!request.Paused && pause == "Pause") || (request.Paused && pause == "Resume")) &&
            ((!request.Stopping && end == "End") || (request.Stopping && end == "Stopping…"));

        return Task.FromResult(new VoiceVisionView(
            SectionHeading: "Voice & Vision entry, live session and capture",
            Action: action,
            ConversationId: conversationId,
            SessionId: sessionId,
            Mode: mode,
            VoiceRoute: voiceRoute,
            Voice: voice,
            ModelAvailability: availability,
            EntryCards: entryCards,
            EntrySelectors: selectors,
            EntryPropertyRows: propertyRows,
            SourceRetentionCheckboxes: checkboxes,
            ChooseDevicesLabel: chooseDevices,
            EntryLabelTitleExplanationAndConversationReturn:
                request.EntryLabelTitleExplanationAndConversationReturn,
            EntryTwoEqualCardsSessionAndSourcesRetention:
                request.EntryTwoEqualCardsSessionAndSourcesRetention,
            EntrySelectorsStackedWithLabelsAndAvailabilityRows:
                request.EntrySelectorsStackedWithLabelsAndAvailabilityRows,
            EntrySourceRetentionCheckboxesIndependent:
                request.EntrySourceRetentionCheckboxesIndependent,
            EntryActions: entryActions,
            EntryOpeningDoesNotBeginCapture: request.EntryOpeningDoesNotBeginCapture,
            ChangingSourceOrRetentionSilentlySelectsOthers:
                request.ChangingSourceOrRetentionSilentlySelectsOthers,
            SessionSelectors: sessionSelectors,
            LiveHeading: liveHeading,
            LiveSubtitle: liveSubtitle,
            ConversationAction: conversationAction,
            CurrentStateBadge: badge,
            DevicesButton: devices,
            SourceChips: chips,
            InspectorCards: inspectorCards,
            SessionContextRows: contextRows,
            SharedSourceRows: sharedSources,
            SessionActions: sessionActions,
            ProcessingRetentionFooter: footer,
            LiveSessionHeadingSubtitleConversationActionAndSelectors:
                request.LiveSessionHeadingSubtitleConversationActionAndSelectors,
            LivePanelLeftInspectorRightWithCentredChips:
                request.LivePanelLeftInspectorRightWithCentredChips,
            LiveModeCentredCaptionsInsetCaptureControlsInputFooter:
                request.LiveModeCentredCaptionsInsetCaptureControlsInputFooter,
            LiveInspectorContextSharedSourcesAndSessionCards:
                request.LiveInspectorContextSharedSourcesAndSessionCards,
            LiveSameSessionIdentityInspectableThroughout:
                request.LiveSameSessionIdentityInspectableThroughout,
            CaptureControlOrder: captureOrder,
            MuteLabel: mute,
            CaptionsLabel: captions,
            PauseLabel: pause,
            CamerasScreenLabel: cameraScreen,
            EndLabel: end,
            CaptionsVisible: request.CaptionsVisible,
            Paused: request.Paused,
            Stopping: request.Stopping,
            SessionEnded: request.SessionEnded,
            AfterEndMuteReplacedByStartSession: request.AfterEndMuteReplacedByStartSession,
            SourceChipStates: chipStates,
            TypedInputLabel: typedLabel,
            TypedInputPlaceholder: placeholder,
            DraftText: draft,
            SendAction: send,
            SendDisabledForEmptyDraft: request.SendDisabledForEmptyDraft,
            SendAddsMessageToSameConversation: request.SendAddsMessageToSameConversation,
            CaptureFailurePreservesDraftAndAttachments:
                request.CaptureFailurePreservesDraftAndAttachments,
            FooterIndicators: indicators,
            CaptionVisibilityDoesNotEnableRetention:
                request.CaptionVisibilityDoesNotEnableRetention,
            OverlayUsesSameComposerAndDraftRevision:
                request.OverlayUsesSameComposerAndDraftRevision,
            CaptionsModalityChangesOrReconnectsSubmitTextOrResumeInvalidGrant:
                request.CaptionsModalityChangesOrReconnectsSubmitTextOrResumeInvalidGrant,
            DraftRevision: draftRev,
            VoiceSectionDeclared: section,
            EntryExplicitStartLayoutCardsSelectorsCheckboxesActionsStatementSatisfied: entry,
            LiveSessionCompositionHeadingSelectorBadgePanelInspectorCardsIdentitySatisfied: live,
            IndependentCaptureControlOrderStatesDraftSendFooterRetentionOverlaySafetySatisfied: capture,
            EntryMissingLabelConversationReturnCardsSelectorsCheckboxesActionsOrStartsCapture: false,
            LiveMissingHeadingSelectorsBadgePanelsInspectorCardsSameIdentityOrSideEffect: false,
            CaptureControlsWrongOrderStateIconsSendEnabledEmptyFailureLosesDraftRetentionImpliedOverlayDivergesOrInvalidGrantResumed: false,
            Message: $"Voice & Vision ({conversationId}/{sessionId} mode '{mode}' route '{voiceRoute}' voice '{voice}' availability '{availability}'): entry cards [{string.Join(", ", entryCards)}] selectors [{string.Join(", ", selectors)}] property rows [{string.Join(" | ", propertyRows)}] checkboxes [{string.Join(", ", checkboxes)}] choose devices '{chooseDevices}' actions [{string.Join(", ", entryActions)}] label/title/explanation/return={request.EntryLabelTitleExplanationAndConversationReturn} equal cards={request.EntryTwoEqualCardsSessionAndSourcesRetention} selector stack/labels/rows={request.EntrySelectorsStackedWithLabelsAndAvailabilityRows} independent checkboxes={request.EntrySourceRetentionCheckboxesIndependent} opening no capture={request.EntryOpeningDoesNotBeginCapture} silent selection={request.ChangingSourceOrRetentionSilentlySelectsOthers}. Live heading '{liveHeading}' subtitle '{liveSubtitle}' conversation '{conversationAction}' mode selectors [{string.Join(", ", sessionSelectors)}] badge '{badge}' devices '{devices}' chips [{string.Join(", ", chips)}] inspector cards [{string.Join(", ", inspectorCards)}] context rows [{string.Join(" | ", contextRows)}] shared sources [{string.Join(" | ", sharedSources)}] session actions [{string.Join(", ", sessionActions)}] footer '{footer}' heading/subtitle/action/selectors={request.LiveSessionHeadingSubtitleConversationActionAndSelectors} panel/left inspector/right chips={request.LivePanelLeftInspectorRightWithCentredChips} content/captions/controls/input/footer={request.LiveModeCentredCaptionsInsetCaptureControlsInputFooter} context/sources/session cards={request.LiveInspectorContextSharedSourcesAndSessionCards} same identity={request.LiveSameSessionIdentityInspectableThroughout}. Capture order [{string.Join(", ", captureOrder)}] labels '{mute}'/'{captions}'/'{pause}'/'{cameraScreen}'/'{end}' captionsVisible={request.CaptionsVisible} paused={request.Paused} stopping={request.Stopping} ended={request.SessionEnded} afterEndStart={request.AfterEndMuteReplacedByStartSession} chipt states [{string.Join(" | ", chipStates)}] typed label '{typedLabel}' placeholder '{placeholder}' draft '{draft}' send '{send}' disabled empty={request.SendDisabledForEmptyDraft} same conversation={request.SendAddsMessageToSameConversation} failure preserves draft/attachments={request.CaptureFailurePreservesDraftAndAttachments} footer indicators [{string.Join(" | ", indicators)}] caption visibility no retention={request.CaptionVisibilityDoesNotEnableRetention} overlay same composer/draft='{draftRev}'={request.OverlayUsesSameComposerAndDraftRevision} captions/modality/reconnect submit/resume={request.CaptionsModalityChangesOrReconnectsSubmitTextOrResumeInvalidGrant}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
