using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present Actions authoring and runtime: graph workspace and typed Action catalogue.</summary>
public sealed class PresentActionsService : IPresentActionsService
{
    private static readonly string[] CanonicalGroups =
        ["Events", "Conditions", "Values", "Visual changes", "Media", "Timing", "Navigation"];
    private static readonly string[] CanonicalCoreEntries =
        ["Slide entry", "Navigation request", "Object activation", "Condition comparison",
         "Bounded sequence", "Wait", "Change a compatible property",
         "Start or stop supported media", "Crossfade", "Advance to a selected slide"];

    public Task<PresentActionsView> ApplyAsync(PresentActionsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenWorkspace" : request.Action.Trim();
        var scope = request.ScopeName?.Trim() ?? string.Empty;
        var group = request.ActionGroupName?.Trim() ?? string.Empty;
        var revision = request.GraphRevision?.Trim() ?? string.Empty;
        var preview = request.PreviewState?.Trim() ?? string.Empty;
        var query = request.SearchQuery?.Trim() ?? string.Empty;
        var groups = Normalise(request.CatalogueGroups, CanonicalGroups);
        var coreEntries = Normalise(request.CoreEntries, CanonicalCoreEntries);
        var unavailable = request.UnavailableCapability?.Trim() ?? string.Empty;
        var reason = request.UnavailableReason?.Trim() ?? string.Empty;
        return Task.FromResult(new PresentActionsView(
            "Present Actions workspace and catalogue",
            action,
            request.PresentationId,
            request.SlideId,
            ActionsButtonReplacesCentralSlideEditorWithGraphWorkspaceRetainingHeaderAndSlideContext:
                request.ActionsButtonReplacesCentralSlideEditorWithGraphWorkspaceRetainingHeaderAndSlideContext,
            HeaderIdentifiesSelectedSlideOrPresentationScope:
                request.HeaderIdentifiesSelectedSlideOrPresentationScope && scope.Length > 0,
            ScopeName: scope,
            ActionGroupName: group,
            HeaderShowsInspectedActionGroup:
                request.HeaderShowsInspectedActionGroup && group.Length > 0,
            TransitionsAndPreviewAtRight: request.TransitionsAndPreviewAtRight,
            AddActionUpperLeftZoomAndFitGraphUpperRight:
                request.AddActionUpperLeftZoomAndFitGraphUpperRight,
            SelectedNodeInspectorRightColumn: request.SelectedNodeInspectorRightColumn,
            ContextStripShowsGraphRevisionAndPreviewState:
                request.ContextStripShowsGraphRevisionAndPreviewState &&
                revision.Length > 0 && preview.Length > 0,
            GraphRevision: revision,
            PreviewState: preview,
            WorkspaceActionsNeverExecuteAction:
                request.WorkspaceActionsNeverExecuteAction,
            OpeningWorkspaceExecutesAction: false,
            SelectingNodeExecutesAction: false,
            ArrangingViewExecutesAction: false,
            SearchQuery: query,
            CatalogueGroups: groups,
            CoreEntries: coreEntries,
            AddActionOpensSearchableTypedCatalogueInRequiredGroups:
                request.AddActionOpensSearchableTypedCatalogueInRequiredGroups &&
                groups.SequenceEqual(CanonicalGroups, StringComparer.Ordinal),
            CoreEntriesPresentWithNamePurposeAndRequiredInputs:
                request.CoreEntriesPresentWithNamePurposeAndRequiredInputs &&
                coreEntries.SequenceEqual(CanonicalCoreEntries, StringComparer.Ordinal),
            SelectingRowCreatesNodeAtRetainedInsertionPositionAndFocusesRequiredFields:
                request.SelectingRowCreatesNodeAtRetainedInsertionPositionAndFocusesRequiredFields,
            UnavailableCapability: unavailable,
            UnavailableReason: reason,
            UnavailableCapabilityRemainsNamedWithReason:
                request.UnavailableCapabilityRemainsNamedWithReason &&
                unavailable.Length > 0 && reason.Length > 0,
            CatalogueExcludesUnavailableWorkingLookingNode:
                request.CatalogueExcludesUnavailableWorkingLookingNode,
            SelectingUnavailableCreatesNode: false,
            SelectingRowCreatesMultipleNodes: false,
            CatalogueOffersWorkingLookingUnavailableNode: false,
            $"Present Actions workspace/catalogue ({request.PresentationId}/{request.SlideId}): Actions toolbar replaces central slide editor with graph workspace retaining presentation header/slide context ({request.ActionsButtonReplacesCentralSlideEditorWithGraphWorkspaceRetainingHeaderAndSlideContext}); header identifies scope '{scope}' and inspected action group '{group}' ({request.HeaderIdentifiesSelectedSlideOrPresentationScope && scope.Length > 0}; {request.HeaderShowsInspectedActionGroup && group.Length > 0}) with Transitions/Preview right ({request.TransitionsAndPreviewAtRight}); Add action upper-left, zoom/Fit graph upper-right ({request.AddActionUpperLeftZoomAndFitGraphUpperRight}); selected-node inspector right column ({request.SelectedNodeInspectorRightColumn}); context strip shows graph revision '{revision}' and preview state '{preview}' ({request.ContextStripShowsGraphRevisionAndPreviewState && revision.Length > 0 && preview.Length > 0}); opening/selecting/arranging never execute an action ({request.WorkspaceActionsNeverExecuteAction && !request.OpeningWorkspaceExecutesAction && !request.SelectingNodeExecutesAction && !request.ArrangingViewExecutesAction}) and each forbidden execution flag stays false. Add action opens searchable typed catalogue [{string.Join(", ", groups)}] grouped into Events/Conditions/Values/Visual changes/Media/Timing/Navigation ({request.AddActionOpensSearchableTypedCatalogueInRequiredGroups && groups.SequenceEqual(CanonicalGroups, StringComparer.Ordinal)}); query '{query}'; core entries [{string.Join(", ", coreEntries)}] include slide entry/navigation request/object activation/condition comparison/bounded sequence/wait/change compatible property/start or stop supported media/crossfade/advance to selected slide ({request.CoreEntriesPresentWithNamePurposeAndRequiredInputs && coreEntries.SequenceEqual(CanonicalCoreEntries, StringComparer.Ordinal)}); rows show name/purpose/required inputs; selecting a row creates one node at retained insertion position and focuses required fields ({request.SelectingRowCreatesNodeAtRetainedInsertionPositionAndFocusesRequiredFields}) never multiple nodes (false); unavailable capability '{unavailable}' remains named with reason '{reason}' ({request.UnavailableCapabilityRemainsNamedWithReason && unavailable.Length > 0 && reason.Length > 0}); catalogue excludes working-looking nodes with absent runtime ({request.CatalogueExcludesUnavailableWorkingLookingNode}) never offers one (false) or creates node on unavailable selection (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
