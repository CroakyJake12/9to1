using System.Collections.Immutable;
using System.Text.Json;
using Haven.Application;
using Haven.Application.Games;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>Real local actor, individual Accept, claimed broker capability and real guarded
/// FileHome writes. The ACL in this storage fixture is controlled; no physical Files/C#
/// owner mutation, package verification or user eligibility is modelled or certified.</summary>
public sealed class HomeGamesHudAttachmentJournalTests
{
    [Fact]
    public async Task ExaminesTheSameDurableBindAfterLostAcknowledgementWithoutReplaying()
    {
        await using var rig = await Rig.CreateAsync();
        var late = new IOException("Lost fixture acknowledgement after actual FileHome publication.");
        rig.Observer.FailNext = late;
        var observed = await Assert.ThrowsAsync<IOException>(() =>
            rig.Journal.BindOriginalOnceAsync(rig.Actor, rig.Capability, rig.Observation, rig.Intent, rig.Token));
        Assert.Same(late, observed);
        Assert.Equal(1, rig.Observer.BindsPublished);

        // Brand-new auth session over the same profile and actual prior state:
        // it can inspect metadata but cannot revive the old original claim.
        var reopened = new FileHomeCoreStateStore(Path.Combine(rig.Root, "home.json"));
        var profiles = new HomeLocalProfileIdentity(reopened, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(rig.Token) ?? throw new InvalidOperationException("No actual reopened fixture actor.");
        Assert.Equal(rig.Actor.ProfileId, actor.ProfileId);
        Assert.NotEqual(rig.Actor.AuthenticationRevision, actor.AuthenticationRevision);
        var permissions = Rig.Permissions(reopened);
        var broker = Rig.BrokerFor(profiles, permissions, actor, rig.Intent);
        var recovery = new HomeGamesHudAttachmentJournal(reopened, profiles, broker, permissions, rig.Clock);
        var actual = await recovery.ReadAsync(rig.Intent.OperationId, actor, rig.Token);
        Assert.NotNull(actual);
        Assert.Equal(rig.Intent.OperationId, actual!.Intent.OperationId);
        Assert.Equal(rig.Actor, actual.OriginalActor);
        Assert.Equal(new GamesHudRecoveryJournalCursor(0, false), actual.Cursor);
        Assert.Equal(1L, actual.Revision);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rig.Journal.BindOriginalOnceAsync(rig.Actor, rig.Capability, rig.Observation, rig.Intent, rig.Token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            recovery.BindOriginalOnceAsync(actor, rig.Capability, rig.Observation, rig.Intent, rig.Token));
        Assert.Equal(1, rig.Observer.BindsPublished);
    }

    [Theory]
    [InlineData(2)] // expired under the file store admission guard, before staging/flush
    [InlineData(4)] // expired after the actual staging flush and before replacement/publication
    public async Task ExpiryAtBothRealStoreGuardsLeavesNoVisibleBind(int expireAtCall)
    {
        await using var rig = await Rig.CreateAsync();
        rig.Clock.ExpireAt = expireAtCall;
        await Assert.ThrowsAsync<IOException>(() =>
            rig.Journal.BindOriginalOnceAsync(rig.Actor, rig.Capability, rig.Observation, rig.Intent, rig.Token));
        Assert.Null(await rig.Journal.ReadAsync(rig.Intent.OperationId, rig.Actor, rig.Token));
        Assert.Equal(0, rig.Observer.BindsPublished);
        Assert.Equal(expireAtCall, rig.Clock.Calls);
        rig.Clock.ExpireAt = int.MaxValue;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rig.Journal.BindOriginalOnceAsync(rig.Actor, rig.Capability, rig.Observation, rig.Intent, rig.Token));
    }

    [Fact]
    public async Task SameClaimDoesNotAuthorizeDifferentPackageProviderOrProject()
    {
        await using var rig = await Rig.CreateAsync();
        foreach (var changed in new[]
        {
            rig.Intent with { PackageSignatureSha256 = Sha('2') },
            rig.Intent with { ManagedBuildReceiptSha256 = Sha('3') },
            rig.Intent with { ProjectId = Guid.NewGuid() },
        })
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                rig.Journal.BindOriginalOnceAsync(rig.Actor, rig.Capability, rig.Observation, changed, rig.Token));
        }
        Assert.Null(await rig.Journal.ReadAsync(rig.Intent.OperationId, rig.Actor, rig.Token));
        Assert.Equal(0, rig.Observer.BindsPublished);
        Assert.Null(await rig.Journal.ReadAsync(Guid.NewGuid(), rig.Actor, rig.Token));
    }

    private sealed class Observer : IHomePersistedWriteObserver
    {
        internal Exception? FailNext;
        internal int BindsPublished;
        public Task OnPersistedWriteAsync(string recordId, long revision, CancellationToken token)
        {
            if (!recordId.StartsWith(HomeGamesHudAttachmentJournal.RecordType + ":", StringComparison.Ordinal)) return Task.CompletedTask;
            Assert.Equal(1L, revision);
            BindsPublished++;
            var fault = Interlocked.Exchange(ref FailNext, null);
            return fault is null ? Task.CompletedTask : Task.FromException(fault);
        }
    }

    private sealed class BoundedClock(DateTimeOffset now) : TimeProvider
    {
        internal int ExpireAt = int.MaxValue;
        internal int Calls;
        public override DateTimeOffset GetUtcNow() => ++Calls >= ExpireAt ? now.AddHours(1) : now;
    }

    private sealed class Rig : IAsyncDisposable
    {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "home-games-hud-journal-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource _time = new(TimeSpan.FromSeconds(30));
        internal CancellationToken Token => _time.Token;
        internal AuthenticatedResourceActor Actor = null!;
        internal HomeGamesHudAttachmentIntent Intent = null!;
        internal HomeResourceExecutionCapability Capability = null!;
        internal IOriginalCanonicalWriteContext Observation = null!;
        internal HomeGamesHudAttachmentJournal Journal = null!;
        internal BoundedClock Clock = null!;
        internal readonly Observer Observer = new();

        internal static HomePermissionTrustService Permissions(FileHomeCoreStateStore state) =>
            new(state, (app, action) => app == "games" && action == HomeGamesHudAttachmentJournal.Action
                ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.Elevated, false, false,
                    RequiresPerActionApproval: true) : null);

        internal static HomeResourceOperationBroker BrokerFor(HomeLocalProfileIdentity profiles,
            HomePermissionTrustService permissions, AuthenticatedResourceActor actor, HomeGamesHudAttachmentIntent intent,
            IOriginalCanonicalWriteContext? original = null)
        {
            var resource = HomeGamesHudAttachmentJournal.Scope(intent);
            return new(new ResourceAuthorizationService(profiles, [new ExactFixtureAcl(actor, resource, original)]), permissions);
        }

        internal static async Task<Rig> CreateAsync()
        {
            var rig = new Rig();
            var now = DateTimeOffset.UtcNow;
            rig.Clock = new(now);
            rig.Intent = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "saved-project-revision-1",
                Sha('a'), "Hud/Starter.cui", Sha('b'), "hud.primary", Sha('c'), Sha('d'),
                Sha('e'), Sha('f'), Sha('0'), now.AddMinutes(2),
                GamesHudAttachmentRecoveryShape.ClosedFootprint("Game.csproj", "scenes/main.tscn",
                    Sha('1'), Sha('a'), Sha('b'), Sha('c'), Sha('d'), Sha('e')).ToImmutableArray());
            Directory.CreateDirectory(rig.Root);
            var state = new FileHomeCoreStateStore(Path.Combine(rig.Root, "home.json"), rig.Observer);
            var profiles = new HomeLocalProfileIdentity(state, new OperatingSystemPrincipalSource());
            rig.Actor = await profiles.GetCurrentAsync(rig.Token) ?? throw new InvalidOperationException("No actual fixture actor.");
            var permission = Permissions(state);
            var scope = HomeGamesHudAttachmentJournal.Scope(rig.Intent);
            rig.Observation = new FixtureObservation(scope);
            var broker = BrokerFor(profiles, permission, rig.Actor, rig.Intent, rig.Observation);
            var args = HomeGamesHudAttachmentJournal.Arguments(rig.Intent);
            var submitted = await broker.AuthorizeOriginalWriteForActorAsync(rig.Actor, rig.Observation, "games",
                HomeGamesHudAttachmentJournal.Action, [scope], args,
                "Review only the synthetic HUD journal intent, not any physical project effect.", null, "hud-journal-fixture", rig.Token);
            Assert.Equal(HomePermissionRequestState.PendingApproval, submitted.Request!.State);
            Assert.True((await permission.DecideAsync(submitted.RequestId, HomeApprovalChoice.Accept, cancellationToken: rig.Token)).Succeeded);
            rig.Capability = await broker.BeginExecutionCapabilityAsync(submitted.RequestId, args, rig.Token)
                ?? throw new InvalidOperationException("No actual fixture approval.");
            Assert.Equal(HomeResourceClaimDisposition.Claimed, (await broker.ClaimExecutionObservedAsync(rig.Capability, "games",
                HomeGamesHudAttachmentJournal.Action, [scope], args, rig.Token)).Disposition);
            rig.Journal = new(state, profiles, broker, permission, rig.Clock);
            return rig;
        }

        public ValueTask DisposeAsync()
        {
            _time.Dispose();
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed record FixtureObservation(ResourceScope OriginalScope) : IOriginalCanonicalWriteContext;

    private sealed class ExactFixtureAcl(AuthenticatedResourceActor original, ResourceScope resource,
        IOriginalCanonicalWriteContext? observation) : IOriginalCanonicalWriteResolver
    {
        public string ResourceKind => resource.Kind;
        public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
            string action, ResourceScope scope) => ReferenceEquals(context, observation)
            && actor == original && action == HomeGamesHudAttachmentJournal.Action && scope == resource;
        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action,
            ResourceScope scope, CancellationToken token) => ValueTask.FromResult(Result(false, actor, scope));
        public ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
            AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token) =>
            ValueTask.FromResult(Result(IsIssuedOriginalWrite(context, actor, action, scope), actor, scope));
        private static ResourceAccessDecision Result(bool allowed, AuthenticatedResourceActor actor, ResourceScope scope)
            => new(allowed, "CONTROLLED_HUD_JOURNAL_FIXTURE", actor.ActorId, scope.Revision, actor.OrganisationId);
    }

    private static string Sha(char digit) => new(digit, 64);
}
