namespace NineToOne.V10.Contracts;

public sealed record ResourceTypeDescriptor(
    string Type,
    string SchemaVersion,
    string CodecId,
    string Owner,
    IReadOnlyList<string> IndexedFields,
    IReadOnlyList<string> Capabilities);

public sealed record RegisterResourceRequest(
    ResourceRef Ref,
    string Title,
    string FormatType,
    string FormatVersion,
    string CodecId,
    Classification Classification,
    string? Content = null,
    string? ProvenanceRecordId = null,
    IReadOnlyDictionary<string, string>? Metadata = null,
    IReadOnlyList<string>? Labels = null);

public sealed record ResourceRecord(
    ResourceRef Ref,
    string Title,
    string FormatType,
    string FormatVersion,
    string CodecId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ModifiedAt,
    PrincipalRef CreatedBy,
    PrincipalRef ModifiedBy,
    Classification Classification,
    string Lifecycle,
    string IndexState,
    string? ProvenanceRecordId = null,
    string? Content = null,
    string ContentHash = "",
    IReadOnlyDictionary<string, string>? Metadata = null,
    IReadOnlyList<string>? Labels = null,
    IReadOnlyList<string>? RetentionExceptions = null);

public sealed record ResolvedResource(
    ResourceAvailability Availability,
    ResourceRecord? Resource = null,
    ResourceRevision? CurrentRevision = null,
    string? Message = null);

public sealed record ResourceRevision(string Revision, string? ParentRevision);

public sealed record ChangeSet(
    string Message,
    string? Content = null,
    IReadOnlyDictionary<string, string>? Metadata = null,
    string? ContentHash = null,
    string? ProvenanceRecordId = null,
    string? Title = null);

public sealed record CommitReceipt(
    ResourceRef Ref,
    string Revision,
    string? ParentRevision,
    DateTimeOffset At,
    bool Created,
    string ContentHash);

public sealed record RevisionRecord(
    string Revision,
    string? ParentRevision,
    DateTimeOffset CreatedAt,
    PrincipalRef CreatedBy,
    string Message,
    string ContentHash,
    string? ProvenanceRecordId);

public sealed record LifecycleReceipt(
    string ReceiptId,
    ResourceRef Ref,
    string Lifecycle,
    DateTimeOffset At,
    bool Recoverable);

public sealed record CopyReceipt(
    string ReceiptId,
    ResourceRef Source,
    ResourceRef Target,
    string Mode,
    DateTimeOffset At);

public sealed record RetentionCheck(bool Allowed, string? Reason = null, bool LegalHold = false);

public interface IRetentionGuard
{
    Task<RetentionCheck> CheckDeleteAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default);
}

public interface IResourceRegistry
{
    Task<ResourceTypeDescriptor> RegisterTypeAsync(ResourceTypeDescriptor descriptor, RequestContext ctx, CancellationToken ct = default);
    Task<ResourceRecord> RegisterAsync(RegisterResourceRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ResolvedResource> ResolveAsync(ResourceRef reference, RequestContext ctx, CancellationToken ct = default);
    Task<CommitReceipt> CommitAsync(ResourceRef reference, string? expectedRevision, ChangeSet change, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<RevisionRecord>> HistoryAsync(ResourceRef reference, RequestContext ctx, CancellationToken ct = default);
    Task<CommitReceipt> RestoreRevisionAsync(ResourceRef reference, string toRevision, RequestContext ctx, CancellationToken ct = default);
    Task SetIndexStateAsync(ResourceRef reference, string indexState, RequestContext ctx, CancellationToken ct = default);
    Task SetLifecycleAsync(ResourceRef reference, string lifecycle, string? expectedRevision, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ResourceRecord>> ListAsync(Scope scope, RequestContext ctx, CancellationToken ct = default);
}

public interface IFileService
{
    Task<IReadOnlyList<ResourceRecord>> ListAsync(ResourceRef container, RequestContext ctx, CancellationToken ct = default);
    Task<ResourceRecord> CreateAsync(ResourceRef parent, string name, string kind, string content, RequestContext ctx, CancellationToken ct = default);
    Task<ResolvedResource> MoveAsync(ResourceRef resource, ResourceRef targetContainer, string expectedRevision, RequestContext ctx, CancellationToken ct = default);
    Task<CopyReceipt> CopyAsync(ResourceRef resource, ResourceRef targetContainer, bool fork, RequestContext ctx, CancellationToken ct = default);
    Task<LifecycleReceipt> TrashAsync(ResourceRef resource, string expectedRevision, RequestContext ctx, CancellationToken ct = default);
    Task<LifecycleReceipt> RestoreFromTrashAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default);
    Task<LifecycleReceipt> DeleteAsync(ResourceRef resource, string expectedRevision, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>An explicit open request: a canonical resource or provider-qualified reference, the owning
/// application, its revision policy, the requested view/edit mode and whether the user is opening the
/// original, following a reference or making an independent copy.</summary>
public sealed record OpenResourceRequest(
    string Owner,
    string RevisionPolicy,
    string ViewMode,
    string Intent,
    ResourceRef? Resource = null,
    string? ProviderReference = null,
    string? Revision = null,
    string? ReferenceId = null,
    ResourceRef? CopyDestination = null);

public sealed record OpenOwnerOffer(string Kind, string Action, string Description);

public sealed record OpenResourceResult(
    string Outcome,
    string Intent,
    string ViewMode,
    string RevisionPolicy,
    ResourceRef? Target,
    ResourceRef? OriginalTarget,
    string? Revision,
    string? Owner = null,
    string? ReferenceId = null,
    string? ProviderReference = null,
    bool RetainsSourceLink = false,
    CopyReceipt? Copy = null,
    string? Message = null,
    IReadOnlyList<OpenOwnerOffer>? Offers = null);

public interface IResourceOpenService
{
    Task<OpenResourceResult> OpenAsync(OpenResourceRequest request, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>An export plan identifies the exact source revisions, format, range, options and
/// destination before any generated output is started.</summary>
public sealed record ExportPlanRequest(
    IReadOnlyList<ResourceRef> Sources,
    string Format,
    string Destination,
    string? Range = null,
    IReadOnlyDictionary<string, string>? Options = null,
    bool IncludeHistory = false);

public sealed record ExportSourceSnapshot(
    ResourceRef Source,
    string? Revision,
    bool Available,
    bool Denied = false,
    string? Reason = null);

public sealed record ExportPlan(
    string PlanId,
    string State,
    string Format,
    string? Range,
    IReadOnlyDictionary<string, string> Options,
    string Destination,
    bool IncludeHistory,
    IReadOnlyList<ExportSourceSnapshot> Sources,
    DateTimeOffset CreatedAt);

public sealed record ExportOutput(
    string OutputId,
    string PlanId,
    string State,
    bool Exists,
    string? Path,
    string Format,
    string? Range,
    string Destination,
    IReadOnlyDictionary<string, string> Options,
    IReadOnlyList<ExportSourceSnapshot> IntendedSources,
    bool RequiresRefresh = false,
    string? Message = null);

public sealed record ExportDownload(bool Available, string? Path, string? Message = null);

public interface IExportService
{
    Task<ExportPlan> PlanAsync(ExportPlanRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ExportPlan> InspectPlanAsync(string planId, RequestContext ctx, CancellationToken ct = default);
    Task<ExportOutput> StartAsync(string planId, RequestContext ctx, CancellationToken ct = default);
    Task<ExportOutput> RetryAsync(string outputId, bool refreshSources, RequestContext ctx, CancellationToken ct = default);
    Task<ExportDownload> DownloadAsync(string outputId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Editable draft over an owning resource. Saving first updates a recoverable draft
/// and then commits through the owning resource registry; a local save never claims a remote upload.</summary>
public sealed record EditResourceDraftRequest(
    ResourceRef Resource,
    string Content,
    string? BaseRevision = null,
    string? Title = null);

public sealed record ResourceDraft(
    string DraftId,
    string PrincipalId,
    ResourceRef Resource,
    string? BaseRevision,
    string Content,
    string? Title,
    string State,
    string SaveState,
    string SyncState,
    string? CommittedRevision,
    string? LastError,
    DateTimeOffset UpdatedAt);

public sealed record DraftConflict(
    string? BaseRevision,
    string LocalContent,
    string? IncomingRevision,
    string? IncomingContent);

public sealed record DraftSaveOffer(string Kind, string Action, string Description, string? DestinationOwner = null);

public sealed record DraftSaveResult(
    string Outcome,
    ResourceDraft Draft,
    string SaveState,
    string SyncState,
    DraftConflict? Conflict = null,
    bool RetryAvailable = false,
    bool DraftRetained = true,
    IReadOnlyList<DraftSaveOffer>? Offers = null,
    string? Message = null,
    ResourceRecord? Committed = null);

public sealed record ResourceDraftOpen(
    ResourceDraft? Draft,
    bool RecoverableWork,
    string? CurrentRevision,
    string? DraftBaseRevision,
    bool RequiresReconciliation,
    bool OverwroteNewerCommittedVersion);

public interface IDraftSaveService
{
    Task<ResourceDraft> EditAsync(EditResourceDraftRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ResourceDraftOpen> ReopenAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default);
    Task<DraftSaveResult> SaveAsync(string draftId, RequestContext ctx, CancellationToken ct = default);
    Task<DraftSaveResult> SaveCopyAsync(string draftId, string destinationOwner, string? title, RequestContext ctx, CancellationToken ct = default);
    Task<DraftSaveResult> MarkSyncedAsync(string draftId, string syncOperationId, RequestContext ctx, CancellationToken ct = default);
    Task<ResourceDraft> DiscardAsync(string draftId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Host composition for one owning app. Hosted views omit Haven-supplied browser
/// chrome; standalone compositions provide the controls needed to use the same app independently.</summary>
public sealed record HostComposition(
    string CompositionId,
    string AppId,
    string Mode,
    bool BrowserTabs,
    bool AddressBar,
    bool ProfileControls,
    bool ModelSelector,
    IReadOnlyList<string> ProvidedControls,
    IReadOnlyList<string> OmittedHavenChrome);

public sealed record OpenHostViewRequest(
    string AppId,
    string Mode,
    ResourceRef? Resource = null,
    string? RunId = null);

public sealed record HostView(
    string ViewId,
    string CompositionId,
    string AppId,
    string Mode,
    string DocumentId,
    ResourceRef? Resource,
    string RunId,
    string ServiceStateId,
    string State,
    bool CopiedDocument,
    bool ResubmittedRun,
    DateTimeOffset OpenedAt,
    DateTimeOffset UpdatedAt);

public interface IHostCompositionService
{
    Task<HostComposition> ResolveCompositionAsync(string appId, string mode, RequestContext ctx, CancellationToken ct = default);
    Task<HostView> OpenViewAsync(OpenHostViewRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<HostView> DetachAsync(string viewId, RequestContext ctx, CancellationToken ct = default);
    Task<HostView> ReattachAsync(string viewId, string mode, RequestContext ctx, CancellationToken ct = default);
    Task<HostView> InspectViewAsync(string viewId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Synchronisation operations retain their operation identity, pinned source and local
/// base revisions, content hash, transfer state and conflict evidence. Queued, transferred and
/// confirmed are separate; reconnect reconciles confirmed work before retry, duplicates never
/// duplicate content and a stale update never displaces a newer local revision.</summary>
public sealed record SyncOperationRequest(
    string OperationId,
    string ParticipantId,
    ResourceRef Resource,
    string Content,
    string? SourceRevision = null,
    string? BaseRevision = null);

public sealed record SyncConflictEvidence(
    ResourceRef Resource,
    string? BaseRevision,
    string? LocalRevision,
    string? LocalContent,
    string? IncomingRevision,
    string? IncomingContent,
    string Message);

public sealed record SyncOperation(
    string OperationId,
    string ParticipantId,
    ResourceRef Resource,
    string? SourceRevision,
    string? BaseRevision,
    string Content,
    string ContentHash,
    string State,
    string? ConfirmedRevision,
    string? Message,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<SyncConflictEvidence>? Conflicts = null,
    bool Duplicate = false);

public sealed record SyncReconnectResult(
    string Outcome,
    string ParticipantId,
    IReadOnlyList<string> ConfirmedOperationIds,
    IReadOnlyList<string> RetryOperationIds,
    IReadOnlyList<SyncConflictEvidence> Conflicts,
    DateTimeOffset At);

public interface ISyncOperationService
{
    Task<SyncOperation> QueueAsync(SyncOperationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<SyncOperation> TransferAsync(string operationId, RequestContext ctx, CancellationToken ct = default);
    Task<SyncOperation> ConfirmAsync(string operationId, RequestContext ctx, CancellationToken ct = default);
    Task<SyncOperation> InspectAsync(string operationId, RequestContext ctx, CancellationToken ct = default);
    Task<SyncReconnectResult> ReconnectAsync(string participantId, IReadOnlyList<string> confirmedOperationIds, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Device pairing and account scope: pairing keeps an authenticated device identity,
/// trust record and explicit declared capabilities; personal and organisation scopes stay separate,
/// and a paired/reachable device never automatically exposes files, memory, models or desktop control.</summary>
public sealed record DevicePairingRequest(
    string DeviceId,
    string Kind,
    string DisplayName,
    IReadOnlyList<string> Capabilities);

public sealed record DeviceScopeGrant(
    string ScopeId,
    string DeviceId,
    string Domain,
    string ScopeKind,
    string ResourceOwner,
    IReadOnlyList<string> Capabilities,
    string State,
    DateTimeOffset GrantedAt);

public sealed record DeviceTrustRecord(
    string DeviceId,
    string Kind,
    string DisplayName,
    string TrustState,
    string? BoundPrincipalId,
    IReadOnlyList<string> DeclaredCapabilities,
    IReadOnlyList<DeviceScopeGrant> Grants,
    DateTimeOffset PairedAt,
    DateTimeOffset? RevokedAt = null,
    string? RevocationReason = null);

public sealed record DeviceScopeGrantRequest(
    string DeviceId,
    string Domain,
    string ScopeKind,
    string ResourceOwner,
    IReadOnlyList<string> Capabilities);

public sealed record DeviceAccessRequest(
    string DeviceId,
    string Domain,
    string ScopeKind,
    string ResourceOwner,
    string Capability);

public sealed record DeviceAccessDecision(
    bool Allowed,
    string Reason,
    string? ScopeId = null,
    string? Message = null);

public interface IDeviceScopeService
{
    Task<DeviceTrustRecord> PairAsync(DevicePairingRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DeviceTrustRecord> InspectAsync(string deviceId, RequestContext ctx, CancellationToken ct = default);
    Task<DeviceScopeGrant> GrantScopeAsync(DeviceScopeGrantRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DeviceAccessDecision> AuthorizeAsync(DeviceAccessRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DeviceTrustRecord> RevokeAsync(string deviceId, string reason, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>An AI-proposed mutation identifies its target, expected revision, affected changes
/// and originating run. Review shows before/proposed content before Apply; Reject preserves the
/// source. Data mutations always require review per mutation, even under a Take actions preference.</summary>
public sealed record AiProposalChangeRequest(string Kind, string After);

public sealed record AiAffectedChange(string ChangeId, string Kind, string Before, string After);

public sealed record AiProposalRequest(
    ResourceRef Target,
    string ExpectedRevision,
    string OriginatingRunId,
    IReadOnlyList<AiProposalChangeRequest> Changes,
    string? ProposedTitle = null,
    bool DataMutation = false);

public sealed record AiMutationProposal(
    string ProposalId,
    ResourceRef Target,
    string ExpectedRevision,
    string OriginatingRunId,
    string State,
    string? ProposedTitle,
    string BeforeTitle,
    string BeforeContent,
    string ProposedContent,
    IReadOnlyList<AiAffectedChange> Changes,
    bool ReviewRequired,
    bool DataReviewRequired,
    bool TakeActionsBypassAllowed,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt = null,
    DateTimeOffset? AppliedAt = null,
    DateTimeOffset? RejectedAt = null,
    string? AppliedRevision = null,
    string? ReviewShownContent = null);

public sealed record AiProposalReview(
    string ProposalId,
    ResourceRef Target,
    string ExpectedRevision,
    string OriginatingRunId,
    string BeforeTitle,
    string BeforeContent,
    string ProposedTitle,
    string ProposedContent,
    IReadOnlyList<AiAffectedChange> Changes,
    bool ReviewRequired,
    bool ShowsAffectedContentBeforeApply,
    DateTimeOffset At);

public sealed record AiProposalApplyResult(
    string Outcome,
    AiMutationProposal Proposal,
    string? AppliedRevision = null,
    string? Message = null);

public interface IAiProposalService
{
    Task<AiMutationProposal> ProposeAsync(AiProposalRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<AiProposalReview> ReviewAsync(string proposalId, RequestContext ctx, CancellationToken ct = default);
    Task<AiProposalApplyResult> ApplyAsync(string proposalId, bool takeActionsPreference, RequestContext ctx, CancellationToken ct = default);
    Task<AiMutationProposal> RejectAsync(string proposalId, RequestContext ctx, CancellationToken ct = default);
    Task<AiMutationProposal> InspectAsync(string proposalId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>External effects retain their action identity and confirmed receipt. An uncertain
/// acknowledgement stays an explicit uncertain outcome with a reconciliation path; retrying,
/// reopening, branching or editing the message never repeats a confirmed effect solely because
/// the interface was reconstructed.</summary>
public sealed record ExternalEffectRequest(
    string OperationId,
    string ActionId,
    string ActionVersion,
    ResourceRef Target,
    string ArgumentsDigest,
    string EffectKind);

public sealed record ExternalEffect(
    string OperationId,
    string ActionId,
    string ActionVersion,
    ResourceRef Target,
    string ArgumentsDigest,
    string EffectKind,
    string State,
    string? ConfirmedReceiptId,
    string? UncertaintyDetail,
    IReadOnlyList<string> ReconciliationSteps,
    DateTimeOffset StartedAt,
    DateTimeOffset? ConfirmedAt = null,
    int Attempts = 1);

public sealed record ExternalEffectOutcome(
    string Outcome,
    ExternalEffect Effect,
    bool Repeated,
    IReadOnlyList<string>? ReconciliationSteps = null);

public interface IExternalEffectService
{
    Task<ExternalEffect> BeginAsync(ExternalEffectRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ExternalEffect> ConfirmAsync(string operationId, string receiptId, RequestContext ctx, CancellationToken ct = default);
    Task<ExternalEffectOutcome> RecordUncertainAsync(string operationId, string detail, RequestContext ctx, CancellationToken ct = default);
    Task<ExternalEffectOutcome> ReenterAsync(string operationId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<ExternalEffect> ReconcileAsync(string operationId, bool confirmed, string? receiptId, RequestContext ctx, CancellationToken ct = default);
    Task<ExternalEffect> InspectAsync(string operationId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Concurrent edit comparison. A stale expected revision yields a conflict with
/// inspectable current/incoming versions; preserving keeps both versions; a later network
/// message never overwrites independent work; merging retains source revisions and a recovery record.</summary>
public sealed record ConcurrentEditRequest(
    ResourceRef Resource,
    string ExpectedRevision,
    string Content,
    string? Title = null);

public sealed record EditComparison(
    string ConflictId,
    ResourceRef Resource,
    string BaseRevision,
    string CurrentRevision,
    string CurrentContent,
    string CurrentTitle,
    string IncomingContent,
    string? IncomingTitle,
    string State,
    DateTimeOffset At,
    string? MergedRevision = null,
    ResourceRef? PreservedVersion = null,
    string? UndoRecordId = null);

public sealed record ConcurrentMergeRecord(
    string MergeId,
    string ConflictId,
    ResourceRef Resource,
    string BaseRevision,
    string CurrentRevision,
    string MergedRevision,
    string? RevertedRevision,
    bool UndoAvailable,
    DateTimeOffset At);

public sealed record ConcurrentEditResult(
    string Outcome,
    EditComparison? Comparison = null,
    ResourceRecord? Committed = null,
    ResourceRef? PreservedVersion = null,
    ConcurrentMergeRecord? Merge = null,
    string? Message = null);

public interface IConcurrentEditService
{
    Task<ConcurrentEditResult> EditAsync(ConcurrentEditRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<EditComparison> InspectAsync(string conflictId, RequestContext ctx, CancellationToken ct = default);
    Task<ConcurrentEditResult> PreserveBothAsync(string conflictId, RequestContext ctx, CancellationToken ct = default);
    Task<ConcurrentEditResult> MergeAsync(string conflictId, string mergedContent, string? mergedTitle, RequestContext ctx, CancellationToken ct = default);
    Task<ConcurrentEditResult> UndoMergeAsync(string conflictId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Grant narrowing and revocation cleanup. Narrowing revokes the original grant so
/// subsequent protected operations are prevented; in-flight and offline peer cleanup remains
/// separate and pending until the peer confirms; remote copies are never claimed erased on the
/// basis of a local revocation alone.</summary>
public sealed record RevocationPeer(string PeerId, string Kind);

public sealed record NarrowGrantRequest(
    string GrantId,
    IReadOnlyList<string> RemainingScopes,
    IReadOnlyList<RevocationPeer>? Peers = null);

public sealed record RevocationCleanupItem(
    string PeerId,
    string Kind,
    string State,
    bool ConfirmedErased,
    DateTimeOffset? ConfirmedAt = null);

public sealed record GrantNarrowingRecord(
    string NarrowingId,
    string OriginalGrantId,
    string NarrowedGrantId,
    string PrincipalId,
    IReadOnlyList<string> PreviousScopes,
    IReadOnlyList<string> RemainingScopes,
    string LocalState,
    IReadOnlyList<RevocationCleanupItem> Cleanup,
    string RemoteCopiesStatus,
    bool RemoteCopiesErased,
    DateTimeOffset At);

public interface IRevocationScopeService
{
    Task<GrantNarrowingRecord> NarrowGrantAsync(NarrowGrantRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<GrantNarrowingRecord> ConfirmPeerAsync(string narrowingId, string peerId, bool confirmedErased, RequestContext ctx, CancellationToken ct = default);
    Task<GrantNarrowingRecord> InspectAsync(string narrowingId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Collaboration roles (View, Edit, Suggest) govern presence, selection, comments,
/// suggestions and direct edits independently of AI permissions. Presence, selection and
/// comments identify participant and scope; applying a suggestion rechecks revision and
/// permission; leaving preserves local drafts and unrelated access.</summary>
public sealed record CollaborationRoleRequest(ResourceRef Resource, string ParticipantId, string Role);

public sealed record CollaborationRole(ResourceRef Resource, string ParticipantId, string Role, DateTimeOffset At);

public sealed record CollaborationPresenceRequest(ResourceRef Resource, string State, string? Selection = null);

public sealed record CollaborationPresence(
    ResourceRef Resource,
    string ParticipantId,
    string Scope,
    string Role,
    string State,
    string? Selection,
    DateTimeOffset At);

public sealed record CollaborationSelectionRequest(ResourceRef Resource, string SelectionId, string? Anchor = null);

public sealed record CollaborationSelection(
    ResourceRef Resource,
    string ParticipantId,
    string Scope,
    string SelectionId,
    string? Anchor,
    DateTimeOffset At);

public sealed record CollaborationCommentRequest(
    ResourceRef Resource,
    string Anchor,
    string Body,
    string? ParentCommentId = null);

public sealed record CollaborationComment(
    ResourceRef Resource,
    string CommentId,
    string ParticipantId,
    string Scope,
    string Anchor,
    string Body,
    string? ParentCommentId,
    DateTimeOffset At);

public sealed record CollaborationSuggestionRequest(
    ResourceRef Resource,
    string BaseRevision,
    string Content,
    string? Anchor = null);

public sealed record CollaborationSuggestion(
    ResourceRef Resource,
    string SuggestionId,
    string ParticipantId,
    string Scope,
    string BaseRevision,
    string Content,
    string? Anchor,
    string State,
    DateTimeOffset At);

public sealed record CollaborationDraftRequest(ResourceRef Resource, string Content, string? BaseRevision = null);

public sealed record CollaborationDraft(
    string DraftId,
    ResourceRef Resource,
    string ParticipantId,
    string Content,
    string? BaseRevision,
    DateTimeOffset At);

public sealed record SuggestionApplyResult(
    string Outcome,
    CollaborationSuggestion Suggestion,
    ResourceRecord? Applied = null,
    string? Message = null);

public sealed record LeaveCollaborationResult(
    ResourceRef Resource,
    string ParticipantId,
    bool LocalDraftsPreserved,
    int PreservedDraftCount,
    bool UnrelatedAccessRevoked,
    bool SharedWorkDeleted,
    DateTimeOffset At);

public interface ICollaborationService
{
    Task<CollaborationRole> GrantRoleAsync(CollaborationRoleRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CollaborationPresence> UpdatePresenceAsync(CollaborationPresenceRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CollaborationSelection> SelectAsync(CollaborationSelectionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CollaborationComment> CommentAsync(CollaborationCommentRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CollaborationSuggestion> SuggestAsync(CollaborationSuggestionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<SuggestionApplyResult> ApplySuggestionAsync(string suggestionId, RequestContext ctx, CancellationToken ct = default);
    Task<CollaborationDraft> SaveDraftAsync(CollaborationDraftRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<CollaborationDraft>> ListDraftsAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default);
    Task<LeaveCollaborationResult> LeaveAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>A typed mutation identifies its action and version, caller, acting account,
/// target references, expected revisions, arguments, permission requirement and operation
/// identity. Its result identifies confirmed effects and resulting resources/revisions;
/// transport acknowledgement and acceptance stay distinct from the completed effect; long
/// work is accepted as an observable job rather than reported as prematurely complete.</summary>
public sealed record TypedOperationRequest(
    string OperationId,
    string ActionId,
    string ActionVersion,
    PrincipalRef Caller,
    string ActingAccount,
    IReadOnlyList<ResourceRef> Targets,
    IReadOnlyDictionary<string, string> ExpectedRevisions,
    string Arguments,
    string PermissionCapability,
    IReadOnlyList<string> RequiredScopes,
    bool LongRunning = false);

public sealed record TypedOperationResult(
    string OperationId,
    string ActionId,
    string ActionVersion,
    string Outcome,
    string TransportAck,
    string Acceptance,
    PrincipalRef Caller,
    string ActingAccount,
    IReadOnlyList<ResourceRef> Targets,
    IReadOnlyDictionary<string, string> ExpectedRevisions,
    string ArgumentsDigest,
    string PermissionRequirement,
    string? JobId,
    bool Replayed,
    IReadOnlyList<string> ConfirmedEffects,
    IReadOnlyList<ResourceRef> ResultingResources,
    string? ResultingRevision = null,
    string? Message = null,
    ErrorEnvelope? Error = null);

public sealed record TypedOperationJob(
    string OperationId,
    string JobId,
    JobState JobState,
    string Acceptance,
    IReadOnlyList<string> ConfirmedEffects,
    IReadOnlyList<ResourceRef> ResultingResources,
    string? ResultingRevision = null,
    string? Message = null);

public interface ITypedOperationService
{
    Task<TypedOperationResult> ExecuteAsync(TypedOperationRequest request, IOperationHandler handler,
        RequestContext ctx, CancellationToken ct = default);
    Task<TypedOperationJob> InspectJobAsync(string jobId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Storage and execution locations stay separate. Changing either identifies the
/// destination, affected records and permission requirements; processing a locally stored
/// conversation with an authorised remote model never labels the conversation cloud-stored.</summary>
public sealed record LocationChangeRequest(ResourceRef Resource, string Destination, string Reason);

public sealed record LocationChangeReceipt(
    string ReceiptId,
    ResourceRef Resource,
    string Kind,
    string From,
    string To,
    IReadOnlyList<ResourceRef> AffectedRecords,
    IReadOnlyList<string> PermissionRequirements,
    string StorageLocation,
    string ExecutionLocation,
    DateTimeOffset At);

public sealed record ResourceLocations(
    ResourceRef Resource,
    string StorageLocation,
    string ExecutionLocation,
    string StorageLabel,
    string ExecutionLabel,
    bool StoredRemotely,
    bool ExecutionRemotely,
    DateTimeOffset UpdatedAt);

public sealed record ConversationProcessingRequest(
    ResourceRef Conversation,
    string ExecutionLocation,
    string ModelId,
    string ContextScope);

public sealed record ConversationProcessingRecord(
    string RecordId,
    ResourceRef Conversation,
    string ExecutionLocation,
    string ModelId,
    string ContextScope,
    string StorageLocation,
    bool StoredRemotely,
    bool ExecutionRemotely,
    DateTimeOffset At);

public sealed record ConversationProcessingResult(
    ConversationProcessingRecord Record,
    string StorageLabel,
    string ExecutionLabel,
    bool StoredRemotely,
    bool ExecutionRemotely,
    string Message);

public interface IStorageExecutionService
{
    Task<ResourceLocations> InspectAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default);
    Task<LocationChangeReceipt> ChangeStorageAsync(LocationChangeRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<LocationChangeReceipt> ChangeExecutionAsync(LocationChangeRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ConversationProcessingResult> RecordProcessingAsync(ConversationProcessingRequest request, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Live links and snapshots retain source identity, update rule and availability.
/// A live link follows the target's current revision; a snapshot stays bound to its captured
/// revision. Copying embedded content states whether it keeps a source link or creates an
/// independent object, and missing access never reveals a cached preview.</summary>
public sealed record LiveReferenceRequest(
    ResourceRef Source,
    ResourceRef Target,
    string UpdateRule,
    string? CapturedRevision = null,
    string Relation = "embed",
    string? Anchor = "embed");

public sealed record LiveReference(
    string LinkId,
    ResourceRef Source,
    ResourceRef Target,
    string Relation,
    string? Anchor,
    string UpdateRule,
    string RevisionPolicy,
    string? CapturedRevision,
    string State,
    DateTimeOffset At);

public sealed record LiveReferenceResolution(
    bool Available,
    string State,
    string UpdateRule,
    string? Revision,
    string? Title,
    string? Content,
    bool SnapshotBound,
    bool FollowsLatest,
    string? Message = null);

public sealed record LiveReferenceCopyResult(
    string Outcome,
    bool RetainsSourceLink,
    string? CopyLinkId,
    ResourceRef? IndependentCopy,
    LiveReferenceResolution Source,
    string? Message = null);

public interface ILiveReferenceService
{
    Task<LiveReference> CreateAsync(LiveReferenceRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<LiveReferenceResolution> ResolveAsync(string linkId, RequestContext ctx, CancellationToken ct = default);
    Task<LiveReferenceCopyResult> CopyAsync(string linkId, bool keepSourceLink, RequestContext ctx, CancellationToken ct = default);
}

public sealed record SearchFilter(string? Type = null, string? Owner = null, DateTimeOffset? ModifiedSince = null);

public sealed record SearchQuery(
    string? Text,
    SearchFilter? Filter,
    Scope Scope,
    int Limit = 20,
    string? PageToken = null);

public sealed record SearchResult(
    string ResultId,
    ResourceRef Resource,
    string Revision,
    string Title,
    string? Snippet,
    string? MatchedAnchor,
    double Score);

public sealed record SearchPage(
    IReadOnlyList<SearchResult> Results,
    int Total,
    string IndexFreshness,
    string? NextPageToken = null);

public sealed record AnchorResolution(
    ResourceAvailability Availability,
    ResourceRef? Resource = null,
    string? Revision = null,
    string? Anchor = null,
    string? Message = null);

public sealed record SearchAnchor(string AnchorId, string Label, int Offset, int Length);

public sealed record SearchDocument(
    ResourceRef Resource,
    string Revision,
    Classification Classification,
    string Owner,
    string Title,
    string Content,
    IReadOnlyDictionary<string, string> Fields,
    IReadOnlyList<SearchAnchor> Anchors);

public interface ISearchService
{
    Task UpsertAsync(SearchDocument document, RequestContext ctx, CancellationToken ct = default);
    Task RemoveAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<SearchDocument>> ReindexAsync(RequestContext ctx, CancellationToken ct = default);
    Task<SearchPage> QueryAsync(SearchQuery query, RequestContext ctx, CancellationToken ct = default);
    Task<AnchorResolution> ResolveAnchorAsync(string resultId, string anchorId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record SearchSessionRequest(
    string Query,
    string Mode,
    IReadOnlyList<string> ScopeKeys,
    int Limit = 20,
    string? ModelRouteId = null);

public sealed record GroundedSearchSource(
    string ResultId,
    ResourceRef Resource,
    string IndexRevision,
    string Title,
    string Snippet,
    string? MatchedAnchor,
    double Score,
    string MatchKind,
    string SourceRevisionStatus,
    string OwnerApp);

public sealed record GroundedSearchAnswer(
    string Text,
    IReadOnlyList<GroundedSearchSource> Citations,
    IReadOnlyList<string> Uncertainties,
    IReadOnlyList<string> Limitations,
    bool NoSourceFound);

public sealed record GroundedSearchTask(
    string TaskId,
    string Query,
    string Mode,
    string State,
    bool ReadOnly,
    string? ModelRouteId,
    IReadOnlyList<string> ScopeKeys,
    IReadOnlyList<GroundedSearchSource> Sources,
    GroundedSearchAnswer? Answer,
    IReadOnlyList<string> FollowUpActions,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string? Message = null);

public sealed record SearchModeDraft(
    string Query,
    string Mode,
    bool Submitted,
    DateTimeOffset At);

public interface IGroundedSearchService
{
    Task<GroundedSearchTask> SearchAsync(SearchSessionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<GroundedSearchTask> BeginAskAsync(SearchSessionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<GroundedSearchTask> CompleteAskAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<GroundedSearchTask> AskAsync(SearchSessionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<GroundedSearchTask> GetAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<GroundedSearchTask> CancelAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<GroundedSearchSource> OpenSourceAsync(string taskId, string resultId, RequestContext ctx, CancellationToken ct = default);
    Task<SearchModeDraft> SwitchModeAsync(string taskId, string mode, RequestContext ctx, CancellationToken ct = default);
}

public sealed record SyncChange(ResourceRef Resource, string? ExpectedRevision, ChangeSet Change);

public sealed record SyncReceipt(string ReceiptId, string ParticipantId, int Pushed, DateTimeOffset At, IReadOnlyList<string> Conflicts);

public sealed record SyncConflict(ResourceRef Resource, string LocalRevision, string RemoteRevision, string DomainDecision);

public sealed record ReconciliationResult(
    string Outcome,
    IReadOnlyList<ResourceRef> Applied,
    IReadOnlyList<SyncConflict> Conflicts,
    IReadOnlyList<SyncChange> PendingLocal);

public sealed record SyncPullPage(IReadOnlyList<SyncChange> Changes, string Cursor, bool HasMore = false);

public interface ISyncCoordinator
{
    Task RegisterParticipantAsync(string participantId, Scope scope, RequestContext ctx, CancellationToken ct = default);
    Task<SyncPullPage> PullAsync(string participantId, string? cursor, RequestContext ctx, CancellationToken ct = default);
    Task<SyncReceipt> PushAsync(string participantId, IReadOnlyList<SyncChange> changes, RequestContext ctx, CancellationToken ct = default);
    Task<ReconciliationResult> ReconcileAsync(
        string participantId,
        IReadOnlyList<SyncChange> local,
        IReadOnlyList<SyncChange> remote,
        RequestContext ctx,
        CancellationToken ct = default);
}

public sealed record TransactionRecord(
    string TxId,
    Scope OwnerScope,
    IReadOnlyList<ResourceRef> Resources,
    string State,
    string Isolation,
    DateTimeOffset BeganAt);

public sealed record ParticipantPrepareResult(bool Prepared, string? Reason = null);
public sealed record ParticipantCommitReceipt(string Owner, string ResourceId, string Outcome, string? Detail = null);
public sealed record CommitOutcome(
    string TxId,
    TransactionState State,
    DateTimeOffset At,
    IReadOnlyList<ParticipantCommitReceipt> Receipts,
    IReadOnlyList<string>? Messages = null);
public sealed record AbortReceipt(string TxId, TransactionState State, DateTimeOffset At, IReadOnlyList<string>? Messages = null);

public interface ITransactionParticipant
{
    string ParticipantId { get; }
    Task<ParticipantPrepareResult> PrepareAsync(TransactionRecord transaction, RequestContext ctx, CancellationToken ct = default);
    Task<ParticipantCommitReceipt> CommitAsync(TransactionRecord transaction, RequestContext ctx, CancellationToken ct = default);
    Task AbortAsync(TransactionRecord transaction, RequestContext ctx, CancellationToken ct = default);
}

public interface ITransactionCoordinator
{
    Task RegisterParticipantAsync(ITransactionParticipant participant, RequestContext ctx, CancellationToken ct = default);
    Task<TransactionRecord> BeginAsync(IReadOnlyList<ResourceRef> resources, string isolation, RequestContext ctx, CancellationToken ct = default);
    Task<CommitOutcome> CommitAsync(string transactionId, RequestContext ctx, CancellationToken ct = default);
    Task<AbortReceipt> AbortAsync(string transactionId, RequestContext ctx, CancellationToken ct = default);
    Task<TransactionRecord?> InspectAsync(string transactionId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record UndoGroup(
    string GroupId,
    ResourceRef Resource,
    string BeforeRevision,
    string AfterRevision,
    IReadOnlyList<string> ExternalEffects,
    string? InverseCommandRef = null,
    string HistoryScope = "default");

public sealed record UndoRecordReceipt(string ReceiptId, UndoGroup Group, DateTimeOffset At);
public sealed record UndoReceipt(
    string ReceiptId,
    string Action,
    string? NewRevision,
    IReadOnlyList<string> PreservedExternalEffects,
    DateTimeOffset At,
    string? Message = null);
public sealed record UndoHistory(
    IReadOnlyList<UndoGroup> Undoable,
    IReadOnlyList<UndoGroup> Redoable,
    string? CurrentRevision);

public interface IUndoOwner
{
    string OwnerId { get; }
    Task<string?> ApplyInverseAsync(UndoGroup group, string direction, RequestContext ctx, CancellationToken ct = default);
}

public interface IUndoService
{
    Task RegisterOwnerAsync(IUndoOwner owner, RequestContext ctx, CancellationToken ct = default);
    Task<UndoRecordReceipt> RecordAsync(UndoGroup group, RequestContext ctx, CancellationToken ct = default);
    Task<UndoReceipt> UndoAsync(Scope scope, RequestContext ctx, CancellationToken ct = default);
    Task<UndoReceipt> RedoAsync(Scope scope, RequestContext ctx, CancellationToken ct = default);
    Task<UndoHistory> InspectAsync(Scope scope, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ImportRequest(
    string SourceRef,
    string TargetOwner,
    string Title,
    string Content,
    string FormatHint,
    string ConflictPolicy,
    ProvenanceInput Provenance,
    IReadOnlyDictionary<string, string>? Metadata = null);

public sealed record ExportRequest(
    IReadOnlyList<ResourceRef> Resources,
    string Format,
    string DestinationOwner,
    bool IncludeHistory,
    string? DestinationPath = null);

public sealed record TransferJob(
    string JobId,
    string Kind,
    string State,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    int Total,
    int Processed,
    IReadOnlyList<OwnerOutcome> Outcomes,
    IReadOnlyList<ResourceRef> CreatedResources,
    ErrorEnvelope? Error = null);

public interface ITransferService
{
    Task<TransferJob> BeginImportAsync(ImportRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<TransferJob> BeginExportAsync(ExportRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<TransferJob> StatusAsync(string jobId, RequestContext ctx, CancellationToken ct = default);
    Task<TransferJob> CancelAsync(string jobId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record TransferPayload(
    string PayloadId,
    ResourceRef Origin,
    string? OriginRevision,
    string MediaSchema,
    IReadOnlyList<TransferMode> RequestedModes,
    IReadOnlyList<string> FallbackRepresentations,
    Classification Classification,
    string Provenance,
    string Content,
    string ContentHash,
    DateTimeOffset CreatedAt);

public sealed record TransferPayloadCommitReceipt(
    string ReceiptId,
    string PayloadId,
    TransferMode Mode,
    string State,
    ResourceRef? Result,
    string? ProvenanceRecordId,
    bool SourceRemovedAfterAcceptance,
    bool UnsupportedFormatPreserved,
    IReadOnlyList<string> UnsupportedRepresentations,
    DateTimeOffset At,
    ErrorEnvelope? Error = null);

public interface ITransferPayloadService
{
    Task<TransferPayload> CreateAsync(
        ResourceRef origin,
        string? originRevision,
        string mediaSchema,
        IReadOnlyList<TransferMode> requestedModes,
        IReadOnlyList<string> fallbackRepresentations,
        Classification classification,
        string provenance,
        string content,
        RequestContext ctx,
        CancellationToken ct = default);

    Task<TransferPayloadCommitReceipt> CommitAsync(
        string payloadId,
        TransferMode mode,
        ResourceRef target,
        string? targetExpectedRevision,
        RequestContext ctx,
        CancellationToken ct = default);

    Task<TransferPayloadCommitReceipt> CancelAsync(string payloadId, RequestContext ctx, CancellationToken ct = default);
    Task<TransferPayload> InspectAsync(string payloadId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record OfflineSession(
    string SessionId,
    string PrincipalId,
    string ScopeKey,
    string State,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> PendingLocalDraftIds);

public sealed record LocalDraft(
    string DraftId,
    ResourceRef Resource,
    string? BaseRevision,
    string Content,
    string State,
    DateTimeOffset At);

public sealed record OfflineRemoteChange(ResourceRef Resource, string Revision, string? BaseRevision = null);
public sealed record OfflineRecoveryOutcome(ResourceRef Resource, string Outcome, string? LocalDraftId, string? Detail = null);
public sealed record OfflineConnectReceipt(
    string ReceiptId,
    string SessionId,
    string Outcome,
    IReadOnlyList<OfflineRecoveryOutcome> Outcomes,
    bool RevokedAccessClosed,
    DateTimeOffset At,
    ErrorEnvelope? Error = null);

public sealed record PartialStep(
    string StepId,
    string Owner,
    string OperationId,
    string Effect,
    string Outcome,
    string? Detail = null);

public sealed record PartialOperationResult(
    string OperationId,
    IReadOnlyList<PartialStep> Outcomes,
    IReadOnlyList<string> RecoveryOptions,
    bool ConfirmedEffectsRepeated,
    DateTimeOffset At);

public interface IOfflinePartialService
{
    Task<OfflineSession> GoOfflineAsync(string scopeKey, RequestContext ctx, CancellationToken ct = default);
    Task<LocalDraft> SaveLocalDraftAsync(string sessionId, ResourceRef resource, string? baseRevision, string content, RequestContext ctx, CancellationToken ct = default);
    Task<OfflineConnectReceipt> ReconnectAsync(string sessionId, IReadOnlyList<OfflineRemoteChange> remoteChanges, bool revocationPending, RequestContext ctx, CancellationToken ct = default);
    Task<PartialOperationResult> RecordPartialAsync(string operationId, IReadOnlyList<PartialStep> steps, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<LocalDraft>> InspectDraftsAsync(string sessionId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record SourceOfTruthPolicy(
    string ResourceType,
    string Owner,
    string ContractId,
    IReadOnlyList<string> PropagationModes,
    int SchemaVersion = 1);

public sealed record CreateReferenceRequest(
    ResourceRef Source,
    ResourceRef Target,
    string Relation,
    string? Anchor = null,
    string? TargetRevision = null);

public sealed record ReferenceRecord(
    string ReferenceId,
    ResourceRef Source,
    ResourceRef Target,
    string Relation,
    string? Anchor,
    string? PinnedTargetRevision,
    string? TargetTitleAtCreation,
    string? TargetLocationAtCreation,
    string SourceOfTruthOwner,
    string State,
    DateTimeOffset CreatedAt,
    PrincipalRef CreatedBy,
    string? ProvenanceRecordId = null);

public sealed record ReferenceResolution(
    ReferenceRecord Reference,
    ResourceAvailability TargetAvailability,
    string? CurrentTargetRevision = null,
    string? CurrentTargetTitle = null,
    bool TargetMovedOrRenamed = false,
    string? Message = null);

public sealed record ReferenceRemovalReceipt(
    string ReceiptId,
    string ReferenceId,
    DateTimeOffset At,
    bool TargetUnchanged,
    bool CopiedPlacementRemoved);

public interface IReferenceService
{
    Task<SourceOfTruthPolicy> RegisterSourceOfTruthAsync(SourceOfTruthPolicy policy, RequestContext ctx, CancellationToken ct = default);
    Task<SourceOfTruthPolicy?> ResolveSourceOfTruthAsync(string resourceType, RequestContext ctx, CancellationToken ct = default);
    Task<ReferenceRecord> CreateAsync(CreateReferenceRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ReferenceRemovalReceipt> RemoveAsync(string referenceId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ReferenceResolution>> ListForSourceAsync(ResourceRef source, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ReferenceResolution>> ListBacklinksAsync(ResourceRef target, RequestContext ctx, CancellationToken ct = default);
    Task<ReferenceResolution> ResolveAsync(string referenceId, RequestContext ctx, CancellationToken ct = default);
    Task<int> ReconcileTargetAsync(ResourceRef target, RequestContext ctx, CancellationToken ct = default);
}

public enum ReplayEventKind
{
    CaptureStarted,
    ResourceCreated,
    ResourceCommitted,
    ResourceRestored,
    ResourceLifecycleChanged,
    Annotation,
    ExternalEffect,
    CaptureStateChanged,
    SourceAttached,
    SourceDetached,
    Gap
}

public enum ReplayControlAction
{
    Pause,
    Resume,
    Finalise,
    Interrupt
}

public sealed record ReplayCapturePreview(
    string PreviewId,
    IReadOnlyList<ResourceRef> SelectedSources,
    IReadOnlyList<string> AvailableSemanticEvents,
    string Destination,
    IReadOnlyList<string> OptionalMedia,
    bool OtherOpenTabsIncluded,
    DateTimeOffset CreatedAt);

public sealed record BeginReplayCaptureRequest(
    string PreviewId,
    IReadOnlyList<ResourceRef> SelectedSources,
    string Destination,
    IReadOnlyList<string>? EnabledMedia = null);

public sealed record ReplayMediaTrack(
    string Kind,
    bool Enabled,
    bool OptInRequired,
    string Status);

public sealed record ReplaySourceTrack(
    ResourceRef Source,
    string? BaseRevision,
    long EventCount,
    DateTimeOffset AttachedAt,
    DateTimeOffset? DetachedAt = null,
    bool Complete = true,
    string? Limit = null);

public sealed record ReplayCapture(
    string CaptureId,
    string PreviewId,
    IReadOnlyList<ResourceRef> Sources,
    string Destination,
    string State,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinalisedAt,
    IReadOnlyList<ReplayMediaTrack> Media,
    PrincipalRef StartedBy);

public sealed record ReplayEventInput(
    ReplayEventKind Kind,
    ResourceRef Resource,
    string Summary,
    string? Revision = null,
    string? Content = null,
    bool ExternalEffect = false,
    Classification Classification = Classification.Private,
    bool IncludedInShare = true);

public sealed record ReplayRecordingEvent(
    string EventId,
    string CaptureId,
    long Sequence,
    ReplayEventKind Kind,
    ResourceRef Resource,
    string? Revision,
    string? ParentRevision,
    string? ContentHash,
    string? Content,
    string? Summary,
    bool IsExternalEffect,
    Classification Classification,
    DateTimeOffset CapturedAt,
    PrincipalRef Actor,
    bool Redacted,
    bool IncludedInShare);

public sealed record ReplayCheckpoint(
    string CheckpointId,
    string CaptureId,
    long Sequence,
    ResourceRef Resource,
    string? Revision,
    DateTimeOffset At,
    bool Complete,
    string? Gap = null);

public sealed record ReplayReconstructedSource(
    ResourceRef Resource,
    string? Revision,
    string? Content,
    bool Complete,
    string? Gap = null);

public sealed record ReplaySourceAccess(
    ResourceRef Source,
    bool CapturedMaterialAllowed,
    bool CurrentReadAllowed,
    string Note);

public sealed record ReplayView(
    string CaptureId,
    string State,
    string Destination,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinalisedAt,
    IReadOnlyList<ReplaySourceTrack> SourceTracks,
    IReadOnlyList<ReplayMediaTrack> Media,
    IReadOnlyList<ReplayCheckpoint> Checkpoints,
    IReadOnlyList<ReplayRecordingEvent> Events,
    IReadOnlyList<ReplayReconstructedSource> Reconstructed,
    IReadOnlyList<string> RecordedExternalEffects,
    bool SideEffectsRepeated,
    IReadOnlyList<ReplaySourceAccess> CurrentSourceAccess,
    DateTimeOffset ViewedAt);

public sealed record ReplayDeletionReceipt(
    string ReceiptId,
    string CaptureId,
    DateTimeOffset At,
    bool SourceArtifactsPreserved,
    IReadOnlyList<string> DeletedReplayAssets,
    IReadOnlyList<string> PreservedSourceArtifacts);

public interface IReplayService
{
    Task<ReplayCapturePreview> PreviewCaptureAsync(
        IReadOnlyList<ResourceRef> sources,
        string destination,
        IReadOnlyList<string>? optionalMedia,
        RequestContext ctx,
        CancellationToken ct = default);

    Task<ReplayCapture> BeginCaptureAsync(BeginReplayCaptureRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayCapture> AddSourceAsync(string captureId, ResourceRef source, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayCapture> RemoveSourceAsync(string captureId, string sourceIdentityKey, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayCapture> ControlCaptureAsync(string captureId, ReplayControlAction action, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayRecordingEvent> RecordEventAsync(string captureId, ReplayEventInput input, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayView> InspectAsync(string captureId, long? toSequence, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayView> ReconstructAsync(string captureId, long toSequence, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ReplayCapture>> ListCapturesAsync(RequestContext ctx, CancellationToken ct = default);
    Task<ReplayDeletionReceipt> DeleteCaptureAsync(string captureId, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayCapture> FailCaptureAsync(string captureId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayIncludedMaterial> ReviewIncludedMaterialAsync(string captureId, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayIncludedMaterial> SetEventIncludedAsync(string captureId, string eventId, bool included, RequestContext ctx, CancellationToken ct = default);
    Task<ReplaySharePreview> PreviewShareAsync(string captureId, string deliveryMode, long? toSequence, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayAgentContext> BuildAgentContextAsync(string captureId, long toSequence, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayContinuationPreview> PreviewContinuationAsync(string captureId, long toSequence, string destination, RequestContext ctx, CancellationToken ct = default);
    Task<ReplayContinuationReceipt> ConfirmContinuationAsync(string previewId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ReplayIncludedMaterial(
    string CaptureId,
    string State,
    IReadOnlyList<ReplaySourceTrack> Sources,
    IReadOnlyList<ReplayRecordingEvent> Events,
    IReadOnlyList<ReplayRecordingEvent> ExcludedEvents,
    IReadOnlyList<ReplayMediaTrack> Media,
    IReadOnlyList<ReplayCheckpoint> Checkpoints,
    IReadOnlyList<string> ExcludedIntervals,
    IReadOnlyList<string> Limitations,
    DateTimeOffset At);

public sealed record ReplaySharePreview(
    string PreviewId,
    string CaptureId,
    long Sequence,
    string DeliveryMode,
    IReadOnlyList<ReplayRecordingEvent> IncludedEvents,
    IReadOnlyList<ReplayRecordingEvent> ExcludedEvents,
    IReadOnlyList<string> RedactedEventIds,
    IReadOnlyList<string> RequiredPermissions,
    IReadOnlyList<string> Limitations,
    DateTimeOffset At);

public sealed record ReplayAgentContext(
    string CaptureId,
    long Sequence,
    string State,
    IReadOnlyList<ReplayReconstructedSource> Sources,
    IReadOnlyList<ReplayRecordingEvent> Citations,
    IReadOnlyList<string> Gaps,
    IReadOnlyList<string> Limitations,
    bool UsesCurrentOriginal,
    DateTimeOffset At);

public sealed record ReplayContinuationPreview(
    string PreviewId,
    string CaptureId,
    long Sequence,
    string Destination,
    IReadOnlyList<ResourceRef> Dependencies,
    IReadOnlyList<ReplayReconstructedSource> CapturedState,
    DateTimeOffset ExpiresAt);

public sealed record ReplayContinuationReceipt(
    string ReceiptId,
    string PreviewId,
    ResourceRef Created,
    IReadOnlyList<ResourceRef> Originals,
    bool OriginalsUnchanged,
    DateTimeOffset At);

/// <summary>Optional observer used by the resource registry to capture canonical revisions for Replay without owning them.</summary>
public sealed record ResourceCommitObservation(
    ResourceRef Resource,
    string Revision,
    string? ParentRevision,
    bool Created,
    string Title,
    string? Content,
    string ContentHash,
    string Message,
    DateTimeOffset At,
    Classification Classification,
    PrincipalRef Actor);

public sealed record ResourceLifecycleObservation(
    ResourceRef Resource,
    string Lifecycle,
    DateTimeOffset At,
    PrincipalRef Actor);

public interface IReplayResourceObserver
{
    Task ObserveCommitAsync(ResourceCommitObservation observation, RequestContext ctx, CancellationToken ct = default);
    Task ObserveLifecycleAsync(ResourceLifecycleObservation observation, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Reference placements and their failure/access states. Missing source,
/// deleted section, denied access, offline cached content and failed refresh stay
/// distinctly labelled. Cached content shows its revision and last successful
/// update and appears only while retention and access permit it. Revoking access
/// removes unauthorised content from search, agent context and rendered
/// references while the placement retains permitted metadata explaining why it
/// is unavailable.</summary>
public sealed record ReferencePlacementRequest(
    string PlacementId,
    ResourceRef Host,
    string HostObject,
    ResourceRef Source,
    string Section,
    string UpdatePolicy,
    string? PinnedRevision = null,
    int Width = 400,
    int Margin = 0,
    string? CachedContent = null,
    string? CachedRevision = null,
    DateTimeOffset? LastSuccessfulUpdate = null,
    bool RetainCache = true,
    string? SourceApp = null,
    string? OriginalName = null);

public sealed record ReferencePlacement(
    string PlacementId,
    string PrincipalId,
    ResourceRef Host,
    string HostObject,
    ResourceRef Source,
    string Section,
    string UpdatePolicy,
    string? PinnedRevision,
    int Width,
    int Margin,
    string State,
    string? CachedContent,
    string? CachedRevision,
    DateTimeOffset? LastSuccessfulUpdate,
    bool RetainCache,
    bool Offline,
    bool RefreshFailed,
    string? RefreshFailureReason,
    bool SectionDeleted,
    DateTimeOffset At,
    string SourceApp = "unknown",
    string OriginalName = "");

public sealed record PlacementSourceDetails(
    string PlacementId,
    string App,
    string OriginalName,
    string SelectedSection,
    string Policy,
    string PolicyLabel,
    string HostObject,
    ResourceRef Source,
    string? PinnedRevision,
    bool SeparateOwnedContent);

public sealed record IndependentCopyRequest(
    string NewOriginalId,
    ResourceRef DestinationHost);

public sealed record IndependentCopyResult(
    string Outcome,
    string OriginalPlacementId,
    ResourceRef NewOriginal,
    bool DistinctEditableOriginal,
    bool DestinationChosen,
    bool SourceContentUnchanged,
    string SourceRevision,
    bool SourcePermissionsUnchanged,
    DateTimeOffset At);

public sealed record OwnedObjectRequest(
    string ObjectId,
    ResourceRef Host,
    string App,
    string Name,
    string Content);

public sealed record OwnedObjectRecord(
    string ObjectId,
    string PrincipalId,
    ResourceRef Host,
    string App,
    string Name,
    string Content,
    string HostRevision,
    bool IsPartOfHostDocument,
    bool SeparateOwner,
    DateTimeOffset UpdatedAt);

public sealed record ReferencePlacementResolution(
    string PlacementId,
    string Label,
    bool Available,
    bool ContentVisible,
    string? Revision,
    string? Content,
    DateTimeOffset? LastSuccessfulUpdate,
    IReadOnlyList<string> PermittedMetadata,
    string? Message,
    bool SearchVisible,
    bool AgentContextVisible,
    DateTimeOffset At);

public sealed record ReferenceLocateRequest(
    ResourceRef NewSource,
    string Section,
    bool ExplicitChoice,
    bool PreviewShown);

public interface IReferencePlacementService
{
    Task<ReferencePlacement> CreateAsync(ReferencePlacementRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacement> InspectAsync(string placementId, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacementResolution> ResolveAsync(string placementId, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacementResolution> RetryAsync(string placementId, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacementResolution> LocateSourceAsync(string placementId, ReferenceLocateRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacementResolution> SetOfflineAsync(string placementId, bool offline, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacementResolution> ReportRefreshFailureAsync(string placementId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacement> MarkSectionDeletedAsync(string placementId, string section, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacement> RemoveAppearanceAsync(string placementId, RequestContext ctx, CancellationToken ct = default);
    Task<PlacementSourceDetails> GetSourceDetailsAsync(string placementId, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacement> DuplicateAsync(string placementId, string newPlacementId, string hostObject, RequestContext ctx, CancellationToken ct = default);
    Task<IndependentCopyResult> MakeIndependentCopyAsync(string placementId, IndependentCopyRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacement> UpdateLayoutAsync(string placementId, int width, int margin, RequestContext ctx, CancellationToken ct = default);
    Task<OwnedObjectRecord> CreateOwnedObjectAsync(OwnedObjectRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OwnedObjectRecord> UpdateOwnedObjectAsync(string objectId, string content, RequestContext ctx, CancellationToken ct = default);
    Task<OwnedObjectRecord> InspectOwnedObjectAsync(string objectId, RequestContext ctx, CancellationToken ct = default);
    Task<ReferenceInspectorView> GetInspectorAsync(string placementId, RequestContext ctx, CancellationToken ct = default);
    Task<ReferenceSectionPreview> PreviewSectionChangeAsync(ReferenceSectionChangeRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ReferenceSectionPreview> ApplySectionChangeAsync(string previewId, RequestContext ctx, CancellationToken ct = default);
    Task<ReferencePlacement> RestoreAppearanceAsync(string placementId, RequestContext ctx, CancellationToken ct = default);
    Task<ReferenceInspectorRemoval> RemoveAppearanceUndoableAsync(string placementId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record ReferenceInspectorView(
    string PlacementId,
    string Header,
    string Original,
    string Section,
    string RevisionPolicy,
    string Access,
    string UpdateState,
    IReadOnlyList<string> ActionRows,
    bool CanOpenOriginal,
    bool CanRevealInFiles,
    bool CanChangeSection,
    bool CanMakeIndependentCopy,
    bool CanRemoveAppearance,
    DateTimeOffset At);

public sealed record ReferenceSectionChangeRequest(
    string PreviewId,
    string PlacementId,
    string NewSection,
    ResourceRef? NewOriginal = null);

public sealed record ReferenceSectionPreview(
    string PreviewId,
    string PlacementId,
    string HostId,
    ResourceRef Original,
    bool SameOriginal,
    bool DeliberatelyReselectedOriginal,
    string NewSection,
    bool Eligible,
    bool Applied,
    string State,
    string? Message,
    DateTimeOffset At);

public sealed record ReferenceInspectorRemoval(
    string PlacementId,
    string HostId,
    bool Removed,
    bool UndoRecorded,
    string? UndoRecordId,
    bool SourceDeleted,
    bool SourceAccessRevoked,
    bool OtherAppearancesAccessRevoked,
    string State,
    string? Message,
    DateTimeOffset At);

/// <summary>Proportionate linking. Live references are offered only where the
/// host can display the source meaningfully and the relationship is useful;
/// incompatible destinations offer a supported independent copy or explicit
/// export instead of an inert live-link control. A reference never grants
/// access to its source, and removing an appearance never deletes the
/// original.</summary>
public sealed record LinkHostDeclaration(
    string HostKind,
    string HostApp,
    IReadOnlyList<string> SupportedTargetTypes,
    bool MeaningfulDisplay,
    bool UsefulRelationship);

public sealed record ProportionateLinkOffer(
    string HostKind,
    string HostApp,
    string TargetType,
    bool LiveLinkOffered,
    string Offer,
    IReadOnlyList<string> Alternatives,
    string Reason,
    bool InertLiveLinkControl);

public sealed record LinkAppearanceRemoval(
    string PlacementId,
    string State,
    bool OriginalDeleted,
    ResourceRef Original,
    string OriginalState,
    string? OriginalContent,
    string? OriginalRevision,
    DateTimeOffset At);

public interface IProportionateLinkingService
{
    Task<LinkHostDeclaration> DeclareHostAsync(LinkHostDeclaration declaration, RequestContext ctx, CancellationToken ct = default);
    Task<ProportionateLinkOffer> EvaluateOfferAsync(string hostKind, string targetType, RequestContext ctx, CancellationToken ct = default);
    Task<LinkAppearanceRemoval> RemoveAppearanceAsync(string placementId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Recovery after interruption. Reopening an interrupted artifact
/// shows a recovery banner naming the recovered draft, last saved revision and
/// interruption time when known. Open shows the recoverable version, Compare
/// opens a difference view, and Discard removes only that recovery record
/// after scope confirmation. Recovery is not a new document unless Save as
/// copy is chosen. Unknown earlier commits are reconciled before retry, and
/// unsynchronised media/source edits retain their own status.</summary>
public sealed record InterruptionRecordRequest(
    string RecoveryId,
    ResourceRef Resource,
    string DraftContent,
    string? LastSavedRevision = null,
    DateTimeOffset? InterruptionTime = null,
    IReadOnlyDictionary<string, string>? UnsynchronisedStatuses = null,
    IReadOnlyList<string>? PendingOperationIds = null);

public sealed record InterruptionRecoveryRecord(
    string RecoveryId,
    string PrincipalId,
    ResourceRef Resource,
    string DraftId,
    string DraftContent,
    string? LastSavedRevision,
    DateTimeOffset? InterruptionTime,
    string State,
    bool Recoverable,
    Dictionary<string, string> UnsynchronisedStatuses,
    IReadOnlyList<string> PendingOperationIds,
    Dictionary<string, string> ReconciledOwners,
    DateTimeOffset UpdatedAt);

public sealed record RecoveryBanner(
    string RecoveryId,
    string DraftId,
    ResourceRef Resource,
    string RecoveredDraft,
    string? LastSavedRevision,
    DateTimeOffset? InterruptionTime,
    bool InterruptionTimeKnown,
    string State,
    bool Recoverable,
    Dictionary<string, string> UnsynchronisedStatuses,
    bool GenericSavedMessage,
    string? Message,
    bool CreatesNewDocument,
    DateTimeOffset At);

public sealed record RecoveredDraftView(
    string RecoveryId,
    string DraftId,
    ResourceRef Resource,
    string Content,
    bool Recoverable,
    string State,
    bool CreatesNewDocument,
    Dictionary<string, string> UnsynchronisedStatuses,
    bool GenericSavedMessage,
    string? Message,
    DateTimeOffset At);

public sealed record RecoveryComparison(
    string RecoveryId,
    ResourceRef Resource,
    bool HasSavedVersion,
    string? SavedRevision,
    string? SavedContent,
    string RecoveredContent,
    bool HasDifferences,
    IReadOnlyList<string> Differences,
    bool OpensDifferenceView,
    Dictionary<string, string> UnsynchronisedStatuses,
    DateTimeOffset At);

public sealed record RecoveryDiscardResult(
    string RecoveryId,
    string State,
    bool DiscardConfirmed,
    bool RecordRemoved,
    bool ResourceUnchanged,
    bool OtherRecoveriesRetained,
    DateTimeOffset At);

public sealed record RecoverySaveCopyResult(
    string Outcome,
    string RecoveryId,
    ResourceRef? NewDocument,
    bool CreatedNewDocument,
    bool OriginalUnchanged,
    Dictionary<string, string> UnsynchronisedStatuses,
    DateTimeOffset At);

public sealed record RecoveryReconcileUnknownRequest(string OperationId, string OwningOutcome);

public sealed record RecoveryReconcileResult(
    string RecoveryId,
    IReadOnlyList<string> ConfirmedOperations,
    IReadOnlyList<string> SafeToRetryOperations,
    IReadOnlyList<string> UnresolvedOperations,
    IReadOnlyList<string> BlockedRetryOperations,
    bool RetryAllowed,
    string Message,
    DateTimeOffset At);

public interface IInterruptionRecoveryService
{
    Task<InterruptionRecoveryRecord> RecordInterruptionAsync(InterruptionRecordRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<RecoveryBanner> ReopenArtifactAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default);
    Task<RecoveryBanner> InspectBannerAsync(string recoveryId, RequestContext ctx, CancellationToken ct = default);
    Task<RecoveredDraftView> OpenRecoveredDraftAsync(string recoveryId, RequestContext ctx, CancellationToken ct = default);
    Task<RecoveryComparison> CompareAsync(string recoveryId, RequestContext ctx, CancellationToken ct = default);
    Task<RecoveryDiscardResult> DiscardRecoveredDraftAsync(string recoveryId, bool scopeConfirmed, RequestContext ctx, CancellationToken ct = default);
    Task<RecoverySaveCopyResult> SaveAsCopyAsync(string recoveryId, string newDocumentId, string? title, RequestContext ctx, CancellationToken ct = default);
    Task<RecoveryReconcileResult> ReconcileBeforeRetryAsync(string recoveryId, RequestContext ctx, CancellationToken ct = default);
    Task<RecoveryReconcileResult> ReconcileUnknownCommitAsync(string recoveryId, RecoveryReconcileUnknownRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<RecoveryBanner>> ListRecoveriesAsync(RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Partial results and recovery for a task spanning multiple
/// documents or sources. Each result lists its owner, saved revision and
/// actual state; completed edits remain available when another item fails.
/// Retry runs only failed or uncommitted work after unknown receipts are
/// reconciled. Source changes after a drafted proposal produce a conflict or
/// revised proposal rather than silent overwrite. Generated content retains
/// native objects, assets and source references, exported outputs remain
/// labelled exports, and a stopped task preserves its draft, history, outputs
/// and confirmed effects.</summary>
public sealed record PartialTaskRequest(
    string TaskId,
    string Objective,
    IReadOnlyList<ResourceRef> Sources,
    string? DraftContent = null,
    IReadOnlyList<string>? ConfirmedEffects = null);

public sealed record PartialResultItemInput(
    string ItemId,
    ResourceRef Owner,
    string SavedRevision,
    string State,
    string? Detail = null,
    string? ResultContent = null,
    string? OperationId = null,
    IReadOnlyList<string>? NativeObjects = null,
    IReadOnlyList<string>? Assets = null,
    IReadOnlyList<ResourceRef>? SourceReferences = null,
    bool IsExport = false,
    string? ExportLabel = null);

public sealed record PartialResultItemView(
    string ItemId,
    ResourceRef Owner,
    string SavedRevision,
    string State,
    string? Detail,
    string? ResultContent,
    bool Available,
    string? OperationId,
    IReadOnlyList<string> NativeObjects,
    IReadOnlyList<string> Assets,
    IReadOnlyList<ResourceRef> SourceReferences,
    bool IsExport,
    string? ExportLabel,
    string OutputLabel,
    string? ProposalContent,
    string? ProposalBaseRevision,
    string ProposalState,
    string? AppliedContent,
    DateTimeOffset At);

public sealed record PartialTaskView(
    string TaskId,
    string PrincipalId,
    string Objective,
    IReadOnlyList<ResourceRef> Sources,
    string State,
    bool Stopped,
    string? DraftContent,
    IReadOnlyList<string> History,
    IReadOnlyList<string> ConfirmedEffects,
    IReadOnlyList<PartialResultItemView> Results,
    DateTimeOffset At);

public sealed record PartialRetryResult(
    string TaskId,
    IReadOnlyList<string> RetriedItems,
    IReadOnlyList<string> CompletedItemsRetained,
    IReadOnlyList<string> UncertainReceipts,
    bool HasUncertainReceipts,
    IReadOnlyList<PartialResultItemView> Results,
    string Message,
    DateTimeOffset At);

public sealed record PartialReconcileResult(
    string TaskId,
    string ItemId,
    string OwningOutcome,
    string State,
    bool Confirmed,
    PartialTaskView Task,
    DateTimeOffset At);

public sealed record PartialProposalResult(
    string TaskId,
    string ItemId,
    string Outcome,
    bool Applied,
    bool SourceChanged,
    string? AppliedContent,
    PartialResultItemView Item,
    string? Message,
    DateTimeOffset At);

public interface IPartialResultsService
{
    Task<PartialTaskView> StartTaskAsync(PartialTaskRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<PartialResultItemView> RecordItemAsync(string taskId, PartialResultItemInput input, RequestContext ctx, CancellationToken ct = default);
    Task<PartialTaskView> InspectTaskAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<PartialRetryResult> RetryAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<PartialReconcileResult> ReconcileReceiptAsync(string taskId, string itemId, string owningOutcome, RequestContext ctx, CancellationToken ct = default);
    Task<PartialProposalResult> DraftProposalAsync(string taskId, string itemId, string content, string expectedSourceRevision, RequestContext ctx, CancellationToken ct = default);
    Task<PartialProposalResult> ApplyProposalAsync(string taskId, string itemId, string currentSourceRevision, RequestContext ctx, CancellationToken ct = default);
    Task<PartialProposalResult> ReviseProposalAsync(string taskId, string itemId, string content, string expectedSourceRevision, RequestContext ctx, CancellationToken ct = default);
    Task<PartialTaskView> StopTaskAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Clipboard payload. Copy stores selected structured content,
/// styles, assets and reference metadata together with plain-text and image
/// fallbacks. Native paste into a compatible Work editor uses the editable
/// representation; text fields use the text representation. Copy never
/// executes embedded scripts, fetches an unauthorised source or grants its
/// permissions; retained assets stay pasteable after the original view
/// closes only where retention is permitted.</summary>
public sealed record ClipboardCopyRequest(
    string CopyId,
    string SourceApp,
    string StructuredContent,
    string PlainTextFallback,
    string? ImageFallback = null,
    IReadOnlyDictionary<string, string>? Styles = null,
    IReadOnlyList<string>? Assets = null,
    IReadOnlyList<ResourceRef>? ReferenceMetadata = null,
    IReadOnlyList<string>? EmbeddedScripts = null,
    IReadOnlyList<ResourceRef>? SourcesToFetch = null,
    bool RetentionAllowed = true,
    string? SourceViewId = null);

public sealed record ClipboardPayloadView(
    string CopyId,
    string PrincipalId,
    string SourceApp,
    string StructuredContent,
    Dictionary<string, string> Styles,
    IReadOnlyList<string> Assets,
    IReadOnlyList<ResourceRef> ReferenceMetadata,
    string PlainTextFallback,
    string? ImageFallback,
    bool Retained,
    string RetentionState,
    bool IsOpenForPaste,
    bool ScriptsStripped,
    bool ScriptExecuted,
    bool UnauthorisedSourceFetched,
    bool GrantedSourcePermission,
    IReadOnlyList<string> BlockedSources,
    bool AssetsRetainedAfterViewClose,
    string? SourceViewId,
    DateTimeOffset? SourceViewClosedAt,
    DateTimeOffset CreatedAt);

public sealed record ClipboardPasteResult(
    string CopyId,
    string TargetId,
    string TargetKind,
    string Mode,
    string Content,
    Dictionary<string, string> Styles,
    IReadOnlyList<string> Assets,
    IReadOnlyList<ResourceRef> ReferenceMetadata,
    string? ImageFallback,
    bool AssetsRetainedAfterViewClose,
    bool ScriptsExecuted,
    bool UnauthorisedSourceFetched,
    bool GrantedSourcePermission,
    DateTimeOffset At);

public interface IClipboardPayloadService
{
    Task<ClipboardPayloadView> CopyAsync(ClipboardCopyRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ClipboardPayloadView> CloseSourceViewAsync(string copyId, RequestContext ctx, CancellationToken ct = default);
    Task<ClipboardPasteResult> PasteAsync(string copyId, string targetId, string targetKind, RequestContext ctx, CancellationToken ct = default);
    Task<ClipboardPayloadView> InspectAsync(string copyId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Typed editing operations across UI controls, agents and
/// Automations. All interfaces call the same canonical typed operation for
/// an owner; failed validation has the same effect regardless of interface;
/// outcomes map to saved, pending, conflicted or unavailable UI states; and
/// an alternative interface cannot bypass source permission, host-mode
/// restriction, required Data review or the publication contract.</summary>
public sealed record CrossInterfaceOperationRequest(
    string Interface,
    TypedOperationRequest Operation,
    string HostMode = "edit",
    bool DataMutation = false,
    bool Reviewed = false,
    bool RequiresPublication = false,
    string? PublicationContract = null);

public sealed record CrossInterfaceOperationResult(
    string Interface,
    string OperationId,
    string ActionId,
    string Outcome,
    string UiState,
    string Acceptance,
    string TransportAck,
    string? JobId,
    string? ResultingRevision,
    IReadOnlyList<ResourceRef> ResultingResources,
    IReadOnlyList<string> ConfirmedEffects,
    string? Message,
    DateTimeOffset At);

public interface ICrossInterfaceOperationService
{
    Task<CrossInterfaceOperationResult> ExecuteAsync(CrossInterfaceOperationRequest request,
        IOperationHandler handler, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Editing transaction boundaries and owner-scoped history. A
/// completed typing group, drag, paste, style application or multi-object
/// operation records an attributable document operation; Undo/Redo act in
/// the active editor/selection history rather than a global stack. Preview
/// frames create no undo entries; embedded-original edits use that owner's
/// history while placement changes use the host's. Tooltips name the
/// operation and affected owner when different, commands/bindings are
/// consistent and configurable, and irreversible external effects,
/// completed sends and revoked permissions are never claimed undoable.</summary>
public sealed record EditTransactionRequest(
    string OperationId,
    string ContextId,
    ResourceRef Owner,
    string Kind,
    string Description,
    string ExpectedRevision,
    string ResultRevision,
    string BeforeState,
    string AfterState,
    bool IsPreview = false,
    string? TargetPlacementId = null,
    IReadOnlyList<string>? IrreversibleExternalEffects = null,
    IReadOnlyList<string>? CompletedSends = null,
    IReadOnlyList<string>? RevokedPermissions = null);

public sealed record EditHistoryEntry(
    string OperationId,
    string OwnerId,
    string Kind,
    string Description,
    string ExpectedRevision,
    string ResultRevision,
    string? TargetPlacementId,
    IReadOnlyList<string> PreservedEffects,
    DateTimeOffset RecordedAt);

public sealed record EditHistoryView(
    string ContextId,
    string OwnerId,
    IReadOnlyList<EditHistoryEntry> Undoable,
    IReadOnlyList<EditHistoryEntry> Redoable,
    DateTimeOffset At);

public sealed record EditUndoTooltip(
    string ContextId,
    string OwnerId,
    bool UndoAvailable,
    bool RedoAvailable,
    string? OperationId,
    string? OperationDescription,
    string? UndoTarget,
    bool OwnersDiffer,
    string Tooltip,
    DateTimeOffset At);

public sealed record EditUndoResult(
    string Action,
    string ContextId,
    string OwnerId,
    bool Applied,
    string? OperationId,
    string? OperationDescription,
    string? IntendedTarget,
    string? CurrentState,
    string? ResultingState,
    IReadOnlyList<string> PreservedEffects,
    string? Message,
    DateTimeOffset At);

public sealed record EditCommandBinding(
    string CommandId,
    string Label,
    string Binding,
    bool Enabled,
    bool Configurable,
    string Scope);

public sealed record EditCommandSet(
    string Surface,
    string BindingPreset,
    IReadOnlyList<EditCommandBinding> Commands,
    DateTimeOffset At);

public sealed record EditBindingsRequest(
    string Surface,
    string UndoBinding,
    string RedoBinding);

public interface IEditTransactionService
{
    Task<EditUndoResult> RecordOperationAsync(EditTransactionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<EditUndoResult> UndoAsync(string contextId, ResourceRef owner, RequestContext ctx, CancellationToken ct = default);
    Task<EditUndoResult> RedoAsync(string contextId, ResourceRef owner, RequestContext ctx, CancellationToken ct = default);
    Task<EditHistoryView> InspectHistoryAsync(string contextId, ResourceRef owner, RequestContext ctx, CancellationToken ct = default);
    Task<EditUndoTooltip> GetUndoTooltipAsync(string contextId, ResourceRef historyOwner, ResourceRef activeEditorOwner, RequestContext ctx, CancellationToken ct = default);
    Task<EditCommandSet> ConfigureBindingsAsync(EditBindingsRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<EditCommandSet> GetCommandsAsync(string surface, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Document interaction modes and independent locks. Edit, Suggest
/// (where supported) and View describe document interaction. A spatial lock
/// blocks movement/resizing in its scene while text editing remains
/// governed separately. Agent permission level and source permissions are
/// visible independent controls; View disables authoring commands with a
/// readable explanation; selecting Edit never grants missing account
/// access; agent proposals may be prepared while viewing but apply only
/// under current authoring and access conditions.</summary>
public sealed record DocumentModeRequest(
    string DocumentId,
    ResourceRef Resource,
    string SurfaceKind,
    bool SupportsSuggest,
    bool SpatialLocked = false,
    string InitialMode = "View",
    string InitialAgentPermission = "read-only");

public sealed record DocumentModeState(
    string DocumentId,
    string PrincipalId,
    ResourceRef Resource,
    string SurfaceKind,
    bool SupportsSuggest,
    string Mode,
    string EffectiveMode,
    string AgentPermissionLevel,
    string SourceAccessState,
    string AuthoringAccessState,
    string EffectiveAuthoring,
    bool SpatialLocked,
    string ActiveEditorOwner,
    bool ViewDisablesAuthoring,
    IReadOnlyList<string> VisibleIndependentControls,
    DateTimeOffset At);

public sealed record InteractionOperationResult(
    string DocumentId,
    string OperationKind,
    string Scope,
    bool Applied,
    string Outcome,
    string Explanation,
    string Mode,
    string AgentPermissionLevel,
    string SourceAccessState,
    string AuthoringAccessState,
    bool SpatialLocked,
    DateTimeOffset At);

public sealed record AgentProposalRecord(
    string DocumentId,
    string ProposalId,
    string PrincipalId,
    string Content,
    string Scope,
    string State,
    bool Prepared,
    bool Applied,
    string? Message,
    DateTimeOffset At);

public interface IDocumentModeService
{
    Task<DocumentModeState> ConfigureAsync(DocumentModeRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<DocumentModeState> InspectAsync(string documentId, RequestContext ctx, CancellationToken ct = default);
    Task<DocumentModeState> SetModeAsync(string documentId, string mode, RequestContext ctx, CancellationToken ct = default);
    Task<DocumentModeState> SetAgentPermissionAsync(string documentId, string level, RequestContext ctx, CancellationToken ct = default);
    Task<DocumentModeState> SetSpatialLockAsync(string documentId, bool locked, RequestContext ctx, CancellationToken ct = default);
    Task<InteractionOperationResult> TryOperationAsync(string documentId, string operationKind, string scope, RequestContext ctx, CancellationToken ct = default);
    Task<AgentProposalRecord> PrepareAgentProposalAsync(string documentId, string proposalId, string content, string scope, RequestContext ctx, CancellationToken ct = default);
    Task<AgentProposalRecord> ApplyAgentProposalAsync(string documentId, string proposalId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Sharing a host document with linked originals. Share review lists
/// the host audience and separately lists linked originals whose permissions
/// may prevent viewing, offering each owner's access flow, an allowed snapshot
/// or a restricted link. Host sharing never silently widens source access.
/// Export preview reports included, omitted or placeholder-replaced
/// references; snapshot inclusion is explicit publication that follows
/// source export restrictions.</summary>
public sealed record SharingAudienceMember(string PrincipalId, PrincipalKind Kind);

public sealed record LinkedOriginalInput(
    string ReferenceId,
    ResourceRef Original,
    string OriginalName,
    bool SnapshotRequested = false,
    string? SnapshotContent = null,
    bool ExportAllowed = true,
    bool KeepRestrictedLink = false,
    bool PlaceholderPermitted = true,
    string? PlaceholderText = null);

public sealed record ShareReviewRequest(
    string ShareId,
    ResourceRef Host,
    IReadOnlyList<SharingAudienceMember> HostAudience,
    IReadOnlyList<LinkedOriginalInput> LinkedOriginals);

public sealed record ShareReferenceReview(
    string ReferenceId,
    ResourceRef Original,
    string OriginalName,
    bool MayPreventViewing,
    bool SnapshotRequested,
    bool SnapshotPublished,
    string? SnapshotContent,
    bool ExportAllowed,
    bool KeepRestrictedLink,
    bool PlaceholderPermitted,
    string PlaceholderText,
    IReadOnlyList<string> OfferedActions,
    string OwnerAccessFlowAction,
    string State,
    string? Message,
    DateTimeOffset At);

public sealed record ShareReview(
    string ShareId,
    string PrincipalId,
    ResourceRef Host,
    IReadOnlyList<SharingAudienceMember> HostAudience,
    IReadOnlyList<ShareReferenceReview> References,
    IReadOnlyList<string> RestrictedOriginals,
    bool HostShareWidenedSourceAccess,
    DateTimeOffset At);

public sealed record ShareExportReference(
    string ReferenceId,
    string Disposition,
    string? PlaceholderText,
    string? SnapshotContent,
    string? Message);

public sealed record ShareExportPreview(
    string ShareId,
    string Format,
    IReadOnlyList<ShareExportReference> References,
    IReadOnlyList<string> Included,
    IReadOnlyList<string> Omitted,
    IReadOnlyList<string> Placeholders,
    bool SourceAccessWidened,
    DateTimeOffset At);

public interface ISharingReferencesService
{
    Task<ShareReview> CreateReviewAsync(ShareReviewRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ShareReview> InspectReviewAsync(string shareId, RequestContext ctx, CancellationToken ct = default);
    Task<ShareReferenceReview> SelectActionAsync(string shareId, string referenceId, string action, RequestContext ctx, CancellationToken ct = default);
    Task<ShareExportPreview> PreviewExportAsync(string shareId, string format, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Anchored comment threads. Add comment is available from the
/// selection context menu and Document tools, opens in the right panel with
/// the selected content quoted above the input; Post saves the comment with
/// its anchor and Cancel leaves the document unchanged. Reply, Resolve and
/// Reopen are explicit thread actions. A removed anchor target shows
/// Original location unavailable with the permitted captured excerpt.
/// Deleting a comment requires that comment's own permission and never
/// deletes the selected content. Mentions resolve the selected person, not
/// an arbitrary matching name.</summary>
public sealed record CommentComposerRequest(
    string ComposerId,
    ResourceRef Host,
    string Anchor,
    string SelectedContent,
    bool CaptureExcerptPermitted = true);

public sealed record CommentComposerState(
    string ComposerId,
    string PrincipalId,
    ResourceRef Host,
    string HostRevision,
    string Anchor,
    string SelectedContent,
    string QuotedContent,
    string PanelLocation,
    IReadOnlyList<string> EntryPoints,
    string InputLabel,
    string State,
    string? ThreadId,
    string? CommentId,
    bool DocumentChanged,
    DateTimeOffset At);

public sealed record CommentMentionInput(
    string Token,
    string SelectedPrincipalId,
    string SelectedDisplayName);

public sealed record ResolvedCommentMention(
    string Token,
    string PrincipalId,
    string DisplayName,
    string ResolutionSource);

public sealed record CommentEntryState(
    string CommentId,
    string AuthorPrincipalId,
    string Body,
    string? ParentCommentId,
    string State,
    IReadOnlyList<ResolvedCommentMention> Mentions,
    DateTimeOffset At);

public sealed record CommentThreadState(
    string CommentId,
    string ThreadId,
    string PrincipalId,
    ResourceRef Host,
    string Anchor,
    string SelectedContent,
    string State,
    bool AnchorAvailable,
    string AnchorStatus,
    bool CaptureExcerptPermitted,
    string? CapturedExcerpt,
    string PanelLocation,
    string? QuotedContent,
    IReadOnlyList<CommentEntryState> Entries,
    DateTimeOffset At);

public sealed record CommentPostRequest(
    string Body,
    IReadOnlyList<CommentMentionInput>? Mentions = null);

public sealed record CommentReplyRequest(
    string Body,
    IReadOnlyList<CommentMentionInput>? Mentions = null);

public sealed record CommentDeleteResult(
    string CommentId,
    string EntryId,
    bool Deleted,
    string PermissionRequired,
    bool SelectedContentPreserved,
    string SelectedContent,
    string HostContent,
    string HostRevision,
    CommentThreadState Thread,
    string? Message,
    DateTimeOffset At);

public interface IAnchoredCommentService
{
    Task<CommentComposerState> OpenAddCommentAsync(CommentComposerRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CommentComposerState> CancelAsync(string composerId, RequestContext ctx, CancellationToken ct = default);
    Task<CommentThreadState> PostAsync(string composerId, CommentPostRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CommentThreadState> InspectThreadAsync(string commentId, RequestContext ctx, CancellationToken ct = default);
    Task<CommentThreadState> ReplyAsync(string commentId, CommentReplyRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CommentThreadState> ResolveAsync(string commentId, RequestContext ctx, CancellationToken ct = default);
    Task<CommentThreadState> ReopenAsync(string commentId, RequestContext ctx, CancellationToken ct = default);
    Task<CommentThreadState> RemoveAnchorAsync(string commentId, RequestContext ctx, CancellationToken ct = default);
    Task<CommentDeleteResult> DeleteAsync(string commentId, string entryId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Uncertain external-effect events and retries. An uncertain event
/// shows a Reconcile before retry callout beneath its evidence actions with
/// a highlighted edge and no new attempt yet; the drawer exposes Event,
/// Submitted receipt, Expected target and Current effect rows above the
/// Check result and Close without retry actions. Unknown observations stay
/// unresolved; verified existing effects become confirmed without duplicate
/// submission; verified absence makes the failed operation eligible for a
/// new attributable attempt after rechecking scope, target revision and
/// completed effects. Changed revisions require their own review rather
/// than inheriting obsolete approval, and earlier attempts are never erased.</summary>
public sealed record UncertainEffectEventRequest(
    string EventId,
    string TaskId,
    string ActionId,
    ResourceRef Target,
    string TargetRevision,
    string SubmittedReceipt,
    string ExpectedEffect,
    string CurrentEffect,
    string ScopeKey);

public sealed record EffectPropertyRow(string Label, string Value);

public sealed record EffectAttemptView(
    string AttemptId,
    int AttemptNumber,
    string TargetRevision,
    string ScopeKey,
    string State,
    string? SubmittedReceipt,
    string? Result,
    string? Detail,
    DateTimeOffset At);

public sealed record EffectRetryReview(
    string ReviewId,
    string EventId,
    string TargetRevision,
    string ScopeKey,
    IReadOnlyList<string> CompletedEffects,
    bool Approved,
    bool InheritedFromObsoleteApproval,
    string? PreviousApprovalRef,
    string State,
    string Reason,
    DateTimeOffset At);

public sealed record UncertainEffectEventView(
    string EventId,
    string PrincipalId,
    string TaskId,
    string ActionId,
    ResourceRef Target,
    string TargetRevision,
    string ScopeKey,
    string SubmittedReceipt,
    string ExpectedEffect,
    string CurrentEffect,
    string State,
    bool ConfirmedResult,
    bool Unresolved,
    bool NewAttemptCreated,
    bool DuplicateSubmissionCreated,
    bool CalloutVisible,
    string CalloutPlacement,
    bool HighlightedEdge,
    string CalloutExplanation,
    string CalloutActionLabel,
    string CalloutActionIcon,
    string CalloutActionKind,
    bool DrawerOpen,
    string DrawerTitle,
    IReadOnlyList<EffectPropertyRow> PropertyRows,
    bool CheckResultActionVisible,
    string CheckResultIcon,
    bool CloseWithoutRetryVisible,
    bool RetryAsNewAttemptVisible,
    string RetryActionIcon,
    string? RetryExplanation,
    bool FailedRecordRetained,
    IReadOnlyList<EffectAttemptView> Attempts,
    EffectRetryReview? ActiveReview,
    string? Message,
    DateTimeOffset At);

public sealed record EffectObservationRequest(string Observation, string? Detail = null);

public sealed record EffectRetryAttemptRequest(
    string NewAttemptId,
    string CurrentScopeKey,
    string CurrentTargetRevision,
    IReadOnlyList<string> CompletedEffects);

public sealed record EffectRetryResult(
    string EventId,
    string Outcome,
    bool NewAttemptCreated,
    bool ConfirmedResult,
    bool DuplicateSubmissionCreated,
    bool RequiresOwnReview,
    bool InheritsObsoleteApproval,
    EffectRetryReview? Review,
    IReadOnlyList<string> RetriedCompletedEffects,
    UncertainEffectEventView Event,
    string Message,
    DateTimeOffset At);

public interface IUncertainEffectRetryService
{
    Task<UncertainEffectEventView> RaiseAsync(UncertainEffectEventRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<UncertainEffectEventView> InspectAsync(string eventId, RequestContext ctx, CancellationToken ct = default);
    Task<UncertainEffectEventView> OpenReconcileDrawerAsync(string eventId, RequestContext ctx, CancellationToken ct = default);
    Task<UncertainEffectEventView> CloseWithoutRetryAsync(string eventId, RequestContext ctx, CancellationToken ct = default);
    Task<UncertainEffectEventView> CheckResultAsync(string eventId, EffectObservationRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<EffectRetryResult> RetryAsNewAttemptAsync(string eventId, EffectRetryAttemptRequest request, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Action Log discovery and filters. Opens within the same selected
/// task-record workspace and from conversation activity. The heading and task
/// scope sit above first-row Search (Action, actor, target or receipt
/// placeholder), Task, Run and Attempt filters. An initially expanded Event
/// filters &amp; grouping disclosure holds Actor / worker, Tool / app, Outcome
/// and Time selectors, a Group related events checkbox and X-marked Clear
/// filters. The narrower event list sits left of the selected event's detail
/// pane; rows carry bold action, smaller actor/time/attempt line and a
/// right-hand state badge, with the selected row tinted. Grouped operations
/// add group name, event count and right/down chevron with indented child
/// events when expanded. Previous/Next chevrons flank the page count at the
/// bottom. A pending approval adds a shield-question strip above the list
/// with Open pending approval at its right even when filters exclude that
/// event. Empty results state No matching events. Inspection and filtering
/// never execute an operation.</summary>
public sealed record ActionLogEventRequest(
    string EventId,
    string TaskId,
    string ConversationId,
    string Action,
    string Actor,
    string Tool,
    string Outcome,
    string RunId,
    string AttemptId,
    string Target,
    string Receipt,
    string? StateBadge = null,
    DateTimeOffset? At = null,
    string? GroupId = null,
    string? GroupName = null,
    bool PendingApproval = false,
    string? DetailText = null,
    string? EventState = null,
    string? Input = null,
    string? Output = null,
    string? ExpectedRevision = null,
    string? ResultingRevision = null,
    string? RequestId = null,
    string? PlanStep = null,
    string? PublicEvidenceExplanation = null,
    bool ReconciliationRequired = false,
    string? ApprovalOrReconciliationCallout = null,
    string? CalloutActionLabel = null,
    string? CalloutActionIcon = null,
    string? SavedArtifactRevision = null,
    bool SavedArtifactConfirmed = false,
    string? ExpectedSourceRevision = null,
    string? ResultingSavedRevision = null,
    string? InputReference = null,
    string? VerificationSummary = null,
    string? OperationRecord = null,
    string? ApprovalTargetAudience = null,
    string? InputRevision = null,
    string? ApprovalScope = null);

public sealed record ActionLogOpenRequest(
    string TaskId,
    string? TaskScope = null,
    string? Search = null,
    string? Task = null,
    string? Run = null,
    string? Attempt = null,
    string? Actor = null,
    string? Tool = null,
    string? Outcome = null,
    string? Time = null,
    bool EventFiltersExpanded = true,
    bool GroupRelatedEvents = true,
    bool ClearFilters = false,
    string? SelectedEventId = null,
    int Page = 1,
    int PageSize = 20,
    IReadOnlyList<string>? ExpandedGroupIds = null);

public sealed record ActionLogFilterOption(
    string Value,
    string Label);

public sealed record ActionLogFilter(
    string FilterId,
    string Label,
    string Kind,
    string? Placeholder,
    IReadOnlyList<ActionLogFilterOption> Options,
    string SelectedValue);

public sealed record ActionLogCheckbox(
    string CheckboxId,
    string Label,
    bool Checked);

public sealed record ActionLogEventFiltersDisclosure(
    string DisclosureId,
    string Label,
    bool InitiallyExpanded,
    bool Expanded,
    IReadOnlyList<ActionLogFilter> Filters,
    ActionLogCheckbox GroupRelatedEvents,
    AssumptionActionView ClearFiltersAction,
    bool ClearFiltersEnabled);

public sealed record ActionLogEventRow(
    string EventId,
    string Action,
    string ActionStyle,
    string ActorTimeAttemptLine,
    string MetaStyle,
    string StateBadge,
    string StateBadgePosition,
    bool Selected,
    bool Tinted,
    string RowBackground,
    string DetailText,
    bool Indented,
    bool Visible,
    DateTimeOffset At);

public sealed record ActionLogGroupRow(
    string GroupId,
    string GroupName,
    int EventCount,
    string ChevronIcon,
    string ChevronDirection,
    bool Expanded,
    IReadOnlyList<ActionLogEventRow> Children);

public sealed record ActionLogListEntry(
    string Kind,
    ActionLogEventRow? Event,
    ActionLogGroupRow? Group);

public sealed record ActionLogPagination(
    string Position,
    string Layout,
    int Page,
    int PageSize,
    int PageCount,
    int TotalEventCount,
    string PageLabel,
    AssumptionActionView Previous,
    AssumptionActionView Next,
    DateTimeOffset At);

public sealed record ActionLogEvidenceMarker(
    string MarkerId,
    string Label,
    bool Recorded,
    string Icon,
    string Treatment);

public sealed record ActionLogPropertyRow(
    string Label,
    string Value);

public sealed record ActionLogCalloutView(
    string CalloutId,
    string Kind,
    string Placement,
    string Message,
    string ActionLabel,
    string ActionIcon,
    bool ExecutesOperation,
    string? Title = null,
    string? ButtonLabel = null,
    bool ButtonFilled = false,
    bool ButtonSecondary = false);

public sealed record ActionLogDetailPane(
    string Position,
    string Title,
    string? SelectedEventId,
    string? Placeholder,
    DateTimeOffset At,
    string? CardLayout = null,
    string? ActionHeading = null,
    string? ActionHeadingStyle = null,
    string? PublicEvidenceExplanation = null,
    string? StateBadge = null,
    DateTimeOffset? Timestamp = null,
    string? EventIdentity = null,
    string? StateBadgePosition = null,
    string? DetailText = null,
    IReadOnlyList<ActionLogEvidenceMarker>? EvidenceMarkers = null,
    string? PropertyRowsLayout = null,
    IReadOnlyList<ActionLogPropertyRow>? PropertyRows = null,
    IReadOnlyList<AssumptionActionView>? EvidenceInspectionActions = null,
    ActionLogCalloutView? Callout = null,
    string? EventState = null,
    string? EventStateLabel = null,
    bool ExposesPublicExecutionEvidence = true,
    bool IncludesPrivateModelReasoning = false,
    string? ApprovalState = null,
    string? ApprovalStateLabel = null);

public sealed record ActionLogPendingApprovalStrip(
    bool Visible,
    string Position,
    string AttentionIcon,
    string Message,
    AssumptionActionView OpenAction,
    string ActionPosition,
    string? PendingApprovalEventId,
    DateTimeOffset At,
    string? RouteKind = null,
    bool SecondRouteToSameRecord = false);

public sealed record ActionLogView(
    string Workspace,
    bool UsesTaskRecordWorkspace,
    bool ReachableFromConversationActivity,
    IReadOnlyList<string> EntryPoints,
    string Heading,
    string TaskScope,
    string TaskScopePosition,
    string FilterRowPosition,
    IReadOnlyList<ActionLogFilter> FirstFilterRow,
    ActionLogEventFiltersDisclosure EventFiltersGrouping,
    ActionLogPendingApprovalStrip PendingApprovalStrip,
    string EventListPosition,
    string EventListWidth,
    IReadOnlyList<ActionLogListEntry> EventList,
    ActionLogDetailPane DetailPane,
    ActionLogPagination Pagination,
    bool Empty,
    string? EmptyStateTitle,
    string? EmptyStateGuidance,
    bool InspectionExecutedOperation,
    bool FilteringExecutedOperation,
    DateTimeOffset At);

public sealed record ActionLogPendingApprovalView(
    string EventId,
    string TaskId,
    string Action,
    string StateBadge,
    string ApprovalState,
    string Title,
    string Message,
    bool ExecutedOperation,
    DateTimeOffset At);

/// <summary>Receipt, diff and source inspection. Below the event property rows,
/// the action row begins with file-marked Inspect receipt and comparison-arrows
/// Inspect revision diff, followed by open-book Source &amp; verification.
/// Open saved output appears when a saved artifact revision is attached;
/// list-checks Open plan remains beside the evidence actions. Inspect receipt
/// opens an Operation receipt drawer with the attributable operation record in
/// a scrollable monospace block. Revision comparison opens expected and
/// resulting revision identifiers first, then paired Expected source revision
/// and Resulting saved revision panels where a confirmed artifact exists, or
/// a No confirmed artifact diff callout explaining that no saved comparison
/// is available. Source and verification opens request, plan-step,
/// input-reference, target/range and verification rows with canonical
/// plan/output navigation below. These drawers share a title bar and X-marked
/// Close at the upper right; closing leaves the selected event intact.
/// Opening evidence does not re-execute the action, and historical evidence
/// cannot become a successful effect because the current plan describes one.</summary>
public sealed record ActionLogMonospaceBlock(
    string Content,
    string Font,
    bool Scrollable,
    bool Attributable);

public sealed record ActionLogReceiptDrawer(
    string EventId,
    bool DrawerOpen,
    string Title,
    string TitleBar,
    string CloseIcon,
    string ClosePosition,
    AssumptionActionView CloseAction,
    ActionLogMonospaceBlock OperationRecord,
    string HistoricalEffectState,
    bool EffectSucceeded,
    bool ReExecutedOperation,
    bool CurrentPlanDescriptionAloneConfirmsEffect,
    string Message,
    DateTimeOffset At);

public sealed record ActionLogRevisionDiffPanel(
    string Label,
    string Revision,
    bool ConfirmedArtifact,
    string? Content);

public sealed record ActionLogRevisionDiffDrawer(
    string EventId,
    bool DrawerOpen,
    string Title,
    string TitleBar,
    string CloseIcon,
    string ClosePosition,
    AssumptionActionView CloseAction,
    string ExpectedRevisionIdentifier,
    string ResultingRevisionIdentifier,
    string ExpectedRevisionPosition,
    string ResultingRevisionPosition,
    string PanelPairing,
    ActionLogRevisionDiffPanel? ExpectedSourcePanel,
    ActionLogRevisionDiffPanel? ResultingSavedPanel,
    bool ConfirmedArtifactExists,
    string? NoConfirmedArtifactCallout,
    string HistoricalEffectState,
    bool EffectSucceeded,
    bool ReExecutedOperation,
    bool CurrentPlanDescriptionAloneConfirmsEffect,
    string Message,
    DateTimeOffset At);

public sealed record ActionLogSourceVerificationDrawer(
    string EventId,
    bool DrawerOpen,
    string Title,
    string TitleBar,
    string CloseIcon,
    string ClosePosition,
    AssumptionActionView CloseAction,
    IReadOnlyList<ActionLogPropertyRow> Rows,
    IReadOnlyList<AssumptionActionView> NavigationActions,
    string NavigationPlacement,
    string NavigationStyle,
    string HistoricalEffectState,
    bool EffectSucceeded,
    bool ReExecutedOperation,
    bool CurrentPlanDescriptionAloneConfirmsEffect,
    string Message,
    DateTimeOffset At);

public sealed record ActionLogDrawerClosedView(
    string EventId,
    string TaskId,
    bool DrawerOpen,
    string TitleBar,
    string CloseIcon,
    string ClosePosition,
    AssumptionActionView CloseAction,
    ActionLogDetailPane SelectedEventDetails,
    bool ReExecutedOperation,
    string Message,
    DateTimeOffset At);

/// <summary>Exact pending approvals. A held operation adds a Review this exact
/// operation callout below the detail pane's evidence buttons with a brief
/// held-state explanation and filled shield-check Review pending approval
/// button. The pending-approval strip above the event list is a second route
/// to the same record when filters hide it. Review opens a right-side Review
/// pending operation drawer with X Close in its header, distinct property rows
/// for Exact event, Action, Target / audience, Input revision, Scope and
/// Current state, and an explanation that a changed target or revision needs
/// a new review. Filled check-marked Approve this operation and secondary
/// X-marked Decline appear together and are enabled only while held. Approval
/// records admission without prematurely marking the effect Completed;
/// declining records cancellation before execution; historical approvals stay
/// inspectable evidence and cannot be reused for another target or revision.</summary>
public sealed record ActionLogApprovalDecisionRequest(
    string ExpectedTargetAudience,
    string ExpectedInputRevision,
    string ExpectedScope);

public sealed record ActionLogApprovalDecisionView(
    string DecisionId,
    string Decision,
    string Actor,
    string TargetAudience,
    string InputRevision,
    string Scope,
    bool AdmissionRecorded,
    bool CancelledBeforeExecution,
    bool EffectCompleted,
    bool HistoricalEvidence,
    bool ReusableForAnotherTargetOrRevision,
    DateTimeOffset At);

public sealed record ActionLogPendingApprovalDrawer(
    string EventId,
    string TaskId,
    bool DrawerOpen,
    string Title,
    string PanelLocation,
    string CloseIcon,
    string ClosePosition,
    AssumptionActionView CloseAction,
    IReadOnlyList<ActionLogPropertyRow> PropertyRows,
    string Explanation,
    IReadOnlyList<AssumptionActionView> Actions,
    bool Held,
    bool ActionsAvailable,
    string ApprovalState,
    string CurrentState,
    bool AdmissionRecorded,
    bool EffectCompleted,
    bool CancelledBeforeExecution,
    bool HistoricalApprovalsInspectable,
    bool HistoricalApprovalReusableForAnotherTargetOrRevision,
    IReadOnlyList<ActionLogApprovalDecisionView> ApprovalHistory,
    string Message,
    DateTimeOffset At);

public interface IActionLogService
{
    Task<ActionLogView> RecordAsync(ActionLogEventRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogView> OpenAsync(ActionLogOpenRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogPendingApprovalView> OpenPendingApprovalAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogDetailPane> OpenEventDetailsAsync(string eventId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogReceiptDrawer> OpenReceiptDrawerAsync(string eventId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogRevisionDiffDrawer> OpenRevisionDiffAsync(string eventId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogSourceVerificationDrawer> OpenSourceVerificationAsync(string eventId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogDrawerClosedView> CloseEvidenceDrawerAsync(string eventId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogPendingApprovalDrawer> OpenPendingApprovalDrawerAsync(string eventId, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogPendingApprovalDrawer> ApproveOperationAsync(string eventId, ActionLogApprovalDecisionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ActionLogPendingApprovalDrawer> DeclineOperationAsync(string eventId, ActionLogApprovalDecisionRequest request, RequestContext ctx, CancellationToken ct = default);
}
