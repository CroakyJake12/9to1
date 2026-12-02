using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

// Software boundary tests use controlled telemetry/model replies with the real
// native engine, store, Git worktrees and edit tools. They are not model qualification.
public sealed class DeveloperResourceAdmissionTests
{
    [Theory]
    [InlineData(DeveloperAdmissionResource.MemoryMiB)]
    [InlineData(DeveloperAdmissionResource.DiskBytes)]
    public void Only_the_pre_action_gate_exposes_typed_resource_deferral(DeveloperAdmissionResource resource)
    {
        var status = Low(resource);
        var deferred = Assert.Throws<DeveloperResourceAdmissionDeferredException>(() =>
            DulcheUnixSocketGateway.DemandAutonomousAdmission(status, 12000, 70));
        Assert.Equal(resource, deferred.Resource);
        Assert.True(deferred.Available < deferred.Minimum);
        var legacy = Assert.Throws<InvalidOperationException>(() =>
            DulcheUnixSocketGateway.DemandHardwareSafeguards(status, 12000, 70));
        Assert.IsType<DeveloperResourceAdmissionDeferredException>(legacy.InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Service_not_ready_and_stop_all_are_not_resource_retries(bool stopAll)
    {
        using var fixture = await Fixture.CreateAsync();
        await using var engine = fixture.Engine();
        var mission = await engine.InitializeOrResumeAsync();
        fixture.Gateway.Status = Low(DeveloperAdmissionResource.MemoryMiB) with
            { Phase = stopAll ? "ready" : "starting", StopAll = stopAll };
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync());
        Assert.Equal(DeveloperAutonomousMissionState.Failed, engine.CurrentMission!.State);
        Assert.Null(engine.CurrentMission.ResourceAdmissionDeferral);
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), e => e.Kind == DeveloperResourceAdmissionDeferral.EventKind);
        Assert.Equal(0, fixture.Gateway.Completions);
        Assert.False(Directory.Exists(fixture.Options.WorktreesRoot));
    }

    [Theory]
    [InlineData(DeveloperAdmissionResource.MemoryMiB)]
    [InlineData(DeveloperAdmissionResource.DiskBytes)]
    public async Task Low_resources_persist_the_same_mission_without_task_or_inference_admission_then_recheck_on_resume(
        DeveloperAdmissionResource resource)
    {
        using var fixture = await Fixture.CreateAsync();
        DeveloperAutonomousMission initial;
        var beforeWorktrees = await DeveloperAutonomousWorkspaceTools.RunGitAsync(fixture.Options.RepositoryRoot, ["worktree", "list", "--porcelain"]);
        await using (var engine = fixture.Engine())
        {
            initial = await engine.InitializeOrResumeAsync();
            fixture.Gateway.Status = Low(resource);
            await engine.StartAsync();
            var paused = fixture.Store.LoadMission(initial.MissionId)!;
            Assert.Equal(DeveloperAutonomousMissionState.Paused, paused.State);
            Assert.True(paused.ResourceAdmissionDeferral!.MatchesPause(paused));
            Assert.Equal(resource, paused.ResourceAdmissionDeferral.Resource);
            Assert.Equal(initial.Objective, paused.Objective);
            Assert.Equal(initial.CurrentRevision, paused.CurrentRevision);
            Assert.Null(paused.ActiveTask);
            Assert.Equal(initial.TranscriptCount, paused.TranscriptCount);
            Assert.Null(paused.LastError);
            Assert.Equal(0, fixture.Gateway.Measurements);
            Assert.Equal(0, fixture.Gateway.Completions);
            Assert.False(Directory.Exists(fixture.Options.WorktreesRoot));
        }
        Assert.Equal(beforeWorktrees, await DeveloperAutonomousWorkspaceTools.RunGitAsync(
            fixture.Options.RepositoryRoot, ["worktree", "list", "--porcelain"]));

        fixture.Gateway.Status = Healthy;
        var reads = fixture.Gateway.StatusReads;
        await using var resumed = fixture.Engine();
        var restored = await resumed.InitializeOrResumeAsync(initial.MissionId);
        Assert.Equal(initial.MissionId, restored.MissionId);
        Assert.Equal(initial.Objective, restored.Objective);
        await resumed.RunSingleStepAsync();
        Assert.True(fixture.Gateway.StatusReads > reads);
        Assert.NotNull(resumed.CurrentMission!.ActiveTask);
        Assert.Null(resumed.CurrentMission.ResourceAdmissionDeferral);
        Assert.True(Directory.Exists(resumed.CurrentMission.ActiveTask!.WorktreePath));
        Assert.Equal(0, fixture.Gateway.Completions);
        Assert.Equal(0, fixture.Gateway.Measurements);
    }

    [Fact]
    public async Task Resource_wait_preserves_an_existing_real_edit_and_resumes_the_next_turn()
    {
        using var fixture = await Fixture.CreateAsync();
        string missionId;
        DeveloperMissionTask retained;
        await using (var engine = fixture.Engine())
        {
            missionId = (await engine.InitializeOrResumeAsync()).MissionId;
            await engine.RunSingleStepAsync();
            fixture.Gateway.Reply = """{"op":"edit_file","path":"src/Implementation.cs","old":"// before","new":"// after"}""";
            await engine.RunSingleStepAsync();
            retained = engine.CurrentMission!.ActiveTask!;
            Assert.Equal("// after\n", File.ReadAllText(Path.Combine(retained.WorktreePath!, "src/Implementation.cs")));
            var completions = fixture.Gateway.Completions;
            var measurements = fixture.Gateway.Measurements;
            fixture.Gateway.Status = Low(DeveloperAdmissionResource.DiskBytes);
            await engine.StartAsync();
            Assert.Equal(retained, engine.CurrentMission!.ActiveTask);
            Assert.Equal(completions, fixture.Gateway.Completions);
            Assert.Equal(measurements, fixture.Gateway.Measurements);
            Assert.True(engine.CurrentMission.ResourceAdmissionDeferral!.MatchesPause(engine.CurrentMission));
        }
        fixture.Gateway.Status = Healthy;
        fixture.Gateway.Reply = """{"op":"read_file","path":"src/Implementation.cs"}""";
        await using var resumed = fixture.Engine();
        await resumed.InitializeOrResumeAsync(missionId);
        await resumed.RunSingleStepAsync();
        Assert.Equal(retained.TaskId, resumed.CurrentMission!.ActiveTask!.TaskId);
        Assert.Equal(retained.TurnCount + 1, resumed.CurrentMission.ActiveTask.TurnCount);
        Assert.Equal(retained.DiffSha256, resumed.CurrentMission.ActiveTask.DiffSha256);
        Assert.Equal("// after\n", File.ReadAllText(Path.Combine(retained.WorktreePath!, "src/Implementation.cs")));
    }

    [Fact]
    public async Task A_completed_real_git_integration_can_wait_for_resources_before_the_next_task()
    {
        using var fixture = await Fixture.CreateAsync();
        DeveloperAutonomousMission saved;
        await using (var engine = fixture.Engine())
        {
            await engine.InitializeOrResumeAsync();
            await engine.RunSingleStepAsync();
            fixture.Gateway.Reply = """{"op":"edit_file","path":"src/Implementation.cs","old":"// before","new":"// integrated"}""";
            await engine.RunSingleStepAsync();
            saved = engine.CurrentMission!;
        }
        var task = saved.ActiveTask!;
        // Seed only the verification input to this software boundary test. The
        // production integrator below creates and installs the actual Git commit.
        var verification = new DeveloperBuildVerificationReport(true, true, 0, 0, 1, 0, 0,
            task.BuildProject!, task.TestProject, task.TestFilter, "software fixture", [],
            DateTimeOffset.UtcNow, task.DiffSha256, 0);
        fixture.Store.SaveMission(saved with { ActiveTask = task with { Verification = verification } });
        await using var resumed = fixture.Engine();
        await resumed.InitializeOrResumeAsync(saved.MissionId);
        var receipt = await resumed.ApproveAndIntegrateActiveTaskAsync();
        var integrated = resumed.CurrentMission!;
        Assert.Equal(DeveloperAutonomousMissionState.SelectingTask, integrated.State);
        Assert.Null(integrated.ActiveTask);
        Assert.Equal(receipt.CommitRevision, integrated.CurrentRevision);
        Assert.Equal(receipt.CommitRevision, await DeveloperAutonomousWorkspaceTools.RunGitAsync(
            fixture.Options.RepositoryRoot, ["rev-parse", "refs/heads/" + integrated.IntegrationBranch]));
        var completions = fixture.Gateway.Completions;
        var measurements = fixture.Gateway.Measurements;
        fixture.Gateway.Status = Low(DeveloperAdmissionResource.DiskBytes);
        await resumed.StartAsync();
        var paused = fixture.Store.LoadMission(saved.MissionId)!;
        Assert.True(paused.ResourceAdmissionDeferral!.MatchesPause(paused));
        Assert.Equal(receipt.CommitRevision, paused.CurrentRevision);
        Assert.Single(paused.CompletedTasks);
        Assert.Null(paused.ActiveTask);
        Assert.Equal(completions, fixture.Gateway.Completions);
        Assert.Equal(measurements, fixture.Gateway.Measurements);
        Assert.Null(paused.LastError);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("owned-uncertain-run")]
    public async Task Unconfirmed_inference_cannot_be_relabelled_as_a_resource_wait(string? runId)
    {
        using var fixture = await Fixture.CreateAsync();
        DeveloperAutonomousMission saved;
        await using (var engine = fixture.Engine()) saved = await engine.InitializeOrResumeAsync();
        fixture.Store.SaveMission(saved with { State = DeveloperAutonomousMissionState.Paused,
            CompletionStopUnconfirmed = true, ActiveDulcheRunId = runId });
        fixture.Gateway.Status = Low(DeveloperAdmissionResource.DiskBytes);
        await using var resumed = fixture.Engine();
        await resumed.InitializeOrResumeAsync(saved.MissionId);
        var reads = fixture.Gateway.StatusReads;
        await Assert.ThrowsAsync<InvalidOperationException>(() => resumed.StartAsync());
        Assert.True(resumed.CurrentMission!.CompletionStopUnconfirmed);
        Assert.Equal(runId, resumed.CurrentMission.ActiveDulcheRunId);
        Assert.Null(resumed.CurrentMission.ResourceAdmissionDeferral);
        Assert.Equal(reads, fixture.Gateway.StatusReads);
        Assert.Equal(0, fixture.Gateway.Stops);
        Assert.Equal(0, fixture.Gateway.Completions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owner_stop_or_pause_invalidates_an_already_settled_resource_wait(bool pause)
    {
        using var fixture = await Fixture.CreateAsync();
        await using var engine = fixture.Engine();
        var id = (await engine.InitializeOrResumeAsync()).MissionId;
        fixture.Gateway.Status = Low(DeveloperAdmissionResource.DiskBytes);
        await engine.StartAsync();
        var deferredAt = engine.CurrentMission!.UpdatedAt;
        Assert.False(engine.IsRunning);
        if (pause) engine.Pause(); else await engine.StopActiveRunAsync();
        var saved = fixture.Store.LoadMission(id)!;
        Assert.Null(saved.ResourceAdmissionDeferral);
        Assert.NotEqual(deferredAt, saved.UpdatedAt);
        Assert.Contains(fixture.Store.ReadEvents(id), e => e.Kind == DeveloperResourceAdmissionDeferral.CancelledEventKind);
    }

    [Fact]
    public async Task Budget_settlement_preserves_a_proven_resource_boundary()
    {
        using var fixture = await Fixture.CreateAsync();
        await using var engine = fixture.Engine();
        var id = (await engine.InitializeOrResumeAsync()).MissionId;
        fixture.Gateway.Status = Low(DeveloperAdmissionResource.DiskBytes);
        await engine.StartAsync();
        await engine.StopActiveRunAsync(DeveloperMissionStopIntent.Budget);
        var saved = fixture.Store.LoadMission(id)!;
        Assert.True(saved.ResourceAdmissionDeferral!.MatchesPause(saved));
        Assert.DoesNotContain(fixture.Store.ReadEvents(id), e => e.Kind == DeveloperResourceAdmissionDeferral.CancelledEventKind);
    }

    [Fact]
    public async Task Owner_stop_during_the_status_read_wins_over_low_resources()
    {
        using var fixture = await Fixture.CreateAsync();
        await using var engine = fixture.Engine();
        var id = (await engine.InitializeOrResumeAsync()).MissionId;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Gateway.StatusRead = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
            return Low(DeveloperAdmissionResource.DiskBytes);
        };
        var loop = engine.StartAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stopping = engine.StopActiveRunAsync();
        release.SetResult();
        await Task.WhenAll(loop, stopping).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(engine.CurrentMission!.ResourceAdmissionDeferral);
        Assert.Null(engine.CurrentMission.ActiveTask);
        Assert.DoesNotContain(fixture.Store.ReadEvents(id), e => e.Kind == DeveloperResourceAdmissionDeferral.EventKind);
        Assert.Equal(0, fixture.Gateway.Completions);
        Assert.False(Directory.Exists(fixture.Options.WorktreesRoot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Blocked_and_review_boundaries_never_become_resource_continuations(bool review)
    {
        using var fixture = await Fixture.CreateAsync();
        DeveloperAutonomousMission saved;
        await using (var engine = fixture.Engine())
        {
            await engine.InitializeOrResumeAsync();
            await engine.RunSingleStepAsync();
            saved = engine.CurrentMission!;
        }
        saved = review ? saved with { ActiveTask = saved.ActiveTask! with { State = DeveloperMissionTaskState.ReviewPending } }
            : saved with { State = DeveloperAutonomousMissionState.Blocked, ActiveTask = null };
        fixture.Store.SaveMission(saved);
        fixture.Gateway.Status = Low(DeveloperAdmissionResource.DiskBytes);
        await using var resumed = fixture.Engine();
        await resumed.InitializeOrResumeAsync(saved.MissionId);
        await resumed.StartAsync();
        Assert.Null(resumed.CurrentMission!.ResourceAdmissionDeferral);
        Assert.Equal(review ? DeveloperAutonomousMissionState.Paused : DeveloperAutonomousMissionState.Blocked,
            resumed.CurrentMission.State);
        Assert.Equal(0, fixture.Gateway.Completions);
    }

    private static DeveloperDulcheStatus Healthy => new("ready", false,
        [new("worker", "Telemetry test worker", "loaded", null, 32768, 1, null, null),
         new("reviewer", "Telemetry test reviewer", "loaded", null, 32768, 1, null, null)],
        new(24000, 64000, 100L * 1024 * 1024 * 1024, null, []), 0);

    private static DeveloperDulcheStatus Low(DeveloperAdmissionResource resource) => Healthy with
    {
        Resources = resource == DeveloperAdmissionResource.MemoryMiB ? Healthy.Resources with { HostAvailableMiB = 100 }
            : Healthy.Resources with { DiskFreeBytes = 1024 }
    };

    private sealed class TelemetryGateway : IDeveloperModelGateway
    {
        internal DeveloperDulcheStatus Status { get; set; } = Healthy;
        internal Func<CancellationToken, Task<DeveloperDulcheStatus>>? StatusRead { get; set; }
        internal int StatusReads { get; private set; }
        internal int Measurements { get; private set; }
        internal int Completions { get; private set; }
        internal int Stops { get; private set; }
        internal string Reply { get; set; } = """{"op":"read_file","path":"src/Implementation.cs"}""";
        public Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default)
        { StatusReads++; return StatusRead?.Invoke(cancellationToken) ?? Task.FromResult(Status); }
        public Task<int> CountTokensAsync(string modelId, IReadOnlyList<DeveloperChatMessage> messages,
            CancellationToken cancellationToken = default) { Measurements++; return Task.FromResult(512); }
        public Task<DeveloperCompletionResult> StreamCompletionAsync(DeveloperCompletionRequest request,
            Action<DeveloperStreamChunk>? onChunk = null, Action<string>? onRunStarted = null,
            CancellationToken cancellationToken = default)
        {
            Completions++;
            onRunStarted?.Invoke("resource-software-test");
            return Task.FromResult(new DeveloperCompletionResult("resource-software-test", request.ModelId,
                Reply, "", "stop", 512, 32, 1, TimeSpan.Zero));
        }
        public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default)
        { Stops++; return Task.CompletedTask; }
    }

    private sealed class Fixture(DirectoryInfo root, DeveloperAutonomousMissionOptions options) : IDisposable
    {
        internal DeveloperAutonomousMissionOptions Options { get; } = options;
        internal DeveloperAutonomousMissionStore Store { get; } = new(options.StoreDirectory!);
        internal TelemetryGateway Gateway { get; } = new();
        internal DeveloperAutonomousMissionEngine Engine() => new(Options, Gateway, Store);
        internal static async Task<Fixture> CreateAsync()
        {
            var root = Directory.CreateTempSubdirectory("9to1-resource-admission-test-");
            try
            {
                var repo = Path.Combine(root.FullName, "repo");
                var programme = Path.Combine(root.FullName, "programme");
                Directory.CreateDirectory(Path.Combine(repo, "src"));
                Directory.CreateDirectory(Path.Combine(repo, "tests"));
                Directory.CreateDirectory(programme);
                File.WriteAllText(Path.Combine(repo, "src/Implementation.cs"), "// before\n");
                File.WriteAllText(Path.Combine(repo, "tests/Acceptance.cs"), "// acceptance\n");
                File.WriteAllText(Path.Combine(repo, "src/App.csproj"), "<Project />\n");
                File.WriteAllText(Path.Combine(repo, "tests/Acceptance.csproj"), "<Project />\n");
                File.WriteAllText(Path.Combine(programme, "requirement.md"), "## DEV-RESOURCE-001 — Preserve admitted work\n");
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo,
                    ["-c", "user.name=Resource Software Test", "-c", "user.email=test@local", "-c", "commit.gpgsign=false", "commit", "-m", "initial"]);
                return new(root, new DeveloperAutonomousMissionOptions
                {
                    RepositoryRoot = repo, ProgrammeDirectory = programme, StoreDirectory = Path.Combine(root.FullName, "store"),
                    WorktreesRoot = Path.Combine(root.FullName, "tasks"), Objective = "Retain this exact development objective",
                    WorkerModelId = "worker", SupervisorModelId = "reviewer", GuardedIntegration = false,
                    RequireSupervisorReview = false, MaxCompletionTokens = 128, MemoryFloorMiB = 12000, DiskFloorGiB = 70,
                    SdkLockPath = Path.Combine(root.FullName, "sdk.lock"), DotNetExecutable = Path.Combine(root.FullName, "must-not-run-dotnet"),
                    DefaultBuildProject = "src/App.csproj", DefaultTestProject = "tests/Acceptance.csproj"
                });
            }
            catch { root.Delete(true); throw; }
        }
        public void Dispose() => root.Delete(true);
    }
}
