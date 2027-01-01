namespace NineToOne.V10.Contracts;

public sealed record ThreadParticipant(
    string ParticipantId,
    string Kind,
    PrincipalRef Principal,
    string ProfileVersionRef,
    Scope Scope,
    string ThreadId);

public sealed record ThreadRecord(
    string ThreadId,
    string OwnerPrincipalId,
    Scope Scope,
    string Title,
    ThreadMode Mode,
    IReadOnlyList<ThreadParticipant> Participants,
    IReadOnlyList<string> ActiveGoalIds,
    IReadOnlyList<string> ActiveRunIds,
    string? DraftRef,
    string CreatedAt,
    string UpdatedAt,
    string State,
    string? ModelProfileId,
    string? EngineId,
    string? ProviderId,
    string Storage,
    string RetentionPolicyRef,
    string? LastRoutePlanId = null);

public sealed record RunRecord(
    string RunId,
    string ThreadId,
    string? GoalId,
    string? AttemptOf,
    int Attempt,
    RunState State,
    string? RoutePlanId,
    string? ModelProfileId,
    string? EngineId,
    string? ProviderId,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    IReadOnlyList<string> ReceiptRefs,
    IReadOnlyList<string> ConfirmedEffects,
    IReadOnlyList<string> PendingEffects,
    string? Detail = null,
    IReadOnlyList<string>? Corrections = null);

public sealed record CreateThreadRequest(
    string Title,
    ThreadMode Mode,
    string? ModelProfileId = null,
    string? EngineId = null,
    string? ProviderId = null,
    string Storage = "local",
    string RetentionPolicyRef = "default");

public sealed record ParticipantUpdate(
    ThreadMode? Mode = null,
    string? ModelProfileId = null,
    string? EngineId = null,
    string? ProviderId = null,
    ThreadParticipant? Participant = null);

public sealed record DelegationRequest(ThreadParticipant ChildParticipant, string Objective);

public interface IThreadService
{
    Task<ThreadRecord> CreateThreadAsync(CreateThreadRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ThreadRecord> GetThreadAsync(string threadId, RequestContext ctx, CancellationToken ct = default);
    Task<ThreadRecord> UpdateParticipantAsync(string threadId, ParticipantUpdate update, RequestContext ctx, CancellationToken ct = default);
    Task<ThreadRecord> CloseViewAsync(string threadId, RequestContext ctx, CancellationToken ct = default);
    Task<ThreadRecord> ResumeThreadAsync(string threadId, RequestContext ctx, CancellationToken ct = default);
    Task<RunRecord> SubmitTurnAsync(
        string threadId,
        string input,
        string modelProfileId,
        string engineId,
        string providerId,
        string? routePlanId,
        RequestContext ctx,
        CancellationToken ct = default);
    Task<RunRecord> TransitionRunAsync(string runId, RunState state, string? detail, RequestContext ctx, CancellationToken ct = default);
    Task<RunRecord> DelegateAsync(string parentRunId, DelegationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<RunRecord> CorrectRunAsync(string runId, string correction, RequestContext ctx, CancellationToken ct = default);
    Task<RunRecord> GetRunAsync(string runId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record GoalRecord(
    string GoalId,
    string ThreadId,
    string? ParentGoalId,
    string Objective,
    IReadOnlyList<string> CompletionConditions,
    GoalState State,
    int Priority,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> EvidenceRefs,
    int Version);

public sealed record ProgressEvaluation(bool ConditionsMet, IReadOnlyList<string> UnmetConditions, DateTimeOffset At);

public interface IGoalService
{
    Task<GoalRecord> CreateAsync(string threadId, string objective, IReadOnlyList<string> completionConditions, string? parentGoalId, int priority, RequestContext ctx, CancellationToken ct = default);
    Task<GoalRecord> UpdateAsync(string goalId, int expectedVersion, string? objective, IReadOnlyList<string>? completionConditions, RequestContext ctx, CancellationToken ct = default);
    Task<GoalRecord> PauseAsync(string goalId, RequestContext ctx, CancellationToken ct = default);
    Task<GoalRecord> ResumeAsync(string goalId, RequestContext ctx, CancellationToken ct = default);
    Task<GoalRecord> CancelAsync(string goalId, RequestContext ctx, CancellationToken ct = default);
    Task<ProgressEvaluation> EvaluateProgressAsync(string goalId, IReadOnlyList<string> evidenceRefs, IReadOnlyList<string> satisfiedConditions, RequestContext ctx, CancellationToken ct = default);
    Task<GoalRecord> CompleteAsync(string goalId, IReadOnlyList<string> evidenceRefs, IReadOnlyList<string> satisfiedConditions, RequestContext ctx, CancellationToken ct = default);
    Task<GoalRecord> GetAsync(string goalId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ContextSnapshotRecord(
    string SnapshotId,
    string ThreadId,
    string RunId,
    int Sequence,
    long PolicyRevision,
    IReadOnlyList<string> AuthorizedMemoryProjectionIds,
    IReadOnlyList<string> SourceRefs,
    IReadOnlyList<string> Messages,
    int TokenBudget,
    string CompressionState,
    DateTimeOffset CreatedAt);

public sealed record ContextRestoreReceipt(string ReceiptId, string CheckpointId, bool Restored, string State, DateTimeOffset At, string? Reason = null);

public interface IContextService
{
    Task<ContextSnapshotRecord> AssembleAsync(string threadId, string runId, IReadOnlyList<string> messages, IReadOnlyList<string> memoryProjectionIds, IReadOnlyList<string> sourceRefs, int tokenBudget, long policyRevision, RequestContext ctx, CancellationToken ct = default);
    Task<ContextSnapshotRecord> CompressAsync(string snapshotId, IReadOnlyList<string> messages, bool failForTest, RequestContext ctx, CancellationToken ct = default);
    Task<ContextRestoreReceipt> RestoreAsync(string checkpointId, RequestContext ctx, CancellationToken ct = default);
    Task<ContextSnapshotRecord> InspectAsync(string snapshotId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record TaskCheckpointInput(
    string ThreadId,
    string? GoalId,
    string? RunId,
    int Attempt,
    string Objective,
    IReadOnlyList<string> AcceptedDecisions,
    IReadOnlyList<string> Constraints,
    IReadOnlyList<string> OpenQuestions,
    IReadOnlyList<string> SourceRefs,
    IReadOnlyList<string> Approvals,
    IReadOnlyList<string> ConfirmedEffects,
    IReadOnlyList<string> PendingEffects,
    IReadOnlyList<string> UnknownEffects,
    IReadOnlyList<string> MemoryProjectionIds,
    string? RouteSnapshotId,
    string Provenance);

public sealed record TaskCheckpoint(
    string CheckpointId,
    string ThreadId,
    string? GoalId,
    string? RunId,
    int Attempt,
    int Sequence,
    string Objective,
    IReadOnlyList<string> AcceptedDecisions,
    IReadOnlyList<string> Constraints,
    IReadOnlyList<string> OpenQuestions,
    IReadOnlyList<string> SourceRefs,
    IReadOnlyList<string> Approvals,
    IReadOnlyList<string> ConfirmedEffects,
    IReadOnlyList<string> PendingEffects,
    IReadOnlyList<string> UnknownEffects,
    IReadOnlyList<string> MemoryProjectionIds,
    string? RouteSnapshotId,
    string Provenance,
    string IntegrityHash,
    string State,
    DateTimeOffset CapturedAt);

public sealed record CheckpointVerification(bool Valid, string State, string Reason, IReadOnlyList<string> UnmetConditions, IReadOnlyList<string> PendingEffectIds);

public interface IDurableTaskRegister
{
    Task<TaskCheckpoint> CaptureAsync(TaskCheckpointInput input, RequestContext ctx, CancellationToken ct = default);
    Task<CheckpointVerification> VerifyAsync(string checkpointId, RequestContext ctx, CancellationToken ct = default);
    Task<TaskCheckpoint> RestoreAsync(string checkpointId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<TaskCheckpoint>> ListAsync(string threadId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record MemoryTypeDescriptor(string TypeName, string SchemaVersion, IReadOnlyList<string> Fields, IReadOnlyList<string> Aliases, string RetentionPolicy);

public sealed record MemoryRecordInput(
    string TypeName,
    MemoryCompartment Compartment,
    string Content,
    IReadOnlyList<string>? DerivedFrom = null,
    string? ScopeKey = null,
    string? Retention = null,
    string? Provenance = null,
    string? OwnerPrincipalId = null);

public sealed record MemoryRecord(
    string RecordId,
    string TypeName,
    string SchemaVersion,
    MemoryCompartment Compartment,
    Classification Classification,
    string Content,
    IReadOnlyList<string> DerivedFrom,
    string? ScopeKey,
    string? Retention,
    string? Provenance,
    string OwnerPrincipalId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Revision,
    bool Deleted,
    int RevisionCount);

public sealed record MemoryProjection(
    string RecordId,
    string TypeName,
    Classification Classification,
    string Content,
    string? Provenance,
    string Revision,
    DateTimeOffset UpdatedAt);

public sealed record MemorySearchRequest(
    string? Query,
    IReadOnlyList<MemoryCompartment>? Compartments = null,
    int Limit = 20,
    bool IncludeSecret = false,
    string? TypeName = null,
    string? Purpose = null);

public sealed record MemorySearchReceipt(IReadOnlyList<MemoryProjection> Projections, int AdmittedCandidateCount, DateTimeOffset At);

public interface IMemoryService
{
    Task<MemoryTypeDescriptor> RegisterTypeAsync(MemoryTypeDescriptor descriptor, RequestContext ctx, CancellationToken ct = default);
    Task<MemoryRecord> WriteAsync(MemoryRecordInput input, RequestContext ctx, CancellationToken ct = default);
    Task<MemoryProjection> ReadAsync(string recordId, RequestContext ctx, CancellationToken ct = default);
    Task<MemoryRecord> CorrectAsync(string recordId, string expectedRevision, string content, RequestContext ctx, CancellationToken ct = default);
    Task<MemorySearchReceipt> SearchAsync(MemorySearchRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<MemoryRecord> DeleteAsync(string recordId, string expectedRevision, RequestContext ctx, CancellationToken ct = default);
    Task<RevocationReceipt> RevokeAccessAsync(string subjectPrincipalId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<MemoryProjection>> ListAsync(RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<MemoryProjection>> ListOwnedAsync(string typeName, string scopeKey, RequestContext ctx, CancellationToken ct = default)
        => throw new NotSupportedException("This memory service does not support scoped lookups.");
}

public interface IToolHandler
{
    Task<string> InvokeAsync(string argsJson, OperationEnvelope operation, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ToolInvocationReceipt(string CapabilityId, OperationDispatchResult Dispatch, DateTimeOffset At);

public interface IToolRegistry
{
    Task<CapabilityDescriptor> RegisterToolAsync(CapabilityDescriptor descriptor, IToolHandler handler, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<CapabilityDescriptor>> DiscoverAsync(string query, ResourceRef? target, RequestContext ctx, CancellationToken ct = default);
    Task<OperationDispatchResult> InvokeAsync(OperationEnvelope operation, string argsJson, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ManagedWorkloadRequest(
    string OwnerPrincipalId,
    string WorkloadClass,
    string Kind,
    long Units,
    int Priority,
    bool Background,
    Scope Scope);

public sealed record ComputeAdmissionDecision(
    bool Admitted,
    string State,
    string? LeaseId,
    int QueuePosition,
    string Reason,
    string? ErrorCode = null);

public sealed record ComputeLease(
    string LeaseId,
    string OwnerPrincipalId,
    string WorkloadClass,
    string Kind,
    long Units,
    string State,
    DateTimeOffset AdmittedAt,
    DateTimeOffset? ReleasedAt = null,
    string? ReleaseReason = null);

public sealed record ComputeCapacitySnapshot(long TotalUnits, long LeasedUnits, long AvailableUnits, bool ForegroundDemand, DateTimeOffset At);

public interface IComputeService
{
    Task SetCapacityAsync(long totalUnits, RequestContext ctx, CancellationToken ct = default);
    Task SetForegroundDemandAsync(bool active, RequestContext ctx, CancellationToken ct = default);
    Task<ComputeAdmissionDecision> SubmitAsync(ManagedWorkloadRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ComputeLease> LeaseStatusAsync(string leaseId, RequestContext ctx, CancellationToken ct = default);
    Task<ComputeLease> ReleaseAsync(string leaseId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<ComputeCapacitySnapshot> ObserveAsync(RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ComputeLease>> ListLeasesAsync(RequestContext ctx, CancellationToken ct = default);
}

public sealed record EngineQualification(
    string EngineId,
    InferenceRouteKind Kind,
    string ModelKey,
    string AdapterKey,
    string WorkloadClass,
    bool Qualified,
    double Score,
    string EvidenceRef,
    IReadOnlyList<string> Capabilities);

public sealed record RouteRequest(
    string ThreadId,
    string WorkloadClass,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<EngineQualification> EngineCandidates,
    bool AllowFallback,
    bool AllowDense,
    bool ExplicitNoFallback,
    string? FluidAdviceProfileId = null,
    string? PreferredEngineId = null);

public sealed record RouteExclusion(string EngineId, string Reason);

public sealed record RoutePlan(
    string PlanId,
    string ThreadId,
    string WorkloadClass,
    string EngineId,
    InferenceRouteKind Kind,
    string ModelKey,
    string AdapterKey,
    bool FallbackEngaged,
    string? FallbackReason,
    IReadOnlyList<RouteExclusion> Exclusions,
    string? QualificationEvidenceRef,
    string? FluidAdviceProfileId,
    string? FluidAdviceSummary,
    DateTimeOffset PlannedAt,
    string DeterministicPlanKey);

public sealed record FluidIdentity(
    string ModelKey,
    string AdapterKey,
    string TokenizerKey,
    string EngineId,
    string OperatorSet,
    string DriverKey,
    string HardwareKey,
    string ResourcePolicyKey);

public sealed record FluidProfile(
    string ProfileId,
    int Version,
    FluidIdentity Identity,
    string EvidenceRef,
    string EvidenceKind,
    string MeasurementsJson,
    string AdvisorySummary,
    DateTimeOffset RecordedAt,
    bool Invalidated = false);

public interface IFluidProfileService
{
    Task<FluidProfile> DefineAsync(string modelKey, string adapterKey, string tokenizerKey, string engineId, string operatorSet, string driverKey, string hardwareKey, string resourcePolicyKey, string measurementsJson, string advisorySummary, string evidenceKind, string evidenceRef, RequestContext ctx, CancellationToken ct = default);
    Task<FluidProfile> InvalidateAsync(string profileId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<FluidProfile?> ResolveAsync(FluidIdentity identity, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<FluidProfile>> ListAsync(RequestContext ctx, CancellationToken ct = default);
}

public interface IInferenceRoutePlanner
{
    Task<RoutePlan> PlanAsync(RouteRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<RoutePlan> GetAsync(string planId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ModelResidencyObservation(string ModelKey, string EngineId, string Workload, ResidencyState State, string Source, DateTimeOffset ObservedAt);
public sealed record ModelResidencyRecord(string ModelKey, string EngineId, string Workload, ResidencyState State, string Source, DateTimeOffset ObservedAt);
public sealed record AssistantAvailabilityRecord(string AssistantId, bool DurableAvailable, string? Reason, DateTimeOffset At);

public interface IModelResidencyService
{
    Task<ModelResidencyRecord> ReportAsync(ModelResidencyObservation observation, RequestContext ctx, CancellationToken ct = default);
    Task<ModelResidencyRecord> GetAsync(string modelKey, string workload, RequestContext ctx, CancellationToken ct = default);
    Task<bool> IsReadyAsync(string modelKey, string workload, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ModelResidencyRecord>> ListAsync(RequestContext ctx, CancellationToken ct = default);
}

public interface IAssistantAvailabilityService
{
    Task<AssistantAvailabilityRecord> SetAsync(string assistantId, bool durableAvailable, string? reason, RequestContext ctx, CancellationToken ct = default);
    Task<AssistantAvailabilityRecord> GetAsync(string assistantId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ProviderDescriptor(
    string ProviderId,
    string Endpoint,
    string AuthMode,
    IReadOnlyList<string> Models,
    IReadOnlyList<string> Capabilities,
    string QuotaMetadata,
    string CostMetadata,
    string RetentionTerms,
    string DataUseTerms,
    bool LocalOnly,
    bool NoRetention,
    string Health,
    string Owner = "F-INTEL");

public interface IProviderRegistry
{
    Task<ProviderDescriptor> RegisterAsync(ProviderDescriptor descriptor, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ProviderDescriptor>> ListAsync(RequestContext ctx, CancellationToken ct = default);
    Task<ProviderDescriptor?> GetAsync(string providerId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ProviderDescriptor>> EligibleForAsync(bool localOnlyRequired, bool noRetentionRequired, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ComputerTarget(string TargetId, string Kind, string DeviceId, string? AccountId, string? TabId, string Revision);
public sealed record SessionPolicy(string PolicyId, IReadOnlyList<string> AllowedCapabilities, bool AllowRecording, bool AllowFallback);
public sealed record ObservationRequest(string Representations, bool Incremental, long? SinceSequence = null);
public sealed record ObservationFrame(string FrameId, long Sequence, string Representation, string PayloadDigest, DateTimeOffset Freshness, bool Changed, string? FallbackStatus);
public sealed record TypedAction(string ActionId, string Kind, string PayloadDigest, string? ApprovalRef, string TargetRevision, bool RequiresReview);
public sealed record ActionAck(string ActionId, string AckState, long ObservationSequence, string? ReceiptId, string? Reason, DateTimeOffset At);
public sealed record BlitzSessionHandle(
    string SessionId,
    string ThreadId,
    string ParticipantId,
    ComputerTarget Target,
    string EffectiveModelId,
    string LeaseId,
    IReadOnlyList<string> NegotiatedRepresentations,
    string FallbackStatus,
    string? FallbackReason,
    long ObservationSequence,
    bool RecordingEnabled,
    string? RecordingClassification,
    string Revision,
    string State,
    DateTimeOffset OpenedAt);

public interface IBlitzSessionService
{
    Task<BlitzSessionHandle> OpenAsync(
        string threadId,
        string participantId,
        ComputerTarget target,
        SessionPolicy policy,
        string effectiveModelId,
        IReadOnlyList<string> requestedRepresentations,
        IReadOnlyList<string> admittedRepresentations,
        string? fallbackStatus,
        string? fallbackReason,
        RequestContext ctx,
        CancellationToken ct = default);
    Task<ObservationFrame> ObserveAsync(string sessionId, ObservationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ActionAck> ActAsync(string sessionId, TypedAction action, RequestContext ctx, CancellationToken ct = default);
    Task<ActionAck> InterruptAsync(string sessionId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<BlitzSessionHandle> TakeoverAsync(string sessionId, string participantId, RequestContext ctx, CancellationToken ct = default);
    Task<BlitzSessionHandle> CloseAsync(string sessionId, string mode, RequestContext ctx, CancellationToken ct = default);
    Task<BlitzSessionHandle> SetRecordingAsync(string sessionId, bool enabled, string classification, RequestContext ctx, CancellationToken ct = default);
    Task<BlitzSessionHandle> InspectAsync(string sessionId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Frozen references captured by Train before requesting work from the training controller.</summary>
public sealed record TrainingRunPlan(
    string SetupRevision,
    string Reviewer,
    string RewardDefinition,
    string EvaluationPlan,
    string PromotionPolicy,
    string ServingBaseline,
    string? AdapterRevision = null,
    string? BackendEnvironmentRef = null,
    string? BackgroundAdmissionRef = null);

public sealed record TrainingAdmissionRequest(
    string BaseModel,
    string BaseHash,
    string Method,
    string LicenceEvidence,
    bool LicenceEligible,
    string DatasetProvenance,
    IReadOnlyList<string> TrainableModules,
    IReadOnlyList<string> FrozenModules,
    string HyperparametersJson,
    string Runtime,
    TrainingRunPlan? Plan = null);

public sealed record TrainingCheckpoint(string CheckpointId, string TrainingRunId, int Step, string ArtifactHash, string OptimizerState, DateTimeOffset At);

public sealed record EvaluationRequest(
    string TrainingRunId,
    IReadOnlyList<string> HeldOutTasks,
    string BaselineArtifact,
    double BaselineScore,
    double CandidateScore,
    string EvidenceRef,
    bool LossOnly);

public sealed record EvaluationResult(
    string EvaluationId,
    string TrainingRunId,
    bool Passed,
    double CandidateScore,
    double BaselineScore,
    IReadOnlyList<string> HeldOutTasks,
    string EvidenceRef,
    string Method,
    DateTimeOffset At);

public sealed record TrainingRun(
    string TrainingRunId,
    string State,
    string BaseModel,
    string BaseHash,
    string Method,
    string LicenceEvidence,
    string DatasetProvenance,
    IReadOnlyList<string> TrainableModules,
    IReadOnlyList<string> FrozenModules,
    string HyperparametersJson,
    string Runtime,
    IReadOnlyList<TrainingCheckpoint> Checkpoints,
    EvaluationResult? Evaluation,
    bool ServingQualified,
    bool Promoted,
    DateTimeOffset CreatedAt)
{
    public Scope? AdmittedScope { get; init; }
    public TrainingRunPlan? Plan { get; init; }
    public IReadOnlyList<TrainingRunEvent> History { get; init; } = [];
}

public sealed record TrainingRunEvent(string State, DateTimeOffset At, string? Reference = null);

public enum TrainingControllerState { Paused, Blocked, Failed, Cancelled, Resumed }

/// <summary>A controller report for one frozen revision and history position. Recording it starts no work.</summary>
public sealed record TrainingControllerReport(
    string TrainingRunId, string SetupRevision, int ExpectedEventCount, TrainingControllerState State,
    string Reason, string? RetainedCheckpointId, bool ScopeRevalidated = false, bool BackendCompatible = false);

public interface ITrainingService
{
    Task<TrainingRun> RecordControllerStateAsync(TrainingControllerReport report, RequestContext ctx,
        CancellationToken ct = default);
    Task<TrainingRun> AdmitAsync(TrainingAdmissionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<TrainingRun> CheckpointAsync(string trainingRunId, string artifactHash, string optimizerState, RequestContext ctx, CancellationToken ct = default);
    Task<TrainingRun> RunAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default);
    Task<EvaluationResult> EvaluateAsync(EvaluationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<TrainingRun> QualifyServingAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default);
    Task<TrainingRun> PromoteAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default);
    Task<TrainingRun> RollbackAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default);
    Task<TrainingRun> GetAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<TrainingRun>> ListRecentRunsAsync(RequestContext ctx, CancellationToken ct = default);
}

/// <summary>User direction over an agent task: inspect current objective, intervene
/// (pause/resume/redirect/stop), review significant effects before the permission
/// boundary, and keep clear instructions attached across Control changes. Choosing a
/// Control never creates an account grant.</summary>
public sealed record UserDirectionStartRequest(
    string ThreadId,
    string Objective,
    IReadOnlyList<string> Instructions,
    string Control);

public sealed record UserInterventionRequest(string Action, string? Instruction = null);

public sealed record SignificantEffectReviewRequest(
    string EffectId,
    string Description,
    string PermissionBoundary);

public sealed record SignificantEffectReview(
    string EffectId,
    string Description,
    string PermissionBoundary,
    string State,
    string? Decision,
    DateTimeOffset At);

public sealed record UserDirectionState(
    string ThreadId,
    string PrincipalId,
    string Objective,
    IReadOnlyList<string> Instructions,
    string Control,
    string AgentState,
    IReadOnlyList<SignificantEffectReview> PendingReviews,
    string? LastReviewDecision,
    bool CreatedAccountGrant,
    DateTimeOffset At);

public interface IUserDirectionService
{
    Task<UserDirectionState> StartAsync(UserDirectionStartRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<UserDirectionState> InspectAsync(string threadId, RequestContext ctx, CancellationToken ct = default);
    Task<UserDirectionState> ChangeControlAsync(string threadId, string control, RequestContext ctx, CancellationToken ct = default);
    Task<UserDirectionState> InterveneAsync(string threadId, UserInterventionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<UserDirectionState> RequestReviewAsync(string threadId, SignificantEffectReviewRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<UserDirectionState> DecideReviewAsync(string threadId, string effectId, bool approve, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Dulche shared request/agent/tool/model boundary: applications submit
/// scoped work and observe actual runtime state, while Guardian permissions, source
/// permissions and the owning application's action rules govern execution.</summary>
public sealed record DulcheWorkRequest(
    string WorkId,
    string ApplicationId,
    string ThreadId,
    ResourceRef Source,
    string ActionId,
    string Arguments,
    IReadOnlyList<string> RequiredCapabilities,
    string? ToolId = null,
    string? ModelRouteId = null);

public sealed record DulcheWorkState(
    string WorkId,
    string PrincipalId,
    string ApplicationId,
    string ThreadId,
    ResourceRef Source,
    string ActionId,
    string ArgumentsDigest,
    string State,
    string RuntimeState,
    string? ToolId,
    string? ModelRouteId,
    string ModelExecutionState,
    string? ResultSummary,
    string? ErrorCode,
    string? Message,
    DateTimeOffset SubmittedAt,
    DateTimeOffset UpdatedAt);

public interface IDulcheBoundaryService
{
    Task<DulcheWorkState> SubmitAsync(DulcheWorkRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DulcheWorkState> InspectAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<DulcheWorkState> ReportRuntimeAsync(string workId, string state, string? resultSummary, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Shared people and agents: an Assistant keeps persistent identity,
/// configuration and conversations; a Specialist keeps its reusable definition and
/// scoped sources; a temporary delegated agent remains a participant in its parent
/// task. All keep the same resources/grants across Home, Spaces, editors and AI Studio
/// entry points and are never cloned by opening another entry point.</summary>
public sealed record AssistantRegistrationRequest(
    string AssistantId,
    string DisplayName,
    string Configuration,
    IReadOnlyList<ResourceRef> Sources,
    IReadOnlyList<string> Conversations);

public sealed record SpecialistRegistrationRequest(
    string SpecialistId,
    string DisplayName,
    string Definition,
    IReadOnlyList<ResourceRef> Sources);

public sealed record DelegatedAgentRegistrationRequest(
    string DelegatedAgentId,
    string ParentThreadId,
    string DisplayName,
    IReadOnlyList<ResourceRef> Sources);

public sealed record AgentEntryView(
    string EntityId,
    string Kind,
    string OwnerPrincipalId,
    string EntryPoint,
    string DisplayName,
    string Configuration,
    string? Definition,
    IReadOnlyList<ResourceRef> Sources,
    IReadOnlyList<string> Conversations,
    IReadOnlyList<string> GrantIds,
    string? ParentThreadId,
    bool ParentTaskParticipant,
    bool Cloned,
    DateTimeOffset At);

public interface ISharedAgentIdentityService
{
    Task<AgentEntryView> RegisterAssistantAsync(AssistantRegistrationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<AgentEntryView> OpenAssistantAsync(string assistantId, string entryPoint, RequestContext ctx, CancellationToken ct = default);
    Task<AgentEntryView> ConfigureAssistantAsync(string assistantId, string configuration, RequestContext ctx, CancellationToken ct = default);
    Task<AgentEntryView> AttachConversationAsync(string assistantId, string conversationId, RequestContext ctx, CancellationToken ct = default);
    Task<AgentEntryView> RegisterSpecialistAsync(SpecialistRegistrationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<AgentEntryView> OpenSpecialistAsync(string specialistId, string entryPoint, RequestContext ctx, CancellationToken ct = default);
    Task<AgentEntryView> DelegateAgentAsync(DelegatedAgentRegistrationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<AgentEntryView> OpenDelegatedAgentAsync(string delegatedAgentId, string entryPoint, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Manual authoring, local opening, saving and recovery remain usable when
/// optional model, account connection or network services are unavailable. Actions
/// requiring a missing service identify that dependency; unrelated controls and
/// available local work stay usable.</summary>
public sealed record ServiceAvailability(bool ModelAvailable, bool AccountAvailable, bool NetworkAvailable);

public sealed record ManualActionRequest(string Action, string? Content = null);

public sealed record ManualDraft(
    string DraftId,
    string PrincipalId,
    string Content,
    string State,
    DateTimeOffset At);

public sealed record ManualActionDecision(
    bool Available,
    string Action,
    string Outcome,
    string? MissingDependency,
    bool LocalWorkUsable,
    bool UnrelatedControlsUsable,
    IReadOnlyList<string> UnrelatedControls,
    string? Message,
    ManualDraft? Draft = null,
    DateTimeOffset At = default);

public interface IManualLocalCapabilityService
{
    Task<ManualActionDecision> EvaluateAsync(ManualActionRequest request, ServiceAvailability availability, RequestContext ctx, CancellationToken ct = default);
    Task<ManualActionDecision> SaveLocalAsync(string draftId, string content, ServiceAvailability availability, RequestContext ctx, CancellationToken ct = default);
    Task<ManualActionDecision> RecoverAsync(string draftId, ServiceAvailability availability, RequestContext ctx, CancellationToken ct = default);
    Task<ManualDraft?> InspectDraftAsync(string draftId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Task continuation across resume and compaction: objective, accepted
/// decisions, outstanding questions, source references, approvals and confirmed
/// effects are retained. Missing context is retrieved within the same permission
/// scope, and the action log is reconciled before retrying an operation whose
/// result may already exist.</summary>
public sealed record TaskContinuationRequest(
    string TaskId,
    string Objective,
    IReadOnlyList<string> AcceptedDecisions,
    IReadOnlyList<string> OutstandingQuestions,
    IReadOnlyList<ResourceRef> SourceReferences,
    IReadOnlyList<string> ApprovalRefs,
    IReadOnlyList<string> ConfirmedEffects,
    IReadOnlyList<string> ActionLog);

public sealed record TaskContinuationState(
    string TaskId,
    string PrincipalId,
    string Objective,
    IReadOnlyList<string> AcceptedDecisions,
    IReadOnlyList<string> OutstandingQuestions,
    IReadOnlyList<ResourceRef> SourceReferences,
    IReadOnlyList<string> ApprovalRefs,
    IReadOnlyList<string> ConfirmedEffects,
    IReadOnlyList<string> ActionLog,
    string State,
    DateTimeOffset UpdatedAt);

public sealed record ContinuationResumeResult(
    string Outcome,
    TaskContinuationState State,
    IReadOnlyList<ResourceRef> RetrievedSources,
    IReadOnlyList<string> ReconciledOperations,
    IReadOnlyList<string> RetriedOperations,
    IReadOnlyList<string> SkippedConfirmedOperations,
    string? Message = null);

public interface ITaskContinuationService
{
    Task<TaskContinuationState> StartAsync(TaskContinuationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<TaskContinuationState> CompactAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<ContinuationResumeResult> ResumeAsync(string taskId, IReadOnlyList<ResourceRef> contextRefs,
        IReadOnlyList<string> operationIdsToReconcile, RequestContext ctx, CancellationToken ct = default);
    Task<TaskContinuationState> InspectAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Durable work state. Queued, starting, running, waiting for a user
/// decision, waiting for approval, paused, completed, failed and stopped remain
/// distinguishable. The interface view shows the current activity or wait beside
/// the task together with the relevant intervention action. Closing a background
/// run's panel never declares that run stopped.</summary>
public sealed record WorkStateStartRequest(
    string WorkId,
    string TaskId,
    string Title,
    string Activity);

public sealed record WorkStateView(
    string WorkId,
    string TaskId,
    string PrincipalId,
    string Title,
    string State,
    bool PanelOpen,
    string Activity,
    string WaitReason,
    IReadOnlyList<string> InterventionActions,
    DateTimeOffset UpdatedAt);

public interface IWorkStateService
{
    Task<WorkStateView> RegisterAsync(WorkStateStartRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<WorkStateView> TransitionAsync(string workId, string state, string? activity, string? waitReason,
        RequestContext ctx, CancellationToken ct = default);
    Task<WorkStateView> OpenPanelAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<WorkStateView> ClosePanelAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<WorkStateView> InterveneAsync(string workId, string action, RequestContext ctx, CancellationToken ct = default);
    Task<WorkStateView> InspectAsync(string workId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Live trusted time awareness. A native read-only get_current_time
/// tool through the shared production tool registry returns a fresh actual
/// instant with local ISO date/time, UTC offset, weekday, IANA timezone, UTC
/// instant, Unix timestamp and clock/timezone provenance. Every model inference
/// turn (including resumed objectives) receives a fresh injected snapshot;
/// unavailable user/session timezone falls back explicitly rather than assuming
/// the inference server timezone. Elapsed durations use monotonic timing while
/// durable deadlines use explicit wall-clock instants.</summary>
public sealed record TimeSnapshot(
    string LocalIsoDateTime,
    string UtcOffset,
    string Weekday,
    string TimeZoneId,
    string UtcInstant,
    long UnixTimestamp,
    string Provenance,
    string ClockSource,
    bool Fallback,
    string? FallbackReason,
    bool ReadOnly,
    string ToolCapabilityId,
    bool HistoricalMessagesIncluded,
    string ContextOrigin);

public sealed record TimeZonePreference(
    string TimeZoneId,
    string Source,
    string PrincipalId,
    string SessionId,
    string DeviceId,
    string WorkspaceId,
    bool Explicit);

public sealed record TimeRouteDeclaration(
    string RouteId,
    string Kind,
    bool SupportsTimeContext);

public sealed record TimeTurnContext(
    string TurnId,
    string PrincipalId,
    string SessionId,
    string RouteId,
    string RouteKind,
    string? ResumedObjectiveId,
    bool Resumed,
    TimeSnapshot Snapshot,
    bool Injected,
    string ContextOrigin,
    bool HistoricalMessagesIncluded,
    DateTimeOffset InjectedAt);

public sealed record TimeZoneOffsetObservation(
    string TimeZoneId,
    string InstantIso,
    string UtcOffset,
    bool DaylightSavingTime);

public sealed record MonotonicMark(long Ticks, long Frequency, string Source);

public sealed record ElapsedMeasurement(
    long StartTicks,
    long EndTicks,
    long Frequency,
    double ElapsedMilliseconds,
    string ClockSource,
    bool WallClockUsed);

public sealed record DurableDeadline(
    string DeadlineId,
    string PrincipalId,
    DateTimeOffset WallClockInstant,
    string IsoInstant,
    bool ExplicitWallClock,
    DateTimeOffset RecordedAt);

public interface ILiveTimeService
{
    Task<TimeSnapshot> CaptureAsync(RequestContext ctx, CancellationToken ct = default);
    Task<TimeSnapshot> CaptureForToolAsync(OperationEnvelope operation, RequestContext ctx, CancellationToken ct = default);
    Task<TimeZonePreference> SetSessionTimeZoneAsync(string timeZoneId, RequestContext ctx, CancellationToken ct = default);
    Task<TimeZonePreference> SetUserTimeZoneAsync(string timeZoneId, RequestContext ctx, CancellationToken ct = default);
    Task<TimeRouteDeclaration> DeclareRouteAsync(TimeRouteDeclaration route, RequestContext ctx, CancellationToken ct = default);
    Task<TimeTurnContext> InjectTurnContextAsync(string turnId, string routeId, string? resumedObjectiveId, RequestContext ctx, CancellationToken ct = default);
    Task<TimeTurnContext> InspectTurnContextAsync(string turnId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<TimeZoneOffsetObservation>> ObserveOffsetsAsync(string timeZoneId, IReadOnlyList<DateTimeOffset> instants, RequestContext ctx, CancellationToken ct = default);
    MonotonicMark StartMonotonicTimer();
    ElapsedMeasurement MeasureElapsed(MonotonicMark start);
    Task<DurableDeadline> DeclareDeadlineAsync(string deadlineId, DateTimeOffset wallClockInstant, RequestContext ctx, CancellationToken ct = default);
    Task<DurableDeadline> InspectDeadlineAsync(string deadlineId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Training boundary separating memory edits, preference feedback,
/// reflection and trained parameters. Only an Agent/Train run that passed
/// independent evaluation, serving qualification and promotion with a recorded
/// checkpoint artifact can record changed model weights; framework settings,
/// saved feedback items and successful UI actions cannot claim a weight change.</summary>
public sealed record TrainingBoundaryOutcomeInput(
    string OutcomeId,
    string Kind,
    string SubjectId,
    string Description,
    string Source,
    bool ClaimsModelWeightChange = false,
    string? TrainingRunId = null,
    string? ArtifactHash = null);

public sealed record TrainingBoundaryOutcome(
    string OutcomeId,
    string PrincipalId,
    string Kind,
    string SubjectId,
    string Description,
    string Source,
    bool ModelWeightsChanged,
    string WeightChangeAuthority,
    string? TrainingRunId,
    string? ArtifactHash,
    DateTimeOffset RecordedAt);

public interface ITrainingBoundaryService
{
    Task<TrainingBoundaryOutcome> RecordOutcomeAsync(TrainingBoundaryOutcomeInput input, RequestContext ctx, CancellationToken ct = default);
    Task<TrainingBoundaryOutcome> InspectOutcomeAsync(string outcomeId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<TrainingBoundaryOutcome>> ListOutcomesAsync(RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Contextual agent request context and scope. The document pill
/// names the artifact and exposes its captured revision, selection and
/// available access. The selection pill identifies the text range, page,
/// slide, objects, cards or fields. Removing the selection pill broadens
/// only the visible request context to the permitted document without
/// granting source access. Changing pages retains the conversation and draft
/// and shows whether the target remains the earlier selection or was
/// explicitly refreshed. Linked sources keep separate permissions and are
/// identified in the agent's source list.</summary>
public sealed record AgentContextStartRequest(
    string ScopeId,
    string ConversationId,
    string DraftId,
    string DraftContent,
    ResourceRef Document,
    string CapturedRevision,
    string? SelectionKind = null,
    string? SelectionIdentifier = null,
    IReadOnlyList<ResourceRef>? LinkedSources = null);

public sealed record AgentSourceStatus(
    string IdentityKey,
    string Kind,
    string AccessState,
    string PermissionScope);

public sealed record AgentContextView(
    string ScopeId,
    string PrincipalId,
    string ConversationId,
    string DraftId,
    string DraftContent,
    ResourceRef Document,
    string CapturedRevision,
    string DocumentPill,
    string AccessState,
    bool SelectionPresent,
    string? SelectionKind,
    string? SelectionIdentifier,
    string? SelectionPill,
    string PermittedRequestContext,
    IReadOnlyList<AgentSourceStatus> SourceList,
    string? LastPageChange,
    string? PageChangeTargetStatus,
    string? Message,
    DateTimeOffset At);

public interface IAgentContextScopeService
{
    Task<AgentContextView> StartAsync(AgentContextStartRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<AgentContextView> InspectAsync(string scopeId, RequestContext ctx, CancellationToken ct = default);
    Task<AgentContextView> RemoveSelectionAsync(string scopeId, RequestContext ctx, CancellationToken ct = default);
    Task<AgentContextView> ChangePageAsync(string scopeId, string newPage, bool refreshTarget,
        string? refreshedSelectionIdentifier, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Pending questions and action approvals. A pending question is a
/// labelled conversation card and task Questions row; detail shows question,
/// pending badge, choices/answer field and affected work; answers show
/// Received then Applied; changed/withdrawn questions retain entered
/// answers and explain why review is needed; action approval is a separate
/// exact target/effect review; closing either view leaves the decision
/// pending and counts as neither an answer nor a permission.</summary>
public sealed record QuestionRequest(
    string QuestionId,
    string TaskId,
    string ConversationId,
    string Question,
    string AffectedWork,
    IReadOnlyList<string> Choices,
    bool AllowWrittenAnswer = true);

public sealed record QuestionState(
    string QuestionId,
    string PrincipalId,
    string TaskId,
    string ConversationId,
    string Question,
    string AffectedWork,
    IReadOnlyList<string> Choices,
    bool AllowWrittenAnswer,
    string State,
    bool Pending,
    string PendingBadge,
    bool ViewOpen,
    string ConversationCardLabel,
    string TaskListRow,
    string? EnteredAnswer,
    string? AnswerState,
    bool ReceivedVisible,
    bool AppliedVisible,
    string? ReviewExplanation,
    string? ChangeReason,
    bool CountsAsAnswer,
    DateTimeOffset At);

public sealed record ActionApprovalRequest(
    string ApprovalId,
    string TaskId,
    string ExactTarget,
    string ProposedEffect);

public sealed record ActionApprovalState(
    string ApprovalId,
    string PrincipalId,
    string TaskId,
    string ExactTarget,
    string ProposedEffect,
    string State,
    bool DecisionPending,
    bool ViewOpen,
    bool CountsAsPermission,
    bool CountsAsAnswer,
    string? Message,
    DateTimeOffset At);

public interface IQuestionApprovalService
{
    Task<QuestionState> RaiseQuestionAsync(QuestionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<QuestionState> InspectQuestionAsync(string questionId, RequestContext ctx, CancellationToken ct = default);
    Task<QuestionState> OpenQuestionViewAsync(string questionId, RequestContext ctx, CancellationToken ct = default);
    Task<QuestionState> CloseQuestionViewAsync(string questionId, RequestContext ctx, CancellationToken ct = default);
    Task<QuestionState> SubmitChoiceAsync(string questionId, string choice, RequestContext ctx, CancellationToken ct = default);
    Task<QuestionState> SubmitWrittenAnswerAsync(string questionId, string answer, RequestContext ctx, CancellationToken ct = default);
    Task<QuestionState> ApplyAnswerAsync(string questionId, RequestContext ctx, CancellationToken ct = default);
    Task<QuestionState> ChangeQuestionAsync(string questionId, string newQuestion, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<QuestionState> WithdrawQuestionAsync(string questionId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<ActionApprovalState> RequestActionApprovalAsync(ActionApprovalRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ActionApprovalState> InspectActionApprovalAsync(string approvalId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionApprovalState> OpenActionApprovalViewAsync(string approvalId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionApprovalState> CloseActionApprovalViewAsync(string approvalId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionApprovalState> DecideActionApprovalAsync(string approvalId, bool approved, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Continuing available Plan work. Each Plan step is its own row
/// with order, title, state badge and dependencies. A waiting state stays
/// labelled on its row; independent available work keeps its own action
/// rather than inheriting a task-wide waiting appearance; waiting steps
/// retain question/approval/dependency/unavailable-resource reasons while
/// authorised independent work proceeds under active Controls. Answering a
/// question updates future work without replaying completed steps. When all
/// unfinished work is waiting the task header shows the actual reason. Under
/// Goal, ending an incomplete task as blocked requires the separate
/// review-agent decision.</summary>
public sealed record PlanStepInput(
    string StepId,
    int Order,
    string Title,
    string State,
    IReadOnlyList<string> Dependencies,
    string? WaitingReason = null,
    string? QuestionId = null,
    string? ApprovalId = null,
    string? ResourceId = null,
    bool Authorised = true);

public sealed record PlanRequest(
    string TaskId,
    string Control,
    IReadOnlyList<PlanStepInput> Steps);

public sealed record PlanStepRow(
    string StepId,
    int Order,
    string Title,
    string StateBadge,
    IReadOnlyList<string> Dependencies,
    string? WaitingReason,
    string? WaitingOn,
    bool ActionAvailable,
    string? Detail);

public sealed record PlanView(
    string TaskId,
    string PrincipalId,
    string Control,
    string HeaderState,
    string? HeaderReason,
    bool AllWaiting,
    IReadOnlyList<PlanStepRow> Rows,
    IReadOnlyList<string> CompletedSteps,
    IReadOnlyList<string> WaitingReasons,
    string? BlockedReason,
    string? BlockedReviewerAgentId,
    bool? BlockedApproved,
    bool EndedAsBlocked,
    DateTimeOffset At);

public sealed record PlanUpdateResult(
    string TaskId,
    IReadOnlyList<string> UpdatedStepIds,
    IReadOnlyList<string> CompletedStepIdsPreserved,
    bool ReplayedCompletedSteps,
    PlanView Plan,
    string Message,
    DateTimeOffset At);

public sealed record BlockedEndReview(
    string TaskId,
    string State,
    string Reason,
    bool RequiresSeparateReviewAgentDecision,
    bool EndedAsBlocked,
    bool RequiresGoalControl,
    string? ReviewerAgentId,
    bool? Approved,
    string? Message,
    DateTimeOffset At);

public interface IPlanContinuationService
{
    Task<PlanView> CreateAsync(PlanRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<PlanView> InspectAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<PlanUpdateResult> ResolveQuestionAsync(string taskId, string questionId, RequestContext ctx, CancellationToken ct = default);
    Task<PlanUpdateResult> CompleteStepAsync(string taskId, string stepId, RequestContext ctx, CancellationToken ct = default);
    Task<BlockedEndReview> RequestBlockedEndAsync(string taskId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<BlockedEndReview> DecideBlockedEndAsync(string taskId, string reviewerAgentId, bool approve, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Inspecting and controlling task work. A blocked, failed or
/// recovering task opens with its reason, last reliable checkpoint and
/// unfinished work visible. A Goal stopped for a genuine blocker includes
/// the separate agent's review. Pause/Stop/Resume act on the selected task
/// and identify affected child work or recurring checks. Connection, model
/// route and permission changes identify affected work and update effective
/// configuration; revoked access is no longer available through an
/// already-open worker.</summary>
public sealed record OpenWorkerBindingRequest(
    string WorkerId,
    string ConnectionConfig,
    string ModelRoute,
    IReadOnlyList<string> Permissions);

public sealed record WorkerEffectiveState(
    string WorkerId,
    string ConnectionConfig,
    string ModelRoute,
    IReadOnlyList<string> Permissions,
    bool RevokedAccessAvailable);

public sealed record WorkTaskOpenRequest(
    string TaskId,
    string State,
    string Reason,
    string? CheckpointId,
    string? CheckpointRevision,
    string? CheckpointSummary,
    DateTimeOffset? CheckpointAt,
    IReadOnlyList<string> UnfinishedWork,
    IReadOnlyList<string>? ChildWork = null,
    IReadOnlyList<string>? RecurringChecks = null,
    IReadOnlyList<OpenWorkerBindingRequest>? OpenWorkers = null,
    string Control = "Goal");

public sealed record TaskAgentReviewView(
    string ReviewId,
    string? ReviewerAgentId,
    bool? ConfirmsGenuineBlocker,
    string? Summary,
    string State,
    DateTimeOffset At);

public sealed record TaskWorkInspectView(
    string TaskId,
    string PrincipalId,
    string State,
    string Reason,
    string Control,
    bool ShowsInspectionDetails,
    string? VisibleReason,
    string? LastReliableCheckpoint,
    string? CheckpointRevision,
    string? CheckpointSummary,
    DateTimeOffset? CheckpointAt,
    bool UnfinishedWorkVisible,
    IReadOnlyList<string> UnfinishedWork,
    IReadOnlyList<string> ChildWork,
    IReadOnlyList<string> RecurringChecks,
    bool RequiresSeparateAgentReview,
    TaskAgentReviewView? SeparateAgentReview,
    string EffectiveConnectionConfig,
    string EffectiveModelRoute,
    IReadOnlyList<string> EffectivePermissions,
    IReadOnlyList<string> RevokedPermissions,
    IReadOnlyList<WorkerEffectiveState> OpenWorkers,
    bool RevokedAccessAvailableToOpenWorker,
    string? Message,
    DateTimeOffset At);

public sealed record WorkControlResult(
    string TaskId,
    string Action,
    string Outcome,
    string TaskState,
    IReadOnlyList<string> AffectedChildWork,
    IReadOnlyList<string> AffectedRecurringChecks,
    string Message,
    DateTimeOffset At);

public sealed record WorkConfigChangeRequest(
    string ChangeId,
    string? ConnectionConfig = null,
    string? ModelRoute = null,
    IReadOnlyList<string>? Permissions = null,
    IReadOnlyList<string>? RevokedPermissions = null);

public sealed record WorkConfigChangeResult(
    string TaskId,
    string ChangeId,
    IReadOnlyList<string> AffectedWork,
    bool ConfigurationUpdated,
    string EffectiveConnectionConfig,
    string EffectiveModelRoute,
    IReadOnlyList<string> EffectivePermissions,
    IReadOnlyList<string> RevokedPermissions,
    IReadOnlyList<WorkerEffectiveState> OpenWorkers,
    bool RevokedAccessStillAvailableToOpenWorker,
    TaskWorkInspectView Task,
    string Message,
    DateTimeOffset At);

public sealed record TaskAgentReviewResult(
    string TaskId,
    TaskAgentReviewView Review,
    TaskWorkInspectView Task,
    string Message,
    DateTimeOffset At);

public interface ITaskWorkControlService
{
    Task<TaskWorkInspectView> OpenAsync(WorkTaskOpenRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<TaskWorkInspectView> InspectAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<WorkControlResult> PauseAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<WorkControlResult> StopAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<WorkControlResult> ResumeAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<WorkConfigChangeResult> ChangeConfigurationAsync(string taskId, WorkConfigChangeRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<TaskAgentReviewResult> RecordAgentReviewAsync(string taskId, string reviewerAgentId, bool confirmsGenuineBlocker, string summary, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Assumption review action row. The card places check-marked
/// Confirm displayed revision beside pencil-marked Correct, followed by
/// quieter X-marked Dismiss review and history-marked History &amp;
/// provenance. Confirm is disabled once the displayed proposition is
/// confirmed and bound to the exact displayed proposition, scope and
/// revision. Correct replaces the action row with an inset editor limited
/// to authorised scopes; saving retains the old proposition, records a new
/// revision and marks affected future work for review; failed saves or
/// stale conflicts keep editor text/scope intact with a visible
/// explanation; Cancel leaves the saved proposition unchanged. Dismiss
/// review changes only review state and never confirms the proposition.
/// None of these actions grants source access or external-effect
/// permission.</summary>
public sealed record AssumptionCreateRequest(
    string AssumptionId,
    string TaskId,
    string ConversationId,
    string Proposition,
    string Scope,
    string SourceRevision,
    IReadOnlyList<string> AuthorisedScopes,
    IReadOnlyList<string> AffectedFutureWork,
    IReadOnlyList<string>? CompletedOutputs = null,
    IReadOnlyList<string>? EarlierReceipts = null,
    IReadOnlyList<string>? UnrelatedWork = null,
    bool CompactionCandidate = false,
    string? Consequence = null,
    string? Reversibility = null,
    string Support = "supported",
    string Priority = "normal",
    string? ProjectId = null,
    string? RecordedBy = null,
    string? ContextRevision = null,
    bool SourceAvailable = true,
    string? SourceUnavailableState = null,
    string? SourceUnavailableReason = null,
    string? SourceText = null,
    string? EvidenceExplanation = null,
    string? SourceExplanation = null,
    IReadOnlyList<string>? EvidenceReferences = null,
    IReadOnlyList<AffectedStepDeclaration>? AffectedStepDeclarations = null,
    string BankSupport = "Tentative");

public sealed record AffectedStepDeclaration(
    string StepId,
    string State,
    IReadOnlyList<string>? Outputs = null,
    IReadOnlyList<string>? Evidence = null);

public sealed record AssumptionBadgeView(
    string Kind,
    string Label);

public sealed record AssumptionDetailRow(
    string Label,
    string Value);

public sealed record AffectedStepCard(
    string StepId,
    string State,
    IReadOnlyList<string> Outputs,
    IReadOnlyList<string> Evidence);

public sealed record AssumptionSourceDrawer(
    string AssumptionId,
    bool DrawerOpen,
    string Title,
    string Icon,
    bool SourceAvailable,
    string SourceState,
    string? SourceRevision,
    string? ContextRevision,
    string? Explanation,
    string? SourceText,
    bool ReconstructedSourceText,
    bool GrantsSourceAccess,
    bool GrantsExternalEffectPermission,
    DateTimeOffset At);

public sealed record DependentWorkDrawer(
    string AssumptionId,
    bool DrawerOpen,
    string Icon,
    string TaskId,
    string PlanId,
    IReadOnlyList<AffectedStepCard> StepCards,
    IReadOnlyList<AssumptionActionView> Actions,
    bool GrantsSourceAccess,
    bool GrantsExternalEffectPermission,
    DateTimeOffset At);

public sealed record AssumptionPlanView(
    string AssumptionId,
    bool Opened,
    string TaskId,
    string PlanId,
    IReadOnlyList<AffectedStepCard> StepCards,
    bool GrantsSourceAccess,
    bool GrantsExternalEffectPermission,
    string Message,
    DateTimeOffset At);

public sealed record RetainedOutputInspection(
    string AssumptionId,
    string OutputId,
    bool Retained,
    string StatusLabel,
    bool GrantsSourceAccess,
    bool GrantsExternalEffectPermission,
    string Message,
    DateTimeOffset At);

public sealed record AssumptionRevisionBlock(
    string Proposition,
    string Revision,
    string Support,
    string Priority,
    string Scope,
    string ReviewState,
    string RecordedBy,
    DateTimeOffset RecordedAt,
    bool Current);

public sealed record AssumptionHistoryDrawer(
    string AssumptionId,
    bool DrawerOpen,
    string Title,
    string Icon,
    string CurrentProposition,
    string CurrentRevision,
    IReadOnlyList<AssumptionRevisionBlock> Blocks,
    DateTimeOffset At);

/// <summary>Assumptions Bank placement and filters. The Bank uses the
/// task-record workspace with the narrow Space rail at the far left and the
/// shared Space navigation sidebar showing the Agent name with an outlined
/// monitor and clicking pointer, selected task title/TaskID and Goal &amp; Plan,
/// Action Log, Assumptions (selected), Outputs and Compaction. The main area
/// places the current task scope above the Assumptions Bank heading with a
/// book-marked Knowledge workspace action at the upper right. First-row
/// Search, Scope, Support and Review filters are followed by an initially
/// expanded More filters disclosure (Review priority, Project / conversation,
/// Affected work, Time) and X-marked Clear filters. A matching-record count
/// sits above the cards; filtering changes inspected records without editing
/// assumptions; empty results show No assumptions match with adjust/clear
/// guidance; narrow layouts keep the same labelled controls in a single
/// column. Counts and snippets remain within the principal's authorised
/// scope.</summary>
public sealed record AssumptionBankOpenRequest(
    string TaskId,
    string? TaskTitle = null,
    string? AgentName = null,
    string? TaskScope = null,
    string? Search = null,
    string? Scope = null,
    string Support = "All",
    string Review = "All",
    string? ReviewPriority = null,
    string? ProjectConversation = null,
    string? AffectedWork = null,
    string? Time = null,
    bool MoreFiltersExpanded = true,
    bool NarrowLayout = false,
    bool ClearFilters = false);

public sealed record AssumptionBankOption(
    string Value,
    string Label);

public sealed record AssumptionBankFilter(
    string FilterId,
    string Label,
    string Kind,
    string? Placeholder,
    IReadOnlyList<AssumptionBankOption> Options,
    string SelectedValue);

public sealed record AssumptionBankDisclosure(
    string DisclosureId,
    string Label,
    bool InitiallyExpanded,
    bool Expanded,
    IReadOnlyList<AssumptionBankFilter> Filters,
    AssumptionActionView ClearFiltersAction,
    bool ClearFiltersEnabled);

public sealed record AssumptionBankSpaceRail(
    string Position,
    string Appearance,
    string Width,
    bool Narrow);

public sealed record AssumptionBankNavigationRow(
    string RowId,
    string Label,
    string Icon,
    bool Selected);

public sealed record AssumptionBankSidebar(
    string Position,
    string Appearance,
    bool UsesSharedSpaceNavigation,
    string AgentName,
    string AgentIcon,
    string SelectedTaskTitle,
    string TaskId,
    string TaskIdTextSize,
    IReadOnlyList<AssumptionBankNavigationRow> Rows,
    string SelectedRowId);

public sealed record AssumptionBankCardView(
    string AssumptionId,
    string Heading,
    string Snippet,
    string Scope,
    string Support,
    string Review,
    string Priority);

public sealed record AssumptionBankMain(
    string TaskScope,
    string TaskScopePosition,
    string Heading,
    AssumptionActionView KnowledgeWorkspaceAction,
    string KnowledgeWorkspaceActionPosition,
    IReadOnlyList<AssumptionBankFilter> FirstFilterRow,
    AssumptionBankDisclosure MoreFilters,
    int MatchingRecordCount,
    string MatchingRecordCountLabel,
    IReadOnlyList<AssumptionBankCardView> Cards,
    bool Empty,
    string? EmptyStateTitle,
    string? EmptyStateGuidance,
    AssumptionActionView? EmptyStateClearFiltersAction);

public sealed record AssumptionBankView(
    string Workspace,
    bool UsesTaskRecordWorkspace,
    AssumptionBankSpaceRail SpaceRail,
    AssumptionBankSidebar Sidebar,
    AssumptionBankMain Main,
    string FilterLayout,
    string LayoutMode,
    bool FilteringEditedAssumptions,
    DateTimeOffset At);

public interface IAssumptionBankService
{
    Task<AssumptionBankView> OpenAsync(AssumptionBankOpenRequest request, RequestContext ctx, CancellationToken ct = default);
}

public sealed record AssumptionActionView(
    string ActionId,
    string Label,
    string Icon,
    bool Enabled,
    bool Quieter);

public sealed record AssumptionView(
    string AssumptionId,
    string PrincipalId,
    string TaskId,
    string ConversationId,
    string Proposition,
    string Revision,
    string Scope,
    string SourceRevision,
    string ReviewState,
    bool Confirmed,
    string? ConfirmedProposition,
    string? ConfirmedScope,
    string? ConfirmedRevision,
    bool ActionRowVisible,
    IReadOnlyList<AssumptionActionView> ActionRow,
    bool CorrectionEditorVisible,
    string CorrectedInterpretationText,
    string CorrectionScope,
    IReadOnlyList<string> AuthorisedScopes,
    string ScopeExplanation,
    string? CorrectionStatusExplanation,
    string? LastCorrectionOutcome,
    IReadOnlyList<string> PropositionHistory,
    IReadOnlyList<string> AffectedFutureWorkForReview,
    bool GrantsSourceAccess,
    bool GrantsExternalEffectPermission,
    string? Message,
    DateTimeOffset At,
    string? CorrectionId = null,
    string CorrectionState = "none",
    string CorrectionStateLabel = "None",
    bool CorrectionCalloutVisible = false,
    string? CorrectionCalloutPlacement = null,
    string? CorrectionCalloutExplanation = null,
    bool ReviewAffectedWorkActionVisible = false,
    string? ReviewAffectedWorkActionLabel = null,
    string? ReviewAffectedWorkIcon = null,
    bool PendingApplicationButtonVisible = false,
    bool CorrectionApplied = false,
    bool DrawerOpen = false,
    string? PreviousProposition = null,
    string? PreviousRevision = null,
    string? PendingDraftRevision = null,
    IReadOnlyList<string>? AdoptedPlanReferences = null,
    IReadOnlyList<string>? CompletedOutputs = null,
    IReadOnlyList<string>? EarlierReceipts = null,
    IReadOnlyList<string>? UnrelatedWork = null,
    bool CompactionCandidateHeld = false,
    string? CompactionHeldReason = null,
    string? AttributableActionId = null,
    string CardLayout = "stacked-rounded-cards",
    string? CardHeading = null,
    string? IdentityLine = null,
    string? SourceRevisionLine = null,
    IReadOnlyList<AssumptionBadgeView>? Badges = null,
    string? SupportBadge = null,
    string? ReviewBadge = null,
    string? PriorityBadge = null,
    IReadOnlyList<AssumptionDetailRow>? DetailRows = null,
    string LowerLayout = "two-columns",
    string LeftColumnTitle = "Consequence and reversibility",
    string? ConsequenceColumnTitle = null,
    string? Consequence = null,
    string? Reversibility = null,
    string RightColumnTitle = "Evidence & affected work",
    string? EvidenceExplanation = null,
    string? SourceActionId = null,
    string? SourceActionLabel = null,
    string? SourceActionIcon = null,
    bool SourceAvailable = true,
    string? EvidenceUnavailableReason = null,
    string? DependentWorkActionId = null,
    string? DependentWorkActionLabel = null,
    string? DependentWorkActionIcon = null);

public sealed record CorrectionApplyDrawer(
    string AssumptionId,
    bool DrawerOpen,
    string Title,
    string PanelLocation,
    string CorrectionId,
    string Revision,
    string State,
    string Scope,
    string EarlierInterpretation,
    string EarlierRevision,
    string CurrentCorrection,
    string CurrentRevision,
    IReadOnlyList<string> AffectedFutureWork,
    IReadOnlyList<string> DependentStepStates,
    string PendingDraftChangeExplanation,
    IReadOnlyList<AssumptionActionView> Actions,
    bool PendingApplicationButtonVisible,
    bool LeaveReceivedButtonVisible,
    string? HeldCompactionReason,
    DateTimeOffset At);

public sealed record CorrectionApplyResult(
    string AssumptionId,
    string Outcome,
    bool Applied,
    string DraftRevision,
    IReadOnlyList<string> AdoptedPlanReferences,
    string? AttributableActionId,
    bool CompletedOutputsPreserved,
    bool EarlierReceiptsPreserved,
    bool UnrelatedWorkCancelled,
    bool CompactionCandidateHeld,
    string? HeldReason,
    AssumptionView Assumption,
    string Message,
    DateTimeOffset At);

public sealed record CorrectionSaveRequest(
    string CorrectedInterpretation,
    string Scope,
    string ExpectedRevision,
    string? SimulatedFailure = null);

public sealed record CorrectionSaveResult(
    string AssumptionId,
    string Outcome,
    bool Saved,
    bool EditorVisible,
    string EditorInterpretation,
    string EditorScope,
    string? StatusExplanation,
    string SavedProposition,
    string SavedRevision,
    string SavedScope,
    IReadOnlyList<string> PropositionHistory,
    IReadOnlyList<string> AffectedFutureWorkForReview,
    AssumptionView Assumption,
    string Message,
    DateTimeOffset At);

public interface IAssumptionReviewService
{
    Task<AssumptionView> CreateAsync(AssumptionCreateRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionView> InspectAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionView> ConfirmAsync(string assumptionId, string displayedProposition, string displayedScope,
        string displayedRevision, RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionView> DismissReviewAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionView> OpenCorrectionAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
    Task<CorrectionSaveResult> SaveCorrectionAsync(string assumptionId, CorrectionSaveRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionView> CancelCorrectionAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
    Task<CorrectionApplyDrawer> OpenApplyCorrectionDrawerAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
    Task<CorrectionApplyResult> ApplyToPendingDraftAsync(string assumptionId, string expectedDraftRevision,
        RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionView> LeaveReceivedAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionSourceDrawer> OpenSourceContextAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionView> RevokeSourceAsync(string assumptionId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<DependentWorkDrawer> OpenDependentWorkDrawerAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionPlanView> OpenDependentPlanAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
    Task<RetainedOutputInspection> InspectRetainedOutputAsync(string assumptionId, string outputId, RequestContext ctx, CancellationToken ct = default);
    Task<AssumptionHistoryDrawer> OpenHistoryProvenanceAsync(string assumptionId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Haven and browser contextual-agent context. Haven's entry opens the
/// shared composer with explicit rounded context pills for the selected tab,
/// Group, workspace or artifact; each pill puts its item-type icon before its
/// title and keeps removal distinct from opening details. The composer retains
/// the plus, Aa, emoji, permission-level control and action-stack arrangement
/// used in Spaces; target pills indicate the browser content being addressed
/// and identify the actual item rather than title alone. Opening a pill reveals
/// captured source and available scope. Reading a page, controlling the current
/// tab and operating selected tabs remain separate choices. Navigation that
/// invalidates a target marks it stale and requests a fresh target while
/// preserving the user's instruction. Uses the single unified composer and
/// contextual option filtering.</summary>
public sealed record HavenContextTargetInput(
    string Kind,
    string ItemId,
    string Title,
    ResourceRef? Resource = null,
    string? CapturedRevision = null,
    string? CapturedSource = null);

public sealed record HavenBrowserContextStartRequest(
    string ContextId,
    string ConversationId,
    string DraftId,
    string DraftInstruction,
    IReadOnlyList<HavenContextTargetInput> Targets,
    string PermissionLevel = "ask",
    bool ReadPage = true,
    bool ControlCurrentTab = false,
    bool OperateSelectedTabs = false,
    string Entry = "haven-contextual-agent");

public sealed record HavenComposerControl(
    string ControlId,
    string Label,
    string Kind,
    string Placement);

public sealed record HavenBrowserOperationChoice(
    string ChoiceId,
    string Label,
    bool Selected,
    string Description);

public sealed record HavenBrowserContextCandidate(
    string Kind,
    string ItemId,
    string Title);

public sealed record HavenBrowserContextPill(
    string PillId,
    string Kind,
    string ItemId,
    string Title,
    string Icon,
    bool IconBeforeTitle,
    bool Rounded,
    string ItemIdentity,
    AssumptionActionView RemoveAction,
    AssumptionActionView OpenDetailsAction,
    bool RemovalDistinctFromDetails,
    bool Stale,
    bool NeedsFreshTarget,
    string? StaleExplanation,
    string CapturedRevision,
    string? CapturedSource,
    string AvailableScope,
    string ScopeState,
    bool GrantsSourceAccess,
    DateTimeOffset At);

public sealed record HavenContextTargetDetails(
    string ContextId,
    string PillId,
    string Kind,
    string ItemId,
    string Title,
    string? CapturedSource,
    string CapturedRevision,
    string AvailableScope,
    string ScopeState,
    bool GrantsSourceAccess,
    bool Stale,
    bool NeedsFreshTarget,
    string? StaleExplanation,
    IReadOnlyList<string> PermittedOperations,
    DateTimeOffset At);

public sealed record HavenBrowserContextView(
    string ContextId,
    string PrincipalId,
    string ConversationId,
    string DraftId,
    string DraftInstruction,
    string Entry,
    string ComposerImplementation,
    string ComposerArrangement,
    IReadOnlyList<HavenComposerControl> ComposerControls,
    string PermissionLevel,
    string ContextualOptionFiltering,
    IReadOnlyList<HavenBrowserContextPill> Pills,
    IReadOnlyList<HavenBrowserOperationChoice> OperationChoices,
    bool ReadPage,
    bool ControlCurrentTab,
    bool OperateSelectedTabs,
    bool FreshTargetRequested,
    bool InstructionPreserved,
    string? StaleMessage,
    string? Message,
    DateTimeOffset At);

public interface IHavenBrowserContextService
{
    Task<HavenBrowserContextView> StartAsync(HavenBrowserContextStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<HavenBrowserContextView> InspectAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default);
    Task<IReadOnlyList<HavenBrowserContextCandidate>> FilterContextOptionsAsync(string contextId,
        IReadOnlyList<HavenBrowserContextCandidate> candidates, string? query, RequestContext ctx,
        CancellationToken ct = default);
    Task<HavenContextTargetDetails> OpenTargetDetailsAsync(string contextId, string pillId,
        RequestContext ctx, CancellationToken ct = default);
    Task<HavenBrowserContextView> RemoveTargetAsync(string contextId, string pillId,
        RequestContext ctx, CancellationToken ct = default);
    Task<HavenBrowserContextView> SelectOperationsAsync(string contextId, bool readPage,
        bool controlCurrentTab, bool operateSelectedTabs, RequestContext ctx, CancellationToken ct = default);
    Task<HavenBrowserContextView> InvalidateTargetAsync(string contextId, string pillId, string reason,
        RequestContext ctx, CancellationToken ct = default);
    Task<HavenBrowserContextView> RefreshTargetAsync(string contextId, string pillId,
        HavenContextTargetInput replacement, RequestContext ctx, CancellationToken ct = default);
    Task<HavenBrowserContextView> AddTargetAsync(string contextId, HavenContextTargetInput target,
        RequestContext ctx, CancellationToken ct = default);
    Task<HavenBrowserContextView> UpdateDraftInstructionAsync(string contextId, string draftInstruction,
        RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Freefall donor identity and canonical Blitz command bridge. Freefall
/// remains the upstream donor name in licence/provenance only; Blitz is the
/// platform integration name and every computer interaction goes through a
/// canonical Blitz session/MIP typed operation.</summary>
public sealed record FreefallDonorIdentity(
    string Name,
    string Project,
    string Repository,
    string Commit,
    string License,
    string SourcePath,
    string ArchiveSha256,
    int FileCount,
    string ContentDigest);

public sealed record FreefallBlitzTranslation(
    string CommandLine,
    string Kind,
    string PayloadDigest,
    bool IsComplete,
    bool RequiresReview,
    string Capability,
    string Message);

public interface IFreefallBlitzAdapter
{
    FreefallDonorIdentity Donor { get; }
    Task<FreefallBlitzTranslation> TranslateAsync(string commandLine, string expectedRevision,
        RequestContext ctx, CancellationToken ct = default);
    Task<ActionAck> ExecuteAsync(string sessionId, string commandLine, string? approvalRef,
        RequestContext ctx, CancellationToken ct = default);
}
