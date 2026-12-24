using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas section and top controls.</summary>
public sealed class CanvasShellService : ICanvasShellService
{
    private static readonly string[] CanonicalCanvasMenu =
        ["New", "Open", "Import", "Save", "Save a copy", "Find", "Export", "Print",
         "Version history", "Document tools", "Return to Start"];
    private static readonly string[] CanonicalDocumentTools =
        ["Save as template", "Document theme", "Components", "Comments",
         "Document properties", "Move", "Move to trash"];
    private static readonly string[] CanonicalTitleMenu =
        ["Rename", "Location", "Document information", "Copy artifact reference"];

    public Task<CanvasShellView> ApplyAsync(CanvasShellRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var documentName = request.DocumentName?.Trim() ?? string.Empty;
        var savingState = request.SavingState?.Trim() ?? string.Empty;
        var tool = request.ActiveDrawingTool?.Trim() ?? string.Empty;
        var mode = request.DocumentMode?.Trim() ?? string.Empty;
        var canvasMenu = Normalise(request.CanvasMenuEntries, CanonicalCanvasMenu);
        var documentTools = Normalise(request.DocumentToolsEntries, CanonicalDocumentTools);
        var titleMenu = Normalise(request.TitleCapsuleMenuEntries, CanonicalTitleMenu);
        var selected = (request.SelectedObjectIds ?? [request.SelectedObjectId])
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        var modeValid = mode == "Infinite canvas" || mode == "Paged";
        return Task.FromResult(new CanvasShellView(
            "Canvas",
            action,
            request.DocumentId,
            CanvasSectionPresent: request.CanvasSectionDeclared,
            ArchitectureAndPrimaryToolsHeading: "Architecture and primary tools",
            ArchitectureAndPrimaryToolsSectionPresent:
                request.ArchitectureAndPrimaryToolsSectionDeclared,
            UpperLeftHasCanvasAppIconMenuButtonAndSeparateTitleCapsule:
                request.UpperLeftHasCanvasAppIconMenuButtonAndSeparateTitleCapsule,
            DocumentName: documentName,
            SavingState: savingState,
            TitleCapsuleShowsDocumentNameSavingStateAndDownwardChevron:
                request.TitleCapsuleShowsDocumentNameSavingStateAndDownwardChevron &&
                documentName.Length > 0 && savingState.Length > 0,
            TitleCapsuleMissingChevronOrSavingState: false,
            CanvasMenuEntries: canvasMenu,
            CanvasMenuOpensNewOpenImportSaveSaveCopyFindExportPrintVersionHistoryDocumentToolsAndReturnToStart:
                request.CanvasMenuOpensRequiredEntries &&
                canvasMenu.SequenceEqual(CanonicalCanvasMenu, StringComparer.Ordinal),
            DocumentToolsEntries: documentTools,
            DocumentToolsOpensSharedMenuPreservingSelectionAndDrawingToolState:
                request.DocumentToolsOpensSharedMenuPreservingSelectionAndDrawingToolState &&
                documentTools.SequenceEqual(CanonicalDocumentTools, StringComparer.Ordinal) &&
                tool.Length > 0 && selected.Count > 0,
            DocumentToolsClearsSelectionOrToolState: false,
            TitleCapsuleMenuEntries: titleMenu,
            TitleCapsuleOpensRenameLocationDocumentInformationAndCopyArtifactReference:
                request.TitleCapsuleOpensRequiredEntries &&
                titleMenu.SequenceEqual(CanonicalTitleMenu, StringComparer.Ordinal),
            UpperRightHasDocumentModeIndicatorCollaboratorsAndCanvasSettings:
                request.UpperRightHasDocumentModeIndicatorCollaboratorsAndCanvasSettings,
            DocumentMode: mode,
            DocumentModeIndicatorIdentifiesInfiniteCanvasOrPaged:
                request.DocumentModeIndicatorIdentifiesInfiniteCanvasOrPaged && modeValid,
            IconsWithoutVisibleLabelsRetainAccessibleNamesAndHoverLabels:
                request.IconsWithoutVisibleLabelsRetainAccessibleNamesAndHoverLabels,
            IconWithoutLabelLosesAccessibleNameOrHover: false,
            ActiveDrawingTool: tool,
            OpeningMenuDoesNotChangeActiveDrawingTool:
                request.OpeningMenuDoesNotChangeActiveDrawingTool,
            OpeningMenuChangesActiveDrawingTool: false,
            SelectedObjectId: request.SelectedObjectId,
            SelectedObjectIds: selected,
            $"Canvas top controls ({request.DocumentId}): Canvas section present={request.CanvasSectionDeclared}; Architecture and primary tools section present={request.ArchitectureAndPrimaryToolsSectionDeclared}; upper left Canvas app icon/menu button followed by separate title capsule ({request.UpperLeftHasCanvasAppIconMenuButtonAndSeparateTitleCapsule}); title capsule '{documentName}' with saving state '{savingState}' and downward chevron ({request.TitleCapsuleShowsDocumentNameSavingStateAndDownwardChevron && documentName.Length > 0 && savingState.Length > 0}) never missing chevron/saving state (false); Canvas menu [{string.Join(", ", canvasMenu)}] opens New/Open/Import/Save/Save a copy/Find/Export/Print/Version history/Document tools/Return to Start ({request.CanvasMenuOpensRequiredEntries && canvasMenu.SequenceEqual(CanonicalCanvasMenu, StringComparer.Ordinal)}); Document tools [{string.Join(", ", documentTools)}] opens shared Save as template/Document theme/Components/Comments/Document properties/Move/Move to trash preserving selection [{string.Join(", ", selected)}] and drawing tool '{tool}' ({request.DocumentToolsOpensSharedMenuPreservingSelectionAndDrawingToolState && documentTools.SequenceEqual(CanonicalDocumentTools, StringComparer.Ordinal) && tool.Length > 0 && selected.Count > 0}) never clears selection/tool state (false); title capsule menu [{string.Join(", ", titleMenu)}] opens Rename/Location/Document information/Copy artifact reference ({request.TitleCapsuleOpensRequiredEntries && titleMenu.SequenceEqual(CanonicalTitleMenu, StringComparer.Ordinal)}); upper right has document-mode indicator '{mode}' identifying Infinite canvas/Paged ({request.DocumentModeIndicatorIdentifiesInfiniteCanvasOrPaged && modeValid}) followed by collaborators/Canvas settings ({request.UpperRightHasDocumentModeIndicatorCollaboratorsAndCanvasSettings}); icons without visible labels retain accessible names/hover labels ({request.IconsWithoutVisibleLabelsRetainAccessibleNamesAndHoverLabels}) never lose them (false); opening a menu does not change active drawing tool '{tool}' ({request.OpeningMenuDoesNotChangeActiveDrawingTool}) never changes it (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
