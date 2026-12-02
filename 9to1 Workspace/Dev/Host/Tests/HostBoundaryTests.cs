using System.Security.Cryptography;
using System.Text.Json;
using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Apps.Dev.Host;
using Xunit;

namespace HavenOS.Apps.Dev.HostTests;

public sealed class HostBoundaryTests
{
    [Theory]
    [InlineData("repository")]
    [InlineData("programme")]
    [InlineData("branch")]
    [InlineData("objective")]
    [InlineData("worker")]
    [InlineData("reviewer")]
    [InlineData("integration")]
    [InlineData("review")]
    [InlineData("tests")]
    [InlineData("identity")]
    public void ResumeRejectsChangedMissionAuthority(string field)
    {
        using var fixture = new Fixture();
        var mission = field switch
        {
            "repository" => fixture.Mission with { RepositoryRoot = fixture.Root },
            "programme" => fixture.Mission with { ProgrammeDirectory = fixture.Root },
            "branch" => fixture.Mission with { IntegrationBranch = "other/branch" },
            "objective" => fixture.Mission with { Objective = "Different objective" },
            "worker" => fixture.Mission with { WorkerModelId = "another-model" },
            "reviewer" => fixture.Mission with { SupervisorModelId = "another-reviewer" },
            "integration" => fixture.Mission with { GuardedIntegration = false },
            "review" => fixture.Mission with { RequireSupervisorReview = false },
            "tests" => fixture.Mission with { RequireTestFileChange = false },
            _ => fixture.Mission with { MissionId = "other-mission" }
        };
        Assert.Throws<InvalidDataException>(() => HostFiles.DemandBinding(fixture.Configuration, mission));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("source")]
    [InlineData("tests")]
    [InlineData("build")]
    [InlineData("testProject")]
    [InlineData("filter")]
    public async Task ResumeRejectsChangedInvocationPolicyBeforeEnablingContinuation(string change)
    {
        using var fixture = new Fixture();
        var selected = SelectedPolicy();
        var configuration = fixture.Configuration with
        {
            Options = fixture.Configuration.Options with { InvocationPolicy = selected }
        };
        DeveloperAutonomousInvocationPolicy? changed = change switch
        {
            "source" => selected with { AllowedSourcePaths = ["OtherSource.cs"] },
            "tests" => selected with { AllowedTestPaths = ["OtherTests.cs"] },
            "build" => selected with { BuildProject = "Other.csproj" },
            "testProject" => selected with { TestProject = "Other.csproj" },
            "filter" => selected with { TestFilter = "FullyQualifiedName~Different" },
            _ => null
        };
        HostFiles.Write(fixture.ConfigPath, configuration);
        fixture.Store.SaveMission(fixture.Mission with { InvocationPolicy = changed });
        Assert.Equal(0, (await fixture.Command("stop")).Code);
        Assert.Equal(2, (await fixture.Command("resume")).Code);
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
    }

    [Fact]
    public void EquivalentPersistedInvocationPolicyUsesStructuralValues()
    {
        using var fixture = new Fixture();
        var selected = SelectedPolicy();
        var configuration = fixture.Configuration with
        {
            Options = fixture.Configuration.Options with { InvocationPolicy = selected }
        };
        var persisted = selected with { AllowedSourcePaths = ["Source.cs"], AllowedTestPaths = ["Tests.cs"] };
        HostFiles.DemandBinding(configuration, fixture.Mission with { InvocationPolicy = persisted });
        HostFiles.ValidateOptions(configuration.Options);
        Assert.Throws<InvalidDataException>(() => HostFiles.DemandBinding(fixture.Configuration,
            fixture.Mission with { InvocationPolicy = persisted }));
    }

    [Fact]
    public void HostAdmissionRejectsAnInvocationPolicyThatAllowsADirectory()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(Path.Combine(fixture.Configuration.Options.RepositoryRoot, "src"));
        Assert.Throws<ArgumentException>(() => HostFiles.ValidateOptions(fixture.Configuration.Options with
        {
            InvocationPolicy = SelectedPolicy() with { AllowedSourcePaths = ["src"] }
        }));
    }

    private static DeveloperAutonomousInvocationPolicy SelectedPolicy() => new()
    {
        AllowedSourcePaths = ["Source.cs"], AllowedTestPaths = ["Tests.cs"],
        BuildProject = "Tests.csproj", TestProject = "Tests.csproj"
    };

    [Fact]
    public async Task StatusReadsExistingIdentityWithoutWritingMissionOrContactingSocket()
    {
        using var fixture = new Fixture();
        var before = File.ReadAllBytes(fixture.MissionPath);
        var result = await fixture.Command("status");
        Assert.Equal(0, result.Code);
        Assert.Equal(before, File.ReadAllBytes(fixture.MissionPath));
        using var document = JsonDocument.Parse(result.Output);
        Assert.Equal(fixture.Mission.MissionId, document.RootElement.GetProperty("missionId").GetString());
        Assert.False(File.Exists(fixture.ConfigPath + ".last-run.json"));
        Assert.False(File.Exists(fixture.ConfigPath + ".run.lock"));
    }

    [Fact]
    public async Task StopPersistsAcrossFreshInvocationsAndRunDoesNotAdmitWork()
    {
        using var fixture = new Fixture();
        Assert.Equal(0, (await fixture.Command("stop")).Code);
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        var result = await fixture.Command("run", "--max-seconds", "1");
        Assert.Equal(11, result.Code);
        Assert.Equal("stopped", HostFiles.ReadLastRun(fixture.ConfigPath)!.Outcome);
        Assert.Equal(fixture.Mission.MissionId, HostFiles.LoadBoundMission(fixture.Configuration).MissionId);
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
    }

    [Theory]
    [InlineData("transcript")]
    [InlineData("mission")]
    [InlineData("repository")]
    [InlineData("programme")]
    [InlineData("dotnet")]
    public async Task StopStillLatchesWhenRecoveryOrExecutionResourcesAreUnavailable(string fault)
    {
        using var fixture = new Fixture();
        switch (fault)
        {
            case "transcript":
                File.WriteAllText(Path.Combine(fixture.Store.GetMissionDirectory(fixture.Mission.MissionId), "transcript.jsonl"), "{truncated");
                break;
            case "mission": File.Delete(fixture.MissionPath); break;
            case "repository": Directory.Delete(fixture.Configuration.Options.RepositoryRoot); break;
            case "programme": Directory.Delete(fixture.Configuration.Options.ProgrammeDirectory!); break;
            case "dotnet":
                HostFiles.Write(fixture.ConfigPath, fixture.Configuration with
                {
                    Options = fixture.Configuration.Options with { DotNetExecutable = Path.Combine(fixture.Root, "missing-dotnet") }
                });
                break;
        }
        Assert.Equal(0, (await fixture.Command("stop")).Code);
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
    }

    [Theory]
    [InlineData(DeveloperAutonomousMissionState.Completed)]
    [InlineData(DeveloperAutonomousMissionState.Blocked)]
    public async Task AlreadyCanceledShutdownLatchesEvenWhenNoLoopIsStarted(DeveloperAutonomousMissionState state)
    {
        using var fixture = new Fixture();
        fixture.Store.SaveMission(fixture.Mission with { State = state });
        using var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        using var output = new StringWriter();
        var code = await HostApplication.ExecuteAsync(["run", "--config", fixture.ConfigPath, "--max-seconds", "1"],
            output, TextWriter.Null, shutdown.Token);
        Assert.Equal(11, code);
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        Assert.False(HostFiles.ReadLastRun(fixture.ConfigPath)!.Resumable);
    }

    [Fact]
    public async Task SignalDuringFinalReceiptCannotReenableContinuation()
    {
        using var fixture = new Fixture();
        fixture.Store.SaveMission(fixture.Mission with { State = DeveloperAutonomousMissionState.Completed });
        using var shutdown = new CancellationTokenSource();
        using var output = new ShutdownOnWrite(shutdown);
        _ = await HostApplication.ExecuteAsync(["run", "--config", fixture.ConfigPath, "--max-seconds", "1"],
            output, TextWriter.Null, shutdown.Token);
        Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        Assert.Equal(11, (await fixture.Command("run", "--max-seconds", "1")).Code);
    }

    [Fact]
    public async Task ExplicitResumeChangesControlWithoutCreatingOrRunningMission()
    {
        using var fixture = new Fixture();
        _ = await fixture.Command("stop");
        var before = File.ReadAllBytes(fixture.MissionPath);
        Assert.Equal(0, (await fixture.Command("resume")).Code);
        var control = HostFiles.ReadControl(fixture.ConfigPath);
        Assert.True(control.Enabled);
        Assert.Equal(2, control.Generation);
        Assert.Equal(fixture.Mission.UpdatedAt, control.AcceptedMissionUpdatedAt);
        Assert.Equal(before, File.ReadAllBytes(fixture.MissionPath));
    }

    [Fact]
    public async Task HeldRunLockPreventsAnotherRunAndResume()
    {
        using var fixture = new Fixture();
        using (HostLease.Acquire(fixture.ConfigPath + ".run.lock"))
        {
            Assert.Equal(75, (await fixture.Command("run", "--max-seconds", "1")).Code);
            Assert.Equal(75, (await fixture.Command("resume")).Code);
            Assert.Equal(0, (await fixture.Command("stop")).Code);
            Assert.False(HostFiles.ReadControl(fixture.ConfigPath).Enabled);
        }
        // OS lease cleanup permits a future explicitly selected invocation.
        Assert.Equal(0, (await fixture.Command("resume")).Code);
    }

    [Fact]
    public async Task InvalidLockStorageIsAnAdmissionFailureRatherThanBusyOwnership()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.ConfigPath + ".run.lock");
        Assert.Equal(2, (await fixture.Command("run", "--max-seconds", "1")).Code);
        Assert.False(File.Exists(fixture.ConfigPath + ".last-run.json"));
    }

    [Fact]
    public async Task MissingMissionNeverCreatesReplacement()
    {
        using var fixture = new Fixture();
        File.Delete(fixture.MissionPath);
        Assert.Equal(2, (await fixture.Command("run", "--max-seconds", "1")).Code);
        Assert.False(File.Exists(fixture.MissionPath));
        Assert.Single(Directory.GetDirectories(fixture.Configuration.Options.StoreDirectory!));
    }

    [Fact]
    public async Task ExplicitOwnerPauseDoesNotAutomaticallyResumeFromOldReceipt()
    {
        using var fixture = new Fixture();
        var original = fixture.Mission with { State = DeveloperAutonomousMissionState.Paused };
        HostFiles.Write(fixture.ConfigPath + ".last-run.json", HostFiles.Receipt(original, "deadline", 10, true));
        var pausedLater = original with { UpdatedAt = original.UpdatedAt.AddSeconds(5) };
        fixture.Store.SaveMission(pausedLater);
        Assert.Equal(11, (await fixture.Command("run", "--max-seconds", "1")).Code);
        Assert.Equal(pausedLater.UpdatedAt, fixture.Store.LoadMission(pausedLater.MissionId)!.UpdatedAt);
    }

    [Fact]
    public void OnlyExactSavedResumableBoundaryAllowsContinuation()
    {
        using var fixture = new Fixture();
        var control = new HostControl(true, 1, DateTimeOffset.UtcNow);
        var receipt = HostFiles.Receipt(fixture.Mission, "deadline", 10, true);
        Assert.True(HostFiles.CanResumePause(fixture.Mission, control, receipt));
        Assert.False(HostFiles.CanResumePause(fixture.Mission with { UpdatedAt = fixture.Mission.UpdatedAt.AddTicks(1) }, control, receipt));
        Assert.False(HostFiles.CanResumePause(fixture.Mission, control, receipt with { MissionId = "foreign" }));
        Assert.False(HostFiles.CanResumePause(fixture.Mission, control, receipt with { Resumable = false }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoAdvanceOwnerPauseCannotBeRestartedByTheSupervisor(bool coincidentDeadline)
    {
        using var fixture = new Fixture();
        var paused = fixture.Mission with { State = DeveloperAutonomousMissionState.Paused, AutoAdvance = false };
        fixture.Store.SaveMission(paused);
        HostFiles.Write(fixture.ConfigPath, fixture.Configuration with
        {
            Options = fixture.Configuration.Options with { AutoAdvance = false }
        });
        var boundary = HostApplication.ClassifySettledPause(coincidentDeadline, false, autoAdvancePaused: true);
        var receipt = HostFiles.Receipt(paused, boundary.Outcome, boundary.ExitCode, boundary.Resumable);
        HostFiles.Write(fixture.ConfigPath + ".last-run.json", receipt);
        Assert.Equal(11, receipt.ExitCode);
        Assert.False(receipt.Resumable);
        Assert.Equal(11, (await fixture.Command("run", "--max-seconds", "1")).Code);
        Assert.Equal(paused.UpdatedAt, fixture.Store.LoadMission(paused.MissionId)!.UpdatedAt);
    }

    [Fact]
    public void BudgetBeforeAnOwnerPauseStillPermitsTheSameTaskToContinue()
    {
        var boundary = HostApplication.ClassifySettledPause(true, false, autoAdvancePaused: false);
        Assert.Equal(("deadline", 10, true), boundary);
    }

    [Theory]
    [InlineData(DeveloperAutonomousMissionState.Completed, 0)]
    [InlineData(DeveloperAutonomousMissionState.Blocked, 12)]
    [InlineData(DeveloperAutonomousMissionState.Integrating, 13)]
    public async Task TerminalOrUncertainIntegrationStateNeverStartsModel(DeveloperAutonomousMissionState state, int code)
    {
        using var fixture = new Fixture();
        fixture.Store.SaveMission(fixture.Mission with { State = state });
        Assert.Equal(code, (await fixture.Command("run", "--max-seconds", "1")).Code);
        Assert.Equal(state, fixture.Store.LoadMission(fixture.Mission.MissionId)!.State);
    }

    [Fact]
    public async Task ConfigHashIsValidatedAgainstTheExactDeserializedBytes()
    {
        using var fixture = new Fixture();
        var sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(fixture.ConfigPath)));
        Assert.Equal(0, (await fixture.Command("status", "--config-sha256", sha)).Code);
        File.AppendAllText(fixture.ConfigPath, "\n");
        Assert.Equal(2, (await fixture.Command("status", "--config-sha256", sha)).Code);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("86401")]
    [InlineData("1.5")]
    public async Task InvalidBudgetIsRejectedBeforeAnyMissionMutation(string value)
    {
        using var fixture = new Fixture();
        var before = File.ReadAllBytes(fixture.MissionPath);
        Assert.Equal(2, (await fixture.Command("run", "--max-seconds", value)).Code);
        Assert.Equal(before, File.ReadAllBytes(fixture.MissionPath));
        Assert.False(File.Exists(fixture.ConfigPath + ".last-run.json"));
    }

    [Fact]
    public void DuplicateOptionsAreNeverSilentlyOverridden()
    {
        Assert.Throws<ArgumentException>(() => HostApplication.ParseArguments(["--config", "/a", "--config", "/b"]));
        Assert.Throws<ArgumentException>(() => HostApplication.ParseArguments(["--config"]));
    }

    private sealed class ShutdownOnWrite(CancellationTokenSource shutdown) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            shutdown.Cancel();
            base.WriteLine(value);
        }
    }

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-native-host-test-" + Guid.NewGuid().ToString("N"));
        internal string ConfigPath => Path.Combine(Root, "host.json");
        internal HostConfiguration Configuration { get; }
        internal DeveloperAutonomousMission Mission { get; }
        internal DeveloperAutonomousMissionStore Store { get; }
        internal string MissionPath => Path.Combine(Store.GetMissionDirectory(Mission.MissionId), "mission.json");

        internal Fixture()
        {
            var repository = Path.Combine(Root, "repo");
            var programme = Path.Combine(Root, "programme");
            Directory.CreateDirectory(repository);
            Directory.CreateDirectory(programme);
            var options = new DeveloperAutonomousMissionOptions
            {
                RepositoryRoot = repository, ProgrammeDirectory = programme,
                StoreDirectory = Path.Combine(Root, "missions"), Objective = "Preserve the actual objective",
                WorkerModelId = "selected-worker", SupervisorModelId = "selected-reviewer",
                IntegrationBranch = "test/native-host", SdkLockPath = Path.Combine(Root, "sdk.lock"),
                DotNetExecutable = Environment.ProcessPath!, MemoryFloorMiB = 12000, DiskFloorGiB = 70
            };
            Mission = new DeveloperAutonomousMission
            {
                MissionId = "host-test-mission", Name = "Host boundary", Objective = options.Objective!,
                RepositoryRoot = repository, ProgrammeDirectory = programme,
                IntegrationBranch = options.IntegrationBranch!, BaseRevision = new string('a', 40), CurrentRevision = new string('a', 40),
                WorkerModelId = options.WorkerModelId, SupervisorModelId = options.SupervisorModelId
            };
            Store = new DeveloperAutonomousMissionStore(options.StoreDirectory!);
            Store.SaveMission(Mission);
            Configuration = new HostConfiguration(HostConfiguration.CurrentSchema, Mission.MissionId,
                Path.Combine(Root, "absent-socket"), options, DateTimeOffset.UtcNow);
            HostFiles.Write(ConfigPath, Configuration);
            HostFiles.Write(ConfigPath + ".control.json", new HostControl(true, 0, DateTimeOffset.UtcNow));
        }

        internal async Task<(int Code, string Output)> Command(string command, params string[] extra)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await HostApplication.ExecuteAsync([command, "--config", ConfigPath, .. extra], output, error, CancellationToken.None);
            return (code, output.ToString());
        }

        public void Dispose() { try { Directory.Delete(Root, recursive: true); } catch (IOException) { } }
    }
}
