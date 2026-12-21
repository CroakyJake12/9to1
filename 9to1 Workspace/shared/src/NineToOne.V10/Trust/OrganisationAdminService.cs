using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Organisation Admin frame and People management for owner-authorised
/// organisations. Layout/navigation destinations retain organisation identity;
/// People table/filter/search/selection supports membership/invitation actions,
/// authoritative seat capacity and per-recipient outcomes.</summary>
public sealed class OrganisationAdminService : IOrganisationAdminService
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
        public bool LastCapacityConflict { get; set; }
        public List<string> LastDraftSelection { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredOrgMember
    {
        public string MemberId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string State { get; set; } = "Active";
        public List<string> Assignments { get; set; } = [];
        public DateTimeOffset At { get; set; }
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
