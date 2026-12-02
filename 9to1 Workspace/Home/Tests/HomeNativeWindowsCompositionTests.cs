using System.Runtime.ExceptionServices;
using System.Text.Json;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>Actual Windows OS profile, File state, process lease, Core and pipe listener.
/// No synthetic installed verifier or installed/privileged effect is supplied.</summary>
public sealed class HomeNativeWindowsCompositionTests
{
    private sealed class WindowsFactAttribute : FactAttribute
    { public WindowsFactAttribute() { if (!OperatingSystem.IsWindows()) Skip = "Requires the actual Windows kernel."; } }

    [WindowsFact]
    public Task Original_producer_starts_real_core_with_one_profile_permission_graph_and_denies_copied_callers() =>
        WithOriginalAsync(async rig =>
        {
            rig.Compose(new OperatingSystemPrincipalSource());
            var original = rig.Composition ?? throw new InvalidOperationException("The original Home producer was not acquired.");
            var start = rig.Start = original.StartOriginalAsync();
            Assert.Same(start, original.StartOriginalAsync());
            await start.WaitAsync(rig.Token);
            Assert.Same(rig.Start, original.OriginalStartTask);
            Assert.Same(original.StateStore, original.Services.GetService(typeof(IHomeCoreStateStore)));
            Assert.Same(original.Profiles, original.Services.GetService(typeof(IAuthenticatedResourceActorSource)));
            Assert.Same(original.Sessions, original.Services.GetService(typeof(IHomeCoreAuthorization)));
            Assert.Same(original.Runtime, original.Services.GetService(typeof(HomeCoreRuntime)));
            Assert.Same(original.Broker, original.Services.GetService(typeof(HomeResourceOperationBroker)));
            Assert.Same(original.Ownership, original.Services.GetService(typeof(IResourceStoreOwnershipReceiptAuthority)));
            Assert.True(HomeLocalReadComposition.IsBound(original.StateStore, original.Profiles, original.Ownership));
            Assert.False(original.InstalledPeerAdmissionConfigured);
            foreach (var id in new[] { "home.core", "home.state", "permissions.trust", "productivity.engine" })
            {
                var service = Assert.Single(original.Runtime.Current.Services, row => row.ServiceId == id);
                Assert.True(service.IsAvailable);
                Assert.Equal(HomeServiceLifecycleState.Ready, service.State);
                Assert.Equal(HomeCoreServiceCatalog.CurrentContractVersion, service.ContractVersion);
            }
            Assert.False(Assert.Single(original.Runtime.Current.Services, row => row.ServiceId == "packages").IsAvailable);
            var actor = await original.Profiles.GetCurrentAsync(rig.Token);
            Assert.NotNull(actor);
            Assert.Null(actor.AccountId);
            Assert.Null(actor.OrganisationId);
            Assert.True((await original.StateStore.ReadAsync(rig.Token)).IsSuccess);
            rig.Read = original.Api.GetServicesAsync(new("copied-observation", "test", "public-record"), rig.Token);
            var refused = await rig.Read;
            Assert.False(refused.Succeeded);
            Assert.Null(refused.Value);
            var close = rig.Close = original.CloseAndDrainAsync();
            Assert.Same(close, original.CloseAndDrainAsync());
            await close.WaitAsync(rig.Token);
            Assert.Same(close, original.OriginalCloseTask);
            Assert.True(close.IsCompletedSuccessfully);
            Assert.True((await original.StateStore.ReadAsync(rig.Token)).IsSuccess);
        });

    [WindowsFact]
    public Task Close_publishes_same_task_before_original_profile_cancellation_and_waits_held_finally() =>
        WithOriginalAsync(async rig =>
        {
            var source = rig.HeldPrincipal = new(new OperatingSystemPrincipalSource());
            rig.Compose(source);
            var original = rig.Composition ?? throw new InvalidOperationException("The original Home producer was not acquired.");
            Task? reentered = null;
            var cancellationCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            source.OnCancellation = () =>
            {
                reentered = original.CloseAndDrainAsync();
                cancellationCompleted.TrySetResult();
            };
            var start = rig.Start = original.StartOriginalAsync();
            await source.Entered.Task.WaitAsync(rig.Token);
            var close = rig.Close = original.CloseAndDrainAsync();
            await source.FinallyEntered.Task.WaitAsync(rig.Token);
            await cancellationCompleted.Task.WaitAsync(rig.Token);
            Assert.Same(close, reentered);
            Assert.Same(close, original.OriginalCloseTask);
            Assert.False(start.IsCompleted);
            Assert.False(close.IsCompleted);
            Assert.False(rig.Token.IsCancellationRequested);
            source.ReleaseFinally.TrySetResult();
            var startFailure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
            var closeFailure = await Record.ExceptionAsync(() => close);
            Assert.Same(startFailure, closeFailure);
            rig.ObserveExpected(startFailure);
            Assert.True(start.IsCompleted);
            Assert.True(close.IsCompleted);
            Assert.Same(close, original.CloseAndDrainAsync());
        });

    private sealed class SupportedProducerFactAttribute : FactAttribute
    {
        public SupportedProducerFactAttribute()
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                Skip = "Requires the actual Windows or Linux Home process-local producer.";
        }
    }

    [SupportedProducerFact]
    public Task Original_native_Home_owns_high_risk_store_import_and_requires_explicit_decline_then_accept() =>
        WithOriginalAsync(async rig =>
        {
            using var store = new OriginalLocalStoreImportCompositionControl();
            rig.Compose(new OperatingSystemPrincipalSource(), store);
            var original = rig.Composition!;
            rig.Start = original.StartOriginalAsync(); await rig.Start;
            await store.DemandManualImportAsync(original.Profiles, original.LocalStoreOwnership, original.Permissions);
        });

    [SupportedProducerFact]
    public Task Original_native_Home_refuses_duplicate_import_policy_instead_of_overriding_its_owner() =>
        WithOriginalAsync(async rig =>
        {
            using var store = new OriginalLocalStoreImportCompositionControl();
            rig.Compose(new OperatingSystemPrincipalSource(), store,
                [new OriginalLocalStoreImportCompositionControl.DuplicatePolicy()]);
            var original = rig.Composition!;
            rig.Start = original.StartOriginalAsync(); await rig.Start;
            await store.DemandDuplicatePolicyRefusedAsync(original.Profiles, original.LocalStoreOwnership, original.Permissions);
        });

    private sealed class SupportedProducerTheoryAttribute : TheoryAttribute
    {
        public SupportedProducerTheoryAttribute()
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                Skip = "Requires the actual Windows or Linux Home process-local producer.";
        }
    }

    [SupportedProducerFact]
    public Task Original_productivity_registration_captures_same_owner_graph_and_dispatches_through_sole_engine() =>
        WithOriginalAsync(async rig =>
        {
            List<string> stages = [];
            var provider = new RegistrationProvider("composition.test.flow");
            var replacement = new RegistrationProvider(provider.AppId);
            List<IHomeProductivityArtifactActionProvider> actions = [provider];
            Dictionary<Type, object> services = new() { [typeof(RegistrationProvider)] = provider };
            HomeNativeWindowsOwnerComponents? captured = null;
            HomeNativeWindowsOwnerComponents? later = null;
            rig.Compose(new OperatingSystemPrincipalSource(),
                productivity: owners =>
                {
                    stages.Add("productivity"); captured = owners;
                    return new(actions, services);
                },
                stores: _ => { stages.Add("stores"); return new([], new Dictionary<Type, object>()); },
                resolvers: _ => { stages.Add("resolvers"); return new([], new Dictionary<Type, object>()); },
                owners: sameOwners =>
                {
                    stages.Add("owners"); later = sameOwners;
                    // Later composition cannot replace the already captured dispatch table
                    // or the original registered service through caller-owned containers.
                    actions.Clear(); actions.Add(replacement);
                    services[typeof(RegistrationProvider)] = replacement;
                    return new Dictionary<Type, object>();
                });
            var original = rig.Composition!;
            Assert.Equal(new[] { "stores", "resolvers", "productivity", "owners" }, stages);
            Assert.NotNull(captured); Assert.NotNull(later);
            Assert.Same(original.StateStore, captured.StateStore);
            Assert.Same(original.Profiles, captured.Profiles);
            Assert.Same(original.Permissions, captured.Permissions);
            Assert.Same(original.Resources, captured.Resources);
            Assert.Same(original.Ownership, captured.Ownership);
            Assert.Same(original.Broker, captured.Broker);
            Assert.Equal(captured, later);
            Assert.Same(provider, original.Services.GetService(typeof(RegistrationProvider)));
            Assert.Same(original.Productivity, original.Services.GetService(typeof(HomeProductivityEngineService)));
            Assert.Same(original.Productivity.Engine, original.Services.GetService(typeof(IHomeProductivityEngine)));

            rig.Start = original.StartOriginalAsync(); await rig.Start;
            Assert.Single(original.Runtime.Current.Services, row => row.ServiceId == "productivity.engine");
            var result = await DispatchTextAsync(original, provider, rig.Token);
            Assert.False(result.Succeeded);
            Assert.Equal("CompositionProbeRefused", result.Code);
            Assert.Equal(HomeProductivityArtifactOutcome.Rejected, result.Outcome);
            Assert.Equal(1, provider.Calls); Assert.Equal(0, replacement.Calls);
            Assert.Equal("Revised unsaved text", HomeNotesSharedObjects.Read(provider.Transformed!).PlainText);
            Assert.Equal("Original text", HomeNotesSharedObjects.Read(provider.Source).PlainText);
        });

    [SupportedProducerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Missing_or_empty_productivity_registration_preserves_default_engine_and_no_artifact_owner(bool explicitEmpty) =>
        WithOriginalAsync(async rig =>
        {
            var calls = 0;
            Func<HomeNativeWindowsOwnerComponents, HomeNativeWindowsProductivityRegistrations>? configure = explicitEmpty
                ? _ => { calls++; return new([], new Dictionary<Type, object>()); }
                : null;
            rig.Compose(new OperatingSystemPrincipalSource(), productivity: configure);
            var original = rig.Composition!;
            Assert.Equal(explicitEmpty ? 1 : 0, calls);
            Assert.Same(original.Productivity.Engine, original.Services.GetService(typeof(IHomeProductivityEngine)));
            var provider = new RegistrationProvider("composition.test.unregistered");
            var result = await DispatchTextAsync(original, provider, rig.Token);
            Assert.False(result.Succeeded);
            Assert.Equal("ArtifactExecutorUnavailable", result.Code);
            Assert.Equal(0, provider.Calls);
        });

    [SupportedProducerTheory]
    [InlineData("null-list")]
    [InlineData("null-provider")]
    [InlineData("null-app")]
    [InlineData("blank-app")]
    [InlineData("duplicate-app")]
    public Task Original_productivity_registration_refuses_missing_or_ambiguous_app_owners_before_later_registration(string invalid) =>
        WithOriginalAsync(rig =>
        {
            var calls = 0; var later = false;
            IReadOnlyList<IHomeProductivityArtifactActionProvider> providers = invalid switch
            {
                "null-list" => null!,
                "null-provider" => [null!],
                "null-app" => [new RegistrationProvider(null)],
                "blank-app" => [new RegistrationProvider(" \t")],
                "duplicate-app" => [new RegistrationProvider("same.app"), new RegistrationProvider("same.app")],
                _ => throw new InvalidOperationException("Unknown fixture input.")
            };
            Assert.ThrowsAny<ArgumentException>(() => rig.Compose(new OperatingSystemPrincipalSource(),
                productivity: _ => { calls++; return new(providers, new Dictionary<Type, object>()); },
                owners: _ => { later = true; return new Dictionary<Type, object>(); }));
            Assert.Equal(1, calls); Assert.False(later);
            Assert.Null(rig.Composition);
            Assert.False(File.Exists(rig.StatePath));
            return Task.CompletedTask;
        });

    [SupportedProducerFact]
    public Task Original_productivity_registration_rejects_null_factory_result_without_creating_state() =>
        WithOriginalAsync(rig =>
        {
            var calls = 0;
            Assert.Throws<InvalidOperationException>(() => rig.Compose(new OperatingSystemPrincipalSource(),
                productivity: _ => { calls++; return null!; }));
            Assert.Equal(1, calls); Assert.Null(rig.Composition);
            Assert.False(File.Exists(rig.StatePath));
            return Task.CompletedTask;
        });

    [SupportedProducerFact]
    public Task Original_productivity_registration_retains_exact_factory_failure() =>
        WithOriginalAsync(rig =>
        {
            var cause = new IOException("Exact original productivity factory failure.");
            var calls = 0;
            var observed = Assert.Throws<IOException>(() => rig.Compose(new OperatingSystemPrincipalSource(),
                productivity: _ => { calls++; throw cause; }));
            Assert.Same(cause, observed); Assert.Equal(1, calls);
            Assert.Null(rig.Composition); Assert.False(File.Exists(rig.StatePath));
            return Task.CompletedTask;
        });

    [SupportedProducerFact]
    public Task Original_productivity_services_cannot_replace_the_original_broker() =>
        WithOriginalAsync(rig =>
        {
            Assert.Throws<InvalidOperationException>(() => rig.Compose(new OperatingSystemPrincipalSource(),
                productivity: owners => new([], new Dictionary<Type, object>
                { [typeof(HomeResourceOperationBroker)] = owners.Broker })));
            Assert.Null(rig.Composition); Assert.False(File.Exists(rig.StatePath));
            return Task.CompletedTask;
        });

    [SupportedProducerFact]
    public Task Original_productivity_dispatch_does_not_inherit_the_unrelated_registration_count_limit() =>
        WithOriginalAsync(async rig =>
        {
            // The older generic component Capture helper has a 128-item limit.
            // App dispatch must not acquire that unrelated new product ceiling.
            var providers = Enumerable.Range(0, 129).Select(index => new RegistrationProvider("composition.test.app." + index)).ToArray();
            rig.Compose(new OperatingSystemPrincipalSource(), productivity: _ => new(providers, new Dictionary<Type, object>()));
            var result = await DispatchTextAsync(rig.Composition!, providers[^1], rig.Token);
            Assert.Equal("CompositionProbeRefused", result.Code);
            Assert.Equal(1, providers[^1].Calls);
            Assert.All(providers[..^1], provider => Assert.Equal(0, provider.Calls));
        });

    private static Task<HomeProductivityActionResult> DispatchTextAsync(HomeNativeWindowsComposition original,
        RegistrationProvider provider, CancellationToken token)
    {
        var context = new HomeProductivityContext(provider.AppId, Guid.NewGuid().ToString("D"), 0,
            [provider.Source.ObjectId], new HashSet<string>(StringComparer.Ordinal) { "text.paragraph" })
        { ArtifactRevision = new(VersionId: Guid.NewGuid()) };
        var runId = Assert.Single(HomeNotesSharedObjects.Read(provider.Source).Runs).Id;
        var action = new HomeProductivityAction("text.run.text", 1, "text.paragraph", context.SelectedObjectIds,
            JsonSerializer.SerializeToElement(new { runId, text = "Revised unsaved text" }), context.Revision)
        { ExpectedArtifactRevision = context.CanonicalRevision };
        return original.Productivity.Engine.ApplyActionAsync(context, action, token).AsTask();
    }

    // An I/O-free dispatcher probe, not a Files owner or a Home execution grant.
    // It exercises the genuine shared run transformation then explicitly refuses publication.
    private sealed class RegistrationProvider(string? appId) : IHomeProductivityArtifactActionProvider
    {
        public string AppId => appId!;
        internal HomeProductivityObject Source { get; } = HomeNotesSharedObjects.Project(new NotesBlock
        { PlainText = "Original text", Runs = [new() { Text = "Original text" }] });
        internal int Calls;
        internal HomeProductivityObject? Transformed;
        public ValueTask<HomeProductivityActionResult> ApplyAsync(HomeProductivityContext context, HomeProductivityAction action,
            Func<HomeProductivityObject, HomeProductivityObject> sharedTransformation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++;
            Transformed = sharedTransformation(Source);
            return ValueTask.FromResult(new HomeProductivityActionResult(false, "CompositionProbeRefused",
                "Registration does not authorise an artifact write.", context.Revision, [])
            { ArtifactRevision = context.CanonicalRevision, Outcome = HomeProductivityArtifactOutcome.Rejected });
        }
    }

    private static async Task WithOriginalAsync(Func<OriginalRig, Task> body)
    {
        var rig = new OriginalRig();
        Exception? primary = null;
        List<Exception> cleanup = [];
        try { await body(rig); }
        catch (Exception error) { primary = error; }
        finally
        {
            try { await rig.CloseOriginalsAsync(); }
            catch (Exception error) { Add(cleanup, error); }
        }
        if (primary is not null) Add(cleanup, primary);
        if (cleanup.Count == 1) ExceptionDispatchInfo.Capture(cleanup[0]).Throw();
        if (cleanup.Count > 1) throw new AggregateException("Original Windows producer assertion and cleanup failed.", cleanup);
    }

    private sealed class OriginalRig
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "home-original-windows-producer-" + Guid.NewGuid().ToString("N"));
        private readonly HashSet<Exception> _observed = new(ReferenceEqualityComparer.Instance);
        private CancellationTokenSource? _bound;
        internal HomeNativeWindowsComposition? Composition;
        internal Task? Start;
        internal Task<HomeCoreOperationResult<IReadOnlyList<HomeServiceDescriptor>>>? Read;
        internal Task? Close;
        internal HeldPrincipal? HeldPrincipal;
        internal string StatePath => Path.Combine(_root, "Home", "home-core-state.json");
        // The owning project genuinely uses xUnit 2.9.3, which has no v3 TestContext.
        // This bound controls test observation only; the Home owner has its own process token.
        internal CancellationToken Token => (_bound ??= new CancellationTokenSource(TimeSpan.FromSeconds(30))).Token;

        internal void Compose(ITrustedHostPrincipalSource actual, IHomeLocalStoreEvidenceProvider? evidence = null,
            IHomeActionPolicySource[]? policies = null,
            Func<HomeNativeWindowsOwnerComponents, HomeNativeWindowsProductivityRegistrations>? productivity = null,
            Func<HomeNativeWindowsIdentityComponents, HomeNativeWindowsStoreRegistrations>? stores = null,
            Func<HomeNativeWindowsOwnershipComponents, HomeNativeWindowsResolverRegistrations>? resolvers = null,
            Func<HomeNativeWindowsOwnerComponents, IReadOnlyDictionary<Type, object>>? owners = null)
        {
            var token = Token;
            token.ThrowIfCancellationRequested();
            Composition = new(new FileHomeCoreStateStore(StatePath),
                actual, new OriginalPaths(_root), new("home.producer.test." + Guid.NewGuid().ToString("N")),
                originalStoreEvidence: evidence is null ? null : [evidence], originalActionPolicies: policies,
                configureOriginalStores: stores, configureOriginalResolvers: resolvers,
                configureOriginalOwners: owners, configureOriginalProductivity: productivity);
        }
        internal void ObserveExpected(Exception error) => _observed.Add(error);
        internal async Task CloseOriginalsAsync()
        {
            List<Exception> failures = [];
            HeldPrincipal?.ReleaseFinally.TrySetResult();
            try { if (Composition is not null) Close = Composition.CloseAndDrainAsync(); }
            catch (Exception error) { Add(failures, error); }
            if (Start is not null) await Settle(Start);
            if (Read is not null) await Settle(Read);
            if (Close is not null) await Settle(Close);
            try { if (Composition is not null) await Composition.DisposeAsync(); }
            catch (Exception error) { if (!_observed.Contains(error)) Add(failures, error); }
            try { _bound?.Dispose(); } catch (Exception error) { Add(failures, error); }
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (Exception error) { Add(failures, error); }
            if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count > 1) throw new AggregateException("Original Windows producer cleanup failed.", failures);
            async Task Settle(Task original)
            {
                try { await original; }
                catch (Exception error) { if (!_observed.Contains(error)) Add(failures, error); }
            }
        }
    }

    private sealed class HeldPrincipal(ITrustedHostPrincipalSource actual) : ITrustedHostPrincipalSource
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource FinallyEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseFinally = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Action? OnCancellation;
        public async ValueTask<string?> GetPrincipalAsync(CancellationToken token)
        {
            var observed = await actual.GetPrincipalAsync(token);
            using var reentry = token.Register(() => OnCancellation?.Invoke());
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); return observed; }
            finally
            {
                FinallyEntered.TrySetResult();
                await ReleaseFinally.Task;
            }
        }
    }

    private sealed class OriginalPaths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "database");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy");
    }

    private static void Add(List<Exception> failures, Exception error)
    {
        if (!failures.Any(original => ReferenceEquals(original, error))) failures.Add(error);
    }
}
