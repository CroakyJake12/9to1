using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Inspect/control task state, checkpoints, unfinished work, child
/// work, recurring checks, Goal blocker review, config changes and revoked
/// access through already-open workers.</summary>
public sealed class TaskWorkControlService : ITaskWorkControlService
{
    private static readonly string[] States =
        ["blocked", "failed", "recovering", "running", "paused", "stopped", "goal-stopped-blocker", "completed"];

    private readonly JsonState<TaskWorkControlStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TaskWorkControlService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<TaskWorkControlStore>(rootDirectory, "intel.task-work-control");
        _audit = audit;
    }

    public async Task<TaskWorkInspectView> OpenAsync(WorkTaskOpenRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.State, nameof(request.State));
        V10Guard.Required(request.Reason, nameof(request.Reason));
        V10Guard.NotNull(request.UnfinishedWork, nameof(request.UnfinishedWork));
        if (!States.Contains(request.State, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("work.state_invalid", "F-INTEL",
                "Task work state must be blocked, failed, recovering, running, paused, stopped, goal-stopped-blocker or completed.");
        }

        var task = new StoredTask
        {
            TaskId = request.TaskId,
            PrincipalId = ctx.Principal.PrincipalId,
            State = request.State,
            Reason = request.Reason.Trim(),
            Control = request.Control,
            CheckpointId = request.CheckpointId,
            CheckpointRevision = request.CheckpointRevision,
            CheckpointSummary = request.CheckpointSummary,
            CheckpointAt = request.CheckpointAt,
            UnfinishedWork = request.UnfinishedWork.Distinct(StringComparer.Ordinal).ToArray(),
            ChildWork = (request.ChildWork ?? []).Distinct(StringComparer.Ordinal).ToArray(),
            RecurringChecks = (request.RecurringChecks ?? []).Distinct(StringComparer.Ordinal).ToArray(),
            OpenWorkers = (request.OpenWorkers ?? []).Select(worker => new StoredWorker
            {
                WorkerId = worker.WorkerId,
                ConnectionConfig = worker.ConnectionConfig,
                ModelRoute = worker.ModelRoute,
                Permissions = worker.Permissions.Distinct(StringComparer.Ordinal).ToArray()
            }).ToList(),
            ConnectionConfig = request.OpenWorkers?.FirstOrDefault()?.ConnectionConfig ?? "default",
            ModelRoute = request.OpenWorkers?.FirstOrDefault()?.ModelRoute ?? "default",
            Permissions = request.OpenWorkers?.FirstOrDefault()?.Permissions.Distinct(StringComparer.Ordinal).ToArray() ?? [],
            At = DateTimeOffset.UtcNow
        };
        task.AgentReview = task.State == "goal-stopped-blocker" && task.Control == "Goal"
            ? new StoredReview
            {
                ReviewId = "blocker-review-" + task.TaskId,
                State = "pending",
                At = DateTimeOffset.UtcNow
            }
            : null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Tasks.ContainsKey(task.TaskId))
                {
                    throw V10Guard.Conflict("work.exists", "F-INTEL",
                        "A task work record with this identity already exists.", ctx.TraceId);
                }

                persisted.Tasks[task.TaskId] = task;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("work.task_opened", ctx, task, task.State, ct).ConfigureAwait(false);
        return ToView(task);
    }

    public async Task<TaskWorkInspectView> InspectAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        return ToView(await ReadOwnedAsync(taskId, ctx, ct).ConfigureAwait(false));
    }

    public Task<WorkControlResult> PauseAsync(string taskId, RequestContext ctx, CancellationToken ct = default) =>
        ControlAsync(taskId, "pause", ctx, ct);

    public Task<WorkControlResult> StopAsync(string taskId, RequestContext ctx, CancellationToken ct = default) =>
        ControlAsync(taskId, "stop", ctx, ct);

    public Task<WorkControlResult> ResumeAsync(string taskId, RequestContext ctx, CancellationToken ct = default) =>
        ControlAsync(taskId, "resume", ctx, ct);

    public async Task<WorkConfigChangeResult> ChangeConfigurationAsync(string taskId,
        WorkConfigChangeRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ChangeId, nameof(request.ChangeId));
        if (request.ConnectionConfig is null && request.ModelRoute is null &&
            request.Permissions is null && request.RevokedPermissions is null)
        {
            throw V10Guard.Validation("work.config_change_empty", "F-INTEL",
                "A configuration change must identify a connection, model route or permissions change.");
        }

        var task = await MutateOwnedAsync(taskId, ctx, current =>
        {
            if (request.ConnectionConfig is not null)
            {
                current.ConnectionConfig = request.ConnectionConfig;
            }

            if (request.ModelRoute is not null)
            {
                current.ModelRoute = request.ModelRoute;
            }

            if (request.Permissions is not null)
            {
                current.Permissions = request.Permissions.Distinct(StringComparer.Ordinal).ToArray();
            }

            var revoked = (request.RevokedPermissions ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            current.RevokedPermissions = current.RevokedPermissions
                .Concat(revoked).Distinct(StringComparer.Ordinal).ToArray();
            current.Permissions = current.Permissions
                .Where(item => !current.RevokedPermissions.Contains(item, StringComparer.Ordinal)).ToArray();
            foreach (var worker in current.OpenWorkers)
            {
                worker.ConnectionConfig = current.ConnectionConfig;
                worker.ModelRoute = current.ModelRoute;
                worker.Permissions = current.Permissions
                    .Where(item => !current.RevokedPermissions.Contains(item, StringComparer.Ordinal)).ToArray();
            }

            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var view = ToView(task);
        var affected = AffectedWork(task);
        var revokedStillAvailable = view.RevokedAccessAvailableToOpenWorker;
        await AuditAsync("work.configuration_changed", ctx, task, request.ChangeId, ct).ConfigureAwait(false);
        return new WorkConfigChangeResult(
            task.TaskId,
            request.ChangeId,
            affected,
            ConfigurationUpdated: true,
            task.ConnectionConfig,
            task.ModelRoute,
            task.Permissions,
            task.RevokedPermissions,
            view.OpenWorkers,
            revokedStillAvailable,
            view,
            revokedStillAvailable
                ? "Revoked access remains available to an open worker; effective configuration requires correction."
                : "Connection, model route and permission changes updated effective configuration and identified affected work; revoked access is no longer available through open workers.",
            DateTimeOffset.UtcNow);
    }

    public async Task<TaskAgentReviewResult> RecordAgentReviewAsync(string taskId, string reviewerAgentId,
        bool confirmsGenuineBlocker, string summary, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(reviewerAgentId, nameof(reviewerAgentId));
        V10Guard.Required(summary, nameof(summary));
        var task = await MutateOwnedAsync(taskId, ctx, current =>
        {
            if (current.State != "goal-stopped-blocker" || current.Control != "Goal" ||
                current.AgentReview is null)
            {
                throw V10Guard.Conflict("work.no_blocker_review", "F-INTEL",
                    "Only a Goal task stopped for a genuine blocker includes the separate agent review.", ctx.TraceId);
            }

            current.AgentReview.ReviewerAgentId = reviewerAgentId.Trim();
            current.AgentReview.ConfirmsGenuineBlocker = confirmsGenuineBlocker;
            current.AgentReview.Summary = summary.Trim();
            current.AgentReview.State = confirmsGenuineBlocker ? "confirmed" : "not-confirmed";
            current.AgentReview.At = DateTimeOffset.UtcNow;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var view = ToView(task);
        var review = view.SeparateAgentReview ?? throw new InvalidOperationException("The Goal blocker review is missing.");
        await AuditAsync("work.agent_review_recorded", ctx, task, review.State, ct).ConfigureAwait(false);
        return new TaskAgentReviewResult(
            taskId,
            review,
            view,
            confirmsGenuineBlocker
                ? "The separate agent review confirmed the genuine blocker for the Goal-stopped task."
                : "The separate agent review did not confirm a genuine blocker for the Goal-stopped task.",
            DateTimeOffset.UtcNow);
    }

    private async Task<WorkControlResult> ControlAsync(string taskId, string action, RequestContext ctx,
        CancellationToken ct)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var task = await MutateOwnedAsync(taskId, ctx, current =>
        {
            var allowed = action switch
            {
                "pause" => current.State is "running" or "recovering" or "blocked" or "failed",
                "resume" => current.State is "paused" or "recovering" or "blocked" or "failed",
                "stop" => current.State is not ("stopped" or "completed"),
                _ => false
            };
            if (!allowed)
            {
                throw V10Guard.Conflict("work.action_not_allowed", "F-INTEL",
                    $"The task cannot {action} from state {current.State}.", ctx.TraceId);
            }

            current.State = action switch
            {
                "pause" => "paused",
                "resume" => "running",
                _ => "stopped"
            };
            current.Reason = action switch
            {
                "pause" => "Paused by user request.",
                "resume" => "Resumed by user request.",
                _ => "Stopped by user request."
            };
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("work." + action, ctx, task, task.State, ct).ConfigureAwait(false);
        var outcome = action switch
        {
            "pause" => "paused",
            "resume" => "resumed",
            _ => "stopped"
        };
        return new WorkControlResult(
            task.TaskId,
            action,
            outcome,
            task.State,
            task.ChildWork,
            task.RecurringChecks,
            $"Task {outcome}; affected child work and recurring checks are identified.",
            DateTimeOffset.UtcNow);
    }

    private static TaskWorkInspectView ToView(StoredTask task)
    {
        var detailsVisible = task.State is "blocked" or "failed" or "recovering" or "goal-stopped-blocker";
        var requiresReview = task.State == "goal-stopped-blocker" && task.Control == "Goal";
        var workers = task.OpenWorkers.Select(worker => new WorkerEffectiveState(
            worker.WorkerId,
            worker.ConnectionConfig,
            worker.ModelRoute,
            worker.Permissions,
            worker.Permissions.Any(permission => task.RevokedPermissions.Contains(permission, StringComparer.Ordinal)))).ToArray();
        return new TaskWorkInspectView(
            task.TaskId,
            task.PrincipalId,
            task.State,
            task.Reason,
            task.Control,
            ShowsInspectionDetails: detailsVisible,
            VisibleReason: detailsVisible ? task.Reason : null,
            LastReliableCheckpoint: detailsVisible ? task.CheckpointId : null,
            CheckpointRevision: detailsVisible ? task.CheckpointRevision : null,
            CheckpointSummary: detailsVisible ? task.CheckpointSummary : null,
            CheckpointAt: detailsVisible ? task.CheckpointAt : null,
            UnfinishedWorkVisible: detailsVisible,
            UnfinishedWork: task.UnfinishedWork,
            ChildWork: task.ChildWork,
            RecurringChecks: task.RecurringChecks,
            RequiresSeparateAgentReview: requiresReview,
            SeparateAgentReview: requiresReview && task.AgentReview is not null
                ? new TaskAgentReviewView(task.AgentReview.ReviewId, task.AgentReview.ReviewerAgentId,
                    task.AgentReview.ConfirmsGenuineBlocker, task.AgentReview.Summary,
                    task.AgentReview.State, task.AgentReview.At)
                : null,
            task.ConnectionConfig,
            task.ModelRoute,
            task.Permissions,
            task.RevokedPermissions,
            workers,
            workers.Any(worker => worker.RevokedAccessAvailable),
            task.Message,
            task.At);
    }

    private static IReadOnlyList<string> AffectedWork(StoredTask task) =>
        task.UnfinishedWork
            .Concat(task.ChildWork)
            .Concat(task.RecurringChecks)
            .Concat(task.OpenWorkers.Select(worker => worker.WorkerId))
            .Distinct(StringComparer.Ordinal).ToArray();

    private async Task<StoredTask> ReadOwnedAsync(string taskId, RequestContext ctx, CancellationToken ct)
    {
        var task = await _state.ReadAsync(persisted =>
            persisted.Tasks.TryGetValue(taskId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (task is null)
        {
            throw V10Guard.NotFound("work.not_found", "F-INTEL", "The task work record does not exist.");
        }

        if (!string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("work.permission_denied", "F-INTEL",
                "The task work record belongs to another principal.", ctx.TraceId);
        }

        return task;
    }

    private async Task<StoredTask> MutateOwnedAsync(string taskId, RequestContext ctx,
        Func<StoredTask, StoredTask> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Tasks.TryGetValue(taskId, out var current))
                {
                    throw V10Guard.NotFound("work.not_found", "F-INTEL", "The task work record does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("work.permission_denied", "F-INTEL",
                        "The task work record belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Tasks[taskId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredTask task, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(task.TaskId, task.PrincipalId, "work.task"), task.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class TaskWorkControlStore
    {
        public Dictionary<string, StoredTask> Tasks { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredTask
    {
        public string TaskId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public string Control { get; set; } = "Goal";
        public string? CheckpointId { get; set; }
        public string? CheckpointRevision { get; set; }
        public string? CheckpointSummary { get; set; }
        public DateTimeOffset? CheckpointAt { get; set; }
        public IReadOnlyList<string> UnfinishedWork { get; set; } = [];
        public IReadOnlyList<string> ChildWork { get; set; } = [];
        public IReadOnlyList<string> RecurringChecks { get; set; } = [];
        public List<StoredWorker> OpenWorkers { get; set; } = [];
        public string ConnectionConfig { get; set; } = "default";
        public string ModelRoute { get; set; } = "default";
        public IReadOnlyList<string> Permissions { get; set; } = [];
        public IReadOnlyList<string> RevokedPermissions { get; set; } = [];
        public StoredReview? AgentReview { get; set; }
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredWorker
    {
        public string WorkerId { get; set; } = string.Empty;
        public string ConnectionConfig { get; set; } = string.Empty;
        public string ModelRoute { get; set; } = string.Empty;
        public IReadOnlyList<string> Permissions { get; set; } = [];
    }

    private sealed class StoredReview
    {
        public string ReviewId { get; set; } = string.Empty;
        public string? ReviewerAgentId { get; set; }
        public bool? ConfirmsGenuineBlocker { get; set; }
        public string? Summary { get; set; }
        public string State { get; set; } = "pending";
        public DateTimeOffset At { get; set; }
    }
}
