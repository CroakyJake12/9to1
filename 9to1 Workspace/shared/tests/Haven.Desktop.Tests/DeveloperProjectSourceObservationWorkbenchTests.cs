using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Headless.XUnit;
using Haven.Desktop.Views.Pages.Development;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed partial class DeveloperTaskWorkspaceServiceTests
{
    // Real registered source, Home READ approval and kernel capture through the existing
    // manual page fixture. This tests command publication, not native frame readiness.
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
            await ReadProjectSourceThroughHomeAsync(page, reader, readCommand);
            var repeated = Assert.IsType<DeveloperProjectViewSourceObservation>(CapturedProjectViewSource(page));
            Assert.NotSame(first, repeated);
            Assert.NotEqual(first.OriginalCaptureReference, repeated.OriginalCaptureReference);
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
