using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

/// <summary>The host resolves enabled canonical participants. Chat never maps a
/// Specialist, label or an arbitrary model name into a worker identity.</summary>
public interface IChatSpaceRosterSource
{
    Task<CollaborativeConversation> ResolveRosterAsync(Conversation conversation, AssistantTeam roster, CancellationToken token);
}

/// <summary>Legacy general chats have no Space ID. The Assistant owner alone
/// can tell which of them are the backing stores of a personal assistant.</summary>
public interface IChatReservedConversationSource
{
    Task<IReadOnlySet<Guid>> ReadReservedChatIdsAsync(CancellationToken token);
}

public sealed partial class HavenChatSpaceBackend : IChatCoordinationStore
{
    private IChatCoordinationStore Coordination => (conversations as IConversationCoordinationSource)?.Coordination
        ?? throw new InvalidOperationException("This host cannot save a shared roster.");

    public async Task<ChatCoordinationSnapshot> ReadCoordinationAsync(Conversation conversation, Guid branchId, CancellationToken token)
    {
        var current = await RequireConversationAsync(conversation.Id, token).ConfigureAwait(false);
        ConversationPresentationReader.DemandSameScope(conversation, current);
        var snapshot = await Coordination.ReadCoordinationAsync(current, branchId, token).ConfigureAwait(false);
        await RequireActiveSpaceAsync(token).ConfigureAwait(false);
        return snapshot;
    }

    public async Task<ChatCoordinationSnapshot> SaveCoordinationAsync(ChatCoordinationSnapshot expected,
        AssistantTeam? roster, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var current = await ReadCoordinationAsync(expected.Conversation, expected.BranchId, token).ConfigureAwait(false);
        expected.DemandSameRevision(current);
        if (roster is not null)
        {
            if (turns is not IChatSpaceRosterSource participants)
                throw new InvalidOperationException("The canonical Assistants catalogue is unavailable.");
            roster = roster.Validate();
            var verified = await participants.ResolveRosterAsync(current.Conversation, roster, token).ConfigureAwait(false);
            (current with { Roster = roster, IsSingleModel = false }).DemandRoster(verified);
        }
        await EnsureMayActAsync(current.Conversation.Id, "chat.team-save", token).ConfigureAwait(false);
        return await Coordination.SaveCoordinationAsync(current, roster, token).ConfigureAwait(false);
    }
}

public sealed partial class ChatSpaceController
{
    private IChatCoordinationStore Coordination => _backend as IChatCoordinationStore
        ?? throw new InvalidOperationException("Shared team settings are unavailable on this host.");

    public async Task<ChatCoordinationSnapshot> ReadCoordinationAsync(CancellationToken token = default)
    {
        var view = CurrentView();
        Conversation conversation;
        lock (_gate)
        {
            if (!Matches(view) || _state.IsLoading || view.ConversationId is not { } id ||
                !_conversations.TryGetValue(id, out var opened))
                throw new InvalidOperationException("Open a saved chat to select a roster.");
            conversation = opened;
        }
        var result = await Coordination.ReadCoordinationAsync(conversation,
            view.BranchId ?? throw new InvalidOperationException("Wait for the current branch to open."), token).ConfigureAwait(false);
        lock (_gate)
            if (!Matches(view)) throw new InvalidOperationException("The open branch changed while loading the roster.");
        return result;
    }

    public async Task<ChatCoordinationSnapshot> SaveCoordinationAsync(ChatCoordinationSnapshot expected,
        AssistantTeam? roster, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var view = CurrentView();
        if (expected.Conversation.Id != view.ConversationId || expected.BranchId != view.BranchId || !TryBeginMutation(view))
            throw new InvalidOperationException("Wait for the current chat to finish or refresh its roster.");
        try
        {
            token.ThrowIfCancellationRequested();
            return await Coordination.SaveCoordinationAsync(expected, roster, token).ConfigureAwait(false);
        }
        finally { EndMutation(view); }
    }
}
