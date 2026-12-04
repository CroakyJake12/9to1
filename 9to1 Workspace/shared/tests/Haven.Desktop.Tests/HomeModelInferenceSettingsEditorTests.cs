using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Dulche.Runtime;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Home;
using HavenOS.Home.Core;
using HavenOS.Home.Discover;
using Xunit;
using DiscoverPage = Haven.Desktop.Views.Pages.Home.HomeDiscoverPage;

namespace Haven.Desktop.Tests;

/// <summary>The authored V7 Inference Settings (s13.C.7): real observed device identities and
/// capacities, the five engine choices, explicit global-default inheritance, profile VRAM/RAM limits
/// and durable compare-and-swap. It is a saved request, not a device reservation or a loaded model.</summary>
public sealed class HomeModelInferenceSettingsEditorTests
{
    private const string GpuId = "0000:01:00.0";
    private const long GiB = HomeModelInferenceSettingsEditor.GiB;

    [AvaloniaFact]
    public async Task Authored_inference_settings_save_reopen_and_keep_an_override()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-inference-settings-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(token);
        Assert.NotNull(actor);
        var modelKey = new ModelIdentity("Provider", "profile-model").StableKey;
        var settingsKey = HomeModelInferenceSettingsRepository.ProfileKey(actor!.ProfileId!, modelKey);
        var defaultsKey = HomeModelInferenceSettingsRepository.DefaultsKey(actor.ProfileId!);
        var gpu = new HomeModelInferenceDevice(GpuId, "NVIDIA RTX 5080", 16 * GiB, 14 * GiB);
        var pool = new HomeModelInferenceDevicePool(DateTimeOffset.UtcNow, 96 * GiB, 80 * GiB, [gpu]);
        try
        {
            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null,
                modelProfiles: new HomeModelProfileRepository(store),
                contextPolicies: new HomeModelContextPolicyRepository(store),
                roleSettings: new HomeModelRoleSettingsRepository(store),
                inferenceSettings: new HomeModelInferenceSettingsRepository(store),
                inferenceDevicePool: _ => Task.FromResult<HomeModelInferenceDevicePool?>(pool));
            var window = new Window { Content = page, Width = 1000, Height = 2600 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 2600));
                window.Arrange(new Rect(0, 0, 1000, 2600));
                window.UpdateLayout();

                Find<Button>(page, "discover-model-details")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.Equal("profile", page.CurrentView);

                // The section is authored, collapsed, and starts by inheriting the global defaults.
                Assert.Contains(AuthoredCuiControls.Enumerate(page).OfType<TextBlock>(),
                    text => text.Text == "Inference Settings");
                Assert.False(Find<Control>(page, "profile-inference-body").IsVisible);
                Assert.Null(await new HomeModelInferenceSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(settingsKey));

                await page.DispatchAsync("models.profile-inference-settings", null, token);
                window.UpdateLayout();
                Assert.True(Find<Control>(page, "profile-inference-body").IsVisible);
                Assert.Equal("Thunder — MoEs",
                    Find<Button>(page, "profile-inference-engine-thunder").Content);
                Assert.Equal("Lightning — Dense",
                    Find<Button>(page, "profile-inference-engine-lightning").Content);
                Assert.Equal("Fandango — Voice",
                    Find<Button>(page, "profile-inference-engine-fandango").Content);
                Assert.Contains("96 GiB total", Find<TextBlock>(page, "profile-inference-system-memory").Text);
                Assert.Contains("1 observed GPU", Find<TextBlock>(page, "profile-inference-pool").Text);
                var authoredDevice = Assert.Single(Find<ListBox>(page, "profile-inference-devices")
                    .ItemsSource!.OfType<HomeModelInferenceDeviceChoice>());
                Assert.Contains("16 GiB total", authoredDevice.Label);

                // Choose a deliberate override and allocate the real observed GPU.
                Find<Button>(page, "profile-inference-engine-lightning")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-inference-inherit")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var devices = Find<ListBox>(page, "profile-inference-devices");
                var row = Assert.Single(devices.ItemsSource!.OfType<HomeModelInferenceDeviceChoice>());
                devices.SelectedItems!.Add(row);
                Dispatcher.UIThread.RunJobs();
                Find<NumericUpDown>(page, "profile-inference-vram-limit").Value = 12;
                Find<NumericUpDown>(page, "profile-inference-ram-limit").Value = 64;
                Find<NumericUpDown>(page, "profile-inference-ram-headroom").Value = 2;
                Find<NumericUpDown>(page, "profile-inference-vram-headroom").Value = 1;
                Dispatcher.UIThread.RunJobs();
                await page.DispatchAsync("models.profile-inference-save", null, token);

                var saved = await new HomeModelInferenceSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(settingsKey);
                Assert.NotNull(saved);
                Assert.False(saved!.InheritGlobalDefaults);
                Assert.Equal(HomeModelInferenceEngine.Lightning, saved.Preferences.Engine);
                Assert.Equal([GpuId], saved.Preferences.IncludedDeviceIds);
                Assert.Equal(12 * GiB, saved.Preferences.VramLimitBytes);
                Assert.Equal(64 * GiB, saved.Preferences.SystemRamLimitBytes);
                Assert.Equal(2 * GiB, saved.Preferences.MinimumRamHeadroomBytes);
                Assert.Equal(1 * GiB, saved.Preferences.MinimumVramHeadroomBytes);
                Assert.Equal(1, saved.Revision);
                window.UpdateLayout();
                Assert.Contains("Inference settings saved",
                    Find<TextBlock>(page, "profile-inference-status").Text, StringComparison.OrdinalIgnoreCase);
                Assert.True(page.TryGetValue("profile.inferenceEngineLightning", out var engine) &&
                    engine is true);
                Assert.True(page.TryGetValue("profile.inferenceInherit", out var inherit) &&
                    inherit is false);

                // Reopen the profile: the durable override is read back.
                await page.DispatchAsync("models.profile-close", null, token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                await page.DispatchAsync("models.profile-inference-settings", null, token);
                window.UpdateLayout();
                Assert.True(page.TryGetValue("profile.inferenceEngineLightning", out var reopenedEngine) &&
                    reopenedEngine is true);
                Assert.True(page.TryGetValue("profile.inferenceVramLimit", out var vramLimit) &&
                    vramLimit is "12");
                Assert.True(page.TryGetValue("profile.inferenceRamLimit", out var ramLimit) &&
                    ramLimit is "64");

                // Saving global defaults while the profile overrides does not overwrite the override.
                Find<Button>(page, "profile-inference-save-defaults")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                var defaults = await new HomeModelInferenceSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetDefaultsAsync(defaultsKey);
                Assert.NotNull(defaults);
                Assert.Equal(HomeModelInferenceEngine.Lightning, defaults!.Preferences.Engine);
                var stillOverride = await new HomeModelInferenceSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(settingsKey);
                Assert.False(stillOverride!.InheritGlobalDefaults);
                Assert.Equal(1, stillOverride.Revision);

                // Switching back to inherit retains the deliberate override values in the record.
                await page.DispatchAsync("models.profile-inference-inherit", null, token);
                await page.DispatchAsync("models.profile-inference-save", null, token);
                var inherited = await new HomeModelInferenceSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(settingsKey);
                Assert.True(inherited!.InheritGlobalDefaults);
                Assert.Equal(HomeModelInferenceEngine.Lightning, inherited.Preferences.Engine);
                Assert.Equal(2, inherited.Revision);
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

    [AvaloniaFact]
    public async Task Inference_settings_are_explicitly_unavailable_without_the_durable_owner()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-inference-settings-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        try
        {
            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null,
                modelProfiles: new HomeModelProfileRepository(store),
                contextPolicies: new HomeModelContextPolicyRepository(store));
            var window = new Window { Content = page, Width = 1000, Height = 2000 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 2000));
                window.Arrange(new Rect(0, 0, 1000, 2000));
                window.UpdateLayout();
                Find<Button>(page, "discover-model-details")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                await page.DispatchAsync("models.profile-inference-settings", null, token);
                window.UpdateLayout();
                Assert.False(Find<Control>(page, "profile-inference-body").IsVisible);
                Assert.True(Find<TextBlock>(page, "profile-inference-unavailable").IsVisible);
                Assert.Contains("unavailable",
                    Find<TextBlock>(page, "profile-inference-unavailable").Text,
                    StringComparison.OrdinalIgnoreCase);
                Assert.False(page.TryGetValue("profile.canSaveInference", out var canSave) && canSave is true);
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
