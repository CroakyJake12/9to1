using System.Text.Json;
using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

/// <summary>
/// Software-only scripted gateway fixtures using the real engine, mission store,
/// transcript and disposable Git worktrees. No SDK, backend or model qualification.
/// </summary>
public sealed class DeveloperUnboundedMissionTests
{
    [Fact]
    public void Default_and_omitted_total_turn_policy_are_unbounded_while_explicit_legacy_limits_round_trip()
    {
        var options = new DeveloperAutonomousMissionOptions { RepositoryRoot = "/unused-software-fixture" };
        Assert.Null(options.MaxTurnsPerTask);
        var omitted = JsonSerializer.Deserialize<DeveloperAutonomousMissionOptions>(
            "{\"repositoryRoot\":\"/unused-software-fixture\"}", DeveloperAutonomousMissionStore.JsonOptions)!;
        Assert.Null(omitted.MaxTurnsPerTask);
        var finite = options with { MaxTurnsPerTask = 24 };
        var finiteJson = JsonSerializer.Serialize(finite, DeveloperAutonomousMissionStore.JsonOptions);
        Assert.Equal(24, JsonSerializer.Deserialize<DeveloperAutonomousMissionOptions>(
            finiteJson, DeveloperAutonomousMissionStore.JsonOptions)!.MaxTurnsPerTask);
        using var unlimitedJson = JsonDocument.Parse(JsonSerializer.Serialize(options, DeveloperAutonomousMissionStore.JsonOptions));
        Assert.Equal(JsonValueKind.Null, unlimitedJson.RootElement.GetProperty("maxTurnsPerTask").ValueKind);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(-1, 5)]
    [InlineData(null, 0)]
    [InlineData(null, -1)]
    public void Nonpositive_finite_or_no_progress_limits_refuse_before_store_or_gateway_use(int? turns, int idle)
    {
        var root = Directory.CreateTempSubdirectory("9to1-invalid-turn-policy-software-test-");
        try
        {
            var storePath = Path.Combine(root.FullName, "must-not-create-store");
            var gateway = new ScriptedGateway(_ => throw new InvalidOperationException("No dispatch permitted."));
            var options = new DeveloperAutonomousMissionOptions
            {
                RepositoryRoot = root.FullName, StoreDirectory = storePath,
                MaxTurnsPerTask = turns, MaxIdleTurns = idle
            };
            Assert.Throws<ArgumentOutOfRangeException>(() => new DeveloperAutonomousMissionEngine(options, gateway));
            Assert.False(Directory.Exists(storePath));
            Assert.Equal(0, gateway.Calls);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Real_actions_continue_beyond_32_and_64_across_engine_and_store_recreation()
    {
        using var fixture = await Fixture.CreateAsync();
        var firstGateway = new ScriptedGateway(turn => EditAction(turn - 1, turn));
        string missionId;
        DeveloperMissionTask retained;
        byte[] retainedHistory;
        await using (var engine = fixture.Engine(firstGateway))
        {
            var admitted = await AdmitAsync(engine);
            missionId = admitted.MissionId;
            for (var turn = 1; turn <= 33; turn++) await engine.RunSingleStepAsync();
            retained = Assert.IsType<DeveloperMissionTask>(engine.CurrentMission!.ActiveTask);
            Assert.Equal(33, retained.TurnCount);
            Assert.Equal(0, retained.IdleTurns);
            Assert.Equal(Source(33), File.ReadAllText(Fixture.Target(retained)));
            Assert.Equal(DeveloperAutonomousMissionState.Paused, engine.CurrentMission.State);
            Assert.Empty(engine.CurrentMission.BlockedTasks);
            retainedHistory = File.ReadAllBytes(fixture.TranscriptPath(missionId));
        }

        var secondStore = new DeveloperAutonomousMissionStore(fixture.Options.StoreDirectory!);
        var secondGateway = new ScriptedGateway(turn => EditAction(32 + turn, 33 + turn));
        await using (var resumed = new DeveloperAutonomousMissionEngine(fixture.Options, secondGateway, secondStore))
        {
            await resumed.InitializeOrResumeAsync(missionId);
            Assert.Equal(retained.TurnCount, resumed.CurrentMission!.ActiveTask!.TurnCount);
            for (var turn = 34; turn <= 66; turn++) await resumed.RunSingleStepAsync();
            var saved = secondStore.LoadMission(missionId)!;
            var active = Assert.IsType<DeveloperMissionTask>(saved.ActiveTask);
            Assert.Equal(66, active.TurnCount);
            Assert.Equal(0, active.IdleTurns);
            Assert.Equal(retained.TaskId, active.TaskId);
            Assert.Equal(retained.WorktreePath, active.WorktreePath);
            Assert.Equal(retained.BaseRevision, active.BaseRevision);
            Assert.Equal(fixture.Options.Objective, saved.Objective);
            Assert.True(DeveloperAutonomousInvocationPolicy.Equivalent(
                saved.RepositoryRoot, fixture.Options.InvocationPolicy, saved.InvocationPolicy));
            Assert.Equal(Source(66), File.ReadAllText(Fixture.Target(active)));
            Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
            Assert.Empty(saved.CompletedTasks);
            Assert.Empty(saved.BlockedTasks);
            Assert.Null(saved.ActiveDulcheRunId);
            Assert.False(saved.CompletionStopUnconfirmed);
        }
        Assert.Equal(33, firstGateway.Calls);
        Assert.Equal(33, secondGateway.Calls);
        Assert.Equal(retainedHistory, File.ReadAllBytes(fixture.TranscriptPath(missionId)).Take(retainedHistory.Length).ToArray());
        Assert.True(secondStore.VerifyTranscriptIntegrity(missionId, out var error), error);
        Assert.Equal(66, secondStore.ReadTranscript(missionId).Count(message => message.Role == "assistant"));
        Assert.Equal(66, secondStore.ReadEvents(missionId).Count(ev => ev.Kind == "worker_action"));
        Assert.DoesNotContain(secondStore.ReadEvents(missionId), ev => ev.Kind is "task_blocked" or "mission_completed");
    }

    [Fact]
    public async Task Deliberate_finite_policy_blocks_at_the_exact_cumulative_limit_without_extra_dispatch()
    {
        using var fixture = await Fixture.CreateAsync();
        var gateway = new ScriptedGateway(turn => EditAction(turn - 1, turn));
        await using var engine = fixture.Engine(gateway, fixture.Options with { MaxTurnsPerTask = 2 });
        var admitted = await AdmitAsync(engine);
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();

        var saved = fixture.Store.LoadMission(admitted.MissionId)!;
        var blocked = Assert.Single(saved.BlockedTasks);
        Assert.Equal(2, gateway.Calls);
        Assert.Equal(2, blocked.TurnCount);
        Assert.Equal(0, blocked.IdleTurns);
        Assert.Equal(DeveloperAutonomousMissionState.Blocked, saved.State);
        Assert.Contains("explicitly configured cumulative turn limit (2)", blocked.BlockerReason!);
        Assert.Equal(Source(2), File.ReadAllText(Fixture.Target(blocked)));
        Assert.Null(saved.ActiveTask);
        Assert.Empty(saved.CompletedTasks);
        Assert.Equal(2, fixture.Store.ReadTranscript(saved.MissionId).Count(message => message.Role == "assistant"));
        Assert.True(fixture.Store.VerifyTranscriptIntegrity(saved.MissionId, out var error), error);
    }

    [Fact]
    public async Task Owner_stop_cancels_only_the_owned_stream_and_preserves_unbounded_work_for_inspection()
    {
        using var fixture = await Fixture.CreateAsync();
        var gateway = new ScriptedGateway(_ => EditAction(0, 1)) { WaitForCancellation = true };
        string missionId;
        string worktree;
        await using (var engine = fixture.Engine(gateway))
        {
            var admitted = await AdmitAsync(engine);
            missionId = admitted.MissionId;
            worktree = admitted.ActiveTask!.WorktreePath!;
            var run = engine.StartAsync();
            await gateway.RunStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await engine.StopActiveRunAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(engine.IsRunning);
            Assert.Equal("scripted-run-1", Assert.Single(gateway.StoppedRuns));
        }
        var reloaded = new DeveloperAutonomousMissionStore(fixture.Options.StoreDirectory!);
        var saved = reloaded.LoadMission(missionId)!;
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        Assert.Equal(0, saved.ActiveTask!.TurnCount);
        Assert.Equal(worktree, saved.ActiveTask.WorktreePath);
        Assert.Equal(Source(0), File.ReadAllText(Fixture.Target(saved.ActiveTask)));
        Assert.Equal(fixture.Options.Objective, saved.Objective);
        Assert.Null(saved.ActiveDulcheRunId);
        Assert.False(saved.CompletionStopUnconfirmed);
        Assert.Empty(saved.CompletedTasks);
        Assert.Empty(saved.BlockedTasks);
        Assert.DoesNotContain(reloaded.ReadTranscript(missionId), message => message.Role == "assistant");
        Assert.Contains(reloaded.ReadEvents(missionId), ev => ev.Kind == "mission_stopped");
        Assert.True(reloaded.VerifyTranscriptIntegrity(missionId, out var error), error);
    }

    [Fact]
    public async Task Duplicate_evidence_still_reaches_the_persisted_no_progress_boundary_without_replaying()
    {
        using var fixture = await Fixture.CreateAsync();
        var options = fixture.Options with { MaxIdleTurns = 3 };
        var firstGateway = new ScriptedGateway(_ => ReadAction);
        string missionId;
        await using (var engine = fixture.Engine(firstGateway, options))
        {
            missionId = (await AdmitAsync(engine)).MissionId;
            await engine.RunSingleStepAsync();
            await engine.RunSingleStepAsync();
            Assert.Equal(2, engine.CurrentMission!.ActiveTask!.TurnCount);
            Assert.Equal(1, engine.CurrentMission.ActiveTask.IdleTurns);
        }
        var store = new DeveloperAutonomousMissionStore(options.StoreDirectory!);
        var secondGateway = new ScriptedGateway(_ => ReadAction);
        await using (var engine = new DeveloperAutonomousMissionEngine(options, secondGateway, store))
        {
            await engine.InitializeOrResumeAsync(missionId);
            await engine.RunSingleStepAsync();
            await engine.RunSingleStepAsync();
            Assert.NotNull(engine.CurrentMission!.ActiveTask!.NoProgressReview!.CompletedAt);
            Assert.Equal(3, engine.CurrentMission.ActiveTask.IdleTurns);
            await engine.RunSingleStepAsync();
        }
        var saved = store.LoadMission(missionId)!;
        var blocked = Assert.Single(saved.BlockedTasks);
        Assert.Equal(5, blocked.TurnCount);
        Assert.Equal(4, blocked.IdleTurns);
        Assert.Equal(1, secondGateway.ReviewCalls);
        Assert.Equal(Source(0), File.ReadAllText(Fixture.Target(blocked)));
        Assert.Equal(DeveloperAutonomousMissionState.Blocked, saved.State);
        Assert.Contains("consecutive non-progress", blocked.BlockerReason!);
        Assert.Contains("not a total-turn ceiling", blocked.BlockerReason!);
        Assert.Empty(saved.CompletedTasks);
        Assert.Null(saved.ActiveTask);
        Assert.Equal(4, store.ReadTranscript(missionId).Count(message => message.Content.StartsWith("Tool receipt (", StringComparison.Ordinal)
            && message.Content.Contains(
            "Rejected: identical read-only action already executed", StringComparison.Ordinal)));
        Assert.True(store.VerifyTranscriptIntegrity(missionId, out var error), error);
    }

    [Fact]
    public async Task Fresh_evidence_and_real_edits_reset_consecutive_idle_without_resetting_cumulative_turns()
    {
        using var fixture = await Fixture.CreateAsync();
        var actions = new[] { "malformed-json", ReadAction, "malformed-json", EditAction(0, 1), ReadAction };
        var gateway = new ScriptedGateway(turn => actions[turn - 1]);
        await using var engine = fixture.Engine(gateway, fixture.Options with { MaxIdleTurns = 2 });
        await AdmitAsync(engine);
        var expectedIdle = new[] { 1, 0, 1, 0, 0 };
        for (var turn = 1; turn <= actions.Length; turn++)
        {
            await engine.RunSingleStepAsync();
            Assert.Equal(turn, engine.CurrentMission!.ActiveTask!.TurnCount);
            Assert.Equal(expectedIdle[turn - 1], engine.CurrentMission.ActiveTask.IdleTurns);
        }
        var saved = engine.CurrentMission!;
        Assert.Equal(Source(1), File.ReadAllText(Fixture.Target(saved.ActiveTask!)));
        Assert.Empty(saved.BlockedTasks);
        Assert.Empty(saved.CompletedTasks);
        Assert.DoesNotContain(fixture.Store.ReadTranscript(saved.MissionId), message => message.Content.Contains(
            "Rejected: identical read-only action", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("non-object-batch")]
    [InlineData("net-zero-batch")]
    [InlineData("identical-edit")]
    public async Task No_change_edits_do_not_reset_idle_or_clear_retained_read_receipts(string kind)
    {
        using var fixture = await Fixture.CreateAsync();
        var noChange = kind switch
        {
            "non-object-batch" => "{\"op\":\"edit_file\",\"edits\":[1]}",
            "net-zero-batch" => BatchAction(Edit(0, 1), Edit(1, 0)),
            _ => EditAction(0, 0)
        };
        var actions = new[] { ReadAction, noChange, ReadAction, ReadAction };
        var gateway = new ScriptedGateway(turn => actions[turn - 1]);
        await using var engine = fixture.Engine(gateway, fixture.Options with { MaxIdleTurns = 2 });
        var admitted = await AdmitAsync(engine);
        await engine.RunSingleStepAsync();
        var readDigests = engine.CurrentMission!.ActiveTask!.VisitedActionDigests;
        await engine.RunSingleStepAsync();
        Assert.Equal(1, engine.CurrentMission!.ActiveTask!.IdleTurns);
        Assert.Equal(readDigests, engine.CurrentMission.ActiveTask.VisitedActionDigests);
        await engine.RunSingleStepAsync();
        Assert.Equal(2, engine.CurrentMission!.ActiveTask!.IdleTurns);
        Assert.NotNull(engine.CurrentMission.ActiveTask.NoProgressReview!.CompletedAt);
        await engine.RunSingleStepAsync();

        var saved = fixture.Store.LoadMission(admitted.MissionId)!;
        var blocked = Assert.Single(saved.BlockedTasks);
        Assert.Equal(4, blocked.TurnCount);
        Assert.Equal(3, blocked.IdleTurns);
        Assert.Equal(1, gateway.ReviewCalls);
        Assert.Equal(Source(0), File.ReadAllText(Fixture.Target(blocked)));
        Assert.Empty(blocked.ChangedPaths);
        Assert.Empty(saved.CompletedTasks);
        Assert.Equal(DeveloperAutonomousMissionState.Blocked, saved.State);
        Assert.DoesNotContain(saved.Checkpoints, checkpoint => checkpoint.Reason == "edit_edit_file");
        Assert.Contains(fixture.Store.ReadTranscript(saved.MissionId), message => message.Content.Contains(
            "Rejected: identical read-only action already executed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Successful_partial_edit_before_rejection_counts_actual_progress_and_invalidates_stale_reads()
    {
        using var fixture = await Fixture.CreateAsync();
        var actions = new[] { ReadAction, BatchAction(Edit(0, 1), Edit(9, 10)), ReadAction };
        var gateway = new ScriptedGateway(turn => actions[turn - 1]);
        await using var engine = fixture.Engine(gateway, fixture.Options with { MaxIdleTurns = 2 });
        var admitted = await AdmitAsync(engine);
        await engine.RunSingleStepAsync();
        await engine.RunSingleStepAsync();
        var changed = engine.CurrentMission!.ActiveTask!;
        Assert.Equal(Source(1), File.ReadAllText(Fixture.Target(changed)));
        Assert.Equal(2, changed.TurnCount);
        Assert.Equal(0, changed.IdleTurns);
        Assert.Empty(changed.VisitedActionDigests);
        Assert.Contains("src/Target.cs", changed.ChangedPaths);
        Assert.Contains(engine.CurrentMission.Checkpoints, checkpoint => checkpoint.Reason == "edit_edit_file");
        await engine.RunSingleStepAsync();
        var saved = fixture.Store.LoadMission(admitted.MissionId)!;
        Assert.Equal(3, saved.ActiveTask!.TurnCount);
        Assert.Equal(0, saved.ActiveTask.IdleTurns);
        Assert.Empty(saved.BlockedTasks);
        Assert.Contains(fixture.Store.ReadTranscript(saved.MissionId), message => message.Content.Contains(
            "Rejected: Exact old text was not found", StringComparison.Ordinal));
        Assert.DoesNotContain(fixture.Store.ReadTranscript(saved.MissionId), message => message.Content.Contains(
            "Rejected: identical read-only action", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Legacy_task_json_and_snapshot_hash_are_unchanged_until_a_review_marker_exists()
    {
        using var fixture = await Fixture.CreateAsync();
        await using var engine = fixture.Engine(new ScriptedGateway(_ => ReadAction));
        var task = (await AdmitAsync(engine)).ActiveTask!;
        // This is the exact previous public record's property order and shape.
        // The added member must not alter a previously issued task snapshot pin.
        var legacy = JsonSerializer.Serialize(new
        {
            task.TaskId, task.ModuleId, task.Title, task.RecordIds, task.Focus, task.AcceptanceCriteria,
            task.AllowedSourcePaths, task.AllowedTestPaths, task.BuildProject, task.TestProject, task.TestFilter,
            task.WorktreePath, task.BaseRevision, task.CurrentRevision, task.State, task.ChangedPaths,
            task.DiffText, task.DiffSha256, task.Verification, task.Review, task.Integration, task.TurnCount,
            task.IdleTurns, task.ReworkId, task.VisitedActionDigests, task.Summary, task.BlockerReason,
            task.CreatedAt, task.StartedAt, task.CompletedAt
        }, DeveloperAutonomousMissionStore.JsonOptions);
        var restored = JsonSerializer.Deserialize<DeveloperMissionTask>(legacy, DeveloperAutonomousMissionStore.JsonOptions)!;
        Assert.Null(restored.NoProgressReview);
        Assert.Equal(legacy, JsonSerializer.Serialize(restored, DeveloperAutonomousMissionStore.JsonOptions));
        Assert.Equal(DeveloperAutonomousMissionStore.Sha256Hex(legacy), DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(restored));
        var marked = restored with { NoProgressReview = new("software-review", 2, 2, task.DiffSha256, DateTimeOffset.UtcNow) };
        var markedJson = JsonSerializer.Serialize(marked, DeveloperAutonomousMissionStore.JsonOptions);
        Assert.Contains("\"noProgressReview\"", markedJson);
        Assert.NotEqual(DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(restored),
            DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(marked));
        var changedMarker = marked with { NoProgressReview = marked.NoProgressReview! with { TurnCount = 3 } };
        Assert.NotEqual(DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(marked),
            DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(changedMarker));
    }

    [Fact]
    public async Task Completed_advisory_survives_restart_and_real_progress_ends_only_that_no_progress_episode()
    {
        using var fixture = await Fixture.CreateAsync();
        var options = fixture.Options with { MaxIdleTurns = 2 };
        var firstGateway = new ScriptedGateway(_ => "malformed-json");
        string missionId;
        DeveloperNoProgressReview firstReview;
        await using (var engine = fixture.Engine(firstGateway, options))
        {
            missionId = (await AdmitAsync(engine)).MissionId;
            await engine.RunSingleStepAsync();
            await engine.RunSingleStepAsync();
            var saved = engine.CurrentMission!;
            firstReview = Assert.IsType<DeveloperNoProgressReview>(saved.ActiveTask!.NoProgressReview);
            Assert.NotNull(firstReview.CompletedAt);
            Assert.Equal(2, saved.ActiveTask.TurnCount);
            Assert.Equal(2, saved.ActiveTask.IdleTurns);
            Assert.Null(saved.ActiveTask.Review);
            Assert.Null(saved.ActiveTask.Integration);
            var message = Assert.Single(fixture.Store.ReadTranscript(missionId), item => item.Index == firstReview.GuidanceMessageIndex);
            Assert.Equal(message.Sha256, firstReview.GuidanceMessageSha256);
            Assert.Equal(message.ChainSha256, firstReview.GuidanceChainSha256);
            Assert.True(File.Exists(fixture.ReceiptPath(missionId, firstReview.GuidanceReceiptName!)));
        }
        var secondStore = new DeveloperAutonomousMissionStore(options.StoreDirectory!);
        var secondGateway = new ScriptedGateway(turn => turn == 1 ? EditAction(0, 1) : "malformed-json");
        await using var resumed = new DeveloperAutonomousMissionEngine(options, secondGateway, secondStore);
        await resumed.InitializeOrResumeAsync(missionId);
        await resumed.RunSingleStepAsync();
        var progressed = resumed.CurrentMission!.ActiveTask!;
        Assert.Equal(3, progressed.TurnCount);
        Assert.Equal(0, progressed.IdleTurns);
        Assert.Null(progressed.NoProgressReview);
        Assert.Equal(0, secondGateway.ReviewCalls);
        Assert.Equal(Source(1), File.ReadAllText(Fixture.Target(progressed)));
        await resumed.RunSingleStepAsync();
        await resumed.RunSingleStepAsync();
        var later = resumed.CurrentMission!.ActiveTask!;
        Assert.Equal(5, later.TurnCount);
        Assert.Equal(2, later.IdleTurns);
        Assert.NotNull(later.NoProgressReview!.CompletedAt);
        Assert.NotEqual(firstReview.ReviewId, later.NoProgressReview.ReviewId);
        Assert.Equal(1, firstGateway.ReviewCalls);
        Assert.Equal(1, secondGateway.ReviewCalls);
        Assert.True(File.Exists(fixture.ReceiptPath(missionId, firstReview.GuidanceReceiptName!)));
        Assert.True(File.Exists(fixture.ReceiptPath(missionId, later.NoProgressReview.GuidanceReceiptName!)));
        Assert.Empty(resumed.CurrentMission.CompletedTasks);
        Assert.Empty(resumed.CurrentMission.BlockedTasks);
        Assert.True(secondStore.VerifyTranscriptIntegrity(missionId, out var error), error);
    }

    [Theory]
    [InlineData("transport")]
    [InlineData("empty-guidance")]
    [InlineData("receipt-write")]
    public async Task Failed_no_progress_review_remains_pending_and_cannot_redispatch_after_restart(string fault)
    {
        using var fixture = await Fixture.CreateAsync();
        var options = fixture.Options with { MaxIdleTurns = 1 };
        var gateway = new ScriptedGateway(_ => "malformed-json")
        {
            ReviewFailure = fault == "transport" ? new HttpRequestException("Scripted advisory failure.") : null,
            ReviewContent = fault == "empty-guidance" ? "  " : "Inspect retained exact evidence and make one scoped edit."
        };
        string missionId;
        await using (var engine = fixture.Engine(gateway, options))
        {
            missionId = (await AdmitAsync(engine)).MissionId;
            engine.EventRecorded += ev =>
            {
                if (fault == "receipt-write" && ev.Kind == "delegation_completed")
                    Directory.CreateDirectory(fixture.ReceiptPath(missionId, engine.CurrentMission!.ActiveTask!.NoProgressReview!.ReviewId + "-guidance"));
            };
            await engine.RunSingleStepAsync();
            var saved = fixture.Store.LoadMission(missionId)!;
            Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
            Assert.Equal(1, saved.ActiveTask!.TurnCount);
            Assert.Equal(1, saved.ActiveTask.IdleTurns);
            Assert.Null(saved.ActiveTask.NoProgressReview!.CompletedAt);
            Assert.Null(saved.ActiveTask.Review);
            Assert.Null(saved.ActiveTask.Integration);
            Assert.Equal(Source(0), File.ReadAllText(Fixture.Target(saved.ActiveTask)));
            Assert.False(saved.CompletionStopUnconfirmed);
            Assert.Null(saved.ActiveDulcheRunId);
            Assert.DoesNotContain(fixture.Store.ReadTranscript(missionId), item => item.Operation == "no_progress_review");
            Assert.DoesNotContain(fixture.Store.ReadEvents(missionId), item => item.Kind == "no_progress_review_completed");
        }
        var repeatedGateway = new ScriptedGateway(_ => throw new InvalidOperationException("No replay permitted."));
        await using var resumed = new DeveloperAutonomousMissionEngine(options, repeatedGateway,
            new DeveloperAutonomousMissionStore(options.StoreDirectory!));
        await resumed.InitializeOrResumeAsync(missionId);
        Assert.Throws<InvalidOperationException>(() => { _ = resumed.StartAsync(); });
        Assert.Throws<InvalidOperationException>(() => { _ = resumed.RunSingleStepAsync(); });
        Assert.Equal(1, gateway.Calls);
        Assert.Equal(1, gateway.ReviewCalls);
        Assert.Equal(0, repeatedGateway.Calls);
        Assert.Equal(0, repeatedGateway.ReviewCalls);
        Assert.Equal(DeveloperAutonomousMissionState.Paused, resumed.CurrentMission!.State);
    }

    [Fact]
    public async Task Stop_during_no_progress_review_preserves_pending_marker_counters_and_owned_stop_receipt()
    {
        using var fixture = await Fixture.CreateAsync();
        var options = fixture.Options with { MaxIdleTurns = 1 };
        var gateway = new ScriptedGateway(_ => "malformed-json") { WaitForReviewCancellation = true };
        await using var engine = fixture.Engine(gateway, options);
        var missionId = (await AdmitAsync(engine)).MissionId;
        var step = engine.RunSingleStepAsync();
        await gateway.ReviewStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await engine.StopActiveRunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await step.WaitAsync(TimeSpan.FromSeconds(5));
        var saved = fixture.Store.LoadMission(missionId)!;
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        Assert.Equal(1, saved.ActiveTask!.TurnCount);
        Assert.Equal(1, saved.ActiveTask.IdleTurns);
        Assert.Null(saved.ActiveTask.NoProgressReview!.CompletedAt);
        Assert.Equal("scripted-review-1", Assert.Single(gateway.StoppedRuns));
        Assert.False(saved.CompletionStopUnconfirmed);
        Assert.Null(saved.ActiveDulcheRunId);
        Assert.Equal(Source(0), File.ReadAllText(Fixture.Target(saved.ActiveTask)));
        Assert.DoesNotContain(fixture.Store.ReadTranscript(missionId), item => item.Operation == "no_progress_review");
        Assert.Contains(fixture.Store.ReadEvents(missionId), item => item.Kind == "model_run_stop_confirmed");
        Assert.Throws<InvalidOperationException>(() => { _ = engine.StartAsync(); });
    }

    [Fact]
    public async Task Cancellation_after_guidance_append_retains_uncompleted_marker_without_extra_action()
    {
        using var fixture = await Fixture.CreateAsync();
        var options = fixture.Options with { MaxIdleTurns = 1 };
        var gateway = new ScriptedGateway(_ => "malformed-json");
        using var cancellation = new CancellationTokenSource();
        await using var engine = fixture.Engine(gateway, options);
        var missionId = (await AdmitAsync(engine)).MissionId;
        engine.MissionChanged += state =>
        {
            if (fixture.Store.ReadTranscript(state.MissionId).LastOrDefault()?.Operation == "no_progress_review") cancellation.Cancel();
        };
        await engine.RunSingleStepAsync(cancellation.Token);
        var saved = fixture.Store.LoadMission(missionId)!;
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        Assert.Equal(1, saved.ActiveTask!.TurnCount);
        Assert.Equal(1, saved.ActiveTask.IdleTurns);
        Assert.Null(saved.ActiveTask.NoProgressReview!.CompletedAt);
        Assert.Single(fixture.Store.ReadTranscript(missionId), item => item.Operation == "no_progress_review");
        Assert.True(File.Exists(fixture.ReceiptPath(missionId, saved.ActiveTask.NoProgressReview.ReviewId + "-guidance")));
        Assert.DoesNotContain(fixture.Store.ReadEvents(missionId), item => item.Kind == "no_progress_review_completed");
        Assert.Equal(Source(0), File.ReadAllText(Fixture.Target(saved.ActiveTask)));
        Assert.Throws<InvalidOperationException>(() => { _ = engine.RunSingleStepAsync(); });
        Assert.Equal(1, gateway.ReviewCalls);
        Assert.True(fixture.Store.VerifyTranscriptIntegrity(missionId, out var error), error);
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("guidance-hash")]
    public async Task Changed_completed_review_binding_never_grants_another_worker_action(string fault)
    {
        using var fixture = await Fixture.CreateAsync();
        var options = fixture.Options with { MaxIdleTurns = 1 };
        string missionId;
        await using (var engine = fixture.Engine(new ScriptedGateway(_ => "malformed-json"), options))
        {
            missionId = (await AdmitAsync(engine)).MissionId;
            await engine.RunSingleStepAsync();
        }
        var saved = fixture.Store.LoadMission(missionId)!;
        var task = saved.ActiveTask!;
        if (fault == "diff") File.WriteAllText(Fixture.Target(task), Source(99));
        else fixture.Store.SaveMission(saved with { ActiveTask = task with
        {
            NoProgressReview = task.NoProgressReview! with { GuidanceMessageSha256 = new string('0', 64) }
        } });
        var gateway = new ScriptedGateway(_ => throw new InvalidOperationException("No action allowance."));
        await using var resumed = new DeveloperAutonomousMissionEngine(options, gateway,
            new DeveloperAutonomousMissionStore(options.StoreDirectory!));
        await resumed.InitializeOrResumeAsync(missionId);
        await resumed.RunSingleStepAsync();
        Assert.Equal(0, gateway.Calls);
        Assert.Equal(0, gateway.ReviewCalls);
        var blocked = Assert.Single(resumed.CurrentMission!.BlockedTasks);
        Assert.Equal(1, blocked.TurnCount);
        Assert.Equal(1, blocked.IdleTurns);
        Assert.Equal(Source(fault == "diff" ? 99 : 0), File.ReadAllText(Fixture.Target(blocked)));
        Assert.Contains("binding no longer matches", blocked.BlockerReason!);
        Assert.Empty(resumed.CurrentMission.CompletedTasks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delayed_first_content_or_reasoning_is_not_a_stream_inactivity_failure(bool reasoning)
    {
        using var fixture = await Fixture.CreateAsync();
        var options = fixture.Options with { StreamIdleTimeout = TimeSpan.FromMilliseconds(75) };
        var gateway = new ScriptedGateway(_ => EditAction(0, 1))
        {
            WorkerStreaming = async (chunk, token) =>
            {
                // A run acknowledgement and metadata-only chunk are not tokens.
                chunk?.Invoke(new(null, null, null, null, null, 0, "scripted-run-1"));
                await Task.Delay(TimeSpan.FromMilliseconds(250), token);
                chunk?.Invoke(new(reasoning ? null : "first content", reasoning ? "first reasoning" : null,
                    null, null, null, null, "scripted-run-1"));
            }
        };
        await using var engine = fixture.Engine(gateway, options);
        var missionId = (await AdmitAsync(engine)).MissionId;
        await engine.RunSingleStepAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var saved = fixture.Store.LoadMission(missionId)!;
        Assert.Equal(1, saved.ActiveTask!.TurnCount);
        Assert.Equal(Source(1), File.ReadAllText(Fixture.Target(saved.ActiveTask)));
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        Assert.Empty(gateway.StoppedRuns);
        Assert.False(saved.CompletionStopUnconfirmed);
        Assert.Single(fixture.Store.ReadTranscript(missionId), item => item.Role == "assistant");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inactivity_after_first_content_or_reasoning_still_stops_the_exact_owned_run(bool reasoning)
    {
        using var fixture = await Fixture.CreateAsync();
        var options = fixture.Options with { StreamIdleTimeout = TimeSpan.FromMilliseconds(75) };
        var gateway = new ScriptedGateway(_ => EditAction(0, 1))
        {
            WorkerStreaming = async (chunk, token) =>
            {
                chunk?.Invoke(new(reasoning ? null : "partial content", reasoning ? "partial reasoning" : null,
                    null, null, null, null, "scripted-run-1"));
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        };
        await using var engine = fixture.Engine(gateway, options);
        var missionId = (await AdmitAsync(engine)).MissionId;
        await Assert.ThrowsAsync<TimeoutException>(() => engine.RunSingleStepAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        var saved = fixture.Store.LoadMission(missionId)!;
        Assert.Equal(0, saved.ActiveTask!.TurnCount);
        Assert.Equal(Source(0), File.ReadAllText(Fixture.Target(saved.ActiveTask)));
        Assert.Equal("scripted-run-1", Assert.Single(gateway.StoppedRuns));
        Assert.False(saved.CompletionStopUnconfirmed);
        Assert.Null(saved.ActiveDulcheRunId);
        Assert.Equal(DeveloperAutonomousMissionState.Failed, saved.State);
        Assert.DoesNotContain(fixture.Store.ReadTranscript(missionId), item => item.Role == "assistant");
    }

    [Fact]
    public async Task Owner_stop_before_first_token_remains_effective_after_the_idle_interval_has_elapsed()
    {
        using var fixture = await Fixture.CreateAsync();
        var options = fixture.Options with { StreamIdleTimeout = TimeSpan.FromMilliseconds(75) };
        var gateway = new ScriptedGateway(_ => EditAction(0, 1)) { WaitForCancellation = true };
        await using var engine = fixture.Engine(gateway, options);
        await AdmitAsync(engine);
        var step = engine.RunSingleStepAsync();
        await gateway.RunStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(TimeSpan.FromMilliseconds(250));
        Assert.False(step.IsCompleted);
        await engine.StopActiveRunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await step.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("scripted-run-1", Assert.Single(gateway.StoppedRuns));
        Assert.Equal(DeveloperAutonomousMissionState.Paused, engine.CurrentMission!.State);
        Assert.Equal(0, engine.CurrentMission.ActiveTask!.TurnCount);
        Assert.Equal(Source(0), File.ReadAllText(Fixture.Target(engine.CurrentMission.ActiveTask)));
        Assert.False(engine.CurrentMission.CompletionStopUnconfirmed);
    }

    private const string ReadAction = "{\"op\":\"read_file\",\"path\":\"src/Target.cs\"}";
    private static string Source(int value) => $"// retained source version {value}\n";
    private static object Edit(int before, int after) => new { path = "src/Target.cs", old = Source(before), @new = Source(after) };
    private static string EditAction(int before, int after) => JsonSerializer.Serialize(new
        { op = "edit_file", path = "src/Target.cs", old = Source(before), @new = Source(after) });
    private static string BatchAction(params object[] edits) => JsonSerializer.Serialize(new { op = "edit_file", edits });

    private static async Task<DeveloperAutonomousMission> AdmitAsync(DeveloperAutonomousMissionEngine engine)
    {
        await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        Assert.NotNull(engine.CurrentMission!.ActiveTask);
        return engine.CurrentMission!;
    }

    private sealed class ScriptedGateway(Func<int, string> actionForCall) : IDeveloperModelGateway
    {
        internal int Calls { get; private set; }
        internal int ReviewCalls { get; private set; }
        internal bool WaitForCancellation { get; init; }
        internal bool WaitForReviewCancellation { get; init; }
        internal string ReviewContent { get; init; } = "Use the retained exact source and receipts to make one concrete, scoped implementation edit.";
        internal Exception? ReviewFailure { get; init; }
        internal Func<Action<DeveloperStreamChunk>?, CancellationToken, Task>? WorkerStreaming { get; init; }
        internal TaskCompletionSource RunStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReviewStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal List<string> StoppedRuns { get; } = [];
        public Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeveloperDulcheStatus("ready", false,
                [new("worker", "Scripted software test worker", "loaded", null, 32768, 1, null, null)],
                new(24000, 64000, 100L * 1024 * 1024 * 1024, null, []), 0));
        public Task<int> CountTokensAsync(string modelId, IReadOnlyList<DeveloperChatMessage> messages,
            CancellationToken cancellationToken = default) => Task.FromResult(128);
        public async Task<DeveloperCompletionResult> StreamCompletionAsync(DeveloperCompletionRequest request,
            Action<DeveloperStreamChunk>? onChunk = null, Action<string>? onRunStarted = null,
            CancellationToken cancellationToken = default)
        {
            var isReview = request.Objective?.StartsWith("Build delegated supervision:", StringComparison.Ordinal) == true;
            var call = isReview ? ++ReviewCalls : ++Calls;
            var runId = (isReview ? "scripted-review-" : "scripted-run-") + call;
            onRunStarted?.Invoke(runId);
            if (isReview)
            {
                ReviewStarted.TrySetResult();
                if (WaitForReviewCancellation) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                if (ReviewFailure is not null) throw ReviewFailure;
            }
            else
            {
                RunStarted.TrySetResult();
                if (WorkerStreaming is not null) await WorkerStreaming(onChunk, cancellationToken);
                if (WaitForCancellation) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new DeveloperCompletionResult(runId, request.ModelId,
                isReview ? ReviewContent : actionForCall(call), "", "stop", 128, 32, 1, TimeSpan.Zero);
        }
        public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default)
        {
            StoppedRuns.Add(dulcheRunId);
            return Task.CompletedTask;
        }
    }

    private sealed class Fixture(DirectoryInfo root, DeveloperAutonomousMissionOptions options) : IDisposable
    {
        internal DeveloperAutonomousMissionOptions Options { get; } = options;
        internal DeveloperAutonomousMissionStore Store { get; } = new(options.StoreDirectory!);
        internal DeveloperAutonomousMissionEngine Engine(ScriptedGateway gateway, DeveloperAutonomousMissionOptions? selected = null) =>
            new(selected ?? Options, gateway, Store);
        internal static string Target(DeveloperMissionTask task) => Path.Combine(task.WorktreePath!, "src", "Target.cs");
        internal string TranscriptPath(string missionId) => Path.Combine(Store.GetMissionDirectory(missionId), "transcript.jsonl");
        internal string ReceiptPath(string missionId, string receiptName) => Path.Combine(Store.GetMissionDirectory(missionId), "receipts", receiptName + ".json");
        internal static async Task<Fixture> CreateAsync()
        {
            var root = Directory.CreateTempSubdirectory("9to1-unbounded-mission-software-test-");
            try
            {
                var repo = Path.Combine(root.FullName, "repo");
                var programme = Path.Combine(root.FullName, "programme");
                Directory.CreateDirectory(Path.Combine(repo, "src"));
                Directory.CreateDirectory(Path.Combine(repo, "tests"));
                Directory.CreateDirectory(programme);
                File.WriteAllText(Path.Combine(repo, "src", "Target.cs"), Source(0));
                File.WriteAllText(Path.Combine(repo, "tests", "TargetTests.cs"), "// retained acceptance test source\n");
                File.WriteAllText(Path.Combine(repo, "src", "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(repo, "tests", "Acceptance.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(programme, "unbounded.md"), "## DEV-UNBOUNDED-001 — Continue verified development\n");
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo,
                    ["-c", "user.name=Unbounded Software Test", "-c", "user.email=test@local", "-c", "commit.gpgsign=false", "commit", "-m", "initial"]);
                return new Fixture(root, new DeveloperAutonomousMissionOptions
                {
                    RepositoryRoot = repo, ProgrammeDirectory = programme, StoreDirectory = Path.Combine(root.FullName, "store"),
                    WorkerModelId = "worker", SupervisorModelId = "worker", GuardedIntegration = false,
                    RequireSupervisorReview = false, MaxCompletionTokens = 128, Objective = "Retain the original development objective",
                    SdkLockPath = Path.Combine(root.FullName, "sdk.lock"),
                    DotNetExecutable = Path.Combine(root.FullName, "must-not-run-dotnet"),
                    InvocationPolicy = new DeveloperAutonomousInvocationPolicy
                    {
                        AllowedSourcePaths = ["src/Target.cs"], AllowedTestPaths = ["tests/TargetTests.cs"],
                        BuildProject = "src/App.csproj", TestProject = "tests/Acceptance.csproj"
                    }
                });
            }
            catch { root.Delete(true); throw; }
        }
        public void Dispose() => root.Delete(true);
    }
}
