using System.Text.Json;
using System.Diagnostics;
using Avalonia.Controls;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>
/// One canonical Browse tab backed by a real Mozilla Firefox (Gecko) process via
/// WebDriver BiDi. Firefox renders off-screen in its own sandboxed process. Live and settled
/// frames are captured at native device scale and presented by the shared native
/// frame surface. Navigation, input, scrolling, clipboard and dropping are routed
/// explicitly through BiDi and the host only; no other engine is substituted.
/// </summary>
internal sealed partial class GeckoEngineTab : IBrowseNativeEngineTab, IBrowseOriginalPageCommitSource, IBrowseEngineRetirementGuard
{
    private readonly Uri _initialAddress;
    private readonly BrowserRenderingPreferences _rendering;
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
    private readonly List<(string Address, string Title)> _history = [];
    private int _historyIndex = -1;
    private long _paintableGeneration = -1;
    private int _observedHistoryLength;
    private Uri? _priorDocument;
    private long _presentationGeneration;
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
        _websites = request.WebsitePolicy;
        _inspectorPreferences = request.InspectorPreferences;
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _connection = _lease.Connection;
        _rendering = request.Rendering;
        _surface = new ChromiumEngineSurface(_rendering.ForceSystemDpi);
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
            await SendVoidAsync("browsingContext.activate", new { context = RequireContext() }, cancellationToken).ConfigureAwait(false);
            if (_rendering.DoNotTrack)
                await SendVoidAsync("network.setExtraHeaders", new
                {
                    contexts = new[] { RequireContext() },
                    headers = new[] { new { name = "DNT", value = new { type = "string", value = "1" } } }
                }, cancellationToken).ConfigureAwait(false);
            _viewport = _surface.RequestedViewport;
            await ApplyViewportAsync(_viewport, cancellationToken).ConfigureAwait(false);
            lock (_gate) _viewportReady = true;
            _frames = CapturePumpAsync(_lifetime.Token);
            Publish(_state with { Status = "Firefox page is ready." });
            await NavigateCoreAsync(_initialAddress, cancellationToken).ConfigureAwait(false);
            _websiteClock = _websites?.ObserveAsync(() => _pageVisible ? CompletedMainFrame : null,
                RestrictWebsiteAsync, _lifetime.Token);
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
        lock (_gate) { _viewport = viewport; _presentationGeneration++; }
    }

    private void OnViewportChanged(object? sender, ChromiumViewport viewport)
    {
        if (_retiring || _disposed || _context is null) return;
        FireAndForget(async () =>
        {
            if (_retiring || _disposed || _context is null || viewport != _surface.RequestedViewport) return;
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
            _presentationGeneration++;
        }
        if (visible && _context != null)
            FireAndForget(() => SendVoidAsync("browsingContext.activate", new { context = RequireContext() }, _lifetime.Token));
        RequestCapture();
    }

    // One queued hover or scroll burst at a time. A click, a modifier or
    // navigation seals the preceding burst so input cannot cross that boundary.
    private sealed class Motion(ChromiumMouseArgs args, long generation)
    {
        internal ChromiumMouseArgs Last = args;
        internal long Generation { get; } = generation;
    }
    private Motion? _motion;
    private sealed class KeyStrokeBatch(long generation)
    {
        internal long Generation { get; } = generation;
        internal readonly List<object> Items = [];
        internal bool Navigates;
    }
    private KeyStrokeBatch? _keys;
    private Task Enqueue(Func<Task> action, Motion? motion = null, KeyStrokeBatch? keys = null)
    {
        lock (_queueGate)
        {
            _motion = motion;
            _keys = keys;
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
        if (_websites?.Check(address) is { } decision)
        {
            if (decision.Refusal != null)
            {
                await LeaveRestrictedWebsiteAsync(decision, address).ConfigureAwait(false);
                return;
            }
            address = decision.Destination;
        }
        _websiteRefusal = null;
        Interlocked.Increment(ref _documentGeneration);
        lock (_gate)
        {
            // Record only the actual destination after a successful commit.
            // A cancelled navigation or a download must not consume history.
            _priorDocument = _completedMainFrame;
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
                _state = _state with { IsLoading = false, Status = "Firefox could not load this page." };
            }
            Publish(State);
            if (failure is GeckoBiDiException or OperationCanceledException) throw;
            throw;
        }
    }

    public Task GoBackAsync(CancellationToken cancellationToken) => HistoryStepAsync(-1, cancellationToken);
    public Task GoForwardAsync(CancellationToken cancellationToken) => HistoryStepAsync(+1, cancellationToken);

    private async Task HistoryStepAsync(int delta, CancellationToken cancellationToken,
        BrowseHistoryStep? step = null, Func<Uri, bool>? admit = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        await Enqueue(async () =>
        {
            int target;
            lock (_gate)
            {
                if (step != null)
                {
                    if (step.Source != _historySource || step.EntryId < 0 || step.EntryId >= _history.Count ||
                        _history[step.EntryId].Address != step.Address || step.EntryId == _historyIndex)
                        throw new InvalidOperationException("Navigation history changed. Choose a page again.");
                    delta = step.EntryId - _historyIndex;
                }
                target = _historyIndex + delta;
            }
            if (target < 0 || target >= _history.Count)
            {
                Publish(State with { Status = delta < 0 ? "No previous page." : "No forward page." });
                return;
            }
            if (!Uri.TryCreate(_history[target].Address, UriKind.Absolute, out var expected) ||
                expected.Scheme is not ("http" or "https") || expected.UserInfo.Length != 0 ||
                !GeckoNavigationPolicy.Assess(expected).IsAllowed || step != null && admit?.Invoke(expected) != true)
                throw new InvalidOperationException("Check the selected tab and site engine before opening this page.");
            if (_websites?.Check(expected) is { } rule && (rule.Refusal != null || rule.Destination != expected))
            {
                await NavigateCoreAsync(expected, cancellationToken).ConfigureAwait(false);
                return;
            }
            Interlocked.Increment(ref _documentGeneration);
            await SendVoidAsync("browsingContext.traverseHistory", new Dictionary<string, object?>
            {
                ["context"] = RequireContext(),
                ["delta"] = delta
            }, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _historyIndex = target;
                _state = _state with
                {
                    IsLoading = true, Status = "Loading…",
                    CanGoBack = _historyIndex > 0, CanGoForward = _historyIndex < _history.Count - 1
                };
            }
            Publish(State);
            // A document restored from Firefox's back-forward cache may not emit
            // another load event. Verify the actual restored URL and ready state
            // after traversal, without recording a fresh navigation or reloading.
            for (var attempt = 0; attempt < 12 && !_retiring; attempt++)
            {
                var generation = Interlocked.Read(ref _documentGeneration);
                var location = await EvaluateStringAsync(
                    "document.readyState === 'complete' ? location.href : ''", cancellationToken).ConfigureAwait(false);
                if (Uri.TryCreate(location, UriKind.Absolute, out var actual) && actual == expected &&
                    GeckoNavigationPolicy.Assess(actual).IsAllowed)
                {
                    await CompleteLoadAsync(actual, generation).ConfigureAwait(false);
                    break;
                }
                await Task.Delay(40, cancellationToken).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
    }

    public Task ReloadAsync(CancellationToken cancellationToken) => ReloadCoreAsync(false, cancellationToken);
    public Task ReloadIgnoringCacheAsync(CancellationToken token) => ReloadCoreAsync(true, token);

    private async Task ReloadCoreAsync(bool ignoreCache, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        await Enqueue(async () =>
        {
            if (_websiteRefusal != null && State.Address is { } address)
            {
                await NavigateCoreAsync(address, cancellationToken).ConfigureAwait(false);
                return;
            }
            lock (_gate) _state = _state with { IsLoading = true, Status = "Loading…" };
            Publish(State);
            try
            {
                // The packaged Firefox rejects the optional ignoreCache field,
                // even when false. Its supported cache override is context scoped.
                // Both owners run on this tab's input queue, so a hard reload
                // cannot remove a cache override owned by the Network panel.
                var temporary = ignoreCache && !_inspectorCacheBypass;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    if (temporary) await ChangeCacheAsync(true, deadline.Token).ConfigureAwait(false);
                    await SendVoidAsync("browsingContext.reload", new
                    {
                        context = RequireContext(), wait = ignoreCache ? "complete" : "none"
                    }, deadline.Token).ConfigureAwait(false);
                }
                finally
                {
                    if (temporary && !_retiring && !_disposed)
                        await ChangeCacheAsync(false, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch
            {
                Publish(State with { IsLoading = false, Status = "Could not reload the page." });
                RequestCapture();
                throw;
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
            case "browsingContext.downloadWillBegin":
                HandleDeniedDownload();
                break;
            case "browsingContext.domContentLoaded":
                HandleFirstPaint(e.Params);
                break;
            case "browsingContext.historyUpdated":
                HandleSameDocument(e.Params);
                break;
            case "browsingContext.load":
                HandleLoadEvent(e.Params);
                break;
            case "browsingContext.fragmentNavigated":
                HandleSameDocument(e.Params);
                break;
        }
    }

    private void HandleNavigationStarted(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String) return;
        if (!Uri.TryCreate(urlEl.GetString(), UriKind.Absolute, out var uri)) return;
        lock (_gate)
        {
            Interlocked.Increment(ref _documentGeneration);
            if (_completedMainFrame != null) _priorDocument = _completedMainFrame;
            _completedMainFrame = null;
            _presentationGeneration++;
            _surface.InvalidateDocument();
        }
        if (uri.Scheme == "about" && _websiteRefusal != null) return;
        if (_websites?.Check(uri) is { } decision && (decision.Refusal != null || decision.Destination != uri))
        {
            var generation = Interlocked.Read(ref _documentGeneration);
            FireAndForget(() => generation == Interlocked.Read(ref _documentGeneration)
                ? LeaveRestrictedWebsiteAsync(decision, uri) : Task.CompletedTask);
            return;
        }
        _websiteRefusal = null;
        var allowed = GeckoNavigationPolicy.Assess(uri).IsAllowed;
        if (!allowed)
        {
            Publish(State with { IsLoading = false, Status = "Firefox blocked that address." });
            return;
        }
        lock (_gate)
        {
            if (_retiring || _disposed) return;
            _state = _state with { Address = uri, Title = uri.Host, IsLoading = true, Status = "Loading…" };
        }
        Publish(State);
    }

    private void HandleLoadEvent(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String) return;
        if (!Uri.TryCreate(urlEl.GetString(), UriKind.Absolute, out var uri)) return;
        if (uri.Scheme == "about" && _websiteRefusal != null) return;
        if (_websites?.Check(uri) is { } decision && (decision.Refusal != null || decision.Destination != uri)) return;
        if (!GeckoNavigationPolicy.Assess(uri).IsAllowed)
        {
            if (uri.Scheme is "file" or "9to1" or "browse" or "cui")
            {
                lock (_gate) _state = _state with { IsLoading = false, Status = "The requested page was blocked." };
                Publish(State);
            }
            return;
        }
        var generation = Interlocked.Read(ref _documentGeneration);
        FireAndForget(() => CompleteLoadAsync(uri, generation));
    }

    private async Task CompleteLoadAsync(Uri eventUri, long generation)
    {
        if (_retiring || _disposed) return;
        var title = await EvaluateStringAsync("document.title", _lifetime.Token).ConfigureAwait(false);
        var length = await EvaluateStringAsync("history.length", _lifetime.Token).ConfigureAwait(false);
        var located = await EvaluateStringAsync("location.href", _lifetime.Token).ConfigureAwait(false);
        if (!Uri.TryCreate(located, UriKind.Absolute, out var address) || !GeckoNavigationPolicy.Assess(address).IsAllowed ||
            generation != Interlocked.Read(ref _documentGeneration) || !GeckoNavigationPolicy.Assess(eventUri).IsAllowed) return;
        if (_websites?.Check(address) is { } rule && (rule.Refusal != null || rule.Destination != address))
        {
            await LeaveRestrictedWebsiteAsync(rule, address).ConfigureAwait(false);
            return;
        }
        BrowserSnapshot snapshot;
        lock (_gate)
        {
            if (_retiring || _disposed) return;
            if (generation != Interlocked.Read(ref _documentGeneration) ||
                (!_state.IsLoading && _completedMainFrame == address)) return;
            RememberPage(address, length, false, title);
            _priorDocument = null;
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

    private void RememberPage(Uri address, string? historyLength, bool sameDocument, string? title)
    {
        var raw = address.AbsoluteUri;
        var validLength = int.TryParse(historyLength, out var count) && count > 0;
        if (_historyIndex < 0 || _history[_historyIndex].Address != raw)
        {
            if (sameDocument && _historyIndex >= 0 && validLength && count == _observedHistoryLength)
                _history[_historyIndex] = (raw, address.Host);
            else
            {
                if (_historyIndex + 1 < _history.Count)
                    _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                _history.Add((raw, address.Host));
                _historyIndex = _history.Count - 1;
            }
        }
        var caption = BrowserNativeRequestPolicy.NormalizePageMetadata(address, title, null).Title;
        _history[_historyIndex] = (raw, caption);
        if (validLength) _observedHistoryLength = count;
    }

    private void HandleSameDocument(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("url", out var value) || value.ValueKind != JsonValueKind.String ||
            !Uri.TryCreate(value.GetString(), UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || !GeckoNavigationPolicy.Assess(address).IsAllowed) return;
        var generation = Interlocked.Read(ref _documentGeneration);
        FireAndForget(async () =>
        {
            if (_retiring || _disposed || generation != Interlocked.Read(ref _documentGeneration)) return;
            var location = await EvaluateStringAsync("document.readyState === 'complete' ? location.href : ''",
                _lifetime.Token).ConfigureAwait(false);
            if (location != address.AbsoluteUri) return;
            var length = await EvaluateStringAsync("history.length", _lifetime.Token).ConfigureAwait(false);
            BrowserSnapshot snapshot;
            lock (_gate)
            {
                if (_retiring || _disposed || _websiteRefusal != null || generation != Interlocked.Read(ref _documentGeneration) ||
                    (_completedMainFrame ?? _priorDocument)?.GetLeftPart(UriPartial.Authority) !=
                    address.GetLeftPart(UriPartial.Authority)) return;
                RememberPage(address, length, true, _state.Title);
                _priorDocument = null;
                _completedMainFrame = address;
                snapshot = _state = _state with
                {
                    Address = address, IsLoading = false, Status = "Firefox page loaded.", CanGoBack = _historyIndex > 0,
                    CanGoForward = _historyIndex < _history.Count - 1
                };
            }
            StateChanged?.Invoke(this, snapshot);
            RequestCapture();
        });
    }

    // Paint a parsed, policy-checked document without issuing a commit,
    // enabling inspection or granting clipboard access before the load event.
    private void HandleFirstPaint(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("url", out var value) || value.ValueKind != JsonValueKind.String ||
            !Uri.TryCreate(value.GetString(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !GeckoNavigationPolicy.Assess(uri).IsAllowed ||
            _websites?.Check(uri) is { } rule && (rule.Refusal != null || rule.Destination != uri)) return;
        lock (_gate)
        {
            if (_disposed || _retiring || !_state.IsLoading || _state.Address?.AbsoluteUri != uri.AbsoluteUri) return;
            _paintableGeneration = Interlocked.Read(ref _documentGeneration);
        }
        RequestCapture();
    }

    private void HandleDeniedDownload()
    {
        var generation = Interlocked.Read(ref _documentGeneration);
        FireAndForget(async () =>
        {
            string? location;
            try { location = await EvaluateStringAsync("location.href", _lifetime.Token).ConfigureAwait(false); }
            catch (GeckoBiDiException) { location = null; }
            BrowserSnapshot snapshot;
            lock (_gate)
            {
                if (_retiring || _disposed || generation != Interlocked.Read(ref _documentGeneration)) return;
                if (_completedMainFrame == null && _priorDocument is { } previous && previous.AbsoluteUri == location)
                    _completedMainFrame = previous;
                _priorDocument = null;
                snapshot = _state = _state with
                {
                    Address = _completedMainFrame ?? _state.Address, Title = _completedMainFrame?.Host ?? _state.Title,
                    IsLoading = false,
                    CanGoBack = _historyIndex > 0, CanGoForward = _historyIndex < _history.Count - 1,
                    Status = "Firefox blocked the download. Open the page in Chromium to review the file before saving."
                };
            }
            StateChanged?.Invoke(this, snapshot);
            RequestCapture();
        });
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

    // BiDi capture is pull based. One pump per tab sleeps while hidden and
    // adapts to idle pages so timers, videos and async UI still update with no
    // input. Multiple requests collapse into one wake-up, even during decode.
    private readonly SemaphoreSlim _captureWake = new(0, 1);
    private Task? _frames;
    private long _lastInteraction;
    private long _hover;
    private bool _clipUnavailable;
    private sealed record FocusRegion(double X, double Y, long Generation, long Presentation);
    private FocusRegion? _focusRegion;

    private void InputSettled(bool hover = false)
    {
        var now = Stopwatch.GetTimestamp();
        Volatile.Write(ref _hover, hover ? now : 0);
        Volatile.Write(ref _lastInteraction, now);
        RequestCapture();
    }

    private bool Interactive => Volatile.Read(ref _lastInteraction) is > 0 and var stamp &&
        Stopwatch.GetElapsedTime(stamp).TotalMilliseconds < 200;
    private void RequestCapture()
    {
        lock (_gate)
        {
            if (!_retiring && !_disposed && _captureWake.CurrentCount == 0)
                _captureWake.Release();
        }
    }

    // Caller holds _gate. An early frame is presentation only. Sensitive
    // operations still use Current, which requires a completed main frame.
    private bool CanPaint(long generation) =>
        !_retiring && !_disposed && _pageVisible && _viewportReady && _websiteRefusal == null &&
        generation == Interlocked.Read(ref _documentGeneration) &&
        (_state.IsLoading ? _paintableGeneration == generation : _completedMainFrame != null);

    private async Task CapturePumpAsync(CancellationToken token)
    {
        byte[]? previous = null;
        long presented = -1;
        var idle = 0;
        long firstRegion = 0;
        long lastCapture = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            ChromiumViewport viewport;
            string? context;
            long generation, presentation;
            lock (_gate)
            {
                presentation = _presentationGeneration;
                viewport = _viewport;
                generation = Interlocked.Read(ref _documentGeneration);
                context = CanPaint(generation) ? _context : null;
            }
            if (context == null)
            {
                previous = null;
                idle = 0;
                await _captureWake.WaitAsync(token).ConfigureAwait(false);
                continue;
            }
            // An idle capture requested at pointer-down can complete before
            // Firefox has dispatched the action. Wake on its acknowledgement
            // and stay responsive through the next paints, including key-up.
            var large = (long)viewport.CaptureWidth * viewport.CaptureHeight > 2_000_000;
            // Time the interval from the start of the previous capture. Adding a
            // full sleep after encoding, transport and decoding doubles latency.
            var interval = firstRegion != 0 ? 56 : Interactive ? 17 : idle > 6 ? 680 : idle > 2 ? 176 : 34;
            var pause = lastCapture == 0 ? 0 :
                (int)Math.Clamp(interval - Stopwatch.GetElapsedTime(lastCapture).TotalMilliseconds, 0, interval);
            var requested = await _captureWake.WaitAsync(pause, token).ConfigureAwait(false);
            // Collapse a burst of unpressed pointer positions. A completed
            // click, drag or keyboard operation wakes this wait immediately.
            if (requested && large)
            {
                var started = Stopwatch.GetTimestamp();
                while (Volatile.Read(ref _hover) is > 0 and var hover &&
                    Stopwatch.GetElapsedTime(started).TotalMilliseconds < 32)
                {
                    var remaining = 12 - (int)Stopwatch.GetElapsedTime(hover).TotalMilliseconds;
                    if (remaining <= 0 || !await _captureWake.WaitAsync(remaining, token).ConfigureAwait(false)) break;
                }
            }
            lock (_gate)
            {
                if (!CanPaint(generation) || presentation != _presentationGeneration || viewport != _viewport)
                {
                    previous = null;
                    lastCapture = firstRegion = 0;
                    idle = 0;
                    continue;
                }
            }
            var focus = Volatile.Read(ref _focusRegion);
            Avalonia.Rect? clip = null;
            // For a large display, paint the area of direct interaction first.
            // Keep full captures for scrolling, animation and changed documents,
            // and always reconcile the whole frame after the short burst.
            if (requested && !_clipUnavailable && Interactive && presented == presentation &&
                focus != null && focus.Generation == generation && focus.Presentation == presentation &&
                large &&
                (firstRegion == 0 || Stopwatch.GetElapsedTime(firstRegion).TotalMilliseconds < 360))
            {
                var width = Math.Min(viewport.Width, 968);
                var height = Math.Min(viewport.Height, 222);
                var x = Math.Clamp((int)focus.X - width / 2, 0, viewport.Width - width);
                var y = Math.Clamp((int)focus.Y - height / 2, 0, viewport.Height - height);
                clip = new Avalonia.Rect(x, y, width, height);
            }
            lastCapture = Stopwatch.GetTimestamp();
            var frame = await CaptureFrameAsync(context, clip, token).ConfigureAwait(false);
            if (frame == null)
            {
                previous = null;
                idle = 4;
                continue;
            }
            lock (_gate)
            {
                if (!CanPaint(generation) || viewport != _viewport || presentation != _presentationGeneration)
                {
                    firstRegion = 0;
                    previous = null;
                    continue;
                }
                if (clip != null)
                {
                    if (firstRegion == 0) firstRegion = Stopwatch.GetTimestamp();
                    previous = null;
                    _surface.PresentFrame(frame, viewport, clip);
                    continue;
                }
                var reconciled = firstRegion != 0;
                firstRegion = 0;
                if (previous != null && presented == _presentationGeneration && previous.AsSpan().SequenceEqual(frame))
                {
                    idle = Interactive ? 0 : Math.Min(idle + 1, 8);
                    continue;
                }
                idle = reconciled ? 4 : 0;
                presented = _presentationGeneration;
                previous = frame;
                _surface.PresentFrame(frame, viewport);
            }
        }
    }

    private async Task<byte[]?> CaptureFrameAsync(string context, Avalonia.Rect? clip, CancellationToken cancellationToken)
    {
        try
        {
            var request = new Dictionary<string, object?> { ["context"] = context, ["origin"] = "viewport" };
            if (clip is { } rect)
                request["clip"] = new { type = "box", x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height };
            return await _connection.CaptureAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (GeckoBiDiException) when (clip != null)
        {
            _clipUnavailable = true;
            RequestCapture();
            return null;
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
            ["userActivation"] = false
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
            if (_pointerPressed && _pointerMoved && _pointerButton == "left" && args.Button == "left" && args.X >= 0 && args.Y >= 0)
                syntheticDrop = (_pointerStartX, _pointerStartY, args.X, args.Y);
            _pointerPressed = false;
            _pointerMoved = false;
            _pointerButton = null;
        }
        if (args.Type == "mouseReleased" && (args.X < 0 || args.Y < 0))
        {
            FireAndForget(() => SendVoidAsync("input.releaseActions", new { context = RequireContext() }, _lifetime.Token));
            return;
        }
        if (args.Type == "mouseMoved" || args.Type == "mouseWheel" && args.Buttons == 0)
        {
            QueueMotion(args);
            return;
        }
        FireAndForget(() => DispatchMouseAsync(args, syntheticDrop));
    }

    private void QueueMotion(ChromiumMouseArgs args)
    {
        var generation = Interlocked.Read(ref _documentGeneration);
        lock (_queueGate)
        {
            if (_motion is { } pending && pending.Generation == generation &&
                pending.Last.Type == args.Type && pending.Last.Buttons == args.Buttons && pending.Last.Modifiers == args.Modifiers)
            {
                // Bound drag backlog without skipping every intermediate sample.
                if (args.Type == "mouseMoved" && (args.Buttons == 0 ||
                    Math.Abs(pending.Last.X - args.X) + Math.Abs(pending.Last.Y - args.Y) < 2))
                { pending.Last = args; return; }
                if (args.Type == "mouseWheel" && Math.Abs(pending.Last.X - args.X) < 1 && Math.Abs(pending.Last.Y - args.Y) < 1 &&
                    Math.Sign(pending.Last.DeltaY) == Math.Sign(args.DeltaY) &&
                    Math.Sign(pending.Last.DeltaX) == Math.Sign(args.DeltaX))
                {
                    pending.Last = args with { DeltaX = pending.Last.DeltaX + args.DeltaX, DeltaY = pending.Last.DeltaY + args.DeltaY };
                    return;
                }
            }
            var next = new Motion(args, generation);
            _ = ObserveAsync(Enqueue(async () =>
            {
                ChromiumMouseArgs gesture;
                lock (_queueGate)
                {
                    if (ReferenceEquals(_motion, next)) _motion = null;
                    gesture = next.Last;
                }
                if (Current(generation)) await DispatchMouseAsync(gesture, null).ConfigureAwait(false);
            }, next));
        }
    }

    private async Task DispatchMouseAsync(ChromiumMouseArgs args, (double X, double Y, double X2, double Y2)? syntheticDrop)
    {
        var button = args.Button switch { "middle" => 1, "right" => 2, "back" => 3, "forward" => 4, _ => 0 };
        object[]? pointerActions = args.Type switch
        {
            "mousePressed" => new object[] { PointerMove(args.X, args.Y), PointerButton("pointerDown", button) },
            "mouseMoved" => new object[] { PointerMove(args.X, args.Y) },
            "mouseReleased" => new object[] { PointerMove(args.X, args.Y), PointerButton("pointerUp", button) },
            _ => null
        };
        var context = RequireContext();
        if (args.Type == "mouseWheel")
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
                                ["deltaX"] = (int)Math.Round(args.DeltaX), ["deltaY"] = (int)Math.Round(args.DeltaY), ["duration"] = 0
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
        lock (_gate)
            Volatile.Write(ref _focusRegion, args.Type == "mouseWheel" || args.X < 0 || args.Y < 0 || syntheticDrop != null
                ? null : new FocusRegion(args.X, args.Y, _documentGeneration, _presentationGeneration));
        if (args.Type != "mousePressed")
            InputSettled(args.Type == "mouseMoved" && args.Buttons == 0);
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
            "target.dispatchEvent(mk('dragenter'));if(!target.dispatchEvent(mk('dragover')))target.dispatchEvent(mk('drop'));" +
            "draggable.dispatchEvent(new DragEvent('dragend',{bubbles:true,cancelable:true,clientX:ex,clientY:ey,dataTransfer:dt}));" +
            "try{getSelection().removeAllRanges()}catch(e){}" +
            "return true})()";
        return EvaluateStringAsync(script, _lifetime.Token);
    }

    private static Dictionary<string, object?> PointerMove(double x, double y) => new()
    {
        ["type"] = "pointerMove", ["x"] = (int)Math.Floor(x), ["y"] = (int)Math.Floor(y), ["origin"] = "viewport", ["duration"] = 0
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
            if (ChromiumClipboard.TryGetGesture(args, out var action))
            {
                _suppressedKeyUps.Add(args.Key);
                if (!args.AutoRepeat) QueueClipboard(action, args.Modifiers == 10);
                return;
            }
            var value = GeckoKeyMap.ToWebDriverKey(args);
            _pressedKeys[args.Key] = value;
            if (args.Text is not null) _lastKeyText = args.Text;
            QueueKeyAction("keyDown", value, args.Key);
        }
        else if (args.Type == "keyUp")
        {
            if (_suppressedKeyUps.Remove(args.Key)) return;
            var value = _pressedKeys.Remove(args.Key, out var stored) ? stored : GeckoKeyMap.ToWebDriverKey(args);
            QueueKeyAction("keyUp", value, args.Key);
        }
    }

    private void QueueKeyAction(string type, string value, string key)
    {
        // A large screenshot can occupy the BiDi transport for several key
        // strokes. Preserve every down/up and modifier in the same order,
        // issuing one command for the waiting strokes, never simulated text.
        var generation = Interlocked.Read(ref _documentGeneration);
        var navigates = key is "Tab" or "Enter" or "PageDown" or "PageUp" or "Home" or "End";
        lock (_queueGate)
        {
            if (_keys is { } batch && batch.Generation == generation && !batch.Navigates && batch.Items.Count < 32)
            {
                batch.Items.Add(new { type, value });
                batch.Navigates = navigates;
                return;
            }
            var next = new KeyStrokeBatch(generation) { Navigates = navigates };
            next.Items.Add(new { type, value });
            _ = ObserveAsync(Enqueue(async () =>
            {
                lock (_queueGate) if (ReferenceEquals(_keys, next)) _keys = null;
                if (next.Navigates) Volatile.Write(ref _focusRegion, null);
                if (generation != Interlocked.Read(ref _documentGeneration)) return;
                await SendVoidAsync("input.performActions", new
                {
                    context = RequireContext(),
                    actions = new[] { new { type = "key", id = "keyboard", actions = next.Items } }
                }, _lifetime.Token).ConfigureAwait(false);
                InputSettled();
            }, keys: next));
        }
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
        FireAndForget(async () =>
        {
            await InsertTextAsync(text).ConfigureAwait(false);
            InputSettled();
        });
    }

    private Task InsertTextAsync(string text) => EvaluateStringAsync(
        "(()=>{const t=" + JsonSerializer.Serialize(text) +
        ";try{if(document.execCommand&&document.execCommand('insertText',false,t))return true}catch(e){}return false})()",
        _lifetime.Token);

    private void OnContextAction(object? sender, ChromiumContextAction action)
    {
        if (_retiring || _disposed || _context is null) return;
        QueueClipboard(action, false);
    }

    // Keep each gesture in its original realm and on its original element. A
    // navigation or tab switch must invalidate any queued clipboard/file work.
    private sealed record WebTarget(string Realm, string Node, long Generation, bool Owned);

    private bool Current(long generation)
    {
        lock (_gate) return !_retiring && !_disposed && _pageVisible && !_state.IsLoading &&
            _completedMainFrame != null && generation == Interlocked.Read(ref _documentGeneration);
    }

    private async Task<WebTarget?> ResolveNodeAsync(string expression, long generation, bool clipboard = false)
    {
        if (!Current(generation)) return null;
        var target = new Dictionary<string, object?> { ["context"] = RequireContext() };
        // A same-origin frame's node belongs to a different document. Hold the
        // original node through a private object in this realm for just this gesture.
        if (clipboard)
        {
            target["sandbox"] = _inspectorSandboxName;
            expression = "((node) => node ? { node } : null)(" + expression + ")";
        }
        var value = await SendCommandAsync("script.evaluate", new
        {
            expression, target, awaitPromise = false, resultOwnership = clipboard ? "root" : "none",
            serializationOptions = new { maxDomDepth = 0, maxObjectDepth = 0 }
        }, _lifetime.Token).ConfigureAwait(false);
        if (!value.TryGetProperty("realm", out var realm) ||
            !value.TryGetProperty("result", out var result) ||
            !result.TryGetProperty(clipboard ? "handle" : "sharedId", out var id) ||
            realm.GetString() is not { Length: > 0 } world || id.GetString() is not { Length: > 0 } node) return null;
        return new(world, node, generation, clipboard);
    }

    private async Task ReleaseClipboardTargetAsync(WebTarget target)
    {
        if (!target.Owned || _retiring || _disposed) return;
        using var release = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await SendVoidAsync("script.disown", new
            {
                handles = new[] { target.Node }, target = new { realm = target.Realm }
            }, release.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            EmitDiagnostic("Firefox clipboard handle release ended with " + error.GetType().Name);
        }
    }

    private async Task<string?> CallNodeAsync(WebTarget node, string function, params string[] arguments)
    {
        if (!Current(node.Generation)) return null;
        var result = await SendCommandAsync("script.callFunction", new Dictionary<string, object?>
        {
            ["functionDeclaration"] = function, ["awaitPromise"] = false, ["target"] = new { realm = node.Realm },
            ["this"] = node.Owned ? new { handle = node.Node } : new { sharedId = node.Node },
            ["arguments"] = arguments.Select(value => new { type = "string", value }).ToArray(),
            ["resultOwnership"] = "none"
        }, _lifetime.Token).ConfigureAwait(false);
        if (!Current(node.Generation) || !result.TryGetProperty("result", out var remote) ||
            !remote.TryGetProperty("value", out var data) || data.ValueKind != JsonValueKind.String) return null;
        return data.GetString();
    }

    private void QueueClipboard(ChromiumContextAction action, bool plainOnly)
    {
        var generation = Interlocked.Read(ref _documentGeneration);
        var focus = _surface.ClipboardFocusEpoch;
        FireAndForget(() => HandleClipboardActionAsync(action, generation, focus, plainOnly));
    }

    private async Task HandleClipboardActionAsync(ChromiumContextAction action, long generation, long focus, bool plainOnly)
    {
        async Task<bool> Focused() => Current(generation) && await Avalonia.Threading.Dispatcher.UIThread
            .InvokeAsync(() => _surface.CanUseClipboard && _surface.ClipboardFocusEpoch == focus && Current(generation))
            .GetTask().ConfigureAwait(false);
        if (!await Focused().ConfigureAwait(false)) { EmitDiagnostic("Firefox clipboard lost host focus."); return; }
        var target = await ResolveNodeAsync(ChromiumClipboard.FocusExpression, generation, clipboard: true).ConfigureAwait(false);
        if (target is null) { EmitDiagnostic("Firefox clipboard has no focused element."); return; }
        try
        {
            const string edit = "function(...args) {return JSON.stringify((" + ChromiumClipboard.EditFunction +
                ").apply(this.node, args));}";
            async Task<ChromiumSelectionObservation> ReadSelection(bool cut)
            {
                if (!await Focused().ConfigureAwait(false)) return new(null, true);
                var json = await CallNodeAsync(target, edit, cut ? "cut" : "copy").ConfigureAwait(false);
                if (string.IsNullOrEmpty(json) || !await Focused().ConfigureAwait(false)) return new(null, true);
                using var document = JsonDocument.Parse(json);
                return new(ChromiumClipboard.ParseSelectionValue(document.RootElement), false);
            }
            async Task Edit(string name, string? value, string? png)
            {
                // Keep the original BiDi realm/handle and exact focus, and the
                // original argument shape for select, delete and paste.
                if (!await Focused().ConfigureAwait(false)) return;
                var result = name switch
                {
                    "paste" => await CallNodeAsync(target, edit, name, value ?? "", png ?? "").ConfigureAwait(false),
                    "delete" => await CallNodeAsync(target, edit, name, value ?? "").ConfigureAwait(false),
                    "select" => await CallNodeAsync(target, edit, name).ConfigureAwait(false),
                    _ => throw new ArgumentOutOfRangeException(nameof(name))
                };
                if (name == "paste" && result != "true")
                    EmitDiagnostic(result == null ? "Firefox rejected paste." : "Firefox paste was not applied.");
            }

            var presentation = await ChromiumClipboard.RunOriginalGestureAsync(action, _surface, focus, plainOnly,
                Focused, ReadSelection, Edit).ConfigureAwait(false);
            if (presentation == ChromiumClipboardPresentation.TargetUnavailable)
                EmitDiagnostic("Firefox clipboard target unavailable.");
            else if (presentation == ChromiumClipboardPresentation.SelectionUnavailable)
                EmitDiagnostic("Firefox clipboard selection unavailable.");
            if (presentation != ChromiumClipboardPresentation.Observe) return;
        }
        finally { await ReleaseClipboardTargetAsync(target).ConfigureAwait(false); }
        RequestCapture();
    }

    private void OnHostDrag(object? sender, ChromiumHostDragArgs args)
    {
        var generation = Interlocked.Read(ref _documentGeneration);
        if (Current(generation)) FireAndForget(() => DispatchHostDragAsync(args, generation));
    }

    private async Task DispatchHostDragAsync(ChromiumHostDragArgs args, long generation)
    {
        var point = FormattableString.Invariant($"document.elementFromPoint({args.X},{args.Y})");
        var target = await ResolveNodeAsync(point, generation).ConfigureAwait(false);
        if (target == null) return;
        var files = new List<object>();
        if (args.Type == "drop")
        {
            long total = 0;
            foreach (var path in args.Files)
            {
                if (!Current(generation)) return;
                var info = new FileInfo(path);
                if (!info.Exists || info.LinkTarget != null || info.Length > 8 * 1024 * 1024 ||
                    total + info.Length > 8 * 1024 * 1024 || files.Count >= 16) return;
                var bytes = new byte[checked((int)info.Length)];
                total += bytes.Length;
                await using (var stream = info.OpenRead())
                {
                    await stream.ReadExactlyAsync(bytes, _lifetime.Token).ConfigureAwait(false);
                    if (stream.Length != bytes.Length) return;
                }
                var type = info.Extension.ToLowerInvariant() switch
                {
                    ".txt" => "text/plain", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
                    ".webp" => "image/webp", ".pdf" => "application/pdf", ".csv" => "text/csv",
                    _ => "application/octet-stream"
                };
                files.Add(new { name = info.Name, type, data = Convert.ToBase64String(bytes) });
            }
        }
        const string dispatch = """
            function(payload) {
              const {x, y, event, text, files} = JSON.parse(payload);
              if (!this.isConnected || this.ownerDocument.elementFromPoint(x, y) !== this) return '';
              const dt = new DataTransfer();
              if (text) dt.setData('text/plain', text);
              for (const f of files) {
                const bytes = Uint8Array.from(atob(f.data), c => c.charCodeAt(0));
                dt.items.add(new File([bytes], f.name, {type: f.type}));
              }
              const fire = type => this.dispatchEvent(new DragEvent(type, {
                bubbles:true, cancelable:true, composed:true, clientX:x, clientY:y, dataTransfer:dt
              }));
              if (event === 'dragEnter') fire('dragenter');
              else if (event === 'dragCancel') fire('dragleave');
              else if (!fire('dragover') && event === 'drop' && this.isConnected) fire('drop');
              return 'complete';
            }
            """;
        await CallNodeAsync(target, dispatch, JsonSerializer.Serialize(new
        {
            x = args.X, y = args.Y, @event = args.Type, text = args.Text ?? "", files
        })).ConfigureAwait(false);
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
        if (_websiteClock != null)
        {
            try { await _websiteClock.ConfigureAwait(false); }
            catch (Exception error) { failures.Add(error); }
        }
        if (_frames is { } frames)
        {
            try { await frames.ConfigureAwait(false); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception error) { failures.Add(error); }
        }
        await _surface.CloseFrameDecoderAsync().ConfigureAwait(false);
        _captureWake.Dispose();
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
