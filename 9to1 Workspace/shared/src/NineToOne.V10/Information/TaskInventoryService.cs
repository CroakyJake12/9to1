using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Canonical management task inventory. Rows expose title, objective
/// summary, responsible agent, current state, execution location and latest
/// activity; read-only search and state filters narrow the list; opening a row
/// restores the same Spaces workbench with Goal, Plan, questions, history,
/// checkpoints and outputs, and scheduled work shows its next check.</summary>
public sealed class TaskInventoryService : ITaskInventoryService
{
    private readonly JsonState<TaskInventoryStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TaskInventoryService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<TaskInventoryStore>(rootDirectory, "info.task-inventory");
        _audit = audit;
    }

    public async Task<TaskInventoryRowView> RegisterAsync(TaskInventoryRegisterRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.Title) ||
            string.IsNullOrWhiteSpace(request.ObjectiveSummary) ||
            string.IsNullOrWhiteSpace(request.ResponsibleAgent) ||
            string.IsNullOrWhiteSpace(request.CurrentState) ||
            string.IsNullOrWhiteSpace(request.ExecutionLocation) ||
            string.IsNullOrWhiteSpace(request.LatestActivity) ||
            request.Goal is null || request.PlanSteps is null || request.Questions is null ||
            request.History is null || request.Checkpoints is null || request.Outputs is null)
        {
            throw V10Guard.Validation("task-inventory.record_invalid", "F-INFO",
                "A task inventory record requires title, objective summary, responsible agent, current state, execution location, latest activity and Goal, Plan, questions, history, checkpoints and outputs.");
        }

        if (string.IsNullOrWhiteSpace(request.Goal.GoalId) ||
            string.IsNullOrWhiteSpace(request.Goal.Objective) ||
            string.IsNullOrWhiteSpace(request.Goal.State) ||
            request.Goal.CompletionConditions is null || request.Goal.CompletionConditions.Count == 0 ||
            request.Goal.CompletionConditions.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("task-inventory.goal_invalid", "F-INFO",
                "The task Goal requires identity, objective, state and non-empty completion conditions.");
        }

        if (request.IsScheduledWork && string.IsNullOrWhiteSpace(request.NextCheck))
        {
            throw V10Guard.Validation("task-inventory.schedule_invalid", "F-INFO",
                "Scheduled work in the task inventory must show its next check.");
        }

        var planSteps = NormalizePlanSteps(request.PlanSteps);
        var questions = NormalizeQuestions(request.Questions);
        var history = NormalizeHistory(request.History);
        var checkpoints = NormalizeCheckpoints(request.Checkpoints);
        var outputs = NormalizeOutputs(request.Outputs);

        var taskId = request.TaskId.Trim();
        var workbenchId = string.IsNullOrWhiteSpace(request.WorkbenchId)
            ? $"spaces-task-{taskId}"
            : request.WorkbenchId.Trim();
        var task = new StoredTask
        {
            TaskId = taskId,
            PrincipalId = ctx.Principal.PrincipalId,
            Title = request.Title.Trim(),
            ObjectiveSummary = request.ObjectiveSummary.Trim(),
            ResponsibleAgent = request.ResponsibleAgent.Trim(),
            CurrentState = request.CurrentState.Trim().ToLowerInvariant(),
            ExecutionLocation = request.ExecutionLocation.Trim(),
            LatestActivity = request.LatestActivity.Trim(),
            IsScheduledWork = request.IsScheduledWork,
            NextCheck = request.IsScheduledWork ? request.NextCheck!.Trim() : null,
            WorkbenchId = workbenchId,
            Goal = new StoredGoal
            {
                GoalId = request.Goal.GoalId.Trim(),
                Objective = request.Goal.Objective.Trim(),
                CompletionConditions = Distinct(request.Goal.CompletionConditions.Select(value => value.Trim())),
                State = request.Goal.State.Trim(),
                Control = string.IsNullOrWhiteSpace(request.Goal.Control) ? null : request.Goal.Control.Trim()
            },
            PlanSteps = planSteps,
            Questions = questions,
            History = history,
            Checkpoints = checkpoints,
            Outputs = outputs,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Tasks.ContainsKey(taskId))
                {
                    throw V10Guard.Conflict("task-inventory.exists", "F-INFO",
                        "A task inventory record with this identity already exists.", ctx.TraceId);
                }

                persisted.Tasks[taskId] = task;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("task_inventory.registered", ctx, task, task.TaskId, ct).ConfigureAwait(false);
        return ToRowView(task);
    }

    public async Task<TaskInventoryListView> ListAsync(TaskInventoryFilter? filter, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var search = string.IsNullOrWhiteSpace(filter?.Search) ? null : filter!.Search!.Trim();
        var state = string.IsNullOrWhiteSpace(filter?.State) ? null : filter!.State!.Trim().ToLowerInvariant();
        var owned = await _state.ReadAsync(persisted => persisted.Tasks.Values
            .Where(task => string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            .OrderBy(task => task.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(task => task.TaskId, StringComparer.Ordinal)
            .ToArray(), ct).ConfigureAwait(false);
        var narrowed = owned
            .Where(task => state is null || string.Equals(task.CurrentState, state, StringComparison.Ordinal))
            .Where(task => search is null || Matches(task, search))
            .Select(ToRowView)
            .ToArray();
        var message = search is null && state is null
            ? $"Task inventory shows all {narrowed.Length} task(s) with title, objective summary, responsible agent, state, execution location and latest activity."
            : $"Search/state filters narrowed the task list to {narrowed.Length} of {owned.Length} task(s) without changing any task.";
        return new(
            ctx.Principal.PrincipalId,
            narrowed,
            owned.Length,
            narrowed.Length,
            search,
            state,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<TaskInventoryWorkbenchView> OpenAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var task = await _state.ReadAsync(persisted =>
            persisted.Tasks.TryGetValue(taskId.Trim(), out var found) ? found : null, ct).ConfigureAwait(false);
        if (task is null || !string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("task-inventory.not_found", "F-INFO",
                "The task inventory record does not exist for this principal.");
        }

        return ToWorkbenchView(task);
    }

    private static List<StoredPlanStep> NormalizePlanSteps(IReadOnlyList<TaskInventoryPlanStep> steps)
    {
        if (steps.Count == 0)
        {
            throw V10Guard.Validation("task-inventory.plan_invalid", "F-INFO",
                "A task inventory workbench requires at least one Plan step.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            if (step is null || string.IsNullOrWhiteSpace(step.StepId) ||
                string.IsNullOrWhiteSpace(step.Title) || string.IsNullOrWhiteSpace(step.State) ||
                step.Order < 1 || step.Dependencies is null ||
                step.Dependencies.Any(string.IsNullOrWhiteSpace))
            {
                throw V10Guard.Validation("task-inventory.plan_invalid", "F-INFO",
                    "Each Plan step requires identity, positive order, title, state and dependency identities.");
            }

            if (!ids.Add(step.StepId.Trim()))
            {
                throw V10Guard.Validation("task-inventory.plan_invalid", "F-INFO",
                    "Plan steps must have distinct identities so each row remains separate.");
            }
        }

        var normalized = new List<StoredPlanStep>();
        foreach (var step in steps)
        {
            var stepId = step.StepId.Trim();
            var dependencies = Distinct(step.Dependencies.Select(value => value.Trim()));
            if (dependencies.Any(dependency =>
                    string.Equals(dependency, stepId, StringComparison.Ordinal) || !ids.Contains(dependency)))
            {
                throw V10Guard.Validation("task-inventory.plan_invalid", "F-INFO",
                    "Plan step dependencies must reference another existing Plan step.");
            }

            normalized.Add(new StoredPlanStep
            {
                StepId = stepId,
                Order = step.Order,
                Title = step.Title.Trim(),
                State = step.State.Trim(),
                Dependencies = dependencies,
                ActionAvailable = step.ActionAvailable,
                WaitingReason = string.IsNullOrWhiteSpace(step.WaitingReason) ? null : step.WaitingReason.Trim()
            });
        }

        return normalized.OrderBy(step => step.Order).ThenBy(step => step.StepId, StringComparer.Ordinal).ToList();
    }

    private static List<StoredQuestion> NormalizeQuestions(IReadOnlyList<TaskInventoryQuestion> questions)
    {
        if (questions.Any(question => question is null || string.IsNullOrWhiteSpace(question.QuestionId) ||
                                      string.IsNullOrWhiteSpace(question.Prompt) ||
                                      string.IsNullOrWhiteSpace(question.State)))
        {
            throw V10Guard.Validation("task-inventory.workbench_invalid", "F-INFO",
                "Each workbench question requires identity, prompt and state.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<StoredQuestion>();
        foreach (var question in questions)
        {
            if (!ids.Add(question.QuestionId.Trim()))
            {
                throw V10Guard.Validation("task-inventory.workbench_invalid", "F-INFO",
                    "Workbench questions must have distinct identities.");
            }

            normalized.Add(new StoredQuestion
            {
                QuestionId = question.QuestionId.Trim(),
                Prompt = question.Prompt.Trim(),
                State = question.State.Trim(),
                Answer = string.IsNullOrWhiteSpace(question.Answer) ? null : question.Answer.Trim()
            });
        }

        return normalized;
    }

    private static List<StoredHistory> NormalizeHistory(IReadOnlyList<TaskInventoryHistoryEntry> history)
    {
        if (history.Any(entry => entry is null || string.IsNullOrWhiteSpace(entry.EntryId) ||
                                 string.IsNullOrWhiteSpace(entry.Kind) ||
                                 string.IsNullOrWhiteSpace(entry.Summary)))
        {
            throw V10Guard.Validation("task-inventory.workbench_invalid", "F-INFO",
                "Each history entry requires identity, kind and summary.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<StoredHistory>();
        foreach (var entry in history)
        {
            if (!ids.Add(entry.EntryId.Trim()))
            {
                throw V10Guard.Validation("task-inventory.workbench_invalid", "F-INFO",
                    "Workbench history entries must have distinct identities.");
            }

            normalized.Add(new StoredHistory
            {
                EntryId = entry.EntryId.Trim(),
                Kind = entry.Kind.Trim(),
                Summary = entry.Summary.Trim(),
                At = entry.At
            });
        }

        return normalized;
    }

    private static List<StoredCheckpoint> NormalizeCheckpoints(IReadOnlyList<TaskInventoryCheckpoint> checkpoints)
    {
        if (checkpoints.Any(checkpoint => checkpoint is null ||
                                          string.IsNullOrWhiteSpace(checkpoint.CheckpointId) ||
                                          string.IsNullOrWhiteSpace(checkpoint.Revision) ||
                                          string.IsNullOrWhiteSpace(checkpoint.Summary)))
        {
            throw V10Guard.Validation("task-inventory.workbench_invalid", "F-INFO",
                "Each workbench checkpoint requires identity, revision and summary.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<StoredCheckpoint>();
        foreach (var checkpoint in checkpoints)
        {
            if (!ids.Add(checkpoint.CheckpointId.Trim()))
            {
                throw V10Guard.Validation("task-inventory.workbench_invalid", "F-INFO",
                    "Workbench checkpoints must have distinct identities.");
            }

            normalized.Add(new StoredCheckpoint
            {
                CheckpointId = checkpoint.CheckpointId.Trim(),
                Revision = checkpoint.Revision.Trim(),
                Summary = checkpoint.Summary.Trim(),
                At = checkpoint.At
            });
        }

        return normalized;
    }

    private static List<StoredOutput> NormalizeOutputs(IReadOnlyList<TaskInventoryOutput> outputs)
    {
        if (outputs.Any(output => output is null || string.IsNullOrWhiteSpace(output.OutputId) ||
                                  string.IsNullOrWhiteSpace(output.Title) ||
                                  string.IsNullOrWhiteSpace(output.Kind) ||
                                  string.IsNullOrWhiteSpace(output.Reference) ||
                                  string.IsNullOrWhiteSpace(output.State)))
        {
            throw V10Guard.Validation("task-inventory.workbench_invalid", "F-INFO",
                "Each workbench output requires identity, title, kind, reference and state.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<StoredOutput>();
        foreach (var output in outputs)
        {
            if (!ids.Add(output.OutputId.Trim()))
            {
                throw V10Guard.Validation("task-inventory.workbench_invalid", "F-INFO",
                    "Workbench outputs must have distinct identities.");
            }

            normalized.Add(new StoredOutput
            {
                OutputId = output.OutputId.Trim(),
                Title = output.Title.Trim(),
                Kind = output.Kind.Trim(),
                Reference = output.Reference.Trim(),
                State = output.State.Trim(),
                Version = string.IsNullOrWhiteSpace(output.Version) ? null : output.Version.Trim()
            });
        }

        return normalized;
    }

    private static bool Matches(StoredTask task, string search) =>
        Contains(task.Title, search) ||
        Contains(task.ObjectiveSummary, search) ||
        Contains(task.ResponsibleAgent, search) ||
        Contains(task.CurrentState, search) ||
        Contains(task.ExecutionLocation, search) ||
        Contains(task.LatestActivity, search) ||
        Contains(task.NextCheck, search);

    private static bool Contains(string? value, string search) =>
        value is not null && value.Contains(search, StringComparison.OrdinalIgnoreCase);

    private static List<string> Distinct(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.Where(seen.Add).ToList();
    }

    private static TaskInventoryRowView ToRowView(StoredTask task) =>
        new(
            task.TaskId,
            task.PrincipalId,
            task.Title,
            task.ObjectiveSummary,
            task.ResponsibleAgent,
            task.CurrentState,
            task.ExecutionLocation,
            task.LatestActivity,
            task.IsScheduledWork,
            task.NextCheck,
            task.WorkbenchId,
            task.UpdatedAt);

    private static TaskInventoryWorkbenchView ToWorkbenchView(StoredTask task)
    {
        var goal = new TaskInventoryGoal(
            task.Goal.GoalId,
            task.Goal.Objective,
            task.Goal.CompletionConditions.ToArray(),
            task.Goal.State,
            task.Goal.Control);
        var planSteps = task.PlanSteps.Select(step => new TaskInventoryPlanStep(
            step.StepId,
            step.Order,
            step.Title,
            step.State,
            step.Dependencies.ToArray(),
            step.ActionAvailable,
            step.WaitingReason)).ToArray();
        var questions = task.Questions.Select(question => new TaskInventoryQuestion(
            question.QuestionId,
            question.Prompt,
            question.State,
            question.Answer)).ToArray();
        var history = task.History.Select(entry => new TaskInventoryHistoryEntry(
            entry.EntryId,
            entry.Kind,
            entry.Summary,
            entry.At)).ToArray();
        var checkpoints = task.Checkpoints.Select(checkpoint => new TaskInventoryCheckpoint(
            checkpoint.CheckpointId,
            checkpoint.Revision,
            checkpoint.Summary,
            checkpoint.At)).ToArray();
        var outputs = task.Outputs.Select(output => new TaskInventoryOutput(
            output.OutputId,
            output.Title,
            output.Kind,
            output.Reference,
            output.State,
            output.Version)).ToArray();
        var message =
            $"Opened task '{task.Title}' in the same workbench {task.WorkbenchId} used by Spaces with its Goal, " +
            $"Plan ({planSteps.Length} step(s)), questions ({questions.Length}), history ({history.Length}), " +
            $"checkpoints ({checkpoints.Length}) and outputs ({outputs.Length})" +
            (task.IsScheduledWork ? $"; scheduled work next check {task.NextCheck}." : ".");
        return new(
            task.TaskId,
            task.PrincipalId,
            task.Title,
            task.ObjectiveSummary,
            task.ResponsibleAgent,
            task.CurrentState,
            task.ExecutionLocation,
            task.LatestActivity,
            task.IsScheduledWork,
            task.NextCheck,
            task.WorkbenchId,
            "spaces",
            goal,
            planSteps,
            questions,
            history,
            checkpoints,
            outputs,
            message,
            DateTimeOffset.UtcNow);
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredTask task, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(task.TaskId, task.PrincipalId, "task.inventory"),
                task.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class TaskInventoryStore
    {
        public Dictionary<string, StoredTask> Tasks { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredTask
    {
        public string TaskId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string ObjectiveSummary { get; set; } = string.Empty;
        public string ResponsibleAgent { get; set; } = string.Empty;
        public string CurrentState { get; set; } = string.Empty;
        public string ExecutionLocation { get; set; } = string.Empty;
        public string LatestActivity { get; set; } = string.Empty;
        public bool IsScheduledWork { get; set; }
        public string? NextCheck { get; set; }
        public string WorkbenchId { get; set; } = string.Empty;
        public StoredGoal Goal { get; set; } = new();
        public List<StoredPlanStep> PlanSteps { get; set; } = [];
        public List<StoredQuestion> Questions { get; set; } = [];
        public List<StoredHistory> History { get; set; } = [];
        public List<StoredCheckpoint> Checkpoints { get; set; } = [];
        public List<StoredOutput> Outputs { get; set; } = [];
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class StoredGoal
    {
        public string GoalId { get; set; } = string.Empty;
        public string Objective { get; set; } = string.Empty;
        public List<string> CompletionConditions { get; set; } = [];
        public string State { get; set; } = string.Empty;
        public string? Control { get; set; }
    }

    private sealed class StoredPlanStep
    {
        public string StepId { get; set; } = string.Empty;
        public int Order { get; set; }
        public string Title { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public List<string> Dependencies { get; set; } = [];
        public bool ActionAvailable { get; set; }
        public string? WaitingReason { get; set; }
    }

    private sealed class StoredQuestion
    {
        public string QuestionId { get; set; } = string.Empty;
        public string Prompt { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string? Answer { get; set; }
    }

    private sealed class StoredHistory
    {
        public string EntryId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredCheckpoint
    {
        public string CheckpointId { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredOutput
    {
        public string OutputId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Reference { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string? Version { get; set; }
    }
}
