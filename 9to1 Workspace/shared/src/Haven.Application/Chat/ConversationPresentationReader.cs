using Haven.Core;

namespace Haven.Application;

/// <summary>One admitted, read-only durable conversation presentation. The native SQLite
/// source reads the exact branch sequence, attachments and draft in one transaction.
/// Older injected repositories retain their bounded before/after read contract and
/// do not claim transactional branch order or mix it with a production receipt.
/// This snapshot supplies no resource, actor, model or write authority.</summary>
public sealed record ConversationPresentationSnapshot(
    Conversation Conversation,
    ConversationBranch CurrentBranch,
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<MessageAttachment> Attachments,
    IReadOnlyList<ConversationBranch> Branches,
    ConversationDraft? Draft,
    bool CanonicalBranchSequence)
{
    /// <summary>Captured with the exact branch. This carries no action grant.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ConversationComposerOptions? ComposerOptions { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public RecoveredToolActivities RecoveredTools { get; init; } = RecoveredToolActivities.Empty;

    /// <summary>Only attachments that are part of the shown branch/ancestor's visible
    /// messages, or an exact current/unbound legacy pending attachment. Internal
    /// callers needing to preserve an outgoing branch's draft may still use the
    /// already-admitted same-conversation attachment census above.</summary>
    public IReadOnlyList<MessageAttachment> VisibleAttachments()
    {
        var branches = Branches.ToDictionary(branch => branch.Id);
        var ancestry = new HashSet<Guid> { CurrentBranch.Id };
        var parent = CurrentBranch.ParentBranchId;
        while (parent is { } id)
        {
            if (!branches.TryGetValue(id, out var branch) || !ancestry.Add(id))
            {
                if (CanonicalBranchSequence)
                    throw new InvalidOperationException("The admitted conversation branch ancestry is invalid.");
                // An older injected census may omit ancestors. Do not expose
                // attachments from a branch this source did not genuinely identify.
                break;
            }
            parent = branch.ParentBranchId;
        }
        var visible = Messages.Select(message => message.Id).ToHashSet();
        return Attachments.Where(attachment => attachment.MessageId is { } messageId
                ? visible.Contains(messageId) &&
                    (attachment.BranchId is null || ancestry.Contains(attachment.BranchId.Value))
                : attachment.BranchId is null || attachment.BranchId == CurrentBranch.Id)
            .ToArray();
    }
}

/// <summary>Optional exact read capability of the actual original conversation repository.
/// Read-only and caller-admitted: unlike binding a model invocation it does not create,
/// edit, acknowledge a user input, claim an attachment, or change current branch.</summary>
public interface IConversationPresentationSnapshotRepository
{
    Task<ConversationPresentationSnapshot> ReadCurrentPresentationSnapshotAsync(
        Conversation admittedConversation, ConversationBranch expectedCurrentBranch, CancellationToken cancellationToken);
}

/// <summary>Shared persisted Chat transcript/branch/draft read owner. The actual caller
/// supplies its existing scope/actor admission before and at publication; no generic
/// conversation ID or returned receipt authorizes a new caller.</summary>
public sealed class ConversationPresentationReader(IConversationRepository conversations,
    IConversationProductionRepository production)
{
    public async Task<ConversationPresentationSnapshot> ReadAsync(
        Conversation admitted, Func<CancellationToken, Task<Conversation>> revalidate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(admitted);
        ArgumentNullException.ThrowIfNull(revalidate);
        cancellationToken.ThrowIfCancellationRequested();
        if (admitted.Id == Guid.Empty || admitted.IsTemporary || admitted.IsArchived)
            throw new InvalidOperationException("Only an admitted persisted conversation can supply a current transcript.");
        DemandSameScope(admitted, await revalidate(cancellationToken).ConfigureAwait(false));

        // This is the existing persisted-Chat root branch preparation, not an
        // authorization decision. The callers already own its original admission.
        var current = await production.GetCurrentBranchAsync(admitted.Id, cancellationToken).ConfigureAwait(false)
            ?? await production.EnsureRootBranchAsync(admitted.Id, cancellationToken).ConfigureAwait(false);
        DemandBranch(admitted.Id, current);

        ConversationPresentationSnapshot snapshot;
        if (conversations is IConversationPresentationSnapshotRepository exact)
            snapshot = await exact.ReadCurrentPresentationSnapshotAsync(admitted, current, cancellationToken).ConfigureAwait(false);
        else
        {
            // Compatibility for an already injected repository without the optional
            // transactional source: retain existing bounded branch/row rechecks.
            // Production SQLite + its usage wrapper both implement the exact capability.
            var messageTask = conversations.GetMessagesAsync(admitted.Id, cancellationToken);
            var attachmentTask = production.GetAttachmentsAsync(admitted.Id, null, cancellationToken);
            var branchTask = production.GetBranchesAsync(admitted.Id, cancellationToken);
            var draftTask = production.GetDraftAsync(admitted.Id, current.Id, cancellationToken);
            await Task.WhenAll(messageTask, attachmentTask, branchTask, draftTask).ConfigureAwait(false);
            snapshot = new(admitted, current, messageTask.Result, attachmentTask.Result,
                branchTask.Result, draftTask.Result, CanonicalBranchSequence: false);
        }

        DemandSameScope(admitted, snapshot.Conversation);
        if (snapshot.CurrentBranch != current ||
            snapshot.Messages.Any(message => message.ConversationId != admitted.Id) ||
            snapshot.Attachments.Any(attachment => attachment.ConversationId != admitted.Id) ||
            snapshot.Branches.Any(branch => branch.ConversationId != admitted.Id) ||
            snapshot.Draft is { } draft && (draft.ConversationId != admitted.Id || draft.BranchId != current.Id))
            throw new InvalidOperationException("The admitted conversation branch changed while its content was loading.");
        if (snapshot.CanonicalBranchSequence &&
            (snapshot.Branches.Count(branch => branch.IsCurrent) != 1 ||
             !snapshot.Branches.Contains(current)))
            throw new InvalidOperationException("The transactional branch census did not acknowledge the exact current branch.");

        var actual = await DemandCurrentAsync(snapshot, revalidate, cancellationToken,
            requireDraftRevision: false).ConfigureAwait(false);
        return snapshot with { Conversation = actual };
    }

    /// <summary>Re-observe exact current scope/branch revision and draft revision immediately
    /// before a caller publishes the snapshot after other awaited work; no auto-retarget.</summary>
    public async Task<Conversation> DemandCurrentAsync(ConversationPresentationSnapshot snapshot,
        Func<CancellationToken, Task<Conversation>> revalidate, CancellationToken cancellationToken,
        bool requireDraftRevision = true)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(revalidate);
        cancellationToken.ThrowIfCancellationRequested();
        var current = await production.GetCurrentBranchAsync(snapshot.Conversation.Id, cancellationToken).ConfigureAwait(false);
        if (snapshot.CanonicalBranchSequence ? current != snapshot.CurrentBranch :
            current is null || current.Id != snapshot.CurrentBranch.Id ||
            current.ConversationId != snapshot.Conversation.Id || !current.IsCurrent)
            throw new InvalidOperationException("The selected conversation branch or its revision changed before publication.");
        // A caller preserving an already-live composer or reading sources does
        // not consume the snapshot's draft. Do not refuse its independent message
        // publication merely because the owner typed a newer draft.
        if (snapshot.CanonicalBranchSequence && requireDraftRevision)
        {
            var draft = await production.GetDraftAsync(snapshot.Conversation.Id, current!.Id, cancellationToken).ConfigureAwait(false);
            if (draft != snapshot.Draft)
                throw new InvalidOperationException("The selected conversation draft changed before publication.");
            // The two observations must refer to the same current branch, not a branch
            // changed while the exact draft revision was being checked.
            if (await production.GetCurrentBranchAsync(snapshot.Conversation.Id, cancellationToken).ConfigureAwait(false) != current)
                throw new InvalidOperationException("The selected conversation branch changed before publication.");
        }
        var actual = await revalidate(cancellationToken).ConfigureAwait(false);
        DemandSameScope(snapshot.Conversation, actual);
        if (snapshot.CanonicalBranchSequence && actual != snapshot.Conversation)
            throw new InvalidOperationException("The persisted conversation changed before publication.");
        if (snapshot.CanonicalBranchSequence &&
            await production.GetCurrentBranchAsync(snapshot.Conversation.Id, cancellationToken).ConfigureAwait(false) != snapshot.CurrentBranch)
            throw new InvalidOperationException("The selected conversation branch changed during final scope admission.");
        cancellationToken.ThrowIfCancellationRequested();
        return actual;
    }

    private static void DemandBranch(Guid conversationId, ConversationBranch branch)
    {
        if (branch.Id == Guid.Empty || branch.ConversationId != conversationId || !branch.IsCurrent)
            throw new InvalidOperationException("The selected branch is not the current branch of this conversation.");
    }

    public static void DemandSameScope(Conversation admitted, Conversation actual)
    {
        if (actual.Id != admitted.Id || actual.Mode != admitted.Mode || actual.Kind != admitted.Kind ||
            actual.SpaceId != admitted.SpaceId || actual.ContainerId != admitted.ContainerId ||
            actual.LessonId != admitted.LessonId || actual.ParentConversationId != admitted.ParentConversationId ||
            actual.CreatedAt != admitted.CreatedAt || actual.IsTemporary || actual.IsArchived)
            throw new UnauthorizedAccessException("The admitted persisted conversation scope changed.");
    }
}
