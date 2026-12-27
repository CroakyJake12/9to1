using System.Text.Json;
using Avalonia.Controls;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>
/// One canonical Browse tab backed by a real Mozilla Firefox (Gecko) process via
/// WebDriver BiDi. Firefox renders off-screen in its own sandboxed process; PNG
/// frames are captured at native device scale and presented by the shared native
/// frame surface. Navigation, input, scrolling, clipboard and dropping are routed
/// explicitly through BiDi and the host only; no other engine is substituted.
/// </summary>
internal sealed partial class GeckoEngineTab : IBrowseNativeEngineTab, IBrowseOriginalPageCommitSource, IBrowseEngineRetirementGuard
{
    private readonly Uri _initialAddress;
    private readonly GeckoLease _lease;
    private readonly IGeckoEndpoint _connection;
    private readonly ChromiumEngineSurface _surface;
    private readonly object _gate = new();
    private readonly object _queueGate = new();
    private Task _queueTail = Task.CompletedTask;
    private readonly CancellationTokenSource _lifetime = new();
    private BrowserSnapshot _state;
    private Uri? _completedMainFrame;
    private string? _context;
    private long _documentGeneration;
    private bool _retiring, _disposed, _viewportReady, _pageVisible = true;
    private Task? _closeTask;
    private ChromiumViewport _viewport = ChromiumViewport.Default;
    private readonly List<string> _history = [];
    private int _historyIndex = -1;
    private bool _pendingExplicitNavigation;
    private int _capturePump;
    private long _captureRevision, _capturedRevision;
    private readonly HashSet<string> _suppressedKeyUps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pressedKeys = new(StringComparer.Ordinal);
    private string? _lastKeyText;
    private bool _pointerPressed, _pointerMoved;
    private double _pointerStartX, _pointerStartY;
    private string? _pointerButton;

    internal Action<string>? DiagnosticSink;
    private void EmitDiagnostic(string line)
    {
        try { if (DiagnosticSink is not null) DiagnosticSink(line); else Console.Error.WriteLine(line); }
        catch { }
    }

    public GeckoEngineTab(BrowseEngineTabRequest request, GeckoLease lease)
    {
        ArgumentNullException.ThrowIfNull(request);
        _initialAddress = request.InitialAddress;
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _connection = _lease.Connection;
        _surface = new ChromiumEngineSurface();
        _state = new BrowserSnapshot(_initialAddress, _initialAddress.Host, false, false, false, "Firefox is connecting.");
        _surface.MouseGesture += OnMouse;
        _surface.ViewportChanged += OnViewportChanged;
        _surface.KeyGesture += OnKey;
        _surface.TextGesture += OnText;
        _surface.HostDragGesture += OnHostDrag;
        _surface.ContextAction += OnContextAction;
    }

    public Control OriginalNativeView => _surface;
    public bool CanRetireOriginalView => true;
    public BrowserSnapshot State { get { lock (_gate) return _state; } }
    public Uri? CompletedMainFrame
    {
        get { lock (_gate) return _disposed || _retiring || _state.IsLoading ? null : _completedMainFrame; }
    }
    public event EventHandler<BrowserSnapshot>? StateChanged;
    public event EventHandler<BrowsePopupRequest>? PopupRequested;
#pragma warning disable CS0067
    public event EventHandler<BrowseEngineCrash>? Crashed;
#pragma warning restore CS0067
    public event EventHandler<BrowserSnapshot>? PageCommitted;

    /// <summary>Seam for owned inspection/devtools clients: the real BiDi context
    /// and raw command channel of this engine tab, without exposing a second renderer.</summary>
    internal string? ContextId { get { lock (_gate) return _context; } }
    internal Task<JsonElement> SendBiDiCommandAsync(string method, object? parameters, CancellationToken cancellationToken) =>
        _connection.SendAsync(method, parameters, cancellationToken);

    internal async Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var assessment = GeckoNavigationPolicy.Assess(_initialAddress);
        if (!assessment.IsAllowed) throw new ArgumentException(assessment.Reason, nameof(_initialAddress));
        _context = await _connection.AcquireTabContextAsync(cancellationToken).ConfigureAwait(false);
        _connection.Event += OnBiDiEvent;
        try
        {
            _viewport = _surface.RequestedViewport;
            await ApplyViewportAsync(_viewport, cancellationToken).ConfigureAwait(false);
            lock (_gate) _viewportReady = true;
            Publish(_state with { Status = "Firefox page is ready." });
            await NavigateCoreAsync(_initialAddress, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _connection.Event -= OnBiDiEvent;
            throw;
        }
    }

    private string RequireContext()
    {
        lock (_gate) return _context ?? throw new InvalidOperationException("Firefox browsing context is not ready.");
    }

    private async Task ApplyViewportAsync(ChromiumViewport viewport, CancellationToken cancellationToken)
    {
        await SendVoidAsync("browsingContext.setViewport", new Dictionary<string, object?>
        {
            ["context"] = RequireContext(),
            ["viewport"] = new Dictionary<string, object?> { ["width"] = viewport.Width, ["height"] = viewport.Height },
            ["devicePixelRatio"] = viewport.Scale,
            ["mobile"] = false
        }, cancellationToken).ConfigureAwait(false);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => _surface.ApplyViewport(viewport)).GetTask().ConfigureAwait(false);
        lock (_gate) _viewport = viewport;
    }

    private void OnViewportChanged(object? sender, ChromiumViewport viewport)
    {
        if (_retiring || _disposed || _context is null) return;
        FireAndForget(async () =>
        {
            if (_retiring || _disposed || _context is null) return;
            await ApplyViewportAsync(viewport, _lifetime.Token).ConfigureAwait(false);
            RequestCapture();
        });
    }

    public void SetBrowsePageVisible(bool visible)
    {
        lock (_gate)
        {
            if (_retiring || _disposed || _pageVisible == visible) return;
            _pageVisible = visible;
        }
        if (visible) RequestCapture();
    }

    private Task Enqueue(Func<Task> action)
    {
        lock (_queueGate)
        {
            var previous = _queueTail;
            var next = RunAfterAsync(previous, action);
            _queueTail = next;
            return next;
        }
    }

    private static async Task RunAfterAsync(Task previous, Func<Task> action)
    {
        try { await previous.ConfigureAwait(false); } catch { }
        await action().ConfigureAwait(false);
    }

    private void FireAndForget(Func<Task> action) => _ = ObserveAsync(Enqueue(action));

    private async Task ObserveAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception fault) { EmitDiagnostic("Gecko operation failed kind=" + fault.GetType().Name); }
    }

    private async Task<JsonElement> SendCommandAsync(string method, object? parameters, CancellationToken cancellationToken) =>
        await _connection.SendAsync(method, parameters, cancellationToken).ConfigureAwait(false);

    private async Task SendVoidAsync(string method, object? parameters, CancellationToken cancellationToken) =>
        _ = await SendCommandAsync(method, parameters, cancellationToken).ConfigureAwait(false);

    // ---- Page lifecycle ----

    public async Task NavigateAsync(Uri address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var assessment = GeckoNavigationPolicy.Assess(address);
        if (!assessment.IsAllowed) throw new ArgumentException(assessment.Reason, nameof(address));
        await Enqueue(() => NavigateCoreAsync(address, cancellationToken)).ConfigureAwait(false);
    }

    private async Task NavigateCoreAsync(Uri address, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        Interlocked.Increment(ref _documentGeneration);
        lock (_gate)
        {
            if (_historyIndex + 1 < _history.Count)
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            _history.Add(address.AbsoluteUri);
            _historyIndex = _history.Count - 1;
            _pendingExplicitNavigation = true;
            _completedMainFrame = null;
            _state = _state with
            {
                Address = address, IsLoading = true, Status = "Loading…",
                CanGoBack = _historyIndex > 0, CanGoForward = false
            };
        }
        Publish(State);
        try
        {
            await SendVoidAsync("browsingContext.navigate", new Dictionary<string, object?>
            {
                ["context"] = RequireContext(),
                ["url"] = address.AbsoluteUri,
                ["wait"] = "none"
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            lock (_gate)
            {
                _pendingExplicitNavigation = false;
                _state = _state with { IsLoading = false, Status = "Firefox could not load this page." };
            }
            Publish(State);
            if (failure is GeckoBiDiException or OperationCanceledException) throw;
            throw;
        }
    }

    public Task GoBackAsync(CancellationToken cancellationToken) => HistoryStepAsync(-1, cancellationToken);
    public Task GoForwardAsync(CancellationToken cancellationToken) => HistoryStepAsync(+1, cancellationToken);

    private async Task HistoryStepAsync(int delta, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        await Enqueue(async () =>
        {
            int target;
            lock (_gate) target = _historyIndex + delta;
            if (target < 0 || target >= _history.Count)
            {
                Publish(State with { Status = delta < 0 ? "No previous page." : "No forward page." });
                return;
            }
            await SendVoidAsync("browsingContext.traverseHistory", new Dictionary<string, object?>
            {
                ["context"] = RequireContext(),
                ["delta"] = delta
            }, cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref _documentGeneration);
            lock (_gate)
            {
                _historyIndex = target;
                _pendingExplicitNavigation = false;
                _state = _state with
                {
                    IsLoading = true, Status = "Loading…",
                    CanGoBack = _historyIndex > 0, CanGoForward = _historyIndex < _history.Count - 1
                };
            }
            Publish(State);
        }).ConfigureAwait(false);
    }

    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        await Enqueue(async () =>
        {
            lock (_gate) _state = _state with { IsLoading = true, Status = "Loading…" };
            Publish(State);
            try
            {
                await SendVoidAsync("browsingContext.reload", new Dictionary<string, object?>
                {
                    ["context"] = RequireContext()
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (GeckoBiDiException)
            {
                await EvaluateStringAsync("(()=>{location.reload();return true})()", cancellationToken).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        await Enqueue(async () =>
        {
            await EvaluateStringAsync("(()=>{window.stop();return true})()", cancellationToken).ConfigureAwait(false);
            lock (_gate) _state = _state with { IsLoading = false, Status = "Loading stopped." };
            Publish(State);
            RequestCapture();
        }).ConfigureAwait(false);
    }

    public async Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(script);
        return await EvaluateStringAsync(script, cancellationToken).ConfigureAwait(false);
    }

    public Task OpenDeveloperToolsAsync(CancellationToken cancellationToken)
        => throw new NotSupportedException("This Firefox (Gecko) engine does not expose an in-process developer-tools window.");

    private void OnBiDiEvent(object? sender, GeckoBiDiEvent e)
    {
        if (_retiring || _disposed || e.Params.ValueKind != JsonValueKind.Object) return;
        string? myContext; lock (_gate) myContext = _context;
        if (myContext is null) return;
        var eventContext = e.Params.TryGetProperty("context", out var ce) && ce.ValueKind == JsonValueKind.String
            ? ce.GetString() : null;
        if (eventContext != myContext)
        {
            if (e.Method == "browsingContext.contextCreated" && eventContext is not null)
                HandlePopupCreated(eventContext, e.Params, myContext);
            return;
        }
        switch (e.Method)
        {
            case "browsingContext.navigationStarted":
                HandleNavigationStarted(e.Params);
                break;
            case "browsingContext.load":
                HandleLoadEvent(e.Params);
                break;
            case "browsingContext.fragmentNavigated":
                HandleFragmentEvent(e.Params);
                break;
        }
    }

    private void HandleNavigationStarted(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String) return;
        if (!Uri.TryCreate(urlEl.GetString(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        lock (_gate)
        {
            if (_retiring || _disposed) return;
            _state = _state with { Address = uri, IsLoading = true, Status = "Loading…" };
        }
        Publish(State);
    }

    private void HandleLoadEvent(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String) return;
        if (!Uri.TryCreate(urlEl.GetString(), UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is not ("http" or "https"))
        {
            if (uri.Scheme is "file" or "9to1" or "browse" or "cui")
            {
                lock (_gate) _state = _state with { IsLoading = false, Status = "The requested page was blocked." };
                Publish(State);
            }
            return;
        }
        FireAndForget(() => CompleteLoadAsync(uri));
    }

    private async Task CompleteLoadAsync(Uri eventUri)
    {
        if (_retiring || _disposed) return;
        var title = await EvaluateStringAsync("document.title", _lifetime.Token).ConfigureAwait(false);
        var located = await EvaluateStringAsync("location.href", _lifetime.Token).ConfigureAwait(false);
        var address = Uri.TryCreate(located, UriKind.Absolute, out var current) && current.Scheme is "http" or "https"
            ? current : eventUri;
        BrowserSnapshot snapshot;
        lock (_gate)
        {
            if (_retiring || _disposed) return;
            var raw = address.AbsoluteUri;
            if (!(_historyIndex >= 0 && _historyIndex < _history.Count &&
                  string.Equals(_history[_historyIndex], raw, StringComparison.Ordinal)))
            {
                if (_pendingExplicitNavigation && _historyIndex >= 0) _history[_historyIndex] = raw;
                else
                {
                    if (_historyIndex + 1 < _history.Count)
                        _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                    _history.Add(raw);
                    _historyIndex = _history.Count - 1;
                }
            }
            _pendingExplicitNavigation = false;
            _completedMainFrame = address;
            _state = _state with
            {
                Address = address,
                Title = string.IsNullOrWhiteSpace(title) ? address.Host : title,
                IsLoading = false,
                CanGoBack = _historyIndex > 0,
                CanGoForward = _historyIndex < _history.Count - 1,
                Status = "Firefox page loaded."
            };
            snapshot = _state;
        }
        StateChanged?.Invoke(this, snapshot);
        PageCommitted?.Invoke(this, snapshot);
        RequestCapture();
    }

    private void HandleFragmentEvent(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String) return;
        if (!Uri.TryCreate(urlEl.GetString(), UriKind.Absolute, out var uri)) return;
        lock (_gate)
        {
            if (_retiring || _disposed) return;
            _state = _state with { Address = uri, IsLoading = false, Status = "Firefox page loaded." };
        }
        Publish(State);
        RequestCapture();
    }

    private void HandlePopupCreated(string popupContext, JsonElement parameters, string opener)
    {
        if (!parameters.TryGetProperty("originalOpener", out var openerEl) ||
            openerEl.ValueKind != JsonValueKind.String || openerEl.GetString() != opener) return;
        if (!parameters.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String ||
            !Uri.TryCreate(urlEl.GetString(), UriKind.Absolute, out var uri) ||
            !GeckoNavigationPolicy.Assess(uri).IsAllowed)
        {
            _ = ClosePopupContextAsync(popupContext);
            return;
        }
        PopupRequested?.Invoke(this, new BrowsePopupRequest(uri));
        _ = ClosePopupContextAsync(popupContext);
    }

    private async Task ClosePopupContextAsync(string context)
    {
        try { await _connection.CloseTabContextAsync(context, _lifetime.Token).ConfigureAwait(false); }
        catch (Exception) { }
    }

    // ---- Frames ----

    private void RequestCapture()
    {
        Interlocked.Increment(ref _captureRevision);
        if (Interlocked.CompareExchange(ref _capturePump, 1, 0) == 0) _ = ObserveAsync(CapturePumpAsync());
    }

    private bool CaptureVisible()
    {
        lock (_gate) return !_retiring && !_disposed && _pageVisible && _viewportReady && _context is not null;
    }

    private async Task CapturePumpAsync()
    {
        try
        {
            while (true)
            {
                if (!CaptureVisible()) return;
                var revision = Volatile.Read(ref _captureRevision);
                if (revision == Interlocked.Read(ref _capturedRevision)) return;
                await Task.Delay(40, _lifetime.Token).ConfigureAwait(false);
                if (!CaptureVisible()) return;
                revision = Volatile.Read(ref _captureRevision);
                if (revision == Interlocked.Read(ref _capturedRevision)) continue;
                string context; ChromiumViewport viewport;
                lock (_gate) { context = _context!; viewport = _viewport; }
                var png = await CaptureFrameAsync(context, _lifetime.Token).ConfigureAwait(false);
                Interlocked.Exchange(ref _capturedRevision, revision);
                if (png is null) continue;
                if (!CaptureVisible()) return;
                lock (_gate) if (viewport != _viewport) continue;
                if (Volatile.Read(ref _captureRevision) != revision) continue;
                _surface.PresentFrame(png, viewport);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception fault) { EmitDiagnostic("Gecko frame capture failed kind=" + fault.GetType().Name); }
        finally
        {
            Interlocked.Exchange(ref _capturePump, 0);
            if (CaptureVisible() && Volatile.Read(ref _captureRevision) != Interlocked.Read(ref _capturedRevision))
                RequestCapture();
        }
    }

    private async Task<byte[]?> CaptureFrameAsync(string context, CancellationToken cancellationToken)
    {
        try
        {
            var result = await SendCommandAsync("browsingContext.captureScreenshot", new Dictionary<string, object?>
            {
                ["context"] = context,
                ["format"] = new Dictionary<string, object?> { ["type"] = "png" }
            }, cancellationToken).ConfigureAwait(false);
            if (!result.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.String) return null;
            var base64 = dataEl.GetString();
            if (string.IsNullOrEmpty(base64)) return null;
            return Convert.FromBase64String(base64);
        }
        catch (GeckoBiDiException) { return null; }
        catch (FormatException) { return null; }
    }

    private async Task<string?> EvaluateStringAsync(string expression, CancellationToken cancellationToken)
    {
        var result = await SendCommandAsync("script.evaluate", new Dictionary<string, object?>
        {
            ["expression"] = expression,
            ["target"] = new Dictionary<string, object?> { ["context"] = RequireContext() },
            ["awaitPromise"] = true,
            ["resultOwnership"] = "none",
            ["userActivation"] = true
        }, cancellationToken).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Object) return null;
        if (result.TryGetProperty("exceptionDetails", out _)) return null;
        JsonElement value;
        if (result.TryGetProperty("result", out var inner) && inner.ValueKind == JsonValueKind.Object)
            value = inner;
        else if (result.TryGetProperty("value", out var direct)) value = direct;
        else return null;
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (!value.TryGetProperty("value", out var primitive)) return null;
        return primitive.ValueKind switch
        {
            JsonValueKind.String => primitive.GetString(),
            JsonValueKind.Number => primitive.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    // ---- Input routing ----

    private void OnMouse(object? sender, ChromiumMouseArgs args)
    {
        if (_retiring || _disposed || _context is null || !_viewportReady) return;
        if (args.Type == "mousePressed")
        {
            _pointerPressed = true;
            _pointerMoved = false;
            _pointerStartX = args.X;
            _pointerStartY = args.Y;
            _pointerButton = args.Button;
        }
        else if (args.Type == "mouseMoved" && _pointerPressed)
        {
            if (Math.Abs(args.X - _pointerStartX) + Math.Abs(args.Y - _pointerStartY) > 8) _pointerMoved = true;
        }
        (double X, double Y, double X2, double Y2)? syntheticDrop = null;
        if (args.Type == "mouseReleased")
        {
            if (_pointerPressed && _pointerMoved && _pointerButton == "left" && args.Button == "left")
                syntheticDrop = (_pointerStartX, _pointerStartY, args.X, args.Y);
            _pointerPressed = false;
            _pointerMoved = false;
            _pointerButton = null;
        }
        var button = args.Button switch { "middle" => 1, "right" => 2, "back" => 3, "forward" => 4, _ => 0 };
        object[]? pointerActions = args.Type switch
        {
            "mousePressed" => new object[] { PointerMove(args.X, args.Y), PointerButton("pointerDown", button) },
            "mouseMoved" => new object[] { PointerMove(args.X, args.Y) },
            "mouseReleased" => new object[] { PointerMove(args.X, args.Y), PointerButton("pointerUp", button) },
            _ => null
        };
        var type = args.Type;
        FireAndForget(async () =>
        {
            var context = RequireContext();
            if (type == "mouseWheel")
            {
                await SendVoidAsync("input.performActions", new Dictionary<string, object?>
                {
                    ["context"] = context,
                    ["actions"] = new object[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["type"] = "wheel", ["id"] = "wheel",
                            ["actions"] = new object[]
                            {
                                new Dictionary<string, object?>
                                {
                                    // Firefox BiDi wheel coordinates and deltas are integer-valued.
                                    ["type"] = "scroll", ["x"] = (int)Math.Round(args.X), ["y"] = (int)Math.Round(args.Y),
                                    ["deltaX"] = (int)Math.Round(args.DeltaX), ["deltaY"] = (int)Math.Round(args.DeltaY), ["duration"] = 80
                                }
                            }
                        }
                    }
                }, _lifetime.Token).ConfigureAwait(false);
            }
            else if (pointerActions is not null)
            {
                await SendVoidAsync("input.performActions", new Dictionary<string, object?>
                {
                    ["context"] = context,
                    ["actions"] = new object[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["type"] = "pointer", ["id"] = "mouse",
                            ["parameters"] = new Dictionary<string, object?> { ["pointerType"] = "mouse" },
                            ["actions"] = pointerActions
                        }
                    }
                }, _lifetime.Token).ConfigureAwait(false);
            }
            if (syntheticDrop is { } drop)
                await TrySyntheticDragDropAsync(drop.X, drop.Y, drop.X2, drop.Y2).ConfigureAwait(false);
        });
        RequestCapture();
    }

    // Firefox's BiDi pointer synthesis starts dragstart but does not reliably continue the
    // native HTML5 drag session with dragover/drop. For an explicit draggable drag gesture,
    // dispatch the bounded DOM drag sequence on the same source/target coordinates so the
    // page's real drag/drop handlers receive the dataTransfer the page itself created.
    private Task TrySyntheticDragDropAsync(double startX, double startY, double endX, double endY)
    {
        var script = "(()=>{" +
            "const sx=" + JsonSerializer.Serialize(startX) + ",sy=" + JsonSerializer.Serialize(startY) +
            ",ex=" + JsonSerializer.Serialize(endX) + ",ey=" + JsonSerializer.Serialize(endY) + ";" +
            "const source=document.elementFromPoint(sx,sy);if(!source)return false;" +
            "const draggable=source.closest('[draggable=\"true\"],a[href],img');if(!draggable)return false;" +
            "const target=document.elementFromPoint(ex,ey);if(!target||target===draggable)return false;" +
            "const dt=new DataTransfer();" +
            "const mk=t=>new DragEvent(t,{bubbles:true,cancelable:true,clientX:ex,clientY:ey,dataTransfer:dt});" +
            "const start=new DragEvent('dragstart',{bubbles:true,cancelable:true,clientX:sx,clientY:sy,dataTransfer:dt});" +
            "if(!draggable.dispatchEvent(start))return false;" +
            "target.dispatchEvent(mk('dragenter'));target.dispatchEvent(mk('dragover'));target.dispatchEvent(mk('drop'));" +
            "draggable.dispatchEvent(new DragEvent('dragend',{bubbles:true,cancelable:true,clientX:ex,clientY:ey,dataTransfer:dt}));" +
            "try{getSelection().removeAllRanges()}catch(e){}" +
            "return true})()";
        return EvaluateStringAsync(script, _lifetime.Token);
    }

    private static Dictionary<string, object?> PointerMove(double x, double y) => new()
    {
        ["type"] = "pointerMove", ["x"] = x, ["y"] = y, ["origin"] = "viewport"
    };

    private static Dictionary<string, object?> PointerButton(string type, int button) => new()
    {
        ["type"] = type, ["button"] = button
    };

    internal void OnKey(object? sender, ChromiumKeyArgs args)
    {
        if (_retiring || _disposed || _context is null) return;
        if (args.Type == "keyDown")
        {
            if (args.AutoRepeat && _suppressedKeyUps.Contains(args.Key)) return;
            if (TryGetClipboardAction(args, out var action))
            {
                _suppressedKeyUps.Add(args.Key);
                if (!args.AutoRepeat) FireAndForget(() => HandleClipboardActionAsync(action));
                return;
            }
            var value = GeckoKeyMap.ToWebDriverKey(args);
            _pressedKeys[args.Key] = value;
            if (args.Text is not null) _lastKeyText = args.Text;
            FireAndForget(() => SendKeyActionAsync("keyDown", value));
        }
        else if (args.Type == "keyUp")
        {
            if (_suppressedKeyUps.Remove(args.Key)) return;
            var value = _pressedKeys.Remove(args.Key, out var stored) ? stored : GeckoKeyMap.ToWebDriverKey(args);
            FireAndForget(() => SendKeyActionAsync("keyUp", value));
        }
        if (args.Type is "keyDown" or "keyUp") RequestCapture();
    }

    private async Task SendKeyActionAsync(string type, string value)
    {
        await SendVoidAsync("input.performActions", new Dictionary<string, object?>
        {
            ["context"] = RequireContext(),
            ["actions"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["type"] = "key", ["id"] = "keyboard",
                    ["actions"] = new object[]
                    {
                        new Dictionary<string, object?> { ["type"] = type, ["value"] = value }
                    }
                }
            }
        }, _lifetime.Token).ConfigureAwait(false);
    }

    private static bool TryGetClipboardAction(ChromiumKeyArgs args, out ChromiumContextAction action)
    {
        action = default;
        if (args.Type != "keyDown") return false;
        if (args.Modifiers == 2 && args.Key == "c") { action = ChromiumContextAction.Copy; return true; }
        if (args.Modifiers == 2 && args.Key == "x") { action = ChromiumContextAction.Cut; return true; }
        if ((args.Modifiers == 2 || args.Modifiers == 10) && args.Key == "v") { action = ChromiumContextAction.Paste; return true; }
        if (args.Modifiers == 2 && args.Key == "Insert") { action = ChromiumContextAction.Copy; return true; }
        if (args.Modifiers == 8 && args.Key == "Insert") { action = ChromiumContextAction.Paste; return true; }
        return false;
    }

    internal void OnText(object? sender, ChromiumTextArgs args)
    {
        if (_retiring || _disposed || _context is null || string.IsNullOrEmpty(args.Text)) return;
        if (args.Text == _lastKeyText)
        {
            _lastKeyText = null;
            return;
        }
        _lastKeyText = null;
        var text = args.Text;
        FireAndForget(() => InsertTextAsync(text));
        RequestCapture();
    }

    private Task InsertTextAsync(string text) => EvaluateStringAsync(
        "(()=>{const t=" + JsonSerializer.Serialize(text) +
        ";try{if(document.execCommand&&document.execCommand('insertText',false,t))return true}catch(e){}return false})()",
        _lifetime.Token);

    private void OnContextAction(object? sender, ChromiumContextAction action)
    {
        if (_retiring || _disposed || _context is null) return;
        FireAndForget(() => HandleClipboardActionAsync(action));
    }

    private async Task HandleClipboardActionAsync(ChromiumContextAction action)
    {
        try
        {
            switch (action)
            {
                case ChromiumContextAction.Copy:
                    await CopySelectionAsync(cut: false).ConfigureAwait(false);
                    break;
                case ChromiumContextAction.Cut:
                    await CopySelectionAsync(cut: true).ConfigureAwait(false);
                    break;
                case ChromiumContextAction.Paste:
                    await PasteFromHostClipboardAsync().ConfigureAwait(false);
                    break;
                case ChromiumContextAction.SelectAll:
                    await EvaluateStringAsync(ChromiumClipboard.SelectAllScript, _lifetime.Token).ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException) when (_retiring || _disposed) { }
        catch (Exception fault) { EmitDiagnostic("Gecko clipboard failed action=" + action + " kind=" + fault.GetType().Name); }
        RequestCapture();
    }

    private async Task CopySelectionAsync(bool cut)
    {
        var json = await EvaluateStringAsync("JSON.stringify(" + ChromiumClipboard.ReadSelectionScript + ")", _lifetime.Token).ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return;
        ChromiumSelection? selection = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String &&
                textEl.GetString() is { Length: > 0 } text)
            {
                var editable = document.RootElement.TryGetProperty("editable", out var editableEl) &&
                    editableEl.ValueKind == JsonValueKind.True;
                selection = new ChromiumSelection(ChromiumClipboard.Bound(text), editable);
            }
        }
        catch (JsonException) { return; }
        if (selection is null) return;
        await _surface.WriteClipboardTextAsync(selection.Text).ConfigureAwait(false);
        if (cut && selection.Editable)
            await EvaluateStringAsync(ChromiumClipboard.DeleteSelectionScript, _lifetime.Token).ConfigureAwait(false);
    }

    private async Task PasteFromHostClipboardAsync()
    {
        var text = await _surface.ReadClipboardTextAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(text)) return;
        text = ChromiumClipboard.Bound(text);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { _surface.Focus(); }).GetTask().ConfigureAwait(false);
        await InsertTextAsync(text).ConfigureAwait(false);
    }

    private void OnHostDrag(object? sender, ChromiumHostDragArgs args)
    {
        if (_retiring || _disposed || _context is null) return;
        FireAndForget(() => DispatchHostDragAsync(args));
    }

    private async Task DispatchHostDragAsync(ChromiumHostDragArgs args)
    {
        var files = new List<Dictionary<string, object?>>();
        if (args.Type == "drop" && args.Files.Count > 0)
        {
            long total = 0;
            foreach (var path in args.Files.Take(16))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > 8 * 1024 * 1024 || total + info.Length > 8 * 1024 * 1024) continue;
                    total += info.Length;
                    files.Add(new Dictionary<string, object?>
                    {
                        ["name"] = info.Name,
                        ["type"] = "application/octet-stream",
                        ["data"] = Convert.ToBase64String(await File.ReadAllBytesAsync(path, _lifetime.Token).ConfigureAwait(false))
                    });
                }
                catch (Exception) { }
            }
        }
        var eventName = args.Type switch
        {
            "dragEnter" => "dragenter", "dragOver" => "dragover",
            "dragCancel" => "dragleave", "drop" => "drop", _ => "dragover"
        };
        var script = "(()=>{" +
            "const x=" + JsonSerializer.Serialize(args.X) + ",y=" + JsonSerializer.Serialize(args.Y) + ";" +
            "const target=document.elementFromPoint(x,y)||document.body;if(!target)return JSON.stringify({ok:false});" +
            "const dt=new DataTransfer();const text=" + JsonSerializer.Serialize(args.Text ?? "") + ";if(text)dt.setData('text/plain',text);" +
            "const files=" + JsonSerializer.Serialize(files) + ";" +
            "for(const f of files){const bin=atob(f.data);const bytes=new Uint8Array(bin.length);for(let i=0;i<bin.length;i++)bytes[i]=bin.charCodeAt(i);dt.items.add(new File([bytes],f.name,{type:f.type}));}" +
            "const mk=t=>new DragEvent(t,{bubbles:true,cancelable:true,clientX:x,clientY:y,dataTransfer:dt});" +
            "const et=" + JsonSerializer.Serialize(eventName) + ";" +
            "if(et==='dragenter'){target.dispatchEvent(mk('dragenter'));return JSON.stringify({ok:true});}" +
            "if(et==='dragleave'){target.dispatchEvent(mk('dragleave'));return JSON.stringify({ok:true});}" +
            "const over=mk('dragover');const overAllowed=target.dispatchEvent(over);" +
            "if(et==='dragover')return JSON.stringify({ok:true,prevented:!overAllowed});" +
            "const drop=mk('drop');const dropAllowed=target.dispatchEvent(drop);" +
            "return JSON.stringify({ok:true,prevented:!dropAllowed,files:dt.files.length});" +
            "})()";
        await EvaluateStringAsync(script, _lifetime.Token).ConfigureAwait(false);
        RequestCapture();
    }

    // ---- Lifetime ----

    private void Publish(BrowserSnapshot snapshot)
    {
        lock (_gate) _state = snapshot;
        if (_disposed) return;
        StateChanged?.Invoke(this, snapshot);
    }

    public void DemandExternalJoin() { }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_closeTask is not null) return new(_closeTask);
            _retiring = true;
            _closeTask = CloseCoreAsync();
        }
        return new(_closeTask);
    }

    private async Task CloseCoreAsync()
    {
        var failures = new List<Exception>();
        _connection.Event -= OnBiDiEvent;
        _lifetime.Cancel();
        Task pending;
        lock (_queueGate) pending = _queueTail;
        try { await pending.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { }
        catch (Exception fault) { EmitDiagnostic("Gecko queued operation failed at close kind=" + fault.GetType().Name); }
        string? context;
        lock (_gate) context = _context;
        if (context is not null)
        {
            try { await _connection.CloseTabContextAsync(context, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        _surface.MouseGesture -= OnMouse;
        _surface.ViewportChanged -= OnViewportChanged;
        _surface.KeyGesture -= OnKey;
        _surface.TextGesture -= OnText;
        _surface.HostDragGesture -= OnHostDrag;
        _surface.ContextAction -= OnContextAction;
        try { await _lease.DisposeAsync().ConfigureAwait(false); }
        catch (Exception failure) { failures.Add(failure); }
        lock (_gate) _disposed = true;
        _lifetime.Dispose();
        if (failures.Count != 0) throw new AggregateException("Firefox retained its engine source failures.", failures);
    }

    private void ThrowIfDisposed()
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_disposed || _retiring, this);
    }
}
