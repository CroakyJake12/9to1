using System.Text.Json;
using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

/// <summary>Software fixtures: real Git/store, seeded blocked state, and a gateway that refuses every call.</summary>
public sealed class DeveloperBlockedTaskReworkTests
{
    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    public async Task Explicit_unbounded_rework_preserves_exhausted_cumulative_counts_and_original_failure(int turns)
    {
        using var fixture = await Fixture.CreateAsync();
        var original = fixture.Saved;
        fixture.Store.SaveMission(original with { BlockedTasks = [original.BlockedTasks[0] with
        {
            TurnCount = turns, BlockerReason = $"Reached the explicitly configured cumulative turn limit ({turns})."
        }] });
        var previous = fixture.Saved;
        var task = Assert.Single(previous.BlockedTasks);
        var history = File.ReadAllBytes(fixture.TranscriptPath);
        var verification = File.ReadAllBytes(fixture.VerificationPath);
        var source = File.ReadAllBytes(fixture.CandidatePath);
        await using var engine = fixture.Engine(fixture.Options with { MaxTurnsPerTask = null });

        var receipt = await engine.ReopenBlockedTaskForReworkAsync(fixture.Id, fixture.Request());

        var saved = fixture.Saved;
        Assert.Null(receipt.ConfiguredMaxTurnsPerTask);
        Assert.Equal(turns, receipt.CumulativeTurnCount);
        Assert.Equal(turns, saved.ActiveTask!.TurnCount);
        Assert.Equal(task.IdleTurns, saved.ActiveTask.IdleTurns);
        Assert.Equal(task.WorktreePath, saved.ActiveTask.WorktreePath);
        Assert.Equal(Json(task), Json(Assert.Single(saved.BlockedTasks)));
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        Assert.Equal(source, File.ReadAllBytes(fixture.CandidatePath));
        Assert.Equal(verification, File.ReadAllBytes(fixture.VerificationPath));
        Assert.Equal(history, File.ReadAllBytes(fixture.TranscriptPath).Take(history.Length).ToArray());
        var persisted = JsonSerializer.Deserialize<DeveloperBlockedTaskReworkReceipt>(
            File.ReadAllBytes(Path.Combine(fixture.ReceiptsDirectory, receipt.ReworkId + ".json")),
            DeveloperAutonomousMissionStore.JsonOptions)!;
        Assert.Null(persisted.ConfiguredMaxTurnsPerTask);
        Assert.Equal(turns, persisted.PreviousTask.TurnCount);
        Assert.Contains(fixture.Store.ReadTranscript(fixture.Id), message => message.Content.Contains(
            "selected policy has no cumulative turn ceiling", StringComparison.Ordinal));
        Assert.True(fixture.Store.VerifyTranscriptIntegrity(fixture.Id, out var error), error);
        Assert.False(engine.IsRunning);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Explicit_rework_preserves_worktree_history_counters_and_archived_failure(bool selectedPolicy)
    {
        using var fixture = await Fixture.CreateAsync(selectedPolicy);
        var old = fixture.Saved;
        var previousTask = old.BlockedTasks[0];
        var source = File.ReadAllBytes(fixture.CandidatePath);
        var transcript = File.ReadAllBytes(fixture.TranscriptPath);
        var oldVerification = File.ReadAllBytes(fixture.VerificationPath);
        var registered = await DeveloperAutonomousWorkspaceTools.RunGitAsync(fixture.Options.RepositoryRoot, ["worktree", "list", "--porcelain"]);
        await using var engine = fixture.Engine();

        var receipt = await engine.ReopenBlockedTaskForReworkAsync(old.MissionId, fixture.Request());

        var saved = fixture.Saved;
        var active = Assert.IsType<DeveloperMissionTask>(saved.ActiveTask);
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        Assert.Equal(DeveloperMissionTaskState.ReworkRequired, active.State);
        Assert.Equal(previousTask.TaskId, active.TaskId);
        Assert.Equal(previousTask.WorktreePath, active.WorktreePath);
        Assert.Equal(previousTask.BaseRevision, active.BaseRevision);
        Assert.Equal(previousTask.DiffSha256, active.DiffSha256);
        Assert.Equal(32, active.TurnCount);
        Assert.Equal(2, active.IdleTurns);
        Assert.Equal(receipt.ReworkId, active.ReworkId);
        Assert.Equal(32, receipt.CumulativeTurnCount);
        Assert.Equal(64, receipt.ConfiguredMaxTurnsPerTask);
        Assert.Equal(2, receipt.PreservedIdleTurns);
        Assert.Equal(old.Objective, saved.Objective);
        Assert.Equal(old.CurrentRevision, saved.CurrentRevision);
        Assert.Equal(Json(old.InvocationPolicy), Json(saved.InvocationPolicy));
        Assert.Equal(Json(previousTask), Json(Assert.Single(saved.BlockedTasks)));
        Assert.Single(saved.AllTasks);
        Assert.Equal(1, saved.ArchivedBlockedAttemptCount);
        Assert.Equal(0, saved.UnresolvedBlockedTaskCount);
        Assert.DoesNotContain(previousTask.RecordIds[0], saved.BlockedRecordIds);
        Assert.Equal(source, File.ReadAllBytes(fixture.CandidatePath));
        Assert.Equal(oldVerification, File.ReadAllBytes(fixture.VerificationPath));
        Assert.Equal(transcript, File.ReadAllBytes(fixture.TranscriptPath).Take(transcript.Length).ToArray());
        Assert.True(fixture.Store.VerifyTranscriptIntegrity(saved.MissionId, out var error), error);
        Assert.Equal(registered, await DeveloperAutonomousWorkspaceTools.RunGitAsync(fixture.Options.RepositoryRoot, ["worktree", "list", "--porcelain"]));
        var checkpoint = saved.Checkpoints[^1];
        Assert.Equal(active.TaskId, checkpoint.TaskId);
        Assert.Equal(active.WorktreePath, checkpoint.WorktreePath);
        Assert.Equal(active.DiffSha256, checkpoint.DiffSha256);
        Assert.Contains(fixture.Store.ReadEvents(saved.MissionId), ev => ev.Kind == "blocked_task_reopened" && ev.Details == receipt.ReworkId);
        Assert.False(engine.IsRunning);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Theory]
    [InlineData("task")]
    [InlineData("base")]
    [InlineData("revision")]
    [InlineData("diff")]
    [InlineData("history")]
    [InlineData("policy")]
    [InlineData("turns")]
    [InlineData("snapshot")]
    public async Task Stale_reviewed_pins_refuse_without_changing_canonical_state(string field)
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        request = field switch
        {
            "task" => request with { TaskId = "different-task" },
            "base" => request with { ExpectedBaseRevision = new string('0', 40) },
            "revision" => request with { ExpectedCurrentRevision = new string('0', 40) },
            "diff" => request with { ExpectedDiffSha256 = new string('0', 64) },
            "history" => request with { ExpectedHistoryChainHead = new string('0', 64) },
            "policy" => request with { ExpectedInvocationPolicySha256 = new string('0', 64) },
            "snapshot" => request with { ExpectedTaskSnapshotSha256 = new string('0', 64) },
            _ => request with { ExpectedTurnCount = 31 }
        };
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, request));
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Theory]
    [InlineData(32, 5)]
    [InlineData(31, 5)]
    [InlineData(64, 2)]
    [InlineData(null, 2)]
    public async Task Configured_cumulative_or_idle_limit_cannot_be_reset_or_silently_extended(int? turns, int idle)
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine(fixture.Options with { MaxTurnsPerTask = turns, MaxIdleTurns = idle });
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, fixture.Request()));
        fixture.AssertUnchanged(before);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("owned-run")]
    [InlineData("uncertain")]
    [InlineData("completed")]
    [InlineData("pending-no-progress")]
    public async Task Ineligible_or_unsettled_mission_refuses_before_any_rework_write(string state)
    {
        using var fixture = await Fixture.CreateAsync();
        var saved = fixture.Saved;
        fixture.Store.SaveMission(state switch
        {
            "active" => saved with { ActiveTask = saved.BlockedTasks[0] },
            "owned-run" => saved with { ActiveDulcheRunId = "unsettled-owned-run" },
            "uncertain" => saved with { CompletionStopUnconfirmed = true },
            "pending-no-progress" => saved with { BlockedTasks = [saved.BlockedTasks[0] with
            {
                NoProgressReview = new("retained-pending-review", 32, 2, saved.BlockedTasks[0].DiffSha256, DateTimeOffset.UtcNow)
            }] },
            _ => saved with { CompletedRecordIds = saved.BlockedTasks[0].RecordIds }
        });
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, fixture.Request()));
        fixture.AssertUnchanged(before);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("repository")]
    [InlineData("policy")]
    [InlineData("task-metadata")]
    public async Task Changed_source_or_worktree_or_policy_cannot_be_admitted(string fault)
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        if (fault == "source") File.AppendAllText(fixture.CandidatePath, "// unreviewed drift\n");
        if (fault == "repository")
        {
            var saved = fixture.Saved;
            fixture.Store.SaveMission(saved with { BlockedTasks = [saved.BlockedTasks[0] with { WorktreePath = fixture.Options.RepositoryRoot }] });
            // Even a freshly inspected snapshot cannot make the parent checkout
            // an eligible retained isolated worktree.
            request = fixture.Request();
        }
        if (fault == "task-metadata")
        {
            var saved = fixture.Saved;
            fixture.Store.SaveMission(saved with { BlockedTasks = [saved.BlockedTasks[0] with { Focus = "Changed task despite identical source bytes" }] });
        }
        var options = fault == "policy"
            ? fixture.Options with { InvocationPolicy = fixture.Options.InvocationPolicy! with { TestFilter = "DifferentFilter" } }
            : fixture.Options;
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine(options);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, request));
        fixture.AssertUnchanged(before);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Matching_diff_pin_does_not_authorize_an_out_of_scope_change(bool selectedPolicy)
    {
        using var fixture = await Fixture.CreateAsync(selectedPolicy);
        var saved = fixture.Saved;
        var task = saved.BlockedTasks[0];
        File.WriteAllText(Path.Combine(task.WorktreePath!, "unassigned.cs"), "// outside selected files\n");
        var diff = await DeveloperAutonomousWorkspaceTools.CaptureDiffAsync(task.WorktreePath!);
        fixture.Store.SaveMission(saved with { BlockedTasks = [task with
            { DiffSha256 = diff.DiffSha256, DiffText = diff.UnifiedDiff, ChangedPaths = diff.ChangedPaths }] });
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, fixture.Request()));
        fixture.AssertUnchanged(before);
    }

    [Fact]
    public async Task Legacy_task_scope_checks_the_source_of_a_tracked_rename()
    {
        using var fixture = await Fixture.CreateAsync(selectedPolicy: false);
        var saved = fixture.Saved;
        var task = saved.BlockedTasks[0];
        await DeveloperAutonomousWorkspaceTools.RunGitAsync(task.WorktreePath!, ["mv", "src/Target.cs", "src/Renamed.cs"]);
        var diff = await DeveloperAutonomousWorkspaceTools.CaptureDiffAsync(task.WorktreePath!);
        Assert.Contains("src/Renamed.cs", diff.ChangedPaths);
        Assert.DoesNotContain("src/Target.cs", diff.ChangedPaths);
        fixture.Store.SaveMission(saved with { BlockedTasks = [task with
        {
            AllowedSourcePaths = ["src/Renamed.cs"],
            DiffSha256 = diff.DiffSha256, DiffText = diff.UnifiedDiff, ChangedPaths = diff.ChangedPaths
        }] });
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, fixture.Request()));
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Fact]
    public async Task Latest_archived_attempt_and_current_projection_use_the_same_order_without_losing_history()
    {
        using var fixture = await Fixture.CreateAsync();
        var saved = fixture.Saved;
        var old = saved.BlockedTasks[0];
        var latest = old with { TurnCount = 64, CompletedAt = old.CompletedAt!.Value.AddMinutes(1) };
        fixture.Store.SaveMission(saved with { BlockedTasks = [latest, old] });
        Assert.Equal(64, Assert.Single(fixture.Saved.AllTasks).TurnCount);
        Assert.Equal(2, fixture.Saved.ArchivedBlockedAttemptCount);
        Assert.Equal(1, fixture.Saved.UnresolvedBlockedTaskCount);
        var request = fixture.Request() with
        {
            ExpectedTurnCount = 64,
            ExpectedTaskSnapshotSha256 = DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(latest)
        };
        await using var engine = fixture.Engine(fixture.Options with { MaxTurnsPerTask = 96 });
        var receipt = await engine.ReopenBlockedTaskForReworkAsync(fixture.Id, request);
        Assert.Equal(Json(latest), Json(receipt.PreviousTask));
        var reopened = fixture.Saved;
        Assert.Equal(64, Assert.Single(reopened.AllTasks).TurnCount);
        Assert.Equal(2, reopened.ArchivedBlockedAttemptCount);
        Assert.Equal(Json(new[] { latest, old }), Json(reopened.BlockedTasks));
        Assert.Equal(0, reopened.UnresolvedBlockedTaskCount);
        var completed = reopened with
        {
            ActiveTask = null,
            CompletedTasks = [reopened.ActiveTask! with { State = DeveloperMissionTaskState.Integrated }],
            CompletedRecordIds = old.RecordIds
        };
        Assert.Equal(DeveloperMissionTaskState.Integrated, Assert.Single(completed.AllTasks).State);
        Assert.Equal(2, completed.ArchivedBlockedAttemptCount);
        Assert.Equal(0, completed.UnresolvedBlockedTaskCount);
    }

    [Fact]
    public async Task Replay_is_refused_and_future_review_preserves_the_original_receipt()
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        var reviewBytes = File.ReadAllBytes(fixture.ReviewPath);
        string reworkId;
        await using (var engine = fixture.Engine())
        {
            var receipt = await engine.ReopenBlockedTaskForReworkAsync(fixture.Id, request);
            reworkId = receipt.ReworkId;
            var beforeReplay = fixture.CanonicalBytes();
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, request));
            fixture.AssertUnchanged(beforeReplay);
            await engine.RejectActiveTaskForReworkAsync("Additional explicit review of the same retained attempt.");
        }
        Assert.Equal(reviewBytes, File.ReadAllBytes(fixture.ReviewPath));
        Assert.True(File.Exists(Path.Combine(fixture.ReceiptsDirectory, "task-rework-" + reworkId + "-review.json")));
        var before = fixture.CanonicalBytes();
        await using var repeated = fixture.Engine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => repeated.ReopenBlockedTaskForReworkAsync(fixture.Id, request));
        fixture.AssertUnchanged(before);
    }

    [Fact]
    public async Task Prepared_receipt_failure_prevents_history_or_state_changes()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.CanonicalBytes();
        var retained = fixture.ReceiptsDirectory + "-retained";
        Directory.Move(fixture.ReceiptsDirectory, retained);
        File.WriteAllText(fixture.ReceiptsDirectory, "software fixture blocks directory creation");
        await using var engine = fixture.Engine();
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, fixture.Request()));
        }
        finally
        {
            File.Delete(fixture.ReceiptsDirectory);
            Directory.Move(retained, fixture.ReceiptsDirectory);
        }
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Fact]
    public async Task Cancellation_after_intent_retains_blocked_state_and_requires_fresh_history_pin()
    {
        using var fixture = await Fixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        var request = fixture.Request();
        await using (var engine = fixture.Engine())
        {
            engine.MissionChanged += mission =>
            {
                if (mission.TranscriptChainHead != request.ExpectedHistoryChainHead) cancellation.Cancel();
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, request, cancellation.Token));
        }
        var saved = fixture.Saved;
        Assert.Equal(DeveloperAutonomousMissionState.Blocked, saved.State);
        Assert.Null(saved.ActiveTask);
        Assert.Equal(32, Assert.Single(saved.BlockedTasks).TurnCount);
        Assert.NotEqual(request.ExpectedHistoryChainHead, saved.TranscriptChainHead);
        Assert.DoesNotContain(fixture.Store.ReadEvents(fixture.Id), ev => ev.Kind == "blocked_task_reopened");
        await using var retry = fixture.Engine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => retry.ReopenBlockedTaskForReworkAsync(fixture.Id, request));
        var result = await retry.ReopenBlockedTaskForReworkAsync(fixture.Id, fixture.Request());
        Assert.Equal(32, result.CumulativeTurnCount);
        Assert.Equal(DeveloperAutonomousMissionState.Paused, fixture.Saved.State);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Fact]
    public async Task Final_event_failure_retains_inspectable_paused_state_without_dispatch()
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        var originalEvents = fixture.EventsPath + ".retained";
        var injected = false;
        await using (var engine = fixture.Engine())
        {
            engine.MissionChanged += mission =>
            {
                if (injected || mission.ActiveTask?.ReworkId is null) return;
                File.Move(fixture.EventsPath, originalEvents);
                Directory.CreateDirectory(fixture.EventsPath);
                injected = true;
            };
            Exception? failure;
            try { failure = await Record.ExceptionAsync(() => engine.ReopenBlockedTaskForReworkAsync(fixture.Id, request)); }
            finally
            {
                if (injected)
                {
                    Directory.Delete(fixture.EventsPath);
                    File.Move(originalEvents, fixture.EventsPath);
                }
            }
            Assert.True(injected);
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
            Assert.False(engine.IsRunning);
        }
        var saved = fixture.Saved;
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        var active = Assert.IsType<DeveloperMissionTask>(saved.ActiveTask);
        Assert.Equal(32, active.TurnCount);
        Assert.True(File.Exists(Path.Combine(fixture.ReceiptsDirectory, active.ReworkId + ".json")));
        Assert.DoesNotContain(fixture.Store.ReadEvents(fixture.Id), ev => ev.Kind == "blocked_task_reopened");
        var before = fixture.CanonicalBytes();
        await using var repeated = fixture.Engine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => repeated.ReopenBlockedTaskForReworkAsync(fixture.Id, request));
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, DeveloperAutonomousMissionStore.JsonOptions);

    private sealed class RefusingGateway : IDeveloperModelGateway
    {
        internal int Calls { get; private set; }
        private Exception Refuse() { Calls++; return new InvalidOperationException("Recovery must not call a model gateway."); }
        public Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default) => Task.FromException<DeveloperDulcheStatus>(Refuse());
        public Task<int> CountTokensAsync(string modelId, IReadOnlyList<DeveloperChatMessage> messages, CancellationToken cancellationToken = default) => Task.FromException<int>(Refuse());
        public Task<DeveloperCompletionResult> StreamCompletionAsync(DeveloperCompletionRequest request,
            Action<DeveloperStreamChunk>? onChunk = null, Action<string>? onRunStarted = null,
            CancellationToken cancellationToken = default) => Task.FromException<DeveloperCompletionResult>(Refuse());
        public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default) => Task.FromException(Refuse());
    }

    private sealed class Fixture(DirectoryInfo root, DeveloperAutonomousMissionOptions options) : IDisposable
    {
        internal const string MissionId = "blocked-rework-mission";
        internal string Id => MissionId;
        internal DeveloperAutonomousMissionOptions Options { get; } = options;
        internal DeveloperAutonomousMissionStore Store { get; } = new(options.StoreDirectory!);
        internal RefusingGateway Gateway { get; } = new();
        internal DeveloperAutonomousMission Saved => Store.LoadMission(Id)!;
        internal string CandidatePath => Path.Combine(Options.WorktreesRoot!, "task-rework", "tests", "TargetTests.cs");
        internal string MissionDirectory => Store.GetMissionDirectory(Id);
        internal string TranscriptPath => Path.Combine(MissionDirectory, "transcript.jsonl");
        internal string EventsPath => Path.Combine(MissionDirectory, "events.jsonl");
        internal string ReceiptsDirectory => Path.Combine(MissionDirectory, "receipts");
        internal string VerificationPath => Path.Combine(ReceiptsDirectory, "task-rework-verify.json");
        internal string ReviewPath => Path.Combine(ReceiptsDirectory, "task-rework-review.json");
        internal DeveloperAutonomousMissionEngine Engine(DeveloperAutonomousMissionOptions? selected = null) => new(selected ?? Options, Gateway, Store);
        internal DeveloperBlockedTaskReworkRequest Request()
        {
            var mission = Saved; var task = mission.BlockedTasks[^1];
            return new(task.TaskId, task.BaseRevision!, mission.CurrentRevision, task.DiffSha256,
                mission.TranscriptChainHead, DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(mission.RepositoryRoot, mission.InvocationPolicy),
                task.TurnCount, "Explicitly continue the retained compiler repair under the selected cumulative limit.",
                DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(task));
        }
        internal Dictionary<string, byte[]> CanonicalBytes() => new[]
        {
            Path.Combine(MissionDirectory, "mission.json"), TranscriptPath, EventsPath,
            VerificationPath, ReviewPath, CandidatePath
        }.ToDictionary(path => path, File.ReadAllBytes);
        internal void AssertUnchanged(Dictionary<string, byte[]> before)
        {
            foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        }

        internal static async Task<Fixture> CreateAsync(bool selectedPolicy = true)
        {
            var root = Directory.CreateTempSubdirectory("9to1-blocked-rework-software-test-");
            try
            {
                var repo = Path.Combine(root.FullName, "repo"); var programme = Path.Combine(root.FullName, "programme");
                Directory.CreateDirectory(Path.Combine(repo, "src")); Directory.CreateDirectory(Path.Combine(repo, "tests"));
                Directory.CreateDirectory(programme);
                File.WriteAllText(Path.Combine(repo, "src", "Target.cs"), "// implementation\n");
                File.WriteAllText(Path.Combine(repo, "tests", "TargetTests.cs"), "// tests\n");
                File.WriteAllText(Path.Combine(repo, "src", "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(repo, "tests", "Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo,
                    ["-c", "user.name=Rework Software Test", "-c", "user.email=test@local", "-c", "commit.gpgsign=false", "commit", "-m", "initial"]);
                var revision = await DeveloperAutonomousWorkspaceTools.ResolveHeadRevisionAsync(repo);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["branch", "rework-integration", revision]);
                var worktrees = Path.Combine(root.FullName, "worktrees"); var worktree = Path.Combine(worktrees, "task-rework");
                await DeveloperAutonomousWorkspaceTools.PrepareIsolatedWorktreeAsync(repo, worktree, revision);
                File.AppendAllText(Path.Combine(worktree, "tests", "TargetTests.cs"), "// retained compiler repair\n");
                var diff = await DeveloperAutonomousWorkspaceTools.CaptureDiffAsync(worktree);
                var policy = new DeveloperAutonomousInvocationPolicy
                {
                    AllowedSourcePaths = ["src/Target.cs"], AllowedTestPaths = ["tests/TargetTests.cs"],
                    BuildProject = "src/App.csproj", TestProject = "tests/Tests.csproj"
                };
                var options = new DeveloperAutonomousMissionOptions
                {
                    RepositoryRoot = repo, ProgrammeDirectory = programme, StoreDirectory = Path.Combine(root.FullName, "store"),
                    WorktreesRoot = worktrees, IntegrationBranch = "rework-integration", Objective = "Preserve and verify this exact task",
                    WorkerModelId = "worker", SupervisorModelId = "reviewer", MaxTurnsPerTask = 64, MaxIdleTurns = 5,
                    DotNetExecutable = Path.Combine(root.FullName, "must-not-run-dotnet"),
                    InvocationPolicy = selectedPolicy ? policy : null
                };
                var fixture = new Fixture(root, options);
                var task = new DeveloperMissionTask
                {
                    TaskId = "task-rework", ModuleId = "DEV", Title = "Retained task", RecordIds = ["DEV-REWORK-001"],
                    Focus = "Original focused objective", AcceptanceCriteria = "Exact build and tests pass",
                    AllowedSourcePaths = selectedPolicy ? policy.AllowedSourcePaths : ["src"],
                    AllowedTestPaths = selectedPolicy ? policy.AllowedTestPaths : ["tests"],
                    BuildProject = policy.BuildProject, TestProject = policy.TestProject,
                    WorktreePath = worktree, BaseRevision = revision, CurrentRevision = revision,
                    DiffSha256 = diff.DiffSha256, DiffText = diff.UnifiedDiff, ChangedPaths = diff.ChangedPaths,
                    State = DeveloperMissionTaskState.Blocked, TurnCount = 32, IdleTurns = 2,
                    BlockerReason = "Exceeded maximum turns (32) without verified completion.", CompletedAt = DateTimeOffset.UtcNow
                };
                var history = fixture.Store.AppendTranscriptMessage(MissionId, "user", "Retained original objective and failed compiler evidence.");
                fixture.Store.SaveMission(new DeveloperAutonomousMission
                {
                    MissionId = MissionId, Name = "Recovery software fixture", Objective = options.Objective!,
                    RepositoryRoot = repo, ProgrammeDirectory = programme, IntegrationBranch = options.IntegrationBranch!,
                    BaseRevision = revision, CurrentRevision = revision, WorkerModelId = options.WorkerModelId,
                    SupervisorModelId = options.SupervisorModelId, InvocationPolicy = options.InvocationPolicy,
                    State = DeveloperAutonomousMissionState.Blocked, BlockedTasks = [task], BlockedRecordIds = task.RecordIds,
                    TranscriptCount = history.Index + 1, TranscriptChainHead = history.ChainSha256
                });
                fixture.Store.AppendEvent(MissionId, "task_blocked", "Original exhausted attempt", task.TaskId);
                fixture.Store.SaveReceipt(MissionId, "task-rework-verify", new { outcome = "failed", code = "CS0509", diff = diff.DiffSha256 });
                fixture.Store.SaveReceipt(MissionId, "task-rework-review", new { approved = false, reason = "Original retained finding" });
                return fixture;
            }
            catch { root.Delete(true); throw; }
        }
        public void Dispose() => root.Delete(true);
    }
}
