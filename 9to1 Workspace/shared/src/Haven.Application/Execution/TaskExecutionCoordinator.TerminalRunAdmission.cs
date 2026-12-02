using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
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
            ReleaseHealthyOrUnstartedInvocation(original);
        }
        return result;
    }
}
