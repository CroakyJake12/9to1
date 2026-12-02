using Haven.Core;

namespace Haven.Application;

internal sealed partial class TaskRunInvocationCustody
{
    private sealed record OriginalSteeringInput(Guid TaskId, Guid ContextId, Guid ExecutionId,
        TaskExecutionOwnerBinding? Owner, long ReceivedRevision, string Instruction);
    private readonly Dictionary<Guid, OriginalSteeringInput> _originalSteeringInputs = [];
    private bool _originalSteeringInputsRetired;
    private const int MaximumOriginalSteeringCharacters = 131_072;

    internal string? RetainOriginalSteeringInput(TaskExecutionSnapshot current, Guid steerId, string instruction)
    {
        lock (_gate)
        {
            if (_originalSteeringInputsRetired || OriginalBinding is not { } binding
                || binding.TaskId != current.TaskId || binding.ContextId != current.ContextId
                || binding.ExecutionId != current.ExecutionId || binding.OwnerBinding != current.OwnerBinding)
                return "The exact original owner of this Temporary steering input is unavailable; the draft has not been submitted.";
            if (_originalSteeringInputs.Count >= 128
                || _originalSteeringInputs.Values.Sum(value => value.Instruction.Length) + instruction.Length > MaximumOriginalSteeringCharacters)
                return "The original Temporary steering input capacity is full; the draft has not been submitted.";
            _originalSteeringInputs.Add(steerId, new(current.TaskId, current.ContextId, current.ExecutionId,
                current.OwnerBinding, checked(current.PersistenceRevision + 1), instruction));
            return null;
        }
    }

    internal string ReadOriginalSteeringInput(SteerInstruction receipt)
    {
        lock (_gate)
        {
            if (_originalSteeringInputsRetired || !_originalSteeringInputs.TryGetValue(receipt.Id, out var actual)
                || OriginalBinding is not { } binding || actual.TaskId != binding.TaskId
                || actual.ContextId != binding.ContextId || actual.ExecutionId != binding.ExecutionId
                || actual.Owner != binding.OwnerBinding || receipt.TaskId != actual.TaskId
                || receipt.ContextId != actual.ContextId || receipt.ExecutionId != actual.ExecutionId
                || receipt.ReceivedRevision != actual.ReceivedRevision || receipt.OriginalInputOnly != true
                || receipt.Instruction is not null)
                throw new InvalidOperationException("The exact Temporary steering input is unavailable in this original invocation; its receipt cannot recreate it.");
            return actual.Instruction;
        }
    }

    // Called only inside the existing successful SAME task/run continuation transfer.
    // No public status, copied marker or different invocation can acquire these inputs.
    internal void TransferOriginalSteeringInput(TaskRunInvocationCustody prior)
    {
        KeyValuePair<Guid, OriginalSteeringInput>[] inputs;
        lock (prior._gate)
        {
            if (prior._originalSteeringInputs.Count == 0) return;
            if (prior._originalSteeringInputsRetired || !ReferenceEquals(Issuer, prior.Issuer)
                || OriginalBinding is not { } next || prior.OriginalBinding is not { } previous
                || next.TaskId != previous.TaskId || next.ContextId != previous.ContextId
                || next.ExecutionId != previous.ExecutionId || next.OwnerBinding != previous.OwnerBinding)
                throw new InvalidOperationException("Only the actual same-task continuation can retain its original Temporary input.");
            inputs = prior._originalSteeringInputs.ToArray();
        }
        lock (_gate)
        {
            if (_originalSteeringInputsRetired || _originalSteeringInputs.Count != 0)
                throw new InvalidOperationException("The continuation already owns or has retired its steering inputs.");
            foreach (var input in inputs) _originalSteeringInputs.Add(input.Key, input.Value);
        }
    }

    internal void RetireOriginalSteeringInput()
    {
        lock (_gate)
        {
            _originalSteeringInputsRetired = true;
            _originalSteeringInputs.Clear();
        }
    }
}

public sealed partial class TaskExecutionCoordinator
{
    /// <summary>Configuration observation only. Every submission must still bind the
    /// exact live original producer and its private queued-input factory.</summary>
    public bool HasOriginalQueuedTaskInputOwner => HasAttemptAuthority && HasCommandAuthority && !_queuedInputOwners.IsEmpty;

    private bool RetainOriginalSteeringInputIfRequired(TaskExecutionSnapshot current, Guid steerId, string instruction,
        OriginalFollowUpInputCall? originalInput)
    {
        var original = DemandOriginalFollowUpInputOwner(current, originalInput);
        if (original?.OriginalConversation?.IsTemporary != true
            && current.Durability != TaskExecutionDurability.InMemoryContinuation) return false;
        if (original is null || original.OriginalConversation is not { } conversation
            || conversation.Id != current.ContextId)
            throw RefuseOriginalFollowUpInput(new InvalidOperationException("The live owner of this in-memory task is unavailable; the steering draft has not been submitted."), originalInput);
        RequireOriginalInvocation(original);
        if (original.RetainOriginalSteeringInput(current, steerId, instruction) is { } refusal)
            throw RefuseOriginalFollowUpInput(new InvalidOperationException(refusal), originalInput);
        return true;
    }

    private TaskRunInvocationCustody? DemandOriginalFollowUpInputOwner(TaskExecutionSnapshot current, OriginalFollowUpInputCall? originalInput = null)
    {
        var original = TryGetOriginalRunControlSource(current);
        if (current.OwnerBinding is not null && original is null)
            throw RefuseOriginalFollowUpInput(new InvalidOperationException("The live original task input owner is unavailable; the draft has not been submitted."), originalInput);
        return original;
    }

    private void DemandDurableQueuedInputOwner(TaskExecutionSnapshot current, OriginalFollowUpInputCall? originalInput = null)
    {
        var original = DemandOriginalFollowUpInputOwner(current, originalInput);
        if (current.Durability == TaskExecutionDurability.InMemoryContinuation || original?.OriginalConversation?.IsTemporary == true)
            throw RefuseOriginalFollowUpInput(new InvalidOperationException("Queued input cannot be retained for this Temporary task. Save the conversation explicitly before starting saved work; the draft has not been submitted."), originalInput);
        if (current.OwnerBinding is not null && !HasOriginalQueueOwner(current))
            throw RefuseOriginalFollowUpInput(new InvalidOperationException(
                "Queued follow-up execution is not available for this task. The draft has not been submitted."), originalInput);
    }

    private static SteerInstruction MaterializeOriginalSteeringInput(TaskRunInvocationCustody original, SteerInstruction receipt) =>
        receipt.OriginalInputOnly == true
            ? receipt with { Instruction = original.ReadOriginalSteeringInput(receipt) }
            : receipt;

    private static bool HasExactSteeringInput(SteerInstruction steer) =>
        steer.Instruction is not null || steer.OriginalInputOnly == true;
}
