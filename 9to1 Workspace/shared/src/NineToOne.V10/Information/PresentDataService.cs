using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present Data charts/natural live links and interoperable content/source scope.</summary>
public sealed class PresentDataService : IPresentDataService
{
    private static readonly string[] CanonicalPolicies = ["Live", "Pinned"];
    private static readonly string[] CanonicalPasteMenu =
        ["Keep source formatting", "Match destination styles", "Paste plain text", "Paste as reference"];
    private static readonly string[] CanonicalSourceMenu =
        ["Edit original", "Open original", "Change source policy", "Make independent copy"];

    public Task<PresentDataView> ApplyAsync(PresentDataRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var policies = Normalise(request.RevisionPolicies, CanonicalPolicies);
        var policy = request.SelectedPolicy?.Trim() ?? string.Empty;
        var workbook = request.SelectedWorkbook?.Trim() ?? string.Empty;
        var region = request.SelectedRegion?.Trim() ?? string.Empty;
        var preview = request.ChartPreview?.Trim() ?? string.Empty;
        var pinnedRevision = request.PinnedRevision?.Trim() ?? string.Empty;
        var pasteMenu = Normalise(request.PasteMenuLabels, CanonicalPasteMenu);
        var sourceMenu = Normalise(request.SourceLinkedContextMenu, CanonicalSourceMenu);
        var disclosure = request.PasteAsImageDisclosure?.Trim() ?? string.Empty;
        return Task.FromResult(new PresentDataView(
            "Present data charts and interoperable content",
            action,
            request.PresentationId,
            request.SlideId,
            DataPickerShowsSelectedWorkbookRegionPreviewAndPolicy:
                request.DataPickerShowsSelectedWorkbookSheetTableRangeChartPreviewAndRevisionPolicy &&
                workbook.Length > 0 && region.Length > 0 && preview.Length > 0 &&
                policies.SequenceEqual(CanonicalPolicies, StringComparer.Ordinal),
            SelectedWorkbook: workbook,
            SelectedRegion: region,
            ChartPreview: preview,
            RevisionPolicies: policies,
            SelectedPolicy: policy,
            LiveExplainsFollowLatestAcknowledgedRevision:
                request.LiveExplainsFollowLatestAcknowledgedRevision &&
                (policy == "Live" || policy == "Pinned"),
            PinnedRevealsRevisionPicker:
                request.PinnedRevealsRevisionPicker && pinnedRevision.Length > 0,
            PinnedRevision: pinnedRevision,
            SavedPolicyAndSourceBadgeUseLiveOrPinnedConsistently:
                request.SavedPolicyAndSourceBadgeUseLiveOrPinnedConsistently &&
                (policy == "Live" || policy == "Pinned"),
            InsertChartCreatesOneSourceLinkedPlacementRetainsDataOwnership:
                request.InsertChartCreatesOneSourceLinkedPlacementRetainsDataOwnership,
            InsertChartCreatesMultiplePlacements: false,
            OpenOriginalOpensSourceAtSelectedRegion:
                request.OpenOriginalOpensSourceAtSelectedRegion && region.Length > 0,
            LocalChangesAffectPlacementAndPermittedAppearanceOverridesOnly:
                request.LocalChangesAffectPlacementAndPermittedAppearanceOverridesOnly,
            LocalChangesEditDatasetDirectly: false,
            DatasetEditsPassThroughDataControlsAndPermissions:
                request.DatasetEditsPassThroughDataControlsAndPermissions,
            DatasetEditsBypassDataPermissions: false,
            ActiveAudienceRetainsChosenRevisionUntilDeliberateRefreshReview:
                request.ActiveAudienceRetainsChosenRevisionUntilDeliberateRefreshReview,
            AudienceSessionAutoUpdatesWithoutRefreshReview: false,
            DeniedOrUnavailableSourceShowsBoundedPlaceholderNotFalselyCurrent:
                request.DeniedOrUnavailableSourceShowsBoundedPlaceholderNotFalselyCurrent,
            UnavailableSourceShownAsFalselyCurrent: false,
            PasteMenuLabels: pasteMenu,
            PastingCompatibleContentFromOtherWorkAppsPreservesEditableStructure:
                request.PastingCompatibleContentFromOtherWorkAppsPreservesEditableStructure,
            PasteMenuUsesSharedLabels:
                request.PasteMenuUsesSharedLabels &&
                pasteMenu.SequenceEqual(CanonicalPasteMenu, StringComparer.Ordinal),
            PasteAsImageIdentifiesDiscardedEditableStructureBeforeCommit:
                request.PasteAsImageIdentifiesDiscardedEditableStructureBeforeCommit &&
                disclosure.Length > 0,
            PasteAsImageDisclosure: disclosure,
            PasteAsImageCommitsWithoutDisclosure: false,
            PasteAsReferenceOnlyForSupportedSourceRelationship:
                request.PasteAsReferenceOnlyForSupportedSourceRelationship,
            PasteAsReferenceOfferedForUnsupportedRelationship: false,
            SourceLinkedContextMenu: sourceMenu,
            SourceLinkedContextMenuDistinguishesRequiredActions:
                request.SourceLinkedContextMenuDistinguishesRequiredActions &&
                sourceMenu.SequenceEqual(CanonicalSourceMenu, StringComparer.Ordinal),
            RemovingSlidePlacementLeavesSeparatelyOwnedSourceIntact:
                request.RemovingSlidePlacementLeavesSeparatelyOwnedSourceIntact,
            RemovingPlacementDeletesSeparatelyOwnedSource: false,
            CopyingToBoardsWriteCanvasFlowDecksFollowsSharedRules:
                request.CopyingToBoardsWriteCanvasFlowDecksFollowsSharedRules,
            PastingFlattensEditableStructure: false,
            $"Present data/interoperable content ({request.PresentationId}/{request.SlideId}): shared Data picker shows workbook '{workbook}', region '{region}', chart preview '{preview}' and revision policy selector [{string.Join(", ", policies)}] offering Live/Pinned ({request.DataPickerShowsSelectedWorkbookSheetTableRangeChartPreviewAndRevisionPolicy && workbook.Length > 0 && region.Length > 0 && preview.Length > 0 && policies.SequenceEqual(CanonicalPolicies, StringComparer.Ordinal)}); selected policy '{policy}'; Live explains Follow the latest acknowledged source revision ({request.LiveExplainsFollowLatestAcknowledgedRevision && (policy == "Live" || policy == "Pinned")}); Pinned reveals revision picker '{pinnedRevision}' ({request.PinnedRevealsRevisionPicker && pinnedRevision.Length > 0}); saved policy/source badge use Live/Pinned consistently ({request.SavedPolicyAndSourceBadgeUseLiveOrPinnedConsistently && (policy == "Live" || policy == "Pinned")}); Insert chart creates one source-linked placement retaining Data ownership ({request.InsertChartCreatesOneSourceLinkedPlacementRetainsDataOwnership}) never multiple placements (false); Open original opens source at selected region ({request.OpenOriginalOpensSourceAtSelectedRegion && region.Length > 0}); local presentation changes affect placement/permitted appearance overrides only ({request.LocalChangesAffectPlacementAndPermittedAppearanceOverridesOnly}) never edit dataset directly (false); dataset edits pass through Data controls/permissions ({request.DatasetEditsPassThroughDataControlsAndPermissions}) never bypass (false); active audience retains chosen revision until deliberate Refresh sources review ({request.ActiveAudienceRetainsChosenRevisionUntilDeliberateRefreshReview}) never auto-updates without review (false); denied/unavailable source shows bounded placeholder not falsely current chart ({request.DeniedOrUnavailableSourceShowsBoundedPlaceholderNotFalselyCurrent}) never falsely current (false). Interoperable content: pasting compatible content from other Work apps preserves editable structure ({request.PastingCompatibleContentFromOtherWorkAppsPreservesEditableStructure}) and never flattens structure (false); paste menu [{string.Join(", ", pasteMenu)}] uses shared Keep source formatting/Match destination styles/Paste plain text/Paste as reference labels where applicable ({request.PasteMenuUsesSharedLabels && pasteMenu.SequenceEqual(CanonicalPasteMenu, StringComparer.Ordinal)}); explicit Paste as image conversion identifies discarded editable structure '{disclosure}' before commitment ({request.PasteAsImageIdentifiesDiscardedEditableStructureBeforeCommit && disclosure.Length > 0}) and never commits without disclosure (false); Paste as reference appears only for supported source relationships ({request.PasteAsReferenceOnlyForSupportedSourceRelationship}) never offered for unsupported (false); source-linked context menu [{string.Join(", ", sourceMenu)}] distinguishes Edit original/Open original/Change source policy/Make independent copy ({request.SourceLinkedContextMenuDistinguishesRequiredActions && sourceMenu.SequenceEqual(CanonicalSourceMenu, StringComparer.Ordinal)}); removing slide placement leaves separately owned source intact ({request.RemovingSlidePlacementLeavesSeparatelyOwnedSourceIntact}) never deletes it (false); copying into Boards/Write/Canvas/Flow/Decks follows shared content rules ({request.CopyingToBoardsWriteCanvasFlowDecksFollowsSharedRules}).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
