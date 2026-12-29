using Haven.Application;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository : IConversationCoordinationSource
{
    public ConversationRepository(ISqliteConnectionFactory factory, AssistantTeamStore teams) : this(factory)
    {
        if (!teams.Uses(factory)) throw new InvalidOperationException("Chat and Teams must use the same database.");
        Coordination = teams;
    }

    public IChatCoordinationStore? Coordination { get; }

    private static async Task DemandCurrentCollaborativeTurnAsync(SqliteConnection db, SqliteTransaction tx,
        AdmittedBranchInput input, Guid conversationId, Guid? branchId, CancellationToken token)
    {
        if (input.Coordination is not { } expected || expected.IsSingleModel || expected.Roster is null ||
            expected.Conversation.Id != conversationId || expected.BranchId != branchId || input.BranchId != branchId)
            throw new InvalidOperationException("The action does not belong to the current team conversation.");
        var current = await AssistantTeamStore.ReadCurrentAsync(db, tx, expected.Conversation, input.BranchId, token)
            .ConfigureAwait(false);
        expected.DemandSameRevision(current);
        var messages = await ReadBranchMessagesAsync(db, tx, conversationId, input.BranchId, true, token,
            input.Message.Id).ConfigureAwait(false);
        if (messages.Count != 1 || messages[0] != input.Message)
            throw new InvalidOperationException("The original team input was edited or deleted.");
        await using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT 1 FROM conversation_turns AS t
            WHERE t.id=$turn AND t.conversation_id=$chat AND t.branch_id=$branch AND t.user_message_id=$input
              AND t.assistant_message_id IS $primary
              AND NOT EXISTS (SELECT 1 FROM conversation_turns n WHERE n.branch_id=t.branch_id AND n.sequence>t.sequence);
            """;
        command.Parameters.AddWithValue("$turn", input.TurnId.ToString());
        command.Parameters.AddWithValue("$chat", conversationId.ToString());
        command.Parameters.AddWithValue("$branch", input.BranchId.ToString());
        command.Parameters.AddWithValue("$input", input.Message.Id.ToString());
        command.Parameters.AddWithValue("$primary", (object?)input.FirstReplyId?.ToString() ?? DBNull.Value);
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is null)
            throw new InvalidOperationException("A different turn is now active. Review the saved replies before continuing.");
    }
}

public sealed partial class UsageTrackingConversationRepository : IConversationCoordinationSource
{
    public IChatCoordinationStore? Coordination => inner.Coordination;
}
