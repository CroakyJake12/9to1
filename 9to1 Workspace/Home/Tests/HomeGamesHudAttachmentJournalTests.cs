using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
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

    [Fact]
    public async Task FourActualHomeTransitionsDoNotAdvanceWithoutEachNativeReceipt()
    {
        await using var rig = await Rig.CreateAsync(publishFixture: true);
        var native = Assert.IsType<NativePublicationFixture>(rig.Observation);
        var terminal = await rig.Journal.PublishOriginalOnceAsync(rig.Actor, rig.Capability, rig.Observation,
            rig.Intent, native.Payload, rig.Token);
        Assert.Equal(9L, terminal.Revision);
        Assert.True(terminal.Cursor.Terminal);
        Assert.Equal(4, terminal.Receipts.Length);
        Assert.Null(terminal.Receipts[0].PreservedPreimageIdentity);
        Assert.NotNull(terminal.Receipts[2].PreservedPreimageIdentity);
        Assert.NotNull(terminal.Receipts[3].PreservedPreimageIdentity);
        Assert.Null(terminal.ArmedEffect);
        Assert.Equal(new[] { 0, 1, 2, 3 }, native.EffectOrder);
        Assert.Equal("old C# project", File.ReadAllText(native.Backup(2)));
        Assert.Equal("old scene", File.ReadAllText(native.Backup(3)));
        var refreshed = await rig.Journal.ReadAsync(rig.Intent.OperationId, rig.Actor, rig.Token);
        Assert.Equal(terminal.Revision, refreshed!.Revision);
        Assert.Equal(terminal.Receipts.ToArray(), refreshed.Receipts.ToArray());
        // A durable final file journal is insufficient if the original approval audit did not finish.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => rig.Broker.ReadCompletedGamesHudForPlayAsync(
            rig.Store, rig.Profiles, rig.Actor, rig.Intent.OperationId, rig.Token));
        var scope = rig.Intent.DescribeHomeScope();
        var completion = await rig.Broker.CompleteExecutionAsync(rig.Capability,
            new(HomePermissionRequestState.Succeeded, HomeGamesHudAttachmentIntent.CompletedOutcomeCode,
                "Exact fixture HUD approved and saved.", [new(scope.Kind, scope.Id)]), rig.Token);
        Assert.True(completion.Succeeded);
        var proof = await rig.Broker.ReadCompletedGamesHudForPlayAsync(rig.Store, rig.Profiles, rig.Actor,
            rig.Intent.OperationId, rig.Token);
        Assert.Equal("Logic/InputLoop.cs", proof.Checkpoint.Intent.RootActionScript);
        Assert.Equal(Digest("new scene"), proof.Checkpoint.Intent.Effects[3].AfterSha256);
        Assert.Equal(terminal.Receipts.ToArray(), proof.Checkpoint.Receipts.ToArray());
    }

    [Theory]
    [InlineData(2)] // Project swapped, scene still original.
    [InlineData(3)] // Scene swapped, no terminal receipt; still not active.
    public async Task LostNativeAcknowledgmentPreservesArmedRevisionAndNeverReplays(int index)
    {
        await using var rig = await Rig.CreateAsync(publishFixture: true);
        var native = Assert.IsType<NativePublicationFixture>(rig.Observation);
        native.FailAfterPhysicalIndex = index;
        await Assert.ThrowsAsync<IOException>(() => rig.Journal.PublishOriginalOnceAsync(rig.Actor, rig.Capability,
            rig.Observation, rig.Intent, native.Payload, rig.Token));
        var actual = await rig.Journal.ReadAsync(rig.Intent.OperationId, rig.Actor, rig.Token);
        Assert.Equal(index, actual!.ArmedEffect);
        Assert.Equal(2L + index * 2, actual.Revision);
        Assert.Equal(index, actual.Receipts.Length);
        Assert.False(actual.Cursor.Terminal);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => rig.Broker.ReadCompletedGamesHudForPlayAsync(
            rig.Store, rig.Profiles, rig.Actor, rig.Intent.OperationId, rig.Token));
        Assert.Equal("old C# project", File.ReadAllText(native.Backup(2)));
        if (index == 2) Assert.Equal("old scene", File.ReadAllText(native.Target(3)));
        else Assert.Equal("old scene", File.ReadAllText(native.Backup(3)));
        Assert.Equal(index + 1, native.EffectOrder.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Journal.PublishOriginalOnceAsync(rig.Actor,
            rig.Capability, rig.Observation, rig.Intent, native.Payload, rig.Token));
        Assert.Equal(index + 1, native.EffectOrder.Count);
        // A later local application open can observe same operation metadata,
        // but does not revive its old actor/claim or assume that hashes are receipts.
        var reopened = new FileHomeCoreStateStore(Path.Combine(rig.Root, "home.json"));
        var profiles = new HomeLocalProfileIdentity(reopened, new OperatingSystemPrincipalSource());
        var actor = await profiles.GetCurrentAsync(rig.Token) ?? throw new InvalidOperationException();
        var permissions = Rig.Permissions(reopened);
        var broker = Rig.BrokerFor(profiles, permissions, actor, rig.Intent);
        var recovery = new HomeGamesHudAttachmentJournal(reopened, profiles, broker, permissions, rig.Clock);
        var retained = await recovery.ReadAsync(rig.Intent.OperationId, actor, rig.Token);
        Assert.Equal(actual.ArmedEffect, retained!.ArmedEffect);
        Assert.False(retained.Cursor.Terminal);
    }

    [Fact]
    public async Task RuntimePreflightRefusalDoesNotArmAnyJournal()
    {
        await using var rig = await Rig.CreateAsync(publishFixture: true);
        var native = Assert.IsType<NativePublicationFixture>(rig.Observation);
        native.RefuseRuntime = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => rig.Journal.PublishOriginalOnceAsync(rig.Actor,
            rig.Capability, rig.Observation, rig.Intent, native.Payload, rig.Token));
        Assert.Null(await rig.Journal.ReadAsync(rig.Intent.OperationId, rig.Actor, rig.Token));
        Assert.Empty(native.EffectOrder);
        Assert.False(File.Exists(native.Target(0)));
        Assert.Equal("old C# project", File.ReadAllText(native.Target(2)));
    }

    private sealed class Observer : IHomePersistedWriteObserver
    {
        internal Exception? FailNext;
        internal int BindsPublished;
        public Task OnPersistedWriteAsync(string recordId, long revision, CancellationToken token)
        {
            if (!recordId.StartsWith(HomeGamesHudAttachmentJournal.RecordType + ":", StringComparison.Ordinal)) return Task.CompletedTask;
            if (revision != 1) return Task.CompletedTask;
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

    [Theory]
    [InlineData("pending", HomePermissionRequestState.Cancelled)]
    [InlineData("approved", HomePermissionRequestState.Cancelled)]
    [InlineData("denied", HomePermissionRequestState.Denied)]
    public async Task Withdraw_only_the_exact_unstarted_HUD_request_without_replay(string initial, HomePermissionRequestState expected)
    {
        await using var rig = await Rig.CreateAsync(publishFixture: true);
        var scope = HomeGamesHudAttachmentJournal.Scope(rig.Intent);
        var args = HomeGamesHudAttachmentJournal.Arguments(rig.Intent);
        var request = await rig.Broker.AuthorizeOriginalWriteForActorAsync(rig.Actor, rig.Observation, "games",
            HomeGamesHudAttachmentJournal.Action, [scope], args, "Review a disposable HUD request.",
            null, Guid.NewGuid().ToString("N"), rig.Token);
        Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
        if (initial != "pending")
            Assert.True((await rig.Permission.DecideAsync(request.RequestId,
                initial == "approved" ? HomeApprovalChoice.Accept : HomeApprovalChoice.Decline,
                cancellationToken: rig.Token)).Succeeded);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => rig.Broker.WithdrawUnstartedGamesHudReviewAsync(
            request.RequestId, rig.Actor, rig.Observation, rig.Intent with { OperationId = Guid.NewGuid() }, rig.Token));
        await rig.Broker.WithdrawUnstartedGamesHudReviewAsync(request.RequestId, rig.Actor, rig.Observation, rig.Intent, rig.Token);
        Assert.Equal(expected, (await rig.Broker.GetAuthorizationAsync(request.RequestId, rig.Token)).State);
        Assert.Null(await rig.Broker.BeginExecutionCapabilityAsync(request.RequestId, args, rig.Token));
        Assert.Empty((await rig.Permission.GetSnapshotAsync(cancellationToken: rig.Token)).Grants);
        Assert.Equal(HomePermissionRequestState.Executing,
            (await rig.Broker.GetAuthorizationAsync(rig.Capability.RequestId, rig.Token)).State);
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
        internal FileHomeCoreStateStore Store = null!;
        internal HomeLocalProfileIdentity Profiles = null!;
        internal HomeResourceOperationBroker Broker = null!;
        internal HomePermissionTrustService Permission = null!;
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

        internal static async Task<Rig> CreateAsync(bool publishFixture = false)
        {
            var rig = new Rig();
            var now = DateTimeOffset.UtcNow;
            rig.Clock = new(now);
            rig.Intent = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "saved-project-revision-1",
                Sha('a'), "Hud/Starter.cui", Sha('b'), "hud.primary", Sha('c'), Sha('d'),
                Sha('e'), Sha('f'), Sha('0'), now.AddMinutes(2),
                GamesHudAttachmentRecoveryShape.ClosedFootprint("Game.csproj", "scenes/main.scene",
                    Sha('1'), Sha('a'), Sha('b'), Sha('c'), Sha('d'), Sha('e')).ToImmutableArray());
            if (publishFixture)
                rig.Intent = rig.Intent with
                {
                    RootActionScript = "Logic/InputLoop.cs", RootActionScriptSha256 = Digest("explicit reviewed typed game action"),
                    Effects = GamesHudAttachmentRecoveryShape.ClosedFootprint(
                        "Game.csproj", "scenes/main.scene", Digest(NativePublicationFixture.Reviewed[0]), Digest(NativePublicationFixture.Reviewed[1]),
                        Digest("old C# project"), Digest(NativePublicationFixture.Reviewed[2]), Digest("old scene"),
                        Digest(NativePublicationFixture.Reviewed[3])).ToImmutableArray()
                };
            Directory.CreateDirectory(rig.Root);
            var state = new FileHomeCoreStateStore(Path.Combine(rig.Root, "home.json"), rig.Observer);
            var profiles = new HomeLocalProfileIdentity(state, new OperatingSystemPrincipalSource());
            rig.Actor = await profiles.GetCurrentAsync(rig.Token) ?? throw new InvalidOperationException("No actual fixture actor.");
            var permission = Permissions(state);
            var scope = HomeGamesHudAttachmentJournal.Scope(rig.Intent);
            rig.Observation = publishFixture
                ? new NativePublicationFixture(scope, rig.Intent, Path.Combine(rig.Root, "fixture-game"))
                : new FixtureObservation(scope);
            var broker = BrokerFor(profiles, permission, rig.Actor, rig.Intent, rig.Observation);
            var args = HomeGamesHudAttachmentJournal.Arguments(rig.Intent);
            var submitted = await broker.AuthorizeOriginalWriteForActorAsync(rig.Actor, rig.Observation, "games",
                HomeGamesHudAttachmentJournal.Action, [scope], args,
                "Review only the synthetic HUD journal intent, not any physical project effect.", null, "hud-journal-fixture", rig.Token);
            Assert.Equal(HomePermissionRequestState.PendingApproval, submitted.State);
            Assert.True((await permission.DecideAsync(submitted.RequestId, HomeApprovalChoice.Accept, cancellationToken: rig.Token)).Succeeded);
            rig.Capability = await broker.BeginExecutionCapabilityAsync(submitted.RequestId, args, rig.Token)
                ?? throw new InvalidOperationException("No actual fixture approval.");
            Assert.Equal(HomeResourceClaimDisposition.Claimed, (await broker.ClaimExecutionObservedAsync(rig.Capability, "games",
                HomeGamesHudAttachmentJournal.Action, [scope], args, rig.Token)).Disposition);
            rig.Journal = new(state, profiles, broker, permission, rig.Clock);
            rig.Store = state; rig.Profiles = profiles; rig.Broker = broker; rig.Permission = permission;
            return rig;
        }

        public ValueTask DisposeAsync()
        {
            _time.Dispose();
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
            return ValueTask.CompletedTask;
        }
    }

    // Controllable actual file effects for the durable protocol. This fixture's
    // resolver is intentionally not the product Files/installed-signing owner.
    private sealed class NativePublicationFixture : IHomeOriginalGamesHudReview, IHomeGamesHudNativeEffectOwner
    {
        internal static readonly string[] Reviewed = ["owned companion", "owned manifest", "new C# project", "new scene"];
        private readonly HomeGamesHudAttachmentIntent _intent;
        private readonly string _root;
        internal readonly List<int> EffectOrder = [];
        internal readonly string[] Payload = (string[])Reviewed.Clone();
        internal bool RefuseRuntime;
        internal int FailAfterPhysicalIndex = -1;
        public ResourceScope OriginalScope { get; }
        public IHomeGamesHudNativeEffectOwner NativeEffectOwner => this;

        internal NativePublicationFixture(ResourceScope scope, HomeGamesHudAttachmentIntent intent, string root)
        {
            OriginalScope = scope; _intent = intent; _root = root;
            Directory.CreateDirectory(Path.Combine(root, "Hud"));
            Directory.CreateDirectory(Path.Combine(root, "scenes"));
            File.WriteAllText(Target(2), "old C# project");
            File.WriteAllText(Target(3), "old scene");
        }

        internal string Target(int index) => Path.Combine(_root, _intent.Effects[index].Path);
        internal string Backup(int index) => Target(index) + ".exact-before";

        public Task ValidateOriginalHudRuntimeAsync(HomeGamesHudAttachmentIntent intent, IReadOnlyList<string> exactTexts, CancellationToken token)
            => RefuseRuntime ? Task.FromException(new UnauthorizedAccessException("Fixture runtime unavailable.")) : Task.CompletedTask;

        public Task<GamesHudRecoveryProgress> InspectOriginalProgressAsync(
            GamesHudRecoveryJournalCursor cursor, CancellationToken token)
            => Task.FromResult(InspectOwnedPublicationProgress(_intent.Effects, cursor));

        public GamesHudRecoveryProgress InspectOwnedPublicationProgress(IReadOnlyList<GamesHudRecoveryFileEffect> effects,
            GamesHudRecoveryJournalCursor cursor) => GamesHudAttachmentRecoveryShape.Inspect(effects, cursor,
                effects.Select((effect, index) => File.Exists(Target(index))
                    ? new GamesHudRecoveryObservedFile(effect.Path, GamesHudRecoveryObservedKind.Regular, Digest(File.ReadAllText(Target(index))))
                    : new GamesHudRecoveryObservedFile(effect.Path, GamesHudRecoveryObservedKind.Absent, null)).ToArray());

        public async Task<HomeGamesHudEffectReceipt> PublishOriginalHudEffectAsync(
            HomeGamesHudEffectPermit permit, string reviewedText, CancellationToken token)
        {
            var current = Target(permit.Index);
            var stage = current + ".fixture-stage";
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(Encoding.UTF8.GetBytes(reviewedText));
                stream.Flush(flushToDisk: true);
            }
            var result = await permit.CommitOnceAsync(this, permit.Effect.Path, Digest(reviewedText), () =>
            {
                if (permit.Effect.BeforeSha256 is null) File.Move(stage, current, overwrite: false);
                else File.Replace(stage, current, Backup(permit.Index));
                EffectOrder.Add(permit.Index);
                return new HomeGamesHudEffectReceipt(permit.Index, permit.Effect.Path, Digest(File.ReadAllText(current)), Sha('c'),
                    permit.Effect.BeforeSha256 is null ? null : Sha('d'));
            }, token);
            if (permit.Index == FailAfterPhysicalIndex) throw new IOException("Fixture lost the native receipt after the actual file effect.");
            return result;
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

    private static string Digest(string source) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    private static string Sha(char digit) => new(digit, 64);
}
