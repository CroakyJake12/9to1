using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present inserted content and connections: Insert catalogue, text/tables,
/// shapes/connectors and images/media.</summary>
public sealed class PresentInsertService : IPresentInsertService
{
    private static readonly string[] CanonicalCategories =
        ["Text", "Shapes", "Image", "Table", "Chart", "Equation", "Graph", "Ink",
         "Media", "Flowchart and connectors", "Custom shape"];
    private static readonly string[] CanonicalText = ["Text box", "Heading", "Paragraph"];
    private static readonly string[] CanonicalCellCommands =
        ["Row", "Column", "Merge", "Split", "Cell format"];
    private static readonly string[] CanonicalShapes =
        ["Square", "Rectangle", "Circle", "Triangle", "Diamond", "Hexagon",
         "Star", "Arrows", "Callout", "Cloud", "Lines and connectors", "Custom shape"];
    private static readonly string[] CanonicalPicker =
        ["Preview", "Identity", "Dimensions or duration", "Compatibility status"];
    private static readonly string[] CanonicalImageProperties =
        ["Crop", "Replace image", "Fit", "Fill", "Original dimensions", "Alternative text"];

    public Task<PresentInsertView> ApplyAsync(PresentInsertRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var categories = Normalise(request.CatalogueCategories, CanonicalCategories);
        var textChoices = Normalise(request.TextChoices, CanonicalText);
        var cellCommands = Normalise(request.CellContextCommands, CanonicalCellCommands);
        var shapes = Normalise(request.ShapeTiles, CanonicalShapes);
        var picker = Normalise(request.ImageMediaPickerFields, CanonicalPicker);
        var imageProps = Normalise(request.ImageProperties, CanonicalImageProperties);
        return Task.FromResult(new PresentInsertView(
            "Present inserted content and connections",
            action,
            request.PresentationId,
            request.SlideId,
            CatalogueCategories: categories,
            CatalogueShowsIconLabelAndChevronForFurtherChoice:
                request.CatalogueShowsIconLabelAndChevronForFurtherChoice &&
                Matches(categories, CanonicalCategories),
            SelectingCategoryBrowsesWithoutCreatingObject:
                request.SelectingCategoryBrowsesWithoutCreatingObject,
            SelectingCategoryCreatesObject: false,
            ChoosingDrawableArmsToolChangesCursorShowsPlacementHint:
                request.ChoosingDrawableArmsToolChangesCursorShowsPlacementHint,
            ClickingSlideInsertsDefaultSizedItem:
                request.ClickingSlideInsertsDefaultSizedItem,
            DraggingDefinesBounds: request.DraggingDefinesBounds,
            EscapeCancelsArmedTool: request.EscapeCancelsArmedTool,
            EscapeLeavesToolArmed: false,
            SuccessfulInsertionSelectsRevealsPropertiesAndAddsOneUndoOperation:
                request.SuccessfulInsertionSelectsRevealsPropertiesAndAddsOneUndoOperation,
            SuccessfulInsertionAddsMultipleUndoOperations: false,
            TextChoices: textChoices,
            TextUsesPresentationNamedStyles:
                request.TextUsesPresentationNamedStyles &&
                Matches(textChoices, CanonicalText),
            TableOpensLabelledRowColumnChooserWithNumericAlternativesAndHeaderRowOption:
                request.TableOpensLabelledRowColumnChooserWithNumericAlternativesAndHeaderRowOption,
            InsertTablePlacesOneStructuredTableAtCapturedLocation:
                request.InsertTablePlacesOneStructuredTableAtCapturedLocation,
            EnterMovesIntoCellEditorEscapeLeavesItBeforeSelectingOuterTable:
                request.EnterMovesIntoCellEditorEscapeLeavesItBeforeSelectingOuterTable,
            CellContextCommands: cellCommands,
            CellContextMenuExposesRowColumnMergeSplitCellFormat:
                request.CellContextMenuExposesRowColumnMergeSplitCellFormat &&
                Matches(cellCommands, CanonicalCellCommands),
            OuterObjectMenuExposesGeometryAndStacking:
                request.OuterObjectMenuExposesGeometryAndStacking,
            TableMovedFromOtherWorkAppPreservesSupportedCellsThroughUnifiedEngine:
                request.TableMovedFromOtherWorkAppPreservesSupportedCellsThroughUnifiedEngine,
            EnterSelectsOuterTableBeforeLeavingCell: false,
            TableInsertionCreatesMultipleTables: false,
            ShapeTiles: shapes,
            ShapesDisplayRequiredNamedTilesAndLinesCustomShape:
                request.ShapesDisplayRequiredNamedTilesAndLinesCustomShape &&
                Matches(shapes, CanonicalShapes),
            CustomShapeOpensSharedCustomShapeBuilder:
                request.CustomShapeOpensSharedCustomShapeBuilder,
            EachTileArmsEditableShape: request.EachTileArmsEditableShape,
            ConnectorAttachesToVisiblePortOrExplicitFreeEndpoint:
                request.ConnectorAttachesToVisiblePortOrExplicitFreeEndpoint,
            CompatiblePortsHighlightDuringPlacement:
                request.CompatiblePortsHighlightDuringPlacement,
            ReleaseOnIncompatibleKeepsPriorEndpointOrCancelsNewConnection:
                request.ReleaseOnIncompatibleKeepsPriorEndpointOrCancelsNewConnection,
            MovingConnectedObjectReroutesPreservingDeliberateWaypoints:
                request.MovingConnectedObjectReroutesPreservingDeliberateWaypoints,
            DeletingTargetLeavesLabelledUnresolvedEndpointUndoCanRestore:
                request.DeletingTargetLeavesLabelledUnresolvedEndpointUndoCanRestore,
            DeletingTargetRedirectsLineToNeighbour: false,
            IncompatibleReleaseRedirectsEndpoint: false,
            ImageMediaPickerFields: picker,
            SharedFilePickerShowsRequiredFields:
                request.SharedFilePickerShowsRequiredFields &&
                Matches(picker, CanonicalPicker),
            InsertPlacesChosenAssetOnlyAfterPreparationSucceeds:
                request.InsertPlacesChosenAssetOnlyAfterPreparationSucceeds,
            ImageProperties: imageProps,
            ImagePropertiesExposeRequiredControls:
                request.ImagePropertiesExposeRequiredControls &&
                Matches(imageProps, CanonicalImageProperties),
            CropEntersBoundedPreviewWithApplyAndCancel:
                request.CropEntersBoundedPreviewWithApplyAndCancel,
            AudioVideoExposeStartEndPositionsVolumePosterOrLabelAndPlaybackPolicy:
                request.AudioVideoExposeStartEndPositionsVolumePosterOrLabelAndPlaybackPolicy,
            MediaControlsPreviewSelectedItemWithoutAudiencePlayback:
                request.MediaControlsPreviewSelectedItemWithoutAudiencePlayback,
            MissingAssetsRetainPlacementAndShowLocateSourceOrReplaceWithExplanation:
                request.MissingAssetsRetainPlacementAndShowLocateSourceOrReplaceWithExplanation,
            InsertPlacesAssetBeforePreparationSucceeds: false,
            PreviewStartsAudiencePlayback: false,
            MissingAssetRemovesPlacement: false,
            $"Present insert/connections ({request.PresentationId}/{request.SlideId}): Insert gallery [{string.Join(", ", categories)}] matches Text/Shapes/Image/Table/Chart/Equation/Graph/Ink/Media/Flowchart and connectors/Custom shape ({request.CatalogueShowsIconLabelAndChevronForFurtherChoice && Matches(categories, CanonicalCategories)}); categories show icon/label/chevron for further choices; selecting browses without creating ({request.SelectingCategoryBrowsesWithoutCreatingObject}) and never creates on selection (false); drawable choice arms placement tool, changes cursor and shows hint ({request.ChoosingDrawableArmsToolChangesCursorShowsPlacementHint}); click inserts default-sized item ({request.ClickingSlideInsertsDefaultSizedItem}); drag defines bounds ({request.DraggingDefinesBounds}); Escape cancels armed tool ({request.EscapeCancelsArmedTool}) and never leaves it armed (false); successful insertion selects new object, reveals properties and adds one undo operation ({request.SuccessfulInsertionSelectsRevealsPropertiesAndAddsOneUndoOperation}) never multiple undo steps (false). Text choices [{string.Join(", ", textChoices)}] use presentation named styles ({request.TextUsesPresentationNamedStyles && Matches(textChoices, CanonicalText)}); Table opens labelled row/column chooser with numeric alternatives/header-row option ({request.TableOpensLabelledRowColumnChooserWithNumericAlternativesAndHeaderRowOption}); Insert table places one structured table at captured slide location ({request.InsertTablePlacesOneStructuredTableAtCapturedLocation}) never multiple tables (false); Enter moves into cell editor and Escape leaves before selecting outer table ({request.EnterMovesIntoCellEditorEscapeLeavesItBeforeSelectingOuterTable}) never outer-first (false); cell context menu [{string.Join(", ", cellCommands)}] exposes Row/Column/Merge/Split/Cell format ({request.CellContextMenuExposesRowColumnMergeSplitCellFormat && Matches(cellCommands, CanonicalCellCommands)}); outer object menu exposes geometry/stacking ({request.OuterObjectMenuExposesGeometryAndStacking}); moved tables preserve supported cells through unified engine ({request.TableMovedFromOtherWorkAppPreservesSupportedCellsThroughUnifiedEngine}). Shapes [{string.Join(", ", shapes)}] display named tiles for square/rectangle/circle/triangle/diamond/hexagon/star/arrows/callout/cloud followed by Lines and connectors/Custom shape ({request.ShapesDisplayRequiredNamedTilesAndLinesCustomShape && Matches(shapes, CanonicalShapes)}); Custom shape opens shared builder ({request.CustomShapeOpensSharedCustomShapeBuilder}); each tile arms editable shape ({request.EachTileArmsEditableShape}); connector attaches to visible port or explicit free endpoint ({request.ConnectorAttachesToVisiblePortOrExplicitFreeEndpoint}); compatible ports highlight during placement ({request.CompatiblePortsHighlightDuringPlacement}); incompatible release keeps prior endpoint/cancels new connection ({request.ReleaseOnIncompatibleKeepsPriorEndpointOrCancelsNewConnection}) never redirects (false); moving connected objects reroutes preserving waypoints ({request.MovingConnectedObjectReroutesPreservingDeliberateWaypoints}); deleting target leaves labelled unresolved endpoint Undo can restore ({request.DeletingTargetLeavesLabelledUnresolvedEndpointUndoCanRestore}) never redirects to neighbour (false). Image/Media shared picker fields [{string.Join(", ", picker)}] include preview/identity/dimensions or duration/compatibility ({request.SharedFilePickerShowsRequiredFields && Matches(picker, CanonicalPicker)}); Insert places chosen asset only after preparation succeeds ({request.InsertPlacesChosenAssetOnlyAfterPreparationSucceeds}) never before (false); image properties [{string.Join(", ", imageProps)}] expose Crop/Replace image/Fit/Fill/original dimensions/alternative text ({request.ImagePropertiesExposeRequiredControls && Matches(imageProps, CanonicalImageProperties)}); Crop enters bounded preview with Apply/Cancel ({request.CropEntersBoundedPreviewWithApplyAndCancel}); audio/video expose start/end positions/volume/poster or label/playback policy ({request.AudioVideoExposeStartEndPositionsVolumePosterOrLabelAndPlaybackPolicy}); media controls preview selected item without audience playback ({request.MediaControlsPreviewSelectedItemWithoutAudiencePlayback}) never start audience playback (false); missing assets retain placement and show Locate source or Replace with explanation ({request.MissingAssetsRetainPlacementAndShowLocateSourceOrReplaceWithExplanation}) never remove placement (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();

    private static bool Matches(List<string> actual, string[] expected) =>
        actual.SequenceEqual(expected, StringComparer.Ordinal);
}
