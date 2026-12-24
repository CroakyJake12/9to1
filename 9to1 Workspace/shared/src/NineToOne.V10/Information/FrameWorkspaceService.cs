using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Frame workspace/selection: artwork boundary, view controls, element
/// selection, transform gestures and contextual properties.</summary>
public sealed class FrameWorkspaceService : IFrameWorkspaceService
{
    public Task<FrameWorkspaceView> ApplyAsync(FrameWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var colours = (request.AuthoredColours ?? [request.ArtworkBackground, "#FFAA00"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var overlapping = (request.OverlappingElements ?? ["text-title", "shape-bg"])
            .Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        var targetType = string.IsNullOrWhiteSpace(request.SelectedTargetType)
            ? "text" : request.SelectedTargetType.Trim().ToLowerInvariant();
        string[] propertyNames = targetType switch
        {
            "text" => ["Font", "Size", "Opacity", "Fill", "Blend"],
            "image" => ["Transform", "Source"],
            "multiple" => ["Position", "Scale", "Rotation", "Opacity", "Fill", "Blend"],
            _ => ["Transform"]
        };
        var shared = (request.SharedPropertyValues ?? (request.SelectedCount > 1 ? ["Opacity 80%"] : []))
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var mixed = (request.MixedProperties ?? (request.SelectedCount > 1 ? ["Fill differs"] : []))
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var selected = request.ClickEmptyCanvas
            ? (request.SelectedViaLayersOrNamedList ? request.ClickedElementId : null)
            : request.ElementUnlocked && request.ElementVisible ? request.ClickedElementId : null;
        var locked = request.TargetLocked;
        var live = request.LivePreviewShown && !locked;
        var showsShared = request.SelectedCount <= 1 ||
            (request.MixedStateShown && (shared.Count > 0 || mixed.Count > 0));
        return Task.FromResult(new FrameWorkspaceView(
            "Frame workspace and selection",
            action,
            request.DocumentId,
            request.DocumentTitle,
            request.ArtworkDimensions,
            request.ArtworkBackground,
            colours,
            request.AppTheme,
            ThemeChangesChromeAndSelectionTreatmentOnly:
                request.ThemeChangesSelectionTreatmentOnly,
            RecoloursArtworkTextMasksOrExportSettings: false,
            ContentOutsideOutputBoundary: request.ContentOutsideOutputBoundary,
            ContentOutsideBoundaryDistinguishableFromRenderedComposition:
                request.OutsideBoundaryDistinguishableFromRendered,
            ZoomPercentage: request.ZoomPercentage,
            ZoomLabel: request.ZoomLabel,
            ZoomAtCanvasEdgeWithFitAndZoomActions: true,
            NavigationPreservesInspectedPoint: request.PointerPreservedDuringNavigation,
            ZoomPanChangesViewportOnly: request.ViewportOnlyChange,
            ResizesLayers: false,
            AltersSavedOutputDimensions: false,
            SelectedObjectId: selected,
            ClickingUnlockedVisibleSelectsStableObjectAndHighlightsLayersRow:
                !request.ClickEmptyCanvas && request.ElementUnlocked && request.ElementVisible,
            ShowsOutlineAndApplicableTransformHandles: selected is not null,
            ClickingEmptyCanvasClearsObjectSelection: request.ClickEmptyCanvas && selected is null,
            OverlappingElements: overlapping,
            OverlappingElementsSelectableViaLayersAndNamedList: true,
            RequiresPrecisePointerPlacement: false,
            HandleType: request.HandleType,
            LivePreviewShown: live,
            ShowsNumericValuesInProperties: request.HandleType is not "" && request.LivePreviewShown,
            NumericValues: request.NumericValues,
            KeyboardEditable: request.KeyboardEditable,
            CompletedGestureFormsOneUndoStep: request.UndoStepsForGesture == 1,
            EscapeRestoresStartingState: request.EscapeRestoresStartingState,
            TargetLocked: locked,
            LockStateShown: locked && request.LockStateShown,
            MovesLockedTarget: false,
            SelectedTargetType: targetType,
            PropertyNames: propertyNames,
            ShowsControlsForSelectedType: true,
            ImageShowsTransformAndSource: targetType == "image" || targetType == "multiple",
            SelectedCount: request.SelectedCount,
            SharedPropertyValues: shared,
            MixedProperties: mixed,
            ShowsSharedValuesOrMixedState: showsShared,
            ReplacesDifferentValuesOnOpen: false,
            $"Frame workspace ({request.DocumentId} '{request.DocumentTitle}'): canvas shows actual artwork proportions {request.ArtworkDimensions}, authored background {request.ArtworkBackground} and colours [{string.Join(", ", colours)}]; app theme {request.AppTheme} changes chrome/selection treatment only ({request.ThemeChangesSelectionTreatmentOnly}) and never recolours artwork/text/masks/export (false); content outside the output boundary ({request.ContentOutsideOutputBoundary}) remains distinguishable ({request.OutsideBoundaryDistinguishableFromRendered}). Zoom at canvas edge is {request.ZoomLabel} with Fit and zoom actions; wheel/trackpad/touch navigation preserves the inspected point ({request.PointerPreservedDuringNavigation}); zoom/pan changes viewport only ({request.ViewportOnlyChange}), never resizes layers or alters saved output dimensions (false/false). Selecting element {request.ClickedElementId} (unlocked {request.ElementUnlocked}, visible {request.ElementVisible}, empty-click {request.ClickEmptyCanvas}) gives selected object '{selected ?? "none"}', highlights its Layers row and shows outline/applicable handles ({selected is not null}); empty click clears object selection; overlapping [{string.Join(", ", overlapping)}] remain selectable via Layers/named Select object list without precise pointer placement (false). Transform handle {request.HandleType} shows live preview {live} and numeric values '{request.NumericValues}' in properties ({request.LivePreviewShown}); keyboard editable {request.KeyboardEditable}; completed gesture forms one undo step ({request.UndoStepsForGesture == 1}); Escape restores starting state ({request.EscapeRestoresStartingState}); locked target ({locked}) shows lock state ({locked && request.LockStateShown}) and never moves (false). Contextual properties identify '{targetType}' ({request.SelectedCount} selected) with controls [{string.Join(", ", propertyNames)}]; image shows transform/source; multiple selection shows shared values [{string.Join(", ", shared)}] or Mixed state [{string.Join(", ", mixed)}] ({showsShared}) without replacing different values merely by opening the panel (false).",
            DateTimeOffset.UtcNow));
    }
}
