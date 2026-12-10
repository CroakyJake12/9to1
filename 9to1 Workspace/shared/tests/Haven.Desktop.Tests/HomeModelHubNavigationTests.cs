using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dulche.Runtime;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Home;
using HavenOS.Home.Core;
using HavenOS.Home.Discover;
using Xunit;
using DiscoverPage = Haven.Desktop.Views.Pages.Home.HomeDiscoverPage;

namespace Haven.Desktop.Tests;

/// <summary>The authored V7 Model Hub top tabs and the Downloaded Models → Model Profiles
/// and Roles list. It uses the real saved-profile repository and the current catalogue; a
/// model missing from the catalogue stays visible but cannot be opened. Created Models is
/// honest about the absent Train artifact owner rather than inventing a row.</summary>
public sealed class HomeModelHubNavigationTests
{
    private const string Provider = "Provider";

    [AvaloniaFact]
    public async Task Downloaded_profiles_list_is_backed_by_saved_profiles_and_opens_the_real_editor()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-model-hub-nav-{Guid.NewGuid():N}.json");
        try
        {
            var store = new FileHomeCoreStateStore(path);
            var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
            var actor = await profiles.GetCurrentAsync(token);
            Assert.NotNull(actor);
            var repository = new HomeModelProfileRepository(store);
            var savedKey = new ModelIdentity(Provider, "profile-model").StableKey;
            var missingKey = new ModelIdentity(Provider, "missing-model").StableKey;
            Assert.NotNull(await repository.SaveAsync(new(
                HomeModelProfileRepository.ProfileKey(actor!.ProfileId!, savedKey), actor.ProfileId!, savedKey,
                "Design review", "Reviews designs", "visual review", ShowInPicker: true, Revision: 1), 0));
            Assert.NotNull(await repository.SaveAsync(new(
                HomeModelProfileRepository.ProfileKey(actor.ProfileId!, missingKey), actor.ProfileId!, missingKey,
                "Missing model", "", "", ShowInPicker: false, Revision: 1), 0));

            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null, modelProfiles: repository,
                contextPolicies: new HomeModelContextPolicyRepository(store));
            var window = new Window { Content = page, Width = 1000, Height = 1200 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 1200));
                window.Arrange(new Rect(0, 0, 1000, 1200));
                window.UpdateLayout();
                Assert.Equal("discover", page.CurrentView);
                Assert.True(Find<Button>(page, "discover-downloaded-models").IsEffectivelyVisible);
                Assert.True(Find<Button>(page, "discover-created-models").IsEffectivelyVisible);
                Assert.False(Find<Control>(page, "downloaded-subtabs").IsEffectivelyVisible);

                Find<Button>(page, "discover-downloaded-models").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(await page.TryPrepareToCloseAsync(token));
                window.UpdateLayout();
                Assert.Equal("mine", page.CurrentView);
                Assert.True(Find<Control>(page, "downloaded-subtabs").IsEffectivelyVisible);
                Assert.True(Find<Button>(page, "downloaded-model-list").IsEffectivelyVisible);

                Find<Button>(page, "downloaded-model-profiles").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(await page.TryPrepareToCloseAsync(token));
                window.UpdateLayout();
                Assert.Equal("profiles", page.CurrentView);
                Assert.Equal(2, page.GetVisualDescendants().OfType<Control>().Count(control =>
                    control.Name == "discover-profile-card" && control.IsEffectivelyVisible));
                var reviewCard = Assert.Single(page.GetVisualDescendants().OfType<Control>(), control =>
                    control.Name == "discover-profile-card" && control.IsEffectivelyVisible &&
                    control.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.Name == "discover-profile-name" && text.Text == "Design review"));
                var reviewOpen = Assert.Single(reviewCard.GetVisualDescendants().OfType<Button>(), button =>
                    button.Name == "discover-profile-open");
                Assert.True(reviewOpen.IsEffectivelyEnabled);
                Assert.Contains("visual review", string.Join(" ",
                    reviewCard.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text)));
                var missingCard = Assert.Single(page.GetVisualDescendants().OfType<Control>(), control =>
                    control.Name == "discover-profile-card" && control.IsEffectivelyVisible &&
                    control.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.Name == "discover-profile-name" && text.Text == "Missing model"));
                var missingOpen = Assert.Single(missingCard.GetVisualDescendants().OfType<Button>(), button =>
                    button.Name == "discover-profile-open");
                Assert.False(missingOpen.IsEffectivelyEnabled);
                Assert.Contains("not in the current catalogue", ToolTip.GetTip(missingOpen) as string ?? "");

                reviewOpen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(await page.TryPrepareToCloseAsync(token));
                window.UpdateLayout();
                Assert.Equal("profile", page.CurrentView);
                Assert.Equal("Design review", Find<TextBox>(page, "profile-name").Text);
                Assert.Contains("visual review", Find<TextBox>(page, "profile-role-description").Text);

                Find<TextBox>(page, "profile-name").Text = "Updated review";
                Dispatcher.UIThread.RunJobs();
                await page.DispatchAsync("models.profile-save", null, token);
                var updated = await repository.GetAsync(HomeModelProfileRepository.ProfileKey(
                    actor.ProfileId!, savedKey));
                Assert.Equal("Updated review", updated!.DisplayName);
                Assert.Equal(2, updated.Revision);
                await page.DispatchAsync("models.profile-close", null, token);
                window.UpdateLayout();
                Assert.Equal("profiles", page.CurrentView);
                Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.Name == "discover-profile-name" && text.Text == "Updated review");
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
    public async Task Created_models_stays_honest_until_a_train_artifact_owner_is_connected()
    {
        var token = TestContext.Current.CancellationToken;
        using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]));
        var window = new Window { Content = page, Width = 1000, Height = 900 };
        window.Show();
        try
        {
            await page.ActivateAsync(token);
            Find<Button>(page, "discover-created-models").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(await page.TryPrepareToCloseAsync(token));
            window.Measure(new Size(1000, 900));
            window.Arrange(new Rect(0, 0, 1000, 900));
            window.UpdateLayout();
            Assert.Equal("created", page.CurrentView);
            Assert.True(Find<Control>(page, "discover-created-view").IsEffectivelyVisible);
            Assert.False(Find<Control>(page, "discover-catalogue").IsEffectivelyVisible);
            Assert.False(Find<Control>(page, "downloaded-subtabs").IsEffectivelyVisible);
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Control>(), control =>
                control.Name == "discover-profile-card" && control.IsEffectivelyVisible);
            var explanation = Find<Control>(page, "created-empty").GetVisualDescendants().OfType<TextBlock>()
                .First(text => text.Text?.Contains("does not invent", StringComparison.Ordinal) == true);
            Assert.Contains("Train", explanation.Text!);
        }
        finally
        {
            await page.CloseAndDrainAsync();
            window.Content = null;
            window.Close();
            page.Dispose();
        }
    }

    private static T Find<T>(Control page, string name) where T : Control =>
        Assert.Single(AuthoredCuiControls.Enumerate(page).OfType<T>(), control => control.Name == name);

    private sealed class Source : IHomeDiscoverCatalogueSource
    {
        public string ProviderId => Provider;
        public Task<HomeDiscoverProviderSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new HomeDiscoverProviderSnapshot(ProviderId, Provider,
                HomeDiscoverConnectionState.Connected, HomeDiscoverSourceState.Available, "revision-1",
                [
                    new(new(ProviderId, "profile-model"), "profile-model", null,
                        new HashSet<HomeDiscoverCategory> { HomeDiscoverCategory.Chat },
                        new HashSet<string> { "Text" }, "Transformer", "8B", 32_768, "Q4",
                        HomeDiscoverLocality.Local, HomeDiscoverInstallState.Installed,
                        HomeDiscoverConnectionState.Connected, null, null, null, null, null, null,
                        new HashSet<HomeDiscoverAction>(), DisplayName: "Profile model"),
                ]));
        public Task<HomeDiscoverActionResult> ExecuteAsync(HomeDiscoverActionRequest request,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
