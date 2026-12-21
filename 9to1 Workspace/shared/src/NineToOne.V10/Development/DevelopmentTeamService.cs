using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Canonical Team Control detail and permanent Multi-Agent
/// conversation participation/promotion. Team members are saved only as a
/// ready Team with two or more agents and retain responsibilities,
/// contributions and coordination roles. Participants is separate from Team
/// and delegated work; pause/resume/removal affects future turns while
/// retaining earlier authorship. Normal/Temporary promotion prepares a review,
/// requires local save for Temporary conversations and preserves the existing
/// conversation, historical authorship and permission boundaries, exposing
/// only shared context and never private agent memory.</summary>
public sealed class DevelopmentTeamService : IDevelopmentTeamService
{
    private static readonly string[] ConversationTypes = ["Normal", "Temporary", "Multi-Agent"];

    private readonly JsonState<DevelopmentTeamStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DevelopmentTeamService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<DevelopmentTeamStore>(rootDirectory, "development.team");
        _audit = audit;
    }

    public async Task<TeamDetailView> OpenTeamDetailAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var stored = await ReadTeamAsync(ctx, ct).ConfigureAwait(false);
        return BuildTeamView(stored);
    }

    public async Task<TeamDetailView> SaveTeamAsync(TeamMembersRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TeamMembers))
        {
            throw V10Guard.Validation("development-team.members_required", "F-PLAT",
                "Saving a Team requires Team members, one per line, and at least two members for a ready Team.");
        }

        var lines = request.TeamMembers.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        var members = ParseMembers(lines);
        if (members.Count < 2)
        {
            throw V10Guard.Validation("development-team.minimum_members_required", "F-PLAT",
                "A Team cannot be saved as a ready Team with fewer than two agents.");
        }

        if (members.Select(member => member.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != members.Count)
        {
            throw V10Guard.Validation("development-team.member_exists", "F-PLAT",
                "Team members must be distinct agents.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        StoredTeamDetail updated;
        try
        {
            updated = await _state.MutateAsync(persisted =>
            {
                var stored = new StoredTeamDetail
                {
                    PrincipalId = ctx.Principal.PrincipalId,
                    TeamMembersText = string.Join("\n", lines),
                    Members = members,
                    Saved = true,
                    At = DateTimeOffset.UtcNow
                };
                persisted.Teams[ctx.Principal.PrincipalId] = stored;
                return stored;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
        await AuditAsync("development_team.saved", ctx, "team", $"{members.Count} members", ct).ConfigureAwait(false);
        return BuildTeamView(updated);
    }

    public async Task<ParticipantsView> OpenParticipantsAsync(ParticipantsOpenRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ConversationId))
        {
            throw V10Guard.Validation("development-team.conversation_invalid", "F-PLAT",
                "Participants requires a conversation identity.");
        }

        var type = NormalizeType(request.ConversationType);
        var key = Key(ctx, request.ConversationId.Trim());
        var conversation = await MutateConversationAsync(key, ctx, existing =>
        {
            if (existing is not null)
            {
                return existing;
            }

            return new StoredConversation
            {
                ConversationId = request.ConversationId.Trim(),
                PrincipalId = ctx.Principal.PrincipalId,
                ConversationType = type,
                SavedLocally = type != "Temporary" || request.SavedLocally,
                At = DateTimeOffset.UtcNow
            };
        }, ct).ConfigureAwait(false);
        return BuildParticipantsView(conversation);
    }

    public async Task<ParticipantsView> AddParticipantAsync(AddParticipantRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ConversationId) ||
            string.IsNullOrWhiteSpace(request.AgentIdentity) || string.IsNullOrWhiteSpace(request.RoleInConversation) ||
            string.IsNullOrWhiteSpace(request.ModelOrAgentConfiguration) ||
            string.IsNullOrWhiteSpace(request.SharedContext))
        {
            throw V10Guard.Validation("development-team.participant_invalid", "F-PLAT",
                "Adding a participant requires conversation identity, agent identity, role, model or agent configuration and shared context.");
        }

        var key = Key(ctx, request.ConversationId.Trim());
        var conversation = await MutateConversationAsync(key, ctx, existing =>
        {
            var stored = existing ?? throw V10Guard.NotFound("development-team.conversation_not_found", "F-PLAT",
                "The conversation does not exist for this principal.");
            if (stored.ConversationType == "Temporary" && !stored.SavedLocally)
            {
                throw V10Guard.Validation("development-team.save_locally_required", "F-PLAT",
                    "A Temporary conversation must first be saved locally before participants or promotion can be added.");
            }

            var now = DateTimeOffset.UtcNow;
            if (stored.ConversationType == "Multi-Agent")
            {
                var participantId = $"participant-{Guid.NewGuid():N}";
                stored.Participants.Add(new StoredParticipant
                {
                    ParticipantId = participantId,
                    Identity = request.AgentIdentity.Trim(),
                    Role = request.RoleInConversation.Trim(),
                    ModelOrConfiguration = request.ModelOrAgentConfiguration.Trim(),
                    SharedContext = request.SharedContext.Trim(),
                    State = "Active",
                    At = now
                });
                if (!stored.HistoricalAuthors.Contains(request.AgentIdentity.Trim(), StringComparer.Ordinal))
                {
                    stored.HistoricalAuthors.Add(request.AgentIdentity.Trim());
                }

                stored.At = now;
                return stored;
            }

            stored.PromotionProposals.Add(new StoredPromotionProposal
            {
                ProposalId = $"proposal-{Guid.NewGuid():N}",
                Identity = request.AgentIdentity.Trim(),
                Role = request.RoleInConversation.Trim(),
                SharedContext = request.SharedContext.Trim(),
                At = now
            });
            stored.At = now;
            return stored;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_team.participant_added", ctx, conversation.ConversationId,
            conversation.ConversationType, ct).ConfigureAwait(false);
        return BuildParticipantsView(conversation);
    }

    public async Task<ParticipantsView> PauseParticipantAsync(ParticipantActionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var conversation = await MutateParticipantAsync(request, ctx, (stored, participant) =>
        {
            participant.State = "Paused";
            participant.At = DateTimeOffset.UtcNow;
            stored.At = participant.At;
            return stored;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_team.participant_paused", ctx, conversation.ConversationId,
            request.ParticipantId, ct).ConfigureAwait(false);
        return BuildParticipantsView(conversation);
    }

    public async Task<ParticipantsView> ResumeParticipantAsync(ParticipantActionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var conversation = await MutateParticipantAsync(request, ctx, (stored, participant) =>
        {
            participant.State = "Active";
            participant.At = DateTimeOffset.UtcNow;
            stored.At = participant.At;
            return stored;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_team.participant_resumed", ctx, conversation.ConversationId,
            request.ParticipantId, ct).ConfigureAwait(false);
        return BuildParticipantsView(conversation);
    }

    public async Task<ParticipantsView> RemoveParticipantAsync(ParticipantActionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ConversationId) ||
            string.IsNullOrWhiteSpace(request.ParticipantId))
        {
            throw V10Guard.Validation("development-team.participant_action_invalid", "F-PLAT",
                "A participant action requires conversation and participant identities.");
        }

        var key = Key(ctx, request.ConversationId.Trim());
        var conversation = await MutateConversationAsync(key, ctx, existing =>
        {
            var stored = existing ?? throw V10Guard.NotFound("development-team.conversation_not_found", "F-PLAT",
                "The conversation does not exist for this principal.");
            var participant = stored.Participants.FirstOrDefault(item =>
                string.Equals(item.ParticipantId, request.ParticipantId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("development-team.participant_not_found", "F-PLAT",
                    "The participant does not exist in this conversation.");
            if (!stored.HistoricalAuthors.Contains(participant.Identity, StringComparer.Ordinal))
            {
                stored.HistoricalAuthors.Add(participant.Identity);
            }

            stored.Participants.Remove(participant);
            stored.At = DateTimeOffset.UtcNow;
            return stored;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_team.participant_removed", ctx, conversation.ConversationId,
            request.ParticipantId, ct).ConfigureAwait(false);
        return BuildParticipantsView(conversation);
    }

    public async Task<ParticipantsView> SaveLocallyAsync(SaveConversationLocallyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ConversationId))
        {
            throw V10Guard.Validation("development-team.conversation_invalid", "F-PLAT",
                "Saving locally requires a conversation identity.");
        }

        var conversation = await MutateConversationAsync(Key(ctx, request.ConversationId.Trim()), ctx, existing =>
        {
            var stored = existing ?? throw V10Guard.NotFound("development-team.conversation_not_found", "F-PLAT",
                "The conversation does not exist for this principal.");
            stored.SavedLocally = true;
            stored.At = DateTimeOffset.UtcNow;
            return stored;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_team.conversation_saved_locally", ctx, conversation.ConversationId,
            conversation.ConversationType, ct).ConfigureAwait(false);
        return BuildParticipantsView(conversation);
    }

    public async Task<ParticipantsView> PromoteToMultiAgentAsync(PromoteConversationRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ConversationId))
        {
            throw V10Guard.Validation("development-team.conversation_invalid", "F-PLAT",
                "Promoting to Multi-Agent requires a conversation identity.");
        }

        var conversation = await MutateConversationAsync(Key(ctx, request.ConversationId.Trim()), ctx, existing =>
        {
            var stored = existing ?? throw V10Guard.NotFound("development-team.conversation_not_found", "F-PLAT",
                "The conversation does not exist for this principal.");
            if (stored.ConversationType == "Multi-Agent")
            {
                throw V10Guard.Conflict("development-team.already_multi_agent", "F-PLAT",
                    "The conversation is already Multi-Agent.", ctx.TraceId);
            }

            if (stored.ConversationType == "Temporary" && !stored.SavedLocally)
            {
                throw V10Guard.Validation("development-team.save_locally_required", "F-PLAT",
                    "A Temporary conversation must first be saved locally before promotion to Multi-Agent.");
            }

            if (stored.PromotionProposals.Count == 0)
            {
                throw V10Guard.Validation("development-team.promotion_review_required", "F-PLAT",
                    "Promotion to Multi-Agent requires at least one participant in the promotion review.");
            }

            var now = DateTimeOffset.UtcNow;
            var identities = new List<string>();
            foreach (var proposal in stored.PromotionProposals)
            {
                stored.Participants.Add(new StoredParticipant
                {
                    ParticipantId = $"participant-{Guid.NewGuid():N}",
                    Identity = proposal.Identity,
                    Role = proposal.Role,
                    ModelOrConfiguration = "Inherited from promotion review",
                    SharedContext = proposal.SharedContext,
                    State = "Active",
                    At = now
                });
                identities.Add(proposal.Identity);
                if (!stored.HistoricalAuthors.Contains(proposal.Identity, StringComparer.Ordinal))
                {
                    stored.HistoricalAuthors.Add(proposal.Identity);
                }
            }

            stored.ConversationType = "Multi-Agent";
            stored.SavedLocally = true;
            stored.PromotionHistory.Add(new StoredPromotionHistory
            {
                PromotionId = $"promotion-{Guid.NewGuid():N}",
                At = now,
                PromotedIdentities = identities,
                ExistingConversationPreserved = true,
                HistoricalAuthorshipPreserved = true,
                PermissionBoundariesPreserved = true,
                PrivateMemoryNotExposed = true,
                SharedScopeOnly = true
            });
            stored.PromotionProposals.Clear();
            stored.At = now;
            return stored;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_team.promoted", ctx, conversation.ConversationId,
            conversation.ConversationType, ct).ConfigureAwait(false);
        return BuildParticipantsView(conversation);
    }

    private async Task<StoredTeamDetail> ReadTeamAsync(RequestContext ctx, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(persisted =>
                persisted.Teams.TryGetValue(ctx.Principal.PrincipalId, out var stored)
                    ? stored
                    : new StoredTeamDetail { PrincipalId = ctx.Principal.PrincipalId }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredConversation> MutateParticipantAsync(ParticipantActionRequest request,
        RequestContext ctx, Func<StoredConversation, StoredParticipant, StoredConversation> mutation,
        CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ConversationId) ||
            string.IsNullOrWhiteSpace(request.ParticipantId))
        {
            throw V10Guard.Validation("development-team.participant_action_invalid", "F-PLAT",
                "A participant action requires conversation and participant identities.");
        }

        return await MutateConversationAsync(Key(ctx, request.ConversationId.Trim()), ctx, existing =>
        {
            var stored = existing ?? throw V10Guard.NotFound("development-team.conversation_not_found", "F-PLAT",
                "The conversation does not exist for this principal.");
            var participant = stored.Participants.FirstOrDefault(item =>
                string.Equals(item.ParticipantId, request.ParticipantId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("development-team.participant_not_found", "F-PLAT",
                    "The participant does not exist in this conversation.");
            return mutation(stored, participant);
        }, ct).ConfigureAwait(false);
    }

    private async Task<StoredConversation> MutateConversationAsync(string key, RequestContext ctx,
        Func<StoredConversation?, StoredConversation> mutation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                persisted.Conversations.TryGetValue(key, out var existing);
                if (existing is not null &&
                    !string.Equals(existing.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    existing = null;
                }

                var updated = mutation(existing);
                persisted.Conversations[key] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static List<TeamMemberView> ParseMembers(IEnumerable<string> lines)
    {
        var members = new List<TeamMemberView>();
        foreach (var line in lines)
        {
            var parts = line.Split('|', StringSplitOptions.TrimEntries);
            var name = parts.ElementAtOrDefault(0);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var responsibility = parts.ElementAtOrDefault(1);
            var contributions = parts.ElementAtOrDefault(2);
            var role = parts.ElementAtOrDefault(3) ?? string.Empty;
            members.Add(new TeamMemberView(
                name,
                string.IsNullOrWhiteSpace(responsibility) ? "Responsibility not recorded" : responsibility,
                string.IsNullOrWhiteSpace(contributions) ? "Contributions not recorded" : contributions,
                role,
                role.Contains("coordinat", StringComparison.OrdinalIgnoreCase)));
        }

        return members;
    }

    private static TeamDetailView BuildTeamView(StoredTeamDetail stored)
    {
        var members = stored.Members;
        var count = members.Count;
        var ready = stored.Saved && count >= 2;
        var message = stored.Saved
            ? $"Saved ready Team with {count} member(s); responsibilities and contributions remain visible and coordination roles are permitted."
            : count == 0
                ? "Team Control detail is open; enter Team members, one per line, and Save team. Fewer than two members cannot be saved as a ready Team."
                : $"Team Control detail has {count} member(s); at least two members are required before Save team can create a ready Team.";
        return new(
            "Team",
            "team",
            "outline of two people",
            "Team requires two or more agents to work together on the outcome; members' responsibilities and contributions remain visible and coordination roles are permitted.",
            "Team members",
            stored.TeamMembersText,
            TeamMembersFullWidthMultiline: true,
            TeamMembersBelowDescriptionAndEnablement: true,
            SaveTeamLabel: "Save team",
            SaveTeamBelowField: true,
            members,
            count,
            $"{count} member{(count == 1 ? string.Empty : "s")}",
            MemberCountBadgeRounded: true,
            MemberCountBadgeFollowsForm: true,
            ParticipantsButtonLabel: "Participants",
            ParticipantsButtonIcon: "team",
            ParticipantsButtonNextToBadge: true,
            ControlsVisibleWhileSelected: true,
            ReadyTeam: ready,
            CanSaveAsReadyTeam: count >= 2,
            ResponsibilitiesAndContributionsVisible: true,
            CoordinationRolesPermitted: true,
            message,
            stored.At == default ? DateTimeOffset.UtcNow : stored.At);
    }

    private static ParticipantsView BuildParticipantsView(StoredConversation stored)
    {
        var isMultiAgent = stored.ConversationType == "Multi-Agent";
        var participants = stored.Participants.OrderBy(item => item.At).ThenBy(item => item.ParticipantId, StringComparer.Ordinal)
            .Select(item => BuildParticipant(item)).ToArray();
        var proposals = stored.PromotionProposals.OrderBy(item => item.At).ThenBy(item => item.ProposalId, StringComparer.Ordinal)
            .Select(item => new PromotionProposalView(
                item.ProposalId,
                item.Identity,
                item.Role,
                item.SharedContext,
                NameRoleAndScopeVisible: true,
                PreparedForPromotionReview: true,
                item.At)).ToArray();
        var history = stored.PromotionHistory.OrderBy(item => item.At).ThenBy(item => item.PromotionId, StringComparer.Ordinal)
            .Select(item => new PromotionHistoryView(
                item.PromotionId,
                item.At,
                item.PromotedIdentities.Count,
                item.PromotedIdentities,
                item.ExistingConversationPreserved,
                item.HistoricalAuthorshipPreserved,
                item.PermissionBoundariesPreserved,
                item.PrivateMemoryNotExposed,
                item.SharedScopeOnly)).ToArray();
        var requiresSave = stored.ConversationType == "Temporary" && !stored.SavedLocally;
        var promotionAvailable = !isMultiAgent && !requiresSave && proposals.Length > 0;
        var actionLabel = isMultiAgent ? "Add participant" : "Add to promotion review";
        var message = requiresSave
            ? "Temporary conversation must be saved locally first; Save locally first appears in the Conversation type card before promotion is available."
            : isMultiAgent
                ? $"Multi-Agent conversation has {participants.Length} participant(s); Pause/Resume and Remove from future turns affect future turns while earlier authorship remains retained."
                : proposals.Length > 0
                    ? $"Promotion review prepared for {proposals.Length} participant proposal(s) in the right-column Conversation type card; existing conversation, historical authorship and permission boundaries remain unchanged, and only shared context is included."
                    : $"Conversation type is {stored.ConversationType}; Add participant prepares a promotion review for Normal/Temporary conversations, while Multi-Agent conversations add participants directly.";
        return new(
            stored.ConversationId,
            stored.ConversationType,
            stored.SavedLocally,
            isMultiAgent,
            SeparateFromTeamControl: true,
            SeparateFromDelegatedChildRuns: true,
            SidebarEntryLabel: "Participants",
            SidebarIcon: "team",
            SidebarPosition: "between Controls and Delegated work",
            BackToTaskVisibleWithoutHover: true,
            BackToTaskLabel: "Back to task",
            BackToTaskIcon: "arrow-left",
            BackToTaskPosition: "upper-right-of-page-header",
            WiderLeftColumn: true,
            ConversationAndParticipantCardsAboveAddParticipant: true,
            NarrowerRightColumn: true,
            ConversationTypeCardLabel: "Conversation type",
            DelegatedWorkersCardLabel: "Delegated workers",
            PromotionHistoryCardLabel: "Promotion history",
            RightColumnOrder: ["Conversation type", "Delegated workers", "Promotion history"],
            participants,
            new AddParticipantFormView(
                AgentIdentityLabel: "Agent identity",
                RoleLabel: "Role in this conversation",
                ModelOrConfigurationLabel: "Model or agent configuration",
                SharedContextLabel: "Shared context",
                ActionLabel: actionLabel,
                ActionIcon: "user-plus",
                FieldsStackAboveActionButton: true,
                ButtonReadsAddToPromotionReview: !isMultiAgent,
                ControlsDependOnConversationStateNotHover: true,
                DateTimeOffset.UtcNow),
            PromotionButtonLabel: "Promote to Multi-Agent",
            PromotionButtonIcon: "team",
            PromotionButtonEmphasised: true,
            PromotionButtonHasTwoPersonIcon: true,
            PromotionButtonVisibleWithoutHover: true,
            PromotionAvailable: promotionAvailable,
            SaveLocallyFirstLabel: "Save locally first",
            SaveLocallyFirstIcon: "save",
            SaveLocallyFirstVisible: requiresSave,
            SaveLocallyFirstOutlinedFloppyDiskIcon: requiresSave,
            proposals,
            history,
            stored.HistoricalAuthors.ToArray(),
            message,
            stored.At == default ? DateTimeOffset.UtcNow : stored.At);
    }

    private static ParticipantView BuildParticipant(StoredParticipant participant)
    {
        var actions = new List<AssumptionActionView>
        {
            participant.State == "Paused"
                ? new AssumptionActionView("resume", "Resume", "play", true, false)
                : new AssumptionActionView("pause", "Pause", "pause", true, false),
            new AssumptionActionView("remove", "Remove from future turns", "user-minus", true, false)
        };
        return new(
            participant.ParticipantId,
            participant.Identity,
            participant.Role,
            participant.ModelOrConfiguration,
            participant.SharedContext,
            participant.State,
            participant.State,
            NameLeftStateBadgeRight: true,
            RoleModelAndScopeBelow: true,
            actions,
            ActionsBelowInformation: true,
            ActionsVisibleWithoutHover: true,
            EarlierAuthorshipRetained: true,
            participant.At);
    }

    private static string NormalizeType(string? value)
    {
        var match = ConversationTypes.FirstOrDefault(option =>
            string.Equals(option, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("development-team.conversation_type_invalid", "F-PLAT",
            "Conversation type must be Normal, Temporary or Multi-Agent.");
    }

    private static string Key(RequestContext ctx, string conversationId) =>
        $"{ctx.Principal.PrincipalId}:{conversationId}";

    private async Task AuditAsync(string action, RequestContext ctx, string target, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(target, ctx.Principal.PrincipalId, "development.team"),
                ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class DevelopmentTeamStore
    {
        public Dictionary<string, StoredTeamDetail> Teams { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredConversation> Conversations { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredTeamDetail
    {
        public string PrincipalId { get; set; } = string.Empty;
        public string TeamMembersText { get; set; } = string.Empty;
        public List<TeamMemberView> Members { get; set; } = [];
        public bool Saved { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredConversation
    {
        public string ConversationId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string ConversationType { get; set; } = "Normal";
        public bool SavedLocally { get; set; }
        public List<StoredParticipant> Participants { get; set; } = [];
        public List<StoredPromotionProposal> PromotionProposals { get; set; } = [];
        public List<StoredPromotionHistory> PromotionHistory { get; set; } = [];
        public List<string> HistoricalAuthors { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredParticipant
    {
        public string ParticipantId { get; set; } = string.Empty;
        public string Identity { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string ModelOrConfiguration { get; set; } = string.Empty;
        public string SharedContext { get; set; } = string.Empty;
        public string State { get; set; } = "Active";
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredPromotionProposal
    {
        public string ProposalId { get; set; } = string.Empty;
        public string Identity { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string SharedContext { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredPromotionHistory
    {
        public string PromotionId { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
        public List<string> PromotedIdentities { get; set; } = [];
        public bool ExistingConversationPreserved { get; set; }
        public bool HistoricalAuthorshipPreserved { get; set; }
        public bool PermissionBoundariesPreserved { get; set; }
        public bool PrivateMemoryNotExposed { get; set; }
        public bool SharedScopeOnly { get; set; }
    }
}
