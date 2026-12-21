namespace NineToOne.V10.Contracts;

/// <summary>Team Control detail, permanent Multi-Agent conversation
/// participation and promotion review. Team requires two or more members and
/// keeps responsibilities/contributions and coordination roles visible.
/// Participants is separate from Team and delegated runs; pausing/removing
/// affects future turns while retaining earlier authorship. Promotion preserves
/// the conversation, historical authorship and permission boundaries, exposes
/// shared context only and requires Temporary conversations to be saved locally.</summary>
public sealed record TeamMembersRequest(
    string TeamMembers);

public sealed record TeamMemberView(
    string Name,
    string Responsibility,
    string Contributions,
    string CoordinationRole,
    bool IsCoordinationRole);

public sealed record TeamDetailView(
    string Mode,
    string Icon,
    string IconLayout,
    string Description,
    string TeamMembersFieldLabel,
    string TeamMembers,
    bool TeamMembersFullWidthMultiline,
    bool TeamMembersBelowDescriptionAndEnablement,
    string SaveTeamLabel,
    bool SaveTeamBelowField,
    IReadOnlyList<TeamMemberView> Members,
    int MemberCount,
    string MemberCountBadge,
    bool MemberCountBadgeRounded,
    bool MemberCountBadgeFollowsForm,
    string ParticipantsButtonLabel,
    string ParticipantsButtonIcon,
    bool ParticipantsButtonNextToBadge,
    bool ControlsVisibleWhileSelected,
    bool ReadyTeam,
    bool CanSaveAsReadyTeam,
    bool ResponsibilitiesAndContributionsVisible,
    bool CoordinationRolesPermitted,
    string Message,
    DateTimeOffset At);

public sealed record ParticipantsOpenRequest(
    string ConversationId,
    string ConversationType = "Normal",
    bool SavedLocally = false);

public sealed record AddParticipantRequest(
    string ConversationId,
    string AgentIdentity,
    string RoleInConversation,
    string ModelOrAgentConfiguration,
    string SharedContext);

public sealed record ParticipantActionRequest(
    string ConversationId,
    string ParticipantId);

public sealed record SaveConversationLocallyRequest(
    string ConversationId);

public sealed record PromoteConversationRequest(
    string ConversationId);

public sealed record ParticipantView(
    string ParticipantId,
    string Identity,
    string Role,
    string ModelOrConfiguration,
    string SharedContext,
    string State,
    string StateBadge,
    bool NameLeftStateBadgeRight,
    bool RoleModelAndScopeBelow,
    IReadOnlyList<AssumptionActionView> Actions,
    bool ActionsBelowInformation,
    bool ActionsVisibleWithoutHover,
    bool EarlierAuthorshipRetained,
    DateTimeOffset At);

public sealed record PromotionProposalView(
    string ProposalId,
    string Identity,
    string Role,
    string SharedContext,
    bool NameRoleAndScopeVisible,
    bool PreparedForPromotionReview,
    DateTimeOffset At);

public sealed record PromotionHistoryView(
    string PromotionId,
    DateTimeOffset At,
    int PromotedParticipantCount,
    IReadOnlyList<string> PromotedIdentities,
    bool ExistingConversationPreserved,
    bool HistoricalAuthorshipPreserved,
    bool PermissionBoundariesPreserved,
    bool PrivateMemoryNotExposed,
    bool SharedScopeOnly);

public sealed record AddParticipantFormView(
    string AgentIdentityLabel,
    string RoleLabel,
    string ModelOrConfigurationLabel,
    string SharedContextLabel,
    string ActionLabel,
    string ActionIcon,
    bool FieldsStackAboveActionButton,
    bool ButtonReadsAddToPromotionReview,
    bool ControlsDependOnConversationStateNotHover,
    DateTimeOffset At);

public sealed record ParticipantsView(
    string ConversationId,
    string ConversationType,
    bool SavedLocally,
    bool IsMultiAgentChat,
    bool SeparateFromTeamControl,
    bool SeparateFromDelegatedChildRuns,
    string SidebarEntryLabel,
    string SidebarIcon,
    string SidebarPosition,
    bool BackToTaskVisibleWithoutHover,
    string BackToTaskLabel,
    string BackToTaskIcon,
    string BackToTaskPosition,
    bool WiderLeftColumn,
    bool ConversationAndParticipantCardsAboveAddParticipant,
    bool NarrowerRightColumn,
    string ConversationTypeCardLabel,
    string DelegatedWorkersCardLabel,
    string PromotionHistoryCardLabel,
    IReadOnlyList<string> RightColumnOrder,
    IReadOnlyList<ParticipantView> Participants,
    AddParticipantFormView AddParticipantForm,
    string PromotionButtonLabel,
    string PromotionButtonIcon,
    bool PromotionButtonEmphasised,
    bool PromotionButtonHasTwoPersonIcon,
    bool PromotionButtonVisibleWithoutHover,
    bool PromotionAvailable,
    string SaveLocallyFirstLabel,
    string SaveLocallyFirstIcon,
    bool SaveLocallyFirstVisible,
    bool SaveLocallyFirstOutlinedFloppyDiskIcon,
    IReadOnlyList<PromotionProposalView> PromotionProposals,
    IReadOnlyList<PromotionHistoryView> PromotionHistory,
    IReadOnlyList<string> HistoricalAuthors,
    string Message,
    DateTimeOffset At);

public interface IDevelopmentTeamService
{
    Task<TeamDetailView> OpenTeamDetailAsync(RequestContext ctx, CancellationToken ct = default);
    Task<TeamDetailView> SaveTeamAsync(TeamMembersRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ParticipantsView> OpenParticipantsAsync(ParticipantsOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ParticipantsView> AddParticipantAsync(AddParticipantRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ParticipantsView> PauseParticipantAsync(ParticipantActionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ParticipantsView> ResumeParticipantAsync(ParticipantActionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ParticipantsView> RemoveParticipantAsync(ParticipantActionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ParticipantsView> SaveLocallyAsync(SaveConversationLocallyRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ParticipantsView> PromoteToMultiAgentAsync(PromoteConversationRequest request, RequestContext ctx,
        CancellationToken ct = default);
}
