using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Canonical scheduled-work management record with configured versus
/// scheduler-acknowledged state, pause/resume/stop, retained results and
/// next-check outcomes.</summary>
public sealed class ScheduledWorkService : IScheduledWorkService
{
    private static readonly string[] TriggerKinds = ["schedule", "repeat"];
    private static readonly string[] RegistrationStates = ["configured", "registered"];

    private readonly JsonState<ScheduledWorkStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ScheduledWorkService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<ScheduledWorkStore>(rootDirectory, "platform.scheduled-work");
        _audit = audit;
    }

    public async Task<ScheduledWorkManagementView> RegisterAsync(ScheduledWorkRegisterRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkId) ||
            string.IsNullOrWhiteSpace(request.Objective) || string.IsNullOrWhiteSpace(request.TriggerKind) ||
            string.IsNullOrWhiteSpace(request.TriggerOrInterval) || string.IsNullOrWhiteSpace(request.Timezone) ||
            string.IsNullOrWhiteSpace(request.ExecutionLocation) || string.IsNullOrWhiteSpace(request.NextCheck))
        {
            throw V10Guard.Validation("scheduled-work.registration_invalid", "F-PLAT",
                "Scheduled work requires identity, objective, trigger or interval, timezone, execution location and next check.");
        }

        var triggerKind = NormalizeChoice(request.TriggerKind, TriggerKinds, "scheduled-work.trigger_kind_invalid",
            "Scheduled work trigger must be a schedule or Repeat rule.");
        ValidateTimezone(request.Timezone);
        var registrationState = string.IsNullOrWhiteSpace(request.SchedulingState)
            ? "configured"
            : NormalizeChoice(request.SchedulingState, RegistrationStates, "scheduled-work.state_invalid",
                "Scheduled work initial state must be configured or registered.");
        var workId = request.WorkId.Trim();
        StoredSchedule? stored = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            stored = await _state.MutateAsync(persisted =>
            {
                if (persisted.Schedules.ContainsKey(workId))
                {
                    throw V10Guard.Conflict("scheduled-work.exists", "F-PLAT",
                        "Scheduled work with this identity already exists.", ctx.TraceId);
                }

                var acknowledged = registrationState == "registered";
                var created = new StoredSchedule
                {
                    WorkId = workId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    Objective = request.Objective.Trim(),
                    TriggerKind = triggerKind,
                    TriggerOrInterval = request.TriggerOrInterval.Trim(),
                    Timezone = request.Timezone.Trim(),
                    ExecutionLocation = request.ExecutionLocation.Trim(),
                    NextCheck = request.NextCheck.Trim(),
                    State = acknowledged ? "active" : "configured-inactive",
                    SchedulerAcknowledged = acknowledged,
                    Message = acknowledged
                        ? "Scheduled work is registered and active after scheduler acknowledgement."
                        : "Configured schedule remains visibly inactive until the scheduler acknowledges it.",
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                persisted.Schedules[workId] = created;
                return created;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("scheduled_work.registered", ctx, stored!, stored!.State, ct).ConfigureAwait(false);
        return ToView(stored!);
    }

    public async Task<ScheduledWorkManagementView> OpenAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        return ToView(await ReadOwnedAsync(workId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<ScheduledWorkManagementView> AcknowledgeAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await MutateOwnedAsync(workId.Trim(), ctx, current =>
        {
            if (current.SchedulerAcknowledged)
            {
                return current;
            }

            if (current.State == "stopped")
            {
                throw V10Guard.Conflict("scheduled-work.stopped", "F-PLAT",
                    "A stopped schedule cannot be acknowledged; future checks remain cancelled.", ctx.TraceId);
            }

            current.SchedulerAcknowledged = true;
            current.State = "active";
            current.Message = "Scheduler acknowledged the configured schedule; eligible checks may now run.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("scheduled_work.acknowledged", ctx, updated, updated.State, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<ScheduledWorkManagementView> PauseAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await MutateOwnedAsync(workId.Trim(), ctx, current =>
        {
            if (current.State == "stopped")
            {
                throw V10Guard.Conflict("scheduled-work.stopped", "F-PLAT",
                    "A stopped schedule cannot be paused.", ctx.TraceId);
            }

            if (current.State == "configured-inactive")
            {
                throw V10Guard.Conflict("scheduled-work.not_registered", "F-PLAT",
                    "A configured schedule must be acknowledged by the scheduler before pause.", ctx.TraceId);
            }

            current.State = "paused";
            current.Message = "Paused; no new check will start until Resume restores eligible scheduling.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("scheduled_work.paused", ctx, updated, updated.State, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<ScheduledWorkManagementView> ResumeAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await MutateOwnedAsync(workId.Trim(), ctx, current =>
        {
            if (current.State == "stopped")
            {
                throw V10Guard.Conflict("scheduled-work.stopped", "F-PLAT",
                    "A stopped schedule cannot be resumed; previous results remain retained.", ctx.TraceId);
            }

            if (current.State == "configured-inactive")
            {
                throw V10Guard.Conflict("scheduled-work.not_registered", "F-PLAT",
                    "A configured schedule must be acknowledged by the scheduler before it can run.", ctx.TraceId);
            }

            if (current.State == "paused")
            {
                current.State = "active";
                current.Message = "Resumed; eligible scheduling is restored and previous results remain retained.";
                current.UpdatedAt = DateTimeOffset.UtcNow;
            }

            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("scheduled_work.resumed", ctx, updated, updated.State, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<ScheduledWorkManagementView> StopAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await MutateOwnedAsync(workId.Trim(), ctx, current =>
        {
            if (current.State == "stopped")
            {
                return current;
            }

            current.State = "stopped";
            current.NextCheck = null;
            current.Message = "Stopped; future checks are cancelled while previous results remain retained.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("scheduled_work.stopped", ctx, updated, updated.State, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<ScheduledWorkManagementView> RecordCheckAsync(string workId, string checkId, string outcome,
        string? detail, string? nextCheck, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        V10Guard.Required(checkId, nameof(checkId));
        V10Guard.Required(outcome, nameof(outcome));
        var updated = await MutateOwnedAsync(workId.Trim(), ctx, current =>
        {
            if (current.State == "configured-inactive" || !current.SchedulerAcknowledged)
            {
                throw V10Guard.Conflict("scheduled-work.not_registered", "F-PLAT",
                    "A configured schedule remains inactive and cannot run checks until the scheduler acknowledges it.", ctx.TraceId);
            }

            if (current.State == "paused")
            {
                throw V10Guard.Conflict("scheduled-work.paused", "F-PLAT",
                    "Paused scheduled work prevents new checks until Resume restores eligible scheduling.", ctx.TraceId);
            }

            if (current.State == "stopped")
            {
                throw V10Guard.Conflict("scheduled-work.stopped", "F-PLAT",
                    "Stopped scheduled work cancels future checks; previous results remain retained.", ctx.TraceId);
            }

            if (current.Results.Any(result => string.Equals(result.CheckId, checkId.Trim(), StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("scheduled-work.check_exists", "F-PLAT",
                    "A scheduled-work check with this identity already exists.", ctx.TraceId);
            }

            var result = new ScheduledWorkCheckResult(checkId.Trim(), outcome.Trim(), detail?.Trim(),
                DateTimeOffset.UtcNow);
            current.Results.Add(result);
            current.LastOutcome = outcome.Trim();
            if (!string.IsNullOrWhiteSpace(nextCheck))
                current.NextCheck = nextCheck.Trim();
            current.Message =
                $"Check {checkId.Trim()} recorded with last outcome {outcome.Trim()}; previous results remain retained.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("scheduled_work.check_recorded", ctx, updated, outcome.Trim(), ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<RepeatDetailView> OpenRepeatDetailAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        return ToRepeatView(await ReadOwnedAsync(workId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<RepeatDetailView> SaveRepeatSettingsAsync(RepeatSettingsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkId) ||
            string.IsNullOrWhiteSpace(request.MonitoringTarget) || request.IntervalMinutes <= 0 ||
            string.IsNullOrWhiteSpace(request.ConditionalWork))
        {
            throw V10Guard.Validation("scheduled-work.repeat_settings_invalid", "F-PLAT",
                "Repeat requires a monitoring target, a positive check interval in minutes and the work to perform when the condition is met.");
        }

        var updated = await MutateOwnedAsync(request.WorkId.Trim(), ctx, current =>
        {
            current.MonitoringTarget = request.MonitoringTarget.Trim();
            current.IntervalMinutes = request.IntervalMinutes;
            current.ConditionalWork = request.ConditionalWork.Trim();
            current.TriggerKind = "repeat";
            current.TriggerOrInterval = $"{request.IntervalMinutes} minutes";
            current.RepeatSaved = true;
            current.Message = $"Saved Repeat settings: monitor '{current.MonitoringTarget}' every {current.IntervalMinutes} minute(s) and perform '{current.ConditionalWork}' when the condition is met. Start schedule records the next check.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("scheduled_work.repeat_settings_saved", ctx, updated, "repeat", ct).ConfigureAwait(false);
        return ToRepeatView(updated);
    }

    public async Task<RepeatDetailView> StartRepeatScheduleAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await MutateOwnedAsync(workId.Trim(), ctx, current =>
        {
            if (current.State == "stopped")
            {
                throw V10Guard.Conflict("scheduled-work.stopped", "F-PLAT",
                    "A stopped Repeat schedule cannot be started; previous checks remain retained.", ctx.TraceId);
            }

            if (!current.RepeatSaved || current.IntervalMinutes <= 0)
            {
                throw V10Guard.Validation("scheduled-work.repeat_settings_invalid", "F-PLAT",
                    "Save Repeat settings with a positive interval before starting the schedule.");
            }

            var now = DateTimeOffset.UtcNow;
            current.SchedulerAcknowledged = true;
            current.State = "active";
            current.NextCheck = now.AddMinutes(current.IntervalMinutes).ToString("O");
            current.RepeatSleeping = true;
            current.Message = $"Start schedule recorded the next check at {current.NextCheck}; Repeat sleeps until the next scheduled check through the registered scheduler and shared recovery authority.";
            current.UpdatedAt = now;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("scheduled_work.repeat_started", ctx, updated, "active", ct).ConfigureAwait(false);
        return ToRepeatView(updated);
    }

    public async Task<RepeatDetailView> CheckRepeatNowAsync(string workId, string observedResult,
        string? applicableAction, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        V10Guard.Required(observedResult, nameof(observedResult));
        var updated = await MutateOwnedAsync(workId.Trim(), ctx, current =>
        {
            if (current.State == "stopped")
            {
                throw V10Guard.Conflict("scheduled-work.stopped", "F-PLAT",
                    "Stopped Repeat schedule cancels future checks while previous checks remain retained.", ctx.TraceId);
            }

            if (!current.SchedulerAcknowledged || !current.RepeatSaved || current.IntervalMinutes <= 0)
            {
                throw V10Guard.Conflict("scheduled-work.not_registered", "F-PLAT",
                    "Repeat must be saved and started through the registered scheduler before Check now can run.", ctx.TraceId);
            }

            var now = DateTimeOffset.UtcNow;
            var action = string.IsNullOrWhiteSpace(applicableAction) ? "No action required" : applicableAction.Trim();
            current.RepeatChecks.Add(new StoredRepeatCheck
            {
                CheckId = $"repeat-check-{Guid.NewGuid():N}",
                ObservedResult = observedResult.Trim(),
                ApplicableAction = action,
                At = now
            });
            current.LastOutcome = observedResult.Trim();
            current.LastCheckAt = now.ToString("O");
            current.NextCheck = now.AddMinutes(current.IntervalMinutes).ToString("O");
            current.RepeatSleeping = true;
            current.Message = $"Check now recorded observed result '{observedResult.Trim()}' with action '{action}' at {current.LastCheckAt}; sleeping until the next scheduled check at {current.NextCheck}. A check receipt is not Goal completion.";
            current.UpdatedAt = now;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("scheduled_work.repeat_checked", ctx, updated, observedResult.Trim(), ct).ConfigureAwait(false);
        return ToRepeatView(updated);
    }

    public async Task<RepeatDetailView> StopRepeatScheduleAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await MutateOwnedAsync(workId.Trim(), ctx, current =>
        {
            current.State = "stopped";
            current.NextCheck = null;
            current.RepeatSleeping = false;
            current.Message = "Stop schedule prevents later checks while retaining previous check history and observed results; completed checks are not Goal completion.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("scheduled_work.repeat_stopped", ctx, updated, "stopped", ct).ConfigureAwait(false);
        return ToRepeatView(updated);
    }

    private static RepeatDetailView ToRepeatView(StoredSchedule current)
    {
        var checks = current.RepeatChecks.OrderByDescending(item => item.At)
            .ThenByDescending(item => item.CheckId, StringComparer.Ordinal)
            .Select(item => new RepeatCheckView(item.CheckId, item.ObservedResult, item.ApplicableAction,
                item.At, BesideShortRule: true, TimeStyle: "smaller muted")).ToArray();
        var state = current.State switch
        {
            "active" => "Active",
            "paused" => "Paused",
            "stopped" => "Stopped",
            _ => "Configured inactive"
        };
        var sleeping = current.RepeatSleeping && current.State == "active";
        var interval = current.IntervalMinutes > 0 ? $"{current.IntervalMinutes} minute(s)" : "Not configured";
        var message = current.State == "stopped"
            ? "Repeat schedule is stopped; no later checks will run and prior checks remain in vertical history. Stop schedule prevents later checks while retaining history; completed checks are not Goal completion."
            : current.RepeatSaved && current.SchedulerAcknowledged
                ? $"Repeat monitors '{current.MonitoringTarget}' every {interval} and performs '{current.ConditionalWork}' when the condition is met. Start schedule recorded the next check through the registered scheduler and shared recovery authority. {state} with next check {current.NextCheck ?? "None"}; {(sleeping ? "Sleeping until the next scheduled check." : "Not sleeping.")} Recent checks appear latest first beside a short rule with time below in smaller muted text. A check receipt is not Goal completion."
                : current.RepeatSaved
                    ? $"Saved Repeat settings: monitor '{current.MonitoringTarget}' every {interval} and perform '{current.ConditionalWork}' when the condition is met. Start schedule records the next check through the registered scheduler and shared recovery authority."
                    : "Repeat detail is open; Save Repeat settings retains the monitoring target, positive interval in minutes and conditional work with the task. Start schedule records the next check.";
        return new(
            current.WorkId,
            "Repeat",
            "repeat",
            "two bent arrows forming a rectangular loop",
            current.MonitoringTarget,
            interval,
            current.IntervalMinutes,
            current.ConditionalWork,
            InputsStackedAboveSave: true,
            SaveRepeatSettingsLabel: "Save Repeat settings",
            SaveBelowConditionalWork: true,
            StartScheduleLabel: "Start schedule",
            StartScheduleIcon: "play",
            StartScheduleHasPlayTriangle: true,
            CheckNowLabel: "Check now",
            StopScheduleLabel: "Stop schedule",
            ActionRowBelowForm: true,
            StartScheduleBeforeCheckNowAndStop: true,
            CheckNowBeforeStopSchedule: true,
            StopScheduleBesideCheckNow: true,
            StopScheduleNoHiddenMenu: true,
            InputsAndActionsVisibleWhileSelected: true,
            UsesRegisteredScheduler: true,
            UsesSharedRecoveryAuthority: true,
            CheckReceiptIsNotGoalCompletion: true,
            GoalCompleted: false,
            state,
            sleeping,
            current.NextCheck,
            current.LastCheckAt,
            ScheduleStateAndNextCheckBelowActions: true,
            current.LastOutcome,
            checks,
            RecentChecksBelowStateLine: true,
            RecentChecksLatestFirst: true,
            RecentCheckBesideShortRule: true,
            RecentCheckTimeBelowSmallerMuted: true,
            message,
            current.UpdatedAt);
    }

    private static string NormalizeChoice(string? value, string[] allowed, string code, string message)
    {
        var match = allowed.FirstOrDefault(item =>
            string.Equals(item, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation(code, "F-PLAT", message);
        }

        return match;
    }

    private static void ValidateTimezone(string? timezone)
    {
        if (string.IsNullOrWhiteSpace(timezone))
        {
            throw V10Guard.Validation("scheduled-work.timezone_invalid", "F-PLAT",
                "Scheduled work requires an available IANA timezone.");
        }

        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(timezone.Trim());
        }
        catch (TimeZoneNotFoundException)
        {
            throw V10Guard.Validation("scheduled-work.timezone_invalid", "F-PLAT",
                "Scheduled work requires an available IANA timezone.");
        }
        catch (InvalidTimeZoneException)
        {
            throw V10Guard.Validation("scheduled-work.timezone_invalid", "F-PLAT",
                "Scheduled work requires an available IANA timezone.");
        }
    }

    private static ScheduledWorkManagementView ToView(StoredSchedule current)
    {
        var active = current.State == "active";
        var configured = current.State == "configured-inactive";
        return new(
            current.WorkId,
            current.PrincipalId,
            current.Objective,
            current.TriggerKind,
            current.TriggerOrInterval,
            current.Timezone,
            current.ExecutionLocation,
            current.NextCheck,
            current.LastOutcome,
            current.State,
            active,
            current.SchedulerAcknowledged,
            configured || current.State == "paused" || current.State == "stopped",
            current.State == "stopped",
            current.Results.ToArray(),
            current.Message,
            current.UpdatedAt);
    }

    private async Task<StoredSchedule> ReadOwnedAsync(string workId, RequestContext ctx, CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Schedules.TryGetValue(workId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null || !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("scheduled-work.not_found", "F-PLAT",
                "The scheduled work does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredSchedule> MutateOwnedAsync(string workId, RequestContext ctx,
        Func<StoredSchedule, StoredSchedule> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Schedules.TryGetValue(workId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("scheduled-work.not_found", "F-PLAT",
                        "The scheduled work does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Schedules[workId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredSchedule schedule, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(schedule.WorkId, schedule.PrincipalId, "scheduled.work"),
                schedule.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class ScheduledWorkStore
    {
        public Dictionary<string, StoredSchedule> Schedules { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredSchedule
    {
        public string WorkId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Objective { get; set; } = string.Empty;
        public string TriggerKind { get; set; } = string.Empty;
        public string TriggerOrInterval { get; set; } = string.Empty;
        public string Timezone { get; set; } = string.Empty;
        public string ExecutionLocation { get; set; } = string.Empty;
        public string? NextCheck { get; set; }
        public string? LastOutcome { get; set; }
        public string State { get; set; } = "configured-inactive";
        public bool SchedulerAcknowledged { get; set; }
        public string MonitoringTarget { get; set; } = string.Empty;
        public int IntervalMinutes { get; set; }
        public string ConditionalWork { get; set; } = string.Empty;
        public bool RepeatSaved { get; set; }
        public bool RepeatSleeping { get; set; }
        public string? LastCheckAt { get; set; }
        public List<StoredRepeatCheck> RepeatChecks { get; set; } = [];
        public List<ScheduledWorkCheckResult> Results { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class StoredRepeatCheck
    {
        public string CheckId { get; set; } = string.Empty;
        public string ObservedResult { get; set; } = string.Empty;
        public string ApplicableAction { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
