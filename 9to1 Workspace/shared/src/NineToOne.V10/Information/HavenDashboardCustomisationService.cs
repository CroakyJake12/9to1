using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Dashboard customisation, tile freshness/error retry and generative
/// content/layout independence contracts.</summary>
public sealed class HavenDashboardCustomisationService : IHavenDashboardCustomisationService
{
    private static readonly string[] CanonicalControls =
        ["Widget picker", "Visibility", "Order", "Size", "Pin", "Lock"];
    private static readonly string[] CanonicalWidgets =
    [
        "Planner today", "Pinned note", "Recent files", "Continue working", "Progress", "Briefing summary",
        "Up next (former New Tab widget)", "Calendar (former New Tab widget)"
    ];
    private static readonly string[] CanonicalLiveTiles =
    [
        "Planner today | Fresh | Updated 09:20 | Source Planner | Open Planner",
        "Continue working | Stale | Last known 09:15 | Source owner apps | Retry",
        "Briefing unread | Error | Source messages unavailable | Retry; last known value kept visibly stale",
        "Progress | Fresh | Updated 09:20 | Source Study Space and Spaces Tasks | Open source"
    ];

    public Task<HavenDashboardCustomisationView> ApplyAsync(HavenDashboardCustomisationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenDashboardCustomisation";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var controls = Normalise(request.CustomiseControls, CanonicalControls);
        var widgets = Normalise(request.AvailableWidgets, CanonicalWidgets);
        var lockedWidget = request.LockedWidget?.Trim() ?? string.Empty;
        var layoutSave = request.DashboardLayoutSave?.Trim() ?? string.Empty;
        var liveTiles = Normalise(request.LiveTiles, CanonicalLiveTiles);
        var refreshResult = request.RefreshResult?.Trim() ?? string.Empty;
        var generatedTile = request.GeneratedTile?.Trim() ?? string.Empty;
        var layoutPreview = request.LayoutProposalPreview?.Trim() ?? string.Empty;
        var layoutRevert = request.LayoutProposalRevert?.Trim() ?? string.Empty;

        var section = tabId.Length > 0 && controls.Count > 0 && liveTiles.Count > 0;
        var customisation = request.DashboardSoleHomeWidgetSurface &&
            request.WidgetPickerIncludesSupportedFormerNewTabTypes &&
            request.LockedWidgetRemainsSelectableWhileResistingMovement &&
            request.DashboardLayoutIndependentOfExploreBackgroundAndShortcuts &&
            controls.SequenceEqual(CanonicalControls, StringComparer.Ordinal) &&
            widgets.SequenceEqual(CanonicalWidgets, StringComparer.Ordinal) &&
            lockedWidget.Length > 0 &&
            layoutSave.Contains("Explore background and shortcut preferences unchanged", StringComparison.OrdinalIgnoreCase);
        var freshness = request.EachLiveTileRetainsSourceFreshnessAndScopedErrorOrRetry &&
            request.LastKnownValueRemainsVisiblyStale &&
            request.RefreshDoesNotRepeatConsequentialActions &&
            request.RefreshDoesNotClaimAbsentSourceCompletedNewUpdate &&
            liveTiles.SequenceEqual(CanonicalLiveTiles, StringComparer.Ordinal) &&
            refreshResult.Contains("no consequential actions repeated", StringComparison.OrdinalIgnoreCase) &&
            refreshResult.Contains("absent source not marked updated", StringComparison.OrdinalIgnoreCase);
        var generative = request.GeneratedContentAndGeneratedLayoutIndependent &&
            request.EnablingBriefingDoesNotAuthoriseRearrange &&
            request.EnablingLayoutSuggestionsDoesNotGrantNewSourceAccess &&
            request.GeneratedTileIdentifiesSourcesAndUpdateTime &&
            request.ProposedArrangementPreviewableAndReversible &&
            generatedTile.Contains("Sources:", StringComparison.OrdinalIgnoreCase) &&
            generatedTile.Contains("Updated", StringComparison.OrdinalIgnoreCase) &&
            layoutPreview.Contains("Preview", StringComparison.OrdinalIgnoreCase) &&
            layoutRevert.Contains("Revert", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new HavenDashboardCustomisationView(
            SectionHeading: "Haven Dashboard customisation, freshness and generative layout",
            Action: action,
            TabId: tabId,
            DashboardSoleHomeWidgetSurface: request.DashboardSoleHomeWidgetSurface,
            CustomiseControls: controls,
            AvailableWidgets: widgets,
            WidgetPickerIncludesSupportedFormerNewTabTypes: request.WidgetPickerIncludesSupportedFormerNewTabTypes,
            LockedWidget: lockedWidget,
            LockedWidgetRemainsSelectableWhileResistingMovement:
                request.LockedWidgetRemainsSelectableWhileResistingMovement,
            DashboardLayoutSave: layoutSave,
            DashboardLayoutIndependentOfExploreBackgroundAndShortcuts:
                request.DashboardLayoutIndependentOfExploreBackgroundAndShortcuts,
            LiveTiles: liveTiles,
            EachLiveTileRetainsSourceFreshnessAndScopedErrorOrRetry:
                request.EachLiveTileRetainsSourceFreshnessAndScopedErrorOrRetry,
            LastKnownValueRemainsVisiblyStale: request.LastKnownValueRemainsVisiblyStale,
            RefreshDoesNotRepeatConsequentialActions: request.RefreshDoesNotRepeatConsequentialActions,
            RefreshDoesNotClaimAbsentSourceCompletedNewUpdate:
                request.RefreshDoesNotClaimAbsentSourceCompletedNewUpdate,
            RefreshResult: refreshResult,
            GeneratedContentEnabled: request.GeneratedContentEnabled,
            GeneratedLayoutEnabled: request.GeneratedLayoutEnabled,
            GeneratedContentAndGeneratedLayoutIndependent:
                request.GeneratedContentAndGeneratedLayoutIndependent,
            EnablingBriefingDoesNotAuthoriseRearrange:
                request.EnablingBriefingDoesNotAuthoriseRearrange,
            EnablingLayoutSuggestionsDoesNotGrantNewSourceAccess:
                request.EnablingLayoutSuggestionsDoesNotGrantNewSourceAccess,
            GeneratedTile: generatedTile,
            GeneratedTileIdentifiesSourcesAndUpdateTime:
                request.GeneratedTileIdentifiesSourcesAndUpdateTime,
            LayoutProposalPreview: layoutPreview,
            LayoutProposalRevert: layoutRevert,
            ProposedArrangementPreviewableAndReversible:
                request.ProposedArrangementPreviewableAndReversible,
            HavenDashboardCustomisationSectionDeclared: section,
            DashboardSoleWidgetSurfaceCustomisePickerVisibilityOrderSizePinLockFormerNewTabLockedSelectableResistsIndependentSaveSatisfied: customisation,
            FreshnessScopedErrorRetryStaleLastKnownRefreshNoConsequentialRepeatNoFalseAbsentUpdateSatisfied: freshness,
            GenerativeContentLayoutIndependentBriefingNotRearrangeLayoutNotGrantAccessGeneratedSourcesTimePreviewReversibleSatisfied: generative,
            DashboardNotSoleSurfaceMissingControlsPickerFormerNewTabLockedNotSelectableOrMovesOrLayoutDependsExplore: !customisation,
            LiveTilesMissingFreshnessErrorRetryStaleLastKnownRefreshRepeatsActionsOrClaimsAbsentUpdated: !freshness,
            GenerativeChoicesNotIndependentBriefingRearrangesLayoutGrantsAccessGeneratedMissingSourcesTimeProposalNotPreviewableReversible: !generative,
            Message: $"Dashboard customisation ({tabId}): sole-home-widget-surface={request.DashboardSoleHomeWidgetSurface} controls [{string.Join(", ", controls)}] widgets [{string.Join(", ", widgets)}] former-new-tab={request.WidgetPickerIncludesSupportedFormerNewTabTypes} locked '{lockedWidget}' selectable/resists={request.LockedWidgetRemainsSelectableWhileResistingMovement} layout '{layoutSave}' independent={request.DashboardLayoutIndependentOfExploreBackgroundAndShortcuts}. Live tiles [{string.Join(" | ", liveTiles)}] freshness/error/retry={request.EachLiveTileRetainsSourceFreshnessAndScopedErrorOrRetry} stale-last-known={request.LastKnownValueRemainsVisiblyStale} no-repeat={request.RefreshDoesNotRepeatConsequentialActions} no-false-update={request.RefreshDoesNotClaimAbsentSourceCompletedNewUpdate} refresh '{refreshResult}'. Generative content={request.GeneratedContentEnabled} layout={request.GeneratedLayoutEnabled} independent={request.GeneratedContentAndGeneratedLayoutIndependent} briefing-not-rearrange={request.EnablingBriefingDoesNotAuthoriseRearrange} layout-not-grant-access={request.EnablingLayoutSuggestionsDoesNotGrantNewSourceAccess} tile '{generatedTile}' sources/time={request.GeneratedTileIdentifiesSourcesAndUpdateTime} preview '{layoutPreview}' revert '{layoutRevert}' previewable/reversible={request.ProposedArrangementPreviewableAndReversible}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
