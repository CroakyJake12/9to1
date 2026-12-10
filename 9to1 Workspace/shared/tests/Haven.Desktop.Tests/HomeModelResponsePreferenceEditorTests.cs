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

/// <summary>The authored V7 Response Preferences section: the three memory choices, bounded
/// personality/custom instructions, and a durable compare-and-swap save read back on reopen.</summary>
public sealed class HomeModelResponsePreferenceEditorTests
{
    [AvaloniaFact]
    public async Task Authored_response_preferences_save_memory_personality_and_instructions()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-response-editor-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(token);
        Assert.NotNull(actor);
        var modelKey = new ModelIdentity("Provider", "profile-model").StableKey;
        var responseKey = HomeModelResponsePreferenceRepository.ProfileKey(actor!.ProfileId!, modelKey);
        try
        {
            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null,
                modelProfiles: new HomeModelProfileRepository(store),
                contextPolicies: new HomeModelContextPolicyRepository(store),
                responsePreferences: new HomeModelResponsePreferenceRepository(store));
            var window = new Window { Content = page, Width = 1000, Height = 1800 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 1800));
                window.Arrange(new Rect(0, 0, 1000, 1800));
                window.UpdateLayout();

                Find<Button>(page, "discover-model-details").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "discover-edit-profile").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.Equal("profile", page.CurrentView);
                Assert.True(page.TryGetValue("profile.memoryOn", out var on) && on is true);
                Assert.Contains("shared 9to1 memory", Find<TextBlock>(page, "profile-memory-explanation").Text,
                    StringComparison.OrdinalIgnoreCase);

                Find<Button>(page, "profile-memory-separate")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.True(page.TryGetValue("profile.memorySeparate", out var separate) && separate is true);
                window.UpdateLayout();
                Assert.Contains("isolated", Find<TextBlock>(page, "profile-memory-explanation").Text,
                    StringComparison.OrdinalIgnoreCase);

                Find<TextBox>(page, "profile-personality").Text = "Concise reviewer";
                Find<TextBox>(page, "profile-instructions").Text = "Prefer short answers";
                Dispatcher.UIThread.RunJobs();
                Find<Button>(page, "profile-response-save")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();

                var saved = await new HomeModelResponsePreferenceRepository(new FileHomeCoreStateStore(path))
                    .GetAsync(responseKey);
                Assert.NotNull(saved);
                Assert.Equal(HomeModelMemoryMode.Separate, saved!.Memory);
                Assert.Equal("Concise reviewer", saved.Personality);
                Assert.Equal("Prefer short answers", saved.CustomInstructions);
                Assert.Contains("Response preferences saved", Find<TextBlock>(page, "profile-response-status").Text);

                // Reopen the profile: the memory choice and both text values are read back.
                await page.DispatchAsync("models.profile-close", null, token);
                Find<Button>(page, "discover-edit-profile").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.True(page.TryGetValue("profile.memorySeparate", out var reopened) && reopened is true);
                Assert.Equal("Concise reviewer", Find<TextBox>(page, "profile-personality").Text);
                Assert.Equal("Prefer short answers", Find<TextBox>(page, "profile-instructions").Text);

                // An oversized instruction is refused with a real explanation and no overwrite.
                Find<TextBox>(page, "profile-instructions").Text =
                    new string('i', HomeModelResponsePreferenceEditor.MaximumCustomInstructionsLength + 1);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.False(Find<Button>(page, "profile-response-save").IsEnabled);
                Assert.Contains("8,001", Find<TextBlock>(page, "profile-response-explanation").Text);
                Assert.Equal(HomeModelMemoryMode.Separate,
                    (await new HomeModelResponsePreferenceRepository(new FileHomeCoreStateStore(path))
                        .GetAsync(responseKey))!.Memory);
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
