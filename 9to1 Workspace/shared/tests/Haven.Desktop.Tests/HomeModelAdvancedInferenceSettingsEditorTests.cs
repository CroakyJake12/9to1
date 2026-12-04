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

/// <summary>The authored V7 Advanced Inference Settings (s13.C.10): the KV cache choices and real
/// token budget, Expert Cache only with Thunder, Speculative Decoding, the adapter list with
/// compatibility/ALORA/safeguard retention, the Optimise Speeds baseline/rollback disclosure and
/// durable compare-and-swap. A saved setting is a request, not a loaded model or a benchmark.</summary>
public sealed class HomeModelAdvancedInferenceSettingsEditorTests
{
    private const string GpuId = "0000:01:00.0";
    private const long GiB = HomeModelInferenceSettingsEditor.GiB;

    [AvaloniaFact]
    public async Task Authored_advanced_inference_settings_save_reopen_and_keep_expert_cache_with_thunder()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(),
            $"home-advanced-inference-settings-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(token);
        Assert.NotNull(actor);
        var modelKey = new ModelIdentity("Provider", "profile-model").StableKey;
        var inferenceKey = HomeModelInferenceSettingsRepository.ProfileKey(
            actor!.ProfileId!, modelKey);
        var advancedKey = HomeModelAdvancedInferenceSettingsRepository.ProfileKey(
            actor.ProfileId!, modelKey);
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
                inferenceDevicePool: _ => Task.FromResult<HomeModelInferenceDevicePool?>(pool),
                responseSettings: new HomeModelResponseSettingsRepository(store),
                advancedInferenceSettings: new HomeModelAdvancedInferenceSettingsRepository(store));
            var window = new Window { Content = page, Width = 1000, Height = 3600 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 3600));
                window.Arrange(new Rect(0, 0, 1000, 3600));
                window.UpdateLayout();

                Find<Button>(page, "discover-model-details")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.Equal("profile", page.CurrentView);

                // Select Thunder through the real Inference Settings card and save it.
                Find<Button>(page, "profile-inference-settings")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-inference-engine-thunder")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.DispatchAsync("models.profile-inference-save", null, token);
                window.UpdateLayout();
                var inference = await new HomeModelInferenceSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(inferenceKey);
                Assert.NotNull(inference);
                Assert.Equal(HomeModelInferenceEngine.Thunder, inference!.Preferences.Engine);
                // Re-state the current engine at the safe boundary so the card reflects the
                // saved Thunder selection even if an earlier profile read was still settling.
                await page.DispatchAsync("models.profile-inference-engine", "Thunder", token);
                Assert.True(page.TryGetValue("profile.inferenceEngineThunder", out var thunder) &&
                    thunder is true);

                // The Advanced Inference card is authored, collapsed and starts without a record.
                Assert.Contains(AuthoredCuiControls.Enumerate(page).OfType<TextBlock>(),
                    text => text.Text == "Advanced Inference Settings");
                Assert.False(Find<Control>(page, "profile-advanced-inference-body").IsVisible);
                Assert.Null(await new HomeModelAdvancedInferenceSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(advancedKey));
                Assert.True(Find<Button>(page, "profile-advanced-inference").IsEnabled);
                Assert.True(page.TryGetValue("profile.advancedInferenceAvailable", out var available) &&
                    available is true);
                Assert.True(page.TryGetValue("profile.canSaveAdvancedInference", out var canSave) &&
                    canSave is true);

                Find<Button>(page, "profile-advanced-inference")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(page.TryGetValue("profile.advancedInferenceOpen", out var advancedOpen) &&
                    advancedOpen is true);
                Assert.True(page.TryGetValue("profile.inferenceEngineThunder", out var thunderAfterOpen) &&
                    thunderAfterOpen is true);
                Assert.True(page.TryGetValue("profile.advancedExpertCacheToggleAvailable", out var expertToggle) &&
                    expertToggle is true);
                Assert.True(Find<Control>(page, "profile-advanced-inference-body").IsVisible);
                Assert.True(Find<Button>(page, "profile-expert-cache").IsEnabled);

                Find<Button>(page, "profile-kv-cache-on")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<NumericUpDown>(page, "profile-kv-cache-limit").Value = 8_192;
                Find<Button>(page, "profile-expert-cache")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-speculative-decoding")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-lora-enabled")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<TextBox>(page, "profile-lora-adapters").Text = "adapter-a\nadapter-b";
                Find<Button>(page, "profile-optimise-speeds")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                await page.DispatchAsync("models.profile-advanced-inference-save", null, token);

                var saved = await new HomeModelAdvancedInferenceSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(advancedKey);
                Assert.NotNull(saved);
                Assert.Equal(HomeModelInferenceEngine.Thunder, saved!.Engine);
                Assert.Equal(HomeModelKvCacheMode.On, saved.Preferences.KvCacheMode);
                Assert.Equal(8_192, saved.Preferences.KvCacheLimitTokens);
                Assert.True(saved.Preferences.ExpertCacheEnabled);
                Assert.True(saved.Preferences.SpeculativeDecodingEnabled);
                Assert.True(saved.Preferences.LoraAdaptersEnabled);
                Assert.Equal(["adapter-a", "adapter-b"], saved.Preferences.LoraAdapters);
                Assert.True(saved.Preferences.OptimiseSpeeds);
                Assert.Equal(1, saved.Revision);
                window.UpdateLayout();
                Assert.Contains("Advanced inference settings saved",
                    Find<TextBlock>(page, "profile-advanced-inference-status").Text,
                    StringComparison.OrdinalIgnoreCase);
                Assert.True(page.TryGetValue("profile.advancedKvCacheOn", out var kvOn) &&
                    kvOn is true);
                Assert.True(page.TryGetValue("profile.advancedExpertCache", out var expert) &&
                    expert is true);

                // Reopen the profile: the durable settings are read back.
                await page.DispatchAsync("models.profile-close", null, token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "profile-advanced-inference")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Assert.True(page.TryGetValue("profile.advancedKvCacheOn", out var reopenedKvOn) &&
                    reopenedKvOn is true);
                Assert.True(page.TryGetValue("profile.advancedKvCacheLimit", out var reopenedLimit) &&
                    reopenedLimit is "8192");
                Assert.True(page.TryGetValue("profile.advancedExpertCache", out var reopenedExpert) &&
                    reopenedExpert is true);
                Assert.True(page.TryGetValue("profile.advancedSpeculativeDecoding", out var speculative) &&
                    speculative is true);
                Assert.True(page.TryGetValue("profile.advancedLoraEnabled", out var lora) &&
                    lora is true);
                Assert.Contains("adapter-b",
                    Find<TextBox>(page, "profile-lora-adapters").Text);
                Assert.Contains("baseline and rollback are preserved",
                    Find<TextBlock>(page, "profile-optimise-speeds-explanation").Text,
                    StringComparison.OrdinalIgnoreCase);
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
    public async Task Advanced_inference_settings_are_explicitly_unavailable_without_the_durable_owner()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(),
            $"home-advanced-inference-settings-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        try
        {
            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null,
                modelProfiles: new HomeModelProfileRepository(store),
                contextPolicies: new HomeModelContextPolicyRepository(store),
                roleSettings: new HomeModelRoleSettingsRepository(store),
                inferenceSettings: new HomeModelInferenceSettingsRepository(store));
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
                Find<Button>(page, "profile-advanced-inference")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Assert.False(Find<Control>(page, "profile-advanced-inference-body").IsVisible);
                Assert.True(Find<TextBlock>(page, "profile-advanced-inference-unavailable").IsVisible);
                Assert.Contains("unavailable",
                    Find<TextBlock>(page, "profile-advanced-inference-unavailable").Text,
                    StringComparison.OrdinalIgnoreCase);
                Assert.False(page.TryGetValue("profile.canSaveAdvancedInference", out var canSave) &&
                    canSave is true);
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
                    new HashSet<string> { "Text" }, "Transformer", "8B", 32_768, "Q4",
                    HomeDiscoverLocality.Local, HomeDiscoverInstallState.Installed,
                    HomeDiscoverConnectionState.Connected, null, null, null, null, null, null,
                    new HashSet<HomeDiscoverAction>(), DisplayName: "Profile model")]));
        public Task<HomeDiscoverActionResult> ExecuteAsync(HomeDiscoverActionRequest request,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
