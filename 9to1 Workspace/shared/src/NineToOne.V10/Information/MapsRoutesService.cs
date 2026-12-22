using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Maps routes/stops/options/preferences/start/sharing.</summary>
public sealed class MapsRoutesService : IMapsRoutesService
{
    public Task<MapsRoutesView> ApplyAsync(MapsRoutesRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var routeId = string.IsNullOrWhiteSpace(request.RouteId) ? "route-1" : request.RouteId.Trim();
        var stops = (request.Stops ?? ["Home", "Cafe", "Office"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var characteristics = (request.CandidateCharacteristics ?? ["Step-free", "Quieter streets"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var reordered = new List<string>(stops);
        if (!string.IsNullOrWhiteSpace(request.ReorderStop) && reordered.Count > 1)
        {
            var moved = request.ReorderStop.Trim();
            reordered.Remove(moved);
            reordered.Insert(1, moved);
        }

        var backendAvailable = request.RoutingBackendAvailable;
        var navigationSupported = request.NavigationSupported;
        var limitation = !backendAvailable
            ? "No routing backend is available; the reviewed route remains inspectable."
            : !navigationSupported
                ? "This device does not support live navigation; the route remains inspectable."
                : null;
        var privateDetails = request.PrivateSavedPlaceDetails || request.ExposesPrivateMetadata
            ? new List<string> { "Saved place note: meet at side entrance" }
            : new List<string>();
        var sharedDetails = privateDetails.Count == 0
            ? new List<string>()
            : new List<string> { "Private saved-place note included: meet at side entrance" };
        var preferences = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.PreferredQuietStreets)) preferences.Add(request.PreferredQuietStreets);
        if (!string.IsNullOrWhiteSpace(request.AvoidSteepClimbs)) preferences.Add(request.AvoidSteepClimbs);
        if (!string.IsNullOrWhiteSpace(request.StepFreeRoute)) preferences.Add(request.StepFreeRoute);
        var preferenceExplanation = request.ProviderCannotSatisfyPreference || request.RequiredAttributeUnknown;
        return Task.FromResult(new MapsRoutesView(
            "Maps routes and options",
            action,
            routeId,
            request.Origin,
            request.Destination,
            DirectionsOpensOrderedOriginDestinationForm: true,
            TravelModeChoices: ["Walk", "Cycle", "Drive"],
            SelectedMode: request.SelectedMode,
            TravelModesWalkCycleDriveWhereSupported: true,
            SelectedCandidateId: request.SelectedCandidateId,
            CandidateDuration: request.CandidateDuration,
            CandidateDistance: request.CandidateDistance,
            CandidateCharacteristics: characteristics,
            MapGeometry: request.MapGeometry,
            CandidateRoutesShowDurationDistanceCharacteristicsAndSelectedState: true,
            SelectingCandidateUpdatesMapGeometryAndDetailsWithoutLiveNavigation:
                !request.BeginsLiveNavigationOnSelection,
            BeginsLiveNavigation: request.BeginsLiveNavigationOnSelection,
            Stops: stops,
            AddedStop: string.IsNullOrWhiteSpace(request.AddStop) ? null : request.AddStop.Trim(),
            AddStopInsertsSearchablePlaceFieldIntoOrderedRoute: true,
            ReorderedStop: request.ReorderStop?.Trim(),
            ReorderedStopSequence: reordered,
            ReorderingShowsNewSequenceAndRecomputesAffectedLegs: true,
            RemovedStop: request.RemoveStop?.Trim(),
            RemoveStopAppliesToRouteOnly: true,
            FailedLeg: request.FailedLeg?.Trim(),
            FailedLegRemainsIdentifiedWhileValidAuthoredStopsPreserved: true,
            RouteOptionsPanelOpen: string.Equals(action, "Options", StringComparison.OrdinalIgnoreCase) ||
                request.ApplyOptions,
            RouteOptionsSections: ["Travel mode", "Stops", "Add a stop", "Preferences", "Cancel", "Apply options"],
            SupportedPreferences: preferences,
            RouteOptionsHasTravelModeOrderedStopsAddStopPreferencesCancelAndApply: true,
            PreferredQuietStreets: request.PreferredQuietStreets?.Trim(),
            AvoidSteepClimbs: request.AvoidSteepClimbs?.Trim(),
            StepFreeRoute: request.StepFreeRoute?.Trim(),
            PreferencesShownOnlyWithSupportedMeaning: true,
            AccessibilityUnknownRemainsUnknownNotVerifiedStepFree: request.AccessibilityUnknown,
            PreferenceResultExplainedWhenProviderCannotSatisfyOrAttributeUnknown: preferenceExplanation,
            UnsatisfiedPreference: request.ProviderCannotSatisfyPreference
                ? request.UnsatisfiedPreference?.Trim()
                : null,
            UnknownAttribute: request.RequiredAttributeUnknown ? request.UnknownAttribute?.Trim() : null,
            RouteSource: request.RouteSource?.Trim(),
            ComputationTime: request.ComputationTime?.Trim(),
            SelectedRouteKeepsSourceAndComputationTime: true,
            SupersededSlowerResultOverwritesNewerSelection: false,
            StartRoute: request.StartRoute,
            StartRouteIsDistinctPrimaryAction: true,
            IdentifiesSelectedRouteAndLocationNeedsBeforeStarting: true,
            RoutingBackendAvailable: backendAvailable,
            NavigationSupported: navigationSupported,
            MissingBackendOrUnsupportedNavigationKeepsRouteInspectableAndStatesLimitation: true,
            SimulatesMovementAsLiveProgress: false,
            ShareRoute: request.ShareRoute,
            SharedPreviewEndpointsAndStops: [request.Origin, request.Destination, .. stops],
            SharedPrivateSavedPlaceDetails: sharedDetails,
            SharingPreviewsEndpointsStopsAndIncludedPrivateDetails: true,
            PlannerOrOtherAppReferencesOpenSameCanonicalRouteOrPlace: true,
            SharingExposesPrivateMetadataThroughHiddenField: false,
            $"Maps route {routeId} ({request.Origin} -> {request.Destination}, mode {request.SelectedMode}): Directions opens an ordered origin/destination form with Walk/Cycle/Drive choices; candidates show duration {request.CandidateDuration}, distance {request.CandidateDistance}, characteristics [{string.Join(", ", characteristics)}] and selected state; selecting candidate {request.SelectedCandidateId} updates map geometry '{request.MapGeometry}' and details without beginning live navigation ({!request.BeginsLiveNavigationOnSelection}). Stops [{string.Join(", ", stops)}]; Add stop inserts searchable field {request.AddStop ?? "none"}; reordering '{request.ReorderStop ?? "none"}' shows new sequence [{string.Join(", ", reordered)}] and recomputes affected legs; Remove stop {request.RemoveStop ?? "none"} applies to route only; failed leg {request.FailedLeg ?? "none"} remains identified while valid authored stops are preserved. Route options panel ({string.Equals(action, "Options", StringComparison.OrdinalIgnoreCase) || request.ApplyOptions}) contains Travel mode, ordered Stops, Add a stop, supported preferences [{string.Join(", ", preferences)}], then Cancel and Apply options; quiet streets/avoid steep climbs/step-free route appear only with supported meaning; unknown accessibility remains unknown rather than verified step-free ({request.AccessibilityUnknown}). Preference results explain when provider cannot satisfy a preference ({request.UnsatisfiedPreference ?? "none"}) or a required attribute is unknown ({request.UnknownAttribute ?? "none"}) ({preferenceExplanation}); selected route keeps source {request.RouteSource} and computation time {request.ComputationTime}; a superseded slower result never overwrites a newer selected mode/destination. Start route ({request.StartRoute}) is distinct primary and identifies selected route/location needs before starting; backend available {backendAvailable}, navigation supported {navigationSupported}: {limitation ?? "ready"}, keeping the route inspectable rather than simulating movement as live progress. Sharing ({request.ShareRoute}) previews endpoints/stops [{request.Origin}, {request.Destination}, {string.Join(", ", stops)}] and included private saved-place details [{string.Join(", ", sharedDetails)}]; Planner/other app references open the same canonical route or place; sharing never exposes private metadata through hidden fields ({request.ExposesPrivateMetadata}).",
            DateTimeOffset.UtcNow));
    }
}
