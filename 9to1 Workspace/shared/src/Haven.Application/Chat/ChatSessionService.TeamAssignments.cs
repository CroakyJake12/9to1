using System.Diagnostics;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public sealed partial class ChatSessionService
{
    private async Task<WorkspaceToolResult> DelegateAsync(TeamExecution team, CollaborativeToolContext context,
        MemberRoute lead, CollaborativeRunRequest request, ProviderModelDescriptor actual, OllamaToolCall call,
        Guid operationId, Guid replyId, ChatExecutionTracker execution, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var id = Guid.NewGuid();
        WorkspaceToolResult Result(bool succeeded, string detail, string output) => new(
            new ToolActivity(id, "Team assignment", detail, succeeded, watch.Elapsed, DateTimeOffset.UtcNow), output);
        WorkspaceToolResult Refuse(string reason) => Result(false, reason, "Assignment not run. " + reason);
        var roster = team.Roster.Conversation;
        if (request.TaskId is not null || request.ParticipantId != lead.Profile.ParticipantId ||
            request.ParticipantId != roster.LeaderParticipantId ||
            roster.CoordinationMode != CollaborativeCoordinationMode.DesignatedLeader ||
            call.Name != DelegateTaskName || string.IsNullOrWhiteSpace(call.Id) || call.Id.Length > 512 ||
            call.Id.Any(char.IsControl) || call.Arguments.Count != 2 ||
            !call.Arguments.TryGetValue("worker_id", out var target) || target.ValueKind != JsonValueKind.String ||
            !call.Arguments.TryGetValue("task", out var proposal) || proposal.ValueKind != JsonValueKind.String ||
            target.GetString() is not { } workerId || workerId == request.ParticipantId ||
            !team.Roster.Profiles.ContainsKey(workerId) || proposal.GetString()?.Trim() is not { Length: > 0 and <= 800 } description ||
            description.Any(value => char.IsControl(value) && !char.IsWhiteSpace(value)))
            return Refuse("Choose a listed worker and provide one short, identified task.");

        var source = team.Turn.Coordination;
        var worker = team.Route(workerId);
        if (worker.Profile.DenId != lead.Profile.DenId || worker.Model.ProviderIdentity is not { } identity)
            return Refuse("The worker and lead do not share a verified roster and model selection.");
        var workerName = roster.Participants.Single(p => p.ParticipantId == workerId).DisplayName;
        var leaderName = roster.Participants.Single(p => p.ParticipantId == request.ParticipantId).DisplayName;
        var policies = _conversationApprovalPolicies ?? throw new InvalidOperationException("Approval is unavailable.");
        var disclosure = $"{leaderName} wants {workerName} to use {worker.Model.Label} ({identity.ProviderId}) " +
            $"with this task and its eligible chat context. {description}";
        await team.ValidateAsync(token).ConfigureAwait(false);
        await safety.EnsureMayActAsync(source.Conversation.Id, "chat.team.assign", token).ConfigureAwait(false);
        ConversationToolApproval permit;
        await team.ApprovalGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            permit = await policies.AcquireForDispatchAsync(source.Conversation, call, ToolRuntimeKind.Assignment,
                operationId, id, disclosure, token,
                permission =>
                {
                    execution.Update(ChatExecutionStage.WaitingForApproval);
                    team.Turn.Progress!.Report(ChatStreamEvent.PermissionRequired(replyId, permission));
                }, true)
                .ConfigureAwait(false);
        }
        finally { team.ApprovalGate.Release(); }
        using (permit)
        {
            if (!permit.Allowed || permit.RequestId is not { } approvalId)
                return Refuse(permit.Refusal ?? "This proposal requires individual approval.");
            var lifetime = permit.Token;
            await team.ValidateAsync(lifetime).ConfigureAwait(false);
            await policies.ValidateAsync(source.Conversation, call, permit, lifetime).ConfigureAwait(false);
            await safety.EnsureMayActAsync(source.Conversation.Id, "chat.team.assign", lifetime).ConfigureAwait(false);

            execution.Update(ChatExecutionStage.RunningTool);
            var authorization = new ChatAssignment(source, team.Input.Id, approvalId, call.Id, actual, lead.Profile.DenId,
                request.ParticipantId, lead.Profile.Revision, workerId, worker.Profile.Revision, $"{identity.ProviderId}:{identity.ModelId}");
            var journal = (IChatAssignmentJournal)team.Branch;
            var assigned = roster.AssignTask(authorization.TaskId, workerId, request.ParticipantId, description);
            var instruction = CreateCollaborativeMessage(source.Conversation, roster, assigned, lead.Model, null, team);
            await journal.StartAssignmentAsync(authorization, instruction, lifetime).ConfigureAwait(false);
            // The approval only admits the assignment. The worker may need its
            // own approval card. Never keep that UI waiting on its own child.
            permit.Complete(Result(true, "Assignment admitted.", ""));
            CollaborativeAssignmentOutcome outcome;
            try
            {
                outcome = await ExecuteAssignmentCoreAsync(source.Conversation, roster, authorization.TaskId, workerId,
                    worker.Model, worker.Profile.Effort, context.ConversationGrant, worker.Options, context, lifetime,
                    authorization).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                // Settle the exact admitted attempt only. No retry or permission
                // continuation can replay an interrupted worker on a later branch.
                try
                {
                    await journal.SettleAssignmentAsync(authorization, CollaborativeAssignmentState.Blocked, null,
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception cleanup) { throw new AggregateException("The worker and its settlement both failed.", failure, cleanup); }
                throw;
            }
            var workerReply = outcome.ReplyMessageId is { } messageId ?
                roster.Messages.Single(message => message.MessageId == messageId &&
                    message.TaskId == authorization.TaskId && message.AuthorParticipantId == workerId &&
                    message.Kind == CollaborativeMessageKind.TaskResult) : null;
            var evidence = workerReply is null ? null :
                CreateCollaborativeMessage(source.Conversation, roster, workerReply, worker.Model, outcome.Activities, team);
            // Completion and the worker's actual reply are one write. An uncertain
            // settlement must not be overwritten by a second terminal transition.
            await journal.SettleAssignmentAsync(authorization, outcome.State, evidence, lifetime).ConfigureAwait(false);
            return outcome.State == CollaborativeAssignmentState.Completed && workerReply is not null
                ? Result(true, workerName + " replied.", JsonSerializer.Serialize(new
                {
                    worker = workerId, task_id = authorization.TaskId, reply = workerReply.Content
                }))
                : Result(false, workerName + " declined.", outcome.Reason ?? "The assignment did not complete.");
        }
    }
}
