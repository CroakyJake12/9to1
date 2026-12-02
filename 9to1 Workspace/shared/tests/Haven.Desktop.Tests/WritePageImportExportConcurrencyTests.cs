using System.IO.Compression;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Views.Pages.Write;
using Haven.Infrastructure;
using Haven.UI;

namespace Haven.Desktop.Tests;

/// <summary>
/// Exercises the real Write owner, editor, local repository and format/package
/// codecs. Only await boundaries are held; all files belong to each temporary rig.
/// This is local draft/copy/snapshot evidence, not native platform acceptance.
/// </summary>
public sealed class WritePageImportExportConcurrencyTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task Edit_during_conversion_keeps_the_editor_and_source_without_saving_the_import()
    {
        await using var rig = await Rig.CreateAsync();
        var editor = rig.Page.Document!;
        var hold = rig.Formats.HoldNextImport();
        var import = rig.Track(rig.Page.ImportFromPathAsync(rig.SourcePath, Token));
        await hold.Entered.Task.WaitAsync(Deadline, Token);

        EditBody(rig.Page, "retained draft ");
        SelectAll(rig.Page);
        var selected = rig.Page.Route.DocumentSurface.SelectedText;
        Assert.True(rig.Page.IsDirty);
        hold.Release.TrySetResult();

        Assert.False(await import);
        Assert.Same(editor, rig.Page.Document);
        Assert.Equal(selected, rig.Page.Route.DocumentSurface.SelectedText);
        Assert.Contains("retained draft", Body(editor), StringComparison.Ordinal);
        Assert.True(rig.Page.IsDirty);
        Assert.Single(await rig.Store.ListAsync(Token));
        Assert.Equal("Original body", Body((await rig.Store.LoadAsync(editor.Id, Token))!));
        Assert.Equal("Imported body", await File.ReadAllTextAsync(rig.SourcePath, Token));

        // The ordinary save-and-retry path remains usable after the conflict.
        Assert.True(await rig.Page.SaveAsync("Keep the edited original", Token));
        Assert.True(await rig.Page.ImportFromPathAsync(rig.SourcePath, Token));
        Assert.NotEqual(editor.Id, rig.Page.Document!.Id);
        Assert.Contains("retained draft", Body((await rig.Store.LoadAsync(editor.Id, Token))!), StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Edit_during_import_save_or_library_refresh_retains_both_documents(bool holdLibraryRefresh)
    {
        await using var rig = await Rig.CreateAsync();
        var editor = rig.Page.Document!;
        var hold = holdLibraryRefresh ? rig.Repository.HoldNextList() : rig.Repository.HoldNextSave();
        var import = rig.Track(rig.Page.ImportFromPathAsync(rig.SourcePath, Token));
        await hold.Entered.Task.WaitAsync(Deadline, Token);

        EditBody(rig.Page, "later body ");
        SelectAll(rig.Page);
        var selected = rig.Page.Route.DocumentSurface.SelectedText;
        hold.Release.TrySetResult();

        Assert.False(await import);
        Assert.Same(editor, rig.Page.Document);
        Assert.True(rig.Page.IsDirty);
        Assert.Equal(selected, rig.Page.Route.DocumentSurface.SelectedText);
        Assert.Contains("later body", Body(editor), StringComparison.Ordinal);
        var saved = await rig.Store.ListAsync(Token);
        var imported = Assert.Single(saved, document => document.Id != editor.Id);
        Assert.Equal("Imported body", Body((await rig.Store.LoadAsync(imported.Id, Token))!));
        Assert.Equal("Original body", Body((await rig.Store.LoadAsync(editor.Id, Token))!));
        Assert.Contains("Saved locally in the document library", rig.Page.Route.StatusText.Content, StringComparison.Ordinal);
        Assert.Equal("Imported body", await File.ReadAllTextAsync(rig.SourcePath, Token));

        Assert.True(await rig.Page.SaveAsync("Keep edits after import", Token));
        Assert.True(await rig.Page.OpenDocumentAsync(imported.Id, Token));
        Assert.Equal(imported.Id, rig.Page.Document!.Id);
        Assert.Contains("later body", Body((await rig.Store.LoadAsync(editor.Id, Token))!), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Reopening_the_same_identity_during_conversion_does_not_replace_the_new_editor()
    {
        await using var rig = await Rig.CreateAsync();
        var firstEditor = rig.Page.Document!;
        var hold = rig.Formats.HoldNextImport();
        var import = rig.Track(rig.Page.ImportFromPathAsync(rig.SourcePath, Token));
        await hold.Entered.Task.WaitAsync(Deadline, Token);

        Assert.True(await rig.Page.OpenDocumentAsync(firstEditor.Id, Token));
        var reopened = rig.Page.Document!;
        Assert.NotSame(firstEditor, reopened);
        Assert.Equal(firstEditor.Version, reopened.Version);
        hold.Release.TrySetResult();

        Assert.False(await import);
        Assert.Same(reopened, rig.Page.Document);
        Assert.False(rig.Page.IsDirty);
        Assert.Single(await rig.Store.ListAsync(Token));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task New_edits_during_the_save_preflight_stop_import_or_export(bool exporting)
    {
        await using var rig = await Rig.CreateAsync();
        var editor = rig.Page.Document!;
        rig.Page.Route.TitleInput.Text = "Submitted title";
        var hold = rig.Repository.HoldNextSave();
        var operation = rig.Track(exporting
            ? rig.Page.ExportToPathAsync(Path.Combine(rig.Paths.DataDirectory, "preflight.haven-notes.json"), Token)
            : rig.Page.ImportFromPathAsync(rig.SourcePath, Token));
        await hold.Entered.Task.WaitAsync(Deadline, Token);

        EditBody(rig.Page, "newer than submitted ");
        hold.Release.TrySetResult();

        Assert.False(await operation);
        Assert.Same(editor, rig.Page.Document);
        Assert.True(rig.Page.IsDirty);
        Assert.Equal(0, rig.Formats.ImportCalls);
        Assert.Equal(0, rig.Formats.ExportCalls);
        var saved = (await rig.Store.LoadAsync(editor.Id, Token))!;
        Assert.Equal("Submitted title", saved.Title);
        Assert.Equal("Original body", Body(saved));
        Assert.Equal(saved.Version, editor.Version);
        Assert.Contains("newer than submitted", Body(editor), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Recovered_document_is_acknowledged_before_import_even_without_a_new_edit()
    {
        await using var rig = await Rig.CreateAsync();
        var recovered = rig.Page.Document!;
        var priorVersion = recovered.Version;
        // This is the owner's recovered-input contract, not simulated disk damage.
        recovered.Recovery.HasUnsavedRecovery = true;
        recovered.Recovery.RecoveryReason = "Fixture recovered draft awaiting confirmation";
        Assert.False(rig.Page.IsDirty);
        var hold = rig.Repository.HoldNextSave();
        var import = rig.Track(rig.Page.ImportFromPathAsync(rig.SourcePath, Token));
        await hold.Entered.Task.WaitAsync(Deadline, Token);

        Assert.Same(recovered, rig.Page.Document);
        Assert.True(recovered.Recovery.HasUnsavedRecovery);
        Assert.Equal(0, rig.Formats.ImportCalls);
        hold.Release.TrySetResult();

        Assert.True(await import);
        var savedRecovery = (await rig.Store.LoadAsync(recovered.Id, Token))!;
        Assert.Equal(priorVersion + 1, savedRecovery.Version);
        Assert.False(savedRecovery.Recovery.HasUnsavedRecovery);
        Assert.Equal("Original body", Body(savedRecovery));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Export_keeps_one_content_and_metadata_snapshot_while_the_editor_changes(bool nativePackage)
    {
        await using var rig = await Rig.CreateAsync();
        var editor = rig.Page.Document!;
        var expected = JsonSerializer.Serialize(editor, Json);
        var destination = Path.Combine(rig.Paths.DataDirectory,
            nativePackage ? "captured.9to1w" : "captured.haven-notes.json");
        var hold = nativePackage ? rig.Packages.HoldNextSave() : rig.Formats.HoldNextExport();
        var export = rig.Track(rig.Page.ExportToPathAsync(destination, Token));
        await hold.Entered.Task.WaitAsync(Deadline, Token);
        var submitted = nativePackage ? rig.Packages.ExportedDocument : rig.Formats.ExportedDocument;
        Assert.NotSame(editor, submitted);
        Assert.Equal(expected, JsonSerializer.Serialize(submitted, Json));

        rig.Page.Route.TitleInput.Text = "Later editor title";
        EditBody(rig.Page, "later exported-body edit ");
        editor.Metadata["fixture"] = "later metadata";
        hold.Release.TrySetResult();

        Assert.True(await export);
        Assert.Same(editor, rig.Page.Document);
        Assert.True(rig.Page.IsDirty);
        Assert.Equal(expected, JsonSerializer.Serialize(submitted, Json));
        NotesDocument written;
        if (nativePackage)
        {
            var opened = await rig.NativeCodec.OpenAsync(destination, Token);
            Assert.True(opened.IsSuccess, opened.Error?.Message);
            written = opened.Value!;
        }
        else
        {
            written = JsonSerializer.Deserialize<NotesDocument>(await File.ReadAllTextAsync(destination, Token), Json)!;
        }
        Assert.Equal(expected, JsonSerializer.Serialize(written, Json));
        Assert.Contains("Original v1", rig.Page.Route.StatusText.Content, StringComparison.Ordinal);
        Assert.Contains("has changed since this export started", rig.Page.Route.StatusText.Content, StringComparison.Ordinal);
        Assert.Equal("Original", (await rig.Store.LoadAsync(editor.Id, Token))!.Title);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_import_creates_a_fresh_copy_without_overwriting_an_existing_identity(bool existingOriginal)
    {
        await using var rig = await Rig.CreateAsync(existingOriginal);
        // Opening a plain-text paragraph materialises a rich-text run in the
        // live editor without saving it. Compare persistence with the original
        // durable document, not that presentation-only normalisation.
        var original = existingOriginal ? await rig.Store.LoadAsync(rig.Page.Document!.Id, Token) : null;
        if (existingOriginal) Assert.NotNull(original);
        var source = existingOriginal
            ? JsonSerializer.Deserialize<NotesDocument>(JsonSerializer.Serialize(original, Json), Json)!
            : NotesDocument.Create("Native source");
        var originalJson = existingOriginal ? JsonSerializer.Serialize(original, Json) : null;
        var originalPath = original is null ? null : Path.Combine(rig.Paths.DataDirectory,
            "Notes", "Documents", original.Id.ToString("D"), "current.haven-notes.json");
        var originalBytes = originalPath is null ? null : await File.ReadAllBytesAsync(originalPath, Token);
        if (!existingOriginal) source.Version = 7;
        source.Title = "Native copied document";
        source.Sections[0].Pages[0].Blocks[0].PlainText = "Native package body";
        source.Metadata["custom"] = "keep this metadata";
        var asset = new byte[] { 1, 2, 5, 8, 13 };
        source.Metadata[WriteNativeDocumentPackageMetadata.PreservedPackageStateKey] = JsonSerializer.Serialize(new
        {
            PartsBase64 = new Dictionary<string, string> { ["assets/retained.bin"] = Convert.ToBase64String(asset) },
            ManifestProperties = new Dictionary<string, string> { ["optionalFixtureFeature"] = "preserved" }
        }, Json);
        var packagePath = Path.Combine(rig.Paths.DataDirectory, "source.9to1w");
        var packaged = await rig.NativeCodec.SaveAsync(source, packagePath, Token);
        Assert.True(packaged.IsSuccess, packaged.Error?.Message);
        var sourceBytes = await File.ReadAllBytesAsync(packagePath, Token);

        Assert.True(await rig.Page.ImportFromPathAsync(packagePath, Token));

        var copy = rig.Page.Document!;
        Assert.NotEqual(source.Id, copy.Id);
        Assert.Equal(1, copy.Version);
        Assert.Equal(source.Sections[0].Id, copy.Sections[0].Id);
        Assert.Equal(source.Sections[0].Pages[0].Id, copy.Sections[0].Pages[0].Id);
        Assert.Equal(source.Sections[0].Pages[0].Blocks[0].Id, copy.Sections[0].Pages[0].Blocks[0].Id);
        Assert.Equal("Native package body", Body(copy));
        Assert.Equal("keep this metadata", copy.Metadata["custom"]);
        Assert.Contains("Created native copy", rig.Page.Route.StatusText.Content, StringComparison.Ordinal);
        Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(packagePath, Token));
        var storedOriginal = await rig.Store.LoadAsync(source.Id, Token);
        if (existingOriginal)
        {
            Assert.Equal(originalJson, JsonSerializer.Serialize(storedOriginal, Json));
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPath!, Token));
        }
        else
            Assert.Null(storedOriginal);

        var copiedPath = Path.Combine(rig.Paths.DataDirectory, "copied.9to1w");
        Assert.True(await rig.Page.ExportToPathAsync(copiedPath, Token));
        using (var archive = ZipFile.OpenRead(copiedPath))
        {
            using var stream = archive.GetEntry("assets/retained.bin")!.Open();
            using var retained = new MemoryStream();
            await stream.CopyToAsync(retained, Token);
            Assert.Equal(asset, retained.ToArray());
        }
        var copiedPackage = await rig.NativeCodec.OpenAsync(copiedPath, Token);
        Assert.True(copiedPackage.IsSuccess, copiedPackage.Error?.Message);
        Assert.Equal(copy.Id, copiedPackage.Value!.Id);
        using (var preserved = JsonDocument.Parse(copiedPackage.Value.Metadata[WriteNativeDocumentPackageMetadata.PreservedPackageStateKey]))
            Assert.Equal("preserved", preserved.RootElement.GetProperty("manifestProperties")
                .GetProperty("optionalFixtureFeature").GetString());
        var reopenedSource = await rig.NativeCodec.OpenAsync(packagePath, Token);
        Assert.True(reopenedSource.IsSuccess, reopenedSource.Error?.Message);
        Assert.Equal(source.Id, reopenedSource.Value!.Id);
        Assert.Equal(source.Version, reopenedSource.Value.Version);
        if (existingOriginal)
        {
            Assert.True(await rig.Page.OpenDocumentAsync(source.Id, Token));
            var reopenedOriginal = rig.Page.Document!;
            Assert.Equal(original!.Id, reopenedOriginal.Id);
            Assert.Equal(original.Version, reopenedOriginal.Version);
            Assert.Equal(original.Title, reopenedOriginal.Title);
            Assert.Equal(Body(original), Body(reopenedOriginal));
            Assert.Equal(Body(original), string.Concat(reopenedOriginal.Sections[0].Pages[0].Blocks[0].Runs.Select(run => run.Text)));
            Assert.Equal(JsonSerializer.Serialize(original.Metadata, Json), JsonSerializer.Serialize(reopenedOriginal.Metadata, Json));
            Assert.False(rig.Page.IsDirty);
            Assert.Equal(originalJson, JsonSerializer.Serialize(await rig.Store.LoadAsync(source.Id, Token), Json));
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPath!, Token));
        }
    }

    private static string Body(NotesDocument document) => document.Sections[0].Pages[0].Blocks[0].PlainText;

    private static void EditBody(WritePage page, string text) => Assert.True(page.Route.DocumentSurface.TextInput(text));

    private static void SelectAll(WritePage page) =>
        Assert.True(page.Route.DocumentSurface.KeyDown(HavenKey.A, new HavenInputModifiers(Control: true)));

    private sealed class Hold
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task WaitAsync(CancellationToken token)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(token);
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly List<Task> _operations = [];
        private readonly List<Hold> _holds = [];
        private Rig()
        {
            var validator = new NotesDocumentValidator();
            var diagnostics = new Diagnostics();
            Store = new NotesRepository(Paths, validator, diagnostics);
            Repository = new HeldRepository(Store, NewHold);
            Formats = new HeldFormats(new NotesImportExportService(validator, diagnostics), NewHold);
            Packages = new HeldPackages(NativeCodec, NewHold);
        }
        public Paths Paths { get; } = new();
        public NotesRepository Store { get; }
        public HeldRepository Repository { get; }
        public HeldFormats Formats { get; }
        public WriteNativeDocumentPackageStore NativeCodec { get; } = new();
        public HeldPackages Packages { get; }
        public WritePage Page { get; private set; } = null!;
        public string SourcePath => Path.Combine(Paths.DataDirectory, "incoming.txt");
        public static async Task<Rig> CreateAsync(bool seedOriginal = true)
        {
            var rig = new Rig();
            try
            {
                Directory.CreateDirectory(rig.Paths.DataDirectory);
                await File.WriteAllTextAsync(rig.SourcePath, "Imported body", Token);
                Guid? id = null;
                if (seedOriginal)
                {
                    var document = NotesDocument.Create("Original");
                    document.Sections[0].Pages[0].Blocks[0].PlainText = "Original body";
                    document.Metadata["fixture"] = "original metadata";
                    await rig.Store.SaveAsync(document, "Seed isolated original", Token);
                    id = document.Id;
                }
                rig.Page = new WritePage(new HavenEventBus(), rig.Repository, rig.Formats,
                    initialDocumentId: id, nativePackageStore: rig.Packages)
                    { StatsDelaySource = () => Task.CompletedTask };
                await rig.Page.InitializeAsync(Token);
                // Detach a clean, real host to stop its autosave timer. Held-owner
                // assertions must not depend on storage finishing within two seconds.
                var window = new Window { Content = rig.Page };
                try
                {
                    window.Show();
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, Token);
                }
                finally
                {
                    window.Content = null;
                    window.Close();
                }
                if (rig.Page.LatestOriginalAction is { } detached) await detached;
                return rig;
            }
            catch (Exception original)
            {
                try { await rig.DisposeAsync(); }
                catch (Exception cleanup)
                {
                    throw new AggregateException("Write fixture initialization and its cleanup failed.", original, cleanup);
                }
                throw;
            }
        }
        private Hold NewHold() { var hold = new Hold(); _holds.Add(hold); return hold; }
        public Task<T> Track<T>(Task<T> operation) { _operations.Add(operation); return operation; }
        public async ValueTask DisposeAsync()
        {
            foreach (var hold in _holds) hold.Release.TrySetResult();
            List<Exception> failures = [];
            var operations = Task.WhenAll(_operations);
            try { await operations; }
            catch (Exception error)
            {
                if (operations.Exception is { } aggregate) failures.AddRange(aggregate.InnerExceptions);
                else failures.Add(error);
            }
            if (Page is not null)
            {
                try
                {
                    // Cleanup still acknowledges and joins the actual owners if the
                    // test's cancellation token has expired or an operation failed.
                    Assert.True(await Page.PrepareToCloseAsync("Save retained fixture edits before close", CancellationToken.None));
                }
                catch (Exception error) { failures.Add(error); }
                Task? close = null;
                try { close = Page.DisposeAsync().AsTask(); await close; }
                catch (Exception error)
                {
                    if (close?.Exception is { } aggregate) failures.AddRange(aggregate.InnerExceptions);
                    else failures.Add(error);
                }
            }
            try { Paths.Dispose(); }
            catch (Exception error) { failures.Add(error); }
            var distinct = failures.Distinct<Exception>(ReferenceEqualityComparer.Instance).ToArray();
            if (distinct.Length == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(distinct[0]).Throw();
            if (distinct.Length > 1) throw new AggregateException("Write fixture operations and cleanup failed.", distinct);
        }
    }

    private sealed class HeldRepository(INotesRepository inner, Func<Hold> newHold) : INotesRepository
    {
        private Hold? _save, _list;
        public Hold HoldNextSave() => _save = newHold();
        public Hold HoldNextList() => _list = newHold();
        public async Task<NotesSaveResult> SaveAsync(NotesDocument document, string reason, CancellationToken token)
        {
            var hold = _save; _save = null;
            if (hold is not null) await hold.WaitAsync(token);
            return await inner.SaveAsync(document, reason, token);
        }
        public async Task<IReadOnlyList<NotesDocumentSummary>> ListAsync(CancellationToken token)
        {
            var hold = _list; _list = null;
            if (hold is not null) await hold.WaitAsync(token);
            return await inner.ListAsync(token);
        }
        public Task<NotesDocument?> LoadAsync(Guid id, CancellationToken token) => inner.LoadAsync(id, token);
        public Task DeleteAsync(Guid id, CancellationToken token) => inner.DeleteAsync(id, token);
        public Task<IReadOnlyList<NotesVersionInfo>> GetVersionsAsync(Guid id, CancellationToken token) => inner.GetVersionsAsync(id, token);
        public Task<NotesDocument?> LoadVersionAsync(Guid id, string versionId, CancellationToken token) => inner.LoadVersionAsync(id, versionId, token);
        public Task<NotesDocument?> RecoverLatestAsync(Guid id, CancellationToken token) => inner.RecoverLatestAsync(id, token);
        public Task<IReadOnlyList<NotesSearchHit>> SearchAsync(string query, CancellationToken token) => inner.SearchAsync(query, token);
    }

    private sealed class HeldFormats(INotesImportExportService inner, Func<Hold> newHold) : INotesImportExportService
    {
        private Hold? _import, _export;
        public int ImportCalls { get; private set; }
        public int ExportCalls { get; private set; }
        public NotesDocument? ExportedDocument { get; private set; }
        public Hold HoldNextImport() => _import = newHold();
        public Hold HoldNextExport() => _export = newHold();
        public IReadOnlyList<string> ImportExtensions => inner.ImportExtensions;
        public IReadOnlyList<string> ExportExtensions => inner.ExportExtensions;
        public async Task<NotesDocument> ImportAsync(string path, CancellationToken token)
        {
            ImportCalls++;
            var hold = _import; _import = null;
            if (hold is not null) await hold.WaitAsync(token);
            return await inner.ImportAsync(path, token);
        }
        public async Task<string> ExportAsync(NotesDocument document, string path, CancellationToken token)
        {
            ExportCalls++;
            ExportedDocument = document;
            var hold = _export; _export = null;
            if (hold is not null) await hold.WaitAsync(token);
            return await inner.ExportAsync(document, path, token);
        }
        public Task PrintAsync(NotesDocument document, CancellationToken token) => inner.PrintAsync(document, token);
    }

    private sealed class HeldPackages(IWriteNativeDocumentPackageStore inner, Func<Hold> newHold) : IWriteNativeDocumentPackageStore
    {
        private Hold? _save;
        public NotesDocument? ExportedDocument { get; private set; }
        public Hold HoldNextSave() => _save = newHold();
        public Task<WriteNativeDocumentPackageResult<NotesDocument>> OpenAsync(string path, CancellationToken token = default) => inner.OpenAsync(path, token);
        public async Task<WriteNativeDocumentPackageResult<string>> SaveAsync(NotesDocument document, string path, CancellationToken token = default)
        {
            ExportedDocument = document;
            var hold = _save; _save = null;
            if (hold is not null) await hold.WaitAsync(token);
            return await inner.SaveAsync(document, path, token);
        }
    }

    private sealed class Diagnostics : IProductionDiagnostics
    {
        public ValueTask WriteAsync(ReliabilitySeverity severity, string component, string eventName, string message,
            IReadOnlyDictionary<string, string>? data = null, string? correlationId = null, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public Task<IReadOnlyList<ReliabilityEvent>> ReadRecentAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReliabilityEvent>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Paths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "haven-write-import-export-tests", Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "BrowserProfile");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "Attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "Logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
        public void Dispose() { if (Directory.Exists(DataDirectory)) Directory.Delete(DataDirectory, true); }
    }
}
