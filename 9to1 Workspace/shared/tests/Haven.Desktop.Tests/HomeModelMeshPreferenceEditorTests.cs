using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dulche.Runtime;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Home;
using HavenOS.Home.Core;
using HavenOS.Home.Discover;
using Xunit;
using DiscoverPage = Haven.Desktop.Views.Pages.Home.HomeDiscoverPage;

namespace Haven.Desktop.Tests;

/// <summary>The authored V7 Mesh profile section: two independent switches in order, saved
/// immediately through the durable compare-and-swap owner and reopened with their real state.</summary>
public sealed class HomeModelMeshPreferenceEditorTests
{
    [AvaloniaFact]
    public async Task Authored_mesh_switches_save_and_reopen_the_durable_profile_choice()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-mesh-editor-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(token);
        Assert.NotNull(actor);
        var modelKey = new ModelIdentity("Provider", "profile-model").StableKey;
        var meshKey = HomeModelMeshPreferenceRepository.ProfileKey(actor!.ProfileId!, modelKey);
        try
        {
            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null,
                modelProfiles: new HomeModelProfileRepository(store),
                contextPolicies: new HomeModelContextPolicyRepository(store),
                meshPreferences: new HomeModelMeshPreferenceRepository(store));
            var window = new Window { Content = page, Width = 1000, Height = 1600 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 1600));
                window.Arrange(new Rect(0, 0, 1000, 1600));
                window.UpdateLayout();

                Find<Button>(page, "discover-model-details")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.Equal("profile", page.CurrentView);
                Assert.False(Find<Control>(page, "profile-mesh-body").IsVisible);

                Find<Button>(page, "profile-mesh-settings")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.True(Find<Control>(page, "profile-mesh-body").IsVisible);
                Assert.Equal("Sync weights and profile across your Mesh", Find<Button>(page, "profile-mesh-weights").Content);
                Assert.Equal("Use as remote endpoint for other devices on the Mesh",
                    Find<Button>(page, "profile-mesh-endpoint").Content);
                Assert.Null(await new HomeModelMeshPreferenceRepository(new FileHomeCoreStateStore(path))
                    .GetAsync(meshKey));

                Find<Button>(page, "profile-mesh-weights")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                var saved = await new HomeModelMeshPreferenceRepository(new FileHomeCoreStateStore(path))
                    .GetAsync(meshKey);
                Assert.NotNull(saved);
                Assert.True(saved!.SyncWeightsAndProfile);
                Assert.False(saved.RemoteEndpoint);

                Find<Button>(page, "profile-mesh-endpoint")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                var both = await new HomeModelMeshPreferenceRepository(new FileHomeCoreStateStore(path))
                    .GetAsync(meshKey);
                Assert.NotNull(both);
                Assert.True(both!.SyncWeightsAndProfile);
                Assert.True(both.RemoteEndpoint);
                Assert.Equal(2, both.Revision);
                Assert.Contains("remote inference endpoint", Find<TextBlock>(page, "profile-mesh-explanation").Text,
                    StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Mesh preferences saved", Find<TextBlock>(page, "profile-mesh-status").Text,
                    StringComparison.OrdinalIgnoreCase);

                // Reopen the profile: the saved switches and explanation are read back.
                await page.DispatchAsync("models.profile-close", null, token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                await page.DispatchAsync("models.profile-mesh-settings", null, token);
                window.UpdateLayout();
                Assert.True(page.TryGetValue("profile.meshSyncWeights", out var sync) && sync is true);
                Assert.True(page.TryGetValue("profile.meshRemoteEndpoint", out var endpoint) && endpoint is true);
            }
            finally
            {
                await page.CloseAndDrainAsync();
                window.Content = null;
                window.Close();
                page.Dispose();
            }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static T Find<T>(Control page, string name) where T : Control =>
        Assert.Single(AuthoredCuiControls.Enumerate(page).OfType<T>(), control => control.Name == name);

    private sealed class Source : IHomeDiscoverCatalogueSource
    {
        public string ProviderId => "Provider";
        public Task<HomeDiscoverProviderSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new HomeDiscoverProviderSnapshot(ProviderId, "Provider",
                HomeDiscoverConnectionState.Connected, HomeDiscoverSourceState.Available, "revision-1",
                [new(new(ProviderId, "profile-model"), "profile-model", null,
                    new HashSet<HomeDiscoverCategory> { HomeDiscoverCategory.Chat },
                    new HashSet<string> { "Text" }, "Transformer", "8B", 32_768, "Q4", HomeDiscoverLocality.Local,
                    HomeDiscoverInstallState.Installed, HomeDiscoverConnectionState.Connected, null, null, null, null, null,
                    null, new HashSet<HomeDiscoverAction>(), DisplayName: "Profile model")]));
        public Task<HomeDiscoverActionResult> ExecuteAsync(HomeDiscoverActionRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
