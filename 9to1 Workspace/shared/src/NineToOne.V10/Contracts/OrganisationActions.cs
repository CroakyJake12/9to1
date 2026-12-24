namespace NineToOne.V10.Contracts;

/// <summary>Organisation action review under ACT-01 for real file moves,
/// event changes, message submission, automation activation and device
/// actions. A read-only agent can draft but cannot acquire edit/send
/// authority. Already authorised instructions retain the shared
/// permission/Control policy without redundant approval. Authorised actions
/// dispatch through the canonical operation runtime to the owning service.</summary>
public sealed record OrganisationSharedActionPolicy(
    string PolicyRef,
    string PermissionPolicyRef,
    string ControlPolicyRef,
    string ActionKind,
    string Target,
    string ProposedEffect,
    string ExpectedRevision,
    string ParametersHash,
    bool Authorised = true,
    bool ControlActive = true);

public sealed record OrganisationActionDraftRequest(
    string ActionId,
    string Kind,
    string OwningService,
    string TaskId,
    string ConversationId,
    string AgentAuthority,
    string Target,
    string ProposedEffect,
    string DraftContent,
    string ExactParametersHash,
    string ExpectedRevision,
    OrganisationSharedActionPolicy? SharedPolicy = null);

public sealed record OrganisationActionReviewView(
    string ActionId,
    string PrincipalId,
    string Kind,
    string KindLabel,
    string OwningService,
    string TaskId,
    string ConversationId,
    string AgentAuthority,
    string Target,
    string ProposedEffect,
    string DraftContent,
    string ExactParametersHash,
    string ExpectedRevision,
    string State,
    bool IsDraft,
    bool ExecutionAuthorised,
    bool EditOrSendAuthorityGranted,
    bool NewApprovalRequired,
    bool ApprovalRequested,
    string? ApprovalRef,
    bool ExistingPolicyRetained,
    bool RedundantApprovalAvoided,
    string? PolicyRef,
    string? PermissionPolicyRef,
    string? ControlPolicyRef,
    string? PermissionDecisionId,
    string? PermissionReason,
    string? ExecutionReceiptId,
    string? ExecutionResultReference,
    string? ExecutionFailureReason,
    string Message,
    DateTimeOffset At);

public interface IOrganisationActionReviewService
{
    Task<OrganisationActionReviewView> DraftAsync(OrganisationActionDraftRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationActionReviewView> OpenAsync(string actionId, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationActionReviewView> ReviewAsync(string actionId, RequestContext ctx,
        CancellationToken ct = default);
    Task<OperationDispatchResult> ExecuteAsync(string actionId, IOperationHandler handler,
        RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<OrganisationActionReviewView>> ListRecentActionsAsync(RequestContext ctx,
        CancellationToken ct = default);
}
