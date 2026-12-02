using System.Security.Cryptography;
using System.Text.Json;
using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Apps.Dev.Host;
using Xunit;

namespace HavenOS.Apps.Dev.HostTests;

/// <summary>
/// Disposable Git/store software checks. Verification records are explicitly
/// seeded fixtures, not executed builds or production model evidence.
/// </summary>
public sealed class HostStoppedDelegationRecoveryTests
{
    [Fact]
    public async Task Supported_recovery_archives_failure_and_stages_the_same_verified_task_stopped()
    {
        using var fixture = await Fixture.CreateAsync();
        var originalConfiguration = File.ReadAllBytes(fixture.Base.ConfigPath);
        var originalControl = File.ReadAllBytes(fixture.Base.ConfigPath + ".control.json");
        var originalReceipt = File.ReadAllBytes(fixture.Base.ConfigPath + ".last-run.json");
        var originalHistory = File.ReadAllBytes(fixture.TranscriptPath);
        var candidate = File.ReadAllBytes(fixture.Base.CandidatePath);
        var verification = File.ReadAllBytes(fixture.VerificationPath);
        var taskHash = DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(fixture.Base.Mission.ActiveTask!);
        using var output = new StringWriter();

        Assert.Equal(0, await fixture.Recover(output: output));

        var saved = fixture.Base.Store.LoadMission(fixture.Base.Mission.MissionId)!;
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        var task = Assert.IsType<DeveloperMissionTask>(saved.ActiveTask);
        Assert.Equal(taskHash, DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(task));
        Assert.Equal(63, task.TurnCount);
        Assert.Equal(0, task.IdleTurns);
        Assert.Equal(DeveloperMissionTaskState.Verifying, task.State);
        Assert.Null(task.Review);
        Assert.Null(task.Integration);
        Assert.Equal(originalConfiguration, File.ReadAllBytes(fixture.Base.ConfigPath));
        Assert.Equal(originalControl, File.ReadAllBytes(fixture.Base.ConfigPath + ".control.json"));
        Assert.Equal(originalReceipt, File.ReadAllBytes(fixture.Prefix + ".failed-run.json"));
        Assert.Equal(File.ReadAllBytes(fixture.RequestPath), File.ReadAllBytes(fixture.Prefix + ".request.json"));
        Assert.Equal(originalHistory, File.ReadAllBytes(fixture.TranscriptPath).Take(originalHistory.Length).ToArray());
        Assert.Equal(candidate, File.ReadAllBytes(fixture.Base.CandidatePath));
        Assert.Equal(verification, File.ReadAllBytes(fixture.VerificationPath));
        Assert.True(fixture.Base.Store.VerifyTranscriptIntegrity(saved.MissionId, out var integrityError), integrityError);
        Assert.False(HostFiles.ReadControl(fixture.Base.ConfigPath).Enabled);
        var stopped = HostFiles.ReadLastRun(fixture.Base.ConfigPath)!;
        Assert.Equal("stopped", stopped.Outcome);
        Assert.Equal(11, stopped.ExitCode);
        Assert.False(stopped.Resumable);
        Assert.Equal(saved.UpdatedAt, stopped.MissionUpdatedAt);
        Assert.Null(saved.ActiveDulcheRunId);
        Assert.False(saved.CompletionStopUnconfirmed);
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(fixture.Prefix + ".receipt.json"));
        var root = receipt.RootElement;
        Assert.Equal("9to1.native-agent-host-stopped-delegation-recovery/v1", root.GetProperty("schema").GetString());
        Assert.Equal(Digest(originalReceipt), root.GetProperty("originalHostReceiptSha256").GetString());
        Assert.Equal(Digest(File.ReadAllBytes(fixture.Base.ConfigPath + ".last-run.json")),
            root.GetProperty("settledHostReceiptSha256").GetString());
        Assert.False(root.GetProperty("continuationEnabled").GetBoolean());
        Assert.Equal("failed", root.GetProperty("recovery").GetProperty("previousMission").GetProperty("state").GetString());
        Assert.Equal(fixture.Request.ExpectedEventsFileSha256,
            root.GetProperty("recovery").GetProperty("request").GetProperty("expectedEventsFileSha256").GetString());
        using var result = JsonDocument.Parse(output.ToString());
        Assert.Equal("delegation_recovery_prepared", result.RootElement.GetProperty("outcome").GetString());

        // The newly stopped boundary supports the normal immutable policy staging
        // path. It does not need another rework, counter reset or model action.
        var beforeMigration = fixture.Base.CanonicalBytes();
        Assert.Equal(0, await fixture.Base.Prepare());
        fixture.Base.AssertCanonicalUnchanged(beforeMigration);
        Assert.Null(HostFiles.ReadConfiguration(fixture.Base.PreparedPath).Options.MaxTurnsPerTask);
        Assert.False(HostFiles.ReadControl(fixture.Base.PreparedPath).Enabled);
        Assert.Equal(63, fixture.Base.Store.LoadMission(saved.MissionId)!.ActiveTask!.TurnCount);
    }

    [Fact]
    public async Task Status_exposes_candidate_pins_with_no_implicit_recovery_reason_or_mutation()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.Base.CanonicalBytes();
        using var output = new StringWriter();
        Assert.Equal(0, await HostApplication.ExecuteAsync(["status", "--config", fixture.Base.ConfigPath],
            output, TextWriter.Null, CancellationToken.None));
        fixture.Base.AssertCanonicalUnchanged(before);
        using var result = JsonDocument.Parse(output.ToString());
        var candidate = result.RootElement.GetProperty("stoppedDelegationRecoveryCandidate");
        Assert.True(candidate.GetProperty("candidateOnly").GetBoolean());
        Assert.Equal(fixture.OriginalReceiptSha256, candidate.GetProperty("expectedFailedHostReceiptSha256").GetString());
        var request = JsonSerializer.Deserialize<DeveloperStoppedDelegationRecoveryRequest>(
            candidate.GetProperty("request").GetRawText(), HostFiles.Json)!;
        Assert.Equal("", request.TaskPins.Reason);
        Assert.Equal(JsonSerializer.Serialize(fixture.Request with { TaskPins = fixture.Request.TaskPins with { Reason = "" } }, HostFiles.Json),
            JsonSerializer.Serialize(request, HostFiles.Json));
    }

    [Fact]
    public async Task Enabled_continuation_refuses_recovery_before_retaining_or_changing_state()
    {
        using var fixture = await Fixture.CreateAsync();
        HostFiles.SetEnabled(fixture.Base.ConfigPath, true);
        var before = fixture.Base.CanonicalBytes();
        Assert.Equal(2, await fixture.Recover());
        fixture.Base.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.Prefix + ".failed-run.json"));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("control")]
    [InlineData("mission")]
    public async Task An_existing_owner_refuses_recovery_without_a_second_state_writer(string leaseName)
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.Base.CanonicalBytes();
        using var lease = leaseName == "mission" ? fixture.Base.Store.AcquireMissionLease(fixture.Base.Mission.MissionId)
            : HostLease.Acquire(fixture.Base.ConfigPath + "." + leaseName + ".lock");
        Assert.Equal(75, await fixture.Recover());
        fixture.Base.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.Prefix + ".receipt.json"));
    }

    [Theory]
    [InlineData("request-bytes")]
    [InlineData("failed-receipt-bytes")]
    [InlineData("stale-mission")]
    [InlineData("stale-events")]
    [InlineData("stale-task")]
    [InlineData("unknown-run")]
    public async Task Stale_or_uncertain_recovery_pins_preserve_the_original_failure(string fault)
    {
        using var fixture = await Fixture.CreateAsync();
        var requestSha = fixture.RequestSha256;
        if (fault == "request-bytes") File.AppendAllText(fixture.RequestPath, "\n");
        if (fault == "failed-receipt-bytes") File.AppendAllText(fixture.Base.ConfigPath + ".last-run.json", "\n");
        if (fault == "stale-mission") fixture.WriteRequest(fixture.Request with { ExpectedMissionSnapshotSha256 = new string('a', 64) });
        if (fault == "stale-events") fixture.Base.Store.AppendEvent(fixture.Base.Mission.MissionId, "later_event", "A later record cannot be ignored.");
        if (fault == "stale-task") fixture.WriteRequest(fixture.Request with
            { TaskPins = fixture.Request.TaskPins with { ExpectedTaskSnapshotSha256 = new string('a', 64) } });
        if (fault == "unknown-run") fixture.Base.SaveMission(fixture.Base.Mission with { CompletionStopUnconfirmed = true });
        var before = fixture.Base.CanonicalBytes();
        Assert.Equal(2, await fixture.Recover(selectedRequestHash: fault == "request-bytes" ? requestSha : null));
        fixture.Base.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.Prefix + ".receipt.json"));
    }

    [Fact]
    public async Task Failed_host_receipt_hash_is_mandatory_before_core_recovery()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = fixture.Base.CanonicalBytes();
        Assert.Equal(2, await HostApplication.ExecuteAsync(["recover-delegation", "--config", fixture.Base.ConfigPath,
            "--request", fixture.RequestPath, "--request-sha256", fixture.RequestSha256],
            TextWriter.Null, TextWriter.Null, CancellationToken.None));
        fixture.Base.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.Prefix + ".failed-run.json"));
    }

    [Fact]
    public async Task Conflicting_failed_receipt_archive_is_never_overwritten()
    {
        using var fixture = await Fixture.CreateAsync();
        var path = fixture.Prefix + ".failed-run.json";
        File.WriteAllText(path, "Preserve an earlier recovery attempt.");
        var retained = File.ReadAllBytes(path);
        var before = fixture.Base.CanonicalBytes();
        Assert.Equal(2, await fixture.Recover());
        fixture.Base.AssertCanonicalUnchanged(before);
        Assert.Equal(retained, File.ReadAllBytes(path));
        Assert.False(File.Exists(fixture.Prefix + ".receipt.json"));
    }

    [Fact]
    public async Task Completed_recovery_request_cannot_replay_or_replace_its_evidence()
    {
        using var fixture = await Fixture.CreateAsync();
        Assert.Equal(0, await fixture.Recover());
        var before = fixture.Base.CanonicalBytes();
        var receipt = File.ReadAllBytes(fixture.Prefix + ".receipt.json");
        Assert.Equal(2, await fixture.Recover());
        fixture.Base.AssertCanonicalUnchanged(before);
        Assert.Equal(receipt, File.ReadAllBytes(fixture.Prefix + ".receipt.json"));
        Assert.False(HostFiles.ReadControl(fixture.Base.ConfigPath).Enabled);
    }

    [Fact]
    public async Task Cancelled_recovery_neither_archives_nor_mutates_the_failed_task()
    {
        using var fixture = await Fixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var before = fixture.Base.CanonicalBytes();
        Assert.Equal(11, await fixture.Recover(token: cancellation.Token));
        fixture.Base.AssertCanonicalUnchanged(before);
        Assert.False(File.Exists(fixture.Prefix + ".failed-run.json"));
    }

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class Fixture : IDisposable
    {
        internal HostUnboundedTurnPolicyTests.Fixture Base { get; }
        internal DeveloperStoppedDelegationRecoveryRequest Request { get; private set; }
        internal string OriginalReceiptSha256 { get; }
        internal string RequestPath => Path.Combine(Base.Root, "delegation-recovery-request.json");
        internal string RequestSha256 => Digest(File.ReadAllBytes(RequestPath));
        internal string Prefix => Base.ConfigPath + ".delegation-recovery-" + RequestSha256;
        internal string TranscriptPath => Path.Combine(Base.Store.GetMissionDirectory(Base.Mission.MissionId), "transcript.jsonl");
        internal string VerificationPath => Path.Combine(Base.Store.GetMissionDirectory(Base.Mission.MissionId),
            "receipts", Base.Mission.ActiveTask!.TaskId + "-verify.json");

        private Fixture(HostUnboundedTurnPolicyTests.Fixture source, DeveloperStoppedDelegationRecoveryRequest request)
        {
            Base = source; Request = request;
            OriginalReceiptSha256 = Digest(File.ReadAllBytes(Base.ConfigPath + ".last-run.json"));
            WriteRequest(request);
        }

        internal void WriteRequest(DeveloperStoppedDelegationRecoveryRequest request)
        {
            Request = request;
            HostFiles.Write(RequestPath, request);
        }

        internal Task<int> Recover(string? selectedRequestHash = null, TextWriter? output = null, CancellationToken token = default) =>
            HostApplication.ExecuteAsync(["recover-delegation", "--config", Base.ConfigPath,
                "--config-sha256", Digest(File.ReadAllBytes(Base.ConfigPath)), "--request", RequestPath,
                "--request-sha256", selectedRequestHash ?? RequestSha256,
                "--failed-receipt-sha256", OriginalReceiptSha256], output ?? TextWriter.Null, TextWriter.Null, token);

        internal static async Task<Fixture> CreateAsync()
        {
            var source = await HostUnboundedTurnPolicyTests.Fixture.CreateAsync();
            try
            {
                var original = source.Mission;
                var task = original.ActiveTask! with { State = DeveloperMissionTaskState.Verifying, TurnCount = 63, IdleTurns = 0 };
                var verification = new DeveloperBuildVerificationReport(true, true, 0, 0, 3, 0, 0,
                    task.BuildProject!, task.TestProject, task.TestFilter, "Seeded software fixture; no SDK was executed.", [],
                    DateTimeOffset.UtcNow, task.DiffSha256, 0.1);
                task = task with { Verification = verification };
                source.Store.SaveReceipt(original.MissionId, task.TaskId + "-verify", verification);
                const string content = "{\"op\":\"delegate\",\"objective\":\"Inspect the already verified candidate.\"}";
                var assistant = source.Store.AppendTranscriptMessage(original.MissionId, "assistant", content, operation: "delegate");
                var binding = new DeveloperWorkerCompletionBinding(original.MissionId, task.TaskId,
                    "software-worker-run", original.WorkerModelId!, original.WorkerModelId!, assistant.Index,
                    assistant.Sha256, assistant.ChainSha256, DeveloperAutonomousMissionStore.Sha256Hex(content), true);
                source.Store.AppendEvent(original.MissionId, DeveloperWorkerCompletionBinding.EventKind,
                    "Explicit software canonical reply binding.", task.TaskId, original.WorkerModelId,
                    JsonSerializer.Serialize(binding, DeveloperAutonomousMissionStore.JsonOptions));
                source.Store.AppendEvent(original.MissionId, "delegation_started", "Software advisory delegation started.",
                    task.TaskId, original.SupervisorModelId);
                const string runId = "software-stopped-advisory";
                var stop = source.Store.AppendEvent(original.MissionId, "model_run_stop_confirmed",
                    $"Dulche confirmed stopping owned run '{runId}'.");
                const string failureMessage = "Software fixture advisory transport timed out after confirmed stop.";
                var failure = source.Store.AppendEvent(original.MissionId, "mission_error", failureMessage, task.TaskId);
                var mission = original with
                {
                    State = DeveloperAutonomousMissionState.Failed, ActiveTask = task, LastError = failureMessage,
                    TranscriptCount = assistant.Index + 1, TranscriptChainHead = assistant.ChainSha256, UpdatedAt = DateTimeOffset.UtcNow
                };
                source.SaveMission(mission);
                source.SaveReceipt(HostFiles.Receipt(mission, "failed", 13, false, failureMessage));
                var pins = new DeveloperBlockedTaskReworkRequest(task.TaskId, task.BaseRevision!, mission.CurrentRevision,
                    task.DiffSha256, mission.TranscriptChainHead,
                    DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(mission.RepositoryRoot, mission.InvocationPolicy),
                    task.TurnCount, "Recover only this stopped read-only delegation and retain the verified candidate.",
                    DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(task));
                var events = DeveloperStoppedDelegationRecoveryRequest.ReadEventTail(source.Store.GetMissionDirectory(mission.MissionId));
                var request = new DeveloperStoppedDelegationRecoveryRequest(pins,
                    DeveloperStoppedDelegationRecoveryRequest.ComputeMissionSnapshotSha256(mission), events.Sha256, runId,
                    stop.Sequence, DeveloperStoppedDelegationRecoveryRequest.ComputeEventSha256(stop),
                    failure.Sequence, DeveloperStoppedDelegationRecoveryRequest.ComputeEventSha256(failure), assistant.Index, assistant.Sha256);
                return new(source, request);
            }
            catch { source.Dispose(); throw; }
        }

        public void Dispose() => Base.Dispose();
    }
}
