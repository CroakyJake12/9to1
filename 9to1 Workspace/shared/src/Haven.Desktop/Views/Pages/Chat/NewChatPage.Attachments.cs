using System.Text.Json;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private readonly HashSet<Guid> _pendingAttachmentIds = [];

    private IReadOnlyList<ChatAttachmentChip> BuildAttachmentChips()
    {
        var chips = new List<ChatAttachmentChip>();
        chips.AddRange(_appReferences.Select(item =>
            new ChatAttachmentChip($"tab:{item.TabId:D}", item.Title, "file")));
        if (_activeAgent is { } agent)
            chips.Add(new ChatAttachmentChip($"agent:{agent.Id:D}", agent.Name, string.IsNullOrWhiteSpace(agent.IconKey) ? "agents" : agent.IconKey));
        chips.AddRange(_activeInstructions.Select(item =>
            new ChatAttachmentChip($"instruction:{item.Id:D}", PromptCatalog.DisplayName(item),
                PromptCatalog.ControlTitle(item) != null ? "plan" : "skills")));
        if (_messageAttachments is not null)
        {
            chips.AddRange(_persistedAttachments.Select(item =>
                new ChatAttachmentChip($"attachment:{item.Id:D}", item.OriginalName, AttachmentIconForKind(item.Kind))));
        }
        else
        {
            chips.AddRange(_taskAttachments.Files.Select(path =>
                new ChatAttachmentChip("file:" + path, Path.GetFileName(path), AttachmentIconForFile(path))));
        }
        if (_taskAttachments.Capabilities.Count > 0)
        {
            var current = ActiveCapabilitiesForCurrentChat().ToHashSet();
            var blocked = _scene.ComposerSource.ConversationActions?.Current?.ApprovalPolicy?.Level ==
                ConversationApprovalLevel.BlockAllActions;
            foreach (var item in _taskAttachments.Capabilities)
            {
                var enabled = !blocked && current.Contains(ActiveCapability.FromDefinition(item));
                chips.Add(new ChatAttachmentChip($"capability:{item.Id:D}",
                    enabled ? item.Name : $"{item.Name} · off", "plugin"));
            }
        }
        // A capability's implicit owning app is not a second user selection.
        var explicitApps = _taskAttachments.Snapshot().ExplicitAppIds;
        chips.AddRange(_taskAttachments.Apps.Where(item => explicitApps.Contains(item.Id)).Select(item =>
            new ChatAttachmentChip($"app:{item.Id:D}", ChatAttachmentMenu.AppLabel(item), ChatAttachmentMenu.AppIcon(item))));
        return chips;
    }

    private void OnAttachmentRemoveRequested(object? sender, string id)
    {
        if (_originalWork.IsRetiring) return;
        _ = RunChatOriginalAsync(() => OnAttachmentRemoveRequestedOriginalBodyAsync(sender, id));
    }

    private async Task OnAttachmentRemoveRequestedOriginalBodyAsync(object? sender, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var changed = false;
        if (TryReadGuid(id, "attachment:", out var attachmentId) && _messageAttachments is not null)
        {
            try
            {
                var owner = OriginalDraftInputOwner;
                if (UsesExactOriginalDraftWrite(owner))
                {
                    bool submitting;
                    lock (_originalDraftGate)
                        submitting = _originalInputDraftFence is { } fence &&
                            fence.Consumed.Target.Id == owner.Id && fence.Consumed.AttachmentIds.Contains(attachmentId);
                    if (submitting)
                    {
                        _scene.SetStatus("This attachment is part of the message being submitted. Wait for its input to settle before removing it.");
                        return;
                    }
                    if (!_pendingAttachmentIds.Remove(attachmentId))
                        throw new InvalidOperationException("Only an attached pending source of this composer can be removed.");
                    var detached = CaptureOriginalDraftMutation(owner,
                        _composerInput.Text, _pendingAttachmentIds) with
                    {
                        CatalogueReferences = DescribeDraftCatalogue(),
                        RemovePendingAttachmentIds = [attachmentId]
                    };
                    Interlocked.Increment(ref _originalDraftDetachInFlight);
                    try
                    {
                        await AwaitChatOriginalAsync(EnqueueOriginalDraftMutationAsync(detached));
                        detached.DemandNoConflict();
                        if (!detached.WriteAcknowledged)
                            throw new InvalidOperationException("The original pending attachment detach was not acknowledged.");
                    }
                    catch
                    {
                        // The original chip/source remains local on refusal. Do not
                        // restore it into a different conversation or branch.
                        lock (_originalDraftGate)
                            if (!detached.WriteAcknowledged && OriginalDraftInputOwner.Id == owner.Id &&
                                _originalDraftBranches.GetValueOrDefault(owner.Id) == (detached.ResolvedBranchId ?? detached.BranchId))
                                _pendingAttachmentIds.Add(attachmentId);
                        throw;
                    }
                    finally { Interlocked.Decrement(ref _originalDraftDetachInFlight); }
                }
                else await AwaitChatOriginalAsync(_messageAttachments.DeleteAsync(attachmentId, RequireChatOriginal().Token));
                changed = _persistedAttachments.RemoveAll(item => item.Id == attachmentId) > 0;
                _pendingAttachmentIds.Remove(attachmentId);
                if (_attachmentSourcePaths.Remove(attachmentId, out var sourcePath))
                    _taskAttachments.RemoveFile(sourcePath);
                await AwaitChatOriginalAsync(RefreshPersistedAttachmentPromptContextAsync());
                if (!UsesExactOriginalDraftWrite(owner) &&
                    !await AwaitChatOriginalAsync(SavePendingAttachmentDraftAsync())) return;
            }
            catch (ConversationDraftConflictException conflict)
            {
                // Exact CAS rejection is an expected, reversible local disposition.
                // The chip has been restored above; do not turn it into a fatal
                // original-lifetime close failure after the user resolves the draft.
                _scene.SetStatus("The attachment could not be removed: " + conflict.Message);
                return;
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                RetainHandledOriginalChatCause(exception);
                _scene.SetStatus("The attachment could not be removed: " + exception.Message);
                return;
            }
        }
        else if (id.StartsWith("file:", StringComparison.Ordinal))
        {
            var path = id[5..];
            changed = _taskAttachments.RemoveFile(path);
            if (changed)
            {
                _attachedImages.RemoveAll(item => item.Equals(path, StringComparison.OrdinalIgnoreCase));
                _attachedContext.Remove(path);
            }
        }
        else if (TryReadGuid(id, "tab:", out var tabId))
        {
            changed = _appReferences.RemoveAll(item => item.TabId == tabId) > 0;
            if (changed && WorkContext != null) WorkContextDetached = true;
        }
        else if (TryReadGuid(id, "capability:", out var capabilityId))
            changed = _taskAttachments.RemoveCapability(capabilityId);
        else if (TryReadGuid(id, "app:", out var appId))
            changed = _taskAttachments.RemoveApp(appId);
        else if (TryReadGuid(id, "instruction:", out var instructionId))
            changed = _activeInstructions.RemoveAll(item => item.Id == instructionId) > 0;
        else if (TryReadGuid(id, "agent:", out var agentId) && _activeAgent?.Id == agentId)
        {
            _activeAgent = null;
            changed = true;
        }

        if (!changed) return;
        RefreshAttachmentStatus();
        if (!id.StartsWith("file:", StringComparison.Ordinal))
            RememberDraftCatalogue(enqueue: !id.StartsWith("attachment:", StringComparison.Ordinal));
        RefreshResponseControls();
        _scene.SetDiagnostic("Attachment removed from this chat.");
        FocusComposer();
    }

    private Task LoadPendingPersistedAttachmentsAsync(Conversation conversation, ConversationPresentationSnapshot? presentation = null) =>
        RunChatNestedOriginalAsync(() => LoadPendingPersistedAttachmentsOriginalBodyAsync(conversation, presentation));

    private async Task LoadPendingPersistedAttachmentsOriginalBodyAsync(Conversation conversation, ConversationPresentationSnapshot? presentation)
    {
        if (presentation is null && UsesExactOriginalDraftWrite(conversation))
            presentation = await AwaitChatOriginalAsync(ReadOriginalPersistedChatSnapshotAsync(conversation, waitForDraftWrites: true));
        // The genuine newer composer revision wins over a held stored read. For
        // the shared persisted Chat path no stale attachment/catalogue restoration
        // should clear any newer owner's pending state either.
        if (presentation is not null &&
            (Volatile.Read(ref _originalComposerRevision) != _originalDraftRestoreRevision ||
             _conversation.Id != _originalDraftRestoreConversationId))
            return;

        void ClearPending()
        {
            _pendingAttachmentIds.Clear();
            _persistedAttachments.Clear();
            _attachmentSourcePaths.Clear();
        }
        if (presentation is null) ClearPending();
        if (_conversationProduction is null || conversation.IsTemporary) return;

        try
        {
            ConversationBranch branch;
            ConversationDraft? draft;
            IReadOnlyList<MessageAttachment>? snapshotAttachments = null;
            if (presentation is not null)
            {
                // Same transactional branch, messages, draft and attachment census
                // already read for the transcript. Revalidate its current revisions;
                // never independently find a different current branch for the draft.
                await AwaitChatOriginalAsync(DemandOriginalPersistedSnapshotCurrentAsync(presentation, conversation));
                branch = presentation.CurrentBranch;
                draft = presentation.Draft;
                snapshotAttachments = presentation.VisibleAttachments();
                if (Volatile.Read(ref _originalComposerRevision) != _originalDraftRestoreRevision ||
                    _conversation.Id != _originalDraftRestoreConversationId)
                    return;
                // Only this exact settled restore can clear the pending attachment
                // presentation. New input admitted while the snapshot waited wins.
                ClearPending();
            }
            else
            {
                // Original compatibility routes retain their existing draft read.
                Task? pendingDraftWrite;
                lock (_originalDraftGate) pendingDraftWrite = _originalDraftChain;
                if (pendingDraftWrite is { IsCompleted: false }) await pendingDraftWrite.ConfigureAwait(false);
                branch = await AwaitChatOriginalAsync(_conversationProduction.GetCurrentBranchAsync(conversation.Id, RequireChatOriginal().Token))
                         ?? await AwaitChatOriginalAsync(_conversationProduction.EnsureRootBranchAsync(conversation.Id, RequireChatOriginal().Token));
                RememberOriginalDraftBranch(conversation.Id, branch.Id);
                draft = await AwaitChatOriginalAsync(_conversationProduction.GetDraftAsync(conversation.Id, branch.Id, RequireChatOriginal().Token));
            }
            if (presentation is not null)
            {
                RememberOriginalDraftBranch(conversation.Id, branch.Id);
                if (UsesExactOriginalDraftWrite(conversation))
                    RememberOriginalDraftWriteOwner(presentation.Conversation, branch.Id, draft);
            }
            if (draft is null) return;

            // The SAME canonical draft owns text and pending attachments. Restore the text
            // before the attachment ids are consulted (a text-only draft has no ids), and only
            // when the user has not typed since this read began: a late restore must never
            // overwrite newer typing.
            RestoreOriginalDraftText(draft.Content);
            RestoreDraftCatalogue(draft);
            if (string.IsNullOrWhiteSpace(draft.AttachmentIdsJson)) return;

            Guid[] ids;
            try
            {
                ids = JsonSerializer.Deserialize<Guid[]>(draft.AttachmentIdsJson) ?? [];
            }
            catch (JsonException originalCaughtCause)
            {
                RetainHandledOriginalChatCause(originalCaughtCause);
                ids = [];
            }
            foreach (var id in ids.Where(id => id != Guid.Empty)) _pendingAttachmentIds.Add(id);
            if (_pendingAttachmentIds.Count == 0) return;

            var attachments = snapshotAttachments ??
                await AwaitChatOriginalAsync(_conversationProduction.GetAttachmentsAsync(conversation.Id, messageId: null, RequireChatOriginal().Token));
            _persistedAttachments.AddRange(attachments.Where(item => _pendingAttachmentIds.Contains(item.Id) &&
                (presentation is null || item.MessageId is null && (item.BranchId is null || item.BranchId == branch.Id))));
            _pendingAttachmentIds.IntersectWith(_persistedAttachments.Select(item => item.Id));
            await AwaitChatOriginalAsync(RefreshPersistedAttachmentPromptContextAsync());
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // An invalid receipt in the shared path must not publish a transcript
            // and a draft from different revisions. Retain the older compatibility
            // route's existing recoverable attachment status only for that route.
            if (presentation is not null) throw;
            RetainHandledOriginalChatCause(exception);
            _scene.SetStatus("Pending attachments could not be restored: " + exception.Message);
        }
    }

    private Task<Guid?> EnsureAttachmentBranchAsync(CancellationToken cancellationToken) => RunChatNestedOriginalAsync(() => EnsureAttachmentBranchOriginalBodyAsync(cancellationToken));

    private async Task<Guid?> EnsureAttachmentBranchOriginalBodyAsync(CancellationToken cancellationToken)
    {
        using var originalCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, RequireChatOriginal().Token);
        cancellationToken = originalCancellation.Token;
        if (_conversationProduction is null || _conversation.IsTemporary) return null;
        var target = _conversation;
        var branch = await AwaitChatOriginalAsync(_conversationProduction.GetCurrentBranchAsync(target.Id, cancellationToken))
                     ?? await AwaitChatOriginalAsync(_conversationProduction.EnsureRootBranchAsync(target.Id, cancellationToken));
        if (UsesExactOriginalDraftWrite(target))
        {
            lock (_originalDraftGate)
            {
                if (_originalDraftBranches.TryGetValue(target.Id, out var shownBranch))
                {
                    if (shownBranch != branch.Id)
                        throw new InvalidOperationException("The original composer branch changed. Reopen before attaching a file.");
                }
                else if (!_locallyMintedDraftIdentities.Contains(target.Id))
                    throw new InvalidOperationException("The original composer has no admitted branch. Reopen before attaching a file.");
            }
        }
        RememberOriginalDraftBranch(target.Id, branch.Id);
        return branch.Id;
    }

    private Task<bool> SavePendingAttachmentDraftAsync(CancellationToken cancellationToken = default) =>
        RunChatNestedOriginalAsync(() => SavePendingAttachmentDraftOriginalBodyAsync(cancellationToken));

    /// <summary>Enrols a current composer+attachment snapshot on the SAME keyed ordering chain
    /// every canonical draft mutation uses. Returns the chain tail, which is the durability
    /// acknowledgement for this exact snapshot.</summary>
    private async Task<bool> SavePendingAttachmentDraftOriginalBodyAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mutation = CaptureOriginalDraftMutation(OriginalDraftInputOwner, _composerInput.Text, _pendingAttachmentIds);
        await EnqueueOriginalDraftMutationAsync(mutation).ConfigureAwait(false);
        // Keep a typed conflict as the actual mutation's local refusal, not a
        // failed nested original. Every caller must stop its intended follow-on
        // branch/import publication on false. Real storage/authority failures
        // still throw and retain their original failure custody.
        return mutation.Conflict is null;
    }

    // ---- canonical conversation draft ---------------------------------------------------
    // ONE keyed ordering owner for every canonical draft mutation: text autosave, attachment
    // snapshot, transition flush, retirement flush and accepted-send retirement all enqueue
    // exact captured snapshots on one admitted chain and execute strictly in submission order.
    // A late older write can therefore never overwrite or remove newer user data. Mutations are
    // RAW page originals: durable local I/O joined by close, with no presentation publication
    // demand, so a completed write never fails after a target replacement or retirement.
    //
    // OWNERSHIP: unsent composer text belongs to a conversation, not to whichever target the
    // page currently displays. A replacement captures the OUTGOING owner at admission and only
    // commits ownership to the incoming conversation after that outgoing draft is genuinely
    // acknowledged AND the acknowledged text is no longer in the composer, so text typed while
    // a held flush is still pending is never autosaved under the incoming conversation id.
    private readonly object _originalDraftGate = new();
    /// <summary>The branch this page last resolved for each conversation's canonical draft. A
    /// snapshot carries it, so a DELAYED write cannot silently retarget a draft at whatever
    /// branch happens to be current when that write finally executes.</summary>
    private readonly Dictionary<Guid, Guid> _originalDraftBranches = [];
    private readonly Dictionary<(Guid Conversation, Guid Branch), ConversationDraftWriteOwner> _originalDraftOwners = [];
    private readonly Dictionary<(Guid Conversation, Guid Branch), ConversationDraftWriteOwner> _mintedDraftOwners = [];
    // Only locally minted identities may initialize an exact absent-draft baseline
    // without a prior stored snapshot. A reopened existing conversation never can.
    private readonly HashSet<Guid> _locallyMintedDraftIdentities = [];
    private int _originalDraftDetachInFlight;
    private long _originalComposerRevision;
    private long _originalDraftWriteVersion;
    /// <summary>The text the draft machinery last observed in the composer. Instruction
    /// invalidation is NOT a text edit: the same element also raises it for caret, focus, state
    /// and motion updates, so a text-change comparison is the only honest edit signal.</summary>
    private string _originalComposerText = string.Empty;
    /// <summary>The conversation that owns the composer's unsent text for draft purposes.</summary>
    private Conversation? _originalDraftInputOwner;
    private OriginalDraftMutation? _originalDraftQueued;
    private Task? _originalDraftChain;
    private Task? _originalDraftRetirementFlush;
    private bool _suppressOriginalDraftSave;
    /// <summary>True while the admitted send body sits between its own programmatic composer
    /// clear and its final restore/commit decision. That deliberate clear is not a deletion.</summary>
    private volatile bool _originalSendInFlight;
    private long _originalDraftRestoreRevision = -1;
    private Guid _originalDraftRestoreConversationId;

    // A departure receipt is issued only after the canonical branch draft was saved.
    // No draft contents, attachment paths or temporary identities enter tab metadata.
    internal Guid? SavedDepartureDraftId { get; private set; }

    private Conversation OriginalDraftInputOwner => _originalDraftInputOwner ?? _conversation;

    private sealed record OriginalDraftMutation(Conversation Target, string Content, Guid[] AttachmentIds, Guid? BranchId,
        string? CatalogueReferences = null, ConversationDraftWriteOwner? CapturedOwner = null, bool LocallyMinted = false)
    {
        // This is the destination of THIS mutation's actual canonical write, never a live
        // alias for whichever branch becomes current later. Access is under _originalDraftGate.
        public QueueTransfer? QueueEdit { get; init; }
        public bool PublishRegularDraft { get; set; }
        public bool NotifyCheckpoint { get; set; }
        public ConversationBranch? CreatedBranch { get; set; }
        public bool DraftCommitted { get; set; }
        public bool WriteAcknowledged { get; set; }
        public ConversationDraftWriteOwner? WriteOwner { get; set; } = CapturedOwner;
        public Guid[] RemovePendingAttachmentIds { get; init; } = [];
        public ConversationDraftConflictException? Conflict { get; set; }
        public OriginalInputDraftFence? InputFence { get; set; }
        public void DemandNoConflict() { if (Conflict is not null) throw Conflict; }
        public Guid? ResolvedBranchId { get; private set; } = BranchId;
        public void BindResolvedBranch(Guid branchId) => ResolvedBranchId = branchId;

        public bool HasSameInputAs(OriginalDraftMutation other) =>
            Target.Id == other.Target.Id && QueueEdit == other.QueueEdit &&
            string.Equals(Content, other.Content, StringComparison.Ordinal) &&
            AttachmentIds.SequenceEqual(other.AttachmentIds) &&
            string.Equals(CatalogueReferences, other.CatalogueReferences, StringComparison.Ordinal) &&
            RemovePendingAttachmentIds.SequenceEqual(other.RemovePendingAttachmentIds) &&
            (ReferenceEquals(WriteOwner, other.WriteOwner) || LocallyMinted && other.LocallyMinted &&
                (WriteOwner is null || other.WriteOwner is null));

        /// <summary>The exact accepted identity of one snapshot: owning conversation, text,
        /// captured attachment ids and captured branch. A later edit, a different attachment set,
        /// a different conversation or a different branch makes it false, so an accepted send can
        /// never retire a newer draft and equal text on a NEW branch never deduplicates onto the
        /// older branch's write. An unresolved destination is not evidence of equal branches;
        /// the owning write binds its snapshot to the branch it actually resolved.</summary>
        public bool SameAs(OriginalDraftMutation other) =>
            HasSameInputAs(other) &&
            ResolvedBranchId is { } branchId && other.ResolvedBranchId == branchId;
    }

    private sealed record OriginalDraftTransition(OriginalDraftMutation Outgoing, string ComposerText, long Revision,
        Task? QueueSettlement = null);

    // Committed receipt IDs are never pending again, including when the owning
    // UI retires before its local chip-removal callback can be shown.
    private readonly HashSet<Guid> _acceptedOriginalPersistedAttachmentIds = [];
    private bool _acceptedPersistedContextNeedsRefresh;

    private sealed class OriginalInputDraftFence(OriginalDraftMutation consumed, Task? priorDraftWrite)
    {
        public OriginalDraftMutation Consumed { get; } = consumed;
        public Task? PriorDraftWrite { get; } = priorDraftWrite;
        public TaskCompletionSource Settlement { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private OriginalInputDraftFence? _originalInputDraftFence;

    /// <summary>The exact canonical draft identity one admitted send consumed, captured at
    /// the instant of its programmatic clear.</summary>
    private sealed record OriginalAcceptedSend(Conversation Target, long Revision, OriginalDraftMutation Consumed,
        Task? DraftAcknowledgement, OriginalInputDraftFence? InputFence);

    private OriginalAcceptedSend CaptureOriginalAcceptedSend(Conversation target, long revision,
        string content, IEnumerable<Guid> attachmentIds, bool fencePersistedInput)
    {
        lock (_originalDraftGate)
        {
            var consumed = CaptureOriginalDraftMutation(target, content, attachmentIds);
            Task? sameDraft = null;
            if (_originalDraftQueued is { } queued && queued.HasSameInputAs(consumed) &&
                (consumed.ResolvedBranchId is null || queued.ResolvedBranchId == consumed.ResolvedBranchId))
            {
                // Share the EXACT pending write's identity and acknowledgement.
                consumed = queued;
                sameDraft = _originalDraftChain;
            }
            OriginalInputDraftFence? fence = null;
            if (fencePersistedInput)
            {
                if (_originalInputDraftFence is not null)
                    throw new InvalidOperationException("An earlier original input has not settled its attachment disposition.");
                // New local draft mutations may still be composed, but their
                // durable writes follow this input's bounded acceptance or refusal.
                _originalInputDraftFence = fence = new(consumed, _originalDraftChain);
            }
            return new(target, revision, consumed, sameDraft, fence);
        }
    }

    private void ReleaseOriginalInputDraftFence(OriginalAcceptedSend? accepted,
        IReadOnlyList<Guid>? actualClaimedIds = null)
    {
        if (accepted is null) return;
        lock (_originalDraftGate)
        {
            // A real accepted receipt can retire only its exact attachment IDs.
            if (actualClaimedIds is not null)
                _acceptedOriginalPersistedAttachmentIds.UnionWith(actualClaimedIds);
            if (accepted.InputFence is not { } fence) return;
            if (ReferenceEquals(_originalInputDraftFence, fence)) _originalInputDraftFence = null;
            fence.Settlement.TrySetResult();
        }
    }

    /// <summary>Captured at the instant of a real edit/transition: the composer text and pending
    /// attachment ids frozen against the exact conversation that owned them, together with the
    /// branch key this page had resolved for that conversation at capture time.</summary>
    private OriginalDraftMutation CaptureOriginalDraftMutation(Conversation target, string content, IEnumerable<Guid> attachmentIds)
    {
        lock (_originalDraftGate)
        {
            var known = _originalDraftBranches.TryGetValue(target.Id, out var branchId);
            var owner = known ? _originalDraftOwners.GetValueOrDefault((target.Id, branchId)) : null;
            return new(target, content ?? string.Empty, attachmentIds
                    .Where(id => !_acceptedOriginalPersistedAttachmentIds.Contains(id)).OrderBy(id => id).ToArray(),
                known ? branchId : null, _draftCatalogueOwner == target.Id ? _draftCatalogue : null,
                owner, _locallyMintedDraftIdentities.Contains(target.Id));
        }
    }

    private bool UsesExactOriginalDraftWrite(Conversation conversation) =>
        UsesSharedPersistedChatSnapshot(conversation) && _conversationProduction is IConversationDraftCompareExchangeRepository;

    private void RememberLocallyMintedDraftIdentity(Conversation conversation)
    {
        if (conversation.Mode != HavenMode.Chat || conversation.Kind != ConversationKind.Chat) return;
        lock (_originalDraftGate) _locallyMintedDraftIdentities.Add(conversation.Id);
    }

    private void RememberOriginalDraftWriteOwner(Conversation conversation, Guid branchId, ConversationDraft? expected)
    {
        if (!UsesExactOriginalDraftWrite(conversation)) return;
        lock (_originalDraftGate)
        {
            _locallyMintedDraftIdentities.Remove(conversation.Id);
            _originalDraftOwners[(conversation.Id, branchId)] = new(conversation, branchId, expected);
            Interlocked.Increment(ref _originalDraftWriteVersion);
        }
    }

    private void RememberOriginalDraftBranch(Guid conversationId, Guid branchId)
    {
        if (branchId == Guid.Empty) return;
        lock (_originalDraftGate) _originalDraftBranches[conversationId] = branchId;
    }

    /// <summary>The outgoing owner's exact unsent snapshot plus the composer revision it was
    /// captured at: the revision decides whether newer typing has since arrived.</summary>
    private OriginalDraftTransition CaptureOriginalDraftTransition()
    {
        var owner = OriginalDraftInputOwner;
        var composerText = _composerInput.Text ?? string.Empty;
        var revision = Volatile.Read(ref _originalComposerRevision);
        lock (_originalDraftGate)
        {
            // A departure cannot put the previous composer text back after an
            // acknowledged move. Join the already admitted transaction, even if
            // navigation withdraws the edit's optional UI publication.
            if (_queueBusy && _originalDraftChain is { } settlement &&
                _originalDraftQueued is { QueueEdit: { } edit } pending &&
                edit.Target == CaptureOriginalConversationTarget() && pending.Target.Id == owner.Id &&
                edit.Revision == revision && edit.Text == composerText &&
                _originalDraftBranches.GetValueOrDefault(owner.Id) == pending.ResolvedBranchId &&
                edit.BeforeFiles.SequenceEqual(_pendingAttachmentIds.Order()))
                return new(pending, composerText, revision, settlement);
            var mutation = CaptureOriginalDraftMutation(owner, composerText, _pendingAttachmentIds);
            return new(mutation, composerText, revision);
        }
    }

    private bool AcknowledgesDisplayedDraft(OriginalDraftTransition outgoing)
    {
        var revision = Volatile.Read(ref _originalComposerRevision);
        if (revision == outgoing.Revision && _composerInput.Text == outgoing.ComposerText) return true;
        return outgoing.QueueSettlement is { IsCompletedSuccessfully: true } &&
            outgoing.Outgoing is { WriteAcknowledged: true, QueueEdit: not null, Conflict: null } mutation &&
            revision == outgoing.Revision + 1 && _composerInput.Text == mutation.Content;
    }

    /// <summary>Commits draft-input ownership after a genuine transition acknowledgement. Only
    /// an EMPTY composer (the acknowledged text is gone) moves ownership to the incoming
    /// conversation; text that arrived during the transition keeps its real outgoing owner.</summary>
    private void CommitOriginalDraftTransitionOwnership(Conversation incoming, OriginalDraftTransition transition)
    {
        if (_conversation.Id != incoming.Id) return; // A newer selection already committed its own.
        _originalDraftInputOwner = string.IsNullOrEmpty(_composerInput.Text)
            ? incoming
            : transition.Outgoing.Target;
    }

    /// <summary>Acknowledges a transition's exact outgoing snapshot. While a send is in flight
    /// the composer is deliberately clear and the outcome is unknown, so the SAME committed-input
    /// acknowledgement owns that retirement instead of this flush deleting a draft the send may
    /// still have to restore.</summary>
    private async Task<ConversationDraftConflictException?> TryFlushOriginalConversationDraftAsync(OriginalDraftTransition transition)
    {
        if (transition.QueueSettlement is { } settlement)
        {
            await settlement.ConfigureAwait(false);
            return transition.Outgoing.Conflict ?? (transition.Outgoing.WriteAcknowledged
                ? null : new ConversationDraftConflictException());
        }
        if (_originalSendInFlight) return null;
        transition.Outgoing.PublishRegularDraft = true;
        await EnqueueOriginalDraftMutationAsync(transition.Outgoing).ConfigureAwait(false);
        return transition.Outgoing.Conflict;
    }

    private async Task FlushOriginalConversationDraftAsync(OriginalDraftTransition transition)
    {
        if (await TryFlushOriginalConversationDraftAsync(transition).ConfigureAwait(false) is { } conflict)
            throw conflict;
    }

    /// <summary>Retires the canonical draft of a GENUINELY COMMITTED input. Only the exact
    /// consumed identity may be retired: newer typing in the same conversation bumps the
    /// revision, and a newer text or attachment set makes the queued snapshot differ, so a newer
    /// draft (typed or attached while the response streamed) is always preserved.</summary>
    private async Task RetireCommittedSendDraftAsync(OriginalAcceptedSend accepted)
    {
        if (_conversationProduction is null || accepted.Target.IsTemporary) return;
        if (accepted.DraftAcknowledgement is { } acknowledgement)
            await RequireChatOriginal().AwaitAsync(acknowledgement).ConfigureAwait(false);
        if (accepted.Consumed.Conflict is not null) return; // Never retry a rejected owner's draft as a cleanup.
        // The pre-seal final-draft owner already waits for this send. It captures the settled
        // outcome; admitting or awaiting a new mutation here would join that owner back to self.
        lock (_originalDraftGate)
        {
            // A newer snapshot for the SAME conversation is newer user data: never retire it.
            if (_originalDraftQueued is { } queued && queued.Target.Id == accepted.Target.Id && !queued.SameAs(accepted.Consumed))
                return;
            // The composer may still own this conversation's text; newer typing there wins.
            if (OriginalDraftInputOwner.Id == accepted.Target.Id && Volatile.Read(ref _originalComposerRevision) != accepted.Revision)
                return;
            if (_draftCatalogueOwner == accepted.Target.Id && _draftCatalogue == accepted.Consumed.CatalogueReferences)
                ResetDraftCatalogue();
            if (_originalWork.IsRetiring) return;
        }
        // Keep the original accepted-input owner's exact baseline. A later other
        // view's draft cannot be retired merely because its conversation id matches.
        _ = EnqueueOriginalDraftMutationAsync(new OriginalDraftMutation(accepted.Target, string.Empty, [],
            accepted.Consumed.ResolvedBranchId, CapturedOwner: accepted.Consumed.WriteOwner, LocallyMinted: accepted.Consumed.LocallyMinted));
    }

    private Task EnqueueOriginalDraftMutationAsync(OriginalDraftMutation mutation)
    {
        if (_conversationProduction is null || mutation.Target.IsTemporary ||
            (!mutation.PublishRegularDraft && _unpublishedFreshChat.ContainsKey(mutation.Target.Id)))
            return Task.CompletedTask;
        lock (_originalDraftGate)
        {
            // Exact writes return their own acknowledged disposition. Do not
            // deduplicate a separate transition onto an unknown conflict outcome.
            if (!UsesExactOriginalDraftWrite(mutation.Target) && _originalDraftQueued is { } queued && queued.SameAs(mutation))
                return _originalDraftChain ?? Task.CompletedTask;
            if (_originalInputDraftFence is { } fence && fence.Consumed.Target.Id == mutation.Target.Id)
                mutation.InputFence = fence;
            _originalDraftQueued = mutation;
            Interlocked.Increment(ref _originalDraftWriteVersion);
            _originalDraftChain = AdmitOriginalDraftMutationAsync(_originalDraftChain, mutation);
            return _originalDraftChain;
        }
    }

    private Task AdmitOriginalDraftMutationAsync(Task? previous, OriginalDraftMutation mutation)
    {
        try
        {
            return _originalWork.RunAsync(original => WriteOriginalDraftInOrderAsync(original, previous, mutation));
        }
        catch (Exception error) when (_originalWork.IsOriginalAdmissionRefusal(error) || error is ObjectDisposedException)
        {
            // The refusal is retained by the lifetime ledger and reported at close. The snapshot
            // stays pending so the next admitted request retries it.
            _originalDraftQueued = null;
            return previous ?? Task.CompletedTask;
        }
    }

    private async Task WriteOriginalDraftInOrderAsync(
        NewChatOriginalWorkLifetime.Original original, Task? previous, OriginalDraftMutation mutation)
    {
        if (previous is not null)
        {
            // Strict ordering: this mutation cannot execute before an older one settles. EVERY
            // direct sibling of an older real failure stays exact on this original instead of
            // being reduced to the first observed exception.
            try { await previous.ConfigureAwait(false); }
            catch (Exception error) { original.Capture(previous, error); }
        }
        await WriteOriginalDraftAsync(mutation).ConfigureAwait(false);
        if (mutation.NotifyCheckpoint && mutation.DraftCommitted && !_originalWork.IsRetiring)
        {
            await Dispatcher.UIThread.InvokeAsync(() => original.RunAcceptedPublicationCallback(() =>
            {
                if (_conversation.Id != mutation.Target.Id || !HasSavedConversationRoute ||
                    OriginalDraftInputOwner.Id != mutation.Target.Id) return;
                if (mutation.CreatedBranch is not null && !HasStarted && mutation.Target == _conversation)
                    _firstDraftVisit = CaptureOriginalConversationTarget();
                if (mutation.CreatedBranch is { } branch && _chatOptionsOwner is not null && _chatOptions is null)
                    _chatOptions = new(_conversation, branch, ConversationComposerOptions.Initial(_conversation.Id, branch.Id));
                ConversationStateChanged?.Invoke(this, EventArgs.Empty);
                RefreshResponseControls();
            })).GetTask().ConfigureAwait(false);
        }
    }

    /// <summary>The ONE pre-seal flush owner shared by RequestRetirement and CloseAndDrainAsync.
    /// Repeated close requests share the SAME acknowledgement; no duplicate write and no new
    /// work after the permanent seal.</summary>
    private Task DemandOriginalDraftRetirementAsync()
    {
        lock (_originalDraftGate)
            if (_originalDraftRetirementFlush is { } existing) return existing;
        Task? inFlightSend;
        lock (_originalSendGate) inFlightSend = _originalSendInFlight ? _originalSend : null;
        // Already-published task follow-ups own accepted-versus-unsent outcomes too.
        // Capture only predecessors; the flush itself is never part of this join.
        if (CaptureNativeTaskFollowUpDraftJoin() is { } followUps)
            inFlightSend = inFlightSend is null ? followUps : Task.WhenAll(inFlightSend, followUps);
        lock (_originalDraftGate)
            return _originalDraftRetirementFlush ??= AdmitOriginalDraftRetirementAsync(inFlightSend);
    }

    private Task AdmitOriginalDraftRetirementAsync(Task? inFlightSend)
    {
        if (_conversationProduction is null) return _originalDraftChain ?? Task.CompletedTask;
        // Snapshot the EXACT predecessor BEFORE admission. The deferred body must never read the
        // mutable chain field: it is reassigned to the admitted task immediately after admission,
        // so a body that read the field could await its OWN task and deadlock retirement.
        var previous = _originalDraftChain;
        try
        {
            var admitted = _originalWork.RunAsync(original =>
                WriteOriginalDraftRetirementAsync(original, previous, inFlightSend));
            _originalDraftChain = admitted;
            return admitted;
        }
        catch (Exception error) when (_originalWork.IsOriginalAdmissionRefusal(error) || error is ObjectDisposedException)
        {
            // The refusal is retained by the lifetime ledger and reported by the SAME close; the
            // composer text is never presented as though it had been stored.
            return previous ?? Task.CompletedTask;
        }
    }

    /// <summary>Acknowledges the FINAL unsent state of this page before the permanent seal, on
    /// the SAME ordering chain. It first waits for an in-flight send to settle: that send's
    /// deliberate clear is not a deletion, a committed send retires its own draft, and a failed
    /// send has already put its unsent text back. The capture is therefore the real outcome, not
    /// a guess taken while the outcome was still unknown.</summary>
    private async Task WriteOriginalDraftRetirementAsync(
        NewChatOriginalWorkLifetime.Original original, Task? previous, Task? inFlightSend)
    {
        if (previous is not null)
        {
            try { await previous.ConfigureAwait(false); }
            catch (Exception error) { original.Capture(previous, error); }
        }
        if (inFlightSend is { IsCompleted: false })
        {
            try { await inFlightSend.ConfigureAwait(false); }
            catch (Exception error) { original.Capture(inFlightSend, error); }
        }
        // Read the page's authoritative observed-composer mirror (`_originalComposerText`) rather
        // than the live control: this retirement body runs on the background context where the
        // live TextBox may already be detached/closed, and the mirror survives teardown and is
        // kept current by every real edit and every programmatic publication.
        var final = CaptureOriginalDraftMutation(
            OriginalDraftInputOwner, CaptureNativeTaskRetirementDraftText(),
            _pendingAttachmentIds);
        final.PublishRegularDraft = true;
        await WriteOriginalDraftAsync(final).ConfigureAwait(false);
        final.DemandNoConflict();
        if (final.DraftCommitted && !final.Target.IsTemporary && final.Target.Id == ConversationId &&
            final.Target.SpaceId == _conversation.SpaceId && HasSavedConversationRoute)
            SavedDepartureDraftId = final.Target.Id;
    }

    /// <summary>The one canonical draft write. A durability write is a bounded local commit: it
    /// is not abandoned mid-write by retirement cancellation, and its real failure propagates
    /// rather than being swallowed or published as a false clean receipt. The branch key comes
    /// from the snapshot when this page had already resolved it, so a delayed write never
    /// retargets a draft at a branch that replaced it.</summary>
    private async Task WriteOriginalDraftAsync(OriginalDraftMutation mutation)
    {
        var target = mutation.Target;
        if (_conversationProduction is null || target.IsTemporary) return;
        // This is the original page's own input disposition only. No external
        // owner's later draft is read, rebased or overwritten.
        if (mutation.InputFence is { } inputFence)
            await inputFence.Settlement.Task.ConfigureAwait(false);
        if (_unpublishedFreshChat.TryGetValue(target.Id, out var fresh))
        {
            if (fresh != FreshChatOwnership.Eligible) return;
            // Only the regular checkpoint or an explicit departure may cross
            // this boundary. A Temporary transition that won first stays private.
            if (!mutation.PublishRegularDraft ||
                (mutation.AttachmentIds.Length == 0 && mutation.CatalogueReferences is null && string.IsNullOrWhiteSpace(mutation.Content))) return;
            if (!_unpublishedFreshChat.TryUpdate(target.Id, FreshChatOwnership.PublishingRegularDraft, FreshChatOwnership.Eligible))
                return; // The user changed the lifecycle before this storage command could own it.
            try
            {
                if (await _conversations.GetAsync(target.Id, CancellationToken.None).ConfigureAwait(false) is null)
                {
                    if (mutation.LocallyMinted && mutation.BranchId is null && mutation.AttachmentIds.Length == 0 &&
                        target.SpaceId is { } space && space != Guid.Empty && target.ParentConversationId is null &&
                        _conversationProduction.SupportsUnsentChatDraft && UsesExactOriginalDraftWrite(target))
                    {
                        await CreateFirstDraftAsync(mutation).ConfigureAwait(false);
                        return;
                    }
                    await _conversations.UpsertConversationAsync(target, CancellationToken.None).ConfigureAwait(false);
                }
                _unpublishedFreshChat.TryRemove(target.Id, out _);
            }
            catch
            {
                _unpublishedFreshChat.TryUpdate(target.Id, FreshChatOwnership.Eligible, FreshChatOwnership.PublishingRegularDraft);
                throw;
            }
        }
        var branchId = mutation.BranchId;
        if (UsesExactOriginalDraftWrite(target) && mutation.WriteOwner is null && !mutation.LocallyMinted)
            throw new InvalidOperationException("The original persisted composer has no admitted draft baseline. Reopen it before editing.");
        if (branchId is null)
        {
            var branch = await _conversationProduction.GetCurrentBranchAsync(target.Id, CancellationToken.None).ConfigureAwait(false);
            if (branch is null && (mutation.AttachmentIds.Length != 0 || mutation.CatalogueReferences is not null || !string.IsNullOrWhiteSpace(mutation.Content)))
                branch = await _conversationProduction.EnsureRootBranchAsync(target.Id, CancellationToken.None).ConfigureAwait(false);
            branchId = branch?.Id;
        }
        if (branchId is null) return;
        lock (_originalDraftGate)
        {
            // An old, explicitly captured outgoing branch can settle without
            // changing whichever branch the live presentation now owns.
            if (!UsesExactOriginalDraftWrite(target) || !_originalDraftBranches.ContainsKey(target.Id))
                RememberOriginalDraftBranch(target.Id, branchId.Value);
            // Bind THIS actual write, including an accepted send that captured its same input
            // before resolution. A newer queued mutation is a distinct object and stays intact.
            mutation.BindResolvedBranch(branchId.Value);
        }
        if (UsesExactOriginalDraftWrite(target) && _conversationProduction is IConversationDraftCompareExchangeRepository exact)
        {
            ConversationDraftWriteOwner owner;
            lock (_originalDraftGate)
            {
                // A later load may replace this key's owner; an admitted snapshot
                // MUST retain the owner it captured. Only a locally minted id may
                // join its own first unresolved canonical branch acknowledgement.
                if (mutation.WriteOwner is { } captured) owner = captured;
                else if (mutation.LocallyMinted)
                {
                    var key = (target.Id, branchId.Value);
                    if (!_mintedDraftOwners.TryGetValue(key, out owner!))
                        _mintedDraftOwners[key] = owner = new(target, branchId.Value, expected: null);
                    // A genuine later load replaces the live owner, not the
                    // already-admitted minted owner's baseline.
                    if (_locallyMintedDraftIdentities.Contains(target.Id))
                        _originalDraftOwners.TryAdd(key, owner);
                    mutation.WriteOwner = owner;
                }
                else throw new InvalidOperationException("The original persisted composer has no admitted draft baseline. Reopen it before editing.");
            }
            if (owner.Conversation.Id != target.Id || owner.BranchId != branchId.Value)
                throw new InvalidOperationException("The queued draft belongs to another original branch.");
            ConversationPresentationReader.DemandSameScope(owner.Conversation, target);
            try
            {
                // The existing ordered original lifetime already admitted this
                // local durability write (including exact outgoing/pre-seal writes).
                // Recheck durable scope inside the transaction; do not bind to the
                // currently selected page or grant any new resource access.
                Guid[] stillPending;
                lock (_originalDraftGate)
                    stillPending = mutation.AttachmentIds.Where(id => !_acceptedOriginalPersistedAttachmentIds.Contains(id)).ToArray();
                var receipt = await owner.CommitAsync(exact, mutation.Content, stillPending,
                    mutation.CatalogueReferences, preserveCatalogueReferences: false, mutation.RemovePendingAttachmentIds,
                    _ => Task.CompletedTask, _ => Task.CompletedTask, CancellationToken.None, mutation.QueueEdit?.Change)
                    .ConfigureAwait(false);
                if (mutation.QueueEdit is { } transfer)
                {
                    if (receipt.Disposition == ConversationDraftWriteDisposition.UnchangedSuperseded)
                        throw new ConversationDraftConflictException();
                    await Dispatcher.UIThread.InvokeAsync(() => AcknowledgeQueueEdit(mutation, transfer)).GetTask()
                        .ConfigureAwait(false);
                }
                mutation.WriteAcknowledged = true;
                mutation.DraftCommitted = receipt.Disposition != ConversationDraftWriteDisposition.UnchangedSuperseded &&
                    receipt.Draft is not null;
            }
            catch (ConversationDraftConflictException conflict)
            {
                mutation.Conflict = conflict;
                // Storage refusal is not a fake acknowledged draft. Background
                // autosaves keep the actual composer/chips and report the conflict;
                // departure awaits this exact mutation and refuses before sealing.
                if (!_originalWork.IsRetiring)
                    await InvokeOriginalChatUiAsync(() =>
                    {
                        bool same;
                        lock (_originalDraftGate)
                            same = OriginalDraftInputOwner.Id == target.Id &&
                                _originalDraftBranches.GetValueOrDefault(target.Id) == branchId.Value;
                        if (same) SetProjectionStatus(conflict.Message);
                    }).ConfigureAwait(false);
            }
            return;
        }
        if (mutation.AttachmentIds.Length == 0 && mutation.CatalogueReferences is null && string.IsNullOrWhiteSpace(mutation.Content))
        {
            await _conversationProduction.DeleteDraftAsync(target.Id, branchId.Value, CancellationToken.None).ConfigureAwait(false);
            return;
        }
        await _conversationProduction.SaveDraftAsync(
            new ConversationDraft(
                target.Id,
                branchId.Value,
                mutation.Content ?? string.Empty,
                JsonSerializer.Serialize(mutation.AttachmentIds),
                DateTimeOffset.UtcNow) { CatalogueReferencesJson = mutation.CatalogueReferences },
            CancellationToken.None).ConfigureAwait(false);
        mutation.DraftCommitted = true;
    }

    /// <summary>Publishes text into the composer as a PROGRAMMATIC publication, never as a user
    /// edit. The observed text is recorded immediately, so neither the synchronous invalidation
    /// raised by this setter nor a caret/focus/motion invalidation raised later on the same
    /// element (including a deferred raise from an enclosing update) is mistaken for typing.</summary>
    private void PublishOriginalComposerText(string text, bool placeCaretAtEnd)
    {
        _suppressOriginalDraftSave = true;
        try
        {
            _composerInput.Text = text;
            if (placeCaretAtEnd) _composerInput.PlaceCaretAtEnd();
        }
        finally { _suppressOriginalDraftSave = false; }
        _originalComposerText = text;
    }

    /// <summary>Restores canonical draft text only when the composer still carries the SAME edit
    /// revision and target the load admitted: newer typing (or another target) wins and a
    /// type-delete-back-to-empty is newer user intent, not a restore slot.</summary>
    private void RestoreOriginalDraftText(string content)
    {
        if (string.IsNullOrEmpty(content)) return;
        if (Volatile.Read(ref _originalComposerRevision) != _originalDraftRestoreRevision) return;
        if (_conversation.Id != _originalDraftRestoreConversationId) return;
        if (!string.IsNullOrEmpty(_composerInput.Text)) return;
        PublishOriginalComposerText(content, placeCaretAtEnd: true);
    }

    private void ClearOriginalComposerDraft()
    {
        if (string.IsNullOrEmpty(_composerInput.Text)) return;
        PublishOriginalComposerText(string.Empty, placeCaretAtEnd: false);
    }

    /// <summary>Publishes text into the composer without queueing an autosave: used by the
    /// send path to restore NOT-sent text after a refused admission, never to resurrect text
    /// that an accepted user message already owns.</summary>
    private void RestoreUnsentOriginalInstruction(string instruction)
    {
        if (string.IsNullOrEmpty(instruction) || !string.IsNullOrEmpty(_composerInput.Text)) return;
        PublishOriginalComposerText(instruction, placeCaretAtEnd: true);
    }

    private async Task AcknowledgeOriginalPersistedInputAttachmentsAsync(OriginalAcceptedSend accepted,
        PersistedChatInputReceipt receipt)
    {
        if (receipt.Conversation.Id != accepted.Target.Id || receipt.BranchId != accepted.Consumed.ResolvedBranchId ||
            !receipt.AttachmentIds.SequenceEqual(accepted.Consumed.AttachmentIds))
            throw new InvalidOperationException("The committed input does not own this original attachment snapshot.");
        ReleaseOriginalInputDraftFence(accepted, receipt.AttachmentIds);
        if (receipt.AttachmentIds.Count == 0) return;
        // This accepted callback is owned by the existing Send original. Closing
        // may suppress presentation, but the final draft still observes the
        // durable claimed identities recorded above.
        var original = RequireChatOriginal();
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
            original.RunAcceptedPublicationCallback(() =>
            {
                bool sameBranch;
                lock (_originalDraftGate)
                    sameBranch = OriginalDraftInputOwner.Id == accepted.Target.Id &&
                        _originalDraftBranches.GetValueOrDefault(accepted.Target.Id) == receipt.BranchId;
                if (!sameBranch) return;
                ClearAcceptedPersistedAttachmentsFromComposer(receipt.AttachmentIds);
                // A newer attachment set must never inherit the consumed
                // prompt context. Its own source is refreshed before sending.
                if (_persistedAttachments.Count > 0)
                {
                    _attachedImages.Clear();
                    _attachedContext.Remove("persisted-attachments");
                    _acceptedPersistedContextNeedsRefresh = true;
                }
            })).GetTask()).ConfigureAwait(false);
    }

    // Retained only for fresh/temporary, Tasks and injected compatibility paths
    // that have not yet adopted the exact original input transaction.
    private Task AssociatePendingAttachmentsWithUserMessageAsync(Guid userMessageId, OriginalAcceptedSend accepted, CancellationToken cancellationToken) =>
        accepted.Consumed.AttachmentIds.Length == 0 ? Task.CompletedTask :
            RunChatNestedOriginalAsync(() => AssociatePendingAttachmentsWithUserMessageOriginalBodyAsync(userMessageId, accepted, cancellationToken));

    private async Task AssociatePendingAttachmentsWithUserMessageOriginalBodyAsync(Guid userMessageId, OriginalAcceptedSend accepted, CancellationToken cancellationToken)
    {
        using var originalCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, RequireChatOriginal().Token);
        cancellationToken = originalCancellation.Token;
        if (_conversationProduction is null || accepted.Target.IsTemporary || userMessageId == Guid.Empty) return;

        // The EXACT ids the accepted send carried, captured before its response streamed: a newer
        // attachment set added since is never associated with an older user message. Draft
        // retirement is NOT done here: the genuine committed-input acknowledgement already
        // retired the consumed identity, and a late delete here would remove a newer draft.
        var acceptedIds = accepted.Consumed.AttachmentIds;
        if (acceptedIds.Length == 0) return;
        var attachments = await AwaitChatOriginalAsync(_conversationProduction.GetAttachmentsAsync(accepted.Target.Id, messageId: null, cancellationToken));
        var now = DateTimeOffset.UtcNow;
        foreach (var attachment in attachments.Where(item => acceptedIds.Contains(item.Id)))
        {
            await AwaitChatOriginalAsync(_conversationProduction.UpsertAttachmentAsync(
                attachment with { MessageId = userMessageId, UpdatedAt = now },
                cancellationToken));
        }
        ClearAcceptedPersistedAttachmentsFromComposer(acceptedIds);
    }

    /// <summary>Clears ONLY the accepted send's own pending attachments from the composer. A
    /// newer attachment set added while the response streamed stays intact. The consumed ids are
    /// the fence: the composer is cleared wholesale only when nothing newer was added.</summary>
    private void ClearAcceptedPersistedAttachmentsFromComposer(IReadOnlyList<Guid> acceptedIds)
    {
        if (acceptedIds.Count == _pendingAttachmentIds.Count && acceptedIds.All(_pendingAttachmentIds.Contains))
        {
            ClearPendingPersistedAttachmentsFromComposer();
            return;
        }
        foreach (var id in acceptedIds)
        {
            _pendingAttachmentIds.Remove(id);
            if (_attachmentSourcePaths.Remove(id, out var sourcePath)) _taskAttachments.RemoveFile(sourcePath);
        }
        _persistedAttachments.RemoveAll(item => acceptedIds.Contains(item.Id));
        RefreshAttachmentStatus();
    }

    private void ClearPendingPersistedAttachmentsFromComposer()
    {
        foreach (var path in _taskAttachments.Files.ToArray()) _taskAttachments.RemoveFile(path);
        _pendingAttachmentIds.Clear();
        _persistedAttachments.Clear();
        _attachmentSourcePaths.Clear();
        _attachedImages.Clear();
        _attachedContext.Remove("persisted-attachments");
        RefreshAttachmentStatus();
    }

    private static bool TryReadGuid(string value, string prefix, out Guid id)
    {
        id = Guid.Empty;
        return value.StartsWith(prefix, StringComparison.Ordinal)
               && Guid.TryParse(value[prefix.Length..], out id);
    }

    private static string AttachmentIconForKind(MessageAttachmentKind kind) => kind switch
    {
        MessageAttachmentKind.Image => "image",
        MessageAttachmentKind.Video => "play",
        MessageAttachmentKind.Audio => "mic",
        _ => "file"
    };

    private static string AttachmentIconForFile(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" => "image",
            ".mp4" or ".mov" or ".m4v" or ".webm" or ".avi" => "play",
            ".mp3" or ".wav" or ".m4a" or ".aac" or ".flac" or ".ogg" => "mic",
            _ => "file"
        };
    }
}
