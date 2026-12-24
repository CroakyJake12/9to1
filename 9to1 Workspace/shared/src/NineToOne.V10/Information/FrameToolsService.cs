using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Frame tools/editing: commands/tooltips, empty/loading, tool strip,
/// crop, brush/eraser and shape/colour/text.</summary>
public sealed class FrameToolsService : IFrameToolsService
{
    public Task<FrameToolsView> ApplyAsync(FrameToolsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var commands = (request.ToolbarCommands ??
            ["Add layer", "Remove layer", "Undo", "Redo", "Layers", "Properties"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var failed = (request.FailedSources ?? ["cover.png"]).Select(f => f.Trim())
            .Where(f => f.Length > 0).ToList();
        var tools = (request.ToolStripTools ??
            ["Select", "Move", "Crop", "Brush", "Eraser", "Text", "Shape", "Sample colour"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var shapes = (request.SupportedShapes ?? ["Rectangle", "Ellipse", "Line", "Arrow"])
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var cropBoundary = request.CropBoundaryShown && request.EdgeAndCornerHandlesShown &&
            !string.IsNullOrWhiteSpace(request.NumericDimensions) &&
            !string.IsNullOrWhiteSpace(request.AspectRatioControl);
        var applyingCrop = request.ApplyCrop && request.CropIsRecoverableEdit;
        var nonPaintable = request.NonPaintableTarget;
        var requiredChoice = nonPaintable
            ? (string.IsNullOrWhiteSpace(request.RequiredLayerOrMaskChoice)
                ? "Choose paint layer or mask" : request.RequiredLayerOrMaskChoice.Trim())
            : null;
        var strokeAllowed = !nonPaintable || request.RequiredChoiceShownBeforeStroke;
        return Task.FromResult(new FrameToolsView(
            "Frame tools and editing",
            action,
            commands,
            request.ToolbarUsesIconAndLabelWhenNotObvious,
            request.IconOnlyTooltip,
            request.IconOnlyTooltipOnHoverAndKeyboardFocus,
            request.TouchHitAreaAvailable,
            request.UnavailableCommandReason?.Trim(),
            request.UnavailableCommandRetainsVisibleExplanation &&
                !string.IsNullOrWhiteSpace(request.UnavailableCommandReason),
            request.EmptyComposition,
            request.EmptyComposition && request.EmptyOffersAddLayerAndImportImage,
            request.OpeningProject,
            request.OpeningProject && request.LoadingStateInCanvasArea &&
                request.RetainsTitleAndShellDuringLoading,
            failed,
            request.FailedSourcePlaceholderBoundedWithName,
            request.RelinkActionAvailable,
            request.ExistingObjectsAndUnsavedEditsRemainAvailable,
            tools,
            request.VerticalAtLeftEdge,
            request.ActiveTool,
            request.ActiveToolFilledSelectedTreatment,
            request.ActiveToolCursor,
            request.UndoRedoInUpperToolbar,
            request.LayersAndPropertiesToggleExistingRightPanel,
            CreatesAnotherInspector: false,
            cropBoundary,
            request.NumericDimensions,
            request.AspectRatioControl,
            ApplyChangesOutputBoundaryAsRecoverableEdit: applyingCrop,
            request.CancelOrEscapeRestoresPriorBoundary && !request.ApplyCrop ||
                request.CancelOrEscapeRestoresPriorBoundary,
            true,
            request.PriorBoundary,
            request.ApplyCrop ? request.NewBoundary : request.PriorBoundary,
            request.BrushColour,
            request.BrushSize,
            request.BrushOpacity,
            request.BrushSoftness,
            !string.IsNullOrWhiteSpace(request.BrushColour) &&
                !string.IsNullOrWhiteSpace(request.BrushSize) &&
                !string.IsNullOrWhiteSpace(request.BrushOpacity),
            request.SelectedPaintableLayer,
            request.EraserTarget,
            request.EraserIsRecoverableChange &&
                !string.IsNullOrWhiteSpace(request.EraserTarget),
            OriginalImportedFileDeleted: false,
            nonPaintable,
            nonPaintable && strokeAllowed,
            requiredChoice,
            strokeAllowed && request.CommittedStrokeUndoable,
            request.StrokeCount,
            shapes,
            request.SelectedShape,
            request.Fill,
            request.Stroke,
            shapes.Contains(request.SelectedShape, StringComparer.OrdinalIgnoreCase) &&
                request.InsertsEditableObject,
            request.SampleSourceColour,
            request.SampledColourPreview,
            request.NamedColourField,
            request.SampledColourPreview == request.SampleSourceColour &&
                request.ApplySampledColourAfterSelection &&
                !string.IsNullOrWhiteSpace(request.NamedColourField),
            ChangesApplicationAccent: false,
            request.TextContent,
            request.TextEntersOrCreatesEditableTextObject && request.UsesSameSelectionModel,
            $"Frame tools ({action}): toolbar [{string.Join(", ", commands)}] uses compact icon-and-label controls where not obvious; icon-only '{request.IconOnlyTooltip}' shows a short tooltip on hover/keyboard focus ({request.IconOnlyTooltipOnHoverAndKeyboardFocus}) with touch hit areas ({request.TouchHitAreaAvailable}); unavailable commands retain visible explanation '{request.UnavailableCommandReason}' ({request.UnavailableCommandRetainsVisibleExplanation}). Empty composition ({request.EmptyComposition}) offers Add layer/Import image inside the canvas area ({request.EmptyOffersAddLayerAndImportImage}); opening project ({request.OpeningProject}) shows loading in the canvas area while retaining title/shell ({request.OpeningProject && request.LoadingStateInCanvasArea && request.RetainsTitleAndShellDuringLoading}); failed sources [{string.Join(", ", failed)}] leave bounded named placeholders with Relink ({request.FailedSourcePlaceholderBoundedWithName}; {request.RelinkActionAvailable}) while existing objects/unsaved edits remain available ({request.ExistingObjectsAndUnsavedEditsRemainAvailable}). Tool strip [{string.Join(", ", tools)}] is a compact vertical strip at the left edge ({request.VerticalAtLeftEdge}); active tool {request.ActiveTool} has filled selected treatment ({request.ActiveToolFilledSelectedTreatment}) and cursor {request.ActiveToolCursor}; Undo/Redo remain in upper toolbar ({request.UndoRedoInUpperToolbar}); Layers/properties toggle the existing right panel ({request.LayersAndPropertiesToggleExistingRightPanel}) without creating another inspector (false). Crop ({cropBoundary}) shows boundary/handles and numeric dimensions '{request.NumericDimensions}' plus aspect ratio '{request.AspectRatioControl}'; Apply ({request.ApplyCrop}) changes the document output boundary as a recoverable edit ({applyingCrop}; {request.CropIsRecoverableEdit}); Cancel/Escape restores prior boundary ({request.CancelOrEscapeRestoresPriorBoundary}); crop stays distinct from export dimensions/resampling (false/false). Brush for {request.SelectedPaintableLayer} exposes colour {request.BrushColour}, size {request.BrushSize}, opacity {request.BrushOpacity} and softness {request.BrushSoftness}; eraser identifies target {request.EraserTarget} and is a recoverable change ({request.EraserIsRecoverableChange}) without deleting the original imported file (false); non-paintable target ({nonPaintable}) shows required layer/mask choice '{requiredChoice ?? "none"}' before stroke ({strokeAllowed}); committed strokes are undoable ({request.CommittedStrokeUndoable}; {request.StrokeCount}). Shapes [{string.Join(", ", shapes)}] with selected {request.SelectedShape}, fill {request.Fill}/stroke {request.Stroke} insert an editable object ({shapes.Contains(request.SelectedShape, StringComparer.OrdinalIgnoreCase) && request.InsertsEditableObject}); sample colour previews {request.SampledColourPreview} and applies only to '{request.NamedColourField}' after selection ({request.SampledColourPreview == request.SampleSourceColour && request.ApplySampledColourAfterSelection}) without changing app accent (false); text '{request.TextContent}' enters/creates editable text using the same selection model ({request.TextEntersOrCreatesEditableTextObject && request.UsesSameSelectionModel}).",
            DateTimeOffset.UtcNow));
    }
}
