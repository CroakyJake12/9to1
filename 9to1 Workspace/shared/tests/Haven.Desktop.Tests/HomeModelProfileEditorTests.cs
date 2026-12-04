using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Dulche.Runtime;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Home;
using HavenOS.Home.Core;
using HavenOS.Home.Discover;
using Xunit;
using DiscoverPage = Haven.Desktop.Views.Pages.Home.HomeDiscoverPage;

namespace Haven.Desktop.Tests;

/// <summary>The authored V7 Model Hub profile editor: real profile-owned persistence for the
/// role, Show in picker and context policy, with the Model Details section expanded first.</summary>
public sealed class HomeModelProfileEditorTests
{
    [AvaloniaFact]
    public async Task Authored_profile_editor_saves_the_profile_and_context_policy_to_the_local_profile()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-profile-editor-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(token);
        Assert.NotNull(actor);
        var modelKey = new ModelIdentity("Provider", "profile-model").StableKey;
        var profileKey = HomeModelProfileRepository.ProfileKey(actor!.ProfileId!, modelKey);
        var contextKey = HomeModelContextPolicyRepository.ProfileKey(actor.ProfileId!, modelKey);
        using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
            homeProfiles: profiles, dulche: null, modelProfiles: new HomeModelProfileRepository(store),
            contextPolicies: new HomeModelContextPolicyRepository(store));
        var window = new Window { Content = page, Width = 1000, Height = 1400 };
        window.Show();
        try
        {
            await page.ActivateAsync(token);
            window.Measure(new Size(1000, 1400));
            window.Arrange(new Rect(0, 0, 1000, 1400));
            window.UpdateLayout();
            Assert.Equal("discover", page.CurrentView);

            Find<Button>(page, "discover-model-details").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await page.TryPrepareToCloseAsync(token);
            Assert.Equal("details", page.CurrentView);
            Assert.True(Find<Button>(page, "discover-edit-profile").IsEffectivelyVisible);

            Find<Button>(page, "discover-edit-profile").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await page.TryPrepareToCloseAsync(token);
            window.UpdateLayout();
            Assert.Equal("profile", page.CurrentView);
            Assert.Equal("Profile model", Find<TextBox>(page, "profile-name").Text);
            Assert.True(Find<Control>(page, "discover-model-profile").IsVisible);
            Assert.Null(await new HomeModelProfileRepository(store).GetAsync(profileKey));

            await page.DispatchAsync("models.profile-role-settings", null, token);
            window.UpdateLayout();
            var role = Find<TextBox>(page, "profile-role-description");
            Assert.True(role.IsEffectivelyVisible);
            role.Text = "Review design screenshots";
            Dispatcher.UIThread.RunJobs();
            Find<TextBox>(page, "profile-model-nickname").Text = "Design reviewer";
            Find<TextBox>(page, "profile-user-nickname").Text = "Jacob";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("weights", Find<TextBlock>(page, "profile-nickname-explanation").Text,
                StringComparison.OrdinalIgnoreCase);
            await page.DispatchAsync("models.profile-show-in-picker", null, token);
            await page.DispatchAsync("models.profile-save", null, token);

            var saved = await new HomeModelProfileRepository(new FileHomeCoreStateStore(path)).GetAsync(profileKey);
            Assert.NotNull(saved);
            Assert.Equal("Profile model", saved!.DisplayName);
            Assert.Equal("Review design screenshots", saved.RoleDescription);
            Assert.Equal("Design reviewer", saved.ModelNickname);
            Assert.Equal("Jacob", saved.UserNickname);
            Assert.False(saved.ShowInPicker);
            Assert.Equal(1, saved.Revision);

            await page.DispatchAsync("models.profile-context-manual", null, token);
            window.UpdateLayout();
            var tokens = Find<NumericUpDown>(page, "profile-context-tokens");
            Assert.True(tokens.IsEffectivelyVisible);
            tokens.Value = 16_000;
            Dispatcher.UIThread.RunJobs();
            await page.DispatchAsync("models.profile-context-save", null, token);

            var context = await new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path)).GetAsync(contextKey);
            Assert.NotNull(context);
            Assert.Equal(HomeModelContextPolicyMode.Manual, context!.Mode);
            Assert.Equal(16_000, context.EffectiveTokens);
            Assert.Equal(32_768, context.ModelCapacity);
            Assert.Equal(1, context.Revision);
            window.UpdateLayout();
            Assert.Equal("Set manually · 16,000 tokens", Find<TextBlock>(page, "profile-context-policy").Text);

            await page.DispatchAsync("models.profile-close", null, token);
            Assert.Equal("details", page.CurrentView);
        }
        finally
        {
            await page.CloseAndDrainAsync();
            window.Content = null;
            window.Close();
            page.Dispose();
            if (File.Exists(path)) File.Delete(path);
        }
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
