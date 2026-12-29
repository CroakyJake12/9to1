using Haven.Core;

namespace Haven.Application;

/// <summary>Local saved Chat attachments belong to one exact branch and accepted
/// input. The provider checks this live observation again at dispatch. No URI,
/// credential, egress approval or attachment body is stored with the prompt.</summary>
public sealed class ChatBranchAttachmentGuard : IOriginalPrivateContextDispatchGuard
{
    private readonly IConversationProductionRepository _store;
    private readonly Guid _conversation;
    private readonly Guid _branch;
    private readonly IOriginalPrivateContextDispatchGuard? _prior;
    private readonly bool _regenerating;
    private ChatMessage? _input;
    internal AttachmentPromptContext Context { get; }
    public IReadOnlyList<string>? Images => Context.ImageBase64.Count == 0 ? null : Context.ImageBase64;

    private ChatBranchAttachmentGuard(IConversationProductionRepository store, Guid conversation, Guid branch,
        ChatMessage? existing, AttachmentPromptContext context, IOriginalPrivateContextDispatchGuard? prior)
    {
        _store = store;
        _conversation = conversation;
        _branch = branch;
        _input = existing;
        _regenerating = existing is not null;
        _prior = prior;
        Context = context with
        {
            Attachments = Array.AsReadOnly(context.Attachments.ToArray()),
            ImageBase64 = Array.AsReadOnly(context.ImageBase64.ToArray()),
            ExtractedText = context.Notices.Count == 0 ? context.ExtractedText :
                context.ExtractedText + "\n\nAttachment processing:\n" + string.Join("\n", context.Notices)
        };
    }

    public static async Task<ChatBranchAttachmentGuard> CaptureAsync(IMessageAttachmentService source,
        IConversationProductionRepository store, Conversation chat, Guid branch, IReadOnlyList<Guid> attachmentIds,
        ChatMessage? existing, GenerationOptions options, CancellationToken token)
    {
        var ids = attachmentIds.ToArray();
        if (chat.IsTemporary || chat.IsArchived || branch == Guid.Empty || ids.Length == 0 ||
            ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length ||
            existing is not null && (existing.ConversationId != chat.Id || existing.Role != MessageRole.User) ||
            options.OriginalAttachmentInput is not null || options.RequestedOriginalAttachmentLineage is not null ||
            options.OriginalPrivateContext is ChatAppReferenceGuard or ChatBranchAttachmentGuard ||
            options.RequireOriginalPrivateContext && options.OriginalPrivateContext is null)
            throw new InvalidOperationException("Reopen the original chat and review its attachments.");
        if ((await store.GetCurrentBranchAsync(chat.Id, token).ConfigureAwait(false))?.Id != branch)
            throw new InvalidOperationException("The attachment branch changed before reading.");
        var records = (await store.GetAttachmentsAsync(chat.Id, existing?.Id, token).ConfigureAwait(false))
            .Where(row => row.ConversationId == chat.Id && row.MessageId == existing?.Id &&
                (existing is not null || row.BranchId is null || row.BranchId == branch)).ToDictionary(row => row.Id);
        if (!ids.All(records.ContainsKey))
            throw new InvalidOperationException("A file is no longer attached to this draft.");
        var context = await source.BuildPromptContextAsync(chat.Id, ids, null, token).ConfigureAwait(false);
        if (context.Attachments.Count != ids.Length || !ids.ToHashSet().SetEquals(context.Attachments.Select(row => row.Id)) ||
            context.Attachments.Any(row => records[row.Id] != row))
            throw new InvalidOperationException("The attached files changed while being read.");
        return new(store, chat.Id, branch, existing, context, options.OriginalPrivateContext);
    }

    public GenerationOptions Bind(GenerationOptions options)
    {
        if (!ReferenceEquals(_prior, options.OriginalPrivateContext))
            throw new InvalidOperationException("The original chat context changed.");
        return options with
        {
            OriginalPrivateContext = this, RequireOriginalPrivateContext = true,
            RequestedRoutingConstraints = new(AllowCloud: false, AllowFallback: false) { AllowMesh = false },
            RequestedToolSelectionConstraints = new([])
        };
    }

    internal void DemandInput(Conversation chat, Guid? branch, IReadOnlyList<Guid> ids, ChatMessage? existing)
    {
        if (_conversation != chat.Id || _branch != branch || !ReferenceEquals(Volatile.Read(ref _input), existing) ||
            Context.Attachments.Count != ids.Count || !ids.ToHashSet().SetEquals(Context.Attachments.Select(row => row.Id)))
            throw new InvalidOperationException("The selected files belong to a different message.");
    }

    internal void Accept(ChatMessage accepted)
    {
        if (accepted.Role != MessageRole.User || accepted.ConversationId != _conversation ||
            Interlocked.CompareExchange(ref _input, accepted, null) is not null)
            throw new InvalidOperationException("This attachment selection already belongs to a message.");
    }

    public async Task ValidateAsync(bool actualProviderIsLocal, CancellationToken token)
    {
        if (!actualProviderIsLocal) throw new UnauthorizedAccessException("Use a local model for this attachment.");
        if (_prior is not null) await _prior.ValidateAsync(true, token).ConfigureAwait(false);
        var input = Volatile.Read(ref _input) ?? throw new InvalidOperationException("Await the original user message.");
        var linked = (await _store.GetAttachmentsAsync(_conversation, input.Id, token).ConfigureAwait(false))
            .ToDictionary(row => row.Id);
        if ((await _store.GetCurrentBranchAsync(_conversation, token).ConfigureAwait(false))?.Id != _branch ||
            Context.Attachments.Any(row => !linked.TryGetValue(row.Id, out var actual) || actual != (row with
                { MessageId = input.Id, BranchId = _regenerating ? row.BranchId : _branch, UpdatedAt = actual.UpdatedAt })))
            throw new UnauthorizedAccessException("A file or branch changed before dispatch. Review your attachments.");
    }
}
