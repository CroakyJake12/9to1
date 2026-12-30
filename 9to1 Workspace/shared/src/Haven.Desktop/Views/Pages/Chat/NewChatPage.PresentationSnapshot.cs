using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private RecoveredToolActivities _recoveredTools = RecoveredToolActivities.Empty;

    // Native persisted ordinary Chat uses the same original read owner as Team
    // Chat. Temporary history, canonical Tasks, other app-specific modes and
    // expressly injected legacy repositories retain their existing owners/contracts.
    private bool UsesSharedPersistedChatSnapshot(Conversation conversation) =>
        !conversation.IsTemporary && !conversation.IsArchived &&
        conversation.Mode == HavenMode.Chat && conversation.Kind == ConversationKind.Chat &&
        _conversationProduction is not null && _conversations is IConversationPresentationSnapshotRepository;

    private async Task<ConversationPresentationSnapshot> ReadOriginalPersistedChatSnapshotAsync(
        Conversation conversation, bool waitForDraftWrites)
    {
        var original = RequireChatOriginal();
        original.DemandPublication();
        if (!UsesSharedPersistedChatSnapshot(conversation))
            throw new InvalidOperationException("The original persisted Chat snapshot source is unavailable.");
        var target = CaptureOriginalConversationTarget();
        if (waitForDraftWrites)
        {
            // Retain the same original draft ordering before the transaction. Do not
            // restore text/attachments from an earlier unacknowledged composer write.
            Task? pending;
            lock (_originalDraftGate) pending = _originalDraftChain;
            if (pending is { IsCompleted: false }) await original.AwaitAsync(pending).ConfigureAwait(false);
        }
        original.DemandPublication();
        var reader = new ConversationPresentationReader(_conversations, _conversationProduction!);
        return await original.AwaitAsync(reader.ReadAsync(conversation,
            token => RevalidateOriginalPersistedChatAsync(conversation, target, original, token), original.Token)).ConfigureAwait(false);
    }

    private async Task<Conversation> RevalidateOriginalPersistedChatAsync(Conversation admitted,
        OriginalConversationTarget target, NewChatOriginalWorkLifetime.Original original, CancellationToken token)
    {
        original.DemandPublication();
        if (CaptureOriginalConversationTarget() != target || admitted.Id != target.ConversationId)
            throw new InvalidOperationException("The original Chat target changed before transcript publication.");
        var actual = await _conversations.GetAsync(admitted.Id, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The original persisted Chat is unavailable.");
        original.DemandPublication();
        if (CaptureOriginalConversationTarget() != target)
            throw new InvalidOperationException("The original Chat target changed while its transcript was being read.");
        ConversationPresentationReader.DemandSameScope(admitted, actual);
        return actual;
    }

    private Task DemandOriginalPersistedSnapshotCurrentAsync(
        ConversationPresentationSnapshot snapshot, Conversation conversation, bool requireDraftRevision = true)
    {
        var original = RequireChatOriginal();
        var target = CaptureOriginalConversationTarget();
        original.DemandPublication();
        if (!UsesSharedPersistedChatSnapshot(conversation))
            throw new InvalidOperationException("The original persisted Chat snapshot source changed.");
        var reader = new ConversationPresentationReader(_conversations, _conversationProduction!);
        return original.AwaitAsync(reader.DemandCurrentAsync(snapshot,
            token => RevalidateOriginalPersistedChatAsync(conversation, target, original, token), original.Token, requireDraftRevision));
    }
}
