using System.Text;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>Canonical Chat/Spaces integration for <see cref="CollaborativeConversation"/>
/// (Multi-Agent Chat and persistent Assistant Teams). The coordinator owns routing, scope and
/// visibility; this service owns execution through the SAME ollama client and conversation
/// repository as ordinary chat, persisting every committed message in turn order with its
/// immutable participant attribution. Each participant's model request is built only from its
/// eligible shared context plus its own private notes — directed messages for other
/// participants and other participants' private notes never enter it. Participant sends are
/// serialised through one gate because this service instance carries single-execution state,
/// even though the coordinator dispatches recipients in parallel.
///
/// Known boundary: collaborative turns are text turns (the coordinator's executor contract
/// returns replies, not tool calls). Tool-loop execution for participants remains future work
/// on the canonical agentic-task path; tool permissions here are intersected and reported via
/// <see cref="CollaborativeRunRequest.EffectiveToolPermissions"/> but not executed.</summary>
public sealed partial class ChatSessionService
{
    /// <summary>Runs one collaborative user turn in a canonical conversation and persists every
    /// committed message (user message first, then each attributed reply) through the same
    /// repository ordinary chat uses.</summary>
    public async Task<CollaborativeTurnOutcome> SendCollaborativeAsync(
        Conversation conversation,
        CollaborativeConversation collaboration,
        string prompt,
        ModelDescriptor model,
        EffortLevel effort,
        IReadOnlySet<string>? conversationToolGrant = null,
        IEnumerable<string>? directedParticipantIds = null,
        bool directedToAllAgents = true,
        GenerationOptions? generationOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(collaboration);
        ArgumentNullException.ThrowIfNull(model);
        if (!string.Equals(collaboration.ConversationId, conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Collaborative conversation '{collaboration.ConversationId}' does not name canonical conversation '{conversation.Id:D}'; refusing to persist a turn across conversations.");
        await safety.EnsureMayActAsync(conversation.Id, "chat.collaborative-send", cancellationToken).ConfigureAwait(false);
        var sendGate = new SemaphoreSlim(1, 1);
        try
        {
            return await collaboration.RunTurnAsync(
                prompt,
                async (request, token) =>
                {
                    await sendGate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        var participant = collaboration.Participants.Single(
                            item => item.ParticipantId == request.ParticipantId);
                        var system = new StringBuilder(participant.Instructions);
                        if (request.PrivateNotes.Count > 0)
                            system.Append("\nYour private notes (only you can see these):\n")
                                  .AppendJoin("\n", request.PrivateNotes);
                        var messages = request.EligibleContext.Select(message =>
                        {
                            var authorName = message.AuthorParticipantId == CollaborativeConversation.UserAuthorId
                                ? "User"
                                : collaboration.Participants.FirstOrDefault(item => item.ParticipantId == message.AuthorParticipantId)?.DisplayName ?? message.AuthorParticipantId;
                            var content = message.AuthorParticipantId == request.ParticipantId
                                ? message.Content
                                : $"{authorName}: {message.Content}";
                            return new OllamaMessage(message.AuthorParticipantId == CollaborativeConversation.UserAuthorId ? "user" : "assistant", content);
                        }).ToArray();
                        var ollamaRequest = new OllamaChatRequest(model.Name, messages, effort,
                            system.ToString(), EnableTools: false, Options: generationOptions);
                        var reply = new StringBuilder();
                        await foreach (var chunk in ollama.StreamChatAsync(ollamaRequest, token).ConfigureAwait(false))
                            reply.Append(chunk);
                        var text = reply.ToString().Trim();
                        return text.Length == 0 ? null : new CollaborativeReply(text);
                    }
                    finally { sendGate.Release(); }
                },
                conversationToolGrant,
                directedParticipantIds,
                directedToAllAgents,
                cancellationToken: cancellationToken,
                onMessageCommitted: async (message, token) =>
                {
                    var author = collaboration.Participants.FirstOrDefault(
                        item => item.ParticipantId == message.AuthorParticipantId);
                    var isUser = message.AuthorParticipantId == CollaborativeConversation.UserAuthorId;
                    var metadata = JsonSerializer.Serialize(new
                    {
                        collaborativeConversationId = message.ConversationId,
                        authorParticipantId = message.AuthorParticipantId,
                        kind = message.Kind.ToString(),
                        directedParticipantIds = message.DirectedParticipantIds,
                        directedToAllAgents = message.DirectedToAllAgents,
                        relevant = message.Relevant,
                        sequence = message.Sequence,
                        taskId = message.TaskId,
                    });
                    await conversations.AddMessageAsync(new ChatMessage(
                        Guid.NewGuid(), conversation.Id,
                        isUser ? MessageRole.User : MessageRole.Assistant,
                        message.Content, isUser ? null : author?.DisplayName ?? message.AuthorParticipantId,
                        isUser ? null : model.Name, metadata, DateTimeOffset.UtcNow), token).ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        finally { sendGate.Dispose(); }
    }
}
