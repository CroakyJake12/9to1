using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository
{
    private sealed partial class BranchInvocation : IChatToolJournal
    {
        public async Task RecordAsync(ChatMessage input, Guid operation, Guid reply, string? callId,
            string name, ToolActivity activity, bool userVisible, CancellationToken token)
        {
            await _operations.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                if (_input is not { } accepted || !ReferenceEquals(accepted.Message, input) ||
                    input.Role != MessageRole.User || input.ConversationId != ConversationId ||
                    operation == Guid.Empty || reply == Guid.Empty || activity.Id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(name) || name.Length > 512 || callId is { Length: > 512 })
                    throw new InvalidOperationException("A completed call must belong to the admitted input.");
                DemandFirstReadback(accepted);
                await using var db = await owner.BranchInvocationFactory.OpenAsync(token).ConfigureAwait(false);
                await using var tx = db.BeginTransaction(deferred: false);
                await using var write = db.CreateCommand();
                write.Transaction = tx;
                write.CommandText = """
                    CREATE TABLE IF NOT EXISTS chat_tool_boundaries (
                        activity_id TEXT PRIMARY KEY NOT NULL,
                        conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
                        branch_id TEXT NOT NULL REFERENCES conversation_branches(id) ON DELETE CASCADE,
                        turn_id TEXT NOT NULL REFERENCES conversation_turns(id) ON DELETE CASCADE,
                        input_id TEXT NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
                        reply_id TEXT NOT NULL, operation_id TEXT NOT NULL, call_id TEXT,
                        name TEXT NOT NULL, observed_at TEXT NOT NULL, result_json TEXT NOT NULL,
                        user_visible INTEGER NOT NULL CHECK(user_visible IN (0,1))
                    );
                    CREATE INDEX IF NOT EXISTS ix_chat_tool_boundaries_branch
                        ON chat_tool_boundaries(conversation_id,branch_id,turn_id);
                    """;
                await write.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                write.CommandText = """
                    INSERT INTO chat_tool_boundaries
                        (activity_id,conversation_id,branch_id,turn_id,input_id,reply_id,operation_id,call_id,name,observed_at,result_json,user_visible)
                    SELECT $activity,$chat,$branch,$turn,$input,$reply,$operation,$call,$name,$now,$result,$visible
                    FROM conversation_turns t
                    JOIN conversations c ON t.conversation_id=c.id AND c.is_temporary=0
                    WHERE t.id=$turn AND t.branch_id=$branch AND t.user_message_id=$input AND c.id=$chat;
                    """;
                write.Parameters.AddWithValue("$activity", activity.Id.ToString("D"));
                write.Parameters.AddWithValue("$chat", ConversationId.ToString("D"));
                write.Parameters.AddWithValue("$branch", accepted.BranchId.ToString("D"));
                write.Parameters.AddWithValue("$turn", accepted.TurnId.ToString("D"));
                write.Parameters.AddWithValue("$input", input.Id.ToString("D"));
                write.Parameters.AddWithValue("$reply", reply.ToString("D"));
                write.Parameters.AddWithValue("$operation", operation.ToString("D"));
                write.Parameters.AddWithValue("$call", (object?)callId ?? DBNull.Value);
                write.Parameters.AddWithValue("$name", name);
                write.Parameters.AddWithValue("$now", activity.Timestamp.ToString("O"));
                write.Parameters.AddWithValue("$visible", userVisible ? 1 : 0);
                write.Parameters.AddWithValue("$result", JsonSerializer.Serialize(activity));
                if (await write.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("The original tool result could not be recorded. Review the action before retrying.");
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
            finally { _operations.Release(); }
        }
    }

    // Apply unmatched receipts to the visible user row only. This never creates a
    // synthetic assistant answer, rewrites user input, or injects log data into prompts.
    private static async Task<IReadOnlyList<ChatMessage>> WithOutstandingToolsAsync(SqliteConnection db,
        SqliteTransaction tx, Guid conversation, Guid branch, IReadOnlyList<ChatMessage> messages, CancellationToken token)
    {
        if (messages.Count == 0) return messages;
        await using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='chat_tool_boundaries'";
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is null) return messages;
        command.CommandText = """
            SELECT b.input_id,b.result_json FROM chat_tool_boundaries b
            JOIN conversation_turns t ON t.id=b.turn_id AND t.branch_id=b.branch_id AND t.user_message_id=b.input_id
            WHERE b.conversation_id=$chat AND b.branch_id=$branch AND b.user_visible=1
              AND NOT EXISTS(SELECT 1 FROM messages m WHERE m.id=b.reply_id AND m.conversation_id=b.conversation_id)
            ORDER BY b.rowid;
            """;
        command.Parameters.AddWithValue("$chat", conversation.ToString("D"));
        command.Parameters.AddWithValue("$branch", branch.ToString("D"));
        var rows = messages.ToArray();
        var inputs = rows.Select((message, index) => (message, index)).Where(x => x.message.Role == MessageRole.User)
            .ToDictionary(x => x.message.Id, x => x.index);
        await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            if (!Guid.TryParse(reader.GetString(0), out var id) || !inputs.TryGetValue(id, out var index)) continue;
            try
            {
                if (JsonSerializer.Deserialize<ToolActivity>(reader.GetString(1)) is { } item)
                    rows[index] = ChatTranscriptMetadata.AppendToolActivity(rows[index], item with
                        { Detail = "Recorded before the reply finished. " + item.Detail });
            }
            catch (JsonException) { /* Malformed optional metadata must not hide the original transcript. */ }
        }
        return rows;
    }
}

public sealed partial class UsageTrackingConversationRepository
{
    private sealed partial class TrackedBranchInvocation : IChatToolJournal
    {
        public Task RecordAsync(ChatMessage input, Guid operation, Guid reply, string? callId,
            string name, ToolActivity activity, bool userVisible, CancellationToken token) => WithinLifetimeAsync(async () =>
        {
            if (original is not IChatToolJournal journal)
                throw new InvalidOperationException("The active branch has no tool journal.");
            await journal.RecordAsync(input, operation, reply, callId, name, activity, userVisible, token).ConfigureAwait(false);
            return true;
        }, token);
    }
}
