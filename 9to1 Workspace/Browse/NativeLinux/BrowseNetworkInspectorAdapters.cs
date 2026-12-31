using Haven.Browser;
using System.Text.Json;

namespace HavenOS.Apps.Browse;

internal static class BrowseNetworkTiming
{
    // Observe the resource timeline in the existing isolated inspector realm.
    // The page owns its timing buffers. Never clear, resize or monkey-patch them.
    // Expire the observer even if a dock or transport disappears mid-read.
    internal const string Script = """
        (() => {
          const key = '__nineNetworkTimeline';
          let state = globalThis[key];
          if (!state) {
            state = { rows: [], count: 0 };
            const append = e => {
              if (!e.name || e.name.length > 8192) return;
              let url;
              try { url = new URL(e.name); } catch { return; }
              if (url.protocol !== 'https:' && url.protocol !== 'http:') return;
              const kind = e.entryType === 'navigation' ? 'document' : e.initiatorType;
              const row = {
                Sequence: ++state.count, Origin: url.origin,
                Kind: String(kind || 'other').slice(0,32),
                Status: e.responseStatus || null,
                StartedMs: Math.round(e.startTime), DurationMs: Math.round(e.duration),
                TransferredBytes: e.transferSize || (e.decodedBodySize ? 0 : null),
                Protocol: String(e.nextHopProtocol || '').slice(0,16)
              };
              state.rows.push(row);
              if (state.rows.length > 200) state.rows.shift();
            };
            for (const entry of performance.getEntriesByType('navigation')) append(entry);
            state.observer = new PerformanceObserver(entries => {
              for (const entry of entries.getEntries()) append(entry);
            });
            state.observer.observe({type: 'resource', buffered: true});
            globalThis[key] = state;
          }
          clearTimeout(state.expiry);
          state.expiry = setTimeout(() => {
            state.observer.disconnect();
            delete globalThis[key];
          }, 3000);
          return JSON.stringify(state.rows);
        })()
        """;

    internal static IReadOnlyList<BrowseNetworkEntry> Parse(string? raw)
    {
        if (raw is null || raw.Length > 192_000)
            throw new InvalidDataException("Resource timing is unavailable.");
        var rows = JsonSerializer.Deserialize<BrowseNetworkEntry[]>(raw);
        if (rows is null || rows.Length > BrowseInspectorLimits.MaximumResources)
            throw new InvalidDataException("Invalid resource timing data.");
        return rows.Where(row => row is not null && row.Sequence > 0 &&
            Uri.TryCreate(row.Origin, UriKind.Absolute, out var origin) &&
            origin.Scheme is "http" or "https" && origin.UserInfo.Length == 0 &&
            origin.GetLeftPart(UriPartial.Authority) == row.Origin &&
            row.Kind is { Length: <= 32 } && row.Kind.All(char.IsAsciiLetterOrDigit) &&
            row.Protocol is { Length: <= 16 } && row.Protocol.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '-') &&
            row.Status is null or >= 100 and <= 599 && row.TransferredBytes is null or >= 0 &&
            double.IsFinite(row.StartedMs) && row.StartedMs >= 0 &&
            double.IsFinite(row.DurationMs) && row.DurationMs >= 0).ToArray();
    }
}

internal sealed partial class ChromiumEngineTab : IBrowseNetworkInspector
{
    private readonly Func<BrowserDeveloperToolsPreferences>? _inspectorPreferences;
    public BrowserDeveloperToolsPreferences InspectorPreferences => _inspectorPreferences?.Invoke() ?? new();

    public async Task SetCacheBypassAsync(long generation, bool bypass, CancellationToken token)
    {
        if (_retiring || _disposed || bypass && !InspectorCurrent(generation)) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await SendVoidAsync("Network.setCacheDisabled", new { cacheDisabled = bypass }, timeout.Token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<BrowseNetworkEntry>> ReadNetworkAsync(long generation, CancellationToken token)
    {
        await _inspectorGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!InspectorCurrent(generation)) return [];
            var context = await EnsureInspectorContextAsync(generation, token).ConfigureAwait(false);
            var result = await EvaluateInspectorAsync(context, BrowseNetworkTiming.Script, token).ConfigureAwait(false);
            return InspectorCurrent(generation) ? BrowseNetworkTiming.Parse(result) : [];
        }
        finally { _inspectorGate.Release(); }
    }
}

internal sealed partial class GeckoEngineTab : IBrowseNetworkInspector
{
    private readonly Func<BrowserDeveloperToolsPreferences>? _inspectorPreferences;
    public BrowserDeveloperToolsPreferences InspectorPreferences => _inspectorPreferences?.Invoke() ?? new();

    private bool _inspectorCacheBypass;

    public Task SetCacheBypassAsync(long generation, bool bypass, CancellationToken token) =>
        Enqueue(async () =>
        {
            if (_retiring || _disposed || bypass && !InspectorCurrent(generation)) return;
            await ChangeCacheAsync(bypass, token).ConfigureAwait(false);
            _inspectorCacheBypass = bypass;
        });

    private async Task ChangeCacheAsync(bool bypass, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await SendVoidAsync("network.setCacheBehavior", new
        {
            cacheBehavior = bypass ? "bypass" : "default", contexts = new[] { RequireContext() }
        }, timeout.Token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<BrowseNetworkEntry>> ReadNetworkAsync(long generation, CancellationToken token)
    {
        await _inspectorGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!InspectorCurrent(generation)) return [];
            var result = await EvaluateInspectorAsync(BrowseNetworkTiming.Script, token).ConfigureAwait(false);
            return InspectorCurrent(generation) ? BrowseNetworkTiming.Parse(result) : [];
        }
        finally { _inspectorGate.Release(); }
    }
}
