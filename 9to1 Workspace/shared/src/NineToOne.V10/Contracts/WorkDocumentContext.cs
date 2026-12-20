namespace NineToOne.V10.Contracts;

/// <summary>Selected document content context for Write, Present, Boards,
/// Canvas, Flow, Decks and Forms. The agent conversation opens beside the
/// active item; context pills identify the document and selected text, slide,
/// objects, range or cards; proposed edits appear in the editor and difference
/// view preserving surrounding content and formatting; the result can be
/// inspected at its original location and the same conversation continued in
/// Spaces.</summary>
public sealed record WorkDocumentSelection(
    string Kind,
    string SelectionId,
    string Label,
    string Revision,
    string? Excerpt = null,
    IReadOnlyList<string>? Items = null);

public sealed record WorkDocumentContextStartRequest(
    string ContextId,
    string App,
    string DocumentId,
    string DocumentTitle,
    string DocumentRevision,
    string DocumentFormat,
    string DocumentContent,
    WorkDocumentSelection Selection,
    string? ConversationId = null);

public sealed record WorkDocumentEditRequest(
    string EditId,
    string Description,
    string OriginalText,
    string ProposedText);

public sealed record WorkDocumentEditView(
    string ContextId,
    string EditId,
    string Description,
    string OriginalText,
    string ProposedText,
    string OriginalDocumentContent,
    string ProposedDocumentContent,
    string Difference,
    string DocumentFormat,
    string State,
    bool AppearsInEditor,
    bool AppearsInDifferenceView,
    bool PreservesSurroundingContent,
    bool PreservesFormatting,
    string Message,
    DateTimeOffset At);

public sealed record WorkDocumentContextView(
    string ContextId,
    string PrincipalId,
    string App,
    string AppLabel,
    string DocumentId,
    string DocumentTitle,
    string DocumentRevision,
    string DocumentFormat,
    string DocumentContent,
    string ConversationId,
    string ConversationPosition,
    bool ConversationBesideActiveItem,
    WorkDocumentSelection Selection,
    IReadOnlyList<DevelopmentContextPill> ContextPills,
    IReadOnlyList<WorkDocumentEditView> ProposedEdits,
    string Message,
    DateTimeOffset At);

public sealed record WorkDocumentInspectionView(
    string ContextId,
    string DocumentId,
    string DocumentTitle,
    string DocumentRevision,
    string OriginalLocation,
    WorkDocumentSelection Selection,
    WorkDocumentEditView ProposedEdit,
    string ConversationId,
    bool CanContinueInSpaces,
    string Message,
    DateTimeOffset At);

public interface IWorkDocumentContextService
{
    Task<WorkDocumentContextView> StartAsync(WorkDocumentContextStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<WorkDocumentContextView> OpenAsync(string contextId, RequestContext ctx, CancellationToken ct = default);
    Task<WorkDocumentEditView> ProposeEditAsync(string contextId, WorkDocumentEditRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<WorkDocumentInspectionView> InspectAtOriginalLocationAsync(string contextId, string editId,
        RequestContext ctx, CancellationToken ct = default);
    Task<WorkDocumentContextView> ContinueInSpacesAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default);
}
