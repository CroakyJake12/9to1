using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Services;

internal sealed record SavedModelOutcome(long Revision, ModelOutcome Outcome)
{
    [JsonRequired] public int SchemaVersion { get; init; } = 1;
    internal static SavedModelOutcome Empty { get; } = new(0, ModelOutcomeScale.Initial);
    internal SavedModelOutcome Validate()
    {
        if (SchemaVersion != 1 || Revision < 0 || !Enum.IsDefined(Outcome))
            throw new InvalidDataException("The saved effort preference is unavailable. Its stored value was preserved.");
        return this;
    }
}

/// <summary>Personal default. An override for an open tab or linked conversation is separate.</summary>
internal sealed class HomeModelOutcomePreferences
{
    internal sealed record Snapshot(SavedModelOutcome Value, string? Serialized);
    internal sealed record SaveResult(bool Saved, Snapshot Current);
    private static readonly JsonSerializerOptions Json = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private static readonly IReadOnlyDictionary<string, string?> NoAdditionalGuards = new Dictionary<string, string?>();
    private readonly IVersionedSettingsStore _settings;
    private readonly Func<CancellationToken, Task> _admit;
    private readonly string _key;

    internal HomeModelOutcomePreferences(IVersionedSettingsStore settings, string profileId, Func<CancellationToken, Task> admit)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _admit = admit ?? throw new ArgumentNullException(nameof(admit));
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        _key = "haven.models.outcome.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileId)));
    }

    internal bool CanEdit => _settings is IVersionedSettingsGuardedCompareExchange;

    internal async Task<Snapshot> ReadAsync(CancellationToken token)
    {
        await _admit(token).ConfigureAwait(false);
        var exported = await _settings.ExportAsync(token).ConfigureAwait(false);
        await _admit(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Read(exported.Settings.GetValueOrDefault(_key));
    }

    internal async Task<SaveResult> SaveAsync(Snapshot expected, SavedModelOutcome candidate, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var store = _settings as IVersionedSettingsGuardedCompareExchange
            ?? throw new NotSupportedException("Saving the default effort requires the original guarded settings store.");
        var next = (candidate with { Revision = checked(expected.Value.Revision + 1) }).Validate();
        var replacement = JsonSerializer.Serialize(next, Json);
        var result = await store.CompareExchangeGuardedAsync(_key, expected.Serialized, replacement,
            NoAdditionalGuards, new Admission(_admit), token).ConfigureAwait(false);
        if (result.AdmissionRejected)
            throw new UnauthorizedAccessException("The profile changed before the default effort could be saved.");
        return result.Exchanged ? new(true, new(next, replacement)) : new(false, Read(result.CurrentJson));
    }

    private static Snapshot Read(string? raw)
    {
        if (raw is null) return new(SavedModelOutcome.Empty, null);
        try
        {
            var value = JsonSerializer.Deserialize<SavedModelOutcome>(raw, Json)
                ?? throw new InvalidDataException("The saved effort preference is empty. Its stored data was preserved.");
            return new(value.Validate(), raw);
        }
        catch (JsonException error)
        { throw new InvalidDataException("The saved effort preference could not be read. Its stored data was preserved.", error); }
    }

    private sealed class Admission(Func<CancellationToken, Task> admit) : ISettingsCommitAdmission
    {
        public async ValueTask<bool> CheckAsync(SettingsCommitContext context, CancellationToken token)
        {
            try { await admit(token).ConfigureAwait(false); return true; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
