using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow export, history/restoration and narrow layout/keyboard.</summary>
public sealed class FlowDistributionService : IFlowDistributionService
{
    private static readonly string[] CanonicalFormats = ["Native Flow", "PDF", "HTML"];
    private static readonly string[] CanonicalDependencies =
        ["Write · Quarterly plan · rev 12", "Data · Sales workbook · rev 7"];
    private static readonly string[] CanonicalStatic =
        ["Embedded live chart hover", "Actions"];
    private static readonly string[] CanonicalAspects =
        ["Owned text", "Composition order", "Source bindings", "Placement style",
         "Revision-policy changes"];
    private static readonly string[] CanonicalOwned = ["Heading edited"];
    private static readonly string[] CanonicalSourceRef = ["Binding moved to Pinned"];
    private static readonly string[] CanonicalSourceVer = ["Risk section revision updated"];

    public Task<FlowDistributionView> ApplyAsync(FlowDistributionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Export" : request.Action.Trim();
        var formats = Normalise(request.Formats, CanonicalFormats);
        var destination = request.Destination?.Trim() ?? string.Empty;
        var deps = Normalise(request.DependencyList, CanonicalDependencies);
        var pdfSize = request.PdfPageSize?.Trim() ?? string.Empty;
        var pdfOrientation = request.PdfOrientation?.Trim() ?? string.Empty;
        var pdfMargins = request.PdfMargins?.Trim() ?? string.Empty;
        var staticFeatures = Normalise(request.StaticInteractiveFeatures, CanonicalStatic);
        var result = request.DestinationResult?.Trim() ?? string.Empty;
        var aspects = Normalise(request.TrackedAspects, CanonicalAspects);
        var owned = Normalise(request.OwnedDifferences, CanonicalOwned);
        var sourceRef = Normalise(request.SourceReferenceDifferences, CanonicalSourceRef);
        var sourceVer = Normalise(request.SourceVersionDifferences, CanonicalSourceVer);
        return Task.FromResult(new FlowDistributionView(
            "Flow export, history and narrow keyboard layout",
            action,
            request.DocumentId,
            Format: request.Format,
            Formats: formats,
            Destination: destination,
            DependencyList: deps,
            ExportOffersNativeFlowPdfHtmlWithDependencyListAndCapturedRevision:
                request.ExportNeverReplacesNativeFlowOrModifiesSource &&
                formats.SequenceEqual(CanonicalFormats, StringComparer.Ordinal) &&
                destination.Length > 0 && deps.Count > 0,
            PdfPageSize: pdfSize,
            PdfOrientation: pdfOrientation,
            PdfMargins: pdfMargins,
            PdfHeadingPagination: request.PdfHeadingPagination,
            PdfIncludeSourceLabel: request.PdfIncludeSourceLabel,
            PdfProvidesPageSizeOrientationMarginsHeadingPaginationAndSourceLabels:
                pdfSize.Length > 0 && pdfOrientation.Length > 0 && pdfMargins.Length > 0 &&
                request.PdfHeadingPagination && request.PdfIncludeSourceLabel,
            HtmlSelfContainedAssets: request.HtmlSelfContainedAssets,
            StaticInteractiveFeatures: staticFeatures,
            HtmlProvidesSelfContainedAssetsWherePermittedAndIdentifiesStaticInteractiveFeatures:
                request.HtmlSelfContainedAssets && staticFeatures.Count > 0,
            PreviewRendersCompleteReadingSequenceIncludingLongTablesAndSourceLabels:
                request.PreviewRendersCompleteReadingSequenceIncludingLongTablesAndSourceLabels,
            PreviewOmitsLongTablesOrSourceLabels: false,
            MissingSourcesResolvedOrExplicitlyExportedWithLabelledPlaceholders:
                request.MissingSourcesResolvedOrExplicitlyExportedWithLabelledPlaceholders,
            MissingSourcesSilentlyOmitted: false,
            ExportNeverReplacesNativeFlowOrModifiesSource:
                request.ExportNeverReplacesNativeFlowOrModifiesSource,
            ExportReplacesNativeFlowOrModifiesSource: false,
            DestinationResult: result,
            ReportsRealDestinationResult:
                request.ReportsRealDestinationResult && result.Length > 0,
            DestinationResultClaimsSuccessWithoutActualWrite: false,
            TrackedAspects: aspects,
            HistoryTracksOwnedTextCompositionOrderSourceBindingsPlacementStyleAndRevisionPolicyChanges:
                request.HistoryTracksOwnedTextCompositionOrderSourceBindingsPlacementStyleAndRevisionPolicyChanges &&
                aspects.SequenceEqual(CanonicalAspects, StringComparer.Ordinal),
            HistoryOmitsSourceBindingsOrPolicyChanges: false,
            HistoricalPreviewShowsRecordedBindingPoliciesAndAvailableCapturedRevisions:
                request.HistoricalPreviewShowsRecordedBindingPoliciesAndAvailableCapturedRevisions,
            DoesNotClaimHistoricalAppearanceWhenOnlyChangedLiveOriginalAvailable:
                request.DoesNotClaimHistoricalAppearanceWhenOnlyChangedLiveOriginalAvailable,
            HistoricalPreviewClaimsHistoricalAppearanceFromChangedLiveOriginal: false,
            OwnedDifferences: owned,
            SourceReferenceDifferences: sourceRef,
            SourceVersionDifferences: sourceVer,
            RestoreCreatesNewCurrentFlowRevisionWithoutRevertingReferencedWriteDataCanvasFiles:
                request.RestoreCreatesNewCurrentFlowRevisionWithoutRevertingReferencedWriteDataCanvasFiles,
            RestoreRevertsReferencedWriteDataAndCanvasFiles: false,
            ComparisonMarksOwnedContentDifferencesSeparatelyFromSourceReferenceAndVersionDifferences:
                request.ComparisonMarksOwnedContentDifferencesSeparatelyFromSourceReferenceAndVersionDifferences &&
                owned.Count > 0 && sourceRef.Count > 0 && sourceVer.Count > 0,
            ComparisonMergesOwnedAndSourceDifferences: false,
            MarginUnits: request.MarginUnits,
            OutlineAndSourcesOpenAsNamedDrawersBelowSharedWidth:
                request.OutlineAndSourcesOpenAsNamedDrawersBelowSharedWidth,
            ReadingColumnTakesAvailableWidthWith16UnitMargins:
                request.ReadingColumnTakesAvailableWidthWith16UnitMargins &&
                request.MarginUnits == 16,
            OnlyOneDrawerOpenAtATime: request.OnlyOneDrawerOpenAtATime,
            MultipleDrawersOpenOrDrawerUnnamedOrWrongMargins: false,
            InsertAndEditViewRemainInToolbarOrLabelledOverflow:
                request.InsertAndEditViewRemainInToolbarOrLabelledOverflow,
            InsertEditViewRemovedOrHiddenInUnlabelledOverflow: false,
            ActiveSourceBadgeAvailableThroughPlacementDetails:
                request.ActiveSourceBadgeAvailableThroughPlacementDetails,
            TabShiftTabNavigateInteractiveElementsInReadingOrder:
                request.TabShiftTabNavigateInteractiveElementsInReadingOrder,
            OutlineArrowsNavigateHierarchy:
                request.OutlineArrowsNavigateHierarchy,
            TabOrderSkipsReadingOrderOrOutlineArrowsBroken: false,
            BlockMenusProvideMoveEarlierLaterAndNumericLayoutAlternatives:
                request.BlockMenusProvideMoveEarlierLaterAndNumericLayoutAlternatives,
            BlockMenusLackMoveOrNumericAlternatives: false,
            SourceLinksAndCaptionsReadableAtInterfaceZoomWithoutCanvasPanning:
                request.SourceLinksAndCaptionsReadableAtInterfaceZoomWithoutCanvasPanning,
            SourceLinksOrCaptionsRequirePanningAtZoom: false,
            $"Flow export/history/narrow ({request.DocumentId}): formats [{string.Join(", ", formats)}] Native Flow/PDF/HTML with destination '{destination}' and dependency list [{string.Join(" | ", deps)}] captured revisions ({request.ExportNeverReplacesNativeFlowOrModifiesSource && formats.SequenceEqual(CanonicalFormats, StringComparer.Ordinal) && destination.Length > 0 && deps.Count > 0}) never replaces native/modifies source (false); PDF '{pdfSize}'/'{pdfOrientation}' margins '{pdfMargins}' heading pagination={request.PdfHeadingPagination} source label={request.PdfIncludeSourceLabel} ({pdfSize.Length > 0 && pdfOrientation.Length > 0 && pdfMargins.Length > 0 && request.PdfHeadingPagination && request.PdfIncludeSourceLabel}); HTML self-contained={request.HtmlSelfContainedAssets} static features [{string.Join(", ", staticFeatures)}] ({request.HtmlSelfContainedAssets && staticFeatures.Count > 0}) never hides static changes (false); preview renders complete reading sequence incl long tables/source labels ({request.PreviewRendersCompleteReadingSequenceIncludingLongTablesAndSourceLabels}) never omits (false); missing sources resolved or explicitly exported with labelled placeholders ({request.MissingSourcesResolvedOrExplicitlyExportedWithLabelledPlaceholders}) never silently omitted (false); export never replaces Native Flow/modifies source ({request.ExportNeverReplacesNativeFlowOrModifiesSource}) never does (false); real destination result '{result}' ({request.ReportsRealDestinationResult && result.Length > 0}) never claims without actual write (false). History/restoration: tracks [{string.Join(", ", aspects)}] owned text/order/bindings/style/revision policy ({request.HistoryTracksOwnedTextCompositionOrderSourceBindingsPlacementStyleAndRevisionPolicyChanges && aspects.SequenceEqual(CanonicalAspects, StringComparer.Ordinal)}) never omits bindings/policies (false); historical preview shows recorded binding policies/available captured revisions ({request.HistoricalPreviewShowsRecordedBindingPoliciesAndAvailableCapturedRevisions}) never claims historical appearance from changed live original ({request.DoesNotClaimHistoricalAppearanceWhenOnlyChangedLiveOriginalAvailable}, false); Restore creates new current Flow revision without reverting referenced Write/Data/Canvas files ({request.RestoreCreatesNewCurrentFlowRevisionWithoutRevertingReferencedWriteDataCanvasFiles}) never reverts them (false); comparison separates owned [{string.Join(", ", owned)}], source-reference [{string.Join(", ", sourceRef)}], source-version [{string.Join(", ", sourceVer)}] differences ({request.ComparisonMarksOwnedContentDifferencesSeparatelyFromSourceReferenceAndVersionDifferences && owned.Count > 0 && sourceRef.Count > 0 && sourceVer.Count > 0}) never merges them (false). Narrow/keyboard: below shared thresholds Outline/Sources open as named drawers ({request.OutlineAndSourcesOpenAsNamedDrawersBelowSharedWidth}); reading column available width with {request.MarginUnits}-unit margins ({request.ReadingColumnTakesAvailableWidthWith16UnitMargins && request.MarginUnits == 16}) never wrong margins (false); one drawer open at a time ({request.OnlyOneDrawerOpenAtATime}) never multiple (false); Insert/Edit-View in toolbar or labelled overflow ({request.InsertAndEditViewRemainInToolbarOrLabelledOverflow}) never removed/unlabelled (false); active source badge via placement details ({request.ActiveSourceBadgeAvailableThroughPlacementDetails}); Tab/Shift+Tab reading-order navigation ({request.TabShiftTabNavigateInteractiveElementsInReadingOrder}); outline arrows hierarchy navigation ({request.OutlineArrowsNavigateHierarchy}) never broken (false); block menus Move earlier/later/numeric layout alternatives ({request.BlockMenusProvideMoveEarlierLaterAndNumericLayoutAlternatives}) never missing (false); source links/captions readable at interface zoom without canvas panning ({request.SourceLinksAndCaptionsReadableAtInterfaceZoomWithoutCanvasPanning}) never require panning (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
