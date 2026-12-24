namespace NineToOne.V10.Contracts;

/// <summary>Accessible management surfaces: overlays, async operation
/// outcomes, empty/unavailable view explanations and device/responsive
/// continuity.</summary>
public sealed record ManagementOverlayRequest(
    string Surface,
    string TriggerId,
    string OverlayKind,
    string? Title = null,
    string? Target = null,
    string? Consequences = null,
    string? TopmostSurface = "Overlay",
    string? OpenerId = null,
    bool RecordNoLongerExists = false,
    bool PermissionOrBillingDecision = false);

public sealed record ManagementOverlayView(
    string Surface,
    string OverlayKind,
    string? TopmostSurface,
    bool OpensBesideTrigger,
    bool RemainsInsideAvailableContentBounds,
    bool DialogTitleCentred,
    bool DialogTargetAndConsequencesCentredAboveActions,
    string CancelLabel,
    string CommitLabel,
    bool ExplicitCancelAndCommitActions,
    bool CancelBeforeCommit,
    bool EscapeClosesOnlyTopmostReversibleSurface,
    bool FocusReturnsToOpener,
    bool FocusReturnsToStableListPositionIfRecordGone,
    bool PermissionOrBillingDecisionHiddenBehindAnotherPopup,
    string Message,
    DateTimeOffset At);

public sealed record ManagementAsyncStartRequest(
    string OperationId,
    string Operation,
    string AffectedAccountDeviceOrOrganisation,
    bool CanCancel = true);

public sealed record ManagementAsyncOperationView(
    string OperationId,
    string Operation,
    string AffectedAccountDeviceOrOrganisation,
    string State,
    bool InFlight,
    bool DuplicateSubmissionPrevented,
    bool DuplicateBlocked,
    bool SafeNavigationRetained,
    bool SupportedCancellation,
    bool CanCancel,
    bool TimeoutOrLossOfAcknowledgement,
    bool RetryReconcilesOriginalRequestFirst,
    bool ReconciliationPerformed,
    string RetryLabel,
    bool PageClosed,
    bool LabelsCompletedOnClose,
    bool ReopeningRetrievesActualState,
    string StatusLabel,
    string Message,
    DateTimeOffset At);

public sealed record ManagementAsyncTimeoutRequest(
    string OperationId,
    bool AcknowledgementLost = true);

public sealed record ManagementAsyncCompleteRequest(
    string OperationId,
    string ActualState);

public sealed record ManagementEmptyRequest(
    string Surface,
    string Kind,
    string? Scope = null,
    string? Query = null,
    string? AccessRoute = null);

public sealed record ManagementEmptyView(
    string Surface,
    string Kind,
    string Explanation,
    string? Scope,
    string? Query,
    bool RestrainedProgressIndicationOnly,
    bool LoadingUsesNoFabricatedRowsOrValues,
    bool AccessDenialRetainsSelectedScope,
    bool OffersActualAccessRoute,
    string? AccessRoute,
    bool SwitchesAccountsToAppearPopulated,
    bool ExposesAnotherOrganisationToAppearPopulated,
    string Message,
    DateTimeOffset At);

public sealed record ManagementResponsiveRequest(
    string Surface,
    string SelectedPage,
    string SelectedScope,
    string? SelectedRecord = null,
    string? RecoverableDraft = null,
    bool Resized = false,
    bool Rotated = false,
    bool MobileViewRecreated = false,
    string? Action = null,
    string? ActionTarget = null,
    string? ActionState = null);

public sealed record ManagementResponsiveView(
    string Surface,
    string SelectedPage,
    string SelectedScope,
    string? SelectedRecord,
    string? RecoverableDraft,
    bool Resized,
    bool Rotated,
    bool MobileViewRecreated,
    bool RetainsSelectedPage,
    bool RetainsSelectedScope,
    bool RetainsSelectedRecord,
    bool RetainsRecoverableDraft,
    bool TablesAdaptIntoAlignedCompactRowsOrStackedDetailBeforeControlsBecomeInaccessible,
    bool ScreenReaderLabelsIncludeActionTargetAndState,
    string ScreenReaderLabel,
    bool IconColourHoverAndPointerPrecisionAreNotOnlyMeans,
    bool ControlsAccessible,
    string Message,
    DateTimeOffset At);

public interface IAccessibleManagementService
{
    Task<ManagementOverlayView> OpenOverlayAsync(ManagementOverlayRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ManagementAsyncOperationView> StartAsync(ManagementAsyncStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ManagementAsyncOperationView> AttemptDuplicateSubmissionAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default);
    Task<ManagementAsyncOperationView> TimeoutAsync(ManagementAsyncTimeoutRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ManagementAsyncOperationView> RetryAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default);
    Task<ManagementAsyncOperationView> CompleteAsync(ManagementAsyncCompleteRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<ManagementAsyncOperationView> ClosePageAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default);
    Task<ManagementAsyncOperationView> ReopenAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default);
    Task<ManagementEmptyView> ExplainEmptyAsync(ManagementEmptyRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ManagementResponsiveView> OpenResponsiveAsync(ManagementResponsiveRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
