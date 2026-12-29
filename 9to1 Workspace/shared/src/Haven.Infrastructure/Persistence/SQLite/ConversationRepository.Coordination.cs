using Haven.Application;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository : IConversationCoordinationSource
{
    public ConversationRepository(ISqliteConnectionFactory factory, AssistantTeamStore teams) : this(factory)
    {
        if (!teams.Uses(factory)) throw new InvalidOperationException("Chat and Teams must use the same database.");
        Coordination = teams;
    }

    public IChatCoordinationStore? Coordination { get; }
}

public sealed partial class UsageTrackingConversationRepository : IConversationCoordinationSource
{
    public IChatCoordinationStore? Coordination => inner.Coordination;
}
