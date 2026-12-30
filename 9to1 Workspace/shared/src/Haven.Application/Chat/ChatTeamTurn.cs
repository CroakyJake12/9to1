using Haven.Core;

namespace Haven.Application;

/// <summary>Live definition identity and restrictive preferences from the Assistant
/// owner. No instructions, grants or history are copied to a second team store.</summary>
public sealed record ChatParticipantProfile(string ParticipantId, string DenId, long Revision,
    string? ProviderId, string? ModelId, bool AllowCloud, bool AllowMesh, EffortLevel Effort,
    ConversationApprovalLevel Approval, TimeSpan? TimeLimit, long? CallLimit, long? StepLimit,
    long? TokenLimit, decimal? CostLimit, IReadOnlySet<Guid> SelectedIds);

public sealed record ChatTeamRoster(CollaborativeConversation Conversation,
    IReadOnlyDictionary<string, ChatParticipantProfile> Profiles,
    CapabilityOriginalCatalogueObservation? Capabilities);

public interface IChatTeamCatalogue
{
    Task<ChatTeamRoster> ResolveAsync(Conversation conversation, AssistantTeam roster, ChatActionMode actionMode, CancellationToken token);
}

/// <summary>The live hosted send, with the exact selected branch. The app, not
/// the caller, resolves all actual workers and models from current owners.</summary>
public sealed record ChatTeamTurn(ChatCoordinationSnapshot Coordination, IReadOnlyList<Guid> AttachmentIds,
    ChatActionMode ActionMode,
    IReadOnlyList<ModelDescriptor> EligibleModels,
    Func<ChatMessage, CancellationToken, Task>? InputAccepted, IProgress<ChatStreamEvent>? Progress,
    [property: System.Text.Json.Serialization.JsonIgnore] Action<Action> OriginalSource)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ConversationComposerOptions? ExpectedComposerOptions { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IChatQuestionSurface? QuestionSurface { get; init; }
}

/// <summary>A participant's own timer keeps running during model calls and
/// while other cards are visible. A delegated worker shares its lead's earlier
/// cutoff. Neither a newly issued card nor a clock change renews the budget.</summary>
internal sealed class TeamParticipantDeadline(TimeSpan duration, TeamParticipantDeadline? lead)
{
    private readonly long _started = TimeProvider.System.GetTimestamp();

    internal TimeSpan Remaining(TimeSpan maximum)
    {
        var left = duration - TimeProvider.System.GetElapsedTime(_started);
        if (left <= TimeSpan.Zero) return TimeSpan.Zero;
        var cap = left < maximum ? left : maximum;
        return lead?.Remaining(cap) ?? cap;
    }
}
