using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Services;

[Flags]
internal enum HomeSidebarPlacement { None = 0, Dashboard = 1, Models = 2, Assistants = 4, Devices = 8, Files = 16, Specialists = 32 }

internal sealed record HomeSidebarPreference(long Revision, HomeSidebarPlacement Placements)
{
    [JsonRequired] public int SchemaVersion { get; init; } = 1;
    internal const HomeSidebarPlacement All = HomeSidebarPlacement.Dashboard | HomeSidebarPlacement.Models |
        HomeSidebarPlacement.Assistants | HomeSidebarPlacement.Devices | HomeSidebarPlacement.Files | HomeSidebarPlacement.Specialists;
    internal static HomeSidebarPreference Default { get; } = new(0, HomeSidebarPlacement.Dashboard |
        HomeSidebarPlacement.Models | HomeSidebarPlacement.Assistants | HomeSidebarPlacement.Devices);

    internal HomeSidebarPreference Validate()
    {
        if (SchemaVersion != 1 || Revision < 0 || (Placements & ~All) != 0)
            throw new InvalidDataException("The saved Home navigation is invalid. Its saved data was preserved.");
        return this;
    }
}

/// <summary>Guarded Home sidebar placements, independent of Explore appearance and Dashboard widgets.</summary>
internal sealed class HomeSidebarPreferences
{
    internal sealed record Snapshot(HomeSidebarPreference Preference, string? Serialized);
    internal sealed record SaveResult(bool Saved, Snapshot Current);

    private static readonly JsonSerializerOptions Json = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private static readonly IReadOnlyDictionary<string, string?> NoAdditionalGuards = new Dictionary<string, string?>();
    private readonly IVersionedSettingsStore _settings;
    private readonly Func<CancellationToken, Task> _admit;
    private readonly string _key;

    internal HomeSidebarPreferences(IVersionedSettingsStore settings, string profileId,
        Func<CancellationToken, Task> admit)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _admit = admit ?? throw new ArgumentNullException(nameof(admit));
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        _key = "haven.home.sidebar.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileId)));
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

    internal async Task<SaveResult> SaveAsync(Snapshot expected, HomeSidebarPreference candidate,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var store = _settings as IVersionedSettingsGuardedCompareExchange
            ?? throw new NotSupportedException("Saving Home navigation requires the guarded settings store.");
        var next = (candidate with { Revision = checked(expected.Preference.Revision + 1) }).Validate();
        var replacement = JsonSerializer.Serialize(next, Json);
        var result = await store.CompareExchangeGuardedAsync(_key, expected.Serialized, replacement,
            NoAdditionalGuards, new Admission(_admit), token).ConfigureAwait(false);
        if (result.AdmissionRejected)
            throw new UnauthorizedAccessException(
                "The authenticated profile changed before the Home sidebar preferences could be saved.");
        return result.Exchanged ? new(true, new(next, replacement)) : new(false, Read(result.CurrentJson));
    }

    private static Snapshot Read(string? raw)
    {
        if (raw is null) return new(HomeSidebarPreference.Default, null);
        try
        {
            var preference = JsonSerializer.Deserialize<HomeSidebarPreference>(raw, Json)
                ?? throw new InvalidDataException(
                    "The saved Home sidebar preferences is empty. Its saved data was preserved.");
            return new(preference.Validate(), raw);
        }
        catch (JsonException cause)
        {
            throw new InvalidDataException(
                "The saved Home sidebar preferences could not be read. Its saved data was preserved.", cause);
        }
    }

    private sealed class Admission(Func<CancellationToken, Task> admit) : ISettingsCommitAdmission
    {
        public async ValueTask<bool> CheckAsync(SettingsCommitContext context,
            CancellationToken cancellationToken)
        {
            try { await admit(cancellationToken).ConfigureAwait(false); return true; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
