using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public sealed partial class MeshCoordinator
{
    private static readonly JsonSerializerOptions SyncWire = new()
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };

    private sealed record ApprovedSync(SyncOffer Offer, MeshPeerRecord Peer, MeshSyncGrant Grant, DateTimeOffset ExpiresAt);
    // Admission is transient, one-use and bounded. Never keep user content in this table.
    private readonly Dictionary<(Guid PeerId, Guid OperationId), ApprovedSync> _approvedSyncs = [];

    private bool TryHandleSyncMessage(MeshTransportMessage message)
    {
        if (message.Kind == SyncOfferMessage)
        {
            _ = HandleSyncOfferAsync(message);
            return true;
        }
        if (message.Kind == SyncReadyMessage)
        {
            try
            {
                var ready = JsonSerializer.Deserialize<SyncReady>(message.Payload, SyncWire);
                if (ready?.Offer is { } offer &&
                    _pendingSyncAcknowledgements.TryGetValue((offer.OperationId, message.SourceDeviceId), out var pending) &&
                    pending.Offer == offer)
                    pending.Ready.TrySetResult(ready.Accepted);
            }
            catch (JsonException) { }
            return true;
        }
        if (message.Kind == SyncMutationMessage)
        {
            _ = HandleInboundMutationAsync(message);
            return true;
        }
        if (message.Kind != SyncAcknowledgementMessage) return false;
        try
        {
            // Trust the transport source. Never echo or keep arbitrary text sent by a peer.
            var ack = JsonSerializer.Deserialize<MeshSyncAcknowledgement>(message.Payload, SyncWire);
            if (ack != null && ack.AcknowledgingDeviceId == message.SourceDeviceId && ack.AcknowledgedAt != default &&
                _pendingSyncAcknowledgements.TryGetValue((ack.OperationId, message.SourceDeviceId), out var pending) &&
                pending.Sending && pending.Offer.ResourceId == ack.ResourceId && pending.Offer.ResourceType == ack.ResourceType &&
                Enum.IsDefined(ack.Decision) && ack.LocalRevision >= 0 &&
                (ack.Decision is not (MeshSyncDecisionKind.Apply or MeshSyncDecisionKind.Duplicate) ||
                    ack.LocalRevision == pending.Offer.Revision))
                pending.Completion.TrySetResult(ack.Decision);
        }
        catch (JsonException) { }
        return true;
    }

    private async Task HandleSyncOfferAsync(MeshTransportMessage message)
    {
        var token = _networkLifetime.Token;
        try
        {
            var offer = JsonSerializer.Deserialize<SyncOffer>(message.Payload, SyncWire);
            if (offer == null || offer.RequestId == Guid.Empty || offer.OperationId == Guid.Empty ||
                offer.ResourceId == Guid.Empty || offer.ResourceType is not { Length: > 0 and <= 128 } ||
                offer.Revision < 1 || !Enum.IsDefined(offer.Scope)) return;
            var peer = RequireTrustedPeer(message.SourceDeviceId);
            var owner = SyncOwners.SingleOrDefault(o => o.Scope == offer.Scope && o.ResourceType == offer.ResourceType);
            var accepted = false;
            if (owner != null && ActiveGrant(peer, owner, false) is { } grant &&
                await IsAllowedAsync(peer, owner, grant, offer.ResourceId, false, token).ConfigureAwait(false))
            {
                await _gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    foreach (var pair in _approvedSyncs.Where(p => p.Value.ExpiresAt <= now).ToArray())
                        _approvedSyncs.Remove(pair.Key);
                    if (_approvedSyncs.Count < 64 && ActiveGrant(peer, owner, false) == grant)
                    {
                        _approvedSyncs[(peer.DeviceId, offer.OperationId)] = new(offer, peer, grant, now + SyncAcknowledgementWindow);
                        accepted = true;
                    }
                }
                finally { _gate.Release(); }
            }
            await _transport.SendAsync(peer.DeviceId, SyncReadyMessage, JsonSerializer.Serialize(new SyncReady(offer, accepted)), token)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Without affirmative readiness the sender cannot release content.
        }
    }

    private async Task HandleInboundMutationAsync(MeshTransportMessage message)
    {
        MeshSyncMutation? mutation;
        try { mutation = JsonSerializer.Deserialize<MeshSyncMutation>(message.Payload, SyncWire); }
        catch (JsonException) { return; }
        if (mutation == null || mutation.OperationId == Guid.Empty || mutation.ResourceId == Guid.Empty ||
            mutation.ResourceType is not { Length: > 0 and <= 128 } || _state.LocalIdentity is not { } local) return;

        var decision = MeshSyncDecisionKind.Rejected;
        var token = _networkLifetime.Token;
        try
        {
            if (mutation.OriginDeviceId == message.SourceDeviceId && ValidWholeState(mutation) &&
                SyncOwners.SingleOrDefault(o => o.ResourceType == mutation.ResourceType) is { } owner)
            {
                var peer = RequireTrustedPeer(message.SourceDeviceId);
                if (ActiveGrant(peer, owner, false) is { } grant)
                {
                    await _gate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        if (_approvedSyncs.Remove((peer.DeviceId, mutation.OperationId), out var approval) &&
                            approval.ExpiresAt > DateTimeOffset.UtcNow && ReferenceEquals(approval.Peer, peer) &&
                            approval.Grant == grant && approval.Offer.ResourceId == mutation.ResourceId &&
                            approval.Offer.ResourceType == mutation.ResourceType && approval.Offer.Revision == mutation.Revision)
                            decision = await MergeFromPeerAsync(peer, grant, owner, mutation, token).ConfigureAwait(false);
                    }
                    finally { _gate.Release(); }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A failed commit can have an uncertain outcome. Never acknowledge it as applied.
            decision = MeshSyncDecisionKind.Rejected;
        }

        StateChanged?.Invoke();
        try
        {
            _ = RequireTrustedPeer(message.SourceDeviceId);
            var accepted = decision is MeshSyncDecisionKind.Apply or MeshSyncDecisionKind.Duplicate;
            var receipt = new MeshSyncAcknowledgement(mutation.OperationId, mutation.ResourceId, mutation.ResourceType,
                decision, decision.ToString(), accepted ? mutation.Revision : 0, local.DeviceId, DateTimeOffset.UtcNow);
            await _transport.SendAsync(message.SourceDeviceId, SyncAcknowledgementMessage, JsonSerializer.Serialize(receipt), token)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or SocketException or
            ObjectDisposedException or OperationCanceledException)
        {
            // An interrupted acknowledgement stays unconfirmed at the sender.
        }
    }

    private async Task<MeshSyncDecisionKind> MergeFromPeerAsync(MeshPeerRecord peer, MeshSyncGrant grant,
        IMeshScopedResourceOwner owner, MeshSyncMutation mutation, CancellationToken token)
    {
        if (!await IsAllowedAsync(peer, owner, grant, mutation.ResourceId, false, token).ConfigureAwait(false))
            return MeshSyncDecisionKind.Rejected;
        // A remote operation ID alone must not let a peer claim a different peer's receipt.
        var receiptKey = FormattableString.Invariant(
            $"{grant.GrantId:N}/{mutation.ResourceId:N}/{mutation.OperationId:N}/{mutation.Revision}/{mutation.ContentHash.ToUpperInvariant()}");
        var receipt = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(receiptKey)).AsSpan(0, 16));
        if (_state.AppliedSyncOperations.Contains(receipt)) return MeshSyncDecisionKind.Duplicate;
        var current = await owner.GetCurrentAsync(mutation.ResourceType, mutation.ResourceId, token).ConfigureAwait(false);
        if (current != null && (current.ResourceType != mutation.ResourceType || current.ResourceId != mutation.ResourceId ||
            current.Revision < 0 || current.ContentHash is not { Length: 64 } || !current.ContentHash.All(Uri.IsHexDigit)))
            return MeshSyncDecisionKind.Rejected;

        var decision = _sync.Evaluate(current, mutation, new HashSet<Guid>()).Kind;
        if (current != null && !SameHash(current.ContentHash, mutation.ContentHash) &&
            mutation.Revision >= current.Revision && mutation.BaseRevision != current.Revision)
            decision = MeshSyncDecisionKind.Conflict;

        if (!await IsAllowedAsync(peer, owner, grant, mutation.ResourceId, false, token).ConfigureAwait(false))
            return MeshSyncDecisionKind.Rejected;
        if (decision == MeshSyncDecisionKind.Apply)
        {
            if (owner.Scope == MeshSyncScope.Files)
            {
                if (owner is not IMeshFileSyncOwner files) return MeshSyncDecisionKind.Rejected;
                var saved = await files.TryReceiveFileAsync(mutation, token).ConfigureAwait(false);
                if (saved == null || saved.TransferId != mutation.OperationId || saved.SourceDeviceId != peer.DeviceId ||
                    string.IsNullOrWhiteSpace(saved.SavedPath)) return MeshSyncDecisionKind.Rejected;
                _receivedFiles.Enqueue(saved with { SourceDeviceName = peer.DisplayName, ProfileKey = grant.ProfileKey });
                TrimQueue(_receivedFiles, 20);
            }
            else if (!await owner.TryApplyAsync(mutation, token).ConfigureAwait(false))
                decision = current == null ? MeshSyncDecisionKind.Rejected : MeshSyncDecisionKind.Conflict;
        }

        MeshPersistentState next;
        if (decision == MeshSyncDecisionKind.Apply)
            next = _state with { AppliedSyncOperations = _state.AppliedSyncOperations.Append(receipt).TakeLast(4096).ToArray() };
        else if (decision == MeshSyncDecisionKind.Conflict && current != null)
        {
            // Keep evidence of a conflict, never a second copy of Chat, Files or Settings.
            var conflict = new MeshConflict(Guid.NewGuid(), mutation.ResourceId, mutation.ResourceType,
                current with { Payload = null }, mutation with { Payload = null }, DateTimeOffset.UtcNow,
                "Changes conflict with this device’s version.") { ProfileKey = grant.ProfileKey };
            next = _state with { Conflicts = _state.Conflicts.Append(conflict).TakeLast(256).ToArray() };
        }
        else return decision;
        await _stateStore.SaveAsync(next, token).ConfigureAwait(false);
        _state = next;
        return decision;
    }
}
