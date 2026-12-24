namespace NineToOne.V10.Contracts;

/// <summary>Build project workspaces across Code/Sites/Stacks/Games views,
/// distinct setup draft/source edit/saved revision/proposed change/executed
/// result states, and truthful site preview/command review/Stacks resolution.</summary>
public sealed record BuildRecentWorkView(
    string ProjectId,
    string Name,
    string Type,
    string Revision);

public sealed record BuildStartView(
    IReadOnlyList<BuildRecentWorkView> RecentWork,
    bool BringsRecentWorkOpeningAndPrepareTogether,
    IReadOnlyList<string> ProjectWorkspaceSurfaces,
    IReadOnlyList<string> AddressableApps,
    bool AppsRemainSeparatelyAddressable,
    string OpenExistingWorkLabel,
    string PrepareNewProjectLabel,
    bool OpeningProjectSelectsOwningWorkspace,
    bool OpeningProjectStartsBuild,
    bool OpeningProjectPublishesSite,
    bool OpeningProjectRunsTerminalCommand,
    bool OpeningProjectStartsVirtualMachine,
    string Message,
    DateTimeOffset At);

public sealed record BuildProjectViewItemView(
    string ViewName,
    string OwningWorkspace,
    string ProjectId,
    string ObjectId,
    string Revision,
    string InspectingMode);

public sealed record BuildCrossAppReferenceView(
    string ResourceId,
    string OwningApp,
    string SavingState,
    string Revision);

public sealed record BuildProjectWorkspaceRequest(
    string ProjectId,
    string SelectedView = "Code",
    string? SelectedObjectId = null,
    string? DisplayName = null);

public sealed record BuildProjectWorkspaceView(
    string ProjectId,
    string ProjectName,
    string ProjectType,
    string Revision,
    string SelectedView,
    string SelectedObjectId,
    string OwningWorkspace,
    IReadOnlyList<BuildProjectViewItemView> Views,
    bool SameProjectSourceFilesAndRevisionAcrossViews,
    bool PreservesProjectAndObjectIdentityOnViewChange,
    IReadOnlyList<string> VisualPageRepresentations,
    bool VisualPageComponentOutlineAndSourceAreSameWork,
    IReadOnlyList<string> GameViews,
    bool GamesSceneEntitiesComponentsHudDevelopmentWithinOneProject,
    IReadOnlyList<BuildCrossAppReferenceView> CrossAppReferences,
    bool CrossAppResourcesOwnedByRespectiveApps,
    bool OwnSavingAndRevisionStatesPreserved,
    string Message,
    DateTimeOffset At);

public sealed record BuildSetupDraftRequest(
    string Name,
    string Destination,
    string StartingPoint);

public sealed record BuildSetupDraftView(
    string DraftId,
    string Name,
    string Destination,
    string StartingPoint,
    string State,
    bool SetupDraftRetained,
    bool SourceFilesExist,
    bool SavingSetupRetainsNameDestinationStartingPoint,
    bool DoesNotClaimSourceFilesExist,
    string Message,
    DateTimeOffset At);

public sealed record BuildSourceEditRequest(
    string ProjectId,
    string FileId,
    string Revision,
    string DraftContent,
    bool HasError = false,
    string? ErrorMessage = null,
    string? LastValidPreview = null);

public sealed record BuildSourceEditView(
    string ProjectId,
    string FileId,
    string Revision,
    string DraftContent,
    string State,
    bool EditableDraftRetained,
    string? ErrorMessage,
    string? LastValidPreview,
    bool IdentifiesLastValidPreview,
    bool UnsavedSourceEditDistinctFromSavedRevision,
    string Message,
    DateTimeOffset At);

public sealed record BuildSourceSaveRequest(
    string ProjectId,
    string FileId,
    string Content);

public sealed record BuildSourceRevisionView(
    string ProjectId,
    string FileId,
    string Revision,
    string Content,
    string State,
    bool SavedRevisionDistinctFromUnsavedEdit,
    string Message,
    DateTimeOffset At);

public sealed record BuildSitePreviewRequest(
    string ProjectId,
    string SiteId,
    string Revision,
    string? PreviewTarget = null);

public sealed record BuildSitePreviewView(
    string ProjectId,
    string SiteId,
    string Revision,
    string State,
    bool PreviewedSiteNotPublished,
    bool Published,
    string PreviewTarget,
    string Message,
    DateTimeOffset At);

public sealed record BuildTerminalCommandRequest(
    string ProjectId,
    string SessionId,
    string WorkingDirectory,
    string PrivilegeContext,
    string Command,
    bool Approved = false,
    bool Rejected = false);

public sealed record BuildCommandReviewView(
    string ProjectId,
    string SessionId,
    string WorkingDirectory,
    string PrivilegeContext,
    string Command,
    string State,
    bool ReviewedNotExecuted,
    bool Executed,
    bool RejectionRetainsOriginalWork,
    string Message,
    DateTimeOffset At);

public sealed record BuildStacksConflictRequest(
    string ProjectId,
    string Domain,
    string BaseRevision,
    string LocalRevision,
    string IncomingRevision,
    bool Accepted = false,
    bool Rejected = false);

public sealed record BuildStacksConflictView(
    string ProjectId,
    string Domain,
    string BaseRevision,
    string LocalRevision,
    string IncomingRevision,
    string State,
    bool AcceptedWithoutMergingDoesNotMerge,
    bool Merged,
    bool RetainsOriginalWork,
    string Message,
    DateTimeOffset At);

public sealed record BuildExecutionResultRequest(
    string ProjectId,
    string ResultId,
    string Command,
    string Output,
    int ExitCode);

public sealed record BuildExecutionResultView(
    string ProjectId,
    string ResultId,
    string Command,
    string Output,
    int ExitCode,
    string State,
    bool Executed,
    bool DistinctFromProposedAndSavedWork,
    string Message,
    DateTimeOffset At);

public interface IBuildWorkspaceService
{
    Task<BuildStartView> OpenStartAsync(RequestContext ctx, CancellationToken ct = default);
    Task<BuildProjectWorkspaceView> OpenProjectWorkspaceAsync(BuildProjectWorkspaceRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildSetupDraftView> SaveSetupDraftAsync(BuildSetupDraftRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<BuildSourceEditView> OpenSourceEditAsync(BuildSourceEditRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<BuildSourceRevisionView> SaveSourceRevisionAsync(BuildSourceSaveRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<BuildSitePreviewView> PreviewSiteAsync(BuildSitePreviewRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<BuildCommandReviewView> ReviewTerminalCommandAsync(BuildTerminalCommandRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildStacksConflictView> ResolveStacksConflictAsync(BuildStacksConflictRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildExecutionResultView> RecordExecutionAsync(BuildExecutionResultRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildImmersiveView> ApplyImmersiveWorkspaceAsync(BuildImmersiveRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildImmersiveToolsView> ApplyImmersiveToolsAsync(BuildImmersiveToolsRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildDiagnosticsStatusView> ApplyDiagnosticsStatusAsync(BuildDiagnosticsStatusRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
