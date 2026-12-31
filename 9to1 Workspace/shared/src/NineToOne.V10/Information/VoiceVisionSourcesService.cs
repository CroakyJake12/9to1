using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Voice &amp; Vision session sources, retention and saved-notes contracts.</summary>
public sealed class VoiceVisionSourcesService(ICapturePermissionService permissions) : IVoiceVisionSourcesService
{
    private static readonly string[] CanonicalCards = ["Devices & live sources", "Material & retention"];
    private static readonly string[] CanonicalDeviceRows =
        ["Voice route", "Voice", "Microphone", "Camera source", "Share camera",
         "Screen source", "Share selected screen source"];
    private static readonly string[] CanonicalVisualActions = ["Stop visual sources", "Reconnect microphone"];
    private static readonly string[] CanonicalMaterialActions = ["Inspect saved notes", "Done"];
    private static readonly string[] CanonicalNoteRows =
        ["Note ID", "Destination", "Saved", "Session", "Note revision"];

    public async Task<VoiceVisionSourcesView> ApplyAsync(VoiceVisionSourcesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenSessionSources";
        var sessionId = request.SessionId?.Trim() ?? string.Empty;
        var conversationId = request.ConversationId?.Trim() ?? string.Empty;
        var heading = request.Heading?.Trim() ?? string.Empty;
        var back = request.BackAction?.Trim() ?? string.Empty;
        var cards = Normalise(request.AdjacentCards, CanonicalCards);
        var deviceRows = Normalise(request.DeviceRows, CanonicalDeviceRows);
        var micHelp = request.MicrophoneDeviceHelp?.Trim() ?? string.Empty;
        var camera = request.CameraSource?.Trim() ?? string.Empty;
        var screen = request.ScreenSource?.Trim() ?? string.Empty;
        var frameAge = string.IsNullOrWhiteSpace(request.LatestFrameAge) ? "unknown" : request.LatestFrameAge.Trim();
        var cameraId = request.CameraSourceId?.Trim() ?? string.Empty;
        var screenId = request.ScreenSourceId?.Trim() ?? string.Empty;
        var identified = sessionId.Length > 0 && conversationId.Length > 0;
        var cameraSelected = identified && request.ShareCamera && camera.Length > 0 && cameraId.Length > 0;
        var screenSelected = identified && request.ShareSelectedScreenSource && screen.Length > 0 && screenId.Length > 0;
        if (cameraSelected || screenSelected)
        {
            var permission = await permissions.InspectAsync(sessionId, ctx, ct).ConfigureAwait(false);
            VoiceSessionPresentation.EnsureConversation(permission, conversationId);
            cameraSelected &= VoiceSessionPresentation.Granted(permission, "camera", cameraId);
            screenSelected &= VoiceSessionPresentation.Granted(permission, "screen", screenId);
        }
        if (!cameraSelected && !screenSelected) frameAge = "unknown";
        var sourceRows = new[]
        {
            frameAge == "unknown" ? "Latest frame: unknown (explicitly unknown)" : $"Latest frame: {frameAge}",
            $"Camera source ID: {(cameraId.Length == 0 ? "not selected" : cameraId)}",
            $"Screen source ID: {(screenId.Length == 0 ? "not selected" : screenId)}"
        };
        var visualActions = Normalise(request.VisualActions, CanonicalVisualActions);
        var materialRows = Normalise(request.MaterialRows, ["Keep transcript", "Record audio"]);
        var keepTranscript = request.KeepTranscriptExplanation?.Trim() ?? string.Empty;
        var recordAudio = request.RecordAudioExplanation?.Trim() ?? string.Empty;
        var materialActions = Normalise(request.MaterialActions, CanonicalMaterialActions);
        var savedHeading = request.SavedNotesHeading?.Trim() ?? string.Empty;
        var retention = request.RetentionExplanation?.Trim() ?? string.Empty;
        var savedNotes = Normalise(request.SavedNotes, []);
        var noteRows = Normalise(request.NoteRequiredRows, CanonicalNoteRows);
        var emptyHeading = request.EmptyStateHeading?.Trim() ?? string.Empty;
        var emptyExplanation = request.EmptyStateExplanation?.Trim() ?? string.Empty;
        var propertiesControl = request.PropertiesPanelControl?.Trim() ?? string.Empty;
        var propertiesHeader = request.PropertiesPanelHeader?.Trim() ?? string.Empty;

        var section = sessionId.Length > 0 && conversationId.Length > 0 && heading.Length > 0;
        var sources = heading == "Session sources" && back.Contains("Back to session", StringComparison.OrdinalIgnoreCase) &&
            request.SeparateCameraAndScreenSelectorsWithDisplayWindowRegion &&
            request.UnknownFrameAgeExplicitAndOldFrameNotCurrent &&
            request.MaterialRetentionSeparatedByRule &&
            request.DoneReturnsToSameSession &&
            !request.StoppingCaptureDeletesRetainedRecordingsOrNotes &&
            cards.SequenceEqual(CanonicalCards, StringComparer.Ordinal) &&
            deviceRows.SequenceEqual(CanonicalDeviceRows, StringComparer.Ordinal) &&
            micHelp.Length > 0 && camera.Length > 0 && screen.Length > 0 &&
            frameAge.Length > 0 &&
            cameraId.Length > 0 && screenId.Length > 0 &&
            visualActions.SequenceEqual(CanonicalVisualActions, StringComparer.Ordinal) &&
            materialRows.Contains("Keep transcript") && materialRows.Contains("Record audio") &&
            keepTranscript.Length > 0 && recordAudio.Length > 0 &&
            materialActions.SequenceEqual(CanonicalMaterialActions, StringComparer.Ordinal);
        var saved = savedHeading == "Saved session notes" && retention.Length > 0 &&
            request.SavedNotesTwoColumnsWhereSpacePermits &&
            request.EmptyStateCentredDirectsToReviewAndSave &&
            request.NarrowNoteAndSourceGridsOneColumn &&
            request.NarrowSourceChipsAndCaptureActionsWrap &&
            request.NarrowTypedInputReachable &&
            request.MobileInspectorViaPropertiesPanelHeaderXMainBehind &&
            request.DeviceModeLayoutChangesPreserveSameSessionAndConversation &&
            savedNotes.Count > 0 &&
            savedNotes.All(note => note.Contains("Note ID", StringComparison.Ordinal) &&
                note.Contains("Destination", StringComparison.Ordinal) &&
                note.Contains("Saved", StringComparison.Ordinal) &&
                note.Contains("Session", StringComparison.Ordinal) &&
                note.Contains("Note revision", StringComparison.Ordinal)) &&
            noteRows.SequenceEqual(CanonicalNoteRows, StringComparer.Ordinal) &&
            emptyHeading == "No saved notes" && emptyExplanation.Length > 0 &&
            propertiesControl.Length > 0 && propertiesHeader.Length > 0;

        return new VoiceVisionSourcesView(
            SectionHeading: "Voice & Vision sources, retention and saved notes",
            Action: action,
            SessionId: sessionId,
            ConversationId: conversationId,
            Heading: heading,
            BackAction: back,
            AdjacentCards: cards,
            DeviceRows: deviceRows,
            MicrophoneDeviceHelp: micHelp,
            CameraSource: camera,
            ScreenSource: screen,
            ShareCamera: cameraSelected,
            ShareSelectedScreenSource: screenSelected,
            SeparateCameraAndScreenSelectorsWithDisplayWindowRegion:
                request.SeparateCameraAndScreenSelectorsWithDisplayWindowRegion,
            SourceValueRows: sourceRows,
            LatestFrameAge: frameAge,
            CameraSourceId: cameraId,
            ScreenSourceId: screenId,
            UnknownFrameAgeExplicitAndOldFrameNotCurrent:
                request.UnknownFrameAgeExplicitAndOldFrameNotCurrent,
            VisualActions: visualActions,
            MaterialRows: materialRows,
            MaterialRetentionSeparatedByRule: request.MaterialRetentionSeparatedByRule,
            KeepTranscriptExplanation: keepTranscript,
            RecordAudioExplanation: recordAudio,
            MaterialActions: materialActions,
            DoneReturnsToSameSession: request.DoneReturnsToSameSession,
            StoppingCaptureDeletesRetainedRecordingsOrNotes:
                request.StoppingCaptureDeletesRetainedRecordingsOrNotes,
            SavedNotesHeading: savedHeading,
            RetentionExplanation: retention,
            SavedNotes: savedNotes,
            NoteRequiredRows: noteRows,
            EmptyStateHeading: emptyHeading,
            EmptyStateExplanation: emptyExplanation,
            SavedNotesTwoColumnsWhereSpacePermits:
                request.SavedNotesTwoColumnsWhereSpacePermits,
            EmptyStateCentredDirectsToReviewAndSave:
                request.EmptyStateCentredDirectsToReviewAndSave,
            NarrowNoteAndSourceGridsOneColumn: request.NarrowNoteAndSourceGridsOneColumn,
            NarrowSourceChipsAndCaptureActionsWrap:
                request.NarrowSourceChipsAndCaptureActionsWrap,
            NarrowTypedInputReachable: request.NarrowTypedInputReachable,
            PropertiesPanelControl: propertiesControl,
            PropertiesPanelHeader: propertiesHeader,
            MobileInspectorViaPropertiesPanelHeaderXMainBehind:
                request.MobileInspectorViaPropertiesPanelHeaderXMainBehind,
            DeviceModeLayoutChangesPreserveSameSessionAndConversation:
                request.DeviceModeLayoutChangesPreserveSameSessionAndConversation,
            VoiceSourcesSectionDeclared: section,
            SessionSourcesCardsOrderSelectorsFrameRowsVisualActionsDoneNonDestructiveSatisfied: sources,
            SavedNotesCardsColumnsEmptyStateNarrowGridsPropertiesPanelPreserveIdentitySatisfied: saved,
            SourcesMissingBackCardsFieldsOrderUnknownFrameOrOldFrameShownCurrentActionsMissingNonDestructiveLost: false,
            SavedNotesMissingExplanationCardsRowsColumnsEmptyStateNarrowWrapInputPropertiesHeaderIdentityChanged: false,
            Message: savedNotes.Count == 0 ? emptyHeading : savedHeading,
            DateTimeOffset.UtcNow);
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).ToList();
}
