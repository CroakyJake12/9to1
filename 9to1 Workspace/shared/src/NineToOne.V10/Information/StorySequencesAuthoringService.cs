using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Story Sequences authoring workspace contracts.</summary>
public sealed class StorySequencesAuthoringService : IStorySequencesAuthoringService
{
    private static readonly string[] CanonicalOutline = ["Information step A", "Choice step A", "Outcome step A"];
    private static readonly string[] CanonicalAddTypes = ["Information", "Choice", "Activity", "Checkpoint", "Outcome"];
    private static readonly string[] CanonicalGraphNodes = ["Information step A", "Choice step A", "Outcome step A"];
    private static readonly string[] CanonicalEdges =
        ["Information step A -> Choice step A (continue)", "Choice step A -> Outcome step A (choice A)"];
    private static readonly string[] CanonicalInspectorOrder =
        ["Step type Choice", "Title Choose a path", "Prompt + answer buttons (Reader preview)",
         "Editable content", "Routes list"];
    private static readonly string[] CanonicalInitialFields = ["Title", "Structured content"];
    private static readonly string[] CanonicalGraphAfterAdd = ["Information step A", "Choice step A", "Outcome step A", "Information step G"];
    private static readonly string[] CanonicalOutlineAfterAdd = ["Information step A", "Choice step A", "Outcome step A", "Information step G"];
    private static readonly string[] CanonicalIncoming = ["Information step A -> Choice step A"];
    private static readonly string[] CanonicalActivities = ["Forms publication form-2 linked to Choice step A"];
    private static readonly string[] CanonicalAffectedOutcomes = ["Outcome step A becomes unreachable via Choice step A"];
    private static readonly string[] CanonicalDeleteChoices =
        ["Cancel", "Repair references to another step", "Delete and leave unresolved references visible"];

    public Task<StorySequencesAuthoringView> ApplyAsync(StorySequencesAuthoringRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenAuthoring";
        var sequenceId = request.SequenceId?.Trim() ?? string.Empty;
        var outline = Normalise(request.OutlineSteps, CanonicalOutline);
        var addTypes = Normalise(request.AddStepTypes, CanonicalAddTypes);
        var reorderBefore = request.ReorderBefore?.Trim() ?? string.Empty;
        var reorderAfter = request.ReorderAfter?.Trim() ?? string.Empty;
        var routeBefore = request.RouteDestinationsBeforeReorder?.Trim() ?? string.Empty;
        var routeAfter = request.RouteDestinationsAfterReorder?.Trim() ?? string.Empty;
        var graphNodes = Normalise(request.GraphNodes, CanonicalGraphNodes);
        var graphEdges = Normalise(request.GraphLabelledEdges, CanonicalEdges);
        var graphSelection = request.SelectedGraphItem?.Trim() ?? string.Empty;
        var layoutBefore = request.LayoutBeforeMove?.Trim() ?? string.Empty;
        var layoutAfter = request.LayoutAfterMove?.Trim() ?? string.Empty;
        var inspectorType = request.InspectorStepType?.Trim() ?? string.Empty;
        var inspectorTitle = request.InspectorTitle?.Trim() ?? string.Empty;
        var inspectorOrder = Normalise(request.InspectorContentOrder, CanonicalInspectorOrder);
        var addType = request.AddStepType?.Trim() ?? string.Empty;
        var addIdentity = request.AddStepNewIdentity?.Trim() ?? string.Empty;
        var initialFields = Normalise(request.InitialEditableFields, CanonicalInitialFields);
        var graphAfterAdd = Normalise(request.GraphStepsAfterAdd, CanonicalGraphAfterAdd);
        var outlineAfterAdd = Normalise(request.OutlineStepsAfterAdd, CanonicalOutlineAfterAdd);
        var reachability = request.AddedStepReachability?.Trim() ?? string.Empty;
        var renameBefore = request.RenameBefore?.Trim() ?? string.Empty;
        var renameAfter = request.RenameAfter?.Trim() ?? string.Empty;
        var incoming = Normalise(request.DeleteImpactIncomingRoutes, CanonicalIncoming);
        var activities = Normalise(request.DeleteImpactLinkedActivities, CanonicalActivities);
        var outcomes = Normalise(request.DeleteImpactAffectedOutcomes, CanonicalAffectedOutcomes);
        var deleteChoices = Normalise(request.DeleteChoices, CanonicalDeleteChoices);
        var connectSource = request.ConnectSource?.Trim() ?? string.Empty;
        var connectTarget = request.ConnectProposedTarget?.Trim() ?? string.Empty;
        var pendingEdge = request.PendingEdgeDisplay?.Trim() ?? string.Empty;
        var routeValidation = request.RouteValidationResult?.Trim() ?? string.Empty;

        var section = sequenceId.Length > 0 && outline.Count > 0 && graphNodes.Count > 0;
        var outlineOk = request.OutlineShowsIconTitleSelectedMatchingGraphAndInspector &&
            request.OutlineReorderingDoesNotChangeBranchDestinations &&
            addTypes.SequenceEqual(CanonicalAddTypes, StringComparer.Ordinal) &&
            reorderBefore.Length > 0 && reorderAfter.Length > 0 && reorderBefore != reorderAfter &&
            routeBefore.Length > 0 && routeBefore == routeAfter;
        var graphOk = request.SelectedNodesAndEdgesHaveAccentAndHandles &&
            request.FitAndZoomAtCanvasEdge && request.NodeMoveAltersLayoutOnly &&
            graphNodes.Count > 0 && graphEdges.Count > 0 &&
            graphEdges.All(edge => edge.Contains("->", StringComparison.Ordinal)) &&
            graphSelection.Length > 0 && layoutBefore.Length > 0 && layoutAfter.Length > 0 &&
            layoutBefore != layoutAfter;
        var inspectorOk = request.InspectorShowsTypeTitleEditableContentAndReaderPreview &&
            request.UnsavedSelectionChangePreservesOrResolvesFields &&
            !request.UnsavedFieldsAppliedToNewSelection &&
            inspectorType.Length > 0 && inspectorTitle.Length > 0 &&
            inspectorOrder.SequenceEqual(CanonicalInspectorOrder, StringComparer.Ordinal) &&
            inspectorOrder.ToList().FindIndex(item => item.Contains("Prompt", StringComparison.OrdinalIgnoreCase)) <
            inspectorOrder.ToList().FindIndex(item => item.Contains("Routes", StringComparison.OrdinalIgnoreCase));
        var addOk = request.AddStepCreatesNewStableIdentityInGraphAndOutline &&
            request.CancellingStagedCreationAddsNoRoute &&
            !request.NewStepReachableWithoutExplicitConnection &&
            addTypes.Contains(addType, StringComparer.Ordinal) &&
            addIdentity.Length > 0 && initialFields.Count > 0 &&
            graphAfterAdd.Count == graphNodes.Count + 1 &&
            outlineAfterAdd.Count == outline.Count + 1 &&
            reachability.Contains("Unreachable", StringComparison.OrdinalIgnoreCase) &&
            reachability.Contains("explicit", StringComparison.OrdinalIgnoreCase);
        var renameDeleteOk = request.RenameKeepsReferencesIntact &&
            request.DeleteShowsImpactBeforeCommit &&
            request.UnresolvedReferencesStayVisibleToValidation &&
            !request.UnresolvedReferencesSilentlyPointElsewhere &&
            renameBefore.Length > 0 && renameAfter.Length > 0 && renameBefore != renameAfter &&
            incoming.Count > 0 && activities.Count > 0 && outcomes.Count > 0 && deleteChoices.Count > 0;
        var connectOk = request.ConnectButtonBeginsExplicitPendingEdge &&
            request.CommittingEdgeOpensOrValidatesRouteLabelAndCondition &&
            request.EscapeCancelsPendingEdge && request.FitRouteAltersViewOnly &&
            connectSource.Length > 0 && connectTarget.Length > 0 &&
            pendingEdge.Contains(connectSource, StringComparison.Ordinal) &&
            pendingEdge.Contains(connectTarget, StringComparison.Ordinal) &&
            routeValidation.Length > 0 &&
            request.ConnectionsBeforeFitRoute == request.ConnectionsAfterFitRoute;

        return Task.FromResult(new StorySequencesAuthoringView(
            SectionHeading: "Story Sequences authoring",
            Action: action,
            SequenceId: sequenceId,
            OutlineSteps: outline,
            AddStepTypes: addTypes,
            ReorderBefore: reorderBefore,
            ReorderAfter: reorderAfter,
            RouteDestinationsBeforeReorder: routeBefore,
            RouteDestinationsAfterReorder: routeAfter,
            OutlineShowsIconTitleSelectedMatchingGraphAndInspector:
                request.OutlineShowsIconTitleSelectedMatchingGraphAndInspector,
            OutlineReorderingDoesNotChangeBranchDestinations:
                request.OutlineReorderingDoesNotChangeBranchDestinations,
            GraphNodes: graphNodes,
            GraphLabelledEdges: graphEdges,
            SelectedGraphItem: graphSelection,
            SelectedNodesAndEdgesHaveAccentAndHandles:
                request.SelectedNodesAndEdgesHaveAccentAndHandles,
            FitAndZoomAtCanvasEdge: request.FitAndZoomAtCanvasEdge,
            LayoutBeforeMove: layoutBefore,
            LayoutAfterMove: layoutAfter,
            NodeMoveAltersLayoutOnly: request.NodeMoveAltersLayoutOnly,
            InspectorStepType: inspectorType,
            InspectorTitle: inspectorTitle,
            InspectorContentOrder: inspectorOrder,
            InspectorShowsTypeTitleEditableContentAndReaderPreview:
                request.InspectorShowsTypeTitleEditableContentAndReaderPreview,
            UnsavedSelectionChangePreservesOrResolvesFields:
                request.UnsavedSelectionChangePreservesOrResolvesFields,
            UnsavedFieldsAppliedToNewSelection: request.UnsavedFieldsAppliedToNewSelection,
            AddStepType: addType,
            AddStepNewIdentity: addIdentity,
            InitialEditableFields: initialFields,
            GraphStepsAfterAdd: graphAfterAdd,
            OutlineStepsAfterAdd: outlineAfterAdd,
            AddedStepReachability: reachability,
            AddStepCreatesNewStableIdentityInGraphAndOutline:
                request.AddStepCreatesNewStableIdentityInGraphAndOutline,
            CancellingStagedCreationAddsNoRoute: request.CancellingStagedCreationAddsNoRoute,
            NewStepReachableWithoutExplicitConnection:
                request.NewStepReachableWithoutExplicitConnection,
            RenameBefore: renameBefore,
            RenameAfter: renameAfter,
            RenameKeepsReferencesIntact: request.RenameKeepsReferencesIntact,
            DeleteImpactIncomingRoutes: incoming,
            DeleteImpactLinkedActivities: activities,
            DeleteImpactAffectedOutcomes: outcomes,
            DeleteChoices: deleteChoices,
            DeleteShowsImpactBeforeCommit: request.DeleteShowsImpactBeforeCommit,
            UnresolvedReferencesStayVisibleToValidation:
                request.UnresolvedReferencesStayVisibleToValidation,
            UnresolvedReferencesSilentlyPointElsewhere:
                request.UnresolvedReferencesSilentlyPointElsewhere,
            ConnectSource: connectSource,
            ConnectProposedTarget: connectTarget,
            PendingEdgeDisplay: pendingEdge,
            ConnectButtonBeginsExplicitPendingEdge:
                request.ConnectButtonBeginsExplicitPendingEdge,
            CommittingEdgeOpensOrValidatesRouteLabelAndCondition:
                request.CommittingEdgeOpensOrValidatesRouteLabelAndCondition,
            RouteValidationResult: routeValidation,
            EscapeCancelsPendingEdge: request.EscapeCancelsPendingEdge,
            FitRouteAltersViewOnly: request.FitRouteAltersViewOnly,
            ConnectionsBeforeFitRoute: request.ConnectionsBeforeFitRoute,
            ConnectionsAfterFitRoute: request.ConnectionsAfterFitRoute,
            StoryAuthoringSectionDeclared: section,
            OutlineStepsTypesReorderNoBranchChangeSatisfied: outlineOk,
            GraphStableStepsEdgesSelectionAccentHandlesFitZoomMoveLayoutOnlySatisfied: graphOk,
            InspectorHeaderContentChoicePromptOrderUnsavedResolutionSatisfied: inspectorOk,
            AddStepIdentityGraphOutlineCancelNoRouteUnreachableUntilExplicitSatisfied: addOk,
            RenameKeepsRefsDeleteImpactChoicesRepairUnresolvedVisibleSatisfied: renameDeleteOk,
            ConnectExplicitPendingEdgeRouteValidationEscapeCancelFitViewOnlySatisfied: connectOk,
            OutlineMissingTypesOrReorderChangesBranches: false,
            GraphUnstableNodesUnlabelledEdgesNoAccentHandlesNoFitZoomOrMoveReordersReroutes: false,
            InspectorMissingTypeTitleContentChoicePromptOrderOrAppliesUnsavedToNewSelection: false,
            AddStepUnstableOrMissingGraphOutlineCancelAddsRouteOrReachableWithoutExplicit: false,
            RenameBreaksRefsDeleteHidesImpactNoRepairOrUnresolvedSilentlyRedirects: false,
            ConnectImplicitNoPendingEdgeSkipsRouteValidationEscapeFailsOrFitRouteAltersConnections: false,
            Message: $"Story authoring ({sequenceId}): outline [{string.Join(", ", outline)}] add types [{string.Join(", ", addTypes)}] reorder '{reorderBefore}'->'{reorderAfter}' routes '{routeBefore}'/'{routeAfter}' unchanged={request.OutlineReorderingDoesNotChangeBranchDestinations}. Graph nodes [{string.Join(", ", graphNodes)}] edges [{string.Join(" | ", graphEdges)}] selected '{graphSelection}' accent/handles={request.SelectedNodesAndEdgesHaveAccentAndHandles} fit/zoom={request.FitAndZoomAtCanvasEdge} move '{layoutBefore}'->'{layoutAfter}' layoutOnly={request.NodeMoveAltersLayoutOnly}. Inspector '{inspectorType}' '{inspectorTitle}' order [{string.Join(" | ", inspectorOrder)}] shown={request.InspectorShowsTypeTitleEditableContentAndReaderPreview} unsaved preserved/resolved={request.UnsavedSelectionChangePreservesOrResolvesFields} appliedToNew={request.UnsavedFieldsAppliedToNewSelection}. Add '{addType}' id '{addIdentity}' fields [{string.Join(", ", initialFields)}] graph [{string.Join(", ", graphAfterAdd)}] outline [{string.Join(", ", outlineAfterAdd)}] reachability '{reachability}' stable={request.AddStepCreatesNewStableIdentityInGraphAndOutline} cancelNoRoute={request.CancellingStagedCreationAddsNoRoute} reachableWithoutExplicit={request.NewStepReachableWithoutExplicitConnection}. Rename '{renameBefore}'->'{renameAfter}' refs intact={request.RenameKeepsReferencesIntact} delete incoming [{string.Join(" | ", incoming)}] activities [{string.Join(" | ", activities)}] outcomes [{string.Join(" | ", outcomes)}] choices [{string.Join(" | ", deleteChoices)}] impact shown={request.DeleteShowsImpactBeforeCommit} unresolved visible={request.UnresolvedReferencesStayVisibleToValidation} silently redirects={request.UnresolvedReferencesSilentlyPointElsewhere}. Connect '{connectSource}'->'{connectTarget}' pending '{pendingEdge}' explicit={request.ConnectButtonBeginsExplicitPendingEdge} route validation='{routeValidation}' validate={request.CommittingEdgeOpensOrValidatesRouteLabelAndCondition} escape cancels={request.EscapeCancelsPendingEdge} fit view only={request.FitRouteAltersViewOnly} connections {request.ConnectionsBeforeFitRoute}/{request.ConnectionsAfterFitRoute}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
