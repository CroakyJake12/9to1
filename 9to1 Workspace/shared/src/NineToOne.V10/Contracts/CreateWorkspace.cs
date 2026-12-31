namespace NineToOne.V10.Contracts;

/// <summary>Create brief and candidate workflow for Frame, Wave, Motion and
/// Sculpt. The agent conversation sits beside the selected asset or timeline;
/// the brief retains source assets, output type and constraints; generated
/// candidates expose previews/playback controls, version labels and Compare,
/// Select and Refine actions. Refining targets the selected version and
/// alternatives keep existing candidates available. Selecting a candidate
/// changes only the inspected revision; Apply or Save makes it current through
/// the owning project's exact revision and applicable review; Save retains an
/// editable native result where supported and flattened/rendered output
/// identifies its format; export separates destination and output settings;
/// failures keep the last valid candidate and revision request accessible;
/// partial renders remain labelled incomplete.</summary>
public sealed record CreateSourceAsset(
    string AssetId,
    string Kind,
    string Revision);

public sealed record CreateBriefStartRequest(
    string WorkspaceId,
    string App,
    string TargetKind,
    string TargetId,
    string TargetRevision,
    IReadOnlyList<CreateSourceAsset> SourceAssets,
    string OutputType,
    IReadOnlyList<string> Constraints,
    string ProjectRevision,
    string? ConversationId = null);

public sealed record CreateCandidateAction(
    string Action,
    string Label,
    string Icon,
    bool Enabled);

public sealed record CreateCandidateView(
    string WorkspaceId,
    string CandidateId,
    string VersionLabel,
    string PreviewKind,
    string PreviewReference,
    IReadOnlyList<string> PlaybackControls,
    string RenderState,
    string Format,
    bool EditableNative,
    bool IsInspected,
    bool IsCurrent,
    string? DerivedFromCandidateId,
    string? RefineInstruction,
    IReadOnlyList<CreateCandidateAction> Actions,
    string Message,
    DateTimeOffset At);

public sealed record CreateCandidateGenerateRequest(
    string CandidateId,
    string VersionLabel,
    string PreviewKind,
    string PreviewReference,
    IReadOnlyList<string>? PlaybackControls,
    string RenderState,
    string Format,
    bool EditableNative);

public sealed record CreateCandidateRefineRequest(
    string CandidateId,
    string VersionLabel,
    string RefineInstruction,
    string PreviewKind,
    string PreviewReference,
    IReadOnlyList<string>? PlaybackControls,
    string RenderState,
    string Format,
    bool EditableNative);

public sealed record CreateCandidateComparisonView(
    string WorkspaceId,
    string LeftCandidateId,
    string RightCandidateId,
    string LeftVersionLabel,
    string RightVersionLabel,
    string LeftPreviewReference,
    string RightPreviewReference,
    string Comparison,
    string Message,
    DateTimeOffset At);

public sealed record CreateCandidateCommitRequest(
    string Mode,
    string ExpectedProjectRevision,
    string ResultingProjectRevision,
    bool RequiresReview,
    string? ReviewRef,
    bool Flattened,
    string? OutputFormat = null);

public sealed record CreateGenerationFailureRequest(
    string RequestId,
    string RequestedVersionLabel,
    string Reason);

public sealed record CreateExportPlanRequest(
    string ExportId,
    string CandidateId,
    string Destination,
    IReadOnlyDictionary<string, string> OutputSettings,
    string Format);

public sealed record CreateExportCompletionRequest(
    bool Success,
    bool PartialRender,
    string? OutputReference,
    string? FailureReason = null);

public sealed record CreateExportView(
    string WorkspaceId,
    string ExportId,
    string CandidateId,
    string Destination,
    IReadOnlyDictionary<string, string> OutputSettings,
    string Format,
    string State,
    bool Incomplete,
    string? OutputReference,
    string? FailureReason,
    string Message,
    DateTimeOffset At);

public sealed record CreateFailureView(
    string WorkspaceId,
    string FailureId,
    string OperationKind,
    string Reason,
    string? RequestedVersionLabel,
    string? Destination,
    string? Format,
    DateTimeOffset At);

public sealed record CreateWorkspaceView(
    string WorkspaceId,
    string PrincipalId,
    string App,
    string AppLabel,
    string TargetKind,
    string TargetId,
    string TargetRevision,
    string ConversationId,
    string ConversationPosition,
    bool ConversationBesideSelection,
    IReadOnlyList<CreateSourceAsset> SourceAssets,
    string OutputType,
    IReadOnlyList<string> Constraints,
    string ProjectRevision,
    string? InspectedCandidateId,
    string? CurrentCandidateId,
    string? LastValidCandidateId,
    bool? RetainedEditableNative,
    string? CommittedOutputFormat,
    IReadOnlyList<CreateCandidateView> Candidates,
    IReadOnlyList<CreateFailureView> Failures,
    IReadOnlyList<CreateExportView> Exports,
    string Message,
    DateTimeOffset UpdatedAt);

/// <summary>Saved constraints for one source revision. Opening the full
/// workspace still requires a fresh ownership and project check.</summary>
public sealed record CreateBriefSummary(string WorkspaceId, string TargetRevision,
    IReadOnlyList<string> Constraints, DateTimeOffset UpdatedAt);

public interface ICreateCandidateService
{
    Task<IReadOnlyList<CreateBriefSummary>> ListBriefsAsync(string app, string targetId,
        string workspacePrefix, RequestContext ctx, CancellationToken ct = default);
    Task<CreateWorkspaceView> StartBriefAsync(CreateBriefStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CreateWorkspaceView> OpenWorkspaceAsync(string workspaceId, RequestContext ctx,
        CancellationToken ct = default);
    Task<CreateCandidateView> OpenCandidateAsync(string workspaceId, string candidateId, RequestContext ctx,
        CancellationToken ct = default);
    Task<CreateCandidateView> GenerateCandidateAsync(string workspaceId, CreateCandidateGenerateRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<CreateCandidateView> CreateAlternativeAsync(string workspaceId, CreateCandidateGenerateRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<CreateCandidateComparisonView> CompareCandidatesAsync(string workspaceId, string leftCandidateId,
        string rightCandidateId, RequestContext ctx, CancellationToken ct = default);
    Task<CreateWorkspaceView> SelectCandidateAsync(string workspaceId, string candidateId, RequestContext ctx,
        CancellationToken ct = default);
    Task<CreateCandidateView> RefineCandidateAsync(string workspaceId, string baseCandidateId,
        CreateCandidateRefineRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CreateWorkspaceView> ApplyOrSaveCandidateAsync(string workspaceId, string candidateId,
        CreateCandidateCommitRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CreateWorkspaceView> ReportGenerationFailureAsync(string workspaceId,
        CreateGenerationFailureRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<CreateExportView> PlanExportAsync(string workspaceId, CreateExportPlanRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<CreateExportView> CompleteExportAsync(string workspaceId, string exportId,
        CreateExportCompletionRequest request, RequestContext ctx, CancellationToken ct = default);
}
