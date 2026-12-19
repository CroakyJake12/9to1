using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Question cards/rows, detail answers with Received/Applied
/// visibility, review after changed/withdrawn questions and separate action
/// approval reviews. Closing a view never counts as an answer or permission.</summary>
public sealed class QuestionApprovalService : IQuestionApprovalService
{
    private const string PendingBadge = "Pending answer";

    private readonly JsonState<QuestionApprovalStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public QuestionApprovalService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<QuestionApprovalStore>(rootDirectory, "intel.questions-approvals");
        _audit = audit;
    }

    public async Task<QuestionState> RaiseQuestionAsync(QuestionRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.QuestionId, nameof(request.QuestionId));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.ConversationId, nameof(request.ConversationId));
        V10Guard.Required(request.Question, nameof(request.Question));
        V10Guard.Required(request.AffectedWork, nameof(request.AffectedWork));
        V10Guard.NotNull(request.Choices, nameof(request.Choices));
        if (request.Choices.Count == 0 && !request.AllowWrittenAnswer)
        {
            throw V10Guard.Validation("question.options_required", "F-INTEL",
                "A question needs visible choices or a labelled written-answer field.");
        }

        var state = new StoredQuestion
        {
            QuestionId = request.QuestionId,
            PrincipalId = ctx.Principal.PrincipalId,
            TaskId = request.TaskId,
            ConversationId = request.ConversationId,
            Question = request.Question,
            AffectedWork = request.AffectedWork,
            Choices = request.Choices.Distinct(StringComparer.Ordinal).ToArray(),
            AllowWrittenAnswer = request.AllowWrittenAnswer,
            State = "pending",
            Pending = true,
            ViewOpen = false,
            CountsAsAnswer = false,
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Questions.ContainsKey(state.QuestionId))
                {
                    throw V10Guard.Conflict("question.exists", "F-INTEL",
                        "A question with this identity already exists.", ctx.TraceId);
                }

                persisted.Questions[state.QuestionId] = state;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("question.raised", ctx, state.QuestionId, "pending", ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<QuestionState> InspectQuestionAsync(string questionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(questionId, nameof(questionId));
        return ToState(await ReadOwnedQuestionAsync(questionId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<QuestionState> OpenQuestionViewAsync(string questionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(questionId, nameof(questionId));
        var state = await MutateOwnedQuestionAsync(questionId, ctx, current =>
        {
            current.ViewOpen = true;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<QuestionState> CloseQuestionViewAsync(string questionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(questionId, nameof(questionId));
        var state = await MutateOwnedQuestionAsync(questionId, ctx, current =>
        {
            current.ViewOpen = false;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("question.view_closed", ctx, questionId, state.State, ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<QuestionState> SubmitChoiceAsync(string questionId, string choice, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(questionId, nameof(questionId));
        V10Guard.Required(choice, nameof(choice));
        var state = await MutateOwnedQuestionAsync(questionId, ctx, current =>
        {
            if (!current.Choices.Contains(choice, StringComparer.Ordinal))
            {
                throw V10Guard.Validation("question.choice_invalid", "F-INTEL",
                    "The submitted choice must be one of the visible choices for this question.");
            }

            return Answer(current, choice);
        }, ct).ConfigureAwait(false);
        await AuditAsync("question.answer_received", ctx, questionId, "received", ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<QuestionState> SubmitWrittenAnswerAsync(string questionId, string answer,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(questionId, nameof(questionId));
        V10Guard.Required(answer, nameof(answer));
        var state = await MutateOwnedQuestionAsync(questionId, ctx, current =>
        {
            if (!current.AllowWrittenAnswer)
            {
                throw V10Guard.Validation("question.written_answer_not_allowed", "F-INTEL",
                    "This question does not show a written-answer field.");
            }

            return Answer(current, answer);
        }, ct).ConfigureAwait(false);
        await AuditAsync("question.written_answer_received", ctx, questionId, "received", ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<QuestionState> ApplyAnswerAsync(string questionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(questionId, nameof(questionId));
        var state = await MutateOwnedQuestionAsync(questionId, ctx, current =>
        {
            if (string.IsNullOrWhiteSpace(current.EnteredAnswer) || current.AnswerState != "received")
            {
                throw V10Guard.Conflict("question.answer_required", "F-INTEL",
                    "Only a received answer can be marked Applied by the agent.", ctx.TraceId);
            }

            current.State = "applied";
            current.AnswerState = "applied";
            current.Pending = false;
            current.ReceivedVisible = true;
            current.AppliedVisible = true;
            current.CountsAsAnswer = true;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("question.answer_applied", ctx, questionId, "applied", ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<QuestionState> ChangeQuestionAsync(string questionId, string newQuestion, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(questionId, nameof(questionId));
        V10Guard.Required(newQuestion, nameof(newQuestion));
        V10Guard.Required(reason, nameof(reason));
        var state = await MutateOwnedQuestionAsync(questionId, ctx, current =>
        {
            current.Question = newQuestion;
            return NeedsReview(current, reason);
        }, ct).ConfigureAwait(false);
        await AuditAsync("question.changed", ctx, questionId, state.State, ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<QuestionState> WithdrawQuestionAsync(string questionId, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(questionId, nameof(questionId));
        V10Guard.Required(reason, nameof(reason));
        var state = await MutateOwnedQuestionAsync(questionId, ctx, current => NeedsReview(current, reason), ct).ConfigureAwait(false);
        await AuditAsync("question.withdrawn", ctx, questionId, state.State, ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<ActionApprovalState> RequestActionApprovalAsync(ActionApprovalRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ApprovalId, nameof(request.ApprovalId));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.ExactTarget, nameof(request.ExactTarget));
        V10Guard.Required(request.ProposedEffect, nameof(request.ProposedEffect));
        var approval = new StoredApproval
        {
            ApprovalId = request.ApprovalId,
            PrincipalId = ctx.Principal.PrincipalId,
            TaskId = request.TaskId,
            ExactTarget = request.ExactTarget,
            ProposedEffect = request.ProposedEffect,
            State = "pending",
            DecisionPending = true,
            ViewOpen = true,
            CountsAsPermission = false,
            CountsAsAnswer = false,
            Message = "Action approval is a separate review of the exact target and proposed effect.",
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Approvals.ContainsKey(approval.ApprovalId))
                {
                    throw V10Guard.Conflict("approval.exists", "F-INTEL",
                        "An action approval with this identity already exists.", ctx.TraceId);
                }

                persisted.Approvals[approval.ApprovalId] = approval;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("approval.requested", ctx, approval.ApprovalId, "pending", ct).ConfigureAwait(false);
        return ToApproval(approval);
    }

    public async Task<ActionApprovalState> InspectActionApprovalAsync(string approvalId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(approvalId, nameof(approvalId));
        return ToApproval(await ReadOwnedApprovalAsync(approvalId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<ActionApprovalState> OpenActionApprovalViewAsync(string approvalId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(approvalId, nameof(approvalId));
        var approval = await MutateOwnedApprovalAsync(approvalId, ctx, current =>
        {
            current.ViewOpen = true;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        return ToApproval(approval);
    }

    public async Task<ActionApprovalState> CloseActionApprovalViewAsync(string approvalId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(approvalId, nameof(approvalId));
        var approval = await MutateOwnedApprovalAsync(approvalId, ctx, current =>
        {
            current.ViewOpen = false;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("approval.view_closed", ctx, approvalId, approval.State, ct).ConfigureAwait(false);
        return ToApproval(approval);
    }

    public async Task<ActionApprovalState> DecideActionApprovalAsync(string approvalId, bool approved,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(approvalId, nameof(approvalId));
        var approval = await MutateOwnedApprovalAsync(approvalId, ctx, current =>
        {
            if (!current.DecisionPending)
            {
                throw V10Guard.Conflict("approval.already_decided", "F-INTEL",
                    "The action approval decision is no longer pending.", ctx.TraceId);
            }

            current.State = approved ? "approved" : "denied";
            current.DecisionPending = false;
            current.CountsAsPermission = approved;
            current.CountsAsAnswer = false;
            current.Message = approved
                ? "The separate action approval was approved for the exact target and proposed effect."
                : "The separate action approval was denied; no permission was granted.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("approval.decided", ctx, approvalId, approval.State, ct).ConfigureAwait(false);
        return ToApproval(approval);
    }

    private static StoredQuestion Answer(StoredQuestion current, string answer)
    {
        if (current.State is "withdrawn" or "needs-review")
        {
            throw V10Guard.Conflict("question.needs_review", "F-INTEL",
                "A changed or withdrawn question needs review before its answer can be replaced.", null);
        }

        current.EnteredAnswer = answer;
        current.AnswerState = "received";
        current.State = "answered";
        current.Pending = false;
        current.ReceivedVisible = true;
        current.AppliedVisible = false;
        current.ReviewExplanation = null;
        current.CountsAsAnswer = true;
        current.At = DateTimeOffset.UtcNow;
        return current;
    }

    private static StoredQuestion NeedsReview(StoredQuestion current, string reason)
    {
        current.Pending = false;
        if (!string.IsNullOrWhiteSpace(current.EnteredAnswer))
        {
            current.State = "needs-review";
            current.AnswerState = "needs-review";
            current.ReceivedVisible = false;
            current.AppliedVisible = false;
            current.CountsAsAnswer = false;
            current.ReviewExplanation = "The question changed or was withdrawn; the entered answer was retained and needs review before it can be applied. Reason: " + reason;
        }
        else
        {
            current.State = "withdrawn";
            current.AnswerState = null;
            current.ReviewExplanation = "No answer was entered before the question changed or was withdrawn. Reason: " + reason;
        }

        current.ChangeReason = reason;
        current.At = DateTimeOffset.UtcNow;
        return current;
    }

    private static QuestionState ToState(StoredQuestion state) =>
        new(
            state.QuestionId,
            state.PrincipalId,
            state.TaskId,
            state.ConversationId,
            state.Question,
            state.AffectedWork,
            state.Choices,
            state.AllowWrittenAnswer,
            state.State,
            state.Pending,
            state.Pending ? PendingBadge : state.State,
            state.ViewOpen,
            $"Question: {state.Question} [{state.State}]",
            $"Questions/{state.TaskId}/{state.QuestionId}: {state.Question} [{state.State}]",
            state.EnteredAnswer,
            state.AnswerState,
            state.ReceivedVisible,
            state.AppliedVisible,
            state.ReviewExplanation,
            state.ChangeReason,
            state.CountsAsAnswer,
            state.At);

    private static ActionApprovalState ToApproval(StoredApproval approval) =>
        new(
            approval.ApprovalId,
            approval.PrincipalId,
            approval.TaskId,
            approval.ExactTarget,
            approval.ProposedEffect,
            approval.State,
            approval.DecisionPending,
            approval.ViewOpen,
            approval.CountsAsPermission,
            approval.CountsAsAnswer,
            approval.Message,
            approval.At);

    private async Task<StoredQuestion> ReadOwnedQuestionAsync(string questionId, RequestContext ctx, CancellationToken ct)
    {
        var state = await _state.ReadAsync(persisted =>
            persisted.Questions.TryGetValue(questionId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (state is null)
        {
            throw V10Guard.NotFound("question.not_found", "F-INTEL", "The question does not exist.");
        }

        if (!string.Equals(state.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("question.permission_denied", "F-INTEL",
                "The question belongs to another principal.", ctx.TraceId);
        }

        return state;
    }

    private async Task<StoredQuestion> MutateOwnedQuestionAsync(string questionId, RequestContext ctx,
        Func<StoredQuestion, StoredQuestion> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Questions.TryGetValue(questionId, out var current))
                {
                    throw V10Guard.NotFound("question.not_found", "F-INTEL", "The question does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("question.permission_denied", "F-INTEL",
                        "The question belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Questions[questionId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredApproval> ReadOwnedApprovalAsync(string approvalId, RequestContext ctx,
        CancellationToken ct)
    {
        var approval = await _state.ReadAsync(persisted =>
            persisted.Approvals.TryGetValue(approvalId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (approval is null)
        {
            throw V10Guard.NotFound("approval.not_found", "F-INTEL", "The action approval does not exist.");
        }

        if (!string.Equals(approval.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("question.permission_denied", "F-INTEL",
                "The action approval belongs to another principal.", ctx.TraceId);
        }

        return approval;
    }

    private async Task<StoredApproval> MutateOwnedApprovalAsync(string approvalId, RequestContext ctx,
        Func<StoredApproval, StoredApproval> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Approvals.TryGetValue(approvalId, out var current))
                {
                    throw V10Guard.NotFound("approval.not_found", "F-INTEL", "The action approval does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("question.permission_denied", "F-INTEL",
                        "The action approval belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Approvals[approvalId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string targetId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(targetId, ctx.Principal.PrincipalId, "question.review"), ctx.Principal.PrincipalId,
                ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class QuestionApprovalStore
    {
        public Dictionary<string, StoredQuestion> Questions { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredApproval> Approvals { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredQuestion
    {
        public string QuestionId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string TaskId { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string Question { get; set; } = string.Empty;
        public string AffectedWork { get; set; } = string.Empty;
        public IReadOnlyList<string> Choices { get; set; } = [];
        public bool AllowWrittenAnswer { get; set; }
        public string State { get; set; } = "pending";
        public bool Pending { get; set; } = true;
        public bool ViewOpen { get; set; }
        public string? EnteredAnswer { get; set; }
        public string? AnswerState { get; set; }
        public bool ReceivedVisible { get; set; }
        public bool AppliedVisible { get; set; }
        public string? ReviewExplanation { get; set; }
        public string? ChangeReason { get; set; }
        public bool CountsAsAnswer { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredApproval
    {
        public string ApprovalId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string TaskId { get; set; } = string.Empty;
        public string ExactTarget { get; set; } = string.Empty;
        public string ProposedEffect { get; set; } = string.Empty;
        public string State { get; set; } = "pending";
        public bool DecisionPending { get; set; } = true;
        public bool ViewOpen { get; set; }
        public bool CountsAsPermission { get; set; }
        public bool CountsAsAnswer { get; set; }
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
