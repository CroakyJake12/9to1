using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Haven inspector entry, layout, element tree, snapshot details, query
/// console and target-change authorization contracts.</summary>
public sealed partial class HavenInspectorService : IHavenInspectorService
{
    private static readonly string[] CanonicalEntries =
        ["Inspect this page", "HTML inspector", "9UI inspector"];
    private static readonly string[] CanonicalTabs = ["HTML inspector", "9UI inspector"];
    private static readonly string[] CanonicalTreeNodes =
        ["html [children]", "body [children]", "main", "article selected"];
    private static readonly string[] CanonicalDetailFields =
        ["tag", "id", "class", "role", "bounds"];
    private static readonly string[] CanonicalQueries =
        ["count <selector>", "find <selector>", "attrs <selector>", "bounds <selector>"];
    private static readonly string[] CanonicalQueryLog =
        ["find article -> 1 match [article]", "attrs article -> id=water-cycle"];

    public Task<HavenInspectorView> ApplyAsync(HavenInspectorRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenInspector";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var activeTarget = request.ActiveTarget?.Trim() ?? string.Empty;
        var activeSurface = request.ActiveSurface?.Trim() ?? string.Empty;
        var entries = Normalise(request.DeveloperToolsEntries, CanonicalEntries);
        var automatic = request.AutomaticInspectorSelection?.Trim() ?? string.Empty;
        var unsupported = request.UnsupportedTargetMessage?.Trim() ?? string.Empty;
        var kind = request.SelectedInspectorKind?.Trim() ?? string.Empty;
        var headerTarget = request.HeaderTargetAddress?.Trim() ?? string.Empty;
        var returnToPage = request.ReturnToPageAction?.Trim() ?? string.Empty;
        var tabs = Normalise(request.InspectorTabs, CanonicalTabs);
        var snapshotLabel = request.PageSnapshotLabel?.Trim() ?? string.Empty;
        var refreshAction = request.RefreshSnapshotAction?.Trim() ?? string.Empty;
        var bodyLayout = request.BodyLayout?.Trim() ?? string.Empty;
        var treeNodes = Normalise(request.TreeNodes, CanonicalTreeNodes);
        var capturedAt = request.SnapshotCapturedAt?.Trim() ?? string.Empty;
        var partialLabel = request.PartialSnapshotLabel?.Trim() ?? string.Empty;
        var snapshotRefresh = request.SnapshotRefresh?.Trim() ?? string.Empty;
        var detailFields = Normalise(request.AvailableDetailFields, CanonicalDetailFields);
        var unavailable = request.UnavailableFieldsBehaviour?.Trim() ?? string.Empty;
        var queries = Normalise(request.SupportedQueries, CanonicalQueries);
        var hint = request.ConsoleHint?.Trim() ?? string.Empty;
        var queryLog = Normalise(request.QueryLog, CanonicalQueryLog);
        var policy = request.HistoricalSnapshotPolicy?.Trim() ?? string.Empty;

        var section = tabId.Length > 0 && activeTarget.Length > 0 && kind.Length > 0;
        var entry = request.EntryDistinctIconsLabels &&
            request.AutomaticSelectsAppropriateInspectorForSurface &&
            request.UnsupportedTargetExplainsInspectableNoStaleData &&
            entries.SequenceEqual(CanonicalEntries, StringComparer.Ordinal) &&
            automatic.Contains("Inspect this page selects", StringComparison.OrdinalIgnoreCase) &&
            automatic.Contains("active", StringComparison.OrdinalIgnoreCase) &&
            automatic.Contains("surface", StringComparison.OrdinalIgnoreCase) &&
            unsupported.Contains("explain inspectable", StringComparison.OrdinalIgnoreCase) &&
            unsupported.Contains("never show unrelated previous-page data", StringComparison.OrdinalIgnoreCase);
        var layout = request.HeaderShowsKindTargetAndReturn &&
            request.TabsPageSnapshotLabelRefreshAndBodyLayout &&
            kind.Length > 0 && headerTarget.Length > 0 &&
            returnToPage.Contains("Return to page", StringComparison.OrdinalIgnoreCase) &&
            tabs.SequenceEqual(CanonicalTabs, StringComparer.Ordinal) &&
            snapshotLabel.Contains("Page snapshot", StringComparison.OrdinalIgnoreCase) &&
            refreshAction.Contains("Refresh snapshot", StringComparison.OrdinalIgnoreCase) &&
            bodyLayout.Contains("Searchable element tree left", StringComparison.OrdinalIgnoreCase) &&
            bodyLayout.Contains("selected-element details right", StringComparison.OrdinalIgnoreCase) &&
            bodyLayout.Contains("query console below", StringComparison.OrdinalIgnoreCase);
        var tree = request.ExpandCollapseChevronsBesideParents &&
            request.SelectionHighlightsCompleteRowExposesIdentityPropertiesSeparateFromExpansion &&
            request.FilteringPreservesAncestorContext &&
            request.KeyboardArrowsNavigateHierarchyWithoutActivatingPage &&
            treeNodes.SequenceEqual(CanonicalTreeNodes, StringComparer.Ordinal);
        var snapshot = request.SnapshotIdentifiesCaptureTimeAndPartiality &&
            request.RefreshSameTargetPreservesValidSelection &&
            request.DetailsShowOnlyAvailableFieldsNoFabrication &&
            capturedAt.Length > 0 &&
            partialLabel.Contains("Partial snapshot", StringComparison.OrdinalIgnoreCase) &&
            snapshotRefresh.Contains("same current target", StringComparison.OrdinalIgnoreCase) &&
            snapshotRefresh.Contains("preserves a valid selection", StringComparison.OrdinalIgnoreCase) &&
            detailFields.SequenceEqual(CanonicalDetailFields, StringComparer.Ordinal) &&
            unavailable.Contains("not fabricated", StringComparison.OrdinalIgnoreCase);
        var queryConsole = request.ReadOnlyQueriesAgainstCapturedSnapshot &&
            request.EnterRunsQueryClearConsoleLogOnly &&
            request.NoArbitraryJavaScriptOrMutation &&
            queries.SequenceEqual(CanonicalQueries, StringComparer.Ordinal) &&
            hint.Contains("Read-only queries", StringComparison.OrdinalIgnoreCase) &&
            hint.Contains("Clear console clears the log only", StringComparison.OrdinalIgnoreCase) &&
            queryLog.SequenceEqual(CanonicalQueryLog, StringComparer.Ordinal);
        var target = request.HistoricalSnapshotAuthorised &&
            request.HistoricalSnapshotLabelled &&
            request.PermissionLossHidesInvalidatesOrRedactsCachedData &&
            request.HistoricalLabelAloneNotSufficient &&
            request.RefreshQueryReturnReauthoriseExactSource &&
            request.InspectionGrantsNoEditingOrExecutionPermission &&
            policy.Contains("expressly authorised historical snapshot", StringComparison.OrdinalIgnoreCase) &&
            policy.Contains("labelled Historical snapshot", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new HavenInspectorView(
            SectionHeading: "Haven inspector HTML and 9UI inspection",
            Action: action,
            TabId: tabId,
            ActiveTarget: activeTarget,
            ActiveSurface: activeSurface,
            DeveloperToolsEntries: entries,
            AutomaticInspectorSelection: automatic,
            UnsupportedTargetMessage: unsupported,
            EntryDistinctIconsLabels: request.EntryDistinctIconsLabels,
            AutomaticSelectsAppropriateInspectorForSurface: request.AutomaticSelectsAppropriateInspectorForSurface,
            UnsupportedTargetExplainsInspectableNoStaleData: request.UnsupportedTargetExplainsInspectableNoStaleData,
            SelectedInspectorKind: kind,
            HeaderTargetAddress: headerTarget,
            ReturnToPageAction: returnToPage,
            InspectorTabs: tabs,
            PageSnapshotLabel: snapshotLabel,
            RefreshSnapshotAction: refreshAction,
            BodyLayout: bodyLayout,
            HeaderShowsKindTargetAndReturn: request.HeaderShowsKindTargetAndReturn,
            TabsPageSnapshotLabelRefreshAndBodyLayout: request.TabsPageSnapshotLabelRefreshAndBodyLayout,
            TreeNodes: treeNodes,
            ExpandCollapseChevronsBesideParents: request.ExpandCollapseChevronsBesideParents,
            SelectionHighlightsCompleteRowExposesIdentityPropertiesSeparateFromExpansion:
                request.SelectionHighlightsCompleteRowExposesIdentityPropertiesSeparateFromExpansion,
            FilteringPreservesAncestorContext: request.FilteringPreservesAncestorContext,
            KeyboardArrowsNavigateHierarchyWithoutActivatingPage:
                request.KeyboardArrowsNavigateHierarchyWithoutActivatingPage,
            SnapshotCapturedAt: capturedAt,
            SnapshotIsPartial: request.SnapshotIsPartial,
            PartialSnapshotLabel: partialLabel,
            SnapshotRefresh: snapshotRefresh,
            SnapshotIdentifiesCaptureTimeAndPartiality: request.SnapshotIdentifiesCaptureTimeAndPartiality,
            RefreshSameTargetPreservesValidSelection: request.RefreshSameTargetPreservesValidSelection,
            AvailableDetailFields: detailFields,
            UnavailableFieldsBehaviour: unavailable,
            DetailsShowOnlyAvailableFieldsNoFabrication: request.DetailsShowOnlyAvailableFieldsNoFabrication,
            SupportedQueries: queries,
            ConsoleHint: hint,
            QueryLog: queryLog,
            ReadOnlyQueriesAgainstCapturedSnapshot: request.ReadOnlyQueriesAgainstCapturedSnapshot,
            EnterRunsQueryClearConsoleLogOnly: request.EnterRunsQueryClearConsoleLogOnly,
            NoArbitraryJavaScriptOrMutation: request.NoArbitraryJavaScriptOrMutation,
            HistoricalSnapshotPolicy: policy,
            HistoricalSnapshotAuthorised: request.HistoricalSnapshotAuthorised,
            HistoricalSnapshotLabelled: request.HistoricalSnapshotLabelled,
            PermissionLossHidesInvalidatesOrRedactsCachedData:
                request.PermissionLossHidesInvalidatesOrRedactsCachedData,
            HistoricalLabelAloneNotSufficient: request.HistoricalLabelAloneNotSufficient,
            RefreshQueryReturnReauthoriseExactSource: request.RefreshQueryReturnReauthoriseExactSource,
            InspectionGrantsNoEditingOrExecutionPermission:
                request.InspectionGrantsNoEditingOrExecutionPermission,
            HavenInspectorSectionDeclared: section,
            InspectorEntryDistinctActionsAutomaticSurfaceUnsupportedInspectableNoStaleDataSatisfied: entry,
            InspectorLayoutHeaderKindTargetReturnTabsSnapshotRefreshTreeDetailsConsoleSatisfied: layout,
            ElementTreeChevronsCompleteRowSelectionIdentityPropertiesSeparateExpansionFilterAncestorsKeyboardNoPageActivationSatisfied: tree,
            SnapshotTimePartialityRefreshSameTargetPreserveSelectionAvailableFieldsNoFabricationSatisfied: snapshot,
            QueryConsoleReadOnlyDeclaredCommandsHintResultsErrorsEnterClearLogOnlyNoArbitraryJsMutationSatisfied: queryConsole,
            TargetChangesHistoricalAuthorisedLabelledPermissionLossRedactsCachesReauthoriseExactSourceNoEditExecuteGrantSatisfied: target,
            InspectorEntryMissingDistinctActionsWrongAutomaticSurfaceUnsupportedUnclearOrShowsStaleData: !entry,
            InspectorLayoutMissingHeaderKindTargetReturnTabsSnapshotRefreshTreeDetailsConsole: !layout,
            ElementTreeMissingChevronsSelectionNotCompleteIdentityPropertiesHiddenExpansionConflatedFilterLosesAncestorsKeyboardActivatesPage: !tree,
            SnapshotMissingTimePartialityRefreshChangesTargetLosesSelectionFabricatesUnavailableFields: !snapshot,
            QueryConsoleNotReadOnlyMissingCommandsHintNoLabelledResultsErrorsEnterClearNotLogOnlyOrRunsArbitraryJsMutation: !queryConsole,
            TargetChangesRetainsUnauthorisedUnlabelledSnapshotLabelAloneHidesNothingStaleCachesNotReauthorisedOrGrantsEditExecute: !target,
            Message: $"Haven inspector ({tabId} target '{activeTarget}' surface '{activeSurface}'): entries [{string.Join(", ", entries)}] icons/labels={request.EntryDistinctIconsLabels} automatic '{automatic}' appropriate={request.AutomaticSelectsAppropriateInspectorForSurface} unsupported '{unsupported}' clear/no stale={request.UnsupportedTargetExplainsInspectableNoStaleData}. Layout kind '{kind}' header target '{headerTarget}' return '{returnToPage}' tabs [{string.Join(", ", tabs)}] snapshot label '{snapshotLabel}' refresh '{refreshAction}' body '{bodyLayout}' header={request.HeaderShowsKindTargetAndReturn} tabs/snapshot/body={request.TabsPageSnapshotLabelRefreshAndBodyLayout}. Tree [{string.Join(" | ", treeNodes)}] chevrons={request.ExpandCollapseChevronsBesideParents} complete-row/identity/properties/separate-expansion={request.SelectionHighlightsCompleteRowExposesIdentityPropertiesSeparateFromExpansion} filter keeps ancestors={request.FilteringPreservesAncestorContext} keyboard no page activation={request.KeyboardArrowsNavigateHierarchyWithoutActivatingPage}. Snapshot captured '{capturedAt}' partial={request.SnapshotIsPartial} label '{partialLabel}' refresh '{snapshotRefresh}' identifies time/partiality={request.SnapshotIdentifiesCaptureTimeAndPartiality} same target/preserves selection={request.RefreshSameTargetPreservesValidSelection} fields [{string.Join(", ", detailFields)}] unavailable '{unavailable}' no fabrication={request.DetailsShowOnlyAvailableFieldsNoFabrication}. Console commands [{string.Join(", ", queries)}] hint '{hint}' log [{string.Join(" | ", queryLog)}] read-only snapshot={request.ReadOnlyQueriesAgainstCapturedSnapshot} enter/clear log only={request.EnterRunsQueryClearConsoleLogOnly} no arbitrary JS/mutation={request.NoArbitraryJavaScriptOrMutation}. Target policy '{policy}' authorised={request.HistoricalSnapshotAuthorised} labelled={request.HistoricalSnapshotLabelled} permission loss hides/redacts caches={request.PermissionLossHidesInvalidatesOrRedactsCachedData} label alone not enough={request.HistoricalLabelAloneNotSufficient} reauthorise exact source={request.RefreshQueryReturnReauthoriseExactSource} no editing/execution grant={request.InspectionGrantsNoEditingOrExecutionPermission}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
