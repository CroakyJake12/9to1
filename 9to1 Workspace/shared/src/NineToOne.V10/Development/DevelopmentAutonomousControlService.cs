using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Canonical Autonomous Control for ordinary owner-authorised task
/// lifecycle only: independent execution, open question batch, scoped
/// checkpoints and stopping. No offensive workflow capability is exposed.</summary>
public sealed class DevelopmentAutonomousControlService : IDevelopmentAutonomousControlService
{
    private const string AutonomousAloneRule =
        "Work independently and follow clear instructions already given; reduce unnecessary questions, ask when a question or approval is necessary, keep doing other independent authorised work, and wait only on work that depends on the unresolved answer. Routine decisions may embed assumptions; a detailed specification helps constrain them.";
    private const string CombinedNoAssumptionsRule =
        "Work independently while asking whenever a needed decision is uncertain instead of silently choosing an answer; keep doing other independent authorised work and wait only on work that depends on the unresolved answer. Routine assumptions are not silently adopted.";
    private const string RoutineAssumptionWarning =
        "Assumptions may be embedded in routine decisions; a detailed specification helps constrain them.";

    private readonly JsonState<AutonomousStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DevelopmentAutonomousControlService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<AutonomousStore>(rootDirectory, "development.autonomous");
        _audit = audit;
    }

    public async Task<AutonomousControlView> StartAsync(AutonomousTaskStartRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.Objective) || string.IsNullOrWhiteSpace(request.RequestedScope))
        {
            throw V10Guard.Validation("development-autonomous.task_invalid", "F-PLAT",
                "Autonomous requires an ordinary task identity, objective and requested scope within the owner's authorisation.");
        }

        var taskId = request.TaskId.Trim();
        var key = Key(ctx, taskId);
        var stored = await MutateStoreAsync(store =>
        {
            if (store.Tasks.ContainsKey(key))
            {
                throw V10Guard.Conflict("development-autonomous.task_exists", "F-PLAT",
                    "An Autonomous task with this identity already exists.", ctx.TraceId);
            }

            var now = DateTimeOffset.UtcNow;
            var created = new StoredAutonomousTask
            {
                TaskId = taskId,
                PrincipalId = ctx.Principal.PrincipalId,
                Objective = request.Objective.Trim(),
                RequestedScope = request.RequestedScope.Trim(),
                DetailedSpecification = request.DetailedSpecification?.Trim() ?? string.Empty,
                NoAssumptionsSelected = request.NoAssumptionsSelected,
                TaskState = "Active",
                At = now
            };
            store.Tasks[key] = created;
            return created;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_autonomous.started", ctx, stored.TaskId, stored.TaskState, ct)
            .ConfigureAwait(false);
        return BuildControlView(stored);
    }

    public async Task<AutonomousControlView> OpenAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var stored = await ReadOwnedAsync(taskId.Trim(), ctx, ct).ConfigureAwait(false);
        return BuildControlView(stored);
    }

    public async Task<AutonomousControlView> SetNoAssumptionsSelectionAsync(AutonomousSelectionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId))
        {
            throw V10Guard.Validation("development-autonomous.selection_invalid", "F-PLAT",
                "Updating the Autonomous selection requires the task identity.");
        }

        var updated = await MutateOwnedAsync(request.TaskId.Trim(), ctx, task =>
        {
            EnsureActive(task, ctx);
            task.NoAssumptionsSelected = request.NoAssumptionsSelected;
            task.At = DateTimeOffset.UtcNow;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_autonomous.selection_updated", ctx, updated.TaskId,
            updated.NoAssumptionsSelected ? "Autonomous+NoAssumptions" : "Autonomous", ct).ConfigureAwait(false);
        return BuildControlView(updated);
    }

    public async Task<AutonomousControlView> SaveCheckpointAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, task =>
        {
            EnsureActive(task, ctx);
            var now = DateTimeOffset.UtcNow;
            var checkpoint = new StoredAutonomousCheckpoint
            {
                CheckpointId = $"autonomous-checkpoint-{Guid.NewGuid():N}",
                SavedAt = now,
                TaskState = task.TaskState,
                RequestedScope = task.RequestedScope,
                QuestionCount = task.Questions.Count,
                AnsweredCount = task.Questions.Count(question => question.Status == "Answered"),
                Summary = $"Autonomous checkpoint retains task state {task.TaskState}, scope '{task.RequestedScope}', {task.Questions.Count} question(s) and {task.Questions.Count(question => question.Status == "Answered")} saved answer(s)."
            };
            task.Checkpoints.Add(checkpoint);
            task.At = now;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_autonomous.checkpoint_saved", ctx, updated.TaskId,
            updated.Checkpoints[^1].CheckpointId, ct).ConfigureAwait(false);
        return BuildControlView(updated);
    }

    public async Task<AutonomousControlView> StopTaskAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, task =>
        {
            if (task.TaskState == "Stopped")
            {
                return task;
            }

            task.TaskState = "Stopped";
            task.At = DateTimeOffset.UtcNow;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_autonomous.stopped", ctx, updated.TaskId, updated.TaskState, ct)
            .ConfigureAwait(false);
        return BuildControlView(updated);
    }

    public async Task<AutonomousQuestionsView> OpenQuestionsAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var task = await ReadOwnedAsync(taskId.Trim(), ctx, ct).ConfigureAwait(false);
        return BuildQuestionsView(task);
    }

    public async Task<AutonomousQuestionsView> AddQuestionAsync(AutonomousQuestionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.DecisionText) || string.IsNullOrWhiteSpace(request.WaitingWork))
        {
            throw V10Guard.Validation("development-autonomous.question_invalid", "F-PLAT",
                "A question must name the unresolved decision and the affected waiting work.");
        }

        var updated = await MutateOwnedAsync(request.TaskId.Trim(), ctx, task =>
        {
            EnsureActive(task, ctx);
            if (task.Questions.Any(question => string.Equals(question.DecisionText, request.DecisionText.Trim(),
                    StringComparison.OrdinalIgnoreCase)))
            {
                throw V10Guard.Conflict("development-autonomous.question_exists", "F-PLAT",
                    "A question with this unresolved decision already exists for the task.", ctx.TraceId);
            }

            task.Questions.Add(new StoredAutonomousQuestion
            {
                QuestionId = $"autonomous-question-{Guid.NewGuid():N}",
                DecisionText = request.DecisionText.Trim(),
                WaitingWork = request.WaitingWork.Trim(),
                Status = "Pending",
                Answer = string.Empty,
                At = DateTimeOffset.UtcNow
            });
            task.At = DateTimeOffset.UtcNow;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_autonomous.question_added", ctx, updated.TaskId,
            updated.Questions[^1].QuestionId, ct).ConfigureAwait(false);
        return BuildQuestionsView(updated);
    }

    public async Task<AutonomousQuestionsView> SaveAnswerAsync(AutonomousAnswerRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.QuestionId) || string.IsNullOrWhiteSpace(request.Answer))
        {
            throw V10Guard.Validation("development-autonomous.answer_invalid", "F-PLAT",
                "Saving an answer requires task identity, question identity and a non-empty answer.");
        }

        var updated = await MutateOwnedAsync(request.TaskId.Trim(), ctx, task =>
        {
            EnsureActive(task, ctx);
            var question = task.Questions.FirstOrDefault(item =>
                string.Equals(item.QuestionId, request.QuestionId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("development-autonomous.question_not_found", "F-PLAT",
                    "The question does not exist in this Autonomous task.");
            question.Answer = request.Answer.Trim();
            question.Status = "Answered";
            question.AnsweredAt = DateTimeOffset.UtcNow;
            task.At = DateTimeOffset.UtcNow;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_autonomous.answer_saved", ctx, updated.TaskId,
            request.QuestionId.Trim(), ct).ConfigureAwait(false);
        return BuildQuestionsView(updated);
    }

    private static void EnsureActive(StoredAutonomousTask task, RequestContext ctx)
    {
        if (task.TaskState == "Stopped")
        {
            throw V10Guard.Conflict("development-autonomous.task_stopped", "F-PLAT",
                "The Autonomous task is stopped; further questions, answers or checkpoints are not accepted.", ctx.TraceId);
        }
    }

    private async Task<StoredAutonomousTask> MutateStoreAsync(Func<AutonomousStore, StoredAutonomousTask> mutation,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store => mutation(store), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredAutonomousTask> ReadOwnedAsync(string taskId, RequestContext ctx,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(store =>
            {
                if (!store.Tasks.TryGetValue(Key(ctx, taskId), out var task) ||
                    !string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("development-autonomous.not_found", "F-PLAT",
                        "The Autonomous task does not exist for this principal.");
                }

                return task;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredAutonomousTask> MutateOwnedAsync(string taskId, RequestContext ctx,
        Func<StoredAutonomousTask, StoredAutonomousTask> mutation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store =>
            {
                if (!store.Tasks.TryGetValue(Key(ctx, taskId), out var task) ||
                    !string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("development-autonomous.not_found", "F-PLAT",
                        "The Autonomous task does not exist for this principal.");
                }

                return mutation(task);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Key(RequestContext ctx, string taskId) => $"{ctx.Principal.PrincipalId}:{taskId}";

    private static AutonomousControlView BuildControlView(StoredAutonomousTask task)
    {
        var stopped = task.TaskState == "Stopped";
        var rule = task.NoAssumptionsSelected ? CombinedNoAssumptionsRule : AutonomousAloneRule;
        var pending = task.Questions.Count(question => question.Status == "Pending");
        var answered = task.Questions.Count(question => question.Status == "Answered");
        var questions = task.Questions.Select(ToQuestionView).ToArray();
        var checkpoints = task.Checkpoints.OrderByDescending(item => item.SavedAt)
            .ThenBy(item => item.CheckpointId, StringComparer.Ordinal)
            .Select(item => new AutonomousCheckpointView(item.CheckpointId, item.SavedAt, item.TaskState,
                item.RequestedScope, item.QuestionCount, item.AnsweredCount, item.Summary)).ToArray();
        var message = stopped
            ? $"Autonomous task {task.TaskId} is stopped; previous questions, saved answers and checkpoints remain associated with the task, and no further questions, answers or checkpoints are accepted."
            : task.NoAssumptionsSelected
                ? $"Autonomous + No Assumptions is selected for ordinary owner-authorised task {task.TaskId}; the combined decision rule asks when a needed decision is uncertain. Question batch is left of Assumptions; {pending} pending and {answered} answered question(s) remain associated with the task."
                : $"Autonomous is selected for ordinary owner-authorised task {task.TaskId}; the effective rule appears in a tinted circled-info strip below enablement with a separate routine-assumption warning. Question batch is left of Assumptions; {pending} pending and {answered} answered question(s) remain associated with the task.";
        return new(
            task.TaskId,
            task.PrincipalId,
            task.Objective,
            task.RequestedScope,
            ScopeWithinOwnerAuthorisation: true,
            OrdinaryOwnerAuthorisedTask: true,
            OffensiveWorkflowsSupported: false,
            task.TaskState,
            stopped,
            task.NoAssumptionsSelected,
            "Autonomous",
            "sparkle",
            "large four-point sparkle with a smaller cross and dot",
            "Autonomous primarily works independently, reduces unnecessary questions and follows clear instructions already given. When a question or approval is necessary, it asks while continuing other independent authorised work; only the work depending on the unresolved answer waits.",
            EnablementButtonLabel: stopped ? "Control stopped" : "Disable Control",
            EnablementButtonEmphasised: true,
            rule,
            AutonomousAloneRule,
            CombinedNoAssumptionsRule,
            DecisionRuleInTintedStripBelowEnablement: true,
            DecisionRuleStripTinted: true,
            DecisionRuleInfoIcon: "info",
            RoutineAssumptionWarningVisible: !task.NoAssumptionsSelected,
            RoutineAssumptionWarning,
            RoutineAssumptionWarningSeparateParagraphBelowStrip: true,
            QuestionBatchLabel: "Question batch",
            QuestionBatchIcon: "message-square",
            QuestionBatchOutlinedSpeechBubble: true,
            AssumptionsLabel: "Assumptions",
            AssumptionsIcon: "lightbulb",
            AssumptionsOutlinedLightBulb: true,
            QuestionBatchLeftOfAssumptions: true,
            TwoButtonRow: true,
            ButtonsVisibleBelowRuleAndWarning: true,
            ButtonsVisibleWithoutHover: true,
            BackToTaskVisibleWithoutHover: true,
            BackToTaskLabel: "Back to task",
            BackToTaskIcon: "arrow-left",
            BackToTaskPosition: "upper-right-of-page-header",
            pending,
            answered,
            questions,
            checkpoints,
            SaveCheckpointLabel: "Save checkpoint",
            StopTaskLabel: "Stop task",
            message,
            DateTimeOffset.UtcNow);
    }

    private static AutonomousQuestionsView BuildQuestionsView(StoredAutonomousTask task)
    {
        var pending = task.Questions.Count(question => question.Status == "Pending");
        var answered = task.Questions.Count(question => question.Status == "Answered");
        var rule = task.NoAssumptionsSelected ? CombinedNoAssumptionsRule : AutonomousAloneRule;
        var questions = task.Questions.Select(ToQuestionView).ToArray();
        var message = task.TaskState == "Stopped"
            ? $"Questions for stopped Autonomous task {task.TaskId} remain visible with saved answers associated with the task; further questions and answers are not accepted."
            : $"Questions opens with the current Autonomous rule in a tinted information strip, followed by the Pending and answered card ({pending} pending, {answered} answered) and Add to question batch. Saved answers remain associated with the task so settled instructions and authorisations are not repeatedly requested. Back to task is at the upper right.";
        return new(
            task.TaskId,
            "Questions",
            BackToTaskLabel: "Back to task",
            BackToTaskIcon: "arrow-left",
            BackToTaskPosition: "upper-right-of-page-header",
            BackToTaskVisibleWithoutHover: true,
            rule,
            CurrentRuleInInformationStrip: true,
            InformationStripTinted: true,
            InformationStripInfoIcon: "info",
            pending,
            answered,
            PendingAndAnsweredCardLabel: "Pending and answered",
            PendingAndAnsweredCardShownAboveAdd: true,
            questions,
            AddToQuestionBatchLabel: "Add to question batch",
            AddToQuestionBatchIcon: "plus",
            AddQuestionFieldsAboveAction: true,
            DecisionTextLabel: "Decision",
            WaitingWorkLabel: "Waiting work",
            StatusAboveAnswerField: true,
            AnswerFieldAboveSaveAnswerButton: true,
            message,
            DateTimeOffset.UtcNow);
    }

    private static AutonomousQuestionView ToQuestionView(StoredAutonomousQuestion question)
    {
        var answered = question.Status == "Answered";
        return new(
            question.QuestionId,
            question.DecisionText,
            question.WaitingWork,
            question.Status,
            question.Status,
            question.Answer,
            AnswerSaved: answered,
            SettledInstructionRetainedWithTask: answered,
            StatusAboveAnswerField: true,
            AnswerFieldAboveSaveAnswerButton: true,
            AnswerFieldLabel: "Your answer",
            SaveAnswerLabel: "Save answer",
            question.AnsweredAt ?? question.At);
    }

    private async Task AuditAsync(string action, RequestContext ctx, string taskId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(taskId, ctx.Principal.PrincipalId, "development.autonomous"),
                ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class AutonomousStore
    {
        public Dictionary<string, StoredAutonomousTask> Tasks { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredAutonomousTask
    {
        public string TaskId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Objective { get; set; } = string.Empty;
        public string RequestedScope { get; set; } = string.Empty;
        public string DetailedSpecification { get; set; } = string.Empty;
        public bool NoAssumptionsSelected { get; set; }
        public string TaskState { get; set; } = "Active";
        public List<StoredAutonomousQuestion> Questions { get; set; } = [];
        public List<StoredAutonomousCheckpoint> Checkpoints { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredAutonomousQuestion
    {
        public string QuestionId { get; set; } = string.Empty;
        public string DecisionText { get; set; } = string.Empty;
        public string WaitingWork { get; set; } = string.Empty;
        public string Status { get; set; } = "Pending";
        public string Answer { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
        public DateTimeOffset? AnsweredAt { get; set; }
    }

    private sealed class StoredAutonomousCheckpoint
    {
        public string CheckpointId { get; set; } = string.Empty;
        public DateTimeOffset SavedAt { get; set; }
        public string TaskState { get; set; } = "Active";
        public string RequestedScope { get; set; } = string.Empty;
        public int QuestionCount { get; set; }
        public int AnsweredCount { get; set; }
        public string Summary { get; set; } = string.Empty;
    }
}
