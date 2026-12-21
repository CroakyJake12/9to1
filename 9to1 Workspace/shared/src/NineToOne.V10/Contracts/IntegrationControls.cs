namespace NineToOne.V10.Contracts;

/// <summary>Canonical Control catalogue and task/conversation selection for
/// Attach and Advanced → Controls. Controls are organised under Planning,
/// Execution, Collaboration and Review; presets are explicit, detect
/// conflicts/prerequisites and never silently remove a chosen Control or
/// grant permission. The detail panel shows behaviour, required settings
/// and truthful readiness. Attach selection replaces only its query with a
/// named inline Control pill while retaining surrounding text and other
/// Controls.</summary>
public sealed record IntegrationControlRegisterRequest(
    string ControlId,
    string Name,
    string Category,
    string ShortDescription,
    string OutcomeDescription,
    string Behaviour,
    string Icon,
    IReadOnlyList<string>? Prerequisites = null,
    IReadOnlyList<string>? IncompatibleWith = null,
    IReadOnlyList<string>? RequiredSettings = null,
    bool Approved = true);

public sealed record IntegrationControlPresetRequest(
    string PresetId,
    string Name,
    IReadOnlyList<string> ControlIds,
    IReadOnlyDictionary<string, string> ConfigurationDefaults);

public sealed record IntegrationControlsRequest(
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string? SelectedControlId = null,
    string? CategoryFilter = null);

public sealed record IntegrationControlRowView(
    string ControlId,
    string Name,
    string Icon,
    string ShortDescription,
    string OutcomeDescription,
    string Behaviour,
    string Category,
    int CategoryOrder,
    bool EnabledOnTask,
    bool StagedForConversation,
    bool Selected,
    bool AccentBorder,
    bool TintedBackground,
    bool IndicatorThumbRight,
    bool IndicatorTrackFilled,
    bool PillIndicatorOnRight,
    bool UnfilledOutlineIcon,
    bool RoundedBorderedCard,
    string InlineReference,
    bool CheckmarkWhenSelected,
    bool AddPlusOnRight,
    bool PermissionGranted);

public sealed record IntegrationControlDetailView(
    string ControlId,
    string Name,
    string Category,
    string Icon,
    bool LargerOutlineIconLeftOfName,
    string ShortDescription,
    string Behaviour,
    string ButtonLabel,
    string ButtonEmphasis,
    IReadOnlyList<string> RequiredSettings,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyList<string> MissingSettings,
    string? ReadinessMessage,
    bool SettingsSaved,
    bool CanStartWork,
    bool CombinedBehaviourVisible,
    string CombinedBehaviour,
    bool CombinedBehaviourInSeparateCardBelow,
    bool MissingConfigurationStripVisible,
    bool MissingConfigurationStripTinted,
    string MissingConfigurationInfoIcon,
    bool VisibleWithoutHover,
    bool EnableControlEmphasised,
    bool DisableControlSecondary,
    bool FieldLabelsAboveInputs,
    bool FullWidthRoundedInputs,
    bool HelperTextBelow,
    AssumptionActionView SaveSettingsAction,
    IReadOnlyList<AssumptionActionView> AvailableActions,
    bool GrantsNewAccess,
    bool GrantsPublishingAuthority,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationControlCategoryView(
    string Name,
    int Order,
    IReadOnlyList<IntegrationControlRowView> Controls);

public sealed record IntegrationControlPresetView(
    string PresetId,
    string Name,
    IReadOnlyList<string> ControlIds,
    IReadOnlyDictionary<string, string> ConfigurationDefaults,
    string ApplyActionLabel);

public sealed record IntegrationControlsLayoutView(
    string DesktopLayout,
    bool DesktopListCategorised,
    bool DesktopDetailPanelRight,
    bool DesktopRowRoundedBorderedCard,
    bool DesktopRowUnfilledOutlineIconLeft,
    bool DesktopRowBoldNameSmallerDescriptionMiddle,
    bool DesktopRowPillIndicatorRight,
    bool IndicatorThumbLeftWhenDisabled,
    bool IndicatorThumbRightWhenEnabled,
    bool IndicatorTrackAccentFilledWhenEnabled,
    bool SelectedRowAccentBorderAndTintedBackground,
    bool SelectionHighlightSeparateFromEnabledState,
    string CategoryBelowControls,
    bool CategoryLabelChangeDoesNotAlterControlWorkflow,
    string BackToTaskPosition,
    string BackToTaskIcon,
    string AttachPosition,
    int AttachSliderTracksLeft,
    string AttachDisclosureChevron,
    string MobileNavigation,
    string MobileNavigationDrawerTitlePosition,
    string MobileNavigationDrawerCloseIcon,
    string MobileNavigationDrawerClosePosition,
    bool MobileNavigationDrawerOverDimmedWorkspace,
    bool MobileNavigationOpensFromFloatingBottomAppBar,
    string MobileListLayout,
    bool MobileTwoColumnGridAboveDetailPanel,
    bool MobileEqualWidthCardsFitScreen,
    bool MobileGridRetainsIconNameAndEnabledIndicator,
    bool MobileGridHidesSmallerDescriptions,
    bool MobileSelectedFullDescriptionRemainsInPanelBelow,
    bool MobilePageHeadingAndActionsStackVertically,
    bool MobileBottomNavigationRetainsAppAndHavenLayerSelectors,
    IReadOnlyList<string> MobileAppLayerControls,
    bool ButtonsVisibleKeyboardFocusOutline,
    int MobileMinimumTouchHeightPx,
    bool ControlsVisibleWithoutHover);

public sealed record IntegrationControlsView(
    string PrincipalId,
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string CurrentTaskLabel,
    bool CurrentTaskVisible,
    string BackToTaskLabel,
    string BackToTaskIcon,
    string BackToTaskPosition,
    IReadOnlyList<string> EntryPoints,
    bool AdvancedOpensDedicatedView,
    IReadOnlyList<string> CategoryOrder,
    IReadOnlyList<IntegrationControlCategoryView> Categories,
    IReadOnlyList<IntegrationControlPresetView> Presets,
    string? SelectedControlId,
    IntegrationControlDetailView? Detail,
    IReadOnlyList<string> ActiveControlIds,
    IReadOnlyList<string> MissingSettings,
    string? ReadinessMessage,
    bool CanStartWork,
    bool GrantsNewAccess,
    bool GrantsPublishingAuthority,
    bool SelectionsAndConfigurationPersistWithTask,
    bool SwitchingTasksLoadsOwnControls,
    bool PresetSilentlyAppliedToNewTask,
    IntegrationControlsLayoutView Layout,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationControlSettingsRequest(
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string ControlId,
    IReadOnlyDictionary<string, string> Settings);

public sealed record IntegrationControlSearchRequest(
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string Query,
    string ExistingDraft,
    IReadOnlyList<string> ExistingReferences);

public sealed record IntegrationControlSearchView(
    IReadOnlyList<IntegrationControlRowView> Rows,
    string Query,
    bool OnlyNewQuerySearched,
    bool ExistingDraftAndReferencesIntact,
    bool ExpandedList,
    int SliderTracksLeft,
    string DisclosureChevron,
    string AttachPosition,
    bool AddPlusOnRight,
    bool CheckmarkEnabledOrStaged,
    bool PermissionGranted,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationControlSelectRequest(
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string ControlId,
    string ExistingDraft,
    string Query,
    int QueryStart,
    IReadOnlyList<string> ExistingReferences,
    IReadOnlyList<string>? ExistingControlReferences = null);

public sealed record IntegrationControlSelectView(
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string ControlId,
    string InlineReference,
    string Draft,
    bool OnlyQueryReplaced,
    bool RetainedTextAndReferences,
    IReadOnlyList<string> RetainedControlReferences,
    bool EnabledOnTask,
    bool StagedForConversation,
    string Scope,
    string ScopeState,
    bool SelectionChanged,
    bool AlreadySelected,
    bool DoesNotSwitchOff,
    bool OtherTasksUnchanged,
    bool PermissionGranted,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationControlPillRequest(
    string ControlId,
    bool HasLinkedTask,
    string? TaskId,
    string? ConversationId);

public sealed record IntegrationControlPillView(
    string ControlId,
    bool HasLinkedTask,
    string? TaskId,
    string? ConversationId,
    string NamedReference,
    string Scope,
    string ScopeState,
    IReadOnlyList<AssumptionActionView> AvailableActions,
    bool AffectsOnlyThatControl,
    bool PermissionGranted,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationControlDraftReferenceRequest(
    string ExistingDraft,
    string InlineReference);

public sealed record IntegrationControlDraftRemovalView(
    string Draft,
    string RemovedReference,
    bool SavedTaskSelectionUnchanged,
    bool SavedConversationSelectionUnchanged,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationControlConflictView(
    string Kind,
    string ControlId,
    string OtherControlId,
    string Explanation,
    IReadOnlyList<string> OfferedResolutions);

public sealed record IntegrationControlPresetApplyRequest(
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string PresetId);

public sealed record IntegrationControlPresetApplyResult(
    string PresetId,
    bool Applied,
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    IReadOnlyList<string> AppliedControlIds,
    IReadOnlyList<string> ConflictControlIds,
    IReadOnlyList<IntegrationControlConflictView> Conflicts,
    IReadOnlyList<string> OfferedResolutions,
    IReadOnlyList<string> MissingPrerequisites,
    bool ChosenControlsRetained,
    bool TaskControlsUnchanged,
    bool ConfigurationDefaultsApplied,
    IReadOnlyDictionary<string, string> AppliedDefaults,
    IReadOnlyList<string> MissingSettings,
    string? ReadinessMessage,
    bool CanStartWork,
    bool PermissionGranted,
    bool GrantsNewAccess,
    bool GrantsPublishingAuthority,
    string? ConflictExplanation,
    string Message,
    DateTimeOffset At);

public sealed record SwarmDetailRequest(
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string? ControlId = null);

public sealed record SwarmSettingsRequest(
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string Mentor,
    string Parallelism,
    int AvailableGpuCapacity,
    int QueuedRuns,
    string VerifiedThroughput,
    string? ControlId = null);

public sealed record SwarmDetailView(
    string? TaskId,
    string? ConversationId,
    bool HasLinkedTask,
    string ControlId,
    string Mode,
    string Icon,
    string IconLayout,
    string Description,
    string Mentor,
    bool MentorFieldAboveParallelismSelector,
    string Parallelism,
    IReadOnlyList<string> ParallelismOptions,
    string SaveSettingsLabel,
    bool SaveBelowParallelismSelector,
    string InformationStrip,
    bool InformationStripBelowSave,
    string DelegatedWorkLabel,
    string DelegatedWorkIcon,
    bool DelegatedWorkBelowInformationStrip,
    bool ControlsVisibleWhileSelected,
    bool OneOrMoreWorkers,
    bool ParallelismFitsAvailableHardwareAndThroughput,
    bool NoFixedWorkerCountRequired,
    bool DoesNotClaimConcurrentExecutionWhenQueued,
    bool MentorAllocatesAndReviewsWork,
    bool MentorCombinesResults,
    bool MentorDecomposesObjective,
    bool AllocatesSpecialistsByActualGpuCapacity,
    bool SharesAdmittedProjectContext,
    bool IsolatesConflictingWorkInBranchesOrWorktrees,
    bool DetectsConflicts,
    bool VerifiesResults,
    bool IntegratesOnlyReviewedChanges,
    bool WorkerFailurePreservesRecoverableProgress,
    bool WorkerFailurePreservesRootObjective,
    string ParallelismMeasure,
    int AvailableGpuCapacity,
    int QueuedRuns,
    int ActualConcurrentWorkers,
    string VerifiedThroughput,
    bool SettingsSaved,
    bool StoredWithTask,
    string Message,
    DateTimeOffset At);

public interface IIntegrationControlService
{
    Task<IntegrationControlDetailView> RegisterControlAsync(IntegrationControlRegisterRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationControlPresetView> RegisterPresetAsync(IntegrationControlPresetRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationControlsView> OpenControlsAsync(IntegrationControlsRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationControlsView> SelectControlRowAsync(IntegrationControlsRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationControlsView> SetControlEnabledAsync(string? taskId, string? conversationId,
        bool hasLinkedTask, string controlId, bool enabled, RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationControlsView> SaveControlSettingsAsync(IntegrationControlSettingsRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationControlPresetApplyResult> ApplyPresetAsync(IntegrationControlPresetApplyRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationControlSearchView> SearchControlsAsync(IntegrationControlSearchRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationControlSelectView> SelectControlAsync(IntegrationControlSelectRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationControlPillView> OpenControlPillAsync(IntegrationControlPillRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationControlPillView> ChangeConversationStagedControlAsync(string conversationId,
        string controlId, bool staged, RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationControlDraftRemovalView> RemoveDraftControlReferenceAsync(
        IntegrationControlDraftReferenceRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<SwarmDetailView> OpenSwarmDetailAsync(SwarmDetailRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SwarmDetailView> SaveSwarmSettingsAsync(SwarmSettingsRequest request, RequestContext ctx,
        CancellationToken ct = default);
}
