using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository
{
    /// <summary>Create a new general Chat and its entire visible transcript in one transaction.
    /// The local owner issues branch, message and turn identities. No external ID is upserted.</summary>
    public async Task<bool> TryCreateMeshTextCopyAsync(Guid id, string title,
        IReadOnlyList<(MessageRole Role, string Text)> lines, Func<CancellationToken, Task> checkActor,
        CancellationToken token)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(title) || lines.Count is 0 or > 256 ||
            lines.Any(line => line.Role is not (MessageRole.User or MessageRole.Assistant) ||
                string.IsNullOrWhiteSpace(line.Text))) return false;
        await checkActor(token).ConfigureAwait(false);
        await ConversationProductionSchema.EnsureAsync(factory, token).ConfigureAwait(false);
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation(id, HavenMode.Chat, ConversationKind.Chat, title,
            null, null, false, false, now, now, SpaceId: SpaceRegistry.ChatSpaceId);
        if (!await InsertConversationIfMissingAsync(connection, transaction, conversation, token).ConfigureAwait(false))
            return false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var message = new ChatMessage(Guid.NewGuid(), id, line.Role, line.Text,
                line.Role == MessageRole.Assistant ? "Shared assistant" : null, null, null, now.AddTicks(i));
            await AddMessageWithinTransactionAsync(connection, transaction, message, null, false, token,
                createOnly: true).ConfigureAwait(false);
        }
        await checkActor(token).ConfigureAwait(false);
        await transaction.CommitAsync(token).ConfigureAwait(false);
        return true;
    }
}
