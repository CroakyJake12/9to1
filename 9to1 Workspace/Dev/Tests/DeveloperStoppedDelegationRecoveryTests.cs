using System.Security.Cryptography;
using System.Text.Json;
using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

/// <summary>Real disposable Git/store recovery boundaries; no SDK or inference is called.</summary>
public sealed class DeveloperStoppedDelegationRecoveryTests
{
    [Fact]
    public async Task Exact_stopped_advisory_recovery_preserves_verified_candidate_counters_and_failed_history()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.CanonicalBytes();
        var original = fixture.Saved;
        var task = original.ActiveTask!;
        var request = fixture.Request();
        await using var engine = fixture.Engine();

        var receipt = await engine.RecoverStoppedDelegationAsync(fixture.Id, request);

        var saved = fixture.Saved;
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        Assert.Null(saved.LastError);
        Assert.Equal(Json(task), Json(saved.ActiveTask));
        Assert.Equal(63, saved.ActiveTask!.TurnCount);
        Assert.Equal(0, saved.ActiveTask.IdleTurns);
        Assert.Equal(Json(original.BlockedTasks), Json(saved.BlockedTasks));
        Assert.Equal(Json(original), Json(receipt.PreviousMission));
        Assert.Equal(original.Objective, saved.Objective);
        Assert.Equal(original.CurrentRevision, saved.CurrentRevision);
        Assert.Equal(original.WorkerModelId, saved.WorkerModelId);
        Assert.Equal(original.SupervisorModelId, saved.SupervisorModelId);
        Assert.Equal(Json(original.InvocationPolicy), Json(saved.InvocationPolicy));
        Assert.Equal(before[fixture.CandidatePath], File.ReadAllBytes(fixture.CandidatePath));
        Assert.Equal(before[fixture.VerificationPath], File.ReadAllBytes(fixture.VerificationPath));
        Assert.Equal(before[fixture.TranscriptPath], File.ReadAllBytes(fixture.TranscriptPath).Take(before[fixture.TranscriptPath].Length).ToArray());
        Assert.Equal(before[fixture.EventsPath], File.ReadAllBytes(fixture.EventsPath).Take(before[fixture.EventsPath].Length).ToArray());
        Assert.Equal(Digest(before[fixture.VerificationPath]), receipt.VerificationReceiptSha256);
        Assert.Equal(task.DiffSha256, receipt.CapturedDiffSha256);
        var checkpoint = Assert.Single(saved.Checkpoints);
        Assert.Equal(task.TaskId, checkpoint.TaskId);
        Assert.Equal(task.WorktreePath, checkpoint.WorktreePath);
        Assert.Equal(task.DiffSha256, checkpoint.DiffSha256);
        Assert.Equal(saved.TranscriptChainHead, checkpoint.HistoryChainHead);
        Assert.Equal(saved.TranscriptCount, checkpoint.HistoryMessageCount);
        Assert.Equal("stopped_delegation_recovery_prepared", checkpoint.Reason);
        var finished = Assert.Single(fixture.Store.ReadEvents(fixture.Id), value => value.Kind == "stopped_delegation_recovered");
        Assert.Equal(receipt.RecoveryId, finished.Details);
        var persisted = JsonSerializer.Deserialize<DeveloperStoppedDelegationRecoveryReceipt>(
            File.ReadAllBytes(Path.Combine(fixture.MissionDirectory, "receipts", receipt.RecoveryId + ".json")),
            DeveloperAutonomousMissionStore.JsonOptions)!;
        Assert.Equal(Json(original), Json(persisted.PreviousMission));
        Assert.Equal(request, persisted.Request);
        Assert.Equal(original.TranscriptCount + 1, saved.TranscriptCount);
        Assert.True(fixture.Store.VerifyTranscriptIntegrity(fixture.Id, out var error), error);
        Assert.Empty(saved.DelegatedRuns);
        Assert.Empty(saved.CompletedTasks);
        Assert.False(engine.IsRunning);
        Assert.Equal(0, fixture.Gateway.Calls);
        Assert.Equal(original.BaseRevision, await DeveloperAutonomousWorkspaceTools.ResolveHeadRevisionAsync(task.WorktreePath!));
    }

    [Theory]
    [InlineData("mission")]
    [InlineData("task")]
    [InlineData("history")]
    [InlineData("diff")]
    [InlineData("events")]
    [InlineData("stop-run")]
    [InlineData("stop-sequence")]
    [InlineData("stop-hash")]
    [InlineData("failure-sequence")]
    [InlineData("failure-hash")]
    [InlineData("assistant-index")]
    [InlineData("assistant-hash")]
    public async Task Every_reviewed_failure_pin_refuses_stale_input_without_writes(string stale)
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        var wrong = new string('f', 64);
        request = stale switch
        {
            "mission" => request with { ExpectedMissionSnapshotSha256 = wrong },
            "task" => request with { TaskPins = request.TaskPins with { ExpectedTaskSnapshotSha256 = wrong } },
            "history" => request with { TaskPins = request.TaskPins with { ExpectedHistoryChainHead = wrong } },
            "diff" => request with { TaskPins = request.TaskPins with { ExpectedDiffSha256 = wrong } },
            "events" => request with { ExpectedEventsFileSha256 = wrong },
            "stop-run" => request with { ExpectedStoppedRunId = "another-owned-run" },
            "stop-sequence" => request with { ExpectedStopEventSequence = 2 },
            "stop-hash" => request with { ExpectedStopEventSha256 = wrong },
            "failure-sequence" => request with { ExpectedFailureEventSequence = 3 },
            "failure-hash" => request with { ExpectedFailureEventSha256 = wrong },
            "assistant-index" => request with { ExpectedAssistantMessageIndex = 0 },
            _ => request with { ExpectedAssistantMessageSha256 = wrong }
        };
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine();
        var error = await Record.ExceptionAsync(() => engine.RecoverStoppedDelegationAsync(fixture.Id, request));
        Assert.True(error is InvalidOperationException or InvalidDataException, error?.ToString());
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("integrating")]
    [InlineData("unverified")]
    [InlineData("zero-tests")]
    [InlineData("owned-run")]
    [InlineData("uncertain")]
    [InlineData("pending-advisory")]
    [InlineData("completed-advisory")]
    public async Task Ineligible_state_cannot_become_a_general_failed_mission_resume(string state)
    {
        using var fixture = await Fixture.CreateAsync();
        var mission = fixture.Saved;
        var task = mission.ActiveTask!;
        var marker = new DeveloperNoProgressReview("retained-review", task.TurnCount, task.IdleTurns,
            task.DiffSha256, DateTimeOffset.UtcNow);
        mission = state switch
        {
            "paused" => mission with { State = DeveloperAutonomousMissionState.Paused },
            "integrating" => mission with { State = DeveloperAutonomousMissionState.Integrating },
            "unverified" => mission with { ActiveTask = task with { Verification = task.Verification! with { TestsSucceeded = false } } },
            "zero-tests" => mission with { ActiveTask = task with { Verification = task.Verification! with { TestsPassed = 0 } } },
            "owned-run" => mission with { ActiveDulcheRunId = "still-owned" },
            "uncertain" => mission with { CompletionStopUnconfirmed = true },
            "pending-advisory" => mission with { ActiveTask = task with { NoProgressReview = marker } },
            _ => mission with { ActiveTask = task with { NoProgressReview = marker with { CompletedAt = DateTimeOffset.UtcNow } } }
        };
        fixture.Store.SaveMission(mission);
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RecoverStoppedDelegationAsync(fixture.Id, fixture.Request()));
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("malformed")]
    [InlineData("duplicate")]
    [InlineData("noncontiguous")]
    public async Task Malformed_complete_event_history_is_not_hidden_by_the_display_tail_reader(string fault)
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        var raw = File.ReadAllText(fixture.EventsPath);
        raw = fault switch
        {
            "null" => "null\n" + raw,
            "malformed" => "{broken\n" + raw,
            "duplicate" => raw.Replace("\"sequence\":1", "\"sequence\":1,\"sequence\":1", StringComparison.Ordinal),
            _ => raw.Replace("\"sequence\":1", "\"sequence\":9", StringComparison.Ordinal)
        };
        File.WriteAllText(fixture.EventsPath, raw);
        request = request with { ExpectedEventsFileSha256 = Digest(File.ReadAllBytes(fixture.EventsPath)) };
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine();
        var error = await Record.ExceptionAsync(() => engine.RecoverStoppedDelegationAsync(fixture.Id, request));
        Assert.True(error is InvalidDataException or JsonException, error?.ToString());
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Fact]
    public async Task Transcript_null_hole_is_rejected_even_by_a_legacy_store_that_omits_it()
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        File.AppendAllText(fixture.TranscriptPath, "null\n");
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine();
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.RecoverStoppedDelegationAsync(fixture.Id, request));
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Theory]
    [InlineData("candidate")]
    [InlineData("verification-receipt")]
    [InlineData("later-action")]
    [InlineData("accepted-tool-result")]
    [InlineData("mutating-assistant")]
    public async Task Later_effect_or_changed_candidate_cannot_be_replayed_as_an_unfinished_delegate(string change)
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        if (change == "candidate") File.AppendAllText(fixture.CandidatePath, "// changed after review\n");
        else if (change == "verification-receipt")
            fixture.Store.SaveReceipt(fixture.Id, Fixture.VerificationName, fixture.Saved.ActiveTask!.Verification! with { TestsPassed = 99 });
        else if (change == "later-action")
        {
            fixture.Store.AppendEvent(fixture.Id, "delegation_completed", "A later completed result must be inspected.", Fixture.TaskId);
            request = request with { ExpectedEventsFileSha256 = Digest(File.ReadAllBytes(fixture.EventsPath)) };
        }
        else
        {
            var message = change == "mutating-assistant"
                ? fixture.Store.AppendTranscriptMessage(fixture.Id, "assistant", "{\"op\":\"edit_file\",\"path\":\"src/Target.cs\"}")
                : fixture.Store.AppendTranscriptMessage(fixture.Id, "user", "TOOL RECEIPT: delegate already completed.");
            fixture.Store.SaveMission(fixture.Saved with { TranscriptCount = message.Index + 1, TranscriptChainHead = message.ChainSha256 });
            request = fixture.Request();
        }
        var before = fixture.CanonicalBytes();
        await using var engine = fixture.Engine();
        var error = await Record.ExceptionAsync(() => engine.RecoverStoppedDelegationAsync(fixture.Id, request));
        Assert.True(error is InvalidOperationException or InvalidDataException, error?.ToString());
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Fact]
    public async Task Repeating_success_cannot_recover_again_or_rewrite_prepared_evidence()
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        await using (var engine = fixture.Engine()) await engine.RecoverStoppedDelegationAsync(fixture.Id, request);
        var before = fixture.CanonicalBytes();
        var receipts = Directory.GetFiles(Path.Combine(fixture.MissionDirectory, "receipts")).ToDictionary(path => path, File.ReadAllBytes);
        await using var repeated = fixture.Engine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => repeated.RecoverStoppedDelegationAsync(fixture.Id, request));
        fixture.AssertUnchanged(before);
        foreach (var (path, bytes) in receipts) Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(receipts.Count, Directory.GetFiles(Path.Combine(fixture.MissionDirectory, "receipts")).Length);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Fact]
    public async Task Cancellation_before_admission_preserves_every_canonical_byte()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.CanonicalBytes();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await using var engine = fixture.Engine();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RecoverStoppedDelegationAsync(fixture.Id, fixture.Request(), cancellation.Token));
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Fact]
    public async Task Cancellation_after_intent_preserves_failed_state_and_refuses_automatic_replay()
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        var original = fixture.Saved;
        var source = File.ReadAllBytes(fixture.CandidatePath);
        using var cancellation = new CancellationTokenSource();
        await using (var engine = fixture.Engine())
        {
            engine.MissionChanged += mission => { if (mission.TranscriptCount > original.TranscriptCount) cancellation.Cancel(); };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RecoverStoppedDelegationAsync(fixture.Id, request, cancellation.Token));
        }
        var saved = fixture.Saved;
        Assert.Equal(DeveloperAutonomousMissionState.Failed, saved.State);
        Assert.Equal(Json(original.ActiveTask), Json(saved.ActiveTask));
        Assert.Equal(source, File.ReadAllBytes(fixture.CandidatePath));
        Assert.Equal(original.TranscriptCount + 1, saved.TranscriptCount);
        Assert.DoesNotContain(fixture.Store.ReadEvents(fixture.Id), value => value.Kind == "stopped_delegation_recovered");
        var before = fixture.CanonicalBytes();
        await using var repeated = fixture.Engine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => repeated.RecoverStoppedDelegationAsync(fixture.Id, request));
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    [Fact]
    public async Task Final_event_failure_retains_inspectable_paused_state_without_replaying_the_delegation()
    {
        using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        var retainedEvents = fixture.EventsPath + ".retained";
        var injected = false;
        await using (var engine = fixture.Engine())
        {
            engine.MissionChanged += mission =>
            {
                if (injected || mission.State != DeveloperAutonomousMissionState.Paused) return;
                File.Move(fixture.EventsPath, retainedEvents);
                Directory.CreateDirectory(fixture.EventsPath);
                injected = true;
            };
            Exception? failure;
            try { failure = await Record.ExceptionAsync(() => engine.RecoverStoppedDelegationAsync(fixture.Id, request)); }
            finally
            {
                if (injected) { Directory.Delete(fixture.EventsPath); File.Move(retainedEvents, fixture.EventsPath); }
            }
            Assert.True(injected);
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        }
        Assert.Equal(DeveloperAutonomousMissionState.Paused, fixture.Saved.State);
        Assert.Equal(63, fixture.Saved.ActiveTask!.TurnCount);
        Assert.DoesNotContain(fixture.Store.ReadEvents(fixture.Id), value => value.Kind == "stopped_delegation_recovered");
        var before = fixture.CanonicalBytes();
        await using var repeated = fixture.Engine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => repeated.RecoverStoppedDelegationAsync(fixture.Id, request));
        fixture.AssertUnchanged(before);
        Assert.Equal(0, fixture.Gateway.Calls);
    }

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, DeveloperAutonomousMissionStore.JsonOptions);

    private sealed class RefusingGateway : IDeveloperModelGateway
    {
        internal int Calls { get; private set; }
        private Exception Refuse() { Calls++; return new InvalidOperationException("Recovery must never dispatch a model or Stop call."); }
        public Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default) => Task.FromException<DeveloperDulcheStatus>(Refuse());
        public Task<int> CountTokensAsync(string modelId, IReadOnlyList<DeveloperChatMessage> messages, CancellationToken cancellationToken = default) => Task.FromException<int>(Refuse());
        public Task<DeveloperCompletionResult> StreamCompletionAsync(DeveloperCompletionRequest request,
            Action<DeveloperStreamChunk>? onChunk = null, Action<string>? onRunStarted = null, CancellationToken cancellationToken = default) =>
            Task.FromException<DeveloperCompletionResult>(Refuse());
        public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default) => Task.FromException(Refuse());
    }

    private sealed class Fixture(DirectoryInfo root, DeveloperAutonomousMissionOptions options) : IDisposable
    {
        internal const string TaskId = "retained-delegation-task";
        internal const string StoppedRun = "review-run-exact";
        internal const string VerificationName = TaskId + "-retained-rework-verify";
        internal string Id => "stopped-delegation-mission";
        internal DeveloperAutonomousMissionOptions Options { get; } = options;
        internal DeveloperAutonomousMissionStore Store { get; } = new(options.StoreDirectory!);
        internal RefusingGateway Gateway { get; } = new();
        internal DeveloperAutonomousMission Saved => Store.LoadMission(Id)!;
        internal string MissionDirectory => Store.GetMissionDirectory(Id);
        internal string TranscriptPath => Path.Combine(MissionDirectory, "transcript.jsonl");
        internal string EventsPath => Path.Combine(MissionDirectory, "events.jsonl");
        internal string CandidatePath => Path.Combine(Options.WorktreesRoot!, TaskId, "tests", "TargetTests.cs");
        internal string VerificationPath => Path.Combine(MissionDirectory, "receipts", VerificationName + ".json");
        internal DeveloperAutonomousMissionEngine Engine() => new(Options, Gateway, Store);
        internal Dictionary<string, byte[]> CanonicalBytes() => new[]
        {
            Path.Combine(MissionDirectory, "mission.json"), TranscriptPath, EventsPath, CandidatePath, VerificationPath
        }.ToDictionary(path => path, File.ReadAllBytes);
        internal void AssertUnchanged(Dictionary<string, byte[]> before)
        {
            foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        internal DeveloperStoppedDelegationRecoveryRequest Request()
        {
            var mission = Saved; var task = mission.ActiveTask!;
            var tail = DeveloperStoppedDelegationRecoveryRequest.ReadEventTail(MissionDirectory);
            var last = Store.ReadTranscript(Id)[^1];
            var pins = new DeveloperBlockedTaskReworkRequest(task.TaskId, task.BaseRevision!, mission.CurrentRevision,
                task.DiffSha256, mission.TranscriptChainHead,
                DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(mission.RepositoryRoot, mission.InvocationPolicy),
                task.TurnCount, "Continue only the retained unfinished advisory request after confirmed settlement.",
                DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(task));
            return new(pins, DeveloperStoppedDelegationRecoveryRequest.ComputeMissionSnapshotSha256(mission),
                tail.Sha256, StoppedRun, tail.Tail[^2].Sequence,
                DeveloperStoppedDelegationRecoveryRequest.ComputeEventSha256(tail.Tail[^2]), tail.Tail[^1].Sequence,
                DeveloperStoppedDelegationRecoveryRequest.ComputeEventSha256(tail.Tail[^1]), last.Index, last.Sha256);
        }

        internal static async Task<Fixture> CreateAsync()
        {
            var root = Directory.CreateTempSubdirectory("9to1-stopped-delegation-software-test-");
            try
            {
                var repo = Path.Combine(root.FullName, "repo");
                var programme = Path.Combine(root.FullName, "programme");
                Directory.CreateDirectory(Path.Combine(repo, "src"));
                Directory.CreateDirectory(Path.Combine(repo, "tests"));
                Directory.CreateDirectory(programme);
                File.WriteAllText(Path.Combine(repo, "src", "Target.cs"), "// retained implementation\n");
                File.WriteAllText(Path.Combine(repo, "tests", "TargetTests.cs"), "// retained tests\n");
                File.WriteAllText(Path.Combine(repo, "src", "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(repo, "tests", "Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(programme, "review.md"), "## DEV-RECOVERY-001 — Preserve the verified candidate\n");
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo,
                    ["-c", "user.name=Recovery Software Test", "-c", "user.email=test@local", "-c", "commit.gpgsign=false", "commit", "-m", "initial"]);
                var revision = await DeveloperAutonomousWorkspaceTools.ResolveHeadRevisionAsync(repo);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["branch", "recovery-integration", revision]);
                var worktrees = Path.Combine(root.FullName, "worktrees");
                var worktree = Path.Combine(worktrees, TaskId);
                await DeveloperAutonomousWorkspaceTools.PrepareIsolatedWorktreeAsync(repo, worktree, revision);
                File.AppendAllText(Path.Combine(worktree, "tests", "TargetTests.cs"), "// verified model candidate\n");
                var diff = await DeveloperAutonomousWorkspaceTools.CaptureDiffAsync(worktree);
                var policy = new DeveloperAutonomousInvocationPolicy
                {
                    AllowedSourcePaths = ["src/Target.cs"], AllowedTestPaths = ["tests/TargetTests.cs"],
                    BuildProject = "src/App.csproj", TestProject = "tests/Tests.csproj"
                };
                var selected = new DeveloperAutonomousMissionOptions
                {
                    RepositoryRoot = repo, ProgrammeDirectory = programme, StoreDirectory = Path.Combine(root.FullName, "store"),
                    WorktreesRoot = worktrees, IntegrationBranch = "recovery-integration", Objective = "Retain the verified objective",
                    WorkerModelId = "worker", SupervisorModelId = "reviewer", MaxTurnsPerTask = 64, MaxIdleTurns = 5,
                    InvocationPolicy = policy, DotNetExecutable = Path.Combine(root.FullName, "must-not-run-dotnet"),
                    SdkLockPath = Path.Combine(root.FullName, "sdk.lock")
                };
                var fixture = new Fixture(root, selected);
                var verification = new DeveloperBuildVerificationReport(true, true, 0, 0, 3, 0, 0,
                    policy.BuildProject, policy.TestProject, null, "Software fixture: verification is scripted, not actual compilation.",
                    [], DateTimeOffset.UtcNow, diff.DiffSha256, 0);
                var task = new DeveloperMissionTask
                {
                    TaskId = TaskId, ModuleId = "DEV", Title = "Retained verified candidate", RecordIds = ["DEV-RECOVERY-001"],
                    Focus = "Retain the verified implementation and complete independent advisory review",
                    AcceptanceCriteria = "Complete the exact pinned tests, independent review and guarded integration",
                    AllowedSourcePaths = policy.AllowedSourcePaths, AllowedTestPaths = policy.AllowedTestPaths,
                    WorktreePath = worktree, BaseRevision = revision, CurrentRevision = revision,
                    BuildProject = policy.BuildProject, TestProject = policy.TestProject, TestFilter = null,
                    State = DeveloperMissionTaskState.Verifying, ReworkId = "retained-rework", TurnCount = 63, IdleTurns = 0,
                    ChangedPaths = diff.ChangedPaths, DiffText = diff.UnifiedDiff, DiffSha256 = diff.DiffSha256,
                    Verification = verification, VisitedActionDigests = ["retained-read-digest"]
                };
                var error = "Dulche model 'reviewer' stopped streaming for 00:02:00.";
                var mission = new DeveloperAutonomousMission
                {
                    MissionId = fixture.Id, Name = "Stopped advisory recovery", Objective = selected.Objective!, RepositoryRoot = repo,
                    ProgrammeDirectory = programme, IntegrationBranch = selected.IntegrationBranch!, BaseRevision = revision,
                    CurrentRevision = revision, WorkerModelId = selected.WorkerModelId, SupervisorModelId = selected.SupervisorModelId,
                    GuardedIntegration = selected.GuardedIntegration, RequireSupervisorReview = selected.RequireSupervisorReview,
                    RequireTestFileChange = selected.RequireTestFileChange, AutoAdvance = selected.AutoAdvance,
                    EnableReasoning = selected.EnableReasoning, InvocationPolicy = policy,
                    State = DeveloperAutonomousMissionState.Failed, LastError = error, ActiveTask = task,
                    BlockedTasks = [task with { State = DeveloperMissionTaskState.Blocked, TurnCount = 32, Verification = null, ReworkId = null }]
                };
                fixture.Store.SaveMission(mission);
                fixture.Store.AppendTranscriptMessage(fixture.Id, "user", "Retain the exact scope, successful verification and prior failure.");
                var last = fixture.Store.AppendTranscriptMessage(fixture.Id, "assistant",
                    "{\"op\":\"delegate\",\"objective\":\"Independently inspect this verified candidate.\"}", operation: "delegate");
                fixture.Store.SaveMission(mission with { TranscriptCount = last.Index + 1, TranscriptChainHead = last.ChainSha256 });
                fixture.Store.SaveReceipt(fixture.Id, VerificationName, verification);
                var binding = new DeveloperWorkerCompletionBinding(fixture.Id, task.TaskId, "worker-request-run", selected.WorkerModelId!,
                    selected.WorkerModelId, last.Index, last.Sha256, last.ChainSha256,
                    DeveloperAutonomousMissionStore.Sha256Hex(last.Content), true);
                fixture.Store.AppendEvent(fixture.Id, "worker_completion_received", "Canonical completion received.", task.TaskId,
                    selected.WorkerModelId, Json(binding));
                fixture.Store.AppendEvent(fixture.Id, "delegation_started", "Delegated to reviewer: inspect this candidate.", task.TaskId, "reviewer");
                fixture.Store.AppendEvent(fixture.Id, "model_run_stop_confirmed", $"Dulche confirmed stopping owned run '{StoppedRun}'.");
                fixture.Store.AppendEvent(fixture.Id, "mission_error", error, task.TaskId);
                return fixture;
            }
            catch { root.Delete(true); throw; }
        }
        public void Dispose() => root.Delete(true);
    }
}
