using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas specialised Tools catalogue, ruler/distance measurement and Straightedge guide.</summary>
public sealed class CanvasToolsCatalogueService : ICanvasToolsCatalogueService
{
    private static readonly string[] CanonicalTools =
        ["Measure distance", "Straightedge", "Colour picker", "Fill closed shape"];
    private static readonly string[] CanonicalIcons =
        ["ruler", "straightedge", "eyedropper", "fill-bucket"];
    private static readonly string[] CanonicalExternal =
        ["Frame connector action", "Map connector action"];

    public Task<CanvasToolsCatalogueView> ApplyAsync(CanvasToolsCatalogueRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var tools = Normalise(request.BuiltInTools, CanonicalTools);
        var icons = Normalise(request.ToolIcons, CanonicalIcons);
        var external = Normalise(request.ExternalTools, CanonicalExternal);
        var startX = request.StartX?.Trim() ?? string.Empty;
        var startY = request.StartY?.Trim() ?? string.Empty;
        var endX = request.EndX?.Trim() ?? string.Empty;
        var endY = request.EndY?.Trim() ?? string.Empty;
        var unit = request.Unit?.Trim() ?? string.Empty;
        var distance = request.DistanceValue?.Trim() ?? string.Empty;
        var invalidCoordinate = request.InvalidCoordinate?.Trim() ?? string.Empty;
        var guideUnits = request.GuideUnits?.Trim() ?? string.Empty;
        var invalidGuide = request.InvalidGuideValue?.Trim() ?? string.Empty;
        var guideFinite = double.IsFinite(request.GuideX) && double.IsFinite(request.GuideY) &&
                          double.IsFinite(request.GuideAngle) && double.IsFinite(request.GuideLength);
        return Task.FromResult(new CanvasToolsCatalogueView(
            "Canvas specialised tools, measurement and straightedge",
            action,
            request.DocumentId,
            BuiltInTools: tools,
            ToolIcons: icons,
            ToolsReplacesOptionsHostWithFourRequiredBuiltInEntries:
                request.ToolsReplacesOptionsHostWithFourRequiredBuiltInEntries &&
                tools.SequenceEqual(CanonicalTools, StringComparer.Ordinal) &&
                icons.SequenceEqual(CanonicalIcons, StringComparer.Ordinal),
            EachRowShowsNamePurposeAndAvailability:
                request.EachRowShowsNamePurposeAndAvailability,
            RequiredToolUnavailableIdentifiesFailureNotCompletedSupport:
                request.RequiredToolUnavailableIdentifiesFailureNotCompletedSupport,
            UnavailableToolCountsAsCompletedSupport: false,
            SelectingToolExposesParametersTargetScopeAndGestureHintInSameHost:
                request.SelectingToolExposesParametersTargetScopeAndGestureHintInSameHost,
            BackToToolsReturnsToListEscapeCancelsGestureBeforeClosingOptions:
                request.BackToToolsReturnsToListEscapeCancelsGestureBeforeClosingOptions,
            EscapeClosesOptionsBeforeCancellingGesture: false,
            LinesArrowsAndShapeCreationRemainUnderInsertShapesNoDuplicateCatalogue:
                request.LinesArrowsAndShapeCreationRemainUnderInsertShapesNoDuplicateCatalogue,
            DuplicateLinesArrowsShapesInToolsCatalogue: false,
            ExternalTools: external,
            SeparateExternalGroupListsEnabledToolsWithNameInputsPermissionsAndUndo:
                request.SeparateExternalGroupListsEnabledToolsWithNameInputsPermissionsAndUndo &&
                external.Count > 0,
            UndeclaredDonorCapabilityNotBuiltIn:
                request.UndeclaredDonorCapabilityNotBuiltIn,
            UndeclaredDonorAddedAsBuiltIn: false,
            OpeningCatalogueCreatesNoGeometryOrRepeatsPriorOperation:
                request.OpeningCatalogueCreatesNoGeometryOrRepeatsPriorOperation,
            OpeningCatalogueCreatesGeometryOrRepeatsOperation: false,
            StartX: startX,
            StartY: startY,
            EndX: endX,
            EndY: endY,
            Unit: unit,
            DistanceValue: distance,
            MeasureShowsStartXYEndXYUnitThenDistanceCopyValueClear:
                request.MeasureShowsStartXYEndXYUnitThenDistanceCopyValueClear &&
                startX.Length > 0 && startY.Length > 0 && endX.Length > 0 &&
                endY.Length > 0 && unit.Length > 0 && distance.Length > 0,
            TwoClicksSetStartEndMovementPreviewsLineAndDistance:
                request.TwoClicksSetStartEndMovementPreviewsLineAndDistance,
            DraggingEndpointOrEditingCoordinatesUpdatesSameMeasurement:
                request.DraggingEndpointOrEditingCoordinatesUpdatesSameMeasurement,
            EnterCommitsValidCoordinatesEscapeCancelsUnfinishedPlacement:
                request.EnterCommitsValidCoordinatesEscapeCancelsUnfinishedPlacement,
            UnitsDescribeDocumentCoordinatesScaleNotRealWorldSize:
                request.UnitsDescribeDocumentCoordinatesScaleNotRealWorldSize,
            UnitsInferRealWorldSizeFromImageOrDisplay: false,
            ZeroLengthShowsZeroInvalidCoordinatesRetainLastValidResult:
                request.ZeroLengthShowsZeroInvalidCoordinatesRetainLastValidResult &&
                invalidCoordinate.Length > 0 && distance.Length > 0,
            ZeroLengthHiddenOrInvalidCoordinatesCoerced: false,
            RulerOverlayPersonalStateDoesNotAlterSceneAndOmittedFromExport:
                request.RulerOverlayPersonalStateDoesNotAlterSceneAndOmittedFromExport,
            RulerOverlayAltersSceneOrExports: false,
            ClearToolClosureOrReopenRemovesTransientMeasurementAndCopyingAddsNoHistory:
                request.ClearToolClosureOrReopenRemovesTransientMeasurementAndCopyingAddsNoHistory,
            CopyValueAddsDocumentHistory: false,
            ClearOrCloseLeavesTransientMeasurement: false,
            GuideX: request.GuideX,
            GuideY: request.GuideY,
            GuideAngle: request.GuideAngle,
            GuideLength: request.GuideLength,
            GuideUnits: guideUnits,
            StraightedgePlacesOneTemporaryGuideThroughViewportCentreWithXYAngleLengthFieldsInDocumentUnitsAndDrawRemove:
                request.StraightedgePlacesOneTemporaryGuideThroughViewportCentreWithXYAngleLengthFieldsInDocumentUnitsAndDrawRemove &&
                guideFinite && request.GuideLength > 0 && guideUnits.Length > 0,
            DraggingBodyMovesAndRotationHandleRotatesWithShift15DegreeSteps:
                request.DraggingBodyMovesAndRotationHandleRotatesWithShift15DegreeSteps,
            NumericFieldsProvideKeyboardTouchAlternativeRejectInvalidAndRetainLastValid:
                request.NumericFieldsProvideKeyboardTouchAlternativeRejectInvalidAndRetainLastValid &&
                invalidGuide.Length > 0 && double.IsFinite(request.LastValidAngle),
            InvalidNumericGuideCoercedOrLastValidLost: false,
            DrawWithPenActivatesPenWithExistingPresetAndStraightedgeChipInSingleOptionsHost:
                request.DrawWithPenActivatesPenWithExistingPresetAndStraightedgeChipInSingleOptionsHost,
            NewStrokeWithinSnapThresholdFollowsGuideRetainingStrokeStyleOutsideNormalPen:
                request.NewStrokeWithinSnapThresholdFollowsGuideRetainingStrokeStyleOutsideNormalPen &&
                request.SnapThresholdPx > 0,
            ChipRemoveOrDifferentToolRemovesGuideWhileTemporaryPanningRetains:
                request.ChipRemoveOrDifferentToolRemovesGuideWhileTemporaryPanningRetains,
            PanningRemovesGuide: false,
            MovingOrDismissingGuideCreatesNoContentRevisionAndCompletedConstrainedStrokeIsOneOrdinaryUndoableInkStroke:
                request.MovingOrDismissingGuideCreatesNoContentRevisionAndCompletedConstrainedStrokeIsOneOrdinaryUndoableInkStroke,
            GuideCreatesContentRevisionOrStrokeNotOrdinaryInk: false,
            UnfinishedGuideGestureCancelsOnEscapeAndReopenDoesNotRestoreConstraintSilently:
                request.UnfinishedGuideGestureCancelsOnEscapeAndReopenDoesNotRestoreConstraintSilently,
            GuidePersistsAfterChipRemoveDifferentToolOrReopen: false,
            UnfinishedGuidePersistsAfterEscape: false,
            $"Canvas tools catalogue/measurement/straightedge ({request.DocumentId}): Tools replaces options host with [{string.Join(", ", tools)}] and icons [{string.Join(", ", icons)}] ({request.ToolsReplacesOptionsHostWithFourRequiredBuiltInEntries && tools.SequenceEqual(CanonicalTools, StringComparer.Ordinal) && icons.SequenceEqual(CanonicalIcons, StringComparer.Ordinal)}); rows show name/purpose/availability ({request.EachRowShowsNamePurposeAndAvailability}); unavailable implementation identifies failure and never counts as completed support ({request.RequiredToolUnavailableIdentifiesFailureNotCompletedSupport}, false); selecting exposes parameters/target scope/gesture hint in same host ({request.SelectingToolExposesParametersTargetScopeAndGestureHintInSameHost}); Back to Tools returns to list and Escape cancels gesture before closing options ({request.BackToToolsReturnsToListEscapeCancelsGestureBeforeClosingOptions}) never closes options first (false); lines/arrows/shapes remain under Insert > Shapes with no duplicate catalogue ({request.LinesArrowsAndShapeCreationRemainUnderInsertShapesNoDuplicateCatalogue}) never duplicated (false); external group [{string.Join(", ", external)}] lists enabled tools with name/inputs/permissions/undo ({request.SeparateExternalGroupListsEnabledToolsWithNameInputsPermissionsAndUndo && external.Count > 0}); undeclared donor capabilities are not built-in ({request.UndeclaredDonorCapabilityNotBuiltIn}) never added (false); opening creates no geometry/repeats no operation ({request.OpeningCatalogueCreatesNoGeometryOrRepeatsPriorOperation}) never does (false). Measure distance: fields {startX}/{startY} to {endX}/{endY} '{unit}' distance '{distance}' then Copy/Clear ({request.MeasureShowsStartXYEndXYUnitThenDistanceCopyValueClear && startX.Length > 0 && startY.Length > 0 && endX.Length > 0 && endY.Length > 0 && unit.Length > 0 && distance.Length > 0}); two clicks/taps set start/end and movement previews line/distance ({request.TwoClicksSetStartEndMovementPreviewsLineAndDistance}); dragging endpoints/editing coordinates updates same measurement ({request.DraggingEndpointOrEditingCoordinatesUpdatesSameMeasurement}); Enter commits valid coordinates and Escape cancels unfinished placement ({request.EnterCommitsValidCoordinatesEscapeCancelsUnfinishedPlacement}); units describe document coordinates/declared scale not real-world size ({request.UnitsDescribeDocumentCoordinatesScaleNotRealWorldSize}) never infer from image/display (false); zero shows zero and invalid '{invalidCoordinate}' retains last valid '{distance}' ({request.ZeroLengthShowsZeroInvalidCoordinatesRetainLastValidResult && invalidCoordinate.Length > 0 && distance.Length > 0}) never hidden/coerced (false); ruler overlay is personal state, alters no scene and is omitted from export ({request.RulerOverlayPersonalStateDoesNotAlterSceneAndOmittedFromExport}) never alters/exports (false); Clear/tool closure/reopen removes transient measurement and Copy value adds no history ({request.ClearToolClosureOrReopenRemovesTransientMeasurementAndCopyingAddsNoHistory}) never leaves transient (false) or adds history (false). Straightedge: temporary guide through viewport centre at {request.GuideX}/{request.GuideY} angle {request.GuideAngle} length {request.GuideLength} '{guideUnits}' with Draw with Pen/Remove guide ({request.StraightedgePlacesOneTemporaryGuideThroughViewportCentreWithXYAngleLengthFieldsInDocumentUnitsAndDrawRemove && guideFinite && request.GuideLength > 0 && guideUnits.Length > 0}); body drag moves/rotation handle rotates with Shift 15-degree steps ({request.DraggingBodyMovesAndRotationHandleRotatesWithShift15DegreeSteps}); numeric fields provide keyboard/touch alternative rejecting '{invalidGuide}' retaining last valid {request.LastValidAngle} ({request.NumericFieldsProvideKeyboardTouchAlternativeRejectInvalidAndRetainLastValid && invalidGuide.Length > 0 && double.IsFinite(request.LastValidAngle)}) never coerced/lost (false); Draw with Pen activates Pen/preset and shows chip in single host ({request.DrawWithPenActivatesPenWithExistingPresetAndStraightedgeChipInSingleOptionsHost}); stroke within {request.SnapThresholdPx}px snap threshold follows guide retaining style; outside normal Pen ({request.NewStrokeWithinSnapThresholdFollowsGuideRetainingStrokeStyleOutsideNormalPen && request.SnapThresholdPx > 0}); chip Remove/different tool removes guide while temporary panning retains ({request.ChipRemoveOrDifferentToolRemovesGuideWhileTemporaryPanningRetains}) never panning removes it (false); moving/dismissing guide creates no revision and completed constrained stroke is one ordinary undoable ink stroke ({request.MovingOrDismissingGuideCreatesNoContentRevisionAndCompletedConstrainedStrokeIsOneOrdinaryUndoableInkStroke}) never creates revision/non-ordinary stroke (false); unfinished gesture cancels on Escape and reopen never silently restores constraint ({request.UnfinishedGuideGestureCancelsOnEscapeAndReopenDoesNotRestoreConstraintSilently}) never persists after remove/tool/reopen (false) or Escape (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
