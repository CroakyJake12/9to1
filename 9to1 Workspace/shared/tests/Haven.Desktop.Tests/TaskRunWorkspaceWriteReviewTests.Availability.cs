using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class TaskRunWorkspaceWriteReviewTests
{
    private static readonly string[] ReviewedWriteNames = ["write_file", "replace_in_file", "apply_change_set"];

    [Fact]
    public async Task Legacy_Ask_catalogue_keeps_reads_but_does_not_advertise_writes_or_commands()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var context = WriteAvailabilityContext(rig.Project);
        Assert.False(context.OriginalWorkspaceWriteReviewAvailable);
        var plan = WriteAvailabilityPlan(rig, context);
        foreach (var name in ReviewedWriteNames) Assert.False(plan.TryGetRuntime(name, out _));
        Assert.True(plan.TryGetRuntime("read_file", out var runtime));
        Assert.Equal(ToolRuntimeKind.Workspace, runtime);
        Assert.False(plan.TryGetRuntime("run_command", out _));
        Assert.False(plan.TryGetRuntime("run_tests", out _));
        Assert.False(plan.HasOriginalAvailableRuntimeCapability("write-file"));
        Assert.Equal(0, rig.Provider.ModelStarts);
        Assert.Empty(rig.Policy.Grants);
    }

    [Fact]
    public async Task Exact_native_Task_review_composition_advertises_Ask_writes_without_authorizing_a_write_or_command()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var available = rig.Tasks.HasOriginalWorkspaceWriteReviewComposition(rig.Tools, rig.Workspace);
        Assert.True(available);
        var context = WriteAvailabilityContext(rig.Project) with { OriginalWorkspaceWriteReviewAvailable = available };
        var plan = WriteAvailabilityPlan(rig, context);
        foreach (var name in ReviewedWriteNames)
        {
            Assert.True(plan.TryGetRuntime(name, out var runtime));
            Assert.Equal(ToolRuntimeKind.Workspace, runtime);
        }
        Assert.True(plan.HasOriginalAvailableRuntimeCapability("write-file"));
        Assert.Equal(PermissionMode.Ask, context.FilePermission);
        Assert.Equal(PermissionMode.Ask, context.CommandPermission);
        Assert.False(plan.TryGetRuntime("run_command", out _));
        Assert.False(plan.TryGetRuntime("run_tests", out _));
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Empty((await rig.CurrentAsync(token)).Plan);
        Assert.Empty(rig.Policy.Grants);
        Assert.Equal(0, rig.Provider.ModelStarts);
    }

    [Fact]
    public async Task Another_owner_or_runtime_service_cannot_borrow_the_registered_native_review_composition()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var effects = new WorkspaceTaskRunEffectAuthority(rig.Authority, rig.Policy, rig.Policy);
        var anotherService = new WorkspaceToolService(effects);
        var anotherOwner = new WorkspaceTaskRunToolActionOwner(() => rig.Tasks, rig.Frames,
            rig.Workspace, rig.Capabilities, effects, OperatingSystem.IsWindows() ? CapabilityPlatform.Windows : CapabilityPlatform.Linux,
            new WorkspaceTaskRunReceiptAuthority());
        Assert.False(rig.Tasks.HasOriginalWorkspaceWriteReviewComposition(anotherOwner, rig.Workspace));
        Assert.False(rig.Tasks.HasOriginalWorkspaceWriteReviewComposition(rig.Tools, anotherService));
        Assert.True(rig.Tasks.HasOriginalWorkspaceWriteReviewComposition(rig.Tools, rig.Workspace));
        Assert.Empty(rig.Policy.Grants);
        Assert.Empty((await rig.CurrentAsync(token)).Plan);
    }

    [Fact]
    public async Task Registered_workspace_owner_with_only_a_legacy_service_cannot_advertise_reviewed_Ask_writes()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var legacy = new NoReviewWorkspaceService();
        var effects = new WorkspaceTaskRunEffectAuthority(rig.Authority, rig.Policy, rig.Policy);
        TaskExecutionCoordinator? coordinator = null;
        var owner = new WorkspaceTaskRunToolActionOwner(() => coordinator!, rig.Frames,
            legacy, rig.Capabilities, effects, OperatingSystem.IsWindows() ? CapabilityPlatform.Windows : CapabilityPlatform.Linux,
            new WorkspaceTaskRunReceiptAuthority());
        coordinator = new(new TaskExecutionRepository(rig.Database), rig.Events,
            admissionAuthority: rig.Authority, runtimeSettlement: rig.Frames, toolActionOwner: owner);
        // The owner implements the real review surface, but this exact service has
        // no native capture implementation. A marker interface alone is insufficient.
        Assert.IsAssignableFrom<ITaskRunWorkspaceWriteReviewSource>(owner);
        var available = coordinator.HasOriginalWorkspaceWriteReviewComposition(owner, legacy);
        Assert.False(available);
        var plan = WriteAvailabilityPlan(rig, WriteAvailabilityContext(rig.Project) with
        { OriginalWorkspaceWriteReviewAvailable = available });
        foreach (var name in ReviewedWriteNames) Assert.False(plan.TryGetRuntime(name, out _));
        Assert.Equal(0, legacy.Calls);
        Assert.Empty(rig.Policy.Grants);
    }

    [Fact]
    public async Task Review_discovery_keeps_existing_workspace_and_mode_requirements()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var context = WriteAvailabilityContext(rig.Project) with
        { OriginalWorkspaceWriteReviewAvailable = rig.Tasks.HasOriginalWorkspaceWriteReviewComposition(rig.Tools, rig.Workspace) };
        foreach (var restricted in new[]
        {
            context with { Mode = HavenMode.Chat },
            context with { WorkspaceRoot = Path.Combine(rig.Project, "missing-directory") }
        })
        {
            var plan = WriteAvailabilityPlan(rig, restricted);
            foreach (var name in ReviewedWriteNames) Assert.False(plan.TryGetRuntime(name, out _));
            Assert.False(plan.TryGetRuntime("run_command", out _));
            Assert.False(plan.TryGetRuntime("run_tests", out _));
        }
        Assert.Empty(rig.Policy.Grants);
    }

    [Theory]
    [InlineData(PermissionMode.AutoSafe, false)]
    [InlineData(PermissionMode.FullAccess, true)]
    public async Task Existing_file_and_command_modes_keep_their_original_discovery(PermissionMode mode, bool commandAvailable)
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var context = WriteAvailabilityContext(rig.Project) with { FilePermission = mode, CommandPermission = mode };
        Assert.False(context.OriginalWorkspaceWriteReviewAvailable);
        var plan = WriteAvailabilityPlan(rig, context);
        foreach (var name in ReviewedWriteNames) Assert.True(plan.TryGetRuntime(name, out _));
        Assert.True(plan.TryGetRuntime("run_tests", out _));
        Assert.Equal(commandAvailable, plan.TryGetRuntime("run_command", out _));
        Assert.Empty(rig.Policy.Grants);
    }

    private static ToolAvailabilityContext WriteAvailabilityContext(string project) =>
        new(HavenMode.Tasks, project, [], PermissionMode.Ask, PermissionMode.Ask, PermissionMode.Ask,
            OperatingSystem.IsWindows(), false, false, false);

    private static ToolAvailabilityPlan WriteAvailabilityPlan(Rig rig, ToolAvailabilityContext context) =>
        ToolAvailabilityPlanner.Default.Create(context, new ToolDefinitionSources(rig.Runtime.Definitions, [], [], [], [], []));

    private sealed class NoReviewWorkspaceService : IWorkspaceToolService
    {
        internal int Calls;
        private InvalidOperationException Unexpected() { Calls++; return new("Composition discovery must not invoke a compatibility workspace service."); }
        public string ResolveWorkspacePath(string root, string relative) => throw Unexpected();
        public Task<string> ReadTextAsync(string root, string relative, CancellationToken token) => throw Unexpected();
        public Task WriteTextAtomicAsync(string root, string relative, string content, CancellationToken token) => throw Unexpected();
        public Task<IReadOnlyList<string>> SearchFilesAsync(string root, string pattern, CancellationToken token) => throw Unexpected();
        public Task<ProcessResult> RunProcessAsync(ProcessRequest request, CancellationToken token) => throw Unexpected();
    }
}
