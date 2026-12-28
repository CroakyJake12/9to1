// Shared native web adapter used by the canonical alternate BrowserPage resolver.
// Kept in its original namespace with the exact existing implementation.
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Browser;
using Haven.Desktop.Controls;
using Haven.Desktop.Views.Pages.Browser;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views;

/// <summary>
/// Represents native web view host and keeps its related state and behavior together.
/// </summary>
internal sealed class NativeWebViewHost : IEmbeddedBrowserHost, IDisposable
{
    /// <summary>
    /// Stores web view locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly NativeWebView _webView;
    /// <summary>
    /// Stores permissions locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly BrowserSitePermissionStore _permissions;
    /// <summary>
    /// Opens an approved native popup in a real Haven browser tab.
    /// </summary>
    private readonly Func<Uri, Task> _openInNewTab;
    /// <summary>
    /// Stores recovery limiter locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly BrowserRecoveryLimiter _recoveryLimiter = new(2, TimeSpan.FromMinutes(1));
    /// <summary>
    /// Stores state locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private BrowserSnapshot _state;
    /// <summary>
    /// Stores last committed address locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private Uri? _lastCommittedAddress;
    private string? _documentTitle;
    private string? _favicon;
    /// <summary>
    /// Stores adapter lost locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private bool _adapterLost;
    /// <summary>
    /// Stores disposed locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private bool _disposed;

    public NativeWebViewHost(NativeWebView webView, BrowserSitePermissionStore permissions, Func<Uri, Task> openInNewTab)
    {
        _webView = webView ?? throw new ArgumentNullException(nameof(webView));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _openInNewTab = openInNewTab ?? throw new ArgumentNullException(nameof(openInNewTab));
        _state = Snapshot("Native browser ready");
        _webView.AdapterCreated += OnAdapterCreated;
        _webView.AdapterDestroyed += OnAdapterDestroyed;
        _webView.NavigationStarted += OnNavigationStarted;
        _webView.NavigationCompleted += OnNavigationCompleted;
        _webView.NewWindowRequested += OnNewWindowRequested;
    }

    /// <summary>
    /// Stores state changed locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    public event EventHandler<BrowserSnapshot>? StateChanged;
    /// <summary>
    /// Gets or updates state, the bindable or domain state represented by this property.
    /// </summary>
    public BrowserSnapshot State => _state;

    /// <summary>
    /// Performs navigate asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task NavigateAsync(Uri address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var assessment = BrowserNativeRequestPolicy.AssessTopLevel(address);
        if (!assessment.IsAllowed) throw new InvalidOperationException(assessment.Reason);
        Publish(_state with { Address = address, IsLoading = true, Status = "Loading…" });
        _webView.Navigate(address);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Performs go back asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task GoBackAsync(CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); if (_webView.CanGoBack) _webView.GoBack(); return Task.CompletedTask; }
    /// <summary>
    /// Performs go forward asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task GoForwardAsync(CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); if (_webView.CanGoForward) _webView.GoForward(); return Task.CompletedTask; }
    /// <summary>
    /// Performs reload asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task ReloadAsync(CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); _webView.Refresh(); return Task.CompletedTask; }
    /// <summary>
    /// Performs stop asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); _webView.Stop(); return Task.CompletedTask; }
    /// <summary>
    /// Runs execute script async while preserving the surrounding cancellation and error-handling contract.
    /// </summary>
    public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); return _webView.InvokeScript(script); }

    /// <summary>
    /// Performs open developer tools asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task OpenDeveloperToolsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Avalonia intentionally hides the platform adapter behind its native-control
        // implementation. Walk only the known WebView wrapper/adapter members until
        // WebView2's CoreWebView2 is found; this works across the compositor and HWND
        // adapters instead of assuming a public `Adapter` property exists.
        var queue = new Queue<object>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        queue.Enqueue(_webView);
        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = queue.Dequeue();
            if (!visited.Add(target)) continue;
            var type = target.GetType();
            var method = type.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                .FirstOrDefault(candidate => candidate.GetParameters().Length == 0 && candidate.Name is "OpenDevToolsWindow" or "OpenDeveloperTools" or "ShowDevTools");
            if (method is not null)
            {
                if (method.Invoke(target, null) is Task task) await task.ConfigureAwait(false);
                return;
            }

            foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                         .Where(item => IsWebViewBridgeMember(item.Name) && item.GetIndexParameters().Length == 0))
            {
                try { if (property.GetValue(target) is { } value) queue.Enqueue(value); }
                catch (Exception ex) when (ex is System.Reflection.TargetInvocationException or MethodAccessException) { }
            }
            foreach (var field in type.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                         .Where(item => IsWebViewBridgeMember(item.Name)))
            {
                if (field.GetValue(target) is { } value) queue.Enqueue(value);
            }
        }
        throw new InvalidOperationException("Developer tools are not exposed by the installed native WebView adapter.");
    }

    private static bool IsWebViewBridgeMember(string name) =>
        name.Contains("adapter", StringComparison.OrdinalIgnoreCase)
        || name.Contains("platform", StringComparison.OrdinalIgnoreCase)
        || name.Contains("webview", StringComparison.OrdinalIgnoreCase)
        || name.Contains("native", StringComparison.OrdinalIgnoreCase)
        || name.Contains("control", StringComparison.OrdinalIgnoreCase)
        || name.Contains("host", StringComparison.OrdinalIgnoreCase)
        || name.Contains("handler", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Handles the navigation started event raised by the UI or runtime.
    /// </summary>
    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs args)
    {
        if (_disposed) return;
        var request = args.Request;
        var assessment = BrowserNativeRequestPolicy.AssessTopLevel(request);
        if (request is null || !assessment.IsAllowed)
        {
            args.Cancel = true;
            Publish(_state with { IsLoading = false, Status = "Navigation blocked: " + assessment.Reason });
            return;
        }
        _documentTitle = string.IsNullOrWhiteSpace(request.Host) ? "Browser" : request.Host;
        _favicon = null;
        Publish(_state with { Address = request, Title = _documentTitle, Favicon = null, IsLoading = true, Status = "Loading…" });
    }

    /// <summary>
    /// Handles the navigation completed event raised by the UI or runtime.
    /// </summary>
    private async void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs args)
    {
        if (_disposed) return;
        var request = args.Request;
        if (request is null)
        {
            Publish(_state with { IsLoading = false, Status = "Navigation completed without a request URI." });
            return;
        }
        var assessment = BrowserNativeRequestPolicy.AssessTopLevel(request);
        if (!args.IsSuccess || !assessment.IsAllowed || request.Scheme is not ("http" or "https"))
        {
            _documentTitle = null;
            _favicon = null;
            PublishSnapshot("Navigation failed");
            return;
        }
        _lastCommittedAddress = request;
        try
        {
            var metadata = await ReadPageMetadataAsync(request).ConfigureAwait(false);
            var isCurrentRequest = await Dispatcher.UIThread.InvokeAsync(() => !_disposed && Equals(_webView.Source, request));
            if (!isCurrentRequest) return;
            _documentTitle = metadata.Title;
            _favicon = metadata.Favicon;
        }
        catch (Exception)
        {
            if (_disposed) return;
            _documentTitle = request.Host;
            _favicon = null;
        }
        PublishSnapshot(request.Host);
    }

    private async Task<BrowserPageMetadata> ReadPageMetadataAsync(Uri address)
    {
        const string script = "(() => [document.title || location.hostname, document.querySelector('link[rel~=icon],link[rel=apple-touch-icon]')?.href || ''].join('\\u001f'))()";
        string? raw;
        if (Dispatcher.UIThread.CheckAccess())
            raw = await _webView.InvokeScript(script).ConfigureAwait(false);
        else
            raw = await Dispatcher.UIThread.InvokeAsync(() => _webView.InvokeScript(script));
        var value = raw ?? string.Empty;
        if (!string.IsNullOrEmpty(value))
        {
            try { value = JsonSerializer.Deserialize<string>(value) ?? value; }
            catch (JsonException) { }
        }
        var parts = value.Split('', 2);
        return BrowserNativeRequestPolicy.NormalizePageMetadata(address, parts[0], parts.Length > 1 ? parts[1] : null);
    }

    /// <summary>
    /// Handles the new window requested event raised by the UI or runtime.
    /// </summary>
    private async void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (_disposed) return;
        var requested = args.Request;
        if (requested is null)
        {
            Publish(_state with { Status = "Popup request was missing a destination." });
            return;
        }
        var requester = Dispatcher.UIThread.CheckAccess()
            ? _webView.Source
            : await Dispatcher.UIThread.InvokeAsync(() => _webView.Source);
        var requesterAssessment = BrowserNativeRequestPolicy.AssessTopLevel(requester);
        var decision = requesterAssessment.IsAllowed && requester?.Scheme is "http" or "https"
            ? _permissions.GetDecision(requester, BrowserSitePermissionKind.WindowManagement)
            : BrowserSitePermissionDecision.Ask;
        var assessment = BrowserNativeRequestPolicy.AssessPopup(requester, requested, decision);
        if (!assessment.IsAllowed)
        {
            Publish(_state with { Status = assessment.Reason });
            return;
        }

        try
        {
            await _openInNewTab(requested).ConfigureAwait(false);
            Publish(_state with { Status = $"Opened {requested.Host} in a new tab." });
        }
        catch (Exception ex)
        {
            Publish(_state with { Status = $"Popup could not open in a new tab: {ex.Message}" });
        }
    }

    /// <summary>
    /// Handles the adapter destroyed event raised by the UI or runtime.
    /// </summary>
    private void OnAdapterDestroyed(object? sender, WebViewAdapterEventArgs args)
    {
        if (_disposed) return;
        _adapterLost = true;
        Publish(_state with { IsLoading = false, Status = "Browser process stopped. Waiting for the native adapter to recover…" });
    }

    /// <summary>
    /// Handles the adapter created event raised by the UI or runtime.
    /// </summary>
    private void OnAdapterCreated(object? sender, WebViewAdapterEventArgs args)
    {
        if (_disposed) return;
        if (!_adapterLost) { PublishSnapshot("Native browser ready"); return; }
        _adapterLost = false;
        if (!_recoveryLimiter.TryAcquire(DateTimeOffset.UtcNow))
        {
            Publish(_state with { IsLoading = false, Status = "Browser recovery paused after repeated adapter failures. Use Reload to try again." });
            return;
        }
        var restore = _lastCommittedAddress;
        if (restore is null) { PublishSnapshot("Browser adapter recovered."); return; }
        Publish(_state with { Address = restore, IsLoading = true, Status = "Browser adapter recovered. Restoring the last page…" });
        Dispatcher.UIThread.Post(() => { if (!_disposed) _webView.Navigate(restore); });
    }

    /// <summary>
    /// Performs the snapshot step owned by this component.
    /// </summary>
    private void PublishSnapshot(string status, bool isLoading = false)
    {
        void Capture()
        {
            if (_disposed) return;
            Publish(Snapshot(status, isLoading));
        }

        if (Dispatcher.UIThread.CheckAccess()) Capture();
        else Dispatcher.UIThread.Post(Capture);
    }

    private BrowserSnapshot Snapshot(string status, bool isLoading = false) => new(
        _webView.Source,
        string.IsNullOrWhiteSpace(_documentTitle) ? _webView.Source?.Host ?? "Browser" : _documentTitle,
        _webView.CanGoBack,
        _webView.CanGoForward,
        isLoading,
        status,
        _favicon);

    /// <summary>
    /// Performs the publish step owned by this component.
    /// </summary>
    private void Publish(BrowserSnapshot state)
    {
        void Update() { if (_disposed) return; _state = state; StateChanged?.Invoke(this, state); }
        if (Dispatcher.UIThread.CheckAccess()) Update(); else Dispatcher.UIThread.Post(Update);
    }

    /// <summary>
    /// Performs the dispose step owned by this component.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _webView.AdapterCreated -= OnAdapterCreated;
        _webView.AdapterDestroyed -= OnAdapterDestroyed;
        _webView.NavigationStarted -= OnNavigationStarted;
        _webView.NavigationCompleted -= OnNavigationCompleted;
        _webView.NewWindowRequested -= OnNewWindowRequested;
        StateChanged = null;
    }
}
