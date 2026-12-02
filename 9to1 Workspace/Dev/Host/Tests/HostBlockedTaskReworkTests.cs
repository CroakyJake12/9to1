using System.Security.Cryptography;
using System.Text.Json;
using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Apps.Dev.Host;
using Xunit;

namespace HavenOS.Apps.Dev.HostTests;

/// <summary>Real disposable Git/store recovery; the configured model socket does not exist.</summary>
public sealed class HostBlockedTaskReworkTests
{
    [Fact]
    public async Task Rework_preserves_blocked_receipt_history_candidate_and_disabled_control()
    {
        using var fixture = await Fixture.CreateAsync();
        var originalMission = File.ReadAllBytes(fixture.MissionPath);
        var originalReceipt = File.ReadAllBytes(fixture.ConfigPath + ".last-run.json");
        var originalControl = File.ReadAllBytes(fixture.ConfigPath + ".control.json");
        var originalConfiguration = File.ReadAllBytes(fixture.ConfigPath);
        var originalHistory = File.ReadAllBytes(fixture.TranscriptPath);
        var candidate = File.ReadAllBytes(fixture.CandidatePath);

        Assert.Equal(0, await fixture.Rework());

        var saved = fixture.Store.LoadMission(fixture.Mission.MissionId)!;
        var active = Assert.IsType<DeveloperMissionTask>(saved.ActiveTask);
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        Assert.Equal(DeveloperMissionTaskState.ReworkRequired, active.State);
        Assert.Equal(32, active.TurnCount);
        Assert.Equal(fixture.Task.TaskId, active.TaskId);
        Assert.Equal(fixture.Task.WorktreePath, active.WorktreePath);
        Assert.Equal(fixture.Task.DiffSha256, active.DiffSha256);
        Assert.Equal(fixture.Mission.Objective, saved.Objective);
        Assert.Equal(fixture.Mission.CurrentRevision, saved.CurrentRevision);
        Assert.True(DeveloperAutonomousInvocationPolicy.Equivalent(fixture.Options.RepositoryRoot,
            fixture.Mission.InvocationPolicy, saved.InvocationPolicy));
        Assert.Contains(saved.BlockedTasks, item => item.TaskId == fixture.Task.TaskId && item.TurnCount == 32);
        Assert.Equal(candidate, File.ReadAllBytes(fixture.CandidatePath));
        Assert.Equal(originalReceipt, File.ReadAllBytes(fixture.ConfigPath + ".last-run.json"));
        Assert.Equal(originalReceipt, File.ReadAllBytes(fixture.EvidencePrefix + ".blocked-run.json"));
        Assert.Equal(File.ReadAllBytes(fixture.RequestPath), File.ReadAllBytes(fixture.EvidencePrefix + ".request.json"));
        Assert.Equal(originalControl, File.ReadAllBytes(fixture.ConfigPath + ".control.json"));
        Assert.Equal(originalConfiguration, File.ReadAllBytes(fixture.ConfigPath));
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        Assert.Null(saved.ActiveDulcheRunId);
        Assert.False(saved.CompletionStopUnconfirmed);
        var history = File.ReadAllBytes(fixture.TranscriptPath);
        Assert.Equal(originalHistory, history.Take(originalHistory.Length).ToArray());
        Assert.True(fixture.Store.VerifyTranscriptIntegrity(saved.MissionId, out var error), error);
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(fixture.EvidencePrefix + ".receipt.json"));
        var root = receipt.RootElement;
        Assert.Equal("9to1.native-agent-host-rework/v1", root.GetProperty("schema").GetString());
        Assert.Equal("rework_prepared", root.GetProperty("outcome").GetString());
        Assert.False(root.GetProperty("continuationEnabled").GetBoolean());
        Assert.Equal(Digest(originalReceipt), root.GetProperty("originalHostReceiptSha256").GetString());
        Assert.Equal(Digest(originalConfiguration), root.GetProperty("configurationSha256").GetString());
        Assert.Equal(fixture.RequestSha256, root.GetProperty("requestSha256").GetString());
        Assert.Equal(32, root.GetProperty("rework").GetProperty("cumulativeTurnCount").GetInt32());
        Assert.Equal(64, root.GetProperty("rework").GetProperty("configuredMaxTurnsPerTask").GetInt32());
        Assert.Equal("blocked", root.GetProperty("rework").GetProperty("previousTask").GetProperty("state").GetString());
        Assert.NotEqual(Digest(originalMission), Digest(File.ReadAllBytes(fixture.MissionPath)));
        using var statusOutput = new StringWriter();
        Assert.Equal(0, await HostApplication.ExecuteAsync(["status", "--config", fixture.ConfigPath],
            statusOutput, TextWriter.Null, CancellationToken.None));
        using var status = JsonDocument.Parse(statusOutput.ToString());
        var summary = status.RootElement.GetProperty("mission");
        Assert.Equal(1, summary.GetProperty("blockedTasks").GetInt32());
        Assert.Equal(1, summary.GetProperty("archivedBlockedAttemptCount").GetInt32());
        Assert.Equal(0, summary.GetProperty("unresolvedBlockedTaskCount").GetInt32());
    }

    [Fact]
    public async Task Enabled_continuation_refuses_rework_without_mutating_state_or_receipts()
    {
        using var fixture = await Fixture.CreateAsync();
        HostFiles.SetEnabled(fixture.ConfigPath, true);
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Rework());
        fixture.AssertCanonicalUnchanged(before);
        Assert.True(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        Assert.False(File.Exists(fixture.EvidencePrefix + ".blocked-run.json"));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("control")]
    public async Task Existing_host_or_control_lease_refuses_rework(string leaseName)
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.CanonicalBytes();
        using var lease = HostLease.Acquire(fixture.ConfigPath + "." + leaseName + ".lock");
        Assert.Equal(75, await fixture.Rework());
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.EvidencePrefix + ".blocked-run.json"));
    }

    [Theory]
    [InlineData("changed-bytes")]
    [InlineData("unknown-member")]
    [InlineData("missing-snapshot-pin")]
    public async Task Request_requires_exact_bytes_and_known_fields(string fault)
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.CanonicalBytes();
        var selectedHash = fixture.RequestSha256;
        if (fault == "changed-bytes")
            File.AppendAllText(fixture.RequestPath, "\n");
        else
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(fixture.RequestPath))!.AsObject();
            if (fault == "missing-snapshot-pin") node.Remove("expectedTaskSnapshotSha256");
            else node["unexpectedAuthorization"] = true;
            File.WriteAllText(fixture.RequestPath, node.ToJsonString());
            selectedHash = Digest(File.ReadAllBytes(fixture.RequestPath));
        }
        Assert.Equal(2, await fixture.Rework(selectedHash));
        fixture.AssertCanonicalUnchanged(before);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("foreign-mission")]
    [InlineData("resumable")]
    [InlineData("unconfirmed")]
    [InlineData("stale-mission")]
    public async Task Original_settled_blocked_receipt_is_required(string fault)
    {
        using var fixture = await Fixture.CreateAsync();
        var path = fixture.ConfigPath + ".last-run.json";
        if (fault == "missing") File.Delete(path);
        else HostFiles.Write(path, fault switch
        {
            "foreign-mission" => fixture.BlockedReceipt with { MissionId = "another-mission" },
            "resumable" => fixture.BlockedReceipt with { Resumable = true },
            "unconfirmed" => fixture.BlockedReceipt with { CompletionStopUnconfirmed = true, ActiveDulcheRunId = "owned-run" },
            _ => fixture.BlockedReceipt with { MissionUpdatedAt = fixture.Mission.UpdatedAt.AddTicks(-1) }
        });
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Rework());
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.EvidencePrefix + ".blocked-run.json"));
    }

    [Fact]
    public async Task Exhausted_cumulative_limit_is_not_reset_or_silently_extended()
    {
        using var fixture = await Fixture.CreateAsync(maxTurns: 32);
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Rework());
        fixture.AssertCanonicalUnchanged(before);
        Assert.Null(fixture.Store.LoadMission(fixture.Mission.MissionId)!.ActiveTask);
        Assert.Equal(32, fixture.Store.LoadMission(fixture.Mission.MissionId)!.BlockedTasks.Single().TurnCount);
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("history")]
    [InlineData("policy")]
    [InlineData("task-snapshot")]
    public async Task A_stale_review_pin_cannot_reopen_the_candidate(string fault)
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.WriteRequest(fault switch
        {
            "diff" => fixture.Request with { ExpectedDiffSha256 = new string('a', 64) },
            "history" => fixture.Request with { ExpectedHistoryChainHead = new string('a', 64) },
            "policy" => fixture.Request with { ExpectedInvocationPolicySha256 = new string('a', 64) },
            _ => fixture.Request with { ExpectedTaskSnapshotSha256 = new string('a', 64) }
        });
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Rework());
        fixture.AssertCanonicalUnchanged(before);
    }

    [Fact]
    public async Task Conflicting_retained_receipt_is_preserved_and_prevents_rework()
    {
        using var fixture = await Fixture.CreateAsync();
        var path = fixture.EvidencePrefix + ".blocked-run.json";
        File.WriteAllText(path, "Earlier evidence must not be overwritten.");
        var retained = File.ReadAllBytes(path);
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Rework());
        fixture.AssertCanonicalUnchanged(before);
        Assert.Equal(retained, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Repeating_a_completed_rework_request_cannot_replay_or_replace_its_receipt()
    {
        using var fixture = await Fixture.CreateAsync();
        Assert.Equal(0, await fixture.Rework());
        var path = fixture.EvidencePrefix + ".receipt.json";
        var receipt = File.ReadAllBytes(path);
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.Rework());
        fixture.AssertCanonicalUnchanged(before);
        Assert.Equal(receipt, File.ReadAllBytes(path));
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
    }

    [Fact]
    public async Task Already_cancelled_command_leaves_the_blocked_mission_and_evidence_unchanged()
    {
        using var fixture = await Fixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var before = fixture.CanonicalBytes();
        Assert.Equal(11, await fixture.Rework(token: cancellation.Token));
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.EvidencePrefix + ".blocked-run.json"));
    }

    [Fact]
    public async Task Prepare_stages_only_higher_turn_limit_without_initializing_or_mutating_the_mission()
    {
        using var fixture = await Fixture.CreateAsync(maxTurns: 32);
        var before = fixture.CanonicalBytes();
        var originalConfiguration = HostFiles.ReadConfiguration(fixture.ConfigPath);
        var originalReceipt = File.ReadAllBytes(fixture.ConfigPath + ".last-run.json");
        using var output = new StringWriter();

        Assert.Equal(0, await fixture.PrepareRework(output: output));

        fixture.AssertCanonicalUnchanged(before);
        var prepared = HostFiles.ReadConfiguration(fixture.PreparedConfigPath);
        Assert.Equal(originalConfiguration.MissionId, prepared.MissionId);
        Assert.Equal(originalConfiguration.SocketPath, prepared.SocketPath);
        Assert.Equal(64, prepared.Options.MaxTurnsPerTask);
        Assert.Equal(JsonSerializer.Serialize(originalConfiguration.Options, HostFiles.Json),
            JsonSerializer.Serialize(prepared.Options with { MaxTurnsPerTask = 32 }, HostFiles.Json));
        Assert.False(HostFiles.ReadControl(fixture.PreparedConfigPath).Enabled);
        Assert.Equal(originalReceipt, File.ReadAllBytes(fixture.PreparedConfigPath + ".last-run.json"));
        using var result = JsonDocument.Parse(output.ToString());
        Assert.Equal(Digest(File.ReadAllBytes(fixture.PreparedConfigPath)),
            result.RootElement.GetProperty("configurationSha256").GetString());
        Assert.Equal(Digest(originalReceipt), result.RootElement.GetProperty("originalHostReceiptSha256").GetString());
        Assert.Equal(32, result.RootElement.GetProperty("originalMaxTurnsPerTask").GetInt32());
        Assert.Equal(64, result.RootElement.GetProperty("maxTurnsPerTask").GetInt32());
        using var staged = JsonDocument.Parse(File.ReadAllBytes(fixture.PreparedConfigPath + ".prepare-rework.json"));
        Assert.Equal(Digest(File.ReadAllBytes(fixture.ConfigPath)),
            staged.RootElement.GetProperty("originalConfigurationSha256").GetString());
        Assert.Equal(fixture.Mission.MissionId, staged.RootElement.GetProperty("missionId").GetString());
        Assert.False(staged.RootElement.GetProperty("continuationEnabled").GetBoolean());
    }

    [Fact]
    public async Task Prepared_config_can_reopen_same_candidate_while_both_controls_and_original_receipt_stay_stopped()
    {
        using var fixture = await Fixture.CreateAsync(maxTurns: 32);
        var originalConfiguration = File.ReadAllBytes(fixture.ConfigPath);
        var originalControl = File.ReadAllBytes(fixture.ConfigPath + ".control.json");
        var originalReceipt = File.ReadAllBytes(fixture.ConfigPath + ".last-run.json");
        Assert.Equal(0, await fixture.PrepareRework());
        Assert.Equal(0, await fixture.Rework(configurationPath: fixture.PreparedConfigPath));
        var mission = fixture.Store.LoadMission(fixture.Mission.MissionId)!;
        Assert.Equal(DeveloperAutonomousMissionState.Paused, mission.State);
        var active = Assert.IsType<DeveloperMissionTask>(mission.ActiveTask);
        Assert.Equal(fixture.Task.TaskId, active.TaskId);
        Assert.Equal(fixture.Task.WorktreePath, active.WorktreePath);
        Assert.Equal(32, active.TurnCount);
        Assert.Equal(originalConfiguration, File.ReadAllBytes(fixture.ConfigPath));
        Assert.Equal(originalControl, File.ReadAllBytes(fixture.ConfigPath + ".control.json"));
        Assert.Equal(originalReceipt, File.ReadAllBytes(fixture.ConfigPath + ".last-run.json"));
        Assert.Equal(originalReceipt, File.ReadAllBytes(fixture.PreparedConfigPath + ".last-run.json"));
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        Assert.False(HostFiles.ReadControl(fixture.PreparedConfigPath).Enabled);
        Assert.Null(mission.ActiveDulcheRunId);
        Assert.False(mission.CompletionStopUnconfirmed);
    }

    [Theory]
    [InlineData("enabled")]
    [InlineData("stale-receipt")]
    [InlineData("stale-config-pin")]
    [InlineData("uncertain-ownership")]
    public async Task Prepare_rejects_unsettled_or_stale_source_before_publishing_destination(string fault)
    {
        using var fixture = await Fixture.CreateAsync(maxTurns: 32);
        if (fault == "enabled") HostFiles.SetEnabled(fixture.ConfigPath, true);
        if (fault == "stale-receipt") HostFiles.Write(fixture.ConfigPath + ".last-run.json",
            fixture.BlockedReceipt with { MissionUpdatedAt = fixture.Mission.UpdatedAt.AddTicks(-1) });
        if (fault == "uncertain-ownership") fixture.Store.SaveMission(fixture.Mission with
            { CompletionStopUnconfirmed = true, ActiveDulcheRunId = "unsettled-run" });
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.PrepareRework(selectedHash: fault == "stale-config-pin" ? new string('a', 64) : null));
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.PreparedConfigPath));
        Assert.False(File.Exists(fixture.PreparedConfigPath + ".last-run.json"));
        Assert.False(File.Exists(fixture.PreparedConfigPath + ".control.json"));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("control")]
    [InlineData("mission")]
    public async Task Prepare_refuses_an_existing_owner_without_publishing_a_new_invocation(string leaseName)
    {
        using var fixture = await Fixture.CreateAsync(maxTurns: 32);
        var before = fixture.CanonicalBytes();
        using var lease = leaseName == "mission"
            ? fixture.Store.AcquireMissionLease(fixture.Mission.MissionId)
            : HostLease.Acquire(fixture.ConfigPath + "." + leaseName + ".lock");
        Assert.Equal(75, await fixture.PrepareRework());
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.PreparedConfigPath));
        Assert.False(File.Exists(fixture.PreparedConfigPath + ".last-run.json"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".control.json")]
    [InlineData(".last-run.json")]
    [InlineData(".prepare-rework.json")]
    [InlineData(".run.lock")]
    [InlineData(".unknown-retained-evidence")]
    public async Task Prepare_refuses_existing_destination_or_any_partial_sidecar_without_overwriting(string suffix)
    {
        using var fixture = await Fixture.CreateAsync(maxTurns: 32);
        var retainedPath = fixture.PreparedConfigPath + suffix;
        File.WriteAllText(retainedPath, "Retained partial staging must remain byte-identical.");
        var retained = File.ReadAllBytes(retainedPath);
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.PrepareRework());
        fixture.AssertCanonicalUnchanged(before);
        Assert.Equal(retained, File.ReadAllBytes(retainedPath));
        if (suffix.Length != 0) Assert.False(File.Exists(fixture.PreparedConfigPath));
    }

    [Theory]
    [InlineData(32, 32, 32)]
    [InlineData(64, 32, 48)]
    [InlineData(32, 64, 64)]
    public async Task Prepare_requires_explicit_headroom_above_both_old_limit_and_cumulative_count(
        int oldLimit, int cumulativeCount, int newLimit)
    {
        using var fixture = await Fixture.CreateAsync(maxTurns: oldLimit, turnCount: cumulativeCount);
        var before = fixture.CanonicalBytes();
        Assert.Equal(2, await fixture.PrepareRework(maxTurns: newLimit));
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.PreparedConfigPath));
        Assert.False(File.Exists(fixture.PreparedConfigPath + ".control.json"));
    }

    [Fact]
    public async Task Cancelled_prepare_preserves_original_state_and_creates_no_destination()
    {
        using var fixture = await Fixture.CreateAsync(maxTurns: 32);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var before = fixture.CanonicalBytes();
        Assert.Equal(11, await fixture.PrepareRework(token: cancellation.Token));
        fixture.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.PreparedConfigPath));
        Assert.False(File.Exists(fixture.PreparedConfigPath + ".run.lock"));
    }

    [Fact]
    public async Task Status_exposes_exact_request_pins_without_mutating_the_blocked_mission()
    {
        using var fixture = await Fixture.CreateAsync(maxTurns: 32);
        var before = fixture.CanonicalBytes();
        using var output = new StringWriter();
        Assert.Equal(0, await HostApplication.ExecuteAsync(["status", "--config", fixture.ConfigPath],
            output, TextWriter.Null, CancellationToken.None));
        fixture.AssertCanonicalUnchanged(before);
        using var status = JsonDocument.Parse(output.ToString());
        var candidate = status.RootElement.GetProperty("mission").GetProperty("blockedTaskReworkCandidates")[0];
        Assert.Equal(fixture.Request.TaskId, candidate.GetProperty("taskId").GetString());
        Assert.Equal(fixture.Request.ExpectedBaseRevision, candidate.GetProperty("expectedBaseRevision").GetString());
        Assert.Equal(fixture.Request.ExpectedCurrentRevision, candidate.GetProperty("expectedCurrentRevision").GetString());
        Assert.Equal(fixture.Request.ExpectedDiffSha256, candidate.GetProperty("expectedDiffSha256").GetString());
        Assert.Equal(fixture.Request.ExpectedHistoryChainHead, candidate.GetProperty("expectedHistoryChainHead").GetString());
        Assert.Equal(fixture.Request.ExpectedInvocationPolicySha256,
            candidate.GetProperty("expectedInvocationPolicySha256").GetString());
        Assert.Equal(fixture.Request.ExpectedTaskSnapshotSha256, candidate.GetProperty("expectedTaskSnapshotSha256").GetString());
        Assert.Equal(fixture.Request.ExpectedTurnCount, candidate.GetProperty("expectedTurnCount").GetInt32());
    }

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root;
        internal DeveloperAutonomousMissionOptions Options { get; }
        internal DeveloperAutonomousMissionStore Store { get; }
        internal DeveloperAutonomousMission Mission { get; }
        internal DeveloperMissionTask Task { get; }
        internal HostRunReceipt BlockedReceipt { get; }
        internal DeveloperBlockedTaskReworkRequest Request { get; private set; }
        internal string ConfigPath => Path.Combine(_root.FullName, "host.json");
        internal string PreparedConfigPath => Path.Combine(_root.FullName, "rework-host.json");
        internal string RequestPath => Path.Combine(_root.FullName, "rework-request.json");
        internal string RequestSha256 => Digest(File.ReadAllBytes(RequestPath));
        internal string EvidencePrefix => ConfigPath + ".rework-" + RequestSha256;
        internal string MissionPath => Path.Combine(Store.GetMissionDirectory(Mission.MissionId), "mission.json");
        internal string TranscriptPath => Path.Combine(Store.GetMissionDirectory(Mission.MissionId), "transcript.jsonl");
        internal string CandidatePath => Path.Combine(Task.WorktreePath!, "tests", "TargetTests.cs");

        private Fixture(DirectoryInfo root, DeveloperAutonomousMissionOptions options,
            DeveloperAutonomousMissionStore store, DeveloperAutonomousMission mission, DeveloperMissionTask task)
        {
            _root = root; Options = options; Store = store; Mission = mission; Task = task;
            HostFiles.Write(ConfigPath, new HostConfiguration(HostConfiguration.CurrentSchema, mission.MissionId,
                Path.Combine(root.FullName, "socket-that-does-not-exist"), options, DateTimeOffset.UtcNow));
            HostFiles.Write(ConfigPath + ".control.json", new HostControl(false, 7, DateTimeOffset.UtcNow));
            BlockedReceipt = HostFiles.Receipt(mission, "blocked", 12, resumable: false);
            HostFiles.Write(ConfigPath + ".last-run.json", BlockedReceipt);
            Request = new(task.TaskId, task.BaseRevision!, mission.CurrentRevision, task.DiffSha256,
                mission.TranscriptChainHead, DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(
                    options.RepositoryRoot, mission.InvocationPolicy), task.TurnCount,
                "Continue the preserved compiler repair and verify it within the unchanged invocation policy.",
                DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(task));
            WriteRequest(Request);
        }

        internal void WriteRequest(DeveloperBlockedTaskReworkRequest request)
        {
            Request = request;
            HostFiles.Write(RequestPath, request);
        }

        internal async Task<int> Rework(string? selectedHash = null, CancellationToken token = default,
            string? configurationPath = null) =>
            await HostApplication.ExecuteAsync(["rework", "--config", configurationPath ?? ConfigPath, "--config-sha256",
                Digest(File.ReadAllBytes(configurationPath ?? ConfigPath)),
                "--request", RequestPath, "--request-sha256", selectedHash ?? RequestSha256],
                TextWriter.Null, TextWriter.Null, token);

        internal async Task<int> PrepareRework(int maxTurns = 64, string? selectedHash = null,
            TextWriter? output = null, CancellationToken token = default) =>
            await HostApplication.ExecuteAsync(["prepare-rework", "--from-config", ConfigPath,
                "--from-config-sha256", selectedHash ?? Digest(File.ReadAllBytes(ConfigPath)),
                "--config", PreparedConfigPath, "--max-turns", maxTurns.ToString(System.Globalization.CultureInfo.InvariantCulture)],
                output ?? TextWriter.Null, TextWriter.Null, token);

        internal Dictionary<string, byte[]?> CanonicalBytes() => new[]
        {
            MissionPath, TranscriptPath, Path.Combine(Store.GetMissionDirectory(Mission.MissionId), "events.jsonl"),
            ConfigPath, ConfigPath + ".control.json", ConfigPath + ".last-run.json", CandidatePath
        }.ToDictionary(path => path, path => File.Exists(path) ? File.ReadAllBytes(path) : null);

        internal void AssertCanonicalUnchanged(Dictionary<string, byte[]?> before)
        {
            foreach (var (path, bytes) in before)
                Assert.Equal(bytes, File.Exists(path) ? File.ReadAllBytes(path) : null);
        }

        internal static async Task<Fixture> CreateAsync(int maxTurns = 64, int turnCount = 32)
        {
            var root = Directory.CreateTempSubdirectory("9to1-host-blocked-rework-software-test-");
            try
            {
                var repo = Path.Combine(root.FullName, "repo");
                var programme = Path.Combine(root.FullName, "programme");
                var worktree = Path.Combine(root.FullName, "worktrees", "task-rework");
                Directory.CreateDirectory(Path.Combine(repo, "src"));
                Directory.CreateDirectory(Path.Combine(repo, "tests"));
                Directory.CreateDirectory(programme);
                File.WriteAllText(Path.Combine(repo, "src", "Target.cs"), "// preserved implementation\n");
                File.WriteAllText(Path.Combine(repo, "tests", "TargetTests.cs"), "// original tests\n");
                File.WriteAllText(Path.Combine(repo, "src", "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(repo, "tests", "Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(programme, "rework.md"), "## DEV-HOST-REWORK-001 — Preserve and verify the candidate\n");
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo,
                    ["-c", "user.name=Host Rework Software Test", "-c", "user.email=test@local", "-c", "commit.gpgsign=false", "commit", "-m", "initial"]);
                var revision = await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["rev-parse", "HEAD"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["branch", "host-rework", revision]);
                await DeveloperAutonomousWorkspaceTools.PrepareIsolatedWorktreeAsync(repo, worktree, revision);
                File.AppendAllText(Path.Combine(worktree, "tests", "TargetTests.cs"), "// retained repair candidate\n");
                var diff = await DeveloperAutonomousWorkspaceTools.CaptureDiffAsync(worktree);
                var options = new DeveloperAutonomousMissionOptions
                {
                    RepositoryRoot = repo, ProgrammeDirectory = programme, StoreDirectory = Path.Combine(root.FullName, "store"),
                    WorktreesRoot = Path.Combine(root.FullName, "worktrees"), Objective = "Preserve this exact blocked objective",
                    WorkerModelId = "worker", SupervisorModelId = "reviewer", IntegrationBranch = "host-rework",
                    DotNetExecutable = Environment.ProcessPath!, SdkLockPath = Path.Combine(root.FullName, "sdk.lock"),
                    MaxTurnsPerTask = maxTurns, InvocationPolicy = new()
                    {
                        AllowedSourcePaths = ["src/Target.cs"], AllowedTestPaths = ["tests/TargetTests.cs"],
                        BuildProject = "src/App.csproj", TestProject = "tests/Tests.csproj", TestFilter = null
                    }
                };
                var policy = options.InvocationPolicy!;
                var task = new DeveloperMissionTask
                {
                    TaskId = "task-rework", ModuleId = "DEV", Title = "Preserved repair", RecordIds = ["DEV-HOST-REWORK-001"],
                    Focus = "Preserve the candidate", AcceptanceCriteria = "Run the pinned full tests",
                    AllowedSourcePaths = policy.AllowedSourcePaths, AllowedTestPaths = policy.AllowedTestPaths,
                    BuildProject = policy.BuildProject, TestProject = policy.TestProject,
                    WorktreePath = worktree, BaseRevision = revision, CurrentRevision = revision,
                    State = DeveloperMissionTaskState.Blocked, TurnCount = turnCount,
                    ChangedPaths = diff.ChangedPaths, DiffText = diff.UnifiedDiff, DiffSha256 = diff.DiffSha256,
                    BlockerReason = "Exceeded maximum turns (32) without verified completion.", CompletedAt = DateTimeOffset.UtcNow
                };
                var mission = new DeveloperAutonomousMission
                {
                    MissionId = "host-rework-mission", Name = "Host rework", Objective = options.Objective!,
                    RepositoryRoot = repo, ProgrammeDirectory = programme, IntegrationBranch = options.IntegrationBranch!,
                    BaseRevision = revision, CurrentRevision = revision, WorkerModelId = options.WorkerModelId,
                    SupervisorModelId = options.SupervisorModelId, InvocationPolicy = options.InvocationPolicy,
                    GuardedIntegration = options.GuardedIntegration, RequireSupervisorReview = options.RequireSupervisorReview,
                    RequireTestFileChange = options.RequireTestFileChange, AutoAdvance = options.AutoAdvance,
                    EnableReasoning = options.EnableReasoning, State = DeveloperAutonomousMissionState.Blocked,
                    BlockedTasks = [task], BlockedRecordIds = task.RecordIds, UpdatedAt = DateTimeOffset.UtcNow
                };
                var store = new DeveloperAutonomousMissionStore(options.StoreDirectory!);
                store.SaveMission(mission);
                var history = store.AppendTranscriptMessage(mission.MissionId, "user", "Retained blocked task and original compiler evidence.");
                mission = mission with { TranscriptCount = history.Index + 1, TranscriptChainHead = history.ChainSha256 };
                store.SaveMission(mission);
                return new Fixture(root, options, store, mission, task);
            }
            catch { root.Delete(true); throw; }
        }

        public void Dispose() => _root.Delete(true);
    }
}
