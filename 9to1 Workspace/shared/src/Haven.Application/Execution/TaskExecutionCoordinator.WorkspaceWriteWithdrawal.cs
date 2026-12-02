using System.Runtime.CompilerServices;
using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    private sealed class OriginalWorkspaceWriteWithdrawal(OriginalActionRegistration action,
        ITaskRunToolActionPreparation preparation, TaskRunToolActionResult result)
    {
        internal readonly OriginalActionRegistration Action = action;
        internal readonly ITaskRunToolActionPreparation Preparation = preparation;
        internal readonly TaskRunToolActionResult Result = result;
        internal Task<TaskExecutionSnapshot> Driver = null!;
        internal TaskExecutionSnapshot? Acknowledgment;
    }
    private readonly ConditionalWeakTable<ITaskRunToolActionPreparation, OriginalWorkspaceWriteWithdrawal> _workspaceWriteWithdrawals = new();

    private bool IsOriginalWorkspaceWriteNoEffect(ITaskRunToolActionPreparation preparation, TaskRunToolActionResult result,
        bool requireClosedExecution = false) => _toolActionOwner switch
        {
            WorkspaceTaskRunToolActionOwner actual => actual.IsOriginalWorkspaceReviewNoEffect(preparation, result, requireClosedExecution),
            CanonicalWorkspaceCloudflareToolActionOwner actual => actual.IsOriginalWorkspaceReviewNoEffect(preparation, result, requireClosedExecution),
            _ => false
        };

    internal Task<TaskExecutionSnapshot> RecordOriginalWorkspaceWriteWithdrawalAsync(WorkspaceTaskRunToolActionOwner source,
        ITaskRunToolActionPreparation preparation, TaskRunToolActionResult result)
    {
        if (!(ReferenceEquals(_toolActionOwner, source) || _toolActionOwner is CanonicalWorkspaceCloudflareToolActionOwner composite &&
                composite.BorrowsOriginalWorkspaceOwner(source)) || !source.IsOriginalWorkspaceReviewNoEffect(preparation, result))
            throw new UnauthorizedAccessException("Only the actual closed native review refusal can record zero-effect withdrawal.");
        TaskCompletionSource start;
        Task<TaskExecutionSnapshot> actual;
        lock (_originalActionGate)
        {
            if (_workspaceWriteWithdrawals.TryGetValue(preparation, out var retained))
            {
                if (!ReferenceEquals(retained.Result, result)) throw new InvalidOperationException("The original refusal result cannot be replaced.");
                return retained.Driver;
            }
            if (!_originalActionPreparations.TryGetValue(preparation, out var action) || action.Receipt is not { } receipt || action.Attempt is not { } attempt)
                throw new InvalidOperationException("The exact original action registration is unavailable for withdrawal.");
            _ = DemandOriginalActionIdentity(receipt, preparation, attempt);
            var withdrawal = new OriginalWorkspaceWriteWithdrawal(action, preparation, result);
            start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            actual = withdrawal.Driver = RecordWorkspaceWriteWithdrawalBodyAsync(start.Task, withdrawal);
            _workspaceWriteWithdrawals.Add(preparation, withdrawal);
            action.Sources.Add(actual); // Owning cleanup remains in the SAME admitted registration, even after process sealing.
        }
        start.SetResult();
        return actual;
    }

    private async Task<TaskExecutionSnapshot> RecordWorkspaceWriteWithdrawalBodyAsync(Task start, OriginalWorkspaceWriteWithdrawal original)
    {
        await start.ConfigureAwait(false);
        var action = original.Action;
        using var context = EnterOriginalActionContext(action);
        if (!IsOriginalWorkspaceWriteNoEffect(original.Preparation, original.Result))
            throw new UnauthorizedAccessException("The retained native no-effect source is no longer valid.");
        var taskId = original.Preparation.OriginalAttempt.Snapshot.TaskId;
        var current = await AwaitOriginalActionSourceAsync(action, () => repository.GetAsync(taskId, CancellationToken.None)).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The original task is unavailable during native review withdrawal.");
        RequireOriginalActionNode(action, current);
        var before = current.Plan.Single(node => node.ActionId == original.Preparation.ActionId);
        var declined = before with
        {
            State = TaskPlanNodeState.Failed,
            Acceptance = null,
            OriginalOperationOutcome = new(false, null, null, null, _time.GetUtcNow())
        };
        // This is cleanup of a privately proved zero-effect action, not a new effect
        // or command admission. No actor grant, owner replacement or successful-write
        // receipt is synthesized after the original caller has withdrawn.
        var acknowledged = await AwaitOriginalActionSourceAsync(action, () => PersistOriginalWriteOnlyAsync(current with
        {
            Plan = current.Plan.Select(node => node.ActionId == declined.ActionId ? declined : node).ToArray(),
            State = TaskExecutionLifecycle.Suspended,
            UpdatedAt = _time.GetUtcNow()
        }, CancellationToken.None, raw => { lock (_originalActionGate) action.Sources.Add(raw); }, owningProcessCleanup: true)).ConfigureAwait(false);
        original.Acknowledgment = acknowledged;
        _ = InvokeOriginalActionSource(action, () => { PublishAcknowledgedSnapshot(acknowledged); return true; });
        return acknowledged;
    }

    private bool HasOriginalWorkspaceWriteNoEffect(TaskExecutionSnapshot current, TaskPlanNode node)
    {
        if (node is not { State: TaskPlanNodeState.Failed, Acceptance: null,
                OriginalOperationOutcome.RequestedOperationCompleted: false }) return false;
        OriginalActionRegistration action;
        TaskRunToolActionResult result;
        TaskExecutionSnapshot acknowledgment;
        lock (_originalActionGate)
        {
            if (!_unresolvedOriginalActions.TryGetValue((current.TaskId, node.ActionId), out var retained)) return false;
            action = retained;
            if (action.Attempt is not { } attempt || action.Receipt is null || !action.Driver.IsCompletedSuccessfully ||
                action.Sources.Any(raw => !raw.IsCompletedSuccessfully) || action.Validations.Any(raw => !raw.IsCompletedSuccessfully) ||
                attempt.Snapshot.ExecutionId != current.ExecutionId || attempt.Snapshot.ContextId != current.ContextId ||
                attempt.Lease.Owner != current.OwnerBinding) return false;
            if (_workspaceWriteWithdrawals.TryGetValue(action.Preparation, out var withdrawal))
            {
                if (!ReferenceEquals(withdrawal.Action, action) || !withdrawal.Driver.IsCompletedSuccessfully ||
                    withdrawal.Acknowledgment is not { } observed || !ReferenceEquals(withdrawal.Driver.Result, observed)) return false;
                result = withdrawal.Result; acknowledgment = observed;
            }
            else if (_originalToolOutcomeCustody.TryGetValue(action.Preparation, out var outcome))
            {
                if (!ReferenceEquals(outcome.ActionOriginal, action) || !ReferenceEquals(outcome.Claim, action.Receipt) ||
                    !outcome.Stage.HealthyClosed || outcome.Stage.ActualDriver is not Task<TaskExecutionSnapshot> driver ||
                    !driver.IsCompletedSuccessfully || !ReferenceEquals(driver.Result, outcome.Acknowledgment)) return false;
                result = outcome.Result; acknowledgment = outcome.Acknowledgment;
            }
            else return false;
        }
        var recorded = acknowledgment.Plan.SingleOrDefault(value => value.ActionId == node.ActionId);
        return acknowledgment.TaskId == current.TaskId && acknowledgment.ExecutionId == current.ExecutionId &&
            acknowledgment.ContextId == current.ContextId && acknowledgment.OwnerBinding == current.OwnerBinding &&
            current.PersistenceRevision >= acknowledgment.PersistenceRevision && recorded is not null &&
            SameOriginalToolCheckpointNode(recorded, node) && IsOriginalWorkspaceWriteNoEffect(action.Preparation, result, requireClosedExecution: true);
    }

    private void RetireOriginalWorkspaceWriteNoEffects(TaskExecutionSnapshot before, TaskExecutionSnapshot terminal)
    {
        if (terminal.State != TaskExecutionLifecycle.Cancelled || terminal.TaskId != before.TaskId ||
            terminal.ExecutionId != before.ExecutionId || terminal.ContextId != before.ContextId ||
            terminal.OwnerBinding != before.OwnerBinding || terminal.PersistenceRevision <= before.PersistenceRevision)
            throw new InvalidOperationException("The exact terminal acknowledgment is required before retiring review custody.");
        foreach (var prior in before.Plan)
        {
            if (!HasOriginalWorkspaceWriteNoEffect(before, prior)) continue;
            var final = terminal.Plan.SingleOrDefault(value => value.ActionId == prior.ActionId);
            if (final is null || !SameOriginalToolCheckpointNode(prior, final))
                throw new InvalidOperationException("The reviewed zero-effect node changed at terminal acknowledgment.");
            OriginalActionRegistration action; TaskRunToolActionResult result;
            lock (_originalActionGate)
            {
                action = _unresolvedOriginalActions[(before.TaskId, prior.ActionId)];
                result = _workspaceWriteWithdrawals.TryGetValue(action.Preparation, out var withdrawal)
                    ? withdrawal.Result : _originalToolOutcomeCustody.GetValue(action.Preparation,
                        _ => throw new InvalidOperationException("The actual zero-effect outcome custody is unavailable.")).Result;
            }
            // Pure release after the actual task's terminal CAS and closed native source.
            // No observer, provider, file writer or permission operation is acquired here.
            if (_toolActionOwner is WorkspaceTaskRunToolActionOwner workspace)
                workspace.RetireClosedOriginalWorkspaceReview(action.Preparation, result);
            else if (_toolActionOwner is CanonicalWorkspaceCloudflareToolActionOwner composite)
                composite.RetireClosedOriginalWorkspaceReview(action.Preparation, result);
            else throw new InvalidOperationException("The original workspace owner changed before retirement.");
            lock (_originalActionGate)
            {
                _unresolvedOriginalActions.Remove((before.TaskId, prior.ActionId));
                _retainedOriginalActionRegistrations.Remove(action);
            }
        }
    }
}
