using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>V7 s13.C.21 per-profile Mesh choices. They are two independent opt-in switches, in
/// the authored order: synchronise weights and profile across the Mesh, then use the profile as
/// a remote endpoint. Each is a persisted preference, not a claim that a transfer, an endpoint
/// or a remote inference route is actually running.</summary>
public sealed record HomeModelMeshPreferenceRecord(
    string StableKey,
    string ProfileId,
    string ModelStableKey,
    bool SyncWeightsAndProfile,
    bool RemoteEndpoint,
    long Revision);

public sealed record HomeModelMeshPreferenceValidation(
    bool Succeeded,
    string Explanation);

public static class HomeModelMeshPreferenceEditor
{
    public const string SyncExplanation =
        "Synchronise the profile and, where eligible, its local model weights and compatible artifacts " +
        "across authorised Mesh devices. Licence, entitlement, storage and device compatibility are " +
        "checked by the Mesh owner; this switch does not copy credentials or claim a model is loadable.";

    public const string EndpointExplanation =
        "Make this profile available as an authenticated remote inference endpoint on this device to " +
        "other authorised devices in the same Mesh namespace. Readiness, resource admission, role and " +
        "permission checks remain with the serving device; this switch does not download weights by itself.";

    public const string RemoteOnlyExplanation =
        "This provider has no transferable local weights. Profile configuration can synchronise, but " +
        "no weights can be copied to another device.";

    public const string DisabledExplanation =
        "Disabling a switch stops future applicable synchronisation. It does not delete weights, the " +
        "profile or an existing endpoint without a separate reviewed action.";

    /// <summary>The two independent switches in the authored s13.C.21 order.</summary>
    public static IReadOnlyList<string> SwitchLabels { get; } =
    [
        "Sync weights and profile across your Mesh",
        "Use as remote endpoint for other devices on the Mesh",
    ];

    /// <summary>Validates the pair. A remote-only provider can still synchronise its profile
    /// configuration but cannot copy weights; disabling is always allowed. No option grants new
    /// permissions, transfers credentials or invents device readiness.</summary>
    public static HomeModelMeshPreferenceValidation Validate(bool syncWeightsAndProfile,
        bool remoteEndpoint, bool providerHasNoTransferableWeights)
    {
        if (providerHasNoTransferableWeights && syncWeightsAndProfile)
            return new(true, RemoteOnlyExplanation);
        if (syncWeightsAndProfile && remoteEndpoint)
            return new(true, SyncExplanation + " " + EndpointExplanation);
        if (syncWeightsAndProfile)
            return new(true, SyncExplanation);
        if (remoteEndpoint)
            return new(true, EndpointExplanation);
        return new(true, DisabledExplanation);
    }
}

public interface IHomeModelMeshPreferenceRepository
{
    Task<HomeModelMeshPreferenceRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default);

    /// <summary>Saves only when <paramref name="expectedRevision"/> still matches the stored
    /// preference (zero for a first save). Null means it changed concurrently.</summary>
    Task<HomeModelMeshPreferenceRecord?> SaveAsync(HomeModelMeshPreferenceRecord record,
        long expectedRevision, CancellationToken cancellationToken = default);
}

/// <summary>Durable Mesh preferences through Home's canonical record store. They are owned by the
/// authenticated local profile and the exact model identity, contain no credentials, and never
/// stand in for the Mesh runtime's actual device or transfer state.</summary>
public sealed class HomeModelMeshPreferenceRepository(IHomeCoreStateStore store)
    : IHomeModelMeshPreferenceRepository
{
    private const string RecordType = "home.model-mesh-preference";

    public static string ProfileKey(string profileId, string modelStableKey) =>
        $"{profileId.Length}:{profileId}{modelStableKey.Length}:{modelStableKey}";

    public async Task<HomeModelMeshPreferenceRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home Mesh preference state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record => record.RecordId == RecordId(stableKey));
        return envelope is null ? null : Decode(envelope);
    }

    public async Task<HomeModelMeshPreferenceRecord?> SaveAsync(HomeModelMeshPreferenceRecord record,
        long expectedRevision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(record.StableKey) || string.IsNullOrWhiteSpace(record.ProfileId) ||
            string.IsNullOrWhiteSpace(record.ModelStableKey) || record.Revision != expectedRevision + 1 ||
            !string.Equals(record.StableKey,
                ProfileKey(record.ProfileId, record.ModelStableKey), StringComparison.Ordinal))
            return null;
        var envelope = new HomeCoreStateRecord(RecordId(record.StableKey), RecordType, 1,
            HomeDataScope.DeviceLocal, HomeRecordAuthority.LocalCanonical, record.Revision,
            JsonSerializer.SerializeToElement(record));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? Decode(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    private static HomeModelMeshPreferenceRecord Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home Mesh preference schema; state preserved.");
        var record = envelope.Payload.Deserialize<HomeModelMeshPreferenceRecord>()
            ?? throw new InvalidDataException("Home Mesh preference payload is invalid.");
        if (string.IsNullOrWhiteSpace(record.StableKey) || string.IsNullOrWhiteSpace(record.ProfileId) ||
            string.IsNullOrWhiteSpace(record.ModelStableKey) || envelope.RecordId != RecordId(record.StableKey) ||
            envelope.Revision != record.Revision || record.Revision < 1 ||
            !string.Equals(record.StableKey,
                ProfileKey(record.ProfileId, record.ModelStableKey), StringComparison.Ordinal))
            throw new InvalidDataException("Home Mesh preference identity or revision is invalid.");
        return record;
    }

    private static string RecordId(string stableKey) => "home.model-mesh-preference:" + stableKey;
}
