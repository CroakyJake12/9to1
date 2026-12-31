using Haven.Core;

namespace Haven.Application;

/// <summary>
/// An optional capability of the original conversation repository. Binding does not create a
/// branch or grant permission: the first persisted user message must atomically admit the
/// requested current branch. Later messages and context stay on that immutable original branch.
/// </summary>
public interface IConversationBranchBoundRepository
{
    IConversationBranchInvocation BindInvocation(Guid conversationId, Guid branchId);
}

/// <summary>
/// An ordinary invocation whose first create-only user write atomically selects the current
/// branch. Acquiring the handle performs no I/O; its branch is known only after input commits.
/// </summary>
public interface IConversationCurrentBranchBoundRepository : IConversationBranchBoundRepository
{
    IConversationBranchInvocation BindCurrentInvocation(Guid conversationId);
}

/// <summary>
/// One explicit invocation on the same canonical repository, never ambient thread state.
/// Closing prevents new operations and joins operations already admitted by this handle.
/// </summary>
public interface IConversationBranchInvocation : IAsyncDisposable
{
    Guid ConversationId { get; }
    /// <summary>The admitted branch; a current-branch handle refuses access before its first input commits.</summary>
    Guid BranchId { get; }
    Task AdmitExistingUserInputAsync(ChatMessage message, CancellationToken cancellationToken);
    Task AddMessageAsync(ChatMessage message, CancellationToken cancellationToken);
    /// <summary>Atomically persists the original user input and claims its still-pending attachments.</summary>
    Task AddUserMessageWithAttachmentsAsync(ChatMessage message, IReadOnlyList<Guid> attachmentIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<ChatMessage>> GetContextMessagesAsync(CancellationToken cancellationToken);
}


/// <summary>Recheck the actual input issued by a live branch invocation. This is a
/// freshness check, never permission for a model to perform an action.</summary>
public interface IConversationPendingInput
{
    Task ValidatePendingInputAsync(Conversation conversation, ChatMessage input, CancellationToken cancellationToken);
}

/// <summary>Frozen original normal input target. This is storage admission evidence, not
/// a model/tool/actor permission. The existing caller must still admit its actual action.</summary>
public sealed class PersistedChatInputIntent
{
    public PersistedChatInputIntent(Conversation conversation, Guid branchId, IReadOnlyList<Guid> attachmentIds)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(attachmentIds);
        if (conversation.Id == Guid.Empty || conversation.Mode != HavenMode.Chat ||
            conversation.Kind != ConversationKind.Chat || conversation.IsTemporary || conversation.IsArchived ||
            branchId == Guid.Empty)
            throw new ArgumentException("An admitted persisted Chat and its exact branch are required.");
        var ids = attachmentIds.ToArray();
        if (ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("The pending attachment identities must be exact and distinct.", nameof(attachmentIds));
        Conversation = conversation;
        BranchId = branchId;
        AttachmentIds = Array.AsReadOnly(ids);
    }
    public Conversation Conversation { get; }
    public Guid BranchId { get; }
    public IReadOnlyList<Guid> AttachmentIds { get; }

    /// <summary>Optional restrictive roster revision. It never grants tool access.</summary>
    public ChatCoordinationSnapshot? Coordination { get; init; }

    // Optional for existing callers. A stale setting vetoes the original input
    // transaction before any draft, attachment or message mutation.
    [System.Text.Json.Serialization.JsonIgnore]
    public ConversationComposerOptions? ExpectedComposerOptions { get; init; }

    // A checkpoint can create the conversation before its first message.
    // This is a proposal only. The writer must verify an untouched root.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool TitleFirstMessage { get; init; }

    public static string InitialTitle(string prompt) => InitialTitle(prompt, null);

    public static string InitialTitle(string prompt, IReadOnlyList<ChatInlineChip>? chips)
    {
        // Recover only public tool names. Keep file names, tabs and private
        // labels out of Recent chats. Never change the stored input or prompt.
        var title = new System.Text.StringBuilder(58);
        var space = false;
        void Append(ReadOnlySpan<char> text)
        {
            foreach (var c in text)
            {
                if (title.Length > 56) break;
                if (char.IsWhiteSpace(c) || char.IsControl(c)) { space = title.Length > 0; continue; }
                if (space && c is not ('.' or ',' or '?' or '!' or ')' or ']')) title.Append(' ');
                space = false;
                title.Append(c);
            }
        }

        var offset = 0;
        if (chips is not null)
        {
            foreach (var chip in chips)
            {
                if (title.Length > 56) break;
                if (chip.Position.Kind != "capability" || chip.Position.Offset < offset ||
                    !chip.Position.IsValidFor(prompt) || CapabilityRegistryCatalog.BuiltIns.FirstOrDefault(
                        tool => tool.Id == chip.Position.Id) is not { } known) continue;
                Append(prompt.AsSpan(offset, chip.Position.Offset - offset));
                Append(" ");
                Append(known.Name);
                Append(" ");
                offset = chip.Position.Offset;
            }
        }
        Append(prompt.AsSpan(offset));
        if (title.Length == 0) return "New chat";
        if (title.Length <= 56) return title.ToString();
        var length = char.IsHighSurrogate(title[52]) ? 52 : 53;
        return title.ToString(0, length).TrimEnd() + "…";
    }

    // A proposed root is a reservation only. Neither IDs nor a deserialized
    // intent can turn an existing conversation into a create-only operation.
    private IChatCoordinationStore? FirstStore { get; init; }
    private int _claimedFirstInput;
    [System.Text.Json.Serialization.JsonIgnore]
    internal ChatMessage? ReservedFirstMessage { get; private init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CreatesChat => ReservedFirstMessage is not null;

    internal static PersistedChatInputIntent ReserveFirstMessage(IConversationAdmittedChatInputRepository repository,
        Conversation original, ChatMessage user, ChatInlineInput? inline = null)
    {
        if (repository is not IConversationCreateOnlyRepository ||
            repository is not IConversationCoordinationSource { Coordination: { } store } ||
            original is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false,
                IsPinned: false, IsArchived: false, ParentConversationId: null, CompactedAt: null,
                ContainerId: null, LessonId: null } || original.SpaceId != SpaceRegistry.ChatSpaceId ||
            original.Id == Guid.Empty || original.CreatedAt == default || original.UpdatedAt < original.CreatedAt ||
            string.IsNullOrWhiteSpace(original.Title) ||
            user is not { Role: MessageRole.User, IsCompacted: false, AgentName: null, ModelName: null } ||
            user.MetadataJson != inline?.MetadataFor(user.Content) ||
            user.ConversationId != original.Id || user.Id == Guid.Empty || user.CreatedAt == default ||
            string.IsNullOrWhiteSpace(user.Content))
            throw new InvalidOperationException("A new, unbound ordinary Chat and its original first message are required.");

        var branch = Guid.NewGuid();
        return new(original, branch, [])
        {
            FirstStore = store, ReservedFirstMessage = user,
            ExpectedComposerOptions = ConversationComposerOptions.Initial(original.Id, branch)
        };
    }

    // The tracked repository forwards the very same input and coordination
    // owner. Consume the reservation just once, even across separate handles.
    public bool TryClaimFirstMessage(IChatCoordinationStore store, ChatMessage user) =>
        CreatesChat && ReferenceEquals(store, FirstStore) && ReferenceEquals(user, ReservedFirstMessage) &&
        Interlocked.CompareExchange(ref _claimedFirstInput, 1, 0) == 0;
}

/// <summary>Actual first-input transaction acknowledgement; does not authorize replay,
/// provider dispatch, another branch or a later attachment mutation.</summary>
public sealed record PersistedChatInputReceipt(Conversation Conversation, Guid BranchId, Guid TurnId,
    ChatMessage Message, IReadOnlyList<Guid> AttachmentIds);

public enum PersistedChatInputRefusal
{
    ScopeChanged,
    BranchChanged,
    AttachmentChanged,
    AttachmentSharedWithAnotherBranch,
    ComposerOptionsChanged
}

/// <summary>Expected refusal is an explicit no-write disposition, not a failed durable-write
/// task or a fabricated successful acceptance. Other storage/authority failures propagate.</summary>
public sealed record PersistedChatInputAdmission(PersistedChatInputReceipt? Receipt, PersistedChatInputRefusal? Refusal)
{
    public string RefusalMessage => Refusal switch
    {
        PersistedChatInputRefusal.ScopeChanged => "This saved chat changed or is no longer available. Your input was not sent.",
        PersistedChatInputRefusal.BranchChanged => "The selected chat branch changed. Your input was not sent.",
        PersistedChatInputRefusal.AttachmentChanged => "A submitted attachment is no longer pending on this branch. Your input was not sent.",
        PersistedChatInputRefusal.AttachmentSharedWithAnotherBranch => "A pending attachment also belongs to another saved branch draft. Your input was not sent.",
        PersistedChatInputRefusal.ComposerOptionsChanged => "Chat options changed. Reopen the chat and review them before sending.",
        _ => throw new InvalidOperationException("No input refusal was acknowledged.")
    };
}

/// <summary>Optional production capability. Existing injected and regeneration callers
/// retain their original branch invocation APIs.</summary>
public interface IConversationAdmittedChatInputRepository
{
    IConversationAdmittedChatInputInvocation BindAdmittedChatInput(PersistedChatInputIntent intent);
}

public interface IConversationAdmittedChatInputInvocation : IConversationBranchInvocation
{
    Task<PersistedChatInputAdmission> CommitInputAsync(ChatMessage message, CancellationToken cancellationToken);
}
