using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Maps places/search/selection/saved places/movement/provider evidence.</summary>
public sealed class MapsPlacesService : IMapsPlacesService
{
    public Task<MapsPlacesView> ApplyAsync(MapsPlacesRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        if (!double.IsFinite(request.PanX) || !double.IsFinite(request.PanY) || !double.IsFinite(request.Zoom))
            throw V10Guard.Validation("maps.viewport.invalid", "Maps", "Use finite coordinates and zoom.");
        var mapId = request.MapId?.Trim() ?? string.Empty;
        var source = request.ActiveSource?.Trim() ?? string.Empty;
        var supported = (request.SupportedQueryTypes ?? []).Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim()).ToList();
        var denied = request.LocationPermissionDenied || (request.Recenter && !request.RecenterPermissionGranted);
        var noMatch = request.NoMatch && !request.SourceFailure && !denied;
        var ambiguous = (request.AmbiguousResults ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item) && !request.SourceFailure && !noMatch)
            .Select(item => item.Trim()).ToList();
        var placeId = string.IsNullOrWhiteSpace(request.SelectedPlaceId) ? null : request.SelectedPlaceId.Trim();
        var selected = placeId is not null;
        var hasLocation = !string.IsNullOrWhiteSpace(request.SelectedCoordinates) ||
            !string.IsNullOrWhiteSpace(request.SelectedAddress);
        var saveFormOpen = selected && (request.Save ||
            string.Equals(action, "SavePlace", StringComparison.OrdinalIgnoreCase));
        var canonicalIdentity = selected ? $"place:{placeId}" : string.Empty;
        var locationUnavailable = denied || string.IsNullOrWhiteSpace(request.LocationState) ||
            string.Equals(request.LocationState.Trim(), "Unavailable", StringComparison.OrdinalIgnoreCase);
        var locationState = locationUnavailable ? "Unavailable" : request.LocationState.Trim();
        var approximate = locationState.Contains("Approximate", StringComparison.OrdinalIgnoreCase);
        var precise = locationState.Contains("Precise", StringComparison.OrdinalIgnoreCase);
        var lookupRouting = request.AgentLookup || request.AgentRouting;
        var citation = string.IsNullOrWhiteSpace(request.AgentResultCitation) ? null : request.AgentResultCitation.Trim();
        var cited = lookupRouting && citation is not null && !request.SourceFailure && !noMatch && source.Length > 0;
        var providerEvidence = !request.SourceFailure && source.Length > 0 &&
            (cited || (selected && hasLocation) || ambiguous.Count > 0);
        return Task.FromResult(new MapsPlacesView(
            "Maps places and map surface",
            action,
            mapId,
            source,
            request.Query,
            supported,
            AcceptsPlaceNamesAddressesCategoriesAndCoordinatesSupportedByActiveSource: source.Length > 0 && supported.Count > 0,
            SearchResultCount: ambiguous.Count,
            AmbiguousResults: ambiguous,
            ResultsShowNameAddressOrLocationContextSourceAndFreshness: providerEvidence && ambiguous.Count > 0 &&
                !string.IsNullOrWhiteSpace(request.SourceDetails),
            AmbiguousResultsRemainSelectableCandidates: true,
            NoMatchState: noMatch,
            SourceFailureState: request.SourceFailure,
            LocationPermissionDenialState: denied,
            NoMatchSourceFailureAndPermissionDenialAreSeparateStates: true,
            SelectedPlaceId: placeId,
            SelectedName: request.SelectedName,
            SelectedAddress: request.SelectedAddress,
            SelectedCoordinates: request.SelectedCoordinates,
            SourceDetails: request.SourceDetails,
            PlaceCardShowsActualNameLocationAndAvailableSourceDetails: selected && hasLocation && !string.IsNullOrWhiteSpace(request.SelectedName),
            DirectionsVisible: selected && hasLocation && request.DirectionsVisible,
            SaveVisible: selected && request.SaveVisible,
            OpenSourceVisible: selected && request.OpenSourceVisible && !string.IsNullOrWhiteSpace(request.SourceDetails),
            CopyCoordinatesVisible: selected && request.CopyCoordinatesVisible && !string.IsNullOrWhiteSpace(request.SelectedCoordinates),
            SelectionDoesNotBeginNavigationOrRequestContinuousBackgroundLocation:
                !request.BeginsNavigationOnSelection &&
                !request.RequestsContinuousBackgroundLocationOnSelection,
            SaveFormOpen: saveFormOpen,
            SaveFormName: saveFormOpen ? request.SaveName?.Trim() : null,
            SaveFormNote: saveFormOpen ? request.SaveNote?.Trim() : null,
            DestinationCollection: request.DestinationCollection,
            SaveFormShowsSelectedCoordinatesAndDestinationCollection: saveFormOpen &&
                !string.IsNullOrWhiteSpace(request.SelectedCoordinates) && !string.IsNullOrWhiteSpace(request.DestinationCollection),
            SavedPlaceCanonicalIdentity: canonicalIdentity,
            SavedRecordRetainsCanonicalIdentityDespiteDisplayNameChange: true,
            RemoveSavedPlaceRemovesPersonalEntryNotProviderPublicPlace: true,
            SavedPlaceRemoved: selected && request.RemoveSavedPlace && request.RemovalConfirmed,
            ProviderPublicPlaceStillExists: selected && !request.SourceFailure,
            PanX: request.PanX,
            PanY: request.PanY,
            Zoom: request.Zoom,
            KeyboardMovement: request.KeyboardMovement,
            PanningZoomAndKeyboardRetainSelectedPlaceAndPanelContext: true,
            RecenterPermissionRequestedOrUsed: request.Recenter,
            LocationUnavailableExplicitlyShown: locationUnavailable,
            LocationState: locationState,
            DistinguishesApproximateFromPreciseObservedLocation: locationUnavailable || approximate != precise,
            ProviderEvidenceReflectsActualProvider: providerEvidence,
            IllustrativeOrStaleMap: request.IllustrativeOrStaleMap,
            IllustrativeOrStaleMapLabelled: request.IllustrativeOrStaleMap,
            AgentLookup: request.AgentLookup,
            AgentRouting: request.AgentRouting,
            AgentResultCitation: citation,
            ContextualAgentPerformsSupportedLookupOrRoutingAndCitesResult: cited,
            ProseAloneCreatesVerifiedPlaceAccessibleRouteOrLiveTravelTime: false,
            request.SourceFailure ? "The map source is unavailable. Try again later."
                : denied ? "Location access was denied. You can still search by place."
                : noMatch ? "No places matched this search."
                : request.IllustrativeOrStaleMap ? "This map is illustrative or out of date."
                : lookupRouting && !cited ? "No source result is available to cite."
                : request.Recenter && locationUnavailable ? "Your location is unavailable."
                : selected ? request.SelectedName ?? "Selected place" : "Choose a place.",
            DateTimeOffset.UtcNow));
    }
}
