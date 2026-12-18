namespace NineToOne.V10.Contracts;

public sealed record ContributionDescriptor(string Kind, string Id, string ContractVersion, string EntryPoint);

public sealed record ExtensionManifest(
    string ExtensionId,
    string Version,
    string DisplayName,
    string Publisher,
    string License,
    string SourceProvenance,
    string SdkVersionRange,
    IReadOnlyList<string> RequestedCapabilities,
    IReadOnlyList<ContributionDescriptor> Contributions,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> Compatibility,
    string Signature,
    string PackageRef);

public sealed record ExtensionRecord(
    ExtensionManifest Manifest,
    ExtensionLifecycle Lifecycle,
    bool Enabled,
    DateTimeOffset InstalledAt,
    DateTimeOffset UpdatedAt,
    string? PreviousVersion = null,
    string? Error = null);

public interface IExtensionHost
{
    Task<ExtensionRecord> InstallAsync(ExtensionManifest manifest, string packageContent, RequestContext ctx, CancellationToken ct = default);
    Task<ExtensionRecord> EnableAsync(string extensionId, RequestContext ctx, CancellationToken ct = default);
    Task<ExtensionRecord> DisableAsync(string extensionId, RequestContext ctx, CancellationToken ct = default);
    Task<ExtensionRecord> UninstallAsync(string extensionId, string dataChoice, RequestContext ctx, CancellationToken ct = default);
    Task<ExtensionRecord> GetAsync(string extensionId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ExtensionRecord>> ListAsync(RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<CapabilityDescriptor>> CapabilitiesAsync(string extensionId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ProjectDescriptor(
    string ProjectId,
    string Type,
    string RootRef,
    string ConfigRef,
    IReadOnlyList<string> Targets,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> Capabilities,
    string Revision,
    string OwnerId,
    string ScopeKey);

public sealed record ProjectCreateRequest(
    string Name,
    string Type,
    string Destination,
    string Environment,
    bool EnvironmentAvailable,
    IReadOnlyList<string> Targets);

public sealed record ProjectCreateReceipt(string ProjectId, string Name, string State, bool SourceCreated, DateTimeOffset At, string? SetupDraftId = null);

public interface IProjectService
{
    Task<IReadOnlyList<string>> ValidateAsync(ProjectDescriptor descriptor, RequestContext ctx, CancellationToken ct = default);
    Task<ProjectCreateReceipt> CreateAsync(ProjectCreateRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ProjectDescriptor> OpenAsync(string projectId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record SourceRange(int StartLine, int StartColumn, int EndLine, int EndColumn);

public sealed record SourceDiagnostic(
    string DiagnosticId,
    DiagnosticSeverity Severity,
    string Code,
    string Message,
    ResourceRef Source,
    SourceRange Range,
    DiagnosticSourceKind SourceKind,
    string Producer);

public sealed record SourceView(string ViewId, string DocumentId, string Revision, int Caret);

public sealed record SourceDocument(
    string DocumentId,
    ResourceRef Resource,
    string Revision,
    string Content,
    string DirtyState,
    IReadOnlyList<SourceView> Views,
    IReadOnlyList<SourceDiagnostic>? Diagnostics = null);

public sealed record SourceSaveReceipt(string DocumentId, string Revision, string DirtyState, DateTimeOffset At);

public interface ISourceWorkspace
{
    Task<SourceDocument> OpenAsync(ResourceRef resource, string viewId, RequestContext ctx, CancellationToken ct = default);
    Task<SourceSaveReceipt> SaveAsync(ResourceRef resource, string expectedRevision, string content, RequestContext ctx, CancellationToken ct = default);
    Task<SourceDocument> CloseViewAsync(ResourceRef resource, string viewId, RequestContext ctx, CancellationToken ct = default);
    Task<SourceDocument> GetAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default);
    Task<SourceDiagnostic> PublishDiagnosticAsync(SourceDiagnostic diagnostic, RequestContext ctx, CancellationToken ct = default);
}

public sealed record BuildGraph(string GraphId, string ProjectId, string TargetId, IReadOnlyList<string> Nodes, string InputsDigest, DateTimeOffset PlannedAt);

public sealed record BuildRun(
    string RunId,
    string ProjectId,
    string TargetId,
    BuildState State,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    int Progress,
    string? ArtifactRef,
    string? LastValidArtifactRef,
    string? Error,
    bool Cancelled);

public sealed record BuildExecutionResult(bool Success, string? ArtifactRef, string? Error);

public interface IBuildExecutor
{
    Task<BuildExecutionResult> ExecuteAsync(string projectId, string targetId, IReadOnlyList<string> inputs, Action<int, string> progress, RequestContext ctx, CancellationToken ct);
}

public interface IBuildService
{
    Task<BuildGraph> PlanAsync(string projectId, string targetId, IReadOnlyList<string> nodes, RequestContext ctx, CancellationToken ct = default);
    Task<BuildRun> RunAsync(string projectId, string targetId, IReadOnlyList<string> inputs, IBuildExecutor executor, RequestContext ctx, CancellationToken ct = default);
    Task<BuildRun> CancelAsync(string runId, RequestContext ctx, CancellationToken ct = default);
    Task<BuildRun> GetAsync(string runId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record TestRun(
    string RunId,
    string ProjectId,
    string State,
    IReadOnlyList<string> DiscoveredTests,
    IReadOnlyList<TestOutcome> Outcomes,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt);

public sealed record TestOutcome(string TestId, string Outcome, bool FixtureOnly, string? EvidenceRef);

public interface ITestService
{
    Task<TestRun> DiscoverAsync(string projectId, IReadOnlyList<string> tests, RequestContext ctx, CancellationToken ct = default);
    Task<TestRun> RunAsync(string runId, Func<RequestContext, CancellationToken, Task<IReadOnlyList<TestOutcome>>> runner, RequestContext ctx, CancellationToken ct = default);
    Task<TestRun> CancelAsync(string runId, RequestContext ctx, CancellationToken ct = default);
    Task<TestRun> GetAsync(string runId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record DeploymentRequest(
    string TargetId,
    string Environment,
    IReadOnlyList<string> Artifacts,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> Preconditions,
    bool ReviewRequired,
    string RollbackPlan);

public sealed record DeploymentPlan(
    string DeploymentId,
    string TargetId,
    string Environment,
    IReadOnlyList<string> Artifacts,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> Preconditions,
    bool ReviewRequired,
    string RollbackPlan,
    string PlanHash,
    string State,
    DateTimeOffset PlannedAt);

public sealed record DeploymentReceipt(
    string ReceiptId,
    string DeploymentId,
    bool Success,
    string State,
    IReadOnlyList<OwnerOutcome> Outcomes,
    DateTimeOffset At,
    string? Error = null);

public interface IDeploymentTarget
{
    string TargetId { get; }
    Task<OwnerOutcome> ApplyAsync(DeploymentPlan plan, RequestContext ctx, CancellationToken ct = default);
    Task<OwnerOutcome> RollbackAsync(DeploymentPlan plan, RequestContext ctx, CancellationToken ct = default);
}

public interface IDeploymentService
{
    Task<DeploymentPlan> PlanAsync(DeploymentRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DeploymentReceipt> ApplyAsync(string deploymentId, string expectedPlanHash, string? approvalRef, RequestContext ctx, CancellationToken ct = default);
    Task<DeploymentReceipt> RollbackAsync(string deploymentId, RequestContext ctx, CancellationToken ct = default);
    Task<DeploymentPlan> GetPlanAsync(string deploymentId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record SecretRedactionResult(string RedactedText, int RedactedCount, string AuditId, DateTimeOffset At);

public interface ISecretRedactor
{
    Task<SecretRedactionResult> RedactAsync(string text, IReadOnlyList<string> injectedSecretValues, RequestContext ctx, CancellationToken ct = default);
}

public sealed record DiagnosticItem(
    string DiagnosticId,
    DiagnosticSeverity Severity,
    string Code,
    string Message,
    string Owner,
    ResourceRef? Source = null,
    string? Range = null,
    DiagnosticSourceKind SourceKind = DiagnosticSourceKind.Deterministic);

public interface IDiagnosticsService
{
    Task<DiagnosticItem> PublishAsync(DiagnosticItem diagnostic, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<DiagnosticItem>> QueryAsync(string? owner, RequestContext ctx, CancellationToken ct = default);
}
