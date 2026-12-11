using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HavenOS.Apps.Dev.Autonomous;

public enum DeveloperAutonomousMissionState
{
    Idle,
    SelectingTask,
    Implementing,
    Verifying,
    Reviewing,
    Integrating,
    Paused,
    Completed,
    Blocked,
    Failed
}

public enum DeveloperMissionTaskState
{
    Queued,
    Active,
    Implementing,
    Verifying,
    ReviewPending,
    ReworkRequired,
    Approved,
    Integrated,
    Blocked,
    Deferred
}

public enum DeveloperAgentRole
{
    Worker,
    Supervisor,
    DelegatedSubagent
}

public enum DeveloperLoopKind
{
    RepeatedSemanticAction,
    RepeatedFailedTool,
    RepeatedReasoning,
    NoProgressCycle,
    OscillatingReversal
}

public enum DeveloperLoopResultClass
{
    Succeeded,
    Failed,
    Rejected,
    VerificationFailed,
    VerificationPassed,
    TransientDeferred
}

public enum DeveloperLoopEscalation
{
    None,
    Interrupt,
    ContextRenewal,
    Ejection
}

/// <summary>One bounded turn of loop evidence. All keys are hashes; never raw prompts.</summary>
public sealed record DeveloperLoopTurnEvidence(
    string SemanticKeySha256,
    string ReasoningSha256,
    DeveloperLoopResultClass ResultClass,
    string DiagnosticSha256,
    string ProgressSha256,
    int TurnCount,
    DateTimeOffset Timestamp);

/// <summary>Typed loop detection report persisted as a receipt and carried in event details.</summary>
public sealed record DeveloperLoopDetectionReport(
    string ReportId,
    string MissionId,
    string TaskId,
    DeveloperLoopKind Kind,
    DeveloperLoopEscalation Escalation,
    bool BudgetExhausted,
    int TurnCount,
    int NoProgressStreak,
    int InterruptCount,
    int RenewalCount,
    string ProgressFingerprint,
    string DiffSha256,
    IReadOnlyList<int> EvidenceTurns,
    IReadOnlyList<string> AttemptedStrategyKeys,
    string AlternativeStrategy,
    string ExpectedNextVerifiableAction,
    DateTimeOffset DetectedAt)
{
    public const string CurrentSchema = "9to1.loop-detection/v1";
    public const string DetectedEventKind = "loop_detected";
    public const string InterruptEventKind = "loop_interrupt_issued";
    public const string RenewedEventKind = "loop_context_renewed";
    public const string RenewalRefusedEventKind = "loop_context_renewal_refused";
    public const string EjectedEventKind = "loop_ejected";
    public string Schema { get; init; } = CurrentSchema;
}

/// <summary>
/// Retained ejection evidence. The matching blocked task snapshot establishes
/// that ejection happened; this receipt alone is prepared evidence. Worktree,
/// diff, history and permissions are always retained; nothing is reset.
/// </summary>
public sealed record DeveloperLoopEjectionReceipt(
    string ReceiptId,
    string MissionId,
    string TaskId,
    DeveloperLoopKind Kind,
    string DiffSha256,
    string? WorktreePath,
    string? SuggestedAssigneeModelId,
    int CumulativeTurnCount,
    int InterruptCount,
    int RenewalCount,
    bool BudgetExhausted,
    string ReportId,
    DateTimeOffset EjectedAt);

public enum DeveloperAdmissionResource { MemoryMiB, DiskBytes }
public enum DeveloperMissionStopIntent { Owner, Budget }

/// <summary>A resource observation made before admitting the next action.</summary>
public sealed record DeveloperResourceAdmissionDeferral(
    DeveloperAdmissionResource Resource, long Available, long Minimum,
    DateTimeOffset ObservedAt, string Revision, string? TaskId)
{
    public const string EventKind = "resource_admission_deferred";
    public const string CancelledEventKind = "resource_admission_cancelled";
    public const string HostOutcome = "resource_wait";

    public bool MatchesPause(DeveloperAutonomousMission mission) =>
        Enum.IsDefined(Resource) && Available >= 0 && Minimum > 0 && Available < Minimum &&
        mission.State == DeveloperAutonomousMissionState.Paused && mission.UpdatedAt == ObservedAt &&
        mission.CurrentRevision == Revision && mission.ActiveTask?.TaskId == TaskId &&
        !mission.CompletionStopUnconfirmed && mission.ActiveDulcheRunId is null &&
        mission.ActiveTask?.State is not (DeveloperMissionTaskState.ReviewPending or DeveloperMissionTaskState.Blocked
            or DeveloperMissionTaskState.Integrated);
}

/// <summary>Typed only at the pre-action admission gate, never a general retry instruction.</summary>
public sealed class DeveloperResourceAdmissionDeferredException(
    DeveloperAdmissionResource resource, long available, long minimum)
    : InvalidOperationException(resource == DeveloperAdmissionResource.MemoryMiB
        ? $"Host available memory ({available} MiB) is below the safety floor ({minimum} MiB)."
        : $"Free disk space ({available / (1024L * 1024L * 1024L)} GiB) is below the safety floor ({minimum / (1024L * 1024L * 1024L)} GiB).")
{
    public DeveloperAdmissionResource Resource { get; } = resource;
    public long Available { get; } = available;
    public long Minimum { get; } = minimum;
}

/// <summary>
/// Optional owner-selected boundaries for a fixed development objective. Paths are
/// explicit files, not directory scopes; null policy preserves interactive defaults.
/// </summary>
public sealed record DeveloperAutonomousInvocationPolicy
{
    public IReadOnlyList<string> AllowedSourcePaths { get; init; } = [];
    public IReadOnlyList<string> AllowedTestPaths { get; init; } = [];
    public required string BuildProject { get; init; }
    public required string TestProject { get; init; }
    public string? TestFilter { get; init; }

    public DeveloperAutonomousInvocationPolicy Normalize(string repositoryRoot)
    {
        IReadOnlyList<string> Files(IReadOnlyList<string>? paths)
        {
            if (paths is null || paths.Count == 0)
                throw new ArgumentException("An invocation policy requires explicit source and test files.");
            var result = paths.Select(path => DeveloperAutonomousWorkspaceTools
                .NormalizeAndValidateRelativePath(repositoryRoot, path)).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).ToArray();
            if (result.Any(path => Directory.Exists(Path.Combine(repositoryRoot, path))))
                throw new ArgumentException("Invocation policy edit paths must name files, not directories.");
            return Array.AsReadOnly(result);
        }

        var source = Files(AllowedSourcePaths);
        var tests = Files(AllowedTestPaths);
        if (source.Intersect(tests, StringComparer.Ordinal).Any())
            throw new ArgumentException("Invocation policy source and test file roles must not overlap.");
        var build = DeveloperAutonomousWorkspaceTools.NormalizeAndValidateRelativePath(repositoryRoot, BuildProject);
        var test = DeveloperAutonomousWorkspaceTools.NormalizeAndValidateRelativePath(repositoryRoot, TestProject);
        if (!(build.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                || build.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                || build.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            || !test.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invocation policy requires a build project/solution and a test project.");
        if (source.Concat(tests).Any(path => path == build || path == test))
            throw new ArgumentException("Pinned verification projects cannot also be invocation policy edit targets.");
        var filter = string.IsNullOrWhiteSpace(TestFilter) ? null : TestFilter;
        if (filter is not null && !Regex.IsMatch(filter, @"^[A-Za-z0-9_.\-=~|&()! ]{1,240}$"))
            throw new ArgumentException("Invocation policy test filter contains unsupported characters.");
        return this with { AllowedSourcePaths = source, AllowedTestPaths = tests,
            BuildProject = build, TestProject = test, TestFilter = filter };
    }

    public static bool Equivalent(string repositoryRoot, DeveloperAutonomousInvocationPolicy? left,
        DeveloperAutonomousInvocationPolicy? right)
    {
        if (left is null || right is null) return left is null && right is null;
        left = left.Normalize(repositoryRoot);
        right = right.Normalize(repositoryRoot);
        return left.BuildProject == right.BuildProject && left.TestProject == right.TestProject
            && left.TestFilter == right.TestFilter
            && left.AllowedSourcePaths.SequenceEqual(right.AllowedSourcePaths, StringComparer.Ordinal)
            && left.AllowedTestPaths.SequenceEqual(right.AllowedTestPaths, StringComparer.Ordinal);
    }
}

public sealed record DeveloperAutonomousMissionOptions
{
    public required string RepositoryRoot { get; init; }
    public string? ProgrammeDirectory { get; init; }
    public string? StoreDirectory { get; init; }
    public string? WorktreesRoot { get; init; }
    public string? MissionName { get; init; }
    public string? Objective { get; init; }
    public string? WorkerModelId { get; init; }
    public string? SupervisorModelId { get; init; }
    public string? PreferredOwner { get; init; }
    public string? BaseRevision { get; init; }
    public string? IntegrationBranch { get; init; }
    public bool AutoAdvance { get; init; } = true;
    public bool GuardedIntegration { get; init; } = true;
    public bool RequireSupervisorReview { get; init; } = true;
    public bool RequireTestFileChange { get; init; } = true;
    public bool EnableReasoning { get; init; } = true;
    public int ContextBudgetTokens { get; init; } = 131_072;
    public int CompactThresholdTokens { get; init; } = 48_000;
    public int MaxCompletionTokens { get; init; } = 8_192;
    public TimeSpan StreamIdleTimeout { get; init; } = TimeSpan.FromMinutes(2);
    // Null means no cumulative turn ceiling. A positive value is an explicit finite policy.
    public int? MaxTurnsPerTask { get; init; }
    // Consecutive turns without a source change or fresh evidence remain bounded separately.
    public int MaxIdleTurns { get; init; } = 5;
    // Permanent loop detection extends the no-progress supervisor (it does not
    // replace it): semantic repetition, identical failures, no-progress cycles
    // and oscillating reversals are detected against progress fingerprints
    // (exact diff + fresh verification on that diff + milestone advancement),
    // never against a total-turn ceiling. Transient deferrals are excluded.
    public bool EnableLoopDetection { get; init; } = true;
    public int LoopNoProgressTurnsBeforeInterrupt { get; init; } = 10;
    public int LoopRepeatedActionThreshold { get; init; } = 3;
    public int LoopOscillationReturnThreshold { get; init; } = 2;
    public int LoopMaxInterruptsPerTask { get; init; } = 2;
    public int LoopMaxContextRenewalsPerTask { get; init; } = 2;
    public int LoopEvidenceWindowTurns { get; init; } = 32;
    // Null means no overall task-count limit; explicit bounded runs remain supported.
    public int? MaxTasksPerRun { get; init; }
    public int MemoryFloorMiB { get; init; } = 1100;
    public long DiskFloorGiB { get; init; } = 10;
    public string? SdkLockPath { get; init; }
    // Native SDK lane scheduler (owner superseding order): up to 8 concurrent
    // isolated lanes, one per worktree, memory-adaptive admission. Defaults keep
    // an 8 GiB resident guard plus 4 GiB measured headroom per admitted lane.
    public int SdkLaneMaxSlots { get; init; } = 8;
    public DeveloperSdkLanePriority SdkLanePriority { get; init; } = DeveloperSdkLanePriority.Normal;
    public string? SdkLaneStateDirectory { get; init; }
    public long SdkLaneGuardMiB { get; init; } = 8192;
    public long SdkLaneReservePerSlotMiB { get; init; } = 4096;
    public string? GuardedBuildScriptPath { get; init; }
    public string DotNetExecutable { get; init; } = "dotnet";
    public string? DefaultBuildProject { get; init; }
    public string? DefaultTestProject { get; init; }
    public DeveloperAutonomousInvocationPolicy? InvocationPolicy { get; init; }
    public int CommandTimeoutSeconds { get; init; } = 600;
}

public sealed record DeveloperModelInfo(
    string Id,
    string Name,
    string State,
    string? Gpu,
    int ContextLength,
    int Slots,
    string? Engine,
    string? Ownership,
    bool? CanStart = null)
{
    public bool IsLoaded => State.Equals("loaded", StringComparison.OrdinalIgnoreCase)
        || State.Equals("ready", StringComparison.OrdinalIgnoreCase)
        || State.Equals("running", StringComparison.OrdinalIgnoreCase)
        || State.Equals("active", StringComparison.OrdinalIgnoreCase);

    // This is eligibility for the canonical request boundary, not proof of loading.
    // An explicit daemon decision overrides legacy installed-state inference.
    public bool IsAvailableForInference => IsLoaded || CanStart == true
        || (CanStart is null && (State.Equals("installed", StringComparison.OrdinalIgnoreCase)
            || State.Equals("unloaded", StringComparison.OrdinalIgnoreCase)
            || State.Equals("stopped", StringComparison.OrdinalIgnoreCase)
            || State.Equals("idle", StringComparison.OrdinalIgnoreCase)));
}

public sealed record DeveloperGpuTelemetry(
    string Name,
    int UsedMiB,
    int TotalMiB,
    int FreeMiB,
    double? TemperatureC,
    double? UtilizationPercent);

public sealed record DeveloperResourceSnapshot(
    long HostAvailableMiB,
    long HostTotalMiB,
    long DiskFreeBytes,
    double? CpuLoad1m,
    IReadOnlyList<DeveloperGpuTelemetry> Gpus);

public sealed record DeveloperDulcheStatus(
    string Phase,
    bool StopAll,
    IReadOnlyList<DeveloperModelInfo> Models,
    DeveloperResourceSnapshot Resources,
    int ActiveAgentsCount);

public sealed record DeveloperChatMessage(
    string Role,
    string Content);

public sealed record DeveloperCompletionRequest(
    string ModelId,
    IReadOnlyList<DeveloperChatMessage> Messages,
    int MaxTokens = 4096,
    double Temperature = 0.1,
    bool EnableReasoning = true,
    bool RequireJsonObject = false,
    string? Objective = null,
    string? IdempotencyKey = null);

public sealed record DeveloperStreamChunk(
    string? ContentDelta,
    string? ReasoningDelta,
    string? FinishReason,
    int? PromptTokens,
    int? CompletionTokens,
    double? TokensPerSecond,
    string? RunId);

public sealed record DeveloperCompletionResult(
    string RunId,
    string ModelId,
    string Content,
    string ReasoningContent,
    string FinishReason,
    int PromptTokens,
    int CompletionTokens,
    double? TokensPerSecond,
    TimeSpan Elapsed);

public sealed record DeveloperParsedDiagnostic(
    string RelativePath,
    int Line,
    int Column,
    string Severity,
    string Code,
    string Message);

public sealed record DeveloperBuildVerificationReport(
    bool BuildSucceeded,
    bool TestsSucceeded,
    int BuildExitCode,
    int TestExitCode,
    int TestsPassed,
    int TestsFailed,
    int TestsSkipped,
    string BuildProject,
    string? TestProject,
    string? TestFilter,
    string CombinedOutput,
    IReadOnlyList<DeveloperParsedDiagnostic> Diagnostics,
    DateTimeOffset VerifiedAt,
    string SourceDiffSha256,
    double DurationSeconds);

public sealed record DeveloperReviewReceipt(
    string TaskId,
    string ReviewerModelId,
    string WorkerModelId,
    string DiffSha256,
    IReadOnlyList<string> ChangedPaths,
    bool Approved,
    string Reason,
    string BindingDigest,
    DateTimeOffset ReviewedAt);

public sealed record DeveloperIntegrationReceipt(
    string MissionId,
    string TaskId,
    string BranchName,
    string ParentRevision,
    string CommitRevision,
    string DiffSha256,
    IReadOnlyList<string> ChangedPaths,
    IReadOnlyList<string> RequirementIds,
    string WorkerModelId,
    string? ReviewerModelId,
    DateTimeOffset IntegratedAt);

public sealed record DeveloperDelegatedAgentRun(
    string RunId,
    DeveloperAgentRole Role,
    string ModelId,
    string Objective,
    string Status,
    string LiveContent,
    string LiveReasoning,
    int PromptTokens,
    int CompletionTokens,
    double? TokensPerSecond,
    string? DulcheRunId,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string? ResultSummary);

public sealed record DeveloperMissionMessage(
    int Index,
    string Role,
    string Content,
    string? ReasoningContent,
    string? Operation,
    string? Target,
    DateTimeOffset Timestamp,
    string Sha256,
    string ChainSha256);

public sealed record DeveloperMissionNote(
    int MessageIndex,
    string? TaskId,
    string Finding,
    string? NextAction,
    IReadOnlyList<string> References,
    DateTimeOffset CreatedAt);

public sealed record DeveloperMissionContextEpoch(
    string EpochId,
    string MissionId,
    string? ActiveTaskId,
    int CoveredMessageCount,
    int ProjectedPromptTokens,
    string IndexChainHead,
    string Reason,
    DateTimeOffset CreatedAt,
    IReadOnlyList<DeveloperChatMessage> ProjectedMessages);

public sealed record DeveloperMissionCheckpoint(
    string CheckpointId,
    string MissionId,
    string? TaskId,
    DeveloperAutonomousMissionState MissionState,
    string BaseRevision,
    string CurrentRevision,
    string DiffSha256,
    IReadOnlyList<string> ChangedPaths,
    int HistoryMessageCount,
    string HistoryChainHead,
    int LastPromptTokens,
    string Reason,
    string Summary,
    DateTimeOffset CreatedAt,
    string? WorktreePath);

public sealed record DeveloperMissionEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Kind,
    string Message,
    string? TaskId = null,
    string? ModelId = null,
    string? Details = null);

/// <summary>
/// JSON payload in a worker_completion_received event's existing Details field.
/// Binds a canonically appended worker reply to its transcript record before action
/// dispatch. It does not attest action execution, backend identity or run ownership.
/// A null completion-reported run ID leaves that side of the binding unknown.
/// </summary>
public sealed record DeveloperWorkerCompletionBinding(
    string MissionId,
    string TaskId,
    string? CompletionReportedRunId,
    string RequestedModelId,
    string CompletionReportedModelId,
    int AssistantMessageIndex,
    string AssistantMessageSha256,
    string AssistantChainSha256,
    string ContentSha256,
    bool ParsedJsonObject)
{
    public const string EventKind = "worker_completion_received";
    public const string CurrentSchema = "9to1.worker-completion-binding/v1";
    public string Schema { get; init; } = CurrentSchema;
}

/// <summary>Explicit, inspected recovery of one retained task; never an automatic retry grant.</summary>
public sealed record DeveloperBlockedTaskReworkRequest(
    string TaskId,
    string ExpectedBaseRevision,
    string ExpectedCurrentRevision,
    string ExpectedDiffSha256,
    string ExpectedHistoryChainHead,
    string ExpectedInvocationPolicySha256,
    int ExpectedTurnCount,
    string Reason,
    string ExpectedTaskSnapshotSha256)
{
    public static string ComputeTaskSnapshotSha256(DeveloperMissionTask task) =>
        DeveloperAutonomousMissionStore.Sha256Hex(JsonSerializer.Serialize(task, DeveloperAutonomousMissionStore.JsonOptions));

    public static string ComputeInvocationPolicySha256(string repositoryRoot, DeveloperAutonomousInvocationPolicy? policy) =>
        DeveloperAutonomousMissionStore.Sha256Hex(JsonSerializer.Serialize(policy?.Normalize(repositoryRoot),
            DeveloperAutonomousMissionStore.JsonOptions));
}

/// <summary>
/// Immutable prepared intent and retained blocked snapshot. The matching mission
/// ReworkId and final event establish admission; this receipt alone does not.
/// A null ConfiguredMaxTurnsPerTask records an explicitly unbounded target policy.
/// </summary>
public sealed record DeveloperBlockedTaskReworkReceipt(
    string ReworkId,
    string MissionId,
    string TaskId,
    DeveloperMissionTask PreviousTask,
    int CumulativeTurnCount,
    int? ConfiguredMaxTurnsPerTask,
    int PreservedIdleTurns,
    int ConfiguredMaxIdleTurns,
    string DiffSha256,
    string WorktreePath,
    string HistoryChainHead,
    string InvocationPolicySha256,
    string Reason,
    DateTimeOffset PreparedAt);

/// <summary>
/// One advisory review of a consecutive non-progress boundary. CompletedAt is set
/// only after guidance is durably appended; null means pending or interrupted.
/// Completion permits one next worker action at the bound counters and diff. It
/// neither resets those counters nor approves an implementation or integration.
/// </summary>
public sealed record DeveloperNoProgressReview(
    string ReviewId,
    int TurnCount,
    int IdleTurns,
    string DiffSha256,
    DateTimeOffset RequestedAt)
{
    public DateTimeOffset? CompletedAt { get; init; }
    public string? DelegationRunId { get; init; }
    public string? GuidanceReceiptName { get; init; }
    public int? GuidanceMessageIndex { get; init; }
    public string? GuidanceMessageSha256 { get; init; }
    public string? GuidanceChainSha256 { get; init; }
}

public sealed record DeveloperMissionTask
{
    public required string TaskId { get; init; }
    public required string ModuleId { get; init; }
    public required string Title { get; init; }
    public required IReadOnlyList<string> RecordIds { get; init; }
    public required string Focus { get; init; }
    public required string AcceptanceCriteria { get; init; }
    public IReadOnlyList<string> AllowedSourcePaths { get; init; } = [];
    public IReadOnlyList<string> AllowedTestPaths { get; init; } = [];
    public string? BuildProject { get; init; }
    public string? TestProject { get; init; }
    public string? TestFilter { get; init; }
    public string? WorktreePath { get; init; }
    public string? BaseRevision { get; init; }
    public string? CurrentRevision { get; init; }
    public DeveloperMissionTaskState State { get; init; } = DeveloperMissionTaskState.Queued;
    public IReadOnlyList<string> ChangedPaths { get; init; } = [];
    public string DiffText { get; init; } = "";
    public string DiffSha256 { get; init; } = "";
    public DeveloperBuildVerificationReport? Verification { get; init; }
    public DeveloperReviewReceipt? Review { get; init; }
    public DeveloperIntegrationReceipt? Integration { get; init; }
    public int TurnCount { get; init; }
    public int IdleTurns { get; init; }
    // Preserve pre-existing task JSON and snapshot hashes when no marker exists.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeveloperNoProgressReview? NoProgressReview { get; init; }
    // Bounded loop-detection state (extension of the no-progress supervisor).
    // Evidence/history lists are capped by the engine; counters are cumulative
    // within the task and are never treated as a total-turn ceiling.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DeveloperLoopTurnEvidence>? LoopEvidence { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? LoopProgressHistory { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastProgressFingerprint { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LoopNoProgressStreak { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LoopInterruptCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LoopRenewalCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeveloperLoopKind? LastLoopKind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LastLoopAt { get; init; }
    public string? ReworkId { get; init; }
    public IReadOnlyList<string> VisitedActionDigests { get; init; } = [];
    public string? Summary { get; init; }
    public string? BlockerReason { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
}

public sealed record DeveloperAutonomousMission
{
    public const string CurrentSchema = "9to1-build-autonomous-mission-v1";
    public string Schema { get; init; } = CurrentSchema;
    public required string MissionId { get; init; }
    public required string Name { get; init; }
    public required string Objective { get; init; }
    public required string RepositoryRoot { get; init; }
    public string? ProgrammeDirectory { get; init; }
    public required string IntegrationBranch { get; init; }
    public required string BaseRevision { get; init; }
    public required string CurrentRevision { get; init; }
    public string? WorkerModelId { get; init; }
    public string? SupervisorModelId { get; init; }
    public string? PreferredOwner { get; init; }
    public DeveloperAutonomousInvocationPolicy? InvocationPolicy { get; init; }
    public DeveloperAutonomousMissionState State { get; init; } = DeveloperAutonomousMissionState.Idle;
    public bool AutoAdvance { get; init; } = true;
    public bool GuardedIntegration { get; init; } = true;
    public bool RequireSupervisorReview { get; init; } = true;
    public bool RequireTestFileChange { get; init; } = true;
    public bool EnableReasoning { get; init; } = true;
    public int ContextBudgetTokens { get; init; } = 131_072;
    public int CompactThresholdTokens { get; init; } = 48_000;
    public int LastPromptTokens { get; init; }
    public int ProgrammeModuleCursor { get; init; }
    public int TranscriptCount { get; init; }
    public string TranscriptChainHead { get; init; } = "";
    public string? ActiveEpochId { get; init; }
    public string? ActiveDulcheRunId { get; init; }
    public bool CompletionStopUnconfirmed { get; init; }
    public DeveloperResourceAdmissionDeferral? ResourceAdmissionDeferral { get; init; }
    public DeveloperMissionTask? ActiveTask { get; init; }
    public IReadOnlyList<DeveloperMissionTask> CompletedTasks { get; init; } = [];
    public IReadOnlyList<DeveloperMissionTask> BlockedTasks { get; init; } = [];
    public IReadOnlyList<DeveloperMissionCheckpoint> Checkpoints { get; init; } = [];
    public IReadOnlyList<DeveloperMissionNote> Notes { get; init; } = [];
    public IReadOnlyList<DeveloperDelegatedAgentRun> DelegatedRuns { get; init; } = [];
    public IReadOnlyList<string> CompletedRecordIds { get; init; } = [];
    public IReadOnlyList<string> BlockedRecordIds { get; init; } = [];
    public string? LastError { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public int ArchivedBlockedAttemptCount => BlockedTasks.Count;

    [JsonIgnore]
    public int UnresolvedBlockedTaskCount => AllTasks.Count(task => task.State == DeveloperMissionTaskState.Blocked
        && task.RecordIds.Any(id => !CompletedRecordIds.Contains(id, StringComparer.Ordinal)));

    [JsonIgnore]
    public IReadOnlyList<DeveloperMissionTask> AllTasks
    {
        get
        {
            var list = new List<DeveloperMissionTask>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (ActiveTask is not null && seen.Add(ActiveTask.TaskId)) list.Add(ActiveTask);
            foreach (var task in CompletedTasks)
                if (seen.Add(task.TaskId)) list.Add(task);
            // Keep every archived attempt in BlockedTasks, but one current UI row
            // per task identity. Unique historical tasks retain their original order.
            foreach (var task in BlockedTasks.GroupBy(task => task.TaskId, StringComparer.Ordinal)
                .Select(group => group.OrderByDescending(task => task.TurnCount).ThenByDescending(task => task.CompletedAt).First()))
                if (seen.Add(task.TaskId)) list.Add(task);
            return list;
        }
    }
}
