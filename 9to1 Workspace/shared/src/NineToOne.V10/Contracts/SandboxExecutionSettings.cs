namespace NineToOne.V10.Contracts;

/// <summary>Sandbox page and execution settings over the canonical sandbox
/// lease/runtime state. The page links to the existing Agent test permissions,
/// command review, Virtual Device and shared permission registry views without
/// creating a sandbox or activating a test; machine settings apply only to the
/// exact selected machine. The composer Sandbox row expands inline and never
/// silently changes a running job. Boundary changes report target runtime,
/// requested boundary and future-work/restart effect; unsupported boundaries
/// are disabled with a reason; less restrictive changes require owning
/// authority and review; a sandbox label is not evidence of OS isolation.</summary>
public sealed record SandboxPageRequest(
    string? MachineId = null);

public sealed record SandboxDestinationLinkView(
    string DestinationId,
    string Label,
    string Icon,
    string ControlsDescription,
    bool OpensDestinationOnly,
    bool CreatesSandbox,
    bool ActivatesTest);

public sealed record SandboxPageView(
    string Heading,
    IReadOnlyList<string> SupportedBoundaries,
    IReadOnlyList<SandboxDestinationLinkView> DestinationLinks,
    bool UsesSameRuntimeAndMachineSettingsAsS4AndS5,
    bool OpeningDestinationCreatesSandbox,
    bool OpeningDestinationActivatesTest,
    bool MachineSettingsApplyToExactSelectedMachine,
    string? MachineId,
    string? SelectedBoundary,
    bool HumanFacingSettingGrantsBlitzLease,
    bool ModelSideAvailabilityGrantsBlitzLease,
    bool HumanFacingSettingAcceptsCommandExecution,
    bool ModelSideAvailabilityAcceptsCommandExecution,
    string Message,
    DateTimeOffset At);

public sealed record SandboxCompactRequest(
    string Runtime = "local-runtime");

public sealed record SandboxCompactView(
    string Runtime,
    string SandboxRowLabel,
    bool SandboxRowExpandsControlsInSameCompactPopup,
    bool SendsUserToSettingsPage,
    bool ImmediateAdjustmentRouteRetained,
    IReadOnlyList<string> SandboxOptions,
    bool ManageMayExposeFullerExplanationsAndDefaults,
    bool ManageDoesNotRemoveImmediateAdjustmentRoute,
    bool PermissionSelectorChangesRunningJobSilently,
    string Message,
    DateTimeOffset At);

public sealed record SandboxBoundaryChangeRequest(
    string MachineId,
    string Runtime,
    string RequestedBoundary,
    bool IsLessRestrictive = false,
    bool ReviewApproved = false);

public sealed record SandboxBoundaryChangeView(
    string ChangeId,
    string MachineId,
    string TargetRuntime,
    string RequestedBoundary,
    string PreviousBoundary,
    bool IsSupported,
    bool Disabled,
    string? UnsupportedReason,
    bool Applied,
    bool AppliesToFutureWork,
    bool RequiresSupportedRestart,
    bool RequiresOwningAuthority,
    bool RequiresReview,
    bool AuthoritySatisfied,
    bool ReviewSatisfied,
    bool SandboxLabelIsEvidenceOfOsIsolation,
    string Message,
    DateTimeOffset At);

public interface ISandboxExecutionSettingsService
{
    Task<SandboxPageView> OpenPageAsync(SandboxPageRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SandboxCompactView> OpenCompactAsync(SandboxCompactRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SandboxBoundaryChangeView> ApplyBoundaryChangeAsync(SandboxBoundaryChangeRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
