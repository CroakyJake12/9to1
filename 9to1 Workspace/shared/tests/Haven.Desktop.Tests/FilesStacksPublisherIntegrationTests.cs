using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using HavenOS.Apps.Spaces.Development;
using HavenOS.Apps.Spaces.Tasks;
using HavenOS.Apps.Stacks;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Tests;

/// <summary>
/// Genuine publisher joint: a Build project registered through the real manual
/// entry owners (Home READ + setup approvals, Files setup journal, strict Dev
/// store) must become discoverable in the real Files provider under the Stacks
/// folder, with an exact durable Stack identity, and must reopen read-only with
/// no writes before it can be attached in Spaces. Linux-only: the borrowed
/// original-source fence requires the Linux x64 owner used by these rigs.
/// </summary>
public sealed class FilesStacksPublisherIntegrationTests
{
    [LinuxFact]
    public async Task Build_project_publishes_to_Files_and_Stacks_reopens_readonly_and_attaches_in_Spaces()
    {
        var rigType = typeof(FilesDeveloperOriginalSourcePublicationTests)
            .GetNestedType("Rig", BindingFlags.NonPublic)!;
        var create = rigType.GetMethod("CreateAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var creation = (Task)create.Invoke(null, [null, true, true, true, null, true])!;
        await creation;
        var rig = creation.GetType().GetProperty("Result")!.GetValue(creation)!;
        var graph = (ServiceProvider)Get(rig, "Graph");
        var projectRoot = (string)rigType.GetField("ProjectRoot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rig)!;
        var filesRoot = Directory.GetParent(projectRoot)!.FullName;
        var savedStore = (FileDeveloperWorkspaceStore)Get(rig, "SavedStore");
        var token = TestContext.Current.CancellationToken;

        try
        {
            var authority = graph.GetRequiredService<NativeFilesWorkspaceAuthority>();
            var workspace = (await authority.GetCurrentAsync(token))!;
            var actor = workspace.Actor;
            Assert.True(workspace.Configuration.AppFolders.ContainsKey("stacks"),
                "A fresh explicit Files workspace must carry the canonical Stacks folder.");

            // 1) A genuine Build-created source folder on disk, registered through the
            //    real manual entry adapter (same owners as the production Build UI).
            const string canaryName = "PublisherCanary";
            var canaryRoot = Path.Combine(filesRoot, canaryName);
            Directory.CreateDirectory(canaryRoot);
            const string programText = "Console.WriteLine(\"PUBLISHER-CANARY\");\n";
            const string projectText = "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>\n";
            await File.WriteAllTextAsync(Path.Combine(canaryRoot, "Program.cs"), programText, token);
            await File.WriteAllTextAsync(Path.Combine(canaryRoot, "App.csproj"), projectText, token);

            var manual = NewManualAdapter(graph, savedStore);
            var operation = (Task<DeveloperProjectReference>)Keep(rig, manual.RegisterExistingFolderAsync(
                workspace.Configuration.StoreId, workspace.Configuration.AppFolders["write"].Value,
                canaryRoot, token));
            await Decide(rig, operation, HomeDeveloperProjectReadAdmissionSource.ReadAction);
            await Decide(rig, operation, HomeDeveloperProjectSetupPermissionSource.SetupAction);
            var reference = await operation;
            var canaryBefore = Snapshot(canaryRoot);

            // 2) The production publisher registers the exact Build project.
            var publisher = graph.GetRequiredService<FilesStacksPublisher>();
            var published = await publisher.RegisterExistingBuildProjectAsync(reference, actor, token);
            Assert.True(published.IsSuccess, published.Error?.Message);
            var registration = published.Value!;
            var projectId = Guid.Parse(registration.Reference.StackProjectId);
            Assert.NotEqual(Guid.Empty, projectId);
            Assert.False(registration.Reference.RegisteredExistingFolder);
            Assert.Equal(canaryName, registration.ProjectName);
            Assert.Equal(canaryBefore, Snapshot(canaryRoot));

            var stacksRootId = workspace.Configuration.AppFolders["stacks"];
            var backing = await workspace.Provider.GetAsync(registration.Reference.BackingFolderId, token);
            Assert.True(backing.IsSuccess, backing.Error?.Message);
            Assert.Equal(stacksRootId, backing.Value!.ParentId);
            Assert.Equal(canaryName, backing.Value.Name);
            Assert.Equal(actor.ActorId, backing.Value.OwnerPrincipalId);
            Assert.NotNull(registration.SourceRegistration);
            Assert.Equal(reference.ProjectId, registration.SourceRegistration!.SourceProjectId);
            Assert.Equal(registration.Reference.BackingFolderId.Value,
                registration.SourceRegistration.BackingFolderId);
            Assert.Equal(Path.Combine(workspace.Configuration.RootDirectory, "Stacks", canaryName),
                registration.PhysicalDirectory);
            Assert.True(File.Exists(Path.Combine(registration.PhysicalDirectory,
                JsonFileStackProjectStore.ManifestRelativePath)));
            Assert.True(File.Exists(Path.Combine(registration.PhysicalDirectory,
                JsonFileStackProjectStore.RootsRelativePath)));
            Assert.True(File.Exists(Path.Combine(registration.PhysicalDirectory,
                JsonFileStackProjectStore.OriginalFenceRelativePath)),
                "Registration (mutating authority) must create the writer fence exactly once.");

            // 3) The real Files provider recognises the published folder under Stacks.
            //    (The browser-surface lease leg runs in the pure-graph test below, whose
            //    canonical Files composition registers exactly one files.item resolver;
            //    this rig graph registers additional Dev resolvers for its setup owners.)
            var listed = await workspace.Provider.ListAsync(stacksRootId, new FilesSearchQuery("", Limit: 100), null, token);
            var listedRow = Assert.Single(listed.Items, item => item.Id == registration.Reference.BackingFolderId);
            Assert.Equal(canaryName, listedRow.Name);
            Assert.Equal(stacksRootId, listedRow.ParentId);

            // 4) Exact Stacks readback through the borrowed (no-write) observation.
            var stacksBefore = Snapshot(registration.PhysicalDirectory);
            var observed = await publisher.ObserveStackAsync(
                registration.Reference.BackingFolderId, actor, projectId, token);
            Assert.True(observed.IsSuccess, observed.Error?.Message);
            var observation = observed.Value!;
            Assert.Equal(projectId, observation.ProjectId);
            Assert.Equal(projectId, observation.Source.ProjectId);
            Assert.Equal(registration.MainDomainId, observation.Registration.MainDomainId);
            Assert.Equal(Encoding.UTF8.GetBytes(programText),
                observation.Source.Tree.Files["Program.cs"].Content);
            Assert.Equal(Encoding.UTF8.GetBytes(projectText),
                observation.Source.Tree.Files["App.csproj"].Content);
            var revalidated = await publisher.RevalidateObservationAsync(observation, actor, token);
            Assert.True(revalidated.IsSuccess, revalidated.Error?.Message);
            Assert.Equal(stacksBefore, Snapshot(registration.PhysicalDirectory));

            // 5) Idempotent retry: same identities, no new commit, RegisteredExistingFolder.
            var retried = await publisher.RegisterExistingBuildProjectAsync(reference, actor, token);
            Assert.True(retried.IsSuccess, retried.Error?.Message);
            Assert.Equal(registration.Reference.StackProjectId, retried.Value!.Reference.StackProjectId);
            Assert.Equal(registration.Reference.BackingFolderId, retried.Value.Reference.BackingFolderId);
            Assert.True(retried.Value.Reference.RegisteredExistingFolder);
            Assert.Equal(registration.RevisionSequence, retried.Value.RevisionSequence);

            // 6) Router contract path (current actor) re-registers the same folder.
            var routed = await publisher.CreateStackAsync(new FilesStackCreateRequest(
                registration.Reference.BackingFolderId, RegisterExistingSource: true), token);
            Assert.True(routed.IsSuccess, routed.Error?.Message);
            Assert.Equal(registration.Reference.StackProjectId, routed.Value!.StackProjectId);
            Assert.Equal(registration.Reference.BackingFolderId, routed.Value.BackingFolderId);

            // 7) Wrong actor and wrong project fail closed without any writes.
            var wrongActor = actor with { ActorId = "foreign-actor", ProfileId = Guid.NewGuid().ToString("D") };
            var drivePath = Path.Combine(filesRoot, ".9to1-files", "drive.json");
            var bindingsPath = Path.Combine(filesRoot, ".9to1-files", "bindings.json");
            var metadataBefore = new[] { drivePath, bindingsPath }
                .Select(path => (Path: path, Hash: Hash(path))).ToList();
            var stacksHashBefore = Hash(Path.Combine(registration.PhysicalDirectory,
                JsonFileStackProjectStore.ManifestRelativePath));
            Assert.False((await publisher.RegisterExistingBuildProjectAsync(reference, wrongActor, token)).IsSuccess);
            var deniedObserve = await publisher.ObserveStackAsync(
                registration.Reference.BackingFolderId, wrongActor, projectId, token);
            Assert.False(deniedObserve.IsSuccess);
            Assert.Equal(FilesErrorCode.PermissionDenied, deniedObserve.Error!.Code);
            Assert.False((await publisher.ObserveStackAsync(
                registration.Reference.BackingFolderId, actor, Guid.NewGuid(), token)).IsSuccess);
            foreach (var (path, hash) in metadataBefore) Assert.Equal(hash, Hash(path));
            Assert.Equal(stacksHashBefore, Hash(Path.Combine(registration.PhysicalDirectory,
                JsonFileStackProjectStore.ManifestRelativePath)));
            Assert.Equal(canaryBefore, Snapshot(canaryRoot));

            // 8) Spaces attach of the exact registered Build reference, then fresh reopen.
            await AssertSpacesAttachAsync(savedStore, reference, token);

            // 9) A competing genuine Stack change makes the earlier observation stale.
            var competing = new StackEngine(new JsonFileStackProjectStore(registration.PhysicalDirectory));
            await competing.OpenProjectAsync(token);
            var competingAuthor = new StackActor(actor.ActorId, new HashSet<StackCapability>
            {
                StackCapability.ViewSource, StackCapability.Contribute,
            });
            await competing.ApplyChangeAsync(registration.MainDomainId,
                new StackMutation(StackMutationKind.Upsert, "Competing.txt",
                    new StackResource(Encoding.UTF8.GetBytes("competing genuine change"))), competingAuthor, token);
            var stale = await publisher.RevalidateObservationAsync(observation, actor, token);
            Assert.False(stale.IsSuccess);
            Assert.Equal(FilesErrorCode.RevisionConflict, stale.Error!.Code);
        }
        finally
        {
            var close = rig.GetType().GetMethod("DisposeAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .Invoke(rig, null)!;
            if (close is ValueTask valueTask) await valueTask;
            else await (Task)close;
        }
    }

    [LinuxFact]
    public async Task Pure_and_generic_existing_stacks_publish_observe_and_refuse_wrong_actor()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-stacks-publisher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var home = new FileHomeCoreStateStore(Path.Combine(root, "home.json"));
        var graph = BuildGraph(home);
        try
        {
            var token = TestContext.Current.CancellationToken;
            var chosen = Path.Combine(root, "files");
            Directory.CreateDirectory(chosen);
            await graph.GetRequiredService<NativeFilesWorkspaceService>().ConfigureNewAsync(chosen,
                graph.GetRequiredService<HomeLocalStoreOwnership>(), token);
            var authority = graph.GetRequiredService<NativeFilesWorkspaceAuthority>();
            var workspace = (await authority.GetCurrentAsync(token))!;
            var actor = workspace.Actor;
            var publisher = graph.GetRequiredService<FilesStacksPublisher>();
            var stacksRoot = workspace.Configuration.AppFolders["stacks"];

            // Pure new Stack under the configured Stacks root.
            var created = await publisher.CreateStackAsync(
                new FilesStackCreateRequest(stacksRoot, RegisterExistingSource: false, "Pure Canary"), actor, token);
            Assert.True(created.IsSuccess, created.Error?.Message);
            Assert.False(created.Value!.Reference.RegisteredExistingFolder);
            var pureId = Guid.Parse(created.Value.Reference.StackProjectId);
            var pureObserved = await publisher.ObserveStackAsync(
                created.Value.Reference.BackingFolderId, actor, pureId, token);
            Assert.True(pureObserved.IsSuccess, pureObserved.Error?.Message);
            Assert.Empty(pureObserved.Value!.Source.Tree.Files);
            var pureRetry = await publisher.CreateStackAsync(
                new FilesStackCreateRequest(stacksRoot, RegisterExistingSource: false, "Pure Canary"), actor, token);
            Assert.True(pureRetry.IsSuccess, pureRetry.Error?.Message);
            Assert.Equal(created.Value.Reference, pureRetry.Value!.Reference with { RegisteredExistingFolder = false });

            // Generic existing backed folder (not a Dev project): register by folder id only.
            var genericName = "GenericSource";
            var genericPhysical = Path.Combine(chosen, genericName);
            Directory.CreateDirectory(genericPhysical);
            await File.WriteAllTextAsync(Path.Combine(genericPhysical, "note.txt"), "generic source\n", token);
            var genericFolder = HostedItemId.New();
            var now = DateTimeOffset.UtcNow;
            Assert.True((await workspace.Provider.MutateAsync(new FilesOperation(
                new FilesOperationId(Guid.NewGuid()), actor.ActorId, genericFolder, null, null, "CreateFolder",
                null, null, FilesOperationState.Pending, now, now, null, null), genericName, token)).IsSuccess);
            var profile = Guid.Parse(actor.ProfileId);
            Assert.True((await workspace.Directories.RegisterProfileAsync(
                profile, genericFolder, "test.source.canary", genericPhysical, token)).IsSuccess);
            var generic = await publisher.CreateStackAsync(
                new FilesStackCreateRequest(genericFolder, RegisterExistingSource: true), actor, token);
            Assert.True(generic.IsSuccess, generic.Error?.Message);
            Assert.Equal(Guid.Empty, generic.Value!.SourceRegistration!.SourceProjectId);
            var genericObserved = await publisher.ObserveStackAsync(
                generic.Value.Reference.BackingFolderId, actor,
                Guid.Parse(generic.Value.Reference.StackProjectId), token);
            Assert.True(genericObserved.IsSuccess, genericObserved.Error?.Message);
            Assert.Equal("generic source\n",
                Encoding.UTF8.GetString(genericObserved.Value!.Source.Tree.Files["note.txt"].Content));

            // The real Files browser recognises and reopens the published Stacks folder.
            var browser = graph.GetRequiredService<FilesNativeBrowserService>();
            var page = await browser.ListAsync(actor, stacksRoot.Value, token: token,
                expectedStoreId: workspace.Configuration.StoreId);
            var row = Assert.Single(page.Items, item => item.Id == generic.Value.Reference.BackingFolderId);
            using (var lease = await browser.ReadOriginalStacksSelectionAsync(page, row, actor, () => true, token))
            {
                Assert.Equal(generic.Value.Reference.BackingFolderId.Value, lease.Source.FolderID);
                Assert.Equal(generic.Value.PhysicalDirectory, lease.DirectoryPath);
                await lease.RevalidateAsync(token);
            }

            // Wrong actor is refused before any folder/binding/manifest write.
            var drivePath = Path.Combine(chosen, ".9to1-files", "drive.json");
            var bindingsPath = Path.Combine(chosen, ".9to1-files", "bindings.json");
            var before = new[] { Hash(drivePath), Hash(bindingsPath) };
            var wrong = await publisher.CreateStackAsync(
                new FilesStackCreateRequest(stacksRoot, RegisterExistingSource: false, "Denied Canary"),
                actor with { ActorId = "foreign", ProfileId = Guid.NewGuid().ToString("D") }, token);
            Assert.False(wrong.IsSuccess);
            Assert.Equal(FilesErrorCode.PermissionDenied, wrong.Error!.Code);
            Assert.Equal(before, new[] { Hash(drivePath), Hash(bindingsPath) });
            var children = await workspace.Provider.ListAsync(stacksRoot, new FilesSearchQuery("", Limit: 100), null, token);
            Assert.DoesNotContain(children.Items, item => item.Name == "Denied Canary");

            // Registration for a missing/foreign folder fails closed.
            Assert.False((await publisher.CreateStackAsync(
                new FilesStackCreateRequest(HostedItemId.New(), RegisterExistingSource: true), actor, token)).IsSuccess);
            Assert.False((await publisher.ObserveStackAsync(
                HostedItemId.New(), actor, null, token)).IsSuccess);
        }
        finally
        {
            await graph.DisposeAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task AssertSpacesAttachAsync(FileDeveloperWorkspaceStore savedStore,
        DeveloperProjectReference reference, CancellationToken token)
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), "9to1-stacks-spaces-" + Guid.NewGuid().ToString("N"));
        var paths = new Paths(dataRoot);
        var spaces = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
        var space = await spaces.CreateAsync("Publisher canary space", cancellationToken: token);
        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation(Guid.NewGuid(), HavenMode.Tasks, ConversationKind.Task,
            "Publisher canary task", null, null, false, false, now, now, SpaceId: space.Id);
        var conversations = new Conversations(conversation);
        var actionId = Guid.NewGuid();
        var snapshot = new TaskExecutionSnapshot(Guid.NewGuid(), conversation.Id, Guid.NewGuid(),
            "Publisher canary objective", TaskExecutionLifecycle.Suspended,
            TaskExecutionDurability.PersistedPlan, 1,
            [new(actionId, null, "Historical controlled observation", TaskPlanNodeState.Completed,
                TaskActionInterruptionPolicy.AtomicCommit, 1)
            { Acceptance = new(Guid.NewGuid(), "controlled historical observation; no physical grant", now) }],
            [], [], [], actionId, now, now)
        { PersistenceRevision = 4, CheckpointId = Guid.NewGuid() };
        var tasks = new Tasks(snapshot);
        var canonical = new TaskExecutionCoordinator(tasks, new Events());
        var tools = new RefusingTools();
        var owner = new RefusingOwner();
        var _developers = new List<DeveloperTaskWorkspaceService>();

        SpaceDevelopmentWorkspace NewSession()
        {
            var freshSpaces = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
            // The store ctor appends "workspaces" to the application-data root; the
            // metadata directory property already includes that suffix.
            var freshStore = new FileDeveloperWorkspaceStore(
                Path.GetDirectoryName(savedStore.OriginalWorkspaceMetadataDirectory)!);
            var developer = new DeveloperTaskWorkspaceService(freshStore,
                new DeveloperCanonicalWorkspaceBinding(conversations, new RefusingContainers()),
                canonical, owner, new WorkspaceToolRuntime(tools));
            _developers.Add(developer);
            return new SpaceDevelopmentWorkspace(freshSpaces,
                new SpaceTaskWorkspaceService(freshSpaces, conversations, canonical), developer);
        }

        var attached = await NewSession().AttachAsync(space.Id, space.Revision, snapshot.ContextId,
            snapshot.TaskId, snapshot.ExecutionId, reference, token);
        Assert.Equal(reference, attached.Project.Reference);
        Assert.Equal(reference, attached.Link.Project);
        Assert.Equal(snapshot.TaskId, attached.Link.TaskId);
        Assert.Equal(snapshot.ExecutionId, attached.Link.ExecutionId);

        var reopened = await NewSession().OpenAsync(space.Id, attached.ContextReferenceId, token);
        foreach (var developer in _developers) await developer.CloseAndDrainAsync();
        Assert.Equal(attached.ContextReferenceId, reopened.ContextReferenceId);
        Assert.Equal(attached.Link, reopened.Link);
        Assert.Equal(reference, reopened.Project.Reference);
        Assert.Equal(0, tools.Calls);
        Assert.Equal(0, owner.Calls);
        Assert.Equal(0, tasks.Writes);
        if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, recursive: true);
    }

    private static ServiceProvider BuildGraph(FileHomeCoreStateStore home)
    {
        var profiles = new HomeLocalProfileIdentity(home, new OperatingSystemPrincipalSource());
        var services = new ServiceCollection();
        services.AddSingleton<IHomeCoreStateStore>(home);
        services.AddSingleton(profiles);
        services.AddSingleton<IAuthenticatedResourceActorSource>(profiles);
        services.AddSingleton(new HomePermissionTrustService(home, (_, _) => null));
        services.AddSingleton<IHomeLocalStoreEvidenceSource, HomeLocalStoreEvidenceRegistry>();
        services.AddSingleton<HomeLocalStoreOwnership>();
        services.AddSingleton<IResourceStoreOwnershipAuthority, HomeResourceStoreOwnershipAuthority>();
        services.AddSingleton<ResourceAuthorizationService>();
        services.AddFilesNativeHost();
        return services.BuildServiceProvider();
    }

    private static DeveloperManualProjectEntryAdapter NewManualAdapter(IServiceProvider graph, IDeveloperWorkspaceStore store)
        => new(graph.GetRequiredService<FilesDeveloperOriginalSourceSelection>(),
            graph.GetRequiredService<IDeveloperProjectOriginalReadAdmissionSource>(),
            graph.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>(),
            graph.GetRequiredService<HomeDeveloperProjectSetupJournal>(),
            graph.GetRequiredService<IDeveloperProjectOriginalSetupPermissionSource>(),
            graph.GetRequiredService<FilesDeveloperOriginalFolderSetupProducer>(), store);

    private static object Get(object instance, string property)
        => instance.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static Task Keep(object rig, Task operation)
    {
        var method = rig.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(candidate => candidate.Name == "Keep" && !candidate.IsGenericMethod &&
                candidate.GetParameters().Length == 1 && candidate.GetParameters()[0].ParameterType == typeof(Task));
        return (Task)method.Invoke(rig, [operation])!;
    }

    private static async Task Decide(object rig, Task operation, string action)
    {
        var method = rig.GetType().GetMethod("DecideNextAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        var decision = (Task)method.Invoke(rig, [operation, action, HomeApprovalChoice.Accept])!;
        await decision;
    }

    private static string Hash(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static IReadOnlyDictionary<string, string> Snapshot(string directory)
        => Directory.GetFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(
            path => Path.GetRelativePath(directory, path), Hash, StringComparer.Ordinal);

    private sealed class LinuxFactAttribute : FactAttribute
    {
        public LinuxFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = 0)
        { if (!OperatingSystem.IsLinux()) Skip = "The borrowed Stack fence and retained Files capture owners require Linux."; }
    }

    private sealed class Tasks(TaskExecutionSnapshot current) : ITaskExecutionRepository
    {
        internal TaskExecutionSnapshot Current = current;
        internal int Writes;
        public Task<TaskExecutionSnapshot?> GetByContextAsync(Guid id, CancellationToken token) =>
            Task.FromResult<TaskExecutionSnapshot?>(Current.ContextId == id ? Current : null);
        public Task<TaskExecutionSnapshot?> GetAsync(Guid id, CancellationToken token) =>
            Task.FromResult<TaskExecutionSnapshot?>(Current.TaskId == id ? Current : null);
        public Task UpsertAsync(TaskExecutionSnapshot value, CancellationToken token)
        { Writes++; throw new NotSupportedException("Spaces attach must not write task state."); }
        public Task<IReadOnlyList<TaskExecutionSnapshot>> GetResumableAsync(CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class Conversations(Conversation current) : IConversationRepository
    {
        public Task<Conversation?> GetAsync(Guid id, CancellationToken token) =>
            Task.FromResult<Conversation?>(current.Id == id ? current : null);
        public Task<IReadOnlyList<Conversation>> GetBySpaceAsync(Guid id, int limit, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<Conversation>>([current]);
        public Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task UpsertConversationAsync(Conversation value, CancellationToken token) => throw new NotSupportedException();
        public Task AddMessageAsync(ChatMessage value, CancellationToken token) => throw new NotSupportedException();
        public Task DeleteConversationAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class RefusingContainers : IContainerRepository
    {
        public Task<IReadOnlyList<ContainerDefinition>> GetByModeAsync(HavenMode mode, CancellationToken token) => throw new NotSupportedException();
        public Task UpsertAsync(ContainerDefinition value, CancellationToken token) => throw new NotSupportedException();
        public Task<Lesson> CreateSubjectAsync(ContainerDefinition value, CancellationToken token) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task DeleteAndDetachConversationsAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<Lesson>> GetLessonsAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task UpsertLessonAsync(Lesson value, CancellationToken token) => throw new NotSupportedException();
        public Task DeleteLessonAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class RefusingTools : IWorkspaceToolService
    {
        internal int Calls;
        private Exception Refuse() { Calls++; return new NotSupportedException("No physical tools during Spaces reopening."); }
        public string ResolveWorkspacePath(string root, string relative) => throw Refuse();
        public Task<string> ReadTextAsync(string root, string relative, CancellationToken token) => throw Refuse();
        public Task WriteTextAtomicAsync(string root, string relative, string text, CancellationToken token) => throw Refuse();
        public Task<IReadOnlyList<string>> SearchFilesAsync(string root, string query, CancellationToken token) => throw Refuse();
        public Task<ProcessResult> RunProcessAsync(ProcessRequest request, CancellationToken token) => throw Refuse();
    }

    private sealed class RefusingOwner : ITaskRunToolActionOwner
    {
        internal int Calls;
        private Exception Refuse() { Calls++; return new NotSupportedException("No original tool dispatch during Spaces reopening."); }
        public bool SupportsCanonicalInvocation(ToolRuntimeKind runtime, string name) { Calls++; return false; }
        public Task<ITaskRunToolActionPreparation> PrepareOriginalAsync(TaskRunAttemptAdmission attempt, TaskExecutionSnapshot current,
            Guid actionId, OllamaToolCall call, ToolRuntimeKind runtime, PermissionMode permission, string? root, CancellationToken token) => throw Refuse();
        public Task<TaskRunToolActionResult> ExecuteOriginalAsync(ITaskRunToolActionPreparation original,
            Func<CancellationToken, Task<WorkspaceToolResult>> body, CancellationToken token) => throw Refuse();
        public ValueTask ValidateOriginalPreparationAsync(ITaskRunToolActionPreparation original, TaskExecutionSnapshot current, CancellationToken token) => throw Refuse();
        public ValueTask ValidateOriginalResultAsync(ITaskRunToolActionPreparation original, TaskRunToolActionResult result, CancellationToken token) => throw Refuse();
        public ValueTask RetireAcknowledgedOriginalAsync(ITaskRunToolActionPreparation original, TaskExecutionSnapshot current, CancellationToken token) => throw Refuse();
    }

    private sealed class Events : IExecutionEventSink
    { public bool TryPublish(ExecutionEvent value) => true; }

    private sealed record Paths(string DataDirectory) : IAppPaths
    {
        internal string SettingsPath => Path.Combine(DataDirectory, "settings.json");
        public string DatabasePath => Path.Combine(DataDirectory, "unused-test-database.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "unused-legacy-state.json");
    }
}
