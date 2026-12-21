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

public sealed record RepeatSettingsRequest(
    string WorkId,
    string MonitoringTarget,
    int IntervalMinutes,
    string ConditionalWork);

public sealed record RepeatCheckView(
    string CheckId,
    string ObservedResult,
    string ApplicableAction,
    DateTimeOffset At,
    bool BesideShortRule,
    string TimeStyle);

public sealed record RepeatDetailView(
    string WorkId,
    string Mode,
    string Icon,
    string IconLayout,
    string MonitoringTarget,
    string IntervalLabel,
    int IntervalMinutes,
    string ConditionalWork,
    bool InputsStackedAboveSave,
    string SaveRepeatSettingsLabel,
    bool SaveBelowConditionalWork,
    string StartScheduleLabel,
    string StartScheduleIcon,
    bool StartScheduleHasPlayTriangle,
    string CheckNowLabel,
    string StopScheduleLabel,
    bool ActionRowBelowForm,
    bool StartScheduleBeforeCheckNowAndStop,
    bool CheckNowBeforeStopSchedule,
    bool StopScheduleBesideCheckNow,
    bool StopScheduleNoHiddenMenu,
    bool InputsAndActionsVisibleWhileSelected,
    bool UsesRegisteredScheduler,
    bool UsesSharedRecoveryAuthority,
    bool CheckReceiptIsNotGoalCompletion,
    bool GoalCompleted,
    string ScheduleState,
    bool Sleeping,
    string? NextCheck,
    string? LastCheckAt,
    bool ScheduleStateAndNextCheckBelowActions,
    string? LastObservedResult,
    IReadOnlyList<RepeatCheckView> RecentChecks,
    bool RecentChecksBelowStateLine,
    bool RecentChecksLatestFirst,
    bool RecentCheckBesideShortRule,
    bool RecentCheckTimeBelowSmallerMuted,
    string Message,
    DateTimeOffset At);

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
    Task<RepeatDetailView> OpenRepeatDetailAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<RepeatDetailView> SaveRepeatSettingsAsync(RepeatSettingsRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<RepeatDetailView> StartRepeatScheduleAsync(string workId, RequestContext ctx,
        CancellationToken ct = default);
    Task<RepeatDetailView> CheckRepeatNowAsync(string workId, string observedResult, string? applicableAction,
        RequestContext ctx, CancellationToken ct = default);
    Task<RepeatDetailView> StopRepeatScheduleAsync(string workId, RequestContext ctx,
        CancellationToken ct = default);
}
