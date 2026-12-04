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

/// <summary>The authored V7 Advanced Response Settings (s13.C.9): output limit, temperature,
/// Repeat Reasoning, repetition penalty and the System Prompt App Default/Override boundary with
/// durable compare-and-swap. It is a saved request, not a proven provider capability.</summary>
public sealed class HomeModelResponseSettingsEditorTests
{
    [AvaloniaFact]
    public async Task Authored_advanced_response_settings_save_and_reopen_the_durable_choice()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-response-settings-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(token);
        Assert.NotNull(actor);
        var modelKey = new ModelIdentity("Provider", "profile-model").StableKey;
        var key = HomeModelResponseSettingsRepository.ProfileKey(actor!.ProfileId!, modelKey);
        try
        {
            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null,
                modelProfiles: new HomeModelProfileRepository(store),
                contextPolicies: new HomeModelContextPolicyRepository(store),
                responseSettings: new HomeModelResponseSettingsRepository(store));
            var window = new Window { Content = page, Width = 1000, Height = 2400 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 2400));
                window.Arrange(new Rect(0, 0, 1000, 2400));
                window.UpdateLayout();
                Find<Button>(page, "discover-model-details")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Assert.Equal("profile", page.CurrentView);

                Assert.False(Find<Control>(page, "profile-response-settings-body").IsVisible);
                await page.DispatchAsync("models.profile-response-settings", null, token);
                window.UpdateLayout();
                Assert.True(Find<Control>(page, "profile-response-settings-body").IsVisible);
                Assert.Equal("App Default",
                    Find<Button>(page, "profile-system-prompt-app-default").Content);
                Assert.Equal("Override",
                    Find<Button>(page, "profile-system-prompt-override").Content);

                Find<NumericUpDown>(page, "profile-response-output-limit").Value = 512;
                Find<NumericUpDown>(page, "profile-response-temperature").Value = 0.7m;
                Find<NumericUpDown>(page, "profile-response-penalty").Value = 1.1m;
                Find<Button>(page, "profile-response-repeat-reasoning")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-system-prompt-override")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Find<TextBox>(page, "profile-system-prompt-override-text").Text =
                    "Review the incoming plan before applying it.";
                Dispatcher.UIThread.RunJobs();
                Assert.True(page.TryGetValue("profile.responseSystemPromptOverrideMode", out var selectedMode) &&
                    selectedMode is true);
                Assert.True(page.TryGetValue("profile.responseOutputLimit", out var selectedLimit) &&
                    selectedLimit is "512");
                Assert.True(page.TryGetValue("profile.responseRepeatReasoning", out var selectedRepeat) &&
                    selectedRepeat is true);
                Assert.True(page.TryGetValue("profile.canSaveResponseSettings", out var selectedCanSave) &&
                    selectedCanSave is true,
                    page.TryGetValue("profile.responseValidation", out var selectedValidation)
                        ? selectedValidation?.ToString() : "no validation text");
                await page.DispatchAsync("models.profile-response-settings-save", null, token);

                var saved = await new HomeModelResponseSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(key);
                Assert.NotNull(saved);
                Assert.Equal(512L, saved!.OutputLimitTokens);
                Assert.Equal(0.7m, saved.Temperature);
                Assert.True(saved.RepeatReasoning);
                Assert.Equal(1.1m, saved.RepetitionPenalty);
                Assert.Equal(HomeModelSystemPromptMode.Override, saved.SystemPromptMode);
                Assert.Equal("Review the incoming plan before applying it.", saved.SystemPromptOverride);
                Assert.Equal(1, saved.Revision);
                window.UpdateLayout();
                Assert.Contains("Advanced response settings saved",
                    Find<TextBlock>(page, "profile-response-settings-status").Text,
                    StringComparison.OrdinalIgnoreCase);

                // Reopen the profile: the durable choice is read back.
                await page.DispatchAsync("models.profile-close", null, token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                await page.DispatchAsync("models.profile-response-settings", null, token);
                window.UpdateLayout();
                Assert.True(page.TryGetValue("profile.responseSystemPromptOverrideMode", out var mode) &&
                    mode is true);
                Assert.True(page.TryGetValue("profile.responseRepeatReasoning", out var repeat) &&
                    repeat is true);
                Assert.True(page.TryGetValue("profile.responseOutputLimit", out var output) &&
                    output is "512");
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
    public async Task Advanced_response_settings_are_explicitly_unavailable_without_the_durable_owner()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-response-settings-{Guid.NewGuid():N}.json");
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
                await page.DispatchAsync("models.profile-response-settings", null, token);
                window.UpdateLayout();
                Assert.False(Find<Control>(page, "profile-response-settings-body").IsVisible);
                Assert.True(Find<TextBlock>(page, "profile-response-settings-unavailable").IsVisible);
                Assert.Contains("unavailable",
                    Find<TextBlock>(page, "profile-response-settings-unavailable").Text,
                    StringComparison.OrdinalIgnoreCase);
                Assert.False(page.TryGetValue("profile.canSaveResponseSettings", out var canSave) &&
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
                    new HashSet<string> { "Text" }, "Transformer", "8B", 32_768, "Q4", HomeDiscoverLocality.Local,
                    HomeDiscoverInstallState.Installed, HomeDiscoverConnectionState.Connected, null, null, null, null, null,
                    null, new HashSet<HomeDiscoverAction>(), DisplayName: "Profile model")]));
        public Task<HomeDiscoverActionResult> ExecuteAsync(HomeDiscoverActionRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
