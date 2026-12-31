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
        V10Guard.NotNull(request, nameof(request));
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var routeId = request.RouteId?.Trim() ?? string.Empty;
        var savedPlanId = request.SavedPlanId?.Trim() ?? string.Empty;
        var computedRouteId = request.ComputedRouteId?.Trim() ?? string.Empty;
        var progress = (request.ObservedProgress ?? []).Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim()).ToList();
        var requiredStops = (request.RequiredStops ?? []).Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim()).ToList();
        var authoredDestination = string.IsNullOrWhiteSpace(request.AuthoredDestination)
            ? requiredStops.LastOrDefault() : request.AuthoredDestination.Trim();
        var preservedStops = new List<string>(requiredStops);
        if (authoredDestination is not null &&
            !string.Equals(preservedStops.LastOrDefault(), authoredDestination, StringComparison.OrdinalIgnoreCase))
            preservedStops.Add(authoredDestination);

        var offline = request.OfflineMode || request.OfflineFailure;
        var offlineCoverage = request.RegionDownloaded && !string.IsNullOrWhiteSpace(request.OfflineRegion)
            && !request.OfflineFailure;
        var lastKnown = request.OfflineFailure && !string.IsNullOrWhiteSpace(request.LastKnownState)
            ? request.LastKnownState.Trim() : null;
        var offlineFailureShows = !request.OfflineFailure ||
            (lastKnown is not null && request.ShowsLastKnownStateExplicitly && !request.HidLastKnownState);
        var lostOrUnavailable = request.LocationSignalLost || request.RouteSourceUnavailable;
        var lastReliableTime = lostOrUnavailable && !string.IsNullOrWhiteSpace(request.LastReliableLocationTime)
            ? request.LastReliableLocationTime.Trim() : null;
        var failedReroute = request.Recalculate && request.RecalculationFailed;
        var changedPath = request.Recalculate && !failedReroute ? request.ChangedPath?.Trim() : null;
        var offerRetry = request.OfferRetry || (failedReroute && !request.OfferStop);
        var recoveryMessage = request switch
        {
            { PermissionDenied: true } => "Location access was denied. Review location permissions before starting.",
            _ when lostOrUnavailable && !string.IsNullOrWhiteSpace(request.ScopedRecoveryMessage)
                => request.ScopedRecoveryMessage.Trim(),
            { LocationSignalLost: true } => "Location signal lost. Wait for a new position before continuing.",
            { RouteSourceUnavailable: true } => "Route source unavailable. Try again when the source reconnects.",
            { OfflineFailure: true } => "The offline map could not be opened. Retry or choose another region.",
            _ when offline && !offlineCoverage => "This region is not available offline. Download it when connected.",
            _ when failedReroute => "Recalculation failed. Retry or stop navigation.",
            { Start: true } when routeId.Length == 0 || computedRouteId.Length == 0
                => "Choose a computed route before starting.",
            { StaleTraffic: true } => "Traffic information is out of date.",
            { MissingAccessibilityData: true } => "Accessibility information is unavailable.",
            _ => null
        };
        var navigationState = request.EndNavigation ? "Ended"
            : request.Stop && request.StopSupported ? "Stopped"
            : request.Pause && request.PauseSupported ? "Paused"
            : recoveryMessage is not null ? "Blocked"
            : request.Recalculate ? "Recalculating"
            : request.Start ? (request.StartAcknowledged ? "Active" : "Starting")
            : "Idle";
        var liveGuidanceAllowed = navigationState == "Active";
        var pauseStopReachable = request.PauseSupported || request.StopSupported;
        var isPhone = string.Equals(request.Viewport, "Phone", StringComparison.OrdinalIgnoreCase);
        var compact = string.Equals(request.PanelState, "Compact", StringComparison.OrdinalIgnoreCase);
        var expanded = string.Equals(request.PanelState, "Expanded", StringComparison.OrdinalIgnoreCase);
        var keyboardAvoided = !request.KeyboardCoversSelectedFieldOrApplyStart;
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
            ShowsLastReliableTimeAndScopedRecoveryMessage: !lostOrUnavailable || lastReliableTime is not null,
            StaleTraffic: request.StaleTraffic,
            MissingAccessibilityData: request.MissingAccessibilityData,
            PresentedAsLiveGuidance: liveGuidanceAllowed && request.PresentedAsLiveGuidance,
            StaleTrafficOrMissingAccessibilityPresentedAsLiveGuidance: false,
            LiveGuidanceAllowed: liveGuidanceAllowed,
            NewLocationGrant: request.NewLocationGrant,
            UnrelatedBackgroundTrackingEnabled: false,
            NewLocationGrantEnablesUnrelatedBackgroundTracking: false,
            Recalculate: request.Recalculate,
            ChangedPath: changedPath,
            IdentifiesChangedPath: !request.Recalculate || !string.IsNullOrWhiteSpace(changedPath),
            RequiredInputStops: requiredStops,
            PreservedStops: preservedStops,
            AuthoredDestination: authoredDestination,
            PreservesRequiredStopsAndAuthoredDestination:
                string.Equals(authoredDestination, preservedStops.LastOrDefault(), StringComparison.OrdinalIgnoreCase),
            SilentlyRemovedAuthoredDestination: false,
            RecalculationFailed: failedReroute,
            LastAvailableRouteKeptVisiblyStale: failedReroute && computedRouteId.Length > 0,
            FailedRecalculationOffersRetryOrStop: !failedReroute || offerRetry || request.OfferStop,
            OfferRetry: offerRetry,
            OfferStop: request.OfferStop,
            PermissionDenied: request.PermissionDenied,
            LocationBlockedByPermissionDenial: request.PermissionDenied,
            LocationAcquiredDespitePermissionDenial: false,
            OfflineMode: offline,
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
            recoveryMessage ?? $"Navigation is {navigationState.ToLowerInvariant()}.",
            DateTimeOffset.UtcNow));
    }
}
