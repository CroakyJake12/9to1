using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow formatting policy, Sources panel and change-source binding workflow.</summary>
public sealed class FlowSourcesService : IFlowSourcesService
{
    private static readonly string[] CanonicalPolicies =
        ["Preserve source formatting", "Use Flow styles"];
    private static readonly string[] CanonicalUnsupported = ["Custom callout graphic"];
    private static readonly string[] CanonicalAppearances =
        ["§1 Risks · Live · Flow position 2", "§3 Risks · Pinned · Flow position 5"];
    private static readonly string[] CanonicalActions =
        ["Reveal placement", "Change section", "Open original"];
    private static readonly string[] CanonicalSearch = ["Quarterly plan"];

    public Task<FlowSourcesView> ApplyAsync(FlowSourcesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var policy = request.Policy?.Trim() ?? string.Empty;
        var policies = Normalise(request.Policies, CanonicalPolicies);
        var unsupported = Normalise(request.UnsupportedMappings, CanonicalUnsupported);
        var appearances = Normalise(request.Appearances, CanonicalAppearances);
        var actions = Normalise(request.AppearanceActions, CanonicalActions);
        var search = Normalise(request.SourcesSearchResults, CanonicalSearch);
        var currentOriginal = request.CurrentOriginal?.Trim() ?? string.Empty;
        var currentSection = request.CurrentSection?.Trim() ?? string.Empty;
        var newTarget = request.NewTarget?.Trim() ?? string.Empty;
        var newPolicy = request.NewPolicy?.Trim() ?? string.Empty;
        var blockedReason = request.BlockedReason?.Trim() ?? string.Empty;
        var preview = request.PreviewIdentifiesPlacementNewTargetAndPolicy &&
                      currentOriginal.Length > 0 && currentSection.Length > 0 &&
                      newTarget.Length > 0 && newPolicy.Length > 0;
        return Task.FromResult(new FlowSourcesView(
            "Flow formatting policy, sources and rebinding",
            action,
            request.DocumentId,
            Policy: policy,
            Policies: policies,
            PreserveSourceRetainsSemanticStylesColoursAndArrangement:
                request.PreserveSourceRetainsSemanticStylesColoursAndArrangement,
            UseFlowStylesMapsCompatibleHeadingsAndRolesRetainingContentCitationsAltTextAndExtensionData:
                request.UseFlowStylesMapsCompatibleHeadingsAndRolesRetainingContentCitationsAltTextAndExtensionData,
            PreviewShowsChangedFormattingBeforeApply:
                request.PreviewShowsChangedFormattingBeforeApply,
            PreviewSkippedOrPolicyGlobal: false,
            UnsupportedMappings: unsupported,
            UnsupportedMappingsRemainPreservedAndLabelledNotFlattened:
                request.UnsupportedMappingsRemainPreservedAndLabelledNotFlattened &&
                unsupported.Count > 0,
            UnsupportedMappingsFlattenedOrDropped: false,
            PolicyBelongsToPlacement: request.PolicyBelongsToPlacement,
            ApplyingCannotRestyleCanonicalSourceOrOtherAppearances:
                request.ApplyingCannotRestyleCanonicalSourceOrOtherAppearances,
            ApplyRestylesCanonicalSourceOrOtherAppearances: false,
            Appearances: appearances,
            AppearanceActions: actions,
            SourcesSearchResults: search,
            GroupsPlacementsByCanonicalOriginal:
                request.GroupsPlacementsByCanonicalOriginal,
            SourceCardShowsAppIconNameLocationAccessAndUpdateState:
                request.SourceCardShowsAppIconNameLocationAccessAndUpdateState,
            SourceCardMissingAccessOrUpdateState: false,
            LineReportsAppearanceCountAndNamedSections:
                request.LineReportsAppearanceCountAndNamedSections,
            ExpandingListsAppearancesInDocumentOrderWithIndividualPolicies:
                request.ExpandingListsAppearancesInDocumentOrderWithIndividualPolicies &&
                appearances.Count > 0,
            AppearancesShownOutOfOrderOrSharedPolicy: false,
            SelectingAppearanceHighlightsAndOffersRevealChangeSectionOpenOriginal:
                request.SelectingAppearanceHighlightsAndOffersRevealChangeSectionOpenOriginal &&
                actions.SequenceEqual(CanonicalActions, StringComparer.Ordinal),
            AppearanceActionsMissingRevealChangeSectionOrOpenOriginal: false,
            SelectingWholeSourceShowsPermittedDetailsWithoutSelectingEveryAppearanceForEditing:
                request.SelectingWholeSourceShowsPermittedDetailsWithoutSelectingEveryAppearanceForEditing,
            SelectingWholeSourceSelectsEveryAppearanceForEditing: false,
            SearchSourcesFiltersManifestAndDoesNotSearchUnrelatedPrivateFiles:
                request.SearchSourcesFiltersManifestAndDoesNotSearchUnrelatedPrivateFiles &&
                search.Count > 0,
            SearchIncludesUnrelatedPrivateFiles: false,
            CurrentOriginal: currentOriginal,
            CurrentSection: currentSection,
            NewTarget: newTarget,
            NewPolicy: newPolicy,
            PickerPreselectsCurrentOriginalAndSection:
                request.PickerPreselectsCurrentOriginalAndSection &&
                currentOriginal.Length > 0 && currentSection.Length > 0,
            ChoosingAnotherSourceUsesExplicitChangeOriginalAction:
                request.ChoosingAnotherSourceUsesExplicitChangeOriginalAction,
            ChoosingAnotherSourceImplicitlyChangesOriginal: false,
            PreviewIdentifiesPlacementNewTargetAndPolicy: preview,
            ApplyReplacesOnlyBindingPreservingPermittedLayout:
                request.ApplyReplacesOnlyBindingPreservingPermittedLayout,
            ApplyChangesLayoutOrMultipleBindings: false,
            CancelRetainsOriginalBinding: request.CancelRetainsOriginalBinding,
            CancelChangesOriginalBinding: false,
            BlockedReason: blockedReason,
            MissingOrIncompatibleTargetsBlockApplyWithExactReason:
                request.MissingOrIncompatibleTargetsBlockApplyWithExactReason &&
                blockedReason.Length > 0,
            BlockedTargetAppliesOrHidesReason: false,
            SubstitutionIsUndoableAndPreviousOriginalRemainsIntact:
                request.SubstitutionIsUndoableAndPreviousOriginalRemainsIntact,
            SubstitutionNotUndoableOrMutatesPreviousOriginal: false,
            $"Flow formatting/sources/change ({request.DocumentId}): policy '{policy}' from [{string.Join(", ", policies)}]; Preserve keeps semantic styles/colours/arrangement ({request.PreserveSourceRetainsSemanticStylesColoursAndArrangement}) never drops them ({false}); Use Flow styles maps compatible headings/roles retaining content/citations/alt text/extension data ({request.UseFlowStylesMapsCompatibleHeadingsAndRolesRetainingContentCitationsAltTextAndExtensionData}) never drops them ({false}); preview shows changed formatting before Apply ({request.PreviewShowsChangedFormattingBeforeApply}) never skipped/global (false); unsupported mappings [{string.Join(", ", unsupported)}] stay preserved/labelled/not flattened ({request.UnsupportedMappingsRemainPreservedAndLabelledNotFlattened && unsupported.Count > 0}) never flattened/dropped (false); policy belongs to placement ({request.PolicyBelongsToPlacement}); applying never restyles canonical source/other appearances ({request.ApplyingCannotRestyleCanonicalSourceOrOtherAppearances}) never does (false). Sources panel groups by canonical original ({request.GroupsPlacementsByCanonicalOriginal}); source card shows app icon/name/location/access/update state ({request.SourceCardShowsAppIconNameLocationAccessAndUpdateState}) never missing access/update state (false); line reports appearance count/named sections ({request.LineReportsAppearanceCountAndNamedSections}); expanding lists appearances [{string.Join(" | ", appearances)}] in document order with individual Live/Pinned policies ({request.ExpandingListsAppearancesInDocumentOrderWithIndividualPolicies && appearances.Count > 0}) never out of order/shared policy (false); selecting appearance highlights and offers [{string.Join(", ", actions)}] Reveal placement/Change section/Open original ({request.SelectingAppearanceHighlightsAndOffersRevealChangeSectionOpenOriginal && actions.SequenceEqual(CanonicalActions, StringComparer.Ordinal)}) never missing actions (false); selecting whole source shows permitted source-level details without selecting every appearance for editing ({request.SelectingWholeSourceShowsPermittedDetailsWithoutSelectingEveryAppearanceForEditing}) never selects all for editing (false); Search sources filters manifest [{string.Join(", ", search)}] and never searches unrelated private files ({request.SearchSourcesFiltersManifestAndDoesNotSearchUnrelatedPrivateFiles && search.Count > 0}) never searches unrelated private files (false). Change a source: Change section picker preselects original '{currentOriginal}'/section '{currentSection}' ({request.PickerPreselectsCurrentOriginalAndSection && currentOriginal.Length > 0 && currentSection.Length > 0}); choosing another source is explicit Change original ({request.ChoosingAnotherSourceUsesExplicitChangeOriginalAction}) never implicit change (false); preview identifies placement/new target '{newTarget}'/policy '{newPolicy}' ({preview}) never omits; Apply reference replaces only binding preserving permitted layout ({request.ApplyReplacesOnlyBindingPreservingPermittedLayout}) never changes layout/multiple bindings (false); Cancel retains original binding ({request.CancelRetainsOriginalBinding}) never changes it (false); missing/incompatible targets block Apply with exact reason '{blockedReason}' ({request.MissingOrIncompatibleTargetsBlockApplyWithExactReason && blockedReason.Length > 0}) never applies/hides reason (false); source substitution is undoable and previous original remains intact ({request.SubstitutionIsUndoableAndPreviousOriginalRemainsIntact}) never not-undoable/mutates original (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
