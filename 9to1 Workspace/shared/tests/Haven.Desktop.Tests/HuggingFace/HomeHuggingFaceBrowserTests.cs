using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Views.Pages.Home;

namespace Haven.Desktop.Tests.HuggingFace;

public sealed class HomeHuggingFaceBrowserTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Device_recommendation_reviews_exact_metadata_and_requires_explicit_install(bool changedRevision)
    {
        var service = new FakeService();
        using var browser = Create(service);
        var window = new Window { Content = browser, Width = 390, Height = 760 };
        window.Show();
        try
        {
            // Use the shipped release catalogue with a synthetic CPU-only device.
            // Nothing is downloaded by this controlled service.
            var hardware = new LocalModelHardware(DateTimeOffset.UnixEpoch, "x64", 8, 64L << 30, 48L << 30, []);
            var recommendation = Assert.Single(ApprovedLocalModels.ForDevice(hardware, 1, null));
            var details = recommendation.Repository;
            service.RecommendationDetails = changedRevision ? details with { CommitSha = "old-revision" } : details;
            await browser.ReviewAsync(recommendation, service.CurrentActor, CancellationToken.None);
            window.UpdateLayout();
            Assert.Equal(0, service.InstallCalls);
            var files = Find<ListBox>(browser, "hf-files");
            var install = Find<Button>(browser, "hf-install");
            if (changedRevision)
            {
                Assert.Null(files.SelectedItem);
                Assert.False(install.IsEnabled);
                Assert.Contains("could not be verified", Find<TextBlock>(browser, "hf-repository-details").Text);
                Assert.Equal(0, service.InstallCalls);
            }
            else
            {
                Assert.Equal(details.Files[0], files.SelectedItem);
                Assert.True(install.IsEnabled);
                Click(browser, "hf-install");
                await service.InstallCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(1, service.InstallCalls);
                Assert.Equal("profile-a", service.LastInstallProfile);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Public_search_and_install_show_verified_details_without_claiming_runtime_readiness()
    {
        var service = new FakeService { TokenAvailable = false };
        using var browser = Create(service);
        var window = new Window { Content = browser, Width = 900, Height = 760 };
        window.Show();
        try
        {
            Find<TextBox>(browser, "hf-query").Text = "small instruct";
            Click(browser, "hf-search");
            await service.SearchCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var repositories = Find<ListBox>(browser, "hf-repositories");
            Assert.Single(repositories.ItemsSource!.Cast<HuggingFaceModelSummary>());
            Assert.Equal("small instruct", service.LastQuery);

            repositories.SelectedIndex = 0;
            await service.DetailsCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var fileList = Find<ListBox>(browser, "hf-files");
            Assert.Single(fileList.ItemsSource!.Cast<HuggingFaceModelFile>());
            Click(browser, "hf-details");
            window.UpdateLayout();
            Assert.Contains(browser.GetVisualDescendants().OfType<TextBlock>(), item =>
                item.IsEffectivelyVisible && item.Text is { } details && details.Contains("MIT")
                && details.Contains("0123456789ab") && details.Contains("SHA-256"));

            fileList.SelectedIndex = 0;
            Click(browser, "hf-install");
            await service.InstallCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitForUiAsync(() => Find<TextBlock>(browser, "hf-install-status").Text?.Contains("Waiting for Dulche to refresh", StringComparison.Ordinal) == true,
                "the completed install status to reach the UI");
            var status = Find<TextBlock>(browser, "hf-install-status").Text;
            Assert.Contains("Waiting for Dulche to refresh", status);
            Assert.DoesNotContain("Model installed.", status);
            Assert.Equal("profile-a", service.LastInstallProfile);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Gated_install_requires_saved_token_and_token_input_is_masked_and_cleared()
    {
        var service = new FakeService { TokenAvailable = false, Gated = true };
        using var browser = Create(service);
        var window = new Window { Content = browser, Width = 900, Height = 760 };
        window.Show();
        try
        {
            await browser.ActivateAsync(CancellationToken.None);
            var query = Find<TextBox>(browser, "hf-query");
            query.Text = "private model";
            Click(browser, "hf-search");
            await service.SearchCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Find<ListBox>(browser, "hf-repositories").SelectedIndex = 0;
            await service.DetailsCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var files = Find<ListBox>(browser, "hf-files");
            files.SelectedIndex = 0;
            var install = Find<Button>(browser, "hf-install");
            Assert.False(install.IsEnabled);

            Click(browser, "hf-account");
            window.UpdateLayout();
            var token = Find<TextBox>(browser, "hf-token");
            Assert.True(token.IsEffectivelyVisible);
            Assert.Equal('•', token.PasswordChar);
            token.Text = "hf-secret-value";
            Click(browser, "hf-token-save");
            Assert.Equal(string.Empty, token.Text);
            token.Undo();
            Assert.Equal(string.Empty, token.Text);
            Assert.False(token.IsUndoEnabled);
            await service.TokenSaved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitForUiAsync(() => install.IsEnabled && Find<TextBlock>(browser, "hf-token-status").Text?.Contains("saved securely", StringComparison.OrdinalIgnoreCase) == true,
                "the saved token state to reach the gated install controls");
            Assert.Equal("hf-secret-value", service.SavedToken);
            Assert.DoesNotContain("hf-secret-value", Find<TextBlock>(browser, "hf-token-status").Text);
            Assert.True(install.IsEnabled);

            Click(browser, "hf-token-remove");
            await service.TokenRemoved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitForUiAsync(() => !install.IsEnabled, "token removal to disable gated installation");
            Assert.False(install.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Authentication_revision_change_cancels_install_even_when_profile_id_is_unchanged()
    {
        var service = new FakeService { HoldInstall = true };
        using var browser = Create(service);
        var window = new Window { Content = browser, Width = 900, Height = 760 };
        window.Show();
        try
        {
            Find<TextBox>(browser, "hf-query").Text = "small instruct";
            Click(browser, "hf-search");
            await service.SearchCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Find<ListBox>(browser, "hf-repositories").SelectedIndex = 0;
            await service.DetailsCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Find<ListBox>(browser, "hf-files").SelectedIndex = 0;
            Click(browser, "hf-install");
            await service.InstallStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            service.CurrentActor = service.CurrentActor with { AuthenticationRevision = "revision-b" };
            await service.InstallCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(service.InstallToken.IsCancellationRequested);
            Assert.DoesNotContain("Installed org/tiny-instruct-GGUF", Find<TextBlock>(browser, "hf-install-status").Text);
        }
        finally { service.ReleaseInstall.TrySetResult(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Deactivate_clears_profile_A_selection_before_profile_B_activation()
    {
        var service = new FakeService { TokenAvailable = true };
        using var browser = Create(service);
        var window = new Window { Content = browser, Width = 900, Height = 760 };
        window.Show();
        try
        {
            await browser.ActivateAsync(CancellationToken.None);
            await SearchAndSelectRepositoryAsync(browser, service);
            Assert.Single(Find<ListBox>(browser, "hf-repositories").ItemsSource!.Cast<HuggingFaceModelSummary>());
            Assert.Single(Find<ListBox>(browser, "hf-files").ItemsSource!.Cast<HuggingFaceModelFile>());

            browser.Deactivate();
            Assert.Empty(Find<ListBox>(browser, "hf-repositories").ItemsSource!.Cast<HuggingFaceModelSummary>());
            Assert.Empty(Find<ListBox>(browser, "hf-files").ItemsSource!.Cast<HuggingFaceModelFile>());
            Assert.False(Find<Button>(browser, "hf-install").IsEnabled);

            service.CurrentActor = new("actor-b", "profile-b", null, null, "revision-b");
            service.TokenAvailable = false;
            await browser.ActivateAsync(CancellationToken.None);
            Assert.Equal("profile-b", service.LastTokenProfile);
            Assert.Contains("No token is saved", Find<TextBlock>(browser, "hf-token-status").Text);
            Assert.Empty(Find<ListBox>(browser, "hf-repositories").ItemsSource!.Cast<HuggingFaceModelSummary>());
            Assert.Empty(Find<ListBox>(browser, "hf-files").ItemsSource!.Cast<HuggingFaceModelFile>());
            Assert.False(Find<Button>(browser, "hf-install").IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Idle_authentication_revision_change_clears_old_selection_and_refreshes_token_state()
    {
        var service = new FakeService { TokenAvailable = true };
        using var browser = Create(service);
        var window = new Window { Content = browser, Width = 900, Height = 760 };
        window.Show();
        try
        {
            await browser.ActivateAsync(CancellationToken.None);
            await SearchAndSelectRepositoryAsync(browser, service);
            Find<ListBox>(browser, "hf-files").SelectedIndex = 0;
            Assert.True(Find<Button>(browser, "hf-install").IsEnabled);

            service.CurrentActor = service.CurrentActor with { AuthenticationRevision = "revision-b" };
            service.TokenAvailable = false;
            await browser.ActivateAsync(CancellationToken.None);
            Assert.Equal("profile-a", service.LastTokenProfile);
            Assert.Contains("No token is saved", Find<TextBlock>(browser, "hf-token-status").Text);
            Assert.Empty(Find<ListBox>(browser, "hf-repositories").ItemsSource!.Cast<HuggingFaceModelSummary>());
            Assert.Empty(Find<ListBox>(browser, "hf-files").ItemsSource!.Cast<HuggingFaceModelFile>());
            Assert.False(Find<Button>(browser, "hf-install").IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Gated_install_rechecks_token_for_the_captured_actor_instead_of_using_cached_status()
    {
        var service = new FakeService { TokenAvailable = true, Gated = true };
        using var browser = Create(service);
        var window = new Window { Content = browser, Width = 900, Height = 760 };
        window.Show();
        try
        {
            await browser.ActivateAsync(CancellationToken.None);
            await SearchAndSelectRepositoryAsync(browser, service);
            Find<ListBox>(browser, "hf-files").SelectedIndex = 0;
            var install = Find<Button>(browser, "hf-install");
            Assert.True(install.IsEnabled);

            service.TokenAvailable = false; // Token was revoked outside this browser after activation.
            Click(browser, "hf-install");
            Assert.Equal("profile-a", service.LastTokenProfile);
            Assert.Equal(0, service.InstallCalls);
            Assert.False(install.IsEnabled);
            Assert.Contains("No token is saved", Find<TextBlock>(browser, "hf-token-status").Text);
            Assert.Contains("requires an authorized account token", Find<TextBlock>(browser, "hf-install-status").Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Deactivation_cancels_in_flight_install_and_drops_late_ui_result()
    {
        var service = new FakeService { HoldInstall = true };
        using var browser = Create(service);
        var window = new Window { Content = browser, Width = 900, Height = 760 };
        window.Show();
        try
        {
            Find<TextBox>(browser, "hf-query").Text = "small instruct";
            Click(browser, "hf-search");
            await service.SearchCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Find<ListBox>(browser, "hf-repositories").SelectedIndex = 0;
            await service.DetailsCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Find<ListBox>(browser, "hf-files").SelectedIndex = 0;
            Click(browser, "hf-install");
            await service.InstallStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            browser.Deactivate();
            Assert.True(service.InstallToken.IsCancellationRequested);
            service.ReleaseInstall.TrySetResult();
            await service.InstallCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.DoesNotContain("Installed model", Find<TextBlock>(browser, "hf-install-status").Text);
        }
        finally { service.ReleaseInstall.TrySetResult(); window.Close(); }
    }

    private static HomeHuggingFaceBrowser Create(FakeService service) => new(service,
        _ => ValueTask.FromResult<AuthenticatedResourceActor?>(service.CurrentActor),
        async (body, token) => await body(token));

    private static async Task SearchAndSelectRepositoryAsync(HomeHuggingFaceBrowser browser, FakeService service)
    {
        Find<TextBox>(browser, "hf-query").Text = "small instruct";
        Click(browser, "hf-search");
        await service.SearchCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Find<ListBox>(browser, "hf-repositories").SelectedIndex = 0;
        await service.DetailsCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task WaitForUiAsync(Func<bool> condition, string expectedState)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            await Dispatcher.UIThread.InvokeAsync(() => Dispatcher.UIThread.RunJobs());
            if (condition()) return;
            await Task.Delay(10);
        }

        await Dispatcher.UIThread.InvokeAsync(() => Dispatcher.UIThread.RunJobs());
        Assert.True(condition(), $"Timed out waiting for {expectedState}.");
    }

    private static void Click(Control root, string id) => Find<Button>(root, id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T Find<T>(Control root, string id) where T : Control =>
        Assert.Single(AuthoredCuiControls.Enumerate(root).OfType<T>(), control => control.Name == id);

    private sealed class FakeService : IHuggingFaceModelService
    {
        private readonly HuggingFaceModelSummary _summary = new("org/tiny-instruct-GGUF", 1200, 34, false);
        private readonly HuggingFaceModelDetails _details = new("org/tiny-instruct-GGUF", "0123456789abcdef", "MIT", false,
            [new("tiny-instruct.Q4_K_M.gguf", 1024, new string('a', 64))]);
        public HuggingFaceModelDetails? RecommendationDetails { get; set; }
        public Task<HuggingFaceModelDetails> GetRecommendationAsync(string profileId,
            LocalModelRecommendation recommendation, CancellationToken cancellationToken)
        {
            Assert.Equal("profile-a", profileId);
            Assert.True(ApprovedLocalModels.Contains(recommendation.Repository, recommendation.File));
            return Task.FromResult(RecommendationDetails ?? throw new InvalidOperationException("No reviewed model."));
        }
        public bool TokenAvailable { get; set; }
        public bool Gated { get; set; }
        public bool HoldInstall { get; set; }
        public AuthenticatedResourceActor CurrentActor { get; set; } = new("actor-a", "profile-a", null, null, "revision-a");
        public string? LastQuery { get; private set; }
        public string? LastInstallProfile { get; private set; }
        public string? LastTokenProfile { get; private set; }
        public string? SavedToken { get; private set; }
        public int InstallCalls { get; private set; }
        public CancellationToken InstallToken { get; private set; }
        public TaskCompletionSource SearchCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DetailsCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource TokenSaved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource TokenRemoved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource InstallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource InstallCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseInstall { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<HuggingFaceModelSummary>> SearchAsync(string profileId, string query, CancellationToken cancellationToken)
        {
            Assert.Equal("profile-a", profileId);
            LastQuery = query;
            SearchCompleted.TrySetResult();
            return Task.FromResult<IReadOnlyList<HuggingFaceModelSummary>>([_summary with { Gated = Gated }]);
        }

        public Task<HuggingFaceModelDetails> GetDetailsAsync(string profileId, string repositoryId, CancellationToken cancellationToken)
        {
            Assert.Equal("profile-a", profileId);
            DetailsCompleted.TrySetResult();
            return Task.FromResult(_details with { Gated = Gated });
        }

        public async Task<HuggingFaceInstallResult> InstallAsync(string profileId, HuggingFaceModelDetails model,
            HuggingFaceModelFile file, IProgress<HuggingFaceInstallProgress>? progress, CancellationToken cancellationToken)
        {
            LastInstallProfile = profileId;
            InstallCalls++;
            InstallToken = cancellationToken;
            InstallStarted.TrySetResult();
            try
            {
                if (HoldInstall) await ReleaseInstall.Task.WaitAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new(HuggingFaceInstallPhase.Downloading, 1024, 1024));
                return new("org/tiny-instruct-GGUF/tiny-instruct.Q4_K_M.gguf", model.RepositoryId, model.CommitSha,
                    file.Path, file.Sha256, file.Size);
            }
            finally { InstallCompleted.TrySetResult(); }
        }

        public Task<bool> HasTokenAsync(string profileId, CancellationToken cancellationToken)
        {
            LastTokenProfile = profileId;
            return Task.FromResult(TokenAvailable);
        }
        public Task SaveTokenAsync(string profileId, string token, CancellationToken cancellationToken)
        {
            SavedToken = token;
            TokenAvailable = true;
            TokenSaved.TrySetResult();
            return Task.CompletedTask;
        }
        public Task RemoveTokenAsync(string profileId, CancellationToken cancellationToken)
        {
            TokenAvailable = false;
            TokenRemoved.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
