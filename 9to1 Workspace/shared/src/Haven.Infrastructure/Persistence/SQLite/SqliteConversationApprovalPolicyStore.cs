using Haven.Application;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

/// <summary>Revisioned conversation policy, independent of source grants and chat messages.
/// Missing legacy rows mean Ask. A choice does not create or rewrite conversation history.</summary>
public sealed class SqliteConversationApprovalPolicyStore(ISqliteConnectionFactory factory) : IConversationApprovalPolicyStore
{
    private static void Validate(Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("A conversation identity is required.", nameof(id));
    }

    private static async Task EnsureAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS conversation_approval_policy (
                conversation_id TEXT PRIMARY KEY NOT NULL,
                level INTEGER NOT NULL CHECK(level IN (0,1,2)),
                revision INTEGER NOT NULL CHECK(revision > 0)
            ) WITHOUT ROWID;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ConversationApprovalSnapshot> ReadAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        Validate(conversationId);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await EnsureAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT level,revision FROM conversation_approval_policy WHERE conversation_id=$id;";
        command.Parameters.AddWithValue("$id", conversationId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return new(conversationId, ConversationApprovalLevel.AskForApproval, 0);
        var level = (ConversationApprovalLevel)reader.GetInt32(0);
        var revision = reader.GetInt64(1);
        if (!Enum.IsDefined(level) || revision < 1)
            throw new InvalidOperationException("The persisted conversation approval policy is invalid.");
        return new(conversationId, level, revision);
    }

    public async Task<ConversationApprovalSnapshot> CompareExchangeAsync(Guid conversationId, long expectedRevision,
        ConversationApprovalLevel level, CancellationToken cancellationToken)
    {
        Validate(conversationId);
        if (!Enum.IsDefined(level) || expectedRevision < 0 || expectedRevision == long.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(expectedRevision), "A valid policy and bounded original revision are required.");
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await EnsureAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = expectedRevision == 0
            ? """
              INSERT INTO conversation_approval_policy(conversation_id,level,revision)
              VALUES($id,$level,$next) ON CONFLICT(conversation_id) DO NOTHING;
              """
            : """
              UPDATE conversation_approval_policy SET level=$level,revision=$next
              WHERE conversation_id=$id AND revision=$expected;
              """;
        command.Parameters.AddWithValue("$id", conversationId.ToString("D"));
        command.Parameters.AddWithValue("$level", (int)level);
        command.Parameters.AddWithValue("$next", expectedRevision + 1);
        if (expectedRevision != 0) command.Parameters.AddWithValue("$expected", expectedRevision);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("The conversation approval policy changed in another session. Refresh before saving.");
        return new(conversationId, level, expectedRevision + 1);
    }
}
