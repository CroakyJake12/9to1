using System.Globalization;
using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>The V7 s13.C.10 KV cache choices, in the authored order.</summary>
public enum HomeModelKvCacheMode
{
    Auto,
    On,
    Off,
}

/// <summary>The model/backend's actual reported support for one Advanced Inference setting. A null
/// or unstated value is not inferred from a control label.</summary>
public sealed record HomeModelAdvancedInferenceCapability(
    HomeModelSettingSupport KvCache = HomeModelSettingSupport.Unknown,
    HomeModelSettingSupport ExpertCache = HomeModelSettingSupport.Unknown,
    HomeModelSettingSupport SpeculativeDecoding = HomeModelSettingSupport.Unknown,
    HomeModelSettingSupport LoraAdapters = HomeModelSettingSupport.Unknown,
    HomeModelSettingSupport AloraLineage = HomeModelSettingSupport.Unknown,
    HomeModelSettingSupport ActivationSafeguards = HomeModelSettingSupport.Unknown);

/// <summary>One durable Advanced Inference Settings record for a model profile (V7 s13.C.10).
/// A saved cache size, engine-dependent Expert Cache, speculative request, adapter list and
/// Optimise Speeds request are profile-owned requests. None of them proves a loaded model, a
/// memory reservation, an active adapter or a measured benchmark.</summary>
public sealed record HomeModelAdvancedInferencePreferences(
    HomeModelKvCacheMode KvCacheMode,
    long? KvCacheLimitTokens,
    bool ExpertCacheEnabled,
    bool SpeculativeDecodingEnabled,
    bool LoraAdaptersEnabled,
    string[] LoraAdapters,
    bool OptimiseSpeeds)
{
    public static HomeModelAdvancedInferencePreferences Empty { get; } =
        new(HomeModelKvCacheMode.Auto, null, false, false, false, [], false);
}

public sealed record HomeModelAdvancedInferenceSettingsRecord(
    string StableKey,
    string ProfileId,
    string ModelStableKey,
    HomeModelInferenceEngine? Engine,
    HomeModelAdvancedInferencePreferences Preferences,
    long Revision);

public sealed record HomeModelAdvancedInferenceValidation(
    bool Succeeded,
    string Explanation);

/// <summary>One measured speed candidate. A candidate is only comparable to the baseline when it
/// was measured under the same workload key; no unmeasured value is invented.</summary>
public sealed record HomeModelSpeedCandidate(
    string CandidateId,
    string Configuration,
    string WorkloadKey,
    decimal? TokensPerSecond,
    bool Stable,
    bool QualityPreserved,
    bool WithinAuthorisedResources,
    DateTimeOffset? MeasuredAt);

/// <summary>The measured baseline that must be preserved for rollback.</summary>
public sealed record HomeModelSpeedBaseline(
    string BaselineId,
    string Configuration,
    string WorkloadKey,
    decimal TokensPerSecond,
    DateTimeOffset MeasuredAt);

public sealed record HomeModelSpeedSelection(
    string BaselineId,
    string? SelectedCandidateId,
    bool Applies,
    string Explanation);

/// <summary>The authored Advanced Inference Settings labels, availability rules, adapter
/// safeguards and measured speed selection. Support is only claimed from the model/backend report;
/// no choice changes weights, quantisation or the requested context.</summary>
public static class HomeModelAdvancedInferenceSettingsEditor
{
    public const long MaximumKvCacheTokens = 1_000_000;
    public const int MaximumAdapterCount = 64;
    public const int MaximumAdapterLength = 200;

    public const string KvCacheBoundary =
        "KV Cache Settings are a per-profile request for this model. A saved cache size is not a " +
        "memory reservation, does not reduce the model's requested context, and is not claimed as " +
        "active until the runtime admits it.";

    public const string ExpertCacheBoundary =
        "Expert Cache Settings are available only when Thunder is selected. They affect cache " +
        "behaviour, not model weights or quantisation, and actual admission remains with the " +
        "runtime owner.";

    public const string SpeculativeDecodingBoundary =
        "Speculative Decoding is a request. Enabling it does not change model weights or quality, " +
        "and its support is only claimed when the model/backend reports it.";

    public const string LoraBoundary =
        "LoRA adapters retain the existing adapter compatibility, ALORA lineage and activation " +
        "safeguards. Enabling adapters never bypasses compatibility or a safety check, and model " +
        "weights or quantisation are not silently changed.";

    public const string OptimiseSpeedsBoundary =
        "Optimise Speeds tries candidate configurations intended not to reduce model quality, " +
        "compares measured performance under comparable workloads, tests stability, and applies " +
        "only the fastest validated stable configuration within the authorised resource and " +
        "quality constraints. The baseline and rollback are preserved; model weights, " +
        "quantisation and the requested context are not changed, and unverified quality " +
        "equivalence is never presented as fact.";

    public const string NoSpeedEvidence =
        "No measured baseline or candidate outcome is recorded by this build. Optimise Speeds is " +
        "stored as a request only; the baseline and rollback are preserved and no configuration " +
        "is applied without measured stable and quality-preserving results.";

    public static IReadOnlyList<HomeModelKvCacheMode> KvCacheOrder { get; } =
    [
        HomeModelKvCacheMode.Auto,
        HomeModelKvCacheMode.On,
        HomeModelKvCacheMode.Off,
    ];

    public static string KvCacheLabel(HomeModelKvCacheMode mode) => mode switch
    {
        HomeModelKvCacheMode.Auto => "Auto",
        HomeModelKvCacheMode.On => "On",
        HomeModelKvCacheMode.Off => "Off",
        _ => mode.ToString(),
    };

    public static string[] NormalizeAdapters(IEnumerable<string?>? adapters) =>
        (adapters ?? [])
            .Select(adapter => adapter?.Trim() ?? string.Empty)
            .Where(adapter => adapter.Length > 0)
            .ToArray();

    public static HomeModelAdvancedInferenceValidation Validate(
        HomeModelAdvancedInferencePreferences preferences,
        HomeModelInferenceEngine? engine,
        HomeModelAdvancedInferenceCapability? capability = null,
        long? modelContextCapacity = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        capability ??= new();
        if (!Enum.IsDefined(preferences.KvCacheMode))
            return Fail("Choose Auto, On or Off for the KV cache.");
        if (preferences.KvCacheLimitTokens is <= 0)
            return Fail("A KV cache limit must be a positive token budget, or blank for no limit.");
        if (preferences.KvCacheLimitTokens is > MaximumKvCacheTokens)
            return Fail(
                $"The KV cache limit is {preferences.KvCacheLimitTokens.Value:N0} tokens; choose at " +
                $"most {MaximumKvCacheTokens:N0} tokens, or blank for no limit.");
        if (preferences.KvCacheMode == HomeModelKvCacheMode.Off &&
            preferences.KvCacheLimitTokens is not null)
            return Fail("When the KV cache is Off, no cache-token limit can be saved. Clear the limit " +
                "or choose Auto/On.");
        if (preferences.KvCacheLimitTokens is { } cacheLimit && modelContextCapacity is > 0 &&
            cacheLimit > modelContextCapacity)
            return Fail(
                $"The KV cache limit is {cacheLimit:N0} tokens; the model reports a " +
                $"{modelContextCapacity.Value:N0}-token context capacity.");
        if (preferences.ExpertCacheEnabled && engine != HomeModelInferenceEngine.Thunder)
        {
            var current = engine is { } selected
                ? HomeModelInferenceSettingsEditor.EngineLabel(selected)
                : "no inference engine";
            return Fail(
                $"Expert Cache Settings are available only when Thunder is selected; the current " +
                $"engine is {current}. Choose Thunder or turn Expert Cache off.");
        }
        if (preferences.ExpertCacheEnabled &&
            capability.ExpertCache == HomeModelSettingSupport.Unsupported)
            return Fail("The model reports that Expert Cache is not supported, so it cannot be enabled " +
                "as an effective setting.");
        if (preferences.SpeculativeDecodingEnabled &&
            capability.SpeculativeDecoding == HomeModelSettingSupport.Unsupported)
            return Fail("The model reports that Speculative Decoding is not supported, so it cannot be " +
                "enabled as an effective setting.");

        var adapters = preferences.LoraAdapters ?? [];
        if (adapters.Any(string.IsNullOrWhiteSpace))
            return Fail("An adapter entry is blank. Remove the blank entry or write an adapter identity.");
        var normalized = NormalizeAdapters(adapters);
        if (normalized.Length != adapters.Length)
            return Fail("An adapter entry is blank after trimming. Remove it or write an adapter identity.");
        if (normalized.Any(adapter => adapter.Length > MaximumAdapterLength))
        {
            var longest = normalized.Max(adapter => adapter.Length);
            return Fail(
                $"An adapter entry is {longest:N0} characters; the limit is " +
                $"{MaximumAdapterLength:N0} characters.");
        }
        if (normalized.Length > MaximumAdapterCount)
            return Fail(
                $"There are {normalized.Length:N0} adapters; at most {MaximumAdapterCount:N0} can be saved.");
        if (normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Length)
            return Fail("The same adapter appears twice. Keep one entry per adapter.");
        if (preferences.LoraAdaptersEnabled && normalized.Length == 0)
            return Fail("Add at least one adapter before enabling LoRA adapters.");
        if (preferences.LoraAdaptersEnabled &&
            capability.LoraAdapters == HomeModelSettingSupport.Unsupported)
            return Fail("The model reports that LoRA adapters are not supported, so an adapter cannot " +
                "be retained as compatible or activated.");
        if (preferences.LoraAdaptersEnabled &&
            capability.AloraLineage == HomeModelSettingSupport.Unsupported)
            return Fail("The model reports no compatible ALORA lineage for these adapters, so they " +
                "cannot be activated.");
        if (preferences.LoraAdaptersEnabled &&
            capability.ActivationSafeguards == HomeModelSettingSupport.Unsupported)
            return Fail("The activation safeguards are not verified, so adapters cannot be activated.");

        var explanation = KvCacheBoundary;
        explanation += preferences.KvCacheMode switch
        {
            HomeModelKvCacheMode.On => " KV cache is requested On for this profile.",
            HomeModelKvCacheMode.Off => " KV cache is requested Off for this profile; no cache-token " +
                "limit is stored.",
            _ => " KV cache uses the provider default for this profile.",
        };
        if (preferences.KvCacheLimitTokens is { } limit)
            explanation += $" The requested KV cache budget is {limit:N0} tokens; it is a cache " +
                "request, not a memory reservation, and it does not reduce the requested context.";
        if (preferences.ExpertCacheEnabled)
            explanation += " Expert Cache is requested because Thunder is selected. " + ExpertCacheBoundary;
        if (preferences.SpeculativeDecodingEnabled)
        {
            explanation += " " + SpeculativeDecodingBoundary +
                capability.SpeculativeDecoding switch
                {
                    HomeModelSettingSupport.Supported =>
                        " The model reports Speculative Decoding as supported.",
                    HomeModelSettingSupport.Unsupported =>
                        " The model reports Speculative Decoding as unsupported.",
                    _ => " Speculative Decoding support is not reported in this build; the request is " +
                        "stored but unverified.",
                };
        }
        if (normalized.Length > 0)
        {
            explanation += $" {normalized.Length:N0} adapter" + (normalized.Length == 1 ? string.Empty : "s") +
                " are retained for this profile. " + LoraBoundary;
            if (preferences.LoraAdaptersEnabled)
            {
                explanation += " Activation is requested; " +
                    capability.LoraAdapters switch
                    {
                        HomeModelSettingSupport.Supported => "adapter compatibility is reported as supported",
                        HomeModelSettingSupport.Unsupported => "adapter compatibility is not supported",
                        _ => "adapter compatibility is not reported in this build",
                    } + ", " + (capability.AloraLineage switch
                    {
                        HomeModelSettingSupport.Supported => "the ALORA lineage is reported as retained",
                        HomeModelSettingSupport.Unsupported => "the ALORA lineage is not supported",
                        _ => "the ALORA lineage is not reported in this build",
                    }) + ", and " + (capability.ActivationSafeguards switch
                    {
                        HomeModelSettingSupport.Supported => "the activation safeguards are reported as verified",
                        HomeModelSettingSupport.Unsupported => "the activation safeguards are not verified",
                        _ => "the activation safeguards are not reported in this build",
                    }) + ".";
            }
        }
        explanation += " " + OptimiseSpeedsBoundary;
        if (preferences.OptimiseSpeeds)
            explanation += " " + NoSpeedEvidence;
        return new(true, explanation);
    }

    /// <summary>Selects the fastest measured candidate that is stable, quality-preserving and within
    /// authorised resources under the baseline's comparable workload. The baseline is never changed;
    /// the runtime owner performs any application and rollback.</summary>
    public static HomeModelSpeedSelection SelectFastestStable(
        HomeModelSpeedBaseline? baseline, IReadOnlyList<HomeModelSpeedCandidate>? candidates)
    {
        candidates ??= [];
        if (baseline is null || baseline.TokensPerSecond <= 0)
            return new(baseline?.BaselineId ?? string.Empty, null, false,
                "No measured baseline is recorded. Optimise Speeds cannot apply a configuration or " +
                "claim a speed improvement; no baseline exists to preserve or roll back to.");
        var comparable = candidates.Where(candidate =>
            string.Equals(candidate.WorkloadKey, baseline.WorkloadKey, StringComparison.Ordinal)).ToArray();
        var measured = comparable.Count(candidate => candidate.TokensPerSecond is > 0);
        var unstable = comparable.Count(candidate => candidate.TokensPerSecond is > 0 && !candidate.Stable);
        var quality = comparable.Count(candidate => candidate.TokensPerSecond is > 0 && candidate.Stable &&
            !candidate.QualityPreserved);
        var resources = comparable.Count(candidate => candidate.TokensPerSecond is > 0 && candidate.Stable &&
            candidate.QualityPreserved && !candidate.WithinAuthorisedResources);
        var slower = comparable.Count(candidate => candidate.TokensPerSecond is { } speed &&
            speed <= baseline.TokensPerSecond);
        var eligible = comparable
            .Where(candidate => candidate.TokensPerSecond is > 0 &&
                candidate.TokensPerSecond > baseline.TokensPerSecond &&
                candidate.Stable && candidate.QualityPreserved &&
                candidate.WithinAuthorisedResources &&
                !string.IsNullOrWhiteSpace(candidate.CandidateId) &&
                !string.Equals(candidate.CandidateId, baseline.BaselineId, StringComparison.Ordinal))
            .OrderByDescending(candidate => candidate.TokensPerSecond)
            .ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal)
            .ToArray();
        if (eligible.Length == 0)
        {
            var report = comparable.Length == 0
                ? "No candidate was measured under the baseline's workload key."
                : $"{comparable.Length:N0} comparable candidate" +
                    (comparable.Length == 1 ? " was" : "s were") + " measured; " +
                    $"{measured:N0} had a measured speed, {unstable:N0} were not stable, " +
                    $"{quality:N0} did not preserve quality, {resources:N0} were outside the " +
                    $"authorised resources and {slower:N0} were not faster than the baseline.";
            return new(baseline.BaselineId, null, false,
                report + " The measured baseline of " +
                $"{baseline.TokensPerSecond.ToString("0.##", CultureInfo.InvariantCulture)} tokens/s " +
                $"under workload {baseline.WorkloadKey} remains in place; no configuration is applied.");
        }
        var fastest = eligible[0];
        return new(baseline.BaselineId, fastest.CandidateId, true,
            $"Candidate {fastest.CandidateId} ({fastest.Configuration}) measured " +
            $"{fastest.TokensPerSecond!.Value.ToString("0.##", CultureInfo.InvariantCulture)} tokens/s " +
            $"against the baseline {baseline.BaselineId} at " +
            $"{baseline.TokensPerSecond.ToString("0.##", CultureInfo.InvariantCulture)} tokens/s " +
            $"under the comparable workload {baseline.WorkloadKey}. It was measured stable, " +
            "quality-preserving and within the authorised resources. The runtime owner applies it; " +
            "the baseline remains available for rollback, and no model weights, quantisation or " +
            "requested context are changed.");
    }

    private static HomeModelAdvancedInferenceValidation Fail(string explanation) =>
        new(false, KvCacheBoundary + " " + ExpertCacheBoundary + " " + SpeculativeDecodingBoundary + " " +
            LoraBoundary + " " + OptimiseSpeedsBoundary + " " + explanation);
}

public interface IHomeModelAdvancedInferenceSettingsRepository
{
    Task<HomeModelAdvancedInferenceSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default);

    /// <summary>Saves only when <paramref name="expectedRevision"/> still matches the stored
    /// settings (zero for a first save). Null means it changed concurrently.</summary>
    Task<HomeModelAdvancedInferenceSettingsRecord?> SaveAsync(
        HomeModelAdvancedInferenceSettingsRecord settings, long expectedRevision,
        CancellationToken cancellationToken = default);
}

/// <summary>Durable Advanced Inference Settings through Home's canonical record store. They are
/// owned by the authenticated local profile and the exact model, contain no credential, and never
/// stand in for a loaded model, a memory reservation, an active adapter or a measured benchmark.</summary>
public sealed class HomeModelAdvancedInferenceSettingsRepository(IHomeCoreStateStore store)
    : IHomeModelAdvancedInferenceSettingsRepository
{
    private const string RecordType = "home.model-advanced-inference-settings";

    public static string ProfileKey(string profileId, string modelStableKey) =>
        $"{profileId.Length}:{profileId}{modelStableKey.Length}:{modelStableKey}";

    public async Task<HomeModelAdvancedInferenceSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ??
                "Home advanced-inference state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record =>
            record.RecordId == RecordId(stableKey));
        return envelope is null ? null : Decode(envelope);
    }

    public async Task<HomeModelAdvancedInferenceSettingsRecord?> SaveAsync(
        HomeModelAdvancedInferenceSettingsRecord settings, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!HomeModelAdvancedInferenceSettingsEditor.Validate(
                settings.Preferences, settings.Engine).Succeeded) return null;
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) ||
            settings.Revision != expectedRevision + 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal))
            return null;
        var normalized = Normalize(settings);
        var envelope = new HomeCoreStateRecord(
            RecordId(normalized.StableKey), RecordType, 1, HomeDataScope.DeviceLocal,
            HomeRecordAuthority.LocalCanonical, normalized.Revision,
            JsonSerializer.SerializeToElement(normalized));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? Decode(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    private static HomeModelAdvancedInferenceSettingsRecord Normalize(
        HomeModelAdvancedInferenceSettingsRecord settings) =>
        settings with
        {
            Preferences = settings.Preferences with
            {
                LoraAdapters = HomeModelAdvancedInferenceSettingsEditor.NormalizeAdapters(
                    settings.Preferences.LoraAdapters),
            },
        };

    private static HomeModelAdvancedInferenceSettingsRecord Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home advanced-inference schema; state preserved.");
        var settings = envelope.Payload.Deserialize<HomeModelAdvancedInferenceSettingsRecord>()
            ?? throw new InvalidDataException("Home advanced-inference payload is invalid.");
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) ||
            envelope.RecordId != RecordId(settings.StableKey) ||
            envelope.Revision != settings.Revision || settings.Revision < 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal) ||
            !HomeModelAdvancedInferenceSettingsEditor.Validate(
                settings.Preferences, settings.Engine).Succeeded)
            throw new InvalidDataException(
                "Home advanced-inference identity, revision or values are invalid.");
        return Normalize(settings);
    }

    private static string RecordId(string stableKey) => RecordType + ":" + stableKey;
}
