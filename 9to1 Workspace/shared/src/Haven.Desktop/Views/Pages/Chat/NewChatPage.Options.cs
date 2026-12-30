using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private sealed class NativeConversationOptions(NewChatPage page) : IChatComposerConversationActions
    {
        private sealed record CompactionObservation(long Epoch, OriginalConversationTarget Target,
            Conversation Conversation, ChatMessage[] History, int IncludedMessages);
        private CompactionObservation? _compactionObservation;
        private long _observationEpoch;
        private sealed record ApprovalObservation(OriginalConversationTarget Target, Guid ConversationId,
            bool Temporary, ConversationApprovalSnapshot Snapshot);
        private ApprovalObservation? _approvalObservation;
        private long _approvalEpoch;

        internal async Task ObserveApprovalOriginalAsync()
        {
            var epoch = Interlocked.Increment(ref _approvalEpoch);
            var policy = page._sessions.ConversationApprovalPolicies;
            var conversation = page._conversation;
            var target = page.CaptureOriginalConversationTarget();
            if (policy is null || conversation.Mode != HavenMode.Chat ||
                conversation.Kind != ConversationKind.Chat || conversation.IsArchived)
            {
                _approvalObservation = null;
                return;
            }
            var value = await page.AwaitChatOriginalAsync(policy.ReadAsync(conversation, page.RequireChatOriginal().Token));
            if (epoch != Volatile.Read(ref _approvalEpoch) || target != page.CaptureOriginalConversationTarget() ||
                page._conversation.Id != conversation.Id || page._conversation.IsTemporary != conversation.IsTemporary)
                return;
            _approvalObservation = new(target, conversation.Id, conversation.IsTemporary, value);
            page.RefreshResponseControls();
        }

        private ConversationApprovalSnapshot? ObservedApproval =>
            _approvalObservation is { } observation && observation.Target == page.CaptureOriginalConversationTarget() &&
            observation.ConversationId == page._conversation.Id && observation.Temporary == page._conversation.IsTemporary
                ? observation.Snapshot : null;

        public ValueTask SetApprovalPolicy(ConversationApprovalSnapshot expected, ConversationApprovalLevel level) =>
            new(page.RunChatOriginalAsync(async () =>
            {
                if (Current is not { CanChangeApprovalPolicy: true } || ObservedApproval != expected ||
                    page._sessions.ConversationApprovalPolicies is not { } policies)
                    throw new InvalidOperationException("The original conversation approval observation is no longer current.");
                var conversation = page._conversation;
                var target = page.CaptureOriginalConversationTarget();
                var epoch = Interlocked.Increment(ref _approvalEpoch);
                var saved = await page.AwaitChatOriginalAsync(policies.SetAsync(
                    conversation, expected, level, page.RequireChatOriginal().Token));
                if (epoch != Volatile.Read(ref _approvalEpoch) || target != page.CaptureOriginalConversationTarget() ||
                    page._conversation.Id != conversation.Id || page._conversation.IsTemporary != conversation.IsTemporary)
                    return;
                _approvalObservation = new(target, conversation.Id, conversation.IsTemporary, saved);
                page.RefreshResponseControls();
            }));

        public bool SupportsSavedApprovals => page._chatOptionsOwner is not null && page.CurrentHostedOptions() is not null &&
            page._sessions.ConversationApprovalPolicies?.DulchePolicy.CanManageSavedApprovals == true;

        public ValueTask<SavedApprovalCounts?> ManageApprovals(ConversationApprovalSnapshot expected, SavedApprovalAction action) =>
            new(page.RunChatOriginalAsync<SavedApprovalCounts?>(async () =>
            {
                if (IsBusy || Current is not { CanChangeApprovalPolicy: true } || ObservedApproval != expected ||
                    page._sessions.ConversationApprovalPolicies is not { } policies ||
                    page._chatOptionsOwner is not { } owner || page.CurrentHostedOptions() is not { } target) return null;
                var original = page.RequireChatOriginal();
                SavedApprovalCounts? result = null;
                await page.AwaitChatOriginalAsync(HostedOptionsPort.AttemptAsync(async () =>
                {
                    var principal = await owner.ReadApprovalOwnerAsync(target, original.Token);
                    original.DemandPublication();
                    if (!page.OwnsHostedOptions(target) || IsBusy || ObservedApproval != expected) return;
                    result = await policies.SavedApprovalsAsync(target.Conversation, expected, principal, action, original.Token);
                }));
                return page.OwnsHostedOptions(target) && ObservedApproval == expected ? result : null;
            }));

        private bool IsBusy => page.IsSending || page.HasAdmittedOriginalSend() ||
            Volatile.Read(ref page._temporarySaveInProgress) != 0 ||
            Volatile.Read(ref page._contextCompactionInProgress) != 0;

        private int? IncludedHistoryCount(bool temporary)
        {
            if (temporary) return page._messages.Count(message => !message.IsCompacted &&
                message.Role is MessageRole.User or MessageRole.Assistant);
            var rawCount = page._messages.Count(message => message.Role is MessageRole.User or MessageRole.Assistant);
            if (rawCount < 10) return rawCount;
            var observed = _compactionObservation;
            return observed is not null && observed.Epoch == Volatile.Read(ref _observationEpoch) &&
                observed.Target == page.CaptureOriginalConversationTarget() &&
                ReferenceEquals(observed.Conversation, page._conversation) &&
                observed.History.SequenceEqual(page._messages)
                ? observed.IncludedMessages : null;
        }

        private long InvalidateObservation()
        {
            var epoch = Interlocked.Increment(ref _observationEpoch);
            _compactionObservation = null;
            return epoch;
        }

        public ValueTask RefreshAsync()
        {
            var epoch = InvalidateObservation();
            return new(page.RunChatOriginalAsync(async () =>
            {
                await ObserveApprovalOriginalAsync();
                var conversation = page._conversation;
                var target = page.CaptureOriginalConversationTarget();
                var history = page._messages.ToArray();
                if (conversation.IsTemporary || conversation.Mode != HavenMode.Chat ||
                    conversation.Kind != ConversationKind.Chat || conversation.IsArchived ||
                    page._safetyLocked || IsBusy ||
                    history.Count(message => message.Role is MessageRole.User or MessageRole.Assistant) < 10 ||
                    page._conversations is not IConversationCompactionRepository ||
                    page._conversations is not IConversationPromptContextRepository source)
                    return;

                // Global IsCompacted flags cannot identify a branch's valid replacements.
                // Observe the same canonical prompt context the actual compaction owner reads.
                var context = await page.AwaitChatOriginalAsync(source.GetPromptContextAsync(
                    conversation.Id, page.RequireChatOriginal().Token));
                if (epoch != Volatile.Read(ref _observationEpoch) || IsBusy ||
                    target != page.CaptureOriginalConversationTarget() ||
                    !ReferenceEquals(conversation, page._conversation) ||
                    !history.SequenceEqual(page._messages) ||
                    context.ConversationId != conversation.Id || !context.OriginalMessages.SequenceEqual(history))
                    return;

                _compactionObservation = new(epoch, target, conversation, history,
                    context.Messages.Count(message => !message.IsCompacted &&
                        message.Role is MessageRole.User or MessageRole.Assistant));
            }));
        }

        public ChatComposerConversationOptions? Current
        {
            get
            {
                if (page._conversation.Mode != HavenMode.Chat || page._conversation.Kind != ConversationKind.Chat)
                    return null;
                var available = !page._disposed && !page._originalWork.IsRetiring && !page._safetyLocked &&
                    !page._conversation.IsArchived;
                var busy = IsBusy;
                var temporary = page._conversation.IsTemporary;
                var fresh = page._unpublishedFreshChat.ContainsKey(page._conversation.Id) &&
                    !page._startedTemporaryLifecycle.ContainsKey(page._conversation.Id) && page._messages.Count == 0;
                var showTemporary = temporary || page.CanStartTemporary();
                var history = IncludedHistoryCount(temporary);
                var supportsCompaction = temporary || page._conversations is IConversationCompactionRepository and IConversationPromptContextRepository;
                return new(temporary, available && !busy && showTemporary,
                    busy ? "Wait for the current response, save or compaction to finish." :
                    temporary ? "Turn off to save locally. This choice is final." :
                    !fresh ? "Your draft is already saved. Later messages stay in this session." :
                    "Keep messages in this session only.",
                    available && !busy && page.CanUseSelectedModel && supportsCompaction && history is >= 10,
                    busy ? "Wait for the current operation before compacting context." :
                    !page.CanUseSelectedModel ? "Choose an available model to compact context." :
                    !supportsCompaction ? "This conversation store cannot retain summaries with their original history." :
                    history is null ? "The current context has changed. Reopen Options to check this branch again." :
                    history < 10 ? "Available after 10 messages. The latest 6 stay in full." :
                    "Summarise older messages and keep the full history.",
                    temporary ? "Messages and summaries stay in this session until you explicitly save locally. Saving does not grant tools or transfer the chat." :
                    fresh ? "Regular drafts save automatically on this device. Choose Temporary before typing to keep a chat in this session only." :
                    "This conversation is saved locally. Compaction keeps the original messages available in history.",
                    SupportsApprovalPolicy: page._sessions.ConversationApprovalPolicies is not null,
                    ApprovalPolicy: ObservedApproval,
                    CanChangeApprovalPolicy: available && page._sessions.ConversationApprovalPolicies is not null)
                    { IsUnpublished = fresh && !temporary, ShowTemporary = showTemporary };
            }
        }

        public ValueTask SetTemporary(bool temporary) => new(page.RunChatOriginalAsync(() =>
        {
            if (Current?.CanChangeTemporary != true)
                throw new InvalidOperationException("The original chat can no longer change its Temporary setting.");
            return page.SetTemporaryOriginalBodyAsync(temporary);
        }));

        public ValueTask CompactContext() => new(page.RunChatOriginalAsync(() =>
        {
            if (Current?.CanCompactContext != true)
                throw new InvalidOperationException("The original chat can no longer compact context.");
            // Invalidate before the first source await. A held earlier observation cannot
            // re-enable this action, even when existing global flags do not change.
            InvalidateObservation();
            return page.CompactContextOriginalBodyAsync();
        }));
    }
}
