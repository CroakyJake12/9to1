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
            if (roster.ModelInstances.Count != 0)
            {
                var inventory = await GetModelInventoryAsync(token).ConfigureAwait(false);
                foreach (var instance in roster.ModelInstances)
                    if (inventory.Models.Count(model => instance.Matches(model.ProviderIdentity, model.Name) &&
                        model.Supports(ToolCapability.Text)) != 1)
                        throw new InvalidOperationException($"Review the model for {instance.Name}. Its route is unavailable or ambiguous.");
            }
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

    /// <summary>Creates a durable 0-message conversation and its root branch, preserves any
    /// unsent composer draft, re-reads the branch coordination baseline, and saves the initial
    /// roster through the existing <see cref="SaveCoordinationAsync"/> path. Validates host
    /// capability, roster invariants, current empty state, and host admission before creating
    /// any conversation row.</summary>
    public async Task<ChatCoordinationSnapshot> SaveInitialCoordinationAsync(AssistantTeam roster,
        NavigationReceipt? expected = null, Func<CancellationToken, Task>? admit = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(roster);
        _ = Coordination;
        var validated = roster.Validate();
        validated.DemandChatMembers();
        if (validated.ConversationId is not null)
            throw new ArgumentException("An unbound roster is required to start a new coordinated chat.", nameof(roster));
        NavigationReceipt targetExpected;
        lock (_gate)
        {
            targetExpected = expected ?? ObserveNavigation();
            if (_state.Conversation is not null)
                throw new InvalidOperationException("Save the roster on the already-open conversation.");
            if (_state.IsLoading || _composerCreation is not null)
                throw new InvalidOperationException("Wait for the current chat to finish opening.");
            if (_state.IsSafetyLocked)
                throw new InvalidOperationException("This chat is safety-locked.");
            if (expected is not null && ObserveNavigation() != expected)
                throw new InvalidOperationException("The Team chat changed before saving its roster.");
        }
        var created = await NavigateAsync(null, create: true, targetExpected, admit, token).ConfigureAwait(false);
        if (created?.ConversationId is not { } conversationId || created.BranchId is not { } branchId)
            throw new InvalidOperationException(State.Status.Tone == ChatSpaceStatusTone.Error
                ? State.Status.Message
                : "The new conversation branch did not open.");
        if (admit is not null) await admit(token).ConfigureAwait(false);
        var snapshot = await ReadCoordinationAsync(token).ConfigureAwait(false);
        if (snapshot.Conversation.Id != conversationId || snapshot.BranchId != branchId)
            throw new InvalidOperationException("The new conversation branch changed before saving its roster.");
        if (snapshot.Roster is not null || !snapshot.IsSingleModel)
            throw new InvalidOperationException("The new conversation already has a saved roster. Refresh it before continuing.");
        var bound = (validated with { ConversationId = snapshot.Conversation.Id, Revision = 0, CreatedAt = default }).Validate();
        return await SaveCoordinationAsync(snapshot, bound, token).ConfigureAwait(false);
    }

    /// <summary>Saves the outgoing conversation draft and resets the hosted view to an empty,
    /// unpersisted composer without creating a new conversation row.</summary>
    public async Task<NavigationOutcome> ClearToEmptyHostedAsync(NavigationReceipt expected,
        Func<CancellationToken, Task> admit, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(admit);
        try
        {
            var receipt = await NavigateAsync(null, create: false, expected, admit, token).ConfigureAwait(false);
            return receipt is null ? new(null, State.Status.Message) : new(receipt, null);
        }
        catch (InvalidOperationException refusal) { return new(null, refusal.Message); }
    }
}
