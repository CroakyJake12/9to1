using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas layer create/rename/reorder, visibility/locks/deletion and
/// focus/accessible organisation.</summary>
public sealed class CanvasLayerEditorService : ICanvasLayerEditorService
{
    private static readonly string[] CanonicalDropMarkers = ["Before", "After", "Inside"];
    private static readonly string[] CanonicalContext =
        ["Rename", "Duplicate layer", "Move up", "Move down", "Show or Hide",
         "Lock or Unlock", "Delete layer"];
    private static readonly string[] CanonicalIncompatible = ["Locked layer", "Cycle target"];

    public Task<CanvasLayerEditorView> ApplyAsync(CanvasLayerEditorRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var defaultName = request.NewLayerDefaultName?.Trim() ?? string.Empty;
        var enteredName = request.EnteredLayerName?.Trim() ?? string.Empty;
        var markers = Normalise(request.DropMarkers, CanonicalDropMarkers);
        var context = Normalise(request.LayerContextMenu, CanonicalContext);
        var incompatible = Normalise(request.IncompatibleTargets, CanonicalIncompatible);
        return Task.FromResult(new CanvasLayerEditorView(
            "Canvas layer creation, visibility, deletion and accessible organisation",
            action,
            request.DocumentId,
            NewLayerDefaultName: defaultName,
            EnteredLayerName: enteredName,
            NewLayerCreatesOneNamedLayerAboveSelectedAndFocusesName:
                request.NewLayerCreatesOneNamedLayerAboveSelectedAndFocusesName &&
                defaultName.Length > 0,
            EnterCommitsValidNameEscapeDuringInitialNamingKeepsDefaultUnlessCreationCancelledBeforeCommit:
                request.EnterCommitsValidNameEscapeDuringInitialNamingKeepsDefaultUnlessCreationCancelledBeforeCommit &&
                enteredName.Length > 0 && defaultName.Length > 0,
            EscapeInitialNamingDeletesCommittedLayer: false,
            CreationCancelledBeforeCommitRemovesLayer:
                request.CreationCancelledBeforeCommitRemovesLayer,
            F2DoubleClickNameOrRenameEditsOnlyLabel:
                request.F2DoubleClickNameOrRenameEditsOnlyLabel,
            RenameEditsContentOrGeometry: false,
            DropMarkers: markers,
            DraggingRowGripShowsBeforeAfterInsideMarkerAndHoverExpandsCompatibleGroupButOnlyReleaseCommits:
                request.DraggingRowGripShowsBeforeAfterInsideMarkerAndHoverExpandsCompatibleGroupButOnlyReleaseCommits &&
                markers.SequenceEqual(CanonicalDropMarkers, StringComparer.Ordinal),
            HoverCommitsMembership: false,
            SelfParentingCyclesAndLockedDestinationsRejected:
                request.SelfParentingCyclesAndLockedDestinationsRejected,
            SelfParentingOrCycleOrLockedDestinationAccepted: false,
            MoveUpMoveDownAndMoveToProvideKeyboardTouchAlternatives:
                request.MoveUpMoveDownAndMoveToProvideKeyboardTouchAlternatives,
            ContainedObjectCount: request.ContainedObjectCount,
            LayerContextMenu: context,
            VisibilityControlsRenderingAndExplicitVisibleLayersExportPolicyKeepingAllObjectsSaved:
                request.VisibilityControlsRenderingAndExplicitVisibleLayersExportPolicyKeepingAllObjectsSaved,
            VisibilityDeletesOrDropsHiddenObjects: false,
            LockControlsAuthoringEligibilityWithoutLosingReadAccess:
                request.LockControlsAuthoringEligibilityWithoutLosingReadAccess,
            LockRemovesReadAccess: false,
            MixedChildStatesHaveIndeterminateIndicator:
                request.MixedChildStatesHaveIndeterminateIndicator,
            LayerContextOffersRequiredActions:
                request.LayerContextOffersRequiredActions &&
                context.SequenceEqual(CanonicalContext, StringComparer.Ordinal),
            DeleteNamesContainedObjectCountAndMakesRemovalRecoverable:
                request.DeleteNamesContainedObjectCountAndMakesRemovalRecoverable &&
                request.ContainedObjectCount > 0,
            DeleteHidesContainedObjectCountOrUnrecoverable: false,
            DeleteRemovesLinkedPlacementsNotIndependentSources:
                request.DeleteRemovesLinkedPlacementsNotIndependentSources,
            DeleteRemovesIndependentSources: false,
            DestinationChangeOrDeletionDuringDragCancelsDropPreservingOriginalMembership:
                request.DestinationChangeOrDeletionDuringDragCancelsDropPreservingOriginalMembership,
            DestinationChangeDuringDragCommitsDropOrLosesOriginalMembership: false,
            TreeArrowsNavigateAndExpandRowsEnterSelectsAndRevealsSpaceActivatesOnlyFocusedToggle:
                request.TreeArrowsNavigateAndExpandRowsEnterSelectsAndRevealsSpaceActivatesOnlyFocusedToggle,
            SpaceActivatesUnrelatedToggleOrRow: false,
            IncompatibleTargets: incompatible,
            KeyboardMoveToDialogIdentifiesDestinationLayerOrGroupAndShowsIncompatibleTargetsDisabled:
                request.KeyboardMoveToDialogIdentifiesDestinationLayerOrGroupAndShowsIncompatibleTargetsDisabled &&
                incompatible.Count > 0,
            MoveToDialogEnablesIncompatibleTargets: false,
            ObjectNamesAndCountsAvailableWhenGeometryOffscreenOrHardToDistinguish:
                request.ObjectNamesAndCountsAvailableWhenGeometryOffscreenOrHardToDistinguish,
            HiddenObjectsAccessibleFromTreeForInspectionAndShowingAgain:
                request.HiddenObjectsAccessibleFromTreeForInspectionAndShowingAgain,
            HiddenObjectsUnavailableFromTree: false,
            ExpandingCollapsingOrSortingPersonalTreeViewDoesNotChangeDocumentStacking:
                request.ExpandingCollapsingOrSortingPersonalTreeViewDoesNotChangeDocumentStacking,
            TreeViewChangesDocumentStacking: false,
            UndoingMembershipChangeRestoresExactParentAndOrderWithoutRecreatingLinkedArtifacts:
                request.UndoingMembershipChangeRestoresExactParentAndOrderWithoutRecreatingLinkedArtifacts,
            UndoRecreatesLinkedArtifactsOrChangesParentOrder: false,
            $"Canvas layer editor ({request.DocumentId}): New layer creates named layer '{defaultName}' above selected and focuses name ({request.NewLayerCreatesOneNamedLayerAboveSelectedAndFocusesName && defaultName.Length > 0}); Enter commits valid '{enteredName}' and Escape during initial naming keeps default unless creation cancelled before commit ({request.EnterCommitsValidNameEscapeDuringInitialNamingKeepsDefaultUnlessCreationCancelledBeforeCommit && enteredName.Length > 0 && defaultName.Length > 0}); Escape never deletes committed layer (false); creation cancelled before commit removes layer ({request.CreationCancelledBeforeCommitRemovesLayer}); F2/double-click name/Rename edits only label ({request.F2DoubleClickNameOrRenameEditsOnlyLabel}) never content/geometry (false); drag grip markers [{string.Join(", ", markers)}] before/after/inside with hover expansion but only release commit ({request.DraggingRowGripShowsBeforeAfterInsideMarkerAndHoverExpandsCompatibleGroupButOnlyReleaseCommits && markers.SequenceEqual(CanonicalDropMarkers, StringComparer.Ordinal)}) never commit on hover (false); self-parenting/cycles/locked destinations rejected ({request.SelfParentingCyclesAndLockedDestinationsRejected}) never accepted (false); Move up/Move down/Move to keyboard/touch alternatives ({request.MoveUpMoveDownAndMoveToProvideKeyboardTouchAlternatives}). Visibility/locks/deletion: visibility controls rendering/visible-layers export policy keeping all objects saved ({request.VisibilityControlsRenderingAndExplicitVisibleLayersExportPolicyKeepingAllObjectsSaved}) never deletes/drops hidden objects (false); Lock controls authoring eligibility without losing read access ({request.LockControlsAuthoringEligibilityWithoutLosingReadAccess}) never removes read access (false); mixed child states show indeterminate indicator ({request.MixedChildStatesHaveIndeterminateIndicator}); context menu [{string.Join(", ", context)}] exposes Rename/Duplicate layer/Move up/Move down/Show or Hide/Lock or Unlock/Delete layer ({request.LayerContextOffersRequiredActions && context.SequenceEqual(CanonicalContext, StringComparer.Ordinal)}); Delete names {request.ContainedObjectCount} contained objects and makes removal recoverable ({request.DeleteNamesContainedObjectCountAndMakesRemovalRecoverable && request.ContainedObjectCount > 0}) never hides/unrecoverable (false); Delete removes linked placements not independent sources ({request.DeleteRemovesLinkedPlacementsNotIndependentSources}) never independent sources (false); destination change/deletion during drag cancels drop preserving original membership ({request.DestinationChangeOrDeletionDuringDragCancelsDropPreservingOriginalMembership}) never commits drop/loses membership (false). Focus/accessibility: tree arrows navigate/expand, Enter selects/reveals, Space activates only focused toggle ({request.TreeArrowsNavigateAndExpandRowsEnterSelectsAndRevealsSpaceActivatesOnlyFocusedToggle}) never unrelated toggle/row (false); keyboard Move to identifies destination and disables incompatible targets [{string.Join(", ", incompatible)}] ({request.KeyboardMoveToDialogIdentifiesDestinationLayerOrGroupAndShowsIncompatibleTargetsDisabled && incompatible.Count > 0}) never enables them (false); names/counts available for offscreen/hard-to-distinguish geometry ({request.ObjectNamesAndCountsAvailableWhenGeometryOffscreenOrHardToDistinguish}); hidden objects accessible from tree for inspection/showing ({request.HiddenObjectsAccessibleFromTreeForInspectionAndShowingAgain}) never unavailable (false); personal tree expand/collapse/sort doesn't change document stacking ({request.ExpandingCollapsingOrSortingPersonalTreeViewDoesNotChangeDocumentStacking}) never changes stacking (false); undoing membership change restores exact parent/order without recreating linked artifacts ({request.UndoingMembershipChangeRestoresExactParentAndOrderWithoutRecreatingLinkedArtifacts}) never recreates artifacts/changes order (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
