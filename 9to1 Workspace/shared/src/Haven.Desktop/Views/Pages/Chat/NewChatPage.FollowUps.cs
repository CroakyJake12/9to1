using System.Text.Json;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    // Storage owns pending messages and their inline references. The decision to
    // continue belongs to one page, one Send, one selected branch and model.
    private sealed record QueueFlight(Task Send, OriginalConversationTarget Target, ConversationDraftWriteOwner Owner,
        ModelProviderIdentity Model, long Selection, ChatActionMode Mode, ConversationApprovalSnapshot Approval,
        string Payload);

    private sealed record QueueTransfer(ChatDraftQueueChange Change, OriginalConversationTarget Target,
        long Revision, string Text, Guid[] BeforeFiles, bool MovesDraft, MessageAttachment[] RestoredFiles);

    private bool _queueBusy;
    private QueueFlight? _queueFlight;
    private Task? _queueCompletedSend;

    private ConversationDraftWriteOwner? FollowUpOwner()
    {
        if (_disposed || _originalWork.IsRetiring || _conversation is not
            { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false, IsArchived: false } chat ||
            chat.SpaceId != SpaceRegistry.ChatSpaceId || chat.Id != OriginalDraftInputOwner.Id ||
            !HasSavedConversationRoute || !UsesExactOriginalDraftWrite(chat)) return null;
        lock (_originalDraftGate)
        {
            if (!_originalDraftBranches.TryGetValue(chat.Id, out var branch)) return null;
            return _originalDraftOwners.GetValueOrDefault((chat.Id, branch));
        }
    }

    private bool CanTransferDraft() => !_queueBusy && Volatile.Read(ref _contextCompactionInProgress) == 0 &&
        !IsSafetyLocked && !_choosingFiles && !SavedOrganisationPending &&
        Volatile.Read(ref _temporarySaveInProgress) == 0 && Volatile.Read(ref _originalDraftDetachInFlight) == 0 &&
        !_pendingInstructionPreservesDraft && _dual is not { IsActive: true } && !SameSteeringDraft() &&
        _appReferences.Count == 0 && WorkContext is null && !_restoreCatalogueWhenReady &&
        _attachedContext.Keys.All(key => key == "persisted-attachments") &&
        (_attachedImages.Count == 0 || _pendingAttachmentIds.Count != 0) &&
        _pendingAttachmentIds.SetEquals(_persistedAttachments.Select(file => file.Id)) &&
        _taskAttachments.Files.All(path => _attachmentSourcePaths.ContainsValue(path)) &&
        (_isSending || !HasAdmittedOriginalSend());

    private bool EmptyFollowUpTarget() => string.IsNullOrEmpty(_composerInput.Text) &&
        _pendingAttachmentIds.Count == 0 && _composerInput.InlineItems.Count == 0 &&
        _draftCatalogue is null && _activeAgent is null && _activeInstructions.Count == 0 && _taskAttachments.IsEmpty;

    private sealed class OrdinaryFollowUps(NewChatPage page) : IChatQueueActions
    {
        private string? _observed;
        private IReadOnlyList<ChatQueuedText> _items = [];
        private bool _invalid;
        internal string? Payload { get { _ = Entries; return _observed; } }

        public IReadOnlyList<ChatQueuedText> Entries
        {
            get
            {
                var raw = page.FollowUpOwner()?.QueuedMessagesJson;
                if (ReferenceEquals(raw, _observed)) return _items;
                _observed = raw;
                _invalid = false;
                try { _items = ChatDraftQueueChange.Read(raw); }
                catch (Exception error) when (error is JsonException or InvalidDataException)
                {
                    // Never replace an unreadable saved queue with an empty one.
                    _invalid = true;
                    _items = [];
                }
                return _items;
            }
        }

        public bool Busy => page._queueBusy;
        public bool Invalid { get { _ = Entries; return _invalid; } }
        public bool CanQueue => page.FollowUpOwner() is not null && page.CanTransferDraft() &&
            !string.IsNullOrWhiteSpace(page._composerInput.Text) && Entries.Count < ChatDraftQueueChange.Capacity && !_invalid;
        public bool CanRecover => page.CanTransferDraft() && page.EmptyFollowUpTarget() && !page._isSending;
        public bool WillContinue => page._queueFlight is { } flight && page.CurrentQueueFlight(flight);
        public ValueTask Queue() => ChangeCore("composer.queue", null);
        public ValueTask Change(string command, ChatQueuedText entry) => ChangeCore(command, entry);
        private ValueTask ChangeCore(string command, ChatQueuedText? entry) => new(page.RunChatOriginalAsync(() =>
            page.EditFollowUpsAsync(this, command, entry)));
    }

    private bool CurrentQueueFlight(QueueFlight flight, bool checkPayload = true) =>
        ReferenceEquals(_originalSend, flight.Send) && flight.Target == CaptureOriginalConversationTarget() &&
        ReferenceEquals(FollowUpOwner(), flight.Owner) && CanUseSelectedModel && _selectedModel?.ProviderIdentity == flight.Model &&
        _modelSelectionRevision == flight.Selection && EffectiveChatActionMode == flight.Mode &&
        _scene.ComposerSource.ConversationActions?.Current?.ApprovalPolicy == flight.Approval &&
        (!checkPayload || flight.Payload == flight.Owner.QueuedMessagesJson) &&
        _pendingInstruction is null && WorkContext is null &&
        !_safetyLocked && _dual is not { IsActive: true };

    private QueueFlight? ArmQueue(ConversationDraftWriteOwner writer, string? before, string after)
    {
        // An idle or restored item always needs the user's review. Adding a new
        // item cannot implicitly authorise dispatch of an earlier parked one.
        // Never implicitly resume file or specialist context under another turn.
        if (_pendingAttachmentIds.Count != 0 || _activeAgent is not null || _activeInstructions.Count != 0 ||
            _taskAttachments.Snapshot().ExplicitAppIds.Count != 0 ||
            !_isSending || _originalSend is not { IsCompleted: false } send ||
            _sendCancellation is not { IsCancellationRequested: false } || !CanUseSelectedModel ||
            _selectedModel?.ProviderIdentity is not { } model ||
            _scene.ComposerSource.ConversationActions?.Current?.ApprovalPolicy is not { SessionOnly: false } approval ||
            before is not null && (_queueFlight is not { } prior || !CurrentQueueFlight(prior))) return null;
        return new(send, CaptureOriginalConversationTarget(), writer, model, _modelSelectionRevision, EffectiveChatActionMode,
            approval, after);
    }

    private async Task EditFollowUpsAsync(OrdinaryFollowUps queue, string command, ChatQueuedText? item,
        QueueFlight? automatic = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_queueBusy || _safetyLocked || FollowUpOwner() is not { } writer) return;
        var original = RequireChatOriginal();
        if (automatic is not null)
        {
            // An edit in a second window can replace the policy during a long
            // response. Do not move text until the original revision is verified.
            if (_sessions.ConversationApprovalPolicies is not { } policies || !CurrentQueueFlight(automatic)) return;
            var current = await original.AwaitAsync(policies.ReadAsync(_conversation, original.Token));
            if (!original.IsPublicationCurrent || _queueBusy || !CurrentQueueFlight(automatic) ||
                current != automatic.Approval || !queue.CanRecover || !ReferenceEquals(writer, FollowUpOwner()))
            {
                if (original.IsPublicationCurrent)
                    original.RunAcceptedPublicationCallback(_scene.ComposerView.RefreshSurface);
                return;
            }
        }
        var target = CaptureOriginalConversationTarget();
        var before = queue.Payload;
        var items = queue.Entries.ToList();
        var text = _composerInput.Text ?? "";
        var replacement = text;
        var revision = Volatile.Read(ref _originalComposerRevision);
        var beforeFiles = _pendingAttachmentIds.Order().ToArray();
        var files = beforeFiles;
        var catalogue = _draftCatalogueOwner == _conversation.Id ? _draftCatalogue : null;
        MessageAttachment[] sources = [];
        Guid[] remove = [];
        var placing = command == "composer.queue";
        var restoring = command == "composer.followup-edit";
        if (placing)
        {
            if (!queue.CanQueue) return;
            // Only a complete live draft may transfer. Missing or disabled
            // references stay reviewable in their original saved draft.
            var current = DescribeDraftCatalogue();
            if (catalogue is not null && current != catalogue &&
                (ChatDraftCatalogue.Read(catalogue) is not { } saved ||
                    saved.Encode(text, files, _composerInput.InlineItems.Select(chip => chip.Position)) != current))
            {
                SetProjectionStatus("Review the saved attachments before queueing this draft.");
                return;
            }
            items.Add(new(Guid.NewGuid(), text)
            {
                CatalogueReferencesJson = current,
                AttachmentIds = beforeFiles.Length == 0 ? null : beforeFiles
            });
            replacement = "";
            files = [];
            catalogue = null;
        }
        else
        {
            var index = items.FindIndex(row => ReferenceEquals(row, item));
            if (index < 0) return;
            switch (command)
            {
                case "composer.followup-edit" when queue.CanRecover:
                    var selected = items[index];
                    replacement = selected.Text;
                    catalogue = selected.CatalogueReferencesJson;
                    files = selected.Files.ToArray();
                    if (files.Length > 0)
                    {
                        if (automatic is not null || _conversationProduction is null || _messageAttachments is null) return;
                        var available = await original.AwaitAsync(_conversationProduction.GetAttachmentsAsync(
                            _conversation.Id, null, original.Token));
                        if (!original.IsPublicationCurrent || !ReferenceEquals(writer, FollowUpOwner()) ||
                            target != CaptureOriginalConversationTarget() || !queue.CanRecover || before != queue.Payload ||
                            revision != Volatile.Read(ref _originalComposerRevision)) return;
                        sources = available.Where(file => files.Contains(file.Id) && file.MessageId is null &&
                            file.ConversationId == _conversation.Id && (file.BranchId is null || file.BranchId == writer.BranchId)).ToArray();
                        if (sources.Length != files.Length)
                        {
                            SetProjectionStatus("A queued file is unavailable. The follow-up is still saved.");
                            return;
                        }
                    }
                    items.RemoveAt(index);
                    break;
                case "composer.followup-remove":
                    remove = items[index].Files.ToArray();
                    items.RemoveAt(index);
                    break;
                case "composer.followup-earlier" when index > 0:
                    (items[index], items[index - 1]) = (items[index - 1], items[index]);
                    break;
                case "composer.followup-later" when index + 1 < items.Count:
                    (items[index], items[index + 1]) = (items[index + 1], items[index]);
                    break;
                default: return;
            }
        }
        var after = ChatDraftQueueChange.Encode(items);
        var planned = placing ? ArmQueue(writer, before, after!) : null;
        var transfer = new QueueTransfer(new(before, after), target, revision, text, beforeFiles, placing || restoring, sources);
        var mutation = CaptureOriginalDraftMutation(_conversation, replacement, files) with
        {
            QueueEdit = transfer,
            CatalogueReferences = catalogue,
            RemovePendingAttachmentIds = remove
        };
        if (!ReferenceEquals(writer, mutation.WriteOwner) || mutation.BranchId != writer.BranchId) return;
        _queueBusy = true;
        _queueFlight = null;
        _scene.ComposerView.RefreshSurface();
        try
        {
            await original.AwaitAsync(EnqueueOriginalDraftMutationAsync(mutation));
        }
        finally
        {
            _queueBusy = false;
            if (original.IsPublicationCurrent) original.RunAcceptedPublicationCallback(() =>
            {
                _scene.RefreshEmptyState();
                _scene.ComposerView.RefreshSurface();
            });
        }
        if (!original.IsPublicationCurrent || !ReferenceEquals(writer, FollowUpOwner()) || mutation.Conflict is not null) return;
        if (!mutation.WriteAcknowledged || writer.QueuedMessagesJson != after)
        {
            SetProjectionStatus("The queue changed. Review the saved draft before continuing.");
            return;
        }
        // The queue transaction is settled. The next Send owns its resulting
        // draft, not the transfer itself. Keep the same branch, writer and
        // acknowledgement, and never replace a newer editor snapshot.
        lock (_originalDraftGate)
        {
            if (ReferenceEquals(_originalDraftQueued, mutation) &&
                Volatile.Read(ref _originalComposerRevision) == transfer.Revision + 1)
                _originalDraftQueued = mutation with { QueueEdit = null, RemovePendingAttachmentIds = [] };
        }
        if (planned is not null && _isSending && _sendCancellation is { IsCancellationRequested: false } &&
            CurrentQueueFlight(planned)) _queueFlight = planned;
        if (automatic is not null && CurrentQueueFlight(automatic, checkPayload: false) && !_isSending &&
            _composerInput.Text == replacement && Volatile.Read(ref _originalComposerRevision) == transfer.Revision + 1 &&
            !HasAdmittedOriginalSend() && CanTransferDraft() && DescribeDraftCatalogue() == catalogue)
        {
            // Submission runs through the same draft, model, branch, Task and
            // permission checks as pressing Send. This original never joins itself.
            var nextSend = SubmitCurrentInstructionAsync();
            if (after is not null && ReferenceEquals(nextSend, _originalSend) && !nextSend.IsCompleted)
                _queueFlight = automatic with { Send = nextSend, Payload = after };
        }
        else
        {
            SetProjectionStatus(placing ? _queueFlight is null ? "Saved for later in this chat." : "Queued for the next turn." :
                restoring ? "Moved to the composer. Review before sending." : items.Count == 0 ? "Queue cleared." : "Queue updated.");
            if (placing || restoring) FocusComposer();
        }
        _scene.ComposerView.RefreshSurface();
    }

    // This runs as part of the ordered draft writer, before close can snapshot
    // the settled text. A newer editor revision always wins.
    private void AcknowledgeQueueEdit(OriginalDraftMutation mutation, QueueTransfer transfer)
    {
        if (CaptureOriginalConversationTarget() != transfer.Target ||
            Volatile.Read(ref _originalComposerRevision) != transfer.Revision ||
            _originalComposerText != transfer.Text || OriginalDraftInputOwner.Id != mutation.Target.Id) return;
        lock (_originalDraftGate)
        {
            if (_originalDraftBranches.GetValueOrDefault(mutation.Target.Id) != mutation.BranchId ||
                !ReferenceEquals(_originalDraftOwners.GetValueOrDefault((mutation.Target.Id, mutation.BranchId!.Value)),
                    mutation.WriteOwner)) return;
            if (!_pendingAttachmentIds.SetEquals(transfer.BeforeFiles)) return;
            Interlocked.Increment(ref _originalComposerRevision);
            if (!transfer.MovesDraft) return;
            // One acknowledged editor/queue swap, including the retirement
            // mirror when navigation has already withdrawn the text box.
            _originalComposerText = mutation.Content;
            _draftCatalogueOwner = mutation.Target.Id;
            _draftCatalogue = mutation.CatalogueReferences;
            _restoreCatalogueWhenReady = _draftCatalogue is not null;
            _pendingAttachmentIds.Clear();
            _pendingAttachmentIds.UnionWith(mutation.AttachmentIds);
        }
        if (_originalWork.IsRetiring || _disposed || _composerInput.Text != transfer.Text) return;
        _activeAgent = null;
        _activeInstructions.Clear();
        _taskAttachments.Clear();
        _attachmentSourcePaths.Clear();
        _persistedAttachments.Clear();
        _persistedAttachments.AddRange(transfer.RestoredFiles);
        _attachedImages.Clear();
        _attachedContext.Remove("persisted-attachments");
        _acceptedPersistedContextNeedsRefresh = transfer.RestoredFiles.Length != 0;
        PublishOriginalComposerText(mutation.Content, placeCaretAtEnd: true);
        RestoreInlinePositions(mutation.CatalogueReferences, mutation.Content);
        ResolveDraftCatalogue();
        RefreshAttachmentStatus();
        RefreshResponseControls();
    }

    private void ObserveQueueOutcome(bool completed)
    {
        if (_queueFlight is not { } flight || !ReferenceEquals(flight.Send, _originalSend)) return;
        _queueCompletedSend = completed ? flight.Send : null;
        if (!completed) _queueFlight = null;
    }

    private void ContinueQueuedMessage(Task settled)
    {
        if (_queueFlight is not { } flight || !ReferenceEquals(flight.Send, settled)) return;
        _queueFlight = null;
        var approved = ReferenceEquals(_queueCompletedSend, settled);
        _queueCompletedSend = null;
        if (approved && settled.IsCompletedSuccessfully && CurrentQueueFlight(flight) &&
            _scene.ComposerSource.PendingQueue is OrdinaryFollowUps { CanRecover: true } queue &&
            queue.Entries.FirstOrDefault() is { } next)
        {
            _ = RunChatOriginalAsync(() => EditFollowUpsAsync(queue, "composer.followup-edit", next, flight));
            return;
        }
        _scene.ComposerView.RefreshSurface();
    }
}
