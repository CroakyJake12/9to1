using Haven.Application;
using Haven.Core;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical V10 context compaction policy for
/// the most recently used conversation. It owns no compaction state: strategy,
/// draft/save boundary, retained records and audit evidence all come from the
/// shared IContextCompactionService.</summary>
internal sealed class V10ContextCompactionService : IChatCompactionPolicyReader
{
    private readonly IAuthenticatedResourceActorSource? _actors;
    private readonly V10FoundationService _foundation;
    private readonly IConversationRepository _conversations;

    public V10ContextCompactionService(V10FoundationService foundation, IConversationRepository conversations,
        IAuthenticatedResourceActorSource? actors = null)
    {
        _actors = actors;
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
        _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
    }

    // Reading policy at the response boundary never creates a Settings entry
    // or takes its editable draft. Use the actual chat, never the latest row.
    public async Task<ChatCompactionPolicy> ReadForResponseAsync(Conversation conversation, string? expectedProfile,
        CancellationToken token)
    {
        var actor = _actors is null ? null : await _actors.GetCurrentAsync(token).ConfigureAwait(false);
        if (_actors is not null && string.IsNullOrWhiteSpace(actor?.ProfileId) ||
            expectedProfile is not null && actor?.ProfileId != expectedProfile)
            throw new UnauthorizedAccessException("Reopen the chat with the original profile.");
        var key = conversation.Id.ToString("D");
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        ContextCompactionView? view;
        try { view = await runtime.ContextCompactions.OpenAsync(key, runtime.OwnerContext, token).ConfigureAwait(false); }
        catch (V10Exception missing) when (missing.Error.Code == "compaction.not_found") { view = null; }
        if (_actors is not null && actor != await _actors.GetCurrentAsync(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The current profile changed while reading the context policy.");
        if (view is null) return ChatCompactionPolicy.Default;
        if (view.Header.CurrentConversationId != key || view.FutureContextInvalidated)
            throw new InvalidOperationException("Review context compaction for this conversation before continuing.");
        var choice = view.FuturePolicyStrategy switch
        {
            "Summary" => ChatCompactionStrategy.Summary,
            "Cumulative" => ChatCompactionStrategy.Cumulative,
            "Disabled" => ChatCompactionStrategy.Disabled,
            _ => throw new InvalidDataException("The saved context strategy is unavailable.")
        };
        return new(choice, view.Header.PolicyRevision);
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
        return await PresentAsync(conversation, view, token).ConfigureAwait(false);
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
            return await PresentAsync(conversation, changed, token).ConfigureAwait(false);
        }
        catch (V10Exception conflict) when (conflict.Error.Code == "compaction.changed")
        {
            var latest = await owner.OpenAsync(displayed.Header.CurrentConversationId, runtime.OwnerContext, token)
                .ConfigureAwait(false);
            return (await PresentAsync(conversation, latest, token).ConfigureAwait(false)) with
            {
                Message = "This conversation changed in another view. Nothing was saved. Review the current choice."
            };
        }
    }

    private async Task<ContextCompactionView> PresentAsync(Conversation conversation, ContextCompactionView view,
        CancellationToken token)
    {
        if (view.Header.CurrentConversationId != conversation.Id.ToString("D"))
            throw new InvalidOperationException("The saved settings do not match this conversation.");
        var title = string.IsNullOrWhiteSpace(conversation.Title) ? "Untitled conversation" : conversation.Title;
        var rows = view.ActiveContextRows.ToList();
        if (conversation.SpaceId == SpaceRegistry.ChatSpaceId &&
            _conversations is IConversationPromptContextRepository contexts)
        {
            // Use the branch owner's already validated coverage and the
            // ordinary transcript receipt. Keep message content out of Settings.
            try
            {
                var context = await contexts.GetPromptContextAsync(conversation.Id, token).ConfigureAwait(false);
                if (context.ConversationId != conversation.Id)
                    throw new InvalidDataException("The current branch could not be verified.");
                var last = context.OriginalMessages.LastOrDefault(row => row.Role == MessageRole.Assistant);
                var usage = last is null ? null : ChatResponseProgress.For(last).Usage;
                rows.Add(new("Last response usage", usage?.Display ?? "No usage recorded"));
                if (usage?.Strategy is "Cumulative" or "Summary" or "Disabled")
                {
                    rows.Add(new("Last response strategy", usage.Strategy));
                    if (usage.ReviewedReplacements > 0 && usage.ReviewedReplacements == usage.Compactions)
                        rows.Add(new("Replacements reviewed", usage.ReviewedReplacements.ToString()));
                }
                rows.Add(new("Saved summaries on this branch", context.Compactions.Count.ToString()));
                var reviewed = context.Compactions.Count(ChatCompactionResult.HasReviewNote);
                if (reviewed > 0)
                    rows.Add(new("Summaries approved by a separate review", reviewed.ToString()));
            }
            catch (Exception unavailable) when (unavailable is IOException or InvalidDataException or
                System.Data.Common.DbException or System.Text.Json.JsonException or InvalidOperationException)
            {
                // A failure of this optional read cannot undo an acknowledged
                // policy save or turn unverified usage into a zero measurement.
                rows.Add(new("Last response usage", "Unavailable for this branch"));
            }
        }
        return view with
        {
            ActiveContextRows = rows.AsReadOnly(),
            Header = view.Header with
            {
                Subtitle = $"{title} · {conversation.UpdatedAt.ToLocalTime():d MMM yyyy HH:mm:ss}"
            }
        };
    }
}
