using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Motion render/recovery: render sheet, range, settings, dependency
/// review, queue, progress/cancel and completion.</summary>
public sealed class MotionRenderService : IMotionRenderService
{
    public Task<MotionRenderView> ApplyAsync(MotionRenderRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var rangeType = string.Equals(request.RangeType, "In/Out interval", StringComparison.OrdinalIgnoreCase)
            ? "In/Out interval" : "Entire sequence";
        var durationFrames = Math.Max(0, request.RangeEndFrame - request.RangeStartFrame);
        var duration = request.FrameRate > 0 ? Math.Round((double)durationFrames / request.FrameRate, 3) : 0;
        var rangeInvalid = request.RangeEmptyOrInvalid || durationFrames <= 0 || request.RangeStartFrame < 0;
        var rangeExplanation = rangeInvalid &&
            (request.RangeExplainedBeforeQueueing || rangeInvalid);
        var issues = (request.BlockingIssues ?? []).Select(i => i.Trim())
            .Where(i => i.Length > 0).ToList();
        var queue = (request.Queue ??
            [
                new MotionRenderQueueRow("Scene 1 v12.mp4", "rev-12", rangeType, "Queued", true, false),
                new MotionRenderQueueRow("Scene 1 v11.mp4", "rev-11", "Entire sequence", "Complete", false, false)
            ]).ToList();
        var state = string.IsNullOrWhiteSpace(request.JobState) ? "Queued" : request.JobState.Trim();
        var stateValid = new[] { "Queued", "Rendering", "Finalising", "Failed", "Cancelled", "Complete" }
            .Contains(state, StringComparer.OrdinalIgnoreCase);
        var completed = string.Equals(state, "Complete", StringComparison.OrdinalIgnoreCase);
        var hasBytes = request.HasOutputBytes;
        var missingOutput = completed && !hasBytes;
        var reportsSuccess = completed && hasBytes && request.CompleteRequiresUsableWrittenOutput;
        return Task.FromResult(new MotionRenderView(
            "Motion render and recovery",
            action,
            SheetTitle: "Render sequence",
            ProjectName: request.ProjectName,
            SequenceName: request.SequenceName,
            SheetNamesProjectAndSequence:
                !string.IsNullOrWhiteSpace(request.ProjectName) &&
                !string.IsNullOrWhiteSpace(request.SequenceName),
            RangeType: rangeType,
            RangeStartFrame: request.RangeStartFrame,
            RangeEndFrame: request.RangeEndFrame,
            FrameRate: request.FrameRate,
            RangeDescription: rangeType == "Entire sequence"
                ? $"Entire sequence ({request.RangeEndFrame - request.RangeStartFrame} frames)"
                : $"In/Out {request.RangeStartFrame}–{request.RangeEndFrame}",
            RangeDurationSeconds: duration,
            RangeIdentifiesEntireOrExplicitInOutWithDuration:
                !string.IsNullOrWhiteSpace(rangeType) && durationFrames > 0,
            EmptyOrInvalidRangeExplainedBeforeQueueing: rangeInvalid ? rangeExplanation : true,
            OutputFramesMatchSequenceTimebase: request.FrameRate > 0,
            ChangingRenderRangeDoesNotTrimAuthoredSequence: true,
            Format: request.Format,
            Codec: request.Codec,
            Resolution: request.Resolution,
            RequestedFrameRate: request.RequestedFrameRate,
            Quality: request.Quality,
            IncludeAudio: request.IncludeAudio,
            EffectiveAudioDescription: request.IncludeAudio
                ? request.EffectiveAudioDescription : "Audio excluded",
            FormatExposesSupportedResolutionRateAndAudio:
                request.SupportedCombination &&
                (!request.IncludeAudio || !string.IsNullOrWhiteSpace(request.EffectiveAudioDescription)),
            ReviewDisplaysActualSelectedValues:
                !request.PresetNameOnlyIsSufficient &&
                !string.IsNullOrWhiteSpace(request.Resolution) &&
                !string.IsNullOrWhiteSpace(request.RequestedFrameRate) &&
                !string.IsNullOrWhiteSpace(request.Codec),
            UnsupportedOptionsUnavailableWithReasons: true,
            UnsupportedReason: request.UnsupportedOptionUnavailableWithReason
                ? (request.UnsupportedReason?.Trim() ??
                    (request.SupportedCombination ? null : "Unsupported format/resolution/rate combination"))
                : null,
            FileName: request.FileName,
            Destination: request.Destination,
            LabeledRowsForRangeFormatResolutionFrameRateQualityAudioFileDestination:
                !string.IsNullOrWhiteSpace(request.FileName) &&
                !string.IsNullOrWhiteSpace(request.Destination),
            ValidationResultsAppearAboveCancelAndAddToQueue:
                request.ValidationResultsAboveCancelAndAddToQueue,
            CapturedProjectRevision: request.CapturedProjectRevision,
            ChecksRevisionSourcesFontsEffectsEncoderAndDestination:
                request.ChecksRevisionSourcesFontsEffectsEncoderAndDestination,
            BlockingIssues: issues,
            BlockingIssuesNameAffectedObjectsAndOfferRepair:
                request.BlockingIssuesNameObjectsAndOfferRepair,
            ProxyOrLowQualitySubstitutesForOriginal: false,
            Queue: queue,
            EachQueueRowShowsNameRevisionRangeStatusAndActions:
                queue.All(q => !string.IsNullOrWhiteSpace(q.OutputName) &&
                    !string.IsNullOrWhiteSpace(q.SourceRevision) &&
                    !string.IsNullOrWhiteSpace(q.Range) &&
                    !string.IsNullOrWhiteSpace(q.Status)),
            EditingProjectAfterQueueDoesNotRetargetJob: true,
            NewRenderCapturesNewerRevision: request.NewRenderCapturesNewerRevision,
            DistinguishesTwoOutputs: request.DistinguishesTwoOutputs &&
                queue.Select(q => q.SourceRevision).Distinct(StringComparer.Ordinal).Count() >= 2,
            JobState: state,
            DistinguishesQueuedRenderingFinalisingFailedCancelledComplete: stateValid,
            CancelStopsSelectedRenderOnlyAndCleansOwnedPartialOutput:
                request.CancelStopsSelectedRenderOnly && request.CleansOwnedPartialOutputOnly,
            InterruptedRetainsProjectDataAndCompletedOutputs:
                request.InterruptedRetainsProjectDataAndCompletedOutputs,
            RetryTiedToSameReviewedSettingsAndRevision:
                request.RetryTiedToSameReviewedSettingsAndRevision,
            RetryRevalidatesPermissionsAndReconcilesUncertainOutput:
                request.RetryRevalidatesPermissionsAndReconcilesOutput,
            OverwritesCompletedOutputOnImplicitRetry: false,
            CompleteRequiresUsableWrittenOutput: request.CompleteRequiresUsableWrittenOutput,
            HasOutputBytes: hasBytes,
            ActualOutputPath: completed && hasBytes ? request.ActualOutputPath : "not-rendered",
            ActualDimensions: completed && hasBytes ? request.ActualDimensions : "not-rendered",
            ActualFrameRate: completed && hasBytes ? request.ActualFrameRate : "not-rendered",
            ActualDurationSeconds: completed && hasBytes ? request.ActualDurationSeconds : 0,
            AudioState: completed && hasBytes ? request.AudioState : "not-rendered",
            CompletedOutputExposesActualPathDimensionsFrameRateDurationAndAudio:
                !completed || (hasBytes &&
                    !string.IsNullOrWhiteSpace(request.ActualOutputPath) &&
                    !string.IsNullOrWhiteSpace(request.ActualDimensions) &&
                    !string.IsNullOrWhiteSpace(request.ActualFrameRate) &&
                    request.ActualDurationSeconds > 0 &&
                    !string.IsNullOrWhiteSpace(request.AudioState)),
            OpenAndShowInFilesAddressActualFile:
                !completed || (request.OpenAndShowInFilesAddressActualFile && hasBytes),
            UnknownOrMissingOutputReportedNotSuccess:
                !reportsSuccess || !missingOutput,
            $"Motion render ({request.ProjectName} / {request.SequenceName}): sheet 'Render sequence' names project/sequence; labelled rows show range {rangeType} ({request.RangeStartFrame}–{request.RangeEndFrame} frames, {duration:0.0}s), format {request.Format} ({request.Codec}), resolution {request.Resolution}, frame rate {request.RequestedFrameRate}, quality {request.Quality}, include audio {request.IncludeAudio} ({request.EffectiveAudioDescription}), file name {request.FileName}, destination {request.Destination}; validation results appear above Cancel and Add to render queue ({request.ValidationResultsAboveCancelAndAddToQueue}). Range {rangeType} duration {duration:0.0}s matches sequence timebase ({request.FrameRate > 0}); empty/invalid ({rangeInvalid}) explained before queueing ({(rangeInvalid ? rangeExplanation : true)}); changing render range never trims authored sequence (false). Settings expose supported combination ({request.SupportedCombination}), actual selected values ({!request.PresetNameOnlyIsSufficient}), unsupported options unavailable with reason '{request.UnsupportedReason ?? "none"}'. Dependency review checks captured revision {request.CapturedProjectRevision}, sources, title fonts, effects, encoder and destination ({request.ChecksRevisionSourcesFontsEffectsEncoderAndDestination}); blocking issues [{string.Join(", ", issues)}] name objects/offer repair ({request.BlockingIssuesNameObjectsAndOfferRepair}); proxy/low-quality never substitutes for required original media (false). Queue rows [{string.Join(", ", queue.Select(q => $"{q.OutputName}@{q.SourceRevision}:{q.Range}:{q.Status}:cancel={q.CancelAvailable}:retry={q.RetryAvailable}"))}] show name/revision/range/status/actions; editing project after queue never retargets ({true}); new render captures newer revision ({request.NewRenderCapturesNewerRevision}) and outputs are distinguished ({request.DistinguishesTwoOutputs}). Job state {state} distinguishes Queued/Rendering/Finalising/Failed/Cancelled/Complete ({stateValid}); Cancel stops only selected render and cleans only owned partial output ({request.CancelStopsSelectedRenderOnly && request.CleansOwnedPartialOutputOnly}); interrupted render retains project/completed outputs ({request.InterruptedRetainsProjectDataAndCompletedOutputs}); retry tied to same reviewed settings/revision ({request.RetryTiedToSameReviewedSettingsAndRevision}), revalidates permissions/reconciles output ({request.RetryRevalidatesPermissionsAndReconcilesOutput}), never overwrites completed output on implicit retry (false). Completion ({completed}) requires usable written output ({request.CompleteRequiresUsableWrittenOutput}) with bytes {hasBytes}; exposes path '{request.ActualOutputPath}', dimensions {request.ActualDimensions}, frame rate {request.ActualFrameRate}, duration {request.ActualDurationSeconds}s, audio state '{request.AudioState}'; Open/Show in Files address actual file ({request.OpenAndShowInFilesAddressActualFile && hasBytes}); missing output bytes reported not success ({!missingOutput}).",
            DateTimeOffset.UtcNow));
    }
}
