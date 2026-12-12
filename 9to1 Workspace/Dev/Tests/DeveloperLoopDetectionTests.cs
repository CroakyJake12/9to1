using System.Text.Json.Nodes;
using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed class DeveloperLoopDetectionTests
{
    private static DeveloperLoopTurnEvidence E(
        string semantic, string reasoning, DeveloperLoopResultClass cls,
        string diagnostic, string progress, int turn) =>
        new(semantic, reasoning, cls, diagnostic, progress, turn, DateTimeOffset.UtcNow);

    private static DeveloperLoopDetector.Assessment? Assess(
        DeveloperLoopTurnEvidence[] evidence, string[] history,
        int noProgress = 10, int repeated = 3, int oscillation = 2) =>
        DeveloperLoopDetector.Assess(evidence, history, noProgress, repeated, oscillation);

    [Fact]
    public void Repeated_semantic_reads_without_progress_are_a_loop()
    {
        var evidence = new[]
        {
            E("read-a", "", DeveloperLoopResultClass.Succeeded, "d1", "p1", 1),
            E("read-a", "", DeveloperLoopResultClass.Succeeded, "d2", "p1", 2),
            E("read-a", "", DeveloperLoopResultClass.Succeeded, "d3", "p1", 3)
        };
        var result = Assess(evidence, ["p1"]);
        Assert.Equal(DeveloperLoopKind.RepeatedSemanticAction, result!.Kind);
        Assert.Equal(3, result.NoProgressStreak);
    }

    [Fact]
    public void Identical_failed_tool_results_are_a_loop()
    {
        var evidence = new[]
        {
            E("run-tests", "", DeveloperLoopResultClass.VerificationFailed, "diag-x", "p1", 1),
            E("run-tests", "", DeveloperLoopResultClass.VerificationFailed, "diag-x", "p1", 2),
            E("run-tests", "", DeveloperLoopResultClass.VerificationFailed, "diag-x", "p1", 3)
        };
        Assert.Equal(DeveloperLoopKind.RepeatedFailedTool, Assess(evidence, ["p1"])!.Kind);
    }

    [Fact]
    public void Repeated_reasoning_without_progress_is_a_loop()
    {
        var evidence = new[]
        {
            E("read-a", "same-reasoning", DeveloperLoopResultClass.Succeeded, "d1", "p1", 1),
            E("search-b", "same-reasoning", DeveloperLoopResultClass.Succeeded, "d2", "p1", 2),
            E("git-diff", "same-reasoning", DeveloperLoopResultClass.Succeeded, "d3", "p1", 3)
        };
        Assert.Equal(DeveloperLoopKind.RepeatedReasoning, Assess(evidence, ["p1"])!.Kind);
    }

    [Fact]
    public void Distinct_actions_without_progress_form_a_no_progress_cycle()
    {
        var evidence = Enumerable.Range(1, 10)
            .Select(i => E($"act-{i}", $"r{i}", DeveloperLoopResultClass.Succeeded, $"d{i}", "p1", i)).ToArray();
        var result = Assess(evidence, ["p1"], noProgress: 10, repeated: 99);
        Assert.Equal(DeveloperLoopKind.NoProgressCycle, result!.Kind);
    }

    [Fact]
    public void Oscillating_progress_reversals_are_a_loop()
    {
        var evidence = new[]
        {
            E("edit-b", "r1", DeveloperLoopResultClass.Succeeded, "d", "pB", 1),
            E("edit-a", "r2", DeveloperLoopResultClass.Succeeded, "d", "pA", 2),
            E("edit-b", "r3", DeveloperLoopResultClass.Succeeded, "d", "pB", 3),
            E("edit-a", "r4", DeveloperLoopResultClass.Succeeded, "d", "pA", 4),
            E("edit-b", "r5", DeveloperLoopResultClass.Succeeded, "d", "pB", 5)
        };
        var result = Assess(evidence, ["pB", "pA", "pB", "pA", "pB"], noProgress: 99, repeated: 99, oscillation: 2);
        Assert.Equal(DeveloperLoopKind.OscillatingReversal, result!.Kind);
        Assert.Equal(2, result.OscillationReturns);
    }

    [Fact]
    public void Productive_repeats_after_progress_are_not_loops()
    {
        // Same semantic action repeated, but the progress fingerprint changed
        // between repetitions (new diff / fresh verification): productive.
        var evidence = new[]
        {
            E("read-a", "r1", DeveloperLoopResultClass.Succeeded, "d1", "p1", 1),
            E("read-a", "r2", DeveloperLoopResultClass.Succeeded, "d2", "p2", 2),
            E("read-a", "r3", DeveloperLoopResultClass.Succeeded, "d3", "p3", 3),
            E("run-tests", "r4", DeveloperLoopResultClass.VerificationPassed, "d4", "p3", 4)
        };
        Assert.Null(Assess(evidence, ["p1", "p2", "p3"]));
    }

    [Fact]
    public void Transient_deferrals_are_excluded_from_loop_evidence()
    {
        var evidence = Enumerable.Range(1, 6)
            .Select(i => E("run-tests", "r", DeveloperLoopResultClass.TransientDeferred, "124", "p1", i)).ToArray();
        Assert.Null(Assess(evidence, ["p1"], noProgress: 3, repeated: 2));

        var mixed = evidence.Take(5)
            .Append(E("run-tests", "other", DeveloperLoopResultClass.Failed, "boom", "p1", 6)).ToArray();
        Assert.Null(Assess(mixed, ["p1"], noProgress: 10, repeated: 3));
    }

    [Fact]
    public void Semantic_normalization_collapses_range_and_alias_variants()
    {
        var read1 = DeveloperLoopDetector.SemanticKeyMaterial("read_file",
            new JsonObject { ["path"] = "tests/Acceptance.cs", ["start"] = 1, ["count"] = 50 });
        var read2 = DeveloperLoopDetector.SemanticKeyMaterial("read_file",
            new JsonObject { ["path"] = "./tests/Acceptance.cs", ["start"] = 40, ["count"] = 200 });
        Assert.Equal(read1, read2);

        var search1 = DeveloperLoopDetector.SemanticKeyMaterial("search_files",
            new JsonObject { ["query"] = "Hello   World", ["path"] = "." });
        var search2 = DeveloperLoopDetector.SemanticKeyMaterial("search_files",
            new JsonObject { ["query"] = "hello world", ["path"] = "./" });
        Assert.Equal(search1, search2);

        var tests1 = DeveloperLoopDetector.SemanticKeyMaterial("run_tests",
            new JsonObject { ["project"] = "src/App.csproj", ["test_project"] = "tests/Acceptance.csproj", ["test_filter"] = "Focused" });
        var tests2 = DeveloperLoopDetector.SemanticKeyMaterial("run_tests",
            new JsonObject { ["project"] = "src/App.csproj", ["test_project"] = "tests/Acceptance.csproj", ["filter"] = " focused " });
        Assert.Equal(tests1, tests2);
    }

    [Fact]
    public void Unconfirmed_ownership_refuses_context_renewal()
    {
        var settled = new DeveloperAutonomousMission
        {
            MissionId = "m-test", Name = "t", Objective = "o", RepositoryRoot = "/tmp",
            IntegrationBranch = "b", BaseRevision = "r", CurrentRevision = "r"
        };
        Assert.True(DeveloperLoopDetector.CanRenewContext(settled, completionActive: false));
        Assert.False(DeveloperLoopDetector.CanRenewContext(
            settled with { CompletionStopUnconfirmed = true }, completionActive: false));
        Assert.False(DeveloperLoopDetector.CanRenewContext(
            settled with { ActiveDulcheRunId = "stale-run" }, completionActive: false));
        Assert.False(DeveloperLoopDetector.CanRenewContext(settled, completionActive: true));
    }

    [Fact]
    public async Task Deliberate_read_loop_is_interrupted_then_productive_edit_recovers()
    {
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions(Repeated: 3, NoProgress: 100));
        var gateway = new ScriptedGateway();
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":1,"count":50}""");
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":40,"count":200}""");
        gateway.Reply("""{"op":"read_file","path":"./tests/Acceptance.cs","start":90,"count":10}""");
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// baseline","new":"// recovered"}""");
        await using var engine = new DeveloperAutonomousMissionEngine(fixture.Options, gateway, fixture.Store);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync(); // Admit.
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync(); // Third semantic read -> interrupt.

        Assert.Contains(fixture.Store.ReadEvents(mission.MissionId), e => e.Kind == "loop_interrupt_issued");
        var interrupt = fixture.Store.ReadTranscript(mission.MissionId)
            .Single(m => m.Operation == "loop_interrupt");
        Assert.Contains("RepeatedSemanticAction", interrupt.Content);
        Assert.Contains("Alternative strategy", interrupt.Content);
        Assert.Contains("Expected next verifiable action", interrupt.Content);
        Assert.Equal(1, engine.CurrentMission!.ActiveTask!.LoopInterruptCount);

        await engine.RunSingleStepAsync(); // Productive edit recovers.

        var task = engine.CurrentMission!.ActiveTask!;
        Assert.Equal("// recovered\n", await File.ReadAllTextAsync(Path.Combine(task.WorktreePath!, "tests", "Acceptance.cs")));
        Assert.Equal(0, task.LoopNoProgressStreak);
        Assert.Equal(4, task.TurnCount); // Cumulative turns retained; no total-turn ceiling.
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), e => e.Kind == "loop_ejected");
    }

    [Fact]
    public async Task Repeated_reasoning_loop_is_interrupted()
    {
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions(Repeated: 3, NoProgress: 100));
        var gateway = new ScriptedGateway();
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs"}""", "I should check the same evidence again");
        gateway.Reply("""{"op":"search_files","query":"baseline","path":"."}""", "I should check the same evidence again");
        gateway.Reply("""{"op":"git_diff"}""", "I should check the same evidence again");
        await using var engine = new DeveloperAutonomousMissionEngine(fixture.Options, gateway, fixture.Store);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();

        Assert.Contains(fixture.Store.ReadEvents(mission.MissionId), e => e.Kind == "loop_interrupt_issued");
        Assert.Contains("RepeatedReasoning",
            fixture.Store.ReadTranscript(mission.MissionId).Single(m => m.Operation == "loop_interrupt").Content);
    }

    [Fact]
    public async Task Identical_failed_edits_are_interrupted_as_failed_tool_loop()
    {
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions(Repeated: 3, NoProgress: 100));
        var gateway = new ScriptedGateway();
        for (var i = 0; i < 3; i++)
            gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"missing text","new":"unused"}""");
        await using var engine = new DeveloperAutonomousMissionEngine(fixture.Options, gateway, fixture.Store);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();

        Assert.Contains("RepeatedFailedTool",
            fixture.Store.ReadTranscript(mission.MissionId).Single(m => m.Operation == "loop_interrupt").Content);
        Assert.Equal("// baseline\n", await File.ReadAllTextAsync(
            Path.Combine(engine.CurrentMission!.ActiveTask!.WorktreePath!, "tests", "Acceptance.cs")));
    }

    [Fact]
    public async Task Oscillation_between_two_states_is_interrupted()
    {
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions(Repeated: 99, NoProgress: 100, Oscillation: 2));
        var gateway = new ScriptedGateway();
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// baseline","new":"// v2"}""");
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// v2","new":"// baseline"}""");
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// baseline","new":"// v2"}""");
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// v2","new":"// baseline"}""");
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// baseline","new":"// v2"}""");
        await using var engine = new DeveloperAutonomousMissionEngine(fixture.Options, gateway, fixture.Store);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        for (var i = 0; i < 5; i++) await engine.RunSingleStepAsync();

        Assert.Contains("OscillatingReversal",
            fixture.Store.ReadTranscript(mission.MissionId).Single(m => m.Operation == "loop_interrupt").Content);
    }

    [Fact]
    public async Task Productive_read_edit_cycles_are_not_interrupted()
    {
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions(Repeated: 2, NoProgress: 4));
        var gateway = new ScriptedGateway();
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":1}""");
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// baseline","new":"// baseline\n// line1"}""");
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":5}""");
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// line1","new":"// line1\n// line2"}""");
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":9}""");
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// line2","new":"// line2\n// line3"}""");
        await using var engine = new DeveloperAutonomousMissionEngine(fixture.Options, gateway, fixture.Store);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        for (var i = 0; i < 6; i++) await engine.RunSingleStepAsync();

        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), e => e.Kind == "loop_detected");
        Assert.Equal(6, engine.CurrentMission!.ActiveTask!.TurnCount);
        Assert.Contains("// line3", await File.ReadAllTextAsync(
            Path.Combine(engine.CurrentMission.ActiveTask.WorktreePath!, "tests", "Acceptance.cs")));
    }

    [Fact]
    public async Task Exhausted_interrupts_trigger_bounded_context_renewal_then_recovery()
    {
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions(Repeated: 2, NoProgress: 100, MaxInterrupts: 1, MaxRenewals: 2));
        var gateway = new ScriptedGateway();
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":1}""");
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":2}"""); // interrupt
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":3}""");
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":4}"""); // renewal
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// baseline","new":"// after-renewal"}""");
        await using var engine = new DeveloperAutonomousMissionEngine(fixture.Options, gateway, fixture.Store);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync(); // Admit.
        var baselineEpoch = await engine.CompactContextAsync("baseline");
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync(); // Interrupt.
        var beforeRenewalText = await File.ReadAllTextAsync(
            Path.Combine(engine.CurrentMission!.ActiveTask!.WorktreePath!, "tests", "Acceptance.cs"));
        var transcriptCountBeforeRenewal = fixture.Store.ReadTranscript(mission.MissionId).Count;
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync(); // Renewal turn.

        Assert.Contains(fixture.Store.ReadEvents(mission.MissionId), e => e.Kind == "loop_context_renewed");
        var renewed = engine.CurrentMission!.ActiveTask!;
        Assert.Equal(1, renewed.LoopRenewalCount);
        Assert.NotEqual(baselineEpoch.EpochId, engine.CurrentMission.ActiveEpochId);
        Assert.Empty(renewed.VisitedActionDigests);
        var transcript = fixture.Store.ReadTranscript(mission.MissionId);
        Assert.True(transcript.Count > transcriptCountBeforeRenewal);
        Assert.True(fixture.Store.VerifyTranscriptIntegrity(mission.MissionId, out _));
        var renewal = transcript.Single(m => m.Operation == "loop_context_renewal");
        Assert.Contains("Acceptance criteria", renewal.Content);
        Assert.Contains("Trusted durable state", renewal.Content);
        Assert.Contains("exact diff", renewal.Content);
        Assert.Contains("Attempted strategies", renewal.Content);
        Assert.Contains("Recent errors", renewal.Content);
        Assert.Equal(beforeRenewalText, await File.ReadAllTextAsync(
            Path.Combine(renewed.WorktreePath!, "tests", "Acceptance.cs"))); // Renewal itself has no side effects.

        await engine.RunSingleStepAsync(); // Productive edit after renewal.
        Assert.Equal("// after-renewal\n", await File.ReadAllTextAsync(
            Path.Combine(engine.CurrentMission!.ActiveTask!.WorktreePath!, "tests", "Acceptance.cs")));
        Assert.Equal(5, engine.CurrentMission.ActiveTask.TurnCount);
    }

    [Fact]
    public async Task Exhausted_recovery_budgets_eject_worker_and_retain_evidence()
    {
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions(Repeated: 2, NoProgress: 100, MaxInterrupts: 1, MaxRenewals: 1));
        var gateway = new ScriptedGateway();
        for (var start = 1; start <= 6; start++)
            gateway.Reply($$"""{"op":"read_file","path":"tests/Acceptance.cs","start":{{start}}}""");
        await using var engine = new DeveloperAutonomousMissionEngine(fixture.Options, gateway, fixture.Store);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync(); // Admit.
        var worktree = engine.CurrentMission!.ActiveTask!.WorktreePath!;
        for (var i = 0; i < 6; i++) await engine.RunSingleStepAsync();

        Assert.Contains(fixture.Store.ReadEvents(mission.MissionId), e => e.Kind == "loop_ejected");
        Assert.Null(engine.CurrentMission!.ActiveTask);
        var blocked = Assert.Single(engine.CurrentMission.BlockedTasks);
        Assert.Contains("Loop ejection", blocked.BlockerReason);
        Assert.Equal(6, blocked.TurnCount);
        Assert.Equal(1, blocked.LoopInterruptCount);
        Assert.Equal(1, blocked.LoopRenewalCount);
        Assert.True(Directory.Exists(worktree)); // No destructive reset.
        Assert.Equal("// baseline\n", await File.ReadAllTextAsync(Path.Combine(worktree, "tests", "Acceptance.cs")));
        var receipts = Directory.GetFiles(
            Path.Combine(fixture.Store.GetMissionDirectory(mission.MissionId), "receipts"), "*loop-ejection*");
        Assert.NotEmpty(receipts);
        Assert.Contains("loop-ejection", await File.ReadAllTextAsync(receipts[0]));
        Assert.Contains("suggestedAssigneeModelId", await File.ReadAllTextAsync(receipts[0]));
    }

    [Fact]
    public async Task Stale_unconfirmed_ownership_refuses_restart_without_state_change()
    {
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions());
        var gateway = new ScriptedGateway();
        DeveloperAutonomousMission mission;
        await using (var engine = new DeveloperAutonomousMissionEngine(fixture.Options, gateway, fixture.Store))
        {
            mission = await engine.InitializeOrResumeAsync();
            await engine.RunSingleStepAsync(); // Admit.
            var task = engine.CurrentMission!.ActiveTask!;
            fixture.Store.SaveMission(engine.CurrentMission with
            {
                ActiveTask = task,
                CompletionStopUnconfirmed = true,
                ActiveDulcheRunId = "stale-run"
            });
        }

        await using var resumed = new DeveloperAutonomousMissionEngine(fixture.Options, new ScriptedGateway(), fixture.Store);
        var saved = await resumed.InitializeOrResumeAsync(mission.MissionId);
        Assert.True(saved.CompletionStopUnconfirmed);
        Assert.Throws<InvalidOperationException>(() => { _ = resumed.StartAsync(); });
        Assert.Null(saved.ActiveEpochId); // Refusal cleared nothing.
    }

    [Fact]
    public void Invalid_loop_thresholds_are_rejected_at_construction()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeveloperAutonomousMissionEngine(
            new DeveloperAutonomousMissionOptions
            {
                RepositoryRoot = "/tmp", LoopRepeatedActionThreshold = 0
            }, new ScriptedGateway()));
    }

    [Fact]
    public async Task Edit_receipt_and_loop_interrupt_name_remaining_steps_for_the_diff()
    {
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions(Repeated: 3, NoProgress: 100));
        var gateway = new ScriptedGateway();
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":1,"count":50}""");
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// baseline","new":"// changed"}""");
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":1,"count":10}""");
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":2,"count":10}""");
        gateway.Reply("""{"op":"read_file","path":"tests/Acceptance.cs","start":3,"count":10}""");
        await using var engine = new DeveloperAutonomousMissionEngine(fixture.Options, gateway, fixture.Store);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync(); // Admit.
        await engine.RunSingleStepAsync(); // Read.
        await engine.RunSingleStepAsync(); // Edit: receipt must steer to test/complete, not exploration.
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync(); // Third post-edit semantic read -> interrupt.

        var transcript = fixture.Store.ReadTranscript(mission.MissionId);
        var editReceipt = transcript.Single(m =>
            m.Role == "user" && m.Content.StartsWith("Tool receipt (edit_file)", StringComparison.Ordinal));
        Assert.Contains("Remaining required steps for diff", editReceipt.Content);
        Assert.Contains("a test file already changed", editReceipt.Content);
        Assert.Contains("run_tests", editReceipt.Content);
        Assert.Contains("complete_task only after verification passes", editReceipt.Content);

        var interrupt = transcript.Single(m => m.Operation == "loop_interrupt");
        Assert.Contains("Remaining required steps", interrupt.Content);
        Assert.Contains("run_tests", interrupt.Content);
    }

    [Fact]
    public void SemanticKeyMaterial_reads_collapse_within_a_page_but_not_across_pages()
    {
        var page0a = DeveloperLoopDetector.SemanticKeyMaterial("read_file",
            new JsonObject { ["path"] = "src/Big.cs", ["start"] = 1, ["count"] = 50 });
        var page0b = DeveloperLoopDetector.SemanticKeyMaterial("read_file",
            new JsonObject { ["path"] = "src/Big.cs", ["start"] = 90, ["count"] = 10 });
        var page1 = DeveloperLoopDetector.SemanticKeyMaterial("read_file",
            new JsonObject { ["path"] = "src/Big.cs", ["start"] = 201, ["count"] = 50 });
        var page2 = DeveloperLoopDetector.SemanticKeyMaterial("read_file",
            new JsonObject { ["path"] = "src/Big.cs", ["start"] = 566, ["count"] = 100 });
        var noStart = DeveloperLoopDetector.SemanticKeyMaterial("read_file",
            new JsonObject { ["path"] = "src/Big.cs" });

        Assert.Equal(page0a, page0b);
        Assert.Equal(page0a, noStart);
        Assert.NotEqual(page0a, page1);
        Assert.NotEqual(page1, page2);
    }

    [Fact]
    public void IsTransientVerification_and_IsSdkLaneDeferral_distinguish_sdk_waits_from_hard_failures()
    {
        static DeveloperBuildVerificationReport Report(int buildExit, string output) => new(
            BuildSucceeded: false, TestsSucceeded: false, BuildExitCode: buildExit, TestExitCode: -1,
            TestsPassed: 0, TestsFailed: 0, TestsSkipped: 0, BuildProject: "src/App.csproj",
            TestProject: "tests/App.Tests.csproj", TestFilter: null, CombinedOutput: output,
            Diagnostics: [], VerifiedAt: DateTimeOffset.UtcNow, SourceDiffSha256: "abc", DurationSeconds: 1.0);

        var sdkWait = Report(124, "[SDK SCHEDULER] Deferred: insufficient measured memory headroom");
        var memGuard = Report(124, "[MEM GUARD] Refused launch");
        var hardFail = Report(1, "error CS1002: ; expected");

        Assert.True(DeveloperLoopDetector.IsTransientVerification(sdkWait));
        Assert.True(DeveloperLoopDetector.IsSdkLaneDeferral(sdkWait));
        Assert.True(DeveloperLoopDetector.IsTransientVerification(memGuard));
        Assert.False(DeveloperLoopDetector.IsSdkLaneDeferral(memGuard));
        Assert.False(DeveloperLoopDetector.IsTransientVerification(hardFail));
        Assert.False(DeveloperLoopDetector.IsSdkLaneDeferral(hardFail));

        var sdkReceipt = DeveloperAutonomousMissionEngine.FormatVerificationReceipt(sdkWait);
        Assert.Contains("Verification: DEFERRED (SDK lane admission wait", sdkReceipt);
        Assert.Contains("NOT a code or test failure", sdkReceipt);
        Assert.DoesNotContain("Build: FAILED", sdkReceipt);

        var hardReceipt = DeveloperAutonomousMissionEngine.FormatVerificationReceipt(hardFail);
        Assert.Contains("Build: FAILED (exit 1)", hardReceipt);
    }

    [Fact]
    public async Task Sdk_lane_deferral_does_not_count_as_agent_idle_or_loop_for_run_tests_and_complete_task()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await MissionFixture.CreateAsync(new LoopOptions(Repeated: 2, NoProgress: 3));
        var busyScheduler = new DeveloperSdkLaneScheduler(new DeveloperSdkLaneSchedulerOptions
        {
            MaxSlots = 1,
            GuardMiB = 8192,
            ReservePerSlotMiB = 4096,
            StateDirectory = Path.Combine(fixture.Options.StoreDirectory!, "sdk-busy"),
            LegacyLockPath = null,
            MemAvailableMiBProvider = () => 1024 // Forces immediate SDK lane deferral on timeout
        });
        var runner = new DeveloperGuardedCommandRunner(TimeSpan.FromMilliseconds(80), busyScheduler);
        var options = fixture.Options with
        {
            MaxIdleTurns = 2,
            DefaultBuildProject = "src/App.csproj",
            DefaultTestProject = "tests/Acceptance.csproj"
        };
        var gateway = new ScriptedGateway();
        gateway.Reply("""{"op":"edit_file","path":"tests/Acceptance.cs","old":"// baseline","new":"// sdk-wait-edit"}""");
        gateway.Reply("""{"op":"run_tests","project":"src/App.csproj","test_project":"tests/Acceptance.csproj"}""");
        gateway.Reply("""{"op":"run_tests","project":"src/App.csproj","test_project":"tests/Acceptance.csproj"}""");
        gateway.Reply("""{"op":"complete_task","summary":"ready","build_project":"src/App.csproj","test_project":"tests/Acceptance.csproj"}""");
        gateway.Reply("""{"op":"complete_task","summary":"ready","build_project":"src/App.csproj","test_project":"tests/Acceptance.csproj"}""");

        await using var engine = new DeveloperAutonomousMissionEngine(options, gateway, fixture.Store, runner);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync(); // Admit.
        for (var i = 0; i < 5; i++) await engine.RunSingleStepAsync();

        var active = engine.CurrentMission!.ActiveTask;
        Assert.NotNull(active);
        Assert.Equal(0, active!.IdleTurns);
        Assert.Empty(active.VisitedActionDigests);
        var events = fixture.Store.ReadEvents(mission.MissionId);
        Assert.DoesNotContain(events, e => e.Kind == "loop_detected");
        Assert.DoesNotContain(events, e => e.Kind == "no_progress_review_requested");
        Assert.DoesNotContain(events, e => e.Kind == "task_blocked");
        var receipts = fixture.Store.ReadTranscript(mission.MissionId)
            .Where(m => m.Role == "user" && m.Content.StartsWith("Tool receipt (", StringComparison.Ordinal))
            .ToArray();
        Assert.Contains(receipts, m => m.Content.Contains("Tool receipt (run_tests)") && m.Content.Contains("DEFERRED (SDK lane admission wait"));
        Assert.Contains(receipts, m => m.Content.Contains("Tool receipt (complete_task)") && m.Content.Contains("Guarded verification DEFERRED waiting for SDK lane admission"));
        Assert.DoesNotContain(receipts, m => m.Content.Contains("Build: FAILED"));
        Assert.DoesNotContain(receipts, m => m.Content.Contains("Guarded verification failed"));
    }

    private sealed record LoopOptions(
        int Repeated = 3, int NoProgress = 10, int Oscillation = 2,
        int MaxInterrupts = 2, int MaxRenewals = 2);

    private sealed class ScriptedGateway : IDeveloperModelGateway
    {
        public List<DeveloperCompletionRequest> Requests { get; } = [];
        public Queue<Func<DeveloperCompletionRequest, Task<DeveloperCompletionResult>>> Responses { get; } = [];

        public void Reply(string content, string reasoning = "") =>
            Responses.Enqueue(request => Task.FromResult(new DeveloperCompletionResult(
                "finished", request.ModelId, content, reasoning, "stop", 0, 0, null, TimeSpan.Zero)));

        public Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeveloperDulcheStatus("ready", false,
                [
                    new("worker", "Worker", "loaded", null, 32_768, 1, null, null),
                    new("reviewer", "Reviewer", "loaded", null, 32_768, 1, null, null)
                ],
                new(24_000, 64_000, 100L * 1024 * 1024 * 1024, null, []), 0));

        public Task<int> CountTokensAsync(string modelId, IReadOnlyList<DeveloperChatMessage> messages,
            CancellationToken cancellationToken = default) => Task.FromResult(64);

        public Task<DeveloperCompletionResult> StreamCompletionAsync(DeveloperCompletionRequest request,
            Action<DeveloperStreamChunk>? onChunk = null, Action<string>? onRunStarted = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Responses.Dequeue()(request);
        }

        public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class MissionFixture(DirectoryInfo root, DeveloperAutonomousMissionOptions options) : IDisposable
    {
        public DeveloperAutonomousMissionOptions Options { get; } = options;
        public DeveloperAutonomousMissionStore Store { get; } = new(options.StoreDirectory!);

        public static async Task<MissionFixture> CreateAsync(LoopOptions loop)
        {
            var root = Directory.CreateTempSubdirectory("9to1-mission-loop-");
            try
            {
                var repo = Path.Combine(root.FullName, "repo");
                var programme = Path.Combine(root.FullName, "programme");
                Directory.CreateDirectory(Path.Combine(repo, "src"));
                Directory.CreateDirectory(Path.Combine(repo, "tests"));
                Directory.CreateDirectory(programme);
                File.WriteAllText(Path.Combine(repo, "src", "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(repo, "tests", "Acceptance.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(repo, "tests", "Acceptance.cs"), "// baseline\n");
                File.WriteAllText(Path.Combine(programme, "build.md"), "## IX-BUILD-001 — Preserve verification evidence\n");
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo,
                    ["-c", "user.name=Mission Test", "-c", "user.email=test@local", "-c", "commit.gpgsign=false", "commit", "-m", "initial"]);

                return new MissionFixture(root, new DeveloperAutonomousMissionOptions
                {
                    RepositoryRoot = repo,
                    ProgrammeDirectory = programme,
                    StoreDirectory = Path.Combine(root.FullName, "store"),
                    SdkLockPath = Path.Combine(root.FullName, "test-sdk.lock"),
                    WorkerModelId = "worker",
                    SupervisorModelId = "reviewer",
                    GuardedIntegration = false,
                    MaxCompletionTokens = 128,
                    EnableLoopDetection = true,
                    LoopRepeatedActionThreshold = loop.Repeated,
                    LoopNoProgressTurnsBeforeInterrupt = loop.NoProgress,
                    LoopOscillationReturnThreshold = loop.Oscillation,
                    LoopMaxInterruptsPerTask = loop.MaxInterrupts,
                    LoopMaxContextRenewalsPerTask = loop.MaxRenewals
                });
            }
            catch
            {
                root.Delete(true);
                throw;
            }
        }

        public void Dispose() => root.Delete(true);
    }
}
