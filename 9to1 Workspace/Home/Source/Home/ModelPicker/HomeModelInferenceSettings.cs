using System.Globalization;
using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>The V7 s13.C.7 inference engine choices, in the authored order. The label is a
/// request; it is never treated as evidence that the selected model or backend supports that
/// engine.</summary>
public enum HomeModelInferenceEngine
{
    Thunder,
    Lightning,
    Galileo,
    Silhouetto,
    Fandango,
}

/// <summary>How the actual model/backend capability was reported for an engine request.</summary>
public enum HomeModelEngineSupport
{
    Unknown,
    Supported,
    Unsupported,
}

/// <summary>Read-only device evidence used to draw the eligible device pool. Unknown capacity is
/// null, never zero or a guessed device; no memory is added across cards.</summary>
public sealed record HomeModelInferenceDevice(
    string DeviceId,
    string Name,
    long? TotalMemoryBytes,
    long? AvailableMemoryBytes);

public sealed record HomeModelInferenceDevicePool(
    DateTimeOffset ObservedAt,
    long? TotalRamBytes,
    long? AvailableRamBytes,
    IReadOnlyList<HomeModelInferenceDevice> Gpus,
    string? Limitation = null)
{
    /// <summary>True only when at least one real capacity was observed. A limitation by itself is
    /// not an observation.</summary>
    public bool HasObservation => TotalRamBytes is > 0 || Gpus.Any(gpu => gpu.TotalMemoryBytes is > 0);
}

/// <summary>The model/backend's actual reported engine support. A null list means capability was
/// not reported; an empty list means no engine was reported as supported.</summary>
public sealed record HomeModelInferenceCapability(
    IReadOnlyList<HomeModelInferenceEngine>? ReportedSupported,
    string? Limitation = null);

public sealed record HomeModelEngineDecision(
    HomeModelEngineSupport Support,
    string Explanation);

/// <summary>The per-profile inference preferences. A saved value is a request, not an exclusive
/// device reservation or a claim that the model is loaded.</summary>
public sealed record HomeModelInferencePreferences(
    HomeModelInferenceEngine? Engine,
    string[] IncludedDeviceIds,
    long? VramLimitBytes,
    long? SystemRamLimitBytes,
    long MinimumRamHeadroomBytes,
    long MinimumVramHeadroomBytes);

public sealed record HomeModelInferenceSettingsRecord(
    string StableKey,
    string ProfileId,
    string ModelStableKey,
    bool InheritGlobalDefaults,
    HomeModelInferencePreferences Preferences,
    long Revision);

public sealed record HomeModelInferenceDefaultsRecord(
    string StableKey,
    string ProfileId,
    HomeModelInferencePreferences Preferences,
    long Revision);

public sealed record HomeModelInferenceSettingsValidation(
    bool Succeeded,
    string Explanation);

public sealed record HomeModelInferenceEffective(
    HomeModelInferencePreferences Preferences,
    bool Inherited,
    string Explanation);

/// <summary>One authored row in the eligible device pool. A saved device that is not currently
/// observed is retained but is not drawn as usable capacity.</summary>
public sealed record HomeModelInferenceDeviceChoice(
    string DeviceId,
    string Label,
    bool Observed,
    bool Included,
    string Explanation);

/// <summary>The authored inference-settings labels, inheritance rules, device projection and
/// validation. No engine label proves model support, and no saved allocation reserves a physical
/// device or changes system workloads.</summary>
public static class HomeModelInferenceSettingsEditor
{
    public const long GiB = 1024L * 1024 * 1024;
    public const long MinimumHeadroomBytes = 0;
    public const long MaximumOptionalLimitBytes = 1024L * GiB;

    public const string PoolBoundary =
        "Device identities and capacities are read from this device. A saved allocation is a request " +
        "for this profile, not an exclusive reservation; serving-device resource availability and " +
        "headroom remain authoritative. Removing a resource from the pool does not disable the " +
        "physical device or change unrelated system workloads.";

    public const string EngineBoundary =
        "The engine choice is validated against the model/backend capability that is actually " +
        "reported. An engine label never proves that a model supports it, and an unsupported or " +
        "unverified choice is not presented as effective.";

    public const string InheritanceExplanation =
        "Inference settings inherit the 9to1 global defaults by default. Changing a global default " +
        "reaches every profile that still inherits it; choosing an override keeps the saved values " +
        "below and is not overwritten by later default changes.";

    public static IReadOnlyList<HomeModelInferenceEngine> EngineOrder { get; } =
    [
        HomeModelInferenceEngine.Thunder,
        HomeModelInferenceEngine.Lightning,
        HomeModelInferenceEngine.Galileo,
        HomeModelInferenceEngine.Silhouetto,
        HomeModelInferenceEngine.Fandango,
    ];

    public static string EngineLabel(HomeModelInferenceEngine engine) => engine switch
    {
        HomeModelInferenceEngine.Thunder => "Thunder — MoEs",
        HomeModelInferenceEngine.Lightning => "Lightning — Dense",
        HomeModelInferenceEngine.Galileo => "Galileo — Decision",
        HomeModelInferenceEngine.Silhouetto => "Silhouetto — Vision",
        HomeModelInferenceEngine.Fandango => "Fandango — Voice",
        _ => engine.ToString(),
    };

    public static HomeModelEngineDecision EvaluateEngine(HomeModelInferenceEngine engine,
        HomeModelInferenceCapability? capability)
    {
        if (!Enum.IsDefined(engine))
            return new(HomeModelEngineSupport.Unsupported,
                "Choose one of the authored inference engines in this build.");
        if (capability?.ReportedSupported is not { } supported)
            return new(HomeModelEngineSupport.Unknown,
                "This build has no model or backend engine capability report. The choice is stored as a " +
                "requested engine and its support is unverified.");
        if (supported.Any(item => item == engine))
            return new(HomeModelEngineSupport.Supported,
                $"The model reports support for {EngineLabel(engine)}.");
        var reported = supported.Count == 0
            ? "no inference engine"
            : string.Join(", ", supported.Select(EngineLabel));
        return new(HomeModelEngineSupport.Unsupported,
            $"The model reports support for {reported}, so {EngineLabel(engine)} cannot be saved as " +
            "an effective engine for this profile.");
    }

    public static HomeModelInferencePreferences EmptyPreferences { get; } =
        new(null, [], null, null, 0, 0);

    /// <summary>Resolves the explicit inheritance state. A global default change reaches an
    /// inheriting profile; a deliberate override keeps its own values and is not overwritten.</summary>
    public static HomeModelInferenceEffective Resolve(HomeModelInferenceSettingsRecord? settings,
        HomeModelInferenceDefaultsRecord? defaults)
    {
        if (settings is null)
            return new(defaults?.Preferences ?? EmptyPreferences, true,
                Inherit(inherits: true, hasDefaults: defaults is not null));
        if (settings.InheritGlobalDefaults)
            return new(defaults?.Preferences ?? EmptyPreferences, true,
                Inherit(inherits: true, hasDefaults: defaults is not null));
        return new(settings.Preferences, false,
            "This profile overrides the 9to1 global defaults. Its saved engine and resource limits " +
            "are retained, and a later global-default change does not overwrite them.");
    }

    private static string Inherit(bool inherits, bool hasDefaults) =>
        inherits
            ? hasDefaults
                ? "Using the 9to1 global inference defaults for this profile."
                : "Inheriting the 9to1 global defaults; no global inference default is saved yet."
            : InheritanceExplanation;

    public static HomeModelInferenceSettingsValidation Validate(HomeModelInferencePreferences preferences,
        HomeModelInferenceDevicePool? pool = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (preferences.Engine is { } engine && !Enum.IsDefined(engine))
            return new(false, "Choose one of the authored inference engines in this build.");
        var ids = preferences.IncludedDeviceIds ?? [];
        if (ids.Any(string.IsNullOrWhiteSpace))
            return new(false, "A device allocation has no device identity and cannot be saved.");
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            return new(false, "The same GPU allocation appears twice. Keep one allocation per device.");
        if (ids.Length > 64)
            return new(false, $"There are {ids.Length} GPU allocations; at most 64 can be saved.");
        if (preferences.VramLimitBytes is <= 0)
            return new(false, "A VRAM limit must be a positive allocation, or blank for no profile limit.");
        if (preferences.VramLimitBytes is > MaximumOptionalLimitBytes)
            return new(false,
                $"The VRAM limit is {FormatBytes(preferences.VramLimitBytes.Value)}; choose at most " +
                $"{FormatBytes(MaximumOptionalLimitBytes)} or blank.");
        if (preferences.SystemRamLimitBytes is <= 0)
            return new(false, "A system RAM limit must be a positive allocation, or blank for no profile limit.");
        if (preferences.SystemRamLimitBytes is > MaximumOptionalLimitBytes)
            return new(false,
                $"The system RAM limit is {FormatBytes(preferences.SystemRamLimitBytes.Value)}; choose at most " +
                $"{FormatBytes(MaximumOptionalLimitBytes)} or blank.");
        if (preferences.MinimumRamHeadroomBytes < MinimumHeadroomBytes)
            return new(false, "The minimum RAM headroom cannot be negative.");
        if (preferences.MinimumVramHeadroomBytes < MinimumHeadroomBytes)
            return new(false, "The minimum VRAM headroom cannot be negative.");
        if (preferences.MinimumRamHeadroomBytes > MaximumOptionalLimitBytes ||
            preferences.MinimumVramHeadroomBytes > MaximumOptionalLimitBytes)
            return new(false,
                $"Headroom is limited to {FormatBytes(MaximumOptionalLimitBytes)} per resource.");
        if (pool is { HasObservation: true })
        {
            if (preferences.MinimumRamHeadroomBytes > pool.TotalRamBytes)
                return new(false,
                    $"The minimum RAM headroom is {FormatBytes(preferences.MinimumRamHeadroomBytes)}; " +
                    $"the observed system memory is {FormatBytes(pool.TotalRamBytes!.Value)}.");
            var largestVram = pool.Gpus.Select(gpu => gpu.TotalMemoryBytes ?? 0).DefaultIfEmpty(0).Max();
            if (largestVram > 0 && preferences.MinimumVramHeadroomBytes > largestVram)
                return new(false,
                    $"The minimum VRAM headroom is {FormatBytes(preferences.MinimumVramHeadroomBytes)}; " +
                    $"the largest observed GPU memory is {FormatBytes(largestVram)}.");
        }
        var explanation = PoolBoundary + " " + EngineBoundary;
        if (preferences.Engine is null)
            explanation += " No inference engine is chosen yet.";
        if ((preferences.IncludedDeviceIds ?? []).Length == 0)
            explanation += " No GPU is allocated to this profile; system RAM may still be limited.";
        return new(true, explanation);
    }

    public static string DescribeSystemMemory(HomeModelInferenceDevicePool? pool)
    {
        if (pool is null)
            return "System memory is not observed.";
        if (pool.TotalRamBytes is not > 0)
            return pool.Limitation ?? "System memory is not observed.";
        return $"{FormatBytes(pool.TotalRamBytes.Value)} total · " +
            (pool.AvailableRamBytes is { } available ? FormatBytes(available) + " available" : "availability unknown");
    }

    public static string DescribePool(HomeModelInferenceDevicePool? pool)
    {
        if (pool is null)
            return "The eligible device pool is unavailable.";
        if (!pool.HasObservation)
            return pool.Limitation ?? "The eligible device pool was not observed.";
        var gpuCount = pool.Gpus.Count;
        var observedGpus = pool.Gpus.Count(gpu => gpu.TotalMemoryBytes is > 0);
        var text = $"{DescribeSystemMemory(pool)} · {observedGpus} observed GPU" +
            (observedGpus == 1 ? string.Empty : "s");
        if (gpuCount > observedGpus)
            text += $" · {gpuCount - observedGpus} GPU without observed memory";
        if (!string.IsNullOrWhiteSpace(pool.Limitation)) text += " · " + pool.Limitation;
        return text;
    }

    public static string FormatBytes(long bytes) =>
        (bytes / (double)GiB).ToString("0.#", CultureInfo.InvariantCulture) + " GiB";

    /// <summary>Projects the real observed devices plus any retained saved allocation. An included
    /// device that is no longer observed stays visible with its real state instead of disappearing.</summary>
    public static IReadOnlyList<HomeModelInferenceDeviceChoice> ProjectDevices(
        HomeModelInferenceDevicePool? pool, IReadOnlyList<string> includedDeviceIds)
    {
        var included = includedDeviceIds ?? [];
        var rows = new List<HomeModelInferenceDeviceChoice>();
        if (pool is not null)
        {
            foreach (var gpu in pool.Gpus)
            {
                var isIncluded = included.Contains(gpu.DeviceId, StringComparer.Ordinal);
                var capacity = gpu.TotalMemoryBytes is > 0
                    ? FormatBytes(gpu.TotalMemoryBytes.Value) + " total · " +
                        (gpu.AvailableMemoryBytes is { } available ? FormatBytes(available) + " available" : "availability unknown")
                    : "Memory not observed";
                rows.Add(new(gpu.DeviceId, gpu.Name + " · " + capacity, true, isIncluded,
                    isIncluded
                        ? "Allocated to this profile as a request; serving-device admission remains authoritative."
                        : "Not allocated to this profile. The physical device is unaffected."));
            }
        }
        foreach (var id in included.Where(id => pool is null || pool.Gpus.All(gpu =>
                     !string.Equals(gpu.DeviceId, id, StringComparison.Ordinal))))
        {
            rows.Add(new(id, id, false, true,
                "Saved allocation retained, but this device is not currently observed. It is not drawn " +
                "as usable capacity and the allocation is not effective."));
        }
        return rows;
    }

    public static string DeviceExplanation(IReadOnlyList<HomeModelInferenceDeviceChoice> rows) =>
        rows.Count == 0
            ? "No GPU is observed; no GPU allocation can be saved. System RAM may still be limited."
            : string.Join(" ", rows.Where(row => !row.Observed).Select(row => row.Explanation));
}

public interface IHomeModelInferenceSettingsRepository
{
    Task<HomeModelInferenceSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default);

    /// <summary>Saves only when <paramref name="expectedRevision"/> still matches the stored
    /// settings (zero for a first save). Null means it changed concurrently.</summary>
    Task<HomeModelInferenceSettingsRecord?> SaveAsync(HomeModelInferenceSettingsRecord settings,
        long expectedRevision, CancellationToken cancellationToken = default);

    Task<HomeModelInferenceDefaultsRecord?> GetDefaultsAsync(string stableKey,
        CancellationToken cancellationToken = default);

    /// <summary>Saves only when <paramref name="expectedRevision"/> still matches the stored
    /// defaults (zero for a first save). Null means it changed concurrently.</summary>
    Task<HomeModelInferenceDefaultsRecord?> SaveDefaultsAsync(HomeModelInferenceDefaultsRecord defaults,
        long expectedRevision, CancellationToken cancellationToken = default);
}

/// <summary>Durable per-profile inference settings and 9to1 global defaults through Home's
/// canonical record store. They are owned by the authenticated local profile (and the exact model
/// for overrides), contain no credential, and never stand in for a physical device reservation,
/// a loaded model or a measured benchmark.</summary>
public sealed class HomeModelInferenceSettingsRepository(IHomeCoreStateStore store)
    : IHomeModelInferenceSettingsRepository
{
    private const string SettingsRecordType = "home.model-inference-settings";
    private const string DefaultsRecordType = "home.model-inference-defaults";

    public static string ProfileKey(string profileId, string modelStableKey) =>
        $"{profileId.Length}:{profileId}{modelStableKey.Length}:{modelStableKey}";

    public static string DefaultsKey(string profileId) => $"{profileId.Length}:{profileId}";

    public async Task<HomeModelInferenceSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home inference-settings state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record =>
            record.RecordId == RecordId(SettingsRecordType, stableKey));
        return envelope is null ? null : DecodeSettings(envelope);
    }

    public async Task<HomeModelInferenceSettingsRecord?> SaveAsync(HomeModelInferenceSettingsRecord settings,
        long expectedRevision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!HomeModelInferenceSettingsEditor.Validate(settings.Preferences).Succeeded) return null;
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) || settings.Revision != expectedRevision + 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal))
            return null;
        var normalized = Normalize(settings);
        var envelope = new HomeCoreStateRecord(
            RecordId(SettingsRecordType, normalized.StableKey), SettingsRecordType, 1,
            HomeDataScope.DeviceLocal, HomeRecordAuthority.LocalCanonical, normalized.Revision,
            JsonSerializer.SerializeToElement(normalized));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? DecodeSettings(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    public async Task<HomeModelInferenceDefaultsRecord?> GetDefaultsAsync(string stableKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home inference-defaults state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record =>
            record.RecordId == RecordId(DefaultsRecordType, stableKey));
        return envelope is null ? null : DecodeDefaults(envelope);
    }

    public async Task<HomeModelInferenceDefaultsRecord?> SaveDefaultsAsync(
        HomeModelInferenceDefaultsRecord defaults, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        if (!HomeModelInferenceSettingsEditor.Validate(defaults.Preferences).Succeeded) return null;
        if (string.IsNullOrWhiteSpace(defaults.StableKey) || string.IsNullOrWhiteSpace(defaults.ProfileId) ||
            defaults.Revision != expectedRevision + 1 ||
            !string.Equals(defaults.StableKey, DefaultsKey(defaults.ProfileId), StringComparison.Ordinal))
            return null;
        var normalized = defaults with { Preferences = Normalize(defaults.Preferences) };
        var envelope = new HomeCoreStateRecord(
            RecordId(DefaultsRecordType, normalized.StableKey), DefaultsRecordType, 1,
            HomeDataScope.DeviceLocal, HomeRecordAuthority.LocalCanonical, normalized.Revision,
            JsonSerializer.SerializeToElement(normalized));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? DecodeDefaults(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    private static HomeModelInferencePreferences Normalize(HomeModelInferencePreferences preferences) =>
        preferences with
        {
            IncludedDeviceIds = (preferences.IncludedDeviceIds ?? [])
                .Select(id => id.Trim()).Where(id => id.Length > 0)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
        };

    private static HomeModelInferenceSettingsRecord Normalize(HomeModelInferenceSettingsRecord settings) =>
        settings with { Preferences = Normalize(settings.Preferences) };

    private static HomeModelInferenceSettingsRecord DecodeSettings(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != SettingsRecordType)
            throw new InvalidDataException("Unsupported Home inference-settings schema; state preserved.");
        var settings = envelope.Payload.Deserialize<HomeModelInferenceSettingsRecord>()
            ?? throw new InvalidDataException("Home inference-settings payload is invalid.");
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) ||
            envelope.RecordId != RecordId(SettingsRecordType, settings.StableKey) ||
            envelope.Revision != settings.Revision || settings.Revision < 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal) ||
            !HomeModelInferenceSettingsEditor.Validate(settings.Preferences).Succeeded)
            throw new InvalidDataException("Home inference-settings identity, revision or values are invalid.");
        return settings with { Preferences = Normalize(settings.Preferences) };
    }

    private static HomeModelInferenceDefaultsRecord DecodeDefaults(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != DefaultsRecordType)
            throw new InvalidDataException("Unsupported Home inference-defaults schema; state preserved.");
        var defaults = envelope.Payload.Deserialize<HomeModelInferenceDefaultsRecord>()
            ?? throw new InvalidDataException("Home inference-defaults payload is invalid.");
        if (string.IsNullOrWhiteSpace(defaults.StableKey) || string.IsNullOrWhiteSpace(defaults.ProfileId) ||
            envelope.RecordId != RecordId(DefaultsRecordType, defaults.StableKey) ||
            envelope.Revision != defaults.Revision || defaults.Revision < 1 ||
            !string.Equals(defaults.StableKey, DefaultsKey(defaults.ProfileId), StringComparison.Ordinal) ||
            !HomeModelInferenceSettingsEditor.Validate(defaults.Preferences).Succeeded)
            throw new InvalidDataException("Home inference-defaults identity, revision or values are invalid.");
        return defaults with { Preferences = Normalize(defaults.Preferences) };
    }

    private static string RecordId(string recordType, string stableKey) => recordType + ":" + stableKey;
}
