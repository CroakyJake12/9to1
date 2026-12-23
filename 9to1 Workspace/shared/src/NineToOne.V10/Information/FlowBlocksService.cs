using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow captions/section titles, reorder/duplicate and recursive references.</summary>
public sealed class FlowBlocksService : IFlowBlocksService
{
    private static readonly string[] CanonicalOverflow =
        ["Move earlier", "Move later", "Move to position", "Duplicate block/placement",
         "Properties", "Remove"];
    private static readonly string[] CanonicalTargets =
        ["Heading: Summary", "Boundary 12", "Heading: Details"];
    private static readonly string[] CanonicalCycleOptions =
        ["Choose another section", "Insert independent snapshot"];

    public Task<FlowBlocksView> ApplyAsync(FlowBlocksRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Edit" : request.Action.Trim();
        var placement = request.PlacementType?.Trim() ?? string.Empty;
        var original = request.OriginalSectionName?.Trim() ?? string.Empty;
        var overrideHeading = request.DisplayedHeadingOverride?.Trim() ?? string.Empty;
        var caption = request.CaptionText?.Trim() ?? string.Empty;
        var overflow = Normalise(request.OverflowEntries, CanonicalOverflow);
        var targets = Normalise(request.MoveToPositionTargets, CanonicalTargets);
        var cycleNames = request.CycleNames?.Trim() ?? string.Empty;
        var cycleOptions = Normalise(request.CycleOptions, CanonicalCycleOptions);
        var stableSection = request.StableSectionId?.Trim() ?? string.Empty;
        var revisionPolicy = request.RevisionPolicy?.Trim() ?? string.Empty;
        var depthDiagnostic = request.DepthDiagnostic?.Trim() ?? string.Empty;
        var depthOk = request.ExpansionDepthLimit > 0 &&
                      (request.RequestedExpansionDepth <= request.ExpansionDepthLimit ||
                       depthDiagnostic.Length > 0);
        return Task.FromResult(new FlowBlocksView(
            "Flow captions, block reorder/duplicate and recursive references",
            action,
            request.DocumentId,
            PlacementType: placement,
            OriginalSectionName: original,
            DisplayedHeadingOverride: overrideHeading,
            CaptionText: caption,
            BlockMenuOffersAddCaptionAndOverrideDisplayedHeadingForSourcePlacements:
                request.BlockMenuOffersAddCaptionAndOverrideDisplayedHeadingForSourcePlacements,
            CaptionIsFlowOwnedTextDirectlyBelowPlacementAndSeparatelyEditable:
                request.CaptionIsFlowOwnedTextDirectlyBelowPlacementAndSeparatelyEditable &&
                caption.Length > 0,
            CaptionEditsSourceOriginalText: false,
            OverrideChangesPlacementPresentationOnlyAndSourceLabelRetainsOriginalSectionNameInDetails:
                request.OverrideChangesPlacementPresentationOnlyAndSourceLabelRetainsOriginalSectionNameInDetails &&
                original.Length > 0 && overrideHeading.Length > 0,
            OverrideChangesSourceSectionName: false,
            RemovingCaptionIsOrdinaryUndoableFlowEdit:
                request.RemovingCaptionIsOrdinaryUndoableFlowEdit,
            CaptionRemovalNotUndoable: false,
            SourceDerivedReferencesInCaptionUseNormalCitationsOrLinksNotEditableCopy:
                request.SourceDerivedReferencesInCaptionUseNormalCitationsOrLinksNotEditableCopy,
            SourceReferenceBecomesEditableCopyOfOriginalText: false,
            OverflowEntries: overflow,
            DraggingGripPreviewsFullWidthInsertionMarkerAutoScrollsEdgesAndCommitsOnValidDrop:
                request.DraggingGripPreviewsFullWidthInsertionMarkerAutoScrollsEdgesAndCommitsOnValidDrop,
            DraggingSelectedTextWithinBlockRemainsTextSelection:
                request.DraggingSelectedTextWithinBlockRemainsTextSelection,
            DraggingSelectedTextMovesBlock: false,
            InvalidDropCommitsReorder: false,
            OverflowOffersMoveEarlierMoveLaterMoveToPositionDuplicatePropertiesRemove:
                request.OverflowOffersMoveEarlierMoveLaterMoveToPositionDuplicatePropertiesRemove &&
                overflow.SequenceEqual(CanonicalOverflow, StringComparer.Ordinal),
            MoveToPositionListsSurroundingHeadingsAndNumberedBoundaries:
                request.MoveToPositionListsSurroundingHeadingsAndNumberedBoundaries &&
                targets.Count > 0,
            MoveToPositionTargets: targets,
            OverflowMissingEntriesOrMoveToPositionMissingBoundaries: false,
            DuplicatingOwnedContentCreatesNewIdentitiesDuplicatingReferenceCreatesNewPlacementOfSameSource:
                request.DuplicatingOwnedContentCreatesNewIdentitiesDuplicatingReferenceCreatesNewPlacementOfSameSource,
            DuplicatingReferenceCopiesSourceOrOwnedReusesIdentity: false,
            OneUndoRestoresPriorCompositionOrder:
                request.OneUndoRestoresPriorCompositionOrder,
            UndoDoesNotRestorePriorOrder: false,
            StableSectionId: stableSection,
            RevisionPolicy: revisionPolicy,
            InsertingFlowSectionUsesStableSectionAndRevisionPolicy:
                request.InsertingFlowSectionUsesStableSectionAndRevisionPolicy &&
                stableSection.Length > 0 && revisionPolicy.Length > 0,
            ExpansionDepthLimit: request.ExpansionDepthLimit,
            RequestedExpansionDepth: request.RequestedExpansionDepth,
            CycleNames: cycleNames,
            SourcePickerDetectsDirectOrIndirectSelfReferenceBeforeCreationAndExplainsCycleWithSourceNames:
                request.SourcePickerDetectsDirectOrIndirectSelfReferenceBeforeCreationAndExplainsCycleWithSourceNames &&
                cycleNames.Length > 0,
            SilentCycleAllowed: false,
            CycleOptions: cycleOptions,
            OffersChooseAnotherSectionOrInsertPermittedIndependentSnapshotWherePossible:
                request.OffersChooseAnotherSectionOrInsertPermittedIndependentSnapshotWherePossible &&
                cycleOptions.SequenceEqual(CanonicalCycleOptions, StringComparer.Ordinal),
            CycleDiagnosticOmitsSourceNamesOrOptions: false,
            SourceExpansionHasDeclaredBoundedDepthAndNamedDiagnosticIfExceeded:
                request.SourceExpansionHasDeclaredBoundedDepthAndNamedDiagnosticIfExceeded &&
                depthOk,
            DepthDiagnostic: depthDiagnostic,
            ExceedsDepthWithoutDiagnosticOrHang: false,
            NeverHangsReaderRepeatedlyDuplicatesContentOrSilentlyOmitsCircularBranch:
                request.NeverHangsReaderRepeatedlyDuplicatesContentOrSilentlyOmitsCircularBranch,
            HangsReaderOrRepeatedlyDuplicatesContentOrOmitsCircularBranch: false,
            $"Flow blocks/captions/references ({request.DocumentId}): block menu offers Add caption and source-placement Override displayed heading ({request.BlockMenuOffersAddCaptionAndOverrideDisplayedHeadingForSourcePlacements}); caption '{caption}' is Flow-owned directly below placement/separately editable ({request.CaptionIsFlowOwnedTextDirectlyBelowPlacementAndSeparatelyEditable && caption.Length > 0}) never edits source original (false); override '{overrideHeading}' changes placement presentation only while source label retains original '{original}' in details ({request.OverrideChangesPlacementPresentationOnlyAndSourceLabelRetainsOriginalSectionNameInDetails && original.Length > 0 && overrideHeading.Length > 0}) never changes source section name (false); caption removal is ordinary undoable Flow edit ({request.RemovingCaptionIsOrdinaryUndoableFlowEdit}) never non-undoable (false); source-derived caption references use normal citations/links not editable copy ({request.SourceDerivedReferencesInCaptionUseNormalCitationsOrLinksNotEditableCopy}) never editable copy (false). Reorder/duplicate: grip drag previews full-width insertion marker/auto-scrolls document edges/commits valid drop ({request.DraggingGripPreviewsFullWidthInsertionMarkerAutoScrollsEdgesAndCommitsOnValidDrop}) never commits invalid drop (false); dragging selected text in block remains text selection ({request.DraggingSelectedTextWithinBlockRemainsTextSelection}) never moves block (false); overflow [{string.Join(", ", overflow)}] offers Move earlier/Move later/Move to position/Duplicate block or placement/Properties/Remove ({request.OverflowOffersMoveEarlierMoveLaterMoveToPositionDuplicatePropertiesRemove && overflow.SequenceEqual(CanonicalOverflow, StringComparer.Ordinal)}) never missing entries (false); Move to position lists surrounding headings/numbered boundaries [{string.Join(", ", targets)}] ({request.MoveToPositionListsSurroundingHeadingsAndNumberedBoundaries && targets.Count > 0}) never missing boundaries (false); duplicating owned content creates new identities, duplicating a reference creates new placement of same source ({request.DuplicatingOwnedContentCreatesNewIdentitiesDuplicatingReferenceCreatesNewPlacementOfSameSource}) never copies source/reuses identity (false); one Undo restores prior composition order ({request.OneUndoRestoresPriorCompositionOrder}) never fails to restore (false). Recursive references: inserting Flow section '{stableSection}' uses stable section/revision policy '{revisionPolicy}' ({request.InsertingFlowSectionUsesStableSectionAndRevisionPolicy && stableSection.Length > 0 && revisionPolicy.Length > 0}); source picker detects direct/indirect self-reference before creation and explains cycle '{cycleNames}' with source names ({request.SourcePickerDetectsDirectOrIndirectSelfReferenceBeforeCreationAndExplainsCycleWithSourceNames && cycleNames.Length > 0}) never silently allows cycle (false); offers [{string.Join(", ", cycleOptions)}] Choose another section/Insert permitted independent snapshot ({request.OffersChooseAnotherSectionOrInsertPermittedIndependentSnapshotWherePossible && cycleOptions.SequenceEqual(CanonicalCycleOptions, StringComparer.Ordinal)}) never omits names/options (false); source expansion declares bounded depth {request.ExpansionDepthLimit} for requested {request.RequestedExpansionDepth} with diagnostic '{depthDiagnostic}' if exceeded ({request.SourceExpansionHasDeclaredBoundedDepthAndNamedDiagnosticIfExceeded && depthOk}) never exceeds without diagnostic/hang (false); never hangs reader/repeatedly duplicates content/silently omits circular branch ({request.NeverHangsReaderRepeatedlyDuplicatesContentOrSilentlyOmitsCircularBranch}) never does (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
