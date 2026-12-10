using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>The V7 s13.C.9 System Prompt choices, in the authored order.</summary>
public enum HomeModelSystemPromptMode
{
    AppDefault,
    Override,
}

/// <summary>The actual reported support for one advanced-response setting.</summary>
public enum HomeModelSettingSupport
{
    Unknown,
    Supported,
    Unsupported,
}

/// <summary>The model/backend's actual reported support. A null or unstated value is not
/// inferred from a control label.</summary>
public sealed record HomeModelResponseSettingsCapability(
    HomeModelSettingSupport SeparatesOutputAndThinking = HomeModelSettingSupport.Unknown,
    HomeModelSettingSupport SupportsRepeatReasoning = HomeModelSettingSupport.Unknown);

/// <summary>One durable Advanced Response Settings record for a model profile (V7 s13.C.9).
/// Output Limit bounds generated output per call or response, not thinking or agent work.
/// The System Prompt override affects the configurable app prompt, not mandatory permission,
/// security or provider boundaries. Nothing here is claimed as effective when the model or
/// provider does not support it.</summary>
public sealed record HomeModelResponseSettingsRecord(
    string StableKey,
    string ProfileId,
    string ModelStableKey,
    long? OutputLimitTokens,
    decimal? Temperature,
    bool RepeatReasoning,
    decimal? RepetitionPenalty,
    HomeModelSystemPromptMode SystemPromptMode,
    string SystemPromptOverride,
    long Revision);

public sealed record HomeModelResponseSettingsValidation(
    bool Succeeded,
    string Explanation);

/// <summary>Authored Advanced Response Settings labels, support disclosure and validation.
/// Unsupported values are refused rather than silently mapped to a supported one.</summary>
public static class HomeModelResponseSettingsEditor
{
    public const int MaximumOutputLimitTokens = 1_000_000;
    public const decimal MaximumTemperature = 2m;
    public const decimal MaximumRepetitionPenalty = 2m;
    public const int MaximumSystemPromptOverrideLength = 8_000;

    public const string OutputBoundary =
        "Output Limit bounds generated output per call or response. It does not bound thinking " +
        "or agent work tokens; a provider that cannot separate them is disclosed rather than " +
        "presented as an output-only limit.";

    public const string SystemPromptBoundary =
        "A System Prompt override affects the configurable app prompt only. It does not change " +
        "mandatory permission, security, provider or account boundaries.";

    public static IReadOnlyList<HomeModelSystemPromptMode> SystemPromptOrder { get; } =
    [
        HomeModelSystemPromptMode.AppDefault,
        HomeModelSystemPromptMode.Override,
    ];

    public static string SystemPromptLabel(HomeModelSystemPromptMode mode) => mode switch
    {
        HomeModelSystemPromptMode.AppDefault => "App Default",
        HomeModelSystemPromptMode.Override => "Override",
        _ => mode.ToString(),
    };

    public static HomeModelResponseSettingsValidation Validate(HomeModelResponseSettingsRecord settings,
        HomeModelResponseSettingsCapability? capability = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        capability ??= new();
        var prompt = settings.SystemPromptOverride?.Trim() ?? string.Empty;
        if (!Enum.IsDefined(settings.SystemPromptMode))
            return new(false, "Choose App Default or Override for the system prompt.");
        if (settings.OutputLimitTokens is <= 0 or > MaximumOutputLimitTokens)
            return new(false,
                $"The output limit is {settings.OutputLimitTokens:N0} tokens; choose 1–" +
                $"{MaximumOutputLimitTokens:N0}, or blank for no limit.");
        if (settings.Temperature is < 0m or > MaximumTemperature)
            return new(false,
                $"Temperature is {settings.Temperature}; choose 0–{MaximumTemperature:0.##}.");
        if (settings.RepetitionPenalty is < 0m or > MaximumRepetitionPenalty)
            return new(false,
                $"Repetition penalty is {settings.RepetitionPenalty}; choose 0–" +
                $"{MaximumRepetitionPenalty:0.##}.");
        if (prompt.Length > MaximumSystemPromptOverrideLength)
            return new(false,
                $"The system prompt override is {prompt.Length:N0} characters; the limit is " +
                $"{MaximumSystemPromptOverrideLength:N0}.");
        if (settings.SystemPromptMode == HomeModelSystemPromptMode.Override && prompt.Length == 0)
            return new(false, "Write the override prompt, or choose App Default.");
        if (settings.RepeatReasoning &&
            capability.SupportsRepeatReasoning == HomeModelSettingSupport.Unsupported)
            return new(false,
                "The model reports that Repeat Reasoning is not supported, so it cannot be enabled " +
                "as an effective setting.");
        var explanation = OutputBoundary + " " + SystemPromptBoundary;
        if (settings.OutputLimitTokens is not null &&
            capability.SeparatesOutputAndThinking == HomeModelSettingSupport.Unsupported)
            explanation += " This provider cannot separate output from thinking or agent work " +
                "tokens, so the stored limit is shared and is not presented as output-only.";
        if (settings.OutputLimitTokens is not null &&
            capability.SeparatesOutputAndThinking == HomeModelSettingSupport.Unknown)
            explanation += " The provider's output/thinking separation is not reported in this " +
                "build, so the separation is unverified.";
        if (settings.RepeatReasoning &&
            capability.SupportsRepeatReasoning == HomeModelSettingSupport.Unknown)
            explanation += " Repeat Reasoning support is not reported in this build; the request is " +
                "stored but its support is unverified.";
        if (settings.RepeatReasoning &&
            capability.SupportsRepeatReasoning == HomeModelSettingSupport.Supported)
            explanation += " Repeat Reasoning is reported as supported.";
        return new(true, explanation);
    }

    public static string DescribeCapability(HomeModelResponseSettingsCapability capability,
        HomeModelSystemPromptMode mode, bool outputLimitSet, bool repeatReasoning)
    {
        var text = OutputBoundary;
        if (outputLimitSet)
            text += capability.SeparatesOutputAndThinking switch
            {
                HomeModelSettingSupport.Supported =>
                    " The provider reports that output and thinking/agent tokens are separate.",
                HomeModelSettingSupport.Unsupported =>
                    " This provider cannot separate output and thinking/agent tokens; the limit is shared.",
                _ => " The provider's output/thinking separation is unreported in this build.",
            };
        text += repeatReasoning
            ? capability.SupportsRepeatReasoning switch
            {
                HomeModelSettingSupport.Supported => " Repeat Reasoning is reported as supported.",
                HomeModelSettingSupport.Unsupported => " Repeat Reasoning is not supported.",
                _ => " Repeat Reasoning support is unreported in this build.",
            }
            : string.Empty;
        text += " " + SystemPromptLabel(mode) + " is a request for the configurable app prompt.";
        return text;
    }
}

public interface IHomeModelResponseSettingsRepository
{
    Task<HomeModelResponseSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default);

    /// <summary>Saves only when <paramref name="expectedRevision"/> still matches the stored
    /// settings (zero for a first save). Null means it changed concurrently.</summary>
    Task<HomeModelResponseSettingsRecord?> SaveAsync(HomeModelResponseSettingsRecord settings,
        long expectedRevision, CancellationToken cancellationToken = default);
}

/// <summary>Durable Advanced Response Settings through Home's canonical record store. They are
/// owned by the authenticated local profile and the exact model, contain no credential, and never
/// stand in for a provider-native level or a permission grant.</summary>
public sealed class HomeModelResponseSettingsRepository(IHomeCoreStateStore store)
    : IHomeModelResponseSettingsRepository
{
    private const string RecordType = "home.model-response-settings";

    public static string ProfileKey(string profileId, string modelStableKey) =>
        $"{profileId.Length}:{profileId}{modelStableKey.Length}:{modelStableKey}";

    public async Task<HomeModelResponseSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ??
                "Home advanced-response state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record => record.RecordId == RecordId(stableKey));
        return envelope is null ? null : Decode(envelope);
    }

    public async Task<HomeModelResponseSettingsRecord?> SaveAsync(
        HomeModelResponseSettingsRecord settings, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!HomeModelResponseSettingsEditor.Validate(settings).Succeeded) return null;
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) || settings.Revision != expectedRevision + 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal))
            return null;
        var normalized = settings with { SystemPromptOverride = settings.SystemPromptOverride?.Trim() ?? string.Empty };
        var envelope = new HomeCoreStateRecord(RecordId(normalized.StableKey), RecordType, 1,
            HomeDataScope.DeviceLocal, HomeRecordAuthority.LocalCanonical, normalized.Revision,
            JsonSerializer.SerializeToElement(normalized));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? Decode(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    private static HomeModelResponseSettingsRecord Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home advanced-response schema; state preserved.");
        var settings = envelope.Payload.Deserialize<HomeModelResponseSettingsRecord>()
            ?? throw new InvalidDataException("Home advanced-response payload is invalid.");
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) ||
            envelope.RecordId != RecordId(settings.StableKey) ||
            envelope.Revision != settings.Revision || settings.Revision < 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal) ||
            !HomeModelResponseSettingsEditor.Validate(settings).Succeeded)
            throw new InvalidDataException("Home advanced-response identity, revision or values are invalid.");
        return settings with { SystemPromptOverride = settings.SystemPromptOverride?.Trim() ?? string.Empty };
    }

    private static string RecordId(string stableKey) => RecordType + ":" + stableKey;
}
