namespace NineToOne.V10.Contracts;

/// <summary>Build compact project start, New project setup form, setup drafts
/// and creation of the usable project over the project workspace store.</summary>
public sealed record BuildCompactStartRequest(
    string ActiveFilter = "Recent",
    string? Search = null);

public sealed record BuildCompactProjectRowView(
    string RowId,
    bool IsSetupDraft,
    string AppIcon,
    string Name,
    string Status,
    string State,
    string ProjectType,
    string PinLabel,
    string PinHoverLabel,
    string OpenLabel,
    string OpenHoverLabel,
    bool StateAndTypeBeneathName,
    bool LocationOmitted,
    bool PinAndOpenReachable);

public sealed record BuildCompactStartView(
    string Caption,
    string Heading,
    string Introduction,
    bool BuildNavigationReachableThroughLabelledPanel,
    string NavigationPanelLabel,
    string HomeReturnLabel,
    string HomeReturnIcon,
    string BuildProjectsReturnLabel,
    string BuildProjectsReturnIcon,
    bool HeadingActionsWrap,
    bool StartCardsFormVerticalList,
    bool ProjectSearchBelowSectionHeading,
    IReadOnlyList<BuildCompactProjectRowView> Rows,
    bool SetupFormAndSummaryBecomeOneScrollingColumn,
    bool PrimaryControlsRemainVisible,
    bool InputLabelsRemainVisible,
    bool ShrinksDesktopPageIntoUnreadableMiniature,
    string Message,
    DateTimeOffset At);

/// <summary>Installed target SDK metadata used by the Extension starting point.
/// Missing metadata keeps Target and Contribution disabled and empty.</summary>
public sealed record BuildExtensionSdkTarget(
    string TargetId,
    string Label,
    IReadOnlyList<string> CompatibleContributions);

public sealed record BuildExtensionSdkMetadata(
    bool Available,
    IReadOnlyList<BuildExtensionSdkTarget>? Targets = null,
    string? UnavailableText = null);

public sealed record BuildNewProjectSetupRequest(
    string? ProjectName = null,
    string? DestinationFolder = null,
    string? StartingPoint = null,
    string? SelectedTarget = null,
    string? SelectedContribution = null,
    BuildExtensionSdkMetadata? ExtensionSdk = null,
    bool DestinationAccessVerified = false,
    bool EnvironmentCompatible = false,
    string? EnvironmentState = null,
    string? EnvironmentExplanation = null,
    bool FocusProjectName = false);

public sealed record BuildSetupFieldView(
    string FieldId,
    string Label,
    string? Value,
    string? Placeholder,
    bool Required,
    string? HelperText,
    string? Error,
    bool Focused);

public sealed record BuildStartingPointCardView(
    string OptionId,
    string Label,
    string Description,
    string Icon,
    bool Selected,
    bool AccentOutline,
    bool TintedFill,
    bool KeyboardFocusSeparatelyVisible,
    bool RadioChoice);

public sealed record BuildSetupSummaryRowView(
    string Label,
    string Value);

public sealed record BuildSetupEnvironmentView(
    string Icon,
    string State,
    string Explanation,
    bool Available,
    bool IdentifiesRequiredDestinationAccess,
    bool IdentifiesToolchainOrSdkChecks,
    bool FormRemainsEditable,
    bool SaveDraftAvailable,
    bool DistinguishesRetainedSetupFromCreatedSource);

public sealed record BuildNewProjectSetupFormView(
    string FormIdentity,
    string Title,
    string SectionHeading,
    bool LargerFormOnLeft,
    bool SummaryOnRight,
    bool FormRetained,
    int SetupSectionCount,
    BuildSetupFieldView ProjectName,
    BuildSetupFieldView DestinationFolder,
    string StartingPointHeading,
    IReadOnlyList<BuildStartingPointCardView> StartingPoints,
    bool ExtensionContributionVisible,
    bool TargetAndContributionPaired,
    string TargetLabel,
    string ContributionLabel,
    string? TargetExplanation,
    IReadOnlyList<string> AvailableTargets,
    IReadOnlyList<string> AvailableContributions,
    string? SelectedTarget,
    string? SelectedContribution,
    bool InstalledTargetSdkMetadataAvailable,
    bool BothChoicesDisabled,
    string? UnavailableText,
    bool PartialSetupDraftAllowedWithChoicesUnset,
    bool InventsSupportedTargets,
    bool TreatsUnverifiedContributionAsCompatible,
    IReadOnlyList<BuildSetupSummaryRowView> SummaryRows,
    BuildSetupEnvironmentView Environment,
    IReadOnlyList<string> Errors,
    string? InlineError,
    string StatusArea,
    IReadOnlyList<string> FooterActions,
    bool CancelFirst,
    bool CheckAndCreateIconCheckmark,
    bool SaveDraftFilled,
    string SaveDraftIcon,
    bool PreservesEnteredFields,
    bool CanSaveDraft,
    string Message,
    DateTimeOffset At);

public sealed record BuildSetupValidationRequest(
    string? DraftId,
    string? ProjectName,
    string? DestinationFolder,
    string? StartingPoint,
    string? SelectedTarget = null,
    string? SelectedContribution = null,
    BuildExtensionSdkMetadata? ExtensionSdk = null,
    bool DestinationAccessVerified = false,
    bool EnvironmentCompatible = false);

public sealed record BuildSetupCheckView(
    bool InputsValid,
    IReadOnlyList<string> Errors,
    string? InlineError,
    string StatusArea,
    bool PreservesEnteredFields,
    BuildSetupFieldView ProjectName,
    BuildSetupFieldView DestinationFolder,
    bool WaitingForDestinationAccess,
    bool WaitingForEnvironment,
    IReadOnlyList<string> MissingChecks,
    bool CanCreate,
    bool ReplacesFormWithSuccessScreen,
    BuildNewProjectSetupFormView Form,
    string Message,
    DateTimeOffset At);

public sealed record BuildSaveSetupDraftRequest(
    string? DraftId,
    string? ProjectName,
    string? DestinationFolder,
    string? StartingPoint,
    string? SelectedTarget = null,
    string? SelectedContribution = null,
    BuildExtensionSdkMetadata? ExtensionSdk = null);

public sealed record BuildSetupSaveReceiptView(
    bool Saved,
    bool UpdatedExistingDraft,
    string? DraftId,
    bool OpenedDetailPage,
    bool SourceFilesNotCreated,
    bool SourceFilesCreated,
    string ReceiptText,
    DateTimeOffset At);

public sealed record BuildSaveSetupDraftResultView(
    bool Saved,
    bool UpdatedExistingDraft,
    IReadOnlyList<string> Errors,
    string? InlineError,
    bool PreservesEnteredFields,
    BuildSetupSaveReceiptView? Receipt,
    BuildSetupDraftDetailView? DetailPage,
    string Message,
    DateTimeOffset At);

public sealed record BuildCancelSetupRequest(
    string? DraftId = null);

public sealed record BuildCancelSetupView(
    bool ReturnsToProjects,
    bool StartsSourceCreation,
    bool SavesNewSetup,
    string ReturnsToLabel,
    bool NavigationBackToProjectsDistinctFromSavingNewSetup,
    string Message,
    DateTimeOffset At);

public sealed record BuildSetupDraftDetailView(
    bool HasSelection,
    string? DraftId,
    string? ProjectName,
    string? StatusLabel,
    string? OverviewHeading,
    string? TemplateIcon,
    bool ExplanationSetupIsSaved,
    bool FinishSetupActionFilled,
    IReadOnlyList<string> UpperRightActions,
    string? EditSetupLabel,
    string? EditSetupIcon,
    string? AllProjectsLabel,
    string? AllProjectsIcon,
    IReadOnlyList<BuildSetupSummaryRowView> Facts,
    string? ExtensionTargetState,
    string? ExtensionContributionState,
    bool FactsRemainAboutSelectedDraftWhenAnotherProjectOpened,
    string? SelectedProjectIdOpenedElsewhere,
    IReadOnlyList<string> NextSteps,
    bool NumberedNextSteps,
    bool DestinationCheckingPreservesExistingFiles,
    bool EnvironmentCheckingIdentifiesTemplateRequirements,
    string? EmptyHeading,
    string? OpenProjectAction,
    bool ManufacturesNewProject,
    bool SubstitutesDifferentProjectContent,
    BuildNewProjectSetupFormView? ResumedForm,
    string? FocusedField,
    string Message,
    DateTimeOffset At);

public sealed record BuildResumeSetupRequest(
    string? DraftId = null,
    BuildExtensionSdkMetadata? ExtensionSdk = null);

public sealed record BuildCreateUsableProjectRequest(
    string? DraftId,
    string? ProjectName,
    string? DestinationFolder,
    string? StartingPoint,
    string? SelectedTarget = null,
    string? SelectedContribution = null,
    BuildExtensionSdkMetadata? ExtensionSdk = null,
    bool DestinationAccessVerified = true,
    bool EnvironmentCompatible = true,
    bool DependencyValidationSucceeded = true,
    bool SourceCreationSucceeded = true,
    bool ResultConfirmed = true);

public sealed record BuildUsableProjectView(
    bool Created,
    bool UsableProjectOpened,
    string? ProjectId,
    string? Name,
    string? Destination,
    string? StartingPoint,
    string? SetupDraftId,
    string SourceState,
    bool SourceCreationConfirmed,
    string? FailedStage,
    bool RetainsSetupForCorrectionOrRetry,
    bool SavedSetupDraftRemainsAvailable,
    bool MislabelsSetupAsCreatedSource,
    bool SameProjectIdentityForCodeSitesStacks,
    IReadOnlyList<string> ContinuationWorkspaces,
    string Message,
    DateTimeOffset At);

public interface IBuildSetupFlowService
{
    Task<BuildCompactStartView> OpenCompactStartAsync(BuildCompactStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<BuildNewProjectSetupFormView> OpenNewProjectSetupAsync(BuildNewProjectSetupRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildSetupCheckView> CheckNewProjectSetupAsync(BuildSetupValidationRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildSaveSetupDraftResultView> SaveNewProjectDraftAsync(BuildSaveSetupDraftRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildCancelSetupView> CancelNewProjectSetupAsync(BuildCancelSetupRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildSetupDraftDetailView> OpenSetupDraftDetailAsync(string? draftId, RequestContext ctx,
        CancellationToken ct = default);
    Task<BuildSetupDraftDetailView> ResumeSetupAsync(BuildResumeSetupRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<BuildUsableProjectView> CreateUsableProjectAsync(BuildCreateUsableProjectRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
