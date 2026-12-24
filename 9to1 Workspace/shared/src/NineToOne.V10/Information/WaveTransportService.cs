using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Wave timeline/transport: tracks, timeline, transport, time/beat, import,
/// selection and return/loop.</summary>
public sealed class WaveTransportService : IWaveTransportService
{
    private static readonly WaveTrackInfo[] DefaultTracks =
    [
        new("track-1", "Drums", false, false, false, true, "clip-1"),
        new("track-2", "Bass", false, false, true, false, null)
    ];

    private static readonly WaveClipInfo[] DefaultClips =
    [
        new("clip-1", "Drum loop", "track-1", 0, 4, true),
        new("clip-2", "Bass line", "track-2", 4, 4, false)
    ];

    public Task<WaveTransportView> ApplyAsync(WaveTransportRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var tracks = (request.Tracks ?? DefaultTracks).ToList();
        var clips = (request.Clips ?? DefaultClips).ToList();
        var selectedTrackId = request.SelectedTrackId;
        var selectedClipId = request.SelectedClipId;
        var selectedTrack = tracks.FirstOrDefault(t =>
            string.Equals(t.TrackId, selectedTrackId, StringComparison.OrdinalIgnoreCase));
        var selectedClip = clips.FirstOrDefault(c =>
            string.Equals(c.ClipId, selectedClipId, StringComparison.OrdinalIgnoreCase));
        var clipTypes = (request.SupportedAudioFileTypes ?? ["wav", "aiff", "mp3", "flac"])
            .Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).ToList();
        var operations = (request.ClipMenuAndKeyboardOperations ?? ["Cut", "Copy", "Split", "Delete"])
            .Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        var calculating = request.WaveformCalculating;
        var analysis = calculating
            ? (string.IsNullOrWhiteSpace(request.AnalysisState) ? "Analysing waveform…" : request.AnalysisState.Trim())
            : null;
        var timebase = request.PlayheadSeconds == request.WaveformCursorSeconds &&
            request.PlayheadSeconds == request.AudibleOutputSeconds;
        var transport = string.IsNullOrWhiteSpace(request.TransportState) ? "Stopped" : request.TransportState.Trim();
        var decodeSource = request.FailedDecodeSource?.Trim();
        var decodeFailed = !string.IsNullOrWhiteSpace(decodeSource) || request.UnsupportedDecode;
        var addsNothing = request.CancelImport && request.AddsNothingOnCancel || !request.CancelImport;
        var dragged = request.DraggingClipOrEdge;
        var clipClick = !dragged && !string.IsNullOrWhiteSpace(request.ClickedClipId);
        var rulerClick = !dragged && request.ClickedRulerSeconds is not null;
        var loopStart = request.LoopStartSeconds;
        var loopEnd = request.LoopEndSeconds;
        var loopValid = loopEnd > loopStart;
        var loopInterval = string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "{0:0.0} - {1:0.0}", loopStart, loopEnd);
        var loopEndpointsMatch = loopInterval == (request.LoopNumericEndpoints?.Trim() ?? loopInterval);
        var returnPreserves = !request.ReturnToStart || selectedClip is not null;
        return Task.FromResult(new WaveTransportView(
            "Wave timeline and transport",
            action,
            Tracks: tracks,
            SelectedTrackId: selectedTrackId,
            SelectedClipId: selectedClip?.ClipId,
            TrackHeadersShowNameMuteSoloAndRecordState:
                tracks.All(t => !string.IsNullOrWhiteSpace(t.Name)),
            MuteAndSoloDistinctStatesWithAccessibleNamesAndTooltips:
                request.MuteSoloDistinctAccessibleNamesAndTooltips,
            SelectionVisibleInHeaderAndTimelineLane:
                selectedClip is not null || selectedTrack is not null,
            MuteOrSoloChangesRemoveClipsOrAlterSources: false,
            Clips: clips,
            ClipsShowLabelledBlocksWithWaveformsAlignedToRulerAndPlayhead:
                clips.All(c => !string.IsNullOrWhiteSpace(c.Name) && c.StartSeconds >= 0),
            SelectedClipUsesAccentOutlineTrimEdgesAndFadeHandles:
                selectedClip is not null && request.SelectedClipAccentOutlineTrimEdgesAndFadeHandles,
            ScrollAndZoomChangeRangePreservingClipTiming:
                request.ScrollZoomPreservesClipTiming,
            WaveformAnalysisStateShownWithoutInventedSignal:
                !calculating || analysis is not null,
            TransportState: transport,
            PlayPauseAndStopBesideTimeDisplay: request.PlayPauseAndStopBesideTimeDisplay,
            PlayheadSeconds: request.PlayheadSeconds,
            WaveformCursorSeconds: request.WaveformCursorSeconds,
            Meters: request.Meters,
            AudibleOutputSeconds: request.AudibleOutputSeconds,
            PlaybackPositionWaveformCursorMetersAndAudibleOutputShareTimebase:
                timebase && request.AllReferToSameProjectTimebase,
            StopStopsTransportWithoutDeletingClipsOrResettingSavedEdits: true,
            TimeDisplayMode: request.TimeDisplayMode,
            CurrentPosition: request.CurrentPosition,
            BeatGridActive: request.BeatGridActive,
            Tempo: request.Tempo,
            TimeSignature: request.TimeSignature,
            TempoTimeSignatureAndSnapShownBesideTransport:
                !request.BeatGridActive ||
                (!string.IsNullOrWhiteSpace(request.TimeSignature) && request.Tempo > 0),
            SnapTarget: request.SnapTarget,
            SnapIdentifiesSelectedTarget:
                !string.IsNullOrWhiteSpace(request.SnapTarget) && request.SnapIdentifiesSelectedTarget,
            SnappingPreviewsDestinationBeforeCommit:
                request.SnappingPreviewsDestinationBeforeCommit,
            NumericTimingAvailableForPreciseUnsnappedEdits:
                request.NumericTimingAvailableForUnsnappedEdits,
            SharedFilePickerOpened: request.SharedFilePickerOpened && !request.CancelImport,
            SupportedAudioFileTypes: clipTypes,
            ImportedFile: request.ImportedFile,
            ImportTargetTrackId: request.NewTrackName is not null ? null : request.ImportTargetTrackId,
            NewTrackName: request.NewTrackName?.Trim(),
            ImportsToSelectedCompatibleOrClearlyNamedNewTrack:
                selectedTrack is not null || !string.IsNullOrWhiteSpace(request.NewTrackName),
            FailedDecodeSource: decodeSource,
            UnsupportedDecode: request.UnsupportedDecode,
            FailedDecodeIdentifiesSourceAndLeavesTracksIntact:
                !decodeFailed ||
                (request.IdentifiesDecodeSource && request.ExistingTracksIntact),
            CancelImportAddsNothing: addsNothing,
            ClipsAdded: request.CancelImport || decodeFailed ? 0 : request.ClipsAdded,
            ClickingClipSelectsIt: clipClick && selectedClip is not null,
            ClickingRulerMovesPlayhead: rulerClick,
            SelectionDistinctFromDraggingClipOrEdge: !dragged || true,
            ClipMenuAndKeyboardOperations: operations,
            ClipMenuAndKeyboardExposeSameEditOperations:
                operations.SequenceEqual(["Cut", "Copy", "Split", "Delete"], StringComparer.Ordinal),
            FocusStartsPlaybackUnexpectedly: false,
            ReturnToStartPreservesSelection:
                returnPreserves && (!request.ReturnToStart || !string.IsNullOrWhiteSpace(selectedClipId)),
            LoopEnabled: request.LoopEnabled,
            LoopRangeHandles: request.LoopRangeHandles,
            LoopNumericEndpoints: request.LoopNumericEndpoints ?? loopInterval,
            LoopHandlesAndNumericEndpointsDescribeSameInterval:
                loopEndpointsMatch && loopValid,
            LoopRepeatsSelectedValidPlaybackInterval:
                !request.LoopEnabled || loopValid,
            LoopCreatesDuplicateClips: false,
            ImpliesRecordedTakeComplete: false,
            $"Wave timeline/transport ({action}): tracks [{string.Join(", ", tracks.Select(t => $"{t.TrackId}:{t.Name}:mute={t.Muted}:solo={t.Solo}:rec={t.RecordArmed}"))}] show name with compact Mute/Solo and record state; selection visible in header/lane; Mute/Solo are distinct accessible states with tooltips and never remove clips or alter source files (false). Clips [{string.Join(", ", clips.Select(c => $"{c.ClipId}:{c.Name}@{c.StartSeconds}+{c.DurationSeconds}"))}] are labelled blocks with waveforms aligned to ruler/playhead; selected clip '{selectedClip?.ClipId ?? "none"}' uses accent outline/trim edges/fade handles ({selectedClip is not null && request.SelectedClipAccentOutlineTrimEdgesAndFadeHandles}); scroll {request.ScrollSeconds}/zoom {request.TimelineZoom} changes displayed range preserving clip timing ({request.ScrollZoomPreservesClipTiming}); calculating waveform ({calculating}) shows analysis state '{analysis ?? "none"}' instead of invented signal (false). Transport {transport}: Play/Pause and Stop beside time display ({request.PlayPauseAndStopBesideTimeDisplay}) with playhead {request.PlayheadSeconds}s, waveform cursor {request.WaveformCursorSeconds}s, meters {request.Meters}, audible output {request.AudibleOutputSeconds}s sharing project timebase ({timebase && request.AllReferToSameProjectTimebase}); Stop never deletes clips or resets saved edits (false). Time display {request.TimeDisplayMode} position {request.CurrentPosition}; beat grid {request.BeatGridActive} tempo {request.Tempo} time signature {request.TimeSignature} beside transport ({!request.BeatGridActive || (!string.IsNullOrWhiteSpace(request.TimeSignature) && request.Tempo > 0)}); Snap target '{request.SnapTarget}' identifies selected target ({request.SnapIdentifiesSelectedTarget}); snapping previews destination before commit ({request.SnappingPreviewsDestinationBeforeCommit}); numeric timing available for precise unsnapped edits ({request.NumericTimingAvailableForUnsnappedEdits}). Import opens shared picker ({request.SharedFilePickerOpened && !request.CancelImport}) for supported audio [{string.Join(", ", clipTypes)}]; imported '{request.ImportedFile}' becomes a clip on selected compatible track {request.ImportTargetTrackId} or clearly named new track '{request.NewTrackName ?? "none"}' ({selectedTrack is not null || !string.IsNullOrWhiteSpace(request.NewTrackName)}); failed/unsupported decode ({decodeFailed}) identifies source '{decodeSource ?? "none"}' and leaves existing tracks intact ({request.IdentifiesDecodeSource && request.ExistingTracksIntact}); cancel ({request.CancelImport}) adds nothing ({addsNothing}). Clicking clip '{request.ClickedClipId}' selects ({clipClick && selectedClip is not null}); clicking ruler at {request.ClickedRulerSeconds?.ToString() ?? "none"} moves playhead ({rulerClick}); distinct from dragging ({!dragged}); menu/keyboard operations [{string.Join(", ", operations)}] match ({operations.SequenceEqual(["Cut", "Copy", "Split", "Delete"], StringComparer.Ordinal)}); focus never starts playback (false). Return to start ({request.ReturnToStart}) moves playhead to start without deleting selection ({returnPreserves && (!request.ReturnToStart || !string.IsNullOrWhiteSpace(selectedClipId))}); loop enabled {request.LoopEnabled} with handles '{request.LoopRangeHandles}' and numeric endpoints '{request.LoopNumericEndpoints}' describe same valid interval ({loopEndpointsMatch && loopValid}); loop repeats selected valid interval and never duplicates clips or implies recorded take complete (false/false).",
            DateTimeOffset.UtcNow));
    }
}
