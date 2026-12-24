namespace NineToOne.V10.Contracts;

/// <summary>Canvas domain section and top controls: Canvas menu, title capsule,
/// document tools, document mode, accessibility and non-tool-changing menus.</summary>
public sealed record CanvasShellRequest(
    string Action = "Open",
    string DocumentId = "canvas-doc-1",
    string DocumentName = "Mood board",
    string SavingState = "Saved locally",
    string ActiveDrawingTool = "Pen",
    string DocumentMode = "Infinite canvas",
    IReadOnlyList<string>? CanvasMenuEntries = null,
    IReadOnlyList<string>? DocumentToolsEntries = null,
    IReadOnlyList<string>? TitleCapsuleMenuEntries = null,
    bool UpperLeftHasCanvasAppIconMenuButtonAndSeparateTitleCapsule = true,
    bool TitleCapsuleShowsDocumentNameSavingStateAndDownwardChevron = true,
    bool CanvasMenuOpensRequiredEntries = true,
    bool DocumentToolsOpensSharedMenuPreservingSelectionAndDrawingToolState = true,
    bool TitleCapsuleOpensRequiredEntries = true,
    bool UpperRightHasDocumentModeIndicatorCollaboratorsAndCanvasSettings = true,
    bool DocumentModeIndicatorIdentifiesInfiniteCanvasOrPaged = true,
    bool IconsWithoutVisibleLabelsRetainAccessibleNamesAndHoverLabels = true,
    bool OpeningMenuDoesNotChangeActiveDrawingTool = true,
    string SelectedObjectId = "shape-2",
    IReadOnlyList<string>? SelectedObjectIds = null,
    bool OpeningMenuChangesActiveDrawingTool = false,
    bool IconWithoutLabelLosesAccessibleNameOrHover = false,
    bool DocumentToolsClearsSelectionOrToolState = false,
    bool TitleCapsuleMissingChevronOrSavingState = false,
    bool CanvasSectionDeclared = true,
    bool ArchitectureAndPrimaryToolsSectionDeclared = true);

public interface ICanvasShellService
{
    Task<CanvasShellView> ApplyAsync(CanvasShellRequest request, RequestContext ctx,
        CancellationToken ct = default);
}

public sealed record CanvasShellView(
    string SectionHeading,
    string Action,
    string DocumentId,
    bool CanvasSectionPresent,
    string ArchitectureAndPrimaryToolsHeading,
    bool ArchitectureAndPrimaryToolsSectionPresent,
    bool UpperLeftHasCanvasAppIconMenuButtonAndSeparateTitleCapsule,
    string DocumentName,
    string SavingState,
    bool TitleCapsuleShowsDocumentNameSavingStateAndDownwardChevron,
    bool TitleCapsuleMissingChevronOrSavingState,
    IReadOnlyList<string> CanvasMenuEntries,
    bool CanvasMenuOpensNewOpenImportSaveSaveCopyFindExportPrintVersionHistoryDocumentToolsAndReturnToStart,
    IReadOnlyList<string> DocumentToolsEntries,
    bool DocumentToolsOpensSharedMenuPreservingSelectionAndDrawingToolState,
    bool DocumentToolsClearsSelectionOrToolState,
    IReadOnlyList<string> TitleCapsuleMenuEntries,
    bool TitleCapsuleOpensRenameLocationDocumentInformationAndCopyArtifactReference,
    bool UpperRightHasDocumentModeIndicatorCollaboratorsAndCanvasSettings,
    string DocumentMode,
    bool DocumentModeIndicatorIdentifiesInfiniteCanvasOrPaged,
    bool IconsWithoutVisibleLabelsRetainAccessibleNamesAndHoverLabels,
    bool IconWithoutLabelLosesAccessibleNameOrHover,
    string ActiveDrawingTool,
    bool OpeningMenuDoesNotChangeActiveDrawingTool,
    bool OpeningMenuChangesActiveDrawingTool,
    string SelectedObjectId,
    IReadOnlyList<string> SelectedObjectIds,
    string Message,
    DateTimeOffset At);
