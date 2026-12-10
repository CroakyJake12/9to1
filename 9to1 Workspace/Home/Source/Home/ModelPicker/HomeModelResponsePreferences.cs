using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>The V7 s13.C.5 memory choice for one model profile. On uses the permitted shared
/// 9to1 memory, Separate uses an isolated profile-specific memory scope and Off reads and writes
/// no memory for this profile. A memory choice does not grant access to other accounts,
/// devices, assistants or data.</summary>
public enum HomeModelMemoryMode
{
    On,
    Separate,
    Off,
}

/// <summary>Durable response preferences for one model profile: the memory scope, the
/// personality settings and custom instructions. They are instructions and preferences; they do
/// not alter model weights, capabilities, permissions or another profile's data.</summary>
public sealed record HomeModelResponsePreferenceRecord(
    string StableKey,
    string ProfileId,
    string ModelStableKey,
    HomeModelMemoryMode Memory,
    string Personality,
    string CustomInstructions,
    long Revision);

public sealed record HomeModelResponsePreferenceValidation(
    bool Succeeded,
    string Code,
    string Explanation,
    string? Personality,
    string? CustomInstructions);

public static class HomeModelResponsePreferenceEditor
{
    public const int MaximumPersonalityLength = 4_000;
    public const int MaximumCustomInstructionsLength = 8_000;

    public static IReadOnlyList<HomeModelMemoryMode> MemoryChoices { get; } =
    [
        HomeModelMemoryMode.On,
        HomeModelMemoryMode.Separate,
        HomeModelMemoryMode.Off,
    ];

    public static string Label(HomeModelMemoryMode mode) => mode switch
    {
        HomeModelMemoryMode.On => "On",
        HomeModelMemoryMode.Separate => "Separate",
        HomeModelMemoryMode.Off => "Off",
        _ => mode.ToString(),
    };

    public static string Description(HomeModelMemoryMode mode) => mode switch
    {
        HomeModelMemoryMode.On =>
            "Use the permitted shared 9to1 memory with this profile.",
        HomeModelMemoryMode.Separate =>
            "Use an isolated memory scope for this profile only.",
        HomeModelMemoryMode.Off =>
            "Do not read or write memory for this profile.",
        _ => string.Empty,
    };

    public static HomeModelResponsePreferenceValidation Validate(HomeModelMemoryMode memory,
        string? personality, string? customInstructions)
    {
        if (!Enum.IsDefined(memory))
            return new(false, "MemoryChoiceRequired", "Choose On, Separate or Off for memory.", null, null);
        var personalityText = personality?.Trim() ?? string.Empty;
        var instructions = customInstructions?.Trim() ?? string.Empty;
        if (personalityText.Length > MaximumPersonalityLength)
            return new(false, "PersonalityTooLong",
                $"The personality settings are {personalityText.Length:N0} characters; the limit is {MaximumPersonalityLength:N0}.",
                personalityText, instructions);
        if (instructions.Length > MaximumCustomInstructionsLength)
            return new(false, "CustomInstructionsTooLong",
                $"The custom instructions are {instructions.Length:N0} characters; the limit is {MaximumCustomInstructionsLength:N0}.",
                personalityText, instructions);
        return new(true, "ResponsePreferencesValid",
            "Saved as profile instructions and preferences. Memory choices do not grant access to other " +
            "accounts, devices, assistants or data.", personalityText, instructions);
    }
}

public interface IHomeModelResponsePreferenceRepository
{
    Task<HomeModelResponsePreferenceRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default);

    Task<HomeModelResponsePreferenceRecord?> SaveAsync(HomeModelResponsePreferenceRecord record,
        long expectedRevision, CancellationToken cancellationToken = default);
}

/// <summary>Durable response preferences through Home's canonical record store, owned by the
/// authenticated local profile and the exact model identity with compare-and-swap revisions.</summary>
public sealed class HomeModelResponsePreferenceRepository(IHomeCoreStateStore store)
    : IHomeModelResponsePreferenceRepository
{
    private const string RecordType = "home.model-response-preferences";

    public static string ProfileKey(string profileId, string modelStableKey) =>
        $"{profileId.Length}:{profileId}{modelStableKey.Length}:{modelStableKey}";

    public async Task<HomeModelResponsePreferenceRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home response-preference state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record => record.RecordId == RecordId(stableKey));
        return envelope is null ? null : Decode(envelope);
    }

    public async Task<HomeModelResponsePreferenceRecord?> SaveAsync(
        HomeModelResponsePreferenceRecord record, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        var validation = HomeModelResponsePreferenceEditor.Validate(record.Memory,
            record.Personality, record.CustomInstructions);
        if (!validation.Succeeded) return null;
        if (string.IsNullOrWhiteSpace(record.StableKey) || string.IsNullOrWhiteSpace(record.ProfileId) ||
            string.IsNullOrWhiteSpace(record.ModelStableKey) || record.Revision != expectedRevision + 1 ||
            !string.Equals(record.StableKey,
                ProfileKey(record.ProfileId, record.ModelStableKey), StringComparison.Ordinal))
            return null;
        var normalized = record with
        {
            Personality = validation.Personality ?? string.Empty,
            CustomInstructions = validation.CustomInstructions ?? string.Empty,
        };
        var envelope = new HomeCoreStateRecord(RecordId(normalized.StableKey), RecordType, 1,
            HomeDataScope.DeviceLocal, HomeRecordAuthority.LocalCanonical, normalized.Revision,
            JsonSerializer.SerializeToElement(normalized));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? Decode(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    private static HomeModelResponsePreferenceRecord Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home response-preference schema; state preserved.");
        var record = envelope.Payload.Deserialize<HomeModelResponsePreferenceRecord>()
            ?? throw new InvalidDataException("Home response-preference payload is invalid.");
        var validation = HomeModelResponsePreferenceEditor.Validate(record.Memory,
            record.Personality, record.CustomInstructions);
        if (string.IsNullOrWhiteSpace(record.StableKey) || string.IsNullOrWhiteSpace(record.ProfileId) ||
            string.IsNullOrWhiteSpace(record.ModelStableKey) || envelope.RecordId != RecordId(record.StableKey) ||
            envelope.Revision != record.Revision || record.Revision < 1 || !validation.Succeeded ||
            !string.Equals(record.StableKey,
                ProfileKey(record.ProfileId, record.ModelStableKey), StringComparison.Ordinal))
            throw new InvalidDataException("Home response-preference identity, revision or settings are invalid.");
        return record with
        {
            Personality = validation.Personality ?? string.Empty,
            CustomInstructions = validation.CustomInstructions ?? string.Empty,
        };
    }

    private static string RecordId(string stableKey) => "home.model-response-preferences:" + stableKey;
}
