namespace NineToOne.V10.Contracts;

/// <summary>Permissions &amp; trust page, grant detail and narrow/revoke/block
/// workflow over the canonical Guardian grant store. Row selection opens the
/// detail without renewing or expanding access; grant detail keeps exact
/// caller identity/scope, timestamps, granted scope/exclusions and separate
/// Narrow access/Revoke/Block caller meanings. Narrow previews a restriction
/// before Save; Revoke blocks new applicable actions after authority applies
/// revocation and revalidates pending operations, leaves unacknowledged
/// offline targets visibly pending and does not pretend to undo historical
/// completed effects; Block caller prevents fresh requests according to the
/// selected scope.</summary>
public sealed record PermissionsPageRequest(
    string? SelectedGrantId = null,
    string ActiveTab = "Granted access");

public sealed record PermissionsGrantRowView(
    string GrantId,
    string CallerIcon,
    string CallerName,
    string CallerKind,
    bool CallerIconNameKindFirst,
    string PermittedTargets,
    string PermittedActions,
    bool PermittedTargetsAndActionsNext,
    string TrustDurationOrApprovalCondition,
    bool TrustDurationOrApprovalConditionLast,
    bool Selected,
    bool OpensDetail,
    bool RenewsOrExpandsAccess);

public sealed record PermissionsGrantScopeView(
    string ResourcePattern,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<string> ImportantExclusions);

public sealed record PermissionsGrantDetailView(
    string GrantId,
    string CallerIdentity,
    string CallerIcon,
    string CallerKind,
    string ExactCallerIdentityAndScope,
    bool CallerIdentityAndScopeFirst,
    string CreatedLabel,
    DateTimeOffset Created,
    string ExpiresLabel,
    DateTimeOffset? Expires,
    string LastUsedLabel,
    DateTimeOffset? LastUsed,
    bool TimestampsWhenKnown,
    string GrantedScopeLabel,
    IReadOnlyList<PermissionsGrantScopeView> GrantedScopes,
    bool ImportantExclusionsIdentified,
    string NarrowAccessLabel,
    string RevokeLabel,
    string BlockCallerLabel,
    bool ActionsAtBottom,
    bool ActionsHaveSeparateMeanings,
    string NarrowAccessMeaning,
    string RevokeMeaning,
    string BlockCallerMeaning,
    bool NarrowAccessSecondaryEmphasis,
    bool RevokeDestructiveEmphasis,
    bool BlockCallerDestructiveEmphasis,
    bool DestructiveEmphasisOnlyOnRemoveAccess,
    bool RowSelectionRenewsOrExpandsAccess,
    string Message,
    DateTimeOffset At);

public sealed record PermissionsBlockedCallerView(
    string BlockId,
    string CallerIdentity,
    string CallerIcon,
    string CallerKind,
    string Scope,
    string State,
    bool PreventsFreshRequests,
    DateTimeOffset BlockedAt);

public sealed record PermissionsApprovalDefaultView(
    string DefaultId,
    string Label,
    string Condition,
    bool RequiresExplicitApproval);

public sealed record PermissionsPendingTargetView(
    string TargetId,
    string State,
    bool Acknowledged,
    bool VisiblyPending);

public sealed record PermissionsTrustPageView(
    string Heading,
    string AccessPermissionsLabel,
    string ReviewHistoryLabel,
    AssumptionActionView ReviewHistoryAction,
    IReadOnlyList<string> Tabs,
    string ActiveTab,
    string GrantedAccessTabLabel,
    string BlockedCallersTabLabel,
    string ApprovalDefaultsTabLabel,
    bool GrantedAccessTabSelected,
    bool BlockedCallersTabSelected,
    bool ApprovalDefaultsTabSelected,
    IReadOnlyList<string> GrantColumns,
    IReadOnlyList<PermissionsGrantRowView> GrantRows,
    string? SelectedGrantId,
    PermissionsGrantDetailView? Detail,
    IReadOnlyList<PermissionsBlockedCallerView> BlockedCallers,
    IReadOnlyList<PermissionsApprovalDefaultView> ApprovalDefaults,
    IReadOnlyList<PermissionsPendingTargetView> PendingOfflineTargets,
    bool RowSelectionDoesNotRenewOrExpandAccess,
    string Message,
    DateTimeOffset At);

public sealed record PermissionsNarrowRequest(
    string GrantId,
    string ResourcePattern,
    IReadOnlyList<string> RemainingScopes);

public sealed record PermissionsNarrowPreviewView(
    string GrantId,
    string CallerIdentity,
    string OriginalResourcePattern,
    IReadOnlyList<string> OriginalScopes,
    string EditableResourcePattern,
    IReadOnlyList<string> EditableActions,
    bool OpenedCurrentGrantForEditing,
    bool PreviewsResultingRestrictionBeforeSave,
    string ResultingRestriction,
    IReadOnlyList<string> RemovedScopes,
    string SaveLabel,
    string Message,
    DateTimeOffset At);

public sealed record PermissionsRevokeRequest(
    string GrantId,
    string Reason,
    IReadOnlyList<string>? OfflineTargets = null);

public sealed record PermissionsRevokeResultView(
    string GrantId,
    string CallerIdentity,
    string CallerIcon,
    string CallerKind,
    bool NamesGrantAndCaller,
    string Reason,
    bool RevocationAppliedByOwningAuthority,
    bool BlocksNewApplicableActions,
    bool RevalidatesPendingOperations,
    IReadOnlyList<PermissionsPendingTargetView> PendingOfflineTargets,
    bool HistoricalCompletedEffectsRetained,
    bool DoesNotPretendToUndoCompletedEffects,
    string Message,
    DateTimeOffset At);

public sealed record PermissionsBlockCallerRequest(
    string GrantId,
    string Scope,
    string Reason);

public sealed record PermissionsBlockCallerResultView(
    string BlockId,
    string GrantId,
    string CallerIdentity,
    string CallerIcon,
    string CallerKind,
    string Scope,
    string Reason,
    bool PreventsFreshRequestsAccordingToScope,
    bool RevokesExistingGrant,
    DateTimeOffset BlockedAt,
    string Message);

public interface IPermissionsTrustService
{
    Task<PermissionsTrustPageView> OpenPermissionsPageAsync(PermissionsPageRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<PermissionsNarrowPreviewView> PreviewNarrowAccessAsync(PermissionsNarrowRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<PermissionsTrustPageView> SaveNarrowAccessAsync(PermissionsNarrowRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<PermissionsRevokeResultView> RevokeFromPermissionsAsync(PermissionsRevokeRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<PermissionsBlockCallerResultView> BlockCallerAsync(PermissionsBlockCallerRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
