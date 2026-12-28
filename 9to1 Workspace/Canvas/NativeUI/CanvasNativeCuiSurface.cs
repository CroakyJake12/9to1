using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using HavenOS.Files;

namespace HavenOS.Apps.Canvas;

/// <summary>Owning Canvas CUI over a document opened by the host's exact canonical Files proof.
/// The supplied document transfers ownership to this surface; readiness remains the shared Home policy.</summary>
public sealed class CanvasNativeCuiSurface(Func<CancellationToken, Task<CanvasRnoteDocument>> open,
    ICuiSceneReadiness readiness, CanvasNativeInkContext? ink = null,CanvasNativeEraserContext? eraser = null,
    CakeOS.Cui.Themes.CuiThemePreferenceContext? theme = null) : UserControl, IDisposable
{
    // Embedded callers keep their exact per-operation ownership contract.
    // The standalone Files host stages ordinary pointer input until Save.
    internal static readonly CakeOS.Cui.CuiEmbeddedViews Views =
        CuiRuntimeCompatibility.EmbeddedViews(typeof(CanvasCuiWorkspace));
    internal bool StageInkForSave { get; init; }
    internal Func<bool>? RequestAsk { get; init; }
    internal string CurrentTool => _tools?.Selected.ToString() ?? "";
    internal Guid? SelectedStroke => _tools?.Selected == CanvasPrimaryTool.Select ? _selection?.SelectedId : null;
    internal event EventHandler? DraftChanged;
    internal int PendingStrokes => _viewport?.InkDraft.Count ?? 0;
    internal bool IsDrawing => _ink?.IsCapturing == true;
    private bool HasDraft => PendingStrokes != 0;
    private bool _draftLocked;
    private bool CanChangeDraft => !_draftLocked && _available && !_disposed && !IsDrawing &&
        ink?.IsAvailable() == true && _ink?.HasSubmittedStroke != true &&
        _eraser?.HasSubmittedOperation != true && _selection?.HasSubmittedOperation != true;

    internal void SetReviewPending(bool reviewing)
    {
        if (_disposed || reviewing == _draftLocked) return;
        _draftLocked = reviewing;
        _tools?.RefreshCapabilities();
        _bindings?.RefreshAvailability();
    }

    internal void RefreshActions()
    {
        if (_available && !_disposed) _bindings?.RefreshAvailability();
    }

    internal void FocusDrawing()
    {
        if (_available && !_disposed && !_draftLocked) _viewport?.Focus();
    }

    internal bool UseShortcut(string key)
    {
        if (!_available || _disposed || _bindings is null || _draftLocked || IsDrawing) return false;
        var entry = CanvasToolState.Definitions.FirstOrDefault(item => item.Shortcut == key);
        if (entry is null) return false;
        var action = _bindings.DispatchAsync(entry.ToolId, null, _lifetime.Token);
        if (!action.IsCompletedSuccessfully) return false;
        _viewport?.Focus();
        return true;
    }

    internal bool TryDraftHistory(bool undo)
    {
        if (!CanChangeDraft || _viewport is null || !_viewport.InkDraft.TryHistory(undo)) return false;
        InkChanged(this, EventArgs.Empty);
        return true;
    }

    internal CanvasStrokeBatch CaptureInkSave()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!StageInkForSave || !CanChangeDraft || !HasDraft || _viewport is null ||
            ink is null || _document?.Identity != (ink.ArtifactId, ink.ArtifactRevision))
            throw new InvalidOperationException("Finish drawing before saving.");
        return _viewport.InkDraft.Capture();
    }

    private readonly CancellationTokenSource _lifetime = new();
    private readonly CanvasOriginalWorkOwner _originalWork = new();
    private CuiSceneHost? _scene;
    private Control? _floatingTools;

    // This is arranged presentation geometry only, never an editing or document
    // readiness grant. Keep the measurement with the actual authored tool owner.
    internal double? ObserveFloatingToolsTop(Visual relativeTo)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || !IsEffectivelyVisible || _scene is null) return null;
        if (_floatingTools is null || !_floatingTools.IsAttachedToVisualTree())
            _floatingTools = _scene.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(control => control.Name == "canvas-floating-tools");
        if (_floatingTools is not { IsEffectivelyVisible: true } tools ||
            tools.Bounds.Width <= 0 || tools.Bounds.Height <= 0 ||
            tools.TranslatePoint(default, relativeTo) is not { } origin || !double.IsFinite(origin.Y))
            return null;
        return origin.Y;
    }
    private CanvasCuiWorkspace? _bindings;
    private CanvasNativeViewport? _viewport;
    private CanvasRnoteDocument? _document;
    private CanvasToolState? _tools;
    private CanvasNativeInkInput? _ink;
    private CanvasNativeEraserInput? _eraser;
    private CanvasNativeSelectionInput? _selection;
    private bool _available;
    private bool _disposed;
    private bool _initialized;
    private int _operations;

    // Keep the Canvas model independent of the desktop runtime. Only local
    // tool values have a write-back path, never document or authority fields.
    private sealed class ToolBindings(CanvasCuiWorkspace workspace, CanvasNativeViewport.DrawingAids aids)
        : ICuiWritableBindingContext, INotifyPropertyChanged, ICuiActionDispatcher, ICuiActionAvailability
    {
        public bool TryGetValue(string path, out object? value) => path.StartsWith("Aid", StringComparison.Ordinal)
            ? aids.TryGet(path, out value) : workspace.TryGetValue(path, out value);
        public bool TrySetValue(string path, object? value) => path.StartsWith("Aid", StringComparison.Ordinal)
            ? aids.TrySet(path, value) : workspace.SetToolValue(path, value);
        public bool? IsActionAvailable(string command) => command.StartsWith(DrawingPrefix, StringComparison.Ordinal)
            ? aids.CanInvoke(command[DrawingPrefix.Length..]) : workspace.IsActionAvailable(command);
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            if (!command.StartsWith(DrawingPrefix, StringComparison.Ordinal))
                return workspace.DispatchAsync(command, parameter, cancellationToken);
            if (parameter is not null) throw new ArgumentException("Use the current tool settings.");
            return aids.InvokeAsync(command[DrawingPrefix.Length..], cancellationToken);
        }
        private const string DrawingPrefix = "9to1.Canvas.Aid.";
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { workspace.PropertyChanged += value; aids.OptionsChanged += value; }
            remove { workspace.PropertyChanged -= value; aids.OptionsChanged -= value; }
        }
    }

    internal bool UseInstrumentKey(Avalonia.Input.Key key) =>
        !_disposed && !_draftLocked && _available && _viewport?.Aids.UseKey(key) == true;

    public Task? OriginalCloseTask => _originalWork.OriginalCloseTask;

    public Task InitializeAsync(CancellationToken cancellationToken = default)
        => _originalWork.RunOriginalAsync(InitializeOriginalAsync, cancellationToken);
    private async Task InitializeOriginalAsync(CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized) throw new InvalidOperationException("This captured Canvas document has already been opened.");
        _initialized = true;
        Interlocked.Increment(ref _operations);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = linked.Token;
        try
        {
            if ((await _originalWork.ObserveOriginalAsync(readiness.CheckAsync(token).AsTask())).State != CuiSceneAvailabilityState.Ready)
                throw new UnauthorizedAccessException("Home cannot authorise this Canvas source.");
            _document = await _originalWork.ObserveOriginalAsync(open(token));
            token.ThrowIfCancellationRequested();
            _viewport = new CanvasNativeViewport(_document, readiness);
            var registry = new CuiControlRegistry();
            NineToOne.Web.BrowserCanonicalIcons.Register(registry);
            registry.RegisterObjectRenderer("CanvasSpatialSurface", _ => _viewport!);
            _scene = new CuiSceneHost(registry);
            if (ink is not null)
            {
                if(eraser is not null && (ink.ExpectedStoreId==Guid.Empty || ink.ExpectedStoreId!=eraser.StoreId || ink.FileId!=eraser.FileId || ink.FilesRevision!=eraser.FilesRevision))
                    throw new InvalidDataException("Pen and eraser contexts must retain the same original Files owner.");
                if (_document.Identity != (ink.ArtifactId, ink.ArtifactRevision))
                    throw new InvalidDataException("The pen context differs from the exact displayed Canvas identity/revision.");
            }
            _tools = new CanvasToolState(tool =>
                HasDraft && tool is (CanvasPrimaryTool.Select or CanvasPrimaryTool.Eraser)
                    ? CanvasToolCapability.Unavailable("Save your new strokes before editing saved ink. You can undo new strokes here.")
                    : tool == CanvasPrimaryTool.Select && _available && _selection?.IsAvailable == true
                    ? new(true, _selection.CapabilityReason)
                    : tool == CanvasPrimaryTool.Pan && _available
                    ? new(true, "Pan this view with the pointer; wheel zooms around its position. The document is unchanged.")
                    : tool == CanvasPrimaryTool.Tools && _available && !_draftLocked
                        ? new(true, "Measure distances, line up a stroke or sample the drawing.")
                    : tool == CanvasPrimaryTool.Insert && StageInkForSave && _available && ink is not null &&
                      ink.IsAvailable() && _ink?.HasSubmittedStroke != true && _eraser?.HasSubmittedOperation != true &&
                      _selection?.HasSubmittedOperation != true
                        ? new(true, "Choose a shape, then drag across your drawing.")
                    : tool == CanvasPrimaryTool.Pen && _available && ink is not null &&
                      ink.IsAvailable() && _ink?.HasSubmittedStroke != true && _eraser?.HasSubmittedOperation!=true && _selection?.HasSubmittedOperation!=true
                        ? new(true, StageInkForSave ? "Draw, then choose Save to keep your changes in Files." : "Draw a stroke to review it in Home.")
                        : tool==CanvasPrimaryTool.Eraser && _available && eraser is not null && _ink?.HasSubmittedStroke!=true && _eraser?.HasSubmittedOperation!=true && _selection?.HasSubmittedOperation!=true
                            ? eraser.Capability(_document,_tools?.EraserOptions ?? new())
                        : CanvasToolCapability.Unavailable(tool switch
                            {
                                CanvasPrimaryTool.Insert => "Open this drawing in an editable Canvas tab to insert a shape.",
                                CanvasPrimaryTool.Tools => "Finish the current change to use drawing tools.",
                                CanvasPrimaryTool.Eraser => _eraser?.Status ?? _ink?.Status ?? "The native eraser operation is unavailable.",
                                _ => _eraser?.Status ?? _ink?.Status ?? "This native tool has no current owning input operation.",
                            }),
                selection => _viewport.PanWithPrimaryButton = selection.Tool == CanvasPrimaryTool.Pan,
                eraserCapability: options => _available && eraser is not null && _ink?.HasSubmittedStroke!=true && _eraser?.HasSubmittedOperation!=true && _selection?.HasSubmittedOperation!=true
                    ? eraser.Capability(_document,options) : CanvasToolCapability.Unavailable("Finish the current request or reopen this Canvas."));
            if(eraser is not null)
            {
                _eraser=new(_viewport,_document,_tools,eraser);
                _eraser.Changed+=InkChanged;
            }
            _selection = new CanvasNativeSelectionInput(_viewport, _document, _tools, eraser,
                () => _available && !_disposed && !HasDraft && _ink?.HasSubmittedStroke != true && _eraser?.HasSubmittedOperation != true);
            _selection.Changed += InkChanged;
            _viewport.Aids.Attach(_tools, () => _available && !_disposed && !_draftLocked &&
                _ink?.HasSubmittedStroke != true && _eraser?.HasSubmittedOperation != true &&
                _selection?.HasSubmittedOperation != true);
            _bindings = new CanvasCuiWorkspace(DispatchView, CommandAvailable, _tools, _eraser, _selection)
                { RequestAsk = RequestAsk };
            _viewport.ViewChanged += ViewChanged;
            _bindings.RefreshViewZoom(_viewport.ViewZoom);
            _bindings.Refresh(_document.Snapshot, ink is null ? "Read only" : "Saved in Files",
                _document.CompatibilityReport);
            var actions = new ToolBindings(_bindings, _viewport.Aids);
            var availability = await _originalWork.ObserveOriginalAsync(_scene.ShowAsync(new("canvas", "Canvas", "Canvas", Views.LoadStateful(CanvasCuiWorkspace.WorkspaceSource),
                actions, actions, readiness)
            { ThemePreference = theme, IsPublicationCurrent = () => !_disposed && !_lifetime.IsCancellationRequested }, token));
            token.ThrowIfCancellationRequested();
            if (availability.State != CuiSceneAvailabilityState.Ready)
                throw new UnauthorizedAccessException(availability.Message);
            // Recheck the full source reference, content revision and actor after native construction.
            if ((await _originalWork.ObserveOriginalAsync(readiness.CheckAsync(token).AsTask())).State != CuiSceneAvailabilityState.Ready)
                throw new UnauthorizedAccessException("Canvas source access changed during native construction.");
            token.ThrowIfCancellationRequested();
            Content = _scene;
            if (!await _originalWork.ObserveOriginalAsync(_viewport.RefreshAsync(token))) throw new UnauthorizedAccessException("The Canvas source is unavailable.");
            _available = true;
            if (ink is not null)
            {
                _tools!.Select(CanvasPrimaryTool.Pen);
                _ink = new CanvasNativeInkInput(_viewport, _document, _tools, ink.FileId, ink.FilesRevision,
                    () => _available && !_disposed && !_draftLocked && ink.IsAvailable(), ink.RequestOperation, ink.ExpectedStoreId)
                    { StageUntilSave = StageInkForSave };
                _ink.Changed += InkChanged;
            }
            else _tools.Select(CanvasPrimaryTool.Pan);
            _bindings.RefreshAvailability();
        }
        catch
        {
            Dispose();
            throw;
        }
        finally { EndOperation(); }
    }

    /// <summary>Revalidates the captured source; stale or revoked access removes the displayed raster.</summary>
    public Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
        => _originalWork.RunOriginalAsync(RefreshOriginalAsync, cancellationToken);
    private async Task<bool> RefreshOriginalAsync(CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _viewport is null) return false;
        Interlocked.Increment(ref _operations);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            var ready = await _originalWork.ObserveOriginalAsync(_viewport.RefreshAsync(linked.Token));
            if (!ready) Dispose(); // A retired route needs a freshly opened owner scope, including its metadata.
            return ready;
        }
        catch { Dispose(); throw; }
        finally { EndOperation(); }
    }

    internal sealed record PresentationState(double Zoom, Vector Pan, CanvasRnoteInkStyle InkStyle,
        CanvasPrimaryTool Tool, CanvasRnoteInkKind ShapeKind);

    internal PresentationState? CapturePresentationState()
    {
        Dispatcher.UIThread.VerifyAccess();
        return !_available || _disposed || _viewport is null || _tools is null ? null :
            new(_viewport.ViewZoom, _viewport.ViewPan, _tools.InkStyle, _tools.Selected, _tools.ShapeKind);
    }

    internal void RestorePresentationState(PresentationState state)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_available || _disposed || _viewport is null || _tools is null) return;
        if (!_viewport.RestoreView(state.Zoom, state.Pan)) return;
        // These are transient preferences, not a grant of access or a donor revision.
        _tools.SetInkStyle(state.InkStyle);
        _tools.SetShape(state.ShapeKind);
        if (_tools.Selected != state.Tool && _tools.Capability(state.Tool).Available)
            _tools.Select(state.Tool);
    }

    internal bool CommandAvailable(CanvasWorkspaceCommandKind kind)
    {
        if (!_available || _disposed || _viewport is null) return false;
        if (kind is CanvasWorkspaceCommandKind.ZoomIn or CanvasWorkspaceCommandKind.ZoomOut or CanvasWorkspaceCommandKind.FitView)
            return !IsDrawing;
        if (kind == CanvasWorkspaceCommandKind.Export) return !HasDraft && !IsDrawing && !_draftLocked;
        if (kind is not (CanvasWorkspaceCommandKind.Undo or CanvasWorkspaceCommandKind.Redo) || !CanChangeDraft) return false;
        var undo = kind == CanvasWorkspaceCommandKind.Undo;
        if (HasDraft || _viewport.InkDraft.CanRedo)
            return undo ? HasDraft : _viewport.InkDraft.CanRedo;
        return _eraser?.CanHistory(undo ? CanvasHistoryKind.Undo : CanvasHistoryKind.Redo) == true;
    }

    private ValueTask DispatchView(CanvasWorkspaceCommand command, CancellationToken cancellationToken)
        => new(_originalWork.RunOriginalAsync(token => DispatchViewOriginalAsync(command, token), cancellationToken));
    private async Task DispatchViewOriginalAsync(CanvasWorkspaceCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_available || _disposed || _viewport is null || _document is null ||
            _document.Identity != (command.ArtifactId, command.BaseRevisionId))
            throw new InvalidOperationException("The displayed Canvas view is no longer available.");
        if (!CommandAvailable(command.Kind))
            throw new InvalidOperationException("This command is unavailable while the drawing is changing.");
        if(command.Kind is CanvasWorkspaceCommandKind.Undo or CanvasWorkspaceCommandKind.Redo)
        {
            if (TryDraftHistory(command.Kind == CanvasWorkspaceCommandKind.Undo)) return;
            if(_eraser is null || _ink?.HasSubmittedStroke==true || _selection?.HasSubmittedOperation==true)throw new NotSupportedException("History has no current owning operation.");
            await _eraser.RequestHistoryAsync(command.Kind==CanvasWorkspaceCommandKind.Undo ? CanvasHistoryKind.Undo : CanvasHistoryKind.Redo,cancellationToken);
            return;
        }
        if (command.Kind == CanvasWorkspaceCommandKind.Export)
        {
            var top = TopLevel.GetTopLevel(this) ?? throw new InvalidOperationException("Export needs a desktop window with a file picker.");
            var displayName = _document.Snapshot.DisplayName;
            using var documents = await top.StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents);
            using var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Canvas drawing",
                SuggestedStartLocation = documents,
                SuggestedFileName = string.IsNullOrWhiteSpace(displayName) ? "canvas.rnote" : displayName + ".rnote",
                DefaultExtension = "rnote", ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("Rnote drawing") { Patterns = ["*.rnote"] }],
            });
            if (file is null)
            {
                _bindings?.Refresh(_document.Snapshot, "Export cancelled. The Canvas is unchanged.", _document.CompatibilityReport);
                return;
            }
            if (_disposed || !CommandAvailable(command.Kind) ||
                _document.Identity != (command.ArtifactId, command.BaseRevisionId)) return;
            var bytes = _document.ExportRnote();
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            _bindings?.Refresh(_document.Snapshot, $"Exported Rnote drawing to {file.Name}.", _document.CompatibilityReport);
            return;
        }
        if (command.Kind == CanvasWorkspaceCommandKind.FitView) _viewport.ResetView();
        else if (command.Kind is CanvasWorkspaceCommandKind.ZoomIn or CanvasWorkspaceCommandKind.ZoomOut)
            _viewport.ZoomAt(command.Kind == CanvasWorkspaceCommandKind.ZoomIn ? 1.2 : 1 / 1.2,
                new(_viewport.Bounds.Width / 2, _viewport.Bounds.Height / 2));
        else throw new NotSupportedException("This command has no authorised owning operation.");
        return;
    }

    private void ViewChanged(object? sender, EventArgs args)
    { if (!_disposed && _viewport is not null) _bindings?.RefreshViewZoom(_viewport.ViewZoom); }

    private void InkChanged(object? sender, EventArgs args)
    {
        if (_disposed) return;
        _tools?.RefreshCapabilities();
        _bindings?.RefreshAvailability();
        if (StageInkForSave && sender is CanvasNativeInkInput or CanvasNativeCuiSurface)
            DraftChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EndOperation()
    {
        Interlocked.Decrement(ref _operations);
    }

    public Task CloseAndDrainAsync()
    {
        if (!Dispatcher.UIThread.CheckAccess()) return Dispatcher.UIThread.InvokeAsync(CloseAndDrainAsync);
        _disposed = true; _available = false; DraftChanged = null;
        return _originalWork.CloseAndDrainAsync(CloseOriginalChildrenAsync);
    }
    private async Task CloseOriginalChildrenAsync()
    {
        var errors = new List<Exception>();
        try { _lifetime.Cancel(); } catch (Exception error) { errors.Add(error); }
        var children = new List<Task>();
        try { if (_selection is not null) { _selection.Changed -= InkChanged; children.Add(_selection.CloseAndDrainAsync()); } }
        catch (Exception error) { errors.Add(error); }
        try { if (_ink is not null) { _ink.Changed -= InkChanged; children.Add(_ink.CloseAndDrainAsync()); } }
        catch (Exception error) { errors.Add(error); }
        try { if (_eraser is not null) { _eraser.Changed -= InkChanged; children.Add(_eraser.CloseAndDrainAsync()); } }
        catch (Exception error) { errors.Add(error); }
        try { if (_viewport is not null) { _viewport.ViewChanged -= ViewChanged; children.Add(_viewport.CloseAndDrainAsync()); } }
        catch (Exception error) { errors.Add(error); }
        foreach (var actual in children)
            try { await actual; } catch (Exception error) { errors.Add((Exception?)actual.Exception ?? error); }
        try { _tools?.Dispose(); } catch (Exception error) { errors.Add(error); }
        Task? sceneClose = null;
        try { if (_scene is not null) { sceneClose = _scene.CloseOriginalAsync(); await sceneClose; } }
        catch (Exception error) { errors.Add((Exception?)sceneClose?.Exception ?? error); }
        try { Content = null; } catch (Exception error) { errors.Add(error); }
        try { _bindings?.Dispose(); } catch (Exception error) { errors.Add(error); }
        // No original input/render callback can still borrow this document after child joins.
        try { _document?.Dispose(); } catch (Exception error) { errors.Add(error); }
        try { _lifetime.Dispose(); } catch (Exception error) { errors.Add(error); }
        if (errors.Count != 0) throw new AggregateException("Canvas surface callbacks and native children did not drain.", errors);
    }
    public void Dispose() { _ = CloseAndDrainAsync(); }
}
