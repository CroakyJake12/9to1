namespace NineToOne.V10.Contracts;

/// <summary>Games Game UI assets and anchored layout, integrated Development
/// component context and Play-testing preview/restart/stop semantics.</summary>
public sealed record GameUiSectionRequest();

public sealed record GameUiCapabilityOwnerView(
    string CapabilityId,
    string Label,
    string OwnerService,
    bool Registered);

public sealed record GameUiSectionView(
    string SectionId,
    string Title,
    string Introduction,
    IReadOnlyList<GameUiCapabilityOwnerView> Capabilities,
    bool AuthoredUiDistinctFromGameplaySourceAndRuntimePreview,
    bool RetainsExistingCuiVisualBuilderCapabilities,
    bool EveryNamedCapabilityHasRegisteredOwner,
    bool IntroducesUnregisteredCompetingCapability,
    bool IntroducesCompetingAuthority,
    string Message,
    DateTimeOffset At);

public sealed record GameUiElementInput(
    string ElementId,
    string Name,
    string Kind,
    string Label,
    bool EdgeAnchored = false,
    string? Anchor = null,
    double X = 0,
    double Y = 0,
    double Width = 0,
    double CanvasAvailableWidth = 1920,
    string LayoutMode = "Canvas",
    string? ParentLayout = null,
    string? Binding = null);

public sealed record GameUiOpenRequest(
    string ProjectId,
    string AssetKind,
    string AssetName,
    string? AssetId = null,
    IReadOnlyList<GameUiElementInput>? Elements = null,
    string? SelectedElementId = null);

public sealed record GameUiElementView(
    string ElementId,
    string Name,
    string Kind,
    string Label,
    bool EdgeAnchored,
    string? Anchor,
    double X,
    double Y,
    double Width,
    double EffectiveWidth,
    double CanvasAvailableWidth,
    bool WidthBoundedByAvailableCanvas,
    string? OffsetReference,
    string LayoutMode,
    string ActualParentLayout,
    string? Binding,
    bool ExposesActualParentLayoutAndBinding,
    bool SilentlyConvertsLayout,
    bool OverridesBinding,
    bool Selected);

public sealed record GameUiPropertyPanelView(
    string ContentHeading,
    string LabelFieldLabel,
    string LabelFieldValue,
    bool ContentFirst,
    bool LayoutFollowsForCompatibleEdgeAnchoredElement,
    string? LayoutHeading,
    IReadOnlyList<string> AnchorOptions,
    string AnchorDropdownLabel,
    string? Anchor,
    string? XLabel,
    double? X,
    string? YLabel,
    double? Y,
    string? WidthLabel,
    double? Width,
    bool XAndYOffsetsPaired,
    bool ApplyingFieldChangeUpdatesSameSelectedElementAndPreview,
    bool ChosenAnchorDeterminesEdgesOffsetsReference,
    bool WidthBoundedByAvailableCanvas,
    string? ActualParentLayout,
    string? Binding,
    bool ExposesActualParentLayoutAndBindingForCanvasPercentagesStackOrderingOrBoundValues,
    bool SilentlyConvertsLayout,
    bool OverridesBinding,
    string Message);

public sealed record GameUiEditorView(
    string ProjectId,
    string ProjectName,
    string AssetId,
    string AssetName,
    string AssetKind,
    string UiAssetIdentity,
    string StableOriginalAssetIdentity,
    bool OpensInCuiVisualBuilder,
    bool InOrdinaryProjectBoundHavenTab,
    bool ElementsHierarchyRetained,
    bool ResponsiveCanvasRetained,
    bool SelectedElementPropertiesRetained,
    bool AuthoredUiToolbarRetained,
    bool HierarchyAndCanvasSelectionSameElement,
    bool ActualGameProjectDisplayed,
    bool ActualUiAssetIdentityDisplayed,
    bool EditingExistingUpdatesAsset,
    bool CreatesDisconnectedCopy,
    bool AuthoredUiDistinctFromGameplaySourceAndRuntimePreview,
    bool ReturnsToSceneOrManageGameViaHavenTabs,
    IReadOnlyList<GameUiElementView> Elements,
    GameUiElementView SelectedElement,
    GameUiPropertyPanelView PropertyPanel,
    string Message,
    DateTimeOffset At);

public sealed record GameUiElementUpdateRequest(
    string ProjectId,
    string AssetId,
    string ElementId,
    string? Label = null,
    string? Anchor = null,
    double? X = null,
    double? Y = null,
    double? Width = null);

public sealed record GameDevelopmentSectionRequest();

public sealed record GameDevelopmentCapabilityOwnerView(
    string CapabilityId,
    string Label,
    string OwnerService,
    bool Registered);

public sealed record GameDevelopmentSectionView(
    string SectionId,
    string Title,
    string Introduction,
    IReadOnlyList<GameDevelopmentCapabilityOwnerView> Capabilities,
    bool IntegratedDevelopmentRoutesScriptsAndShadersToCode,
    bool NoSeparateGamesSourceTabStrip,
    bool ScenesAndUiRouteThroughSameProjectBoundAssetOpeningContract,
    bool EveryNamedCapabilityHasRegisteredOwner,
    bool IntroducesUnregisteredCompetingCapability,
    bool IntroducesCompetingAuthority,
    string Message,
    DateTimeOffset At);

public sealed record GameDevelopmentFileRequest(
    string ProjectId,
    ResourceRef SourceResource,
    string ViewId = "games-source",
    bool ReadOnly = false,
    bool Illustrative = false,
    string Language = "TypeScript",
    string Encoding = "UTF-8");

public sealed record GameDevelopmentFileView(
    string ProjectId,
    string ProjectName,
    string FileAssetId,
    string AssetName,
    string SourceResourceIdentity,
    string DocumentId,
    string SourceRevision,
    string Content,
    string DirtyState,
    bool OpensInCodeInOrdinaryHavenTab,
    bool GameProjectContext,
    bool RealSourceFileIdentity,
    int DiagnosticsCount,
    IReadOnlyList<string> Diagnostics,
    string SyntaxLanguage,
    string SavingState,
    bool FileNavigationPreserved,
    bool LineNumberedEditableSource,
    bool ReadOnlyStatus,
    string Encoding,
    bool NoSeparateGamesSourceTabStrip,
    bool ReadOnlyOrIllustrative,
    bool IllustrativeContentLabelled,
    bool ReadOnlyOrIllustrativeClaimsCompilation,
    bool ClaimsCompilation,
    bool ScenesAndUiRouteToSceneAndNineUiBuilderThroughSameProjectBoundAssetOpeningContract,
    string RouteContract,
    string Message,
    DateTimeOffset At);

public sealed record GameComponentContextRequest(
    string ProjectId,
    ResourceRef SourceResource,
    string ViewId = "games-source");

public sealed record GameComponentContextView(
    string ProjectId,
    string ProjectName,
    string? SceneId,
    string? SceneName,
    string? SceneObjectId,
    string? ObjectName,
    string SourceFileId,
    string SourceResourceIdentity,
    bool SelectedFileRetained,
    string ComponentIcon,
    string ComponentName,
    bool ComponentDisclosurePlacesIconAndNameAboveFacts,
    bool HasEditableProperties,
    string? EditablePropertiesHeading,
    string? ViewSceneLabel,
    bool ViewSceneBeneathProperties,
    bool MovementValuesAddressSamePlayerSettingsAsSceneInspector,
    double? MovementSpeed,
    double? MovementJumpHeight,
    string? SpeedLabel,
    string? JumpHeightLabel,
    bool CheckpointPositionAddressesSameSceneObject,
    double? CheckpointX,
    double? CheckpointY,
    double? CheckpointZ,
    string? TriggerShape,
    string? Target,
    string? Action,
    bool SelectingAnotherSourceFileChangesContextAndPropertiesTogether,
    bool GeneratesDuplicateComponent,
    bool SilentlyOverwroteAuthoredSceneValues,
    string Message,
    DateTimeOffset At);

public sealed record GamePlayTestingSectionRequest();

public sealed record GamePlayTestingCapabilityOwnerView(
    string CapabilityId,
    string Label,
    string OwnerService,
    bool Registered);

public sealed record GamePlayTestingSectionView(
    string SectionId,
    string Title,
    string Introduction,
    IReadOnlyList<GamePlayTestingCapabilityOwnerView> Capabilities,
    bool TemporaryPreviewSeparateFromSavedAuthoring,
    bool ScenePreviewAloneNotEvidenceOfBuildPhysicsOrDiagnostics,
    bool EveryNamedCapabilityHasRegisteredOwner,
    bool IntroducesUnregisteredCompetingCapability,
    bool IntroducesCompetingAuthority,
    string Message,
    DateTimeOffset At);

public sealed record GameDirectionalButtonView(
    string Direction,
    string Icon,
    string Label,
    string AccessibleMovementLabel);

public sealed record GamePreviewStartRequest(
    string ProjectId,
    string? SceneId = null,
    bool GameLevelPlay = false,
    bool IncludeAuthoredHud = true,
    string RuntimeAvailability = "Available",
    string? RuntimeDiagnostics = null);

public sealed record GamePreviewSessionView(
    bool IsOpen,
    string PreviewSessionId,
    bool IsSeparatePreviewState,
    bool StartedByContextualToolbarAction,
    bool IsMandatoryPermanentGamesNavTab,
    bool UsesRealSupportedEngineRuntime,
    string RuntimeAvailability,
    bool RuntimeAvailable,
    bool ShowsActualRuntimeAvailability,
    bool GameLevelPlayStartedFromMainScene,
    bool SceneSpecificPreviewIdentifiesChosenScene,
    string ProjectId,
    string ProjectName,
    string SceneId,
    string SceneName,
    bool RetainsProjectAndLevelIdentity,
    string State,
    bool Playing,
    bool Paused,
    IReadOnlyList<string> Controls,
    bool StartsFromAuthoredState,
    bool IncludesAuthoredHud,
    string? AuthoredHudAssetId,
    IReadOnlyList<GameUiElementView> AuthoredHudElements,
    bool ShowsCurrentScene,
    bool ShowsRelevantDiagnostics,
    IReadOnlyList<string> RelevantDiagnostics,
    bool TemporaryPreviewChangesRemainSeparateFromSavedAuthoringState,
    bool SavedAuthoringUnchanged,
    bool SupportsControllablePlayer,
    string? ControlHint,
    bool ControlHintBeneathViewportBesideDirectionalButtons,
    IReadOnlyList<GameDirectionalButtonView> DirectionalButtons,
    bool ArrowKeysMovePreviewPlayer,
    bool DirectionalButtonsProvideTouchControl,
    bool CanBeginMovementFromPausedPreview,
    bool KeyboardMovementIgnoredWhileEditableFieldFocused,
    bool OtherScenesDoNotAcquireMovementControls,
    double PreviewPositionX,
    double PreviewPositionY,
    string DisplayedCoordinates,
    bool WritesTemporaryPositionBackToScene,
    bool LastMoveSucceeded,
    bool KeyboardMovementIgnored,
    bool TouchMovementStartedFromPaused,
    string? LastMoveDirection,
    string Message,
    DateTimeOffset At);

public sealed record GamePreviewPlayStateRequest(
    string ProjectId,
    string Action);

public sealed record GamePreviewMoveRequest(
    string ProjectId,
    string Direction,
    bool EditableFieldFocused = false,
    bool FromTouchButton = false);

public sealed record GamePreviewRestartRequest(
    string ProjectId);

public sealed record GamePreviewStopRequest(
    string ProjectId,
    bool BackToScene = false,
    bool InspectPlayer = false,
    bool RuntimeExecutionVerified = false,
    bool DiagnosticsVerified = false,
    bool PackagingVerified = false);

public sealed record GamePreviewStoppedView(
    bool Stopped,
    bool TemporarySessionStateCleared,
    bool ReturnedToAuthoredSceneEditor,
    string ReturnedEditorLabel,
    bool ProjectIdentityRetained,
    string ProjectId,
    string SceneId,
    string SceneName,
    bool AuthoredHudRetained,
    string? AuthoredHudAssetId,
    bool InspectPlayerRequested,
    bool InspectPlayerAvailable,
    bool InspectPlayerOpened,
    string? InspectedObjectId,
    bool OpensActualSceneInspector,
    bool LeavingPreviewDiscardedAuthoredChanges,
    bool ScenePreviewAloneIsNotEvidenceOfPackagedBuild,
    bool NotEvidenceOfGenuineEnginePhysics,
    bool NotEvidenceOfSuccessfulDiagnostics,
    bool RuntimeExecutionVerified,
    bool DiagnosticsVerified,
    bool PackagingVerified,
    bool VerifiesActualRuntimeExecutionDiagnosticsAndPackagingSeparately,
    bool DisclosesUnavailableResults,
    bool SimulatesUnavailableSuccess,
    string Message,
    DateTimeOffset At);

public sealed record GameImmersiveEditorRequest(
    string ProjectId);

public sealed record GameImmersiveEditorView(
    string ProjectId,
    string ProjectName,
    bool UsesUnrealLayoutAndEditorArchitecture,
    bool RetainsCompatibleApprovedImmersiveOverlayAndTransformBehaviour,
    bool RetainsAtlasStyling,
    bool DomainRuntimeAndSharedNineUiAuthoringRemainSeparate,
    bool AppliesProposedDefaultsOnlyWhereSupportedAndSeparatelyApproved,
    bool RetainsVerifiedBehaviourWhileDecisionOpen,
    bool PreservesExistingMultiSelectionAndNativeProjectCompatibility,
    bool IntroducesNewMultiSelectionSemantics,
    bool IntroducesNewGameCameraSystem,
    bool ChangesGlobalNavigation,
    bool IntroducesProjectFormatBeyondNative01To04,
    bool VerifiesActualBackendAndNativeCapabilities,
    bool InfersTrue3DMecchanicsOrSupportedPlatformFromPrototype,
    string Message,
    DateTimeOffset At);
