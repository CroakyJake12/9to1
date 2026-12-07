namespace Haven.Application;

public enum BuildCollaborationPermission
{
    None,
    Read,
    Edit
}

public sealed record BuildCollaborationInvite(
    Guid ProjectId,
    Guid PeerDeviceId,
    BuildCollaborationPermission Permission,
    bool Accepted,
    bool Revoked,
    DateTimeOffset ExpiresAt);

/// <summary>The local owner-controlled invite store. Transport data is never an invite source.</summary>
public interface IBuildCollaborationInviteSource
{
    BuildCollaborationInvite? Find(Guid projectId, Guid authenticatedPeerDeviceId);
}

/// <summary>Checks invitation scope only, not transport identity, file authority or revision safety.</summary>
public sealed class BuildCollaborationInviteGate(IBuildCollaborationInviteSource invites, TimeProvider clock)
{
    // The peer ID must come from the authenticated session, not from a payload.
    public bool CanEdit(Guid projectId, Guid authenticatedPeerDeviceId)
    {
        if (projectId == Guid.Empty || authenticatedPeerDeviceId == Guid.Empty)
        {
            return false;
        }

        var grant = invites.Find(projectId, authenticatedPeerDeviceId);
        return grant is { Accepted: true, Revoked: false, Permission: BuildCollaborationPermission.Edit }
            && grant.ProjectId == projectId
            && grant.PeerDeviceId == authenticatedPeerDeviceId
            && clock.GetUtcNow() < grant.ExpiresAt;
    }
}
