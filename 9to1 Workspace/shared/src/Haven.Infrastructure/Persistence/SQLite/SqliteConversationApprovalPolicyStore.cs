using Haven.Application;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

/// <summary>Revisioned conversation policy, independent of source grants and chat messages.
/// The old 0/1/2 values are translated exactly once, under the SQLite writer lock.</summary>
public sealed class SqliteConversationApprovalPolicyStore(ISqliteConnectionFactory factory) : IConversationApprovalPolicyStore, IDulcheGrantStore
{
    private static void Validate(Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("A conversation identity is required.", nameof(id));
    }

    // A profile can be opened by more than one process. Check the schema *after*
    // taking the write lock and never publish an intermediate table or an empty copy.
    private static async Task EnsureAsync(SqliteConnection connection, CancellationToken token)
    {
        static async Task<string?> SchemaAsync(SqliteConnection db, SqliteTransaction? transaction, CancellationToken ct)
        {
            await using var check = db.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name='conversation_approval_policy'";
            var sql = await check.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
            return sql is null ? null : string.Concat(sql.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        }
        const string current = "CHECK(LEVELIN(0,1,2,3,4,5))";
        if ((await SchemaAsync(connection, null, token).ConfigureAwait(false))?.Contains(current, StringComparison.Ordinal) == true)
            return;
        await using var tx = connection.BeginTransaction(deferred: false);
        var schema = await SchemaAsync(connection, tx, token).ConfigureAwait(false);
        if (schema?.Contains(current, StringComparison.Ordinal) == true) return;
        if (schema is not null && !schema.Contains("CHECK(LEVELIN(0,1,2))", StringComparison.Ordinal))
            throw new InvalidDataException("Unrecognised conversation permission schema. No permissions were changed.");

        await using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            CREATE TABLE conversation_approval_policy_next (
                conversation_id TEXT PRIMARY KEY NOT NULL,
                level INTEGER NOT NULL CHECK(level IN (0,1,2,3,4,5)),
                revision INTEGER NOT NULL CHECK(revision > 0)
            ) WITHOUT ROWID;
            """;
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        if (schema is not null)
        {
            command.CommandText = """
                INSERT INTO conversation_approval_policy_next (conversation_id,level,revision)
                SELECT conversation_id, CASE level WHEN 0 THEN 1 WHEN 1 THEN 2 WHEN 2 THEN 4 END, revision
                FROM conversation_approval_policy;
                DROP TABLE conversation_approval_policy;
                """;
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        command.CommandText = "ALTER TABLE conversation_approval_policy_next RENAME TO conversation_approval_policy";
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        await tx.CommitAsync(token).ConfigureAwait(false);
    }

    private static async Task EnsureGrantsAsync(SqliteConnection db, CancellationToken token)
    {
        await using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS dulche_tool_grants (
                scope TEXT NOT NULL, operation TEXT NOT NULL, tool TEXT NOT NULL, granted_at TEXT NOT NULL,
                PRIMARY KEY (scope, operation)
            ) WITHOUT ROWID;
            """;
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    public async Task<bool> ContainsAsync(string scope, string operation, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token).ConfigureAwait(false);
        await EnsureGrantsAsync(db, token).ConfigureAwait(false);
        await using var check = db.CreateCommand();
        check.CommandText = "SELECT 1 FROM dulche_tool_grants WHERE scope IN ('profile',$scope) AND operation=$op LIMIT 1";
        check.Parameters.AddWithValue("$scope", scope);
        check.Parameters.AddWithValue("$op", operation);
        return await check.ExecuteScalarAsync(token).ConfigureAwait(false) is not null;
    }

    public async Task RememberAsync(string scope, string operation, string tool, ConversationApprovalSnapshot expected, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token).ConfigureAwait(false);
        await EnsureGrantsAsync(db, token).ConfigureAwait(false);
        await using var write = db.CreateCommand();
        // Refuse a stale grant even if a different window changed the policy
        // between finishing the approved call and storing the decision.
        write.CommandText = """
            INSERT INTO dulche_tool_grants(scope,operation,tool,granted_at)
            SELECT $scope,$op,$tool,$now WHERE
              COALESCE((SELECT revision FROM conversation_approval_policy WHERE conversation_id=$id),0)=$revision
            ON CONFLICT(scope,operation) DO UPDATE SET granted_at=excluded.granted_at;
            """;
        write.Parameters.AddWithValue("$id", expected.ConversationId.ToString("D"));
        write.Parameters.AddWithValue("$revision", expected.Revision);
        write.Parameters.AddWithValue("$scope", scope);
        write.Parameters.AddWithValue("$op", operation);
        write.Parameters.AddWithValue("$tool", tool);
        write.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        if (await write.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("The permission changed. The future grant was not saved.");
    }

    public async Task RevokeAsync(Guid conversation, bool profile, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token).ConfigureAwait(false);
        await EnsureGrantsAsync(db, token).ConfigureAwait(false);
        await using var revoke = db.CreateCommand();
        revoke.CommandText = profile ? "DELETE FROM dulche_tool_grants WHERE scope='profile'" :
            "DELETE FROM dulche_tool_grants WHERE scope LIKE $prefix";
        if (!profile) revoke.Parameters.AddWithValue("$prefix", conversation.ToString("N") + "/%");
        await revoke.ExecuteNonQueryAsync(token).ConfigureAwait(false);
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
            return new(conversationId, ConversationApprovalPolicyService.DefaultLevel, 0);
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
