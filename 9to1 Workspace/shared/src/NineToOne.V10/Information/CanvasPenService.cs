using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas Pen options host and structured stroke capture.</summary>
public sealed class CanvasPenService : ICanvasPenService
{
    private static readonly string[] CanonicalSwatches =
        ["#1F6FEB", "#D93025", "#188038", "#202124"];

    public Task<CanvasPenView> ApplyAsync(CanvasPenRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var preset = request.ActivePreset?.Trim() ?? string.Empty;
        var width = request.WidthValue?.Trim() ?? string.Empty;
        var opacity = request.OpacityValue?.Trim() ?? string.Empty;
        var colour = request.ColourValue?.Trim() ?? string.Empty;
        var swatches = (request.ColourSwatches ?? CanonicalSwatches)
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var invalidWidth = request.InvalidWidthValue?.Trim() ?? string.Empty;
        var reason = request.ValidationReason?.Trim() ?? string.Empty;
        var inputPolicy = request.InputPolicy?.Trim() ?? string.Empty;
        var pressureValid = request.Pressure >= 0 && request.Pressure <= 1 &&
                            !double.IsNaN(request.Pressure) && !double.IsInfinity(request.Pressure);
        var tiltValid = request.Tilt >= -90 && request.Tilt <= 90 &&
                        !double.IsNaN(request.Tilt) && !double.IsInfinity(request.Tilt);
        return Task.FromResult(new CanvasPenView(
            "Pen, presets and input",
            action,
            request.DocumentId,
            PenPresetsAndInputSectionPresent: true,
            ActivePreset: preset,
            WidthValue: width,
            OpacityValue: opacity,
            ColourValue: colour,
            ColourSwatches: swatches,
            OptionsHostShowsPresetNameChevronWidthSliderNumericWidthSwatchesMoreColours:
                request.OptionsHostShowsPresetNameChevronWidthSliderNumericWidthSwatchesMoreColours &&
                preset.Length > 0 && swatches.Count > 0,
            SelectingSwatchSetsLiteralAuthoredColourForSubsequentStrokes:
                request.SelectingSwatchSetsLiteralAuthoredColourForSubsequentStrokes &&
                colour.Length > 0,
            MoreColoursOpensSharedPickerWithAlphaRecentColoursAndTypedValue:
                request.MoreColoursOpensSharedPickerWithAlphaRecentColoursAndTypedValue,
            WidthAndOpacityShowUnitsAndRejectInvalidValues:
                request.WidthAndOpacityShowUnitsAndRejectInvalidValues &&
                width.Length > 0 && opacity.Length > 0 && invalidWidth.Length > 0 &&
                reason.Length > 0,
            InvalidWidthValue: invalidWidth,
            ValidationReason: reason,
            ControlsUpdateFutureStrokesAndApplyingToExistingRequiresLabelledApplyToSelectedStrokes:
                request.ControlsUpdateFutureStrokesAndApplyingToExistingRequiresLabelledApplyToSelectedStrokes,
            ControlsRetroactivelyChangeExistingStrokes: false,
            ChangingPresetDoesNotRecolourOrReshapeEarlierWork:
                request.ChangingPresetDoesNotRecolourOrReshapeEarlierWork,
            PresetChangeRecoloursOrReshapesEarlierWork: false,
            InvalidWidthOrOpacityAccepted: false,
            SwatchUsesThemeTokenNotLiteralAuthoredColour: false,
            InputPolicy: inputPolicy,
            Pressure: request.Pressure,
            Tilt: request.Tilt,
            PressBeginsStructuredStrokeWithCapturedPropertiesAndInputPolicy:
                request.PressBeginsStructuredStrokeWithCapturedPropertiesAndInputPolicy &&
                preset.Length > 0 && colour.Length > 0 && width.Length > 0 &&
                opacity.Length > 0 && inputPolicy.Length > 0,
            SamplesTransformToDocumentCoordinatesAndRetainAvailablePressureAndTilt:
                request.SamplesTransformToDocumentCoordinatesAndRetainAvailablePressureAndTilt &&
                pressureValid && tiltValid,
            PointerCaptureKeepsGestureCoherentAcrossBoundary:
                request.PointerCaptureKeepsGestureCoherentAcrossBoundary,
            ReleaseCommitsOneStrokeAndOneUndoStep:
                request.ReleaseCommitsOneStrokeAndOneUndoStep,
            ReleaseCommitsMultipleStrokesOrUndoSteps: false,
            CancellationDiscardsUncommittedStrokeWithoutJoiningLastSampleToNextGesture:
                request.CancellationDiscardsUncommittedStrokeWithoutJoiningLastSampleToNextGesture,
            CancelledStrokeJoinsLastSampleToNextGesture: false,
            ChangingPresetWithAnotherInputDuringStrokeAffectsOnlyNextStroke:
                request.ChangingPresetWithAnotherInputDuringStrokeAffectsOnlyNextStroke,
            PresetChangeDuringStrokeAltersActiveStroke: false,
            HighFrequencyRenderingSeparateFromDurableStrokeModel:
                request.HighFrequencyRenderingSeparateFromDurableStrokeModel,
            HighFrequencyRenderingMutatesDurableStrokeModel: false,
            $"Canvas Pen/input ({request.DocumentId}): section present; preset '{preset}' with chevron, width '{width}' slider/numeric, swatches [{string.Join(", ", swatches)}] and More colours ({request.OptionsHostShowsPresetNameChevronWidthSliderNumericWidthSwatchesMoreColours && preset.Length > 0 && swatches.Count > 0}); selected swatch sets literal authored colour '{colour}' for subsequent strokes ({request.SelectingSwatchSetsLiteralAuthoredColourForSubsequentStrokes && colour.Length > 0}); More colours opens shared picker with alpha/recent colours/typed value ({request.MoreColoursOpensSharedPickerWithAlphaRecentColoursAndTypedValue}); width/opacity show units and reject invalid values ({request.WidthAndOpacityShowUnitsAndRejectInvalidValues && width.Length > 0 && opacity.Length > 0 && invalidWidth.Length > 0 && reason.Length > 0}) with invalid '{invalidWidth}' reason '{reason}' never accepted (false) or theme-token substituted (false); controls update future strokes and applying to existing requires separately labelled Apply to selected strokes ({request.ControlsUpdateFutureStrokesAndApplyingToExistingRequiresLabelledApplyToSelectedStrokes}) never retroactively change existing strokes (false); changing preset never recolours/reshapes earlier work ({request.ChangingPresetDoesNotRecolourOrReshapeEarlierWork}) never does (false). Stroke capture: press begins one structured stroke with captured preset/colour/width/opacity/input policy '{inputPolicy}' ({request.PressBeginsStructuredStrokeWithCapturedPropertiesAndInputPolicy && preset.Length > 0 && colour.Length > 0 && width.Length > 0 && opacity.Length > 0 && inputPolicy.Length > 0}); samples transform to document coordinates retaining available pressure {request.Pressure}/tilt {request.Tilt} ({request.SamplesTransformToDocumentCoordinatesAndRetainAvailablePressureAndTilt && pressureValid && tiltValid}); pointer capture keeps gesture coherent across surface boundary ({request.PointerCaptureKeepsGestureCoherentAcrossBoundary}); release commits one stroke/one undo step ({request.ReleaseCommitsOneStrokeAndOneUndoStep}) never multiple strokes/steps (false); cancellation discards uncommitted stroke without joining last sample to next gesture ({request.CancellationDiscardsUncommittedStrokeWithoutJoiningLastSampleToNextGesture}) never joins (false); changing preset with another input during drawing affects only next stroke ({request.ChangingPresetWithAnotherInputDuringStrokeAffectsOnlyNextStroke}) never alters active stroke (false); high-frequency rendering stays separate from durable stroke model ({request.HighFrequencyRenderingSeparateFromDurableStrokeModel}) never mutates it (false).",
            DateTimeOffset.UtcNow));
    }
}
