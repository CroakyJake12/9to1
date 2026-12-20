namespace NineToOne.V10.Contracts;

/// <summary>Scheduled work management. A schedule or Repeat rule opens a
/// management record showing objective, trigger or interval, timezone,
/// execution location, next check and last outcome. Pause prevents new checks,
/// Resume restores eligible scheduling and Stop cancels future checks while
/// retaining previous results. A configured but unregistered schedule remains
/// visibly inactive until the scheduler acknowledges it.</summary>
public sealed record ScheduledWorkRegisterRequest(
    string WorkId,
    string Objective,
    string TriggerKind,
    string TriggerOrInterval,
    string Timezone,
    string ExecutionLocation,
    string NextCheck,
    string SchedulingState = "configured");

public sealed record ScheduledWorkCheckResult(
    string CheckId,
    string Outcome,
    string? Detail,
    DateTimeOffset At);

public sealed record ScheduledWorkManagementView(
    string WorkId,
    string PrincipalId,
    string Objective,
    string TriggerKind,
    string TriggerOrInterval,
    string Timezone,
    string ExecutionLocation,
    string? NextCheck,
    string? LastOutcome,
    string State,
    bool IsActive,
    bool SchedulerAcknowledged,
    bool PreventsNewChecks,
    bool CancelsFutureChecks,
    IReadOnlyList<ScheduledWorkCheckResult> Results,
    string Message,
    DateTimeOffset UpdatedAt);

public interface IScheduledWorkService
{
    Task<ScheduledWorkManagementView> RegisterAsync(ScheduledWorkRegisterRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ScheduledWorkManagementView> OpenAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<ScheduledWorkManagementView> AcknowledgeAsync(string workId, RequestContext ctx,
        CancellationToken ct = default);
    Task<ScheduledWorkManagementView> PauseAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<ScheduledWorkManagementView> ResumeAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<ScheduledWorkManagementView> StopAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<ScheduledWorkManagementView> RecordCheckAsync(string workId, string checkId, string outcome,
        string? detail, string? nextCheck, RequestContext ctx, CancellationToken ct = default);
}
