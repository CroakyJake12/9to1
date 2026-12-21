namespace NineToOne.V10.Contracts;

/// <summary>Organisation shared spaces/communication, devices/team agents
/// and member suspension/handover over the canonical Organisation Admin
/// store.</summary>
public sealed record OrganisationSharedResourceInput(
    string ResourceId,
    string Name,
    string Surface,
    string ResponsiblePeople,
    string EffectiveScope,
    string OwningService,
    string OwningApp,
    bool SupportsConfiguration = true,
    string AccessMode = "Managed through canonical owning service");

public sealed record OrganisationDeviceInput(
    string DeviceId,
    string Name,
    bool Enrolled = true,
    bool PolicyAcknowledged = true,
    bool Reachable = true,
    string? PolicyRevision = null);

public sealed record OrganisationTeamAgentInput(
    string AgentId,
    string Name,
    string Kind,
    string ResponsibleOwnerMemberId,
    string ConfiguredScope,
    string OperationalState,
    IReadOnlyList<string>? AffectedSchedules = null,
    IReadOnlyList<string>? AffectedResources = null,
    IReadOnlyList<string>? PendingWork = null);

public sealed record OrganisationSharedResourcesRequest(
    string OrganisationId,
    string Surface,
    string? SelectedResourceId = null);

public sealed record OrganisationSharedResourceView(
    string ResourceId,
    string Name,
    string Surface,
    string ResponsiblePeople,
    string EffectiveScope,
    string OwningService,
    string OpenInOwningAppLabel,
    AssumptionActionView OpenInOwningAppAction,
    IReadOnlyList<AssumptionActionView> SupportedConfigurationActions,
    bool OpenInOwningAppBesideConfigurationActions,
    bool AccessAndConfigurationManagedThroughOwningService,
    bool AdministrativeAccessDoesNotExposePrivateConversations,
    bool AdministrativeAccessDoesNotExposePersonalFiles,
    bool AdministrativeAccessDoesNotExposePersonalMemory);

public sealed record OrganisationSharedResourcesView(
    string OrganisationId,
    string Surface,
    IReadOnlyList<OrganisationSharedResourceView> Resources,
    string? SelectedResourceLabel,
    OrganisationSharedResourceView? SelectedResource,
    bool AdministrativeAccessDoesNotAutomaticallyExposePrivateData,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationDevicesMeshRequest(
    string OrganisationId);

public sealed record OrganisationDeviceMeshView(
    string DeviceId,
    string Name,
    bool Enrolled,
    bool PolicyAcknowledged,
    bool Reachable,
    string? PolicyRevision,
    bool PolicyAcknowledgementListedIndependentlyOfReachability,
    string StateLabel);

public sealed record OrganisationDevicesMeshView(
    string OrganisationId,
    IReadOnlyList<OrganisationDeviceMeshView> Devices,
    int EnrolledCount,
    int PolicyAcknowledgedCount,
    int ReachableCount,
    bool PolicyAcknowledgementIndependentOfReachability,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationTeamAgentsRequest(
    string OrganisationId,
    string? SelectedAgentId = null);

public sealed record OrganisationTeamAgentView(
    string AgentId,
    string Name,
    string Kind,
    string ResponsibleOwnerMemberId,
    string ResponsibleOwnerName,
    string ConfiguredScope,
    string OperationalState);

public sealed record OrganisationTeamAgentDetailView(
    string AgentId,
    string Name,
    string Kind,
    string ResponsibleOwner,
    string ConfiguredScope,
    string OperationalState,
    IReadOnlyList<string> AffectedSchedules,
    IReadOnlyList<string> AffectedResources,
    IReadOnlyList<string> PendingWork,
    AssumptionActionView ChangeResponsibilityAction,
    bool ViewingDoesNotGrantPrivateSources,
    bool ViewingDoesNotRestartTask,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationTeamAgentsView(
    string OrganisationId,
    IReadOnlyList<OrganisationTeamAgentView> Agents,
    string? SelectedAgentId,
    OrganisationTeamAgentDetailView? Detail,
    bool ViewingDoesNotGrantPrivateSourcesOrRestartTask,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationTeamAgentResponsibilityRequest(
    string OrganisationId,
    string AgentId,
    string NewOwnerMemberId);

public sealed record OrganisationTeamAgentResponsibilityPreviewView(
    string OrganisationId,
    string AgentId,
    string AgentName,
    string CurrentOwner,
    string ProposedOwner,
    IReadOnlyList<string> AffectedSchedules,
    IReadOnlyList<string> AffectedResources,
    IReadOnlyList<string> PendingWork,
    bool PreviewsAffectedSchedulesResourcesPendingWork,
    bool RequiresEligibleOwner,
    bool ViewingDoesNotGrantPrivateSources,
    bool ViewingDoesNotRestartTask,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationSuspensionHandoverRequest(
    string OrganisationId,
    string MemberId,
    string Action = "Suspend");

public sealed record HandoverTransferInput(
    string Item,
    string ToOwnerMemberId);

public sealed record OrganisationSuspensionHandoverApplyRequest(
    string OrganisationId,
    string MemberId,
    string Action,
    IReadOnlyList<HandoverTransferInput> Transfers,
    bool Confirmed = true);

public sealed record OrganisationHandoverTransferView(
    string Item,
    string ToOwnerMemberId,
    string ToOwnerName,
    bool Applied);

public sealed record OrganisationSuspensionHandoverReviewView(
    string OrganisationId,
    string MemberId,
    string MemberName,
    string Action,
    IReadOnlyList<string> OrganisationFundedAdmission,
    IReadOnlyList<string> SharedAssets,
    IReadOnlyList<string> Schedules,
    IReadOnlyList<string> TeamAiResponsibilities,
    IReadOnlyList<string> EligibleTransferOwners,
    bool CanResolveTransfersBeforeCommit,
    IReadOnlyList<string> OfflineCleanupPending,
    bool BlockNewApplicableAccessOnApply,
    bool CompletedWorkRetainsOriginalIdentity,
    bool PersonalDataRetainsOriginalHistory,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationSuspensionHandoverResultView(
    string OrganisationId,
    string MemberId,
    string MemberName,
    string Action,
    bool Applied,
    IReadOnlyList<OrganisationHandoverTransferView> Transfers,
    bool BlockedNewApplicableAccess,
    IReadOnlyList<string> OfflineCleanupPending,
    bool OfflineCleanupRemainsPending,
    bool CompletedWorkRetainsOriginalIdentity,
    bool PersonalDataRetainsOriginalHistory,
    string Message,
    DateTimeOffset At);

public interface IOrganisationSharedServicesService
{
    Task<OrganisationSharedResourcesView> OpenSharedResourcesAsync(
        OrganisationSharedResourcesRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationDevicesMeshView> OpenDevicesMeshAsync(OrganisationDevicesMeshRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationTeamAgentsView> OpenTeamAgentsAsync(OrganisationTeamAgentsRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationTeamAgentResponsibilityPreviewView> PreviewTeamAgentResponsibilityAsync(
        OrganisationTeamAgentResponsibilityRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationSuspensionHandoverReviewView> ReviewSuspensionHandoverAsync(
        OrganisationSuspensionHandoverRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationSuspensionHandoverResultView> ApplySuspensionHandoverAsync(
        OrganisationSuspensionHandoverApplyRequest request, RequestContext ctx, CancellationToken ct = default);
}
