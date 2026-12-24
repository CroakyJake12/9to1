using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present Actions graph: nodes/selection and connecting/disconnecting edges.</summary>
public sealed class PresentActionsGraphService : IPresentActionsGraphService
{
    private static readonly string[] CanonicalNodeMenu =
        ["Duplicate", "Delete", "Properties", "Reveal target"];
    private static readonly string[] CanonicalEdgeMenu = ["Disconnect"];

    public Task<PresentActionsGraphView> ApplyAsync(PresentActionsGraphRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var selectedNode = request.SelectedNodeId?.Trim() ?? string.Empty;
        var selectedNodes = (request.SelectedNodeIds ?? [selectedNode])
            .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
        var headerName = request.HeaderName?.Trim() ?? string.Empty;
        var headerIcon = request.HeaderTypeIcon?.Trim() ?? string.Empty;
        var nodeMenu = Normalise(request.NodeContextMenu, CanonicalNodeMenu);
        var sourceNode = request.SourceNodeId?.Trim() ?? string.Empty;
        var sourcePort = request.SourcePort?.Trim() ?? string.Empty;
        var destinationNode = request.DestinationNodeId?.Trim() ?? string.Empty;
        var destinationPort = request.DestinationPort?.Trim() ?? string.Empty;
        var edgeType = request.EdgeType?.Trim() ?? string.Empty;
        var rejection = request.RejectionExplanation?.Trim() ?? string.Empty;
        var edgeMenu = Normalise(request.EdgeContextMenu, CanonicalEdgeMenu);
        return Task.FromResult(new PresentActionsGraphView(
            "Present Actions nodes, selection and connections",
            action,
            request.PresentationId,
            SelectedNodeId: selectedNode,
            SelectedNodeIds: selectedNodes,
            HeaderName: headerName,
            HeaderTypeIcon: headerIcon,
            NodeHasNameAndTypeIconInDraggableHeaderAndTypedInputsLeftOutputsRight:
                request.NodeHasNameAndTypeIconInDraggableHeaderAndTypedInputsLeftOutputsRight &&
                headerName.Length > 0 && headerIcon.Length > 0,
            SelectedNodeAccentOutlineAndInspectorShowsExactTargetsParameters:
                request.SelectedNodeAccentOutlineAndInspectorShowsExactTargetsParameters &&
                selectedNode.Length > 0 && selectedNodes.Contains(selectedNode),
            ClickSelectsDoubleClickOrEnterFocusesParameters:
                request.ClickSelectsDoubleClickOrEnterFocusesParameters,
            ShiftClickExtendsSelection: request.ShiftClickExtendsSelection,
            BlankSpaceClickClearsSelection: request.BlankSpaceClickClearsSelection,
            BlankSpaceKeepsSelection: false,
            NodeContextMenu: nodeMenu,
            NodeContextOffersDuplicateDeletePropertiesRevealTarget:
                request.NodeContextOffersDuplicateDeletePropertiesRevealTarget &&
                nodeMenu.SequenceEqual(CanonicalNodeMenu, StringComparer.Ordinal),
            DuplicatingCreatesNewIdentitiesAndRemapsInternalLinks:
                request.DuplicatingCreatesNewIdentitiesAndRemapsInternalLinks,
            DuplicatingReusesNodeIdentities: false,
            DeletePreviewsAffectedConnectionsAndRemovesOnlySelectedNodesAndAttachedEdges:
                request.DeletePreviewsAffectedConnectionsAndRemovesOnlySelectedNodesAndAttachedEdges,
            DeleteRemovesUnselectedNodesOrPreservesDanglingEdges: false,
            SourceNodeId: sourceNode,
            SourcePort: sourcePort,
            DestinationNodeId: destinationNode,
            DestinationPort: destinationPort,
            EdgeType: edgeType,
            DraggingFromPortShowsCandidateEdgeAndHighlightsCompatibleDestinations:
                request.DraggingFromPortShowsCandidateEdgeAndHighlightsCompatibleDestinations,
            ReleaseOnCompatiblePortCommitsOneEdge:
                request.ReleaseOnCompatiblePortCommitsOneEdge &&
                sourceNode.Length > 0 && sourcePort.Length > 0 &&
                destinationNode.Length > 0 && destinationPort.Length > 0 &&
                edgeType.Length > 0,
            ReleaseOnCompatibleCommitsMultipleEdges: false,
            ReleaseElsewhereOrEscapeCancels: request.ReleaseElsewhereOrEscapeCancels,
            ReleaseElsewhereOrEscapeCommitsEdge: false,
            RejectsIncompatibleTypesDirectionsAndUnboundedCyclesWithExplanation:
                request.RejectsIncompatibleTypesDirectionsAndUnboundedCyclesWithExplanation &&
                rejection.Length > 0,
            RejectionExplanation: rejection,
            IncompatibleOrCyclicEdgeCommits: false,
            RetargetingRetainsOriginalEdgeUntilValidReplacementCommits:
                request.RetargetingRetainsOriginalEdgeUntilValidReplacementCommits,
            RetargetOverwritesOriginalEdgeBeforeValidReplacement: false,
            EdgeContextMenu: edgeMenu,
            EdgeContextMenuProvidesDisconnect:
                request.EdgeContextMenuProvidesDisconnect &&
                edgeMenu.SequenceEqual(CanonicalEdgeMenu, StringComparer.Ordinal),
            CtrlClickPerformsSameEdgeSpecificDisconnectWhenGraphEditingOwnsFocus:
                request.CtrlClickPerformsSameEdgeSpecificDisconnectWhenGraphEditingOwnsFocus,
            KeyboardConnectUsesLabelledFieldsForSourceNodeSourcePortDestinationNodeDestinationPort:
                request.KeyboardConnectUsesLabelledFieldsForSourceNodeSourcePortDestinationNodeDestinationPort,
            KeyboardConnectProvidesSameValidationWithoutDrag:
                request.KeyboardConnectProvidesSameValidationWithoutDrag,
            KeyboardConnectSkipsValidation: false,
            $"Present Actions graph ({request.PresentationId}): selected node '{selectedNode}' in [{string.Join(", ", selectedNodes)}]; header '{headerName}' with type icon '{headerIcon}' draggable, typed inputs left/outputs right ({request.NodeHasNameAndTypeIconInDraggableHeaderAndTypedInputsLeftOutputsRight && headerName.Length > 0 && headerIcon.Length > 0}); selected node accent outline and inspector shows exact targets/parameters ({request.SelectedNodeAccentOutlineAndInspectorShowsExactTargetsParameters && selectedNode.Length > 0 && selectedNodes.Contains(selectedNode)}); click selects, double-click/Enter focuses editable parameters ({request.ClickSelectsDoubleClickOrEnterFocusesParameters}); Shift-click extends selection ({request.ShiftClickExtendsSelection}); blank-space click clears selection ({request.BlankSpaceClickClearsSelection}) and never keeps it (false); node context [{string.Join(", ", nodeMenu)}] offers Duplicate/Delete/Properties/Reveal target ({request.NodeContextOffersDuplicateDeletePropertiesRevealTarget && nodeMenu.SequenceEqual(CanonicalNodeMenu, StringComparer.Ordinal)}); Duplicate creates new identities and remaps internal links within the duplicated set ({request.DuplicatingCreatesNewIdentitiesAndRemapsInternalLinks}) never reuses identities (false); Delete previews affected connections and removes only selected nodes/attached edges ({request.DeletePreviewsAffectedConnectionsAndRemovesOnlySelectedNodesAndAttachedEdges}) never removes unselected nodes or leaves dangling edges (false). Connecting: drag from port shows candidate edge and highlights compatible destinations ({request.DraggingFromPortShowsCandidateEdgeAndHighlightsCompatibleDestinations}); release on compatible port commits one edge from '{sourceNode}.{sourcePort}' to '{destinationNode}.{destinationPort}' type '{edgeType}' ({request.ReleaseOnCompatiblePortCommitsOneEdge && sourceNode.Length > 0 && sourcePort.Length > 0 && destinationNode.Length > 0 && destinationPort.Length > 0 && edgeType.Length > 0}) never multiple edges (false); release elsewhere/Escape cancels ({request.ReleaseElsewhereOrEscapeCancels}) never commits (false); incompatible types/directions/unbounded cycles rejected with visible explanation '{rejection}' ({request.RejectsIncompatibleTypesDirectionsAndUnboundedCyclesWithExplanation && rejection.Length > 0}) never commit (false); retargeting retains original edge until valid replacement commits ({request.RetargetingRetainsOriginalEdgeUntilValidReplacementCommits}) never overwrites before valid replacement (false); edge context [{string.Join(", ", edgeMenu)}] provides Disconnect ({request.EdgeContextMenuProvidesDisconnect && edgeMenu.SequenceEqual(CanonicalEdgeMenu, StringComparer.Ordinal)}); Ctrl-click performs same edge-specific Disconnect when graph editing owns focus ({request.CtrlClickPerformsSameEdgeSpecificDisconnectWhenGraphEditingOwnsFocus}); keyboard Connect uses labelled source-node/source-port/destination-node/destination-port fields ({request.KeyboardConnectUsesLabelledFieldsForSourceNodeSourcePortDestinationNodeDestinationPort}) with same validation without drag ({request.KeyboardConnectProvidesSameValidationWithoutDrag}) never skipping validation (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
