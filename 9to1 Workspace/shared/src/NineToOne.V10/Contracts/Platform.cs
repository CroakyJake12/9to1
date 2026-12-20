namespace NineToOne.V10.Contracts;

public sealed record OwnershipRegistrationReceipt(string CapabilityId, string Owner, DateTimeOffset At);
public sealed record OwnershipValidationResult(bool Valid, IReadOnlyList<string> Issues, IReadOnlyList<string> DuplicateOwners);

public interface IRuntimeOwnershipRegistry
{
    Task<OwnershipRegistrationReceipt> RegisterAsync(CapabilityDescriptor descriptor, RequestContext ctx, CancellationToken ct = default);
    Task<CapabilityDescriptor?> GetAsync(string capabilityId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<CapabilityDescriptor>> ListAsync(RequestContext ctx, CancellationToken ct = default);
    Task<OwnershipValidationResult> ValidateAsync(RequestContext ctx, CancellationToken ct = default);
}

public sealed record ApplicationRoute(string RouteId, string Kind, string ResourceType, string Target);

public sealed record ApplicationAction(
    string ActionId,
    string DisplayName,
    string ResourceType,
    IReadOnlyList<string> RequiredCapabilities);

public sealed record ApplicationRegistration(
    string AppId,
    string DisplayName,
    string Version,
    IReadOnlyList<string> EntryPoints,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<string> ResourceTypes,
    IReadOnlyList<string> SupportedPlatforms,
    string ContractVersion = "10.1.0",
    IReadOnlyList<ApplicationRoute>? Routes = null,
    IReadOnlyList<ApplicationAction>? Actions = null);

public sealed record ApplicationResourceResolution(
    bool Resolved,
    string AppId,
    string ResourceType,
    string State,
    string? OpenRouteId = null,
    string? CreateRouteId = null,
    IReadOnlyList<string>? Actions = null,
    IReadOnlyList<string>? RequiredCapabilities = null,
    DateTimeOffset At = default);

public sealed record RuntimeInstance(
    string InstanceId,
    string AppId,
    string State,
    DateTimeOffset StartedAt,
    string Health,
    IReadOnlyList<string> AdmittedCapabilities);

public sealed record Window(
    string WindowId,
    string OwnerApp,
    IReadOnlyList<string> SurfaceIds,
    string WorkspaceId,
    string Placement,
    WindowState State,
    string RecoveryKey);

public sealed record Surface(
    string SurfaceId,
    string WindowId,
    SurfaceKind Kind,
    string Bounds,
    double Scale,
    double Dpi,
    string AccessibilityRoot,
    string InputRegion,
    bool Focused = false);

public sealed record WindowRequest(
    string AppId,
    string WorkspaceId,
    string? RecoveryKey = null,
    string Placement = "normal",
    IReadOnlyList<SurfaceKind>? Surfaces = null);

public sealed record WorkspaceState(
    string WorkspaceId,
    string OwnerApp,
    string LayoutRef,
    IReadOnlyList<string> OpenTabs,
    string? ActiveTab,
    IReadOnlyList<string> SelectionRefs,
    string RestorePolicy,
    string Revision);

public sealed record WorkspaceSaveRequest(
    string WorkspaceId,
    string OwnerApp,
    string LayoutRef,
    IReadOnlyList<string> OpenTabs,
    string? ActiveTab,
    IReadOnlyList<string> SelectionRefs,
    string RestorePolicy);

public sealed record WorkspaceSaveReceipt(string WorkspaceId, string Revision, DateTimeOffset At);

public sealed record NavigationRoute(
    string RouteId,
    string ExperienceId,
    ResourceRef? Resource,
    string TabId,
    string HistoryEntryId,
    bool Restore = true);

public sealed record NavigationReceipt(
    string RouteId,
    bool Committed,
    string State,
    DateTimeOffset At,
    ErrorEnvelope? Error = null);

public interface IPlatformHost
{
    Task<ApplicationRegistration> RegisterApplicationAsync(ApplicationRegistration registration, RequestContext ctx, CancellationToken ct = default);
    Task<ApplicationRegistration?> FindApplicationAsync(string appId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ApplicationRegistration>> ListApplicationsAsync(RequestContext ctx, CancellationToken ct = default);
    Task<ApplicationResourceResolution> ResolveResourceAsync(string appId, string resourceType, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<RuntimeInstance>> ListInstancesAsync(RequestContext ctx, CancellationToken ct = default);
    Task<RuntimeInstance> ActivateAsync(string appId, string entryPoint, RequestContext ctx, CancellationToken ct = default);
    Task<RuntimeInstance> DeactivateAsync(string instanceId, string mode, RequestContext ctx, CancellationToken ct = default);
    Task<Window> OpenWindowAsync(WindowRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<Window> CloseWindowViewAsync(string windowId, RequestContext ctx, CancellationToken ct = default);
    Task<Surface> MoveSurfaceAsync(string surfaceId, string targetWindowId, string placement, RequestContext ctx, CancellationToken ct = default);
    Task<WorkspaceState> RestoreWorkspaceAsync(string workspaceId, RequestContext ctx, CancellationToken ct = default);
    Task<WorkspaceSaveReceipt> SaveWorkspaceAsync(WorkspaceSaveRequest request, string? expectedRevision, RequestContext ctx, CancellationToken ct = default);
    Task<NavigationReceipt> NavigateAsync(NavigationRoute route, bool replace, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<Window>> ListWindowsAsync(RequestContext ctx, CancellationToken ct = default);
}

public sealed record ResourceLeaseRequest(string OwnerId, string Kind, long Quantity, string Unit, int? TtlSeconds = null);
public sealed record ResourceLease(
    string LeaseId,
    string OwnerId,
    string Kind,
    long Quantity,
    string Unit,
    DateTimeOffset AcquiredAt,
    DateTimeOffset? ExpiresAt,
    string State,
    DateTimeOffset? ReleasedAt = null);
public sealed record ResourceUsage(string OwnerId, IReadOnlyDictionary<string, long> TotalsByKind, DateTimeOffset At);
public sealed record ResourceLimits(long MemoryMb, int Threads, int Handles, int Ports, int Timers, int GpuContexts);

public interface IResourceLeaseService
{
    Task<ResourceLease> AcquireAsync(ResourceLeaseRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ResourceLease> ReleaseAsync(string leaseId, RequestContext ctx, CancellationToken ct = default);
    Task<ResourceUsage> InspectAsync(string ownerId, RequestContext ctx, CancellationToken ct = default);
    Task SetLimitsAsync(ResourceLimits limits, RequestContext ctx, CancellationToken ct = default);
}

public sealed record DurableJobRequest(
    string Objective,
    string OwnerPrincipalId,
    Scope Scope,
    int Priority,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<string>? PendingEffects = null);

public sealed record CheckpointBlob(string Payload, string Provenance, IReadOnlyDictionary<string, string>? State = null);
public sealed record CheckpointReceipt(string ReceiptId, string JobId, int Sequence, string Hash, DateTimeOffset At);
public sealed record DurableJob(
    string JobId,
    string Objective,
    string OwnerPrincipalId,
    Scope Scope,
    int Priority,
    IReadOnlyList<string> RequiredCapabilities,
    JobState State,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    int Attempt,
    string? StopReason = null,
    CheckpointReceipt? LastCheckpoint = null,
    IReadOnlyList<string>? PendingEffects = null,
    IReadOnlyList<string>? ConfirmedEffects = null,
    string? LastError = null);

public sealed record DurableJobStatus(
    DurableJob Job,
    IReadOnlyList<CheckpointReceipt> Checkpoints,
    IReadOnlyList<string> ConfirmedEffects,
    IReadOnlyList<string> PendingEffects);

public interface IDurableJobService
{
    Task<DurableJob> SubmitAsync(DurableJobRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DurableJob> StartAsync(string jobId, RequestContext ctx, CancellationToken ct = default);
    Task<DurableJob> PauseAsync(string jobId, RequestContext ctx, CancellationToken ct = default);
    Task<DurableJob> ResumeAsync(string jobId, RequestContext ctx, CancellationToken ct = default);
    Task<DurableJob> StopAsync(string jobId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<DurableJob> CancelAsync(string jobId, string mode, RequestContext ctx, CancellationToken ct = default);
    Task<DurableJob> DeleteAsync(string jobId, RequestContext ctx, CancellationToken ct = default);
    Task<CheckpointReceipt> CheckpointAsync(string jobId, CheckpointBlob blob, RequestContext ctx, CancellationToken ct = default);
    Task<DurableJobStatus> StatusAsync(string jobId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<DurableJob>> ListAsync(string? ownerPrincipalId, RequestContext ctx, CancellationToken ct = default);
    Task<DurableJobStatus> RecoverAsync(string jobId, string strategy, RequestContext ctx, CancellationToken ct = default);
}

public sealed record SubComputerProfileRequest(
    string ComputerId,
    string OwnerPrincipalId,
    Scope Scope,
    string WorkloadClass,
    IReadOnlyList<string> AllowedKinds,
    long MaxUnits,
    string Isolation,
    int MaxConcurrentSessions,
    int SessionTtlSeconds,
    int MaxLifetimeSeconds,
    IReadOnlyList<string> AllowedCapabilities);

public sealed record SubComputerProfile(
    string ComputerId,
    string OwnerPrincipalId,
    Scope Scope,
    string WorkloadClass,
    IReadOnlyList<string> AllowedKinds,
    long MaxUnits,
    string Isolation,
    int MaxConcurrentSessions,
    int SessionTtlSeconds,
    int MaxLifetimeSeconds,
    IReadOnlyList<string> AllowedCapabilities,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SubComputerStartRequest(
    string ComputerId,
    string Objective,
    string Kind,
    long Units,
    int Priority,
    bool Background,
    IReadOnlyList<string> Capabilities,
    string RequestId);

public sealed record SubComputerSession(
    string SessionId,
    string ComputerId,
    string OwnerPrincipalId,
    string Objective,
    string Kind,
    long Units,
    int Priority,
    bool Background,
    string Isolation,
    string State,
    string? ComputeLeaseId,
    DateTimeOffset StartedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? SuspendedAt = null,
    DateTimeOffset? ReleasedAt = null,
    string? Reason = null,
    IReadOnlyList<string>? ConfirmedEffects = null,
    IReadOnlyList<string>? PendingEffects = null);

public sealed record SubComputerAdmission(
    bool Admitted,
    string State,
    string? SessionId,
    int QueuePosition,
    string Reason,
    string? ErrorCode = null);

public sealed record SubComputerRecoveryReceipt(
    string ReceiptId,
    int ReleasedSessions,
    int SuspendedSessions,
    int InspectableSessions,
    DateTimeOffset At,
    IReadOnlyList<string> SessionIds);

public interface ISubComputerService
{
    Task<SubComputerProfile> RegisterAsync(SubComputerProfileRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<SubComputerProfile> SetProfileStateAsync(string computerId, string state, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<SubComputerAdmission> AdmitAsync(SubComputerStartRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<SubComputerSession> HeartbeatAsync(string sessionId, int extendSeconds, RequestContext ctx, CancellationToken ct = default);
    Task<SubComputerSession> SuspendAsync(string sessionId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<SubComputerSession> ResumeAsync(string sessionId, RequestContext ctx, CancellationToken ct = default);
    Task<SubComputerSession> ReleaseAsync(string sessionId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<SubComputerSession> GetSessionAsync(string sessionId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<SubComputerSession>> ListSessionsAsync(string? computerId, RequestContext ctx, CancellationToken ct = default);
    Task<SubComputerRecoveryReceipt> RecoverAsync(RequestContext ctx, CancellationToken ct = default);
}

public sealed record DeviceObservation(string DeviceId, string Kind, IReadOnlyList<string> Capabilities, string DriverBinding, string Health, string DiscoverySource, string IdentityBinding);
public sealed record DeviceDescriptor(
    string DeviceId,
    string Kind,
    IReadOnlyList<string> Capabilities,
    string DriverBinding,
    string Health,
    string DiscoverySource,
    string IdentityBinding,
    DateTimeOffset ObservedAt,
    DeviceState State,
    string? BoundPrincipalId = null,
    string? Purpose = null);
public sealed record DeviceBindingReceipt(string ReceiptId, string DeviceId, string PrincipalId, string Purpose, DateTimeOffset At);

public interface IDeviceRegistry
{
    Task<IReadOnlyList<DeviceDescriptor>> DiscoverAsync(IReadOnlyList<DeviceObservation> observations, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<DeviceDescriptor>> ListAsync(RequestContext ctx, CancellationToken ct = default);
    Task<DeviceDescriptor> BindAsync(string deviceId, string principalId, string purpose, RequestContext ctx, CancellationToken ct = default);
    Task<DeviceDescriptor> RevokeBindingAsync(string deviceId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<DeviceDescriptor> ReportHealthAsync(string deviceId, string health, RequestContext ctx, CancellationToken ct = default);
}

public sealed record UpdatePackage(
    string PackageId,
    string Version,
    string Source,
    string Signature,
    string IntegrityHash,
    IReadOnlyList<string> Targets,
    string Content,
    string? PreviousVersion = null);

public sealed record UpdateRecord(
    string PackageId,
    string Version,
    string State,
    DateTimeOffset UpdatedAt,
    string? PreviousVersion,
    string? RollbackRef,
    string? Error = null);

public interface ISignatureVerifier
{
    Task<bool> VerifyAsync(string payload, string signature, string signer, CancellationToken ct = default);
}

public interface IUpdateService
{
    Task<UpdateRecord> StageAsync(UpdatePackage package, RequestContext ctx, CancellationToken ct = default);
    Task<UpdateRecord> ApplyAsync(string packageId, RequestContext ctx, CancellationToken ct = default);
    Task<UpdateRecord> RollbackAsync(string packageId, RequestContext ctx, CancellationToken ct = default);
    Task<UpdateRecord?> StateAsync(string packageId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record MigrationAlias(
    string AliasId,
    string LegacyIdentifier,
    string CanonicalIdentifier,
    string Category,
    bool CompatibilityReader,
    string MappingNotes,
    DateTimeOffset RegisteredAt);

public interface IMigrationAliasRegistry
{
    Task<MigrationAlias> RegisterAsync(string legacyIdentifier, string canonicalIdentifier, string category, bool compatibilityReader, string mappingNotes, RequestContext ctx, CancellationToken ct = default);
    Task<MigrationAlias?> ResolveAsync(string legacyIdentifier, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<MigrationAlias>> ListAsync(RequestContext ctx, CancellationToken ct = default);
}

public sealed record DistributedExecutionRecord(
    string ExecutionId,
    string OperationId,
    string WorkerIdentity,
    string ActualLocation,
    string CapabilityVersion,
    string Transport,
    DateTimeOffset DispatchedAt,
    string State,
    string? Outcome = null,
    DateTimeOffset? ReconciledAt = null);

public interface IDistributedExecutionService
{
    Task<DistributedExecutionRecord> DispatchAsync(
        string operationId,
        string workerIdentity,
        string actualLocation,
        string capabilityVersion,
        string transport,
        RequestContext ctx,
        CancellationToken ct = default);
    Task<DistributedExecutionRecord> ReportOutcomeAsync(string executionId, string outcome, RequestContext ctx, CancellationToken ct = default);
    Task<DistributedExecutionRecord> ReconcileAsync(string executionId, bool confirmed, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<DistributedExecutionRecord>> ListAsync(RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Shared service health and resource monitor. Services report their
/// actual starting, ready, degraded, restarting or stopped state. The resource
/// monitor distinguishes available resources, current use, live throughput and
/// last-request measurements; missing telemetry displays as unavailable with
/// its last known freshness, and sample values are never presented as
/// measurements.</summary>
public sealed record ServiceHealthInput(
    string ServiceId,
    string State,
    string? Detail = null,
    DateTimeOffset? ObservedAt = null);

public sealed record ServiceHealthRecord(
    string ServiceId,
    string State,
    string? Detail,
    DateTimeOffset ReportedAt,
    string Source);

public sealed record ResourceTelemetryInput(
    string ResourceId,
    string Kind,
    long? AvailableUnits,
    long? InUseUnits,
    double? LiveThroughputPerSecond,
    double? LastRequestMilliseconds,
    string? LastRequestId = null,
    DateTimeOffset? LastRequestAt = null,
    bool SampleValue = false,
    DateTimeOffset? ObservedAt = null);

public sealed record ResourceMonitorView(
    string ResourceId,
    string Kind,
    string AvailabilityState,
    long? AvailableUnits,
    DateTimeOffset? AvailabilityObservedAt,
    string UseState,
    long? InUseUnits,
    DateTimeOffset? UseObservedAt,
    string ThroughputState,
    double? LiveThroughputPerSecond,
    DateTimeOffset? ThroughputObservedAt,
    string LastRequestState,
    double? LastRequestMilliseconds,
    string? LastRequestId,
    DateTimeOffset? LastRequestAt,
    DateTimeOffset? LastRequestObservedAt,
    string Freshness,
    string? MissingTelemetry,
    bool SampleValuesExcluded,
    DateTimeOffset UpdatedAt);

public interface IServiceHealthMonitor
{
    Task<ServiceHealthRecord> ReportHealthAsync(ServiceHealthInput input, RequestContext ctx, CancellationToken ct = default);
    Task<ServiceHealthRecord> InspectHealthAsync(string serviceId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ServiceHealthRecord>> ListHealthAsync(RequestContext ctx, CancellationToken ct = default);
    Task<ResourceMonitorView> ReportResourceAsync(ResourceTelemetryInput input, RequestContext ctx, CancellationToken ct = default);
    Task<ResourceMonitorView> InspectResourceAsync(string resourceId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ResourceMonitorView>> ListResourcesAsync(RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Contextual-agent application runtime lifecycle. A contextual agent
/// is registered as a shared runtime, activated only with capabilities granted
/// by Guardian (never by app registration), stopped with resource release, and
/// failed starts name the component/remedy while preserving previous
/// version/workspace references. Host close preserves durable work references
/// and never cancels durable jobs.</summary>
public sealed record ContextualAgentRegistration(
    string AgentId,
    string DisplayName,
    string Version,
    IReadOnlyList<string> EntryPoints,
    IReadOnlyList<string> RequiredCapabilities,
    string WorkspaceId,
    string Visibility = "shared",
    IReadOnlyList<string>? DurableWorkRefs = null);

public sealed record ContextualAgentStartRequest(
    string EntryPoint,
    string? WorkspaceId = null,
    string? FailedComponent = null,
    string? FailedRemedy = null);

public sealed record ContextualAgentLifecycleReceipt(
    string ReceiptId,
    string AgentId,
    string RuntimeId,
    string Event,
    string State,
    string Version,
    string? WorkspaceId,
    IReadOnlyList<string> GrantedCapabilities,
    bool ReadyRegistration,
    bool ReleasedResources,
    bool DurableWorkPreserved,
    string? FailureComponent,
    string? FailureRemedy,
    string? PreviousVersion,
    string? PreviousWorkspaceId,
    IReadOnlyList<string> DurableWorkRefs,
    DateTimeOffset At);

public sealed record ContextualAgentRuntimeView(
    string AgentId,
    string DisplayName,
    string RuntimeId,
    string State,
    string InstalledVersion,
    string? ActiveVersion,
    string? PreviousVersion,
    string InstalledWorkspaceId,
    string? ActiveWorkspaceId,
    string? PreviousWorkspaceId,
    string? PreservedVersion,
    string? PreservedWorkspaceId,
    string EntryPoint,
    IReadOnlyList<string> DeclaredCapabilities,
    IReadOnlyList<string> GrantedCapabilities,
    bool Ready,
    bool RegistrationReady,
    string? LeaseId,
    IReadOnlyList<string> AllocatedResources,
    IReadOnlyList<string> DurableWorkRefs,
    string? FailureComponent,
    string? FailureRemedy,
    IReadOnlyList<ContextualAgentLifecycleReceipt> Receipts,
    string? Message,
    DateTimeOffset At);

public sealed record ContextualAgentHostCloseReceipt(
    string ReceiptId,
    int StoppedAgents,
    bool ReleasedResources,
    bool DurableWorkPreserved,
    IReadOnlyList<string> DurableWorkRefs,
    IReadOnlyList<string> AgentIds,
    DateTimeOffset At);

public interface IContextualAgentService
{
    Task<ContextualAgentRuntimeView> RegisterAsync(ContextualAgentRegistration registration,
        RequestContext ctx, CancellationToken ct = default);
    Task<ContextualAgentRuntimeView> InspectAsync(string agentId, RequestContext ctx,
        CancellationToken ct = default);
    Task<IReadOnlyList<ContextualAgentRuntimeView>> ListAsync(RequestContext ctx,
        CancellationToken ct = default);
    Task<ContextualAgentRuntimeView> ActivateAsync(string agentId, ContextualAgentStartRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<ContextualAgentRuntimeView> StopAsync(string agentId, string reason, RequestContext ctx,
        CancellationToken ct = default);
    Task<ContextualAgentHostCloseReceipt> CloseHostAsync(RequestContext ctx,
        CancellationToken ct = default);
}

/// <summary>Continue an existing task from Haven's active-work list. An
/// active-work item shows task icon/title, labelled state badge and smaller
/// latest-activity line; opening presents the same task title/state in its
/// workspace and restores workspace/pending decisions without relying only on
/// a transient status message. Returning to another app or closing the view
/// leaves the recorded execution policy in effect. Unavailable selected
/// machine/model/provider shows an interruption and preserves saved progress
/// instead of implying work continued.</summary>
public sealed record HavenActiveWorkStartRequest(
    string WorkId,
    string TaskId,
    string TaskTitle,
    string TaskIcon,
    string State,
    string LatestActivity,
    string WorkspaceId,
    string SelectedPage,
    string Draft,
    IReadOnlyList<string> PendingDecisions,
    string ExecutionPolicy,
    string SelectedMachine,
    string SelectedModel,
    string SelectedProvider,
    string? StateBadge = null,
    string CurrentApp = "haven");

public sealed record HavenRestoredWorkspace(
    string WorkspaceId,
    string SelectedPage,
    string Draft,
    IReadOnlyList<string> PendingDecisions,
    bool Restored,
    string TaskTitle,
    string State,
    string StateBadge,
    bool RecognisableWithoutTransientStatus,
    DateTimeOffset At);

public sealed record HavenActiveWorkView(
    string WorkId,
    string TaskId,
    string PrincipalId,
    string TaskTitle,
    string TaskIcon,
    string State,
    string StateBadge,
    string LatestActivityLine,
    string LatestActivityStyle,
    string WorkspaceId,
    string CurrentApp,
    bool WorkspaceOpen,
    bool ViewOpen,
    bool Interrupted,
    string? InterruptionKind,
    string? InterruptionResourceId,
    string? InterruptionReason,
    bool WorkContinued,
    bool SavedProgressPreserved,
    string SelectedMachine,
    string SelectedModel,
    string SelectedProvider,
    bool MachineAvailable,
    bool ModelAvailable,
    bool ProviderAvailable,
    string ExecutionPolicy,
    bool ExecutionPolicyInEffect,
    HavenRestoredWorkspace Workspace,
    IReadOnlyList<string> PendingDecisions,
    string? Message,
    DateTimeOffset UpdatedAt);

public interface IHavenActiveWorkService
{
    Task<HavenActiveWorkView> StartAsync(HavenActiveWorkStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<IReadOnlyList<HavenActiveWorkView>> ListAsync(RequestContext ctx, CancellationToken ct = default);
    Task<HavenActiveWorkView> InspectAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<HavenActiveWorkView> OpenAsync(string workId, RequestContext ctx, CancellationToken ct = default);
    Task<HavenActiveWorkView> ReturnToAppAsync(string workId, string appId, RequestContext ctx,
        CancellationToken ct = default);
    Task<HavenActiveWorkView> CloseViewAsync(string workId, RequestContext ctx,
        CancellationToken ct = default);
    Task<HavenActiveWorkView> ReportUnavailableAsync(string workId, string resourceKind, string resourceId,
        string reason, RequestContext ctx, CancellationToken ct = default);
    Task<HavenActiveWorkView> ReportAvailableAsync(string workId, string resourceKind, RequestContext ctx,
        CancellationToken ct = default);
}

/// <summary>Section-level ownership governance. A specification section such
/// as Build must name only products, experiences, capabilities and authorities
/// with existing registered owners; it may not introduce an unregistered
/// competing capability or authority.</summary>
public sealed record SectionOwnedItem(
    string Kind,
    string Id,
    string Owner);

public sealed record SectionAuthorityDeclaration(
    string SectionId,
    string SectionName,
    IReadOnlyList<SectionOwnedItem> NamedItems,
    IReadOnlyList<string>? CompetingCapabilities = null);

public sealed record SectionOwnerRegistrationReceipt(
    string Kind,
    string Id,
    string Owner,
    DateTimeOffset At);

public sealed record SectionAuthorityIssue(
    string ItemId,
    string Kind,
    string Code,
    string Message);

public sealed record SectionAuthorityAuditResult(
    string SectionId,
    string SectionName,
    bool Valid,
    IReadOnlyList<SectionAuthorityIssue> Issues,
    IReadOnlyList<SectionOwnedItem> RegisteredItems,
    IReadOnlyList<string> UnregisteredItems,
    IReadOnlyList<string> CompetingCapabilities,
    IReadOnlyList<string> UnregisteredCompetingCapabilities,
    bool IntroducesUnregisteredCompetingCapability,
    bool IntroducesUnregisteredAuthority,
    string Message,
    DateTimeOffset At);

public interface ISectionOwnershipService
{
    Task<SectionOwnerRegistrationReceipt> RegisterOwnerAsync(SectionOwnedItem item, RequestContext ctx,
        CancellationToken ct = default);
    Task<SectionAuthorityAuditResult> AuditSectionAsync(SectionAuthorityDeclaration declaration,
        RequestContext ctx, CancellationToken ct = default);
    Task<SectionAuthorityAuditResult> InspectSectionAsync(string sectionId, RequestContext ctx,
        CancellationToken ct = default);
}
