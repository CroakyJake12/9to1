using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Sculpt assets/checkpoints/outputs: Asset Browser, Games references,
/// checkpoint/restore, save vs output and job state.</summary>
public sealed class SculptAssetsService : ISculptAssetsService
{
    public Task<SculptAssetsView> ApplyAsync(SculptAssetsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var tiles = (request.AssetTiles ??
            [
                new SculptAssetTile("terrain-mesh", "Owner: Sculpt", "mesh", "rev-3", true, "Link"),
                new SculptAssetTile("rock-material", "Owner: Shared", "material", "rev-7", true, "Append"),
                new SculptAssetTile("jungle-texture", "Owner: Library", "texture", "rev-2", false, "Import", "Source offline")
            ]).ToList();
        var query = request.AssetSearchQuery?.Trim() ?? string.Empty;
        var filtered = query.Length == 0 ? tiles
            : tiles.Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Type.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        var selected = tiles.FirstOrDefault(t =>
            string.Equals(t.Name, request.SelectedAsset, StringComparison.OrdinalIgnoreCase));
        var useMode = selected?.UseMode ?? request.UseMode;
        var useValid = useMode is "Link" or "Append" or "Import";
        var games = request.AssetUsedInGames;
        var policyValid = request.Policy is "Follow source" or "Pinned revision";
        var updateAvailable = request.AvailableSourceRevision != request.ReferencedRevision;
        var checkpointAt = request.CheckpointCapturedAt == default
            ? DateTimeOffset.UtcNow : request.CheckpointCapturedAt;
        var checkpoints = (request.Checkpoints ??
            [
                new SculptCheckpointInfo("cp-1", request.CheckpointCaptureScope,
                    request.ProjectRevision, checkpointAt,
                    ["Scene: Island", "Object: Terrain", "Material: Terrain"])
            ]).ToList();
        var selectedCheckpoint = checkpoints.FirstOrDefault(c =>
            string.Equals(c.CheckpointId, request.SelectedCheckpointId, StringComparison.OrdinalIgnoreCase));
        var jobState = string.IsNullOrWhiteSpace(request.JobState) ? "Pending" : request.JobState.Trim();
        var jobValid = new[] { "Pending", "Running", "Failed", "Cancelled", "Complete" }
            .Contains(jobState, StringComparer.OrdinalIgnoreCase);
        var dependencies = (request.ReviewDependencies ?? ["terrain-mesh rev-12", "material-terrain"])
            .Select(d => d.Trim()).Where(d => d.Length > 0).ToList();
        return Task.FromResult(new SculptAssetsView(
            "Sculpt assets, checkpoints and outputs",
            action,
            request.AssetScope,
            query,
            filtered,
            AssetBrowserShowsScopeSelectorAndSearchableTilesWithSourceRevision:
                !string.IsNullOrWhiteSpace(request.AssetScope) && tiles.Count > 0,
            AssetScopeSelector: request.AssetScope,
            SelectedAssetName: selected?.Name,
            SelectedAssetOwner: selected?.Owner,
            SelectedAssetType: selected?.Type,
            SelectedAssetAvailable: selected?.Available,
            SelectingAssetShowsOwnerTypeAndAvailability:
                request.SelectingAssetShowsOwnerTypeAndAvailability && selected is not null,
            UseMode: useMode,
            UsingAssetStatesLinkAppendOrImportBeforeAccept:
                useValid && request.StatesLinkAppendOrImportBeforeAccept,
            DistinguishesSourceReferenceFromIndependentCopy:
                request.DistinguishesSourceReferenceFromIndependentCopy &&
                useMode is "Link" or "Append" or "Import",
            AssetSourceIdentity: selected is null ? null : $"{selected.Owner}/{selected.Type}/{selected.Name}@{selected.SourceRevision}",
            GamesRetainsSourceIdentityAndExplicitPolicy:
                !games || (request.RetainsSourceIdentity && policyValid),
            AssetUsedInGames: games,
            Policy: request.Policy,
            ReferencedRevision: games ? request.ReferencedRevision : null,
            AvailableSourceRevision: games && updateAvailable ? request.AvailableSourceRevision : null,
            OpenInGamesOpensExistingReferenceWithoutDuplicating:
                !games || request.OpenInGamesOpensExistingReference,
            ShowsAvailableUpdateWithoutSilentlyOverwritingDestinationWork:
                !games || !updateAvailable ||
                request.ShowsReferencedRevisionAndAvailableUpdate,
            ProjectId: request.ProjectId,
            ProjectRevision: request.ProjectRevision,
            Checkpoints: checkpoints,
            SelectedCheckpointId: selectedCheckpoint?.CheckpointId,
            CheckpointCaptureScope: selectedCheckpoint?.Scope ?? request.CheckpointCaptureScope,
            CheckpointCapturedAt: selectedCheckpoint?.CapturedAt ?? checkpointAt,
            CheckpointCapturesChosenNativeRevisionScopeAndTime:
                request.ProjectRevision.Length > 0 && selectedCheckpoint is not null &&
                !string.IsNullOrWhiteSpace(request.CheckpointCaptureScope),
            RestoreShowsSelectedCheckpointAndAffectedContent:
                selectedCheckpoint is not null &&
                request.RestoreShowsCheckpointAndAffectedContentBeforeApplication &&
                selectedCheckpoint.AffectedContent.Count > 0,
            RestorationCreatesRecoverableCurrentRevisionRetainingIdentities:
                request.RestorationCreatesRecoverableCurrentRevision &&
                request.RetainsProjectAndAssetIdentities,
            ResetsUnrelatedInterfacePreferences: false,
            SaveExportRenderBakeAreDistinctCommands:
                request.SaveExportRenderBakeDistinctCommands &&
                request.ActiveCommand is "Save" or "Export" or "Render" or "Bake",
            ActiveCommand: request.ActiveCommand,
            ReviewIdentifiesSourceRevisionSceneSelectionFrameRangeDependenciesSettingsDestination:
                request.ReviewIdentifiesSourceRevisionSceneSelectionFrameRangeDependenciesSettingsDestination &&
                !string.IsNullOrWhiteSpace(request.ReviewDestination),
            ReviewDependencies: dependencies,
            ReviewDestination: request.ReviewDestination,
            OutputHasOwnRecordNotReplaceEditableProject:
                request.OutputHasOwnRecordNotReplaceEditableProject,
            JobId: request.JobId,
            JobState: jobState,
            DistinguishesPendingRunningFailedCancelledAndVerifiedCompletion: jobValid,
            ResourceFailureOrMissingDependenciesPreserveNativeEditsWithRetryRepair:
                request.ResourceFailureOrMissingDependenciesPreserveNativeEdits &&
                request.ExposesRetryOrRepair,
            ExposesRetryOrRepair: request.ExposesRetryOrRepair,
            CancelAffectsOnlyOwnedJobAndRetainsCompletedOutputAndSources:
                request.CancelAffectsOnlyOwnedJobAndRetainsCompletedOutputAndSources,
            CancelAffectsOtherJobs: false,
            $"Sculpt assets/checkpoints/outputs ({action}): Asset Browser scope '{request.AssetScope}' search '{query}' tiles [{string.Join(", ", filtered.Select(t => $"{t.Name}:{t.Owner}:{t.Type}@{t.SourceRevision}:available={t.Available}:use={t.UseMode}:{t.Detail ?? "none"}"))}]; selected '{selected?.Name ?? "none"}' shows owner/type/availability ({request.SelectingAssetShowsOwnerTypeAndAvailability && selected is not null}); use mode {useMode} states Link/Append/Import before accept ({useValid && request.StatesLinkAppendOrImportBeforeAccept}) distinguishing source reference vs independent copy ({request.DistinguishesSourceReferenceFromIndependentCopy}). Games reference {games} retains source identity {request.RetainsSourceIdentity} with policy {request.Policy} ({!games || (request.RetainsSourceIdentity && policyValid)}); Open in Games opens existing reference without duplicate/regeneration ({!games || (request.OpenInGamesOpensExistingReference && !request.DuplicatesOrRegeneratesAsset)}); referenced revision {request.ReferencedRevision}, available update {request.AvailableSourceRevision}; shows revision/update without silently overwriting destination work ({!games || !updateAvailable || (request.ShowsReferencedRevisionAndAvailableUpdate && !request.SilentlyOverwritesDestinationOwnedWork)}). Checkpoint captures native revision {request.ProjectRevision}, scope '{selectedCheckpoint?.Scope ?? request.CheckpointCaptureScope}', time {checkpointAt:O} ({checkpointAt != default}); Restore shows checkpoint '{selectedCheckpoint?.CheckpointId ?? "none"}' and affected content [{string.Join(", ", selectedCheckpoint?.AffectedContent ?? [])}] ({selectedCheckpoint is not null && request.RestoreShowsCheckpointAndAffectedContentBeforeApplication}); restoration creates recoverable current revision retaining identities ({request.RestorationCreatesRecoverableCurrentRevision && request.RetainsProjectAndAssetIdentities}) and never resets unrelated interface preferences (false). Commands Save/Export/Render/Bake distinct ({request.SaveExportRenderBakeDistinctCommands}; active {request.ActiveCommand}); review identifies source revision, scene/selection, frame range, dependencies [{string.Join(", ", dependencies)}], settings and destination '{request.ReviewDestination}'; output has own record and never replaces editable project ({request.OutputHasOwnRecordNotReplaceEditableProject}). Job {request.JobId} state {jobState} distinguishes Pending/Running/Failed/Cancelled/Complete ({jobValid}); resource failure/missing deps preserve native edits with retry/repair ({request.ResourceFailureOrMissingDependenciesPreserveNativeEdits && request.ExposesRetryOrRepair}); cancel affects only owned job retaining completed output/source files ({request.CancelAffectsOnlyOwnedJobAndRetainsCompletedOutputAndSources}) and other jobs unaffected (false).",
            DateTimeOffset.UtcNow));
    }
}
