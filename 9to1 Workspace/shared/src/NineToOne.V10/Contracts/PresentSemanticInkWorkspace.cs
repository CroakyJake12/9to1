namespace NineToOne.V10.Contracts;

/// <summary>Present equations, graphs and authored ink: shared semantic expression editor,
/// insertion validation and bounded ink drawing regions.</summary>
public sealed record PresentSemanticInkRequest(
    string Action = "Insert",
    string PresentationId = "present-deck-1",
    string SlideId = "slide-2",
    string CapturedInsertionPoint = "slide-2@300,220",
    bool EquationAndGraphOpenSharedSemanticEditorAtCapturedInsertionPoint = true,
    bool GraphCreatesExpressionGraph = true,
    bool ChartStillRequiresDataSource = true,
    string ExpressionInput = "sin(x)",
    bool ExpressionIsValid = true,
    bool ValidInsertPlacesOneEditableObject = true,
    bool InvalidInputRetainsDraft = true,
    bool CancelLeavesSlideUnchanged = true,
    bool InvalidInsertPlacesObject = false,
    bool CancelMutatesSlide = false,
    bool InkArmsBoundedDrawingRegion = true,
    bool InkClickUsesDefaultSizeAndDragSetsBounds = true,
    bool SelectedRegionShowsDrawResizeRegionAndProperties = true,
    bool DrawEntersSharedPenEditorWithControlsAboveRegion = true,
    IReadOnlyList<string>? PenEditorControls = null,
    bool CompletedStrokeRemainsStructuredAndUndoable = true,
    bool DoneOrEscapeReturnsToOuterSelectionWithoutFlattening = true,
    bool AuthoredInkSeparateFromTransientPresenterAnnotations = true,
    bool PresenterAnnotationsRemainTransientUntilExplicitlySaved = true,
    bool StrokeCommitFlattensDrawing = false,
    bool DoneOrEscapeFlattensDrawing = false,
    bool PresenterAnnotationsAutoSavedWithoutExplicitAction = false);

public interface IPresentSemanticInkService
{
    Task<PresentSemanticInkView> ApplyAsync(PresentSemanticInkRequest request, RequestContext ctx,
        CancellationToken ct = default);
}

public sealed record PresentSemanticInkView(
    string SectionHeading,
    string Action,
    string PresentationId,
    string SlideId,
    string CapturedInsertionPoint,
    bool EquationAndGraphOpenSharedSemanticEditorAtCapturedInsertionPoint,
    bool GraphCreatesExpressionGraph,
    bool ChartStillRequiresDataSource,
    string ExpressionInput,
    bool ValidInsertPlacesOneEditableObject,
    bool InvalidInputRetainsDraft,
    bool CancelLeavesSlideUnchanged,
    bool InvalidInsertPlacesObject,
    bool CancelMutatesSlide,
    bool InkArmsBoundedDrawingRegion,
    bool InkClickUsesDefaultSizeAndDragSetsBounds,
    bool SelectedRegionShowsDrawResizeRegionAndProperties,
    bool DrawEntersSharedPenEditorWithControlsAboveRegion,
    IReadOnlyList<string> PenEditorControls,
    bool CompletedStrokeRemainsStructuredAndUndoable,
    bool DoneOrEscapeReturnsToOuterSelectionWithoutFlattening,
    bool AuthoredInkSeparateFromTransientPresenterAnnotations,
    bool PresenterAnnotationsRemainTransientUntilExplicitlySaved,
    bool StrokeCommitFlattensDrawing,
    bool DoneOrEscapeFlattensDrawing,
    bool PresenterAnnotationsAutoSavedWithoutExplicitAction,
    string Message,
    DateTimeOffset At);
