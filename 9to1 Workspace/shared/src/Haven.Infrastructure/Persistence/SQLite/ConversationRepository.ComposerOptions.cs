using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository : IConversationComposerOptionsRepository, IChatTaskOriginReader
{
    private static async Task<ConversationComposerOptions> ReadComposerOptionsAsync(
        SqliteConnection db, SqliteTransaction transaction, Guid chat, Guid branch, CancellationToken token)
    {
        await using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT conversation_id,actor_id,profile_id,account_id,organisation_id,action_mode,response_mode,revision
            FROM conversation_composer_options WHERE branch_id=$branch;
            """;
        command.Parameters.AddWithValue("$branch", branch.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
            return ConversationComposerOptions.Initial(chat, branch);
        // A row for a different owner or a damaged value must never become
        // a missing row. In particular numeric zero means All actions.
        var action = reader.GetString(5);
        var response = reader.GetString(6);
        if (reader.GetString(0) != chat.ToString("D") || reader.GetInt64(7) <= 0 ||
            !Enum.TryParse<ChatActionMode>(action, out var ceiling) || ceiling.ToString() != action ||
            !Enum.TryParse<GenerativeUiResponseMode>(response, out var mode) || mode.ToString() != response)
            throw new InvalidDataException("The saved chat options could not be read safely.");
        var value = new ConversationComposerOptions(chat, branch, reader.GetInt64(7), ceiling, mode,
            new(reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : Guid.ParseExact(reader.GetString(3), "D"),
                reader.IsDBNull(4) ? null : Guid.ParseExact(reader.GetString(4), "D")));
        value.Validate();
        return value;
    }

    // The same scoped observation is checked before use and under the
    // compare-and-exchange write lock, without reading the entire transcript.
    private static async Task DemandOptionsScopeAsync(SqliteConnection db, SqliteTransaction transaction,
        Conversation chat, ConversationBranch branch, AuthenticatedResourceActor actor,
        ConversationComposerOptions expected, CancellationToken cancellationToken)
    {
        await DemandDisplayedOptionsAsync(db, transaction, chat, branch, expected, cancellationToken).ConfigureAwait(false);
        expected.DemandOwner(actor, chat.Id, branch.Id);
    }

    private static async Task DemandDisplayedOptionsAsync(SqliteConnection db, SqliteTransaction transaction,
        Conversation chat, ConversationBranch branch, ConversationComposerOptions expected, CancellationToken cancellationToken)
    {
        if (chat is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false, IsArchived: false } ||
            !branch.IsCurrent || branch.ConversationId != chat.Id)
            throw new ConversationComposerOptionsConflictException();
        await using (var scope = db.CreateCommand())
        {
            scope.Transaction = transaction;
            scope.CommandText = """
                SELECT c.* FROM conversations c WHERE c.id=$id AND c.is_temporary=0 AND c.is_archived=0
                AND NOT EXISTS(SELECT 1 FROM conversation_safety_state s WHERE s.conversation_id=c.id AND s.state<>0);
                """;
            scope.Parameters.AddWithValue("$id", chat.Id.ToString("D"));
            var actual = (await ReadConversationsAsync(scope, cancellationToken).ConfigureAwait(false)).SingleOrDefault()
                ?? throw new ConversationComposerOptionsConflictException();
            try { ConversationPresentationReader.DemandSameScope(chat, actual); }
            catch (UnauthorizedAccessException) { throw new ConversationComposerOptionsConflictException(); }
        }
        var branches = await ConversationProductionRepository.ReadConversationBranchesAsync(
            db, transaction, chat.Id, cancellationToken).ConfigureAwait(false);
        if (branches.SingleOrDefault(item => item.IsCurrent) != branch)
            throw new ConversationComposerOptionsConflictException();
        var current = await ReadComposerOptionsAsync(db, transaction, chat.Id, branch.Id, cancellationToken)
            .ConfigureAwait(false);
        if (current != expected) throw new ConversationComposerOptionsConflictException();
    }

    private SqliteConnection CreateExistingOptionsReader() =>
        factory is SqliteDatabase database ? database.CreateExistingReader()
            : throw new ConversationComposerOptionsConflictException();

    public async Task DemandCurrentTaskOriginAsync(Conversation chat, ConversationBranch branch,
        ConversationComposerOptions displayed, ConversationDraftWriteOwner draft, CancellationToken token)
    {
        if (Coordination is null || draft.BranchId != branch.Id)
            throw new ConversationComposerOptionsConflictException();
        try { ConversationPresentationReader.DemandSameScope(chat, draft.Conversation); }
        catch (UnauthorizedAccessException) { throw new ConversationComposerOptionsConflictException(); }

        ConversationDraft? saved;
        await using (var db = CreateExistingOptionsReader())
        {
            await db.OpenAsync(token).ConfigureAwait(false);
            await using var tx = db.BeginTransaction(deferred: true);
            await DemandDisplayedOptionsAsync(db, tx, chat, branch, displayed, token).ConfigureAwait(false);
            // Never initialise or import a roster while deciding whether to
            // leave this chat. Missing storage cannot establish Single Model.
            await using (var existing = db.CreateCommand())
            {
                existing.Transaction = tx;
                existing.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='assistant_teams';";
                if (await existing.ExecuteScalarAsync(token).ConfigureAwait(false) is null)
                    throw new ConversationComposerOptionsConflictException();
            }
            var mode = await AssistantTeamStore.ReadCurrentAsync(db, tx, chat, branch.Id, token).ConfigureAwait(false);
            if (!mode.IsSingleModel) throw new ConversationComposerOptionsConflictException();
            saved = await ConversationProductionRepository.ReadConversationDraftAsync(db, tx, chat.Id, branch.Id, token)
                .ConfigureAwait(false);
            await tx.CommitAsync(token).ConfigureAwait(false);
        }
        if (!await draft.MatchesExpectedAsync(saved, token).ConfigureAwait(false))
            throw new ConversationComposerOptionsConflictException();
    }

    public async Task DemandCurrentComposerOptionsAsync(
        Conversation chat, ConversationBranch branch, AuthenticatedResourceActor actor,
        ConversationComposerOptions expected, CancellationToken cancellationToken)
    {
        expected.DemandOwner(actor, chat.Id, branch.Id);
        // This can only validate a previously opened branch. In particular,
        // both Home checks surrounding a Task transition must be read-only.
        await using var db = CreateExistingOptionsReader();
        await db.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = db.BeginTransaction(deferred: true);
        await DemandOptionsScopeAsync(db, transaction, chat, branch, actor, expected, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ConversationComposerOptions> CompareExchangeComposerOptionsAsync(
        ConversationComposerOptionsChange change,
        Func<CancellationToken, Task<AuthenticatedResourceActor>> observeOriginalActor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(observeOriginalActor);
        var chat = change.Conversation;
        var branch = change.Branch;
        var expected = change.Expected;
        if (chat is not { IsArchived: false, IsTemporary: false, Mode: HavenMode.Chat, Kind: ConversationKind.Chat } ||
            !branch.IsCurrent || branch.ConversationId != chat.Id || expected.Revision == long.MaxValue)
            throw new InvalidOperationException("Open the original saved chat to change its options.");
        expected.DemandOwner(change.Actor, chat.Id, branch.Id);
        var principal = ConversationOptionsOwner.From(change.Actor);
        var next = new ConversationComposerOptions(chat.Id, branch.Id, expected.Revision + 1,
            change.ActionMode, change.ResponseMode, principal);
        next.Validate();
        async Task DemandActorAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await observeOriginalActor(cancellationToken).ConfigureAwait(false) != change.Actor)
                throw new ConversationComposerOptionsConflictException();
        }

        await DemandActorAsync().ConfigureAwait(false);
        await ConversationProductionSchema.EnsureAsync(factory, cancellationToken).ConfigureAwait(false);
        await using var db = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = db.BeginTransaction(deferred: false);
        await DemandOptionsScopeAsync(db, transaction, chat, branch, change.Actor, expected, cancellationToken)
            .ConfigureAwait(false);

        await using (var write = db.CreateCommand())
        {
            write.Transaction = transaction;
            write.CommandText = expected.Revision == 0
                ? """
                  INSERT INTO conversation_composer_options
                      (branch_id,conversation_id,actor_id,profile_id,account_id,organisation_id,action_mode,response_mode,revision)
                  VALUES($branch,$chat,$actor,$profile,$account,$organisation,$actions,$response,$next)
                  ON CONFLICT(branch_id) DO NOTHING;
                  """
                : """
                  UPDATE conversation_composer_options SET action_mode=$actions,response_mode=$response,revision=$next
                  WHERE branch_id=$branch AND conversation_id=$chat AND revision=$expected
                    AND actor_id=$actor AND profile_id=$profile AND account_id IS $account AND organisation_id IS $organisation;
                  """;
            var p = write.Parameters;
            p.AddWithValue("$branch", branch.Id.ToString("D"));
            p.AddWithValue("$chat", chat.Id.ToString("D"));
            p.AddWithValue("$actor", principal.ActorId);
            p.AddWithValue("$profile", principal.ProfileId);
            p.AddWithValue("$account", (object?)principal.AccountId?.ToString("D") ?? DBNull.Value);
            p.AddWithValue("$organisation", (object?)principal.OrganisationId?.ToString("D") ?? DBNull.Value);
            p.AddWithValue("$actions", next.ActionMode.ToString());
            p.AddWithValue("$response", next.ResponseMode.ToString());
            p.AddWithValue("$next", next.Revision);
            if (expected.Revision != 0) p.AddWithValue("$expected", expected.Revision);
            if (await write.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new ConversationComposerOptionsConflictException();
        }
        await DemandActorAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return next;
    }
}

public sealed partial class UsageTrackingConversationRepository : IConversationComposerOptionsRepository, IChatTaskOriginReader
{
    public Task DemandCurrentTaskOriginAsync(Conversation chat, ConversationBranch branch,
        ConversationComposerOptions displayed, ConversationDraftWriteOwner draft, CancellationToken cancellationToken) =>
        inner.DemandCurrentTaskOriginAsync(chat, branch, displayed, draft, cancellationToken);

    public Task DemandCurrentComposerOptionsAsync(
        Conversation chat, ConversationBranch branch, AuthenticatedResourceActor actor,
        ConversationComposerOptions expected, CancellationToken cancellationToken) =>
        inner.DemandCurrentComposerOptionsAsync(chat, branch, actor, expected, cancellationToken);

    public Task<ConversationComposerOptions> CompareExchangeComposerOptionsAsync(
        ConversationComposerOptionsChange change,
        Func<CancellationToken, Task<AuthenticatedResourceActor>> observeOriginalActor,
        CancellationToken cancellationToken) =>
        inner.CompareExchangeComposerOptionsAsync(change, observeOriginalActor, cancellationToken);
}
