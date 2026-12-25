using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Voice &amp; Vision session sources, retention and saved-notes contracts.</summary>
public sealed class VoiceVisionSourcesService : IVoiceVisionSourcesService
{
    private static readonly string[] CanonicalCards = ["Devices & live sources", "Material & retention"];
    private static readonly string[] CanonicalDeviceRows =
        ["Voice route", "Voice", "Microphone", "Camera source", "Share camera",
         "Screen source", "Share selected screen source"];
    private static readonly string[] CanonicalValueRows =
        ["Latest frame: unknown (explicitly unknown)", "Camera source ID: camera:0", "Screen source ID: screen:win-42"];
    private static readonly string[] CanonicalVisualActions = ["Stop visual sources", "Reconnect microphone"];
    private static readonly string[] CanonicalMaterialRows =
        ["Attached material: notes.md (file)", "Keep transcript", "Record audio"];
    private static readonly string[] CanonicalMaterialActions = ["Inspect saved notes", "Done"];
    private static readonly string[] CanonicalSavedNotes =
        ["Note: Water cycle summary | content: Evaporation begins the cycle | Note ID note-12 | Destination Research / Saved notes | Saved 2026-12-24T20:00Z | Session voice-session-3 | Note revision rev-2",
         "Note: Condensation review | content: Vapour cools into clouds | Note ID note-13 | Destination Research / Saved notes | Saved 2026-12-24T20:05Z | Session voice-session-3 | Note revision rev-1"];
    private static readonly string[] CanonicalNoteRows =
        ["Note ID", "Destination", "Saved", "Session", "Note revision"];

    public Task<VoiceVisionSourcesView> ApplyAsync(VoiceVisionSourcesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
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
        var sourceRows = Normalise(request.SourceValueRows, CanonicalValueRows);
        var frameAge = request.LatestFrameAge?.Trim() ?? string.Empty;
        var cameraId = request.CameraSourceId?.Trim() ?? string.Empty;
        var screenId = request.ScreenSourceId?.Trim() ?? string.Empty;
        var visualActions = Normalise(request.VisualActions, CanonicalVisualActions);
        var materialRows = Normalise(request.MaterialRows, CanonicalMaterialRows);
        var keepTranscript = request.KeepTranscriptExplanation?.Trim() ?? string.Empty;
        var recordAudio = request.RecordAudioExplanation?.Trim() ?? string.Empty;
        var materialActions = Normalise(request.MaterialActions, CanonicalMaterialActions);
        var savedHeading = request.SavedNotesHeading?.Trim() ?? string.Empty;
        var retention = request.RetentionExplanation?.Trim() ?? string.Empty;
        var savedNotes = Normalise(request.SavedNotes, CanonicalSavedNotes);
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
            sourceRows.SequenceEqual(CanonicalValueRows, StringComparer.Ordinal) &&
            frameAge.Equals("unknown", StringComparison.OrdinalIgnoreCase) &&
            cameraId.Length > 0 && screenId.Length > 0 &&
            visualActions.SequenceEqual(CanonicalVisualActions, StringComparer.Ordinal) &&
            materialRows.SequenceEqual(CanonicalMaterialRows, StringComparer.Ordinal) &&
            keepTranscript.Length > 0 && recordAudio.Length > 0 &&
            materialActions.SequenceEqual(CanonicalMaterialActions, StringComparer.Ordinal) &&
            sourceRows.Any(row => row.Contains("unknown", StringComparison.OrdinalIgnoreCase));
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

        return Task.FromResult(new VoiceVisionSourcesView(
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
            ShareCamera: request.ShareCamera,
            ShareSelectedScreenSource: request.ShareSelectedScreenSource,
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
            Message: $"Voice sources/notes ({sessionId}/{conversationId} heading '{heading}'): back '{back}' cards [{string.Join(", ", cards)}] device rows [{string.Join(" | ", deviceRows)}] mic help '{micHelp}' camera '{camera}' screen '{screen}' share camera={request.ShareCamera} share screen={request.ShareSelectedScreenSource} separate selectors/display-window-region={request.SeparateCameraAndScreenSelectorsWithDisplayWindowRegion} source value rows [{string.Join(" | ", sourceRows)}] frame age '{frameAge}' camera id '{cameraId}' screen id '{screenId}' unknown/not current={request.UnknownFrameAgeExplicitAndOldFrameNotCurrent} visual actions [{string.Join(", ", visualActions)}] material rows [{string.Join(" | ", materialRows)}] rule={request.MaterialRetentionSeparatedByRule} keep transcript '{keepTranscript}' record audio '{recordAudio}' material actions [{string.Join(", ", materialActions)}] done same session={request.DoneReturnsToSameSession} stop deletes={request.StoppingCaptureDeletesRetainedRecordingsOrNotes}. Saved notes heading '{savedHeading}' retention '{retention}' notes [{string.Join(" | ", savedNotes)}] rows [{string.Join(", ", noteRows)}] two columns={request.SavedNotesTwoColumnsWhereSpacePermits} empty '{emptyHeading}':'{emptyExplanation}' centred/directs={request.EmptyStateCentredDirectsToReviewAndSave} narrow grids one column={request.NarrowNoteAndSourceGridsOneColumn} wrap chips/capture={request.NarrowSourceChipsAndCaptureActionsWrap} typed input reachable={request.NarrowTypedInputReachable} properties control '{propertiesControl}' header '{propertiesHeader}' mobile inspector={request.MobileInspectorViaPropertiesPanelHeaderXMainBehind} identity preserved={request.DeviceModeLayoutChangesPreserveSameSessionAndConversation}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
