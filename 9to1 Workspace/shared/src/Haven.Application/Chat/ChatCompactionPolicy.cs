using Haven.Core;

namespace Haven.Application;

public enum ChatCompactionStrategy { Cumulative, Summary, Disabled }

/// <summary>One immutable policy for an admitted response, including all
/// participants, tool continuations and reviews. Never a saved draft strategy.</summary>
public sealed record ChatCompactionPolicy(ChatCompactionStrategy Strategy, string? Revision)
{
    public static ChatCompactionPolicy Default { get; } = new(ChatCompactionStrategy.Cumulative, null);
}

public interface IChatCompactionPolicyReader
{
    Task<ChatCompactionPolicy> ReadForResponseAsync(Conversation conversation, string? expectedProfile,
        CancellationToken token);
}

public sealed partial class ChatSessionService
{
    private IChatCompactionPolicyReader? _compactionPolicy;

    public void BindCompactionPolicy(IChatCompactionPolicyReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var prior = Interlocked.CompareExchange(ref _compactionPolicy, reader, null);
        if (prior is not null && !ReferenceEquals(prior, reader))
            throw new InvalidOperationException("The active context policy owner cannot be replaced.");
    }

    public Task<ChatCompactionPolicy> ReadCompactionPolicyAsync(Conversation chat, string? expectedProfile,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return _compactionPolicy is { } reader && chat.SpaceId == SpaceRegistry.ChatSpaceId &&
            chat is { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false, IsArchived: false }
            ? reader.ReadForResponseAsync(chat, expectedProfile, token)
            : Task.FromResult(ChatCompactionPolicy.Default);
    }
}
