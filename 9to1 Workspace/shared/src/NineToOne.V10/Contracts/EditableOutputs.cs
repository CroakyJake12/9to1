namespace NineToOne.V10.Contracts;

/// <summary>Editable output and review. A requested editable result opens in
/// its native app with its sections, objects and relationships intact. The
/// output card distinguishes the saved native item from a preview, exported
/// file or shared version. Source-backed claims link to their source;
/// calculations and layout checks link to evidence or show the outstanding
/// limitation. A task changing several related items lists them separately and
/// keeps completed changes available if another item fails.</summary>
public sealed record EditableOutputObject(
    string ObjectId,
    string Kind,
    string Label);

public sealed record EditableOutputSection(
    string SectionId,
    string Title,
    IReadOnlyList<string> ObjectIds);

public sealed record EditableOutputRelationship(
    string RelationshipId,
    string Kind,
    string FromObjectId,
    string ToObjectId);

public sealed record EditableOutputRepresentation(
    string Reference,
    string Format,
    string? Label = null);

public sealed record EditableOutputOpenRequest(
    string OutputId,
    string? TaskId,
    string NativeApp,
    string Title,
    string NativeItemReference,
    string NativeFormat,
    IReadOnlyList<EditableOutputSection> Sections,
    IReadOnlyList<EditableOutputObject> Objects,
    IReadOnlyList<EditableOutputRelationship> Relationships,
    EditableOutputRepresentation? Preview = null,
    EditableOutputRepresentation? ExportedFile = null,
    EditableOutputRepresentation? SharedVersion = null,
    string? ConversationId = null);

public sealed record EditableOutputArtifactView(
    string ArtifactId,
    string Kind,
    string Label,
    string Reference,
    string Format,
    bool Editable,
    bool IsSavedNativeItem,
    bool IsPreview,
    bool IsExportedFile,
    bool IsSharedVersion,
    string Distinction);

public sealed record EditableOutputEvidenceRequest(
    string LinkId,
    string Kind,
    string Claim,
    string? Target = null,
    string Status = "linked",
    string? Limitation = null);

public sealed record EditableOutputClaimLinkView(
    string OutputId,
    string LinkId,
    string Kind,
    string Claim,
    string? Target,
    string Status,
    string? Limitation,
    string Message,
    DateTimeOffset At);

public sealed record EditableOutputCardView(
    string OutputId,
    string PrincipalId,
    string? TaskId,
    string NativeApp,
    string Title,
    string NativeItemReference,
    string NativeFormat,
    IReadOnlyList<EditableOutputSection> Sections,
    IReadOnlyList<EditableOutputObject> Objects,
    IReadOnlyList<EditableOutputRelationship> Relationships,
    IReadOnlyList<EditableOutputArtifactView> CardArtifacts,
    bool OpenedInNativeApp,
    bool NativeSectionsObjectsAndRelationshipsIntact,
    IReadOnlyList<EditableOutputClaimLinkView> Claims,
    string ConversationId,
    string? ConversationPosition,
    string Message,
    DateTimeOffset At);

public sealed record EditableOutputChangeItemRequest(
    string ItemId,
    string Kind,
    string Description,
    string Target);

public sealed record EditableOutputChangeSetRequest(
    string ChangeSetId,
    string TaskId,
    string Title,
    IReadOnlyList<EditableOutputChangeItemRequest> Items);

public sealed record EditableOutputChangeResultRequest(
    string State,
    string? ResultReference = null,
    string? FailureReason = null);

public sealed record EditableOutputChangeItemView(
    string ChangeSetId,
    string ItemId,
    string Kind,
    string Description,
    string Target,
    string State,
    string? ResultReference,
    string? FailureReason,
    bool CanRetry,
    string Message,
    DateTimeOffset At);

public sealed record EditableOutputChangeSetView(
    string ChangeSetId,
    string TaskId,
    string Title,
    IReadOnlyList<EditableOutputChangeItemView> Items,
    IReadOnlyList<EditableOutputChangeItemView> CompletedItems,
    IReadOnlyList<EditableOutputChangeItemView> FailedItems,
    IReadOnlyList<EditableOutputChangeItemView> PendingItems,
    string State,
    string Message,
    DateTimeOffset UpdatedAt);

public interface IEditableOutputService
{
    Task<EditableOutputCardView> OpenEditableResultAsync(EditableOutputOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<EditableOutputCardView> OpenOutputCardAsync(string outputId, RequestContext ctx,
        CancellationToken ct = default);
    Task<EditableOutputClaimLinkView> LinkClaimAsync(string outputId, EditableOutputEvidenceRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<EditableOutputChangeSetView> StartChangeSetAsync(EditableOutputChangeSetRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<EditableOutputChangeSetView> OpenChangeSetAsync(string changeSetId, RequestContext ctx,
        CancellationToken ct = default);
    Task<EditableOutputChangeItemView> RecordChangeResultAsync(string changeSetId, string itemId,
        EditableOutputChangeResultRequest result, RequestContext ctx, CancellationToken ct = default);
}
