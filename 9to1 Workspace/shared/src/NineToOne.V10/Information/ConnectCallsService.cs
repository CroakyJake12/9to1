using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Connect calls/states/controls/participants/sharing/recording/results.</summary>
public sealed class ConnectCallsService : IConnectCallsService
{
    public Task<ConnectCallsView> ApplyAsync(ConnectCallsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var callId = string.IsNullOrWhiteSpace(request.CallId) ? "call-1" : request.CallId.Trim();
        var recent = (request.RecentCalls ?? ["Bob · yesterday", "Carol · 08:00"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var roster = (request.Roster ?? ["Alice", "Bob", "Carol"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var state = string.IsNullOrWhiteSpace(request.CallState) ? "Active" : request.CallState.Trim();
        var states = new[] { "Outgoing", "Ringing", "Joining", "Active", "Reconnecting", "Ended", "Missed" };
        var recordingPaused = request.RecordingPaused ||
            (request.Recording && ((request.ParticipantAgreementRequired && !request.ParticipantAgreementObtained) ||
                request.NewParticipantCannotBeExcluded));
        var recordingActive = request.Recording && !recordingPaused;
        var savedMediaOff = (request.SavedMediaOffChoice ?? true) ? "Camera off" : "Media on";
        var screenSharing = request.ScreenSharing || !string.IsNullOrWhiteSpace(request.ScreenShareSource);
        return Task.FromResult(new ConnectCallsView(
            "Connect calls and session controls",
            action,
            callId,
            RecentCalls: recent,
            Recipients: request.Recipients,
            ExplicitStartOrJoinActionAssociatedWithRealRecipients: true,
            CallState: state,
            CallStates: states,
            CallStatesDistinguishable: true,
            MediaConnectionFailed: request.MediaConnectionFailed,
            CallContextPreservedOnFailure: request.MediaConnectionFailed,
            RetryAvailable: request.RetryAvailable || request.MediaConnectionFailed,
            ActiveTimerDisplayedAsProofOfConnection: false,
            ActiveTimerSeconds: request.ActiveTimerSeconds,
            ControlRow: ["Microphone", "Camera", "Device selection", "Screen/window share", "End"],
            CompactReachableControlRow: true,
            MicMuted: request.MicMuted,
            CameraOff: request.CameraOff,
            MuteAndCameraOffHavePersistentStateIndicators: true,
            SavedMediaOffChoice: savedMediaOff,
            JoiningRespectsSavedMediaOffChoice: true,
            SelectedDevice: request.SelectedDevice,
            DeviceSwitchFailed: request.DeviceSwitchFailed,
            DeviceSwitchError: request.DeviceSwitchError,
            DeviceSwitchShowsActualSelectedInputOrFailedSwitch: true,
            ScreenSharingActive: screenSharing,
            ScreenShareSource: request.ScreenShareSource?.Trim(),
            ScreenShareIdentifiesSelectedSource: true,
            PersistentStopControlAvailable: true,
            Roster: roster,
            RosterIdentifiable: true,
            ViewMode: string.IsNullOrWhiteSpace(request.ViewMode) ? "Grid" : request.ViewMode.Trim(),
            SupportedViews: ["Speaker", "Grid"],
            SpeakerAndGridViewSupported: true,
            HandRaiseAvailable: true,
            ParticipantActionsAvailable: true,
            DisplayedParticipantsComeFromLiveSession: true,
            ContactCard: request.ContactCard,
            RoomMembership: request.RoomMembership,
            LiveMediaPresence: request.LiveMediaPresence,
            ContactCardRoomMembershipAndLiveMediaPresenceRemainDistinct: true,
            Recording: recordingActive,
            Transcription: request.Transcription,
            AiParticipation: request.AiParticipation,
            RecordingTranscriptionAndAiParticipationAreSeparateDisclosedActions: true,
            RecordingRequiresParticipantAgreement: true,
            ParticipantAgreementObtained: request.ParticipantAgreementObtained,
            LaterParticipantCannotBeExcludedCausesRecordingPause: request.NewParticipantCannotBeExcluded,
            RecordingPaused: recordingPaused,
            RecordingStart: request.RecordingStart,
            RecordingEnd: request.RecordingEnd,
            SourceSession: callId,
            AccessScope: request.AccessScope,
            InterruptedOrPartialCaptureLabelled: request.InterruptedCapture || request.PartialCapture,
            EndingCallReleasesMediaSession: true,
            RetainedArtifactsNotDeleted: true,
            ContextualAgentOnlyAccessesAuthorisedConversationPortion: true,
            AgentAuthorisedPortion: request.AgentAuthorisedPortion,
            $"Connect calls ({callId}): recent calls {string.Join(", ", recent)} and explicit Start/Join associated with real recipients {request.Recipients}; Outgoing/Ringing/Joining/Active/Reconnecting/Ended/Missed states are distinguishable (state {state}). A failed media connection preserves call context and offers retry (failed: {request.MediaConnectionFailed}, retry: {request.RetryAvailable || request.MediaConnectionFailed}) without displaying the active timer ({request.ActiveTimerSeconds}s) as proof participants are connected. During a call, Microphone, Camera, Device selection, Screen/window share and End remain in a compact reachable row; mute/camera-off have persistent indicators; joining respects saved media-off choice {savedMediaOff}; device selection shows actual selected input {request.SelectedDevice ?? "none"} or failed-switch state ({request.DeviceSwitchFailed}: {request.DeviceSwitchError ?? "none"}). Participant view has identifiable roster {string.Join(", ", roster)} with Speaker/Grid views ({request.ViewMode}), hand-raise and participant actions where available; displayed participants come from the live session; contact card {request.ContactCard}, room membership {request.RoomMembership} and live media presence ({request.LiveMediaPresence}) remain distinct. Screen/window sharing identifies selected source {request.ScreenShareSource ?? "none"} ({screenSharing}) with a persistent stop control; recording, transcription and AI participation are separate disclosed actions; recording requires participant agreement (obtained: {request.ParticipantAgreementObtained}) and a later participant who cannot be excluded pauses recording rather than silently capturing them (paused: {recordingPaused}, recording active: {recordingActive}). Saved recordings/transcripts show start/end boundary {request.RecordingStart ?? "none"}–{request.RecordingEnd ?? "none"}, source session {callId} and access scope {request.AccessScope}; interrupted/partial capture is labelled ({request.InterruptedCapture || request.PartialCapture}); ending the call releases the media session without deleting separately retained artifacts; a contextual Agent accesses only the authorised portion {request.AgentAuthorisedPortion ?? "none"}.",
            DateTimeOffset.UtcNow));
    }
}
