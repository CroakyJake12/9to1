using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Apps.Dev.Host;
using Xunit;

namespace HavenOS.Apps.Dev.HostTests;

/// <summary>Software checks with real disposable Git/store state and an absent model socket.</summary>
public sealed class HostUnboundedTurnPolicyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Omitted_or_null_turn_limit_serializes_as_unlimited(bool explicitNull)
    {
        var json = explicitNull ? "{\"repositoryRoot\":\"/selected\",\"maxTurnsPerTask\":null}" : "{\"repositoryRoot\":\"/selected\"}";
        var options = JsonSerializer.Deserialize<DeveloperAutonomousMissionOptions>(json, HostFiles.Json)!;
        Assert.Null(options.MaxTurnsPerTask);
        Assert.Null(new DeveloperAutonomousMissionOptions { RepositoryRoot = "/selected" }.MaxTurnsPerTask);
        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(options, HostFiles.Json));
        Assert.Equal(JsonValueKind.Null, serialized.RootElement.GetProperty("maxTurnsPerTask").ValueKind);
        Assert.Equal(5, options.MaxIdleTurns);
        Assert.Null(options.MaxTasksPerRun);
    }

    [Theory]
    [InlineData("omitted")]
    [InlineData("null")]
    [InlineData("finite")]
    [InlineData("override-none")]
    [InlineData("override-finite")]
    public async Task Configure_preserves_explicit_policy_and_defaults_to_no_turn_limit(string selection)
    {
        using var fixture = await Fixture.CreateAsync();
        var optionsPath = Path.Combine(fixture.Root, "options.json");
        var node = JsonSerializer.SerializeToNode(fixture.Configuration.Options, HostFiles.Json)!.AsObject();
        if (selection == "omitted") node.Remove("maxTurnsPerTask");
        if (selection is "null" or "override-finite") node["maxTurnsPerTask"] = null;
        File.WriteAllText(optionsPath, node.ToJsonString());
        string[] selected = selection switch
        {
            "override-none" => ["--max-turns", "none"],
            "override-finite" => ["--max-turns", "128"],
            _ => []
        };
        // Explicitly selected existing mission avoids model discovery. This is a
        // configure contract check; migration below never uses this initializer.
        Assert.Equal(0, await HostApplication.ExecuteAsync(["configure", "--options", optionsPath,
            "--config", fixture.PreparedPath, "--socket", fixture.Configuration.SocketPath,
            "--resume-mission", fixture.Mission.MissionId, .. selected], TextWriter.Null, TextWriter.Null, CancellationToken.None));
        var configured = HostFiles.ReadConfiguration(fixture.PreparedPath);
        int? expected = selection == "finite" ? 64 : selection == "override-finite" ? 128 : null;
        Assert.Equal(expected, configured.Options.MaxTurnsPerTask);
        Assert.Equal(fixture.Configuration.Options.MaxIdleTurns, configured.Options.MaxIdleTurns);
        Assert.Equal(fixture.Configuration.Options.InvocationPolicy!.TestProject,
            configured.Options.InvocationPolicy!.TestProject);
        Assert.Equal(fixture.Mission.MissionId, configured.MissionId);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("unlimited")]
    [InlineData("NONE")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    public void Invalid_explicit_turn_policy_is_rejected(string value) =>
        Assert.Throws<ArgumentException>(() => HostApplication.ParseMaxTurns(value));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Nonpositive_json_limits_are_invalid_without_reinterpreting_them_as_unlimited(int value)
    {
        using var fixture = await Fixture.CreateAsync();
        Assert.Throws<InvalidDataException>(() => HostFiles.ValidateOptions(
            fixture.Configuration.Options with { MaxTurnsPerTask = value }));
        HostFiles.ValidateOptions(fixture.Configuration.Options with { MaxTurnsPerTask = null });
        HostFiles.ValidateOptions(fixture.Configuration.Options with { MaxTurnsPerTask = 1 });
    }

    [Fact]
    public async Task Blocked_rework_can_remove_the_total_limit_without_resetting_counters_or_old_evidence()
    {
        using var fixture = await Fixture.CreateAsync(blocked: true);
        var before = fixture.CanonicalBytes();
        Assert.Equal(0, await fixture.Prepare("prepare-rework"));
        fixture.AssertCanonicalUnchanged(before);
        Assert.Null(HostFiles.ReadConfiguration(fixture.PreparedPath).Options.MaxTurnsPerTask);
        var originalReceipt = File.ReadAllBytes(fixture.ConfigPath + ".last-run.json");
        var request = new DeveloperBlockedTaskReworkRequest(fixture.Task.TaskId, fixture.Task.BaseRevision!,
            fixture.Mission.CurrentRevision, fixture.Task.DiffSha256, fixture.Mission.TranscriptChainHead,
            DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(fixture.Mission.RepositoryRoot,
                fixture.Mission.InvocationPolicy), fixture.Task.TurnCount, "Continue with no cumulative turn ceiling.",
            DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(fixture.Task));
        var requestPath = Path.Combine(fixture.Root, "request.json");
        HostFiles.Write(requestPath, request);
        var requestSha = Digest(File.ReadAllBytes(requestPath));
        Assert.Equal(0, await HostApplication.ExecuteAsync(["rework", "--config", fixture.PreparedPath,
            "--request", requestPath, "--request-sha256", requestSha], TextWriter.Null, TextWriter.Null, CancellationToken.None));
        var saved = fixture.Store.LoadMission(fixture.Mission.MissionId)!;
        var active = Assert.IsType<DeveloperMissionTask>(saved.ActiveTask);
        Assert.Equal(fixture.Task.TurnCount, active.TurnCount);
        Assert.Equal(fixture.Task.IdleTurns, active.IdleTurns);
        Assert.Equal(fixture.Task.WorktreePath, active.WorktreePath);
        Assert.Equal(fixture.Task.DiffSha256, active.DiffSha256);
        Assert.Equal(fixture.Task.TaskId, active.TaskId);
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        Assert.False(HostFiles.ReadControl(fixture.PreparedPath).Enabled);
        Assert.Equal(originalReceipt, File.ReadAllBytes(fixture.ConfigPath + ".last-run.json"));
        Assert.Equal(originalReceipt, File.ReadAllBytes(fixture.PreparedPath + ".last-run.json"));
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(fixture.PreparedPath + ".rework-" + requestSha + ".receipt.json"));
        Assert.Equal(JsonValueKind.Null, receipt.RootElement.GetProperty("rework").GetProperty("configuredMaxTurnsPerTask").ValueKind);
        Assert.Equal(before[fixture.CandidatePath], File.ReadAllBytes(fixture.CandidatePath));
    }

    [Theory]
    [InlineData("prepare-rework")]
    [InlineData("prepare-continuation")]
    public async Task Already_unlimited_configuration_needs_no_policy_preparation(string command)
    {
        using var fixture = await Fixture.CreateAsync(blocked: command == "prepare-rework", maxTurns: null);
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Prepare(command));
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.PreparedPath));
        Assert.False(File.Exists(fixture.PreparedPath + ".control.json"));
    }

    [Theory]
    [InlineData("32")]
    [InlineData("128")]
    public async Task Paused_migration_cannot_shrink_or_extend_a_finite_qualification_budget(string selectedLimit)
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await HostApplication.ExecuteAsync(["prepare-continuation", "--from-config", fixture.ConfigPath,
            "--from-config-sha256", Digest(File.ReadAllBytes(fixture.ConfigPath)), "--config", fixture.PreparedPath,
            "--max-turns", selectedLimit], TextWriter.Null, TextWriter.Null, CancellationToken.None));
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.PreparedPath));
        Assert.False(File.Exists(fixture.PreparedPath + ".control.json"));
    }

    [Theory]
    [InlineData("deadline")]
    [InlineData("step")]
    [InlineData("task_cap")]
    [InlineData("stopped")]
    [InlineData("paused")]
    [InlineData("auto_advance_disabled")]
    [InlineData("resource_wait")]
    public async Task Settled_paused_migration_preserves_exact_mission_task_history_and_stop_authority(string outcome)
    {
        using var fixture = await Fixture.CreateAsync(outcome: outcome);
        var before = fixture.CanonicalBytes();
        var originalReceipt = File.ReadAllBytes(fixture.ConfigPath + ".last-run.json");
        using var output = new StringWriter();

        Assert.Equal(0, await fixture.Prepare(output: output));

        fixture.AssertCanonicalUnchanged(before);
        var prepared = HostFiles.ReadConfiguration(fixture.PreparedPath);
        Assert.Null(prepared.Options.MaxTurnsPerTask);
        Assert.Equal(fixture.Configuration.MissionId, prepared.MissionId);
        Assert.Equal(fixture.Configuration.SocketPath, prepared.SocketPath);
        Assert.Equal(JsonSerializer.Serialize(fixture.Configuration.Options, HostFiles.Json),
            JsonSerializer.Serialize(prepared.Options with { MaxTurnsPerTask = fixture.Configuration.Options.MaxTurnsPerTask }, HostFiles.Json));
        Assert.Equal(originalReceipt, File.ReadAllBytes(fixture.PreparedPath + ".last-run.json"));
        var control = HostFiles.ReadControl(fixture.PreparedPath);
        Assert.False(control.Enabled);
        Assert.Equal(0, control.Generation);
        Assert.Null(control.AcceptedMissionUpdatedAt);
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        using var result = JsonDocument.Parse(output.ToString());
        Assert.Equal(Digest(File.ReadAllBytes(fixture.PreparedPath)), result.RootElement.GetProperty("configurationSha256").GetString());
        Assert.Equal(Digest(originalReceipt), result.RootElement.GetProperty("originalHostReceiptSha256").GetString());
        Assert.Equal(Digest(File.ReadAllBytes(fixture.PreparedPath + ".prepare-continuation.json")),
            result.RootElement.GetProperty("preparationReceiptSha256").GetString());
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(fixture.PreparedPath + ".prepare-continuation.json"));
        var root = receipt.RootElement;
        Assert.Equal("9to1.native-agent-host-continuation-configuration/v1", root.GetProperty("schema").GetString());
        Assert.Equal(outcome, root.GetProperty("originalHostOutcome").GetString());
        Assert.Equal(64, root.GetProperty("originalMaxTurnsPerTask").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("maxTurnsPerTask").ValueKind);
        Assert.Equal(64, root.GetProperty("cumulativeTurnCount").GetInt32());
        Assert.Equal(2, root.GetProperty("idleTurns").GetInt32());
        Assert.Equal(fixture.Mission.TranscriptCount, root.GetProperty("transcriptCount").GetInt32());
        Assert.Equal(fixture.Mission.TranscriptChainHead, root.GetProperty("historyChainHead").GetString());
        Assert.Equal(Digest(JsonSerializer.SerializeToUtf8Bytes(fixture.Mission, DeveloperAutonomousMissionStore.JsonOptions)),
            root.GetProperty("missionSnapshotSha256").GetString());
        Assert.Equal(DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(fixture.Task),
            root.GetProperty("taskSnapshotSha256").GetString());
        Assert.Equal(DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(fixture.Mission.RepositoryRoot, fixture.Mission.InvocationPolicy),
            root.GetProperty("invocationPolicySha256").GetString());
        Assert.False(root.GetProperty("continuationEnabled").GetBoolean());
        using var statusOutput = new StringWriter();
        Assert.Equal(0, await HostApplication.ExecuteAsync(["status", "--config", fixture.PreparedPath],
            statusOutput, TextWriter.Null, CancellationToken.None));
        using var status = JsonDocument.Parse(statusOutput.ToString());
        Assert.Equal(JsonValueKind.Null, status.RootElement.GetProperty("maxTurnsPerTask").ValueKind);
        // Installing/starting a stopped configuration cannot turn the copied
        // resumable receipt into permission to execute or replay an action.
        Assert.Equal(11, await HostApplication.ExecuteAsync(["run", "--config", fixture.PreparedPath,
            "--max-seconds", "1"], TextWriter.Null, TextWriter.Null, CancellationToken.None));
        fixture.AssertCanonicalUnchanged(before);
    }

    [Fact]
    public async Task Settled_task_boundary_with_no_active_task_can_be_prepared_without_task_selection()
    {
        using var fixture = await Fixture.CreateAsync(outcome: "task_cap");
        fixture.SaveMission(fixture.Mission with { ActiveTask = null });
        fixture.SaveReceipt(HostFiles.Receipt(fixture.Mission, "task_cap", 10, true));
        var before = fixture.CanonicalBytes();
        Assert.Equal(0, await fixture.Prepare());
        fixture.AssertCanonicalUnchanged(before);
        Assert.Null(fixture.Store.LoadMission(fixture.Mission.MissionId)!.ActiveTask);
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(fixture.PreparedPath + ".prepare-continuation.json"));
        Assert.Equal(JsonValueKind.Null, receipt.RootElement.GetProperty("cumulativeTurnCount").ValueKind);
        Assert.Equal(JsonValueKind.Null, receipt.RootElement.GetProperty("taskSnapshotSha256").ValueKind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Migration_preserves_a_completed_review_marker_but_refuses_pending_review(bool completed)
    {
        using var fixture = await Fixture.CreateAsync();
        var review = new DeveloperNoProgressReview("review-retained", fixture.Task.TurnCount, fixture.Task.IdleTurns,
            fixture.Task.DiffSha256, DateTimeOffset.UtcNow)
        {
            CompletedAt = completed ? DateTimeOffset.UtcNow : null
        };
        fixture.SaveMission(fixture.Mission with { ActiveTask = fixture.Task with { NoProgressReview = review } });
        var before = fixture.CanonicalBytes();
        Assert.Equal(completed ? 0 : 2, await fixture.Prepare());
        fixture.AssertCanonicalUnchanged(before);
        if (completed)
        {
            Assert.False(HostFiles.ReadControl(fixture.PreparedPath).Enabled);
            Assert.Equal(review, fixture.Store.LoadMission(fixture.Mission.MissionId)!.ActiveTask!.NoProgressReview);
        }
        else Assert.False(File.Exists(fixture.PreparedPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pending_review_cannot_be_replayed_by_resume_or_hide_uncertain_run_ownership(bool unconfirmed)
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.SaveMission(fixture.Mission with
        {
            ActiveTask = fixture.Task with
            {
                NoProgressReview = new("review-pending", fixture.Task.TurnCount, fixture.Task.IdleTurns,
                    fixture.Task.DiffSha256, DateTimeOffset.UtcNow)
            },
            CompletionStopUnconfirmed = unconfirmed, ActiveDulcheRunId = unconfirmed ? "owned-review" : null
        });
        HostFiles.SetEnabled(fixture.ConfigPath, true, fixture.Mission.UpdatedAt);
        var before = fixture.CanonicalBytes();
        before.Remove(fixture.ConfigPath + ".last-run.json");
        Assert.Equal(unconfirmed ? 13 : 12, await HostApplication.ExecuteAsync(["run", "--config", fixture.ConfigPath,
            "--max-seconds", "1"], TextWriter.Null, TextWriter.Null, CancellationToken.None));
        fixture.AssertCanonicalUnchanged(before);
        var receipt = HostFiles.ReadLastRun(fixture.ConfigPath)!;
        Assert.Equal(unconfirmed ? "recovery_unconfirmed" : "review_required", receipt.Outcome);
        Assert.False(receipt.Resumable);
        Assert.Equal((unconfirmed ? "recovery_unconfirmed" : "review_required", unconfirmed ? 13 : 12, false),
            HostApplication.ClassifySettledMission(fixture.Mission, false, false, false)!.Value);
    }

    [Theory]
    [InlineData("active-state")]
    [InlineData("integrating")]
    [InlineData("completed")]
    [InlineData("review")]
    [InlineData("run-id")]
    [InlineData("unknown-ownership")]
    [InlineData("stale-receipt")]
    [InlineData("stale-config")]
    [InlineData("unknown-outcome")]
    [InlineData("resumable-stop")]
    [InlineData("transcript-count")]
    [InlineData("transcript-chain")]
    [InlineData("resource-marker")]
    public async Task Changed_or_unsettled_boundary_refuses_before_any_new_configuration_is_published(string fault)
    {
        using var fixture = await Fixture.CreateAsync();
        switch (fault)
        {
            case "active-state": fixture.SaveMission(fixture.Mission with { State = DeveloperAutonomousMissionState.Implementing }); break;
            case "integrating": fixture.SaveMission(fixture.Mission with { State = DeveloperAutonomousMissionState.Integrating }); break;
            case "completed": fixture.SaveMission(fixture.Mission with { State = DeveloperAutonomousMissionState.Completed }); break;
            case "review": fixture.SaveMission(fixture.Mission with { ActiveTask = fixture.Task with { State = DeveloperMissionTaskState.ReviewPending } }); break;
            case "run-id": fixture.SaveMission(fixture.Mission with { ActiveDulcheRunId = "owned-run" }); break;
            case "unknown-ownership": fixture.SaveMission(fixture.Mission with { CompletionStopUnconfirmed = true }); break;
            case "stale-receipt": fixture.SaveReceipt(fixture.Receipt with { MissionUpdatedAt = fixture.Mission.UpdatedAt.AddTicks(-1) }); break;
            case "unknown-outcome": fixture.SaveReceipt(fixture.Receipt with { Outcome = "running" }); break;
            case "resumable-stop": fixture.SaveReceipt(fixture.Receipt with { Outcome = "stopped", ExitCode = 11, Resumable = true }); break;
            case "transcript-count": fixture.SaveMission(fixture.Mission with { TranscriptCount = fixture.Mission.TranscriptCount + 1 }); break;
            case "transcript-chain": fixture.SaveMission(fixture.Mission with { TranscriptChainHead = new string('a', 64) }); break;
            case "resource-marker": fixture.SaveReceipt(fixture.Receipt with { Outcome = "resource_wait" }); break;
        }
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Prepare(selectedHash: fault == "stale-config" ? new string('a', 64) : null));
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.PreparedPath));
        Assert.False(File.Exists(fixture.PreparedPath + ".control.json"));
        Assert.False(File.Exists(fixture.PreparedPath + ".last-run.json"));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("control")]
    [InlineData("mission")]
    public async Task Existing_owner_prevents_migration_without_touching_saved_work(string leaseName)
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.CanonicalBytes();
        using var lease = leaseName == "mission" ? fixture.Store.AcquireMissionLease(fixture.Mission.MissionId)
            : HostLease.Acquire(fixture.ConfigPath + "." + leaseName + ".lock");
        Assert.Equal(75, await fixture.Prepare());
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.PreparedPath));
    }

    [Fact]
    public async Task Enabled_old_control_must_be_stopped_and_settled_before_migration()
    {
        using var fixture = await Fixture.CreateAsync();
        HostFiles.SetEnabled(fixture.ConfigPath, true);
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Prepare());
        fixture.AssertCanonicalUnchanged(before);
        Assert.True(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        Assert.False(File.Exists(fixture.PreparedPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".control.json")]
    [InlineData(".prepare-continuation.json")]
    public async Task Existing_destination_or_partial_staging_is_never_overwritten(string suffix)
    {
        using var fixture = await Fixture.CreateAsync();
        var retainedPath = fixture.PreparedPath + suffix;
        File.WriteAllText(retainedPath, "Preserve this earlier staging evidence.");
        var retained = File.ReadAllBytes(retainedPath);
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Prepare());
        fixture.AssertCanonicalUnchanged(before);
        Assert.Equal(retained, File.ReadAllBytes(retainedPath));
        if (suffix.Length > 0) Assert.False(File.Exists(fixture.PreparedPath));
    }

    [Fact]
    public async Task Repeating_preparation_does_not_rewrite_or_enable_the_new_configuration()
    {
        using var fixture = await Fixture.CreateAsync();
        Assert.Equal(0, await fixture.Prepare());
        var before = fixture.CanonicalBytes();
        var staged = Directory.GetFiles(fixture.Root, Path.GetFileName(fixture.PreparedPath) + "*")
            .ToDictionary(path => path, File.ReadAllBytes);
        Assert.Equal(2, await fixture.Prepare());
        fixture.AssertCanonicalUnchanged(before);
        foreach (var (path, bytes) in staged) Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.False(HostFiles.ReadControl(fixture.PreparedPath).Enabled);
    }

    [Fact]
    public async Task Cancellation_before_preparation_preserves_mission_and_publishes_nothing()
    {
        using var fixture = await Fixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var before = fixture.CanonicalBytes();
        Assert.Equal(11, await fixture.Prepare(token: cancellation.Token));
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.PreparedPath));
        Assert.False(File.Exists(fixture.PreparedPath + ".run.lock"));
    }

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal sealed class Fixture : IDisposable
    {
        internal string Root { get; }
        internal DeveloperAutonomousMissionStore Store { get; }
        internal DeveloperAutonomousMission Mission { get; private set; }
        internal DeveloperMissionTask Task { get; }
        internal HostConfiguration Configuration { get; }
        internal HostRunReceipt Receipt { get; private set; }
        internal string ConfigPath => Path.Combine(Root, "host.json");
        internal string PreparedPath => Path.Combine(Root, "unlimited-host.json");
        internal string MissionPath => Path.Combine(Store.GetMissionDirectory(Mission.MissionId), "mission.json");
        internal string CandidatePath => Path.Combine(Task.WorktreePath!, "tests", "TargetTests.cs");

        private Fixture(string root, DeveloperAutonomousMissionOptions options, DeveloperAutonomousMissionStore store,
            DeveloperAutonomousMission mission, DeveloperMissionTask task, string outcome, bool blocked)
        {
            Root = root; Store = store; Mission = mission; Task = task;
            Configuration = new(HostConfiguration.CurrentSchema, mission.MissionId, Path.Combine(root, "absent-model-socket"), options, DateTimeOffset.UtcNow);
            HostFiles.Write(ConfigPath, Configuration);
            HostFiles.Write(ConfigPath + ".control.json", new HostControl(false, 9, DateTimeOffset.UtcNow));
            var resumable = outcome is "deadline" or "step" or "task_cap" or "resource_wait";
            Receipt = HostFiles.Receipt(mission, blocked ? "blocked" : outcome, blocked ? 12 : resumable ? 10 : 11, resumable && !blocked);
            HostFiles.Write(ConfigPath + ".last-run.json", Receipt);
        }

        internal void SaveMission(DeveloperAutonomousMission mission) { Mission = mission; Store.SaveMission(mission); }
        internal void SaveReceipt(HostRunReceipt receipt) { Receipt = receipt; HostFiles.Write(ConfigPath + ".last-run.json", receipt); }

        internal Task<int> Prepare(string command = "prepare-continuation", string? selectedHash = null,
            TextWriter? output = null, CancellationToken token = default) =>
            HostApplication.ExecuteAsync([command, "--from-config", ConfigPath, "--from-config-sha256",
                selectedHash ?? Digest(File.ReadAllBytes(ConfigPath)), "--config", PreparedPath, "--max-turns", "none"],
                output ?? TextWriter.Null, TextWriter.Null, token);

        internal Dictionary<string, byte[]?> CanonicalBytes() => new[]
        {
            ConfigPath, ConfigPath + ".control.json", ConfigPath + ".last-run.json", MissionPath,
            Path.Combine(Store.GetMissionDirectory(Mission.MissionId), "transcript.jsonl"),
            Path.Combine(Store.GetMissionDirectory(Mission.MissionId), "events.jsonl"), CandidatePath,
            Path.Combine(Task.WorktreePath!, "src", "Target.cs")
        }.ToDictionary(path => path, path => File.Exists(path) ? File.ReadAllBytes(path) : null);

        internal void AssertCanonicalUnchanged(Dictionary<string, byte[]?> before)
        {
            foreach (var (path, bytes) in before)
                Assert.Equal(bytes, File.Exists(path) ? File.ReadAllBytes(path) : null);
        }

        internal static async Task<Fixture> CreateAsync(string outcome = "deadline", bool blocked = false, int? maxTurns = 64)
        {
            var root = Directory.CreateTempSubdirectory("9to1-host-unbounded-software-test-");
            try
            {
                var repo = Path.Combine(root.FullName, "repo");
                var programme = Path.Combine(root.FullName, "programme");
                var worktree = Path.Combine(root.FullName, "worktrees", "retained-task");
                Directory.CreateDirectory(Path.Combine(repo, "src"));
                Directory.CreateDirectory(Path.Combine(repo, "tests"));
                Directory.CreateDirectory(programme);
                File.WriteAllText(Path.Combine(repo, "src", "Target.cs"), "// existing implementation\n");
                File.WriteAllText(Path.Combine(repo, "tests", "TargetTests.cs"), "// existing tests\n");
                File.WriteAllText(Path.Combine(repo, "src", "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(repo, "tests", "Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(programme, "continue.md"), "## DEV-HOST-CONTINUE-001 — Preserve and verify the candidate\n");
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo,
                    ["-c", "user.name=Host Policy Software Test", "-c", "user.email=test@local", "-c", "commit.gpgsign=false", "commit", "-m", "initial"]);
                var revision = await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["rev-parse", "HEAD"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["branch", "host-policy", revision]);
                await DeveloperAutonomousWorkspaceTools.PrepareIsolatedWorktreeAsync(repo, worktree, revision);
                File.AppendAllText(Path.Combine(worktree, "tests", "TargetTests.cs"), "// retained candidate at turn 64\n");
                var diff = await DeveloperAutonomousWorkspaceTools.CaptureDiffAsync(worktree);
                var options = new DeveloperAutonomousMissionOptions
                {
                    RepositoryRoot = repo, ProgrammeDirectory = programme, StoreDirectory = Path.Combine(root.FullName, "store"),
                    WorktreesRoot = Path.Combine(root.FullName, "worktrees"), Objective = "Continue the same real objective",
                    WorkerModelId = "selected-worker", SupervisorModelId = "selected-reviewer", IntegrationBranch = "host-policy",
                    DotNetExecutable = Environment.ProcessPath!, SdkLockPath = Path.Combine(root.FullName, "sdk.lock"),
                    MaxTurnsPerTask = maxTurns, MaxIdleTurns = 5, AutoAdvance = outcome != "auto_advance_disabled",
                    InvocationPolicy = new()
                    {
                        AllowedSourcePaths = ["src/Target.cs"], AllowedTestPaths = ["tests/TargetTests.cs"],
                        BuildProject = "src/App.csproj", TestProject = "tests/Tests.csproj", TestFilter = null
                    }
                };
                var policy = options.InvocationPolicy!;
                var task = new DeveloperMissionTask
                {
                    TaskId = "retained-task", ModuleId = "DEV", Title = "Preserved candidate", RecordIds = ["DEV-HOST-CONTINUE-001"],
                    Focus = "Complete the current repair", AcceptanceCriteria = "Verify with the pinned test project",
                    AllowedSourcePaths = policy.AllowedSourcePaths, AllowedTestPaths = policy.AllowedTestPaths,
                    BuildProject = policy.BuildProject, TestProject = policy.TestProject,
                    WorktreePath = worktree, BaseRevision = revision, CurrentRevision = revision,
                    State = blocked ? DeveloperMissionTaskState.Blocked : DeveloperMissionTaskState.ReworkRequired,
                    TurnCount = 64, IdleTurns = 2, ChangedPaths = diff.ChangedPaths, DiffText = diff.UnifiedDiff,
                    DiffSha256 = diff.DiffSha256, BlockerReason = blocked ? "Explicit finite turn budget exhausted." : null,
                    CompletedAt = blocked ? DateTimeOffset.UtcNow : null
                };
                var mission = new DeveloperAutonomousMission
                {
                    MissionId = "host-unbounded-mission", Name = "Host turn policy", Objective = options.Objective!,
                    RepositoryRoot = repo, ProgrammeDirectory = programme, IntegrationBranch = options.IntegrationBranch!,
                    BaseRevision = revision, CurrentRevision = revision, WorkerModelId = options.WorkerModelId,
                    SupervisorModelId = options.SupervisorModelId, InvocationPolicy = options.InvocationPolicy,
                    GuardedIntegration = options.GuardedIntegration, RequireSupervisorReview = options.RequireSupervisorReview,
                    RequireTestFileChange = options.RequireTestFileChange, AutoAdvance = options.AutoAdvance,
                    EnableReasoning = options.EnableReasoning, State = blocked ? DeveloperAutonomousMissionState.Blocked : DeveloperAutonomousMissionState.Paused,
                    ActiveTask = blocked ? null : task, BlockedTasks = blocked ? [task] : [],
                    BlockedRecordIds = blocked ? task.RecordIds : [], UpdatedAt = DateTimeOffset.UtcNow
                };
                if (outcome == "resource_wait") mission = mission with
                {
                    ResourceAdmissionDeferral = new(DeveloperAdmissionResource.MemoryMiB, 100, 200,
                        mission.UpdatedAt, mission.CurrentRevision, task.TaskId)
                };
                var store = new DeveloperAutonomousMissionStore(options.StoreDirectory!);
                store.SaveMission(mission);
                var history = store.AppendTranscriptMessage(mission.MissionId, "user", "Retain the exact objective, candidate and acknowledged effects.");
                mission = mission with { TranscriptCount = history.Index + 1, TranscriptChainHead = history.ChainSha256 };
                store.SaveMission(mission);
                return new Fixture(root.FullName, options, store, mission, task, outcome, blocked);
            }
            catch { root.Delete(true); throw; }
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
