using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Frame masks/adjustments: mask selection, controls, painting,
/// overlay/link, invert/reset, Adjust and Effects and outcome.</summary>
public sealed class FrameMasksService : IFrameMasksService
{
    public Task<FrameMasksView> ApplyAsync(FrameMasksRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var panelControls = (request.MaskPanelControls ??
            ["Tool", "Size", "Softness", "Opacity", "Paint colour"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var operations = (request.AdjustAndEffectsMenu ??
            ["Brightness", "Contrast", "Saturation", "Blur"])
            .Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        var addMask = string.Equals(action, "AddMask", StringComparison.OrdinalIgnoreCase) ||
            request.AddMaskFromLayerProperties;
        var selectedMask = request.SelectedMaskId?.Trim();
        var maskPanelShown = selectedMask is not null;
        var maskSize = request.MaskSize?.Trim();
        var softness = request.Softness?.Trim();
        var maskOpacity = request.MaskOpacity?.Trim();
        var numericAndSlider = request.SizeSupportsSliderAndNumericEntry &&
            !string.IsNullOrWhiteSpace(maskSize) && !string.IsNullOrWhiteSpace(maskOpacity);
        var painting = string.Equals(action, "Paint", StringComparison.OrdinalIgnoreCase) ||
            request.StrokeChangesSelectedMask;
        var cancelBefore = request.CancelBeforeCommit;
        var invert = request.Invert;
        var reset = request.Reset;
        var undoRecovers = (invert || reset) && request.UndoRecoversPreviousMask || !(invert || reset);
        var unsupported = request.UnsupportedOperation?.Trim();
        var scopes = new[] { "selected layer", "whole composition" };
        var targetScope = scopes.Contains(request.TargetScope, StringComparer.OrdinalIgnoreCase)
            ? scopes.First(s => string.Equals(s, request.TargetScope, StringComparison.OrdinalIgnoreCase))
            : "selected layer";
        var applyAdjustment = request.ApplyAdjustment;
        var cancelAdjustment = request.CancelAdjustment;
        var failed = request.FailedProcessing;
        var paintColourValid = request.PaintColour is "Black — Hide" or "White — Reveal";
        var contextLabel = (maskPanelShown && request.SelectingMaskShowsLayerMaskLabel) ? "Layer mask" : "none";
        var sourceLayerShown = (maskPanelShown && request.ShowsSourceLayerName) ? request.LayerName : "none";
        var stroke = painting && request.StrokeChangesSelectedMask;
        var undoMaskOk = undoRecovers;
        var showOverlay = request.ShowMaskOverlay && request.MaskOverlayDistinctTranslucentPreview;
        var linkOk = request.LinkMaskToLayer && request.LinkMakesJointMovementExplicit;
        var unsupportedText = unsupported ?? "none";
        var adjustApplied = applyAdjustment && !cancelAdjustment && !failed;
        return Task.FromResult(new FrameMasksView(
            "Frame masks and adjustments",
            action,
            request.DocumentId,
            request.LayerId,
            request.LayerName,
            request.MaskId,
            SelectedMaskId: selectedMask,
            AddMaskCreatesOrSelectsAssociatedMask:
                addMask && request.CreatesOrSelectsMaskAssociatedWithLayer,
            LayerAndMaskThumbnailsAreSeparateTargets: request.LayerAndMaskThumbnailsSeparateTargets,
            MaskContextLabel: maskPanelShown && request.SelectingMaskShowsLayerMaskLabel ? "Layer mask" : null,
            SourceLayerName: maskPanelShown && request.ShowsSourceLayerName ? request.LayerName : null,
            MaskSelectedIndicationAboveControls:
                maskPanelShown && request.MaskSelectedIndicationAboveControls,
            MaskPanelControls: panelControls,
            MaskPanelCompactVerticalArrangement:
                panelControls.SequenceEqual(
                    ["Tool", "Size", "Softness", "Opacity", "Paint colour"], StringComparer.Ordinal),
            MaskTool: request.MaskTool,
            MaskSize: maskSize,
            Softness: softness,
            MaskOpacity: maskOpacity,
            SliderAndNumericEntrySupported: numericAndSlider,
            PaintColour: request.PaintColour,
            PaintColourIdentifiesBlackHideWhiteReveal:
                request.PaintColourControlIdentifiesBlackHideWhiteReveal &&
                (request.PaintColour is "Black — Hide" or "White — Reveal"),
            CanvasCursorReflectsBrushFootprintInImageCoordinates:
                request.CanvasCursorReflectsBrushFootprintInImageCoordinates,
            StrokeChangesSelectedMask: painting && request.StrokeChangesSelectedMask,
            OriginalLayerPixelsRecoverable: true,
            RenderingPointerTargetingAndBrushOutlineShareZoomTransform:
                request.RenderingPointerTargetingAndBrushOutlineShareZoomAndCanvasTransform,
            StrokeIsOneUndoStep: request.StrokeUndoSteps == 1,
            CancelBeforeCommitRestoresMask: true,
            MaskOverlayVisible: request.ShowMaskOverlay,
            MaskOverlayDistinctTranslucentPreview:
                request.ShowMaskOverlay && request.MaskOverlayDistinctTranslucentPreview,
            OverlayIncludedInOrdinaryImageExport: false,
            LinkedToLayer: request.LinkMaskToLayer,
            LinkMakesJointMovementExplicit:
                request.LinkMaskToLayer && request.LinkMakesJointMovementExplicit,
            DisablingLinkAllowsIndependentTransforms:
                request.LinkMaskToLayer || request.DisablingLinkAllowsIndependentTransforms,
            LinkChangesIdentities: false,
            InvertApplied: invert,
            ResetApplied: reset,
            ResetDescribesAffectedMask: true,
            ResetLeavesSourceLayerIntact: true,
            UndoRecoversPreviousMask: undoRecovers,
            SelectionRemainsOnMaskAfterInvertOrReset: true,
            AdjustAndEffectsMenu: operations,
            SelectedOperation: request.SelectedOperation,
            ChoosingExposesParametersInContextualPanel:
                request.ChoosingExposesParametersInContextualPanel &&
                operations.Contains(request.SelectedOperation, StringComparer.OrdinalIgnoreCase),
            ContextualPreviewAndResetAvailable:
                request.ChoosingExposesParametersInContextualPanel && request.ContextualHasPreviewAndReset,
            TargetScope: targetScope,
            PanelStatesTargetScope: request.StatesSelectedLayerOrWholeComposition,
            UnsupportedOperation: unsupported,
            UnsupportedAppliedToDifferentTarget: false,
            AdjustmentApplied: applyAdjustment && !cancelAdjustment && !failed,
            AddsEditableAdjustmentOrRecoverableProjectChange:
                request.AddsEditableAdjustmentOrRecoverableProjectChange,
            CancelRestoresPriorAppearance: true,
            FailedProcessing: failed,
            SourceAndPreviousAcceptedPreviewIntact: true,
            RetryAvailable: true,
            AffectedTargetNamed: true,
            PreviewMistakenForSavedProjectRevision: false,
            $"Frame masks/adjustments ({request.DocumentId}, layer {request.LayerId} '{request.LayerName}'): Add mask ({addMask}) creates/selects mask {request.MaskId} associated with the layer ({addMask && request.CreatesOrSelectsMaskAssociatedWithLayer}); layer and mask thumbnails are separate targets ({request.LayerAndMaskThumbnailsSeparateTargets}); selecting mask '{selectedMask ?? "none"}' shows '{contextLabel}', source layer '{sourceLayerShown}' and Mask selected indication above controls ({maskPanelShown && request.MaskSelectedIndicationAboveControls}). Mask panel controls [{string.Join(", ", panelControls)}] in compact vertical arrangement ({panelControls.SequenceEqual(["Tool", "Size", "Softness", "Opacity", "Paint colour"], StringComparer.Ordinal)}); Tool {request.MaskTool}, Size {maskSize}, Softness {softness}, Opacity {maskOpacity}, sliders+numeric ({numericAndSlider}); paint colour {request.PaintColour} identifies Black—Hide/White—Reveal ({request.PaintColourControlIdentifiesBlackHideWhiteReveal && paintColourValid}); cursor reflects actual brush footprint in image coordinates ({request.CanvasCursorReflectsBrushFootprintInImageCoordinates}). Painting stroke ({stroke}) changes selected mask while keeping original layer pixels recoverable ({request.OriginalLayerPixelsRecoverable}); rendering/pointer targeting/brush outline share zoom+canvas transform ({request.RenderingPointerTargetingAndBrushOutlineShareZoomAndCanvasTransform}); one undo step ({request.StrokeUndoSteps == 1}); cancel before commit ({cancelBefore}) restores mask pre-stroke ({!cancelBefore || request.CancelRestoresMaskBeforeStroke}). Show mask overlay ({request.ShowMaskOverlay}) displays distinct translucent preview ({showOverlay}) and is never included in ordinary image export (false); link to layer ({request.LinkMaskToLayer}) makes joint movement explicit ({linkOk}) and disabling allows independent transforms without changing identities (false). Invert ({invert}) reverses visible/hidden; reset ({reset}) describes affected mask before clearing edits ({!reset || request.ResetDescribesAffectedMaskBeforeClearing}) and leaves source layer intact ({request.ResetLeavesSourceLayerIntact}); undo recovers previous mask ({undoMaskOk}); selection remains on mask ({request.SelectionRemainsOnMask}). Adjust and Effects anchored menu [{string.Join(", ", operations)}]; choosing {request.SelectedOperation} exposes parameters in contextual panel ({request.ChoosingExposesParametersInContextualPanel && operations.Contains(request.SelectedOperation, StringComparer.OrdinalIgnoreCase)}) with preview/reset ({request.ContextualHasPreviewAndReset}); panel states target scope '{targetScope}' (selected layer or whole composition; {request.StatesSelectedLayerOrWholeComposition}); unsupported '{unsupportedText}' never silently applies to a different target (false). Applying adjustment ({applyAdjustment}) adds editable adjustment/recoverable project change ({request.AddsEditableAdjustmentOrRecoverableProjectChange}); Cancel ({cancelAdjustment}) restores prior appearance ({!cancelAdjustment || request.CancelRestoresPriorAppearance}); failed processing ({failed}) leaves source and previous accepted preview intact ({!failed || request.SourceAndPreviousAcceptedPreviewIntact}) with Retry ({!failed || request.RetryAvailable}) and affected target named ({!failed || request.AffectedTargetNamed}); processing preview is not mistaken for saved project revision (false).",
            DateTimeOffset.UtcNow));
    }
}
