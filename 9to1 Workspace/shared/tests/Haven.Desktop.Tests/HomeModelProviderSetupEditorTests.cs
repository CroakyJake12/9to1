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

/// <summary>The authored V7 blank-profile provider selection in Model Hub: the five ordered
/// choices, the guidance chat's no-credentials notice, real local artifact validation, an editable
/// incomplete draft and the picker eligibility guard.</summary>
public sealed class HomeModelProviderSetupEditorTests
{
    [AvaloniaFact]
    public async Task Authored_provider_setup_validates_a_local_artifact_and_keeps_incomplete_remote_attempts_editable()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"home-provider-setup-ui-{Guid.NewGuid():N}.json");
        var artifact = Path.Combine(Path.GetTempPath(), $"home-provider-artifact-{Guid.NewGuid():N}.gguf");
        await File.WriteAllTextAsync(artifact, "not a real model", token);
        try
        {
            var store = new FileHomeCoreStateStore(path);
            var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
            var actor = await profiles.GetCurrentAsync(token);
            Assert.NotNull(actor);
            var setUps = new HomeModelProviderSetupRepository(store);
            using var page = new DiscoverPage(new HomeDiscoverCatalog([new Source()]), huggingFace: null,
                homeProfiles: profiles, dulche: null, providerSetups: setUps,
                localArtifactValidator: file => File.Exists(file));
            var window = new Window { Content = page, Width = 1000, Height = 1400 };
            window.Show();
            try
            {
                await page.ActivateAsync(token);
                window.Measure(new Size(1000, 1400));
                window.Arrange(new Rect(0, 0, 1000, 1400));
                window.UpdateLayout();
                Find<Button>(page, "discover-downloaded-models").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(await page.TryPrepareToCloseAsync(token));
                window.UpdateLayout();
                Assert.True(Find<Button>(page, "discover-new-profile").IsEffectivelyVisible);

                Find<Button>(page, "discover-new-profile").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(await page.TryPrepareToCloseAsync(token));
                window.UpdateLayout();
                Assert.Equal("new-profile", page.CurrentView);
                Assert.True(Find<Control>(page, "discover-new-profile-view").IsVisible);
                Assert.Equal("Local GGUF/Zip", Find<Button>(page, "setup-provider-local").Content);
                Assert.Equal("Remote Server/API Key", Find<Button>(page, "setup-provider-remote").Content);
                Assert.Equal("9to1 Cloud (Subscription Required)", Find<Button>(page, "setup-provider-cloud").Content);
                Assert.Equal("CLI Provider", Find<Button>(page, "setup-provider-cli").Content);
                Assert.Equal("Unsure", Find<Button>(page, "setup-provider-unsure").Content);
                Assert.False(Find<Control>(page, "setup-guidance").IsVisible);

                // Choosing Unsure reveals a guidance chat that explicitly refuses credentials.
                Find<Button>(page, "setup-provider-unsure")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.True(Find<TextBlock>(page, "setup-credential-notice").IsEffectivelyVisible);
                Assert.Contains("Do not enter API keys", Find<TextBlock>(page, "setup-credential-notice").Text);
                Assert.False(Find<Button>(page, "setup-save").IsEnabled);

                // A local artifact must be validated on the device before the profile can complete.
                Find<Button>(page, "setup-provider-local")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Find<TextBox>(page, "setup-name").Text = "Design review";
                Find<TextBox>(page, "setup-artifact").Text = artifact;
                Dispatcher.UIThread.RunJobs();
                Assert.True(Find<Button>(page, "setup-validate-artifact").IsEnabled);
                Find<Button>(page, "setup-validate-artifact")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.True(Find<Control>(page, "setup-artifact-validated").IsVisible);
                Assert.True(Find<Button>(page, "setup-save").IsEnabled);

                Find<Button>(page, "setup-save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                var listed = await new HomeModelProviderSetupRepository(new FileHomeCoreStateStore(path))
                    .ListAsync(actor!.ProfileId!, token);
                var saved = Assert.Single(listed);
                Assert.Equal(HomeModelProviderKind.LocalGgufZip, saved.Kind);
                Assert.True(saved.ArtifactValidated);
                Assert.Equal("Design review", saved.DisplayName);
                Assert.True(HomeModelProviderSetupEditor.IsPickerEligible(saved));
                Assert.Contains("complete", Find<TextBlock>(page, "setup-status").Text, StringComparison.OrdinalIgnoreCase);

                // A remote attempt is saved as editable and is not presented as a picker profile.
                Find<Button>(page, "setup-provider-remote")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Find<TextBox>(page, "setup-name").Text = "Work server";
                Find<TextBox>(page, "setup-endpoint").Text = "https://server.example/v1";
                Dispatcher.UIThread.RunJobs();
                Assert.True(Find<TextBlock>(page, "setup-remote-credential-reason").IsEffectivelyVisible);
                Find<Button>(page, "setup-save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();

                var attempts = await new HomeModelProviderSetupRepository(new FileHomeCoreStateStore(path))
                    .ListAsync(actor.ProfileId!, token);
                var remote = Assert.Single(attempts, draft => draft.Kind == HomeModelProviderKind.RemoteServerApiKey);
                Assert.False(HomeModelProviderSetupEditor.IsPickerEligible(remote));
                Assert.Contains("not a picker profile", Find<TextBlock>(page, "setup-status").Text,
                    StringComparison.OrdinalIgnoreCase);

                Find<Button>(page, "setup-cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await page.TryPrepareToCloseAsync(token);
                window.UpdateLayout();
                Assert.Equal("mine", page.CurrentView);
            }
            finally
            {
                await page.CloseAndDrainAsync();
                window.Content = null;
                window.Close();
                page.Dispose();
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(artifact)) File.Delete(artifact);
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
