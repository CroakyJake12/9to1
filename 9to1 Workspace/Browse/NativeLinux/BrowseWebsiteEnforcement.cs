using System.Text.Json;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

internal sealed partial class ChromiumEngineTab
{
    private readonly BrowseWebsitePolicy? _websites;
    private Task? _websiteClock;
    private volatile string? _websiteRefusal;

    private async Task RestrictWebsiteAsync(Uri expected, BrowserWebsiteDecision decision)
    {
        if (_retiring || _disposed || CompletedMainFrame != expected) return;
        if (decision.Refusal == null)
        {
            await NavigateAsync(decision.Destination, _settledCaptureLifetime.Token).ConfigureAwait(false);
            return;
        }
        await LeaveRestrictedWebsiteAsync(decision.Refusal, expected).ConfigureAwait(false);
    }

    private async Task LeaveRestrictedWebsiteAsync(string reason, Uri address)
    {
        if (_retiring || _disposed) return;
        lock (_gate)
        {
            _websiteRefusal = reason;
            _loadingMainFrame = _completedMainFrame = null;
            ++_documentGeneration;
            AdvancePresentationLocked();
        }
        if (_view is ChromiumEngineSurface surface) surface.InvalidateDocument();
        Publish(State with { Address = address, Title = address.Host, IsLoading = false, Status = reason });
        await SendVoidAsync("Page.navigate", new { url = "about:blank" }, CancellationToken.None).ConfigureAwait(false);
    }

    private bool ApplyRequestRule(JsonElement parameters, Uri uri, string requestId)
    {
        if (_websites == null || uri.Scheme is not ("http" or "https")) return false;
        var decision = _websites.Check(uri);
        if (decision.Refusal == null && decision.Destination == uri) return false;
        // Never forward the original request, POST body, path or query to a
        // different host. Only initiate an independent top-level navigation.
        FailFetch(requestId, "BlockedByClient");
        if (_mainFrameId != null && parameters.TryGetProperty("frameId", out var frame) &&
            frame.GetString() == _mainFrameId)
        {
            if (decision.Refusal != null) _ = QueueInputAsync(() => LeaveRestrictedWebsiteAsync(decision.Refusal, uri));
            else _ = QueueInputAsync(() => NavigateAsync(decision.Destination, CancellationToken.None));
        }
        return true;
    }
}

internal sealed partial class GeckoEngineTab
{
    private readonly BrowseWebsitePolicy? _websites;
    private Task? _websiteClock;
    private volatile string? _websiteRefusal;

    private Task RestrictWebsiteAsync(Uri expected, BrowserWebsiteDecision decision) =>
        Enqueue(() => CompletedMainFrame == expected && !_retiring && !_disposed
            ? LeaveRestrictedWebsiteAsync(decision, expected) : Task.CompletedTask);

    private async Task LeaveRestrictedWebsiteAsync(BrowserWebsiteDecision decision, Uri address)
    {
        if (decision.Refusal == null)
        {
            await NavigateCoreAsync(decision.Destination, _lifetime.Token).ConfigureAwait(false);
            return;
        }
        lock (_gate)
        {
            _websiteRefusal = decision.Refusal;
            _completedMainFrame = null;
            _pendingExplicitNavigation = false;
            Interlocked.Increment(ref _documentGeneration);
            _presentationGeneration++;
        }
        _surface.InvalidateDocument();
        Publish(State with { Address = address, Title = address.Host, IsLoading = false, Status = decision.Refusal });
        await SendVoidAsync("browsingContext.navigate", new
        {
            context = RequireContext(), url = "about:blank", wait = "none"
        }, _lifetime.Token).ConfigureAwait(false);
    }
}
