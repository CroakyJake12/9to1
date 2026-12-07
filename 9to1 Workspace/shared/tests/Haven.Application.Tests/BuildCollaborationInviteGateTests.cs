namespace Haven.Application.Tests;

public sealed class BuildCollaborationInviteGateTests
{
    private static readonly Guid Project = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Peer = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid Other = Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-07T12:00:00Z");
    private static readonly BuildCollaborationInvite Valid =
        new(Project, Peer, BuildCollaborationPermission.Edit, true, false, Now.AddMinutes(1));

    [Fact]
    public void GrantsEditOnlyForTheExplicitlyInvitedProjectAndAuthenticatedPeer()
    {
        var source = new TestSource { Value = Valid };
        var gate = new BuildCollaborationInviteGate(source, new TestClock());
        Assert.True(gate.CanEdit(Project, Peer));
        Assert.Equal((Project, Peer), source.LastLookup);
        Assert.False(gate.CanEdit(Project, Other));
        Assert.False(gate.CanEdit(Other, Peer));
    }

    [Fact]
    public void RejectsMissingPendingReadOnlyExpiredAndRevokedGrants()
    {
        var source = new TestSource();
        var gate = new BuildCollaborationInviteGate(source, new TestClock());
        Assert.False(gate.CanEdit(Project, Peer));
        source.Value = Valid with { Accepted = false };
        Assert.False(gate.CanEdit(Project, Peer));
        source.Value = Valid with { Permission = BuildCollaborationPermission.Read };
        Assert.False(gate.CanEdit(Project, Peer));
        source.Value = Valid with { ExpiresAt = Now };
        Assert.False(gate.CanEdit(Project, Peer));
        source.Value = Valid;
        Assert.True(gate.CanEdit(Project, Peer));
        source.Value = Valid with { Revoked = true };
        Assert.False(gate.CanEdit(Project, Peer));
    }

    [Fact]
    public void EmptyIdentitiesNeverReachTheInviteSource()
    {
        var source = new TestSource { Value = Valid };
        var gate = new BuildCollaborationInviteGate(source, new TestClock());
        Assert.False(gate.CanEdit(Guid.Empty, Peer));
        Assert.False(gate.CanEdit(Project, Guid.Empty));
        Assert.Equal((Guid.Empty, Guid.Empty), source.LastLookup);
    }

    private sealed class TestSource : IBuildCollaborationInviteSource
    {
        public BuildCollaborationInvite? Value { get; set; }
        public (Guid, Guid) LastLookup { get; private set; }
        public BuildCollaborationInvite? Find(Guid projectId, Guid authenticatedPeerDeviceId)
        {
            LastLookup = (projectId, authenticatedPeerDeviceId);
            return Value;
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
