using Haven.Application;
using Haven.Core;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical V10 context compaction policy for
/// the most recently used conversation. It owns no compaction state: strategy,
/// draft/save boundary, retained records and audit evidence all come from the
/// shared IContextCompactionService.</summary>
internal sealed class V10ContextCompactionService
{
    private readonly V10FoundationService _foundation;
    private readonly IConversationRepository _conversations;

    public V10ContextCompactionService(V10FoundationService foundation, IConversationRepository conversations)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
        _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
    }

    public async Task<ContextCompactionView?> OpenCurrentAsync(CancellationToken token = default)
    {
        var conversation = await CurrentConversationAsync(token).ConfigureAwait(false);
        if (conversation is null) return null;
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var id = conversation.Id.ToString("D");
        try
        {
            return await runtime.ContextCompactions.OpenAsync(id, runtime.OwnerContext, token).ConfigureAwait(false);
        }
        catch (V10Exception missing) when (missing.Error.Code is "compaction.not_found")
        {
            return await runtime.ContextCompactions.CreateAsync(
                new ContextCompactionCreateRequest(id), runtime.OwnerContext, token).ConfigureAwait(false);
        }
    }

    public async Task<ContextCompactionView?> SelectStrategyAsync(string strategy, CancellationToken token = default)
    {
        var conversation = await CurrentConversationAsync(token).ConfigureAwait(false);
        if (conversation is null) return null;
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var id = conversation.Id.ToString("D");
        try
        {
            return await runtime.ContextCompactions.SelectStrategyAsync(id, strategy, runtime.OwnerContext, token)
                .ConfigureAwait(false);
        }
        catch (V10Exception missing) when (missing.Error.Code is "compaction.not_found")
        {
            await runtime.ContextCompactions.CreateAsync(new ContextCompactionCreateRequest(id), runtime.OwnerContext, token)
                .ConfigureAwait(false);
            return await runtime.ContextCompactions.SelectStrategyAsync(id, strategy, runtime.OwnerContext, token)
                .ConfigureAwait(false);
        }
    }

    public async Task<ContextCompactionView?> SaveForNextResponseAsync(CancellationToken token = default)
    {
        var conversation = await CurrentConversationAsync(token).ConfigureAwait(false);
        if (conversation is null) return null;
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var id = conversation.Id.ToString("D");
        try
        {
            return await runtime.ContextCompactions.SaveForNextResponseAsync(id, runtime.OwnerContext, token)
                .ConfigureAwait(false);
        }
        catch (V10Exception missing) when (missing.Error.Code is "compaction.not_found")
        {
            return await runtime.ContextCompactions.CreateAsync(new ContextCompactionCreateRequest(id), runtime.OwnerContext, token)
                .ConfigureAwait(false);
        }
    }

    private async Task<Conversation?> CurrentConversationAsync(CancellationToken token)
    {
        var recent = await _conversations.GetRecentAsync(null, 1, token).ConfigureAwait(false);
        return recent.Count == 0 ? null : recent[0];
    }
}
