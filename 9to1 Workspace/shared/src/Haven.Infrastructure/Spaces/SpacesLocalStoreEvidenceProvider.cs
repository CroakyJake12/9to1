using Haven.Application;
using HavenOS.Home.Core;

namespace Haven.Infrastructure;

/// <summary>Read-only Spaces evidence from the SAME configured settings owner. Inspection
/// neither initialises identity nor claims a new empty store or Home ownership.</summary>
public sealed class SpacesLocalStoreEvidenceProvider(VersionedAtomicSettingsStore original)
    : IHomeOriginalScopedLocalStoreEvidenceProvider, IHomeOriginalScopedResourceStoreIdentitySource
{
    public const string Kind = "spaces";
    private readonly VersionedAtomicSettingsStore _original = original ?? throw new ArgumentNullException(nameof(original));
    private readonly object _gate = new();
    private readonly SemaphoreSlim _initialisationGate = new(1, 1);
    private SettingsStoreIdentity? _observedIdentity;
    private Guid? _newEmptyStoreId;
    private string? _newEmptyRevision;
    public string ResourceKind => Kind;

    /// <summary>Strict metadata inspection without creating identity, ownership or content.
    /// It is only a read of an existing primary store.</summary>
    public async Task<ExistingSettingsStoreMetadata?> InspectExistingMetadataAsync(CancellationToken token)
    {
        var metadata = await _original.InspectExistingStoreMetadataAsync(token).ConfigureAwait(false);
        if (metadata is not null)
            Observe(metadata.StoreIdentity, token);
        return metadata;
    }

    /// <summary>Explicit provisioning path for a genuinely new empty Spaces store.
    /// Existing stores (with or without data) require explicit Home ownership review/import.</summary>
    public async ValueTask<ResourceStoreIdentity> CreateNewEmptyIdentityAsync(CancellationToken token)
    {
        await _initialisationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var existing = await _original.InspectExistingStoreMetadataAsync(token).ConfigureAwait(false);
            if (existing is not null)
                throw new InvalidDataException("An existing Spaces store requires explicit Home ownership review and import.");
            var identity = await _original.GetStoreIdentityAsync(token).ConfigureAwait(false);
            if (!identity.NewlyCreated)
                throw new InvalidDataException("Only a newly created empty Spaces store can be bound without review.");
            var metadata = await _original.InspectExistingStoreMetadataAsync(token).ConfigureAwait(false);
            if (metadata is null || metadata.StoreIdentity.StoreId != identity.StoreId ||
                metadata.StoreIdentity.SchemaVersion != identity.SchemaVersion ||
                metadata.StoreIdentity.CreatedAtUtc != identity.CreatedAtUtc || !metadata.IsEmpty)
                throw new InvalidDataException("The new Spaces store is not an empty newly created store.");
            Observe(metadata.StoreIdentity, token);
            lock (_gate)
            {
                _newEmptyStoreId = identity.StoreId;
                _newEmptyRevision = metadata.Revision;
            }

            return identity;
        }
        finally
        {
            _initialisationGate.Release();
        }
    }

    /// <summary>Clears the new-empty lifecycle marker after Home acknowledged ownership.
    /// Later observations are ordinary existing-store reads.</summary>
    public void CompleteNewEmptyBinding(Guid storeId)
    {
        lock (_gate)
        {
            if (_newEmptyStoreId == storeId)
            {
                _newEmptyStoreId = null;
                _newEmptyRevision = null;
            }
        }
    }

    private void Observe(SettingsStoreIdentity identity, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_observedIdentity is not null && _observedIdentity != identity)
                throw new UnauthorizedAccessException("The configured Spaces store identity changed. Preserve the original store and reopen its setup.");
            _observedIdentity ??= identity;
        }
    }

    private bool IsNewEmpty(ExistingSettingsStoreMetadata metadata)
    {
        lock (_gate)
            return _newEmptyStoreId == metadata.StoreIdentity.StoreId &&
                string.Equals(_newEmptyRevision, metadata.Revision, StringComparison.Ordinal) && metadata.IsEmpty;
    }

    public bool IsBoundToOriginalSettings(IVersionedSettingsStore same) => ReferenceEquals(_original, same);

    public Task<ExistingSettingsStoreMetadata?> InspectWithinOriginalSourceAsync(
        Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope); ArgumentNullException.ThrowIfNull(retain);
        var sources = new CloudflareOriginalTaskLedger(); sources.BindOriginalOwner(this);
        sources.BindOriginalCallerCallback(scope);
        return sources.RunToOriginalSettlementAsync(async () =>
        {
            var raw = sources.Invoke(() =>
            {
                var actual = _original.InspectExistingStoreMetadataAsync(token);
                sources.Track(actual); retain(actual); return actual;
            });
            var metadata = await sources.AwaitAsync(raw).ConfigureAwait(false);
            if (metadata is not null)
                sources.Invoke(() =>
                {
                    Observe(metadata.StoreIdentity, token);
                    return true;
                });
            return metadata;
        });
    }

    public ValueTask<ResourceStoreIdentity> GetStoreIdentityAsync(CancellationToken token) =>
        GetStoreIdentityWithinOriginalSourceAsync(body => body(), _ => { }, token);

    public async ValueTask<ResourceStoreIdentity> GetStoreIdentityWithinOriginalSourceAsync(
        Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        var metadata = await InspectWithinOriginalSourceAsync(scope, retain, token).ConfigureAwait(false)
            ?? throw new InvalidDataException("The existing Spaces store has no durable identity. Its owning setup or recovery is required.");
        var identity = metadata.StoreIdentity;
        return new(identity.SchemaVersion, identity.StoreId, identity.CreatedAtUtc, IsNewEmpty(metadata));
    }

    public ValueTask<HomeLocalStoreEvidence?> ReadAsync(string storeId, CancellationToken token) =>
        ReadWithinOriginalSourceAsync(storeId, body => body(), _ => { }, token);

    public async ValueTask<HomeLocalStoreEvidence?> ReadWithinOriginalSourceAsync(string storeId,
        Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        if (!Guid.TryParseExact(storeId, "D", out var requested) || requested == Guid.Empty ||
            storeId != requested.ToString("D")) return null;
        var metadata = await InspectWithinOriginalSourceAsync(scope, retain, token).ConfigureAwait(false);
        if (metadata is null || metadata.StoreIdentity.StoreId != requested) return null;
        // A successful strict read proves current OS access. New-empty lifecycle is
        // only reported for the exact store explicitly created by this provider and
        // still unchanged and empty. Otherwise it is never inferred from existence.
        return new(Kind, storeId, metadata.Revision, IsNewEmpty(metadata), metadata.IsEmpty,
            AccessibleToCurrentOsPrincipal: true);
    }
}
