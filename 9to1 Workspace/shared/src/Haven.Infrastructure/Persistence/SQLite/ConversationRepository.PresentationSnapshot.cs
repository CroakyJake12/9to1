using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository
{
    /// <summary>One actual SQLite read snapshot on the original repository. The
    /// currently admitted branch is checked INSIDE the deferred transaction, its
    /// authoritative sequence is read explicitly, and branch/attachment/draft readers
    /// use that same connection and transaction. No branch is created or written here.</summary>
    public async Task<ConversationPresentationSnapshot> ReadCurrentPresentationSnapshotAsync(
        Conversation admittedConversation, ConversationBranch expectedCurrentBranch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(admittedConversation);
        ArgumentNullException.ThrowIfNull(expectedCurrentBranch);
        if (admittedConversation.Id == Guid.Empty || admittedConversation.IsTemporary || admittedConversation.IsArchived ||
            expectedCurrentBranch.Id == Guid.Empty || expectedCurrentBranch.ConversationId != admittedConversation.Id ||
            !expectedCurrentBranch.IsCurrent)
            throw new InvalidOperationException("An admitted persisted conversation and exact current branch are required.");

        await ConversationProductionSchema.EnsureAsync(factory, cancellationToken).ConfigureAwait(false);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        // A deferred read transaction holds one coherent database view without
        // reserving a writer or manufacturing any conversation revision.
        await using var transaction = connection.BeginTransaction(deferred: true);
        Conversation actual;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT * FROM conversations WHERE id=$id;";
            command.Parameters.AddWithValue("$id", admittedConversation.Id.ToString());
            actual = (await ReadConversationsAsync(command, cancellationToken).ConfigureAwait(false)).SingleOrDefault()
                ?? throw new InvalidOperationException("The admitted persisted conversation is unavailable.");
        }
        ConversationPresentationReader.DemandSameScope(admittedConversation, actual);
        var branches = await ConversationProductionRepository.ReadConversationBranchesAsync(connection, transaction,
            actual.Id, cancellationToken).ConfigureAwait(false);
        var current = branches.SingleOrDefault(branch => branch.IsCurrent);
        if (current is null || current != expectedCurrentBranch)
            throw new InvalidOperationException("The admitted conversation branch or revision changed before its transcript read.");

        var messages = await ReadBranchMessagesAsync(connection, transaction, actual.Id, current.Id,
            includeCompacted: true, cancellationToken).ConfigureAwait(false);
        var recovered = await ReadOutstandingToolsAsync(connection, transaction, actual.Id, current.Id, messages, cancellationToken)
            .ConfigureAwait(false);
        var attachments = await ConversationProductionRepository.ReadConversationAttachmentsAsync(connection, transaction,
            actual.Id, null, cancellationToken).ConfigureAwait(false);
        var draft = await ConversationProductionRepository.ReadConversationDraftAsync(connection, transaction,
            actual.Id, current.Id, cancellationToken).ConfigureAwait(false);
        if (messages.Any(message => message.ConversationId != actual.Id) ||
            attachments.Any(attachment => attachment.ConversationId != actual.Id) ||
            branches.Any(branch => branch.ConversationId != actual.Id) ||
            draft is not null && (draft.ConversationId != actual.Id || draft.BranchId != current.Id))
            throw new InvalidOperationException("The original branch snapshot contains an unrelated record.");
        var options = actual is { Mode: HavenMode.Chat, Kind: ConversationKind.Chat }
            ? await ReadComposerOptionsAsync(connection, transaction, actual.Id, current.Id, cancellationToken).ConfigureAwait(false)
            : null;
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new(actual, current, Array.AsReadOnly(messages.ToArray()), Array.AsReadOnly(attachments.ToArray()),
            Array.AsReadOnly(branches.ToArray()), draft, CanonicalBranchSequence: true) { ComposerOptions = options, RecoveredTools = recovered };
    }
}
