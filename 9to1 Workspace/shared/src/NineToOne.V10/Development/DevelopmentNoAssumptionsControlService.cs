using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Canonical No Assumptions Control for ordinary owner-authorised
/// tasks only: clarification rule, batched questions, Received versus Applied
/// answer lifecycle, eligible affected work, previous plan revision retention
/// and stopping. No offensive workflow capability is exposed.</summary>
public sealed class DevelopmentNoAssumptionsControlService : IDevelopmentNoAssumptionsControlService
{
    private const string RuleWithoutAutonomous =
        "When Autonomous is not also selected, ask whenever a needed decision is uncertain instead of silently choosing an answer; batch related questions, preferably at the beginning, and wait only on work that depends on the unresolved answer.";
    private const string CombinedAutonomousRule =
        "Work independently while asking whenever a needed decision is uncertain instead of silently choosing an answer; batch related questions and continue other independent authorised work.";
    private static readonly string[] StepStates = ["unfinished", "completed-evidence", "deferred"];

    private readonly JsonState<NoAssumptionsStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DevelopmentNoAssumptionsControlService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<NoAssumptionsStore>(rootDirectory, "development.no-assumptions");
        _audit = audit;
    }

    public async Task<NoAssumptionsControlView> StartAsync(NoAssumptionsTaskStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.Objective) || string.IsNullOrWhiteSpace(request.RequestedScope) ||
            request.PlanSteps is null || request.PlanSteps.Count == 0)
        {
            throw V10Guard.Validation("development-no-assumptions.task_invalid", "F-PLAT",
                "No Assumptions requires an ordinary task identity, objective, requested scope and plan steps.");
        }

        var taskId = request.TaskId.Trim();
        var key = Key(ctx, taskId);
        var steps = new List<StoredNoAssumptionsPlanStep>();
        foreach (var input in request.PlanSteps)
        {
            if (input is null || string.IsNullOrWhiteSpace(input.StepId) || string.IsNullOrWhiteSpace(input.Title))
            {
                throw V10Guard.Validation("development-no-assumptions.task_invalid", "F-PLAT",
                    "Every plan step requires an identity and title.");
            }

            var state = NormalizeStepState(input.State);
            if (steps.Any(step => string.Equals(step.StepId, input.StepId.Trim(), StringComparison.Ordinal)))
            {
                throw V10Guard.Validation("development-no-assumptions.task_invalid", "F-PLAT",
                    "Plan step identities must be distinct.");
            }

            steps.Add(new StoredNoAssumptionsPlanStep
            {
                StepId = input.StepId.Trim(),
                Title = input.Title.Trim(),
                State = state,
                Revision = 1
            });
        }

        var stored = await MutateStoreAsync(store =>
        {
            if (store.Tasks.ContainsKey(key))
            {
                throw V10Guard.Conflict("development-no-assumptions.task_exists", "F-PLAT",
                    "A No Assumptions task with this identity already exists.", ctx.TraceId);
            }

            var now = DateTimeOffset.UtcNow;
            var created = new StoredNoAssumptionsTask
            {
                TaskId = taskId,
                PrincipalId = ctx.Principal.PrincipalId,
                Objective = request.Objective.Trim(),
                RequestedScope = request.RequestedScope.Trim(),
                DetailedSpecification = request.DetailedSpecification?.Trim() ?? string.Empty,
                AutonomousSelected = request.AutonomousSelected,
                TaskState = "Active",
                PlanSteps = steps,
                At = now
            };
            store.Tasks[key] = created;
            return created;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_no_assumptions.started", ctx, stored.TaskId, stored.TaskState, ct)
            .ConfigureAwait(false);
        return BuildControlView(stored);
    }

    public async Task<NoAssumptionsControlView> OpenAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        return BuildControlView(await ReadOwnedAsync(taskId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<NoAssumptionsQuestionBatchView> OpenQuestionBatchAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        return BuildBatchView(await ReadOwnedAsync(taskId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<NoAssumptionsQuestionBatchView> AddQuestionAsync(NoAssumptionsQuestionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.Decision) || string.IsNullOrWhiteSpace(request.DependentWork))
        {
            throw V10Guard.Validation("development-no-assumptions.question_invalid", "F-PLAT",
                "A question must name the uncertain decision and the dependent work that waits for it.");
        }

        var updated = await MutateOwnedAsync(request.TaskId.Trim(), ctx, task =>
        {
            EnsureActive(task, ctx);
            if (task.Questions.Any(question => string.Equals(question.Decision, request.Decision.Trim(),
                    StringComparison.OrdinalIgnoreCase)))
            {
                throw V10Guard.Conflict("development-no-assumptions.question_exists", "F-PLAT",
                    "A question with this uncertain decision already exists for the task.", ctx.TraceId);
            }

            task.Questions.Add(new StoredNoAssumptionsQuestion
            {
                QuestionId = $"no-assumptions-question-{Guid.NewGuid():N}",
                Decision = request.Decision.Trim(),
                DependentWork = request.DependentWork.Trim(),
                Status = "Pending",
                Answer = string.Empty,
                AnswerRevision = 0,
                At = DateTimeOffset.UtcNow
            });
            task.At = DateTimeOffset.UtcNow;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_no_assumptions.question_added", ctx, updated.TaskId,
            updated.Questions[^1].QuestionId, ct).ConfigureAwait(false);
        return BuildBatchView(updated);
    }

    public async Task<NoAssumptionsQuestionBatchView> SaveAnswerAsync(NoAssumptionsAnswerRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.QuestionId) || string.IsNullOrWhiteSpace(request.Answer))
        {
            throw V10Guard.Validation("development-no-assumptions.answer_invalid", "F-PLAT",
                "Saving an answer requires task identity, question identity and a non-empty answer.");
        }

        var updated = await MutateOwnedAsync(request.TaskId.Trim(), ctx, task =>
        {
            EnsureActive(task, ctx);
            var question = FindQuestion(task, request.QuestionId.Trim());
            if (question.Status == "Applied")
            {
                throw V10Guard.Conflict("development-no-assumptions.answer_already_applied", "F-PLAT",
                    "The answer is already Applied; the applied entry preserves the original answer and replaces the answer form.", ctx.TraceId);
            }

            question.Answer = request.Answer.Trim();
            question.AnswerRevision++;
            question.Status = "Received";
            question.ReceivedAt = DateTimeOffset.UtcNow;
            task.At = DateTimeOffset.UtcNow;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_no_assumptions.answer_saved", ctx, updated.TaskId,
            request.QuestionId.Trim(), ct).ConfigureAwait(false);
        return BuildBatchView(updated);
    }

    public async Task<NoAssumptionsControlView> ResumeWorkAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, task =>
        {
            EnsureActive(task, ctx);
            task.TaskState = "Active";
            task.WorkResumedCount++;
            task.At = DateTimeOffset.UtcNow;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_no_assumptions.work_resumed", ctx, updated.TaskId, updated.TaskState, ct)
            .ConfigureAwait(false);
        return BuildControlView(updated);
    }

    public async Task<NoAssumptionsControlView> ApplyAnswerAsync(NoAssumptionsApplyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.QuestionId) || request.AnswerRevision <= 0 ||
            string.IsNullOrWhiteSpace(request.AffectedWork) ||
            string.IsNullOrWhiteSpace(request.ResultingInstruction))
        {
            throw V10Guard.Validation("development-no-assumptions.application_invalid", "F-PLAT",
                "Applying an answer requires task/question identities, the current answer revision, affected work and the resulting instruction or decision.");
        }

        var updated = await MutateOwnedAsync(request.TaskId.Trim(), ctx, task =>
        {
            EnsureActive(task, ctx);
            var question = FindQuestion(task, request.QuestionId.Trim());
            if (question.Status == "Applied")
            {
                throw V10Guard.Conflict("development-no-assumptions.answer_already_applied", "F-PLAT",
                    "The answer is already Applied and its form has been replaced by the applied entry.", ctx.TraceId);
            }

            if (question.Status != "Received" || question.AnswerRevision == 0)
            {
                throw V10Guard.Conflict("development-no-assumptions.answer_required", "F-PLAT",
                    "Apply answer requires a saved Received answer first.", ctx.TraceId);
            }

            if (request.AnswerRevision != question.AnswerRevision)
            {
                throw V10Guard.Conflict("development-no-assumptions.stale_answer_revision", "F-PLAT",
                    "The answer revision is stale; apply the current Received answer revision.", ctx.TraceId);
            }

            var affected = request.AffectedWork.Trim();
            var instruction = request.ResultingInstruction.Trim();
            StoredNoAssumptionsPlanStep? step = null;
            if (!string.Equals(affected, "Task decision", StringComparison.Ordinal))
            {
                step = task.PlanSteps.FirstOrDefault(item => string.Equals(item.StepId, affected, StringComparison.Ordinal));
                if (step is null || step.State != "unfinished")
                {
                    throw V10Guard.Validation("development-no-assumptions.affected_work_ineligible", "F-PLAT",
                        "Affected work must be Task decision or an eligible unfinished plan step; completed evidence and deferred work cannot be changed through this action.");
                }
            }

            var now = DateTimeOffset.UtcNow;
            if (step is not null)
            {
                question.AppliedPreviousPlanRevision = step.Revision;
                step.Revision++;
                step.ResultingInstruction = instruction;
                question.AppliedAffectedWork = step.StepId;
                question.AppliedInstruction = instruction;
            }
            else
            {
                question.LinkedTaskDecisionId = $"task-decision-{Guid.NewGuid():N}";
                question.AppliedAffectedWork = "Task decision";
                question.AppliedInstruction = instruction;
            }

            question.Status = "Applied";
            question.AppliedAt = now;
            task.At = now;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_no_assumptions.answer_applied", ctx, updated.TaskId,
            request.QuestionId.Trim(), ct).ConfigureAwait(false);
        return BuildControlView(updated);
    }

    public async Task<NoAssumptionsControlView> SaveCheckpointAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, task =>
        {
            EnsureActive(task, ctx);
            var now = DateTimeOffset.UtcNow;
            var received = task.Questions.Count(question => question.Status == "Received");
            var applied = task.Questions.Count(question => question.Status == "Applied");
            task.Checkpoints.Add(new StoredNoAssumptionsCheckpoint
            {
                CheckpointId = $"no-assumptions-checkpoint-{Guid.NewGuid():N}",
                SavedAt = now,
                TaskState = task.TaskState,
                RequestedScope = task.RequestedScope,
                QuestionCount = task.Questions.Count,
                ReceivedCount = received,
                AppliedCount = applied,
                Summary = $"No Assumptions checkpoint retains task state {task.TaskState}, scope '{task.RequestedScope}', {task.PlanSteps.Count} plan step(s), {task.Questions.Count} question(s), {received} received and {applied} applied answer(s)."
            });
            task.At = now;
            return task;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_no_assumptions.checkpoint_saved", ctx, updated.TaskId,
            updated.Checkpoints[^1].CheckpointId, ct).ConfigureAwait(false);
        return BuildControlView(updated);
    }

    public async Task<NoAssumptionsControlView> StopTaskAsync(string taskId, RequestContext ctx,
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
        await AuditAsync("development_no_assumptions.stopped", ctx, updated.TaskId, updated.TaskState, ct)
            .ConfigureAwait(false);
        return BuildControlView(updated);
    }

    private static void EnsureActive(StoredNoAssumptionsTask task, RequestContext ctx)
    {
        if (task.TaskState == "Stopped")
        {
            throw V10Guard.Conflict("development-no-assumptions.task_stopped", "F-PLAT",
                "The No Assumptions task is stopped; further questions, answers, applications, resumes or checkpoints are not accepted.", ctx.TraceId);
        }
    }

    private static StoredNoAssumptionsQuestion FindQuestion(StoredNoAssumptionsTask task, string questionId) =>
        task.Questions.FirstOrDefault(question => string.Equals(question.QuestionId, questionId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("development-no-assumptions.question_not_found", "F-PLAT",
            "The question does not exist in this No Assumptions task.");

    private static string NormalizeStepState(string? value)
    {
        var match = StepStates.FirstOrDefault(state =>
            string.Equals(state, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("development-no-assumptions.task_invalid", "F-PLAT",
            "Plan step state must be unfinished, completed-evidence or deferred.");
    }

    private async Task<StoredNoAssumptionsTask> MutateStoreAsync(Func<NoAssumptionsStore, StoredNoAssumptionsTask> mutation,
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

    private async Task<StoredNoAssumptionsTask> ReadOwnedAsync(string taskId, RequestContext ctx,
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
                    throw V10Guard.NotFound("development-no-assumptions.not_found", "F-PLAT",
                        "The No Assumptions task does not exist for this principal.");
                }

                return task;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredNoAssumptionsTask> MutateOwnedAsync(string taskId, RequestContext ctx,
        Func<StoredNoAssumptionsTask, StoredNoAssumptionsTask> mutation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store =>
            {
                if (!store.Tasks.TryGetValue(Key(ctx, taskId), out var task) ||
                    !string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("development-no-assumptions.not_found", "F-PLAT",
                        "The No Assumptions task does not exist for this principal.");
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

    private static string RuleFor(StoredNoAssumptionsTask task) =>
        task.AutonomousSelected ? CombinedAutonomousRule : RuleWithoutAutonomous;

    private static List<string> EligibleAffectedWork(StoredNoAssumptionsTask task) =>
        new[] { "Task decision" }.Concat(task.PlanSteps.Where(step => step.State == "unfinished")
            .Select(step => step.StepId)).ToList();

    private static NoAssumptionsPlanStepView ToStepView(StoredNoAssumptionsPlanStep step) =>
        new(step.StepId, step.Title, step.State, step.Revision, step.State == "unfinished",
            step.ResultingInstruction);

    private static NoAssumptionsQuestionView ToQuestionView(StoredNoAssumptionsTask task, StoredNoAssumptionsQuestion question)
    {
        var applied = question.Status == "Applied";
        var received = question.Status == "Received";
        var options = EligibleAffectedWork(task);
        return new(
            question.QuestionId,
            question.Decision,
            question.DependentWork,
            question.Status,
            question.Status,
            question.Answer,
            question.AnswerRevision,
            AnswerRecordedAsReceived: received || applied,
            ReceivedDistinctFromApplied: true,
            SavedAnswerLabel: "Saved answer",
            RetainedAnswerBelowSavedAnswer: received || applied,
            StatusAboveAnswerField: true,
            AnswerFieldMultiline: true,
            AnswerFieldAboveSaveButton: true,
            AnswerFieldLabel: "Your answer",
            SaveAnswerLabel: "Save answer",
            ApplicationFormVisible: received && !applied,
            AffectedWorkLabel: "Affected work",
            options,
            SelectedAffectedWork: applied ? question.AppliedAffectedWork : string.Empty,
            ResultingInstructionLabel: "Resulting instruction or decision",
            ResultingInstruction: applied ? question.AppliedInstruction : string.Empty,
            ApplyAnswerLabel: "Apply answer",
            ApplyAnswerButtonVisible: received && !applied,
            AppliedEntryVisible: applied,
            ApplicationFormReplacedByAppliedEntry: applied,
            AppliedAffectedWork: applied ? question.AppliedAffectedWork : string.Empty,
            AppliedInstruction: applied ? question.AppliedInstruction : string.Empty,
            question.AppliedPreviousPlanRevision,
            question.LinkedTaskDecisionId,
            OriginalAnswerPreserved: applied,
            FieldsBadgesAndButtonsVisibleWithoutHover: true,
            question.At,
            question.AppliedAt);
    }

    private static NoAssumptionsControlView BuildControlView(StoredNoAssumptionsTask task)
    {
        var stopped = task.TaskState == "Stopped";
        var rule = RuleFor(task);
        var questions = task.Questions.Select(question => ToQuestionView(task, question)).ToArray();
        var steps = task.PlanSteps.Select(ToStepView).ToArray();
        var checkpoints = task.Checkpoints.OrderByDescending(item => item.SavedAt)
            .ThenBy(item => item.CheckpointId, StringComparer.Ordinal)
            .Select(item => new NoAssumptionsCheckpointView(item.CheckpointId, item.SavedAt, item.TaskState,
                item.RequestedScope, item.QuestionCount, item.ReceivedCount, item.AppliedCount, item.Summary)).ToArray();
        var pending = task.Questions.Count(question => question.Status == "Pending");
        var received = task.Questions.Count(question => question.Status == "Received");
        var applied = task.Questions.Count(question => question.Status == "Applied");
        var message = stopped
            ? $"No Assumptions task {task.TaskId} is stopped; previous questions, received/applied answers, plan revisions and checkpoints remain associated with the task, and no further work is accepted."
            : $"No Assumptions Control detail for ordinary owner-authorised task {task.TaskId}: effective clarification rule sits in a tinted circled-info strip below enablement, with Question batch left of Assumptions; {pending} pending, {received} received and {applied} applied answer(s). Received stays distinct from Applied: starting or resuming work alone does not apply an answer; Apply answer records the resulting instruction against eligible unfinished affected work or creates a linked task decision.";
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
            task.AutonomousSelected,
            "No Assumptions",
            "message-circle",
            "single rounded speech-bubble outline",
            "When Autonomous is not also selected, No Assumptions asks whenever a needed decision is uncertain instead of silently choosing an answer; related questions are batched, preferably at the beginning, and only dependent work waits.",
            EnablementButtonLabel: stopped ? "Control stopped" : "Disable Control",
            EnablementButtonEmphasised: true,
            rule,
            RuleWithoutAutonomous,
            CombinedAutonomousRule,
            ClarificationRuleInTintedStripBelowEnablement: true,
            ClarificationStripTinted: true,
            ClarificationInfoIcon: "info",
            QuestionBatchLabel: "Question batch",
            QuestionBatchIcon: "message-square",
            QuestionBatchOutlinedSpeechBubble: true,
            AssumptionsLabel: "Assumptions",
            AssumptionsIcon: "lightbulb",
            AssumptionsOutlinedLightBulb: true,
            QuestionBatchLeftOfAssumptions: true,
            TwoButtonRow: true,
            ButtonsVisibleBelowRule: true,
            ButtonsVisibleWithoutHover: true,
            BackToTaskVisibleWithoutHover: true,
            BackToTaskLabel: "Back to task",
            BackToTaskIcon: "arrow-left",
            BackToTaskPosition: "upper-right-of-page-header",
            pending,
            received,
            applied,
            questions,
            steps,
            checkpoints,
            SaveCheckpointLabel: "Save checkpoint",
            StopTaskLabel: "Stop task",
            message,
            DateTimeOffset.UtcNow);
    }

    private static NoAssumptionsQuestionBatchView BuildBatchView(StoredNoAssumptionsTask task)
    {
        var pending = task.Questions.Count(question => question.Status == "Pending");
        var received = task.Questions.Count(question => question.Status == "Received");
        var applied = task.Questions.Count(question => question.Status == "Applied");
        var questions = task.Questions.Select(question => ToQuestionView(task, question)).ToArray();
        var steps = task.PlanSteps.Select(ToStepView).ToArray();
        var message = task.TaskState == "Stopped"
            ? $"Question batch for stopped No Assumptions task {task.TaskId} remains visible with retained saved answers and applied entries; further questions and answers are not accepted."
            : $"Question batch shows each uncertain decision, dependent work and state badge above the multiline Your answer field and Save answer button. Saved answers show their retained text beneath Saved answer and remain Received, distinct from Applied, until Apply answer records the resulting instruction against Task decision or an eligible unfinished step. Applied entries replace the application form with the affected work and resulting instruction while preserving the original answer; completed evidence, deferred work and stale answer revisions are rejected.";
        return new(
            task.TaskId,
            "Question batch",
            BackToTaskLabel: "Back to task",
            BackToTaskIcon: "arrow-left",
            BackToTaskPosition: "upper-right-of-page-header",
            BackToTaskVisibleWithoutHover: true,
            RuleFor(task),
            CurrentRuleInInformationStrip: true,
            InformationStripTinted: true,
            InformationStripInfoIcon: "info",
            pending,
            received,
            applied,
            questions,
            steps,
            StatusAboveAnswerField: true,
            AnswerFieldMultiline: true,
            AnswerFieldAboveSaveAnswerButton: true,
            AnswerFieldLabel: "Your answer",
            SaveAnswerLabel: "Save answer",
            AffectedWorkLabel: "Affected work",
            ResultingInstructionLabel: "Resulting instruction or decision",
            ApplyAnswerLabel: "Apply answer",
            FieldsBadgesAndButtonsVisibleWithoutHover: true,
            message,
            DateTimeOffset.UtcNow);
    }

    private async Task AuditAsync(string action, RequestContext ctx, string taskId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(taskId, ctx.Principal.PrincipalId, "development.no-assumptions"),
                ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class NoAssumptionsStore
    {
        public Dictionary<string, StoredNoAssumptionsTask> Tasks { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredNoAssumptionsTask
    {
        public string TaskId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Objective { get; set; } = string.Empty;
        public string RequestedScope { get; set; } = string.Empty;
        public string DetailedSpecification { get; set; } = string.Empty;
        public bool AutonomousSelected { get; set; }
        public string TaskState { get; set; } = "Active";
        public int WorkResumedCount { get; set; }
        public List<StoredNoAssumptionsPlanStep> PlanSteps { get; set; } = [];
        public List<StoredNoAssumptionsQuestion> Questions { get; set; } = [];
        public List<StoredNoAssumptionsCheckpoint> Checkpoints { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredNoAssumptionsPlanStep
    {
        public string StepId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string State { get; set; } = "unfinished";
        public int Revision { get; set; } = 1;
        public string? ResultingInstruction { get; set; }
    }

    private sealed class StoredNoAssumptionsQuestion
    {
        public string QuestionId { get; set; } = string.Empty;
        public string Decision { get; set; } = string.Empty;
        public string DependentWork { get; set; } = string.Empty;
        public string Status { get; set; } = "Pending";
        public string Answer { get; set; } = string.Empty;
        public int AnswerRevision { get; set; }
        public DateTimeOffset At { get; set; }
        public DateTimeOffset? ReceivedAt { get; set; }
        public DateTimeOffset? AppliedAt { get; set; }
        public string AppliedAffectedWork { get; set; } = string.Empty;
        public string AppliedInstruction { get; set; } = string.Empty;
        public int? AppliedPreviousPlanRevision { get; set; }
        public string? LinkedTaskDecisionId { get; set; }
    }

    private sealed class StoredNoAssumptionsCheckpoint
    {
        public string CheckpointId { get; set; } = string.Empty;
        public DateTimeOffset SavedAt { get; set; }
        public string TaskState { get; set; } = "Active";
        public string RequestedScope { get; set; } = string.Empty;
        public int QuestionCount { get; set; }
        public int ReceivedCount { get; set; }
        public int AppliedCount { get; set; }
        public string Summary { get; set; } = string.Empty;
    }
}
