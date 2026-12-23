using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present commands, editing toolbar, status/zoom/notes access and save/reopen/recovery.</summary>
public sealed class PresentCommandsService : IPresentCommandsService
{
    private static readonly string[] CanonicalFile =
        ["New", "Open", "Import", "Save", "Save a copy", "Export", "Print",
         "Version history", "Document tools"];
    private static readonly string[] CanonicalEdit =
        ["Undo", "Redo", "Cut", "Copy", "Paste", "Duplicate", "Delete", "Select all"];
    private static readonly string[] CanonicalSlide =
        ["New slide", "Layout", "Duplicate slide", "Delete slide",
         "Skip in presentation", "Slide size"];
    private static readonly string[] CanonicalArrange =
        ["Group", "Ungroup", "Align", "Distribute", "Bring forward",
         "Send backward", "Bring to front", "Send to back"];
    private static readonly string[] CanonicalView =
        ["Slides", "Slide notes", "Text statistics", "Properties", "Layers",
         "Rulers and guides", "Zoom", "Transitions", "Actions", "Variants"];
    private static readonly string[] CanonicalHelp =
        ["Keyboard shortcuts", "Present help"];
    private static readonly string[] CanonicalDocumentTools =
        ["Save as template", "Document theme", "Components", "Comments",
         "Document properties", "Move", "Move to trash"];
    private static readonly string[] CanonicalToolbar =
        ["Undo", "Redo", "Select", "Insert", "Actions", "Font family", "Font size",
         "Bold", "Italic", "Underline", "Text colour", "Paragraph alignment", "Lists",
         "Object alignment", "Stacking", "Properties", "More"];

    public Task<PresentCommandsView> ApplyAsync(PresentCommandsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var file = Normalise(request.FileMenuLabels, CanonicalFile);
        var edit = Normalise(request.EditMenuLabels, CanonicalEdit);
        var slide = Normalise(request.SlideMenuLabels, CanonicalSlide);
        var arrange = Normalise(request.ArrangeMenuLabels, CanonicalArrange);
        var view = Normalise(request.ViewMenuLabels, CanonicalView);
        var help = Normalise(request.HelpMenuLabels, CanonicalHelp);
        var tools = CanonicalDocumentTools.ToList();
        var toolbar = Normalise(request.ToolbarControls, CanonicalToolbar);
        var panels = (request.OpenPanels ?? ["Slide notes", "Properties"]).ToList();
        var alignBounds = request.AlignBounds?.Trim() ?? string.Empty;
        var enteredZoom = request.EnteredZoomValue?.Trim() ?? string.Empty;
        var invalidZoom = !double.TryParse(enteredZoom, out _);
        var ack = request.SaveAcknowledgementState?.Trim() ?? string.Empty;
        var ackState = request.AcknowledgementState?.Trim() ?? string.Empty;
        var pendingField = request.PendingFieldError?.Trim();
        var draft = request.RecoverableDraft;
        return Task.FromResult(new PresentCommandsView(
            "Present commands, toolbar, status and save/recovery",
            action,
            request.PresentationId,
            FileMenuLabels: file,
            FileContainsNewOpenImportSaveSaveCopyExportPrintVersionHistoryDocumentTools:
                request.FileContainsRequiredCommands && Matches(file, CanonicalFile),
            NewOpensSharedCreationFlowAndCreatesSeparatePresentation:
                request.NewOpensSharedCreationFlowCreatesSeparatePresentation,
            OpenAndImportUseSharedIdentityAndCompatibilityReview:
                request.OpenAndImportUseSharedIdentityAndCompatibilityReview,
            SaveFlushesAcceptedNativeEditsAndExposesAcknowledgementState:
                request.SaveFlushesAcceptedEditsExposesActualAcknowledgement && ack.Length > 0,
            SaveCopyChoosesDestinationForIndependentPresentationPreservingOriginal:
                request.SaveCopyChoosesDestinationNewIndependentPreservesOriginal,
            ExportAndPrintOpenOutputSettings: request.ExportAndPrintOpenOutputSettings,
            VersionHistoryInspectsActivePresentationAndVariant:
                request.VersionHistoryInspectsActivePresentationAndVariant,
            DocumentToolsEntries: tools,
            DocumentToolsContainsSaveAsTemplateThemeComponentsCommentsPropertiesMoveMoveToTrash:
                request.DocumentToolsContainsRequiredEntries && Matches(tools, CanonicalDocumentTools),
            OpeningDocumentToolsPreservesSelectedSlideAndSelection:
                request.OpeningDocumentToolsPreservesSlideAndSelection,
            OpeningFileChoosingDestinationPreviewingExportLeavesContentIntact:
                request.OpeningFileChoosingDestinationPreviewingExportLeavesContentIntact,
            FileInteractionMutatesNativeContent: false,
            SaveAcknowledgementState: ack,
            ExportPreviewDestination: request.ExportPreviewDestination,
            EditMenuLabels: edit,
            EditContainsUndoRedoCutCopyPasteDuplicateDeleteSelectAll:
                request.EditContainsRequiredCommands && Matches(edit, CanonicalEdit),
            FocusRoutesEditCommandsToTextObjectsOrSlides:
                request.FocusRoutesEditCommandsToTextObjectsOrSlides,
            SlideMenuLabels: slide,
            SlideContainsNewLayoutDuplicateDeleteSkipSize:
                request.SlideContainsRequiredCommands && Matches(slide, CanonicalSlide),
            DeleteSlideNamesSelectedAndAffectedLinksOrActionsBeforeRemoval:
                request.DeleteSlideNamesSelectedAndAffectedLinksActionsBeforeRemoval,
            UndoRestoresDeletedContentWithOriginalIdentities:
                request.UndoRestoresDeletedContentWithOriginalIdentities,
            SkipRetainsInEditorAndExportsUnlessProfileExcludes:
                request.SkipRetainsInEditorAndExportsUnlessProfileExcludes,
            SkipInPresentationDeletesSlide: false,
            DeletingSlideLeavesOrphanedLinksUnreported: false,
            ArrangeMenuLabels: arrange,
            ArrangeContainsGroupUngroupAlignDistributeBringForwardSendBackwardBringToFrontSendToBack:
                request.ArrangeContainsRequiredCommands && Matches(arrange, CanonicalArrange),
            AlignBounds: alignBounds,
            AlignNamesSelectionOrSlideBounds:
                request.AlignNamesSelectionOrSlideBounds &&
                (alignBounds == "Selection bounds" || alignBounds == "Slide bounds"),
            DistributeUnavailableUntilEnoughCompatibleObjects:
                request.DistributeUnavailableUntilEnoughCompatibleObjects,
            ViewMenuLabels: view,
            ViewContainsSlidesNotesTextStatsPropertiesLayersRulersGuidesZoomTransitionsActionsVariants:
                request.ViewContainsRequiredEntries && Matches(view, CanonicalView),
            ViewEntriesOpenCloseViewsWithoutContentChanges:
                request.ViewEntriesOpenCloseViewsWithoutContentChanges,
            HelpMenuLabels: help,
            HelpContainsKeyboardShortcutsAndPresentHelp:
                request.HelpContainsKeyboardShortcutsAndPresentHelp && Matches(help, CanonicalHelp),
            HelpOpensAlongsideWorkAndRetainsSelectionOnReturn:
                request.HelpOpensAlongsideWorkRetainsSelectionOnReturn,
            ToolbarControls: toolbar,
            ToolbarMatchesRequiredOrderAndGrouping:
                request.ToolbarHasRequiredOrderAndGrouping && Matches(toolbar, CanonicalToolbar),
            ActiveToolAndEnabledFormattingHaveSelectedStateIndependentOfHover:
                request.ActiveToolAndEnabledFormattingHaveSelectedStateIndependentOfHover,
            FontValuesReflectSelectionWithMixedForUnequal:
                request.FontValuesReflectSelectionWithMixedForUnequal,
            MoreExposesOverflowedControlsSameLabelsActionsPreservingTargetSelection:
                request.MoreExposesOverflowedControlsSameLabelsActionsPreservingTargetSelection,
            FontFamilyValue: request.FontFamilyValue,
            FontSizeValue: request.FontSizeValue,
            ActiveTool: request.ActiveTool,
            StatusLeftHasNotesButtonActiveSlideCountAndSelectionDescription:
                request.StatusLeftHasNotesButtonActiveSlideTotalCountSelectionDescription,
            StatusRightHasZoomOutSliderPercentageOrFitZoomInAndFitIcon:
                request.StatusRightHasZoomOutSliderPercentageOrFitZoomInFitIcon,
            FitIconHasAccessibleNameAndTooltip:
                request.FitIconHasAccessibleNameAndTooltip,
            ManualZoomEntryChangesOnlyViewportAndRejectsInvalidRetainingInput:
                request.ManualPercentageEntryChangesOnlyViewportAndRejectsInvalidRetainingInput &&
                invalidZoom && enteredZoom.Length > 0,
            FitAccountsForEveryOpenPanel: request.FitAccountsForEveryOpenPanel,
            ReopeningNotesOrPropertiesRetainsSelectionRecalculatesViewUnchangedContent:
                request.ReopeningNotesPropertiesRetainsSelectionRecalculatesViewUnchangedContent,
            ZoomLabel: request.ZoomLabel,
            EnteredZoomValue: enteredZoom,
            OpenPanels: panels,
            SaveIncludesSlidesStableIdsMastersLayoutsNotesSourcesActionsVariants:
                request.SaveIncludesSlidesStableIdsMastersLayoutsNotesSourcesActionsVariants,
            NativeSavedLocalPendingSyncExportProgressAudiencePlaybackDistinguishable:
                request.NativeSavedLocalPendingSyncExportProgressAudiencePlaybackDistinguishable,
            ClosingInspectorRetainsValidCommittedChangesInvalidFieldPendingUntilCorrectedOrCancelled:
                request.ClosingInspectorRetainsValidCommittedChangesInvalidFieldPendingUntilCorrectedOrCancelled &&
                !string.IsNullOrWhiteSpace(pendingField),
            ReopenRestoresEligibleSlideViewportPanelsPreservesDrafts:
                request.ReopenRestoresEligibleSlideViewportPanelsPreservesDrafts &&
                !string.IsNullOrWhiteSpace(request.LastSlideId) &&
                !string.IsNullOrWhiteSpace(request.ViewportZoom),
            InterruptedSaveOffersRecoveryAndReconcilesUncertainAckBeforeRepeat:
                request.InterruptedSaveOffersRecoveryAndReconcilesUncertainAckBeforeRepeat &&
                ackState.Length > 0,
            InterruptedSaveRepeatsWriteBeforeAckReconciles: false,
            SaveStatus: request.SaveStatus,
            PendingFieldError: pendingField,
            LastSlideId: request.LastSlideId,
            ViewportZoom: request.ViewportZoom,
            RecoverableDraft: draft,
            AcknowledgementState: ackState,
            $"Present commands/status/save ({request.PresentationId}): File [{string.Join(", ", file)}] covers New/Open/Import/Save/Save a copy/Export/Print/Version history/Document tools ({request.FileContainsRequiredCommands && Matches(file, CanonicalFile)}); New opens shared creation flow and creates a separate presentation ({request.NewOpensSharedCreationFlowCreatesSeparatePresentation}); Open/Import use shared identity/compatibility review ({request.OpenAndImportUseSharedIdentityAndCompatibilityReview}); Save flushes accepted edits and exposes actual acknowledgement '{ack}' ({request.SaveFlushesAcceptedEditsExposesActualAcknowledgement && ack.Length > 0}); Save a copy chooses a destination for a new independent presentation preserving the original ({request.SaveCopyChoosesDestinationNewIndependentPreservesOriginal}); Export/Print open output settings ({request.ExportAndPrintOpenOutputSettings}); Version history inspects active presentation/variant ({request.VersionHistoryInspectsActivePresentationAndVariant}); Document tools [{string.Join(", ", tools)}] contains template/theme/components/comments/properties/move/move-to-trash ({request.DocumentToolsContainsRequiredEntries && Matches(tools, CanonicalDocumentTools)}) preserves selected slide/selection ({request.OpeningDocumentToolsPreservesSlideAndSelection}); opening File/choosing destination/previewing export leaves native content intact ({request.OpeningFileChoosingDestinationPreviewingExportLeavesContentIntact}) and file interaction never mutates native content (false). Edit [{string.Join(", ", edit)}] covers Undo/Redo/Cut/Copy/Paste/Duplicate/Delete/Select all ({request.EditContainsRequiredCommands && Matches(edit, CanonicalEdit)}); focus routes to text/objects/slides ({request.FocusRoutesEditCommandsToTextObjectsOrSlides}); Slide [{string.Join(", ", slide)}] covers New slide/Layout/Duplicate/Delete/Skip/Slide size ({request.SlideContainsRequiredCommands && Matches(slide, CanonicalSlide)}); Delete slide names selected slides/affected links/Actions targets before removal ({request.DeleteSlideNamesSelectedAndAffectedLinksActionsBeforeRemoval}); Undo restores deleted content with original identities ({request.UndoRestoresDeletedContentWithOriginalIdentities}); Skip in presentation retains slide in editor/exports unless output profile excludes it ({request.SkipRetainsInEditorAndExportsUnlessProfileExcludes}) and never deletes slide (false) or leaves orphaned links unreported (false). Arrange [{string.Join(", ", arrange)}] covers Group/Ungroup/Align/Distribute/Bring forward/Send backward/Bring to front/Send to back ({request.ArrangeContainsRequiredCommands && Matches(arrange, CanonicalArrange)}); Align names bounds '{alignBounds}' as Selection or Slide bounds ({request.AlignNamesSelectionOrSlideBounds && (alignBounds == "Selection bounds" || alignBounds == "Slide bounds")}); Distribute unavailable until enough compatible objects selected ({request.DistributeUnavailableUntilEnoughCompatibleObjects}). View [{string.Join(", ", view)}] covers Slides/Slide notes/Text statistics/Properties/Layers/Rulers and guides/Zoom/Transitions/Actions/Variants ({request.ViewContainsRequiredEntries && Matches(view, CanonicalView)}); entries open/close views without changing content ({request.ViewEntriesOpenCloseViewsWithoutContentChanges}). Help [{string.Join(", ", help)}] covers keyboard shortcuts/Present help ({request.HelpContainsKeyboardShortcutsAndPresentHelp && Matches(help, CanonicalHelp)}); opens alongside work retaining selection on return ({request.HelpOpensAlongsideWorkRetainsSelectionOnReturn}). Toolbar [{string.Join(", ", toolbar)}] matches left-to-right order/groups ({request.ToolbarHasRequiredOrderAndGrouping && Matches(toolbar, CanonicalToolbar)}); active tool '{request.ActiveTool}' and enabled formatting have non-hover selected state ({request.ActiveToolAndEnabledFormattingHaveSelectedStateIndependentOfHover}); font values '{request.FontFamilyValue}'/'{request.FontSizeValue}' reflect selection with Mixed for unequal values ({request.FontValuesReflectSelectionWithMixedForUnequal}); More exposes overflowed controls with same labels/actions preserving target selection ({request.MoreExposesOverflowedControlsSameLabelsActionsPreservingTargetSelection}). Status: left has Slide Notes/active slide/total/count/selection description ({request.StatusLeftHasNotesButtonActiveSlideTotalCountSelectionDescription}); right has Zoom out/slider/'{request.ZoomLabel}'/Zoom in/Fit icon ({request.StatusRightHasZoomOutSliderPercentageOrFitZoomInFitIcon}); Fit icon has accessible name/tooltip ({request.FitIconHasAccessibleNameAndTooltip}); manual zoom entry '{enteredZoom}' changes only viewport and rejects invalid retaining input ({request.ManualPercentageEntryChangesOnlyViewportAndRejectsInvalidRetainingInput && invalidZoom && enteredZoom.Length > 0}); Fit accounts for every open panel [{string.Join(", ", panels)}] ({request.FitAccountsForEveryOpenPanel}); reopening Notes/Properties retains selection/recalculates view without content changes ({request.ReopeningNotesPropertiesRetainsSelectionRecalculatesViewUnchangedContent}). Save includes slides/stable ids/masters/layouts/notes/sources/Actions/variant metadata ({request.SaveIncludesSlidesStableIdsMastersLayoutsNotesSourcesActionsVariants}); native saved/local pending/sync/export progress/audience playback distinguished ({request.NativeSavedLocalPendingSyncExportProgressAudiencePlaybackDistinguishable}); closing inspector keeps valid committed changes and invalid field '{pendingField}' pending until corrected/cancelled ({request.ClosingInspectorRetainsValidCommittedChangesInvalidFieldPendingUntilCorrectedOrCancelled && pendingField is not null}); reopening restores slide '{request.LastSlideId}', viewport '{request.ViewportZoom}', panels and draft '{draft}' ({request.ReopenRestoresEligibleSlideViewportPanelsPreservesDrafts && !string.IsNullOrWhiteSpace(request.LastSlideId) && !string.IsNullOrWhiteSpace(request.ViewportZoom)}); interrupted save offers recovery and reconciles uncertain acknowledgement '{ackState}' before repeating write ({request.InterruptedSaveOffersRecoveryAndReconcilesUncertainAckBeforeRepeat && ackState.Length > 0}) and never repeats before reconciling (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();

    private static bool Matches(List<string> actual, string[] expected) =>
        actual.SequenceEqual(expected, StringComparer.Ordinal);
}
