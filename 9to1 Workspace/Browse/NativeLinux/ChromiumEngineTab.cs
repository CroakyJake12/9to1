using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Haven.Browser;
using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Browse;

/// <summary>
/// One canonical Browse tab backed by an installed headless Chromium renderer.
/// The tab owns a distinct CDP page target inside the shared per-profile process
/// and drives it exclusively through the DevTools protocol. After attaching and
/// enabling the blank target it genuinely navigates to the requested address.
/// Real browser/page events drive state, titles, history, back/forward and the
/// canonical PageCommitted signal (only emitted at genuine load completion when
/// the final address is safe). Popups are attributed by opener target id and
/// routed through canonical Browse boundaries or denied — never auto-granted.
/// </summary>
internal sealed partial class ChromiumEngineTab : IBrowseNativeEngineTab, IBrowseNativeSelectedEnginePresentation, IBrowseOriginalPageCommitSource, IBrowseEngineRetirementGuard, IBrowseOriginalDownloadContentSource, IBrowseOriginalPendingDownloadSource
{
    private readonly Uri _initialAddress;
    private readonly BrowserRenderingPreferences _rendering;
    private readonly ChromiumLease _lease;
    private readonly IChromiumEndpoint _connection;
    private readonly IChromiumEngineView _view;
    private readonly BrowserDownloadTransport? _downloadTransport;
    private readonly IBrowserNativeDownloadService? _nativeDownloads;
    private readonly bool _private;
    private ChromiumResponseDownloadBridge? _responseDownloads;
    private readonly object _gate = new();
    private readonly object _sourceGate = new();
    private readonly List<Task> _sourceTasks = [];
    private readonly List<Exception> _sourceFailures = [];
    private string? _targetId, _sessionId;
    private Uri? _committedAddress;
    private Uri? _loadingMainFrame;
    private Uri? _completedMainFrame;
    public Uri? CompletedMainFrame
    {
        get { lock (_gate) return _disposed || _retiring || _state.IsLoading ? null : _completedMainFrame; }
    }
    private bool _navigationBlocked;
    private long _documentGeneration;
    private string? _mainFrameId;
    private BrowserSnapshot _state;
    private bool _retiring, _disposed;
    private Task? _closeTask;
    private string _stage = "idle";
    private bool _instrumentInit;
    private readonly Dictionary<string, int> _lifecycleCounts = new(StringComparer.Ordinal);
    private long _framesAccepted;
    private bool _firstFrameReported;
    private bool _retryGeometry;
    private int _publishDiagCount;
    private string? _lastKeyText;
    private ChromiumViewport _viewport = ChromiumViewport.Default;
    private ChromiumViewport _frameViewport = ChromiumViewport.Default;
    private ChromiumViewport? _pendingViewport;
    private Task? _viewportUpdate;
    private bool _viewportReady;

    // The native lossless stream normally satisfies the initial frame request.
    // Use a one-off still for an idle renderer after resize or restoration.
    private static readonly TimeSpan SettledFrameDebounce = TimeSpan.FromMilliseconds(325);
    private readonly CancellationTokenSource _settledCaptureLifetime = new();
    private long _contentRevision;
    private long _settledRevision;
    private long _lastFrameTimestamp;
    private int _settledPump;
    private int _reportedSettledFailure;
    private byte[]? _lastStreamFrame;
    private ChromiumViewport? _lastStreamViewport;
    private long _lastStreamGeneration;

    // Only the original native tab owns this bounded quiet-input fallback. A
    // protocol acknowledgement is not itself evidence of a fresh visible frame.
    private sealed record InteractiveCapture(ChromiumFrameScope Scope, long AfterArrival, long AcknowledgedAt, long Version);
    private long _presentationGeneration;
    private long _frameArrival;
    private long _interactiveVersion;
    private InteractiveCapture? _interactiveCapture;
    private long _streamOffered, _streamRejected, _streamDuplicate, _streamAcknowledged, _streamStarts, _streamStops;
    private long _inputAcknowledged, _inputStillAttempts;
    private int _frameSummaryReports;

    // Drag state shared between UI input events and CDP dragIntercepted events.
    private readonly object _dragGate = new();
    private JsonElement? _interceptedDragData;
    private bool _hostDragActive;
    private double _lastMouseX, _lastMouseY;
    private int _mouseButtons;
    private int _lastMouseModifiers;
    private readonly HashSet<string> _suppressedKeyUps = new(StringComparer.Ordinal);

    // Popup diagnostics observe only the exact existing owner and never mint
    // admission. Browser-root counts are deliveries to THIS tab's observer,
    // not browser popup counts; openerless or foreign targets are unattributed.
    // Retain only bounded IDs whose original targetCreated named our opener;
    // never retain or print URL text, names, feature strings or actor guesses.
    private const int MaxObservedPopupTargets = 64;
    private const int MaxPopupObservationReports = 24;
    private readonly object _popupObservationGate = new();
    private readonly HashSet<string> _observedPopupTargets = new(StringComparer.Ordinal);
    private enum PopupUrlKind { Missing, Empty, Blank, WebScheme, Other, Malformed, Oversize, Count }
    private readonly long[] _popupCreatedUrl = new long[(int)PopupUrlKind.Count];
    private readonly long[] _popupChangedUrl = new long[(int)PopupUrlKind.Count];
    private long _popupIntent, _popupRootCreated, _popupRootMalformed, _popupRootSelf;
    private long _popupNoOpenerPage, _popupNoOpenerOther, _popupForeignOpener, _popupExactOpener;
    private long _popupExactPage, _popupExactOtherType, _popupExactMissingType, _popupUntracked, _popupDuplicate;
    private long _popupKnownChanged, _popupKnownChangedNoOpener, _popupKnownChangedOtherOpener, _popupKnownDestroyed;
    private long _popupCloseIssued, _popupCloseTrue, _popupCloseFalse, _popupCloseResultUnknown, _popupCloseFault;
    private int _popupObservationReports;

    // Bounded set of known lifecycle events we care about for stall diagnosis. Only
    // these are recorded/emitted, so the diagnostic dictionary never grows with
    // arbitrary/unrelated method keys.
    private static readonly HashSet<string> _trackedLifecycleEvents = new(StringComparer.Ordinal)
    {
        "Page.frameNavigated",
        "Page.frameStoppedLoading",
        "Page.loadEventFired",
        "Page.lifecycleEvent",
        "Page.screencastFrame",
        "Fetch.requestPaused",
        "Inspector.targetCrashed"
    };

    /// <summary>Optional per-instance diagnostic sink used in place of Console.Error
    /// so tests can capture the bounded safe context without globally mutating the
    /// process console. Production leaves this null (direct Console.Error).</summary>
    internal Action<string>? DiagnosticSink;

    private void EmitDiagnostic(string line)
    {
        try { if (DiagnosticSink is not null) DiagnosticSink(line); else Console.Error.WriteLine(line); }
        catch { /* diagnostics are best-effort and never fatal */ }
    }

    public ChromiumEngineTab(BrowseEngineTabRequest request, ChromiumLease lease, IChromiumEngineView? engineView = null,
        BrowserDownloadTransport? downloadTransport = null, IBrowserNativeDownloadService? nativeDownloads = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        _initialAddress = request.InitialAddress;
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _connection = _lease.Connection;
        _rendering = request.Rendering;
        _view = engineView ?? new ChromiumEngineSurface(_rendering.ForceSystemDpi);
        if ((downloadTransport is null) != (nativeDownloads is null)) throw new ArgumentException("The same transport and approval owner are required together.");
        _downloadTransport = downloadTransport; _nativeDownloads = nativeDownloads;
        _websites = request.WebsitePolicy;
        _inspectorPreferences = request.InspectorPreferences;
        _private = request.Privacy == BrowserTabPrivacy.Private;
        _state = new BrowserSnapshot(request.InitialAddress, request.InitialAddress.Host, false, false, false, "Chromium is connecting.");
        if (_view is ChromiumEngineSurface surface)
        {
            surface.MouseGesture += OnMouse;
            surface.ViewportChanged += OnViewportChanged;
            surface.KeyGesture += OnKey;
            surface.TextGesture += OnText;
            surface.HostDragGesture += OnHostDrag;
            surface.ContextAction += OnContextAction;
        }
    }

    public Control OriginalNativeView => _view.View;
    public bool CanRetireOriginalView => _responseDownloads?.CanRetireOriginal ?? true;
    public IBrowserOriginalDownloadContent? ObserveOriginalDownloadContent(BrowserDownloadRecord currentCanonicalRow) =>
        _responseDownloads?.ObserveOriginalDownloadContent(currentCanonicalRow);
    public bool IsOriginalPendingDownload(BrowserPendingAction samePendingAction) =>
        !_retiring && !_disposed && _responseDownloads?.IsOriginalPendingDownload(samePendingAction) == true;
    public BrowserSnapshot State { get { lock (_gate) return _state; } }

    public event EventHandler<BrowserSnapshot>? StateChanged;
    public event EventHandler<BrowsePopupRequest>? PopupRequested;
    public event EventHandler<BrowseEngineCrash>? Crashed;
    public event EventHandler<BrowserSnapshot>? PageCommitted;

    internal ChromiumLease Lease => _lease;
    internal IChromiumEndpoint Connection => _connection;

    internal async Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var initialAssessment = ChromiumNavigationPolicy.Assess(_initialAddress);
        if (!initialAssessment.IsAllowed) throw new ArgumentException(initialAssessment.Reason, nameof(_initialAddress));

        _stage = "attach";
        // Creating a foreground CDP target itself can change the active browser
        // target. Keep its actual correlated acquisition within the profile's
        // activation serial, recording the target even if caller cancellation
        // arrives after admission, then restore the selected original sibling.
        await _lease.BootstrapActivationAsync(async () =>
        {
            _targetId = await _connection.CreateTargetAsync("about:blank", CancellationToken.None).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        _sessionId = await _connection.AttachAsync(_targetId!, cancellationToken).ConfigureAwait(false);
        if (_downloadTransport is not null && _nativeDownloads is not null)
            _responseDownloads = new(_connection, _sessionId, () => _committedAddress ?? State.Address,
                _private, _downloadTransport, _nativeDownloads, message =>
                {
                    if (!_retiring && !_disposed)
                        Publish(State with { Address = _committedAddress ?? State.Address, IsLoading = false, Status = message });
                });
        _connection.Recv += OnCdpEvent;

        try
        {
            // Instrument only the bounded initialization command batch so diagnostics
            // are low-volume (one begin/ok per init command) and never flood later
            // input/navigation traffic.
            _instrumentInit = true;
            _stage = "enable";
            await SendVoidAsync("Page.enable", null, cancellationToken).ConfigureAwait(false);
            await SendVoidAsync("Page.setLifecycleEventsEnabled", new Dictionary<string, object?> { ["enabled"] = true }, cancellationToken).ConfigureAwait(false);
            await SendVoidAsync("Runtime.enable", null, cancellationToken).ConfigureAwait(false);
            // These controls are per page session. An unset preference leaves
            // existing engine or enterprise restrictions untouched.
            if (_rendering.DoNotTrack)
                await SendVoidAsync("Network.setExtraHTTPHeaders", new { headers = new { DNT = "1" } },
                    cancellationToken).ConfigureAwait(false);
            if (_rendering.BlockThirdPartyCookiesInChromium)
                await SendVoidAsync("Network.setCookieControls", new { enableThirdPartyCookieRestriction = true },
                    cancellationToken).ConfigureAwait(false);
            // Intercept requests BEFORE any forbidden document loads so the HTTP(S)-only
            // top-level document/redirect policy is enforced up front, not after a bad
            // frame has already navigated. Subresources are continued; only Document
            // requests are assessed.
            await SendVoidAsync("Fetch.enable", new Dictionary<string, object?>
            {
                ["patterns"] = new object[] {
                    new { urlPattern = "*", resourceType = "Document", requestStage = "Request" },
                    new { urlPattern = "*", resourceType = "Document", requestStage = "Response" }
                },
                ["handleAuthRequests"] = false
            }, cancellationToken).ConfigureAwait(false);
            // Deny downloads by default; nothing is ever auto-downloaded or auto-granted.
            await SendVoidAsync("Browser.setDownloadBehavior", new Dictionary<string, object?> { ["behavior"] = "deny" }, cancellationToken).ConfigureAwait(false);
            // Page-initiated HTML5 drags pause after dragIntercepted so the host can drive
            // dragEnter/dragOver/drop through CDP instead of waiting for a native window.
            try
            {
                await SendVoidAsync("Input.setInterceptDrags", new Dictionary<string, object?> { ["enabled"] = true }, cancellationToken).ConfigureAwait(false);
            }
            catch (ChromiumCdpException)
            {
                EmitDiagnostic("drag interception unavailable");
            }
            // Browser-level target discovery (a browser command, not a page-session
            // command). Genuine new pages are attributed by opener id in HandleTargetCreated.
            await SendBrowserAsync("Target.setDiscoverTargets", new Dictionary<string, object?> { ["discover"] = true }, cancellationToken).ConfigureAwait(false);

            // The emulated CSS viewport follows the actual control and monitor DPI.
            _stage = "viewport";
            _viewport = (_view as ChromiumEngineSurface)?.RequestedViewport ?? ChromiumViewport.Default;
            await SetViewportMetricsAsync(_viewport, cancellationToken).ConfigureAwait(false);

            // Activate the stable blank target: it is unambiguously active here,
            // before any navigation. Page.bringToFront then succeeds.
            // Establish capture on THIS stable active owned page, before navigation.
            // The observed native failure (CDP-32000 "Not attached to an active
            // page" at stage=capture) happens when startScreencast is requested
            // right after navigate, while the new document is not yet committed/
            // active. Serialize the exact blank-page activation + capture together
            // and restore the latest selected sibling before leaving bootstrap.
            // This temporary activation does not mint a selected-tab grant.
            await _lease.BootstrapActivationAsync(async () =>
            {
                _stage = "activate";
                await SendVoidAsync("Page.bringToFront", null, CancellationToken.None).ConfigureAwait(false);
                _stage = "capture";
                await StartCaptureAsync(_viewport, CancellationToken.None).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _viewportReady = true;
                if (_view is ChromiumEngineSurface actualSurface && actualSurface.RequestedViewport != _viewport)
                    _pendingViewport = actualSurface.RequestedViewport;
                SchedulePresentationLocked();
            }
            RequestSettledCapture();

            Publish(_state with { Status = "Chromium page is ready." });
            _stage = "navigate";
            await NavigateAsync(_initialAddress, cancellationToken).ConfigureAwait(false);
            _websiteClock = _websites?.ObserveAsync(() => _pageVisible ? CompletedMainFrame : null,
                RestrictWebsiteAsync, _settledCaptureLifetime.Token);
        }
        catch
        {
            // A failed tab must not leave its event subscription behind.
            _connection.Recv -= OnCdpEvent;
            _stage = "failed";
            throw;
        }
        finally
        {
            _instrumentInit = false;
        }
    }

    private async Task SetViewportMetricsAsync(ChromiumViewport viewport, CancellationToken token)
    {
        await SendVoidAsync("Emulation.setDeviceMetricsOverride", new Dictionary<string, object?>
        {
            ["width"] = viewport.Width, ["height"] = viewport.Height,
            ["screenWidth"] = viewport.ScreenWidth, ["screenHeight"] = viewport.ScreenHeight,
            ["deviceScaleFactor"] = viewport.Scale, ["mobile"] = false
        }, token).ConfigureAwait(false);
        lock (_gate)
        {
            _frameViewport = viewport;
            _lastStreamFrame = null;
            _retryGeometry = true;
        }
        if (_view is ChromiumEngineSurface surface)
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => surface.ApplyViewport(viewport)).GetTask().ConfigureAwait(false);
    }

    private async Task StartCaptureAsync(ChromiumViewport viewport, CancellationToken token)
    {
        // Native PNG avoids both JPEG colour bleed on fine text and a
        // self-triggering second screenshot stream on high-DPI monitors.
        await SendVoidAsync("Page.startScreencast", new Dictionary<string, object?>
        {
            ["format"] = "png", ["maxWidth"] = viewport.ScaledCaptureWidth,
            ["maxHeight"] = viewport.ScaledCaptureHeight, ["everyNthFrame"] = 1
        }, token).ConfigureAwait(false);
        lock (_gate) _captureActive = true;
    }

    private bool _pageVisible = true;
    private bool _pageSelected;
    private bool _captureActive = true;
    private bool _visibilityPending;
    private bool _activationPending;
    private long _selectionVersion;
    private ChromiumProfilePool.Selection? _selectedActivation;
    private int _activationDiagnostics;

    // Resize and visibility share one owner. The old independent drains could
    // leave a resize stranded behind a tab switch, or resume a now hidden tab.
    private readonly SemaphoreSlim _presentation = new(1, 1);

    public void SetBrowsePageVisible(bool visible)
    {
        lock (_gate)
            SetOriginalPresentationLocked(visible, visible && _pageSelected);
    }

    public void SetBrowsePagePresentation(bool visible, bool selected)
    {
        lock (_gate)
            SetOriginalPresentationLocked(visible, visible && selected);
    }

    private void SetOriginalPresentationLocked(bool visible, bool selected)
    {
        if (_retiring || _disposed) return;
        if (_pageVisible != visible || _pageSelected != selected) AdvancePresentationLocked();
        if (_pageVisible != visible)
        {
            _pageVisible = visible;
            _lastStreamFrame = null;
            _visibilityPending = true;
        }
        if (_pageSelected != selected)
        {
            _pageSelected = selected;
            var generation = ++_selectionVersion;
            _activationPending = selected;
            if (selected)
            {
                // The generic host publishes only its original admitted ready page;
                // a remembered URL or visible split pane is not a selection grant.
                var target = _targetId ?? throw new InvalidOperationException("The original selected Chromium target is unavailable.");
                var session = _sessionId ?? throw new InvalidOperationException("The original selected Chromium session is unavailable.");
                _selectedActivation = _lease.Select(target, session,
                    () => OriginalSelectionCurrent(generation, target, session),
                    () => ActivateOriginalSelectedTargetAsync(generation, target, session));
            }
            else
            {
                _selectedActivation = null;
                _lease.WithdrawSelection();
            }
        }
        SchedulePresentationLocked();
    }

    private bool OriginalSelectionCurrent(long generation, string target, string session)
    {
        lock (_gate)
            return !_retiring && !_disposed && _pageVisible && _pageSelected &&
                _selectionVersion == generation && _targetId == target && _sessionId == session;
    }

    // Only the retained exact selection in the shared profile entry can invoke
    // this command. Always check again after actual acknowledgement before
    // publishing presentation work; no navigation or input replay.
    private async Task ActivateOriginalSelectedTargetAsync(long generation, string target, string session)
    {
        if (!OriginalSelectionCurrent(generation, target, session)) return;
        await SendVoidAsync("Page.bringToFront", null, CancellationToken.None).ConfigureAwait(false);
        if (!OriginalSelectionCurrent(generation, target, session)) return;
        if (Interlocked.Increment(ref _activationDiagnostics) <= 16)
            EmitDiagnostic($"Chromium selected target activated selection={generation} target={target} session={session}");
        RequestSettledCapture();
    }

    private void OnViewportChanged(object? sender, ChromiumViewport viewport)
    {
        lock (_gate)
        {
            if (_retiring || _disposed) return;
            AdvancePresentationLocked();
            _pendingViewport = viewport;
            _lastKeyText = null;
            SchedulePresentationLocked();
        }
    }

    private void SchedulePresentationLocked()
    {
        if (!_viewportReady || _viewportUpdate != null || (!_visibilityPending && !_activationPending && _pendingViewport == null)) return;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try { _viewportUpdate = QueueInputAsync(() => DrainPresentationAsync(start.Task)); }
        catch { start.TrySetCanceled(); throw; }
        start.SetResult();
    }

    private async Task DrainPresentationAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var retries = 0;
        try
        {
            while (true)
            {
                await _presentation.WaitAsync().ConfigureAwait(false);
                try
                {
                    bool visible, active, resize;
                    ChromiumViewport next;
                    ChromiumProfilePool.Selection? selection;
                    lock (_gate)
                    {
                        if (_retiring || _disposed || (!_visibilityPending && !_activationPending && _pendingViewport == null)) return;
                        next = _pendingViewport ?? _viewport;
                        _pendingViewport = null;
                        _visibilityPending = false;
                        visible = _pageVisible;
                        active = _captureActive;
                        resize = _viewport != next;
                        selection = _activationPending && _pageSelected ? _selectedActivation : null;
                        _activationPending = false;
                    }
                    if (active && (!visible || resize || selection is not null))
                    {
                        await SendVoidAsync("Page.stopScreencast", null, CancellationToken.None).ConfigureAwait(false);
                        lock (_gate) _captureActive = false;
                    }
                    if (resize || visible && !active)
                    {
                        await SetViewportMetricsAsync(next, CancellationToken.None).ConfigureAwait(false);
                        lock (_gate) _viewport = next;
                    }
                    lock (_gate)
                    {
                        if (!_pageVisible || _retiring) continue;
                        if (_pendingViewport != null || _activationPending)
                        {
                            // A second resize may supersede the geometry work while
                            // the initial selection has not yet activated. Keep only
                            // the SAME still-current pending selection for the next pass.
                            if (selection is not null && _pageSelected && ReferenceEquals(_selectedActivation, selection))
                                _activationPending = true;
                            continue;
                        }
                    }
                    if (selection is not null)
                    {
                        var activated = await _lease.ActivateSelectedAsync(selection, CancellationToken.None).ConfigureAwait(false);
                        lock (_gate)
                        {
                            if (!_pageVisible || _retiring || _pendingViewport != null || _activationPending) continue;
                            // A visible but no longer selected split pane still owns its
                            // own capture. Never restore an expired selection claim.
                            if (!activated && _pageSelected && ReferenceEquals(_selectedActivation, selection)) return;
                        }
                    }
                    if (!_captureActive) await StartCaptureAsync(next, CancellationToken.None).ConfigureAwait(false);
                    lock (_gate)
                        if (!_pageVisible || _retiring || _pendingViewport != null || _activationPending) continue;
                    RequestSettledCapture();
                    retries = 0;
                }
                catch (ChromiumCdpException) when (!_retiring)
                {
                    if (++retries > 2)
                    {
                        EmitDiagnostic("The renderer did not acknowledge the viewport change.");
                        return;
                    }
                    lock (_gate)
                    {
                        _pendingViewport ??= (_view as ChromiumEngineSurface)?.RequestedViewport ?? _viewport;
                        _visibilityPending = true;
                        if (_pageSelected && _selectedActivation is not null) _activationPending = true;
                    }
                    await Task.Delay(35 * retries).ConfigureAwait(false);
                }
                finally { _presentation.Release(); }
            }
        }
        finally
        {
            lock (_gate)
            {
                _viewportUpdate = null;
                if (!_retiring && !_disposed) SchedulePresentationLocked();
            }
        }
    }

    // ---- IEmbeddedBrowserHost ----

    public async Task NavigateAsync(Uri address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var assessment = ChromiumNavigationPolicy.Assess(address);
        if (!assessment.IsAllowed) throw new ArgumentException(assessment.Reason, nameof(address));
        if (_websites?.Check(address) is { } decision)
        {
            if (decision.Refusal != null)
            {
                await LeaveRestrictedWebsiteAsync(decision.Refusal, address).ConfigureAwait(false);
                return;
            }
            address = decision.Destination;
        }
        _websiteRefusal = null;
        lock (_gate) _loadingMainFrame = _completedMainFrame = null;
        Publish(State with { Address = address, Title = address.Host, IsLoading = true, Status = "Loading…" });
        var result = await SendCommandAsync("Page.navigate", new Dictionary<string, object?> { ["url"] = address.AbsoluteUri }, cancellationToken).ConfigureAwait(false);
        if (result.TryGetProperty("errorText", out var error) && error.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(error.GetString()))
            Publish(State with { IsLoading = false, Status = "Chromium could not load this page." });
    }

    public Task GoBackAsync(CancellationToken cancellationToken) => HistoryStepAsync(-1, cancellationToken);
    public Task GoForwardAsync(CancellationToken cancellationToken) => HistoryStepAsync(+1, cancellationToken);

    private async Task HistoryStepAsync(int delta, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var result = await SendCommandAsync("Page.getNavigationHistory", null, cancellationToken).ConfigureAwait(false);
        if (!result.TryGetProperty("entries", out var entries) || !result.TryGetProperty("currentIndex", out var indexEl))
            return;
        var current = indexEl.GetInt32();
        var target = current + delta;
        if (target < 0 || target >= entries.GetArrayLength())
        {
            Publish(State with { Status = delta < 0 ? "No previous page." : "No forward page." });
            return;
        }
        if (!Uri.TryCreate(entries[target].GetProperty("url").GetString(), UriKind.Absolute, out var expected) ||
            !ChromiumNavigationPolicy.Assess(expected).IsAllowed || expected.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("This history entry is unavailable.");
        if (_websites?.Check(expected) is { } rule && (rule.Refusal != null || rule.Destination != expected))
        {
            await NavigateAsync(expected, cancellationToken).ConfigureAwait(false);
            return;
        }
        var entryId = entries[target].GetProperty("id").GetInt32();
        _ = await SendCommandAsync("Page.navigateToHistoryEntry", new Dictionary<string, object?> { ["entryId"] = entryId }, cancellationToken).ConfigureAwait(false);
        Publish(State with { CanGoBack = target > 0, CanGoForward = target < entries.GetArrayLength() - 1 });
    }

    public Task ReloadAsync(CancellationToken cancellationToken) =>
        _websiteRefusal != null && State.Address is { } address
            ? NavigateAsync(address, cancellationToken) : SendVoidAsync("Page.reload", null, cancellationToken);
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        if (_responseDownloads is not null) await _responseDownloads.WithdrawPendingAsync(cancellationToken).ConfigureAwait(false);
        await SendVoidAsync("Page.stopLoading", null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(script);
        var result = await SendCommandAsync("Runtime.evaluate", new Dictionary<string, object?>
        {
            ["expression"] = script,
            ["returnByValue"] = true
        }, cancellationToken).ConfigureAwait(false);
        if (result.TryGetProperty("exceptionDetails", out _)) return null;
        if (result.TryGetProperty("result", out var value) && value.TryGetProperty("value", out var primitive) &&
            primitive.ValueKind != JsonValueKind.Null && primitive.ValueKind != JsonValueKind.Undefined)
            return primitive.ToString();
        return null;
    }

    public Task OpenDeveloperToolsAsync(CancellationToken cancellationToken)
        => throw new NotSupportedException("This Chromium engine does not expose an in-process DevTools surface.");

    // ---- CDP event handling ----

    private void OnCdpEvent(object? sender, CdpEvent e)
    {
        if (_disposed) return;
        if (e.SessionId is null)
        {
            // Browser-level events are not attached to a page session.
            if (e.Method == "Target.targetCreated")
            {
                // The existing original handling/close is not held behind
                // diagnostic parsing or logging. Never mask its real failure.
                try { HandleTargetCreated(e.Params); }
                finally
                {
                    try { ObservePopupTargetCreated(e.Params); }
                    catch { /* observation alone cannot affect the original handling */ }
                }
            }
            else if (e.Method is "Target.targetInfoChanged" or "Target.targetDestroyed")
            {
                try { ObserveKnownPopupLifetime(e.Method, e.Params); }
                catch { /* observation alone cannot fault the shared receive loop */ }
            }
            return;
        }
        if (e.SessionId != _sessionId) return;
        if (e.Method == "Page.windowOpen")
        {
            // This is an intent event on the original page session only; it
            // supplies no target receipt or trusted actor and does not admit one.
            lock (_popupObservationGate) ++_popupIntent;
            ReportPopupObservation("page-intent");
        }
        // Record the first occurrence of each known owned lifecycle event (name +
        // count only; never URL/params/body) so a white-viewport stall can be pinned
        // to whether navigation/load/commit events ever arrive on our session. The
        // set is bounded to known event names.
        if (_trackedLifecycleEvents.Contains(e.Method))
        {
            _lifecycleCounts.TryGetValue(e.Method, out var prior);
            var count = prior + 1;
            _lifecycleCounts[e.Method] = count;
            if (prior == 0 && !_disposed)
                EmitDiagnostic($"lifecycle event={e.Method} count={count}");
        }
        switch (e.Method)
        {
            case "Page.navigatedWithinDocument":
                HandleSameDocument(e.Params);
                break;
            case "Page.frameNavigated":
                HandleFrameNavigated(e.Params);
                break;
            case "Page.loadEventFired":
                HandleLoadEventFired();
                break;
            case "Page.frameStoppedLoading":
                if (_mainFrameId is not null && e.Params.TryGetProperty("frameId", out var stopped) &&
                    stopped.GetString() == _mainFrameId && !_navigationBlocked) HandleLoadEventFired();
                break;
            case "Page.screencastFrame":
                HandleScreencastFrame(e.Params);
                break;
            case "Input.dragIntercepted":
                HandleDragIntercepted(e.Params);
                break;
            case "Fetch.requestPaused":
                HandleFetchRequestPaused(e.Params);
                break;
            case "Page.javascriptDialogOpening":
                // No automatic dialog grants; the dialog is dismissed by the page
                // or left pending. We never auto-accept side effects.
                _ = QueueInputAsync(() => SendVoidAsync("Page.handleJavaScriptDialog", new Dictionary<string, object?> { ["accept"] = false }, CancellationToken.None));
                break;
            case "Inspector.targetCrashed":
                Crash("Chromium renderer crashed.");
                break;
        }
    }

    private void HandleSameDocument(JsonElement parameters)
    {
        if (_mainFrameId == null || !parameters.TryGetProperty("frameId", out var frame) ||
            frame.GetString() != _mainFrameId || !parameters.TryGetProperty("url", out var url) ||
            !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || !ChromiumNavigationPolicy.Assess(address).IsAllowed) return;
        BrowserSnapshot snapshot;
        lock (_gate)
        {
            if (_retiring || _disposed || _websiteRefusal != null || _navigationBlocked ||
                _committedAddress?.GetLeftPart(UriPartial.Authority) != address.GetLeftPart(UriPartial.Authority)) return;
            _committedAddress = address;
            if (_loadingMainFrame != null) _loadingMainFrame = address;
            else _completedMainFrame = address;
            snapshot = _state = _state with
            {
                Address = address, IsLoading = _loadingMainFrame != null,
                Status = _loadingMainFrame == null ? "Page updated." : "Loading…"
            };
        }
        // A route change is not a new document or a new popup approval.
        StateChanged?.Invoke(this, snapshot);
        _ = QueueInputAsync(RefreshHistoryStateAsync);
        RequestSettledCapture();
    }

    private void HandleFrameNavigated(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("frame", out var frame) || frame.TryGetProperty("parentId", out _)) return;
        if (!frame.TryGetProperty("url", out var urlElement) || urlElement.ValueKind != JsonValueKind.String) return;
        if (!Uri.TryCreate(urlElement.GetString(), UriKind.Absolute, out var uri)) return;

        lock (_gate) _loadingMainFrame = _completedMainFrame = null;
        var assessment = ChromiumNavigationPolicy.Assess(uri);
        if (!assessment.IsAllowed)
        {
            // A redirect/new-target reached an unsafe (internal/file) document; refuse
            // to surface it as a commit.
            lock (_gate)
            {
                _navigationBlocked = true;
                // Invalidate only extra presentation receipts, not the existing
                // navigation decision or the engine's retained source.
                AdvancePresentationLocked();
            }
            Publish(State with { IsLoading = false, Status = assessment.Reason });
            return;
        }

        if (uri.Scheme == "about" && _websiteRefusal != null) return;
        if (_websites?.Check(uri) is { } decision)
        {
            if (decision.Refusal != null)
            {
                _ = QueueInputAsync(() => LeaveRestrictedWebsiteAsync(decision.Refusal, uri));
                return;
            }
            if (decision.Destination != uri)
            {
                _ = QueueInputAsync(() => NavigateAsync(decision.Destination, CancellationToken.None));
                return;
            }
        }
        _websiteRefusal = null;
        _navigationBlocked = false;
        _mainFrameId = frame.TryGetProperty("id", out var id) ? id.GetString() : null;
        _committedAddress = uri;
        long generation;
        lock (_gate)
        {
            generation = ++_documentGeneration;
            AdvancePresentationLocked();
            _loadingMainFrame = uri;
        }
        var restored = parameters.TryGetProperty("type", out var type) && type.GetString() == "BackForwardCacheRestore";
        if (restored && _view is ChromiumEngineSurface surface) surface.InvalidateDocument();
        Publish(State with
        {
            Address = uri,
            Title = uri.Host,
            IsLoading = true,
            Status = "Loading…"
        });
        if (restored)
        {
            // A cached renderer has already loaded. There may be no second
            // loadEventFired, or another paint until the user interacts.
            HandleLoadEventFired();
            _ = QueueInputAsync(() => RefreshRestoredFrameAsync(generation));
        }
    }

    private async Task RefreshRestoredFrameAsync(long generation)
    {
        // Chrome announces the document before the replacement render widget
        // is active. Do not navigate a second time (in particular, never replay
        // a form submission). Only retry the idempotent presentation step.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(40 << attempt).ConfigureAwait(false);
            await _presentation.WaitAsync().ConfigureAwait(false);
            try
            {
                ChromiumViewport viewport;
                ChromiumProfilePool.Selection? selection;
                lock (_gate)
                {
                    if (!_pageVisible || _retiring || generation != _documentGeneration) return;
                    viewport = _frameViewport;
                    selection = _pageSelected ? _selectedActivation : null;
                }
                if (selection is null)
                {
                    // A visible unselected split pane may refresh its own still,
                    // but it cannot seize the process foreground on BFCache restore.
                    RequestSettledCapture();
                    return;
                }
                if (!await _lease.ActivateSelectedAsync(selection, CancellationToken.None).ConfigureAwait(false)) return;
                lock (_gate)
                    if (!_pageVisible || _retiring || generation != _documentGeneration ||
                        !ReferenceEquals(_selectedActivation, selection)) return;
                await SendVoidAsync("Page.stopScreencast", null, CancellationToken.None).ConfigureAwait(false);
                lock (_gate)
                {
                    _captureActive = false;
                    if (!_pageVisible || _retiring || generation != _documentGeneration ||
                        !ReferenceEquals(_selectedActivation, selection))
                    {
                        // Keep both visible panes' actual capture if focus changed
                        // while stopping this stream; no stale activation.
                        if (_pageVisible && !_retiring) { _visibilityPending = true; SchedulePresentationLocked(); }
                        return;
                    }
                }
                await StartCaptureAsync(viewport, CancellationToken.None).ConfigureAwait(false);
                lock (_gate)
                    if (!_pageVisible || _retiring || generation != _documentGeneration ||
                        !ReferenceEquals(_selectedActivation, selection)) return;
                RequestSettledCapture();
                return;
            }
            catch (ChromiumCdpException) when (!_retiring)
            {
                if (attempt == 4 && generation == Interlocked.Read(ref _documentGeneration))
                    Crash("Chromium could not display the restored page. Reload to try again.");
            }
            finally { _presentation.Release(); }
        }
    }

    private void HandleLoadEventFired()
    {
        if (_navigationBlocked)
        {
            _navigationBlocked = false;
            Publish(State with { IsLoading = false, Status = "The requested page was blocked." });
            return;
        }

        Uri address;
        lock (_gate)
        {
            if (_loadingMainFrame is not { Scheme: "http" or "https" } frame || _state.Address != frame) return;
            _completedMainFrame = address = frame;
            _loadingMainFrame = null;
        }
        var snapshot = State with
        {
            Address = address,
            IsLoading = false,
            Status = "Chromium page loaded."
        };
        Publish(snapshot);
        if (address is { Scheme: "http" or "https" }) PageCommitted?.Invoke(this, snapshot);
        RequestSettledCapture();
        _ = QueueInputAsync(RefreshHistoryStateAsync);
    }

    private async Task RefreshHistoryStateAsync()
    {
        try
        {
            var result = await SendCommandAsync("Page.getNavigationHistory", null, CancellationToken.None).ConfigureAwait(false);
            if (result.TryGetProperty("entries", out var entries) && result.TryGetProperty("currentIndex", out var indexEl))
            {
                var current = indexEl.GetInt32();
                if ((uint)current >= entries.GetArrayLength()) return;
                var entry = entries[current];
                var state = State;
                if (state.IsLoading || !entry.TryGetProperty("url", out var url) ||
                    !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var address) || state.Address != address) return;
                var title = entry.TryGetProperty("title", out var pageTitle) ? pageTitle.GetString()?.Trim() : null;
                Publish(state with { Title = string.IsNullOrWhiteSpace(title) ? address.Host : title,
                    CanGoBack = current > 0, CanGoForward = current < entries.GetArrayLength() - 1 });
            }
        }
        catch { /* history refresh is best-effort and never fatal */ }
    }

    private static string? PopupObservationString(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static PopupUrlKind ObservePopupUrlKind(JsonElement info)
    {
        var url = PopupObservationString(info, "url");
        if (url is null) return PopupUrlKind.Missing;
        if (url.Length == 0) return PopupUrlKind.Empty;
        if (url.Length > 4096) return PopupUrlKind.Oversize;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address)) return PopupUrlKind.Malformed;
        if (address.Scheme is "http" or "https") return PopupUrlKind.WebScheme;
        return string.Equals(address.AbsoluteUri, "about:blank", StringComparison.OrdinalIgnoreCase)
            ? PopupUrlKind.Blank : PopupUrlKind.Other;
    }

    private void ObservePopupTargetCreated(JsonElement parameters)
    {
        lock (_popupObservationGate)
        {
            ++_popupRootCreated;
            if (parameters.ValueKind != JsonValueKind.Object ||
                !parameters.TryGetProperty("targetInfo", out var info) || info.ValueKind != JsonValueKind.Object)
                ++_popupRootMalformed;
            else
            {
                var type = PopupObservationString(info, "type");
                var target = PopupObservationString(info, "targetId");
                var opener = PopupObservationString(info, "openerId");
                if (_targetId is not null && target == _targetId) ++_popupRootSelf;
                else if (string.IsNullOrEmpty(opener))
                {
                    // A no-opener page can be a managed bootstrap or something
                    // else. Count the delivery, not an attributed popup.
                    if (type == "page") ++_popupNoOpenerPage;
                    else ++_popupNoOpenerOther;
                }
                else if (opener != _targetId) ++_popupForeignOpener;
                else
                {
                    ++_popupExactOpener;
                    if (type == "page") ++_popupExactPage;
                    else if (type is null) ++_popupExactMissingType;
                    else ++_popupExactOtherType;
                    ++_popupCreatedUrl[(int)ObservePopupUrlKind(info)];
                    // No unknown or overly large ID is retained; this set has
                    // no role in the existing closing or adoption decision.
                    if (string.IsNullOrEmpty(target) || target.Length > 128) ++_popupUntracked;
                    else if (_observedPopupTargets.Contains(target)) ++_popupDuplicate;
                    else if (_observedPopupTargets.Count >= MaxObservedPopupTargets) ++_popupUntracked;
                    else _observedPopupTargets.Add(target);
                }
            }
        }
        ReportPopupObservation("root-created");
    }

    private void ObserveKnownPopupLifetime(string method, JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object) return;
        lock (_popupObservationGate)
        {
            if (method == "Target.targetDestroyed")
            {
                var target = PopupObservationString(parameters, "targetId");
                if (target is null || !_observedPopupTargets.Remove(target)) return;
                ++_popupKnownDestroyed;
            }
            else
            {
                if (!parameters.TryGetProperty("targetInfo", out var info) || info.ValueKind != JsonValueKind.Object) return;
                var target = PopupObservationString(info, "targetId");
                if (target is null || !_observedPopupTargets.Contains(target)) return;
                ++_popupKnownChanged;
                var opener = PopupObservationString(info, "openerId");
                if (!string.IsNullOrEmpty(opener) && opener != _targetId)
                {
                    ++_popupKnownChangedOtherOpener;
                    _observedPopupTargets.Remove(target);
                    // No further attribution after a conflicting owner report.
                }
                else
                {
                    if (string.IsNullOrEmpty(opener)) ++_popupKnownChangedNoOpener;
                    ++_popupChangedUrl[(int)ObservePopupUrlKind(info)];
                }
            }
        }
        ReportPopupObservation(method == "Target.targetDestroyed" ? "known-destroyed" : "known-changed");
    }

    private void ReportPopupObservation(string reason, bool retirement = false)
    {
        // Like the existing frame diagnostics, this must not replace an
        // original protocol outcome, fault the receive loop or stop retirement.
        try
        {
            string line;
            lock (_popupObservationGate)
            {
                if (!retirement && _popupObservationReports >= MaxPopupObservationReports) return;
                if (!retirement) ++_popupObservationReports;
                // Only the existing original session/target IDs plus fixed counters.
                // URL array order: missing, empty, blank, web scheme, other, malformed,
                // oversize. Web scheme is a category, NOT a policy approval.
                line = $"Chromium popup observation reason={reason} ownerTarget={_targetId ?? "-"} ownerSession={_sessionId ?? "-"} " +
                    $"pageIntent={_popupIntent} rootCreatedDeliveries={_popupRootCreated} rootMalformed={_popupRootMalformed} rootSelf={_popupRootSelf} " +
                    $"rootNoOpenerPage={_popupNoOpenerPage} rootNoOpenerOther={_popupNoOpenerOther} rootForeignOpener={_popupForeignOpener} " +
                    $"rootExactOpener={_popupExactOpener} exactPage={_popupExactPage} exactOtherType={_popupExactOtherType} exactMissingType={_popupExactMissingType} " +
                    $"createdUrlKinds={string.Join(",", _popupCreatedUrl)} changedUrlKinds={string.Join(",", _popupChangedUrl)} " +
                    $"known={_observedPopupTargets.Count} untracked={_popupUntracked} duplicate={_popupDuplicate} " +
                    $"knownChanged={_popupKnownChanged} changedNoOpener={_popupKnownChangedNoOpener} changedOtherOpener={_popupKnownChangedOtherOpener} knownDestroyed={_popupKnownDestroyed} " +
                    $"closeIssued={_popupCloseIssued} closeTrue={_popupCloseTrue} closeFalse={_popupCloseFalse} closeResultUnknown={_popupCloseResultUnknown} closeFault={_popupCloseFault}";
            }
            EmitDiagnostic(line);
        }
        catch { /* diagnostics are best-effort only */ }
    }

    private void HandleTargetCreated(JsonElement parameters)
    {
        if (_targetId is null || _disposed || !parameters.TryGetProperty("targetInfo", out var info)) return;
        if (!info.TryGetProperty("type", out var type) || type.GetString() != "page") return;
        if (!info.TryGetProperty("targetId", out var targetIdEl) || targetIdEl.ValueKind != JsonValueKind.String) return;
        var targetId = targetIdEl.GetString()!;
        if (targetId == _targetId || string.IsNullOrEmpty(targetId)) return;
        // Only popups opened by THIS page (opener id matches) belong to this tab; a
        // managed sibling tab in the same profile is never surfaced or closed.
        if (!info.TryGetProperty("openerId", out var opener) || opener.GetString() != _targetId) return;
        if (!info.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String ||
            !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri))
        {
            // Unroutable popup: close it rather than leaving an uncontrolled window.
            CloseUnmanagedTarget(targetId);
            return;
        }
        if (!ChromiumNavigationPolicy.Assess(uri).IsAllowed)
        {
            // A denied popup is closed, never auto-opened or auto-granted.
            CloseUnmanagedTarget(targetId);
            return;
        }
        // The managed admission creates a separate tab. Its decision (including
        // a refusal) must never leave the unsolicited target running invisibly.
        try { PopupRequested?.Invoke(this, new BrowsePopupRequest(uri)); }
        finally { CloseUnmanagedTarget(targetId); }
    }

    private void HandleFetchRequestPaused(JsonElement parameters)
    {
        if (_responseDownloads?.TryHandleResponse(parameters) == true) return;
        if (!parameters.TryGetProperty("requestId", out var requestIdEl) || requestIdEl.ValueKind != JsonValueKind.String) return;
        var requestId = requestIdEl.GetString()!;
        // Only top-level Document requests carry the navigation policy; subresources
        // of an already-allowed document are always continued.
        if (!parameters.TryGetProperty("resourceType", out var typeEl) || typeEl.ValueKind != JsonValueKind.String ||
            typeEl.GetString() != "Document")
        {
            ContinueFetch(requestId);
            return;
        }
        if (!parameters.TryGetProperty("request", out var request) || !request.TryGetProperty("url", out var urlEl) ||
            urlEl.ValueKind != JsonValueKind.String)
        {
            ContinueFetch(requestId);
            return;
        }
        if (!Uri.TryCreate(urlEl.GetString(), UriKind.Absolute, out var uri))
        {
            ContinueFetch(requestId);
            return;
        }
        var assessment = ChromiumNavigationPolicy.Assess(uri);
        if (!assessment.IsAllowed)
        {
            FailFetch(requestId, "AccessDenied");
            return;
        }
        if (!ApplyRequestRule(parameters, uri, requestId)) ContinueFetch(requestId);
    }

    private void ContinueFetch(string requestId) =>
        _ = QueueInputAsync(() => SendVoidAsync("Fetch.continueRequest",
            new Dictionary<string, object?> { ["requestId"] = requestId }, CancellationToken.None));

    private void FailFetch(string requestId, string reason) =>
        _ = QueueInputAsync(() => SendVoidAsync("Fetch.failRequest",
            new Dictionary<string, object?> { ["requestId"] = requestId, ["errorReason"] = reason }, CancellationToken.None));

    private void CloseUnmanagedTarget(string targetId) =>
        _ = QueueInputAsync(async () =>
        {
            // Observe the SAME existing correlated close command. Success is
            // a command response, not a Target.targetDestroyed receipt.
            lock (_popupObservationGate) ++_popupCloseIssued;
            try
            {
                var result = await SendBrowserAsync("Target.closeTarget",
                    new Dictionary<string, object?> { ["targetId"] = targetId }, CancellationToken.None).ConfigureAwait(false);
                lock (_popupObservationGate)
                {
                    if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("success", out var success))
                    {
                        if (success.ValueKind == JsonValueKind.True) ++_popupCloseTrue;
                        else if (success.ValueKind == JsonValueKind.False) ++_popupCloseFalse;
                        else ++_popupCloseResultUnknown;
                    }
                    else ++_popupCloseResultUnknown;
                }
            }
            catch
            {
                lock (_popupObservationGate) ++_popupCloseFault;
                throw; // preserve the existing original source failure and close behavior
            }
            finally { ReportPopupObservation("unmanaged-close-result"); }
        });

    // CDP sometimes associates the new CSS metadata with a frame from the
    // old compositor on resize. Check PNG geometry before decoding. Allow
    // harmless rounding at fractional scales and compositor alignment.
    private static bool FitsViewport(ReadOnlySpan<byte> frame, ChromiumViewport view, bool stream)
    {
        if (frame.Length < 24 || BinaryPrimitives.ReadUInt64BigEndian(frame) != 0x89504e470d0a1a0aUL ||
            !frame[12..16].SequenceEqual("IHDR"u8)) return false;
        var w = BinaryPrimitives.ReadUInt32BigEndian(frame[16..]);
        var h = BinaryPrimitives.ReadUInt32BigEndian(frame[20..]);
        return Math.Abs((long)w - (stream ? view.ScaledCaptureWidth : view.CaptureWidth)) <= 2 &&
            Math.Abs((long)h - (stream ? view.ScaledCaptureHeight : view.CaptureHeight)) <= 2;
    }

    private void HandleScreencastFrame(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String) return;
        if (!parameters.TryGetProperty("sessionId", out var session) || session.ValueKind != JsonValueKind.Number) return;
        // Report the first owned screencast frame bytes/count (never base64 or image
        // content) so the stall can be pinned to no-frame vs decode vs render.
        var frames = Interlocked.Increment(ref _framesAccepted);
        if (!_firstFrameReported)
        {
            _firstFrameReported = true;
            EmitDiagnostic($"first frame accepted bytes={data.GetString()!.Length} frames={frames}");
        }
        bool offered = false, duplicate = false;
        try
        {
            if (_view is ChromiumEngineSurface surface)
            {
                ChromiumViewport expected;
                ChromiumFrameStamp? stamp;
                lock (_gate)
                {
                    if (!_pageVisible || _retiring || _disposed || _websiteRefusal != null) return;
                    expected = _frameViewport;
                    stamp = ObserveFrameLocked(expected);
                }
                // Old compositor frames, including screenshot resizes, must
                // never replace the last correctly sized, interactive frame.
                if (expected != surface.RequestedViewport) return;
                var frame = MatchScreencastViewport(parameters, expected) == null ? null : data.GetBytesFromBase64();
                if (frame is null || !FitsViewport(frame, expected, stream: true))
                {
                    lock (_gate)
                    {
                        if (!_retryGeometry || expected != _frameViewport) return;
                        _retryGeometry = false;
                    }
                    RequestSettledCapture();
                    return;
                }
                lock (_gate)
                {
                    if (_retiring || !_pageVisible || expected != _frameViewport) return;
                    // Preserve the existing stream acceptance, but a frame that
                    // crossed a presentation/document boundary cannot certify the
                    // new input's fresh publication.
                    if (stamp is not null && stamp.Scope != FrameScopeLocked(expected)) stamp = null;
                    if (_lastStreamFrame != null && _lastStreamViewport == expected &&
                        _lastStreamGeneration == _documentGeneration && _lastStreamFrame.AsSpan().SequenceEqual(frame))
                    {
                        duplicate = true;
                        return;
                    }
                    _lastStreamFrame = frame.Length <= 2_000_000 ? frame : null;
                    _lastStreamViewport = expected;
                    _lastStreamGeneration = _documentGeneration;
                }
                surface.PresentFrame(frame, expected, checkDamage: true, stamp: stamp);
            }
            else _view.PresentFrame(data.GetBytesFromBase64());
            offered = true;
            // Do not recursively request another still on every compositor event.
            // An in-flight still may no longer replace this newer frame.
            Interlocked.Exchange(ref _settledRevision, Interlocked.Increment(ref _contentRevision));
        }
        catch (FormatException) { EmitDiagnostic("invalid screencast frame"); }
        finally
        {
            if (offered) Interlocked.Increment(ref _streamOffered);
            else if (duplicate) Interlocked.Increment(ref _streamDuplicate);
            else Interlocked.Increment(ref _streamRejected);
            _ = QueueInputAsync(async () =>
            {
                await SendVoidAsync("Page.screencastFrameAck",
                    new Dictionary<string, object?> { ["sessionId"] = session.GetInt32() }, CancellationToken.None).ConfigureAwait(false);
                Interlocked.Increment(ref _streamAcknowledged);
            });
        }
    }

    // CDP supplies device dimensions in DIP with each frame. Matching those dimensions
    // prevents an in-flight old JPEG from enabling input against newly emulated metrics.
    internal static ChromiumViewport? MatchScreencastViewport(JsonElement frame, ChromiumViewport expected)
    {
        if (!frame.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object ||
            !metadata.TryGetProperty("deviceWidth", out var width) || width.ValueKind != JsonValueKind.Number ||
            !metadata.TryGetProperty("deviceHeight", out var height) || height.ValueKind != JsonValueKind.Number ||
            !width.TryGetDouble(out var w) || !height.TryGetDouble(out var h) ||
            !double.IsFinite(w) || !double.IsFinite(h) ||
            // Metadata is the physical compositor size divided by its device
            // scale. Allow a pixel of rounding. PNG dimensions are checked too.
            w <= 0 || h <= 0 || Math.Abs(w - expected.Width) * expected.Scale > 1.01 ||
            Math.Abs(h - expected.Height) * expected.Scale > 1.01) return null;
        return expected;
    }

    // ---- Settled native-resolution frames ----

    private void AdvancePresentationLocked()
    {
        ++_presentationGeneration;
        _interactiveCapture = null;
        if (_view is ChromiumEngineSurface surface) surface.ObserveChromiumPresentation(_presentationGeneration);
    }

    private ChromiumFrameScope? FrameScopeLocked(ChromiumViewport viewport) =>
        _targetId is { } target && _sessionId is { } session
            ? new(target, session, _documentGeneration, _presentationGeneration, viewport) : null;

    private ChromiumFrameStamp? ObserveFrameLocked(ChromiumViewport viewport, long? interactiveVersion = null,
        long? inputBaseline = null) => FrameScopeLocked(viewport) is { } scope
            ? new(scope, ++_frameArrival, interactiveVersion, inputBaseline) : null;

    // The other visible split pane may have genuine pointer/keyboard input. It
    // may refresh its own image, but does not receive any foreground activation.
    private bool CurrentInteractiveScopeLocked(ChromiumFrameScope scope) =>
        !_retiring && !_disposed && !_navigationBlocked && !_state.IsLoading && _pageVisible && _viewportReady &&
        _view is ChromiumEngineSurface surface && surface.PublicationAttached &&
        _pendingViewport is null && scope.Viewport == surface.RequestedViewport &&
        scope == FrameScopeLocked(_frameViewport);

    private ChromiumFrameScope? ObserveInteractiveScope()
    {
        lock (_gate)
            return FrameScopeLocked(_frameViewport) is { } scope && CurrentInteractiveScopeLocked(scope) ? scope : null;
    }

    private bool HasFreshPublication(InteractiveCapture input) =>
        _view is ChromiumEngineSurface surface && surface.LatestChromiumPublication is { } published &&
        published.Stamp.Scope == input.Scope && published.Stamp.Arrival > input.AfterArrival;

    private void AcknowledgeInteractiveInput(ChromiumFrameScope? scope)
    {
        if (scope is null) return;
        lock (_gate)
        {
            if (!CurrentInteractiveScopeLocked(scope)) return;
            _interactiveCapture = new(scope, _frameArrival, Stopwatch.GetTimestamp(), ++_interactiveVersion);
            if (_view is ChromiumEngineSurface surface) surface.ObserveChromiumInteractiveVersion(_interactiveVersion);
            Interlocked.Increment(ref _inputAcknowledged);
        }
        // Coalesce completed actual input with the existing settled capture owner.
        // No screenshot command is issued from the input path itself.
        EnsureSettledPump();
    }

    private async Task DispatchInteractiveAsync(string method, object parameters, bool requestPublication)
    {
        var scope = requestPublication ? ObserveInteractiveScope() : null;
        await SendVoidAsync(method, parameters, CancellationToken.None).ConfigureAwait(false);
        AcknowledgeInteractiveInput(scope);
    }

    private void ReportFrameSummary(string reason, ChromiumFrameScope scope)
    {
        // At most 24 ordinary summaries, plus the one original terminal receipt.
        if (reason != "retirement" && Interlocked.Increment(ref _frameSummaryReports) > 24) return;
        var surface = _view as ChromiumEngineSurface;
        var published = surface?.LatestChromiumPublication;
        EmitDiagnostic($"Chromium frame summary reason={reason} target={scope.Target} session={scope.Session} " +
            $"document={scope.Document} presentation={scope.Presentation} arrived={Interlocked.Read(ref _framesAccepted)} " +
            $"offered={Interlocked.Read(ref _streamOffered)} rejected={Interlocked.Read(ref _streamRejected)} " +
            $"duplicate={Interlocked.Read(ref _streamDuplicate)} acked={Interlocked.Read(ref _streamAcknowledged)} " +
            $"starts={Interlocked.Read(ref _streamStarts)} stops={Interlocked.Read(ref _streamStops)} " +
            $"nativePublished={surface?.ChromiumPublicationCount ?? 0} lastPublication={published?.Stamp.Arrival ?? 0} " +
            $"publicationDocument={published?.Stamp.Scope.Document ?? 0} publicationGeneration={published?.Stamp.Scope.Presentation ?? 0} " +
            $"inputPublicationVersion={published?.Stamp.InteractiveVersion ?? 0} inputs={Interlocked.Read(ref _inputAcknowledged)} " +
            $"inputStills={Interlocked.Read(ref _inputStillAttempts)} fallbackRejected={surface?.ChromiumFallbackRejected ?? 0}");
    }

    private bool InteractiveCapturePending()
    {
        lock (_gate) return _interactiveCapture is not null;
    }

    private void RequestSettledCapture()
    {
        Interlocked.Increment(ref _contentRevision);
        Volatile.Write(ref _lastFrameTimestamp, Stopwatch.GetTimestamp());
        EnsureSettledPump();
    }

    private void EnsureSettledPump()
    {
        if (_retiring || _disposed || !_viewportReady) return;
        if (Interlocked.CompareExchange(ref _settledPump, 1, 0) != 0) return;
        try
        {
            _ = QueueInputAsync(RunSettledPumpAsync);
        }
        catch (Exception fault)
        {
            Interlocked.Exchange(ref _settledPump, 0);
            EmitDiagnostic("settled capture scheduling failed kind=" + fault.GetType().Name);
        }
    }

    private bool SettledCaptureCanRun()
    {
        lock (_gate) return !_retiring && !_disposed && _pageVisible && _websiteRefusal == null;
    }

    private void ReportSettledFailure(string kind)
    {
        if (Interlocked.Exchange(ref _reportedSettledFailure, 1) == 0)
            EmitDiagnostic("settled frame capture unavailable kind=" + kind);
    }

    private async Task<byte[]?> CaptureSettledFrameAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_settledCaptureLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var result = await SendCommandAsync("Page.captureScreenshot", new Dictionary<string, object?>
            {
                ["format"] = "png",
                ["optimizeForSpeed"] = true,
                ["fromSurface"] = true,
                ["captureBeyondViewport"] = false
            }, timeout.Token).ConfigureAwait(false);
            if (!result.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String) return null;
            return data.GetBytesFromBase64();
        }
        catch (OperationCanceledException) when (!_settledCaptureLifetime.IsCancellationRequested)
        {
            ReportSettledFailure("timeout");
            return null;
        }
        catch (ChromiumCdpException)
        {
            ReportSettledFailure("cdp");
            return null;
        }
        catch (FormatException)
        {
            ReportSettledFailure("decode");
            return null;
        }
    }

    private async Task RunSettledPumpAsync()
    {
        try
        {
            while (true)
            {
                InteractiveCapture? input;
                lock (_gate)
                {
                    if (_retiring || _disposed || !_pageVisible) return;
                    if (_interactiveCapture is { } pending && !CurrentInteractiveScopeLocked(pending.Scope))
                        _interactiveCapture = null;
                    input = _interactiveCapture;
                }
                var revision = Volatile.Read(ref _contentRevision);
                var originalRequest = revision != Interlocked.Read(ref _settledRevision);
                if (!originalRequest && input is null) return;
                var quietSince = Math.Max(originalRequest ? Volatile.Read(ref _lastFrameTimestamp) : 0,
                    input?.AcknowledgedAt ?? 0);
                var elapsed = Stopwatch.GetElapsedTime(quietSince);
                if (elapsed < SettledFrameDebounce)
                {
                    await Task.Delay(SettledFrameDebounce - elapsed, _settledCaptureLifetime.Token).ConfigureAwait(false);
                    continue;
                }
                ChromiumViewport viewport;
                ChromiumFrameStamp? stamp;
                long generation;
                lock (_gate)
                {
                    if (_retiring || _disposed || !_pageVisible) return;
                    if (!ReferenceEquals(input, _interactiveCapture)) continue;
                    if (input is not null)
                    {
                        // One attempt for this exact quiet interaction, not a retry
                        // loop. A newer acknowledged input may create a new request.
                        _interactiveCapture = null;
                        if (!CurrentInteractiveScopeLocked(input.Scope)) continue;
                        if (HasFreshPublication(input))
                        {
                            ReportFrameSummary("input-current-publication", input.Scope);
                            input = null;
                        }
                        else if (_visibilityPending || _activationPending || _viewportUpdate is not null || !_captureActive)
                        {
                            // Don't race an unfinished original presentation. Its
                            // already admitted settling path keeps its old behavior;
                            // this extra request is not retried or forced.
                            ReportFrameSummary("input-presentation-pending", input.Scope);
                            input = null;
                        }
                    }
                    if (!originalRequest && input is null) continue;
                    viewport = _frameViewport;
                    generation = _documentGeneration;
                    stamp = ObserveFrameLocked(viewport, input?.Version, input?.AfterArrival);
                    if (input is not null && stamp?.Scope != input.Scope) continue;
                }
                if (input is not null) Interlocked.Increment(ref _inputStillAttempts);
                var png = await CaptureSettledFrameAsync().ConfigureAwait(false);
                if (Volatile.Read(ref _contentRevision) != revision)
                {
                    if (input is not null) ReportFrameSummary("input-still-superseded", input.Scope);
                    continue;
                }
                Interlocked.Exchange(ref _settledRevision, revision);
                if (png is null || !FitsViewport(png, viewport, stream: false))
                {
                    if (input is not null) ReportFrameSummary("input-still-unavailable", input.Scope);
                    continue;
                }
                if (!SettledCaptureCanRun()) return;
                lock (_gate)
                {
                    if (_retiring || _disposed || !_pageVisible || viewport != _frameViewport) return;
                    if (input is not null && (!CurrentInteractiveScopeLocked(input.Scope) ||
                        input.Version != _interactiveVersion || HasFreshPublication(input)))
                    {
                        ReportFrameSummary("input-still-expired", input.Scope);
                        continue;
                    }
                }
                if (Volatile.Read(ref _contentRevision) != revision ||
                    Interlocked.Read(ref _documentGeneration) != generation)
                    continue;
                if (_view is ChromiumEngineSurface surface) surface.PresentFrame(png, viewport, stamp: stamp);
                else _view.PresentFrame(png);
                if (input is not null) ReportFrameSummary("input-still-offered", input.Scope);
            }
        }
        catch (OperationCanceledException) { }
        catch (ChromiumCdpException) { ReportSettledFailure("cdp"); }
        catch (Exception fault) { ReportSettledFailure(fault.GetType().Name); }
        finally
        {
            Interlocked.Exchange(ref _settledPump, 0);
            if (SettledCaptureCanRun() &&
                (Volatile.Read(ref _contentRevision) != Interlocked.Read(ref _settledRevision) || InteractiveCapturePending()))
                EnsureSettledPump();
        }
    }

    // ---- Input routing ----

    private void HandleDragIntercepted(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object) return;
        var clone = data.Clone();
        JsonElement? prior = null;
        bool cancelOnly;
        double x, y; int modifiers;
        lock (_dragGate)
        {
            x = _lastMouseX; y = _lastMouseY; modifiers = _lastMouseModifiers;
            cancelOnly = _mouseButtons == 0 || _retiring || _disposed;
            if (!cancelOnly)
            {
                prior = _interceptedDragData;
                _interceptedDragData = clone;
            }
        }
        if (prior is { } old) DispatchDragEvent("dragCancel", x, y, old, modifiers);
        DispatchDragEvent(cancelOnly ? "dragCancel" : "dragEnter", x, y, clone, modifiers);
        if (!cancelOnly) DispatchDragEvent("dragOver", x, y, clone, modifiers);
    }

    private void DispatchDragEvent(string type, double x, double y, object data, int modifiers)
    {
        if (_retiring || _disposed) return;
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = type,
            ["x"] = x,
            ["y"] = y,
            ["data"] = data
        };
        if (modifiers != 0) parameters["modifiers"] = modifiers;
        _ = QueueInputAsync(() => SendVoidAsync("Input.dispatchDragEvent", parameters, CancellationToken.None));
    }

    private void OnHostDrag(object? sender, ChromiumHostDragArgs args)
    {
        if (_retiring || _disposed) return;
        var payload = new ChromiumHostDragPayload(args.Files, args.Text, args.DragOperationsMask);
        var data = ChromiumDragDrop.BuildDragData(payload);
        JsonElement? cancelIntercepted = null;
        bool dispatch = true, sendEnter = false;
        double cancelX, cancelY; int cancelModifiers;
        lock (_dragGate)
        {
            cancelX = _lastMouseX; cancelY = _lastMouseY; cancelModifiers = _lastMouseModifiers;
            _lastMouseX = args.X; _lastMouseY = args.Y; _lastMouseModifiers = args.Modifiers;
            switch (args.Type)
            {
                case "dragEnter":
                    if (_interceptedDragData is { } intercepted)
                    {
                        _interceptedDragData = null;
                        cancelIntercepted = intercepted;
                    }
                    _hostDragActive = true;
                    break;
                case "dragOver":
                    if (!_hostDragActive) { _hostDragActive = true; sendEnter = true; }
                    break;
                case "drop":
                    if (!_hostDragActive) sendEnter = true;
                    _hostDragActive = false;
                    break;
                case "dragCancel":
                    if (!_hostDragActive) dispatch = false;
                    _hostDragActive = false;
                    break;
                default:
                    dispatch = false;
                    break;
            }
        }
        if (cancelIntercepted is { } cancelData) DispatchDragEvent("dragCancel", cancelX, cancelY, cancelData, cancelModifiers);
        if (!dispatch) return;
        if (sendEnter) DispatchDragEvent("dragEnter", args.X, args.Y, data, args.Modifiers);
        if (args.Type == "drop") DispatchDragEvent("dragOver", args.X, args.Y, data, args.Modifiers);
        DispatchDragEvent(args.Type, args.X, args.Y, data, args.Modifiers);
    }

    private void OnMouse(object? sender, ChromiumMouseArgs args)
    {
        if (args.Type == "mouseWheel")
        {
            var wheel = BuildMouseParameters(args);
            _ = QueueInputAsync(() => DispatchInteractiveAsync("Input.dispatchMouseEvent", wheel, requestPublication: true));
            return;
        }
        JsonElement? cancelDrag = null, dragData = null;
        var dragType = string.Empty;
        double dragX = args.X, dragY = args.Y;
        var dragModifiers = args.Modifiers;
        bool sendMouse;
        lock (_dragGate)
        {
            if (args.Type != "mouseWheel")
            {
                _lastMouseX = args.X; _lastMouseY = args.Y; _lastMouseModifiers = args.Modifiers;
                _mouseButtons = args.Buttons;
            }
            if (args.Type == "mousePressed")
            {
                if (_interceptedDragData is { } prior)
                {
                    _interceptedDragData = null;
                    cancelDrag = prior;
                    dragX = _lastMouseX; dragY = _lastMouseY; dragModifiers = _lastMouseModifiers;
                }
                sendMouse = true;
            }
            else if (args.Type == "mouseMoved" && _interceptedDragData is { } moved)
            {
                dragType = "dragOver"; dragData = moved; sendMouse = false;
            }
            else if (args.Type == "mouseReleased" && _interceptedDragData is { } released)
            {
                _interceptedDragData = null;
                dragType = args.X < 0 || args.Y < 0 ? "dragCancel" : "drop";
                dragData = released; sendMouse = false;
            }
            else
            {
                sendMouse = true;
            }
        }
        if (cancelDrag is { } priorDrag) DispatchDragEvent("dragCancel", dragX, dragY, priorDrag, dragModifiers);
        if (dragData is { } active)
        {
            if (dragType == "drop")
                DispatchDragEvent("dragOver", args.X, args.Y, active, args.Modifiers);
            DispatchDragEvent(dragType, args.X, args.Y, active, args.Modifiers);
            return;
        }
        if (!sendMouse) return;
        var parameters = BuildMouseParameters(args);
        _ = QueueInputAsync(() => DispatchInteractiveAsync("Input.dispatchMouseEvent", parameters,
            requestPublication: args.Type == "mouseReleased"));
    }

    private static Dictionary<string, object?> BuildMouseParameters(ChromiumMouseArgs args)
    {
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = args.Type,
            ["x"] = args.X,
            ["y"] = args.Y,
            ["buttons"] = args.Buttons
        };
        if (args.Button is not null) parameters["button"] = args.Button;
        if (args.ClickCount > 0) parameters["clickCount"] = args.ClickCount;
        if (args.Modifiers != 0) parameters["modifiers"] = args.Modifiers;
        if (args.Type == "mouseWheel") { parameters["deltaX"] = args.DeltaX; parameters["deltaY"] = args.DeltaY; }
        return parameters;
    }

    internal void OnKey(object? sender, ChromiumKeyArgs args)
    {
        if (args.Type == "keyDown")
        {
            if (args.AutoRepeat && _suppressedKeyUps.Contains(args.Key)) return;
            if (args.Key == "Escape")
            {
                JsonElement? drag; double x, y; int modifiers;
                lock (_dragGate)
                {
                    drag = _interceptedDragData;
                    _interceptedDragData = null;
                    x = _lastMouseX; y = _lastMouseY; modifiers = _lastMouseModifiers;
                }
                if (drag is { } active)
                {
                    _suppressedKeyUps.Add(args.Key);
                    DispatchDragEvent("dragCancel", x, y, active, modifiers);
                    return;
                }
            }
            if (ChromiumClipboard.TryGetGesture(args, out var action))
            {
                _suppressedKeyUps.Add(args.Key);
                if (!args.AutoRepeat)
                    QueueClipboard(action, args.Modifiers == 10);
                return;
            }
        }
        else if (args.Type == "keyUp")
        {
            if (_suppressedKeyUps.Remove(args.Key)) return;
        }
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = args.Type,
            ["key"] = args.Key,
            ["code"] = args.Code,
            ["autoRepeat"] = args.AutoRepeat,
            ["windowsVirtualKeyCode"] = args.VirtualKeyCode
        };
        if (args.Modifiers != 0) parameters["modifiers"] = args.Modifiers;
        if (args.Text is not null)
        {
            // The genuine platform symbol (layout/shift-aware) travels on the keyDown
            // so the character is inserted by the renderer. Remember it so a matching
            // plain-character TextInput is not inserted a second time. It is cleared
            // once consumed (or replaced by the next printable keyDown).
            parameters["text"] = args.Text;
            parameters["unmodifiedText"] = args.Text;
            if (args.Type == "keyDown") _lastKeyText = args.Text;
        }
        _ = QueueInputAsync(() => DispatchInteractiveAsync("Input.dispatchKeyEvent", parameters, requestPublication: true));
    }

    private void OnContextAction(object? sender, ChromiumContextAction action)
    {
        if (_retiring || _disposed) return;
        QueueClipboard(action);
    }

    private readonly SemaphoreSlim _clipboardSerial = new(1, 1);

    private void QueueClipboard(ChromiumContextAction action, bool plainOnly = false)
    {
        if (_view is not ChromiumEngineSurface surface || _retiring || _disposed) return;
        var generation = Interlocked.Read(ref _documentGeneration);
        var focus = surface.ClipboardFocusEpoch;
        _ = QueueInputAsync(() => HandleClipboardActionAsync(surface, action, generation, focus, plainOnly));
    }

    private async Task HandleClipboardActionAsync(ChromiumEngineSurface surface, ChromiumContextAction action,
        long generation, long focus, bool plainOnly)
    {
        if (!await _clipboardSerial.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false)) return;
        string? id = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_settledCaptureLifetime.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(8));
        async Task<bool> Current()
        {
            if (stop.IsCancellationRequested || _retiring || _disposed ||
                generation != Interlocked.Read(ref _documentGeneration)) return false;
            return await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                surface.CanUseClipboard && focus == surface.ClipboardFocusEpoch && InspectorCurrent(generation))
                .GetTask().ConfigureAwait(false);
        }
        async Task<JsonElement> Edit(string name, string? value = null, string? png = null)
        {
            if (id is null || !await Current().ConfigureAwait(false)) return default;
            // This is only a post-acknowledgement presentation hint for the existing
            // admitted edit. It does not change its return, authority or effect.
            var publication = name is "select" or "delete" or "paste" ? ObserveInteractiveScope() : null;
            var editResult = await SendCommandAsync("Runtime.callFunctionOn", new Dictionary<string, object?>
            {
                ["objectId"] = id,
                ["functionDeclaration"] = ChromiumClipboard.EditFunction,
                ["arguments"] = new[]
                {
                    new Dictionary<string, object?> { ["value"] = name },
                    new Dictionary<string, object?> { ["value"] = value ?? string.Empty },
                    new Dictionary<string, object?> { ["value"] = png ?? string.Empty }
                },
                ["returnByValue"] = true
            }, stop.Token).ConfigureAwait(false);
            if (publication is not null && editResult.ValueKind == JsonValueKind.Object &&
                editResult.TryGetProperty("result", out var outcome) && outcome.ValueKind == JsonValueKind.Object &&
                outcome.TryGetProperty("value", out var accepted) && accepted.ValueKind == JsonValueKind.True)
                AcknowledgeInteractiveInput(publication);
            return editResult;
        }
        try
        {
            if (!await Current().ConfigureAwait(false)) return;
            var world = await EnsureInspectorContextAsync(generation, stop.Token).ConfigureAwait(false);
            if (!await Current().ConfigureAwait(false)) return;
            var response = await SendCommandAsync("Runtime.evaluate", new Dictionary<string, object?>
            {
                ["contextId"] = world,
                ["expression"] = ChromiumClipboard.FocusExpression,
                ["returnByValue"] = false
            }, stop.Token).ConfigureAwait(false);
            if (!response.TryGetProperty("result", out var result) ||
                !result.TryGetProperty("objectId", out var handle) || handle.GetString() is not { } target) return;
            id = target;
            await ChromiumClipboard.RunOriginalGestureAsync(action, surface, focus, plainOnly, Current,
                async cut => new ChromiumSelectionObservation(ChromiumClipboard.ParseSelection(
                    await Edit(cut ? "cut" : "copy").ConfigureAwait(false)), false),
                async (name, value, png) => { _ = await Edit(name, value, png).ConfigureAwait(false); })
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { EmitDiagnostic("clipboard action failed action=" + action + " kind=" + error.GetType().Name); }
        finally
        {
            if (id is not null && !_disposed && !_retiring)
            {
                try
                {
                    using var release = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await SendVoidAsync("Runtime.releaseObject", new Dictionary<string, object?> { ["objectId"] = id },
                        release.Token).ConfigureAwait(false);
                }
                catch (Exception) { EmitDiagnostic("clipboard target was released with its document"); }
            }
            _clipboardSerial.Release();
        }
    }

    internal void OnText(object? sender, ChromiumTextArgs args)
    {
        // Genuine composed text (IME/dead-key composition, or a platform that only
        // delivers text via TextInput). If it equals the character we already sent on
        // the immediately preceding keyDown, it is the duplicate of that plain key and
        // must not be inserted a second time.
        if (args.Text == _lastKeyText)
        {
            _lastKeyText = null;
            return;
        }
        _lastKeyText = null;
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "char",
            ["text"] = args.Text
        };
        _ = QueueInputAsync(() => DispatchInteractiveAsync("Input.dispatchKeyEvent", parameters, requestPublication: true));
    }

    // ---- Command plumbing ----

    private async Task<JsonElement> SendCommandAsync(string method, object? parameters, CancellationToken cancellationToken)
    {
        // Central init-command begin/ok instrumentation covers EVERY owned CDP command,
        // including Page.navigate (which calls SendCommandAsync directly), so the next
        // native run sees begin/ok for the exact pending candidate. Diagnostics are
        // bounded (init-only) and payload-free (method/session/target/stage only).
        EmitInitCommand("begin", method, _sessionId);
        try
        {
            var result = await _connection.SendAsync(_sessionId, method, parameters, cancellationToken).ConfigureAwait(false);
            EmitInitCommand("ok", method, _sessionId);
            return result;
        }
        catch (ChromiumCdpException original) { throw Enrich(original, method, _sessionId!); }
    }

    private async Task SendVoidAsync(string method, object? parameters, CancellationToken cancellationToken)
    {
        _ = await SendCommandAsync(method, parameters, cancellationToken).ConfigureAwait(false);
        if (method == "Page.startScreencast") Interlocked.Increment(ref _streamStarts);
        else if (method == "Page.stopScreencast") Interlocked.Increment(ref _streamStops);
    }

    private async Task<JsonElement> SendBrowserAsync(string method, object? parameters, CancellationToken cancellationToken)
    {
        // Browser-level commands have no page session; they still carry target and
        // stage provenance so a failure is observable in context. Covered by the
        // same bounded begin/ok instrumentation.
        EmitInitCommand("begin", method, null);
        try
        {
            var result = await _connection.SendAsync(null, method, parameters, cancellationToken).ConfigureAwait(false);
            EmitInitCommand("ok", method, null);
            return result;
        }
        catch (ChromiumCdpException original) { throw Enrich(original, method, sessionId: null); }
    }

    private ChromiumCdpException Enrich(ChromiumCdpException original, string method, string? sessionId)
    {
        // Preserve the original fault as the inner exception while adding the
        // typed method/session/target/lifetime-stage provenance. The bumped
        // exception rethrows with the same visible fault, never swallowing it.
        var enriched = new ChromiumCdpException(original)
        {
            Method = method,
            SessionId = sessionId,
            TargetId = _targetId,
            Stage = _stage
        };
        // Guaranteed bounded payload-free diagnostic: the failing CDP method plus
        // owned session/target/lifetime-stage IDs, written directly to Console.Error
        // (Trace may have no listeners in ordinary Release Linux). No raw original
        // message, URL, request params, cookie/profile/user text, or personal data.
        // A logging failure must never replace the original CDP failure, so it is
        // caught and ignored while the original fault is always rethrown.
        SafeWriteDiagnostic(method, sessionId, _targetId, _stage, _retiring);
        return enriched;
    }

    private void SafeWriteDiagnostic(string method, string? sessionId, string? targetId, string stage, bool retiring)
    {
        EmitDiagnostic(string.Format(
            "Chromium CDP command failed: method={0} session={1} target={2} stage={3} retiring={4}",
            method, sessionId ?? "-", targetId ?? "-", stage, retiring));
    }

    private void EmitInitCommand(string kind, string method, string? sessionId)
    {
        if (!_instrumentInit) return;
        EmitDiagnostic(string.Format(
            "init cmd {0} method={1} session={2} target={3} stage={4}",
            kind, method, sessionId ?? "-", _targetId ?? "-", _stage));
    }

    private Task QueueInputAsync(Func<Task> action)
    {
        if (_retiring || _disposed) return Task.CompletedTask;
        var task = action();
        lock (_sourceGate)
        {
            for (var i = _sourceTasks.Count - 1; i >= 0; i--)
            {
                var source = _sourceTasks[i];
                if (source.IsCompleted)
                {
                    if (source.IsFaulted) _sourceFailures.Add(source.Exception!);
                    _sourceTasks.RemoveAt(i);
                }
            }
            if (_sourceTasks.Count >= 256) throw new InvalidOperationException("Chromium retains too many engine input sources.");
            _sourceTasks.Add(task);
        }
        return task;
    }

    private void Publish(BrowserSnapshot snapshot)
    {
        lock (_gate) _state = snapshot;
        if (_disposed) return;
        // Bounded (first 6 only) callback begin/end metadata so the next native run
        // can prove whether a StateChanged callback blocks/faults. No state content,
        // URLs, or payloads are emitted.
        var diag = Interlocked.Increment(ref _publishDiagCount);
        var emit = diag <= 6;
        var subscriber = StateChanged is not null;
        if (emit)
            EmitDiagnostic($"publish begin count={diag} stage={_stage} subscriber={subscriber} tid={Environment.CurrentManagedThreadId}");
        try
        {
            StateChanged?.Invoke(this, snapshot);
        }
        finally
        {
            if (emit)
                EmitDiagnostic($"publish end count={diag} stage={_stage} tid={Environment.CurrentManagedThreadId}");
        }
    }

    private void Crash(string reason)
    {
        if (_disposed || _retiring) return;
        Publish(State with { IsLoading = false, Status = reason });
        Crashed?.Invoke(this, new BrowseEngineCrash(reason));
    }

    public void DemandExternalJoin() => _responseDownloads?.DemandExternalJoin();

    public ValueTask DisposeAsync()
    {
        DemandExternalJoin();
        lock (_gate)
        {
            if (_closeTask is not null) return new(_closeTask);
            if (!CanRetireOriginalView)
                throw new InvalidOperationException("Complete or cancel the pending native download through Home approval before closing its Chromium tab.");
            _retiring = true;
            AdvancePresentationLocked();
            _pageSelected = false;
            ++_selectionVersion;
            _selectedActivation = null;
            _activationPending = false;
            _lease.WithdrawSelection();
            _closeTask = CloseCoreAsync();
        }
        return new(_closeTask);
    }

    private async Task CloseCoreAsync()
    {
        var failures = new List<Exception>();
        async Task Join(Task? task) { if (task is null) return; try { await task.ConfigureAwait(false); } catch (Exception failure) { failures.Add(failure); } }

        // Cancel a pending settled-frame screenshot before joining sources so a slow
        // compositor never delays tab retirement.
        try { _settledCaptureLifetime.Cancel(); } catch (ObjectDisposedException) { }

        await Join(_websiteClock);

        // A failed original transfer retirement keeps its real endpoint and view
        // attached; do not destroy its source while merely retaining an exception.
        if (_responseDownloads is not null) await _responseDownloads.DisposeAsync().ConfigureAwait(false);

        Task[] sources;
        lock (_sourceGate)
        {
            sources = [.. _sourceTasks];
            _sourceTasks.Clear();
            failures.AddRange(_sourceFailures);
            _sourceFailures.Clear();
        }
        foreach (var source in sources) await Join(source);

        if (_sessionId is not null)
        {
            try { await SendVoidAsync("Page.stopScreencast", null, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (_targetId is not null)
        {
            // Close our owned page target even while other same-profile tabs remain.
            try
            {
                await SendBrowserAsync("Target.closeTarget",
                    new Dictionary<string, object?> { ["targetId"] = _targetId }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception failure) { failures.Add(failure); }
        }
        _connection.Recv -= OnCdpEvent;
        if (_view is ChromiumEngineSurface surface)
        {
            await Join(surface.CloseFrameDecoderAsync());
            surface.MouseGesture -= OnMouse;
            surface.ViewportChanged -= OnViewportChanged;
            surface.KeyGesture -= OnKey;
            surface.TextGesture -= OnText;
            surface.HostDragGesture -= OnHostDrag;
            surface.ContextAction -= OnContextAction;
        }
        ChromiumFrameScope? finalScope;
        lock (_gate) finalScope = FrameScopeLocked(_frameViewport);
        if (finalScope is not null) ReportFrameSummary("retirement", finalScope);
        ReportPopupObservation("retirement", retirement: true);
        await _lease.DisposeAsync().ConfigureAwait(false);
        lock (_gate) _disposed = true;
        _clipboardSerial.Dispose();
        _settledCaptureLifetime.Dispose();
        if (failures.Count != 0) throw new AggregateException("Chromium retained its engine source failures.", failures);
    }

    private void ThrowIfDisposed()
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_disposed || _retiring, this);
    }
}
