using System.Runtime.ExceptionServices;
using Haven.Application;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Xunit;
namespace Haven.Infrastructure.Tests;

// Real Home store/profile/approval/claim/audit; synthetic configured Files selector and principal.
// These controls neither enumerate source files nor claim installed application/kernel authority.
public sealed partial class HomeDeveloperProjectReadAdmissionTests
{
    [Fact] public Task A_public_selection_cannot_acquire_the_configured_original_read() => Run(async rig =>
    {
        var actual = rig.Own(rig.Reads.AcquireOriginalAsync(new Selection(), default));
        var error = await Assert.ThrowsAsync<AggregateException>(() => actual); rig.Expected.Add(actual); rig.ExpectedClose = true;
        Assert.Contains(Leaves(error), x => x is UnauthorizedAccessException); Assert.Equal(0, rig.Selections.Validations);
        Assert.Empty((await rig.Own(rig.Permissions.GetSnapshotAsync())).PendingRequests);
    });
    [Fact] public Task Pending_Home_read_approval_performs_no_manifest_or_finite_read() => Run(async rig =>
    {
        var actual = rig.Own(rig.Reads.AcquireOriginalAsync(rig.Selections.Original, default));
        try
        {
            var pending = await rig.Pending(); Assert.Equal(HomePermissionRequestState.PendingApproval, pending.State);
            Assert.Equal(HomeDeveloperProjectReadAdmissionSource.ReadAction, pending.Scope.ActionName);
            var actor = (await rig.Own(rig.Profiles.GetCurrentAsync(default).AsTask()))!;
            Assert.False((await rig.Own(rig.Permissions.DecideRegisteredProjectReadTrustAsync(pending.RequestId,
                actor, Assert.Single(pending.Scope.Objects).ObjectId, RequestDigest(pending)))).Succeeded);
            Assert.False(actual.IsCompleted); Assert.Equal(0, rig.FiniteReads);
        }
        finally
        {
            rig.Expected.Add(actual); rig.ExpectedClose = true; rig.Reads.RequestOriginalReadRetirement();
            try { await actual; } catch { _ = actual.Exception; }
        }
    });
    [Fact] public Task Actual_Accept_admits_only_the_same_read_and_retains_the_exact_raw_task() => Run(async rig =>
    {
        var read = await rig.Accept(); await rig.Own(rig.Reads.ValidateOriginalAsync(rig.Selections.Original, read, default));
        var original = Task.FromResult("full original source string");
        var actual = read.RunOriginalRead(() => { rig.FiniteReads++; return original; }, default); _ = rig.Own(actual);
        Assert.Same(original, actual); Assert.Equal("full original source string", await actual); Assert.Equal(1, rig.FiniteReads);
        var close = rig.Own(rig.Reads.CloseAndDrainOriginalReadsAsync()); Assert.Same(close, rig.Reads.CloseAndDrainOriginalReadsAsync()); await close;
        Assert.True(close.IsCompletedSuccessfully); Assert.Throws<ObjectDisposedException>(() => { _ = rig.Reads.AcquireOriginalAsync(rig.Selections.Original, default); });
    });
    [Fact] public Task Held_raw_read_is_joined_and_faulted_OCE_siblings_survive_original_close() => Run(async rig =>
    {
        var read = await rig.Accept(); await rig.Own(read.RevalidateOriginalAsync(default));
        var raw = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new OperationCanceledException("actual raw READ Task is faulted"); var second = new IOException("independent source read cause");
        var actual = rig.Own(read.RunOriginalRead(() => raw.Task, default)); Task? close = null;
        try
        {
            rig.Reads.RequestOriginalReadRetirement(); close = rig.Own(rig.Reads.CloseAndDrainOriginalReadsAsync());
            Assert.Same(raw.Task, actual); Assert.False(close.IsCompleted);
        }
        finally
        {
            raw.TrySetException([first, second]); rig.Expected.Add(actual); rig.ExpectedClose = true;
            try { await actual; } catch { _ = actual.Exception; }
            if (close is not null) { var error = await Assert.ThrowsAsync<AggregateException>(() => close); rig.Expected.Add(close); Assert.Contains(first, Leaves(error)); Assert.Contains(second, Leaves(error)); }
        }
        Assert.True(actual.IsFaulted); Assert.NotNull(close); Assert.True(close.IsFaulted);
    });
    [Fact] public Task Restored_execution_context_source_callback_cannot_join_its_own_read_owner() => Run(async rig =>
    {
        var previous = ExecutionContext.Capture(); Assert.NotNull(previous); var read = await rig.Accept();
        var entered = 0;
        rig.Selections.OnValidate = () => ExecutionContext.Run(previous!, _ =>
        {
            entered++; Assert.Throws<InvalidOperationException>(() => { _ = rig.Reads.CloseAndDrainOriginalReadsAsync(); });
        }, null);
        await rig.Own(read.RevalidateOriginalAsync(default)); Assert.True(entered > 0);
        rig.Selections.OnValidate = null;
    });
    [Fact] public Task Real_Home_caller_revocation_blocks_the_next_finite_source_read() => Run(async rig =>
    {
        var read = await rig.Accept(); await rig.Own(read.RevalidateOriginalAsync(default));
        var actor = await rig.Own(rig.Profiles.GetCurrentAsync(default).AsTask()); Assert.NotNull(actor);
        Assert.True((await rig.Own(rig.Permissions.BlockCallerAsync(actor!.ActorId))).Succeeded);
        var validation = rig.Own(read.RevalidateOriginalAsync(default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => validation); rig.Expected.Add(validation); rig.ExpectedClose = true;
        Assert.Throws<UnauthorizedAccessException>((Action)(() => { _ = rig.Own(read.RunOriginalRead(() => { rig.FiniteReads++; return Task.CompletedTask; }, default)); }));
        Assert.Equal(0, rig.FiniteReads);
    });
    [Fact] public Task Registered_READ_refuses_a_detached_descriptor_before_Home_review() => Run(async rig =>
    {
        var actor = (await rig.Own(rig.Profiles.GetCurrentAsync(default).AsTask()))!;
        var selection = rig.Selections.MakeRegistered(actor, new string('a', 64));
        var noPrompt = rig.Own(rig.Reads.AcquireOriginalRegisteredProjectReadAsync(selection, new Descriptor(actor),
            default, (_, _) => throw new InvalidOperationException("The unissued descriptor must not present a review.")));
        rig.Expected.Add(noPrompt); rig.ExpectedClose = true;
        var error = await Assert.ThrowsAsync<AggregateException>(() => noPrompt);
        Assert.Contains(Leaves(error), x => x is UnauthorizedAccessException);
        Assert.Empty((await rig.Own(rig.Permissions.GetSnapshotAsync())).PendingRequests);
        Assert.Equal(0, rig.FiniteReads);
    });

    [Fact] public Task Registered_READ_trust_reuses_only_the_exact_project_and_once_stays_once() => Run(async rig =>
    {
        var actor = (await rig.Own(rig.Profiles.GetCurrentAsync(default).AsTask()))!;
        var fingerprint = new string('a', 64);
        var otherFingerprint = new string('b', 64);
        var first = Start(fingerprint);
        var request = await rig.Pending();
        Assert.Equal(HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction, request.Scope.ActionName);
        Assert.Equal(fingerprint, Assert.Single(request.Scope.Objects).ObjectId);
        Assert.Equal("/home/test/Documents/Project", request.Impact.ChangePreview);
        Assert.Equal(0, rig.FiniteReads);
        Assert.False(first.Task.IsCompleted);
        Assert.True((await rig.Own(rig.Permissions.MarkAlwaysTrustWarningShownAsync(request.RequestId))).Succeeded);
        Assert.False((await rig.Own(rig.Permissions.DecideAsync(request.RequestId, HomeApprovalChoice.AcceptAndAlwaysTrust, true))).Succeeded);
        request = await rig.Pending();
        var digest = RequestDigest(request);
        Assert.False((await rig.Own(rig.Permissions.DecideRegisteredProjectReadTrustAsync(request.RequestId, actor, fingerprint, digest))).Succeeded);
        Assert.True((await rig.Own(rig.Permissions.AcknowledgePromptDisplayedAsync(request.RequestId, digest))).Succeeded);
        Assert.False((await rig.Own(rig.Permissions.DecideRegisteredProjectReadTrustAsync(request.RequestId, actor, otherFingerprint, digest))).Succeeded);
        Assert.False((await rig.Own(rig.Permissions.DecideRegisteredProjectReadTrustAsync(request.RequestId,
            actor with { AuthenticationRevision = "different-profile-revision" }, fingerprint, digest))).Succeeded);
        Assert.False((await rig.Own(rig.Permissions.DecideRegisteredProjectReadTrustAsync(request.RequestId, actor, fingerprint, "stale"))).Succeeded);
        Assert.True((await rig.Own(rig.Permissions.DecideRegisteredProjectReadTrustAsync(request.RequestId, actor, fingerprint, digest))).Succeeded);
        await Finish(first);

        var next = Start(fingerprint);
        Assert.NotEqual(rig.Selections.GetOriginalReadScopes(first.Selection)[0].Id,
                        rig.Selections.GetOriginalReadScopes(next.Selection)[0].Id);
        await Finish(next);
        var grant = Assert.Single((await rig.Own(rig.Permissions.GetSnapshotAsync())).Grants);

        // Reload the same persisted device profile with a new process/session
        // challenge: the same folder gets a fresh nonce and canonical READ claim.
        var restartedProfiles = new HomeLocalProfileIdentity(rig.Store, new Principal());
        var restartedActor = (await rig.Own(restartedProfiles.GetCurrentAsync(default).AsTask()))!;
        Assert.Equal(actor.ProfileId, restartedActor.ProfileId);
        Assert.NotEqual(actor.AuthenticationRevision, restartedActor.AuthenticationRevision);
        HomeDeveloperProjectReadAdmissionSource? restarted = null;
        var restartedBroker = new HomeResourceOperationBroker(
            new ResourceAuthorizationService(restartedProfiles, [new Resolver(() => restarted!)]), rig.Permissions);
        restarted = new(rig.Store, restartedProfiles, restartedBroker, rig.Permissions, () => rig.Selections);
        await using (restarted)
        {
            var selection = rig.Selections.MakeRegistered(restartedActor, fingerprint);
            var actual = rig.Own(restarted.AcquireOriginalRegisteredProjectReadAsync(selection,
                rig.Selections.GetOriginalRegisteredDescriptor(selection), default,
                (_, _) => throw new InvalidOperationException("The same folder should not prompt after restart.")));
            await using var reopened = await actual.WaitAsync(TimeSpan.FromSeconds(12));
            await reopened.RevalidateOriginalAsync(default);
            await reopened.RunOriginalRead(() => Task.CompletedTask, default);
        }
        Assert.Single((await rig.Own(rig.Permissions.GetSnapshotAsync())).Grants);

        var different = Start(otherFingerprint);
        var differentRequest = await rig.Pending();
        Assert.Equal(otherFingerprint, Assert.Single(differentRequest.Scope.Objects).ObjectId);
        Assert.False(different.Task.IsCompleted);
        Assert.True((await rig.Own(rig.Permissions.DecideAsync(differentRequest.RequestId, HomeApprovalChoice.Accept))).Succeeded);
        await Finish(different);

        var sameOnceScope = Start(otherFingerprint);
        var onceAgain = await rig.Pending();
        Assert.False(sameOnceScope.Task.IsCompleted);
        Assert.True((await rig.Own(rig.Permissions.DecideAsync(onceAgain.RequestId, HomeApprovalChoice.Accept))).Succeeded);
        await Finish(sameOnceScope);

        Assert.True((await rig.Own(rig.Permissions.RevokeGrantAsync(grant.GrantId))).Succeeded);
        var afterRevoke = Start(fingerprint);
        var revoked = await rig.Pending();
        Assert.False(afterRevoke.Task.IsCompleted);
        Assert.True((await rig.Own(rig.Permissions.DecideAsync(revoked.RequestId, HomeApprovalChoice.Accept))).Succeeded);
        await Finish(afterRevoke);
        Assert.Equal(5, rig.FiniteReads);

        (Selection Selection, Task<IDeveloperProjectOriginalReadAdmission> Task) Start(string revision)
        {
            var selection = rig.Selections.MakeRegistered(actor, revision);
            var descriptor = rig.Selections.GetOriginalRegisteredDescriptor(selection);
            return (selection, rig.Own(rig.Reads.AcquireOriginalRegisteredProjectReadAsync(selection,
                descriptor, default, (_, _) => Task.CompletedTask)));
        }

        async Task Finish((Selection Selection, Task<IDeveloperProjectOriginalReadAdmission> Task) capture)
        {
            var read = await capture.Task.WaitAsync(TimeSpan.FromSeconds(12));
            await rig.Own(rig.Reads.ValidateOriginalAsync(capture.Selection, read, default));
            Assert.False((await rig.Reads.EvaluateAsync(actor, "dev.project.source.edit",
                rig.Selections.GetOriginalReadScopes(capture.Selection)[0], default)).Allowed);
            await read.RunOriginalRead(() => { rig.FiniteReads++; return Task.CompletedTask; }, default);
            await read.DisposeAsync();
        }
    });

    private static string RequestDigest(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest request) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(request)));

    private static IEnumerable<Exception> Leaves(Exception value) => value is AggregateException group ? group.InnerExceptions.SelectMany(Leaves) : [value];
    private static async Task Run(Func<Rig, Task> body)
    {
        var rig = new Rig(); var failures = new List<Exception>();
        try { await body(rig); } catch (Exception cause) { failures.Add(cause); }
        try { await rig.Reads.CloseAndDrainOriginalReadsAsync(); } catch (Exception cause) { if (!rig.ExpectedClose) failures.Add(cause); }
        foreach (var original in rig.Originals)
            try { await original; } catch (Exception cause) { if (!rig.Expected.Contains(original)) failures.Add(cause); _ = original.Exception; }
        try { Directory.Delete(rig.Root, true); } catch (Exception cause) { failures.Add(cause); }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count != 0) throw new AggregateException("Actual Home READ control or owned cleanup failed.", failures);
    }
    private sealed class Rig
    {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "haven-dev-read-" + Guid.NewGuid().ToString("N"));
        internal readonly FileHomeCoreStateStore Store; internal readonly HomeLocalProfileIdentity Profiles;
        internal readonly HomePermissionTrustService Permissions; internal readonly HomeDeveloperProjectReadAdmissionSource Reads;
        internal readonly Selections Selections = new(); internal readonly List<Task> Originals = [];
        internal readonly HashSet<Task> Expected = new(ReferenceEqualityComparer.Instance);
        internal bool ExpectedClose; internal int FiniteReads;
        internal Rig()
        {
            Directory.CreateDirectory(Root); Store = new(Path.Combine(Root, "home.json")); Profiles = new(Store, new Principal());
            var policy = new HomeDeveloperProjectReadActionPolicySource(); Permissions = new(Store, policy.TryGet);
            HomeDeveloperProjectReadAdmissionSource? actual = null;
            var broker = new HomeResourceOperationBroker(new ResourceAuthorizationService(Profiles, [new Resolver(() => actual!)]), Permissions);
            Reads = actual = new(Store, Profiles, broker, Permissions, () => Selections);
        }
        internal T Own<T>(T actual) where T : Task { Originals.Add(actual); return actual; }
        internal async Task<HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest> Pending()
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline)
            {
                var snapshot = await Own(Permissions.GetSnapshotAsync());
                var request = snapshot.PendingRequests.SingleOrDefault(); if (request is not null) return request;
                await Task.Delay(10);
            }
            throw new TimeoutException("Actual Home READ review was not published.");
        }
        internal async Task<IDeveloperProjectOriginalReadAdmission> Accept()
        {
            var original = Own(Reads.AcquireOriginalAsync(Selections.Original, default)); var request = await Pending();
            Assert.True((await Own(Permissions.DecideAsync(request.RequestId, HomeApprovalChoice.Accept))).Succeeded);
            return await original;
        }
    }
    private sealed class Principal : ITrustedHostPrincipalSource
    { public ValueTask<string?> GetPrincipalAsync(CancellationToken token) => ValueTask.FromResult<string?>("synthetic-device-local-dev-read-principal"); }
    private sealed class Selection : IDeveloperProjectOriginalReadSelection { }
    private sealed class Selections : IDeveloperProjectOriginalPhysicalReadSelectionSource,
        IDeveloperOriginalRegisteredProjectSelectionSource
    {
        internal readonly Selection Original = new(); internal int Validations; internal Action? OnValidate;
        internal Task? OriginalValidation;
        private readonly ResourceScope _scope = new("dev.project.source", "synthetic-configured-selection", "original-config-revision", ResourceAccess.Read);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<IDeveloperProjectOriginalReadSelection,
            (Descriptor Descriptor, ResourceScope Scope)> _registered = new();
        public bool IsIssuedOriginal(IDeveloperProjectOriginalReadSelection same) =>
            ReferenceEquals(same, Original) || _registered.ContainsKey(same);
        public Selection MakeRegistered(AuthenticatedResourceActor actor, string revision)
        {
            var result = new Selection();
            var descriptor = new Descriptor(actor);
            var id = $"dev-project-source:{descriptor.WorkspaceId:D}:{descriptor.ProjectId:D}:{descriptor.RootId:D}:{Guid.NewGuid():D}";
            Assert.True(_registered.TryAdd(result, (descriptor, new("dev.project.source", id, revision, ResourceAccess.Read))));
            return result;
        }
        public IDeveloperOriginalRegisteredProjectDescriptor GetOriginalRegisteredDescriptor(IDeveloperProjectOriginalReadSelection same)
            => _registered[same].Descriptor;
        public bool IsIssuedOriginalRegisteredDescriptor(IDeveloperProjectOriginalReadSelection same, IDeveloperOriginalRegisteredProjectDescriptor descriptor)
            => _registered.TryGetValue(same, out var row) && ReferenceEquals(row.Descriptor, descriptor);
        public bool HasOriginalRegisteredReadTrustIdentity(IDeveloperProjectOriginalReadSelection same,
            IDeveloperOriginalRegisteredProjectDescriptor descriptor) => IsIssuedOriginalRegisteredDescriptor(same, descriptor);
        public void DemandExternalOriginalRegisteredJoin() { }
        public Task RevalidateOriginalRegisteredWithinSourceAsync(IDeveloperProjectOriginalReadSelection same,
            AuthenticatedResourceActor actor, Action<Action> scope, Action<Task> retain, CancellationToken token)
            => RevalidateOriginalAsync(same, actor, token);
        public void DemandExternalOriginalReadSelectionJoin() { }
        public string? GetOriginalProjectPathForReview(IDeveloperProjectOriginalReadSelection same) =>
            _registered.TryGetValue(same, out var registered) ? registered.Descriptor.RegisteredProjectRoot : null;
        public bool IsIssuedOriginalPhysicalBinding(IDeveloperProjectOriginalReadSelection selection, IDeveloperProjectOriginalPhysicalSelection physical) => false;
        public IReadOnlyList<ResourceScope> GetOriginalReadScopes(IDeveloperProjectOriginalReadSelection same)
            => ReferenceEquals(same, Original) ? [_scope] :
                _registered.TryGetValue(same, out var row) ? [row.Scope] : throw new UnauthorizedAccessException();
        public Task RevalidateOriginalAsync(IDeveloperProjectOriginalReadSelection same, AuthenticatedResourceActor actor, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); if (!IsIssuedOriginal(same)) throw new UnauthorizedAccessException();
            Validations++; OnValidate?.Invoke(); return OriginalValidation ?? Task.CompletedTask;
        }
    }
    private sealed class Descriptor(AuthenticatedResourceActor actor) : IDeveloperOriginalRegisteredProjectDescriptor
    {
        public IDeveloperProjectOriginalWorkspaceMetadataStore OriginalStore => throw new NotSupportedException();
        public Guid WorkspaceId { get; } = new("068c5752-7941-4dac-a25b-aff97edf833e");
        public Guid ProjectId { get; } = new("95671e69-4dd7-44c3-9460-ef3a705a9f57");
        public Guid RootId { get; } = new("b6fcc8ff-5842-45cb-9c3d-2adf7c2e346b");
        public long WorkspaceRevision => 1;
        public long ProjectRevision => 1;
        public string? RepositoryBindingId => null;
        public string ExactProjectReferenceJson => "{}";
        public AuthenticatedResourceActor OriginalActor => actor;
        public string ConfiguredFilesRoot => "/home/test/Documents";
        public string RegisteredProjectRoot => "/home/test/Documents/Project";
        public string OriginalRegistrationStatePath => "/home/test/Documents/registration.json";
        public string OriginalRegistrationStateJson => "{}";
        public string OriginalSelectedRegistrationJson => "{}";
        public string? ExpectedWorkspaceDocumentSha256 => null;
        public string? ExpectedRegisteredRootFingerprint => null;
    }
    private sealed class Resolver(Func<HomeDeveloperProjectReadAdmissionSource> source) : ICanonicalResourceAccessResolver
    {
        public string ResourceKind => "dev.project.source";
        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token)
            => source().EvaluateAsync(actor, action, scope, token);
    }
}
