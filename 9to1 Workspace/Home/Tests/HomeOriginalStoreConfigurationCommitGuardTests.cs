using System.Runtime.ExceptionServices;
using System.Text.Json;
using Haven.Application;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>Actual local Home profile, canonical Files new-store binding and Home writer.
/// The controls narrow a real owned configuration write; none creates an execution grant.</summary>
public sealed class HomeOriginalStoreConfigurationCommitGuardTests
{
    private sealed class SupportedFactAttribute : FactAttribute
    {
        public SupportedFactAttribute()
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                Skip = "Requires the actual Windows or Linux original Home producer.";
        }
    }

    [SupportedFact]
    public Task Original_guard_checks_the_same_locked_state_at_both_phases_and_commits_once() => Run(async rig =>
    {
        HomeOriginalStoreConfigurationCommitGuard guard;
        using (var borrowed = JsonDocument.Parse(rig.Configuration.Payload.GetRawText()))
            guard = await rig.Capture(rig.Configuration with { Payload = borrowed.RootElement });
        // The caller's JSON lifetime cannot erase the captured configuration fingerprint.
        var phases = new PhaseProbe(guard);
        var write = rig.Track(rig.Home.StateStore.WriteGuardedAsync(rig.Configuration,
            rig.Configuration.Revision, rig.Workspace.Actor, phases, rig.Token));
        var result = await write;
        Assert.True(result.IsSuccess, result.Failure?.Message);
        Assert.Equal(new[] { HomeStateCommitPhase.Admission, HomeStateCommitPhase.Publication }, phases.Phases);
        Assert.Same(phases.States[0], phases.States[1]);
        var saved = Assert.Single(result.State!.Records, value => value.RecordId == rig.Configuration.RecordId);
        Assert.Equal(rig.Configuration.Revision + 1, saved.Revision);
        Assert.True(JsonElement.DeepEquals(rig.Configuration.Payload, saved.Payload));
        Assert.NotEmpty(rig.Retained);
        Assert.All(rig.Retained, task => Assert.True(task.IsCompletedSuccessfully));
        var replay = await rig.Track(rig.Home.StateStore.WriteGuardedAsync(saved, saved.Revision,
            rig.Workspace.Actor, guard, rig.Token));
        AssertDenied(replay);
        Assert.Equal(saved.Revision, (await rig.CurrentConfiguration()).Revision);
    });

    [SupportedFact]
    public Task Changed_configuration_refuses_even_when_the_caller_supplies_its_latest_CAS() => Run(async rig =>
    {
        var guard = await rig.Capture();
        var newer = await rig.Rewrite(rig.Configuration);
        var write = await rig.Track(rig.Home.StateStore.WriteGuardedAsync(newer, newer.Revision,
            rig.Workspace.Actor, guard, rig.Token));
        AssertDenied(write);
        AssertSameRecord(newer, await rig.CurrentConfiguration());
    });

    [SupportedFact]
    public Task Changed_original_ownership_receipt_refuses_an_unchanged_configuration() => Run(async rig =>
    {
        var guard = await rig.Capture();
        var state = await rig.Read();
        var binding = Assert.Single(state.Records, row => row.RecordType == "home.local-store-ownership");
        var before = Assert.IsType<HomeLocalStoreBinding>(binding.Payload.Deserialize<HomeLocalStoreBinding>());
        Assert.Equal("files", before.ResourceKind);
        Assert.Equal(rig.Workspace.Configuration.StoreId.ToString("D"), before.StoreId);
        var changedReceipt = await rig.Rewrite(binding); // Same binding data, new actual Home receipt revision.
        Assert.True(JsonElement.DeepEquals(binding.Payload, changedReceipt.Payload));
        Assert.Equal(binding.Revision + 1, changedReceipt.Revision);
        AssertDenied(await rig.Track(rig.Home.StateStore.WriteGuardedAsync(rig.Configuration,
            rig.Configuration.Revision, rig.Workspace.Actor, guard, rig.Token)));
        AssertSameRecord(rig.Configuration, await rig.CurrentConfiguration());
    });

    [SupportedFact]
    public Task Changed_actual_Home_profile_refuses_the_captured_actor() => Run(async rig =>
    {
        var guard = await rig.Capture();
        var profileRecord = Assert.Single((await rig.Read()).Records, row => row.RecordId == "home.local-profile");
        var profile = Assert.IsType<HomeLocalProfile>(profileRecord.Payload.Deserialize<HomeLocalProfile>());
        await rig.Rewrite(profileRecord with { Payload = JsonSerializer.SerializeToElement(profile with { ProfileId = Guid.NewGuid() }) });
        AssertDenied(await rig.Track(rig.Home.StateStore.WriteGuardedAsync(rig.Configuration,
            rig.Configuration.Revision, rig.Workspace.Actor, guard, rig.Token)));
        AssertSameRecord(rig.Configuration, await rig.CurrentConfiguration());
    });

    [SupportedFact]
    public Task Retirement_at_final_publication_preserves_the_original_configuration() => Run(async rig =>
    {
        var guard = await rig.Capture();
        var phases = new PhaseProbe(guard, phase =>
        {
            if (phase == HomeStateCommitPhase.Publication) rig.Alive = false;
        });
        var before = await rig.Read();
        AssertDenied(await rig.Track(rig.Home.StateStore.WriteGuardedAsync(rig.Configuration,
            rig.Configuration.Revision, rig.Workspace.Actor, phases, rig.Token)));
        Assert.Equal(new[] { HomeStateCommitPhase.Admission, HomeStateCommitPhase.Publication }, phases.Phases);
        Assert.Equal(before.Revision, (await rig.Read()).Revision);
        AssertSameRecord(rig.Configuration, await rig.CurrentConfiguration());
    });

    [SupportedFact]
    public Task Retirement_during_the_actual_profile_check_joins_the_source_and_refuses_publication() => Run(async rig =>
    {
        var guard = await rig.Capture();
        rig.Principal.Arm();
        var write = rig.Track(rig.Home.StateStore.WriteGuardedAsync(rig.Configuration,
            rig.Configuration.Revision, rig.Workspace.Actor, guard, rig.Token));
        await rig.HeldTaskRetained.Task.WaitAsync(rig.Token);
        var actual = Assert.IsAssignableFrom<Task>(rig.Principal.HeldTask);
        Assert.Contains(rig.Retained, item => ReferenceEquals(item, actual));
        Assert.False(actual.IsCompleted); Assert.False(write.IsCompleted);
        rig.Alive = false;
        rig.Principal.Release.TrySetResult();
        AssertDenied(await write);
        Assert.True(actual.IsCompletedSuccessfully);
        AssertSameRecord(rig.Configuration, await rig.CurrentConfiguration());
    });

    [SupportedFact]
    public Task A_foreign_original_ownership_authority_cannot_issue_the_guard() => Run(async rig =>
    {
        var foreign = await Rig.Create();
        Exception? primary = null;
        try
        {
            var task = rig.Track(HomeOriginalStoreConfigurationCommitGuard.CaptureAsync(rig.Home.StateStore,
                rig.Home.Profiles, foreign.Home.Ownership, "files", rig.Workspace.Configuration.StoreId.ToString("D"),
                rig.Workspace.Actor, rig.Configuration, () => rig.Alive, rig.Scope, rig.Retain, rig.Token));
            var cause = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => task);
            rig.Expect(cause);
            AssertSameRecord(rig.Configuration, await rig.CurrentConfiguration());
        }
        catch (Exception error) { primary = error; }
        try { await foreign.DisposeAsync(); }
        catch (Exception cleanup) { throw primary is null ? cleanup : new AggregateException(primary, cleanup); }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
    });

    [SupportedFact]
    public Task A_copied_configuration_with_changed_content_is_refused_at_capture() => Run(async rig =>
    {
        var altered = rig.Configuration with { Payload = JsonSerializer.SerializeToElement(new { copied = "different" }) };
        var task = rig.Capture(altered);
        var cause = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => task);
        rig.Expect(cause);
        AssertSameRecord(rig.Configuration, await rig.CurrentConfiguration());
    });

    [SupportedFact]
    public Task An_original_scope_failure_retains_exact_causes_and_joins_every_acquired_task() => Run(async rig =>
    {
        var beforeCount = rig.Retained.Count;
        var cause = new IOException("Exact original setup source scope failure.");
        void RefusingScope(Action body) { body(); throw cause; }
        var task = rig.Track(HomeOriginalStoreConfigurationCommitGuard.CaptureAsync(rig.Home.StateStore,
            rig.Home.Profiles, rig.Home.Ownership, "files", rig.Workspace.Configuration.StoreId.ToString("D"),
            rig.Workspace.Actor, rig.Configuration, () => rig.Alive, RefusingScope, rig.Retain, rig.Token));
        var observed = await Record.ExceptionAsync(() => task);
        Assert.NotNull(observed);
        Assert.All(Leaves(observed), error => Assert.Same(cause, error));
        Assert.True(rig.Retained.Count > beforeCount + 1);
        Assert.All(rig.Retained, actual => Assert.True(actual.IsCompleted));
        rig.Expect(cause);
        AssertSameRecord(rig.Configuration, await rig.CurrentConfiguration());
    });

    private static void AssertSameRecord(HomeCoreStateRecord expected, HomeCoreStateRecord actual) =>
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));

    private static void AssertDenied(HomeStateWriteResult result)
    {
        Assert.False(result.IsSuccess);
        Assert.NotNull(result.Failure);
        Assert.Equal(HomeCoreErrorCode.PermissionDenied, result.Failure.Code);
    }

    private sealed class PhaseProbe(IHomeStateCommitActorGuard actual, Action<HomeStateCommitPhase>? before = null)
        : IHomeStateCommitActorGuard
    {
        internal readonly List<HomeStateCommitPhase> Phases = [];
        internal readonly List<HomeCoreStoredState> States = [];
        public ValueTask<bool> CheckAsync(HomeCoreStoredState state, AuthenticatedResourceActor actor,
            HomeStateCommitPhase phase, CancellationToken token)
        {
            Phases.Add(phase); States.Add(state); before?.Invoke(phase);
            return actual.CheckAsync(state, actor, phase, token);
        }
    }

    private static async Task Run(Func<Rig, Task> body)
    {
        var rig = await Rig.Create();
        Exception? primary = null;
        try { await body(rig); }
        catch (Exception error) { primary = error; }
        try { await rig.DisposeAsync(); }
        catch (Exception cleanup) { throw primary is null ? cleanup : new AggregateException(primary, cleanup); }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "home-original-config-guard-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource _bound = new(TimeSpan.FromSeconds(60));
        private readonly object _sync = new();
        private readonly List<Task> _tasks = [];
        private readonly HashSet<Exception> _expected = new(ReferenceEqualityComparer.Instance);
        internal readonly HeldPrincipal Principal = new(new OperatingSystemPrincipalSource());
        internal readonly TaskCompletionSource HeldTaskRetained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Alive = true;
        internal HomeNativeWindowsComposition Home = null!;
        internal NativeFilesWorkspaceService Files = null!;
        internal NativeFilesWorkspace Workspace = null!;
        internal HomeCoreStateRecord Configuration = null!;
        internal CancellationToken Token => _bound.Token;
        internal IReadOnlyList<Task> Retained { get { lock (_sync) return _tasks.ToArray(); } }
        internal void Scope(Action body) => body();
        internal void Retain(Task actual)
        {
            lock (_sync) if (!_tasks.Any(task => ReferenceEquals(task, actual))) _tasks.Add(actual);
            if (ReferenceEquals(actual, Principal.HeldTask)) HeldTaskRetained.TrySetResult();
        }
        internal Task<T> Track<T>(Task<T> actual) { Retain(actual); return actual; }
        internal void Expect(Exception cause) => _expected.Add(cause);
        internal static async Task<Rig> Create()
        {
            var rig = new Rig();
            try
            {
                rig.Home = new(new FileHomeCoreStateStore(Path.Combine(rig._root, "Home", "home.json")), rig.Principal,
                    new Paths(rig._root), new("home.config.guard." + Guid.NewGuid().ToString("N")),
                    configureOriginalStores: components =>
                    {
                        rig.Files = new(components.StateStore, components.Profiles);
                        return new([rig.Files], new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceService)] = rig.Files });
                    });
                var start = rig.Home.StartOriginalAsync(); rig.Retain(start); await start;
                var physical = Path.Combine(rig._root, "explicitly-chosen-empty-Files"); Directory.CreateDirectory(physical);
                rig.Workspace = await rig.Track(rig.Files.ConfigureNewAsync(physical, rig.Home.LocalStoreOwnership, rig.Token));
                rig.Configuration = Assert.Single((await rig.Read()).Records,
                    record => record.RecordType == "files.native-workspace");
                return rig;
            }
            catch (Exception primary)
            {
                try { await rig.DisposeAsync(); }
                catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
                throw;
            }
        }
        internal Task<HomeOriginalStoreConfigurationCommitGuard> Capture(HomeCoreStateRecord? configuration = null) =>
            Track(HomeOriginalStoreConfigurationCommitGuard.CaptureAsync(Home.StateStore, Home.Profiles, Home.Ownership,
                "files", Workspace.Configuration.StoreId.ToString("D"), Workspace.Actor, configuration ?? Configuration,
                () => Alive, Scope, Retain, Token));
        internal async Task<HomeCoreStoredState> Read()
        {
            var read = await Track(Home.StateStore.ReadAsync(Token));
            Assert.True(read.IsSuccess, read.Failure?.Message);
            return read.State!;
        }
        internal async Task<HomeCoreStateRecord> CurrentConfiguration() =>
            Assert.Single((await Read()).Records, record => record.RecordId == Configuration.RecordId);
        internal async Task<HomeCoreStateRecord> Rewrite(HomeCoreStateRecord original)
        {
            var write = await Track(Home.StateStore.WriteGuardedAsync(original, original.Revision,
                Workspace.Actor, Home.Profiles, Token));
            Assert.True(write.IsSuccess, write.Failure?.Message);
            return Assert.Single(write.State!.Records, record => record.RecordId == original.RecordId);
        }
        public async ValueTask DisposeAsync()
        {
            Alive = false; Principal.Release.TrySetResult();
            var failures = new List<Exception>();
            void Add(Exception cause)
            {
                foreach (var leaf in Leaves(cause))
                    if (!_expected.Contains(leaf) && !failures.Any(value => ReferenceEquals(value, leaf))) failures.Add(leaf);
            }
            // Joining an acquired outer task may retain its final children; sweep exact
            // new tasks until every retained original is settled before closing Home.
            var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            while (true)
            {
                var pending = Retained.Where(task => joined.Add(task)).ToArray();
                if (pending.Length == 0) break;
                foreach (var task in pending)
                    try { await task; }
                    catch (Exception error) { Add((Exception?)task.Exception ?? error); }
            }
            Task? close = null;
            try { if (Home is not null) { close = Home.CloseAndDrainAsync(); await close; } }
            catch (Exception error) { Add((Exception?)close?.Exception ?? error); }
            try { _bound.Dispose(); } catch (Exception error) { Add(error); }
            if (failures.Count == 0)
                try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
                catch (Exception error) { Add(error); }
            if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count > 1) throw new AggregateException("Original Home configuration guard tasks or cleanup failed; retained at " + _root, failures);
        }
    }

    private sealed class HeldPrincipal(ITrustedHostPrincipalSource actual) : ITrustedHostPrincipalSource
    {
        private int _hold;
        internal readonly TaskCompletionSource Captured = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<string?>? HeldTask;
        internal void Arm() => Interlocked.Exchange(ref _hold, 1);
        public ValueTask<string?> GetPrincipalAsync(CancellationToken token)
        {
            var hold = Interlocked.Exchange(ref _hold, 0) != 0;
            var observed = Read(hold, token);
            if (hold) { HeldTask = observed; Captured.TrySetResult(); }
            return new(observed);
        }
        private async Task<string?> Read(bool hold, CancellationToken token)
        {
            var value = await actual.GetPrincipalAsync(token);
            if (hold) await Release.Task.WaitAsync(token);
            return value;
        }
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root; public string DatabasePath => Path.Combine(root, "database");
        public string BrowserProfileDirectory => Path.Combine(root, "browser"); public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs"); public string LegacyStatePath => Path.Combine(root, "legacy");
    }

    private static IEnumerable<Exception> Leaves(Exception error) => error is AggregateException group
        ? group.InnerExceptions.SelectMany(Leaves) : [error];
}
