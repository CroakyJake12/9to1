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
        V10Guard.NotNull(request, nameof(request));
        var backend = SculptSession.Resolve(request.Project, request.Session, ctx);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var tiles = (request.AssetTiles ?? []).Where(t => t is not null &&
            !string.IsNullOrWhiteSpace(t.Name) && !string.IsNullOrWhiteSpace(t.Type) &&
            !string.IsNullOrWhiteSpace(t.Owner) && !string.IsNullOrWhiteSpace(t.SourceRevision)).ToArray();
        var query = request.AssetSearchQuery?.Trim() ?? string.Empty;
        var filtered = query.Length == 0 ? tiles
            : tiles.Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Type.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        var matches = filtered.Where(t =>
            string.Equals(t.Name, request.SelectedAsset, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        var selected = matches.Length == 1 ? matches[0] : null;
        var useMode = selected?.UseMode ?? string.Empty;
        var useValid = selected is { Available: true } && useMode is "Link" or "Append" or "Import";
        var games = request.AssetUsedInGames;
        var policyValid = selected is not null && !string.IsNullOrWhiteSpace(request.ReferencedRevision) &&
            request.Policy is "Follow source" or "Pinned revision";
        var updateAvailable = policyValid && !string.IsNullOrWhiteSpace(request.AvailableSourceRevision) &&
            request.AvailableSourceRevision != request.ReferencedRevision;

        var project = request.Project;
        var validProject = SculptSession.IsNative(project);
        var checkpoints = (request.Checkpoints ?? []).Where(cp => validProject && cp is not null &&
            cp.ProjectId == project!.ProjectId && !string.IsNullOrWhiteSpace(cp.CheckpointId) &&
            !string.IsNullOrWhiteSpace(cp.ProjectRevision) && !string.IsNullOrWhiteSpace(cp.Scope) &&
            cp.CapturedAt != default).ToArray();
        var matching = checkpoints.Where(cp => cp.CheckpointId == request.SelectedCheckpointId).Take(2).ToArray();
        var selectedCheckpoint = matching.Length == 1 ? matching[0] : null;
        var restoreReviewed = selectedCheckpoint is { AffectedContent.Count: > 0 } &&
            selectedCheckpoint.ProjectRevision == request.RestoreTargetRevision &&
            request.RestoreShowsCheckpointAndAffectedContentBeforeApplication;
        var restored = restoreReviewed && backend is { NativeRoundTripVerified: true } &&
            !string.IsNullOrWhiteSpace(request.RestoredRevision) && request.RestoredRevision != project?.Revision &&
            request.RestoredRevision != selectedCheckpoint?.ProjectRevision &&
            request.RestorationCreatesRecoverableCurrentRevision && request.RetainsProjectAndAssetIdentities;

        var dependencies = (request.ReviewDependencies ?? []).Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => d.Trim()).ToArray();
        var output = request.ActiveCommand is "Export" or "Render" or "Bake";
        var reviewReady = output && validProject &&
            request.ReviewIdentifiesSourceRevisionSceneSelectionFrameRangeDependenciesSettingsDestination &&
            !string.IsNullOrWhiteSpace(request.ReviewTarget) && !string.IsNullOrWhiteSpace(request.ReviewSettings) &&
            (request.ActiveCommand != "Render" || !string.IsNullOrWhiteSpace(request.ReviewFrameRange)) &&
            request.ReviewDependencies is not null && !string.IsNullOrWhiteSpace(request.ReviewDestination) &&
            !Path.GetExtension(request.ReviewDestination).Equals(".blend", StringComparison.OrdinalIgnoreCase);
        var owned = backend is not null && !string.IsNullOrWhiteSpace(request.JobId);
        var state = request.JobState?.Trim().ToLowerInvariant() switch
        {
            "pending" when !string.IsNullOrWhiteSpace(request.JobId) => "Pending",
            "running" when owned => "Running",
            "failed" when !string.IsNullOrWhiteSpace(request.JobId) => "Failed",
            "cancelled" when !string.IsNullOrWhiteSpace(request.JobId) => "Cancelled",
            "complete" => "Unverified",
            "idle" => "Idle",
            _ => "Unknown"
        };
        string? verifiedOutputId = null;
        if (state == "Unverified" && owned && reviewReady && request.OutputHasOwnRecordNotReplaceEditableProject &&
            request.Receipt is { Verified: true } receipt && receipt.SessionId == backend!.SessionId &&
            receipt.JobId == request.JobId && receipt.Project == project && receipt.Command == request.ActiveCommand &&
            receipt.Destination == request.ReviewDestination && !string.IsNullOrWhiteSpace(receipt.OutputId))
        {
            state = "Complete";
            verifiedOutputId = receipt.OutputId;
        }
        var jobValid = state is "Pending" or "Running" or "Failed" or "Cancelled" or "Complete";
        var retry = request.ExposesRetryOrRepair && state is "Failed" or "Unverified";
        return Task.FromResult(new SculptAssetsView(
            "Sculpt assets, checkpoints and outputs",
            action,
            request.AssetScope,
            query,
            filtered,
            AssetBrowserShowsScopeSelectorAndSearchableTilesWithSourceRevision:
                !string.IsNullOrWhiteSpace(request.AssetScope) && tiles.Length > 0,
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
                useValid,
            AssetSourceIdentity: selected is null ? null : $"{selected.Owner}/{selected.Type}/{selected.Name}@{selected.SourceRevision}",
            GamesRetainsSourceIdentityAndExplicitPolicy:
                !games || (request.RetainsSourceIdentity && policyValid),
            AssetUsedInGames: games,
            Policy: request.Policy,
            ReferencedRevision: games ? request.ReferencedRevision : null,
            AvailableSourceRevision: games && updateAvailable ? request.AvailableSourceRevision : null,
            OpenInGamesOpensExistingReferenceWithoutDuplicating:
                !games || (policyValid && !request.DuplicatesOrRegeneratesAsset && request.OpenInGamesOpensExistingReference),
            ShowsAvailableUpdateWithoutSilentlyOverwritingDestinationWork:
                !games || !updateAvailable ||
                !request.SilentlyOverwritesDestinationOwnedWork && request.ShowsReferencedRevisionAndAvailableUpdate,
            ProjectId: project?.ProjectId ?? string.Empty,
            ProjectRevision: project?.Revision ?? string.Empty,
            Checkpoints: checkpoints,
            SelectedCheckpointId: selectedCheckpoint?.CheckpointId,
            CheckpointCaptureScope: selectedCheckpoint?.Scope ?? request.CheckpointCaptureScope,
            CheckpointCapturedAt: selectedCheckpoint?.CapturedAt ?? default,
            CheckpointCapturesChosenNativeRevisionScopeAndTime: selectedCheckpoint is not null &&
                selectedCheckpoint.ProjectRevision == project?.Revision &&
                selectedCheckpoint.Scope == request.CheckpointCaptureScope &&
                selectedCheckpoint.CapturedAt == request.CheckpointCapturedAt,
            RestoreShowsSelectedCheckpointAndAffectedContent: restoreReviewed,
            RestorationCreatesRecoverableCurrentRevisionRetainingIdentities: restored,
            ResetsUnrelatedInterfacePreferences: false,
            SaveExportRenderBakeAreDistinctCommands:
                request.SaveExportRenderBakeDistinctCommands &&
                request.ActiveCommand is "Save" or "Export" or "Render" or "Bake",
            ActiveCommand: request.ActiveCommand,
            ReviewIdentifiesSourceRevisionSceneSelectionFrameRangeDependenciesSettingsDestination: reviewReady,
            ReviewDependencies: dependencies,
            ReviewDestination: request.ReviewDestination,
            OutputHasOwnRecordNotReplaceEditableProject: verifiedOutputId is not null,
            JobId: request.JobId,
            JobState: state,
            DistinguishesPendingRunningFailedCancelledAndVerifiedCompletion: jobValid,
            ResourceFailureOrMissingDependenciesPreserveNativeEditsWithRetryRepair:
                request.ResourceFailureOrMissingDependenciesPreserveNativeEdits && retry,
            ExposesRetryOrRepair: retry,
            CancelAffectsOnlyOwnedJobAndRetainsCompletedOutputAndSources:
                owned && !request.CancelAffectsOtherJobs && request.CancelAffectsOnlyOwnedJobAndRetainsCompletedOutputAndSources,
            CancelAffectsOtherJobs: false,
            VerifiedOutputId: verifiedOutputId,
            state == "Unverified" ? "The output has not been verified. Keep the native project and check the job."
                : $"{action} · {state}",
            DateTimeOffset.UtcNow));
    }
}
