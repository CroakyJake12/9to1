using Haven.Core;

namespace Haven.Application;

/// <summary>The current conversation owns one roster. Changes must name the branch
/// the user is actually viewing. Single Model keeps the roster for a later return.</summary>
public sealed record ChatCoordinationSnapshot(
    Conversation Conversation, Guid BranchId, AssistantTeam? Roster, bool IsSingleModel)
{
    public IReadOnlyList<ChatAssignmentObservation> Assignments { get; init; } = [];

    public void DemandSameRevision(ChatCoordinationSnapshot current)
    {
        ConversationPresentationReader.DemandSameScope(Conversation, current.Conversation);
        if (BranchId == Guid.Empty || BranchId != current.BranchId || IsSingleModel != current.IsSingleModel ||
            Roster?.TeamId != current.Roster?.TeamId || Roster?.Revision != current.Roster?.Revision ||
            Roster?.ConversationId != current.Roster?.ConversationId ||
            Roster is { } saved && current.Roster is { } observed &&
            (!saved.ParticipantIds.SequenceEqual(observed.ParticipantIds, StringComparer.Ordinal) ||
             !saved.ModelInstances.SequenceEqual(observed.ModelInstances)))
            throw new InvalidOperationException("This branch or roster changed. Reopen the roster before continuing.");
    }

    public AssistantTeam DemandRoster(CollaborativeConversation collaboration)
    {
        if (IsSingleModel || Roster is not { } team || team.ConversationId != Conversation.Id ||
            !string.Equals(collaboration.ConversationId, Conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
            team.CoordinationMode != collaboration.CoordinationMode ||
            team.LeaderParticipantId != collaboration.LeaderParticipantId ||
            team.MaximumRounds != collaboration.MaximumRounds ||
            team.AssistantAssistantVisibility != collaboration.AssistantAssistantVisibility ||
            !team.ParticipantIds.SequenceEqual(collaboration.Participants.Select(person => person.ParticipantId), StringComparer.Ordinal))
            throw new InvalidOperationException("Choose and save the participants and mode on this branch before sending.");
        team.DemandChatMembers();
        return team;
    }
}

public interface IChatCoordinationStore
{
    Task<ChatCoordinationSnapshot> ReadCoordinationAsync(Conversation conversation, Guid branchId, CancellationToken token);
    /// <summary>Compare and exchange the roster and mode together. A null selection
    /// returns to Single Model without deleting the saved team.</summary>
    Task<ChatCoordinationSnapshot> SaveCoordinationAsync(ChatCoordinationSnapshot expected,
        AssistantTeam? roster, CancellationToken token);
}

/// <summary>The same repository that admits Chat input exposes its coordination
/// owner. Old hosts without one cannot silently default to catalogue-wide sends.</summary>
public interface IConversationCoordinationSource
{
    IChatCoordinationStore? Coordination { get; }
}
