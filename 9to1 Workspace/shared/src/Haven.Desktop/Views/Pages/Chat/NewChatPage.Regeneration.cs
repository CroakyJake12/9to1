using Avalonia.Threading;
using Haven.Application;
using HavenOS.Apps.Spaces.Chat;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private sealed record OriginalResponseRegeneration(Guid BranchId, ChatMessage UserInput, ModelDescriptor Model,
        IReadOnlyList<string>? Images, IReadOnlyList<string> AttachmentContext, string[]? TranslationTargets = null);

    private async Task RegenerateResponseOriginalBodyAsync(Conversation originalConversation, long originalGeneration,
        ChatMessage message, ResponseRegenerationMode requestedMode)
    {
        RequireChatOriginal().AllowsSourceContextTransition = false;
        RequireChatOriginal().BindPublicationGuard(() => _conversation.Id == originalConversation.Id && _originalPresentationGeneration == originalGeneration);
        DemandOriginalChatPublication();
        if (_isSending || Volatile.Read(ref _temporarySaveInProgress) != 0) return;
        if (!ChatTranscriptMetadata.AllowsSingleModelRetry(message))
        {
            SetProjectionStatus("Send a new message to the team to request another reply.");
            return;
        }
        var failedTurnRetry = message.Role == MessageRole.User;
        if (!MayOrganizeSavedChat(failedTurnRetry ? "retry a failed response" : "regenerate a saved response")) return;
        if (originalConversation.Mode == HavenMode.Tasks && !failedTurnRetry)
        {
            SetProjectionStatus("Use the original task's recovery controls to continue its work.");
            return;
        }
        if (_dual is { IsActive: true })
        {
            SetProjectionStatus(failedTurnRetry
                ? "Turn off comparison before retrying this response."
                : "Turn off comparison before regenerating a saved response.");
            return;
        }
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync(failedTurnRetry ? "chat.send" : "chat.regenerate"))) return;
        if (!CanUseSelectedModel)
        {
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() => SetModelGateStatus(failedTurnRetry
                ? "Choose an available model before retrying this response."
                : "Choose an available model before regenerating this response.")));
            return; // Never queue the old input as a new composer submission.
        }
        var admittedModel = _selectedModel!;
        try
        {
            if (failedTurnRetry)
            {
                // Retry the latest committed user turn after a failed response. The canonical
                // send path receives the SAME existing user input and current branch, so no
                // duplicate user message is appended; safety, the current model and permission
                // gates are revalidated by the original send below.
                if (_responseFailure is not { } failure || failure.ConversationId != originalConversation.Id ||
                    failure.UserMessageId != message.Id) return;
                var userIndex = _messages.FindIndex(item => item.Id == message.Id && item.Role == MessageRole.User);
                if (userIndex < 0) return;
                if (_messages.Skip(userIndex + 1).Any(item => item.Role == MessageRole.Assistant)) return;
                var userBranch = await AwaitChatOriginalAsync(EnsureAttachmentBranchAsync(RequireChatOriginal().Token))
                    ?? throw new InvalidOperationException("The conversation branch is unavailable for retrying this response.");
                var (userImages, userContext) = await AwaitChatOriginalAsync(ReadRegenerationAttachmentsAsync(message));
                await AwaitChatOriginalAsync(SubmitCurrentInstructionOriginalBodyAsync(originalConversation, originalGeneration,
                    message.Content, new(userBranch, message, admittedModel, userImages, userContext)));
                return;
            }
            var index = _messages.FindIndex(item => item.Id == message.Id && item.Role == MessageRole.Assistant);
            if (index < 0) return;
            var precedingUser = _messages.Take(index).LastOrDefault(item => item.Role == MessageRole.User)
                ?? throw new InvalidOperationException("This response has no preceding user message.");
            var isLatest = _messages.LastOrDefault(item => item.Role == MessageRole.Assistant)?.Id == message.Id;
            var mode = isLatest ? requestedMode : ResponseRegenerationMode.NewBranch;
            if (mode == ResponseRegenerationMode.NewBranch && _scene.HasQueuedComposerMessages)
            {
                await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
                    SetProjectionStatus("Send the queued messages on this branch before regenerating into a new branch. Your draft and queued messages have been retained.")));
                return;
            }
            if (mode == ResponseRegenerationMode.Here && _chatOptionsOwner is { } owner &&
                UsesSharedPersistedChatSnapshot(originalConversation))
            {
                await PrepareAndRegenerateHereAsync(owner, originalConversation, originalGeneration,
                    precedingUser, message, admittedModel);
                return;
            }
            var previousBranch = await AwaitChatOriginalAsync(EnsureAttachmentBranchAsync(RequireChatOriginal().Token));
            if (mode == ResponseRegenerationMode.NewBranch && _conversationProduction is null)
                throw new InvalidOperationException("Branch draft storage is unavailable; the current draft has been retained.");

            // These reads belong to the original input, not to attachments awaiting the NEXT send.
            var (images, attachmentContext) = await ReadRegenerationAttachmentsAsync(precedingUser);
            OriginalDraftTransition? outgoing = null;
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() => outgoing = CaptureOriginalDraftTransition()));
            var captured = outgoing ?? throw new InvalidOperationException("The outgoing branch draft could not be captured.");
            if (mode == ResponseRegenerationMode.NewBranch)
            {
                if (await AwaitChatOriginalAsync(TryFlushOriginalConversationDraftAsync(captured)) is not null) return;
            }
            else if (!await AwaitChatOriginalAsync(SavePendingAttachmentDraftAsync())) return;
            var branch = await AwaitChatOriginalAsync(_versioning.PrepareRegenerationAsync(
                originalConversation.Id, message.Id, isLatest, mode, RequireChatOriginal().Token));
            if (branch.Id == Guid.Empty || branch.ConversationId != originalConversation.Id)
                throw new InvalidOperationException("The regeneration owner returned a different conversation branch.");

            var changedBranch = previousBranch is { } previous && previous != branch.Id;
            if (changedBranch)
                await AdoptRegenerationBranchDraftAsync(originalConversation, previousBranch!.Value, branch.Id, captured);
            var persisted = await AwaitChatOriginalAsync(_conversations.GetMessagesAsync(originalConversation.Id, RequireChatOriginal().Token));
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
            {
                _messages.Clear();
                _messages.AddRange(persisted);
                RefreshMessages();
            }));
            await AwaitChatOriginalAsync(SubmitCurrentInstructionOriginalBodyAsync(originalConversation, originalGeneration,
                precedingUser.Content, new(branch.Id, precedingUser, admittedModel, images, attachmentContext,
                TranslationTargetsFor(message))));
            if (changedBranch && !_originalWork.IsRetiring)
                await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
                    SetProjectionStatus((string.IsNullOrWhiteSpace(_projectionStatus) ? string.Empty : _projectionStatus + " ") +
                        "Your previous draft and pending attachments remain on their original branch.")));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            RetainHandledOriginalChatCause(exception);
            Dispatcher.UIThread.Post(() => SetProjectionStatus(exception.Message));
        }
    }

    private async Task PrepareAndRegenerateHereAsync(ChatBranchOptionsOwner owner, Conversation conversation,
        long generation, ChatMessage input, ChatMessage reply, ModelDescriptor model)
    {
        var original = RequireChatOriginal();
        var token = original.Token;
        if (_versioning is not IOriginalChatReplyVersioning versioning ||
            _conversations is not IConversationPresentationSnapshotRepository reader ||
            !UsesExactOriginalDraftWrite(conversation) || !HasSavedConversationRoute ||
            CurrentHostedOptions() is not { } expected)
        {
            SetProjectionStatus("Reopen the saved chat before replacing this response.");
            return;
        }

        OriginalDraftTransition? opening = null;
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() => opening = CaptureOriginalDraftTransition()));
        var captured = opening ?? throw new InvalidOperationException("Could not capture the original draft.");
        var draft = captured.Outgoing;
        bool SamePresentation()
        {
            if (!original.IsPublicationCurrent || !OwnsHostedOptions(expected) || _isSending ||
                _dual is { IsActive: true } || !CanUseSelectedModel || !ReferenceEquals(_selectedModel, model) ||
                _originalPresentationGeneration != generation || _messages.Count < 2 ||
                _messages[^1] != reply || _messages[^2] != input ||
                draft.Target.Id != conversation.Id || draft.BranchId != expected.Branch.Id ||
                draft.WriteOwner is null || Volatile.Read(ref _originalDraftDetachInFlight) != 0) return false;
            var live = CaptureOriginalDraftTransition();
            return live.Revision == captured.Revision && live.ComposerText == captured.ComposerText &&
                live.Outgoing.BranchId == draft.BranchId && live.Outgoing.HasSameInputAs(draft);
        }
        Task<bool> StillDisplayedAsync() => Dispatcher.UIThread.InvokeAsync(SamePresentation).GetTask();

        // Save the actual next draft through its admitted owner, outside the
        // history writer. A refused or superseded draft is never silently adopted.
        var refusal = await AwaitChatOriginalAsync(HostedOptionsPort.AttemptAsync(async () =>
        {
            await owner.DemandCurrentAsync(expected, token);
            if (!await StillDisplayedAsync()) throw new ConversationComposerOptionsConflictException();
        }));
        if (refusal is not null) { SetProjectionStatus(refusal); return; }
        if (await AwaitChatOriginalAsync(TryFlushOriginalConversationDraftAsync(captured)) is not null) return;
        var displayed = await AwaitChatOriginalAsync(reader.ReadCurrentPresentationSnapshotAsync(
            conversation, expected.Branch, token));
        var desired = new ConversationDraftWriteValue(draft.Content, draft.AttachmentIds, draft.CatalogueReferences)
            { QueuedMessagesJson = draft.WriteOwner?.QueuedMessagesJson };
        if (!draft.WriteAcknowledged || draft.DraftCommitted != (displayed.Draft is not null) ||
            !ConversationDraftWriteValue.From(displayed.Draft).SameContent(desired) ||
            displayed.ComposerOptions != expected.Saved || !await StillDisplayedAsync())
        {
            SetProjectionStatus("The chat or draft changed. Reopen it before replacing this response.");
            return;
        }

        var (images, context) = await ReadRegenerationAttachmentsAsync(input);
        ConversationPresentationSnapshot? prepared = null;
        refusal = await AwaitChatOriginalAsync(HostedOptionsPort.AttemptAsync(async () =>
        {
            prepared = await owner.PrepareHereAsync(versioning, expected, displayed, input, reply,
                StillDisplayedAsync, token);
        }));
        if (refusal is not null) { SetProjectionStatus(refusal); return; }
        var result = prepared ?? throw new InvalidOperationException("The prepared reply has no branch receipt.");
        var published = false;
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
        {
            if (!SamePresentation()) return;
            RestoreHostedOptions(result);
            _messages.Clear();
            _recoveredTools = result.RecoveredTools;
            _messages.AddRange(result.Messages);
            RefreshMessages();
            published = true;
        }));
        if (!published) { SetProjectionStatus("Reopen the chat to check the prepared response."); return; }
        await AwaitChatOriginalAsync(SubmitCurrentInstructionOriginalBodyAsync(conversation, generation,
            input.Content, new(result.CurrentBranch.Id, input, model, images, context, TranslationTargetsFor(reply))));
    }

    private async Task<(IReadOnlyList<string>? Images, IReadOnlyList<string> Context)> ReadRegenerationAttachmentsAsync(ChatMessage input)
    {
        if (_conversationProduction is null) return (null, []);
        var attachments = await AwaitChatOriginalAsync(_conversationProduction.GetAttachmentsAsync(
            input.ConversationId, input.Id, RequireChatOriginal().Token));
        if (attachments.Any(item => item.ConversationId != input.ConversationId || item.MessageId != input.Id))
            throw new InvalidOperationException("The original input's attachment identities could not be confirmed.");
        if (attachments.Count == 0) return (null, []);
        if (_messageAttachments is null)
            throw new InvalidOperationException("The original attachment service is unavailable for regeneration.");
        var context = await AwaitChatOriginalAsync(_messageAttachments.BuildPromptContextAsync(
            input.ConversationId, attachments.Select(item => item.Id).ToArray(), null, RequireChatOriginal().Token));
        var sections = new List<string>();
        if (!string.IsNullOrWhiteSpace(context.ExtractedText)) sections.Add(context.ExtractedText);
        if (context.Notices.Count > 0) sections.Add("Attachment processing:\n" + string.Join("\n", context.Notices));
        return (context.ImageBase64.Count == 0 ? null : context.ImageBase64.ToArray(), sections);
    }

    private async Task AdoptRegenerationBranchDraftAsync(Conversation conversation, Guid previousBranchId, Guid branchId,
        OriginalDraftTransition captured)
    {
        // The existing branch policy saves the outgoing draft and restores the target branch's
        // own draft. It never moves pending attachments or retires them as regenerated input.
        var adopted = false;
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
        {
            if (Volatile.Read(ref _originalComposerRevision) != captured.Revision ||
                !string.Equals(_composerInput.Text, captured.ComposerText, StringComparison.Ordinal) ||
                !_pendingAttachmentIds.SetEquals(captured.Outgoing.AttachmentIds)) return;
            ClearOriginalComposerDraft();
            ClearPendingPersistedAttachmentsFromComposer();
            RememberOriginalDraftBranch(conversation.Id, branchId);
            _originalDraftRestoreConversationId = conversation.Id;
            _originalDraftRestoreRevision = Volatile.Read(ref _originalComposerRevision);
            adopted = true;
        }));
        if (!adopted)
        {
            // A newer edit still belongs to the outgoing branch. Preserve the prepared branch,
            // restore the original selection and keep the live draft instead of moving its ownership.
            await AwaitChatOriginalAsync(_conversationProduction!.SetCurrentBranchAsync(
                conversation.Id, previousBranchId, RequireChatOriginal().Token));
            throw new InvalidOperationException("The draft or attachments changed while preparing the new branch. Your original input and the prepared branch were retained; regenerate again when ready.");
        }
        await AwaitChatOriginalAsync(LoadPendingPersistedAttachmentsAsync(conversation));
        RefreshAttachmentStatus();
    }
}
