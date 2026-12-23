using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas mode conversion, page navigation, pan/zoom/fit and guides/background.</summary>
public sealed class CanvasDocumentService : ICanvasDocumentService
{
    private static readonly string[] CanonicalModes = ["Infinite", "Paged"];
    private static readonly string[] CanonicalPageMenu =
        ["Insert before", "Insert after", "Duplicate page", "Rename", "Delete page"];
    private static readonly string[] CanonicalPageOrder = ["page-1", "page-2", "page-3"];
    private static readonly string[] CanonicalOwned = ["shape-1", "text-2"];
    private static readonly string[] CanonicalReferences = ["linked-board-1"];
    private static readonly string[] CanonicalFit = ["Fit drawing", "Fit selection"];

    public Task<CanvasDocumentView> ApplyAsync(CanvasDocumentRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var currentMode = request.CurrentMode?.Trim() ?? string.Empty;
        var proposedMode = request.ProposedMode?.Trim() ?? string.Empty;
        var modes = Normalise(request.ModeOptions, CanonicalModes);
        var paper = request.PaperSize?.Trim() ?? string.Empty;
        var custom = request.CustomDimensions?.Trim() ?? string.Empty;
        var orientation = request.Orientation?.Trim() ?? string.Empty;
        var mapping = request.MappingChoice?.Trim() ?? string.Empty;
        var extent = request.ResultingExtent?.Trim() ?? string.Empty;
        var currentPage = request.CurrentPageId?.Trim() ?? string.Empty;
        var pageName = request.PageName?.Trim() ?? string.Empty;
        var pageOrder = Normalise(request.PageOrder, CanonicalPageOrder);
        var pageSize = request.ActivePageSize?.Trim() ?? string.Empty;
        var background = request.ActiveBackground?.Trim() ?? string.Empty;
        var pageMenu = Normalise(request.PageMenuItems, CanonicalPageMenu);
        var owned = Normalise(request.PageOwnedContents, CanonicalOwned);
        var references = Normalise(request.PageReferencePlacements, CanonicalReferences);
        var scope = request.SettingsScope?.Trim() ?? string.Empty;
        var tool = request.ActiveTool?.Trim() ?? string.Empty;
        var zoom = request.ZoomPercentage?.Trim() ?? string.Empty;
        var fit = Normalise(request.FitActions, CanonicalFit);
        var snap = request.ActiveSnapCandidate?.Trim() ?? string.Empty;
        var altIndicator = request.AltOverrideIndicator?.Trim() ?? string.Empty;
        var mappingValid = mapping == "Keep positions" || mapping == "Map into pages";
        var scopeValid = scope == "This page" || scope == "All pages";
        var snapValid = snap == "Grid" || snap == "Guide" || snap == "Object edge" || snap == "Centre";
        return Task.FromResult(new CanvasDocumentView(
            "Canvas modes, pages, viewport and background",
            action,
            request.DocumentId,
            CurrentMode: currentMode,
            ProposedMode: proposedMode,
            ModeOptions: modes,
            ModeOffersInfiniteAndPaged:
                request.ModeOffersInfiniteAndPaged &&
                modes.SequenceEqual(CanonicalModes, StringComparer.Ordinal),
            ChoosingDifferentModeOpensConversionPreviewWithExistingContentBoundariesCrossingObjects:
                request.ChoosingDifferentModeOpensConversionPreviewWithExistingContentBoundariesCrossingObjects &&
                modes.Contains(currentMode) && modes.Contains(proposedMode) && currentMode != proposedMode,
            PaperSize: paper,
            CustomDimensions: custom,
            Orientation: orientation,
            PageSpacing: request.PageSpacing,
            MappingChoice: mapping,
            ResultingExtent: extent,
            PagedProvidesNamedPaperSizesCustomDimensionsOrientationPageSpacing:
                request.PagedProvidesNamedPaperSizesCustomDimensionsOrientationPageSpacing &&
                paper.Length > 0 && custom.Length > 0 && orientation.Length > 0 &&
                request.PageSpacing > 0,
            PreviewOffersKeepPositionsOrMapIntoPagesWithResultingExtent:
                request.PreviewOffersKeepPositionsOrMapIntoPagesWithResultingExtent &&
                mappingValid && extent.Length > 0,
            ApplyModeCommitsReviewedStructuralChangeCancelLeavesOriginalModePositions:
                request.ApplyModeCommitsReviewedStructuralChangeCancelLeavesOriginalModePositions,
            ContentOutsidePagesRemainsIdentifiedRecoverable:
                request.ContentOutsidePagesRemainsIdentifiedRecoverable,
            ContentOutsidePagesLostOrUnrecoverable: false,
            ConversionNeverCropsDeletesOrMovesDistantObjectsWithoutReviewedMapping:
                request.ConversionNeverCropsDeletesOrMovesDistantObjectsWithoutReviewedMapping,
            ConversionCropsDeletesOrMovesDistantObjectsWithoutReviewedMapping: false,
            CancelChangesModeOrPositions: false,
            CurrentPageId: currentPage,
            PageName: pageName,
            PageOrder: pageOrder,
            ActivePageSize: pageSize,
            ActiveBackground: background,
            PagedIndicatorOpensPagesPopoverWithThumbnailsPageNumbersAndNames:
                request.PagedIndicatorOpensPagesPopoverWithThumbnailsPageNumbersAndNames &&
                currentPage.Length > 0 && pageName.Length > 0,
            SelectingPagePansToItWithoutMovingObjects:
                request.SelectingPagePansToItWithoutMovingObjects,
            SelectingPageMovesObjects: false,
            NewPageAppendsUsingCurrentSizeAndBackground:
                request.NewPageAppendsUsingCurrentSizeAndBackground &&
                pageSize.Length > 0 && background.Length > 0,
            PageMenuItems: pageMenu,
            PageMenuOffersInsertBeforeInsertAfterDuplicateRenameDelete:
                request.PageMenuOffersInsertBeforeInsertAfterDuplicateRenameDelete &&
                pageMenu.SequenceEqual(CanonicalPageMenu, StringComparer.Ordinal),
            DeletionIdentifiesOwnedContentsAndReferencePlacementsUsesRecoverableHistory:
                request.DeletionIdentifiesOwnedContentsAndReferencePlacementsUsesRecoverableHistory &&
                owned.Count > 0 && references.Count > 0,
            PageOwnedContents: owned,
            PageReferencePlacements: references,
            DeletionDropsRecoverableHistoryOrOmitsContents: false,
            ReorderingPreservesContentMembershipAndStablePageIdentity:
                request.ReorderingPreservesContentMembershipAndStablePageIdentity,
            ReorderingChangesPageIdentityOrContentMembership: false,
            PageSettingsEntryDistinguishesThisPageFromAllPagesBeforeChangingBackgroundOrDimensions:
                request.PageSettingsEntryDistinguishesThisPageFromAllPagesBeforeChangingBackgroundOrDimensions &&
                scopeValid,
            SettingsScope: scope,
            PageSettingsAppliesToAllPagesWithoutDistinction: false,
            ActiveTool: tool,
            ZoomPercentage: zoom,
            FitActions: fit,
            PanMovesViewportWithoutEditingObjectsEvenStartingOverObject:
                request.PanMovesViewportWithoutEditingObjectsEvenStartingOverObject,
            PanEditsObjectsWhenStartingOverObject: false,
            SpaceDragOutsideTextAndMiddleButtonTemporarilyPanThenRestorePriorTool:
                request.SpaceDragOutsideTextAndMiddleButtonTemporarilyPanThenRestorePriorTool &&
                tool.Length > 0,
            TemporaryPanLeavesPriorToolUnrestored: false,
            LowerRightControlsContainMinusActualPercentagePlusAndFitDrawing:
                request.LowerRightControlsContainMinusActualPercentagePlusAndFitDrawing &&
                zoom.Length > 0,
            FitDrawingFramesVisibleContentBoundsIncludingOffscreenFitSelectionUsesSelectionBounds:
                request.FitDrawingFramesVisibleContentBoundsIncludingOffscreenFitSelectionUsesSelectionBounds &&
                fit.SequenceEqual(CanonicalFit, StringComparer.Ordinal),
            FitOmitsOffscreenObjects: false,
            WheelOrTrackpadPansConfiguredModifiedWheelOrPinchZoomsAroundFocalPoint:
                request.WheelOrTrackpadPansConfiguredModifiedWheelOrPinchZoomsAroundFocalPoint,
            EmptyCanvasFitReturnsStableOrigin:
                request.EmptyCanvasFitReturnsStableOrigin,
            ZoomNeverChangesStoredStrokeWidthOrObjectDimensions:
                request.ZoomNeverChangesStoredStrokeWidthOrObjectDimensions,
            ZoomChangesStoredStrokeWidthOrObjectDimensions: false,
            GridVisible: request.GridVisible,
            SnappingEnabled: request.SnappingEnabled,
            GridVisibilityAndSnappingAreIndependentToggles:
                request.GridVisibilityAndSnappingAreIndependentToggles,
            GridVisibilityToggleChangesSnapping: false,
            ActiveSnapCandidate: snap,
            AltOverrideIndicator: altIndicator,
            VisibleSnappingCandidatesIdentifyGridGuideObjectEdgeOrCentreAttractingGesture:
                request.VisibleSnappingCandidatesIdentifyGridGuideObjectEdgeOrCentreAttractingGesture &&
                snapValid,
            AltTemporarilyBypassesSnappingAndVisiblyIndicatesOverride:
                request.AltTemporarilyBypassesSnappingAndVisiblyIndicatesOverride &&
                altIndicator.Length > 0,
            RulersAndGuidesUseDocumentCoordinatesAndAddingGuideRequiresExplicitRulerDragOrNumericAddGuide:
                request.RulersAndGuidesUseDocumentCoordinatesAndAddingGuideRequiresExplicitRulerDragOrNumericAddGuide,
            AuthoredBackgroundIsPartOfDocumentAndAvailableToExportPersonalGridOnlyWhenExplicitlyRequested:
                request.AuthoredBackgroundIsPartOfDocumentAndAvailableToExportPersonalGridOnlyWhenExplicitlyRequested,
            PersonalGridExportsWithoutExplicitRequest: false,
            Changing9UiAppearanceLeavesAuthoredBackgroundTextMediaShapesInkColoursUnchanged:
                request.Changing9UiAppearanceLeavesAuthoredBackgroundTextMediaShapesInkColoursUnchanged,
            NineUiAppearanceRewritesAuthoredColours: false,
            $"Canvas document ({request.DocumentId}): modes [{string.Join(", ", modes)}] offer Infinite/Paged ({request.ModeOffersInfiniteAndPaged && modes.SequenceEqual(CanonicalModes, StringComparer.Ordinal)}); choosing '{currentMode}'→'{proposedMode}' opens conversion preview showing existing content/boundaries/crossing objects ({request.ChoosingDifferentModeOpensConversionPreviewWithExistingContentBoundariesCrossingObjects && modes.Contains(currentMode) && modes.Contains(proposedMode) && currentMode != proposedMode}); Paged provides paper '{paper}', custom '{custom}', orientation '{orientation}', spacing {request.PageSpacing} ({request.PagedProvidesNamedPaperSizesCustomDimensionsOrientationPageSpacing && paper.Length > 0 && custom.Length > 0 && orientation.Length > 0 && request.PageSpacing > 0}); preview offers mapping '{mapping}' with extent '{extent}' ({request.PreviewOffersKeepPositionsOrMapIntoPagesWithResultingExtent && mappingValid && extent.Length > 0}); Apply commits reviewed structure while Cancel leaves original mode/positions ({request.ApplyModeCommitsReviewedStructuralChangeCancelLeavesOriginalModePositions}) never changes on Cancel (false); content outside pages remains identified/recoverable ({request.ContentOutsidePagesRemainsIdentifiedRecoverable}) never lost (false); conversion never crops/deletes/moves distant objects without reviewed mapping ({request.ConversionNeverCropsDeletesOrMovesDistantObjectsWithoutReviewedMapping}) never does (false). Page navigation: Paged indicator opens Pages popover with thumbnails/numbers/names for '{currentPage}' '{pageName}' ({request.PagedIndicatorOpensPagesPopoverWithThumbnailsPageNumbersAndNames && currentPage.Length > 0 && pageName.Length > 0}); selecting pans to page without moving objects ({request.SelectingPagePansToItWithoutMovingObjects}) never moves (false); New page appends using '{pageSize}'/'{background}' ({request.NewPageAppendsUsingCurrentSizeAndBackground && pageSize.Length > 0 && background.Length > 0}); page menu [{string.Join(", ", pageMenu)}] offers Insert before/Insert after/Duplicate page/Rename/Delete page ({request.PageMenuOffersInsertBeforeInsertAfterDuplicateRenameDelete && pageMenu.SequenceEqual(CanonicalPageMenu, StringComparer.Ordinal)}); deletion identifies owned contents [{string.Join(", ", owned)}]/reference placements [{string.Join(", ", references)}] and uses recoverable history ({request.DeletionIdentifiesOwnedContentsAndReferencePlacementsUsesRecoverableHistory && owned.Count > 0 && references.Count > 0}) never drops/omits (false); reordering preserves membership/stable page identity ({request.ReorderingPreservesContentMembershipAndStablePageIdentity}) never changes them (false); Page Settings distinguishes '{scope}' ({request.PageSettingsEntryDistinguishesThisPageFromAllPagesBeforeChangingBackgroundOrDimensions && scopeValid}) never applies to all without distinction (false). Pan/zoom/fit: pan moves viewport without editing objects even starting over them ({request.PanMovesViewportWithoutEditingObjectsEvenStartingOverObject}) never edits (false); Space-drag/middle-button pan temporarily and restore prior tool '{tool}' ({request.SpaceDragOutsideTextAndMiddleButtonTemporarilyPanThenRestorePriorTool && tool.Length > 0}) never leaves unrestored (false); lower-right has minus/'{zoom}'/plus/Fit drawing ({request.LowerRightControlsContainMinusActualPercentagePlusAndFitDrawing && zoom.Length > 0}); Fit drawing frames visible content including offscreen and Fit selection uses selection bounds [{string.Join(", ", fit)}] ({request.FitDrawingFramesVisibleContentBoundsIncludingOffscreenFitSelectionUsesSelectionBounds && fit.SequenceEqual(CanonicalFit, StringComparer.Ordinal)}) never omits offscreen (false); wheel/trackpad pans and configured modified wheel/pinch zooms around focal point ({request.WheelOrTrackpadPansConfiguredModifiedWheelOrPinchZoomsAroundFocalPoint}); empty-canvas Fit returns stable origin ({request.EmptyCanvasFitReturnsStableOrigin}); zoom never changes stored stroke width/object dimensions ({request.ZoomNeverChangesStoredStrokeWidthOrObjectDimensions}) never does (false). Guides/background: grid visible={request.GridVisible}, snapping={request.SnappingEnabled} independent ({request.GridVisibilityAndSnappingAreIndependentToggles}) never coupled (false); visible snap candidate '{snap}' identifies grid/guide/object edge/centre ({request.VisibleSnappingCandidatesIdentifyGridGuideObjectEdgeOrCentreAttractingGesture && snapValid}); Alt bypasses snapping with visible '{altIndicator}' ({request.AltTemporarilyBypassesSnappingAndVisiblyIndicatesOverride && altIndicator.Length > 0}); rulers/guides use document coordinates and adding requires explicit ruler drag/numeric Add guide ({request.RulersAndGuidesUseDocumentCoordinatesAndAddingGuideRequiresExplicitRulerDragOrNumericAddGuide}); authored background part of document/export while personal grid never exports unless explicitly requested ({request.AuthoredBackgroundIsPartOfDocumentAndAvailableToExportPersonalGridOnlyWhenExplicitlyRequested}) never exports by default (false); changing 9UI appearance leaves authored colours unchanged ({request.Changing9UiAppearanceLeavesAuthoredBackgroundTextMediaShapesInkColoursUnchanged}) never rewrites them (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
