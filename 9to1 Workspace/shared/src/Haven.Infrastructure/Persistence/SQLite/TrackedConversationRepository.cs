/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/UsageTrackingConversationRepository.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns UsageTrackingConversationRepository. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// Represents usage tracking conversation repository and keeps its related state and behavior together.
/// </summary>
public sealed partial class UsageTrackingConversationRepository(
    ConversationRepository inner,
    IModelUsageRepository usageRepository,
    IProviderConfigurationStore configurations,
    IProviderPricingService pricingService,
    ProviderUsageCaptureBuffer usageCapture) : IConversationRepository, IConversationCreateOnlyRepository, IConversationCurrentBranchBoundRepository, IConversationPresentationSnapshotRepository, IConversationAdmittedChatInputRepository, ISpaceConversationSearch, ITemporaryChatSaveRepository
{
    /// <summary>
    /// Stores turn started locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly ConcurrentDictionary<Guid, long> _turnStarted = new();

    /// <summary>Pure source identity for owning application composition; grants no store access.</summary>
    public bool IsBoundToOriginalRepository(ConversationRepository sameRepository) => ReferenceEquals(inner, sameRepository);

    /// <summary>
    /// Retrieves recent async for the current operation.
    /// </summary>
    public Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken cancellationToken) =>
        inner.GetRecentAsync(mode, limit, cancellationToken);

    /// <summary>
    /// Retrieves recent in scope async for the current operation.
    /// </summary>
    public Task<IReadOnlyList<Conversation>> GetRecentInScopeAsync(ConversationScope scope, int limit, CancellationToken cancellationToken) =>
        inner.GetRecentInScopeAsync(scope, limit, cancellationToken);
    public Task<IReadOnlyList<Conversation>> GetBySpaceAsync(Guid spaceId, int limit, CancellationToken cancellationToken) =>
        inner.GetBySpaceAsync(spaceId, limit, cancellationToken);
    public Task<IReadOnlyList<Conversation>> FindSavedTitlesBySpaceAsync(Guid spaceId, string query, int limit, CancellationToken cancellationToken) =>
        inner.FindSavedTitlesBySpaceAsync(spaceId, query, limit, cancellationToken);
    public Task<IReadOnlyList<Conversation>> GetUnassignedGeneralChatsAsync(int limit, CancellationToken cancellationToken) =>
        inner.GetUnassignedGeneralChatsAsync(limit, cancellationToken);
    public Task DetachSpaceAsync(Guid spaceId, CancellationToken cancellationToken) =>
        inner.DetachSpaceAsync(spaceId, cancellationToken);

    /// <summary>
    /// Retrieves archived async for the current operation.
    /// </summary>
    public Task<IReadOnlyList<Conversation>> GetArchivedAsync(HavenMode? mode, int limit, CancellationToken cancellationToken) =>
        inner.GetArchivedAsync(mode, limit, cancellationToken);

    /// <summary>
    /// Retrieves async for the current operation.
    /// </summary>
    public Task<Conversation?> GetAsync(Guid id, CancellationToken cancellationToken) => inner.GetAsync(id, cancellationToken);
    /// <summary>
    /// Retrieves messages async for the current operation.
    /// </summary>
    public Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(Guid conversationId, CancellationToken cancellationToken) => inner.GetMessagesAsync(conversationId, cancellationToken);
    /// <summary>Forward the exact original read-only snapshot; reading history creates
    /// no input, provider request or usage record.</summary>
    public Task<ConversationPresentationSnapshot> ReadCurrentPresentationSnapshotAsync(
        Conversation admittedConversation, ConversationBranch expectedCurrentBranch, CancellationToken cancellationToken) =>
        inner.ReadCurrentPresentationSnapshotAsync(admittedConversation, expectedCurrentBranch, cancellationToken);

    /// <summary>
    /// Retrieves context messages async for the current operation.
    /// </summary>
    public Task<IReadOnlyList<ChatMessage>> GetContextMessagesAsync(Guid conversationId, CancellationToken cancellationToken) => inner.GetContextMessagesAsync(conversationId, cancellationToken);
    /// <summary>
    /// Performs upsert conversation asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task UpsertConversationAsync(Conversation conversation, CancellationToken cancellationToken) => inner.UpsertConversationAsync(conversation, cancellationToken);

    /// <summary>Forward the SAME maintained atomic create-only operation and its raw acknowledgment.
    /// Empty conversation creation records no model usage; message usage accounting stays unchanged.</summary>
    public Task<bool> TryCreateConversationAsync(Conversation original, CancellationToken cancellationToken) =>
        inner.TryCreateConversationAsync(original, cancellationToken);

    // These messages already ran as Temporary Chat; do not replay usage tracking or provider capture.
    public Task<TemporaryChatSaveReceipt> SaveTemporaryChatAsync(TemporaryChatSaveRequest request, CancellationToken cancellationToken) =>
        inner.SaveTemporaryChatAsync(request, cancellationToken);

    /// <summary>
    /// Performs add message asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task AddMessageAsync(ChatMessage message, CancellationToken cancellationToken) =>
        AddAndTrackMessageAsync(message, () => inner.AddMessageAsync(message, cancellationToken),
            () => inner.GetContextMessagesAsync(message.ConversationId, cancellationToken), cancellationToken);

    public Task UpdateMessageMetadataAsync(Guid conversationId, Guid messageId, string? metadataJson,
        CancellationToken cancellationToken) =>
        inner.UpdateMessageMetadataAsync(conversationId, messageId, metadataJson, cancellationToken);

    public IConversationBranchInvocation BindInvocation(Guid conversationId, Guid branchId) =>
        new TrackedBranchInvocation(this, inner.BindInvocation(conversationId, branchId));

    public IConversationBranchInvocation BindCurrentInvocation(Guid conversationId) =>
        new TrackedBranchInvocation(this, inner.BindCurrentInvocation(conversationId));

    public IConversationAdmittedChatInputInvocation BindAdmittedChatInput(PersistedChatInputIntent intent) =>
        new TrackedBranchInvocation(this, inner.BindAdmittedChatInput(intent));

    private sealed partial class TrackedBranchInvocation(UsageTrackingConversationRepository owner, IConversationBranchInvocation original) : IConversationAdmittedChatInputInvocation, IConversationPendingInput, ITranslationVariantSink
    {
        private readonly SemaphoreSlim _operations = new(1, 1);
        private int _closed;
        public Guid ConversationId => original.ConversationId;
        public Guid BranchId => original.BranchId;
        public Task ValidatePendingInputAsync(Conversation conversation, ChatMessage input, CancellationToken cancellationToken) =>
            WithinLifetimeAsync(async () =>
            {
                if (original is not IConversationPendingInput source)
                    throw new InvalidOperationException("The original branch cannot verify the pending input.");
                await source.ValidatePendingInputAsync(conversation, input, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        public Task AdmitExistingUserInputAsync(ChatMessage message, CancellationToken cancellationToken) =>
            WithinLifetimeAsync(async () =>
            {
                await original.AdmitExistingUserInputAsync(message, cancellationToken).ConfigureAwait(false);
                owner._turnStarted[message.ConversationId] = Stopwatch.GetTimestamp();
                return true;
            }, cancellationToken);
        public Task<PersistedChatInputAdmission> CommitInputAsync(ChatMessage message, CancellationToken cancellationToken) =>
            WithinLifetimeAsync(async () =>
            {
                if (original is not IConversationAdmittedChatInputInvocation exact)
                    throw new InvalidOperationException("The original branch cannot admit exact normal input.");
                var started = Stopwatch.GetTimestamp();
                var result = await exact.CommitInputAsync(message, cancellationToken).ConfigureAwait(false);
                if (result.Receipt is not null)
                    owner._turnStarted[message.ConversationId] = started;
                return result;
            }, cancellationToken);

        public Task AddMessageAsync(ChatMessage message, CancellationToken cancellationToken) =>
            WithinLifetimeAsync(async () =>
            {
                await owner.AddAndTrackMessageAsync(message, () => original.AddMessageAsync(message, cancellationToken),
                    () => original.GetContextMessagesAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        public Task AddTranslationVariantAsync(ChatMessage primary, ChatMessage variant, CancellationToken cancellationToken) =>
            WithinLifetimeAsync(async () =>
            {
                if (original is not ITranslationVariantSink variants)
                    throw new InvalidOperationException("The original branch cannot admit translation variants.");
                await owner.AddAndTrackMessageAsync(variant,
                    () => variants.AddTranslationVariantAsync(primary, variant, cancellationToken),
                    () => original.GetContextMessagesAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        public Task<IReadOnlyList<ChatMessage>> GetContextMessagesAsync(CancellationToken cancellationToken) =>
            WithinLifetimeAsync(() => original.GetContextMessagesAsync(cancellationToken), cancellationToken);
        public Task AddUserMessageWithAttachmentsAsync(ChatMessage message, IReadOnlyList<Guid> attachmentIds, CancellationToken cancellationToken) =>
            WithinLifetimeAsync(async () =>
            {
                await owner.AddAndTrackMessageAsync(message,
                    () => original.AddUserMessageWithAttachmentsAsync(message, attachmentIds, cancellationToken),
                    () => original.GetContextMessagesAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        private async Task<T> WithinLifetimeAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
        {
            await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                return await operation().ConfigureAwait(false);
            }
            finally { _operations.Release(); }
        }
        public async ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _closed, 1);
            await _operations.WaitAsync().ConfigureAwait(false);
            try { await original.DisposeAsync().ConfigureAwait(false); }
            finally { _operations.Release(); }
        }
    }

    private async Task AddAndTrackMessageAsync(ChatMessage message, Func<Task> write,
        Func<Task<IReadOnlyList<ChatMessage>>> readHistory, CancellationToken cancellationToken)
    {
        if (message.Role == MessageRole.User) _turnStarted[message.ConversationId] = Stopwatch.GetTimestamp();
        await write().ConfigureAwait(false);
        if (message.Role != MessageRole.Assistant) return;

        try
        {
            var expectedProvider = ResolveProviderId(message.ModelName);
            var expectedModel = ResolveModelName(message.ModelName);
            var captured = usageCapture.Consume(expectedProvider, expectedModel);
            var providerId = captured?.ProviderId ?? expectedProvider;
            var modelName = captured?.ModelName ?? expectedModel;
            var history = captured is null
                ? await readHistory().ConfigureAwait(false)
                : [];
            var inputTokens = captured?.InputTokens ?? EstimateTokens(string.Join('\n', history.Where(item => item.Id != message.Id).Select(item => item.Content)));
            var outputTokens = captured?.OutputTokens ?? EstimateTokens(message.Content);
            var measurement = captured?.Measurement ?? UsageMeasurementKind.Estimated;
            var latency = _turnStarted.TryRemove(message.ConversationId, out var started)
                ? Stopwatch.GetElapsedTime(started)
                : TimeSpan.Zero;

            decimal? cost = null;
            string? currency = null;
            if (!providerId.Equals("ollama", StringComparison.OrdinalIgnoreCase))
            {
                var configuration = await configurations.GetAsync(providerId, cancellationToken).ConfigureAwait(false);
                var pricing = configuration is null ? null : pricingService.ReadPricing(configuration);
                if (pricing is not null)
                {
                    var pricedUsage = captured ?? new ProviderUsageSnapshot(
                        providerId, modelName, inputTokens, outputTokens, null, null, measurement, DateTimeOffset.UtcNow);
                    cost = pricingService.CalculateCost(pricedUsage, pricing);
                    currency = cost is null ? null : pricing.Currency;
                }
            }

            await usageRepository.RecordAsync(new ResponseUsageEntry(
                Guid.NewGuid(),
                message.ConversationId,
                message.Id,
                new ModelUsageRecord(
                    providerId,
                    modelName,
                    inputTokens,
                    outputTokens,
                    captured?.CachedTokens,
                    captured?.ReasoningTokens,
                    cost,
                    currency,
                    measurement,
                    latency,
                    DateTimeOffset.UtcNow)), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            Debug.WriteLine("Usage recording failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Permanently removes one message from the underlying conversation store.
    /// </summary>
    public Task DeleteMessageAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken) =>
        inner.DeleteMessageAsync(conversationId, messageId, cancellationToken);

    /// <summary>
    /// Performs mark messages compacted asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task MarkMessagesCompactedAsync(Guid conversationId, IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken) =>
        inner.MarkMessagesCompactedAsync(conversationId, messageIds, cancellationToken);

    /// <summary>
    /// Retrieves context entries async for the current operation.
    /// </summary>
    public Task<IReadOnlyList<ConversationContextEntry>> GetContextEntriesAsync(Guid conversationId, CancellationToken cancellationToken) =>
        inner.GetContextEntriesAsync(conversationId, cancellationToken);

    /// <summary>
    /// Performs add context entry asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task AddContextEntryAsync(ConversationContextEntry entry, CancellationToken cancellationToken) => inner.AddContextEntryAsync(entry, cancellationToken);

    /// <summary>
    /// Deletes one context entry through the inner store; protected compact summaries remain refused there.
    /// </summary>
    public Task<bool> DeleteContextEntryAsync(Guid conversationId, Guid entryId, CancellationToken cancellationToken) =>
        inner.DeleteContextEntryAsync(conversationId, entryId, cancellationToken);
    /// <summary>
    /// Performs delete conversation asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task DeleteConversationAsync(Guid id, CancellationToken cancellationToken) => inner.DeleteConversationAsync(id, cancellationToken);

    /// <summary>
    /// Performs the estimate tokens step owned by this component.
    /// </summary>
    private static long EstimateTokens(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var bytes = Encoding.UTF8.GetByteCount(text);
        return Math.Max(1, (long)Math.Ceiling(bytes / 4d));
    }

    /// <summary>
    /// Performs the resolve provider id step owned by this component.
    /// </summary>
    private static string ResolveProviderId(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return "ollama";
        var separator = model.IndexOf(':');
        if (separator <= 0) return "ollama";
        var prefix = model[..separator];
        return prefix is "openai" or "anthropic" or "gemini" or "openrouter" or "openai-compatible" or "ollama"
            ? prefix
            : "ollama";
    }

    /// <summary>
    /// Performs the resolve model name step owned by this component.
    /// </summary>
    private static string ResolveModelName(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return "unknown";
        var provider = ResolveProviderId(model);
        return provider == "ollama" || !model.StartsWith(provider + ":", StringComparison.OrdinalIgnoreCase)
            ? model
            : model[(provider.Length + 1)..];
    }
}
