namespace NineToOne.V10.Contracts;

/// <summary>Immersive Details/Inspector properties panel: stable placement,
/// target rebinding/close rules, transform/component fields, property commit
/// conventions and real component-registry additions.</summary>
public sealed record GamePropertyFieldView(
    string PropertyId,
    string Label,
    double Value,
    string? Unit,
    bool Editable,
    bool Enabled,
    string? Axis);

public sealed record GamePropertyComponentView(
    string ComponentId,
    string Name,
    bool HasExistingPropertyEditors);

public sealed record GamePropertiesPanelRequest(
    string ProjectId,
    string? SceneId = null,
    string? SelectedEntityId = null,
    bool OpenPanel = false,
    bool CloseButtonClicked = false,
    bool ClearedSelection = false,
    bool DeletedSelectedEntity = false,
    bool OtherOverlayClicked = false,
    bool CameraGesture = false,
    bool Transforming = false,
    bool PropertyValueChanged = false,
    bool IsEditingTextField = false,
    string? UncommittedText = null,
    bool SceneUpdatePending = false);

public sealed record GamePropertiesPanelView(
    string ProjectId,
    string ProjectName,
    string? SceneId,
    string? SceneName,
    string? SceneDimension,
    string SectionHeading,
    bool IsOpen,
    bool StableRightEdgePosition,
    bool PositionIndependentOfSelectedEntity,
    bool OpenStatePreservedDuringOrdinaryEditingAndCameraGestures,
    bool CameraGestureDidNotClosePanel,
    bool OtherOverlayClickDidNotClosePanel,
    bool HasHeader,
    bool HasBody,
    string HeaderTitle,
    string CloseButtonLabel,
    bool CloseButtonPresent,
    bool NoPinButton,
    bool HeaderDisplaysPropertiesAndCloseButton,
    string? SelectedEntityId,
    string? SelectedEntityName,
    bool BodyIdentifiesSelectedEntity,
    bool RebindsOnDirectSelection,
    bool ClearedSelectionClosesPanel,
    bool DeletedSelectedEntityClosesPanel,
    bool CloseButtonClosesPanel,
    bool BodyHasTransformAndComponentsSections,
    string TransformSectionTitle,
    string ComponentsSectionTitle,
    bool BodyContainsExistingPropertyEditors,
    bool BodyScrollsIndependentlyOfViewport,
    bool WidthAndPositionPreservedDuringTransformation,
    bool NotRecreatedOnPropertyValueChange,
    bool OpeningAnimationNotRestartedOnValueChange,
    bool FocusAndScrollPreservedDuringValueUpdate,
    bool EditingTextFieldPreservesUncommittedText,
    bool UncommittedTextReplacedBySceneUpdate,
    IReadOnlyList<GamePropertyFieldView> TransformFields,
    IReadOnlyList<string> DisplayedTransformPropertyNames,
    bool TransformFieldsMatchSceneDimension,
    bool UsesNativeRotationOrConvertsToNative,
    string RotationRepresentation,
    bool DisplaysUnitsForPropertiesWithUnits,
    bool ExposesValidEditableAxes,
    IReadOnlyList<string> ValidEditableAxes,
    bool ZPropertyDisabledIn3D,
    bool DisablesZBecauseReferenceSimulatesDepth,
    IReadOnlyList<GamePropertyComponentView> Components,
    bool ComponentsSectionContainsRealComponents,
    bool HasAddComponentCommand,
    string AddComponentLabel,
    bool UsesRealComponentRegistry,
    bool IncludesNativeCSharpAndNineUiComponents,
    IReadOnlyList<string> ComponentWorkflowOptions,
    bool PreservesExistingComponentPropertyEditors,
    string Message,
    DateTimeOffset At);

public sealed record GamePropertyCommitRequest(
    string ProjectId,
    string SceneId,
    string EntityId,
    string Property,
    double Value,
    string CommitConvention = "Enter");

public sealed record GamePropertyCommitView(
    string ProjectId,
    string SceneId,
    string EntityId,
    string Property,
    double Value,
    double PreviousValue,
    double StoredValue,
    bool UpdatesActualEntityThroughExistingPropertyEditingService,
    bool RejectsInvalidValue,
    bool RetainsLastValidSceneValue,
    string CommitConvention,
    bool UsesExistingCommitConventions,
    bool PreservesPanelFocusAndScroll,
    bool DoesNotRecreatePanel,
    bool DoesNotRestartOpeningAnimation,
    string Message,
    DateTimeOffset At);

public sealed record GameAddComponentRequest(
    string ProjectId,
    string SceneId,
    string EntityId,
    string Component);

public sealed record GameAddComponentView(
    string ProjectId,
    string SceneId,
    string EntityId,
    string Component,
    bool UsesRealComponentRegistry,
    bool IncludesNativeCSharpAndNineUiComponents,
    bool PreservesExistingComponentPropertyEditors,
    bool AddedToRealComponents,
    IReadOnlyList<string> Components,
    string Message,
    DateTimeOffset At);
