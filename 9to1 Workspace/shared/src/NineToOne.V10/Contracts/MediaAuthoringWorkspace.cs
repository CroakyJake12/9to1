namespace NineToOne.V10.Contracts;

public sealed record MediaAppBoundary(string Application, string OwnedProjectKind, bool RetainsNativeOwner);
public sealed record MediaAssetPlacement(
    string AssetName,
    string OriginalOwner,
    string Identity,
    string Revision,
    string Policy,
    bool HasInspectableLinkBack);

/// <summary>Media authoring behaviour: native work, source preservation,
/// faithful preview and application boundaries.</summary>
public sealed record MediaAuthoringRequest(
    string Action = "Open",
    string ProjectId = "project-1",
    string ProjectKind = "Frame composition",
    IReadOnlyList<string>? RetainedNativeObjects = null,
    bool SavingProjectPreservesStructures = true,
    string ExportKind = "image",
    string ExportDestination = "C:/Projects/RedVsBlue/Exports/cover.png",
    string ExportStatus = "Complete",
    bool ExportCreatesOwnOutputWithStatusAndEditableProjectRemainsAvailable = true,
    bool EditingOperation = false,
    IReadOnlyList<string>? MediaEdits = null,
    bool PreservesOriginalMedia = true,
    bool CanInspectSelectedSourceAndUndo = true,
    bool RemovingProjectPlacement = false,
    bool RemovingPlacementDeletesOriginalFile = false,
    bool SourceFileDeletionUsesSourceOwnerExplicitOperation = true,
    string PreviewProjectId = "project-1",
    string PreviewSelectionOrTime = "Scene 1 @ 00:00:05:12",
    bool PreviewIdentifiesProjectAndSelectionOrTime = true,
    string PreviewState = "Current rendered result",
    bool DistinguishableLoadingStaleUnavailableReducedQuality = true,
    bool ThumbnailWaveformCacheOrQueuedJobPresentedAsFinalOutput = false,
    IReadOnlyList<MediaAppBoundary>? AppBoundaries = null,
    IReadOnlyList<MediaAssetPlacement>? SharedAssets = null,
    bool SharedAssetsRetainOriginalOwnerIdentityAndRevision = true,
    bool CrossAppPlacementDeclaresPolicyAndInspectableLink = true);

public interface IMediaAuthoringService
{
    Task<MediaAuthoringView> ApplyAsync(MediaAuthoringRequest request, RequestContext ctx,
        CancellationToken ct = default);
}

public sealed record MediaAuthoringView(
    string SectionHeading,
    string Action,
    string ProjectId,
    string ProjectKind,
    IReadOnlyList<string> RetainedNativeObjects,
    bool EachApplicationRetainsObjectsMediaRefsAndEditableProperties,
    bool SavingProjectPreservesStructures,
    string ExportKind,
    string ExportDestination,
    string ExportStatus,
    bool ExportHasOwnOutputAndEditableProjectRemainsAvailable,
    bool EditingOperation,
    IReadOnlyList<string> MediaEdits,
    bool EditsPreserveOriginalMedia,
    bool UserCanInspectSelectedSourceAndUndoEdit,
    bool RemovingProjectPlacement,
    bool RemovingPlacementDeletesOriginalFile,
    bool SourceDeletionUsesSourceOwnerExplicitOperation,
    string PreviewProjectId,
    string PreviewSelectionOrTime,
    bool PreviewIdentifiesProjectAndSelectionOrTime,
    string PreviewState,
    bool LoadingStaleUnavailableAndReducedQualityDistinguishableFromCurrentResult,
    bool ThumbnailWaveformCacheOrQueuedJobPresentedAsFinalOutput,
    IReadOnlyList<MediaAppBoundary> AppBoundaries,
    bool ApplicationOwnershipBoundariesCorrect,
    IReadOnlyList<MediaAssetPlacement> SharedAssets,
    bool SharedAssetsRetainOriginalOwnerIdentityAndRevision,
    bool CrossAppPlacementsDeclarePolicyAndInspectableLink,
    string Message,
    DateTimeOffset At);
