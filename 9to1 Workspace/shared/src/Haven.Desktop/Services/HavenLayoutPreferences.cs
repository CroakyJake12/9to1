using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Threading;
using Haven.Application;

namespace Haven.Desktop.Services;

/// <summary>One profile-scoped record per independent layout. A draft keeps
/// the exact source JSON, so another window can never lose a later edit.</summary>
internal sealed class HavenLayoutPreferences<T> where T : class
{
    internal sealed record Snapshot(T Value, string? Serialized);
    internal sealed record SaveResult(bool Saved, Snapshot Current, string? Message = null);

    private readonly IVersionedSettingsStore _settings;
    private readonly Func<CancellationToken, Task<bool>> _admit;
    private readonly Func<CancellationToken, Task<bool>> _prepareWrite;
    private readonly Func<T, bool> _valid;
    private readonly string _key;
    private readonly T _default;
    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 12
    };
    private static readonly IReadOnlyDictionary<string, string?> NoGuards = new Dictionary<string, string?>();

    internal event Action<Snapshot>? Committed;
    internal Snapshot? Current { get; private set; }

    internal HavenLayoutPreferences(IVersionedSettingsStore settings, string profileId, string name,
        Func<CancellationToken, Task<bool>> admit, Func<CancellationToken, Task<bool>> prepareWrite,
        T defaults, Func<T, bool> valid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        _settings = settings;
        _admit = admit;
        _prepareWrite = prepareWrite;
        _default = defaults;
        _valid = valid;
        if (!_valid(_default)) throw new ArgumentException("The default layout is invalid.", nameof(defaults));
        _key = $"haven.{name}.layout.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileId)));
    }

    private Snapshot Decode(string? raw)
    {
        if (raw is null) return new(_default, null);
        try
        {
            if (raw.Length <= 262144 && JsonSerializer.Deserialize<T>(raw, Json) is { } value && _valid(value))
                return new(value, raw);
        }
        catch (JsonException error) { throw new InvalidDataException("The saved layout could not be read.", error); }
        throw new InvalidDataException("The layout was saved by a different version. Its settings have been kept.");
    }

    internal async Task<Snapshot> ReadAsync(CancellationToken token)
    {
        await DemandAsync(token).ConfigureAwait(false);
        var snapshot = await _settings.ExportAsync(token).ConfigureAwait(false);
        await DemandAsync(token).ConfigureAwait(false);
        return Decode(snapshot.Settings.GetValueOrDefault(_key));
    }

    internal async Task<Snapshot?> RestoreAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var previous = Current;
        Snapshot saved;
        try { saved = await ReadAsync(token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A missing or unreadable record must not prevent opening Haven or
            // cause a later save to silently overwrite the unreadable contents.
            return null;
        }
        // Ignore a late read if an edit or another restore completed in
        // this owner while the settings store was busy.
        if (!ReferenceEquals(previous, Current)) return Current;
        Current = saved;
        Committed?.Invoke(saved);
        return saved;
    }

    private async Task DemandAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!await _admit(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("Reopen the layout with the current profile.");
    }

    internal async Task<SaveResult> SaveAsync(Snapshot before, T value, CancellationToken token)
    {
        await DemandAsync(token).ConfigureAwait(false);
        if (_settings is not IVersionedSettingsGuardedCompareExchange store)
            return new(false, before, "This profile can’t save layouts.");
        if (!_valid(value)) return new(false, before, "Review the items and try again.");
        var replacement = JsonSerializer.Serialize(value, Json);
        if (replacement.Length > 262144) return new(false, before, "Use shorter names or links and try again.");
        // Provision only through the store owner, before acquiring the settings
        // lease. The commit guard never reenters the settings store.
        if (before.Serialized is null && !await _prepareWrite(token).ConfigureAwait(false))
            return new(false, before, "Review local storage in Settings → Permissions before saving.");
        var receipt = await store.CompareExchangeGuardedAsync(_key, before.Serialized, replacement,
            NoGuards, new Admission(_admit), token).ConfigureAwait(false);
        await DemandAsync(token).ConfigureAwait(false);
        if (receipt.AdmissionRejected) return new(false, before, "The active profile changed. Reopen the editor.");
        if (!receipt.Exchanged) return new(false, Decode(receipt.CurrentJson), "The layout changed in another window. Reload it before saving.");
        var saved = new Snapshot(value, replacement);
        await Dispatcher.UIThread.InvokeAsync(() => { Current = saved; Committed?.Invoke(saved); });
        return new(true, saved);
    }

    private sealed class Admission(Func<CancellationToken, Task<bool>> current) : ISettingsCommitAdmission
    {
        public async ValueTask<bool> CheckAsync(SettingsCommitContext context, CancellationToken token)
        {
            try { return await current(token).ConfigureAwait(false); }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
