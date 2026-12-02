using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Infrastructure;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Haven.Desktop.Tests;

/// <summary>
/// Disposable qualification host over the maintained native Home, Files, setup,
/// project-input, model-routing and canonical Task owners. This is not an installed
/// application startup witness. It never substitutes a provider, actor, grant,
/// source capture, task producer or acknowledgement.
/// </summary>
internal sealed class GamesNativeProjectTaskComposition
{
    private readonly List<Exception> _retained = [];
    private readonly object _closeGate = new();
    private ServiceProvider? _provider;
    private HomeNativeWindowsComposition? _home;
    private NativeFilesWorkspaceService? _files;
    private Task? _close;
    private HomeDeveloperProjectReadAdmissionSource? _reads;
    private HomeDeveloperProjectEditAdmissionSource? _edits;
    private HomeDeveloperProjectSetupJournal? _setupJournal;
    private HomeDeveloperProjectSetupPermissionSource? _setupPermissions;
    private FilesDeveloperOriginalSourceSelection? _selections;
    private IDeveloperProjectOriginalPhysicalCaptureSource? _physical;
    private FilesDeveloperOriginalSetupScopeSource? _scopes;
    private FilesDeveloperOriginalFolderSetupProducer? _steps;
    private FileDeveloperWorkspaceStore? _workspaces;
    private HomeColdProjectReadReconciliation? _projects;
    private FilesDeveloperOriginalCurrentProjectSelection? _currentProjects;
    private IDeveloperOriginalCurrentProjectNativeSource? _currentNative;
    private FilesDeveloperOriginalCurrentProjectExecutionBridge? _execution;
    private HomeDeveloperWorkspaceExecutionConsentSource? _consent;
    private DeveloperTaskWorkspaceService? _development;
    private FilesNativeBrowserService? _filesBrowser;
    private TaskRunCanonicalProcessRetirementOwner? _canonical;
    private HomeNativeApprovalWindowOwner? _approvals;
    private ManagedDulcheRuntimeService? _managed;
    private ModelProviderRegistry? _models;

    internal sealed record Paths(string DataDirectory) : IAppPaths
    {
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "BrowserProfile");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "Attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "Logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
    }

    internal Paths AppPaths { get; }
    internal HomeNativeWindowsComposition Home => _home ?? throw new InvalidOperationException("The original native Home is not captured.");
    internal NativeFilesWorkspaceService Files => _files ?? throw new InvalidOperationException("The original Files store owner is not captured.");
    internal ServiceProvider Provider => _provider ?? throw new InvalidOperationException("The actual native provider has not been captured.");
    internal HomeNativeApprovalWindowOwner Approvals => _approvals ?? throw new InvalidOperationException("The actual Home review owner has not been captured.");
    internal AuthenticatedResourceActor? Actor { get; private set; }
    internal string? SelectedReviewRequest { get; private set; }
    internal List<string> PresentedReviewRequests { get; } = [];

    internal GamesNativeProjectTaskComposition(string newProfileDirectory)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This qualification host requires Linux native Home and X11.");
        if (!Path.IsPathFullyQualified(newProfileDirectory) || Directory.Exists(newProfileDirectory))
            throw new InvalidOperationException("Select a new, exclusively owned absolute qualification profile directory.");
        Directory.CreateDirectory(newProfileDirectory);
        File.SetUnixFileMode(newProfileDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        AppPaths = new(Path.GetFullPath(newProfileDirectory));
    }

    private void ConfigureOriginalServices()
    {
        if (_home is not null || _provider is not null) throw new InvalidOperationException("Configure the original fixture once.");
        var principal = new OperatingSystemPrincipalSource();
        var readResolver = new HomeDeveloperProjectReadResourceResolver(() => _reads
            ?? throw new InvalidOperationException("Capture the original project READ owner before use."));
        var editResolver = new HomeDeveloperProjectEditResourceResolver(() => _edits
            ?? throw new InvalidOperationException("Capture the original project EDIT owner before use."));
        var destinationResolver = new FilesDeveloperOriginalSetupDestinationResolver(() => _scopes
            ?? throw new InvalidOperationException("Capture the original Files setup scope before use."));
        var projectResolver = new HomeColdProjectReadResourceResolver(() => _projects
            ?? throw new InvalidOperationException("Capture the original canonical project-input owner before use."));
        var executionResolver = new FilesDeveloperOriginalCurrentProjectExecutionResolver(() => _execution
            ?? throw new InvalidOperationException("Capture the original current-project execution owner before use."));
        var readPolicy = new HomeDeveloperProjectReadActionPolicySource();
        var editPolicy = new HomeDeveloperProjectEditActionPolicySource();
        var setupPolicy = new HomeDeveloperProjectSetupActionPolicySource();
        var executionPolicy = new HomeDeveloperWorkspaceExecutionActionPolicySource();
        NativeFilesWorkspaceService? files = null;
        NativeFilesWorkspaceAuthority? authority = null;
        FilesArtifactResourceResolver? artifacts = null;
        _home = new(new FileHomeCoreStateStore(Path.Combine(AppPaths.DataDirectory, "Home", "state.json")),
            principal, AppPaths, new("9to1.home.native-games-agent-fixture." + Guid.NewGuid().ToString("N")),
            originalResourceResolvers: [readResolver, editResolver, destinationResolver, projectResolver, executionResolver],
            originalActionPolicies: [readPolicy, editPolicy, setupPolicy, new HomeColdProjectReadActionPolicySource(), executionPolicy],
            configureOriginalStores: identity =>
            {
                files = new(identity.StateStore, identity.Profiles);
                return new([files], new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceService)] = files });
            },
            configureOriginalResolvers: ownership =>
            {
                authority = new(files!, ownership.Identity.Profiles, ownership.Ownership);
                artifacts = new(authority);
                return new([artifacts], new Dictionary<Type, object>
                {
                    [typeof(NativeFilesWorkspaceAuthority)] = authority,
                    [typeof(FilesArtifactResourceResolver)] = artifacts
                });
            });
        _files = files!;
        var services = new ServiceCollection();
        services.AddHavenInfrastructure();
        services.AddHavenPlannerInfrastructure();
        services.RemoveAll<IAppPaths>(); services.AddSingleton<IAppPaths>(AppPaths);
        services.AddHavenOwnedWindowsHomeDomain(Home, AppPaths, principal);
        services.AddSingleton(Files); services.AddSingleton(authority!); services.AddSingleton(artifacts!);
        services.AddFilesNativeHost();
        // Explicit fixture opt-in, not an environment mutation or a recovery-ready claim.
        services.AddHavenOwnedNativeTaskColdRecovery(NativePersonalTaskColdRecoveryConfiguration.ParseOriginalOptIn("1"));
        services.AddHavenOwnedDeveloperSourceReads(Home,
            provider => provider.GetRequiredService<FilesDeveloperOriginalSourceSelection>(), readResolver, readPolicy, PresentReviewAsync);
        services.AddHavenOwnedDeveloperSourceEdits(Home,
            provider => provider.GetRequiredService<IDeveloperProjectOriginalEditScopeSource>(), editResolver, editPolicy, PresentReviewAsync);
        services.AddHavenOwnedDeveloperSetups(Home,
            provider => provider.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>(),
            provider => provider.GetRequiredService<FilesDeveloperOriginalSourceSelection>(),
            _ => _steps ?? throw new InvalidOperationException("The actual Files setup producer is not captured."), setupPolicy);
        services.AddFilesOriginalDeveloperSetups(destinationResolver, provider =>
            (provider.GetRequiredService<IWorkspaceToolService>() as WorkspaceToolService
                ?? throw new InvalidOperationException("The actual maintained workspace kernel is required."))
            .CreateOriginalDeveloperCaptureSource(provider.GetRequiredService<HomeDeveloperProjectReadAdmissionSource>(),
                () => _selections ?? throw new InvalidOperationException("The actual source selection owner is not captured."),
                () => _setupPermissions ?? throw new InvalidOperationException("The actual setup permission owner is not captured."),
                () => _workspaces ?? throw new InvalidOperationException("The actual workspace store is not captured."),
                () => _steps ?? throw new InvalidOperationException("The actual Files setup outcome owner is not captured."),
                provider.GetRequiredService<HomeDeveloperProjectEditAdmissionSource>()),
            provider => provider.GetRequiredService<HomeDeveloperProjectSetupJournal>(),
            provider => provider.GetRequiredService<HomeDeveloperProjectReadAdmissionSource>(),
            provider => provider.GetRequiredService<HomeDeveloperProjectSetupPermissionSource>(),
            provider => provider.GetRequiredService<FileDeveloperWorkspaceStore>());
        services.AddHavenOriginalNativeDevelopment();
        services.AddHavenOwnedNativeColdProjectResources(Home);
        services.AddHavenOwnedCurrentProjectExecution(Home, executionResolver, executionPolicy);
        services.AddHavenOriginalTaskExecutionServices();
        services.AddSingleton<HomeNativeApprovalWindowOwner>(provider =>
        {
            _ = provider.RequireOriginalWindowsHomeComponents(Home);
            return _approvals = new(Home.Runtime, Home.Profiles, Home.Permissions);
        });
        _provider = services.BuildServiceProvider();
    }

    internal async Task StartAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        // Retain every acquired dependency before the first startup await, including
        // failures: CloseAsync still joins independently acquired siblings.
        try
        {
            ConfigureOriginalServices();
            _reads = Provider.GetRequiredService<HomeDeveloperProjectReadAdmissionSource>();
            _edits = Provider.GetRequiredService<HomeDeveloperProjectEditAdmissionSource>();
            _setupJournal = Provider.GetRequiredService<HomeDeveloperProjectSetupJournal>();
            _setupPermissions = Provider.GetRequiredService<HomeDeveloperProjectSetupPermissionSource>();
            _selections = Provider.GetRequiredService<FilesDeveloperOriginalSourceSelection>();
            _physical = Provider.GetRequiredService<IDeveloperProjectOriginalPhysicalCaptureSource>();
            _scopes = Provider.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>();
            _steps = Provider.GetRequiredService<FilesDeveloperOriginalFolderSetupProducer>();
            _workspaces = Provider.GetRequiredService<FileDeveloperWorkspaceStore>();
            _projects = Provider.GetRequiredService<HomeColdProjectReadReconciliation>();
            _currentProjects = Provider.GetRequiredService<FilesDeveloperOriginalCurrentProjectSelection>();
            _currentNative = Provider.GetRequiredService<IDeveloperOriginalCurrentProjectNativeSource>();
            _execution = Provider.GetRequiredService<FilesDeveloperOriginalCurrentProjectExecutionBridge>();
            _consent = Provider.GetRequiredService<HomeDeveloperWorkspaceExecutionConsentSource>();
            _canonical = Provider.GetRequiredService<TaskRunCanonicalProcessRetirementOwner>();
            _development = Provider.GetRequiredService<DeveloperTaskWorkspaceService>();
            _filesBrowser = Provider.GetRequiredService<FilesNativeBrowserService>();
            _managed = Provider.GetRequiredService<ManagedDulcheRuntimeService>();
            _models = Provider.GetRequiredService<IModelProviderRegistry>() as ModelProviderRegistry
                ?? throw new InvalidOperationException("The maintained original model registry is required.");
            _approvals = Provider.GetRequiredService<HomeNativeApprovalWindowOwner>();
            WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(Provider, Home);
            await Provider.GetRequiredService<IAppDatabase>().InitializeAsync(token);
            await Provider.GetRequiredService<ModeSeedService>().SeedBuiltInModesAsync(token);
            await Home.StartOriginalAsync();
            token.ThrowIfCancellationRequested();
            Actor = await Home.Profiles.GetCurrentAsync(token)
                ?? throw new UnauthorizedAccessException("The real operating-system Home profile is unavailable.");
            var spaces = await Provider.GetRequiredService<SpaceRegistry>().GetAllAsync(cancellationToken: token);
            if (!spaces.Any(space => space.Id == SpaceRegistry.TasksSpaceId)
                || !spaces.Any(space => space.Id == SpaceRegistry.ChatSpaceId))
                throw new InvalidOperationException("The maintained built-in Chat and Tasks Spaces were not seeded.");
            var owners = GamesOriginalProjectTaskOwners.Inspect(Provider, Home);
            if (owners.Owners is null) throw new InvalidOperationException(owners.Message);
            owners.Owners.DemandSame();
        }
        catch (Exception error) { _retained.Add(error); throw; }
    }

    internal async Task ConfigureNewFilesAsync(string emptyStoreDirectory, CancellationToken token)
    {
        if (Directory.Exists(emptyStoreDirectory)) throw new InvalidOperationException("The fixture Files store must be a new directory.");
        Directory.CreateDirectory(emptyStoreDirectory);
        _ = await Files.ConfigureNewAsync(emptyStoreDirectory, Home.LocalStoreOwnership, token);
        var acknowledged = await Files.GetConfigurationAsync(token)
            ?? throw new InvalidOperationException("The actual Files setup returned no acknowledged configuration.");
        if (!acknowledged.AppFolders.TryGetValue("write", out var destination) || destination.Value == Guid.Empty)
            throw new InvalidOperationException("The actual Files setup did not create its canonical write destination.");
    }

    internal async Task ConfigureLocalMetadataAsync(string providerId, string endpoint, CancellationToken token)
    {
        // This is the normal configuration producer, restricted to this new profile.
        // It never probes, loads or contacts the selected provider/model.
        var registry = Provider.GetRequiredService<IModelProviderRegistry>();
        var source = registry.GetRequired(providerId);
        if (!source.IsLocal || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || !uri.IsLoopback
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidDataException("Select the real local provider and an explicit credential-free loopback endpoint.");
        if (providerId == StrataLoopbackModelProvider.ProviderId && !StrataLoopbackModelProvider.IsAllowedEndpoint(endpoint))
            throw new InvalidDataException("The maintained Strata provider requires its admitted literal-loopback /v1 endpoint.");
        var normalized = uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/";
        if (providerId == "ollama")
        {
            var actualTransport = Environment.GetEnvironmentVariable("OLLAMA_HOST")?.Trim();
            if (string.IsNullOrWhiteSpace(actualTransport)) actualTransport = "http://127.0.0.1:11434/";
            if (!Uri.TryCreate(actualTransport, UriKind.Absolute, out var transport)
                || transport.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/" != normalized)
                throw new InvalidDataException("Ollama's actual preconfigured transport differs from the requested endpoint; this fixture does not change OLLAMA_HOST.");
        }
        var configuration = new ProviderConfiguration(source.Id, source.Kind, source.DisplayName, normalized,
            IsEnabled: true, IsLocal: true, AllowCloudFallback: false,
            Metadata: new Dictionary<string, string>(), UpdatedAt: DateTimeOffset.UtcNow);
        var store = Provider.GetRequiredService<IProviderConfigurationStore>();
        foreach (var other in await store.GetAllAsync(token))
            if (!string.Equals(other.Id, source.Id, StringComparison.OrdinalIgnoreCase) && other.IsEnabled)
                await store.UpsertAsync(other with { IsEnabled = false, AllowCloudFallback = false }, token);
        await store.UpsertAsync(configuration, token);
        var actual = await store.GetAsync(source.Id, token);
        if (!ReferenceEquals(source, registry.GetRequired(source.Id)) || actual is null
            || actual.Id != configuration.Id || actual.Kind != configuration.Kind || actual.Endpoint != normalized
            || !actual.IsEnabled || !actual.IsLocal || actual.AllowCloudFallback)
            throw new InvalidOperationException("The original local-provider metadata readback changed.");
        if ((await store.GetAllAsync(token)).Any(item => item.IsEnabled && item.Id != source.Id))
            throw new InvalidOperationException("An unrelated provider remains enabled in the disposable profile.");
    }

    private Task PresentReviewAsync(string requestId, CancellationToken token) =>
        Dispatcher.UIThread.InvokeAsync<Task>(() =>
        {
            token.ThrowIfCancellationRequested();
            if (!Approvals.IsBoundToOriginalComposition(Home))
                throw new UnauthorizedAccessException("The Home review owner changed.");
            SelectedReviewRequest = requestId;
            PresentedReviewRequests.Add(requestId);
            return Approvals.OpenOriginalAsync(requestId, token);
        }, DispatcherPriority.Normal, token).GetTask().Unwrap();

    internal Task CloseAsync()
    {
        TaskCompletionSource? publish = null;
        Task original;
        lock (_closeGate)
        {
            if (_close is null)
            {
                publish = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _close = CloseCoreAsync(publish.Task);
            }
            original = _close;
        }
        publish?.SetResult();
        return original;
    }

    private async Task CloseCoreAsync(Task published)
    {
        // Publish the one close before any request can invoke an owner callback.
        // There is no caller cancellation of an acquired original cleanup task.
        await published;
        var failures = new List<Exception>(_retained);
        var retirementFailures = new List<Exception>();
        var acquisitionUnknown = false;

        void Retain(Exception error)
        {
            if (!retirementFailures.Any(prior => ReferenceEquals(prior, error))) retirementFailures.Add(error);
            if (!failures.Any(prior => ReferenceEquals(prior, error))) failures.Add(error);
        }
        void Request(Action request)
        {
            try { request(); }
            catch (Exception error) { Retain(error); }
        }
        void Capture(string owner, Func<Task> acquire, List<Task> cohort)
        {
            try
            {
                var original = acquire()
                    ?? throw new InvalidOperationException(owner + " returned no original cleanup task.");
                cohort.Add(original);
            }
            catch (Exception error)
            {
                acquisitionUnknown = true;
                Retain(error);
                Retain(new InvalidOperationException(owner + " cleanup acquisition is unknown; its borrowed dependencies remain alive."));
            }
        }
        async Task JoinAll(IEnumerable<Task> cohort)
        {
            foreach (var original in cohort.Distinct<Task>(ReferenceEqualityComparer.Instance))
            {
                try { await original; }
                catch (Exception error)
                {
                    // Preserve the actual fault payload, including faulted Tasks carrying
                    // an OperationCanceledException. Do not normalize that as a clean stop.
                    if (original.Exception is { } aggregate)
                        foreach (var cause in aggregate.InnerExceptions) Retain(cause);
                    else Retain(error);
                }
            }
        }
        void ThrowRetained()
        {
            if (failures.Count != 0)
                throw new AggregateException("Native Games task fixture cleanup retained original failures.", failures);
        }

        // Games closes its exact observation borrower first. This host owns only the
        // resulting private composition. Seal canonical producer admission before
        // requesting every independent upper owner, then capture all real closes
        // before waiting on any one that may need another owner's stop to settle.
        if (_canonical is not null) Request(_canonical.RequestOriginalProcessRetirement);
        if (_development is not null) Request(_development.RequestRetirement);
        var files = _filesBrowser is null ? null : new FilesDeveloperOriginalRetirementAdapter(_filesBrowser);
        if (files is not null) Request(files.RequestRetirement);
        if (_managed is not null) Request(_managed.RequestStop);
        if (_setupPermissions is not null) Request(_setupPermissions.RequestOriginalSetupRetirement);
        if (_execution is not null) Request(_execution.RequestOriginalExecutionRetirement);
        if (_consent is not null) Request(_consent.RequestOriginalExecutionRetirement);

        var completions = new List<Task>();
        if (_canonical is not null) Capture("Canonical Task producers", _canonical.CloseAndSuspendOriginalProducersAsync, completions);
        if (_development is not null) Capture("Development", _development.CloseAndDrainAsync, completions);
        if (files is not null) Capture("Files browser", files.CloseAndDrainAsync, completions);
        if (_managed is not null) Capture("Managed model runtime", _managed.CloseAndDrainAsync, completions);
        if (_models is not null) Capture("Original model catalogues", _models.CloseOriginalCataloguesAndDrainAsync, completions);
        if (_setupPermissions is not null) Capture("Setup permission completions", _setupPermissions.CloseAndDrainOriginalSetupsAsync, completions);
        if (_execution is not null) Capture("Current-project execution", _execution.CloseAndDrainOriginalExecutionAsync, completions);
        if (_consent is not null) Capture("Execution consent completions", _consent.CloseAndDrainOriginalExecutionsAsync, completions);
        await JoinAll(completions);

        // Completed faulted originals still have to be reported, but their siblings
        // and dependencies can now drain. A missing original is different: it gives
        // no evidence that completion/audit stopped using the borrowed issuers.
        if (!acquisitionUnknown)
        {
            if (_steps is not null) Request(_steps.RequestOriginalFolderSetupRetirement);
            if (_scopes is not null) Request(_scopes.RequestOriginalSetupScopeRetirement);
            if (_selections is not null) Request(_selections.RequestOriginalSelectionRetirement);
            if (_physical is not null) Request(_physical.RequestOriginalCaptureRetirement);
            if (_setupJournal is not null) Request(_setupJournal.RequestRetirement);
            if (_reads is not null) Request(_reads.RequestOriginalReadRetirement);
            if (_projects is not null) Request(_projects.RequestOriginalRetirement);
            if (_currentProjects is not null) Request(_currentProjects.RequestOriginalCurrentProjectRetirement);
            if (_currentNative is not null) Request(_currentNative.RequestOriginalRetirement);

            var dependencies = new List<Task>();
            if (_steps is not null) Capture("Files setup producer", _steps.CloseAndDrainOriginalFolderSetupsAsync, dependencies);
            if (_scopes is not null) Capture("Files setup scopes", _scopes.CloseAndDrainOriginalSetupScopesAsync, dependencies);
            if (_selections is not null) Capture("Files source selections", _selections.CloseAndDrainOriginalSelectionsAsync, dependencies);
            if (_physical is not null) Capture("Native source capture", _physical.CloseAndDrainOriginalCapturesAsync, dependencies);
            if (_setupJournal is not null) Capture("Setup journal", _setupJournal.CloseAndDrainAsync, dependencies);
            if (_reads is not null) Capture("Project READ", _reads.CloseAndDrainOriginalReadsAsync, dependencies);
            if (_edits is not null) Capture("Project EDIT", _edits.CloseAndDrainOriginalEditsAsync, dependencies);
            if (_projects is not null) Capture("Original project inputs", _projects.CloseAndDrainOriginalAsync, dependencies);
            if (_currentProjects is not null) Capture("Current-project selections", _currentProjects.CloseAndDrainOriginalCurrentProjectsAsync, dependencies);
            if (_currentNative is not null) Capture("Current-project native source", _currentNative.CloseAndDrainOriginalAsync, dependencies);
            await JoinAll(dependencies);
        }

        // The real native review surface is an independently owned borrower too.
        // Closing it makes no permission decision and never releases Home early.
        var reviews = new List<Task>();
        if (_approvals is not null)
        {
            Request(_approvals.RequestRetirement);
            Capture("Home review windows", _approvals.CloseAndDrainAsync, reviews);
        }
        await JoinAll(reviews);
        if (acquisitionUnknown || retirementFailures.Count != 0)
        {
            ThrowRetained();
            return;
        }

        // Only healthy, actually joined borrowers permit Home retirement. Its
        // provider is retained if Home's original close fails or is unavailable.
        var home = new List<Task>();
        if (_home is not null) Capture("Native Home", _home.CloseAndDrainAsync, home);
        await JoinAll(home);
        if (acquisitionUnknown || retirementFailures.Count != 0)
        {
            ThrowRetained();
            return;
        }
        var provider = new List<Task>();
        var ownedProvider = _provider;
        if (ownedProvider is not null) Capture("Private service provider", () => ownedProvider.DisposeAsync().AsTask(), provider);
        await JoinAll(provider);
        ThrowRetained();
    }
}
