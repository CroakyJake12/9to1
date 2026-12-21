namespace NineToOne.V10.Contracts;

/// <summary>Organisation Admin frame and People management over a canonical
/// owner-authorised organisation store: layout/header/navigation destinations,
/// People table/search/selection, invitation review/send/outcomes, membership
/// actions, and authoritative seat-capacity checking on acceptance.</summary>
public sealed record OrganisationMemberInput(
    string MemberId,
    string Name,
    string Address,
    string Role,
    string State = "Active",
    IReadOnlyList<string>? Assignments = null,
    bool OrganisationFundedAdmission = false,
    IReadOnlyList<string>? SharedAssets = null,
    IReadOnlyList<string>? Schedules = null,
    IReadOnlyList<string>? TeamAiResponsibilities = null);

public sealed record OrganisationInvitationInput(
    string InvitationId,
    string Recipient,
    string Role,
    string State = "Invited");

public sealed record OrganisationAdminStartRequest(
    string OrganisationId,
    string OrganisationName,
    string EffectiveRole,
    int SeatCapacity,
    IReadOnlyList<OrganisationMemberInput> Members,
    IReadOnlyList<string>? EligibleOrganisations = null,
    IReadOnlyList<OrganisationInvitationInput>? Invitations = null,
    IReadOnlyList<OrganisationRoleInput>? Roles = null,
    IReadOnlyList<OrganisationPolicyInput>? Policies = null,
    IReadOnlyList<string>? ActorCapabilities = null,
    string? ActorDelegationLimit = null,
    IReadOnlyList<OrganisationFeatureChoiceInput>? Features = null,
    IReadOnlyList<OrganisationRequiredPackageInput>? RequiredPackages = null,
    IReadOnlyList<OrganisationSharedResourceInput>? SharedResources = null,
    IReadOnlyList<OrganisationDeviceInput>? EnrolledDevices = null,
    IReadOnlyList<OrganisationTeamAgentInput>? TeamAgents = null);

public sealed record OrganisationAdminOpenRequest(
    string OrganisationId,
    string SelectedDestination = "Overview",
    string? InspectorKind = null,
    bool NarrowScreen = false);

public sealed record AdminDestinationView(
    string DestinationId,
    string Label,
    string Icon,
    bool Selected,
    string OrganisationId);

public sealed record OrganisationAdminPageView(
    string OrganisationId,
    string OrganisationName,
    string HeaderTitle,
    string WorkspaceLabel,
    string AuditLogLabel,
    AssumptionActionView AuditLogAction,
    string InvitePeopleLabel,
    AssumptionActionView InvitePeopleAction,
    bool InvitePeopleFilled,
    bool HeaderActionsAtRight,
    string OrganisationAvatar,
    string EffectiveRole,
    string? OrganisationSwitcherChevron,
    IReadOnlyList<string> EligibleOrganisations,
    string CentralWorkArea,
    string SelectedDestination,
    IReadOnlyList<AdminDestinationView> Destinations,
    bool SelectingEntryRetainsOrganisationIdentity,
    bool NeverOpensOtherOrganisationSimilarlyNamedResource,
    bool RightInspectorVisible,
    string RightInspectorTitle,
    bool RightInspectorBecomesLabelledDrawerOnNarrowScreens,
    bool NarrowScreen,
    string DrawerLabel,
    PeoplePageView? PeoplePage,
    string Message,
    DateTimeOffset At);

public sealed record PeopleOpenRequest(
    string OrganisationId,
    string Filter = "Members",
    string? Search = null,
    int Page = 1,
    int PageSize = 10);

public sealed record PeopleSelectionRequest(
    string OrganisationId,
    string MemberId);

public sealed record PeopleRowView(
    string RowId,
    string RowKind,
    string Avatar,
    string Name,
    string Address,
    string Role,
    string State,
    string StateBadge,
    bool Selected,
    bool CheckboxAvailable,
    AssumptionActionView DetailsAction,
    AssumptionActionView EllipsisAction,
    IReadOnlyList<AssumptionActionView> AvailableActions,
    bool EllipsisActionAlwaysAvailable,
    string? BlockedActionReason);

public sealed record OrganisationMemberDetailView(
    string OrganisationId,
    string PersonId,
    string Name,
    string Address,
    string Avatar,
    string MembershipState,
    string StateBadge,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Assignments,
    IReadOnlyList<AssumptionActionView> AvailableActions,
    AssumptionActionView DetailsAction,
    bool CheckboxSeparateFromDetailsAction,
    string Message,
    DateTimeOffset At);

public sealed record PeoplePageView(
    string OrganisationId,
    string Title,
    string Explanation,
    int OccupiedSeats,
    int AvailableSeats,
    string SeatSummary,
    IReadOnlyList<string> FilterSelectors,
    string ActiveFilter,
    bool FilterSelectorsLeftOfSearch,
    string SearchLabel,
    string? Search,
    IReadOnlyList<PeopleRowView> Rows,
    string? SelectedPersonId,
    OrganisationMemberDetailView? Detail,
    int SelectedCount,
    string ClearSelectionLabel,
    bool ClearSelectionVisible,
    bool BulkSelectionDoesNotReplaceDetailsAction,
    bool ChangingFiltersCannotSilentlyIncludePeople,
    int DisplayedCount,
    int TotalCount,
    int Page,
    int PageSize,
    bool LoadMoreAvailable,
    bool PageControlsShowDisplayedCount,
    bool PreservesCurrentFilter,
    string Message,
    DateTimeOffset At);

public sealed record InvitationReviewRequest(
    string OrganisationId,
    IReadOnlyList<string> Recipients,
    string Role);

public sealed record InvitationReviewView(
    string OrganisationId,
    string TargetOrganisation,
    IReadOnlyList<string> Recipients,
    string Role,
    int OccupiedSeats,
    int AvailableSeats,
    int RequiredSeats,
    bool CapacitySufficient,
    IReadOnlyList<string> DuplicateRecipients,
    IReadOnlyList<string> AlreadyActiveRecipients,
    IReadOnlyList<string> InvalidRecipients,
    IReadOnlyList<string> EligibleRecipients,
    bool IdentifiesRecipientIssuesBeforeSend,
    string SendInvitationsLabel,
    bool SendingDoesNotCreateActiveMembership,
    string Message,
    DateTimeOffset At);

public sealed record InvitationSendRequest(
    string OrganisationId,
    IReadOnlyList<string> Recipients,
    string Role,
    bool ReviewConfirmed);

public sealed record RecipientOutcomeView(
    string Recipient,
    string State,
    string Detail);

public sealed record InvitationSendResultView(
    string OrganisationId,
    IReadOnlyList<RecipientOutcomeView> Outcomes,
    IReadOnlyList<string> DistinctOutcomeStates,
    bool SendingCreatedActiveMembership,
    string Message,
    DateTimeOffset At);

public sealed record InvitationOutcomeRequest(
    string OrganisationId,
    string InvitationId,
    string State);

public sealed record InvitationAcceptRequest(
    string OrganisationId,
    IReadOnlyList<string> InvitationIds,
    int? ExpectedAvailableSeats = null,
    IReadOnlyList<string>? DraftSelection = null);

public sealed record InvitationAcceptResultView(
    string OrganisationId,
    IReadOnlyList<RecipientOutcomeView> Outcomes,
    IReadOnlyList<string> SucceededRecipients,
    IReadOnlyList<string> FailedRecipients,
    bool CapacityConflict,
    int? ExpectedAvailableSeats,
    int ActualAvailableSeatsBefore,
    int UpdatedOccupiedSeats,
    int UpdatedAvailableSeats,
    bool DraftSelectionPreserved,
    bool ReportsPerRecipientNotBlanketSuccess,
    string Message,
    DateTimeOffset At);

public sealed record MembershipActionReviewRequest(
    string OrganisationId,
    string TargetId,
    string Action,
    string? NewRole = null);

public sealed record MembershipActionReviewView(
    string OrganisationId,
    string OrganisationName,
    string TargetId,
    string TargetKind,
    string Person,
    string CurrentRole,
    string RequestedAction,
    string? NewRole,
    bool Blocked,
    string? BlockedReason,
    string AffectedAccessOrResponsibilities,
    bool NamesPersonOrganisationAndAffectedAccess,
    bool RequiresConfirmation,
    bool Applied,
    bool DeletesPersonalAccount,
    bool DeletesUnrelatedMemberships,
    string ConfirmLabel,
    string Message,
    DateTimeOffset At);

public interface IOrganisationAdminService
{
    Task<OrganisationAdminPageView> StartAsync(OrganisationAdminStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationAdminPageView> OpenAdminAsync(OrganisationAdminOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PeoplePageView> OpenPeopleAsync(PeopleOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PeoplePageView> ToggleMemberSelectionAsync(PeopleSelectionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PeoplePageView> ClearPeopleSelectionAsync(string organisationId, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationMemberDetailView> OpenPersonAsync(PeopleSelectionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<InvitationReviewView> ReviewInvitationsAsync(InvitationReviewRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<InvitationSendResultView> SendInvitationsAsync(InvitationSendRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<RecipientOutcomeView> UpdateInvitationOutcomeAsync(InvitationOutcomeRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<InvitationAcceptResultView> AcceptInvitationsAsync(InvitationAcceptRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<MembershipActionReviewView> ReviewMembershipActionAsync(MembershipActionReviewRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<MembershipActionReviewView> ApplyMembershipActionAsync(MembershipActionReviewRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
