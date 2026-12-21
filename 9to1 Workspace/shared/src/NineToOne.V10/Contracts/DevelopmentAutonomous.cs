namespace NineToOne.V10.Contracts;

/// <summary>Autonomous Control detail and open question batch for ordinary
/// owner-authorised tasks only. Autonomous works independently, follows clear
/// instructions, asks when necessary while continuing other independent
/// authorised work and waits only on dependent work. The detail shows the
/// effective rule in a tinted circled-info strip below enablement, a separate
/// routine-assumption warning when No Assumptions is not selected, and
/// Question batch/Assumptions buttons. Questions retain saved answers with the
/// task; task lifecycle supports scoped checkpoints and stopping. No offensive
/// workflow capability is exposed.</summary>
public sealed record AutonomousTaskStartRequest(
    string TaskId,
    string Objective,
    string RequestedScope,
    bool NoAssumptionsSelected = false,
    string? DetailedSpecification = null);

public sealed record AutonomousSelectionRequest(
    string TaskId,
    bool NoAssumptionsSelected);

public sealed record AutonomousQuestionRequest(
    string TaskId,
    string DecisionText,
    string WaitingWork);

public sealed record AutonomousAnswerRequest(
    string TaskId,
    string QuestionId,
    string Answer);

public sealed record AutonomousQuestionView(
    string QuestionId,
    string DecisionText,
    string WaitingWork,
    string Status,
    string StatusBadge,
    string Answer,
    bool AnswerSaved,
    bool SettledInstructionRetainedWithTask,
    bool StatusAboveAnswerField,
    bool AnswerFieldAboveSaveAnswerButton,
    string AnswerFieldLabel,
    string SaveAnswerLabel,
    DateTimeOffset At);

public sealed record AutonomousCheckpointView(
    string CheckpointId,
    DateTimeOffset SavedAt,
    string TaskState,
    string RequestedScope,
    int QuestionCount,
    int AnsweredCount,
    string Summary);

public sealed record AutonomousControlView(
    string TaskId,
    string PrincipalId,
    string Objective,
    string RequestedScope,
    bool ScopeWithinOwnerAuthorisation,
    bool OrdinaryOwnerAuthorisedTask,
    bool OffensiveWorkflowsSupported,
    string TaskState,
    bool Stopped,
    bool NoAssumptionsSelected,
    string Mode,
    string Icon,
    string IconLayout,
    string Description,
    string EnablementButtonLabel,
    bool EnablementButtonEmphasised,
    string DecisionRule,
    string AutonomousAloneDecisionRule,
    string CombinedNoAssumptionsDecisionRule,
    bool DecisionRuleInTintedStripBelowEnablement,
    bool DecisionRuleStripTinted,
    string DecisionRuleInfoIcon,
    bool RoutineAssumptionWarningVisible,
    string RoutineAssumptionWarning,
    bool RoutineAssumptionWarningSeparateParagraphBelowStrip,
    string QuestionBatchLabel,
    string QuestionBatchIcon,
    bool QuestionBatchOutlinedSpeechBubble,
    string AssumptionsLabel,
    string AssumptionsIcon,
    bool AssumptionsOutlinedLightBulb,
    bool QuestionBatchLeftOfAssumptions,
    bool TwoButtonRow,
    bool ButtonsVisibleBelowRuleAndWarning,
    bool ButtonsVisibleWithoutHover,
    bool BackToTaskVisibleWithoutHover,
    string BackToTaskLabel,
    string BackToTaskIcon,
    string BackToTaskPosition,
    int PendingQuestions,
    int AnsweredQuestions,
    IReadOnlyList<AutonomousQuestionView> Questions,
    IReadOnlyList<AutonomousCheckpointView> Checkpoints,
    string SaveCheckpointLabel,
    string StopTaskLabel,
    string Message,
    DateTimeOffset At);

public sealed record AutonomousQuestionsView(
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
    int AnsweredCount,
    string PendingAndAnsweredCardLabel,
    bool PendingAndAnsweredCardShownAboveAdd,
    IReadOnlyList<AutonomousQuestionView> Questions,
    string AddToQuestionBatchLabel,
    string AddToQuestionBatchIcon,
    bool AddQuestionFieldsAboveAction,
    string DecisionTextLabel,
    string WaitingWorkLabel,
    bool StatusAboveAnswerField,
    bool AnswerFieldAboveSaveAnswerButton,
    string Message,
    DateTimeOffset At);

public interface IDevelopmentAutonomousControlService
{
    Task<AutonomousControlView> StartAsync(AutonomousTaskStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<AutonomousControlView> OpenAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<AutonomousControlView> SetNoAssumptionsSelectionAsync(AutonomousSelectionRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<AutonomousControlView> SaveCheckpointAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default);
    Task<AutonomousControlView> StopTaskAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default);
    Task<AutonomousQuestionsView> OpenQuestionsAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default);
    Task<AutonomousQuestionsView> AddQuestionAsync(AutonomousQuestionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<AutonomousQuestionsView> SaveAnswerAsync(AutonomousAnswerRequest request, RequestContext ctx,
        CancellationToken ct = default);
}
