#if !ANDROID
using Haven.Browser;
using Haven.Core;
using Haven.CUI.DevTools;
using HavenOS.Apps.Browse;
using System.Runtime.CompilerServices;

namespace Haven.Desktop.DeveloperTools;

internal sealed partial class InspectorDock
{
    private sealed record PriorRequests(Guid Tab, string Profile, string Origin, long Document,
        IReadOnlyList<BrowseNetworkEntry> Current, IReadOnlyList<BrowseNetworkEntry> Previous);
    private readonly ConditionalWeakTable<IBrowseNetworkInspector, PriorRequests> _previousRequests = new();
    private IReadOnlyList<BrowseNetworkEntry> _priorNetworkRows = [];
    private BrowserDeveloperToolsPreferences _preferences = new();
    private CancellationTokenSource? _cacheLifetime;
    private readonly SemaphoreSlim _cacheSerial = new(1, 1);

    private void OpenBrowserDefaults(InspectorTarget target, bool inspectElement)
    {
        if (target.Browser is not IBrowseNetworkInspector browser || target.DocumentGeneration is not long document) return;
        _preferences = browser.InspectorPreferences;
        if (!_preferences.PreserveNetworkLog || target.Privacy != BrowserTabPrivacy.Standard)
            _previousRequests.Remove(browser);
        if (!inspectElement)
        {
            _tab = _preferences.DefaultPanel switch
            {
                "Console" => "Console",
                "Network" => "Network",
                _ => "Inspector"
            };
        }
        _layout = _layout.Show(_tab switch
        {
            "Console" => DevToolsPanel.Console,
            "Network" => DevToolsPanel.Resources,
            _ => DevToolsPanel.Elements
        });
        if (_preferences.DockPosition == "Detached") PopOut();
        else _layout = _layout.Dock(_preferences.DockPosition == "Right" ? DevToolsDockPosition.Right : DevToolsDockPosition.Bottom);
        if (_preferences.DisableCache) BeginCacheBypass(browser, document);
    }

    private void BeginCacheBypass(IBrowseNetworkInspector browser, long document)
    {
        var lifetime = _cacheLifetime = new CancellationTokenSource();
        var generation = _generation;
        Observe(_work.RunAsync(async operation =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, operation.Token);
            var token = linked.Token;
            var entered = false;
            try
            {
                await _cacheSerial.WaitAsync(token);
                entered = true;
                if (!Current(generation) || !Visible || token.IsCancellationRequested) return;
                await browser.SetCacheBypassAsync(document, true, token);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (Current(generation) && Visible) Message("This browser could not bypass the cache.");
            }
            finally
            {
                if (entered)
                {
                    // A close may race the command acknowledgement. Always reset
                    // this same context before a later open can set another override.
                    try { await browser.SetCacheBypassAsync(document, false, CancellationToken.None); }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        if (!_closing) _notify("Close the original tab to restore its normal cache behaviour.");
                    }
                    finally { _cacheSerial.Release(); }
                }
                if (ReferenceEquals(_cacheLifetime, lifetime)) _cacheLifetime = null;
                lifetime.Dispose();
            }
        }));
    }

    private void CloseBrowserDefaults(bool preserve)
    {
        _cacheLifetime?.Cancel();
        _cacheLifetime = null;
        if (_target?.Browser is IBrowseNetworkInspector browser && !preserve)
            _previousRequests.Remove(browser);
        StopNetwork(preserve);
        _preferences = new();
    }

    private void RememberNetwork()
    {
        if (!_preferences.PreserveNetworkLog || _target is not
            { Browser: IBrowseNetworkInspector browser, DocumentGeneration: long document, Privacy: BrowserTabPrivacy.Standard } target)
            return;
        var current = _networkRows.Where(r => r.Sequence > _networkCleared).TakeLast(200).ToArray();
        _previousRequests.Remove(browser);
        _previousRequests.Add(browser, new(target.Tab, target.Profile, target.Scope, document, current,
            _priorNetworkRows.TakeLast(200 - current.Length).ToArray()));
    }

    private void RestoreNetwork(IBrowseNetworkInspector browser, long document)
    {
        if (!_previousRequests.TryGetValue(browser, out var saved)) return;
        _previousRequests.Remove(browser);
        if (!_preferences.PreserveNetworkLog || _target is not { Privacy: BrowserTabPrivacy.Standard } target ||
            target.Tab != saved.Tab || target.Profile != saved.Profile || target.Scope != saved.Origin) return;
        _priorNetworkRows = saved.Document == document ? saved.Previous :
            saved.Previous.Concat(saved.Current).TakeLast(200).ToArray();
    }
}
#endif
