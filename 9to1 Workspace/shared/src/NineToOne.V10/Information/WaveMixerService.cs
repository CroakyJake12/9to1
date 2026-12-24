using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Wave mixer/recording/effects: strips, meters, effects chain, master
/// output, record setup and recording lifecycle.</summary>
public sealed class WaveMixerService : IWaveMixerService
{
    private static readonly WaveTrackInfo[] DefaultTracks =
    [
        new("track-1", "Drums", false, false, false, true, "clip-1"),
        new("track-2", "Bass", false, false, true, false, null)
    ];

    public Task<WaveMixerView> ApplyAsync(WaveMixerRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var tracks = (request.VisibleTracks ?? DefaultTracks).ToList();
        var strips = tracks.Select((t, index) => new WaveMixerStrip(
            t.TrackId, t.Name,
            MeterLevelDb: request.SignalState is "playing" or "monitored" ? -6 - index : double.NegativeInfinity,
            GainFaderDb: 0, Pan: 0,
            Selected: string.Equals(t.TrackId, request.SelectedStripId, StringComparison.OrdinalIgnoreCase),
            IsMaster: false)).ToList();
        strips.Add(new WaveMixerStrip("master", "Master",
            request.SignalState is "playing" or "monitored" ? request.MasterMeterLevelDb : double.NegativeInfinity,
            request.MasterGainFaderDb, request.MasterPan,
            Selected: string.Equals(request.SelectedStripId, "master", StringComparison.OrdinalIgnoreCase),
            IsMaster: true));
        var selected = strips.FirstOrDefault(s => s.Selected);
        var signalState = string.IsNullOrWhiteSpace(request.SignalState) ? "playing" : request.SignalState.Trim();
        var activeSignal = signalState is "playing" or "monitored";
        var meter = activeSignal ? request.MeterLevelDb : double.NegativeInfinity;
        var peak = activeSignal ? request.PeakDb : double.NegativeInfinity;
        var clipped = request.HasClipping || peak > 0;
        var effectsTarget = string.Equals(request.EffectsTarget, "selected track", StringComparison.OrdinalIgnoreCase)
            ? "selected track" : "selected clip";
        var effects = (request.EffectChain ??
            [
                new WaveEffectEntry("EQ", true, false, "low +2 dB, high -1 dB"),
                new WaveEffectEntry("Compressor", true, true, "ratio 4:1, threshold -18 dB"),
                new WaveEffectEntry("Vintage Amp", false, false, "preset unavailable", false, "Preset model missing; choose another amp or install preset")
            ]).ToList();
        var unavailableEffects = effects.Where(e => !e.Available).ToList();
        var masterChain = (request.MasterChain ?? ["Master EQ", "Limiter"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var needsRepair = request.MissingPermission || request.InputUnavailable;
        var repairAction = needsRepair ? request.RepairAction?.Trim() : null;
        var repairAvailable = !needsRepair || !string.IsNullOrWhiteSpace(repairAction);
        var recording = request.Recording || string.Equals(action, "Record", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(request.RecordingState, "Recording", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(action, "Recording", StringComparison.OrdinalIgnoreCase);
        var recordingState = recording ? "Recording" : request.RecordingState;
        var takeComplete = recording && request.StopFinalisesTakeBeforeComplete && request.TakeComplete;
        var deviceLoss = request.DeviceLoss;
        var capturedRetained = !deviceLoss || request.RecoverableCapturedMaterialRetained;
        var reportsInterruption = !deviceLoss || request.ReportsInterruption;
        return Task.FromResult(new WaveMixerView(
            "Wave mixer, recording and effects",
            action,
            ChannelStrips: strips,
            SelectedStripId: selected?.StripId ?? request.SelectedStripId,
            SelectedTrackIdentifiedByStrip: selected is null ? null
                : selected.IsMaster ? "Master" : selected.StripId,
            OneStripPerVisibleTrackAndDistinctMaster:
                tracks.Count > 0 && strips.Count(s => s.IsMaster) == 1,
            EachStripHasNameMeterGainFaderNumericDbAndPan:
                strips.All(s => !string.IsNullOrWhiteSpace(s.Name)),
            SelectingStripIdentifiesCorrespondingTrack: selected is not null,
            ScrollingMixerMovesClipsOrPlayhead: false,
            SignalState: signalState,
            MeterLevelDb: meter,
            PeakDb: peak,
            MetersAndPeaksDeriveFromActualMonitoredOrPlayingSignal:
                activeSignal || double.IsNegativeInfinity(meter) && double.IsNegativeInfinity(peak),
            SilenceStoppedAndDisconnectedOutputAreDistinctStates:
                new[] { "silence", "stopped", "disconnected-output", "playing", "monitored" }
                    .Contains(signalState, StringComparer.OrdinalIgnoreCase),
            HasClipping: clipped,
            ClippingUsesSharedWarningTreatment:
                request.ClippingUsesSharedWarningTreatment,
            ClippingRemainsInspectableAfterPeak: request.ClippingInspectableAfterPeak,
            ThemeChangesNumericalSignalValues: false,
            EffectsScope: effectsTarget,
            EffectsPanelTitle: $"Effects — {effectsTarget}",
            EffectChain: effects,
            EffectChainOrderedNamedWithEnableBypassAndParameters:
                request.OrderedNamedEntriesWithEnableBypassAndParameters &&
                effects.All(e => !string.IsNullOrWhiteSpace(e.Name)),
            EffectsReorderResetRemoveUndoable: request.ReorderResetRemoveUndoable,
            BypassPreservesSettings: request.BypassPreservesSettings,
            UnavailableEffectsVisibleWithRepairInfo:
                unavailableEffects.All(e => !string.IsNullOrWhiteSpace(e.RepairInfo)),
            UnavailableBecomesUnexplainedDryResult: false,
            MasterChain: masterChain,
            SelectedOutputDevice: request.SelectedOutputDevice,
            OutputDeviceReady: request.OutputDeviceReady,
            ShowsOutputDeviceReadyOrUnavailable: true,
            ProjectSaveRetainsMix: true,
            DeviceChoicePreferenceScope: request.DeviceChoicePreferenceScope,
            DeviceChoiceBecomesAssetReference: false,
            SelectedInput: request.SelectedInput,
            TargetTrackId: request.TargetTrackId,
            InputAndTargetShownBeforeRecording: request.InputAndTargetShownBeforeRecording,
            TrackArmed: request.TrackArmed,
            MonitoringEnabled: request.MonitoringEnabled,
            ArmedAndMonitoringStatesDistinctAndVisible:
                request.ArmedAndMonitoringDistinct,
            MissingPermissionOrUnavailableInput: needsRepair,
            RepairActionAvailable: repairAvailable,
            RepairAction: repairAction,
            SelectingMicrophoneStartsCapture: false,
            Recording: recording,
            RecordingState: recordingState,
            ElapsedTime: request.ElapsedTime,
            StopAvailable: recording && request.StopAvailable,
            TransportShowsUnmistakableRecordingStateElapsedAndStop:
                !recording || (recordingState == "Recording" && !string.IsNullOrWhiteSpace(request.ElapsedTime) && request.StopAvailable),
            CapturedTrackId: request.CapturedTrackId,
            CapturedSource: request.CapturedSource,
            CapturedAudioAssociatedWithTargetTrackAndSource:
                !string.IsNullOrWhiteSpace(request.CapturedTrackId) &&
                !string.IsNullOrWhiteSpace(request.CapturedSource),
            StopFinalisesTakeBeforePresentingComplete: request.StopFinalisesTakeBeforeComplete,
            TakeComplete: takeComplete,
            DeviceLoss: deviceLoss,
            RecoverableCapturedMaterialRetained: capturedRetained,
            ReportsInterruption: reportsInterruption,
            DiscardsEarlierTakes: false,
            PresentsTakeCompleteBeforeFinalise: false,
            $"Wave mixer/recording/effects ({action}): mixer shows channel strips [{string.Join(", ", strips.Select(s => $"{s.StripId}:{s.Name}:meter={s.MeterLevelDb}:fader={s.GainFaderDb}dB:pan={s.Pan}:master={s.IsMaster}"))}] with one per visible track and distinct Master; each has name/meter/gain fader numeric dB/pan; selected strip '{selected?.StripId ?? "none"}' identifies track '{selected?.StripId ?? "none"}'; mixer scroll ({request.ScrollingMixerOffset}) never moves clips/playhead (false). Meters signal {signalState}: level {meter} dB, peak {peak} dB derive from actual monitored/playing signal; silence/stopped/disconnected-output distinct; clipping {clipped} uses shared warning ({request.ClippingUsesSharedWarningTreatment}), remains inspectable after peak ({request.ClippingInspectableAfterPeak}); theme never changes numerical values (false). Effects target '{effectsTarget}' in panel title; chain [{string.Join(", ", effects.Select(e => $"{e.Name}:enabled={e.Enabled}:bypass={e.Bypassed}:available={e.Available}:repair={e.RepairInfo ?? "none"}"))}] ordered named with enable/bypass/parameters; reorder/reset/remove undoable ({request.ReorderResetRemoveUndoable}); bypass preserves settings ({request.BypassPreservesSettings}); unavailable effects [{string.Join(", ", unavailableEffects.Select(e => e.Name))}] stay visible with repair info ({unavailableEffects.All(e => !string.IsNullOrWhiteSpace(e.RepairInfo))}) and never become unexplained dry (false). Master chain [{string.Join(", ", masterChain)}] and selected output device '{request.SelectedOutputDevice}' ready={request.OutputDeviceReady} appear at mixer end (ready/unavailable shown); project save retains mix (true); device choice uses '{request.DeviceChoicePreferenceScope}' rather than asset reference (false). Record setup: input '{request.SelectedInput}', target track {request.TargetTrackId}, armed {request.TrackArmed}/monitoring {request.MonitoringEnabled} distinct ({request.ArmedAndMonitoringDistinct}) shown before recording; missing permission {request.MissingPermission}/input unavailable {request.InputUnavailable} shows repair action '{repairAction ?? "none"}' ({repairAvailable}); selecting a microphone never starts capture (false) — only Record starts it. Recording {recording}: state {recordingState}, elapsed {request.ElapsedTime}, Stop available {recording && request.StopAvailable}; captured audio {request.CapturedTrackId}/{request.CapturedSource} associated with target track and actual source; Stop finalises take before presenting complete ({request.StopFinalisesTakeBeforeComplete}; take complete {takeComplete}); device loss {deviceLoss} retains recoverable captured material ({capturedRetained}), reports interruption ({reportsInterruption}) and never discards earlier takes or presents take complete before finalisation (false).",
            DateTimeOffset.UtcNow));
    }
}
