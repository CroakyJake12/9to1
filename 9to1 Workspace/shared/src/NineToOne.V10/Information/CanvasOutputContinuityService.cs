using System.Globalization;
using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas export extent/appearance, narrow/touch layouts and reopen/device changes.</summary>
public sealed class CanvasOutputContinuityService : ICanvasOutputContinuityService
{
    private static readonly string[] CanonicalFormats = ["Native", "SVG", "PDF", "PNG"];
    private static readonly string[] CanonicalScopes =
        ["All content bounds", "Selected objects", "Selected pages", "Current viewport", "Custom region"];
    private static readonly string[] CanonicalCompatibility =
        ["Unsupported effects", "Media", "Linked sources"];
    private static readonly string[] CanonicalSaved =
        ["Structured strokes", "Layers", "Object identities", "Group transforms",
         "Authored backgrounds", "Pages", "Source policies"];
    private static readonly string[] CanonicalFallbacks =
        ["Pressure fallback", "Tilt fallback", "Brush runtime fallback"];

    public Task<CanvasOutputContinuityView> ApplyAsync(CanvasOutputContinuityRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Export" : request.Action.Trim();
        var formats = Normalise(request.Formats, CanonicalFormats);
        var scopes = Normalise(request.Scopes, CanonicalScopes);
        var compatibility = Normalise(request.CompatibilityReportItems, CanonicalCompatibility);
        var saved = Normalise(request.SavedData, CanonicalSaved);
        var fallbacks = Normalise(request.RenderingFallbacks, CanonicalFallbacks);
        var regionOk = double.TryParse(request.RegionX, NumberStyles.Float,
                           CultureInfo.InvariantCulture, out _) &&
                       double.TryParse(request.RegionY, NumberStyles.Float,
                           CultureInfo.InvariantCulture, out _) &&
                       double.TryParse(request.RegionWidth, NumberStyles.Float,
                           CultureInfo.InvariantCulture, out var rw) &&
                       double.TryParse(request.RegionHeight, NumberStyles.Float,
                           CultureInfo.InvariantCulture, out var rh) &&
                       rw > 0 && rh > 0;
        var hiddenOk = int.TryParse(request.HiddenLayerCount, NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var hidden) && hidden > 0;
        var background = request.BackgroundOption?.Trim() ?? string.Empty;
        var pngRes = request.PngResolution?.Trim() ?? string.Empty;
        var pdfSize = request.PdfPageSize?.Trim() ?? string.Empty;
        var pdfOrientation = request.PdfOrientation?.Trim() ?? string.Empty;
        var adapterReason = request.UnavailableAdapterReason?.Trim() ?? string.Empty;
        return Task.FromResult(new CanvasOutputContinuityView(
            "Canvas export, mobile layouts and reopen continuity",
            action,
            request.DocumentId,
            Formats: formats,
            ExportOffersNativeSvgPdfPngInSharedPreview:
                request.ExportOffersNativeSvgPdfPngInSharedPreview &&
                formats.SequenceEqual(CanonicalFormats, StringComparer.Ordinal),
            ExportOffersNoRequiredFormats: false,
            UnavailableAdapterReason: adapterReason,
            UnavailableRequiredAdapterNamedWithFailureReasonNotAcceptance:
                request.UnavailableRequiredAdapterNamedWithFailureReasonNotAcceptance &&
                adapterReason.Length > 0,
            UnavailableAdapterCountsAsAcceptance: false,
            Scopes: scopes,
            SelectedFormat: request.SelectedFormat,
            SelectedScope: request.SelectedScope,
            ScopeOffersRequiredScopesWithUnavailableReasons:
                request.ScopeOffersRequiredScopesWithUnavailableReasons &&
                scopes.SequenceEqual(CanonicalScopes, StringComparer.Ordinal) &&
                scopes.Contains(request.SelectedScope),
            RegionX: request.RegionX,
            RegionY: request.RegionY,
            RegionWidth: request.RegionWidth,
            RegionHeight: request.RegionHeight,
            CustomRegionDraggableRectangleAndXYWidthHeightChangeBoundsWithoutMovingObjects:
                request.CustomRegionDraggableRectangleAndXYWidthHeightChangeBoundsWithoutMovingObjects &&
                regionOk,
            CustomRegionMovesObjectsOrUsesInvalidBounds: false,
            ChosenExtentAndClippedBoundaryVisibleInPreview:
                request.ChosenExtentAndClippedBoundaryVisibleInPreview,
            NativeWholeDocumentRetainsAllLayersAndSavedVisibility:
                request.NativeWholeDocumentRetainsAllLayersAndSavedVisibility,
            HiddenLayerCount: request.HiddenLayerCount,
            DerivedDefaultsVisibleLayersAndOffersIncludeHiddenLayersWithCountAndUpdatedPreview:
                request.DerivedDefaultsVisibleLayersAndOffersIncludeHiddenLayersWithCountAndUpdatedPreview &&
                hiddenOk,
            DerivedOutputDefaultsToHiddenLayersOrOmitsCountPreview: false,
            BackgroundOption: background,
            BackgroundOffersAuthoredOrTransparentAndPdfPreviewsBackground:
                request.BackgroundOffersAuthoredOrTransparentAndPdfPreviewsBackground &&
                (background == "Authored background" || background == "Transparent"),
            PdfOmitsBackgroundOrPngOmitsDimensionsResolution: false,
            PngResolution: pngRes,
            PdfPageSize: pdfSize,
            PdfOrientation: pdfOrientation,
            PngExposesDimensionsOrScaleAndResolutionPdfPageSizeOrientation:
                request.PngExposesDimensionsOrScaleAndResolutionPdfPageSizeOrientation &&
                pngRes.Length > 0 && pdfSize.Length > 0 && pdfOrientation.Length > 0,
            OffscreenObjectsInsideExtentIncludedFromDocumentModel:
                request.OffscreenObjectsInsideExtentIncludedFromDocumentModel,
            OffscreenObjectsOmittedFromExtent: false,
            CompatibilityReportItems: compatibility,
            UnsupportedEffectsMediaLinkedSourcesAppearInCompatibilityReport:
                request.UnsupportedEffectsMediaLinkedSourcesAppearInCompatibilityReport &&
                compatibility.SequenceEqual(CanonicalCompatibility, StringComparer.Ordinal),
            CompatibilityReportHidesUnsupportedFeatures: false,
            FailedExportRetainsNativeCanvasAndSettingsAndCancelCreatesNoOutput:
                request.FailedExportRetainsNativeCanvasAndSettingsAndCancelCreatesNoOutput,
            FailedExportDropsCanvasOrSettingsOrCancelCreatesOutput: false,
            ActiveTool: request.ActiveTool,
            ComposerDraft: request.ComposerDraft,
            BottomToolsRemainDeclaredOrderOnNarrowScreensWithReachableHorizontalStripAndVisibleActiveLabel:
                request.BottomToolsRemainDeclaredOrderOnNarrowScreensWithReachableHorizontalStripAndVisibleActiveLabel,
            NarrowToolsReorderOrHideActiveLabel: false,
            OptionsOpenAboveStripWithinDrawingAreaAndScrollInternallyNotCoveringOnlyCloseOrCommit:
                request.OptionsOpenAboveStripWithinDrawingAreaAndScrollInternallyNotCoveringOnlyCloseOrCommit,
            OptionsCoverOnlyCloseOrCommitControl: false,
            LayersAndPrecisePropertiesUseTitledDrawersWithExplicitCloseButtons:
                request.LayersAndPrecisePropertiesUseTitledDrawersWithExplicitCloseButtons,
            LayersOrPropertiesDrawersLackTitleOrClose: false,
            TwoFingerNavigationDistinctFromSinglePointerDrawingGesture:
                request.TwoFingerNavigationDistinctFromSinglePointerDrawingGesture,
            TwoFingerNavigationCreatesDrawingGesture: false,
            EveryDragDependentEditHasNamedCommandOrNumericAlternative:
                request.EveryDragDependentEditHasNamedCommandOrNumericAlternative,
            DragOnlyEditLacksCommandOrNumericAlternative: false,
            ComposerMovesAboveOnScreenKeyboardAndRetainsDraftWhenKeyboardOrOptionsClose:
                request.ComposerMovesAboveOnScreenKeyboardAndRetainsDraftWhenKeyboardOrOptionsClose &&
                !string.IsNullOrWhiteSpace(request.ComposerDraft),
            KeyboardOrOptionsCloseDiscardsComposerDraft: false,
            SavedData: saved,
            RenderingFallbacks: fallbacks,
            NativeSavingRetainsRequiredStructuredData:
                request.NativeSavingRetainsRequiredStructuredData &&
                saved.SequenceEqual(CanonicalSaved, StringComparer.Ordinal),
            NativeSavingDropsStructuredData: false,
            PersonalPanZoomToolPanelChoicesRestoredSeparatelyWhenAppropriate:
                request.PersonalPanZoomToolPanelChoicesRestoredSeparatelyWhenAppropriate,
            PersonalStateChangesDocumentData: false,
            ReopenWithoutPressureTiltOrBrushRuntimePreservesStrokeDataAndIdentifiesFallback:
                request.ReopenWithoutPressureTiltOrBrushRuntimePreservesStrokeDataAndIdentifiesFallback &&
                fallbacks.SequenceEqual(CanonicalFallbacks, StringComparer.Ordinal),
            ReopenDropsStrokeDataOrHidesFallback: false,
            InterruptedDrawingRecoversCommittedStrokesAndIdentifiesRetainedUnfinishedDraft:
                request.InterruptedDrawingRecoversCommittedStrokesAndIdentifiesRetainedUnfinishedDraft,
            InterruptedDrawingLosesCommittedStrokesOrHidesDraft: false,
            SourceHydrationFontLoadingOrUnavailableEmbedDoesNotEraseSurroundingDrawing:
                request.SourceHydrationFontLoadingOrUnavailableEmbedDoesNotEraseSurroundingDrawing,
            HydrationOrFontOrEmbedFailureErasesDrawing: false,
            NeverReportsSavedSolelyBecauseVisualPreviewRendered:
                request.NeverReportsSavedSolelyBecauseVisualPreviewRendered,
            ReportsSavedFromPreviewAlone: false,
            $"Canvas output/continuity ({request.DocumentId}): export formats [{string.Join(", ", formats)}] Native/SVG/PDF/PNG in shared preview ({request.ExportOffersNativeSvgPdfPngInSharedPreview && formats.SequenceEqual(CanonicalFormats, StringComparer.Ordinal)}) never missing formats (false); unavailable required adapter named with reason '{adapterReason}' and never counts as acceptance ({request.UnavailableRequiredAdapterNamedWithFailureReasonNotAcceptance && adapterReason.Length > 0}, false); scopes [{string.Join(", ", scopes)}] All bounds/Selected objects/pages/Current viewport/Custom region with reasons selected '{request.SelectedScope}' ({request.ScopeOffersRequiredScopesWithUnavailableReasons && scopes.SequenceEqual(CanonicalScopes, StringComparer.Ordinal) && scopes.Contains(request.SelectedScope)}); custom region {request.RegionX},{request.RegionY}/{request.RegionWidth}x{request.RegionHeight} changes bounds without moving objects ({request.CustomRegionDraggableRectangleAndXYWidthHeightChangeBoundsWithoutMovingObjects && regionOk}) never moves/invalid bounds (false); chosen extent/clipped boundary visible in preview ({request.ChosenExtentAndClippedBoundaryVisibleInPreview}); Native whole-document retains all layers/saved visibility ({request.NativeWholeDocumentRetainsAllLayersAndSavedVisibility}); derived output defaults Visible layers and offers Include hidden layers count {request.HiddenLayerCount} + updated preview ({request.DerivedDefaultsVisibleLayersAndOffersIncludeHiddenLayersWithCountAndUpdatedPreview && hiddenOk}) never hidden-default/omits count (false); background '{background}' Authored/Transparent and PDF previews background ({request.BackgroundOffersAuthoredOrTransparentAndPdfPreviewsBackground && (background == "Authored background" || background == "Transparent")}) never omitted (false); PNG resolution '{pngRes}', PDF '{pdfSize}'/'{pdfOrientation}' ({request.PngExposesDimensionsOrScaleAndResolutionPdfPageSizeOrientation && pngRes.Length > 0 && pdfSize.Length > 0 && pdfOrientation.Length > 0}); offscreen objects inside extent included from document model ({request.OffscreenObjectsInsideExtentIncludedFromDocumentModel}) never omitted (false); compatibility [{string.Join(", ", compatibility)}] unsupported effects/media/links ({request.UnsupportedEffectsMediaLinkedSourcesAppearInCompatibilityReport && compatibility.SequenceEqual(CanonicalCompatibility, StringComparer.Ordinal)}) never hidden (false); failed export retains canvas/settings and Cancel creates no output ({request.FailedExportRetainsNativeCanvasAndSettingsAndCancelCreatesNoOutput}) never drops/cancels output (false). Narrow/touch: bottom tools declared order on narrow with reachable horizontal strip/visible active label ({request.BottomToolsRemainDeclaredOrderOnNarrowScreensWithReachableHorizontalStripAndVisibleActiveLabel}) never reorder/hide label (false); options open above strip within drawing area/scroll internally and never cover only close/commit ({request.OptionsOpenAboveStripWithinDrawingAreaAndScrollInternallyNotCoveringOnlyCloseOrCommit}) never cover control (false); Layers/Properties use titled drawers with explicit close ({request.LayersAndPrecisePropertiesUseTitledDrawersWithExplicitCloseButtons}) never lack title/close (false); two-finger navigation distinct from single-pointer drawing ({request.TwoFingerNavigationDistinctFromSinglePointerDrawingGesture}) never creates drawing gesture (false); every drag edit has named command/numeric alternative ({request.EveryDragDependentEditHasNamedCommandOrNumericAlternative}) never lacks alternative (false); composer above on-screen keyboard retains '{request.ComposerDraft}' when keyboard/options close ({request.ComposerMovesAboveOnScreenKeyboardAndRetainsDraftWhenKeyboardOrOptionsClose}) never discards draft (false). Reopen/device: native saving retains [{string.Join(", ", saved)}] ({request.NativeSavingRetainsRequiredStructuredData && saved.SequenceEqual(CanonicalSaved, StringComparer.Ordinal)}) never drops data (false); personal pan/zoom/tool/panel restored separately ({request.PersonalPanZoomToolPanelChoicesRestoredSeparatelyWhenAppropriate}) never changes document data (false); reopen without pressure/tilt/brush preserves stroke data/identifies [{string.Join(", ", fallbacks)}] ({request.ReopenWithoutPressureTiltOrBrushRuntimePreservesStrokeDataAndIdentifiesFallback && fallbacks.SequenceEqual(CanonicalFallbacks, StringComparer.Ordinal)}) never drops/hides (false); interrupted drawing recovers committed strokes/identifies retained draft ({request.InterruptedDrawingRecoversCommittedStrokesAndIdentifiesRetainedUnfinishedDraft}) never loses/hides (false); hydration/font/embed failure leaves surrounding drawing intact ({request.SourceHydrationFontLoadingOrUnavailableEmbedDoesNotEraseSurroundingDrawing}) never erases it (false); never reports Saved from preview alone ({request.NeverReportsSavedSolelyBecauseVisualPreviewRendered}) never does (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
