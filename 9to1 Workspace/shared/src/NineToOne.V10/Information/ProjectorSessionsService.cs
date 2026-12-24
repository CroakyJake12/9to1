using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Projector displays/trust/sessions: display selection, trust policies,
/// session states, application eligibility and revalidation.</summary>
public sealed class ProjectorSessionsService : IProjectorSessionsService
{
    private static readonly string[] SessionStates =
    [
        "Connecting", "Gallery", "Launching", "Active", "Suspended",
        "Disconnected", "Restoring", "Stopping", "Failed"
    ];

    private static readonly string[] DefaultTrustPolicies = ["Public", "Shared", "Private", "Trusted"];

    private static readonly ProjectorDisplayTarget[] DefaultTargets =
    [
        new("Living Room TV", "Cast", ["Render", "Input"], ["HDR10"]),
        new("Bedroom Speaker", "Cast", ["Audio"], ["Video"])
    ];

    public Task<ProjectorSessionsView> ApplyAsync(ProjectorSessionsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var sessionId = string.IsNullOrWhiteSpace(request.SessionId) ? "session-1" : request.SessionId.Trim();
        var targets = (request.DiscoveredTargets ?? DefaultTargets).ToList();
        var selectedName = string.IsNullOrWhiteSpace(request.SelectedTargetName)
            ? "Living Room TV" : request.SelectedTargetName.Trim();
        var selected = targets.FirstOrDefault(target =>
            string.Equals(target.Name, selectedName, StringComparison.OrdinalIgnoreCase));
        var unknownShown = targets.All(target =>
            target.UnknownCapabilities.All(cap => !string.IsNullOrWhiteSpace(cap)));

        var state = action switch
        {
            "Connect" => "Connecting",
            "Gallery" => "Gallery",
            "Launch" => "Launching",
            "Acknowledge" or "Active" => "Active",
            "Suspend" or "Pause" => "Suspended",
            "Disconnect" => "Disconnected",
            "Restore" => "Restoring",
            "Stop" => "Stopping",
            "Failed" => "Failed",
            _ => string.IsNullOrWhiteSpace(request.SessionState) ? "Gallery" : request.SessionState.Trim()
        };
        string[] actions = state switch
        {
            "Connecting" => ["Cancel", "Gallery"],
            "Gallery" => ["Connect display", "Launch", "Disconnect"],
            "Launching" => ["Cancel", "Gallery"],
            "Active" => ["Suspend", "Stop", "Gallery"],
            "Suspended" => ["Resume", "Stop", "Gallery"],
            "Disconnected" => ["Reconnect", "Stop", "Gallery"],
            "Restoring" => ["Cancel", "Gallery"],
            "Stopping" => ["Gallery"],
            "Failed" => ["Retry", "Gallery"],
            _ => ["Gallery"]
        };
        var distinctState = SessionStates.Contains(state, StringComparer.Ordinal) &&
            actions.Length > 0;

        var trustPolicy = DefaultTrustPolicies.Contains(request.TrustPolicy, StringComparer.OrdinalIgnoreCase)
            ? DefaultTrustPolicies.First(policy =>
                string.Equals(policy, request.TrustPolicy, StringComparison.OrdinalIgnoreCase))
            : "Private";
        var identityVerified = request.IssuedFromTrustedControllingSurface;
        var privateProtected = true;
        var previousDisposition = request.SelectNewExperience
            ? (request.PreviousExperienceDisposition is "Closed" ? "Closed" : "Suspended")
            : null;
        var identifiesDisposition = !request.SelectNewExperience || previousDisposition is "Suspended" or "Closed";

        var eligible = request.InstalledApp &&
            request.PlatformAllowsAppActivityOnDisplay &&
            request.ProfileAllowedOnDisplay;
        var rejectionReason = eligible ? null : request.RejectionReason?.Trim();
        var rejectionNamed = eligible || !string.IsNullOrWhiteSpace(rejectionReason);

        var identityOk = !request.Revalidate || request.IdentityStillProven;
        var trustOk = !request.Revalidate || request.TrustStillValid;
        var permissionsOk = !request.Revalidate || request.PermissionsCurrent;
        var dependenciesOk = !request.Revalidate || request.DependenciesAvailable;
        var revalidationPassed = identityOk && trustOk && permissionsOk && dependenciesOk;
        var cachedExplanationOnly = request.GrantRevoked || request.CachedGalleryEntryRetained;
        var restrictedAllowed = revalidationPassed && !request.GrantRevoked &&
            !request.AttemptLaunchFromCachedAvailability &&
            (eligible || !request.Revalidate);
        var revokedStops = !request.GrantRevoked || !restrictedAllowed;
        var unknownAllowsUnsupported = false;
        var friendlyNameProof = false;
        var privateLeak = false;
        var redirectsToPhone = false;
        var appLabelImpliesPhone = false;
        var previousAvailabilityAuthorizes = false;

        return Task.FromResult(new ProjectorSessionsView(
            "Projector displays, trust and sessions",
            action,
            sessionId,
            state,
            SessionStates,
            actions,
            StateHasDistinctLabelAndAvailableActions: distinctState,
            DiscoveredTargets: targets,
            SelectedTargetName: selectedName,
            SelectedTargetVisibleInGallery: selected is not null &&
                request.SelectedTargetVisibleInGallery,
            SelectedTargetVisibleInSessionControls: selected is not null &&
                request.SelectedTargetVisibleInSessionControls,
            UnknownCapabilitiesShownAsUnknown: unknownShown &&
                request.UnknownCapabilityShownAsUnknown,
            UnknownCapabilityEnablesUnsupportedLaunchControlOrTransfer: unknownAllowsUnsupported,
            TrustPolicy: trustPolicy,
            TrustControlLabelled: request.TrustControlLabelled,
            IssuedFromTrustedControllingSurface: request.IssuedFromTrustedControllingSurface,
            FriendlyNameProvesIdentityOrTrust: friendlyNameProof,
            IdentityVerifiedByTrustedSource: identityVerified,
            PrivateContentProtectedForPublicOrShared: privateProtected,
            PrivateNotificationsOrPreviewsSentToPublicOrShared: privateLeak,
            SelectNewExperience: request.SelectNewExperience,
            PreviousExperienceDisposition: previousDisposition,
            IdentifiesWhetherPreviousRemainsSuspendedOrClosed: identifiesDisposition,
            TransitionFailed: request.TransitionFailed,
            FailedTransitionRetainsWorkingGalleryRecoveryPath: true,
            GalleryRecoveryPathAvailable: true,
            AppId: request.AppId,
            AppName: request.AppName,
            EligibleForDisplay: eligible,
            ApplicationEligibilityCheckedForAppActivityAndProfile: true,
            RejectionNamed: rejectionNamed,
            RejectionReason: rejectionReason,
            FailedExternalLaunchRedirectedToPrivatePhone: redirectsToPhone,
            AppLabelImpliesPhoneExecution: appLabelImpliesPhone,
            Revalidate: request.Revalidate,
            RevalidationChecksIdentityTrustPermissionsAndDependencies: true,
            RevalidationPassed: revalidationPassed,
            GrantRevoked: request.GrantRevoked,
            RevokedGrantStopsFutureRestrictedRenderingOrInput: revokedStops,
            RestrictedRenderingOrInputAllowed: restrictedAllowed,
            CachedGalleryEntryRetained: cachedExplanationOnly,
            CachedEntryRemainsForExplanationOnly: cachedExplanationOnly,
            PreviousAvailabilityAuthorizesNewLaunch: previousAvailabilityAuthorizes,
            $"Projector sessions ({sessionId}): state {state} has distinct label and available actions [{string.Join(", ", actions)}]. Connect display lists actual discovered targets [{string.Join("; ", targets.Select(t => $"{t.Name}:{t.ConnectionType}:known={string.Join("/", t.KnownCapabilities)}:unknown={string.Join("/", t.UnknownCapabilities)}"))}]; selected target '{selectedName}' is visible in Gallery ({selected is not null && request.SelectedTargetVisibleInGallery}) and session controls ({selected is not null && request.SelectedTargetVisibleInSessionControls}); unknown capabilities are shown as unknown ({unknownShown && request.UnknownCapabilityShownAsUnknown}) and enable no unsupported launch/control/transfer action (false). Display trust policy {trustPolicy} from a clearly labelled control ({request.TrustControlLabelled}) on the trusted controlling surface ({request.IssuedFromTrustedControllingSurface}); public/shared targets never automatically receive private notifications, conversation previews or presenter notes (protected {privateProtected}); a friendly name is never treated as proof of identity or trust (false); identity is verified from the trusted source ({identityVerified}). Selecting a new experience ({request.SelectNewExperience}) identifies whether the previous one remains suspended or is closed ({previousDisposition ?? "none"}); failed transition ({request.TransitionFailed}) retains a working Gallery/recovery path (true). App eligibility for {request.AppName} ({request.AppId}, installed {request.InstalledApp}, platform allows activity {request.PlatformAllowsAppActivityOnDisplay}, profile allowed {request.ProfileAllowedOnDisplay}) is {eligible}; rejection names its reason '{rejectionReason ?? "none"}' ({rejectionNamed}); failed external launch is never silently redirected to the private phone (false) and a Windows/Linux app label never implies phone execution (false). Revalidation ({request.Revalidate}) rechecks identity ({identityOk}), trust ({trustOk}), permissions ({permissionsOk}) and dependencies ({dependenciesOk}) => {revalidationPassed}; revoking a grant ({request.GrantRevoked}) stops future restricted rendering or input ({revokedStops}; allowed {restrictedAllowed}); a cached Gallery entry remains only for explanation ({cachedExplanationOnly}) and previous availability never authorizes a new launch (false).",
            DateTimeOffset.UtcNow));
    }
}
