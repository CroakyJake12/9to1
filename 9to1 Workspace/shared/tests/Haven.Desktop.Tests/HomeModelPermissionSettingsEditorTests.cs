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

/// <summary>The authored V7 Advanced Permission Options (s13.C.11): three sparse lists, the
/// scoped Allow/Deny/Block/Always Allow gate, restrictive remembered choices and durable
/// compare-and-swap. No profile setting grants a new source.</summary>
public sealed class HomeModelPermissionSettingsEditorTests
{
    private const string GpuId = "0000:01:00.0";
    private const long GiB = HomeModelInferenceSettingsEditor.GiB;
    private const string GitScope = "plugin:git | run-command | workspace";
    private const string OtherScope = "plugin:files | access-files | private";

    [AvaloniaFact]
    public async Task Authored_permission_lists_save_reopen_and_gate_blocks_a_new_scope()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(),
            $"home-permission-settings-{Guid.NewGuid():N}.json");
        var store = new FileHomeCoreStateStore(path);
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(token);
        Assert.NotNull(actor);
        var modelKey = new ModelIdentity("Provider", "profile-model").StableKey;
        var permissionKey = HomeModelPermissionSettingsRepository.ProfileKey(
            actor!.ProfileId!, modelKey);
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
                advancedInferenceSettings: new HomeModelAdvancedInferenceSettingsRepository(store),
                permissionSettings: new HomeModelPermissionSettingsRepository(store));
            var window = new Window { Content = page, Width = 1000, Height = 3800 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 3800));
                window.Arrange(new Rect(0, 0, 1000, 3800));
                window.UpdateLayout();
                Find<Button>(page, "discover-model-details")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.Equal("profile", page.CurrentView);

                Assert.Contains(AuthoredCuiControls.Enumerate(page).OfType<TextBlock>(),
                    text => text.Text == "Advanced Permission Options");
                Assert.False(Find<Control>(page, "profile-permission-body").IsVisible);
                Find<Button>(page, "profile-advanced-permission-options")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(Find<Control>(page, "profile-permission-body").IsVisible);
                Assert.Equal(string.Empty,
                    Find<TextBox>(page, "profile-permission-whitelist").Text);
                Assert.False(Find<Control>(page, "profile-permission-gate").IsVisible);

                Find<TextBox>(page, "profile-permission-whitelist").Text = GitScope;
                Find<TextBox>(page, "profile-permission-greylist").Text =
                    "plugin:image | create-image | workspace";
                Find<TextBox>(page, "profile-permission-blacklist").Text = OtherScope;
                Dispatcher.UIThread.RunJobs();
                await page.DispatchAsync("models.profile-permission-save", null, token);

                var saved = await new HomeModelPermissionSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(permissionKey);
                Assert.NotNull(saved);
                Assert.Equal([GitScope], saved!.Lists.AlwaysAllow);
                Assert.Equal(["plugin:image | create-image | workspace"], saved.Lists.AlwaysAsk);
                Assert.Equal([OtherScope], saved.Lists.AlwaysBlock);
                Assert.Equal(1, saved.Revision);

                // A remembered Whitelist entry is allowed without a gate.
                SetRequest(page, "plugin:git", "run-command", "workspace");
                Find<Button>(page, "profile-permission-check")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.False(Find<Control>(page, "profile-permission-gate").IsVisible);
                Assert.Contains("Allowed for this request",
                    Find<TextBlock>(page, "profile-permission-current").Text,
                    StringComparison.OrdinalIgnoreCase);

                // An unlisted permission shows the scoped gate; Block remembers it and wins.
                SetRequest(page, "plugin:new", "call-tools", "workspace");
                Find<Button>(page, "profile-permission-check")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(Find<Control>(page, "profile-permission-gate").IsVisible);
                Find<Button>(page, "profile-permission-block")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.False(Find<Control>(page, "profile-permission-gate").IsVisible);
                Assert.Contains("Blocked",
                    Find<TextBlock>(page, "profile-permission-current").Text,
                    StringComparison.OrdinalIgnoreCase);
                Assert.Contains("plugin:new | call-tools | workspace",
                    Find<TextBox>(page, "profile-permission-blacklist").Text);

                await page.DispatchAsync("models.profile-permission-save", null, token);
                var blocked = await new HomeModelPermissionSettingsRepository(
                    new FileHomeCoreStateStore(path)).GetAsync(permissionKey);
                Assert.Contains("plugin:new | call-tools | workspace",
                    blocked!.Lists.AlwaysBlock);
                Assert.Equal(2, blocked.Revision);

                // Reopen the profile: the durable lists are read back.
                await page.DispatchAsync("models.profile-close", null, token);
                Find<Button>(page, "discover-edit-profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                Find<Button>(page, "profile-advanced-permission-options")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Assert.Contains(GitScope,
                    Find<TextBox>(page, "profile-permission-whitelist").Text);
                Assert.Contains("plugin:new | call-tools | workspace",
                    Find<TextBox>(page, "profile-permission-blacklist").Text);
                Assert.True(page.TryGetValue("profile.canSavePermission", out var canSave) &&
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

    [AvaloniaFact]
    public async Task Advanced_permission_options_are_explicitly_unavailable_without_the_durable_owner()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(),
            $"home-permission-settings-{Guid.NewGuid():N}.json");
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
                Find<Button>(page, "profile-advanced-permission-options")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Assert.False(Find<Control>(page, "profile-permission-body").IsVisible);
                Assert.True(Find<TextBlock>(page, "profile-permission-unavailable").IsVisible);
                Assert.Contains("unavailable",
                    Find<TextBlock>(page, "profile-permission-unavailable").Text,
                    StringComparison.OrdinalIgnoreCase);
                Assert.False(page.TryGetValue("profile.canSavePermission", out var canSave) &&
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

    private static void SetRequest(DiscoverPage page, string tool, string action, string resource)
    {
        Find<TextBox>(page, "profile-permission-tool").Text = tool;
        Find<TextBox>(page, "profile-permission-action").Text = action;
        Find<TextBox>(page, "profile-permission-resource").Text = resource;
        Dispatcher.UIThread.RunJobs();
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
