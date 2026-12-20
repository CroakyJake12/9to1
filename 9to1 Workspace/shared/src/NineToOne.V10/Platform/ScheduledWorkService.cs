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
        public List<ScheduledWorkCheckResult> Results { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAt { get; set; }
    }
}
