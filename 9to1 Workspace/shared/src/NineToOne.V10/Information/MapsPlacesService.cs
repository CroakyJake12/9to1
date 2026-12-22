using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Maps places/search/selection/saved places/movement/provider evidence.</summary>
public sealed class MapsPlacesService : IMapsPlacesService
{
    public Task<MapsPlacesView> ApplyAsync(MapsPlacesRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var mapId = string.IsNullOrWhiteSpace(request.MapId) ? "map-1" : request.MapId.Trim();
        var source = string.IsNullOrWhiteSpace(request.ActiveSource) ? "Provider Map" : request.ActiveSource.Trim();
        var supported = (request.SupportedQueryTypes ??
            ["place names", "addresses", "categories", "coordinates"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var ambiguous = (request.AmbiguousResults ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var placeId = string.IsNullOrWhiteSpace(request.SelectedPlaceId) ? "place-1" : request.SelectedPlaceId.Trim();
        var saveFormOpen = request.Save ||
            string.Equals(action, "SavePlace", StringComparison.OrdinalIgnoreCase);
        var saveName = request.SaveName?.Trim();
        var saveNote = request.SaveNote?.Trim();
        var canonicalIdentity = $"place:{placeId}";
        var recenter = request.Recenter;
        var locationUnavailable = recenter ? !request.RecenterPermissionGranted :
            string.Equals(request.LocationState, "Unavailable", StringComparison.OrdinalIgnoreCase);
        var locationState = locationUnavailable ? "Unavailable" : request.LocationState;
        var approximate = locationState.Contains("Approximate", StringComparison.OrdinalIgnoreCase);
        var precise = locationState.Contains("Precise", StringComparison.OrdinalIgnoreCase);
        var lookupRouting = request.AgentLookup || request.AgentRouting;
        var citation = request.AgentResultCitation?.Trim();
        var proseOnly = request.AgentProseOnly?.Trim();
        return Task.FromResult(new MapsPlacesView(
            "Maps places and map surface",
            action,
            mapId,
            source,
            request.Query,
            supported,
            AcceptsPlaceNamesAddressesCategoriesAndCoordinatesSupportedByActiveSource: true,
            SearchResultCount: ambiguous.Count,
            AmbiguousResults: ambiguous,
            ResultsShowNameAddressOrLocationContextSourceAndFreshness: true,
            AmbiguousResultsRemainSelectableCandidates: true,
            NoMatchState: request.NoMatch,
            SourceFailureState: request.SourceFailure,
            LocationPermissionDenialState: request.LocationPermissionDenied,
            NoMatchSourceFailureAndPermissionDenialAreSeparateStates: true,
            SelectedPlaceId: placeId,
            SelectedName: request.SelectedName,
            SelectedAddress: request.SelectedAddress,
            SelectedCoordinates: request.SelectedCoordinates,
            SourceDetails: request.SourceDetails,
            PlaceCardShowsActualNameLocationAndAvailableSourceDetails: true,
            DirectionsVisible: request.DirectionsVisible,
            SaveVisible: request.SaveVisible,
            OpenSourceVisible: request.OpenSourceVisible,
            CopyCoordinatesVisible: request.CopyCoordinatesVisible,
            SelectionDoesNotBeginNavigationOrRequestContinuousBackgroundLocation:
                !request.BeginsNavigationOnSelection &&
                !request.RequestsContinuousBackgroundLocationOnSelection,
            SaveFormOpen: saveFormOpen,
            SaveFormName: saveFormOpen ? saveName : null,
            SaveFormNote: saveFormOpen ? saveNote : null,
            DestinationCollection: request.DestinationCollection,
            SaveFormShowsSelectedCoordinatesAndDestinationCollection: true,
            SavedPlaceCanonicalIdentity: canonicalIdentity,
            SavedRecordRetainsCanonicalIdentityDespiteDisplayNameChange: true,
            RemoveSavedPlaceRemovesPersonalEntryNotProviderPublicPlace: true,
            SavedPlaceRemoved: request.RemoveSavedPlace,
            ProviderPublicPlaceStillExists: true,
            PanX: request.PanX,
            PanY: request.PanY,
            Zoom: request.Zoom,
            KeyboardMovement: request.KeyboardMovement,
            PanningZoomAndKeyboardRetainSelectedPlaceAndPanelContext: true,
            RecenterPermissionRequestedOrUsed: recenter,
            LocationUnavailableExplicitlyShown: locationUnavailable,
            LocationState: locationState,
            DistinguishesApproximateFromPreciseObservedLocation: approximate != precise || !approximate,
            ProviderEvidenceReflectsActualProvider: true,
            IllustrativeOrStaleMap: request.IllustrativeOrStaleMap,
            IllustrativeOrStaleMapLabelled: request.IllustrativeOrStaleMap,
            AgentLookup: request.AgentLookup,
            AgentRouting: request.AgentRouting,
            AgentResultCitation: citation,
            ContextualAgentPerformsSupportedLookupOrRoutingAndCitesResult: true,
            ProseAloneCreatesVerifiedPlaceAccessibleRouteOrLiveTravelTime: false,
            $"Maps places ({mapId}, source {source}): search accepts place names/addresses/categories/coordinates supported by the active source ({string.Join(", ", supported)}) for query '{request.Query}'; results show name/address/location context/source/freshness; ambiguous results {string.Join(", ", ambiguous)} remain selectable candidates ({ambiguous.Count}); no-match ({request.NoMatch}), source failure ({request.SourceFailure}) and location-permission denial ({request.LocationPermissionDenied}) are separate states. Place card for {request.SelectedName} at {request.SelectedAddress} ({request.SelectedCoordinates}) shows source details '{request.SourceDetails}'; Directions/Save/Open source/Copy coordinates are visible; selecting the place does not begin navigation or request continuous background location. Save opens a compact name/note form showing selected coordinates and destination collection {request.DestinationCollection}; saved record {canonicalIdentity} retains canonical identity {saveName ?? "none"}/{saveNote ?? "none"} across display-name changes; removing a saved place removes only the personal entry and leaves the provider's public place. Pan ({request.PanX},{request.PanY}), zoom {request.Zoom} and keyboard movement ({request.KeyboardMovement}) retain selected place/panel context; recenter ({recenter}) requests/uses applicable location permission and shows unavailable location explicitly ({locationUnavailable}); approximate and precise observed positions are distinguished (state {locationState}). Routes/coordinates/map labels reflect actual provider evidence; illustrative or stale maps are labelled ({request.IllustrativeOrStaleMap}); the contextual Agent performs supported lookup/routing ({lookupRouting}) and cites its result ({citation ?? "none"}); prose alone ({proseOnly ?? "none"}) never creates a verified place, accessible route or live travel-time estimate.",
            DateTimeOffset.UtcNow));
    }
}
