using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository
{
    private sealed partial class BranchInvocation : IChatAssignmentJournal
    {
        private readonly HashSet<ChatAssignment> _running = new(ReferenceEqualityComparer.Instance);

        public Task StartAssignmentAsync(ChatAssignment assignment, ChatMessage instruction, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(instruction);
            return RecordAsync(assignment, CollaborativeAssignmentState.Running, instruction, token);
        }

        public Task SettleAssignmentAsync(ChatAssignment assignment, CollaborativeAssignmentState state, ChatMessage? evidence,
            CancellationToken token)
        {
            if (state is not (CollaborativeAssignmentState.Completed or CollaborativeAssignmentState.Declined or CollaborativeAssignmentState.Blocked)
                || (state == CollaborativeAssignmentState.Completed) != (evidence is not null))
                throw new ArgumentException("Completion requires the assigned worker’s actual reply.", nameof(state));
            return RecordAsync(assignment, state, evidence, token);
        }

        private async Task RecordAsync(ChatAssignment assignment, CollaborativeAssignmentState state,
            ChatMessage? item, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            var start = state == CollaborativeAssignmentState.Running;
            await _operations.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                if (_input is not { Coordination: { } scope } input || input.FirstReplyId is not null ||
                    !ReferenceEquals(scope, assignment.Scope) || input.Message.Id != assignment.InputId ||
                    scope.Roster is not { } team || start == _running.Contains(assignment))
                    throw new InvalidOperationException("This assignment does not have a live, unanswered team turn.");
                if (item is not null && (item.ConversationId != ConversationId || item.Role != MessageRole.Tool ||
                    item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Content) ||
                    !Matches(item, assignment, start ? assignment.LeaderId : assignment.WorkerId,
                        start ? CollaborativeMessageKind.Assignment : CollaborativeMessageKind.TaskResult)))
                    throw new InvalidOperationException("The assignment evidence has the wrong actor or task.");

                await using var db = await owner.BranchInvocationFactory.OpenAsync(token).ConfigureAwait(false);
                await using var tx = db.BeginTransaction(deferred: false);
                if (item is not null)
                {
                    // Same exact input, live branch, scope, safety and roster checked
                    // by the shared writer inside this very transaction.
                    await AddMessageWithinTransactionAsync(db, tx, item, BranchId, true, token, createOnly: true,
                        originalInput: input).ConfigureAwait(false);
                }
                await using var command = db.CreateCommand();
                command.Transaction = tx;
                command.CommandText = start ? """
                    INSERT INTO chat_assignments(task_id,conversation_id,branch_id,turn_id,user_message_id,team_id,
                        team_revision,den_id,leader_id,leader_revision,leader_model,worker_id,worker_revision,worker_model,
                        approval_id,provider_call_id,instruction_id,state,updated_at)
                    VALUES($task,$chat,$branch,$turn,$input,$team,$revision,$den,$lead,$leadRevision,$leadModel,
                        $worker,$workerRevision,$workerModel,$approval,$call,$message,$state,$now);
                    """ : """
                    UPDATE chat_assignments SET state=$state,evidence_id=$message,updated_at=$now
                    WHERE task_id=$task AND conversation_id=$chat AND branch_id=$branch AND turn_id=$turn
                      AND user_message_id=$input AND team_id=$team AND team_revision=$revision AND den_id=$den
                      AND leader_id=$lead AND leader_revision=$leadRevision AND leader_model=$leadModel
                      AND worker_id=$worker AND worker_revision=$workerRevision AND worker_model=$workerModel
                      AND approval_id=$approval AND provider_call_id=$call AND state=$running AND evidence_id IS NULL;
                    """;
                var parameters = command.Parameters;
                parameters.AddWithValue("$task", assignment.TaskId);
                parameters.AddWithValue("$chat", ConversationId.ToString());
                parameters.AddWithValue("$branch", BranchId.ToString());
                parameters.AddWithValue("$turn", input.TurnId.ToString());
                parameters.AddWithValue("$input", input.Message.Id.ToString());
                parameters.AddWithValue("$team", team.TeamId.ToString());
                parameters.AddWithValue("$revision", team.Revision);
                parameters.AddWithValue("$den", assignment.DenId);
                parameters.AddWithValue("$lead", assignment.LeaderId);
                parameters.AddWithValue("$leadRevision", assignment.LeaderRevision);
                parameters.AddWithValue("$leadModel", assignment.LeaderModel);
                parameters.AddWithValue("$worker", assignment.WorkerId);
                parameters.AddWithValue("$workerRevision", assignment.WorkerRevision);
                parameters.AddWithValue("$workerModel", assignment.WorkerModel);
                parameters.AddWithValue("$approval", assignment.ApprovalId.ToString());
                parameters.AddWithValue("$call", assignment.CallId);
                parameters.AddWithValue("$message", (object?)item?.Id.ToString() ?? DBNull.Value);
                parameters.AddWithValue("$state", (int)state);
                parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                if (!start) parameters.AddWithValue("$running", (int)CollaborativeAssignmentState.Running);
                if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("The original assignment has already settled or changed.");
                token.ThrowIfCancellationRequested();
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                if (start) _running.Add(assignment);
                else _running.Remove(assignment);
            }
            finally { _operations.Release(); }
        }

        private static bool Matches(ChatMessage item, ChatAssignment assignment, string actor, CollaborativeMessageKind kind)
        {
            var metadata = item.Metadata;
            return metadata.TryGetValue("taskId", out var task) && task.GetString() == assignment.TaskId &&
                metadata.TryGetValue("authorParticipantId", out var author) && author.GetString() == actor &&
                metadata.TryGetValue("kind", out var type) && type.GetString() == kind.ToString();
        }
    }
}

public sealed partial class UsageTrackingConversationRepository
{
    private sealed partial class TrackedBranchInvocation : IChatAssignmentJournal
    {
        private IChatAssignmentJournal Journal => original as IChatAssignmentJournal ??
            throw new InvalidOperationException("The current branch does not support assignments.");

        public Task StartAssignmentAsync(ChatAssignment assignment, ChatMessage instruction, CancellationToken token) =>
            WithinLifetimeAsync(async () =>
            {
                await Journal.StartAssignmentAsync(assignment, instruction, token).ConfigureAwait(false);
                return true;
            }, token);

        public Task SettleAssignmentAsync(ChatAssignment assignment, CollaborativeAssignmentState state, ChatMessage? evidence,
            CancellationToken token) => WithinLifetimeAsync(async () =>
            {
                await Journal.SettleAssignmentAsync(assignment, state, evidence, token).ConfigureAwait(false);
                return true;
            }, token);
    }
}
