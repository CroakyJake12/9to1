using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical Organise context for Files, Connect,
/// Planner and Automations. Selected accounts, attached items, proposed
/// move/rename original/destination pairs, calendar change date/time/timezone,
/// message draft recipients and search-result source identity are owned by
/// IOrganiseContextService; this adapter owns no organise conversation state.</summary>
internal sealed class V10OrganiseContextService
{
    private readonly V10FoundationService _foundation;

    public V10OrganiseContextService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<OrganiseConversationView> StartConversationAsync(OrganiseConversationStartRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.StartConversationAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganiseConversationView> OpenConversationAsync(string conversationId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.OpenConversationAsync(conversationId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganiseConversationView> AttachItemsAsync(string conversationId,
        IReadOnlyList<OrganiseContextItem> items, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.AttachItemsAsync(conversationId, items, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganiseMoveRenameProposalView> ProposeMoveOrRenameAsync(string conversationId,
        OrganiseMoveRenameProposalRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.ProposeMoveOrRenameAsync(conversationId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<OrganiseCalendarChangeView> ProposeCalendarChangeAsync(string conversationId,
        OrganiseCalendarChangeRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.ProposeCalendarChangeAsync(conversationId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<OrganiseMessageDraftView> OpenMessageDraftAsync(string conversationId,
        OrganiseMessageDraftRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.OpenMessageDraftAsync(conversationId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<OrganiseMessageDraftView> UpdateMessageDraftAsync(string conversationId, string draftId,
        OrganiseMessageDraftUpdate update, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.UpdateMessageDraftAsync(conversationId, draftId, update,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<OrganiseSearchSelectionView> SelectSearchResultAsync(string conversationId,
        OrganiseSearchResultSelection request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.SelectSearchResultAsync(conversationId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<OrganiseComposerBindingView> BindComposerAsync(string conversationId,
        OrganiseComposerBindingRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.BindComposerAsync(conversationId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<OrganiseComposerBindingView> OpenComposerBindingAsync(string conversationId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.OpenComposerBindingAsync(conversationId,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<OrganiseComposerBindingView> UpdateComposerDraftAsync(string conversationId,
        string unsentDraft, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.UpdateComposerDraftAsync(conversationId, unsentDraft,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<OrganiseComposerBindingView> ExpandComposerBindingAsync(string conversationId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.ExpandComposerBindingAsync(conversationId,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
