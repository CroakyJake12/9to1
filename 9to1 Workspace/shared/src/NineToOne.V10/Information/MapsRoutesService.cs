using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Maps routes/stops/options/preferences/start/sharing.</summary>
public sealed class MapsRoutesService : IMapsRoutesService
{
    public Task<MapsRoutesView> ApplyAsync(MapsRoutesRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        if (request.SupersededSlowerResult)
            throw V10Guard.Conflict("maps.route.superseded", "Maps", "A newer route has already been selected.");

        var routeId = request.RouteId?.Trim() ?? string.Empty;
        var origin = request.Origin?.Trim() ?? string.Empty;
        var destination = request.Destination?.Trim() ?? string.Empty;
        var stops = (request.Stops ?? []).Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim()).ToList();
        if (origin.Length > 0 && stops.FirstOrDefault() != origin) stops.Insert(0, origin);
        if (destination.Length > 0 && stops.LastOrDefault() != destination) stops.Add(destination);
        var added = request.AddStop?.Trim();
        if (string.IsNullOrEmpty(added) || stops.Contains(added))
            added = null;
        else
            stops.Insert(destination.Length > 0 ? stops.Count - 1 : stops.Count, added);
        var moved = request.ReorderStop?.Trim();
        var removed = request.RemoveStop?.Trim();
        var reordered = new List<string>(stops);
        if (string.IsNullOrEmpty(moved) || moved == origin || moved == destination || !reordered.Remove(moved))
            moved = null;
        else
            reordered.Insert(origin.Length > 0 ? 1 : 0, moved);
        stops = new List<string>(reordered);
        if (string.IsNullOrEmpty(removed) || removed == origin || removed == destination || !stops.Remove(removed))
            removed = null;

        var modes = (request.SupportedTravelModes ?? []).Where(mode => mode is "Walk" or "Cycle" or "Drive")
            .Distinct(StringComparer.Ordinal).ToList();
        var characteristics = (request.CandidateCharacteristics ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim())
            .Where(item => !request.AccessibilityUnknown || !item.StartsWith("Step-free", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var hasSource = !string.IsNullOrWhiteSpace(request.RouteSource) && !string.IsNullOrWhiteSpace(request.ComputationTime);
        var hasCandidate = !string.IsNullOrWhiteSpace(request.SelectedCandidateId) &&
            !string.IsNullOrWhiteSpace(request.CandidateDuration) && !string.IsNullOrWhiteSpace(request.CandidateDistance);
        var backendAvailable = request.RoutingBackendAvailable;
        var navigationSupported = request.NavigationSupported;
        var changedStops = added is not null || moved is not null || removed is not null;
        var recomputed = request.AffectedLegsRecomputed && hasSource && hasCandidate && string.IsNullOrWhiteSpace(request.FailedLeg);
        var limitation = !backendAvailable ? "No routing backend is available. You can still inspect the route."
            : !navigationSupported ? "Live navigation is unavailable. You can still inspect the route."
            : !string.IsNullOrWhiteSpace(request.FailedLeg) ? $"Review the failed route leg {request.FailedLeg}."
            : changedStops && !recomputed ? "Recalculate the route after changing the stops."
            : !modes.Contains(request.SelectedMode) ? "Choose a supported travel mode."
            : origin.Length == 0 || destination.Length == 0 || routeId.Length == 0 || !hasSource || !hasCandidate
                ? "Review a computed route before starting."
            : null;
        var canShare = request.ShareRoute && origin.Length > 0 && destination.Length > 0;
        var sharedDetails = canShare && request.PrivateSavedPlaceDetails
            ? (request.IncludedPrivateDetails ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).ToArray()
            : [];
        var preferences = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.PreferredQuietStreets)) preferences.Add(request.PreferredQuietStreets);
        if (!string.IsNullOrWhiteSpace(request.AvoidSteepClimbs)) preferences.Add(request.AvoidSteepClimbs);
        if (!string.IsNullOrWhiteSpace(request.StepFreeRoute)) preferences.Add(request.StepFreeRoute);
        var preferenceExplanation = request.ProviderCannotSatisfyPreference || request.RequiredAttributeUnknown;
        return Task.FromResult(new MapsRoutesView(
            "Maps routes and options",
            action,
            routeId,
            origin,
            destination,
            DirectionsOpensOrderedOriginDestinationForm: true,
            TravelModeChoices: modes,
            SelectedMode: request.SelectedMode,
            TravelModesWalkCycleDriveWhereSupported: true,
            SelectedCandidateId: request.SelectedCandidateId,
            CandidateDuration: request.CandidateDuration,
            CandidateDistance: request.CandidateDistance,
            CandidateCharacteristics: characteristics,
            MapGeometry: request.MapGeometry,
            CandidateRoutesShowDurationDistanceCharacteristicsAndSelectedState: hasCandidate,
            SelectingCandidateUpdatesMapGeometryAndDetailsWithoutLiveNavigation:
                hasCandidate && !string.IsNullOrWhiteSpace(request.MapGeometry),
            BeginsLiveNavigation: false,
            Stops: stops,
            AddedStop: added,
            AddStopInsertsSearchablePlaceFieldIntoOrderedRoute: true,
            ReorderedStop: moved,
            ReorderedStopSequence: reordered,
            ReorderingShowsNewSequenceAndRecomputesAffectedLegs: moved is not null && recomputed,
            RemovedStop: removed,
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
            SelectedRouteKeepsSourceAndComputationTime: hasSource,
            SupersededSlowerResultOverwritesNewerSelection: false,
            StartRoute: request.StartRoute && limitation is null,
            StartRouteIsDistinctPrimaryAction: true,
            IdentifiesSelectedRouteAndLocationNeedsBeforeStarting: hasSource && hasCandidate,
            RoutingBackendAvailable: backendAvailable,
            NavigationSupported: navigationSupported,
            MissingBackendOrUnsupportedNavigationKeepsRouteInspectableAndStatesLimitation: true,
            SimulatesMovementAsLiveProgress: false,
            ShareRoute: canShare,
            SharedPreviewEndpointsAndStops: canShare ? stops : [],
            SharedPrivateSavedPlaceDetails: sharedDetails,
            SharingPreviewsEndpointsStopsAndIncludedPrivateDetails: canShare,
            PlannerOrOtherAppReferencesOpenSameCanonicalRouteOrPlace: routeId.Length > 0 &&
                string.Equals(request.PlannerReferenceRouteId, routeId, StringComparison.Ordinal),
            SharingExposesPrivateMetadataThroughHiddenField: false,
            request.ShareRoute && !canShare ? "Choose an origin and destination before sharing."
                : request.StartRoute && limitation is not null ? limitation
                : request.ProviderCannotSatisfyPreference ? $"The provider could not meet {request.UnsatisfiedPreference ?? "the selected preference"}."
                : request.RequiredAttributeUnknown ? $"The provider could not verify {request.UnknownAttribute ?? "the requested attribute"}."
                : hasCandidate ? "Review the selected route." : "Choose an origin and destination.",
            DateTimeOffset.UtcNow));
    }
}
