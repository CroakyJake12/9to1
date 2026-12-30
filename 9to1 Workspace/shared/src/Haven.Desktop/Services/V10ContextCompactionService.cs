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

    public async Task<ContextCompactionView?> OpenCurrentAsync(Guid? target, CancellationToken token)
    {
        var conversation = target is { } id
            ? await _conversations.GetAsync(id, token).ConfigureAwait(false)
            : (await _conversations.GetRecentAsync(null, 1, token).ConfigureAwait(false)).FirstOrDefault();
        if (conversation is not { IsArchived: false, IsTemporary: false } ||
            target.HasValue && (conversation.Id != target.Value || conversation.Mode != HavenMode.Chat ||
                conversation.Kind != ConversationKind.Chat || conversation.SpaceId != SpaceRegistry.ChatSpaceId)) return null;
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var key = conversation.Id.ToString("D");
        var owner = runtime.ContextCompactions;
        ContextCompactionView view;
        try { view = await owner.OpenAsync(key, runtime.OwnerContext, token).ConfigureAwait(false); }
        catch (V10Exception missing) when (missing.Error.Code == "compaction.not_found")
        {
            try
            {
                view = await owner.CreateAsync(new ContextCompactionCreateRequest(key),
                    runtime.OwnerContext, token).ConfigureAwait(false);
            }
            catch (V10Exception race) when (race.Error.Code == "compaction.exists")
            {
                view = await owner.OpenAsync(key, runtime.OwnerContext, token).ConfigureAwait(false);
            }
        }
        return Present(conversation, view);
    }

    public async Task<ContextCompactionView?> ChangeAsync(ContextCompactionView displayed, string? draft,
        CancellationToken token)
    {
        if (!Guid.TryParseExact(displayed.Header.CurrentConversationId, "D", out var id) || id == Guid.Empty)
            throw new InvalidOperationException("Reopen the selected conversation.");
        var conversation = await _conversations.GetAsync(id, token).ConfigureAwait(false);
        if (conversation is not { IsArchived: false, IsTemporary: false } || conversation.Id != id) return null;
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var owner = runtime.ContextCompactions;
        try
        {
            var changed = draft is null
                ? await owner.SaveObservedStrategyAsync(displayed, runtime.OwnerContext, token).ConfigureAwait(false)
                : await owner.SelectObservedStrategyAsync(displayed, draft, runtime.OwnerContext, token).ConfigureAwait(false);
            return Present(conversation, changed);
        }
        catch (V10Exception conflict) when (conflict.Error.Code == "compaction.changed")
        {
            var latest = await owner.OpenAsync(displayed.Header.CurrentConversationId, runtime.OwnerContext, token)
                .ConfigureAwait(false);
            return Present(conversation, latest) with
            {
                Message = "This conversation changed in another view. Nothing was saved. Review the current choice."
            };
        }
    }

    private static ContextCompactionView Present(Conversation conversation, ContextCompactionView view)
    {
        if (view.Header.CurrentConversationId != conversation.Id.ToString("D"))
            throw new InvalidOperationException("The saved settings do not match this conversation.");
        var title = string.IsNullOrWhiteSpace(conversation.Title) ? "Untitled conversation" : conversation.Title;
        return view with
        {
            Header = view.Header with
            {
                Subtitle = $"{title} · {conversation.UpdatedAt.ToLocalTime():d MMM yyyy HH:mm:ss} · {view.Header.PolicyRevision}"
            }
        };
    }
}
