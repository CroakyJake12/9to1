namespace NineToOne.V10.Contracts;

/// <summary>Immersive Games transform toolbar, tool settings, snapping
/// configurations/increments, axis constraints and quantised gestures.</summary>
public sealed record GameTransformModeButtonView(
    string ModeId,
    string Label,
    string Icon,
    string AccessibleName,
    string Tooltip,
    string? Shortcut,
    bool ShortcutIncludedInTooltip,
    bool PersistentTextLabelVisible,
    bool Active,
    bool DistinguishedByMoreThanColour,
    bool ActivatesMode,
    bool DeactivatesPrevious,
    bool IsViewportNavigation,
    bool MutatesAuthoredScene);

public sealed record GameTransformConfigView(
    string Mode,
    bool Enabled,
    double Increment,
    string Unit,
    bool IncrementFieldVisible,
    bool IncrementRetainedWhenDisabled);

public sealed record GameTransformRequest(
    string ProjectId,
    string? SceneId = null,
    string? ActiveMode = null,
    string? AxisConstraint = null,
    string CoordinateSystem = "World",
    bool NativeRuntimeSupportsPlaneConstraint = true);

public sealed record GameTransformView(
    string ProjectId,
    string ProjectName,
    string? SceneId,
    string? SceneName,
    string? SceneDimension,
    string SectionHeading,
    string SnappingHeading,
    IReadOnlyList<GameTransformModeButtonView> ModeButtons,
    int ModeButtonCount,
    bool HasSelectMoveRotateAndScalePlusPanNavigation,
    bool PanIsViewportNavigationNotEditableTransformMode,
    bool AllTransformAndPanCapabilitiesPresent,
    bool OwnerApprovalOpenGamesPanViewportIdentified,
    string PanOwnerApprovalIdentifier,
    string ActiveMode,
    string? PreviousMode,
    bool PreviousModeDeactivated,
    string ActiveEditableTransformMode,
    bool ExactlyOneActiveMode,
    bool ActiveDistinguishedFromInactiveByMoreThanColour,
    int TransformToolbarCount,
    bool DuplicateTransformToolbarExists,
    bool EveryModeButtonHasIconAndAccessibleName,
    bool EveryModeButtonHasTooltip,
    bool TooltipIncludesRegisteredShortcut,
    bool NoPersistentModeTextLabels,
    bool ToolSettingsVisible,
    string? BoundConfiguration,
    bool ToolSettingsBoundToActiveConfiguration,
    IReadOnlyList<GameTransformConfigView> Configurations,
    bool HasMoveConfiguration,
    bool HasRotateConfiguration,
    bool HasScaleConfiguration,
    bool EachConfigurationHasEnableStateAndIncrement,
    bool EachIncrementFinitePositive,
    bool HasSnappingButton,
    string SnappingButtonIcon,
    bool HasAxisSelector,
    bool ToolSettingsAvailableWithoutSelection,
    bool SnappingOrAxisInEntityToolbar,
    bool ConfigurationsStoredInEditorPreferences,
    bool RestoresConfigurationsOnReopenScene,
    bool RetainsEachConfigurationOnModeChange,
    bool IncrementValidationRejected,
    string? ValidationMessage,
    bool RetainedLastValidIncrement,
    IReadOnlyList<string> AxisSelectorOptions,
    string? SelectedAxisConstraint,
    bool AxisSelectorOffersValidAxes,
    bool SelectedConstraintInvalidReplaced,
    bool PlaneConstraintSupported,
    bool ExposesPlaneConstraint,
    IReadOnlyList<string> CoordinateSystemOptions,
    string CoordinateSystem,
    bool PreservesLocalAndWorldCoordinateSystemControls,
    string Message,
    DateTimeOffset At);

public sealed record GameTransformModeRequest(
    string ProjectId,
    string Mode);

public sealed record GameTransformSnapRequest(
    string ProjectId,
    string? Mode = null,
    bool ClickSnappingButton = false,
    bool? Enabled = null);

public sealed record GameTransformIncrementRequest(
    string ProjectId,
    string Mode,
    double Increment);

public sealed record GameTransformGestureRequest(
    string ProjectId,
    string Mode,
    double OriginalValue,
    double PointerDelta,
    string CoordinateSystem = "World",
    string? AxisConstraint = null,
    double PreviousAccumulatedError = 0);

public sealed record GameTransformGestureView(
    string ProjectId,
    string Mode,
    bool Enabled,
    double Increment,
    string Unit,
    double OriginalValue,
    double PointerDelta,
    double CombinedValue,
    double SnappedValue,
    string SnappedValueText,
    bool Quantised,
    string CoordinateSystem,
    string AxisConstraint,
    bool SnappedInTransformationCoordinateSystem,
    bool SnappedInDisplayPixels,
    bool CalculatedFromOriginalAndCurrentPointer,
    bool AccumulatesRoundingError,
    bool RespectsAxisConstraint,
    bool UsesSavedIncrement,
    bool UsesFixedIncrement,
    string Message,
    DateTimeOffset At);
