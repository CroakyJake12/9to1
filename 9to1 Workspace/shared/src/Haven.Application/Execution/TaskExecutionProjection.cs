using Haven.Core;

namespace Haven.Application;

/// <summary>Derived from the one durable owner; this is not a second task, graph, or permission store.</summary>
public sealed record TaskExecutionProjection(
    Guid TaskId, Guid ContextId, Guid ExecutionId, long PersistenceRevision,
    TaskExecutionLifecycle State, Guid? CurrentAttemptId, Guid? LastAcceptedActionId,
    Guid? CheckpointId, IReadOnlyList<TaskAcceptedActionProjection> AcceptedActions,
    IReadOnlyList<TaskPlanNode> UnfinishedActions)
{
    public TaskRunRecoveryObservation? RecoveryObservation { get; init; }
    /// <summary>Durable outcomes retained across pause/stop and cold continuation.
    /// These observations describe history; they issue no resume authority.</summary>
    public IReadOnlyList<TaskRunRecoveryObservation> RecoveryHistory { get; init; } = [];
    public IReadOnlyList<TaskRunDelegationIntent> ChildRuns { get; init; } = [];
    public TaskRunParentDelegation? ParentDelegation { get; init; }

    /// <summary>Task status may expose the redacted display summary and application observation,
    /// but exact private user instructions remain with the canonical owner/provider input.</summary>
    public static TaskExecutionSnapshot ForDisplay(TaskExecutionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var privateSteers = snapshot.Steers.Any(steer => steer.Instruction is not null);
        var privateQueue = snapshot.Queue.Any(queued => queued.Input is not null);
        return privateSteers || privateQueue ? snapshot with
        {
            Steers = privateSteers
                ? Array.AsReadOnly(snapshot.Steers.Select(steer => steer with { Instruction = null }).ToArray())
                : snapshot.Steers,
            Queue = privateQueue
                ? Array.AsReadOnly(snapshot.Queue.Select(queued => queued with { Input = null }).ToArray())
                : snapshot.Queue
        } : snapshot;
    }

    /// <summary>Presentation acknowledgment retains identity and status, not private model input.</summary>
    public static FollowUpDecision ForDisplay(FollowUpDecision decision) => decision with
    {
        Snapshot = ForDisplay(decision.Snapshot),
        Steer = decision.Steer is { } steer ? steer with { Instruction = null } : null,
        QueuedTask = decision.QueuedTask is { } queued ? queued with { Input = null } : null
    };

    public static TaskExecutionProjection From(TaskExecutionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var accepted = snapshot.Plan.Where(node => node.State == TaskPlanNodeState.Completed && node.Acceptance is not null)
            .Select(node => new TaskAcceptedActionProjection(node.ActionId, node.ParentActionId,
                node.Acceptance!.AttemptId, node.Acceptance.ObservedAt)).ToArray();
        return new(snapshot.TaskId, snapshot.ContextId, snapshot.ExecutionId, snapshot.PersistenceRevision,
            snapshot.State, snapshot.Attempts.LastOrDefault()?.Id,
            accepted.Any(action => action.ActionId == snapshot.LastCheckpointActionId) ? snapshot.LastCheckpointActionId : null,
            snapshot.CheckpointId, Array.AsReadOnly(accepted), Array.AsReadOnly(snapshot.Plan
                .Where(node => node.State is not (TaskPlanNodeState.Completed or TaskPlanNodeState.Superseded)).ToArray()))
        {
            RecoveryObservation = snapshot.RecoveryObservation,
            RecoveryHistory = Array.AsReadOnly(snapshot.RecoveryHistory.Select(history => history with
            { Causes = Array.AsReadOnly(history.Causes.ToArray()) }).ToArray()),
            ChildRuns = Array.AsReadOnly(snapshot.Delegations.Select(intent => intent with
            {
                RequestedPermissionScopes = Array.AsReadOnly(intent.RequestedPermissionScopes.ToArray())
            }).ToArray()),
            ParentDelegation = snapshot.ParentDelegation
        };
    }
}

/// <summary>Only the canonical owning-service acceptance may produce this projection.</summary>
public sealed record TaskAcceptedActionProjection(
    Guid ActionId, Guid? ParentActionId, Guid AttemptId, DateTimeOffset ObservedAt);
