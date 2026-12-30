namespace Haven.Application.Haven;

/// <summary>One GPU's actual reported memory use for the resource monitor. Values come
/// from the canonical local runtime status and are never estimated.</summary>
public sealed record HavenResourceGpu(string Name, int UsedMiB, int TotalMiB, int FreeMiB);

/// <summary>Truthful, typed resource snapshot for the hosted profile/avatar menu's compact
/// Resource monitor. Missing measurements remain null/empty; the presenter renders an honest
/// unavailable state instead of inventing speeds, memory totals or active requests.</summary>
public sealed record HavenResourceMonitorSnapshot(
    string? SelectedModel,
    string RuntimePhase,
    IReadOnlyList<string> LoadedModels,
    double? TokensPerSecond,
    long RamAvailableMiB,
    long RamTotalMiB,
    IReadOnlyList<HavenResourceGpu> Gpus,
    int ActiveRequests,
    int? ActiveAgents,
    DateTimeOffset UpdatedAt,
    string? UnavailableReason = null);

/// <summary>Optional host capability that supplies the genuine Resource monitor snapshot.
/// A host that does not own local runtime observation omits this interface; Browse then shows
/// the section with a truthful unavailable state.</summary>
public interface IHavenResourceMonitorContext
{
    bool ShowResourceDiagnostics => false;
    Task<HavenResourceMonitorSnapshot?> ReadResourceMonitorAsync(CancellationToken cancellationToken = default);
}
