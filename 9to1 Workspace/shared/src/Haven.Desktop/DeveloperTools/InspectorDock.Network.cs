#if !ANDROID
using HavenOS.Apps.Browse;

namespace Haven.Desktop.DeveloperTools;

internal sealed partial class InspectorDock
{
    private CancellationTokenSource? _networkLifetime;
    private IReadOnlyList<BrowseNetworkEntry> _networkRows = [];
    private bool _networkPaused, _networkFailures;
    private long _networkCleared;

    private void StopNetwork(bool preserve = true)
    {
        if (preserve && _networkLifetime != null) RememberNetwork();
        _priorNetworkRows = [];
        var previous = _networkLifetime;
        _networkLifetime = null;
        previous?.Cancel();
        _networkRows = [];
        _networkPaused = _networkFailures = false;
        _networkCleared = 0;
        _view.Set("Timings", "");
        _view.Set("Resources", "");
    }

    private void SyncNetwork()
    {
        if (_tab != "Network" || !Visible ||
            _target is not { Browser: IBrowseNetworkInspector source, DocumentGeneration: long document })
        {
            if (_networkLifetime != null) StopNetwork();
            _view.Set("LiveNetwork", false);
            return;
        }
        if (_networkLifetime == null)
        {
            RestoreNetwork(source, document);
            var lifetime = _networkLifetime = new CancellationTokenSource();
            var generation = _generation;
            Observe(_work.RunAsync(async operation =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(operation.Token, lifetime.Token);
                var token = linked.Token;
                try
                {
                    while (!token.IsCancellationRequested && Visible && Current(generation))
                    {
                        if (!_networkPaused)
                        {
                            if (!await _authorise(token))
                            {
                                if (!token.IsCancellationRequested && Current(generation)) Unavailable();
                                return;
                            }
                            if (token.IsCancellationRequested || !Current(generation)) return;
                            var rows = await source.ReadNetworkAsync(document, token);
                            if (token.IsCancellationRequested || !Current(generation)) return;
                            if (!_networkPaused && !_networkRows.SequenceEqual(rows))
                            {
                                // A paused observer can expire and replay its buffered
                                // navigation before subsequent resources arrive. Only
                                // StopNetwork may release this document's Clear boundary.
                                _networkRows = rows;
                                PublishNetwork();
                                _loader?.RefreshBindings();
                            }
                        }
                        await Task.Delay(750, token);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (!token.IsCancellationRequested && Current(generation))
                    {
                        StopNetwork();
                        _view.Set("LiveNetwork", false);
                        _view.Set("Timings", "Live timing unavailable. Refresh to retry.");
                        _loader?.RefreshBindings();
                    }
                }
                finally
                {
                    if (ReferenceEquals(_networkLifetime, lifetime)) StopNetwork();
                    lifetime.Dispose();
                }
            }));
        }
        PublishNetwork();
    }

    private void PublishNetwork()
    {
        var live = _networkRows.Where(r => r.Sequence > _networkCleared).ToArray();
        var prior = _priorNetworkRows.TakeLast(Math.Max(0, 200 - live.Length));
        var rows = live.Reverse().Select(row => (Entry: row, Earlier: false))
            .Concat(prior.Reverse().Select(row => (Entry: row, Earlier: true)))
            .Where(item => !_networkFailures || item.Entry.Status >= 400).ToArray();
        var state = _networkPaused ? "Paused" : "Live";
        _view.Set("LiveNetwork", true);
        _view.Set("NetworkToggle", _networkPaused ? "Resume" : "Pause");
        _view.Set("NetworkFilter", _networkFailures ? "Show all" : "HTTP errors");
        _view.Set("Timings", $"{state}  ·  {rows.Length} completed  ·  {rows.Count(r => r.Entry.Status >= 400)} HTTP errors");
        _view.Set("Resources", rows.Length == 0
            ? (_networkFailures ? "No HTTP errors reported." : "Waiting for completed requests…")
            : string.Join("\n\n", rows.Select(item =>
            {
                var r = item.Entry;
                return (item.Earlier ? "Earlier page  ·  " : "") + $"{r.Status?.ToString() ?? "—"}  {r.Kind}  {r.Protocol}  {r.Origin}\n" +
                $"+{r.StartedMs:0} ms  ·  {r.DurationMs:0} ms  ·  " +
                (r.TransferredBytes is long bytes ? $"{bytes:N0} B" : "Size unavailable");
            })));
    }
}
#endif
