using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Home;

namespace Haven.Desktop.Services;

internal sealed record SpacesSelectorPreference(long Revision, SpacesSelectorPresentation Presentation)
{
    [JsonRequired] public int SchemaVersion { get; init; } = 1;

    internal static SpacesSelectorPreference Default { get; } = new(0, SpacesSelectorPresentation.Sidebar);

    internal SpacesSelectorPreference Validate()
    {
        if (SchemaVersion != 1 || Revision < 0 || !Enum.IsDefined(Presentation))
            throw new InvalidDataException(
                "The saved Space selector presentation has an unsupported version or value. Its saved data was preserved.");
        return this;
    }
}

/// <summary>One guarded, profile-scoped V7 Space selector presentation preference. The saved value
/// decides which exclusive selector the Spaces surface renders; it never changes a Space, conversation
/// or permission.</summary>
public sealed class SpacesSelectorPreferences
{
    internal sealed record Snapshot(SpacesSelectorPreference Preference, string? Serialized);
    internal sealed record SaveResult(bool Saved, Snapshot Current);

    private static readonly JsonSerializerOptions Json = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private static readonly IReadOnlyDictionary<string, string?> NoAdditionalGuards = new Dictionary<string, string?>();
    private readonly IVersionedSettingsStore _settings;
    private readonly Func<CancellationToken, Task> _admit;
    private readonly string _key;
    // Notifications belong to the same settings store. They carry no value or permission.
    // Every open consumer reads again through its original profile admission.
    private sealed class Signals
    {
        public event Action<SpacesSelectorPreferences>? Changed;
        public void Publish(SpacesSelectorPreferences owner) => Changed?.Invoke(owner);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IVersionedSettingsStore, Signals> Sources = new();
    private readonly Signals _signals;
    internal event Action<SpacesSelectorPreferences> Changed
    {
        add => _signals.Changed += value;
        remove => _signals.Changed -= value;
    }
    internal bool IsSameProfile(SpacesSelectorPreferences source) =>
        !ReferenceEquals(source, this) && ReferenceEquals(_settings, source._settings) && source._key == _key;


    internal SpacesSelectorPreferences(IVersionedSettingsStore settings, string profileId,
        Func<CancellationToken, Task> admit)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _admit = admit ?? throw new ArgumentNullException(nameof(admit));
        _signals = Sources.GetValue(_settings, _ => new Signals());
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        _key = "haven.spaces.selector.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileId)));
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

    internal async Task<SaveResult> SaveAsync(Snapshot expected, SpacesSelectorPreference candidate,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var store = _settings as IVersionedSettingsGuardedCompareExchange
            ?? throw new NotSupportedException("Saving the Space selector requires the guarded settings store.");
        var next = (candidate with { Revision = checked(expected.Preference.Revision + 1) }).Validate();
        var replacement = JsonSerializer.Serialize(next, Json);
        var result = await store.CompareExchangeGuardedAsync(_key, expected.Serialized, replacement,
            NoAdditionalGuards, new Admission(_admit), token).ConfigureAwait(false);
        if (result.AdmissionRejected)
            throw new UnauthorizedAccessException(
                "The authenticated profile changed before the Space selector preference could be saved.");
        if (!result.Exchanged) return new(false, Read(result.CurrentJson));
        _signals.Publish(this);
        return new(true, new(next, replacement));
    }

    private static Snapshot Read(string? raw)
    {
        if (raw is null) return new(SpacesSelectorPreference.Default, null);
        try
        {
            var preference = JsonSerializer.Deserialize<SpacesSelectorPreference>(raw, Json)
                ?? throw new InvalidDataException(
                    "The saved Space selector preference is empty. Its saved data was preserved.");
            return new(preference.Validate(), raw);
        }
        catch (JsonException cause)
        {
            throw new InvalidDataException(
                "The saved Space selector preference could not be read. Its saved data was preserved.", cause);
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
