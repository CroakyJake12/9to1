using System.Runtime.CompilerServices;
using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    private sealed class OriginalFollowUpInputCall
    {
        internal Exception? PreEffectRefusal;
    }
    private readonly ConditionalWeakTable<Task, OriginalFollowUpInputCall> _originalFollowUpInputs = new();

    private Task<FollowUpDecision> StartOriginalFollowUpInput(Func<OriginalFollowUpInputCall, Task<FollowUpDecision>> body)
    {
        var original = new OriginalFollowUpInputCall();
        var actual = body(original);
        _originalFollowUpInputs.Add(actual, original);
        return actual;
    }

    // The private call is passed only to this submitted input's pre-effect gates.
    // A repository callback, nested public command or rethrown cause cannot acquire it.
    private static T RefuseOriginalFollowUpInput<T>(T cause, OriginalFollowUpInputCall? original) where T : Exception
    {
        if (original is not null) original.PreEffectRefusal = cause;
        return cause;
    }

    /// <summary>Exact completed call + same source-issued pre-effect cause only. A copied Task,
    /// exception type, failed write or foreign coordinator cannot acknowledge this outcome.</summary>
    public bool IsAcknowledgedOriginalFollowUpInputRefusal(Task actual) =>
        actual.IsFaulted && _originalFollowUpInputs.TryGetValue(actual, out var original)
        && original.PreEffectRefusal is { } refusal && actual.Exception is { InnerExceptions.Count: 1 } payload
        && ReferenceEquals(payload.InnerExceptions[0], refusal);
}
