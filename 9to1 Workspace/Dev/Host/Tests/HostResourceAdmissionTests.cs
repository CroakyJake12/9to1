using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Apps.Dev.Host;
using Xunit;

namespace HavenOS.Apps.Dev.HostTests;

public sealed class HostResourceAdmissionTests
{
    [Fact]
    public void Only_an_exact_safe_resource_receipt_permits_automatic_continuation()
    {
        using var fixture = new Fixture();
        var boundary = HostApplication.ClassifyResourcePause(fixture.Mission);
        Assert.Equal((DeveloperResourceAdmissionDeferral.HostOutcome, 10, true), boundary);
        Assert.True(HostFiles.CanResumePause(fixture.Mission, HostFiles.ReadControl(fixture.ConfigPath), fixture.Receipt));
        Assert.False(HostFiles.CanResumePause(fixture.Mission, HostFiles.ReadControl(fixture.ConfigPath), null));
    }

    [Fact]
    public async Task Auto_advance_false_resource_wait_requires_an_explicit_resume()
    {
        using var fixture = new Fixture(autoAdvance: false);
        var boundary = HostApplication.ClassifyResourcePause(fixture.Mission);
        Assert.Equal(("paused", 11, false), boundary);
        Assert.False(HostFiles.CanResumePause(fixture.Mission, HostFiles.ReadControl(fixture.ConfigPath), fixture.Receipt));
        Assert.Equal(11, await fixture.Command("run", "--max-seconds", "1"));
        Assert.Equal(fixture.Mission.UpdatedAt, fixture.Store.LoadMission(fixture.Mission.MissionId)!.UpdatedAt);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("revision")]
    [InlineData("task")]
    [InlineData("time")]
    [InlineData("unconfirmed")]
    [InlineData("run")]
    [InlineData("minimum")]
    [InlineData("idle_state")]
    [InlineData("implementing_state")]
    [InlineData("completed_state")]
    public async Task An_unsafe_or_changed_resource_boundary_is_not_replayed(string fault)
    {
        using var fixture = new Fixture();
        var marker = fixture.Mission.ResourceAdmissionDeferral!;
        var changed = fault switch
        {
            "revision" => fixture.Mission with { ResourceAdmissionDeferral = marker with { Revision = "different" } },
            "task" => fixture.Mission with { ResourceAdmissionDeferral = marker with { TaskId = "different" } },
            "time" => fixture.Mission with { ResourceAdmissionDeferral = marker with { ObservedAt = marker.ObservedAt.AddTicks(-1) } },
            "unconfirmed" => fixture.Mission with { CompletionStopUnconfirmed = true },
            "run" => fixture.Mission with { ActiveDulcheRunId = "unsettled-owned-run" },
            "minimum" => fixture.Mission with { ResourceAdmissionDeferral = marker with { Minimum = 0 } },
            "idle_state" => fixture.Mission with { State = DeveloperAutonomousMissionState.Idle },
            "implementing_state" => fixture.Mission with { State = DeveloperAutonomousMissionState.Implementing },
            "completed_state" => fixture.Mission with { State = DeveloperAutonomousMissionState.Completed },
            _ => fixture.Mission with { ResourceAdmissionDeferral = null }
        };
        fixture.Store.SaveMission(changed);
        Assert.Equal(("recovery_unconfirmed", 13, false), HostApplication.ClassifyResourcePause(changed));
        Assert.False(HostFiles.CanResumePause(changed, HostFiles.ReadControl(fixture.ConfigPath), fixture.Receipt));
        var before = File.ReadAllBytes(fixture.MissionPath);
        Assert.Equal(13, await fixture.Command("run", "--max-seconds", "1"));
        Assert.Equal(before, File.ReadAllBytes(fixture.MissionPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Durable_stop_wins_over_a_previously_resumable_resource_receipt(bool corruptBoundary)
    {
        using var fixture = new Fixture();
        if (corruptBoundary)
            fixture.Store.SaveMission(fixture.Mission with { State = DeveloperAutonomousMissionState.Implementing });
        var before = File.ReadAllBytes(fixture.MissionPath);
        Assert.Equal(0, await fixture.Command("stop"));
        Assert.Equal(11, await fixture.Command("run", "--max-seconds", "1"));
        Assert.Equal(before, File.ReadAllBytes(fixture.MissionPath));
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        Assert.False(HostFiles.ReadLastRun(fixture.ConfigPath)!.Resumable);
    }

    [Fact]
    public async Task Owner_cleared_wait_does_not_inherit_the_previous_resource_receipt()
    {
        using var fixture = new Fixture();
        fixture.Store.SaveMission(fixture.Mission with { ResourceAdmissionDeferral = null,
            UpdatedAt = fixture.Mission.UpdatedAt.AddSeconds(1) });
        Assert.Equal(11, await fixture.Command("run", "--max-seconds", "1"));
        Assert.False(HostFiles.ReadLastRun(fixture.ConfigPath)!.Resumable);
    }

    [Theory]
    [InlineData(false, 11, false)]
    [InlineData(true, 10, true)]
    public void A_task_cap_event_is_required_for_an_unbudgeted_pause_to_resume(bool cap, int exit, bool resumable)
    {
        var result = HostApplication.ClassifySettledPause(false, false, false, cap);
        Assert.Equal(exit, result.ExitCode);
        Assert.Equal(resumable, result.Resumable);
    }

    [Fact]
    public async Task Explicit_resume_can_accept_an_owner_paused_resource_mission_without_starting_it()
    {
        using var fixture = new Fixture(autoAdvance: false);
        Assert.Equal(0, await fixture.Command("resume"));
        Assert.True(HostFiles.CanResumePause(fixture.Mission, HostFiles.ReadControl(fixture.ConfigPath), fixture.Receipt));
        Assert.Equal(fixture.Mission.UpdatedAt, fixture.Store.LoadMission(fixture.Mission.MissionId)!.UpdatedAt);
    }

    [Fact]
    public void A_settled_auto_advance_pause_wins_when_a_budget_settlement_wait_has_cancelled()
    {
        using var fixture = new Fixture(autoAdvance: false);
        // Both the normal completion path and the budget-cancellation catch use
        // this classifier before any deadline fallback; no timing sleep is needed.
        var boundary = HostApplication.ClassifySettledMission(fixture.Mission,
            ownerPaused: false, autoAdvancePaused: true, resourceDeferred: false);
        Assert.True(boundary.HasValue);
        Assert.Equal(("auto_advance_disabled", 11, false), boundary.GetValueOrDefault());
    }

    [Theory]
    [InlineData("blocked", 12)]
    [InlineData("review", 12)]
    [InlineData("integrating", 13)]
    [InlineData("unconfirmed", 13)]
    [InlineData("active-run", 13)]
    [InlineData("failed", 13)]
    public void Budget_cancellation_never_overrides_settled_unsafe_or_review_boundaries(string state, int exitCode)
    {
        using var fixture = new Fixture();
        var mission = state switch
        {
            "blocked" => fixture.Mission with { State = DeveloperAutonomousMissionState.Blocked },
            "review" => fixture.Mission with { GuardedIntegration = false, ActiveTask = new()
            {
                TaskId = "review-task", ModuleId = "module", Title = "Review", RecordIds = ["requirement"],
                Focus = "Review the exact diff", AcceptanceCriteria = "Owner approval", State = DeveloperMissionTaskState.ReviewPending
            } },
            "integrating" => fixture.Mission with { State = DeveloperAutonomousMissionState.Integrating },
            "unconfirmed" => fixture.Mission with { CompletionStopUnconfirmed = true },
            "active-run" => fixture.Mission with { ActiveDulcheRunId = "owned-run" },
            _ => fixture.Mission with { State = DeveloperAutonomousMissionState.Failed }
        };
        var boundary = HostApplication.ClassifySettledMission(mission,
            ownerPaused: true, autoAdvancePaused: true, resourceDeferred: true);
        Assert.True(boundary.HasValue);
        Assert.Equal(exitCode, boundary.GetValueOrDefault().ExitCode);
        Assert.False(boundary.GetValueOrDefault().Resumable);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "9to1-host-resource-test-" + Guid.NewGuid().ToString("N"));
        internal string ConfigPath => Path.Combine(_root, "host.json");
        internal DeveloperAutonomousMissionStore Store { get; }
        internal DeveloperAutonomousMission Mission { get; }
        internal HostRunReceipt Receipt { get; }
        internal string MissionPath => Path.Combine(Store.GetMissionDirectory(Mission.MissionId), "mission.json");

        internal Fixture(bool autoAdvance = true)
        {
            var repo = Path.Combine(_root, "repo");
            var programme = Path.Combine(_root, "programme");
            Directory.CreateDirectory(repo);
            Directory.CreateDirectory(programme);
            var options = new DeveloperAutonomousMissionOptions
            {
                RepositoryRoot = repo, ProgrammeDirectory = programme, StoreDirectory = Path.Combine(_root, "store"),
                Objective = "Preserve the resource-deferred objective", WorkerModelId = "worker", SupervisorModelId = "reviewer",
                IntegrationBranch = "resource-tests", SdkLockPath = Path.Combine(_root, "sdk.lock"),
                DotNetExecutable = Environment.ProcessPath!, AutoAdvance = autoAdvance, MemoryFloorMiB = 12000, DiskFloorGiB = 70
            };
            var observed = DateTimeOffset.UtcNow;
            Mission = new()
            {
                MissionId = "resource-host-mission", Name = "Resource admission", Objective = options.Objective!,
                RepositoryRoot = repo, ProgrammeDirectory = programme, IntegrationBranch = options.IntegrationBranch!,
                BaseRevision = new string('a', 40), CurrentRevision = new string('a', 40),
                WorkerModelId = options.WorkerModelId, SupervisorModelId = options.SupervisorModelId,
                AutoAdvance = autoAdvance, State = DeveloperAutonomousMissionState.Paused, UpdatedAt = observed,
                ResourceAdmissionDeferral = new(DeveloperAdmissionResource.DiskBytes, 1024,
                    70L * 1024 * 1024 * 1024, observed, new string('a', 40), null)
            };
            Store = new(options.StoreDirectory!);
            Store.SaveMission(Mission);
            HostFiles.Write(ConfigPath, new HostConfiguration(HostConfiguration.CurrentSchema, Mission.MissionId,
                Path.Combine(_root, "absent-socket"), options, observed));
            HostFiles.Write(ConfigPath + ".control.json", new HostControl(true, 0, observed));
            Receipt = HostFiles.Receipt(Mission, DeveloperResourceAdmissionDeferral.HostOutcome, 10, true);
            HostFiles.Write(ConfigPath + ".last-run.json", Receipt);
        }

        internal async Task<int> Command(string command, params string[] extra) =>
            await HostApplication.ExecuteAsync([command, "--config", ConfigPath, .. extra], TextWriter.Null,
                TextWriter.Null, CancellationToken.None);
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
