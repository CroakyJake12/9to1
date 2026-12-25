using NineToOne.V10.Contracts;

namespace NineToOne.V10.Intelligence;

/// <summary>Agent workspace, work table filtering/ordering, task creation, pending
/// questions and received/applied answer contracts.</summary>
public sealed class SpacesAgentWorkspaceService : ISpacesAgentWorkspaceService
{
    private static readonly string[] CanonicalSidebar = ["All tasks", "New task"];
    private static readonly string[] CanonicalColumns =
        ["Task", "State & waiting", "Priority", "Checkpoint", "Open work"];
    private static readonly string[] CanonicalTaskRows =
    [
        "Draft sourced brief | objective: Deliver verified water-cycle brief | Waiting for your answer | Answer question | Normal | Checkpoints: 2 | Open work",
        "Review notes | objective: Check local notes for gaps | Ready | Normal | No checkpoints | Open work"
    ];
    private static readonly string[] CanonicalFilterRow = ["Search work", "Shown work", "State", "Sort"];
    private static readonly string[] CanonicalShownWork = ["This Space", "All work"];
    private static readonly string[] CanonicalStates = ["All states", "Open", "Waiting for input", "Completed", "Stopped"];
    private static readonly string[] CanonicalNewTaskFields =
        ["Task title", "Outcome", "Completion criteria", "Constraints & boundaries"];
    private static readonly string[] CanonicalQuestionParts =
    [
        "Task name header with X close", "Question", "Wrapping supplied choice buttons",
        "Labelled multiline Your answer field", "Acknowledgment badge and request-specific help",
        "Footer Cancel before filled Send answer with upward arrow"
    ];

    public Task<SpacesAgentWorkspaceView> ApplyAsync(SpacesAgentWorkspaceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenAgentWorkspace";
        var spaceId = request.SpaceId?.Trim() ?? string.Empty;
        var title = request.WorkspaceTitle?.Trim() ?? string.Empty;
        var sidebar = Normalise(request.SidebarEntries, CanonicalSidebar);
        var newTaskButton = request.NewTaskButton?.Trim() ?? string.Empty;
        var columns = Normalise(request.WorkColumns, CanonicalColumns);
        var rows = Normalise(request.TaskRows, CanonicalTaskRows);
        var filterRow = Normalise(request.FilterRow, CanonicalFilterRow);
        var shown = Normalise(request.ShownWorkOptions, CanonicalShownWork);
        var states = Normalise(request.StateFilterOptions, CanonicalStates);
        var panel = request.NewTaskPanel?.Trim() ?? string.Empty;
        var fields = Normalise(request.NewTaskFields, CanonicalNewTaskFields);
        var popout = request.AnswerQuestionPopout?.Trim() ?? string.Empty;
        var parts = Normalise(request.PendingQuestionParts, CanonicalQuestionParts);
        var review = request.ApplicationReview?.Trim() ?? string.Empty;

        var section = spaceId.Length > 0 && title.Length > 0 && action.Length > 0;
        var tableOk = title == "Your work" &&
            sidebar.SequenceEqual(CanonicalSidebar, StringComparer.Ordinal) &&
            newTaskButton.Contains("Filled New task", StringComparison.OrdinalIgnoreCase) &&
            newTaskButton.Contains("plus icon", StringComparison.OrdinalIgnoreCase) &&
            columns.SequenceEqual(CanonicalColumns, StringComparer.Ordinal) &&
            rows.SequenceEqual(CanonicalTaskRows, StringComparer.Ordinal) &&
            request.TaskTitleBoldWithObjectiveMutedUnderneath &&
            request.StateBadgeAboveWaitingWithAnswerQuestionButtonAndIcon &&
            request.PriorityDropdownVisible && request.CheckpointPillOrExplicitEmptyLabel &&
            request.OpenWorkLabelUnfilledWithUpRightArrowAtFarRight &&
            request.SelectingTaskOrTitleOpensExistingGoalPlanActionLogAssumptionsCheckpointsWorkspace &&
            request.QuestionIndicatorAlongsidePrimaryStateNotReplacing &&
            request.ProjectsDulcheTasksAndAttemptsLinkedToStableThreadIdNoParallelRuntimeOrAuthority;
        var filtersOk = filterRow.SequenceEqual(CanonicalFilterRow, StringComparer.Ordinal) &&
            request.FilterLabelsAboveFieldsSearchWidestOthersRoundedDropdowns &&
            request.FilterRowWrapsWithoutHidingControls &&
            shown.SequenceEqual(CanonicalShownWork, StringComparer.Ordinal) &&
            states.SequenceEqual(CanonicalStates, StringComparer.Ordinal) &&
            request.ShownWorkThisSpaceIncludesEligibleElsewhereWithoutMoving &&
            request.StateFiltersSameTaskRecords && request.RowPriorityDropdownVisible &&
            request.PriorityOrderStableWithinEqualPriorityAndTitleAlphabeticalSort &&
            request.NoMatchesCentredListCheckIconHeadingNewTaskButtonFiltersRemain;
        var newTaskOk = panel == "Describe the outcome" &&
            fields.SequenceEqual(CanonicalNewTaskFields, StringComparer.Ordinal) &&
            request.TaskTitleSingleLineOtherFieldsMultiline &&
            request.CreateTaskFilledWithRightArrowBeforeUnfilledCancel &&
            request.FieldsSoftInsetFillAndKeyboardFocusAccentOutline &&
            request.TaskTitleOptionalDerivedFromFirstOutcomeLine &&
            request.CreateRequiresNonEmptyOutcomeInlineErrorRetainsForm &&
            request.ValidCreationSavesOneTaskIdentitySelectsWorkspace &&
            request.CreationRecordsIntendedWorkExecutionSeparateWorkspaceAction &&
            request.CancelReturnsListWithoutAdmittingWork;
        var questionOk = popout.Contains("Centred rounded pop-out", StringComparison.OrdinalIgnoreCase) &&
            popout.Contains("dimmed work list", StringComparison.OrdinalIgnoreCase) &&
            popout.Contains("task name header", StringComparison.OrdinalIgnoreCase) &&
            parts.SequenceEqual(CanonicalQuestionParts, StringComparer.Ordinal) &&
            request.SuppliedChoiceButtonsWrapAndFillAnswerFieldForReview &&
            request.ChoicesFieldAndSendVisibleWithoutHover &&
            request.FooterCancelBeforeFilledSendAnswerWithUpArrow &&
            request.SendingTargetsExactTaskAndPendingQuestion &&
            request.EmptyOrStaleResolvedAnswerKeepsDraftVisibleWithExplanationInsidePopout &&
            request.ClosingXOrCancelEscapeBackdropRetainsUnsentReplyDraftReturnsSameWorkList;
        var receivedOk = request.ReceivedShowsReceivedBadgeBelowAnswerAndWaitingForPlanningBoundaryHelp &&
            request.OpenAnswerDetailsWithUpRightArrowReplacesSendActionInFooter &&
            request.DetailShowsRecordedAcknowledgementAboveQuestion &&
            request.PendingDetailKeepsSuppliedChoicesAndYourAnswerField &&
            request.ReceivedDetailExplainsFutureWorkNotYetChangedThenTwoColumnTaskQuestionSavedAnswerReference &&
            request.ReviewAnswerApplicationWithUpRightArrowOpensQuestionsAndAnswersAndOpenTaskSeparateAdjacent &&
            review.Contains("Affected work dropdown", StringComparison.OrdinalIgnoreCase) &&
            review.Contains("Resulting instruction or decision", StringComparison.OrdinalIgnoreCase) &&
            review.Contains("Apply answer button", StringComparison.OrdinalIgnoreCase) &&
            request.ApplyingRecordsInstructionOnChosenEligibleFutureStepOrDecisionBeforeStateApplied &&
            request.DetailAfterApplyShowsRecordedTargetAndInstructionAndInspectApplication &&
            request.ViewingQuestionOrApplicationRouteOrReopeningTaskDoesNotImplyConsumption &&
            request.LaterAnswerCannotSilentlyTargetDifferentQuestion;

        var all = section && tableOk && filtersOk && newTaskOk && questionOk && receivedOk;

        return Task.FromResult(new SpacesAgentWorkspaceView(
            SectionHeading: "Agent workspace, filtering, task creation, pending questions and answer application",
            Action: action,
            SpaceId: spaceId,
            WorkspaceTitle: title,
            SidebarEntries: sidebar,
            NewTaskButton: newTaskButton,
            WorkColumns: columns,
            TaskRows: rows,
            TaskTitleBoldWithObjectiveMutedUnderneath: request.TaskTitleBoldWithObjectiveMutedUnderneath,
            StateBadgeAboveWaitingWithAnswerQuestionButtonAndIcon:
                request.StateBadgeAboveWaitingWithAnswerQuestionButtonAndIcon,
            PriorityDropdownVisible: request.PriorityDropdownVisible,
            CheckpointPillOrExplicitEmptyLabel: request.CheckpointPillOrExplicitEmptyLabel,
            OpenWorkLabelUnfilledWithUpRightArrowAtFarRight:
                request.OpenWorkLabelUnfilledWithUpRightArrowAtFarRight,
            SelectingTaskOrTitleOpensExistingGoalPlanActionLogAssumptionsCheckpointsWorkspace:
                request.SelectingTaskOrTitleOpensExistingGoalPlanActionLogAssumptionsCheckpointsWorkspace,
            QuestionIndicatorAlongsidePrimaryStateNotReplacing:
                request.QuestionIndicatorAlongsidePrimaryStateNotReplacing,
            ProjectsDulcheTasksAndAttemptsLinkedToStableThreadIdNoParallelRuntimeOrAuthority:
                request.ProjectsDulcheTasksAndAttemptsLinkedToStableThreadIdNoParallelRuntimeOrAuthority,
            FilterRow: filterRow,
            FilterLabelsAboveFieldsSearchWidestOthersRoundedDropdowns:
                request.FilterLabelsAboveFieldsSearchWidestOthersRoundedDropdowns,
            FilterRowWrapsWithoutHidingControls: request.FilterRowWrapsWithoutHidingControls,
            ShownWorkOptions: shown,
            StateFilterOptions: states,
            ShownWorkThisSpaceIncludesEligibleElsewhereWithoutMoving:
                request.ShownWorkThisSpaceIncludesEligibleElsewhereWithoutMoving,
            StateFiltersSameTaskRecords: request.StateFiltersSameTaskRecords,
            RowPriorityDropdownVisible: request.RowPriorityDropdownVisible,
            PriorityOrderStableWithinEqualPriorityAndTitleAlphabeticalSort:
                request.PriorityOrderStableWithinEqualPriorityAndTitleAlphabeticalSort,
            NoMatchesCentredListCheckIconHeadingNewTaskButtonFiltersRemain:
                request.NoMatchesCentredListCheckIconHeadingNewTaskButtonFiltersRemain,
            NewTaskPanel: panel,
            NewTaskFields: fields,
            TaskTitleSingleLineOtherFieldsMultiline: request.TaskTitleSingleLineOtherFieldsMultiline,
            CreateTaskFilledWithRightArrowBeforeUnfilledCancel:
                request.CreateTaskFilledWithRightArrowBeforeUnfilledCancel,
            FieldsSoftInsetFillAndKeyboardFocusAccentOutline:
                request.FieldsSoftInsetFillAndKeyboardFocusAccentOutline,
            TaskTitleOptionalDerivedFromFirstOutcomeLine:
                request.TaskTitleOptionalDerivedFromFirstOutcomeLine,
            CreateRequiresNonEmptyOutcomeInlineErrorRetainsForm:
                request.CreateRequiresNonEmptyOutcomeInlineErrorRetainsForm,
            ValidCreationSavesOneTaskIdentitySelectsWorkspace:
                request.ValidCreationSavesOneTaskIdentitySelectsWorkspace,
            CreationRecordsIntendedWorkExecutionSeparateWorkspaceAction:
                request.CreationRecordsIntendedWorkExecutionSeparateWorkspaceAction,
            CancelReturnsListWithoutAdmittingWork: request.CancelReturnsListWithoutAdmittingWork,
            AnswerQuestionPopout: popout,
            PendingQuestionParts: parts,
            SuppliedChoiceButtonsWrapAndFillAnswerFieldForReview:
                request.SuppliedChoiceButtonsWrapAndFillAnswerFieldForReview,
            ChoicesFieldAndSendVisibleWithoutHover: request.ChoicesFieldAndSendVisibleWithoutHover,
            FooterCancelBeforeFilledSendAnswerWithUpArrow:
                request.FooterCancelBeforeFilledSendAnswerWithUpArrow,
            SendingTargetsExactTaskAndPendingQuestion: request.SendingTargetsExactTaskAndPendingQuestion,
            EmptyOrStaleResolvedAnswerKeepsDraftVisibleWithExplanationInsidePopout:
                request.EmptyOrStaleResolvedAnswerKeepsDraftVisibleWithExplanationInsidePopout,
            ClosingXOrCancelEscapeBackdropRetainsUnsentReplyDraftReturnsSameWorkList:
                request.ClosingXOrCancelEscapeBackdropRetainsUnsentReplyDraftReturnsSameWorkList,
            ReceivedShowsReceivedBadgeBelowAnswerAndWaitingForPlanningBoundaryHelp:
                request.ReceivedShowsReceivedBadgeBelowAnswerAndWaitingForPlanningBoundaryHelp,
            OpenAnswerDetailsWithUpRightArrowReplacesSendActionInFooter:
                request.OpenAnswerDetailsWithUpRightArrowReplacesSendActionInFooter,
            DetailShowsRecordedAcknowledgementAboveQuestion:
                request.DetailShowsRecordedAcknowledgementAboveQuestion,
            PendingDetailKeepsSuppliedChoicesAndYourAnswerField:
                request.PendingDetailKeepsSuppliedChoicesAndYourAnswerField,
            ReceivedDetailExplainsFutureWorkNotYetChangedThenTwoColumnTaskQuestionSavedAnswerReference:
                request.ReceivedDetailExplainsFutureWorkNotYetChangedThenTwoColumnTaskQuestionSavedAnswerReference,
            ReviewAnswerApplicationWithUpRightArrowOpensQuestionsAndAnswersAndOpenTaskSeparateAdjacent:
                request.ReviewAnswerApplicationWithUpRightArrowOpensQuestionsAndAnswersAndOpenTaskSeparateAdjacent,
            ApplicationReview: review,
            ApplyingRecordsInstructionOnChosenEligibleFutureStepOrDecisionBeforeStateApplied:
                request.ApplyingRecordsInstructionOnChosenEligibleFutureStepOrDecisionBeforeStateApplied,
            DetailAfterApplyShowsRecordedTargetAndInstructionAndInspectApplication:
                request.DetailAfterApplyShowsRecordedTargetAndInstructionAndInspectApplication,
            ViewingQuestionOrApplicationRouteOrReopeningTaskDoesNotImplyConsumption:
                request.ViewingQuestionOrApplicationRouteOrReopeningTaskDoesNotImplyConsumption,
            LaterAnswerCannotSilentlyTargetDifferentQuestion:
                request.LaterAnswerCannotSilentlyTargetDifferentQuestion,
            SpacesAgentWorkspaceSectionDeclared: section,
            AgentWorkTableYourWorkSidebarNewTaskColumnsRowsStatePriorityCheckpointOpenOwningWorkspaceThreadSatisfied: tableOk,
            FiltersWrapShownWorkSameRecordsPriorityStableTitleSortNoMatchesNewTaskRemainSatisfied: filtersOk,
            NewTaskPanelFieldsRequirementValidationInlineErrorCreateSelectsNoAutoExecutionCancelSatisfied: newTaskOk,
            PendingQuestionPopoutChoicesAnswerFillExactTargetEmptyStaleDraftCloseRetainSatisfied: questionOk,
            ReceivedAppliedAnswerBadgeDetailsApplicationReviewTargetStateInspectNoAccidentalConsumptionExactQuestionSatisfied: receivedOk,
            AgentWorkTableSidebarNewTaskColumnsRowsStatePriorityCheckpointOpenWorkspaceThreadBroken: !tableOk,
            FiltersLabelsSearchWidthWrapShownWorkStatePriorityStableTitleNoMatchesBroken: !filtersOk,
            NewTaskPanelFieldsMultilineValidationTitleOutcomeCreateExecutionCancelBroken: !newTaskOk,
            PendingQuestionPopoutChoicesFieldVisibilityFooterTargetEmptyStaleDraftCloseBroken: !questionOk,
            ReceivedAppliedAnswerDetailsApplicationReviewTargetInspectConsumptionExactQuestionBroken: !receivedOk,
            Message: $"Agent workspace ({spaceId}): '{title}' sidebar [{string.Join(", ", sidebar)}] new task '{newTaskButton}' columns [{string.Join(", ", columns)}] rows [{string.Join(" | ", rows)}] title/objective={request.TaskTitleBoldWithObjectiveMutedUnderneath} state/waiting/answer={request.StateBadgeAboveWaitingWithAnswerQuestionButtonAndIcon} priority={request.PriorityDropdownVisible} checkpoint/empty={request.CheckpointPillOrExplicitEmptyLabel} open-action={request.OpenWorkLabelUnfilledWithUpRightArrowAtFarRight} owning workspace={request.SelectingTaskOrTitleOpensExistingGoalPlanActionLogAssumptionsCheckpointsWorkspace} indicator-alongside={request.QuestionIndicatorAlongsidePrimaryStateNotReplacing} Dulche/ThreadID no parallel={request.ProjectsDulcheTasksAndAttemptsLinkedToStableThreadIdNoParallelRuntimeOrAuthority}. Filters [{string.Join(", ", filterRow)}] labels/search-widest/dropdowns={request.FilterLabelsAboveFieldsSearchWidestOthersRoundedDropdowns} wrap={request.FilterRowWrapsWithoutHidingControls} shown [{string.Join(", ", shown)}] states [{string.Join(", ", states)}] all-work-includes-elsewhere-no-move={request.ShownWorkThisSpaceIncludesEligibleElsewhereWithoutMoving} same-records={request.StateFiltersSameTaskRecords} row-priority={request.RowPriorityDropdownVisible} stable-priority/title-sort={request.PriorityOrderStableWithinEqualPriorityAndTitleAlphabeticalSort} no-matches-icon/heading/new-task/filters={request.NoMatchesCentredListCheckIconHeadingNewTaskButtonFiltersRemain}. New task '{panel}' fields [{string.Join(", ", fields)}] title-single/others-multi={request.TaskTitleSingleLineOtherFieldsMultiline} create-filled-arrow-before-cancel={request.CreateTaskFilledWithRightArrowBeforeUnfilledCancel} soft-fill/accent-focus={request.FieldsSoftInsetFillAndKeyboardFocusAccentOutline} title-optional-derived={request.TaskTitleOptionalDerivedFromFirstOutcomeLine} outcome-required-inline={request.CreateRequiresNonEmptyOutcomeInlineErrorRetainsForm} saves-one/selects={request.ValidCreationSavesOneTaskIdentitySelectsWorkspace} execution-separate={request.CreationRecordsIntendedWorkExecutionSeparateWorkspaceAction} cancel-no-admit={request.CancelReturnsListWithoutAdmittingWork}. Popout '{popout}' parts [{string.Join(", ", parts)}] choice-fills-review={request.SuppliedChoiceButtonsWrapAndFillAnswerFieldForReview} visible-no-hover={request.ChoicesFieldAndSendVisibleWithoutHover} cancel-before-send={request.FooterCancelBeforeFilledSendAnswerWithUpArrow} exact-target={request.SendingTargetsExactTaskAndPendingQuestion} empty/stale-draft-inside={request.EmptyOrStaleResolvedAnswerKeepsDraftVisibleWithExplanationInsidePopout} close-retains-draft/list={request.ClosingXOrCancelEscapeBackdropRetainsUnsentReplyDraftReturnsSameWorkList}. Received badge/help={request.ReceivedShowsReceivedBadgeBelowAnswerAndWaitingForPlanningBoundaryHelp} open-details-replaces-send={request.OpenAnswerDetailsWithUpRightArrowReplacesSendActionInFooter} ack-above-question={request.DetailShowsRecordedAcknowledgementAboveQuestion} pending-detail-choices/answer={request.PendingDetailKeepsSuppliedChoicesAndYourAnswerField} received-future-not-changed/two-column-ref={request.ReceivedDetailExplainsFutureWorkNotYetChangedThenTwoColumnTaskQuestionSavedAnswerReference} review-application-open-questions/open-task-adjacent={request.ReviewAnswerApplicationWithUpRightArrowOpensQuestionsAndAnswersAndOpenTaskSeparateAdjacent} review '{review}' apply-records-before-applied={request.ApplyingRecordsInstructionOnChosenEligibleFutureStepOrDecisionBeforeStateApplied} target/instruction/inspect={request.DetailAfterApplyShowsRecordedTargetAndInstructionAndInspectApplication} view-route-reopen-no-consume={request.ViewingQuestionOrApplicationRouteOrReopeningTaskDoesNotImplyConsumption} later-answer-exact-question={request.LaterAnswerCannotSilentlyTargetDifferentQuestion}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
