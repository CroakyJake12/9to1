using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Development;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed partial class DeveloperTaskWorkspaceServiceTests
{
    [AvaloniaFact]
    public async Task Live_reload_updates_the_actual_compiled_draft_and_retains_last_valid_on_error()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Uses the established Linux Home/Files fixture.");
        var token = TestContext.Current.CancellationToken;
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture();
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            const string first = "<Cui><Page><Text text='first live draft' /></Page></Cui>";
            const string latest = "<Cui><Page><Text text='latest live draft' /></Page></Cui>";
            f.Tools.TextValue = first;
            page = await SearchPublicationPage(f, reader.Owner, new PreviewComponentReadiness());
            await page.ActivateAsync(token);
            page.TrySetValue("SourcePath", "Main.cui"); await page.DispatchAsync("dev.open-source", null, token);
            var slot = Assert.IsType<ContentControl>(SearchPublicationField("_cuiPreviewSlot").GetValue(page));
            Assert.True(page.TryGetValue("CuiLiveReloadManual", out var manual)); Assert.Equal(true, manual);
            var reads = f.Tools.ReadCalls;
            await Task.Delay(450, token); Dispatcher.UIThread.RunJobs();
            Assert.Null(slot.Content); // Merely opening source does not opt into automatic compilation.

            await page.DispatchAsync("dev.live-reload-automatic", null, token);
            await WaitForLivePreviewAsync(() => PreviewHash(page) == DeveloperManualSourceEditOwner.Sha256(first), token);
            Assert.IsType<CuiSceneHost>(slot.Content);
            page.TrySetValue("DraftText", "<Cui><Page><Text text='intermediate' /></Page></Cui>");
            page.TrySetValue("DraftText", latest);
            await WaitForLivePreviewAsync(() => PreviewHash(page) == DeveloperManualSourceEditOwner.Sha256(latest), token);
            var valid = slot.Content;
            var observation = SearchPublicationField("_cuiPreviewLastValid").GetValue(page);
            const string broken = "<Cui><Page><Text text='unfinished' ></Page></Cui>";
            page.TrySetValue("DraftText", broken);
            await WaitForLivePreviewAsync(() => LivePreviewCoordinator(page).LastBuildResult is { Succeeded: false }, token);
            Assert.Same(valid, slot.Content);
            Assert.Same(observation, SearchPublicationField("_cuiPreviewLastValid").GetValue(page));
            Assert.True(page.TryGetValue("DraftText", out var retained)); Assert.Equal(broken, retained);
            Assert.True(page.TryGetValue("CuiDraftPreviewStatus", out var status));
            Assert.Contains("Last valid", Assert.IsType<string>(status));
            Assert.True(page.TryGetValue("Status", out var footer));
            Assert.Contains("could not be previewed", Assert.IsType<string>(footer));
            Assert.DoesNotContain("Preview updated", Assert.IsType<string>(footer));
            Assert.True(page.TryGetValue("CuiDraftPreviewBadge", out var badge)); Assert.Equal("Last valid", badge);
            Assert.True(page.TryGetValue("LayoutProblemsSelected", out var problems)); Assert.Equal(true, problems);
            Assert.True(page.TryGetValue("CuiDraftPreviewDiagnostics", out var diagnostics));
            Assert.Contains("Current draft", Assert.IsType<string>(diagnostics));
            var failed = LivePreviewCoordinator(page).LastBuildResult;
            await Task.Delay(450, token); Dispatcher.UIThread.RunJobs();
            Assert.Same(failed, LivePreviewCoordinator(page).LastBuildResult);
            Assert.Null(LivePreviewCoordinator(page).BuildingRevision);
            Assert.True(LivePreviewCoordinator(page).AutomaticRetryBlocked);
            Assert.Equal(reads, f.Tools.ReadCalls);
            Assert.Equal(0, f.Tools.ProcessCalls); Assert.Equal(0, f.Tools.WriteCalls);

            page.TrySetValue("DraftText", first);
            await WaitForLivePreviewAsync(() => PreviewHash(page) == DeveloperManualSourceEditOwner.Sha256(first), token);
            Assert.True(page.TryGetValue("CuiDraftPreviewStatus", out status));
            Assert.Contains("Showing Main.cui", Assert.IsType<string>(status));
            Assert.DoesNotContain("Last valid (stale)", Assert.IsType<string>(status));
            Assert.True(page.TryGetValue("CuiDraftPreviewBadge", out badge)); Assert.Equal("Current", badge);
            Assert.True(page.TryGetValue("Status", out footer)); Assert.Equal("Preview updated.", footer);
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [AvaloniaFact]
    public async Task Live_reload_pause_during_readiness_keeps_previous_scene_and_joins_the_actual_attempt()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Uses the established Linux Home/Files fixture.");
        var token = TestContext.Current.CancellationToken;
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture();
        var readiness = new PreviewComponentReadiness(); DeveloperProjectWorkbenchPage? page = null;
        try
        {
            const string first = "<Cui><Page><Text text='retained scene' /></Page></Cui>";
            f.Tools.TextValue = first;
            page = await SearchPublicationPage(f, reader.Owner, readiness); await page.ActivateAsync(token);
            page.TrySetValue("SourcePath", "Main.cui"); await page.DispatchAsync("dev.open-source", null, token);
            await page.DispatchAsync("dev.preview-cui-draft", null, token);
            var slot = Assert.IsType<ContentControl>(SearchPublicationField("_cuiPreviewSlot").GetValue(page));
            var valid = slot.Content;
            readiness.HoldNext = true;
            page.TrySetValue("DraftText", "<Cui><Page><Text text='held newer scene' /></Page></Cui>");
            await page.DispatchAsync("dev.live-reload-automatic", null, token);
            await WaitForLivePreviewAsync(() => readiness.Entered.Task.IsCompleted, token);
            await page.DispatchAsync("dev.live-reload-pause", null, token);
            Assert.False(page.IsActionAvailable("dev.preview-cui-draft"));
            readiness.Release.TrySetResult();
            await WaitForLivePreviewAsync(() => LivePreviewCoordinator(page).BuildingRevision is null, token);
            Assert.Same(valid, slot.Content);
            Assert.True(page.TryGetValue("CuiLiveReloadPaused", out var paused)); Assert.Equal(true, paused);
            var timer = Assert.IsType<DispatcherTimer>(SearchPublicationField("_cuiLiveReloadTimer").GetValue(page));
            Assert.False(timer.IsEnabled);
            Assert.Equal(0, f.Tools.ProcessCalls); Assert.Equal(0, f.Tools.WriteCalls);

            await page.DispatchAsync("dev.live-reload-automatic", null, token);
            await WaitForLivePreviewAsync(() => !ReferenceEquals(valid, slot.Content), token);
            Assert.NotSame(valid, slot.Content);
        }
        finally
        {
            readiness.Release.TrySetResult();
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [AvaloniaFact]
    public async Task Live_reload_deactivation_stops_queued_work_before_compilation()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Uses the established Linux Home/Files fixture.");
        var token = TestContext.Current.CancellationToken;
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture();
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            f.Tools.TextValue = "<Cui><Page><Text text='queued only' /></Page></Cui>";
            page = await SearchPublicationPage(f, reader.Owner, new PreviewComponentReadiness());
            await page.ActivateAsync(token); page.TrySetValue("SourcePath", "Main.cui");
            await page.DispatchAsync("dev.open-source", null, token);
            await page.DispatchAsync("dev.live-reload-automatic", null, token);
            page.Deactivate();
            await Task.Delay(450, token); Dispatcher.UIThread.RunJobs();
            var slot = Assert.IsType<ContentControl>(SearchPublicationField("_cuiPreviewSlot").GetValue(page));
            Assert.Null(slot.Content);
            Assert.Null(LivePreviewCoordinator(page).BuildingRevision);
            Assert.Null(LivePreviewCoordinator(page).LastBuildResult);
            Assert.False(Assert.IsType<DispatcherTimer>(SearchPublicationField("_cuiLiveReloadTimer").GetValue(page)).IsEnabled);
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [AvaloniaFact]
    public async Task Live_reload_reactivation_can_mount_unchanged_draft_in_the_new_preview_slot()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Uses the established Linux Home/Files fixture.");
        var token = TestContext.Current.CancellationToken;
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture();
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            const string source = "<Cui><Page><Text text='same draft after return' /></Page></Cui>";
            f.Tools.TextValue = source;
            page = await SearchPublicationPage(f, reader.Owner, new PreviewComponentReadiness());
            await page.ActivateAsync(token); page.TrySetValue("SourcePath", "Main.cui");
            await page.DispatchAsync("dev.open-source", null, token);
            await page.DispatchAsync("dev.preview-cui-draft", null, token);
            var first = Assert.IsType<ContentControl>(SearchPublicationField("_cuiPreviewSlot").GetValue(page));
            Assert.NotNull(first.Content);
            var attempt = LivePreviewCoordinator(page).LastRunningRevision;
            page.Deactivate(); await page.ActivateAsync(token);
            var replacement = Assert.IsType<ContentControl>(SearchPublicationField("_cuiPreviewSlot").GetValue(page));
            Assert.NotSame(first, replacement);
            await page.DispatchAsync("dev.preview-cui-draft", null, token);
            Assert.IsType<CuiSceneHost>(replacement.Content);
            Assert.True(LivePreviewCoordinator(page).LastRunningRevision > attempt);
            Assert.Equal(DeveloperManualSourceEditOwner.Sha256(source), PreviewHash(page));
            Assert.Equal(0, f.Tools.ProcessCalls); Assert.Equal(0, f.Tools.WriteCalls);
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    private static string? PreviewHash(DeveloperProjectWorkbenchPage page) =>
        (SearchPublicationField("_cuiPreviewLastValid").GetValue(page) as DeveloperCuiDraftPreview)?.SourceSha256;
    private static DeveloperLiveReloadCoordinator LivePreviewCoordinator(DeveloperProjectWorkbenchPage page) =>
        Assert.IsType<DeveloperLiveReloadCoordinator>(SearchPublicationField("_cuiLiveReload").GetValue(page));
    private static async Task WaitForLivePreviewAsync(Func<bool> predicate, CancellationToken token)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (!predicate() && DateTimeOffset.UtcNow < deadline)
        { await Task.Delay(20, token); Dispatcher.UIThread.RunJobs(); }
        Assert.True(predicate(), "The actual compiled preview did not settle before the test deadline.");
    }
}
