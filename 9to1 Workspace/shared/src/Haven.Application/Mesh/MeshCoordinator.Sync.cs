using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public sealed partial class MeshCoordinator
{
    public const string SyncInboundCapability = "mesh-resource-sync-in";
    public const string SyncOutboundCapability = "mesh-resource-share-out";
    public const long MaximumSyncPayloadBytes = 768L * 1024;

    // A legacy journal-only peer cannot acknowledge a scoped offer or receive the content.
    private const string SyncOfferMessage = "sync.v1.offer";
    private const string SyncReadyMessage = "sync.v1.ready";
    private const string SyncMutationMessage = "sync.v1.mutation";
    private const string SyncAcknowledgementMessage = "sync.v1.ack";
    private const int SyncIntentRetention = 512;
    private static readonly TimeSpan SyncAcknowledgementWindow = TimeSpan.FromSeconds(15);

    private sealed record SyncOffer(Guid RequestId, Guid OperationId, Guid ResourceId, string ResourceType,
        MeshSyncScope Scope, long Revision);
    private sealed record SyncReady(SyncOffer Offer, bool Accepted);
    private sealed class PendingSync(SyncOffer offer)
    {
        public SyncOffer Offer { get; } = offer;
        public TaskCompletionSource<bool> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MeshSyncDecisionKind> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Sending;
    }
    private readonly ConcurrentDictionary<(Guid OperationId, Guid PeerDeviceId), PendingSync> _pendingSyncAcknowledgements = new();
    private readonly ConcurrentDictionary<(Guid OperationId, Guid PeerDeviceId), MeshSyncDelivery> _syncDeliveries = new();
    private readonly ConcurrentDictionary<Guid, byte> _replayingPeers = new();

    private static bool SameHash(string? first, string? second) =>
        first is { Length: 64 } && string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static bool ValidWholeState(MeshSyncMutation mutation) =>
        mutation.Kind == MeshSyncOperationKind.Replace && mutation.OperationId != Guid.Empty &&
        mutation.ResourceId != Guid.Empty && mutation.BaseRevision >= 0 && mutation.Revision > mutation.BaseRevision &&
        mutation.Payload is { Length: > 0 } payload && Encoding.UTF8.GetByteCount(payload) <= MaximumSyncPayloadBytes &&
        SameHash(mutation.ContentHash, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))));

    private static MeshSyncPublishResult Refused(string reason) => new(MeshSyncDecisionKind.Rejected, reason, []);

    /// <summary>Publishing without an explicit destination cannot authorise delivery to any device.</summary>
    public Task<MeshSyncPublishResult?> PublishWholeResourceAsync(string resourceType, Guid resourceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<MeshSyncPublishResult?>(Refused("Choose a device and an item in Device options."));
    }

    /// <summary>Arbitrary caller-supplied content cannot stand in for a current owner capture.</summary>
    public Task<MeshSyncPublishResult> PublishResourceChangeAsync(MeshSyncMutation mutation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Refused("Choose the saved item and its destination in Device options."));
    }

    public Task<MeshSyncPublishResult> PublishSelectionAsync(MeshPeerRecord reviewedPeer, string profileId,
        MeshSyncSelection selection, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        if (!selection.TryTake()) return Task.FromResult(Refused("Choose the item again before syncing."));
        return PublishToPeerAsync(reviewedPeer, selection.ResourceType, selection.Choice.ResourceId,
            profileId, selection, null, cancellationToken);
    }

    private async Task<MeshSyncPublishResult> PublishToPeerAsync(MeshPeerRecord peer, string resourceType,
        Guid resourceId, string? profileId, MeshSyncSelection? selection, MeshSyncIntent? retry, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _networkLifetime.Token);
        token = lifetime.Token;
        var owner = SyncOwners.SingleOrDefault(o => o.ResourceType == resourceType);
        if ((selection == null) == (retry == null) || owner == null || ActiveGrant(peer, owner, true) is not { } grant ||
            (selection != null && (!ReferenceEquals(selection.Peer, peer) || selection.Grant != grant ||
                owner.ActiveProfileId != profileId)) ||
            (retry != null && (retry.GrantId != grant.GrantId || retry.OperationId == Guid.Empty)) ||
            !await IsAllowedAsync(peer, owner, grant, resourceId, true, token).ConfigureAwait(false))
            return Refused("This item is no longer shared with this device.");

        // Capture and inspect through the exact owner, never through the local Mesh journal.
        var captured = await owner.CaptureAsync(resourceId, token).ConfigureAwait(false);
        if (captured is null || captured.ResourceType != resourceType || captured.ResourceId != resourceId ||
            captured.OriginDeviceId != Guid.Empty || !ValidWholeState(captured) ||
            (selection != null && (selection.Choice.Revision != captured.Revision ||
                !SameHash(selection.Choice.ContentHash, captured.ContentHash))) ||
            (retry != null && (retry.Revision != captured.Revision || !SameHash(retry.ContentHash, captured.ContentHash))))
            return Refused("The selected version is unavailable or too large. Choose the item again.");

        var current = await owner.GetCurrentAsync(resourceType, resourceId, token).ConfigureAwait(false);
        if (current == null || current.ResourceType != resourceType || current.ResourceId != resourceId ||
            current.Revision != captured.Revision || !SameHash(current.ContentHash, captured.ContentHash))
            return Refused("The item changed. Review it again before syncing.");

        var mutation = captured with
        {
            OperationId = retry?.OperationId ?? captured.OperationId,
            OriginDeviceId = _state.LocalIdentity!.DeviceId
        };
        var key = (mutation.OperationId, peer.DeviceId);
        var pending = new PendingSync(new(Guid.NewGuid(), mutation.OperationId, resourceId, resourceType,
            grant.Scope, mutation.Revision));
        if (!_pendingSyncAcknowledgements.TryAdd(key, pending)) return Refused("This change is already being sent.");
        try
        {
            var outcome = await DeliverMutationAsync(peer, owner, grant, mutation, pending, retry, token).ConfigureAwait(false);
            var delivery = await RecordDeliveryAsync(mutation, peer, grant, outcome.State, outcome.Detail, retry, token).ConfigureAwait(false);
            // Captures already belong to the owner. Publishing never re-applies a local edit.
            return new(MeshSyncDecisionKind.Duplicate, delivery.Detail, [delivery]);
        }
        finally { _pendingSyncAcknowledgements.TryRemove(key, out _); }
    }

    private async Task<(MeshSyncDeliveryState State, string Detail)> DeliverMutationAsync(MeshPeerRecord peer,
        IMeshScopedResourceOwner owner, MeshSyncGrant grant, MeshSyncMutation mutation, PendingSync pending,
        MeshSyncIntent? retry, CancellationToken token)
    {
        using var window = CancellationTokenSource.CreateLinkedTokenSource(token);
        window.CancelAfter(SyncAcknowledgementWindow);
        try
        {
            if (ActiveGrant(peer, owner, true) != grant)
                return (MeshSyncDeliveryState.Rejected, "Sync access changed. Choose the item again.");
            if (GetPresence(peer).Connection != MeshConnectionState.Connected)
                return owner.Scope == MeshSyncScope.Files
                    ? (MeshSyncDeliveryState.Rejected, "Connect the device and choose the file again.")
                    : (MeshSyncDeliveryState.QueuedOffline, "Waiting for this device to reconnect.");
            await _transport.SendAsync(peer.DeviceId, SyncOfferMessage, JsonSerializer.Serialize(pending.Offer), window.Token)
                .ConfigureAwait(false);
            if (!await pending.Ready.Task.WaitAsync(window.Token).ConfigureAwait(false))
                return (MeshSyncDeliveryState.Rejected, "Check that the other device allows these changes.");

            // Only a matching response permits content. Revalidate the exact version and access
            // after the round trip. Never wait for a peer's reply while holding the state lock.
            var current = await owner.GetCurrentAsync(mutation.ResourceType, mutation.ResourceId, window.Token).ConfigureAwait(false);
            if (current == null || current.ResourceId != mutation.ResourceId || current.ResourceType != mutation.ResourceType ||
                current.Revision != mutation.Revision || !SameHash(current.ContentHash, mutation.ContentHash))
                return (MeshSyncDeliveryState.Rejected, "The item changed. Review it again before syncing.");
            await _gate.WaitAsync(window.Token).ConfigureAwait(false);
            try
            {
                if (retry != null && !SyncIntents.Contains(retry) ||
                    !await IsAllowedAsync(peer, owner, grant, mutation.ResourceId, true, window.Token).ConfigureAwait(false))
                    return (MeshSyncDeliveryState.Rejected, "Sync access changed. Choose the item again.");
                pending.Sending = true;
                await _transport.SendAsync(peer.DeviceId, SyncMutationMessage, JsonSerializer.Serialize(mutation), window.Token)
                    .ConfigureAwait(false);
            }
            finally { _gate.Release(); }
            var decision = await pending.Completion.Task.WaitAsync(window.Token).ConfigureAwait(false);
            return decision switch
            {
                MeshSyncDecisionKind.Apply => (MeshSyncDeliveryState.Acknowledged, "The device confirmed the change."),
                MeshSyncDecisionKind.Duplicate => (MeshSyncDeliveryState.Acknowledged, "The device already has this version."),
                MeshSyncDecisionKind.Conflict => (MeshSyncDeliveryState.ConflictReported, "Both versions changed. Review the item on each device."),
                MeshSyncDecisionKind.IgnoreStale => (MeshSyncDeliveryState.Rejected, "The device has a newer version."),
                _ => (MeshSyncDeliveryState.Rejected, "The device declined the change. Check its sync permissions.")
            };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (InvalidDataException) { return (MeshSyncDeliveryState.Rejected, "This item is too large for sync."); }
        catch (Exception error) when (error is IOException or SocketException or JsonException) { }
        if (!pending.Sending)
            return (MeshSyncDeliveryState.Rejected, "The other device didn’t confirm it was ready. No content was sent.");
        return (MeshSyncDeliveryState.Unconfirmed, owner.Scope == MeshSyncScope.Files
            ? "Receipt is unknown. Check the other device’s Mesh inbox before sending again."
            : "Receipt is unknown. Only this version can be retried on reconnect.");
    }

    private IReadOnlyList<MeshSyncIntent> SyncIntents => _state.SyncIntents ?? [];

    private async Task<MeshSyncDelivery> RecordDeliveryAsync(MeshSyncMutation mutation, MeshPeerRecord peer,
        MeshSyncGrant grant, MeshSyncDeliveryState status, string detail, MeshSyncIntent? retry, CancellationToken token)
    {
        var delivery = new MeshSyncDelivery(mutation.OperationId, mutation.ResourceId, mutation.ResourceType,
            mutation.Revision, peer.DeviceId, status, detail, DateTimeOffset.UtcNow) { ProfileKey = grant.ProfileKey };
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var owner = SyncOwners.Single(o => o.ResourceType == mutation.ResourceType);
            if (ActiveGrant(peer, owner, true) == grant && (retry == null || SyncIntents.Contains(retry)))
            {
                var remaining = SyncIntents.Where(i => i.PeerDeviceId != peer.DeviceId || i.GrantId != grant.GrantId ||
                    i.ResourceType != mutation.ResourceType || i.ResourceId != mutation.ResourceId).ToList();
                if (grant.Scope != MeshSyncScope.Files &&
                    status is MeshSyncDeliveryState.QueuedOffline or MeshSyncDeliveryState.Unconfirmed)
                    remaining.Add(new(mutation.ResourceId, mutation.ResourceType, peer.DeviceId, status, detail, delivery.UpdatedAt)
                    {
                        GrantId = grant.GrantId, Revision = mutation.Revision, ContentHash = mutation.ContentHash,
                        OperationId = mutation.OperationId
                    });
                if (!remaining.SequenceEqual(SyncIntents))
                {
                    var next = _state with { SyncIntents = remaining.TakeLast(SyncIntentRetention).ToArray() };
                    await _stateStore.SaveAsync(next, token).ConfigureAwait(false);
                    _state = next;
                }
            }
            _syncDeliveries[(mutation.OperationId, peer.DeviceId)] = delivery;
        }
        finally { _gate.Release(); }
        StateChanged?.Invoke();
        return delivery;
    }

    public IReadOnlyList<MeshSyncDelivery> GetSyncDeliveries(string? profileId = null)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return [];
        var key = ProfileKey(profileId);
        return _syncDeliveries.Values.Where(item => item.ProfileKey == key)
            .OrderByDescending(item => item.UpdatedAt).Take(200).ToArray();
    }

    public IReadOnlyList<MeshSyncIntent> GetPendingSyncIntents(string? profileId = null)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return [];
        var key = ProfileKey(profileId);
        return SyncIntents.Where(i => i.GrantId != Guid.Empty &&
            _state.TrustedPeers.Any(p => p.DeviceId == i.PeerDeviceId && (p.SyncGrants ?? []).Any(
                g => g.GrantId == i.GrantId && g.ProfileKey == key)))
            .OrderBy(item => item.RequestedAt).ToArray();
    }

    private IReadOnlyList<MeshConflict> GetSyncConflicts(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return [];
        var key = ProfileKey(profileId);
        return _state.Conflicts.Where(c => c.ProfileKey == key)
            .OrderByDescending(c => c.DetectedAt).Take(100).ToArray();
    }

    public MeshSyncScope? GetSyncScope(string resourceType) =>
        SyncOwners.SingleOrDefault(o => o.ResourceType == resourceType)?.Scope;

    private void ReplayPendingSyncForPeer(Guid peerDeviceId)
    {
        if (_replayingPeers.TryAdd(peerDeviceId, 0)) _ = ReplayPendingSyncAsync(peerDeviceId);
    }

    private async Task ReplayPendingSyncAsync(Guid peerDeviceId)
    {
        try
        {
            if (!_initialised) return;
            var peer = RequireTrustedPeer(peerDeviceId);
            foreach (var intent in SyncIntents.Where(i => i.PeerDeviceId == peerDeviceId && i.GrantId != Guid.Empty &&
                i.State is MeshSyncDeliveryState.QueuedOffline or MeshSyncDeliveryState.Unconfirmed).ToArray())
            {
                var owner = SyncOwners.SingleOrDefault(o => o.ResourceType == intent.ResourceType);
                if (owner == null || ActiveGrant(peer, owner, true) is not { } grant || grant.GrantId != intent.GrantId)
                    continue;
                var result = await PublishToPeerAsync(peer, intent.ResourceType, intent.ResourceId, null, null,
                    intent, _networkLifetime.Token).ConfigureAwait(false);
                if (result.LocalDecision != MeshSyncDecisionKind.Rejected) continue;
                // A stale selection cannot become consent for the next version of this resource.
                await _gate.WaitAsync(_networkLifetime.Token).ConfigureAwait(false);
                try
                {
                    if (!SyncIntents.Contains(intent)) continue;
                    var next = _state with { SyncIntents = SyncIntents.Where(i => i != intent).ToArray() };
                    await _stateStore.SaveAsync(next, _networkLifetime.Token).ConfigureAwait(false);
                    _state = next;
                    _syncDeliveries[(intent.OperationId, peerDeviceId)] = new MeshSyncDelivery(intent.OperationId,
                        intent.ResourceId, intent.ResourceType, intent.Revision, peerDeviceId, MeshSyncDeliveryState.Rejected,
                        result.Reason, DateTimeOffset.UtcNow) { ProfileKey = grant.ProfileKey };
                }
                finally { _gate.Release(); }
                StateChanged?.Invoke();
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or IOException
            or OperationCanceledException or JsonException or ArgumentException or InvalidDataException)
        {
            // Keep the original, revision-pinned intent when the owner or storage is unavailable.
        }
        finally { _replayingPeers.TryRemove(peerDeviceId, out _); }
    }
}
