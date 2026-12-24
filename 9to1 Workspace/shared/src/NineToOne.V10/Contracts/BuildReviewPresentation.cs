namespace NineToOne.V10.Contracts;

/// <summary>Build review targets, authored-content/chrome separation and
/// desktop/mobile workspace continuity.</summary>
public sealed record BuildSourceReviewRequest(
    string ProjectId,
    string FileId,
    string Revision,
    string ProposedChange,
    bool Rejected = false,
    bool AgentAction = false,
    bool OwningAppAdditionalReviewRequired = false,
    bool GeneralWriteSettingEnabled = false);

public sealed record BuildSourceReviewView(
    string ReviewKind,
    string ProjectId,
    string FileId,
    string Revision,
    string ProposedChange,
    string State,
    bool TargetVisible,
    bool RejectionRetainsOriginalWork,
    bool AgentActionFollowsSharedAgentSpecification,
    bool OwningAppAdditionalReviewRequirementsApply,
    bool GeneralWriteSettingBypassesReview,
    string Message,
    DateTimeOffset At);

public sealed record BuildDataMutationReviewRequest(
    string ConnectionId,
    IReadOnlyList<string> AffectedRecords,
    string Mutation,
    bool Rejected = false,
    bool AiMutation = false,
    bool GeneralWriteSettingEnabled = false);

public sealed record BuildDataMutationReviewView(
    string ReviewKind,
    string ConnectionId,
    IReadOnlyList<string> AffectedRecords,
    string Mutation,
    string State,
    bool TargetVisible,
    bool RejectionRetainsOriginalWork,
    bool AiMutationRequiresSeparateApproval,
    bool GeneralWriteSettingDoesNotRemoveApproval,
    bool GeneralWriteSettingDoesNotBypassReview,
    string Message,
    DateTimeOffset At);

public sealed record BuildStacksReviewRequest(
    string ProjectId,
    string Domain,
    string BaseRevision,
    string LocalRevision,
    string IncomingRevision,
    bool Accepted = false,
    bool Rejected = false,
    bool GeneralWriteSettingEnabled = false);

public sealed record BuildStacksReviewView(
    string ReviewKind,
    string ProjectId,
    string Domain,
    string BaseRevision,
    string LocalRevision,
    string IncomingRevision,
    string State,
    bool TargetVisible,
    bool RejectionRetainsOriginalWork,
    bool AcceptedWithoutMergingDoesNotMerge,
    bool Merged,
    bool GeneralWriteSettingDoesNotBypassProtectedBoundary,
    string Message,
    DateTimeOffset At);

public sealed record BuildTerminalReviewRequest(
    string ProjectId,
    string SessionId,
    string WorkingDirectory,
    string PrivilegeContext,
    string Command,
    bool Rejected = false,
    bool GeneralWriteSettingEnabled = false);

public sealed record BuildTerminalReviewView(
    string ReviewKind,
    string ProjectId,
    string SessionId,
    string WorkingDirectory,
    string PrivilegeContext,
    string Command,
    string State,
    bool TargetVisible,
    bool RejectionRetainsOriginalWork,
    bool ReviewedNotExecuted,
    bool Executed,
    bool GeneralWriteSettingDoesNotBypassReview,
    string Message,
    DateTimeOffset At);

public sealed record BuildChromeRequest(
    string Surface,
    string Theme = "Dark",
    string Accent = "Blue",
    string AuthoredContentKind = "Site preview",
    string AuthoredColours = "Authored palette retained",
    string AuthoredTypography = "Authored typography retained",
    string AuthoredGeometry = "Authored geometry retained",
    string? ThemeAfterChange = null);

public sealed record BuildChromeView(
    string Surface,
    string SharedTypography,
    string SharedTheme,
    string SelectedAccent,
    bool ProjectHeadersSidebarsFieldsMenusActionsUseSharedChrome,
    bool StrongHeadingsAndActiveSelectionsEstablishHierarchy,
    bool QuieterGroupingKeepsDenseEditorsReadable,
    bool SourceDiagnosticsTerminalOutputUseMonospace,
    string AuthoredContentKind,
    string AuthoredContentColours,
    string AuthoredContentTypography,
    string AuthoredContentGeometry,
    bool AuthoredContentRetainsOwnColoursTypeAndGeometry,
    bool ThemeChangeChangesSurroundingControlsWithoutRestylingAuthoredOutput,
    string Message,
    DateTimeOffset At);

public sealed record BuildLayoutContinuityRequest(
    string Workspace,
    string ProjectId,
    string? SelectedRecord = null,
    bool Narrow = false,
    bool Mobile = false,
    bool Touch = false,
    string? ConfigurableOrImmersiveLayout = null,
    string? MachineOrTerminalSession = null);

public sealed record BuildLayoutContinuityView(
    string Workspace,
    string ProjectId,
    string? SelectedRecord,
    bool Narrow,
    bool Mobile,
    bool Touch,
    string? MachineOrTerminalSession,
    string DesktopLayout,
    string MobileLayout,
    bool SameProjectAndRecordsAcrossLayouts,
    bool DesktopNavigationBesidePrimaryEditor,
    bool DesktopPropertiesOrPreviewsRight,
    bool RetainsApprovedConfigurableAndImmersiveLayouts,
    bool NarrowPanelsReachableThroughLabelledNavigationOrDisclosures,
    bool RetainsExplicitPrimaryActions,
    bool SourceTablesCanvasesScrollWithinOwnViewport,
    bool SmallerScreenSelectsDifferentProject,
    bool CreatesSeparateMobilePage,
    bool ImpliesDifferentMachineOrTerminalSession,
    bool TouchControlsRetainUsableTargetSizes,
    bool KeyboardInteractionAvailable,
    string Message,
    DateTimeOffset At);

public interface IBuildReviewPresentationService
{
    Task<BuildSourceReviewView> ReviewSourceChangeAsync(BuildSourceReviewRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildDataMutationReviewView> ReviewDataMutationAsync(BuildDataMutationReviewRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildStacksReviewView> ReviewStacksConflictAsync(BuildStacksReviewRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildTerminalReviewView> ReviewTerminalCommandAsync(BuildTerminalReviewRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<BuildChromeView> OpenChromeAsync(BuildChromeRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<BuildLayoutContinuityView> OpenLayoutContinuityAsync(BuildLayoutContinuityRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
