using System.Globalization;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.HavenUI.GenerativeUi;
using Haven.Desktop.Services.Maps;

namespace Haven.Desktop.Views.Pages.Maps;

/// <summary>
/// Production adapter for the Haven.UI Maps scene. Owns provider calls, tile loading and
/// clipboard access; the visible surface remains the Haven-owned scene.
/// </summary>
public sealed partial class MapsPage : UserControl, IDisposable
{
    private const int SearchLimit = 12;

    private readonly IMapService _maps;
    private readonly ITileSource _tiles;
    private readonly IMapsSavedPlaceStore _savedPlaces;
    private readonly StructuredFormTemplateRuntime _structuredFormTemplate;
    private readonly GenerativeUiEventRouter _genUiRouter;
    private readonly GenUiInstanceStore _genUiInstances;
    private readonly MapsHavenScene _scene;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Guid _mapSessionId = Guid.NewGuid();
    private readonly HashSet<MapTileId> _requestedTiles = [];
    private readonly List<MapPlace> _results = [];
    private readonly List<SavedMapPlace> _saved = [];
    private readonly List<string> _recentSearches = [];
    private CancellationTokenSource? _tileLoading, _routing;
    private MapPlace? _startPlace;
    private MapPlace? _endPlace;
    private MapPlace? _selectedPlace;
    private MapPlace? _placeBeingSaved;
    private HavenGenUiSceneSurface? _saveFormSurface;
    private int _savingPlace;
    private bool _searching;
    private bool _disposed;

    public MapsPage(
        IMapService maps,
        ITileSource tiles,
        IMapsSavedPlaceStore savedPlaces,
        StructuredFormTemplateRuntime structuredFormTemplate,
        GenerativeUiEventRouter genUiRouter,
        GenUiInstanceStore genUiInstances)
    {
        _maps = maps ?? throw new ArgumentNullException(nameof(maps));
        _tiles = tiles ?? throw new ArgumentNullException(nameof(tiles));
        _savedPlaces = savedPlaces ?? throw new ArgumentNullException(nameof(savedPlaces));
        _structuredFormTemplate = structuredFormTemplate ?? throw new ArgumentNullException(nameof(structuredFormTemplate));
        _genUiRouter = genUiRouter ?? throw new ArgumentNullException(nameof(genUiRouter));
        _genUiInstances = genUiInstances ?? throw new ArgumentNullException(nameof(genUiInstances));

        _scene = new MapsHavenScene();
        _scene.SetTileProvider(_tiles.Id);
        Scene = new HavenSceneControl(new MapTileImageResolver(tiles)) { Root = _scene.Root };
        AutomationProperties.SetAutomationId(this, "HavenMapsPage");
        AutomationProperties.SetName(this, "9to1 Maps");
        AutomationProperties.SetAutomationId(Scene, "HavenMapsScene");
        AutomationProperties.SetName(Scene, "Map search, directions and saved places");
        Content = Scene;
        InitializeComponent();

        WireEvents();
        SizeChanged += OnSizeChanged;
        _ = InitialiseAsync();
    }

    internal HavenSceneControl Scene { get; }
    internal MapsHavenScene HavenScene => _scene;
    public event Action<Guid>? DataWorkbookRequested;

    private void WireEvents()
    {
        _scene.SearchButton.Invoked += (_, _) => _ = RunSearchAsync();
        Scene.InputSubmitted += input =>
        {
            if (_saveFormSurface?.OwnsInput(input) == true)
                _ = _saveFormSurface.SubmitInputAsync(input, _lifetime.Token);
            else if (ReferenceEquals(input, _scene.SearchInput))
                _ = RunSearchAsync();
        };
        _scene.ResultsSelect.SelectionChanged += (_, _) => HandleResultSelected();
        _scene.RouteButton.Invoked += (_, _) => _ = RunRouteAsync();
        _scene.ProfileSelect.SelectionChanged += (_, _) =>
        {
            if (!_disposed && InvalidateRoute())
                _scene.SetStatus("Travel profile changed. Choose Get directions to plan a new route.");
        };
        _scene.SavePlaceButton.Invoked += (_, _) => _ = SaveSelectedPlaceAsync();
        _scene.SaveFormCancelled += OnSaveFormCancelled;
        _scene.DataWorkbookRequested += OnOpenDataRequested;
        _scene.CopyCoordinatesButton.Invoked += (_, _) => _ = CopySelectedCoordinatesAsync();
        _scene.SavedPlacesSelect.SelectionChanged += (_, _) => HandleSavedPlaceSelected();
        _scene.RecentSearchesSelect.SelectionChanged += (_, _) => HandleRecentSearchSelected();
        _scene.ViewportChanged += (_, _) => _ = LoadVisibleTilesAsync();
    }

    private async Task InitialiseAsync()
    {
        if (_disposed) return;
        try
        {
            var token = _lifetime.Token;
            var saved = await _savedPlaces.GetSavedPlacesAsync(token);
            token.ThrowIfCancellationRequested();
            var recent = await _savedPlaces.GetRecentSearchesAsync(token);
            token.ThrowIfCancellationRequested();
            var places = MapsStoreLogic.NormaliseSavedPlaces(_saved.Concat(saved));
            var searches = MapsStoreLogic.NormaliseRecentSearches(_recentSearches.Concat(recent).Reverse());
            _saved.Clear();
            _saved.AddRange(places);
            _recentSearches.Clear();
            _recentSearches.AddRange(searches);
            RefreshSavedPlacesList();
            RefreshRecentSearchesList();
            ScheduleTileRefresh();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!_disposed) _scene.SetStatus("Saved places could not load. Reopen Maps to try again.");
        }
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e) => ScheduleTileRefresh();

    private void ScheduleTileRefresh()
    {
        if (_disposed) return;
        // Let Avalonia arrange the page before reading the Haven scene bounds.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed) _scene.RefreshFromBounds();
        }, DispatcherPriority.Loaded);
    }

    private async Task LoadVisibleTilesAsync()
    {
        if (_disposed) return;
        var viewport = _scene.CurrentViewport();
        if (viewport is null) return;
        var loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var previous = Interlocked.Exchange(ref _tileLoading, loading);
        previous?.Cancel();
        var token = loading.Token;

        try
        {
            var visible = viewport.VisibleTiles().Distinct().ToArray();
            var pending = visible.Where(tileId => !_requestedTiles.Contains(tileId)).ToArray();
            if (pending.Length == 0) return;
            foreach (var tileId in pending)
            {
                token.ThrowIfCancellationRequested();
                var bytes = await _tiles.GetTileAsync(tileId.Zoom, tileId.X, tileId.Y, token);
                token.ThrowIfCancellationRequested();
                if (bytes is not { Length: > 0 }) continue;
                _requestedTiles.Add(tileId);
                _scene.NotifyTileLoaded(tileId);
            }
            if (!_disposed && !token.IsCancellationRequested)
                _scene.SetTileStatus(visible.Count(_requestedTiles.Contains), visible.Length, _tiles.Attribution);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException or InvalidOperationException or UriFormatException or TimeoutException or OperationCanceledException)
        {
            if (!_disposed && !token.IsCancellationRequested)
                _scene.SetTileStatus(0, 0, _tiles.Attribution);
        }
        finally
        {
            Interlocked.CompareExchange(ref _tileLoading, null, loading);
            loading.Dispose();
        }
    }

    private async Task RunSearchAsync()
    {
        if (_disposed || _searching) return;
        var query = _scene.SearchInput.Text.Trim();
        if (query.Length == 0)
        {
            _scene.SetStatus("Enter a place name to search.");
            return;
        }

        _searching = true;
        try
        {
            _scene.SetStatus($"Searching for “{query}”…");
            var result = await _maps.SearchAsync(query, SearchLimit, _lifetime.Token);
            if (_disposed) return;
            if (_scene.SearchInput.Text.Trim() != query)
            {
                _scene.SetStatus("Your search changed. Choose Search to find the new place.");
                return;
            }
            _results.Clear();
            _results.AddRange(result.Places.Where(place => place is not null && MapJourneyLogic.IsCoordinateValid(place.Location))
                .Take(SearchLimit));
            _scene.SetResults([.. _results.Select(Describe)]);
            if (_results.Count == 0)
            {
                _scene.SetStatus($"No places matched “{query}”. The search service may be unavailable.");
                return;
            }
            _scene.SetStatus($"{_results.Count} place{(_results.Count == 1 ? string.Empty : "s")} found for “{query}”.");
            try { await _savedPlaces.RecordSearchAsync(query, _lifetime.Token); }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                if (!_disposed) _scene.SetStatus("Places found. This search could not be added to your recent searches.");
                return;
            }
            if (_disposed) return;
            var recent = MapsStoreLogic.NormaliseRecentSearches(_recentSearches.AsEnumerable().Reverse().Append(query));
            _recentSearches.Clear();
            _recentSearches.AddRange(recent);
            RefreshRecentSearchesList();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException or InvalidOperationException or TimeoutException or OperationCanceledException)
        {
            if (!_disposed && _scene.SearchInput.Text.Trim() == query)
                _scene.SetStatus("The place search failed. Check your connection and try again.");
        }
        finally
        {
            _searching = false;
        }
    }

    private void HandleResultSelected()
    {
        var index = _scene.ResultsSelect.SelectedIndex;
        if (index < 0 || index >= _results.Count) return;
        ChoosePlace(_results[index]);
    }

    private void HandleSavedPlaceSelected()
    {
        var index = _scene.SavedPlacesSelect.SelectedIndex;
        if (index < 0 || index >= _saved.Count) return;
        var saved = _saved[index];
        ChoosePlace(new MapPlace(saved.Id, saved.DisplayName, saved.Note, saved.Location, "saved"));
    }

    private void HandleRecentSearchSelected()
    {
        var index = _scene.RecentSearchesSelect.SelectedIndex;
        if (index < 0 || index >= _recentSearches.Count) return;
        _scene.SearchInput.Text = _recentSearches[index];
        _ = RunSearchAsync();
    }

    private void ChoosePlace(MapPlace place)
    {
        if (_disposed) return;
        InvalidateRoute();
        _selectedPlace = place;
        if (_startPlace is null)
        {
            _startPlace = place;
            _scene.SetStatus($"Start marker set: {place.DisplayName}. Choose another place as the destination.");
        }
        else
        {
            _endPlace = place;
            _scene.SetStatus($"Destination marker set: {place.DisplayName}. Select “Get directions” to route between the markers.");
        }
        _scene.SetMarkers(_startPlace?.Location, _startPlace?.DisplayName, _endPlace?.Location, _endPlace?.DisplayName);
        _scene.CentreOn(place.Location);
    }

    private bool InvalidateRoute()
    {
        var running = Interlocked.Exchange(ref _routing, null);
        running?.Cancel();
        var visible = _scene.HasRoute;
        if (visible) _scene.ClearRoute();
        return visible || running is not null;
    }

    private async Task RunRouteAsync()
    {
        if (_disposed) return;
        if (_startPlace?.Location is not { } start || _endPlace?.Location is not { } end)
        {
            _scene.SetStatus("Choose a start and a destination place first; each result choice marks the next free endpoint.");
            return;
        }
        InvalidateRoute();
        var profile = (MapTravelProfile)_scene.ProfileSelect.SelectedIndex;
        if (!Enum.IsDefined(profile) || !MapJourneyLogic.IsCoordinateValid(start) || !MapJourneyLogic.IsCoordinateValid(end))
        {
            _scene.SetStatus("Choose valid places and a travel profile.");
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _routing = request;
        try
        {
            _scene.SetStatus($"Finding the {profile.ToString().ToLowerInvariant()} route…");
            var route = await _maps.GetRouteAsync(start, end, profile, request.Token);
            if (_disposed || request.IsCancellationRequested) return;
            if (route?.Points is not { Length: >= 2 } || !route.Points.All(MapJourneyLogic.IsCoordinateValid) ||
                !double.IsFinite(route.DistanceMeters) || route.DistanceMeters < 0 || route.Duration < TimeSpan.Zero)
            {
                _scene.SetStatus("No route was returned. The routing service may be unavailable for this profile.");
                _scene.ClearRoute();
                return;
            }
            _scene.ShowRoute([.. route.Points]);
            _scene.SetStatus($"Route ({route.Profile}): {route.SummaryText}. Routing by OSRM · data © OpenStreetMap contributors.");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception failure) when (failure is HttpRequestException or IOException or InvalidOperationException
            or TimeoutException or OperationCanceledException)
        {
            if (!_disposed && !request.IsCancellationRequested)
                _scene.SetStatus("Directions could not load. Check your connection or choose another travel profile.");
        }
        finally { Interlocked.CompareExchange(ref _routing, null, request); }
    }

    private Task SaveSelectedPlaceAsync()
    {
        if (_disposed) return Task.CompletedTask;
        var place = _selectedPlace;
        if (place is null)
        {
            _scene.SetStatus("Choose a place first; saving applies to the most recently chosen place.");
            return Task.CompletedTask;
        }
        OpenSaveForm(place);
        return Task.CompletedTask;
    }

    private void OpenSaveForm(MapPlace place)
    {
        CloseSaveForm();
        var document = _structuredFormTemplate.Create(_mapSessionId, "maps", BuildSavePlaceFormInputs(place));
        var surface = new HavenGenUiSceneSurface(_genUiRouter, _genUiInstances);
        surface.ActionCompleted += OnSavePlaceFormActionCompleted;
        _saveFormSurface = surface;
        _placeBeingSaved = place;
        surface.Present(document);
        _scene.ShowSaveForm(surface.Root);
        _scene.SetStatus($"Edit the saved name and note for {place.DisplayName}.");
    }

    private static IReadOnlyDictionary<string, JsonElement> BuildSavePlaceFormInputs(MapPlace place) =>
        new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["title"] = JsonSerializer.SerializeToElement("Save place details"),
            ["schema"] = JsonSerializer.SerializeToElement(new object[]
            {
                new { id = "displayName", label = "Saved place name", type = "text", placeholder = "Name this place" },
                new { id = "note", label = "Note", type = "text", placeholder = "Optional note" }
            }),
            ["initialValues"] = JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["displayName"] = place.DisplayName,
                ["note"] = place.DetailLine ?? string.Empty
            })
        };

    private void OnSavePlaceFormActionCompleted(object? sender, GenUiActionResult result)
    {
        if (ReferenceEquals(sender, _saveFormSurface) && result.ActionId == "structured-form.submit" &&
            result.Status == GenUiActionStatus.Completed)
            _ = PersistSavePlaceFormAsync(result.StructuredResult);
    }

    private void OnSaveFormCancelled(object? sender, EventArgs e) => CloseSaveForm();
    private void OnOpenDataRequested(object? sender, EventArgs e) => DataWorkbookRequested?.Invoke(_savedPlaces.DataWorkbookId);

    private async Task PersistSavePlaceFormAsync(JsonElement values)
    {
        if (_disposed || Interlocked.Exchange(ref _savingPlace, 1) != 0) return;
        var form = _saveFormSurface;
        var place = _placeBeingSaved;
        if (place is null)
        {
            _scene.SetStatus("Choose a place first; saving applies to the most recently chosen place.");
            Interlocked.Exchange(ref _savingPlace, 0);
            return;
        }
        if (!TryCreateSavedPlaceFromForm(place, values, DateTimeOffset.UtcNow, out var saved, out var error))
        {
            _scene.SetStatus(error ?? "The saved place name is required.");
            Interlocked.Exchange(ref _savingPlace, 0);
            return;
        }
        try
        {
            await _savedPlaces.SaveAsync(saved!, _lifetime.Token);
            if (_disposed) return;
            _saved.Insert(0, saved!);
            while (_saved.Count > MapsStoreLogic.MaxSavedPlaces) _saved.RemoveAt(_saved.Count - 1);
            RefreshSavedPlacesList();
            if (!ReferenceEquals(form, _saveFormSurface)) return;
            _scene.SetStatus($"Saved “{saved!.DisplayName}” to this device.");
            CloseSaveForm();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!_disposed && ReferenceEquals(form, _saveFormSurface))
                _scene.SetStatus("The place could not be saved. Your entries are still here.");
        }
        finally
        {
            Interlocked.Exchange(ref _savingPlace, 0);
        }
    }

    internal static bool TryCreateSavedPlaceFromForm(
        MapPlace place,
        JsonElement values,
        DateTimeOffset savedAt,
        out SavedMapPlace? saved,
        out string? validationError)
    {
        ArgumentNullException.ThrowIfNull(place);
        saved = null;
        validationError = null;
        if (values.ValueKind != JsonValueKind.Object
            || !values.TryGetProperty("structured-form.input.displayName", out var nameValue)
            || nameValue.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(nameValue.GetString()))
        {
            validationError = "The saved place name is required.";
            return false;
        }
        var displayName = nameValue.GetString()!.Trim();
        if (!MapJourneyLogic.IsCoordinateValid(place.Location))
        {
            validationError = "This place has invalid coordinates.";
            return false;
        }
        if (displayName.Length > 160)
        {
            validationError = "Use up to 160 characters for the saved place name.";
            return false;
        }
        string? note = null;
        if (values.TryGetProperty("structured-form.input.note", out var noteValue) && noteValue.ValueKind != JsonValueKind.Null)
        {
            if (noteValue.ValueKind != JsonValueKind.String || noteValue.GetString()!.Trim().Length > 4000)
            {
                validationError = "Use up to 4,000 characters for the note.";
                return false;
            }
            var noteText = noteValue.GetString()!.Trim();
            if (noteText.Length != 0) note = noteText;
        }
        saved = new SavedMapPlace(Guid.NewGuid().ToString("N"), displayName, note, place.Location, savedAt);
        return true;
    }

    private void CloseSaveForm()
    {
        _scene.HideSaveForm();
        var surface = _saveFormSurface;
        _saveFormSurface = null;
        _placeBeingSaved = null;
        if (surface is null) return;
        surface.ActionCompleted -= OnSavePlaceFormActionCompleted;
        if (surface.Document is { } document) _genUiInstances.Remove(document.Origin.InstanceId);
        surface.Dispose();
    }

    private async Task CopySelectedCoordinatesAsync()
    {
        if (_disposed) return;
        var location = _selectedPlace?.Location ?? _endPlace?.Location ?? _startPlace?.Location;
        if (location is null)
        {
            _scene.SetStatus("Choose a place first; copying applies to the most recently chosen place.");
            return;
        }
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            _scene.SetStatus("The platform clipboard is unavailable.");
            return;
        }
        try
        {
            var text = $"{location.Latitude.ToString("0.######", CultureInfo.InvariantCulture)}, " +
                       $"{location.Longitude.ToString("0.######", CultureInfo.InvariantCulture)}";
            await clipboard.SetTextAsync(text);
            _scene.SetStatus($"Copied coordinates: {text}.");
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _scene.SetStatus($"Coordinates could not be copied: {failure.Message}");
        }
    }

    private void RefreshSavedPlacesList()
    {
        _scene.SetSavedPlaces([.. _saved.Select(place => place.DisplayName)]);
    }

    private void RefreshRecentSearchesList()
    {
        _scene.SetRecentSearches([.. _recentSearches]);
    }

    private static string Describe(MapPlace place)
    {
        var detail = string.IsNullOrWhiteSpace(place.DetailLine) ? string.Empty : $" — {place.DetailLine}";
        var category = string.IsNullOrWhiteSpace(place.Category) ? string.Empty : $" ({place.Category})";
        return $"{place.DisplayName}{category}{detail}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        InvalidateRoute();
        SizeChanged -= OnSizeChanged;
        Interlocked.Exchange(ref _tileLoading, null)?.Cancel();
        _lifetime.Cancel();
        CloseSaveForm();
        _scene.SaveFormCancelled -= OnSaveFormCancelled;
        _scene.DataWorkbookRequested -= OnOpenDataRequested;
        DataWorkbookRequested = null;
        _lifetime.Dispose();
        Scene.Root = null;
        _scene.Dispose();
    }
}
