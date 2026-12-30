using Avalonia.Threading;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private sealed record FirstChatInput(PersistedChatInputIntent Intent, long Generation, EffortLevel Effort);

    // Only a plain unpublished Chat in the original Spaces host uses this
    // reservation. A selected catalogue tool is allowed. Files, app references,
    // specialist instructions and other lifecycles retain their existing send.
    private FirstChatInput? CaptureFirstChatInput(OriginalAcceptedSend accepted, Conversation chat,
        long generation, string prompt, ChatInlineInput? inline)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_enableFreshChatTemporaryLifecycle || _originalQuestionHost is not { } host ||
            chat is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsArchived: false, IsTemporary: false,
                IsPinned: false, ParentConversationId: null, CompactedAt: null, ContainerId: null, LessonId: null } ||
            chat.SpaceId != SpaceRegistry.ChatSpaceId || chat.CreatedAt != chat.UpdatedAt ||
            !_unpublishedFreshChat.TryGetValue(chat.Id, out var state) || state != FreshChatOwnership.Eligible ||
            !UsesExactOriginalDraftWrite(chat) || HasStarted || _temporaryAttachmentUse.ContainsKey(chat.Id) ||
            _activeAgent is not null || _activeInstructions.Count != 0 || _modeDefinition is not null ||
            _chatActionModeOverride is not null || _chatGenerativeUiResponseModeOverride is not null ||
            _chatOptions?.Conversation.Id == chat.Id || _registeredContextOverride is not null ||
            _pendingInstructionPreservesDraft || _scene.HasQueuedComposerMessages ||
            _taskAttachments.Files.Any() || _taskAttachments.Snapshot().ExplicitAppIds.Count != 0 ||
            _pendingAttachmentIds.Count != 0 || accepted.Consumed.AttachmentIds.Length != 0 ||
            _persistedAttachments.Count != 0 || _attachedImages.Count != 0 || _attachedContext.Count != 0 ||
            _appReferences.Count != 0 || WorkContext is not null)
            return null;

        if (_conversation != chat || _originalPresentationGeneration != generation ||
            StorageReviewActor is not { AccountId: null, OrganisationId: null } || CanReviewStorage?.Invoke() != true ||
            _originalWork.IsRetiring || _safetyLocked || _choosingFiles || SavedOrganisationPending ||
            accepted.Consumed.Content.Trim() != prompt || accepted.Consumed.Content != _composerInput.Text)
            throw new InvalidOperationException("The new chat or its draft changed. Check your message before sending.");
        lock (_originalDraftGate)
        {
            if (!OwnsUnpublishedInput(accepted, chat) || accepted.Revision != Volatile.Read(ref _originalComposerRevision))
                throw new InvalidOperationException("The original draft changed. Check your message before sending.");
        }

        // This is only a proposed title. Keep the visible page and history
        // unchanged until storage acknowledges the actual message and turn.
        var title = prompt.Length > 56 ? prompt[..(char.IsHighSurrogate(prompt[52]) ? 52 : 53)] + "…" : prompt;
        var intent = _sessions.ReserveFirstChatInput(_conversations, host.Source, chat with { Title = title }, prompt, inline);
        return new(intent, generation, _effortOverride ?? _preferences.DefaultEffort);
    }

    // Called under the original draft lock. Later edits can have a newer
    // revision, but never replace this send's consumed object or writer.
    private bool OwnsUnpublishedInput(OriginalAcceptedSend accepted, Conversation chat) =>
        accepted.InputFence is { } fence && ReferenceEquals(_originalInputDraftFence, fence) &&
        ReferenceEquals(fence.Consumed, accepted.Consumed) && accepted.Target == chat &&
        accepted.Consumed.Target == chat && accepted.Consumed is
            { LocallyMinted: true, WriteOwner: null, ResolvedBranchId: null, Conflict: null } &&
        _locallyMintedDraftIdentities.Contains(chat.Id) && !_originalDraftBranches.ContainsKey(chat.Id) &&
        _unpublishedFreshChat.TryGetValue(chat.Id, out var state) && state == FreshChatOwnership.Eligible;

    private bool BindCommittedFirstChat(OriginalAcceptedSend accepted, FirstChatInput first,
        PersistedChatInputReceipt receipt)
    {
        var chat = receipt.Conversation;
        var branch = receipt.BranchId;
        var key = (Conversation: chat.Id, Branch: branch);
        ConversationPresentationReader.DemandSameScope(accepted.Target, chat);
        if (branch != first.Intent.BranchId || receipt.TurnId == Guid.Empty ||
            chat != (first.Intent.Conversation with { UpdatedAt = chat.UpdatedAt }) ||
            receipt.Message.Content != accepted.Consumed.Content.Trim() || receipt.AttachmentIds.Count != 0)
            throw new InvalidOperationException("The committed message belongs to another Chat input.");

        // The first transaction proved there was no earlier draft. Establish
        // that exact baseline before releasing the normal input fence, even
        // when retirement has already suppressed publication to this page.
        var owner = new ConversationDraftWriteOwner(chat, branch, expected: null);
        lock (_originalDraftGate)
        {
            if (!OwnsUnpublishedInput(accepted, accepted.Target) ||
                _originalDraftOwners.ContainsKey(key) || _mintedDraftOwners.ContainsKey(key) ||
                !_unpublishedFreshChat.TryRemove(new KeyValuePair<Guid, FreshChatOwnership>(chat.Id, FreshChatOwnership.Eligible)))
                throw new InvalidOperationException("The first message was saved but its draft changed. Reopen Chat.");
            accepted.Consumed.BindResolvedBranch(branch);
            accepted.Consumed.WriteOwner = owner;
            _originalDraftBranches.Add(chat.Id, branch);
            _originalDraftOwners.Add(key, owner);
            _mintedDraftOwners.Add(key, owner);
            _locallyMintedDraftIdentities.Remove(chat.Id);
            Interlocked.Increment(ref _originalDraftWriteVersion);
            return true;
        }
    }

    private void PublishCommittedFirstChat(OriginalAcceptedSend accepted, FirstChatInput first,
        PersistedChatInputReceipt receipt)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_originalPresentationGeneration != first.Generation || _conversation.Id != receipt.Conversation.Id) return;
        lock (_originalDraftGate)
        {
            if (_originalDraftBranches.GetValueOrDefault(_conversation.Id) != receipt.BranchId ||
                !ReferenceEquals(_originalDraftOwners.GetValueOrDefault((_conversation.Id, receipt.BranchId)),
                    accepted.Consumed.WriteOwner)) return;
            _conversation = receipt.Conversation;
            if (_originalDraftInputOwner?.Id == _conversation.Id) _originalDraftInputOwner = _conversation;
        }

        // Edits made before this chat became durable deliberately skipped
        // autosave. Hand the latest exact input to the existing ordered writer.
        if (OriginalDraftInputOwner.Id == _conversation.Id &&
            Volatile.Read(ref _originalComposerRevision) != accepted.Revision)
            _ = EnqueueOriginalDraftMutationAsync(CaptureOriginalDraftTransition().Outgoing);
        ConversationStateChanged?.Invoke(this, EventArgs.Empty);
    }
}
