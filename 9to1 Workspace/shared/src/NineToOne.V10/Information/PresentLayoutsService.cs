using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present slide structure/layouts, masters/inherited styling,
/// object selection/entry and moving/resizing.</summary>
public sealed class PresentLayoutsService : IPresentLayoutsService
{
    private static readonly string[] CanonicalLayouts =
        ["Blank", "Title slide", "Title and content", "Section header", "Two content", "Comparison"];
    private static readonly string[] CanonicalRatios =
        ["16:9", "4:3", "16:10", "Custom"];
    private static readonly string[] CanonicalChildLayouts =
        ["Title slide", "Title and content", "Comparison"];

    public Task<PresentLayoutsView> ApplyAsync(PresentLayoutsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var layouts = (request.GalleryLayouts ?? CanonicalLayouts)
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var selectedLayout = request.SelectedLayout?.Trim() ?? string.Empty;
        var ratios = (request.AspectRatios ?? CanonicalRatios)
            .Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var width = request.SlideWidth?.Trim() ?? string.Empty;
        var height = request.SlideHeight?.Trim() ?? string.Empty;
        var resizeMode = request.ResizeMode?.Trim() ?? string.Empty;
        var resizeModeValid = resizeMode == "Scale content" || resizeMode == "Keep object sizes";
        var children = (request.ChildLayouts ?? CanonicalChildLayouts).ToList();
        var master = request.MasterName?.Trim() ?? string.Empty;
        var overrideProperty = request.OverrideProperty?.Trim() ?? string.Empty;
        var selected = (request.SelectedObjectIds ?? [request.TopmostObjectId]).ToList();
        var breadcrumb = request.ParentBreadcrumb?.Trim() ?? string.Empty;
        return Task.FromResult(new PresentLayoutsView(
            "Present slide structure, masters, selection and transforms",
            action,
            request.PresentationId,
            request.SlideId,
            GalleryLayouts: layouts,
            SelectedLayout: selectedLayout,
            GalleryHasNamedThumbnailsIncludingBlankAndMasterLayouts:
                request.GalleryHasNamedThumbnailPreviewsIncludingBlankAndMasterLayouts &&
                layouts.Any(l => l == "Blank") && master.Length > 0,
            SelectedLayoutHasCheckmark:
                request.SelectedLayoutHasCheckmark && layouts.Contains(selectedLayout),
            HoverOrFocusDoesNotCommit: request.HoverOrFocusDoesNotCommit,
            SelectingLayoutShowsPlaceholderMapping:
                request.SelectingLayoutShowsPlaceholderMapping,
            UnmappedAuthoredObjectsRemainIndependent:
                request.UnmappedAuthoredObjectsRemainIndependent,
            ApplyLayoutCommitsMappingAsOneUndoableChange:
                request.ApplyLayoutCommitsMappingAsOneUndoableChange,
            CancelRetainsExistingSlide: request.CancelRetainsExistingSlide,
            HoverCommitsLayout: false,
            SelectingLayoutAppliesImmediately: false,
            AspectRatios: ratios,
            AspectRatio: request.AspectRatio,
            SlideWidth: width,
            SlideHeight: height,
            ResizeMode: resizeMode,
            SlideSizeOffersNamedAspectRatiosAndExplicitWidthHeight:
                request.SlideSizeOffersNamedAspectRatiosAndExplicitWidthHeight &&
                ratios.Contains(request.AspectRatio) && width.Length > 0 && height.Length > 0,
            ChangingSizePreviewsScaleOrKeepBeforeApplyingAcrossPresentation:
                request.ChangingSizePreviewsScaleOrKeepBeforeApplyingAcrossPresentation &&
                resizeModeValid,
            ResizeAppliesWithoutPreview: false,
            MasterName: master,
            ChildLayouts: children,
            EditMasterOpensActiveMasterWithPersistentLabelAndBackToSlides:
                request.EditMasterOpensActiveMasterWithPersistentLabelAndBackToSlides &&
                master.Length > 0 && children.Count > 0,
            LeftListDistinguishesMasterFromChildLayouts:
                request.LeftListDistinguishesMasterFromChildLayouts &&
                master.Length > 0 && children.Count > 0,
            MasterChangesPreviewInheritingSlides:
                request.MasterChangesPreviewInheritingSlides,
            LocalOverridesSeparatelyIdentified: request.LocalOverridesSeparatelyIdentified,
            ApplyToInheritingUpdatesAndRetainsOverrides:
                request.ApplyToInheritingUpdatesAndRetainsOverrides,
            ResetSelectedOverrideNamesAffectedProperty:
                request.ResetSelectedOverrideNamesAffectedProperty &&
                overrideProperty.Length > 0,
            ReturningToSlidesRestoresPreviouslySelectedSlide:
                request.ReturningToSlidesRestoresPreviouslySelectedSlide,
            MasterEditPresentedAsSingleSlideOnly: false,
            OverrideProperty: overrideProperty,
            ActiveTool: request.ActiveTool,
            TopmostObjectId: request.TopmostObjectId,
            SelectedObjectIds: selected,
            ClickSelectsTopmostEligibleObject: request.ClickSelectsTopmostEligibleObject,
            ShiftClickAddsOrRemovesObject: request.ShiftClickAddsOrRemovesObject,
            ClickingBlankClearsSelection: request.ClickingBlankClearsSelection,
            SingleSelectionShowsBoundsAndApplicableHandles:
                request.SingleSelectionShowsBoundsAndApplicableHandles,
            MultipleSelectionShowsSharedBoundaryAndReadableCount:
                request.MultipleSelectionShowsSharedBoundaryAndReadableCount,
            EnterOrDoubleClickTextEntersRichTextEditor:
                request.EnterOrDoubleClickTextEntersRichTextEditor,
            EnterOnGroupEntersWithVisibleParentBreadcrumb:
                request.EnterOnGroupEntersWithVisibleParentBreadcrumb &&
                !string.IsNullOrWhiteSpace(request.EnteredGroupId) && breadcrumb.Length > 0,
            EscapeLeavesInnermostEditorOrGroupBeforeClearingOuter:
                request.EscapeLeavesInnermostEditorOrGroupBeforeClearingOuter,
            TextDraggingInsideActiveEditorSelectsTextNotMovesBox:
                request.TextDraggingInsideActiveEditorSelectsTextNotMovesBox,
            EnteredGroupId: request.EnteredGroupId,
            ParentBreadcrumb: breadcrumb,
            EnteredTextObjectId: request.EnteredTextObjectId,
            BlankClickKeepsSelection: false,
            TextDragInsideEditorMovesBox: false,
            EscapeClearsOuterBeforeLeavingInner: false,
            DraggingBodyOutsideTextModePreviewsMovement:
                request.DraggingBodyOutsideTextModePreviewsMovement,
            CornerAndEdgeHandlesResizeFromOpposingAnchor:
                request.CornerAndEdgeHandlesResizeFromOpposingAnchor,
            SeparateRotationHandleRotatesAroundDisplayedPivot:
                request.SeparateRotationHandleRotatesAroundDisplayedPivot,
            ShiftDuringMovementConstrainsAxis: request.ShiftDuringMovementConstrainsAxis,
            ShiftDuringRotationSnaps15DegreeSteps: request.ShiftDuringRotationSnaps15DegreeSteps,
            AltTemporarilyBypassesSnappingWithCursorOrGuideState:
                request.AltTemporarilyBypassesSnappingWithCursorOrGuideState,
            ProportionedObjectsRetainAspectByDefaultWithVisibleLock:
                request.ProportionedObjectsRetainAspectByDefaultWithVisibleLock,
            ShiftTemporarilyReversesAspectConstraint:
                request.ShiftTemporarilyReversesAspectConstraint,
            EscapeOrLostCaptureRestoresOriginalTransforms:
                request.EscapeOrLostCaptureRestoresOriginalTransforms,
            ReleaseCommitsCompleteGestureAsOneUndoStep:
                request.ReleaseCommitsCompleteGestureAsOneUndoStep,
            ReleaseCommitsMultipleUndoSteps: false,
            EscapeLeavesPartiallyAppliedTransform: false,
            AltSnapsInsteadOfBypassing: false,
            $"Present layouts/masters/selection/transforms ({request.PresentationId}/{request.SlideId}): layout gallery [{string.Join(", ", layouts)}] has named thumbnails incl Blank/master ({request.GalleryHasNamedThumbnailPreviewsIncludingBlankAndMasterLayouts && layouts.Any(l => l == "Blank") && master.Length > 0}); selected '{selectedLayout}' has checkmark ({request.SelectedLayoutHasCheckmark && layouts.Contains(selectedLayout)}); hover/focus never commits ({request.HoverOrFocusDoesNotCommit}) and hover never commits (false); selecting shows placeholder mapping ({request.SelectingLayoutShowsPlaceholderMapping}); unmapped authored objects stay independent ({request.UnmappedAuthoredObjectsRemainIndependent}); Apply commits reviewed mapping as one undoable change ({request.ApplyLayoutCommitsMappingAsOneUndoableChange}); Cancel retains slide ({request.CancelRetainsExistingSlide}); selecting never applies immediately (false). Slide size ratios [{string.Join(", ", ratios)}], aspect '{request.AspectRatio}', explicit {width} x {height} ({request.SlideSizeOffersNamedAspectRatiosAndExplicitWidthHeight && ratios.Contains(request.AspectRatio) && width.Length > 0 && height.Length > 0}); changing previews '{resizeMode}' before applying across presentation ({request.ChangingSizePreviewsScaleOrKeepBeforeApplyingAcrossPresentation && resizeModeValid}) and never applies without preview (false). Masters: Edit master opens active '{master}' with persistent Master editing label/Back to slides ({request.EditMasterOpensActiveMasterWithPersistentLabelAndBackToSlides && master.Length > 0 && children.Count > 0}); left list distinguishes master from child layouts [{string.Join(", ", children)}] ({request.LeftListDistinguishesMasterFromChildLayouts && master.Length > 0 && children.Count > 0}); master changes preview inheriting slides ({request.MasterChangesPreviewInheritingSlides}); local overrides separately identified ({request.LocalOverridesSeparatelyIdentified}); Apply to inheriting updates retained overrides ({request.ApplyToInheritingUpdatesAndRetainsOverrides}); Reset selected override names '{overrideProperty}' ({request.ResetSelectedOverrideNamesAffectedProperty && overrideProperty.Length > 0}); returning restores previously selected slide ({request.ReturningToSlidesRestoresPreviouslySelectedSlide}); master editing never presented as one-slide-only change (false). Selection with tool '{request.ActiveTool}': click selects topmost eligible '{request.TopmostObjectId}' ({request.ClickSelectsTopmostEligibleObject}); Shift-click adds/removes ({request.ShiftClickAddsOrRemovesObject}); blank click clears ({request.ClickingBlankClearsSelection}) and never keeps selection (false); single selection shows bounds/handles ({request.SingleSelectionShowsBoundsAndApplicableHandles}); multiple selection [{string.Join(", ", selected)}] shows shared outer boundary/readable count ({request.MultipleSelectionShowsSharedBoundaryAndReadableCount}); Enter/double-click on text '{request.EnteredTextObjectId}' enters rich-text editor ({request.EnterOrDoubleClickTextEntersRichTextEditor}); Enter on group '{request.EnteredGroupId}' enters with visible breadcrumb '{breadcrumb}' ({request.EnterOnGroupEntersWithVisibleParentBreadcrumb && !string.IsNullOrWhiteSpace(request.EnteredGroupId) && breadcrumb.Length > 0}); Escape leaves innermost editor/group before clearing outer ({request.EscapeLeavesInnermostEditorOrGroupBeforeClearingOuter}) and never clears outer first (false); text dragging inside an active editor selects text not moves box ({request.TextDraggingInsideActiveEditorSelectsTextNotMovesBox}) and never moves box (false). Transforms: dragging body outside text-edit mode previews movement ({request.DraggingBodyOutsideTextModePreviewsMovement}); corner/edge handles resize from opposing anchor ({request.CornerAndEdgeHandlesResizeFromOpposingAnchor}); separate rotation handle rotates around displayed pivot ({request.SeparateRotationHandleRotatesAroundDisplayedPivot}); Shift constrains movement axis ({request.ShiftDuringMovementConstrainsAxis}); Shift snaps rotation to 15-degree steps ({request.ShiftDuringRotationSnaps15DegreeSteps}); Alt temporarily bypasses snapping with cursor/guide label ({request.AltTemporarilyBypassesSnappingWithCursorOrGuideState}) and never snaps instead (false); proportioned objects keep aspect by default with visible lock ({request.ProportionedObjectsRetainAspectByDefaultWithVisibleLock}) with Shift temporarily reversing it ({request.ShiftTemporarilyReversesAspectConstraint}); Escape/lost capture restores original transforms ({request.EscapeOrLostCaptureRestoresOriginalTransforms}) without partial application (false); release commits the complete gesture as one undo step ({request.ReleaseCommitsCompleteGestureAsOneUndoStep}) never multiple undo steps (false).",
            DateTimeOffset.UtcNow));
    }
}
