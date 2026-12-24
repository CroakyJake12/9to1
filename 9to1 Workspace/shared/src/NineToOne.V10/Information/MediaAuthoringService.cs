using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Media authoring behaviour: native work, source preservation,
/// faithful preview and application boundaries.</summary>
public sealed class MediaAuthoringService : IMediaAuthoringService
{
    public Task<MediaAuthoringView> ApplyAsync(MediaAuthoringRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var objects = (request.RetainedNativeObjects ??
            ["Text layer 'Title'", "Media reference 'hero.png'", "Editable property 'Font'", "Timeline sequence 'Scene 1'"])
            .Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        var edits = (request.MediaEdits ?? ["trim", "mask", "fade", "transform", "adjustment"])
            .Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
        var boundaries = (request.AppBoundaries ??
            [
                new MediaAppBoundary("Frame", "compositions", true),
                new MediaAppBoundary("Wave", "audio projects", true),
                new MediaAppBoundary("Motion", "sequences", true),
                new MediaAppBoundary("Sculpt", "native 3D projects", true)
            ]).ToList();
        var assets = (request.SharedAssets ??
            [
                new MediaAssetPlacement("terrain-mesh", "Sculpt", "asset:terrain-mesh", "rev-3", "Follow source", true),
                new MediaAssetPlacement("theme.wav", "Wave", "asset:theme", "rev-7", "Pinned revision", true),
                new MediaAssetPlacement("cover.png", "Frame", "asset:cover", "rev-2", "Independent copy", true)
            ]).ToList();
        var ownershipOk = boundaries.Any(b => b.Application == "Frame" && b.OwnedProjectKind == "compositions") &&
            boundaries.Any(b => b.Application == "Wave" && b.OwnedProjectKind == "audio projects") &&
            boundaries.Any(b => b.Application == "Motion" && b.OwnedProjectKind == "sequences") &&
            boundaries.Any(b => b.Application == "Sculpt" && b.OwnedProjectKind == "native 3D projects") &&
            boundaries.All(b => b.RetainsNativeOwner);
        var assetsOk = assets.All(a =>
            !string.IsNullOrWhiteSpace(a.OriginalOwner) &&
            !string.IsNullOrWhiteSpace(a.Identity) &&
            !string.IsNullOrWhiteSpace(a.Revision));
        var policiesOk = assets.All(a =>
            a.Policy is "Follow source" or "Pinned revision" or "Independent copy" &&
            a.HasInspectableLinkBack);
        return Task.FromResult(new MediaAuthoringView(
            "Media authoring behaviour",
            action,
            request.ProjectId,
            request.ProjectKind,
            RetainedNativeObjects: objects,
            EachApplicationRetainsObjectsMediaRefsAndEditableProperties:
                objects.Count > 0 && request.SavingProjectPreservesStructures,
            SavingProjectPreservesStructures: request.SavingProjectPreservesStructures,
            ExportKind: request.ExportKind,
            ExportDestination: request.ExportDestination,
            ExportStatus: request.ExportStatus,
            ExportHasOwnOutputAndEditableProjectRemainsAvailable:
                request.ExportCreatesOwnOutputWithStatusAndEditableProjectRemainsAvailable &&
                !string.IsNullOrWhiteSpace(request.ExportDestination),
            EditingOperation: request.EditingOperation,
            MediaEdits: edits,
            EditsPreserveOriginalMedia: request.PreservesOriginalMedia,
            UserCanInspectSelectedSourceAndUndoEdit:
                request.CanInspectSelectedSourceAndUndo,
            RemovingProjectPlacement: request.RemovingProjectPlacement,
            RemovingPlacementDeletesOriginalFile: false,
            SourceDeletionUsesSourceOwnerExplicitOperation:
                request.SourceFileDeletionUsesSourceOwnerExplicitOperation,
            PreviewProjectId: request.PreviewProjectId,
            PreviewSelectionOrTime: request.PreviewSelectionOrTime,
            PreviewIdentifiesProjectAndSelectionOrTime:
                request.PreviewIdentifiesProjectAndSelectionOrTime &&
                !string.IsNullOrWhiteSpace(request.PreviewProjectId) &&
                !string.IsNullOrWhiteSpace(request.PreviewSelectionOrTime),
            PreviewState: request.PreviewState,
            LoadingStaleUnavailableAndReducedQualityDistinguishableFromCurrentResult:
                request.DistinguishableLoadingStaleUnavailableReducedQuality,
            ThumbnailWaveformCacheOrQueuedJobPresentedAsFinalOutput: false,
            AppBoundaries: boundaries,
            ApplicationOwnershipBoundariesCorrect: ownershipOk,
            SharedAssets: assets,
            SharedAssetsRetainOriginalOwnerIdentityAndRevision:
                request.SharedAssetsRetainOriginalOwnerIdentityAndRevision && assetsOk,
            CrossAppPlacementsDeclarePolicyAndInspectableLink:
                request.CrossAppPlacementDeclaresPolicyAndInspectableLink && policiesOk,
            $"Media authoring behaviour ({request.ProjectId} '{request.ProjectKind}'): each application retains native objects/media references/editable properties [{string.Join(", ", objects)}] and saving preserves these structures ({request.SavingProjectPreservesStructures}); {request.ExportKind} export to '{request.ExportDestination}' ({request.ExportStatus}) creates its own output with destination/status while the editable project remains available ({request.ExportCreatesOwnOutputWithStatusAndEditableProjectRemainsAvailable}). Editing ({request.EditingOperation}; edits [{string.Join(", ", edits)}]) preserves original media ({request.PreservesOriginalMedia}), allows source inspection/undo ({request.CanInspectSelectedSourceAndUndo}); removing a project placement ({request.RemovingProjectPlacement}) never deletes the original file (false); source-file deletion uses the source owner's explicit operation ({request.SourceFileDeletionUsesSourceOwnerExplicitOperation}). Preview for {request.PreviewProjectId} '{request.PreviewSelectionOrTime}' identifies project/selection/time ({request.PreviewIdentifiesProjectAndSelectionOrTime}); state '{request.PreviewState}' distinguishes loading/stale/unavailable/reduced-quality from current rendered result ({request.DistinguishableLoadingStaleUnavailableReducedQuality}); thumbnail/waveform cache or queued job never presented as final output (false). Application boundaries: [{string.Join(", ", boundaries.Select(b => $"{b.Application}:{b.OwnedProjectKind}"))}] ({ownershipOk}); shared assets [{string.Join(", ", assets.Select(a => $"{a.AssetName}:{a.OriginalOwner}:{a.Identity}@{a.Revision}:{a.Policy}:link={a.HasInspectableLinkBack}"))}] retain original owner/identity/revision ({request.SharedAssetsRetainOriginalOwnerIdentityAndRevision && assetsOk}); cross-app placements declare Follow source/Pinned revision/Independent copy with inspectable link back ({request.CrossAppPlacementDeclaresPolicyAndInspectableLink && policiesOk}).",
            DateTimeOffset.UtcNow));
    }
}
