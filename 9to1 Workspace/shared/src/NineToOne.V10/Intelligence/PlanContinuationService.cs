using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Plan rows, waiting reasons, independent available work,
/// question updates, header waiting reason and Goal blocked-end review.</summary>
public sealed class PlanContinuationService : IPlanContinuationService
{
    private static readonly string[] Controls = ["Plan", "Goal", "Autonomous", "No Assumptions"];
    private static readonly string[] WaitingReasons =
        ["question", "approval", "dependency", "unavailable-resource"];
    private static readonly string[] StepStates = ["pending", "waiting", "completed", "running", "failed"];

    private readonly JsonState<PlanContinuationStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PlanContinuationService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<PlanContinuationStore>(rootDirectory, "intel.plan-continuation");
        _audit = audit;
    }

    public async Task<PlanView> CreateAsync(PlanRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.Control, nameof(request.Control));
        if (!Controls.Contains(request.Control, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("plan.control_invalid", "F-INTEL",
                "The active Control must be Plan, Goal, Autonomous or No Assumptions.");
        }

        V10Guard.NotNull(request.Steps, nameof(request.Steps));
        if (request.Steps.Any(step => string.IsNullOrWhiteSpace(step.StepId) ||
                                      string.IsNullOrWhiteSpace(step.Title) ||
                                      step.Order <= 0 ||
                                      !StepStates.Contains(step.State, StringComparer.Ordinal)))
        {
            throw V10Guard.Validation("plan.step_invalid", "F-INTEL",
                "Every Plan step must identify a step id, positive order, title and valid state.");
        }

        if (request.Steps.Select(step => step.StepId).Distinct(StringComparer.Ordinal).Count() != request.Steps.Count)
        {
            throw V10Guard.Validation("plan.step_duplicate", "F-INTEL", "Plan step identities must be distinct.");
        }

        if (request.Steps.Select(step => step.Order).Distinct().Count() != request.Steps.Count)
        {
            throw V10Guard.Validation("plan.order_duplicate", "F-INTEL", "Plan step order numbers must be distinct.");
        }

        foreach (var step in request.Steps)
        {
            if (!string.IsNullOrWhiteSpace(step.WaitingReason) &&
                !WaitingReasons.Contains(step.WaitingReason, StringComparer.Ordinal))
            {
                throw V10Guard.Validation("plan.waiting_reason_invalid", "F-INTEL",
                    "A waiting step reason must be question, approval, dependency or unavailable-resource.");
            }

            if (step.Dependencies.Any(dependency =>
                    !request.Steps.Any(candidate => candidate.StepId == dependency)))
            {
                throw V10Guard.Validation("plan.dependency_unknown", "F-INTEL",
                    "A Plan step dependency must identify another step in the same Plan.");
            }
        }

        var plan = new StoredPlan
        {
            TaskId = request.TaskId,
            PrincipalId = ctx.Principal.PrincipalId,
            Control = request.Control,
            Steps = request.Steps.Select(step => new StoredStep
            {
                StepId = step.StepId,
                Order = step.Order,
                Title = step.Title,
                State = step.State,
                Dependencies = step.Dependencies.Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                WaitingReason = step.WaitingReason,
                QuestionId = step.QuestionId,
                ApprovalId = step.ApprovalId,
                ResourceId = step.ResourceId,
                Authorised = step.Authorised
            }).OrderBy(step => step.Order).ToList(),
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Plans.ContainsKey(plan.TaskId))
                {
                    throw V10Guard.Conflict("plan.exists", "F-INTEL",
                        "A Plan with this task identity already exists.", ctx.TraceId);
                }

                persisted.Plans[plan.TaskId] = plan;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("plan.created", ctx, plan, plan.Control, ct).ConfigureAwait(false);
        return ToView(plan);
    }

    public async Task<PlanView> InspectAsync(string taskId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        return ToView(await ReadOwnedAsync(taskId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<PlanUpdateResult> ResolveQuestionAsync(string taskId, string questionId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(questionId, nameof(questionId));
        var completedBefore = Array.Empty<string>();
        var updatedIds = new List<string>();
        var plan = await MutateOwnedAsync(taskId, ctx, current =>
        {
            completedBefore = current.Steps.Where(step => step.State == "completed")
                .Select(step => step.StepId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
            var matching = current.Steps.Where(step =>
                step.State == "waiting" &&
                step.WaitingReason == "question" &&
                string.Equals(step.QuestionId, questionId, StringComparison.Ordinal)).ToArray();
            if (matching.Length == 0)
            {
                throw V10Guard.NotFound("plan.question_not_waiting", "F-INTEL",
                    "No waiting future work matches this question.");
            }

            foreach (var step in matching)
            {
                step.State = "pending";
                step.WaitingReason = null;
                step.QuestionId = null;
                updatedIds.Add(step.StepId);
            }

            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var view = ToView(plan);
        await AuditAsync("plan.question_answered", ctx, plan, questionId, ct).ConfigureAwait(false);
        return new PlanUpdateResult(
            taskId,
            updatedIds.OrderBy(item => item, StringComparer.Ordinal).ToArray(),
            completedBefore,
            ReplayedCompletedSteps: false,
            view,
            "The question answer updated the corresponding future work without replaying completed steps.",
            DateTimeOffset.UtcNow);
    }

    public async Task<PlanUpdateResult> CompleteStepAsync(string taskId, string stepId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(stepId, nameof(stepId));
        var completedBefore = Array.Empty<string>();
        var updatedIds = new List<string>();
        var plan = await MutateOwnedAsync(taskId, ctx, current =>
        {
            completedBefore = current.Steps.Where(step => step.State == "completed")
                .Select(step => step.StepId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
            var step = current.Steps.FirstOrDefault(item => item.StepId == stepId);
            if (step is null)
            {
                throw V10Guard.NotFound("plan.step_not_found", "F-INTEL", "The Plan step does not exist.");
            }

            if (step.State == "completed")
            {
                throw V10Guard.Conflict("plan.step_completed", "F-INTEL",
                    "The Plan step is already completed and is not replayed.", ctx.TraceId);
            }

            var row = BuildRow(step, current.Steps);
            if (!row.ActionAvailable)
            {
                throw V10Guard.Conflict("plan.step_not_available", "F-INTEL",
                    "Only an available authorised step can proceed to completion in its own row.", ctx.TraceId);
            }

            step.State = "completed";
            updatedIds.Add(step.StepId);
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var view = ToView(plan);
        await AuditAsync("plan.step_completed", ctx, plan, stepId, ct).ConfigureAwait(false);
        return new PlanUpdateResult(
            taskId,
            updatedIds.ToArray(),
            completedBefore,
            ReplayedCompletedSteps: false,
            view,
            "The available authorised step completed independently; completed steps were not replayed.",
            DateTimeOffset.UtcNow);
    }

    public async Task<BlockedEndReview> RequestBlockedEndAsync(string taskId, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(reason, nameof(reason));
        var plan = await MutateOwnedAsync(taskId, ctx, current =>
        {
            var view = ToView(current);
            if (view.Rows.All(row => row.StateBadge == "completed"))
            {
                throw V10Guard.Conflict("plan.already_complete", "F-INTEL",
                    "A complete Plan cannot be ended as blocked.", ctx.TraceId);
            }

            if (current.EndedAsBlocked)
            {
                throw V10Guard.Conflict("plan.already_blocked", "F-INTEL",
                    "The Plan was already ended as blocked.", ctx.TraceId);
            }

            current.PendingBlockedReason = reason.Trim();
            current.BlockedApproval = null;
            current.BlockedReviewerAgentId = null;
            current.EndedAsBlocked = false;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("plan.blocked_end_requested", ctx, plan, "review-required", ct).ConfigureAwait(false);
        return new BlockedEndReview(
            taskId,
            "review-required",
            plan.PendingBlockedReason ?? string.Empty,
            RequiresSeparateReviewAgentDecision: true,
            EndedAsBlocked: false,
            RequiresGoalControl: plan.Control == "Goal",
            ReviewerAgentId: null,
            Approved: null,
            "Ending an incomplete task as blocked under Goal requires the separate review-agent decision described in the Goal control.",
            DateTimeOffset.UtcNow);
    }

    public async Task<BlockedEndReview> DecideBlockedEndAsync(string taskId, string reviewerAgentId,
        bool approve, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(reviewerAgentId, nameof(reviewerAgentId));
        var plan = await MutateOwnedAsync(taskId, ctx, current =>
        {
            if (string.IsNullOrWhiteSpace(current.PendingBlockedReason))
            {
                throw V10Guard.Conflict("plan.no_blocked_review", "F-INTEL",
                    "No separate blocked-end review is awaiting a review-agent decision.", ctx.TraceId);
            }

            current.BlockedReviewerAgentId = reviewerAgentId.Trim();
            current.BlockedApproval = approve;
            current.EndedAsBlocked = approve;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("plan.blocked_end_decided", ctx, plan, approve ? "blocked" : "active", ct).ConfigureAwait(false);
        return new BlockedEndReview(
            taskId,
            approve ? "blocked" : "active",
            plan.PendingBlockedReason ?? string.Empty,
            RequiresSeparateReviewAgentDecision: true,
            EndedAsBlocked: approve,
            RequiresGoalControl: plan.Control == "Goal",
            ReviewerAgentId: plan.BlockedReviewerAgentId,
            Approved: approve,
            approve
                ? "The separate review agent approved ending the incomplete task as blocked."
                : "The separate review agent declined the blocked ending; the task remains active.",
            DateTimeOffset.UtcNow);
    }

    private static PlanView ToView(StoredPlan plan)
    {
        var rows = plan.Steps.OrderBy(step => step.Order)
            .Select(step => BuildRow(step, plan.Steps)).ToArray();
        var completed = rows.Where(row => row.StateBadge == "completed")
            .Select(row => row.StepId).ToArray();
        var unfinished = rows.Where(row => row.StateBadge != "completed").ToArray();
        var waiting = rows.Where(row => row.StateBadge == "waiting" &&
                                       !string.IsNullOrWhiteSpace(row.WaitingReason))
            .Select(row => row.WaitingReason!).Distinct(StringComparer.Ordinal).ToArray();
        var allWaiting = unfinished.Length > 0 && unfinished.All(row => row.StateBadge == "waiting");
        var headerState = allWaiting
            ? "waiting"
            : unfinished.Length == 0
                ? "completed"
                : "active";
        var headerReason = allWaiting
            ? string.Join(",", unfinished.Select(row => row.WaitingReason)
                .Where(reason => !string.IsNullOrWhiteSpace(reason)).Distinct(StringComparer.Ordinal))
            : null;
        return new PlanView(
            plan.TaskId,
            plan.PrincipalId,
            plan.Control,
            headerState,
            headerReason,
            allWaiting,
            rows,
            completed,
            waiting,
            plan.PendingBlockedReason,
            plan.BlockedReviewerAgentId,
            plan.BlockedApproval,
            plan.EndedAsBlocked,
            plan.At);
    }

    private static PlanStepRow BuildRow(StoredStep step, IReadOnlyList<StoredStep> allSteps)
    {
        var dependencies = step.Dependencies.ToArray();
        if (step.State == "completed")
        {
            return new PlanStepRow(step.StepId, step.Order, step.Title, "completed", dependencies, null, null,
                ActionAvailable: false, Detail: "Completed work remains completed and is not replayed.");
        }

        if (step.State is "running" or "failed")
        {
            return new PlanStepRow(step.StepId, step.Order, step.Title, step.State, dependencies, null, null,
                ActionAvailable: false, Detail: step.State == "running" ? "Step is currently running." : "Step failed; review required.");
        }

        if (!step.Authorised)
        {
            return new PlanStepRow(step.StepId, step.Order, step.Title, "waiting", dependencies, "approval", null,
                ActionAvailable: false, Detail: "Step is not authorised under the active Control.");
        }

        if (!string.IsNullOrWhiteSpace(step.WaitingReason))
        {
            var waitingOn = step.WaitingReason switch
            {
                "question" => step.QuestionId,
                "approval" => step.ApprovalId,
                "unavailable-resource" => step.ResourceId,
                _ => null
            };
            return new PlanStepRow(step.StepId, step.Order, step.Title, "waiting", dependencies,
                step.WaitingReason, waitingOn, ActionAvailable: false,
                Detail: "Step retains its " + step.WaitingReason + " waiting reason.");
        }

        var incompleteDependency = dependencies.FirstOrDefault(dependency =>
        {
            var target = allSteps.FirstOrDefault(item => item.StepId == dependency);
            return target is not null && target.State != "completed";
        });
        if (incompleteDependency is not null)
        {
            return new PlanStepRow(step.StepId, step.Order, step.Title, "waiting", dependencies,
                "dependency", incompleteDependency, ActionAvailable: false,
                Detail: "Step waits on dependency " + incompleteDependency + ".");
        }

        return new PlanStepRow(step.StepId, step.Order, step.Title, "available", dependencies, null, null,
            ActionAvailable: true, Detail: "Independent authorised work remains available in its own row.");
    }

    private async Task<StoredPlan> ReadOwnedAsync(string taskId, RequestContext ctx, CancellationToken ct)
    {
        var plan = await _state.ReadAsync(persisted =>
            persisted.Plans.TryGetValue(taskId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (plan is null)
        {
            throw V10Guard.NotFound("plan.task_not_found", "F-INTEL", "The Plan does not exist.");
        }

        if (!string.Equals(plan.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("plan.permission_denied", "F-INTEL",
                "The Plan belongs to another principal.", ctx.TraceId);
        }

        return plan;
    }

    private async Task<StoredPlan> MutateOwnedAsync(string taskId, RequestContext ctx,
        Func<StoredPlan, StoredPlan> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Plans.TryGetValue(taskId, out var current))
                {
                    throw V10Guard.NotFound("plan.task_not_found", "F-INTEL", "The Plan does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("plan.permission_denied", "F-INTEL",
                        "The Plan belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Plans[taskId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredPlan plan, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(plan.TaskId, plan.PrincipalId, "plan.task"), plan.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class PlanContinuationStore
    {
        public Dictionary<string, StoredPlan> Plans { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredPlan
    {
        public string TaskId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Control { get; set; } = "Plan";
        public List<StoredStep> Steps { get; set; } = [];
        public string? PendingBlockedReason { get; set; }
        public string? BlockedReviewerAgentId { get; set; }
        public bool? BlockedApproval { get; set; }
        public bool EndedAsBlocked { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredStep
    {
        public string StepId { get; set; } = string.Empty;
        public int Order { get; set; }
        public string Title { get; set; } = string.Empty;
        public string State { get; set; } = "pending";
        public IReadOnlyList<string> Dependencies { get; set; } = [];
        public string? WaitingReason { get; set; }
        public string? QuestionId { get; set; }
        public string? ApprovalId { get; set; }
        public string? ResourceId { get; set; }
        public bool Authorised { get; set; } = true;
    }
}
