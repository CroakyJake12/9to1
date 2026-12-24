namespace NineToOne.V10.Contracts;

/// <summary>Stacks project domains, protected boundaries, freeze inspection
/// and thaw, conflict identity/comparison and resolution outcomes.</summary>
public sealed record StacksSectionRequest();

public sealed record StacksCapabilityOwnerView(
    string CapabilityId,
    string Label,
    string OwnerService,
    bool Registered);

public sealed record StacksSectionView(
    string SectionId,
    string Title,
    string Introduction,
    IReadOnlyList<StacksCapabilityOwnerView> Capabilities,
    bool StacksOwnsHistoryAndBranchFreeze,
    bool CreatesAnotherAuthoringOrFileAuthority,
    bool EveryNamedCapabilityHasRegisteredOwner,
    bool IntroducesUnregisteredCompetingCapability,
    bool IntroducesCompetingAuthority,
    string Message,
    DateTimeOffset At);

public sealed record StacksDomainInput(
    string DomainId,
    string Name,
    string Kind,
    string? ParentId = null,
    int LocalChanges = 0,
    int IncomingChanges = 0);

public sealed record StacksQueuedChange(
    string ChangeId,
    string Description,
    string UpstreamRevision,
    string WaitingState);

public sealed record StacksDescendantInput(
    string DomainId,
    string Name,
    string Relation,
    bool InheritsFreeze,
    string EffectiveState,
    bool NewlyCreated = false);

public sealed record StacksBoundaryInput(
    string BoundaryId,
    string ResourceId,
    string ResourceName,
    string Kind,
    string? TargetDomainId = null,
    IReadOnlyList<StacksDescendantInput>? Descendants = null,
    string CreatedBy = "Owner",
    string Revision = "1",
    string? ExpiryCondition = null,
    string NewDescendantsTreatment = "Inherit Freeze",
    string Reason = "",
    IReadOnlyList<StacksQueuedChange>? QueuedChanges = null);

public sealed record StacksConflictInput(
    string ConflictId,
    string FilePath,
    string? DomainId = null,
    string ProposedResolutionDescription = "Keep local change and apply incoming change",
    string BaseRevision = "base-1",
    string LocalRevision = "local-1",
    string IncomingRevision = "incoming-1",
    string LocalContent = "",
    string ProposedContent = "",
    string? ProposalExplanation = null,
    bool ValidationPassed = true,
    string? ValidationResult = null,
    IReadOnlyList<string>? ValidationChecks = null,
    IReadOnlyList<string>? UnresolvedMarkers = null,
    string? ProtectedBoundaryName = null);

public sealed record StacksProjectCreateRequest(
    string ProjectId,
    string ProjectName,
    string MainBranch = "main",
    string MainBranchProtectionLabel = "Protected branch",
    string HeaderReviewState = "Review pending",
    IReadOnlyList<StacksDomainInput>? Domains = null,
    IReadOnlyList<StacksBoundaryInput>? Boundaries = null,
    IReadOnlyList<StacksConflictInput>? Conflicts = null);

public sealed record StacksWorkspaceRequest(
    string ProjectId,
    string? ActiveDomainId = null);

public sealed record StacksDomainRowView(
    string DomainId,
    string Name,
    string Kind,
    string? ParentId,
    string? ParentName,
    int Depth,
    IReadOnlyList<string> Ancestry,
    string Identity,
    bool Selected,
    bool RetainsOwnIdentityAndAncestry);

public sealed record StacksBoundaryView(
    string BoundaryId,
    string ResourceId,
    string ResourceName,
    string Kind,
    string Icon,
    string Label,
    string RestrictionName,
    string? TargetDomainId,
    bool IsFrozen,
    bool SelectingFreezeOpensTargetAndDescendantScope,
    bool AgentInstructionOrDescendantEditCannotBypass,
    bool OrdinaryFilesOutsideRemainEditable);

public sealed record StacksCurrentDomainCardView(
    string DomainId,
    string Name,
    string DomainType,
    string? ParentName,
    int LocalChangeCount,
    int IncomingChangeCount,
    bool ActiveBadge,
    bool RepeatsActiveDomain);

public sealed record StacksWorkspaceView(
    string SectionId,
    string Title,
    string ProjectId,
    string ProjectName,
    string HeaderReviewState,
    string ViewHistoryLabel,
    string ViewHistoryIcon,
    string ReviewChangesLabel,
    string ReviewChangesIcon,
    string ProjectSelector,
    string MainBranch,
    string MainBranchProtectionLabel,
    IReadOnlyList<StacksDomainRowView> DomainRows,
    string? ActiveDomainId,
    bool ActiveDomainSelectedRowTreatment,
    StacksCurrentDomainCardView CurrentDomainCard,
    IReadOnlyList<StacksBoundaryView> Boundaries,
    bool BoundariesFollowCurrentDomainCard,
    bool RootAndFrozenAreSeparatelyNamedRestrictions,
    int ConflictCount,
    bool HasConflicts,
    string Message,
    DateTimeOffset At);

public sealed record StacksFreezeDetailsRequest(
    string ProjectId,
    string BoundaryId,
    bool HasManagementPermission = true);

public sealed record StacksDescendantScopeRowView(
    string DomainId,
    string Name,
    string Relation,
    string EffectiveState,
    bool InheritsFreeze,
    bool NewlyCreated);

public sealed record StacksFreezeDetailsView(
    bool IsOpen,
    string ProjectId,
    string BoundaryId,
    string ResourceName,
    bool RetainsProjectSidebar,
    bool ReplacesMainReviewArea,
    string BoundaryDetailsCaption,
    string FrozenBadge,
    string CloseLabel,
    string CloseIcon,
    string Breadcrumb,
    string ScopeParent,
    IReadOnlyList<StacksDescendantScopeRowView> ScopeRows,
    bool WiderScopeAreaLeft,
    bool PolicyAndHistoryRight,
    bool CloseReturnsToExistingReviewWithoutThawingOrChangingBoundary,
    bool TableIdentifiesScopeParentDescendantsAndNeighbours,
    bool SupportingSentenceDistinguishesNamedSubtreeFreezeFromEveryFileInActiveLeaf,
    string SupportingSentence,
    string CreatedBy,
    string Revision,
    string? ExpiryCondition,
    bool HasOptionalExpiryCondition,
    string NewDescendantsTreatment,
    string ReasonLabel,
    string Reason,
    string EditScopeLabel,
    bool EditingRequiresManagementPermission,
    bool HasManagementPermission,
    bool CanEditScope,
    bool CanRequestThaw,
    IReadOnlyList<StacksQueuedChange> QueuedUpstreamChanges,
    int QueuedChangeCount,
    string ViewHistoryLabel,
    string ReviewThawLabel,
    bool ExplicitActions,
    bool ThawOrExpiryRechecksActiveWorkAndQueuedChanges,
    bool RequestingThawAppliesChanges,
    bool RequestingThawReportsChangesCompleted,
    string Message,
    DateTimeOffset At);

public sealed record StacksFreezeReconcileRequest(
    string ProjectId,
    string BoundaryId,
    bool IsExpiry = false,
    bool ManagementPermission = true,
    bool ActiveWorkRechecked = true,
    bool QueuedChangesRechecked = true);

public sealed record StacksFreezeReconcileView(
    bool Requested,
    bool IsExpiry,
    bool HasManagementPermission,
    bool RechecksActiveWork,
    bool RechecksQueuedChanges,
    bool AppliesQueuedChanges,
    bool ReportsQueuedChangesCompleted,
    string State,
    string Message,
    DateTimeOffset At);

public sealed record StacksConflictRequest(
    string ProjectId,
    string? ConflictId = null,
    string? ActiveDomainId = null,
    bool Narrow = false);

public sealed record StacksPaneLineView(
    int LineNumber,
    string Text,
    bool Removed,
    bool Added,
    string? TintBackground,
    bool EdgeMarker,
    bool Monospace);

public sealed record StacksComparePaneView(
    string Heading,
    bool LineNumberedMonospace,
    IReadOnlyList<StacksPaneLineView> Lines,
    string? Explanation,
    string? AvailabilityNote);

public sealed record StacksConflictView(
    string ProjectId,
    string ConflictId,
    string ActiveDomainId,
    string AlertIcon,
    int ConflictCount,
    string FileName,
    int AddedLines,
    int RemovedLines,
    string LinesBadge,
    string ReviewHeading,
    string ProposedResolutionDescription,
    string BaseRevision,
    string LocalRevision,
    string IncomingRevision,
    string ResolutionDetailsLabel,
    string ResolutionDetailsIcon,
    bool ResolutionDetailsOpensSourceAndDependencyScope,
    bool IdentifiersRemainAttachedDuringReview,
    bool SelectingDifferentDomainSilentlyRetargetsProposal,
    StacksComparePaneView LocalPane,
    StacksComparePaneView ProposedPane,
    bool TwoEqualSourcePanes,
    bool LocalLeftProposedRight,
    bool EachPaneOwnHeadingAndLineNumberedMonospace,
    bool RemovedAndAddedTintedWithEdgeMarkers,
    bool LocalRemainsAvailableUntilMergeCommitted,
    string? ProposalExplanation,
    string ExactConflictingFile,
    bool NarrowPanesStackVertically,
    bool RetainsHorizontalSourceScrolling,
    bool AltersSourceText,
    bool ProtectedBoundaryNoticeVisible,
    string? ProtectedBoundaryName,
    string ValidationStateDot,
    string ValidationResult,
    IReadOnlyList<string> ValidationChecks,
    string? ValidationSchemaCheck,
    string? ProtectedScopesCheck,
    string? UnresolvedMarkersCheck,
    IReadOnlyList<string> UnresolvedMarkers,
    IReadOnlyList<string> BottomActions,
    bool RejectOnLeft,
    bool AcceptWithoutMergingBeforeAcceptAndMerge,
    bool AcceptAndMergeFilledWithBranchMergeIcon,
    string BranchMergeIcon,
    string OutcomeState,
    bool CommitState,
    bool PushState,
    bool MergeState,
    bool DeploymentState,
    bool StatesNotInferredFromClosingReview,
    string Message,
    DateTimeOffset At);

public sealed record StacksConflictResolveRequest(
    string ProjectId,
    string ConflictId,
    string Outcome,
    bool Authorised = true,
    bool ValidationPassed = true,
    bool MergeAuthorised = true);

public sealed record StacksConflictResolutionView(
    string ProjectId,
    string ConflictId,
    string Outcome,
    bool RejectRetainsOriginalSource,
    bool AcceptWithoutMergingSavesReviewedResolution,
    bool AcceptAndMergeCommitsAndMerges,
    bool MergeOnlyWhenAuthorisedAndValid,
    bool Authorised,
    bool ValidationPassed,
    bool CommitState,
    bool PushState,
    bool MergeState,
    bool DeploymentState,
    bool StatesNotInferredFromClosingReview,
    bool ReviewedResolutionSavedForLaterUse,
    string State,
    string Message,
    DateTimeOffset At);

public interface IStacksService
{
    Task<StacksSectionView> GetStacksSectionAsync(StacksSectionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<StacksWorkspaceView> CreateProjectAsync(StacksProjectCreateRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<StacksWorkspaceView> OpenWorkspaceAsync(StacksWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<StacksFreezeDetailsView> OpenFreezeDetailsAsync(StacksFreezeDetailsRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<StacksFreezeReconcileView> ReconcileFreezeAsync(StacksFreezeReconcileRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<StacksConflictView> OpenConflictAsync(StacksConflictRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<StacksConflictResolutionView> ResolveConflictAsync(StacksConflictResolveRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
