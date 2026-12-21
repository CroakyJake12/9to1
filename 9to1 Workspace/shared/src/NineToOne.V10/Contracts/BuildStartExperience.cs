namespace NineToOne.V10.Contracts;

/// <summary>Build project start page: start actions/cards, project rows,
/// search/filters/pins and Open existing work over the project workspace
/// store.</summary>
public sealed record BuildStartCardView(
    string CardId,
    string Label,
    string Explanation,
    string LargeLeadingIcon,
    string RightArrow,
    bool HoverChangesBackgroundAndAccentEdge,
    bool RemainsVisibleWithoutHover,
    bool OpensNewProjectForm,
    bool OpensExistingWork,
    bool ExtensionStartingPointPreselected);

public sealed record BuildProjectRowView(
    string RowId,
    bool IsSetupDraft,
    string AppIcon,
    string Name,
    string Description,
    string Location,
    string SavingStateBadge,
    string ProjectType,
    bool Pinned,
    string PinLabel,
    string PinHoverLabel,
    string OpenIcon,
    string OpenHoverLabel,
    bool PinButtonCompact,
    bool OpenButtonCompact,
    bool NameAndOpenOpenOwningWorkspace,
    bool SetupDraftOpensSavedSetupDetail,
    string? OwningWorkspace,
    string? SetupDetail);

public sealed record BuildStartRequest(
    string ActiveFilter = "Recent",
    string? Search = null);

public sealed record BuildStartPageView(
    string Caption,
    string Heading,
    string Introduction,
    string OpenProjectLabel,
    string OpenProjectIcon,
    string NewProjectLabel,
    string NewProjectIcon,
    bool NewProjectFilled,
    bool HeadingActionGroupAtRight,
    bool StartCardsRunLeftToRight,
    IReadOnlyList<BuildStartCardView> StartCards,
    string YourProjectsHeading,
    string YourProjectsSupportingText,
    string SearchLabel,
    string SearchIcon,
    string? Search,
    IReadOnlyList<string> Filters,
    string ActiveFilter,
    bool SelectedFilterFilledState,
    IReadOnlyList<BuildProjectRowView> Rows,
    int DisplayedCount,
    string? EmptyStateKind,
    string? EmptyStateExplanation,
    string? EmptyStateIcon,
    string ClearSearchLabel,
    bool ClearSearchVisible,
    bool EmptyPinnedExplainsHowToPopulate,
    bool EmptySetupDraftsExplainsHowToPopulate,
    bool ClearSearchAndEscapeClearQuery,
    bool ClearSearchDoesNotRemoveProjectsOrSetupDrafts,
    string Message,
    DateTimeOffset At);

public sealed record BuildNewProjectFormRequest(
    bool ExtensionStartingPoint = false);

public sealed record BuildNewProjectFormView(
    string FormIdentity,
    string Title,
    string StartingPoint,
    bool ExtensionStartingPointPreselected,
    bool SameNewProjectForm,
    string Message,
    DateTimeOffset At);

public sealed record BuildPinResultView(
    string ProjectId,
    bool Pinned,
    bool FocusReturnsToPinControl,
    bool OnlyThatProjectChanged,
    string Message,
    DateTimeOffset At);

public sealed record BuildProjectOpenView(
    string RowId,
    bool IsSetupDraft,
    string? ProjectId,
    string ProjectType,
    string? OwningWorkspace,
    bool OpensOwningWorkspace,
    bool OpensSavedSetupDetail,
    bool OpensUnrelatedCodeProject,
    string? SetupDetail,
    string Message,
    DateTimeOffset At);

public sealed record BuildExistingWorkRequest(
    string? Search = null);

public sealed record BuildExistingWorkView(
    string Heading,
    bool SameLeftNavigation,
    string BackToProjectsLabel,
    bool BackToProjectsAtRight,
    string OpenFolderIcon,
    string OpenFolderLabel,
    string ExplanationFilesAndSourceRetained,
    string BrowseInFilesLabel,
    string BrowseInFilesIcon,
    bool BrowseInFilesAtRight,
    bool ActionEntersFilesToLocateSource,
    string AvailableProjectsHeading,
    string SearchLabel,
    string? Search,
    IReadOnlyList<BuildProjectRowView> Rows,
    bool EachListedProjectOpensRetainedDestination,
    bool SearchCreatesCopy,
    bool RequiresRewriteToNewFormat,
    string Message,
    DateTimeOffset At);

public interface IBuildStartExperienceService
{
    Task<BuildStartPageView> OpenStartPageAsync(BuildStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<BuildNewProjectFormView> OpenNewProjectFormAsync(BuildNewProjectFormRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildPinResultView> TogglePinAsync(string projectId, RequestContext ctx, CancellationToken ct = default);
    Task<BuildProjectOpenView> OpenProjectRowAsync(string rowId, RequestContext ctx, CancellationToken ct = default);
    Task<BuildExistingWorkView> OpenExistingWorkAsync(BuildExistingWorkRequest request, RequestContext ctx,
        CancellationToken ct = default);
}
