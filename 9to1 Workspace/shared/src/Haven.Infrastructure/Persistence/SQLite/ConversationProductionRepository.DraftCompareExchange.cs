using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ConversationProductionRepository
{
    public async Task<ConversationDraftWriteReceipt> CompareExchangeDraftAsync(ConversationDraftWriteRequest request,
        Func<CancellationToken, Task> demandExternalAdmission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(demandExternalAdmission);
        var admitted = request.Conversation;
        var expected = request.Expected;
        var desired = request.Desired;
        var branchId = request.BranchId;
        var changingQueue = desired.QueuedMessagesJson != expected?.QueuedMessagesJson;
        if (changingQueue)
        {
            if (admitted.Mode != HavenMode.Chat || admitted.Kind != ConversationKind.Chat ||
                admitted.SpaceId != SpaceRegistry.ChatSpaceId || admitted.IsTemporary || admitted.IsArchived)
                throw new InvalidOperationException("Pending Chat messages require a saved Chat branch.");
        }
        var ids = desired.AttachmentIds.ToArray();
        var remove = request.RemovePendingAttachmentIds.ToArray();
        var queued = changingQueue || ids.Length != 0 || remove.Length != 0
            ? ChatDraftQueueChange.PendingFiles(desired.QueuedMessagesJson) : [];
        // A queue change only moves existing branch-owned IDs between
        // slots or explicitly detaches them. It cannot introduce a file.
        if (changingQueue)
        {
            var saved = ConversationDraftWriteValue.From(expected);
            if (!saved.AttachmentIds.Concat(ChatDraftQueueChange.PendingFiles(saved.QueuedMessagesJson)).Order()
                .SequenceEqual(ids.Concat(queued).Concat(remove).Order()))
                throw new ConversationDraftConflictException();
        }
        if (queued.Intersect(ids.Concat(remove)).Any())
            throw new InvalidOperationException("A queued file cannot also belong to the current draft.");
        if (admitted.Id == Guid.Empty || admitted.IsTemporary || admitted.IsArchived ||
            branchId == Guid.Empty || expected is not null &&
            (expected.ConversationId != admitted.Id || expected.BranchId != branchId) ||
            ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length ||
            remove.Any(id => id == Guid.Empty || ids.Contains(id)) || remove.Distinct().Count() != remove.Length)
            throw new InvalidOperationException("The original draft or pending-attachment identity is invalid.");
        await demandExternalAdmission(cancellationToken).ConfigureAwait(false);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        // An immediate writer transaction, not a read followed by a second write.
        await using var transaction = connection.BeginTransaction(deferred: false);
        Conversation actual;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT * FROM conversations WHERE id=$id;";
            command.Parameters.AddWithValue("$id", admitted.Id.ToString());
            actual = (await ConversationRepository.ReadConversationsAsync(command, cancellationToken).ConfigureAwait(false)).SingleOrDefault()
                ?? throw new InvalidOperationException("The original persisted draft conversation is unavailable.");
        }
        ConversationPresentationReader.DemandSameScope(admitted, actual);
        var branches = await ReadConversationBranchesAsync(connection, transaction, actual.Id, cancellationToken).ConfigureAwait(false);
        var branch = branches.SingleOrDefault(item => item.Id == branchId);
        if (branch is null || branch.ConversationId != actual.Id || (changingQueue || remove.Length != 0) && !branch.IsCurrent)
            throw new InvalidOperationException("The original draft branch or pending attachment changed.");
        var current = await ReadConversationDraftAsync(connection, transaction, actual.Id, branchId, cancellationToken).ConfigureAwait(false);
        // An untouched stale view may leave without overwriting a newer draft, but
        // never receives the newer value or silently adopts its revision.
        var unchanged = ConversationDraftWriteValue.From(expected).SameContent(desired) && remove.Length == 0;
        if (unchanged && current != expected)
        {
            await demandExternalAdmission(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new(ConversationDraftWriteDisposition.UnchangedSuperseded, expected, []);
        }
        if (current != expected) throw new ConversationDraftConflictException();

        // Only an actual pending attachment owned by this exact branch (or legacy
        // unbound) can enter the draft or be removed. An accepted input claiming a
        // source before this transaction wins, without deleting/retargeting it.
        var attachments = await ReadConversationAttachmentsAsync(connection, transaction, actual.Id, null, cancellationToken).ConfigureAwait(false);
        if (ids.Concat(queued).Concat(remove).Any(id => !attachments.Any(item => item.Id == id && item.ConversationId == actual.Id &&
                item.MessageId is null && (item.BranchId is null || item.BranchId == branchId))))
            throw new InvalidOperationException("A pending attachment changed or is not owned by the original draft branch.");
        // An unchanged current draft is acknowledged only if its pending sources
        // are still actually owned. A superseded unchanged view above claims no
        // such receipt and exposes no newer row.
        if (unchanged)
        {
            await demandExternalAdmission(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new(ConversationDraftWriteDisposition.Unchanged, expected, []);
        }

        ConversationDraft? next = null;
        if (!desired.IsEmpty)
        {
            var now = DateTimeOffset.UtcNow;
            if (expected is not null && now <= expected.UpdatedAt) now = expected.UpdatedAt.AddTicks(1);
            next = new(actual.Id, branchId, desired.Content, JsonSerializer.Serialize(ids), now)
            { CatalogueReferencesJson = desired.CatalogueReferencesJson, QueuedMessagesJson = desired.QueuedMessagesJson };
        }
        await DeleteDraftCoreAsync(connection, transaction, actual.Id, branchId, cancellationToken).ConfigureAwait(false);
        if (next is not null)
            await InsertDraftAsync(connection, transaction, next, cancellationToken).ConfigureAwait(false);

        var removed = new List<Guid>();
        foreach (var id in remove)
        {
            // A legacy unbound attachment may be referenced from a different branch's
            // draft; detach from this draft but keep that other owner's source.
            await using var references = connection.CreateCommand();
            references.Transaction = transaction;
            references.CommandText = "SELECT attachment_ids_json,queued_messages_json FROM conversation_drafts WHERE conversation_id=$conversationId;";
            references.Parameters.AddWithValue("$conversationId", actual.Id.ToString());
            var inUse = false;
            await using (var rows = await references.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
                    if ((JsonSerializer.Deserialize<Guid[]>(rows.GetString(0)) ?? []).Contains(id) ||
                        !rows.IsDBNull(1) && ChatDraftQueueChange.PendingFiles(rows.GetString(1)).Contains(id)) inUse = true;
            if (inUse) continue;
            await using var deletion = connection.CreateCommand();
            deletion.Transaction = transaction;
            deletion.CommandText = """
                DELETE FROM message_attachments WHERE id=$id AND conversation_id=$conversationId AND message_id IS NULL
                  AND (branch_id IS NULL OR branch_id=$branchId);
                """;
            deletion.Parameters.AddWithValue("$id", id.ToString());
            deletion.Parameters.AddWithValue("$conversationId", actual.Id.ToString());
            deletion.Parameters.AddWithValue("$branchId", branchId.ToString());
            if (await deletion.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("The pending attachment changed before draft detachment.");
            removed.Add(id);
        }
        // Caller supplies only the original external Space/actor scope admission;
        // the conversation store checks and all mutations remain in this transaction.
        await demandExternalAdmission(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return new(ConversationDraftWriteDisposition.Committed, next, Array.AsReadOnly(removed.ToArray()));
    }
}
