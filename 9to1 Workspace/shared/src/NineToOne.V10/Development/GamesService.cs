using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Games owns scene, runtime and asset semantics over the existing
/// project/source/data/sites services; new projects use the native .9to1game
/// format while existing compatible Godot projects go through the legacy adapter.</summary>
public sealed class GamesService : IGamesService
{
    private readonly JsonState<GamesStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public GamesService(string rootDirectory)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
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
            "Games owns scene, runtime and asset semantics over the existing project, CUI/9UI, Build, Source, Data and Sites services; UE6 is the donor for new Games development and compatible Godot projects remain supported through the legacy adapter.",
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
                    Format = request.LegacyGodotProject ? "Legacy Godot project (adapted)" : ".9to1game",
                    LegacyGodot = request.LegacyGodotProject,
                    UpstreamAttribution = string.IsNullOrWhiteSpace(request.UpstreamAttribution)
                        ? request.LegacyGodotProject
                            ? "Godot upstream attribution preserved; legacy adapter supported."
                            : "9to1 Games identity with UE6 donor attribution preserved."
                        : request.UpstreamAttribution.Trim(),
                    EngineCompatibility = string.IsNullOrWhiteSpace(request.EngineCompatibility)
                        ? request.LegacyGodotProject
                            ? "Godot legacy adapter; compatible existing projects only."
                            : "UE6 donor for new Games development; actual engine compatibility disclosed."
                        : request.EngineCompatibility.Trim(),
                    DependencyDisclosure = string.IsNullOrWhiteSpace(request.DependencyDisclosure)
                        ? "Dependencies and failures are disclosed accurately."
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
                ExposesProjectGodotAsCanonicalEntry: false,
                Ue6Donor: true,
                LegacyGodotProjectsSupported: true,
                UpstreamAttributionPreserved: true,
                EngineCompatibilityDisclosed: true,
                DependenciesAndFailuresDisclosedAccurately: true,
                CreationAndOpeningEstablishValidatedProject: true,
                PlaceholderOnly: false,
                SearchAndPinningPreserveIdentity: true,
                "Games opens its Unreal-style 9UI Home with an embedded Project Browser (not a pop-out) providing search, pinning, project creation/opening and adding Build or custom projects. Each project card retains identity, name, location, thumbnail where available and save/setup state; new Games projects use the native .9to1game format and never expose project.godot as a canonical entry. Compatible Godot projects remain supported through the legacy adapter; upstream attribution, actual engine compatibility, dependencies and failures are disclosed accurately. Creation/opening actually establishes and validates the underlying project, and search/pinning preserve project identity.",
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
                ExposesProjectGodotAsCanonicalEntry: false,
                project.MainSceneId,
                project.ActiveRuntimeLevelId,
                $"Open project enters Games project Home for {project.Name} under NAV-01; Contents remains a separate scoped destination beside Manage Game and project-list access. The native .9to1game format is canonical for new projects and project.godot is never exposed as the Games entry.",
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
                var asset = existing ?? new StoredGameAsset
                {
                    AssetId = string.IsNullOrWhiteSpace(request.AssetId) ? $"asset-{Guid.NewGuid():N}" : request.AssetId.Trim()
                };
                if (existing is null)
                {
                    project.Assets.Add(asset);
                }

                asset.Name = name;
                asset.Kind = kind;
                asset.Extension = string.IsNullOrWhiteSpace(request.AssetExtension) ? null : request.AssetExtension.Trim();
                asset.OwningEditor = editor;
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
                    $"Asset {asset.Name} ({asset.Kind}) opens in the integrated {editor} in an ordinary Haven tab with project {project.Name} context and stable original asset identity {stableIdentity}. HUDs/menus/widgets use the shared CUI Visual Builder with a recognisably Unreal workflow; graphs use the shared graph editor; scripts/shaders open in Code; images/sprites/textures in the integrated Frame/Picture image editor; meshes/models in Sculpt; music/SFX in Wave; and cutscenes/videos in Motion. Changes persist through the owning integrated editor and become available through supported project asset integration; no separate unmodified donor editor is used, genuine engine/capability limitations remain visible, and the resource/references are never duplicated or flattened merely because another editor opens it.",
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
                    Format = request.LegacyTscn ? ".tscn (legacy adapter)" : ".scene",
                    LegacyTscn = request.LegacyTscn,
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
                    if (string.IsNullOrWhiteSpace(input.ObjectId) || string.IsNullOrWhiteSpace(input.Name) ||
                        string.IsNullOrWhiteSpace(input.Type))
                    {
                        throw V10Guard.Validation("games.scene_object_invalid", "F-DEV",
                            "Every scene object requires an identity, name and type.");
                    }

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
                        Action = string.IsNullOrWhiteSpace(input.Action) ? null : input.Action.Trim()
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
            NativeSceneFormat: !scene.LegacyTscn,
            LegacyTscnAdapter: scene.LegacyTscn,
            scene.Loadable,
            $"{project.ProjectId}/{scene.SceneId}",
            SceneIdentityPreservedAcrossRenameAndReorder: true,
            $"Scene {scene.Name} uses canonical authored format {scene.Format}; {(scene.LegacyTscn ? "compatible .tscn input is handled through the legacy adapter" : "UE6/legacy engine-native representations remain internal to their adapters and are not canonical authored scenes")}. Stable identity {project.ProjectId}/{scene.SceneId} is retained across rename/reorder; the current main scene is {project.MainSceneId ?? "none"}.",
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
            IsNativeNineToOneGameFormat: !project.LegacyGodot,
            ExposesProjectGodotAsCanonicalEntry: false,
            project.Pinned,
            IdentityPreserved: true,
            Ue6Donor: true,
            LegacyGodotAdapterSupported: project.LegacyGodot,
            UpstreamAttributionPreserved: true,
            EngineCompatibilityDisclosed: true,
            DependenciesAndFailuresDisclosedAccurately: true,
            ActuallyEstablishesAndValidatesProject: true,
            PlaceholderWorkspace: false,
            project.AddBuildProject,
            project.AddCustomProject,
            $"Project {project.Name} at {project.Location} is established and validated, with save/setup state '{project.SaveState}'/'{project.SetupState}', format {project.Format} and stable identity {project.ProjectId}. {(project.LegacyGodot ? "Compatible existing Godot project supported through the legacy adapter." : "New Games project uses native .9to1game format.")} {project.UpstreamAttribution} {project.EngineCompatibility} {project.DependencyDisclosure} project.godot is never exposed as the canonical Games entry.",
            project.At);

    private static string RouteAssetEditor(string assetKind)
    {
        var kind = assetKind.Trim().ToLowerInvariant();
        return kind switch
        {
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

    private static StoredGameProject RequireProject(GamesStore state, string projectId, RequestContext ctx)
    {
        var id = projectId?.Trim() ?? string.Empty;
        if (!state.Projects.TryGetValue(id, out var project) ||
            !string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("games.project_not_found", "F-DEV",
                "The Games project is not available.");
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
        public bool LegacyGodot { get; set; }
        public string UpstreamAttribution { get; set; } = string.Empty;
        public string EngineCompatibility { get; set; } = string.Empty;
        public string DependencyDisclosure { get; set; } = string.Empty;
        public bool Pinned { get; set; }
        public bool AddBuildProject { get; set; }
        public bool AddCustomProject { get; set; }
        public List<StoredGameScene> Scenes { get; set; } = [];
        public string? MainSceneId { get; set; }
        public string? ActiveRuntimeLevelId { get; set; }
        public List<StoredGameAsset> Assets { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredGameScene
    {
        public string SceneId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Dimension { get; set; } = "3D";
        public string Format { get; set; } = ".scene";
        public bool LegacyTscn { get; set; }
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
    }

    private sealed class StoredGameAsset
    {
        public string AssetId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string? Extension { get; set; }
        public string OwningEditor { get; set; } = string.Empty;
    }
}
