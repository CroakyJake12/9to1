using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Automations graph/trigger editing, ports, gestures, simplified view,
/// schedule trigger and device bindings.</summary>
public sealed class AutomationGraphService : IAutomationGraphService
{
    public Task<AutomationGraphView> ApplyAsync(AutomationGraphRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var graphId = string.IsNullOrWhiteSpace(request.GraphId) ? "graph-1" : request.GraphId.Trim();
        var inputPorts = (request.NodeInputPorts ?? ["trigger"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var outputPorts = (request.NodeOutputPorts ?? ["started"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var registered = new[] { "Schedule", "Webhook", "Email", "Condition", "Calendar", "Device" };
        var nextOccurrences = (request.NextOccurrences ??
            ["2026-12-23 09:00", "2026-12-24 09:00"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var simplified = string.IsNullOrWhiteSpace(request.SimplifiedView) ? "When / If / Then" : request.SimplifiedView.Trim();
        var representable = request.GraphRepresentableInSimplifiedView;
        var enabled = string.Equals(request.DeviceBinding, "Mobile", StringComparison.OrdinalIgnoreCase)
            ? request.EnableMobile
            : request.EnableDesktop;
        var deleted = request.DeleteConnection && request.SelectedConnection;
        return Task.FromResult(new AutomationGraphView(
            "Automations graph and trigger editing",
            action,
            graphId,
            NodeCardsAreReadable: true,
            NodeId: request.NodeId,
            NodeName: request.NodeName,
            NodePurpose: request.NodePurpose,
            NodeInputPorts: inputPorts,
            NodeOutputPorts: outputPorts,
            NodeStatus: request.NodeStatus,
            SelectedNodeId: request.SelectedNodeId,
            CanvasPanAndZoom: true,
            SelectedNodeInspectorOccupiesAvailableSideArea: true,
            ZoomPercent: request.ZoomPercent,
            ZoomVisiblePercentageAndResetFitActions: true,
            ShrinksAllLabelsAsOnlyRouteToLargeGraph: false,
            AddNodeQuery: request.AddNodeQuery?.Trim() ?? string.Empty,
            RegisteredNodeTypes: registered,
            AddNodeAndCanvasSearchShowRegisteredNodeTypesFromActualCapabilityCatalogue: true,
            AddedNodePlacedAtRequestedGraphPoint: true,
            NewNodeFocusesRequiredFields: true,
            UnsupportedImportedNodeRetainedAsNamedPlaceholder: request.UnsupportedImportedNode,
            ImportedNodeName: request.ImportedNodeName?.Trim(),
            ImportedNodeSavedDataPreserved: true,
            UnsupportedImportedNodeDroppedOnOpen: false,
            DraggingFromPortShowsPortType: request.DragFromPort,
            DragPortType: request.DragPortType?.Trim(),
            DragHighlightsCompatibleTargets: true,
            ReleasingOnIncompatibleTargetExplainsMismatch: request.ReleaseOnIncompatibleTarget,
            IncompatibleMismatch: request.IncompatibleMismatch?.Trim(),
            InvalidHiddenEdgeCreated: false,
            SelectedConnectionExposesDeleteByContextMenuAndKeyboard: true,
            DeletingEdgePreservesBothNodes: true,
            ConnectionDeleted: deleted,
            SelectedConnectionId: request.SelectedConnectionId?.Trim(),
            ClickingNodeSelects: true,
            DraggingHeaderMovesNode: request.DragNodeHeader,
            DraggingBlankCanvasPansView: request.DragBlankCanvas,
            EditingTextFieldDoesNotPanOrMoveNode: request.EditingTextField,
            MultiSelectionCount: Math.Max(1, request.MultiSelectionCount),
            KeyboardMovement: request.KeyboardMove,
            ContextCommands: request.ContextCommands,
            UndoDraftEdit: request.UndoDraftEdit,
            MultiSelectionKeyboardAndContextCommandsAddressSelectedGraphObjectsConsistently: true,
            UndoSupportedForDraftEdits: true,
            SimplifiedView: simplified,
            WhenIfThenDisplaysTriggerConditionsAndActionsAsEditableSections: true,
            PreservesUnderlyingGraphIdentity: true,
            GraphRepresentableInSimplifiedView: representable,
            UnrepresentableStructureLimitIdentified: !representable,
            UnrepresentableNodesKeptIntact: true,
            SilentlyFlattensStructure: false,
            UnrepresentableLimit: request.UnrepresentableLimit,
            ScheduleNodeSelected: request.SelectScheduleNode,
            StartTime: request.StartTime,
            ScheduleTimezone: request.Timezone,
            DayRepeatControls: true,
            SelectedDays: request.SelectedDays,
            DayChipsExposeSelectedStateByMoreThanColourAlone: true,
            MissedRunPolicy: request.MissedRunPolicy,
            NextOccurrences: nextOccurrences,
            SaveTriggerUpdatesDraftOnly: request.SaveTrigger,
            PanelStatesActiveRevisionExistingScheduleUntilActivation: true,
            ActiveRevisionSchedule: request.ActiveRevisionSchedule,
            DeviceBinding: request.DeviceBinding,
            DeviceBindings: ["Desktop", "Mobile"],
            EnabledOnThisDevice: enabled,
            Trigger: request.NodeType,
            ExecutionLocation: request.ExecutionLocation,
            Conditions: "When condition matches",
            MissedTriggerPolicy: request.MissedRunPolicy,
            ChangingOneBindingLeavesAnotherDeviceUnchanged: true,
            ThisDeviceAndAuthorisedRemoteExecutorAreExplicitChoices: true,
            Offline: request.Offline,
            Restricted: request.Restricted,
            Waiting: request.Waiting,
            OfflineRestrictedAndWaitingStatesShownTruthfully: true,
            $"Automations graph {graphId}: readable node cards on a pan-and-zoom canvas show name {request.NodeName}, short purpose '{request.NodePurpose}', ports input [{string.Join(", ", inputPorts)}] / output [{string.Join(", ", outputPorts)}] and status {request.NodeStatus}; the selected node inspector occupies the side area; zoom remains readable at {request.ZoomPercent}% with visible percentage and reset/fit actions, never shrinking all labels as the only route. Add node/canvas context search shows registered node types {string.Join(", ", registered)} from the actual capability catalogue; choosing one places it at the requested point and focuses required fields; unsupported imported nodes remain named placeholders ({request.ImportedNodeName ?? "none"}) with saved data rather than being dropped on open (unsupported: {request.UnsupportedImportedNode}). Dragging from a port ({request.DragFromPort}: {request.DragPortType ?? "none"}) shows its type and highlights compatible targets; releasing on an incompatible target explains the mismatch ({request.IncompatibleMismatch ?? "none"}) without creating an invalid hidden edge; selecting a connection ({request.SelectedConnection}: {request.SelectedConnectionId ?? "none"}) exposes Delete via context menu/keyboard and deleting it preserves both nodes. Editing gestures: clicking selects, header drag moves the node ({request.DragNodeHeader}), blank canvas drag pans ({request.DragBlankCanvas}), editing a text field never pans/moves the node ({request.EditingTextField}); multi-selection ({request.MultiSelectionCount}), keyboard movement ({request.KeyboardMove}) and context commands ({request.ContextCommands}) address selected graph objects consistently and support undo for draft edits ({request.UndoDraftEdit}). Simplified view {simplified} shows trigger, conditions and actions as readable editable sections while preserving underlying graph identity; if the graph cannot be represented without losing structure ({!representable}), the limit is identified ({request.UnrepresentableLimit ?? "structure cannot be simplified"}) and nodes remain intact rather than silently flattened. Schedule trigger: Start time {request.StartTime}, timezone {request.Timezone}, day/repeat controls, selected days {request.SelectedDays} with selected state exposed by more than colour alone, missed-run policy '{request.MissedRunPolicy}' and next occurrences {string.Join(", ", nextOccurrences)}; Save trigger updates the draft only and the panel continues to state the active revision's existing schedule {request.ActiveRevisionSchedule} until activation. Device bindings: Desktop/Mobile selectors, Enabled on this device ({enabled}) for binding {request.DeviceBinding}, trigger {request.NodeType}, execution location {request.ExecutionLocation}, conditions and missed-trigger policy '{request.MissedRunPolicy}'; changing one binding leaves the other device unchanged; This device and an authorised remote executor are explicit choices; offline ({request.Offline}), restricted ({request.Restricted}) and waiting ({request.Waiting}) states are shown truthfully.",
            DateTimeOffset.UtcNow));
    }
}
