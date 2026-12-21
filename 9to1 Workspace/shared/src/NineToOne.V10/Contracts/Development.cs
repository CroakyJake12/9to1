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

public sealed record ProductProjectBindingRequest(
    string WorkspaceId,
    string WorkspaceRevision,
    string ProjectId,
    string ProjectRevision,
    string Name,
    string Type,
    string RootRef,
    string Destination,
    IReadOnlyList<string> Targets);

public sealed record ProductProjectBindingReceipt(
    string ProjectId,
    string WorkspaceId,
    string WorkspaceRevision,
    string ProjectRevision,
    string Name,
    string Destination,
    ProjectDescriptor Project,
    bool Bound,
    bool AlreadyBound,
    bool DuplicateProjectCreated,
    bool AccessGranted,
    string State,
    string Message,
    DateTimeOffset At);

public interface IProjectService
{
    Task<IReadOnlyList<string>> ValidateAsync(ProjectDescriptor descriptor, RequestContext ctx, CancellationToken ct = default);
    Task<ProjectCreateReceipt> CreateAsync(ProjectCreateRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ProductProjectBindingReceipt> BindProductProjectAsync(ProductProjectBindingRequest request,
        RequestContext ctx, CancellationToken ct = default);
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

/// <summary>Development context for Code, Sites, Stacks and the Build start
/// surface. Opens an agent conversation beside the active project with context
/// pills identifying selected files, specification and current project
/// revision; task header shows requested change and completion conditions; the
/// agent uses existing project instructions/configuration, and proposed changes
/// to them appear in the same review as affected work.</summary>
public sealed record DevelopmentContextFile(
    string FileId,
    string Path,
    string Revision);

public sealed record DevelopmentContextStartRequest(
    string ContextId,
    string ProjectId,
    string EntrySurface,
    string RequestedChange,
    IReadOnlyList<string> CompletionConditions,
    IReadOnlyList<DevelopmentContextFile> SelectedFiles,
    string Specification,
    string ProjectRevision,
    string ExistingInstructions,
    string ExistingConfiguration,
    string? SpecificationId = null,
    string? SpecificationRevision = null);

public sealed record DevelopmentContextPill(
    string PillId,
    string Kind,
    string ItemId,
    string Label,
    string Revision,
    string Icon,
    string Identity);

public sealed record DevelopmentTaskHeader(
    string Title,
    string RequestedChange,
    string CompletionConditionsLabel,
    IReadOnlyList<string> CompletionConditions,
    int CompletionConditionCount);

public sealed record DevelopmentConfigChangeRequest(
    string Kind,
    string ProposedContent,
    IReadOnlyList<string> AffectedWork);

public sealed record DevelopmentConfigProposal(
    string ProposalId,
    string Kind,
    string CurrentContent,
    string ProposedContent,
    string State,
    IReadOnlyList<string> AffectedWork,
    DateTimeOffset At);

public sealed record DevelopmentReviewView(
    string ReviewId,
    string ContextId,
    bool SameReview,
    string QueueEntryId,
    IReadOnlyList<DevelopmentConfigProposal> ProposedChanges,
    IReadOnlyList<string> AffectedWork,
    string Message,
    DateTimeOffset At);

public sealed record DevelopmentContextView(
    string ContextId,
    string ProjectId,
    string PrincipalId,
    string EntrySurface,
    string EntrySurfaceLabel,
    string ConversationId,
    string ConversationPosition,
    bool ConversationBesideActiveProject,
    string ProjectRevision,
    string RequestedChange,
    DevelopmentTaskHeader TaskHeader,
    IReadOnlyList<DevelopmentContextPill> ContextPills,
    string ExistingInstructions,
    string ExistingConfiguration,
    bool UsesExistingInstructions,
    bool UsesExistingConfiguration,
    string InstructionsSource,
    string ConfigurationSource,
    IReadOnlyList<DevelopmentConfigProposal> ProposedChanges,
    IReadOnlyList<string> AffectedWork,
    DevelopmentReviewView Review,
    string? Message,
    DateTimeOffset At);

public sealed record DevelopmentAgentContextTargetInput(
    string Kind,
    string ItemId,
    string Label,
    string Revision,
    string? Detail = null);

public sealed record DevelopmentAgentContextTargetView(
    string Kind,
    string ItemId,
    string Label,
    string Revision,
    string Identity,
    string Source,
    string? Detail);

public sealed record DevelopmentAgentPlacementView(
    string ContextId,
    string ProjectId,
    string PrincipalId,
    string TaskId,
    string EntrySurface,
    string EntrySurfaceLabel,
    string SharedEntryId,
    bool UsesSingleSharedEntry,
    string Position,
    bool IsDefaultApprovedPosition,
    bool IsSeparateMandatoryBar,
    string Icon,
    string IconPlacement,
    string PromptPlacement,
    IReadOnlyList<HavenComposerControl> ComposerControls,
    string PermissionLevel,
    string ConversationSettingsLocation,
    string ConversationId,
    string ConversationPosition,
    bool ConversationBesideActiveWork,
    string RequestedChange,
    IReadOnlyList<string> CompletionConditions,
    IReadOnlyList<DevelopmentAgentContextTargetView> ContextTargets,
    bool ExpandedExistingConversation,
    bool CreatedUnrelatedTask,
    bool SourceLinkRetained,
    string SourceLink,
    string Message,
    DateTimeOffset At);

public interface IDevelopmentContextService
{
    Task<DevelopmentContextView> StartAsync(DevelopmentContextStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentContextView> InspectAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentContextView> ProposeChangeAsync(string contextId, DevelopmentConfigChangeRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentReviewView> OpenReviewAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentAgentPlacementView> OpenAgentPlacementAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentAgentPlacementView> AddAgentContextTargetsAsync(string contextId,
        IReadOnlyList<DevelopmentAgentContextTargetInput> targets, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentAgentPlacementView> SelectAgentPermissionLevelAsync(string contextId, string permissionLevel,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentAgentPlacementView> OpenInSpacesAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default);
}

/// <summary>Development workspace review and verification. Changed files are
/// listed with the selected difference opened beside the conversation; Open
/// file navigates to the affected location; run/test controls expose actual
/// output in the project terminal or preview; proposed edits, saved changes,
/// commits and deployed versions have separate states; conflicting
/// contributions open conflict review before replacement; the result summary
/// links checks or identifies checks that could not run.</summary>
public sealed record DevelopmentChangeRequest(
    string FileId,
    string Path,
    string ChangeKind,
    string Diff,
    string AffectedLocation,
    string? ProposedContent = null);

public sealed record DevelopmentChangedFileView(
    string FileId,
    string Path,
    string ChangeKind,
    string Diff,
    string AffectedLocation,
    string Content,
    string ProposedEditState,
    string SavedChangeState,
    string CommitState,
    string? CommitId,
    string DeploymentState,
    string? DeployedVersion,
    bool Selected,
    AssumptionActionView OpenFileAction);

public sealed record DevelopmentRunControlView(
    string ControlId,
    string Label,
    string Icon,
    bool Enabled,
    string OutputSurface,
    string? Command,
    string ActualOutput,
    int? ExitCode,
    string OutputState,
    DateTimeOffset? At);

public sealed record DevelopmentTestControlView(
    string ControlId,
    string Label,
    string Icon,
    bool Enabled,
    string OutputSurface,
    string? Command,
    string ActualOutput,
    int? ExitCode,
    string OutputState,
    DateTimeOffset? At);

public sealed record DevelopmentWorkspaceView(
    string ContextId,
    string ProjectId,
    string ConversationId,
    string ConversationPosition,
    IReadOnlyList<DevelopmentChangedFileView> ChangedFiles,
    string? SelectedFileId,
    string? SelectedDiff,
    bool DiffBesideConversation,
    string? SelectedFileAffectedLocation,
    DevelopmentRunControlView RunControl,
    DevelopmentTestControlView TestControl,
    string? Message,
    DateTimeOffset At);

public sealed record DevelopmentOpenFileResult(
    string ContextId,
    string FileId,
    string Path,
    bool Navigated,
    string TargetLocation,
    string Message,
    DateTimeOffset At);

public sealed record DevelopmentConflictRequest(
    string FileId,
    string IncomingContributionId,
    string IncomingAuthor,
    string IncomingContent,
    string? IncomingRevision = null);

public sealed record DevelopmentConflictView(
    string ContextId,
    string ConflictId,
    string FileId,
    string Path,
    string CurrentContent,
    string IncomingContent,
    string IncomingAuthor,
    string State,
    bool ReplacementBlocked,
    bool ReviewOpened,
    IReadOnlyList<AssumptionActionView> Actions,
    string? Resolution,
    string Message,
    DateTimeOffset At);

public sealed record DevelopmentCheckRequest(
    string CheckId,
    string CheckName,
    string Outcome,
    string? Output = null,
    string? Link = null,
    string? CouldNotRunReason = null);

public sealed record DevelopmentCheckSummary(
    string CheckId,
    string CheckName,
    string Outcome,
    string? Output,
    string? Link,
    string? CouldNotRunReason);

public sealed record DevelopmentResultSummaryView(
    string ContextId,
    string SummaryId,
    IReadOnlyList<DevelopmentCheckSummary> Checks,
    IReadOnlyList<string> LinkedChecks,
    IReadOnlyList<string> CouldNotRunChecks,
    string Message,
    DateTimeOffset At);

public interface IDevelopmentReviewService
{
    Task<DevelopmentWorkspaceView> OpenWorkspaceAsync(string contextId, string? selectedFileId,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentWorkspaceView> ProposeEditAsync(string contextId, DevelopmentChangeRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentWorkspaceView> SelectFileAsync(string contextId, string fileId, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentOpenFileResult> OpenFileAsync(string contextId, string fileId, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentWorkspaceView> SaveChangeAsync(string contextId, string fileId, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentWorkspaceView> CommitChangeAsync(string contextId, string fileId, string commitId,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentWorkspaceView> DeployVersionAsync(string contextId, string fileId, string versionId,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentWorkspaceView> RecordControlAsync(string contextId, string controlId,
        string outputSurface, string? command, string actualOutput, int exitCode, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentConflictView> OpenConflictAsync(string contextId, DevelopmentConflictRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentConflictView> ResolveConflictAsync(string contextId, string conflictId, string resolution,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentResultSummaryView> RecordCheckResultAsync(string contextId, DevelopmentCheckRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentResultSummaryView> OpenResultSummaryAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentAgentWriteBoundaryView> CheckDataWriteAsync(string contextId,
        DevelopmentDataAgentWriteRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentStackAgentWriteResult> CheckStackWriteAsync(string contextId,
        DevelopmentStackAgentWriteRequest request, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Contextual-agent write boundaries that remain in force even when
/// the Agent has general write authority. Data requires exact-action
/// approval matching action, target, payload and revision. Stacks retains its
/// root and Freeze boundaries and refuses writes outside the root or inside a
/// frozen boundary.</summary>
public sealed record DevelopmentExactActionApproval(
    string ApprovalRef,
    string ApprovedAction,
    string ApprovedTarget,
    string ApprovedPayload,
    string ApprovedTargetRevision);

public sealed record DevelopmentDataAgentWriteRequest(
    string Action,
    string Target,
    string Payload,
    string TargetRevision,
    bool AgentHasGeneralWriteAuthority = true,
    DevelopmentExactActionApproval? Approval = null);

public sealed record DevelopmentAgentWriteBoundaryView(
    string ContextId,
    string Kind,
    string Action,
    string Target,
    string TargetRevision,
    bool AgentHasGeneralWriteAuthority,
    bool RequiresExactActionApproval,
    bool ExactActionApprovalMatched,
    string? ApprovalRef,
    string State,
    bool Allowed,
    string? Reason,
    string Message,
    DateTimeOffset At);

public sealed record DevelopmentStackAgentWriteRequest(
    string Action,
    string Target,
    string TargetRevision,
    string StackRoot,
    IReadOnlyList<string> FreezeBoundaries,
    bool AgentHasGeneralWriteAuthority = true);

public sealed record DevelopmentStackAgentWriteResult(
    string ContextId,
    string Action,
    string Target,
    string StackRoot,
    IReadOnlyList<string> FreezeBoundaries,
    bool AgentHasGeneralWriteAuthority,
    bool WithinRoot,
    bool HitsFreezeBoundary,
    bool RootBoundaryEnforced,
    bool FreezeBoundaryEnforced,
    string State,
    bool Allowed,
    string? Reason,
    string Message,
    DateTimeOffset At);

/// <summary>Design inputs for a development task. Visual Planning keeps the
/// selected interface proposal available from the task's design view;
/// In-Depth Plan keeps the complete specification beside the implementation
/// plan; Ping Pong retains the user's supplied design or scaffold as an
/// identified source; an implementation change departing from an accepted
/// design identifies the affected requirement and unresolved decision before
/// dependent work is treated as complete.</summary>
public sealed record DevelopmentVisualInterfaceProposalRequest(
    string ProposalId,
    string Title,
    string Proposal,
    string Revision,
    string? ChangeNote = null,
    string? ThumbnailKind = null,
    string? ThumbnailReference = null);

public sealed record DevelopmentVisualPlanningView(
    string Mode,
    string ViewId,
    string SelectedProposalId,
    string Title,
    string Proposal,
    string Revision,
    bool Selected,
    bool AvailableFromDesignView,
    string Source,
    string? ChangeNote,
    DateTimeOffset At);

public sealed record DevelopmentVisualProposalCardView(
    string ProposalId,
    string Title,
    string Proposal,
    string Revision,
    string ThumbnailKind,
    string ThumbnailReference,
    string Label,
    bool Selected,
    bool AccentOutline,
    string? ChangeNote);

public sealed record DevelopmentVisualPlanningDetailView(
    string ContextId,
    string DesignViewId,
    string Mode,
    IReadOnlyList<DevelopmentVisualProposalCardView> Proposals,
    bool SelectableProposals,
    bool SelectedProposalHasAccentOutline,
    bool ProposalCardsStayVisible,
    string SelectedProposalId,
    string SelectedTitle,
    string SelectedProposal,
    string SelectedRevision,
    bool SelectedRetainedWithTask,
    string DecisionsAndRevisions,
    bool DecisionsAndRevisionsEditable,
    bool PlanningNotesSaved,
    DateTimeOffset? PlanningNotesSavedAt,
    string SavePlanningNotesLabel,
    string SavePlanningNotesIcon,
    string OpenGenerativeUiStudyLabel,
    string GenerativeUiStudyIcon,
    bool SaveAndOpenControlsStayVisible,
    string WindowOutline,
    string Layout,
    string Message,
    DateTimeOffset At);

public sealed record DevelopmentVisualPlanningNotesRequest(
    string DecisionsAndRevisions,
    string? SelectedProposalId = null);

public sealed record DevelopmentGenerativeUiStudyView(
    string StudyId,
    string ContextId,
    string Mode,
    string SelectedProposalId,
    string SelectedTitle,
    string SelectedProposal,
    string SelectedRevision,
    string ThumbnailKind,
    string ThumbnailReference,
    string DecisionsAndRevisions,
    bool RetainsSelectedComposition,
    bool RetainsDecisions,
    bool OpensBeforeImplementation,
    bool ImplementationStarted,
    string WindowLayout,
    string Message,
    DateTimeOffset At);

public sealed record DevelopmentInDepthPlanRequest(
    string SpecificationId,
    string SpecificationRevision,
    string CompleteSpecification,
    string ImplementationPlanId,
    string ImplementationPlanRevision,
    string ImplementationPlan);

public sealed record DevelopmentInDepthPlanView(
    string Mode,
    string SpecificationId,
    string SpecificationRevision,
    string CompleteSpecification,
    string ImplementationPlanId,
    string ImplementationPlanRevision,
    string ImplementationPlan,
    bool SpecificationBesideImplementationPlan,
    bool CompleteSpecificationAvailable,
    DateTimeOffset At);

public sealed record DevelopmentPingPongSourceRequest(
    string SourceId,
    string SourceKind,
    string Content,
    string Revision);

public sealed record DevelopmentPingPongSourceView(
    string Mode,
    string SourceId,
    string SourceKind,
    string SourceIdentity,
    string Content,
    string Revision,
    string SuppliedByPrincipalId,
    string SuppliedBy,
    string Origin,
    bool Retained,
    bool IdentifiedSource,
    DateTimeOffset At);

public sealed record DevelopmentPingPongContributionView(
    string ContributionId,
    string Kind,
    string Author,
    string Text,
    DateTimeOffset At,
    bool AuthorAboveText,
    bool TimestampBelowText,
    string TimestampStyle,
    bool HasShortVerticalRule,
    int Sequence,
    bool FromRetainedSource);

public sealed record DevelopmentPingPongDetailView(
    string ContextId,
    string DesignViewId,
    string Mode,
    string Phase,
    string Icon,
    string IconLayout,
    string Description,
    string ContributionFieldLabel,
    string ActiveContribution,
    bool FullWidthMultilineField,
    bool FieldBelowDescriptionAndEnablement,
    string HandOverButtonLabel,
    string HandOverButtonIcon,
    bool HandOverBelowField,
    bool HandOverEnabled,
    IReadOnlyList<DevelopmentPingPongContributionView> ExchangeHistory,
    bool ContributionsRetained,
    bool LaterContributionsDoNotOverwrite,
    string Message,
    DateTimeOffset At);

public sealed record DevelopmentPingPongHandoverRequest(
    string Contribution,
    string? ContributionId = null,
    string? Author = null);

public sealed record DevelopmentPingPongHandoverView(
    string ContextId,
    string Phase,
    string ContributionId,
    string Author,
    DateTimeOffset ContributedAt,
    string Contribution,
    bool HandedOver,
    bool PhaseMovedToAgentDevelopment,
    IReadOnlyList<DevelopmentPingPongContributionView> ExchangeHistory,
    string Message,
    DateTimeOffset At);

public sealed record DevelopmentDesignAcceptanceRequest(
    string DesignId,
    string DesignRevision,
    string Summary,
    IReadOnlyList<string> AcceptedRequirements);

public sealed record DevelopmentAcceptedDesignView(
    string DesignId,
    string DesignRevision,
    string Summary,
    IReadOnlyList<string> AcceptedRequirements,
    string AcceptedByPrincipalId,
    DateTimeOffset AcceptedAt);

public sealed record DevelopmentImplementationChangeRequest(
    string ChangeId,
    string Description,
    string? AcceptedDesignId,
    bool DepartsFromAcceptedDesign,
    string? AffectedRequirementId = null,
    string? UnresolvedDecisionId = null,
    string? UnresolvedDecision = null,
    IReadOnlyList<string>? DependentWork = null);

public sealed record DevelopmentImplementationChangeView(
    string ChangeId,
    string Description,
    string? AcceptedDesignId,
    string? AcceptedDesignRevision,
    bool DepartsFromAcceptedDesign,
    string? AffectedRequirementId,
    string? UnresolvedDecisionId,
    string? UnresolvedDecision,
    IReadOnlyList<string> DependentWork,
    bool DependentWorkBlocked,
    string DependentWorkState,
    bool UnresolvedDecisionResolved,
    string? DecisionResolution,
    bool CanTreatDependentWorkComplete,
    string Message,
    DateTimeOffset At);

public sealed record DevelopmentDesignInputsView(
    string ContextId,
    string ProjectId,
    string PrincipalId,
    string TaskId,
    string DesignViewId,
    DevelopmentVisualPlanningView? VisualPlanningView,
    DevelopmentInDepthPlanView? InDepthPlanView,
    IReadOnlyList<DevelopmentPingPongSourceView> PingPongSources,
    IReadOnlyList<DevelopmentAcceptedDesignView> AcceptedDesigns,
    IReadOnlyList<DevelopmentImplementationChangeView> ImplementationChanges,
    IReadOnlyList<string> BlockedDependentWork,
    string Message,
    DateTimeOffset At);

public interface IDevelopmentDesignInputsService
{
    Task<DevelopmentDesignInputsView> OpenDesignViewAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentDesignInputsView> SelectVisualInterfaceProposalAsync(string contextId,
        DevelopmentVisualInterfaceProposalRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentDesignInputsView> RecordInDepthPlanAsync(string contextId,
        DevelopmentInDepthPlanRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentDesignInputsView> RetainPingPongSourceAsync(string contextId,
        DevelopmentPingPongSourceRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentDesignInputsView> AcceptDesignAsync(string contextId,
        DevelopmentDesignAcceptanceRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentImplementationChangeView> RecordImplementationChangeAsync(string contextId,
        DevelopmentImplementationChangeRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentDesignInputsView> ResolveDesignDecisionAsync(string contextId, string changeId,
        string resolution, RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentVisualPlanningDetailView> OpenVisualPlanningDetailAsync(string contextId,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentVisualPlanningDetailView> SaveVisualPlanningNotesAsync(string contextId,
        DevelopmentVisualPlanningNotesRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentGenerativeUiStudyView> OpenGenerativeUiStudyAsync(string contextId,
        RequestContext ctx, CancellationToken ct = default);
    Task<DevelopmentPingPongDetailView> OpenPingPongDetailAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default);
    Task<DevelopmentPingPongHandoverView> HandOverToAgentAsync(string contextId,
        DevelopmentPingPongHandoverRequest request, RequestContext ctx, CancellationToken ct = default);
}
