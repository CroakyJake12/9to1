namespace NineToOne.V10.Contracts;

/// <summary>No Assumptions Control detail and received/applied answer
/// lifecycle for ordinary owner-authorised tasks only. Without Autonomous the
/// clarification rule asks whenever a needed decision is uncertain, batches
/// related questions and keeps Received distinct from Applied. Received
/// answers expose eligible unfinished affected work, a resulting instruction
/// and Apply answer; applying retains the previous plan revision or creates a
/// linked task decision, replaces the form with the applied entry and rejects
/// stale answer revisions, completed evidence and deferred work. No offensive
/// workflow capability is exposed.</summary>
public sealed record NoAssumptionsPlanStepInput(
    string StepId,
    string Title,
    string State = "unfinished");

public sealed record NoAssumptionsTaskStartRequest(
    string TaskId,
    string Objective,
    string RequestedScope,
    IReadOnlyList<NoAssumptionsPlanStepInput> PlanSteps,
    bool AutonomousSelected = false,
    string? DetailedSpecification = null);

public sealed record NoAssumptionsQuestionRequest(
    string TaskId,
    string Decision,
    string DependentWork);

public sealed record NoAssumptionsAnswerRequest(
    string TaskId,
    string QuestionId,
    string Answer);

public sealed record NoAssumptionsApplyRequest(
    string TaskId,
    string QuestionId,
    int AnswerRevision,
    string AffectedWork,
    string ResultingInstruction);

public sealed record NoAssumptionsPlanStepView(
    string StepId,
    string Title,
    string State,
    int Revision,
    bool EligibleForApplication,
    string? ResultingInstruction);

public sealed record NoAssumptionsQuestionView(
    string QuestionId,
    string Decision,
    string DependentWork,
    string Status,
    string StatusBadge,
    string Answer,
    int AnswerRevision,
    bool AnswerRecordedAsReceived,
    bool ReceivedDistinctFromApplied,
    string SavedAnswerLabel,
    bool RetainedAnswerBelowSavedAnswer,
    bool StatusAboveAnswerField,
    bool AnswerFieldMultiline,
    bool AnswerFieldAboveSaveButton,
    string AnswerFieldLabel,
    string SaveAnswerLabel,
    bool ApplicationFormVisible,
    string AffectedWorkLabel,
    IReadOnlyList<string> AffectedWorkOptions,
    string SelectedAffectedWork,
    string ResultingInstructionLabel,
    string ResultingInstruction,
    string ApplyAnswerLabel,
    bool ApplyAnswerButtonVisible,
    bool AppliedEntryVisible,
    bool ApplicationFormReplacedByAppliedEntry,
    string AppliedAffectedWork,
    string AppliedInstruction,
    int? AppliedPreviousPlanRevision,
    string? LinkedTaskDecisionId,
    bool OriginalAnswerPreserved,
    bool FieldsBadgesAndButtonsVisibleWithoutHover,
    DateTimeOffset At,
    DateTimeOffset? AppliedAt);

public sealed record NoAssumptionsCheckpointView(
    string CheckpointId,
    DateTimeOffset SavedAt,
    string TaskState,
    string RequestedScope,
    int QuestionCount,
    int ReceivedCount,
    int AppliedCount,
    string Summary);

public sealed record NoAssumptionsControlView(
    string TaskId,
    string PrincipalId,
    string Objective,
    string RequestedScope,
    bool ScopeWithinOwnerAuthorisation,
    bool OrdinaryOwnerAuthorisedTask,
    bool OffensiveWorkflowsSupported,
    string TaskState,
    bool Stopped,
    bool AutonomousSelected,
    string Mode,
    string Icon,
    string IconLayout,
    string Description,
    string EnablementButtonLabel,
    bool EnablementButtonEmphasised,
    string ClarificationRule,
    string ClarificationRuleWithoutAutonomous,
    string CombinedAutonomousClarificationRule,
    bool ClarificationRuleInTintedStripBelowEnablement,
    bool ClarificationStripTinted,
    string ClarificationInfoIcon,
    string QuestionBatchLabel,
    string QuestionBatchIcon,
    bool QuestionBatchOutlinedSpeechBubble,
    string AssumptionsLabel,
    string AssumptionsIcon,
    bool AssumptionsOutlinedLightBulb,
    bool QuestionBatchLeftOfAssumptions,
    bool TwoButtonRow,
    bool ButtonsVisibleBelowRule,
    bool ButtonsVisibleWithoutHover,
    bool BackToTaskVisibleWithoutHover,
    string BackToTaskLabel,
    string BackToTaskIcon,
    string BackToTaskPosition,
    int PendingQuestions,
    int ReceivedQuestions,
    int AppliedQuestions,
    IReadOnlyList<NoAssumptionsQuestionView> Questions,
    IReadOnlyList<NoAssumptionsPlanStepView> PlanSteps,
    IReadOnlyList<NoAssumptionsCheckpointView> Checkpoints,
    string SaveCheckpointLabel,
    string StopTaskLabel,
    string Message,
    DateTimeOffset At);

public sealed record NoAssumptionsQuestionBatchView(
    string TaskId,
    string Mode,
    string BackToTaskLabel,
    string BackToTaskIcon,
    string BackToTaskPosition,
    bool BackToTaskVisibleWithoutHover,
    string CurrentRule,
    bool CurrentRuleInInformationStrip,
    bool InformationStripTinted,
    string InformationStripInfoIcon,
    int PendingCount,
    int ReceivedCount,
    int AppliedCount,
    IReadOnlyList<NoAssumptionsQuestionView> Questions,
    IReadOnlyList<NoAssumptionsPlanStepView> PlanSteps,
    bool StatusAboveAnswerField,
    bool AnswerFieldMultiline,
    bool AnswerFieldAboveSaveAnswerButton,
    string AnswerFieldLabel,
    string SaveAnswerLabel,
    string AffectedWorkLabel,
    string ResultingInstructionLabel,
    string ApplyAnswerLabel,
    bool FieldsBadgesAndButtonsVisibleWithoutHover,
    string Message,
    DateTimeOffset At);

public interface IDevelopmentNoAssumptionsControlService
{
    Task<NoAssumptionsControlView> StartAsync(NoAssumptionsTaskStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<NoAssumptionsControlView> OpenAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<NoAssumptionsQuestionBatchView> OpenQuestionBatchAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default);
    Task<NoAssumptionsQuestionBatchView> AddQuestionAsync(NoAssumptionsQuestionRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<NoAssumptionsQuestionBatchView> SaveAnswerAsync(NoAssumptionsAnswerRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<NoAssumptionsControlView> ResumeWorkAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default);
    Task<NoAssumptionsControlView> ApplyAnswerAsync(NoAssumptionsApplyRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<NoAssumptionsControlView> SaveCheckpointAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default);
    Task<NoAssumptionsControlView> StopTaskAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default);
}
