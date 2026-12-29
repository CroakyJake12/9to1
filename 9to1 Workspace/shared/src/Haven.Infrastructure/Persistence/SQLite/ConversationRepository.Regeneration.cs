using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository : IOriginalChatReplyRepository
{
    public async Task<ChatCoordinationSnapshot> ReadExistingCoordinationAsync(ChatReplyReplacement target,
        CancellationToken token)
    {
        target.DemandOriginalPair();
        var view = target.Original;
        await using var db = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var tx = db.BeginTransaction(deferred: true);
        // Reading this operation must never initialise a new roster or import
        // legacy state. Require the actual previously initialised owner.
        await using (var existing = db.CreateCommand())
        {
            existing.Transaction = tx;
            existing.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='assistant_teams';";
            if (Coordination is null || await existing.ExecuteScalarAsync(token).ConfigureAwait(false) is null)
                throw new ConversationComposerOptionsConflictException();
        }
        await DemandOptionsScopeAsync(db, tx, view.Conversation, view.CurrentBranch, target.Actor, view.ComposerOptions!, token)
            .ConfigureAwait(false);
        var mode = await AssistantTeamStore.ReadCurrentAsync(db, tx, view.Conversation, view.CurrentBranch.Id, token)
            .ConfigureAwait(false);
        await tx.CommitAsync(token).ConfigureAwait(false);
        return mode;
    }

    /// <summary>Atomically prepare the exact final Single Model response for replacement.
    /// No new input, new branch or model dispatch is performed here.</summary>
    public async Task<ConversationBranch> PrepareHereAsync(ChatReplyReplacement target, ChatReplyVersionReceipt expected,
        Func<CancellationToken, Task<AuthenticatedResourceActor>> observeOwner, CancellationToken token)
    {
        target.DemandOriginalPair();
        var view = target.Original;
        var chat = view.Conversation;
        var branch = view.CurrentBranch;
        var turn = expected.Turn;
        if (turn.Id == Guid.Empty || turn.ConversationId != chat.Id || turn.BranchId != branch.Id ||
            turn.UserMessageId != target.Input.Id || turn.AssistantMessageId != target.Reply.Id ||
            !expected.Coordination.IsSingleModel || expected.Coordination.Conversation != chat ||
            expected.Coordination.BranchId != branch.Id || branch.UpdatedAt == DateTimeOffset.MaxValue)
            throw new ConversationComposerOptionsConflictException();

        // Only the original host and Home actor may be observed through this
        // callback. Every SQLite check below uses the same connection.
        async Task DemandExternalOwnerAsync()
        {
            token.ThrowIfCancellationRequested();
            if (await observeOwner(token).ConfigureAwait(false) != target.Actor)
                throw new ConversationComposerOptionsConflictException();
            token.ThrowIfCancellationRequested();
        }

        await DemandExternalOwnerAsync().ConfigureAwait(false);
        await using var db = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var tx = db.BeginTransaction(deferred: false);
        await DemandOptionsScopeAsync(db, tx, chat, branch, target.Actor, view.ComposerOptions!, token)
            .ConfigureAwait(false);
        var mode = await AssistantTeamStore.ReadCurrentAsync(db, tx, chat, branch.Id, token).ConfigureAwait(false);
        if (mode.Conversation != chat) throw new ConversationComposerOptionsConflictException();
        try { expected.Coordination.DemandSameRevision(mode); }
        catch (InvalidOperationException) { throw new ConversationComposerOptionsConflictException(); }

        var draft = await ConversationProductionRepository.ReadConversationDraftAsync(db, tx, chat.Id, branch.Id, token)
            .ConfigureAwait(false);
        var attachments = await ConversationProductionRepository.ReadConversationAttachmentsAsync(db, tx, chat.Id, null, token)
            .ConfigureAwait(false);
        if (draft != view.Draft || !attachments.OrderBy(item => item.Id).SequenceEqual(view.Attachments.OrderBy(item => item.Id)))
            throw new ConversationComposerOptionsConflictException();

        var messages = await ReadBranchMessagesAsync(db, tx, chat.Id, branch.Id, true, token).ConfigureAwait(false);
        var turns = await ConversationProductionRepository.ReadConversationTurnsAsync(db, tx, chat.Id, branch.Id, token)
            .ConfigureAwait(false);
        if (!messages.SequenceEqual(view.Messages) || turns.LastOrDefault() != turn ||
            turns.Count(item => item.UserMessageId == target.Input.Id || item.AssistantMessageId == target.Reply.Id) != 1)
            throw new ConversationComposerOptionsConflictException();

        var input = await ConversationProductionRepository.ReadCurrentMessageVersionAsync(db, tx, target.Input.Id, branch.Id, token)
            .ConfigureAwait(false);
        var reply = await ConversationProductionRepository.ReadCurrentMessageVersionAsync(db, tx, target.Reply.Id, branch.Id, token)
            .ConfigureAwait(false);
        if (input != expected.InputVersion || reply != expected.ReplyVersion)
            throw new ConversationComposerOptionsConflictException();

        // Deleting a turn cascades to its assignment receipts. A plain
        // reply label alone cannot prove that this turn has no worker history.
        await using (var assignment = db.CreateCommand())
        {
            assignment.Transaction = tx;
            assignment.CommandText = "SELECT 1 FROM chat_assignments WHERE turn_id=$turn LIMIT 1;";
            assignment.Parameters.AddWithValue("$turn", turn.Id.ToString("D"));
            if (await assignment.ExecuteScalarAsync(token).ConfigureAwait(false) is not null)
                throw new ConversationComposerOptionsConflictException();
        }

        await DemandExternalOwnerAsync().ConfigureAwait(false);
        await ConversationProductionRepository.AddVersionCoreAsync(db, tx, target.Reply.Id, branch.Id,
            MessageVersionKind.RecoverySnapshot, reply?.Content ?? target.Reply.Content,
            reply?.MetadataJson ?? target.Reply.MetadataJson, false, token).ConfigureAwait(false);
        var removed = await ConversationProductionRepository.RemoveBranchSuffixAsync(db, tx, branch.Id, target.Input.Id, token)
            .ConfigureAwait(false);
        // Refuse even a pre-existing unrelated orphan instead of cleaning up
        // another turn as a side effect of regenerating this response.
        if (removed != (1, 1)) throw new ConversationComposerOptionsConflictException();

        var stamp = DateTimeOffset.UtcNow;
        if (stamp <= branch.UpdatedAt) stamp = branch.UpdatedAt.AddTicks(1);
        await ConversationProductionRepository.SelectCurrentBranchAsync(db, tx, chat.Id, branch.Id, stamp, token)
            .ConfigureAwait(false);
        var branches = await ConversationProductionRepository.ReadConversationBranchesAsync(db, tx, chat.Id, token)
            .ConfigureAwait(false);
        var selected = branches.SingleOrDefault(item => item.IsCurrent);
        if (selected is null || selected != (branch with { UpdatedAt = stamp }))
            throw new ConversationComposerOptionsConflictException();

        await DemandExternalOwnerAsync().ConfigureAwait(false);
        await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return selected;
    }
}

public sealed partial class UsageTrackingConversationRepository : IOriginalChatReplyRepository
{
    public Task<ChatCoordinationSnapshot> ReadExistingCoordinationAsync(ChatReplyReplacement target,
        CancellationToken token) => inner.ReadExistingCoordinationAsync(target, token);

    public Task<ConversationBranch> PrepareHereAsync(ChatReplyReplacement target, ChatReplyVersionReceipt expected,
        Func<CancellationToken, Task<AuthenticatedResourceActor>> observeOwner, CancellationToken token) =>
        inner.PrepareHereAsync(target, expected, observeOwner, token);
}
