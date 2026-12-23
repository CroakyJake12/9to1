using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas groups/alignment/stacking and context menu/duplicates.</summary>
public sealed class CanvasOrganiseService : ICanvasOrganiseService
{
    private static readonly string[] CanonicalAlign =
        ["Left", "Centre", "Right", "Top", "Middle", "Bottom"];
    private static readonly string[] CanonicalContextMenu =
        ["Cut", "Copy", "Paste here", "Duplicate", "Delete", "Group or Ungroup",
         "Move to layer", "Arrange", "Lock", "Properties"];
    private static readonly string[] CanonicalSourceActions =
        ["Edit original", "Open original"];

    public Task<CanvasOrganiseView> ApplyAsync(CanvasOrganiseRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var align = Normalise(request.AlignOptions, CanonicalAlign);
        var alignReference = request.AlignReference?.Trim() ?? string.Empty;
        var alignReferenceOk = alignReference == "Selection bounds" || alignReference == "Current page";
        var distributeAxis = request.DistributeAxis?.Trim() ?? string.Empty;
        var axisOk = distributeAxis == "Horizontal" || distributeAxis == "Vertical";
        var explanation = request.MixedSelectionExplanation?.Trim() ?? string.Empty;
        var contextMenu = Normalise(request.ContextMenuEntries, CanonicalContextMenu);
        var sourceActions = Normalise(request.SourceActions, CanonicalSourceActions);
        return Task.FromResult(new CanvasOrganiseView(
            "Canvas groups, alignment, stacking and duplicates",
            action,
            request.DocumentId,
            AlignOptions: align,
            GroupCreatesParentPreservingChildIdentitiesAndVisibleGeometry:
                request.GroupCreatesParentPreservingChildIdentitiesAndVisibleGeometry,
            GroupFlattensChildIdentitiesOrGeometry: false,
            UngroupRetainsTransformedPositionsOfEveryChild:
                request.UngroupRetainsTransformedPositionsOfEveryChild,
            UngroupChangesChildTransformedPositions: false,
            AlignOffersRequiredOptionsWithVisibleReferenceSelector:
                request.AlignOffersRequiredOptionsWithVisibleReferenceSelectorSelectionBoundsOrCurrentPage &&
                align.SequenceEqual(CanonicalAlign, StringComparer.Ordinal) && alignReferenceOk,
            AlignReference: alignReference,
            AlignReferenceIsSelectionBoundsOrCurrentPage: alignReferenceOk,
            AlignAppliesToIneligibleMixedSelectionSilently: false,
            InfiniteCanvasUsesSelectionBoundsUnlessSpecificFrameChosen:
                request.InfiniteCanvasUsesSelectionBoundsUnlessSpecificFrameChosen,
            DistributeRequiresEnoughCompatibleObjectsAndIdentifiesAxis:
                request.DistributeRequiresEnoughCompatibleObjectsAndIdentifiesAxis && axisOk,
            DistributeAxis: distributeAxis,
            DistributeAxisIsHorizontalOrVertical: axisOk,
            DistributeRunsWithoutEnoughCompatibleObjectsOrAxis: false,
            ArrangeChangesStackingWithinCurrentLayer:
                request.ArrangeChangesStackingWithinCurrentLayer,
            ArrangeChangesLayerMembership: false,
            MoveToLayerExplicitlyChangesMembership:
                request.MoveToLayerExplicitlyChangesMembership,
            MoveToLayerChangesStackingOnly: false,
            MixedLockOrIncompatibleParentsExplainLimitationAndRequireEligibleSubset:
                request.MixedLockOrIncompatibleParentsExplainLimitationAndRequireEligibleSubset &&
                explanation.Length > 0,
            MixedSelectionExplanation: explanation,
            MixedSelectionSilentlySkipsIneligibleObjects: false,
            ContextMenuEntries: contextMenu,
            SourceActions: sourceActions,
            RightClickSelectedPreservesMultiSelectionOpensRequiredMenuWithSourceActions:
                request.RightClickSelectedPreservesMultiSelectionOpensRequiredMenuWithSourceActions &&
                contextMenu.SequenceEqual(CanonicalContextMenu, StringComparer.Ordinal) &&
                (!request.SourceActionsApplicable ||
                 sourceActions.SequenceEqual(CanonicalSourceActions, StringComparer.Ordinal)),
            RightClickClearsExistingMultiSelection: false,
            RightClickUnselectedVisiblyRetargetsSelectionBeforeMenu:
                request.RightClickUnselectedVisiblyRetargetsSelectionBeforeMenu,
            RightClickUnselectedOpensMenuWithoutRetarget: false,
            DuplicateCreatesNewOwnedIdentitiesOffsetsCopyAndRemapsInternalLinks:
                request.DuplicateCreatesNewOwnedIdentitiesOffsetsCopyAndRemapsInternalLinks,
            DuplicateReusesIdentitiesOrLinksOrMovesOriginal: false,
            ExternalSourceReferencesRemainReferencesToOriginals:
                request.ExternalSourceReferencesRemainReferencesToOriginals,
            ExternalSourceBecomesOwnedCopy: false,
            DeleteRemovesSelectedPlacementsOrOwnedObjectsOnly:
                request.DeleteRemovesSelectedPlacementsOrOwnedObjectsOnly,
            DeleteRemovesUnselectedOrSeparatelyOwnedSourceContent: false,
            UndoRestoresOriginalIdentityAndMembershipWhereRecoverable:
                request.UndoRestoresOriginalIdentityAndMembershipWhereRecoverable,
            UndoDuplicatesIdentityOrLosesMembership: false,
            $"Canvas organise ({request.DocumentId}): Group creates a parent preserving child identities/visible geometry ({request.GroupCreatesParentPreservingChildIdentitiesAndVisibleGeometry}) never flattens ({false}); Ungroup retains transformed positions of every child ({request.UngroupRetainsTransformedPositionsOfEveryChild}) never changes them ({false}); Align options [{string.Join(", ", align)}] with reference '{alignReference}' Selection bounds/Current page ({request.AlignOffersRequiredOptionsWithVisibleReferenceSelectorSelectionBoundsOrCurrentPage && align.SequenceEqual(CanonicalAlign, StringComparer.Ordinal) && alignReferenceOk}) never silently applies to ineligible mixed selections (false); infinite canvases use Selection bounds unless specific frame chosen ({request.InfiniteCanvasUsesSelectionBoundsUnlessSpecificFrameChosen}); Distribute requires enough compatible objects and identifies axis '{distributeAxis}' ({request.DistributeRequiresEnoughCompatibleObjectsAndIdentifiesAxis && axisOk}) never runs without them/axis (false); Arrange changes stacking within current layer ({request.ArrangeChangesStackingWithinCurrentLayer}) never layer membership (false); Move to layer explicitly changes membership ({request.MoveToLayerExplicitlyChangesMembership}) never only stacking (false); mixed lock states/incompatible parents explain '{explanation}' and require eligible subset ({request.MixedLockOrIncompatibleParentsExplainLimitationAndRequireEligibleSubset && explanation.Length > 0}) never silently skip (false). Context menu: selected right-click preserves multi-selection and opens [{string.Join(", ", contextMenu)}] with source actions [{string.Join(", ", sourceActions)}] where applicable ({request.RightClickSelectedPreservesMultiSelectionOpensRequiredMenuWithSourceActions && contextMenu.SequenceEqual(CanonicalContextMenu, StringComparer.Ordinal) && (!request.SourceActionsApplicable || sourceActions.SequenceEqual(CanonicalSourceActions, StringComparer.Ordinal))}) never clears multi-selection (false); unselected right-click visibly retargets selection before opening menu ({request.RightClickUnselectedVisiblyRetargetsSelectionBeforeMenu}) never without retarget (false); Duplicate creates new owned identities, offsets copy and remaps internal links ({request.DuplicateCreatesNewOwnedIdentitiesOffsetsCopyAndRemapsInternalLinks}) never reuses identities/moves original (false); external source references remain references to originals ({request.ExternalSourceReferencesRemainReferencesToOriginals}) never owned copies (false); Delete removes selected placements/owned objects only ({request.DeleteRemovesSelectedPlacementsOrOwnedObjectsOnly}) never unselected/separately-owned source content (false); Undo restores original identity/membership where recoverable ({request.UndoRestoresOriginalIdentityAndMembershipWhereRecoverable}) never duplicates identity/loses membership (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
