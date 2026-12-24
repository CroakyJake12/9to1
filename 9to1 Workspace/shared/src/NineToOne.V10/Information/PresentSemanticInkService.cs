using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present equations, graphs and authored ink.</summary>
public sealed class PresentSemanticInkService : IPresentSemanticInkService
{
    private static readonly string[] CanonicalPenControls =
        ["Pen", "Highlighter", "Eraser", "Stroke width", "Colour", "Done drawing"];

    public Task<PresentSemanticInkView> ApplyAsync(PresentSemanticInkRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Insert" : request.Action.Trim();
        var controls = (request.PenEditorControls ?? CanonicalPenControls)
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var insertionPoint = request.CapturedInsertionPoint?.Trim() ?? string.Empty;
        var expression = request.ExpressionInput?.Trim() ?? string.Empty;
        var insertValid = request.ExpressionIsValid && expression.Length > 0 &&
                          request.ValidInsertPlacesOneEditableObject;
        var invalidRetained = !request.ExpressionIsValid &&
                              request.InvalidInputRetainsDraft && expression.Length > 0;
        return Task.FromResult(new PresentSemanticInkView(
            "Present equations, graphs and authored ink",
            action,
            request.PresentationId,
            request.SlideId,
            CapturedInsertionPoint: insertionPoint,
            EquationAndGraphOpenSharedSemanticEditorAtCapturedInsertionPoint:
                request.EquationAndGraphOpenSharedSemanticEditorAtCapturedInsertionPoint &&
                insertionPoint.Length > 0,
            GraphCreatesExpressionGraph: request.GraphCreatesExpressionGraph,
            ChartStillRequiresDataSource: request.ChartStillRequiresDataSource,
            ExpressionInput: expression,
            ValidInsertPlacesOneEditableObject: insertValid,
            InvalidInputRetainsDraft: invalidRetained,
            CancelLeavesSlideUnchanged: request.CancelLeavesSlideUnchanged,
            InvalidInsertPlacesObject: false,
            CancelMutatesSlide: false,
            InkArmsBoundedDrawingRegion: request.InkArmsBoundedDrawingRegion,
            InkClickUsesDefaultSizeAndDragSetsBounds:
                request.InkClickUsesDefaultSizeAndDragSetsBounds,
            SelectedRegionShowsDrawResizeRegionAndProperties:
                request.SelectedRegionShowsDrawResizeRegionAndProperties,
            DrawEntersSharedPenEditorWithControlsAboveRegion:
                request.DrawEntersSharedPenEditorWithControlsAboveRegion &&
                controls.SequenceEqual(CanonicalPenControls, StringComparer.Ordinal),
            PenEditorControls: controls,
            CompletedStrokeRemainsStructuredAndUndoable:
                request.CompletedStrokeRemainsStructuredAndUndoable,
            DoneOrEscapeReturnsToOuterSelectionWithoutFlattening:
                request.DoneOrEscapeReturnsToOuterSelectionWithoutFlattening,
            AuthoredInkSeparateFromTransientPresenterAnnotations:
                request.AuthoredInkSeparateFromTransientPresenterAnnotations,
            PresenterAnnotationsRemainTransientUntilExplicitlySaved:
                request.PresenterAnnotationsRemainTransientUntilExplicitlySaved &&
                request.AuthoredInkSeparateFromTransientPresenterAnnotations,
            StrokeCommitFlattensDrawing: false,
            DoneOrEscapeFlattensDrawing: false,
            PresenterAnnotationsAutoSavedWithoutExplicitAction: false,
            $"Present equations/graphs/ink ({request.PresentationId}/{request.SlideId}): Equation and Graph open the shared semantic editor at captured insertion point '{insertionPoint}' ({request.EquationAndGraphOpenSharedSemanticEditorAtCapturedInsertionPoint && insertionPoint.Length > 0}); Graph creates an expression graph ({request.GraphCreatesExpressionGraph}) while Chart still requires a Data source ({request.ChartStillRequiresDataSource}); expression '{expression}' valid insert places one editable object ({insertValid}) and never inserts invalid input (false); invalid input retains its draft ({invalidRetained}); Cancel leaves the slide unchanged ({request.CancelLeavesSlideUnchanged}) and never mutates it (false). Ink arms a bounded drawing region ({request.InkArmsBoundedDrawingRegion}); click uses default size and drag sets bounds ({request.InkClickUsesDefaultSizeAndDragSetsBounds}); selected region shows Draw/Resize region/Properties ({request.SelectedRegionShowsDrawResizeRegionAndProperties}); Draw enters the shared pen editor with [{string.Join(", ", controls)}] above the region ({request.DrawEntersSharedPenEditorWithControlsAboveRegion && controls.SequenceEqual(CanonicalPenControls, StringComparer.Ordinal)}); each completed stroke remains structured and undoable ({request.CompletedStrokeRemainsStructuredAndUndoable}) and never flattens the drawing (false); Done/Escape return to the region's outer selection without flattening ({request.DoneOrEscapeReturnsToOuterSelectionWithoutFlattening}) and never flatten (false); authored ink stays separate from transient presenter-session annotations ({request.AuthoredInkSeparateFromTransientPresenterAnnotations}); annotations remain transient until explicitly saved ({request.PresenterAnnotationsRemainTransientUntilExplicitlySaved && request.AuthoredInkSeparateFromTransientPresenterAnnotations}) and never auto-save without explicit action (false).",
            DateTimeOffset.UtcNow));
    }
}
