using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

/// <summary>
/// Represents conversation production schema and keeps its related state and behavior together.
/// </summary>
internal static class ConversationProductionSchema
{
    /// <summary>
    /// Stores gate locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Performs ensure asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public static async Task EnsureAsync(ISqliteConnectionFactory factory, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The SQL is deliberately idempotent. Running it for every connection factory
            // avoids a process-global cache causing a second development/test database to
            // be treated as migrated when only the first database was initialized.
            await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = Sql;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            // This table is installed independently of numbered app migrations.
            // Upgrade existing profiles under the same serialized transaction as
            // the table creator, without changing the legacy attachment ID array.
            command.CommandText = "SELECT 1 FROM pragma_table_info('conversation_drafts') WHERE name='catalogue_references_json';";
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
            {
                command.CommandText = "ALTER TABLE conversation_drafts ADD COLUMN catalogue_references_json TEXT NULL;";
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            command.CommandText = "SELECT 1 FROM pragma_table_info('conversation_drafts') WHERE name='queued_messages_json';";
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
            {
                command.CommandText = "ALTER TABLE conversation_drafts ADD COLUMN queued_messages_json TEXT NULL;";
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var migration = connection.CreateCommand();
            migration.Transaction = transaction;
            migration.CommandText = "INSERT OR IGNORE INTO schema_migrations(version, applied_at) VALUES(9, $appliedAt);";
            migration.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));
            await migration.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Stores sql locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    internal const string Sql = """
        CREATE TABLE IF NOT EXISTS conversation_branches(
            id TEXT PRIMARY KEY,
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            parent_branch_id TEXT NULL REFERENCES conversation_branches(id) ON DELETE SET NULL,
            forked_from_message_id TEXT NULL REFERENCES messages(id) ON DELETE SET NULL,
            name TEXT NOT NULL,
            reason INTEGER NOT NULL DEFAULT 0,
            is_current INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_conversation_branches_conversation ON conversation_branches(conversation_id, created_at);
        CREATE UNIQUE INDEX IF NOT EXISTS ix_conversation_branches_current ON conversation_branches(conversation_id) WHERE is_current=1;

        CREATE TABLE IF NOT EXISTS conversation_branch_messages(
            branch_id TEXT NOT NULL REFERENCES conversation_branches(id) ON DELETE CASCADE,
            message_id TEXT NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            sequence INTEGER NOT NULL,
            PRIMARY KEY(branch_id, message_id)
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ix_branch_messages_sequence ON conversation_branch_messages(branch_id, sequence);

        CREATE TABLE IF NOT EXISTS conversation_turns(
            id TEXT PRIMARY KEY,
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            branch_id TEXT NOT NULL REFERENCES conversation_branches(id) ON DELETE CASCADE,
            sequence INTEGER NOT NULL,
            user_message_id TEXT NULL REFERENCES messages(id) ON DELETE SET NULL,
            assistant_message_id TEXT NULL REFERENCES messages(id) ON DELETE SET NULL,
            created_at TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ix_conversation_turns_sequence ON conversation_turns(branch_id, sequence);

        -- Authoritative assignment receipts only. Text remains in the canonical
        -- branch messages. Deleting a reply cannot leave a valid completion proof.
        CREATE TABLE IF NOT EXISTS chat_assignments(
            task_id TEXT PRIMARY KEY,
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            branch_id TEXT NOT NULL REFERENCES conversation_branches(id) ON DELETE CASCADE,
            turn_id TEXT NOT NULL REFERENCES conversation_turns(id) ON DELETE CASCADE,
            user_message_id TEXT NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            team_id TEXT NOT NULL, team_revision INTEGER NOT NULL, den_id TEXT NOT NULL,
            leader_id TEXT NOT NULL, leader_revision INTEGER NOT NULL, leader_model TEXT NOT NULL,
            worker_id TEXT NOT NULL, worker_revision INTEGER NOT NULL, worker_model TEXT NOT NULL,
            approval_id TEXT NOT NULL UNIQUE, provider_call_id TEXT NOT NULL,
            instruction_id TEXT NOT NULL UNIQUE REFERENCES messages(id) ON DELETE CASCADE,
            evidence_id TEXT UNIQUE REFERENCES messages(id) ON DELETE CASCADE,
            state INTEGER NOT NULL CHECK(state IN (1,2,3,4)), updated_at TEXT NOT NULL,
            UNIQUE(turn_id,leader_id,provider_call_id),
            CHECK(leader_id<>worker_id AND ((state=2 AND evidence_id IS NOT NULL) OR (state<>2 AND evidence_id IS NULL)))
        );
        CREATE INDEX IF NOT EXISTS ix_chat_assignment_receipts ON chat_assignments(branch_id,team_id,updated_at);
        CREATE TABLE IF NOT EXISTS message_versions(
            id TEXT PRIMARY KEY,
            message_id TEXT NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            branch_id TEXT NOT NULL REFERENCES conversation_branches(id) ON DELETE CASCADE,
            version_number INTEGER NOT NULL,
            kind INTEGER NOT NULL,
            content TEXT NOT NULL,
            metadata_json TEXT NULL,
            is_current INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ix_message_versions_number ON message_versions(message_id, branch_id, version_number);
        CREATE UNIQUE INDEX IF NOT EXISTS ix_message_versions_current ON message_versions(message_id, branch_id) WHERE is_current=1;

        -- Coverage is additive. Existing unscoped CompactSummary rows stay untouched and
        -- cannot exclude prompt history until exact branch/source provenance exists.
        CREATE TABLE IF NOT EXISTS conversation_compactions(
            summary_id TEXT PRIMARY KEY REFERENCES conversation_context(id) ON DELETE CASCADE,
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            source_branch_id TEXT NULL REFERENCES conversation_branches(id) ON DELETE SET NULL,
            source_count INTEGER NOT NULL CHECK(source_count > 0),
            summary_sha256 TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_conversation_compactions_conversation ON conversation_compactions(conversation_id);
        CREATE TABLE IF NOT EXISTS conversation_compaction_sources(
            summary_id TEXT NOT NULL REFERENCES conversation_compactions(summary_id) ON DELETE CASCADE,
            message_id TEXT NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            source_order INTEGER NOT NULL CHECK(source_order >= 0),
            message_sha256 TEXT NOT NULL,
            effective_version_id TEXT NULL,
            PRIMARY KEY(summary_id, message_id),
            UNIQUE(summary_id, source_order)
        );

        CREATE TABLE IF NOT EXISTS message_attachments(
            id TEXT PRIMARY KEY,
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            message_id TEXT NULL REFERENCES messages(id) ON DELETE CASCADE,
            branch_id TEXT NULL REFERENCES conversation_branches(id) ON DELETE CASCADE,
            original_name TEXT NOT NULL,
            stored_name TEXT NOT NULL,
            media_type TEXT NOT NULL,
            kind INTEGER NOT NULL,
            size_bytes INTEGER NOT NULL,
            sha256 TEXT NOT NULL,
            processing_state INTEGER NOT NULL DEFAULT 0,
            analysis_method INTEGER NOT NULL DEFAULT 0,
            extracted_text TEXT NOT NULL DEFAULT '',
            metadata_json TEXT NOT NULL DEFAULT '{}',
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_message_attachments_conversation ON message_attachments(conversation_id, created_at);
        CREATE INDEX IF NOT EXISTS ix_message_attachments_hash ON message_attachments(sha256);

        CREATE TABLE IF NOT EXISTS response_usage(
            id TEXT PRIMARY KEY,
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            message_id TEXT NULL REFERENCES messages(id) ON DELETE SET NULL,
            provider_id TEXT NOT NULL,
            model_name TEXT NOT NULL,
            input_tokens INTEGER NULL,
            output_tokens INTEGER NULL,
            cached_tokens INTEGER NULL,
            reasoning_tokens INTEGER NULL,
            cost TEXT NULL,
            currency TEXT NULL,
            measurement INTEGER NOT NULL,
            latency_ms INTEGER NOT NULL,
            recorded_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_response_usage_conversation ON response_usage(conversation_id, recorded_at);

        CREATE TABLE IF NOT EXISTS conversation_drafts(
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            branch_id TEXT NULL REFERENCES conversation_branches(id) ON DELETE CASCADE,
            content TEXT NOT NULL,
            attachment_ids_json TEXT NOT NULL DEFAULT '[]',
            catalogue_references_json TEXT NULL,
            queued_messages_json TEXT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ix_conversation_drafts_scope
            ON conversation_drafts(conversation_id, COALESCE(branch_id, ''));

        CREATE TABLE IF NOT EXISTS conversation_composer_options(
            branch_id TEXT PRIMARY KEY NOT NULL REFERENCES conversation_branches(id) ON DELETE CASCADE,
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            actor_id TEXT NOT NULL CHECK(length(trim(actor_id))>0),
            profile_id TEXT NOT NULL CHECK(length(trim(profile_id))>0),
            account_id TEXT NULL,
            organisation_id TEXT NULL,
            action_mode TEXT NOT NULL CHECK(action_mode IN ('JustChat','AllowBasicActions')),
            response_mode TEXT NOT NULL CHECK(response_mode IN ('Auto','PreferText','AlwaysText','PreferVisual','AlwaysVisual')),
            revision INTEGER NOT NULL CHECK(typeof(revision)='integer' AND revision>0)
        ) WITHOUT ROWID;

        -- A new fork cannot silently undo Just chat. Existing siblings are
        -- independent. No permission, session override or authorisation is copied.
        CREATE TRIGGER IF NOT EXISTS conversation_composer_options_restrict_fork
        AFTER INSERT ON conversation_branches WHEN NEW.parent_branch_id IS NOT NULL
        BEGIN
            SELECT RAISE(ABORT, 'The parent chat options are invalid.')
            WHERE EXISTS(SELECT 1 FROM conversation_composer_options
                         WHERE branch_id=NEW.parent_branch_id AND
                           (conversation_id<>NEW.conversation_id OR action_mode NOT IN ('JustChat','AllowBasicActions')));
            INSERT INTO conversation_composer_options
                (branch_id,conversation_id,actor_id,profile_id,account_id,organisation_id,action_mode,response_mode,revision)
            SELECT NEW.id,NEW.conversation_id,actor_id,profile_id,account_id,organisation_id,'JustChat','Auto',1
            FROM conversation_composer_options
            WHERE branch_id=NEW.parent_branch_id AND conversation_id=NEW.conversation_id AND action_mode='JustChat';
        END;

        CREATE TABLE IF NOT EXISTS message_bookmarks(
            id TEXT PRIMARY KEY,
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            message_id TEXT NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            label TEXT NOT NULL DEFAULT '',
            note TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ix_message_bookmarks_message ON message_bookmarks(message_id);

        CREATE TABLE IF NOT EXISTS shared_sessions(
            id TEXT PRIMARY KEY,
            conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            token_hash TEXT NOT NULL UNIQUE,
            bind_address TEXT NOT NULL,
            port INTEGER NOT NULL,
            state INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL,
            expires_at TEXT NOT NULL,
            stopped_at TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_shared_sessions_active ON shared_sessions(conversation_id, state, expires_at);

        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_branch_insert
        BEFORE INSERT ON conversation_branches
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=NEW.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_branch_update
        BEFORE UPDATE ON conversation_branches
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=OLD.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_branch_message_insert
        BEFORE INSERT ON conversation_branch_messages
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state s JOIN conversation_branches b ON b.conversation_id=s.conversation_id WHERE b.id=NEW.branch_id AND s.state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_branch_message_update
        BEFORE UPDATE ON conversation_branch_messages
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state s JOIN conversation_branches b ON b.conversation_id=s.conversation_id WHERE b.id=OLD.branch_id AND s.state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_turn_insert
        BEFORE INSERT ON conversation_turns
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=NEW.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_turn_update
        BEFORE UPDATE ON conversation_turns
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=OLD.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_version_insert
        BEFORE INSERT ON message_versions
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state s JOIN conversation_branches b ON b.conversation_id=s.conversation_id WHERE b.id=NEW.branch_id AND s.state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_version_update
        BEFORE UPDATE ON message_versions
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state s JOIN conversation_branches b ON b.conversation_id=s.conversation_id WHERE b.id=OLD.branch_id AND s.state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_attachment_insert
        BEFORE INSERT ON message_attachments
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=NEW.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_attachment_update
        BEFORE UPDATE ON message_attachments
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=OLD.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_usage_insert
        BEFORE INSERT ON response_usage
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=NEW.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_draft_insert
        BEFORE INSERT ON conversation_drafts
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=NEW.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_draft_update
        BEFORE UPDATE ON conversation_drafts
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=OLD.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_bookmark_insert
        BEFORE INSERT ON message_bookmarks
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=NEW.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_bookmark_update
        BEFORE UPDATE ON message_bookmarks
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=OLD.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_share_insert
        BEFORE INSERT ON shared_sessions
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=NEW.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        CREATE TRIGGER IF NOT EXISTS conversation_safety_block_share_update
        BEFORE UPDATE ON shared_sessions
        WHEN EXISTS(SELECT 1 FROM conversation_safety_state WHERE conversation_id=OLD.conversation_id AND state=1)
        BEGIN SELECT RAISE(ABORT,'CONVERSATION_SAFETY_LOCKED'); END;
        """;
}
