using Haven.Core;

namespace Haven.Application;

public sealed partial class MeshCoordinator
{
    /// <summary>Save a local display label and the reviewed permissions in one store transaction.
    /// A new pairing, revocation or concurrent grant edit invalidates the original review.</summary>
    public Task SaveDeviceOptionsAsync(MeshDeviceLabel label, MeshDeviceLabel? expectedLabel,
        MeshPeerRecord? reviewedPeer, IReadOnlyDictionary<string, bool> access, CancellationToken token) =>
        SaveDeviceOptionsAsync(label, expectedLabel, reviewedPeer, access, null, new Dictionary<MeshSyncScope, bool>(), token);

    public async Task SaveDeviceOptionsAsync(MeshDeviceLabel label, MeshDeviceLabel? expectedLabel,
        MeshPeerRecord? reviewedPeer, IReadOnlyDictionary<string, bool> access, string? profileId,
        IReadOnlyDictionary<MeshSyncScope, bool> syncChanges, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(syncChanges);
        var scopes = syncChanges.ToDictionary(item => item.Key, item => item.Value);
        var name = label.Name.Trim();
        if (name.Length is 0 or > 64 || name.Any(char.IsControl) || !Enum.IsDefined(label.Icon))
            throw new ArgumentException("Use a name between 1 and 64 characters and choose a device icon.");
        var changes = access.ToArray();
        if (changes.Any(item => item.Key is not (RemoteModelCapability or RemoteAgentCapability or
            RemoteTaskCapability or RemoteFileCapability or RemoteClipboardCapability or
            SyncInboundCapability or SyncOutboundCapability or "computer-device-use")))
            throw new ArgumentException("Unknown device permission.");

        await EnsureInitialisedAsync(token).ConfigureAwait(false);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _retiring) != 0, this);
            var labels = _state.DeviceLabels ?? [];
            if (labels.FirstOrDefault(item => item.DeviceId == label.DeviceId && item.Fingerprint == label.Fingerprint) != expectedLabel)
                throw new InvalidOperationException("This device was edited elsewhere. Reopen Device options.");
            var next = _state with
            {
                DeviceLabels = labels.Where(item => item.DeviceId != label.DeviceId)
                    .Append(label with { Name = name }).ToArray()
            };
            if (reviewedPeer == null)
            {
                if (changes.Length != 0 || scopes.Count != 0 || _state.LocalIdentity is not { } local ||
                    local.DeviceId != label.DeviceId || local.PublicKeyFingerprint != label.Fingerprint)
                    throw new InvalidOperationException("The local device changed. Reopen Device options.");
            }
            else
            {
                var peer = RequireTrustedPeer(label.DeviceId);
                if (!ReferenceEquals(peer, reviewedPeer) || peer.PublicKeyFingerprint != label.Fingerprint)
                    throw new InvalidOperationException("This device’s access changed. Reopen Device options.");
                var allowed = (peer.AllowedRemoteCapabilities ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, enable) in changes)
                    if (enable) allowed.Add(key); else allowed.Remove(key);
                var updated = peer with { AllowedRemoteCapabilities = allowed.Order(StringComparer.OrdinalIgnoreCase).ToArray() };
                next = WithPeerAccess(next, ReviewSyncAccess(updated, profileId, scopes,
                    changes.Any(change => change.Key is SyncInboundCapability or SyncOutboundCapability)));
            }
            await _stateStore.SaveAsync(next, token).ConfigureAwait(false);
            _state = next;
            if (reviewedPeer != null)
                await _transport.SetTrustedPeersAsync(CurrentStartupPeers(automatic: false), token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        StateChanged?.Invoke();
    }
}
