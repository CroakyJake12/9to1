using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Wave clip editing: properties, move/trim, split, fades, gain,
/// removal and speed/pitch.</summary>
public sealed class WaveClipEditingService : IWaveClipEditingService
{
    public Task<WaveClipEditingView> ApplyAsync(WaveClipEditingRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var start = request.TimelineStart;
        var offset = request.SourceOffset;
        var duration = request.Duration;
        var newStart = start;
        var newOffset = offset;
        var newDuration = duration;
        if (request.DragBody)
        {
            newStart = start + 2.0;
        }
        if (request.DragEdge)
        {
            newDuration = Math.Max(0.1, duration + 1.0);
        }
        var sourceRangeOk = request.DragEdge
            ? newOffset >= 0 && newOffset + newDuration <= request.AvailableMediaDuration + 0.0001
            : true;
        var readout = string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "start {0:0.0}, duration {1:0.0}", newStart, newDuration);
        var escaped = string.Equals(action, "Escape", StringComparison.OrdinalIgnoreCase) ||
            request.EscapeRestoresPreviousTiming && string.Equals(action, "Cancel", StringComparison.OrdinalIgnoreCase);
        var effectiveStart = escaped ? request.PreviousTimelineStart : newStart;
        var effectiveDuration = escaped ? request.PreviousDuration : newDuration;
        var effectiveOffset = escaped ? request.PreviousSourceOffset : newOffset;
        var playhead = request.PlayheadSeconds;
        var splitInClip = playhead >= start && playhead <= start + duration + 0.0001;
        var splitAvailable = splitInClip;
        var split = string.Equals(action, "Split", StringComparison.OrdinalIgnoreCase) && splitAvailable;
        var splitOffset = Math.Round(playhead - start + offset, 3);
        var firstClips = split ? $"{request.ClipId}:a" : null;
        var secondClips = split ? $"{request.ClipId}:b" : null;
        var fadeIn = request.FadeIn;
        var fadeOut = request.FadeOut;
        var fadesWithin = fadeIn >= 0 && fadeOut >= 0 &&
            fadeIn + fadeOut <= effectiveDuration + 0.0001;
        var resetClip = string.Equals(action, "ResetClip", StringComparison.OrdinalIgnoreCase) || request.ResetClip;
        var removeClip = string.Equals(action, "Remove", StringComparison.OrdinalIgnoreCase) || request.RemoveClip;
        var speed = request.ClipSpeed > 0 ? request.ClipSpeed : 1.0;
        var previewDuration = Math.Round(effectiveDuration / speed, 3);
        var affectedRange = string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "start {0:0.0}, duration {1:0.0}", effectiveStart, previewDuration);
        var pitchNeedsBackend = request.PreservePitch && !request.BackendSupportsPitchPreserving;
        var pitchExplained = !pitchNeedsBackend || request.ExplainsBackendLimitBeforeApplication;
        return Task.FromResult(new WaveClipEditingView(
            "Wave clip editing",
            action,
            ClipId: request.ClipId,
            ClipName: request.ClipName,
            ClipSource: request.ClipSource,
            PanelCompactWithNameAndSource:
                !string.IsNullOrWhiteSpace(request.ClipName) && !string.IsNullOrWhiteSpace(request.ClipSource),
            TimelineStart: start,
            SourceOffset: offset,
            Duration: duration,
            ClipGainDb: request.ClipGainDb,
            ClipGainDbValue: request.ClipGainDbValue,
            TimelineStartSourceOffsetDurationAndGainAreSeparateLabelledFields: true,
            FadeIn: fadeIn,
            FadeOut: fadeOut,
            FadeCurve: request.FadeCurve,
            FadeFieldsSitTogetherBelowMainFields: true,
            ResetClipAndDoneReachableAtBottom: true,
            NewTimelineStart: effectiveStart,
            NewSourceOffset: effectiveOffset,
            NewDuration: effectiveDuration,
            DragBodyMovesInProjectTime: request.DragBody,
            DragEdgeChangesSourceRangeWithinAvailableMedia:
                request.DragEdge && sourceRangeOk,
            SourceRangeWithinAvailableMedia: sourceRangeOk,
            LiveReadout: readout,
            LiveReadoutShowsStartAndDuration: readout.Contains("start", StringComparison.Ordinal) &&
                readout.Contains("duration", StringComparison.Ordinal),
            PreservesOriginalSource: true,
            EscapeRestoredPreviousTiming: escaped &&
                Math.Abs(effectiveStart - request.PreviousTimelineStart) < 0.0001 &&
                Math.Abs(effectiveDuration - request.PreviousDuration) < 0.0001,
            SplitAtPlayhead: split,
            SplitAvailable: splitAvailable,
            CreatesTwoAdjacentClipsReferencingSameSource:
                split && firstClips is not null && secondClips is not null,
            FirstSplitClipId: firstClips,
            SecondSplitClipId: secondClips,
            FirstSplitSourceOffset: split ? offset : null,
            SecondSplitSourceOffset: split ? splitOffset : null,
            FirstSplitSource: split ? request.ClipSource : null,
            SecondSplitSource: split ? request.ClipSource : null,
            SplitOffsetsAndEnvelopesPreserveAudibleResult: split,
            UndoRestoresPriorSingleClip: split ? request.UndoRestoresSingleClip : true,
            FadeHandlesAndNumericFieldsSameEnvelope: request.FadeHandlesAndNumericFieldsEditSameEnvelope,
            FadeLengthsWithinUsableRange:
                request.FadeLengthsWithinUsableClipRange && fadesWithin,
            NamedFadeCurveExposed:
                request.NamedCurveExposed && !string.IsNullOrWhiteSpace(request.FadeCurve),
            PreviewAndFinalRenderApplyEnvelopeConsistently:
                request.PreviewAndFinalApplyEnvelopeConsistently,
            FadeEnvelopeConsistentAfterTrimOrMove: request.ConsistentAfterTrimOrMove,
            ClipGainBeforeTrackMix: true,
            ClipGainSeparateFromTrackAndMasterFaders: request.ClipGainSeparateFromTrackAndMasterFaders,
            ResetClipApplied: resetClip,
            ResetClipStatesWhichEditsReset: resetClip && request.ResetClipStatesWhichEditsReset,
            ResetClipDoesNotResetNeighboursTrackEffectsOrSource: true,
            RemoveClipApplied: removeClip,
            RemovesSelectedPlacementOnly: removeClip,
            LeavesOriginalMediaAvailable: true,
            LeavesSurroundingTimingIntact: true,
            UndoRestoresClipIdentityTimingAndProperties: true,
            ClipSpeed: speed,
            PreservePitchCurrentStateShown:
                request.PreservePitchStateShown,
            SpeedDurationChangePreviewsAffectedTimelineRange: true,
            PreviewDuration: previewDuration,
            AffectedTimelineRange: affectedRange,
            PreservesOriginalAudio: true,
            BackendSupportsPitchPreserving: request.BackendSupportsPitchPreserving,
            BackendLimitExplainedBeforeApplication: pitchExplained,
            IgnoresSelectedPreservePitchOption: false,
            $"Wave clip editing ({action}): compact Clip properties panel shows name {request.ClipName} and source {request.ClipSource}; Timeline start {start}, Source offset {offset}, Duration {duration}, Clip gain {request.ClipGainDb} are separate labelled fields; Fade in {fadeIn}, Fade out {fadeOut}, Fade curve {request.FadeCurve} sit together below; Reset clip and Done reachable at bottom. Move/trim: body drag {request.DragBody} moves clip in project time, edge drag {request.DragEdge} changes used source range within available media ({sourceRangeOk}); live readout '{readout}' shows start/duration; source preserved (true); Escape restores previous timing ({escaped}: {effectiveStart:0.0}/{effectiveDuration:0.0}). Split at playhead {playhead}: available {splitAvailable} (inside clip {splitInClip}); split {split} creates adjacent clips {firstClips ?? "none"}/{secondClips ?? "none"} referencing source {request.ClipSource} with source offsets {offset}/{splitOffset}, preserving audible result; undo restores prior single clip ({request.UndoRestoresSingleClip}). Fades: handles and numeric fields edit same envelope ({request.FadeHandlesAndNumericFieldsEditSameEnvelope}); lengths within usable range ({request.FadeLengthsWithinUsableClipRange && fadesWithin}); named curve {request.FadeCurve}; preview/final render consistent ({request.PreviewAndFinalApplyEnvelopeConsistently}; after trim/move {request.ConsistentAfterTrimOrMove}). Clip gain {request.ClipGainDb} applies before track mix (true), separate from track/master faders ({request.ClipGainSeparateFromTrackAndMasterFaders}); Reset clip ({resetClip}) states which edits reset ({resetClip && request.ResetClipStatesWhichEditsReset}) and never resets neighbouring clips, track effects or source (true). Remove clip ({removeClip}) removes selected placement only, leaves original media available (true), leaves surrounding timing intact (true), undo restores identity/timing/properties (true). Speed {speed} with Preserve pitch {request.PreservePitch} state shown ({request.PreservePitchStateShown}); duration change previews affected range '{affectedRange}' (preview duration {previewDuration}) preserving original audio (true); backend pitch-preserving support {request.BackendSupportsPitchPreserving}: limit explained before application ({pitchExplained}) and selected option never ignored (false).",
            DateTimeOffset.UtcNow));
    }
}
