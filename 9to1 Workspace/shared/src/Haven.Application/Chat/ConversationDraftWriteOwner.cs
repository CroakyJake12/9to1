using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

// Only durable catalogue IDs travel with a draft. Live tab content and
// permission decisions must never be reconstructed from draft text.
public sealed record ChatDraftCatalogue(Guid? Specialist, Guid[] Instructions, Guid[] Apps, Guid[] Capabilities)
{
    // A position carries no authority. File references still come from
    // attachment_ids_json in the same draft, never this display list.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ChatInlinePosition[]? Inline { get; init; }

    public static ChatDraftCatalogue Empty { get; } = new(null, [], [], []);

    public bool Includes(ChatInlinePosition position, IReadOnlyCollection<Guid> files) => position.Kind switch
    {
        "attachment" => files.Contains(position.Id),
        "capability" => Capabilities.Contains(position.Id),
        "app" => Apps.Contains(position.Id),
        "agent" => Specialist == position.Id,
        "instruction" => Instructions.Contains(position.Id),
        _ => false
    };

    public ChatInlinePosition[] Positions(string text, IReadOnlyCollection<Guid> files) =>
        (Inline ?? []).Where(p => p is not null && p.IsValidFor(text) && Includes(p, files))
            .DistinctBy(p => p.Key).OrderBy(p => p.Offset).ToArray();

    public string? Encode(string text, IReadOnlyCollection<Guid> files, IEnumerable<ChatInlinePosition> positions)
    {
        var current = (this with { Inline = positions.ToArray() }).Positions(text, files);
        if (current.Length == 0 && Specialist is null && Instructions.Length == 0 && Apps.Length == 0 &&
            Capabilities.Length == 0) return null;
        var json = JsonSerializer.Serialize(this with { Inline = current.Length == 0 ? null : current });
        if (json.Length > 65536)
            throw new InvalidOperationException("There are too many references in this draft. Remove some items before saving.");
        return json;
    }

    // An editor that only owns a subset of the items may move them but
    // cannot replace or discard the other owner's selections.
    public static string? MergePositions(string? json, string before, string after, IReadOnlyCollection<Guid> files,
        IReadOnlyList<ChatInlinePosition>? edits)
    {
        var saved = json is null ? Empty : Read(json);
        if (saved is null) return json;
        var prior = saved.Positions(before, files);
        if (edits is not { Count: > 0 } && prior.Length == 0 && saved.Inline is null) return json;
        var changed = edits?.Where(p => p.IsValidFor(after) && saved.Includes(p, files)).ToArray() ?? [];
        var moved = ChatInlinePosition.Rebase(prior.Where(p => !changed.Any(item => item.Key == p.Key)), before, after);
        return saved.Encode(after, files, changed.Concat(moved));
    }

    public static bool MatchesDraft(string? json, string text, IReadOnlyCollection<Guid> files) =>
        json is null || Read(json) is { } saved && saved.Encode(text, files, saved.Inline ?? []) == json;

    public static ChatDraftCatalogue? Read(string json)
    {
        if (json.Length > 65536) return null;
        try
        {
            return JsonSerializer.Deserialize<ChatDraftCatalogue>(json) is
                { Apps: not null, Instructions: not null, Capabilities: not null } current ? current : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>One frozen composer value, not model/input/attachment authority.</summary>
public sealed record ConversationDraftWriteValue(string Content, IReadOnlyList<Guid> AttachmentIds, string? CatalogueReferencesJson)
{
    public string? QueuedMessagesJson { get; init; }

    public static ConversationDraftWriteValue From(ConversationDraft? draft) => new(
        draft?.Content ?? string.Empty,
        draft is null ? [] : JsonSerializer.Deserialize<Guid[]>(draft.AttachmentIdsJson) ?? [],
        draft?.CatalogueReferencesJson) { QueuedMessagesJson = draft?.QueuedMessagesJson };

    public bool IsEmpty => string.IsNullOrWhiteSpace(Content) && AttachmentIds.Count == 0 &&
        CatalogueReferencesJson is null && QueuedMessagesJson is null;

    public bool SameContent(ConversationDraftWriteValue other) =>
        (IsEmpty && other.IsEmpty) || (string.Equals(Content, other.Content, StringComparison.Ordinal) &&
        AttachmentIds.Order().SequenceEqual(other.AttachmentIds.Order()) &&
        string.Equals(CatalogueReferencesJson, other.CatalogueReferencesJson, StringComparison.Ordinal) &&
        string.Equals(QueuedMessagesJson, other.QueuedMessagesJson, StringComparison.Ordinal));
}

/// <summary>A secondary editor can place references it shows. Only an
/// editor of the actual tool list supplies an explicit list of capability IDs.</summary>
public sealed record ChatInlineDraftEdit(IReadOnlyList<ChatInlinePosition> Positions, IReadOnlyList<Guid>? Tools = null)
{
    // Called independently by the protected import owner and the SQLite
    // writer. A file operation may move only the named attachment into or
    // out of the presentation. It cannot replace other draft references.
    public static string? ForAttachment(ConversationDraft? prior, Guid file, CanonicalAttachmentDraftMutation mutation,
        ChatInlineAnchor? anchor)
    {
        var value = ConversationDraftWriteValue.From(prior);
        var original = value.CatalogueReferencesJson;
        var catalogue = original is null ? ChatDraftCatalogue.Empty : ChatDraftCatalogue.Read(original)
            ?? throw new InvalidDataException("The saved attachment positions are unavailable.");
        var positions = catalogue.Positions(value.Content, value.AttachmentIds);
        if (mutation == CanonicalAttachmentDraftMutation.Detach)
        {
            if (!positions.Any(p => p.Kind == "attachment" && p.Id == file)) return original;
            return catalogue.Encode(value.Content, value.AttachmentIds.Where(id => id != file).ToArray(), positions);
        }
        if (anchor is not { } at) return original;
        return catalogue.Encode(value.Content, [.. value.AttachmentIds, file],
            at.Insert(positions, value.Content, "attachment", file));
    }

    public string? Merge(ConversationDraft? prior, string content, IReadOnlyList<Guid> files)
    {
        var json = prior?.CatalogueReferencesJson;
        if (Tools is not null)
        {
            var saved = json is null ? ChatDraftCatalogue.Empty : ChatDraftCatalogue.Read(json)
                ?? throw new InvalidOperationException("The saved draft references are unavailable. Reopen the chat.");
            if (!saved.Capabilities.SequenceEqual(Tools))
                json = (saved with { Capabilities = Tools.Distinct().ToArray() }).Encode(
                    prior?.Content ?? "", files, saved.Inline ?? []);
        }
        return ChatDraftCatalogue.MergePositions(json, prior?.Content ?? "", content, files, Positions);
    }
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

    // This is the last acknowledged value, not a fresh read or pending edit.
    public string? QueuedMessagesJson => Volatile.Read(ref _expected)?.QueuedMessagesJson;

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

    // Read only after closing the database transaction. A concurrent commit
    // also needs that database and may hold this semaphore. Equal text alone
    // cannot attest to the original revision, catalogue and attachment IDs.
    public async Task<bool> MatchesExpectedAsync(ConversationDraft? observed, CancellationToken cancellationToken)
    {
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return observed == _expected; }
        finally { _writes.Release(); }
    }

    public Task<ConversationDraftWriteReceipt> CommitAsync(IConversationDraftCompareExchangeRepository repository,
        string content, IReadOnlyList<Guid> attachmentIds, string? catalogueReferencesJson,
        bool preserveCatalogueReferences, IReadOnlyList<Guid> removePendingAttachmentIds,
        Func<CancellationToken, Task> admit, Func<CancellationToken, Task> demandExternalAdmission,
        CancellationToken cancellationToken, ChatDraftQueueChange? queue = null, ChatInlineDraftEdit? inline = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(admit);
        ArgumentNullException.ThrowIfNull(demandExternalAdmission);
        // Copy at admission, not after awaiting another write or changing the composer.
        var ids = attachmentIds.ToArray();
        var removed = removePendingAttachmentIds.ToArray();
        var edit = inline is null ? null : new ChatInlineDraftEdit(inline.Positions.ToArray(), inline.Tools?.ToArray());
        return CommitCoreAsync(repository, expected =>
        {
            // Ordinary autosave, attachment operations and secondary editors
            // preserve follow-ups they do not own. Only a reviewed change can
            // consume the observed list, including removing its final item.
            if (queue is not null && expected?.QueuedMessagesJson != queue.Before)
                throw new ConversationDraftConflictException();
            var saved = !preserveCatalogueReferences ? catalogueReferencesJson :
                edit is null ? expected?.CatalogueReferencesJson : edit.Merge(expected, content ?? string.Empty, ids);
            return new(content ?? string.Empty, ids, saved)
            {
                QueuedMessagesJson = queue is null ? expected?.QueuedMessagesJson : queue.After
            };
        }, removed, admit, demandExternalAdmission, cancellationToken);
    }

    public Task<ConversationDraftWriteReceipt> RemoveSelectedToolAsync(IConversationDraftCompareExchangeRepository repository,
        Guid capability, Func<CancellationToken, Task> admit, Func<CancellationToken, Task> demandExternalAdmission,
        CancellationToken token) => CommitCoreAsync(repository, expected =>
    {
        if (capability == Guid.Empty || expected?.CatalogueReferencesJson is not { } json ||
            ChatDraftCatalogue.Read(json) is not { } saved || !saved.Capabilities.Contains(capability))
            throw new InvalidOperationException("This tool is no longer on the active draft. Reopen the conversation.");
        var updated = saved with { Capabilities = saved.Capabilities.Where(id => id != capability).ToArray() };
        var value = ConversationDraftWriteValue.From(expected);
        return value with
            { CatalogueReferencesJson = updated.Encode(value.Content, value.AttachmentIds, updated.Inline ?? []) };
    }, [], admit, demandExternalAdmission, token);

    private async Task<ConversationDraftWriteReceipt> CommitCoreAsync(IConversationDraftCompareExchangeRepository repository,
        Func<ConversationDraft?, ConversationDraftWriteValue> change, IReadOnlyList<Guid> removed,
        Func<CancellationToken, Task> admit, Func<CancellationToken, Task> demandExternalAdmission, CancellationToken cancellationToken)
    {
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await admit(cancellationToken).ConfigureAwait(false);
            var expected = _expected;
            var desired = change(expected);
            var result = await repository.CompareExchangeDraftAsync(new(Conversation, BranchId, expected, desired, removed),
                demandExternalAdmission, cancellationToken).ConfigureAwait(false);
            if (result.Disposition != ConversationDraftWriteDisposition.UnchangedSuperseded)
                Volatile.Write(ref _expected, result.Draft);
            return result;
        }
        finally { _writes.Release(); }
    }
}
