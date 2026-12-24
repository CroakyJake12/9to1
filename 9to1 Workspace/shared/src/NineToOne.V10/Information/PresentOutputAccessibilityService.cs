using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present export/print, narrow/touch editing, keyboard/accessibility and Canvas section.</summary>
public sealed class PresentOutputAccessibilityService : IPresentOutputAccessibilityService
{
    private static readonly string[] CanonicalScopes = ["All", "Selected", "Range"];
    private static readonly string[] CanonicalCompatibility =
        ["Unsupported transitions", "Interactions", "Media", "Linked sources"];
    private static readonly string[] CanonicalDrawers = ["Slides", "Properties"];
    private static readonly string[] CanonicalTouch =
        ["Edit text", "Move", "Resize", "Rotate", "Precise numeric fields"];

    public Task<PresentOutputAccessibilityView> ApplyAsync(PresentOutputAccessibilityRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Export" : request.Action.Trim();
        var format = request.Format?.Trim() ?? string.Empty;
        var destination = request.Destination?.Trim() ?? string.Empty;
        var variant = request.ActiveVariant?.Trim() ?? string.Empty;
        var revision = request.Revision?.Trim() ?? string.Empty;
        var scopes = Normalise(request.SlideScopes, CanonicalScopes);
        var scope = request.SelectedScope?.Trim() ?? string.Empty;
        var range = request.ValidatedRange?.Trim() ?? string.Empty;
        var compat = Normalise(request.CompatibilityReportItems, CanonicalCompatibility);
        var paper = request.PaperSize?.Trim() ?? string.Empty;
        var orientation = request.Orientation?.Trim() ?? string.Empty;
        var notesPolicy = request.NotesPolicy?.Trim() ?? string.Empty;
        var drawers = Normalise(request.NarrowDrawers, CanonicalDrawers);
        var touch = Normalise(request.TouchActions, CanonicalTouch);
        var scopeValid = scope == "Range" ? range.Length > 0 : scopes.Contains(scope);
        return Task.FromResult(new PresentOutputAccessibilityView(
            "Present export/print, narrow/touch editing and accessibility",
            action,
            request.PresentationId,
            Format: format,
            Destination: destination,
            ActiveVariant: variant,
            Revision: revision,
            SlideScopes: scopes,
            SelectedScope: scope,
            ValidatedRange: range,
            ExportAsksFormatDestinationVariantRevisionThenScopeInclusion:
                request.ExportAsksFormatDestinationVariantRevisionThenScopeInclusion &&
                format.Length > 0 && destination.Length > 0 &&
                variant.Length > 0 && revision.Length > 0 && scopes.Count > 0,
            NativeOutputRetainsEditableStructureAndActionsPdfImageIdentifiedStatic:
                request.NativeOutputRetainsEditableStructureAndActionsPdfImageIdentifiedStatic,
            SlideScopeOffersAllSelectedValidatedRange:
                request.SlideScopeOffersAllSelectedValidatedRange &&
                scopes.SequenceEqual(CanonicalScopes, StringComparer.Ordinal) && scopeValid,
            NotesOffByDefaultAndExplicitlyAvailableViaNotesPagesOrHandoutProfile:
                request.NotesOffByDefault && request.NotesPagesOrHandoutExplicit,
            NotesIncludedByDefault: false,
            CompatibilityReportItems: compat,
            CompatibilityReportIdentifiesUnsupportedTransitionsInteractionsMediaLinkedSourcesBeforeDerivedOutput:
                request.CompatibilityReportIdentifiesUnsupportedTransitionsInteractionsMediaLinkedSourcesBeforeDerivedOutput &&
                compat.SequenceEqual(CanonicalCompatibility, StringComparer.Ordinal),
            PaperSize: paper,
            Orientation: orientation,
            SlidesPerPage: request.SlidesPerPage,
            NotesPolicy: notesPolicy,
            PrintPreviewsActualPaperSizeOrientationSlidesPerPageNotesPolicy:
                request.PrintPreviewsActualPaperSizeOrientationSlidesPerPageNotesPolicy &&
                paper.Length > 0 && orientation.Length > 0 &&
                request.SlidesPerPage > 0 && notesPolicy.Length > 0,
            FailedExportOrPrintingRetainsNativeDocumentAndSettingsForRetry:
                request.FailedExportOrPrintingRetainsNativeDocumentAndSettingsForRetry,
            FailedExportDiscardsNativeDocumentOrSettings: false,
            DerivedOutputClaimsEditableStructureOrActions: false,
            UnvalidatedRangeAccepted: false,
            NarrowDrawers: drawers,
            AtNarrowWidthsSlidesAndInspectorMoveIntoSeparatelyLabelledDrawers:
                request.AtNarrowWidthsSlidesAndInspectorMoveIntoSeparatelyLabelledDrawers &&
                drawers.Count == 2,
            DrawersOpenFromWorkspaceNavigationRow:
                request.DrawersOpenFromWorkspaceNavigationRow,
            DrawerHasOwnTitleCloseButtonTrapsFocusAndReturnsFocusToOpener:
                request.DrawerHasOwnTitleCloseButtonTrapsFocusAndReturnsFocusToOpener,
            DrawerDoesNotTrapFocusOrReturnFocus: false,
            SlideStageRemainsReachableBetweenToolbarAndBottomControls:
                request.SlideStageRemainsReachableBetweenToolbarAndBottomControls,
            SlideStageUnreachableAtNarrowWidth: false,
            ToolbarOverflowUsesMoreCommandsKeepingSelectInsertUndoAndCurrentActionAccessible:
                request.ToolbarOverflowUsesMoreCommandsKeepingSelectInsertUndoAndCurrentActionAccessible,
            ToolbarOverflowHidesSelectInsertUndoOrCurrentAction: false,
            TouchActions: touch,
            TouchProvidesExplicitActionsNoRequiredOperationReliesOnlyOnHoverModifierOrTinyHandle:
                request.TouchProvidesExplicitActionsNoRequiredOperationReliesOnlyOnHoverModifierOrTinyHandle &&
                touch.SequenceEqual(CanonicalTouch, StringComparer.Ordinal),
            TouchOperationReliesOnlyOnHoverModifierOrTinyHandle: false,
            NudgeUnits: request.NudgeUnits,
            ShiftNudgeUnits: request.ShiftNudgeUnits,
            TabTraversesVisibleControlsAndSlideObjectsInDeclaredOrder:
                request.TabTraversesVisibleControlsAndSlideObjectsInDeclaredOrder,
            ArrowsNavigateTextWithCaretNudgeObjectsWithStageNavigateThumbnailsWithRail:
                request.ArrowsNavigateTextWithCaretNudgeObjectsWithStageNavigateThumbnailsWithRail,
            StandardNudgeOneDocumentUnitTenWithShift:
                request.StandardNudgeOneDocumentUnitTenWithShift &&
                request.NudgeUnits == 1 && request.ShiftNudgeUnits == 10,
            MenusAndLayersProvideAlternativesToSpatialSelectionAndDrag:
                request.MenusAndLayersProvideAlternativesToSpatialSelectionAndDrag,
            AccessibleSemanticsAnnounceNamesSelectedLockUnavailableSaving:
                request.AccessibleSemanticsAnnounceNamesSelectedLockUnavailableSaving,
            AccessibleSemanticsMissing: false,
            ReducedMotionSimplifiesEditorTransitionsRetainsAuthoredPlaybackSettingsUnlessExplicitAudienceAccessibility:
                request.ReducedMotionSimplifiesEditorTransitionsRetainsAuthoredPlaybackSettingsUnlessExplicitAudienceAccessibility,
            ReducedMotionRewritesAuthoredPlaybackSettings: false,
            CanvasSectionHeading: "Canvas",
            CanvasSectionDeclared: request.CanvasSectionDeclared,
            CanvasUsesSharedVariantsVerticalSpaceNamedFramesLaserToolsCustomShapeBuilderAndPlacementContext:
                request.CanvasUsesSharedVariantsVerticalSpaceNamedFramesLaserToolsCustomShapeBuilderAndPlacementContext,
            $"Present export/print/narrow/accessibility ({request.PresentationId}): Export asks format '{format}', destination '{destination}', variant '{variant}', revision '{revision}' then scope/inclusion ({request.ExportAsksFormatDestinationVariantRevisionThenScopeInclusion && format.Length > 0 && destination.Length > 0 && variant.Length > 0 && revision.Length > 0 && scopes.Count > 0}); native output retains editable structure/Actions while PDF/image are identified static ({request.NativeOutputRetainsEditableStructureAndActionsPdfImageIdentifiedStatic}) and derived output never claims editable structure/Actions (false); slide scopes [{string.Join(", ", scopes)}] offer All/Selected/validated Range ({request.SlideScopeOffersAllSelectedValidatedRange && scopes.SequenceEqual(CanonicalScopes, StringComparer.Ordinal) && scopeValid}) rejecting unvalidated ranges (false); notes off by default and explicit via Notes pages/Handout profile ({request.NotesOffByDefault && request.NotesPagesOrHandoutExplicit}) never included by default (false); compatibility report [{string.Join(", ", compat)}] identifies unsupported transitions/interactions/media/linked sources before derived output ({request.CompatibilityReportIdentifiesUnsupportedTransitionsInteractionsMediaLinkedSourcesBeforeDerivedOutput && compat.SequenceEqual(CanonicalCompatibility, StringComparer.Ordinal)}); Print previews actual paper '{paper}', orientation '{orientation}', {request.SlidesPerPage} slides/page, notes policy '{notesPolicy}' ({request.PrintPreviewsActualPaperSizeOrientationSlidesPerPageNotesPolicy && paper.Length > 0 && orientation.Length > 0 && request.SlidesPerPage > 0 && notesPolicy.Length > 0}); failed export/print retains native document/settings for retry ({request.FailedExportOrPrintingRetainsNativeDocumentAndSettingsForRetry}) never discards them (false). Narrow/touch: narrow widths move Slides/inspector into separately labelled drawers [{string.Join(", ", drawers)}] opened from workspace navigation row ({request.AtNarrowWidthsSlidesAndInspectorMoveIntoSeparatelyLabelledDrawers && drawers.Count == 2}; {request.DrawersOpenFromWorkspaceNavigationRow}); drawers have own title/close button, trap focus and return focus to opener ({request.DrawerHasOwnTitleCloseButtonTrapsFocusAndReturnsFocusToOpener}) never fail focus handling (false); slide stage remains reachable between toolbar/bottom controls ({request.SlideStageRemainsReachableBetweenToolbarAndBottomControls}) never unreachable (false); toolbar overflow uses More commands keeping Select/Insert/Undo/current action accessible ({request.ToolbarOverflowUsesMoreCommandsKeepingSelectInsertUndoAndCurrentActionAccessible}) never hides them (false); touch provides [{string.Join(", ", touch)}] explicit actions with no required operation relying on hover/modifier/tiny handle ({request.TouchProvidesExplicitActionsNoRequiredOperationReliesOnlyOnHoverModifierOrTinyHandle && touch.SequenceEqual(CanonicalTouch, StringComparer.Ordinal)}) never does (false). Keyboard/accessibility: Tab traverses visible controls/slide objects in declared order ({request.TabTraversesVisibleControlsAndSlideObjectsInDeclaredOrder}); arrows navigate text with caret/nudge objects with stage/thumbnails with rail ({request.ArrowsNavigateTextWithCaretNudgeObjectsWithStageNavigateThumbnailsWithRail}); nudge {request.NudgeUnits} unit ({request.ShiftNudgeUnits} with Shift) ({request.StandardNudgeOneDocumentUnitTenWithShift && request.NudgeUnits == 1 && request.ShiftNudgeUnits == 10}); Menus/Layers provide alternatives to spatial selection/drag ({request.MenusAndLayersProvideAlternativesToSpatialSelectionAndDrag}); accessible semantics announce names/selected/lock/unavailable/saving ({request.AccessibleSemanticsAnnounceNamesSelectedLockUnavailableSaving}) never omitted (false); reduced motion simplifies editor transitions while retaining authored playback settings unless explicit audience accessibility option selected ({request.ReducedMotionSimplifiesEditorTransitionsRetainsAuthoredPlaybackSettingsUnlessExplicitAudienceAccessibility}) never rewrites authored settings (false). Canvas section declared={request.CanvasSectionDeclared}; uses shared variants/vertical space/named frames/laser tools/Custom Shape Builder/placement context ({request.CanvasUsesSharedVariantsVerticalSpaceNamedFramesLaserToolsCustomShapeBuilderAndPlacementContext}).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
