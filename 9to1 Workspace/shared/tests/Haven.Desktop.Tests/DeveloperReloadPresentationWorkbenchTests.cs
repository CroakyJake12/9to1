using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Development;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

/// <summary>The on-screen Live Reload presentation with no host wiring reads only the real
/// compiled draft preview; a wired actual outcome replaces it verbatim. Nothing here reads a
/// log, shell or network, and no line is ever synthesised.</summary>
public sealed partial class DeveloperTaskWorkspaceServiceTests
{
    [AvaloniaFact]
    public async Task Live_reload_presentation_names_saved_watching_a_stalled_exact_line_and_paused()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Uses the established Linux Home/Files fixture.");
        var token = TestContext.Current.CancellationToken;
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture();
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            const string first = "<Cui><Page><Text text='first presentation draft' /></Page></Cui>";
            f.Tools.TextValue = first;
            page = await SearchPublicationPage(f, reader.Owner, new PreviewComponentReadiness());
            await page.ActivateAsync(token);
            page.TrySetValue("SourcePath", "Main.cui"); await page.DispatchAsync("dev.open-source", null, token);
            await page.DispatchAsync("dev.preview-cui-draft", null, token);

            Assert.True(page.TryGetValue("CuiReloadPresentation", out var saved));
            Assert.Equal("STATIC DRAFT · Saved · Main.cui · the compiled draft preview matches the saved source. " +
                "The actual debug application is not connected.", saved);

            await page.DispatchAsync("dev.live-reload-automatic", null, token);
            const string edited = "<Cui><Page><Text text='unsaved current draft' /></Page></Cui>";
            page.TrySetValue("DraftText", edited);
            await WaitForLivePreviewAsync(() => PreviewHash(page) == DeveloperManualSourceEditOwner.Sha256(edited), token);
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var watching));
            Assert.Equal("STATIC DRAFT · Watching · Main.cui · the compiled draft preview is the current unsaved draft. " +
                "The actual debug application is not connected.", watching);

            // A genuine multi-line markup failure: the presentation must print the parser's own
            // line and column, never a synthetic 1:1.
            const string broken = "<Cui>\n  <Page>\n    <Text text='unfinished' >\n  </Page>\n</Cui>";
            page.TrySetValue("DraftText", broken);
            await WaitForLivePreviewAsync(() => LivePreviewCoordinator(page).LastBuildResult is { Succeeded: false }, token);
            await Task.Delay(250, token); Dispatcher.UIThread.RunJobs();
            Assert.True(LivePreviewCoordinator(page).AutomaticRetryBlocked);
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var stalled));
            var text = Assert.IsType<string>(stalled);
            Assert.StartsWith("STATIC DRAFT · ERROR — Live Reload Stalled · Main.cui:", text);
            Assert.Matches(@"^STATIC DRAFT · ERROR — Live Reload Stalled · Main\.cui:([2-9]|[1-9]\d+):[1-9]\d* · DEVCP002 · .*" +
                @"The actual debug application is not connected\.$", text);
            Assert.DoesNotContain(":1:1 ·", text);
            Assert.Equal(0, f.Tools.WriteCalls); Assert.Equal(0, f.Tools.ProcessCalls);

            await page.DispatchAsync("dev.live-reload-pause", null, token);
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var paused));
            Assert.Equal("STATIC DRAFT · Paused · Main.cui · the draft and the last valid preview are retained. " +
                "The actual debug application is not connected.", paused);
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [AvaloniaFact]
    public async Task Wired_actual_outcome_replaces_the_derived_state_and_never_shows_a_position_it_was_not_given()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Uses the established Linux Home/Files fixture.");
        var token = TestContext.Current.CancellationToken;
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture();
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            const string source = "<Cui><Page><Text text='wired presentation draft' /></Page></Cui>";
            f.Tools.TextValue = source;
            page = await SearchPublicationPage(f, reader.Owner, new PreviewComponentReadiness());
            await page.ActivateAsync(token);
            page.TrySetValue("SourcePath", "Main.cui"); await page.DispatchAsync("dev.open-source", null, token);
            await page.DispatchAsync("dev.preview-cui-draft", null, token);

            page.ReloadOutcomeSource = () => new(DeveloperReloadState.Retained,
                "9to1 Workspace/Dev/UI/DeveloperLanding.cui", 58, 14,
                "the current draft is not previewed; the last valid preview is retained.");
            page.RefreshReloadPresentation();
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var reported));
            Assert.Equal("Retained · 9to1 Workspace/Dev/UI/DeveloperLanding.cui:58:14 · " +
                "the current draft is not previewed; the last valid preview is retained.", reported);

            page.ReloadOutcomeSource = () => new(DeveloperReloadState.Stalled,
                "Main.cui", 58, 0, "Cannot reload this revision.", "LR010");
            page.RefreshReloadPresentation();
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var lineOnly));
            Assert.Equal("ERROR — Live Reload Stalled · Main.cui:58 · LR010 · Cannot reload this revision.", lineOnly);

            // A host that has no position yet must not cause a fabricated :0:0.
            page.ReloadOutcomeSource = () => new(DeveloperReloadState.Saved, "Main.cui", 0, 0,
                "the running debug page applied this revision.");
            page.RefreshReloadPresentation();
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var saved));
            Assert.Equal("Saved · Main.cui · the running debug page applied this revision.", saved);

            // A genuine operational stall without a compiler position is preserved, named as an
            // error, and says Unknown location rather than hiding the outcome or inventing one.
            page.ReloadOutcomeSource = () => new(DeveloperReloadState.Stalled,
                "9to1 Workspace/Dev/UI/DeveloperLanding.cui", 0, 0,
                "Cannot read the saved source because the file is no longer available.", "LR010");
            page.RefreshReloadPresentation();
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var unresolved));
            Assert.Equal("ERROR — Live Reload Stalled · Unknown location · LR010 · " +
                "Cannot read the saved source because the file is no longer available.", unresolved);

            // With no wired outcome the presentation returns to the page-owned evidence and is
            // labelled STATIC DRAFT instead of pretending the debug application is connected.
            page.ReloadOutcomeSource = null;
            page.RefreshReloadPresentation();
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var derived));
            Assert.Equal("STATIC DRAFT · Saved · Main.cui · the compiled draft preview matches the saved source. " +
                "The actual debug application is not connected.", derived);
            Assert.Equal(0, f.Tools.WriteCalls); Assert.Equal(0, f.Tools.ProcessCalls);
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [AvaloniaFact]
    public async Task Static_reload_details_do_not_transfer_another_file_s_retained_scene_or_diagnostic()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Uses the established Linux Home/Files fixture.");
        var token = TestContext.Current.CancellationToken;
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture(true);
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            var project = Assert.IsType<DeveloperResolvedProject>(reader.Saved);
            const string body = "<Cui><Page><Text text='saved draft' /></Page></Cui>";
            await File.WriteAllTextAsync(Path.Combine(project.Root.Location, "Main.cui"), body, token);
            await File.WriteAllTextAsync(Path.Combine(project.Root.Location, "Other.cui"), body, token);
            var workbench = await ManualFileNavigationPage(f, reader, componentReadiness: new PreviewComponentReadiness());
            page = workbench;
            await workbench.ActivateAsync(token);
            await Open("Main.cui");
            await page.DispatchAsync("dev.preview-cui-draft", null, token);
            Assert.True(page.TrySetValue("DraftText", "<Cui>\n<Page><Text text='broken'></Page></Cui>"));
            await page.DispatchAsync("dev.preview-cui-draft", null, token);
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var broken));
            Assert.Contains("DEVCP002", Assert.IsType<string>(broken));

            await Open("Other.cui");
            Assert.True(page.TryGetValue("CuiReloadPresentation", out var next));
            var presentation = Assert.IsType<string>(next);
            Assert.Contains("Other.cui", presentation);
            Assert.DoesNotContain("Main.cui", presentation);
            Assert.DoesNotContain("DEVCP002", presentation);
            Assert.DoesNotContain("Retained", presentation);
            await page.DispatchAsync("dev.preview-cui-draft", null, token);
            Assert.True(page.TryGetValue("CuiReloadPresentation", out next));
            Assert.Contains("STATIC DRAFT · Saved · Other.cui", Assert.IsType<string>(next));

            async Task Open(string source)
            {
                Assert.True(workbench.TrySetValue("SourcePath", source));
                var opened = workbench.DispatchAsync("dev.open-source", null, token).AsTask();
                await reader.AcceptRead(opened);
                await opened;
            }
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [Fact]
    public void Reported_outcome_refuses_an_inconsistent_or_unbounded_source_position()
    {
        var captured = new DeveloperReloadOutcome(DeveloperReloadState.Retained,
            "9to1 Workspace/Dev/UI/DeveloperLanding.cui", 58, 14, "detail").Capture();
        Assert.Equal("9to1 Workspace/Dev/UI/DeveloperLanding.cui", captured.SourcePath);
        Assert.Equal(58, captured.SourceLine); Assert.Equal(14, captured.SourceColumn);
        // A line without its exact path, a column without its line, a negative position and an
        // undefined state all fail closed instead of reaching the screen.
        Assert.Throws<InvalidDataException>(() =>
            new DeveloperReloadOutcome(DeveloperReloadState.Stalled, "", 12, 4, "detail").Capture());
        Assert.Throws<InvalidDataException>(() =>
            new DeveloperReloadOutcome(DeveloperReloadState.Stalled, "Main.cui", 0, 4, "detail").Capture());
        Assert.Throws<InvalidDataException>(() =>
            new DeveloperReloadOutcome(DeveloperReloadState.Stalled, "Main.cui", -1, 0, "detail").Capture());
        Assert.Throws<InvalidDataException>(() =>
            new DeveloperReloadOutcome((DeveloperReloadState)99, "Main.cui", 0, 0, "detail").Capture());
        Assert.Throws<InvalidDataException>(() =>
            new DeveloperReloadOutcome(DeveloperReloadState.Saved, "Main.cui", 0, 0,
                new string('x', DeveloperReloadOutcome.MaximumDetailCharacters + 1)).Capture());
        // A stable producer diagnostic id is preserved; a malformed or unbounded one fails closed.
        Assert.Equal("DEVCP002",
            new DeveloperReloadOutcome(DeveloperReloadState.Stalled, "Main.cui", 0, 0, "detail", " DEVCP002 ")
                .Capture().DiagnosticId);
        Assert.Throws<InvalidDataException>(() =>
            new DeveloperReloadOutcome(DeveloperReloadState.Stalled, "Main.cui", 0, 0, "detail", "DEV CP002").Capture());
        Assert.Throws<InvalidDataException>(() =>
            new DeveloperReloadOutcome(DeveloperReloadState.Stalled, "Main.cui", 0, 0, "detail",
                new string('X', DeveloperReloadOutcome.MaximumDiagnosticIdCharacters + 1)).Capture());
        // No position is allowed for a producer that genuinely has none.
        var noPosition = new DeveloperReloadOutcome(DeveloperReloadState.Saved, "Main.cui", 0, 0, null).Capture();
        Assert.Equal("", noPosition.Detail);
        Assert.Null(noPosition.DiagnosticId);
    }
}
