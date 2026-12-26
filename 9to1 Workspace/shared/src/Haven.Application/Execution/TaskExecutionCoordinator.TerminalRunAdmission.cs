using System.Runtime.CompilerServices;
using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    // Only the terminal control owner can acknowledge a response that was
    // withdrawn without an answer. A suspended row, a public ID or the presence
    // of a cancelled stream alone is never evidence of a clean shutdown.
    private sealed record SettledWithdrawal(OriginalPassEndingAdmission Ending,
        TaskExecutionSnapshot Snapshot, TaskRunProcessStageCustody Stage);
    private readonly ConditionalWeakTable<TaskRunOriginalResponseOperation, SettledWithdrawal> _withdrawnResponses = new();

    private bool HasSettledWithdrawal(TaskRunOriginalResponseOperation response)
    {
        if (!_withdrawnResponses.TryGetValue(response, out var receipt) ||
            !ReferenceEquals(response.Issuer, this) ||
            !ReferenceEquals(receipt.Stage.ActualDriver, receipt.Ending.Driver) ||
            !receipt.Ending.Driver.IsCompletedSuccessfully || !receipt.Stage.HealthyClosed ||
            receipt.Ending.TerminalWrite is not { IsCompletedSuccessfully: true } write ||
            !ReferenceEquals(write.Result, receipt.Snapshot) ||
            !ReferenceEquals(response.Custody.OriginalTerminalObservation, receipt.Snapshot)) return false;
        return IsWithdrawnResponse(response, receipt.Snapshot);
    }

    private bool IsWithdrawnResponse(TaskRunOriginalResponseOperation response, TaskExecutionSnapshot acknowledged)
    {
        var node = acknowledged.Plan.SingleOrDefault(item => item.ActionId == response.ActionId);
        if (node is not { State: TaskPlanNodeState.Cancelled, OriginalToolIntent: null } ||
            acknowledged.RecoveryObservation?.ObservationId != response.Custody.ObservationId ||
            response.Custody.OriginalProcessProducer is not { HasHealthyClosedOriginal: true } ||
            !response.Custody.OwnedCleanupTerminal || !response.Custody.ResourcesDisposed) return false;
        lock (response.Gate)
        {
            return response.OriginalTerminal is { IsCompletedSuccessfully: true, Result: null } &&
                response.Outcome is null && response.Bindings.Count > 0 &&
                response.Bindings.All(binding => binding.Registration.IsCompletedSuccessfully &&
                    ReferenceEquals(binding.Registration.Result, binding.Acknowledgment) &&
                    binding.Sources.All(source => source.IsCompletedSuccessfully)) &&
                (response.ActualToolCall is null or { IsCompleted: true, IsFaulted: false }) &&
                response.Moves.All(move => move.IsCompleted && !move.IsFaulted) &&
                (response.Moves.Count == 0 || response.ActualStreamDispose is { IsCompletedSuccessfully: true }) &&
                HasSameRunningResponseNode(response, node with { State = TaskPlanNodeState.Running });
        }
    }

    private Task<TaskRunOriginalRunControlResult> StartOriginalTerminalRunControlStage(
        string name, CancellationToken token, Func<CancellationToken, Task<TaskRunOriginalRunControlResult>> body)
    {
        TaskRunProcessStageCustody? admitted = null;
        var actual = StartOriginalProcessStage(name, token, body, stage => admitted = stage);
        return ObserveOriginalTerminalRunAdmissionAsync(admitted
            ?? throw new InvalidOperationException("The actual run-control source stage was not published."), actual);
    }

    private async Task<TaskRunOriginalRunControlResult> ObserveOriginalTerminalRunAdmissionAsync(
        TaskRunProcessStageCustody stage, Task<TaskRunOriginalRunControlResult> actual)
    {
        // Await the SAME source driver, including its raw sources and finally.
        // A terminal write alone cannot release capacity if command cleanup fails.
        var result = await actual.ConfigureAwait(false);
        if (result.State != TaskExecutionLifecycle.Cancelled || result.RequiresInspection ||
            !(result.Kind == TaskRunOriginalRunControlKind.Stop &&
                result.Disposition == TaskRunOriginalRunControlDisposition.CancelledAfterOriginalClose ||
              result.Kind == TaskRunOriginalRunControlKind.EndPass &&
                result.Disposition == TaskRunOriginalRunControlDisposition.EndedAfterOriginalPause)) return result;

        lock (_runControlGate)
        lock (_invocationAdmissionGate)
        {
            if (!_originalInvocations.TryGetValue(result.CanonicalTaskContext.TaskId, out var original) ||
                !original.SlotReserved) return result;
            if (!ReferenceEquals(stage.ActualDriver, actual) || !actual.IsCompletedSuccessfully ||
                !ReferenceEquals(actual.Result, result) || !stage.HealthyClosed ||
                !ReferenceEquals(original.Issuer, this) || !ReferenceEquals(original.OriginalSelf, original) ||
                original.OriginalBinding is not { } binding || !original.OwnedCleanupTerminal ||
                original.OriginalProcessProducer is not { HasHealthyClosedOriginal: true } ||
                !_endingOriginalPasses.TryGetValue(original, out var ending) || ending.Kind != result.Kind ||
                !ReferenceEquals(ending.Driver, actual) ||
                ending.TerminalWrite is not { IsCompletedSuccessfully: true, Result: { } acknowledged } ||
                !ReferenceEquals(original.OriginalTerminalObservation, acknowledged) ||
                acknowledged.State != TaskExecutionLifecycle.Cancelled ||
                acknowledged.TaskId != binding.TaskId || acknowledged.ExecutionId != binding.ExecutionId ||
                acknowledged.ContextId != binding.ContextId || acknowledged.OwnerBinding != binding.OwnerBinding ||
                acknowledged.PersistenceRevision <= ending.Observed.PersistenceRevision ||
                OriginalRunControlContext(acknowledged) != result.CanonicalTaskContext ||
                HasPendingOriginalContinuation(original, acknowledged.TaskId)) return result;

            // Keep the exact sealed invocation/ending/driver for idempotent readback.
            // Only its finite live admission and now-ended temporary steering input
            // retire. A failed, pending or foreign source retains its original slot.
            foreach (var response in original.CaptureOriginalResponses())
            {
                if (ReferenceEquals(response.Custody, original) && IsWithdrawnResponse(response, acknowledged))
                    _withdrawnResponses.TryAdd(response, new(ending, acknowledged, stage));
            }
            ReleaseHealthyOrUnstartedInvocation(original);
        }
        return result;
    }
}
