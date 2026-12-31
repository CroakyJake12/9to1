using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>Document-bound resource timing only. Never exposes a protocol endpoint,
/// headers, request bodies, credentials, paths, fragments or query strings.</summary>
public interface IBrowseNetworkInspector
{
    BrowserDeveloperToolsPreferences InspectorPreferences { get; }
    Task SetCacheBypassAsync(long generation, bool bypass, CancellationToken token);
    Task<IReadOnlyList<BrowseNetworkEntry>> ReadNetworkAsync(long generation, CancellationToken token);
}

public sealed record BrowseNetworkEntry(long Sequence, string Origin, string Kind, int? Status,
    double StartedMs, double DurationMs, long? TransferredBytes, string Protocol);
