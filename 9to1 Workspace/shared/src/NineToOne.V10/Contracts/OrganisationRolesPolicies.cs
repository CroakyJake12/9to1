namespace NineToOne.V10.Contracts;

/// <summary>Organisation Roles &amp; permissions, effective permission composition
/// and policy drafting over the canonical Organisation Admin store.</summary>
public sealed record OrganisationRoleInput(
    string RoleId,
    string RoleName,
    int Revision,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> TargetScopes,
    string DelegationLimit,
    bool BroadRole = false);

public sealed record OrganisationPolicyInput(
    string PolicyId,
    string Name,
    string State = "Published",
    int Revision = 1,
    string TargetScope = "All members",
    IReadOnlyList<string>? Values = null,
    IReadOnlyList<string>? SelectedPeople = null,
    IReadOnlyList<string>? SelectedDevices = null,
    IReadOnlyList<string>? AiDefinitions = null,
    IReadOnlyList<string>? Conflicts = null,
    bool RequiredDenial = false,
    IReadOnlyList<string>? EffectiveModelAppChoices = null,
    IReadOnlyList<string>? RequiredActions = null,
    string? ConnectorReadiness = null,
    IReadOnlyList<string>? PackageDependencies = null,
    string? ApprovalConstraints = null,
    string? DeviceEnforcementSummary = null,
    IReadOnlyList<string>? Exceptions = null,
    IReadOnlyList<OrganisationPolicyTargetInput>? Targets = null);

public sealed record OrganisationRolesRequest(
    string OrganisationId,
    string? SelectedRoleId = null,
    string? SelectedCapability = null);

public sealed record CapabilityDetailView(
    string CapabilityId,
    string Meaning,
    IReadOnlyList<string> Dependencies,
    bool Selected);

public sealed record OrganisationRoleRowView(
    string RoleId,
    string RoleName,
    int Revision,
    int EffectiveMemberCount,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> TargetScopes,
    string DelegationLimit,
    bool Staged,
    bool Selected);

public sealed record OrganisationRoleDetailView(
    string RoleId,
    string RoleName,
    int Revision,
    int EffectiveMemberCount,
    IReadOnlyList<CapabilityDetailView> Capabilities,
    CapabilityDetailView? SelectedCapability,
    IReadOnlyList<string> TargetScopes,
    string DelegationLimit,
    bool Staged,
    bool PreviewAffectedMemberships,
    IReadOnlyList<string> AffectedMemberships,
    bool CannotGrantBeyondOwnBoundary,
    string Message);

public sealed record OrganisationRolesPageView(
    string OrganisationId,
    string Title,
    IReadOnlyList<string> ColumnOrder,
    IReadOnlyList<OrganisationRoleRowView> Roles,
    string? SelectedRoleId,
    OrganisationRoleDetailView? Detail,
    IReadOnlyList<string> ActorCapabilities,
    string ActorDelegationLimit,
    bool CannotGrantBeyondOwnBoundary,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationRoleSaveRequest(
    string OrganisationId,
    string RoleId,
    int DisplayedRevision,
    string RoleName,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> TargetScopes,
    string DelegationLimit);

public sealed record OrganisationRoleSaveResultView(
    string RoleId,
    bool Staged,
    int StagedRevision,
    IReadOnlyList<string> AffectedMemberships,
    string Preview,
    bool Published,
    string Message,
    DateTimeOffset At);

public sealed record EffectiveOrganisationPermissionRequest(
    string OrganisationId,
    string? MemberId = null,
    string? TargetId = null);

public sealed record EffectivePermissionLayerView(
    string Kind,
    string Value,
    bool Allowed,
    bool Locked,
    bool Editable,
    string? LockingPolicy);

public sealed record EffectiveOrganisationPermissionView(
    string OrganisationId,
    string Person,
    string Target,
    IReadOnlyList<EffectivePermissionLayerView> Layers,
    string RoleValue,
    string MandatoryPolicyValue,
    string ObjectAccessValue,
    string TrustValue,
    string DeviceValue,
    string ProductEntitlement,
    string AdministrativePrivilege,
    bool ProductEntitlementShownSeparatelyFromAdministrativePrivilege,
    bool BroadRoleGrantCannotOverrideRequiredDenial,
    bool LockedValuesNamePolicy,
    bool EditableDefaultsRetainDifferentTreatment,
    bool RequiredDenialApplied,
    string EffectiveOutcome,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationPoliciesRequest(
    string OrganisationId);

public sealed record PolicyRowView(
    string PolicyId,
    string Name,
    int Revision,
    int LastEnforcedRevision,
    string State,
    string TargetScope,
    bool HasUnpublishedDraft);

public sealed record OrganisationPoliciesView(
    string OrganisationId,
    string Title,
    IReadOnlyList<string> ColumnOrder,
    IReadOnlyList<PolicyRowView> Policies,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationPolicyRequest(
    string OrganisationId,
    string PolicyId);

public sealed record PolicyValidationErrorView(
    string Control,
    string Message);

public sealed record OrganisationPolicyDetailView(
    string OrganisationId,
    string PolicyId,
    string Name,
    int Revision,
    int LastEnforcedRevision,
    string State,
    string TargetScope,
    IReadOnlyList<string> EditableValues,
    bool MainPaneContainsEditableValues,
    string PreviewInspectorTitle,
    IReadOnlyList<string> SelectedPeople,
    IReadOnlyList<string> SelectedDevices,
    IReadOnlyList<string> AiDefinitions,
    IReadOnlyList<string> Conflicts,
    bool PreviewInspectorNamesSelectedPeopleDevicesAiDefinitionsAndConflicts,
    bool RequiredDenial,
    IReadOnlyList<PolicyValidationErrorView> ValidationErrors,
    bool ActionableErrorsNextToControls,
    bool DraftSaved,
    bool Published,
    bool ReplacedLastEnforcedRevision,
    string SaveDraftLabel,
    string ValidateLabel,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationPolicyDraftSaveRequest(
    string OrganisationId,
    string PolicyId,
    string Name,
    string TargetScope,
    IReadOnlyList<string> Values,
    IReadOnlyList<string>? SelectedPeople = null,
    IReadOnlyList<string>? SelectedDevices = null,
    IReadOnlyList<string>? AiDefinitions = null,
    IReadOnlyList<string>? Conflicts = null,
    bool RequiredDenial = false);

public interface IOrganisationRolesPoliciesService
{
    Task<OrganisationRolesPageView> OpenRolesAsync(OrganisationRolesRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationRoleSaveResultView> SaveRoleAsync(OrganisationRoleSaveRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<EffectiveOrganisationPermissionView> OpenEffectivePermissionAsync(
        EffectiveOrganisationPermissionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationPoliciesView> OpenPoliciesAsync(OrganisationPoliciesRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationPolicyDetailView> OpenPolicyAsync(OrganisationPolicyRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationPolicyDetailView> SavePolicyDraftAsync(OrganisationPolicyDraftSaveRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationPolicyDetailView> ValidatePolicyAsync(OrganisationPolicyRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
