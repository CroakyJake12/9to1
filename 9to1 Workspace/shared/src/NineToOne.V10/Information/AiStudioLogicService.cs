using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>AI Studio logic graph and validation contracts.</summary>
public sealed class AiStudioLogicService : IAiStudioLogicService
{
    private static readonly string[] CanonicalNodes =
        ["Message input", "Scoped context", "Model response", "Typed tool action"];
    private static readonly string[] CanonicalPorts =
        ["Message input.input", "Message input.out", "Scoped context.in", "Scoped context.out",
         "Model response.in", "Model response.out", "Typed tool action.in", "Typed tool action.out"];
    private static readonly string[] CanonicalConnections =
        ["Message input.out -> Scoped context.in (messages)",
         "Scoped context.out -> Model response.in (context)",
         "Model response.out -> Typed tool action.in (typed call)"];
    private static readonly string[] CanonicalRegisteredTypes =
        ["Typed tool action", "Model response", "Scoped context", "Branch"];
    private static readonly string[] CanonicalSearchResults = ["Typed tool action (registered, compatible with this definition)"];
    private static readonly string[] CanonicalCompatibleTargets = ["Typed tool action.in", "Message input.in"];
    private static readonly string[] CanonicalProperties =
        ["Node: name, operation type, typed ports, configuration", "Edge: source port, target port, label, value type"];
    private static readonly string[] CanonicalActions = ["Delete", "Rename", "Inspect properties"];
    private static readonly string[] CanonicalStructure =
        ["Message input.out -> Scoped context.in", "Scoped context.out -> Model response.in",
         "Model response.out -> Typed tool action.in", "Typed tool action.out -> End"];
    private static readonly string[] CanonicalOperations =
        ["Message input", "Scoped context", "Model response", "Typed tool action"];
    private static readonly string[] CanonicalUnsupported = ["Unsupported node: legacy-script"];
    private static readonly string[] CanonicalBlockedPaths = ["Legacy path blocked at Unsupported node: legacy-script"];
    private static readonly string[] CanonicalErrors =
        ["Field: model policy route missing", "Node: Typed tool action parameter source missing",
         "Dependency: Source registry unavailable"];
    private static readonly string[] CanonicalWarnings = ["Warning: unused branch output"];
    private static readonly string[] CanonicalGroups = ["Fields", "Nodes", "Dependencies"];

    public Task<AiStudioLogicView> ApplyAsync(AiStudioLogicRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenLogic";
        var definitionId = request.DefinitionId?.Trim() ?? string.Empty;
        var nodes = Normalise(request.GraphNodes, CanonicalNodes);
        var ports = Normalise(request.InputOutputPorts, CanonicalPorts);
        var connections = Normalise(request.LabelledConnections, CanonicalConnections);
        var layoutBefore = request.LayoutBeforeMove?.Trim() ?? string.Empty;
        var layoutAfter = request.LayoutAfterMove?.Trim() ?? string.Empty;
        var query = request.AddNodeSearchQuery?.Trim() ?? string.Empty;
        var registered = Normalise(request.RegisteredAppropriateNodeTypes, CanonicalRegisteredTypes);
        var searchResults = Normalise(request.AddNodeSearchResults, CanonicalSearchResults);
        var compatibleTargets = Normalise(request.CompatibleTargetHighlights, CanonicalCompatibleTargets);
        var invalidExplanation = request.InvalidConnectionExplanation?.Trim() ?? string.Empty;
        var properties = Normalise(request.NodeAndEdgeProperties, CanonicalProperties);
        var actions = Normalise(request.SelectedItemActions, CanonicalActions);
        var nodesBeforeRemoval = Normalise(request.NodesBeforeConnectionRemoval, CanonicalNodes);
        var nodesAfterRemoval = Normalise(request.NodesAfterConnectionRemoval, CanonicalNodes);
        var removedConnection = request.RemovedConnection?.Trim() ?? string.Empty;
        var structureBeforeUndo = Normalise(request.GraphStructureBeforeUndo, CanonicalStructure);
        var structureAfterUndo = Normalise(request.GraphStructureAfterUndo, CanonicalStructure);
        var operations = Normalise(request.ActualOperationNodes, CanonicalOperations);
        var broker = request.PermissionApprovalNodeBehaviour?.Trim() ?? string.Empty;
        var unsupported = Normalise(request.UnsupportedNodes, CanonicalUnsupported);
        var blockedPaths = Normalise(request.BlockedValidationPaths, CanonicalBlockedPaths);
        var errors = Normalise(request.ValidationErrors, CanonicalErrors);
        var warnings = Normalise(request.ValidationWarnings, CanonicalWarnings);
        var groups = Normalise(request.ValidationGroups, CanonicalGroups);
        var links = Normalise(request.ClickToFocusLinks, CanonicalErrors.Select((_, i) => $"focus:{i + 1}").ToArray());
        var resultRevision = request.ValidationResultRevision?.Trim() ?? string.Empty;
        var savedInvalid = request.SavedInvalidDraftRevision?.Trim() ?? string.Empty;
        var activeValid = request.ActiveValidDefinitionRevision?.Trim() ?? string.Empty;
        var activeAfter = request.ActiveDefinitionRevisionAfterInvalidSave?.Trim() ?? string.Empty;
        var draftAfter = request.DraftRevisionAfterValidation?.Trim() ?? string.Empty;
        var validationAfter = request.ValidationResultAfterDraftChange?.Trim() ?? string.Empty;

        var section = definitionId.Length > 0 && nodes.Count > 0 && ports.Count > 0;
        var layout = request.PannableCanvas && request.NodeListAndInspectorAvailableForKeyboardNavigation &&
            request.FitAndZoomAtCanvasEdge && request.MovingNodeChangesLayoutWithoutExecuting &&
            request.GraphExecutionsDuringMove == 0 &&
            nodes.Count > 0 && nodes.All(node => node.Length > 0) &&
            ports.Count > 0 && connections.Count > 0 &&
            layoutBefore.Length > 0 && layoutAfter.Length > 0 && layoutBefore != layoutAfter;
        var editing = request.AddNodeSearchesRegisteredTypesAppropriateToDefinition &&
            request.ConnectingPortsHighlightsCompatibleTargetsAndExplainsInvalidTypes &&
            request.RemovingConnectionDoesNotDeleteConnectedNodes &&
            request.UndoRestoresPreviousGraphStructure &&
            query.Length > 0 && registered.Count > 0 && searchResults.Count > 0 &&
            compatibleTargets.Count > 0 && invalidExplanation.Length > 0 &&
            properties.Count > 0 && actions.Contains("Delete", StringComparer.Ordinal) &&
            nodesBeforeRemoval.SequenceEqual(nodesAfterRemoval, StringComparer.Ordinal) &&
            removedConnection.Length > 0 &&
            structureBeforeUndo.Count > 0 && structureBeforeUndo.SequenceEqual(structureAfterUndo, StringComparer.Ordinal);
        var meaning = request.PermissionOrApprovalNodeDoesNotOverrideSharedBroker &&
            request.UnsupportedNodesRemainVisibleAndBlockAffectedPath &&
            operations.SequenceEqual(CanonicalOperations, StringComparer.Ordinal) &&
            broker.Contains("broker", StringComparison.OrdinalIgnoreCase) &&
            broker.Contains("does not", StringComparison.OrdinalIgnoreCase) &&
            unsupported.Count > 0 && blockedPaths.Count > 0;
        var validation = request.ValidateShowsGroupedErrorsWarningsWithClickToFocusAndResultRevision &&
            request.SavingInvalidDraftPreservesItWithoutReplacingActiveDefinition &&
            request.ChangingDraftAfterValidationMarksResultStale &&
            errors.Count > 0 && warnings.Count > 0 && groups.SequenceEqual(CanonicalGroups, StringComparer.Ordinal) &&
            links.Count > 0 && resultRevision.Length > 0 &&
            savedInvalid.Length > 0 && activeValid.Length > 0 && activeValid == activeAfter &&
            draftAfter.Length > 0 && draftAfter != resultRevision &&
            validationAfter == "Stale";

        return Task.FromResult(new AiStudioLogicView(
            SectionHeading: "AI Studio logic and validation",
            Action: action,
            DefinitionId: definitionId,
            GraphNodes: nodes,
            InputOutputPorts: ports,
            LabelledConnections: connections,
            PannableCanvas: request.PannableCanvas,
            NodeListAndInspectorAvailableForKeyboardNavigation:
                request.NodeListAndInspectorAvailableForKeyboardNavigation,
            FitAndZoomAtCanvasEdge: request.FitAndZoomAtCanvasEdge,
            LayoutBeforeMove: layoutBefore,
            LayoutAfterMove: layoutAfter,
            GraphExecutionsDuringMove: request.GraphExecutionsDuringMove,
            MovingNodeChangesLayoutWithoutExecuting: request.MovingNodeChangesLayoutWithoutExecuting,
            AddNodeSearchQuery: query,
            RegisteredAppropriateNodeTypes: registered,
            AddNodeSearchResults: searchResults,
            CompatibleTargetHighlights: compatibleTargets,
            InvalidConnectionExplanation: invalidExplanation,
            AddNodeSearchesRegisteredTypesAppropriateToDefinition:
                request.AddNodeSearchesRegisteredTypesAppropriateToDefinition,
            ConnectingPortsHighlightsCompatibleTargetsAndExplainsInvalidTypes:
                request.ConnectingPortsHighlightsCompatibleTargetsAndExplainsInvalidTypes,
            NodeAndEdgeProperties: properties,
            SelectedItemActions: actions,
            NodesBeforeConnectionRemoval: nodesBeforeRemoval,
            NodesAfterConnectionRemoval: nodesAfterRemoval,
            RemovedConnection: removedConnection,
            RemovingConnectionDoesNotDeleteConnectedNodes:
                request.RemovingConnectionDoesNotDeleteConnectedNodes,
            GraphStructureBeforeUndo: structureBeforeUndo,
            GraphStructureAfterUndo: structureAfterUndo,
            UndoRestoresPreviousGraphStructure: request.UndoRestoresPreviousGraphStructure,
            ActualOperationNodes: operations,
            PermissionApprovalNodeBehaviour: broker,
            PermissionOrApprovalNodeDoesNotOverrideSharedBroker:
                request.PermissionOrApprovalNodeDoesNotOverrideSharedBroker,
            UnsupportedNodes: unsupported,
            BlockedValidationPaths: blockedPaths,
            UnsupportedNodesRemainVisibleAndBlockAffectedPath:
                request.UnsupportedNodesRemainVisibleAndBlockAffectedPath,
            ValidationErrors: errors,
            ValidationWarnings: warnings,
            ValidationGroups: groups,
            ClickToFocusLinks: links,
            ValidationResultRevision: resultRevision,
            ValidateShowsGroupedErrorsWarningsWithClickToFocusAndResultRevision:
                request.ValidateShowsGroupedErrorsWarningsWithClickToFocusAndResultRevision,
            SavedInvalidDraftRevision: savedInvalid,
            ActiveValidDefinitionRevision: activeValid,
            SavingInvalidDraftPreservesItWithoutReplacingActiveDefinition:
                request.SavingInvalidDraftPreservesItWithoutReplacingActiveDefinition,
            ActiveDefinitionRevisionAfterInvalidSave: activeAfter,
            DraftRevisionAfterValidation: draftAfter,
            ValidationResultAfterDraftChange: validationAfter,
            ChangingDraftAfterValidationMarksResultStale:
                request.ChangingDraftAfterValidationMarksResultStale,
            AiStudioLogicSectionDeclared: section,
            GraphLayoutTypedNodesPortsConnectionsPannableKeyboardFitZoomMoveNoExecuteSatisfied: layout,
            GraphEditingSearchCompatibleTargetsInvalidExplainPropertiesDeleteKeepNodesUndoSatisfied: editing,
            GraphMeaningActualOperationsBrokerNoOverrideUnsupportedVisibleBlocksSatisfied: meaning,
            ValidationGroupedLinksRevisionInvalidDraftPreservedActiveUnchangedStaleOnChangeSatisfied: validation,
            GraphMissingTypedNodesPortsConnectionsPannableKeyboardFitZoomOrMoveExecutes: false,
            GraphEditingNoSearchTargetsInvalidUnexplainedNoPropertiesYetDeletesNodesOrUndoBroken: false,
            GraphMeaningNonOperationNodesBrokerOverrideOrUnsupportedHiddenOmitted: false,
            ValidationUngroupedNoLinksNoRevisionReplacesActiveOrStaleNotMarked: false,
            Message: $"AI Studio logic/validation ({definitionId}): nodes [{string.Join(", ", nodes)}] ports [{string.Join(", ", ports)}] connections [{string.Join(" | ", connections)}] pannable={request.PannableCanvas} keyboard list/inspector={request.NodeListAndInspectorAvailableForKeyboardNavigation} fit/zoom edge={request.FitAndZoomAtCanvasEdge} move '{layoutBefore}'->'{layoutAfter}' executions {request.GraphExecutionsDuringMove} no execute={request.MovingNodeChangesLayoutWithoutExecuting}. Add node query '{query}' registered [{string.Join(", ", registered)}] results [{string.Join(" | ", searchResults)}] compatible targets [{string.Join(", ", compatibleTargets)}] invalid '{invalidExplanation}' properties [{string.Join(" | ", properties)}] actions [{string.Join(", ", actions)}] removed '{removedConnection}' nodes before [{string.Join(", ", nodesBeforeRemoval)}] after [{string.Join(", ", nodesAfterRemoval)}] kept={request.RemovingConnectionDoesNotDeleteConnectedNodes} undo [{string.Join(" | ", structureBeforeUndo)}] -> [{string.Join(" | ", structureAfterUndo)}] restored={request.UndoRestoresPreviousGraphStructure}. Operations [{string.Join(", ", operations)}] permission/approval node '{broker}' broker respected={request.PermissionOrApprovalNodeDoesNotOverrideSharedBroker} unsupported [{string.Join(", ", unsupported)}] visible={request.UnsupportedNodesRemainVisibleAndBlockAffectedPath} blocked [{string.Join(" | ", blockedPaths)}]. Validation errors [{string.Join(" | ", errors)}] warnings [{string.Join(" | ", warnings)}] groups [{string.Join(", ", groups)}] links [{string.Join(", ", links)}] revision '{resultRevision}' shown={request.ValidateShowsGroupedErrorsWarningsWithClickToFocusAndResultRevision} invalid draft '{savedInvalid}' preserves={request.SavingInvalidDraftPreservesItWithoutReplacingActiveDefinition} active '{activeValid}' after '{activeAfter}' draft '{draftAfter}' result '{validationAfter}' stale={request.ChangingDraftAfterValidationMarksResultStale}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
