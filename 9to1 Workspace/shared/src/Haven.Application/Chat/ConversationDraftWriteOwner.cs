using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>One frozen composer value, not model/input/attachment authority.</summary>
public sealed record ConversationDraftWriteValue(string Content, IReadOnlyList<Guid> AttachmentIds, string? CatalogueReferencesJson)
{
    public static ConversationDraftWriteValue From(ConversationDraft? draft) => new(
        draft?.Content ?? string.Empty,
        draft is null ? [] : JsonSerializer.Deserialize<Guid[]>(draft.AttachmentIdsJson) ?? [],
        draft?.CatalogueReferencesJson);

    public bool IsEmpty => string.IsNullOrWhiteSpace(Content) && AttachmentIds.Count == 0 && CatalogueReferencesJson is null;

    public bool SameContent(ConversationDraftWriteValue other) =>
        (IsEmpty && other.IsEmpty) || (string.Equals(Content, other.Content, StringComparison.Ordinal) &&
        AttachmentIds.Order().SequenceEqual(other.AttachmentIds.Order()) &&
        string.Equals(CatalogueReferencesJson, other.CatalogueReferencesJson, StringComparison.Ordinal));
}

public sealed record ConversationDraftWriteRequest(Conversation Conversation, Guid BranchId, ConversationDraft? Expected,
    ConversationDraftWriteValue Desired, IReadOnlyList<Guid> RemovePendingAttachmentIds);

public enum ConversationDraftWriteDisposition
{
    Committed,
    Unchanged,
    UnchangedSuperseded
}

public sealed record ConversationDraftWriteReceipt(ConversationDraftWriteDisposition Disposition, ConversationDraft? Draft,
    IReadOnlyList<Guid> RemovedPendingAttachmentIds);

/// <summary>Changed local input cannot replace a different durable draft; its original
/// composer must remain available. Never automatically rebase from a refusal.</summary>
public sealed class ConversationDraftConflictException() : InvalidOperationException(
    "Another view saved a newer draft. Your unsent text and attachments are still here. Copy or restore your original draft before reopening; nothing was overwritten.");

/// <summary>Optional production capability. The whole expected draft row, conversation
/// and exact branch membership, and pending attachment identities are checked in the
/// same transaction as any replacement/deletion. An outgoing branch never retargets.</summary>
public interface IConversationDraftCompareExchangeRepository
{
    Task<ConversationDraftWriteReceipt> CompareExchangeDraftAsync(ConversationDraftWriteRequest request,
        Func<CancellationToken, Task> demandExternalAdmission, CancellationToken cancellationToken);
}

/// <summary>A single presentation's admitted draft baseline. Each owner serializes its
/// own mutations, and advances only from its own acknowledged transaction, never from
/// a new read after conflict. Multiple views of the same branch remain independent.
/// No owner or receipt grants model, tool, attachment or actor access.</summary>
public sealed class ConversationDraftWriteOwner
{
    private readonly SemaphoreSlim _writes = new(1, 1);
    private ConversationDraft? _expected;
    public Conversation Conversation { get; }
    public Guid BranchId { get; }

    public ConversationDraftWriteOwner(Conversation conversation, Guid branchId, ConversationDraft? expected)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (conversation.Id == Guid.Empty || conversation.IsTemporary || conversation.IsArchived ||
            branchId == Guid.Empty || expected is not null &&
            (expected.ConversationId != conversation.Id || expected.BranchId != branchId))
            throw new InvalidOperationException("An original persisted draft and exact conversation branch are required.");
        Conversation = conversation;
        BranchId = branchId;
        _expected = expected;
    }

    public async Task<ConversationDraftWriteReceipt> CommitAsync(IConversationDraftCompareExchangeRepository repository,
        string content, IReadOnlyList<Guid> attachmentIds, string? catalogueReferencesJson,
        bool preserveCatalogueReferences, IReadOnlyList<Guid> removePendingAttachmentIds,
        Func<CancellationToken, Task> admit, Func<CancellationToken, Task> demandExternalAdmission,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(admit);
        ArgumentNullException.ThrowIfNull(demandExternalAdmission);
        // Copy at admission, not after awaiting another write or changing the composer.
        var ids = attachmentIds.ToArray();
        var removed = removePendingAttachmentIds.ToArray();
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await admit(cancellationToken).ConfigureAwait(false);
            var expected = _expected;
            var desired = new ConversationDraftWriteValue(content ?? string.Empty, ids,
                preserveCatalogueReferences ? expected?.CatalogueReferencesJson : catalogueReferencesJson);
            var result = await repository.CompareExchangeDraftAsync(new(Conversation, BranchId, expected, desired, removed),
                demandExternalAdmission, cancellationToken).ConfigureAwait(false);
            if (result.Disposition != ConversationDraftWriteDisposition.UnchangedSuperseded)
                _expected = result.Draft;
            return result;
        }
        finally { _writes.Release(); }
    }
}
