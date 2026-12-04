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

/// <summary>The authored V7 Advanced Role Settings section (s13.C.15–C.17): collapsed by
/// default with the real role, load, coordination and lifecycle controls, and durable
/// profile-owned persistence with compare-and-swap. It is a saved preference, not a claim
/// that a role was scheduled, assigned or loaded.</summary>
public sealed class HomeModelAdvancedRoleSettingsTests
{
    [AvaloniaFact]
    public async Task Authored_advanced_role_settings_save_and_reopen_the_durable_profile_choice()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-role-settings-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(token);
        Assert.NotNull(actor);
        var modelKey = new ModelIdentity("Provider", "profile-model").StableKey;
        var roleKey = HomeModelRoleSettingsRepository.ProfileKey(actor!.ProfileId!, modelKey);
        try
        {
            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null,
                modelProfiles: new HomeModelProfileRepository(store),
                contextPolicies: new HomeModelContextPolicyRepository(store),
                roleSettings: new HomeModelRoleSettingsRepository(store));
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
                window.UpdateLayout();
                Assert.Equal("profile", page.CurrentView);

                // The section is authored, collapsed, and states the real orchestration boundary.
                Assert.Contains(AuthoredCuiControls.Enumerate(page).OfType<TextBlock>(),
                    text => text.Text == "Advanced Role Settings");
                Assert.False(Find<Control>(page, "profile-advanced-role-body").IsVisible);
                Assert.Null(await new HomeModelRoleSettingsRepository(new FileHomeCoreStateStore(path))
                    .GetAsync(roleKey));

                await page.DispatchAsync("models.profile-advanced-role-settings", null, token);
                window.UpdateLayout();
                Assert.True(Find<Control>(page, "profile-advanced-role-body").IsVisible);
                Assert.Equal("Role enabled", Find<Button>(page, "profile-role-enabled").Content);
                Assert.Equal("Swarm Worker", Find<Button>(page, "profile-role-type-swarm-worker").Content);
                Assert.Equal("Plan Requirement — the admitted Plan Implementation Procedure requires it",
                    Find<Button>(page, "profile-role-load-plan-requirement").Content);
                Assert.Equal("Never automatically, subject to necessary safety and recovery operations",
                    Find<Button>(page, "profile-role-unload-never").Content);

                Find<Button>(page, "profile-role-enabled")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-role-type-worker")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-role-load-when-assigned")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-role-assignment")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-role-mentor-auto")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-role-review-consequential")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-role-unload-after-task")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<Button>(page, "profile-role-background")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Find<TextBox>(page, "profile-role-instructions").Text =
                    "Review incoming design screenshots before approving a release.";
                Find<TextBox>(page, "profile-role-escalation").Text =
                    "Escalate when a release approval is blocked.";
                Find<NumericUpDown>(page, "profile-role-independence").Value = 42;
                Find<NumericUpDown>(page, "profile-role-priority").Value = 60;
                Find<NumericUpDown>(page, "profile-role-max-instances").Value = 2;
                Dispatcher.UIThread.RunJobs();
                await page.DispatchAsync("models.profile-role-save", null, token);

                var saved = await new HomeModelRoleSettingsRepository(new FileHomeCoreStateStore(path))
                    .GetAsync(roleKey);
                Assert.NotNull(saved);
                Assert.True(saved!.RoleEnabled);
                Assert.Equal(HomeModelRoleType.Worker, saved.RoleType);
                Assert.Equal(HomeModelRoleLoadTrigger.WhenAssigned, saved.LoadTrigger);
                Assert.True(saved.AllowModelAssignment);
                Assert.Equal(HomeModelCoordinationChoice.Automatic, saved.PreferredMentor);
                Assert.Equal(HomeModelCoordinationChoice.None, saved.PreferredCoordinator);
                Assert.Equal(42, saved.Independence);
                Assert.Equal(HomeModelRoleReviewRequirement.ConsequentialActions, saved.ReviewRequirements);
                Assert.Equal(HomeModelRoleUnloadTrigger.AfterTaskCompletion, saved.UnloadTrigger);
                Assert.True(saved.AllowBackgroundExecution);
                Assert.Equal(2, saved.MaximumInstances);
                Assert.Equal(1, saved.Revision);
                Assert.Equal("Review incoming design screenshots before approving a release.",
                    saved.CustomRoleInstructions);
                window.UpdateLayout();
                Assert.Contains("Advanced role settings saved",
                    Find<TextBlock>(page, "profile-role-status").Text, StringComparison.OrdinalIgnoreCase);

                // Reopen the profile: the saved settings and the section explanation are read back.
                await page.DispatchAsync("models.profile-close", null, token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                await page.DispatchAsync("models.profile-advanced-role-settings", null, token);
                window.UpdateLayout();
                Assert.True(page.TryGetValue("profile.roleEnabled", out var enabled) && enabled is true);
                Assert.True(page.TryGetValue("profile.roleTypeWorker", out var worker) && worker is true);
                Assert.True(page.TryGetValue("profile.roleLoadWhenAssigned", out var load) && load is true);
                Assert.True(page.TryGetValue("profile.roleAssignment", out var assignment) && assignment is true);
                Assert.True(page.TryGetValue("profile.roleIndependence", out var independence) &&
                    independence is 42);
                Assert.Contains("scheduler admission",
                    Find<TextBlock>(page, "profile-role-validation").Text, StringComparison.OrdinalIgnoreCase);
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
    public async Task Advanced_role_settings_are_explicitly_unavailable_without_the_durable_owner()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-role-settings-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        try
        {
            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null,
                modelProfiles: new HomeModelProfileRepository(store),
                contextPolicies: new HomeModelContextPolicyRepository(store));
            var window = new Window { Content = page, Width = 1000, Height = 1400 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 1400));
                window.Arrange(new Rect(0, 0, 1000, 1400));
                window.UpdateLayout();
                Find<Button>(page, "discover-model-details")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                await page.DispatchAsync("models.profile-advanced-role-settings", null, token);
                window.UpdateLayout();
                Assert.False(Find<Control>(page, "profile-advanced-role-body").IsVisible);
                Assert.True(Find<TextBlock>(page, "profile-role-unavailable").IsVisible);
                Assert.Contains("unavailable",
                    Find<TextBlock>(page, "profile-role-unavailable").Text, StringComparison.OrdinalIgnoreCase);
                Assert.False(page.TryGetValue("profile.canSaveRole", out var canSave) && canSave is true);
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
