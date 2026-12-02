using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Data;
using Haven.Infrastructure;
using Haven.UI;
using HavenOS.Home.Core;

namespace Haven.Desktop.Tests;

public sealed class DataBrowsePageLifetimeTests
{
    [AvaloniaFact]
    public async Task Unified_landing_creates_real_workbook_and_stale_close_fence_refuses_new_edit()
    {
        var token = TestContext.Current.CancellationToken;
        using var paths = new Paths();
        using var bus = new HavenEventBus();
        var repository = new DataWorkbookRepository(paths);
        using var page = new DataPage(bus, repository, new DataXlsxFormatService(), new DataWorkbookQueryService());
        page.BindOriginalBrowsePresentation(() => true);
        await page.InitializeAsync(token);
        page.DemandOriginalInitializedWorkbook();
        Assert.Null(page.Workbook);
        var key = new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None);
        page.Route.LandingNewWorkbookButton.KeyDown(key);
        page.Route.LandingNewWorkbookButton.KeyUp(key);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (page.Workbook is null || !page.Route.NewWorkbookButton.GetValue(HavenProperties.Enabled))
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Native Data create did not settle.");
            await Task.Delay(10, token);
        }
        var id = page.Workbook!.Id;
        page.Route.CellValueInput.Text = "first draft";
        Assert.True(await page.PrepareToCloseAsync("First preparation", token));
        var stale = page.CaptureOriginalBrowseCloseFence();
        Assert.NotNull(stale);
        page.Route.CellValueInput.Text = "newer draft";
        Assert.False(page.IsOriginalBrowseCloseFenceCurrent(stale));
        Assert.Throws<InvalidOperationException>(() => { page.BeginOriginalPreparedBrowseClose(stale); });
        Assert.Null(page.OriginalClose);
        Assert.True(page.IsDirty);
        Assert.True(await page.PrepareToCloseAsync("Second preparation", token));
        var current = page.CaptureOriginalBrowseCloseFence();
        Assert.NotNull(current);
        var actualClose = page.BeginOriginalPreparedBrowseClose(current);
        Assert.Same(actualClose, page.OriginalClose);
        Assert.Same(actualClose, page.CloseAndDrainAsync());
        await actualClose;
        var reopened = await new DataWorkbookRepository(paths).LoadAsync(id, token);
        Assert.Equal("newer draft", reopened?.Sheets[0].GetCell(0, 0)?.Value);
        Assert.Single(await repository.ListAsync(token));
    }

    [Fact]
    public async Task Profile_change_denies_original_workbook_access()
    {
        var token = TestContext.Current.CancellationToken;
        using var paths = new Paths();
        var principal = new Principal();
        var profiles = new HomeLocalProfileIdentity(new FileHomeCoreStateStore(Path.Combine(paths.DataDirectory, "home.json")), principal);
        var actor = await profiles.GetCurrentAsync(token);
        Assert.NotNull(actor);
        var repository = new DataWorkbookRepository(paths);
        var actual = DataWorkbook.Create("Original local workbook");
        await repository.SaveAsync(actual, "Initial physical fixture", token);
        var bound = new ProfileBoundDataServices(repository, new DataXlsxFormatService(), new DataWorkbookQueryService(),
            profiles, actor, body => body(), _ => { }, () => true);
        Assert.Same(repository, bound.OriginalRepository);
        Assert.Equal(actual.Id, Assert.Single(await bound.ListAsync(token)).Id);
        principal.Value = "different-principal";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bound.LoadAsync(actual.Id, token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bound.SaveAsync(actual, "Forbidden retry", token));
        Assert.Equal(actual.Version, (await repository.LoadAsync(actual.Id, token))?.Version);
    }

    private sealed class Principal : ITrustedHostPrincipalSource
    {
        internal string Value = "original-data-test-principal";
        public ValueTask<string?> GetPrincipalAsync(CancellationToken token) => ValueTask.FromResult<string?>(Value);
    }
    private sealed class Paths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "data-browse-test-" + Guid.NewGuid().ToString("N"));
        public Paths() => Directory.CreateDirectory(DataDirectory);
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "BrowserProfile");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "Attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "Logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "state.json");
        public void Dispose() => Directory.Delete(DataDirectory, recursive: true);
    }
}
