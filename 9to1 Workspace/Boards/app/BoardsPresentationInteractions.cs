using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Apps.Boards.Contract;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Data.RecordsUI;
using System.Collections.Concurrent;

namespace CakeOS.Apps.Boards.App;

/// <summary>Shared native pointer owner for standalone and embedded Boards surfaces.</summary>
public sealed class BoardInkInteractionController : IDisposable
{
    private readonly Panel _overlay;
    private readonly Control? _viewport;
    private readonly BoardsViewModel _viewModel;
    private bool _drawing;
    private bool _disposed;
    private readonly List<(double X, double Y, double Pressure)> _points = [];
    private readonly ConcurrentDictionary<Task, byte> _operations = new();
    private readonly SemaphoreSlim _renderGate = new(1, 1);
    private string? _drawingPageId;
    private double _drawingZoom = 1, _drawingPanX, _drawingPanY, _drawingWidth = 2.5;
    private string _drawingColor = "#FF111111", _drawingTool = "Pen";
    private bool _erasing;
    private string? _erasingPageId;
    private double _erasingZoom = 1, _erasingPanX, _erasingPanY;
    private Point _lastErasePoint = new(double.NaN, double.NaN);
    private int _eraseInFlight;
    private readonly EventHandler<PointerPressedEventArgs> _pressed;
    private readonly EventHandler<PointerEventArgs> _moved;
    private readonly EventHandler<PointerReleasedEventArgs> _released;
    private readonly EventHandler<SizeChangedEventArgs> _resized;
    private IPointer? _capturedPointer;

    public BoardInkInteractionController(Panel overlay, BoardsViewModel viewModel)
    {
        _overlay = overlay ?? throw new ArgumentNullException(nameof(overlay));
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        // An empty page should accept writing anywhere in the visible editor.
        _viewport = overlay.GetVisualAncestors().OfType<Control>()
            .FirstOrDefault(control => AutomationProperties.GetAutomationId(control) == "EditorScroll" || control.Name == "EditorScroll");
        if (_viewport is not null)
        {
            _viewport.SizeChanged += OnViewportResized;
            _overlay.MinHeight = _viewport.Bounds.Height;
        }
        _pressed = OnPointerPressed;
        _moved = OnPointerMoved;
        _released = OnPointerReleased;
        _resized = (_, _) => Track(RenderAsync());
        _overlay.PointerPressed += _pressed;
        _overlay.PointerMoved += _moved;
        _overlay.PointerReleased += _released;
        _overlay.PointerCaptureLost += OnCaptureLost;
        _overlay.SizeChanged += _resized;
        _viewModel.InkViewChanged += RefreshInkView;
    }

    private void RefreshInkView() => Track(RenderAsync());

    private void OnViewportResized(object? sender, SizeChangedEventArgs e) => Track(RenderAsync());

    private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _capturedPointer)) return;
        _capturedPointer = null;
        _drawing = _erasing = false;
        _drawingPageId = _erasingPageId = null;
        _points.Clear();
        Track(RenderAsync());
    }

    public async Task RenderAsync()
    {
        if (_disposed) return;
        await _renderGate.WaitAsync().ConfigureAwait(true);
        try
        {
            while (!_disposed)
            {
                var pageId = _viewModel.SelectedPageId;
                var panX = _viewModel.InkPanX;
                var panY = _viewModel.InkPanY;
                var zoom = _viewModel.InkZoom;
                var strokes = await _viewModel.GetInkStrokesAsync(pageId).ConfigureAwait(true);
                if (_disposed) return;
                if (!string.Equals(pageId, _viewModel.SelectedPageId, StringComparison.Ordinal) ||
                    panX != _viewModel.InkPanX || panY != _viewModel.InkPanY || zoom != _viewModel.InkZoom)
                    continue;

                _overlay.Children.Clear();
                var canDraw = _viewModel.IsDrawMode && _viewModel.CanEdit && _viewModel.IsEditMode;
                CuiPropertyPresentation.Set(_overlay, "IsHitTestVisible", canDraw, CuiPropertyLevel.Instance, "Boards drawing input");
                CuiPropertyPresentation.Set(_overlay, "Focusable", canDraw, CuiPropertyLevel.Instance, "Boards drawing input");
                // An empty absolute panel with no fill is not a hit-test target, so pen presses
                // fell through to the text underneath and Draw looked dead. A transparent fill
                // makes the sized layer receive them while Draw is on.
                _overlay.Background = canDraw ? Brushes.Transparent : null;
                AutomationProperties.SetName(_overlay, "Page drawing layer");

                BoardInkOverlayRenderer.FitPage(_overlay, strokes, panX, panY, zoom, _viewport?.Bounds.Height ?? 0);
                foreach (var stroke in strokes)
                {
                    if (stroke.Points.Count == 0) continue;
                    stroke.Selected &= canDraw && _viewModel.InkTool == "Select";
                    BoardInkOverlayRenderer.AddRenderedStroke(_overlay, stroke, panX, panY, zoom);
                }
                // Saving the previous symbol can finish during the next stroke.
                if (canDraw && _drawing && pageId == _drawingPageId)
                    RenderLiveStroke();
                return;
            }
        }
        finally { _renderGate.Release(); }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_disposed || _capturedPointer is not null || !_viewModel.CanEdit ||
            !_viewModel.IsEditMode || !_viewModel.IsDrawMode) return;
        if (e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(_overlay).Properties.IsLeftButtonPressed) return;
        var pageId = _viewModel.SelectedPageId;
        var location = ToInkCoordinates(e.GetPosition(_overlay), _viewModel.InkPanX, _viewModel.InkPanY, _viewModel.InkZoom);
        _overlay.Focus(NavigationMethod.Pointer);
        if (string.Equals(_viewModel.InkTool, "Eraser", StringComparison.OrdinalIgnoreCase))
        {
            _erasing = true;
            _erasingPageId = pageId;
            _erasingZoom = _viewModel.InkZoom;
            _erasingPanX = _viewModel.InkPanX;
            _erasingPanY = _viewModel.InkPanY;
            _capturedPointer = e.Pointer;
            e.Pointer.Capture(_overlay);
            _lastErasePoint = new Point(double.NaN, double.NaN);
            Track(EraseAtAsync(pageId, location.X, location.Y));
            e.Handled = true;
            return;
        }
        if (string.Equals(_viewModel.InkTool, "Select", StringComparison.OrdinalIgnoreCase))
        {
            Track(SelectInkAtAsync(pageId, location.X, location.Y, e.KeyModifiers.HasFlag(KeyModifiers.Shift)));
            e.Handled = true;
            return;
        }
        _drawing = true;
        _drawingPageId = pageId;
        _drawingZoom = _viewModel.InkZoom;
        _drawingPanX = _viewModel.InkPanX;
        _drawingPanY = _viewModel.InkPanY;
        _drawingWidth = _viewModel.InkWidth;
        _drawingColor = _viewModel.InkColor;
        _drawingTool = _viewModel.InkTool;
        _points.Clear();
        var ink = ToInkCoordinates(e.GetPosition(_overlay), _drawingPanX, _drawingPanY, _drawingZoom);
        _points.Add((ink.X, ink.Y, ReadPressure(e, _overlay)));
        _capturedPointer = e.Pointer;
        e.Pointer.Capture(_overlay);
        RenderLiveStroke();
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_disposed || !ReferenceEquals(e.Pointer, _capturedPointer)) return;
        if (_erasing)
        {
            // The owner drags the eraser across ink; a press-only hit test erased nothing unless
            // the first sample landed exactly on a stored point. Erase continuously along the
            // drag path, in the page's own ink space.
            if (_erasingPageId is null) return;
            var ink = ToInkCoordinates(e.GetPosition(_overlay), _erasingPanX, _erasingPanY, _erasingZoom);
            if (!double.IsNaN(_lastErasePoint.X) &&
                Math.Abs(ink.X - _lastErasePoint.X) < 1 && Math.Abs(ink.Y - _lastErasePoint.Y) < 1)
            {
                e.Handled = true;
                return;
            }
            _lastErasePoint = ink;
            Track(EraseAtAsync(_erasingPageId, ink.X, ink.Y));
            e.Handled = true;
            return;
        }
        if (!_drawing || _disposed) return;
        var ink2 = ToInkCoordinates(e.GetPosition(_overlay), _drawingPanX, _drawingPanY, _drawingZoom);
        _points.Add((ink2.X, ink2.Y, ReadPressure(e, _overlay)));
        RenderLiveStroke();
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_disposed || !ReferenceEquals(e.Pointer, _capturedPointer)) return;
        // Releasing capture also raises PointerCaptureLost synchronously.
        _capturedPointer = null;
        if (_erasing)
        {
            _erasing = false;
            _erasingPageId = null;
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }
        if (!_drawing) return;
        _drawing = false;
        var pageId = _drawingPageId;
        _drawingPageId = null;
        var end = ToInkCoordinates(e.GetPosition(_overlay), _drawingPanX, _drawingPanY, _drawingZoom);
        e.Pointer.Capture(null);
        if (pageId is not null && pageId == _viewModel.SelectedPageId &&
            _viewModel.IsDrawMode && _viewModel.CanEdit && _viewModel.IsEditMode)
        {
            // A fast minus sign may only deliver a press and a release.
            var last = _points[^1];
            if (last.X != end.X || last.Y != end.Y)
                _points.Add((end.X, end.Y, last.Pressure));
            Track(CommitStrokeAsync(pageId, _points.ToArray(), _drawingWidth, _drawingColor, _drawingTool));
        }
        else Track(RenderAsync());
        e.Handled = true;
    }

    private void RenderLiveStroke()
    {
        foreach (var preview in _overlay.Children.Where(child => Equals(child.Tag, "live-ink")).ToArray())
            _overlay.Children.Remove(preview);
        if (_points.Count == 0) return;
        // Leave room for drawing beyond the last visible block.
        var lowest = _points.Max(point => point.Y * _drawingZoom + _drawingPanY) + _drawingWidth + 48;
        BoardInkOverlayRenderer.ApplyOverlayExtent(_overlay, Math.Max(_overlay.MinHeight, lowest), _viewport?.Bounds.Height ?? 0);
        if (_points.Count == 1)
        {
            var point = ToOverlayCoordinates(_points[0].X, _points[0].Y, _drawingPanX, _drawingPanY, _drawingZoom);
            var diameter = Math.Clamp(_drawingWidth * _points[0].Pressure, 1, 48);
            BoardInkOverlayRenderer.AddLiveDot(_overlay, point, diameter, BrushForInk(_drawingColor));
            return;
        }
        if (_points.Count < 2) return;
        BoardInkOverlayRenderer.AddLiveStroke(_overlay,
            _points.Select(point => ToOverlayCoordinates(point.X, point.Y, _drawingPanX, _drawingPanY, _drawingZoom)).ToArray(),
            BrushForInk(_drawingColor), Math.Clamp(_drawingWidth, 1, 32),
            string.Equals(_drawingTool, "Highlighter", StringComparison.OrdinalIgnoreCase) ? 0.42 : 1);
    }

    private async Task CommitStrokeAsync(string pageId, IReadOnlyList<(double X, double Y, double Pressure)> points,
        double width, string color, string tool)
    {
        try { await _viewModel.CommitInkStrokeAsync(pageId, points, width, color, tool).ConfigureAwait(true); }
        catch (Exception error)
        {
            _viewModel.ReportInkCommitFailure(error.Message);
        }
        await RenderAsync().ConfigureAwait(true);
    }

    private async Task EraseAtAsync(string pageId, double x, double y)
    {
        // A drag raises many move events; the contract erase merges the whole document each
        // time, so coalesce to one follow-up pass and ignore points that barely moved.
        if (Interlocked.CompareExchange(ref _eraseInFlight, 1, 0) != 0)
        {
            _pendingErase = (pageId, x, y);
            return;
        }
        try
        {
            do
            {
                _pendingErase = null;
                await EraseOnceAsync(pageId, x, y).ConfigureAwait(true);
                if (_pendingErase is not { } next) break;
                (pageId, x, y) = next;
            }
            while (true);
        }
        finally { Interlocked.Exchange(ref _eraseInFlight, 0); }
    }

    private (string PageId, double X, double Y)? _pendingErase;

    private async Task EraseOnceAsync(string pageId, double x, double y)
    {
        try
        {
            if (_viewModel.Session is ContractSessionAdapter adapter)
            {
                // The overlay is drawn at the page's current zoom, so a fixed 12-unit radius is a
                // different physical size at every zoom. Ask for a constant on-screen radius and
                // let the contract test the stroke path, not just its stored sample points.
                var radius = Math.Clamp(14 / Math.Max(_erasingZoom, 0.05), 6, 96);
                await adapter.EraseInkAtPageAsync(pageId, x, y, radius).ConfigureAwait(true);
            }
            else
            {
                _viewModel.ReportInkCommitFailure("This page does not support erasing individual strokes.");
                return;
            }
            _viewModel.RefreshInkBindings();
            await RenderAsync().ConfigureAwait(true);
        }
        catch (Exception error) { _viewModel.ReportInkCommitFailure(error.Message); }
    }

    private async Task SelectInkAtAsync(string pageId, double x, double y, bool extend)
    {
        try
        {
            if (_viewModel.Session is ContractSessionAdapter adapter)
                await adapter.SelectInkAtPageAsync(pageId, x, y, 14 / _viewModel.InkZoom, extend: extend).ConfigureAwait(true);
            _viewModel.RefreshInkBindings();
            await RenderAsync().ConfigureAwait(true);
        }
        catch (Exception error) { _viewModel.ReportInkCommitFailure(error.Message); }
    }

    private static Point ToInkCoordinates(Point p, double panX, double panY, double zoom) => new((p.X - panX) / zoom, (p.Y - panY) / zoom);
    private static Point ToOverlayCoordinates(double x, double y, double panX, double panY, double zoom) => new(x * zoom + panX, y * zoom + panY);
    private static IBrush BrushForInk(string color)
    {
        try { return new SolidColorBrush(Color.Parse(color)); }
        catch { return Brushes.Black; }
    }
    private static double ReadPressure(PointerEventArgs e, Visual relativeTo)
    {
        try
        {
            if (e.Pointer.Type == PointerType.Mouse) return 1;
            var pressure = e.GetCurrentPoint(relativeTo).Properties.Pressure;
            return pressure > 0 ? Math.Clamp(pressure, 0.05, 1) : 0.5;
        }
        catch { return 0.5; }
    }

    private void Track(Task operation)
    {
        _operations.TryAdd(operation, 0);
        _ = operation.ContinueWith(completed => { _operations.TryRemove(completed, out _); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public async Task DrainAsync()
    {
        while (!_operations.IsEmpty)
        {
            var pending = _operations.Keys.ToArray();
            if (pending.Length == 0) return;
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _overlay.PointerPressed -= _pressed;
        _overlay.PointerMoved -= _moved;
        _overlay.PointerReleased -= _released;
        _overlay.PointerCaptureLost -= OnCaptureLost;
        if (_viewport is not null) _viewport.SizeChanged -= OnViewportResized;
        _overlay.SizeChanged -= _resized;
        _viewModel.InkViewChanged -= RefreshInkView;
        _capturedPointer?.Capture(null);
        _capturedPointer = null;
        _drawing = false;
    }
}

/// <summary>Shared keyboard and title/search wiring for Boards app and embedded hosts.</summary>
public sealed class BoardsTextAndKeyboardOwner : IDisposable
{
    private readonly Control _root;
    private readonly BoardsViewModel _viewModel;
    private readonly Func<string, Task> _dispatch;
    private readonly TextBox? _titleBox, _pageTitleBox, _searchBox;
    private readonly EventHandler<KeyEventArgs> _rootKeyDown;
    private readonly EventHandler<KeyEventArgs> _rootUndoRedo;
    private readonly EventHandler<TextChangedEventArgs>? _titleChanged, _pageTitleChanged, _searchChanged;
    private Window? _window;
    private EventHandler<KeyEventArgs>? _windowKeyDown;
    private readonly ConcurrentDictionary<Task, byte> _actions = new();
    private bool _disposed;

    public BoardsTextAndKeyboardOwner(Control root, BoardsViewModel viewModel, Func<string, Task>? dispatch = null)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _dispatch = dispatch ?? (command => viewModel.DispatchAsync(command, null).AsTask());
        _titleBox = BoardsCuiControlFinder.FindByAutomationId<TextBox>(root, "BoardTitleBox");
        _pageTitleBox = BoardsCuiControlFinder.FindByAutomationId<TextBox>(root, "PageTitleBox") ??
            root.GetLogicalDescendants().OfType<TextBox>()
                .FirstOrDefault(box => AutomationProperties.GetName(box) == "Page title");
        _searchBox = BoardsCuiControlFinder.FindByAutomationId<TextBox>(root, "NavSearchBox");
        // Both title inputs edit document content, so they take the same rule as the block editors: the
        // canonical session history is the only undo owner. Measured on the running app on 1 November,
        // Ctrl+Z with the page title focused removed typed characters ("Start here BF07OK" became
        // "Start here BF07") without any canonical board revision, i.e. a second invisible undo system.
        // The navigation search box is a query field, not content, so it keeps its own undo.
        if (_titleBox is not null) BoardsTextUndoOwner.SingleUndoOwner(_titleBox);
        if (_pageTitleBox is not null) BoardsTextUndoOwner.SingleUndoOwner(_pageTitleBox);
        if (_titleBox is not null)
        {
            _titleChanged = (_, _) =>
            {
                if (!_disposed) viewModel.EditText("BoardTitleBox", _titleBox.Text ?? string.Empty);
            };
            _titleBox.TextChanged += _titleChanged;
        }
        if (_pageTitleBox is not null)
        {
            _pageTitleChanged = (_, _) =>
            {
                if (!_disposed) viewModel.EditText("PageTitleBox", _pageTitleBox.Text ?? string.Empty);
            };
            _pageTitleBox.TextChanged += _pageTitleChanged;
            // UX27-BOARD-016: Enter in the title starts the page body. Before this the title was
            // the only text input on an empty page, so Enter appeared to do nothing.
            _pageTitleBox.KeyDown += (_, e) =>
            {
                if (_disposed || e.Key != Key.Enter) return;
                e.Handled = true;
                viewModel.StartFirstBlockFromTitle();
            };
        }
        if (_searchBox is not null)
        {
            _searchChanged = (_, _) =>
            {
                if (!_disposed) viewModel.SearchText = _searchBox.Text ?? string.Empty;
            };
            _searchBox.TextChanged += _searchChanged;
        }
        _rootKeyDown = (_, e) => HandleKey(e);
        _root.AddHandler(InputElement.KeyDownEvent, _rootKeyDown, Avalonia.Interactivity.RoutingStrategies.Bubble);
        // Undo and Redo have to be claimed before the focused text control sees them. A TextBox handles
        // Ctrl+Z/Ctrl+Y itself for its own character-level stack, so a bubbling root handler never runs:
        // measured headless and natively on 1 November, Ctrl+Z inside a focused block did nothing at all
        // (CanUndo was true, the file stayed at richNotes.version 130, redo stayed disabled) because the
        // control swallowed the key and the single-undo-owner rule had already emptied its private stack.
        // Claiming them on the tunneling route hands the shortcut to the canonical history instead.
        _rootUndoRedo = (_, e) => HandleCanonicalUndoRedo(e);
        _root.AddHandler(InputElement.KeyDownEvent, _rootUndoRedo, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    public void AttachWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_window is not null && _windowKeyDown is not null) _window.KeyDown -= _windowKeyDown;
        _window = window;
        _windowKeyDown = (_, e) => HandleKey(e);
        _window.KeyDown += _windowKeyDown;
    }

    /// <summary>
    /// Claims Ctrl+Z / Ctrl+Y for the canonical board history before the focused text control can consume
    /// them (see the registration site). The two query fields - the sidebar filter and the insert-menu
    /// search - are excluded on purpose: they hold a query rather than board content, so their own character
    /// undo stays local and must not be reinterpreted as a board undo.
    /// </summary>
    private void HandleCanonicalUndoRedo(KeyEventArgs e)
    {
        if (_disposed || e.Handled || InDataEditor(e)) return;
        if (Environment.GetEnvironmentVariable("BOARDS_DIAG") == "1" &&
            e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.S or Key.C)
            Console.Error.WriteLine($"[Boards] Document shortcut received from {e.Source?.GetType().Name}.");
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.C or Key.V or Key.X &&
            _viewModel.RouteBlockClipboard(e))
        {
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key == Key.S)
        { HandleKey(e); return; }
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Key is not (Key.Z or Key.Y)) return;
        if (e.Source is TextBox field &&
            ((field.Name ?? string.Empty) == "NavSearchBox" ||
             AutomationProperties.GetName(field) == "Search insert menu"))
            return;
        e.Handled = true;
        // History rebuilds the block tree. A selected drawing may disappear
        // completely, taking the next Redo keystroke with its presentation.
        // Keep it on this board without moving focus out of a text editor.
        if (e.Source is Control { IsFocused: true } origin && origin is not TextBox &&
            _root.IsKeyboardFocusWithin && _viewModel.FindBlock(_viewModel.SelectedBlockId)?.Kind == "drawing" &&
            origin.GetSelfAndVisualAncestors().OfType<Control>().Any(BoardPicture.IsDrawingRoot))
            _root.Focus();
        var action = DispatchKeyAsync(e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "Redo" : "Undo");
        _actions.TryAdd(action, 0);
        _ = action.ContinueWith(completed => { _actions.TryRemove(completed, out _); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    // Data and Boards have separate revision owners. An unhandled shortcut
    // in an embedded record must never mutate the enclosing board.
    private static bool InDataEditor(KeyEventArgs e) =>
        e.Source is Control input && input.GetSelfAndVisualAncestors().OfType<DataRecordViewControl>().Any();

    private void HandleKey(KeyEventArgs e)
    {
        if (_disposed || e.Handled || InDataEditor(e)) return;
        var command = e.Key switch
        {
            Key.B when e.KeyModifiers.HasFlag(KeyModifiers.Control) => "ToggleBold",
            Key.I when e.KeyModifiers.HasFlag(KeyModifiers.Control) => "ToggleItalic",
            Key.U when e.KeyModifiers.HasFlag(KeyModifiers.Control) => "ToggleUnderline",
            // Kept for the case where focus is outside the CUI surface (a chrome button, the window itself),
            // where HandleCanonicalUndoRedo never runs. While focus is inside the surface the tunneling
            // handler claims the key first, so this does not double-dispatch.
            Key.Z when e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) => "Redo",
            Key.Z when e.KeyModifiers.HasFlag(KeyModifiers.Control) => "Undo",
            Key.Y when e.KeyModifiers.HasFlag(KeyModifiers.Control) => "Redo",
            Key.S when e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta => "SaveBoard",
            _ => null
        };
        if (command is not null)
        {
            e.Handled = true;
            var action = DispatchKeyAsync(command);
            _actions.TryAdd(action, 0);
            _ = action.ContinueWith(completed => { _actions.TryRemove(completed, out _); },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        else if (e.Key == Key.Escape)
            _viewModel.Set("StatusText", "Ready");
    }

    private async Task DispatchKeyAsync(string command)
    {
        try { await _dispatch(command).ConfigureAwait(true); }
        catch (Exception error) { _viewModel.Set("StatusText", "Action failed: " + error.Message.Split('\n')[0]); }
    }

    public async Task DrainAsync()
    {
        while (!_actions.IsEmpty)
        {
            var pending = _actions.Keys.ToArray();
            if (pending.Length == 0) return;
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _root.RemoveHandler(InputElement.KeyDownEvent, _rootKeyDown);
        // Paired with the constructor registration; this fork's RemoveHandler takes no route argument.
        _root.RemoveHandler(InputElement.KeyDownEvent, _rootUndoRedo);
        if (_titleBox is not null && _titleChanged is not null) _titleBox.TextChanged -= _titleChanged;
        if (_pageTitleBox is not null && _pageTitleChanged is not null) _pageTitleBox.TextChanged -= _pageTitleChanged;
        if (_searchBox is not null && _searchChanged is not null) _searchBox.TextChanged -= _searchChanged;
        if (_window is not null && _windowKeyDown is not null) _window.KeyDown -= _windowKeyDown;
    }
}

/// <summary>Coalesces CUI rebuild requests and gives the presentation a task that close
/// can join before disposing its loader or document session.</summary>
public sealed class BoardsPresentationRenderQueue : IDisposable
{
    private readonly Func<Task> _render;
    private readonly Action<Exception>? _reportFailure;
    private readonly object _gate = new();
    private Task _pending = Task.CompletedTask;
    private bool _queued, _rerunRequested, _disposed;

    public BoardsPresentationRenderQueue(Func<Task> render, Action<Exception>? reportFailure = null)
    {
        _render = render ?? throw new ArgumentNullException(nameof(render));
        _reportFailure = reportFailure;
    }

    public void Queue()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_queued) { _rerunRequested = true; return; }
            BeginLocked();
        }
    }

    private void BeginLocked()
    {
        _queued = true;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = completion.Task;
        Dispatcher.UIThread.Post(async () =>
        {
            try { await _render().ConfigureAwait(true); }
            catch (Exception error) { _reportFailure?.Invoke(error); }
            finally
            {
                lock (_gate)
                {
                    if (!_disposed && _rerunRequested)
                    {
                        _rerunRequested = false;
                        BeginLocked();
                    }
                    else
                        _queued = false;
                }
                completion.TrySetResult(true);
            }
        });
    }

    public async Task DrainAsync()
    {
        while (true)
        {
            Task pending;
            lock (_gate)
            {
                pending = _pending;
                if (!_queued) return;
            }
            await pending.ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _rerunRequested = false;
        }
    }
}

/// <summary>Waits until the embedded compiled CUI has attached and realized its named
/// surfaces before installing interactive owners or asking the renderer to populate them.</summary>
public sealed class BoardsEmbeddedSurfaceLifecycle : IDisposable
{
    private readonly Control _root;
    private readonly BoardsViewModel _viewModel;
    private readonly Action _ready;
    private readonly EventHandler<VisualTreeAttachmentEventArgs> _attached;
    private readonly EventHandler _layoutUpdated;
    private readonly TaskCompletionSource<bool> _readyCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private BoardsTextAndKeyboardOwner? _inputOwner;
    private BoardInkInteractionController? _inkInteraction;
    private bool _disposed;

    public BoardsEmbeddedSurfaceLifecycle(Control root, BoardsViewModel viewModel, Action ready)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _ready = ready ?? throw new ArgumentNullException(nameof(ready));
        _attached = (_, _) => TryInitialize();
        _layoutUpdated = (_, _) => TryInitialize();
        _root.AttachedToVisualTree += _attached;
        _root.LayoutUpdated += _layoutUpdated;
        TryInitialize();
    }

    public bool IsReady { get; private set; }
    public Task WaitUntilReadyAsync(CancellationToken cancellationToken = default) =>
        _readyCompletion.Task.WaitAsync(cancellationToken);
    public BoardInkInteractionController? InkInteraction => _inkInteraction;

    private void TryInitialize()
    {
        if (_disposed || IsReady || !_root.IsAttachedToVisualTree()) return;
        if (BoardsCuiControlFinder.FindByAutomationId<StackPanel>(_root, "BlocksHost") is null ||
            BoardsCuiControlFinder.FindByAutomationId<Panel>(_root, "InkOverlayLayer") is not { } ink)
            return;

        _inputOwner = new BoardsTextAndKeyboardOwner(_root, _viewModel);
        _inkInteraction = new BoardInkInteractionController(ink, _viewModel);
        IsReady = true;
        _readyCompletion.TrySetResult(true);
        _root.LayoutUpdated -= _layoutUpdated;
        _ready();
    }

    public async Task DrainAsync()
    {
        await (_inputOwner?.DrainAsync() ?? Task.CompletedTask).ConfigureAwait(false);
        await (_inkInteraction?.DrainAsync() ?? Task.CompletedTask).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _root.AttachedToVisualTree -= _attached;
        _root.LayoutUpdated -= _layoutUpdated;
        if (!IsReady) _readyCompletion.TrySetCanceled();
        _inputOwner?.Dispose();
        _inkInteraction?.Dispose();
    }

}
