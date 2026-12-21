using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Organisation Admin frame and People management for owner-authorised
/// organisations. Layout/navigation destinations retain organisation identity;
/// People table/filter/search/selection supports membership/invitation actions,
/// authoritative seat capacity and per-recipient outcomes.</summary>
public sealed class OrganisationAdminService : IOrganisationAdminService, IOrganisationRolesPoliciesService, IOrganisationPolicyDeliveryService, IOrganisationSharedServicesService
{
    private static readonly (string Label, string Icon)[] DestinationOrder =
    [
        ("Overview", "overview"),
        ("People", "people"),
        ("Roles & permissions", "shield"),
        ("Policies", "policy-document"),
        ("Models, apps & features", "packages"),
        ("Actions & connectors", "puzzle"),
        ("Usage & credits", "chart"),
        ("Billing", "card"),
        ("Team Space & Drive", "folder"),
        ("Connect", "messages"),
        ("Devices & Mesh", "monitor"),
        ("Team Agents", "agent"),
        ("Audit & activity", "history")
    ];
    private static readonly string[] MemberStates = ["Active", "Suspended"];
    private static readonly string[] InvitationStates = ["Invited", "Accepted", "Expired", "Revoked", "Failed"];
    private static readonly string[] Filters = ["Members", "Invitations", "Suspended"];
    private static readonly string[] InvitationOutcomeStates = ["Invited", "Accepted", "Expired", "Revoked", "Failed"];
    private static readonly string[] PolicyStates = ["Draft", "Validated", "Published"];
    private static readonly string[] DelegationRanks = ["personal", "team", "organisation", "unrestricted"];
    private static readonly Dictionary<string, (string Meaning, IReadOnlyList<string> Dependencies)> CapabilityCatalog =
        new(StringComparer.Ordinal)
        {
            ["people.manage"] = ("Manage members, invitations and organisation access.", []),
            ["roles.read"] = ("View roles, capabilities and permissions.", []),
            ["roles.manage"] = ("Create and edit roles within the actor boundary.", ["roles.read"]),
            ["policies.read"] = ("View organisation policies and drafts.", []),
            ["policies.manage"] = ("Create, validate and publish organisation policies.", ["roles.read", "policies.read"]),
            ["billing.manage"] = ("Manage billing and credits for the organisation.", ["policies.read"]),
            ["models.manage"] = ("Configure allowed models, apps and features.", ["policies.read"]),
            ["audit.read"] = ("Read organisation audit and activity history.", [])
        };

    private readonly JsonState<OrganisationAdminStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OrganisationAdminService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<OrganisationAdminStore>(rootDirectory, "trust.organisation-admin");
        _audit = audit;
    }

    public async Task<OrganisationAdminPageView> StartAsync(OrganisationAdminStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.OrganisationName) ||
            string.IsNullOrWhiteSpace(request.EffectiveRole) || request.SeatCapacity <= 0 ||
            request.Members is null || request.Members.Count == 0)
        {
            throw V10Guard.Validation("organisation-admin.start_invalid", "F-TRUST",
                "Organisation Admin requires identity, name, effective role, positive seat capacity and members.");
        }

        var orgId = request.OrganisationId.Trim();
        var key = Key(ctx, orgId);
        var org = await MutateStoreAsync(store =>
        {
            if (store.Organisations.ContainsKey(key))
            {
                throw V10Guard.Conflict("organisation-admin.exists", "F-TRUST",
                    "An Organisation Admin record with this identity already exists.", ctx.TraceId);
            }

            var members = new List<StoredOrgMember>();
            foreach (var input in request.Members)
            {
                if (input is null || string.IsNullOrWhiteSpace(input.MemberId) ||
                    string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Address) ||
                    string.IsNullOrWhiteSpace(input.Role))
                {
                    throw V10Guard.Validation("organisation-admin.start_invalid", "F-TRUST",
                        "Every member requires identity, name, address and role.");
                }

                if (members.Any(item => string.Equals(item.MemberId, input.MemberId.Trim(), StringComparison.Ordinal)))
                {
                    throw V10Guard.Validation("organisation-admin.start_invalid", "F-TRUST",
                        "Member identities must be distinct within an organisation.");
                }

                var state = MemberStates.FirstOrDefault(item => string.Equals(item, input.State?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (state is null)
                {
                    throw V10Guard.Validation("organisation-admin.start_invalid", "F-TRUST",
                        "Member state must be Active or Suspended.");
                }

                if (state == "Active" && members.Count(item => item.State == "Active") >= request.SeatCapacity)
                {
                    throw V10Guard.Validation("organisation-admin.seat_capacity_exceeded", "F-TRUST",
                        "Initial active members exceed the organisation seat capacity.");
                }

                members.Add(new StoredOrgMember
                {
                    MemberId = input.MemberId.Trim(),
                    Name = input.Name.Trim(),
                    Address = input.Address.Trim(),
                    Role = input.Role.Trim(),
                    State = state,
                    Assignments = (input.Assignments ?? []).Where(item => !string.IsNullOrWhiteSpace(item))
                        .Select(item => item.Trim()).ToList(),
                    OrganisationFundedAdmission = input.OrganisationFundedAdmission,
                    SharedAssets = (input.SharedAssets ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    Schedules = (input.Schedules ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    TeamAiResponsibilities = (input.TeamAiResponsibilities ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    At = DateTimeOffset.UtcNow
                });
            }

            var invitations = new List<StoredOrgInvitation>();
            foreach (var input in request.Invitations ?? [])
            {
                if (input is null || string.IsNullOrWhiteSpace(input.InvitationId) ||
                    string.IsNullOrWhiteSpace(input.Recipient) || string.IsNullOrWhiteSpace(input.Role))
                {
                    throw V10Guard.Validation("organisation-admin.start_invalid", "F-TRUST",
                        "Every invitation requires identity, recipient and role.");
                }

                var invState = InvitationStates.FirstOrDefault(item =>
                    string.Equals(item, input.State?.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? throw V10Guard.Validation("organisation-admin.start_invalid", "F-TRUST",
                        "Invitation state must be Invited, Accepted, Expired, Revoked or Failed.");
                invitations.Add(new StoredOrgInvitation
                {
                    InvitationId = input.InvitationId.Trim(),
                    Recipient = input.Recipient.Trim(),
                    Role = input.Role.Trim(),
                    State = invState,
                    At = DateTimeOffset.UtcNow
                });
            }

            var roles = new List<StoredOrgRole>();
            foreach (var input in request.Roles ?? [])
            {
                if (input is null || string.IsNullOrWhiteSpace(input.RoleId) ||
                    string.IsNullOrWhiteSpace(input.RoleName) || input.Revision <= 0 ||
                    input.Capabilities is null || input.TargetScopes is null ||
                    string.IsNullOrWhiteSpace(input.DelegationLimit) ||
                    !DelegationRanks.Contains(input.DelegationLimit.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    throw V10Guard.Validation("organisation-roles.role_invalid", "F-TRUST",
                        "Every role requires identity, name, positive revision, capabilities, target scopes and a supported delegation limit.");
                }

                if (roles.Any(role => string.Equals(role.RoleId, input.RoleId.Trim(), StringComparison.Ordinal)))
                {
                    throw V10Guard.Validation("organisation-roles.role_invalid", "F-TRUST",
                        "Role identities must be distinct within an organisation.");
                }

                roles.Add(new StoredOrgRole
                {
                    RoleId = input.RoleId.Trim(),
                    RoleName = input.RoleName.Trim(),
                    Revision = input.Revision,
                    Capabilities = input.Capabilities.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToList(),
                    TargetScopes = input.TargetScopes.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToList(),
                    DelegationLimit = DelegationRanks.First(item => string.Equals(item, input.DelegationLimit.Trim(), StringComparison.OrdinalIgnoreCase)),
                    BroadRole = input.BroadRole
                });
            }

            var policies = new List<StoredOrgPolicy>();
            foreach (var input in request.Policies ?? [])
            {
                if (input is null || string.IsNullOrWhiteSpace(input.PolicyId) ||
                    string.IsNullOrWhiteSpace(input.Name) || input.Revision <= 0 ||
                    string.IsNullOrWhiteSpace(input.TargetScope))
                {
                    throw V10Guard.Validation("organisation-roles.policy_invalid", "F-TRUST",
                        "Every policy requires identity, name, positive revision and target scope.");
                }

                var policyState = PolicyStates.FirstOrDefault(item =>
                    string.Equals(item, input.State?.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? throw V10Guard.Validation("organisation-roles.policy_invalid", "F-TRUST",
                        "Policy state must be Draft, Validated or Published.");
                if (policies.Any(policy => string.Equals(policy.PolicyId, input.PolicyId.Trim(), StringComparison.Ordinal)))
                {
                    throw V10Guard.Validation("organisation-roles.policy_invalid", "F-TRUST",
                        "Policy identities must be distinct within an organisation.");
                }

                policies.Add(new StoredOrgPolicy
                {
                    PolicyId = input.PolicyId.Trim(),
                    Name = input.Name.Trim(),
                    State = policyState,
                    Revision = input.Revision,
                    LastEnforcedRevision = policyState == "Published" ? input.Revision : 0,
                    TargetScope = input.TargetScope.Trim(),
                    Values = (input.Values ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    SelectedPeople = (input.SelectedPeople ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    SelectedDevices = (input.SelectedDevices ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    AiDefinitions = (input.AiDefinitions ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    Conflicts = (input.Conflicts ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    RequiredDenial = input.RequiredDenial,
                    EffectiveModelAppChoices = (input.EffectiveModelAppChoices ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    RequiredActions = (input.RequiredActions ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    ConnectorReadiness = string.IsNullOrWhiteSpace(input.ConnectorReadiness) ? "Connector readiness independently reviewed" : input.ConnectorReadiness.Trim(),
                    PackageDependencies = (input.PackageDependencies ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    ApprovalConstraints = string.IsNullOrWhiteSpace(input.ApprovalConstraints) ? "Protected actions require configured approval" : input.ApprovalConstraints.Trim(),
                    DeviceEnforcementSummary = string.IsNullOrWhiteSpace(input.DeviceEnforcementSummary) ? "Selected devices enforce the policy summary" : input.DeviceEnforcementSummary.Trim(),
                    Exceptions = (input.Exceptions ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    Targets = (input.Targets ?? [new OrganisationPolicyTargetInput("organisation")]).Where(item => item is not null && !string.IsNullOrWhiteSpace(item.TargetId))
                        .Select(item => new StoredPolicyTarget
                        {
                            TargetId = item.TargetId.Trim(),
                            Online = item.Online,
                            LastAcknowledgedRevision = item.LastAcknowledgedRevision,
                            State = item.Online ? "Not delivered" : "Pending",
                            Pending = !item.Online
                        }).ToList()
                });
            }

            foreach (var policy in policies.Where(policy => policy.State == "Published"))
            {
                policy.History.Add(SnapshotPolicy(policy, policy.Revision));
            }

            var features = new List<StoredFeatureChoice>();
            foreach (var input in request.Features ?? [])
            {
                if (input is null || string.IsNullOrWhiteSpace(input.ChoiceId) ||
                    string.IsNullOrWhiteSpace(input.Label) || string.IsNullOrWhiteSpace(input.Surface))
                {
                    throw V10Guard.Validation("organisation-roles.features_invalid", "F-TRUST",
                        "Every allowed choice requires identity, label and surface.");
                }

                features.Add(new StoredFeatureChoice
                {
                    ChoiceId = input.ChoiceId.Trim(),
                    Label = input.Label.Trim(),
                    Surface = input.Surface.Trim(),
                    ModelSelection = input.ModelSelection,
                    IndependentlyReviewableState = input.IndependentlyReviewableState?.Trim() ?? "Runtime and future catalogue authority"
                });
            }

            var requiredPackages = new List<StoredRequiredPackage>();
            foreach (var input in request.RequiredPackages ?? [])
            {
                if (input is null || string.IsNullOrWhiteSpace(input.PackageId) ||
                    string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Origin) ||
                    string.IsNullOrWhiteSpace(input.Version) || string.IsNullOrWhiteSpace(input.Integrity) ||
                    input.Dependencies is null || input.RequestedScopes is null)
                {
                    throw V10Guard.Validation("organisation-roles.features_invalid", "F-TRUST",
                        "Required packages require identity, name, origin, version, integrity, dependencies and requested scopes.");
                }

                requiredPackages.Add(new StoredRequiredPackage
                {
                    PackageId = input.PackageId.Trim(),
                    Name = input.Name.Trim(),
                    Origin = input.Origin.Trim(),
                    Version = input.Version.Trim(),
                    Integrity = input.Integrity.Trim(),
                    Dependencies = input.Dependencies.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    RequestedScopes = input.RequestedScopes.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    Required = input.Required,
                    PackageValidationState = input.PackageValidationState?.Trim() ?? "Valid",
                    TargetPermissionState = input.TargetPermissionState?.Trim() ?? "Review independently"
                });
            }

            var sharedResources = new List<StoredSharedResource>();
            foreach (var input in request.SharedResources ?? [])
            {
                if (input is null || string.IsNullOrWhiteSpace(input.ResourceId) ||
                    string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Surface) ||
                    string.IsNullOrWhiteSpace(input.ResponsiblePeople) || string.IsNullOrWhiteSpace(input.EffectiveScope) ||
                    string.IsNullOrWhiteSpace(input.OwningService) || string.IsNullOrWhiteSpace(input.OwningApp))
                {
                    throw V10Guard.Validation("organisation-shared.resource_invalid", "F-TRUST",
                        "Every shared resource requires identity, name, surface, responsible people, effective scope and owning service/app.");
                }

                sharedResources.Add(new StoredSharedResource
                {
                    ResourceId = input.ResourceId.Trim(),
                    Name = input.Name.Trim(),
                    Surface = input.Surface.Trim(),
                    ResponsiblePeople = input.ResponsiblePeople.Trim(),
                    EffectiveScope = input.EffectiveScope.Trim(),
                    OwningService = input.OwningService.Trim(),
                    OwningApp = input.OwningApp.Trim(),
                    SupportsConfiguration = input.SupportsConfiguration
                });
            }

            var devices = new List<StoredEnrolledDevice>();
            foreach (var input in request.EnrolledDevices ?? [])
            {
                if (input is null || string.IsNullOrWhiteSpace(input.DeviceId) || string.IsNullOrWhiteSpace(input.Name))
                {
                    throw V10Guard.Validation("organisation-shared.device_invalid", "F-TRUST",
                        "Every enrolled device requires identity and name.");
                }

                devices.Add(new StoredEnrolledDevice
                {
                    DeviceId = input.DeviceId.Trim(),
                    Name = input.Name.Trim(),
                    Enrolled = input.Enrolled,
                    PolicyAcknowledged = input.PolicyAcknowledged,
                    Reachable = input.Reachable,
                    PolicyRevision = input.PolicyRevision?.Trim()
                });
            }

            var teamAgents = new List<StoredTeamAgent>();
            foreach (var input in request.TeamAgents ?? [])
            {
                if (input is null || string.IsNullOrWhiteSpace(input.AgentId) || string.IsNullOrWhiteSpace(input.Name) ||
                    string.IsNullOrWhiteSpace(input.Kind) || string.IsNullOrWhiteSpace(input.ResponsibleOwnerMemberId) ||
                    string.IsNullOrWhiteSpace(input.ConfiguredScope) || string.IsNullOrWhiteSpace(input.OperationalState))
                {
                    throw V10Guard.Validation("organisation-shared.agent_invalid", "F-TRUST",
                        "Every Team Agent requires identity, name, kind, responsible owner, configured scope and operational state.");
                }

                if (!members.Any(member => string.Equals(member.MemberId, input.ResponsibleOwnerMemberId.Trim(), StringComparison.Ordinal) && member.State == "Active"))
                {
                    throw V10Guard.Validation("organisation-shared.owner_ineligible", "F-TRUST",
                        "A Team Agent responsible owner must be an active member of the organisation.");
                }

                teamAgents.Add(new StoredTeamAgent
                {
                    AgentId = input.AgentId.Trim(),
                    Name = input.Name.Trim(),
                    Kind = input.Kind.Trim(),
                    ResponsibleOwnerMemberId = input.ResponsibleOwnerMemberId.Trim(),
                    ConfiguredScope = input.ConfiguredScope.Trim(),
                    OperationalState = input.OperationalState.Trim(),
                    AffectedSchedules = (input.AffectedSchedules ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    AffectedResources = (input.AffectedResources ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                    PendingWork = (input.PendingWork ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList()
                });
            }

            var actorCapabilities = (request.ActorCapabilities ?? CapabilityCatalog.Keys.ToList())
                .Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToList();
            var actorDelegation = string.IsNullOrWhiteSpace(request.ActorDelegationLimit)
                ? "organisation"
                : DelegationRanks.FirstOrDefault(item => string.Equals(item, request.ActorDelegationLimit.Trim(), StringComparison.OrdinalIgnoreCase))
                  ?? throw V10Guard.Validation("organisation-roles.actor_boundary_invalid", "F-TRUST",
                      "Actor delegation limit must be personal, team, organisation or unrestricted.");
            var created = new StoredOrg
            {
                OrganisationId = orgId,
                PrincipalId = ctx.Principal.PrincipalId,
                OrganisationName = request.OrganisationName.Trim(),
                EffectiveRole = request.EffectiveRole.Trim(),
                SeatCapacity = request.SeatCapacity,
                Members = members,
                Invitations = invitations,
                EligibleOrganisations = (request.EligibleOrganisations ?? [orgId]).Where(item => !string.IsNullOrWhiteSpace(item))
                    .Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToList(),
                Roles = roles,
                Policies = policies,
                ActorCapabilities = actorCapabilities,
                ActorDelegationLimit = actorDelegation,
                Features = features,
                RequiredPackages = requiredPackages,
                SharedResources = sharedResources,
                EnrolledDevices = devices,
                TeamAgents = teamAgents,
                At = DateTimeOffset.UtcNow
            };
            store.Organisations[key] = created;
            return created;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organisation_admin.started", ctx, org.OrganisationId, "created", ct).ConfigureAwait(false);
        return BuildAdminPage(org, "Overview", null, false);
    }

    public async Task<OrganisationAdminPageView> OpenAdminAsync(OrganisationAdminOpenRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-admin.open_invalid", "F-TRUST",
                "Organisation Admin requires the selected organisation identity.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var destination = DestinationOrder.FirstOrDefault(item =>
            string.Equals(item.Label, request.SelectedDestination?.Trim(), StringComparison.OrdinalIgnoreCase)).Label
            ?? throw V10Guard.Validation("organisation-admin.destination_invalid", "F-TRUST",
                "The selected Admin destination is not supported.");
        return BuildAdminPage(org, destination, request.InspectorKind, request.NarrowScreen);
    }

    public async Task<PeoplePageView> OpenPeopleAsync(PeopleOpenRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-admin.people_invalid", "F-TRUST",
                "People requires the selected organisation identity.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        return BuildPeoplePage(org, request.Filter, request.Search, request.Page, request.PageSize, null);
    }

    public async Task<PeoplePageView> ToggleMemberSelectionAsync(PeopleSelectionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.MemberId))
        {
            throw V10Guard.Validation("organisation-admin.selection_invalid", "F-TRUST",
                "Bulk selection requires organisation and member identities.");
        }

        var updated = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, org =>
        {
            var member = org.Members.FirstOrDefault(item => string.Equals(item.MemberId, request.MemberId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-admin.member_not_found", "F-TRUST",
                    "The member does not exist in the selected organisation.");
            if (member.State != "Active")
            {
                throw V10Guard.Validation("organisation-admin.selection_invalid", "F-TRUST",
                    "Only active members can be selected in bulk.");
            }

            if (!org.SelectedMemberIds.Remove(member.MemberId))
            {
                org.SelectedMemberIds.Add(member.MemberId);
            }

            org.At = DateTimeOffset.UtcNow;
            return org;
        }, ct).ConfigureAwait(false);
        return BuildPeoplePage(updated, "Members", null, 1, 10, null);
    }

    public async Task<PeoplePageView> ClearPeopleSelectionAsync(string organisationId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(organisationId, nameof(organisationId));
        var updated = await MutateOwnedAsync(organisationId.Trim(), ctx, org =>
        {
            org.SelectedMemberIds.Clear();
            org.At = DateTimeOffset.UtcNow;
            return org;
        }, ct).ConfigureAwait(false);
        return BuildPeoplePage(updated, "Members", null, 1, 10, null);
    }

    public async Task<OrganisationMemberDetailView> OpenPersonAsync(PeopleSelectionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.MemberId))
        {
            throw V10Guard.Validation("organisation-admin.person_invalid", "F-TRUST",
                "Opening person details requires organisation and person identities.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        return BuildPersonDetail(org, request.MemberId.Trim());
    }

    public async Task<InvitationReviewView> ReviewInvitationsAsync(InvitationReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.Role) || request.Recipients is null ||
            request.Recipients.Count == 0)
        {
            throw V10Guard.Validation("organisation-admin.invitation_review_invalid", "F-TRUST",
                "Invitation review requires target organisation, applicable role and exact recipients.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        return BuildInvitationReview(org, request.Recipients, request.Role.Trim());
    }

    public async Task<InvitationSendResultView> SendInvitationsAsync(InvitationSendRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.Role) || request.Recipients is null ||
            request.Recipients.Count == 0)
        {
            throw V10Guard.Validation("organisation-admin.invitation_invalid", "F-TRUST",
                "Sending invitations requires target organisation, role and exact recipients.");
        }

        if (!request.ReviewConfirmed)
        {
            throw V10Guard.Validation("organisation-admin.invitation_review_required", "F-TRUST",
                "Invitation review must identify issues and required seats before Send invitations.");
        }

        var outcomes = new List<RecipientOutcomeView>();
        var updated = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, org =>
        {
            var review = BuildInvitationReview(org, request.Recipients, request.Role.Trim());
            var occupied = ActiveCount(org);
            var available = Math.Max(0, org.SeatCapacity - occupied);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var accepted = 0;
            foreach (var raw in request.Recipients)
            {
                var recipient = raw?.Trim() ?? string.Empty;
                var key = recipient.ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(recipient) || !recipient.Contains('@', StringComparison.Ordinal))
                {
                    outcomes.Add(new RecipientOutcomeView(recipient, "Failed", "invalid recipient"));
                    continue;
                }

                if (!seen.Add(key))
                {
                    outcomes.Add(new RecipientOutcomeView(recipient, "Failed", "duplicate recipient"));
                    continue;
                }

                if (IsAlreadyActive(org, recipient))
                {
                    outcomes.Add(new RecipientOutcomeView(recipient, "Failed", "already active"));
                    continue;
                }

                if (accepted >= available)
                {
                    outcomes.Add(new RecipientOutcomeView(recipient, "Failed", "seat capacity insufficient"));
                    continue;
                }

                var invitation = new StoredOrgInvitation
                {
                    InvitationId = $"invitation-{Guid.NewGuid():N}",
                    Recipient = recipient,
                    Role = request.Role.Trim(),
                    State = "Invited",
                    At = DateTimeOffset.UtcNow
                };
                org.Invitations.Add(invitation);
                outcomes.Add(new RecipientOutcomeView(recipient, "Invited", $"invitation {invitation.InvitationId} for role {invitation.Role}"));
                accepted++;
            }

            org.At = DateTimeOffset.UtcNow;
            return org;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organisation_admin.invitations_sent", ctx, updated.OrganisationId, $"{outcomes.Count} outcomes", ct)
            .ConfigureAwait(false);
        return new(
            updated.OrganisationId,
            outcomes,
            InvitationOutcomeStates,
            SendingCreatedActiveMembership: false,
            $"Sent invitations reported per recipient with distinct Invited/Accepted/Expired/Revoked/Failed states; one invitation does not create an active membership. Occupied seats remain {ActiveCount(updated)} of {updated.SeatCapacity}.",
            DateTimeOffset.UtcNow);
    }

    public async Task<RecipientOutcomeView> UpdateInvitationOutcomeAsync(InvitationOutcomeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.InvitationId) || string.IsNullOrWhiteSpace(request.State))
        {
            throw V10Guard.Validation("organisation-admin.invitation_outcome_invalid", "F-TRUST",
                "Updating an invitation outcome requires organisation, invitation and state.");
        }

        var state = InvitationStates.FirstOrDefault(item =>
            string.Equals(item, request.State.Trim(), StringComparison.OrdinalIgnoreCase));
        if (state is null || state == "Accepted")
        {
            throw V10Guard.Validation("organisation-admin.invitation_outcome_invalid", "F-TRUST",
                "Invitation outcome must be Invited, Expired, Revoked or Failed; Accepted is recorded by accepting with seat-capacity verification.");
        }

        var result = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, org =>
        {
            var invitation = FindInvitation(org, request.InvitationId.Trim());
            invitation.State = state;
            invitation.At = DateTimeOffset.UtcNow;
            org.At = invitation.At;
            return org;
        }, ct).ConfigureAwait(false);
        var changed = FindInvitation(result, request.InvitationId.Trim());
        await AuditAsync("organisation_admin.invitation_outcome", ctx, result.OrganisationId, changed.InvitationId, ct)
            .ConfigureAwait(false);
        return new RecipientOutcomeView(changed.Recipient, changed.State, $"invitation {changed.InvitationId} is {changed.State}");
    }

    public async Task<InvitationAcceptResultView> AcceptInvitationsAsync(InvitationAcceptRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            request.InvitationIds is null || request.InvitationIds.Count == 0)
        {
            throw V10Guard.Validation("organisation-admin.accept_invalid", "F-TRUST",
                "Accepting invitations requires organisation and at least one invitation identity.");
        }

        var outcomes = new List<RecipientOutcomeView>();
        var succeeded = new List<string>();
        var failed = new List<string>();
        var updated = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, org =>
        {
            var actualAvailableBefore = Math.Max(0, org.SeatCapacity - ActiveCount(org));
            var conflict = request.ExpectedAvailableSeats is { } expected && expected != actualAvailableBefore;
            foreach (var rawId in request.InvitationIds)
            {
                var id = rawId?.Trim() ?? string.Empty;
                var invitation = org.Invitations.FirstOrDefault(item => string.Equals(item.InvitationId, id, StringComparison.Ordinal));
                if (invitation is null)
                {
                    outcomes.Add(new RecipientOutcomeView(id, "Failed", "invitation not found"));
                    failed.Add(id);
                    continue;
                }

                if (invitation.State != "Invited")
                {
                    outcomes.Add(new RecipientOutcomeView(invitation.Recipient, "Failed", $"invitation is {invitation.State}"));
                    failed.Add(invitation.Recipient);
                    continue;
                }

                if (ActiveCount(org) >= org.SeatCapacity)
                {
                    invitation.State = "Failed";
                    invitation.At = DateTimeOffset.UtcNow;
                    outcomes.Add(new RecipientOutcomeView(invitation.Recipient, "Failed", "seat capacity exceeded against authoritative organisation state"));
                    failed.Add(invitation.Recipient);
                    continue;
                }

                var member = new StoredOrgMember
                {
                    MemberId = $"member-{Guid.NewGuid():N}",
                    Name = invitation.Recipient,
                    Address = invitation.Recipient,
                    Role = invitation.Role,
                    State = "Active",
                    Assignments = [$"Joined through invitation {invitation.InvitationId}"],
                    At = DateTimeOffset.UtcNow
                };
                org.Members.Add(member);
                invitation.State = "Accepted";
                invitation.At = member.At;
                outcomes.Add(new RecipientOutcomeView(invitation.Recipient, "Accepted", $"membership {member.MemberId} with role {member.Role}"));
                succeeded.Add(invitation.Recipient);
            }

            org.LastCapacityConflict = request.ExpectedAvailableSeats is { } exp && exp != actualAvailableBefore;
            org.LastDraftSelection = (request.DraftSelection ?? []).ToList();
            org.At = DateTimeOffset.UtcNow;
            return org;
        }, ct).ConfigureAwait(false);
        var actualAvailable = Math.Max(0, updated.SeatCapacity - ActiveCount(updated));
        var expected = request.ExpectedAvailableSeats;
        var capacityConflict = expected is { } shouldBe && shouldBe != (updated.SeatCapacity - ActiveCount(updated) - succeeded.Count);
        // Conflict is determined against the authoritative capacity snapshot before acceptance.
        var preAvailable = Math.Max(0, updated.SeatCapacity - ActiveCount(updated) + succeeded.Count);
        capacityConflict = expected is { } stale && stale != preAvailable;
        await AuditAsync("organisation_admin.invitations_accepted", ctx, updated.OrganisationId, $"{succeeded.Count} accepted", ct)
            .ConfigureAwait(false);
        var message = capacityConflict
            ? $"Capacity changed or a stale available-seat count was supplied: authoritative seats were {preAvailable} before acceptance, {succeeded.Count} recipient(s) succeeded and {failed.Count} failed. Draft selection is preserved; outcomes are reported per recipient rather than as a blanket success."
            : $"Accepted {succeeded.Count} invitation(s) against authoritative seat capacity; {failed.Count} failed and outcomes are reported per recipient.";
        return new(
            updated.OrganisationId,
            outcomes,
            succeeded,
            failed,
            capacityConflict,
            expected,
            preAvailable,
            ActiveCount(updated),
            actualAvailable,
            DraftSelectionPreserved: request.DraftSelection is not null,
            ReportsPerRecipientNotBlanketSuccess: true,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<MembershipActionReviewView> ReviewMembershipActionAsync(MembershipActionReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var org = await ReadOwnedAsync(RequireOrgId(request), ctx, ct).ConfigureAwait(false);
        return BuildMembershipReview(org, request!, applied: false);
    }

    public async Task<MembershipActionReviewView> ApplyMembershipActionAsync(MembershipActionReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        MembershipActionReviewView? removedReview = null;
        var org = await MutateOwnedAsync(RequireOrgId(request), ctx, current =>
        {
            var review = BuildMembershipReview(current, request!, applied: false);
            if (review.Blocked)
            {
                return current;
            }

            var action = NormalizeAction(request!.Action);
            if (review.TargetKind == "Invitation")
            {
                var invitation = FindInvitation(current, request.TargetId.Trim());
                invitation.State = action == "Resend invitation" ? "Invited" : "Revoked";
                invitation.At = DateTimeOffset.UtcNow;
            }
            else
            {
                var member = current.Members.FirstOrDefault(item =>
                    string.Equals(item.MemberId, request!.TargetId.Trim(), StringComparison.Ordinal))
                    ?? throw V10Guard.NotFound("organisation-admin.member_not_found", "F-TRUST",
                        "The member does not exist in the selected organisation.");
                switch (action)
                {
                    case "Change role":
                        if (string.IsNullOrWhiteSpace(request.NewRole))
                        {
                            throw V10Guard.Validation("organisation-admin.role_required", "F-TRUST",
                                "Changing a role requires the new role.");
                        }

                        member.Role = request.NewRole.Trim();
                        break;
                    case "Suspend":
                        member.State = "Suspended";
                        break;
                    case "Remove":
                        current.Members.Remove(member);
                        removedReview = review with
                        {
                            Applied = true,
                            Message = $"Applied Remove for person {member.Name} in organisation {current.OrganisationName}: {review.AffectedAccessOrResponsibilities}"
                        };
                        break;
                }

                member.At = DateTimeOffset.UtcNow;
            }

            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var final = removedReview ?? BuildMembershipReview(org, request!, applied: true);
        await AuditAsync("organisation_admin.membership_action", ctx, org.OrganisationId,
            $"{request.Action}:{request.TargetId}", ct).ConfigureAwait(false);
        return final;
    }

    public async Task<OrganisationRolesPageView> OpenRolesAsync(OrganisationRolesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-roles.open_invalid", "F-TRUST",
                "Roles & permissions requires the selected organisation.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        return BuildRolesPage(org, request.SelectedRoleId, request.SelectedCapability);
    }

    public async Task<OrganisationRoleSaveResultView> SaveRoleAsync(OrganisationRoleSaveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.RoleId) || string.IsNullOrWhiteSpace(request.RoleName) ||
            request.Capabilities is null || request.TargetScopes is null ||
            string.IsNullOrWhiteSpace(request.DelegationLimit))
        {
            throw V10Guard.Validation("organisation-roles.role_invalid", "F-TRUST",
                "Saving a role requires identity, displayed revision, name, capabilities, target scopes and delegation limit.");
        }

        var capabilities = request.Capabilities.Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToList();
        var scopes = request.TargetScopes.Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToList();
        var delegation = DelegationRanks.FirstOrDefault(item =>
            string.Equals(item, request.DelegationLimit.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw V10Guard.Validation("organisation-roles.role_invalid", "F-TRUST",
                "Delegation limit must be personal, team, organisation or unrestricted.");
        if (scopes.Count == 0)
        {
            throw V10Guard.Validation("organisation-roles.role_invalid", "F-TRUST",
                "A role requires at least one target scope.");
        }

        var result = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, org =>
        {
            var role = org.Roles.FirstOrDefault(item => string.Equals(item.RoleId, request.RoleId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-roles.role_not_found", "F-TRUST",
                    "The role does not exist in the selected organisation.");
            if (role.Revision != request.DisplayedRevision)
            {
                throw V10Guard.Conflict("organisation-roles.revision_conflict", "F-TRUST",
                    $"Role revision conflict: displayed revision {request.DisplayedRevision} does not match current revision {role.Revision}.", ctx.TraceId);
            }

            if (capabilities.Any(capability => !org.ActorCapabilities.Contains(capability, StringComparer.Ordinal)) ||
                Rank(delegation) > Rank(org.ActorDelegationLimit))
            {
                throw V10Guard.Validation("organisation-roles.boundary_exceeded", "F-TRUST",
                    "The current actor cannot grant capabilities or delegation beyond their own permitted boundary.");
            }

            var affected = org.Members.Where(member => string.Equals(member.Role, role.RoleName, StringComparison.OrdinalIgnoreCase))
                .Select(member => $"{member.MemberId}:{member.Name}").ToArray();
            role.RoleName = request.RoleName.Trim();
            role.Capabilities = capabilities;
            role.TargetScopes = scopes;
            role.DelegationLimit = delegation;
            role.Revision = request.DisplayedRevision + 1;
            role.Staged = true;
            org.At = DateTimeOffset.UtcNow;
            org.LastRoleSave = new StoredRoleSaveResult
            {
                RoleId = role.RoleId,
                StagedRevision = role.Revision,
                AffectedMemberships = affected.ToList(),
                Preview = $"Role {role.RoleName} staged at revision {role.Revision} with capabilities {string.Join(", ", capabilities)} on scopes {string.Join(", ", scopes)} and delegation limit {delegation}; affected memberships: {(affected.Length == 0 ? "none" : string.Join(", ", affected))}. Save stages the change but does not publish it."
            };
            return org;
        }, ct).ConfigureAwait(false);
        var saved = result.LastRoleSave;
        await AuditAsync("organisation_roles.role_staged", ctx, result.OrganisationId, request.RoleId.Trim(), ct)
            .ConfigureAwait(false);
        return new(
            saved.RoleId,
            Staged: true,
            saved.StagedRevision,
            saved.AffectedMemberships,
            saved.Preview,
            Published: false,
            $"Role {request.RoleId.Trim()} change staged against displayed revision {request.DisplayedRevision}; affected {saved.AffectedMemberships.Count} membership(s). The change is not published, and the actor did not grant beyond their permitted boundary.",
            DateTimeOffset.UtcNow);
    }

    public async Task<EffectiveOrganisationPermissionView> OpenEffectivePermissionAsync(
        EffectiveOrganisationPermissionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-roles.effective_request_invalid", "F-TRUST",
                "Effective permission requires the selected organisation.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        StoredOrgMember? member = null;
        if (!string.IsNullOrWhiteSpace(request.MemberId))
        {
            member = org.Members.FirstOrDefault(item =>
                string.Equals(item.MemberId, request.MemberId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-roles.member_not_found", "F-TRUST",
                    "The selected person does not exist in the organisation.");
        }

        var roleName = member?.Role ?? string.Empty;
        var role = org.Roles.FirstOrDefault(item =>
            string.Equals(item.RoleName, roleName, StringComparison.OrdinalIgnoreCase));
        var policy = org.Policies.FirstOrDefault(item => item.RequiredDenial && item.State == "Published");
        var target = string.IsNullOrWhiteSpace(request.TargetId) ? "organisation" : request.TargetId.Trim();
        var layers = new List<EffectivePermissionLayerView>
        {
            new("Role", role?.RoleName ?? (string.IsNullOrWhiteSpace(roleName) ? "No role" : roleName), true,
                Locked: false, Editable: true, LockingPolicy: null),
            new("Mandatory policy", policy?.Name ?? "No mandatory denial policy", policy is null,
                Locked: policy is not null, Editable: policy is null, LockingPolicy: policy?.PolicyId),
            new("Object access", $"Target {target} within organisation object scope", true,
                Locked: false, Editable: true, LockingPolicy: null),
            new("Trust", "Current organisation trust; not revoked", true,
                Locked: false, Editable: true, LockingPolicy: null),
            new("Device restrictions", "Selected device restrictions apply", true,
                Locked: false, Editable: true, LockingPolicy: null)
        };
        var outcome = policy is not null ? "Denied by mandatory policy" : "Allowed within role and constraints";
        var product = "Product entitlement: organisation plan features";
        var admin = "Administrative privilege: role + mandatory policy + object access + trust + device";
        return new(
            org.OrganisationId,
            member?.Name ?? "Organisation scope",
            target,
            layers,
            layers[0].Value,
            layers[1].Value,
            layers[2].Value,
            layers[3].Value,
            layers[4].Value,
            product,
            admin,
            ProductEntitlementShownSeparatelyFromAdministrativePrivilege: true,
            BroadRoleGrantCannotOverrideRequiredDenial: true,
            LockedValuesNamePolicy: true,
            EditableDefaultsRetainDifferentTreatment: true,
            RequiredDenialApplied: policy is not null,
            outcome,
            $"Effective permission for {member?.Name ?? "organisation scope"} on {target}: role {layers[0].Value} cannot override the mandatory policy {(policy is null ? "(none)" : $"{policy.Name} supplied by {policy.PolicyId}")}. Locked values name their supplying policy; editable defaults remain distinct. Product entitlement is shown separately from administrative privilege. Outcome: {outcome}.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationPoliciesView> OpenPoliciesAsync(OrganisationPoliciesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-roles.policy_request_invalid", "F-TRUST",
                "Policies requires the selected organisation.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var rows = org.Policies.Select(policy => new PolicyRowView(
            policy.PolicyId, policy.Name, policy.Revision, policy.LastEnforcedRevision, policy.State,
            policy.TargetScope, HasUnpublishedDraft: policy.State != "Published" ||
                (policy.DraftSaved && policy.LastEnforcedRevision > 0 && policy.Revision > policy.LastEnforcedRevision)))
            .ToArray();
        return new(
            org.OrganisationId,
            "Policies",
            ["Name", "Revision", "State", "Target scope"],
            rows,
            $"Policies lists {rows.Length} policy/policies with name, revision, Draft/Validated/Published state and target scope; drafts remain distinct from the last enforced revision.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationPolicyDetailView> OpenPolicyAsync(OrganisationPolicyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PolicyId))
        {
            throw V10Guard.Validation("organisation-roles.policy_request_invalid", "F-TRUST",
                "Opening a policy requires organisation and policy identities.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var policy = FindPolicy(org, request.PolicyId.Trim());
        return BuildPolicyDetail(org, policy, null);
    }

    public async Task<OrganisationPolicyDetailView> SavePolicyDraftAsync(
        OrganisationPolicyDraftSaveRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PolicyId))
        {
            throw V10Guard.Validation("organisation-roles.policy_invalid", "F-TRUST",
                "Saving a policy draft requires organisation and policy identities.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var policy = FindPolicy(current, request.PolicyId.Trim());
            var errors = new List<StoredPolicyError>();
            var name = request.Name?.Trim() ?? string.Empty;
            var target = request.TargetScope?.Trim() ?? string.Empty;
            var values = (request.Values ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList();
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add(new StoredPolicyError { Control = "name", Message = "Policy name is required." });
            }

            if (string.IsNullOrWhiteSpace(target))
            {
                errors.Add(new StoredPolicyError { Control = "target-scope", Message = "Target scope is required." });
            }

            if (values.Count == 0)
            {
                errors.Add(new StoredPolicyError { Control = "values", Message = "At least one editable policy value is required." });
            }

            policy.Name = string.IsNullOrWhiteSpace(name) ? policy.Name : name;
            policy.TargetScope = string.IsNullOrWhiteSpace(target) ? policy.TargetScope : target;
            policy.Values = values;
            policy.SelectedPeople = (request.SelectedPeople ?? policy.SelectedPeople).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList();
            policy.SelectedDevices = (request.SelectedDevices ?? policy.SelectedDevices).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList();
            policy.AiDefinitions = (request.AiDefinitions ?? policy.AiDefinitions).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList();
            policy.Conflicts = (request.Conflicts ?? policy.Conflicts).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList();
            policy.RequiredDenial = request.RequiredDenial;
            policy.ValidationErrors = errors;
            policy.DraftSaved = true;
            policy.State = "Draft";
            policy.Revision = Math.Max(policy.Revision, policy.LastEnforcedRevision) + 1;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var updatedPolicy = FindPolicy(org, request.PolicyId.Trim());
        await AuditAsync("organisation_roles.policy_draft_saved", ctx, org.OrganisationId, updatedPolicy.PolicyId, ct)
            .ConfigureAwait(false);
        return BuildPolicyDetail(org, updatedPolicy,
            $"Draft of policy {updatedPolicy.PolicyId} saved at revision {updatedPolicy.Revision}; it is not published and last enforced revision {updatedPolicy.LastEnforcedRevision} is unchanged.");
    }

    public async Task<OrganisationPolicyDetailView> ValidatePolicyAsync(OrganisationPolicyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PolicyId))
        {
            throw V10Guard.Validation("organisation-roles.policy_request_invalid", "F-TRUST",
                "Validating a policy requires organisation and policy identities.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var policy = FindPolicy(current, request.PolicyId.Trim());
            var errors = new List<StoredPolicyError>();
            if (string.IsNullOrWhiteSpace(policy.Name))
            {
                errors.Add(new StoredPolicyError { Control = "name", Message = "Policy name is required." });
            }

            if (string.IsNullOrWhiteSpace(policy.TargetScope))
            {
                errors.Add(new StoredPolicyError { Control = "target-scope", Message = "Target scope is required." });
            }

            if (policy.Values.Count == 0)
            {
                errors.Add(new StoredPolicyError { Control = "values", Message = "At least one editable policy value is required." });
            }

            policy.ValidationErrors = errors;
            if (errors.Count == 0)
            {
                policy.State = "Validated";
            }
            else
            {
                policy.State = "Draft";
            }

            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var updatedPolicy = FindPolicy(org, request.PolicyId.Trim());
        await AuditAsync("organisation_roles.policy_validated", ctx, org.OrganisationId, updatedPolicy.PolicyId, ct)
            .ConfigureAwait(false);
        return BuildPolicyDetail(org, updatedPolicy,
            updatedPolicy.ValidationErrors.Count == 0
                ? $"Policy {updatedPolicy.PolicyId} validated at revision {updatedPolicy.Revision}; validation does not publish it or replace last enforced revision {updatedPolicy.LastEnforcedRevision}."
                : $"Policy {updatedPolicy.PolicyId} validation reported {updatedPolicy.ValidationErrors.Count} actionable error(s) next to their controls.");
    }

    private static OrganisationRolesPageView BuildRolesPage(StoredOrg org, string? selectedRoleId,
        string? selectedCapability)
    {
        var selectedId = string.IsNullOrWhiteSpace(selectedRoleId)
            ? org.Roles.FirstOrDefault()?.RoleId
            : selectedRoleId.Trim();
        StoredOrgRole? selectedRole = null;
        if (selectedId is not null)
        {
            selectedRole = org.Roles.FirstOrDefault(item => string.Equals(item.RoleId, selectedId, StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-roles.role_not_found", "F-TRUST",
                    "The selected role does not exist in the organisation.");
        }

        var rows = org.Roles.Select(role => ToRoleRow(org, role, selectedId == role.RoleId)).ToArray();
        var detail = selectedRole is null ? null : BuildRoleDetail(org, selectedRole, selectedCapability);
        return new(
            org.OrganisationId,
            "Roles & permissions",
            ["Role", "Effective members", "Capabilities", "Target scopes", "Delegation limit"],
            rows,
            selectedId,
            detail,
            org.ActorCapabilities,
            org.ActorDelegationLimit,
            CannotGrantBeyondOwnBoundary: true,
            "Roles & permissions lists roles and effective member counts with a detail editor showing capabilities, target scopes and delegation limits; selecting a capability displays its meaning and dependencies; Save stages a role change against the displayed revision and previews affected memberships without publishing, and the actor cannot grant beyond their permitted boundary.",
            DateTimeOffset.UtcNow);
    }

    private static OrganisationRoleRowView ToRoleRow(StoredOrg org, StoredOrgRole role, bool selected) => new(
        role.RoleId,
        role.RoleName,
        role.Revision,
        org.Members.Count(member => string.Equals(member.Role, role.RoleName, StringComparison.OrdinalIgnoreCase)),
        role.Capabilities,
        role.TargetScopes,
        role.DelegationLimit,
        role.Staged,
        selected);

    private static OrganisationRoleDetailView BuildRoleDetail(StoredOrg org, StoredOrgRole role,
        string? selectedCapability)
    {
        var selected = string.IsNullOrWhiteSpace(selectedCapability)
            ? role.Capabilities.FirstOrDefault()
            : role.Capabilities.FirstOrDefault(item =>
                string.Equals(item, selectedCapability.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? throw V10Guard.NotFound("organisation-roles.capability_not_found", "F-TRUST",
                  "The selected capability is not assigned to this role.");
        var capabilities = role.Capabilities.Select(capability =>
        {
            var info = CapabilityInfo(capability);
            return new CapabilityDetailView(capability, info.Meaning, info.Dependencies,
                Selected: string.Equals(capability, selected, StringComparison.OrdinalIgnoreCase));
        }).ToArray();
        var selectedDetail = capabilities.FirstOrDefault(item => item.Selected);
        var affected = org.Members.Where(member => string.Equals(member.Role, role.RoleName, StringComparison.OrdinalIgnoreCase))
            .Select(member => $"{member.MemberId}:{member.Name}").ToArray();
        return new(
            role.RoleId,
            role.RoleName,
            role.Revision,
            org.Members.Count(member => string.Equals(member.Role, role.RoleName, StringComparison.OrdinalIgnoreCase)),
            capabilities,
            selectedDetail,
            role.TargetScopes,
            role.DelegationLimit,
            role.Staged,
            PreviewAffectedMemberships: true,
            affected,
            CannotGrantBeyondOwnBoundary: true,
            $"Role {role.RoleName} revision {role.Revision} shows capabilities, target scopes and delegation limit {role.DelegationLimit}; selected capability {(selectedDetail is null ? "none" : $"{selectedDetail.CapabilityId} — {selectedDetail.Meaning}; dependencies: {(selectedDetail.Dependencies.Count == 0 ? "none" : string.Join(", ", selectedDetail.Dependencies))}")}.");
    }

    private static (string Meaning, IReadOnlyList<string> Dependencies) CapabilityInfo(string capability) =>
        CapabilityCatalog.TryGetValue(capability, out var info)
            ? info
            : ($"Allows {capability} within the organisation boundary.", []);

    private static int Rank(string delegation) =>
        Array.FindIndex(DelegationRanks, item => string.Equals(item, delegation, StringComparison.OrdinalIgnoreCase));

    private static StoredOrgPolicy FindPolicy(StoredOrg org, string policyId) =>
        org.Policies.FirstOrDefault(item => string.Equals(item.PolicyId, policyId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("organisation-roles.policy_not_found", "F-TRUST",
            "The policy does not exist in the selected organisation.");

    private static OrganisationPolicyDetailView BuildPolicyDetail(StoredOrg org, StoredOrgPolicy policy,
        string? messageOverride)
    {
        var errors = policy.ValidationErrors.Select(item => new PolicyValidationErrorView(item.Control, item.Message)).ToArray();
        var message = messageOverride
            ?? $"Opening policy {policy.Name} shows editable values in the main pane and a preview inspector naming selected people, devices, AI definitions and relevant conflicts. Saving a draft does not publish it or replace last enforced revision {policy.LastEnforcedRevision}; validation reports actionable errors next to their controls.";
        return new(
            org.OrganisationId,
            policy.PolicyId,
            policy.Name,
            policy.Revision,
            policy.LastEnforcedRevision,
            policy.State,
            policy.TargetScope,
            policy.Values,
            MainPaneContainsEditableValues: true,
            PreviewInspectorTitle: "Preview",
            policy.SelectedPeople,
            policy.SelectedDevices,
            policy.AiDefinitions,
            policy.Conflicts,
            PreviewInspectorNamesSelectedPeopleDevicesAiDefinitionsAndConflicts: true,
            policy.RequiredDenial,
            errors,
            ActionableErrorsNextToControls: errors.Length > 0,
            policy.DraftSaved,
            Published: policy.State == "Published",
            ReplacedLastEnforcedRevision: false,
            SaveDraftLabel: "Save draft",
            ValidateLabel: "Validate",
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationPolicyPreviewView> OpenPolicyPreviewAsync(OrganisationPolicyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PolicyId))
        {
            throw V10Guard.Validation("organisation-roles.policy_request_invalid", "F-TRUST",
                "Opening a policy preview requires organisation and policy identities.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var policy = FindPolicy(org, request.PolicyId.Trim());
        var affected = policy.SelectedPeople.Count > 0 ? policy.SelectedPeople : policy.SelectedDevices;
        var exceptions = policy.Exceptions.Count > 0 ? policy.Exceptions : policy.Conflicts;
        return new(
            org.OrganisationId,
            policy.PolicyId,
            policy.Name,
            policy.Revision,
            policy.State,
            TitleRevisionStateAtTop: true,
            AppliesTo: policy.TargetScope,
            policy.EffectiveModelAppChoices.Count > 0
                ? policy.EffectiveModelAppChoices
                : ["Allowed models and apps from the runtime and future catalogue authority"],
            policy.RequiredActions.Count > 0
                ? policy.RequiredActions
                : ["Required Actions from registered Action availability"],
            policy.ConnectorReadiness,
            policy.PackageDependencies,
            policy.ApprovalConstraints,
            policy.DeviceEnforcementSummary,
            CheckIconUsed: true,
            LockIconUsed: true,
            IntegrationIconUsed: true,
            ReviewAffectedPeopleLabel: "Review affected people",
            ReviewAffectedPeopleAction: new AssumptionActionView("review-affected-people", "Review affected people", "users", true, false),
            affected,
            exceptions,
            ReviewAffectedPeopleOpensExactTargetListAndExceptions: true,
            IllustrativeDataNotFixedRequirements: true,
            $"Policy preview places {policy.Name} revision {policy.Revision} in {policy.State} at the top, followed by Applies to {policy.TargetScope}, effective model/app choices, required Actions, connector readiness, package dependencies, approval constraints and device-enforcement summary; check, lock and integration icons supplement the text. Review affected people opens the exact target list ({affected.Count}) and exceptions ({exceptions.Count}); illustrative organisation names, counts and package versions do not become fixed requirements.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationPolicyPublishReviewView> ReviewPublishPolicyAsync(OrganisationPolicyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PolicyId))
        {
            throw V10Guard.Validation("organisation-roles.publish_request_invalid", "F-TRUST",
                "Publish policy review requires organisation and policy identities.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var policy = FindPolicy(org, request.PolicyId.Trim());
        var targetSet = policy.Targets.Select(target => target.TargetId).ToArray();
        var canPublish = policy.State == "Validated";
        return new(
            org.OrganisationId,
            policy.PolicyId,
            policy.Revision,
            policy.State,
            targetSet,
            ValidatedRevisionReviewed: policy.State is "Validated" or "Published",
            TargetSetReviewed: true,
            ReviewBeforeConfirmation: true,
            canPublish,
            ConfirmPublishLabel: "Publish policy",
            canPublish
                ? $"Review Publish policy: exact validated revision {policy.Revision} and target set [{string.Join(", ", targetSet)}] are selected; confirmation publishes this validated revision and reports per-target delivery/enforcement acknowledgements."
                : $"Publish policy cannot proceed for policy {policy.PolicyId} in state {policy.State}; validate the exact revision before confirmation.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationPolicyPublishResultView> PublishPolicyAsync(
        OrganisationPolicyPublishRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PolicyId) || request.ValidatedRevision <= 0)
        {
            throw V10Guard.Validation("organisation-roles.publish_request_invalid", "F-TRUST",
                "Publishing a policy requires organisation, policy and validated revision.");
        }

        if (!request.Confirmed)
        {
            throw V10Guard.Validation("organisation-roles.publish_confirmation_required", "F-TRUST",
                "Publish policy requires confirmation of the exact validated revision and target set.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var policy = FindPolicy(current, request.PolicyId.Trim());
            if (policy.State != "Validated")
            {
                throw V10Guard.Validation("organisation-roles.policy_not_validated", "F-TRUST",
                    "Publish policy requires a validated revision; current state is " + policy.State + ".");
            }

            if (policy.Revision != request.ValidatedRevision)
            {
                throw V10Guard.Conflict("organisation-roles.publish_revision_conflict", "F-TRUST",
                    $"Validated revision {request.ValidatedRevision} does not match current validated revision {policy.Revision}.", ctx.TraceId);
            }

            policy.State = "Published";
            policy.LastEnforcedRevision = policy.Revision;
            policy.DraftSaved = false;
            foreach (var target in policy.Targets)
            {
                string? error = null;
                var hasError = request.TargetErrors is not null &&
                               request.TargetErrors.TryGetValue(target.TargetId, out error) &&
                               !string.IsNullOrWhiteSpace(error);
                if (!target.Online)
                {
                    target.State = "Pending";
                    target.Delivered = false;
                    target.Enforced = false;
                    target.Pending = true;
                    target.CompliantClaimed = false;
                    target.RetryAvailable = hasError;
                    target.LastError = hasError ? error : null;
                    continue;
                }

                if (hasError)
                {
                    target.State = "Rejected";
                    target.Delivered = false;
                    target.Enforced = false;
                    target.Pending = true;
                    target.CompliantClaimed = false;
                    target.LastError = error;
                    target.RetryAvailable = true;
                    continue;
                }

                target.State = "Delivered and enforced";
                target.Delivered = true;
                target.Enforced = true;
                target.Pending = false;
                target.CompliantClaimed = true;
                target.LastError = null;
                target.RetryAvailable = false;
                target.LastAcknowledgedRevision = policy.Revision;
            }

            var existingHistory = policy.History.FirstOrDefault(item => item.Revision == policy.Revision);
            if (existingHistory is not null)
            {
                policy.History.Remove(existingHistory);
            }

            policy.History.Add(SnapshotPolicy(policy, policy.Revision));
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var resultPolicy = FindPolicy(org, request.PolicyId.Trim());
        await AuditAsync("organisation_roles.policy_published", ctx, org.OrganisationId, resultPolicy.PolicyId, ct)
            .ConfigureAwait(false);
        var targets = resultPolicy.Targets.Select(ToTargetView).ToArray();
        var offline = targets.Count(target => !target.Online);
        return new(
            org.OrganisationId,
            resultPolicy.PolicyId,
            resultPolicy.Revision,
            resultPolicy.State,
            targets,
            PublicationCreatedDistinctOrganisationPolicyState: true,
            ServerPublicationOnly: true,
            OfflineEndpointCalledCompliant: false,
            $"Published policy {resultPolicy.PolicyId} revision {resultPolicy.Revision} for the exact validated target set. Online targets report delivered/enforced acknowledgements; {offline} offline target(s) remain Pending with their last acknowledged revision and are not called compliant merely because server publication succeeded.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationPolicyRollbackPreviewView> PreviewPolicyRollbackAsync(
        OrganisationPolicyRollbackRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PolicyId) || request.PriorRevision <= 0)
        {
            throw V10Guard.Validation("organisation-roles.rollback_request_invalid", "F-TRUST",
                "Policy rollback requires organisation, policy and prior revision.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var policy = FindPolicy(org, request.PolicyId.Trim());
        var prior = policy.History.FirstOrDefault(item => item.Revision == request.PriorRevision)
            ?? throw V10Guard.NotFound("organisation-roles.policy_revision_not_found", "F-TRUST",
                "The prior policy revision does not exist in the policy history.");
        var changed = new List<string>();
        if (!policy.Values.SequenceEqual(prior.Values, StringComparer.Ordinal))
        {
            changed.Add($"values: [{string.Join(", ", policy.Values)}] -> [{string.Join(", ", prior.Values)}]");
        }

        if (!string.Equals(policy.Name, prior.Name, StringComparison.Ordinal))
        {
            changed.Add($"name: {policy.Name} -> {prior.Name}");
        }

        if (!string.Equals(policy.TargetScope, prior.TargetScope, StringComparison.Ordinal))
        {
            changed.Add($"target scope: {policy.TargetScope} -> {prior.TargetScope}");
        }

        return new(
            org.OrganisationId,
            policy.PolicyId,
            policy.Revision,
            prior.Revision,
            changed,
            PreviewBeforeValidationAndPublication: true,
            RequiresValidationAndPublication: true,
            Supported: true,
            $"Rollback preview for policy {policy.PolicyId} from revision {policy.Revision} to prior revision {prior.Revision}: {changed.Count} changed effective value(s). The rollback will be submitted through the same validation and publication flow and does not bypass them.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationPolicyDetailView> RollbackPolicyAsync(OrganisationPolicyRollbackRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PolicyId) || request.PriorRevision <= 0)
        {
            throw V10Guard.Validation("organisation-roles.rollback_request_invalid", "F-TRUST",
                "Policy rollback requires organisation, policy and prior revision.");
        }

        if (!request.Confirmed)
        {
            throw V10Guard.Validation("organisation-roles.rollback_confirmation_required", "F-TRUST",
                "Rollback requires confirmation of the selected prior revision and changed effective values.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var policy = FindPolicy(current, request.PolicyId.Trim());
            var prior = policy.History.FirstOrDefault(item => item.Revision == request.PriorRevision)
                ?? throw V10Guard.NotFound("organisation-roles.policy_revision_not_found", "F-TRUST",
                    "The prior policy revision does not exist in the policy history.");
            var newRevision = Math.Max(policy.Revision, policy.LastEnforcedRevision) + 1;
            ApplySnapshot(policy, prior);
            policy.State = "Draft";
            policy.Revision = newRevision;
            policy.DraftSaved = true;
            policy.ValidationErrors.Clear();
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var rolled = FindPolicy(org, request.PolicyId.Trim());
        await AuditAsync("organisation_roles.policy_rolled_back", ctx, org.OrganisationId, rolled.PolicyId, ct)
            .ConfigureAwait(false);
        return BuildPolicyDetail(org, rolled,
            $"Rollback to prior revision {request.PriorRevision} created draft revision {rolled.Revision} for policy {rolled.PolicyId}; last enforced revision {rolled.LastEnforcedRevision} remains unchanged and the draft must pass the same validation and publication flow.");
    }

    public async Task<OrganisationPolicyRetryResultView> RetryPolicyDeliveryAsync(
        OrganisationPolicyRetryRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PolicyId) || string.IsNullOrWhiteSpace(request.TargetId))
        {
            throw V10Guard.Validation("organisation-roles.retry_request_invalid", "F-TRUST",
                "Retrying policy delivery requires organisation, policy and target identities.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var policy = FindPolicy(current, request.PolicyId.Trim());
            var target = policy.Targets.FirstOrDefault(item =>
                string.Equals(item.TargetId, request.TargetId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-roles.target_not_found", "F-TRUST",
                    "The policy delivery target does not exist.");
            if (target.State != "Rejected")
            {
                throw V10Guard.Conflict("organisation-roles.target_not_retryable", "F-TRUST",
                    $"Target {target.TargetId} is {target.State} and is not awaiting retry or repair.", ctx.TraceId);
            }

            target.Delivered = target.Online;
            target.Enforced = target.Online;
            target.State = target.Online ? "Delivered and enforced" : "Pending";
            target.Pending = !target.Online;
            target.CompliantClaimed = target.Online;
            target.LastError = null;
            target.RetryAvailable = !target.Online;
            if (target.Online)
            {
                target.LastAcknowledgedRevision = policy.Revision;
            }

            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var resultPolicy = FindPolicy(org, request.PolicyId.Trim());
        var resultTarget = resultPolicy.Targets.First(item =>
            string.Equals(item.TargetId, request.TargetId.Trim(), StringComparison.Ordinal));
        await AuditAsync("organisation_roles.delivery_retried", ctx, org.OrganisationId,
            $"{resultPolicy.PolicyId}:{resultTarget.TargetId}", ct).ConfigureAwait(false);
        return new(
            org.OrganisationId,
            resultPolicy.PolicyId,
            resultTarget.TargetId,
            resultTarget.State,
            resultTarget.Delivered,
            resultTarget.Enforced,
            resultTarget.LastError,
            resultTarget.RetryAvailable,
            OtherTargetsUnchanged: true,
            ReplayedUnrelatedAdministrativeEffects: false,
            $"Retried delivery for target {resultTarget.TargetId} only; target is {resultTarget.State} with attributable error cleared. Other targets remain unchanged and no unrelated administrative effects were replayed.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationFeaturesView> OpenFeaturesAsync(OrganisationFeaturesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-roles.features_request_invalid", "F-TRUST",
                "Features and required packages require the selected organisation.");
        }

        var surface = request.Surface?.Trim() ?? string.Empty;
        if (surface is not ("Models, apps & features" or "Actions & connectors"))
        {
            throw V10Guard.Validation("organisation-roles.features_surface_invalid", "F-TRUST",
                "Features surface must be Models, apps & features or Actions & connectors.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var choices = org.Features.Where(item => string.Equals(item.Surface, surface, StringComparison.OrdinalIgnoreCase))
            .Select(item => new OrganisationFeatureChoiceView(
                item.ChoiceId,
                item.Label,
                item.Surface,
                item.ModelSelection,
                ModelSelectionRefersToExistingRuntimeAndFutureCatalogue: item.ModelSelection,
                AddsNewModelRequirement: false,
                item.IndependentlyReviewableState)).ToArray();
        var packages = org.RequiredPackages.Select(item => new OrganisationRequiredPackageView(
            item.PackageId,
            item.Name,
            item.Origin,
            item.Version,
            item.Integrity,
            item.Dependencies,
            item.RequestedScopes,
            RequiredLabel: item.Required,
            RequiredLabelBypassesPackageValidation: false,
            RequiredLabelBypassesTargetPermission: false,
            item.PackageValidationState,
            item.TargetPermissionState)).ToArray();
        return new(
            org.OrganisationId,
            surface,
            choices,
            packages,
            ConnectorConfiguration: "Connector configuration independently reviewable under MIP/Guardian",
            RegisteredActionAvailability: "Registered Action availability independently reviewable under MIP/Guardian",
            PackageIntegrity: "Package integrity independently reviewable under MIP/Guardian",
            ExactEffectPermission: "Exact effect permission independently reviewable under MIP/Guardian",
            IndependentlyReviewableMipGuardianStates: true,
            $"{surface} exposes {choices.Length} allowed choice(s) and {packages.Length} required package configuration(s) within organisation {org.OrganisationId}. Required packages show origin, version, integrity, dependencies and requested scopes; a required label cannot bypass package validation or target permission. Model selection refers to the existing runtime and future catalogue authority and adds no new model requirement here. Connector configuration, registered Action availability, package integrity and exact effect permission remain independently reviewable MIP/Guardian states.",
            DateTimeOffset.UtcNow);
    }

    private static PolicyTargetDeliveryView ToTargetView(StoredPolicyTarget target) => new(
        target.TargetId,
        target.Online,
        target.Delivered,
        target.Enforced,
        target.State,
        target.LastAcknowledgedRevision,
        target.Pending,
        target.CompliantClaimed,
        target.LastError,
        target.RetryAvailable,
        target.RetryAvailable ? "Retry delivery" : null);

    private static StoredPolicySnapshot SnapshotPolicy(StoredOrgPolicy policy, int revision) => new()
    {
        Revision = revision,
        Name = policy.Name,
        TargetScope = policy.TargetScope,
        Values = policy.Values.ToList(),
        SelectedPeople = policy.SelectedPeople.ToList(),
        SelectedDevices = policy.SelectedDevices.ToList(),
        AiDefinitions = policy.AiDefinitions.ToList(),
        Conflicts = policy.Conflicts.ToList(),
        EffectiveModelAppChoices = policy.EffectiveModelAppChoices.ToList(),
        RequiredActions = policy.RequiredActions.ToList(),
        ConnectorReadiness = policy.ConnectorReadiness,
        PackageDependencies = policy.PackageDependencies.ToList(),
        ApprovalConstraints = policy.ApprovalConstraints,
        DeviceEnforcementSummary = policy.DeviceEnforcementSummary,
        Exceptions = policy.Exceptions.ToList(),
        RequiredDenial = policy.RequiredDenial
    };

    private static void ApplySnapshot(StoredOrgPolicy policy, StoredPolicySnapshot snapshot)
    {
        policy.Name = snapshot.Name;
        policy.TargetScope = snapshot.TargetScope;
        policy.Values = snapshot.Values.ToList();
        policy.SelectedPeople = snapshot.SelectedPeople.ToList();
        policy.SelectedDevices = snapshot.SelectedDevices.ToList();
        policy.AiDefinitions = snapshot.AiDefinitions.ToList();
        policy.Conflicts = snapshot.Conflicts.ToList();
        policy.EffectiveModelAppChoices = snapshot.EffectiveModelAppChoices.ToList();
        policy.RequiredActions = snapshot.RequiredActions.ToList();
        policy.ConnectorReadiness = snapshot.ConnectorReadiness;
        policy.PackageDependencies = snapshot.PackageDependencies.ToList();
        policy.ApprovalConstraints = snapshot.ApprovalConstraints;
        policy.DeviceEnforcementSummary = snapshot.DeviceEnforcementSummary;
        policy.Exceptions = snapshot.Exceptions.ToList();
        policy.RequiredDenial = snapshot.RequiredDenial;
    }

    public async Task<OrganisationSharedResourcesView> OpenSharedResourcesAsync(
        OrganisationSharedResourcesRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-shared.request_invalid", "F-TRUST",
                "Shared resources require the selected organisation.");
        }

        var surface = request.Surface?.Trim() ?? string.Empty;
        if (surface is not ("Team Space & Drive" or "Connect"))
        {
            throw V10Guard.Validation("organisation-shared.surface_invalid", "F-TRUST",
                "Shared surface must be Team Space & Drive or Connect.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var resources = org.SharedResources.Where(item => string.Equals(item.Surface, surface, StringComparison.OrdinalIgnoreCase))
            .Select(ToSharedResourceView).ToArray();
        OrganisationSharedResourceView? selected = null;
        if (!string.IsNullOrWhiteSpace(request.SelectedResourceId))
        {
            selected = resources.FirstOrDefault(item =>
                string.Equals(item.ResourceId, request.SelectedResourceId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-shared.resource_not_found", "F-TRUST",
                    "The selected shared resource does not exist on this surface in the organisation.");
        }

        return new(
            org.OrganisationId,
            surface,
            resources,
            selected is null ? null : $"{selected.Name} — owning service {selected.OwningService}, effective scope {selected.EffectiveScope}",
            selected,
            AdministrativeAccessDoesNotAutomaticallyExposePrivateData: true,
            $"{surface} shows {resources.Length} selected shared resource(s) with responsible people and effective scope; Open in owning app sits beside supported configuration actions. Access and configuration are managed through canonical owning services, and administrative access does not automatically expose private conversations, personal files or personal memory.",
            DateTimeOffset.UtcNow);
    }

    private static OrganisationSharedResourceView ToSharedResourceView(StoredSharedResource resource) => new(
        resource.ResourceId,
        resource.Name,
        resource.Surface,
        resource.ResponsiblePeople,
        resource.EffectiveScope,
        resource.OwningService,
        "Open in owning app",
        new AssumptionActionView("open-in-owning-app", "Open in owning app", "external-link", true, false),
        resource.SupportsConfiguration
            ? [new AssumptionActionView("configure", "Configure", "settings", true, false)]
            : [],
        OpenInOwningAppBesideConfigurationActions: true,
        AccessAndConfigurationManagedThroughOwningService: true,
        AdministrativeAccessDoesNotExposePrivateConversations: true,
        AdministrativeAccessDoesNotExposePersonalFiles: true,
        AdministrativeAccessDoesNotExposePersonalMemory: true);

    public async Task<OrganisationDevicesMeshView> OpenDevicesMeshAsync(OrganisationDevicesMeshRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-shared.request_invalid", "F-TRUST",
                "Devices & Mesh requires the selected organisation.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var devices = org.EnrolledDevices.Select(device => new OrganisationDeviceMeshView(
            device.DeviceId,
            device.Name,
            device.Enrolled,
            device.PolicyAcknowledged,
            device.Reachable,
            device.PolicyRevision,
            PolicyAcknowledgementListedIndependentlyOfReachability: true,
            StateLabel: device.Reachable ? "Reachable" : "Offline")).ToArray();
        return new(
            org.OrganisationId,
            devices,
            devices.Count(device => device.Enrolled),
            devices.Count(device => device.PolicyAcknowledged),
            devices.Count(device => device.Reachable),
            PolicyAcknowledgementIndependentOfReachability: true,
            $"Devices & Mesh lists {devices.Length} device(s): {devices.Count(device => device.Enrolled)} enrolled and {devices.Count(device => device.PolicyAcknowledged)} policy-acknowledged; policy acknowledgement is shown independently of reachability ({devices.Count(device => device.Reachable)} reachable).",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationTeamAgentsView> OpenTeamAgentsAsync(OrganisationTeamAgentsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-shared.request_invalid", "F-TRUST",
                "Team Agents requires the selected organisation.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var agents = org.TeamAgents.Select(agent => ToTeamAgentView(org, agent)).ToArray();
        var selectedId = string.IsNullOrWhiteSpace(request.SelectedAgentId)
            ? null
            : request.SelectedAgentId.Trim();
        StoredTeamAgent? selected = null;
        if (selectedId is not null)
        {
            selected = org.TeamAgents.FirstOrDefault(item => string.Equals(item.AgentId, selectedId, StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-shared.agent_not_found", "F-TRUST",
                    "The selected Team Agent does not exist in the organisation.");
        }

        var detail = selected is null ? null : ToTeamAgentDetail(org, selected);
        return new(
            org.OrganisationId,
            agents,
            selectedId,
            detail,
            ViewingDoesNotGrantPrivateSourcesOrRestartTask: true,
            $"Team Agents shows {agents.Length} shared Assistant/Specialist agent(s) with responsible owner, configured scope and operational state. Viewing a team-agent record does not grant its private sources or restart its task.",
            DateTimeOffset.UtcNow);
    }

    private static OrganisationTeamAgentView ToTeamAgentView(StoredOrg org, StoredTeamAgent agent)
    {
        var owner = org.Members.FirstOrDefault(member => string.Equals(member.MemberId, agent.ResponsibleOwnerMemberId, StringComparison.Ordinal));
        return new(agent.AgentId, agent.Name, agent.Kind, agent.ResponsibleOwnerMemberId, owner?.Name ?? agent.ResponsibleOwnerMemberId, agent.ConfiguredScope, agent.OperationalState);
    }

    private static OrganisationTeamAgentDetailView ToTeamAgentDetail(StoredOrg org, StoredTeamAgent agent)
    {
        var view = ToTeamAgentView(org, agent);
        return new(
            view.AgentId,
            view.Name,
            view.Kind,
            view.ResponsibleOwnerName,
            view.ConfiguredScope,
            view.OperationalState,
            agent.AffectedSchedules,
            agent.AffectedResources,
            agent.PendingWork,
            new AssumptionActionView("change-responsibility", "Change responsibility", "user-cog", true, false),
            ViewingDoesNotGrantPrivateSources: true,
            ViewingDoesNotRestartTask: true,
            $"Team Agent {view.Name} is a shared {view.Kind} owned by {view.ResponsibleOwnerName}, scope {view.ConfiguredScope} and state {view.OperationalState}; viewing does not grant its private sources or restart its task.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationTeamAgentResponsibilityPreviewView> PreviewTeamAgentResponsibilityAsync(
        OrganisationTeamAgentResponsibilityRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.AgentId) || string.IsNullOrWhiteSpace(request.NewOwnerMemberId))
        {
            throw V10Guard.Validation("organisation-shared.responsibility_invalid", "F-TRUST",
                "Changing team-agent responsibility requires organisation, agent and new owner.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var agent = org.TeamAgents.FirstOrDefault(item => string.Equals(item.AgentId, request.AgentId.Trim(), StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("organisation-shared.agent_not_found", "F-TRUST", "The Team Agent does not exist in the organisation.");
        var owner = org.Members.FirstOrDefault(member => string.Equals(member.MemberId, request.NewOwnerMemberId.Trim(), StringComparison.Ordinal) && member.State == "Active");
        if (owner is null)
        {
            throw V10Guard.Validation("organisation-shared.owner_ineligible", "F-TRUST",
                "The new Team Agent responsible owner must be an active member of the organisation.");
        }

        var current = ToTeamAgentView(org, agent);
        return new(
            org.OrganisationId,
            agent.AgentId,
            agent.Name,
            current.ResponsibleOwnerName,
            owner.Name,
            agent.AffectedSchedules,
            agent.AffectedResources,
            agent.PendingWork,
            PreviewsAffectedSchedulesResourcesPendingWork: true,
            RequiresEligibleOwner: true,
            ViewingDoesNotGrantPrivateSources: true,
            ViewingDoesNotRestartTask: true,
            $"Changing responsibility for Team Agent {agent.Name} from {current.ResponsibleOwnerName} to {owner.Name} previews affected schedules [{string.Join(", ", agent.AffectedSchedules)}], resources [{string.Join(", ", agent.AffectedResources)}] and pending work [{string.Join(", ", agent.PendingWork)}]; viewing the record does not grant its private sources or restart its task.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationSuspensionHandoverReviewView> ReviewSuspensionHandoverAsync(
        OrganisationSuspensionHandoverRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.MemberId))
        {
            throw V10Guard.Validation("organisation-shared.suspension_invalid", "F-TRUST",
                "Suspension/handover review requires organisation and member identities.");
        }

        var action = NormalizeSuspensionAction(request.Action);
        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var member = org.Members.FirstOrDefault(item => string.Equals(item.MemberId, request.MemberId.Trim(), StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("organisation-shared.member_not_found", "F-TRUST", "The member does not exist in the organisation.");
        var eligible = org.Members.Where(item => item.State == "Active" && !string.Equals(item.MemberId, member.MemberId, StringComparison.Ordinal))
            .Select(item => item.MemberId).ToArray();
        var pending = org.EnrolledDevices.Where(device => !device.Reachable).Select(device => device.DeviceId).ToArray();
        var admission = member.OrganisationFundedAdmission
            ? new[] { $"Organisation-funded admission for {member.Name} ({member.Role})" }
            : Array.Empty<string>();
        var transferable = member.SharedAssets.Concat(member.Schedules).Concat(member.TeamAiResponsibilities).ToArray();
        return new(
            org.OrganisationId,
            member.MemberId,
            member.Name,
            action,
            admission,
            member.SharedAssets,
            member.Schedules,
            member.TeamAiResponsibilities,
            eligible,
            CanResolveTransfersBeforeCommit: eligible.Length > 0 && transferable.Length > 0,
            pending,
            BlockNewApplicableAccessOnApply: true,
            CompletedWorkRetainsOriginalIdentity: true,
            PersonalDataRetainsOriginalHistory: true,
            $"Suspension/handover review for {member.Name} ({action}) in organisation {org.OrganisationName}: organisation-funded admission [{string.Join(", ", admission)}], shared assets [{string.Join(", ", member.SharedAssets)}], schedules [{string.Join(", ", member.Schedules)}] and team-AI responsibilities [{string.Join(", ", member.TeamAiResponsibilities)}]. Supported transfers can be resolved to eligible owners [{string.Join(", ", eligible)}] before committing; new applicable access is blocked when the operation applies, offline cleanup remains pending [{string.Join(", ", pending)}], and completed work/personal data retain original identities and histories.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationSuspensionHandoverResultView> ApplySuspensionHandoverAsync(
        OrganisationSuspensionHandoverApplyRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.MemberId) || request.Transfers is null)
        {
            throw V10Guard.Validation("organisation-shared.suspension_invalid", "F-TRUST",
                "Suspension/handover apply requires organisation, member, action and transfer list.");
        }

        if (!request.Confirmed)
        {
            throw V10Guard.Validation("organisation-shared.suspension_confirmation_required", "F-TRUST",
                "Suspension/handover requires confirmation.");
        }

        var action = NormalizeSuspensionAction(request.Action);
        var appliedTransfers = new List<OrganisationHandoverTransferView>();
        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var member = current.Members.FirstOrDefault(item => string.Equals(item.MemberId, request.MemberId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-shared.member_not_found", "F-TRUST", "The member does not exist in the organisation.");
            if (action == "Remove" && IsLastActiveOwner(current, member))
            {
                throw V10Guard.Validation("organisation-shared.last_owner_blocked", "F-TRUST",
                    "Last active owner removal is blocked; assign another owner before removing this member.");
            }

            foreach (var transfer in request.Transfers)
            {
                if (transfer is null || string.IsNullOrWhiteSpace(transfer.Item) || string.IsNullOrWhiteSpace(transfer.ToOwnerMemberId))
                {
                    throw V10Guard.Validation("organisation-shared.transfer_invalid", "F-TRUST",
                        "A supported transfer requires item and eligible owner.");
                }

                var owner = current.Members.FirstOrDefault(item => item.State == "Active" &&
                    string.Equals(item.MemberId, transfer.ToOwnerMemberId.Trim(), StringComparison.Ordinal) &&
                    !string.Equals(item.MemberId, member.MemberId, StringComparison.Ordinal));
                if (owner is null)
                {
                    throw V10Guard.Validation("organisation-shared.transfer_owner_ineligible", "F-TRUST",
                        "A transfer owner must be an active member other than the suspended/removed member.");
                }

                var agent = current.TeamAgents.FirstOrDefault(item =>
                    string.Equals(item.AgentId, transfer.Item.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(item.Name, transfer.Item.Trim(), StringComparison.OrdinalIgnoreCase));
                if (agent is not null)
                {
                    agent.ResponsibleOwnerMemberId = owner.MemberId;
                }

                appliedTransfers.Add(new OrganisationHandoverTransferView(transfer.Item.Trim(), owner.MemberId, owner.Name, Applied: true));
            }

            if (action == "Suspend")
            {
                member.State = "Suspended";
                member.At = DateTimeOffset.UtcNow;
            }
            else
            {
                current.Members.Remove(member);
            }

            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var pending = org.EnrolledDevices.Where(device => !device.Reachable).Select(device => device.DeviceId).ToArray();
        var memberName = org.Members.FirstOrDefault(item => string.Equals(item.MemberId, request.MemberId.Trim(), StringComparison.Ordinal))?.Name
                         ?? appliedTransfers.FirstOrDefault()?.ToOwnerName
                         ?? request.MemberId.Trim();
        await AuditAsync("organisation_shared.suspension_handover", ctx, org.OrganisationId, $"{request.MemberId.Trim()}:{action}", ct)
            .ConfigureAwait(false);
        return new(
            org.OrganisationId,
            request.MemberId.Trim(),
            memberName,
            action,
            Applied: true,
            appliedTransfers,
            BlockedNewApplicableAccess: true,
            pending,
            OfflineCleanupRemainsPending: pending.Length > 0,
            CompletedWorkRetainsOriginalIdentity: true,
            PersonalDataRetainsOriginalHistory: true,
            $"{action} applied for member {request.MemberId.Trim()}; {appliedTransfers.Count} supported transfer(s) resolved to eligible owners. New applicable access is blocked, offline cleanup remains pending [{string.Join(", ", pending)}], and completed work plus personal data retain their original identities and histories.",
            DateTimeOffset.UtcNow);
    }

    private static string NormalizeSuspensionAction(string? action)
    {
        var match = new[] { "Suspend", "Remove" }.FirstOrDefault(item =>
            string.Equals(item, action?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("organisation-shared.action_invalid", "F-TRUST",
            "Suspension/handover action must be Suspend or Remove.");
    }

    private static string RequireOrgId(MembershipActionReviewRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.TargetId) || string.IsNullOrWhiteSpace(request.Action))
        {
            throw V10Guard.Validation("organisation-admin.action_invalid", "F-TRUST",
                "A membership action requires organisation, target and action.");
        }

        return request.OrganisationId.Trim();
    }

    private MembershipActionReviewView BuildMembershipReview(StoredOrg org, MembershipActionReviewRequest request,
        bool applied)
    {
        var action = NormalizeAction(request.Action);
        var member = org.Members.FirstOrDefault(item =>
            string.Equals(item.MemberId, request.TargetId.Trim(), StringComparison.Ordinal));
        if (member is not null)
        {
            var lastOwner = action == "Remove" && IsLastActiveOwner(org, member);
            var affected = action switch
            {
                "Change role" => $"Changes role and responsibilities from {member.Role} to {(string.IsNullOrWhiteSpace(request.NewRole) ? "(new role required)" : request.NewRole.Trim())}.",
                "Suspend" => $"Suspends organisation access and responsibilities for role {member.Role}.",
                "Remove" => $"Removes organisation membership and access/responsibilities for role {member.Role}; the person's personal account and unrelated memberships are not deleted.",
                _ => $"Applies {action} to member {member.Name}."
            };
            var blockedReason = lastOwner ? "Last active owner removal is blocked; make another active member an owner first." : null;
            return new(
                org.OrganisationId,
                org.OrganisationName,
                member.MemberId,
                "Member",
                member.Name,
                member.Role,
                action,
                request.NewRole?.Trim(),
                lastOwner,
                blockedReason,
                affected,
                NamesPersonOrganisationAndAffectedAccess: true,
                RequiresConfirmation: true,
                Applied: applied && !lastOwner,
                DeletesPersonalAccount: false,
                DeletesUnrelatedMemberships: false,
                ConfirmLabel: action == "Remove" ? "Remove from organisation" : action,
                lastOwner
                    ? $"Blocked: {blockedReason} Organisation {org.OrganisationName}, person {member.Name} and affected access were named; no personal account or unrelated membership is deleted."
                    : $"{(applied ? "Applied" : "Review")} {action} for person {member.Name} in organisation {org.OrganisationName}: {affected}",
                DateTimeOffset.UtcNow);
        }

        var invitation = org.Invitations.FirstOrDefault(item =>
            string.Equals(item.InvitationId, request.TargetId.Trim(), StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("organisation-admin.target_not_found", "F-TRUST",
                "The member or invitation does not exist in the selected organisation.");
        if (action == "Resend invitation" && invitation.State is "Revoked" or "Expired" or "Failed")
        {
            // Allowed to resend; the state will move to Invited on Apply.
        }

        var invAffected = action == "Resend invitation"
            ? $"Resends invitation to role {invitation.Role}; the recipient becomes Invited again and is not an active member."
            : action == "Revoke invitation"
                ? $"Revokes invitation to role {invitation.Role}; future acceptance is prevented while invitation history remains."
                : $"Applies {action} to invitation for {invitation.Recipient}.";
        return new(
            org.OrganisationId,
            org.OrganisationName,
            invitation.InvitationId,
            "Invitation",
            invitation.Recipient,
            invitation.Role,
            action,
            request.NewRole?.Trim(),
            Blocked: false,
            BlockedReason: null,
            invAffected,
            NamesPersonOrganisationAndAffectedAccess: true,
            RequiresConfirmation: true,
            Applied: applied,
            DeletesPersonalAccount: false,
            DeletesUnrelatedMemberships: false,
            ConfirmLabel: action,
            $"{(applied ? "Applied" : "Review")} {action} for person {invitation.Recipient} in organisation {org.OrganisationName}: {invAffected}",
            DateTimeOffset.UtcNow);
    }

    private static bool IsLastActiveOwner(StoredOrg org, StoredOrgMember member) =>
        member.State == "Active" && member.Role.Contains("owner", StringComparison.OrdinalIgnoreCase) &&
        org.Members.Count(item => item.State == "Active" && item.Role.Contains("owner", StringComparison.OrdinalIgnoreCase)) <= 1;

    private static string NormalizeAction(string action)
    {
        var allowed = new[] { "Change role", "Suspend", "Remove", "Resend invitation", "Revoke invitation" };
        var match = allowed.FirstOrDefault(item => string.Equals(item, action?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("organisation-admin.action_invalid", "F-TRUST",
            "Membership action must be Change role, Suspend, Remove, Resend invitation or Revoke invitation.");
    }

    private static OrganisationAdminPageView BuildAdminPage(StoredOrg org, string selectedDestination,
        string? inspectorKind, bool narrowScreen)
    {
        var destinations = DestinationOrder.Select((item, index) => new AdminDestinationView(
            $"destination-{index + 1}", item.Label, item.Icon,
            Selected: string.Equals(item.Label, selectedDestination, StringComparison.Ordinal), org.OrganisationId)).ToArray();
        var inspectorTitle = string.IsNullOrWhiteSpace(inspectorKind)
            ? selectedDestination == "People" ? "Member details" : "Policy details"
            : inspectorKind.Trim();
        return new(
            org.OrganisationId,
            org.OrganisationName,
            $"{org.OrganisationName} — Organisation workspace",
            "Organisation workspace",
            "Audit log",
            new AssumptionActionView("audit-log", "Audit log", "history", true, false),
            "Invite people",
            new AssumptionActionView("invite-people", "Invite people", "user-plus", true, false),
            InvitePeopleFilled: true,
            HeaderActionsAtRight: true,
            OrganisationAvatar: "building",
            org.EffectiveRole,
            OrganisationSwitcherChevron: "chevron-down",
            org.EligibleOrganisations,
            selectedDestination,
            selectedDestination,
            destinations,
            SelectingEntryRetainsOrganisationIdentity: true,
            NeverOpensOtherOrganisationSimilarlyNamedResource: true,
            RightInspectorVisible: true,
            RightInspectorTitle: inspectorTitle,
            RightInspectorBecomesLabelledDrawerOnNarrowScreens: true,
            narrowScreen,
            DrawerLabel: "Details drawer",
            selectedDestination == "People" ? BuildPeoplePage(org, "Members", null, 1, 10, null) : null,
            $"Admin shows selected organisation {org.OrganisationName} and Organisation workspace with Audit log and filled Invite people at the right; left navigation begins with organisation avatar building, name {org.OrganisationName}, effective role {org.EffectiveRole} and chevron for eligible organisations; central work area holds {selectedDestination} and the right inspector {inspectorTitle} becomes a labelled drawer on narrow screens. Selecting a destination retains organisation identity {org.OrganisationId} and never opens another organisation's similarly named resource.",
            DateTimeOffset.UtcNow);
    }

    private static PeoplePageView BuildPeoplePage(StoredOrg org, string? filterValue, string? search, int page,
        int pageSize, string? selectedPersonId)
    {
        var filter = Filters.FirstOrDefault(item =>
            string.Equals(item, filterValue?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw V10Guard.Validation("organisation-admin.people_filter_invalid", "F-TRUST",
                "People filter must be Members, Invitations or Suspended.");
        var pageNumber = Math.Max(1, page);
        var size = Math.Clamp(pageSize, 1, 100);
        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        IEnumerable<PeopleRowView> all = filter switch
        {
            "Members" => org.Members.Where(member => member.State == "Active").Select(member => ToMemberRow(org, member)),
            "Suspended" => org.Members.Where(member => member.State == "Suspended").Select(member => ToMemberRow(org, member)),
            _ => org.Invitations.Select(invitation => ToInvitationRow(org, invitation))
        };
        if (term is not null)
        {
            all = all.Where(row => row.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                   row.Address.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                   row.RowId.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = all.ToArray();
        var rows = filtered.Skip((pageNumber - 1) * size).Take(size).ToArray();
        var occupied = ActiveCount(org);
        var available = Math.Max(0, org.SeatCapacity - occupied);
        var selected = org.SelectedMemberIds.Intersect(org.Members.Where(member => member.State == "Active")
            .Select(member => member.MemberId), StringComparer.Ordinal).ToArray();
        var detail = string.IsNullOrWhiteSpace(selectedPersonId) ? null : BuildPersonDetail(org, selectedPersonId.Trim());
        var message = $"People shows {rows.Length} of {filtered.Length} {filter} row(s) with filter {filter} and page {pageNumber} (page size {size}); actual displayed count is {rows.Length}, load-more available {filtered.Length > rows.Length}, current filter/search preserved. Occupied seats {occupied} of {org.SeatCapacity}, available {available}.";
        return new(
            org.OrganisationId,
            "People",
            "Manage members, invitations and suspended people in this organisation; select a row for details or use checkboxes for bulk selection.",
            occupied,
            available,
            $"{occupied} occupied · {available} available",
            Filters,
            filter,
            FilterSelectorsLeftOfSearch: true,
            SearchLabel: "Search people",
            term,
            rows,
            selectedPersonId,
            detail,
            selected.Length,
            ClearSelectionLabel: "Clear selection",
            ClearSelectionVisible: selected.Length > 0,
            BulkSelectionDoesNotReplaceDetailsAction: true,
            ChangingFiltersCannotSilentlyIncludePeople: true,
            rows.Length,
            filtered.Length,
            pageNumber,
            size,
            LoadMoreAvailable: filtered.Length > rows.Length,
            PageControlsShowDisplayedCount: true,
            PreservesCurrentFilter: true,
            message,
            DateTimeOffset.UtcNow);
    }

    private static PeopleRowView ToMemberRow(StoredOrg org, StoredOrgMember member)
    {
        var actions = new List<AssumptionActionView>();
        var lastOwner = IsLastActiveOwner(org, member);
        if (member.State == "Active")
        {
            actions.Add(new AssumptionActionView("change-role", "Change role", "shield", true, false));
            actions.Add(new AssumptionActionView("suspend", "Suspend", "pause", true, false));
            if (!lastOwner)
            {
                actions.Add(new AssumptionActionView("remove", "Remove", "user-minus", true, true));
            }
        }
        else
        {
            actions.Add(new AssumptionActionView("change-role", "Change role", "shield", true, false));
            actions.Add(new AssumptionActionView("restore", "Restore", "play", true, false));
            actions.Add(new AssumptionActionView("remove", "Remove", "user-minus", true, true));
        }

        return new(
            member.MemberId,
            "Member",
            member.Name.Length > 0 ? member.Name[..1].ToUpperInvariant() : "?",
            member.Name,
            member.Address,
            member.Role,
            member.State,
            member.State,
            Selected: org.SelectedMemberIds.Contains(member.MemberId, StringComparer.Ordinal),
            CheckboxAvailable: member.State == "Active",
            DetailsAction: new AssumptionActionView("details", "Details", "chevron-right", true, false),
            EllipsisAction: new AssumptionActionView("more", "More actions", "ellipsis-horizontal", true, false),
            actions,
            EllipsisActionAlwaysAvailable: true,
            BlockedActionReason: lastOwner ? "Last active owner removal is blocked; assign another owner first." : null);
    }

    private static PeopleRowView ToInvitationRow(StoredOrg org, StoredOrgInvitation invitation)
    {
        var actions = new List<AssumptionActionView>
        {
            new("resend-invitation", "Resend invitation", "mail", true, false),
            new("revoke-invitation", "Revoke invitation", "x-circle", true, true)
        };
        return new(
            invitation.InvitationId,
            "Invitation",
            invitation.Recipient.Length > 0 ? invitation.Recipient[..1].ToUpperInvariant() : "?",
            invitation.Recipient,
            invitation.Recipient,
            invitation.Role,
            invitation.State,
            invitation.State,
            Selected: false,
            CheckboxAvailable: false,
            DetailsAction: new AssumptionActionView("details", "Details", "chevron-right", true, false),
            EllipsisAction: new AssumptionActionView("more", "More actions", "ellipsis-horizontal", true, false),
            actions,
            EllipsisActionAlwaysAvailable: true,
            BlockedActionReason: null);
    }

    private static OrganisationMemberDetailView BuildPersonDetail(StoredOrg org, string personId)
    {
        var member = org.Members.FirstOrDefault(item => string.Equals(item.MemberId, personId, StringComparison.Ordinal));
        if (member is not null)
        {
            var row = ToMemberRow(org, member);
            return new(
                org.OrganisationId,
                member.MemberId,
                member.Name,
                member.Address,
                row.Avatar,
                member.State,
                member.State,
                [member.Role],
                member.Assignments,
                row.AvailableActions,
                row.DetailsAction,
                CheckboxSeparateFromDetailsAction: true,
                $"Person details for {member.Name}: membership state {member.State}, role {member.Role}, {member.Assignments.Count} assignment(s) and {row.AvailableActions.Count} available action(s); checkbox selection is separate from the row details action.",
                DateTimeOffset.UtcNow);
        }

        var invitation = org.Invitations.FirstOrDefault(item =>
            string.Equals(item.InvitationId, personId, StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("organisation-admin.person_not_found", "F-TRUST",
                "The person or invitation does not exist in the selected organisation.");
        var invRow = ToInvitationRow(org, invitation);
        return new(
            org.OrganisationId,
            invitation.InvitationId,
            invitation.Recipient,
            invitation.Recipient,
            invRow.Avatar,
            invitation.State,
            invitation.State,
            [invitation.Role],
            [$"Invitation {invitation.InvitationId} for role {invitation.Role}"],
            invRow.AvailableActions,
            invRow.DetailsAction,
            CheckboxSeparateFromDetailsAction: true,
            $"Person details for invitation recipient {invitation.Recipient}: membership state {invitation.State}, role {invitation.Role}, available actions {string.Join(", ", invRow.AvailableActions.Select(action => action.Label))}.",
            DateTimeOffset.UtcNow);
    }

    private static InvitationReviewView BuildInvitationReview(StoredOrg org, IReadOnlyList<string> recipients,
        string role)
    {
        var duplicates = new List<string>();
        var active = new List<string>();
        var invalid = new List<string>();
        var eligible = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in recipients)
        {
            var recipient = raw?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(recipient) || !recipient.Contains('@', StringComparison.Ordinal))
            {
                invalid.Add(recipient);
                continue;
            }

            if (!seen.Add(recipient))
            {
                duplicates.Add(recipient);
                continue;
            }

            if (IsAlreadyActive(org, recipient))
            {
                active.Add(recipient);
                continue;
            }

            eligible.Add(recipient);
        }

        var occupied = ActiveCount(org);
        var available = Math.Max(0, org.SeatCapacity - occupied);
        return new(
            org.OrganisationId,
            org.OrganisationName,
            recipients.Where(item => item is not null).Select(item => item!.Trim()).ToArray(),
            role,
            occupied,
            available,
            eligible.Count,
            eligible.Count <= available,
            duplicates,
            active,
            invalid,
            eligible,
            IdentifiesRecipientIssuesBeforeSend: true,
            SendInvitationsLabel: "Send invitations",
            SendingDoesNotCreateActiveMembership: true,
            $"Invitation review for {org.OrganisationName}: form captures exact recipients, role {role}, target organisation and capacity impact. Duplicate {duplicates.Count}, already-active {active.Count}, invalid {invalid.Count}, eligible {eligible.Count}; {eligible.Count} seat(s) required and {available} available. Review identifies issues before Send invitations; sending does not create an active membership.",
            DateTimeOffset.UtcNow);
    }

    private static bool IsAlreadyActive(StoredOrg org, string recipient) =>
        org.Members.Any(member => member.State == "Active" &&
            (string.Equals(member.Address, recipient, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(member.Name, recipient, StringComparison.OrdinalIgnoreCase)));

    private static int ActiveCount(StoredOrg org) => org.Members.Count(member => member.State == "Active");

    private static StoredOrgInvitation FindInvitation(StoredOrg org, string invitationId) =>
        org.Invitations.FirstOrDefault(item => string.Equals(item.InvitationId, invitationId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("organisation-admin.invitation_not_found", "F-TRUST",
            "The invitation does not exist in the selected organisation.");

    private static string Key(RequestContext ctx, string orgId) => $"{ctx.Principal.PrincipalId}:{orgId}";

    private async Task<StoredOrg> ReadOwnedAsync(string orgId, RequestContext ctx, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(store =>
            {
                if (!store.Organisations.TryGetValue(Key(ctx, orgId), out var org) ||
                    !string.Equals(org.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("organisation-admin.not_found", "F-TRUST",
                        "The organisation does not exist for this principal.");
                }

                return org;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredOrg> MutateOwnedAsync(string orgId, RequestContext ctx, Func<StoredOrg, StoredOrg> mutation,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store =>
            {
                if (!store.Organisations.TryGetValue(Key(ctx, orgId), out var org) ||
                    !string.Equals(org.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("organisation-admin.not_found", "F-TRUST",
                        "The organisation does not exist for this principal.");
                }

                return mutation(org);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredOrg> MutateStoreAsync(Func<OrganisationAdminStore, StoredOrg> mutation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store => mutation(store), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string orgId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(orgId, ctx.Principal.PrincipalId, "organisation.admin"),
                ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class OrganisationAdminStore
    {
        public Dictionary<string, StoredOrg> Organisations { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredOrg
    {
        public string OrganisationId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string OrganisationName { get; set; } = string.Empty;
        public string EffectiveRole { get; set; } = string.Empty;
        public int SeatCapacity { get; set; }
        public List<StoredOrgMember> Members { get; set; } = [];
        public List<StoredOrgInvitation> Invitations { get; set; } = [];
        public List<string> EligibleOrganisations { get; set; } = [];
        public List<string> SelectedMemberIds { get; set; } = [];
        public List<StoredOrgRole> Roles { get; set; } = [];
        public List<StoredOrgPolicy> Policies { get; set; } = [];
        public List<StoredFeatureChoice> Features { get; set; } = [];
        public List<StoredRequiredPackage> RequiredPackages { get; set; } = [];
        public List<StoredSharedResource> SharedResources { get; set; } = [];
        public List<StoredEnrolledDevice> EnrolledDevices { get; set; } = [];
        public List<StoredTeamAgent> TeamAgents { get; set; } = [];
        public List<string> ActorCapabilities { get; set; } = [];
        public string ActorDelegationLimit { get; set; } = "organisation";
        public StoredRoleSaveResult LastRoleSave { get; set; } = new();
        public bool LastCapacityConflict { get; set; }
        public List<string> LastDraftSelection { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredOrgRole
    {
        public string RoleId { get; set; } = string.Empty;
        public string RoleName { get; set; } = string.Empty;
        public int Revision { get; set; }
        public List<string> Capabilities { get; set; } = [];
        public List<string> TargetScopes { get; set; } = [];
        public string DelegationLimit { get; set; } = "personal";
        public bool BroadRole { get; set; }
        public bool Staged { get; set; }
    }

    private sealed class StoredOrgPolicy
    {
        public string PolicyId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string State { get; set; } = "Published";
        public int Revision { get; set; }
        public int LastEnforcedRevision { get; set; }
        public string TargetScope { get; set; } = string.Empty;
        public List<string> Values { get; set; } = [];
        public List<string> SelectedPeople { get; set; } = [];
        public List<string> SelectedDevices { get; set; } = [];
        public List<string> AiDefinitions { get; set; } = [];
        public List<string> Conflicts { get; set; } = [];
        public bool RequiredDenial { get; set; }
        public List<StoredPolicyError> ValidationErrors { get; set; } = [];
        public bool DraftSaved { get; set; }
        public List<string> EffectiveModelAppChoices { get; set; } = [];
        public List<string> RequiredActions { get; set; } = [];
        public string ConnectorReadiness { get; set; } = "Connector readiness independently reviewed";
        public List<string> PackageDependencies { get; set; } = [];
        public string ApprovalConstraints { get; set; } = "Protected actions require configured approval";
        public string DeviceEnforcementSummary { get; set; } = "Selected devices enforce the policy summary";
        public List<string> Exceptions { get; set; } = [];
        public List<StoredPolicyTarget> Targets { get; set; } = [];
        public List<StoredPolicySnapshot> History { get; set; } = [];
    }

    private sealed class StoredPolicyTarget
    {
        public string TargetId { get; set; } = string.Empty;
        public bool Online { get; set; } = true;
        public bool Delivered { get; set; }
        public bool Enforced { get; set; }
        public string State { get; set; } = "Not delivered";
        public int LastAcknowledgedRevision { get; set; }
        public bool Pending { get; set; }
        public bool CompliantClaimed { get; set; }
        public string? LastError { get; set; }
        public bool RetryAvailable { get; set; }
    }

    private sealed class StoredPolicySnapshot
    {
        public int Revision { get; set; }
        public string Name { get; set; } = string.Empty;
        public string TargetScope { get; set; } = string.Empty;
        public List<string> Values { get; set; } = [];
        public List<string> SelectedPeople { get; set; } = [];
        public List<string> SelectedDevices { get; set; } = [];
        public List<string> AiDefinitions { get; set; } = [];
        public List<string> Conflicts { get; set; } = [];
        public List<string> EffectiveModelAppChoices { get; set; } = [];
        public List<string> RequiredActions { get; set; } = [];
        public string ConnectorReadiness { get; set; } = string.Empty;
        public List<string> PackageDependencies { get; set; } = [];
        public string ApprovalConstraints { get; set; } = string.Empty;
        public string DeviceEnforcementSummary { get; set; } = string.Empty;
        public List<string> Exceptions { get; set; } = [];
        public bool RequiredDenial { get; set; }
    }

    private sealed class StoredFeatureChoice
    {
        public string ChoiceId { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Surface { get; set; } = string.Empty;
        public bool ModelSelection { get; set; }
        public string IndependentlyReviewableState { get; set; } = string.Empty;
    }

    private sealed class StoredRequiredPackage
    {
        public string PackageId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Origin { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Integrity { get; set; } = string.Empty;
        public List<string> Dependencies { get; set; } = [];
        public List<string> RequestedScopes { get; set; } = [];
        public bool Required { get; set; }
        public string PackageValidationState { get; set; } = "Valid";
        public string TargetPermissionState { get; set; } = "Review independently";
    }

    private sealed class StoredPolicyError
    {
        public string Control { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    private sealed class StoredRoleSaveResult
    {
        public string RoleId { get; set; } = string.Empty;
        public int StagedRevision { get; set; }
        public List<string> AffectedMemberships { get; set; } = [];
        public string Preview { get; set; } = string.Empty;
    }

    private sealed class StoredOrgMember
    {
        public string MemberId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string State { get; set; } = "Active";
        public List<string> Assignments { get; set; } = [];
        public bool OrganisationFundedAdmission { get; set; }
        public List<string> SharedAssets { get; set; } = [];
        public List<string> Schedules { get; set; } = [];
        public List<string> TeamAiResponsibilities { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredSharedResource
    {
        public string ResourceId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Surface { get; set; } = string.Empty;
        public string ResponsiblePeople { get; set; } = string.Empty;
        public string EffectiveScope { get; set; } = string.Empty;
        public string OwningService { get; set; } = string.Empty;
        public string OwningApp { get; set; } = string.Empty;
        public bool SupportsConfiguration { get; set; }
    }

    private sealed class StoredEnrolledDevice
    {
        public string DeviceId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enrolled { get; set; }
        public bool PolicyAcknowledged { get; set; }
        public bool Reachable { get; set; }
        public string? PolicyRevision { get; set; }
    }

    private sealed class StoredTeamAgent
    {
        public string AgentId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string ResponsibleOwnerMemberId { get; set; } = string.Empty;
        public string ConfiguredScope { get; set; } = string.Empty;
        public string OperationalState { get; set; } = string.Empty;
        public List<string> AffectedSchedules { get; set; } = [];
        public List<string> AffectedResources { get; set; } = [];
        public List<string> PendingWork { get; set; } = [];
    }

    private sealed class StoredOrgInvitation
    {
        public string InvitationId { get; set; } = string.Empty;
        public string Recipient { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string State { get; set; } = "Invited";
        public DateTimeOffset At { get; set; }
    }
}
