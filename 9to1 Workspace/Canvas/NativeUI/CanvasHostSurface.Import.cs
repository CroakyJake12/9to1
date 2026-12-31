using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;

namespace HavenOS.Apps.Canvas;

public sealed partial class CanvasHostSurface
{
    // Match the maintained managed donor admission. This bounds the input stream before
    // buffering; RnoteCanvasEngine independently bounds actual gzip expansion before FFI.
    // Neither limit claims a total native allocation or decoded image memory budget.
    private const int MaximumImportBytes = 256 * 1024 * 1024;
    private readonly ContentControl _importPreview = new();
    private readonly List<Task> _importRetirements = [];
    private CanvasImportPreparation? _importPreparation;

    private sealed record CanvasImportDestination(NativeFilesWorkspace Workspace, HostedItemId FolderId,
        FilesRevisionId FolderRevision, string FolderName);
    private sealed record ImportBytes(byte[]? Payload, string? Refusal);
    private sealed record ImportDecoded(CanvasRnoteDocument? Document, Exception? Refusal);

    // Local ownership of actual picker/stream/native results, including results returned
    // after a containing host-source callback throws. This is not a persisted document.
    private sealed class CanvasImportPreparation(CanvasImportDestination destination, IDisposable? retainedView,
        CanvasFilesOpenResult? retainedOpened, HostedItemId? retainedFile)
    {
        internal CanvasImportDestination Destination { get; } = destination;
        internal IDisposable? RetainedView { get; } = retainedView;
        internal CanvasFilesOpenResult? RetainedOpened { get; } = retainedOpened;
        internal HostedItemId? RetainedFile { get; } = retainedFile;
        internal Task<IReadOnlyList<IStorageFile>>? Picker;
        internal IStorageFile[]? Files;
        internal Task<Stream>? OpenRead;
        internal Stream? Stream;
        internal Task<ImportBytes>? Read;
        internal Task<ImportDecoded>? Parse;
        internal CanvasRnoteDocument? Document;
        internal CanvasNativeViewport? Viewport;
        internal Task<bool>? PreviewRefresh;
        internal Task? Close;
        internal bool ReviewReady, Retiring, Loading;
        internal volatile bool StopRequested;
    }

    private bool ImportReviewAvailable => _importPreparation is { ReviewReady: true, Retiring: false };

    private void FocusImportStep(CanvasImportPreparation preparation)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsAlive || _preparing || _preparedClose is not null || _requestUncertain ||
                !ReferenceEquals(_importPreparation, preparation) || preparation.Retiring || preparation.StopRequested ||
                _launchSurface?.IsEffectivelyVisible != true || !this.IsAttachedToVisualTree() ||
                TopLevel.GetTopLevel(this) is not Window { IsActive: true } window) return;
            var name = preparation.Loading ? "canvas-stop" : ImportReviewAvailable && !_busy ? "canvas-import-name" : null;
            if (name is null) return;
            var target = AuthoredTree(_launchSurface).FirstOrDefault(c => CuiRuntimeIdentity.GetStableId(c) == "id:" + name);
            if (target is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) return;
            if (window.FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true } focus &&
                focus.IsAttachedToVisualTree() && (!this.IsVisualAncestorOf(focus) ||
                focus is TextBox || focus is Button && focus.Name != "canvas-stop")) return;
            target.Focus();
        }, DispatcherPriority.Input);
    }

    private void StopPreparingImport()
    {
        if (_closed || _preparing || _preparedClose is not null ||
            _importPreparation is not { Loading: true, Retiring: false, ReviewReady: false } current) return;
        current.StopRequested = true;
        _model.Set("ImportStep", "Cancelling import…");
        _model.Set("CanStopImport", false);
    }

    private async Task<bool> StoppedImportAsync(CanvasImportPreparation preparation)
    {
        if (!preparation.StopRequested) return false;
        await RetireImportAsync(preparation);
        SetStatus("Import cancelled. No copy was created.");
        return true;
    }

    private bool TryReadPdfOptions(out CanvasPdfPages pages)
    {
        pages = new();
        var range = (_model.Get("PdfRange") as string ?? "").Trim().Replace('–', '-');
        if (range.Length > 0)
        {
            var values = range.Split('-', StringSplitOptions.TrimEntries);
            if (values.Length > 2 || !int.TryParse(values[0], out var first) || first <= 0 ||
                !int.TryParse(values[^1], out var last) || last < first)
            {
                SetStatus("Enter a page number or a range such as 2–5. Leave it blank for all pages.");
                return false;
            }
            pages = new(first, last);
        }
        if (_model.Get("PdfBorders") is false)
        {
            pages = pages with { ShowBorders = false };
            return true;
        }
        var color = (_model.Get("PdfBorderColour") as string ?? "").Trim();
        if (color.StartsWith('#')) color = color[1..];
        if (color.Length != 6 || !uint.TryParse(color, System.Globalization.NumberStyles.AllowHexSpecifier,
            System.Globalization.CultureInfo.InvariantCulture, out var rgb))
        {
            SetStatus("Enter a six-digit border colour such as #63778E.");
            return false;
        }
        pages = pages with { BorderRgba = (rgb << 8) | 255u };
        return true;
    }

    private async Task PrepareImportAsync(CancellationToken token, CanvasPdfPages? pdf = null)
    {
        if (_embeddedTarget is not null || _embeddedChooser || !WriteAvailable() || _importPreparation is not null)
            throw new InvalidOperationException("Import is available from the standalone Canvas start page.");
        var workspace = _workspace!;
        var retainedView = _view; var retainedOpened = _opened; var retainedFile = _openedFile;
        var storeId = workspace.Configuration.StoreId;
        if (!workspace.Configuration.AppFolders.TryGetValue("canvas", out var folderId))
            throw new UnauthorizedAccessException("The configured Canvas destination is unavailable.");
        await RequireOriginalOwnerAsync(workspace, storeId, token);
        var folder = await Original(() => workspace.Provider.GetAsync(folderId, token));
        if (!folder.IsSuccess || folder.Value is not { Kind: HostedItemKind.Folder, CurrentRevisionId: { } revision } metadata ||
            revision.Value == Guid.Empty)
            throw new UnauthorizedAccessException("Choose a current configured Canvas folder before importing.");
        var preparation = new CanvasImportPreparation(new(workspace, folderId, revision, metadata.Name),
            retainedView, retainedOpened, retainedFile);
        _importPreparation = preparation;
        try
        {
            await DemandImportReviewAsync(preparation, token);
            var picker = NativePicker;
            if (!picker.CanOpen) throw new NotSupportedException("This native host cannot open an import picker.");
            SetStatus(pdf is null ? "Choose a drawing to preview." : "Choose a PDF to annotate.");
            var selected = await _originalWork.ObserveOriginalAsync(Original(() => preparation.Picker = picker.OpenFilePickerAsync(new()
            {
                Title = pdf is null ? "Import drawing" : "Choose PDF", AllowMultiple = false,
                FileTypeFilter = pdf is null ? [
                    new("Canvas, drawings and pictures") { Patterns = ["*.9to1c", "*.rnote", "*.xopp", "*.png", "*.jpg", "*.jpeg", "*.svg"] },
                    new("Drawings") { Patterns = ["*.9to1c", "*.rnote", "*.xopp"] },
                    new("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.svg"] }
                ]
                    : [new("PDF document") { Patterns = ["*.pdf", "*.PDF"] }]
            })));
            preparation.Files = selected.ToArray();
            token.ThrowIfCancellationRequested();
            await DemandImportReviewAsync(preparation, token);
            if (preparation.Files.Length == 0)
            {
                await RetireImportAsync(preparation);
                SetStatus("Import cancelled. The current Canvas is unchanged.");
                return;
            }
            if (preparation.Files.Length != 1)
            { await RefuseImportAsync(preparation, "Choose one drawing to import."); return; }
            var file = preparation.Files[0];
            var sourceName = file.Name;
            if (string.IsNullOrWhiteSpace(sourceName) || sourceName.Length > 1024)
            { await RefuseImportAsync(preparation, "The selected drawing has no supported file name."); return; }
            var format = Path.GetExtension(sourceName).TrimStart('.').ToLowerInvariant();
            if (pdf is null ? format is not ("9to1c" or "rnote" or "xopp" or "png" or "jpg" or "jpeg" or "svg") : format != "pdf")
            { await RefuseImportAsync(preparation, pdf is null ? "Choose a Canvas, Rnote or Xournal++ drawing, or a PNG, JPEG or SVG picture." : "Choose a PDF file."); return; }
            var name = Path.GetFileNameWithoutExtension(sourceName).Trim();
            if (name.Length == 0) name = "Imported canvas";
            if (name.Length > 256) name = name[..256];
            preparation.Loading = true;
            _model.Set("ImportStep", "Reading " + sourceName + "…");
            SetStatus("");
            RefreshBindings();
            FocusImportStep(preparation);
            var stream = preparation.Stream = await _originalWork.ObserveOriginalAsync(Original(() => preparation.OpenRead = file.OpenReadAsync()));
            token.ThrowIfCancellationRequested();
            if (await StoppedImportAsync(preparation)) return;
            var read = await _originalWork.ObserveOriginalAsync(Original(() => preparation.Read = ReadImportBytesAsync(stream, preparation, token)));
            await DemandImportReviewAsync(preparation, token);
            if (await StoppedImportAsync(preparation)) return;
            if (read.Refusal is { } refusal) { await RefuseImportAsync(preparation, refusal); return; }
            var bytes = read.Payload!;
            _model.Set("ImportStep", pdf is null ? "Preparing your drawing…" : "Preparing PDF pages…");
            // Native import has no cancellation port. Retain and await this actual task;
            // retirement must acquire/dispose its late document, never detach its work.
            _nativeOwnerAcquired = true;
            var decoded = await _originalWork.ObserveOriginalAsync(Original(() => preparation.Parse = Task.Run(
                () => DecodeImportedDrawing(bytes, format, name, pdf), CancellationToken.None)));
            preparation.Document = decoded.Document;
            await DemandImportReviewAsync(preparation, token);
            if (await StoppedImportAsync(preparation)) return;
            if (decoded.Refusal is { } invalid) { await RefuseImportAsync(preparation, invalid.Message); return; }
            var document = decoded.Document ?? throw new InvalidOperationException("The drawing importer returned no native document.");
            _model.Set("ImportStep", "Preparing preview…");
            var viewport = Original(() => preparation.Viewport = new CanvasNativeViewport(document, new ImportPreviewReadiness(this, preparation)));
            if (format == "9to1c")
            {
                viewport.Blocks.Preference = _themePreference;
                viewport.Blocks.Display(CanvasNativeCuiSurface.DisplayedBlocks(document.Snapshot.Pages[0]));
            }
            if (!await _originalWork.ObserveOriginalAsync(Original(() => preparation.PreviewRefresh = viewport.RefreshAsync(token))))
                throw new InvalidOperationException("The imported drawing could not produce a current native preview.");
            await DemandImportReviewAsync(preparation, token);
            if (await StoppedImportAsync(preparation)) return;
            preparation.Loading = false;
            var report = document.CompatibilityReport;
            Original(() =>
            {
                _model.Set("ImportName", name);
                _model.Set("ImportSource", sourceName);
                _model.Set("ImportFormat", pdf is null ? format switch
                {
                    "9to1c" => "Canvas (.9to1c)",
                    "rnote" => "Rnote (.rnote)",
                    "xopp" => "Xournal++ (.xopp)",
                    _ => format.ToUpperInvariant() + " picture"
                } : pdf.First == 0 ? "PDF · All pages" : pdf.First == pdf.Last ? $"PDF · Page {pdf.First}"
                    : $"PDF · Pages {pdf.First}–{pdf.Last}");
                _model.Set("ImportDestination", "Files · " + metadata.Name);
                _model.Set("ImportCompatibility", format switch
                {
                    "9to1c" => "The copy keeps the drawing and its layers. Sharing and undo history start fresh.",
                    "rnote" or "xopp" => "You can add ink over this drawing. Imported items stay together in the copy.",
                    _ => report.Issues.First().Reason
                });
                _importPreview.Content = viewport;
                preparation.ReviewReady = true;
                return true;
            });
            SetStatus("");
        }
        catch (Exception failure)
        {
            try { await RetireImportAsync(preparation); }
            catch (Exception cleanup) { throw new AggregateException("Canvas import and its retained cleanup failed.", failure, cleanup); }
            throw;
        }
    }

    private async Task CreateImportedCopyAsync(CancellationToken token)
    {
        var preparation = _importPreparation;
        if (preparation is null || !ImportReviewAvailable || preparation.Document is null)
            throw new InvalidOperationException("Review a drawing before creating its native copy.");
        await DemandOrRetireImportAsync(preparation, token);
        if (!_model.TryGetValue("ImportName", out var value) || string.IsNullOrWhiteSpace(value?.ToString()))
        { SetStatus("Enter a name for the native copy. The reviewed drawing has not been saved."); return; }
        var name = value.ToString()!.Trim();
        if (name.Length > 256)
        { SetStatus("Use at most 256 characters for the native copy name. The reviewed drawing has not been saved."); return; }
        var destination = preparation.Destination;
        var document = preparation.Document;
        var actor = destination.Workspace.Actor;
        var rename = new CanvasMutationRequest(document.Identity.RevisionId, Guid.NewGuid(),
            new CanvasActorContext(actor.ActorId, actor.ActorId, "Canvas import review"));
        // This is the private, unsaved review document. Its canonical edit operation
        // preserves revision/history binding; mutating a detached snapshot would not.
        Original(() => { document.Rename(name, rename); return true; });
        var artifact = document.Snapshot;
        var intent = CanvasCreateIntent.Capture(artifact, new(destination.FolderId, destination.FolderRevision)
        { ExpectedStoreId = destination.Workspace.Configuration.StoreId });
        // Capture the currently verified pair together: Finish observes receipts on _files.
        // Review blocks refresh/navigation, and RequestAsync then owns the existing gate.
        var create = _create ?? throw new UnauthorizedAccessException("The Canvas creation owner is unavailable.");
        var files = _files ?? throw new UnauthorizedAccessException("The Canvas Files owner is unavailable.");
        await RetireImportAsync(preparation);
        await DemandImportDestinationAsync(destination, token);
        DemandRetainedImportEditor(preparation, token);
        if (!ReferenceEquals(_create, create) || !ReferenceEquals(_files, files))
            throw new UnauthorizedAccessException("The Canvas creation owner changed. Review the import again.");
        SetStatus(await RequestAsync(CanvasCreateIntent.ActionId, intent.Scopes, intent.Arguments,
            "Save “" + name + "” in " + destination.FolderName + ". The original file will stay unchanged.", async (capability, cancel) =>
            {
                await DemandImportDestinationAsync(destination, cancel);
                var committed = await Original(() => create.ExecuteAsync(intent, capability, cancel));
                await RequireOriginalOwnerAsync(destination.Workspace, destination.Workspace.Configuration.StoreId, cancel);
                var opened = await Original(() => files.OpenAsync(committed.FileId, destination.Workspace.Configuration.StoreId, cancel));
                if (opened.Artifact.ArtifactId != committed.Artifact.ArtifactId || opened.Artifact.RevisionId != committed.Artifact.RevisionId)
                    throw new InvalidOperationException("The committed Canvas copy changed before reopening. Inspect the acknowledged original in Files.");
                return new OwnerCommit(opened, committed.FileId);
            }, null, token));
    }

    private async Task CancelImportAsync()
    {
        var preparation = _importPreparation ?? throw new InvalidOperationException("There is no import review to cancel.");
        await RetireImportAsync(preparation);
        SetStatus("Import cancelled. The current Canvas and source file are unchanged.");
    }

    private Task RefreshImportOnActivationAsync(CanvasImportPreparation preparation, CancellationToken caller)
        => _originalWork.RunOriginalAsync(async token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, caller, _lifetime.Token);
            if (_busy || _closed || _preparing || _preparedClose is not null) return;
            _busy = true; RefreshBindings();
            try { await DemandOrRetireImportAsync(preparation, linked.Token); }
            finally { _busy = false; RefreshBindings(); }
        }, _lifetime.Token);

    private async Task DemandOrRetireImportAsync(CanvasImportPreparation preparation, CancellationToken token)
    {
        try { await DemandImportReviewAsync(preparation, token); }
        catch (Exception failure)
        {
            try { await RetireImportAsync(preparation); }
            catch (Exception cleanup) { throw new AggregateException("Canvas import access changed and cleanup needs recovery.", failure, cleanup); }
            throw;
        }
    }

    private async Task RefuseImportAsync(CanvasImportPreparation preparation, string reason)
    {
        // An explicit input refusal is a result of this private admission step, not a
        // failed Home request or an exemption for arbitrary source/cleanup exceptions.
        await RetireImportAsync(preparation);
        SetStatus("Import refused. " + reason + " The current Canvas is unchanged; choose another source to retry.");
    }

    private void DemandRetainedImportEditor(CanvasImportPreparation preparation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsAlive || !WriteAvailable() || _embeddedTarget is not null || _embeddedChooser ||
            _launchSurface?.IsEffectivelyVisible != true || !ReferenceEquals(_view, preparation.RetainedView) ||
            !ReferenceEquals(_opened, preparation.RetainedOpened) || _openedFile != preparation.RetainedFile ||
            !ReferenceEquals(_workspace, preparation.Destination.Workspace))
            throw new UnauthorizedAccessException("The Canvas import destination or retained editor is no longer current.");
    }

    private async Task DemandImportReviewAsync(CanvasImportPreparation preparation, CancellationToken token)
    {
        if (!ReferenceEquals(_importPreparation, preparation) || preparation.Retiring)
            throw new InvalidOperationException("This Canvas import review has retired.");
        DemandRetainedImportEditor(preparation, token);
        await DemandImportDestinationAsync(preparation.Destination, token);
        DemandRetainedImportEditor(preparation, token);
        if (!ReferenceEquals(_importPreparation, preparation) || preparation.Retiring)
            throw new InvalidOperationException("This Canvas import review has retired.");
    }

    private async Task DemandImportDestinationAsync(CanvasImportDestination destination, CancellationToken token)
    {
        var workspace = destination.Workspace;
        var storeId = workspace.Configuration.StoreId;
        await RequireOriginalOwnerAsync(workspace, storeId, token);
        var folder = await Original(() => workspace.Provider.GetAsync(destination.FolderId, token));
        if (!folder.IsSuccess || folder.Value is not { Kind: HostedItemKind.Folder } currentFolder ||
            currentFolder.CurrentRevisionId != destination.FolderRevision)
            throw new UnauthorizedAccessException("The reviewed Canvas folder changed. Cancel and review the import again.");
        // Re-resolve the original authority AFTER the folder await. The ordinary owner
        // check alone does not compare the configured app folder or its reviewed revision.
        var current = await Original(() => Get<NativeFilesWorkspaceAuthority>().GetCurrentAsync(storeId, token));
        token.ThrowIfCancellationRequested();
        if (!IsAlive || current is null || current.Actor != workspace.Actor ||
            !ReferenceEquals(current.Provider, workspace.Provider) || current.Configuration.StoreId != storeId ||
            !current.Configuration.AppFolders.TryGetValue("canvas", out var currentFolderId) || currentFolderId != destination.FolderId)
            throw new UnauthorizedAccessException("The Home actor or configured Canvas destination changed. Cancel and review the import again.");
    }

    private sealed class ImportPreviewReadiness(CanvasHostSurface owner, CanvasImportPreparation preparation) : ICuiSceneReadiness
    {
        public async ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken)
        {
            await owner.DemandImportReviewAsync(preparation, cancellationToken);
            return new(CuiSceneAvailabilityState.Ready, "CanvasImportPreview", "Unsaved imported drawing preview.");
        }
    }

    private static ImportDecoded DecodeImportedDrawing(byte[] bytes, string format, string name, CanvasPdfPages? pdf)
    {
        try
        {
            if (format == "9to1c")
            {
                try { return new(CanvasRnoteDocument.ImportCopy(bytes), null); }
                catch (Exception error) when (error is CanvasArtifactFormatException or NotSupportedException
                    or FormatException or System.Text.Json.JsonException)
                { return new(null, new InvalidDataException("This drawing is damaged or needs a newer version of Canvas.", error)); }
            }
            if (format is "png" or "jpg" or "jpeg") CuiRasterAsset.Inspect(bytes, decode: true);
            return new(pdf is null ? CanvasRnoteDocument.Import(bytes, format, name)
                : CanvasRnoteDocument.ImportPdf(bytes, pdf, name), null);
        }
        // The existing managed codec's payload/expansion validation is an explicit
        // source refusal; any acquired engine is disposed by its owning constructor.
        // Generic native ABI, runtime, IO and cleanup failures remain real faults.
        catch (InvalidDataException refused) { return new(null, refused); }
        catch (CanvasExternalImportRefusedException refused) { return new(null, refused); }
    }

    private static async Task<ImportBytes> ReadImportBytesAsync(Stream source, CanvasImportPreparation preparation, CancellationToken token)
    {
        if (!source.CanRead) return new(null, "The selected drawing is not readable.");
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            if (preparation.StopRequested) return new(null, null);
            // Read at most one byte beyond the admission limit; do not allocate an
            // unbounded caller-reported Length or materialize an oversized source.
            var remaining = MaximumImportBytes - checked((int)bytes.Length);
            var read = await source.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining + 1)), token).ConfigureAwait(false);
            if (read == 0) break;
            if (read > remaining) return new(null, "The drawing exceeds the 256 MiB import limit.");
            bytes.Write(buffer, 0, read);
        }
        if (bytes.Length == 0) return new(null, "The selected drawing is empty.");
        token.ThrowIfCancellationRequested();
        return new(bytes.ToArray(), null);
    }

    private Task RetireImportAsync(CanvasImportPreparation preparation)
    {
        if (preparation.Close is { } existing) return existing;
        preparation.Retiring = true;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actual = preparation.Close = RetireImportOriginalAsync(preparation, start.Task);
        _importRetirements.RemoveAll(task => task.IsCompletedSuccessfully);
        _importRetirements.Add(actual);
        RetainOriginalSource(actual);
        start.SetResult();
        return actual;
    }

    private async Task RetireImportOriginalAsync(CanvasImportPreparation preparation, Task start)
    {
        await start;
        var errors = new List<Exception>(); var released = true;
        // Every result-bearing task is assigned inside its original callback BEFORE
        // that finite callback can throw. Recover late handles before disposing them.
        foreach (var actual in new Task?[] { preparation.Picker, preparation.OpenRead, preparation.Read, preparation.Parse, preparation.PreviewRefresh }.OfType<Task>())
            try { await actual; } catch (Exception error) { CaptureOriginalFailure(errors, actual, error); }
        if (preparation.Files is null && preparation.Picker?.IsCompletedSuccessfully == true)
            preparation.Files = preparation.Picker.Result.ToArray();
        if (preparation.Stream is null && preparation.OpenRead?.IsCompletedSuccessfully == true)
            preparation.Stream = preparation.OpenRead.Result;
        if (preparation.Document is null && preparation.Parse?.IsCompletedSuccessfully == true)
            preparation.Document = preparation.Parse.Result.Document;
        try { Original(() => { if (ReferenceEquals(_importPreview.Content, preparation.Viewport)) _importPreview.Content = null; return true; }); }
        catch (Exception error) { errors.Add(error); released = false; }
        Task? viewportClose = null;
        if (preparation.Viewport is { } viewport)
        {
            try { _ = Original(() => viewportClose = viewport.CloseAndDrainAsync()); }
            catch (Exception error) { errors.Add(error); released = false; }
            if (viewportClose is not null)
                try { await viewportClose; } catch (Exception error) { CaptureOriginalFailure(errors, viewportClose, error); released = false; }
            else released = false;
        }
        // The native document outlives the actual viewport drain, even on cancellation.
        if (preparation.Viewport is null || viewportClose?.IsCompleted == true)
            try { Original(() => { preparation.Document?.Dispose(); return true; }); }
            catch (Exception error) { errors.Add(error); released = false; }
        Task? streamClose = null;
        if (preparation.Stream is { } stream)
        {
            try { _ = Original(() => streamClose = stream.DisposeAsync().AsTask()); }
            catch (Exception error) { errors.Add(error); released = false; }
            if (streamClose is not null)
                try { await streamClose; } catch (Exception error) { CaptureOriginalFailure(errors, streamClose, error); released = false; }
            else released = false;
        }
        foreach (var file in (preparation.Files ?? []).Distinct<IStorageFile>(ReferenceEqualityComparer.Instance))
            try { Original(() => { file.Dispose(); return true; }); }
            catch (Exception error) { errors.Add(error); released = false; }
        if (released && ReferenceEquals(_importPreparation, preparation)) _importPreparation = null;
        if (errors.Count != 0) throw new AggregateException("Canvas import sources and native preview cleanup did not drain successfully.", errors);
    }

    private async Task CloseImportOwnersAsync()
    {
        if (_importPreparation is { } preparation) _ = RetireImportAsync(preparation);
        var errors = new List<Exception>();
        foreach (var actual in _importRetirements.ToArray())
            try { await actual; } catch (Exception error) { CaptureOriginalFailure(errors, actual, error); }
        if (errors.Count != 0) throw new AggregateException("Canvas import owners require recovery.", errors);
    }
}
