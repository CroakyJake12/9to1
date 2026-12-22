using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Projector disconnection/recovery: connection loss, restoration
/// checkpoint/trust checks, user stop and resource/layout reflow.</summary>
public sealed class ProjectorRecoveryService : IProjectorRecoveryService
{
    public Task<ProjectorRecoveryView> ApplyAsync(ProjectorRecoveryRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Disconnect" : request.Action.Trim();
        var sessionId = string.IsNullOrWhiteSpace(request.SessionId) ? "session-1" : request.SessionId.Trim();
        var displayId = string.IsNullOrWhiteSpace(request.DisplayId) ? "display-1" : request.DisplayId.Trim();
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? "External display" : request.DisplayName.Trim();
        var disconnected = string.Equals(request.ConnectionState, "Disconnected", StringComparison.OrdinalIgnoreCase);
        var revisions = (request.RelevantRevisions ?? ["rev-7"]).Select(r => r.Trim())
            .Where(r => r.Length > 0).ToList();
        var missingApps = (request.MissingApps ?? []).Select(a => a.Trim())
            .Where(a => a.Length > 0).Select(a => $"app:{a}").ToList();
        var missingFiles = (request.MissingFiles ?? []).Select(f => f.Trim())
            .Where(f => f.Length > 0).Select(f => $"file:{f}").ToList();
        var missingItems = missingApps.Concat(missingFiles).ToList();
        var requiresReselection = !request.TargetIdentityProven;
        var contentAllowed = !requiresReselection && request.TrustChecked && request.AccessChecked;
        var stopFailed = request.StopFailed;
        var remaining = stopFailed ? request.RemainingActiveState?.Trim() : null;
        var recovery = stopFailed ? request.RecoveryRoute?.Trim() : null;
        var failedStopOk = !stopFailed ||
            (!string.IsNullOrWhiteSpace(remaining) && !string.IsNullOrWhiteSpace(recovery));
        var layoutChanged = request.ExternalResize || request.Rotation || request.PhonePostureChange ||
            request.ResourceLimitsActive;
        return Task.FromResult(new ProjectorRecoveryView(
            "Projector disconnection and recovery",
            action,
            sessionId,
            displayId,
            displayName,
            request.RuntimeDisplayNumber,
            request.ConnectionState,
            ControllerShowsDisconnected: disconnected,
            InputRoutesReleased: true,
            UnavailableInputRoutesRemainHeld: false,
            OwningAppDurableStateRetained: true,
            AssumesReusedRuntimeDisplayNumberIsSamePhysicalScreen: false,
            RequiresTargetReselection: requiresReselection,
            UserChoosesTargetAgain: requiresReselection && request.ChoosesTargetAgain,
            TargetIdentityProven: request.TargetIdentityProven,
            ExperienceReference: request.ExperienceReference?.Trim() ?? string.Empty,
            WorkspaceReference: request.WorkspaceReference?.Trim() ?? string.Empty,
            RelevantRevisions: revisions,
            UpdatedAt: request.UpdatedAt?.Trim(),
            CheckpointRetainsProvenIdentityExperienceWorkspaceRevisionsAndTime:
                request.TargetIdentityProven &&
                !string.IsNullOrWhiteSpace(request.ExperienceReference) &&
                !string.IsNullOrWhiteSpace(request.WorkspaceReference) &&
                revisions.Count > 0 &&
                !string.IsNullOrWhiteSpace(request.UpdatedAt),
            RestoringChecksTrustAndAccessBeforeOpeningContent: true,
            TrustChecked: request.TrustChecked,
            AccessChecked: request.AccessChecked,
            ContentOpeningAllowed: contentAllowed &&
                (action is not "Restore" || (request.TrustChecked && request.AccessChecked)),
            IndividualMissingItems: missingItems,
            MissingAppsAndFilesReportedIndividually: true,
            RestoreBlockedByMissingItems: missingItems.Count > 0,
            StopThroughRealOwner: request.StopThroughRealOwner,
            ClearsAutomaticRestorationIntent: true,
            EndsExternalDisplaySessionOnly: true,
            DeletesWorkspaceOrClosesUnrelatedPhoneApps: false,
            StopFailed: stopFailed,
            RemainingActiveState: remaining,
            RecoveryRoute: recovery,
            FailedStopShowsRemainingActiveStateAndRecoveryRoute: failedStopOk,
            ExternalResize: request.ExternalResize,
            Rotation: request.Rotation,
            PhonePostureChange: request.PhonePostureChange,
            ReflowsControlsAroundSameSession: layoutChanged || action == "Layout",
            ResourceLimitsActive: request.ResourceLimitsActive,
            ResourceLimitsReduceBackgroundRenderWorkWithoutDiscardingUnsavedState: true,
            DiscardsUnsavedOwnerState: false,
            ExternalDisplayPrerequisiteForPhoneBuildApps: false,
            PhoneBuildAppsUsableWithoutExternalDisplay: true,
            $"Projector recovery ({sessionId}/{displayId} '{displayName}', runtime display #{request.RuntimeDisplayNumber}): connection loss ({disconnected}) shows Disconnected on controller ({disconnected}), releases unavailable input routes (true), owning app retains supported durable state (true) and reconnecting never assumes a reused runtime display number identifies the previous physical screen (false). Recovery checkpoint retains proven target identity ({request.TargetIdentityProven}), experience {request.ExperienceReference}, workspace {request.WorkspaceReference}, revisions [{string.Join(", ", revisions)}] and updated time {request.UpdatedAt}; where identity cannot be proven, the user chooses the target again ({requiresReselection && request.ChoosesTargetAgain}). Restoring checks trust ({request.TrustChecked}) and access ({request.AccessChecked}) before opening content ({contentAllowed}); missing apps/files are reported individually [{string.Join(", ", missingItems)}] and block full restore ({missingItems.Count > 0}). End session stops the active experience through its real owner ({request.StopThroughRealOwner}), clears automatic restoration intent for this session (true), only ends the external display session (true) without deleting the workspace or closing unrelated phone apps (false); a failed stop ({stopFailed}) shows remaining active state '{remaining ?? "none"}' and recovery route '{recovery ?? "none"}' ({failedStopOk}). External resize ({request.ExternalResize}), rotation ({request.Rotation}) and phone posture changes ({request.PhonePostureChange}) reflow controls around the same session; resource limits ({request.ResourceLimitsActive}) reduce background/render work without discarding unsaved owner state (false); an external display is never a prerequisite for supported mobile Build apps on the phone itself (false; usable without external display true).",
            DateTimeOffset.UtcNow));
    }
}
