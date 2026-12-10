using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>Real first-use setup in the unchanged nine-app Files workspace (including the canonical Stacks folder). A retained
/// source can refuse or delay an actual Home task; it never supplies a grant, directory
/// registration or successful provider result. These cases establish no restart inode
/// continuity, visible Flow route or permission to adopt an unregistered directory.</summary>
public sealed class NativeFilesFlowFolderSetupTests
{
    private static readonly string[] OriginalApps = ["boards", "canvas", "games", "media", "picture", "present", "sites", "stacks", "write"];
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public sealed class OriginalSetupFactAttribute : FactAttribute
    {
        public OriginalSetupFactAttribute()
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                Skip = "Requires the actual Windows or Linux original Home/Files owners.";
        }
    }
    public sealed class OriginalSetupTheoryAttribute : TheoryAttribute
    {
        public OriginalSetupTheoryAttribute()
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                Skip = "Requires the actual Windows or Linux original Home/Files owners.";
        }
    }
    public sealed class LinuxSetupFactAttribute : FactAttribute
    {
        public LinuxSetupFactAttribute()
        {
            if (!OperatingSystem.IsLinux())
                Skip = "Linux permits renaming a directory whose original handle remains held; Windows exclusion is tested by the physical owner.";
        }
    }

    [OriginalSetupFact]
    public Task First_use_adds_only_Flow_to_the_genuine_eight_app_map_and_an_exact_ready_retry_has_no_effect() => Run(async rig =>
    {
        var before = await rig.SnapshotAsync();
        var ready = await rig.StartSetup();
        await AssertReadyAsync(rig, ready, before);
        var committed = await rig.SnapshotAsync();
        var repeated = await rig.StartSetup(ready);
        Assert.Same(ready, repeated);
        AssertSnapshotSame(committed, await rig.SnapshotAsync());
        Assert.All(rig.Retained, task => Assert.True(task.IsCompletedSuccessfully));
    });

    [OriginalSetupFact]
    public Task An_acknowledged_registered_partial_completes_only_the_missing_Home_configuration() => Run(async rig =>
    {
        var before = await rig.SnapshotAsync();
        var cause = new IOException("Exact final source acknowledgement withheld by the disposable test.");
        rig.FailOneFinalRetention(cause);
        var failed = rig.StartSetup();
        var error = await rig.ObserveRefusalAsync(failed, leaves =>
        {
            Assert.NotEmpty(leaves);
            Assert.All(leaves, actual => Assert.Same(cause, actual));
        });
        var evidence = Partial(error, rig);
        Assert.False(evidence.ConfigurationAcknowledged);
        Assert.NotNull(evidence.CreateOperationId);
        var partial = await rig.SnapshotAsync();
        AssertSameRecord(before.Configuration, partial.Configuration);
        AssertSingleAddedFolder(before, partial, evidence.FolderId!.Value, evidence.CreateOperationId);
        AssertSingleAddedBinding(before, partial, evidence.FolderId.Value, rig.FlowPath);
        Assert.NotEmpty(rig.FinalRetained);
        Assert.All(rig.FinalRetained, actual => Assert.True(actual.IsCompleted));
        var marker = Path.Combine(rig.FlowPath, "preserved-after-ack.txt");
        await rig.Track(File.WriteAllTextAsync(marker, "The exact registered partial remains the original setup source.", rig.Token));

        var ready = await rig.StartSetup();
        await AssertReadyAsync(rig, ready, before);
        var recovered = await rig.SnapshotAsync();
        Assert.Equal(partial.DriveBytes, recovered.DriveBytes);
        Assert.Equal(partial.BindingBytes, recovered.BindingBytes);
        Assert.Equal(before.Configuration.Revision + 1, recovered.Configuration.Revision);
        Assert.Equal(evidence.FolderId, ready.Configuration.AppFolders["flow"]);
        Assert.Equal("The exact registered partial remains the original setup source.",
            await rig.Track(File.ReadAllTextAsync(marker, rig.Token)));
        Assert.Single(recovered.Drive.Operations, operation => operation.Id == evidence.CreateOperationId);
        Assert.Single(recovered.Drive.Events, change => change.OperationId == evidence.CreateOperationId);
    });

    [OriginalSetupTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_same_named_unregistered_physical_directory_is_preserved_and_never_adopted(bool hasContent) => Run(async rig =>
    {
        Directory.CreateDirectory(rig.FlowPath);
        var marker = Path.Combine(rig.FlowPath, "not-an-app-registration.txt");
        if (hasContent) await rig.Track(File.WriteAllTextAsync(marker, "Unregistered user content", rig.Token));
        var before = await rig.SnapshotAsync();
        var error = await rig.ObserveRefusalAsync(rig.StartSetup(), leaves =>
        {
            Assert.NotEmpty(leaves);
            Assert.All(leaves, cause => Assert.True(cause is IOException or Win32Exception,
                "An occupied physical leaf must fail at the actual exclusive directory owner, not a later fabricated binding."));
        });
        var evidence = Evidence(error, rig);
        Assert.False(evidence.DirectoryAcquired);
        Assert.False(evidence.FolderAcknowledged);
        Assert.False(evidence.BindingAcknowledged);
        Assert.False(evidence.ConfigurationAcknowledged);
        AssertSnapshotSame(before, await rig.SnapshotAsync());
        Assert.True(Directory.Exists(rig.FlowPath));
        Assert.Equal(hasContent ? new[] { marker } : Array.Empty<string>(), Directory.GetFileSystemEntries(rig.FlowPath));
        if (hasContent) Assert.Equal("Unregistered user content", await rig.Track(File.ReadAllTextAsync(marker, rig.Token)));
    });

    [OriginalSetupFact]
    public Task A_request_cancelled_before_admission_keeps_the_eight_app_workspace_unchanged() => Run(async rig =>
    {
        var before = await rig.SnapshotAsync();
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var error = await rig.ObserveRefusalAsync(rig.StartSetup(token: cancelled.Token), leaves =>
        {
            Assert.NotEmpty(leaves);
            Assert.All(leaves, cause => Assert.Equal(cancelled.Token, Assert.IsAssignableFrom<OperationCanceledException>(cause).CancellationToken));
        });
        var evidence = Evidence(error, rig);
        Assert.Null(evidence.FolderId); Assert.Null(evidence.CreateOperationId);
        Assert.False(evidence.DirectoryAcquired); Assert.False(evidence.ConfigurationAcknowledged);
        AssertSnapshotSame(before, await rig.SnapshotAsync());
        Assert.False(Directory.Exists(rig.FlowPath));
    });

    [OriginalSetupTheory]
    [InlineData("configuration")]
    [InlineData("actor")]
    [InlineData("receipt")]
    public Task A_changed_actual_Home_source_refuses_publication_and_retains_the_acknowledged_partial(string changedSource) => Run(async rig =>
    {
        var before = await rig.SnapshotAsync();
        rig.HoldFinalProfileCheck();
        var operation = rig.StartSetup();
        Exception? bodyFailure = null;
        SetupSnapshot? partial = null;
        HomeCoreStateRecord? changed = null;
        Task? held = null;
        try
        {
            await rig.WaitForHeldFinalPrincipalAsync();
            held = Assert.IsAssignableFrom<Task>(rig.Principal.HeldTask);
            Assert.Contains(rig.FinalRetained, actual => ReferenceEquals(actual, held));
            Assert.False(held.IsCompleted); Assert.False(operation.IsCompleted);
            partial = await rig.SnapshotAsync();
            AssertSameRecord(before.Configuration, partial.Configuration);
            var flow = Assert.Single(partial.Drive.Items, row => row.Metadata.Name == "Flow").Metadata;
            AssertSingleAddedFolder(before, partial, flow.Id);
            AssertSingleAddedBinding(before, partial, flow.Id, rig.FlowPath);
            var state = await rig.ReadHomeAsync();
            var record = changedSource switch
            {
                "configuration" => before.Configuration,
                "receipt" => Assert.Single(state.Records, row => row.RecordType == "home.local-store-ownership"),
                "actor" => Assert.Single(state.Records, row => row.RecordId == "home.local-profile"),
                _ => throw new InvalidOperationException("Unknown controlled source."),
            };
            if (changedSource == "actor")
            {
                var profile = Assert.IsType<HomeLocalProfile>(record.Payload.Deserialize<HomeLocalProfile>());
                record = record with { Payload = JsonSerializer.SerializeToElement(profile with { ProfileId = Guid.NewGuid() }) };
            }
            changed = await rig.RewriteAsync(record);
            Assert.Equal(record.Revision + 1, changed.Revision);
        }
        catch (Exception error) { bodyFailure = error; }
        finally { rig.Principal.Release.TrySetResult(); }
        Exception? refusal = null;
        try
        {
            refusal = await rig.ObserveRefusalAsync(operation, leaves =>
            {
                Assert.NotEmpty(leaves);
                Assert.All(leaves, cause => Assert.True(cause is UnauthorizedAccessException or InvalidOperationException,
                    "The actual Home source change must be denied by the existing capture or guarded writer."));
            });
            if (held is not null) { await held; Assert.True(held.IsCompletedSuccessfully); }
        }
        catch (Exception cleanup)
        {
            if (bodyFailure is not null) throw new AggregateException("Setup source control and the actual setup settlement both failed.", bodyFailure, cleanup);
            throw;
        }
        if (bodyFailure is not null) ExceptionDispatchInfo.Capture(bodyFailure).Throw();
        var evidence = Partial(refusal!, rig);
        Assert.False(evidence.ConfigurationAcknowledged);
        var after = await rig.SnapshotAsync();
        Assert.Equal(partial!.DriveBytes, after.DriveBytes);
        Assert.Equal(partial.BindingBytes, after.BindingBytes);
        AssertSameRecord(changedSource == "configuration" ? changed! : before.Configuration, after.Configuration);
        var persistedChanged = Assert.Single((await rig.ReadHomeAsync()).Records, row => row.RecordId == changed!.RecordId);
        AssertSameRecord(changed!, persistedChanged);
        Assert.DoesNotContain("flow", after.Configuration.Payload.Deserialize<NativeFilesWorkspaceConfiguration>()!.AppFolders.Keys);
        Assert.True(Directory.Exists(rig.FlowPath));
    });

    [OriginalSetupFact]
    public Task Retirement_during_the_real_final_principal_check_keeps_the_registered_partial_without_cancelling_its_source() => Run(async rig =>
    {
        var before = await rig.SnapshotAsync();
        rig.HoldFinalProfileCheck();
        var operation = rig.StartSetup();
        SetupSnapshot? partial = null;
        Task? held = null;
        Exception? bodyFailure = null;
        try
        {
            await rig.WaitForHeldFinalPrincipalAsync();
            held = Assert.IsAssignableFrom<Task>(rig.Principal.HeldTask);
            Assert.Contains(rig.FinalRetained, actual => ReferenceEquals(actual, held));
            Assert.False(held.IsCompleted); Assert.False(operation.IsCompleted);
            partial = await rig.SnapshotAsync();
            AssertSameRecord(before.Configuration, partial.Configuration);
            var flow = Assert.Single(partial.Drive.Items, row => row.Metadata.Name == "Flow").Metadata;
            AssertSingleAddedFolder(before, partial, flow.Id);
            AssertSingleAddedBinding(before, partial, flow.Id, rig.FlowPath);
            rig.LifetimeCurrent = false;
            Assert.False(rig.Token.IsCancellationRequested);
        }
        catch (Exception error) { bodyFailure = error; }
        finally { rig.Principal.Release.TrySetResult(); }
        Exception? refusal = null;
        try
        {
            refusal = await rig.ObserveRefusalAsync(operation, leaves =>
            {
                Assert.NotEmpty(leaves);
                Assert.All(leaves, cause => Assert.IsAssignableFrom<UnauthorizedAccessException>(cause));
            });
            if (held is not null) { await held; Assert.True(held.IsCompletedSuccessfully); }
        }
        catch (Exception cleanup)
        {
            if (bodyFailure is not null) throw new AggregateException("Lifetime retirement and actual setup settlement both failed.", bodyFailure, cleanup);
            throw;
        }
        if (bodyFailure is not null) ExceptionDispatchInfo.Capture(bodyFailure).Throw();
        var evidence = Partial(refusal!, rig); Assert.False(evidence.ConfigurationAcknowledged);
        var after = await rig.SnapshotAsync();
        AssertSameRecord(before.Configuration, after.Configuration);
        Assert.Equal(partial!.DriveBytes, after.DriveBytes); Assert.Equal(partial.BindingBytes, after.BindingBytes);
        Assert.True(Directory.Exists(rig.FlowPath));
        Assert.False(rig.Token.IsCancellationRequested);
    });

    [LinuxSetupFact]
    public Task A_physical_substitution_during_the_actual_final_check_preserves_both_directories_and_refuses_readiness() => Run(async rig =>
    {
        var before = await rig.SnapshotAsync();
        rig.HoldFinalProfileCheck();
        var operation = rig.StartSetup();
        var moved = rig.FlowPath + "-retained-original";
        SetupSnapshot? partial = null;
        Exception? bodyFailure = null;
        Task? held = null;
        try
        {
            await rig.WaitForHeldFinalPrincipalAsync();
            held = Assert.IsAssignableFrom<Task>(rig.Principal.HeldTask);
            Assert.Contains(rig.FinalRetained, actual => ReferenceEquals(actual, held));
            Assert.False(operation.IsCompleted);
            partial = await rig.SnapshotAsync();
            await rig.Track(File.WriteAllTextAsync(Path.Combine(rig.FlowPath, "original.txt"), "Held original", rig.Token));
            Directory.Move(rig.FlowPath, moved); Directory.CreateDirectory(rig.FlowPath);
            await rig.Track(File.WriteAllTextAsync(Path.Combine(rig.FlowPath, "replacement.txt"), "Unregistered replacement", rig.Token));
        }
        catch (Exception error) { bodyFailure = error; }
        finally { rig.Principal.Release.TrySetResult(); }
        Exception? refusal = null;
        try
        {
            refusal = await rig.ObserveRefusalAsync(operation, leaves =>
            {
                Assert.NotEmpty(leaves);
                Assert.All(leaves, cause => Assert.IsAssignableFrom<UnauthorizedAccessException>(cause));
            });
            if (held is not null) { await held; Assert.True(held.IsCompletedSuccessfully); }
        }
        catch (Exception cleanup)
        {
            if (bodyFailure is not null) throw new AggregateException("Physical substitution and original setup settlement both failed.", bodyFailure, cleanup);
            throw;
        }
        if (bodyFailure is not null) ExceptionDispatchInfo.Capture(bodyFailure).Throw();
        var evidence = Partial(refusal!, rig); Assert.False(evidence.ConfigurationAcknowledged);
        var after = await rig.SnapshotAsync();
        AssertSameRecord(before.Configuration, after.Configuration);
        Assert.Equal(partial!.DriveBytes, after.DriveBytes); Assert.Equal(partial.BindingBytes, after.BindingBytes);
        Assert.True(Directory.Exists(moved)); Assert.True(Directory.Exists(rig.FlowPath));
        Assert.Equal("Held original", await rig.Track(File.ReadAllTextAsync(Path.Combine(moved, "original.txt"), rig.Token)));
        Assert.Equal("Unregistered replacement", await rig.Track(File.ReadAllTextAsync(Path.Combine(rig.FlowPath, "replacement.txt"), rig.Token)));
    });

    private static async Task AssertReadyAsync(Rig rig, NativeFilesWorkspace ready, SetupSnapshot before)
    {
        Assert.Equal(rig.Workspace.Actor, ready.Actor);
        Assert.Equal(rig.Workspace.Configuration.ProfileId, ready.Configuration.ProfileId);
        Assert.Equal(rig.Workspace.Configuration.StoreId, ready.Configuration.StoreId);
        Assert.Equal(rig.Workspace.Configuration.LocationId, ready.Configuration.LocationId);
        Assert.Equal(rig.Workspace.Configuration.RootDirectory, ready.Configuration.RootDirectory);
        Assert.Equal(OriginalApps.Length + 1, ready.Configuration.AppFolders.Count);
        foreach (var pair in rig.Workspace.Configuration.AppFolders) Assert.Equal(pair.Value, ready.Configuration.AppFolders[pair.Key]);
        var id = ready.Configuration.AppFolders["flow"];
        Assert.DoesNotContain(id, rig.Workspace.Configuration.AppFolders.Values);
        var observed = await rig.Track(rig.Authority.GetCurrentAsync(rig.Token));
        Assert.NotNull(observed); Assert.Same(ready.Provider, observed.Provider); Assert.Same(ready.Directories, observed.Directories);
        var mapping = await rig.Track(ready.Directories.ResolveProfileForOriginalStoreAsync(Guid.Parse(ready.Actor.ProfileId),
            "flow", id, ready.Provider, ready.Configuration.StoreId, rig.Token));
        Assert.True(mapping.IsSuccess, mapping.Error?.Message); Assert.Equal(rig.FlowPath, mapping.Value!.DirectoryPath);
        Assert.Equal(ready.Configuration.LocationId, mapping.Value.LocationId);
        Assert.Equal(Guid.Parse(ready.Actor.ProfileId), mapping.Value.ProfileId);
        Assert.Equal(Guid.Empty, mapping.Value.AccountId);
        var after = await rig.SnapshotAsync();
        AssertSingleAddedFolder(before, after, id);
        AssertSingleAddedBinding(before, after, id, rig.FlowPath);
        Assert.Equal(before.Configuration.Revision + 1, after.Configuration.Revision);
        Assert.True(Directory.Exists(rig.FlowPath));
    }

    private static void AssertSingleAddedFolder(SetupSnapshot before, SetupSnapshot after, HostedItemId id, FilesOperationId? expectedOperation = null)
    {
        Assert.Equal(before.Drive.StoreId, after.Drive.StoreId);
        Assert.Equal(before.Drive.StoreLocationId, after.Drive.StoreLocationId);
        Assert.Equal(before.Drive.StoreOwnerPrincipalId, after.Drive.StoreOwnerPrincipalId);
        Assert.Equal(before.Drive.Items.Count + 1, after.Drive.Items.Count);
        foreach (var row in before.Drive.Items)
            Assert.Equal(JsonSerializer.Serialize(row), JsonSerializer.Serialize(Assert.Single(after.Drive.Items, actual => actual.Metadata.Id == row.Metadata.Id)));
        var added = Assert.Single(after.Drive.Items, row => row.Metadata.Id == id);
        Assert.False(added.Deleted); Assert.Equal("Flow", added.Metadata.Name);
        Assert.Equal(HostedItemKind.Folder, added.Metadata.Kind); Assert.Null(added.Metadata.ParentId);
        Assert.Equal(after.Drive.StoreLocationId, added.Metadata.LocationId);
        Assert.Equal(after.Drive.StoreOwnerPrincipalId, added.Metadata.OwnerPrincipalId);
        Assert.Equal(before.Drive.Operations.Count + 1, after.Drive.Operations.Count);
        foreach (var prior in before.Drive.Operations) Assert.Equal(prior, Assert.Single(after.Drive.Operations, actual => actual.Id == prior.Id));
        var operation = Assert.Single(after.Drive.Operations, actual => actual.ItemId == id);
        if (expectedOperation is not null) Assert.Equal(expectedOperation, operation.Id);
        Assert.Equal("CreateFolder", operation.Operation); Assert.Equal(FilesOperationState.Committed, operation.State);
        Assert.Equal(operation.ResultRevisionId, added.Metadata.CurrentRevisionId);
        Assert.Equal(before.Drive.Events.Count + 1, after.Drive.Events.Count);
        Assert.Single(after.Drive.Events, value => value.OperationId == operation.Id);
        Assert.Equal(before.Drive.Artifacts, after.Drive.Artifacts);
        Assert.Equal(before.Drive.Revisions, after.Drive.Revisions);
    }

    private static void AssertSingleAddedBinding(SetupSnapshot before, SetupSnapshot after, HostedItemId id, string physical)
    {
        Assert.Equal(before.Bindings.Bindings.Count + 1, after.Bindings.Bindings.Count);
        foreach (var prior in before.Bindings.Bindings) Assert.Equal(prior, Assert.Single(after.Bindings.Bindings,
            value => value.ProfileId == prior.ProfileId && value.OwningAppId == prior.OwningAppId));
        var binding = Assert.Single(after.Bindings.Bindings, value => value.OwningAppId == "flow");
        Assert.Equal(id, binding.FolderId); Assert.Equal(physical, binding.DirectoryPath);
    }
    private static void AssertSameRecord(HomeCoreStateRecord expected, HomeCoreStateRecord actual) =>
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
    private static void AssertSnapshotSame(SetupSnapshot expected, SetupSnapshot actual)
    {
        AssertSameRecord(expected.Configuration, actual.Configuration);
        Assert.Equal(expected.DriveBytes, actual.DriveBytes); Assert.Equal(expected.BindingBytes, actual.BindingBytes);
    }
    private static FilesFlowFolderSetupEvidence Evidence(Exception error, Rig rig)
    {
        var evidence = Assert.IsType<FilesFlowFolderSetupEvidence>(error.Data[nameof(FilesFlowFolderSetupEvidence)]);
        Assert.Equal(rig.Workspace.Configuration.StoreId, evidence.StoreId);
        Assert.Equal(rig.Workspace.Configuration.RootDirectory, evidence.OriginalRoot);
        return evidence;
    }
    private static FilesFlowFolderSetupEvidence Partial(Exception error, Rig rig)
    {
        var evidence = Evidence(error, rig);
        Assert.True(evidence.DirectoryAcquired); Assert.True(evidence.FolderAcknowledged); Assert.True(evidence.BindingAcknowledged);
        Assert.NotNull(evidence.FolderId); Assert.Equal(rig.FlowPath, evidence.PhysicalDirectory);
        return evidence;
    }
    private sealed record SetupSnapshot(HomeCoreStateRecord Configuration, byte[] DriveBytes, byte[] BindingBytes,
        DurableDriveProvider.State Drive, FilesWorkspaceDirectoryResolver.BindingState Bindings);

    private static async Task Run(Func<Rig, Task> body)
    {
        var rig = await Rig.CreateAsync();
        try { await body(rig); }
        catch (Exception primary)
        {
            try { await rig.DisposeAsync(); }
            catch (Exception cleanup) { throw new AggregateException("The actual Files setup case and owner cleanup both failed.", primary, cleanup); }
            throw;
        }
        await rig.DisposeAsync();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "9to1-files-flow-setup-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(90));
        private readonly object _sync = new();
        private readonly List<Task> _tasks = [], _finalTasks = [];
        private readonly HashSet<Exception> _attested = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Task, CancellationToken> _attestedCancellation = new(ReferenceEqualityComparer.Instance);
        private readonly TaskCompletionSource _heldRetained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armAfterReceipt;
        private Exception? _failOneRetention;
        internal readonly HeldPrincipal Principal = new(new OperatingSystemPrincipalSource());
        internal HomeNativeWindowsComposition Home = null!;
        internal NativeFilesWorkspaceService Files = null!;
        internal NativeFilesWorkspaceAuthority Authority = null!;
        internal NativeFilesWorkspace Workspace = null!;
        internal bool LifetimeCurrent = true;
        internal string FlowPath => Path.Combine(Workspace.Configuration.RootDirectory, "Flow");
        internal CancellationToken Token => _deadline.Token;
        internal IReadOnlyList<Task> Retained { get { lock (_sync) return _tasks.ToArray(); } }
        internal IReadOnlyList<Task> FinalRetained { get { lock (_sync) return _finalTasks.ToArray(); } }
        internal static async Task<Rig> CreateAsync()
        {
            var rig = new Rig();
            try
            {
                rig.Home = new(new FileHomeCoreStateStore(Path.Combine(rig._root, "Home", "home.json")), rig.Principal,
                    new Paths(rig._root), new("files.flow.setup." + Guid.NewGuid().ToString("N")),
                    configureOriginalStores: originals =>
                    {
                        rig.Files = new(originals.StateStore, originals.Profiles);
                        return new([rig.Files], new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceService)] = rig.Files });
                    },
                    configureOriginalResolvers: originals =>
                    {
                        rig.Authority = new(rig.Files, originals.Identity.Profiles, originals.Ownership);
                        var resolver = new FilesArtifactResourceResolver(rig.Authority);
                        return new([resolver], new Dictionary<Type, object>
                        { [typeof(NativeFilesWorkspaceAuthority)] = rig.Authority, [typeof(FilesArtifactResourceResolver)] = resolver });
                    });
                await rig.Track(rig.Home.StartOriginalAsync());
                var selected = Path.Combine(rig._root, "explicit-empty-Files"); Directory.CreateDirectory(selected);
                await rig.Track(rig.Files.ConfigureNewAsync(selected, rig.Home.LocalStoreOwnership, rig.Token));
                rig.Workspace = await rig.Track(rig.Authority.GetCurrentAsync(rig.Token))
                    ?? throw new InvalidOperationException("The actual registered Files owner was not available after setup.");
                Assert.Equal(OriginalApps, rig.Workspace.Configuration.AppFolders.Keys.Order(StringComparer.Ordinal));
                Assert.DoesNotContain("flow", rig.Workspace.Configuration.AppFolders.Keys);
                Assert.False(Directory.Exists(rig.FlowPath));
                Assert.Same(rig.Authority, rig.Home.Services.GetService(typeof(NativeFilesWorkspaceAuthority)));
                return rig;
            }
            catch (Exception primary)
            {
                try { await rig.DisposeAsync(); }
                catch (Exception cleanup) { throw new AggregateException("Original setup fixture construction and cleanup both failed.", primary, cleanup); }
                throw;
            }
        }
        internal void Retain(Task task)
        { lock (_sync) if (!_tasks.Any(actual => ReferenceEquals(actual, task))) _tasks.Add(task); }
        internal Task<T> Track<T>(Task<T> task) { Retain(task); return task; }
        internal Task Track(Task task) { Retain(task); return task; }
        private void RetainFinal(Task task)
        {
            Retain(task);
            lock (_sync) if (!_finalTasks.Any(actual => ReferenceEquals(actual, task))) _finalTasks.Add(task);
            if (ReferenceEquals(task, Principal.HeldTask)) _heldRetained.TrySetResult();
            var refusal = Interlocked.Exchange(ref _failOneRetention, null);
            if (refusal is not null) ExceptionDispatchInfo.Capture(refusal).Throw();
        }
        private void Source(Action body)
        {
            body();
            // The final guard has captured its genuine receipt before this profile hold.
            // No Task result is inspected before terminal success; this callback returns
            // synchronously and changes only when the next real principal read can settle.
            if (Volatile.Read(ref _armAfterReceipt) != 0 && FinalRetained.OfType<Task<VerifiedResourceStoreOwnership?>>()
                .Any(actual => actual.IsCompletedSuccessfully && actual.GetAwaiter().GetResult()?.Receipt is not null) &&
                Interlocked.Exchange(ref _armAfterReceipt, 0) != 0)
                Principal.Arm();
        }
        internal void HoldFinalProfileCheck() => Interlocked.Exchange(ref _armAfterReceipt, 1);
        internal void FailOneFinalRetention(Exception cause) => _failOneRetention = cause;
        internal async Task WaitForHeldFinalPrincipalAsync()
        {
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _heldRetained.Task.WaitAsync(bound.Token);
        }
        internal Task<NativeFilesWorkspace> StartSetup(NativeFilesWorkspace? expected = null, CancellationToken? token = null) =>
            Track(Files.EnsureFlowFolderAsync(expected ?? Workspace, Home.Ownership, token ?? Token, Source, RetainFinal, () => LifetimeCurrent));
        internal async Task<HomeCoreStoredState> ReadHomeAsync()
        {
            var read = await Track(Home.StateStore.ReadAsync(Token)); Assert.True(read.IsSuccess, read.Failure?.Message); return read.State!;
        }
        internal async Task<HomeCoreStateRecord> RewriteAsync(HomeCoreStateRecord record)
        {
            var written = await Track(Home.StateStore.WriteGuardedAsync(record, record.Revision, Workspace.Actor, Home.Profiles, Token));
            Assert.True(written.IsSuccess, written.Failure?.Message);
            return Assert.Single(written.State!.Records, value => value.RecordId == record.RecordId);
        }
        internal async Task<SetupSnapshot> SnapshotAsync()
        {
            var configuration = Assert.Single((await ReadHomeAsync()).Records, row => row.RecordType == "files.native-workspace");
            var metadata = Path.Combine(Workspace.Configuration.RootDirectory, ".9to1-files");
            var driveBytes = await Track(File.ReadAllBytesAsync(Path.Combine(metadata, "drive.json"), Token));
            var bindingBytes = await Track(File.ReadAllBytesAsync(Path.Combine(metadata, "bindings.json"), Token));
            using var drive = JsonDocument.Parse(driveBytes); using var bindings = JsonDocument.Parse(bindingBytes);
            Assert.Equal(1, drive.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(1, bindings.RootElement.GetProperty("schemaVersion").GetInt32());
            return new(configuration, driveBytes, bindingBytes,
                Assert.IsType<DurableDriveProvider.State>(drive.RootElement.GetProperty("state").Deserialize<DurableDriveProvider.State>(WebJson)),
                Assert.IsType<FilesWorkspaceDirectoryResolver.BindingState>(bindings.RootElement.GetProperty("state").Deserialize<FilesWorkspaceDirectoryResolver.BindingState>(WebJson)));
        }
        internal async Task<Exception> ObserveRefusalAsync(Task<NativeFilesWorkspace> actual, Action<Exception[]> check)
        {
            var error = await Record.ExceptionAsync(() => actual); Assert.NotNull(error);
            Assert.True(actual.IsFaulted || actual.IsCanceled);
            var leaves = Leaves((Exception?)actual.Exception ?? error).ToArray(); check(leaves);
            foreach (var cause in leaves) _attested.Add(cause);
            if (actual.IsCanceled) _attestedCancellation.Add(actual, Assert.IsAssignableFrom<OperationCanceledException>(error).CancellationToken);
            // Every externally acquired child has to settle with the parent. Attest only
            // the checked exact causes (or exact canceled child/token), never a fault category.
            foreach (var child in FinalRetained)
            {
                Assert.True(child.IsCompleted);
                if (!child.IsFaulted && !child.IsCanceled) continue;
                var observed = await Record.ExceptionAsync(() => child); Assert.NotNull(observed);
                var childLeaves = Leaves((Exception?)child.Exception ?? observed).ToArray();
                if (child.IsCanceled)
                {
                    var cancellation = Assert.IsAssignableFrom<OperationCanceledException>(observed);
                    Assert.Contains(leaves, cause => cause is OperationCanceledException original && original.CancellationToken == cancellation.CancellationToken);
                    _attestedCancellation[child] = cancellation.CancellationToken;
                }
                else Assert.All(childLeaves, cause => Assert.Contains(leaves, original => ReferenceEquals(original, cause)));
            }
            return error;
        }
        public async ValueTask DisposeAsync()
        {
            _failOneRetention = null; Interlocked.Exchange(ref _armAfterReceipt, 0); Principal.Release.TrySetResult();
            var failures = new List<Exception>();
            void Add(Exception error)
            {
                foreach (var cause in Leaves(error))
                    if (!_attested.Contains(cause) && !failures.Any(prior => ReferenceEquals(prior, cause))) failures.Add(cause);
            }
            var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            while (true)
            {
                var pending = Retained.Where(actual => joined.Add(actual)).ToArray(); if (pending.Length == 0) break;
                foreach (var actual in pending)
                {
                    try { await actual; }
                    catch (Exception error)
                    {
                        if (!(actual.IsCanceled && error is OperationCanceledException cancelled &&
                            _attestedCancellation.TryGetValue(actual, out var token) && token == cancelled.CancellationToken))
                            Add((Exception?)actual.Exception ?? error);
                    }
                }
            }
            if (Principal.HeldTask is { } principal && !joined.Contains(principal))
                try { await principal; } catch (Exception error) { Add((Exception?)principal.Exception ?? error); }
            Task? close = null;
            try { if (Home is not null) { close = Home.CloseAndDrainAsync(); await close; } }
            catch (Exception error) { Add((Exception?)close?.Exception ?? error); }
            try { _deadline.Dispose(); } catch (Exception error) { Add(error); }
            if (failures.Count == 0)
                try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (Exception error) { Add(error); }
            if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count != 0) throw new AggregateException("Original Files setup cleanup failed; disposable evidence remains at " + _root, failures);
        }
    }

    private sealed class HeldPrincipal(ITrustedHostPrincipalSource original) : ITrustedHostPrincipalSource
    {
        private int _hold;
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<string?>? HeldTask;
        internal void Arm() => Interlocked.Exchange(ref _hold, 1);
        public ValueTask<string?> GetPrincipalAsync(CancellationToken token)
        {
            var hold = Interlocked.Exchange(ref _hold, 0) != 0;
            var task = ReadAsync(hold, token);
            if (hold) HeldTask = task;
            return new(task);
        }
        private async Task<string?> ReadAsync(bool hold, CancellationToken token)
        {
            var value = await original.GetPrincipalAsync(token);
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
