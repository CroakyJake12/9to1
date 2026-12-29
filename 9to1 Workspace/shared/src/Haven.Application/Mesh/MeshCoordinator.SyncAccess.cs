using System.Security.Cryptography;
using System.Text;
using Haven.Core;

namespace Haven.Application;

public sealed record MeshSyncAccess(MeshSyncScope Scope, bool Available, bool Enabled, bool CanSend);
public sealed class MeshSyncSelection
{
    private int _used;
    internal bool TryTake() => Interlocked.Exchange(ref _used, 1) == 0;

    internal MeshSyncSelection(MeshPeerRecord peer, MeshSyncGrant grant, MeshSyncChoice choice)
    {
        Peer = peer;
        Grant = grant;
        Choice = choice;
    }

    internal MeshPeerRecord Peer { get; }
    internal MeshSyncGrant Grant { get; }
    public MeshSyncScope Scope => Grant.Scope;
    public string ResourceType => Grant.ResourceType;
    public MeshSyncChoice Choice { get; }
}

public sealed partial class MeshCoordinator
{
    private IReadOnlyList<IMeshScopedResourceOwner> SyncOwners =>
        (_merge as IMeshScopedResourceRouter)?.ScopedOwners ?? [];

    private static string ProfileKey(string profileId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileId)));

    private static bool Allows(MeshPeerRecord peer, string key) =>
        (peer.AllowedRemoteCapabilities ?? []).Contains(key, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<MeshSyncAccess> GetSyncAccess(MeshPeerRecord peer, string? profileId)
    {
        var key = string.IsNullOrWhiteSpace(profileId) ? null : ProfileKey(profileId);
        return Enum.GetValues<MeshSyncScope>().Select(scope =>
        {
            var grants = (peer.SyncGrants ?? []).Where(g => g.Scope == scope && g.ProfileKey == key).ToArray();
            var available = key != null && SyncOwners.Any(o => o.Scope == scope && o.ActiveProfileId == profileId &&
                (grants.Length == 0 || grants.Any(g => g.GrantId != Guid.Empty && g.ResourceType == o.ResourceType)));
            return new MeshSyncAccess(scope, available, key != null && grants.Length != 0, available &&
                SyncOwners.Any(o => o.Scope == scope && o.ActiveProfileId == profileId && ActiveGrant(peer, o, true) != null));
        }).ToArray();
    }

    private MeshPeerRecord ReviewSyncAccess(MeshPeerRecord peer, string? profileId,
        IReadOnlyDictionary<MeshSyncScope, bool> changes, bool directionChanged)
    {
        if (changes.Count == 0 && (!directionChanged || peer.SyncGrants is not { Count: > 0 })) return peer;
        if (string.IsNullOrWhiteSpace(profileId))
            throw new UnauthorizedAccessException("Reopen Mesh with the current profile.");
        var key = ProfileKey(profileId);
        var send = Allows(peer, SyncOutboundCapability);
        var receive = Allows(peer, SyncInboundCapability);
        // Device-wide switches are upper limits. Changing one in a different profile must
        // never enable a direction this profile did not explicitly approve.
        var grants = (peer.SyncGrants ?? []).Select(g => directionChanged && g.ProfileKey == key
            ? g with { AllowSend = send, AllowReceive = receive } : g).ToList();
        foreach (var (scope, enable) in changes)
        {
            if (!Enum.IsDefined(scope)) throw new ArgumentException("Unknown sync permission.");
            grants.RemoveAll(g => g.Scope == scope && g.ProfileKey == key);
            if (!enable) continue;
            if (!receive && !send)
                throw new InvalidOperationException("Choose whether to send or receive changes before saving sync access.");
            var owners = SyncOwners.Where(o => o.Scope == scope && o.ActiveProfileId == profileId).ToArray();
            if (owners.Length == 0)
                throw new InvalidOperationException($"Open {scope} with this profile before allowing sync.");
            foreach (var owner in owners)
                grants.Add(new(Guid.NewGuid(), key, scope, owner.ResourceType, send, receive));
        }
        return peer with { SyncGrants = grants.ToArray() };
    }

    // Pairing, authority over a particular feature, and each direction are separate decisions.
    private MeshSyncGrant? ActiveGrant(MeshPeerRecord peer, IMeshScopedResourceOwner owner, bool outbound)
    {
        if (!_initialised || Volatile.Read(ref _retiring) != 0 || !EligibleAutomaticPeer(_state, peer) ||
            !_state.TrustedPeers.Any(p => ReferenceEquals(p, peer)) ||
            !Allows(peer, outbound ? SyncOutboundCapability : SyncInboundCapability) ||
            owner.ActiveProfileId is not { } profile || string.IsNullOrWhiteSpace(profile))
            return null;
        var key = ProfileKey(profile);
        return (peer.SyncGrants ?? []).FirstOrDefault(g => g.GrantId != Guid.Empty && g.ProfileKey == key &&
            (outbound ? g.AllowSend : g.AllowReceive) &&
            g.Scope == owner.Scope && g.ResourceType == owner.ResourceType);
    }

    private async Task<bool> IsAllowedAsync(MeshPeerRecord peer, IMeshScopedResourceOwner owner,
        MeshSyncGrant grant, Guid resourceId, bool outbound, CancellationToken token)
    {
        if (resourceId == Guid.Empty || ActiveGrant(peer, owner, outbound) != grant) return false;
        var allowed = await owner.IsAllowedAsync(peer.DeviceId, resourceId, outbound, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return allowed && ActiveGrant(peer, owner, outbound) == grant;
    }

    public async Task<IReadOnlyList<MeshSyncSelection>> ListSyncChoicesAsync(MeshPeerRecord reviewedPeer,
        string profileId, MeshSyncScope scope, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        var choices = new List<MeshSyncSelection>();
        foreach (var owner in SyncOwners.Where(o => o.Scope == scope && o.ActiveProfileId == profileId))
        {
            if (ActiveGrant(reviewedPeer, owner, true) is not { } grant) continue;
            var listed = await owner.ListChoicesAsync(reviewedPeer.DeviceId, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (ActiveGrant(reviewedPeer, owner, true) != grant)
                throw new UnauthorizedAccessException("Sync access changed. Reopen Device options.");
            foreach (var item in listed)
            {
                if (item.ResourceId == Guid.Empty || item.Revision < 1 || string.IsNullOrWhiteSpace(item.DisplayName) ||
                    item.ContentHash is not { Length: 64 } || !item.ContentHash.All(Uri.IsHexDigit))
                    continue;
                choices.Add(new(reviewedPeer, grant, item));
            }
        }
        return choices;
    }

    private static MeshPersistentState WithPeerAccess(MeshPersistentState state, MeshPeerRecord peer)
    {
        var grants = peer.SyncGrants ?? [];
        return state with
        {
            TrustedPeers = state.TrustedPeers.Where(old => old.DeviceId != peer.DeviceId).Append(peer).ToArray(),
            SyncIntents = (state.SyncIntents ?? []).Where(intent => intent.PeerDeviceId != peer.DeviceId ||
                peer.TrustState == MeshPeerTrustState.Trusted && Allows(peer, SyncOutboundCapability) &&
                grants.Any(g => g.AllowSend && g.GrantId == intent.GrantId && g.ResourceType == intent.ResourceType)).ToArray()
        };
    }
}
