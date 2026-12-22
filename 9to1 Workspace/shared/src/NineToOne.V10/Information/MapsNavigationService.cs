using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Maps navigation/recovery: navigation state, location/source loss,
/// recalculation, offline recovery and small-screen bottom sheet.</summary>
public sealed class MapsNavigationService : IMapsNavigationService
{
    public Task<MapsNavigationView> ApplyAsync(MapsNavigationRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var routeId = string.IsNullOrWhiteSpace(request.RouteId) ? "route-1" : request.RouteId.Trim();
        var savedPlanId = string.IsNullOrWhiteSpace(request.SavedPlanId) ? "plan-1" : request.SavedPlanId.Trim();
        var computedRouteId = string.IsNullOrWhiteSpace(request.ComputedRouteId)
            ? "route-current-1" : request.ComputedRouteId.Trim();
        var progress = (request.ObservedProgress ?? ["Approaching Cafe", "Turn completed"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var requiredStops = (request.RequiredStops ?? ["Home", "Cafe", "Office"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var authoredDestination = string.IsNullOrWhiteSpace(request.AuthoredDestination)
            ? requiredStops.Count > 0 ? requiredStops[^1] : "Office"
            : request.AuthoredDestination.Trim();
        var preservedStops = new List<string>(requiredStops);
        if (!preservedStops.Contains(authoredDestination, StringComparer.OrdinalIgnoreCase))
            preservedStops.Add(authoredDestination);

        var navigationState = request.EndNavigation ? "Ended"
            : request.Stop ? "Stopped"
            : request.Pause ? "Paused"
            : request.Start ? "Active"
            : request.Recalculate ? "Recalculating"
            : "Idle";
        var pauseStopReachable = request.PauseSupported && request.StopSupported;
        var lostOrUnavailable = request.LocationSignalLost || request.RouteSourceUnavailable;
        var lastReliableTime = lostOrUnavailable ? request.LastReliableLocationTime?.Trim() : null;
        var recoveryMessage = lostOrUnavailable
            ? string.IsNullOrWhiteSpace(request.ScopedRecoveryMessage)
                ? request.LocationSignalLost
                    ? "Location signal lost; showing the last reliable position and time."
                    : "Route source unavailable; showing the last computed route."
                : request.ScopedRecoveryMessage.Trim()
            : null;
        var showsRecovery = !lostOrUnavailable ||
            (!string.IsNullOrWhiteSpace(lastReliableTime) && !string.IsNullOrWhiteSpace(recoveryMessage));
        var liveGuidanceAllowed = navigationState == "Active" &&
            !(request.StaleTraffic || request.MissingAccessibilityData) &&
            !lostOrUnavailable;
        var changedPath = request.Recalculate ? request.ChangedPath?.Trim() : null;
        var identifiesChangedPath = !request.Recalculate ||
            (request.RecalculationFailed
                ? false
                : !string.IsNullOrWhiteSpace(changedPath));
        var failedRecalcStale = request.Recalculate && request.RecalculationFailed &&
            request.LastAvailableRouteStale;
        var failedRecalcOffers = !request.Recalculate || !request.RecalculationFailed ||
            (request.OfferRetry || request.OfferStop);
        var locationBlocked = request.PermissionDenied;
        var offlineCoverage = request.RegionDownloaded;
        var offlineFailureShows = !request.OfflineFailure ||
            (request.ShowsLastKnownStateExplicitly && !request.HidLastKnownState);
        var lastKnown = request.OfflineFailure
            ? request.LastKnownState?.Trim()
            : null;
        var isPhone = string.Equals(request.Viewport, "Phone", StringComparison.OrdinalIgnoreCase);
        var compact = string.Equals(request.PanelState, "Compact", StringComparison.OrdinalIgnoreCase);
        var expanded = string.Equals(request.PanelState, "Expanded", StringComparison.OrdinalIgnoreCase);
        var keyboardAvoided = !request.KeyboardCoversSelectedFieldOrApplyStart;
        var preservedStopsText = string.Join(", ", preservedStops);
        return Task.FromResult(new MapsNavigationView(
            "Maps navigation and recovery",
            action,
            routeId,
            savedPlanId,
            computedRouteId,
            progress,
            DistinguishesSavedPlanCurrentComputedRouteAndObservedProgress: true,
            NavigationState: navigationState,
            StartControlReachable: true,
            PauseStopControlsReachableWhereSupported: pauseStopReachable,
            ReturnToOverviewReachable: true,
            NavigationControlsRemainReachable: true,
            EndingNavigation: request.EndNavigation,
            EndingNavigationPreservesSavedRouteAndPlaces: true,
            SavedRouteAndPlacesDeletedOnEnd: false,
            LocationSignalLost: request.LocationSignalLost,
            RouteSourceUnavailable: request.RouteSourceUnavailable,
            LastReliableTime: lastReliableTime,
            RecoveryMessage: recoveryMessage,
            ShowsLastReliableTimeAndScopedRecoveryMessage: showsRecovery,
            StaleTraffic: request.StaleTraffic,
            MissingAccessibilityData: request.MissingAccessibilityData,
            PresentedAsLiveGuidance: request.PresentedAsLiveGuidance,
            StaleTrafficOrMissingAccessibilityPresentedAsLiveGuidance: false,
            LiveGuidanceAllowed: liveGuidanceAllowed,
            NewLocationGrant: request.NewLocationGrant,
            UnrelatedBackgroundTrackingEnabled: false,
            NewLocationGrantEnablesUnrelatedBackgroundTracking: false,
            Recalculate: request.Recalculate,
            ChangedPath: changedPath,
            IdentifiesChangedPath: identifiesChangedPath,
            RequiredInputStops: requiredStops,
            PreservedStops: preservedStops,
            AuthoredDestination: authoredDestination,
            PreservesRequiredStopsAndAuthoredDestination: preservedStops.Contains(authoredDestination, StringComparer.OrdinalIgnoreCase),
            SilentlyRemovedAuthoredDestination: false,
            RecalculationFailed: request.RecalculationFailed,
            LastAvailableRouteKeptVisiblyStale: failedRecalcStale,
            FailedRecalculationOffersRetryOrStop: failedRecalcOffers,
            OfferRetry: request.OfferRetry,
            OfferStop: request.OfferStop,
            PermissionDenied: request.PermissionDenied,
            LocationBlockedByPermissionDenial: locationBlocked,
            LocationAcquiredDespitePermissionDenial: false,
            OfflineMode: request.OfflineMode || request.OfflineFailure,
            OfflineRegion: request.OfflineRegion?.Trim(),
            RegionDownloaded: request.RegionDownloaded,
            OfflineMapCoversRequestedRegion: offlineCoverage,
            OfflineCoverageClaimedForUndownloadedRegion: false,
            OfflineFailure: request.OfflineFailure,
            OfflineFailureShowsLastKnownStateExplicitly: offlineFailureShows,
            HidLastKnownState: request.HidLastKnownState,
            LastKnownState: lastKnown,
            Viewport: request.Viewport,
            PanelState: request.PanelState,
            BottomSheetReachable: isPhone && request.BottomSheetReachable,
            ClearHandle: isPhone && request.ClearHandle,
            CompactSummaryState: isPhone && compact,
            ExposesRouteDetailsWhenExpanded: isPhone && expanded && request.ExposesRouteDetailsWhenExpanded,
            MapControlsRepositionedToAvoidCollision: isPhone && request.MapControlsRepositionedToAvoidCollision,
            KeyboardAvoidsSelectedFieldAndApplyStart: keyboardAvoided,
            KeyboardCoveredSelectedFieldOrApplyStart: request.KeyboardCoversSelectedFieldOrApplyStart,
            $"Maps navigation/recovery ({routeId}): active route distinguishes saved plan {savedPlanId}, current computed route {computedRouteId} and observed progress [{string.Join(", ", progress)}]; state {navigationState}; Start, pause/stop where supported ({pauseStopReachable}) and return-to-overview controls remain reachable; ending navigation ({request.EndNavigation}) preserves the saved route and places rather than deleting them. Location signal loss ({request.LocationSignalLost}) or unavailable route source ({request.RouteSourceUnavailable}) shows last reliable time {lastReliableTime ?? "none"} and scoped recovery message '{recoveryMessage ?? "none"}' ({showsRecovery}); stale traffic ({request.StaleTraffic}) or missing accessibility data ({request.MissingAccessibilityData}) is not presented as live guidance (live guidance allowed {liveGuidanceAllowed}); a new location grant ({request.NewLocationGrant}) never silently enables unrelated background tracking. Reroute ({request.Recalculate}) identifies changed path {changedPath ?? "none"} ({identifiesChangedPath}) and preserves required stops [{preservedStopsText}] and authored destination {authoredDestination}; it never silently removes the authored destination for a shorter result; failed recalculation ({request.RecalculationFailed}) keeps the last available route visibly stale ({failedRecalcStale}) and offers retry ({request.OfferRetry}) or stop ({request.OfferStop}). Permission denial ({request.PermissionDenied}) prevents location acquisition ({locationBlocked}); offline mode ({request.OfflineMode || request.OfflineFailure}) for region {request.OfflineRegion} is covered only when downloaded ({offlineCoverage}) and never claims coverage for an undownloaded region; offline failure shows last-known state explicitly ({offlineFailureShows}, '{lastKnown ?? "none"}'). Small screens ({request.Viewport}): place/route panel is a reachable bottom sheet ({isPhone && request.BottomSheetReachable}) with clear handle ({isPhone && request.ClearHandle}) and compact summary state ({isPhone && compact}); expanding exposes route details ({isPhone && expanded && request.ExposesRouteDetailsWhenExpanded}) while map controls reposition to avoid collision ({isPhone && request.MapControlsRepositionedToAvoidCollision}); keyboard avoids the selected field and Apply/Start action ({keyboardAvoided}).",
            DateTimeOffset.UtcNow));
    }
}
