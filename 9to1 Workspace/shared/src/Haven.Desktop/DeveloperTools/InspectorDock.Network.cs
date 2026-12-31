#if !ANDROID
using HavenOS.Apps.Browse;

namespace Haven.Desktop.DeveloperTools;

internal sealed partial class InspectorDock
{
    private CancellationTokenSource? _networkLifetime;
    private IReadOnlyList<BrowseNetworkEntry> _networkRows = [];
    private bool _networkPaused, _networkFailures;
    private long _networkCleared;

    private void StopNetwork()
    {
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
                                if (rows.LastOrDefault()?.Sequence < _networkRows.LastOrDefault()?.Sequence)
                                    _networkCleared = 0;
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
        var rows = _networkRows.Where(r => r.Sequence > _networkCleared &&
            (!_networkFailures || r.Status >= 400)).Reverse().ToArray();
        var state = _networkPaused ? "Paused" : "Live";
        _view.Set("LiveNetwork", true);
        _view.Set("NetworkToggle", _networkPaused ? "Resume" : "Pause");
        _view.Set("NetworkFilter", _networkFailures ? "Show all" : "HTTP errors");
        _view.Set("Timings", $"{state}  ·  {rows.Length} completed  ·  {rows.Count(r => r.Status >= 400)} HTTP errors");
        _view.Set("Resources", rows.Length == 0
            ? (_networkFailures ? "No HTTP errors reported." : "Waiting for completed requests…")
            : string.Join("\n\n", rows.Select(r =>
                $"{r.Status?.ToString() ?? "—"}  {r.Kind}  {r.Protocol}  {r.Origin}\n" +
                $"+{r.StartedMs:0} ms  ·  {r.DurationMs:0} ms  ·  " +
                (r.TransferredBytes is long bytes ? $"{bytes:N0} B" : "Size unavailable"))));
    }
}
#endif
