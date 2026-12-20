namespace NineToOne.V10.Contracts;

/// <summary>Organise context for Files, Connect, Planner and Automations.
/// Attaches the selected account and items to an embedded conversation; a
/// proposed move/rename shows original and destination; a calendar change
/// shows date, time and timezone; a message action opens an editable draft
/// with its recipients; selecting a search result opens the actual item and
/// retains its source identity in the task.</summary>
public sealed record OrganiseContextItem(
    string ItemId,
    string Kind,
    string Title,
    string Revision,
    string? SourceApp = null);

public sealed record OrganiseConversationStartRequest(
    string ConversationId,
    string App,
    string AccountId,
    string AccountLabel,
    IReadOnlyList<OrganiseContextItem> Items);

public sealed record OrganiseAccountView(
    string AccountId,
    string AccountLabel);

public sealed record OrganiseItemView(
    string ItemId,
    string Kind,
    string Title,
    string Revision,
    string SourceApp,
    string SourceIdentity);

public sealed record OrganiseMoveRenameProposalRequest(
    string ProposalId,
    string ItemId,
    string ChangeKind,
    string Original,
    string Destination);

public sealed record OrganiseMoveRenameProposalView(
    string ProposalId,
    string ConversationId,
    string ItemId,
    string ItemTitle,
    string ChangeKind,
    string Original,
    string Destination,
    string State,
    string Message,
    DateTimeOffset At);

public sealed record OrganiseCalendarChangeRequest(
    string ProposalId,
    string EventId,
    string EventTitle,
    string OriginalDate,
    string OriginalTime,
    string OriginalTimezone,
    string NewDate,
    string NewTime,
    string NewTimezone);

public sealed record OrganiseCalendarChangeView(
    string ProposalId,
    string ConversationId,
    string EventId,
    string EventTitle,
    string OriginalDate,
    string OriginalTime,
    string OriginalTimezone,
    string NewDate,
    string NewTime,
    string NewTimezone,
    string State,
    string Message,
    DateTimeOffset At);

public sealed record OrganiseMessageDraftRequest(
    string DraftId,
    string ActionId,
    IReadOnlyList<string> Recipients,
    string Subject,
    string Body);

public sealed record OrganiseMessageDraftUpdate(
    IReadOnlyList<string> Recipients,
    string Subject,
    string Body);

public sealed record OrganiseMessageDraftView(
    string DraftId,
    string ConversationId,
    string ActionId,
    IReadOnlyList<string> Recipients,
    string Subject,
    string Body,
    string State,
    bool Editable,
    bool Sent,
    string Message,
    DateTimeOffset At);

public sealed record OrganiseSearchResultSelection(
    string ResultId,
    string SourceApp,
    ResourceRef Resource,
    string Revision,
    string Title,
    string Snippet,
    string? MatchedAnchor = null);

public sealed record OrganiseSearchSelectionView(
    string ConversationId,
    string SelectionId,
    string ResultId,
    string SourceApp,
    string SourceIdentity,
    ResourceRef? Resource,
    string? Revision,
    string? Title,
    string? Snippet,
    string? MatchedAnchor,
    bool Opened,
    string Outcome,
    ResourceRef? Target,
    bool RetainedInTask,
    string Message,
    DateTimeOffset At);

public sealed record OrganiseConversationView(
    string ConversationId,
    string App,
    string AppLabel,
    OrganiseAccountView Account,
    IReadOnlyList<OrganiseItemView> SelectedItems,
    IReadOnlyList<OrganiseMoveRenameProposalView> ProposedMovesRenames,
    IReadOnlyList<OrganiseCalendarChangeView> CalendarChanges,
    IReadOnlyList<OrganiseMessageDraftView> MessageDrafts,
    IReadOnlyList<OrganiseSearchSelectionView> SearchSelections,
    string Message,
    DateTimeOffset At);

public interface IOrganiseContextService
{
    Task<OrganiseConversationView> StartConversationAsync(OrganiseConversationStartRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganiseConversationView> OpenConversationAsync(string conversationId, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganiseConversationView> AttachItemsAsync(string conversationId,
        IReadOnlyList<OrganiseContextItem> items, RequestContext ctx, CancellationToken ct = default);
    Task<OrganiseMoveRenameProposalView> ProposeMoveOrRenameAsync(string conversationId,
        OrganiseMoveRenameProposalRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganiseCalendarChangeView> ProposeCalendarChangeAsync(string conversationId,
        OrganiseCalendarChangeRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganiseMessageDraftView> OpenMessageDraftAsync(string conversationId,
        OrganiseMessageDraftRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganiseMessageDraftView> UpdateMessageDraftAsync(string conversationId, string draftId,
        OrganiseMessageDraftUpdate update, RequestContext ctx, CancellationToken ct = default);
    Task<OrganiseSearchSelectionView> SelectSearchResultAsync(string conversationId,
        OrganiseSearchResultSelection request, RequestContext ctx, CancellationToken ct = default);
}
