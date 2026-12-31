using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Maps;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Tests;

public sealed class MapsPageStateTests
{
    private static void Press(Button button)
    {
        var key = new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None);
        Assert.True(button.KeyDown(key));
        Assert.True(button.KeyUp(key));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task A_late_route_cannot_replace_the_current_destination_or_travel_profile()
    {
        using var provider = new Provider();
        using var page = provider.Open();
        var scene = page.HavenScene;
        scene.SearchInput.Text = "public gardens";
        Press(scene.SearchButton);
        scene.ResultsSelect.SelectedIndex = 0;
        scene.ResultsSelect.SelectedIndex = 1;
        Press(scene.RouteButton);
        var older = Assert.Single(provider.Requests);
        scene.ResultsSelect.SelectedIndex = 2;
        Assert.True(older.Token.IsCancellationRequested);
        Press(scene.RouteButton);
        var newer = provider.Requests.Last();
        Assert.Equal(Provider.Places[2].Location, newer.End);
        newer.Reply.SetResult(new([newer.Start, newer.End], 200, TimeSpan.FromMinutes(3), "Driving", "current directions"));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(scene.HasRoute);
        Assert.Contains("current directions", scene.StatusText.Content);
        older.Reply.SetResult(new([older.Start, older.End], 300, TimeSpan.FromMinutes(5), "Driving", "old directions"));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Contains("current directions", scene.StatusText.Content);
        scene.ProfileSelect.SelectedIndex = 1;
        Assert.False(scene.HasRoute);
        Press(scene.RouteButton);
        var walking = provider.Requests.Last();
        Assert.Equal(MapTravelProfile.Walking, walking.Profile);
        scene.ProfileSelect.SelectedIndex = 2;
        Assert.True(walking.Token.IsCancellationRequested);
        walking.Reply.SetException(new IOException("late provider failure"));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Contains("Travel profile changed", scene.StatusText.Content);
        Assert.False(scene.HasRoute);
        Press(scene.RouteButton);
        provider.Requests.Last().Reply.SetResult(new([walking.Start, new GeoPoint(double.NaN, 1)], 0,
            TimeSpan.Zero, "Cycling", "invalid directions"));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.False(scene.HasRoute);
        Assert.DoesNotContain("invalid directions", scene.StatusText.Content);
    }

    [AvaloniaFact]
    public void Tile_feedback_distinguishes_no_coverage_from_a_ready_map_and_preserves_user_actions()
    {
        using var scene = new MapsHavenScene();
        scene.SetTileProvider("fixture");
        scene.SetTileStatus(0, 4, "attribution");
        Assert.Contains("unavailable", scene.StatusText.Content);
        scene.SetTileStatus(2, 4, "attribution");
        Assert.Contains("2 of 4", scene.StatusText.Content);
        scene.SetTileStatus(4, 4, "attribution");
        Assert.Contains("Map ready", scene.StatusText.Content);
        scene.SetStatus("Destination marker set");
        scene.SetTileStatus(0, 4, "attribution");
        Assert.Equal("Destination marker set", scene.StatusText.Content);
    }

    [AvaloniaFact]
    public void Search_results_remain_usable_when_history_is_unwritable_and_newest_search_stays_first()
    {
        using var provider = new Provider { RejectHistory = true };
        using var page = provider.Open();
        var scene = page.HavenScene;
        scene.SearchInput.Text = "Station";
        Press(scene.SearchButton);
        Assert.Equal(3, scene.ResultsSelect.Items.Count);
        Assert.Contains("could not be added", scene.StatusText.Content);
        provider.RejectHistory = false;
        foreach (var query in new[] { "Park", "Station", "PARK" })
        {
            scene.SearchInput.Text = query;
            Press(scene.SearchButton);
        }
        Assert.Equal(new[] { "PARK", "Station", "Museum" }, scene.RecentSearchesSelect.Items);
    }

    [Fact]
    public void Saved_places_reject_invalid_coordinates_and_overlong_values_without_truncating_a_note()
    {
        var place = Provider.Places[0];
        static JsonElement Form(string name, object note) => JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["structured-form.input.displayName"] = name,
            ["structured-form.input.note"] = note
        });
        foreach (var form in new[] { Form(new string('x', 161), ""), Form("Park", new string('x', 4001)), Form("Park", 2) })
        {
            Assert.False(MapsPage.TryCreateSavedPlaceFromForm(place, form, DateTimeOffset.UnixEpoch, out var invalid, out var message));
            Assert.Null(invalid);
            Assert.NotEmpty(message!);
        }
        Assert.False(MapsPage.TryCreateSavedPlaceFromForm(place with { Location = new GeoPoint(95, 0) },
            Form("Park", ""), DateTimeOffset.UnixEpoch, out _, out _));
        var note = new string('y', 4000);
        Assert.True(MapsPage.TryCreateSavedPlaceFromForm(place, Form(" Park ", note),
            DateTimeOffset.UnixEpoch, out var saved, out _));
        Assert.Equal(note, saved!.Note);
        Assert.Equal("Park", saved.DisplayName);
        Assert.Equal(place.Location, saved.Location);
    }

    private sealed record Request(GeoPoint Start, GeoPoint End, MapTravelProfile Profile, CancellationToken Token)
    {
        internal TaskCompletionSource<MapRoute?> Reply { get; } = new();
    }

    private sealed class Provider : IMapService, IMapsSavedPlaceStore, IHttpClientFactory, IAppPaths, IDisposable
    {
        internal static readonly MapPlace[] Places =
        [
            new("a", "One", null, new(52, -1), null), new("b", "Two", null, new(52.1, -1.1), null),
            new("c", "Three", null, new(52.2, -1.2), null)
        ];

        internal List<Request> Requests { get; } = [];
        internal bool RejectHistory;
        internal MapsPage Open()
        {
            var local = new GenUiLocalActionRegistry();
            var instances = new GenUiInstanceStore();
            return new(this, new Haven.Infrastructure.OsmRasterTileSource(this, this), this, new StructuredFormTemplateRuntime(local, instances),
                new GenerativeUiEventRouter([local], new BoundedGenUiEventAuditSink(), instances), instances);
        }

        public Task<MapRoute?> GetRouteAsync(GeoPoint start, GeoPoint end, MapTravelProfile profile, CancellationToken token)
        {
            var request = new Request(start, end, profile, token);
            Requests.Add(request);
            return request.Reply.Task;
        }

        public Task<MapSearchResult> SearchAsync(string query, int limit, CancellationToken token) =>
            Task.FromResult(new MapSearchResult(Places));
        public Task<GeoPoint?> GeocodeAsync(string query, CancellationToken token) => throw new NotSupportedException();
        public Task<string?> ReverseGeocodeAsync(GeoPoint point, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<SavedMapPlace>> GetSavedPlacesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<SavedMapPlace>>([]);
        public Task<IReadOnlyList<string>> GetRecentSearchesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<string>>(["Museum"]);
        public Task RecordSearchAsync(string query, CancellationToken token) =>
            RejectHistory ? throw new UnauthorizedAccessException() : Task.CompletedTask;
        public Guid DataWorkbookId { get; } = Guid.NewGuid();
        public Task SaveAsync(SavedMapPlace place, CancellationToken token) => throw new NotSupportedException();
        public Task RemoveAsync(string id, CancellationToken token) => throw new NotSupportedException();

        private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("maps-scene-");
        private readonly HttpClient _client = new(new Offline());
        public HttpClient CreateClient(string name) => _client;
        public string DataDirectory => _data.FullName;
        public string DatabasePath => Path.Combine(DataDirectory, "maps.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy");
        public void Dispose()
        {
            _client.Dispose();
            _data.Delete(recursive: true);
        }

        private sealed class Offline : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
                Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        }
    }
}
