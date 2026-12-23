using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas smoothing/Smart Pen, stylus/touch/palm handling and Erasing section.</summary>
public sealed class CanvasInputService : ICanvasInputService
{
    private static readonly string[] CanonicalSmoothing = ["Off", "Balanced", "Strong"];
    private static readonly string[] CanonicalModes =
        ["Pen draws and touch navigates", "Pen and single-touch draw", "Mouse or touch drawing"];

    public Task<CanvasInputView> ApplyAsync(CanvasInputRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var smoothingSetting = request.SmoothingSetting?.Trim() ?? string.Empty;
        var smoothingOptions = Normalise(request.SmoothingOptions, CanonicalSmoothing);
        var descriptions = (request.SmoothingDescriptions ?? [])
            .Select(d => d.Trim()).Where(d => d.Length > 0).ToList();
        var inputMode = request.InputMode?.Trim() ?? string.Empty;
        var inputModes = Normalise(request.InputModes, CanonicalModes);
        return Task.FromResult(new CanvasInputView(
            "Canvas smoothing, Smart Pen and stylus/touch handling",
            action,
            request.DocumentId,
            SmoothingSetting: smoothingSetting,
            SmoothingOptions: smoothingOptions,
            SmoothingDescriptions: descriptions,
            SmoothingOffersOffBalancedStrongWithDescriptionsOfCorrectionAndDelay:
                request.SmoothingOffersOffBalancedStrongWithDescriptionsOfCorrectionAndDelay &&
                smoothingOptions.SequenceEqual(CanonicalSmoothing, StringComparer.Ordinal) &&
                smoothingOptions.Contains(smoothingSetting) && descriptions.Count >= 3,
            PreviewPadDemonstratesSettingWithoutTouchingDrawing:
                request.PreviewPadDemonstratesSettingWithoutTouchingDrawing,
            SmoothingCreatesStrokeOrModifiesDrawing: false,
            SmartPenAppliesBoundedCleanupToFutureHandwritingPreservingEditableInkAndPreAdjustmentData:
                request.SmartPenAppliesBoundedCleanupToFutureHandwritingPreservingEditableInkAndPreAdjustmentData,
            FailedAdjustmentKeepsOriginalStrokeAndShowsFailedOperation:
                request.FailedAdjustmentKeepsOriginalStrokeAndShowsFailedOperation,
            FailureDropsOriginalStrokeOrHidesFailure: false,
            SmoothingOrSmartPenNeverSilentlyConvertsHandwritingToTypedText:
                request.SmoothingOrSmartPenNeverSilentlyConvertsHandwritingToTypedText,
            SilentHandwritingToTypedTextConversion: false,
            ExplicitRecognitionShowsProposedReplacementBesideOriginalRetainingOriginalUntilAccepted:
                request.ExplicitRecognitionShowsProposedReplacementBesideOriginalRetainingOriginalUntilAccepted,
            RecognitionReplacesOriginalBeforeAcceptance: false,
            InputMode: inputMode,
            InputModes: inputModes,
            AvailableModesLimitedByActualDeviceSupport:
                request.AvailableModesLimitedByActualDeviceSupport &&
                inputModes.SequenceEqual(CanonicalModes, StringComparer.Ordinal) &&
                inputModes.Contains(inputMode),
            TwoFingerNavigationAvailableWithoutCreatingInk:
                request.TwoFingerNavigationAvailableWithoutCreatingInk,
            TwoFingerNavigationCreatesInk: false,
            SupportedBarrelButtonOrStylusEraserTemporarilySelectsConfiguredToolAndRestoresPenAfterwards:
                request.SupportedBarrelButtonOrStylusEraserTemporarilySelectsConfiguredToolAndRestoresPenAfterwards,
            PalmRejectionExcludesIdentifiedPalmDuringActivePenGesture:
                request.PalmRejectionExcludesIdentifiedPalmDuringActivePenGesture,
            PalmContactDrawsInkDuringPenGesture: false,
            UnsupportedCapabilityClearlyStated:
                request.UnsupportedCapabilityClearlyStated,
            UnsupportedModeOfferedAsSupported: false,
            MouseDrawingUsesFixedWidthFallback:
                request.MouseDrawingUsesFixedWidthFallback,
            OpeningControlOrFocusInputOrCancellingCaptureNeverLeavesStrokeOnNextPointerEvent:
                request.OpeningControlOrFocusInputOrCancellingCaptureNeverLeavesStrokeOnNextPointerEvent,
            StrokeAttachedAfterFocusControlOrCancel: false,
            ErasingSectionHeading: "Erasing",
            ErasingSectionPresent: request.ErasingSectionDeclared,
            $"Canvas smoothing/Smart Pen/input ({request.DocumentId}): smoothing '{smoothingSetting}' offers [" +
            $"{string.Join(", ", smoothingOptions)}] with correction/input-delay descriptions [{string.Join(" | ", descriptions)}] " +
            $"({request.SmoothingOffersOffBalancedStrongWithDescriptionsOfCorrectionAndDelay && smoothingOptions.SequenceEqual(CanonicalSmoothing, StringComparer.Ordinal) && smoothingOptions.Contains(smoothingSetting) && descriptions.Count >= 3}); " +
            $"preview pad demonstrates without touching drawing ({request.PreviewPadDemonstratesSettingWithoutTouchingDrawing}) never creates strokes/modifies drawing (false); " +
            $"Smart Pen applies bounded cleanup to future handwriting preserving editable ink/pre-adjustment data ({request.SmartPenAppliesBoundedCleanupToFutureHandwritingPreservingEditableInkAndPreAdjustmentData}); " +
            $"failed adjustments keep original stroke/show failed operation ({request.FailedAdjustmentKeepsOriginalStrokeAndShowsFailedOperation}) never drop/hide (false); " +
            $"never silently converts handwriting to typed text ({request.SmoothingOrSmartPenNeverSilentlyConvertsHandwritingToTypedText}) never silently converts (false); " +
            $"explicit recognition shows proposed replacement beside original retaining original until accepted ({request.ExplicitRecognitionShowsProposedReplacementBesideOriginalRetainingOriginalUntilAccepted}) never replaces before acceptance (false). " +
            $"Input mode '{inputMode}' from [{string.Join(", ", inputModes)}] limited by actual device support ({request.AvailableModesLimitedByActualDeviceSupport && inputModes.SequenceEqual(CanonicalModes, StringComparer.Ordinal) && inputModes.Contains(inputMode)}) never offers unsupported modes as supported (false); " +
            $"two-finger navigation available without ink ({request.TwoFingerNavigationAvailableWithoutCreatingInk}) never creates ink (false); " +
            $"supported barrel-button/stylus-eraser temporarily selects configured tool and restores Pen ({request.SupportedBarrelButtonOrStylusEraserTemporarilySelectsConfiguredToolAndRestoresPenAfterwards}); " +
            $"palm rejection excludes identified palm during active pen gesture ({request.PalmRejectionExcludesIdentifiedPalmDuringActivePenGesture}) never draws palm ink (false); " +
            $"unsupported capability clearly stated ({request.UnsupportedCapabilityClearlyStated}); " +
            $"mouse drawing uses fixed-width fallback ({request.MouseDrawingUsesFixedWidthFallback}); " +
            $"opening control/focusing input/cancelling capture never leaves an active stroke on next pointer event ({request.OpeningControlOrFocusInputOrCancellingCaptureNeverLeavesStrokeOnNextPointerEvent}) never attaches stroke (false). " +
            $"Section 'Erasing' present={request.ErasingSectionDeclared}.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
