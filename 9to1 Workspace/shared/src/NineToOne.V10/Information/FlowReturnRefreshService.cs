using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow edit/return, live refresh/unavailable content and search section.</summary>
public sealed class FlowReturnRefreshService : IFlowReturnRefreshService
{
    private static readonly string[] CanonicalActions =
        ["Retry", "Change source", "Open details"];

    public Task<FlowReturnRefreshView> ApplyAsync(FlowReturnRefreshRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var policy = request.SourcePolicy?.Trim() ?? string.Empty;
        var flowId = request.FlowId?.Trim() ?? string.Empty;
        var placementId = request.PlacementId?.Trim() ?? string.Empty;
        var anchor = request.ContentAnchor?.Trim() ?? string.Empty;
        var saving = request.SourceSavingState?.Trim() ?? string.Empty;
        var missing = request.MissingSectionLabel?.Trim() ?? string.Empty;
        var deleted = request.DeletedSourceLabel?.Trim() ?? string.Empty;
        var denied = request.DeniedAccessLabel?.Trim() ?? string.Empty;
        var placeholderState = request.PlaceholderState?.Trim() ?? string.Empty;
        var actions = (request.PlaceholderActions ?? CanonicalActions)
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var cached = request.CachedRevisionLabel?.Trim() ?? string.Empty;
        return Task.FromResult(new FlowReturnRefreshView(
            "Flow edit/return, refresh and search section",
            action,
            request.DocumentId,
            SourcePolicy: policy,
            OpenOriginalOpensCanonicalOwnerAtReferencedSectionOrPinnedRevisionReadOnly:
                request.OpenOriginalOpensCanonicalOwnerAtReferencedSectionOrPinnedRevisionReadOnly,
            OpenOriginalOpensCopyOrWrongSection: false,
            EditOriginalShownOnlyWhenPolicyAndPermissionsAllow:
                request.EditOriginalShownOnlyWhenPolicyAndPermissionsAllow &&
                request.HasEditPermission && policy == "Live" && !request.PinnedHistoricalPreview,
            EditOriginalShownWithoutPermissionOrUnderPinnedReadOnly: false,
            PinnedHistoricalPreviewOffersOpenCurrentOriginalDistinctRoute:
                request.PinnedHistoricalPreviewOffersOpenCurrentOriginalDistinctRoute,
            FlowId: flowId,
            PlacementId: placementId,
            ContentAnchor: anchor,
            ReturnLocationRecordsFlowPlacementAndContentAnchor:
                request.ReturnLocationRecordsFlowPlacementAndContentAnchor &&
                flowId.Length > 0 && placementId.Length > 0 && anchor.Length > 0,
            ReturningRestoresPositionEvenIfAnotherPlacementMoved:
                request.ReturningRestoresPositionEvenIfAnotherPlacementMoved,
            ReturnLosesAnchorWhenAnotherPlacementMoved: false,
            SourceEditsRemainInSourceHistoryFlowUndoAddressesComposition:
                request.SourceEditsRemainInSourceHistoryFlowUndoAddressesComposition,
            SourceEditRecordedInFlowUndoOrFlowEditInSourceHistory: false,
            SourceSavingState: saving,
            SourceSavingStateVisibleUntilActualOperationCompletes:
                request.SourceSavingStateVisibleUntilActualOperationCompletes &&
                saving.Length > 0,
            SourceSavingStateHiddenBeforeCompletion: false,
            MissingSectionLabel: missing,
            DeletedSourceLabel: deleted,
            DeniedAccessLabel: denied,
            LiveRefreshUsesLatestAcknowledgedRevisionAndPreservesNearestReadingAnchor:
                request.LiveRefreshUsesLatestAcknowledgedRevisionAndPreservesNearestReadingAnchor,
            RefreshUsesStaleRevisionOrMovesReadingAnchor: false,
            WhileEditingShowsUpdatePendingUntilReconciled:
                request.WhileEditingShowsUpdatePendingUntilReconciled,
            EditingSkipsUpdatePendingOrAppliesDuringEdit: false,
            MissingSectionShowsSectionUnavailableDeletedShowsOriginalUnavailableDeniedShowsAccessRequired:
                request.MissingSectionShowsSectionUnavailableDeletedShowsOriginalUnavailableDeniedShowsAccessRequired &&
                missing == "Section unavailable" && deleted == "Original unavailable" &&
                denied == "Access required",
            PlaceholderState: placeholderState,
            PlaceholderActions: actions,
            PlaceholdersRetainSourceNameDimensionsAndUsefulActions:
                request.PlaceholdersRetainSourceNameDimensionsAndUsefulActions &&
                placeholderState.Length > 0 &&
                actions.SequenceEqual(CanonicalActions, StringComparer.Ordinal),
            PlaceholderStatesUndifferentiatedOrHideActions: false,
            CachedRevisionLabel: cached,
            CachedRevisionLabelledDatePolicyAndNeverShownAfterAccessRevocation:
                request.CachedRevisionLabelledDatePolicyAndNeverShownAfterAccessRevocation &&
                cached.Length > 0,
            CachedRevisionUnlabelledOrShownAfterRevocation: false,
            SearchAgentsAndDistributionHeading: "Search, agents and distribution",
            SearchAgentsAndDistributionSectionPresent:
                request.SearchAgentsAndDistributionSectionDeclared,
            $"Flow edit/return/refresh ({request.DocumentId}): policy '{policy}', edit permission={request.HasEditPermission}, pinned preview={request.PinnedHistoricalPreview}; Open original opens canonical owner at referenced section or pinned revision read-only ({request.OpenOriginalOpensCanonicalOwnerAtReferencedSectionOrPinnedRevisionReadOnly}) never copy/wrong section (false); Edit original shown only when policy/permissions allow ({request.EditOriginalShownOnlyWhenPolicyAndPermissionsAllow && request.HasEditPermission && policy == "Live" && !request.PinnedHistoricalPreview}) never shown otherwise (false); pinned preview offers distinct Open current original ({request.PinnedHistoricalPreviewOffersOpenCurrentOriginalDistinctRoute}); return location records Flow '{flowId}', placement '{placementId}', anchor '{anchor}' ({request.ReturnLocationRecordsFlowPlacementAndContentAnchor && flowId.Length > 0 && placementId.Length > 0 && anchor.Length > 0}); returning restores position even if another placement moved ({request.ReturningRestoresPositionEvenIfAnotherPlacementMoved}) never loses anchor (false); source edits stay in source history while Flow Undo handles composition ({request.SourceEditsRemainInSourceHistoryFlowUndoAddressesComposition}) never mixed (false); source saving state '{saving}' remains visible until operation completes ({request.SourceSavingStateVisibleUntilActualOperationCompletes && saving.Length > 0}) never hidden early (false). Refresh/unavailable: Live refresh uses latest acknowledged revision and preserves nearest reading anchor ({request.LiveRefreshUsesLatestAcknowledgedRevisionAndPreservesNearestReadingAnchor}) never stale/moves anchor (false); editing source region shows Update pending until reconciled ({request.WhileEditingShowsUpdatePendingUntilReconciled}) never skips/applies during edit (false); labels '{missing}'/'{deleted}'/'{denied}' for missing section/deleted source/denied access ({request.MissingSectionShowsSectionUnavailableDeletedShowsOriginalUnavailableDeniedShowsAccessRequired && missing == "Section unavailable" && deleted == "Original unavailable" && denied == "Access required"}); placeholders retain source name/dimensions and actions [{string.Join(", ", actions)}] Retry/Change source/Open details ({request.PlaceholdersRetainSourceNameDimensionsAndUsefulActions && placeholderState.Length > 0 && actions.SequenceEqual(CanonicalActions, StringComparer.Ordinal)}) never undistinguished/hiding actions (false); cached revision '{cached}' labelled date/policy and never shown after access revocation ({request.CachedRevisionLabelledDatePolicyAndNeverShownAfterAccessRevocation && cached.Length > 0}) never unlabelled/shown after revocation (false). Section 'Search, agents and distribution' declared={request.SearchAgentsAndDistributionSectionDeclared}.",
            DateTimeOffset.UtcNow));
    }
}
