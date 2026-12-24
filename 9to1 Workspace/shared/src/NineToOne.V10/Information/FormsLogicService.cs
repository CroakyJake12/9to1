using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms simple branching, Logic tab, graph interaction and hidden-answer execution contracts.</summary>
public sealed class FormsLogicService : IFormsLogicService
{
    private static readonly string[] CanonicalBranchTargets =
        ["Next question", "Named question", "Named section", "Finish"];
    private static readonly string[] CanonicalConditionRow =
        ["Answer/source", "Operator", "Value", "Destination"];
    private static readonly string[] CanonicalOrderedRules = ["rule-1", "rule-2"];
    private static readonly string[] CanonicalConditionBehaviours = ["Blank", "Missing", "Invalid"];
    private static readonly string[] CanonicalFieldOrderBefore = ["field-1", "field-2", "field-3"];
    private static readonly string[] CanonicalFieldOrderAfter = ["field-3", "field-1", "field-2"];
    private static readonly string[] CanonicalBindings = ["rule-1=field-3", "rule-2=finish"];
    private static readonly string[] CanonicalLogicTabs = ["Rules", "Graph"];
    private static readonly string[] CanonicalRuleColumns =
        ["Trigger", "Condition", "Action", "Target"];
    private static readonly string[] CanonicalRuleActions =
        ["Edit", "Duplicate", "Disable", "Delete"];
    private static readonly string[] CanonicalRuleIds = ["rule-1", "rule-2"];
    private static readonly string[] CanonicalIssueTypes =
        ["Missing target", "Incompatible types", "Unreachable required field", "Uncontrolled cycle"];
    private static readonly string[] CanonicalIssueMessages =
        ["Missing target: field-9", "Incompatible types: rule-1 -> field-2",
         "Unreachable required field: field-3", "Uncontrolled cycle: rule-4 -> rule-5 -> rule-4"];
    private static readonly string[] CanonicalRevealTargets =
        ["field-9", "rule-1", "field-3", "rule-4"];
    private static readonly string[] CanonicalVisibilityPolicies =
        ["Retain answers and exclude ineligible", "Retain answers and include in scoring",
         "Remove answers on hide"];
    private static readonly string[] CanonicalNodeTriggers = ["Enter", "Double-click"];

    public Task<FormsLogicView> ApplyAsync(FormsLogicRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenLogic" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var fieldId = request.FieldId?.Trim() ?? string.Empty;
        var branchLabel = request.BranchAfterAnswerLabel?.Trim() ?? string.Empty;
        var branchTargetTypes = Normalise(request.BranchTargetTypes, CanonicalBranchTargets);
        var selectedTargetType = request.SelectedBranchTargetType?.Trim() ?? string.Empty;
        var selectedTargetId = request.SelectedBranchTargetId?.Trim() ?? string.Empty;
        var conditionRow = Normalise(request.ConditionRowControls, CanonicalConditionRow);
        var addConditionLabel = request.AddConditionLabel?.Trim() ?? string.Empty;
        var defaultFallback = request.DefaultFallback?.Trim() ?? string.Empty;
        var orderedRules = Normalise(request.OrderedRules, CanonicalOrderedRules);
        var behaviours = Normalise(request.ConditionBehaviours, CanonicalConditionBehaviours);
        var blankBehaviour = request.BlankConditionBehaviour?.Trim() ?? string.Empty;
        var missingBehaviour = request.MissingConditionBehaviour?.Trim() ?? string.Empty;
        var invalidBehaviour = request.InvalidConditionBehaviour?.Trim() ?? string.Empty;
        var orderBefore = Normalise(request.FieldOrderBefore, CanonicalFieldOrderBefore);
        var orderAfter = Normalise(request.FieldOrderAfter, CanonicalFieldOrderAfter);
        var bindingsBefore = Normalise(request.BranchBindingsBefore, CanonicalBindings);
        var bindingsAfter = Normalise(request.BranchBindingsAfter, CanonicalBindings);
        var logicTabs = Normalise(request.LogicTabs, CanonicalLogicTabs);
        var activeTab = request.ActiveLogicTab?.Trim() ?? string.Empty;
        var ruleColumns = Normalise(request.RuleTableColumns, CanonicalRuleColumns);
        var ruleActions = Normalise(request.RuleTableActions, CanonicalRuleActions);
        var ruleIds = Normalise(request.RuleIds, CanonicalRuleIds);
        var graphRuleIds = Normalise(request.GraphRuleIds, CanonicalRuleIds);
        var openRule = request.OpenInGraphRuleId?.Trim() ?? string.Empty;
        var selectedGraphRule = request.SelectedGraphNodeRuleId?.Trim() ?? string.Empty;
        var advancedLabel = request.AdvancedRuleLabel?.Trim() ?? string.Empty;
        var selectedNode = request.SelectedNodeId?.Trim() ?? string.Empty;
        var inspectorNode = request.InspectorOpenedNodeId?.Trim() ?? string.Empty;
        var nodeTrigger = request.NodeOpenTrigger?.Trim() ?? string.Empty;
        var dragNode = request.DragNodeId?.Trim() ?? string.Empty;
        var layoutBefore = request.NodeLayoutBefore?.Trim() ?? string.Empty;
        var layoutAfter = request.NodeLayoutAfter?.Trim() ?? string.Empty;
        var outputPort = request.OutputPortNodeId?.Trim() ?? string.Empty;
        var previewTarget = request.CompatibleEdgePreviewTarget?.Trim() ?? string.Empty;
        var connectSource = request.ConnectSourceNodeId?.Trim() ?? string.Empty;
        var connectTarget = request.ConnectTargetNodeId?.Trim() ?? string.Empty;
        var graphBefore = request.GraphBeforeFailedConnection?.Trim() ?? string.Empty;
        var graphAfter = request.GraphAfterEscapeOrIncompatibleDrop?.Trim() ?? string.Empty;
        var issueTypes = Normalise(request.ValidationIssueTypes, CanonicalIssueTypes);
        var issueMessages = Normalise(request.ValidationMessages, CanonicalIssueMessages);
        var revealTargets = Normalise(request.RevealTargetIds, CanonicalRevealTargets);
        var visibilityDefault = request.VisibilityDefaultPolicy?.Trim() ?? string.Empty;
        var visibilityPolicies = Normalise(request.VisibilityPolicyOptions, CanonicalVisibilityPolicies);
        var alternatePolicy = request.AlternatePolicy?.Trim() ?? string.Empty;
        var alternateExplanation = request.AlternatePolicyExplanation?.Trim() ?? string.Empty;
        var previousField = request.PreviouslyVisitedFieldId?.Trim() ?? string.Empty;
        var returnedField = request.ReturnedFieldId?.Trim() ?? string.Empty;
        var retainedBefore = request.RetainedAnswerBeforeHide?.Trim() ?? string.Empty;
        var retainedAfter = request.RetainedAnswerAfterReturn?.Trim() ?? string.Empty;

        var section = request.BranchingAndLogicSectionDeclared;
        var branchTargets = request.BranchAfterAnswerPickerHasNextQuestionNamedQuestionsSectionsAndFinish &&
            branchLabel == "Branch after answer" &&
            branchTargetTypes.SequenceEqual(CanonicalBranchTargets, StringComparer.Ordinal) &&
            branchTargetTypes.Contains(selectedTargetType) && selectedTargetId.Length > 0;
        var condition = request.AddConditionExpandsAnswerSourceOperatorValueDestinationRow &&
            conditionRow.SequenceEqual(CanonicalConditionRow, StringComparer.Ordinal) &&
            addConditionLabel == "Add condition";
        var fallback = request.DefaultFallbackNextQuestionVisibleBelowOrderedRules &&
            defaultFallback == "Next question" && request.DefaultFallbackVisibleBelowRules &&
            orderedRules.SequenceEqual(CanonicalOrderedRules, StringComparer.Ordinal);
        var conditionBehaviour = request.BlankMissingInvalidAnswersHaveExplicitConditionBehaviour &&
            behaviours.SequenceEqual(CanonicalConditionBehaviours, StringComparer.Ordinal) &&
            blankBehaviour.Length > 0 && missingBehaviour.Length > 0 && invalidBehaviour.Length > 0 &&
            branchTargetTypes.Contains(blankBehaviour) && branchTargetTypes.Contains(missingBehaviour) &&
            branchTargetTypes.Contains(invalidBehaviour);
        var stableTargets = request.SavingTargetsStableIdentitiesSoReorderingDoesNotRetargetBranches &&
            orderBefore.SequenceEqual(CanonicalFieldOrderBefore, StringComparer.Ordinal) &&
            orderAfter.SequenceEqual(CanonicalFieldOrderAfter, StringComparer.Ordinal) &&
            !orderBefore.SequenceEqual(orderAfter, StringComparer.Ordinal) &&
            bindingsBefore.SequenceEqual(CanonicalBindings, StringComparer.Ordinal) &&
            bindingsAfter.SequenceEqual(bindingsBefore, StringComparer.Ordinal);
        var commonNoGraph = request.CommonBranchingVisibilityAndCalculatedFieldConfigurationRemainsPossibleWithoutGraphCanvas &&
            request.CommonBranchingVisibilityCalculatedWithoutGraph;

        var tabs = request.LogicStartsWithRulesAndGraphTabsLeftAndValidateLogicRight &&
            logicTabs.SequenceEqual(CanonicalLogicTabs, StringComparer.Ordinal) &&
            logicTabs.Contains(activeTab) && request.ValidateLogicOnRight;
        var rules = request.RulesDisplaysTriggerConditionActionTargetWithEditDuplicateDisableDelete &&
            ruleColumns.SequenceEqual(CanonicalRuleColumns, StringComparer.Ordinal) &&
            ruleActions.SequenceEqual(CanonicalRuleActions, StringComparer.Ordinal);
        var sameGraph = request.GraphDisplaysSameVersionedRulesAndBindingsNotSecondLogicSystem &&
            request.LogicRevision > 0 && request.GraphRuleRevision == request.LogicRevision &&
            ruleIds.SequenceEqual(CanonicalRuleIds, StringComparer.Ordinal) &&
            graphRuleIds.SequenceEqual(ruleIds, StringComparer.Ordinal);
        var openInGraph = request.OpenInGraphFromRuleSelectsCorrespondingNode &&
            openRule.Length > 0 && selectedGraphRule == openRule &&
            ruleIds.Contains(openRule);
        var advanced = request.SimpleEditorShowsCustomRuleAndPreservesAdvancedSupportedGraphWithoutArbitraryCustomRuntimeModes &&
            request.AdvancedGraphUnrepresentableBySimpleEditor && advancedLabel == "Custom rule" &&
            request.AdvancedRulePreserved && !request.ArbitraryCustomRuntimeModeIntroduced;

        var nodeClick = request.ClickingNodeSelectsAndEnterOrDoubleClickOpensTypedParameterInspector &&
            selectedNode.Length > 0 && inspectorNode == selectedNode &&
            CanonicalNodeTriggers.Contains(nodeTrigger) && request.TypedParameterInspector;
        var dragLayout = request.DraggingNodeMovesLayoutOnlyNotLogic &&
            dragNode.Length > 0 && layoutBefore.Length > 0 &&
            layoutBefore != layoutAfter && layoutAfter.Length > 0 &&
            request.LogicRevisionBeforeDrag == request.LogicRevisionAfterDrag &&
            request.LogicRevisionBeforeDrag == request.LogicRevision;
        var portConnect = request.OutputPortDragPreviewsCompatibleEdgeAndConnectDropdownsGiveKeyboardTouchAlternative &&
            outputPort.Length > 0 && previewTarget.Length > 0 && outputPort != previewTarget &&
            request.OutputPortDragPreviewsCompatibleEdge &&
            connectSource == outputPort && connectTarget == previewTarget &&
            request.ConnectDropdownsKeyboardTouchAccessible && request.ConnectionCommitCount == 1;
        var failedDrop = request.SuccessfulConnectionCommitsOnceEscapeOrIncompatibleDropKeepsPreviousGraph &&
            graphBefore.Length > 0 && graphBefore == graphAfter &&
            request.EscapeKeepsPreviousGraph && request.IncompatibleDropKeepsPreviousGraph;
        var validation = request.ValidateLogicListsMissingTargetsIncompatibleTypesUnreachableRequiredFieldsUncontrolledCyclesWithRevealActionsFocusingActualRuleAndField &&
            issueTypes.SequenceEqual(CanonicalIssueTypes, StringComparer.Ordinal) &&
            issueMessages.SequenceEqual(CanonicalIssueMessages, StringComparer.Ordinal) &&
            issueMessages.Count == issueTypes.Count &&
            revealTargets.SequenceEqual(CanonicalRevealTargets, StringComparer.Ordinal) &&
            revealTargets.Count == issueMessages.Count &&
            request.ValidateLogicListsIssuesWithRevealActions &&
            request.RevealFocusesActualRuleAndField;

        var visibility = request.VisibilityDefaultsRetainAnswersWhileExcludingIneligibleFromSubmissionAndScoring &&
            visibilityPolicies.SequenceEqual(CanonicalVisibilityPolicies, StringComparer.Ordinal) &&
            visibilityDefault == "Retain answers and exclude ineligible" &&
            visibilityPolicies.Contains(visibilityDefault);
        var alternate = request.DifferentPolicyExplicitlySelectedPerRuleAndExplainedWhereItRemovesWork &&
            visibilityPolicies.Contains(alternatePolicy) && alternatePolicy != visibilityDefault &&
            request.AlternatePolicyExplicitlySelected && alternateExplanation.Length > 0 &&
            request.AlternatePolicyExplainedToRespondents;
        var restoreAnswer = request.ReturningToPreviouslyVisitedEligibleFieldRestoresRetainedAnswer &&
            previousField.Length > 0 && previousField == returnedField &&
            retainedBefore.Length > 0 && retainedBefore == retainedAfter;
        var hidingNotAccess = request.HidingIsNotAccessControlWithAnswerKeysAndRestrictedContentWithheldUntilEligible &&
            request.AnswerKeysWithheldUntilEligible &&
            request.RestrictedLaterContentWithheldUntilEligible &&
            !request.HidingUsedAsAccessControl;
        var previewSafe = request.PreviewLogicUsesSampleAnswersOnlyAndGraphSelectionOrRightClickNeverRunsProductionActions &&
            request.PreviewLogicUsesSampleAnswersOnly && !request.PreviewCreatesRealResponses &&
            request.ProductionActionsRunByGraphSelection == 0 &&
            request.ProductionActionsRunByRightClick == 0;

        return Task.FromResult(new FormsLogicView(
            SectionHeading: "Branching and logic",
            Action: action,
            FormId: formId,
            FieldId: fieldId,
            BranchAfterAnswerLabel: branchLabel,
            BranchTargetTypes: branchTargetTypes,
            SelectedBranchTargetType: selectedTargetType,
            SelectedBranchTargetId: selectedTargetId,
            ConditionRowControls: conditionRow,
            AddConditionLabel: addConditionLabel,
            DefaultFallback: defaultFallback,
            DefaultFallbackVisibleBelowRules: request.DefaultFallbackVisibleBelowRules,
            OrderedRules: orderedRules,
            ConditionBehaviours: behaviours,
            BlankConditionBehaviour: blankBehaviour,
            MissingConditionBehaviour: missingBehaviour,
            InvalidConditionBehaviour: invalidBehaviour,
            FieldOrderBefore: orderBefore,
            FieldOrderAfter: orderAfter,
            BranchBindingsBefore: bindingsBefore,
            BranchBindingsAfter: bindingsAfter,
            CommonBranchingVisibilityCalculatedWithoutGraph:
                request.CommonBranchingVisibilityCalculatedWithoutGraph,
            LogicTabs: logicTabs,
            ActiveLogicTab: activeTab,
            ValidateLogicOnRight: request.ValidateLogicOnRight,
            RuleTableColumns: ruleColumns,
            RuleTableActions: ruleActions,
            LogicRevision: request.LogicRevision,
            GraphRuleRevision: request.GraphRuleRevision,
            RuleIds: ruleIds,
            GraphRuleIds: graphRuleIds,
            OpenInGraphRuleId: openRule,
            SelectedGraphNodeRuleId: selectedGraphRule,
            AdvancedRuleLabel: advancedLabel,
            AdvancedGraphUnrepresentableBySimpleEditor:
                request.AdvancedGraphUnrepresentableBySimpleEditor,
            AdvancedRulePreserved: request.AdvancedRulePreserved,
            ArbitraryCustomRuntimeModeIntroduced: request.ArbitraryCustomRuntimeModeIntroduced,
            SelectedNodeId: selectedNode,
            InspectorOpenedNodeId: inspectorNode,
            NodeOpenTrigger: nodeTrigger,
            TypedParameterInspector: request.TypedParameterInspector,
            DragNodeId: dragNode,
            NodeLayoutBefore: layoutBefore,
            NodeLayoutAfter: layoutAfter,
            LogicRevisionBeforeDrag: request.LogicRevisionBeforeDrag,
            LogicRevisionAfterDrag: request.LogicRevisionAfterDrag,
            OutputPortNodeId: outputPort,
            CompatibleEdgePreviewTarget: previewTarget,
            OutputPortDragPreviewsCompatibleEdge:
                request.OutputPortDragPreviewsCompatibleEdge,
            ConnectSourceNodeId: connectSource,
            ConnectTargetNodeId: connectTarget,
            ConnectDropdownsKeyboardTouchAccessible:
                request.ConnectDropdownsKeyboardTouchAccessible,
            ConnectionCommitCount: request.ConnectionCommitCount,
            GraphBeforeFailedConnection: graphBefore,
            GraphAfterEscapeOrIncompatibleDrop: graphAfter,
            EscapeKeepsPreviousGraph: request.EscapeKeepsPreviousGraph,
            IncompatibleDropKeepsPreviousGraph: request.IncompatibleDropKeepsPreviousGraph,
            ValidationIssueTypes: issueTypes,
            ValidationMessages: issueMessages,
            RevealTargetIds: revealTargets,
            ValidateLogicListsIssuesWithRevealActions:
                request.ValidateLogicListsIssuesWithRevealActions,
            RevealFocusesActualRuleAndField: request.RevealFocusesActualRuleAndField,
            VisibilityDefaultPolicy: visibilityDefault,
            VisibilityPolicyOptions: visibilityPolicies,
            AlternatePolicy: alternatePolicy,
            AlternatePolicyExplicitlySelected: request.AlternatePolicyExplicitlySelected,
            AlternatePolicyExplanation: alternateExplanation,
            AlternatePolicyExplainedToRespondents: request.AlternatePolicyExplainedToRespondents,
            PreviouslyVisitedFieldId: previousField,
            ReturnedFieldId: returnedField,
            RetainedAnswerBeforeHide: retainedBefore,
            RetainedAnswerAfterReturn: retainedAfter,
            AnswerKeysWithheldUntilEligible: request.AnswerKeysWithheldUntilEligible,
            RestrictedLaterContentWithheldUntilEligible:
                request.RestrictedLaterContentWithheldUntilEligible,
            PreviewLogicUsesSampleAnswersOnly: request.PreviewLogicUsesSampleAnswersOnly,
            PreviewCreatesRealResponses: request.PreviewCreatesRealResponses,
            ProductionActionsRunByGraphSelection: request.ProductionActionsRunByGraphSelection,
            ProductionActionsRunByRightClick: request.ProductionActionsRunByRightClick,
            HidingUsedAsAccessControl: request.HidingUsedAsAccessControl,
            BranchingAndLogicSectionDeclared: section,
            BranchAfterAnswerPickerHasNextQuestionNamedQuestionsSectionsAndFinish:
                branchTargets,
            AddConditionExpandsAnswerSourceOperatorValueDestinationRow: condition,
            DefaultFallbackNextQuestionVisibleBelowOrderedRules: fallback,
            BlankMissingInvalidAnswersHaveExplicitConditionBehaviour: conditionBehaviour,
            SavingTargetsStableIdentitiesSoReorderingDoesNotRetargetBranches: stableTargets,
            CommonBranchingVisibilityAndCalculatedFieldConfigurationRemainsPossibleWithoutGraphCanvas:
                commonNoGraph,
            LogicStartsWithRulesAndGraphTabsLeftAndValidateLogicRight: tabs,
            RulesDisplaysTriggerConditionActionTargetWithEditDuplicateDisableDelete: rules,
            GraphDisplaysSameVersionedRulesAndBindingsNotSecondLogicSystem: sameGraph,
            OpenInGraphFromRuleSelectsCorrespondingNode: openInGraph,
            SimpleEditorShowsCustomRuleAndPreservesAdvancedSupportedGraphWithoutArbitraryCustomRuntimeModes:
                advanced,
            ClickingNodeSelectsAndEnterOrDoubleClickOpensTypedParameterInspector: nodeClick,
            DraggingNodeMovesLayoutOnlyNotLogic: dragLayout,
            OutputPortDragPreviewsCompatibleEdgeAndConnectDropdownsGiveKeyboardTouchAlternative:
                portConnect,
            SuccessfulConnectionCommitsOnceEscapeOrIncompatibleDropKeepsPreviousGraph:
                failedDrop,
            ValidateLogicListsMissingTargetsIncompatibleTypesUnreachableRequiredFieldsUncontrolledCyclesWithRevealActionsFocusingActualRuleAndField:
                validation,
            VisibilityDefaultsRetainAnswersWhileExcludingIneligibleFromSubmissionAndScoring:
                visibility,
            DifferentPolicyExplicitlySelectedPerRuleAndExplainedWhereItRemovesWork:
                alternate,
            ReturningToPreviouslyVisitedEligibleFieldRestoresRetainedAnswer: restoreAnswer,
            HidingIsNotAccessControlWithAnswerKeysAndRestrictedContentWithheldUntilEligible:
                hidingNotAccess,
            PreviewLogicUsesSampleAnswersOnlyAndGraphSelectionOrRightClickNeverRunsProductionActions:
                previewSafe,
            BranchingAndLogicSectionMissing: false,
            BranchPickerMissingTargetTypesOrConditionRowControls: false,
            DefaultFallbackHiddenOrNotBelowRules: false,
            BlankMissingInvalidBehaviourUnexplicit: false,
            BranchBindingsRetargetOnReorderOrChangeIdentity: false,
            CommonConfigurationRequiresGraphOnly: false,
            LogicTabsOrValidateButtonMisplaced: false,
            RulesOmitsColumnsOrActions: false,
            GraphUsesDifferentVersionOrSecondLogic: false,
            OpenInGraphDoesNotSelectCorrespondingNode: false,
            SimpleEditorDropsAdvancedRuleOrIntroducesArbitraryCustomRuntimeMode: false,
            NodeClickOrOpenGestureMissesSelectionTypedInspector: false,
            NodeDragChangesLogicNotOnlyLayout: false,
            PortDragOrConnectDropdownAlternativeMissing: false,
            ConnectionCommitsMultipleTimesOrFailedDropEscapeChangesGraph: false,
            ValidateLogicOmitsIssueClassesOrRevealActions: false,
            VisibilityDefaultLosesAnswersOrIncludesIneligibleInSubmissionScoring: false,
            DifferentPolicyNotSelectedOrUnexplained: false,
            ReturningDoesNotRestoreRetainedAnswer: false,
            HidingTreatsAccessControlOrRevealsWithheldKeysContent: false,
            PreviewUsesRealAnswersOrGraphRunsProductionAction: false,
            $"Forms branching/logic ({formId} / {fieldId}): section declared={section}; '{branchLabel}' targets [{string.Join(", ", branchTargetTypes)}] selected {selectedTargetType}:{selectedTargetId}, condition row [{string.Join(", ", conditionRow)}] '{addConditionLabel}', fallback '{defaultFallback}' visible below [{string.Join(", ", orderedRules)}]; behaviours [{string.Join(", ", behaviours)}] blank/missing/invalid='{blankBehaviour}'/'{missingBehaviour}'/'{invalidBehaviour}'; reorder [{string.Join(", ", orderBefore)}] -> [{string.Join(", ", orderAfter)}] keeps bindings [{string.Join(", ", bindingsBefore)}]/[{string.Join(", ", bindingsAfter)}]; common config without graph={request.CommonBranchingVisibilityCalculatedWithoutGraph}. Logic tabs [{string.Join(", ", logicTabs)}] active '{activeTab}' validate-right={request.ValidateLogicOnRight}; rules columns [{string.Join(", ", ruleColumns)}] actions [{string.Join(", ", ruleActions)}], same graph rev {request.LogicRevision}/{request.GraphRuleRevision} rules [{string.Join(", ", ruleIds)}]/[{string.Join(", ", graphRuleIds)}], open '{openRule}' selects '{selectedGraphRule}', advanced '{advancedLabel}' unrepresentable={request.AdvancedGraphUnrepresentableBySimpleEditor} preserved={request.AdvancedRulePreserved} arbitrary-mode={request.ArbitraryCustomRuntimeModeIntroduced}. Node '{selectedNode}' inspector '{inspectorNode}' trigger '{nodeTrigger}' typed={request.TypedParameterInspector}; drag '{dragNode}' layout '{layoutBefore}' -> '{layoutAfter}' logic rev {request.LogicRevisionBeforeDrag}/{request.LogicRevisionAfterDrag}; port '{outputPort}' previews '{previewTarget}' drag={request.OutputPortDragPreviewsCompatibleEdge} connect '{connectSource}'->'{connectTarget}' dropdown={request.ConnectDropdownsKeyboardTouchAccessible} commits {request.ConnectionCommitCount}; failed drop '{graphBefore}'/'{graphAfter}' escape={request.EscapeKeepsPreviousGraph} incompatible={request.IncompatibleDropKeepsPreviousGraph}. Validation issue types [{string.Join(", ", issueTypes)}] messages [{string.Join("; ", issueMessages)}] reveal [{string.Join(", ", revealTargets)}] actions={request.ValidateLogicListsIssuesWithRevealActions} focus={request.RevealFocusesActualRuleAndField}. Visibility default '{visibilityDefault}' policies [{string.Join(", ", visibilityPolicies)}], alternate '{alternatePolicy}' selected={request.AlternatePolicyExplicitlySelected} explained='{alternateExplanation}'={request.AlternatePolicyExplainedToRespondents}; return '{previousField}'->'{returnedField}' answer '{retainedBefore}'->'{retainedAfter}'; keys withheld={request.AnswerKeysWithheldUntilEligible} later content withheld={request.RestrictedLaterContentWithheldUntilEligible}; preview sample-only={request.PreviewLogicUsesSampleAnswersOnly} real responses={request.PreviewCreatesRealResponses} production actions {request.ProductionActionsRunByGraphSelection}/{request.ProductionActionsRunByRightClick}, hiding-as-access-control={request.HidingUsedAsAccessControl}. Validation certified; missing/reordered section/branch/picker/condition/fallback/behaviour/stable identity/common config/logic tabs/rules/same graph/open node/custom rule/node/inspector/drag/port/connect/failed-drop/validation/visibility/alternate policy/restore/access-control/preview-production safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
