using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    private const int MaximumSteerInstructionLength = 32_768;

    // These entry points are reachable only from the SAME privately owned Chat response.
    // A task ID, persisted Applied state or copied request cannot construct that ownership.
    internal OllamaChatRequest PrepareOriginalResponseSteering(TaskRunOriginalResponseOperation original,
        OllamaChatRequest request, TaskExecutionSnapshot current)
    {
        var received = CaptureOriginalResponseSteering(original, request, current);
        return received.Count == 0 ? request : request with { Messages = Array.AsReadOnly(request.Messages.Concat(received.Select(steer =>
            new OllamaMessage("user", steer.Instruction!))).ToArray()) };
    }

    internal OllamaToolRequest PrepareOriginalResponseSteering(TaskRunOriginalResponseOperation original,
        OllamaToolRequest request, TaskExecutionSnapshot current)
    {
        var received = CaptureOriginalResponseSteering(original, request, current);
        return received.Count == 0 ? request : request with { Messages = Array.AsReadOnly(request.Messages.Concat(received.Select(steer =>
            new OllamaToolTurn("user", steer.Instruction!))).ToArray()) };
    }

    private IReadOnlyList<SteerInstruction> CaptureOriginalResponseSteering(TaskRunOriginalResponseOperation original,
        object request, TaskExecutionSnapshot current)
    {
        RequireOriginalResponse(original);
        // An unchanged resumed request keeps its existing original capture/admission path.
        // Only genuinely received input needs a fresh response and these additional gates.
        if (!current.Steers.Any(steer => steer.State == SteerInstructionState.Received && HasExactSteeringInput(steer)))
            return [];
        IReadOnlyList<SteerInstruction> captured = [];
        original.Custody.OriginalProcessProducer!.InvokeAdmittedOriginalCallback(() =>
        {
            DemandOriginalSteeringTask(original.Custody, current);
            var context = ResponseContext(request);
            if (original.Prior is not null || original.ColdPrior is not null || context is null
                || context.TaskId != current.TaskId || context.ExecutionId != current.ExecutionId
                || context.ContextId != current.ContextId || context.PersistenceRevision != current.PersistenceRevision
                || context.ActionId != original.ActionId)
                throw new InvalidOperationException("Steering requires the exact fresh original response input, not a replay or another task.");
            lock (original.Gate)
            {
                if (original.Request is not null || original.SteeringSelection is not null)
                    throw new InvalidOperationException("The original response input has already been captured.");
                var received = ReceivedOriginalSteering(original.Custody, current);
                if (original.Custody.CaptureOriginalResponses().Any(prior => !ReferenceEquals(prior, original)
                    && prior.Request is not null && prior.SteeringSelection is { } selected
                    && selected.Any(steer => received.Any(next => next.Id == steer.Id))))
                    throw new InvalidOperationException("An earlier original request has unacknowledged steering; it cannot be replayed onto another response.");
                captured = original.SteeringSelection = Array.AsReadOnly(received.Select(steer => steer with
                {
                    AffectedActionIds = Array.AsReadOnly(steer.AffectedActionIds.ToArray()),
                    RequiredPermissionScopes = Array.AsReadOnly((steer.RequiredPermissionScopes ?? []).ToArray())
                }).ToArray());
            }
        });
        return captured;
    }

    internal bool HasReceivedOriginalSteering(TaskRunInvocationCustody original, TaskExecutionSnapshot current)
    {
        RequireOriginalInvocation(original);
        if (!current.Steers.Any(steer => steer.State == SteerInstructionState.Received && HasExactSteeringInput(steer)))
            return false;
        var received = false;
        original.OriginalProcessProducer!.InvokeAdmittedOriginalCallback(() =>
        {
            DemandOriginalSteeringTask(original, current);
            received = ReceivedOriginalSteering(original, current).Count != 0;
        });
        return received;
    }

    private void DemandOriginalSteeringTask(TaskRunInvocationCustody original, TaskExecutionSnapshot current)
    {
        RequireOriginalInvocation(original);
        var binding = original.OriginalBinding;
        var enteringUnstarted = current.State == TaskExecutionLifecycle.Suspended
            && original.OriginalUnstartedContinuation is { Claimed: true, Bound: true } prepared
            && ReferenceEquals(prepared.Issuer, this) && ReferenceEquals(prepared.Next, original)
            && prepared.Preparation.IsCompletedSuccessfully;
        if (binding is null || current.TaskId != binding.TaskId || current.ContextId != binding.ContextId
            || current.ExecutionId != binding.ExecutionId || current.OwnerBinding != binding.OwnerBinding
            || current.State != TaskExecutionLifecycle.Running && !enteringUnstarted)
            throw new InvalidOperationException("The original task/run/owner is not eligible for a future steering request.");
        DemandOriginalPassMayReceiveSteer(current);
    }

    private static IReadOnlyList<SteerInstruction> ReceivedOriginalSteering(TaskRunInvocationCustody original, TaskExecutionSnapshot current)
    {
        // Old records deliberately have no full input. Their redacted/truncated Summary is
        // display history and must never become a freshly submitted model instruction.
        var received = current.Steers.Where(steer => steer.State == SteerInstructionState.Received
            && HasExactSteeringInput(steer)).OrderBy(steer => steer.Sequence)
            .Select(steer => MaterializeOriginalSteeringInput(original, steer)).ToArray();
        if (received.Select(steer => steer.Id).Distinct().Count() != received.Length || received.Any(steer =>
            steer.Id == Guid.Empty || steer.TaskId != current.TaskId || steer.ExecutionId != current.ExecutionId
            || steer.ContextId != current.ContextId || steer.ReceivedRevision is not { } revision || revision < 1
            || revision > current.PersistenceRevision || string.IsNullOrWhiteSpace(steer.Instruction)
            || steer.Instruction.Length > MaximumSteerInstructionLength || steer.Application is not null))
            throw new InvalidOperationException("The received steering input has stale or foreign task provenance.");
        return received;
    }

    private static void DemandCapturedOriginalSteeringRequest(TaskRunOriginalResponseOperation original, object request)
    {
        if (original.SteeringSelection is not { Count: > 0 } received) return;
        var messages = request switch
        {
            OllamaChatRequest chat => chat.Messages.Select(message => (message.Role, message.Content)).ToArray(),
            OllamaToolRequest tools => tools.Messages.Select(message => (message.Role, message.Content)).ToArray(),
            _ => throw new InvalidOperationException("The original steering request kind is unavailable.")
        };
        if (messages.Length < received.Count) throw new InvalidOperationException("The original steering input was omitted.");
        for (var index = 0; index < received.Count; index++)
        {
            var message = messages[messages.Length - received.Count + index];
            if (message.Role != "user" || message.Content != received[index].Instruction)
                throw new InvalidOperationException("The actual future request does not contain the exact received steering input.");
        }
    }

    private IReadOnlyList<SteerInstruction> ApplyCapturedOriginalSteering(TaskRunOriginalResponseOperation original,
        TaskExecutionSnapshot current, TaskRunAttemptAdmission admission)
    {
        var received = original.SteeringSelection ?? original.Prior?.SteeringSelection;
        if (received is not { Count: > 0 }) return current.Steers;
        DemandOriginalResponseRequest(original);
        var updated = current.Steers.ToArray();
        foreach (var captured in received)
        {
            var index = Array.FindIndex(updated, steer => steer.Id == captured.Id);
            if (index < 0) throw new InvalidOperationException("The captured steering instruction no longer exists on this task.");
            var actual = updated[index];
            if (!SameSteeringInput(captured, MaterializeOriginalSteeringInput(original.Custody, actual)) || actual.TaskId != current.TaskId
                || actual.ContextId != current.ContextId || actual.ExecutionId != current.ExecutionId)
                throw new InvalidOperationException("The received steering changed before original response registration.");
            // A bounded retry of the SAME original response keeps its first application
            // observation. It is not another consumption or authority for a different turn.
            if (actual.State == SteerInstructionState.Applied && actual.Application is { } applied
                && applied.ResponseActionId == original.ActionId) continue;
            if (actual.State != SteerInstructionState.Received || actual.Application is not null)
                throw new InvalidOperationException("Superseded, blocked or already consumed steering cannot bind a different request.");
            updated[index] = actual with
            {
                State = SteerInstructionState.Applied,
                Application = new SteerInstructionApplication(original.ActionId, admission.AttemptId, _time.GetUtcNow())
            };
        }
        return Array.AsReadOnly(updated);
    }

    private static bool SameSteeringInput(SteerInstruction left, SteerInstruction right) =>
        left.Id == right.Id && left.TaskId == right.TaskId && left.ExecutionId == right.ExecutionId
        && left.ContextId == right.ContextId && left.ReceivedRevision == right.ReceivedRevision
        && left.OriginalInputOnly == right.OriginalInputOnly
        && left.Sequence == right.Sequence && left.Instruction == right.Instruction && left.Summary == right.Summary
        && left.Inference == right.Inference && left.CreatedAt == right.CreatedAt && left.SupersededById == right.SupersededById
        && left.AffectedActionIds.SequenceEqual(right.AffectedActionIds)
        && (left.RequiredPermissionScopes ?? []).SequenceEqual(right.RequiredPermissionScopes ?? [], StringComparer.Ordinal);
}
