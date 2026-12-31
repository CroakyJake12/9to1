namespace Haven.Application;

/// <summary>Canonical Assistants are always resolved by identity at send
/// time. Model instances belong only to a bound conversation. Their IDs
/// share the same ordered roster and designated-leader validation.</summary>
public sealed record AssistantTeam(
    Guid TeamId,
    string Name,
    IReadOnlyList<string> ParticipantIds,
    Guid? ConversationId = null,
    CollaborativeCoordinationMode CoordinationMode = CollaborativeCoordinationMode.Automatic,
    string? LeaderParticipantId = null,
    AssistantAssistantChatVisibility AssistantAssistantVisibility = AssistantAssistantChatVisibility.Relevant,
    int MaximumRounds = 8,
    long Revision = 0,
    DateTimeOffset CreatedAt = default,
    DateTimeOffset UpdatedAt = default)
{
    /// <summary>A legacy chat reference no longer resolves. Only an explicit
    /// save can link this roster or confirm it for reuse.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsLinkReview { get; init; }

    // Only the revisioned Chat store persists these. Never include them
    // in a portable, reusable team or legacy Assistant export.
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ChatModelInstance> ModelInstances { get; init; } = [];

    // Older conversations and reusable Assistant drafts may contain one member.
    // Keep them readable, but never present or admit them as collaborative work.
    public const int MinimumChatMembers = 2;

    public void DemandChatMembers()
    {
        if (ParticipantIds.Count < MinimumChatMembers)
            throw new InvalidOperationException(CoordinationMode == CollaborativeCoordinationMode.DesignatedLeader
                ? "A swarm needs a coordinator and at least one worker."
                : "Add at least two members to start a team.");
    }

    /// <summary>Creates a validated, normalized team. Revision and timestamps are assigned by
    /// the store on save; until then they remain 0/default.</summary>
    public static AssistantTeam Create(string name, IEnumerable<string> participantIds,
        Guid? conversationId = null,
        CollaborativeCoordinationMode coordinationMode = CollaborativeCoordinationMode.Automatic,
        string? leaderParticipantId = null,
        AssistantAssistantChatVisibility assistantAssistantVisibility = AssistantAssistantChatVisibility.Relevant,
        int maximumRounds = 8, Guid? teamId = null, IEnumerable<ChatModelInstance>? modelInstances = null)
        => new AssistantTeam(teamId ?? Guid.NewGuid(), name, participantIds?.ToArray() ?? [],
               conversationId, coordinationMode, leaderParticipantId,
               assistantAssistantVisibility, maximumRounds)
               { ModelInstances = modelInstances?.ToArray() ?? [] }.Validate();

    /// <summary>Returns a normalized copy (trimmed name/identities; leader cleared in automatic
    /// mode) or throws <see cref="ArgumentException"/> when the team cannot define a roster.</summary>
    public AssistantTeam Validate()
    {
        if (TeamId == Guid.Empty)
            throw new ArgumentException("A persistent team identity is required.", nameof(TeamId));
        var trimmedName = Name?.Trim() ?? "";
        if (trimmedName.Length == 0 || trimmedName.Length > 120)
            throw new ArgumentException("Team name is required and must be at most 120 characters.", nameof(Name));
        if (ConversationId == Guid.Empty)
            throw new ArgumentException("A bound conversation identity cannot be empty; leave it unbound instead.", nameof(ConversationId));
        if (ParticipantIds is null || ParticipantIds.Count == 0)
            throw new ArgumentException("A team needs at least one participant.", nameof(ParticipantIds));
        var participants = ParticipantIds.Select(id => id?.Trim() ?? "").ToArray();
        if (participants.Any(id => id.Length == 0 || id.Length > 512))
            throw new ArgumentException("Participant identities must be non-blank and at most 512 characters.", nameof(ParticipantIds));
        if (participants.Distinct(StringComparer.Ordinal).Count() != participants.Length)
            throw new ArgumentException("Participant identities must be distinct.", nameof(ParticipantIds));
        var models = ModelInstances?.ToArray() ?? throw new ArgumentException("The chat model list is missing.");
        if (models.Length > ChatModelInstance.MaximumCount || models.Any(instance => instance is null))
            throw new ArgumentException($"Choose up to {ChatModelInstance.MaximumCount} chat models.");
        foreach (var model in models) model.Validate();
        if (!participants.Where(ChatModelInstance.IsInstance).SequenceEqual(models.Select(m => m.ParticipantId), StringComparer.Ordinal) ||
            models.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != models.Length)
            throw new ArgumentException("Every chat model needs one distinct name and a matching roster entry.");
        if (MaximumRounds is < 1 or > 256)
            throw new ArgumentException("Maximum rounds must be between 1 and 256.", nameof(MaximumRounds));
        string? leader = null;
        if (CoordinationMode == CollaborativeCoordinationMode.DesignatedLeader)
        {
            leader = LeaderParticipantId?.Trim();
            if (string.IsNullOrWhiteSpace(leader) || !participants.Contains(leader, StringComparer.Ordinal))
                throw new ArgumentException("Designated-leader mode requires the leader to be a team participant.", nameof(LeaderParticipantId));
        }
        return this with
        {
            Name = trimmedName,
            ParticipantIds = Array.AsReadOnly(participants),
            ModelInstances = Array.AsReadOnly(models),
            LeaderParticipantId = leader,
        };
    }
}

/// <summary>Durable store for persistent Assistant Teams. Implementations persist atomically
/// enough that a saved team survives restart and reopens identical (revisions/timestamps are
/// assigned here, never by callers). At most one team may be bound to a conversation.</summary>
public interface IAssistantTeamStore
{
    Task<IReadOnlyList<AssistantTeam>> ListAsync(CancellationToken cancellationToken = default);
    Task<AssistantTeam?> GetAsync(Guid teamId, CancellationToken cancellationToken = default);
    Task<AssistantTeam?> FindByConversationAsync(Guid conversationId, CancellationToken cancellationToken = default);
    /// <summary>Validates and upserts the team, assigning the next revision and UpdatedAt.
    /// Throws when another team is already bound to the same conversation.</summary>
    Task<AssistantTeam> SaveAsync(AssistantTeam team, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid teamId, CancellationToken cancellationToken = default);
    Task<bool> DeleteIfCurrentAsync(Guid teamId, long expectedRevision, CancellationToken token = default) =>
        Task.FromException<bool>(new NotSupportedException("Refresh teams from a revision-aware store before deleting."));
}
