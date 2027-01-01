using System.IO.Compression;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Views.Pages.Present;
using Haven.Infrastructure;
using Haven.UI;

namespace Haven.Desktop.Tests;

public sealed class PresentPageOriginalLifetimeTests
{
    [AvaloniaFact]
    public async Task Present_starts_on_selected_visible_slide_when_earlier_slides_are_hidden()
    {
        using var paths = new TemporaryPaths();
        var repository = new PresentRepository(paths);
        var document = PresentDocument.Create("Hidden slide deck");
        document.Slides[0].Hidden = true;
        var firstVisible = PresentSlide.Create(1);
        var selected = PresentSlide.Create(2);
        selected.Title = "Selected slide";
        document.Slides.AddRange([firstVisible, selected]);
        await repository.SaveAsync(document, "Initial presentation", CancellationToken.None);

        using var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        await page.InitializeAsync();
        var window = new Window { Width = 1400, Height = 920, Content = page };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.True(page.Route.SlideNavigator.KeyDown(new HavenKeyInput(HavenKey.Down, HavenKeyModifiers.None)));
            Assert.True(page.Route.SlideNavigator.KeyDown(new HavenKeyInput(HavenKey.Down, HavenKeyModifiers.None)));
            Assert.Equal(selected.Id, page.Editor!.Selection.SlideId);

            var router = new HavenInputRouter(page.SceneRoot);
            var button = page.Route.PresentButton;
            var point = new HavenPoint(button.Bounds.X + button.Bounds.Width / 2, button.Bounds.Y + button.Bounds.Height / 2);
            Assert.Same(button, router.HitTest(point));
            router.PointerPressed(point);
            Assert.True(router.PointerReleased(point));
            window.UpdateLayout();

            Assert.Equal(selected.Id, page.PlaybackSession!.CurrentSlide.Id);
            Assert.Contains("Slide 2 of 2", page.Route.PresenterStatus.Content, StringComparison.Ordinal);
            Assert.Equal(selected.Id, page.Editor.Selection.SlideId);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Close_preflight_saves_the_actual_unacknowledged_recovered_backup()
    {
        using var paths = new TemporaryPaths();
        var durable = new PresentRepository(paths);
        var document = PresentDocument.Create();
        await durable.SaveAsync(document, "Initial durable presentation", CancellationToken.None);
        document.Title = "Newer durable presentation";
        var newer = await durable.SaveAsync(document, "Second durable presentation", CancellationToken.None);
        await File.WriteAllTextAsync(newer.CurrentPath, "unreadable current presentation");
        var page = new PresentPage(new HavenEventBus(), durable, new PresentPptxExportService());
        await page.InitializeAsync();
        Assert.True(page.Document!.Recovery.RecoveredFromBackup);
        Assert.False(page.IsOriginalDocumentClosePrepared);
        Assert.True(await page.PrepareToCloseAsync());
        Assert.False(page.Document.Recovery.RecoveredFromBackup);
        Assert.True(page.IsOriginalDocumentClosePrepared);
        await page.CloseAndDrainAsync();
        Assert.False((await durable.LoadAsync(document.Id, CancellationToken.None))!.Recovery.RecoveredFromBackup);
    }

    [AvaloniaFact]
    public async Task Save_indicator_settles_after_real_repository_acknowledgement()
    {
        using var paths = new TemporaryPaths();
        var durable = new PresentRepository(paths);
        var repository = new ControlledRepository(durable);
        var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        await page.InitializeAsync();
        page.Route.DeckTitleInput.Text = "Saved indicator";
        repository.PauseSave = true;
        var save = page.SaveAsync();
        await repository.SaveStarted.Task;
        Assert.Equal("saving", page.Route.SaveStateKind);
        repository.SaveRelease.SetResult();
        Assert.True(await save);
        Assert.Equal("saved", page.Route.SaveStateKind);
        Assert.False(page.IsDirty);
        await page.CloseAndDrainAsync();
    }

    [AvaloniaFact]
    public async Task Live_canvas_text_typed_during_save_remains_dirty_until_next_save()
    {
        using var paths = new TemporaryPaths();
        var durable = new PresentRepository(paths);
        var repository = new ControlledRepository(durable);
        var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        await page.InitializeAsync();
        var id = page.Document!.Id;
        var element = page.Editor!.AddText(page.Editor.Selection.SlideId, "Initial");
        var canvas = page.Route.SlideCanvas;
        Assert.True(canvas.KeyDown(HavenKey.Enter, default(HavenInputModifiers)));
        Assert.True(canvas.KeyDown(HavenKey.A, new HavenInputModifiers(Control: true)));
        Assert.True(canvas.InsertText("First snapshot"));
        repository.PauseSave = true;
        var save = page.SaveAsync();
        await repository.SaveStarted.Task;
        Assert.True(canvas.KeyDown(HavenKey.A, new HavenInputModifiers(Control: true)));
        Assert.True(canvas.InsertText("Later input"));
        repository.SaveRelease.SetResult();
        Assert.False(await save);
        Assert.True(page.IsDirty);
        Assert.Equal("First snapshot", (await durable.LoadAsync(id, CancellationToken.None))!.Slides[0].Elements.Single(x => x.Id == element.Id).Text);
        Assert.Equal("Later input", page.Document!.Slides[0].Elements.Single(x => x.Id == element.Id).Text);
        canvas.CommitTextEdit();
        repository.PauseSave = false;
        Assert.True(await page.SaveAsync());
        Assert.Equal("Later input", (await durable.LoadAsync(id, CancellationToken.None))!.Slides[0].Elements.Single(x => x.Id == element.Id).Text);
        await page.CloseAndDrainAsync();
    }

    [AvaloniaFact]
    public async Task Retirement_joins_the_accepted_real_save_before_destroying_the_scene()
    {
        using var paths = new TemporaryPaths();
        var durable = new PresentRepository(paths);
        var repository = new ControlledRepository(durable);
        var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        await page.InitializeAsync();
        var id = page.Document!.Id;
        page.Route.DeckTitleInput.Text = "Retained original save";
        repository.PauseSave = true;
        var actualSave = page.SaveAsync("Lifetime regression");
        await repository.SaveStarted.Task;
        Assert.False(page.IsOriginalDocumentClosePrepared);
        Assert.False(await page.PrepareToCloseAsync());
        var actualClose = page.CloseAndDrainAsync();
        Assert.False(actualClose.IsCompleted);
        Assert.Same(page.SceneRoot, page.SceneHost.Root);
        repository.SaveRelease.SetResult();
        Assert.True(await actualSave);
        await actualClose;
        Assert.Same(actualClose, page.CloseAndDrainAsync());
        Assert.Null(page.SceneHost.Root);
        Assert.Equal("Retained original save", (await durable.LoadAsync(id, CancellationToken.None))!.Title);
        Assert.False(page.IsDirty);
    }

    [AvaloniaFact]
    public async Task A_handled_save_failure_remains_on_the_same_close_and_keeps_the_dirty_document()
    {
        using var paths = new TemporaryPaths();
        var durable = new PresentRepository(paths);
        var repository = new ControlledRepository(durable);
        var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        await page.InitializeAsync();
        var id = page.Document!.Id;
        page.Route.DeckTitleInput.Text = "Keep failed write";
        repository.SaveFailure = new IOException("Actual injected repository write failure");
        Assert.False(await page.SaveAsync());
        Assert.False(await page.PrepareToCloseAsync());
        var observed = await Assert.ThrowsAsync<AggregateException>(() => page.CloseAndDrainAsync());
        Assert.Contains(observed.Flatten().InnerExceptions, cause => ReferenceEquals(cause, repository.SaveFailure));
        Assert.Same(page.SceneRoot, page.SceneHost.Root);
        Assert.True(page.IsDirty);
        Assert.Equal("Keep failed write", page.Document!.Title);
        Assert.Equal("Untitled presentation", (await durable.LoadAsync(id, CancellationToken.None))!.Title);
    }

    [AvaloniaFact]
    public async Task A_handled_initialization_failure_cannot_become_a_normal_initial_product()
    {
        using var paths = new TemporaryPaths();
        var repository = new ControlledRepository(new PresentRepository(paths))
        { ListFailure = new IOException("Actual injected initial library failure") };
        var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        await page.InitializeAsync();
        Assert.False(await page.PrepareToCloseAsync());
        var failure = Assert.Throws<IOException>(page.DemandOriginalInitializedDocument);
        Assert.Same(repository.ListFailure, failure);
        var closeFailure = await Assert.ThrowsAsync<IOException>(() => page.CloseAndDrainAsync());
        Assert.Same(failure, closeFailure);
    }

    [AvaloniaFact]
    public async Task Constructor_capture_retains_the_partial_and_refuses_a_reentrant_join()
    {
        using var paths = new TemporaryPaths();
        PresentPage? partial = null;
        Assert.Throws<ObjectDisposedException>(() => new PresentPage(new HavenEventBus(),
            new PresentRepository(paths), new PresentPptxExportService(), captureOriginalOwner: page =>
            {
                partial = page;
                Assert.Throws<InvalidOperationException>(() => { _ = page.CloseAndDrainAsync(); });
                page.RequestRetirement();
            }));
        Assert.NotNull(partial);
        await partial.CloseAndDrainAsync();
    }

    [AvaloniaFact]
    public async Task Raw_save_failure_preserves_every_original_fault_sibling()
    {
        using var paths = new TemporaryPaths();
        var repository = new ControlledRepository(new PresentRepository(paths));
        var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        await page.InitializeAsync();
        page.Route.DeckTitleInput.Text = "Preserve mixed fault evidence";
        var canceledPayload = new OperationCanceledException("Actual raw fault payload");
        var writeFailure = new IOException("Independent actual raw write sibling");
        var raw = new TaskCompletionSource<PresentSaveResult>();
        raw.SetException([canceledPayload, writeFailure]);
        repository.RawSave = raw.Task;
        Assert.False(await page.SaveAsync());
        var closeFailure = await Assert.ThrowsAsync<AggregateException>(() => page.CloseAndDrainAsync());
        Assert.Contains(closeFailure.Flatten().InnerExceptions, cause => ReferenceEquals(cause, canceledPayload));
        Assert.Contains(closeFailure.Flatten().InnerExceptions, cause => ReferenceEquals(cause, writeFailure));
        Assert.Same(page.SceneRoot, page.SceneHost.Root);
    }

    [AvaloniaFact]
    public async Task Resumed_repository_source_refuses_a_join_under_a_restored_execution_context()
    {
        using var paths = new TemporaryPaths();
        var repository = new ControlledRepository(new PresentRepository(paths));
        var initial = new TaskCompletionSource<IReadOnlyList<PresentDocumentSummary>>(TaskCreationOptions.RunContinuationsAsynchronously);
        repository.NextList = initial.Task;
        var priorContext = ExecutionContext.Capture()!;
        var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        var refused = false;
        repository.SaveSource = () => ExecutionContext.Run(priorContext, _ =>
        {
            Assert.Throws<InvalidOperationException>(() => { _ = page.CloseAndDrainAsync(); });
            refused = true;
        }, null);
        var actualInitialize = page.InitializeAsync();
        Assert.False(actualInitialize.IsCompleted);
        initial.SetResult([]);
        await actualInitialize;
        Assert.True(refused);
        page.DemandOriginalInitializedDocument();
        await page.CloseAndDrainAsync();
    }

    [AvaloniaFact]
    public async Task Resumed_native_status_publication_refuses_a_join_under_a_restored_context()
    {
        using var paths = new TemporaryPaths();
        var repository = new ControlledRepository(new PresentRepository(paths));
        var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        await page.InitializeAsync();
        page.Route.DeckTitleInput.Text = "Save continuation guard";
        var priorContext = ExecutionContext.Capture()!;
        var refused = false;
        page.Route.SaveStateDot.Invalidated += (_, _) => ExecutionContext.Run(priorContext, _ =>
        {
            Assert.Throws<InvalidOperationException>(() => { _ = page.CloseAndDrainAsync(); });
            refused = true;
        }, null);
        repository.PauseSave = true;
        var actualSave = page.SaveAsync();
        await repository.SaveStarted.Task;
        repository.SaveRelease.SetResult();
        Assert.True(await actualSave);
        Assert.True(refused);
        Assert.True(await page.PrepareToCloseAsync());
        Assert.True(page.IsOriginalDocumentClosePrepared);
        await page.CloseAndDrainAsync();
    }

    [AvaloniaFact]
    public async Task Failed_current_pin_write_retains_the_unacknowledged_live_draft_and_scene()
    {
        using var paths = new TemporaryPaths();
        var durable = new PresentRepository(paths);
        var repository = new ControlledRepository(durable);
        var page = new PresentPage(new HavenEventBus(), repository, new PresentPptxExportService());
        await page.InitializeAsync();
        var id = page.Document!.Id;
        page.Route.SetLibrary(await durable.ListAsync(CancellationToken.None));
        var pin = Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<Haven.UI.Components.Button>(),
            button => button.Name == "Present.Library.Pin." + id.ToString("N"));
        repository.SaveFailure = new IOException("Actual rejected current pin write");
        var previous = page.LatestOriginalAction;
        Assert.True(pin.KeyDown(new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None)));
        Assert.True(pin.KeyUp(new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None)));
        var actualPin = Assert.IsAssignableFrom<Task>(page.LatestOriginalAction);
        Assert.NotSame(previous, actualPin);
        await actualPin;
        Assert.True(page.IsDirty);
        Assert.Equal("True", page.Document!.Metadata["pinned"]);
        var persisted = (await durable.LoadAsync(id, CancellationToken.None))!;
        Assert.False(persisted.Metadata.TryGetValue("pinned", out var raw) && bool.TryParse(raw, out var pinned) && pinned);
        var closeFailure = await Assert.ThrowsAsync<AggregateException>(() => page.CloseAndDrainAsync());
        Assert.Contains(closeFailure.Flatten().InnerExceptions, cause => ReferenceEquals(cause, repository.SaveFailure));
        Assert.Same(page.SceneRoot, page.SceneHost.Root);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Export_uses_one_detached_document_for_preview_and_output_while_editing_continues(bool reports, bool nativePackage)
    {
        var exporter = reports ? new HoldingReportExporter() : new HoldingExporter();
        await using var rig = await ExportRig.CreateAsync(exporter);
        var original = rig.Page.Document!;
        var expected = JsonSerializer.Serialize(original, ExportJson);
        var destination = Path.Combine(rig.Paths.DataDirectory, nativePackage ? "snapshot.9to1p" : "snapshot.pptx");
        var review = !nativePackage && OfficeLayoutSession.Supported;
        await using var mounted = review ? new MountedOfficeOwner(rig.Page) : null;
        var export = rig.Track(rig.Page.ExportToPathAsync(destination, ExportToken));
        await exporter.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ExportToken);
        Assert.NotSame(original, exporter.Captured);
        Assert.Equal(expected, JsonSerializer.Serialize(exporter.Captured, ExportJson));
        if (exporter is HoldingReportExporter reporting)
            Assert.Same(reporting.Previewed, exporter.Captured);

        rig.Page.Route.DeckTitleInput.Text = "Later title";
        rig.Page.Route.BodyInput.Text = "Later body";
        rig.Page.Route.NotesInput.Text = "Later speaker notes";
        original.Metadata["fixture"] = "later metadata";
        exporter.Release.TrySetResult();

        if (mounted is not null)
        {
            // The preview was rendered from the earlier snapshot. A newer edit
            // prevents that review from authorising a file publication.
            await PresentPageTests.ConfirmPptxReviewAsync(mounted.Window, export, destination, ExportToken);
            Assert.False(await export.WaitAsync(TimeSpan.FromSeconds(10), ExportToken));
            Assert.False(File.Exists(destination));
            Assert.Same(original, rig.Page.Document);
            Assert.True(rig.Page.IsDirty);
            Assert.Equal(expected, JsonSerializer.Serialize(exporter.Captured, ExportJson));
            Assert.Contains("presentation changed", rig.Page.Route.StatusText.Content, StringComparison.Ordinal);
            return;
        }
        Assert.True(await export);
        Assert.Same(original, rig.Page.Document);
        Assert.True(rig.Page.IsDirty);
        Assert.Equal(expected, JsonSerializer.Serialize(exporter.Captured, ExportJson));
        Assert.Contains("Captured presentation v1", rig.Page.Route.StatusText.Content, StringComparison.Ordinal);
        Assert.Contains("current draft has changed", rig.Page.Route.StatusText.Content, StringComparison.Ordinal);
        using var archive = ZipFile.OpenRead(destination);
        if (nativePackage)
        {
            using var stream = archive.GetEntry("presentation.json")!.Open();
            var written = await JsonSerializer.DeserializeAsync<PresentDocument>(stream, ExportJson, ExportToken);
            Assert.Equal(expected, JsonSerializer.Serialize(written, ExportJson));
        }
        else
        {
            using var slideReader = new StreamReader(archive.GetEntry("ppt/slides/slide1.xml")!.Open());
            var slide = await slideReader.ReadToEndAsync(ExportToken);
            Assert.Contains("Original body", slide, StringComparison.Ordinal);
            Assert.DoesNotContain("Later body", slide, StringComparison.Ordinal);
            using var notesReader = new StreamReader(archive.GetEntry("ppt/notesSlides/notesSlide1.xml")!.Open());
            var notes = await notesReader.ReadToEndAsync(ExportToken);
            Assert.Contains("Original speaker notes", notes, StringComparison.Ordinal);
            Assert.DoesNotContain("Later speaker notes", notes, StringComparison.Ordinal);
        }
        Assert.Equal("Captured presentation", (await rig.Store.LoadAsync(original.Id, ExportToken))!.Title);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_export_report_does_not_publish_into_a_replacement_editor_even_with_the_same_document_id(bool sameId)
    {
        var exporter = new HoldingReportExporter();
        await using var rig = await ExportRig.CreateAsync(exporter);
        var original = rig.Page.Document!;
        var destination = Path.Combine(rig.Paths.DataDirectory, "previous-editor.9to1p");
        var export = rig.Track(rig.Page.ExportToPathAsync(destination, ExportToken));
        await exporter.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ExportToken);
        Assert.NotNull(rig.Page.LastCompatibilityReport);
        var nextId = original.Id;
        if (!sameId)
        {
            var other = PresentDocument.Create("Other presentation");
            await rig.Store.SaveAsync(other, "Create other isolated original", ExportToken);
            nextId = other.Id;
        }
        Assert.True(await rig.Page.OpenDocumentAsync(nextId, ExportToken));
        var replacement = rig.Page.Document!;
        Assert.NotSame(original, replacement);
        Assert.Null(rig.Page.LastCompatibilityReport);
        var status = rig.Page.Route.StatusText.Content;
        exporter.Release.TrySetResult();
        Assert.True(await export);
        Assert.Same(replacement, rig.Page.Document);
        Assert.Null(rig.Page.LastCompatibilityReport);
        Assert.Equal(status, rig.Page.Route.StatusText.Content);
        Assert.True(File.Exists(destination));
    }

    [AvaloniaFact]
    public async Task Export_save_preflight_does_not_follow_a_reopened_editor_with_the_same_document_id()
    {
        var exporter = new HoldingExporter { Pause = false };
        await using var rig = await ExportRig.CreateAsync(exporter);
        rig.Page.Route.DeckTitleInput.Text = "Reviewed draft";
        var original = rig.Page.Document!;
        var heldLibrary = new TaskCompletionSource<IReadOnlyList<PresentDocumentSummary>>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Repository.NextList = heldLibrary.Task;
        var destination = Path.Combine(rig.Paths.DataDirectory, "not-exported.9to1p");
        var export = rig.Track(rig.Page.ExportToPathAsync(destination, ExportToken));
        try
        {
            await rig.Repository.HeldListStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), ExportToken);
            Assert.False(rig.Page.IsDirty);
            Assert.True(await rig.Page.OpenDocumentAsync(original.Id, ExportToken));
            Assert.NotSame(original, rig.Page.Document);
        }
        finally
        {
            heldLibrary.TrySetResult(await rig.Store.ListAsync(CancellationToken.None));
        }
        Assert.False(await export);
        Assert.Null(exporter.Captured);
        Assert.False(File.Exists(destination));
        Assert.Equal("Reviewed draft", rig.Page.Document!.Title);
    }

    [AvaloniaFact]
    public async Task Export_acknowledges_a_recovered_original_before_capturing_the_output()
    {
        var exporter = new HoldingExporter { Pause = false };
        await using var rig = await ExportRig.CreateAsync(exporter, recovered: true);
        var original = rig.Page.Document!;
        Assert.True(original.Recovery.RecoveredFromBackup);
        Assert.False(rig.Page.IsDirty);
        var destination = Path.Combine(rig.Paths.DataDirectory, "recovered.9to1p");
        Assert.True(await rig.Track(rig.Page.ExportToPathAsync(destination, ExportToken)));
        Assert.False(original.Recovery.RecoveredFromBackup);
        var durable = (await rig.Store.LoadAsync(original.Id, ExportToken))!;
        Assert.False(durable.Recovery.RecoveredFromBackup);
        Assert.Equal(durable.Version, exporter.Captured!.Version);
        Assert.Equal(JsonSerializer.Serialize(durable, ExportJson), JsonSerializer.Serialize(exporter.Captured, ExportJson));
        Assert.True(File.Exists(destination));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_storage_file_failure_retains_its_original_cause_without_changing_a_replacement_editor(bool sameId)
    {
        var exporter = new HoldingExporter { Pause = false };
        await using var rig = await ExportRig.CreateAsync(exporter);
        var original = rig.Page.Document!;
        var failure = new IOException("The selected isolated storage destination rejected its pending stream.");
        using var selected = new HoldingFailedStorageFile(failure);
        var export = rig.Track(rig.Page.ExportToStorageFileAsync(original, selected));
        await selected.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ExportToken);
        Assert.False(export.IsCompleted);
        Assert.NotNull(exporter.CapturedPath);
        Assert.True(File.Exists(exporter.CapturedPath));
        var nextId = original.Id;
        if (!sameId)
        {
            var other = PresentDocument.Create("Replacement while selected stream is pending");
            await rig.Store.SaveAsync(other, "Seed isolated replacement", ExportToken);
            nextId = other.Id;
        }
        Assert.True(await rig.Page.OpenDocumentAsync(nextId, ExportToken));
        var replacement = rig.Page.Document!;
        Assert.NotSame(original, replacement);
        var status = rig.Page.Route.StatusText.Content;
        selected.Fail();
        Assert.False(await export);
        Assert.Same(replacement, rig.Page.Document);
        Assert.Equal(status, rig.Page.Route.StatusText.Content);
        Assert.Null(rig.Page.LastCompatibilityReport);
        Assert.False(File.Exists(exporter.CapturedPath));
        // UI suppression must not turn the actual failed OpenWrite Task into
        // a clean owner close. Acknowledge only that exact retained exception.
        await rig.AcknowledgeExpectedCloseFailureAsync(failure);
    }

    private static readonly JsonSerializerOptions ExportJson = new(JsonSerializerDefaults.Web);
    private static CancellationToken ExportToken => TestContext.Current.CancellationToken;

    private class HoldingExporter : IPresentExportService
    {
        protected readonly PresentPptxExportService Inner = new();
        internal bool Pause { get; init; } = true;
        internal PresentDocument? Captured { get; private set; }
        internal string? CapturedPath { get; private set; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<string> ExportExtensions => Inner.ExportExtensions;
        protected async Task HoldAsync(PresentDocument document, string destinationPath, CancellationToken token)
        {
            Captured = document;
            CapturedPath = destinationPath;
            Entered.TrySetResult();
            if (Pause) await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        }
        public async Task<string> ExportAsync(PresentDocument document, string destinationPath, CancellationToken token)
        {
            await HoldAsync(document, destinationPath, token);
            return await Inner.ExportAsync(document, destinationPath, token);
        }
    }
    private sealed class HoldingReportExporter : HoldingExporter, IPresentReportExportService
    {
        internal PresentDocument? Previewed { get; private set; }
        public PresentCompatibilityReport PreviewExport(PresentDocument document, string destinationPath)
        {
            Previewed = document;
            return Inner.PreviewExport(document, destinationPath);
        }
        public async Task<PresentExportResult> ExportWithReportAsync(PresentDocument document, string destinationPath, CancellationToken token)
        {
            await HoldAsync(document, destinationPath, token);
            return await Inner.ExportWithReportAsync(document, destinationPath, token);
        }
    }
    private sealed class MountedOfficeOwner : IAsyncDisposable
    {
        private readonly PresentPage _page;
        internal Window Window { get; }
        internal MountedOfficeOwner(PresentPage page)
        {
            _page = page;
            Window = new Window { Content = page, Width = 1200, Height = 840 };
            Window.Show();
            Window.UpdateLayout();
        }
        public async ValueTask DisposeAsync()
        {
            Window.Content = null;
            Window.Close();
            // Detachment owns an autosave. Join it before asking for a second close.
            if (_page.LatestOriginalAction is { } detached)
                await detached.WaitAsync(TimeSpan.FromSeconds(15), ExportToken);
        }
    }

    private sealed class ExportRig : IAsyncDisposable
    {
        internal TemporaryPaths Paths { get; } = new();
        internal PresentRepository Store { get; }
        internal ControlledRepository Repository { get; }
        internal PresentPage Page { get; }
        private readonly HoldingExporter _exporter;
        private readonly List<Task> _operations = [];
        private Task? _expectedClose;
        private Exception? _expectedCloseCause;
        private ExportRig(HoldingExporter exporter)
        {
            _exporter = exporter;
            Store = new PresentRepository(Paths);
            Repository = new ControlledRepository(Store);
            Page = new PresentPage(new HavenEventBus(), Repository, exporter);
        }
        internal Task<T> Track<T>(Task<T> task) { _operations.Add(task); return task; }
        internal async Task AcknowledgeExpectedCloseFailureAsync(Exception expected)
        {
            var close = Page.CloseAndDrainAsync();
            var observed = await Assert.ThrowsAnyAsync<Exception>(() => close);
            var causes = ExportFailureLeaves(close.Exception ?? observed).ToArray();
            Assert.NotEmpty(causes);
            Assert.All(causes, cause => Assert.Same(expected, cause));
            _expectedClose = close;
            _expectedCloseCause = expected;
        }
        internal static async Task<ExportRig> CreateAsync(HoldingExporter exporter, bool recovered = false)
        {
            var rig = new ExportRig(exporter);
            try
            {
                var document = PresentDocument.Create("Captured presentation");
                document.Slides[0].GetOrCreateBodyText().Text = "Original body";
                document.Slides[0].SpeakerNotes = "Original speaker notes";
                document.Metadata["fixture"] = "original metadata";
                await rig.Store.SaveAsync(document, "Seed isolated presentation", ExportToken);
                if (recovered)
                {
                    document.Title = "Later durable title";
                    var newer = await rig.Store.SaveAsync(document, "Second durable presentation", ExportToken);
                    await File.WriteAllTextAsync(newer.CurrentPath, "unreadable current presentation", ExportToken);
                }
                await rig.Page.InitializeAsync(ExportToken);
                // Stop the real timer by detaching a clean host, so held-owner
                // cases do not depend on finishing within the autosave interval.
                var window = new Window { Content = rig.Page };
                try
                {
                    window.Show();
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, ExportToken);
                }
                finally { window.Content = null; window.Close(); }
                if (rig.Page.LatestOriginalAction is { } detached) await detached;
                return rig;
            }
            catch (Exception original)
            {
                try { await rig.DisposeAsync(); }
                catch (Exception cleanup)
                { throw new AggregateException("Present export fixture initialization and cleanup failed.", original, cleanup); }
                throw;
            }
        }
        public async ValueTask DisposeAsync()
        {
            _exporter.Release.TrySetResult();
            List<Exception> errors = [];
            try { await Task.WhenAll(_operations); } catch (Exception cause) { errors.Add(cause); }
            if (Page.OriginalClose is null)
                try { Assert.True(await Page.PrepareToCloseAsync("Save fixture edits before close", CancellationToken.None)); }
                catch (Exception cause) { errors.Add(cause); }
            Task? close = null;
            try { close = Page.CloseAndDrainAsync(); await close; }
            catch (Exception cause)
            {
                if (_expectedClose is not null && ReferenceEquals(close, _expectedClose))
                    errors.AddRange(ExportFailureLeaves(close?.Exception ?? cause).Where(value => !ReferenceEquals(value, _expectedCloseCause)));
                else errors.Add(cause);
            }
            if (errors.Count > 0) throw new AggregateException("Present export fixture cleanup failed.", errors);
            Paths.Dispose();
        }
    }

    private static IEnumerable<Exception> ExportFailureLeaves(Exception cause)
    {
        if (cause is AggregateException group)
        {
            foreach (var child in group.InnerExceptions)
                foreach (var leaf in ExportFailureLeaves(child)) yield return leaf;
        }
        else yield return cause;
    }

    private sealed class HoldingFailedStorageFile(IOException failure) : IStorageFile
    {
        private readonly TaskCompletionSource<Stream> _stream = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _opened;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => "selected-presentation.9to1p";
        public Uri Path => new("present-fixture://isolated/selected-presentation.9to1p");
        public bool CanBookmark => false;
        internal void Fail() => _stream.TrySetException(failure);
        public Task<Stream> OpenWriteAsync()
        { _opened = true; Entered.TrySetResult(); return _stream.Task; }
        public void Dispose() { if (_opened) Fail(); }
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
    }

    private sealed class ControlledRepository(IPresentRepository inner) : IPresentRepository
    {
        internal Task<IReadOnlyList<PresentDocumentSummary>>? NextList { get; set; }
        internal Task<PresentSaveResult>? RawSave { get; set; }
        internal Action? SaveSource { get; set; }
        internal IOException? ListFailure { get; set; }
        internal bool PauseSave { get; set; }
        internal IOException? SaveFailure { get; set; }
        internal TaskCompletionSource SaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SaveRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource HeldListStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<PresentDocumentSummary>> ListAsync(CancellationToken token)
        {
            if (NextList is { } next) { NextList = null; HeldListStarted.TrySetResult(); return next; }
            return ListFailure is { } failure ? Task.FromException<IReadOnlyList<PresentDocumentSummary>>(failure) : inner.ListAsync(token);
        }
        public Task<PresentDocument?> LoadAsync(Guid id, CancellationToken token) => inner.LoadAsync(id, token);
        public Task DeleteAsync(Guid id, CancellationToken token) => inner.DeleteAsync(id, token);
        public Task<PresentSaveResult> SaveAsync(PresentDocument document, string reason, CancellationToken token)
        {
            SaveSource?.Invoke();
            if (RawSave is { } raw) return raw;
            if (SaveFailure is { } failure) return Task.FromException<PresentSaveResult>(failure);
            return PauseSave ? SavePausedAsync(document, reason, token) : inner.SaveAsync(document, reason, token);
        }
        private async Task<PresentSaveResult> SavePausedAsync(PresentDocument document, string reason, CancellationToken token)
        {
            SaveStarted.TrySetResult(); await SaveRelease.Task;
            return await inner.SaveAsync(document, reason, token);
        }
    }
    private sealed class TemporaryPaths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "present-original-lifetime", Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "BrowserProfile");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "Attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "Logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
        public void Dispose() { if (Directory.Exists(DataDirectory)) Directory.Delete(DataDirectory, true); }
    }
}
