using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>Durable default-model-profile context policy for one exact provider/model artifact.
/// The record is stored through Home's canonical <see cref="IHomeCoreStateStore"/> under the same
/// profile/device-local authority as the personal model routes, so the first-time setup is not
/// repeated after restart and an existing profile keeps its confirmed allocation.</summary>
public sealed record HomeModelContextPolicyRecord(
    string StableKey,
    HomeModelContextPolicyMode Mode,
    int EffectiveTokens,
    long ModelCapacity,
    long Revision)
{
    // A missing provider maximum is represented explicitly, never by the user's input.
    // Earlier policies have this flag unset and still require a valid reported capacity.
    public bool CloudBudgetOnly { get; init; }

    internal bool ValidAllocation => EffectiveTokens > 0 && Enum.IsDefined(Mode) &&
        (CloudBudgetOnly ? Mode == HomeModelContextPolicyMode.Manual && ModelCapacity == 0
                         : ModelCapacity > 0 && EffectiveTokens <= ModelCapacity);
}

public interface IHomeModelContextPolicyRepository
{
    Task<HomeModelContextPolicyRecord?> GetAsync(string stableKey, CancellationToken cancellationToken = default);

    // The catalogue must not read the whole state store once per row.
    async Task<IReadOnlyDictionary<string, HomeModelContextPolicyRecord>> GetManyAsync(
        IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        var saved = new Dictionary<string, HomeModelContextPolicyRecord>(StringComparer.Ordinal);
        foreach (var key in keys)
            if (await GetAsync(key, cancellationToken).ConfigureAwait(false) is { } policy)
                saved[key] = policy;
        return saved;
    }

    /// <summary>Saves the policy only when <paramref name="expectedRevision"/> still matches the
    /// stored record (zero for a first save). Returns null on a stale revision/refusal so the caller
    /// can surface a conflict instead of overwriting a concurrent profile change.</summary>
    Task<HomeModelContextPolicyRecord?> SaveAsync(HomeModelContextPolicyRecord record, long expectedRevision,
        CancellationToken cancellationToken = default);
}

/// <summary>Home's durable CAS context-policy store. It reuses the canonical record store rather
/// than a second profile database; every record names its exact stable model key and revision.</summary>
public sealed class HomeModelContextPolicyRepository(IHomeCoreStateStore store) : IHomeModelContextPolicyRepository
{
    private const string RecordType = "home.model-context-policy";

    /// <summary>A profile-owned policy key: the authenticated profile and the exact model stable
    /// identity are length-prefixed so two profiles or IDs containing separators cannot collide.</summary>
    public static string ProfileKey(string profileId, string modelStableKey) =>
        $"{profileId.Length}:{profileId}{modelStableKey.Length}:{modelStableKey}";

    public async Task<HomeModelContextPolicyRecord?> GetAsync(string stableKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home context-policy state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record => record.RecordId == RecordId(stableKey));
        return envelope is null ? null : Decode(envelope);
    }

    public async Task<IReadOnlyDictionary<string, HomeModelContextPolicyRecord>> GetManyAsync(
        IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        var selected = keys.Select(RecordId).ToHashSet(StringComparer.Ordinal);
        var saved = new Dictionary<string, HomeModelContextPolicyRecord>(StringComparer.Ordinal);
        if (selected.Count == 0) return saved;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException("Home context-policy state unavailable.");
        foreach (var envelope in read.State!.Records.Where(item => selected.Contains(item.RecordId)))
        {
            var policy = Decode(envelope);
            saved.Add(policy.StableKey, policy);
        }
        return saved;
    }

    public async Task<HomeModelContextPolicyRecord?> SaveAsync(HomeModelContextPolicyRecord record,
        long expectedRevision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(record.StableKey) || record.Revision != expectedRevision + 1
            || !record.ValidAllocation)
            return null;
        var envelope = new HomeCoreStateRecord(RecordId(record.StableKey), RecordType, 1, HomeDataScope.DeviceLocal,
            HomeRecordAuthority.LocalCanonical, record.Revision, JsonSerializer.SerializeToElement(record));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess ? Decode(write.State!.Records.Single(item => item.RecordId == envelope.RecordId)) : null;
    }

    private static HomeModelContextPolicyRecord Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home context-policy schema; state preserved.");
        var record = envelope.Payload.Deserialize<HomeModelContextPolicyRecord>()
            ?? throw new InvalidDataException("Home context-policy payload is invalid.");
        if (string.IsNullOrWhiteSpace(record.StableKey) || envelope.RecordId != RecordId(record.StableKey)
            || envelope.Revision != record.Revision || !record.ValidAllocation)
            throw new InvalidDataException("Home context-policy identity, revision or allocation is invalid.");
        return record;
    }

    private static string RecordId(string stableKey) => "home.model-context-policy:" + stableKey;
}
