using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

/// <summary>Single roster and coordination owner, on the same SQLite database
/// as conversation branches. The old JSON file is read once and never modified.</summary>
public sealed class AssistantTeamStore(IAppPaths paths, ISqliteConnectionFactory factory)
    : IAssistantTeamStore, IChatCoordinationStore
{
    public AssistantTeamStore(IAppPaths paths) : this(paths, new SqliteDatabase(paths)) { }
    internal bool Uses(ISqliteConnectionFactory source) => ReferenceEquals(factory, source);

    private sealed record Stored(AssistantTeam Team, bool Single);
    private static readonly JsonSerializerOptions LegacyJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static AssistantTeam Normalize(AssistantTeam team)
    {
        if (!Enum.IsDefined(team.CoordinationMode) || !Enum.IsDefined(team.AssistantAssistantVisibility) ||
            team.Revision < 0 || team.ParticipantIds is not { Count: > 0 })
            throw new InvalidOperationException("The saved team has an invalid roster or coordination mode.");
        var normalized = team.Validate();
        if (normalized.ModelInstances.Count != 0 && normalized.ConversationId is null)
            throw new InvalidOperationException("Chat models cannot be saved as a reusable team.");
        return normalized;
    }

    private async Task<T> InTransactionAsync<T>(bool write,
        Func<SqliteConnection, SqliteTransaction, CancellationToken, Task<T>> body, CancellationToken token)
    {
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await EnsureStorageAsync(connection, token).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: !write);
        var result = await body(connection, transaction, token).ConfigureAwait(false);
        await transaction.CommitAsync(token).ConfigureAwait(false);
        return result;
    }

    private async Task EnsureStorageAsync(SqliteConnection connection, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CASE
                WHEN EXISTS(SELECT 1 FROM pragma_table_info('assistant_teams') WHERE name='chat_models_v1_json') THEN 3
              WHEN EXISTS(SELECT 1 FROM pragma_table_info('assistant_teams') WHERE name='unresolved_conversation_id') THEN 2
                WHEN EXISTS(SELECT 1 FROM sqlite_schema WHERE type='table' AND name='assistant_teams') THEN 1
                ELSE 0
            END;
            """;
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is 3L) return;

        // A second window may have completed the migration while we waited.
        await using var transaction = connection.BeginTransaction(deferred: false);
        command.Transaction = transaction;
        var state = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
        if (state is 3L) return;
        if (state is 1L or 2L)
        {
            // Existing participant arrays and all message rows stay intact.
            if (state is 1L)
            {
                command.CommandText = "ALTER TABLE assistant_teams ADD COLUMN unresolved_conversation_id TEXT NULL;";
                await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            command.CommandText = "ALTER TABLE assistant_teams ADD COLUMN chat_models_v1_json TEXT NULL;";
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            await transaction.CommitAsync(token).ConfigureAwait(false);
            return;
        }
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='conversation_branches';";
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is null)
            throw new InvalidOperationException("Chat storage is still starting. Reopen Teams once Chat is ready.");
        command.CommandText = """
            CREATE TABLE assistant_teams(
                id TEXT PRIMARY KEY,
                conversation_id TEXT UNIQUE REFERENCES conversations(id) ON DELETE CASCADE,
                revision INTEGER NOT NULL CHECK(revision > 0),
                single_model INTEGER NOT NULL CHECK(single_model IN (0,1)),
                name TEXT NOT NULL, participants_json TEXT NOT NULL,
                mode INTEGER NOT NULL CHECK(mode IN (0,1)),
                leader TEXT NULL, visibility INTEGER NOT NULL, maximum_rounds INTEGER NOT NULL,
                created_at TEXT NOT NULL, updated_at TEXT NOT NULL,
                unresolved_conversation_id TEXT NULL, chat_models_v1_json TEXT NULL,
                CHECK ((mode=0 AND leader IS NULL) OR (mode=1 AND leader IS NOT NULL))
            );
            """;
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        var legacy = await ReadLegacyAsync(token).ConfigureAwait(false);
        foreach (var original in legacy)
        {
            var team = Normalize(original);
            if (team.Revision <= 0)
                throw new InvalidOperationException("Saved teams need a valid revision. The original file was left intact.");
            // The old editor accepted a free-text Guid. A deleted chat or
            // pasted branch ID must neither bind another conversation nor
            // prevent every unrelated roster from migrating.
            Guid? unresolved = null;
            if (team.ConversationId is { } chat)
            {
                command.CommandText = "SELECT 1 FROM conversations WHERE id=$chat;";
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$chat", chat.ToString("D"));
                if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is null)
                {
                    unresolved = chat;
                    team = team with { ConversationId = null };
                }
            }
            await WriteRowAsync(connection, transaction, new(team, false), null, token, unresolved).ConfigureAwait(false);
        }
        await transaction.CommitAsync(token).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<AssistantTeam>> ReadLegacyAsync(CancellationToken token)
    {
        var path = Path.Combine(paths.DataDirectory, "assistant-teams.json");
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, true);
            if (file.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("The previous team catalogue is too large to import safely.");
            return await JsonSerializer.DeserializeAsync<List<AssistantTeam>>(file, LegacyJson, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("The previous team catalogue is empty or invalid.");
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (JsonException error)
        {
            throw new InvalidDataException("The previous team catalogue could not be imported. The original file is intact.", error);
        }
    }

    private static Stored ReadRow(SqliteDataReader row)
    {
        var participants = JsonSerializer.Deserialize<string[]>(row.String("participants_json"))
            ?? throw new InvalidDataException("The team participant list is missing.");
        var team = new AssistantTeam(row.Guid("id"), row.String("name"), participants,
            row.IsDBNull(row.GetOrdinal("conversation_id")) ? null : row.Guid("conversation_id"),
            (CollaborativeCoordinationMode)row.Int32("mode"),
            row.IsDBNull(row.GetOrdinal("leader")) ? null : row.String("leader"),
            (AssistantAssistantChatVisibility)row.Int32("visibility"), row.Int32("maximum_rounds"),
            row.GetInt64(row.GetOrdinal("revision")), row.DateTimeOffset("created_at"), row.DateTimeOffset("updated_at"));
        // Branch admission can open a pre-upgrade database before the
        // first roster editor has run the additive schema migration.
        for (var column = 0; column < row.FieldCount; column++)
            if (row.GetName(column) == "chat_models_v1_json" && !row.IsDBNull(column))
            {
                var models = JsonSerializer.Deserialize<ChatModelInstance[]>(row.GetString(column));
                if (models is not { Length: > 0 }) throw new InvalidDataException("This roster has invalid chat models.");
                team = team with { ModelInstances = models };
            }
        var needsReview = team.ConversationId is null && !row.IsDBNull(row.GetOrdinal("unresolved_conversation_id"));
        return new(Normalize(team) with { NeedsLinkReview = needsReview }, row.Int32("single_model") == 1);
    }

    private static async Task<Stored?> FindAsync(SqliteConnection connection, SqliteTransaction transaction,
        Guid id, bool byConversation, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = byConversation ? "SELECT * FROM assistant_teams WHERE conversation_id=$id;"
            : "SELECT * FROM assistant_teams WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        return await reader.ReadAsync(token).ConfigureAwait(false) ? ReadRow(reader) : null;
    }

    public Task<IReadOnlyList<AssistantTeam>> ListAsync(CancellationToken cancellationToken = default) =>
        InTransactionAsync<IReadOnlyList<AssistantTeam>>(false, async (connection, transaction, token) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT * FROM assistant_teams WHERE chat_models_v1_json IS NULL ORDER BY name COLLATE NOCASE, id;";
            var result = new List<AssistantTeam>();
            await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Add(ReadRow(reader).Team);
            return result.AsReadOnly();
        }, cancellationToken);

    public Task<AssistantTeam?> GetAsync(Guid teamId, CancellationToken cancellationToken = default) =>
        InTransactionAsync(false, async (db, tx, token) =>
            (await FindAsync(db, tx, teamId, false, token).ConfigureAwait(false))?.Team, cancellationToken);

    public Task<AssistantTeam?> FindByConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        InTransactionAsync(false, async (db, tx, token) =>
            (await FindAsync(db, tx, conversationId, true, token).ConfigureAwait(false))?.Team, cancellationToken);

    public Task<AssistantTeam> SaveAsync(AssistantTeam team, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(team);
        var requested = Normalize(team);
        return InTransactionAsync(true, async (db, tx, token) =>
        {
            var prior = await FindAsync(db, tx, requested.TeamId, false, token).ConfigureAwait(false);
            if (prior?.Team.ModelInstances.Count > 0 || requested.ModelInstances.Count > 0)
                throw new InvalidOperationException("Edit chat models in their original chat.");
            if (prior?.Team.ConversationId is { } previous)
                await RequireActiveAsync(db, tx, previous, null, token).ConfigureAwait(false);
            if (requested.ConversationId is { } next && prior?.Team.ConversationId != next)
                await RequireActiveAsync(db, tx, next, null, token).ConfigureAwait(false);
            return await SaveAsync(db, tx, requested, prior, false, token).ConfigureAwait(false);
        }, cancellationToken);
    }

    public Task<bool> DeleteAsync(Guid teamId, CancellationToken cancellationToken = default) =>
        DeleteCoreAsync(teamId, null, cancellationToken);

    public Task<bool> DeleteIfCurrentAsync(Guid teamId, long expectedRevision, CancellationToken token = default) =>
        DeleteCoreAsync(teamId, expectedRevision, token);

    private Task<bool> DeleteCoreAsync(Guid teamId, long? expectedRevision, CancellationToken cancellationToken) =>
        InTransactionAsync(true, async (db, tx, token) =>
        {
            var prior = await FindAsync(db, tx, teamId, false, token).ConfigureAwait(false);
            if (prior is null) return false;
            if (prior.Team.ModelInstances.Count != 0)
                throw new InvalidOperationException("Remove chat models from their original roster first.");
            if (expectedRevision is { } revision && revision != prior.Team.Revision)
                throw new InvalidOperationException("This roster changed. Refresh it before deleting.");
            if (prior.Team.ConversationId is { } id)
                await RequireActiveAsync(db, tx, id, null, token).ConfigureAwait(false);
            await using var command = db.CreateCommand();
            command.Transaction = tx;
            command.CommandText = "DELETE FROM assistant_teams WHERE id=$id AND revision=$revision;";
            command.Parameters.AddWithValue("$id", teamId.ToString());
            command.Parameters.AddWithValue("$revision", prior.Team.Revision);
            return await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 1;
        }, cancellationToken);

    private int _turnSchemaReady;

    public async Task<ChatCoordinationSnapshot> ReadCoordinationAsync(Conversation conversation, Guid branchId, CancellationToken token)
    {
        if (Volatile.Read(ref _turnSchemaReady) == 0)
        {
            await ConversationProductionSchema.EnsureAsync(factory, token).ConfigureAwait(false);
            Volatile.Write(ref _turnSchemaReady, 1);
        }
        return await InTransactionAsync(false, (db, tx, ct) =>
            ReadCurrentAsync(db, tx, conversation, branchId, ct, includeAssignments: true), token).ConfigureAwait(false);
    }

    public Task<ChatCoordinationSnapshot> SaveCoordinationAsync(ChatCoordinationSnapshot expected,
        AssistantTeam? roster, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var requested = roster is null ? null : Normalize(roster);
        return InTransactionAsync(true, async (db, tx, ct) =>
        {
            var active = await ReadCurrentAsync(db, tx, expected.Conversation, expected.BranchId, ct).ConfigureAwait(false);
            expected.DemandSameRevision(active);
            if (requested is null && active.IsSingleModel) return active;
            if (requested is not null && (requested.ConversationId != active.Conversation.Id ||
                active.Roster is not null && requested.TeamId != active.Roster.TeamId))
                throw new InvalidOperationException("Select the roster bound to this conversation.");
            var prior = active.Roster is null ? null : new Stored(active.Roster, active.IsSingleModel);
            if (prior is null && requested is { Revision: > 0 })
            {
                // An existing reusable team can be linked only while it is still
                // unbound and this branch still has no roster. Check both under
                // the same writer transaction as the revisioned update.
                prior = await FindAsync(db, tx, requested.TeamId, false, ct).ConfigureAwait(false);
                if (prior is null || prior.Team.ConversationId is not null)
                    throw new InvalidOperationException("This team belongs to another chat. Unlink it there first.");
            }
            var saved = await SaveAsync(db, tx, requested ?? active.Roster!, prior, requested is null, ct).ConfigureAwait(false);
            return active with { Roster = saved, IsSingleModel = requested is null };
        }, token);
    }

    internal static async Task<ChatCoordinationSnapshot> ReadCurrentAsync(SqliteConnection db, SqliteTransaction tx,
        Conversation expected, Guid branchId, CancellationToken token, bool includeAssignments = false)
    {
        if (branchId == Guid.Empty) throw new InvalidOperationException("Select an active conversation branch.");
        var conversation = await RequireActiveAsync(db, tx, expected.Id, branchId, token).ConfigureAwait(false);
        ConversationPresentationReader.DemandSameScope(expected, conversation);
        var stored = await FindAsync(db, tx, conversation.Id, true, token).ConfigureAwait(false);
        var snapshot = new ChatCoordinationSnapshot(conversation, branchId, stored?.Team, stored?.Single ?? true);
        if (stored is null || !includeAssignments) return snapshot;
        await using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT a.task_id,a.leader_id,a.worker_id,a.instruction_id,a.evidence_id,a.state,a.updated_at
            FROM chat_assignments a
            JOIN conversation_branch_messages input ON input.branch_id=a.branch_id AND input.message_id=a.user_message_id
            JOIN conversation_branch_messages instruction ON instruction.branch_id=a.branch_id AND instruction.message_id=a.instruction_id
            WHERE a.conversation_id=$chat AND a.branch_id=$branch AND a.team_id=$team
              AND (a.evidence_id IS NULL OR EXISTS(SELECT 1 FROM conversation_branch_messages evidence
                    WHERE evidence.branch_id=a.branch_id AND evidence.message_id=a.evidence_id))
            ORDER BY a.updated_at DESC,a.task_id LIMIT 64;
            """;
        command.Parameters.AddWithValue("$chat", conversation.Id.ToString());
        command.Parameters.AddWithValue("$branch", branchId.ToString());
        command.Parameters.AddWithValue("$team", stored.Team.TeamId.ToString());
        var receipts = new List<ChatAssignmentObservation>();
        await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
            receipts.Add(new(reader.String("task_id"), reader.String("leader_id"), reader.String("worker_id"),
                reader.Guid("instruction_id"), reader.IsDBNull(4) ? null : reader.Guid("evidence_id"),
                (CollaborativeAssignmentState)reader.Int32("state"), reader.DateTimeOffset("updated_at")));
        return snapshot with { Assignments = receipts.AsReadOnly() };
    }

    private static async Task<Conversation> RequireActiveAsync(SqliteConnection db, SqliteTransaction tx,
        Guid conversationId, Guid? branchId, CancellationToken token)
    {
        await using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT c.* FROM conversations c
            WHERE c.id=$id AND c.is_archived=0 AND c.is_temporary=0
              AND NOT EXISTS(SELECT 1 FROM conversation_safety_state s WHERE s.conversation_id=c.id AND s.state<>0)
              AND ($branch IS NULL OR EXISTS(SELECT 1 FROM conversation_branches b
                   WHERE b.id=$branch AND b.conversation_id=c.id AND b.is_current=1));
            """;
        command.Parameters.AddWithValue("$id", conversationId.ToString());
        command.Parameters.AddWithValue("$branch", (object?)branchId?.ToString() ?? DBNull.Value);
        var current = (await ConversationRepository.ReadConversationsAsync(command, token).ConfigureAwait(false)).SingleOrDefault();
        return current is { Mode: HavenMode.Chat, Kind: ConversationKind.Chat } ? current :
            throw new InvalidOperationException("This chat is unavailable, locked or on another branch. Refresh it before continuing.");
    }

    private static async Task<AssistantTeam> SaveAsync(SqliteConnection db, SqliteTransaction tx,
        AssistantTeam requested, Stored? prior, bool single, CancellationToken token)
    {
        if (!single && requested.ConversationId is not null) requested.DemandChatMembers();
        if (prior is not null && requested.ModelInstances.Any(next => prior.Team.ModelInstances.Any(previous =>
                previous.Id == next.Id && previous.Model != next.Model)))
            throw new InvalidOperationException("Choose a new model instance to start a separate context.");
        if ((prior?.Team.Revision ?? 0) != requested.Revision)
            throw new InvalidOperationException("The saved roster changed. Refresh it before saving.");
        var now = DateTimeOffset.UtcNow;
        var saved = requested with
        {
            NeedsLinkReview = false,
            Revision = checked(requested.Revision + 1), CreatedAt = prior?.Team.CreatedAt ?? now, UpdatedAt = now
        };
        await WriteRowAsync(db, tx, new(saved, single), prior?.Team.Revision, token).ConfigureAwait(false);
        return saved;
    }

    private static async Task WriteRowAsync(SqliteConnection db, SqliteTransaction tx, Stored row,
        long? expectedRevision, CancellationToken token, Guid? unresolved = null)
    {
        await using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = expectedRevision is null ? """
            INSERT INTO assistant_teams(id,conversation_id,revision,single_model,name,participants_json,mode,
                leader,visibility,maximum_rounds,created_at,updated_at,unresolved_conversation_id,chat_models_v1_json)
            VALUES ($id,$chat,$revision,$single,$name,$members,$mode,$leader,$visibility,$rounds,$created,$updated,$unresolved,$models);
            """ : """
            UPDATE assistant_teams SET conversation_id=$chat,revision=$revision,single_model=$single,name=$name,
                participants_json=$members,chat_models_v1_json=$models,mode=$mode,leader=$leader,visibility=$visibility,maximum_rounds=$rounds,
                created_at=$created,updated_at=$updated,unresolved_conversation_id=NULL WHERE id=$id AND revision=$expected;
            """;
        var team = row.Team;
        if (expectedRevision is not null) command.Parameters.AddWithValue("$expected", expectedRevision.Value);
        else command.Parameters.AddWithValue("$unresolved", (object?)unresolved?.ToString("D") ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", team.TeamId.ToString());
        command.Parameters.AddWithValue("$chat", (object?)team.ConversationId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$revision", team.Revision);
        command.Parameters.AddWithValue("$single", row.Single ? 1 : 0);
        command.Parameters.AddWithValue("$name", team.Name);
        command.Parameters.AddWithValue("$members", JsonSerializer.Serialize(team.ParticipantIds));
        command.Parameters.AddWithValue("$models", team.ModelInstances.Count == 0
            ? DBNull.Value : JsonSerializer.Serialize(team.ModelInstances));
        command.Parameters.AddWithValue("$mode", (int)team.CoordinationMode);
        command.Parameters.AddWithValue("$leader", (object?)team.LeaderParticipantId ?? DBNull.Value);
        command.Parameters.AddWithValue("$visibility", (int)team.AssistantAssistantVisibility);
        command.Parameters.AddWithValue("$rounds", team.MaximumRounds);
        command.Parameters.AddWithValue("$created", team.CreatedAt.ToString("O"));
        command.Parameters.AddWithValue("$updated", team.UpdatedAt.ToString("O"));
        try
        {
            if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("The original roster changed before it could be saved.");
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException("A roster must be unique and bound to an existing chat. Refresh it before continuing.", error);
        }
    }
}
