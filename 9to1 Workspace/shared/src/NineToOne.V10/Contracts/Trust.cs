namespace NineToOne.V10.Contracts;

public sealed record Principal(
    string PrincipalId,
    PrincipalKind Kind,
    string DisplayName,
    string Status,
    DateTimeOffset CreatedAt,
    string? RecoveryContactRef = null);

public sealed record PrincipalRegistration(
    string PrincipalId,
    PrincipalKind Kind,
    string DisplayName,
    string Password,
    string? RecoveryContactRef = null);

public sealed record PrincipalRegistrationReceipt(Principal Principal, string RecoveryCode);

public sealed record Session(
    string SessionId,
    string PrincipalId,
    string Authenticator,
    string? DeviceId,
    DateTimeOffset IssuedAt,
    DateTimeOffset? ExpiresAt,
    string AssuranceLevel,
    Scope Scope,
    string MfaState,
    DateTimeOffset? RevokedAt = null)
{
    public bool IsActive(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);
}

public sealed record AuthenticationRequest(
    string PrincipalId,
    string Authenticator,
    string Proof,
    string? DeviceId = null,
    string? WorkspaceId = null,
    DateTimeOffset? RequestedExpiry = null);

public sealed record AuthResult(
    bool Authenticated,
    Session? Session,
    string? Reason,
    ErrorEnvelope? Error = null);

public sealed record IdentityBindingReceipt(string ReceiptId, string PrincipalId, string DeviceId, DateTimeOffset At, bool Bound);

public sealed record RecoveryRequest(string PrincipalId, string RecoveryContactRef, string Reason);
public sealed record RecoveryChallenge(string ChallengeId, string PrincipalId, DateTimeOffset ExpiresAt, string Delivery);
public sealed record RecoveryCompletion(string ChallengeId, string RecoveryCode, string NewPassword);
public sealed record RecoveryReceipt(string ReceiptId, string PrincipalId, bool Recovered, int RevokedSessions, DateTimeOffset At, string? Reason = null);

public sealed record GrantConstraints(
    DateTimeOffset? ExpiresAt = null,
    int? MaxUses = null,
    string? DeviceId = null,
    string? ThreadId = null,
    string? Purpose = null,
    int? RateLimitPerMinute = null);

public sealed record GrantInput(
    string PrincipalId,
    string CapabilityPattern,
    string ResourcePattern,
    IReadOnlyList<string> Scopes,
    GrantConstraints? Constraints = null);

public sealed record Grant(
    string GrantId,
    string PrincipalId,
    string CapabilityPattern,
    string ResourcePattern,
    IReadOnlyList<string> Scopes,
    GrantConstraints Constraints,
    PrincipalRef IssuedBy,
    DateTimeOffset IssuedAt,
    DateTimeOffset? RevokedAt = null,
    string? Reason = null,
    GrantState State = GrantState.Effective,
    int Uses = 0);

public sealed record PolicyLayer(
    string Layer,
    IReadOnlyList<string> AllowedScopes,
    bool Deny = false,
    IReadOnlyList<string>? DeniedCapabilities = null);

public sealed record AuthorizationRequest(
    PrincipalRef Actor,
    string? SessionId,
    string CapabilityId,
    string CapabilityVersion,
    ResourceRef Target,
    Scope Scope,
    IReadOnlyList<string> RequiredScopes,
    EffectClass EffectClass,
    string? ParametersHash = null,
    string? ApprovalRef = null,
    string? Purpose = null,
    RiskClass Risk = RiskClass.Medium,
    string? ExpectedRevision = null);

public sealed record PolicyDecision(
    string DecisionId,
    PolicyDecisionKind Kind,
    string ReasonCode,
    IReadOnlyList<string> Obligations,
    DateTimeOffset EvaluatedAt,
    long PolicyRevision,
    DateTimeOffset? ExpiresAt = null);

public sealed record PermissionSnapshot(
    string PrincipalId,
    string CapabilityId,
    ResourceRef Target,
    bool Allowed,
    IReadOnlyList<string> EffectiveScopes,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> AppliedGrantIds);

public sealed record ApprovalInput(
    PrincipalRef Caller,
    string CapabilityId,
    string CapabilityVersion,
    IReadOnlyList<ResourceRef> Targets,
    IReadOnlyList<string> ExpectedRevisions,
    Scope Scope,
    string Consequence,
    ApprovalRisk Risk,
    string ExactParametersHash,
    DateTimeOffset? ExpiresAt = null,
    bool SingleUse = true);

public sealed record ApprovalRequest(
    string ApprovalId,
    PrincipalRef Caller,
    CapabilityRef Action,
    IReadOnlyList<ResourceRef> Targets,
    IReadOnlyList<string> ExpectedRevisions,
    Scope Scope,
    string Consequence,
    ApprovalRisk Risk,
    string ExactParametersHash,
    DateTimeOffset ExpiresAt,
    ApprovalState State,
    PrincipalRef? DecidedBy = null,
    DateTimeOffset? DecidedAt = null,
    IReadOnlyList<string>? Conditions = null,
    string? ConsumedByOperationId = null,
    bool SingleUse = true);

public sealed record ApprovalValidation(bool Valid, string Reason, ApprovalRequest? Approval);

public sealed record RevocationReceipt(
    string RevocationId,
    string TargetId,
    string Owner,
    bool Fenced,
    DateTimeOffset At,
    string? Reason = null,
    IReadOnlyList<string>? PendingOwners = null);

public sealed record SandboxLimits(int CpuMillis, int MemoryMb, int? GpuMb, int TimeSeconds);

public sealed record SandboxPolicy(
    string PolicyId,
    IReadOnlyList<string> AllowedCapabilities,
    IReadOnlyList<string> FilesystemScope,
    string NetworkPolicy,
    IReadOnlyList<string> ProcessScope,
    SandboxLimits ResourceLimits);

public sealed record SandboxLease(
    string LeaseId,
    PrincipalRef Subject,
    string PolicyId,
    IReadOnlyList<string> AllowedCapabilities,
    IReadOnlyList<string> FilesystemScope,
    string NetworkPolicy,
    IReadOnlyList<string> ProcessScope,
    SandboxLimits Limits,
    DateTimeOffset StartAt,
    DateTimeOffset ExpiresAt,
    string State,
    IReadOnlyList<string>? EvidenceRefs = null,
    string? RevocationReason = null);

public sealed record SandboxExtension(
    IReadOnlyList<string>? AddCapabilities = null,
    IReadOnlyList<string>? AddFilesystemScope = null,
    string? NetworkPolicy = null,
    IReadOnlyList<string>? AddProcessScope = null,
    SandboxLimits? NewLimits = null,
    int? ExtendSeconds = null);

public sealed record SandboxAttestation(string AttestationId, string LeaseId, bool Valid, DateTimeOffset At, string Summary);
public sealed record SandboxViolation(string ViolationId, string LeaseId, string Kind, string Detail, DateTimeOffset At, string Action);

public sealed record SecretMetadata(
    string SecretId,
    string VaultNamespace,
    string Name,
    string Version,
    Classification Classification,
    string Owner,
    IReadOnlyList<string> AllowedConsumers,
    string RotationPolicy,
    DateTimeOffset? LastRotatedAt,
    IReadOnlyList<string> AuditRefs);

public sealed record SecretWriteReceipt(string ReceiptId, SecretMetadata Metadata, DateTimeOffset At);
public sealed record SecretUseReceipt(string UseId, string SecretId, string Version, string Consumer, string Purpose, DateTimeOffset At);
public sealed record SecretUseResult<T>(T Result, SecretUseReceipt Receipt);
public sealed record RotationReceipt(string ReceiptId, string SecretId, string NewVersion, DateTimeOffset At);
public sealed record DeletionReceipt(
    string ReceiptId,
    string SubjectId,
    string Owner,
    DateTimeOffset At,
    bool Completed,
    IReadOnlyList<OwnerOutcome> Outcomes,
    IReadOnlyList<string> BlockedReasons);

public sealed record OwnerOutcome(string Owner, string Outcome, string? Detail = null);

public sealed record ProvenanceInput(
    ResourceRef Entity,
    string OriginKind,
    string? SourceRef = null,
    PrincipalRef? Actor = null,
    string? ToolRef = null,
    string? ModelRef = null,
    string? RunRef = null,
    string? Licence = null,
    string? Attribution = null,
    string? ParentRecordId = null);

public sealed record ProvenanceRecord(
    string RecordId,
    ResourceRef Entity,
    string OriginKind,
    string? SourceRef,
    PrincipalRef? Actor,
    string? ToolRef,
    string? ModelRef,
    string? RunRef,
    string? Licence,
    string? Attribution,
    string? ParentRecordId,
    DateTimeOffset RecordedAt);

public sealed record ProvenanceReceipt(string ReceiptId, ProvenanceRecord Record, DateTimeOffset At);

public sealed record ClassificationReceipt(string ReceiptId, ResourceRef Resource, Classification Classification, DateTimeOffset At);
public sealed record RetentionReceipt(string ReceiptId, ResourceRef Resource, string RetentionPolicy, DateTimeOffset At);
public sealed record RetentionPolicy(string PolicyId, int? RetainDays, bool LegalHold = false, string? Reason = null);

public interface IAuditService
{
    Task<AuditReceipt> AppendAsync(AuditEvent auditEvent, RequestContext ctx, CancellationToken ct = default);
    Task<AuditPage> QueryAsync(AuditQuery query, RequestContext ctx, CancellationToken ct = default);
    Task<bool> VerifyIntegrityAsync(RequestContext ctx, CancellationToken ct = default);
}

public interface IIdentityService
{
    Task<PrincipalRegistrationReceipt> RegisterPrincipalAsync(PrincipalRegistration registration, RequestContext ctx, CancellationToken ct = default);
    Task<AuthResult> AuthenticateAsync(AuthenticationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<bool> ValidateSessionAsync(string sessionId, RequestContext ctx, CancellationToken ct = default);
    Task<RevocationReceipt> RevokeSessionAsync(string sessionId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<IdentityBindingReceipt> BindDeviceAsync(string principalId, string deviceId, string proof, RequestContext ctx, CancellationToken ct = default);
    Task<RecoveryChallenge> StartRecoveryAsync(RecoveryRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<RecoveryReceipt> CompleteRecoveryAsync(RecoveryCompletion completion, RequestContext ctx, CancellationToken ct = default);
}

public interface IPermissionAuthority
{
    Task<CapabilityDescriptor> RegisterCapabilityAsync(CapabilityDescriptor descriptor, RequestContext ctx, CancellationToken ct = default);
    Task SetPolicyLayersAsync(IReadOnlyList<PolicyLayer> layers, RequestContext ctx, CancellationToken ct = default);
    Task<Grant> IssueGrantAsync(GrantInput input, RequestContext ctx, CancellationToken ct = default);
    Task<RevocationReceipt> RevokeGrantAsync(string grantId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<RevocationReceipt> RevokeAccessAsync(string subjectPrincipalId, ResourceRef target, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<PolicyDecision> EvaluateAsync(AuthorizationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ApprovalRequest> RequestApprovalAsync(ApprovalInput input, RequestContext ctx, CancellationToken ct = default);
    Task<ApprovalRequest> DecideApprovalAsync(string approvalId, bool approve, IReadOnlyList<string>? conditions, RequestContext ctx, CancellationToken ct = default);
    Task<ApprovalRequest> WithdrawApprovalAsync(string approvalId, RequestContext ctx, CancellationToken ct = default);
    Task<ApprovalRequest> InvalidateApprovalAsync(string approvalId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<ApprovalValidation> ValidateApprovalAsync(string approvalId, OperationEnvelope operation, RequestContext ctx, CancellationToken ct = default);
    Task<ApprovalRequest> ConsumeApprovalAsync(string approvalId, string operationId, RequestContext ctx, CancellationToken ct = default);
    Task<PermissionSnapshot> DescribeEffectiveAsync(PrincipalRef principal, string capabilityId, ResourceRef target, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<Grant>> ListGrantsAsync(string? principalId, ResourceRef? target, RequestContext ctx, CancellationToken ct = default);
}

public interface ISecretsVault
{
    Task<SecretWriteReceipt> PutAsync(
        string secretId,
        string vaultNamespace,
        string name,
        string value,
        Classification classification,
        string owner,
        IReadOnlyList<string> allowedConsumers,
        string rotationPolicy,
        RequestContext ctx,
        CancellationToken ct = default);

    Task<SecretMetadata> GetMetadataAsync(string secretId, RequestContext ctx, CancellationToken ct = default);
    Task<SecretUseResult<T>> UseAsync<T>(
        string secretId,
        string consumerCapability,
        string purpose,
        Func<string, CancellationToken, Task<T>> consumer,
        RequestContext ctx,
        CancellationToken ct = default);

    Task<RotationReceipt> RotateAsync(string secretId, string newValue, RequestContext ctx, CancellationToken ct = default);
    Task<DeletionReceipt> DeleteAsync(string secretId, RequestContext ctx, CancellationToken ct = default);
}

public interface IProvenanceService
{
    Task<ProvenanceReceipt> RecordAsync(ProvenanceInput input, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ProvenanceRecord>> QueryAsync(ResourceRef entity, RequestContext ctx, CancellationToken ct = default);
}

public interface IDataExporter
{
    Task<OwnerOutcome> ExportAsync(string subjectId, string destinationOwner, RequestContext ctx, CancellationToken ct = default);
}

public interface IPrivacyService
{
    Task<ClassificationReceipt> ClassifyAsync(ResourceRef resource, Classification classification, RequestContext ctx, CancellationToken ct = default);
    Task<RetentionReceipt> SetRetentionAsync(ResourceRef resource, RetentionPolicy policy, RequestContext ctx, CancellationToken ct = default);
    Task<DeletionReceipt> RequestDeletionAsync(ResourceRef resource, string owner, RequestContext ctx, CancellationToken ct = default);
    Task<RevocationReceipt> RevokeAccessAsync(string subjectPrincipalId, ResourceRef resource, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<DeletionReceipt> ExportDataAsync(string subjectId, string destinationOwner, RequestContext ctx, CancellationToken ct = default);
}

public interface IOperationHandler
{
    Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input, RequestContext ctx, CancellationToken ct = default);
}

public interface IOperationRuntime
{
    Task<OperationDispatchResult> ExecuteAsync(
        OperationEnvelope operation,
        string? input,
        IOperationHandler handler,
        RequestContext ctx,
        CancellationToken ct = default);

    Task<OperationReceipt?> GetReceiptAsync(string operationIdOrIdempotencyKey, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<OperationReceipt>> ListReceiptsAsync(RequestContext ctx, CancellationToken ct = default);
    void ConfigureActionAuthorisation(IActionAuthorisationService service, ActionAuthorisationPolicy policy);
}

public interface ISandboxService
{
    Task<SandboxLease> CreateLeaseAsync(SandboxPolicy policy, PrincipalRef subject, RequestContext ctx, CancellationToken ct = default);
    Task<SandboxLease> ExtendAsync(string leaseId, SandboxExtension changes, RequestContext ctx, CancellationToken ct = default);
    Task<SandboxLease> RevokeAsync(string leaseId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<SandboxAttestation> AttestAsync(string leaseId, RequestContext ctx, CancellationToken ct = default);
    Task<SandboxViolation> RecordViolationAsync(string leaseId, string kind, string detail, RequestContext ctx, CancellationToken ct = default);
    Task<SandboxLease> InspectAsync(string leaseId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Document modes, AI modes, conversation preference, sandbox level and
/// service-account scope remain distinct controls. The effective permission and direct
/// sandbox choices are reported together for the compact permission surface, and a
/// denied policy stays visible even when a preferred local setting is more permissive.</summary>
public sealed record PermissionControlRequest(
    ResourceRef Target,
    string DocumentMode,
    string AiMode,
    string ConversationPreference,
    string SandboxLevel,
    string ServiceAccountScope);

public sealed record PermissionControlState(
    ResourceRef Target,
    string DocumentMode,
    string AiMode,
    string ConversationPreference,
    string SandboxLevel,
    string ServiceAccountScope,
    string EffectivePermission,
    string ReasonCode,
    bool DeniedPolicyVisible,
    bool PreferredLocalSettingMorePermissive,
    IReadOnlyList<string> SandboxChoices,
    IReadOnlyList<string> DistinctControls,
    DateTimeOffset At);

public interface IPermissionControlService
{
    Task<PermissionControlState> EvaluateAsync(PermissionControlRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<PermissionControlState?> InspectAsync(ResourceRef target, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Effective permission composition. Platform/device rules, account/organisation
/// policy, app grants, source access, conversation/resource scope, delegated scope and
/// provider capabilities all constrain the Guardian decision; a narrower scope may restrict
/// it, while model instructions, attachments, Skills, Controls and tool results are
/// advisory only and cannot widen it.</summary>
public sealed record PermissionConstraintLayer(string Kind, IReadOnlyList<string> AllowedScopes);

public sealed record EffectivePermissionRequest(
    ResourceRef Target,
    string CapabilityId,
    IReadOnlyList<string> RequiredScopes,
    IReadOnlyList<PermissionConstraintLayer> Constraints,
    IReadOnlyList<string>? AdvisoryClaims = null);

public sealed record EffectivePermissionDecision(
    bool Allowed,
    string Decision,
    string ReasonCode,
    ResourceRef Target,
    string CapabilityId,
    IReadOnlyList<string> RequiredScopes,
    IReadOnlyList<string> EffectiveScopes,
    IReadOnlyList<string> AllowedByLayers,
    IReadOnlyList<string> DeniedByLayers,
    IReadOnlyList<string> AdvisoryOnlyInputs,
    string Message,
    DateTimeOffset At);

public interface IEffectivePermissionService
{
    Task<EffectivePermissionDecision> EvaluateAsync(EffectivePermissionRequest request, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Microphone, camera, screen sharing and retention are chosen and permissioned
/// separately. The active capture indicator always reflects actual active sources; Stop or
/// End detaches the source; closing the Voice Overlay may keep a deliberately running
/// Voice session with a persistent visible indicator; no active stream remains undisclosed.</summary>
public sealed record CaptureSourceChoice(string Source, bool Chosen, string? SourceId = null);

public sealed record CapturePermissionRequest(string SessionId, IReadOnlyList<CaptureSourceChoice> Choices,
    string? ConversationId = null);

public sealed record CaptureSourceState(
    string Source,
    bool Chosen,
    bool PermissionGranted,
    string State,
    string PrincipalId,
    DateTimeOffset At,
    string? SourceId = null);

public sealed record CaptureIndicator(
    string SessionId,
    IReadOnlyList<string> ActiveSources,
    bool Visible,
    string Label,
    bool Persistent,
    string Mode,
    DateTimeOffset At);

public sealed record CapturePermissionState(
    string SessionId,
    string PrincipalId,
    IReadOnlyList<CaptureSourceState> Sources,
    CaptureIndicator Indicator,
    bool OverlayOpen,
    bool VoiceSessionRunning,
    DateTimeOffset At,
    string? ConversationId = null);

public sealed record CaptureStopResult(
    string Outcome,
    string SessionId,
    IReadOnlyList<string> DetachedSources,
    IReadOnlyList<string> StillActiveSources,
    bool IndicatorVisible,
    bool VoiceSessionRunning,
    bool ModelFeedActive,
    CaptureIndicator Indicator,
    string? Message = null);

public interface ICapturePermissionService
{
    Task<CapturePermissionState> ConfigureAsync(CapturePermissionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CapturePermissionState> InspectAsync(string sessionId, RequestContext ctx, CancellationToken ct = default);
    Task<CaptureStopResult> StopAsync(string sessionId, string? source, RequestContext ctx, CancellationToken ct = default);
    Task<CaptureIndicator> SetVoiceOverlayAsync(string sessionId, bool open, RequestContext ctx, CancellationToken ct = default);
    Task<CapturePermissionState> SetVoiceSessionAsync(string sessionId, bool running, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Browser site permissions are bound to the actual browser origin and
/// profile; native app capabilities are bound to the authenticated caller and
/// resource scope. Page titles, imitated chrome, inspector views and internal-looking
/// address displays never convert a site grant into device or account authority.</summary>
public sealed record BrowserPermissionGrantRequest(
    string DocumentUrl,
    string ProfileId,
    string Capability,
    bool InspectorView = false,
    string? PageTitle = null,
    string? AddressBarDisplay = null,
    string ChromeKind = "browser",
    string? PrincipalId = null);

public sealed record BrowserSiteGrant(
    string GrantId,
    string PrincipalId,
    string Origin,
    string ProfileId,
    string Capability,
    string State,
    DateTimeOffset At);

public sealed record BrowserPermissionRequest(
    string DocumentUrl,
    string ProfileId,
    string Capability,
    bool InspectorView = false,
    string? PageTitle = null,
    string? AddressBarDisplay = null,
    string ChromeKind = "browser");

public sealed record BrowserPermissionDecision(
    bool Allowed,
    string ReasonCode,
    string Origin,
    string ProfileId,
    string Capability,
    string ScopeKind,
    bool ConvertedToDeviceOrAccountAuthority,
    string? GrantId = null,
    string? Message = null);

public sealed record NativeCapabilityDecisionRequest(
    string CallerPrincipalId,
    PrincipalKind CallerKind,
    ResourceRef Resource,
    string Capability,
    string? DisplayedAppName = null,
    string? ImitatedChrome = null);

public sealed record NativeCapabilityDecision(
    bool Allowed,
    string ReasonCode,
    string CallerPrincipalId,
    ResourceRef Resource,
    string Capability,
    string ScopeKind,
    bool ConvertedFromBrowserSiteGrant,
    string? Message = null);

public interface IBrowserNativeScopeService
{
    Task<BrowserSiteGrant> GrantAsync(BrowserPermissionGrantRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<BrowserPermissionDecision> EvaluateAsync(BrowserPermissionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<NativeCapabilityDecision> EvaluateNativeAsync(NativeCapabilityDecisionRequest request, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Remote operations over a paired device. Admission identifies the
/// selected device, execution location, capability and current explicit scope
/// grant; view-only, input control, clipboard and file transfer stay separate;
/// device-list status alone never authorises execution. Connection loss leaves
/// an uncertain outcome until reconciled with the owning service, and reconnect
/// never replays a completed action.</summary>
public sealed record RemoteOperationRequest(
    string OperationId,
    string TaskId,
    string SelectedDeviceId,
    string ExecutionLocation,
    string Kind,
    string ScopeKind,
    string ResourceOwner,
    string Payload);

public sealed record RemoteOperationView(
    string OperationId,
    string PrincipalId,
    string TaskId,
    string SelectedDeviceId,
    string ExecutionLocation,
    string Kind,
    string Capability,
    string ScopeKind,
    string ResourceOwner,
    string GrantId,
    string State,
    string Outcome,
    bool Confirmed,
    bool Duplicate,
    string? ResultSummary,
    string? Message,
    DateTimeOffset AdmittedAt,
    DateTimeOffset UpdatedAt);

public interface IRemoteActionHandler
{
    Task<string> ExecuteAsync(RemoteOperationView operation, RequestContext ctx, CancellationToken ct = default);
}

public interface IRemoteOperationService
{
    Task<RemoteOperationView> AdmitAsync(RemoteOperationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<RemoteOperationView> ExecuteAsync(string operationId, IRemoteActionHandler handler, RequestContext ctx, CancellationToken ct = default);
    Task<RemoteOperationView> ConnectionLostAsync(string operationId, RequestContext ctx, CancellationToken ct = default);
    Task<RemoteOperationView> ReconcileAsync(string operationId, string owningOutcome, string? detail, RequestContext ctx, CancellationToken ct = default);
    Task<RemoteOperationView> ReconnectAsync(string operationId, RequestContext ctx, CancellationToken ct = default);
    Task<RemoteOperationView> InspectAsync(string operationId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Shared operation failure contract. Invalid input, unsupported
/// capability, missing dependency, required/denied permission, revision
/// conflict, unavailable resource, quota, cancellation and unknown outcome
/// remain distinguishable. The surface reports failed stage, retained work,
/// applicable next action and expandable safe diagnostics; user-facing
/// operation errors route through the shared notification presentation, while
/// field validation and durable state remain attached to the affected resource.</summary>
public sealed record FailureContractInput(
    string FailureId,
    string Kind,
    string Stage,
    string RetainedWork,
    string PresentationMode = "notification",
    string? NextAction = null,
    string? ErrorCode = null,
    string? FieldPath = null,
    string? ResourceId = null,
    string? ResourceRevision = null,
    string? DurableState = null,
    IReadOnlyDictionary<string, string>? SafeDiagnostics = null,
    string? InternalDetail = null);

public sealed record FieldValidationState(
    string FieldPath,
    string Message,
    string ResourceId,
    string? ResourceRevision,
    string NextAction);

public sealed record FailureSurface(
    string FailureId,
    string PrincipalId,
    string Kind,
    string Category,
    ErrorCategory ErrorCategory,
    bool Retryable,
    string FailedStage,
    string RetainedWork,
    string NextAction,
    string PresentationMode,
    string? NotificationId,
    FieldValidationState? FieldValidation,
    string? ResourceId,
    string? ResourceRevision,
    string? DurableState,
    Dictionary<string, string> SafeDiagnostics,
    bool SafeDiagnosticsExpandable,
    bool InternalDetailsRedacted,
    DateTimeOffset RecordedAt);

public interface IFailureContractService
{
    Task<FailureSurface> RecordAsync(FailureContractInput input, RequestContext ctx, CancellationToken ct = default);
    Task<FailureSurface> InspectAsync(string failureId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<FailureSurface>> ListAsync(RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Optional media for semantic capture. Microphone, camera and screen
/// remain separate opt-in capabilities with visible status; a semantic capture
/// can state 'No microphone or camera'. A media failure does not invalidate a
/// complete semantic checkpoint, and semantic capture never implies permission
/// to record a call or private screen.</summary>
public sealed record SemanticCaptureRequest(
    string CaptureId,
    string ThreadId,
    string SemanticContent,
    IReadOnlyList<string> OptInSources,
    bool MediaAvailable = true,
    bool CallContext = false,
    bool PrivateScreenContext = false);

public sealed record SemanticCaptureState(
    string CaptureId,
    string PrincipalId,
    string ThreadId,
    string SemanticContent,
    string MediaStatus,
    string MicrophoneStatus,
    string CameraStatus,
    string ScreenStatus,
    bool MediaOptIn,
    bool MediaFailed,
    string? MediaFailure,
    string CheckpointState,
    bool CheckpointComplete,
    bool SemanticCheckpointValid,
    bool CallRecordingRequested,
    bool PrivateScreenRecordingRequested,
    bool CallRecordingAllowed,
    bool PrivateScreenRecordingAllowed,
    string? Message,
    DateTimeOffset At);

public interface IOptionalMediaService
{
    Task<SemanticCaptureState> StartAsync(SemanticCaptureRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<SemanticCaptureState> RecordMediaFailureAsync(string captureId, string source, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<SemanticCaptureState> InspectAsync(string captureId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Context compaction controls and retained records. Retains the
/// Settings layout with current conversation and policy revision beneath the
/// title. Strategy stacks three large radio rows (Cumulative with Default,
/// Summary, Disabled), bold name/explanatory text to the right; the selected
/// draft has accent outline and tinted background. Filled check-marked Save
/// for next response is disabled without a pending strategy change; saving
/// changes future policy while the current cycle retains its captured
/// strategy. Active context &amp; candidate sits beside Records retained in
/// every strategy; the first has rows for Current cycle strategy, Active
/// context revision, Candidate revision, Candidate state, Source cut and Audit
/// receipt with a stale/missing-audit explanation. The second lists goals,
/// versioned plans, Action Log receipts, assumptions/corrections, saved
/// outputs/sources, checkpoints and pending approvals with check icons, then
/// Open retained work and Review assumptions. A shield-check note explains
/// compaction changes model-facing context without removing independent
/// records or permissions. A correction invalidates affected future context;
/// an absent audit never appears as a completed boundary switch.</summary>
public sealed record ContextCompactionCreateRequest(
    string ConversationId,
    string CurrentCycleStrategy = "Cumulative",
    string? FuturePolicyStrategy = null,
    string? ActiveContextRevision = null,
    string? CandidateRevision = null,
    string? CandidateState = null,
    string? SourceCut = null,
    string? AuditReceipt = null,
    bool AuditStale = false);

public sealed record ContextCompactionHeader(
    string Title,
    string CurrentConversationId,
    string PolicyRevision,
    string Subtitle,
    string SubtitlePlacement);

public sealed record CompactionStrategyOption(
    string Name,
    string Explanation,
    bool IsDefault,
    string? DefaultLabel,
    bool SelectedDraft,
    bool AccentOutline,
    bool TintedBackground,
    string RadioPosition,
    string TextPosition,
    string NameStyle);

public sealed record CompactionStrategySection(
    string SectionId,
    string Heading,
    IReadOnlyList<CompactionStrategyOption> Rows,
    AssumptionActionView SaveForNextResponse,
    string SavePlacement);

public sealed record ContextCompactionRow(
    string Label,
    string Value);

public sealed record CompactionRetainedRecordGroup(
    string GroupId,
    string Label,
    bool Retained,
    string Icon);

public sealed record CompactionRetentionPanel(
    string PanelId,
    string Heading,
    IReadOnlyList<CompactionRetainedRecordGroup> Groups,
    IReadOnlyList<AssumptionActionView> Actions);

public sealed record CompactionBoundaryNote(
    string NoteId,
    string Icon,
    string Message,
    string Placement);

public sealed record ContextCompactionView(
    string Workspace,
    string Layout,
    ContextCompactionHeader Header,
    CompactionStrategySection Strategy,
    string PanelsLayout,
    string ActivePanelPosition,
    string RetainedPanelPosition,
    string ActivePanelTitle,
    IReadOnlyList<ContextCompactionRow> ActiveContextRows,
    string CandidateStatusExplanation,
    CompactionRetentionPanel RetainedRecords,
    CompactionBoundaryNote BoundaryNote,
    string CurrentCycleStrategy,
    string FuturePolicyStrategy,
    string DraftStrategy,
    bool PendingStrategyChange,
    bool SaveAvailable,
    string CandidateState,
    string? AuditReceipt,
    bool AuditStale,
    bool BoundarySwitchCompleted,
    bool FutureContextInvalidated,
    string? CorrectionReason,
    string? Message,
    DateTimeOffset At);

public interface IContextCompactionService
{
    Task<ContextCompactionView> CreateAsync(ContextCompactionCreateRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ContextCompactionView> OpenAsync(string conversationId, RequestContext ctx,
        CancellationToken ct = default);
    Task<ContextCompactionView> SelectStrategyAsync(string conversationId, string strategy,
        RequestContext ctx, CancellationToken ct = default);
    Task<ContextCompactionView> SaveForNextResponseAsync(string conversationId, RequestContext ctx,
        CancellationToken ct = default);
    // A retained editor must not apply a draft different from the one it showed.
    Task<ContextCompactionView> SelectObservedStrategyAsync(ContextCompactionView displayed, string strategy,
        RequestContext ctx, CancellationToken ct = default);
    Task<ContextCompactionView> SaveObservedStrategyAsync(ContextCompactionView displayed,
        RequestContext ctx, CancellationToken ct = default);
    Task<ContextCompactionView> RecordCorrectionAsync(string conversationId, string reason,
        RequestContext ctx, CancellationToken ct = default);
    Task<ContextCompactionView> RecordAuditAsync(string conversationId, string auditReceipt, bool stale,
        RequestContext ctx, CancellationToken ct = default);
}
