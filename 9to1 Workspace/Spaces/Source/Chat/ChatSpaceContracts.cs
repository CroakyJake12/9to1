using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

public sealed record ChatSpaceCitation(
    int Number,
    string Title,
    string Source,
    string? Uri,
    string Excerpt);

public sealed record ChatSpaceMessage(
    Guid Id,
    MessageRole Role,
    string Content,
    string SpeakerLabel,
    string CreatedLabel,
    string? ModelName,
    IReadOnlyList<MessageAttachment> Attachments,
    IReadOnlyList<ChatSpaceCitation> Citations,
    IReadOnlyList<ToolActivity> ToolActivities,
    bool CanRegenerate,
    string? Thinking = null,
    bool IsStreaming = false,
    string? ProgressLabel = null,
    bool CanEdit = false,
    bool AvatarVisible = false,
    string? AvatarSource = null)
{
    // A streamed preview may not have a message row yet. It cannot be
    // branched, deleted or forgotten until the writer acknowledges it.
    public bool IsUncommitted { get; init; }
    public IReadOnlyList<ChatInlineChip> InlineChips { get; init; } = [];
    public ChatResponseProgress Progress { get; init; }
    public bool HasThinking => !string.IsNullOrWhiteSpace(Thinking);
    public bool HasProgress => !string.IsNullOrWhiteSpace(ProgressLabel);
}

public sealed record ChatSpaceBranch(
    Guid Id,
    string Name,
    ConversationBranchReason Reason,
    bool IsCurrent)
{
    /// <summary>
    /// Returns the branch name so native selector controls that lack an explicit display-member
    /// binding render the intended label instead of the record's CLR format.
    /// </summary>
    public override string ToString() => Name;
}

public sealed record ChatSpaceConversation(
    Guid Id,
    string Title,
    IReadOnlyList<ChatSpaceMessage> Messages,
    IReadOnlyList<ChatSpaceBranch> Branches,
    Guid? CurrentBranchId);

public sealed record ChatSpaceRecentChat(
    Guid Id,
    string Title,
    string UpdatedLabel,
    DateTimeOffset UpdatedAt,
    bool IsCurrent);

public sealed record ChatSpaceModelChoice(
    string Name,
    string DisplayName,
    string Description,
    IReadOnlySet<ToolCapability> Capabilities)
{
    public ModelProviderIdentity? ProviderIdentity { get; init; }

    /// <summary>
    /// Returns the human-readable model label so native selector controls that lack an explicit
    /// display-member binding render the intended name instead of the record's CLR format.
    /// </summary>
    public override string ToString() => DisplayName;
}

public sealed record ChatSpaceModelInventory(
    IReadOnlyList<ModelDescriptor> Models,
    string? PreferredModelName = null,
    bool PreventImplicitFallback = false,
    string? PolicyNotice = null);

public sealed record ChatSpaceThreadSettings(
    ChatActionMode ActionMode,
    GenerativeUiResponseMode ResponseMode)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatBranchOptions? Original { get; init; }
}

public sealed record ChatSpaceDualModelState(
    bool IsActive,
    string? SecondModelName,
    bool IsRunning,
    DuoMode Mode,
    int SecondModelIndex = -1);

public sealed record ChatSpaceLayout(
    string? Columns = null,
    string? Rows = null,
    int ConversationColumn = 0,
    int ConversationRow = 0,
    double? RecentHeight = null);

public sealed record ChatSpaceToolReference(Guid Id, string Key, string Name, bool Available);

public sealed record ChatSpaceComposer(
    string Draft,
    IReadOnlyList<MessageAttachment> Attachments,
    string? SelectedModelName,
    bool IsSending,
    int SelectedModelIndex = -1,
    bool IsEditing = false,
    Guid? EditingMessageId = null,
    bool IsModelSelectionExplicit = false)
{
    public IReadOnlyList<ChatSpaceToolReference> Tools { get; init; } = [];
    public IReadOnlyList<ChatInlinePosition> Inline { get; init; } = [];
    public bool CanSend =>
        !string.IsNullOrWhiteSpace(SelectedModelName) &&
        (!string.IsNullOrWhiteSpace(Draft) || Attachments.Count > 0);
}

public enum ChatSpaceStatusTone
{
    Neutral,
    Progress,
    Success,
    Error
}

public sealed record ChatSpaceStatus(string Message, ChatSpaceStatusTone Tone, bool Announce)
{
    public bool IsDiagnostic { get; init; }
}

/// <summary>Non-terminal inline permission request presented in Chat while the original tool call waits.</summary>
public sealed record ChatSpacePermissionCard(
    Guid RequestId,
    Guid AssistantMessageId,
    string Title,
    string Explanation,
    IReadOnlyList<string> Actions,
    bool CanRespond);

public sealed record ChatSpaceViewState(
    IReadOnlyList<ChatSpaceRecentChat> RecentChats,
    ChatSpaceConversation? Conversation,
    IReadOnlyList<ChatSpaceModelChoice> Models,
    ChatSpaceComposer Composer,
    ChatSpaceStatus Status,
    bool IsLoading,
    int Revision,
    ChatSpaceLayout? Layout = null,
    bool IsSafetyLocked = false,
    ChatSpaceThreadSettings? ThreadSettings = null,
    ChatSpaceDualModelState? DualModel = null,
    int SelectedBranchIndex = -1,
    ChatSpacePermissionCard? PermissionCard = null)
{
    public static ChatSpaceViewState Empty { get; } = new(
        [],
        null,
        [],
        new ChatSpaceComposer(string.Empty, [], null, false),
        new ChatSpaceStatus("Ready", ChatSpaceStatusTone.Neutral, false),
        false,
        0,
        new ChatSpaceLayout("280px 1fr", "1fr", 1, 0, null));
}

public sealed record ChatSpaceTurnRequest(
    Conversation Conversation,
    string Prompt,
    ModelDescriptor Model,
    IReadOnlyList<Guid> AttachmentIds,
    ChatActionMode ActionMode = ChatActionMode.AllowBasicActions,
    GenerativeUiResponseMode ResponseMode = GenerativeUiResponseMode.Auto,
    DuoMode DuoMode = DuoMode.Solo,
    string? SecondModelName = null,
    Guid? BranchId = null,
    ChatMessage? ExistingUserInput = null,
    Func<ChatMessage, CancellationToken, Task>? InputAccepted = null,
    Action<ChatStreamEvent>? OnStreamEvent = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Action<Action>? OriginalSource { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatInlineInput? InlineInput { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatBranchOptions? Options { get; init; }
    public string? CatalogueReferencesJson { get; init; }
}

/// <summary>A Multi-Agent/Team turn on the canonical conversation. Participants and routing
/// live in <see cref="CollaborativeConversation"/> (Haven.Application); this request carries
/// the composer's prompt/model/direction plus the tool context the executor forwards to the
/// canonical chat service (conversation tool grant intersected per participant, optional
/// workspace root, and the thread action mode governing capability selection) so the backend
/// can apply the same membership, branch, safety and model-policy admission as an ordinary
/// send. The same input transaction claims the exact pending attachments.</summary>
public sealed record ChatSpaceCollaborativeTurnRequest(
    Conversation Conversation,
    string Prompt,
    ModelDescriptor Model,
    IReadOnlyList<string>? DirectedParticipantIds = null,
    bool DirectedToAllAgents = true,
    Guid? BranchId = null,
    IReadOnlySet<string>? ToolGrant = null,
    string? WorkspaceRoot = null,
    ChatActionMode ActionMode = ChatActionMode.AllowBasicActions)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Action<Action>? OriginalSource { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatInlineInput? InlineInput { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatBranchOptions? Options { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IChatQuestionSurface? QuestionSurface { get; init; }
    public ChatCoordinationSnapshot? Coordination { get; init; }
    public IReadOnlyList<ModelDescriptor> EligibleModels { get; init; } = [];
    public IReadOnlyList<ChatSpaceToolReference> SelectedTools { get; init; } = [];
    public IReadOnlyList<Guid> AttachmentIds { get; init; } = [];
    public Func<ChatMessage, CancellationToken, Task>? InputAccepted { get; init; }
}

/// <summary>
/// Host adapter for the existing mature Chat turn pipeline. Implementations must retain the
/// production capability registry, approval policy, model governance, streaming, and persistence.
/// </summary>
public interface IChatSpaceTurnExecutor
{
    bool RequiresOriginalSource => false;
    Task<IReadOnlyList<ChatSpaceToolReference>> ResolveDraftToolsAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
        throw new NotSupportedException("This host cannot resolve the saved tools.");
    Task ExecuteAsync(ChatSpaceTurnRequest request, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken);

    /// <summary>Executes one collaborative (Multi-Agent/Team) text turn through the canonical
    /// chat service and returns its committed outcome. Executors without collaborative support
    /// must refuse explicitly instead of silently degrading to a single-model send.</summary>
    Task<CollaborativeTurnOutcome> ExecuteCollaborativeAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This Chat turn executor does not support collaborative Multi-Agent turns.");

    /// <summary>Executes one supervised collaborative assignment through the canonical chat
    /// service and returns its terminal outcome. Executors without assignment support must
    /// refuse explicitly instead of silently degrading.</summary>
    Task<CollaborativeAssignmentOutcome> ExecuteAssignmentAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, string taskId, string participantId,
        IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This Chat turn executor does not support collaborative assignment execution.");

    /// <summary>Executes a whole multi-step collaborative procedure graph through the canonical
    /// chat service and returns its terminal outcome. Executors without procedure support must
    /// refuse explicitly instead of silently degrading.</summary>
    Task<CollaborativeProcedureOutcome> ExecuteProcedureAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, CollaborativeProcedureGraph graph,
        IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This Chat turn executor does not support collaborative procedure execution.");

    /// <summary>
    /// Backward-compatible dispatch for callers that do not need live streaming deltas.
    /// </summary>
    Task ExecuteAsync(ChatSpaceTurnRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(request, null, cancellationToken);
}

/// <summary>
/// Adapter to the host's governed model inventory and preferred model selection.
/// </summary>
public interface IChatSpaceModelCatalog
{
    Task<ChatSpaceModelInventory> GetInventoryAsync(CancellationToken cancellationToken);
    Task<ChatSpaceModelInventory> GetProviderInventoryAsync(string providerId, CancellationToken token) =>
        Task.FromResult(new ChatSpaceModelInventory([], null, PreventImplicitFallback: true,
            PolicyNotice: "This host cannot query the specified provider alone."));
}

public interface IChatSpaceBackend
{
    Task<IReadOnlyList<Conversation>> GetRecentChatsAsync(int limit, CancellationToken cancellationToken);
    Task<ChatSpaceModelInventory> GetModelInventoryAsync(CancellationToken cancellationToken);
    Task<Conversation> CreateChatAsync(CancellationToken cancellationToken);
    Task<ChatSpaceConversationData> GetConversationAsync(Guid conversationId, CancellationToken cancellationToken);
    Task SaveDraftAsync(Guid conversationId, Guid? branchId, string content, IReadOnlyList<Guid> attachmentIds, CancellationToken cancellationToken);
    Task<MessageAttachment> ImportAttachmentAsync(Guid conversationId, Guid? branchId, string path, CancellationToken cancellationToken);
    Task RemoveAttachmentAsync(Guid conversationId, Guid? branchId, Guid attachmentId, CancellationToken cancellationToken);
    Task SendAsync(ChatSpaceTurnRequest request, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken);
    /// <summary>Admits and executes one collaborative turn on the canonical conversation,
    /// returning the committed outcome. Backends without support must refuse explicitly.</summary>
    Task<CollaborativeTurnOutcome> SendCollaborativeAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This Chat backend does not support collaborative Multi-Agent turns.");
    /// <summary>Admits and executes one supervised collaborative assignment on the canonical
    /// conversation, returning its terminal outcome. Backends without support must refuse
    /// explicitly.</summary>
    Task<CollaborativeAssignmentOutcome> ExecuteAssignmentAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, string taskId, string participantId,
        IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This Chat backend does not support collaborative assignment execution.");
    /// <summary>Admits and executes a whole collaborative procedure graph on the canonical
    /// conversation, returning its terminal outcome. Backends without support must refuse
    /// explicitly.</summary>
    Task<CollaborativeProcedureOutcome> ExecuteProcedureAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, CollaborativeProcedureGraph graph,
        IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This Chat backend does not support collaborative procedure execution.");
    /// <summary>Retains a stopped partial reply after admitting the exact persisted input on the same canonical branch.</summary>
    Task PersistStoppedPartialAsync(Guid conversationId, Guid branchId, ChatMessage acceptedInput, ChatMessage message, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This Chat backend cannot persist stopped partial replies.");
    Task<ConversationBranch> CreateBranchAsync(Guid conversationId, Guid messageId, string? name, CancellationToken cancellationToken);
    Task SwitchBranchAsync(Guid conversationId, Guid branchId, CancellationToken cancellationToken);
    Task RegenerateAsync(Guid conversationId, Guid assistantMessageId, ModelDescriptor model, CancellationToken cancellationToken);
    Task RegenerateFromOriginalAsync(Guid conversationId, Guid assistantMessageId, ModelDescriptor model,
        Action<Action> originalSource, CancellationToken token) =>
        throw new NotSupportedException("This host cannot bind regeneration to the active conversation.");

    // Governed safety state
    Task<ConversationSafetySnapshot> GetSafetySnapshotAsync(Guid conversationId, CancellationToken cancellationToken);

    // Per-message actions
    Task<string> GetMessageContentAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken);
    Task DeleteMessageAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken);
    Task ForgetMessageAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken);
    Task EditUserMessageAsync(Guid conversationId, Guid messageId, string content, MessageEditMode mode, CancellationToken cancellationToken);

    // Dual-model forwarding
    Task<DualModelRun> RunDualAsync(string prompt, ModelDescriptor first, string secondModelName, DuoMode mode, CancellationToken cancellationToken);

    /// <summary>
    /// Backward-compatible send without streaming.
    /// </summary>
    Task SendAsync(ChatSpaceTurnRequest request, CancellationToken cancellationToken) =>
        SendAsync(request, null, cancellationToken);
}

public sealed record ChatSpaceConversationData(
    Conversation Conversation,
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<MessageAttachment> Attachments,
    IReadOnlyList<ConversationBranch> Branches,
    ConversationDraft? Draft)
{
    // Keep the existing positional constructor for injected/extension callers.
    // Actual backend data retains the original admitted snapshot rather than
    // claiming an order/branch receipt based on independently supplied lists.
    public ConversationPresentationSnapshot? PresentationSnapshot { get; init; }
    public IReadOnlyList<ChatSpaceToolReference> Tools { get; init; } = [];
}

/// <summary>Optional original actual backend publication boundary. Older injected
/// backends that do not retain a shared snapshot do not claim its stronger receipt.</summary>
public interface IChatSpacePresentationSnapshotOwner
{
    Task DemandPresentationCurrentAsync(ChatSpaceConversationData data, bool requireDraftRevision, CancellationToken cancellationToken);
}

/// <summary>Production persisted Chat requires the exact draft owner issued when the
/// composer was loaded. Legacy injected backends keep their original contract.</summary>
public interface IChatSpaceDraftWriteOwner
{
    Task<ConversationDraftWriteReceipt> RemoveSelectedToolAsync(ConversationDraftWriteOwner owner,
        Guid toolId, CancellationToken token) =>
        throw new NotSupportedException("This host cannot remove a saved tool.");
    bool SupportsExactDraftWrites { get; }
    Task<ConversationDraftWriteReceipt> SaveInlineDraftAsync(ConversationDraftWriteOwner owner, string content,
        IReadOnlyList<Guid> attachmentIds, IReadOnlyList<Guid> removePendingAttachmentIds, ChatInlineDraftEdit edit,
        CancellationToken token) => SaveOwnedDraftAsync(owner, content, attachmentIds, removePendingAttachmentIds, token);
    Task<ConversationDraftWriteReceipt> SaveOwnedDraftAsync(ConversationDraftWriteOwner owner, string content,
        IReadOnlyList<Guid> attachmentIds, IReadOnlyList<Guid> removePendingAttachmentIds, CancellationToken cancellationToken);
}
