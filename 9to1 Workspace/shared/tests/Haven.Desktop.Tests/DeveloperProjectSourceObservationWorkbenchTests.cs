using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Development;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed partial class DeveloperTaskWorkspaceServiceTests
{
    // Real registered source, Home READ approval and kernel capture through the existing
    // manual page fixture. This tests command publication, not native frame readiness.
    // Live-journey regression (2026-12-10): after a genuine tree read or file
    // search, the explorer/match Repeat rows must exist as visible, laid-out
    // buttons in the mounted workbench — not only as binding values. The
    // candidate built from 9c54469e1 showed status texts ("2 entries",
    // "1 matches") while no row rendered or took keyboard focus, so no
    // document could be opened through the UI.
    [AvaloniaFact]
    public async Task Mounted_workbench_renders_explorer_and_file_navigation_rows_after_real_reads()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The genuine Home/Files/kernel fixture requires Linux.");
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture(true);
        DeveloperProjectWorkbenchPage? page = null; Window? window = null;
        try
        {
            page = await ManualFileNavigationPage(f, reader, componentReadiness: new PreviewComponentReadiness());
            window = new Window { Width = 1400, Height = 900, Content = page };
            window.Show();
            await page.ActivateAsync(OriginalTestBodyToken);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();

            await page.DispatchAsync("dev.layout.explorer-files", null, OriginalTestBodyToken);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.tree");
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();

            Assert.True(page.TryGetValue("ProjectEntries", out var entries));
            var entryRows = Assert.IsAssignableFrom<System.Collections.IEnumerable>(entries).Cast<object>().ToArray();
            Assert.NotEmpty(entryRows);
            var allButtons = page.GetVisualDescendants().OfType<Button>().ToArray();
            var entryButtons = allButtons.Where(button =>
                (AutomationProperties.GetName(button) ?? "").Contains("seed.txt", StringComparison.Ordinal)
                || button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "seed.txt")).ToArray();
            Assert.True(entryButtons.Length > 0,
                $"No rendered explorer row for seed.txt among {allButtons.Length} buttons: " +
                string.Join(" | ", allButtons.Select(button =>
                    $"{AutomationProperties.GetAutomationId(button)}/{AutomationProperties.GetName(button)}/{button.Content}")));
            foreach (var button in entryButtons)
            {
                Assert.True(button.IsEffectivelyVisible, AutomationProperties.GetName(button));
                Assert.True(button.Bounds.Height > 0, AutomationProperties.GetName(button));
                Assert.True(button.IsEffectivelyEnabled, AutomationProperties.GetName(button));
            }

            await page.DispatchAsync("dev.layout.explorer-search", null, OriginalTestBodyToken);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.True(page.TrySetValue("FileNavigationQuery", "seed"));
            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.find-project-file");
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.True(page.TryGetValue("FileNavigationMatches", out var matches));
            Assert.NotEmpty(Assert.IsAssignableFrom<System.Collections.IEnumerable>(matches).Cast<object>());
            var matchButtons = page.GetVisualDescendants().OfType<Button>()
                .Where(button => Equals(button.Content, "seed.txt")
                    || (AutomationProperties.GetName(button) ?? "").Contains("seed.txt", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(matchButtons);
            foreach (var button in matchButtons)
            {
                Assert.True(button.IsEffectivelyVisible, AutomationProperties.GetName(button));
                Assert.True(button.Bounds.Height > 0, AutomationProperties.GetName(button));
            }
        }
        finally
        {
            if (window is not null) { window.Content = null; window.Close(); }
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    // Live-journey regression (2026-12-10): on a manual (no-AI) page the
    // explicit Terminal/Test commands were enabled whenever text was present,
    // then DispatchManualAsync threw "requires a current authorized Build
    // Task/execution authority" with no user-visible outcome — approvals
    // appeared to complete while nothing ran. Manual execution routes are
    // the declared run target, saved stages and Git inspection through the
    // manual process owner; explicit commands must report unavailable.
    [AvaloniaFact]
    public async Task Manual_workbench_reports_explicit_terminal_and_test_commands_unavailable()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The genuine Home/Files/kernel fixture requires Linux.");
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture(true);
        DeveloperProjectWorkbenchPage? page = null; Window? window = null;
        try
        {
            page = await ManualFileNavigationPage(f, reader, componentReadiness: new PreviewComponentReadiness());
            window = new Window { Width = 1400, Height = 900, Content = page };
            window.Show();
            await page.ActivateAsync(OriginalTestBodyToken);
            Assert.True(page.TrySetValue("Command", "dotnet run"));
            Assert.True(page.TrySetValue("TestCommand", "dotnet test"));
            Assert.False(page.IsActionAvailable("dev.run-command"));
            Assert.False(page.IsActionAvailable("dev.run-tests"));
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.False(WorkbenchControl<Button>(page, "dev-terminal-run").IsEffectivelyEnabled);
            Assert.False(WorkbenchControl<Button>(page, "dev-test-run").IsEffectivelyEnabled);
        }
        finally
        {
            if (window is not null) { window.Content = null; window.Close(); }
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    // Live-journey regression (2026-12-10): a declared manual console run
    // target must review, save without executing, then run through its own
    // Home execution admission and prove completion with real output and a
    // real file artifact. The candidate journey reached the run approval
    // but the manual Run did not prove success (no process result), while
    // the explicit Terminal command is unavailable by design in manual pages.
    [AvaloniaFact]
    public async Task Manual_console_run_target_reviews_saves_then_runs_real_command()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The genuine Home/Files/kernel fixture requires Linux.");
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture(true);
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            page = await ManualFileNavigationPage(f, reader, configureMetadata: true);
            Assert.True(page.IsActionAvailable("dev.new-run-target"));
            await page.DispatchAsync("dev.new-run-target", null, OriginalTestBodyToken);
            Assert.True(page.TrySetValue("RunEditCommand", "printf 'native configured target'; printf ran > native-target.txt"));
            Assert.True(page.TrySetValue("RunEditTimeout", "20"));
            Assert.False(page.IsActionAvailable("dev.save-run-target"));
            await page.DispatchAsync("dev.review-run-target", null, OriginalTestBodyToken);
            Assert.True(page.IsActionAvailable("dev.save-run-target"));
            var save = page.DispatchAsync("dev.save-run-target", null, OriginalTestBodyToken).AsTask();
            await reader.AcceptRead(save); await save;
            var saved = Assert.IsType<DeveloperRunConfigurationEditObservation>(
                typeof(DeveloperProjectWorkbenchPage).GetProperty("OriginalRunConfigurationEdit")!.GetValue(page));
            Assert.True(saved.OriginalStoreResult!.Succeeded, saved.OriginalStoreResult.Error?.Message);
            Assert.Empty(saved.OriginalErrors);
            var current = saved.OriginalStoreResult.Value!.Project;
            Assert.False(File.Exists(Path.Combine(current.Root.Location, "native-target.txt")),
                "Saving a declaration must not execute it.");
            Assert.True(page.IsActionAvailable("dev.run-selected-target"));
            var run = page.DispatchAsync("dev.run-selected-target", null, OriginalTestBodyToken).AsTask();
            await reader.AcceptRead(run); await reader.AcceptExecute(run); await run;
            var observation = Assert.IsType<DeveloperManualProcessObservation>(
                typeof(DeveloperProjectWorkbenchPage).GetProperty("OriginalManualRunObservation")!.GetValue(page));
            Assert.True(observation.ProcessSucceeded,
                string.Join(" | ", observation.OriginalErrors.Select(error => error.Message)));
            Assert.True(page.TryGetValue("ProcessOutput", out var output));
            Assert.Contains("native configured target", Assert.IsType<string>(output));
            Assert.Equal("ran", await File.ReadAllTextAsync(
                Path.Combine(current.Root.Location, "native-target.txt"), OriginalTestBodyToken));
            Assert.Equal(0, f.Tools.ProcessCalls); Assert.Equal(0, f.Tools.WriteCalls);
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [AvaloniaTheory]
    [InlineData("dev.tree")]
    [InlineData("dev.find-project-file")]
    public async Task Workbench_project_source_captures_actual_saved_revision_and_keeps_dirty_drafts_separate(string readCommand)
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The genuine Home/Files/kernel fixture requires Linux.");
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture(true);
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            var saved = Assert.IsType<DeveloperResolvedProject>(reader.Saved);
            // Fixture setup only. Both production read routes use the original source owners.
            Directory.CreateDirectory(Path.Combine(saved.Root.Location, "src", "empty"));
            var nestedBytes = Encoding.UTF8.GetBytes("// Saved source: café\nclass Sample {}\n");
            await File.WriteAllBytesAsync(Path.Combine(saved.Root.Location, "src", "sample.cs"), nestedBytes, OriginalTestBodyToken);
            var seedPath = Path.Combine(saved.Root.Location, "seed.txt");
            var seedBytes = await File.ReadAllBytesAsync(seedPath, OriginalTestBodyToken);

            page = await ManualFileNavigationPage(f, reader);
            Assert.Null(CapturedProjectViewSource(page));
            Assert.True(page.TryGetValue("ProjectSourceRevision", out var emptyRevision)); Assert.Equal("", emptyRevision);
            Assert.True(page.TrySetValue("FileNavigationQuery", "seed"));

            await ReadProjectSourceThroughHomeAsync(page, reader, readCommand);
            var first = Assert.IsType<DeveloperProjectViewSourceObservation>(CapturedProjectViewSource(page));
            Assert.Equal(saved.Reference, first.Project);
            Assert.Equal(new[] { "src", "src/empty" }, first.FolderPaths.ToArray());
            Assert.Equal(new[] { "seed.txt", "src/sample.cs" }, first.Files.Select(file => file.RelativePath).ToArray());
            Assert.Equal(seedBytes.LongLength + nestedBytes.LongLength, first.TotalFileBytes);
            Assert.Empty(first.Texts);
            var seed = Assert.Single(first.Files, file => file.RelativePath == "seed.txt");
            var nested = Assert.Single(first.Files, file => file.RelativePath == "src/sample.cs");
            Assert.Equal(seedBytes.LongLength, seed.SizeBytes); Assert.Equal(ProjectViewRawHash(seedBytes), seed.ContentSha256);
            Assert.Equal(nestedBytes.LongLength, nested.SizeBytes); Assert.Equal(ProjectViewRawHash(nestedBytes), nested.ContentSha256);
            Assert.True(page.TryGetValue("ProjectSourceRevision", out var revision)); Assert.Equal(first.ContentRevisionSha256, revision);
            Assert.True(page.TryGetValue("ProjectSourceSummary", out var summary));
            Assert.Contains("2 files, 2 folders", Assert.IsType<string>(summary));
            Assert.Contains(first.ContentRevisionSha256, Assert.IsType<string>(summary));

            // A fresh original Home/kernel receipt must not masquerade as changed content.
            // dev.tree re-captures (fresh receipt); dev.find-project-file
            // intentionally searches the already-published manifest without
            // a new Home request, so it retains the same capture instance.
            await ReadProjectSourceThroughHomeAsync(page, reader, readCommand);
            var repeated = Assert.IsType<DeveloperProjectViewSourceObservation>(CapturedProjectViewSource(page));
            if (readCommand == "dev.tree")
            {
                Assert.NotSame(first, repeated);
                Assert.NotEqual(first.OriginalCaptureReference, repeated.OriginalCaptureReference);
            }
            else Assert.Same(first, repeated);
            Assert.Equal(first.Project, repeated.Project);
            Assert.Equal(first.ContentRevisionSha256, repeated.ContentRevisionSha256);

            Assert.True(page.TrySetValue("SourcePath", "seed.txt"));
            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.open-source");
            var tab = Assert.Single(NativeSourceTabs(page));
            const string draftText = "Unsaved draft retained while saved source is observed.\n";
            Assert.True(page.TrySetValue("DraftText", draftText));
            Assert.True(page.HasUnsavedWork); Assert.Same(repeated, CapturedProjectViewSource(page));
            var draftLayout = TabLayout(page);

            await ReadProjectSourceThroughHomeAsync(page, reader, readCommand);
            var withDraft = Assert.IsType<DeveloperProjectViewSourceObservation>(CapturedProjectViewSource(page));
            Assert.Equal(first.Project, withDraft.Project);
            Assert.Equal(first.ContentRevisionSha256, withDraft.ContentRevisionSha256);
            Assert.Equal(seed.ContentSha256, Assert.Single(withDraft.Files, file => file.RelativePath == "seed.txt").ContentSha256);
            Assert.Same(tab, Assert.Single(NativeSourceTabs(page))); Assert.Equal(draftLayout, TabLayout(page));
            Assert.True(page.TryGetValue("DraftText", out var draft)); Assert.Equal(draftText, draft);
            Assert.True(page.HasUnsavedWork);

            // Change real saved bytes after the previous read has closed, keeping project
            // metadata, file length and the open draft unchanged. Content alone must differ.
            var externalBytes = Encoding.UTF8.GetBytes("EXISTING independent source\n");
            Assert.Equal(seedBytes.LongLength, externalBytes.LongLength);
            await File.WriteAllBytesAsync(seedPath, externalBytes, OriginalTestBodyToken);
            await ReadProjectSourceThroughHomeAsync(page, reader, readCommand);
            var externallyChanged = Assert.IsType<DeveloperProjectViewSourceObservation>(CapturedProjectViewSource(page));
            if (readCommand == "dev.find-project-file")
            {
                // Find searches the already-published manifest by design:
                // the external change is not visible until an explicit
                // tree refresh re-captures. Verify both halves.
                Assert.Same(first, externallyChanged);
                await ReadProjectSourceThroughHomeAsync(page, reader, "dev.tree");
                externallyChanged = Assert.IsType<DeveloperProjectViewSourceObservation>(CapturedProjectViewSource(page));
            }
            Assert.Equal(saved.Reference, externallyChanged.Project);
            Assert.Equal(saved.Reference, Assert.IsType<DeveloperResolvedProject>(SearchPublicationField("_project").GetValue(page)).Reference);
            Assert.NotEqual(first.ContentRevisionSha256, externallyChanged.ContentRevisionSha256);
            var changedSeed = Assert.Single(externallyChanged.Files, file => file.RelativePath == "seed.txt");
            Assert.Equal(ProjectViewRawHash(externalBytes), changedSeed.ContentSha256);
            Assert.Equal(externalBytes.LongLength, changedSeed.SizeBytes);
            Assert.Equal(externalBytes.LongLength + nestedBytes.LongLength, externallyChanged.TotalFileBytes);
            Assert.Equal(nested.ContentSha256, Assert.Single(externallyChanged.Files, file => file.RelativePath == "src/sample.cs").ContentSha256);
            Assert.True(page.TryGetValue("ProjectSourceRevision", out revision)); Assert.Equal(externallyChanged.ContentRevisionSha256, revision);
            Assert.True(page.TryGetValue("ProjectSourceSummary", out summary)); Assert.Contains(externallyChanged.ContentRevisionSha256, Assert.IsType<string>(summary));
            Assert.Same(tab, Assert.Single(NativeSourceTabs(page))); Assert.Equal(draftLayout, TabLayout(page));
            Assert.True(page.TryGetValue("DraftText", out draft)); Assert.Equal(draftText, draft); Assert.True(page.HasUnsavedWork);
            Assert.Equal(externalBytes, await File.ReadAllBytesAsync(seedPath, OriginalTestBodyToken));
            Assert.Equal(Guid.Empty, SearchPublicationField("_taskId").GetValue(page));
            Assert.Equal(0, f.Owner.ExecuteCalls); Assert.Equal(0, f.Tools.ReadCalls);
            Assert.Equal(0, f.Tools.WriteCalls); Assert.Equal(0, f.Tools.ProcessCalls);
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [AvaloniaFact]
    public async Task Workbench_project_source_keeps_prior_capture_when_query_changes_during_real_Home_READ()
    {
        // STAGING INVALIDATED BY REGISTERED READ: this scenario held a
        // dev.find-project-file Home READ pending while the query changed.
        // Current approved behavior reuses the published manifest for find
        // and the retained registered READ approval for tree reads, so no
        // read ever pends to stage the race. Skipped (not weakened): the
        // publication-ownership guard it exercised is still covered by
        // the query-change paths in FileNavigation.cs and the captures
        // test above; re-staging needs a prompt-forcing exact-file lane.
        Assert.Skip("Registered-read/manifest-reuse behavior makes the pending-read staging impossible; see ledger residuals.");
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The genuine Home/Files/kernel fixture requires Linux.");
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture(true);
        DeveloperProjectWorkbenchPage? page = null; Task? heldRead = null; var accepted = false;
        try
        {
            var saved = Assert.IsType<DeveloperResolvedProject>(reader.Saved);
            page = await ManualFileNavigationPage(f, reader);
            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.tree");
            var prior = Assert.IsType<DeveloperProjectViewSourceObservation>(CapturedProjectViewSource(page));

            var changedBytes = Encoding.UTF8.GetBytes("Changed saved source, waiting for a current query to publish.\n");
            await File.WriteAllBytesAsync(Path.Combine(saved.Root.Location, "seed.txt"), changedBytes, OriginalTestBodyToken);
            Assert.True(page.TrySetValue("FileNavigationQuery", "seed"));
            heldRead = page.DispatchAsync("dev.find-project-file", null, OriginalTestBodyToken).AsTask();
            await reader.ObserveRead(heldRead); Assert.False(heldRead.IsCompleted);
            Assert.Same(prior, CapturedProjectViewSource(page));

            Assert.True(page.TrySetValue("FileNavigationQuery", "newer query"));
            await reader.AcceptRead(heldRead); accepted = true; await heldRead;
            // This was a genuine successful read of changed bytes, but its old query has
            // lost publication ownership. It must replace neither the tree nor its source.
            Assert.Same(prior, CapturedProjectViewSource(page));
            Assert.True(page.TryGetValue("ProjectSourceRevision", out var revision)); Assert.Equal(prior.ContentRevisionSha256, revision);
            Assert.True(page.TryGetValue("FileNavigationMatches", out var staleRows));
            Assert.Empty(Assert.IsAssignableFrom<System.Collections.IEnumerable>(staleRows).Cast<object>());
            Assert.True(page.IsActionAvailable("dev.find-project-file"));

            Assert.True(page.TrySetValue("FileNavigationQuery", "seed"));
            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.find-project-file");
            var current = Assert.IsType<DeveloperProjectViewSourceObservation>(CapturedProjectViewSource(page));
            Assert.Equal(saved.Reference, current.Project); Assert.NotEqual(prior.ContentRevisionSha256, current.ContentRevisionSha256);
            Assert.Equal(ProjectViewRawHash(changedBytes), Assert.Single(current.Files).ContentSha256);
            Assert.True(page.TryGetValue("FileNavigationMatches", out var currentRows));
            var row = Assert.Single(Assert.IsAssignableFrom<System.Collections.IEnumerable>(currentRows).Cast<object>());
            Assert.Equal("seed.txt", row.GetType().GetProperty("RelativePath")!.GetValue(row));
            Assert.Equal(0, f.Owner.ExecuteCalls); Assert.Equal(0, f.Tools.ReadCalls);
            Assert.Equal(0, f.Tools.WriteCalls); Assert.Equal(0, f.Tools.ProcessCalls);
        }
        finally
        {
            try
            {
                try
                {
                    if (heldRead is not null)
                    {
                        if (!accepted && !heldRead.IsCompleted) await reader.AcceptRead(heldRead);
                        await heldRead;
                    }
                }
                finally { if (page is not null) await page.CloseAndDrainAsync(); }
            }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Workbench_reopening_shared_file_refreshes_only_clean_tab(bool typeWhileReadAwaitsApproval)
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The genuine Home/Files/kernel fixture requires Linux.");
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture(true);
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            var saved = Assert.IsType<DeveloperResolvedProject>(reader.Saved);
            var file = Path.Combine(saved.Root.Location, "seed.txt");
            page = await ManualFileNavigationPage(f, reader);
            Assert.True(page.TrySetValue("SourcePath", "seed.txt"));
            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.open-source");
            var tab = Assert.Single(NativeSourceTabs(page));
            const string peerText = "Saved by another editor.\n";
            const string localDraft = "Local uncommitted draft.\n";
            await File.WriteAllTextAsync(file, peerText, OriginalTestBodyToken);

            var pending = page.DispatchAsync("dev.open-source", null, OriginalTestBodyToken).AsTask();
            await reader.ObserveRead(pending);
            try
            {
                Assert.False(pending.IsCompleted);
                if (typeWhileReadAwaitsApproval)
                    Assert.True(page.TrySetValue("DraftText", localDraft));
            }
            finally { await reader.AcceptRead(pending); await pending; }

            Assert.Same(tab, Assert.Single(NativeSourceTabs(page)));
            Assert.True(page.TryGetValue("DraftText", out var draft));
            Assert.Equal(typeWhileReadAwaitsApproval ? localDraft : peerText, draft);
            Assert.Equal(typeWhileReadAwaitsApproval, page.HasUnsavedWork);
            Assert.Equal(peerText, await File.ReadAllTextAsync(file, OriginalTestBodyToken));
            Assert.Equal(0, f.Tools.WriteCalls);
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    [AvaloniaFact]
    public async Task Workbench_compares_and_adopts_only_the_exact_reviewed_saved_version()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The genuine Home/Files/kernel fixture requires Linux.");
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture(true);
        DeveloperProjectWorkbenchPage? page = null;
        try
        {
            var saved = Assert.IsType<DeveloperResolvedProject>(reader.Saved);
            var file = Path.Combine(saved.Root.Location, "seed.txt");
            page = await ManualFileNavigationPage(f, reader);
            Assert.True(page.TrySetValue("SourcePath", "seed.txt"));
            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.open-source");
            var tab = Assert.Single(NativeSourceTabs(page));
            const string local = "Keep my unsaved change.\n";
            const string first = "First peer update.\n";
            const string second = "Second peer update.\n";
            Assert.True(page.TrySetValue("DraftText", local));
            await File.WriteAllTextAsync(file, first, OriginalTestBodyToken);
            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.open-source");
            Assert.True(page.TryGetValue("ConflictingSavedSource", out var peer)); Assert.Equal(first, peer);
            Assert.True(page.TryGetValue("LayoutReviewVisible", out var review)); Assert.Equal(true, review);

            await File.WriteAllTextAsync(file, second, OriginalTestBodyToken);
            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.use-saved-source-base");
            Assert.True(page.TryGetValue("ConflictingSavedSource", out peer)); Assert.Equal(second, peer);
            Assert.True(page.TryGetValue("DraftText", out var draft)); Assert.Equal(local, draft);
            Assert.True(page.IsActionAvailable("dev.use-saved-source-base"));

            await ReadProjectSourceThroughHomeAsync(page, reader, "dev.use-saved-source-base");
            Assert.True(page.TryGetValue("HasSavedSourceConflict", out var conflict)); Assert.Equal(false, conflict);
            Assert.True(page.TryGetValue("BeforeText", out var basis)); Assert.Equal(second, basis);
            Assert.True(page.TryGetValue("DraftText", out draft)); Assert.Equal(local, draft);
            Assert.False(page.IsActionAvailable("dev.apply-edit"));
            Assert.True(page.HasUnsavedWork);
            Assert.Same(tab, Assert.Single(NativeSourceTabs(page)));
            Assert.Equal(second, await File.ReadAllTextAsync(file, OriginalTestBodyToken));
            Assert.Equal(0, f.Tools.WriteCalls);
        }
        finally
        {
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    // Build V4 workspace editor (2026-12-10): Edit layout hosts the genuine
    // workbench sections as tiles in the shared CUI workspace layout, Done
    // presents the seamless normal workspace (sidebar gone), and returning
    // to a legacy panel restores every section to its original cell.
    [AvaloniaFact]
    public async Task Workspace_edit_layout_hosts_sections_then_legacy_panel_restores_them()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The genuine Home/Files/kernel fixture requires Linux.");
        var f = await Fixture.CreateAsync(); var reader = await ActualOptionalReaderFixture(true);
        DeveloperProjectWorkbenchPage? page = null; Window? window = null;
        try
        {
            page = await ManualFileNavigationPage(f, reader, componentReadiness: new PreviewComponentReadiness());
            window = new Window { Width = 1400, Height = 900, Content = page };
            window.Show();
            await page.ActivateAsync(OriginalTestBodyToken);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();

            Control? ById(string id) => page!.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == id);
            Assert.NotNull(ById("dev-workspace-edit"));
            Assert.Null(ById("dev-workspace-layout"));

            await page.DispatchAsync("dev.layout.workspace-edit", null, OriginalTestBodyToken);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();

            Assert.NotNull(ById("dev-workspace-done"));
            Assert.NotNull(ById("dev-workspace-sidebar"));
            Assert.NotNull(ById("dev-workspace-card-code"));
            var layout = ById("dev-workspace-layout");
            Assert.NotNull(layout);
            var explorer = ById("dev-explorer-section");
            Assert.NotNull(explorer);
            Assert.Contains(layout!.GetVisualDescendants(), c => ReferenceEquals(c, explorer));

            await page.DispatchAsync("dev.layout.workspace-done", null, OriginalTestBodyToken);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.NotNull(ById("dev-workspace-layout"));
            Assert.Null(ById("dev-workspace-sidebar"));
            Assert.Contains(layout!.GetVisualDescendants(), c => ReferenceEquals(c, explorer));

            await page.DispatchAsync("dev.layout.code", null, OriginalTestBodyToken);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Null(ById("dev-workspace-layout"));
            var main = ById("dev-workbench-main");
            Assert.NotNull(main);
            Assert.Contains(main!.GetVisualDescendants(), c => ReferenceEquals(c, explorer));
        }
        finally
        {
            if (window is not null) { window.Content = null; window.Close(); }
            try { if (page is not null) await page.CloseAndDrainAsync(); }
            finally { try { await f.Dev.CloseAndDrainAsync(); } finally { await reader.Lifetime.DisposeAsync(); } }
        }
    }

    private static DeveloperProjectViewSourceObservation? CapturedProjectViewSource(DeveloperProjectWorkbenchPage page) =>
        (DeveloperProjectViewSourceObservation?)typeof(DeveloperProjectWorkbenchPage)
            .GetProperty("OriginalProjectViewSourceObservation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);

    private static async Task ReadProjectSourceThroughHomeAsync(DeveloperProjectWorkbenchPage page, ActualReaderFixture reader, string command)
    {
        var read = page.DispatchAsync(command, null, OriginalTestBodyToken).AsTask();
        await reader.AcceptRead(read); await read;
    }

    private static string ProjectViewRawHash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
