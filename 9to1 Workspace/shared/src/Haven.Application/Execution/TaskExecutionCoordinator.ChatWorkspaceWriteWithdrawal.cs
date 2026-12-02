using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    // This observes an already persisted, privately proved no-effect withdrawal.
    // It issues no grant, result, write or terminal acknowledgment. The original
    // Chat iterator must still close normally and the actual Stop/EndPass owner
    // must still join every source and perform its existing terminal CAS.
    internal TaskExecutionSnapshot? TryObserveOriginalChatWorkspaceWriteWithdrawal(
        ChatSessionService chat, TaskRunInvocationCustody original,
        TaskRunOriginalResponseOperation response, OllamaToolCall sourceCall,
        ITaskRunToolActionPreparation preparation, TaskRunToolActionResult result)
    {
        if (!ReferenceEquals(original.Issuer, this) || !ReferenceEquals(original.OriginalSelf, original) ||
            !ReferenceEquals(original.OriginalChatOwner, chat) ||
            original.OriginalProcessProducer?.HasRequestedOriginalRunWithdrawal != true ||
            original.OriginalBinding is not { } binding || original.Causes.Count != 0 ||
            original.CompletionCallAdmitted || original.OriginalCompletion is not null || original.OwnedCleanupTerminal ||
            !ReferenceEquals(response.Issuer, this) || !ReferenceEquals(response.Custody, original) ||
            !original.CaptureOriginalResponses().Any(value => ReferenceEquals(value, response))) return null;
        RequireOriginalInvocation(original);

        TaskRunOriginalResponseOutcome responseOutcome;
        lock (response.Gate)
        {
            // A canceled/faulted provider response is not converted to healthy
            // withdrawal. This exact call must have come from its real successful
            // response and the SAME admitted attempt as the native preparation.
            if (!HasSuccessfulOriginalResponseOutcome(response) || response.Outcome is not { } outcome ||
                response.ActualToolCall is not { IsCompletedSuccessfully: true, Result: { } actualResponse } ||
                !actualResponse.ToolCalls.Any(value => ReferenceEquals(value, sourceCall)) ||
                !response.Bindings.Any(value => ReferenceEquals(value.Admission, preparation.OriginalAttempt)) ||
                preparation.OriginalToolIntent.CallDigest != WorkspaceToolOriginalDigest.Call(sourceCall)) return null;
            responseOutcome = outcome;
        }

        TaskExecutionSnapshot acknowledged;
        lock (_originalActionGate)
        {
            if (!_workspaceWriteWithdrawals.TryGetValue(preparation, out var withdrawal) ||
                !ReferenceEquals(withdrawal.Preparation, preparation) || !ReferenceEquals(withdrawal.Result, result) ||
                !_originalActionPreparations.TryGetValue(preparation, out var action) ||
                !ReferenceEquals(withdrawal.Action, action) || !ReferenceEquals(action.Attempt, preparation.OriginalAttempt) ||
                !withdrawal.Driver.IsCompletedSuccessfully || withdrawal.Acknowledgment is not { } actual ||
                !ReferenceEquals(withdrawal.Driver.Result, actual)) return null;
            acknowledged = actual;
        }

        var attempt = preparation.OriginalAttempt;
        if (acknowledged.State != TaskExecutionLifecycle.Suspended ||
            acknowledged.TaskId != binding.TaskId || acknowledged.ExecutionId != binding.ExecutionId ||
            acknowledged.ContextId != binding.ContextId || acknowledged.OwnerBinding != binding.OwnerBinding ||
            attempt.Snapshot.TaskId != binding.TaskId || attempt.Snapshot.ExecutionId != binding.ExecutionId ||
            attempt.Snapshot.ContextId != binding.ContextId || attempt.Lease.Owner != binding.OwnerBinding ||
            responseOutcome.Acknowledged.TaskId != binding.TaskId ||
            responseOutcome.Acknowledged.ExecutionId != binding.ExecutionId ||
            responseOutcome.Acknowledged.ContextId != binding.ContextId ||
            responseOutcome.Acknowledged.OwnerBinding != binding.OwnerBinding) return null;

        var responseNode = acknowledged.Plan.SingleOrDefault(node => node.ActionId == response.ActionId);
        var actionNode = acknowledged.Plan.SingleOrDefault(node => node.ActionId == preparation.ActionId);
        return responseNode is not null && SameOriginalToolCheckpointNode(responseOutcome.OriginalNode, responseNode) &&
            actionNode is not null && HasOriginalWorkspaceWriteNoEffect(acknowledged, actionNode)
            ? acknowledged : null;
    }
}
