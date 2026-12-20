namespace NineToOne.V10.Contracts;

/// <summary>Shared integration package registry for Actions, Skills and External
/// App Connectors. Packages bundle their authorities without collapsing
/// them. The manifest is inspectable without execution; installation,
/// authentication, scope authorisation and assignment remain separate.
/// Updates stage while the installed version stays active, do not inherit
/// newly requested scopes, and retain the previous version for rollback.
/// Quarantine disables execution and removes active authorisation until a
/// validated replacement is enabled again.</summary>
public sealed record IntegrationPackageItem(
    string Kind,
    string ItemId,
    string Label,
    string? Schema = null,
    string Authority = "preserved");

public sealed record IntegrationPackageRegisterRequest(
    string PackageId,
    string Name,
    string Description,
    string PackageType,
    string Version,
    string Author,
    string Origin,
    IReadOnlyList<string> RequestedScopes,
    IReadOnlyList<IntegrationPackageItem> Items,
    IReadOnlyList<string>? Dependencies = null,
    string ValidationResult = "valid");

public sealed record IntegrationPackageFilter(
    string? Search = null,
    string? PackageType = null,
    string? State = null);

public sealed record IntegrationPackageLayoutView(
    string RegistryLayout,
    bool RegistryTwoColumnsDesktop,
    bool RegistryOneColumnMobile,
    string RegistryHeaderTitle,
    string RegistryHeaderIcon,
    string RegistryHeaderIconPosition,
    string RegistryControlOrder,
    string CardLayout,
    bool CardNameTopLeft,
    bool CardUpdateBadgeTopRight,
    bool CardRoundedThinBorder,
    string CardDescriptionBadgeOrder,
    string CardInspectLabel,
    string CardInspectIcon,
    bool CardInspectPersistent,
    string CardInspectPosition,
    string PageHeaderBackLabel,
    string PageHeaderBackIcon,
    string PageHeaderBackPosition,
    string ManifestColumnLayout,
    string ManifestSectionOrder,
    string ManifestLabelStyle,
    bool ManifestHorizontalSeparators,
    string InstallButtonPosition,
    string InstallButtonEmphasis,
    string InstallButtonIcon,
    bool InstallVisibleBelowScopeList,
    bool InstallEnables,
    bool InstallConnectsCredentials,
    bool InstallAssignsPackage,
    bool InstallAuthorisesScopes,
    string LifecycleBadgeLayout,
    string LifecycleControlOrder,
    bool LifecycleControlsVisibleWithoutHover,
    bool EnableControlFirst,
    bool AuthenticationControlFollowsEnable,
    string AuthoriseScopedPosition,
    string SaveAssignmentPosition,
    string AssignmentCardColumn,
    string AssignmentScopesLabel,
    bool AssignmentCheckboxesVertical,
    bool AssignmentCheckboxSquareOnLeft,
    bool AssignmentControlsVisibleWhileCardOpen,
    bool SaveAssignmentVisibleBelowCheckboxes,
    bool QuarantinedBadgeInCardAndDetail,
    string QuarantinedBadgeStyle,
    string UpdateStageControlPosition,
    string UpdateRollbackControlPosition,
    string StagedUpdateReviewCardPosition,
    string StagedUpdateReviewCardOrder,
    string ApplyReviewedUpdateButtonPosition,
    string ApplyReviewedUpdateButtonEmphasis,
    bool UpdateControlAvailabilityDependsOnUpdateOrRetained,
    bool UpdateControlsVisibleWithoutHover);

public sealed record IntegrationPackageView(
    string PackageId,
    string PrincipalId,
    string Name,
    string Description,
    string PackageType,
    string TypeLabel,
    string Version,
    string? InstalledVersion,
    string? ActiveVersion,
    string? StagedVersion,
    string? RetainedRollbackVersion,
    bool Installed,
    bool Enabled,
    bool Authenticated,
    bool Authorised,
    bool Quarantined,
    string? QuarantineReason,
    string? QuarantineKind,
    bool ExecutionDisabled,
    string Origin,
    string Author,
    string ValidationResult,
    IReadOnlyList<string> RequestedScopes,
    IReadOnlyList<string> AuthorisedScopes,
    IReadOnlyList<string> AssignedScopes,
    string? CredentialRef,
    bool CredentialFieldShowsPlaintext,
    bool SecureCredentialField,
    IReadOnlyList<IntegrationPackageItem> Items,
    IReadOnlyList<string> Dependencies,
    bool UpdateAvailable,
    string? UpdateVersion,
    string? StagedUpdateState,
    string? StagedValidationResult,
    IReadOnlyList<string> StagedAdditionalScopes,
    string? UpdateReviewInstalledVersion,
    string? UpdateReviewProposedVersion,
    bool UpdateRollbackAvailable,
    bool PreviousVersionRetainedForRollback,
    string LifecycleState,
    string LifecycleStateBadge,
    string DiscoveryState,
    string InstalledStateLabel,
    string EnabledStateLabel,
    string AuthenticationStateLabel,
    string AuthorisationStateLabel,
    string AssignmentSummary,
    string? UpdateBadge,
    string CardBadgeOrder,
    bool ViewingManifestExecutesContent,
    bool ManifestInspectionReadOnly,
    bool SkillInstructionsAreInstructionsOnly,
    bool SkillInstructionsGrantPermission,
    bool EnabledAndAssignedSkillAvailableWithinScope,
    IntegrationPackageLayoutView Layout,
    IReadOnlyList<string> GuidedSetupSteps,
    string Message,
    DateTimeOffset UpdatedAt);

public sealed record IntegrationPackageListView(
    string PrincipalId,
    IReadOnlyList<IntegrationPackageView> Packages,
    int TotalCount,
    int ReturnedCount,
    string? Search,
    string? TypeFilter,
    string? StateFilter,
    IntegrationPackageLayoutView Layout,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationDiscoveryFilter(
    string? Category = null,
    string? Search = null,
    string? State = null);

public sealed record IntegrationEntryRouteView(
    string EntryPoint,
    string Destination,
    string FilteredView,
    string OwningDetail);

public sealed record IntegrationDiscoveryView(
    string PrincipalId,
    IReadOnlyList<string> Categories,
    IReadOnlyList<IntegrationPackageView> Packages,
    int TotalCount,
    int ReturnedCount,
    string? Category,
    string? Search,
    string? StateFilter,
    IReadOnlyList<string> GuidedSetupSteps,
    bool EachSetupStepSeparate,
    bool InstallImpliesEnable,
    bool InstallImpliesAuthentication,
    bool InstallImpliesAssignment,
    bool InstallImpliesAuthorisation,
    bool SecureCredentialField,
    bool CredentialPlaintextShown,
    bool McpTransportIsOnlyConnectorDetail,
    bool McpIsSecondDiscoverySurface,
    bool McpIsSecondActionRegistry,
    bool ModelProvidersMergedIntoConnectors,
    bool SharedPackageProvenance,
    IReadOnlyList<IntegrationEntryRouteView> EntryRoutes,
    string Layout,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationPackageUpdateStageRequest(
    string Version,
    IReadOnlyList<string> AdditionalScopes,
    string ValidationResult = "valid");

public sealed record IntegrationPackageReplacementRequest(
    string Version,
    string ValidationResult,
    IReadOnlyList<IntegrationPackageItem> Items,
    IReadOnlyList<string>? Dependencies = null,
    IReadOnlyList<string>? RequestedScopes = null);

public sealed record IntegrationPackageCallableView(
    string PackageId,
    string ContextLabel,
    string CapabilityId,
    bool Callable,
    IReadOnlyList<string> BlockingReasons,
    bool Installed,
    bool Enabled,
    bool Authenticated,
    bool Authorised,
    bool AssignedToContext,
    bool Quarantined,
    string? PermissionDecisionId,
    string? PermissionReason,
    bool ExistingActionPermissionAllowed,
    bool Executed,
    bool GrantsPermission,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationActionAttachmentView(
    string PackageId,
    string PrincipalId,
    string ActionId,
    string ContextId,
    string InlineReference,
    bool AvailableInContext,
    bool Executed,
    bool GrantsPermission,
    string ExistingPermissionPolicy,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationAttachRowView(
    string RowId,
    string Label,
    string Icon,
    int Position,
    bool FullWidth,
    string LeadingIcon,
    string? TrailingIcon,
    bool VisibleWhileOpen,
    bool AddPlusOnRight,
    bool CheckmarkWhenSelected,
    string Detail);

public sealed record IntegrationAttachSearchRequest(
    string Category,
    string Query);

public sealed record IntegrationAttachSearchItemView(
    string PackageId,
    string ItemId,
    string PackageType,
    string Kind,
    string Category,
    string Label,
    string Icon,
    bool IconBeforeLabel,
    string InlineReference,
    string? Schema,
    string? Authority);

public sealed record IntegrationAttachSearchView(
    string Category,
    string Query,
    IReadOnlyList<IntegrationAttachSearchItemView> Results,
    string ExpandedSection,
    bool SearchFieldPresent,
    bool RetainedCursor,
    bool ExistingDraftAndReferencesIntact,
    bool AddPlusOnRight,
    bool IconBeforeLabel,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationAttachSelectionRequest(
    string ExistingDraft,
    string Query,
    int QueryStart);

public sealed record IntegrationAttachSelectionView(
    string PackageId,
    string ItemId,
    string Category,
    string Kind,
    string InlineReference,
    string Draft,
    bool OnlyQueryReplaced,
    bool RetainedRestOfDraft,
    bool RetainedExistingReferences,
    bool AvailableInContext,
    bool Executed,
    bool GrantsPermission,
    string? ExistingPermissionPolicy,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationAttachCloseRequest(
    string TypedSearchText,
    string ExistingDraft,
    IReadOnlyList<string> ExistingReferences);

public sealed record IntegrationAttachCloseView(
    string CloseMethod,
    bool Closed,
    string RetainedTypedSearchText,
    string RetainedDraft,
    IReadOnlyList<string> RetainedReferences,
    string Message,
    DateTimeOffset At);

public sealed record IntegrationNavigationView(
    IReadOnlyList<IntegrationAttachRowView> AttachRows,
    IReadOnlyList<IntegrationAttachRowView> ManagementRows,
    bool AttachMenuOpen,
    bool SidebarOpen,
    bool EntryRowsVisible,
    string CloseControlLabel,
    string CloseControlIcon,
    string Message,
    DateTimeOffset At);

public interface IIntegrationPackageService
{
    Task<IntegrationPackageView> RegisterPackageAsync(IntegrationPackageRegisterRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationPackageView> OpenPackageAsync(string packageId, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationPackageListView> ListPackagesAsync(IntegrationPackageFilter? filter, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationDiscoveryView> OpenDiscoveryAsync(IntegrationDiscoveryFilter? filter, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationPackageView> InstallPackageAsync(string packageId, string expectedVersion, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationPackageView> SetEnabledAsync(string packageId, bool enabled, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationPackageView> ConnectCredentialAsync(string packageId, string credentialReference,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationPackageView> AuthoriseScopesAsync(string packageId, IReadOnlyList<string> scopes,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationPackageView> SaveAssignmentAsync(string packageId, IReadOnlyList<string> scopes,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationPackageView> StageUpdateAsync(string packageId, IntegrationPackageUpdateStageRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationPackageView> OpenUpdateReviewAsync(string packageId, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationPackageView> ApplyUpdateAsync(string packageId, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationPackageView> RollbackUpdateAsync(string packageId, RequestContext ctx,
        CancellationToken ct = default);
    Task<IntegrationPackageView> FailPackageAsync(string packageId, string kind, string reason,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationPackageView> ReplaceQuarantinedPackageAsync(string packageId,
        IntegrationPackageReplacementRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationPackageCallableView> CheckCallableAsync(string packageId, string contextLabel,
        string capabilityId, RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationActionAttachmentView> AttachActionAsync(string packageId, string itemId, string contextId,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationNavigationView> OpenNavigationAsync(RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationAttachSearchView> SearchAttachAsync(IntegrationAttachSearchRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationAttachSelectionView> SelectAttachResultAsync(string packageId, string itemId,
        IntegrationAttachSelectionRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<IntegrationAttachCloseView> CloseAttachAsync(string closeMethod, IntegrationAttachCloseRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
