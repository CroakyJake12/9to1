namespace NineToOne.V10.Contracts;

/// <summary>Games Home/project browser, Manage Game and Contents, scenes and
/// main scene/Level.Load, integrated asset routing, Scene editor/viewport/
/// components/Contents drawer and scene Lighting Style.</summary>
public sealed record GamesSectionRequest();

public sealed record GamesCapabilityOwnerView(
    string CapabilityId,
    string Label,
    string OwnerService,
    bool Registered);

public sealed record GamesSectionView(
    string SectionId,
    string Title,
    string Introduction,
    IReadOnlyList<GamesCapabilityOwnerView> Capabilities,
    bool GamesOwnsSceneRuntimeAndAssetSemantics,
    bool ReusesHomeNav01AndUiBuildEditing,
    bool EveryNamedCapabilityHasRegisteredOwner,
    bool IntroducesUnregisteredCompetingCapability,
    bool IntroducesCompetingAuthority,
    string Message,
    DateTimeOffset At);

public sealed record GameProjectCreateRequest(
    string Name,
    string Location,
    string? Thumbnail = null,
    bool LegacyGodotProject = false,
    string? UpstreamAttribution = null,
    string? EngineCompatibility = null,
    string? DependencyDisclosure = null,
    bool ProjectValidated = true,
    bool UnderlyingProjectEstablished = true,
    bool PlaceholderWorkspace = false,
    bool AddBuildProject = false,
    bool AddCustomProject = false);

public sealed record GameProjectView(
    string ProjectId,
    string Name,
    string Location,
    string? Thumbnail,
    string SaveState,
    string SetupState,
    string ProjectFormat,
    bool IsNativeNineToOneGameFormat,
    bool ExposesProjectGodotAsCanonicalEntry,
    bool Pinned,
    bool IdentityPreserved,
    bool Ue6Donor,
    bool LegacyGodotAdapterSupported,
    bool UpstreamAttributionPreserved,
    bool EngineCompatibilityDisclosed,
    bool DependenciesAndFailuresDisclosedAccurately,
    bool ActuallyEstablishesAndValidatesProject,
    bool PlaceholderWorkspace,
    bool AddBuildProject,
    bool AddCustomProject,
    string Message,
    DateTimeOffset At);

public sealed record GameProjectPinRequest(
    string ProjectId);

public sealed record GameHomeRequest(
    string? Search = null);

public sealed record GameHomeView(
    bool IsUnrealStyleCuiHome,
    bool PerGamesUe607,
    bool EmbeddedProjectBrowser,
    bool ProvidesPopoutWindow,
    string? Search,
    bool PinningProvided,
    bool ProjectCreationAndOpeningProvided,
    bool AddBuildOrCustomProjectsProvided,
    IReadOnlyList<GameProjectView> ProjectCards,
    string? PinnedProjectId,
    bool OpenProjectEntersProjectHome,
    string ProjectHomeNavigationId,
    bool ContentsIsSeparateScopedDestination,
    string NativeProjectFormat,
    bool ExposesProjectGodotAsCanonicalEntry,
    bool Ue6Donor,
    bool LegacyGodotProjectsSupported,
    bool UpstreamAttributionPreserved,
    bool EngineCompatibilityDisclosed,
    bool DependenciesAndFailuresDisclosedAccurately,
    bool CreationAndOpeningEstablishValidatedProject,
    bool PlaceholderOnly,
    bool SearchAndPinningPreserveIdentity,
    string Message,
    DateTimeOffset At);

public sealed record GameProjectOpenRequest(
    string ProjectId);

public sealed record GameProjectHomeView(
    bool IsOpen,
    string ProjectId,
    string ProjectName,
    string ProjectHomeHeading,
    string NavigationId,
    bool ContentsIsSeparateScopedDestination,
    string ContentsDestinationLabel,
    string ManageGameDestinationLabel,
    bool ProjectListAccessAvailable,
    string ProjectFormat,
    bool ExposesProjectGodotAsCanonicalEntry,
    string? MainSceneId,
    string? ActiveRuntimeLevelId,
    string Message,
    DateTimeOffset At);

public sealed record GameManageRequest(
    string ProjectId);

public sealed record GameManageGameView(
    string ProjectId,
    string ProjectName,
    bool IsProjectBoundManagementView,
    string NavigationId,
    bool ReplacedFixedProjectsViewStrip,
    bool ProjectBoundDocumentWorkspace,
    bool NoSeparateDocumentTabStrip,
    bool DoesNotReplaceOrDuplicateGamesHomeProjectBrowser,
    string ProjectSettingsDestinationLabel,
    bool ProvidesProjectSettingsDestination,
    string ContentsDestinationLabel,
    bool ProvidesSeparateContentsDestination,
    bool ProjectListAccessAvailable,
    bool PlayTestingContextualToolbarAction,
    bool ContentsUsesSharedFilesBasedBrowserWrapper,
    bool ContentsIsSeparatelyImplementedFileManager,
    bool AllEditorsRetainSameProjectAndResourceIdentity,
    bool SceneIsViewerEditorForIndividualLevel,
    string Message,
    DateTimeOffset At);

public sealed record GameContentsRequest(
    string ProjectId,
    string? FolderPath = null,
    bool Compact = false);

public sealed record GameAssetSummaryView(
    string AssetId,
    string Name,
    string Kind,
    string OwningIntegratedEditor);

public sealed record GameContentsView(
    string ProjectId,
    string ProjectName,
    string? FolderPath,
    bool IsCompactDrawer,
    bool UsesSharedFilesBasedBrowserWrapper,
    string GamesIcon,
    string GamesAccent,
    bool ProjectBoundScope,
    bool InheritsFilesGridAndListViews,
    bool InheritsSearchSortingBreadcrumbsFoldersSelectionDragDropClipboardPreviewsDetailsAndFileOperations,
    string NewAddMenuLabel,
    IReadOnlyList<string> AddMenuOptions,
    bool ReplacesGenericNewProjectAndNewDocument,
    bool RoutesCreationToOwningIntegratedEditorAndProjectOperation,
    bool ShowsProjectAssetTypesAndGameProperties,
    IReadOnlyList<string> ContextCommands,
    bool RetainsOrdinaryFileCommands,
    bool ProjectSettingsRemainsGameManagementDestination,
    bool RetainsProjectRelativeIdentitySavedStateReferenceIntegrityAndSourceOwnership,
    bool MaintainsSeparateSecondBrowserOrAssetRegistry,
    IReadOnlyList<GameAssetSummaryView> Assets,
    string Message,
    DateTimeOffset At);

public sealed record GameAssetOpenRequest(
    string ProjectId,
    string AssetKind,
    string AssetName,
    string? AssetId = null,
    string? AssetExtension = null);

public sealed record GameAssetOpenView(
    string ProjectId,
    string AssetId,
    string AssetName,
    string AssetKind,
    string? AssetExtension,
    string OwningIntegratedEditor,
    bool UsesRecognisablyUnrealWorkflowForUi,
    bool OpensInOrdinaryHavenTab,
    bool GameProjectContext,
    string StableOriginalAssetIdentity,
    bool OpensInIntegratedGamesEditor,
    bool UsesSeparateUnmodifiedDonorEditor,
    bool GenuineEngineOrCapabilityLimitationsVisible,
    bool PersistsThroughOwningEditor,
    bool AvailableThroughSupportedProjectAssetIntegration,
    bool PreservesAssetAndReferences,
    bool DuplicatesOrFlattensResource,
    string Message,
    DateTimeOffset At);

public sealed record GameSceneObjectInput(
    string ObjectId,
    string Name,
    string Type,
    double X = 0,
    double Y = 0,
    double Z = 0,
    bool HasMovementComponent = false,
    double Speed = 600,
    double JumpHeight = 120,
    string? CollisionFacts = null,
    string? TriggerShape = null,
    string? Target = null,
    string? Action = null,
    double Rotation = 0,
    double ScaleX = 1,
    double ScaleY = 1,
    double ScaleZ = 1,
    IReadOnlyList<string>? Components = null);

public sealed record GameSceneCreateRequest(
    string ProjectId,
    string Name,
    string Dimension = "3D",
    bool SetAsMainScene = true,
    bool LegacyTscn = false,
    bool Loadable = true,
    IReadOnlyList<GameSceneObjectInput>? Objects = null);

public sealed record GameSceneObjectView(
    string ObjectId,
    string Name,
    string Type,
    string TypeIcon,
    double X,
    double Y,
    double Z,
    bool HasMovementComponent,
    double Speed,
    double JumpHeight,
    string? SpeedLabel,
    string? JumpHeightLabel,
    string? CollisionFacts,
    string? TriggerShape,
    string? Target,
    string? Action,
    bool NumericControlsExposeBoundsAndStep);

public sealed record GameSceneInspectorView(
    string DisclosureTitle,
    string ObjectIcon,
    string ObjectName,
    string ObjectType,
    bool ShowsIconNameTypeAboveTransform,
    bool GroupApplicableNumericTransformAxes,
    IReadOnlyList<string> TransformAxes,
    bool UnsupportedZFieldPresent,
    bool HasMovementComponent,
    string? MovementHeading,
    string? SpeedLabel,
    double? Speed,
    string? JumpHeightLabel,
    double? JumpHeight,
    string? CollisionFacts,
    bool HasCheckpointComponent,
    string? TriggerShapeLabel,
    string? TriggerShape,
    string? TargetLabel,
    string? Target,
    string? ActionLabel,
    string? Action,
    string ViewSourceLabel,
    bool ViewSourceFollowsComponentDetails,
    bool MovementPropertiesRemainAvailableInDevelopment,
    bool CheckpointPropertiesRemainAvailableInDevelopment,
    bool NumericControlsExposeBoundsAndStep,
    string? SpeedBounds,
    string? SpeedStep,
    string? JumpHeightBounds,
    string? JumpHeightStep,
    string AddComponentLabel,
    IReadOnlyList<string> RegisteredPurposefulComponents,
    bool ChangeRetainsValueOnObjectAndRefreshesAuthoredRepresentation,
    string Message,
    DateTimeOffset At);

public sealed record GameSceneView(
    string ProjectId,
    string ProjectName,
    string SceneId,
    string SceneName,
    string SceneDimension,
    string SavingState,
    bool OpensInOwnOrdinaryHavenTab,
    bool ContainsSceneViewerEditor,
    IReadOnlyList<string> ContextualToolbarCommands,
    bool CompactContextualToolbar,
    IReadOnlyList<GameSceneObjectView> SceneGraph,
    bool SceneGraphAuthoredEntitiesAndComponents,
    bool CentralInteractiveViewport,
    GameSceneObjectView SelectedObject,
    GameSceneInspectorView? Inspector,
    bool ProjectBoundContentsDrawerAvailable,
    bool MandatoryPermanentlyVisibleAssetsGrid,
    bool PanelsResizableAndCollapsible,
    bool ResponsiveAlternativesRetainSelectionAndAuthoringState,
    bool AnimationTimelineAvailable,
    bool TimelineHasPreviewClipCurrentTimeRulerAndPropertyTracks,
    bool SelectionInHierarchyViewportAndInspectorResolvesSameObject,
    string ViewportDimension,
    IReadOnlyList<string> ViewportTools,
    bool LocalAndWorldSpaceControls,
    string ViewportAuthoringPerspective,
    string ViewportSelection,
    bool InspectorReflectsSelectedObjectAndDimension,
    IReadOnlyList<string> InspectorTransformFields,
    bool UnsupportedZFieldPresentFor2D,
    string AddComponentLabel,
    IReadOnlyList<string> RegisteredPurposefulComponents,
    bool TwoDAndThreeDNotSeparateRigidApplicationTabs,
    bool ThreeDSceneSupports2DCamerasAndHybrid,
    bool UiAssetsOpenInOwningEditor,
    bool AuthoredSceneChangesSeparateFromPlayTestState,
    bool AlternativeViewportOrCameraRetainsSameSceneAndObjectIdentities,
    bool CameraOrViewChangeConvertsAuthoredDimension,
    bool NarrowLayoutUsesReachableLabelledPanels,
    bool ContentsDrawerUsesSameFilesBasedGamesBrowser,
    bool LayoutChangeFlattensAuthoredObjectsOrUnlinksAssets,
    GameContentsView? ContentsDrawer,
    string LightingStyle,
    IReadOnlyList<string> LightingStyleChoices,
    bool InWorldUsesAuthoredLightingComponentsAndCalculations,
    bool LitRendersAuthoredOriginalBrightnessWithoutLightingCalculations,
    string LightingStyleExplanation,
    bool LightingStylePreservedInLevelAndAppliedInSceneAndPlayTest,
    bool OtherLevelsLightingChanged,
    bool PretendsUnsupportedRenderingApplied,
    string Message,
    DateTimeOffset At);

public sealed record GameSceneRenameRequest(
    string ProjectId,
    string SceneId,
    string NewName);

public sealed record GameSceneOrderRequest(
    string ProjectId,
    IReadOnlyList<string> SceneIds);

public sealed record GameSceneSummaryView(
    string ProjectId,
    string ProjectName,
    string SceneId,
    string SceneName,
    string Dimension,
    bool IsMainScene,
    string? MainSceneId,
    string SavingState,
    string SceneFormat,
    bool NativeSceneFormat,
    bool LegacyTscnAdapter,
    bool Loadable,
    string StableIdentity,
    bool SceneIdentityPreservedAcrossRenameAndReorder,
    string Message,
    DateTimeOffset At);

public sealed record GameSceneListView(
    string ProjectId,
    IReadOnlyList<GameSceneSummaryView> Scenes,
    string? MainSceneId,
    bool SceneIdentitiesPreserved,
    string Message,
    DateTimeOffset At);

public sealed record GameLevelLoadRequest(
    string ProjectId,
    string SceneId,
    bool EngineConfirmed = true);

public sealed record GameLevelLoadView(
    string ProjectId,
    string SceneId,
    string LevelLoadContract,
    string? PreviousActiveLevelId,
    string? ActiveRuntimeLevelId,
    bool OnlyOneGameplayLevelLoaded,
    bool EditorTabsRemainIndependent,
    bool LoadCompleted,
    string State,
    string? Error,
    string Message,
    DateTimeOffset At);

public sealed record GameSceneOpenRequest(
    string ProjectId,
    string SceneId,
    string? SelectedObjectId = null,
    string? ViewportMode = "Perspective",
    string? CameraView = null,
    bool Narrow = false);

public sealed record GameSceneObjectUpdateRequest(
    string ProjectId,
    string SceneId,
    string ObjectId,
    double? X = null,
    double? Y = null,
    double? Z = null,
    double? Speed = null,
    double? JumpHeight = null,
    string? Name = null);

public sealed record GameLightingStyleRequest(
    string ProjectId,
    string SceneId,
    string Style);

public sealed record GameLightingStyleView(
    string ProjectId,
    string SceneId,
    string LightingStyle,
    IReadOnlyList<string> LightingStyleChoices,
    bool InWorldUsesAuthoredLightingComponentsAndCalculations,
    bool LitRendersAuthoredOriginalBrightnessWithoutLightingCalculations,
    string Explanation,
    bool PreservedInLevelAuthoredConfiguration,
    bool SameSemanticsInSceneAndPlayTesting,
    bool OtherLevelsLightingChanged,
    bool PretendsUnsupportedRenderingApplied,
    string Message,
    DateTimeOffset At);

public interface IGamesService
{
    Task<GamesSectionView> GetGamesSectionAsync(GamesSectionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameProjectView> CreateProjectAsync(GameProjectCreateRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameProjectView> PinProjectAsync(GameProjectPinRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameHomeView> OpenHomeAsync(GameHomeRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<GameProjectHomeView> OpenProjectAsync(GameProjectOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameManageGameView> OpenManageGameAsync(GameManageRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameContentsView> OpenContentsAsync(GameContentsRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameAssetOpenView> OpenAssetAsync(GameAssetOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameSceneSummaryView> CreateSceneAsync(GameSceneCreateRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameSceneSummaryView> RenameSceneAsync(GameSceneRenameRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameSceneListView> ReorderScenesAsync(GameSceneOrderRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameLevelLoadView> LoadLevelAsync(GameLevelLoadRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameSceneView> OpenSceneAsync(GameSceneOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameSceneView> UpdateSceneObjectAsync(GameSceneObjectUpdateRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameLightingStyleView> SetLightingStyleAsync(GameLightingStyleRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameUiSectionView> GetGameUiSectionAsync(GameUiSectionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameUiEditorView> OpenGameUiAsync(GameUiOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameUiEditorView> UpdateGameUiElementAsync(GameUiElementUpdateRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameDevelopmentSectionView> GetGameDevelopmentSectionAsync(GameDevelopmentSectionRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameDevelopmentFileView> OpenDevelopmentFileAsync(GameDevelopmentFileRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameComponentContextView> OpenComponentContextAsync(GameComponentContextRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GamePlayTestingSectionView> GetGamePlayTestingSectionAsync(GamePlayTestingSectionRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GamePreviewSessionView> StartPreviewAsync(GamePreviewStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GamePreviewSessionView> SetPreviewPlayStateAsync(GamePreviewPlayStateRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GamePreviewSessionView> MovePreviewAsync(GamePreviewMoveRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GamePreviewSessionView> RestartPreviewAsync(GamePreviewRestartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GamePreviewStoppedView> StopPreviewAsync(GamePreviewStopRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameImmersiveEditorView> OpenImmersiveEditorAsync(GameImmersiveEditorRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameImmersiveLayoutView> OpenImmersiveLayoutAsync(GameImmersiveLayoutRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameImmersiveWorkspaceStateView> OpenImmersiveWorkspaceAsync(GameImmersiveWorkspaceRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameImmersiveWorkspaceStateView> SaveImmersiveWorkspaceAsync(GameImmersiveWorkspaceSaveRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameImmersiveResponsiveView> OpenImmersiveResponsiveAsync(GameImmersiveResponsiveRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameImmersiveAppearanceView> OpenImmersiveAppearanceAsync(GameImmersiveAppearanceRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameTransformView> OpenTransformToolsAsync(GameTransformRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameTransformView> ActivateTransformModeAsync(GameTransformModeRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameTransformView> SetTransformSnappingAsync(GameTransformSnapRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameTransformView> SetTransformIncrementAsync(GameTransformIncrementRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameTransformGestureView> ApplyTransformGestureAsync(GameTransformGestureRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameSceneInputView> OpenInputSelectionAsync(GameInputSelectionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameInputRouteView> ProcessInputRouteAsync(GameInputRouteRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameTransformationCompletionView> CompleteTransformationAsync(GameTransformationCompletionRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameEntityToolbarView> OpenEntityToolbarAsync(GameEntityToolbarRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameEntityToolbarActionResultView> InvokeEntityToolbarActionAsync(GameEntityToolbarActionRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GamePropertiesPanelView> OpenPropertiesPanelAsync(GamePropertiesPanelRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GamePropertyCommitView> CommitPropertyAsync(GamePropertyCommitRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameAddComponentView> AddComponentAsync(GameAddComponentRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameSceneTreeView> OpenSceneTreeAsync(GameSceneTreeRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<GameFloatingPanelView> ApplyFloatingPanelAsync(GameFloatingPanelRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameContentsStripView> ApplyContentsStripAsync(GameContentsStripRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameCreationImportView> ApplyCreationImportAsync(GameCreationImportRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GamePlacementView> ApplyPlacementAsync(GamePlacementRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameEditorHistoryView> ApplyEditorHistoryAsync(GameEditorHistoryRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameEditorCameraView> ApplyEditorCameraAsync(GameEditorCameraRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameEditorPreviewView> ApplyEditorPreviewAsync(GameEditorPreviewRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<GameMotionView> ApplyMotionAsync(GameMotionRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
