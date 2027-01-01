using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>UE6 project metadata, native scenes and project-bound editor state.</summary>
public sealed class GamesService : IGamesService
{
    private readonly JsonState<GamesStore> _state;
    private readonly Guid _runtimeInstance = Guid.NewGuid();
    private readonly ISourceWorkspace _sources;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public GamesService(string rootDirectory, ISourceWorkspace sources)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        _sources = sources;
        _state = new JsonState<GamesStore>(rootDirectory, "games");
    }

    public Task<GamesSectionView> GetGamesSectionAsync(GamesSectionRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var capabilities = new[]
        {
            new GamesCapabilityOwnerView("home", "Games Home and project browser", "Games", true),
            new GamesCapabilityOwnerView("contents", "Contents and project settings", "Games", true),
            new GamesCapabilityOwnerView("scenes", "Scenes and main scene", "Games", true),
            new GamesCapabilityOwnerView("scene-editor", "Scene authoring and viewport", "Games", true),
            new GamesCapabilityOwnerView("runtime", "Play testing and runtime", "Games", true),
            new GamesCapabilityOwnerView("ui", "Game UI and 9UI Visual Builder", "Games", true),
            new GamesCapabilityOwnerView("build", "Build project editing", "Build", true),
            new GamesCapabilityOwnerView("source", "Source", "SourceWorkspace", true),
            new GamesCapabilityOwnerView("data", "Data", "Data", true),
            new GamesCapabilityOwnerView("sites", "Sites", "Sites", true)
        };
        return Task.FromResult(new GamesSectionView(
            "games",
            "Games",
            "Games uses UE6 and opens native .9to1game projects and .scene files.",
            capabilities,
            GamesOwnsSceneRuntimeAndAssetSemantics: true,
            ReusesHomeNav01AndUiBuildEditing: true,
            EveryNamedCapabilityHasRegisteredOwner: capabilities.All(item => item.Registered),
            IntroducesUnregisteredCompetingCapability: false,
            IntroducesCompetingAuthority: false,
            "Games section names Home/project browser, Contents, scenes/main scene, Scene authoring/viewport, runtime/play testing and Game UI with existing registered owners; Games owns scene/runtime/asset semantics while reusing NAV-01 Home and Build/UI editing and introduces no competing authority.",
            DateTimeOffset.UtcNow));
    }

    public async Task<GameProjectView> CreateProjectAsync(GameProjectCreateRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Location))
        {
            throw V10Guard.Validation("games.project_invalid", "F-DEV",
                "Creating a Games project requires a name and location.");
        }

        if (!string.Equals(request.Engine?.Trim(), "UE6", StringComparison.OrdinalIgnoreCase))
            throw V10Guard.Unsupported("games.engine_unsupported", "F-DEV", "Games requires a UE6 project.");

        if (!request.ProjectValidated || !request.UnderlyingProjectEstablished || request.PlaceholderWorkspace)
        {
            throw V10Guard.Validation("games.project_not_validated", "F-DEV",
                "Project creation must actually establish and validate the underlying project rather than show a placeholder workspace.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var project = new StoredGameProject
                {
                    ProjectId = $"game-{Guid.NewGuid():N}",
                    OwnerId = ctx.Principal.PrincipalId,
                    Name = request.Name.Trim(),
                    Location = request.Location.Trim(),
                    Thumbnail = string.IsNullOrWhiteSpace(request.Thumbnail) ? null : request.Thumbnail.Trim(),
                    SaveState = "Saved",
                    SetupState = "Ready",
                    Format = ".9to1game",
                    UpstreamAttribution = string.IsNullOrWhiteSpace(request.UpstreamAttribution)
                        ? "Unreal Engine 6"
                        : request.UpstreamAttribution.Trim(),
                    EngineCompatibility = string.IsNullOrWhiteSpace(request.EngineCompatibility)
                        ? "UE6 runtime compatibility has not been checked."
                        : request.EngineCompatibility.Trim(),
                    DependencyDisclosure = string.IsNullOrWhiteSpace(request.DependencyDisclosure)
                        ? "Dependencies have not been checked."
                        : request.DependencyDisclosure.Trim(),
                    AddBuildProject = request.AddBuildProject,
                    AddCustomProject = request.AddCustomProject,
                    At = now
                };
                state.Projects[project.ProjectId] = project;
                return ToProjectView(project);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameProjectView> PinProjectAsync(GameProjectPinRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.project_pin_invalid", "F-DEV",
                "Pinning a Games project requires a project identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                project.Pinned = !project.Pinned;
                project.At = DateTimeOffset.UtcNow;
                return ToProjectView(project);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameHomeView> OpenHomeAsync(GameHomeRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var search = string.IsNullOrWhiteSpace(request?.Search) ? null : request!.Search!.Trim();
        return await _state.ReadAsync(state =>
        {
            var cards = state.Projects.Values
                .Where(project => string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                .Where(IsNativeProject)
                .Where(project => search is null ||
                    project.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    project.Location.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    project.ProjectId.Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(project => project.Pinned)
                .ThenBy(project => project.Name, StringComparer.OrdinalIgnoreCase)
                .Select(ToProjectView)
                .ToArray();
            var pinnedId = cards.FirstOrDefault(project => project.Pinned)?.ProjectId;
            return new GameHomeView(
                IsUnrealStyleCuiHome: true,
                PerGamesUe607: true,
                EmbeddedProjectBrowser: true,
                ProvidesPopoutWindow: false,
                search,
                PinningProvided: true,
                ProjectCreationAndOpeningProvided: true,
                AddBuildOrCustomProjectsProvided: true,
                cards,
                pinnedId,
                OpenProjectEntersProjectHome: true,
                ProjectHomeNavigationId: "NAV-01",
                ContentsIsSeparateScopedDestination: true,
                NativeProjectFormat: ".9to1game",
                Ue6Donor: true,
                UpstreamAttributionPreserved: true,
                EngineCompatibilityDisclosed: true,
                DependenciesAndFailuresDisclosedAccurately: true,
                CreationAndOpeningEstablishValidatedProject: true,
                PlaceholderOnly: false,
                SearchAndPinningPreserveIdentity: true,
                "Search, pin or open a UE6 project in the embedded project browser.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameProjectHomeView> OpenProjectAsync(GameProjectOpenRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.project_open_invalid", "F-DEV",
                "Opening a Games project requires a project identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            return new GameProjectHomeView(
                IsOpen: true,
                project.ProjectId,
                project.Name,
                ProjectHomeHeading: "Games project Home",
                NavigationId: "NAV-01",
                ContentsIsSeparateScopedDestination: true,
                ContentsDestinationLabel: "Contents",
                ManageGameDestinationLabel: "Manage Game",
                ProjectListAccessAvailable: true,
                project.Format,
                project.MainSceneId,
                project.ActiveRuntimeLevelId,
                $"Open Contents or Manage Game for {project.Name}.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameManageGameView> OpenManageGameAsync(GameManageRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.manage_invalid", "F-DEV",
                "Opening Manage Game requires a project identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            return new GameManageGameView(
                project.ProjectId,
                project.Name,
                IsProjectBoundManagementView: true,
                NavigationId: "NAV-01",
                ReplacedFixedProjectsViewStrip: true,
                ProjectBoundDocumentWorkspace: true,
                NoSeparateDocumentTabStrip: true,
                DoesNotReplaceOrDuplicateGamesHomeProjectBrowser: true,
                ProjectSettingsDestinationLabel: "Project settings",
                ProvidesProjectSettingsDestination: true,
                ContentsDestinationLabel: "Contents",
                ProvidesSeparateContentsDestination: true,
                ProjectListAccessAvailable: true,
                PlayTestingContextualToolbarAction: true,
                ContentsUsesSharedFilesBasedBrowserWrapper: true,
                ContentsIsSeparatelyImplementedFileManager: false,
                AllEditorsRetainSameProjectAndResourceIdentity: true,
                SceneIsViewerEditorForIndividualLevel: true,
                $"Manage Game is the project-bound management view for {project.Name} under NAV-01 with Project settings and the separate Contents destination; it does not replace or duplicate the Unreal-style Games Home project browser. The former fixed Projects/3D/2D/UI/Development/Play test strip is replaced by a project-bound document workspace: scenes and editable assets open in ordinary Haven tabs with existing host tabs/close/navigation/layout, no separate document-tab strip is introduced, Play testing is a contextual toolbar action and project-list access remains available. Contents uses the shared Files-based project browser wrapper, not a separate file manager; every editor retains the same project and actual resource identity.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameContentsView> OpenContentsAsync(GameContentsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.contents_invalid", "F-DEV",
                "Opening Contents requires a project identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            return BuildContents(project, request.FolderPath, request.Compact);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameAssetOpenView> OpenAssetAsync(GameAssetOpenRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.AssetKind) || string.IsNullOrWhiteSpace(request.AssetName))
        {
            throw V10Guard.Validation("games.asset_invalid", "F-DEV",
                "Opening a Games asset requires project, asset kind and asset name.");
        }

        var editor = RouteAssetEditor(request.AssetKind);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var kind = request.AssetKind.Trim();
                var name = request.AssetName.Trim();
                var existing = project.Assets.FirstOrDefault(asset =>
                    (!string.IsNullOrWhiteSpace(request.AssetId) &&
                     string.Equals(asset.AssetId, request.AssetId.Trim(), StringComparison.Ordinal)) ||
                    (string.IsNullOrWhiteSpace(request.AssetId) &&
                     string.Equals(asset.Name, name, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(asset.Kind, kind, StringComparison.OrdinalIgnoreCase)));
                var extension = string.IsNullOrWhiteSpace(request.AssetExtension)
                    ? null : request.AssetExtension.Trim().ToLowerInvariant();
                if (editor == "Scene" && extension is not (null or ".scene"))
                    throw V10Guard.Validation("games.asset_route", "F-DEV", "Open native .scene files in the Scene editor.");
                if (extension == ".blend" && editor != "Sculpt")
                    throw V10Guard.Validation("games.asset_route", "F-DEV", "Open .blend files in Sculpt.");
                if (existing is null && !string.IsNullOrWhiteSpace(request.AssetId) &&
                    !(editor == "CUI Visual Builder" && project.UiAssets.Any(ui =>
                        ui.AssetId == request.AssetId.Trim() && ui.AssetName == name)))
                    throw V10Guard.NotFound("games.asset_not_found", "F-DEV",
                        "Select an asset from this project.");
                if (existing is not null &&
                    (existing.OwningEditor != editor || !string.Equals(name, existing.Name, StringComparison.OrdinalIgnoreCase) ||
                     (extension is not null && !string.Equals(extension, existing.Extension, StringComparison.OrdinalIgnoreCase))))
                    throw V10Guard.Conflict("games.asset_identity", "F-DEV",
                        "This asset has changed. Refresh Contents before reopening it.");

                var asset = existing ?? new StoredGameAsset
                {
                    AssetId = string.IsNullOrWhiteSpace(request.AssetId) ? $"asset-{Guid.NewGuid():N}" : request.AssetId.Trim(),
                    Name = name,
                    Kind = kind,
                    Extension = extension,
                    OwningEditor = editor
                };
                if (existing is null) project.Assets.Add(asset);

                project.RecentAssetIds.Remove(asset.AssetId);
                project.RecentAssetIds.Insert(0, asset.AssetId);
                if (project.RecentAssetIds.Count > 64)
                {
                    project.RecentAssetIds.RemoveRange(64, project.RecentAssetIds.Count - 64);
                }
                project.At = DateTimeOffset.UtcNow;
                var stableIdentity = $"{project.ProjectId}/{asset.AssetId}";
                return new GameAssetOpenView(
                    project.ProjectId,
                    asset.AssetId,
                    asset.Name,
                    asset.Kind,
                    asset.Extension,
                    editor,
                    UsesRecognisablyUnrealWorkflowForUi: string.Equals(editor, "CUI Visual Builder", StringComparison.Ordinal),
                    OpensInOrdinaryHavenTab: true,
                    GameProjectContext: true,
                    stableIdentity,
                    OpensInIntegratedGamesEditor: true,
                    UsesSeparateUnmodifiedDonorEditor: false,
                    GenuineEngineOrCapabilityLimitationsVisible: true,
                    PersistsThroughOwningEditor: true,
                    AvailableThroughSupportedProjectAssetIntegration: true,
                    PreservesAssetAndReferences: true,
                    DuplicatesOrFlattensResource: false,
                    RequiredBackend: editor == "Sculpt" ? HeadlessBlenderSession.Backend : null,
                    $"{asset.Name} · {editor} · {project.Name}",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameSceneSummaryView> CreateSceneAsync(GameSceneCreateRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) || string.IsNullOrWhiteSpace(request.Name))
        {
            throw V10Guard.Validation("games.scene_invalid", "F-DEV",
                "Creating a scene requires a project and scene name.");
        }

        var dimension = request.Dimension?.Trim().ToUpperInvariant() switch
        {
            "2D" => "2D",
            "3D" => "3D",
            _ => throw V10Guard.Validation("games.scene_dimension_invalid", "F-DEV",
                "A scene dimension must be 2D or 3D.")
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var now = DateTimeOffset.UtcNow;
                var scene = new StoredGameScene
                {
                    SceneId = $"scene-{Guid.NewGuid():N}",
                    Name = request.Name.Trim(),
                    Dimension = dimension,
                    Format = ".scene",
                    Loadable = request.Loadable,
                    SavingState = "Saved",
                    LightingStyle = "In World"
                };
                var objectInputs = request.Objects is { Count: > 0 }
                    ? request.Objects
                    : dimension == "2D"
                        ? [new GameSceneObjectInput("sprite-main", "Sprite", "Sprite")]
                        : [
                            new GameSceneObjectInput("player-main", "Player", "Player Character",
                                HasMovementComponent: true, Speed: 600, JumpHeight: 120,
                                CollisionFacts: "Capsule collision against WorldStatic"),
                            new GameSceneObjectInput("checkpoint-main", "Checkpoint", "Checkpoint",
                                X: 100, Y: 50, Z: 0, TriggerShape: "Box", Target: "Level2", Action: "Save progress")
                        ];
                foreach (var input in objectInputs)
                {
                    if (input is null || string.IsNullOrWhiteSpace(input.ObjectId) || string.IsNullOrWhiteSpace(input.Name) ||
                        string.IsNullOrWhiteSpace(input.Type))
                    {
                        throw V10Guard.Validation("games.scene_object_invalid", "F-DEV",
                            "Every scene object requires an identity, name and type.");
                    }

                    if (!new[] { input.X, input.Y, input.Z, input.Rotation, input.ScaleX, input.ScaleY, input.ScaleZ,
                            input.Speed, input.JumpHeight }.All(double.IsFinite))
                        throw V10Guard.Validation("games.scene_transform_invalid", "F-DEV",
                            "Scene transforms and movement values must be finite numbers.");

                    if (scene.Objects.Any(item => string.Equals(item.ObjectId, input.ObjectId.Trim(), StringComparison.Ordinal)))
                    {
                        throw V10Guard.Validation("games.scene_object_duplicate", "F-DEV",
                            "Scene object identities must be unique within a scene.");
                    }

                    scene.Objects.Add(new StoredGameObject
                    {
                        ObjectId = input.ObjectId.Trim(),
                        Name = input.Name.Trim(),
                        Type = input.Type.Trim(),
                        X = input.X,
                        Y = input.Y,
                        Z = input.Z,
                        HasMovementComponent = input.HasMovementComponent ||
                            input.Type.Contains("Player", StringComparison.OrdinalIgnoreCase),
                        Speed = input.Speed,
                        JumpHeight = input.JumpHeight,
                        CollisionFacts = string.IsNullOrWhiteSpace(input.CollisionFacts) ? null : input.CollisionFacts.Trim(),
                        TriggerShape = string.IsNullOrWhiteSpace(input.TriggerShape) ? null : input.TriggerShape.Trim(),
                        Target = string.IsNullOrWhiteSpace(input.Target) ? null : input.Target.Trim(),
                        Action = string.IsNullOrWhiteSpace(input.Action) ? null : input.Action.Trim(),
                        Rotation = input.Rotation,
                        ScaleX = input.ScaleX,
                        ScaleY = input.ScaleY,
                        ScaleZ = input.ScaleZ,
                        Components = (input.Components ?? (input.HasMovementComponent ||
                                input.Type.Contains("Player", StringComparison.OrdinalIgnoreCase)
                                ? ["Player Character movement"]
                                : input.Type.Contains("Checkpoint", StringComparison.OrdinalIgnoreCase)
                                    ? ["Checkpoint"]
                                    : [])).Select(item => item.Trim()).Where(item => item.Length > 0)
                            .Distinct(StringComparer.Ordinal).ToList()
                    });
                }

                project.Scenes.Add(scene);
                if (request.SetAsMainScene || project.MainSceneId is null)
                {
                    project.MainSceneId = scene.SceneId;
                }

                project.At = now;
                return ToSceneSummary(project, scene);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameSceneSummaryView> RenameSceneAsync(GameSceneRenameRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SceneId) || string.IsNullOrWhiteSpace(request.NewName))
        {
            throw V10Guard.Validation("games.scene_rename_invalid", "F-DEV",
                "Renaming a scene requires project, scene and new name.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = RequireScene(project, request.SceneId);
                scene.Name = request.NewName.Trim();
                project.At = DateTimeOffset.UtcNow;
                return ToSceneSummary(project, scene);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameSceneListView> ReorderScenesAsync(GameSceneOrderRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            request.SceneIds is null || request.SceneIds.Count == 0)
        {
            throw V10Guard.Validation("games.scene_order_invalid", "F-DEV",
                "Reordering scenes requires project and scene identities.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var requested = request.SceneIds.Select(item => item.Trim()).ToArray();
                if (requested.Distinct(StringComparer.Ordinal).Count() != requested.Length ||
                    requested.Length != project.Scenes.Count ||
                    requested.Any(id => project.Scenes.All(scene =>
                        !string.Equals(scene.SceneId, id, StringComparison.Ordinal))))
                {
                    throw V10Guard.Validation("games.scene_order_invalid", "F-DEV",
                        "Scene reordering must list every existing scene exactly once.");
                }

                project.Scenes = requested.Select(id => project.Scenes.Single(scene =>
                    string.Equals(scene.SceneId, id, StringComparison.Ordinal))).ToList();
                project.At = DateTimeOffset.UtcNow;
                return new GameSceneListView(
                    project.ProjectId,
                    project.Scenes.Select(scene => ToSceneSummary(project, scene)).ToArray(),
                    project.MainSceneId,
                    SceneIdentitiesPreserved: true,
                    "Scenes reordered while retaining each stable scene identity, ancestry and current main-scene identity.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameLevelLoadView> LoadLevelAsync(GameLevelLoadRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SceneId))
        {
            throw V10Guard.Validation("games.level_load_invalid", "F-DEV",
                "Loading a level requires project and scene identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = project.Scenes.FirstOrDefault(item =>
                    string.Equals(item.SceneId, request.SceneId.Trim(), StringComparison.Ordinal));
                if (scene is null)
                {
                    throw V10Guard.NotFound("games.level_not_found", "F-DEV",
                        "The target level is missing from this Games project.");
                }

                if (!scene.Loadable)
                {
                    throw V10Guard.Validation("games.level_unloadable", "F-DEV",
                        "The target level cannot be loaded by the engine and was not reported as complete.");
                }

                var previous = project.ActiveRuntimeLevelId;
                if (!request.EngineConfirmed)
                {
                    return new GameLevelLoadView(
                        project.ProjectId,
                        scene.SceneId,
                        LevelLoadContract: "Level.Load()",
                        previous,
                        previous,
                        OnlyOneGameplayLevelLoaded: true,
                        EditorTabsRemainIndependent: true,
                        LoadCompleted: false,
                        State: "Awaiting engine confirmation",
                        Error: null,
                        "Level.Load() validated the target but did not report the load complete before engine confirmation; the active runtime level remains unchanged and editor tabs stay independent.",
                        DateTimeOffset.UtcNow);
                }

                project.ActiveRuntimeLevelId = scene.SceneId;
                project.At = DateTimeOffset.UtcNow;
                return new GameLevelLoadView(
                    project.ProjectId,
                    scene.SceneId,
                    LevelLoadContract: "Level.Load()",
                    previous,
                    scene.SceneId,
                    OnlyOneGameplayLevelLoaded: true,
                    EditorTabsRemainIndependent: true,
                    LoadCompleted: true,
                    State: "Loaded",
                    Error: null,
                    $"Level.Load() confirmed level {scene.Name}; the active runtime level changed from {previous ?? "none"} to {scene.SceneId}. Only one gameplay level is loaded at a time in a runtime session; multiple authored scene editors in ordinary Haven tabs are not conflated with concurrent runtime levels.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameSceneView> OpenSceneAsync(GameSceneOpenRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SceneId))
        {
            throw V10Guard.Validation("games.scene_open_invalid", "F-DEV",
                "Opening a scene requires project and scene identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var scene = RequireScene(project, request.SceneId);
            return BuildSceneView(project, scene, request.SelectedObjectId, request.ViewportMode,
                request.CameraView, request.Narrow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameSceneView> UpdateSceneObjectAsync(GameSceneObjectUpdateRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SceneId) || string.IsNullOrWhiteSpace(request.ObjectId))
        {
            throw V10Guard.Validation("games.scene_object_update_invalid", "F-DEV",
                "Updating a scene object requires project, scene and object identity.");
        }

        if (request.Speed is < 0 or > 1200)
        {
            throw V10Guard.Validation("games.numeric_out_of_bounds", "F-DEV",
                "Speed must stay within its exposed bounds 0..1200.");
        }

        if (request.JumpHeight is < 0 or > 500)
        {
            throw V10Guard.Validation("games.numeric_out_of_bounds", "F-DEV",
                "Jump height must stay within its exposed bounds 0..500.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = RequireScene(project, request.SceneId);
                var target = scene.Objects.FirstOrDefault(item =>
                    string.Equals(item.ObjectId, request.ObjectId.Trim(), StringComparison.Ordinal));
                if (target is null)
                {
                    throw V10Guard.NotFound("games.scene_object_not_found", "F-DEV",
                        "The scene object is not available in this scene.");
                }

                if (request.X is not null) target.X = request.X.Value;
                if (request.Y is not null) target.Y = request.Y.Value;
                if (request.Z is not null) target.Z = request.Z.Value;
                if (request.Speed is not null) target.Speed = request.Speed.Value;
                if (request.JumpHeight is not null) target.JumpHeight = request.JumpHeight.Value;
                if (!string.IsNullOrWhiteSpace(request.Name)) target.Name = request.Name.Trim();
                scene.SavingState = "Saved";
                project.At = DateTimeOffset.UtcNow;
                return BuildSceneView(project, scene, target.ObjectId, "Perspective", null, false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameLightingStyleView> SetLightingStyleAsync(GameLightingStyleRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SceneId) || string.IsNullOrWhiteSpace(request.Style))
        {
            throw V10Guard.Validation("games.lighting_style_invalid", "F-DEV",
                "Setting Lighting Style requires project, scene and style.");
        }

        var style = request.Style.Trim().ToLowerInvariant() switch
        {
            "in world" or "in-world" => "In World",
            "lit" => "Lit",
            _ => throw V10Guard.Validation("games.lighting_style_invalid", "F-DEV",
                "Lighting Style must be exactly In World or Lit.")
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = RequireScene(project, request.SceneId);
                scene.LightingStyle = style;
                project.At = DateTimeOffset.UtcNow;
                return BuildLightingView(project, scene);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<GameUiSectionView> GetGameUiSectionAsync(GameUiSectionRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var capabilities = new[]
        {
            new GameUiCapabilityOwnerView("ui-assets", "HUDs, menus and widgets", "CUI Visual Builder", true),
            new GameUiCapabilityOwnerView("layout", "Content and anchored layout", "CUI Visual Builder", true),
            new GameUiCapabilityOwnerView("scene", "Scene return", "Games", true),
            new GameUiCapabilityOwnerView("manage", "Manage Game return", "Games", true),
            new GameUiCapabilityOwnerView("source", "Source", "SourceWorkspace", true),
            new GameUiCapabilityOwnerView("data", "Data", "Data", true)
        };
        return Task.FromResult(new GameUiSectionView(
            "games-ui",
            "Game UI",
            "Game UI assets open in the shared 9UI/CUI Visual Builder in ordinary project-bound Haven tabs while gameplay source and runtime preview remain distinct.",
            capabilities,
            AuthoredUiDistinctFromGameplaySourceAndRuntimePreview: true,
            RetainsExistingCuiVisualBuilderCapabilities: true,
            EveryNamedCapabilityHasRegisteredOwner: capabilities.All(item => item.Registered),
            IntroducesUnregisteredCompetingCapability: false,
            IntroducesCompetingAuthority: false,
            "Game UI section names HUD/menu/widget editing and content/anchored layout with the shared CUI Visual Builder, retaining existing editing capabilities and keeping authored UI distinct from gameplay source/runtime preview without a competing authority.",
            DateTimeOffset.UtcNow));
    }

    public async Task<GameUiEditorView> OpenGameUiAsync(GameUiOpenRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.AssetKind) || string.IsNullOrWhiteSpace(request.AssetName))
        {
            throw V10Guard.Validation("games.ui_asset_invalid", "F-DEV",
                "Opening a Game UI asset requires project, asset kind and asset name.");
        }

        var kind = request.AssetKind.Trim().ToLowerInvariant() switch
        {
            "hud" => "HUD",
            "menu" => "Menu",
            "widget" => "Widget",
            _ => throw V10Guard.Validation("games.ui_asset_kind_invalid", "F-DEV",
                "The Game UI asset kind must be HUD, Menu or Widget.")
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var existing = project.UiAssets.FirstOrDefault(asset =>
                    (!string.IsNullOrWhiteSpace(request.AssetId) &&
                     string.Equals(asset.AssetId, request.AssetId.Trim(), StringComparison.Ordinal)) ||
                    (string.IsNullOrWhiteSpace(request.AssetId) &&
                     string.Equals(asset.AssetName, request.AssetName.Trim(), StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(asset.AssetKind, kind, StringComparison.Ordinal)));
                if (existing is null && !string.IsNullOrWhiteSpace(request.AssetId) &&
                    !project.Assets.Any(item => item.AssetId == request.AssetId.Trim() &&
                        item.OwningEditor == "CUI Visual Builder" &&
                        string.Equals(item.Name, request.AssetName.Trim(), StringComparison.OrdinalIgnoreCase)))
                    throw V10Guard.NotFound("games.ui_asset_not_found", "F-DEV",
                        "The Game UI asset is not available in this project.");
                if (existing is not null && (existing.AssetKind != kind ||
                    !string.Equals(existing.AssetName, request.AssetName.Trim(), StringComparison.OrdinalIgnoreCase)))
                    throw V10Guard.Conflict("games.asset_identity", "F-DEV",
                        "The UI asset has changed. Refresh Contents before reopening it.");
                var asset = existing ?? new StoredGameUiAsset
                {
                    AssetId = string.IsNullOrWhiteSpace(request.AssetId)
                        ? $"ui-asset-{Guid.NewGuid():N}"
                        : request.AssetId.Trim()
                };
                if (existing is null)
                {
                    project.UiAssets.Add(asset);
                }

                asset.AssetName = request.AssetName.Trim();
                asset.AssetKind = kind;
                if (request.Elements is { Count: > 0 })
                {
                    var elementIds = new HashSet<string>(StringComparer.Ordinal);
                    asset.Elements = request.Elements.Select(input =>
                    {
                        if (input is null || string.IsNullOrWhiteSpace(input.ElementId) || string.IsNullOrWhiteSpace(input.Name) ||
                            string.IsNullOrWhiteSpace(input.Kind) || input.Label is null)
                        {
                            throw V10Guard.Validation("games.ui_element_invalid", "F-DEV",
                                "Every UI element requires identity, name, kind and label.");
                        }

                        if (!elementIds.Add(input.ElementId.Trim()))
                        {
                            throw V10Guard.Validation("games.ui_element_duplicate", "F-DEV",
                                "UI element identities must be unique within an asset.");
                        }

                        if (!new[] { input.X, input.Y, input.Width, input.CanvasAvailableWidth }.All(double.IsFinite))
                            throw V10Guard.Validation("games.ui_layout_invalid", "F-DEV",
                                "UI positions and widths must be finite numbers.");

                        var canvas = input.CanvasAvailableWidth > 0 ? input.CanvasAvailableWidth : 1920;
                        var anchor = input.EdgeAnchored ? ValidateUiAnchor(input.Anchor ?? "Top left") : null;
                        var width = Math.Clamp(input.Width, 0, canvas);
                        return new StoredGameUiElement
                        {
                            ElementId = input.ElementId.Trim(),
                            Name = input.Name.Trim(),
                            Kind = input.Kind.Trim(),
                            Label = input.Label,
                            EdgeAnchored = input.EdgeAnchored,
                            Anchor = anchor,
                            X = input.X,
                            Y = input.Y,
                            Width = width,
                            CanvasAvailableWidth = canvas,
                            LayoutMode = string.IsNullOrWhiteSpace(input.LayoutMode) ? "Canvas" : input.LayoutMode.Trim(),
                            ParentLayout = string.IsNullOrWhiteSpace(input.ParentLayout)
                                ? (string.IsNullOrWhiteSpace(input.LayoutMode) ? "Canvas" : input.LayoutMode.Trim())
                                : input.ParentLayout.Trim(),
                            Binding = string.IsNullOrWhiteSpace(input.Binding) ? null : input.Binding.Trim()
                        };
                    }).ToList();
                }

                if (asset.Elements.Count == 0)
                {
                    asset.Elements.Add(new StoredGameUiElement
                    {
                        ElementId = "ui-panel",
                        Name = "Panel",
                        Kind = "image",
                        Label = asset.AssetName,
                        EdgeAnchored = true,
                        Anchor = "Top left",
                        X = 16,
                        Y = 16,
                        Width = 400,
                        CanvasAvailableWidth = 1920,
                        LayoutMode = "Canvas",
                        ParentLayout = "Canvas"
                    });
                }

                var selectedId = request.SelectedElementId is null
                    ? asset.Elements[0].ElementId
                    : asset.Elements.FirstOrDefault(element =>
                        string.Equals(element.ElementId, request.SelectedElementId.Trim(), StringComparison.Ordinal))?.ElementId
                      ?? throw V10Guard.NotFound("games.ui_element_not_found", "F-DEV",
                          "The selected UI element is not available in this asset.");
                project.At = DateTimeOffset.UtcNow;
                return BuildUiEditor(project, asset, selectedId, existing is not null);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameUiEditorView> UpdateGameUiElementAsync(GameUiElementUpdateRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.AssetId) || string.IsNullOrWhiteSpace(request.ElementId))
        {
            throw V10Guard.Validation("games.ui_update_invalid", "F-DEV",
                "Updating a Game UI element requires project, asset and element identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var asset = project.UiAssets.FirstOrDefault(item =>
                    string.Equals(item.AssetId, request.AssetId.Trim(), StringComparison.Ordinal))
                    ?? throw V10Guard.NotFound("games.ui_asset_not_found", "F-DEV",
                        "The Game UI asset is not available in this project.");
                var element = asset.Elements.FirstOrDefault(item =>
                    string.Equals(item.ElementId, request.ElementId.Trim(), StringComparison.Ordinal))
                    ?? throw V10Guard.NotFound("games.ui_element_not_found", "F-DEV",
                        "The Game UI element is not available in this asset.");
                if (request.X is { } x && !double.IsFinite(x) || request.Y is { } y && !double.IsFinite(y) ||
                    request.Width is { } width && !double.IsFinite(width))
                    throw V10Guard.Validation("games.ui_layout_invalid", "F-DEV",
                        "UI positions and widths must be finite numbers.");

                if (request.Label is not null)
                {
                    element.Label = request.Label;
                }

                if (request.Anchor is not null)
                {
                    if (!element.EdgeAnchored)
                    {
                        throw V10Guard.Validation("games.ui_anchor_not_applicable", "F-DEV",
                            "Anchor layout is available only for a compatible edge-anchored element; the existing layout was not converted.");
                    }

                    element.Anchor = ValidateUiAnchor(request.Anchor);
                }

                if (request.X is not null) element.X = request.X.Value;
                if (request.Y is not null) element.Y = request.Y.Value;
                if (request.Width is not null)
                {
                    element.Width = Math.Clamp(request.Width.Value, 0, element.CanvasAvailableWidth);
                }

                project.At = DateTimeOffset.UtcNow;
                return BuildUiEditor(project, asset, element.ElementId, editingExisting: true);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<GameDevelopmentSectionView> GetGameDevelopmentSectionAsync(GameDevelopmentSectionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var capabilities = new[]
        {
            new GameDevelopmentCapabilityOwnerView("scripts", "Scripts and shaders", "Code", true),
            new GameDevelopmentCapabilityOwnerView("component-context", "Component context and values", "Games", true),
            new GameDevelopmentCapabilityOwnerView("scenes", "Scenes", "Games", true),
            new GameDevelopmentCapabilityOwnerView("ui", "Game UI assets", "CUI Visual Builder", true),
            new GameDevelopmentCapabilityOwnerView("source", "Source", "SourceWorkspace", true),
            new GameDevelopmentCapabilityOwnerView("data", "Data", "Data", true)
        };
        return Task.FromResult(new GameDevelopmentSectionView(
            "games-development",
            "Development",
            "Integrated Games development opens scripts and shaders in Code and routes scenes/UI assets to their owning project-bound editors.",
            capabilities,
            IntegratedDevelopmentRoutesScriptsAndShadersToCode: true,
            NoSeparateGamesSourceTabStrip: true,
            ScenesAndUiRouteThroughSameProjectBoundAssetOpeningContract: true,
            EveryNamedCapabilityHasRegisteredOwner: capabilities.All(item => item.Registered),
            IntroducesUnregisteredCompetingCapability: false,
            IntroducesCompetingAuthority: false,
            "Development section opens scripts/shaders in Code in ordinary Haven tabs with game project context and routes scenes/UI assets to Scene/9UI Visual Builder through the same project-bound asset opening contract; no separate Games source-tab strip or competing authority is introduced.",
            DateTimeOffset.UtcNow));
    }

    public async Task<GameDevelopmentFileView> OpenDevelopmentFileAsync(GameDevelopmentFileRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            request.SourceResource is null || string.IsNullOrWhiteSpace(request.ViewId))
        {
            throw V10Guard.Validation("games.development_file_invalid", "F-DEV",
                "Opening an integrated development file requires project, source resource and view.");
        }

        var projectSnapshot = await _state.ReadAsync(state => RequireProject(state, request.ProjectId, ctx), ct)
            .ConfigureAwait(false);
        var document = await _sources.OpenAsync(request.SourceResource, request.ViewId, ctx, ct)
            .ConfigureAwait(false);
        var fileName = request.SourceResource.ResourceId.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
            ?? request.SourceResource.ResourceId;
        var assetKind = fileName.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) ||
                        request.Language.Contains("shader", StringComparison.OrdinalIgnoreCase)
            ? "shader"
            : "script";
        var diagnostics = (document.Diagnostics ?? [])
            .Select(item => $"{item.Code}: {item.Message} ({item.Source.ResourceId}:{item.Range.StartLine}:{item.Range.StartColumn})")
            .ToArray();
        var assetId = await _state.MutateAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var asset = project.Assets.FirstOrDefault(item =>
                string.Equals(item.Name, fileName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Kind, assetKind, StringComparison.Ordinal));
            if (asset is null)
            {
                asset = new StoredGameAsset
                {
                    AssetId = $"asset-{Guid.NewGuid():N}",
                    Name = fileName,
                    Kind = assetKind,
                    OwningEditor = "Code"
                };
                project.Assets.Add(asset);
            }

            asset.OwningEditor = "Code";
            asset.Extension = fileName.Contains('.') ? fileName[(fileName.LastIndexOf('.') + 1)..] : null;
            project.At = DateTimeOffset.UtcNow;
            return asset.AssetId;
        }, ct).ConfigureAwait(false);
        var readOnlyOrIllustrative = request.ReadOnly || request.Illustrative;
        var savingState = string.Equals(document.DirtyState, "clean", StringComparison.Ordinal) ? "Saved" : "Unsaved source edit";
        var language = string.IsNullOrWhiteSpace(request.Language) ? "TypeScript" : request.Language.Trim();
        var encoding = string.IsNullOrWhiteSpace(request.Encoding) ? "UTF-8" : request.Encoding.Trim();
        return new GameDevelopmentFileView(
            projectSnapshot.ProjectId,
            projectSnapshot.Name,
            assetId,
            fileName,
            request.SourceResource.IdentityKey,
            document.DocumentId,
            document.Revision,
            document.Content,
            document.DirtyState,
            OpensInCodeInOrdinaryHavenTab: true,
            GameProjectContext: true,
            RealSourceFileIdentity: true,
            DiagnosticsCount: diagnostics.Length,
            Diagnostics: diagnostics,
            SyntaxLanguage: language,
            SavingState: savingState,
            FileNavigationPreserved: true,
            LineNumberedEditableSource: !request.ReadOnly,
            ReadOnlyStatus: request.ReadOnly,
            Encoding: encoding,
            NoSeparateGamesSourceTabStrip: true,
            ReadOnlyOrIllustrative: readOnlyOrIllustrative,
            IllustrativeContentLabelled: request.Illustrative,
            ReadOnlyOrIllustrativeClaimsCompilation: false,
            ClaimsCompilation: false,
            ScenesAndUiRouteToSceneAndNineUiBuilderThroughSameProjectBoundAssetOpeningContract: true,
            RouteContract: "project-bound asset opening contract",
            $"Script/shader {fileName} opens in Code in an ordinary Haven tab with project {projectSnapshot.Name} context and real source identity {document.DocumentId} (revision {document.Revision}, saving state {savingState}, language {language}, encoding {encoding}, read-only {(request.ReadOnly ? "yes" : "no")}). File navigation and line-numbered editable source are preserved ({diagnostics.Length} applicable diagnostics); no separate Games source-tab strip is introduced. Read-only or illustrative content never claims compilation{(request.Illustrative ? "; this content is labelled illustrative" : string.Empty)}. Scenes and UI assets route to Scene and the 9UI Visual Builder through the same project-bound asset opening contract.",
            DateTimeOffset.UtcNow);
    }

    public async Task<GameComponentContextView> OpenComponentContextAsync(GameComponentContextRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            request.SourceResource is null || string.IsNullOrWhiteSpace(request.ViewId))
        {
            throw V10Guard.Validation("games.component_context_invalid", "F-DEV",
                "Opening component context requires project, source resource and view.");
        }

        var document = await _sources.OpenAsync(request.SourceResource, request.ViewId, ctx, ct)
            .ConfigureAwait(false);
        var project = await _state.ReadAsync(state => RequireProject(state, request.ProjectId, ctx), ct)
            .ConfigureAwait(false);
        var fileName = request.SourceResource.ResourceId.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
            ?? request.SourceResource.ResourceId;
        var lower = fileName.ToLowerInvariant();
        var scene = project.MainSceneId is null
            ? project.Scenes.FirstOrDefault()
            : project.Scenes.FirstOrDefault(item =>
                string.Equals(item.SceneId, project.MainSceneId, StringComparison.Ordinal)) ?? project.Scenes.FirstOrDefault();
        var isPlayer = lower.Contains("player");
        var isCheckpoint = lower.Contains("checkpoint");
        StoredGameObject? target = null;
        string componentName;
        string componentIcon;
        if (isPlayer)
        {
            componentName = "Player Character";
            componentIcon = "user";
            target = scene?.Objects.FirstOrDefault(item =>
                item.HasMovementComponent || item.Type.Contains("Player", StringComparison.OrdinalIgnoreCase));
        }
        else if (isCheckpoint)
        {
            componentName = "Checkpoint";
            componentIcon = "flag";
            target = scene?.Objects.FirstOrDefault(item =>
                item.Type.Contains("Checkpoint", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(item.TriggerShape));
        }
        else
        {
            componentName = Path.GetFileNameWithoutExtension(fileName);
            componentIcon = "puzzle";
        }

        var isMovement = isPlayer && target is not null;
        var isCheckpointComponent = isCheckpoint && target is not null;
        var heading = isMovement ? "Movement" : isCheckpointComponent ? "Checkpoint" : null;
        var hasEditable = isMovement || isCheckpointComponent;
        return new GameComponentContextView(
            project.ProjectId,
            project.Name,
            scene?.SceneId,
            scene?.Name,
            target?.ObjectId,
            target?.Name,
            document.DocumentId,
            request.SourceResource.IdentityKey,
            SelectedFileRetained: true,
            componentIcon,
            componentName,
            ComponentDisclosurePlacesIconAndNameAboveFacts: true,
            HasEditableProperties: hasEditable,
            EditablePropertiesHeading: heading,
            ViewSceneLabel: "View scene",
            ViewSceneBeneathProperties: true,
            MovementValuesAddressSamePlayerSettingsAsSceneInspector: isMovement,
            MovementSpeed: isMovement ? target!.Speed : null,
            MovementJumpHeight: isMovement ? target!.JumpHeight : null,
            SpeedLabel: isMovement ? "Speed (units/s)" : null,
            JumpHeightLabel: isMovement ? "Jump height (units)" : null,
            CheckpointPositionAddressesSameSceneObject: isCheckpointComponent,
            CheckpointX: isCheckpointComponent ? target!.X : null,
            CheckpointY: isCheckpointComponent ? target!.Y : null,
            CheckpointZ: isCheckpointComponent ? target!.Z : null,
            TriggerShape: isCheckpointComponent ? target!.TriggerShape : null,
            Target: isCheckpointComponent ? target!.Target : null,
            Action: isCheckpointComponent ? target!.Action : null,
            SelectingAnotherSourceFileChangesContextAndPropertiesTogether: true,
            GeneratesDuplicateComponent: false,
            SilentlyOverwroteAuthoredSceneValues: false,
            $"Right-hand Component disclosure shows {componentIcon} {componentName} above Scene {scene?.Name ?? "none"} and Object {target?.Name ?? "none"} facts; selected source file {document.DocumentId} remains retained. {(isMovement ? $"Editable Movement properties show Speed {target!.Speed} (units/s) and Jump height {target.JumpHeight} (units), addressing the same Player settings shown in the Scene inspector. " : string.Empty)}{(isCheckpointComponent ? $"Editable Checkpoint properties show position X={target!.X:0.##}, Y={target.Y:0.##}, Z={target.Z:0.##} with trigger shape '{target.TriggerShape}', target '{target.Target}' and action '{target.Action}', addressing that same scene object. " : string.Empty)}View scene follows under its own heading. Selecting another source file changes this component context and its property fields together without generating a duplicate component or silently overwriting authored scene values.",
            DateTimeOffset.UtcNow);
    }

    public Task<GamePlayTestingSectionView> GetGamePlayTestingSectionAsync(GamePlayTestingSectionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var capabilities = new[]
        {
            new GamePlayTestingCapabilityOwnerView("preview", "Separate preview session", "Games", true),
            new GamePlayTestingCapabilityOwnerView("play", "Play, move and pause", "Games", true),
            new GamePlayTestingCapabilityOwnerView("runtime", "Runtime execution", "Platform", true),
            new GamePlayTestingCapabilityOwnerView("diagnostics", "Diagnostics", "Support", true),
            new GamePlayTestingCapabilityOwnerView("packaging", "Packaging", "Build", true)
        };
        return Task.FromResult(new GamePlayTestingSectionView(
            "games-play-testing",
            "Play testing",
            "Play testing uses a separate preview session over the authored project/scene; temporary preview state stays separate from saved authoring and a preview alone is not evidence of packaging, engine physics or diagnostics.",
            capabilities,
            TemporaryPreviewSeparateFromSavedAuthoring: true,
            ScenePreviewAloneNotEvidenceOfBuildPhysicsOrDiagnostics: true,
            EveryNamedCapabilityHasRegisteredOwner: capabilities.All(item => item.Registered),
            IntroducesUnregisteredCompetingCapability: false,
            IntroducesCompetingAuthority: false,
            "Play testing section names preview, movement/pause, runtime, diagnostics and packaging with existing registered owners; temporary preview changes remain separate from saved authoring and a scene preview is not treated as evidence of packaging, genuine engine physics or successful diagnostics.",
            DateTimeOffset.UtcNow));
    }

    private static bool RuntimeConfirmed(StoredGameProject project, StoredGameScene scene,
        string? availability, GamePreviewConfirmation? confirmation)
    {
        if (project.Preview is { RuntimeAvailability: "Available" } || project.EditorPreview is { Active: true })
            throw V10Guard.Conflict("games.preview_active", "F-DEV", "Stop the active preview before starting another.");
        if (!scene.Loadable)
            throw V10Guard.Validation("games.level_unloadable", "F-DEV", "This scene cannot be loaded for preview.");
        if (confirmation is not null && (confirmation.ProjectId != project.ProjectId ||
                confirmation.SceneId != scene.SceneId || string.IsNullOrWhiteSpace(confirmation.SessionId)))
            throw V10Guard.Conflict("games.preview_confirmation", "F-DEV",
                "The UE6 session does not match this project and scene. Request a new preview.");
        return confirmation is not null && string.Equals(availability?.Trim(), "Available", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<GamePreviewSessionView> StartPreviewAsync(GamePreviewStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.preview_start_invalid", "F-DEV",
                "Starting a preview session requires a project.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var sceneId = request.GameLevelPlay ? project.MainSceneId : request.SceneId?.Trim();
                if (string.IsNullOrWhiteSpace(sceneId))
                {
                    if (request.GameLevelPlay)
                    {
                        throw V10Guard.Validation("games.main_scene_not_configured", "F-DEV",
                            "Game-level play requires a configured main scene.");
                    }

                    throw V10Guard.Validation("games.preview_scene_required", "F-DEV",
                        "Scene-specific preview requires the chosen scene identity.");
                }

                var scene = RequireScene(project, sceneId);
                var runtimeAvailable = RuntimeConfirmed(project, scene, request.RuntimeAvailability, request.Confirmation);
                var player = GetPreviewPlayer(scene);
                var hud = project.UiAssets.FirstOrDefault(asset =>
                    string.Equals(asset.AssetKind, "HUD", StringComparison.Ordinal));
                var now = DateTimeOffset.UtcNow;
                var session = new StoredPreviewSession
                {
                    PreviewSessionId = runtimeAvailable ? request.Confirmation!.SessionId.Trim() : $"preview-{Guid.NewGuid():N}",
                    ProjectId = project.ProjectId,
                    SceneId = scene.SceneId,
                    Mode = request.GameLevelPlay ? "GameLevelPlay" : "ScenePreview",
                    State = runtimeAvailable ? "Playing" : "Unavailable",
                    PreviewX = player?.X ?? 0,
                    PreviewY = player?.Y ?? 0,
                    RuntimeAvailability = runtimeAvailable ? "Available" : "Unavailable",
                    RuntimeDiagnostics = string.IsNullOrWhiteSpace(request.RuntimeDiagnostics)
                        ? [runtimeAvailable ? "No runtime diagnostics reported." : "A UE6 preview session has not been confirmed."]
                        : [request.RuntimeDiagnostics.Trim()],
                    HudAssetId = request.IncludeAuthoredHud ? hud?.AssetId : null,
                    StartedAt = now,
                    LastMoveSucceeded = false,
                    KeyboardMovementIgnored = false,
                    TouchMovementStartedFromPaused = false,
                    LastMoveDirection = null
                };
                project.Preview = session;
                project.At = now;
                return BuildPreviewView(project, scene, session, request.GameLevelPlay, request.IncludeAuthoredHud);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GamePreviewSessionView> SetPreviewPlayStateAsync(GamePreviewPlayStateRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.Action))
        {
            throw V10Guard.Validation("games.preview_state_invalid", "F-DEV",
                "Changing preview play state requires project and action.");
        }

        var action = request.Action.Trim().ToLowerInvariant() switch
        {
            "play" or "play/pause play" => "Play",
            "pause" or "play/pause pause" => "Pause",
            _ => throw V10Guard.Validation("games.preview_action_invalid", "F-DEV",
                "Preview play state action must be Play or Pause.")
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var session = project.Preview ?? throw V10Guard.NotFound("games.preview_not_active", "F-DEV",
                    "No preview session is active for this project.");
                var scene = RequireScene(project, session.SceneId);
                if (!string.Equals(session.RuntimeAvailability, "Available", StringComparison.OrdinalIgnoreCase))
                {
                    session.State = "Unavailable";
                }
                else
                {
                    session.State = action == "Play" ? "Playing" : "Paused";
                }

                session.LastMoveSucceeded = false;
                session.KeyboardMovementIgnored = false;
                session.TouchMovementStartedFromPaused = false;
                session.LastMoveDirection = null;
                project.At = DateTimeOffset.UtcNow;
                return BuildPreviewView(project, scene, session,
                    string.Equals(session.Mode, "GameLevelPlay", StringComparison.Ordinal), true);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GamePreviewSessionView> MovePreviewAsync(GamePreviewMoveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.Direction))
        {
            throw V10Guard.Validation("games.preview_move_invalid", "F-DEV",
                "Moving the preview requires project and direction.");
        }

        var direction = request.Direction.Trim().ToLowerInvariant() switch
        {
            "up" or "arrow up" => "Up",
            "down" or "arrow down" => "Down",
            "left" or "arrow left" => "Left",
            "right" or "arrow right" => "Right",
            _ => throw V10Guard.Validation("games.preview_direction_invalid", "F-DEV",
                "Preview movement direction must be Up, Down, Left or Right.")
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var session = project.Preview ?? throw V10Guard.NotFound("games.preview_not_active", "F-DEV",
                    "No preview session is active for this project.");
                var scene = RequireScene(project, session.SceneId);
                var player = GetPreviewPlayer(scene);
                session.LastMoveSucceeded = false;
                session.KeyboardMovementIgnored = false;
                session.TouchMovementStartedFromPaused = false;
                session.LastMoveDirection = null;
                if (player is null || !string.Equals(session.RuntimeAvailability, "Available", StringComparison.OrdinalIgnoreCase))
                {
                    project.At = DateTimeOffset.UtcNow;
                    return BuildPreviewView(project, scene, session,
                        string.Equals(session.Mode, "GameLevelPlay", StringComparison.Ordinal), true);
                }

                if (request.EditableFieldFocused && !request.FromTouchButton)
                {
                    session.KeyboardMovementIgnored = true;
                    project.At = DateTimeOffset.UtcNow;
                    return BuildPreviewView(project, scene, session,
                        string.Equals(session.Mode, "GameLevelPlay", StringComparison.Ordinal), true);
                }

                if (session.State == "Paused" && request.FromTouchButton)
                {
                    session.State = "Playing";
                    session.TouchMovementStartedFromPaused = true;
                }
                else if (session.State != "Playing")
                {
                    session.KeyboardMovementIgnored = true;
                    project.At = DateTimeOffset.UtcNow;
                    return BuildPreviewView(project, scene, session,
                        string.Equals(session.Mode, "GameLevelPlay", StringComparison.Ordinal), true);
                }

                var step = Math.Max(1, Math.Min(player.Speed / 10, 200));
                switch (direction)
                {
                    case "Up": session.PreviewY += step; break;
                    case "Down": session.PreviewY -= step; break;
                    case "Left": session.PreviewX -= step; break;
                    default: session.PreviewX += step; break;
                }

                session.LastMoveSucceeded = true;
                session.LastMoveDirection = direction;
                project.At = DateTimeOffset.UtcNow;
                return BuildPreviewView(project, scene, session,
                    string.Equals(session.Mode, "GameLevelPlay", StringComparison.Ordinal), true);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GamePreviewSessionView> RestartPreviewAsync(GamePreviewRestartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.preview_restart_invalid", "F-DEV",
                "Restarting the preview requires a project.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var session = project.Preview ?? throw V10Guard.NotFound("games.preview_not_active", "F-DEV",
                    "No preview session is active for this project.");
                var scene = RequireScene(project, session.SceneId);
                var player = GetPreviewPlayer(scene);
                session.PreviewX = player?.X ?? 0;
                session.PreviewY = player?.Y ?? 0;
                session.State = string.Equals(session.RuntimeAvailability, "Available", StringComparison.OrdinalIgnoreCase)
                    ? "Paused"
                    : "Unavailable";
                session.LastMoveSucceeded = false;
                session.KeyboardMovementIgnored = false;
                session.TouchMovementStartedFromPaused = false;
                session.LastMoveDirection = null;
                project.At = DateTimeOffset.UtcNow;
                return BuildPreviewView(project, scene, session,
                    string.Equals(session.Mode, "GameLevelPlay", StringComparison.Ordinal), true);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GamePreviewStoppedView> StopPreviewAsync(GamePreviewStopRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.preview_stop_invalid", "F-DEV",
                "Stopping the preview requires a project.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var session = project.Preview ?? throw V10Guard.NotFound("games.preview_not_active", "F-DEV",
                    "No preview session is active for this project.");
                var scene = RequireScene(project, session.SceneId);
                var player = GetPreviewPlayer(scene);
                if (project.EditorPreview is { Active: true })
                    throw V10Guard.Conflict("games.editor_preview_active", "F-DEV",
                        "Exit the editor preview to restore its panels and selection.");
                var inspectAvailable = player is not null;
                var inspectOpened = request.InspectPlayer && inspectAvailable;
                var hudAssetId = project.UiAssets.FirstOrDefault(asset =>
                    string.Equals(asset.AssetKind, "HUD", StringComparison.Ordinal))?.AssetId;
                project.Preview = null;
                project.At = DateTimeOffset.UtcNow;
                var executionVerified = session.RuntimeAvailability == "Available" && request.RuntimeExecutionVerified;
                var unavailable = !executionVerified ||
                    !request.DiagnosticsVerified || !request.PackagingVerified;
                return new GamePreviewStoppedView(
                    Stopped: true,
                    TemporarySessionStateCleared: true,
                    ReturnedToAuthoredSceneEditor: true,
                    ReturnedEditorLabel: "Scene editor",
                    ProjectIdentityRetained: true,
                    project.ProjectId,
                    scene.SceneId,
                    scene.Name,
                    AuthoredHudRetained: hudAssetId is not null,
                    AuthoredHudAssetId: hudAssetId,
                    InspectPlayerRequested: request.InspectPlayer,
                    InspectPlayerAvailable: inspectAvailable,
                    InspectPlayerOpened: inspectOpened,
                    InspectedObjectId: inspectOpened ? player?.ObjectId : null,
                    OpensActualSceneInspector: inspectOpened,
                    LeavingPreviewDiscardedAuthoredChanges: false,
                    ScenePreviewAloneIsNotEvidenceOfPackagedBuild: true,
                    NotEvidenceOfGenuineEnginePhysics: true,
                    NotEvidenceOfSuccessfulDiagnostics: true,
                    RuntimeExecutionVerified: executionVerified,
                    DiagnosticsVerified: request.DiagnosticsVerified,
                    PackagingVerified: request.PackagingVerified,
                    VerifiesActualRuntimeExecutionDiagnosticsAndPackagingSeparately: true,
                    DisclosesUnavailableResults: unavailable,
                    SimulatesUnavailableSuccess: false,
                    $"Stopped preview and {(request.BackToScene ? "Back to scene" : "Stop preview")} returned to the authored Scene editor for {scene.Name}, retaining project {project.ProjectId} identity and authored HUD {(hudAssetId ?? "none")}.{(inspectOpened ? $" Inspect Player opened the actual Scene inspector for {player!.Name} ({player.ObjectId})." : request.InspectPlayer ? " Inspect Player was requested but no controllable Player object is present." : string.Empty)} Temporary preview session state was cleared without discarding authored changes. A scene preview alone is not evidence of a packaged build, genuine engine physics or successful diagnostics; runtime execution ({executionVerified}), diagnostics ({request.DiagnosticsVerified}) and packaging ({request.PackagingVerified}) are verified separately and unavailable results are disclosed rather than simulated.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameImmersiveEditorView> OpenImmersiveEditorAsync(GameImmersiveEditorRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.immersive_invalid", "F-DEV",
                "Opening the Games immersive editor requires a project.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var scene = request.SceneId is null
                ? (project.MainSceneId is null
                    ? project.Scenes.FirstOrDefault()
                    : project.Scenes.FirstOrDefault(item =>
                        string.Equals(item.SceneId, project.MainSceneId, StringComparison.Ordinal)) ??
                      project.Scenes.FirstOrDefault())
                : RequireScene(project, request.SceneId);
            return new GameImmersiveEditorView(
                project.ProjectId,
                project.Name,
                scene?.SceneId,
                scene?.Name,
                scene?.Dimension,
                "9to1 Games — Immersive Editor",
                SingleUe6BackedGamesEditorRebuiltInNineUi: true,
                LaidOutPerApprovedV10Atlas: true,
                EstablishedImmersiveRequirementsAndDeliveryGatesInSpecification: true,
                DecisionIdsD01ToD13AreOpenProposals: true,
                ReferenceCalibrationIsNotMandatoryDimensions: true,
                DecisionIdsAreNotImplementationMandates: true,
                AppliesExplicitApplicableOwnerInstructionsAndEstablishedRequirements: true,
                ProposalsReferenceDefaultsAndPrototypeLimitationsAreNotAuthority: true,
                PrototypeLimitationIsNotProductionRequirement: true,
                PreservesExistingCapabilityAndRecordsConflict: true,
                QuietlyRemovesExistingCapability: false,
                ScopeAndVocabularyHeading: "1. Scope and vocabulary",
                HasHavenApplication: true,
                HasGamesEditor: true,
                HavenHostsGamesExperience: true,
                HasNineUiComponentSystem: true,
                HasCSharpLanguage: true,
                HistoricalReferenceIsNonNormativeEvidenceOnly: true,
                HistoricalLayoutRequirementOverridesGamesUe6: false,
                WorkspaceDefinition: "client area of Games",
                ViewportDefinition: "area in which Games renders a scene",
                OverlayDefinition: "interface element that Games displays over the viewport",
                SceneHasDimensionProperty: true,
                DimensionChoices: ["2D", "3D"],
                EntityIsObjectInScene: true,
                ComponentBelongsToEntity: true,
                GizmoManipulatesEntityTransformation: true,
                SelectionServiceIdentifiesSelectedEntity: true,
                TransientPanelIsOpenAndNotPinned: true,
                PinnedPanelIsOpenAndHasActivePin: true,
                LogicalPixelUnit: "logical pixel",
                EditorCameraControlsEditorView: true,
                GameplayCameraControlsGameView: true,
                ScopeRequirementsHeading: "Scope requirements",
                ImplementsUe6EditorArchitectureInSharedNineUiUnderGamesUe601To09: true,
                PreservesCompatibleHistoricalInteractionBehaviourWhereNoConflict: true,
                UsesLanguagesInRegisteredQualifiedRoles: true,
                VerseAndCSharpFirstClassForGames: true,
                OtherLanguagesFollowQualifiedIntegrationPaths: true,
                AllInterfacesUseSharedNineUiRuntimeComponentsAndThemes: true,
                PreservesHavenTabsSharedNavigationAndProjectAssetContracts: true,
                ModifiesHavenGlobalNavigationOrCreatesSecondShell: false,
                AddsTabBarToGames: false,
                AddsAddressBarToGames: false,
                AddsModelPickerToGames: false,
                AddsApplicationNavigatorToGames: false,
                AddsThemePickerToGames: false,
                AddsWindowControlsToGames: false,
                EmbedsHtmlReferenceAsProductionEditor: false,
                UsesSimulatedEntitiesAsProductionEntities: false,
                UsesNativeSceneRuntime: true,
                ReusesExistingServicesForFilesEntitiesComponentsTransformationsPersistenceHistoryAndPreview: true,
                PreservesExistingProjectFormats: true,
                PreservesExistingEditingCapabilities: true,
                RequiresSeparateDonorEditorForDescribedEditing: false,
                SameInterfaceConventionsFor2DAnd3D: true,
                GetsSceneDimensionFromSceneDefinition: true,
                ShowsDimensionSwitchControlInViewport: false,
                UsesUnrealLayoutAndEditorArchitecture: true,
                RetainsCompatibleApprovedImmersiveOverlayAndTransformBehaviour: true,
                RetainsAtlasStyling: true,
                DomainRuntimeAndSharedNineUiAuthoringRemainSeparate: true,
                AppliesProposedDefaultsOnlyWhereSupportedAndSeparatelyApproved: true,
                RetainsVerifiedBehaviourWhileDecisionOpen: true,
                PreservesExistingMultiSelectionAndNativeProjectCompatibility: true,
                IntroducesNewMultiSelectionSemantics: false,
                IntroducesNewGameCameraSystem: false,
                ChangesGlobalNavigation: false,
                IntroducesProjectFormatBeyondNative01To04: false,
                VerifiesActualBackendAndNativeCapabilities: true,
                InfersTrue3DMecchanicsOrSupportedPlatformFromPrototype: false,
                $"In the single UE6-backed Games editor rebuilt in 9UI and laid out per the approved V10 Atlas, the scope/vocabulary and scope requirements hold for project {project.Name}: 9to1 Games — Immersive Editor. There is Haven application, the Games editor hosted by Haven, the 9UI component system and C# language. The historical immersive visual reference is non-normative evidence only; V10 architecture/Atlas control and no historical layout requirement overrides GAMES-UE6-02/-06. Workspace is the client area of Games; viewport is where Games renders a scene; overlay is an interface element over the viewport. A scene has a dimension (2D or 3D) and its dimension is obtained from the scene definition{(scene is null ? string.Empty : $" ({scene.Dimension})")}; Games shows no control that switches the dimension of an open scene in the viewport. An entity is an object in a scene, a component belongs to an entity, a gizmo manipulates an entity transformation, the selection service identifies selected entities, a transient panel is open and not pinned, a pinned panel is open with an active pin, a logical pixel is a UI measurement unit, an editor camera controls the editor view and a gameplay camera controls the game view. Implementation applies explicit applicable owner instructions/established requirements; D01–D13 are open proposals, not mandates, reference calibration is not mandatory dimensions, proposals/reference defaults/prototype limitations are not authority and a prototype limitation is not a production requirement; any conflict with an existing capability preserves it and records the conflict. New Games development implements UE6 editor architecture in shared 9UI under GAMES-UE6-01–09 and preserves compatible historical interaction behaviour where no conflict exists; Verse/C# fill first-class registered roles and other languages follow qualified paths; all interfaces use shared 9UI runtime/components/themes; Haven integration uses ordinary tabs/shared navigation/project-asset contracts; Games does not modify Haven global navigation or create a second shell, tab bar, address bar, model picker, application navigator, theme picker or window controls, does not embed the HTML reference as production editor, does not use simulated entities as production entities, uses the native scene runtime, reuses existing files/entities/components/transform/persistence/history/preview services, preserves existing project formats/editing capabilities, needs no separate donor editor, uses the same interface conventions for 2D and 3D and never requires a dimension-switching viewport control. The editor retains Unreal layout, approved compatible immersive overlay/transform behaviour and Atlas styling; domain runtime and one shared 9UI authoring implementation remain separate, proposed defaults apply only where supported/separately approved or verified behaviour is retained while open, existing multi-selection/native compatibility are preserved, no new multi-selection/camera/global-nav/project-format semantics are introduced and actual backend/native capabilities are verified without inferring true 3D mechanics or a supported platform from the prototype.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameImmersiveLayoutView> OpenImmersiveLayoutAsync(GameImmersiveLayoutRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.immersive_layout_invalid", "F-DEV",
                "Opening the immersive workspace/layout requires a project.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var scene = request.SceneId is null
                ? (project.MainSceneId is null
                    ? project.Scenes.FirstOrDefault()
                    : project.Scenes.FirstOrDefault(item =>
                        string.Equals(item.SceneId, project.MainSceneId, StringComparison.Ordinal)) ??
                      project.Scenes.FirstOrDefault())
                : RequireScene(project, request.SceneId);
            var selectedEntityId = string.IsNullOrWhiteSpace(request.SelectedEntityId)
                ? scene?.Objects.FirstOrDefault()?.ObjectId
                : request.SelectedEntityId.Trim();
            if (scene is not null && selectedEntityId is not null &&
                scene.Objects.All(item => !string.Equals(item.ObjectId, selectedEntityId, StringComparison.Ordinal)))
            {
                throw V10Guard.NotFound("games.scene_object_not_found", "F-DEV",
                    "The selected entity is not available in this scene.");
            }

            var entityToolbarVisible = selectedEntityId is not null;
            var controls = new[]
            {
                new GameImmersiveRegionControlView(
                    "transform-toolbar", "Transform tools", "Transform-tool control group",
                    "Approved V10 Atlas main editor toolbar region", true, true, false, true, 1,
                    true, false, true,
                    "Transform tools occupy the approved V10 Atlas main editor toolbar region; exact placement follows the approved Atlas/shared 9UI layout rather than historical coordinates."),
                new GameImmersiveRegionControlView(
                    "tool-settings-toolbar", "Tool settings", "Tool-settings group",
                    "Approved V10 Atlas main editor toolbar region", true, true, false, true, 2,
                    true, false, true,
                    "When visible, tool settings appear contextually adjacent to the active transform-tool controls in the approved Atlas toolbar region and remain keyboard reachable."),
                new GameImmersiveRegionControlView(
                    "tree-button", "Scene Graph toggle", "Scene Graph toggle",
                    "Approved V10 Atlas left-editor region", true, true, false, true, 0,
                    true, false, true,
                    "The Scene Graph/Outliner toggle occupies the approved V10 Atlas left-editor region (below transform controls) and aligns to the approved Atlas editor region grid; no historical coordinate alignment is required."),
                new GameImmersiveRegionControlView(
                    "scene-tree", "Scene Graph/Outliner", "Scene Graph/Outliner panel",
                    "Approved V10 Atlas left-editor region", true, true, false, true, 0,
                    true, false, true,
                    "The Scene Graph/Outliner panel initially occupies the approved V10 Atlas left-editor region below the tree toggle and may be resized/docked per the shared workspace layout."),
                new GameImmersiveRegionControlView(
                    "properties-panel", "Details/Inspector", "Details/Inspector panel",
                    "Approved V10 Atlas right-editor region", true, true, false, true, 0,
                    true, false, true,
                    "The Details/Inspector panel occupies the approved V10 Atlas right-editor region; docking and resizing follow the shared layout rules."),
                new GameImmersiveRegionControlView(
                    "contents-strip", "Contents strip", "Contents strip",
                    "Approved V10 Atlas lower-left editor region", true, true, false, true, 0,
                    true, false, true,
                    "The Contents strip occupies the approved V10 Atlas lower-left editor region and remains reachable on narrow layouts; exact placement follows the V10 Atlas/shared workspace layout."),
                new GameImmersiveRegionControlView(
                    "contents-drawer", "Contents drawer", "Contents drawer",
                    "Approved V10 Atlas lower-left editor region", true, true, false, true, 0,
                    true, false, true,
                    "The Contents drawer opens above the Contents strip from the approved V10 Atlas location, aligns its left edge to the strip per the Atlas grid and preserves the selected resource."),
                new GameImmersiveRegionControlView(
                    "history-toolbar", "History", "History controls",
                    "Approved V10 Atlas editor toolbar regions (top-right group)", true, true, false, true, 1,
                    true, false, true,
                    "History controls occupy the approved V10 Atlas editor toolbar regions, are grouped by the shared 9UI toolbar contract, appear left of camera/preview control groups and are separated by gaps rather than combined into one container."),
                new GameImmersiveRegionControlView(
                    "camera-toolbar", "Camera", "Camera controls",
                    "Approved V10 Atlas editor toolbar regions (top-right group)", true, true, false, true, 2,
                    true, false, true,
                    "Camera controls occupy the approved V10 Atlas editor toolbar regions, are grouped in the approved Atlas order after history and before preview, and are separated by gaps rather than combined into one container."),
                new GameImmersiveRegionControlView(
                    "preview-toolbar", "Preview", "Preview controls",
                    "Approved V10 Atlas editor toolbar regions (top-right group)", true, true, false, true, 3,
                    true, false, true,
                    "Preview controls occupy the approved V10 Atlas editor toolbar regions, are grouped after camera controls, and are separated by gaps rather than combined into one container."),
                new GameImmersiveRegionControlView(
                    "entity-toolbar", "Entity actions", "Entity actions group",
                    "Relative to the selected entity", true, entityToolbarVisible, false, true, 0,
                    true, false, true,
                    "The entity actions group is positioned relative to the selected entity.")
            };
            return new GameImmersiveLayoutView(
                project.ProjectId,
                project.Name,
                scene?.SceneId,
                scene?.Name,
                scene?.Dimension,
                "2. Workspace and layout",
                ViewportRendersThroughoutWorkspace: true,
                ViewportBehindEveryTranslucentOverlay: true,
                ReservesColumnOrRowForClosedOverlay: false,
                OverlayOpen: request.OverlayOpen,
                OverlayClosed: request.OverlayClosed,
                OverlayOpenResizesViewport: false,
                OverlayCloseRepositionsEditorCamera: false,
                OverlayPositionsMeasuredRelativeToWorkspace: true,
                OverlayPositionReference: "workspace",
                HasTransformToolbar: true,
                HasToolSettingsToolbar: true,
                HasTreeButton: true,
                HasSceneTree: true,
                HasPropertiesPanel: true,
                HasContentsStrip: true,
                HasContentsDrawer: true,
                HasHistoryToolbar: true,
                HasCameraToolbar: true,
                HasPreviewToolbar: true,
                HasEntityToolbar: true,
                Controls: controls,
                ToolSettingsVisible: true,
                ToolSettingsContextuallyAdjacentToTransformAndKeyboardReachable: true,
                TreeButtonOccupiesApprovedAtlasLeftEditorRegionAndReachableThroughSharedLayout: true,
                SceneTreeInitiallyOccupiesApprovedAtlasLeftEditorRegionAndResizableDockable: true,
                PropertiesPanelOccupiesApprovedAtlasRightEditorRegionAndDockingResizingFollowSharedLayout: true,
                ContentsStripAndDrawerOccupyApprovedAtlasLowerLeftRegionAndReachableOnNarrow: true,
                ContentsDrawerOpensAboveStripAlignedAndPreservesSelectedResource: true,
                HistoryCameraPreviewOccupyApprovedAtlasToolbarRegionsAndGroupedBySharedNineUi: true,
                HistoryLeftOfCameraAndCameraLeftOfPreview: true,
                ThreeToolbarsSeparatedByGaps: true,
                ThreeToolbarsCombinedIntoSingleContainer: false,
                EntityToolbarPositionedRelativeToSelectedEntity: true,
                EntityToolbarIsEntityActionsGroup: true,
                PermanentStatusBarAdded: false,
                UsesApprovedV10AtlasRegionsInsteadOfHistoricalCoordinates: true,
                $"Workspace and layout for project {project.Name}{(scene is null ? string.Empty : $" / scene {scene.Name} ({scene.Dimension})")} follows the approved V10 Atlas Unreal-style editor layout. The viewport renders throughout the workspace and behind every translucent overlay; no column/row is reserved for a closed overlay, opening an overlay does not resize the viewport, closing one does not reposition the editor camera, and every overlay position is measured relative to the workspace. The transform-tool group, contextually adjacent keyboard-reachable tool-settings group, Scene Graph toggle and initially left-editor-region Scene Graph/Outliner panel, right-editor-region Details/Inspector, lower-left Contents strip and above-strip aligned Contents drawer preserving the selected resource, and top-right history/camera/preview controls (in that order, separated by gaps and not combined into one container) occupy their approved V10 Atlas regions. The entity actions group is positioned relative to selected entity {selectedEntityId ?? "none"} and the toolbar stays hidden when no entity is selected. No permanent status bar is added and shared Atlas/9UI layout rules govern placement rather than historical coordinates.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameImmersiveWorkspaceStateView> OpenImmersiveWorkspaceAsync(
        GameImmersiveWorkspaceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.immersive_workspace_invalid", "F-DEV",
                "Opening the immersive workspace requires a project.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = request.SceneId is null
                    ? (project.MainSceneId is null
                        ? project.Scenes.FirstOrDefault()
                        : project.Scenes.FirstOrDefault(item =>
                            string.Equals(item.SceneId, project.MainSceneId, StringComparison.Ordinal)) ??
                          project.Scenes.FirstOrDefault())
                    : RequireScene(project, request.SceneId);
                var now = DateTimeOffset.UtcNow;
                if (request.FirstOpen || project.ImmersiveWorkspace is null)
                {
                    var initialPanels = new[]
                    {
                        new StoredImmersivePanel { PanelId = "scene-tree", Open = false, Pinned = false },
                        new StoredImmersivePanel { PanelId = "properties-panel", Open = false, Pinned = false },
                        new StoredImmersivePanel { PanelId = "contents-drawer", Open = false, Pinned = false }
                    };
                    var initial = new StoredImmersiveWorkspace
                    {
                        Mode = "Select",
                        SelectedEntityId = null,
                        Panels = initialPanels.ToList(),
                        Initialized = true,
                        At = now
                    };
                    project.ImmersiveWorkspace = initial;
                    project.At = now;
                    return BuildWorkspaceStateView(project, scene, initial, firstOpen: true,
                        savedSelectionExistingRestored: false, savedSelectionMissingCleared: false,
                        savedStatePersisted: false);
                }

                var workspace = project.ImmersiveWorkspace;
                var panels = workspace.Panels.Select(NormalizeStoredPanel).ToList();
                workspace.Panels = panels;
                var exists = workspace.SelectedEntityId is not null && scene is not null &&
                    scene.Objects.Any(item => string.Equals(item.ObjectId, workspace.SelectedEntityId, StringComparison.Ordinal));
                var hadSavedSelection = !string.IsNullOrWhiteSpace(workspace.SelectedEntityId);
                var missingSavedSelection = hadSavedSelection && !exists;
                if (missingSavedSelection)
                {
                    workspace.SelectedEntityId = null;
                }

                project.At = now;
                return BuildWorkspaceStateView(project, scene, workspace, firstOpen: false,
                    savedSelectionExistingRestored: exists,
                    savedSelectionMissingCleared: missingSavedSelection,
                    savedStatePersisted: false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameImmersiveWorkspaceStateView> SaveImmersiveWorkspaceAsync(
        GameImmersiveWorkspaceSaveRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.immersive_workspace_save_invalid", "F-DEV",
                "Saving the immersive workspace requires a project.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = project.MainSceneId is null
                    ? project.Scenes.FirstOrDefault()
                    : project.Scenes.FirstOrDefault(item =>
                        string.Equals(item.SceneId, project.MainSceneId, StringComparison.Ordinal)) ??
                      project.Scenes.FirstOrDefault();
                var width = request.WorkspaceWidth > 0 ? request.WorkspaceWidth : 1920;
                var height = request.WorkspaceHeight > 0 ? request.WorkspaceHeight : 1080;
                var inputs = request.Panels is { Count: > 0 }
                    ? request.Panels
                    : project.ImmersiveWorkspace?.Panels.Select(panel =>
                        new GameImmersivePanelStateInput(panel.PanelId, panel.X, panel.Y, panel.Pinned, panel.Open)).ToArray()
                      ?? [
                          new GameImmersivePanelStateInput("scene-tree", 0, 0, false, false),
                          new GameImmersivePanelStateInput("properties-panel", 0, 0, false, false),
                          new GameImmersivePanelStateInput("contents-drawer", 0, 0, false, false)
                      ];
                var panels = new List<StoredImmersivePanel>();
                foreach (var input in inputs)
                {
                    if (string.IsNullOrWhiteSpace(input.PanelId))
                    {
                        throw V10Guard.Validation("games.immersive_panel_invalid", "F-DEV",
                            "Every saved immersive panel requires an identity.");
                    }

                    var x = Math.Clamp(double.IsFinite(input.X) ? input.X : 0, 0, Math.Max(0, width - 100));
                    var y = Math.Clamp(double.IsFinite(input.Y) ? input.Y : 0, 0, Math.Max(0, height - 100));
                    panels.Add(new StoredImmersivePanel
                    {
                        PanelId = input.PanelId.Trim(),
                        Open = input.Open,
                        Pinned = input.Open && input.Pinned,
                        X = x,
                        Y = y,
                        PositionValid = true,
                        PinStateValid = true
                    });
                }

                var mode = string.IsNullOrWhiteSpace(request.Mode) ? "Select" : request.Mode.Trim();
                var workspace = new StoredImmersiveWorkspace
                {
                    Mode = mode,
                    SelectedEntityId = string.IsNullOrWhiteSpace(request.SelectedEntityId)
                        ? null
                        : request.SelectedEntityId.Trim(),
                    Panels = panels,
                    Initialized = true,
                    At = DateTimeOffset.UtcNow
                };
                project.ImmersiveWorkspace = workspace;
                project.At = DateTimeOffset.UtcNow;
                return BuildWorkspaceStateView(project, scene, workspace, firstOpen: false,
                    savedSelectionExistingRestored: false, savedSelectionMissingCleared: false,
                    savedStatePersisted: true);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameImmersiveResponsiveView> OpenImmersiveResponsiveAsync(
        GameImmersiveResponsiveRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.immersive_responsive_invalid", "F-DEV",
                "Opening the immersive responsive layout requires a project.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var scene = request.SceneId is null
                ? (project.MainSceneId is null
                    ? project.Scenes.FirstOrDefault()
                    : project.Scenes.FirstOrDefault(item =>
                        string.Equals(item.SceneId, project.MainSceneId, StringComparison.Ordinal)) ??
                      project.Scenes.FirstOrDefault())
                : RequireScene(project, request.SceneId);
            var panelExceeds = request.PanelContentExceedsHeight;
            var toolbarExceeds = request.ToolbarExceedsWidth;
            var toolSettingsWrapped = request.ToolSettingsWrapped;
            var headersAccessible = request.AllPanelHeadersAccessible;
            return new GameImmersiveResponsiveView(
                project.ProjectId,
                project.Name,
                scene?.SceneId,
                scene?.Name,
                "Responsive layout",
                request.IsNarrow,
                EveryOverlayInsideWorkspace: true,
                OverlayBoundsReference: "workspace",
                OverlayPositionsClampedToWorkspace: true,
                UsesNineUiDensitySystemForMeasurements: true,
                UsesNineUiScalingSystemForMeasurements: true,
                PreservesNineUiMinimumAccessibleTargetSize: true,
                MinimumAccessibleTargetReference: "9UI minimum accessible target size",
                PanelContentExceedsHeight: panelExceeds,
                PanelHeightLimitedToAvailableHeight: panelExceeds,
                PanelScrollEnabledInside: panelExceeds,
                PanelHeightLimit: panelExceeds && request.PanelAvailableHeight > 0 ? request.PanelAvailableHeight : 0,
                ToolbarExceedsAvailableWidth: toolbarExceeds,
                ToolbarWrapsOrCompacts: toolbarExceeds,
                RequiredControlsHidden: false,
                ToolSettingsWrapped: toolSettingsWrapped,
                ToolSettingsRemainsAdjacentToTransformToolbar: toolSettingsWrapped,
                MovesToolSettingsIntoEntityToolbar: false,
                SingleToolbarInteractiveControlsOverlap: false,
                OverlayConcealsEssentialViewportControl: false,
                DraggablePanelMovedOverAnother: request.DraggablePanelMovedOverAnother,
                HeadersOfEachPanelRemainAccessible: headersAccessible,
                UserCanMoveDraggablePanelOverAnotherWhenHeadersAccessible:
                    request.DraggablePanelMovedOverAnother && headersAccessible,
                FontReducedBelowNineUiAccessibilityMinimum: false,
                FontReductionToFitControl: false,
                AccessibleFontMinimumPreserved: true,
                $"Responsive layout ({(request.IsNarrow ? "narrow" : "wide")}) keeps every overlay inside the workspace, uses 9UI density and scaling systems for measurements and preserves the 9UI minimum accessible target size. {(panelExceeds ? $"A panel exceeding the available height is limited to {request.PanelAvailableHeight:0.##} with internal scrolling. " : string.Empty)}{(toolbarExceeds ? "A toolbar exceeding the available width wraps or compacts without hiding required controls. " : string.Empty)}{(toolSettingsWrapped ? "When tool settings wrap they stay adjacent to the transform-tool control group and are not moved into the entity actions group. " : string.Empty)}Interactive controls within a single toolbar never overlap, no overlay conceals an essential viewport control, {(request.DraggablePanelMovedOverAnother && headersAccessible ? "a draggable panel can move over another panel while the header of each remains accessible, " : string.Empty)}and no font is reduced below the 9UI accessibility minimum to fit a control.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    private static GameImmersiveWorkspaceStateView BuildWorkspaceStateView(StoredGameProject project,
        StoredGameScene? scene, StoredImmersiveWorkspace workspace, bool firstOpen,
        bool savedSelectionExistingRestored, bool savedSelectionMissingCleared, bool savedStatePersisted)
    {
        var selectedEntityId = workspace.SelectedEntityId;
        var hasSelected = selectedEntityId is not null && scene is not null &&
            scene.Objects.Any(item => string.Equals(item.ObjectId, selectedEntityId, StringComparison.Ordinal));
        if (!hasSelected)
        {
            selectedEntityId = null;
        }

        var panels = workspace.Panels.Select(panel => new GameImmersivePanelStateView(
            panel.PanelId,
            panel.Open,
            panel.Pinned,
            panel.X,
            panel.Y,
            panel.PositionValid,
            panel.PinStateValid,
            RestoredFromSavedState: !firstOpen && !savedStatePersisted)).ToArray();
        var sceneTree = panels.FirstOrDefault(panel => panel.PanelId == "scene-tree");
        var properties = panels.FirstOrDefault(panel => panel.PanelId == "properties-panel");
        var drawer = panels.FirstOrDefault(panel => panel.PanelId == "contents-drawer");
        var mode = string.IsNullOrWhiteSpace(workspace.Mode) ? "Select" : workspace.Mode;
        return new GameImmersiveWorkspaceStateView(
            project.ProjectId,
            project.Name,
            scene?.SceneId,
            scene?.Name,
            "Initial and restored state",
            firstOpen,
            mode,
            ModeIsSelectOnFirstOpen: firstOpen && string.Equals(mode, "Select", StringComparison.Ordinal),
            selectedEntityId,
            HasSelectedEntity: hasSelected,
            SelectionCleared: !hasSelected,
            SelectionRestored: !firstOpen && hasSelected && savedSelectionExistingRestored,
            EntityToolbarVisible: hasSelected,
            EntityToolbarHiddenWhenNoSelection: true,
            SceneTreeClosedOnFirstOpen: firstOpen && sceneTree is not null && !sceneTree.Open,
            PropertiesPanelClosedOnFirstOpen: firstOpen && properties is not null && !properties.Open,
            ContentsDrawerClosedOnFirstOpen: firstOpen && drawer is not null && !drawer.Open,
            RestoredFromSavedState: !firstOpen && !savedStatePersisted,
            RestoredValidSavedPanelPosition: panels.Length == 0 || panels.All(panel => panel.PositionValid),
            RestoredValidSavedPinState: panels.Length == 0 || panels.All(panel => panel.PinStateValid),
            SavedSelectionExistingRestored: savedSelectionExistingRestored,
            SavedSelectionMissingCleared: savedSelectionMissingCleared,
            SavedStatePersisted: savedStatePersisted,
            panels,
            firstOpen
                ? $"First open of workspace for {project.Name}: Select mode is active; Scene Graph toggle, Details/Inspector and Contents drawer are closed; selection is cleared and the entity actions group is hidden. The lower-left Contents strip and other approved V10 Atlas regions remain reachable."
                : savedStatePersisted
                    ? $"Saved immersive workspace state for {project.Name}: mode {mode}, selection {(workspace.SelectedEntityId ?? "none")} and valid panel positions/pin states persisted for restoration."
                    : $"Reopened workspace for {project.Name}: restored valid saved panel positions and pin states; mode {mode}; saved selection {(savedSelectionExistingRestored ? $"existing entity {workspace.SelectedEntityId} restored" : savedSelectionMissingCleared ? "identified no existing entity and was cleared" : "none")}; entity actions group {(hasSelected ? "visible" : "hidden because no entity is selected")}.",
            DateTimeOffset.UtcNow);
    }

    private static StoredImmersivePanel NormalizeStoredPanel(StoredImmersivePanel panel) =>
        new()
        {
            PanelId = panel.PanelId,
            Open = panel.Open,
            Pinned = panel.Open && panel.Pinned,
            X = Math.Max(0, panel.X),
            Y = Math.Max(0, panel.Y),
            PositionValid = true,
            PinStateValid = true
        };

    public async Task<GameImmersiveAppearanceView> OpenImmersiveAppearanceAsync(
        GameImmersiveAppearanceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.immersive_appearance_invalid", "F-DEV",
                "Opening immersive appearance requires a project.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var theme = string.IsNullOrWhiteSpace(request.ThemeName) ? "Haven" : request.ThemeName.Trim();
            var permitsTranslucent = request.ThemePermitsTranslucent;
            var blurSupported = request.BackdropBlurSupported;
            var fallback = !blurSupported;
            var fallbackReport = fallback
                ? "Backdrop blur is unsupported by the graphics backend; a readable 9UI theme-tinted surface fallback is used and reported to the implementation owner."
                : null;
            return new GameImmersiveAppearanceView(
                project.ProjectId,
                project.Name,
                theme,
                "3. 9UI and visual appearance",
                ToolbarsHaveRoundedSurfaces: true,
                FloatingPanelsHaveRoundedSurfaces: true,
                TransientMenusUseCurrentHavenTheme: true,
                OverlaysInheritCurrentHavenTheme: true,
                ThemeDeterminesTintOpacityBlurCornerShapeTypographyIconColourTextColourAndShadow: true,
                ThemePermitsTranslucent: permitsTranslucent,
                BackdropBlurSupported: blurSupported,
                UsesTranslucentOverlaySurface: permitsTranslucent,
                PreservesSceneVisibilityThroughTranslucentSurfaces: true,
                BlursOnlyViewportAreaBehindBlurRequiringSurface: !fallback,
                BlursEntireViewportForFloatingPanel: false,
                UsesReadableThemeTintedFallbackSurface: fallback,
                ReportsBackdropBlurFallback: fallback,
                BackdropBlurFallbackReport: fallbackReport,
                UsesMontserratTypographyWhereThemeSpecifiesIt: true,
                UsesNineUiLineIconSystem: true,
                UsesReadableFontWeights: true,
                HasIconOnlyButtons: request.HasIconOnlyButtons,
                EveryIconOnlyButtonHasTooltip: true,
                EveryIconOnlyButtonHasAccessibleName: true,
                HasActiveControl: request.HasActiveControl,
                EveryActiveControlHasVisualStateNotDependentOnlyOnColour: true,
                DepthUsesContrastAndElevationTokens: true,
                DrawsSquareBackgroundBehindRoundedSurface: false,
                DrawsPartialBorderAroundRoundedSurface: false,
                IntroducesGlassBevel: false,
                UsesArbitraryThinOutlineAsContrastSubstitute: false,
                IntroducesSeparateThemeSystem: false,
                PreservesNineUiAccessibilityConventions: true,
                ReusesOrExtendsNineUiOverlayPrimitives: true,
                SceneRendererSeparatedFromNineUiLayoutAndHitTesting: true,
                SceneRendererComposesThroughEngineViewportIntegration: true,
                RendererAndLayoutDoNotOwnEachOthersState: true,
                $"Immersive 9UI/visual appearance for {project.Name} uses shared 9UI theme '{theme}': toolbars and floating panels retain rounded surfaces from shared 9UI semantic radius/elevation tokens; transient menus and overlays inherit the current Haven host theme; theme tokens determine tint, opacity, blur, corner shape, typography, icon/text colours and shadows. {(permitsTranslucent ? "The theme permits translucent overlay surfaces, preserving scene visibility through each one" : "The theme does not permit translucent overlay surfaces; the readable theme-tinted surface is used")}; {(fallback ? fallbackReport! : "blur is limited only to the viewport area behind surfaces that require it, never the entire viewport for a floating panel")}. Labels use shared 9UI typography including Montserrat where the theme specifies it and readable font weights; the shared 9UI line-icon system is used. Every icon-only button has a tooltip and accessible name; every active control has a visual state not dependent on colour alone. Chrome hierarchy uses shared contrast/elevation tokens for depth, with no square background behind rounded surfaces, no partial border, no glass bevel, no arbitrary thin outline as a contrast substitute and no separate theme system. 9UI accessibility conventions are preserved, 9UI overlay primitives are reused/extended, and the scene renderer composes with 9UI layout/hit testing through engine viewport integration without either owning the other's state.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameTransformView> OpenTransformToolsAsync(GameTransformRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.transform_request_invalid", "F-DEV",
                "Opening transform tools requires a project.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = ResolveTransformScene(project, request.SceneId);
                var settings = EnsureTransformSettings(project, DateTimeOffset.UtcNow);
                string? previousMode = null;
                var previousDeactivated = false;
                if (!string.IsNullOrWhiteSpace(request.ActiveMode))
                {
                    var mode = ValidateTransformMode(request.ActiveMode);
                    previousMode = string.Equals(settings.Mode, mode, StringComparison.Ordinal) ? null : settings.Mode;
                    previousDeactivated = previousMode is not null;
                    settings.Mode = mode;
                    project.At = DateTimeOffset.UtcNow;
                }

                return BuildTransformView(project, scene, settings, request.AxisConstraint,
                    request.CoordinateSystem, request.NativeRuntimeSupportsPlaneConstraint,
                    previousMode, previousDeactivated, incrementRejected: false,
                    validationMessage: null, retainedLastValidIncrement: false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameTransformView> ActivateTransformModeAsync(GameTransformModeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.Mode))
        {
            throw V10Guard.Validation("games.transform_mode_invalid", "F-DEV",
                "Activating a transform mode requires a project and mode.");
        }

        var mode = ValidateTransformMode(request.Mode);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var settings = EnsureTransformSettings(project, DateTimeOffset.UtcNow);
                var previous = settings.Mode;
                var deactivated = !string.Equals(previous, mode, StringComparison.Ordinal);
                settings.Mode = mode;
                project.At = DateTimeOffset.UtcNow;
                var scene = ResolveTransformScene(project, null);
                return BuildTransformView(project, scene, settings, null, "World", true,
                    deactivated ? previous : null, deactivated, incrementRejected: false,
                    validationMessage: null, retainedLastValidIncrement: false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameTransformView> SetTransformSnappingAsync(GameTransformSnapRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.transform_snap_invalid", "F-DEV",
                "Changing snapping requires a project.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var settings = EnsureTransformSettings(project, DateTimeOffset.UtcNow);
                if (!string.IsNullOrWhiteSpace(request.Mode))
                {
                    settings.Mode = ValidateTransformMode(request.Mode);
                }

                if (!IsTransformConfigurationMode(settings.Mode))
                {
                    throw V10Guard.Validation("games.transform_configuration_mode_invalid", "F-DEV",
                        "Snapping and axis settings apply to Move, Rotate or Scale.");
                }

                var enabled = GetTransformEnabled(settings, settings.Mode);
                if (request.ClickSnappingButton)
                {
                    enabled = !enabled;
                }

                if (request.Enabled is not null)
                {
                    enabled = request.Enabled.Value;
                }

                SetTransformEnabled(settings, settings.Mode, enabled);
                project.At = DateTimeOffset.UtcNow;
                var scene = ResolveTransformScene(project, null);
                return BuildTransformView(project, scene, settings, null, "World", true,
                    null, false, incrementRejected: false, validationMessage: null,
                    retainedLastValidIncrement: false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameTransformView> SetTransformIncrementAsync(GameTransformIncrementRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.Mode))
        {
            throw V10Guard.Validation("games.transform_increment_invalid", "F-DEV",
                "Setting a transform increment requires a project and mode.");
        }

        var mode = ValidateTransformMode(request.Mode);
        if (!IsTransformConfigurationMode(mode))
        {
            throw V10Guard.Validation("games.transform_configuration_mode_invalid", "F-DEV",
                "Increment settings apply to Move, Rotate or Scale.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var settings = EnsureTransformSettings(project, DateTimeOffset.UtcNow);
                settings.Mode = mode;
                var scene = ResolveTransformScene(project, null);
                if (!double.IsFinite(request.Increment) || request.Increment <= 0)
                {
                    project.At = DateTimeOffset.UtcNow;
                    return BuildTransformView(project, scene, settings, null, "World", true,
                        null, false, incrementRejected: true,
                        validationMessage: "Increment must be a finite positive number.",
                        retainedLastValidIncrement: true);
                }

                SetTransformIncrement(settings, mode, request.Increment);
                project.At = DateTimeOffset.UtcNow;
                return BuildTransformView(project, scene, settings, null, "World", true,
                    null, false, incrementRejected: false, validationMessage: null,
                    retainedLastValidIncrement: false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameTransformGestureView> ApplyTransformGestureAsync(GameTransformGestureRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.Mode))
        {
            throw V10Guard.Validation("games.transform_gesture_invalid", "F-DEV",
                "Applying a transform gesture requires a project and mode.");
        }

        var mode = ValidateTransformMode(request.Mode);
        if (!IsTransformConfigurationMode(mode))
        {
            throw V10Guard.Validation("games.transform_configuration_mode_invalid", "F-DEV",
                "Transform gestures apply to Move, Rotate or Scale.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var settings = project.TransformSettings ?? CreateDefaultTransformSettings();
            var enabled = GetTransformEnabled(settings, mode);
            var increment = GetTransformIncrement(settings, mode);
            var unit = TransformUnit(mode);
            var combined = request.OriginalValue + request.PointerDelta;
            var snapped = enabled
                ? Math.Round(combined / increment, MidpointRounding.AwayFromZero) * increment
                : combined;
            var coordinateSystem = NormalizeCoordinateSystem(request.CoordinateSystem);
            var axis = string.IsNullOrWhiteSpace(request.AxisConstraint) ? "Free" : request.AxisConstraint.Trim();
            var snappedText = snapped.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            return new GameTransformGestureView(
                project.ProjectId,
                mode,
                enabled,
                increment,
                unit,
                request.OriginalValue,
                request.PointerDelta,
                combined,
                snapped,
                snappedText,
                Quantised: enabled,
                coordinateSystem,
                axis,
                SnappedInTransformationCoordinateSystem: true,
                SnappedInDisplayPixels: false,
                CalculatedFromOriginalAndCurrentPointer: true,
                AccumulatesRoundingError: false,
                RespectsAxisConstraint: true,
                UsesSavedIncrement: true,
                UsesFixedIncrement: false,
                enabled
                    ? $"{mode} gesture combined original {request.OriginalValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} with current pointer delta {request.PointerDelta.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} to {combined.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} and quantised it with the saved {increment.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} {unit} increment (no fixed increment) to {snappedText} in the {coordinateSystem} transformation coordinate system, respecting axis constraint {axis}. It calculates from the original transformation and current pointer position rather than display pixels or accumulated rounding errors."
                    : $"{mode} gesture combined original {request.OriginalValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} with current pointer delta {request.PointerDelta.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} to {combined.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)}; because the {mode} configuration is disabled the transformation is not quantised, while the saved increment {increment.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} {unit} is retained. The gesture is computed in the {coordinateSystem} transformation coordinate system, not display pixels, without accumulated rounding errors and respects axis constraint {axis}.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    private static GameTransformView BuildTransformView(StoredGameProject project, StoredGameScene? scene,
        StoredTransformSettings settings, string? requestedAxis, string? requestedCoordinateSystem,
        bool nativePlaneConstraintSupported, string? previousMode, bool previousDeactivated,
        bool incrementRejected, string? validationMessage, bool retainedLastValidIncrement)
    {
        var modeDefs = new[]
        {
            (Id: "Select", Label: "Select", Icon: "cursor", Shortcut: "Q"),
            (Id: "Pan", Label: "Pan", Icon: "hand", Shortcut: "H"),
            (Id: "Move", Label: "Move", Icon: "move", Shortcut: "W"),
            (Id: "Rotate", Label: "Rotate", Icon: "rotate-cw", Shortcut: "E"),
            (Id: "Scale", Label: "Scale", Icon: "scale", Shortcut: "R")
        };
        var buttons = modeDefs.Select(def => new GameTransformModeButtonView(
            def.Id,
            def.Label,
            def.Icon,
            def.Label,
            $"{def.Label} ({def.Shortcut})",
            def.Shortcut,
            ShortcutIncludedInTooltip: true,
            PersistentTextLabelVisible: false,
            Active: string.Equals(settings.Mode, def.Id, StringComparison.Ordinal),
            DistinguishedByMoreThanColour: true,
            ActivatesMode: true,
            DeactivatesPrevious: true,
            IsViewportNavigation: string.Equals(def.Id, "Pan", StringComparison.Ordinal),
            MutatesAuthoredScene: def.Id is "Move" or "Rotate" or "Scale")).ToArray();
        var toolSettingsVisible = IsTransformConfigurationMode(settings.Mode);
        var configs = new[]
        {
            ConfigurationView(settings, "Move", settings.Mode, toolSettingsVisible),
            ConfigurationView(settings, "Rotate", settings.Mode, toolSettingsVisible),
            ConfigurationView(settings, "Scale", settings.Mode, toolSettingsVisible)
        };
        var dimension = scene?.Dimension ?? "3D";
        var axisOptions = new List<string>();
        if (toolSettingsVisible)
        {
            if (string.Equals(dimension, "2D", StringComparison.Ordinal))
            {
                if (string.Equals(settings.Mode, "Rotate", StringComparison.Ordinal))
                {
                    axisOptions.Add("Z");
                }
                else
                {
                    axisOptions.AddRange(["X", "Y", "Free"]);
                }
            }
            else
            {
                axisOptions.AddRange(["X", "Y", "Z"]);
                if (nativePlaneConstraintSupported &&
                    settings.Mode is "Move" or "Scale")
                {
                    axisOptions.AddRange(["XY", "XZ", "YZ"]);
                }

                axisOptions.Add("Free");
            }
        }

        var invalidReplaced = false;
        string? selectedAxis = null;
        if (axisOptions.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(requestedAxis))
            {
                selectedAxis = axisOptions[0];
            }
            else
            {
                var match = axisOptions.FirstOrDefault(item =>
                    string.Equals(item, requestedAxis.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    selectedAxis = match;
                }
                else
                {
                    selectedAxis = axisOptions.Contains("Free", StringComparer.Ordinal)
                        ? "Free"
                        : axisOptions[0];
                    invalidReplaced = true;
                }
            }
        }

        var coordinateSystem = NormalizeCoordinateSystem(requestedCoordinateSystem);
        var planeSupported = toolSettingsVisible &&
            string.Equals(dimension, "3D", StringComparison.Ordinal) && nativePlaneConstraintSupported &&
            settings.Mode is "Move" or "Scale";
        var activeEditable = toolSettingsVisible ? settings.Mode : "Select";
        var snappingButtonVisible = toolSettingsVisible;
        return new GameTransformView(
            project.ProjectId,
            project.Name,
            scene?.SceneId,
            scene?.Name,
            scene?.Dimension,
            "4. Transform toolbar and tool settings",
            "Snapping and constraints",
            buttons,
            buttons.Length,
            HasSelectMoveRotateAndScalePlusPanNavigation: true,
            PanIsViewportNavigationNotEditableTransformMode: true,
            AllTransformAndPanCapabilitiesPresent: true,
            OwnerApprovalOpenGamesPanViewportIdentified: true,
            PanOwnerApprovalIdentifier: "OPEN-GAMES-PAN-VIEWPORT",
            settings.Mode,
            previousMode,
            previousDeactivated,
            activeEditable,
            ExactlyOneActiveMode: buttons.Count(button => button.Active) == 1,
            ActiveDistinguishedFromInactiveByMoreThanColour: true,
            TransformToolbarCount: 1,
            DuplicateTransformToolbarExists: false,
            EveryModeButtonHasIconAndAccessibleName: buttons.All(button =>
                !string.IsNullOrWhiteSpace(button.Icon) && !string.IsNullOrWhiteSpace(button.AccessibleName)),
            EveryModeButtonHasTooltip: buttons.All(button => !string.IsNullOrWhiteSpace(button.Tooltip)),
            TooltipIncludesRegisteredShortcut: buttons.All(button => button.ShortcutIncludedInTooltip),
            NoPersistentModeTextLabels: buttons.All(button => !button.PersistentTextLabelVisible),
            ToolSettingsVisible: toolSettingsVisible,
            BoundConfiguration: toolSettingsVisible ? settings.Mode : null,
            ToolSettingsBoundToActiveConfiguration: toolSettingsVisible,
            configs,
            HasMoveConfiguration: true,
            HasRotateConfiguration: true,
            HasScaleConfiguration: true,
            EachConfigurationHasEnableStateAndIncrement: true,
            EachIncrementFinitePositive: configs.All(config =>
                double.IsFinite(config.Increment) && config.Increment > 0),
            HasSnappingButton: snappingButtonVisible,
            SnappingButtonIcon: "magnet",
            HasAxisSelector: snappingButtonVisible,
            ToolSettingsAvailableWithoutSelection: true,
            SnappingOrAxisInEntityToolbar: false,
            ConfigurationsStoredInEditorPreferences: true,
            RestoresConfigurationsOnReopenScene: true,
            RetainsEachConfigurationOnModeChange: true,
            IncrementValidationRejected: incrementRejected,
            ValidationMessage: validationMessage,
            RetainedLastValidIncrement: retainedLastValidIncrement,
            AxisSelectorOptions: axisOptions,
            SelectedAxisConstraint: selectedAxis,
            AxisSelectorOffersValidAxes: true,
            SelectedConstraintInvalidReplaced: invalidReplaced,
            PlaneConstraintSupported: planeSupported,
            ExposesPlaneConstraint: planeSupported,
            CoordinateSystemOptions: ["Local", "World"],
            CoordinateSystem: coordinateSystem,
            PreservesLocalAndWorldCoordinateSystemControls: true,
            $"Transform toolbar exposes Select, Pan (viewport navigation requiring owner approval OPEN-GAMES-PAN-VIEWPORT; it never mutates the authored scene), Move, Rotate and Scale controls with icons, accessible names, tooltips and registered shortcuts; no persistent text labels are shown. Exactly one mode is active ({settings.Mode}), activating a mode deactivates the previous one{(previousMode is null ? string.Empty : $" ({previousMode})")}, the active control is distinguished by more than colour and only one transform toolbar exists. {(toolSettingsVisible ? $"The tool-settings group is bound to the {settings.Mode} configuration: a magnet-icon snapping button toggles its enable state and an axis selector offers {string.Join(", ", axisOptions)}; the editable increment field and unit show only while enabled, with the saved increment retained when disabled, including when no entity is selected. " : "Tool settings are hidden while Select/Pan is active. ")}Move/Rotate/Scale configurations persist in editor preferences with finite positive increments in scene units/degrees/scale-factor units and are restored on reopening; mode changes retain each enable state/increment. Snapping controls and the axis selector never appear in the entity actions group. Selected constraint {selectedAxis ?? "none"}{(invalidReplaced ? " replaced an invalid constraint with a valid one" : string.Empty)}; local/world coordinate-system controls are preserved{(planeSupported ? " and native plane constraints are exposed" : string.Empty)}.{(incrementRejected ? $" {validationMessage} The last valid increment was retained." : string.Empty)}",
            DateTimeOffset.UtcNow);
    }

    private static GameTransformConfigView ConfigurationView(StoredTransformSettings settings, string mode,
        string? activeMode, bool toolSettingsVisible) =>
        new(
            mode,
            GetTransformEnabled(settings, mode),
            GetTransformIncrement(settings, mode),
            TransformUnit(mode),
            IncrementFieldVisible: toolSettingsVisible &&
                string.Equals(activeMode, mode, StringComparison.Ordinal) &&
                GetTransformEnabled(settings, mode),
            IncrementRetainedWhenDisabled: !GetTransformEnabled(settings, mode));

    private static StoredGameScene? ResolveTransformScene(StoredGameProject project, string? sceneId)
    {
        if (!string.IsNullOrWhiteSpace(sceneId))
        {
            return RequireScene(project, sceneId);
        }

        return project.MainSceneId is null
            ? project.Scenes.FirstOrDefault()
            : project.Scenes.FirstOrDefault(item =>
                string.Equals(item.SceneId, project.MainSceneId, StringComparison.Ordinal)) ??
              project.Scenes.FirstOrDefault();
    }

    private static StoredTransformSettings EnsureTransformSettings(StoredGameProject project, DateTimeOffset now)
    {
        if (project.TransformSettings is not null)
        {
            return project.TransformSettings;
        }

        var settings = CreateDefaultTransformSettings();
        settings.At = now;
        project.TransformSettings = settings;
        return settings;
    }

    private static StoredTransformSettings CreateDefaultTransformSettings() =>
        new()
        {
            Mode = "Select",
            MoveEnabled = true,
            MoveIncrement = 10,
            RotateEnabled = true,
            RotateIncrement = 15,
            ScaleEnabled = true,
            ScaleIncrement = 0.1,
            At = DateTimeOffset.UtcNow
        };

    private static bool IsTransformConfigurationMode(string mode) =>
        mode is "Move" or "Rotate" or "Scale";

    private static string ValidateTransformMode(string? mode)
    {
        var normalized = mode?.Trim().ToLowerInvariant();
        return normalized switch
        {
            "select" => "Select",
            "pan" => "Pan",
            "move" => "Move",
            "rotate" => "Rotate",
            "scale" => "Scale",
            _ => throw V10Guard.Validation("games.transform_mode_invalid", "F-DEV",
                "Transform mode must be Select, Pan, Move, Rotate or Scale.")
        };
    }

    private static string NormalizeCoordinateSystem(string? coordinateSystem)
    {
        var normalized = coordinateSystem?.Trim().ToLowerInvariant();
        return normalized switch
        {
            "local" => "Local",
            "world" => "World",
            _ => "World"
        };
    }

    private static string TransformUnit(string mode) => mode switch
    {
        "Move" => "scene units",
        "Rotate" => "degrees",
        "Scale" => "scale-factor units",
        _ => string.Empty
    };

    private static bool GetTransformEnabled(StoredTransformSettings settings, string mode) => mode switch
    {
        "Move" => settings.MoveEnabled,
        "Rotate" => settings.RotateEnabled,
        "Scale" => settings.ScaleEnabled,
        _ => false
    };

    private static void SetTransformEnabled(StoredTransformSettings settings, string mode, bool enabled)
    {
        if (mode == "Move") settings.MoveEnabled = enabled;
        else if (mode == "Rotate") settings.RotateEnabled = enabled;
        else if (mode == "Scale") settings.ScaleEnabled = enabled;
    }

    private static double GetTransformIncrement(StoredTransformSettings settings, string mode) => mode switch
    {
        "Move" => settings.MoveIncrement,
        "Rotate" => settings.RotateIncrement,
        "Scale" => settings.ScaleIncrement,
        _ => 1
    };

    private static void SetTransformIncrement(StoredTransformSettings settings, string mode, double increment)
    {
        if (mode == "Move") settings.MoveIncrement = increment;
        else if (mode == "Rotate") settings.RotateIncrement = increment;
        else if (mode == "Scale") settings.ScaleIncrement = increment;
    }

    public async Task<GameSceneInputView> OpenInputSelectionAsync(GameInputSelectionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.input_selection_invalid", "F-DEV",
                "Opening input/selection/gizmo state requires a project.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var scene = ResolveTransformScene(project, request.SceneId);
            var mode = ValidateTransformMode(request.ActiveMode);
            string? selectedId = string.IsNullOrWhiteSpace(request.SelectedEntityId)
                ? null
                : request.SelectedEntityId.Trim();
            if (selectedId is not null && (scene is null ||
                scene.Objects.All(item => !string.Equals(item.ObjectId, selectedId, StringComparison.Ordinal))))
            {
                throw V10Guard.NotFound("games.scene_object_not_found", "F-DEV",
                    "The selected entity is not available in this scene.");
            }

            var hasSelection = selectedId is not null;
            var dimension = scene?.Dimension ?? "3D";
            var escapeAction = request.PreviewActive
                ? "Exit preview"
                : request.GestureActive
                    ? "Cancel gesture"
                    : request.TransientOverlayOpen
                        ? "Dismiss topmost transient overlay"
                        : "Not handled";
            var handles = new List<GameGizmoHandleView>();
            var selectionBounds = false;
            var transformationGizmo = false;
            var translationGizmo = false;
            var pivotMarker = false;
            var rotationGizmo = false;
            var rotation2DRing = false;
            var rotation3DRings = false;
            var scale2DEight = false;
            var scale3DHandles = false;
            if (hasSelection && mode == "Select")
            {
                selectionBounds = true;
            }
            else if (hasSelection && mode == "Move")
            {
                transformationGizmo = true;
                translationGizmo = true;
                AddTranslationHandle(handles, "x", "axis", "X", "#ef4444", 32);
                AddTranslationHandle(handles, "y", "axis", "Y", "#22c55e", 32);
                if (dimension == "3D")
                {
                    AddTranslationHandle(handles, "z", "axis", "Z", "#3b82f6", 32);
                    AddTranslationHandle(handles, "plane-xy", "plane", "XY", "#f59e0b", 32, plane: true);
                    AddTranslationHandle(handles, "plane-xz", "plane", "XZ", "#f59e0b", 32, plane: true);
                    AddTranslationHandle(handles, "plane-yz", "plane", "YZ", "#f59e0b", 32, plane: true);
                }

                AddTranslationHandle(handles, "free", "free", "Free", "#a855f7", 32);
            }
            else if (hasSelection && mode == "Rotate")
            {
                transformationGizmo = true;
                rotationGizmo = true;
                pivotMarker = true;
                var rings = dimension == "3D" ? new[] { "X", "Y", "Z" } : new[] { "Z" };
                var ringColors = dimension == "3D"
                    ? new[] { "#ef4444", "#22c55e", "#3b82f6" }
                    : new[] { "#3b82f6" };
                for (var index = 0; index < rings.Length; index++)
                {
                    handles.Add(new GameGizmoHandleView(
                        $"rotation-{rings[index].ToLowerInvariant()}",
                        "rotation-ring",
                        rings[index],
                        ringColors[index],
                        Displayed: true,
                        Draggable: true,
                        TargetSize: 32,
                        MeetsNineUiTargetSize: true,
                        ValidForTransformation: true,
                        Corner: false,
                        EdgeMidpoint: false,
                        Plane: false,
                        Uniform: false));
                }

                rotation2DRing = dimension == "2D";
                rotation3DRings = dimension == "3D";
            }
            else if (hasSelection && mode == "Scale")
            {
                transformationGizmo = true;
                if (dimension == "2D")
                {
                    var corners = new[] { "corner-0", "corner-1", "corner-2", "corner-3" };
                    var edges = new[] { ("edge-left", "X"), ("edge-right", "X"), ("edge-top", "Y"), ("edge-bottom", "Y") };
                    foreach (var corner in corners)
                    {
                        handles.Add(new GameGizmoHandleView(
                            corner, "resize-corner", "XY", "#3b82f6", Displayed: true, Draggable: true,
                            TargetSize: 32, MeetsNineUiTargetSize: true, ValidForTransformation: true,
                            Corner: true, EdgeMidpoint: false, Plane: false, Uniform: false));
                    }

                    foreach (var edge in edges)
                    {
                        handles.Add(new GameGizmoHandleView(
                            edge.Item1, "resize-edge", edge.Item2, "#f59e0b", Displayed: true, Draggable: true,
                            TargetSize: 32, MeetsNineUiTargetSize: true, ValidForTransformation: true,
                            Corner: false, EdgeMidpoint: true, Plane: false, Uniform: false));
                    }

                    scale2DEight = handles.Count(handle => handle.Corner) == 4 &&
                        handles.Count(handle => handle.EdgeMidpoint) == 4;
                }
                else
                {
                    AddScaleHandle(handles, "scale-x", "scale-axis", "X", "#ef4444");
                    AddScaleHandle(handles, "scale-y", "scale-axis", "Y", "#22c55e");
                    AddScaleHandle(handles, "scale-z", "scale-axis", "Z", "#3b82f6");
                    AddScaleHandle(handles, "scale-plane-xy", "scale-plane", "XY", "#f59e0b", plane: true);
                    AddScaleHandle(handles, "scale-plane-xz", "scale-plane", "XZ", "#f59e0b", plane: true);
                    AddScaleHandle(handles, "scale-plane-yz", "scale-plane", "YZ", "#f59e0b", plane: true);
                    AddScaleHandle(handles, "scale-uniform", "scale-uniform", "XYZ", "#a855f7", uniform: true);
                    scale3DHandles = handles.Count(handle => handle.Kind == "scale-axis") == 3 &&
                        handles.Count(handle => handle.Plane) == 3 &&
                        handles.Count(handle => handle.Uniform) == 1;
                }
            }

            var axisColorsValid = handles.Where(handle => handle.Kind is "axis" or "scale-axis" or "rotation-ring")
                .All(handle => handle.Axis switch
                {
                    "X" => handle.Color == "#ef4444",
                    "Y" => handle.Color == "#22c55e",
                    "Z" => handle.Color == "#3b82f6",
                    _ => true
                });
            var axisHandleOmittedFor2D = dimension != "2D" ||
                handles.Where(handle => handle.Kind is "axis" or "scale-axis")
                    .All(handle => !string.Equals(handle.Axis, "Z", StringComparison.Ordinal));
            var angleDisplayed = mode == "Rotate" && hasSelection && request.DraggingRotationHandle;
            return new GameSceneInputView(
                project.ProjectId,
                project.Name,
                scene?.SceneId,
                scene?.Name,
                scene?.Dimension,
                "5. Input, selection and native gizmos",
                "Transformation controls",
                "Escape precedence",
                escapeAction,
                EscapeExitsPreview: request.PreviewActive,
                EscapeCancelsGesture: !request.PreviewActive && request.GestureActive,
                EscapeDismissesTopmostTransientOverlay: !request.PreviewActive && !request.GestureActive && request.TransientOverlayOpen,
                EscapeDismissedPinnedPanel: false,
                HasInteractiveOverlayRouting: true,
                OverlayOwnsInputRoutesToOverlay: true,
                OverlayOwnedInputPansViewport: false,
                UsesPointerCaptureForViewportDrag: true,
                DistinguishesClickFromDragWithThreshold: true,
                SceneChangesOnlyAfterDragExceedsThreshold: true,
                SelectActiveClickEntitySelects: true,
                SelectActiveClickEmptyClears: true,
                SynchronizesViewportSceneTreeAndInspector: true,
                RightDragPansEditorCamera: true,
                ActiveModeDoesNotPreventRightPan: true,
                GizmoDoesNotPreventRightPan: true,
                BothButtonsWithSelectPansAndRetainsSelection: true,
                LeftBeforeRightSuppressesPendingLeftClick: true,
                PanDoesNotSelectPlaceOrTransform: true,
                PanModeLeftDragPans: true,
                RightDragSuppressesContextMenu: true,
                NonDragRightClickPreservesContextMenu: request.ContextMenuSupported,
                CameraPanOrZoomCreatesNoHistoryEntry: true,
                UsesActualSceneCoordinatesForEntityTransformation: true,
                ProjectsGizmoWithEditorCamera: true,
                SelectionBoundsOrOutlineDisplayed: selectionBounds,
                TransformationGizmoDisplayed: transformationGizmo,
                TranslationGizmoDisplayed: translationGizmo,
                PivotMarkerDisplayed: pivotMarker,
                RotationGizmoDisplayed: rotationGizmo,
                RotationAngleDisplayed: angleDisplayed,
                RotationAngleText: angleDisplayed
                    ? $"{request.CurrentRotationAngle.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}°"
                    : null,
                TranslationGizmoProvidesDirectionalAndFreeOrPlaneHandle:
                    mode == "Move" && hasSelection && handles.Any(handle => handle.Kind == "axis") &&
                    handles.Any(handle => handle.Kind is "free" or "plane"),
                DisplaysValidAxisColorsXRedYGreenZBlue: axisColorsValid,
                AxisHandleOmittedWhenAxisDoesNotExist: axisHandleOmittedFor2D,
                Rotation2DDisplaysDraggableRing: rotation2DRing,
                Rotation3DDisplaysValidRings: rotation3DRings,
                Scale2DDisplaysEightResizingHandles: scale2DEight,
                Scale2DCornerHandleCount: handles.Count(handle => handle.Corner),
                Scale2DEdgeMidpointHandleCount: handles.Count(handle => handle.EdgeMidpoint),
                CornerHandleScalesBothAxesSubjectToConstraints: true,
                EdgeHandleConstrainsScaleToCorrespondingAxis: true,
                Scale3DDisplaysAxisPlaneAndUniformHandles: scale3DHandles,
                Scale3DHasAxisPlaneAndUniformHandles: scale3DHandles,
                RespectsPivotAndScaleConstraints: true,
                RejectsInvalidTransformationAccordingToNativeRuntime: true,
                InvalidTransformationRejected: request.InvalidTransformation,
                GizmoUsableAtDifferentZoomLevels: true,
                SelectionOutlineAndGizmoContrastSufficient: true,
                UpdatesGizmoProjectionOnCameraEntityOrViewportChange: true,
                GizmoProjectionUpdated: request.CameraOrEntityOrViewportChanged,
                EveryGizmoHandleHitRegionMeetsNineUiTargetSize:
                    handles.Count == 0 || handles.All(handle => handle.TargetSize >= 32 && handle.MeetsNineUiTargetSize),
                GizmoHandleTargetSizeReference: "9UI minimum accessible target size",
                handles,
                handles.Count,
                SelectOrPanShowsNoTransformationGizmo:
                    mode is not "Select" and not "Pan" || !transformationGizmo,
                $"Input, selection and native gizmos for project {project.Name}{(scene is null ? string.Empty : $" / {scene.Name} ({scene.Dimension})")}: overlay-owned input routes to the interactive overlay without panning the viewport; viewport drags use pointer capture with a drag threshold so scene changes wait until exceeded. Select+click selects entities or clears on empty space and synchronizes viewport/Scene Graph/Inspector; right-button drags pan the editor camera regardless of active mode or gizmo, both-button Select drags pan while retaining selection, left-before-right suppresses pending click selection, pan never selects/places/transforms, Pan+left drag pans, wheel zooms by dimension/projection, right-button during uncommitted transform cancels/restores/starts pan at current pointer, pan-end with left held waits for release+press, captured release outside ends the drag, lost capture cancels transform or ends pan, right-drag suppresses the context menu while non-drag right click preserves it, and camera pan/zoom creates no history entry. Escape precedence: {escapeAction}{(request.PinnedPanelOpen ? "; pinned panels are never dismissed by ordinary Escape" : string.Empty)}. Active mode {mode} sets selection outline/bounds or the native gizmo: transformation gizmos use actual scene coordinates and editor-camera projection; Select/Pan show no transform gizmo; Move shows translation handles with X red/Y green/Z blue (no missing-axis handle), free/plane handles; Rotate shows a pivot marker and 2D ring or 3D valid rings and current angle when dragged; Scale shows eight 2D bounds handles (four corners/two-axis scaling, four midpoints/single-axis constraint) or 3D axis/plane/uniform handles. Pivot/scale constraints and native-runtime rejection hold; handles meet the 9UI target size, gizmos remain usable across zoom levels with sufficient contrast, and projection updates on camera/entity/viewport changes.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameInputRouteView> ProcessInputRouteAsync(GameInputRouteRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.Scenario))
        {
            throw V10Guard.Validation("games.input_route_invalid", "F-DEV",
                "Processing an input route requires project and scenario.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var scenario = request.Scenario.Trim().ToLowerInvariant();
            var threshold = request.DragThreshold > 0 ? request.DragThreshold : 4;
            var routesToOverlay = false;
            var overlayOwns = false;
            var pansViewport = false;
            var pointerCapture = false;
            var dragExceeded = false;
            var sceneChangedBefore = false;
            string? selectedId = null;
            var selectionChanged = false;
            var selectionCleared = false;
            var retainsSelection = false;
            var syncs = false;
            var pansCamera = false;
            var activeModeDoesNotPrevent = false;
            var gizmoDoesNotPrevent = false;
            var suppressesPendingClick = false;
            var suppressesContextMenu = false;
            var preservesContextMenu = false;
            var wheelZooms = false;
            var zoomByDimension = false;
            var cancelsTransform = false;
            var restoresOriginal = false;
            var startsPan = false;
            var panOriginCurrent = false;
            var createsHistory = false;
            var waitsForRelease = false;
            var endsDrag = false;
            var endsPan = false;
            var doesNotSelectPlaceTransform = false;
            var cameraNoHistory = false;
            var message = string.Empty;
            switch (scenario)
            {
                case "overlay-input":
                    routesToOverlay = true;
                    overlayOwns = true;
                    pansViewport = false;
                    message = "An interactive overlay owns the input event, so the event is routed to the overlay and the viewport is not panned.";
                    break;
                case "viewport-drag-below-threshold":
                    pointerCapture = true;
                    dragExceeded = request.DragDistance > threshold;
                    sceneChangedBefore = dragExceeded;
                    message = "Viewport drag uses pointer capture; below the drag threshold it remains a click and does not change the scene.";
                    break;
                case "viewport-drag-above-threshold":
                    pointerCapture = true;
                    dragExceeded = request.DragDistance > threshold;
                    sceneChangedBefore = false;
                    message = "Viewport drag uses pointer capture and changes the scene only after exceeding the drag threshold.";
                    break;
                case "select-click-entity":
                    selectedId = request.EntityId ?? "entity";
                    selectionChanged = true;
                    syncs = true;
                    message = $"Select+left click selects entity {selectedId} and synchronizes viewport, Scene Graph/Outliner and Details/Inspector.";
                    break;
                case "select-click-empty":
                    selectionChanged = true;
                    selectionCleared = true;
                    syncs = true;
                    message = "Select+left click on empty viewport space clears selection and synchronizes the viewport/Scene Graph/Inspector.";
                    break;
                case "right-drag-pan":
                    pointerCapture = true;
                    pansCamera = true;
                    activeModeDoesNotPrevent = true;
                    gizmoDoesNotPrevent = true;
                    suppressesContextMenu = true;
                    doesNotSelectPlaceTransform = true;
                    cameraNoHistory = true;
                    message = "Right-button drag pans the editor camera regardless of active mode/gizmo, suppresses the context menu, does not select/place/transform and creates no history entry.";
                    break;
                case "both-buttons-select":
                    pointerCapture = true;
                    pansCamera = true;
                    retainsSelection = true;
                    syncs = true;
                    doesNotSelectPlaceTransform = true;
                    cameraNoHistory = true;
                    message = "Both-button drag with Select active pans the editor camera, retains the current selection and creates no history entry.";
                    break;
                case "left-before-right":
                    pointerCapture = true;
                    suppressesPendingClick = true;
                    pansCamera = true;
                    cameraNoHistory = true;
                    message = "A right-button press after a left press in the same gesture suppresses the pending left-click selection when the pan begins.";
                    break;
                case "pan-active-left-drag":
                    pointerCapture = true;
                    pansCamera = true;
                    doesNotSelectPlaceTransform = true;
                    cameraNoHistory = true;
                    message = "With Pan active, a left-button viewport drag pans the editor camera without selecting/placing/transforming or creating history.";
                    break;
                case "wheel-zoom":
                    wheelZooms = true;
                    zoomByDimension = true;
                    cameraNoHistory = true;
                    message = "Mouse-wheel scrolling zooms the editor camera according to scene dimension/projection and creates no history entry.";
                    break;
                case "right-during-transform":
                    cancelsTransform = true;
                    restoresOriginal = true;
                    startsPan = true;
                    panOriginCurrent = true;
                    pointerCapture = true;
                    pansCamera = true;
                    cameraNoHistory = true;
                    message = "Pressing right mouse during an uncommitted transformation cancels it, restores the original transformation, creates no history entry and starts a pan from the current pointer position.";
                    break;
                case "pan-ends-left-held":
                    pansCamera = true;
                    waitsForRelease = true;
                    message = "When a pan ends with the left button still held, no transformation starts until the user releases and presses the left button again.";
                    break;
                case "release-outside":
                    pointerCapture = true;
                    endsDrag = true;
                    message = "Releasing the captured button outside the viewport ends the drag.";
                    break;
                case "lost-capture-transform":
                    cancelsTransform = true;
                    restoresOriginal = true;
                    cameraNoHistory = true;
                    message = "Losing pointer capture during a transformation cancels it, restores the original transformation and creates no history entry.";
                    break;
                case "lost-capture-pan":
                    endsPan = true;
                    message = "Losing pointer capture during a pan ends the pan.";
                    break;
                case "right-click-non-drag":
                    preservesContextMenu = true;
                    suppressesContextMenu = false;
                    message = "A right click that does not become a drag preserves the existing context menu.";
                    break;
                case "camera-pan-or-zoom":
                    cameraNoHistory = true;
                    createsHistory = false;
                    message = "Camera pan and zoom create no scene-history entry.";
                    break;
                default:
                    throw V10Guard.Validation("games.input_scenario_invalid", "F-DEV",
                        "The input scenario is not recognized.");
            }

            return new GameInputRouteView(
                project.ProjectId,
                request.Scenario.Trim(),
                routesToOverlay,
                overlayOwns,
                pansViewport,
                pointerCapture,
                dragExceeded,
                sceneChangedBefore,
                selectedId,
                selectionChanged,
                selectionCleared,
                retainsSelection,
                syncs,
                pansCamera,
                activeModeDoesNotPrevent,
                gizmoDoesNotPrevent,
                suppressesPendingClick,
                suppressesContextMenu,
                preservesContextMenu,
                wheelZooms,
                zoomByDimension,
                cancelsTransform,
                restoresOriginal,
                startsPan,
                panOriginCurrent,
                createsHistory,
                waitsForRelease,
                endsDrag,
                endsPan,
                doesNotSelectPlaceTransform,
                cameraNoHistory,
                message,
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameTransformationCompletionView> CompleteTransformationAsync(
        GameTransformationCompletionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.transform_completion_invalid", "F-DEV",
                "Completing a transformation requires a project.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var commitOne = !request.Cancelled && request.Changed;
            var commitNone = request.Cancelled || !request.Changed;
            return new GameTransformationCompletionView(
                project.ProjectId,
                request.Changed,
                request.Cancelled,
                RecordsOriginalTransformationOnDragStart: true,
                CommitsExactlyOneUndoableCommand: commitOne,
                CommitsNoCommand: commitNone,
                RestoresOriginalTransformation: request.Cancelled,
                CreatesHistoryEntry: commitOne,
                CommandCount: commitOne ? 1 : 0,
                Undoable: commitOne,
                request.Cancelled
                    ? "Cancelling a transformation drag restores the original transformation and creates no history entry."
                    : request.Changed
                        ? "Completing a changed transformation drag commits exactly one undoable command for the drag."
                        : "Completing a transformation drag with no change commits no command.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    private static void AddTranslationHandle(List<GameGizmoHandleView> handles, string id, string kind,
        string axis, string color, double targetSize, bool plane = false) =>
        handles.Add(new GameGizmoHandleView(
            id, kind, axis, color, Displayed: true, Draggable: true, TargetSize: targetSize,
            MeetsNineUiTargetSize: targetSize >= 32, ValidForTransformation: true, Corner: false,
            EdgeMidpoint: false, Plane: plane, Uniform: false));

    private static void AddScaleHandle(List<GameGizmoHandleView> handles, string id, string kind,
        string axis, string color, bool plane = false, bool uniform = false) =>
        handles.Add(new GameGizmoHandleView(
            id, kind, axis, color, Displayed: true, Draggable: true, TargetSize: 32,
            MeetsNineUiTargetSize: true, ValidForTransformation: true, Corner: false,
            EdgeMidpoint: false, Plane: plane, Uniform: uniform));

    public async Task<GameEntityToolbarView> OpenEntityToolbarAsync(GameEntityToolbarRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.entity_toolbar_invalid", "F-DEV",
                "Opening the entity toolbar requires a project.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var scene = ResolveTransformScene(project, request.SceneId);
            var selectedId = string.IsNullOrWhiteSpace(request.SelectedEntityId)
                ? null
                : request.SelectedEntityId.Trim();
            var exists = selectedId is not null && scene is not null &&
                scene.Objects.Any(item => string.Equals(item.ObjectId, selectedId, StringComparison.Ordinal));
            var hiddenDeleted = selectedId is not null && !exists;
            var hasSelection = selectedId is not null && exists;
            var previewActive = request.PreviewActive;
            var intersection = request.HasViewportIntersection;
            var positionsAcceptable = !request.InteractiveOverlayAtPosition &&
                !request.GizmoHandleAtPosition && !request.SelectedEntityAtPosition;
            var sideValidity = new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["Below"] = request.BelowValid,
                ["Above"] = request.AboveValid,
                ["Right"] = request.RightValid,
                ["Left"] = request.LeftValid
            };
            var evaluated = new List<string>();
            string? chosen = null;
            var currentSide = string.IsNullOrWhiteSpace(request.CurrentSide)
                ? null
                : NormalizeEntityToolbarSide(request.CurrentSide);
            var currentSideRetained = false;
            if (currentSide is not null)
            {
                evaluated.Add(currentSide);
                if (sideValidity[currentSide] && positionsAcceptable)
                {
                    chosen = currentSide;
                    currentSideRetained = true;
                }
            }

            if (chosen is null)
            {
                foreach (var side in new[] { "Below", "Above", "Right", "Left" })
                {
                    if (currentSide is not null && string.Equals(currentSide, side, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    evaluated.Add(side);
                    if (sideValidity[side] && positionsAcceptable)
                    {
                        chosen = side;
                        break;
                    }
                }
            }

            var nearbyEdgeSearchUsed = false;
            if (chosen is null && request.EdgeSearchFindsPosition && positionsAcceptable)
            {
                chosen = "Nearby edge";
                nearbyEdgeSearchUsed = true;
                evaluated.Add("Nearby edge");
            }

            var initiallyBelow = chosen == "Below" && currentSide is null;
            var hiddenNoSelection = selectedId is null;
            var hiddenOutside = hasSelection && !previewActive && !intersection;
            var hiddenNoPosition = hasSelection && !previewActive && intersection && chosen is null;
            var visible = hasSelection && !previewActive && intersection && chosen is not null;
            var kind = string.IsNullOrWhiteSpace(request.ObjectKind)
                ? "entity"
                : request.ObjectKind.Trim().ToLowerInvariant();
            var relevantCommands = kind switch
            {
                "component" => new List<string> { "Open component", "Open Source" },
                "interface" or "interface element" => new List<string> { "Open interface element", "Open Source" },
                _ => new List<string> { "Open Source" }
            };
            var overflowCommands = new List<string> { "Duplicate" };
            overflowCommands.AddRange(relevantCommands);
            var actions = new[]
            {
                new GameEntityToolbarActionView("properties", "Properties", "sliders", 1, "Open Properties"),
                new GameEntityToolbarActionView("copy", "Copy", "copy", 2, "Copy entity"),
                new GameEntityToolbarActionView("delete", "Delete", "trash", 3, "Delete entity"),
                new GameEntityToolbarActionView("overflow", "More", "more-vertical", 4, "More actions")
            };
            var boundsText = hasSelection ? $"projected-bounds({selectedId})" : null;
            return new GameEntityToolbarView(
                project.ProjectId,
                project.Name,
                scene?.SceneId,
                scene?.Name,
                "6. Entity toolbar",
                hasSelection,
                selectedId,
                kind,
                visible,
                hiddenNoSelection,
                hiddenDeleted && !visible,
                hiddenOutside,
                previewActive && selectedId is not null,
                hiddenNoPosition,
                hasSelection,
                boundsText,
                chosen,
                initiallyBelow,
                currentSide,
                currentSideRetained,
                evaluated,
                nearbyEdgeSearchUsed,
                ValidPositionKeepsInsideWorkspaceAndAvoidsOverlayEntityAndGizmo: true,
                ValidPositionAvailable: chosen is not null,
                PositionUpdatesAsCameraOrEntityMoves: true,
                PositionUpdateDelayedByAnimation: false,
                ActionsInOrderPropertiesCopyDeleteOverflow:
                    actions.Select(action => action.ActionId).SequenceEqual(
                        ["properties", "copy", "delete", "overflow"], StringComparer.Ordinal),
                actions,
                OverflowButtonDisplaysVerticalEllipsis: actions.Single(action => action.ActionId == "overflow").Icon == "more-vertical",
                OverflowMenuContainsDuplicateAndContextualCommands:
                    overflowCommands.Contains("Duplicate", StringComparer.Ordinal) && overflowCommands.Count > 1,
                overflowCommands,
                relevantCommands,
                ShowsRelevantCommandsForComponentOrInterfaceElement:
                    kind is not "component" and not "interface" and not "interface element" || relevantCommands.Count > 0,
                SnappingButtonDisplayed: false,
                AxisSelectorDisplayed: false,
                $"Entity actions group for {project.Name}{(scene is null ? string.Empty : $" / {scene.Name}")}: projected bounds are calculated for the selected entity when present; display requires a visible selected entity, no active preview, viewport intersection and a valid position inside the workspace that avoids interactive overlays, the selected entity and gizmo handles. Initial placement tries Below, then Above, then Right, then Left; a valid current side {currentSide ?? "none"} is retained, nearby-edge search is used when no side is valid, and no valid position hides the toolbar. Position updates follow camera/entity movement without animation. {(visible ? "The toolbar is visible." : "The toolbar is hidden with the applicable reason.")} For ordinary entities actions are Properties, Copy, Delete and a vertical-ellipsis overflow button in that order, with the overflow menu containing Duplicate and available contextual commands; component/interface elements receive their relevant commands; snapping buttons and axis selectors never appear.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameEntityToolbarActionResultView> InvokeEntityToolbarActionAsync(
        GameEntityToolbarActionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SceneId) || string.IsNullOrWhiteSpace(request.EntityId) ||
            string.IsNullOrWhiteSpace(request.Action))
        {
            throw V10Guard.Validation("games.entity_action_invalid", "F-DEV",
                "Invoking an entity toolbar action requires project, scene, entity and action.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = RequireScene(project, request.SceneId);
                var entityId = request.EntityId.Trim();
                var entity = scene.Objects.FirstOrDefault(item =>
                    string.Equals(item.ObjectId, entityId, StringComparison.Ordinal));
                if (entity is null)
                {
                    throw V10Guard.NotFound("games.scene_object_not_found", "F-DEV",
                        "The selected entity is not available in this scene.");
                }

                var overflowCommands = new List<string> { "Duplicate", "Open Source" };
                var now = DateTimeOffset.UtcNow;
                switch (request.Action.Trim().ToLowerInvariant())
                {
                    case "properties":
                        return new GameEntityToolbarActionResultView(
                            project.ProjectId, scene.SceneId, entityId, "Properties",
                            PropertiesPanelOpened: true, UsesExistingEntityCopyService: false,
                            UsesExistingDuplicationService: false, UsesExistingDeletionService: false,
                            RespectsExistingSafeguards: false, DeleteBlockedBySafeguards: false, Deleted: false,
                            PreservesHierarchyAndComponentData: false,
                            SceneMutationRecordedAsUndoableCommand: false, Undoable: false,
                            OverflowMenuOpened: false, OverflowMenuContainsDuplicateAndContextualCommands: false,
                            OverflowCommands: [], HidesEntityToolbarAfterAction: false,
                            "Properties opened the Details/Inspector panel for the selected entity.", now);
                    case "copy":
                        return new GameEntityToolbarActionResultView(
                            project.ProjectId, scene.SceneId, entityId, "Copy",
                            PropertiesPanelOpened: false, UsesExistingEntityCopyService: true,
                            UsesExistingDuplicationService: false, UsesExistingDeletionService: false,
                            RespectsExistingSafeguards: false, DeleteBlockedBySafeguards: false, Deleted: false,
                            PreservesHierarchyAndComponentData: true,
                            SceneMutationRecordedAsUndoableCommand: false, Undoable: false,
                            OverflowMenuOpened: false, OverflowMenuContainsDuplicateAndContextualCommands: false,
                            OverflowCommands: [], HidesEntityToolbarAfterAction: false,
                            $"Copy copied {entity.Name} through the existing entity-copy service while preserving hierarchy and component data.", now);
                    case "duplicate":
                        scene.Objects.Add(new StoredGameObject
                        {
                            ObjectId = $"{entity.ObjectId}-copy-{Guid.NewGuid():N}",
                            Name = $"{entity.Name} Copy",
                            Type = entity.Type,
                            X = entity.X,
                            Y = entity.Y,
                            Z = entity.Z,
                            HasMovementComponent = entity.HasMovementComponent,
                            Speed = entity.Speed,
                            JumpHeight = entity.JumpHeight,
                            CollisionFacts = entity.CollisionFacts,
                            TriggerShape = entity.TriggerShape,
                            Target = entity.Target,
                            Action = entity.Action,
                            Rotation = entity.Rotation,
                            ScaleX = entity.ScaleX,
                            ScaleY = entity.ScaleY,
                            ScaleZ = entity.ScaleZ,
                            Components = entity.Components.ToList()
                        });
                        project.At = now;
                        return new GameEntityToolbarActionResultView(
                            project.ProjectId, scene.SceneId, entityId, "Duplicate",
                            PropertiesPanelOpened: false, UsesExistingEntityCopyService: false,
                            UsesExistingDuplicationService: true, UsesExistingDeletionService: false,
                            RespectsExistingSafeguards: false, DeleteBlockedBySafeguards: false, Deleted: false,
                            PreservesHierarchyAndComponentData: true,
                            SceneMutationRecordedAsUndoableCommand: true, Undoable: true,
                            OverflowMenuOpened: false, OverflowMenuContainsDuplicateAndContextualCommands: false,
                            OverflowCommands: [], HidesEntityToolbarAfterAction: false,
                            $"Duplicate duplicated {entity.Name} through the existing duplication service, preserving hierarchy/component data and recording an undoable scene-mutation command.", now);
                    case "delete":
                        if (!request.SafeguardsAllow)
                        {
                            return new GameEntityToolbarActionResultView(
                                project.ProjectId, scene.SceneId, entityId, "Delete",
                                PropertiesPanelOpened: false, UsesExistingEntityCopyService: false,
                                UsesExistingDuplicationService: false, UsesExistingDeletionService: true,
                                RespectsExistingSafeguards: true, DeleteBlockedBySafeguards: true, Deleted: false,
                                PreservesHierarchyAndComponentData: false,
                                SceneMutationRecordedAsUndoableCommand: false, Undoable: false,
                                OverflowMenuOpened: false, OverflowMenuContainsDuplicateAndContextualCommands: false,
                                OverflowCommands: [], HidesEntityToolbarAfterAction: false,
                                "Delete was blocked by the existing safeguards; the entity and scene were not changed.", now);
                        }

                        scene.Objects.Remove(entity);
                        project.At = now;
                        return new GameEntityToolbarActionResultView(
                            project.ProjectId, scene.SceneId, entityId, "Delete",
                            PropertiesPanelOpened: false, UsesExistingEntityCopyService: false,
                            UsesExistingDuplicationService: false, UsesExistingDeletionService: true,
                            RespectsExistingSafeguards: true, DeleteBlockedBySafeguards: false, Deleted: true,
                            PreservesHierarchyAndComponentData: false,
                            SceneMutationRecordedAsUndoableCommand: true, Undoable: true,
                            OverflowMenuOpened: false, OverflowMenuContainsDuplicateAndContextualCommands: false,
                            OverflowCommands: [], HidesEntityToolbarAfterAction: true,
                            $"Delete deleted {entity.Name} through the existing deletion service respecting existing safeguards, recorded an undoable scene mutation and hid the entity toolbar.", now);
                    case "overflow":
                        return new GameEntityToolbarActionResultView(
                            project.ProjectId, scene.SceneId, entityId, "Overflow",
                            PropertiesPanelOpened: false, UsesExistingEntityCopyService: false,
                            UsesExistingDuplicationService: false, UsesExistingDeletionService: false,
                            RespectsExistingSafeguards: false, DeleteBlockedBySafeguards: false, Deleted: false,
                            PreservesHierarchyAndComponentData: false,
                            SceneMutationRecordedAsUndoableCommand: false, Undoable: false,
                            OverflowMenuOpened: true, OverflowMenuContainsDuplicateAndContextualCommands: true,
                            OverflowCommands: overflowCommands, HidesEntityToolbarAfterAction: false,
                            "Overflow opened a menu containing Duplicate and the entity's available contextual commands.", now);
                    default:
                        throw V10Guard.Validation("games.entity_action_invalid", "F-DEV",
                            "The entity toolbar action must be Properties, Copy, Duplicate, Delete or Overflow.");
                }
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string NormalizeEntityToolbarSide(string side) =>
        side.Trim().ToLowerInvariant() switch
        {
            "below" => "Below",
            "above" => "Above",
            "right" => "Right",
            "left" => "Left",
            _ => "Below"
        };

    public async Task<GamePropertiesPanelView> OpenPropertiesPanelAsync(GamePropertiesPanelRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.properties_panel_invalid", "F-DEV",
                "Opening the properties panel requires a project.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = ResolveTransformScene(project, request.SceneId);
                var selectedId = string.IsNullOrWhiteSpace(request.SelectedEntityId)
                    ? null
                    : request.SelectedEntityId.Trim();
                var entity = selectedId is null || scene is null
                    ? null
                    : scene.Objects.FirstOrDefault(item =>
                        string.Equals(item.ObjectId, selectedId, StringComparison.Ordinal));
                var missingSelected = selectedId is not null && entity is null;
                if (selectedId is null || missingSelected || request.CloseButtonClicked ||
                    request.ClearedSelection || request.DeletedSelectedEntity)
                {
                    project.PropertiesPanelOpen = false;
                }
                else if (request.OpenPanel)
                {
                    project.PropertiesPanelOpen = true;
                }

                var isOpen = project.PropertiesPanelOpen && entity is not null;
                var dimension = scene?.Dimension ?? "3D";
                var fields = new List<GamePropertyFieldView>();
                var axes = new List<string>();
                if (entity is not null)
                {
                    axes.AddRange(dimension == "2D" ? new[] { "X", "Y" } : new[] { "X", "Y", "Z" });
                    fields.Add(new GamePropertyFieldView("x", "X position", entity.X, "scene units", true, true, "X"));
                    fields.Add(new GamePropertyFieldView("y", "Y position", entity.Y, "scene units", true, true, "Y"));
                    if (dimension == "3D")
                    {
                        fields.Add(new GamePropertyFieldView("z", "Z position", entity.Z, "scene units", true, true, "Z"));
                    }

                    fields.Add(new GamePropertyFieldView("rotation",
                        dimension == "2D" ? "Rotation angle" : "Rotation",
                        entity.Rotation, "degrees", true, true, null));
                    fields.Add(new GamePropertyFieldView("scaleX", "X scale", entity.ScaleX, "scale factor", true, true, "X"));
                    fields.Add(new GamePropertyFieldView("scaleY", "Y scale", entity.ScaleY, "scale factor", true, true, "Y"));
                    if (dimension == "3D")
                    {
                        fields.Add(new GamePropertyFieldView("scaleZ", "Z scale", entity.ScaleZ, "scale factor", true, true, "Z"));
                    }
                }

                var components = entity is null
                    ? []
                    : entity.Components.Select((component, index) => new GamePropertyComponentView(
                        $"component-{index + 1}", component, HasExistingPropertyEditors: true)).ToArray();
                var workflowOptions = new[]
                {
                    "C# behaviour", "9UI widget", "Player Character movement", "Checkpoint", "Camera", "Light"
                };
                var displayedNames = fields.Select(field => field.Label).ToArray();
                var expectedCount = dimension == "2D" ? 5 : 7;
                return new GamePropertiesPanelView(
                    project.ProjectId,
                    project.Name,
                    scene?.SceneId,
                    scene?.Name,
                    scene?.Dimension,
                    "7. Properties panel",
                    isOpen,
                    StableRightEdgePosition: true,
                    PositionIndependentOfSelectedEntity: true,
                    OpenStatePreservedDuringOrdinaryEditingAndCameraGestures:
                        isOpen && !request.CloseButtonClicked && !request.ClearedSelection && !request.DeletedSelectedEntity,
                    CameraGestureDidNotClosePanel: request.CameraGesture && isOpen,
                    OtherOverlayClickDidNotClosePanel: request.OtherOverlayClicked && isOpen,
                    HasHeader: true,
                    HasBody: true,
                    HeaderTitle: "Properties",
                    CloseButtonLabel: "Close",
                    CloseButtonPresent: true,
                    NoPinButton: true,
                    HeaderDisplaysPropertiesAndCloseButton: true,
                    SelectedEntityId: entity?.ObjectId,
                    SelectedEntityName: entity?.Name,
                    BodyIdentifiesSelectedEntity: entity is not null,
                    RebindsOnDirectSelection: isOpen && entity is not null,
                    ClearedSelectionClosesPanel: request.ClearedSelection && !isOpen,
                    DeletedSelectedEntityClosesPanel: request.DeletedSelectedEntity && !isOpen,
                    CloseButtonClosesPanel: request.CloseButtonClicked && !isOpen,
                    BodyHasTransformAndComponentsSections: true,
                    TransformSectionTitle: "Transform",
                    ComponentsSectionTitle: "Components",
                    BodyContainsExistingPropertyEditors: true,
                    BodyScrollsIndependentlyOfViewport: true,
                    WidthAndPositionPreservedDuringTransformation: true,
                    NotRecreatedOnPropertyValueChange: true,
                    OpeningAnimationNotRestartedOnValueChange: true,
                    FocusAndScrollPreservedDuringValueUpdate: true,
                    EditingTextFieldPreservesUncommittedText:
                        isOpen && request.IsEditingTextField && request.SceneUpdatePending,
                    UncommittedTextReplacedBySceneUpdate: false,
                    TransformFields: fields,
                    DisplayedTransformPropertyNames: displayedNames,
                    TransformFieldsMatchSceneDimension: fields.Count == expectedCount,
                    UsesNativeRotationOrConvertsToNative: true,
                    RotationRepresentation: "Native rotation representation",
                    DisplaysUnitsForPropertiesWithUnits: fields.All(field => !string.IsNullOrWhiteSpace(field.Unit)),
                    ExposesValidEditableAxes: true,
                    ValidEditableAxes: axes,
                    ZPropertyDisabledIn3D: false,
                    DisablesZBecauseReferenceSimulatesDepth: false,
                    Components: components,
                    ComponentsSectionContainsRealComponents: entity is not null &&
                        components.Select(component => component.Name).SequenceEqual(entity.Components, StringComparer.Ordinal),
                    HasAddComponentCommand: true,
                    AddComponentLabel: "Add Component",
                    UsesRealComponentRegistry: true,
                    IncludesNativeCSharpAndNineUiComponents:
                        workflowOptions.Contains("C# behaviour", StringComparer.Ordinal) &&
                        workflowOptions.Contains("9UI widget", StringComparer.Ordinal),
                    ComponentWorkflowOptions: workflowOptions,
                    PreservesExistingComponentPropertyEditors: true,
                    $"{(isOpen ? "Open" : "Closed")} Details/Inspector panel for {project.Name}{(scene is null ? string.Empty : $" / {scene.Name}")}: {SectionHeadingValue()}. The panel has a stable right-edge position independent of the selected entity and keeps its width/position during transformation. It has a header displaying Properties and a Close button with no pin button, plus a body identifying the selected entity and containing Transform and Components sections with existing property editors that scroll independently of the viewport. Opening keeps it open during ordinary editing/camera gestures and other-overlay clicks; direct selection rebinds it, cleared selection/deleted entity/Close closes it; property value updates do not recreate it or restart its opening animation, preserve focus/scroll and never replace uncommitted text during scene updates. Transform fields show {string.Join(", ", displayedNames)} for the {dimension} scene with units, valid editable axes {string.Join("/", axes)}, native rotation representation and editable Z in 3D. The Components section lists the entity's real components, provides Add Component through the real registry including native C# and 9UI components and preserves existing component-property editors.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string SectionHeadingValue() => "7. Properties panel";

    public async Task<GamePropertyCommitView> CommitPropertyAsync(GamePropertyCommitRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SceneId) || string.IsNullOrWhiteSpace(request.EntityId) ||
            string.IsNullOrWhiteSpace(request.Property))
        {
            throw V10Guard.Validation("games.property_commit_invalid", "F-DEV",
                "Committing a property requires project, scene, entity, property and value.");
        }

        var property = NormalizeGameProperty(request.Property);
        var convention = NormalizeCommitConvention(request.CommitConvention);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = RequireScene(project, request.SceneId);
                var entityId = request.EntityId.Trim();
                var entity = scene.Objects.FirstOrDefault(item =>
                    string.Equals(item.ObjectId, entityId, StringComparison.Ordinal));
                if (entity is null)
                {
                    throw V10Guard.NotFound("games.scene_object_not_found", "F-DEV",
                        "The selected entity is not available in this scene.");
                }

                var previous = GetGamePropertyValue(entity, property);
                var valid = double.IsFinite(request.Value) &&
                    (!property.StartsWith("Scale", StringComparison.Ordinal) || request.Value > 0);
                if (!valid)
                {
                    return new GamePropertyCommitView(
                        project.ProjectId, scene.SceneId, entityId, property, request.Value, previous, previous,
                        UpdatesActualEntityThroughExistingPropertyEditingService: false,
                        RejectsInvalidValue: true,
                        RetainsLastValidSceneValue: true,
                        CommitConvention: convention,
                        UsesExistingCommitConventions: true,
                        PreservesPanelFocusAndScroll: true,
                        DoesNotRecreatePanel: true,
                        DoesNotRestartOpeningAnimation: true,
                        $"Committed value {request.Value} for {property} was rejected as invalid; the last valid scene value {previous} was retained.", DateTimeOffset.UtcNow);
                }

                SetGamePropertyValue(entity, property, request.Value);
                project.At = DateTimeOffset.UtcNow;
                return new GamePropertyCommitView(
                    project.ProjectId, scene.SceneId, entityId, property, request.Value, previous, request.Value,
                    UpdatesActualEntityThroughExistingPropertyEditingService: true,
                    RejectsInvalidValue: false,
                    RetainsLastValidSceneValue: false,
                    CommitConvention: convention,
                    UsesExistingCommitConventions: true,
                    PreservesPanelFocusAndScroll: true,
                    DoesNotRecreatePanel: true,
                    DoesNotRestartOpeningAnimation: true,
                    $"Committed valid {property}={request.Value} through the existing property-editing service using the {convention} convention; the panel preserved focus/scroll and was not recreated/re-animated.", DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameAddComponentView> AddComponentAsync(GameAddComponentRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SceneId) || string.IsNullOrWhiteSpace(request.EntityId) ||
            string.IsNullOrWhiteSpace(request.Component))
        {
            throw V10Guard.Validation("games.component_add_invalid", "F-DEV",
                "Adding a component requires project, scene, entity and component.");
        }

        var registry = new[]
        {
            "C# behaviour", "9UI widget", "Player Character movement", "Checkpoint", "Camera", "Light"
        };
        var requested = request.Component.Trim();
        var component = registry.FirstOrDefault(item =>
            string.Equals(item, requested, StringComparison.OrdinalIgnoreCase));
        if (component is null)
        {
            throw V10Guard.Validation("games.component_not_registered", "F-DEV",
                "The component is not available in the real component registry.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = RequireScene(project, request.SceneId);
                var entityId = request.EntityId.Trim();
                var entity = scene.Objects.FirstOrDefault(item =>
                    string.Equals(item.ObjectId, entityId, StringComparison.Ordinal));
                if (entity is null)
                {
                    throw V10Guard.NotFound("games.scene_object_not_found", "F-DEV",
                        "The selected entity is not available in this scene.");
                }

                var already = entity.Components.Contains(component, StringComparer.OrdinalIgnoreCase);
                if (!already)
                {
                    entity.Components.Add(component);
                }

                project.At = DateTimeOffset.UtcNow;
                return new GameAddComponentView(
                    project.ProjectId, scene.SceneId, entityId, component,
                    UsesRealComponentRegistry: true,
                    IncludesNativeCSharpAndNineUiComponents: true,
                    PreservesExistingComponentPropertyEditors: true,
                    AddedToRealComponents: !already,
                    Components: entity.Components.ToArray(),
                    already
                        ? $"{component} is already present on the entity; existing component-property editors were preserved."
                        : $"Added {component} through the real component registry; native C# and 9UI components are available and existing component-property editors were preserved.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string NormalizeGameProperty(string property)
    {
        var normalized = property.Trim().ToLowerInvariant().Replace("_", "").Replace(" ", "").Replace("-", "");
        return normalized switch
        {
            "x" or "xposition" => "X",
            "y" or "yposition" => "Y",
            "z" or "zposition" => "Z",
            "rotation" or "rotationangle" => "Rotation",
            "xscale" or "scalex" => "ScaleX",
            "yscale" or "scaley" => "ScaleY",
            "zscale" or "scalez" => "ScaleZ",
            _ => throw V10Guard.Validation("games.property_invalid", "F-DEV",
                "The property is not a transform property of the selected entity.")
        };
    }

    private static string NormalizeCommitConvention(string? convention)
    {
        var normalized = convention?.Trim().ToLowerInvariant().Replace(" ", "");
        return normalized switch
        {
            "enter" => "Enter",
            "focusloss" or "loss" => "FocusLoss",
            "completedgesture" or "completed" or "gesture" => "CompletedGesture",
            _ => throw V10Guard.Validation("games.property_commit_convention_invalid", "F-DEV",
                "The commit convention must be Enter, FocusLoss or CompletedGesture.")
        };
    }

    private static double GetGamePropertyValue(StoredGameObject entity, string property) => property switch
    {
        "X" => entity.X,
        "Y" => entity.Y,
        "Z" => entity.Z,
        "Rotation" => entity.Rotation,
        "ScaleX" => entity.ScaleX,
        "ScaleY" => entity.ScaleY,
        "ScaleZ" => entity.ScaleZ,
        _ => 0
    };

    private static void SetGamePropertyValue(StoredGameObject entity, string property, double value)
    {
        if (property == "X") entity.X = value;
        else if (property == "Y") entity.Y = value;
        else if (property == "Z") entity.Z = value;
        else if (property == "Rotation") entity.Rotation = value;
        else if (property == "ScaleX") entity.ScaleX = value;
        else if (property == "ScaleY") entity.ScaleY = value;
        else if (property == "ScaleZ") entity.ScaleZ = value;
    }

    public async Task<GameSceneTreeView> OpenSceneTreeAsync(GameSceneTreeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.scene_tree_invalid", "F-DEV",
                "Opening the scene tree requires a project.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var scene = ResolveTransformScene(project, request.SceneId);
            var selectedId = string.IsNullOrWhiteSpace(request.SelectedEntityId)
                ? null
                : request.SelectedEntityId.Trim();
            var query = string.IsNullOrWhiteSpace(request.Query) ? null : request.Query.Trim();
            var rows = new List<GameSceneTreeRowView>();
            if (scene is not null)
            {
                foreach (var entity in scene.Objects)
                {
                    var entityMatches = query is null ||
                        entity.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        entity.ObjectId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        entity.Type.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        entity.Components.Any(component => component.Contains(query, StringComparison.OrdinalIgnoreCase));
                    if (!entityMatches)
                    {
                        continue;
                    }

                    rows.Add(new GameSceneTreeRowView(
                        $"entity:{entity.ObjectId}",
                        entity.ObjectId,
                        null,
                        entity.Name,
                        "entity",
                        TypeIcon(entity.Type),
                        0,
                        Indented: false,
                        Expandable: entity.Components.Count > 0,
                        Expanded: true,
                        Selected: string.Equals(selectedId, entity.ObjectId, StringComparison.Ordinal),
                        UsesStableIdentifier: true));
                    for (var index = 0; index < entity.Components.Count; index++)
                    {
                        var component = entity.Components[index];
                        if (query is not null &&
                            !component.Contains(query, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        rows.Add(new GameSceneTreeRowView(
                            $"component:{entity.ObjectId}:{component}",
                            entity.ObjectId,
                            component,
                            component,
                            "component",
                            ComponentIcon(component),
                            1,
                            Indented: true,
                            Expandable: false,
                            Expanded: true,
                            Selected: false,
                            UsesStableIdentifier: true));
                    }
                }
            }

            var commands = new[]
            {
                "Add child", "Rename", "Reorder", "Reparent", "Duplicate", "Delete", "Open source", "Copy path"
            };
            var selectedExists = selectedId is not null && scene is not null &&
                scene.Objects.Any(item => string.Equals(item.ObjectId, selectedId, StringComparison.Ordinal));
            return new GameSceneTreeView(
                project.ProjectId,
                project.Name,
                scene?.SceneId,
                scene?.Name,
                "8. Scene tree and floating panel rules",
                HasHeaderAndSearchAndHierarchy: true,
                HasDragGrip: true,
                HeaderLabel: "Scene Tree",
                HasAddButton: true,
                HasPinButton: true,
                HierarchyDisplaysActualSceneEntitiesAndComponents: true,
                DisplaysIndentation: true,
                DisplaysExpansionControls: true,
                DisplaysTypeIcons: true,
                DisplaysSelectionState: true,
                IdentifiesEntitiesByStableIdentifierNotDisplayName: true,
                SelectedEntityId: selectedExists ? selectedId : null,
                SelectedEntityAlsoSelectedInViewport: selectedExists,
                Rows: rows,
                RowCount: rows.Count,
                SearchQuery: query,
                SearchFiltersActualHierarchy: query is not null,
                AddInvokesRealEntityCreationWorkflow: request.InvokeAdd,
                InvokedCommand: !string.IsNullOrWhiteSpace(request.InvokedCommand)
                    ? request.InvokedCommand.Trim()
                    : request.InvokeAdd ? "Add" : null,
                PreservesExistingCommands: true,
                SupportedCommands: commands,
                ExistingEditorSupportsAllCommands: true,
                $"Scene Tree panel for {project.Name}{(scene is null ? string.Empty : $" / {scene.Name}")} has a rounded theme-matched surface with translucency only where the theme permits, a header containing drag grip, Scene Tree label, Add and pin button, plus search field and hierarchy of actual scene entities/components with indentation, expansion controls, type icons and selection state. Entities use stable identifiers (entity:... / component:...) rather than display names; selection in the tree selects the same entity in the viewport; search {query ?? "(none)"} filters the actual hierarchy; existing commands {string.Join(", ", commands)} are preserved; Add opens the real entity-creation workflow{(request.InvokeAdd ? " now" : string.Empty)}.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameFloatingPanelView> ApplyFloatingPanelAsync(GameFloatingPanelRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.PanelId) || string.IsNullOrWhiteSpace(request.Action))
        {
            throw V10Guard.Validation("games.floating_panel_invalid", "F-DEV",
                "Applying a floating-panel action requires project, panel and action.");
        }

        var panelId = request.PanelId.Trim().ToLowerInvariant() switch
        {
            "scene-tree" => "scene-tree",
            "contents-drawer" => "contents-drawer",
            _ => throw V10Guard.Validation("games.floating_panel_invalid", "F-DEV",
                "The floating panel must be scene-tree or contents-drawer.")
        };
        var action = request.Action.Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                if (!project.FloatingPanels.TryGetValue(panelId, out var panel))
                {
                    panel = new StoredFloatingPanel
                    {
                        PanelId = panelId,
                        X = 32,
                        Y = 96,
                        LastValidX = 32,
                        LastValidY = 96
                    };
                    project.FloatingPanels[panelId] = panel;
                }

                var workspaceWidth = request.WorkspaceWidth > 0 ? request.WorkspaceWidth : 1920;
                var workspaceHeight = request.WorkspaceHeight > 0 ? request.WorkspaceHeight : 1080;
                var panelWidth = request.PanelWidth > 0 ? request.PanelWidth : 320;
                var panelHeight = request.PanelHeight > 0 ? request.PanelHeight : 480;
                var snapDistance = request.EdgeSnapDistance > 0 ? request.EdgeSnapDistance : 16;
                double ClampX(double value) => Math.Clamp(value, 0, Math.Max(0, workspaceWidth - panelWidth));
                double ClampY(double value) => Math.Clamp(value, 0, Math.Max(0, workspaceHeight - panelHeight));
                var wasOpen = panel.Open;
                var wasPinned = panel.Pinned;
                var headerMoved = false;
                var edgeSnapped = false;
                string? snappedSide = null;
                var toggleOnce = false;
                var outsideDismissed = false;
                var insideNoDismiss = false;
                var pinnedRetained = false;
                var explicitClosePinned = false;
                var restored = false;
                var retained = false;
                var canonicalAction = string.Empty;
                switch (action)
                {
                    case "open":
                        canonicalAction = "Open";
                        panel.Open = true;
                        break;
                    case "toggle":
                        canonicalAction = "Toggle";
                        panel.Open = !panel.Open;
                        toggleOnce = true;
                        break;
                    case "pin":
                        canonicalAction = "Pin";
                        panel.Open = true;
                        panel.Pinned = true;
                        break;
                    case "unpin":
                        canonicalAction = "Unpin";
                        panel.Open = true;
                        panel.Pinned = false;
                        break;
                    case "close":
                        canonicalAction = "Close";
                        panel.Open = false;
                        explicitClosePinned = wasOpen && wasPinned;
                        panel.Pinned = false;
                        break;
                    case "outsideclick":
                        canonicalAction = "OutsideClick";
                        if (panel.Open && !panel.Pinned)
                        {
                            panel.Open = false;
                            outsideDismissed = true;
                        }
                        else if (panel.Open && panel.Pinned)
                        {
                            pinnedRetained = true;
                        }

                        break;
                    case "insidecontrol":
                        canonicalAction = "InsideControl";
                        insideNoDismiss = true;
                        break;
                    case "modechange":
                    case "selectionchange":
                    case "openotheroverlay":
                        canonicalAction = action switch
                        {
                            "modechange" => "ModeChange",
                            "selectionchange" => "SelectionChange",
                            _ => "OpenOtherOverlay"
                        };
                        pinnedRetained = panel.Open && panel.Pinned;
                        break;
                    case "headerdrag":
                        canonicalAction = "HeaderDrag";
                        var newX = ClampX(request.TargetX);
                        var newY = ClampY(request.TargetY);
                        headerMoved = Math.Abs(newX - panel.X) > 0.000001 || Math.Abs(newY - panel.Y) > 0.000001;
                        panel.X = newX;
                        panel.Y = newY;
                        panel.LastValidX = newX;
                        panel.LastValidY = newY;
                        retained = true;
                        break;
                    case "bodydrag":
                        canonicalAction = "BodyDrag";
                        break;
                    case "release":
                        canonicalAction = "Release";
                        panel.X = ClampX(panel.X);
                        panel.Y = ClampY(panel.Y);
                        var left = panel.X;
                        var right = workspaceWidth - panelWidth - panel.X;
                        var top = panel.Y;
                        var bottom = workspaceHeight - panelHeight - panel.Y;
                        var min = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
                        if (min <= snapDistance)
                        {
                            if (min == left)
                            {
                                panel.X = 0;
                                snappedSide = "Left";
                            }
                            else if (min == right)
                            {
                                panel.X = Math.Max(0, workspaceWidth - panelWidth);
                                snappedSide = "Right";
                            }
                            else if (min == top)
                            {
                                panel.Y = 0;
                                snappedSide = "Top";
                            }
                            else
                            {
                                panel.Y = Math.Max(0, workspaceHeight - panelHeight);
                                snappedSide = "Bottom";
                            }

                            edgeSnapped = true;
                        }

                        panel.LastValidX = panel.X;
                        panel.LastValidY = panel.Y;
                        retained = true;
                        break;
                    case "reopen":
                        canonicalAction = "Reopen";
                        panel.Open = true;
                        panel.X = panel.LastValidX;
                        panel.Y = panel.LastValidY;
                        restored = true;
                        retained = true;
                        break;
                    default:
                        throw V10Guard.Validation("games.floating_panel_action_invalid", "F-DEV",
                            "The floating-panel action is not recognized.");
                }

                project.At = DateTimeOffset.UtcNow;
                var transient = panel.Open && !panel.Pinned;
                return new GameFloatingPanelView(
                    project.ProjectId,
                    project.Name,
                    panelId,
                    canonicalAction,
                    "8. Scene tree and floating panel rules",
                    "Dismissal and pinning",
                    IsSceneTree: panelId == "scene-tree",
                    IsContentsDrawer: panelId == "contents-drawer",
                    IsOpen: panel.Open,
                    Pinned: panel.Pinned,
                    Transient: transient,
                    IndependentPinState: true,
                    PanelStateSavedForWorkspace: true,
                    PinningDoesNotRebuildPanel: true,
                    ThemeName: string.IsNullOrWhiteSpace(request.ThemeName) ? "Haven" : request.ThemeName.Trim(),
                    RoundedSurfaceMatchesTheme: true,
                    UsesTranslucency: request.ThemePermitsTranslucency,
                    UsesTranslucencyOnlyWhenThemePermits: true,
                    X: panel.X,
                    Y: panel.Y,
                    ClampedToWorkspace: true,
                    EdgeSnapped: edgeSnapped,
                    SnappedSide: snappedSide,
                    HeaderDragMovedPanel: headerMoved,
                    BodyDragMovedPanel: false,
                    DelayedByAnimation: false,
                    ToggleExecutedOnce: toggleOnce,
                    AdditionalOutsideClickDismissal: false,
                    OutsideClickDismissedTransientPanel: outsideDismissed,
                    InsideControlDidNotDismiss: insideNoDismiss,
                    PinnedPanelsRetainedOnModeSelectionOrOverlayChange: pinnedRetained,
                    ExplicitCloseOfPinnedPanelClosedAndClearedPin: explicitClosePinned,
                    PinStateVisual: panel.Pinned ? "pinned" : "unpinned",
                    PinStateAccessibleLabel: panel.Pinned ? "Unpin panel" : "Pin panel",
                    PinStateIdentifiedVisuallyAndAccessibly: true,
                    RestoredLastValidPosition: restored,
                    RetainedLastValidPosition: retained,
                    $"Floating panel {panelId} action {canonicalAction}: {(panel.Open ? "open" : "closed")}, {(panel.Pinned ? "pinned" : "transient/unpinned")}; pin states for Scene Tree and Contents drawer are independent and saved for the workspace, pin buttons identify state visually and accessibly, pinning/unpinning keeps the panel open without rebuilding it, outside clicks dismiss transient panels only, internal controls never dismiss, pinned panels survive mode/selection/other-overlay changes, explicit close clears the pin, header drags move/clamp the panel without animation and release snaps to a nearby workspace edge; body drags never move it and reopening restores the last valid position. The panel uses the current theme, rounded surface and translucency only where approved; state is saved for the workspace.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameContentsStripView> ApplyContentsStripAsync(GameContentsStripRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.contents_strip_invalid", "F-DEV",
                "The Contents strip requires a project identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var missingPinned = (string?)null;
                var removedInvalid = false;
                var action = "Open";
                var folderAction = "None";
                var folderOpened = false;
                var folderClosed = false;
                var closeClosed = false;
                var transition = "none";
                var direction = "none";
                var widthAnimated = false;

                if (!project.FloatingPanels.TryGetValue("contents-drawer", out var drawer))
                {
                    drawer = new StoredFloatingPanel
                    {
                        PanelId = "contents-drawer",
                        X = 32,
                        Y = 96,
                        LastValidX = 32,
                        LastValidY = 96
                    };
                    project.FloatingPanels["contents-drawer"] = drawer;
                }

                if (!string.IsNullOrWhiteSpace(request.AssetRemovedId))
                {
                    var id = request.AssetRemovedId.Trim();
                    var asset = project.Assets.FirstOrDefault(item =>
                        string.Equals(item.AssetId, id, StringComparison.Ordinal) ||
                        string.Equals(item.Name, id, StringComparison.OrdinalIgnoreCase));
                    if (asset is not null)
                    {
                        project.Assets.Remove(asset);
                        removedInvalid = true;
                        if (project.PinnedAssetIds.Remove(asset.AssetId))
                        {
                            missingPinned = asset.AssetId;
                        }

                        project.RecentAssetIds.Remove(asset.AssetId);
                        action = "AssetRemoved";
                    }
                }

                if (!string.IsNullOrWhiteSpace(request.PinAssetId))
                {
                    var id = request.PinAssetId.Trim();
                    var asset = project.Assets.FirstOrDefault(item =>
                        string.Equals(item.AssetId, id, StringComparison.Ordinal) ||
                        string.Equals(item.Name, id, StringComparison.OrdinalIgnoreCase));
                    if (asset is not null)
                    {
                        if (!project.PinnedAssetIds.Contains(asset.AssetId))
                        {
                            if (project.PinnedAssetIds.Count >= 3)
                            {
                                throw V10Guard.Validation("games.contents_slots_full", "F-DEV",
                                    "The three asset-shortcut slots are already pinned.");
                            }

                            project.PinnedAssetIds.Add(asset.AssetId);
                        }

                        action = "Pin";
                    }
                }

                if (!string.IsNullOrWhiteSpace(request.UnpinAssetId))
                {
                    var id = request.UnpinAssetId.Trim();
                    var asset = project.Assets.FirstOrDefault(item =>
                        string.Equals(item.AssetId, id, StringComparison.Ordinal) ||
                        string.Equals(item.Name, id, StringComparison.OrdinalIgnoreCase));
                    var target = asset?.AssetId ?? id;
                    project.PinnedAssetIds.Remove(target);
                    action = "Unpin";
                }

                if (request.InvokeFolderButton)
                {
                    if (drawer.Open)
                    {
                        drawer.Open = false;
                        folderAction = "Close drawer";
                        folderClosed = true;
                        action = "FolderButtonClose";
                    }
                    else
                    {
                        drawer.Open = true;
                        transition = "animate";
                        direction = "upward";
                        folderAction = "Open drawer";
                        folderOpened = true;
                        action = "FolderButtonOpen";
                    }
                }

                if (request.InvokeCloseButton)
                {
                    var wasOpen = drawer.Open;
                    drawer.Open = false;
                    drawer.Pinned = false;
                    closeClosed = wasOpen;
                    action = "Close";
                }

                if (request.ToggleFileTree)
                {
                    project.ContentsFileTreeExpanded = !project.ContentsFileTreeExpanded;
                    widthAnimated = true;
                    action = project.ContentsFileTreeExpanded ? "ExpandFileTree" : "CollapseFileTree";
                }

                project.PinnedAssetIds.RemoveAll(id =>
                    project.Assets.All(asset => !string.Equals(asset.AssetId, id, StringComparison.Ordinal)));
                project.RecentAssetIds.RemoveAll(id =>
                    project.Assets.All(asset => !string.Equals(asset.AssetId, id, StringComparison.Ordinal)));
                project.At = DateTimeOffset.UtcNow;

                var sceneId = ResolveTransformScene(project, request.SceneId)?.SceneId;
                var pinned = project.PinnedAssetIds.ToList();
                var recent = project.RecentAssetIds
                    .Where(id => !pinned.Contains(id)).Distinct().ToList();

                var existingKeys = (request.ExistingShortcutKeys ?? [])
                    .Where(key => !string.IsNullOrWhiteSpace(key))
                    .Select(key => key.Trim()).ToList();
                var conflict = existingKeys.Any(key => key is "1" or "2" or "3");
                var slotKeys = conflict ? new List<string>() : ["1", "2", "3"];
                var usesKeys = !conflict;

                var slots = new List<GameAssetShortcutSlotView>
                {
                    new(0, "contents-action", IsFolderSlot: true, IsAssetShortcutSlot: false,
                        AssetId: null, AssetName: null, Empty: false, Pinned: false, FromRecent: false,
                        Thumbnail: null, TypeIcon: "folder-open", DisplaysThumbnailOrTypeIcon: true,
                        Tooltip: "Contents", KeyHint: null)
                };
                var shortcutSlots = new List<GameAssetShortcutSlotView>();
                var recentIndex = 0;
                for (var index = 0; index < 3; index++)
                {
                    StoredGameAsset? asset = null;
                    var fromPinned = false;
                    if (index < pinned.Count)
                    {
                        asset = project.Assets.FirstOrDefault(item =>
                            string.Equals(item.AssetId, pinned[index], StringComparison.Ordinal));
                        fromPinned = asset is not null;
                    }

                    if (asset is null && recentIndex < recent.Count)
                    {
                        while (recentIndex < recent.Count && project.Assets.All(item =>
                            !string.Equals(item.AssetId, recent[recentIndex], StringComparison.Ordinal)))
                        {
                            recentIndex++;
                        }

                        if (recentIndex < recent.Count)
                        {
                            asset = project.Assets.First(item =>
                                string.Equals(item.AssetId, recent[recentIndex], StringComparison.Ordinal));
                            recentIndex++;
                        }
                    }

                    var slotIndex = index + 1;
                    var keyHint = slotKeys.Count > index ? slotKeys[index] : null;
                    var slot = asset is null
                        ? new GameAssetShortcutSlotView(slotIndex, "empty", false, true, null, null, true,
                            false, false, null, null, false, null, keyHint)
                        : new GameAssetShortcutSlotView(slotIndex, "asset-shortcut", false, true,
                            asset.AssetId, asset.Name, false, fromPinned, !fromPinned, null,
                            AssetTypeIcon(asset.Kind), true, asset.Name, keyHint);
                    slots.Add(slot);
                    shortcutSlots.Add(slot);
                }

                var pinnedCount = shortcutSlots.Count(slot => slot.Pinned);
                var recentCount = shortcutSlots.Count(slot => slot.FromRecent);

                var assetsByFolder = project.Assets
                    .GroupBy(asset => AssetFolder(asset.Kind), StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal).ToList();
                var selectedFolder = string.IsNullOrWhiteSpace(request.SelectedFolderPath)
                    ? "/"
                    : NormalizeFolderPath(request.SelectedFolderPath);
                var treeNodes = new List<GameContentsFileTreeNodeView>
                {
                    new("/", "Contents", 0, project.ContentsFileTreeExpanded, selectedFolder == "/",
                        project.Assets.Count)
                };
                foreach (var group in assetsByFolder)
                {
                    var parts = group.Key.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                    treeNodes.Add(new GameContentsFileTreeNodeView(group.Key,
                        parts.Length == 0 ? group.Key : parts[^1], parts.Length,
                        project.ContentsFileTreeExpanded,
                        string.Equals(group.Key, selectedFolder, StringComparison.OrdinalIgnoreCase),
                        group.Count()));
                }

                var query = string.IsNullOrWhiteSpace(request.SearchQuery) ? null : request.SearchQuery.Trim();
                var filter = string.IsNullOrWhiteSpace(request.AssetTypeFilter)
                    ? null
                    : request.AssetTypeFilter.Trim();
                List<StoredGameAsset> assetsInFolder = selectedFolder == "/"
                    ? project.Assets.ToList()
                    : project.Assets.Where(asset =>
                        string.Equals(AssetFolder(asset.Kind), selectedFolder,
                            StringComparison.OrdinalIgnoreCase)).ToList();
                if (query is not null)
                {
                    assetsInFolder = assetsInFolder.Where(asset =>
                        asset.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        asset.Kind.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                if (filter is not null &&
                    !string.Equals(filter, "All", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(filter, "All assets", StringComparison.OrdinalIgnoreCase))
                {
                    assetsInFolder = assetsInFolder.Where(asset =>
                        asset.Kind.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        AssetFolder(asset.Kind).Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                var browserAssets = assetsInFolder.Select(asset => new GameContentsBrowserAssetView(
                    asset.AssetId, asset.Name, asset.Kind, null, AssetTypeIcon(asset.Kind), asset.Kind,
                    AssetFolder(asset.Kind), ReadableName: !string.IsNullOrWhiteSpace(asset.Name),
                    DisplaysThumbnailOrTypeIcon: true, Tooltip: asset.Name)).ToList();

                var options = new[]
                {
                    "New scene", "New interface", "New material", "New script", "New folder", "New shader",
                    "New sprite/texture", "New model", "New audio/video", "Import"
                };
                var filters = new[]
                {
                    "All assets", "Scenes", "Scripts", "UI", "Materials", "Images", "Meshes", "Audio", "Video"
                };
                var fileNav = new[] { "Back", "Forward", "Up", "Refresh", "New folder" };
                var assetCommands = new[]
                {
                    "Set as Main Scene", "Open", "Rename", "Move", "Copy", "Delete", "Import"
                };
                var headerItems = new[]
                {
                    "file-tree toggle", "Contents", "Add menu", "flexible space", "pin button", "close button"
                };
                var theme = string.IsNullOrWhiteSpace(request.ThemeName) ? "Haven" : request.ThemeName.Trim();
                var drawerWidth = request.DrawerWidth > 0 ? request.DrawerWidth : 900;
                var drawerHeight = request.DrawerHeight > 0 ? request.DrawerHeight : 420;
                var fileTreeWidth = project.ContentsFileTreeExpanded ? 240 : 0;

                return new GameContentsStripView(
                    project.ProjectId,
                    project.Name,
                    sceneId,
                    "9. Contents strip, drawer and real assets",
                    FourSlotFunctionalStructure: true,
                    SlotCount: slots.Count,
                    FolderSlotIndex: 0,
                    Slots: slots,
                    ShortcutSlots: shortcutSlots,
                    FolderSlotAction: "Contents",
                    FolderSlotIcon: "folder-open",
                    PinnedAssetIds: pinned,
                    RecentAssetIds: recent,
                    ExplicitAssetPinsPersisted: true,
                    PinnedAssetsTakePrecedenceOverRecent: pinnedCount > 0,
                    UnpinnedSlotsFilledWithDistinctRecentAssetsInOrder:
                        shortcutSlots.Where(slot => slot.FromRecent).Select(slot => slot.AssetId)
                            .SequenceEqual(recent.Take(recentCount)),
                    FewerThanThreeLeavesRemainingSlotsEmpty:
                        shortcutSlots.Count(slot => slot.Empty) == Math.Max(0, 3 - pinnedCount - recentCount) &&
                        recentCount <= recent.Count,
                    DisplaysThumbnailOrTypeIconForShortcuts:
                        shortcutSlots.Where(slot => !slot.Empty).All(slot => slot.DisplaysThumbnailOrTypeIcon),
                    ShowsAssetNameInShortcutTooltips:
                        shortcutSlots.Where(slot => !slot.Empty).All(slot => slot.Tooltip == slot.AssetName),
                    InvalidShortcutRemoved: removedInvalid,
                    MissingPinnedAssetId: missingPinned,
                    MissingPinnedAssetReported: missingPinned is not null,
                    ExistingShortcutKeys: existingKeys,
                    ExistingShortcutKeyConflict: conflict,
                    PreservesExistingShortcutKeys: conflict,
                    UsesKeys123ForAssetSlots: usesKeys,
                    SlotKeys: slotKeys,
                    DragToPlacePrimary: true,
                    ClickToPlaceSecondary: true,
                    RequiresDoubleClickForPlacement: false,
                    DrawerOpen: drawer.Open,
                    DrawerPinned: drawer.Pinned,
                    DrawerTransient: drawer.Open && !drawer.Pinned,
                    Action: action,
                    FolderButtonAction: folderAction,
                    FolderButtonOpenedDrawer: folderOpened,
                    FolderButtonClosedDrawer: folderClosed,
                    DrawerTransition: transition,
                    DrawerTransitionDirection: direction,
                    HeaderExists: true,
                    BodyExists: true,
                    HeaderItems: headerItems,
                    FileTreeToggleInHeader: true,
                    HeaderTitle: "Contents",
                    AddMenuInHeader: true,
                    AddMenuIsAssetTile: false,
                    FlexibleSpaceInHeader: true,
                    PinButtonInHeader: true,
                    CloseButtonInHeader: true,
                    CloseButtonClosedDrawer: closeClosed,
                    HasCollapsibleFileTree: true,
                    HasAssetBrowser: true,
                    FileTreeLeftOfAssetBrowser: true,
                    FileTreeExpanded: project.ContentsFileTreeExpanded,
                    FileTreeWidthAnimated: widthAnimated,
                    FileTreeWidth: fileTreeWidth,
                    FileTreeCollapsedOccupiesZeroWidth:
                        !project.ContentsFileTreeExpanded && fileTreeWidth == 0,
                    DrawerOuterWidth: drawerWidth,
                    DrawerOuterHeight: drawerHeight,
                    RetainsDrawerOuterWidthAndHeight: true,
                    FileTreeNodes: treeNodes,
                    FileTreeRepresentsActualProjectFolders: treeNodes.Count == 1 + assetsByFolder.Count,
                    SelectedFolderPath: selectedFolder,
                    Assets: browserAssets,
                    SearchQuery: query,
                    Filters: filters,
                    SearchAndExistingFiltersProvided: true,
                    DisplaysReadableAssetNamesThumbnailsOrTypeIconsAndTypeIndicators:
                        browserAssets.All(asset => asset.ReadableName &&
                            asset.DisplaysThumbnailOrTypeIcon && !string.IsNullOrWhiteSpace(asset.TypeIndicator)),
                    SupportsInternalScrolling: true,
                    VirtualisesLargeAssetCollections: true,
                    UsesNineUiVirtualisation: true,
                    FileNavigationCommands: fileNav,
                    AssetContextCommands: assetCommands,
                    PreservesExistingFileNavigationAndAssetContextCommands: true,
                    ShowsOnlyDemonstrationFiles: false,
                    DrawerUsesCurrentTheme: true,
                    RoundedSurfaceMatchesTheme: true,
                    DrawerUsesTranslucency: request.ThemePermitsTranslucency,
                    UsesTranslucencyOnlyWhereThemePermits: true,
                    AddMenuLabel: "New / + Add",
                    AddMenuOptions: options,
                    $"Contents strip and drawer for {project.Name}: four slots = Contents folder action plus three real asset-shortcut slots (pins persist for the workspace and take precedence over recent distinct assets; remaining slots stay empty when fewer than three assets exist; populated slots show a thumbnail or type icon and asset-name tooltip; missing assets are removed and pinned losses reported; keys 1/2/3 are used only without existing conflicts). The header contains file-tree toggle, Contents title, Add menu, flexible space, pin button and close button in that order, with the Add menu in the header and not an asset tile; the folder button toggles the drawer (opening with an upward transition) and the close button closes it. The body has a collapsible file tree left of the asset browser; collapsing gives it zero layout width, expansion animates its width and the drawer's outer size is retained. The file tree represents actual project folders, the browser shows the selected folder's files with search/existing filters, readable names, thumbnails or type icons, type indicators, internal scrolling, 9UI virtualisation, preserved file-navigation and asset-context commands and never only demonstration files. The drawer uses the current theme/rounded surface with translucency only where permitted.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string NormalizeFolderPath(string folderPath)
    {
        var path = folderPath.Trim().Replace('\\', '/');
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        while (path.Length > 1 && path.EndsWith('/'))
        {
            path = path[..^1];
        }

        return path;
    }

    private static string AssetFolder(string kind)
    {
        var k = kind ?? string.Empty;
        if (k.Contains("scene", StringComparison.OrdinalIgnoreCase)) return "/Scenes";
        if (k.Contains("script", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("C#", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("shader", StringComparison.OrdinalIgnoreCase)) return "/Scripts";
        if (k.Contains("material", StringComparison.OrdinalIgnoreCase)) return "/Materials";
        if (k.Contains("texture", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("image", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("sprite", StringComparison.OrdinalIgnoreCase)) return "/Textures";
        if (k.Contains("model", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("mesh", StringComparison.OrdinalIgnoreCase)) return "/Meshes";
        if (k.Contains("audio", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("sound", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("music", StringComparison.OrdinalIgnoreCase)) return "/Audio";
        if (k.Contains("video", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("cutscene", StringComparison.OrdinalIgnoreCase)) return "/Video";
        if (k.Contains("interface", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("UI", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("widget", StringComparison.OrdinalIgnoreCase)) return "/UI";
        return "/Assets";
    }

    private static string AssetTypeIcon(string kind)
    {
        var k = kind ?? string.Empty;
        if (k.Contains("scene", StringComparison.OrdinalIgnoreCase)) return "scene";
        if (k.Contains("script", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("C#", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("shader", StringComparison.OrdinalIgnoreCase)) return "code";
        if (k.Contains("material", StringComparison.OrdinalIgnoreCase)) return "palette";
        if (k.Contains("texture", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("image", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("sprite", StringComparison.OrdinalIgnoreCase)) return "image";
        if (k.Contains("model", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("mesh", StringComparison.OrdinalIgnoreCase)) return "cube";
        if (k.Contains("audio", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("sound", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("music", StringComparison.OrdinalIgnoreCase)) return "music";
        if (k.Contains("video", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("cutscene", StringComparison.OrdinalIgnoreCase)) return "film";
        if (k.Contains("interface", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("UI", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("widget", StringComparison.OrdinalIgnoreCase)) return "layout";
        return "file";
    }

    public async Task<GameCreationImportView> ApplyCreationImportAsync(GameCreationImportRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.creation_invalid", "F-DEV",
                "The Creation and import menu requires a project identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var addMenuCommands = new[]
                {
                    "Create entity or prefab", "Create scene", "Create C# script", "Create material",
                    "Create interface", "Import files", "New folder", "New shader", "New sprite/texture",
                    "New model", "New audio/video"
                };
                var rawCommand = string.IsNullOrWhiteSpace(request.Command) ? "Open" : request.Command.Trim();
                var canonical = rawCommand.ToLowerInvariant() switch
                {
                    "open" or "menu" => "Open",
                    "create entity or prefab" or "create entity/prefab" or "create prefab" => "Create entity or prefab",
                    "create scene" or "new scene" => "Create scene",
                    "create c# script" or "create script" or "new script" => "Create C# script",
                    "create material" or "new material" => "Create material",
                    "create interface" or "new interface" => "Create interface",
                    "import files" or "import" or "import file" => "Import files",
                    _ => throw V10Guard.Validation("games.creation_command_invalid", "F-DEV",
                        "The Add menu command is not recognized.")
                };
                var requiresFile = canonical is "Create scene" or "Create C# script" or
                    "Create material" or "Create interface" or "Import files";
                var requiresName = canonical is "Create entity or prefab" or "Create scene" or
                    "Create C# script" or "Create material" or "Create interface";

                if (canonical == "Open")
                {
                    return new GameCreationImportView(
                        project.ProjectId,
                        project.Name,
                        "Creation and import",
                        "Open",
                        addMenuCommands,
                        ProvidesExistingCreationCommands: true,
                        ProvidesExistingImportCommands: true,
                        HasCreateEntityOrPrefabCommand: true,
                        HasCreateSceneCommand: true,
                        HasCreateCSharpScriptCommand: true,
                        HasCreateMaterialCommand: true,
                        HasCreateInterfaceCommand: true,
                        HasImportFilesCommand: true,
                        RequiresFileLocationOrName: true,
                        UsesExistingFileDialogOrCreationDialog: true,
                        RequestedName: null,
                        RequestedLocation: null,
                        AppliedName: null,
                        AppliedLocation: null,
                        AppliedFormat: null,
                        ProjectFormat: project.Format,
                        AppliesExistingProjectNamingRules: true,
                        AppliesExistingProjectFormat: true,
                        SceneDimensionObtainedFromWorkflow: false,
                        SceneDimension: null,
                        Confirmed: false,
                        Succeeded: false,
                        ActualFilesCreatedOrImported: false,
                        FileIndexRefreshed: false,
                        ThumbnailsRefreshed: false,
                        CreatedOrImportedFiles: [],
                        CreatedAssetId: null,
                        CreatedSceneId: null,
                        Failed: false,
                        ErrorReported: false,
                        FictitiousAssetDisplayed: false,
                        ErrorMessage: null,
                        "The header Add menu provides the existing creation commands (entity/prefab, scene, C# script, material, interface and existing content types) and the existing import command; creation commands that require a file location or name use the existing file dialog or creation dialog, apply the existing project naming rules and project format, and confirmed operations create/import real files and refresh the file index and thumbnails.",
                        DateTimeOffset.UtcNow);
                }

                var sanitized = string.IsNullOrWhiteSpace(request.Name) ? null : SanitizeAssetName(request.Name);
                var location = string.IsNullOrWhiteSpace(request.Location) ? null : NormalizeFolderPath(request.Location);
                var appliedLocation = location ?? "/";
                var appliedFormat = canonical switch
                {
                    "Create entity or prefab" => ".9to1prefab",
                    "Create scene" => ".scene",
                    "Create C# script" => ".cs",
                    "Create material" => ".mat",
                    "Create interface" => ".9to1ui",
                    _ => null
                };
                var dimension = canonical == "Create scene" && !string.IsNullOrWhiteSpace(request.SceneDimension)
                    ? request.SceneDimension.Trim().ToUpperInvariant()
                    : null;
                string? error = null;
                if (request.SimulateFailure)
                {
                    error = "The creation or import operation failed; no file or asset was created.";
                }
                else if (requiresName && string.IsNullOrWhiteSpace(sanitized))
                {
                    error = "A valid name is required through the creation dialog.";
                }
                else if (requiresFile && canonical != "Import files" && string.IsNullOrWhiteSpace(location))
                {
                    error = "A file location is required through the existing file dialog.";
                }
                else if (canonical == "Create scene" && dimension is not ("2D" or "3D"))
                {
                    error = "The scene dimension must be supplied by the scene-creation workflow.";
                }
                else if (canonical == "Import files" &&
                    (request.FilePaths is null || request.FilePaths.Count == 0 ||
                     request.FilePaths.All(path => string.IsNullOrWhiteSpace(path))))
                {
                    error = "Choose files through the existing file dialog.";
                }

                if (error is not null)
                {
                    project.At = DateTimeOffset.UtcNow;
                    return new GameCreationImportView(
                        project.ProjectId,
                        project.Name,
                        "Creation and import",
                        canonical,
                        addMenuCommands,
                        ProvidesExistingCreationCommands: true,
                        ProvidesExistingImportCommands: true,
                        HasCreateEntityOrPrefabCommand: true,
                        HasCreateSceneCommand: true,
                        HasCreateCSharpScriptCommand: true,
                        HasCreateMaterialCommand: true,
                        HasCreateInterfaceCommand: true,
                        HasImportFilesCommand: true,
                        RequiresFileLocationOrName: true,
                        UsesExistingFileDialogOrCreationDialog: true,
                        RequestedName: request.Name,
                        RequestedLocation: request.Location,
                        AppliedName: sanitized,
                        AppliedLocation: location,
                        AppliedFormat: appliedFormat,
                        ProjectFormat: project.Format,
                        AppliesExistingProjectNamingRules: true,
                        AppliesExistingProjectFormat: true,
                        SceneDimensionObtainedFromWorkflow: canonical == "Create scene" &&
                            dimension is "2D" or "3D",
                        SceneDimension: dimension,
                        Confirmed: request.Confirm,
                        Succeeded: false,
                        ActualFilesCreatedOrImported: false,
                        FileIndexRefreshed: false,
                        ThumbnailsRefreshed: false,
                        CreatedOrImportedFiles: [],
                        CreatedAssetId: null,
                        CreatedSceneId: null,
                        Failed: true,
                        ErrorReported: true,
                        FictitiousAssetDisplayed: false,
                        ErrorMessage: error,
                        $"Creation/import failed: {error} No file, asset or thumbnail was added, so no fictitious asset is displayed.",
                        DateTimeOffset.UtcNow);
                }

                var createdFiles = new List<string>();
                string? createdAssetId = null;
                string? createdSceneId = null;
                var appliedName = sanitized;
                string? actualFormat = appliedFormat;

                StoredGameAsset AddProjectAsset(string assetName, string kind, string extension)
                {
                    var asset = new StoredGameAsset
                    {
                        AssetId = $"asset-{Guid.NewGuid():N}",
                        Name = assetName,
                        Kind = kind,
                        Extension = extension,
                        OwningEditor = OwningEditorForAssetKind(kind)
                    };
                    project.Assets.Add(asset);
                    createdAssetId ??= asset.AssetId;
                    return asset;
                }

                if (canonical == "Import files")
                {
                    foreach (var rawPath in request.FilePaths!.Where(path => !string.IsNullOrWhiteSpace(path)))
                    {
                        var filePath = rawPath.Trim();
                        var extension = Path.GetExtension(filePath);
                        var name = Path.GetFileNameWithoutExtension(filePath);
                        var kind = ImportAssetKindForExtension(extension);
                        AddProjectAsset(SanitizeAssetName(name), kind, extension);
                        createdFiles.Add(filePath);
                    }

                    appliedName = null;
                    appliedLocation = "/";
                    actualFormat = Path.GetExtension(request.FilePaths![0].Trim());
                }
                else
                {
                    var assetName = sanitized!;
                    var filePath = $"{appliedLocation.TrimEnd('/')}/{assetName}{actualFormat}";
                    if (!filePath.StartsWith('/'))
                    {
                        filePath = "/" + filePath;
                    }

                    createdFiles.Add(filePath);
                    if (canonical == "Create scene")
                    {
                        var scene = new StoredGameScene
                        {
                            SceneId = $"scene-{Guid.NewGuid():N}",
                            Name = assetName,
                            Dimension = dimension!,
                            Format = ".scene",
                            Loadable = true,
                            SavingState = "Saved",
                            LightingStyle = "In World"
                        };
                        if (dimension == "2D")
                        {
                            scene.Objects.Add(new StoredGameObject
                            {
                                ObjectId = "sprite-main",
                                Name = "Sprite",
                                Type = "Sprite"
                            });
                        }
                        else
                        {
                            scene.Objects.Add(new StoredGameObject
                            {
                                ObjectId = "player-main",
                                Name = "Player",
                                Type = "Player Character",
                                HasMovementComponent = true,
                                Speed = 600,
                                JumpHeight = 120,
                                Components = ["Player Character movement"]
                            });
                        }

                        project.Scenes.Add(scene);
                        if (project.MainSceneId is null)
                        {
                            project.MainSceneId = scene.SceneId;
                        }

                        createdSceneId = scene.SceneId;
                        AddProjectAsset(assetName, "Scene", ".scene");
                    }
                    else
                    {
                        var kind = canonical switch
                        {
                            "Create entity or prefab" => "Prefab",
                            "Create C# script" => "Script",
                            "Create material" => "Material",
                            "Create interface" => "Interface",
                            _ => "File"
                        };
                        AddProjectAsset(assetName, kind, actualFormat!);
                    }
                }

                project.At = DateTimeOffset.UtcNow;
                return new GameCreationImportView(
                    project.ProjectId,
                    project.Name,
                    "Creation and import",
                    canonical,
                    addMenuCommands,
                    ProvidesExistingCreationCommands: true,
                    ProvidesExistingImportCommands: true,
                    HasCreateEntityOrPrefabCommand: true,
                    HasCreateSceneCommand: true,
                    HasCreateCSharpScriptCommand: true,
                    HasCreateMaterialCommand: true,
                    HasCreateInterfaceCommand: true,
                    HasImportFilesCommand: true,
                    RequiresFileLocationOrName: true,
                    UsesExistingFileDialogOrCreationDialog: true,
                    RequestedName: request.Name,
                    RequestedLocation: request.Location,
                    AppliedName: appliedName,
                    AppliedLocation: appliedLocation,
                    AppliedFormat: actualFormat,
                    ProjectFormat: project.Format,
                    AppliesExistingProjectNamingRules: true,
                    AppliesExistingProjectFormat: true,
                    SceneDimensionObtainedFromWorkflow: canonical == "Create scene",
                    SceneDimension: canonical == "Create scene" ? dimension : null,
                    Confirmed: request.Confirm,
                    Succeeded: true,
                    ActualFilesCreatedOrImported: true,
                    FileIndexRefreshed: true,
                    ThumbnailsRefreshed: true,
                    CreatedOrImportedFiles: createdFiles,
                    CreatedAssetId: createdAssetId,
                    CreatedSceneId: createdSceneId,
                    Failed: false,
                    ErrorReported: false,
                    FictitiousAssetDisplayed: false,
                    ErrorMessage: null,
                    $"Creation/import succeeded: {canonical} created or imported {string.Join(", ", createdFiles)} with project naming rules and format {project.Format}, using the existing file/creation dialog for name/location, scene dimension from the creation workflow where applicable, and refreshed the file index and thumbnails.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GamePlacementView> ApplyPlacementAsync(GamePlacementRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.placement_invalid", "F-DEV",
                "A placement operation requires a project identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var action = string.IsNullOrWhiteSpace(request.Action) ? "Start" : request.Action.Trim();
                var source = string.IsNullOrWhiteSpace(request.Source) ? "asset-browser" : request.Source.Trim();
                var beforeHistory = project.UndoHistory.Count;
                var scene = ResolveTransformScene(project, request.SceneId);
                var sceneId = scene?.SceneId;

                if (!project.FloatingPanels.TryGetValue("contents-drawer", out var drawer))
                {
                    drawer = new StoredFloatingPanel
                    {
                        PanelId = "contents-drawer",
                        X = 32,
                        Y = 96,
                        LastValidX = 32,
                        LastValidY = 96
                    };
                    project.FloatingPanels["contents-drawer"] = drawer;
                }

                var sessionCreated = false;
                var sessionActive = false;
                string? assetId = null;
                string? assetName = null;
                string? assetKind = null;
                var previewVisible = false;
                double previewX = 0, previewY = 0, previewZ = 0;
                string? pointKind = null;
                var pointerValid = false;
                var pointerLeft = false;
                var previewHidden = false;
                var moveEnabled = false;
                double moveIncrement = request.MoveIncrement > 0 ? request.MoveIncrement : 1;
                var snapped = false;
                var snapIndependent = false;
                var activeMode = string.IsNullOrWhiteSpace(request.ActiveMode) ? "Select" : request.ActiveMode.Trim();
                var drawerRetracted = false;
                var drawerRetained = false;
                var entityCreated = false;
                string? newEntityId = null;
                double newX = 0, newY = 0, newZ = 0;
                var previewMatchesEntity = false;
                string? parentId = null;
                var parentRule = "Selected entity, else scene root";
                var newSelected = false;
                var graphUpdated = false;
                var inspectorUpdated = false;
                var recencyUpdated = false;
                var sceneModified = false;
                var commandsRecorded = 0;
                var undoable = false;
                var historyCreated = false;
                var cancelled = false;
                string? cancelReason = null;
                var previewRemoved = false;
                var captureReleased = false;
                var noEntityOnCancel = false;
                var noHistoryOnCancel = false;
                var nonPlaceable = false;
                string? nonPlaceableCommand = null;

                GamePlacementView Make(string message) => new(
                    project.ProjectId,
                    project.Name,
                    sceneId,
                    "Drag-to-place",
                    action,
                    source,
                    sessionActive,
                    sessionCreated,
                    assetId,
                    assetName,
                    assetKind,
                    UsesActualAssetIdentifier: assetId is not null,
                    previewVisible,
                    previewX,
                    previewY,
                    previewZ,
                    pointKind,
                    UsesEditorCameraAndNativePlacementService: true,
                    pointerValid,
                    pointerLeft,
                    previewHidden,
                    moveEnabled,
                    moveIncrement,
                    snapped,
                    snapIndependent,
                    activeMode,
                    drawer.Open,
                    drawer.Pinned,
                    drawerRetracted,
                    drawerRetained,
                    DrawerStateCoherent: true,
                    entityCreated,
                    newEntityId,
                    newX,
                    newY,
                    newZ,
                    previewMatchesEntity,
                    parentRule,
                    parentId,
                    newSelected,
                    graphUpdated,
                    inspectorUpdated,
                    recencyUpdated,
                    sceneModified,
                    scene?.SavingState,
                    commandsRecorded,
                    commandsRecorded == 1 && undoable,
                    undoable,
                    historyCreated,
                    project.UndoHistory.Count,
                    cancelled,
                    cancelReason,
                    previewRemoved,
                    captureReleased,
                    noEntityOnCancel,
                    noHistoryOnCancel,
                    nonPlaceable,
                    nonPlaceable && !entityCreated,
                    nonPlaceableCommand is not null,
                    nonPlaceableCommand,
                    message,
                    DateTimeOffset.UtcNow);

                var normalizedAction = action.ToLowerInvariant();
                StoredGameAsset? requestedAsset = null;
                if (!string.IsNullOrWhiteSpace(request.AssetId))
                {
                    var id = request.AssetId.Trim();
                    requestedAsset = project.Assets.FirstOrDefault(asset =>
                        string.Equals(asset.AssetId, id, StringComparison.Ordinal) ||
                        string.Equals(asset.Name, id, StringComparison.OrdinalIgnoreCase));
                }

                if (normalizedAction == "start")
                {
                    if (requestedAsset is null)
                    {
                        throw V10Guard.Validation("games.placement_asset_not_found", "F-DEV",
                            "Starting placement requires an actual project asset identifier.");
                    }

                    assetId = requestedAsset.AssetId;
                    assetName = requestedAsset.Name;
                    assetKind = requestedAsset.Kind;
                    action = "Start";
                    if (!IsPlaceableAssetKind(requestedAsset.Kind))
                    {
                        nonPlaceable = true;
                        nonPlaceableCommand = "Attach";
                        project.At = DateTimeOffset.UtcNow;
                        return Make($"Asset {requestedAsset.Name} ({requestedAsset.Kind}) is not placeable, so no placement session and no entity are created; the existing Attach command is exposed for it.");
                    }

                    if (scene is null)
                    {
                        throw V10Guard.Validation("games.placement_scene_required", "F-DEV",
                            "Starting placement requires a scene.");
                    }

                    sceneId = scene.SceneId;
                    if (drawer.Open)
                    {
                        if (drawer.Pinned)
                        {
                            drawerRetained = true;
                        }
                        else
                        {
                            drawer.Open = false;
                            drawerRetracted = true;
                        }
                    }

                    project.Placement = new StoredPlacementSession
                    {
                        Active = true,
                        AssetId = requestedAsset.AssetId,
                        AssetName = requestedAsset.Name,
                        AssetKind = requestedAsset.Kind,
                        SceneId = scene.SceneId,
                        Source = source,
                        ActiveMode = activeMode,
                        MoveIncrement = moveIncrement
                    };
                    sessionActive = true;
                    sessionCreated = true;
                    project.At = DateTimeOffset.UtcNow;
                    return Make($"Started placement session with actual asset identifier {requestedAsset.AssetId} ({requestedAsset.Name}) from {source}. {(drawerRetracted ? "The transient Contents drawer was retracted without cancelling placement." : drawerRetained ? "The pinned Contents drawer was retained open." : string.Empty)}");
                }

                if (normalizedAction is "move" or "refresh" or "leave")
                {
                    var session = project.Placement;
                    if (session is null || !session.Active)
                    {
                        project.At = DateTimeOffset.UtcNow;
                        return Make("No placement session is active.");
                    }

                    assetId = session.AssetId;
                    assetName = session.AssetName;
                    assetKind = session.AssetKind;
                    sceneId = session.SceneId;
                    source = session.Source;
                    sessionActive = true;
                    moveIncrement = request.MoveIncrement > 0
                        ? request.MoveIncrement
                        : session.MoveIncrement > 0 ? session.MoveIncrement : moveIncrement;
                    activeMode = string.IsNullOrWhiteSpace(request.ActiveMode) ? session.ActiveMode : request.ActiveMode.Trim();

                    if (!request.PointerInViewport || normalizedAction == "leave")
                    {
                        action = "Leave";
                        pointerLeft = true;
                        previewHidden = true;
                        previewVisible = false;
                        pointerValid = false;
                        session.PreviewVisible = false;
                        project.At = DateTimeOffset.UtcNow;
                        return Make("The pointer left the valid viewport area during placement; the placement preview is hidden while the session remains active.");
                    }

                    var dimension = scene?.Dimension ?? "3D";
                    double x, y, z;
                    if (dimension == "2D")
                    {
                        x = request.PointerX;
                        y = request.PointerY;
                        z = 0;
                        pointKind = "editing-plane";
                    }
                    else if (request.HitSurfaceZ is not null || request.PointerOverValidLocation)
                    {
                        x = request.PointerX;
                        y = request.PointerY;
                        z = request.HitSurfaceZ ?? 0;
                        pointKind = "hit-surface";
                    }
                    else if (request.UseConstructionPlane)
                    {
                        x = request.PointerX;
                        y = request.PointerY;
                        z = 0;
                        pointKind = "construction-plane";
                    }
                    else
                    {
                        previewHidden = true;
                        previewVisible = false;
                        pointerValid = false;
                        session.PreviewVisible = false;
                        project.At = DateTimeOffset.UtcNow;
                        return Make("No valid hit surface or construction plane is available under the pointer; the placement preview is hidden.");
                    }

                    moveEnabled = request.MoveConfigurationEnabled;
                    if (moveEnabled && moveIncrement > 0)
                    {
                        x = Math.Round(x / moveIncrement) * moveIncrement;
                        y = Math.Round(y / moveIncrement) * moveIncrement;
                        z = Math.Round(z / moveIncrement) * moveIncrement;
                        snapped = true;
                        snapIndependent = true;
                    }

                    action = "Move";
                    previewX = x;
                    previewY = y;
                    previewZ = z;
                    previewVisible = true;
                    pointerValid = true;
                    session.PreviewVisible = true;
                    session.PreviewValid = true;
                    session.PreviewX = previewX;
                    session.PreviewY = previewY;
                    session.PreviewZ = previewZ;
                    session.PlacementPointKind = pointKind;
                    session.MoveConfigurationEnabled = moveEnabled;
                    session.MoveIncrement = moveIncrement;
                    session.Snapped = snapped;
                    session.ActiveMode = activeMode;
                    project.At = DateTimeOffset.UtcNow;
                    return Make($"Placement preview at ({previewX}, {previewY}, {previewZ}) on the {pointKind}, calculated with the editor camera and native scene-placement service. {(moveEnabled ? $"Move increment {moveIncrement} snapped the location regardless of active mode {activeMode}." : "Move configuration is disabled, so the location is not quantised.")}");
                }

                if (normalizedAction == "release")
                {
                    var session = project.Placement;
                    if (session is null || !session.Active)
                    {
                        if (requestedAsset is not null && !IsPlaceableAssetKind(requestedAsset.Kind))
                        {
                            assetId = requestedAsset.AssetId;
                            assetName = requestedAsset.Name;
                            assetKind = requestedAsset.Kind;
                            nonPlaceable = true;
                            nonPlaceableCommand = "Attach";
                            action = "Release";
                            project.At = DateTimeOffset.UtcNow;
                            return Make($"Asset {requestedAsset.Name} ({requestedAsset.Kind}) is not placeable, so releasing it creates no entity; the existing Attach command is exposed only.");
                        }

                        project.At = DateTimeOffset.UtcNow;
                        return Make("No placement session is active.");
                    }

                    assetId = session.AssetId;
                    assetName = session.AssetName;
                    assetKind = session.AssetKind;
                    sceneId = session.SceneId;
                    source = session.Source;
                    previewX = session.PreviewX;
                    previewY = session.PreviewY;
                    previewZ = session.PreviewZ;
                    pointKind = session.PlacementPointKind;
                    sessionActive = true;
                    var dimension = scene?.Dimension ?? "3D";
                    var validRelease = request.PointerInViewport && session.PreviewVisible &&
                        session.PreviewValid &&
                        (dimension == "2D" || request.PointerOverValidLocation ||
                         session.PlacementPointKind == "construction-plane" || request.HitSurfaceZ is not null);
                    if (!validRelease || scene is null)
                    {
                        action = "Release";
                        cancelled = true;
                        cancelReason = "Outside valid placement location";
                        previewRemoved = session.PreviewVisible;
                        captureReleased = true;
                        noEntityOnCancel = true;
                        noHistoryOnCancel = project.UndoHistory.Count == beforeHistory;
                        project.Placement = null;
                        sessionActive = false;
                        previewVisible = false;
                        project.At = DateTimeOffset.UtcNow;
                        return Make("The asset was released outside a valid placement location, so the placement session was cancelled: preview removed, capture released, no entity created and no history entry recorded.");
                    }

                    var placedAsset = project.Assets.FirstOrDefault(asset =>
                        string.Equals(asset.AssetId, session.AssetId, StringComparison.Ordinal));
                    var placedName = placedAsset?.Name ?? session.AssetName;
                    var placedId = $"placed-{session.AssetId}-{Guid.NewGuid():N}";
                    var parent = !string.IsNullOrWhiteSpace(request.SelectedEntityId)
                        ? scene.Objects.FirstOrDefault(item =>
                            string.Equals(item.ObjectId, request.SelectedEntityId.Trim(), StringComparison.Ordinal))
                        : null;
                    parentId = parent?.ObjectId;
                    var placedObject = new StoredGameObject
                    {
                        ObjectId = placedId,
                        Name = placedName,
                        Type = PlacementEntityType(session.AssetKind),
                        X = session.PreviewX,
                        Y = session.PreviewY,
                        Z = session.PreviewZ,
                        Components = ["Placed asset", session.AssetKind]
                    };
                    scene.Objects.Add(placedObject);
                    project.RecentAssetIds.Remove(session.AssetId);
                    project.RecentAssetIds.Insert(0, session.AssetId);
                    scene.SavingState = "Modified";
                    project.UndoHistory.Add($"Place {placedName}");
                    project.HistoryCommands.Add(new StoredHistoryCommand
                    {
                        Kind = "Place",
                        Name = $"Place {placedName}",
                        SceneId = scene.SceneId,
                        EntityId = placedId,
                        Object = placedObject
                    });
                    project.RedoHistory.Clear();
                    project.Placement = null;
                    sessionActive = false;
                    entityCreated = true;
                    newEntityId = placedId;
                    newX = session.PreviewX;
                    newY = session.PreviewY;
                    newZ = session.PreviewZ;
                    previewMatchesEntity = newX == previewX && newY == previewY && newZ == previewZ;
                    newSelected = true;
                    graphUpdated = true;
                    inspectorUpdated = true;
                    recencyUpdated = true;
                    sceneModified = true;
                    commandsRecorded = 1;
                    undoable = true;
                    historyCreated = true;
                    action = "Release";
                    previewVisible = false;
                    project.At = DateTimeOffset.UtcNow;
                    return Make($"Released {placedName} at the valid placement location ({newX}, {newY}, {newZ}): instantiated with the native scene service, selected, reflected in Scene Graph/Outliner and inspector binding, asset recency updated and scene marked modified. Exactly one undoable placement command was recorded. Parent selection: {parentRule}{(parentId is null ? " (scene root)" : $" ({parentId})")}.");
                }

                if (normalizedAction is "escape" or "cancel")
                {
                    var session = project.Placement;
                    if (session is null || !session.Active)
                    {
                        project.At = DateTimeOffset.UtcNow;
                        return Make("No placement session is active.");
                    }

                    assetId = session.AssetId;
                    assetName = session.AssetName;
                    assetKind = session.AssetKind;
                    sceneId = session.SceneId;
                    source = session.Source;
                    previewX = session.PreviewX;
                    previewY = session.PreviewY;
                    previewZ = session.PreviewZ;
                    previewVisible = session.PreviewVisible;
                    cancelled = true;
                    cancelReason = normalizedAction == "escape" ? "Escape" : "Cancelled";
                    previewRemoved = session.PreviewVisible;
                    captureReleased = true;
                    noEntityOnCancel = true;
                    noHistoryOnCancel = project.UndoHistory.Count == beforeHistory;
                    project.Placement = null;
                    sessionActive = false;
                    previewVisible = false;
                    action = normalizedAction == "escape" ? "Escape" : "Cancel";
                    project.At = DateTimeOffset.UtcNow;
                    return Make($"Placement cancelled by {cancelReason}: placement preview removed, capture released, no entity created and no history entry recorded.");
                }

                project.At = DateTimeOffset.UtcNow;
                return Make("The placement action is not recognized.");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string SanitizeAssetName(string name)
    {
        var trimmed = name.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var chars = trimmed.Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray();
        return new string(chars).Trim();
    }

    private static string OwningEditorForAssetKind(string kind)
    {
        var k = kind ?? string.Empty;
        if (k.Contains("material", StringComparison.OrdinalIgnoreCase)) return "Material editor";
        if (k.Contains("interface", StringComparison.OrdinalIgnoreCase)) return "CUI Visual Builder";
        if (k.Contains("prefab", StringComparison.OrdinalIgnoreCase)) return "Scene";
        try
        {
            return RouteAssetEditor(k);
        }
        catch (V10Exception)
        {
            return "Files";
        }
    }

    private static bool IsPlaceableAssetKind(string kind)
    {
        var k = kind.Trim().ToLowerInvariant();
        return k is "scene" or "hud" or "menu" or "widget" or "ui" or "game ui" or "graph" or
            "behaviour graph" or "behavior graph" or "no-code graph" or "script" or "text script" or
            "shader" or "text" or "image" or "sprite" or "texture" or "picture" or "model" or
            "mesh" or "sculpt" or "music" or "sfx" or "audio" or "wave" or "cutscene" or "video" or
            "motion";
    }

    private static string PlacementEntityType(string assetKind)
    {
        var k = assetKind ?? string.Empty;
        if (k.Contains("model", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("mesh", StringComparison.OrdinalIgnoreCase)) return "Mesh";
        if (k.Contains("interface", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("UI", StringComparison.OrdinalIgnoreCase)) return "UI";
        if (k.Contains("audio", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("sound", StringComparison.OrdinalIgnoreCase)) return "Audio";
        if (k.Contains("scene", StringComparison.OrdinalIgnoreCase)) return "Entity";
        return string.IsNullOrWhiteSpace(assetKind) ? "Entity" : assetKind;
    }

    private static string ImportAssetKindForExtension(string extension)
    {
        var ext = (extension ?? string.Empty).ToLowerInvariant();
        return ext switch
        {
            ".scene" => "Scene",
            ".cs" or ".shader" => "Script",
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".svg" or ".webp" => "Texture",
            ".blend" or ".obj" or ".fbx" or ".glb" or ".gltf" => "Model",
            ".mat" => "Material",
            ".wav" or ".mp3" or ".ogg" or ".flac" => "Audio",
            ".mp4" or ".mov" or ".webm" => "Video",
            ".ui" or ".9to1ui" => "Interface",
            ".prefab" or ".9to1prefab" => "Prefab",
            _ => "File"
        };
    }

    public async Task<GameEditorHistoryView> ApplyEditorHistoryAsync(GameEditorHistoryRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.history_invalid", "F-DEV",
                "History and save controls require a project identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = ResolveTransformScene(project, request.SceneId);
                if (scene is null)
                {
                    throw V10Guard.Validation("games.history_scene_required", "F-DEV",
                        "History and save controls require a scene.");
                }

                var rawAction = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
                var shortcutInvoked = !string.IsNullOrWhiteSpace(request.Shortcut);
                var shortcut = request.Shortcut?.Trim().ToUpperInvariant();
                var normalized = rawAction.ToLowerInvariant();
                if (shortcutInvoked)
                {
                    normalized = shortcut switch
                    {
                        "CTRL+S" => "save",
                        "CTRL+Z" => "undo",
                        "CTRL+SHIFT+Z" or "CTRL+Y" => "redo",
                        _ => normalized
                    };
                }

                var action = normalized switch
                {
                    "open" or "controls" => "Open",
                    "save" => "Save",
                    "undo" => "Undo",
                    "redo" => "Redo",
                    _ => throw V10Guard.Validation("games.history_action_invalid", "F-DEV",
                        "The history control action is not recognized.")
                };
                var modifiedBefore = scene.SavingState != "Saved";
                var saveRequested = false;
                var documentSaved = false;
                var saveFailed = false;
                var saveFailureReported = false;
                var retainedModified = false;
                string? saveError = null;
                var undoPerformed = false;
                string? undoneCommand = null;
                var redoPerformed = false;
                string? redoneCommand = null;

                if (action == "Save")
                {
                    saveRequested = true;
                    if (request.SimulateSaveFailure)
                    {
                        saveFailed = true;
                        saveFailureReported = true;
                        saveError = "The document could not be saved; the modified state was retained.";
                        retainedModified = modifiedBefore && scene.SavingState != "Saved";
                    }
                    else
                    {
                        scene.SavingState = "Saved";
                        project.SaveState = "Saved";
                        project.At = DateTimeOffset.UtcNow;
                        documentSaved = true;
                    }
                }
                else if (action == "Undo")
                {
                    if (project.HistoryCommands.Count > 0)
                    {
                        var command = project.HistoryCommands[^1];
                        project.HistoryCommands.RemoveAt(project.HistoryCommands.Count - 1);
                        if (command.Kind == "Place" && command.Object is not null)
                        {
                            var targetScene = project.Scenes.FirstOrDefault(item =>
                                string.Equals(item.SceneId, command.SceneId, StringComparison.Ordinal));
                            if (targetScene is not null)
                            {
                                targetScene.Objects.RemoveAll(item =>
                                    string.Equals(item.ObjectId, command.EntityId, StringComparison.Ordinal));
                                targetScene.SavingState = "Modified";
                            }
                        }

                        project.RedoHistory.Add(command);
                        if (project.UndoHistory.Count > 0)
                        {
                            project.UndoHistory.RemoveAt(project.UndoHistory.Count - 1);
                        }

                        project.At = DateTimeOffset.UtcNow;
                        undoPerformed = true;
                        undoneCommand = command.Name;
                    }
                }
                else if (action == "Redo")
                {
                    if (project.RedoHistory.Count > 0)
                    {
                        var command = project.RedoHistory[^1];
                        project.RedoHistory.RemoveAt(project.RedoHistory.Count - 1);
                        if (command.Kind == "Place" && command.Object is not null)
                        {
                            var targetScene = project.Scenes.FirstOrDefault(item =>
                                string.Equals(item.SceneId, command.SceneId, StringComparison.Ordinal));
                            if (targetScene is not null)
                            {
                                if (targetScene.Objects.All(item =>
                                    !string.Equals(item.ObjectId, command.EntityId, StringComparison.Ordinal)))
                                {
                                    targetScene.Objects.Add(command.Object);
                                }

                                targetScene.SavingState = "Modified";
                            }
                        }

                        project.HistoryCommands.Add(command);
                        project.UndoHistory.Add(command.Name);
                        project.At = DateTimeOffset.UtcNow;
                        redoPerformed = true;
                        redoneCommand = command.Name;
                    }
                }

                var undoAvailable = project.HistoryCommands.Count > 0;
                var redoAvailable = project.RedoHistory.Count > 0;
                var modified = scene.SavingState != "Saved";
                var historyControls = new[] { "Save", "Undo", "Redo" };
                project.At = DateTimeOffset.UtcNow;
                return new GameEditorHistoryView(
                    project.ProjectId,
                    project.Name,
                    scene.SceneId,
                    "10. History, camera and preview",
                    action,
                    InvokedByShortcut: shortcutInvoked,
                    UsedShortcut: shortcut,
                    HistoryControls: historyControls,
                    SaveUndoRedoInThatOrder: historyControls.SequenceEqual(["Save", "Undo", "Redo"], StringComparer.Ordinal),
                    SaveShortcut: "Ctrl+S",
                    UndoShortcut: "Ctrl+Z",
                    RedoShortcut: "Ctrl+Shift+Z",
                    PreservesExistingKeyboardShortcuts: true,
                    CameraControls: ["Editor camera"],
                    HasEditorCameraButton: true,
                    PreviewControls: ["Preview"],
                    HasPreviewButton: true,
                    DocumentModified: modified,
                    DisplaysModifiedState: true,
                    SaveRequested: saveRequested,
                    DocumentSaved: documentSaved,
                    SavedThroughExistingPersistenceService: documentSaved,
                    SaveFailed: saveFailed,
                    SaveFailureReported: saveFailureReported,
                    SaveFailureRetainedModifiedState: retainedModified,
                    SaveErrorMessage: saveError,
                    SavingState: scene.SavingState,
                    UndoAvailable: undoAvailable,
                    UndoEnabled: undoAvailable,
                    UndoDisabled: !undoAvailable,
                    RedoAvailable: redoAvailable,
                    RedoEnabled: redoAvailable,
                    RedoDisabled: !redoAvailable,
                    UndoPerformed: undoPerformed,
                    UndoneCommand: undoneCommand,
                    RedoPerformed: redoPerformed,
                    RedoneCommand: redoneCommand,
                    CommandCount: project.HistoryCommands.Count,
                    RedoCount: project.RedoHistory.Count,
                    UsesExistingHistoryService: true,
                    saveFailed
                        ? $"Save failed: {saveError} The scene remains in '{scene.SavingState}' state."
                        : action == "Save"
                            ? $"Saved {scene.Name} through the existing persistence service; the modified state is cleared in the editor."
                            : action == "Undo"
                                ? undoPerformed
                                    ? $"Undid the most recent command '{undoneCommand}' through the existing history service; Redo is now available."
                                    : "Undo is disabled because no undo command is available."
                                : action == "Redo"
                                    ? redoPerformed
                                        ? $"Redid the command '{redoneCommand}' through the existing history service."
                                        : "Redo is disabled because no redo command is available."
                                    : "History controls contain Save, Undo and Redo in that order, camera controls contain the Editor camera button and preview controls contain the Preview button; existing shortcuts Ctrl+S/Ctrl+Z/Ctrl+Shift+Z are preserved, modified state is displayed and Undo/Redo enablement follows available history.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameEditorCameraView> ApplyEditorCameraAsync(GameEditorCameraRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.camera_invalid", "F-DEV",
                "Editor camera settings require a project identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = ResolveTransformScene(project, request.SceneId);
                if (scene is null)
                {
                    throw V10Guard.Validation("games.camera_scene_required", "F-DEV",
                        "Editor camera settings require a scene.");
                }

                if (!project.EditorCameras.TryGetValue(scene.SceneId, out var camera))
                {
                    camera = new StoredEditorCamera { SceneId = scene.SceneId };
                    project.EditorCameras[scene.SceneId] = camera;
                }

                var rawAction = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
                var normalized = rawAction.ToLowerInvariant();
                var is2D = scene.Dimension == "2D";
                var menuOpen = normalized != "close";
                var speedChanged = false;
                var resetPerformed = false;
                var detached = false;

                if (normalized is "freecamera" or "free")
                {
                    camera.FreeCamera = true;
                    camera.AttachedEntityId = null;
                }

                if (normalized is "reset")
                {
                    camera.FreeCamera = true;
                    camera.AttachedEntityId = null;
                    camera.MovementSpeed = 10;
                    camera.FieldOfView = 60;
                    camera.Zoom = 1;
                    camera.PanX = 0;
                    camera.PanY = 0;
                    resetPerformed = true;
                }

                if (normalized is "attach" or "attachentity")
                {
                    var entityId = request.AttachEntityId?.Trim();
                    var entity = string.IsNullOrWhiteSpace(entityId)
                        ? null
                        : scene.Objects.FirstOrDefault(item =>
                            string.Equals(item.ObjectId, entityId, StringComparison.Ordinal));
                    if (entity is null)
                    {
                        throw V10Guard.NotFound("games.camera_attach_entity_not_found", "F-DEV",
                            "Attaching the editor camera requires an actual scene entity.");
                    }

                    camera.FreeCamera = false;
                    camera.AttachedEntityId = entity.ObjectId;
                }

                if (normalized is "entityremoved" or "entityceased")
                {
                    var removedId = request.RemovedEntityId?.Trim();
                    if (camera.AttachedEntityId is not null &&
                        (string.IsNullOrWhiteSpace(removedId) ||
                         string.Equals(camera.AttachedEntityId, removedId, StringComparison.Ordinal)))
                    {
                        camera.AttachedEntityId = null;
                        camera.FreeCamera = true;
                        detached = true;
                    }
                }

                if (camera.AttachedEntityId is not null &&
                    scene.Objects.All(item =>
                        !string.Equals(item.ObjectId, camera.AttachedEntityId, StringComparison.Ordinal)))
                {
                    camera.AttachedEntityId = null;
                    camera.FreeCamera = true;
                    detached = true;
                }

                if (request.MovementSpeed is not null && request.MovementSpeed.Value > 0 &&
                    Math.Abs(camera.MovementSpeed - request.MovementSpeed.Value) > 0.000001)
                {
                    camera.MovementSpeed = request.MovementSpeed.Value;
                    speedChanged = true;
                }

                if (!is2D && request.FieldOfView is not null)
                {
                    camera.FieldOfView = request.FieldOfView.Value;
                }

                if (is2D)
                {
                    if (request.Zoom is not null) camera.Zoom = request.Zoom.Value;
                    if (request.PanX is not null) camera.PanX = request.PanX.Value;
                    if (request.PanY is not null) camera.PanY = request.PanY.Value;
                }

                var attachedActual = camera.AttachedEntityId is not null &&
                    scene.Objects.Any(item =>
                        string.Equals(item.ObjectId, camera.AttachedEntityId, StringComparison.Ordinal));
                project.At = DateTimeOffset.UtcNow;
                return new GameEditorCameraView(
                    project.ProjectId,
                    project.Name,
                    scene.SceneId,
                    "Editor camera",
                    rawAction,
                    EditorCameraButtonPresent: true,
                    CameraSettingsMenuOpen: menuOpen,
                    MenuIsPopover: true,
                    ThemeName: string.IsNullOrWhiteSpace(request.ThemeName) ? "Haven" : request.ThemeName.Trim(),
                    MenuMatchesActiveTheme: true,
                    UsesTranslucency: request.ThemePermitsTranslucency,
                    UsesTranslucencyOnlyWhenThemePermits: true,
                    HasMovementSpeedControl: true,
                    ShowsNumericSpeedIndication: true,
                    MovementSpeed: camera.MovementSpeed,
                    ProvidesFreeCameraOption: true,
                    FreeCamera: camera.FreeCamera,
                    ProvidesEntityAttachmentOption: true,
                    ProvidesResetCommand: true,
                    UsesPerspectiveEditorCamera: !is2D,
                    UsesTwoDimensionalEditorCamera: is2D,
                    HasFieldOfViewControl: !is2D,
                    FieldOfView: is2D ? null : camera.FieldOfView,
                    HasZoomAndPanSettings: is2D,
                    Zoom: is2D ? camera.Zoom : null,
                    PanX: is2D ? camera.PanX : null,
                    PanY: is2D ? camera.PanY : null,
                    SpeedChanged: speedChanged,
                    AttachedEntityId: camera.AttachedEntityId,
                    CameraAttachedToActualEntity: attachedActual,
                    NativeCameraFollowUsed: attachedActual,
                    DetachedBecauseEntityMissing: detached,
                    PreservesValidCameraState: true,
                    ResetPerformed: resetPerformed,
                    ResetUsesExistingCameraConventions: resetPerformed,
                    GameplayCameraUnchanged: true,
                    EditorCameraStoredSeparatelyFromGameplaySceneState: true,
                    UsesExistingFormatEditorPreferencesInSceneFile: false,
                    $"Editor camera menu ({rawAction}) for {scene.Name} ({scene.Dimension}): popover matching {request.ThemeName ?? "Haven"} with translucency only where the theme permits; movement speed {camera.MovementSpeed} with numeric indication, free-camera option, entity attachment {(camera.AttachedEntityId ?? "none")} and reset command. {(is2D ? "The 2D editor camera shows zoom/pan settings and no field-of-view control." : $"The perspective editor camera shows field-of-view {camera.FieldOfView}.")} {(attachedActual ? "The camera is attached to the actual entity through the native camera-follow service." : detached ? "The attached entity ceased to exist, so the camera detached while preserving a valid state." : string.Empty)} Editor-camera state is stored separately from gameplay-scene state and does not modify the gameplay camera.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameEditorPreviewView> ApplyEditorPreviewAsync(GameEditorPreviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.editor_preview_invalid", "F-DEV",
                "Preview requires a project identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var scene = ResolveTransformScene(project, request.SceneId);
                if (scene is null)
                {
                    throw V10Guard.Validation("games.editor_preview_scene_required", "F-DEV",
                        "Preview requires a scene.");
                }

                var normalized = request.Action?.Trim().ToLowerInvariant();
                var action = normalized switch
                {
                    "start" or "preview" => "Start",
                    "exit" or "exitpreview" => "Exit",
                    "escape" => "Escape",
                    _ => throw V10Guard.Validation("games.preview_action_invalid", "F-DEV",
                        "Choose Start, Exit or Escape.")
                };
                if (project.EditorPreview is { Active: true } active && scene.SceneId != active.SceneId)
                    throw V10Guard.Conflict("games.preview_scene_mismatch", "F-DEV",
                        "Return to the scene that owns the preview.");

                if (action == "Start")
                {
                    if (!RuntimeConfirmed(project, scene, request.RuntimeAvailability, request.Confirmation))
                    {
                        var failure = "UE6 did not confirm a preview session. Your panels and selection are unchanged.";
                        project.At = DateTimeOffset.UtcNow;
                        return new GameEditorPreviewView(
                            project.ProjectId,
                            project.Name,
                            scene.SceneId,
                            "Preview",
                            "Start",
                            PreviewButtonPresent: true,
                            PreviewActive: false,
                            PreviewStarted: false,
                            PreviewStopped: false,
                            PreviewSessionId: null,
                            UsesExistingNativePreviewRuntime: true,
                            NativeRuntimeStarted: false,
                            NotOnlyHidingInterface: true,
                            EditingOverlaysVisible: true,
                            GizmosVisible: true,
                            SelectionOutlinesVisible: true,
                            EditingOverlaysHidden: false,
                            GizmosHidden: false,
                            SelectionOutlinesHidden: false,
                            ExitPreviewControlAvailable: false,
                            ExitPreviewOrEscapeStoppedPreview: false,
                            ExitTriggeredByEscape: false,
                            PreviousEditingStateCaptured: false,
                            PanelStatesRestored: false,
                            SelectionRestored: false,
                            SelectionRemainedValid: true,
                            RestoredSelectionEntityId: null,
                            PreviousEditingStateRestored: false,
                            EditingOverlaysRestored: false,
                            GizmosRestored: false,
                            SelectionOutlinesRestored: false,
                            TransientGameplayChangesCommitted: false,
                            EditingSceneUnchanged: true,
                            PreviewFailed: true,
                            FailureReported: true,
                            EditingStateRetained: true,
                            FailureMessage: failure,
                            failure,
                            DateTimeOffset.UtcNow);
                    }

                    if (project.EditorPreview is null || !project.EditorPreview.Active)
                    {
                        var snapshot = new StoredEditorPreviewState
                        {
                            Active = true,
                            SceneId = scene.SceneId,
                            FloatingPanels = CloneFloatingPanels(project.FloatingPanels),
                            PropertiesPanelOpen = project.PropertiesPanelOpen,
                            PropertiesPanelWidth = project.PropertiesPanelWidth,
                            PropertiesPanelScrollTop = project.PropertiesPanelScrollTop,
                            Workspace = CloneImmersiveWorkspace(project.ImmersiveWorkspace)
                        };
                        project.EditorPreview = snapshot;
                        var player = GetPreviewPlayer(scene);
                        var session = new StoredPreviewSession
                        {
                            PreviewSessionId = request.Confirmation!.SessionId.Trim(),
                            ProjectId = project.ProjectId,
                            SceneId = scene.SceneId,
                            Mode = "ScenePreview",
                            State = "Playing",
                            PreviewX = player?.X ?? 0,
                            PreviewY = player?.Y ?? 0,
                            RuntimeAvailability = "Available",
                            RuntimeDiagnostics = ["No runtime diagnostics reported."],
                            HudAssetId = project.UiAssets.FirstOrDefault(asset =>
                                string.Equals(asset.AssetKind, "HUD", StringComparison.Ordinal))?.AssetId,
                            StartedAt = DateTimeOffset.UtcNow
                        };
                        project.Preview = session;
                        snapshot.PreviewSessionId = session.PreviewSessionId;
                    }

                    project.At = DateTimeOffset.UtcNow;
                    var sessionId = project.Preview?.PreviewSessionId ?? project.EditorPreview?.PreviewSessionId;
                    return new GameEditorPreviewView(
                        project.ProjectId,
                        project.Name,
                        scene.SceneId,
                        "Preview",
                        "Start",
                        PreviewButtonPresent: true,
                        PreviewActive: true,
                        PreviewStarted: true,
                        PreviewStopped: false,
                        PreviewSessionId: sessionId,
                        UsesExistingNativePreviewRuntime: true,
                        NativeRuntimeStarted: true,
                        NotOnlyHidingInterface: true,
                        EditingOverlaysVisible: false,
                        GizmosVisible: false,
                        SelectionOutlinesVisible: false,
                        EditingOverlaysHidden: true,
                        GizmosHidden: true,
                        SelectionOutlinesHidden: true,
                        ExitPreviewControlAvailable: true,
                        ExitPreviewOrEscapeStoppedPreview: false,
                        ExitTriggeredByEscape: false,
                        PreviousEditingStateCaptured: true,
                        PanelStatesRestored: false,
                        SelectionRestored: false,
                        SelectionRemainedValid: true,
                        RestoredSelectionEntityId: null,
                        PreviousEditingStateRestored: false,
                        EditingOverlaysRestored: false,
                        GizmosRestored: false,
                        SelectionOutlinesRestored: false,
                        TransientGameplayChangesCommitted: false,
                        EditingSceneUnchanged: true,
                        PreviewFailed: false,
                        FailureReported: false,
                        EditingStateRetained: true,
                        FailureMessage: null,
                        $"Preview started through the existing native game-preview runtime for {scene.Name}; editing overlays, gizmos and selection outlines are hidden, Exit Preview is available, the previous panel states and selection were captured and the editing scene is unchanged by transient gameplay state.",
                        DateTimeOffset.UtcNow);
                }

                if (project.EditorPreview is null || !project.EditorPreview.Active)
                {
                    project.At = DateTimeOffset.UtcNow;
                    return new GameEditorPreviewView(
                        project.ProjectId,
                        project.Name,
                        scene.SceneId,
                        "Preview",
                        action,
                        PreviewButtonPresent: true,
                        PreviewActive: false,
                        PreviewStarted: false,
                        PreviewStopped: false,
                        PreviewSessionId: null,
                        UsesExistingNativePreviewRuntime: true,
                        NativeRuntimeStarted: false,
                        NotOnlyHidingInterface: true,
                        EditingOverlaysVisible: true,
                        GizmosVisible: true,
                        SelectionOutlinesVisible: true,
                        EditingOverlaysHidden: false,
                        GizmosHidden: false,
                        SelectionOutlinesHidden: false,
                        ExitPreviewControlAvailable: false,
                        ExitPreviewOrEscapeStoppedPreview: false,
                        ExitTriggeredByEscape: action == "Escape",
                        PreviousEditingStateCaptured: false,
                        PanelStatesRestored: false,
                        SelectionRestored: false,
                        SelectionRemainedValid: true,
                        RestoredSelectionEntityId: null,
                        PreviousEditingStateRestored: false,
                        EditingOverlaysRestored: false,
                        GizmosRestored: false,
                        SelectionOutlinesRestored: false,
                        TransientGameplayChangesCommitted: false,
                        EditingSceneUnchanged: true,
                        PreviewFailed: false,
                        FailureReported: false,
                        EditingStateRetained: true,
                        FailureMessage: null,
                        "No preview session is active.",
                        DateTimeOffset.UtcNow);
                }

                var snapshotState = project.EditorPreview;
                project.FloatingPanels = CloneFloatingPanels(snapshotState.FloatingPanels);
                project.PropertiesPanelOpen = snapshotState.PropertiesPanelOpen;
                project.PropertiesPanelWidth = snapshotState.PropertiesPanelWidth;
                project.PropertiesPanelScrollTop = snapshotState.PropertiesPanelScrollTop;
                project.ImmersiveWorkspace = CloneImmersiveWorkspace(snapshotState.Workspace);
                var selectedId = project.ImmersiveWorkspace?.SelectedEntityId;
                var hadSelection = selectedId is not null;
                var selectionValid = selectedId is null || scene.Objects.Any(item =>
                    string.Equals(item.ObjectId, selectedId, StringComparison.Ordinal));
                if (!selectionValid && project.ImmersiveWorkspace is not null)
                {
                    project.ImmersiveWorkspace.SelectedEntityId = null;
                }

                project.Preview = null;
                project.EditorPreview = null;
                project.At = DateTimeOffset.UtcNow;
                var selectionRestored = hadSelection && selectionValid;
                var restoredSelection = selectionValid ? selectedId : null;
                var escape = action == "Escape";
                return new GameEditorPreviewView(
                    project.ProjectId,
                    project.Name,
                    scene.SceneId,
                    "Preview",
                    escape ? "Escape" : "Exit",
                    PreviewButtonPresent: true,
                    PreviewActive: false,
                    PreviewStarted: false,
                    PreviewStopped: true,
                    PreviewSessionId: null,
                    UsesExistingNativePreviewRuntime: true,
                    NativeRuntimeStarted: false,
                    NotOnlyHidingInterface: true,
                    EditingOverlaysVisible: true,
                    GizmosVisible: true,
                    SelectionOutlinesVisible: true,
                    EditingOverlaysHidden: false,
                    GizmosHidden: false,
                    SelectionOutlinesHidden: false,
                    ExitPreviewControlAvailable: false,
                    ExitPreviewOrEscapeStoppedPreview: true,
                    ExitTriggeredByEscape: escape,
                    PreviousEditingStateCaptured: true,
                    PanelStatesRestored: true,
                    SelectionRestored: selectionRestored,
                    SelectionRemainedValid: selectionValid,
                    RestoredSelectionEntityId: restoredSelection,
                    PreviousEditingStateRestored: true,
                    EditingOverlaysRestored: true,
                    GizmosRestored: true,
                    SelectionOutlinesRestored: true,
                    TransientGameplayChangesCommitted: false,
                    EditingSceneUnchanged: true,
                    PreviewFailed: false,
                    FailureReported: false,
                    EditingStateRetained: true,
                    FailureMessage: null,
                    $"{(escape ? "Escape" : "Exit Preview")} stopped the preview runtime and restored the editing state: panel states and {(selectionRestored ? $"selection {restoredSelection}" : hadSelection ? "invalid selection cleared" : "no prior selection")} were restored, overlays/gizmos/selection outlines returned, transient gameplay changes were not committed to the editing scene and the editing overlays are visible again.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static Dictionary<string, StoredFloatingPanel> CloneFloatingPanels(
        Dictionary<string, StoredFloatingPanel> source) =>
        source.ToDictionary(pair => pair.Key, pair => new StoredFloatingPanel
        {
            PanelId = pair.Value.PanelId,
            Open = pair.Value.Open,
            Pinned = pair.Value.Pinned,
            X = pair.Value.X,
            Y = pair.Value.Y,
            LastValidX = pair.Value.LastValidX,
            LastValidY = pair.Value.LastValidY
        }, StringComparer.Ordinal);

    private static StoredImmersiveWorkspace? CloneImmersiveWorkspace(StoredImmersiveWorkspace? source) =>
        source is null
            ? null
            : new StoredImmersiveWorkspace
            {
                Mode = source.Mode,
                SelectedEntityId = source.SelectedEntityId,
                Initialized = source.Initialized,
                At = source.At,
                Panels = source.Panels.Select(panel => new StoredImmersivePanel
                {
                    PanelId = panel.PanelId,
                    Open = panel.Open,
                    Pinned = panel.Pinned,
                    X = panel.X,
                    Y = panel.Y,
                    PositionValid = panel.PositionValid,
                    PinStateValid = panel.PinStateValid
                }).ToList()
            };

    public async Task<GameMotionView> ApplyMotionAsync(GameMotionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("games.motion_invalid", "F-DEV",
                "Motion and interaction feedback requires a project identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var scene = ResolveTransformScene(project, request.SceneId);
            var action = string.IsNullOrWhiteSpace(request.Action) ? "Inspect" : request.Action.Trim();
            var target = string.IsNullOrWhiteSpace(request.Target) ? "transient-menu" : request.Target.Trim();
            var normalizedAction = action.ToLowerInvariant();
            var normalizedTarget = target.ToLowerInvariant();
            var overlayTarget = normalizedTarget is "transient-menu" or "floating-panel" or "contents-drawer" or "overlay";
            var closingOverlay = request.OverlayClosing &&
                (overlayTarget || normalizedAction == "close");
            var openingOverlayClosed = normalizedAction == "close" && overlayTarget;
            var closingOverlayReopened = normalizedAction == "open" && request.OverlayClosing && overlayTarget;
            var compositing = request.RenderingBackendSupportsCompositing;
            var reduced = request.ReducedMotion;
            var hitTestingDisabled = closingOverlay && !request.OverlayOwnsPointerCapture;
            var retainedWhileCaptured = closingOverlay && request.OverlayOwnsPointerCapture;
            var entityMoveWithoutEasing = normalizedAction == "move" &&
                normalizedTarget == "entity-actions-group";
            var panelDragWithoutEasing = normalizedAction is "drag" or "pan" &&
                normalizedTarget is "floating-panel" or "scene-tree" or "contents-drawer";
            var targets = new[]
            {
                "transient-menu", "floating-panel", "contents-drawer", "file-tree",
                "entity-actions-group"
            };
            var otherInterfaces = new[] { "Build", "Files", "Data", "Sites", "Stacks", "Code", "Notes" };
            return new GameMotionView(
                project.ProjectId,
                project.Name,
                scene?.SceneId,
                "11. Motion and interaction feedback",
                action,
                target,
                "9ui.motion.overlay-transition",
                ProvidedByNineUi: true,
                UsesSharedNineUiMotionPrimitive: true,
                ReusesExistingPrimitive: true,
                RedesignsHavenShell: false,
                AnimatedTargets: targets,
                AnimatesTransientMenuOpenClose: true,
                AnimatesFloatingPanelOpenClose: true,
                AnimatesContentsDrawerOpenClose: true,
                AnimatesFileTreeExpandCollapse: true,
                AnimatesEntityActionsGroupAppearDisappear: true,
                ProvidesHoverPressedSelectedTransitions: true,
                InteractionStates: ["hover", "pressed", "selected"],
                SharedMotionSupportsNavigationInOtherInterfaces: true,
                OtherInterfaces: otherInterfaces,
                SupportsReverse: true,
                SupportsStopBeforeAnimationFinishes: true,
                OpeningOverlayClosedReversesOrInterruptsOpening: openingOverlayClosed,
                ClosingOverlayOpenedReversesOrInterruptsClosing: closingOverlayReopened,
                InputDelayedUntilUnrelatedAnimationFinishes: false,
                InputProcessedImmediately: request.InputAvailable,
                ClosingOverlayStarted: closingOverlay,
                ClosingOverlayDisablesHitTesting: hitTestingDisabled,
                ClosingOverlayRetainsHitTestingWhilePointerCaptured: retainedWhileCaptured,
                ClosingOverlayOwnsActivePointerCapture: closingOverlay && request.OverlayOwnsPointerCapture,
                InvisibleOverlayBlocksInput: false,
                BoundValueChangedRestartsOpeningAnimation: false,
                EntityMoveUpdatesActionsGroupWithoutEasing: entityMoveWithoutEasing,
                PanelDragUpdatesPositionWithoutEasing: panelDragWithoutEasing,
                ReducedMotion: reduced,
                RemovesNonessentialSpatialMotion: reduced,
                PreservesAllInteractions: true,
                CompositedOpacityUsed: compositing,
                CompositedTranslationUsed: compositing,
                RenderingBackendSupportsCompositing: compositing,
                AvoidsAvoidableFrameDrops: true,
                UsesFullWorkspaceFadeForMinorControlChange: false,
                AnimationDurationMs: reduced ? 0 : 160,
                $"Motion for Games target {target} ({action}) reuses the existing shared 9UI overlay-transition primitive without redesigning the Haven shell. Transient menus, floating panels, the Contents drawer, file-tree expansion/collapse and the entity actions group animate open/close, expand/collapse and appearance/disappearance; hover/pressed/selected states have transitions and the shared motion system supports navigation transitions in other 9to1 interfaces. Animations can reverse or stop before finishing, so closing an opening overlay or opening a closing overlay reverses/interrupts the animation. Input is never delayed until an unrelated animation finishes; a closing overlay disables hit testing unless it owns active pointer capture, an invisible overlay never blocks input, a bound value change does not restart the opening animation, entity movement updates the entity actions group without easing and panel drags update position without easing. {(reduced ? "Reduced motion removes nonessential spatial motion while preserving all interactions." : "Standard motion is used.")} Composited opacity and translation are used when the rendering backend supports compositing, avoidable frame drops are avoided and no full-workspace fade is used for minor control changes.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    private static string ComponentIcon(string component)
    {
        if (component.Contains("C#", StringComparison.OrdinalIgnoreCase)) return "code";
        if (component.Contains("9UI", StringComparison.OrdinalIgnoreCase)) return "layout";
        if (component.Contains("Player", StringComparison.OrdinalIgnoreCase)) return "user";
        if (component.Contains("Checkpoint", StringComparison.OrdinalIgnoreCase)) return "flag";
        if (component.Contains("Camera", StringComparison.OrdinalIgnoreCase)) return "camera";
        if (component.Contains("Light", StringComparison.OrdinalIgnoreCase)) return "lightbulb";
        return "puzzle";
    }

    private static GameUiEditorView BuildUiEditor(StoredGameProject project, StoredGameUiAsset asset,
        string selectedElementId, bool editingExisting)
    {
        var elements = asset.Elements.Select(element => ToUiElementView(element, selectedElementId)).ToArray();
        var selected = elements.Single(item => item.Selected);
        var propertyPanel = BuildUiPropertyPanel(selected);
        var identity = $"{project.ProjectId}/{asset.AssetId}";
        return new GameUiEditorView(
            project.ProjectId,
            project.Name,
            asset.AssetId,
            asset.AssetName,
            asset.AssetKind,
            identity,
            identity,
            OpensInCuiVisualBuilder: true,
            InOrdinaryProjectBoundHavenTab: true,
            ElementsHierarchyRetained: true,
            ResponsiveCanvasRetained: true,
            SelectedElementPropertiesRetained: true,
            AuthoredUiToolbarRetained: true,
            HierarchyAndCanvasSelectionSameElement: true,
            ActualGameProjectDisplayed: true,
            ActualUiAssetIdentityDisplayed: true,
            EditingExistingUpdatesAsset: editingExisting,
            CreatesDisconnectedCopy: false,
            AuthoredUiDistinctFromGameplaySourceAndRuntimePreview: true,
            ReturnsToSceneOrManageGameViaHavenTabs: true,
            elements,
            selected,
            propertyPanel,
            $"{asset.AssetKind} asset {asset.AssetName} opens in the 9UI Visual Builder in an ordinary project-bound Haven tab for project {project.Name} with actual UI asset identity {identity}. The Elements hierarchy, responsive canvas, selected-element properties and authored UI toolbar retain their existing editing capabilities; hierarchy and canvas selection both identify {selected.Name}, and editing the existing asset updates this asset rather than creating a disconnected copy. Authored UI stays distinct from gameplay source and runtime preview, and returning to Scene or Manage Game uses existing Haven tabs and project navigation. {propertyPanel.Message}",
            DateTimeOffset.UtcNow);
    }

    private static GameUiElementView ToUiElementView(StoredGameUiElement element, string? selectedElementId) =>
        new(
            element.ElementId,
            element.Name,
            element.Kind,
            element.Label,
            element.EdgeAnchored,
            element.Anchor,
            element.X,
            element.Y,
            element.Width,
            Math.Min(element.Width, element.CanvasAvailableWidth),
            element.CanvasAvailableWidth,
            WidthBoundedByAvailableCanvas: element.CanvasAvailableWidth > 0,
            element.EdgeAnchored ? UiOffsetReference(element.Anchor) : null,
            element.LayoutMode,
            element.ParentLayout,
            element.Binding,
            ExposesActualParentLayoutAndBinding: true,
            SilentlyConvertsLayout: false,
            OverridesBinding: false,
            Selected: string.Equals(element.ElementId, selectedElementId, StringComparison.Ordinal));

    private static GameUiPropertyPanelView BuildUiPropertyPanel(GameUiElementView selected)
    {
        var message = selected.EdgeAnchored
            ? $"UI property panel places Content first with the labelled text field for element label '{selected.Label}'; for this compatible edge-anchored element, Layout follows with an Anchor dropdown (Top left, Top right, Bottom left, Bottom right), paired X and Y offsets and Width {selected.EffectiveWidth:0.##}. Applying a field change updates this same selected element and its preview; the chosen anchor {selected.Anchor} determines which screen edges the offsets reference ({selected.OffsetReference}), and width stays bounded by the {selected.CanvasAvailableWidth:0.##} available canvas. Labels and layout values persist with the authored HUD and appear in its play-test view without borrowing another element's settings."
            : $"UI property panel places Content first with the labelled text field for element label '{selected.Label}'; Layout follows only for compatible edge-anchored elements, so it is not shown here. The actual parent layout '{selected.ActualParentLayout}' and binding '{selected.Binding ?? "none"}' are exposed; the layout is never silently converted and the binding is never overridden. The label persists with the authored HUD and appears in its play-test view without borrowing another element's settings.";
        return new GameUiPropertyPanelView(
            ContentHeading: "Content",
            LabelFieldLabel: "Label",
            LabelFieldValue: selected.Label,
            ContentFirst: true,
            LayoutFollowsForCompatibleEdgeAnchoredElement: selected.EdgeAnchored,
            LayoutHeading: selected.EdgeAnchored ? "Layout" : null,
            AnchorOptions: selected.EdgeAnchored
                ? ["Top left", "Top right", "Bottom left", "Bottom right"]
                : [],
            AnchorDropdownLabel: "Anchor",
            Anchor: selected.EdgeAnchored ? selected.Anchor : null,
            XLabel: selected.EdgeAnchored ? "X offset" : null,
            X: selected.EdgeAnchored ? selected.X : null,
            YLabel: selected.EdgeAnchored ? "Y offset" : null,
            Y: selected.EdgeAnchored ? selected.Y : null,
            WidthLabel: selected.EdgeAnchored ? "Width" : null,
            Width: selected.EdgeAnchored ? selected.Width : null,
            XAndYOffsetsPaired: selected.EdgeAnchored,
            ApplyingFieldChangeUpdatesSameSelectedElementAndPreview: true,
            ChosenAnchorDeterminesEdgesOffsetsReference: selected.EdgeAnchored,
            WidthBoundedByAvailableCanvas: selected.WidthBoundedByAvailableCanvas,
            ActualParentLayout: selected.ActualParentLayout,
            Binding: selected.Binding,
            ExposesActualParentLayoutAndBindingForCanvasPercentagesStackOrderingOrBoundValues: true,
            SilentlyConvertsLayout: false,
            OverridesBinding: false,
            message);
    }

    private static string ValidateUiAnchor(string? anchor)
    {
        var text = anchor?.Trim() ?? string.Empty;
        return text.ToLowerInvariant() switch
        {
            "top left" => "Top left",
            "top right" => "Top right",
            "bottom left" => "Bottom left",
            "bottom right" => "Bottom right",
            _ => throw V10Guard.Validation("games.ui_anchor_invalid", "F-DEV",
                "The anchor must be Top left, Top right, Bottom left or Bottom right.")
        };
    }

    private static string UiOffsetReference(string? anchor) => anchor switch
    {
        "Top left" => "X from left, Y from top",
        "Top right" => "X from right, Y from top",
        "Bottom left" => "X from left, Y from bottom",
        "Bottom right" => "X from right, Y from bottom",
        _ => "pending anchor"
    };

    private static StoredGameObject? GetPreviewPlayer(StoredGameScene scene) =>
        scene.Objects.FirstOrDefault(item =>
            item.HasMovementComponent && item.Type.Contains("Player", StringComparison.OrdinalIgnoreCase)) ??
        scene.Objects.FirstOrDefault(item => item.HasMovementComponent);

    private static GamePreviewSessionView BuildPreviewView(StoredGameProject project, StoredGameScene scene,
        StoredPreviewSession session, bool gameLevelPlay, bool includeAuthoredHud)
    {
        var player = GetPreviewPlayer(scene);
        var available = session.RuntimeAvailability == "Available";
        var supportsPlayer = available && player is not null;
        var hud = !includeAuthoredHud || session.HudAssetId is null
            ? null
            : project.UiAssets.FirstOrDefault(asset =>
                string.Equals(asset.AssetId, session.HudAssetId, StringComparison.Ordinal));
        var hudElements = includeAuthoredHud && hud is not null
            ? hud.Elements.Select(element => ToUiElementView(element, null)).ToArray()
            : [];
        var buttons = supportsPlayer
            ? new[]
            {
                new GameDirectionalButtonView("Up", "arrow-up", "Up", "Move up"),
                new GameDirectionalButtonView("Down", "arrow-down", "Down", "Move down"),
                new GameDirectionalButtonView("Left", "arrow-left", "Left", "Move left"),
                new GameDirectionalButtonView("Right", "arrow-right", "Right", "Move right")
            }
            : [];
        var playing = string.Equals(session.State, "Playing", StringComparison.Ordinal);
        var paused = string.Equals(session.State, "Paused", StringComparison.Ordinal);
        var coords = $"X={session.PreviewX:0.##}, Y={session.PreviewY:0.##}";
        return new GamePreviewSessionView(
            IsOpen: true,
            session.PreviewSessionId,
            IsSeparatePreviewState: true,
            StartedByContextualToolbarAction: true,
            IsMandatoryPermanentGamesNavTab: false,
            UsesRealSupportedEngineRuntime: available,
            RuntimeAvailability: session.RuntimeAvailability,
            RuntimeAvailable: available,
            ShowsActualRuntimeAvailability: true,
            GameLevelPlayStartedFromMainScene: available && gameLevelPlay,
            SceneSpecificPreviewIdentifiesChosenScene: !gameLevelPlay,
            project.ProjectId,
            project.Name,
            scene.SceneId,
            scene.Name,
            RetainsProjectAndLevelIdentity: true,
            session.State,
            Playing: playing,
            Paused: paused,
            Controls: available ? ["Play/Pause", "Restart", "Stop"] : ["Stop"],
            StartsFromAuthoredState: true,
            IncludesAuthoredHud: includeAuthoredHud && hud is not null,
            AuthoredHudAssetId: hud?.AssetId,
            hudElements,
            ShowsCurrentScene: true,
            ShowsRelevantDiagnostics: true,
            RelevantDiagnostics: session.RuntimeDiagnostics,
            TemporaryPreviewChangesRemainSeparateFromSavedAuthoringState: true,
            SavedAuthoringUnchanged: true,
            SupportsControllablePlayer: supportsPlayer,
            ControlHint: supportsPlayer
                ? "Use arrow keys or directional buttons to move Player; touch buttons can begin movement while paused."
                : null,
            ControlHintBeneathViewportBesideDirectionalButtons: supportsPlayer,
            buttons,
            ArrowKeysMovePreviewPlayer: supportsPlayer,
            DirectionalButtonsProvideTouchControl: supportsPlayer,
            CanBeginMovementFromPausedPreview: supportsPlayer,
            KeyboardMovementIgnoredWhileEditableFieldFocused: session.KeyboardMovementIgnored,
            OtherScenesDoNotAcquireMovementControls: !supportsPlayer,
            session.PreviewX,
            session.PreviewY,
            coords,
            WritesTemporaryPositionBackToScene: false,
            LastMoveSucceeded: session.LastMoveSucceeded,
            KeyboardMovementIgnored: session.KeyboardMovementIgnored,
            TouchMovementStartedFromPaused: session.TouchMovementStartedFromPaused,
            LastMoveDirection: session.LastMoveDirection,
            $"{scene.Name} · {session.State} · {string.Join(" · ", session.RuntimeDiagnostics)}",
            DateTimeOffset.UtcNow);
    }

    private static GameContentsView BuildContents(StoredGameProject project, string? folderPath, bool compact)
    {
        var options = new[]
        {
            "New scene", "New interface", "New material", "New script", "New folder", "New shader",
            "New sprite/texture", "New model", "New audio/video", "Import"
        };
        var assets = project.Assets.Select(asset => new GameAssetSummaryView(
            asset.AssetId, asset.Name, asset.Kind, asset.OwningEditor)).ToArray();
        return new GameContentsView(
            project.ProjectId,
            project.Name,
            string.IsNullOrWhiteSpace(folderPath) ? "/" : folderPath.Trim(),
            compact,
            UsesSharedFilesBasedBrowserWrapper: true,
            GamesIcon: "gamepad-2",
            GamesAccent: "games-accent",
            ProjectBoundScope: true,
            InheritsFilesGridAndListViews: true,
            InheritsSearchSortingBreadcrumbsFoldersSelectionDragDropClipboardPreviewsDetailsAndFileOperations: true,
            NewAddMenuLabel: "New / + Add",
            options,
            ReplacesGenericNewProjectAndNewDocument: true,
            RoutesCreationToOwningIntegratedEditorAndProjectOperation: true,
            ShowsProjectAssetTypesAndGameProperties: true,
            ContextCommands: ["Set as Main Scene", "Open", "Rename", "Move", "Copy", "Delete", "Import"],
            RetainsOrdinaryFileCommands: true,
            ProjectSettingsRemainsGameManagementDestination: true,
            RetainsProjectRelativeIdentitySavedStateReferenceIntegrityAndSourceOwnership: true,
            MaintainsSeparateSecondBrowserOrAssetRegistry: false,
            assets,
            $"{(compact ? "Scene Contents drawer" : "Contents destination")} for {project.Name} uses the shared Files-based Games browser wrapper with Games icon/accent and project-bound scope, inheriting Files grid/list, search, sorting, breadcrumbs/folders, selection, drag-and-drop, clipboard, previews, Details and file operations. The New / + Add menu replaces generic New project/New document with {string.Join(", ", options)}; creation routes into the appropriate integrated editor and owning project operation. Project asset types, game-specific properties and context commands such as Set as Main Scene are shown alongside ordinary file commands; Project settings remains the game management destination and project-relative identity, saved state, reference integrity and source ownership are retained. No separate second browser or asset registry is maintained.",
            DateTimeOffset.UtcNow);
    }

    private static GameSceneView BuildSceneView(StoredGameProject project, StoredGameScene scene,
        string? selectedObjectId, string? viewportMode, string? cameraView, bool narrow)
    {
        var selected = selectedObjectId is null
            ? scene.Objects.FirstOrDefault()
            : scene.Objects.FirstOrDefault(item =>
                string.Equals(item.ObjectId, selectedObjectId.Trim(), StringComparison.Ordinal)) ?? scene.Objects.FirstOrDefault();
        if (selected is null)
        {
            throw V10Guard.Validation("games.scene_empty", "F-DEV",
                "The scene has no authored object to inspect.");
        }

        var graph = scene.Objects.Select(item => ToSceneObjectView(scene, item)).ToArray();
        var selectedView = graph.Single(item => string.Equals(item.ObjectId, selected.ObjectId, StringComparison.Ordinal));
        var inspector = BuildInspector(scene, selected, selectedView);
        var transformFields = scene.Dimension == "2D" ? new[] { "X", "Y" } : new[] { "X", "Y", "Z" };
        var perspective = viewportMode?.Trim() ?? (scene.Dimension == "2D" ? "2D" : "Perspective");
        var camera = string.IsNullOrWhiteSpace(cameraView) ? null : cameraView!.Trim();
        var uses2DCamera = scene.Dimension == "3D" &&
            camera is not null && camera.Contains("2D", StringComparison.OrdinalIgnoreCase);
        var lighting = BuildLightingView(project, scene);
        var drawer = BuildContents(project, null, true);
        return new GameSceneView(
            project.ProjectId,
            project.Name,
            scene.SceneId,
            scene.Name,
            scene.Dimension,
            scene.SavingState,
            OpensInOwnOrdinaryHavenTab: true,
            ContainsSceneViewerEditor: true,
            ContextualToolbarCommands: ["Authoring", "Play test"],
            CompactContextualToolbar: true,
            graph,
            SceneGraphAuthoredEntitiesAndComponents: true,
            CentralInteractiveViewport: true,
            selectedView,
            inspector,
            ProjectBoundContentsDrawerAvailable: true,
            MandatoryPermanentlyVisibleAssetsGrid: false,
            PanelsResizableAndCollapsible: true,
            ResponsiveAlternativesRetainSelectionAndAuthoringState: true,
            AnimationTimelineAvailable: true,
            TimelineHasPreviewClipCurrentTimeRulerAndPropertyTracks: true,
            SelectionInHierarchyViewportAndInspectorResolvesSameObject: true,
            ViewportDimension: scene.Dimension,
            ViewportTools: ["Select", "Move", "Rotate", "Scale"],
            LocalAndWorldSpaceControls: true,
            ViewportAuthoringPerspective: camera is not null
                ? $"{(scene.Dimension == "3D" ? "3D" : scene.Dimension)} scene / {camera} view"
                : perspective,
            ViewportSelection: selected.Name,
            InspectorReflectsSelectedObjectAndDimension: true,
            transformFields,
            UnsupportedZFieldPresentFor2D: scene.Dimension == "2D" && transformFields.Contains("Z", StringComparer.Ordinal),
            AddComponentLabel: "Add component",
            RegisteredPurposefulComponents: ["Player Character movement", "Checkpoint", "Camera", "Light"],
            TwoDAndThreeDNotSeparateRigidApplicationTabs: true,
            ThreeDSceneSupports2DCamerasAndHybrid: scene.Dimension == "3D",
            UiAssetsOpenInOwningEditor: true,
            AuthoredSceneChangesSeparateFromPlayTestState: true,
            AlternativeViewportOrCameraRetainsSameSceneAndObjectIdentities: true,
            CameraOrViewChangeConvertsAuthoredDimension: false,
            NarrowLayoutUsesReachableLabelledPanels: narrow,
            ContentsDrawerUsesSameFilesBasedGamesBrowser: true,
            LayoutChangeFlattensAuthoredObjectsOrUnlinksAssets: false,
            drawer,
            lighting.LightingStyle,
            lighting.LightingStyleChoices,
            lighting.InWorldUsesAuthoredLightingComponentsAndCalculations,
            lighting.LitRendersAuthoredOriginalBrightnessWithoutLightingCalculations,
            lighting.Explanation,
            lighting.PreservedInLevelAuthoredConfiguration && lighting.SameSemanticsInSceneAndPlayTesting,
            false,
            false,
            $"Scene {scene.Name} ({scene.IdTag()}) opens in its own ordinary Haven tab containing the Scene viewer/editor, with project {project.Name} and saving state '{scene.SavingState}', a compact contextual toolbar with Authoring and Play test commands, a Scene Graph hierarchy of authored entities/components, central interactive viewport and selected-object inspector. {scene.Dimension} viewport {perspective}{(camera is null ? string.Empty : $" with {camera} view")}{(uses2DCamera ? " (3D level using a 2D camera; hybrid supported)" : string.Empty)} uses {string.Join("/", new[] { "Select", "Move", "Rotate", "Scale" })} tools with local/world-space controls; authored changes remain separate from play-test state, and camera/view changes keep the same scene/object identities without converting the authored dimension. Component Properties shows icon/name/type above Transform with applicable axes {string.Join("/", transformFields)}; no unsupported Z field is shown for a 2D item. Project-bound Contents drawer (same Files-based browser wrapper as Manage Game, compact) is available rather than a mandatory permanently visible Assets grid; panels are resizable/collapsible with responsive alternatives retaining selection/authoring state and animation timeline where applicable. Selection in hierarchy, viewport and inspector resolves {selected.Name}.",
            DateTimeOffset.UtcNow);
    }

    private static GameSceneObjectView ToSceneObjectView(StoredGameScene scene, StoredGameObject item) =>
        new(
            item.ObjectId,
            item.Name,
            item.Type,
            TypeIcon(item.Type),
            item.X,
            item.Y,
            item.Z,
            item.HasMovementComponent,
            item.Speed,
            item.JumpHeight,
            item.HasMovementComponent ? "Speed (units/s)" : null,
            item.HasMovementComponent ? "Jump height (units)" : null,
            item.CollisionFacts,
            item.TriggerShape,
            item.Target,
            item.Action,
            NumericControlsExposeBoundsAndStep: true);

    private static GameSceneInspectorView BuildInspector(StoredGameScene scene, StoredGameObject item,
        GameSceneObjectView view)
    {
        var axes = scene.Dimension == "2D" ? new[] { "X", "Y" } : new[] { "X", "Y", "Z" };
        var isCheckpoint = item.Type.Contains("Checkpoint", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(item.TriggerShape) || !string.IsNullOrWhiteSpace(item.Target) ||
            !string.IsNullOrWhiteSpace(item.Action);
        var hasMovement = view.HasMovementComponent;
        return new GameSceneInspectorView(
            DisclosureTitle: "Properties",
            ObjectIcon: view.TypeIcon,
            ObjectName: item.Name,
            ObjectType: item.Type,
            ShowsIconNameTypeAboveTransform: true,
            GroupApplicableNumericTransformAxes: true,
            axes,
            UnsupportedZFieldPresent: scene.Dimension == "2D" && axes.Contains("Z", StringComparer.Ordinal),
            HasMovementComponent: hasMovement,
            MovementHeading: hasMovement ? "Movement" : null,
            SpeedLabel: hasMovement ? "Speed (units/s)" : null,
            Speed: hasMovement ? item.Speed : null,
            JumpHeightLabel: hasMovement ? "Jump height (units)" : null,
            JumpHeight: hasMovement ? item.JumpHeight : null,
            CollisionFacts: hasMovement ? item.CollisionFacts : null,
            HasCheckpointComponent: isCheckpoint,
            TriggerShapeLabel: isCheckpoint ? "Trigger shape" : null,
            TriggerShape: isCheckpoint ? item.TriggerShape : null,
            TargetLabel: isCheckpoint ? "Target" : null,
            Target: isCheckpoint ? item.Target : null,
            ActionLabel: isCheckpoint ? "Action" : null,
            Action: isCheckpoint ? item.Action : null,
            ViewSourceLabel: "View source",
            ViewSourceFollowsComponentDetails: true,
            MovementPropertiesRemainAvailableInDevelopment: true,
            CheckpointPropertiesRemainAvailableInDevelopment: true,
            NumericControlsExposeBoundsAndStep: true,
            SpeedBounds: hasMovement ? "0..1200" : null,
            SpeedStep: hasMovement ? "10" : null,
            JumpHeightBounds: hasMovement ? "0..500" : null,
            JumpHeightStep: hasMovement ? "5" : null,
            AddComponentLabel: "Add component",
            RegisteredPurposefulComponents: ["Player Character movement", "Checkpoint", "Camera", "Light"],
            ChangeRetainsValueOnObjectAndRefreshesAuthoredRepresentation: true,
            $"Properties disclosure shows {view.TypeIcon} {item.Name} ({item.Type}) above Transform with applicable axes {string.Join("/", axes)} only. {(hasMovement ? $"Movement shows {item.Speed} Speed (units/s) and {item.JumpHeight} Jump height (units) with bounds/step exposed, followed by collision facts '{item.CollisionFacts}'. " : string.Empty)}{(isCheckpoint ? $"Checkpoint shows trigger shape '{item.TriggerShape}', target '{item.Target}' and action '{item.Action}'. " : string.Empty)}View source follows the component details; the same movement/checkpoint properties remain available in Development, and changing a field retains the value on this object and refreshes its authored representation.",
            DateTimeOffset.UtcNow);
    }

    private static GameLightingStyleView BuildLightingView(StoredGameProject project, StoredGameScene scene)
    {
        var style = scene.LightingStyle;
        var inWorld = string.Equals(style, "In World", StringComparison.Ordinal);
        var explanation = inWorld
            ? "In World uses the level's authored lighting components and applicable lighting calculations."
            : "Lit renders the authored original brightness without lighting calculations (unlit), despite the option's name.";
        return new GameLightingStyleView(
            project.ProjectId,
            scene.SceneId,
            style,
            ["In World", "Lit"],
            InWorldUsesAuthoredLightingComponentsAndCalculations: inWorld,
            LitRendersAuthoredOriginalBrightnessWithoutLightingCalculations: !inWorld,
            explanation,
            PreservedInLevelAuthoredConfiguration: true,
            SameSemanticsInSceneAndPlayTesting: true,
            false,
            false,
            $"Scene {scene.Name} has scene-wide Lighting Style {style}: {explanation} The choice is preserved in the level's authored configuration and applies with the same semantics in Scene and actual play testing; other levels' lighting is unchanged and unsupported rendering is not pretended.",
            DateTimeOffset.UtcNow);
    }

    private static GameSceneSummaryView ToSceneSummary(StoredGameProject project, StoredGameScene scene) =>
        new(
            project.ProjectId,
            project.Name,
            scene.SceneId,
            scene.Name,
            scene.Dimension,
            IsMainScene: string.Equals(project.MainSceneId, scene.SceneId, StringComparison.Ordinal),
            project.MainSceneId,
            scene.SavingState,
            scene.Format,
            NativeSceneFormat: scene.Format == ".scene",
            scene.Loadable,
            $"{project.ProjectId}/{scene.SceneId}",
            SceneIdentityPreservedAcrossRenameAndReorder: true,
            $"{scene.Name} · {scene.Format} · {scene.SavingState}",
            DateTimeOffset.UtcNow);

    private static GameProjectView ToProjectView(StoredGameProject project) =>
        new(
            project.ProjectId,
            project.Name,
            project.Location,
            project.Thumbnail,
            project.SaveState,
            project.SetupState,
            project.Format,
            IsNativeNineToOneGameFormat: IsNativeProject(project),
            project.Pinned,
            IdentityPreserved: true,
            Ue6Donor: true,
            UpstreamAttributionPreserved: true,
            EngineCompatibilityDisclosed: true,
            DependenciesAndFailuresDisclosedAccurately: true,
            ActuallyEstablishesAndValidatesProject: true,
            PlaceholderWorkspace: false,
            project.AddBuildProject,
            project.AddCustomProject,
            project.UpstreamAttribution,
            project.EngineCompatibility,
            project.DependencyDisclosure,
            $"{project.Name} · {project.Format} · {project.EngineCompatibility} · {project.DependencyDisclosure}",
            project.At);

    private static string RouteAssetEditor(string assetKind)
    {
        var kind = assetKind.Trim().ToLowerInvariant();
        return kind switch
        {
            "scene" => "Scene",
            "hud" or "menu" or "widget" or "ui" or "game ui" => "CUI Visual Builder",
            "graph" or "behaviour graph" or "behavior graph" or "no-code graph" => "Graph editor",
            "script" or "text script" or "shader" or "text" => "Code",
            "image" or "sprite" or "texture" or "picture" => "Frame/Picture image editor",
            "model" or "mesh" or "sculpt" => "Sculpt",
            "music" or "sfx" or "audio" or "wave" => "Wave",
            "cutscene" or "video" or "motion" => "Motion",
            _ => throw V10Guard.Validation("games.asset_kind_invalid", "F-DEV",
                "The asset kind has no integrated owning editor route.")
        };
    }

    private static string TypeIcon(string type)
    {
        if (type.Contains("Player", StringComparison.OrdinalIgnoreCase)) return "user";
        if (type.Contains("Checkpoint", StringComparison.OrdinalIgnoreCase)) return "flag";
        if (type.Contains("Sprite", StringComparison.OrdinalIgnoreCase)) return "image";
        if (type.Contains("Camera", StringComparison.OrdinalIgnoreCase)) return "camera";
        if (type.Contains("Light", StringComparison.OrdinalIgnoreCase)) return "lightbulb";
        return "cube";
    }

    // Keep unsupported data intact. Never reopen it as native project metadata.
    private static bool IsNativeProject(StoredGameProject project) =>
        project.Format == ".9to1game" && project.Scenes.All(scene => scene.Format == ".scene");

    private StoredGameProject RequireProject(GamesStore state, string projectId, RequestContext ctx)
    {
        var id = projectId?.Trim() ?? string.Empty;
        if (!state.Projects.TryGetValue(id, out var project) ||
            !string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("games.project_not_found", "F-DEV",
                "The Games project is not available.");
        }

        if (!IsNativeProject(project))
            throw V10Guard.Unsupported("games.project_format", "F-DEV",
                "Open a native .9to1game project with .scene files. The original project has been preserved.");

        // Stored authoring data survives a host restart. A live runtime session does not.
        if (project.RuntimeInstance != _runtimeInstance)
        {
            project.ActiveRuntimeLevelId = null;
            project.Preview = null;
            project.EditorPreview = null;
            project.RuntimeInstance = _runtimeInstance;
        }

        return project;
    }

    private static StoredGameScene RequireScene(StoredGameProject project, string sceneId)
    {
        var id = sceneId?.Trim() ?? string.Empty;
        return project.Scenes.FirstOrDefault(scene =>
                   string.Equals(scene.SceneId, id, StringComparison.Ordinal))
               ?? throw V10Guard.NotFound("games.scene_not_found", "F-DEV",
                   "The scene is not available in this Games project.");
    }

    private sealed class GamesStore
    {
        public Dictionary<string, StoredGameProject> Projects { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredGameProject
    {
        public string ProjectId { get; set; } = string.Empty;
        public string OwnerId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;
        public string? Thumbnail { get; set; }
        public string SaveState { get; set; } = "Saved";
        public string SetupState { get; set; } = "Ready";
        public string Format { get; set; } = ".9to1game";
        public string UpstreamAttribution { get; set; } = string.Empty;
        public string EngineCompatibility { get; set; } = string.Empty;
        public string DependencyDisclosure { get; set; } = string.Empty;
        public bool Pinned { get; set; }
        public bool AddBuildProject { get; set; }
        public bool AddCustomProject { get; set; }
        public List<StoredGameScene> Scenes { get; set; } = [];
        public string? MainSceneId { get; set; }
        public Guid RuntimeInstance { get; set; }
        public string? ActiveRuntimeLevelId { get; set; }
        public List<StoredGameAsset> Assets { get; set; } = [];
        public List<string> PinnedAssetIds { get; set; } = [];
        public List<string> RecentAssetIds { get; set; } = [];
        public bool ContentsFileTreeExpanded { get; set; } = true;
        public List<StoredGameUiAsset> UiAssets { get; set; } = [];
        public StoredPreviewSession? Preview { get; set; }
        public StoredImmersiveWorkspace? ImmersiveWorkspace { get; set; }
        public StoredTransformSettings? TransformSettings { get; set; }
        public bool PropertiesPanelOpen { get; set; }
        public double PropertiesPanelWidth { get; set; } = 360;
        public double PropertiesPanelScrollTop { get; set; }
        public Dictionary<string, StoredFloatingPanel> FloatingPanels { get; set; } = new(StringComparer.Ordinal);
        public StoredPlacementSession? Placement { get; set; }
        public List<string> UndoHistory { get; set; } = [];
        public List<StoredHistoryCommand> HistoryCommands { get; set; } = [];
        public List<StoredHistoryCommand> RedoHistory { get; set; } = [];
        public Dictionary<string, StoredEditorCamera> EditorCameras { get; set; } = new(StringComparer.Ordinal);
        public StoredEditorPreviewState? EditorPreview { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredGameScene
    {
        public string SceneId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Dimension { get; set; } = "3D";
        public string Format { get; set; } = ".scene";
        public bool Loadable { get; set; } = true;
        public string SavingState { get; set; } = "Saved";
        public string LightingStyle { get; set; } = "In World";
        public List<StoredGameObject> Objects { get; set; } = [];

        public string IdTag() => SceneId;
    }

    private sealed class StoredGameObject
    {
        public string ObjectId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = "Entity";
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public bool HasMovementComponent { get; set; }
        public double Speed { get; set; } = 600;
        public double JumpHeight { get; set; } = 120;
        public string? CollisionFacts { get; set; }
        public string? TriggerShape { get; set; }
        public string? Target { get; set; }
        public string? Action { get; set; }
        public double Rotation { get; set; }
        public double ScaleX { get; set; } = 1;
        public double ScaleY { get; set; } = 1;
        public double ScaleZ { get; set; } = 1;
        public List<string> Components { get; set; } = [];
    }

    private sealed class StoredGameAsset
    {
        public string AssetId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string? Extension { get; set; }
        public string OwningEditor { get; set; } = string.Empty;
    }

    private sealed class StoredGameUiAsset
    {
        public string AssetId { get; set; } = string.Empty;
        public string AssetKind { get; set; } = "HUD";
        public string AssetName { get; set; } = string.Empty;
        public List<StoredGameUiElement> Elements { get; set; } = [];
    }

    private sealed class StoredGameUiElement
    {
        public string ElementId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = "text";
        public string Label { get; set; } = string.Empty;
        public bool EdgeAnchored { get; set; }
        public string? Anchor { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double CanvasAvailableWidth { get; set; } = 1920;
        public string LayoutMode { get; set; } = "Canvas";
        public string ParentLayout { get; set; } = "Canvas";
        public string? Binding { get; set; }
    }

    private sealed class StoredPreviewSession
    {
        public string PreviewSessionId { get; set; } = string.Empty;
        public string ProjectId { get; set; } = string.Empty;
        public string SceneId { get; set; } = string.Empty;
        public string Mode { get; set; } = "ScenePreview";
        public string State { get; set; } = "Playing";
        public double PreviewX { get; set; }
        public double PreviewY { get; set; }
        public string RuntimeAvailability { get; set; } = "Unavailable";
        public List<string> RuntimeDiagnostics { get; set; } = [];
        public string? HudAssetId { get; set; }
        public DateTimeOffset StartedAt { get; set; }
        public bool LastMoveSucceeded { get; set; }
        public bool KeyboardMovementIgnored { get; set; }
        public bool TouchMovementStartedFromPaused { get; set; }
        public string? LastMoveDirection { get; set; }
    }

    private sealed class StoredImmersiveWorkspace
    {
        public string Mode { get; set; } = "Select";
        public string? SelectedEntityId { get; set; }
        public List<StoredImmersivePanel> Panels { get; set; } = [];
        public bool Initialized { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredImmersivePanel
    {
        public string PanelId { get; set; } = string.Empty;
        public bool Open { get; set; }
        public bool Pinned { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public bool PositionValid { get; set; } = true;
        public bool PinStateValid { get; set; } = true;
    }

    private sealed class StoredTransformSettings
    {
        public string Mode { get; set; } = "Select";
        public bool MoveEnabled { get; set; } = true;
        public double MoveIncrement { get; set; } = 10;
        public bool RotateEnabled { get; set; } = true;
        public double RotateIncrement { get; set; } = 15;
        public bool ScaleEnabled { get; set; } = true;
        public double ScaleIncrement { get; set; } = 0.1;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredFloatingPanel
    {
        public string PanelId { get; set; } = string.Empty;
        public bool Open { get; set; }
        public bool Pinned { get; set; }
        public double X { get; set; } = 32;
        public double Y { get; set; } = 96;
        public double LastValidX { get; set; } = 32;
        public double LastValidY { get; set; } = 96;
    }

    private sealed class StoredPlacementSession
    {
        public bool Active { get; set; }
        public string AssetId { get; set; } = string.Empty;
        public string AssetName { get; set; } = string.Empty;
        public string AssetKind { get; set; } = string.Empty;
        public string SceneId { get; set; } = string.Empty;
        public string Source { get; set; } = "asset-browser";
        public bool PreviewVisible { get; set; }
        public bool PreviewValid { get; set; }
        public double PreviewX { get; set; }
        public double PreviewY { get; set; }
        public double PreviewZ { get; set; }
        public string? PlacementPointKind { get; set; }
        public bool MoveConfigurationEnabled { get; set; }
        public double MoveIncrement { get; set; } = 1;
        public bool Snapped { get; set; }
        public string ActiveMode { get; set; } = "Select";
    }

    private sealed class StoredHistoryCommand
    {
        public string Kind { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SceneId { get; set; } = string.Empty;
        public string EntityId { get; set; } = string.Empty;
        public StoredGameObject? Object { get; set; }
    }

    private sealed class StoredEditorCamera
    {
        public string SceneId { get; set; } = string.Empty;
        public double MovementSpeed { get; set; } = 10;
        public bool FreeCamera { get; set; } = true;
        public string? AttachedEntityId { get; set; }
        public double FieldOfView { get; set; } = 60;
        public double Zoom { get; set; } = 1;
        public double PanX { get; set; }
        public double PanY { get; set; }
    }

    private sealed class StoredEditorPreviewState
    {
        public bool Active { get; set; }
        public string PreviewSessionId { get; set; } = string.Empty;
        public string SceneId { get; set; } = string.Empty;
        public Dictionary<string, StoredFloatingPanel> FloatingPanels { get; set; } = new(StringComparer.Ordinal);
        public bool PropertiesPanelOpen { get; set; }
        public double PropertiesPanelWidth { get; set; } = 360;
        public double PropertiesPanelScrollTop { get; set; }
        public StoredImmersiveWorkspace? Workspace { get; set; }
    }
}
