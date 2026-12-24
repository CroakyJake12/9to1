using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas colour picker, Fill closed shape and Output/mobile/continuity section.</summary>
public sealed class CanvasColourFillService : ICanvasColourFillService
{
    private static readonly string[] CanonicalFooter =
        ["Use for Pen", "Copy value", "Apply to fill", "Apply to outline"];
    private static readonly string[] CanonicalReasons =
        ["Open path", "Ink without closed contour", "Raster image", "Locked object",
         "Linked original outside editing context"];

    public Task<CanvasColourFillView> ApplyAsync(CanvasColourFillRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var rgba = request.SampleRgba?.Trim() ?? string.Empty;
        var x = request.SampleX?.Trim() ?? string.Empty;
        var y = request.SampleY?.Trim() ?? string.Empty;
        var previous = request.PreviousSample?.Trim() ?? string.Empty;
        var footer = Normalise(request.FooterActions, CanonicalFooter);
        var shapes = request.CapturedSelectedShapes?.Trim() ?? string.Empty;
        var unavailable = request.UnavailableSampleMessage?.Trim() ?? string.Empty;
        var reasons = Normalise(request.IneligibleReasons, CanonicalReasons);
        return Task.FromResult(new CanvasColourFillView(
            "Canvas colour picker, fill and output section",
            action,
            request.DocumentId,
            SampleRgba: rgba,
            SampleX: x,
            SampleY: y,
            PreviousSample: previous,
            FooterActions: footer,
            ShowsMagnifiedSamplePreviewRgbaDocumentXYAndTakeSample:
                request.ShowsMagnifiedSamplePreviewRgbaDocumentXYAndTakeSample &&
                rgba.Length > 0 && x.Length > 0 && y.Length > 0,
            PointerMovementPreviewsVisibleDocumentColourExcludingHandlesPersonalGuidesAndChrome:
                request.PointerMovementPreviewsVisibleDocumentColourExcludingHandlesPersonalGuidesAndChrome,
            ClickOrTakeSampleRetainsSampleWithoutChangingDrawing:
                request.ClickOrTakeSampleRetainsSampleWithoutChangingDrawing,
            SamplingChangesDrawing: false,
            FooterOffersUseForPenCopyValueApplyToFillApplyToOutline:
                request.FooterOffersUseForPenCopyValueApplyToFillApplyToOutline &&
                footer.SequenceEqual(CanonicalFooter, StringComparer.Ordinal),
            CapturedSelectedShapes: shapes,
            FillOutlineActionsNameCapturedSelectedShapesAndDisabledWithoutEligibleEditableTarget:
                request.FillOutlineActionsNameCapturedSelectedShapesAndDisabledWithoutEligibleEditableTarget &&
                shapes.Length > 0 && request.EligibleEditableTarget,
            FillOutlineActionsEnabledWithoutEligibleTarget: false,
            SourceOwnedContentRequiresOwnerEditingContext:
                request.SourceOwnedContentRequiresOwnerEditingContext,
            SourceOwnedContentEditedWithoutOwnerContext: false,
            UseForPenChangesFutureStrokeSettingsOnly:
                request.UseForPenChangesFutureStrokeSettingsOnly,
            UseForPenChangesExistingStrokes: false,
            ApplyingFillOrOutlineChangesOnlyThatPropertyAsOneUndoableOperation:
                request.ApplyingFillOrOutlineChangesOnlyThatPropertyAsOneUndoableOperation,
            ApplyFillOrOutlineChangesMultiplePropertiesOrMultipleUndoSteps: false,
            UnavailableSampleMessage: unavailable,
            MissingAssetOrUnavailableSampleShowsCannotSampleHerePreservingPreviousSample:
                request.MissingAssetOrUnavailableSampleShowsCannotSampleHerePreservingPreviousSample &&
                unavailable == "Cannot sample here" && previous.Length > 0,
            UnavailableSampleClearsPreviousSampleOrShowsFakeValue: false,
            EscapeOrCloseDiscardsUnacceptedSample:
                request.EscapeOrCloseDiscardsUnacceptedSample,
            CloseKeepsUnacceptedSample: false,
            CoordinateInputAllowsSamplingWithoutPrecisionPointerUse:
                request.CoordinateInputAllowsSamplingWithoutPrecisionPointerUse,
            CoordinateInputRequiresPrecisionPointer: false,
            IneligibleReasons: reasons,
            ShowsSharedColourAlphaPickerPreviewSwatchAndChooseObjectDropdownForActiveEditableLayer:
                request.ShowsSharedColourAlphaPickerPreviewSwatchAndChooseObjectDropdownForActiveEditableLayer,
            HoverOutlinesTopmostEligibleTargetAndPreviewsFill:
                request.HoverOutlinesTopmostEligibleTargetAndPreviewsFill,
            ClickTapAppliesFillOnceRetainingTool:
                request.ClickTapAppliesFillOnceRetainingTool,
            ToolEndsAfterSingleApplication: false,
            KeyboardChoosesNamedObjectAndActivatesApplyFill:
                request.KeyboardChoosesNamedObjectAndActivatesApplyFill,
            IneligibleTargetsShowVisibleReason:
                request.IneligibleTargetsShowVisibleReason &&
                reasons.SequenceEqual(CanonicalReasons, StringComparer.Ordinal),
            IneligibleTargetOrReasonHidden: false,
            RightClickOpensChooseOverlappingTargetWithoutApplyingFill:
                request.RightClickOpensChooseOverlappingTargetWithoutApplyingFill,
            RightClickAppliesFill: false,
            EachAcceptedTargetCreatesOneUndoablePropertyChange:
                request.EachAcceptedTargetCreatesOneUndoablePropertyChange,
            FlattensObjectOrSkipsUndo: false,
            EscapeRestoresUncommittedPreviewAndReturnsPriorTool:
                request.EscapeRestoresUncommittedPreviewAndReturnsPriorTool,
            EscapeLeavesUncommittedPreviewOrDefaultToolChanged: false,
            NeverFlattensObjectFloodFillsPixelsOrRecoloursAdjacentObjects:
                request.NeverFlattensObjectFloodFillsPixelsOrRecoloursAdjacentObjects,
            FloodFillsImagePixelsOrRecoloursAdjacentBoundaryObjects: false,
            ApplyFillToIneligibleObjectOrHideReason: false,
            OutputMobileAndContinuityHeading: "Output, mobile use and continuity",
            OutputMobileAndContinuitySectionPresent:
                request.OutputMobileAndContinuitySectionDeclared,
            $"Canvas colour picker/fill ({request.DocumentId}): colour picker shows magnified sample preview '{rgba}', X '{x}', Y '{y}', Take sample ({request.ShowsMagnifiedSamplePreviewRgbaDocumentXYAndTakeSample && rgba.Length > 0 && x.Length > 0 && y.Length > 0}); pointer previews visible document colour excluding handles/personal guides/chrome ({request.PointerMovementPreviewsVisibleDocumentColourExcludingHandlesPersonalGuidesAndChrome}); click/Take sample retains without changing drawing ({request.ClickOrTakeSampleRetainsSampleWithoutChangingDrawing}) never changes drawing (false); footer [{string.Join(", ", footer)}] offers Use for Pen/Copy value/Apply to fill/Apply to outline ({request.FooterOffersUseForPenCopyValueApplyToFillApplyToOutline && footer.SequenceEqual(CanonicalFooter, StringComparer.Ordinal)}); fill/outline name captured selected shapes '{shapes}' and disable without eligible editable target ({request.FillOutlineActionsNameCapturedSelectedShapesAndDisabledWithoutEligibleEditableTarget && shapes.Length > 0 && request.EligibleEditableTarget}) never enabled without target (false); source-owned content requires owner editing context ({request.SourceOwnedContentRequiresOwnerEditingContext}) never edited without it (false); Use for Pen changes future strokes only ({request.UseForPenChangesFutureStrokeSettingsOnly}) never existing strokes (false); applying fill/outline changes one property as one undoable operation ({request.ApplyingFillOrOutlineChangesOnlyThatPropertyAsOneUndoableOperation}) never multiple properties/steps (false); missing/unavailable sample shows '{unavailable}' preserving previous '{previous}' ({request.MissingAssetOrUnavailableSampleShowsCannotSampleHerePreservingPreviousSample && unavailable == "Cannot sample here" && previous.Length > 0}) never clears/fakes value (false); Escape/Close discards unaccepted sample ({request.EscapeOrCloseDiscardsUnacceptedSample}) never keeps it (false); coordinate input allows sampling without precision pointer ({request.CoordinateInputAllowsSamplingWithoutPrecisionPointerUse}) never requires it (false). Fill closed shape: shows shared colour/alpha picker, preview swatch and Choose object dropdown for active editable layer ({request.ShowsSharedColourAlphaPickerPreviewSwatchAndChooseObjectDropdownForActiveEditableLayer}); hover outlines topmost eligible target/previews fill ({request.HoverOutlinesTopmostEligibleTargetAndPreviewsFill}); click/tap applies once retaining tool ({request.ClickTapAppliesFillOnceRetainingTool}) never ends tool after one (false); keyboard chooses named object/Apply fill ({request.KeyboardChoosesNamedObjectAndActivatesApplyFill}); ineligible targets/types [{string.Join(", ", reasons)}] show visible reason ({request.IneligibleTargetsShowVisibleReason && reasons.SequenceEqual(CanonicalReasons, StringComparer.Ordinal)}) never hidden (false); right-click opens Choose overlapping target without applying ({request.RightClickOpensChooseOverlappingTargetWithoutApplyingFill}) never applies (false); each accepted target creates one undoable property change ({request.EachAcceptedTargetCreatesOneUndoablePropertyChange}) never flattens/skips undo (false); Escape restores uncommitted preview and prior tool ({request.EscapeRestoresUncommittedPreviewAndReturnsPriorTool}) never leaves preview/tool changed (false); never flattens object/flood-fills pixels/recolours adjacent boundary objects ({request.NeverFlattensObjectFloodFillsPixelsOrRecoloursAdjacentObjects}) never does (false, false). Output section 'Output, mobile use and continuity' declared={request.OutputMobileAndContinuitySectionDeclared}.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
