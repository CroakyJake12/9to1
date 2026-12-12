namespace Haven.Core;

/// <summary>Whether a message sent while work is active changes the active run or creates durable follow-up work.</summary>
public enum TaskFollowUpMode
{
    Steer = 0,
    Queue = 1
}

public enum TaskFollowUpInference
{
    Explicit = 0,
    Inferred = 1
}

public enum TaskExecutionLifecycle
{
    Running = 0,
    WaitingSafeBoundary = 1,
    Blocked = 2,
    Suspended = 3,
    Completed = 4,
    Failed = 5,
    Cancelled = 6
}

public enum TaskExecutionDurability
{
    PersistedPlan = 0,
    RecoverableCheckpoint = 1,
    InMemoryContinuation = 2
}

public enum TaskPlanNodeState
{
    Pending = 0,
    Running = 1,
    WaitingSafeBoundary = 2,
    Blocked = 3,
    Completed = 4,
    Failed = 5,
    Cancelled = 6,
    Superseded = 7,
    RequiresReexecution = 8
}

public enum TaskActionInterruptionPolicy
{
    ReadOnlyCancellable = 0,
    SafeBoundary = 1,
    AtomicCommit = 2
}

public enum SteerInstructionState
{
    Pending = 0,
    WaitingSafeBoundary = 1,
    Applied = 2,
    Superseded = 3,
    Blocked = 4,
    Received = 5
}

public enum QueuedFollowUpState
{
    Queued = 0,
    Ready = 1,
    Running = 2,
    Blocked = 3,
    Completed = 4,
    Failed = 5,
    Cancelled = 6,
    PromotedToSteer = 7,
    Admitting = 8
}

public sealed record TaskPlanNode(
    Guid ActionId,
    Guid? ParentActionId,
    string Summary,
    TaskPlanNodeState State,
    TaskActionInterruptionPolicy InterruptionPolicy,
    int PlanVersion,
    Guid? SupersedesActionId = null,
    Guid? RemediationId = null,
    IReadOnlyList<string>? RequiredPermissionScopes = null)
{
    public TaskActionAcceptance? Acceptance { get; init; }
    public TaskOriginalToolIntent? OriginalToolIntent { get; init; }
    /// <summary>Owning original result observation, not receipt authority. Legacy/unknown results remain null.</summary>
    public TaskActionOperationOutcome? OriginalOperationOutcome { get; init; }
}

public sealed record SteerInstruction(
    Guid Id,
    Guid TaskId,
    Guid ExecutionId,
    long Sequence,
    string Summary,
    TaskFollowUpInference Inference,
    SteerInstructionState State,
    IReadOnlyList<Guid> AffectedActionIds,
    DateTimeOffset CreatedAt,
    Guid? SupersededById = null,
    IReadOnlyList<string>? RequiredPermissionScopes = null)
{
    /// <summary>Exact durable user input, when permitted. Never infer missing input from Summary.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Instruction { get; init; }
    /// <summary>Receipt only: exact input belongs to the live original invocation and is never persisted here.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? OriginalInputOnly { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ContextId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? ReceivedRevision { get; init; }
    /// <summary>Observation of the exact future response registration CAS, never a permission or replay grant.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SteerInstructionApplication? Application { get; init; }
}

public sealed record SteerInstructionApplication(Guid ResponseActionId, Guid AttemptId, DateTimeOffset AppliedAt);

public sealed record QueuedFollowUpTask(
    Guid TaskId,
    Guid OwnerTaskId,
    Guid? OriginatingExecutionId,
    string Summary,
    long CreationOrder,
    int Position,
    QueuedFollowUpState State,
    Guid? DependencyTaskId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? IdempotencyKey = null)
{
    /// <summary>Exact saved text when present. A legacy display summary never reconstructs missing input.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public QueuedFollowUpTextInput? Input { get; init; }
    /// <summary>Fixed dispatch intent. Presence never proves that a child process ran.</summary>
    public QueuedFollowUpExecution? Execution { get; init; }
    public string? Blocker { get; init; }
}

/// <summary>Saved identities and exact input digest, never a fresh authority or replay grant.</summary>
public sealed record QueuedFollowUpExecution(int Schema, Guid ExecutionId, Guid UserMessageId,
    long InputRevision, string InputSha256, DateTimeOffset ClaimedAt);

public sealed record TaskRunParentQueuedFollowUp(Guid OwnerTaskId, Guid OwnerExecutionId,
    Guid QueuedTaskId, long InputRevision, string InputSha256);

/// <summary>Saved user data only, never dispatch, branch or permission authority.</summary>
public sealed record QueuedFollowUpTextInput(
    int Schema, Guid ContextId, Guid? BranchId, long Revision, string Instruction);

public sealed record TaskExecutionSnapshot(
    Guid TaskId,
    Guid ContextId,
    Guid ExecutionId,
    string PromptSummary,
    TaskExecutionLifecycle State,
    TaskExecutionDurability Durability,
    int PlanVersion,
    IReadOnlyList<TaskPlanNode> Plan,
    IReadOnlyList<SteerInstruction> Steers,
    IReadOnlyList<QueuedFollowUpTask> Queue,
    IReadOnlyList<string> ApprovedPermissionScopes,
    Guid? LastCheckpointActionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    /// <summary>Only acknowledged owner CAS advances this revision. Legacy persisted rows begin at zero.</summary>
    public long PersistenceRevision { get; init; }
    public TaskExecutionOwnerBinding? OwnerBinding { get; init; }
    public IReadOnlyList<TaskRunAttempt> Attempts { get; init; } = [];
    public Guid? CheckpointId { get; init; }
    public TaskRunRecoveryObservation? RecoveryObservation { get; init; }
    /// <summary>Conserved original observations resolved by an owning live continuation; history supplies no authority.</summary>
    public IReadOnlyList<TaskRunRecoveryObservation> RecoveryHistory { get; init; } = [];
    /// <summary>Fixed canonical child observations. Persisted links and scopes never issue authority.</summary>
    public IReadOnlyList<TaskRunDelegationIntent> Delegations { get; init; } = [];
    public TaskRunParentDelegation? ParentDelegation { get; init; }
    public TaskRunParentQueuedFollowUp? ParentQueuedFollowUp { get; init; }
    /// <summary>Verified completion evidence for a Goal task. A turn ending or slice boundary never supplies this.</summary>
    public string? GoalCompletionEvidence { get; init; }
    /// <summary>Independent blocker review for a Goal task. The working agent cannot approve its own incomplete stop.</summary>
    public GoalBlockerReview? GoalBlockerReview { get; init; }
    /// <summary>Direct user Stop fence for the pending/active follow-up chain.</summary>
    public DateTimeOffset? QueueStopRequestedAt { get; init; }
}

/// <summary>Independent blocker review result for a Goal task.</summary>
public enum GoalBlockerReviewFinding
{
    Ambiguity = 0,
    RecoverableError = 1,
    FailedFirstApproach = 2,
    GenuineBlocker = 3
}

/// <summary>Saved review evidence. The working agent cannot approve its own incomplete stop.</summary>
public sealed record GoalBlockerReview(
    Guid ReviewId,
    string WorkingAgent,
    string ReviewerAgent,
    string Blocker,
    string AttemptedApproaches,
    GoalBlockerReviewFinding Finding,
    string? ReviewerEvidence,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt);

public sealed record FollowUpDecision(
    TaskFollowUpMode Mode,
    TaskFollowUpInference Inference,
    TaskExecutionSnapshot Snapshot,
    SteerInstruction? Steer = null,
    QueuedFollowUpTask? QueuedTask = null,
    bool CancellationRequested = false,
    bool WaitingForSafeBoundary = false,
    bool RequiresApproval = false);

public sealed record QueueCheckpointResult(
    TaskExecutionSnapshot Snapshot,
    QueuedFollowUpTask? ReadyTask);

/// <summary>Completion of a once-requested operation is distinct from business success.
/// These persisted fields supply no execution or replay authority.</summary>
public sealed record TaskActionOperationOutcome(
    bool? RequestedOperationCompleted,
    bool? BusinessSucceeded,
    int? ProcessExitCode,
    bool? ProcessTimedOut,
    DateTimeOffset ObservedAt);
