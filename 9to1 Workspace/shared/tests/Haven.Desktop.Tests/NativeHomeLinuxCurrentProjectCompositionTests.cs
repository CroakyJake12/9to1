using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Haven.Application;
using Haven.Desktop.Services;
using Haven.Infrastructure;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Haven.Desktop.Tests;

/// <summary>
/// Actual Linux native-Home registration and bootstrap controls. One genuine Home,
/// OS principal, Files authority and maintained kernel/Task registration graph are
/// used per disposable profile. No local-domain substitute, model response, Task
/// preparation, project READ, manual consent or child process is manufactured.
/// </summary>
public sealed class NativeHomeLinuxCurrentProjectCompositionTests
{
    private static bool SupportedLinux => OperatingSystem.IsLinux()
        && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    private sealed class LinuxNativeHomeFactAttribute : FactAttribute
    {
        public LinuxNativeHomeFactAttribute([CallerFilePath] string? sourceFilePath = null,
            [CallerLineNumber] int sourceLineNumber = 0) : base(sourceFilePath, sourceLineNumber)
        {
            if (!SupportedLinux) Skip = "Requires the actual supported Linux x64/arm64 Home and descriptor owners.";
        }
    }

    private sealed class LinuxNativeHomeTheoryAttribute : TheoryAttribute
    {
        public LinuxNativeHomeTheoryAttribute([CallerFilePath] string? sourceFilePath = null,
            [CallerLineNumber] int sourceLineNumber = 0) : base(sourceFilePath, sourceLineNumber)
        {
            if (!SupportedLinux) Skip = "Requires the actual supported Linux x64/arm64 Home and descriptor owners.";
        }
    }

    [LinuxNativeHomeFact]
    public Task Requested_registration_preserves_one_native_Home_and_lazy_original_journal_Files_and_consent_graph() =>
        WithRig("1", async rig =>
        {
            var maintained = rig.Services.ToArray();
            rig.RegisterProjectOwners();
            rig.AssertRegistrationHasNoIo();
            foreach (var descriptor in maintained.Where(row => row.ServiceType != typeof(SqliteTaskRunColdRecoveryJournal)))
                Assert.Contains(rig.Services, row => ReferenceEquals(row, descriptor));

            var provider = rig.CaptureProjectOwners();
            Assert.Equal(1, rig.JournalFactoryCalls);
            Assert.Equal(0, rig.ChatFactoryCalls);
            Assert.Same(rig.Home, provider.GetRequiredService<HomeNativeWindowsComposition>());
            Assert.Null(provider.GetService<HomeLocalDomainComposition>());
            Assert.Same(rig.Paths, provider.GetRequiredService<IAppPaths>());
            Assert.Same(rig.Principal, provider.GetRequiredService<ITrustedHostPrincipalSource>());
            Assert.Same(rig.Home.Profiles, provider.GetRequiredService<IAuthenticatedResourceActorSource>());
            Assert.Same(rig.Files, provider.GetRequiredService<NativeFilesWorkspaceService>());
            Assert.Same(rig.FilesAuthority, provider.GetRequiredService<NativeFilesWorkspaceAuthority>());
            Assert.Same(rig.FilesAuthority, rig.Home.Services.GetService(typeof(NativeFilesWorkspaceAuthority)));
            var components = provider.RequireOriginalWindowsHomeComponents(rig.Home);
            Assert.Same(rig.Home.Broker, components.Broker);
            Assert.Same(rig.Home.Permissions, components.Permissions);

            var journal = provider.GetRequiredService<SqliteTaskRunColdRecoveryJournal>();
            var actors = provider.GetRequiredService<HostLocalTaskActorSource>();
            Assert.Same(rig.Journal, journal);
            Assert.True(journal.HasOriginalComposition(provider.GetRequiredService<SqliteDatabase>(), rig.Paths, actors));
            Assert.Same(journal, provider.GetRequiredService<ITaskRunColdRecoveryJournal>());
            Assert.Same(journal, provider.GetRequiredService<ITaskRunColdContextAuthority>());
            Assert.Same(rig.Projects, journal.RequireOriginalProjectResourceSource());
            Assert.True(rig.Projects!.HasOriginalColdProjectComposition(journal, actors));
            Assert.Same(rig.Projects, provider.GetRequiredService<ITaskRunColdProjectResourceSource>());
            Assert.Same(rig.Projects, provider.GetRequiredService<IDeveloperOriginalCurrentProjectReadAdmissionSource>());
            Assert.Same(rig.Projects, provider.GetRequiredService<IDeveloperOriginalProjectCommandReadSource>());
            Assert.Same(rig.Selection, provider.GetRequiredService<IDeveloperOriginalCurrentProjectSelectionSource>());
            Assert.Same(rig.Native, provider.GetRequiredService<IDeveloperOriginalCurrentProjectNativeSource>());
            Assert.IsType<WorkspaceToolService>(provider.GetRequiredService<IWorkspaceToolService>());
            Assert.Same(provider.GetRequiredService<FileDeveloperWorkspaceStore>(), provider.GetRequiredService<IDeveloperWorkspaceStore>());
            Assert.Same(provider.GetRequiredService<FileDeveloperWorkspaceStore>(), provider.GetRequiredService<IDeveloperProjectOriginalWorkspaceMetadataStore>());

            foreach (var alias in new[]
            {
                typeof(IDeveloperWorkspaceTrustService), typeof(IDeveloperWorkspaceOriginalProjectExecutionTrustService),
                typeof(IDeveloperWorkspaceOriginalProjectExecutionBindingSource), typeof(IDeveloperWorkspaceOriginalExecutionBindingSource),
                typeof(IDeveloperWorkspaceOriginalExecutionScopedBindingSource), typeof(IDeveloperWorkspaceOriginalExecutionCommitBindingSource),
                typeof(IDeveloperWorkspaceOriginalExecutionPinCustodySource)
            }) Assert.Same(rig.Execution, provider.GetRequiredService(alias));
            Assert.Same(rig.ExecutionResolver, provider.GetRequiredService<FilesDeveloperOriginalCurrentProjectExecutionResolver>());
            Assert.Same(rig.ExecutionPolicy, provider.GetRequiredService<HomeDeveloperWorkspaceExecutionActionPolicySource>());
            Assert.True(rig.Execution!.IsBoundToOriginalToolOwner(provider.GetRequiredService<ITaskRunToolActionOwner>()));
            Assert.False(await rig.Execution.IsTrustedAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
            Assert.Same(rig.Consent, provider.GetRequiredService<IWorkspaceOriginalProcessStartConsentSource>());
            Assert.Same(rig.Consent, provider.GetRequiredService<Func<IWorkspaceOriginalProcessStartConsentSource>>()());
            Assert.True(provider.GetRequiredService<TaskRunPermissionAuthority>().HasOriginalColdRecoveryComposition(journal, journal));
            Assert.True(rig.Coordinator!.HasOriginalColdRecoveryComposition(journal, journal));
            Assert.Equal(NativePersonalTaskColdRecoveryConfigurationKind.ConfiguredUnverified,
                provider.GetRequiredService<NativePersonalTaskColdRecoveryHost>().ConfigurationStatus.Kind);
            Assert.Null(rig.Home.OriginalStartTask);
            rig.AssertNoProjectOrTaskPublication();
        });

    [LinuxNativeHomeFact]
    public Task Actual_Linux_bootstrap_uses_same_registered_Home_profile_and_releases_its_process_lease_after_borrowers_close() =>
        WithRig("1", async rig =>
        {
            rig.RegisterProjectOwners();
            var provider = rig.CaptureProjectOwners();
            var token = TestContext.Current.CancellationToken;
            var start = rig.Home.StartOriginalAsync();
            Assert.Same(start, rig.Home.StartOriginalAsync());
            await start.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.Same(rig.Home.Runtime, provider.GetRequiredService<HomeCoreRuntime>());
            Assert.Same(rig.Home.OriginalConsumerApi, provider.GetRequiredService<IHomeCoreApi>());
            foreach (var id in new[] { "home.core", "home.state", "permissions.trust" })
            {
                var service = Assert.Single(rig.Home.Runtime.Current.Services, row => row.ServiceId == id);
                Assert.True(service.IsAvailable);
                Assert.Equal(HomeServiceLifecycleState.Ready, service.State);
                Assert.Equal(HomeCoreServiceCatalog.CurrentContractVersion, service.ContractVersion);
            }
            var actor = await rig.Home.Profiles.GetCurrentAsync(token);
            Assert.NotNull(actor);
            Assert.Null(actor.AccountId);
            Assert.Null(actor.OrganisationId);
            Assert.False(rig.Home.InstalledPeerAdmissionConfigured);
            Assert.Empty((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: token)).PendingRequests);
            using (var competing = await HomeNativeSessionLease.TryAcquireAsync(rig.Home.Profiles, rig.Paths, token))
                Assert.Null(competing);

            var borrowers = rig.CloseBorrowersAsync();
            Assert.Same(borrowers, rig.CloseBorrowersAsync());
            await borrowers.WaitAsync(TimeSpan.FromSeconds(30), token);
            var close = rig.Home.CloseAndDrainAsync();
            Assert.Same(close, rig.Home.CloseAndDrainAsync());
            await close.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.False(Assert.Single(rig.Home.Runtime.Current.Services, row => row.ServiceId == "home.core").IsAvailable);
            using var released = await HomeNativeSessionLease.TryAcquireAsync(rig.Home.Profiles, rig.Paths, token);
            Assert.NotNull(released);
            rig.AssertNoProjectOrTaskPublication();
        });

    [LinuxNativeHomeTheory]
    [InlineData(null, NativePersonalTaskColdRecoveryConfigurationKind.Disabled)]
    [InlineData("0", NativePersonalTaskColdRecoveryConfigurationKind.Disabled)]
    [InlineData("invalid", NativePersonalTaskColdRecoveryConfigurationKind.MalformedConfiguration)]
    public Task Unrequested_configuration_refuses_without_registration_or_source_operations(string? selector,
        NativePersonalTaskColdRecoveryConfigurationKind expected) => WithRig(selector, rig =>
        {
            var before = rig.Services.ToArray();
            var error = Assert.Throws<NativePersonalTaskColdRecoverySetupRequiredException>(() =>
                rig.Services.AddHavenOwnedNativeColdProjectResources(rig.Home));
            Assert.Equal(expected, error.OriginalStatus.Kind);
            Assert.Equal(before, rig.Services.ToArray());
            Assert.DoesNotContain(rig.Services, row => row.ServiceType == typeof(HomeColdProjectReadReconciliation));
            rig.AssertRegistrationHasNoIo();
            return Task.CompletedTask;
        });

    [LinuxNativeHomeTheory]
    [InlineData(typeof(HomeNativeWindowsComposition))]
    [InlineData(typeof(FileHomeCoreStateStore))]
    [InlineData(typeof(HomeResourceOperationBroker))]
    [InlineData(typeof(NativeFilesWorkspaceAuthority))]
    public Task Foreign_lazy_Home_or_Files_alias_refuses_before_replacing_the_original_journal(Type alias) =>
        WithRig("1", rig =>
        {
            ReplaceWithUnresolvableAlias(rig.Services, alias);
            var before = rig.Services.ToArray();
            var journal = Assert.Single(before, row => row.ServiceType == typeof(SqliteTaskRunColdRecoveryJournal));
            Assert.Throws<InvalidOperationException>(() => rig.Services.AddHavenOwnedNativeColdProjectResources(rig.Home));
            Assert.Equal(before, rig.Services.ToArray());
            Assert.Same(journal, Assert.Single(rig.Services, row => row.ServiceType == typeof(SqliteTaskRunColdRecoveryJournal)));
            rig.AssertRegistrationHasNoIo();
            return Task.CompletedTask;
        });

    [LinuxNativeHomeFact]
    public Task Execution_requires_original_project_sources_before_registering_any_consent_or_trust_alias() =>
        WithRig("1", rig =>
        {
            var before = rig.Services.ToArray();
            Assert.Throws<InvalidOperationException>(() => rig.Services.AddHavenOwnedCurrentProjectExecution(
                rig.Home, rig.ExecutionResolver, rig.ExecutionPolicy));
            Assert.Equal(before, rig.Services.ToArray());
            Assert.DoesNotContain(rig.Services, row => row.ServiceType == typeof(HomeDeveloperWorkspaceExecutionConsentSource));
            Assert.DoesNotContain(rig.Services, row => row.ServiceType == typeof(IDeveloperWorkspaceTrustService));
            rig.AssertRegistrationHasNoIo();
            return Task.CompletedTask;
        });

    [LinuxNativeHomeFact]
    public Task Execution_rechecks_the_same_Home_before_publishing_its_consent_and_binding_aliases() =>
        WithRig("1", rig =>
        {
            rig.Services.AddHavenOwnedNativeColdProjectResources(rig.Home);
            ReplaceWithUnresolvableAlias(rig.Services, typeof(HomeResourceOperationBroker));
            var before = rig.Services.ToArray();
            Assert.Throws<InvalidOperationException>(() => rig.Services.AddHavenOwnedCurrentProjectExecution(
                rig.Home, rig.ExecutionResolver, rig.ExecutionPolicy));
            Assert.Equal(before, rig.Services.ToArray());
            rig.AssertRegistrationHasNoIo();
            return Task.CompletedTask;
        });

    [LinuxNativeHomeFact]
    public Task Repeated_native_project_and_execution_registration_refuses_without_replacing_existing_owners() =>
        WithRig("1", rig =>
        {
            rig.RegisterProjectOwners();
            var before = rig.Services.ToArray();
            Assert.Throws<InvalidOperationException>(() => rig.Services.AddHavenOwnedNativeColdProjectResources(rig.Home));
            Assert.Equal(before, rig.Services.ToArray());
            Assert.Throws<InvalidOperationException>(() => rig.Services.AddHavenOwnedCurrentProjectExecution(
                rig.Home, rig.ExecutionResolver, rig.ExecutionPolicy));
            Assert.Equal(before, rig.Services.ToArray());
            rig.AssertRegistrationHasNoIo();
            return Task.CompletedTask;
        });

    private static void ReplaceWithUnresolvableAlias(ServiceCollection services, Type alias)
    {
        services.Remove(Assert.Single(services, row => row.ServiceType == alias));
        // Refusal-only descriptor: it must never run and cannot supply a substitute owner.
        services.Add(ServiceDescriptor.Singleton(alias, _ => throw new InvalidOperationException("A foreign alias must not be resolved.")));
    }

    private static async Task WithRig(string? selector, Func<Rig, Task> body)
    {
        var rig = new Rig(selector);
        Exception? primary = null;
        try { await body(rig); }
        catch (Exception error) { primary = error; }
        try { await rig.CloseAsync(); }
        catch (Exception cleanup)
        {
            throw new AggregateException("Native Linux project registration or its original cleanup failed; disposable profile: " + rig.Paths.DataDirectory,
                primary is null ? [cleanup] : [primary, cleanup]);
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
    }

    private sealed class Rig
    {
        internal readonly ServiceCollection Services = new();
        internal readonly Paths Paths;
        internal readonly OperatingSystemPrincipalSource Principal = new();
        internal readonly HomeNativeWindowsComposition Home;
        internal readonly NativeFilesWorkspaceService Files;
        internal readonly NativeFilesWorkspaceAuthority FilesAuthority;
        internal readonly FilesDeveloperOriginalCurrentProjectExecutionResolver ExecutionResolver;
        internal readonly HomeDeveloperWorkspaceExecutionActionPolicySource ExecutionPolicy = new();
        internal int JournalFactoryCalls, ChatFactoryCalls;
        internal SqliteTaskRunColdRecoveryJournal? Journal;
        internal HomeColdProjectReadReconciliation? Projects;
        internal FilesDeveloperOriginalCurrentProjectSelection? Selection;
        internal IDeveloperOriginalCurrentProjectNativeSource? Native;
        internal FilesDeveloperOriginalCurrentProjectExecutionBridge? Execution;
        internal HomeDeveloperWorkspaceExecutionConsentSource? Consent;
        internal TaskExecutionCoordinator? Coordinator;
        private DeveloperTaskWorkspaceService? _development;
        private ServiceProvider? _provider;
        private Task? _borrowerClose;

        internal Rig(string? selector)
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This owning fixture requires actual Linux.");
            var root = Directory.CreateTempSubdirectory("native-home-linux-project-").FullName;
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Paths = new(root);
            var configuration = NativePersonalTaskColdRecoveryConfiguration.ParseOriginalOptIn(selector);
            var requested = configuration.OriginalStatus.Kind == NativePersonalTaskColdRecoveryConfigurationKind.RequestedUnverified;
            var projectResolver = new HomeColdProjectReadResourceResolver(() => Projects
                ?? throw new InvalidOperationException("The actual project owner is not captured."));
            ExecutionResolver = new(() => Execution ?? throw new InvalidOperationException("The actual execution owner is not captured."));
            NativeFilesWorkspaceService? files = null;
            NativeFilesWorkspaceAuthority? filesAuthority = null;
            Home = new(new FileHomeCoreStateStore(Path.Combine(root, "Home", "state.json")), Principal, Paths,
                new("9to1.home.native-linux-project-test." + Guid.NewGuid().ToString("N")),
                originalResourceResolvers: requested ? [projectResolver, ExecutionResolver] : [],
                originalActionPolicies: requested ? [new HomeColdProjectReadActionPolicySource(), ExecutionPolicy] : [],
                configureOriginalStores: identity =>
                {
                    files = new(identity.StateStore, identity.Profiles);
                    return new([files], new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceService)] = files });
                },
                configureOriginalResolvers: ownership =>
                {
                    filesAuthority = new(files!, ownership.Identity.Profiles, ownership.Ownership);
                    return new([], new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceAuthority)] = filesAuthority });
                });
            Files = files!; FilesAuthority = filesAuthority!;
            Services.AddHavenInfrastructure();
            Services.RemoveAll<IAppPaths>(); Services.AddSingleton<IAppPaths>(Paths);
            Services.AddHavenOwnedWindowsHomeDomain(Home, Paths, Principal);
            Services.AddSingleton(Files); Services.AddSingleton(FilesAuthority);
            Services.AddFilesNativeHost(); Services.AddHavenOriginalNativeDevelopment();
            Services.AddHavenOwnedNativeTaskColdRecovery(configuration);
            if (requested)
            {
                var row = Assert.Single(Services, item => item.ServiceType == typeof(SqliteTaskRunColdRecoveryJournal));
                var originalFactory = row.ImplementationFactory!;
                Services[Services.IndexOf(row)] = ServiceDescriptor.Singleton<SqliteTaskRunColdRecoveryJournal>(provider =>
                {
                    JournalFactoryCalls++;
                    return Journal = (SqliteTaskRunColdRecoveryJournal)originalFactory(provider);
                });
            }
            // Actual maintained runtime classes, left lazy until their original owner needs
            // them. These supply no generated response, Task identity or consent result.
            Services.AddSingleton<CapabilityPreflightService>();
            Services.AddSingleton<TerminalCommandActivityHub>();
            Services.AddSingleton<WorkspaceToolRuntime>(); Services.AddSingleton<ComputerToolRuntime>();
            Services.AddSingleton<ChatSessionService>(provider =>
            {
                ChatFactoryCalls++;
                return new(provider.GetRequiredService<IConversationRepository>(), provider.GetRequiredService<IProviderModelClient>(),
                    provider.GetRequiredService<CapabilityPreflightService>(), provider.GetRequiredService<IConversationSafetyService>(),
                    provider.GetRequiredService<WorkspaceToolRuntime>(), provider.GetRequiredService<ComputerToolRuntime>(),
                    taskCoordinator: provider.GetRequiredService<TaskExecutionCoordinator>(),
                    taskToolOwner: provider.GetRequiredService<ITaskRunToolActionOwner>(),
                    taskProviderContextCapture: provider.GetRequiredService<ITaskRunProviderContextCapture>(),
                    taskCloudPermissionRemediation: provider.GetRequiredService<TaskRunCloudPermissionRemediationOwner>());
            });
            Services.AddSingleton<AgentTaskRuntimeService>();
        }

        internal void RegisterProjectOwners()
        {
            Services.AddHavenOwnedNativeColdProjectResources(Home);
            Services.AddHavenOwnedCurrentProjectExecution(Home, ExecutionResolver, ExecutionPolicy);
        }

        internal ServiceProvider CaptureProjectOwners()
        {
            var provider = _provider ??= Services.BuildServiceProvider();
            Projects = provider.GetRequiredService<HomeColdProjectReadReconciliation>();
            Selection = provider.GetRequiredService<FilesDeveloperOriginalCurrentProjectSelection>();
            Native = provider.GetRequiredService<IDeveloperOriginalCurrentProjectNativeSource>();
            Execution = provider.GetRequiredService<FilesDeveloperOriginalCurrentProjectExecutionBridge>();
            Consent = provider.GetRequiredService<HomeDeveloperWorkspaceExecutionConsentSource>();
            Coordinator = provider.GetRequiredService<TaskExecutionCoordinator>();
            _development = provider.GetRequiredService<DeveloperTaskWorkspaceService>();
            return provider;
        }

        internal void AssertRegistrationHasNoIo()
        {
            Assert.Equal(0, JournalFactoryCalls); Assert.Equal(0, ChatFactoryCalls);
            Assert.Null(Home.OriginalStartTask);
            Assert.Empty(Directory.EnumerateFiles(Paths.DataDirectory, "*", SearchOption.AllDirectories));
        }

        internal void AssertNoProjectOrTaskPublication()
        {
            Assert.False(File.Exists(Paths.DatabasePath));
            Assert.False(File.Exists(Path.Combine(Paths.DataDirectory, ".task-recovery-auth.v1")));
            Assert.False(Directory.Exists(Path.Combine(Paths.DataDirectory, "Dev")));
        }

        internal Task CloseBorrowersAsync() => _borrowerClose ??= CloseBorrowersCoreAsync();

        private async Task CloseBorrowersCoreAsync()
        {
            var errors = new List<Exception>();
            void Request(Action request) { try { request(); } catch (Exception error) { errors.Add(error); } }
            async Task Settle(Func<Task> acquire)
            {
                Task? actual = null;
                try { actual = acquire(); await actual; }
                catch (Exception error) { errors.Add(actual?.Exception ?? error); }
            }
            if (Coordinator is not null)
            {
                try
                {
                    var canonical = _provider!.GetRequiredService<TaskRunCanonicalProcessRetirementOwner>();
                    Request(canonical.RequestOriginalProcessRetirement);
                    await Settle(canonical.CloseAndSuspendOriginalProducersAsync);
                }
                catch (Exception error) { errors.Add(error); }
            }
            if (_development is not null)
            {
                Request(_development.RequestRetirement);
                await Settle(_development.CloseAndDrainAsync);
            }
            if (Execution is not null) Request(Execution.RequestOriginalExecutionRetirement);
            if (Consent is not null) Request(Consent.RequestOriginalExecutionRetirement);
            if (Execution is not null) await Settle(Execution.CloseAndDrainOriginalExecutionAsync);
            if (Consent is not null) await Settle(Consent.CloseAndDrainOriginalExecutionsAsync);
            if (Projects is not null) Request(Projects.RequestOriginalRetirement);
            if (Selection is not null) Request(Selection.RequestOriginalCurrentProjectRetirement);
            if (Native is not null) Request(Native.RequestOriginalRetirement);
            if (Projects is not null) await Settle(Projects.CloseAndDrainOriginalAsync);
            if (Selection is not null) await Settle(Selection.CloseAndDrainOriginalCurrentProjectsAsync);
            if (Native is not null) await Settle(Native.CloseAndDrainOriginalAsync);
            if (errors.Count != 0) throw new AggregateException("Actual native project borrower retirement failed.", errors);
        }

        internal async Task CloseAsync()
        {
            var errors = new List<Exception>();
            async Task Settle(Func<Task> acquire)
            {
                Task? actual = null;
                try { actual = acquire(); await actual; }
                catch (Exception error) { errors.Add(actual?.Exception ?? error); }
            }
            await Settle(CloseBorrowersAsync);
            await Settle(Home.CloseAndDrainAsync);
            if (_provider is not null) await Settle(() => _provider.DisposeAsync().AsTask());
            if (errors.Count != 0) throw new AggregateException("Original Linux composition cleanup did not settle cleanly.", errors);
            Directory.Delete(Paths.DataDirectory, recursive: true);
        }
    }

    private sealed record Paths(string DataDirectory) : IAppPaths
    {
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "BrowserProfile");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "Attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "Logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
    }
}
