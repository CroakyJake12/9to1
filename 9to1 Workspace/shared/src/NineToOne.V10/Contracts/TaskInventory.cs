namespace NineToOne.V10.Contracts;

/// <summary>Management task inventory. Each row shows title, objective
/// summary, responsible agent, current state, execution location and latest
/// activity; search and state filters narrow the list without changing tasks.
/// Opening a row displays the same Spaces workbench with Goal, Plan,
/// questions, history, checkpoints and outputs; scheduled work also shows its
/// next check.</summary>
public sealed record TaskInventoryGoal(
    string GoalId,
    string Objective,
    IReadOnlyList<string> CompletionConditions,
    string State,
    string? Control = null);

public sealed record TaskInventoryPlanStep(
    string StepId,
    int Order,
    string Title,
    string State,
    IReadOnlyList<string> Dependencies,
    bool ActionAvailable,
    string? WaitingReason = null);

public sealed record TaskInventoryQuestion(
    string QuestionId,
    string Prompt,
    string State,
    string? Answer = null);

public sealed record TaskInventoryHistoryEntry(
    string EntryId,
    string Kind,
    string Summary,
    DateTimeOffset At);

public sealed record TaskInventoryCheckpoint(
    string CheckpointId,
    string Revision,
    string Summary,
    DateTimeOffset At);

public sealed record TaskInventoryOutput(
    string OutputId,
    string Title,
    string Kind,
    string Reference,
    string State,
    string? Version = null);

public sealed record TaskInventoryRegisterRequest(
    string TaskId,
    string Title,
    string ObjectiveSummary,
    string ResponsibleAgent,
    string CurrentState,
    string ExecutionLocation,
    string LatestActivity,
    TaskInventoryGoal Goal,
    IReadOnlyList<TaskInventoryPlanStep> PlanSteps,
    IReadOnlyList<TaskInventoryQuestion> Questions,
    IReadOnlyList<TaskInventoryHistoryEntry> History,
    IReadOnlyList<TaskInventoryCheckpoint> Checkpoints,
    IReadOnlyList<TaskInventoryOutput> Outputs,
    bool IsScheduledWork = false,
    string? NextCheck = null,
    string? WorkbenchId = null);

public sealed record TaskInventoryFilter(
    string? Search = null,
    string? State = null);

public sealed record TaskInventoryRowView(
    string TaskId,
    string PrincipalId,
    string Title,
    string ObjectiveSummary,
    string ResponsibleAgent,
    string CurrentState,
    string ExecutionLocation,
    string LatestActivity,
    bool IsScheduledWork,
    string? NextCheck,
    string WorkbenchId,
    DateTimeOffset UpdatedAt);

public sealed record TaskInventoryListView(
    string PrincipalId,
    IReadOnlyList<TaskInventoryRowView> Tasks,
    int TotalCount,
    int ReturnedCount,
    string? Search,
    string? StateFilter,
    string Message,
    DateTimeOffset At);

public sealed record TaskInventoryWorkbenchView(
    string TaskId,
    string PrincipalId,
    string Title,
    string ObjectiveSummary,
    string ResponsibleAgent,
    string CurrentState,
    string ExecutionLocation,
    string LatestActivity,
    bool IsScheduledWork,
    string? NextCheck,
    string WorkbenchId,
    string WorkbenchSurface,
    TaskInventoryGoal Goal,
    IReadOnlyList<TaskInventoryPlanStep> PlanSteps,
    IReadOnlyList<TaskInventoryQuestion> Questions,
    IReadOnlyList<TaskInventoryHistoryEntry> History,
    IReadOnlyList<TaskInventoryCheckpoint> Checkpoints,
    IReadOnlyList<TaskInventoryOutput> Outputs,
    string Message,
    DateTimeOffset At);

public interface ITaskInventoryService
{
    Task<TaskInventoryRowView> RegisterAsync(TaskInventoryRegisterRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<TaskInventoryListView> ListAsync(TaskInventoryFilter? filter, RequestContext ctx,
        CancellationToken ct = default);
    Task<TaskInventoryWorkbenchView> OpenAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default);
}
