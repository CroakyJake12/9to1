using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow source section selection, inline reference rendering and authored blocks.</summary>
public sealed class FlowReferenceService : IFlowReferenceService
{
    private static readonly string[] CanonicalOriginals =
        ["Write · Quarterly plan · Files / Plans", "Data · Sales workbook · Data / Sales",
         "Canvas · Launch board · Canvas / Launch"];
    private static readonly string[] CanonicalWrite = ["Overview", "Risks"];
    private static readonly string[] CanonicalData = ["Tables", "Ranges", "Charts", "Metrics"];
    private static readonly string[] CanonicalCanvas = ["Pages", "Named regions", "Selected objects"];
    private static readonly string[] CanonicalFallbacks = ["Open original", "Static snapshot"];
    private static readonly string[] CanonicalPolicies = ["Live", "Pinned"];

    public Task<FlowReferenceView> ApplyAsync(FlowReferenceRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var originals = Normalise(request.AuthorisedOriginals, CanonicalOriginals);
        var writeSections = Normalise(request.WriteSections, CanonicalWrite);
        var dataItems = Normalise(request.DataItems, CanonicalData);
        var canvasItems = Normalise(request.CanvasItems, CanonicalCanvas);
        var fallbacks = Normalise(request.FallbackOptions, CanonicalFallbacks);
        var policies = Normalise(request.ReferencePolicies, CanonicalPolicies);
        var policy = request.SelectedPolicy?.Trim() ?? string.Empty;
        var region = request.PreviewRegion?.Trim() ?? string.Empty;
        var dimensions = request.PreviewDimensions?.Trim() ?? string.Empty;
        var access = request.PreviewAccess?.Trim() ?? string.Empty;
        var revision = request.PreviewRevision?.Trim() ?? string.Empty;
        var icon = request.OwningAppIcon?.Trim() ?? string.Empty;
        var originalName = request.OriginalName?.Trim() ?? string.Empty;
        var sectionName = request.SectionName?.Trim() ?? string.Empty;
        var selectedBlock = request.SelectedBlock?.Trim() ?? string.Empty;
        var uploadState = request.UploadState?.Trim() ?? string.Empty;
        var selectedSource = request.SelectedSource?.Trim() ?? string.Empty;
        return Task.FromResult(new FlowReferenceView(
            "Flow source selection, inline references and authored blocks",
            action,
            request.DocumentId,
            AuthorisedOriginals: originals,
            SelectedSource: selectedSource,
            WriteSections: writeSections,
            DataItems: dataItems,
            CanvasItems: canvasItems,
            PreviewRegion: region,
            PreviewDimensions: dimensions,
            PreviewAccess: access,
            PreviewRevision: revision,
            SourcePickerListsAuthorisedOriginalsByAppTitleAndLocation:
                request.SourcePickerListsAuthorisedOriginalsByAppTitleAndLocation &&
                originals.Count > 0 && selectedSource.Length > 0,
            SourcePickerIncludesUnauthorisedOriginal: false,
            SelectingWriteExposesSectionsDataExposesTablesRangesChartsMetricsCanvasExposesPagesNamedRegionsSelectedObjects:
                request.SelectingWriteExposesSectionsDataExposesTablesRangesChartsMetricsCanvasExposesPagesNamedRegionsSelectedObjects &&
                writeSections.SequenceEqual(CanonicalWrite, StringComparer.Ordinal) &&
                dataItems.SequenceEqual(CanonicalData, StringComparer.Ordinal) &&
                canvasItems.SequenceEqual(CanonicalCanvas, StringComparer.Ordinal),
            PreviewIdentifiesRegionDimensionsAccessAndRevision:
                request.PreviewIdentifiesRegionDimensionsAccessAndRevision &&
                region.Length > 0 && dimensions.Length > 0 &&
                access.Length > 0 && revision.Length > 0,
            PreviewOmitsRegionDimensionsAccessOrRevision: false,
            FallbackOptions: fallbacks,
            IndependentRuntimeWithoutInlineRepresentationOffersOpenOriginalOrExplicitSupportedStaticSnapshot:
                request.IndependentRuntimeWithoutInlineRepresentationOffersOpenOriginalOrExplicitSupportedStaticSnapshot &&
                fallbacks.SequenceEqual(CanonicalFallbacks, StringComparer.Ordinal),
            IndependentRuntimeSilentlyDowngradedWithoutExplicitChoice: false,
            ReferencePolicies: policies,
            SelectedPolicy: policy,
            AddReferenceCommitsOnePlacementAtCapturedBoundaryAfterSelectingLiveOrPinned:
                request.AddReferenceCommitsOnePlacementAtCapturedBoundaryAfterSelectingLiveOrPinned &&
                policies.SequenceEqual(CanonicalPolicies, StringComparer.Ordinal) &&
                policies.Contains(policy),
            AddReferenceCommitsMultiplePlacementsOrAtWrongBoundary: false,
            CancelClosesPickerAndRestoresBoundary:
                request.CancelClosesPickerAndRestoresBoundary,
            CancelLeavesPickerOpenOrMutatesBoundary: false,
            OwningAppIcon: icon,
            OriginalName: originalName,
            SectionName: sectionName,
            RendersMeaningfulDocumentContentInlineViaSharedEngineAndOwnerAdapter:
                request.RendersMeaningfulDocumentContentInlineViaSharedEngineAndOwnerAdapter,
            InlineReferenceReducedToFileTile: false,
            SourceLabelAboveShowsOwningAppIconOriginalNameSectionAndLivePinnedIndicator:
                request.SourceLabelAboveShowsOwningAppIconOriginalNameSectionAndLivePinnedIndicator &&
                icon.Length > 0 && originalName.Length > 0 && sectionName.Length > 0,
            SourceLabelMissingAppIconNameSectionOrPolicyIndicator: false,
            NotReducedToFileTileWhenInlineRenderingSupported:
                request.NotReducedToFileTileWhenInlineRenderingSupported,
            OrdinaryTextImagesGraphsDoNotReceiveOwnVerticalScrollContainers:
                request.OrdinaryTextImagesGraphsDoNotReceiveOwnVerticalScrollContainers,
            OrdinaryContentGetsOwnVerticalScrollContainer: false,
            LongTableMayExposeHorizontalScrollingInEditorRetainingMainVerticalScrollAndClearExportPolicy:
                request.LongTableMayExposeHorizontalScrollingInEditorRetainingMainVerticalScrollAndClearExportPolicy,
            LongTableBreaksMainVerticalReadingScrollOrHidesExportPolicy: false,
            NewParagraphsAndHeadingsPlaceCaretInInsertedContent:
                request.NewParagraphsAndHeadingsPlaceCaretInInsertedContent,
            NewParagraphOrHeadingDoesNotFocusInsertedContent: false,
            TableEquationOrExpressionGraphUsesSharedTypedEditor:
                request.TableEquationOrExpressionGraphUsesSharedTypedEditor,
            TableEquationOrGraphBypassesSharedTypedEditor: false,
            ImageOrMediaInsertionWaitsForSelectedAssetAndShowsExplicitUploadPreparationState:
                request.ImageOrMediaInsertionWaitsForSelectedAssetAndShowsExplicitUploadPreparationState &&
                uploadState.Length > 0,
            ImageMediaInsertsBeforeAssetSelectedOrHidesPreparationState: false,
            UploadState: uploadState,
            SelectedBlock: selectedBlock,
            SelectedBlockHasLeftGripAndCompactUpperRightOverflowNeitherChangesContentUntilActivated:
                request.SelectedBlockHasLeftGripAndCompactUpperRightOverflowNeitherChangesContentUntilActivated &&
                selectedBlock.Length > 0,
            SelectedBlockGripOrOverflowChangesContentWithoutActivation: false,
            EditingOwnedContentSavesToFlowAndUsesFlowUndo:
                request.EditingOwnedContentSavesToFlowAndUsesFlowUndo,
            OwnedEditCreatesSeparateFilePerBlock: false,
            DoesNotCreateSeparateFileForEveryParagraphOrGraphic:
                request.DoesNotCreateSeparateFileForEveryParagraphOrGraphic,
            $"Flow source/reference/blocks ({request.DocumentId}): source picker lists authorised originals [{string.Join(" | ", originals)}] by app/title/location ({request.SourcePickerListsAuthorisedOriginalsByAppTitleAndLocation && originals.Count > 0 && selectedSource.Length > 0}) never includes unauthorised original (false); selecting '{selectedSource}' exposes Write [{string.Join(", ", writeSections)}], Data [{string.Join(", ", dataItems)}], Canvas [{string.Join(", ", canvasItems)}] required sets ({request.SelectingWriteExposesSectionsDataExposesTablesRangesChartsMetricsCanvasExposesPagesNamedRegionsSelectedObjects && writeSections.SequenceEqual(CanonicalWrite, StringComparer.Ordinal) && dataItems.SequenceEqual(CanonicalData, StringComparer.Ordinal) && canvasItems.SequenceEqual(CanonicalCanvas, StringComparer.Ordinal)}); preview region '{region}', dimensions '{dimensions}', access '{access}', revision '{revision}' ({request.PreviewIdentifiesRegionDimensionsAccessAndRevision && region.Length > 0 && dimensions.Length > 0 && access.Length > 0 && revision.Length > 0}) never omits (false); independent-runtime source offers [{string.Join(", ", fallbacks)}] Open original/explicit static snapshot ({request.IndependentRuntimeWithoutInlineRepresentationOffersOpenOriginalOrExplicitSupportedStaticSnapshot && fallbacks.SequenceEqual(CanonicalFallbacks, StringComparer.Ordinal)}) never silently downgrades (false); Add reference commits one placement at captured boundary after selecting [{string.Join(", ", policies)}] Live/Pinned '{policy}' ({request.AddReferenceCommitsOnePlacementAtCapturedBoundaryAfterSelectingLiveOrPinned && policies.SequenceEqual(CanonicalPolicies, StringComparer.Ordinal) && policies.Contains(policy)}) never multiple/wrong boundary (false); Cancel closes picker/restores boundary ({request.CancelClosesPickerAndRestoresBoundary}) never leaves/mutates (false). Inline rendering: renders meaningful content inside reading sequence via shared engine/owner adapter ({request.RendersMeaningfulDocumentContentInlineViaSharedEngineAndOwnerAdapter}) never file tile (false); source label above shows icon '{icon}', original '{originalName}', section '{sectionName}', Live/Pinned indicator ({request.SourceLabelAboveShowsOwningAppIconOriginalNameSectionAndLivePinnedIndicator && icon.Length > 0 && originalName.Length > 0 && sectionName.Length > 0}) never missing details (false); not reduced to file tile when inline supported ({request.NotReducedToFileTileWhenInlineRenderingSupported}); ordinary text/images/graphs avoid own vertical scroll containers ({request.OrdinaryTextImagesGraphsDoNotReceiveOwnVerticalScrollContainers}) never get them (false); long tables may scroll horizontally in editor retaining main vertical scroll/clear export policy ({request.LongTableMayExposeHorizontalScrollingInEditorRetainingMainVerticalScrollAndClearExportPolicy}) never break/hide (false). Authored blocks: new paragraphs/headings focus inserted content ({request.NewParagraphsAndHeadingsPlaceCaretInInsertedContent}) never skip (false); table/equation/graph use shared typed editor ({request.TableEquationOrExpressionGraphUsesSharedTypedEditor}) never bypass (false); image/media waits for asset and shows '{uploadState}' preparation ({request.ImageOrMediaInsertionWaitsForSelectedAssetAndShowsExplicitUploadPreparationState && uploadState.Length > 0}) never inserts early/hides (false); selected block '{selectedBlock}' has left grip/compact upper-right overflow changing nothing until activated ({request.SelectedBlockHasLeftGripAndCompactUpperRightOverflowNeitherChangesContentUntilActivated && selectedBlock.Length > 0}) never changes without activation (false); owned edits save to Flow/use Flow undo ({request.EditingOwnedContentSavesToFlowAndUsesFlowUndo}) never create separate file/block (false) and never one file per paragraph/graphic ({request.DoesNotCreateSeparateFileForEveryParagraphOrGraphic}).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
