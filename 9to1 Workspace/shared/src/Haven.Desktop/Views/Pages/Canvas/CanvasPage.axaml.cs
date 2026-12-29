using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.HavenUI.Backend;

namespace Haven.Desktop.Views.Pages.Canvas;

public sealed partial class CanvasPage : UserControl, IDisposable
{
    private const string NativeExtension = ".haven-notes.json";
    private readonly HavenEventBus _bus;
    private readonly INotesRepository _repository;
    private readonly INotesImportExportService _formats;
    private readonly CanvasHavenScene _route;
    private readonly DispatcherTimer _autosaveTimer;
    private IReadOnlyList<NotesDocumentSummary> _documents = [];
    private CanvasInteractionController? _controller;
    private int _documentIndex;
    private int _saveRunning;
    private bool _initialized;
    private bool _busy;
    private bool _dirty;
    private bool _disposed;
    private long _editGeneration;
    private CancellationTokenSource? _pickerLifetime;

    public CanvasPage(HavenEventBus bus, INotesRepository repository, INotesImportExportService formats, UserPreferencesService preferences)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus)); _repository = repository ?? throw new ArgumentNullException(nameof(repository)); _formats = formats ?? throw new ArgumentNullException(nameof(formats));
        InitializeComponent(); _route = new CanvasHavenScene(); Scene.Root = _route.Root; InitializeRecovery(preferences);
        _route.PreviousRequested += OnPreviousRequested; _route.NextRequested += OnNextRequested; _route.NewRequested += OnNewRequested; _route.SaveRequested += OnSaveRequested; _route.ImportRequested += OnImportRequested; _route.ExportRequested += OnExportRequested; _route.UndoRequested += OnUndoRequested; _route.RedoRequested += OnRedoRequested; _route.ToolRequested += OnToolRequested; _route.DeleteRequested += OnDeleteRequested; _route.BringFrontRequested += OnBringFrontRequested; _route.SendBackRequested += OnSendBackRequested; _route.GroupRequested += OnGroupRequested; _route.UngroupRequested += OnUngroupRequested; _route.ResetViewRequested += OnResetViewRequested; _route.TitleChanged += OnTitleChanged; _route.ObjectTextChanged += OnObjectTextChanged; _route.XChanged += value => OnPositionChanged(value, true); _route.YChanged += value => OnPositionChanged(value, false); _route.WidthChanged += value => OnSizeChanged(value, true); _route.HeightChanged += value => OnSizeChanged(value, false); _route.RotationChanged += OnRotationChanged; _route.LockChanged += OnLockChanged; _route.ZoomChanged += OnZoomChanged; _route.InfiniteChanged += OnInfiniteChanged; _route.PenWidthChanged += value => { if (_controller is not null) _controller.PenWidth = value; };
        _route.SurfaceChanged += OnSurfaceChanged;
        _route.SurfaceSelectionChanged += OnSurfaceSelectionChanged;
        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; _autosaveTimer.Tick += OnAutosaveTick; Loaded += OnLoaded; DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    public NotesDocument? Document { get; private set; } public NotesCanvasData? Board => _controller?.Board; public bool IsDirty => _dirty; internal CanvasHavenScene Route => _route; internal HavenSceneControl SceneHost => Scene; internal Haven.UI.Components.Page SceneRoot => _route.Root; internal CanvasInteractionController? Controller => _controller;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized || _disposed) return; _initialized = true; SetBusy(true);
        try { await RefreshDocumentsAsync(cancellationToken); if (_documents.Count == 0) await CreateDocumentAsync(cancellationToken); else await OpenDocumentAtAsync(0, cancellationToken, false); _autosaveTimer.Start(); _bus.Fire("Canvas.Opened"); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { _initialized = false; throw; } catch (Exception ex) { _initialized = false; _route.SetStatus("Couldn’t open local canvases: " + ex.Message); } finally { SetBusy(false); }
    }

    public async Task<bool> SaveAsync(string reason = "Manual save", CancellationToken cancellationToken = default)
    {
        if (Document is null || (!_dirty && !Document.Recovery.HasUnsavedRecovery)) return true; if (Interlocked.Exchange(ref _saveRunning, 1) != 0) return false;
        try { SyncBoardReference(); if (string.IsNullOrWhiteSpace(Document.Title)) Document.Title = "Untitled canvas"; var result = await _repository.SaveAsync(Document, reason, cancellationToken); Document.Version = result.Version; Document.Recovery.HasUnsavedRecovery = false; _dirty = false; await RefreshDocumentsAsync(cancellationToken); _documentIndex = IndexOf(Document.Id); RefreshScene(); _route.SetStatus($"Saved locally at {result.SavedAt.LocalDateTime:t} · v{result.Version}"); _bus.Fire("Canvas.Saved"); return true; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; } catch (Exception ex) { _route.SetStatus("Couldn’t save this canvas: " + ex.Message); return false; } finally { Interlocked.Exchange(ref _saveRunning, 0); }
    }

    internal Task<bool> ImportFromPathAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return ImportDocumentAsync(token => _formats.ImportAsync(path, token), Path.GetFileName(path), cancellationToken);
    }

    // Path and selected-stream imports use the SAME existing Notes import and verified
    // repository publication. The chooser grants no authority beyond its selected file.
    private async Task<bool> ImportDocumentAsync(Func<CancellationToken, Task<NotesDocument>> read,
        string sourceName, CancellationToken token, Func<bool>? pickerCurrent = null)
    {
        var original = Document;
        var generation = _editGeneration;
        var expectedVersion = original?.Version;
        bool OwnerCurrent() => !_disposed && (pickerCurrent?.Invoke() ?? true) && ReferenceEquals(Document, original);
        bool EditorCurrent() => OwnerCurrent() && original?.Version == expectedVersion &&
            _editGeneration == generation && !_dirty && Volatile.Read(ref _saveRunning) == 0;
        bool RefuseChanged()
        {
            if (OwnerCurrent()) _route.SetStatus("This canvas changed during import. Save it and choose the file again.");
            return false;
        }
        var committed = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!OwnerCurrent()) return false;
            // The old editor's existing save is not a read of the selected file. Let its
            // admitted receipt settle normally even if this picker is retired meanwhile.
            if (original is not null && _dirty && !await SaveAsync("Autosave before import",
                    pickerCurrent is null ? token : CancellationToken.None)) return false;
            expectedVersion = original?.Version;
            if (OwnerCurrent() && _editGeneration != generation)
            {
                // An edit arrived while the pre-import save was awaiting its actual receipt.
                // Keep the current draft dirty; never switch away from it on that receipt.
                _dirty = true;
                return RefuseChanged();
            }
            token.ThrowIfCancellationRequested();
            if (!EditorCurrent()) return RefuseChanged();
            var imported = await read(token);
            token.ThrowIfCancellationRequested();
            if (!EditorCurrent()) return RefuseChanged();
            if (!CanvasDocumentModel.IsCanvasDocument(imported))
            { _route.SetStatus("That file is a Notes document, but it is not a 9to1 Canvas board."); return false; }
            var save = await _repository.SaveAsync(imported, "Imported Canvas board", token);
            if (save.DocumentId != imported.Id || save.Version < 1)
                throw new IOException("The original Notes owner returned an unconfirmed copy identity; inspect the library before retrying.");
            committed = true; // Do not mistake a later detached view or failed refresh for a refused write.
            imported.Version = save.Version;
            if (token.IsCancellationRequested || !EditorCurrent())
            {
                if (OwnerCurrent()) _route.SetStatus("Imported a new local Canvas. Your current canvas changed; open the copy from the library.");
                return true;
            }
            await RefreshDocumentsAsync(token, EditorCurrent);
            if (!EditorCurrent())
            {
                if (OwnerCurrent()) _route.SetStatus("Imported a new local Canvas. Your current canvas changed; open the copy from the library.");
                return true;
            }
            SetDocument(imported, IndexOf(imported.Id));
            _route.SetStatus(save.PostCommitWarning is null ? "Imported " + sourceName : "Imported " + sourceName + " · " + save.PostCommitWarning);
            return true;
        }
        catch (OperationCanceledException) when (committed) { return true; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (OwnerCurrent()) _route.SetStatus(committed
                ? "The Canvas copy was saved, but could not be opened. Refresh the library: " + ex.Message
                : "Couldn’t import this canvas: " + ex.Message);
            return committed;
        }
    }

    internal async Task<bool> ExportToPathAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path); if (Document is null) return false; if (_dirty && !await SaveAsync("Save before export", cancellationToken)) return false;
        try { cancellationToken.ThrowIfCancellationRequested(); SyncBoardReference(); await _formats.ExportAsync(Document, path, cancellationToken); _route.SetStatus("Exported native Canvas board · " + Path.GetFileName(path)); return true; } catch (Exception ex) when (ex is not OperationCanceledException) { _route.SetStatus("Couldn’t export this canvas: " + ex.Message); return false; }
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e) => await InitializeAsync();
    private async void OnDetachedFromVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e) { _pickerLifetime?.Cancel(); _autosaveTimer.Stop(); ReleaseInteractionForPersistence(); if (_dirty) await SaveAsync("Autosave on leaving Canvas"); }
    private async void OnAutosaveTick(object? sender, EventArgs e) { if (!_disposed && _dirty && !_busy) await SaveAsync("Autosave"); }
    private async void OnNewRequested(object? sender, EventArgs e) => await RunBusyAsync(() => CreateDocumentAsync(CancellationToken.None), "create a canvas");
    private async void OnPreviousRequested(object? sender, EventArgs e) => await RunBusyAsync(() => MoveAsync(-1), "open the previous canvas");
    private async void OnNextRequested(object? sender, EventArgs e) => await RunBusyAsync(() => MoveAsync(1), "open the next canvas");
    private async void OnSaveRequested(object? sender, EventArgs e) => await SaveAsync();
    private async void OnImportRequested(object? sender, EventArgs e) => await RunBusyAsync(PickImportAsync, "import a canvas");
    private async void OnExportRequested(object? sender, EventArgs e) => await RunBusyAsync(PickExportAsync, "export a canvas");
    private void OnUndoRequested(object? sender, EventArgs e) { if (_controller?.Undo() == true) { SyncBoardReference(); MarkDirty(); RefreshScene(); } }
    private void OnRedoRequested(object? sender, EventArgs e) { if (_controller?.Redo() == true) { SyncBoardReference(); MarkDirty(); RefreshScene(); } }
    private void OnToolRequested(CanvasTool tool) { if (_controller is null) return; _controller.Tool = tool; RefreshScene(); }
    private void OnDeleteRequested(object? sender, EventArgs e) { if (_controller?.DeleteSelection() == true) { MarkDirty(); RefreshScene(); } }
    private void OnBringFrontRequested(object? sender, EventArgs e) { if (_controller?.BringSelectionToFront() == true) { MarkDirty(); RefreshScene(); } }
    private void OnSendBackRequested(object? sender, EventArgs e) { if (_controller?.SendSelectionToBack() == true) { MarkDirty(); RefreshScene(); } }
    private void OnUngroupRequested(object? sender, EventArgs e) { if (_controller?.UngroupSelection() == true) { MarkDirty(); RefreshScene(); } }
    private void OnResetViewRequested(object? sender, EventArgs e) { if (_controller is null) return; _controller.ResetView(); MarkDirty(); RefreshScene(); }
    private void OnGroupRequested(object? sender, EventArgs e) { if (_controller?.GroupSelection() is not null) { MarkDirty(); RefreshScene(); } }
    private void OnTitleChanged(string title) { if (Document is null || Document.Title == title) return; Document.Title = title; MarkDirty(); }
    private void OnObjectTextChanged(string text) { if (_controller?.UpdateSelectedText(text) == true) { MarkDirty(); RefreshScene(); } }
    private void OnPositionChanged(double value, bool x) { if (_controller?.SelectedObject is not { } selected) return; if (_controller.MoveSelected(x ? value : selected.X, x ? selected.Y : value)) { MarkDirty(); RefreshScene(); } }
    private void OnSizeChanged(double value, bool width) { if (_controller?.SelectedObject is not { } selected) return; if (_controller.ResizeSelected(width ? value : selected.Width, width ? selected.Height : value)) { MarkDirty(); RefreshScene(); } }
    private void OnRotationChanged(double value) { if (_controller?.RotateSelected(value) == true) { MarkDirty(); RefreshScene(); } }
    private void OnLockChanged(bool value) { if (_controller?.SetSelectedLocked(value) == true) { MarkDirty(); RefreshScene(); } }
    private void OnZoomChanged(double value) { if (_controller is null || Math.Abs(_controller.Board.Zoom - value) < .0001) return; _controller.SetZoom(value); MarkDirty(); RefreshScene(); }
    private void OnInfiniteChanged(bool value) { if (_controller is null || _controller.Board.Infinite == value) return; _controller.SetInfinite(value); MarkDirty(); RefreshScene(); }
    private void OnSurfaceChanged(object? sender, EventArgs e) { if (_controller is null) return; SyncBoardReference(); MarkDirty(); _route.RefreshSurfaceMetadata(_controller); }
    private void OnSurfaceSelectionChanged(object? sender, EventArgs e) { if (_controller is null) return; _route.RefreshSurfaceMetadata(_controller); }

    private async Task CreateDocumentAsync(CancellationToken cancellationToken) { if (Document is not null && _dirty && !await SaveAsync("Autosave before creating canvas", cancellationToken)) return; var document = CanvasDocumentModel.Create(); var result = await _repository.SaveAsync(document, "Canvas created", cancellationToken); document.Version = result.Version; await RefreshDocumentsAsync(cancellationToken); SetDocument(document, IndexOf(document.Id)); _route.SetStatus("Created a new local Canvas board."); }
    private async Task MoveAsync(int offset) { if (_documents.Count <= 1) return; var next = (_documentIndex + offset + _documents.Count) % _documents.Count; await OpenDocumentAtAsync(next, CancellationToken.None, true); }
    private async Task OpenDocumentAtAsync(int index, CancellationToken cancellationToken, bool saveBeforeSwitch) { if (_documents.Count == 0) return; if (saveBeforeSwitch && _dirty && !await SaveAsync("Autosave before switching canvas", cancellationToken)) return; index = Math.Clamp(index, 0, _documents.Count - 1); var loaded = await _repository.LoadAsync(_documents[index].Id, cancellationToken); if (loaded is null || !CanvasDocumentModel.IsCanvasDocument(loaded)) { await RefreshDocumentsAsync(cancellationToken); _route.SetStatus("That local Canvas board no longer exists."); return; } SetDocument(loaded, index); _route.SetStatus(loaded.Recovery.HasUnsavedRecovery ? "Recovered the last valid local Canvas version. Review it, then save to confirm recovery." : "Saved locally · autosave is on"); }
    private void SetDocument(NotesDocument document, int index) => SetRecoveryDocument(document, index);
    private async Task RefreshDocumentsAsync(CancellationToken cancellationToken, Func<bool>? publish = null) { var summaries = await _repository.ListAsync(cancellationToken); var canvases = new List<NotesDocumentSummary>(); foreach (var summary in summaries) { var document = await _repository.LoadAsync(summary.Id, cancellationToken); if (CanvasDocumentModel.IsCanvasDocument(document)) canvases.Add(summary); } if (publish?.Invoke() ?? true) _documents = canvases; }
    private int IndexOf(Guid id) { for (var i = 0; i < _documents.Count; i++) if (_documents[i].Id == id) return i; return 0; }
    private void SyncBoardReference() { if (Document is not null && _controller is not null) CanvasDocumentModel.ReplaceBoard(Document, _controller.Board, _boardIndex); }
    private void MarkDirty() { if (Document is null) return; ++_editGeneration; Document.UpdatedAt = DateTimeOffset.UtcNow; _dirty = true; _route.SetStatus("Unsaved Canvas changes · autosave is on"); }
    private void RefreshScene() { if (Document is null || _controller is null) return; SyncBoardReference(); _route.SetControllerDocument(Document, _controller, _documentIndex, _documents.Count, _controller.History.CanUndo, _controller.History.CanRedo); RefreshRecoveryChrome(); }
    private void SetBusy(bool busy) { _busy = busy; _route.SetBusy(busy); _route.SetRecoveryBusy(busy); }
    private async Task RunBusyAsync(Func<Task> action, string description) { if (_busy || _disposed) return; SetBusy(true); try { await action(); } catch (Exception ex) { if (!_disposed) _route.SetStatus($"Couldn’t {description}: {ex.Message}"); } finally { if (!_disposed) SetBusy(false); } }

    private bool IsPickerCurrent(CancellationTokenSource picker, TopLevel top, NotesDocument? original) =>
        !_disposed && !picker.IsCancellationRequested && ReferenceEquals(_pickerLifetime, picker) &&
        ReferenceEquals(TopLevel.GetTopLevel(this), top) && ReferenceEquals(Document, original);

    private async Task PickImportAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null || top.StorageProvider is not { CanOpen: true } storage)
        { _route.SetStatus("Import isn’t available from this platform surface."); return; }
        if (_pickerLifetime is not null) return;
        using var picker = new CancellationTokenSource();
        _pickerLifetime = picker;
        var original = Document;
        bool Current() => IsPickerCurrent(picker, top, original);
        IReadOnlyList<IStorageFile> files = [];
        bool? previousSceneEnabled = null;
        try
        {
            files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import 9to1 Canvas board", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("9to1 Canvas") { Patterns = ["*.haven-notes.json", "*.json"] }]
            });
            if (!Current() || files.Count == 0) return;
            if (files.Count != 1) { _route.SetStatus("Choose one native Canvas JSON file."); return; }
            var file = files[0];
            var name = file.Name;
            if (string.IsNullOrWhiteSpace(name) || name.Length > 1024 || name.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0 ||
                !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            { _route.SetStatus("Choose a native Canvas JSON file."); return; }
            var local = file.TryGetLocalPath();
            Func<CancellationToken, Task<NotesDocument>> read;
            if (!string.IsNullOrWhiteSpace(local)) read = token => _formats.ImportAsync(local, token);
            else if (_formats is INotesNativeStreamImportService native)
                read = async token =>
                {
                    token.ThrowIfCancellationRequested();
                    await using var source = await file.OpenReadAsync();
                    token.ThrowIfCancellationRequested();
                    if (!Current()) throw new OperationCanceledException("The original Canvas picker is no longer current.");
                    return await native.ImportNativeAsync(source, name, token);
                };
            else
            { _route.SetStatus("The original Notes import owner does not support this selected file stream."); return; }
            // The original busy toolbar alone does not block pointer drawing on the old
            // native surface. Release its existing retained gesture before the dirty save,
            // then prevent new editor input until this actual selected-file operation settles.
            ReleaseInteractionForPersistence();
            previousSceneEnabled = Scene.IsEnabled;
            Scene.IsEnabled = false;
            await ImportDocumentAsync(read, name, picker.Token, Current);
        }
        catch (OperationCanceledException) when (!Current()) { }
        finally
        {
            EndPicker(picker, previousSceneEnabled);
            foreach (var file in files) file.Dispose();
        }
    }

    private void EndPicker(CancellationTokenSource picker, bool? previousSceneEnabled)
    {
        if (!ReferenceEquals(_pickerLifetime, picker)) return;
        _pickerLifetime = null;
        if (!_disposed && previousSceneEnabled is { } enabled) Scene.IsEnabled = enabled;
    }

    private async Task PickExportAsync()
    {
        if (Document is not { } original) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null || top.StorageProvider is not { CanSave: true } storage)
        { _route.SetStatus("Export isn’t available from this platform surface."); return; }
        if (_pickerLifetime is not null) return;
        using var picker = new CancellationTokenSource();
        _pickerLifetime = picker;
        bool Current() => IsPickerCurrent(picker, top, original);
        bool? previousSceneEnabled = null;
        try
        {
            using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export 9to1 Canvas board", SuggestedFileName = Sanitize(original.Title) + NativeExtension,
                DefaultExtension = "json", FileTypeChoices = [new FilePickerFileType("9to1 Canvas") { Patterns = ["*.haven-notes.json"] }],
                ShowOverwritePrompt = true
            });
            if (file is null || !Current()) return;
            var local = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(local))
            {
                // The generic storage file supplies no create-only or atomic replacement
                // receipt; on Android its output stream truncates on open. Never open it.
                _route.SetStatus("This destination cannot guarantee a safe native Canvas export. Choose a local file path; no document bytes were written here.");
                return;
            }
            ReleaseInteractionForPersistence();
            previousSceneEnabled = Scene.IsEnabled;
            Scene.IsEnabled = false;
            await ExportToPathAsync(local, picker.Token);
        }
        catch (OperationCanceledException) when (!Current()) { }
        finally { EndPicker(picker, previousSceneEnabled); }
    }
    private static string Sanitize(string title) { var value = string.IsNullOrWhiteSpace(title) ? "Untitled canvas" : title.Trim(); foreach (var invalid in Path.GetInvalidFileNameChars()) value = value.Replace(invalid, '_'); return value; }

    public void Dispose() { if (_disposed) return; _pickerLifetime?.Cancel(); ReleaseInteractionForPersistence(); _disposed = true; _autosaveTimer.Stop(); _autosaveTimer.Tick -= OnAutosaveTick; Loaded -= OnLoaded; DetachedFromVisualTree -= OnDetachedFromVisualTree; UnwireRecovery(); _route.Dispose(); }
}
