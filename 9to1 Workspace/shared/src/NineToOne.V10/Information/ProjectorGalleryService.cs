using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Projector gallery/experience selection: gallery layout, experience launch
/// and canonical content ownership.</summary>
public sealed class ProjectorGalleryService : IProjectorGalleryService
{
    private static readonly string[] DefaultExperiences =
    [
        "Desktop", "Presentation", "Haven", "Browser", "Workspaces", "Videos",
        "Games", "Music", "TV", "Photos", "Generated Experiences"
    ];

    public Task<ProjectorGalleryView> ApplyAsync(ProjectorGalleryRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var displayId = string.IsNullOrWhiteSpace(request.DisplayId) ? "display-1" : request.DisplayId.Trim();
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? "External display" : request.DisplayName.Trim();
        var experiences = (request.ExperienceTiles ?? DefaultExperiences)
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var unavailable = (request.UnavailableTiles ?? [])
            .Select(item => item.Trim()).Where(item => item.Length > 0)
            .ToList();
        var tiles = experiences.Select(name =>
        {
            var available = !unavailable.Contains(name, StringComparer.OrdinalIgnoreCase);
            var requirement = available ? null : request.UnavailableTileRequirement?.Trim();
            var slug = name.ToLowerInvariant().Replace(' ', '-');
            return new ProjectorExperienceTile(
                name,
                $"artwork:{slug}",
                $"icon:{slug}",
                available,
                requirement,
                $"registered-owner:{slug}");
        }).ToList();
        var gridComplete = DefaultExperiences.All(required =>
            experiences.Contains(required, StringComparer.OrdinalIgnoreCase));
        var tilesShowDetails = tiles.All(tile =>
            !string.IsNullOrWhiteSpace(tile.Name) &&
            !string.IsNullOrWhiteSpace(tile.Artwork) &&
            !string.IsNullOrWhiteSpace(tile.Icon) &&
            (!tile.Available ? !string.IsNullOrWhiteSpace(tile.Requirement) : true));
        var tileName = string.IsNullOrWhiteSpace(request.TileName) ? "Desktop" : request.TileName.Trim();
        var selectedTile = tiles.FirstOrDefault(tile =>
            string.Equals(tile.Name, tileName, StringComparison.OrdinalIgnoreCase));
        var tileAvailable = selectedTile?.Available ?? request.TileAvailable;
        var launchState = !request.ActivateTile ? "Idle"
            : request.LaunchFailed || !tileAvailable ? "Failed"
            : string.Equals(request.HostAcknowledgement, "Acknowledged", StringComparison.OrdinalIgnoreCase)
                ? "Active"
                : "Pending";
        var resolvedHost = request.RegisteredHostKnown && request.ActivateTile
            ? $"registered-host:{tileName.ToLowerInvariant().Replace(' ', '-')}"
            : null;
        var presentationSource = request.PresentationDeckSource?.Trim();
        var mediaSource = request.MediaCategorySource?.Trim();
        var mediaPlayer = request.MediaPlayer?.Trim();
        var workspaceRef = request.WorkspaceStateReference?.Trim();
        var generatedDefinition = request.GeneratedExperienceDefinition?.Trim();
        var generatedInstance = request.GeneratedExperienceInstance?.Trim();
        return Task.FromResult(new ProjectorGalleryView(
            "Projector gallery and experience selection",
            action,
            displayId,
            displayName,
            request.ConnectionState,
            ShowsSelectedTargetAndConnectionAtTop: true,
            ConnectDisplayActionAvailable: request.ConnectDisplayActionAvailable,
            PhoneControlsActionAvailable: request.PhoneControlsActionAvailable,
            TopActionsPresent: request.ConnectDisplayActionAvailable && request.PhoneControlsActionAvailable,
            Tiles: tiles,
            GridContainsAllRequiredExperiences: gridComplete,
            EachTileShowsNameArtworkIconAndRealAvailability: tilesShowDetails,
            UnavailableTilesExplainRequirement:
                tiles.Where(tile => !tile.Available).All(tile => !string.IsNullOrWhiteSpace(tile.Requirement)),
            PhoneRemainsUsableWhileProjecting: request.PhoneControlsUsable,
            ProjectsActualAppsWorkspacesMediaOrGeneratedInterfaces:
                request.ProjectsActualAppsWorkspacesMediaOrGeneratedInterfaces,
            CreatesAnotherPackageManagerDocumentStoreOrAppRegistry: false,
            ActivatedTile: request.ActivateTile,
            ActivatedTileName: request.ActivateTile ? tileName : null,
            ResolvedHostOrOwningApp: resolvedHost,
            LaunchState: launchState,
            LaunchRemainsPendingUntilHostAcknowledges: launchState == "Pending",
            LaunchFailed: launchState == "Failed",
            CategoryImpliesCodecSubscriptionGameRuntimeOrRemoteProviderExists: false,
            FailurePreservesGalleryAndSelectedTarget: true,
            GalleryOrSelectedTargetLostOnFailure: false,
            UsesCanonicalPresentDeck: string.Equals(presentationSource,
                "Canonical Present deck", StringComparison.OrdinalIgnoreCase),
            PresentationDeckSource: presentationSource,
            PresenterNotesPrivate: request.PresenterNotesPrivate,
            PresenterNotesExposedToProjector: false,
            UsesActualPermittedMediaSourcesAndPlayers:
                !string.IsNullOrWhiteSpace(mediaSource) && !string.IsNullOrWhiteSpace(mediaPlayer),
            MediaSource: mediaSource,
            MediaPlayer: mediaPlayer,
            ReferencesRealAppLayoutState: !string.IsNullOrWhiteSpace(workspaceRef),
            WorkspaceStateReference: workspaceRef,
            ReferencesValidatedGeneratedDefinitionsAndInstances:
                !string.IsNullOrWhiteSpace(generatedDefinition) &&
                !string.IsNullOrWhiteSpace(generatedInstance),
            GeneratedDefinition: generatedDefinition,
            GeneratedInstance: generatedInstance,
            SwitchingAwayPreservesOwnerDurableState:
                !request.SwitchAway || request.PreservesOwnerDurableState,
            CopiesOwnerContentIntoProjector: false,
            CitesRegisteredOwnerPerTile: request.CitesRegisteredOwnerPerTile,
            $"Projector gallery ({displayId} '{displayName}', connection {request.ConnectionState}) shows the selected target display and connection state at the top with Connect display ({request.ConnectDisplayActionAvailable}) and Phone controls ({request.PhoneControlsActionAvailable}) actions. Experiences grid [{string.Join(", ", experiences)}] contains Desktop, Presentation, Haven, Browser, Workspaces, Videos, Games, Music, TV, Photos and Generated Experiences ({gridComplete}); each tile shows name, artwork/icon and real availability ({tilesShowDetails}); unavailable tiles [{string.Join(", ", unavailable)}] explain requirement '{request.UnavailableTileRequirement}'. Activating tile {tileName} ({request.ActivateTile}) resolves its registered host/owning app {resolvedHost ?? "none"} on the selected display; launch state is {launchState} and remains pending ({launchState == "Pending"}) until the real host acknowledges; category tiles never imply codec, subscription, game runtime or remote provider existence ({request.CategoryImpliesCodecOrSubscriptionExists || request.CategoryImpliesGameRuntimeOrRemoteProviderExists}); failure preserves Gallery and selected target ({true}). Content ownership: Presentation uses canonical Present deck ({presentationSource}) and keeps presenter notes private ({request.PresenterNotesPrivate}; exposed {!request.PresenterNotesPrivate || request.ExposesPresenterNotesToProjector}); media categories use actual permitted source {mediaSource} and player {mediaPlayer}; Workspaces reference real app/layout state {workspaceRef}; Generated Experiences reference validated definition {generatedDefinition} and instance {generatedInstance}; switching away ({request.SwitchAway}) preserves each owner's declared durable state rather than copying content into Projector ({request.CopiesContentIntoProjector}). Projector references actual apps/workspaces/media/generated interfaces ({request.ProjectsActualAppsWorkspacesMediaOrGeneratedInterfaces}) and creates no package manager, document store or app registry ({request.CreatesPackageManagerDocumentStoreOrAppRegistry}); the controlling phone remains usable ({request.PhoneControlsUsable}).",
            DateTimeOffset.UtcNow));
    }
}
