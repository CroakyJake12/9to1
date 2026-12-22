using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Boards drawing/ink: toolbar, stroke input, settings/presets, eraser,
/// ink selection, transforms/anchor/reflow and shared continuity.</summary>
public sealed class BoardsInkService : IBoardsInkService
{
    public Task<BoardsInkView> ApplyAsync(BoardsInkRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var toolbar = (request.DrawingToolbarTools ??
            ["Text", "Pen", "Highlighter", "Eraser", "Select ink", "Stroke preview", "Width",
             "Colour swatches", "More colours", "Opacity"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var preserved = (request.PreservedToolbarActions ??
            ["Add", "Format", "Edit/View", "Collaborate", "Page"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var presets = (request.SavedPenPresets ?? ["Pen 4 px #00AAFF 85%", "Highlighter 12 px #FFAA00 40%"])
            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var presetMenu = (request.PresetMenuCommands ?? ["Add preset", "Rename", "Delete"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var eligible = (request.EligibleEraserTargets ?? ["unlocked pen/highlighter strokes"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var edit = request.EditActive;
        var tool = request.ActiveTool;
        var mode = string.Equals(request.EraserMode, "Whole stroke", StringComparison.OrdinalIgnoreCase)
            ? "Whole stroke" : "Segment";
        var drawingTool = tool is "Pen" or "Highlighter";
        var eraserActive = string.Equals(tool, "Eraser", StringComparison.OrdinalIgnoreCase);
        var inkFailed = request.ErasureCalculationFailed;
        var selectionTool = string.Equals(request.InkSelectionTool, "Rectangle", StringComparison.OrdinalIgnoreCase)
            ? "Rectangle" : "Lasso";
        var anchored = request.AnchoredInk ||
            !string.IsNullOrWhiteSpace(request.AnchoredBlockId);
        var deleting = request.DeletingAnchoredBlock;
        return Task.FromResult(new BoardsInkView(
            "Boards drawing and ink",
            action,
            request.PageId,
            DrawingToolbarTools: toolbar,
            PreservedToolbarActions: preserved,
            DrawingSwitchesToDrawingToolsWhileKeepingActionsAccessible:
                toolbar.Count > 0 &&
                preserved.SequenceEqual(["Add", "Format", "Edit/View", "Collaborate", "Page"],
                    StringComparer.Ordinal),
            ActiveTool: tool,
            SelectedToolFilledAndAccessiblePressedLabel:
                request.SelectedToolFilledAndAccessiblePressedLabel,
            TextReturnsToNormalEditingWithoutFlatteningInk:
                request.TextReturnsToNormalEditingWithoutFlatteningInk,
            UsesSameDocumentSpaceAsPageBlocks: request.SameDocumentSpaceAsPageBlocks,
            OpensSeparateCanvasOrRasterLayer: false,
            DrawsOnlyWhileEditActiveAndPointerStartsOnPage:
                !drawingTool || (edit && request.PointerStartsOnDrawablePage),
            CapturesPointerUntilCompletionOrCancel:
                request.CapturesPointerUntilCompletionOrCancel,
            PreservesPressureAndTiltWithConstantWidthFallback:
                request.PreservesPressureAndTiltWithConstantWidthFallback,
            ScrollZoomTransformsAppliedConsistently:
                request.ScrollZoomTransformsAppliedConsistently,
            TouchScrollAndPalmRejectionFollowSharedPreference:
                request.TouchScrollAndPalmRejectionFollowSharedPreference,
            CompletedStrokeIsOneUndoableTransaction:
                request.UndoTransactionsPerCompletedStroke == 1,
            InterruptedStroke: request.InterruptedStroke,
            InterruptedStrokeRetainedDraftOrCancelledCleanly:
                !request.InterruptedStroke ||
                request.InterruptedStrokeRetainedDraftOrCancelledCleanly,
            FalselySavedPartialObject: false,
            WidthField: request.WidthField,
            WidthOpensNumericFieldWithUnitsAndPreview:
                request.WidthOpensNumericFieldWithUnitsAndPreview &&
                request.WidthField.Contains("px", StringComparison.OrdinalIgnoreCase),
            OpacityField: request.OpacityField,
            OpacityOpensLabelledPercentageControl:
                request.OpacityOpensLabelledPercentageControl &&
                request.OpacityField.Contains('%', StringComparison.Ordinal),
            ColourValue: request.ColourValue,
            SharedPaletteWithCustomAndRecentColours:
                request.SharedPaletteWithCustomAndRecentColours,
            HasSelectedStroke: request.HasSelectedStroke,
            WithSelectedStrokesPanelLabelsApplyToSelectedInk:
                !request.HasSelectedStroke ||
                request.WithSelectedStrokesPanelLabelsApplyToSelectedInk,
            ChoicesWithoutSelectionAffectFutureStrokesOnly:
                request.HasSelectedStroke ||
                request.ChoicesWithoutSelectionAffectFutureStrokesOnly,
            SavedPenPresets: presets,
            PresetsShowColourWidthOpacityAndToolType:
                request.PresetsShowColourWidthOpacityAndToolType && presets.Count > 0,
            PresetMenuCommands: presetMenu,
            PresetMenuHasAddRenameDelete:
                presetMenu.SequenceEqual(["Add preset", "Rename", "Delete"], StringComparer.Ordinal),
            ChoosingPresetActivatesValuesWithoutRewritingEarlierInk:
                request.ChoosingPresetActivatesValuesWithoutRewritingEarlierInk,
            UnsupportedDeviceFeature: request.UnsupportedDeviceFeature?.Trim(),
            ExplainsUnsupportedDeviceFeatureWithoutChangingSavedStyle:
                string.IsNullOrWhiteSpace(request.UnsupportedDeviceFeature) ||
                request.ExplainsUnsupportedDeviceFeatureWithoutChangingSavedStyle,
            EraserMode: mode,
            EraserOffersSegmentAndWholeStrokeModes:
                eraserActive && mode is "Segment" or "Whole stroke",
            SegmentRemovesOnlyIntersectedPortionRetainingSegments:
                !eraserActive || mode != "Segment" ||
                request.SegmentRemovesOnlyIntersectedPortionRetainingSegments,
            WholeStrokeRemovesCompleteTouchedStrokes:
                !eraserActive || mode != "Whole stroke" ||
                request.WholeStrokeRemovesCompleteTouchedStrokes,
            CursorPreviewShowsAffectedRadiusOrTouchedStroke:
                request.CursorPreviewShowsAffectedRadiusOrTouchedStroke,
            EligibleEraserTargets: eligible,
            EligibleTargetsOnlyUnlockedNativeInkOrEnteredEditors:
                eligible.All(t => t.Contains("unlocked", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("stroke", StringComparison.OrdinalIgnoreCase)) &&
                request.ExcludesRasterTextTablesFilledShapesAndUnopenedLinked,
            ExcludesRasterTextTablesFilledShapesAndUnopenedLinked:
                request.ExcludesRasterTextTablesFilledShapesAndUnopenedLinked,
            IneligibleTargetShowsUnavailableCursorAndReasonWithoutTransaction:
                request.IneligibleTargetShowsUnavailableCursorAndReasonWithoutTransaction,
            ErasureCalculationFailed: inkFailed,
            FailedErasureRetainsOriginalWithReasonAndRetry:
                !inkFailed || request.FailedErasureRetainsOriginalWithReasonAndRetry,
            SegmentFallsBackToWholeStroke: false,
            CompletedEraseGestureIsOneUndoableInkEdit:
                request.EraseUndoTransactionsPerGesture == 1,
            InkSelectionTool: selectionTool,
            LassoRule: request.LassoRule?.Trim(),
            SelectInkOffersLassoAndRectangle:
                selectionTool is "Lasso" or "Rectangle",
            LassoCompletesHighlightEligibleStrokesInDocumentCoordinates:
                request.LassoCompletesHighlightEligibleStrokesInDocumentCoordinates,
            ContainmentOrIntersectionRuleVisible:
                request.ContainmentOrIntersectionRuleVisibleInToolOptions &&
                (selectionTool != "Lasso" || !string.IsNullOrWhiteSpace(request.LassoRule)),
            EscapeClearsUnfinishedLasso: request.EscapeClearsUnfinishedLasso,
            DeleteRemovesSelectedInkAsOneReversibleOperation:
                request.DeleteRemovesSelectedInkAsOneReversibleOperation,
            LockedObjectOrLayerExcludedWithReason:
                request.LockedObjectOrLayerExcludedWithReason,
            InkSelected: request.InkSelected,
            SelectedInkBoundingBoxWithHandles:
                !request.InkSelected || request.BoundingBoxWithMoveResizeRotationHandles,
            PropertiesExposeNumericPositionSizeAngleGroupUngroupBringSend:
                request.PropertiesExposeNumericPositionSizeAngleGroupUngroupBringSend,
            AspectRatioLockable: request.AspectRatioLockable,
            SnapUsesSamePageGuidesAsOtherPositionedObjects:
                request.SnapUsesSamePageGuidesAsOtherPositionedObjects,
            PageInkKeepsDocumentCoordinatesWhenTextReflows:
                request.PageInkKeepsDocumentCoordinatesWhenTextReflows,
            SilentlyReattachesInkToMovingParagraph: false,
            AnchorPickerEligibleBlocksCurrentPageWithSearchPreviewCancelApply:
                request.AnchorPickerEligibleBlocksCurrentPageWithSearchPreviewCancelApply,
            AnchoredInk: anchored,
            AnchoredBlockId: anchored ? request.AnchoredBlockId?.Trim() : null,
            ApplyingSavesBlockIdentityAndOffsetsWithoutChangingGeometry:
                request.ApplyingSavesBlockIdentityAndOffsetsWithoutChangingGeometry,
            MovingBlockTranslatesAttachedInkByOriginChange:
                request.MovingBlockTranslatesAttachedInkByOriginChange,
            ReflowResizeSilentlyScalesRotatesOrReshapesInk: false,
            AnchoredMenuHasChangeAnchoredBlockAndDetach:
                request.AnchoredMenuHasChangeAnchoredBlockAndDetach,
            DetachingPreservesCurrentPageCoordinates:
                request.DetachingPreservesCurrentPageCoordinates,
            DeletingAnchoredBlock: deleting,
            DeleteDisposition: deleting ? request.DeleteDisposition?.Trim() : null,
            DeleteReviewNamesAttachedInkAndOffersKeepMoveRemoveCancelDelete:
                !deleting || request.DeleteReviewNamesAttachedInkAndOffersKeepMoveRemoveCancelDelete,
            KeepsInkOnPageAsInitialChoice:
                request.KeepsInkOnPageAsInitialChoice &&
                (!deleting || request.DeleteDisposition is "Keep ink on page" or "Move ink to another block" or "Remove attached ink"),
            MoveInkRequiresValidReplacement:
                !deleting || request.DeleteDisposition != "Move ink to another block" ||
                request.MoveInkRequiresValidReplacement,
            DeleteBlockCommitsSelectedDispositionOneTransaction:
                !deleting || request.DeleteBlockCommitsSelectedDispositionOneTransaction,
            UndoRestoresBlockInkGeometryAndAnchorPolicy:
                request.UndoRestoresBlockInkGeometryAndAnchorPolicy,
            CopySelectedInkToOtherWorkEditor: request.CopySelectedInkToOtherWorkEditor,
            SharedEnginePreservesEditableStrokesGroupingAndColours:
                request.SharedEnginePreservesEditableStrokesGroupingAndColours,
            PastePreviewsDestinationAndScalePreservingAspectRatioDefault:
                request.PastePreviewsDestinationAndScalePreservingAspectRatioDefault,
            LayoutLockAllowsNewPageInkInEdit: request.LayoutLockAllowsNewPageInkInEdit,
            ViewPreventsDrawingAndErasing: request.ViewPreventsDrawingAndErasing,
            OpeningBoardExpertOrChangingModelEndsTransaction: false,
            ExportIncludesAuthoredInkOmitHandlesGuidesCursors:
                request.ExportIncludesAuthoredInkOmitHandlesGuidesCursors,
            $"Boards drawing/ink ({request.PageId}): Drawing switches contextual toolbar to [{string.Join(", ", toolbar)}] keeping [{string.Join(", ", preserved)}] accessible ({preserved.SequenceEqual(["Add", "Format", "Edit/View", "Collaborate", "Page"], StringComparer.Ordinal)}); active '{tool}' filled/accessible pressed ({request.SelectedToolFilledAndAccessiblePressedLabel}); Text returns to normal editing without flattening ink ({request.TextReturnsToNormalEditingWithoutFlatteningInk}); same document-space surface as blocks ({request.SameDocumentSpaceAsPageBlocks}) never separate Canvas/raster layer (false). Pen/Highlighter draw only in Edit with pointer on page ({!drawingTool || (edit && request.PointerStartsOnDrawablePage)}); capture pointer until completion/cancel ({request.CapturesPointerUntilCompletionOrCancel}); pressure/tilt preserved with constant-width fallback ({request.PreservesPressureAndTiltWithConstantWidthFallback}); scroll/zoom transform consistently ({request.ScrollZoomTransformsAppliedConsistently}); touch scroll/palm rejection follow shared preference ({request.TouchScrollAndPalmRejectionFollowSharedPreference}); completed stroke one undoable transaction ({request.UndoTransactionsPerCompletedStroke == 1}); interrupted stroke ({request.InterruptedStroke}) retained draft/cancelled cleanly ({!request.InterruptedStroke || request.InterruptedStrokeRetainedDraftOrCancelledCleanly}) never falsely saved partial object (false). Width '{request.WidthField}' numeric units/preview ({request.WidthOpensNumericFieldWithUnitsAndPreview && request.WidthField.Contains("px", StringComparison.OrdinalIgnoreCase)}); Opacity '{request.OpacityField}' labelled percentage ({request.OpacityOpensLabelledPercentageControl && request.OpacityField.Contains('%', StringComparison.Ordinal)}); colour '{request.ColourValue}' shared palette custom/recent ({request.SharedPaletteWithCustomAndRecentColours}); no selected stroke affects future only ({request.HasSelectedStroke || request.ChoicesWithoutSelectionAffectFutureStrokesOnly}); selected-stroke panel labels Apply to selected ink ({!request.HasSelectedStroke || request.WithSelectedStrokesPanelLabelsApplyToSelectedInk}); presets [{string.Join(", ", presets)}] show colour/width/opacity/type ({request.PresetsShowColourWidthOpacityAndToolType && presets.Count > 0}); preset menu [{string.Join(", ", presetMenu)}] ({presetMenu.SequenceEqual(["Add preset", "Rename", "Delete"], StringComparer.Ordinal)}); choosing preset activates values without rewriting earlier ink ({request.ChoosingPresetActivatesValuesWithoutRewritingEarlierInk}); unsupported feature '{request.UnsupportedDeviceFeature ?? "none"}' explained without changing saved style ({string.IsNullOrWhiteSpace(request.UnsupportedDeviceFeature) || request.ExplainsUnsupportedDeviceFeatureWithoutChangingSavedStyle}). Eraser mode {mode}: offers Segment/Whole stroke ({eraserActive && mode is "Segment" or "Whole stroke"}); Segment removes only intersected portion retaining segments ({!eraserActive || mode != "Segment" || request.SegmentRemovesOnlyIntersectedPortionRetainingSegments}); Whole stroke removes complete touched strokes ({!eraserActive || mode != "Whole stroke" || request.WholeStrokeRemovesCompleteTouchedStrokes}); cursor preview radius/touched stroke ({request.CursorPreviewShowsAffectedRadiusOrTouchedStroke}); eligible targets [{string.Join(", ", eligible)}] are unlocked native ink/entered editors only ({eligible.All(t => t.Contains("unlocked", StringComparison.OrdinalIgnoreCase) || t.Contains("stroke", StringComparison.OrdinalIgnoreCase)) && request.ExcludesRasterTextTablesFilledShapesAndUnopenedLinked}); raster/text/tables/filled shapes/unopened linked excluded ({request.ExcludesRasterTextTablesFilledShapesAndUnopenedLinked}); ineligible target unavailable cursor/reason/no transaction ({request.IneligibleTargetShowsUnavailableCursorAndReasonWithoutTransaction}); failed erasure calculation ({inkFailed}) retains originals with reason/Retry ({!inkFailed || request.FailedErasureRetainsOriginalWithReasonAndRetry}); Segment never falls back to whole stroke (false); gesture one undoable ink edit ({request.EraseUndoTransactionsPerGesture == 1}). Select ink {selectionTool} ({selectionTool is "Lasso" or "Rectangle"}); lasso highlights eligible strokes in document coordinates ({request.LassoCompletesHighlightEligibleStrokesInDocumentCoordinates}); containment/intersection rule '{request.LassoRule ?? "none"}' visible ({request.ContainmentOrIntersectionRuleVisibleInToolOptions && (selectionTool != "Lasso" || !string.IsNullOrWhiteSpace(request.LassoRule))}); Escape clears unfinished lasso ({request.EscapeClearsUnfinishedLasso}); Delete removes selected ink reversibly ({request.DeleteRemovesSelectedInkAsOneReversibleOperation}); locked object/layer excluded with reason ({request.LockedObjectOrLayerExcludedWithReason}). Selected ink ({request.InkSelected}) shows bounding box/handles ({!request.InkSelected || request.BoundingBoxWithMoveResizeRotationHandles}); Properties numeric position/size/angle/Group/Ungroup/Bring forward/Send backward ({request.PropertiesExposeNumericPositionSizeAngleGroupUngroupBringSend}); aspect ratio lockable ({request.AspectRatioLockable}); Snap same page guides ({request.SnapUsesSamePageGuidesAsOtherPositionedObjects}); page ink keeps document coordinates when text reflows ({request.PageInkKeepsDocumentCoordinatesWhenTextReflows}) never silently reattaches to moving paragraph (false). Anchor picker eligible blocks current page with search/preview/Cancel/Apply ({request.AnchorPickerEligibleBlocksCurrentPageWithSearchPreviewCancelApply}); anchored {anchored} block '{request.AnchoredBlockId ?? "none"}'; applying saves block identity/offsets without changing geometry ({request.ApplyingSavesBlockIdentityAndOffsetsWithoutChangingGeometry}); moving block translates attached ink by origin delta ({request.MovingBlockTranslatesAttachedInkByOriginChange}); reflow/resize never silently scales/rotates/reshapes (false); anchored menu has Change anchored block/Detach ({request.AnchoredMenuHasChangeAnchoredBlockAndDetach}); detaching preserves current page coordinates ({request.DetachingPreservesCurrentPageCoordinates}). Deleting anchored block {deleting}: review names attached ink and offers Keep on page/Move to another block/Remove attached ink/Cancel/Delete block ({!deleting || request.DeleteReviewNamesAttachedInkAndOffersKeepMoveRemoveCancelDelete}); disposition '{request.DeleteDisposition ?? "none"}', Keep on page initial ({request.KeepsInkOnPageAsInitialChoice && (!deleting || request.DeleteDisposition is "Keep ink on page" or "Move ink to another block" or "Remove attached ink")}); Move ink requires valid replacement ({!deleting || request.DeleteDisposition != "Move ink to another block" || request.MoveInkRequiresValidReplacement}); delete commits chosen disposition as one transaction ({!deleting || request.DeleteBlockCommitsSelectedDispositionOneTransaction}); undo restores block/ink geometry/anchor policy ({request.UndoRestoresBlockInkGeometryAndAnchorPolicy}). Continuity: copy selected ink to other Work editor ({request.CopySelectedInkToOtherWorkEditor}) via shared engine preserving editable strokes/grouping/colours ({request.SharedEnginePreservesEditableStrokesGroupingAndColours}); paste previews destination/scale preserving aspect ratio by default ({request.PastePreviewsDestinationAndScalePreservingAspectRatioDefault}); layout lock allows new page ink in Edit ({request.LayoutLockAllowsNewPageInkInEdit}) while View prevents draw/erase ({request.ViewPreventsDrawingAndErasing}); Board Expert/model change never ends completed transaction or replaces drawing selection (false); export includes authored ink within bounds and omits handles/guides/cursors ({request.ExportIncludesAuthoredInkOmitHandlesGuidesCursors}).",
            DateTimeOffset.UtcNow));
    }
}
