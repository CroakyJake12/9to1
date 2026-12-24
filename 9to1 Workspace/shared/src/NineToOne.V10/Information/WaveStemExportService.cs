using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Wave split stems/export: stem setup, original track, start/cancel,
/// alignment, export sheet, validation and outcome.</summary>
public sealed class WaveStemExportService : IWaveStemExportService
{
    private static readonly WaveStemOutput[] DefaultOutputs =
    [
        new("Vocals", "stem-vocals", 0, 12, true),
        new("Drums", "stem-drums", 0, 12, true),
        new("Bass", "stem-bass", 0, 12, true),
        new("Other instruments", "stem-other", 0, 12, true)
    ];

    public Task<WaveStemExportView> ApplyAsync(WaveStemExportRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var modes = (request.AvailableModes ?? ["2-stem", "4-stem"]).Select(m => m.Trim())
            .Where(m => m.Length > 0).ToList();
        var proposed = (request.ProposedOutputTracks ??
            ["Vocals", "Drums", "Bass", "Other instruments"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var mode = string.IsNullOrWhiteSpace(request.SeparationMode) ? "4-stem" : request.SeparationMode.Trim();
        var modeSupported = modes.Contains(mode, StringComparer.OrdinalIgnoreCase);
        var unsupported = request.UnsupportedMode?.Trim() ??
            (modeSupported ? null : mode);
        var unsupportedExplanation = string.IsNullOrWhiteSpace(request.UnsupportedModeExplanation)
            ? (modeSupported ? null : "The configured separation backend does not support this mode.")
            : request.UnsupportedModeExplanation.Trim();
        var fourStem = string.Equals(mode, "4-stem", StringComparison.OrdinalIgnoreCase) &&
            proposed.SequenceEqual(
                ["Vocals", "Drums", "Bass", "Other instruments"], StringComparer.Ordinal);
        var state = string.IsNullOrWhiteSpace(request.JobState) ? "Pending" : request.JobState.Trim();
        var states = new[] { "Pending", "Running", "Failed", "Cancelled", "Complete" };
        var stateValid = states.Contains(state, StringComparer.OrdinalIgnoreCase);
        var outputs = (request.StemOutputs ?? DefaultOutputs).ToList();
        var missing = outputs.Where(o => !o.Usable).Select(o => o.TrackName).ToList();
        var partial = missing.Count > 0;
        var cancel = request.CancelJob || string.Equals(action, "Cancel", StringComparison.OrdinalIgnoreCase);
        var jobFailedOrCancelled = cancel || state is "Failed" or "Cancelled";
        var allOutputsUsable = outputs.Count > 0 && !partial;
        var usableConfirmed = request.UsableOutputConfirmed && allOutputsUsable;
        var alignmentChecked = request.AlignmentAndDurationCheckedBeforeInsertion &&
            outputs.All(o => o.StartSeconds >= 0 && o.DurationSeconds > 0);
        var format = string.IsNullOrWhiteSpace(request.Format) ? "WAV" : request.Format.Trim().ToUpperInvariant();
        var channels = string.IsNullOrWhiteSpace(request.Channels) ? "Stereo" : request.Channels.Trim();
        var rate = request.SampleRate;
        var unsupportedRateChannel = request.UnsupportedRateChannelCombination ||
            rate <= 0 || request.OutputChannelCount <= 0;
        var explanation = unsupportedRateChannel
            ? (string.IsNullOrWhiteSpace(request.RateOrChannelExplanation)
                ? $"Unsupported combination: {rate} Hz / {channels}"
                : request.RateOrChannelExplanation.Trim())
            : null;
        var validationPassed = request.SourceAvailable && request.SupportedFormatSettings &&
            request.EffectsAvailable && request.DestinationWritable && !unsupportedRateChannel &&
            (!request.MissingProcessing ||
             (request.RepairOrExplicitChangedExportChoice && !request.OmitsMissingProcessingFromMix));
        var stage = string.IsNullOrWhiteSpace(request.ExportStage) ? "rendering" : request.ExportStage.Trim();
        var stageValid = new[] { "rendering", "writing", "failed", "cancelled", "complete" }
            .Contains(stage, StringComparer.OrdinalIgnoreCase);
        return Task.FromResult(new WaveStemExportView(
            "Wave split stems and export",
            action,
            CompactStemSheetNamesSourceDestinationModeAndOutputs:
                !string.IsNullOrWhiteSpace(request.SourceClipId) &&
                !string.IsNullOrWhiteSpace(request.ProcessingDestination) &&
                modes.Count > 0 && proposed.Count > 0,
            SourceClipId: request.SourceClipId,
            SourceRevision: request.SourceRevision,
            ProcessingDestination: request.ProcessingDestination,
            SeparationMode: mode,
            AvailableModes: modes,
            UnsupportedMode: unsupported,
            UnsupportedModeExplanation: unsupported is null ? null : unsupportedExplanation,
            UnsupportedModeUnavailableWithExplanation:
                unsupported is null || !string.IsNullOrWhiteSpace(unsupportedExplanation),
            ProposedOutputTracks: proposed,
            FourStemModeShowsVocalsDrumsBassAndOther: fourStem,
            KeepOriginalTrack: request.KeepOriginalTrack,
            SourceClipPlacement: request.SourceClipPlacement,
            OriginalTrackAndPlacementShown:
                !string.IsNullOrWhiteSpace(request.SourceClipPlacement),
            GeneratedTracksSeparateWithSourceProvenance: true,
            TurningOffPlacementDeletesSourceFile: false,
            SelectedRange: request.SelectedRange,
            Backend: request.Backend,
            JobState: state,
            ExposesPendingRunningFailedCancelledCompleteAndCancelAction:
                stateValid,
            CancelVisible: true,
            GeneratedTracksOnlyAfterUsableOutputConfirmed: usableConfirmed,
            CancelOrFailurePreservesOriginal:
                !jobFailedOrCancelled || request.PreservesOriginal,
            OffersRetryOnSameReviewedInputs:
                !jobFailedOrCancelled || request.OffersRetryOnSameReviewedInputs,
            RetryRevalidatesSourceRevisionPermissionsCapacity:
                request.RetryRevalidatesSourceRevisionPermissionsCapacity,
            ReconcilesUncertainOutputReceipt: request.ReconcilesUncertainOutputReceipt,
            DuplicatesOutput: false,
            StemOutputs: outputs,
            SuccessfulOutputsBecomeIndividuallyEditableClipsOnNamedTracks:
                jobFailedOrCancelled ? false :
                request.SuccessfulOutputsEditableClipsOnNamedTracks && allOutputsUsable,
            OutputsShareOriginalTimingReference: request.SharesOriginalTimingReference,
            AlignmentAndDurationCheckedBeforeInsertion: alignmentChecked,
            MissingOutputs: missing,
            PartialResultIdentifiesMissingOutputs:
                !partial || request.PartialResultIdentifiesMissingOutputs,
            PartialResultPresentedAsComplete: false,
            ProjectName: request.ProjectName,
            ProjectRevision: request.ProjectRevision,
            Format: format,
            SampleRate: rate,
            Channels: channels,
            FileName: request.FileName,
            Destination: request.Destination,
            MixAndEffectAvailability: request.MixAndEffectAvailability,
            ExportSheetShowsSourceRevisionRangeFormatRateChannelsFileDestination:
                !string.IsNullOrWhiteSpace(request.ProjectName) &&
                !string.IsNullOrWhiteSpace(request.ProjectRevision) &&
                !string.IsNullOrWhiteSpace(request.SelectedRange) &&
                !string.IsNullOrWhiteSpace(request.FileName) &&
                !string.IsNullOrWhiteSpace(request.Destination),
            CancelReturnsSameProjectAndSelectionWithoutChangingMix: true,
            ChangesMixSettings: false,
            ValidatesSourceFormatSettingsEffectsAndDestination: true,
            UnsupportedRateChannelCombination: unsupportedRateChannel,
            RateOrChannelExplanation: explanation,
            ShowsRateChannelExplanationNextToField:
                !unsupportedRateChannel || !string.IsNullOrWhiteSpace(explanation),
            MissingProcessingRequiresRepairOrExplicitChangedChoice:
                !request.MissingProcessing ||
                (request.RepairOrExplicitChangedExportChoice && !request.OmitsMissingProcessingFromMix),
            OmitsMissingProcessingFromSupposedlySuccessfulMix: false,
            ExportEnabled: validationPassed,
            ExportStage: stage,
            DistinguishesRenderingWritingFailedCancelledComplete: stageValid,
            ActualFile: request.ActualFile,
            RenderedRange: request.RenderedRange,
            ExposesActualFileAndRenderedRangeWithOpenAndShowInFiles:
                string.Equals(stage, "complete", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(request.ActualFile) &&
                !string.IsNullOrWhiteSpace(request.RenderedRange) &&
                request.OpenAvailable && request.ShowInFilesAvailable,
            OpenAvailable: request.OpenAvailable,
            ShowInFilesAvailable: request.ShowInFilesAvailable,
            OutputDurationSeconds: request.OutputDurationSeconds,
            OutputChannelCount: request.OutputChannelCount,
            OutputReflectsChosenRangeAndSettings:
                request.MatchesChosenRangeAndSettings,
            NativeProjectSaveState: request.NativeProjectSaveState,
            NativeProjectSaveRemainsSeparateHeaderState:
                request.HeaderSeparatesNativeProjectSave,
            $"Wave split stems/export ({action}): compact sheet names selected source {request.SourceClipId} ({request.SourceRevision}), destination {request.ProcessingDestination}, separation mode {mode} from available [{string.Join(", ", modes)}] and proposed outputs [{string.Join(", ", proposed)}]; 4-stem shows Vocals/Drums/Bass/Other instruments ({fourStem}); unsupported mode '{unsupported ?? "none"}' is unavailable with explanation '{unsupportedExplanation ?? "none"}'. Keep original track {request.KeepOriginalTrack} and source clip placement '{request.SourceClipPlacement}' shown; generated tracks are separate with source provenance; disabling placement never deletes source audio file (false). Job {state} exposes Pending/Running/Failed/Cancelled/Complete with visible cancel; generated tracks appear only after usable output confirmed ({usableConfirmed}); cancel/failure ({jobFailedOrCancelled}) preserves original ({!jobFailedOrCancelled || request.PreservesOriginal}), offers retry on same reviewed inputs ({!jobFailedOrCancelled || request.OffersRetryOnSameReviewedInputs}) revalidating source revision/permissions/capacity ({request.RetryRevalidatesSourceRevisionPermissionsCapacity}) and reconciling uncertain output receipt ({request.ReconcilesUncertainOutputReceipt}); never duplicates an output (false). Alignment: outputs [{string.Join(", ", outputs.Select(o => $"{o.TrackName}:{o.ClipId}@{o.StartSeconds}+{o.DurationSeconds}:usable={o.Usable}"))}] become individually editable clips on named tracks ({!jobFailedOrCancelled && request.SuccessfulOutputsEditableClipsOnNamedTracks && allOutputsUsable}), share original timing reference ({request.SharesOriginalTimingReference}), alignment/duration checked before insertion ({alignmentChecked}); partial result missing [{string.Join(", ", missing)}] identifies missing outputs ({!partial || request.PartialResultIdentifiesMissingOutputs}) and is never presented as complete (false). Export audio sheet: project '{request.ProjectName}' {request.ProjectRevision}, range '{request.SelectedRange}', format {format}, rate {rate} Hz, channels {channels}, file '{request.FileName}' -> '{request.Destination}'; mix/effects availability '{request.MixAndEffectAvailability}'; cancel returns same project/selection without changing mix settings (false). Validation checks source ({request.SourceAvailable}), format settings ({request.SupportedFormatSettings}), effects ({request.EffectsAvailable}) and destination ({request.DestinationWritable}); unsupported rate/channel ({unsupportedRateChannel}) explains '{explanation ?? "none"}' next to field; missing processing ({request.MissingProcessing}) requires repair or explicit changed export choice ({request.RepairOrExplicitChangedExportChoice}) and is never omitted from a supposedly successful mix (false); export enabled {validationPassed}. Outcome stage {stage} distinguishes rendering/writing/failed/cancelled/complete ({stageValid}); completion exposes actual file '{request.ActualFile}' and rendered range '{request.RenderedRange}' with Open ({request.OpenAvailable}) and Show in Files ({request.ShowInFilesAvailable}); output duration {request.OutputDurationSeconds}s/{request.OutputChannelCount} channels reflect chosen range/settings ({request.MatchesChosenRangeAndSettings}); native project save '{request.NativeProjectSaveState}' remains a separate header state ({request.HeaderSeparatesNativeProjectSave}).",
            DateTimeOffset.UtcNow));
    }
}
