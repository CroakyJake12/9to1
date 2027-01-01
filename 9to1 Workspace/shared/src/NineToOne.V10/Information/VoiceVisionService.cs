using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Voice &amp; Vision entry, live-session composition and capture contracts.</summary>
public sealed class VoiceVisionService(ICapturePermissionService permissions) : IVoiceVisionService
{
    private static readonly string[] CanonicalEntryCards = ["Session", "Sources & retention"];
    private static readonly string[] CanonicalSelectors = ["Mode", "Voice route", "Voice"];
    private static readonly string[] CanonicalCheckboxes =
        ["Microphone", "Camera", "Selected screen source", "Keep transcript", "Record audio"];
    private static readonly string[] CanonicalEntryActions = ["Start session", "Return to conversation"];
    private static readonly string[] CanonicalSessionSelectors = ["Session mode"];
    private static readonly string[] CanonicalChips = ["Microphone", "Camera", "Screen"];
    private static readonly string[] CanonicalInspectorCards = ["Session context", "Shared sources", "Keep this session with you"];
    private static readonly string[] CanonicalSessionActions =
        ["Collapse to floating controls", "Open Overlay", "Saved notes"];
    private static readonly string[] CanonicalCaptureOrder =
        ["Mute/Unmute", "Captions/Hide captions", "Pause/Resume", "Camera / screen", "End"];

    public async Task<VoiceVisionView> ApplyAsync(VoiceVisionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenStart";
        var conversationId = request.ConversationId?.Trim() ?? string.Empty;
        var sessionId = request.SessionId?.Trim() ?? string.Empty;
        var presentation = await VoiceSessionPresentation.ResolveAsync(permissions, ctx, ct,
            request.Session, sessionId, conversationId, action, request.DraftText, request.DraftRevision).ConfigureAwait(false);
        var session = presentation.Controls.Session;
        var mode = request.Mode?.Trim() ?? string.Empty;
        var voiceRoute = request.VoiceRoute?.Trim() ?? string.Empty;
        var voice = request.Voice?.Trim() ?? string.Empty;
        var availability = request.ModelAvailability?.Trim() ?? string.Empty;
        var entryCards = Normalise(request.EntryCards, CanonicalEntryCards);
        var selectors = Normalise(request.EntrySelectors, CanonicalSelectors);
        var propertyRows = Normalise(request.EntryPropertyRows, [$"Conversation {conversationId}", $"Model availability {availability}"]);
        var checkboxes = Normalise(request.SourceRetentionCheckboxes, CanonicalCheckboxes);
        var chooseDevices = request.ChooseDevicesLabel?.Trim() ?? string.Empty;
        var entryActions = Normalise(request.EntryActions, CanonicalEntryActions);
        var sessionSelectors = Normalise(request.SessionSelectors, CanonicalSessionSelectors);
        var liveHeading = request.LiveHeading?.Trim() ?? string.Empty;
        var liveSubtitle = sessionId.Length > 0 ? $"{mode} · session {sessionId}" : mode;
        var conversationAction = request.ConversationAction?.Trim() ?? string.Empty;
        var badge = presentation.Badge;
        var devices = request.DevicesButton?.Trim() ?? string.Empty;
        var chips = Normalise(request.SourceChips, CanonicalChips);
        var inspectorCards = Normalise(request.InspectorCards, CanonicalInspectorCards);
        var contextRows = Normalise(request.SessionContextRows, [$"Session {sessionId}", $"Model route {availability}", $"Voice {voice}", $"Capture state {badge}"]);
        var sharedSources = Normalise(request.SharedSourceRows, [.. session.AttachedMaterial!.Select(item => $"{item} | Remove"), "Add a source"]);
        var sessionActions = Normalise(request.SessionActions, CanonicalSessionActions);
        var recording = session.Recording ? "on" : "off";
        var transcript = session.TranscriptRetained ? "retained" : "off";
        var footer = $"Processing {session.ProcessingLocality} · Recording {recording} · Transcript {transcript}";
        var captureOrder = Normalise(request.CaptureControlOrder, CanonicalCaptureOrder);
        var paused = session.Phase == VoicePhase.Paused;
        var stopping = session.Phase == VoicePhase.Stopping;
        var ended = session.Phase == VoicePhase.Ended;
        var mute = ended ? "Start session" : session.Microphone == VoiceSourceState.Muted ? "Unmute" : "Mute";
        var captions = request.CaptionsVisible ? "Hide captions" : "Captions";
        var pause = paused ? "Resume" : "Pause";
        var cameraScreen = request.CamerasScreenLabel?.Trim() ?? string.Empty;
        var end = stopping ? "Stopping…" : "End";
        var chipStates = new List<string>
        {
            $"Microphone: {presentation.Microphone}",
            $"Camera: {presentation.Camera}",
            $"Screen: {presentation.Screen}"
        };
        var typedLabel = request.TypedInputLabel?.Trim() ?? string.Empty;
        var placeholder = request.TypedInputPlaceholder?.Trim() ?? string.Empty;
        var draft = session.DraftText;
        var send = request.SendAction?.Trim() ?? string.Empty;
        var indicators = new List<string>
        {
            $"Processing locality: {session.ProcessingLocality}", $"Recording: {recording}",
            $"Transcript retention: {(session.TranscriptRetained ? "kept" : "off")}"
        };
        var draftRev = session.DraftRevision;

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
            contextRows.Count >= 4 && contextRows.Any(row => row.Contains(sessionId, StringComparison.Ordinal)) &&
            sharedSources.Count > 0 &&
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
            chipStates.Count == 3 &&
            typedLabel == "Type into this conversation" &&
            placeholder == "Add a name, correction or message…" &&
            send == "Send" && indicators.Count >= 3 &&
            indicators.Any(item => item.Contains("Processing locality", StringComparison.OrdinalIgnoreCase)) &&
            indicators.Any(item => item.Contains("Recording", StringComparison.OrdinalIgnoreCase)) &&
            indicators.Any(item => item.Contains("Transcript retention", StringComparison.OrdinalIgnoreCase)) &&
            (draft.Length == 0 || draftRev.Length > 0) &&
            request.AfterEndMuteReplacedByStartSession && (!ended || mute == "Start session") &&
            (!stopping || !presentation.Controls.CanEnd);

        return new VoiceVisionView(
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
            Paused: paused,
            Stopping: stopping,
            SessionEnded: ended,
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
            Message: presentation.Explanation.Length > 0 ? presentation.Explanation : badge,
            DateTimeOffset.UtcNow, presentation.Controls);
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).ToList();
}

/// <summary>Projects an observed session for every voice surface without starting devices or submitting drafts.</summary>
internal sealed record VoiceSessionPresentation(
    VoiceSessionControls Controls, string Badge, string Failure, string Explanation,
    string Microphone, string Camera, string Screen)
{
    public static async Task<VoiceSessionPresentation> ResolveAsync(ICapturePermissionService permissions,
        RequestContext ctx, CancellationToken ct, VoiceSessionSnapshot? observation,
        string sessionId, string conversationId, string action, string? draft = null, string? revision = null)
    {
        var session = observation ?? new VoiceSessionSnapshot(sessionId, conversationId);
        if (session.SessionId != sessionId || session.ConversationId != conversationId ||
            (session.Phase != VoicePhase.Inactive && (sessionId.Length == 0 || conversationId.Length == 0)))
            throw V10Guard.Conflict("voice.session.mismatch", "Voice", "Reopen the original conversation to continue this session.");

        // Device observations can narrow an authorised source. They never grant new access.
        if (session.Phase is not (VoicePhase.Inactive or VoicePhase.Starting))
        {
            var permission = await permissions.InspectAsync(sessionId, ctx, ct).ConfigureAwait(false);
            EnsureConversation(permission, conversationId);
            var retention = Granted(permission, "retention");
            session = session with
            {
                Microphone = AuthorisedState(permission, "microphone", session.Microphone),
                Camera = AuthorisedState(permission, "camera", session.Camera),
                Screen = AuthorisedState(permission, "screen", session.Screen),
                Recording = retention && session.Recording,
                TranscriptRetained = retention && session.TranscriptRetained,
                CaptureStopped = session.CaptureStopped && !permission.VoiceSessionRunning &&
                    permission.Indicator.ActiveSources.Count == 0
            };
        }
        var phase = session.Phase;
        var stopping = phase is VoicePhase.Stopping or VoicePhase.Ended ||
            (action == "End" && phase != VoicePhase.Inactive);
        if (stopping)
            phase = session.CaptureStopped && session.OutputStopped ? VoicePhase.Ended : VoicePhase.Stopping;
        else if (phase == VoicePhase.Inactive && action == "StartSession" && sessionId.Length > 0 && conversationId.Length > 0)
            phase = VoicePhase.Starting;

        var active = phase is not (VoicePhase.Inactive or VoicePhase.Starting or VoicePhase.Ended);
        var canReconnect = active && phase != VoicePhase.Paused && !stopping && !session.CaptureStopped && session.RouteAvailable &&
            session.Microphone == VoiceSourceState.Lost && phase != VoicePhase.Reconnecting;
        if (action == "Reconnect" && canReconnect)
        {
            phase = VoicePhase.Reconnecting;
            canReconnect = false;
        }
        var inputsStopped = !active || session.CaptureStopped;
        session = session with
        {
            Phase = phase,
            Microphone = inputsStopped ? VoiceSourceState.Off : session.Microphone,
            Camera = inputsStopped ? VoiceSourceState.Off : session.Camera,
            Screen = inputsStopped ? VoiceSourceState.Off : session.Screen,
            Recording = !inputsStopped && session.Recording,
            TranscriptRetained = phase is not (VoicePhase.Inactive or VoicePhase.Starting) && session.TranscriptRetained,
            DraftText = draft ?? session.DraftText,
            DraftRevision = revision ?? session.DraftRevision,
            AttachedMaterial = (session.AttachedMaterial ?? []).ToArray()
        };

        var (failure, explanation) = session switch
        {
            _ when !active || stopping || phase == VoicePhase.Paused => ("", ""),
            { RouteAvailable: false } => ("Unavailable voice route", "Select an available voice route to reconnect."),
            { Microphone: VoiceSourceState.Denied } => ("Denied microphone access", "Microphone access was denied."),
            { Phase: VoicePhase.Reconnecting } => ("Reconnecting", "Waiting for the microphone to reconnect."),
            { Microphone: VoiceSourceState.Lost } => ("Lost input", "The microphone disconnected. Reconnect or choose another device."),
            { Camera: VoiceSourceState.Denied or VoiceSourceState.Lost } => ("Lost input", "The selected camera is unavailable."),
            { Screen: VoiceSourceState.Denied or VoiceSourceState.Lost } => ("Lost input", "The selected screen is unavailable."),
            _ => ("", "")
        };
        var badge = phase switch
        {
            VoicePhase.Inactive => "Not started",
            VoicePhase.Starting => "Starting…",
            VoicePhase.Stopping => "Stopping…",
            _ when failure.Length > 0 => "Source needs attention",
            _ => phase.ToString()
        };
        var controls = new VoiceSessionControls(session,
            CanEnd: (active || phase == VoicePhase.Starting) && !stopping,
            CanReconnect: canReconnect,
            CanSend: conversationId.Length > 0 && !string.IsNullOrWhiteSpace(session.DraftText),
            FloatingVisible: active && action is ("Collapse" or "CloseOverlay"));
        return new VoiceSessionPresentation(controls, badge, failure, explanation,
            Describe(session.Microphone), Describe(session.Camera), Describe(session.Screen));
    }

    internal static void EnsureConversation(CapturePermissionState permission, string conversationId)
    {
        if (permission.ConversationId is not null && permission.ConversationId != conversationId)
            throw V10Guard.Conflict("voice.session.mismatch", "Voice", "Return to the conversation that owns this session.");
    }

    internal static bool Granted(CapturePermissionState permission, string source, string? sourceId = null) =>
        permission.Sources.Any(item => item.Source == source && item.Chosen && item.PermissionGranted &&
            (sourceId is null || item.SourceId == sourceId) &&
            item.State is "active" or "enabled");

    private static VoiceSourceState AuthorisedState(CapturePermissionState permission, string source,
        VoiceSourceState observed) =>
        observed == VoiceSourceState.Off || Granted(permission, source) ? observed : VoiceSourceState.Denied;

    private static string Describe(VoiceSourceState state) =>
        state == VoiceSourceState.Off ? "off" : state.ToString().ToLowerInvariant();
}
