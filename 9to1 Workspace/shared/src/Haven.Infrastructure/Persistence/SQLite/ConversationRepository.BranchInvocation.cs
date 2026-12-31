using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository
{
    private ISqliteConnectionFactory BranchInvocationFactory => factory;
    private sealed record AdmittedBranchInput(Guid BranchId, ChatMessage Message, Guid TurnId,
        ChatCoordinationSnapshot? Coordination = null, Guid? FirstReplyId = null);
    private sealed record BranchMessageWriteReceipt(Guid BranchId, Guid? TurnId);

    public IConversationBranchInvocation BindCurrentInvocation(Guid conversationId)
    {
        if (conversationId == Guid.Empty) throw new ArgumentException("A conversation identity is required.", nameof(conversationId));
        return new BranchInvocation(this, conversationId, null);
    }

    public IConversationBranchInvocation BindInvocation(Guid conversationId, Guid branchId)
    {
        if (conversationId == Guid.Empty) throw new ArgumentException("A conversation identity is required.", nameof(conversationId));
        if (branchId == Guid.Empty) throw new ArgumentException("A branch identity is required.", nameof(branchId));
        return new BranchInvocation(this, conversationId, branchId);
    }

    public IConversationAdmittedChatInputInvocation BindAdmittedChatInput(PersistedChatInputIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return new BranchInvocation(this, intent.Conversation.Id, intent.CreatesChat ? null : intent.BranchId, intent);
    }

    // Reject collisions, including orphaned legacy rows. A fresh send cannot
    // inherit a prior branch, attachments, a draft or another owner's settings.
    private static async Task<bool> FirstInputAvailableAsync(SqliteConnection db, SqliteTransaction tx,
        PersistedChatInputIntent intent, ChatMessage message, CancellationToken token)
    {
        await using var check = db.CreateCommand();
        check.Transaction = tx;
        check.CommandText = """
            SELECT NOT (
                EXISTS (SELECT 1 FROM conversations WHERE id=$chat) OR
                EXISTS (SELECT 1 FROM conversation_branches WHERE conversation_id=$chat OR id=$branch) OR
                EXISTS (SELECT 1 FROM messages WHERE conversation_id=$chat OR id=$message) OR
                EXISTS (SELECT 1 FROM conversation_branch_messages WHERE branch_id=$branch OR message_id=$message) OR
                EXISTS (SELECT 1 FROM message_versions WHERE branch_id=$branch OR message_id=$message) OR
                EXISTS (SELECT 1 FROM conversation_turns WHERE conversation_id=$chat OR branch_id=$branch) OR
                EXISTS (SELECT 1 FROM message_attachments WHERE conversation_id=$chat OR branch_id=$branch OR message_id=$message) OR
                EXISTS (SELECT 1 FROM conversation_drafts WHERE conversation_id=$chat OR branch_id=$branch) OR
                EXISTS (SELECT 1 FROM conversation_composer_options WHERE conversation_id=$chat OR branch_id=$branch) OR
                EXISTS (SELECT 1 FROM assistant_teams WHERE conversation_id=$chat) OR
                EXISTS (SELECT 1 FROM conversation_context WHERE conversation_id=$chat) OR
                EXISTS (SELECT 1 FROM conversation_compactions WHERE conversation_id=$chat) OR
                EXISTS (SELECT 1 FROM chat_assignments WHERE conversation_id=$chat OR branch_id=$branch) OR
                EXISTS (SELECT 1 FROM conversation_safety_state WHERE conversation_id=$chat)
            );
            """;
        check.Parameters.AddWithValue("$chat", intent.Conversation.Id.ToString("D"));
        check.Parameters.AddWithValue("$branch", intent.BranchId.ToString("D"));
        check.Parameters.AddWithValue("$message", message.Id.ToString("D"));
        return await check.ExecuteScalarAsync(token).ConfigureAwait(false) is 1L;
    }

    private static async Task<ChatCoordinationSnapshot> ReadFirstChatAsync(SqliteConnection db, SqliteTransaction tx,
        Conversation chat, Guid branch, Guid turn, ChatMessage user, CancellationToken token)
    {
        var observed = await AssistantTeamStore.ReadCurrentAsync(db, tx, chat, branch, token).ConfigureAwait(false);
        if (!observed.IsSingleModel || observed.Roster is not null ||
            await ReadComposerOptionsAsync(db, tx, chat.Id, branch, token).ConfigureAwait(false) !=
                ConversationComposerOptions.Initial(chat.Id, branch))
            throw new InvalidOperationException("The new Chat already has saved settings or a team.");
        // The regular history reader can fall back to the base text when a
        // version is absent. A new root must have its own exact original row.
        await using var verify = db.CreateCommand();
        verify.Transaction = tx;
        verify.CommandText = """
            SELECT 1 FROM conversation_turns t
            JOIN conversation_branches b ON b.id=t.branch_id AND b.conversation_id=t.conversation_id
            JOIN conversation_branch_messages bm ON bm.branch_id=b.id AND bm.message_id=t.user_message_id
            JOIN message_versions v ON v.branch_id=b.id AND v.message_id=bm.message_id
            WHERE t.conversation_id=$chat AND t.branch_id=$branch AND t.id=$turn AND t.sequence=1
              AND t.user_message_id=$message AND t.assistant_message_id IS NULL
              AND b.parent_branch_id IS NULL AND b.forked_from_message_id IS NULL AND b.is_current=1
              AND bm.sequence=1 AND v.version_number=1 AND v.kind=0 AND v.is_current=1;
            """;
        verify.Parameters.AddWithValue("$chat", chat.Id.ToString("D"));
        verify.Parameters.AddWithValue("$branch", branch.ToString("D"));
        verify.Parameters.AddWithValue("$turn", turn.ToString("D"));
        verify.Parameters.AddWithValue("$message", user.Id.ToString("D"));
        if (await verify.ExecuteScalarAsync(token).ConfigureAwait(false) is not 1L)
            throw new InvalidOperationException("The original first message is no longer current.");
        return observed;
    }

    // This deliberately uses the SAME canonical branch-message/turn/attachment insert,
    // not a second send store or a late attachment upsert. A refused first
    // input rolls back its new root and conversation with the rest of the write.
    private async Task<PersistedChatInputAdmission> CommitAdmittedChatInputAsync(PersistedChatInputIntent intent,
        ChatMessage message, CancellationToken cancellationToken)
    {
        if (intent.CreatesChat && (Coordination is not AssistantTeamStore sameStore || !sameStore.Uses(factory) ||
            !intent.TryClaimFirstMessage(sameStore, message) || intent.AttachmentIds.Count != 0 ||
            intent.Coordination is not null || intent.ExpectedComposerOptions !=
                ConversationComposerOptions.Initial(intent.Conversation.Id, intent.BranchId)))
            throw new InvalidOperationException("This first message is not from the original new Chat.");

        await ConversationProductionSchema.EnsureAsync(factory, cancellationToken).ConfigureAwait(false);
        // The original coordination owner initializes its schema before we
        // take the writer. Only the checks inside that writer decide absence.
        if (intent.CreatesChat && Coordination is AssistantTeamStore teams)
            _ = await teams.FindByConversationAsync(intent.Conversation.Id, cancellationToken).ConfigureAwait(false);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        // Immediate writer transaction freezes scope, current branch and all pending
        // ownership until the existing canonical input insert and timestamp commit.
        await using var transaction = connection.BeginTransaction(deferred: false);
        if (intent.CreatesChat)
        {
            if (!await FirstInputAvailableAsync(connection, transaction, intent, message, cancellationToken).ConfigureAwait(false) ||
                !await InsertConversationIfMissingAsync(connection, transaction, intent.Conversation, cancellationToken).ConfigureAwait(false))
                return new(null, PersistedChatInputRefusal.ScopeChanged);
            await InsertRootBranchAsync(connection, transaction, intent.Conversation.Id, intent.BranchId, cancellationToken)
                .ConfigureAwait(false);
        }
        Conversation? actual;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT * FROM conversations WHERE id=$id;";
            command.Parameters.AddWithValue("$id", intent.Conversation.Id.ToString());
            actual = (await ReadConversationsAsync(command, cancellationToken).ConfigureAwait(false)).SingleOrDefault();
        }
        if (actual is null || intent.CreatesChat && actual != intent.Conversation)
            return new(null, PersistedChatInputRefusal.ScopeChanged);
        try { ConversationPresentationReader.DemandSameScope(intent.Conversation, actual); }
        catch (UnauthorizedAccessException) { return new(null, PersistedChatInputRefusal.ScopeChanged); }

        var current = await GetCurrentBranchIdAsync(connection, transaction, actual.Id, cancellationToken).ConfigureAwait(false);
        if (current != intent.BranchId) return new(null, PersistedChatInputRefusal.BranchChanged);
        // An older caller without a receipt can only describe a branch with
        // no saved preferences. Never ignore an explicit choice in another view.
        var expectedOptions = intent.ExpectedComposerOptions ??
            ConversationComposerOptions.Initial(actual.Id, intent.BranchId);
        if (expectedOptions != await ReadComposerOptionsAsync(
            connection, transaction, actual.Id, intent.BranchId, cancellationToken).ConfigureAwait(false))
            return new(null, PersistedChatInputRefusal.ComposerOptionsChanged);
        if (intent.Coordination is { } coordination)
        {
            var currentRoster = await AssistantTeamStore.ReadCurrentAsync(connection, transaction, actual,
                intent.BranchId, cancellationToken).ConfigureAwait(false);
            coordination.DemandSameRevision(currentRoster);
            // Single also has a revision, including a retained inactive roster.
            // Compare it under the same writer transaction as the input itself.
            if (!coordination.IsSingleModel && currentRoster.Roster is null)
                throw new InvalidOperationException("The collaborative roster is no longer active.");
        }
        if (intent.AttachmentIds.Count > 0)
        {
            var attachments = await ConversationProductionRepository.ReadConversationAttachmentsAsync(connection, transaction,
                actual.Id, null, cancellationToken).ConfigureAwait(false);
            if (intent.AttachmentIds.Any(id => !attachments.Any(attachment => attachment.Id == id &&
                    attachment.ConversationId == actual.Id && attachment.MessageId is null &&
                    (attachment.BranchId is null || attachment.BranchId == intent.BranchId))))
                return new(null, PersistedChatInputRefusal.AttachmentChanged);
            // A legacy unbound pending source can be referenced by distinct drafts.
            // Claiming it would otherwise silently strand a different branch's chip.
            await using var references = connection.CreateCommand();
            references.Transaction = transaction;
            references.CommandText = """
                SELECT CASE WHEN branch_id IS $branch THEN '[]' ELSE attachment_ids_json END,queued_messages_json
                FROM conversation_drafts WHERE conversation_id=$conversation;
                """;
            references.Parameters.AddWithValue("$conversation", actual.Id.ToString());
            references.Parameters.AddWithValue("$branch", intent.BranchId.ToString());
            await using var rows = await references.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
                if ((JsonSerializer.Deserialize<Guid[]>(rows.GetString(0)) ?? []).Any(intent.AttachmentIds.Contains) ||
                    !rows.IsDBNull(1) && ChatDraftQueueChange.PendingFiles(rows.GetString(1)).Any(intent.AttachmentIds.Contains))
                    return new(null, PersistedChatInputRefusal.AttachmentSharedWithAnotherBranch);
        }

        var written = await AddMessageWithinTransactionAsync(connection, transaction, message, intent.BranchId,
            requireCurrentBranch: true, cancellationToken, intent.AttachmentIds, createOnly: true).ConfigureAwait(false);
        if (written.BranchId != intent.BranchId || written.TurnId is not { } turnId || turnId == Guid.Empty)
            throw new InvalidOperationException("The original persisted input has no exact turn acknowledgement.");

        // A new regular draft still has the default title. Compare the exact
        // observed record and prove this is the only input on its only branch
        // under the same immediate writer. Never rename existing history.
        string? firstTitle = null;
        if (intent.TitleFirstMessage && !intent.CreatesChat && intent.Coordination is not null &&
            actual == intent.Conversation && actual.CreatedAt == actual.UpdatedAt &&
            actual is { Title: "New chat", ParentConversationId: null, CompactedAt: null, IsPinned: false,
                ContainerId: null, LessonId: null } && actual.SpaceId == SpaceRegistry.ChatSpaceId)
        {
            await using var first = connection.CreateCommand();
            first.Transaction = transaction;
            first.CommandText = """
                SELECT 1 FROM conversation_branches b
                 WHERE id=$branch AND conversation_id=$chat AND is_current=1
                   AND parent_branch_id IS NULL AND forked_from_message_id IS NULL
                   AND NOT EXISTS (SELECT 1 FROM conversation_branches WHERE conversation_id=$chat AND id<>$branch)
                   AND NOT EXISTS (SELECT 1 FROM messages WHERE conversation_id=$chat AND id<>$input)
                   AND NOT EXISTS (SELECT 1 FROM conversation_turns WHERE conversation_id=$chat AND id<>$turn);
                """;
            first.Parameters.AddWithValue("$branch", intent.BranchId.ToString());
            first.Parameters.AddWithValue("$chat", actual.Id.ToString());
            first.Parameters.AddWithValue("$input", message.Id.ToString());
            first.Parameters.AddWithValue("$turn", turnId.ToString());
            if (await first.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is 1L)
                firstTitle = PersistedChatInputIntent.InitialTitle(message.Content, ChatInlineInput.Read(message));
        }
        // Never replay stale title/pin/archive/scope/compaction metadata from a page.
        var now = DateTimeOffset.UtcNow;
        var updated = now > actual.UpdatedAt ? now : actual.UpdatedAt;
        await using (var touch = connection.CreateCommand())
        {
            touch.Transaction = transaction;
            touch.CommandText = firstTitle is null
                ? "UPDATE conversations SET updated_at=$updated WHERE id=$id;"
                : "UPDATE conversations SET title=$title,updated_at=$updated WHERE id=$id;";
            if (firstTitle is not null) touch.Parameters.AddWithValue("$title", firstTitle);
            touch.Parameters.AddWithValue("$updated", updated.ToString("O"));
            touch.Parameters.AddWithValue("$id", actual.Id.ToString());
            if (await touch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("The admitted conversation disappeared during input persistence.");
        }
        if (intent.CreatesChat)
        {
            var first = await ReadFirstChatAsync(connection, transaction, actual, written.BranchId, turnId, message, cancellationToken)
                .ConfigureAwait(false);
            var messages = await ReadBranchMessagesAsync(connection, transaction, actual.Id, written.BranchId, true,
                cancellationToken).ConfigureAwait(false);
            if (first.Conversation != (actual with { UpdatedAt = updated }) || messages.Count != 1 || messages[0] != message)
                throw new InvalidOperationException("The new Chat input could not be verified.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return new(new(actual with { Title = firstTitle ?? actual.Title, UpdatedAt = updated }, written.BranchId, turnId, message,
            intent.AttachmentIds), null);
    }

    private static async Task<Guid> AdmitExistingTurnAsync(SqliteConnection connection, SqliteTransaction transaction,
        Guid branchId, ChatMessage message, CancellationToken cancellationToken)
    {
        Guid? turnId = null;
        Guid? previousAssistant = null;
        await using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = """
                SELECT id,assistant_message_id FROM conversation_turns
                 WHERE conversation_id=$conversationId AND branch_id=$branchId AND user_message_id=$userMessageId LIMIT 2;
                """;
            find.Parameters.AddWithValue("$conversationId", message.ConversationId.ToString());
            find.Parameters.AddWithValue("$branchId", branchId.ToString());
            find.Parameters.AddWithValue("$userMessageId", message.Id.ToString());
            await using var reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                turnId = Guid.Parse(reader.GetString(0));
                previousAssistant = reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1));
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("The original user input has ambiguous turn ownership.");
            }
        }
        // Regeneration Here removes its completed turn while retaining the user message;
        // a fork instead copies that turn with an assistant that is not mapped to the fork.
        // Repair only this verified input, preserving every message and other branch's turn.
        if (turnId is null)
            return await InsertUserTurnAsync(connection, transaction, branchId, message, cancellationToken).ConfigureAwait(false);
        if (previousAssistant is { } previous)
        {
            await using var clear = connection.CreateCommand();
            clear.Transaction = transaction;
            clear.CommandText = """
                UPDATE conversation_turns SET assistant_message_id=NULL
                 WHERE id=$turnId AND assistant_message_id=$previous
                   AND NOT EXISTS(SELECT 1 FROM conversation_branch_messages WHERE branch_id=$branchId AND message_id=$previous);
                """;
            clear.Parameters.AddWithValue("$turnId", turnId.Value.ToString());
            clear.Parameters.AddWithValue("$previous", previous.ToString());
            clear.Parameters.AddWithValue("$branchId", branchId.ToString());
            if (await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("The original input still has an active response on this branch.");
        }
        return turnId.Value;
    }

    private sealed partial class BranchInvocation(ConversationRepository owner, Guid conversationId, Guid? requestedBranchId,
        PersistedChatInputIntent? admittedIntent = null) : IConversationAdmittedChatInputInvocation, IConversationPendingInput, IConversationBranchPromptContextSource, ITranslationVariantSink
    {
        private readonly SemaphoreSlim _operations = new(1, 1);
        private int _closed;
        private AdmittedBranchInput? _input;
        private ChatMessage? _firstReply;
        private int _replyCount;
        public Guid ConversationId { get; } = conversationId;
        public Guid BranchId
        {
            get
            {
                var accepted = Volatile.Read(ref _input);
                DemandFirstReadback(accepted);
                return accepted?.BranchId ?? requestedBranchId ??
                    throw new InvalidOperationException("The current branch is not known until the original input commits.");
            }
        }

        // A successful write must stay acknowledged even when a later read
        // loses the branch. Require the post-commit pending-input read before
        // using the branch, never turn that read into permission to resend.
        private void DemandFirstReadback(AdmittedBranchInput? accepted)
        {
            if (admittedIntent is { CreatesChat: true } && accepted?.Coordination is not { IsSingleModel: true, Roster: null })
                throw new InvalidOperationException("Verify the committed first Chat input before continuing.");
        }

        public async Task AdmitExistingUserInputAsync(ChatMessage message, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(message);
            await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                if (admittedIntent is not null || _input is not null || requestedBranchId is null || message.ConversationId != ConversationId || message.Role != MessageRole.User)
                    throw new InvalidOperationException("The original user input cannot be admitted for this invocation.");
                await ConversationProductionSchema.EnsureAsync(owner.BranchInvocationFactory, cancellationToken).ConfigureAwait(false);
                await using var connection = await owner.BranchInvocationFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                var current = await GetCurrentBranchIdAsync(connection, transaction, ConversationId, cancellationToken).ConfigureAwait(false);
                if (current != BranchId) throw new InvalidOperationException("The original regeneration branch is no longer current.");
                var history = await ReadBranchMessagesAsync(connection, transaction, ConversationId, BranchId, true, cancellationToken).ConfigureAwait(false);
                if (history.LastOrDefault(item => item.Role == MessageRole.User) != message)
                    throw new InvalidOperationException("The original regeneration input no longer matches the canonical branch input.");
                // A mapped response is still a completed turn, even if an old database lacks
                // its turn row. Only an explicitly unmapped regeneration may be admitted.
                if (history.SkipWhile(item => item.Id != message.Id).Skip(1).Any(item => item.Role == MessageRole.Assistant))
                    throw new InvalidOperationException("The original input still has a response on this branch.");
                var turnId = await AdmitExistingTurnAsync(connection, transaction, BranchId, message, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                Volatile.Write(ref _input, new(BranchId, message, turnId));
            }
            finally { _operations.Release(); }
        }

        public async Task<PersistedChatInputAdmission> CommitInputAsync(ChatMessage message, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(message);
            await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                if (admittedIntent is null || _input is not null || message.Id == Guid.Empty ||
                    message.ConversationId != ConversationId || message.Role != MessageRole.User)
                    throw new InvalidOperationException("The exact original normal input cannot be committed by this invocation.");
                // Single attempt only. A refusal is not permission to retry or retarget.
                if (_admittedInputAttempted)
                    throw new InvalidOperationException("The original persisted input invocation was already attempted.");
                _admittedInputAttempted = true;
                var result = await owner.CommitAdmittedChatInputAsync(admittedIntent, message, cancellationToken).ConfigureAwait(false);
                if (result.Receipt is { } accepted)
                    Volatile.Write(ref _input, new(accepted.BranchId, accepted.Message, accepted.TurnId, admittedIntent.Coordination));
                return result;
            }
            finally { _operations.Release(); }
        }

        private bool _admittedInputAttempted;

        public async Task ValidatePendingInputAsync(Conversation conversation, ChatMessage input, CancellationToken cancellationToken)
        {
            await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                if (_input is not { } accepted || !ReferenceEquals(accepted.Message, input) ||
                    conversation.Id != ConversationId || _firstReply is not null)
                    throw new InvalidOperationException("This action has no pending input on its original branch.");

                // An approval can sit on screen while another tab edits, answers, archives
                // or switches this turn. Read all facts from one short snapshot after the wait.
                await using var connection = await owner.BranchInvocationFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var transaction = connection.BeginTransaction(deferred: true);
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT c.* FROM conversations AS c
                    JOIN conversation_branches AS b ON b.conversation_id=c.id AND b.is_current=1
                    JOIN conversation_turns AS t ON t.branch_id=b.id AND t.conversation_id=c.id
                    WHERE c.id=$chat AND b.id=$branch AND t.id=$turn AND t.user_message_id=$input
                      AND t.assistant_message_id IS NULL
                      AND NOT EXISTS (SELECT 1 FROM conversation_turns AS newer
                                      WHERE newer.branch_id=b.id AND newer.sequence>t.sequence);
                    """;
                command.Parameters.AddWithValue("$chat", ConversationId.ToString());
                command.Parameters.AddWithValue("$branch", accepted.BranchId.ToString());
                command.Parameters.AddWithValue("$turn", accepted.TurnId.ToString());
                command.Parameters.AddWithValue("$input", input.Id.ToString());
                var current = (await ReadConversationsAsync(command, cancellationToken).ConfigureAwait(false)).SingleOrDefault()
                    ?? throw new InvalidOperationException("The original turn is no longer current. Ask again on the active branch.");
                ConversationPresentationReader.DemandSameScope(conversation, current);
                ChatCoordinationSnapshot? first = null;
                if (admittedIntent is { CreatesChat: true })
                {
                    ConversationPresentationReader.DemandSameScope(admittedIntent.Conversation, current);
                    first = await ReadFirstChatAsync(connection, transaction, current, accepted.BranchId,
                        accepted.TurnId, input, cancellationToken).ConfigureAwait(false);
                    accepted.Coordination?.DemandSameRevision(first);
                }
                else if (accepted.Coordination is { } expected)
                    expected.DemandSameRevision(await AssistantTeamStore.ReadCurrentAsync(connection, transaction,
                        current, accepted.BranchId, cancellationToken).ConfigureAwait(false));
                var messages = await ReadBranchMessagesAsync(connection, transaction, ConversationId, accepted.BranchId,
                    true, cancellationToken, input.Id).ConfigureAwait(false);
                if (messages.Count != 1 || messages[0] != input)
                    throw new InvalidOperationException("The message changed before the action could run. Ask again.");
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                if (first is not null)
                    Volatile.Write(ref _input, accepted with { Coordination = first });
            }
            finally { _operations.Release(); }
        }

        public Task AddMessageAsync(ChatMessage message, CancellationToken cancellationToken) =>
            AddMessageCoreAsync(message, [], cancellationToken);

        public Task AddUserMessageWithAttachmentsAsync(ChatMessage message, IReadOnlyList<Guid> attachmentIds, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(attachmentIds);
            if (message.Role != MessageRole.User)
                throw new InvalidOperationException("Only the original user input can claim pending attachments.");
            return AddMessageCoreAsync(message, attachmentIds.ToArray(), cancellationToken);
        }

        private async Task AddMessageCoreAsync(ChatMessage message, IReadOnlyList<Guid> attachmentIds, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(message);
            await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                if (message.ConversationId != ConversationId) throw new InvalidOperationException("The message belongs to another conversation.");
                if (_input is null && admittedIntent is not null)
                    throw new InvalidOperationException("Use the exact admitted input transaction before writing this branch.");
                if (_input is null && message.Role != MessageRole.User)
                    throw new InvalidOperationException("The original user input must be admitted before response persistence.");
                if (_input is not null && message.Role == MessageRole.User)
                    throw new InvalidOperationException("This invocation has already admitted its original user input.");
                DemandFirstReadback(_input);
                var receipt = await owner.AddMessageCoreAsync(message, _input?.BranchId ?? requestedBranchId, requireCurrentBranch: _input is null,
                    cancellationToken, attachmentIds, createOnly: true, originalInput: _input).ConfigureAwait(false);
                if (message.Role == MessageRole.Assistant)
                {
                    _firstReply ??= message;
                    _replyCount++;
                    if (_input?.Coordination is { IsSingleModel: false } && _replyCount == 1)
                        Volatile.Write(ref _input, _input with { FirstReplyId = message.Id });
                }
                if (_input is null)
                {
                    Volatile.Write(ref _input, new(receipt.BranchId, message,
                        receipt.TurnId ?? throw new InvalidOperationException("The committed input has no turn identity.")));
                }
            }
            finally { _operations.Release(); }
        }

        public async Task AddTranslationVariantAsync(ChatMessage primary, ChatMessage variant, CancellationToken cancellationToken)
        {
            await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                if (_input is not { } input || !ReferenceEquals(_firstReply, primary) || _replyCount < 1 ||
                    variant.ConversationId != ConversationId || variant.Id == Guid.Empty || variant.Role != MessageRole.Assistant ||
                    string.IsNullOrWhiteSpace(variant.Content) || variant.IsCompacted ||
                    !MatchesTranslationSet(primary, variant, input.Message.Id, _replyCount))
                    throw new InvalidOperationException("The translation set changed. Reopen the original message.");

                await using var connection = await owner.BranchInvocationFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var txn = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                // Validate both the source version and the original reply under
                // the very same branch transaction as the create-only insert.
                foreach (var original in new[] { input.Message, primary })
                {
                    var rows = await ReadBranchMessagesAsync(connection, txn, ConversationId, input.BranchId,
                        false, cancellationToken, original.Id).ConfigureAwait(false);
                    if (rows.Count != 1 || rows[0] != original)
                        throw new InvalidOperationException("The original translation is no longer current.");
                }
                await using var admission = connection.CreateCommand();
                admission.Transaction = txn;
                admission.CommandText = """
                    SELECT 1 FROM conversation_turns AS t JOIN conversations AS c ON t.conversation_id = c.id
                    WHERE t.id=$turn AND t.conversation_id=$conversation AND t.branch_id=$branch
                      AND t.user_message_id=$source AND t.assistant_message_id=$primary
                      AND c.space_id=$translate AND c.is_archived=0 AND c.is_temporary=0
                      AND NOT EXISTS(SELECT 1 FROM conversation_turns AS next
                                     WHERE next.branch_id=t.branch_id AND next.sequence>t.sequence);
                    """;
                admission.Parameters.AddWithValue("$turn", input.TurnId.ToString());
                admission.Parameters.AddWithValue("$conversation", ConversationId.ToString());
                admission.Parameters.AddWithValue("$branch", input.BranchId.ToString());
                admission.Parameters.AddWithValue("$source", input.Message.Id.ToString());
                admission.Parameters.AddWithValue("$primary", primary.Id.ToString());
                admission.Parameters.AddWithValue("$translate", SpaceRegistry.TranslateSpaceId.ToString());
                if (await admission.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
                    throw new InvalidOperationException("The translation source has changed. Saved languages are unchanged.");
                await AddMessageWithinTransactionAsync(connection, txn, variant, input.BranchId, requireCurrentBranch: true,
                    cancellationToken, createOnly: true, originalInput: input, verifiedVariantParent: primary.Id).ConfigureAwait(false);
                await txn.CommitAsync(cancellationToken).ConfigureAwait(false);
                _replyCount++;
            }
            finally { _operations.Release(); }
        }

        private static bool MatchesTranslationSet(ChatMessage first, ChatMessage next, Guid source, int index)
        {
            static string[]? Read(ChatMessage message, Guid sourceId, Guid parentId, int ordinal)
            {
                if (!message.Metadata.TryGetValue("translation", out var data) || data.ValueKind != JsonValueKind.Object ||
                    !data.TryGetProperty("sourceId", out var id) || !id.TryGetGuid(out var original) || sourceId != original ||
                    !data.TryGetProperty("primaryId", out var parent) || !parent.TryGetGuid(out var primaryId) || parentId != primaryId ||
                    !data.TryGetProperty("targets", out var set) || set.ValueKind != JsonValueKind.Array ||
                    !data.TryGetProperty("locale", out var locale) || locale.ValueKind != JsonValueKind.String ||
                    set.GetArrayLength() <= ordinal || set.GetArrayLength() > TranslationLanguage.All.Count) return null;
                var codes = set.Deserialize<string[]>()!;
                if (codes[ordinal] != locale.GetString() || !TranslationLanguage.Resolve(codes).Select(v => v.Code).SequenceEqual(codes))
                    return null;
                return codes;
            }

            return Read(first, source, first.Id, 0) is { } targets &&
                Read(next, source, first.Id, index) is { } other && targets.SequenceEqual(other);
        }

        public async Task<IReadOnlyList<ChatMessage>> GetContextMessagesAsync(CancellationToken cancellationToken)
        {
            await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                if (_input is null) throw new InvalidOperationException("The original branch invocation has not admitted user input.");
                return await owner.ReadMessagesAsync(ConversationId, includeCompacted: false, cancellationToken, BranchId).ConfigureAwait(false);
            }
            finally { _operations.Release(); }
        }

        public async Task<ConversationPromptContext> GetPromptContextAsync(CancellationToken cancellationToken)
        {
            await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                if (_input is null) throw new InvalidOperationException("The original branch invocation has not admitted user input.");
                return await owner.ReadPromptContextAsync(ConversationId, BranchId, cancellationToken).ConfigureAwait(false);
            }
            finally { _operations.Release(); }
        }

        public async ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _closed, 1);
            await _operations.WaitAsync().ConfigureAwait(false);
            _operations.Release();
        }
    }
}
